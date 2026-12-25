using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Phụ lục hợp đồng DMS40 của xe, dùng để tách hóa đơn đặc biệt.</summary>
public sealed record HtcInvoiceCreateContract(string No, string Status, string BankCodeMD, string DcpType);

/// <summary>Dữ liệu hệ thống của một VIN trước khi lập hóa đơn. VinRow = `Car_VIN`, CarRow = `Car_Car` (null khi VIN chưa map).</summary>
public sealed record HtcInvoiceCarFacts(
    string VIN, CarVinMaster? VinRow, CarVinMaster? CarRow, bool HasSetup, bool FlagHtmv, bool FlagTcg,
    string ActiveInvoice, string PendingInvoice, bool HasTcgInvoice, bool HasDocReq, bool HasConfirmedDelivery, bool HasApprovedDelivery);

/// <summary>Xe đã qua kiểm tra. SignedPrice còn DẤU (âm = điều chỉnh giảm).</summary>
public sealed record HtcInvoiceCreateLine(
    string VIN, CarVinMaster VinRow, CarVinMaster CarRow, decimal Vat, string BankCode, string GuaranteeType,
    decimal SignedPrice, string BrandName, string CarType, HtcInvoiceCreateContract? Contract)
{
    public string Dealer => HtcInvoiceImportRules.Std(CarRow.DealerCode);
}

/// <summary>
/// Quy tắc lập hóa đơn HTC: điều kiện chặn từng xe theo `VAT_HTCInvoiceCreateX_20201210` (BizHTC.HDDTIntergration.cs:3337),
/// tách hóa đơn và tính tiền theo `FrmNewHTCInvoice` (.cs:796-1391, 1640-1670).
/// </summary>
public static class HtcInvoiceCreateRules
{
    private static string Std(string? s) => HtcInvoiceImportRules.Std(s);

    /// <summary>Ném lỗi ở điều kiện đầu tiên không đạt. dealer rỗng = lấy đại lý của xe.</summary>
    public static void CheckCar(HtcInvoiceCarFacts f, string dealer, string flagisHtc, string source, bool special)
    {
        if (f.VinRow is null) throw Bad("CommonAppData_CarVINNotFound", $"Không tìm thấy xe VIN '{f.VIN}'.");
        if (!f.HasSetup)
            throw Bad("CommonAppData_Mst_InvoiceSetupNotFound", $"Model '{f.VinRow.ModelCode}' của xe VIN '{f.VIN}' chưa khai báo điều kiện xuất hóa đơn.");
        // Nguồn chặn cả khi cờ trống/'0' mà model cần hóa đơn TCG; app chưa ghi cờ lúc lập hóa đơn TCG nên chỉ chặn khi cờ đã có và khác,
        // phần còn lại do kiểm hóa đơn TCG bên dưới giữ.
        var legal = Std(f.VinRow.FlagisHTC);
        if (legal is "1" or "2" && legal != flagisHtc)
            throw Bad("CommonAppData_CarVINNotFound", $"Pháp nhân của xe VIN '{f.VIN}' là '{legal}', không khớp pháp nhân '{flagisHtc}' trên hóa đơn.");
        if (f.CarRow is null) throw Bad("VAT_HTCInvoiceCreate_VINUnMap", $"VIN '{f.VIN}' chưa được map với xe đặt hàng.");
        var carDealer = Std(f.CarRow.DealerCode);
        if (carDealer.Length == 0 || (Std(dealer).Length > 0 && carDealer != Std(dealer)))
            throw Bad("VAT_HTCInvoiceCreate_InvalidDealerCode",
                $"Xe VIN '{f.VIN}' thuộc đại lý '{carDealer}', không khớp đại lý '{Std(dealer)}' trên hóa đơn.");
        if (source == HtcInvoiceImportRules.Root && f.ActiveInvoice.Length > 0)
            throw Bad("VAT_HTCInvoiceCreate_ExistHTCInvoice", $"Xe VIN '{f.VIN}' đã thuộc hóa đơn HTC hiệu lực '{f.ActiveInvoice}'.");
        if (f.FlagHtmv && string.IsNullOrWhiteSpace(f.VinRow.InvoiceNoFactory))
            throw Bad("myCheck_Mst_InvoiceSetup_FlagInvoiceHTMV_InvoiceNoFactoryNotNull", $"Xe VIN '{f.VIN}' chưa có số hóa đơn nhà máy.");
        if (f.FlagTcg && !f.HasTcgInvoice)
            throw Bad("myCheck_Mst_InvoiceSetup_FlagInvoiceTCG_TCGInvoiceNotExist", $"Xe VIN '{f.VIN}' chưa có hóa đơn TCG xuất cho HTC đã duyệt.");
        if (!special && !f.HasDocReq)
            throw Bad("VAT_HTCInvoiceCreate_CarDocReqNotExist", $"Xe VIN '{f.VIN}' chưa có đề nghị giấy tờ ở trạng thái A1, A2 hoặc F.");
        if (special && !f.HasConfirmedDelivery)
            throw Bad("VAT_HTCInvoiceCreate_Car_DeliveryOrderNotExist", $"Xe VIN '{f.VIN}' chưa có lệnh xuất xe A2 đã xác nhận.");
        if (Std(f.VinRow.TypeCB) == "Y" && (string.IsNullOrWhiteSpace(f.VinRow.CabinCONo) || string.IsNullOrWhiteSpace(f.VinRow.CabinInvoiceNo)))
            throw Bad("VAT_HTCInvoiceCreate", $"Xe đóng thùng VIN '{f.VIN}' chưa có số nguồn gốc thùng hoặc số hóa đơn thùng.");
        if (!f.HasApprovedDelivery)
            throw Bad("CarDocReqCreateDealer_NotFoundCDODA2", $"Xe VIN '{f.VIN}' chưa có lệnh xuất xe đã duyệt (A2/F).");
        if (source != HtcInvoiceImportRules.Root && f.PendingInvoice.Length > 0)
            throw Bad("VAT_HTCInvoice_VINExistInvoicePending", $"Xe VIN '{f.VIN}' đang có hóa đơn chờ duyệt '{f.PendingInvoice}'.");
    }

    /// <summary>Thiết bị phải thuộc xe trên hóa đơn và mỗi xe chỉ có một dòng cho mỗi loại thiết bị.</summary>
    public static void CheckDevices(IReadOnlyCollection<string> vins, IEnumerable<string> deviceRowVins, IReadOnlyCollection<FinHtcInvoiceDeviceDto> devices)
    {
        var orphan = deviceRowVins.Concat(devices.Select(x => Std(x.VIN))).FirstOrDefault(v => !vins.Contains(v));
        if (orphan is not null)
            throw Bad("VAT_HTCInvoiceCreate", $"Thiết bị gắn với VIN '{orphan}' không nằm trong danh sách xe của hóa đơn.");
        var dup = devices.GroupBy(x => (Vin: Std(x.VIN), Type: Std(x.DeviceTypeCode))).FirstOrDefault(x => x.Count() > 1);
        if (dup is not null)
            throw Bad("VAT_HTCInvoiceCreate_DuplicateKeyDeviceDetail", $"Xe VIN '{dup.Key.Vin}' bị trùng loại thiết bị '{dup.Key.Type}'.");
    }

    /// <summary>Tách xe thành các hóa đơn; hóa đơn thay thế luôn là một hóa đơn.</summary>
    public static List<List<HtcInvoiceCreateLine>> Split(IReadOnlyCollection<HtcInvoiceCreateLine> lines, string source, bool special)
        => source == HtcInvoiceImportRules.Replace
            ? [lines.ToList()]
            : lines.GroupBy(x => (x.Vat, x.Dealer, x.BankCode, x.GuaranteeType, Sub: SubKey(x, source, special))).Select(g => g.ToList()).ToList();

    private static string SubKey(HtcInvoiceCreateLine x, string source, bool special)
    {
        if (source == HtcInvoiceImportRules.Adj) return x.SignedPrice > 0m ? "+" : "-";
        if (Std(x.CarRow.FlagTestCar) == "1") return $"TEST|{x.VIN}";
        if (!special) return "";
        if (x.Contract is not { No.Length: > 0 } c) return $"NOCTR|{x.VIN}";
        if (c.Status != "S") return $"CTR|{c.BankCodeMD}|{c.No}";
        return c.DcpType switch
        {
            "100" => $"100|{c.BankCodeMD}",
            { Length: > 0 } when c.BankCodeMD == "DEALER" => $"100|{c.BankCodeMD}",
            "CBU.BL" or "CKD.BL" => $"BL|{c.BankCodeMD}",
            "CBU.LC" or "CKD.LC" => $"LC|{c.BankCodeMD}",
            "TCG.BL" => "TCGBL",
            // Nguồn lặng lẽ bỏ xe này khỏi mọi hóa đơn; báo lỗi để người dùng biết.
            _ => throw Bad("VAT_HTCInvoiceCreate", $"Hợp đồng '{c.No}' của xe VIN '{x.VIN}' có phương thức thanh toán '{c.DcpType}' chưa hỗ trợ xuất hóa đơn.")
        };
    }

    /// <summary>UnitPriceActual đã gồm VAT và thiết bị: trừ thiết bị rồi mới tách thuế.</summary>
    public static (decimal UnitPrice, decimal DonGia, decimal Tax) Amounts(decimal signedPrice, decimal vat, decimal devicePriceVat)
    {
        var price = Math.Abs(signedPrice);
        var vatUnit = price - devicePriceVat;
        var donGia = vatUnit / (1m + vat * 0.01m);
        return (Round(price), Round(donGia), Round(vatUnit - donGia));
    }

    public static decimal Round(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);

    internal static HtcInvoiceImportException Bad(string code, string message) => new("ErrHTC." + code, message);
}

/// <summary>Đọc dữ liệu, kiểm và ghi hóa đơn HTC. Mọi hàm chạy trong transaction của endpoint.</summary>
internal static class HtcInvoiceCreator
{
    private static readonly string[] DocStatuses = ["A1", "A2", "F"];

    private static string Std(string? s) => HtcInvoiceImportRules.Std(s);
    private static string S(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.S(row, key);
    private static decimal D(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.D(row, key);

    /// <summary>Trả về mã các hóa đơn đã tạo; mã đầu tiên là <paramref name="code"/>.</summary>
    internal static async Task<List<string>> CreateAsync(
        AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, FinHtcInvoiceCreateDto dto, string code,
        string flagisHtc, (string Name, string Address, string TaxCode) seller, string actor, string now)
    {
        var source = Std(dto.SourceInvoiceCode) switch { "" => HtcInvoiceImportRules.Root, "ADJ" => HtcInvoiceImportRules.Adj, var x => x };
        if (source is not (HtcInvoiceImportRules.Root or HtcInvoiceImportRules.Replace or HtcInvoiceImportRules.Adj))
            throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate_InvalidSourceInvoiceCode", $"Loại hóa đơn '{source}' không hợp lệ.");
        if (source != HtcInvoiceImportRules.Root && string.IsNullOrWhiteSpace(dto.RefNo))
            throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate_InvalidRefNo", "Hóa đơn thay thế/điều chỉnh phải có mã hóa đơn tham chiếu (RefNo).");
        var special = dto.FlagInvoice?.Trim() == "0";

        var inputs = dto.Details!.Where(x => x.IsDeviceRow != 1).ToDictionary(x => Std(x.VIN));
        if (inputs.Count == 0)
            throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate_TableDetailBeBlank", "Danh sách xe trên hóa đơn không được rỗng.");
        var deviceRows = dto.Details!.Where(x => x.IsDeviceRow == 1).ToLookup(x => Std(x.VIN));
        var devices = (dto.DeviceDetails ?? []).ToLookup(x => Std(x.VIN));
        HtcInvoiceCreateRules.CheckDevices(inputs.Keys, deviceRows.Select(x => x.Key), dto.DeviceDetails ?? []);

        var facts = await LoadFactsAsync(db, conn, tx, orgId, inputs.Keys.ToList());
        foreach (var f in facts) HtcInvoiceCreateRules.CheckCar(f, dto.DealerCode ?? "", flagisHtc, source, special);
        await CheckDealersAsync(db, orgId, facts.Select(f => Std(f.CarRow!.DealerCode)).Distinct().ToList());
        var lines = new List<HtcInvoiceCreateLine>();
        foreach (var f in facts) lines.Add(await BuildLineAsync(db, conn, tx, orgId, f, inputs[f.VIN], dto.VAT, source));

        var groups = HtcInvoiceCreateRules.Split(lines, source, special);
        var single = groups.Count == 1;                                         // số hóa đơn chỉ thuộc về một hóa đơn
        var oneDealer = lines.Select(x => x.Dealer).Distinct().Count() == 1;    // thông tin người mua là của một đại lý
        var codes = new List<string>();
        foreach (var grp in groups)
        {
            var first = grp[0];
            var invCode = codes.Count == 0 ? code : $"{code}-{codes.Count + 1:D2}";
            if (await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                    "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", invCode)) is not null)
                throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate_InvalidHTCInvoiceCode", $"Mã hóa đơn '{invCode}' đã tồn tại.");
            var adjType = source != HtcInvoiceImportRules.Adj ? HtcInvoiceImportRules.Normal
                : first.SignedPrice > 0m ? HtcInvoiceImportRules.AdjIncrease : HtcInvoiceImportRules.AdjDecrease;

            var refCode = dto.RefNo?.Trim() ?? "";
            if (source != HtcInvoiceImportRules.Root)
            {
                var key = new HtcInvoiceImportKey("", "", first.Dealer, "", first.Vat, first.BankCode, "", source, adjType, Std(refCode));
                refCode = await HtcInvoiceImportStore.CheckGroupAsync(conn, tx,
                    grp.Select(x => new HtcInvoiceImportLine(key, x.VIN, x.CarRow, x.SignedPrice, x.BrandName, x.CarType)).GroupBy(x => x.Key).Single(),
                    checkNo: false);   // lập tay thì số hóa đơn nhập sau
            }

            decimal goods = 0m, total = 0m;
            foreach (var x in grp)
            {
                decimal devicePrice = 0m, devicePriceVat = 0m;
                foreach (var (price, vat) in devices[x.VIN].Select(d => (d.Price ?? 0m, d.VAT ?? x.Vat))
                             .Concat(deviceRows[x.VIN].Select(d => (d.DonGia ?? d.HTCUnitPrice ?? 0m, d.HTCVAT ?? x.Vat))))
                {
                    devicePrice += price;
                    devicePriceVat += price + HtcInvoiceCreateRules.Round(price * vat / 100m);
                }
                var (unitPrice, donGia, tax) = HtcInvoiceCreateRules.Amounts(x.SignedPrice, x.Vat, devicePriceVat);
                if (donGia < 0m)
                    throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate", $"Giá thiết bị của xe VIN '{x.VIN}' ({devicePriceVat:N0}) vượt giá xuất hóa đơn ({unitPrice:N0}).");
                goods += donGia + devicePrice;
                total += unitPrice;
                await InsertCarAsync(conn, tx, invCode, x, inputs[x.VIN], unitPrice, donGia, tax, now, actor);
                foreach (var d in deviceRows[x.VIN]) await InsertDeviceRowAsync(conn, tx, invCode, x, d);
                foreach (var d in devices[x.VIN]) await InsertDeviceAsync(conn, tx, invCode, x, d);
            }

            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_VAT_HTCInvoice
                (HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate, InvoiceIDCode, InvoiceIDType,
                 DealerCode, CompanyName, CompanyAddress, TaxCode, BuyerName, BuyerBankAccount, PaymentMethod,
                 FlagisHTC, SellerName, SellerAddress, SellerTaxCode, VatHTCStatus,
                 VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                 SourceInvoiceCode, SourceInvoiceName, InvoiceAdjType, RefNo, OS_HDDT_InvoiceCode,
                 InvoicePrintNo, Adj_DeleteReason, BeforeAdj_DeleteRemark, AfterAdj_DeleteRemark, FlagInvoice, BankCode,
                 CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, LogLUDateTime, LogLUBy)
                VALUES (@HTCInvoiceCode, @HTCInvoiceNo, @HTCInvoiceDate, @InvoiceIDCode, 'HTC',
                        @DealerCode, @CompanyName, @CompanyAddress, @TaxCode, @BuyerName, @BuyerBankAccount, @PaymentMethod,
                        @FlagisHTC, @SellerName, @SellerAddress, @SellerTaxCode, 'P',
                        @VAT, @CONGTIEN_HANG, @CONGTIEN_THUEGTGT, @CONGTIEN_TT,
                        @SourceInvoiceCode, @SourceInvoiceName, @InvoiceAdjType, @RefNo, @OS_HDDT_InvoiceCode,
                        @InvoicePrintNo, '', '', '', @FlagInvoice, @BankCode,
                        @Now, @Actor, '', '', @Now, @Actor)",
                ("@HTCInvoiceCode", invCode),
                ("@HTCInvoiceNo", single ? dto.HTCInvoiceNo?.Trim() ?? "" : ""),
                ("@HTCInvoiceDate", dto.HTCInvoiceDate?.Trim() ?? now[..10]),
                ("@InvoiceIDCode", dto.InvoiceIDCode?.Trim() ?? "AA/22E"),
                ("@DealerCode", first.CarRow.DealerCode!.Trim()),
                ("@CompanyName", oneDealer ? dto.CompanyName?.Trim() ?? "" : ""),
                ("@CompanyAddress", oneDealer ? dto.CompanyAddress?.Trim() ?? "" : ""),
                ("@TaxCode", oneDealer ? dto.TaxCode?.Trim() ?? "" : ""),
                ("@BuyerName", oneDealer ? dto.BuyerName?.Trim() ?? "" : ""),
                ("@BuyerBankAccount", oneDealer ? dto.BuyerBankAccount?.Trim() ?? "" : ""),
                ("@PaymentMethod", string.IsNullOrWhiteSpace(dto.PaymentMethod) ? "CK" : dto.PaymentMethod.Trim()),
                ("@FlagisHTC", flagisHtc), ("@SellerName", seller.Name), ("@SellerAddress", seller.Address), ("@SellerTaxCode", seller.TaxCode),
                ("@VAT", first.Vat), ("@CONGTIEN_HANG", goods), ("@CONGTIEN_THUEGTGT", total - goods), ("@CONGTIEN_TT", total),
                ("@SourceInvoiceCode", source),
                ("@SourceInvoiceName", string.IsNullOrWhiteSpace(dto.SourceInvoiceName) ? "Hóa đơn gốc" : dto.SourceInvoiceName.Trim()),
                ("@InvoiceAdjType", adjType), ("@RefNo", refCode),
                ("@OS_HDDT_InvoiceCode", single ? dto.OS_HDDT_InvoiceCode?.Trim() ?? "" : ""),
                ("@InvoicePrintNo", single ? dto.InvoicePrintNo?.Trim() ?? "" : ""),
                ("@FlagInvoice", string.IsNullOrWhiteSpace(dto.FlagInvoice) ? "1" : dto.FlagInvoice.Trim()),
                ("@BankCode", first.BankCode), ("@Now", now), ("@Actor", actor));

            if (source == HtcInvoiceImportRules.Replace)
            {
                await HtcInvoiceImportStore.CancelReplacedAsync(conn, tx, refCode, now, actor);
                await HtcInvoiceCarList.RemoveFinAsync(conn, tx, orgId, refCode);
            }
            codes.Add(invCode);
        }

        await UpdateCarsAsync(db, conn, tx, facts, source, flagisHtc, actor);
        return codes;
    }

    private static async Task CheckDealersAsync(AppDbContext db, Guid orgId, List<string> codes)
    {
        var dealers = await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId && codes.Contains(d.DealerCode.ToUpper())).ToListAsync();
        foreach (var code in codes)
        {
            var dealer = dealers.FirstOrDefault(d => Std(d.DealerCode) == code)
                ?? throw HtcInvoiceCreateRules.Bad("CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{code}'.");
            // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
            if ((string.IsNullOrWhiteSpace(dealer.FlagActive) ? dealer.Status : dealer.FlagActive) != "1")
                throw HtcInvoiceCreateRules.Bad("CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{code}' đã ngừng hoạt động.");
        }
    }

    private static async Task<List<HtcInvoiceCarFacts>> LoadFactsAsync(AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, List<string> vins)
    {
        var rows = await db.CarVinMasters
            .Where(x => x.OrgId == orgId && (vins.Contains(x.VIN.ToUpper()) || (x.MappedVin != null && vins.Contains(x.MappedVin.ToUpper()))))
            .OrderBy(x => x.Id).ToListAsync();
        var keys = vins.Concat(rows.Select(x => Std(x.CarId))).Where(x => x.Length > 0).Distinct().ToList();

        // Đề nghị TCG nằm ở bảng riêng trong nguồn (Car_DocReqTCGList) nên không tính.
        var docs = (await (from d in db.DocReqCars
                           join h in db.DocReqs on d.DocReqId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG"
                               && vins.Contains(d.Vin.ToUpper()) && DocStatuses.Contains(d.DRDtlStatus)
                           select d.Vin).ToListAsync())
            .Concat(await (from d in db.CarDocRequestCars
                           join h in db.CarDocRequests on d.RequestId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG"
                               && keys.Contains(d.CarId.ToUpper()) && DocStatuses.Contains(d.DRDtlStatus ?? h.Status)
                           select d.CarId).ToListAsync())
            .Select(Std).ToHashSet();
        var deliveries = await (from d in db.DeliveryOrderCars
                                join h in db.DeliveryOrders on d.DoId equals h.Id
                                where d.OrgId == orgId && h.OrgId == orgId && (h.Status == "A2" || h.Status == "F")
                                    && (vins.Contains(d.Vin.ToUpper()) || (d.DeliveryVIN != null && vins.Contains(d.DeliveryVIN.ToUpper()))
                                        || (d.CarId != null && keys.Contains(d.CarId.ToUpper())))
                                select new { d.Vin, d.DeliveryVIN, d.CarId, d.ConfirmStatus, h.Status }).ToListAsync();
        var tcgVins = (await db.VatTcgInvoiceDetails
                .Where(x => x.OrgId == orgId && vins.Contains(x.VIN.ToUpper()) && x.TCGStatusDetail != "R" && x.TCGStatusDetail != "C" && x.TCGStatusDetail != "P")
                .Select(x => x.VIN).ToListAsync()).Select(Std).ToHashSet();

        var result = new List<HtcInvoiceCarFacts>();
        foreach (var vin in vins)
        {
            var vinRow = rows.FirstOrDefault(x => Std(x.VIN) == vin);
            var carRow = rows.FirstOrDefault(x => Std(x.MappedVin) == vin) ?? (vinRow is not null && IsOwnCar(vinRow) ? vinRow : null);
            var carId = Std(carRow?.CarId);
            bool Mine(string? key) => Std(key) is { Length: > 0 } k && (k == vin || k == carId);

            var model = Std(vinRow?.ModelCode);
            var setup = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT FlagInvoiceHTMV, FlagInvoiceTCG FROM Fin_Mst_InvoiceSetup WHERE UPPER(ModelCode) = @m", ("@m", model));
            var setupEf = setup is not null ? null
                : await db.InvoiceSetups.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.FlagActive == "1" && x.ModelCode.ToUpper() == model);
            var pending = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE UPPER(VIN) = @v AND HTCStatusDetail = 'P' AND IsDeviceRow = 0", ("@v", vin));
            var tcg = tcgVins.Contains(vin) || await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoiceDetail WHERE UPPER(VIN) = @v AND TCGStatusDetail NOT IN ('R','C','P')", ("@v", vin)) is not null;
            var mine = deliveries.Where(x => Mine(x.Vin) || Mine(x.DeliveryVIN) || Mine(x.CarId)).ToList();

            result.Add(new HtcInvoiceCarFacts(vin, vinRow, carRow, setup is not null || setupEf is not null,
                (setup is null ? setupEf?.FlagInvoiceHTMV : S(setup, "FlagInvoiceHTMV")) == "1",
                (setup is null ? setupEf?.FlagInvoiceTCG : S(setup, "FlagInvoiceTCG")) == "1",
                await HtcSpecialInvoiceGuard.FindHtcInvoiceAsync(db, conn, tx, orgId, vin) ?? "",
                pending is null ? "" : S(pending, "HTCInvoiceCode"),
                tcg, docs.Contains(vin) || (carId.Length > 0 && docs.Contains(carId)),
                mine.Any(x => x.Status == "A2" && x.ConfirmStatus is "A" or "F"), mine.Count > 0));
        }
        return result;
    }

    // App gộp Car_Car và Car_VIN: dòng VIN rảnh, hoặc dòng mà cột VIN chỉ là mã xe, chưa phải xe đã map.
    private static bool IsOwnCar(CarVinMaster c)
        => string.IsNullOrWhiteSpace(c.MappedVin) && c.VINFreeStatus != "1" && (c.VINFreeStatus == "0" || Std(c.VIN) != Std(c.CarId));

    private static async Task<HtcInvoiceCreateLine> BuildLineAsync(
        AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, HtcInvoiceCarFacts f, FinHtcInvoiceDetailDto input, decimal? headerVat, string source)
    {
        var (vin, vinRow, car) = (f.VIN, f.VinRow!, f.CarRow!);
        var carId = Std(car.CarId);

        var price = car.UnitPriceActual ?? 0m;
        if (source == HtcInvoiceImportRules.Adj)
        {
            var invoiced = await HtcInvoiceImportStore.InvoicedLinesAsync(conn, tx, vin);
            price -= invoiced.Count > 0 ? HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: true) : car.TInvoicePrice ?? 0m;
        }
        if (price == 0m)
            throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoice_ImportX_Car_Car_InvalidValues", source == HtcInvoiceImportRules.Adj
                ? $"Xe VIN '{vin}' không có chênh lệch giữa đơn giá thực tế và giá đã xuất hóa đơn, không thể điều chỉnh."
                : $"Đơn giá thực tế của xe VIN '{vin}' bằng 0, không thể xuất hóa đơn.");

        var spec = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
            "SELECT VehiclesType, CarType, VAT FROM Fin_Mst_CarInvoice WHERE UPPER(SpecCode) = @s", ("@s", Std(vinRow.ActualSpec)));
        var vat = (spec is null ? input.HTCVAT ?? headerVat : D(spec, "VAT"))
            ?? throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate", $"Xe VIN '{vin}' chưa khai báo thuế suất.");

        var guarantees = await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, @"
            SELECT DISTINCT g.GuaranteeNo, g.BankCode, g.GuaranteeType
            FROM Fin_Pmt_GuaranteeDetail d
            INNER JOIN Fin_Pmt_Guarantee g ON d.GuaranteeNo = g.GuaranteeNo
            WHERE (UPPER(d.VIN) = @vin OR (@car <> '' AND UPPER(d.CarID) = @car))
              AND d.GrtDetailStatus NOT IN ('R','C') AND g.GuaranteeStatus NOT IN ('R','C')", ("@vin", vin), ("@car", carId));
        if (guarantees.Count > 1)
            throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoiceCreate_DuplicateKeyDetail",
                $"Xe VIN '{vin}' đang thuộc nhiều bảo lãnh còn hiệu lực: {string.Join(", ", guarantees.Select(g => S(g, "GuaranteeNo")))}.");
        var bank = guarantees.Count == 1 ? Std(S(guarantees[0], "BankCode")) : "";

        var brand = string.IsNullOrWhiteSpace(input.BrandName) ? spec is null ? "" : S(spec, "VehiclesType") : input.BrandName.Trim();
        var carType = string.IsNullOrWhiteSpace(input.CarType) ? spec is null ? "" : S(spec, "CarType") : input.CarType.Trim();
        // Xe đóng thùng lấy Loại xe theo số GCN thùng.
        if (Std(vinRow.TypeCB) == "Y" && !string.IsNullOrWhiteSpace(vinRow.CabinCertificateNo)
            && await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT CarType FROM Fin_Mst_CabinCertificate WHERE UPPER(CabinCertificateNo) = @c AND FlagActive = '1'",
                ("@c", Std(vinRow.CabinCertificateNo))) is { } cabin)
            carType = S(cabin, "CarType").Trim();

        return new HtcInvoiceCreateLine(vin, vinRow, car, vat, bank.Length == 0 ? "DEALER" : bank,
            guarantees.Count == 1 ? Std(S(guarantees[0], "GuaranteeType")) : "", price, brand, carType,
            await LoadContractAsync(db, conn, tx, orgId, vin, carId));
    }

    // Phụ lục hợp đồng có ở cả bảng Fin_* lẫn bảng EF; một xe nhiều phụ lục thì lấy số mới nhất còn hiệu lực.
    private static async Task<HtcInvoiceCreateContract?> LoadContractAsync(AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, string vin, string carId)
    {
        var keys = new[] { vin, carId };
        var found = (await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, @"
                SELECT c.DlrCtrNo, c.DlrCtrStatus, c.BankCodeMD, c.DCPType
                FROM Fin_DMS40_CT_DealerContractDetail d
                INNER JOIN Fin_DMS40_CT_DealerContract c ON c.DlrCtrNo = d.DlrCtrNo
                WHERE d.CarID <> '' AND UPPER(d.CarID) IN (@v, @c) AND c.DlrCtrStatus <> 'C'
                  AND COALESCE(d.DlrCtrStatusDtl, '') NOT IN ('R','C')", ("@v", vin), ("@c", carId)))
            .Select(r => new HtcInvoiceCreateContract(Std(S(r, "DlrCtrNo")), Std(S(r, "DlrCtrStatus")), Std(S(r, "BankCodeMD")), Std(S(r, "DCPType"))))
            .ToList();
        var ef = await (from d in db.DmsDealerContractDtls
                        join c in db.DmsDealerContracts on d.DlrCtrNo equals c.DlrCtrNo
                        where d.OrgId == orgId && c.OrgId == orgId && d.CarId != "" && keys.Contains(d.CarId.ToUpper())
                            && c.DlrCtrStatus != "C" && (d.DlrCtrStatusDtl == null || (d.DlrCtrStatusDtl != "R" && d.DlrCtrStatusDtl != "C"))
                        select new { c.DlrCtrNo, c.DlrCtrStatus, c.BankCodeMD, c.DCPType }).ToListAsync();
        found.AddRange(ef.Select(c => new HtcInvoiceCreateContract(Std(c.DlrCtrNo), Std(c.DlrCtrStatus), Std(c.BankCodeMD), Std(c.DCPType))));
        return found.OrderByDescending(c => c.No, StringComparer.Ordinal).FirstOrDefault();
    }

    private static Task InsertCarAsync(DbConnection conn, DbTransaction tx, string code, HtcInvoiceCreateLine x, FinHtcInvoiceDetailDto d,
        decimal unitPrice, decimal donGia, decimal tax, string now, string actor)
        => FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
            INSERT INTO Fin_VAT_HTCInvoiceDetail
            (HTCInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionYear, ProductionMonth, CustomsClearanceDate,
             InvoiceNoFactory, InvoiceFactorySearch, ModelCode, SpecCode, ActualSpec, Unit, Qty,
             DonGia, HTCUnitPrice, HTCVAT, TIENTHUEGTGT, ThanhTien, HTCStatusDetail, IsDeviceRow, LogLUDateTime, LogLUBy)
            VALUES (@Code, @VIN, @Engine, @Brand, @CarType, @ProdYear, @ProdMonth, @Customs,
                    @InvFactory, @InvFactorySearch, @Model, @Spec, @ActualSpec, 'Chiếc', 1,
                    @DonGia, @UnitPrice, @VAT, @Tax, @DonGia, 'P', 0, @Now, @Actor)",
            ("@Code", code), ("@VIN", x.VIN), ("@Engine", d.EngineNo?.Trim() ?? x.VinRow.EngineNo ?? ""),
            ("@Brand", x.BrandName), ("@CarType", x.CarType),
            ("@ProdYear", d.ProductionYear?.Trim() ?? x.VinRow.ProductionYearActual ?? DateTime.Now.Year.ToString(CultureInfo.InvariantCulture)),
            ("@ProdMonth", d.ProductionMonth?.Trim() ?? x.VinRow.ProductionMonth ?? ""),
            ("@Customs", d.CustomsClearanceDate?.Trim() ?? x.VinRow.CustomsClearanceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
            ("@InvFactory", x.VinRow.InvoiceNoFactory ?? ""), ("@InvFactorySearch", x.VinRow.InvoiceFactorySearch ?? ""),
            ("@Model", x.VinRow.ModelCode ?? ""), ("@Spec", x.VinRow.SpecCode ?? ""), ("@ActualSpec", x.VinRow.ActualSpec ?? ""),
            ("@DonGia", donGia), ("@UnitPrice", unitPrice), ("@VAT", x.Vat), ("@Tax", tax), ("@Now", now), ("@Actor", actor));

    private static Task InsertDeviceRowAsync(DbConnection conn, DbTransaction tx, string code, HtcInvoiceCreateLine x, FinHtcInvoiceDetailDto d)
    {
        var price = d.DonGia ?? d.HTCUnitPrice ?? 0m;
        return FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
            INSERT INTO Fin_VAT_HTCInvoiceDetail
            (HTCInvoiceCode, VIN, BrandName, CarType, SpecCode, Unit, Qty, DonGia, HTCUnitPrice, HTCVAT, ThanhTien, HTCStatusDetail, IsDeviceRow)
            VALUES (@Code, @VIN, @Brand, @CarType, @Spec, 'Chiếc', 1, @Price, @UnitPrice, @VAT, @Price, 'P', 1)",
            ("@Code", code), ("@VIN", x.VIN), ("@Brand", d.BrandName?.Trim() ?? ""), ("@CarType", d.CarType?.Trim() ?? ""),
            ("@Spec", d.SpecCode?.Trim() ?? ""), ("@Price", price), ("@UnitPrice", d.HTCUnitPrice ?? price), ("@VAT", d.HTCVAT ?? x.Vat));
    }

    private static Task InsertDeviceAsync(DbConnection conn, DbTransaction tx, string code, HtcInvoiceCreateLine x, FinHtcInvoiceDeviceDto dev)
    {
        var vat = dev.VAT ?? x.Vat;
        var price = dev.Price ?? 0m;
        var tax = HtcInvoiceCreateRules.Round(price * vat / 100m);
        return FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
            INSERT INTO Fin_VAT_HTCInvoiceDeviceDetail
            (HTCInvoiceCode, VIN, SpecCode, SpecDescription, ActualSpec, ActualSpecDescription,
             DeviceTypeCode, DeviceName, VAT, Price, VATTotal, PriceVAT)
            VALUES (@code, @vin, @sc, @sd, @asc, @asd, @dtc, @dn, @vat, @price, @vtot, @pvat)",
            ("@code", code), ("@vin", x.VIN), ("@sc", dev.SpecCode?.Trim() ?? ""), ("@sd", dev.SpecDescription?.Trim() ?? ""),
            ("@asc", x.VinRow.ActualSpec ?? ""), ("@asd", dev.ActualSpecDescription?.Trim() ?? ""),
            ("@dtc", dev.DeviceTypeCode?.Trim() ?? ""), ("@dn", dev.DeviceName?.Trim() ?? ""),
            ("@vat", vat), ("@price", price), ("@vtot", tax), ("@pvat", price + tax));
    }

    /// <summary>Gắn pháp nhân cho xe không cần hóa đơn TCG, chặn tổng giá vượt đơn giá thực tế và cập nhật `Car_Car.TInvoicePrice`.</summary>
    private static async Task UpdateCarsAsync(
        AppDbContext db, DbConnection conn, DbTransaction tx, List<HtcInvoiceCarFacts> facts, string source, string flagisHtc, string actor)
    {
        foreach (var f in facts)
        {
            var (vinRow, car) = (f.VinRow!, f.CarRow!);
            if (source != HtcInvoiceImportRules.Adj && !f.FlagTcg && !f.HasTcgInvoice && Std(vinRow.FlagisHTC) is not ("1" or "2"))
                vinRow.FlagisHTC = flagisHtc;

            var invoiced = await HtcInvoiceImportStore.InvoicedLinesAsync(conn, tx, f.VIN);
            var total = HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: false);
            if (total > HtcInvoiceCreateRules.Round(car.UnitPriceActual ?? 0m))
                throw HtcInvoiceCreateRules.Bad("VAT_HTCInvoice_UpdTInvoicePrice_InvalidTInvoicePrice",
                    $"Tổng giá đã xuất hóa đơn của xe VIN '{f.VIN}' ({total:N0}) vượt đơn giá thực tế ({car.UnitPriceActual:N0}).");
            car.TInvoicePrice = HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: true);
            vinRow.LogLUDateTime = car.LogLUDateTime = DateTime.Now;
            vinRow.LogLUBy = car.LogLUBy = actor;
        }
        await db.SaveChangesAsync();
    }
}
