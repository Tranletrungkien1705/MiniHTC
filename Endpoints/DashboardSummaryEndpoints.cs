using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Endpoints;

/// <summary>
/// Endpoint tổng hợp bảng điều khiển & chỉ số điều hành liên phân hệ (1 round-trip thay thế 19 lời gọi đồng thời).
/// </summary>
public static class DashboardSummaryEndpoints
{
    public static WebApplication MapDashboardSummaryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard/summary", async (AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var orgId = t.OrgId;
            var now = DateTime.Now;
            var warnExpiryCutoff = now.AddDays(30);

            var dealers = await db.Dealers.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct);
            var areas = await db.Areas.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct);
            var storages = await db.Storages.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct);
            var banks = await db.MstBanks.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct);

            var soStatuses = await db.SalesOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => x.Status)
                .ToListAsync(ct);

            var dcQuery = db.DealerContracts.AsNoTracking().Where(x => x.OrgId == orgId);
            var dcStatuses = await dcQuery.Select(x => new { x.Status, x.TotalAmount }).ToListAsync(ct);

            var doStatuses = await db.DeliveryOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => x.Status)
                .ToListAsync(ct);

            var dealsData = await db.DealerDeals.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.DealNo })
                .CountAsync(ct);
            var dealsRevenue = await db.DealerDealDetails.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .SumAsync(x => (decimal?)x.PriceAFVAT, ct) ?? 0m;

            var mapCars = await db.CarVinMasters.AsNoTracking()
                .CountAsync(c => c.OrgId == orgId && (c.FlagActive ?? "1") == "1", ct);
            var availVins = await db.CarVinMasters.AsNoTracking()
                .CountAsync(v => v.OrgId == orgId && (v.FlagActive ?? "1") == "1" && (v.VINFreeStatus ?? "1") == "1" && (v.MappedVin == null || v.MappedVin == ""), ct);

            var shippedCount = await db.DeliveryOrderCars.AsNoTracking()
                .Where(c => c.OrgId == orgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.CarId != null)
                .Select(c => c.CarId!)
                .Distinct()
                .CountAsync(ct);
            var tonKhoTotal = Math.Max(0, mapCars - shippedCount);

            var pmData = await db.PmtPayments.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.PaymentStatus, x.TotalAmount })
                .ToListAsync(ct);

            var grtData = await db.BankGuarantees.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.Status, x.FlagSettled, x.TotalAmount, x.DateExpired })
                .ToListAsync(ct);

            var mortActiveCount = await db.BankCarMortages.AsNoTracking()
                .CountAsync(x => x.OrgId == orgId && x.FlagActive == "1", ct);
            var mortTotalCount = await db.BankCarMortages.AsNoTracking()
                .CountAsync(x => x.OrgId == orgId, ct);

            var vatData = await db.VatInvoices.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.VatHTCStatus, x.TotalValPmt })
                .ToListAsync(ct);

            var roRows = await db.RepairOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.Status })
                .ToListAsync(ct);

            var roSvcTotal = await db.RoServiceItems.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;
            var roPartTotal = await db.RoPartItems.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;

            var stockIns = await db.PartStockIns.AsNoTracking()
                .CountAsync(x => x.OrgId == orgId && x.Status == "3", ct);

            var wcData = await db.WarrantyClaims.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.Status, Total = x.PartsCost + x.LaborCost })
                .ToListAsync(ct);

            var warrantyReports = await db.ServiceWarrantyClaims.AsNoTracking()
                .CountAsync(x => x.OrgId == orgId, ct);

            var recentOrders = await db.SalesOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .OrderByDescending(x => x.Id)
                .Take(6)
                .Select(o => new { o.SoCode, o.DealerCode, o.OrderType, o.Status, o.CreatedAt, o.CreatedDate })
                .ToListAsync(ct);

            var topRoIds = roRows.Take(6).Select(r => r.Id).ToList();
            var topSvcByRo = (await db.RoServiceItems.AsNoTracking()
                .Where(s => s.OrgId == orgId && topRoIds.Contains(s.RoId))
                .GroupBy(s => s.RoId)
                .Select(g => new { RoId = g.Key, Sum = g.Sum(s => s.Amount) })
                .ToListAsync(ct))
                .ToDictionary(x => x.RoId, x => x.Sum);
            var topPartByRo = (await db.RoPartItems.AsNoTracking()
                .Where(p => p.OrgId == orgId && topRoIds.Contains(p.RoId))
                .GroupBy(p => p.RoId)
                .Select(g => new { RoId = g.Key, Sum = g.Sum(p => p.Amount) })
                .ToListAsync(ct))
                .ToDictionary(x => x.RoId, x => x.Sum);

            var recentRos = roRows.Take(6).Select(r => new
            {
                rONo = r.RONo,
                r.LicensePlate,
                r.CusName,
                r.Status,
                total = (topSvcByRo.TryGetValue(r.Id, out var sv) ? sv : 0m) + (topPartByRo.TryGetValue(r.Id, out var pt) ? pt : 0m)
            }).ToList();

            var recentGrts = await db.BankGuarantees.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .OrderByDescending(x => x.Id)
                .Take(6)
                .Select(g => new { g.GuaranteeNo, g.BankGuaranteeNo, g.DealerCode, g.BankCode, g.GuaranteeType, g.Status, g.TotalAmount })
                .ToListAsync(ct);

            var allStatuses = new List<string?>();
            allStatuses.AddRange(soStatuses);
            allStatuses.AddRange(dcStatuses.Select(x => x.Status));
            allStatuses.AddRange(doStatuses);
            allStatuses.AddRange(grtData.Select(x => x.Status));
            allStatuses.AddRange(pmData.Select(x => x.PaymentStatus));
            allStatuses.AddRange(roRows.Select(x => x.Status));
            allStatuses.AddRange(wcData.Select(x => x.Status));

            int approved = 0, pending = 0, inProgress = 0, rejected = 0;
            foreach (var st in allStatuses)
            {
                var u = (st ?? "").Trim().ToUpperInvariant();
                if (u is "A" or "A2" or "F" or "FNS" or "PAID" or "APPROVED" or "PAID_WC") approved++;
                else if (u is "P" or "CRE" or "PRT" or "SUBMITTED") pending++;
                else if (u is "R" or "C" or "REJ" or "REJECTED") rejected++;
                else inProgress++;
            }

            var executiveMetrics = new
            {
                soPending = soStatuses.Count(s => s == "P"),
                soApproved1 = soStatuses.Count(s => s == "A1"),
                soApproved2 = soStatuses.Count(s => s == "A2" || s == "F"),
                dcTotalAmount = dcStatuses.Sum(x => x.TotalAmount),
                doPending = doStatuses.Count(s => s == "P" || s == "A1"),
                doCompleted = doStatuses.Count(s => s == "A2" || s == "F"),
                dealsRevenue,
                pmTotalAmount = pmData.Sum(x => x.TotalAmount ?? 0m),
                pmApprovedCount = pmData.Count(x => x.PaymentStatus is "A" or "F"),
                grtTotalAmount = grtData.Sum(x => x.TotalAmount),
                grtActiveCount = grtData.Count(x => x.Status == "A" && x.FlagSettled != "1"),
                grtSettledCount = grtData.Count(x => x.FlagSettled == "1"),
                grtExpiring30Days = grtData.Count(x => x.Status == "A" && x.FlagSettled != "1" && x.DateExpired != null && x.DateExpired <= warnExpiryCutoff),
                mortActiveCount,
                mortReleasedCount = Math.Max(0, mortTotalCount - mortActiveCount),
                vatTotalAmount = vatData.Sum(x => x.TotalValPmt),
                vatPublishedCount = vatData.Count(x => x.VatHTCStatus == "F"),
                roTotalRevenue = roSvcTotal + roPartTotal,
                roCompletedCount = roRows.Count(r => r.Status is "PAID" or "FNS"),
                roActiveCount = roRows.Count(r => r.Status is "HRO" or "INGA" or "RPRD" or "CEND"),
                wclaimTotalValue = wcData.Sum(w => w.Total),
                wclaimPendingCount = wcData.Count(w => w.Status == "Submitted"),
                wclaimApprovedOrPaidCount = wcData.Count(w => w.Status is "Approved" or "Paid"),
            };

            return Results.Ok(new
            {
                dealers,
                areas,
                storages,
                banks,
                salesOrders = soStatuses.Count,
                dealerContracts = dcStatuses.Count,
                deliveryOrders = doStatuses.Count,
                deals = dealsData,
                mapCars,
                availVins,
                tonKhoTotal,
                bankPms = pmData.Count,
                bankGrts = grtData.Count,
                bankMortages = mortTotalCount,
                vatInvoices = vatData.Count,
                repairOrders = roRows.Count,
                stockIns,
                wclaims = wcData.Count,
                warrantyReports,
                recentOrders,
                recentRos,
                recentGrts,
                statusBreakdown = new { approved, pending, inProgress, rejected },
                executiveMetrics,
            });
        }).RequireAuthorization();

        return app;
    }
}
