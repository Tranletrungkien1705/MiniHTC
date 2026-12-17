using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 10 Turbo — Cụm 12 màn hình Operations / Common / Utility / Popup / Bank / DMS40 / ServiceClient (0 dòng sửa Program.cs):
/// 1. TERP.HTCClient/Views/Sales/RetailContract/FrmSearchCustomer.cs (Tìm & chọn nhanh Khách hàng đại lý)
/// 2. TERP.HTCClient/Views/Sales/FrmSearchCar_PayReDiscount.cs (Tìm xe đề nghị chiết khấu thanh toán)
/// 3. TERP.HTCClient/Views/SalesDealer/FrmSearchCarForDealer.cs (Tìm xe bán sang đại lý khác — ActualSpec)
/// 4. TERP.HTCClient/Views/SalesDealer/FrmSearchCarForPDI.cs (Tìm xe lập yêu cầu PDI đại lý)
/// 5. TERP.HTCClient/Views/Sales/Redeem/FrmSearchVinForRedeem.cs (Tìm VIN đề nghị giải chấp)
/// 6. TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_SearchCar_FnExp_PmDc.cs (Tìm xe DMS40 tính CPTC & CKTT)
/// 7. TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_SearchCar_TM.cs (Tìm xe đa điều kiện BBBG vận chuyển DMS40)
/// 8. TERP.HTCClient/Views/Sales/Payment/FrmPopUpFile_BL.cs (Popup file đính kèm Bảo lãnh ngân hàng)
/// 9. TERP.HTCClient/Views/Sales/Payment/FrmPopupLoaiTien.cs (Popup chọn loại chuyển tiền INHOUSE/IPBS)
/// 10. V20/TERP.HTCServiceClient/Views/Services/FrmHistoryGXDK.cs (Tra cứu & xóa lịch sử Thời gian giao xe dự kiến)
/// 11. V20/TERP.HTCServiceClient/Views/DeviceScan/FrmScanDevice.cs + FrmPopInfoVIP.cs (Quét thẻ RFID & Popup thông tin VIP)
/// 12. V20/TERP.HTCServiceClient/Views/Inventory/FrmPopUpOO.cs (Popup cảnh báo đơn đặt phụ tùng chậm về / chưa về)
/// </summary>
public static class OperationsWave10Endpoints
{
    private static string Actor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string EscapeLikePattern(string raw)
    {
        var escaped = (raw ?? "").Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return "%" + escaped + "%";
    }

    private static DateTime? TryParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var raw = s.Trim();
        string[] fmts = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy", "yyyy-MM" };
        if (DateTime.TryParseExact(raw, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            return d;
        return null;
    }

    private static Dictionary<string, string> ParseJsonDict(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task UpsertConfigAsync(AppDbContext db, Guid orgId, string key, string value, string? desc)
    {
        var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == orgId && c.ConfigKey == key);
        if (row is null)
        {
            db.Configs.Add(new SysConfig
            {
                OrgId = orgId,
                ConfigKey = key,
                ConfigValue = value,
                Description = desc,
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            row.ConfigValue = value;
            if (desc is not null) row.Description = desc;
            row.UpdatedAt = DateTime.Now;
        }
    }

    private static void LogSessionAction(AppDbContext db, Guid orgId, string prefix, string svc, string fn, string info, ClaimsPrincipal principal)
    {
        var now = DateTime.Now;
        db.SysSessionHists.Add(new SysSessionHist
        {
            OrgId = orgId,
            SessionId = $"{prefix}-{now:yyyyMMdd.HHmmss.ffffff}",
            RootSvCode = svc,
            RootUserCode = Actor(principal),
            ServiceCode = svc,
            UserCode = Actor(principal),
            FunctionName = fn,
            LanguageCode = "vi",
            DateTimeLogin = now,
            InfoInternal = info,
            CreatedDateTime = now,
            CreatedBy = Actor(principal),
            LogLUDateTime = now,
            LogLUBy = Actor(principal)
        });
    }

    private static async Task<(string? DealerCode, bool IsHtc)> ResolveUserContextAsync(AppDbContext db, Guid orgId, ClaimsPrincipal principal)
    {
        var actor = Actor(principal);
        if (string.IsNullOrWhiteSpace(actor)) return (null, true);
        var norm = actor.Trim().ToUpperInvariant();
        var user = await db.SysUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.OrgId == orgId && u.UserCode.ToUpper() == norm);
        if (user is null) return (null, true);
        if (string.Equals(user.FlagSysAdmin, "1", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        var dc = (user.DealerCode ?? "").Trim();
        if (dc.Length == 0 || string.Equals(dc, "HTC", StringComparison.OrdinalIgnoreCase) || string.Equals(dc, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        var dealer = await db.Dealers.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dc.ToUpperInvariant());
        if (dealer is not null && string.Equals(dealer.FlagDirect, "1", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        return (dc, false);
    }

    private static async Task EnsurePlanedDeliveryHisTableAsync(AppDbContext db)
    {
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS ""Ser_Ro_PlanedDeliveryDate_His"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""OrgId"" TEXT NOT NULL,
                    ""AutoID"" TEXT NOT NULL,
                    ""ROID"" INTEGER NOT NULL,
                    ""PlanedDeliveryDate"" TEXT NOT NULL,
                    ""Remark"" TEXT NULL,
                    ""FlagCurrent"" TEXT NOT NULL DEFAULT '1',
                    ""CreatedDate"" TEXT NOT NULL,
                    ""CreatedBy"" TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS ""IX_SerRoPlanedDeliveryHis_Org_RO""
                    ON ""Ser_Ro_PlanedDeliveryDate_His"" (""OrgId"", ""ROID"", ""AutoID"");");
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS public.""Ser_Ro_PlanedDeliveryDate_His"" (
                    ""Id"" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    ""OrgId"" uuid NOT NULL,
                    ""AutoID"" text NOT NULL,
                    ""ROID"" bigint NOT NULL,
                    ""PlanedDeliveryDate"" timestamp NOT NULL,
                    ""Remark"" text NULL,
                    ""FlagCurrent"" text NOT NULL DEFAULT '1',
                    ""CreatedDate"" timestamp NOT NULL DEFAULT now(),
                    ""CreatedBy"" text NULL
                );
                CREATE INDEX IF NOT EXISTS ""IX_SerRoPlanedDeliveryHis_Org_RO""
                    ON public.""Ser_Ro_PlanedDeliveryDate_His"" (""OrgId"", ""ROID"", ""AutoID"");");
        }
    }

    private static void AddDbParam(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private static readonly (string FieldName, string ColumnName)[] TmFilterColumns =
    {
        ("CarID", "Mã xe"),
        ("VIN", "VIN"),
        ("SpecCode", "Đặc tả xe"),
        ("SpecDescription", "Mô tả"),
        ("EngineNo", "Số máy"),
        ("ColorCode", "Mã màu"),
        ("ColorNameVn", "Tên màu"),
        ("DlrCtrNo", "Số HĐ"),
        ("GuaranteeNo", "Số bảo lãnh"),
        ("BankCode", "Ngân hàng BL"),
        ("GuaranteeStatus", "Trạng thái BL"),
        ("TransportMinutesNo", "Số BBBG"),
        ("TransportMinutesDtlStatus", "Trạng thái BBBG"),
        ("DeliveryOrderNo", "LXX"),
        ("DeliveryEndDate", "Ngày nhận xe")
    };

    public static WebApplication MapOperationsWave10Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmSearchCustomer.cs — Tìm kiếm & chọn nhanh Khách hàng đại lý
        // Nguồn: TERP.HTCClient/Views/Sales/RetailContract/FrmSearchCustomer.cs:39-180
        // =====================================================================
        app.MapGet("/api/ops/w10/search-customer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? customerCode, string? fullName, string? phoneNo, string? idCardNo, string? dealerCode,
            int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var q = db.DealerCustomers.Where(c => c.OrgId == t.OrgId);

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(c => c.DealerCode.ToUpper() == udc);
            }
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode.ToUpper() == dc);
            }

            if (!string.IsNullOrWhiteSpace(customerCode))
            {
                var pat = EscapeLikePattern(customerCode);
                q = q.Where(c => EF.Functions.Like(c.CustomerCode, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                var pat = EscapeLikePattern(fullName);
                q = q.Where(c => EF.Functions.Like(c.FullName, pat, "\\") || (c.FullNameEN != null && EF.Functions.Like(c.FullNameEN, pat, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(phoneNo))
            {
                var pat = EscapeLikePattern(phoneNo);
                q = q.Where(c => EF.Functions.Like(c.PhoneNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(idCardNo))
            {
                var pat = EscapeLikePattern(idCardNo);
                q = q.Where(c => c.IDCardNo != null && EF.Functions.Like(c.IDCardNo, pat, "\\"));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(c => c.CreatedDate).ThenBy(c => c.CustomerCode)
                .Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var provs = (await db.MstProvinces.Where(pr => pr.OrgId == t.OrgId)
                .Select(pr => new { pr.ProvinceCode, pr.ProvinceName }).ToListAsync())
                .GroupBy(pr => pr.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ProvinceName, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((c, idx) =>
            {
                provs.TryGetValue(c.ProvinceCode ?? "", out var provName);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    c.CustomerCode,
                    c.DealerCode,
                    c.FullName,
                    c.FullNameEN,
                    c.PhoneNo,
                    c.TaxCode,
                    c.Address,
                    c.ProvinceCode,
                    provinceName = provName,
                    c.IDCardNo,
                    c.IDCardType,
                    c.Email,
                    c.CreatedDate
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items, provinces = provs.Select(kv => new { provinceCode = kv.Key, provinceName = kv.Value }).OrderBy(x => x.provinceCode) });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-customer/quick-create", async (
            W10QuickCustomerDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var fullName = (dto.FullName ?? "").Trim();
            if (fullName.Length == 0)
                return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidFullName", message = "Họ tên khách hàng không được rỗng!" });

            var phoneNo = (dto.PhoneNo ?? "").Trim();
            if (phoneNo.Length < 8)
                return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidPhoneNo", message = "Số điện thoại khách hàng không hợp lệ!" });

            var idCardNo = (dto.IDCardNo ?? "").Trim();
            if (idCardNo.Length > 0)
            {
                var dupId = await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.IDCardNo != null && c.IDCardNo.ToUpper() == idCardNo.ToUpperInvariant());
                if (dupId)
                    return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_ExistIDCardNo", message = "Đã tồn tại khách hàng khác có cùng số CMND/CCCD!" });
            }

            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var dealerCode = !isHtc
                ? (userDealer ?? "HTC")
                : (!string.IsNullOrWhiteSpace(dto.DealerCode) ? dto.DealerCode.Trim().ToUpperInvariant() : "HTC");
            var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(dto.CustomerCode)
                ? $"KH-{now:yyMMddHHmmss}"
                : dto.CustomerCode.Trim().ToUpperInvariant();

            var exists = await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode.ToUpper() == code);
            if (exists)
                return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidCustomerCode", message = $"Mã khách hàng {code} đã tồn tại!" });

            var cust = new DealerCustomer
            {
                OrgId = t.OrgId,
                CustomerCode = code,
                DealerCode = dealerCode,
                CusTypeCode = string.IsNullOrWhiteSpace(dto.CusTypeCode) ? "CANHAN" : dto.CusTypeCode.Trim().ToUpperInvariant(),
                FullName = fullName,
                FullNameEN = dto.FullNameEN?.Trim(),
                PhoneNo = phoneNo,
                Address = (dto.Address ?? "").Trim(),
                ProvinceCode = dto.ProvinceCode?.Trim().ToUpperInvariant(),
                TaxCode = dto.TaxCode?.Trim(),
                IDCardNo = idCardNo.Length > 0 ? idCardNo : null,
                IDCardType = string.IsNullOrWhiteSpace(dto.IDCardType) ? "CCCD" : dto.IDCardType.Trim(),
                Email = dto.Email?.Trim(),
                CreatedBy = Actor(principal),
                CreatedAt = now,
                CreatedDate = now,
                LogLUDateTime = now,
                LogLUBy = Actor(principal)
            };

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.DealerCustomers.Add(cust);
                LogSessionAction(db, t.OrgId, "W10-CUS", "WSHTC", "FrmSearchCustomer", $"QuickCreate={code}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { customerCode = cust.CustomerCode, cust.FullName, cust.PhoneNo, cust.DealerCode, created = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-customer/select", async (
            W10CustomerSelectDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var code = (dto.CustomerCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "DealerSalesDealerCustomerGet", message = "Hãy chọn khách hàng!" });

            var cust = await db.DealerCustomers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode.ToUpper() == code);
            if (cust is null)
                return Results.NotFound(new { error = "DealerSalesDealerCustomerGet", customerCode = code, message = $"Không tìm thấy khách hàng {code}!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-CUS", "WSHTC", "FrmSearchCustomer", $"Selected={cust.CustomerCode}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    cust.CustomerCode,
                    cust.DealerCode,
                    cust.FullName,
                    cust.FullNameEN,
                    cust.PhoneNo,
                    cust.Address,
                    cust.ProvinceCode,
                    cust.IDCardNo,
                    cust.IDCardType,
                    cust.TaxCode,
                    cust.Email
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmSearchCar_PayReDiscount.cs — Tìm xe tính chiết khấu thanh toán
        // Nguồn: TERP.HTCClient/Views/Sales/FrmSearchCar_PayReDiscount.cs:118-194
        // =====================================================================
        app.MapGet("/api/ops/w10/search-car-payrediscount", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? vin, string? dateFrom, string? dateTo, int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var dtFrom = TryParseDate(dateFrom);
            var dtTo = TryParseDate(dateTo);

            var excludedVins = (from pv in db.PaymentReqDiscountVins.Where(x => x.OrgId == t.OrgId)
                                join ph in db.PaymentReqDiscounts.Where(x => x.OrgId == t.OrgId && x.Status != "C")
                                    on pv.PRDiscountNo equals ph.PRDiscountNo
                                select pv.VIN).Distinct();

            var q = from dtl in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                    join deal in db.DealerDeals.Where(x => x.OrgId == t.OrgId && x.DealerCodeBuyer == null && x.CustomerCodeBuyer != null && x.CustomerCodeBuyer != "") on dtl.DealId equals deal.Id
                    join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on (dtl.VIN ?? dtl.CarId) equals cv.VIN into cvg
                    from car in cvg.DefaultIfEmpty()
                    where !excludedVins.Contains(dtl.VIN ?? dtl.CarId)
                    select new { dtl, deal, car };

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(x => x.deal.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(x => (x.dtl.VIN != null && EF.Functions.Like(x.dtl.VIN, pat, "\\"))
                    || EF.Functions.Like(x.dtl.CarId, pat, "\\"));
            }
            if (dtFrom.HasValue)
            {
                q = q.Where(x => x.dtl.DeliveryDate != null && x.dtl.DeliveryDate >= dtFrom.Value);
            }
            if (dtTo.HasValue)
            {
                var end = dtTo.Value.AddDays(1);
                q = q.Where(x => x.dtl.DeliveryDate != null && x.dtl.DeliveryDate < end);
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(x => x.dtl.DeliveryDate ?? x.deal.DealDate)
                .ThenBy(x => x.dtl.VIN ?? x.dtl.CarId)
                .Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var salesMen = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SalesManCode, s.SalesManName }).ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SalesManName, StringComparer.OrdinalIgnoreCase);
            var vins = rows.Select(r => r.dtl.VIN ?? r.dtl.CarId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var doDates = (await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && vins.Contains(d.Vin))
                .Select(d => new { d.Vin, d.DeliveryEndDate }).ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DeliveryEndDate, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                var vinVal = r.dtl.VIN ?? r.dtl.CarId;
                var spCode = r.car?.SpecCode ?? "";
                specs.TryGetValue(spCode, out var spDesc);
                salesMen.TryGetValue(r.deal.SalesManCode ?? "", out var smName);
                doDates.TryGetValue(vinVal, out var dlvEnd);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = r.car?.CarId ?? r.dtl.CarId,
                    vin = vinVal,
                    specCode = spCode,
                    specDescription = spDesc,
                    deliveryEndDate = dlvEnd,
                    deliveryDate = r.dtl.DeliveryDate,
                    dlrContractNo = r.deal.DlrContractNo,
                    smName = smName ?? r.deal.SalesManCode,
                    cusInvoiceDate = r.dtl.CusInvoiceDate,
                    unitPriceActual = r.car?.UnitPriceActual ?? r.dtl.PriceAFVAT
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-car-payrediscount/select", async (
            W10VinListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "PRD_PaymentReqDiscount_UpdateMulti", message = "Chưa chọn xe nào cho đề nghị chiết khấu thanh toán!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && (vins.Contains(c.VIN.ToUpper()) || (c.CarId != null && vins.Contains(c.CarId.ToUpper()))))
                .Select(c => new { c.CarId, c.VIN, c.SpecCode, c.UnitPriceActual })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "CarCarGet", message = "Không tìm thấy xe hợp lệ trong hệ thống!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-PRD", "WSHTC", "FrmSearchCar_PayReDiscount", $"SelectedCars={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmSearchCarForDealer.cs — Tìm xe bán sang đại lý khác (ActualSpec)
        // Nguồn: TERP.HTCClient/Views/SalesDealer/FrmSearchCarForDealer.cs:67-246
        // =====================================================================
        app.MapGet("/api/ops/w10/search-car-for-dealer/filters", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.Status == "1"
                    && d.DealerCode != "HTC" && d.DealerCode != "HTC.PUBLIC")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.SpecDesc })
                .ToListAsync();
            return Results.Ok(new { dealers, models, specs });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w10/search-car-for-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? carId, string? vin, string? modelCode, string? actualSpec, string? prevDealerCode, bool? inStock,
            int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var q = from c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.FlagActive == null))
                    join dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId) on (c.CarId ?? c.VIN) equals dd.CarId
                    join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on dd.DealId equals d.Id
                    join dord in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F") on c.VIN equals dord.Vin
                    select new { c, dtl = dd, deal = d, dord };

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(x => (x.deal.DealerCodeBuyer != null && x.deal.DealerCodeBuyer.ToUpper() == udc)
                    || x.deal.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var pat = EscapeLikePattern(carId);
                q = q.Where(x => x.c.CarId != null && EF.Functions.Like(x.c.CarId, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(x => EF.Functions.Like(x.c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.c.ModelCode != null && x.c.ModelCode.ToUpper() == mc);
            }
            // Canonical parity (#B08 FrmSearchCarForDealer.cs:150): bộ lọc Spec trên form lọc cột ActualSpec
            if (!string.IsNullOrWhiteSpace(actualSpec))
            {
                var asp = actualSpec.Trim().ToUpperInvariant();
                q = q.Where(x => x.c.ActualSpec != null && x.c.ActualSpec.ToUpper() == asp);
            }
            if (!string.IsNullOrWhiteSpace(prevDealerCode))
            {
                var pdc = prevDealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.deal.DealerCodeBuyer != null && x.deal.DealerCodeBuyer.ToUpper() == pdc);
            }
            if (inStock == true)
            {
                q = q.Where(x => x.dtl.FlagCurrent == "1");
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderBy(x => x.c.VIN).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN, c.ColorExtName, c.ColorIntName }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var ctrCars = (await db.DlrContractCars.Where(cc => cc.OrgId == t.OrgId && cc.FlagCancel != "1")
                .Select(cc => new { cc.CtrCarId, cc.DlrContractNo, cc.ModelCode, cc.SpecCode, cc.ColorCode }).ToListAsync())
                .GroupBy(cc => $"{cc.ModelCode}|{cc.SpecCode}|{cc.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                var mc = r.c.ModelCode ?? "";
                models.TryGetValue(mc, out var modelName);
                specs.TryGetValue(r.c.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(r.c.ActualSpec ?? "", out var actualSpecDesc);
                colors.TryGetValue($"{mc}|{r.c.ColorCode}", out var co);
                ctrCars.TryGetValue($"{mc}|{r.c.ActualSpec ?? r.c.SpecCode}|{r.c.ColorCode}", out var ctrCar);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = r.c.CarId ?? r.c.VIN,
                    vin = r.c.VIN,
                    modelCode = mc,
                    modelName,
                    specCode = r.c.SpecCode,
                    specDesc,
                    actualSpec = r.c.ActualSpec,
                    actualSpecDesc = actualSpecDesc ?? specDesc,
                    colorCode = r.c.ColorCode,
                    colorVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/'),
                    colorEn = co is null ? null : $"{co.ColorExtName ?? co.ColorCode}/{co.ColorIntName ?? ""}".TrimEnd('/'),
                    dlsdpDealerCode = r.deal.DealerCodeBuyer ?? r.deal.DealerCode,
                    pdiCtrCarId = r.dtl.CtrCarId ?? ctrCar?.CtrCarId,
                    pdiDlrContractNo = r.deal.DlrContractNo ?? ctrCar?.DlrContractNo ?? r.c.DlrCtrNo
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-car-for-dealer/select", async (
            W10VinListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "DealerSalesDealGet_Car", message = "Chưa chọn xe!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && (vins.Contains(c.VIN.ToUpper()) || (c.CarId != null && vins.Contains(c.CarId.ToUpper()))))
                .Select(c => new { c.CarId, c.VIN, c.ModelCode, c.ActualSpec, c.ColorCode })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "DealerSalesDealGet_Car", message = "Không tìm thấy xe hợp lệ!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-SCD", "WSHTC", "FrmSearchCarForDealer", $"SelectedCars={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmSearchCarForPDI.cs — Tìm xe lập yêu cầu PDI đại lý
        // Nguồn: TERP.HTCClient/Views/SalesDealer/FrmSearchCarForPDI.cs:101-228
        // =====================================================================
        app.MapGet("/api/ops/w10/search-car-for-pdi", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? dlrContractNo, string? vin, string? modelCode, string? dealerCode,
            int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var ctrFilter = (dlrContractNo ?? "").Trim();
            var hasContractFilter = ctrFilter.Length > 0;

            var q = from c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.FlagActive == null))
                    join dtl in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1") on (c.CarId ?? c.VIN) equals dtl.CarId
                    join deal in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on dtl.DealId equals deal.Id
                    join dord in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F") on c.VIN equals dord.Vin
                    select new { c, dtl, deal, dord };

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(x => x.deal.DealerCode.ToUpper() == udc || (x.c.DealerCode != null && x.c.DealerCode.ToUpper() == udc));
            }
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.deal.DealerCode.ToUpper() == dc || (x.c.DealerCode != null && x.c.DealerCode.ToUpper() == dc));
            }

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(x => EF.Functions.Like(x.c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.c.ModelCode != null && x.c.ModelCode.ToUpper() == mc);
            }
            if (hasContractFilter)
            {
                var ctrKey = ctrFilter.ToUpperInvariant();
                var ctrDtls = from ch in db.DlrContracts.Where(ch => ch.OrgId == t.OrgId && ch.Status == "A" && ch.DlrContractNo.ToUpper() == ctrKey)
                              join cd in db.DlrContractDetails.Where(cd => cd.OrgId == t.OrgId) on ch.Id equals cd.ContractId
                              select new { cd.ModelCode, cd.SpecCode, cd.ColorCode };
                q = q.Where(x => ctrDtls.Any(cd => cd.ModelCode == x.c.ModelCode && cd.SpecCode == x.c.SpecCode && cd.ColorCode == x.c.ColorCode));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderBy(x => x.c.VIN).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var activeCtrMap = new Dictionary<string, (string DlrContractNo, string? FullName, DateTime? DlvExpectedDate)>(StringComparer.OrdinalIgnoreCase);
            if (hasContractFilter)
            {
                var ctrKey = ctrFilter.ToUpperInvariant();
                var cInfo = await (from ch in db.DlrContracts.Where(ch => ch.OrgId == t.OrgId && ch.Status == "A" && ch.DlrContractNo.ToUpper() == ctrKey)
                                   join cd in db.DlrContractDetails.Where(cd => cd.OrgId == t.OrgId) on ch.Id equals cd.ContractId
                                   select new { cd.ModelCode, cd.SpecCode, cd.ColorCode, ch.DlrContractNo, ch.CustomerName, cd.DlvExpectedDate }).ToListAsync();
                foreach (var ci in cInfo)
                    activeCtrMap[$"{ci.ModelCode}|{ci.SpecCode}|{ci.ColorCode}"] = (ci.DlrContractNo, ci.CustomerName, ci.DlvExpectedDate);
            }

            var custNames = (await db.DealerCustomers.Where(cu => cu.OrgId == t.OrgId)
                .Select(cu => new { cu.CustomerCode, cu.FullName }).ToListAsync())
                .GroupBy(cu => cu.CustomerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().FullName, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                var mc = r.c.ModelCode ?? "";
                models.TryGetValue(mc, out var modelName);
                specs.TryGetValue(r.c.SpecCode ?? "", out var specDesc);
                colors.TryGetValue($"{mc}|{r.c.ColorCode}", out var co);
                activeCtrMap.TryGetValue($"{mc}|{r.c.SpecCode}|{r.c.ColorCode}", out var ctrMatch);
                custNames.TryGetValue(r.deal.CustomerCodeBuyer ?? "", out var custName);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = r.c.CarId ?? r.c.VIN,
                    vin = r.c.VIN,
                    modelCode = mc,
                    modelName,
                    specCode = r.c.SpecCode,
                    specDesc,
                    colorCode = r.c.ColorCode,
                    colorVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/'),
                    dlrContractNo = ctrMatch.DlrContractNo ?? r.c.DlrCtrNo ?? r.dord.DlrCtrNo,
                    dealerCode = r.deal.DealerCode,
                    ddcFullName = ctrMatch.FullName ?? custName,
                    dlvExpectedDate = ctrMatch.DlvExpectedDate ?? r.dord.DeliveryExpectDate,
                    flagDlrContractNo = hasContractFilter ? "1" : "0"
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-car-for-pdi/select", async (
            W10VinListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "DealerSalesContractGet_Car", message = "Chưa chọn xe cho yêu cầu PDI!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.CarId, c.VIN, c.ModelCode, c.SpecCode, c.DlrCtrNo })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "DealerSalesContractGet_Car", message = "Không tìm thấy xe hợp lệ cho PDI!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-PDI", "WSHTC", "FrmSearchCarForPDI", $"SelectedCars={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmSearchVinForRedeem.cs — Tìm VIN đề nghị giải chấp
        // Nguồn: TERP.HTCClient/Views/Sales/Redeem/FrmSearchVinForRedeem.cs:60-325
        // =====================================================================
        app.MapGet("/api/ops/w10/search-vin-redeem/banks", async (AppDbContext db, ITenantContext t) =>
        {
            var banks = await db.MstBanks
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1" && b.FlagMortageBank == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName })
                .ToListAsync();
            return Results.Ok(new { count = banks.Count, items = banks });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w10/search-vin-redeem", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? vin, string? bankCode, string? docReqDateFrom, string? docReqDateTo, string? typeDMReq,
            int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var dtFrom = TryParseDate(docReqDateFrom);
            var dtTo = TryParseDate(docReqDateTo);

            var excludedRedeem = db.RedeemRequestLines
                .Where(rl => rl.OrgId == t.OrgId && rl.DMReqDtlStatus != "R" && rl.DMReqDtlStatus != "C")
                .Select(rl => rl.VIN)
                .Distinct();

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.MortageBankCode != null && c.MortageBankCode != "" && c.MortageBankCode != "HTC.HO"
                && !excludedRedeem.Contains(c.VIN));
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var bc = bankCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.MortageBankCode != null && c.MortageBankCode.ToUpper() == bc);
            }

            var cars = await q.OrderBy(c => c.VIN).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var docJoin = await (from dc in db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin) && (x.DRDtlStatus == "A1" || x.DRDtlStatus == "A2"))
                                 join dh in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on dc.DocReqId equals dh.Id
                                 select new { dc.Vin, dh.DocReqNo, dh.DealerCode, dh.TypeCRR, dc.DRDtlStatus, dh.CreatedAt }).ToListAsync();
            var docByVin = docJoin.GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var grtJoin = await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                 join gh in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on gd.GuaranteeId equals gh.Id
                                 select new { gd.VIN, gh.GuaranteeNo, gh.BankCode, gh.BankCodeMonitor, gd.DateExpired }).ToListAsync();
            var grtByVin = grtJoin.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dlvByVin = (await db.DlvMinutesSet.Where(m => m.OrgId == t.OrgId && vins.Contains(m.VIN))
                .Select(m => new { m.VIN, m.DlvMinutesNo, m.Status }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var wantType = (typeDMReq ?? "").Trim().ToUpperInvariant();
            var filtered = cars.Where(c =>
            {
                if (!docByVin.TryGetValue(c.VIN, out var dr)) return false;
                grtByVin.TryGetValue(c.VIN, out var grt);
                if (dtFrom.HasValue && dr.CreatedAt < dtFrom.Value) return false;
                if (dtTo.HasValue && dr.CreatedAt >= dtTo.Value.AddDays(1)) return false;
                if (wantType is "DEALER" or "NORMAL" or "SPECIAL")
                {
                    if (!string.Equals(dr.TypeCRR, wantType, StringComparison.OrdinalIgnoreCase)) return false;
                }
                else
                {
                    if (wantType == "GUARANTEE" && grt is null) return false;
                    if (wantType == "DIRECT" && grt is not null) return false;
                }
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);

            var today = DateTime.Today;
            var items = pageRows.Select((c, idx) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(c.ActualSpec ?? "", out var actualSpecDesc);
                docByVin.TryGetValue(c.VIN, out var dr);
                grtByVin.TryGetValue(c.VIN, out var grt);
                dlvByVin.TryGetValue(c.VIN, out var dlv);
                int? ngayConLai = grt?.DateExpired is DateTime exp ? (int)(exp.Date - today).TotalDays : null;
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = c.CarId ?? c.VIN,
                    vin = c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    specDesc,
                    c.ActualSpec,
                    actualSpecDesc,
                    c.EngineNo,
                    c.CONo,
                    c.CQNo,
                    c.DeclarationNo,
                    c.DocumentsStatus,
                    c.MortageBankCode,
                    c.DRFullDocDate,
                    dealerCode = dr?.DealerCode ?? c.DealerCode,
                    drDtlStatus = dr?.DRDtlStatus,
                    typeCRR = dr?.TypeCRR,
                    guaranteeNo = grt?.GuaranteeNo,
                    pgBankCode = grt?.BankCode,
                    pgBankCodeMonitor = grt?.BankCodeMonitor,
                    ngayConLaiBL = ngayConLai,
                    bbbgNo = dlv?.DlvMinutesNo,
                    bbbgStatus = dlv?.Status
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/search-vin-redeem/select", async (
            W10VinListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "RD_ReqRedeemGet", message = "Chưa chọn VIN giải chấp!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.CarId, c.VIN, c.MortageBankCode, c.DocumentsStatus })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "RD_ReqRedeemGet", message = "Không tìm thấy VIN hợp lệ!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-RDM", "WSHTC", "FrmSearchVinForRedeem", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmDMS40_2019_SearchCar_FnExp_PmDc.cs — Tìm xe DMS40 tính CPTC & CKTT
        // Nguồn: TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_SearchCar_FnExp_PmDc.cs:84-555
        // =====================================================================
        app.MapGet("/api/ops/w10/dms40-search-car-fnexp/dealers", async (AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId && d.Status == "1");
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                dq = dq.Where(d => d.DealerCode.ToUpper() == udc);
            }
            var dealers = await dq
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            return Results.Ok(new { count = dealers.Count, items = dealers });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/dms40-search-car-fnexp/query", async (
            W10FnExpSearchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var tdFrom = TryParseDate(dto.TermDateFrom);
            var tdTo = TryParseDate(dto.TermDateTo);
            var tpFrom = TryParseDate(dto.TermPrevDateFrom);
            var tpTo = TryParseDate(dto.TermPrevDateTo);
            if (tdFrom is null || tdTo is null || tpFrom is null || tpTo is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Phải nhập đủ 4 mốc Kỳ tính CPTC hiện tại và Kỳ trước!" });
            if (dto.FnExpPercent is null or < 0m or > 100m || dto.PmtDsTcgPercent is null or < 0m or > 100m)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Lãi suất CPTC và CKTT phải nằm trong khoảng 0..100%!" });

            var dtAppFrom = TryParseDate(dto.OsodApprovedDateFrom);
            var dtAppTo = TryParseDate(dto.OsodApprovedDateTo);

            var q = from c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.FlagActive == null))
                    join so in db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C")
                        on c.SOCode equals so.SoCode into sog
                    from s in sog.DefaultIfEmpty()
                    select new { c, s };

            var effectiveDealer = !isHtc && !string.IsNullOrWhiteSpace(userDealer) ? userDealer : dto.DealerCode;
            if (!string.IsNullOrWhiteSpace(effectiveDealer))
            {
                var dc = effectiveDealer.Trim().ToUpperInvariant();
                q = q.Where(x => (x.c.DealerCode != null && x.c.DealerCode.ToUpper() == dc)
                    || (x.s != null && x.s.DealerCode.ToUpper() == dc));
            }
            if (!string.IsNullOrWhiteSpace(dto.CptcStatus))
            {
                var st = dto.CptcStatus.Trim();
                q = q.Where(x => (x.c.CPTCStatus ?? "0") == st);
            }
            if (dtAppFrom.HasValue)
                q = q.Where(x => x.s != null && (x.s.ApprovedDate ?? x.s.CreatedAt) >= dtAppFrom.Value);
            if (dtAppTo.HasValue)
            {
                var end = dtAppTo.Value.AddDays(1);
                q = q.Where(x => x.s != null && (x.s.ApprovedDate ?? x.s.CreatedAt) < end);
            }

            var p = Math.Max(1, dto.Page ?? 1);
            var ps = Math.Clamp(dto.PageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderBy(x => x.c.CarId ?? x.c.VIN).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.AssemblyStatus }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var vins = rows.Select(r => r.c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var grtDates = (await (from gd in db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId && vins.Contains(g.VIN))
                                   join gh in db.BankGuarantees.Where(h => h.OrgId == t.OrgId && h.Status != "R" && h.Status != "C") on gd.GuaranteeId equals gh.Id
                                   select new { gd.VIN, DateEnd = gd.DateEnd ?? gh.DateEnd, gd.TotalCompletedDate }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var termDays = Math.Max(1, (int)(tdTo.Value.Date - tdFrom.Value.Date).TotalDays + 1);
            var fnRate = dto.FnExpPercent.Value / 100m / 360m;
            var pdRate = dto.PmtDsTcgPercent.Value / 100m / 360m;

            static int CalcFnDays(DateTime? totalCompletedDate, DateTime? dutyEndDate, DateTime tFrom, DateTime tTo, DateTime tPrevTo)
            {
                if (dutyEndDate is null) return 0;
                var d = dutyEndDate.Value.Date;
                DateTime endCap;
                if (totalCompletedDate.HasValue && totalCompletedDate.Value.Date >= tFrom && totalCompletedDate.Value.Date <= tTo)
                    endCap = totalCompletedDate.Value.Date;
                else if (!totalCompletedDate.HasValue || totalCompletedDate.Value.Date > tTo)
                    endCap = tTo;
                else
                    return 0;

                if (d >= tFrom && d <= tTo) return Math.Max(0, (int)(endCap - d).TotalDays);
                if (d < tFrom) return Math.Max(0, (int)(endCap - tPrevTo).TotalDays);
                return 0;
            }

            var items = rows.Select((r, idx) =>
            {
                specs.TryGetValue(r.c.SpecCode ?? "", out var sp);
                grtDates.TryGetValue(r.c.VIN, out var grt);
                var price = r.c.UnitPriceActual ?? r.c.UnitPriceInit ?? 0m;
                var asm = (sp?.AssemblyStatus ?? "CKD").Trim().ToUpperInvariant();
                var isCbu = asm == "CBU";
                var depRatio = isCbu ? 0.30m : 0.15m;
                var grtRatio = isCbu ? 0.70m : 0.85m;

                var depDutyEnd = r.c.DepositDutyEndDate ?? r.s?.DepositDutyEndDate;
                var dateEnd = grt?.DateEnd ?? r.s?.GrtEndDate;
                var totalComp = grt?.TotalCompletedDate;

                var fnDepDays = CalcFnDays(totalComp, depDutyEnd, tdFrom.Value.Date, tdTo.Value.Date, tpTo.Value.Date);
                var fnGrtDays = CalcFnDays(totalComp, dateEnd, tdFrom.Value.Date, tdTo.Value.Date, tpTo.Value.Date);

                var depAmt = Math.Round(depRatio * price * fnRate * fnDepDays, 0);
                var grtAmt = Math.Round(grtRatio * price * fnRate * fnGrtDays, 0);

                var soType = (r.s?.OrderType ?? "").Trim().ToUpperInvariant();
                var spCode = (r.s?.SPCode ?? "").Trim().ToUpperInvariant();
                var pdDays = 0;
                if ((soType == "P" || (soType == "U" && spCode == "CCK"))
                    && r.c.CarCancelDate is null
                    && totalComp.HasValue && totalComp.Value.Date >= tdFrom.Value.Date && totalComp.Value.Date <= tdTo.Value.Date)
                {
                    var maxCap = isCbu ? 30 : 15;
                    if (dateEnd is null)
                        pdDays = maxCap;
                    else
                    {
                        var zzz = Math.Max(0, (int)(dateEnd.Value.Date - totalComp.Value.Date).TotalDays);
                        pdDays = Math.Min(maxCap, zzz);
                    }
                }
                var pdAmt = Math.Round(grtRatio * price * pdRate * pdDays, 0);

                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = r.c.CarId ?? r.c.VIN,
                    vin = r.c.VIN,
                    dealerCode = r.c.DealerCode ?? r.s?.DealerCode,
                    soCode = r.c.SOCode,
                    modelCode = r.c.ModelCode,
                    specCode = r.c.SpecCode,
                    specDesc = sp?.SpecDesc,
                    assemblyStatus = asm,
                    unitPriceActual = price,
                    osodApprovedDate = r.s?.ApprovedDate,
                    cptcStatus = r.c.CPTCStatus ?? "0",
                    flagEarlyCancel = r.c.FlagEarlyCancel ?? "0",
                    termActual = termDays,
                    fnDepositCountDate = fnDepDays,
                    fnDepositAmount = depAmt,
                    fnGrtCountDate = fnGrtDays,
                    fnGrtAmount = grtAmt,
                    fnTotalAmount = depAmt + grtAmt,
                    pdCountDate = pdDays,
                    pdAmount = pdAmt
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/dms40-search-car-fnexp/select", async (
            W10CarIdListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var carIds = (dto.CarIds ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (carIds.Count == 0)
                return Results.BadRequest(new { error = "CarCarGet", message = "Chưa chọn xe!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-FNEXP", "WSHTC", "FrmDMS40_2019_SearchCar_FnExp_PmDc", $"SelectedCars={carIds.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = carIds.Count, carIds });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmDMS40_2019_SearchCar_TM.cs — Tìm xe đa điều kiện BBBG DMS40
        // Nguồn: TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_SearchCar_TM.cs:117-655
        // =====================================================================
        const string TmColsPrefix = "W10_TM_COLS:";

        app.MapGet("/api/ops/w10/dms40-search-car-tm/columns", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = TmColsPrefix + Actor(principal).ToUpperInvariant();
            var cfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            var d = ParseJsonDict(cfg?.ConfigValue);
            var csv = d.GetValueOrDefault("visibleColumns") ?? "CarID,VIN,SpecCode,SpecDescription,ColorCode,ColorNameVn,DlrCtrNo,GuaranteeNo,BankCode,GuaranteeStatus,TransportMinutesNo,TransportMinutesDtlStatus";
            var activeSet = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var columns = TmFilterColumns.Select(c => new
            {
                fieldName = c.FieldName,
                columnName = c.ColumnName,
                visible = activeSet.Contains(c.FieldName)
            }).ToList();

            return Results.Ok(new
            {
                conditions = new[]
                {
                    new { code = "1", name = "Mã xe" },
                    new { code = "2", name = "VIN" },
                    new { code = "3", name = "Số HĐ" },
                    new { code = "4", name = "Có thể tạo BBBG (1=có thể)" },
                    new { code = "5", name = "Ngày nhận xe từ" },
                    new { code = "6", name = "Ngày nhận xe đến" },
                    new { code = "7", name = "Số bảo lãnh" }
                },
                visibleColumns = activeSet.ToList(),
                description = cfg?.Description,
                columns
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w10/dms40-search-car-tm/columns", async (
            W10TmColumnsPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = TmColsPrefix + Actor(principal).ToUpperInvariant();
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            var cur = ParseJsonDict(existing?.ConfigValue);
            string colsCsv;
            if (dto.VisibleColumns is not null)
            {
                var valid = TmFilterColumns.Select(x => x.FieldName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var chosen = dto.VisibleColumns.Select(x => (x ?? "").Trim()).Where(x => valid.Contains(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (chosen.Count == 0)
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Phải chọn ít nhất 1 cột hiển thị!" });
                colsCsv = string.Join(",", chosen);
            }
            else
            {
                colsCsv = cur.GetValueOrDefault("visibleColumns") ?? "CarID,VIN";
            }

            var payload = JsonSerializer.Serialize(new { visibleColumns = colsCsv });
            var desc = dto.Description is not null ? dto.Description.Trim() : existing?.Description;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, key, payload, desc);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { visibleColumns = colsCsv.Split(','), description = desc, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/dms40-search-car-tm/query", async (
            W10TmSearchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var conds = dto.Conditions ?? new();
            if (!conds.Any(c => !string.IsNullOrWhiteSpace(c.Value)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Phải nhập ít nhất 1 điều kiện tìm kiếm!" });

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == udc);
            }

            string? grtCond = null;
            DateTime? dlvEndFrom = null;
            DateTime? dlvEndTo = null;
            bool? ableToCreateTm = null;

            foreach (var c in conds)
            {
                var code = (c.Code ?? "").Trim();
                var val = (c.Value ?? "").Trim();
                if (val.Length == 0) continue;
                switch (code)
                {
                    case "1":
                        var patId = EscapeLikePattern(val);
                        q = q.Where(x => x.CarId != null && EF.Functions.Like(x.CarId, patId, "\\"));
                        break;
                    case "2":
                        var patVin = EscapeLikePattern(val);
                        q = q.Where(x => EF.Functions.Like(x.VIN, patVin, "\\"));
                        break;
                    case "3":
                        var patCtr = EscapeLikePattern(val);
                        q = q.Where(x => x.DlrCtrNo != null && EF.Functions.Like(x.DlrCtrNo, patCtr, "\\"));
                        break;
                    case "4":
                        ableToCreateTm = val == "1";
                        break;
                    case "5":
                        dlvEndFrom = TryParseDate(val);
                        break;
                    case "6":
                        dlvEndTo = TryParseDate(val);
                        break;
                    case "7":
                        grtCond = val;
                        break;
                }
            }

            var cars = await q.OrderBy(c => c.VIN).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var grtByVin = (await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                   join gh in db.BankGuarantees.Where(x => x.OrgId == t.OrgId) on gd.GuaranteeId equals gh.Id
                                   select new { gd.VIN, gh.GuaranteeNo, gh.BankCode, gh.Status }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doByVin = (await (from dd in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin))
                                  join dh in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on dd.DoId equals dh.Id
                                  select new { dd.Vin, dh.DoNo, dd.DeliveryEndDate }).ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var tmByVin = (await db.DlvMinutesSet.Where(m => m.OrgId == t.OrgId && vins.Contains(m.VIN))
                .Select(m => new { m.VIN, m.DlvMinutesNo, m.Status }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var filtered = cars.Where(c =>
            {
                grtByVin.TryGetValue(c.VIN, out var grt);
                doByVin.TryGetValue(c.VIN, out var dord);
                tmByVin.TryGetValue(c.VIN, out var tm);
                if (!string.IsNullOrWhiteSpace(grtCond) && (grt is null || !grt.GuaranteeNo.Contains(grtCond, StringComparison.OrdinalIgnoreCase)))
                    return false;
                if (dlvEndFrom.HasValue && (dord?.DeliveryEndDate is null || dord.DeliveryEndDate < dlvEndFrom.Value))
                    return false;
                if (dlvEndTo.HasValue && (dord?.DeliveryEndDate is null || dord.DeliveryEndDate >= dlvEndTo.Value.AddDays(1)))
                    return false;
                if (ableToCreateTm == true && tm is not null)
                    return false;
                if (ableToCreateTm == false && tm is null)
                    return false;
                return true;
            }).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            if (string.Equals(dto.Export, "csv", StringComparison.OrdinalIgnoreCase))
            {
                static string CsvEsc(object? v)
                {
                    var s = v?.ToString() ?? "";
                    return (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
                        ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
                }
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("CarID,VIN,SpecCode,SpecDescription,EngineNo,ColorCode,ColorNameVn,DlrCtrNo,GuaranteeNo,BankCode,GuaranteeStatus,TransportMinutesNo,TransportMinutesDtlStatus,DeliveryOrderNo,DeliveryEndDate,UnitPriceActual");
                foreach (var c in filtered)
                {
                    specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                    colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                    grtByVin.TryGetValue(c.VIN, out var grt);
                    doByVin.TryGetValue(c.VIN, out var dord);
                    tmByVin.TryGetValue(c.VIN, out var tm);
                    var colorVn = co is null ? "" : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                    sb.AppendLine(string.Join(",",
                        CsvEsc(c.CarId ?? c.VIN), CsvEsc(c.VIN), CsvEsc(c.SpecCode), CsvEsc(specDesc),
                        CsvEsc(c.EngineNo), CsvEsc(c.ColorCode), CsvEsc(colorVn), CsvEsc(c.DlrCtrNo),
                        CsvEsc(grt?.GuaranteeNo), CsvEsc(grt?.BankCode), CsvEsc(grt?.Status),
                        CsvEsc(tm?.DlvMinutesNo), CsvEsc(tm?.Status), CsvEsc(dord?.DoNo),
                        CsvEsc(dord?.DeliveryEndDate?.ToString("yyyy-MM-dd")), CsvEsc(c.UnitPriceActual ?? 0m)));
                }
                var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
                return Results.File(bytes, "text/csv; charset=utf-8", "dms40_search_car_tm.csv");
            }

            var p = Math.Max(1, dto.Page ?? 1);
            var ps = Math.Clamp(dto.PageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var items = pageRows.Select((c, idx) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                grtByVin.TryGetValue(c.VIN, out var grt);
                doByVin.TryGetValue(c.VIN, out var dord);
                tmByVin.TryGetValue(c.VIN, out var tm);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    carId = c.CarId ?? c.VIN,
                    vin = c.VIN,
                    specCode = c.SpecCode,
                    specDescription = specDesc,
                    engineNo = c.EngineNo,
                    colorCode = c.ColorCode,
                    colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/'),
                    dlrCtrNo = c.DlrCtrNo,
                    guaranteeNo = grt?.GuaranteeNo,
                    bankCode = grt?.BankCode,
                    guaranteeStatus = grt?.Status,
                    transportMinutesNo = tm?.DlvMinutesNo,
                    transportMinutesDtlStatus = tm?.Status,
                    deliveryOrderNo = dord?.DoNo,
                    deliveryEndDate = dord?.DeliveryEndDate,
                    unitPriceActual = c.UnitPriceActual ?? 0m
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/dms40-search-car-tm/select", async (
            W10CarIdListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var carIds = (dto.CarIds ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (carIds.Count == 0)
                return Results.BadRequest(new { error = "Car_TransportMinutes_Create", message = "Chưa chọn xe để lập BBBG!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-TM", "WSHTC", "FrmDMS40_2019_SearchCar_TM", $"SelectedCars={carIds.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = carIds.Count, carIds });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmPopUpFile_BL.cs — Popup quản lý file đính kèm Bảo lãnh ngân hàng
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/FrmPopUpFile_BL.cs + BizHTC.TCFIntergration.cs:4809
        // =====================================================================
        app.MapGet("/api/ops/w10/popup-file-bl/guarantees", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(g => g.DealerCode.ToUpper() == udc);
            }
            var items = await q.OrderByDescending(g => g.CreatedAt).Take(100)
                .Select(g => new { g.GuaranteeNo, g.BankGuaranteeNo, g.DealerCode, g.BankCode, g.Status })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w10/popup-file-bl/{guaranteeNo}", async (
            string guaranteeNo, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var norm = (guaranteeNo ?? "").Trim().ToUpperInvariant();
            var grt = await db.BankGuarantees.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GuaranteeNo.ToUpper() == norm);
            if (grt is null)
                return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", guaranteeNo = norm });

            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            if (!isHtc && !string.Equals(grt.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();
            var files = await db.PmtGuaranteeAttachFiles
                .Where(f => f.OrgId == t.OrgId && f.GuaranteeNo.ToUpper() == norm)
                .OrderBy(f => f.FileIndex)
                .Select(f => new
                {
                    f.Id,
                    f.GuaranteeNo,
                    f.FileIndex,
                    f.GrtFileName,
                    f.GrtFilePath,
                    f.FileSizeInBytes,
                    f.GrtFileRemark,
                    f.LogLUDateTime,
                    f.LogLUBy
                })
                .AsNoTracking().ToListAsync();

            var allowDelete = isHtc || string.Equals(grt.Status, "P", StringComparison.OrdinalIgnoreCase);
            var allowAdd = isHtc || grt.Status is "A" or "P";
            var totalBytes = files.Sum(x => x.FileSizeInBytes ?? 0L);

            return Results.Ok(new
            {
                guaranteeNo = grt.GuaranteeNo,
                bankGuaranteeNo = grt.BankGuaranteeNo,
                dealerCode = grt.DealerCode,
                bankCode = grt.BankCode,
                status = grt.Status,
                allowAdd,
                allowDelete,
                totalSizeInBytes = totalBytes,
                count = files.Count,
                items = files
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w10/popup-file-bl/{guaranteeNo}", async (
            string guaranteeNo, W10GrtFileBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var norm = (guaranteeNo ?? "").Trim().ToUpperInvariant();
            var grt = await db.BankGuarantees.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GuaranteeNo.ToUpper() == norm);
            if (grt is null)
                return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", guaranteeNo = norm });

            var inputFiles = dto.Files ?? new();
            long totalSize = 0;
            foreach (var f in inputFiles)
            {
                var path = (f.GrtFilePath ?? "").Trim();
                var name = (f.GrtFileName ?? "").Trim();
                if (path.Length == 0)
                    return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidGrtFilePath", message = "Đường dẫn file đính kèm không được rỗng!" });
                if (name.Length == 0 || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidGrtFileName", message = "Tên file đính kèm phải hợp lệ và có đuôi .pdf!" });
                if (f.FileSizeInBytes <= 0)
                    return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidValues", message = "Kích thước file phải > 0 byte!" });
                totalSize += f.FileSizeInBytes;
            }
            if (totalSize >= 5242880)
                return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidValues", message = "Không lưu do file bảo lãnh tổng dung lượng >= 5MB!" });

            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            if (!isHtc && !string.Equals(grt.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();
            var existing = await db.PmtGuaranteeAttachFiles
                .Where(f => f.OrgId == t.OrgId && f.GuaranteeNo.ToUpper() == norm)
                .ToListAsync();

            var existingNames = existing.Select(x => x.GrtFileName ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var inputNames = inputFiles.Select(x => (x.GrtFileName ?? "").Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hasAdd = inputNames.Any(n => !existingNames.Contains(n));
            var hasDel = existingNames.Any(n => !inputNames.Contains(n));

            if (!isHtc)
            {
                if (hasAdd && grt.Status is not ("A" or "P"))
                    return Results.BadRequest(new { error = "PaymentGuarantee_SaveFile_NotAllowAddFile", message = "Đại lý chỉ được thêm file khi bảo lãnh ở trạng thái P hoặc A!" });
                if (hasDel && !string.Equals(grt.Status, "P", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "PaymentGuarantee_SaveFile_NotAllowDeleteFile", message = "Đại lý chỉ được xóa file khi bảo lãnh ở trạng thái P!" });
            }

            var now = DateTime.Now;
            var actor = Actor(principal);
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.PmtGuaranteeAttachFiles.RemoveRange(existing);
                int idx = 0;
                foreach (var f in inputFiles)
                {
                    idx++;
                    var cleanName = f.GrtFileName!.Trim();
                    var cleanPath = f.GrtFilePath!.Trim();
                    var cleanRemark = f.GrtFileRemark?.Trim();
                    db.PmtGuaranteeAttachFiles.Add(new PmtGuaranteeAttachFile
                    {
                        OrgId = t.OrgId,
                        GuaranteeNo = grt.GuaranteeNo,
                        FileIndex = idx,
                        GrtFileName = cleanName,
                        GrtFilePath = cleanPath,
                        FileSizeInBytes = f.FileSizeInBytes,
                        GrtFileRemark = cleanRemark,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                    db.PmtGuaranteeAttachFileHiss.Add(new PmtGuaranteeAttachFileHis
                    {
                        OrgId = t.OrgId,
                        GuaranteeNo = grt.GuaranteeNo,
                        FileIndex = idx,
                        GrtFileName = cleanName,
                        GrtFilePath = cleanPath,
                        FileSizeInBytes = f.FileSizeInBytes,
                        GrtFileRemark = cleanRemark,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                }
                LogSessionAction(db, t.OrgId, "W10-FBL", "WSHTC", "FrmPopUpFile_BL", $"Grt={grt.GuaranteeNo};Files={idx}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { guaranteeNo = grt.GuaranteeNo, count = idx, totalSizeInBytes = totalSize, saved = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w10/popup-file-bl/{guaranteeNo}/{fileIndex:int}", async (
            string guaranteeNo, int fileIndex, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var norm = (guaranteeNo ?? "").Trim().ToUpperInvariant();
            var grt = await db.BankGuarantees.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GuaranteeNo.ToUpper() == norm);
            if (grt is null)
                return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", guaranteeNo = norm });

            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            if (!isHtc && !string.Equals(grt.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();
            if (!isHtc && !string.Equals(grt.Status, "P", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "PaymentGuarantee_SaveFile_NotAllowDeleteFile", message = "Đại lý chỉ được xóa file khi bảo lãnh ở trạng thái P!" });

            var row = await db.PmtGuaranteeAttachFiles
                .FirstOrDefaultAsync(f => f.OrgId == t.OrgId && f.GuaranteeNo.ToUpper() == norm && f.FileIndex == fileIndex);
            if (row is null)
                return Results.NotFound(new { error = "PaymentGuarantee_SaveFile_Input_GuaranteeAttachFileTblNotFound", fileIndex });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.PmtGuaranteeAttachFileHiss.Add(new PmtGuaranteeAttachFileHis
                {
                    OrgId = t.OrgId,
                    GuaranteeNo = grt.GuaranteeNo,
                    FileIndex = row.FileIndex,
                    GrtFileName = row.GrtFileName,
                    GrtFilePath = row.GrtFilePath,
                    FileSizeInBytes = row.FileSizeInBytes ?? 0L,
                    GrtFileRemark = "DELETED: " + (row.GrtFileRemark ?? ""),
                    LogLUDateTime = DateTime.Now,
                    LogLUBy = Actor(principal)
                });
                db.PmtGuaranteeAttachFiles.Remove(row);
                LogSessionAction(db, t.OrgId, "W10-FBL", "WSHTC", "FrmPopUpFile_BL", $"Delete={grt.GuaranteeNo}:{fileIndex}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { guaranteeNo = grt.GuaranteeNo, fileIndex, deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 9. FrmPopupLoaiTien.cs — Popup chọn loại chuyển tiền (INHOUSE / IPBS)
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/FrmPopupLoaiTien.cs:14-68
        // =====================================================================
        const string TransferTypeKeyPrefix = "W10_TRANSFER_TYPE:";

        app.MapGet("/api/ops/w10/popup-transfer-type", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = TransferTypeKeyPrefix + Actor(principal).ToUpperInvariant();
            var cfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            var d = ParseJsonDict(cfg?.ConfigValue);

            var recentTrans = await db.BankingTranses.Where(b => b.OrgId == t.OrgId)
                .OrderByDescending(b => b.CreatedDate).Take(30)
                .Select(b => new { b.RQ_BankingTransNo, b.BankCode, b.BkTransType, b.BkTransStatus, b.TotalAmount })
                .ToListAsync();

            return Results.Ok(new
            {
                transferTypes = new[]
                {
                    new { code = "INHOUSE", name = "INHOUSE — Chuyển khoản nội bộ cùng hệ thống NH" },
                    new { code = "IPBS", name = "IPBS — Chuyển khoản liên ngân hàng (CITAD/Napas)" }
                },
                selectedTransferType = d.GetValueOrDefault("transferType") ?? "",
                rqBankingTransNo = d.GetValueOrDefault("rqBankingTransNo") ?? "",
                description = cfg?.Description,
                updatedAt = cfg?.UpdatedAt,
                recentTransactions = recentTrans
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/popup-transfer-type/confirm", async (
            W10TransferTypeDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var tt = (dto.TransferType ?? "").Trim().ToUpperInvariant();
            if (tt is not ("INHOUSE" or "IPBS"))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Chưa chọn loại chuyển tiền hợp lệ (INHOUSE hoặc IPBS)!" });

            var key = TransferTypeKeyPrefix + Actor(principal).ToUpperInvariant();
            var payload = JsonSerializer.Serialize(new
            {
                transferType = tt,
                rqBankingTransNo = (dto.RqBankingTransNo ?? "").Trim().ToUpperInvariant()
            });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, key, payload, dto.Description?.Trim());
                LogSessionAction(db, t.OrgId, "W10-LTT", "WSHTC", "FrmPopupLoaiTien", $"TransferType={tt};Ref={dto.RqBankingTransNo}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { transferType = tt, rqBankingTransNo = dto.RqBankingTransNo?.Trim(), description = dto.Description?.Trim(), confirmed = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w10/popup-transfer-type/preset", async (
            W10TransferTypePatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = TransferTypeKeyPrefix + Actor(principal).ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", message = "Chưa có cấu hình loại chuyển tiền đã lưu!" });

            var cur = ParseJsonDict(row.ConfigValue);
            var tt = !string.IsNullOrWhiteSpace(dto.TransferType) ? dto.TransferType.Trim().ToUpperInvariant() : (cur.GetValueOrDefault("transferType") ?? "");
            if (tt is not ("INHOUSE" or "IPBS"))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Loại chuyển tiền chỉ nhận INHOUSE hoặc IPBS!" });

            var rqNo = dto.RqBankingTransNo is not null ? dto.RqBankingTransNo.Trim().ToUpperInvariant() : (cur.GetValueOrDefault("rqBankingTransNo") ?? "");
            row.ConfigValue = JsonSerializer.Serialize(new { transferType = tt, rqBankingTransNo = rqNo });
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { transferType = tt, rqBankingTransNo = rqNo, description = row.Description, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w10/popup-transfer-type/preset", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = TransferTypeKeyPrefix + Actor(principal).ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Configs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 10. FrmHistoryGXDK.cs — Lịch sử Thời gian giao xe dự kiến (Ser_Ro_PlanedDeliveryDate_His)
        // Nguồn: V20/TERP.HTCServiceClient/Views/Services/FrmHistoryGXDK.cs + BizCarSv.Service.cs:15155-15520
        // =====================================================================
        app.MapGet("/api/ops/w10/history-gxdk", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? roNo, string? dateFrom, string? dateTo, string? plateNo, string? cusName,
            int? page, int? pageSize) =>
        {
            await EnsurePlanedDeliveryHisTableAsync(db);
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var cleanRo = (roNo ?? "").Trim().Replace("BG-", "", StringComparison.OrdinalIgnoreCase);
            var dtFrom = TryParseDate(dateFrom);
            var dtTo = TryParseDate(dateTo);

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var sql = @"
                SELECT h.""Id"", h.""AutoID"", h.""ROID"", h.""PlanedDeliveryDate"", h.""Remark"", h.""FlagCurrent"", h.""CreatedDate"", h.""CreatedBy"",
                       ro.""RONo"", ro.""LicensePlate"", ro.""CusName"", ro.""DealerCode""
                FROM ""Ser_Ro_PlanedDeliveryDate_His"" h
                LEFT JOIN ""RepairOrders"" ro ON ro.""Id"" = h.""ROID""
                WHERE h.""OrgId"" = @orgId
                ORDER BY h.""CreatedDate"" DESC, h.""Id"" DESC";

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            AddDbParam(cmd, "@orgId", db.Database.IsSqlite() ? t.OrgId.ToString() : t.OrgId);

            var all = new List<W10GxdkItem>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var pdd = reader.IsDBNull(3) ? DateTime.MinValue : Convert.ToDateTime(reader.GetValue(3), CultureInfo.InvariantCulture);
                    var cdt = reader.IsDBNull(6) ? DateTime.MinValue : Convert.ToDateTime(reader.GetValue(6), CultureInfo.InvariantCulture);
                    var rawRo = reader.IsDBNull(8) ? "" : reader.GetString(8);
                    all.Add(new W10GxdkItem(
                        reader.GetInt64(0),
                        reader.GetString(1),
                        reader.GetInt64(2),
                        rawRo,
                        string.IsNullOrEmpty(rawRo) ? "" : (rawRo.StartsWith("BG-", StringComparison.OrdinalIgnoreCase) ? rawRo : "BG-" + rawRo),
                        reader.IsDBNull(9) ? "" : reader.GetString(9),
                        reader.IsDBNull(10) ? "" : reader.GetString(10),
                        reader.IsDBNull(11) ? "" : reader.GetString(11),
                        pdd,
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.GetString(5),
                        cdt,
                        reader.IsDBNull(7) ? null : reader.GetString(7)
                    ));
                }
            }

            var filtered = all.Where(x =>
            {
                if (!isHtc && !string.IsNullOrWhiteSpace(userDealer) && !string.Equals(x.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (cleanRo.Length > 0 && !x.RawRoNo.Contains(cleanRo, StringComparison.OrdinalIgnoreCase)) return false;
                if (!string.IsNullOrWhiteSpace(plateNo) && !x.PlateNo.Contains(plateNo.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                if (!string.IsNullOrWhiteSpace(cusName) && !x.CusName.Contains(cusName.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                if (dtFrom.HasValue && x.PlanedDeliveryDate < dtFrom.Value) return false;
                if (dtTo.HasValue && x.PlanedDeliveryDate >= dtTo.Value.AddDays(1)) return false;
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var items = filtered.Skip((p - 1) * ps).Take(ps).Select((x, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                x.Id,
                x.AutoID,
                x.ROID,
                roNo = x.DisplayRoNo,
                x.PlateNo,
                x.CusName,
                x.DealerCode,
                planedDeliveryDate = x.PlanedDeliveryDate,
                x.Remark,
                x.FlagCurrent,
                x.CreatedDate,
                x.CreatedBy
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/history-gxdk", async (
            W10GxdkCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            await EnsurePlanedDeliveryHisTableAsync(db);
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var cleanRo = (dto.RoNo ?? "").Trim().Replace("BG-", "", StringComparison.OrdinalIgnoreCase);
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId
                && ((dto.RoId.HasValue && r.Id == dto.RoId.Value) || (cleanRo.Length > 0 && r.RONo.ToUpper() == cleanRo.ToUpperInvariant())));
            if (ro is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_Ro_PlanedDeliveryDate_His_NotFound", message = "Không tìm thấy lệnh sửa chữa (RO)!" });
            if (!isHtc && !string.Equals(ro.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();

            var pdd = TryParseDate(dto.PlanedDeliveryDate);
            if (pdd is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Thời gian giao xe dự kiến (PlanedDeliveryDate) không hợp lệ!" });

            var now = DateTime.Now;
            var autoId = $"GXDK-{now:yyyyMMddHHmmssfff}";
            var actor = Actor(principal);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var conn = db.Database.GetDbConnection();
                if (conn.State != ConnectionState.Open) await conn.OpenAsync();
                var dbTx = db.Database.CurrentTransaction?.GetDbTransaction();

                await using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = dbTx;
                    upd.CommandText = @"UPDATE ""Ser_Ro_PlanedDeliveryDate_His"" SET ""FlagCurrent"" = '0' WHERE ""OrgId"" = @orgId AND ""ROID"" = @roid";
                    AddDbParam(upd, "@orgId", db.Database.IsSqlite() ? t.OrgId.ToString() : t.OrgId);
                    AddDbParam(upd, "@roid", ro.Id);
                    await upd.ExecuteNonQueryAsync();
                }

                await using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = dbTx;
                    ins.CommandText = @"
                        INSERT INTO ""Ser_Ro_PlanedDeliveryDate_His"" (""OrgId"", ""AutoID"", ""ROID"", ""PlanedDeliveryDate"", ""Remark"", ""FlagCurrent"", ""CreatedDate"", ""CreatedBy"")
                        VALUES (@orgId, @autoId, @roid, @pdd, @remark, '1', @cdt, @cby)";
                    AddDbParam(ins, "@orgId", db.Database.IsSqlite() ? t.OrgId.ToString() : t.OrgId);
                    AddDbParam(ins, "@autoId", autoId);
                    AddDbParam(ins, "@roid", ro.Id);
                    AddDbParam(ins, "@pdd", db.Database.IsSqlite() ? pdd.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : pdd.Value);
                    AddDbParam(ins, "@remark", dto.Remark?.Trim());
                    AddDbParam(ins, "@cdt", db.Database.IsSqlite() ? now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : now);
                    AddDbParam(ins, "@cby", actor);
                    await ins.ExecuteNonQueryAsync();
                }

                ro.PlanedDeliveryDate = pdd.Value;
                LogSessionAction(db, t.OrgId, "W10-GXDK", "WS_SVC", "FrmHistoryGXDK", $"RO={ro.RONo};AutoID={autoId}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { autoId, roId = ro.Id, roNo = "BG-" + ro.RONo, planedDeliveryDate = pdd.Value, flagCurrent = "1", created = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w10/history-gxdk/{autoId}", async (
            string autoId, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            await EnsurePlanedDeliveryHisTableAsync(db);
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var norm = (autoId ?? "").Trim();

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            string? flagCurrent = null;
            long? roIdFound = null;
            await using (var chk = conn.CreateCommand())
            {
                chk.CommandText = @"SELECT ""FlagCurrent"", ""ROID"" FROM ""Ser_Ro_PlanedDeliveryDate_His"" WHERE ""OrgId"" = @orgId AND ""AutoID"" = @autoId";
                AddDbParam(chk, "@orgId", db.Database.IsSqlite() ? t.OrgId.ToString() : t.OrgId);
                AddDbParam(chk, "@autoId", norm);
                await using var rdr = await chk.ExecuteReaderAsync();
                if (await rdr.ReadAsync())
                {
                    flagCurrent = rdr.IsDBNull(0) ? null : rdr.GetString(0)?.Trim();
                    roIdFound = rdr.IsDBNull(1) ? null : rdr.GetInt64(1);
                }
            }

            if (flagCurrent is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_Ro_PlanedDeliveryDate_His_NotFound", autoId = norm });
            if (!isHtc && roIdFound.HasValue)
            {
                var roOwner = await db.RepairOrders.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roIdFound.Value);
                if (roOwner is not null && !string.Equals(roOwner.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.Forbid();
            }
            if (flagCurrent == "1")
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Ro_PlanedDeliveryDate_His_NotFound", message = "Không được xóa Thời gian GXDK mới nhất." });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var dbTx = db.Database.CurrentTransaction?.GetDbTransaction();
                await using (var del = conn.CreateCommand())
                {
                    del.Transaction = dbTx;
                    del.CommandText = @"DELETE FROM ""Ser_Ro_PlanedDeliveryDate_His"" WHERE ""OrgId"" = @orgId AND ""AutoID"" = @autoId AND ""FlagCurrent"" = '0'";
                    AddDbParam(del, "@orgId", db.Database.IsSqlite() ? t.OrgId.ToString() : t.OrgId);
                    AddDbParam(del, "@autoId", norm);
                    await del.ExecuteNonQueryAsync();
                }
                LogSessionAction(db, t.OrgId, "W10-GXDK", "WS_SVC", "FrmHistoryGXDK", $"Delete={norm}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { autoId = norm, deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmScanDevice.cs + FrmPopInfoVIP.cs — Quét thẻ RFID & tra cứu VIP
        // Nguồn: V20/TERP.HTCServiceClient/Views/DeviceScan/FrmScanDevice.cs:240-924
        // =====================================================================
        const string ScanDeviceCfgPrefix = "W10_SCAN_DEVICE:";

        app.MapGet("/api/ops/w10/device-scan/config", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = ScanDeviceCfgPrefix + Actor(principal).ToUpperInvariant();
            var cfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            var d = ParseJsonDict(cfg?.ConfigValue);
            return Results.Ok(new
            {
                readerIp = d.GetValueOrDefault("readerIp") ?? "192.168.1.234",
                readerPort = int.TryParse(d.GetValueOrDefault("readerPort"), out var rp) ? rp : 1969,
                hostIp = d.GetValueOrDefault("hostIp") ?? "192.168.1.96",
                hostPort = int.TryParse(d.GetValueOrDefault("hostPort"), out var hp) ? hp : 9000,
                comMode = int.TryParse(d.GetValueOrDefault("comMode"), out var cm) ? cm : 1,
                antennaSel = int.TryParse(d.GetValueOrDefault("antennaSel"), out var ant) ? ant : 1,
                dealerCode = d.GetValueOrDefault("dealerCode") ?? "",
                description = cfg?.Description,
                updatedAt = cfg?.UpdatedAt
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w10/device-scan/config", async (
            W10ScanDeviceCfgDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = ScanDeviceCfgPrefix + Actor(principal).ToUpperInvariant();
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            var cur = ParseJsonDict(existing?.ConfigValue);

            var readerIp = dto.ReaderIp is not null ? dto.ReaderIp.Trim() : (cur.GetValueOrDefault("readerIp") ?? "192.168.1.234");
            var hostIp = dto.HostIp is not null ? dto.HostIp.Trim() : (cur.GetValueOrDefault("hostIp") ?? "192.168.1.96");
            var readerPort = dto.ReaderPort ?? (int.TryParse(cur.GetValueOrDefault("readerPort"), out var crp) ? crp : 1969);
            var hostPort = dto.HostPort ?? (int.TryParse(cur.GetValueOrDefault("hostPort"), out var chp) ? chp : 9000);
            var comMode = dto.ComMode ?? (int.TryParse(cur.GetValueOrDefault("comMode"), out var ccm) ? ccm : 1);
            var antennaSel = dto.AntennaSel ?? (int.TryParse(cur.GetValueOrDefault("antennaSel"), out var cant) ? cant : 1);
            var dealerCode = dto.DealerCode is not null ? dto.DealerCode.Trim().ToUpperInvariant() : (cur.GetValueOrDefault("dealerCode") ?? "");

            if (readerPort is <= 0 or > 65535 || hostPort is <= 0 or > 65535)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Cổng kết nối ReaderPort/HostPort phải nằm trong 1..65535!" });
            if (comMode is < 0 or > 2)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ComMode chỉ nhận 0 (COM), 1 (TCP/IP) hoặc 2 (RS485)!" });

            var payload = JsonSerializer.Serialize(new
            {
                readerIp,
                readerPort = readerPort.ToString(CultureInfo.InvariantCulture),
                hostIp,
                hostPort = hostPort.ToString(CultureInfo.InvariantCulture),
                comMode = comMode.ToString(CultureInfo.InvariantCulture),
                antennaSel = antennaSel.ToString(CultureInfo.InvariantCulture),
                dealerCode
            });
            var desc = dto.Description is not null ? dto.Description.Trim() : existing?.Description;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, key, payload, desc);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { readerIp, readerPort, hostIp, hostPort, comMode, antennaSel, dealerCode, description = desc, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/device-scan/decode", async (
            W10ScanDecodeDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var rawCard = (dto.CardNo ?? "").Trim().ToUpperInvariant();
            var memberNo = (dto.MemberNo ?? "").Trim().ToUpperInvariant();
            if (memberNo.Length == 0)
            {
                if (rawCard.Length >= 11)
                    memberNo = rawCard.Substring(4, 7);
                else if (rawCard.Length > 0)
                    memberNo = rawCard;
            }
            if (memberNo.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.SerCarGet_FromMemberNo", message = "Mã thẻ RFID hoặc MemberNo không hợp lệ!" });

            var displayCard = rawCard.Length > 0 ? rawCard : memberNo;
            if (displayCard.StartsWith("1")) displayCard = "VN" + displayCard[1..];
            else if (displayCard.StartsWith("2")) displayCard = "VC" + displayCard[1..];
            else if (displayCard.StartsWith("3")) displayCard = "VS" + displayCard[1..];

            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);
            var q = db.ServiceCars.Where(sc => sc.OrgId == t.OrgId && sc.FlagActive == "1"
                && sc.MemberCarID != null && sc.MemberCarID.ToUpper() == memberNo);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(sc => sc.DealerCode != null && sc.DealerCode.ToUpper() == udc);
            }
            else if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dc = dto.DealerCode.Trim().ToUpperInvariant();
                q = q.Where(sc => sc.DealerCode != null && sc.DealerCode.ToUpper() == dc);
            }

            var car = await q.FirstOrDefaultAsync();
            if (car is null)
                return Results.NotFound(new { error = "ErrCarSv.SerCarGet_FromMemberNo", memberNo, cardNoDisplay = displayCard, message = $"Không tìm thấy xe hội viên VIP {memberNo}!" });

            var cus = await db.ServiceCustomers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == car.CusID && c.DealerCode == car.DealerCode);
            var model = await db.ServiceModels.AsNoTracking()
                .FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);
            var modelDisplay = model is not null
                ? $"{model.TradeMarkCode ?? "HYUNDAI"} - {model.ModelName ?? car.ModelCode}"
                : (car.ModelCode ?? "");

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-RFID", "W10_DEVICE_SCAN", "FrmScanDevice",
                    $"Card={displayCard};MemberNo={memberNo};Plate={car.PlateNo};Cus={cus?.CusName ?? car.CusName}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    cardNoDisplay = displayCard,
                    memberNo,
                    car.DealerCode,
                    car.FrameNo,
                    car.PlateNo,
                    cusName = cus?.CusName ?? car.CusName ?? "",
                    cusMobile = cus?.Mobile ?? car.CusMobile ?? "",
                    modelName = modelDisplay
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapGet("/api/ops/w10/device-scan/history", async (AppDbContext db, ITenantContext t) =>
        {
            var logs = await db.SysSessionHists
                .Where(h => h.OrgId == t.OrgId && h.ServiceCode == "W10_DEVICE_SCAN")
                .OrderByDescending(h => h.DateTimeLogin)
                .Take(50)
                .Select(h => new { h.SessionId, h.UserCode, h.DateTimeLogin, h.InfoInternal })
                .ToListAsync();
            return Results.Ok(new { count = logs.Count, items = logs });
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmPopUpOO.cs — Cảnh báo đơn đặt phụ tùng chậm về / chưa về
        // Nguồn: V20/TERP.HTCServiceClient/Views/Inventory/FrmPopUpOO.cs:40-128
        // =====================================================================
        app.MapGet("/api/ops/w10/popup-part-oo", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? orderNo, string? partCode, string? typeOrder, bool? onlyOverdue,
            int? page, int? pageSize) =>
        {
            var (userDealer, isHtc) = await ResolveUserContextAsync(db, t.OrgId, principal);

            var q = from d in db.SerPartOrderDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.SerPartOrders.Where(x => x.OrgId == t.OrgId && x.IsActive == "1" && x.Status != "1") on d.OrderPartID equals h.Id
                    select new { d, h };

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.ToUpperInvariant();
                q = q.Where(x => x.h.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(orderNo))
            {
                var pat = EscapeLikePattern(orderNo);
                q = q.Where(x => x.h.OrderNo != null && EF.Functions.Like(x.h.OrderNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pat = EscapeLikePattern(partCode);
                q = q.Where(x => EF.Functions.Like(x.d.PartID, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(typeOrder))
            {
                var to = typeOrder.Trim().ToUpperInvariant();
                q = q.Where(x => x.h.TypeOrder != null && x.h.TypeOrder.ToUpper() == to);
            }

            var joined = await q.OrderBy(x => x.h.SendDate ?? x.h.CreateDate).ThenBy(x => x.h.OrderNo).AsNoTracking().ToListAsync();
            var today = DateTime.Today;
            var pendingList = joined
                .Select(x =>
                {
                    var delivered = x.d.DeliveryQuantity ?? 0m;
                    var pending = x.d.Quantity - delivered;
                    var soNgayCham = x.h.SendDate.HasValue ? Math.Max(0, (int)(today - x.h.SendDate.Value.Date).TotalDays) : 0;
                    return new { x.d, x.h, pending, soNgayCham };
                })
                .Where(x => x.pending > 0m)
                .Where(x => onlyOverdue != true || x.soNgayCham > 0)
                .ToList();

            var parts = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName }).ToListAsync())
                .GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().PartName, StringComparer.OrdinalIgnoreCase);

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = pendingList.Count;
            var overdueCount = pendingList.Count(x => x.soNgayCham > 0);
            var items = pendingList.Skip((p - 1) * ps).Take(ps).Select((x, idx) =>
            {
                parts.TryGetValue(x.d.PartID, out var partName);
                var typeText = (x.h.TypeOrder ?? "") switch
                {
                    "1" => "Thường",
                    "2" => "Khẩn",
                    "3" => "Bảo hành",
                    _ => x.h.TypeOrder ?? ""
                };
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    orderNo = x.h.OrderNo,
                    dealerCode = x.h.DealerCode,
                    createDate = x.h.CreateDate,
                    sendDate = x.h.SendDate,
                    typeOrder = x.h.TypeOrder,
                    typeOrderText = typeText,
                    partCode = x.d.PartID,
                    vieName = partName ?? x.d.PartID,
                    quantity = x.d.Quantity,
                    deliveryQuantity = x.d.DeliveryQuantity ?? 0m,
                    pendingDeliveryQty = x.pending,
                    soNgayCham = x.soNgayCham,
                    isOverdue = x.soNgayCham > 0
                };
            }).ToList();

            return Results.Ok(new { total, overdueCount, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w10/popup-part-oo/acknowledge", async (
            W10PartOoAckDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var orderNo = (dto.OrderNo ?? "").Trim().ToUpperInvariant();
            if (orderNo.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Số đơn đặt hàng phụ tùng không được rỗng!" });

            var exists = await db.SerPartOrders.AnyAsync(o => o.OrgId == t.OrgId && o.OrderNo != null && o.OrderNo.ToUpper() == orderNo);
            if (!exists)
                return Results.NotFound(new { error = "CommonSaveMasterData_SpecialRecheck", orderNo, message = $"Không tìm thấy đơn hàng {orderNo}!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W10-OO", "WS_SVC", "FrmPopUpOO", $"Ack={orderNo};Part={dto.PartCode};Note={dto.Note}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { orderNo, partCode = dto.PartCode, note = dto.Note, acknowledged = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        return app;
    }

    private sealed record W10GxdkItem(
        long Id, string AutoID, long ROID, string RawRoNo, string DisplayRoNo,
        string PlateNo, string CusName, string DealerCode, DateTime PlanedDeliveryDate,
        string? Remark, string FlagCurrent, DateTime CreatedDate, string? CreatedBy);
}

public sealed record W10QuickCustomerDto(string? CustomerCode, string? DealerCode, string? CusTypeCode, string? FullName, string? FullNameEN, string? PhoneNo, string? Address, string? ProvinceCode, string? TaxCode, string? IDCardNo, string? IDCardType, string? Email);
public sealed record W10CustomerSelectDto(string? CustomerCode);
public sealed record W10VinListDto(List<string>? Vins);
public sealed record W10CarIdListDto(List<string>? CarIds);
public sealed record W10FnExpSearchDto(string? DealerCode, string? OsodApprovedDateFrom, string? OsodApprovedDateTo, string? TermDateFrom, string? TermDateTo, string? TermPrevDateFrom, string? TermPrevDateTo, decimal? FnExpPercent, decimal? PmtDsTcgPercent, string? CptcStatus, int? Page = 1, int? PageSize = 50);
public sealed record W10TmConditionDto(string? Code, string? Value);
public sealed record W10TmSearchDto(List<W10TmConditionDto>? Conditions, int? Page = 1, int? PageSize = 50, string? Export = null);
public sealed record W10TmColumnsPatchDto(List<string>? VisibleColumns = null, string? Description = null);
public sealed record W10GrtFileItemDto(string? GrtFileName, string? GrtFilePath, long FileSizeInBytes, string? GrtFileRemark = null);
public sealed record W10GrtFileBatchDto(List<W10GrtFileItemDto>? Files);
public sealed record W10TransferTypeDto(string? TransferType, string? RqBankingTransNo = null, string? Description = null);
public sealed record W10TransferTypePatchDto(string? TransferType = null, string? RqBankingTransNo = null, string? Description = null);
public sealed record W10GxdkCreateDto(long? RoId, string? RoNo, string? PlanedDeliveryDate, string? Remark = null);
public sealed record W10ScanDeviceCfgDto(string? ReaderIp = null, int? ReaderPort = null, string? HostIp = null, int? HostPort = null, int? ComMode = null, int? AntennaSel = null, string? DealerCode = null, string? Description = null);
public sealed record W10ScanDecodeDto(string? CardNo, string? MemberNo = null, string? DealerCode = null);
public sealed record W10PartOoAckDto(string? OrderNo, string? PartCode = null, string? Note = null);
