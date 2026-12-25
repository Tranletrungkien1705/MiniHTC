using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Lọc và xóa lịch ETA — port FrmImportETAMng (`btnDelete_Click_1`, `SearchALL`)
/// và `WO_Schedule_Del_New20181115` (BizHTC.WorkOrder.cs:833).</summary>
public static class WoScheduleMaintenance
{
    /// <summary>Các điều kiện chi tiết phải khớp trên CÙNG một dòng (`WO_Schedule_Get_New20181119`, Biz.HTC.WH.cs:179605).</summary>
    public static IQueryable<WoSchedule> FilterByLine(
        AppDbContext db, Guid orgId, IQueryable<WoSchedule> q, string? workOrderNo, string? specCode, string? modelCode)
    {
        if (string.IsNullOrWhiteSpace(workOrderNo) && string.IsNullOrWhiteSpace(specCode) && string.IsNullOrWhiteSpace(modelCode))
            return q;

        var lines = db.WoScheduleLines.Where(l => l.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(workOrderNo))
        {
            var wkw = $"%{SalesModuleWave5Endpoints.LikeEsc(workOrderNo.Trim().ToUpperInvariant())}%";
            lines = lines.Where(l => EF.Functions.Like(l.WorkOrderNo.ToUpper(), wkw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(specCode))
        {
            var skw = $"%{SalesModuleWave5Endpoints.LikeEsc(specCode.Trim().ToUpperInvariant())}%";
            lines = lines.Where(l => EF.Functions.Like(l.SpecCode.ToUpper(), skw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(modelCode))
        {
            var mc = modelCode.Trim().ToUpperInvariant();
            lines = lines.Where(l => l.ModelCode.ToUpper() == mc);
        }
        return q.Where(s => lines.Any(l => l.WoScheduleId == s.Id));
    }

    /// <summary>Xóa lịch tạo trong ngày <paramref name="now"/> và mở lại các WorkOrder mà lần import đó đã kết thúc.
    /// Trả mã lỗi khi bị chặn, null khi đã xóa.</summary>
    public static async Task<(string? ErrCode, string? ErrMsg, int ReopenedWorkOrders)> DeleteTodayAsync(
        AppDbContext db, Guid orgId, string scheduleNo, DateTime now)
    {
        var key = scheduleNo.Trim().ToUpperInvariant();
        var h = await db.WoSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId && s.ScheduleNo.ToUpper() == key);
        if (h == null)
            return ("ErrHTC.WO_Schedule_Check_NoExist", $"Không tìm thấy lịch ETA '{key}'.", 0);
        if (h.CreatedAt.Date != now.Date)
            return ("ErrHTC.WO_Schedule_Del_InvalidCreatedDate", "Chỉ được xóa dữ liệu ngày hôm nay.", 0);

        await SalesModuleWave5Endpoints.EnsureWoWorkOrderTableAsync(db);
        await using var tx = await db.Database.BeginTransactionAsync();

        // WO_WorkOrders không có OrgId: chỉ mở lại WO do đúng lần import này đóng (import ghi LogLUDateTime = CreatedAt của lịch).
        var reopenSql = db.Database.IsNpgsql()
            ? """UPDATE public."WO_WorkOrders" SET "ScheduleEndDate"=NULL WHERE "ScheduleEndDate"=@p0 AND "LogLUDateTime"=@p1"""
            : """UPDATE "WO_WorkOrders" SET "ScheduleEndDate"=NULL WHERE "ScheduleEndDate"=@p0 AND "LogLUDateTime"=@p1""";
        var reopened = await db.Database.ExecuteSqlRawAsync(reopenSql, h.CreatedAt.Date, h.CreatedAt);

        // Dòng ngày kế hoạch nối với lịch qua CreatedDate, như màn chi tiết.
        await db.WoScheduleDetailDates
            .Where(d => d.OrgId == orgId && db.WoScheduleLines.Any(l => l.OrgId == orgId && l.WoScheduleId == h.Id
                && l.CreatedDate == d.CreatedDate && l.WorkOrderNo == d.WorkOrderNo))
            .ExecuteDeleteAsync();
        await db.WoScheduleLines.Where(l => l.OrgId == orgId && l.WoScheduleId == h.Id).ExecuteDeleteAsync();
        await db.WoSchedules.Where(s => s.OrgId == orgId && s.Id == h.Id).ExecuteDeleteAsync();

        await tx.CommitAsync();
        return (null, null, reopened);
    }
}
