using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MiniHTC.Modules.Legacy;

/// <summary>Dừng lượt duyệt tự động: <see cref="Status"/> là mã HTTP để trả, Message là câu báo người dùng.</summary>
public sealed class Dms40SoAutoStop(int status, string message) : Exception(message) { public int Status => status; }

/// <summary>Số cung lấy từ hệ thống ngoài; ColorCode trống với bộ linh kiện CKD.</summary>
public sealed record Dms40ExternalQty(string ModelCode, string SpecCode, string ColorCode, decimal Qty);

/// <summary>
/// Hai nguồn cung ngoài của `DMS40_Ord_SalesOrderRoot_Appr_GetAndSaveX` (2010.HTC `DMS40/zTemp.0.30.Order.cs:565`, `:771`):
/// xe đang sản xuất ở nhà máy (`Rpt_Mnf_VIN_OnlineForDMS`) và tồn bộ linh kiện CKD (`Rpt_CKDKitStockInformation_ForDMS_OS`).
/// Địa chỉ, tài khoản đọc từ cấu hình NM_WS_* và WMS_WS_*.
/// </summary>
public static class Dms40SupplyClient
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Ns = "http://tempuri.org/";

    public static async Task<(List<Dms40ExternalQty> Factory, List<Dms40ExternalQty> Kits)> LoadAsync(HttpClient http, IConfiguration cfg, string who, DateTime now)
    {
        string[] keys = ["NM_WS_URL", "NM_WS_USER", "NM_WS_PASSWORD", "WMS_WS_URL", "WMS_WS_USER", "WMS_WS_PASSWORD"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0)
            throw new Dms40SoAutoStop(503, $"Chưa cấu hình kết nối nhà máy và kho linh kiện ({string.Join(", ", missing)}) — chưa duyệt đơn nào.");

        var tid = now.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture);
        var factory = await CallAsync(http, cfg["NM_WS_URL"]!, "Rpt_Mnf_VIN_OnlineForDMS", "Rpt_Mnf_VIN_OnlineForDMS", "nhà máy",
            ("strGwFOSUserCode", cfg["NM_WS_USER"]!), ("strGwFOSPassword", cfg["NM_WS_PASSWORD"]!),
            ("strTid", tid + ".0"), ("strProjectCode", "SALES"), ("strOSUserCode", who));
        var kits = await CallAsync(http, cfg["WMS_WS_URL"]!, "Rpt_CKDKitStockInformation_ForDMS_OS", "Rpt_CKDKitStockInformation", "kho linh kiện",
            ("strGwUserCode", cfg["WMS_WS_USER"]!), ("strGwPassword", cfg["WMS_WS_PASSWORD"]!),
            ("strTid", tid + ".1"), ("strProjectCode", "SALES"), ("strUserCode", who),
            ("strReportDTime", now.ToString("yyyy-MM-dd hh:mm:ss", CultureInfo.InvariantCulture)));   // nguồn dùng giờ 12 (hh)
        return (factory.Select(r => ToQty(r, "QtyMnf", "nhà máy")).ToList(), kits.Select(r => ToQty(r, "QtyRoot", "kho linh kiện")).ToList());
    }

    private static Dms40ExternalQty ToQty(Dictionary<string, string> row, string qtyColumn, string system)
    {
        string Text(string col) => row.GetValueOrDefault(col, "").Trim().ToUpperInvariant();
        var qty = Text(qtyColumn);
        var value = 0m;
        if (Text("ModelCode") == "" || Text("SpecCode") == ""
            || (qty != "" && !decimal.TryParse(qty, NumberStyles.Float, CultureInfo.InvariantCulture, out value)))
            throw BadReply(system);
        return new(Text("ModelCode"), Text("SpecCode"), Text("ColorCode"), value);
    }

    internal static async Task<List<Dictionary<string, string>>> CallAsync(HttpClient http, string url, string op, string table, string system, params (string Name, string Value)[] args)
    {
        var envelope = new XElement(Soap + "Envelope", new XElement(Soap + "Body",
            new XElement(Ns + op, args.Select(a => new XElement(Ns + a.Name, a.Value)))));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url.Trim())
            {
                Content = new StringContent("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml"),
            };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{Ns.NamespaceName}{op}\"");
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
                throw new Dms40SoAutoStop(502, $"Hệ thống {system} trả lỗi HTTP {(int)res.StatusCode} — chưa duyệt đơn nào.");
            var result = XDocument.Parse(await res.Content.ReadAsStringAsync()).Descendants(Ns + (op + "Result")).FirstOrDefault() ?? throw BadReply(system);
            var tables = ReadTables(result, system);
            if (!tables.TryGetValue("c_K_DT_SysInfo", out var info) || info.Count == 0 || info[0].GetValueOrDefault("ErrorCode") != "0")
                throw new Dms40SoAutoStop(502, $"Hệ thống {system} báo lỗi khi lấy số liệu cung — chưa duyệt đơn nào.");
            return tables.TryGetValue(table, out var rows) ? rows : throw BadReply(system);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or XmlException or UriFormatException or InvalidOperationException)
        {
            throw new Dms40SoAutoStop(502, $"Không kết nối được hệ thống {system} — chưa duyệt đơn nào.");
        }
    }

    // Định dạng `ConvertUtils.DataSet2Array`: [tên DataSet, [tên bảng], rồi mỗi bảng một cặp [tên cột], [[giá trị từng dòng]]].
    private static Dictionary<string, List<Dictionary<string, string>>> ReadTables(XElement result, string system)
    {
        var parts = result.Elements().ToList();
        if (parts.Count < 2) throw BadReply(system);
        var names = parts[1].Elements().Select(e => e.Value).ToList();
        if (parts.Count < 2 + 2 * names.Count) throw BadReply(system);
        var tables = new Dictionary<string, List<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Count; i++)
        {
            var cols = parts[2 + 2 * i].Elements().Select(e => e.Value).ToList();
            tables[names[i]] = parts[3 + 2 * i].Elements()
                .Select(row => cols.Zip(row.Elements(), (c, v) => (c, v.Value)).ToDictionary(x => x.c, x => x.Value, StringComparer.OrdinalIgnoreCase)).ToList();
        }
        return tables;
    }

    private static Dms40SoAutoStop BadReply(string system) => new(502, $"Hệ thống {system} trả số liệu cung không đúng định dạng — chưa duyệt đơn nào.");
}
