using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Kết quả đồng bộ: <see cref="Error"/> null là mọi dòng đã sang Veloca; <see cref="Failed"/> là các dòng chưa sang được.</summary>
public sealed record VelocaStoreDateResult(int Status, string? Error, int Synced, IReadOnlyList<GpsInstall> Failed);

/// <summary>
/// Gửi ngày xuất kho VIN - GPS ID sang Veloca, theo `btnDongBoNggayXuatKho_Click` (2010.HTC
/// `FrmDongBoNgayXuatKho.cs:230-340`): GET `/DMSUpdateDateStore?iInfo=[...]&iDMSKey=` theo lô 500 dòng;
/// Veloca trả `Status` khác 200 thì cả lô là lỗi và chạy tiếp lô sau. Lỗi kết nối thì dừng hẳn
/// (nguồn ném ngoại lệ ở `VelocaMethodGet`). Địa chỉ và khóa đọc từ cấu hình `VELOCA_API_URL`, `VELOCA_DMS_KEY`.
/// </summary>
public static class VelocaStoreDateSyncer
{
    public const int BatchSize = 500;

    public static async Task<VelocaStoreDateResult> RunAsync(AppDbContext db, Guid orgId, HttpClient http, IConfiguration cfg)
    {
        var pending = await db.GpsInstalls.Where(x => x.OrgId == orgId && x.SyncStatus == "Pending").OrderBy(x => x.Id).ToListAsync();
        if (pending.Count == 0) return new(400, "Không có VIN - GPS ID - Ngày xuất kho cần đồng bộ!", 0, []);

        if (!Uri.TryCreate(cfg["VELOCA_API_URL"]?.Trim(), UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https"))
            return new(503, "Chưa cấu hình kết nối Veloca (VELOCA_API_URL) — chưa đồng bộ dòng nào.", 0, pending);
        var baseUrl = root.AbsoluteUri.TrimEnd('/');
        // Nguồn gửi iDMSKey rỗng, nên khóa không bắt buộc.
        var key = Uri.EscapeDataString(cfg["VELOCA_DMS_KEY"]?.Trim() ?? "");

        var failed = new List<GpsInstall>();
        var synced = 0;
        foreach (var batch in pending.Chunk(BatchSize))
        {
            bool ok;
            try
            {
                ok = await SendAsync(http, baseUrl, key, batch);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException)
            {
                failed.AddRange(pending.Skip(synced + failed.Count));
                return new(502, $"Không gọi được Veloca nên đã dừng đồng bộ: {synced} dòng thành công, {failed.Count} dòng chưa đồng bộ.", synced, failed);
            }

            if (!ok) { failed.AddRange(batch); continue; }

            // Lưu ngay từng lô: Veloca đã nhận thì lỗi ở lô sau không được làm mất trạng thái này.
            var now = DateTime.Now;
            foreach (var x in batch) { x.SyncStatus = "Synced"; x.SyncedAt = now; }
            await db.SaveChangesAsync();
            synced += batch.Length;
        }

        return failed.Count == 0
            ? new(200, null, synced, failed)
            : new(502, $"Danh sách VIN - GPS ID - Ngày xuất kho không đồng bộ thành công! {synced} dòng thành công, {failed.Count} dòng lỗi.", synced, failed);
    }

    private static async Task<bool> SendAsync(HttpClient http, string baseUrl, string key, IEnumerable<GpsInstall> batch)
    {
        var info = JsonSerializer.Serialize(batch.Select(x => new { GPSNo = x.GpsNo, VIN = x.Vin, DateActive = x.DateActive.ToString("yyyy-MM-dd") }));
        // Dấu ':' và ',' hợp lệ trong query; để nguyên cho lô 500 dòng không vượt giới hạn 65.519 ký tự của Uri.
        var query = Uri.EscapeDataString(info).Replace("%3A", ":").Replace("%2C", ",");
        using var res = await http.GetAsync($"{baseUrl}/DMSUpdateDateStore?iInfo={query}&iDMSKey={key}");
        res.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
        var status = doc.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("Status", StringComparison.OrdinalIgnoreCase)).Value;
        // Trường này ở nguồn là HttpStatusCode: Json.NET nhận cả số 200 lẫn tên "OK".
        return status.ValueKind switch
        {
            JsonValueKind.Number => status.TryGetInt32(out var code) && code == 200,
            JsonValueKind.String => status.GetString() is { } s && (s == "200" || s.Equals("OK", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }
}
