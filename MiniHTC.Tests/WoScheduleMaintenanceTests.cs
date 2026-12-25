using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

public sealed class WoScheduleMaintenanceTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        // Bảng này không nằm trong model EF; cột theo SalesModuleWave5Endpoints.EnsureWoWorkOrderTableAsync.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE "WO_WorkOrders" ("WorkOrderNo" TEXT PRIMARY KEY, "CreatedDate" TEXT NOT NULL, "CreatedBy" TEXT NULL,
              "ScheduleEndDate" TEXT NULL, "LogLUDateTime" TEXT NOT NULL, "LogLUBy" TEXT NULL)
            """);
        return (cn, db);
    }

    private static async Task AddScheduleAsync(AppDbContext db, Guid org, string no, DateTime createdAt, params (string Wo, string Model, string Spec)[] lines)
    {
        var h = new WoSchedule { OrgId = org, ScheduleNo = no, CreatedBy = "tester", CreatedAt = createdAt };
        db.WoSchedules.Add(h);
        await db.SaveChangesAsync();
        foreach (var (wo, model, spec) in lines)
        {
            db.WoScheduleLines.Add(new WoScheduleLine { OrgId = org, WoScheduleId = h.Id, WorkOrderNo = wo, ModelCode = model, SpecCode = spec, ColorCode = "W", CreatedDate = createdAt });
            db.WoScheduleDetailDates.Add(new WoScheduleDetailDate { OrgId = org, WorkOrderNo = wo, ModelCode = model, SpecCode = spec, ColorCode = "W", CreatedDate = createdAt, PlanDate = createdAt.Date, QtyPlan = 3 });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static Task AddClosedWoAsync(AppDbContext db, string wo, DateTime closedAt) =>
        db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "WO_WorkOrders" ("WorkOrderNo","CreatedDate","ScheduleEndDate","LogLUDateTime") VALUES (@p0,@p1,@p2,@p3)""",
            wo, new DateTime(2026, 11, 1), closedAt.Date, closedAt);

    private static Task<List<string>> ClosedWosAsync(AppDbContext db) =>
        db.Database.SqlQueryRaw<string>("""SELECT "WorkOrderNo" AS "Value" FROM "WO_WorkOrders" WHERE "ScheduleEndDate" IS NOT NULL ORDER BY "WorkOrderNo" """).ToListAsync();

    [Fact]
    public async Task Xoa_lich_hom_nay_mo_lai_WO_va_giu_du_lieu_khac()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var otherOrg = Guid.NewGuid();
        await AddScheduleAsync(db, Org, "WOS1", Now, ("WO1", "ACCENT", "AT"));
        await AddScheduleAsync(db, Org, "WOS0", Now.AddDays(-1), ("WO1", "ACCENT", "AT"));
        await AddScheduleAsync(db, otherOrg, "WOS1", Now, ("WO1", "ACCENT", "AT"));
        await AddClosedWoAsync(db, "WO2", Now);                  // do lần import này đóng
        await AddClosedWoAsync(db, "WO3", Now.AddDays(-1));      // đóng từ hôm trước
        await AddClosedWoAsync(db, "WO4", Now.AddMinutes(-5));   // do lần import khác trong ngày đóng

        var result = await WoScheduleMaintenance.DeleteTodayAsync(db, Org, "wos1", Now.AddHours(1));

        Assert.Null(result.ErrCode);
        Assert.Equal(1, result.ReopenedWorkOrders);
        Assert.Equal(new[] { "WO3", "WO4" }, await ClosedWosAsync(db));
        Assert.Equal("WOS0", (await db.WoSchedules.AsNoTracking().SingleAsync(s => s.OrgId == Org)).ScheduleNo);
        Assert.Equal(Now.AddDays(-1), (await db.WoScheduleLines.AsNoTracking().SingleAsync(l => l.OrgId == Org)).CreatedDate);
        Assert.Equal(Now.AddDays(-1), (await db.WoScheduleDetailDates.AsNoTracking().SingleAsync(d => d.OrgId == Org)).CreatedDate);
        Assert.Equal(1, await db.WoSchedules.CountAsync(s => s.OrgId == otherOrg));
        Assert.Equal(1, await db.WoScheduleLines.CountAsync(l => l.OrgId == otherOrg));
        Assert.Equal(1, await db.WoScheduleDetailDates.CountAsync(d => d.OrgId == otherOrg));
    }

    [Fact]
    public async Task Lich_ngay_khac_hoac_cua_to_chuc_khac_bi_chan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddScheduleAsync(db, Org, "WOS0", Now.AddDays(-1), ("WO1", "ACCENT", "AT"));
        await AddClosedWoAsync(db, "WO2", Now.AddDays(-1));

        var old = await WoScheduleMaintenance.DeleteTodayAsync(db, Org, "WOS0", Now);
        var foreign = await WoScheduleMaintenance.DeleteTodayAsync(db, Guid.NewGuid(), "WOS0", Now.AddDays(-1));

        Assert.Equal("ErrHTC.WO_Schedule_Del_InvalidCreatedDate", old.ErrCode);
        Assert.Equal("ErrHTC.WO_Schedule_Check_NoExist", foreign.ErrCode);
        Assert.Equal(1, await db.WoSchedules.CountAsync());
        Assert.Equal(1, await db.WoScheduleLines.CountAsync());
        Assert.Equal(new[] { "WO2" }, await ClosedWosAsync(db));
    }

    [Fact]
    public async Task Loc_spec_phai_khop_cung_dong_voi_model()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddScheduleAsync(db, Org, "WOS1", Now, ("WO1", "ACCENT", "ACC-AT"), ("WO2", "TUCSON", "TUC-MT"));

        Task<int> Count(string? spec, string? model) =>
            WoScheduleMaintenance.FilterByLine(db, Org, db.WoSchedules.Where(s => s.OrgId == Org), null, spec, model).CountAsync();

        Assert.Equal(1, await Count("acc", null));
        Assert.Equal(1, await Count("acc", "accent"));
        Assert.Equal(0, await Count("acc", "tucson"));
        Assert.Equal(1, await Count(null, null));
    }
}
