using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using static MiniHTC.Services.FinanceModuleEndpoints;

namespace MiniHTC.Services;

/// <summary><see cref="Error"/> null là thành công; ngược lại <see cref="Status"/> là mã HTTP để trả.</summary>
public sealed record TcgHddtResult(
    int Status, string? ErrorCode, string? Error,
    JsonArray? Invoices = null, JsonArray? Details = null, string? RefId = null, string? LaunchUrl = null);

/// <summary>Đầu hóa đơn TCG; <see cref="RefOsCode"/> là số tra cứu của hóa đơn gốc mà RefNo trỏ tới.</summary>
public sealed record TcgHddtHeader(
    string Code, string Status, string InvoiceDate, string FlagisHTC,
    string? SourceInvoiceCode, string? InvoiceAdjType, string? RefOsCode, string? DeleteReason);

/// <summary>Một xe trên hóa đơn. <see cref="UnitPrice"/> là giá ĐÃ gồm VAT; SpecCode null là thiếu danh mục xe/spec.</summary>
public sealed record TcgHddtLine(
    string Code, string Vin, decimal? UnitPrice, decimal? Vat, string? BrandName,
    string? SpecCode = null, string? SpecName = null, string? EngineNo = null, decimal? CarPrice = null);

/// <summary>
/// Phát hành hóa đơn điện tử TCG (FrmMngTCGInvoice.cs:1338): tính bảng hóa đơn theo `VAT_TCGInvoice_Build_CalcForHDDTMultiX`
/// (BizHTC.InvoiceHTC_TCG.cs:470), nhờ hệ thống HĐĐT cấp số tra cứu và tính lại, rồi lưu hóa đơn tạm sang QInvoice.
/// Hóa đơn vẫn ở 'P': số hóa đơn và trạng thái 'F' chỉ có khi QInvoice trả kết quả (`OSTVAN_VAT_TCGInvoiceApprove`).
/// Địa chỉ và khóa đọc từ cấu hình `HDDT_*`, `QINVOICE_LINK`.
/// </summary>
public static class TcgHddtPublisher
{
    private const string Fn = "ErrHTC.VAT_TCGInvoice_Build_CalcForHDDTMultiX";
    private const string OutSite = "ErrHTC.CmSys_InvalidOutSite";

    // Các cột nguồn chép sang OS_Invoice_InvoiceTemp / OS_Invoice_InvoiceTempDtl (BizHTC.ConnHDDTDMS.cs.cs:1760-1890).
    private static readonly string[] TempFields =
    [
        "InvoiceCode", "MST", "NetworkID", "RefNo", "FormNo", "Sign", "SourceInvoiceCode", "PaymentMethodCode", "InvoiceType2",
        "InvoiceAdjType", "InvoiceDateUTC", "CustomerNNTCode", "CustomerNNTName", "CustomerNNTAddress", "CustomerNNTPhone",
        "CustomerNNTBankName", "CustomerNNTEmail", "CustomerNNTAccNo", "CustomerNNTBuyerName", "CustomerMST", "TInvoiceCode",
        "InvoiceNo", "EmailSend", "InvoiceFileSpec", "InvoiceFilePath", "InvoicePDFFilePath", "TotalValInvoice", "TotalValVAT",
        "TotalValPmt", "InvoiceVerifyCQTCode", "CurrencyCode", "CurrencyRate", "ValGoodsNotTaxable", "ValGoodsNotChargeTax",
        "ValGoodsVAT5", "ValVAT5", "ValGoodsVAT8", "ValVAT8", "ValGoodsVAT10", "ValVAT10", "NNTFullName", "NNTFullAdress",
        "NNTPhone", "NNTFax", "NNTEmail", "NNTWebsite", "NNTAccNo", "NNTBankName", "Remark", "InvoiceCF1", "InvoiceCF2",
        "InvoiceCF3", "InvoiceCF4", "InvoiceCF5", "InvoiceCF6", "InvoiceCF7", "InvoiceCF8", "InvoiceCF10", "OS_DMS_RefNo",
        "CreateDTimeUTC", "FlagChange", "FlagDeleteOutSite", "InvoiceStatus", "DeleteReason",
    ];
    private static readonly string[] TempDtlFields =
    [
        "InvoiceCode", "Idx", "NetworkID", "SpecCode", "SpecName", "ProductID", "ProductName", "VATRateCode", "VATRate",
        "UnitCode", "UnitName", "UnitPrice", "Qty", "DiscountRate", "ValTax", "InventoryCode", "ValInvoice", "ValDiscount",
        "Remark", "InvoiceDCF1", "InvoiceDCF2", "InvoiceDCF3", "InvoiceDCF4", "InvoiceDCF5",
    ];

    private sealed class PublishStop(int status, string code, string message) : Exception(message)
    {
        public int Status => status;
        public string Code => code;
    }

    private sealed record Batch(List<TcgHddtHeader> Headers, List<TcgHddtLine> Lines, Dictionary<string, decimal> InvoicedByVin);

    // ------------------------------------------------------------------ nơi gọi

    /// <summary>Gửi một hóa đơn (bảng Fin_*) sang QInvoice. Không đổi gì trong cơ sở dữ liệu.</summary>
    public static Task<TcgHddtResult> SendAsync(
        AppDbContext db, Guid orgId, DbConnection conn, string code, string? invoiceDate, string actor, HttpClient http, IConfiguration cfg)
        => GuardAsync(async () =>
        {
            var api = new Api(http, cfg);
            var (invoices, details) = await CalcAsync(await LoadFinAsync(db, orgId, conn, code, invoiceDate), api);
            var refId = await api.SaveTempAsync(invoices, details, actor);
            var link = cfg["QINVOICE_LINK"]?.Trim();
            // Nguồn còn nối tài khoản và mật khẩu QInvoice đảo ngược vào liên kết; ở web thì không đưa khóa ra trình duyệt.
            var launch = string.IsNullOrEmpty(link) ? null
                : $"{link}xosdmsrefidx={Uri.EscapeDataString(refId)}&xnkx={Uri.EscapeDataString(api.Config.NetworkTcg)}";
            return new(200, null, null, invoices, details, refId, launch);
        });

    /// <summary>`VAT_TCGInvoice_CalcBeforeAppr` nhánh duyệt trên bảng EF: chỉ tính, không lưu, không gửi hóa đơn tạm.</summary>
    public static Task<TcgHddtResult> CalcLegacyAsync(
        AppDbContext db, Guid orgId, IReadOnlyCollection<string> codes, HttpClient http, IConfiguration cfg)
        => GuardAsync(async () =>
        {
            var (invoices, details) = await CalcAsync(await LoadLegacyAsync(db, orgId, codes), new Api(http, cfg));
            return new(200, null, null, invoices, details);
        });

    private static async Task<TcgHddtResult> GuardAsync(Func<Task<TcgHddtResult>> run)
    {
        try { return await run(); }
        catch (PublishStop ex) { return new(ex.Status, ex.Code, ex.Message); }
    }

    // ------------------------------------------------------------------ đọc dữ liệu

    private static async Task<Batch> LoadFinAsync(AppDbContext db, Guid orgId, DbConnection conn, string code, string? invoiceDate)
    {
        var h = await QuerySingleAsync(conn, @"
            SELECT h.TCGInvoiceCode, h.VatTCGStatus, h.TCGInvoiceDate, h.FlagisHTC, h.SourceInvoiceCode, h.InvoiceAdjType,
                   h.Adj_DeleteReason, r.OS_HDDT_InvoiceCode AS RefOsCode
            FROM Fin_VAT_TCGInvoice h
            LEFT JOIN Fin_VAT_TCGInvoice r ON h.RefNo <> '' AND UPPER(r.TCGInvoiceCode) = UPPER(h.RefNo)
            WHERE h.TCGInvoiceCode = @c", ("@c", code))
            ?? throw new PublishStop(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceNotFound", $"Không tìm thấy hóa đơn TCG '{code}'.");
        var header = new TcgHddtHeader(S(h, "TCGInvoiceCode"), S(h, "VatTCGStatus"),
            string.IsNullOrWhiteSpace(invoiceDate) ? S(h, "TCGInvoiceDate") : invoiceDate,
            S(h, "FlagisHTC"), S(h, "SourceInvoiceCode"), S(h, "InvoiceAdjType"), S(h, "RefOsCode"), S(h, "Adj_DeleteReason"));

        var rows = await QueryRowsAsync(conn,
            "SELECT VIN, TCGUnitPrice, TCGVAT, BrandName FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c ORDER BY VIN",
            [("@c", code)]);
        var invoiced = await QueryRowsAsync(conn, @"
            SELECT d.VIN, d.TCGUnitPrice, h.InvoiceAdjType
            FROM Fin_VAT_TCGInvoiceDetail d INNER JOIN Fin_VAT_TCGInvoice h ON h.TCGInvoiceCode = d.TCGInvoiceCode
            WHERE d.TCGStatusDetail NOT IN ('R','C')
              AND UPPER(d.VIN) IN (SELECT UPPER(x.VIN) FROM Fin_VAT_TCGInvoiceDetail x WHERE x.TCGInvoiceCode = @c)", [("@c", code)]);

        return new([header],
            await WithCarsAsync(db, orgId, rows.Select(r => new TcgHddtLine(header.Code, Up(S(r, "VIN")), D(r, "TCGUnitPrice"), D(r, "TCGVAT"), S(r, "BrandName"))).ToList()),
            SumByVin(invoiced.Select(r => (S(r, "VIN"), D(r, "TCGUnitPrice"), (string?)S(r, "InvoiceAdjType")))));
    }

    private static async Task<Batch> LoadLegacyAsync(AppDbContext db, Guid orgId, IReadOnlyCollection<string> codes)
    {
        var invs = await db.VatTcgInvoices.AsNoTracking().Where(i => i.OrgId == orgId && codes.Contains(i.TCGInvoiceCode)).ToListAsync();
        var refNos = invs.Where(i => !string.IsNullOrWhiteSpace(i.RefNo)).Select(i => i.RefNo!).Distinct().ToList();
        var refs = (await db.VatTcgInvoices.AsNoTracking().Where(i => i.OrgId == orgId && refNos.Contains(i.TCGInvoiceCode)).ToListAsync())
            .ToLookup(i => i.TCGInvoiceCode, i => i.OS_HDDT_InvoiceCode);
        var headers = invs.Select(i => new TcgHddtHeader(i.TCGInvoiceCode, i.VatTCGStatus,
            i.TCGInvoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", i.FlagisHTC ?? "",
            i.SourceInvoiceCode, i.InvoiceAdjType, refs[i.RefNo ?? ""].FirstOrDefault(), i.Adj_DeleteReason)).ToList();

        var dtls = await db.VatTcgInvoiceDetails.AsNoTracking()
            .Where(d => d.OrgId == orgId && codes.Contains(d.TCGInvoiceCode)).OrderBy(d => d.Id).ToListAsync();
        var vins = dtls.Select(d => Up(d.VIN)).Distinct().ToList();
        var invoiced = await (from d in db.VatTcgInvoiceDetails
                              join i in db.VatTcgInvoices on new { d.OrgId, d.TCGInvoiceCode } equals new { i.OrgId, i.TCGInvoiceCode }
                              where d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C"
                              select new { d.VIN, d.TCGUnitPrice, i.InvoiceAdjType }).ToListAsync();

        return new(headers,
            await WithCarsAsync(db, orgId, dtls.Select(d => new TcgHddtLine(d.TCGInvoiceCode, Up(d.VIN), d.TCGUnitPrice, d.TCGVAT, d.BrandName)).ToList()),
            SumByVin(invoiced.Select(x => (x.VIN, x.TCGUnitPrice ?? 0m, x.InvoiceAdjType))));
    }

    /// <summary>Tổng giá đã lên hóa đơn chưa hủy của từng xe, điều chỉnh giảm mang dấu âm (BizHTC.HDDTIntergration.cs:17205-17245).</summary>
    private static Dictionary<string, decimal> SumByVin(IEnumerable<(string Vin, decimal Price, string? AdjType)> rows)
        => rows.GroupBy(r => Up(r.Vin)).ToDictionary(g => g.Key,
            g => g.Sum(r => Up(r.AdjType) == TcgInvoiceImportPricing.AdjDecrease ? -r.Price : r.Price));

    // Car_VIN, Mst_CarSpec, Mst_CarInvoice nối theo ActualSpec (:620-626).
    private static async Task<List<TcgHddtLine>> WithCarsAsync(AppDbContext db, Guid orgId, List<TcgHddtLine> lines)
    {
        var vins = lines.Select(l => l.Vin).Distinct().ToList();
        var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper())).ToListAsync())
            .ToLookup(c => Up(c.VIN));
        var codes = cars.SelectMany(g => g).Select(c => Up(c.ActualSpec)).Where(s => s != "").Distinct().ToList();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && codes.Contains(s.SpecCode.ToUpper())).ToListAsync())
            .ToLookup(s => Up(s.SpecCode));
        var carInvoices = (await db.CarInvoiceSpecs.AsNoTracking().Where(s => s.OrgId == orgId && codes.Contains(s.SpecCode.ToUpper())).ToListAsync())
            .ToLookup(s => Up(s.SpecCode));

        return lines.Select(l =>
        {
            var car = cars[l.Vin].FirstOrDefault();
            var spec = specs[Up(car?.ActualSpec)].FirstOrDefault();
            var carInvoice = carInvoices[Up(car?.ActualSpec)].FirstOrDefault();
            if (car is null || spec is null || carInvoice is null) return l;
            var name = Up(spec.AssemblyStatus) == "CKD" ? car.InvoiceSpecName : carInvoice.CarType;
            return l with
            {
                SpecCode = spec.SpecCode, EngineNo = car.EngineNo, CarPrice = car.TCGUnitPrice,
                SpecName = string.IsNullOrWhiteSpace(name) ? null : name.Trim() + ", mới 100%",
            };
        }).ToList();
    }

    // ------------------------------------------------------------------ kiểm và tính

    private static async Task<(JsonArray Invoices, JsonArray Details)> CalcAsync(Batch b, Api api)
    {
        Check(b);
        api.RequireConfig();
        var codes = await api.NewInvoiceCodesAsync(b.Headers.Select(h => h.Code));
        var (invoices, details) = Build(b.Headers, b.Lines, codes, api.Config.MstTcg, api.Config.NetworkTcg, api.Config.NetworkHtc, api.Config.TemplateTcg);
        return await api.CalcAsync(invoices, details, codes);
    }

    private static void Check(Batch b)
    {
        foreach (var h in b.Headers)
        {
            if (h.Status != "P")
                throw new PublishStop(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatTCGStatus",
                    $"Trạng thái mã tham chiếu TCG '{h.Code}' không hợp lệ ('{h.Status}'); chỉ phát hành hóa đơn trạng thái 'P'.");
            if (string.IsNullOrWhiteSpace(h.InvoiceDate))
                throw new PublishStop(400, Fn + "_Input_TCGInvoiceTblInvalid", $"Mã tham chiếu TCG '{h.Code}' chưa có ngày hóa đơn.");
            _ = ParseDate(h);
            if (b.Lines.All(l => l.Code != h.Code))
                throw new PublishStop(400, "ErrHTC.VAT_TCGInvoiceApprove_TableDetailBlank", $"Hóa đơn TCG '{h.Code}' không có xe nào.");
        }

        // Cả lô phải cùng MỘT pháp nhân mua, là HTC ('1') hoặc HTCLD ('2') (:803-829).
        var buyers = b.Headers.Select(h => h.FlagisHTC.Trim()).Distinct().ToList();
        if (buyers.Count != 1 || buyers[0] is not ("1" or "2"))
            throw new PublishStop(400, "ErrHTC.VAT_HTCLDInvoice_Build_CalcForHDDTMultiX_Input_HTCInvoiceTblFlagisHTC_NotIsHTCLD",
                "Các hóa đơn phát hành cùng lúc phải thuộc cùng một pháp nhân mua ('1' HTC hoặc '2' HTCLD).");

        foreach (var l in b.Lines)
        {
            if (l.SpecCode is null)
                throw new PublishStop(400, Fn + "_CarNotFound",
                    $"VIN '{l.Vin}' chưa có trong danh mục xe, hoặc spec thực tế chưa khai ở danh mục spec và danh mục loại xe hóa đơn.");
            if (string.IsNullOrWhiteSpace(l.SpecName))
                throw new PublishStop(400, "ErrHTC.VAT_HTCLDInvoice_Build_CalcForHDDTMultiX_Input_InvoiceSpecNameInvalid",
                    $"Không tìm thấy Loại xe xuất hóa đơn của VIN '{l.Vin}'.");
            if (l.CarPrice is { } price && b.InvoicedByVin.GetValueOrDefault(l.Vin) > price)
                throw new PublishStop(400, "ErrHTC.VAT_TCGInvoice_UpdTInvoicePrice_InvalidTInvoicePrice",
                    $"VIN '{l.Vin}' đã lên hóa đơn {b.InvoicedByVin[l.Vin]:N0} đồng, vượt giá TCG của xe {price:N0} đồng.");
        }
    }

    private static string ParseDate(TcgHddtHeader h)
        => DateTime.TryParseExact(h.InvoiceDate.Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy", "dd-MM-yyyy" },
               CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : throw new PublishStop(400, Fn + "_Input_TCGInvoiceTblInvalid",
                $"Ngày hóa đơn '{h.InvoiceDate}' của mã tham chiếu TCG '{h.Code}' không đúng định dạng (yyyy-MM-dd).");

    /// <summary>
    /// Hai bảng Invoice_Invoice, Invoice_InvoiceDtl (:575-790). Đơn giá = làm tròn(giá gồm VAT / (1 + VAT%)), thuế là phần còn lại;
    /// tổng đầu hóa đơn làm tròn lên, tiền hàng và thuế tách theo từng mức VAT.
    /// </summary>
    public static (JsonArray Invoices, JsonArray Details) Build(
        IReadOnlyList<TcgHddtHeader> headers, IReadOnlyList<TcgHddtLine> lines, IReadOnlyDictionary<string, string> invoiceCodes,
        string mstTcg, string networkTcg, string networkHtc, string templateTcg)
    {
        var calc = lines.Select(l =>
        {
            var price = l.UnitPrice ?? 0m;
            var goods = Math.Round(price / ((l.Vat ?? 0m) / 100m + 1m), 0, MidpointRounding.AwayFromZero);
            var rate = l.Vat switch { 10m => "VAT10", 8m => "VAT8", 5m => "VAT5", 0m => "VAT0", _ => "NoSubjectVAT" };
            return (Line: l, Goods: goods, Tax: price - goods, Rate: rate);
        }).ToList();

        var details = new JsonArray();
        foreach (var (l, goods, tax, rate) in calc)
            details.Add(new JsonObject
            {
                ["InvoiceCode"] = invoiceCodes[l.Code],
                ["Idx"] = details.Count,
                ["NetworkID"] = networkHtc, // nguồn ghi mạng HTC ở dòng dù đầu hóa đơn là mạng TCG (BizHTC.ConnHDDTDMS.cs.cs:863)
                ["SpecCode"] = l.SpecCode,
                ["SpecName"] = l.SpecName,
                ["ProductID"] = l.Vin,
                ["ProductName"] = l.Vin,
                ["VATRateCode"] = rate,
                ["VATRate"] = l.Vat,
                ["UnitCode"] = "CHIEC",
                ["UnitName"] = "chiếc",
                ["UnitPrice"] = goods,
                ["Qty"] = 1,
                ["DiscountRate"] = 0,
                ["ValDiscount"] = 0,
                ["ValTax"] = tax,
                ["InventoryCode"] = "",
                ["ValInvoice"] = goods,
                ["InvoiceDCF3"] = l.BrandName ?? "",
                ["InvoiceDCF4"] = l.Vin,
                ["InvoiceDCF5"] = l.EngineNo,
            });

        var invoices = new JsonArray();
        foreach (var h in headers)
        {
            var own = calc.Where(x => x.Line.Code == h.Code).ToList();
            decimal Goods(string rate) => own.Where(x => x.Rate == rate).Sum(x => x.Goods);
            decimal Tax(string rate) => own.Where(x => x.Rate == rate).Sum(x => x.Tax);
            var totalGoods = Math.Ceiling(own.Sum(x => x.Goods));
            var totalTax = Math.Ceiling(own.Sum(x => x.Tax));
            invoices.Add(new JsonObject
            {
                ["InvoiceCode"] = invoiceCodes[h.Code],
                ["MST"] = mstTcg,
                ["NetworkID"] = networkTcg,
                ["RefNo"] = string.IsNullOrWhiteSpace(h.RefOsCode) ? null : h.RefOsCode,
                ["SourceInvoiceCode"] = h.SourceInvoiceCode,
                ["InvoiceAdjType"] = h.InvoiceAdjType,
                ["PaymentMethodCode"] = "CK",
                ["InvoiceType2"] = "DMS",
                ["InvoiceDateUTC"] = ParseDate(h),
                ["CustomerNNTCode"] = h.FlagisHTC.Trim() switch { "1" => "HTC", "2" => "HTV", _ => "" },
                ["TInvoiceCode"] = templateTcg,
                ["TotalValInvoice"] = totalGoods,
                ["TotalValVAT"] = totalTax,
                ["TotalValPmt"] = totalGoods + totalTax,
                ["CurrencyCode"] = "VND",
                ["CurrencyRate"] = "1",
                ["ValGoodsNotTaxable"] = 0, // nguồn lọc `VATRateCode is null`, mà CASE luôn ra giá trị nên cột này luôn 0
                ["ValGoodsNotChargeTax"] = Goods("VAT0"),
                ["ValGoodsVAT5"] = Goods("VAT5"),
                ["ValVAT5"] = Tax("VAT5"),
                ["ValGoodsVAT8"] = Goods("VAT8"),
                ["ValVAT8"] = Tax("VAT8"),
                ["ValGoodsVAT10"] = Goods("VAT10"),
                ["ValVAT10"] = Tax("VAT10"),
                ["InvoiceCF10"] = 0,
                ["DeleteReason"] = h.DeleteReason,
            });
        }
        return (invoices, details);
    }

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();

    // ------------------------------------------------------------------ hệ thống HĐĐT

    private sealed record HddtConfig(
        string ApiUrl, string TokenId, string GwUser, string GwPassword, string WaUser, string WaPassword, string MasterNetworkId,
        string MstHtc, string MstTcg, string User, string Password, string NetworkHtc, string NetworkTcg, string TemplateTcg);

    private sealed class Api(HttpClient http, IConfiguration cfg)
    {
        private readonly List<string> _missing = [];
        private HddtConfig? _config;

        public HddtConfig Config => _config ??= new(
            Get("HDDT_API_URL"), cfg["HDDT_TOKEN_ID"]?.Trim() ?? "", Get("HDDT_GW_USER"), Get("HDDT_GW_PASSWORD"),
            Get("HDDT_WA_USER"), Get("HDDT_WA_PASSWORD"), Get("HDDT_MASTER_NETWORK_ID"), Get("HDDT_MST_HTC"), Get("HDDT_MST_TCG"),
            Get("HDDT_USER"), Get("HDDT_PASSWORD"), Get("HDDT_NETWORK_HTC"), Get("HDDT_NETWORK_TCG"), Get("HDDT_TEMPLATE_TCG"));

        private string Get(string key)
        {
            var value = cfg[key]?.Trim() ?? "";
            if (value == "") _missing.Add(key);
            return value;
        }

        public void RequireConfig()
        {
            _ = Config;
            if (_missing.Count > 0)
                throw new PublishStop(503, OutSite, $"Chưa cấu hình kết nối hóa đơn điện tử ({string.Join(", ", _missing)}) — chưa gửi hóa đơn nào.");
        }

        /// <summary>`WA_Seq_InvoiceCode_Get`: mỗi hóa đơn xin một số tra cứu trên mạng TCG.</summary>
        public async Task<Dictionary<string, string>> NewInvoiceCodesAsync(IEnumerable<string> tcgCodes)
        {
            var url = await NetworkUrlAsync(Config.MstTcg);
            var codes = new Dictionary<string, string>();
            foreach (var code in tcgCodes)
            {
                var body = Envelope(Config.NetworkTcg, Config.WaUser, Config.WaPassword);
                body["OrgID"] = Config.NetworkTcg;
                codes[code] = Remark(await PostAsync(url, "Seq", "WA_Seq_InvoiceCode_Get", body), "số tra cứu hóa đơn");
            }
            return codes;
        }

        /// <summary>`WA_OSDMS_Invoice_Invoice_Calc`: gửi qua mạng và tài khoản HTC, đúng như nguồn làm với cả hóa đơn TCG (:861-877).</summary>
        public async Task<(JsonArray Invoices, JsonArray Details)> CalcAsync(JsonArray invoices, JsonArray details, Dictionary<string, string> codes)
        {
            var body = Envelope(Config.MasterNetworkId, Config.User, Config.Password);
            body["Ft_RecordStart"] = "0";
            body["Ft_RecordCount"] = "100";
            body["Rt_Cols_Invoice_Invoice"] = "*";
            body["Rt_Cols_Invoice_InvoiceDtl"] = "*";
            body["Lst_Invoice_Invoice"] = invoices;
            body["Lst_Invoice_InvoiceDtl"] = details;
            var data = await PostAsync(await NetworkUrlAsync(Config.MstHtc), "InvoiceInvoice", "WA_OSDMS_Invoice_Invoice_Calc", body);

            var tcgCodes = codes.ToDictionary(x => x.Value, x => x.Key);
            var outInvoices = Rows(data, "Lst_Invoice_Invoice");
            var outDetails = Rows(data, "Lst_Invoice_InvoiceDtl");
            foreach (var row in outInvoices)
                row!["OS_DMS_RefNo"] = tcgCodes.GetValueOrDefault(Text(row["InvoiceCode"]));
            if (codes.Values.Any(c => outInvoices.All(r => Text(r!["InvoiceCode"]) != c) || outDetails.All(r => Text(r!["InvoiceCode"]) != c)))
                throw new PublishStop(502, OutSite, "Hệ thống hóa đơn điện tử trả về thiếu hóa đơn đã gửi tính; chưa gửi hóa đơn nào sang QInvoice.");
            return (outInvoices, outDetails);
        }

        /// <summary>`WA_OS_Invoice_InvoiceTemp_Save`: lưu hóa đơn tạm để ký và phát hành trên QInvoice; trả mã lô OS_DMS_RefID.</summary>
        public async Task<string> SaveTempAsync(JsonArray invoices, JsonArray details, string actor)
        {
            var refId = DateTime.Now.ToString("yyyyMMdd.HHmmss.ffff", CultureInfo.InvariantCulture);
            var body = Envelope(Config.MasterNetworkId, Config.User, Config.Password);
            body["Lst_OS_Invoice_InvoiceTemp"] = Copy(invoices, TempFields, o =>
            {
                o["InvoiceCF9"] = "2";
                o["OS_DMS_RefID"] = refId;
                o["CreateBy"] = actor;
                o["IssuedBy"] = actor;
            });
            body["Lst_OS_Invoice_InvoiceTempDtl"] = Copy(details, TempDtlFields, _ => { });
            await PostAsync(await NetworkUrlAsync(Config.MstHtc), "OSInvoiceInvoiceTemp", "WA_OS_Invoice_InvoiceTemp_Save", body);
            return refId;
        }

        /// <summary>`WA_MstSv_Mst_Network_GetByMST`: tra địa chỉ dịch vụ hóa đơn của một mã số thuế.</summary>
        private async Task<string> NetworkUrlAsync(string mst)
        {
            var body = Envelope(Config.MasterNetworkId, Config.WaUser, Config.WaPassword);
            body["MstSv_Mst_Network"] = new JsonObject { ["MST"] = mst };
            return Remark(await PostAsync(Config.ApiUrl, "MstSvMstNetwork", "WA_MstSv_Mst_Network_GetByMST", body), "địa chỉ dịch vụ hóa đơn");
        }

        private JsonObject Envelope(string networkId, string user, string password) => new()
        {
            ["Tid"] = DateTime.Now.ToString("yyyyMMdd.HHmmss.ffffff", CultureInfo.InvariantCulture),
            ["TokenID"] = Config.TokenId,
            ["NetworkID"] = networkId,
            ["GwUserCode"] = Config.GwUser,
            ["GwPassword"] = Config.GwPassword,
            ["WAUserCode"] = user,
            ["WAUserPassword"] = password,
        };

        private async Task<JsonObject> PostAsync(string baseUrl, string service, string function, JsonObject body)
        {
            if (!Uri.TryCreate($"{baseUrl.TrimEnd('/')}/api/{service}/{function}", UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
                throw new PublishStop(502, OutSite, $"Địa chỉ dịch vụ hóa đơn điện tử không hợp lệ (bước {function}).");

            JsonObject? reply = null;
            var ok = false;
            try
            {
                using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var res = await http.PostAsync(url, content);
                ok = res.IsSuccessStatusCode;
                reply = JsonNode.Parse(await res.Content.ReadAsStringAsync(), new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }

            var data = reply?["Data"] as JsonObject;
            if (ok && data is not null && reply!["Success"] is JsonValue success && success.TryGetValue(out bool done) && done) return data;

            // Chỉ báo mã lỗi: danh sách tham số lỗi của hệ thống ngoài có thể kèm tài khoản, mật khẩu.
            var code = Text(SysInfo(data)?["ErrorCode"]);
            throw new PublishStop(502, OutSite, code == ""
                ? $"Không nhận được xác nhận của hệ thống hóa đơn điện tử ở bước {function}. Hóa đơn vẫn ở trạng thái 'P'."
                : $"Hệ thống hóa đơn điện tử báo lỗi ở bước {function}: {code}. Hóa đơn vẫn ở trạng thái 'P'.");
        }

        private static JsonObject? SysInfo(JsonObject? data)
            => ((data?["c_K_DT_Sys"] as JsonObject)?["Lst_c_K_DT_SysInfo"] as JsonArray)?.FirstOrDefault() as JsonObject;

        private static string Remark(JsonObject data, string what)
            => Text(SysInfo(data)?["Remark"]) is { Length: > 0 } remark ? remark
                : throw new PublishStop(502, OutSite, $"Hệ thống hóa đơn điện tử không trả {what}.");

        private static string Text(JsonNode? node) => node?.ToString().Trim() ?? "";

        private static JsonArray Rows(JsonObject data, string name)
            => new(((data[name] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>()).Select(r => r.DeepClone()).ToArray());

        private static JsonArray Copy(JsonArray rows, string[] fields, Action<JsonObject> extra)
        {
            var result = new JsonArray();
            foreach (var row in rows.OfType<JsonObject>())
            {
                var o = new JsonObject();
                foreach (var f in fields) o[f] = row[f]?.DeepClone();
                extra(o);
                result.Add(o);
            }
            return result;
        }
    }
}
