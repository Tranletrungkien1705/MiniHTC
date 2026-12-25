using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using MiniHTC.Services;

namespace MiniHTC.Endpoints;

public sealed record ParityTestCarItemDto(string? Vin, string? ModelCode);
public sealed record ParityTestCarCreateDto(string? DealerCode, List<ParityTestCarItemDto>? Cars);
public sealed record ParityTestCarActionDto(string? Reason);

/// <summary>
/// Endpoints CRUD bền vững cho toàn bộ 643 màn hình Parity 1:1 + alias xử lý dead-links.
/// </summary>
public static class FullParityEndpoints
{
    public static WebApplication MapFullParityEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/parity").RequireAuthorization();

        group.MapGet("/{screenCode}", async (
            string screenCode,
            string? q,
            int? page,
            int? pageSize,
            HtcParityStoreService store,
            AppDbContext db,
            ITenantContext t,
            CancellationToken ct) =>
        {
            var result = await store.QueryAsync(db, t.OrgId, screenCode, q, page ?? 1, pageSize ?? 15, ct);
            return Results.Ok(result);
        });

        group.MapPost("/{screenCode}", async (
            string screenCode,
            JsonElement body,
            HtcParityStoreService store,
            AppDbContext db,
            ITenantContext t,
            CancellationToken ct) =>
        {
            var created = await store.CreateAsync(db, t.OrgId, screenCode, body, ct);
            return Results.Ok(created);
        });

        group.MapPut("/{screenCode}/{id:long}", async (
            string screenCode,
            long id,
            JsonElement body,
            HtcParityStoreService store,
            AppDbContext db,
            ITenantContext t,
            CancellationToken ct) =>
        {
            var updated = await store.UpdateAsync(db, t.OrgId, screenCode, id, body, ct);
            return updated is null
                ? Results.NotFound(new { error = $"Không tìm thấy bản ghi #{id} trên màn hình '{screenCode}'." })
                : Results.Ok(updated);
        });

        group.MapDelete("/{screenCode}/{id:long}", async (
            string screenCode,
            long id,
            HtcParityStoreService store,
            AppDbContext db,
            ITenantContext t,
            CancellationToken ct) =>
        {
            var ok = await store.DeleteAsync(db, t.OrgId, screenCode, id, ct);
            return ok
                ? Results.Ok(new { deleted = true, id, screenCode })
                : Results.NotFound(new { error = $"Không tìm thấy bản ghi #{id} trên màn hình '{screenCode}'." });
        });

        // Alias cho testcarregister.html (khắc phục dead link /api/testcarregisters trong UI_DEAD_LINKS.tsv)
        var tcr = app.MapGroup("/api/testcarregisters").RequireAuthorization();

        tcr.MapGet("/", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var qry = db.CarTestCars.AsNoTracking().Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer))
            {
                var dl = dealer.Trim();
                qry = qry.Where(r => r.DealerCode != null && r.DealerCode.Contains(dl));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim() switch
                {
                    "Draft" => "P",
                    "Approved" => "A",
                    "Rejected" => "R",
                    var other => other
                };
                qry = qry.Where(r => r.TestCarStatus == st);
            }

            var items = await qry.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TestCarCode,
                r.DealerCode,
                status = r.TestCarStatus == "P" ? "Draft" : r.TestCarStatus == "A" ? "Approved" : r.TestCarStatus == "R" ? "Rejected" : r.TestCarStatus,
                r.CreatedAt,
                r.ApprovedAt,
                r.RejectReason,
                cars = db.CarTestCarDtls.Count(c => c.OrgId == t.OrgId && c.TestCarId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        });

        tcr.MapPost("/", async (ParityTestCarCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Vui lòng nhập Mã đại lý." });
            var cars = (dto.Cars ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (cars.Count == 0)
                return Results.BadRequest(new { error = "Cần ít nhất 1 số khung VIN." });
            if (await TestCarFlagRules.CheckCarsFreeAsync(db, t.OrgId, cars.Select(c => c.Vin)) is string busy)
                return Results.BadRequest(new { error = busy });

            var no = "TCR" + DateTime.Now.ToString("yyMMddHHmmss");
            var header = new CarTestCar
            {
                OrgId = t.OrgId,
                TestCarCode = no,
                DealerCode = dto.DealerCode.Trim(),
                TestCarStatus = "P",
                CreatedAt = DateTime.Now
            };
            db.CarTestCars.Add(header);
            await db.SaveChangesAsync();

            foreach (var c in cars)
            {
                var vin = c.Vin!.Trim().ToUpperInvariant();
                db.CarTestCarDtls.Add(new CarTestCarDtl
                {
                    OrgId = t.OrgId,
                    TestCarId = header.Id,
                    CarId = vin,
                    VIN = vin,
                    ModelCode = c.ModelCode?.Trim(),
                    TestCarStatusDtl = "P"
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { testCarCode = no, cars = cars.Count });
        });

        tcr.MapGet("/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.CarTestCars.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no.Trim());
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy đăng ký '{no}'." });
            var cars = await db.CarTestCarDtls.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.TestCarId == h.Id)
                .Select(c => new { c.CarId, vin = c.VIN, c.ModelCode, statusDtl = c.TestCarStatusDtl })
                .ToListAsync();
            return Results.Ok(new { h.TestCarCode, cars });
        });

        tcr.MapPost("/{no}/{action}", async (string no, string action, ParityTestCarActionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var act = action.Trim().ToLowerInvariant();
            if (act != "approve" && act != "reject")
                return Results.BadRequest(new { error = "Thao tác không hợp lệ." });
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no.Trim());
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy đăng ký '{no}'." });
            if (h.TestCarStatus != "P")
                return Results.BadRequest(new { error = $"Đề nghị đang '{h.TestCarStatus}', chỉ xử lý khi 'P'." });

            var target = act == "approve" ? "A" : "R";
            h.TestCarStatus = target;
            h.ApprovedAt = DateTime.Now;
            h.ApprovedBy = user.Identity?.Name ?? "system";
            if (act == "reject") h.RejectReason = dto?.Reason?.Trim() ?? "Từ chối";

            var dtls = await db.CarTestCarDtls.Where(x => x.OrgId == t.OrgId && x.TestCarId == h.Id).ToListAsync();
            foreach (var d in dtls)
                d.TestCarStatusDtl = target;
            if (act == "approve")
                await TestCarFlagRules.SetFlagAsync(db, t.OrgId, dtls, TestCarFlagRules.Active, h.ApprovedAt.Value, h.ApprovedBy);

            await db.SaveChangesAsync();
            return Results.Ok(new { h.TestCarCode, status = target == "A" ? "Approved" : "Rejected" });
        });

        return app;
    }
}
