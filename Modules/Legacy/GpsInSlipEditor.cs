using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Một thiết bị trong phiếu nhập kho GPS (dòng `StoF_GPSInDtl` mà form gửi lên).</summary>
public sealed record GpsInDeviceLine(string? GpsDvNo, string? GpsBoxNo, string? Remark);

/// <summary>Nội dung sửa phiếu nhập GPS. Loại nhập và kho không sửa được trên `FrmMngStoF_GPSIn`.</summary>
public sealed record GpsInUpdateDto(string? Remark, List<GpsInDeviceLine>? Devices);

/// <summary>
/// Tìm và sửa phiếu nhập kho GPS: port `FrmMngStoF_GPSIn` (btnSearch_Click, btnApply_Click) và
/// `StoF_GPSIn_Save_New20181115` với `strFlagIsDelete = "0"` (`BizHTC.StorageFG.Frm.cs:2799`).
/// </summary>
public static class GpsInSlipEditor
{
    private const int MaxRemark = 400;

    /// <summary>Điều kiện tìm của `StoF_GPSIn_Get` (`StoF_GPSInService.cs`): số phiếu và thiết bị tìm gần đúng, đến ngày tính hết ngày.</summary>
    public static IQueryable<GpsIn> Filter(AppDbContext db, IQueryable<GpsIn> q,
        string? no, string? gpsInType, string? gpsDvNo, DateTime? fromDate, DateTime? toDate)
    {
        string slipNo = Norm(no), type = Norm(gpsInType), device = Norm(gpsDvNo);
        if (slipNo != "") q = q.Where(g => g.SFGPSInNo.ToUpper().Contains(slipNo));
        if (type != "") q = q.Where(g => g.GpsInType == type);
        if (device != "") q = q.Where(g => db.GpsInDetails.Any(d => d.OrgId == g.OrgId && d.InId == g.Id && d.GpsDvNo.ToUpper().Contains(device)));
        if (fromDate is { } from) { var start = from.Date; q = q.Where(g => g.CreatedAt >= start); }
        if (toDate is { } to) { var end = to.Date.AddDays(1); q = q.Where(g => g.CreatedAt < end); }
        return q;
    }

    /// <summary>Kiểm danh sách thiết bị trước khi lưu phiếu, dùng chung cho tạo và sửa (`…Frm.cs:2980-3055`). Trả null khi hợp lệ.</summary>
    public static async Task<string?> CheckDevicesAsync(AppDbContext db, Guid orgId, string inType, string storage, IEnumerable<GpsInDeviceLine> devices)
    {
        var codes = devices.Select(d => Norm(d.GpsDvNo)).ToList();
        if (codes.Count == 0) return "Cần ít nhất 1 thiết bị GPS.";
        var dupe = codes.GroupBy(c => c).FirstOrDefault(g => g.Count() > 1);
        if (dupe is not null) return $"Thiết bị {dupe.Key} bị trùng!";
        if (inType is not ("FIRST_IN" or "RE_IN")) return "Loại nhập = FIRST_IN (nhập lần đầu) | RE_IN (nhập lại).";

        var balances = await db.GpsBalances.AsNoTracking()
            .Where(x => x.OrgId == orgId && x.StorageCode == storage && codes.Contains(x.GpsDvNo)).ToListAsync();
        foreach (var dv in codes)
        {
            var bal = balances.FirstOrDefault(x => x.GpsDvNo == dv);
            if (inType == "FIRST_IN")
            {
                // Nhập lần đầu: thiết bị phải chưa có trong tồn kho này.
                if (bal is not null) return $"Thiết bị {dv} đã có trong tồn kho {storage} — nhập lần đầu không hợp lệ.";
                continue;
            }
            // Nhập lại: thiết bị phải đã có, và cả ba trục khóa, trong kho, gắn xe đều là "0".
            if (bal is null) return $"Thiết bị {dv} chưa có trong tồn kho {storage} — nhập lại không hợp lệ.";
            if (bal.BlockStatus != "0") return $"Thiết bị {dv} đang bị khoá.";
            if (bal.InStatus != "0") return $"Thiết bị {dv} đang còn trong kho — không nhập lại được.";
            if (bal.MapStatus != "0") return $"Thiết bị {dv} đang gắn trên xe.";
        }
        return null;
    }

    /// <summary>
    /// Sửa phiếu đang chờ duyệt: ghi lại ghi chú và thay toàn bộ dòng thiết bị, giữ ngày lập và người lập.
    /// Không có phiếu thì trả (null, null); có lỗi thì không ghi gì.
    /// </summary>
    public static async Task<(GpsIn? Slip, string? Error)> UpdateAsync(AppDbContext db, Guid orgId, string no, GpsInUpdateDto dto, DateTime now, string who)
    {
        try
        {
            // Serializable: không sửa đè lên phiếu vừa được người khác duyệt.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var slipNo = Norm(no);
            var slip = await db.GpsIns.FirstOrDefaultAsync(x => x.OrgId == orgId && x.SFGPSInNo == slipNo);
            if (slip is null) return (null, null);
            if (slip.GPSInStatus != "P") return (null, "Chỉ được sửa phiếu nhập kho đang chờ duyệt (P).");

            var lines = (dto.Devices ?? []).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            if ((dto.Remark ?? "").Trim().Length > MaxRemark || lines.Any(d => (d.Remark ?? "").Trim().Length > MaxRemark))
                return (null, "Giới hạn ghi chú không được quá 400 ký tự!");
            var error = await CheckDevicesAsync(db, orgId, slip.GpsInType ?? "", slip.StorageCode, lines);
            if (error is not null) return (null, error);

            var old = await db.GpsInDetails.Where(d => d.OrgId == orgId && d.InId == slip.Id).ToListAsync();
            db.GpsInDetails.RemoveRange(old);
            foreach (var d in lines)
            {
                var dv = Norm(d.GpsDvNo);
                db.GpsInDetails.Add(new GpsInDetail
                {
                    OrgId = orgId, InId = slip.Id, GpsDvNo = dv, GpsBoxNo = d.GpsBoxNo, Remark = d.Remark, GPSInStatusDtl = "P",
                    // MapStatus là cột riêng của app do phiếu xuất ghi, nguồn không có nên phải giữ khi thay dòng.
                    MapStatus = old.FirstOrDefault(x => x.GpsDvNo == dv)?.MapStatus ?? "0",
                    LogLUDateTime = now, LogLUBy = who
                });
            }
            slip.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark.Trim();
            slip.ApproveDateTime = null; slip.ApproveBy = null;
            slip.LUDateTime = now; slip.LUBy = who; slip.LogLUDateTime = now; slip.LogLUBy = who;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (slip, null);
        }
        catch (Exception ex) when (IsConflict(ex))
        {
            db.ChangeTracker.Clear();
            return (null, "Phiếu vừa được người khác thay đổi, vui lòng tải lại rồi thử lại.");
        }
    }

    private static bool IsConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is DbUpdateConcurrencyException or DbException { SqlState: "40001" }) return true;
        return false;
    }

    private static string Norm(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
