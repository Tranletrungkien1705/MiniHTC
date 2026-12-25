using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Chuyển giao dịch bán lẻ của xe nhập từ nhà máy HTCV sang DMS HTCV — `DMS_DlrContractCreateAndDealerSalesDealCreate`
/// (2010.HTC `DataWH/Biz.HTC.WH.hkt.cs:5583-5770`). Địa chỉ và tài khoản đọc từ cấu hình HTCV_WS_*.
/// </summary>
public static class HtcvRetailDealClient
{
    private const string Op = "DMS_DlrContractCreateAndDealerSalesDealCreate";
    private const string EndUser = "ENDUSER";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Ns = "http://tempuri.org/";

    /// <summary>Trả null khi không có xe HTCV hoặc đã gửi xong; ngược lại là mã HTTP và lý do.</summary>
    public static async Task<(int Status, string Message)?> SendAsync(AppDbContext db, Guid orgId, DealerDeal deal, DlrContract contract, List<DlrContractDetail> contractLines,
        List<(string CarId, CarVinMaster Car)> cars, HttpClient http, IConfiguration cfg, DateTime now)
    {
        var rows = new List<(string CarId, CarVinMaster Car)>();
        foreach (var c in cars)
            if (await IsHtcvCarAsync(db, orgId, c.Car)) rows.Add(c);
        if (rows.Count == 0) return null;

        string[] keys = ["HTCV_WS_URL", "HTCV_WS_USER", "HTCV_WS_PASSWORD", "HTCV_WS_PARTNER_CODE", "HTCV_WS_PARTNER_USER_CODE", "HTCV_WS_LANGUAGE_CODE"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0)
            return (503, $"Giao dịch có xe nhập từ HTCV nhưng chưa cấu hình kết nối DMS HTCV ({string.Join(", ", missing)}) — chưa tạo giao dịch.");

        var details = Table("DLS_DealDetail", "CarId", "CusInvoiceNo", "CusInvoiceDate", "VIN", "CVModelCode", "CVSpecCode", "CVActualSpec", "CVColorCode", "DlvExpectedDate");
        foreach (var (carId, v) in rows)
        {
            var line = contractLines.FirstOrDefault(d => Same(d.ModelCode, v.ModelCode) && Same(d.SpecCode, v.ActualSpec) && Same(d.ColorCode, v.ColorCode));
            details.Rows.Add(carId, null, null, v.VIN, v.ModelCode, v.SpecCode, v.ActualSpec, v.ColorCode, line?.DlvExpectedDate is { } dlv ? Date(dlv) : null);
        }
        // Nguồn gửi một dòng file giả định cho HTCV, không gửi file thật.
        var files = Table("DLS_DealAttachFile", "DealNo", "FileIndex", "DlsFilePath", "DlsFileName", "DlsFileType", "DlsRemark");
        files.Rows.Add(deal.DealNo, "1", "//sysgen...", "sysgen...", "INSURRANCE", null);

        var body = new XElement(Ns + Op,
            Arg("strFOSUserCode", cfg["HTCV_WS_USER"]), Arg("strFOSPassword", cfg["HTCV_WS_PASSWORD"]), Arg("strTid", now.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture)),
            Arg("strPartnerCode", cfg["HTCV_WS_PARTNER_CODE"]), Arg("strPartnerUserCode", cfg["HTCV_WS_PARTNER_USER_CODE"]), Arg("strLanguageCode", cfg["HTCV_WS_LANGUAGE_CODE"]),
            Arg("strDlrContractNo", contract.DlrContractNo + "/" + now.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture)), Arg("strDealerCodeBuyer", contract.DealerCodeBuyer),
            Arg("strCustomerCode", EndUser), Arg("strTransactorCode", EndUser), Arg("strDlrContractNoUser", contract.DlrContractNoUser),
            Arg("strSalesType", "P1"), Arg("strSMCode", "TVBH.HTC"), Arg("strContractDate", Date(contract.ContractDate)),   // strBankCode: nguồn gửi null nên không có phần tử
            Arg("strDealNo", deal.DealNo), Arg("strDealNoUser", deal.DealNoUser), Arg("strDealDate", Date(deal.DealDate)),
            Arg("strCustomerCodeBuyer", EndUser), Arg("strCustomerCodeHolder", EndUser), Arg("strCustomerCodeDriver", EndUser),
            DataSetArg("ds_DLS_DealDetail", details), DataSetArg("ds_DLS_DealAttachFile", files));
        var envelope = new XElement(Soap + "Envelope", new XElement(Soap + "Body", body));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, cfg["HTCV_WS_URL"]!.Trim())
            {
                Content = new StringContent("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml"),
            };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{Ns.NamespaceName}{Op}\"");
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return (502, $"DMS HTCV trả lỗi HTTP {(int)res.StatusCode} — chưa tạo giao dịch.");
            var code = ReadErrorCode(XDocument.Parse(await res.Content.ReadAsStringAsync()));
            return code switch
            {
                "0" => null,
                null => (502, "DMS HTCV trả kết quả không đúng định dạng — chưa tạo giao dịch."),
                _ => (502, $"DMS HTCV báo lỗi {code} khi nhận giao dịch — chưa tạo giao dịch."),
            };
        }
        // Không đưa ex.Message ra ngoài: thông báo gốc có thể chứa địa chỉ máy chủ.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            return (502, "Không kết nối được DMS HTCV — chưa tạo giao dịch.");
        }
        catch (Exception ex) when (ex is XmlException or FormatException or InvalidDataException)
        {
            return (502, "DMS HTCV trả kết quả không đúng định dạng — chưa tạo giao dịch.");
        }
    }

    // Xe → packing list → L/C → hợp đồng ngoại → dòng PI có nhà máy HTCV (cv.SpecCode, không phải ActualSpec).
    private static Task<bool> IsHtcvCarAsync(AppDbContext db, Guid orgId, CarVinMaster v) =>
        (from p in db.PackingLists
         join l in db.CtLcs on p.LcNo equals l.LCNo
         join i in db.OrdPerformanceInvoiceDetails on l.ContractNo equals i.ContractNo
         where p.OrgId == orgId && l.OrgId == orgId && i.OrgId == orgId && p.PLNo == v.PackingListNo
             && i.ModelCode == v.ModelCode && i.SpecCode == v.SpecCode && i.ColorCode == v.ColorCode && i.PlantCode == "HTCV"
         select i.Id).AnyAsync();

    /// <summary>ErrorCode trong bảng c_K_DT_SysInfo; DataSet nén (`CUtils.MyDSDecode`) nằm ở dtCompressedData dạng GZip của XML UTF-16.</summary>
    private static string? ReadErrorCode(XDocument doc)
    {
        if (Find(doc, "c_K_DT_SysInfo") is { } info && Value(info, "FlagCompress") is not (null or "0"))
        {
            var data = Find(doc, "dtCompressedData")?.Elements().FirstOrDefault()?.Value;
            if (data is null) return null;
            using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(data)), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.Unicode);
            doc = XDocument.Parse(reader.ReadToEnd());
        }
        return Find(doc, "c_K_DT_SysInfo") is { } final ? Value(final, "ErrorCode") : null;

        static XElement? Find(XDocument d, string table) => d.Descendants().FirstOrDefault(e => e.Name.LocalName == table);
        static string? Value(XElement row, string column) => row.Elements().FirstOrDefault(e => e.Name.LocalName == column)?.Value;
    }

    private static DataTable Table(string name, params string[] columns)
    {
        var table = new DataTable(name);
        foreach (var c in columns) table.Columns.Add(c, typeof(string));
        return table;
    }

    // Cách XmlSerializer của .NET gửi tham số DataSet: schema rồi đến diffgram.
    private static XElement DataSetArg(string name, DataTable table)
    {
        using var ds = new DataSet("NewDataSet");
        ds.Tables.Add(table);
        using var schema = new StringWriter();
        ds.WriteXmlSchema(schema);
        using var diff = new StringWriter();
        ds.WriteXml(diff, XmlWriteMode.DiffGram);
        return new XElement(Ns + name, XElement.Parse(schema.ToString()), XElement.Parse(diff.ToString()));
    }

    private static XElement Arg(string name, string? value) => new(Ns + name, value ?? "");
    private static string Date(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}
