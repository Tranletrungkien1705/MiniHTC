using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

namespace MiniHTC.Modules.Sales;

/// <summary>
/// Wave 7 FINAL — Port 1:1 8 màn hình Sales / SalesDealer cuối cùng:
/// 1. WorkOrder\FrmQLDatHangSX               -> /api/sales/mnfpl-orders-manage
/// 2. RetailContract\FrmMngRetailContractHTC -> /api/sales/retail-contracts-htc
/// 3. FrmMngCar                              -> /api/sales/cars-xnk
/// 4. FrmMngCarVinProfile                    -> /api/sales/vin-profile
/// 5. Upgrade2019\FrmDMS40_2019_MngTransportMinutes -> /api/sales/dms40-transport-minutes
/// 6. Upgrade2019\FrmDMS40_2019_NewTransportMinutes -> /api/sales/dms40-new-transport-minutes
/// 7. SalesDealer\FrmMngDeal                 -> /api/sales/dealer-deals-manage
/// 8. SalesDealer\FrmSearchDLS_LogCarSv      -> /api/sales/dls-log-carsv
/// (FrmDMS40_2019_JobAuto đã được port đủ 1:1 trên master tại ops_dms40_job_auto.html.)
/// </summary>
public static class SalesModuleWave7Endpoints
{
    private static readonly SemaphoreSlim Wave7SchemaLock = new(1, 1);
    private static readonly HashSet<string> EnsuredWave7Keys = new(StringComparer.Ordinal);

    private static IResult Err(string code, string message, int statusCode = 400, object? extra = null) =>
        Results.Json(new { error = message, code, detail = extra }, statusCode: statusCode);

    private static string CurrentUser(HttpContext ctx) =>
        ctx.User?.FindFirst("name")?.Value
        ?? ctx.User?.FindFirst("sub")?.Value
        ?? ctx.User?.Identity?.Name
        ?? "system";

    private static string LikeEsc(string raw) =>
        "%" + raw.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_") + "%";

    private static string CleanSearchCode(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? ""
            : raw.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant();

    private static string Q(bool pg, string table) => pg ? $"public.\"{table}\"" : $"\"{table}\"";

    private static void AddParam(System.Data.Common.DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private static string CsvEsc(object? val)
    {
        var s = val switch
        {
            null => "",
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            decimal d => d.ToString(CultureInfo.InvariantCulture),
            _ => val.ToString() ?? ""
        };
        if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static IResult CsvResult(string fileName, string[] headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(CsvEsc)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(",", row.Select(CsvEsc)));
        // UTF-8 BOM ở payload CSV để Excel mở tiếng Việt đúng font, file code/HTML vẫn UTF-8 no-BOM
        var preamble = new byte[] { 0xEF, 0xBB, 0xBF };
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static async Task<IResult> RunInTxAsync(AppDbContext db, Func<Task<IResult>> action)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var res = await action();
            if (res is IStatusCodeHttpResult sc && (sc.StatusCode ?? 200) >= 400)
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return res;
            }
            await tx.CommitAsync();
            return res;
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>
    /// Đảm bảo idempotent bảng phụ và cột mở rộng dùng ở Wave 7 cho cả SQLite lẫn PostgreSQL.
    /// </summary>
    private static async Task EnsureWave7SchemaAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        var key = conn.ConnectionString ?? "";
        if (EnsuredWave7Keys.Contains(key)) return;

        await Wave7SchemaLock.WaitAsync();
        try
        {
            if (EnsuredWave7Keys.Contains(key)) return;
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var ddl = pg
                ? new[]
                {
                    "CREATE TABLE IF NOT EXISTS public.\"MstContractUpdateTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ContractUpdateType\" text NOT NULL DEFAULT '', \"ContractUpdateTypeName\" text NOT NULL DEFAULT '', \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealNo\" text NOT NULL DEFAULT '', \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL, \"CtmCareFlag\" text NULL, \"CtmCareFlagOLD\" text NULL, \"CustomerCodeBuyer\" text NULL, \"BuyerName\" text NULL, \"CustomerCodeHolder\" text NULL, \"HolderName\" text NULL, \"CustomerCodeDriver\" text NULL, \"DriverName\" text NULL, \"CustomerCodeBuyerOLD\" text NULL, \"BuyerNameOLD\" text NULL, \"CustomerCodeHolderOLD\" text NULL, \"HolderNameOLD\" text NULL, \"CustomerCodeDriverOLD\" text NULL, \"DriverNameOLD\" text NULL, \"SalesType\" text NULL, \"SalesTypeOLD\" text NULL, \"FlagDel\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealDetailUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealNo\" text NOT NULL DEFAULT '', \"CarId\" text NOT NULL DEFAULT '', \"DealDate\" text NULL, \"DealDateOLD\" text NULL, \"PlateNo\" text NULL, \"PlateNoOLD\" text NULL, \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL)",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"ApproveDTime\" timestamp NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"ApproveBy\" text NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"CancelDTime\" timestamp NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"CancelBy\" text NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"VersionDTimeCurr\" timestamp NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"VersionDTimeOld\" timestamp NULL",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"VersionCount\" integer NOT NULL DEFAULT 0",
                    "ALTER TABLE public.\"DlrContracts\" ADD COLUMN IF NOT EXISTS \"VersionUpdateBy\" text NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"CQNo\" text NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"CQStartDate\" timestamp NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"CQExpectedDate\" timestamp NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"CQEndDate\" timestamp NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"StoreDate\" timestamp NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"InvoiceSpecName\" text NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"InvoiceFactorySearch\" text NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"InvoiceTransferredSearch\" text NULL",
                    "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"DRFullDocDate\" timestamp NULL"
                }
                : new[]
                {
                    "CREATE TABLE IF NOT EXISTS \"MstContractUpdateTypes\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ContractUpdateType\" TEXT NOT NULL DEFAULT '', \"ContractUpdateTypeName\" TEXT NOT NULL DEFAULT '', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealNo\" TEXT NOT NULL DEFAULT '', \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL, \"CtmCareFlag\" TEXT NULL, \"CtmCareFlagOLD\" TEXT NULL, \"CustomerCodeBuyer\" TEXT NULL, \"BuyerName\" TEXT NULL, \"CustomerCodeHolder\" TEXT NULL, \"HolderName\" TEXT NULL, \"CustomerCodeDriver\" TEXT NULL, \"DriverName\" TEXT NULL, \"CustomerCodeBuyerOLD\" TEXT NULL, \"BuyerNameOLD\" TEXT NULL, \"CustomerCodeHolderOLD\" TEXT NULL, \"HolderNameOLD\" TEXT NULL, \"CustomerCodeDriverOLD\" TEXT NULL, \"DriverNameOLD\" TEXT NULL, \"SalesType\" TEXT NULL, \"SalesTypeOLD\" TEXT NULL, \"FlagDel\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealDetailUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealNo\" TEXT NOT NULL DEFAULT '', \"CarId\" TEXT NOT NULL DEFAULT '', \"DealDate\" TEXT NULL, \"DealDateOLD\" TEXT NULL, \"PlateNo\" TEXT NULL, \"PlateNoOLD\" TEXT NULL, \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL)"
                };

            foreach (var sql in ddl)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync();
            }

            if (!pg)
            {
                await EnsureSqliteColsAsync(conn, "DlrContracts", new[]
                {
                    ("ApproveDTime", "TEXT NULL"), ("ApproveBy", "TEXT NULL"),
                    ("CancelDTime", "TEXT NULL"), ("CancelBy", "TEXT NULL"),
                    ("VersionDTimeCurr", "TEXT NULL"), ("VersionDTimeOld", "TEXT NULL"),
                    ("VersionCount", "INTEGER NOT NULL DEFAULT 0"), ("VersionUpdateBy", "TEXT NULL")
                });
                await EnsureSqliteColsAsync(conn, "CarVinMasters", new[]
                {
                    ("CQNo", "TEXT NULL"), ("CQStartDate", "TEXT NULL"),
                    ("CQExpectedDate", "TEXT NULL"), ("CQEndDate", "TEXT NULL"),
                    ("StoreDate", "TEXT NULL"), ("InvoiceSpecName", "TEXT NULL"),
                    ("InvoiceFactorySearch", "TEXT NULL"), ("InvoiceTransferredSearch", "TEXT NULL"),
                    ("DRFullDocDate", "TEXT NULL")
                });
            }

            EnsuredWave7Keys.Add(key);
        }
        finally
        {
            Wave7SchemaLock.Release();
        }
    }

    private static async Task EnsureSqliteColsAsync(System.Data.Common.DbConnection conn, string table, (string Col, string Def)[] cols)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQL table identifier.", nameof(table));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = string.Concat("PRAGMA table_info(\"", table, "\")");
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                existing.Add(r["name"]?.ToString() ?? "");
        }
        foreach (var (col, def) in cols)
        {
            if (existing.Contains(col)) continue;
            if (!System.Text.RegularExpressions.Regex.IsMatch(col, "^[A-Za-z0-9_]+$") ||
                !System.Text.RegularExpressions.Regex.IsMatch(def, "^[A-Za-z0-9_ ()'.-]+$"))
                throw new ArgumentException("Invalid SQL column definition.");
            using var alter = conn.CreateCommand();
            alter.CommandText = string.Concat("ALTER TABLE \"", table, "\" ADD COLUMN \"", col, "\" ", def);
            await alter.ExecuteNonQueryAsync();
        }
    }

    public static WebApplication MapSalesModuleWave7Endpoints(this WebApplication app)
    {
        // =====================================================================
        // LOOKUPS CHUNG CHO WAVE 7 UI
        // =====================================================================
        app.MapGet("/api/sales/wave7/lookups", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var scope = await SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (scope is not null)
                dealersQ = dealersQ.Where(d => d.DealerCode == scope);

            var dealers = await dealersQ.OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, d.FlagDirect })
                .ToListAsync();

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc, s.SpecDescriptionSX })
                .ToListAsync();

            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorExtName })
                .ToListAsync();

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName, b.FlagMortageBank, b.FlagMonitorBank })
                .ToListAsync();

            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName, s.StorageType })
                .ToListAsync();

            var salesTypes = await db.MstDealerSalesTypes.Where(st => st.OrgId == t.OrgId && st.FlagActive == "1")
                .OrderBy(st => st.SalesType)
                .Select(st => new { st.SalesType, st.SalesTypeNameVN, st.SalesTypeName, st.SalesGroupType })
                .ToListAsync();

            return Results.Ok(new
            {
                isHTCDirect = scope is null,
                dealerScope = scope,
                dealers,
                models,
                specs,
                colors,
                banks,
                storages,
                salesTypes
            });
        }).RequireAuthorization();

        // =====================================================================
        // 1. WorkOrder\FrmQLDatHangSX — Quản lý Đơn đặt hàng sản xuất (MnfPlOrder)
        // =====================================================================
        app.MapGet("/api/sales/mnfpl-orders-manage/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? orderNo, string? ordType, string? ordMonth, string? status,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryMnfPlOrdersAsync(db, t.OrgId, orderNo, ordType, ordMonth, status, fromDate, toDate);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/mnfpl-orders-manage/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? orderNo, string? ordType, string? ordMonth, string? status,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryMnfPlOrdersAsync(db, t.OrgId, orderNo, ordType, ordMonth, status, fromDate, toDate);
            return CsvResult(
                $"FrmQLDatHangSX_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "Số đơn hàng", "Loại đơn", "Tháng đặt", "Trạng thái", "Số dòng", "Tổng SL", "Ghi chú", "Ngày tạo", "Ngày gửi" },
                items.Select(x => new object?[] { x.OrderNo, x.OrdType, x.OrdMonth, x.Status, x.LineCount, x.TotalQty, x.Remark, x.CreatedAt, x.SentAt }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/mnfpl-orders-manage/{orderNo}", async (
            string orderNo, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = orderNo.Trim().ToUpperInvariant();
            var hdr = await db.MnfPlOrders.AsNoTracking()
                .FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.OrderNo.ToUpper() == key);
            if (hdr is null)
                return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Không tìm thấy đơn đặt hàng sản xuất '{key}'.", 404);

            var lines = await db.MnfPlOrderDtls.AsNoTracking()
                .Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == hdr.Id)
                .OrderBy(l => l.MnfPlIdx)
                .Select(l => new
                {
                    l.Id, l.MnfPlIdx, l.ModelCode, l.SpecCode, l.SpecDescription, l.ColorCode,
                    l.Quantity, l.QtyOrdMonthN0, l.QtyMonthN1, l.QtyMonthN2, l.QtyMonthN3
                })
                .ToListAsync();

            return Results.Ok(new
            {
                hdr.Id, hdr.OrderNo, hdr.OrdType, hdr.OrdMonth, hdr.Remark, hdr.Status,
                hdr.CreatedAt, hdr.SentAt,
                lineCount = lines.Count,
                totalQty = lines.Sum(l => l.Quantity),
                lines
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/mnfpl-orders-manage", async (
            W7MnfPlOrderSaveDto dto, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            if (string.IsNullOrWhiteSpace(dto.OrdType))
                return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", "Loại đơn đặt hàng sản xuất không được để trống.");
            if (string.IsNullOrWhiteSpace(dto.OrdMonth))
                return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", "Tháng đặt hàng sản xuất không được để trống.");

            var lines = dto.Lines ?? new();
            if (lines.Count == 0)
                return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", "Danh sách chi tiết đặt hàng sản xuất không được trống.");

            var orderNo = string.IsNullOrWhiteSpace(dto.OrderNo)
                ? "MNF" + DateTime.Now.ToString("yyMMddHHmmssff")
                : dto.OrderNo.Trim().ToUpperInvariant();

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                if (await db.MnfPlOrders.AnyAsync(o => o.OrgId == t.OrgId && o.OrderNo.ToUpper() == orderNo))
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Đơn đặt hàng sản xuất '{orderNo}' đã tồn tại.");

                var activeSpecs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                    .Select(s => s.SpecCode).ToListAsync();
                var specSet = new HashSet<string>(activeSpecs, StringComparer.OrdinalIgnoreCase);

                foreach (var l in lines)
                {
                    if (string.IsNullOrWhiteSpace(l.ModelCode) || l.Quantity <= 0 || l.MnfPlIdx <= 0)
                        return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", "Mỗi dòng đặt hàng phải có ModelCode, MnfPlIdx > 0 và Quantity > 0.");
                    if (!string.IsNullOrWhiteSpace(l.SpecCode) && specSet.Count > 0 && !specSet.Contains(l.SpecCode.Trim()))
                        return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"SpecCode '{l.SpecCode}' không tồn tại hoặc đã ngưng sử dụng.");
                }

                var hdr = new MnfPlOrder
                {
                    OrgId = t.OrgId,
                    OrderNo = orderNo,
                    OrdType = dto.OrdType.Trim().ToUpperInvariant(),
                    OrdMonth = dto.OrdMonth.Trim(),
                    Remark = dto.Remark?.Trim(),
                    Status = "Draft",
                    CreatedAt = DateTime.Now
                };
                db.MnfPlOrders.Add(hdr);
                await db.SaveChangesAsync();

                foreach (var l in lines)
                {
                    db.MnfPlOrderDtls.Add(new MnfPlOrderDtl
                    {
                        OrgId = t.OrgId,
                        MnfPlOrderId = hdr.Id,
                        ModelCode = l.ModelCode!.Trim().ToUpperInvariant(),
                        SpecCode = l.SpecCode?.Trim().ToUpperInvariant(),
                        SpecDescription = l.SpecDescription?.Trim(),
                        ColorCode = l.ColorCode?.Trim().ToUpperInvariant(),
                        Quantity = l.Quantity,
                        MnfPlIdx = l.MnfPlIdx,
                        QtyOrdMonthN0 = l.QtyOrdMonthN0,
                        QtyMonthN1 = l.QtyMonthN1,
                        QtyMonthN2 = l.QtyMonthN2,
                        QtyMonthN3 = l.QtyMonthN3
                    });
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { hdr.OrderNo, hdr.Status, lineCount = lines.Count });
            });
        }).RequireAuthorization();

        app.MapPut("/api/sales/mnfpl-orders-manage/{orderNo}", async (
            string orderNo, W7MnfPlOrderSaveDto dto, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = orderNo.Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var hdr = await db.MnfPlOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.OrderNo.ToUpper() == key);
                if (hdr is null)
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Không tìm thấy đơn đặt hàng sản xuất '{key}'.", 404);
                if (hdr.Status != "Draft" && hdr.Status != "P")
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Đơn '{key}' đang ở trạng thái '{hdr.Status}', chỉ được sửa khi ở trạng thái Draft/P.");

                if (!string.IsNullOrWhiteSpace(dto.OrdType)) hdr.OrdType = dto.OrdType.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(dto.OrdMonth)) hdr.OrdMonth = dto.OrdMonth.Trim();
                if (dto.Remark is not null) hdr.Remark = dto.Remark.Trim();

                // Chống xóa nhầm dòng: chỉ thay thế chi tiết khi client gửi mảng Lines tường minh
                if (dto.Lines is not null)
                {
                    if (dto.Lines.Count == 0)
                        return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", "Danh sách chi tiết đặt hàng sản xuất không được trống.");

                    var activeSpecs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                        .Select(s => s.SpecCode).ToListAsync();
                    var specSet = new HashSet<string>(activeSpecs, StringComparer.OrdinalIgnoreCase);

                    foreach (var l in dto.Lines)
                    {
                        if (string.IsNullOrWhiteSpace(l.ModelCode) || l.Quantity <= 0 || l.MnfPlIdx <= 0)
                            return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", "Mỗi dòng đặt hàng phải có ModelCode, MnfPlIdx > 0 và Quantity > 0.");
                        if (!string.IsNullOrWhiteSpace(l.SpecCode) && specSet.Count > 0 && !specSet.Contains(l.SpecCode.Trim()))
                            return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"SpecCode '{l.SpecCode}' không tồn tại hoặc đã ngưng sử dụng.");
                    }

                    var oldLines = await db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == hdr.Id).ToListAsync();
                    db.MnfPlOrderDtls.RemoveRange(oldLines);
                    foreach (var l in dto.Lines)
                    {
                        db.MnfPlOrderDtls.Add(new MnfPlOrderDtl
                        {
                            OrgId = t.OrgId,
                            MnfPlOrderId = hdr.Id,
                            ModelCode = l.ModelCode!.Trim().ToUpperInvariant(),
                            SpecCode = l.SpecCode?.Trim().ToUpperInvariant(),
                            SpecDescription = l.SpecDescription?.Trim(),
                            ColorCode = l.ColorCode?.Trim().ToUpperInvariant(),
                            Quantity = l.Quantity,
                            MnfPlIdx = l.MnfPlIdx,
                            QtyOrdMonthN0 = l.QtyOrdMonthN0,
                            QtyMonthN1 = l.QtyMonthN1,
                            QtyMonthN2 = l.QtyMonthN2,
                            QtyMonthN3 = l.QtyMonthN3
                        });
                    }
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { hdr.OrderNo, hdr.Status, updated = true });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/mnfpl-orders-manage/{orderNo}/send", async (
            string orderNo, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = orderNo.Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var hdr = await db.MnfPlOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.OrderNo.ToUpper() == key);
                if (hdr is null)
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Không tìm thấy đơn đặt hàng sản xuất '{key}'.", 404);
                if (hdr.Status != "Draft" && hdr.Status != "P")
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Đơn '{key}' đã ở trạng thái '{hdr.Status}'.");

                var hasLines = await db.MnfPlOrderDtls.AnyAsync(l => l.OrgId == t.OrgId && l.MnfPlOrderId == hdr.Id);
                if (!hasLines)
                    return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"Đơn '{key}' chưa có dòng chi tiết.");

                hdr.Status = "Sent";
                hdr.SentAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { hdr.OrderNo, hdr.Status, hdr.SentAt });
            });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/mnfpl-orders-manage/{orderNo}", async (
            string orderNo, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = orderNo.Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var hdr = await db.MnfPlOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.OrderNo.ToUpper() == key);
                if (hdr is null)
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Không tìm thấy đơn đặt hàng sản xuất '{key}'.", 404);
                if (hdr.Status != "Draft" && hdr.Status != "P")
                    return Err("ErrHTC.CommonAppData_MstSOTypeNotFound", $"Đơn '{key}' đang ở trạng thái '{hdr.Status}', không thể xóa.");

                var lines = await db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == hdr.Id).ToListAsync();
                db.MnfPlOrderDtls.RemoveRange(lines);
                db.MnfPlOrders.Remove(hdr);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = true, orderNo = key });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 2. RetailContract\FrmMngRetailContractHTC — Quản lý HĐ bán lẻ (HTC)
        // =====================================================================
        app.MapGet("/api/sales/retail-contracts-htc/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dlrContractNo, string? dlrContractNoUser, string? dealerCode,
            string? customerName, string? status, string? salesType,
            string? modelCode, DateTime? fromDate, DateTime? toDate) =>
        {
            await EnsureWave7SchemaAsync(db);
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryRetailContractsHtcAsync(db, t.OrgId, effDealer, dlrContractNo, dlrContractNoUser, customerName, status, salesType, modelCode, fromDate, toDate);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/retail-contracts-htc/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dlrContractNo, string? dlrContractNoUser, string? dealerCode,
            string? customerName, string? status, string? salesType,
            string? modelCode, DateTime? fromDate, DateTime? toDate) =>
        {
            await EnsureWave7SchemaAsync(db);
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryRetailContractsHtcAsync(db, t.OrgId, effDealer, dlrContractNo, dlrContractNoUser, customerName, status, salesType, modelCode, fromDate, toDate);
            return CsvResult(
                $"FrmMngRetailContractHTC_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "Số HĐ", "Số HĐ user", "Mã ĐL", "Khách hàng", "Kiểu bán", "Ngày HĐ", "Trạng thái", "SL xe", "Tổng giá trị", "Người duyệt", "Ngày duyệt" },
                items.Select(x => new object?[] { x.DlrContractNo, x.DlrContractNoUser, x.DealerCode, x.CustomerName, x.SalesType, x.ContractDate, x.Status, x.TotalQty, x.TotalAmount, x.ApproveBy, x.ApproveDTime }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/retail-contracts-htc/{no}", async (
            string no, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var key = no.Trim().ToUpperInvariant();
            var hdr = await db.DlrContracts.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo.ToUpper() == key);
            if (hdr is null)
                return Err("ErrHTC.CommonAppData_DlrContractNotFound", $"Không tìm thấy hợp đồng bán lẻ '{key}'.", 404);

            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, hdr.DealerCode);
            if (denied is not null) return denied;

            var details = await db.DlrContractDetails.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.ContractId == hdr.Id || d.DlrContractNo == hdr.DlrContractNo))
                .OrderBy(d => d.Id)
                .Select(d => new
                {
                    d.Id, d.ModelCode, d.SpecCode, d.ColorCode, d.Qty, d.DlvExpectedDate,
                    d.Price, d.UnitPrice, d.VAT, d.AmountVAT, d.TotalAmountAfterVAT, d.TotalMoney,
                    d.ContractUpdateType, d.ProductionYear, d.OriginCar
                }).ToListAsync();

            var cars = await db.DlrContractCars.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.DlrContractNo == hdr.DlrContractNo)
                .OrderBy(c => c.CtrCarId)
                .Select(c => new
                {
                    c.Id, c.CtrCarId, c.ModelCode, c.SpecCode, c.ColorCode, c.DlvExpectedDate,
                    c.FlagCancel, c.FlagDelivery, c.UnitPrice
                }).ToListAsync();

            var history = await db.DlrContractDtlHiss.AsNoTracking()
                .Where(h => h.OrgId == t.OrgId && h.DlrContractNo == hdr.DlrContractNo)
                .OrderByDescending(h => h.VersionDTimeCurr).ThenBy(h => h.Id)
                .Select(h => new
                {
                    h.VersionDTimeCurr, h.ModelCode, h.SpecCode, h.ColorCode, h.Qty,
                    h.ContractUpdateType, h.UpdateBy, h.DlvExpectedDate
                }).ToListAsync();

            return Results.Ok(new
            {
                header = new
                {
                    hdr.Id, hdr.DlrContractNo, hdr.DlrContractNoUser, hdr.DealerCode,
                    hdr.CustomerCode, hdr.CustomerName, hdr.SalesManCode, hdr.SalesType,
                    hdr.BankCode, hdr.ContractDate, hdr.SignDate, hdr.Status,
                    hdr.VersionCount, hdr.VersionDTimeCurr, hdr.VersionUpdateBy,
                    hdr.ApproveBy, hdr.ApproveDTime, hdr.CancelBy, hdr.CancelDTime,
                    hdr.FinishBy, hdr.FinishDTime, hdr.Remark, hdr.DlrNote
                },
                details,
                cars,
                history
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/retail-contracts-htc/approve-multi", async (
            W7ContractMultiDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var nos = (dto.DlrContractNos ?? new())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (nos.Count == 0)
                return Err("ErrHTC.Dlr_Contract_ApproveMulti_Input_ContractTblInvalid", "Chưa chọn hợp đồng cần xác nhận.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var contracts = await db.DlrContracts
                    .Where(c => c.OrgId == t.OrgId && nos.Contains(c.DlrContractNo.ToUpper()))
                    .ToListAsync();

                foreach (var no in nos)
                {
                    var c = contracts.FirstOrDefault(x => string.Equals(x.DlrContractNo, no, StringComparison.OrdinalIgnoreCase));
                    if (c is null)
                        return Err("ErrHTC.CommonAppData_DlrContractNotFound", $"Không tìm thấy hợp đồng '{no}'.", 404);
                    if (c.Status != "P")
                        return Err("ErrHTC.Dlr_Contract_CheckDB_DlrCtrStatusNotMatched", $"Hợp đồng '{c.DlrContractNo}' đang ở trạng thái '{c.Status}', chỉ xác nhận khi đang 'P'.");

                    c.Status = "A";
                    c.ApproveDTime = now;
                    c.ApproveBy = actor;
                    c.ApprovedDate = now;
                    c.ApprovedBy = actor;
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { approved = nos.Count, dlrContractNos = nos });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/retail-contracts-htc/cancel-multi", async (
            W7ContractMultiDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var nos = (dto.DlrContractNos ?? new())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (nos.Count == 0)
                return Err("ErrHTC.Dlr_Contract_CancelMulti_Input_ContractTblInvalid", "Chưa chọn hợp đồng cần hủy.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var contracts = await db.DlrContracts
                    .Where(c => c.OrgId == t.OrgId && nos.Contains(c.DlrContractNo.ToUpper()))
                    .ToListAsync();

                foreach (var no in nos)
                {
                    var c = contracts.FirstOrDefault(x => string.Equals(x.DlrContractNo, no, StringComparison.OrdinalIgnoreCase));
                    if (c is null)
                        return Err("ErrHTC.CommonAppData_DlrContractNotFound", $"Không tìm thấy hợp đồng '{no}'.", 404);
                    if (c.Status != "P")
                        return Err("ErrHTC.Dlr_Contract_CheckDB_DlrCtrStatusNotMatched", $"Hợp đồng '{c.DlrContractNo}' đang ở trạng thái '{c.Status}', chỉ được hủy hợp đồng ở trạng thái 'P'.");

                    var delivered = await db.DlrContractCars.AnyAsync(cc => cc.OrgId == t.OrgId && cc.DlrContractNo == c.DlrContractNo && cc.FlagDelivery == "1");
                    if (delivered)
                        return Err("ErrHTC.Dlr_ContractDetail_Save_CtrCarIdisCancelorDelivery", $"Hợp đồng '{c.DlrContractNo}' đã có xe giao (FlagDelivery = '1'), không thể hủy.");

                    c.Status = "C";
                    c.CancelDTime = now;
                    c.CancelBy = actor;
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;

                    var cCars = await db.DlrContractCars
                        .Where(cc => cc.OrgId == t.OrgId && cc.DlrContractNo == c.DlrContractNo)
                        .ToListAsync();
                    foreach (var cc in cCars)
                    {
                        cc.FlagCancel = "1";
                        cc.LogLUDateTime = now;
                        cc.LogLUBy = actor;
                    }
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { cancelled = nos.Count, dlrContractNos = nos });
            });
        }).RequireAuthorization();

        app.MapPut("/api/sales/retail-contracts-htc/{no}/detail", async (
            string no, W7ContractDetailSaveDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = no.Trim().ToUpperInvariant();
            var rows = dto.Details ?? new();
            if (rows.Count == 0)
                return Err("ErrHTC.Dlr_ContractDetail_Save_TableDetailBeBlank", "Danh sách dòng chi tiết hợp đồng không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var hdr = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo.ToUpper() == key);
                if (hdr is null)
                    return Err("ErrHTC.CommonAppData_DlrContractNotFound", $"Không tìm thấy hợp đồng '{key}'.", 404);
                if (hdr.Status != "P" && hdr.Status != "A")
                    return Err("ErrHTC.Dlr_ContractDetail_Save_DlrCtrStatusNotMatch", $"Hợp đồng '{hdr.DlrContractNo}' ở trạng thái '{hdr.Status}', không thể sửa chi tiết.");

                var dupCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in rows)
                {
                    if (string.IsNullOrWhiteSpace(r.ModelCode) || r.Qty <= 0)
                        return Err("ErrHTC.Dlr_ContractDetailUpdate_InvalidQtyUpdate", "Mỗi dòng chi tiết phải có ModelCode và Qty > 0.");
                    if (r.DlvExpectedDate is null)
                        return Err("ErrHTC.Dlr_ContractDetail_Save_InvalidDetailDlvExpectedDate", "Ngày giao dự kiến không được để trống.");
                    if (r.DlvExpectedDate.Value.Date < hdr.ContractDate.Date)
                        return Err("ErrHTC.Dlr_ContractDetail_Save_InvalidDetailDlvExpectedDate_ContractDate", $"Ngày giao dự kiến ({r.DlvExpectedDate:yyyy-MM-dd}) không được nhỏ hơn ngày hợp đồng ({hdr.ContractDate:yyyy-MM-dd}).");
                    var dk = $"{r.ModelCode?.Trim()}|{r.SpecCode?.Trim()}|{r.ColorCode?.Trim()}|{r.DlvExpectedDate:yyyyMMdd}";
                    if (!dupCheck.Add(dk))
                        return Err("ErrHTC.Dlr_ContractDetail_Save_DuplicateKeyDetail", $"Trùng dòng chi tiết hợp đồng ({dk}).");
                }

                var blockedCar = await db.DlrContractCars.FirstOrDefaultAsync(cc =>
                    cc.OrgId == t.OrgId && cc.DlrContractNo == hdr.DlrContractNo &&
                    (cc.FlagCancel != "0" || cc.FlagDelivery != "0"));
                if (blockedCar is not null)
                    return Err("ErrHTC.Dlr_ContractDetail_Save_CtrCarIdisCancelorDelivery", $"Hợp đồng '{hdr.DlrContractNo}' có xe '{blockedCar.CtrCarId}' đã hủy hoặc đã giao (FlagCancel='{blockedCar.FlagCancel}', FlagDelivery='{blockedCar.FlagDelivery}'), không thể sửa chi tiết.");

                var oldDetails = await db.DlrContractDetails
                    .Where(d => d.OrgId == t.OrgId && (d.ContractId == hdr.Id || d.DlrContractNo == hdr.DlrContractNo))
                    .ToListAsync();
                db.DlrContractDetails.RemoveRange(oldDetails);

                var oldCars = await db.DlrContractCars
                    .Where(cc => cc.OrgId == t.OrgId && cc.DlrContractNo == hdr.DlrContractNo)
                    .ToListAsync();
                db.DlrContractCars.RemoveRange(oldCars);

                hdr.VersionDTimeOld = hdr.VersionDTimeCurr;
                hdr.VersionDTimeCurr = now;
                hdr.VersionCount += 1;
                hdr.VersionUpdateBy = actor;
                hdr.LogLUDateTime = now;
                hdr.LogLUBy = actor;

                var updType = string.IsNullOrWhiteSpace(dto.ContractUpdateType) ? "UPDATE" : dto.ContractUpdateType.Trim().ToUpperInvariant();
                int carSeq = 0;
                foreach (var r in rows)
                {
                    var vat = r.VAT;
                    var amountVat = Math.Round(r.Price * r.Qty * vat / 100m, 2);
                    var totalAfter = Math.Round(r.Price * r.Qty + amountVat, 2);
                    var model = r.ModelCode!.Trim().ToUpperInvariant();
                    var spec = r.SpecCode?.Trim().ToUpperInvariant();
                    var color = r.ColorCode?.Trim().ToUpperInvariant();

                    db.DlrContractDetails.Add(new DlrContractDetail
                    {
                        OrgId = t.OrgId,
                        ContractId = hdr.Id,
                        DlrContractNo = hdr.DlrContractNo,
                        ContractUpdateType = updType,
                        ModelCode = model,
                        SpecCode = spec,
                        ColorCode = color,
                        Qty = r.Qty,
                        DlvExpectedDate = r.DlvExpectedDate,
                        Price = r.Price,
                        UnitPrice = r.Price,
                        VAT = vat,
                        AmountVAT = amountVat,
                        TotalAmountAfterVAT = totalAfter,
                        TotalMoney = totalAfter,
                        LogLUDateTime = now,
                        LogLUBy = actor,
                        CreatedDate = now,
                        CreatedBy = actor
                    });

                    db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                    {
                        OrgId = t.OrgId,
                        VersionDTimeCurr = now,
                        DlrContractNo = hdr.DlrContractNo,
                        ModelCode = model,
                        SpecCode = spec,
                        ColorCode = color,
                        Qty = r.Qty,
                        ContractUpdateType = updType,
                        UpdateBy = actor,
                        DlvExpectedDate = r.DlvExpectedDate,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });

                    for (int qIdx = 0; qIdx < r.Qty; qIdx++)
                    {
                        carSeq++;
                        db.DlrContractCars.Add(new DlrContractCar
                        {
                            OrgId = t.OrgId,
                            DlrContractNo = hdr.DlrContractNo,
                            CtrCarId = $"{hdr.DlrContractNo}.{carSeq:D2}",
                            ModelCode = model,
                            SpecCode = spec,
                            ColorCode = color,
                            DlvExpectedDate = r.DlvExpectedDate,
                            UnitPrice = r.Price,
                            FlagCancel = "0",
                            FlagDelivery = "0",
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                    }
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { hdr.DlrContractNo, hdr.VersionCount, hdr.VersionDTimeCurr, lineCount = rows.Count });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmMngCar — Quản lý xe XNK (Car_VIN)
        // =====================================================================
        app.MapGet("/api/sales/cars-xnk/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? vin, string? carId, string? packingListNo, string? declarationNo,
            string? modelCode, string? specCode, string? colorCode, string? storageCodeInit,
            DateTime? cqStartFrom, DateTime? cqStartTo, DateTime? cqEndFrom, DateTime? cqEndTo) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryCarsXnkAsync(db, t.OrgId, vin, carId, packingListNo, declarationNo, modelCode, specCode, colorCode, storageCodeInit, cqStartFrom, cqStartTo, cqEndFrom, cqEndTo);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/cars-xnk/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? vin, string? carId, string? packingListNo, string? declarationNo,
            string? modelCode, string? specCode, string? colorCode, string? storageCodeInit,
            DateTime? cqStartFrom, DateTime? cqStartTo, DateTime? cqEndFrom, DateTime? cqEndTo) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryCarsXnkAsync(db, t.OrgId, vin, carId, packingListNo, declarationNo, modelCode, specCode, colorCode, storageCodeInit, cqStartFrom, cqStartTo, cqEndFrom, cqEndTo);
            return CsvResult(
                $"FrmMngCar_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "VIN", "CarId", "Model", "Spec", "ActualSpec", "Màu", "PackingListNo", "Số TKHQ", "Số máy", "Số chìa", "Kho đầu", "Ngày nhập kho", "CQ Start", "CQ Expected", "CQ End", "Ngày thông quan", "Active" },
                items.Select(x => new object?[] { x.VIN, x.CarId, x.ModelCode, x.SpecCode, x.ActualSpec, x.ColorCode, x.PackingListNo, x.DeclarationNo, x.EngineNo, x.KeyNo, x.StorageCodeInit, x.StoreDate, x.CQStartDate, x.CQExpectedDate, x.CQEndDate, x.CustomsClearanceDate, x.FlagActive }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/cars-xnk/{vin}", async (
            string vin, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = vin.Trim().ToUpperInvariant();
            var car = await db.CarVinMasters.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
            if (car is null)
                return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);

            return Results.Ok(car);
        }).RequireAuthorization();

        app.MapPut("/api/sales/cars-xnk/update-multi", async (
            W7CarXnkUpdateMultiDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = dto.Items ?? new();
            if (items.Count == 0)
                return Err("ErrHTC.CarVINUpdateMulti_CarVINTableBlank", "Danh sách xe cập nhật XNK không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var updatedVins = new List<string>();
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.VIN))
                        return Err("ErrHTC.CarVINUpdate_InvalidVIN", "VIN không được để trống.");

                    var key = item.VIN.Trim().ToUpperInvariant();
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
                    if (car is null)
                        return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);

                    if (!string.Equals(car.DocumentsStatus, "P", StringComparison.Ordinal))
                        return Err("ErrHTC.CarVINUpdateMulti_InvalidDocumentsStatus", $"VIN '{key}' có DocumentsStatus = '{car.DocumentsStatus}', chỉ được cập nhật khi đang 'P'.");

                    if (!string.IsNullOrWhiteSpace(item.PackingListNo))
                    {
                        var plKey = item.PackingListNo.Trim().ToUpperInvariant();
                        var plExists = await db.PackingLists.AnyAsync(p => p.OrgId == t.OrgId && p.PLNo.ToUpper() == plKey);
                        if (!plExists)
                            return Err("ErrHTC.CarVINUpdate_InvalidPackingListNo", $"PackingListNo '{plKey}' không tồn tại.");
                        car.PackingListNo = plKey;
                    }

                    if (!string.IsNullOrWhiteSpace(car.StorageCodeInit) && !string.IsNullOrWhiteSpace(item.StorageCodeInit) &&
                        !string.Equals(car.StorageCodeInit.Trim(), item.StorageCodeInit.Trim(), StringComparison.OrdinalIgnoreCase))
                        return Err("ErrHTC.CarVINUpdate_VINBeInStorage", $"VIN '{key}' đã có kho khởi tạo '{car.StorageCodeInit}', không thể thay đổi.");

                    if (car.StoreDate.HasValue && item.StoreDate.HasValue && car.StoreDate.Value.Date != item.StoreDate.Value.Date)
                        return Err("ErrHTC.CarVINUpdate_VINBeInStorage", $"VIN '{key}' đã có ngày nhập kho '{car.StoreDate:yyyy-MM-dd}', không thể thay đổi.");

                    if (!string.IsNullOrWhiteSpace(item.StorageCodeInit))
                    {
                        var stKey = item.StorageCodeInit.Trim().ToUpperInvariant();
                        var storage = await db.Storages.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.StorageCode.ToUpper() == stKey && s.FlagActive == "1");
                        if (storage is null)
                            return Err("ErrHTC.CarVINUpdate_InvalidStorageCodeInit", $"Kho '{stKey}' không tồn tại hoặc đã ngưng sử dụng.");
                        if (string.Equals(storage.StorageType, "DT", StringComparison.OrdinalIgnoreCase))
                            return Err("ErrHTC.CarVINUpdateMulti_StorageTypeInvalid", $"Kho '{stKey}' có StorageType = 'DT' (đơn vị đóng thùng), không được làm kho khởi tạo.");

                        if (string.IsNullOrWhiteSpace(car.StorageCodeInit))
                        {
                            car.StorageCodeInit = stKey;
                            car.StorageCodeCurrent = stKey;
                        }
                    }

                    var effCoDate = item.CODate ?? car.CODate;
                    if (effCoDate.HasValue && string.IsNullOrWhiteSpace(car.StorageCodeInit))
                        return Err("ErrHTC.CarVINUpdate_InvalidStorageCodeInit", $"VIN '{key}' chưa có kho đầu (StorageCodeInit), không thể nhập ngày CO.");

                    var spec = string.IsNullOrWhiteSpace(car.SpecCode)
                        ? null
                        : await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == car.SpecCode);
                    var isCanHoaDon = spec is not null && (
                        string.Equals(spec.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(spec.FlagInvoiceFactory, "1", StringComparison.Ordinal));

                    var effStoreDate = item.StoreDate ?? car.StoreDate;
                    var effCqStart = item.CQStartDate ?? car.CQStartDate;
                    var effCqExp = item.CQExpectedDate ?? car.CQExpectedDate;
                    var effCqEnd = item.CQEndDate ?? car.CQEndDate;
                    var effClearance = item.CustomsClearanceDate ?? car.CustomsClearanceDate;
                    if (effCqStart.HasValue && effCqEnd.HasValue && effCqEnd.Value.Date < effCqStart.Value.Date)
                        return Err("ErrHTC.CarVINUpdate_InvalidSomeDates", $"VIN '{key}': Ngày kết thúc CQ không được nhỏ hơn ngày bắt đầu CQ.");
                    if (effCqStart.HasValue && effCqExp.HasValue && effCqExp.Value.Date < effCqStart.Value.Date)
                        return Err("ErrHTC.CarVINUpdate_InvalidSomeDates", $"VIN '{key}': Ngày dự kiến CQ không được nhỏ hơn ngày bắt đầu CQ.");
                    if (!isCanHoaDon)
                    {
                        var cbuDates = new DateTime?[] { effStoreDate, effCqStart, effCqEnd, effClearance, effCoDate };
                        DateTime? prevDate = null;
                        foreach (var dtVal in cbuDates)
                        {
                            if (!dtVal.HasValue) continue;
                            if (prevDate.HasValue && dtVal.Value.Date < prevDate.Value.Date)
                                return Err("ErrHTC.CarVINUpdate_InvalidSomeDates", $"VIN '{key}': Thứ tự ngày CBU phải đảm bảo StoreDate <= CQStartDate <= CQEndDate <= CustomsClearanceDate <= CODate.");
                            prevDate = dtVal;
                        }
                    }

                    if (item.DeclarationNo is not null) car.DeclarationNo = item.DeclarationNo.Trim().ToUpperInvariant();
                    if (item.EngineNo is not null) car.EngineNo = item.EngineNo.Trim().ToUpperInvariant();
                    if (item.KeyNo is not null) car.KeyNo = item.KeyNo.Trim().ToUpperInvariant();
                    if (item.ProductionMonth is not null) car.ProductionMonth = item.ProductionMonth.Trim();
                    if (item.ActualSpec is not null) car.ActualSpec = item.ActualSpec.Trim().ToUpperInvariant();
                    if (!car.StoreDate.HasValue && item.StoreDate.HasValue) car.StoreDate = item.StoreDate;
                    if (item.CQStartDate.HasValue) car.CQStartDate = item.CQStartDate;
                    if (item.CQExpectedDate.HasValue) car.CQExpectedDate = item.CQExpectedDate;
                    if (item.CQEndDate.HasValue) car.CQEndDate = item.CQEndDate;
                    if (item.CustomsClearanceDate.HasValue) car.CustomsClearanceDate = item.CustomsClearanceDate;
                    if (item.CODate.HasValue)
                    {
                        car.CODate = item.CODate;
                        car.DocumentsStatus = "A";
                        if (!isCanHoaDon && !string.IsNullOrWhiteSpace(car.CONo))
                        {
                            car.StatusMortageEnd = "A";
                            car.LogDateTimeStatusMortageEnd = now;
                            car.DRFullDocDate = now;
                        }
                    }
                    if (item.TaxPaymentDate.HasValue) car.TaxPaymentDate = item.TaxPaymentDate;
                    if (item.Remark is not null) car.RepairRemark = item.Remark.Trim();

                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updatedVins.Add(car.VIN);
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = updatedVins.Count, vins = updatedVins });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmMngCarVinProfile — Quản lý hồ sơ VIN (Thế chấp / CQ / CO / Hóa đơn)
        // =====================================================================
        app.MapGet("/api/sales/vin-profile/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? vin, string? carId, string? dealerCode, string? modelCode,
            string? cqNo, string? coNo, string? billNo, string? mortageBankCode,
            string? documentsStatus, string? invoiceNoFactory, string? invoiceNoTransferred) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryVinProfilesAsync(db, t.OrgId, vin, carId, dealerCode, modelCode, cqNo, coNo, billNo, mortageBankCode, documentsStatus, invoiceNoFactory, invoiceNoTransferred);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/vin-profile/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? vin, string? carId, string? dealerCode, string? modelCode,
            string? cqNo, string? coNo, string? billNo, string? mortageBankCode,
            string? documentsStatus, string? invoiceNoFactory, string? invoiceNoTransferred) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = await QueryVinProfilesAsync(db, t.OrgId, vin, carId, dealerCode, modelCode, cqNo, coNo, billNo, mortageBankCode, documentsStatus, invoiceNoFactory, invoiceNoTransferred);
            return CsvResult(
                $"FrmMngCarVinProfile_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "VIN", "CarId", "Model", "Màu", "ĐL", "NH thế chấp", "Từ ngày TC", "Đến ngày TC", "Giải chấp", "Số CQ", "Số CO", "Số Bill", "NH bàn giao", "TT Hồ sơ", "HĐ Nhà máy", "HĐ Chuyển giao" },
                items.Select(x => new object?[] { x.VIN, x.CarId, x.ModelCode, x.ColorCode, x.DealerCode, x.MortageBankCode, x.MortageStartDate, x.MortageEndDate, x.RedeemDate, x.CQNo, x.CONo, x.BillNo, x.HandOverBankCode, x.DocumentsStatus, x.InvoiceNoFactory, x.InvoiceNoTransferred }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/vin-profile/{vin}", async (
            string vin, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = vin.Trim().ToUpperInvariant();
            var car = await db.CarVinMasters.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
            if (car is null)
                return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);

            var guarantees = await db.BankGuaranteeDtls.AsNoTracking()
                .Where(g => g.OrgId == t.OrgId && g.VIN.ToUpper() == key)
                .Select(g => new { g.GuaranteeId, g.GrtValue, g.GrtPercent, g.GuaranteeDetailStatus, g.DateStart, g.DateExpired })
                .ToListAsync();

            var docReqs = await db.DocReqCars.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.Vin.ToUpper() == key || (d.CarId != null && d.CarId.ToUpper() == key)))
                .Select(d => new { d.DocReqId, d.DRListCode, d.DRDtlStatus, d.ApprovedDate1, d.ApprovedDate2, d.BankApprStatus })
                .ToListAsync();

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();
            string? invoiceTransferredSearch = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $@"SELECT ""InvoiceTransferredSearch"" FROM {Q(pg, "CarVinMasters")} WHERE ""Id"" = @id";
                AddParam(cmd, "@id", car.Id);
                var scalar = await cmd.ExecuteScalarAsync();
                if (scalar is not null && scalar != DBNull.Value) invoiceTransferredSearch = scalar.ToString();
            }

            return Results.Ok(new { car, invoiceTransferredSearch, guarantees, docReqs });
        }).RequireAuthorization();

        app.MapPost("/api/sales/vin-profile/update-profile", async (
            W7VinProfileUpdateDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = dto.Items ?? new();
            if (items.Count == 0)
                return Err("ErrHTC.Car_VIN_UpdMulti_Profile_CarVINTableBlank", "Danh sách cập nhật hồ sơ VIN không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;
            var validDocStatus = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "", "0", "1", "2", "3", "P", "A", "F" };

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var updated = new List<string>();
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.VIN))
                        return Err("ErrHTC.Car_VIN_UpdMulti_Profile", "VIN không được để trống.");

                    var key = item.VIN.Trim().ToUpperInvariant();
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
                    if (car is null)
                        return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);

                    if (!string.IsNullOrWhiteSpace(item.MortageBankCode))
                    {
                        var bk = item.MortageBankCode.Trim().ToUpperInvariant();
                        if (!string.Equals(bk, car.MortageBankCode ?? "", StringComparison.OrdinalIgnoreCase))
                        {
                            var hasActiveRedeem = await db.RedeemRequestLines.AnyAsync(r =>
                                r.OrgId == t.OrgId &&
                                ((r.VIN != null && r.VIN.ToUpper() == key) || (r.CarId != null && r.CarId.ToUpper() == key)) &&
                                r.DMReqDtlStatus != "R" && r.DMReqDtlStatus != "C");
                            if (hasActiveRedeem)
                                return Err("ErrHTC.CarVINUpdate_ExistRDNo", $"VIN '{key}' đã có đề nghị giải chấp (DMReqDtlStatus khác R/C), không thể đổi ngân hàng thế chấp.");
                        }
                        var bankOk = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode.ToUpper() == bk && b.FlagActive == "1");
                        if (!bankOk)
                            return Err("ErrHTC.File_CarVINUpdate_InvalidMortageBankCode", $"Ngân hàng thế chấp '{bk}' không hợp lệ.");
                        car.MortageBankCode = bk;
                    }

                    if (!string.IsNullOrWhiteSpace(item.CQNo))
                    {
                        var cq = item.CQNo.Trim().ToUpperInvariant();
                        var dupCq = await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() != key && c.CQNo == cq);
                        if (dupCq)
                            return Err("ErrHTC.File_CarVINUpdate_CQNoExist", $"Số CQ '{cq}' đã được gán cho xe khác.");
                        car.CQNo = cq;
                    }

                    var effStart = item.MortageStartDate ?? car.MortageStartDate;
                    var effEnd = item.MortageEndDate ?? car.MortageEndDate;
                    var effRedeem = item.RedeemDate ?? car.RedeemDate;

                    if (effStart.HasValue && effEnd.HasValue && effEnd.Value.Date < effStart.Value.Date)
                        return Err("ErrHTC.File_CarVINUpdate_InvalidMortageEndStart", $"VIN '{key}': Ngày hết thế chấp không được nhỏ hơn ngày bắt đầu thế chấp.");
                    if (effRedeem.HasValue && !effStart.HasValue)
                        return Err("ErrHTC.CarVINUpdate_InvalidRedeemDateBecauseMortageStartDateIsNull", $"VIN '{key}': Chưa có ngày bắt đầu thế chấp nên không thể nhập ngày giải chấp.");
                    if (effRedeem.HasValue && effStart.HasValue && effRedeem.Value.Date < effStart.Value.Date)
                        return Err("ErrHTC.CarVINUpdate_InvalidRedeemDate", $"VIN '{key}': Ngày giải chấp không được nhỏ hơn ngày bắt đầu thế chấp.");

                    if (item.DocumentsStatus is not null)
                    {
                        var ds = item.DocumentsStatus.Trim().ToUpperInvariant();
                        if (!validDocStatus.Contains(ds))
                            return Err("ErrHTC.CarVINUpdate_InvalidDocumentsStatus", $"Trạng thái hồ sơ '{ds}' không hợp lệ.");
                        car.DocumentsStatus = ds;
                    }

                    if (item.MortageStartDate.HasValue) car.MortageStartDate = item.MortageStartDate;
                    if (item.MortageEndDate.HasValue) car.MortageEndDate = item.MortageEndDate;
                    if (item.RedeemDate.HasValue) car.RedeemDate = item.RedeemDate;
                    if (item.CONo is not null) car.CONo = item.CONo.Trim().ToUpperInvariant();
                    if (item.CODate.HasValue) car.CODate = item.CODate;
                    if (item.Remark is not null) car.RepairRemark = item.Remark.Trim();

                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated.Add(car.VIN);
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = updated.Count, vins = updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/vin-profile/update-bill-mgr-end", async (
            W7VinBillMgrUpdateDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = dto.Items ?? new();
            if (items.Count == 0)
                return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate", "Danh sách cập nhật BillNo / ngày hết TC không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var updated = new List<string>();
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.VIN))
                        return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate", "VIN không được để trống.");

                    var key = item.VIN.Trim().ToUpperInvariant();
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
                    if (car is null)
                        return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);

                    if (!string.IsNullOrWhiteSpace(item.PackingListNo) &&
                        !string.IsNullOrWhiteSpace(car.PackingListNo) &&
                        !string.Equals(item.PackingListNo.Trim(), car.PackingListNo.Trim(), StringComparison.OrdinalIgnoreCase))
                        return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate_InvalidPackingListNo", $"VIN '{key}' không thuộc PackingListNo '{item.PackingListNo}'.");

                    var hasPendingDocReq = await db.DocReqCars.AnyAsync(d =>
                        d.OrgId == t.OrgId &&
                        (d.Vin.ToUpper() == key || (d.CarId != null && d.CarId.ToUpper() == key)) &&
                        (d.DRDtlStatus == "P" || d.DRDtlStatus == "A1"));
                    if (hasPendingDocReq)
                        return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate_InvalidDRDtlStatus", $"VIN '{key}' còn đề nghị giao hồ sơ ở trạng thái 'P'/'A1', chưa thể cập nhật BillNo / ngày hết thế chấp.");

                    if (!string.IsNullOrWhiteSpace(item.HandOverBankCode))
                    {
                        var bk = item.HandOverBankCode.Trim().ToUpperInvariant();
                        var bankOk = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode.ToUpper() == bk && b.FlagActive == "1");
                        if (!bankOk)
                            return Err("ErrHTC.CommonAppData_BankCodeNotFound", $"Ngân hàng bàn giao '{bk}' không tồn tại.");
                        car.HandOverBankCode = bk;
                    }

                    if (item.MortageEndDate.HasValue || string.Equals(item.StatusMortageEnd, "1", StringComparison.Ordinal))
                    {
                        if (!car.MortageStartDate.HasValue)
                            return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate_InvalidMortageEndNull", $"VIN '{key}': Chưa có ngày bắt đầu thế chấp.");
                        var effEnd = item.MortageEndDate ?? car.MortageEndDate;
                        if (effEnd.HasValue && effEnd.Value.Date < car.MortageStartDate.Value.Date)
                            return Err("ErrHTC.Car_VIN_Upd_BillNoAndMgrEndDate_InvalidMortageEndDate01", $"VIN '{key}': Ngày hết thế chấp không được nhỏ hơn ngày bắt đầu thế chấp.");
                    }

                    if (item.BillNo is not null) car.BillNo = item.BillNo.Trim().ToUpperInvariant();
                    if (item.MortageEndDate.HasValue) car.MortageEndDate = item.MortageEndDate;
                    if (!string.IsNullOrWhiteSpace(item.StatusMortageEnd))
                    {
                        car.StatusMortageEnd = item.StatusMortageEnd.Trim();
                        car.LogDateTimeStatusMortageEnd = now;
                    }
                    if (item.DRFullDocDate.HasValue) car.DRFullDocDate = item.DRFullDocDate;
                    if (item.DocDeliveryReqDate.HasValue) car.DocDeliveryReqDate = item.DocDeliveryReqDate;

                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated.Add(car.VIN);
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = updated.Count, vins = updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/vin-profile/update-invoice-factory", async (
            W7VinInvoiceFactoryDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = dto.Items ?? new();
            if (items.Count == 0)
                return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTableBlank", "Danh sách hóa đơn nhà máy không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var updated = new List<string>();
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.VIN))
                        return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidVIN", "VIN không được để trống.");

                    var key = item.VIN.Trim().ToUpperInvariant();
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
                    if (car is null)
                        return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidVIN", $"Không tìm thấy VIN '{key}'.", 404);

                    var spec = string.IsNullOrWhiteSpace(car.SpecCode)
                        ? null
                        : await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == car.SpecCode);
                    var isCanHoaDon = spec is null || (
                        string.Equals(spec.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(spec.FlagInvoiceFactory, "1", StringComparison.Ordinal));

                    if (!isCanHoaDon)
                    {
                        if (!string.IsNullOrWhiteSpace(item.InvoiceNoFactory))
                            return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidvinFlagInvoiceFactory", $"VIN '{key}' thuộc spec CBU không xuất hóa đơn nhà máy.");
                        if (!string.IsNullOrWhiteSpace(car.DocumentsStatus) && !string.IsNullOrWhiteSpace(car.CONo))
                        {
                            car.StatusMortageEnd = "A";
                            car.LogDateTimeStatusMortageEnd = now;
                            car.DRFullDocDate = now;
                        }
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(item.InvoiceNoFactory))
                            return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceNoFactory", $"VIN '{key}': Số hóa đơn nhà máy không được để trống.");
                        if (!item.InvoiceFactoryDate.HasValue)
                            return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceFactoryDate", $"VIN '{key}': Ngày hóa đơn nhà máy không được để trống.");
                        if (string.IsNullOrWhiteSpace(car.CONo))
                            return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_CONoIsNotNull", $"VIN '{key}' chưa có số CO trong hồ sơ, không thể cập nhật hóa đơn nhà máy.");

                        car.InvoiceNoFactory = item.InvoiceNoFactory.Trim().ToUpperInvariant();
                        car.InvoiceFactoryDate = item.InvoiceFactoryDate;
                        car.InvoiceFactorySearch = CleanSearchCode(item.InvoiceFactorySearch ?? item.InvoiceNoFactory);
                        if (item.InvoiceSpecName is not null) car.InvoiceSpecName = item.InvoiceSpecName.Trim();

                        if (!string.IsNullOrWhiteSpace(car.DocumentsStatus) && !string.IsNullOrWhiteSpace(car.CONo) && car.CODate.HasValue)
                        {
                            car.StatusMortageEnd = "A";
                            car.LogDateTimeStatusMortageEnd = now;
                            car.DRFullDocDate = now;
                        }
                    }

                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated.Add(car.VIN);
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = updated.Count, vins = updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/vin-profile/update-invoice-transferred", async (
            W7VinInvoiceTransferredDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var items = dto.Items ?? new();
            if (items.Count == 0)
                return Err("ErrHTC.Car_VIN_UpdMulti_Profile_CarVINTableBlank", "Danh sách hóa đơn chuyển giao không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var updated = new List<string>();
                var searchUpdates = new List<(CarVinMaster Car, string SearchVal)>();
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item.VIN))
                        return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", "VIN không được để trống.");

                    var key = item.VIN.Trim().ToUpperInvariant();
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == key);
                    if (car is null)
                        return Err("ErrHTC.File_CarVINUpdate_CarVinNotFound", $"Không tìm thấy VIN '{key}'.", 404);
                    if (!string.Equals(car.FlagisHTC, "1", StringComparison.Ordinal))
                        return Err("ErrHTC.CommonAppData_CarVINNotFound", $"VIN '{key}' chưa ở trạng thái FlagisHTC = '1', không thể gán hóa đơn chuyển giao.");

                    var hasHtcInv = await db.VatHtcInvoiceDetails.AnyAsync(v =>
                        v.OrgId == t.OrgId && v.VIN.ToUpper() == key &&
                        v.HTCStatusDetail != "C" && v.HTCStatusDetail != "R");
                    if (hasHtcInv)
                        return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceTransferred_ExistHTCInvoice", $"VIN '{key}' đã xuất hóa đơn HTC.");

                    var exemptModel = !string.IsNullOrWhiteSpace(car.ModelCode) &&
                        await db.VatModelInvoices.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode && m.FlagTCGInvoice == "1");
                    if (!exemptModel)
                    {
                        var hasTcgInv = await db.VatTcgInvoiceDetails.AnyAsync(v =>
                            v.OrgId == t.OrgId && v.VIN.ToUpper() == key &&
                            v.TCGStatusDetail != "R" && v.TCGStatusDetail != "C" && v.TCGStatusDetail != "P");
                        if (!hasTcgInv)
                            return Err("ErrHTC.Car_VIN_UpdMulti_InvoiceTransferred_TCGInvoiceNotExist", $"VIN '{key}' chưa có hóa đơn TCG hợp lệ.");
                    }

                    car.InvoiceNoTransferred = item.InvoiceNoTransferred?.Trim().ToUpperInvariant();
                    car.InvoiceTransferredDate = item.InvoiceTransferredDate;
                    if (!string.IsNullOrWhiteSpace(car.InvoiceNoTransferred)) car.FlagisHTC = "2";
                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated.Add(car.VIN);
                    searchUpdates.Add((car, CleanSearchCode(item.InvoiceTransferredSearch ?? item.InvoiceNoTransferred)));
                }

                await db.SaveChangesAsync();

                var conn = db.Database.GetDbConnection();
                if (conn.State != ConnectionState.Open) await conn.OpenAsync();
                var pg = db.Database.IsNpgsql();
                var dbTx = db.Database.CurrentTransaction?.GetDbTransaction();
                foreach (var (car, searchVal) in searchUpdates)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = dbTx;
                    cmd.CommandText = $@"UPDATE {Q(pg, "CarVinMasters")} SET ""InvoiceTransferredSearch"" = @val WHERE ""Id"" = @id";
                    AddParam(cmd, "@val", searchVal);
                    AddParam(cmd, "@id", car.Id);
                    await cmd.ExecuteNonQueryAsync();
                }

                return Results.Ok(new { updated = updated.Count, vins = updated });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 5. Upgrade2019\FrmDMS40_2019_MngTransportMinutes — Quản lý BB bàn giao xe DMS40
        // =====================================================================
        app.MapGet("/api/sales/dms40-transport-minutes/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? transportMinutesNo, string? dealerCode, string? transporterCode,
            string? status, string? dlStatus, string? htcStatus,
            string? vin, DateTime? fromDate, DateTime? toDate) =>
        {
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryTransportMinutesAsync(db, t.OrgId, effDealer, transportMinutesNo, transporterCode, status, dlStatus, htcStatus, vin, fromDate, toDate);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-transport-minutes/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? transportMinutesNo, string? dealerCode, string? transporterCode,
            string? status, string? dlStatus, string? htcStatus,
            string? vin, DateTime? fromDate, DateTime? toDate) =>
        {
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryTransportMinutesAsync(db, t.OrgId, effDealer, transportMinutesNo, transporterCode, status, dlStatus, htcStatus, vin, fromDate, toDate);
            return CsvResult(
                $"FrmDMS40_2019_MngTransportMinutes_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "Số BB", "Mã ĐL", "Nhà VC", "Ngày BB", "TT Tổng", "TT ĐL", "TT HTC", "Số xe", "Tạo tự động", "Người tạo", "Ngày duyệt ĐL", "Ngày HTC C1", "Ngày HTC C2" },
                items.Select(x => new object?[] { x.TransportMinutesNo, x.DealerCode, x.TransporterCode, x.TransportMinutesDate, x.Status, x.DLTransportMinutesStatus, x.HTCTransportMinutesStatus, x.CarCount, x.FlagCreateAuto, x.CreatedBy, x.DLApprDateTime, x.HTCAppr1DateTime, x.HTCAppr2DateTime }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-transport-minutes/{no}", async (
            string no, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var tm = await db.TransportMinutes.AsNoTracking()
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
            if (tm is null)
                return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản vận chuyển '{key}'.", 404);

            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, tm.DealerCode);
            if (denied is not null) return denied;

            var cars = await db.TransportMinutesCars.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.MinutesId == tm.Id)
                .OrderBy(c => c.Id)
                .Select(c => new
                {
                    c.Id, c.Vin, c.CarId, c.DoNo, c.ColorCode, c.EngineNo,
                    c.DtlStatus, c.TransportReqNo, c.CancelDateTime, c.CancelBy
                })
                .ToListAsync();

            return Results.Ok(new { header = tm, cars });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-transport-minutes/{no}/dl-approve", async (
            string no, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);

                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, tm.DealerCode);
                if (denied is not null) return denied;

                if (tm.Status != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' đang ở trạng thái '{tm.Status}'.");
                if (tm.DLTransportMinutesStatus != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", $"Trục đại lý của biên bản '{key}' đã ở '{tm.DLTransportMinutesStatus}'.");
                if (tm.HTCTransportMinutesStatus != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", $"Trục HTC của biên bản '{key}' phải ở 'P'.");

                tm.DLTransportMinutesStatus = "A";
                tm.DLApprDateTime = now;
                tm.DLApprBy = actor;
                tm.LogLUDateTime = now;
                tm.LogLUBy = actor;
                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.Status, tm.DLTransportMinutesStatus, tm.HTCTransportMinutesStatus });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-transport-minutes/{no}/htc-approve1", async (
            string no, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = no.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
                if (tm.Status != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' phải ở trạng thái tổng 'P'.");
                if (tm.DLTransportMinutesStatus != "A")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", $"Đại lý chưa duyệt biên bản '{key}' (DL status = '{tm.DLTransportMinutesStatus}').");
                if (tm.HTCTransportMinutesStatus != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", $"Trục HTC của biên bản '{key}' phải ở 'P'.");

                tm.HTCTransportMinutesStatus = "A1";
                tm.HTCAppr1DateTime = now;
                tm.HTCAppr1By = actor;
                tm.LogLUDateTime = now;
                tm.LogLUBy = actor;
                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.Status, tm.DLTransportMinutesStatus, tm.HTCTransportMinutesStatus });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-transport-minutes/{no}/htc-approve2", async (
            string no, W7TmApproveDto? dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = no.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
                if (tm.Status != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' phải ở trạng thái tổng 'P'.");
                if (tm.DLTransportMinutesStatus != "A")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", $"Đại lý chưa duyệt biên bản '{key}'.");
                if (tm.HTCTransportMinutesStatus != "A1")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", $"Biên bản '{key}' phải ở HTC 'A1' trước khi duyệt cấp 2.");

                tm.HTCTransportMinutesStatus = "A2";
                tm.Status = "A";
                tm.ApprovedDate = now;
                tm.DecidedAt = now;
                tm.HTCAppr2DateTime = now;
                tm.HTCAppr2By = actor;
                if (!string.IsNullOrWhiteSpace(dto?.FilePath)) tm.FilePath = dto.FilePath.Trim();
                tm.LogLUDateTime = now;
                tm.LogLUBy = actor;

                var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == tm.Id && c.DtlStatus == "P").ToListAsync();
                foreach (var c in cars)
                {
                    c.DtlStatus = "A";
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.Status, tm.DLTransportMinutesStatus, tm.HTCTransportMinutesStatus, tm.ApprovedDate });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-transport-minutes/{no}/htc-approve-special", async (
            string no, W7TmApproveDto? dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = no.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
                if (tm.Status != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' đang ở '{tm.Status}', không thể duyệt đặc biệt.");

                tm.DLTransportMinutesStatus = "A";
                tm.DLApprDateTime ??= now;
                tm.DLApprBy ??= actor;
                tm.HTCTransportMinutesStatus = "A2";
                tm.Status = "A";
                tm.ApprovedDate = now;
                tm.DecidedAt = now;
                tm.HTCAppr1DateTime ??= now;
                tm.HTCAppr1By ??= actor;
                tm.HTCAppr2DateTime = now;
                tm.HTCAppr2By = actor;
                if (!string.IsNullOrWhiteSpace(dto?.FilePath)) tm.FilePath = dto.FilePath.Trim();
                tm.LogLUDateTime = now;
                tm.LogLUBy = actor;

                var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == tm.Id && c.DtlStatus == "P").ToListAsync();
                foreach (var c in cars)
                {
                    c.DtlStatus = "A";
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.Status, tm.DLTransportMinutesStatus, tm.HTCTransportMinutesStatus, specialApproved = true });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-transport-minutes/{no}/htc-cancel", async (
            string no, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied is not null) return denied;

            var key = no.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
                if (tm.DLTransportMinutesStatus != "A" ||
                    (tm.HTCTransportMinutesStatus != "P" && tm.HTCTransportMinutesStatus != "A1") ||
                    tm.Status != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' không đủ điều kiện HTC hủy (DL='{tm.DLTransportMinutesStatus}', HTC='{tm.HTCTransportMinutesStatus}', Status='{tm.Status}').");

                tm.Status = "C";
                tm.HTCTransportMinutesStatus = "C";
                tm.HTCCancelDateTime = now;
                tm.HTCCancelBy = actor;
                tm.DecidedAt = now;
                tm.LogLUDateTime = now;
                tm.LogLUBy = actor;

                var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == tm.Id && c.DtlStatus != "R").ToListAsync();
                foreach (var c in cars)
                {
                    c.DtlStatus = "R";
                    c.CancelDateTime = now;
                    c.CancelBy = actor;
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.Status, tm.HTCTransportMinutesStatus, cancelled = true });
            });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/dms40-transport-minutes/{no}", async (
            string no, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var tm = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == key);
                if (tm is null)
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);

                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, tm.DealerCode);
                if (denied is not null) return denied;

                if (tm.DLTransportMinutesStatus != "P" || tm.Status != "P" || tm.HTCTransportMinutesStatus != "P")
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", $"Biên bản '{key}' không còn ở trạng thái 'P' (DL='{tm.DLTransportMinutesStatus}', HTC='{tm.HTCTransportMinutesStatus}'), không thể xóa.");

                var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == tm.Id).ToListAsync();
                db.TransportMinutesCars.RemoveRange(cars);
                db.TransportMinutes.Remove(tm);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = true, transportMinutesNo = key });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 6. Upgrade2019\FrmDMS40_2019_NewTransportMinutes — Tạo mới BB bàn giao xe DMS40
        // =====================================================================
        app.MapGet("/api/sales/dms40-new-transport-minutes/eligible-cars", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, string? doNo, string? modelCode) =>
        {
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var activeUsedVins = await (
                from c in db.TransportMinutesCars.AsNoTracking()
                join m in db.TransportMinutes.AsNoTracking() on c.MinutesId equals m.Id
                where c.OrgId == t.OrgId && m.OrgId == t.OrgId && m.Status != "C" && c.DtlStatus != "R"
                select c.Vin.ToUpper()
            ).ToListAsync();
            var usedSet = new HashSet<string>(activeUsedVins, StringComparer.OrdinalIgnoreCase);

            var doHeaderMap = await db.DeliveryOrders.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.Id, d => new { d.DoNo, d.DealerCode });

            var doCarsQ = db.DeliveryOrderCars.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DeliveryEndDate != null);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var kw = LikeEsc(vin.ToUpperInvariant());
                doCarsQ = doCarsQ.Where(d => EF.Functions.Like(d.Vin.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                doCarsQ = doCarsQ.Where(d => d.ModelCode == mc);
            }

            var rawCars = await doCarsQ.OrderByDescending(d => d.Id).AsNoTracking().ToListAsync();
            var vinMap = await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId)
                .GroupBy(c => c.VIN.ToUpper())
                .ToDictionaryAsync(g => g.Key, g => g.First());

            var items = new List<object>();
            foreach (var dc in rawCars)
            {
                var vKey = dc.Vin.Trim().ToUpperInvariant();
                if (usedSet.Contains(vKey)) continue;
                doHeaderMap.TryGetValue(dc.DoId, out var doHdr);
                var rowDoNo = doHdr?.DoNo ?? "";
                var rowDealer = dc.DealerCode ?? doHdr?.DealerCode ?? "";
                if (effDealer is not null && !string.Equals(rowDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(doNo) && !rowDoNo.Contains(doNo.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                vinMap.TryGetValue(vKey, out var vm);
                items.Add(new
                {
                    vin = dc.Vin,
                    carId = dc.CarId ?? vm?.CarId ?? dc.Vin,
                    doNo = rowDoNo,
                    dealerCode = rowDealer,
                    modelCode = dc.ModelCode ?? vm?.ModelCode,
                    colorCode = dc.ColorCode ?? vm?.ColorCode,
                    engineNo = vm?.EngineNo,
                    deliveryEndDate = dc.DeliveryEndDate,
                    transportMinutesExpectedDate = dc.TransportMinutesExpectedDate,
                    bankGrtNo = dc.BankGrtNo
                });
            }

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-new-transport-minutes/create", async (
            W7NewTransportMinutesDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var dealerCode = dto.DealerCode?.Trim().ToUpperInvariant() ?? "";
            if (string.IsNullOrWhiteSpace(dealerCode))
            {
                var scope = await SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);
                dealerCode = scope ?? "";
            }
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Err("ErrHTC.Car_TransportMinutes_Create", "Chưa xác định mã đại lý lập biên bản.");

            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var tmNo = (dto.AutoNo == true && string.IsNullOrWhiteSpace(dto.TransportMinutesNo))
                ? "TM" + DateTime.Now.ToString("yyMMddHHmmss")
                : (dto.TransportMinutesNo?.Trim().ToUpperInvariant() ?? "");
            if (string.IsNullOrWhiteSpace(tmNo))
                return Err("ErrHTC.Car_TransportMinutes_Create_InvalidTransportMinutesNo", "Số biên bản vận chuyển không được để trống.");

            var cars = dto.Cars ?? new();
            if (cars.Count == 0)
                return Err("ErrHTC.Car_TransportMinutes_Create_TableBlank", "Danh sách xe đưa vào biên bản không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                if (await db.TransportMinutes.AnyAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo.ToUpper() == tmNo))
                    return Err("ErrHTC.Car_TransportMinutes_CheckDB_TransportMinutesNoExist", $"Số biên bản '{tmNo}' đã tồn tại.");

                var activeUsed = await (
                    from c in db.TransportMinutesCars
                    join m in db.TransportMinutes on c.MinutesId equals m.Id
                    where c.OrgId == t.OrgId && m.OrgId == t.OrgId && m.Status != "C" && c.DtlStatus != "R"
                    select c.Vin.ToUpper()
                ).ToListAsync();
                var usedSet = new HashSet<string>(activeUsed, StringComparer.OrdinalIgnoreCase);

                var grtBanks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var createdCars = new List<TransportMinutesCar>();

                foreach (var item in cars)
                {
                    var vinKey = (item.Vin ?? item.CarId ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(vinKey))
                        return Err("ErrHTC.Car_TransportMinutes_Create", "VIN/CarId trên dòng xe không được để trống.");

                    if (usedSet.Contains(vinKey))
                        return Err("ErrHTC.Car_TransportMinutes_Create_CarIdInUse", $"Xe '{vinKey}' đã nằm trong biên bản vận chuyển khác.");

                    var vinMaster = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && (c.VIN.ToUpper() == vinKey || (c.CarId != null && c.CarId.ToUpper() == vinKey)));
                    if (vinMaster is not null && !string.IsNullOrWhiteSpace(vinMaster.DealerCode) &&
                        !string.Equals(vinMaster.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                        return Err("ErrHTC.Car_TransportMinutes_Create_CarIdBelongToAnotherDealer", $"Xe '{vinKey}' thuộc đại lý '{vinMaster.DealerCode}', không thuộc '{dealerCode}'.");

                    var doCar = await db.DeliveryOrderCars
                        .Where(d => d.OrgId == t.OrgId && (d.Vin.ToUpper() == vinKey || (d.CarId != null && d.CarId.ToUpper() == vinKey)))
                        .OrderByDescending(d => d.Id)
                        .FirstOrDefaultAsync();
                    if (doCar is null)
                        return Err("ErrHTC.Car_TransportMinutes_Create_NotExistCar_DeliveryOrderDetail", $"Xe '{vinKey}' không tồn tại trong lệnh giao xe (DO).");
                    if (!doCar.DeliveryEndDate.HasValue)
                        return Err("ErrHTC.Car_TransportMinutes_Create_NotExistCDODDeliveryEndDate", $"Xe '{vinKey}' chưa có ngày kết thúc giao xe (DeliveryEndDate).");

                    string? doNoVal = item.DoNo?.Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(doNoVal))
                    {
                        doNoVal = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && d.Id == doCar.DoId)
                            .Select(d => d.DoNo).FirstOrDefaultAsync();
                    }

                    var hasValidTranspReq = await db.TransportReqCars.AnyAsync(tr =>
                        tr.OrgId == t.OrgId &&
                        (tr.Vin.ToUpper() == vinKey || (tr.CarId != null && tr.CarId.ToUpper() == vinKey)) &&
                        (tr.TransportReqDtlStatus == "A" || tr.TransportReqDtlStatus == "F") &&
                        (string.IsNullOrWhiteSpace(doNoVal) || string.IsNullOrWhiteSpace(tr.DoNo) || tr.DoNo.ToUpper() == doNoVal.ToUpper()));
                    if (!hasValidTranspReq)
                        return Err("ErrHTC.Car_TransportMinutes_Create_InvalidTransportReqDtlStatus", $"Xe '{vinKey}' chưa có yêu cầu vận chuyển ở trạng thái duyệt/hoàn thành ('A'/'F').");

                    var grtDtls = await (
                        from gd in db.BankGuaranteeDtls
                        join gh in db.BankGuarantees on gd.GuaranteeId equals gh.Id
                        where gd.OrgId == t.OrgId && gh.OrgId == t.OrgId
                              && (gd.VIN.ToUpper() == vinKey || (vinMaster != null && gd.VIN.ToUpper() == vinMaster.VIN.ToUpper()))
                              && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                              && gh.BankCode != "TCGBANK"
                        select new { gd.GuaranteeDetailStatus, gh.BankCode }
                    ).ToListAsync();
                    if (grtDtls.Count == 0)
                        return Err("ErrHTC.Car_TransportMinutes_Create_InvalidGuaranteeDetail_A_F", $"Xe '{vinKey}' chưa có bảo lãnh hợp lệ ở trạng thái A/F (khác TCGBANK).");
                    foreach (var g in grtDtls)
                    {
                        if (!string.IsNullOrWhiteSpace(g.BankCode))
                            grtBanks.Add(g.BankCode.Trim().ToUpperInvariant());
                    }

                    usedSet.Add(vinKey);
                    createdCars.Add(new TransportMinutesCar
                    {
                        OrgId = t.OrgId,
                        Vin = vinMaster?.VIN ?? doCar.Vin,
                        CarId = vinMaster?.CarId ?? doCar.CarId ?? item.CarId ?? vinKey,
                        DoNo = doNoVal,
                        ColorCode = item.ColorCode ?? doCar.ColorCode ?? vinMaster?.ColorCode,
                        EngineNo = item.EngineNo ?? vinMaster?.EngineNo,
                        DtlStatus = "P",
                        TransportReqNo = item.TransportReqNo?.Trim(),
                        CreatedDate = now,
                        CreatedBy = actor,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                }

                if (grtBanks.Count > 1)
                    return Err("ErrHTC.Car_TransportMinutes_Create_ExistTwoBankCodeIn1TransporterNo", "Không được gộp xe của 2 ngân hàng bảo lãnh khác nhau trong cùng một biên bản.");

                var tm = new TransportMinutes
                {
                    OrgId = t.OrgId,
                    TransportMinutesNo = tmNo,
                    DealerCode = dealerCode,
                    TransporterCode = dto.TransporterCode?.Trim().ToUpperInvariant() ?? "",
                    Status = "P",
                    DLTransportMinutesStatus = "P",
                    HTCTransportMinutesStatus = "P",
                    TransportMinutesDate = dto.TransportMinutesDate ?? now,
                    TransportMinutesExpectedDate = dto.TransportMinutesExpectedDate,
                    FlagCreateAuto = "0",
                    DLCreatedDateTime = now,
                    DLCreatedBy = actor,
                    CreatedDate = now,
                    CreatedBy = actor,
                    CreatedAt = now,
                    LogLUDateTime = now,
                    LogLUBy = actor
                };
                db.TransportMinutes.Add(tm);
                await db.SaveChangesAsync();

                foreach (var c in createdCars)
                {
                    c.MinutesId = tm.Id;
                    db.TransportMinutesCars.Add(c);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { tm.TransportMinutesNo, tm.DealerCode, tm.Status, carCount = createdCars.Count });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 7. SalesDealer\FrmMngDeal — Quản lý giao dịch bán lẻ đại lý
        // =====================================================================
        app.MapGet("/api/sales/dealer-deals-manage/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dealNo, string? dealNoUser, string? dealerCode,
            string? customerName, string? salesType, string? ctmCareFlag,
            string? vin, string? plateNo, DateTime? fromDate, DateTime? toDate) =>
        {
            await EnsureWave7SchemaAsync(db);
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryDealerDealsAsync(db, t.OrgId, effDealer, dealNo, dealNoUser, customerName, salesType, ctmCareFlag, vin, plateNo, fromDate, toDate);
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dealer-deals-manage/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dealNo, string? dealNoUser, string? dealerCode,
            string? customerName, string? salesType, string? ctmCareFlag,
            string? vin, string? plateNo, DateTime? fromDate, DateTime? toDate) =>
        {
            await EnsureWave7SchemaAsync(db);
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryDealerDealsAsync(db, t.OrgId, effDealer, dealNo, dealNoUser, customerName, salesType, ctmCareFlag, vin, plateNo, fromDate, toDate);
            return CsvResult(
                $"FrmMngDeal_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "Số GD", "Số HĐ ĐL", "Mã ĐL", "Khách mua", "Kiểu bán", "Ngày GD", "CSKH", "Số xe", "Biển số", "Tổng tiền", "Người tạo" },
                items.Select(x => new object?[] { x.DealNo, x.DealNoUser, x.DealerCode, x.BuyerName, x.SalesType, x.DealDate, x.CtmCareFlag, x.CarCount, x.PlateNos, x.TotalPrice, x.CreatedBy }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/dealer-deals-manage/{dealNo}", async (
            string dealNo, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var key = dealNo.Trim().ToUpperInvariant();
            var deal = await db.DealerDeals.AsNoTracking()
                .FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == key);
            if (deal is null)
                return Err("ErrHTC.DealerSalesDealUpdate_InvalidDealNo", $"Không tìm thấy giao dịch bán '{key}'.", 404);

            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, deal.DealerCode);
            if (denied is not null) return denied;

            var details = await db.DealerDealDetails.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.DealId == deal.Id)
                .OrderBy(d => d.Id)
                .ToListAsync();

            var attaches = await db.DealerDealAttaches.AsNoTracking()
                .Where(a => a.OrgId == t.OrgId && a.DealNo == deal.DealNo)
                .OrderBy(a => a.Id)
                .ToListAsync();

            var buyer = await db.DealerCustomers.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.CustomerCode == deal.CustomerCodeBuyer)
                .Select(c => new { c.CustomerCode, c.FullName, c.PhoneNo, c.Address })
                .FirstOrDefaultAsync();

            var updHistory = await ReadDealUpdHistoryAsync(db, t.OrgId, deal.DealNo);

            return Results.Ok(new { deal, buyer, details, attaches, updHistory });
        }).RequireAuthorization();

        app.MapPut("/api/sales/dealer-deals-manage/{dealNo}", async (
            string dealNo, W7DealerDealUpdateDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var key = dealNo.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == key);
                if (deal is null)
                    return Err("ErrHTC.DealerSalesDealUpdate_InvalidDealNo", $"Không tìm thấy giao dịch bán '{key}'.", 404);

                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, deal.DealerCode);
                if (denied is not null) return denied;

                var oldBuyer = deal.CustomerCodeBuyer;
                var oldHolder = deal.CustomerCodeHolder;
                var oldDriver = deal.CustomerCodeDriver;
                var oldSalesType = deal.SalesType;
                var oldCtmCare = deal.CtmCareFlag;

                if (!string.IsNullOrWhiteSpace(dto.CustomerCodeBuyer))
                {
                    var bc = dto.CustomerCodeBuyer.Trim().ToUpperInvariant();
                    var cusExists = await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode.ToUpper() == bc && c.DealerCode == deal.DealerCode);
                    if (!cusExists)
                        return Err("ErrHTC.DealerSalesDealUpdate_CustomerNotFound", $"Không tìm thấy khách hàng '{bc}' thuộc đại lý '{deal.DealerCode}'.");
                    deal.CustomerCodeBuyer = bc;
                }
                if (dto.CustomerCodeHolder is not null) deal.CustomerCodeHolder = dto.CustomerCodeHolder.Trim().ToUpperInvariant();
                if (dto.CustomerCodeDriver is not null) deal.CustomerCodeDriver = dto.CustomerCodeDriver.Trim().ToUpperInvariant();
                if (dto.DealNoUser is not null) deal.DealNoUser = dto.DealNoUser.Trim();
                if (!string.IsNullOrWhiteSpace(dto.SalesType)) deal.SalesType = dto.SalesType.Trim().ToUpperInvariant();
                if (dto.SalesManCode is not null) deal.SalesManCode = dto.SalesManCode.Trim().ToUpperInvariant();
                if (dto.BankCode is not null) deal.BankCode = dto.BankCode.Trim().ToUpperInvariant();
                if (dto.BankName is not null) deal.BankName = dto.BankName.Trim();
                if (dto.PmtType is not null) deal.PmtType = dto.PmtType.Trim();
                if (dto.FlagPDI is not null) deal.FlagPDI = dto.FlagPDI.Trim();
                if (dto.ReasonNotPDI is not null) deal.ReasonNotPDI = dto.ReasonNotPDI.Trim();
                if (dto.CtmCareFlag is not null)
                {
                    deal.CtmCareFlag = dto.CtmCareFlag.Trim();
                    deal.CtmCareUpdDate = now;
                    deal.CtmCareUpdBy = actor;
                }
                deal.LogLUDateTime = now;
                deal.LogLUBy = actor;

                await db.SaveChangesAsync();
                await InsertDealUpdLogAsync(db, t.OrgId, deal.DealNo, actor, now,
                    oldCtmCare, deal.CtmCareFlag,
                    oldBuyer, deal.CustomerCodeBuyer,
                    oldHolder, deal.CustomerCodeHolder,
                    oldDriver, deal.CustomerCodeDriver,
                    oldSalesType, deal.SalesType, flagDel: "0");

                return Results.Ok(new { deal.DealNo, deal.CustomerCodeBuyer, deal.SalesType, deal.CtmCareFlag, updated = true });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dealer-deals-manage/{dealNo}/plate-no", async (
            string dealNo, W7DealPlateNoUpdateDto dto, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var key = dealNo.Trim().ToUpperInvariant();
            var lines = dto.Items ?? new();
            if (lines.Count == 0)
                return Err("ErrHTC.DealerSalesDealUpdatePlateNoMulti_DLSDealDetailInputTblNotFound", "Danh sách cập nhật biển số không được để trống.");

            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == key);
                if (deal is null)
                    return Err("ErrHTC.DealerSalesDealUpdate_InvalidDealNo", $"Không tìm thấy giao dịch bán '{key}'.", 404);

                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, deal.DealerCode);
                if (denied is not null) return denied;

                var details = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && d.DealId == deal.Id).ToListAsync();
                int updatedCount = 0;

                foreach (var item in lines)
                {
                    var carKey = (item.CarId ?? item.VIN ?? "").Trim().ToUpperInvariant();
                    var dtl = details.FirstOrDefault(x =>
                        string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(x.VIN) && string.Equals(x.VIN, carKey, StringComparison.OrdinalIgnoreCase)));
                    if (dtl is null) continue;

                    var oldPlate = dtl.PlateNo;
                    var oldDeliv = dtl.DeliveryDate?.ToString("yyyy-MM-dd");
                    if (item.PlateNo is not null) dtl.PlateNo = item.PlateNo.Trim().ToUpperInvariant();
                    if (item.DeliveryDate.HasValue) dtl.DeliveryDate = item.DeliveryDate;
                    if (item.CusInvoiceNo is not null) dtl.CusInvoiceNo = item.CusInvoiceNo.Trim().ToUpperInvariant();
                    if (item.CusInvoiceDate.HasValue) dtl.CusInvoiceDate = item.CusInvoiceDate;
                    dtl.LogLUDateTime = now;
                    dtl.LogLUBy = actor;
                    updatedCount++;

                    await InsertDealDetailUpdLogAsync(db, t.OrgId, deal.DealNo, dtl.CarId, actor, now,
                        oldDeliv, dtl.DeliveryDate?.ToString("yyyy-MM-dd"),
                        oldPlate, dtl.PlateNo);
                }

                await db.SaveChangesAsync();
                return Results.Ok(new { deal.DealNo, updatedCount });
            });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/dealer-deals-manage/{dealNo}", async (
            string dealNo, HttpContext ctx, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            await EnsureWave7SchemaAsync(db);
            var key = dealNo.Trim().ToUpperInvariant();
            var actor = CurrentUser(ctx);
            var now = DateTime.Now;

            return await RunInTxAsync(db, async Task<IResult> () =>
            {
                var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == key);
                if (deal is null)
                    return Err("ErrHTC.DealerSalesDealUpdate_InvalidDealNo", $"Không tìm thấy giao dịch bán '{key}'.", 404);

                var scope = await SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);
                if (scope is not null && !string.Equals(scope, deal.DealerCode, StringComparison.OrdinalIgnoreCase))
                    return Err("ErrHTC.DealerSalesDealDelete_CannotDeleteDealWithAnotherDealer", $"Không thể xóa giao dịch của đại lý khác ('{deal.DealerCode}').", 403);

                var details = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && d.DealId == deal.Id).ToListAsync();
                if (details.Any(d =>
                    d.DeliveryDate.HasValue ||
                    string.Equals(d.DeliveryStatus, "A", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.DeliveryStatus, "F", StringComparison.OrdinalIgnoreCase)))
                    return Err("ErrHTC.DealerSalesDealDelete_CarDeliveried", $"Giao dịch '{deal.DealNo}' đã có xe giao cho khách, không thể xóa.");

                // 4 side-effect hoàn trả theo Biz.HTC.WH.cs:96200-96367
                // (1) Reset CarVinMaster.SellStatus = "P" (Entities.cs không map SellDate/SellBy nên chỉ reset SellStatus)
                var detailCarKeys = details
                    .SelectMany(d => new[] { d.VIN, d.CarId })
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s!.Trim().ToUpperInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (detailCarKeys.Count > 0)
                {
                    var carsToReset = await db.CarVinMasters
                        .Where(c => c.OrgId == t.OrgId && (detailCarKeys.Contains(c.VIN.ToUpper()) || (c.CarId != null && detailCarKeys.Contains(c.CarId.ToUpper()))))
                        .ToListAsync();
                    foreach (var c in carsToReset)
                    {
                        c.SellStatus = "P";
                        c.LogLUDateTime = now;
                        c.LogLUBy = actor;
                    }
                }

                // (2) Reset DlrContract liên quan: FlagDealFinish = "0", Status = "A"
                if (!string.IsNullOrWhiteSpace(deal.DlrContractNo))
                {
                    var ctrKey = deal.DlrContractNo.Trim().ToUpperInvariant();
                    var ctr = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo.ToUpper() == ctrKey);
                    if (ctr is not null)
                    {
                        ctr.FlagDealFinish = "0";
                        if (ctr.Status != "C") ctr.Status = "A";
                        ctr.LogLUDateTime = now;
                        ctr.LogLUBy = actor;
                    }

                    // (3) Reset DlrContractCar liên quan: FlagDelivery = "0"
                    var ctrCarIds = details
                        .Where(d => !string.IsNullOrWhiteSpace(d.CtrCarId))
                        .Select(d => d.CtrCarId!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (ctrCarIds.Count > 0)
                    {
                        var ctrCars = await db.DlrContractCars
                            .Where(cc => cc.OrgId == t.OrgId && cc.DlrContractNo.ToUpper() == ctrKey && ctrCarIds.Contains(cc.CtrCarId))
                            .ToListAsync();
                        foreach (var cc in ctrCars)
                        {
                            cc.FlagDelivery = "0";
                            cc.LogLUDateTime = now;
                            cc.LogLUBy = actor;
                        }
                    }
                }

                // (4) Khôi phục FlagCurrent = "1" cho DealerDealDetail trước qua DealNoPrevious
                var prevPairs = details
                    .Where(d => d.FlagCurrent == "1" && !string.IsNullOrWhiteSpace(d.DealNoPrevious))
                    .Select(d => new { DealNo = d.DealNoPrevious!.Trim().ToUpperInvariant(), d.CarId })
                    .ToList();
                if (prevPairs.Count > 0)
                {
                    var prevDealNos = prevPairs.Select(p => p.DealNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var prevDeals = await db.DealerDeals
                        .Where(dd => dd.OrgId == t.OrgId && prevDealNos.Contains(dd.DealNo.ToUpper()))
                        .ToListAsync();
                    var prevDealIds = prevDeals.Select(dd => dd.Id).ToList();
                    if (prevDealIds.Count > 0)
                    {
                        var prevDetails = await db.DealerDealDetails
                            .Where(p => p.OrgId == t.OrgId && prevDealIds.Contains(p.DealId))
                            .ToListAsync();
                        foreach (var pair in prevPairs)
                        {
                            var pd = prevDeals.FirstOrDefault(x => string.Equals(x.DealNo, pair.DealNo, StringComparison.OrdinalIgnoreCase));
                            if (pd is null) continue;
                            foreach (var prevDtl in prevDetails.Where(x => x.DealId == pd.Id && string.Equals(x.CarId, pair.CarId, StringComparison.OrdinalIgnoreCase)))
                            {
                                prevDtl.FlagCurrent = "1";
                                prevDtl.LogLUDateTime = now;
                                prevDtl.LogLUBy = actor;
                            }
                        }
                    }
                }

                var attaches = await db.DealerDealAttaches.Where(a => a.OrgId == t.OrgId && a.DealNo == deal.DealNo).ToListAsync();
                await InsertDealUpdLogAsync(db, t.OrgId, deal.DealNo, actor, now,
                    deal.CtmCareFlag, deal.CtmCareFlag,
                    deal.CustomerCodeBuyer, deal.CustomerCodeBuyer,
                    deal.CustomerCodeHolder, deal.CustomerCodeHolder,
                    deal.CustomerCodeDriver, deal.CustomerCodeDriver,
                    deal.SalesType, deal.SalesType, flagDel: "1");

                db.DealerDealAttaches.RemoveRange(attaches);
                db.DealerDealDetails.RemoveRange(details);
                db.DealerDeals.Remove(deal);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = true, dealNo = key });
            });
        }).RequireAuthorization();

        // =====================================================================
        // 8. SalesDealer\FrmSearchDLS_LogCarSv — Tra cứu log gọi CarService đại lý
        // =====================================================================
        app.MapGet("/api/sales/dls-log-carsv/search", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dealerCode, string? dealNo, string? carId, string? vin,
            string? funcCode, string? errCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryCarSvLogsAsync(db, t.OrgId, effDealer, dealNo, carId, vin, funcCode, errCode, fromDate, toDate);
            var okCount = items.Count(x => x.ErrCode == "0");
            return Results.Ok(new
            {
                count = items.Count,
                successCount = okCount,
                errorCount = items.Count - okCount,
                items
            });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dls-log-carsv/export", async (
            ClaimsPrincipal user, AppDbContext db, ITenantContext t,
            string? dealerCode, string? dealNo, string? carId, string? vin,
            string? funcCode, string? errCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var (denied, effDealer) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied is not null) return denied;

            var items = await QueryCarSvLogsAsync(db, t.OrgId, effDealer, dealNo, carId, vin, funcCode, errCode, fromDate, toDate);
            return CsvResult(
                $"FrmSearchDLS_LogCarSv_{DateTime.Now:yyyyMMddHHmmss}.csv",
                new[] { "Id", "Mã ĐL", "Số GD", "CarId", "VIN", "Hàm gọi", "Mã kết quả", "Thời gian", "Người thực hiện" },
                items.Select(x => new object?[] { x.Id, x.DealerCode, x.DealNo, x.CarId, x.VIN, x.FuncCode, x.ErrCode, x.CreatedDateTime, x.CreatedBy }));
        }).RequireAuthorization();

        app.MapGet("/api/sales/dls-log-carsv/{id:long}", async (
            long id, ClaimsPrincipal user, AppDbContext db, ITenantContext t) =>
        {
            var log = await db.CarSvLogs.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (log is null)
                return Err("ErrHTC.DLS_LogCarSvGet", $"Không tìm thấy bản ghi log CarSv #{id}.", 404);

            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, log.DealerCode);
            if (denied is not null) return denied;

            return Results.Ok(log);
        }).RequireAuthorization();

        return app;
    }

    // =========================================================================
    // PRIVATE QUERY & AUDIT HELPERS
    // =========================================================================
    private static async Task<List<W7MnfPlOrderRow>> QueryMnfPlOrdersAsync(
        AppDbContext db, Guid orgId, string? orderNo, string? ordType, string? ordMonth, string? status,
        DateTime? fromDate, DateTime? toDate)
    {
        var q = db.MnfPlOrders.AsNoTracking().Where(o => o.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(orderNo))
        {
            var kw = LikeEsc(orderNo.ToUpperInvariant());
            q = q.Where(o => EF.Functions.Like(o.OrderNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(ordType))
        {
            var ot = ordType.Trim().ToUpperInvariant();
            q = q.Where(o => o.OrdType.ToUpper() == ot);
        }
        if (!string.IsNullOrWhiteSpace(ordMonth))
        {
            var om = ordMonth.Trim();
            q = q.Where(o => o.OrdMonth == om);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = status.Trim().ToUpperInvariant();
            if (st is "DRAFT" or "P")
                q = q.Where(o => o.Status == "Draft" || o.Status == "P");
            else if (st is "SENT" or "A")
                q = q.Where(o => o.Status == "Sent" || o.Status == "A");
            else
                q = q.Where(o => o.Status.ToUpper() == st);
        }
        if (fromDate.HasValue) q = q.Where(o => o.CreatedAt >= fromDate.Value.Date);
        if (toDate.HasValue) q = q.Where(o => o.CreatedAt < toDate.Value.Date.AddDays(1));

        var headers = await q.OrderByDescending(o => o.Id).AsNoTracking().ToListAsync();
        var ids = headers.Select(h => h.Id).ToList();
        var dtls = ids.Count == 0
            ? new List<MnfPlOrderDtl>()
            : await db.MnfPlOrderDtls.AsNoTracking().Where(d => d.OrgId == orgId && ids.Contains(d.MnfPlOrderId)).ToListAsync();
        var byOrder = dtls.GroupBy(d => d.MnfPlOrderId).ToDictionary(g => g.Key, g => (Count: g.Count(), Qty: g.Sum(x => x.Quantity)));

        return headers.Select(h =>
        {
            byOrder.TryGetValue(h.Id, out var agg);
            return new W7MnfPlOrderRow(h.Id, h.OrderNo, h.OrdType, h.OrdMonth, h.Remark, h.Status, h.CreatedAt, h.SentAt, agg.Count, agg.Qty);
        }).ToList();
    }

    private static async Task<List<W7RetailContractRow>> QueryRetailContractsHtcAsync(
        AppDbContext db, Guid orgId, string? effDealer, string? dlrContractNo, string? dlrContractNoUser,
        string? customerName, string? status, string? salesType, string? modelCode, DateTime? fromDate, DateTime? toDate)
    {
        var q = db.DlrContracts.AsNoTracking().Where(c => c.OrgId == orgId);
        if (effDealer is not null) q = q.Where(c => c.DealerCode == effDealer);
        if (!string.IsNullOrWhiteSpace(dlrContractNo))
        {
            var kw = LikeEsc(dlrContractNo.ToUpperInvariant());
            q = q.Where(c => EF.Functions.Like(c.DlrContractNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(dlrContractNoUser))
        {
            var kw = LikeEsc(dlrContractNoUser.ToUpperInvariant());
            q = q.Where(c => EF.Functions.Like(c.DlrContractNoUser.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(customerName))
        {
            var kw = LikeEsc(customerName.ToUpperInvariant());
            q = q.Where(c => EF.Functions.Like(c.CustomerName.ToUpper(), kw, "\\") || EF.Functions.Like(c.CustomerCode.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = status.Trim().ToUpperInvariant();
            q = q.Where(c => c.Status.ToUpper() == st);
        }
        if (!string.IsNullOrWhiteSpace(salesType))
        {
            var st = salesType.Trim().ToUpperInvariant();
            q = q.Where(c => c.SalesType.ToUpper() == st);
        }
        if (fromDate.HasValue) q = q.Where(c => c.ContractDate >= fromDate.Value.Date);
        if (toDate.HasValue) q = q.Where(c => c.ContractDate < toDate.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(modelCode))
        {
            var mc = modelCode.Trim().ToUpperInvariant();
            var matchNos = await db.DlrContractDetails.AsNoTracking()
                .Where(d => d.OrgId == orgId && d.ModelCode.ToUpper() == mc && d.DlrContractNo != null)
                .Select(d => d.DlrContractNo!)
                .Distinct().ToListAsync();
            q = q.Where(c => matchNos.Contains(c.DlrContractNo));
        }

        var headers = await q.OrderByDescending(c => c.ContractDate).ThenByDescending(c => c.Id).ToListAsync();
        var ids = headers.Select(h => h.Id).ToList();
        // Tuyệt đối không dùng aggregate SUM trên cột decimal (SQLite không hỗ trợ): materialize rồi tính trong bộ nhớ
        var dtls = ids.Count == 0
            ? new List<DlrContractDetail>()
            : await db.DlrContractDetails.AsNoTracking().Where(d => d.OrgId == orgId && ids.Contains(d.ContractId)).ToListAsync();
        var byCtr = dtls.GroupBy(d => d.ContractId).ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.Qty), Amt: g.Sum(x => x.TotalAmountAfterVAT)));

        return headers.Select(h =>
        {
            byCtr.TryGetValue(h.Id, out var agg);
            return new W7RetailContractRow(
                h.Id, h.DlrContractNo, h.DlrContractNoUser, h.DealerCode, h.CustomerCode, h.CustomerName,
                h.SalesManCode, h.SalesType, h.ContractDate, h.SignDate, h.Status,
                agg.Qty, agg.Amt, h.VersionCount, h.ApproveBy, h.ApproveDTime, h.CancelBy, h.CancelDTime);
        }).ToList();
    }

    private static async Task<List<CarVinMaster>> QueryCarsXnkAsync(
        AppDbContext db, Guid orgId, string? vin, string? carId, string? packingListNo, string? declarationNo,
        string? modelCode, string? specCode, string? colorCode, string? storageCodeInit,
        DateTime? cqStartFrom, DateTime? cqStartTo, DateTime? cqEndFrom, DateTime? cqEndTo)
    {
        var q = db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(vin))
        {
            var kw = LikeEsc(vin.ToUpperInvariant());
            q = q.Where(c => EF.Functions.Like(c.VIN.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(carId))
        {
            var kw = LikeEsc(carId.ToUpperInvariant());
            q = q.Where(c => c.CarId != null && EF.Functions.Like(c.CarId.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(packingListNo))
        {
            var kw = LikeEsc(packingListNo.ToUpperInvariant());
            q = q.Where(c => c.PackingListNo != null && EF.Functions.Like(c.PackingListNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(declarationNo))
        {
            var kw = LikeEsc(declarationNo.ToUpperInvariant());
            q = q.Where(c => c.DeclarationNo != null && EF.Functions.Like(c.DeclarationNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(c => c.SpecCode == specCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(colorCode)) q = q.Where(c => c.ColorCode == colorCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(storageCodeInit)) q = q.Where(c => c.StorageCodeInit == storageCodeInit.Trim().ToUpperInvariant());
        if (cqStartFrom.HasValue) q = q.Where(c => c.CQStartDate >= cqStartFrom.Value.Date);
        if (cqStartTo.HasValue) q = q.Where(c => c.CQStartDate < cqStartTo.Value.Date.AddDays(1));
        if (cqEndFrom.HasValue) q = q.Where(c => c.CQEndDate >= cqEndFrom.Value.Date);
        if (cqEndTo.HasValue) q = q.Where(c => c.CQEndDate < cqEndTo.Value.Date.AddDays(1));

        return await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
    }

    private static async Task<List<CarVinMaster>> QueryVinProfilesAsync(
        AppDbContext db, Guid orgId, string? vin, string? carId, string? dealerCode, string? modelCode,
        string? cqNo, string? coNo, string? billNo, string? mortageBankCode, string? documentsStatus,
        string? invoiceNoFactory, string? invoiceNoTransferred)
    {
        var q = db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(vin))
        {
            var kw = LikeEsc(vin.ToUpperInvariant());
            q = q.Where(c => EF.Functions.Like(c.VIN.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(carId))
        {
            var kw = LikeEsc(carId.ToUpperInvariant());
            q = q.Where(c => c.CarId != null && EF.Functions.Like(c.CarId.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(cqNo))
        {
            var kw = LikeEsc(cqNo.ToUpperInvariant());
            q = q.Where(c => c.CQNo != null && EF.Functions.Like(c.CQNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(coNo))
        {
            var kw = LikeEsc(coNo.ToUpperInvariant());
            q = q.Where(c => c.CONo != null && EF.Functions.Like(c.CONo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(billNo))
        {
            var kw = LikeEsc(billNo.ToUpperInvariant());
            q = q.Where(c => c.BillNo != null && EF.Functions.Like(c.BillNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(mortageBankCode)) q = q.Where(c => c.MortageBankCode == mortageBankCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(c => c.DocumentsStatus == documentsStatus.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(invoiceNoFactory))
        {
            var kw = LikeEsc(invoiceNoFactory.ToUpperInvariant());
            q = q.Where(c => c.InvoiceNoFactory != null && EF.Functions.Like(c.InvoiceNoFactory.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(invoiceNoTransferred))
        {
            var kw = LikeEsc(invoiceNoTransferred.ToUpperInvariant());
            q = q.Where(c => c.InvoiceNoTransferred != null && EF.Functions.Like(c.InvoiceNoTransferred.ToUpper(), kw, "\\"));
        }

        return await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
    }

    private static async Task<List<W7TransportMinutesRow>> QueryTransportMinutesAsync(
        AppDbContext db, Guid orgId, string? effDealer, string? transportMinutesNo, string? transporterCode,
        string? status, string? dlStatus, string? htcStatus, string? vin, DateTime? fromDate, DateTime? toDate)
    {
        var q = db.TransportMinutes.AsNoTracking().Where(x => x.OrgId == orgId);
        if (effDealer is not null) q = q.Where(x => x.DealerCode == effDealer);
        if (!string.IsNullOrWhiteSpace(transportMinutesNo))
        {
            var kw = LikeEsc(transportMinutesNo.ToUpperInvariant());
            q = q.Where(x => EF.Functions.Like(x.TransportMinutesNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(transporterCode)) q = q.Where(x => x.TransporterCode == transporterCode.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(dlStatus)) q = q.Where(x => x.DLTransportMinutesStatus == dlStatus.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(htcStatus)) q = q.Where(x => x.HTCTransportMinutesStatus == htcStatus.Trim().ToUpperInvariant());
        if (fromDate.HasValue) q = q.Where(x => (x.TransportMinutesDate ?? x.CreatedDate) >= fromDate.Value.Date);
        if (toDate.HasValue) q = q.Where(x => (x.TransportMinutesDate ?? x.CreatedDate) < toDate.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(vin))
        {
            var kw = LikeEsc(vin.ToUpperInvariant());
            var mins = await db.TransportMinutesCars.AsNoTracking()
                .Where(c => c.OrgId == orgId && EF.Functions.Like(c.Vin.ToUpper(), kw, "\\"))
                .Select(c => c.MinutesId).Distinct().ToListAsync();
            q = q.Where(x => mins.Contains(x.Id));
        }

        var headers = await q.OrderByDescending(x => x.Id).ToListAsync();
        var ids = headers.Select(h => h.Id).ToList();
        var cars = ids.Count == 0
            ? new List<TransportMinutesCar>()
            : await db.TransportMinutesCars.AsNoTracking().Where(c => c.OrgId == orgId && ids.Contains(c.MinutesId)).ToListAsync();
        var countById = cars.GroupBy(c => c.MinutesId).ToDictionary(g => g.Key, g => g.Count());

        return headers.Select(h =>
        {
            countById.TryGetValue(h.Id, out var cnt);
            return new W7TransportMinutesRow(
                h.Id, h.TransportMinutesNo, h.DealerCode, h.TransporterCode,
                h.TransportMinutesDate, h.TransportMinutesExpectedDate,
                h.Status, h.DLTransportMinutesStatus, h.HTCTransportMinutesStatus,
                cnt, h.FlagCreateAuto, h.CreatedBy,
                h.DLApprDateTime, h.DLApprBy,
                h.HTCAppr1DateTime, h.HTCAppr1By,
                h.HTCAppr2DateTime, h.HTCAppr2By,
                h.HTCCancelDateTime, h.HTCCancelBy, h.FilePath);
        }).ToList();
    }

    private static async Task<List<W7DealerDealRow>> QueryDealerDealsAsync(
        AppDbContext db, Guid orgId, string? effDealer, string? dealNo, string? dealNoUser,
        string? customerName, string? salesType, string? ctmCareFlag, string? vin, string? plateNo,
        DateTime? fromDate, DateTime? toDate)
    {
        var q = db.DealerDeals.AsNoTracking().Where(d => d.OrgId == orgId);
        if (effDealer is not null) q = q.Where(d => d.DealerCode == effDealer);
        if (!string.IsNullOrWhiteSpace(dealNo))
        {
            var kw = LikeEsc(dealNo.ToUpperInvariant());
            q = q.Where(d => EF.Functions.Like(d.DealNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(dealNoUser))
        {
            var kw = LikeEsc(dealNoUser.ToUpperInvariant());
            q = q.Where(d => d.DealNoUser != null && EF.Functions.Like(d.DealNoUser.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(d => d.SalesType == salesType.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(ctmCareFlag)) q = q.Where(d => d.CtmCareFlag == ctmCareFlag.Trim());
        if (fromDate.HasValue) q = q.Where(d => d.DealDate >= fromDate.Value.Date);
        if (toDate.HasValue) q = q.Where(d => d.DealDate < toDate.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(customerName))
        {
            var kw = LikeEsc(customerName.ToUpperInvariant());
            var cusCodes = await db.DealerCustomers.AsNoTracking()
                .Where(c => c.OrgId == orgId && (EF.Functions.Like(c.FullName.ToUpper(), kw, "\\") || EF.Functions.Like(c.CustomerCode.ToUpper(), kw, "\\")))
                .Select(c => c.CustomerCode).Distinct().ToListAsync();
            q = q.Where(d => cusCodes.Contains(d.CustomerCodeBuyer) || EF.Functions.Like(d.CustomerCodeBuyer.ToUpper(), kw, "\\"));
        }

        if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(plateNo))
        {
            var dq = db.DealerDealDetails.AsNoTracking().Where(dd => dd.OrgId == orgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var kw = LikeEsc(vin.ToUpperInvariant());
                dq = dq.Where(dd => EF.Functions.Like(dd.CarId.ToUpper(), kw, "\\") || (dd.VIN != null && EF.Functions.Like(dd.VIN.ToUpper(), kw, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var kw = LikeEsc(plateNo.ToUpperInvariant());
                dq = dq.Where(dd => dd.PlateNo != null && EF.Functions.Like(dd.PlateNo.ToUpper(), kw, "\\"));
            }
            var dealIds = await dq.Select(dd => dd.DealId).Distinct().ToListAsync();
            q = q.Where(d => dealIds.Contains(d.Id));
        }

        var deals = await q.OrderByDescending(d => d.DealDate).ThenByDescending(d => d.Id).ToListAsync();
        var ids = deals.Select(d => d.Id).ToList();
        var details = ids.Count == 0
            ? new List<DealerDealDetail>()
            : await db.DealerDealDetails.AsNoTracking().Where(dd => dd.OrgId == orgId && ids.Contains(dd.DealId)).ToListAsync();
        var cusCodesAll = deals.Select(d => d.CustomerCodeBuyer).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        var cusMap = cusCodesAll.Count == 0
            ? new Dictionary<string, string>()
            : await db.DealerCustomers.AsNoTracking()
                .Where(c => c.OrgId == orgId && cusCodesAll.Contains(c.CustomerCode))
                .GroupBy(c => c.CustomerCode)
                .ToDictionaryAsync(g => g.Key, g => g.First().FullName);

        var dtlByDeal = details.GroupBy(dd => dd.DealId).ToDictionary(
            g => g.Key,
            g => (
                Count: g.Count(),
                Plates: string.Join(", ", g.Select(x => x.PlateNo).Where(s => !string.IsNullOrWhiteSpace(s))),
                Total: g.Sum(x => x.PriceAFVAT)
            ));

        return deals.Select(d =>
        {
            dtlByDeal.TryGetValue(d.Id, out var agg);
            cusMap.TryGetValue(d.CustomerCodeBuyer, out var buyerName);
            return new W7DealerDealRow(
                d.Id, d.DealNo, d.DealNoUser, d.DealerCode,
                d.CustomerCodeBuyer, buyerName ?? d.CustomerCodeBuyer,
                d.SalesType, d.DealDate, d.CtmCareFlag,
                agg.Count, agg.Plates ?? "", agg.Total, d.CreatedBy);
        }).ToList();
    }

    private static async Task<List<CarSvLog>> QueryCarSvLogsAsync(
        AppDbContext db, Guid orgId, string? effDealer, string? dealNo, string? carId,
        string? vin, string? funcCode, string? errCode, DateTime? fromDate, DateTime? toDate)
    {
        var q = db.CarSvLogs.AsNoTracking().Where(x => x.OrgId == orgId);
        if (effDealer is not null) q = q.Where(x => x.DealerCode == effDealer);
        if (!string.IsNullOrWhiteSpace(dealNo))
        {
            var kw = LikeEsc(dealNo.ToUpperInvariant());
            q = q.Where(x => x.DealNo != null && EF.Functions.Like(x.DealNo.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(carId))
        {
            var kw = LikeEsc(carId.ToUpperInvariant());
            q = q.Where(x => x.CarId != null && EF.Functions.Like(x.CarId.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(vin))
        {
            var kw = LikeEsc(vin.ToUpperInvariant());
            q = q.Where(x => x.VIN != null && EF.Functions.Like(x.VIN.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(funcCode))
        {
            var kw = LikeEsc(funcCode.ToUpperInvariant());
            q = q.Where(x => x.FuncCode != null && EF.Functions.Like(x.FuncCode.ToUpper(), kw, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(errCode))
        {
            var ec = errCode.Trim().ToUpperInvariant();
            if (ec == "SUCCESS") q = q.Where(x => x.ErrCode == "0");
            else if (ec == "ERROR") q = q.Where(x => x.ErrCode != "0");
            else if (ec != "ALL") q = q.Where(x => x.ErrCode != null && x.ErrCode.ToUpper() == ec);
        }
        if (fromDate.HasValue) q = q.Where(x => x.CreatedDateTime >= fromDate.Value.Date);
        if (toDate.HasValue) q = q.Where(x => x.CreatedDateTime < toDate.Value.Date.AddDays(1));

        return await q.OrderByDescending(x => x.CreatedDateTime).ThenByDescending(x => x.Id).AsNoTracking().ToListAsync();
    }

    private static async Task InsertDealUpdLogAsync(
        AppDbContext db, Guid orgId, string dealNo, string actor, DateTime now,
        string? ctmCareOld, string? ctmCareNew,
        string? buyerOld, string? buyerNew,
        string? holderOld, string? holderNew,
        string? driverOld, string? driverNew,
        string? salesTypeOld, string? salesTypeNew,
        string flagDel)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        var pg = db.Database.IsNpgsql();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealUpds")}
            (""OrgId"",""DealNo"",""UpdDTime"",""UpdBy"",""CtmCareFlag"",""CtmCareFlagOLD"",""CustomerCodeBuyer"",""CustomerCodeHolder"",""CustomerCodeDriver"",""CustomerCodeBuyerOLD"",""CustomerCodeHolderOLD"",""CustomerCodeDriverOLD"",""SalesType"",""SalesTypeOLD"",""FlagDel"")
            VALUES (@org,@dn,@dt,@by,@ccn,@cco,@bn,@hn,@drn,@bo,@ho,@dro,@stn,@sto,@fd)";
        AddParam(cmd, "@org", pg ? (object)orgId : orgId.ToString());
        AddParam(cmd, "@dn", dealNo);
        AddParam(cmd, "@dt", pg ? (object)now : now.ToString("yyyy-MM-dd HH:mm:ss"));
        AddParam(cmd, "@by", actor);
        AddParam(cmd, "@ccn", ctmCareNew);
        AddParam(cmd, "@cco", ctmCareOld);
        AddParam(cmd, "@bn", buyerNew);
        AddParam(cmd, "@hn", holderNew);
        AddParam(cmd, "@drn", driverNew);
        AddParam(cmd, "@bo", buyerOld);
        AddParam(cmd, "@ho", holderOld);
        AddParam(cmd, "@dro", driverOld);
        AddParam(cmd, "@stn", salesTypeNew);
        AddParam(cmd, "@sto", salesTypeOld);
        AddParam(cmd, "@fd", flagDel);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task InsertDealDetailUpdLogAsync(
        AppDbContext db, Guid orgId, string dealNo, string carId, string actor, DateTime now,
        string? dealDateOld, string? dealDateNew, string? plateOld, string? plateNew)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        var pg = db.Database.IsNpgsql();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealDetailUpds")}
            (""OrgId"",""DealNo"",""CarId"",""DealDate"",""DealDateOLD"",""PlateNo"",""PlateNoOLD"",""UpdDTime"",""UpdBy"")
            VALUES (@org,@dn,@cid,@ddn,@ddo,@pn,@po,@dt,@by)";
        AddParam(cmd, "@org", pg ? (object)orgId : orgId.ToString());
        AddParam(cmd, "@dn", dealNo);
        AddParam(cmd, "@cid", carId);
        AddParam(cmd, "@ddn", dealDateNew);
        AddParam(cmd, "@ddo", dealDateOld);
        AddParam(cmd, "@pn", plateNew);
        AddParam(cmd, "@po", plateOld);
        AddParam(cmd, "@dt", pg ? (object)now : now.ToString("yyyy-MM-dd HH:mm:ss"));
        AddParam(cmd, "@by", actor);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<object>> ReadDealUpdHistoryAsync(AppDbContext db, Guid orgId, string dealNo)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        var pg = db.Database.IsNpgsql();
        var list = new List<object>();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = $@"SELECT ""UpdDTime"",""UpdBy"",""CtmCareFlagOLD"",""CtmCareFlag"",""CustomerCodeBuyerOLD"",""CustomerCodeBuyer"",""SalesTypeOLD"",""SalesType"",""FlagDel""
            FROM {Q(pg, "SalesDealUpds")}
            WHERE ""OrgId"" = @org AND ""DealNo"" = @dn
            ORDER BY ""Id"" DESC";
        AddParam(cmd, "@org", pg ? (object)orgId : orgId.ToString());
        AddParam(cmd, "@dn", dealNo);
        using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new
            {
                updDTime = r["UpdDTime"]?.ToString(),
                updBy = r["UpdBy"]?.ToString(),
                ctmCareFlagOld = r["CtmCareFlagOLD"]?.ToString(),
                ctmCareFlagNew = r["CtmCareFlag"]?.ToString(),
                buyerOld = r["CustomerCodeBuyerOLD"]?.ToString(),
                buyerNew = r["CustomerCodeBuyer"]?.ToString(),
                salesTypeOld = r["SalesTypeOLD"]?.ToString(),
                salesTypeNew = r["SalesType"]?.ToString(),
                flagDel = r["FlagDel"]?.ToString()
            });
        }
        return list;
    }
}

// =============================================================================
// DTOs & PROJECTION RECORDS (WAVE 7 FINAL)
// =============================================================================
public record W7MnfPlOrderRow(long Id, string OrderNo, string OrdType, string? OrdMonth, string? Remark, string Status, DateTime CreatedAt, DateTime? SentAt, int LineCount, int TotalQty);
public record W7MnfPlOrderLineDto(string? ModelCode, string? SpecCode, string? SpecDescription, string? ColorCode, int Quantity, int MnfPlIdx, int QtyOrdMonthN0 = 0, int QtyMonthN1 = 0, int QtyMonthN2 = 0, int QtyMonthN3 = 0);
public record W7MnfPlOrderSaveDto(string? OrderNo, string? OrdType, string? OrdMonth, string? Remark, List<W7MnfPlOrderLineDto>? Lines);

public record W7RetailContractRow(long Id, string DlrContractNo, string DlrContractNoUser, string DealerCode, string CustomerCode, string CustomerName, string SalesManCode, string SalesType, DateTime ContractDate, DateTime SignDate, string Status, int TotalQty, decimal TotalAmount, int VersionCount, string? ApproveBy, DateTime? ApproveDTime, string? CancelBy, DateTime? CancelDTime);
public record W7ContractMultiDto(List<string>? DlrContractNos);
public record W7ContractDetailLineDto(string? ModelCode, string? SpecCode, string? ColorCode, int Qty, DateTime? DlvExpectedDate, decimal Price, decimal VAT = 10);
public record W7ContractDetailSaveDto(string? ContractUpdateType, List<W7ContractDetailLineDto>? Details);

public record W7CarXnkItemDto(string? VIN, string? PackingListNo, string? DeclarationNo, string? EngineNo, string? KeyNo, string? ProductionMonth, string? ActualSpec, string? StorageCodeInit, DateTime? StoreDate, DateTime? CQStartDate, DateTime? CQExpectedDate, DateTime? CQEndDate, DateTime? CustomsClearanceDate, DateTime? TaxPaymentDate, string? Remark, DateTime? CODate = null);
public record W7CarXnkUpdateMultiDto(List<W7CarXnkItemDto>? Items);

public record W7VinProfileItemDto(string? VIN, string? MortageBankCode, DateTime? MortageStartDate, DateTime? MortageEndDate, DateTime? RedeemDate, string? CQNo, string? CONo, DateTime? CODate, string? DocumentsStatus, string? Remark);
public record W7VinProfileUpdateDto(List<W7VinProfileItemDto>? Items);
public record W7VinBillMgrItemDto(string? VIN, string? PackingListNo, string? BillNo, string? HandOverBankCode, DateTime? MortageEndDate, string? StatusMortageEnd, DateTime? DRFullDocDate, DateTime? DocDeliveryReqDate);
public record W7VinBillMgrUpdateDto(List<W7VinBillMgrItemDto>? Items);
public record W7VinInvoiceFactoryItemDto(string? VIN, string? InvoiceNoFactory, DateTime? InvoiceFactoryDate, string? InvoiceFactorySearch, string? InvoiceSpecName, string? CONo);
public record W7VinInvoiceFactoryDto(List<W7VinInvoiceFactoryItemDto>? Items);
public record W7VinInvoiceTransferredItemDto(string? VIN, string? InvoiceNoTransferred, DateTime? InvoiceTransferredDate, string? InvoiceTransferredSearch);
public record W7VinInvoiceTransferredDto(List<W7VinInvoiceTransferredItemDto>? Items);

public record W7TransportMinutesRow(long Id, string TransportMinutesNo, string DealerCode, string TransporterCode, DateTime? TransportMinutesDate, DateTime? TransportMinutesExpectedDate, string Status, string DLTransportMinutesStatus, string HTCTransportMinutesStatus, int CarCount, string FlagCreateAuto, string? CreatedBy, DateTime? DLApprDateTime, string? DLApprBy, DateTime? HTCAppr1DateTime, string? HTCAppr1By, DateTime? HTCAppr2DateTime, string? HTCAppr2By, DateTime? HTCCancelDateTime, string? HTCCancelBy, string? FilePath);
public record W7TmApproveDto(string? FilePath = null);
public record W7NewTransportMinutesCarDto(string? Vin, string? CarId, string? DoNo, string? ColorCode, string? EngineNo, string? TransportReqNo);
public record W7NewTransportMinutesDto(string? TransportMinutesNo, bool? AutoNo, string? DealerCode, string? TransporterCode, DateTime? TransportMinutesDate, DateTime? TransportMinutesExpectedDate, List<W7NewTransportMinutesCarDto>? Cars);

public record W7DealerDealRow(long Id, string DealNo, string? DealNoUser, string DealerCode, string CustomerCodeBuyer, string BuyerName, string SalesType, DateTime DealDate, string? CtmCareFlag, int CarCount, string PlateNos, decimal TotalPrice, string? CreatedBy);
public record W7DealerDealUpdateDto(string? DealNoUser, string? CustomerCodeBuyer, string? CustomerCodeHolder, string? CustomerCodeDriver, string? SalesType, string? SalesManCode, string? BankCode, string? BankName, string? PmtType, string? FlagPDI, string? ReasonNotPDI, string? CtmCareFlag);
public record W7DealPlateNoItemDto(string? CarId, string? VIN, string? PlateNo, DateTime? DeliveryDate, string? CusInvoiceNo, DateTime? CusInvoiceDate);
public record W7DealPlateNoUpdateDto(List<W7DealPlateNoItemDto>? Items);
