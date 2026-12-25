using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Một thiết bị trong phiếu xuất kho GPS (dòng `StoF_GPSOutDtl` mà form gửi lên).</summary>
public sealed record GpsOutDeviceLine(string? GpsDvNo, string? GpsBoxNo, string? Remark);

/// <summary>Nội dung sửa phiếu xuất GPS: danh sách thiết bị là danh sách đầy đủ sau khi thêm và xóa.</summary>
public sealed record GpsOutUpdateDto(string? UserCodeReceived, string? Remark, List<GpsOutDeviceLine>? Devices);

/// <summary>Nội dung tệp .txt của máy quét và các dòng đang có trên lưới (chưa lưu).</summary>
public sealed record GpsOutScanDto(string? Text, List<GpsOutDeviceLine>? Devices);

/// <summary>
/// Tìm, nạp tệp quét và sửa phiếu xuất kho GPS: port `FrmMngStoF_GPSOut` (btnSearch_Click, btnGetData_Click, btnApply_Click)
/// và `StoF_GPSOut_Save_New20181115` với `strFlagIsDelete = "0"` (`BizHTC.StorageFG.Frm.cs:4243`).
/// </summary>
public static class GpsOutSlipEditor
{
    private const int MaxRemark = 400;

    /// <summary>Điều kiện tìm của `StoF_GPSOut_Get` (`StoF_GPSOutService.cs`): số phiếu và thiết bị tìm gần đúng, đến ngày tính hết ngày.</summary>
    public static IQueryable<GpsOut> Filter(AppDbContext db, IQueryable<GpsOut> q, string? no, string? gpsDvNo, DateTime? fromDate, DateTime? toDate)
    {
        string slipNo = Norm(no), device = Norm(gpsDvNo);
        if (slipNo != "") q = q.Where(g => g.SFGPSOutNo.ToUpper().Contains(slipNo));
        if (device != "") q = q.Where(g => db.GpsOutDetails.Any(d => d.OrgId == g.OrgId && d.OutId == g.Id && d.GpsDvNo.ToUpper().Contains(device)));
        if (fromDate is { } from) { var start = from.Date; q = q.Where(g => g.CreatedAt >= start); }
        if (toDate is { } to) { var end = to.Date.AddDays(1); q = q.Where(g => g.CreatedAt < end); }
        return q;
    }

    /// <summary>Kiểm danh sách thiết bị trước khi lưu phiếu, dùng chung cho tạo (slipId = null) và sửa. Trả null khi hợp lệ.</summary>
    public static async Task<string?> CheckDevicesAsync(AppDbContext db, Guid orgId, long? slipId, string storage, IEnumerable<string?> devices)
    {
        var codes = devices.Select(Norm).ToList();
        if (codes.Count == 0) return "Cần ít nhất 1 thiết bị GPS.";
        var dupe = codes.GroupBy(c => c).FirstOrDefault(g => g.Count() > 1);
        if (dupe is not null) return $"Thiết bị {dupe.Key} bị trùng!";

        var balances = await db.GpsBalances.AsNoTracking()
            .Where(x => x.OrgId == orgId && x.StorageCode == storage && codes.Contains(x.GpsDvNo)).ToListAsync();
        // Nguồn phong tỏa thiết bị (BlockStatus = "U") khi lưu phiếu và nhả ra khi sửa hoặc duyệt.
        // App suy ra phong tỏa từ phiếu chờ duyệt khác để phiếu lập trước đây vẫn duyệt được.
        var held = await (from d in db.GpsOutDetails.AsNoTracking()
                          join g in db.GpsOuts.AsNoTracking() on d.OutId equals g.Id
                          where d.OrgId == orgId && g.OrgId == orgId && g.GPSOutStatus == "P" && (slipId == null || g.Id != slipId) && codes.Contains(d.GpsDvNo)
                          select new { d.GpsDvNo, g.SFGPSOutNo }).ToListAsync();
        foreach (var dv in codes)
        {
            var bal = balances.FirstOrDefault(x => x.GpsDvNo == dv);
            if (bal is null) return $"Thiết bị {dv} không có trong tồn kho {storage}.";
            if (bal.BlockStatus != "0") return $"Thiết bị {dv} đang bị khoá.";
            if (held.FirstOrDefault(x => x.GpsDvNo == dv) is { } other) return $"Thiết bị {dv} đang bị khoá bởi phiếu xuất chờ duyệt {other.SFGPSOutNo}.";
            if (bal.InStatus != "1") return $"Thiết bị {dv} không còn trong kho.";
            if (bal.MapStatus != "0") return $"Thiết bị {dv} đang gắn trên xe.";
        }
        return null;
    }

    /// <summary>
    /// Gộp tệp máy quét vào lưới thiết bị, chưa lưu: chỉ nhận dòng là số, mã quét lặp lại lấy lần cuối, mã đã có trên lưới
    /// chuyển xuống cuối với ghi chú trống; một mã không có trong hệ thống thì từ chối cả tệp.
    /// Không có phiếu thì trả (null, null).
    /// </summary>
    public static async Task<(List<GpsOutDeviceLine>? Devices, string? Error)> ScanAsync(AppDbContext db, Guid orgId, string no, GpsOutScanDto dto)
    {
        var slipNo = Norm(no);
        var status = await db.GpsOuts.Where(x => x.OrgId == orgId && x.SFGPSOutNo == slipNo).Select(x => x.GPSOutStatus).FirstOrDefaultAsync();
        if (status is null) return (null, null);
        if (status != "P") return (null, "Chỉ được sửa phiếu xuất kho đang chờ duyệt (P).");
        if (string.IsNullOrEmpty(dto.Text)) return (null, "Dữ liệu máy quét trống!");

        var scanned = dto.Text.Split('\n').Select(Norm)
            .Where(x => double.TryParse(x, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
            .Reverse().Distinct().Reverse().ToList();
        var known = await db.GpsBalances.Where(x => x.OrgId == orgId && scanned.Contains(x.GpsDvNo)).Select(x => x.GpsDvNo).ToListAsync();
        var missing = scanned.FirstOrDefault(x => !known.Contains(x));
        if (missing is not null) return (null, $"Mã ID GPS '{missing}' không có trong hệ thống!");

        // Tồn kho của app không có cột số hộp nên lấy theo lần nhập kho gần nhất.
        var boxes = await db.GpsInDetails.Where(x => x.OrgId == orgId && scanned.Contains(x.GpsDvNo)).OrderByDescending(x => x.Id)
            .Select(x => new { x.GpsDvNo, x.GpsBoxNo }).ToListAsync();
        var result = (dto.Devices ?? []).Where(d => !scanned.Contains(Norm(d.GpsDvNo))).ToList();
        result.AddRange(scanned.Select(x => new GpsOutDeviceLine(x, boxes.FirstOrDefault(b => b.GpsDvNo == x)?.GpsBoxNo, "")));
        return (result, null);
    }

    /// <summary>
    /// Sửa phiếu đang chờ duyệt: ghi lại người nhận, ghi chú và thay toàn bộ dòng thiết bị, giữ kho, ngày lập và người lập.
    /// Không có phiếu thì trả (null, null); có lỗi thì không ghi gì.
    /// </summary>
    public static async Task<(GpsOut? Slip, string? Error)> UpdateAsync(AppDbContext db, Guid orgId, string no, GpsOutUpdateDto dto, DateTime now, string who)
    {
        try
        {
            // Serializable: không sửa đè lên phiếu vừa được duyệt, không giữ trùng thiết bị với phiếu khác.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var slipNo = Norm(no);
            var slip = await db.GpsOuts.FirstOrDefaultAsync(x => x.OrgId == orgId && x.SFGPSOutNo == slipNo);
            if (slip is null) return (null, null);
            if (slip.GPSOutStatus != "P") return (null, "Chỉ được sửa phiếu xuất kho đang chờ duyệt (P).");

            var lines = (dto.Devices ?? []).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            if ((dto.Remark ?? "").Trim().Length > MaxRemark || lines.Any(d => (d.Remark ?? "").Trim().Length > MaxRemark))
                return (null, "Giới hạn ghi chú không được quá 400 ký tự!");
            var error = await CheckDevicesAsync(db, orgId, slip.Id, slip.StorageCode, lines.Select(d => d.GpsDvNo));
            if (error is not null) return (null, error);

            var old = await db.GpsOutDetails.Where(d => d.OrgId == orgId && d.OutId == slip.Id).ToListAsync();
            db.GpsOutDetails.RemoveRange(old);
            foreach (var d in lines)
                db.GpsOutDetails.Add(new GpsOutDetail
                {
                    OrgId = orgId, OutId = slip.Id, GpsDvNo = Norm(d.GpsDvNo), GpsBoxNo = d.GpsBoxNo, Remark = d.Remark,
                    MapStatus = "1", GPSOutStatusDtl = "P", LogLUDateTime = now, LogLUBy = who
                });

            // MapStatus của dòng nhập là cột riêng của app, đánh dấu thiết bị đã lên phiếu xuất (dùng cho cảnh báo thứ tự xuất).
            var current = lines.Select(d => Norm(d.GpsDvNo)).ToList();
            var touched = old.Select(d => d.GpsDvNo).Union(current).ToList();
            foreach (var inDtl in await db.GpsInDetails.Where(x => x.OrgId == orgId && touched.Contains(x.GpsDvNo)).ToListAsync())
                inDtl.MapStatus = current.Contains(inDtl.GpsDvNo) ? "1" : "0";

            slip.UserCodeReceived = string.IsNullOrWhiteSpace(dto.UserCodeReceived) ? null : dto.UserCodeReceived.Trim();
            slip.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark.Trim();
            slip.ApproveDateTime = null; slip.ApproveBy = null;
            slip.LUDateTime = now; slip.LUBy = who; slip.LogLUDateTime = now; slip.LogLUBy = who;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (slip, null);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException || ex.GetBaseException() is DbException { SqlState: "40001" })
        {
            db.ChangeTracker.Clear();
            return (null, "Phiếu vừa được người khác thay đổi, vui lòng tải lại rồi thử lại.");
        }
    }

    private static string Norm(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
