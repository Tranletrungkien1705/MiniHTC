using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Kết quả đẩy: <see cref="Error"/> null là mọi xe đã đẩy xong; ngược lại <see cref="Status"/> là mã HTTP để trả.</summary>
public sealed record SbhPushResult(int Status, string? Error);

/// <summary>
/// Đẩy khách hàng và xe sang SBHOnline, theo `RePush_SBHOnline` (2010.HTC `Biz.HTC.WH.hkt.cs:5860`):
/// giao dịch chưa có `SBHOnlinePartnerId` thì tạo chủ xe rồi tạo mọi xe; đã có thì cập nhật chủ xe,
/// xe đã có `SBHOnlineCarId` thì cập nhật, chưa có thì tạo. Địa chỉ và khóa đọc từ cấu hình
/// `SBHONLINE_API_URL`, `SBHONLINE_TOKEN`.
/// </summary>
public static class SbhOnlinePusher
{
    private sealed class PushStop(int status, string message) : Exception(message) { public int Status => status; }
    private sealed record Line(SbhOnline Row, DealerDeal Deal, DealerDealDetail Detail, CarVinMaster Car);

    // Giữ tiếng Việt nguyên dạng như Newtonsoft của nguồn để đọc được trong nhật ký.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<SbhPushResult> PushAsync(AppDbContext db, Guid orgId, string who, IReadOnlyList<SbhOnline> rows, HttpClient http, IConfiguration cfg)
    {
        try
        {
            var lines = await CheckAsync(db, orgId, rows);
            var url = cfg["SBHONLINE_API_URL"];
            var token = cfg["SBHONLINE_TOKEN"];
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(token))
                throw new PushStop(503, "Chưa cấu hình kết nối SBHOnline (SBHONLINE_API_URL, SBHONLINE_TOKEN) — chưa đẩy xe nào.");
            var api = new Api(db, orgId, who, http, url.Trim().TrimEnd('/') + "/api/v1/", token.Trim());

            foreach (var deal in lines.GroupBy(l => l.Deal))
                await PushDealAsync(api, deal.Key, deal);

            // Chỉ đổi trạng thái khi MỌI lệnh gọi đã xong: nguồn gặp lỗi ở bất kỳ xe nào là hủy cả lượt.
            var now = DateTime.Now;
            foreach (var s in rows)
            {
                s.PostStatus = "Posted"; s.PushCount += 1; s.LastPushAt = now;
                db.SbhOnlinePushHistories.Add(new SbhOnlinePushHistory
                {
                    OrgId = orgId, DealNo = s.DealNo, CarId = s.CarId, VIN = s.VIN,
                    PushDate = now, PushBy = who, PushTo = "SBHOnline", PushStatus = s.PostStatus, FlagSucsess = "1",
                });
            }
            await db.SaveChangesAsync();
            return new(200, null);
        }
        catch (PushStop ex) { return new(ex.Status, ex.Message); }
    }

    private static async Task<List<Line>> CheckAsync(AppDbContext db, Guid orgId, IReadOnlyList<SbhOnline> rows)
    {
        if (rows.Count == 0) throw new PushStop(400, "Không có xe nào để đẩy SBH online.");
        var lines = new List<Line>();
        var seen = new HashSet<string>();
        foreach (var s in rows)
        {
            // Mini dùng VIN làm mã xe khi dòng không ghi mã xe riêng.
            var carId = (string.IsNullOrWhiteSpace(s.CarId) ? s.VIN : s.CarId).Trim().ToUpperInvariant();
            if (!seen.Add(carId)) throw new PushStop(400, $"Mã xe {carId} bị lặp trong danh sách đẩy.");

            var dealNo = s.DealNo.Trim().ToUpperInvariant();
            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealNo == dealNo);
            var detail = deal is null ? null
                : await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == orgId && x.DealId == deal.Id && x.CarId == carId);
            if (deal is null || detail is null)
                throw new PushStop(400, $"Không tìm thấy xe {carId} trong giao dịch bán '{dealNo}' — không đẩy được SBH online.");
            if ((detail.WarrantyExpiresDate ?? s.WarrantyExpiresDate) is null)
                throw new PushStop(400, $"Xe {s.VIN} chưa có ngày hết hạn bảo hành — không đẩy được SBH online.");

            var vin = string.IsNullOrWhiteSpace(detail.VIN) ? s.VIN : detail.VIN.Trim().ToUpperInvariant();
            var car = await db.CarVinMasters.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.VIN == vin)
                ?? throw new PushStop(400, $"Xe {vin} không có trong danh mục xe — không đẩy được SBH online.");
            if (await db.CarActiveStatuses.AnyAsync(c => c.OrgId == orgId && c.CarId == carId && c.FlagActive != "1"))
                throw new PushStop(400, $"Xe {carId} đã bị hủy — không đẩy được SBH online.");
            lines.Add(new(s, deal, detail, car));
        }
        return lines;
    }

    private static async Task PushDealAsync(Api api, DealerDeal deal, IEnumerable<Line> lines)
    {
        var (db, orgId) = (api.Db, api.OrgId);
        var buyer = await db.DealerCustomers.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.CustomerCode == deal.CustomerCodeBuyer);
        var (provinceCode, districtCode) = (buyer?.ProvinceCode, buyer?.DistrictCode);
        var city = await db.MstProvinces.Where(p => p.OrgId == orgId && p.ProvinceCode == provinceCode).Select(p => p.ProvinceName).FirstOrDefaultAsync();
        var district = await db.MstDistricts.Where(d => d.OrgId == orgId && d.DistrictCode == districtCode).Select(d => d.DistrictName).FirstOrDefaultAsync();
        var agency = await db.Dealers.Where(d => d.OrgId == orgId && d.DealerCode == deal.DealerCode).Select(d => d.DealerName).FirstOrDefaultAsync();

        var partner = new Dictionary<string, object>
        {
            ["partner_name"] = buyer?.FullName ?? "",
            ["partner_street1"] = buyer?.Address ?? "",
            ["partner_street2"] = district ?? "",
            ["partner_city"] = city ?? "",
            ["partner_country_code"] = "VN",
            ["partner_company"] = "",
            ["partner_mobile"] = buyer?.PhoneNo ?? "",
            ["partner_home_phone"] = "",
            ["partner_work_phone"] = "",
            ["partner_email"] = buyer?.Email ?? "",
        };

        var firstPush = string.IsNullOrWhiteSpace(deal.SBHOnlinePartnerId);
        if (firstPush)
        {
            var id = await api.CallAsync("fleet-owner/create", "fleet_owner_create", "DealerSalesDealCreate", partner, deal.DealNo, "", "fleet_owner_id");
            if (id != "")
            {
                deal.SBHOnlinePartnerId = id; deal.LogLUDateTime = DateTime.Now; deal.LogLUBy = api.Who;
                await db.SaveChangesAsync();   // mã đối tác đã cấp thì giữ lại, kẻo lần đẩy sau tạo trùng
            }
        }
        else
        {
            partner["partner_id"] = RemoteId(deal.SBHOnlinePartnerId!);
            partner["active"] = 0;   // nguồn đẩy lại gửi 0 (Biz.HTC.WH.cs:95677 với strFlagDelete = "0")
            await api.CallAsync("fleet-owner/update", "fleet_owner_update", "DealerSalesDealUpdateMulti", partner, deal.DealNo, "", null);
        }

        foreach (var l in lines)
        {
            var model = await db.CarModelStds.Where(m => m.OrgId == orgId && m.ModelCode == l.Car.ModelCode).Select(m => m.ModelName).FirstOrDefaultAsync();
            var fleet = new Dictionary<string, object>
            {
                ["fleet_chassis_number"] = l.Car.VIN,
                ["fleet_deal_no"] = deal.DealNo,
                ["fleet_car_id"] = l.Detail.CarId,
                ["fleet_engine_serial_number"] = l.Car.EngineNo ?? "",
                ["fleet_model"] = model ?? "",
                ["fleet_delivery_date"] = Date(l.Detail.DeliveryDate ?? l.Row.DeliveryDate),
                ["fleet_warranty_expiration_date"] = Date(l.Detail.WarrantyExpiresDate ?? l.Row.WarrantyExpiresDate),
                ["fleet_license_plate"] = l.Detail.PlateNo ?? "",
                ["fleet_agency"] = agency ?? "",
            };
            if (firstPush || string.IsNullOrWhiteSpace(l.Detail.SBHOnlineCarId))
            {
                fleet["partner_id"] = deal.SBHOnlinePartnerId ?? "";
                var id = await api.CallAsync("fleet-vehicle/create", "fleet_create", "DealerSalesDealCreate", fleet, deal.DealNo, l.Detail.CarId, "fleet_vehicle_id");
                if (id == "") continue;
                l.Detail.SBHOnlineCarId = id; l.Detail.LogLUDateTime = DateTime.Now; l.Detail.LogLUBy = api.Who;
                await db.SaveChangesAsync();
            }
            else
            {
                fleet["fleet_id"] = RemoteId(l.Detail.SBHOnlineCarId);
                fleet["active"] = 0;   // Biz.HTC.WH.cs:95318
                await api.CallAsync("fleet-vehicle/update", "fleet_update", "RePush_SBHOnline", fleet, deal.DealNo, l.Detail.CarId, null);
            }
        }
    }

    private static int RemoteId(string id) =>
        int.TryParse(id, out var n) ? n : throw new PushStop(400, $"Mã SBHOnline '{id}' đang lưu không phải là số — không đẩy lại được.");

    private static string Date(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private sealed record Api(AppDbContext Db, Guid OrgId, string Who, HttpClient Http, string BaseUrl, string Token)
    {
        /// <summary>Gọi một lệnh, ghi nhật ký rồi trả mã phía SBHOnline cấp (rỗng nếu không có); lỗi thì dừng cả lượt.</summary>
        public async Task<string> CallAsync(string path, string funcCode, string funcCall, object rq, string dealNo, string carId, string? idField)
        {
            string body = JsonSerializer.Serialize(rq, Json), reply = "", id = "";
            string? error;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                req.Headers.Add("token-code", Token);
                using var res = await Http.SendAsync(req);
                reply = await res.Content.ReadAsStringAsync();
                (error, id) = Read(reply, idField);
                if (!res.IsSuccessStatusCode) error ??= $"HTTP {(int)res.StatusCode}";
            }
            catch (JsonException) { error = "phản hồi không phải JSON"; }
            catch (TaskCanceledException) { error = "hết thời gian chờ"; }
            catch (HttpRequestException) { error = "không kết nối được"; }
            // Không đưa ex.Message ra ngoài: thông báo gốc có thể chứa khóa hoặc địa chỉ.
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or NotSupportedException) { error = "địa chỉ hoặc khóa cấu hình không hợp lệ"; }

            Db.SbhOnlineApiLogs.Add(new SbhOnlineApiLog
            {
                OrgId = OrgId, FuncCall = funcCall, FuncCode = funcCode, RQ = body, RT = reply,
                DealNo = dealNo, CarId = carId, ErrCode = error ?? "0", CreatedDateTime = DateTime.Now, CreatedBy = Who,
            });
            await Db.SaveChangesAsync();
            return error is null ? id : throw new PushStop(502, $"SBHOnline báo lỗi khi đẩy giao dịch {dealNo}{(carId == "" ? "" : $", xe {carId}")}: {error}");
        }

        // Phản hồi: { jsonrpc, id, result: { code, error, message, data: { fleet_owner_id | fleet_vehicle_id } } }; code = -1 là lỗi.
        private static (string? Error, string Id) Read(string reply, string? idField)
        {
            using var doc = JsonDocument.Parse(reply);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("code", out var code) || code.ValueKind == JsonValueKind.Null)
                return ("phản hồi thiếu result.code", "");
            if (code.ToString() == "-1")
                return (result.TryGetProperty("error", out var e) && e.ToString() != "" ? e.ToString() : "code=-1", "");
            var ok = idField is not null && result.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty(idField, out result) && result.ValueKind is JsonValueKind.Number or JsonValueKind.String;
            return (null, ok ? result.ToString() : "");
        }
    }
}
