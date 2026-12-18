using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Mod-Master Wave 3 — port 1:1 10 màn danh mục canonical tiếp theo từ 2010.HTC.
/// Đăng ký từ <see cref="MasterModuleEndpoints.MapMasterModuleEndpoints"/> để giữ 0 dòng chạm Program.cs.
/// </summary>
public static class MasterModuleWave3Endpoints
{
    private static string ActorOf(ClaimsPrincipal user)
        => user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string EscapeLike(string raw)
        => "%" + raw.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    private static DateTime? ParseFlexibleDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        string[] fmts = ["yyyy-MM-dd", "dd/MM/yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss", "yyyyMMdd"];
        if (DateTime.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt;
        return null;
    }

    private static HashSet<string> ParseFtCols(string? ftColsUpd)
        => string.IsNullOrWhiteSpace(ftColsUpd)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : ftColsUpd.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string? CleanFlag(string? raw, string defaultVal = "1")
        => string.IsNullOrWhiteSpace(raw) ? defaultVal : raw.Trim();

    private static void AddParam(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private static object OrgParam(AppDbContext db, Guid orgId)
        => db.Database.IsSqlite() ? orgId.ToString().ToUpperInvariant() : orgId;

    private static object DateParam(AppDbContext db, DateTime? dt)
        => dt is null ? DBNull.Value : (db.Database.IsSqlite() ? dt.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : dt.Value);

    private static DateTime? ReadNullableDate(DbDataReader rdr, int ordinal)
    {
        if (rdr.IsDBNull(ordinal)) return null;
        var val = rdr.GetValue(ordinal);
        if (val is DateTime d) return d;
        return ParseFlexibleDate(Convert.ToString(val, CultureInfo.InvariantCulture));
    }

    private static async Task EnsureSqliteColumnAsync(AppDbContext db, string table, string column, string ddlType)
    {
        if (string.IsNullOrWhiteSpace(table) || !System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQLite table identifier.", nameof(table));
        if (string.IsNullOrWhiteSpace(column) || !System.Text.RegularExpressions.Regex.IsMatch(column, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQLite column identifier.", nameof(column));
        if (string.IsNullOrWhiteSpace(ddlType) || ddlType.Contains(';') || ddlType.Contains("--") || ddlType.Contains("/*"))
            throw new ArgumentException("Invalid SQLite column definition.", nameof(ddlType));
        try
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = string.Concat("PRAGMA table_info(\"", table, "\")");
            var exists = false;
            await using (var rdr = await cmd.ExecuteReaderAsync())
            {
                while (await rdr.ReadAsync())
                {
                    if (string.Equals(rdr.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }
            if (!exists)
            {
                var alterSql = string.Concat("ALTER TABLE \"", table, "\" ADD COLUMN \"", column, "\" ", ddlType);
                await db.Database.ExecuteSqlRawAsync(alterSql);
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave3Endpoints non-critical fallback: {ex.Message}"); }
    }

    /// <summary>
    /// Đảm bảo schema SQLite/Postgres idempotent và dữ liệu nền tối thiểu cho 10 màn danh mục Wave 3.
    /// </summary>
    internal static async Task EnsureMasterWave3SchemaAndSeedAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsNpgsql())
        {
            var pgSqls = new[]
            {
                "CREATE TABLE IF NOT EXISTS public.\"Areas\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"AreaCode\" text NOT NULL DEFAULT '', \"AreaName\" text NOT NULL DEFAULT '', \"AreaRootCode\" text NULL, \"Level\" integer NOT NULL DEFAULT 1, \"AreaBUPattern\" text NULL, \"Status\" text NOT NULL DEFAULT '1', \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"Departments\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DepartmentCode\" text NOT NULL DEFAULT '', \"DepartmentName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"Remark\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstPlants\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"PlantCode\" text NOT NULL DEFAULT '', \"PlantName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"PortTypeMsts\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"PortType\" text NOT NULL DEFAULT '', \"PortTypeName\" text NULL, \"Status\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstPaymentTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"PaymentType\" text NOT NULL DEFAULT '', \"PaymentName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"SalesOrderTypeMsts\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"SOType\" text NOT NULL DEFAULT '', \"SOTypeName\" text NULL, \"Status\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"DealerSalesGroupTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"SalesGroupType\" text NOT NULL DEFAULT '', \"SalesGroupTypeName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstDealerSalesTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"SalesType\" text NOT NULL DEFAULT '', \"SalesTypeName\" text NULL, \"SalesTypeNameVN\" text NULL, \"SalesGroupType\" text NULL, \"SalesTypeDes\" text NULL, \"SalesTypeDesVN\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NOT NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"Quotas\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealerCode\" text NOT NULL DEFAULT '', \"QuotaCode\" text NULL, \"QuotaName\" text NULL, \"ModelCondition\" text NULL, \"ModelPromotion\" text NULL, \"SpecCodeCondition\" text NULL, \"SpecCodePromotion\" text NULL, \"QtyCondition\" numeric NOT NULL DEFAULT 0, \"QtyPromotion\" numeric NOT NULL DEFAULT 0, \"SOApprDateFrom\" timestamp NULL, \"SOApprDateTo\" timestamp NULL, \"SOApprDateToInit\" timestamp NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDateTime\" timestamp NOT NULL DEFAULT now(), \"LogLUBy\" text NULL, \"ModelCode\" text NOT NULL DEFAULT '', \"Period\" text NOT NULL DEFAULT '', \"Qty\" integer NOT NULL DEFAULT 0, \"UsedQty\" integer NOT NULL DEFAULT 0, \"UpdatedAt\" timestamp NOT NULL DEFAULT now())",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"AreaRootCode\" text NULL",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"Level\" integer NOT NULL DEFAULT 1",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"AreaBUPattern\" text NULL",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"Status\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"Areas\" ADD COLUMN IF NOT EXISTS \"CreatedBy\" text NULL",
                "ALTER TABLE public.\"DlSalesMen\" ADD COLUMN IF NOT EXISTS \"StartDate\" timestamp NULL",
                "ALTER TABLE public.\"DlSalesMen\" ADD COLUMN IF NOT EXISTS \"EndDate\" timestamp NULL",
                "ALTER TABLE public.\"DlSalesMen\" ADD COLUMN IF NOT EXISTS \"SMReason\" text NULL",
                "ALTER TABLE public.\"DlSalesMen\" ADD COLUMN IF NOT EXISTS \"SMDesc\" text NULL",
                "ALTER TABLE public.\"Departments\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"Departments\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "CREATE TABLE IF NOT EXISTS public.\"MngQuotas\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealerCode\" text NOT NULL DEFAULT '', \"SpecCode\" text NOT NULL DEFAULT '', \"QtyQuota\" numeric NOT NULL DEFAULT 0, \"FlagActive\" text NOT NULL DEFAULT '1', \"UpdateDTime\" timestamp NULL, \"UpdateBy\" text NULL, \"LogLUDateTime\" timestamp NOT NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MngQuotaHiss\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"VesionCode\" text NULL, \"DealerCode\" text NOT NULL DEFAULT '', \"SpecCode\" text NOT NULL DEFAULT '', \"QtyQuota\" numeric NOT NULL DEFAULT 0, \"FlagActive\" text NULL, \"FunctionName\" text NULL, \"UpdateDTime\" timestamp NULL, \"UpdateBy\" text NULL, \"LogLUDateTime\" timestamp NOT NULL DEFAULT now(), \"LogLUBy\" text NULL)"
            };
            foreach (var sql in pgSqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave3Endpoints non-critical fallback: {ex.Message}"); }
            }
        }
        else if (db.Database.IsSqlite())
        {
            var sqliteCreates = new[]
            {
                "CREATE TABLE IF NOT EXISTS \"Areas\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"AreaCode\" TEXT NOT NULL DEFAULT '', \"AreaName\" TEXT NOT NULL DEFAULT '', \"AreaRootCode\" TEXT NULL, \"Level\" INTEGER NOT NULL DEFAULT 1, \"AreaBUPattern\" TEXT NULL, \"Status\" TEXT NOT NULL DEFAULT '1', \"CreatedAt\" TEXT NOT NULL DEFAULT (datetime('now')), \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"Departments\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DepartmentCode\" TEXT NOT NULL DEFAULT '', \"DepartmentName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"Remark\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstPlants\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"PlantCode\" TEXT NOT NULL DEFAULT '', \"PlantName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"PortTypeMsts\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"PortType\" TEXT NOT NULL DEFAULT '', \"PortTypeName\" TEXT NULL, \"Status\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstPaymentTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"PaymentType\" TEXT NOT NULL DEFAULT '', \"PaymentName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"SalesOrderTypeMsts\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SOType\" TEXT NOT NULL DEFAULT '', \"SOTypeName\" TEXT NULL, \"Status\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"DealerSalesGroupTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SalesGroupType\" TEXT NOT NULL DEFAULT '', \"SalesGroupTypeName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstDealerSalesTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SalesType\" TEXT NOT NULL DEFAULT '', \"SalesTypeName\" TEXT NULL, \"SalesTypeNameVN\" TEXT NULL, \"SalesGroupType\" TEXT NULL, \"SalesTypeDes\" TEXT NULL, \"SalesTypeDesVN\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NOT NULL DEFAULT (datetime('now')), \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"Quotas\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealerCode\" TEXT NOT NULL DEFAULT '', \"QuotaCode\" TEXT NULL, \"QuotaName\" TEXT NULL, \"ModelCondition\" TEXT NULL, \"ModelPromotion\" TEXT NULL, \"SpecCodeCondition\" TEXT NULL, \"SpecCodePromotion\" TEXT NULL, \"QtyCondition\" REAL NOT NULL DEFAULT 0, \"QtyPromotion\" REAL NOT NULL DEFAULT 0, \"SOApprDateFrom\" TEXT NULL, \"SOApprDateTo\" TEXT NULL, \"SOApprDateToInit\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDateTime\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUBy\" TEXT NULL, \"ModelCode\" TEXT NOT NULL DEFAULT '', \"Period\" TEXT NOT NULL DEFAULT '', \"Qty\" INTEGER NOT NULL DEFAULT 0, \"UsedQty\" INTEGER NOT NULL DEFAULT 0, \"UpdatedAt\" TEXT NOT NULL DEFAULT (datetime('now')))",
                "CREATE TABLE IF NOT EXISTS \"MngQuotas\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealerCode\" TEXT NOT NULL DEFAULT '', \"SpecCode\" TEXT NOT NULL DEFAULT '', \"QtyQuota\" REAL NOT NULL DEFAULT 0, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"UpdateDTime\" TEXT NULL, \"UpdateBy\" TEXT NULL, \"LogLUDateTime\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MngQuotaHiss\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"VesionCode\" TEXT NULL, \"DealerCode\" TEXT NOT NULL DEFAULT '', \"SpecCode\" TEXT NOT NULL DEFAULT '', \"QtyQuota\" REAL NOT NULL DEFAULT 0, \"FlagActive\" TEXT NULL, \"FunctionName\" TEXT NULL, \"UpdateDTime\" TEXT NULL, \"UpdateBy\" TEXT NULL, \"LogLUDateTime\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUBy\" TEXT NULL)"
            };
            foreach (var sql in sqliteCreates)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave3Endpoints non-critical fallback: {ex.Message}"); }
            }

            await EnsureSqliteColumnAsync(db, "Areas", "AreaRootCode", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Areas", "Level", "INTEGER NOT NULL DEFAULT 1");
            await EnsureSqliteColumnAsync(db, "Areas", "AreaBUPattern", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Areas", "Status", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "Areas", "CreatedDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Areas", "CreatedBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Departments", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Departments", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "QuotaCode", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "QuotaName", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "ModelCondition", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "ModelPromotion", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "SpecCodeCondition", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "SpecCodePromotion", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "QtyCondition", "REAL NOT NULL DEFAULT 0");
            await EnsureSqliteColumnAsync(db, "Quotas", "QtyPromotion", "REAL NOT NULL DEFAULT 0");
            await EnsureSqliteColumnAsync(db, "Quotas", "SOApprDateFrom", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "SOApprDateTo", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "SOApprDateToInit", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "FlagActive", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "Quotas", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "Quotas", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DlSalesMen", "StartDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DlSalesMen", "EndDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DlSalesMen", "SMReason", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DlSalesMen", "SMDesc", "TEXT NULL");
        }

        // Seed nền không ghi đè dữ liệu sẵn có cho DB mới
        var orgId = TenantContext.DefaultOrgId;
        var now = DateTime.Now;

        if (!await db.Areas.AnyAsync(x => x.OrgId == orgId))
        {
            db.Areas.AddRange(
                new Area { OrgId = orgId, AreaCode = "MB", AreaName = "Miền Bắc", AreaRootCode = null, Level = 1, Status = "1", CreatedDate = now, CreatedBy = "system" },
                new Area { OrgId = orgId, AreaCode = "MN", AreaName = "Miền Nam", AreaRootCode = null, Level = 1, Status = "1", CreatedDate = now, CreatedBy = "system" },
                new Area { OrgId = orgId, AreaCode = "HN", AreaName = "Hà Nội", AreaRootCode = "MB", Level = 2, Status = "1", CreatedDate = now, CreatedBy = "system" }
            );
        }

        if (!await db.PortTypeMsts.AnyAsync(x => x.OrgId == orgId))
        {
            db.PortTypeMsts.AddRange(
                new PortTypeMst { OrgId = orgId, PortType = "SEA", PortTypeName = "Cảng biển", Status = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new PortTypeMst { OrgId = orgId, PortType = "LAND", PortTypeName = "Cửa khẩu đường bộ", Status = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.SalesOrderTypeMsts.AnyAsync(x => x.OrgId == orgId))
        {
            db.SalesOrderTypeMsts.AddRange(
                new SalesOrderTypeMst { OrgId = orgId, SOType = "SO", SOTypeName = "Đơn hàng thường", Status = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new SalesOrderTypeMst { OrgId = orgId, SOType = "SO_DK", SOTypeName = "Đơn hàng dự kiến", Status = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.DealerSalesGroupTypes.AnyAsync(x => x.OrgId == orgId))
        {
            db.DealerSalesGroupTypes.AddRange(
                new DealerSalesGroupType { OrgId = orgId, SalesGroupType = "BANLE", SalesGroupTypeName = "Bán lẻ", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new DealerSalesGroupType { OrgId = orgId, SalesGroupType = "BANLO", SalesGroupTypeName = "Bán lô / Fleet", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.MstDealerSalesTypes.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstDealerSalesTypes.AddRange(
                new MstDealerSalesType { OrgId = orgId, SalesGroupType = "BANLE", SalesType = "CANHAN", SalesTypeName = "Personal Retail", SalesTypeNameVN = "Bán lẻ cá nhân", SalesTypeDes = "Personal", SalesTypeDesVN = "Khách hàng cá nhân", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstDealerSalesType { OrgId = orgId, SalesGroupType = "BANLO", SalesType = "DOANHNGHIEP", SalesTypeName = "Corporate Fleet", SalesTypeNameVN = "Bán lô doanh nghiệp", SalesTypeDes = "Fleet", SalesTypeDesVN = "Khách hàng tổ chức", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.Quotas.AnyAsync(x => x.OrgId == orgId && x.QuotaCode != null && x.QuotaCode != ""))
        {
            db.Quotas.Add(new Quota
            {
                OrgId = orgId,
                DealerCode = "DL01",
                QuotaCode = "CTUD_2026_01",
                QuotaName = "Chương trình ưu đãi xe tồn kho T12",
                ModelCondition = "ACCENT",
                SpecCodeCondition = "ACC15AT",
                QtyCondition = 2,
                ModelPromotion = "SANTA",
                SpecCodePromotion = "SNT25AT",
                QtyPromotion = 1,
                SOApprDateFrom = now.Date.AddDays(1),
                SOApprDateToInit = now.Date.AddDays(30),
                SOApprDateTo = now.Date.AddDays(30),
                FlagActive = "1",
                LogLUDateTime = now,
                LogLUBy = "system",
                ModelCode = "",
                Period = ""
            });
        }

        if (!await db.DlSalesMen.AnyAsync(x => x.OrgId == orgId))
        {
            db.DlSalesMen.Add(new DlSalesMan
            {
                OrgId = orgId,
                SMCode = "SM_DL01_001",
                SMName = "Nguyễn Văn An",
                DealerCode = "DL01",
                SMHyundaiCode = "HYU001",
                SMStatus = "CHINHTHUC",
                StartDate = now.Date.AddMonths(-6),
                EndDate = null,
                SMReason = "Đang công tác",
                SMDesc = "Tư vấn bán hàng chính thức",
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync();

        // Seed cho 2 bảng ADO.NET: MstPlants & MstPaymentTypes
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        await SeedAdoTableIfEmptyAsync(db, conn, orgId, "MstPlants", "PlantCode", "PlantName",
            [("HTC_NB", "Nhà máy Hyundai Thành Công Ninh Bình"), ("HTC_NB2", "Nhà máy Hyundai Thành Công số 2")]);
        await SeedAdoTableIfEmptyAsync(db, conn, orgId, "MstPaymentTypes", "PaymentType", "PaymentName",
            [("TT", "Thanh toán trực tiếp"), ("BL", "Bảo lãnh ngân hàng"), ("LC", "Thư tín dụng (L/C)")]);
    }

    private static async Task SeedAdoTableIfEmptyAsync(
        AppDbContext db, DbConnection conn, Guid orgId, string table, string codeCol, string nameCol, (string Code, string Name)[] seeds)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(codeCol, "^[A-Za-z0-9_]+$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(nameCol, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQL identifier.");

        await using (var chk = conn.CreateCommand())
        {
            chk.CommandText = string.Concat("SELECT COUNT(1) FROM \"", table, "\" WHERE \"OrgId\" = @orgId");
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            var count = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            if (count > 0) return;
        }
        var now = DateTime.Now;
        foreach (var (code, name) in seeds)
        {
            await using var ins = conn.CreateCommand();
            ins.CommandText = string.Concat(
                "INSERT INTO \"", table, "\" (\"OrgId\", \"", codeCol, "\", \"", nameCol,
                "\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, '1', @now, 'system', @now, 'system')");
            AddParam(ins, "@orgId", OrgParam(db, orgId));
            AddParam(ins, "@code", code);
            AddParam(ins, "@name", name);
            AddParam(ins, "@now", DateParam(db, now));
            await ins.ExecuteNonQueryAsync();
        }
    }

    public static void MapMasterWave3Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureMasterWave3SchemaAndSeedAsync(app).GetAwaiter().GetResult();

        // =========================================================================
        // 1. FrmArea.cs — Mst_Area (Areas)
        // =========================================================================
        app.MapGet("/api/mst/areas", async (AppDbContext db, ITenantContext t, string? areaCode, string? areaName, string? status) =>
        {
            var q = db.Areas.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(areaCode))
            {
                var c = EscapeLike(areaCode.Trim().ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.AreaCode, c, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(areaName))
            {
                var n = EscapeLike(areaName.Trim());
                q = q.Where(x => EF.Functions.Like(x.AreaName, n, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim();
                q = q.Where(x => x.Status == s);
            }
            var list = await q.OrderBy(x => x.Level).ThenBy(x => x.AreaCode).Take(500).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                areaCode = x.AreaCode,
                areaName = x.AreaName,
                areaRootCode = x.AreaRootCode,
                level = x.Level,
                areaBUPattern = x.AreaBUPattern,
                status = x.Status,
                x.CreatedDate,
                x.CreatedBy
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/areas/save", async (MstAreaSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;

                // Xóa trước các dòng đánh dấu DELETE
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.AreaCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu AreaCode cần xóa." });
                    }
                    var row = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == code);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy khu vực '{code}'.", areaCode = code });
                    }
                    var hasChild = await db.Areas.AnyAsync(x => x.OrgId == t.OrgId && x.AreaRootCode == code);
                    if (hasChild)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Khu vực '{code}' đang là cha của khu vực khác." });
                    }
                    db.Areas.Remove(row);
                    deleted++;
                }
                if (deleted > 0) await db.SaveChangesAsync();

                // Thêm / sửa và tự tính Level đệ quy từ AreaRootCode (hỗ trợ con đứng trước cha trong batch & cập nhật cây con khi cha đổi)
                var upserts = dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)).ToList();
                var allAreas = (await db.Areas.Where(x => x.OrgId == t.OrgId).ToListAsync())
                    .ToDictionary(x => x.AreaCode, StringComparer.OrdinalIgnoreCase);

                foreach (var r in upserts)
                {
                    var code = (r.AreaCode ?? "").Trim().ToUpperInvariant();
                    var name = (r.AreaName ?? "").Trim();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Mã khu vực và Tên khu vực không được để trống." });
                    }

                    var rootCode = string.IsNullOrWhiteSpace(r.AreaRootCode) ? null : r.AreaRootCode.Trim().ToUpperInvariant();
                    if (rootCode == code)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Khu vực '{code}' không thể là cha của chính nó." });
                    }

                    var st = CleanFlag(r.Status, "1")!;
                    if (st is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                    }

                    if (!allAreas.TryGetValue(code, out var row))
                    {
                        row = new Area
                        {
                            OrgId = t.OrgId,
                            AreaCode = code,
                            AreaName = name,
                            AreaRootCode = rootCode,
                            Level = 1,
                            AreaBUPattern = r.AreaBUPattern?.Trim(),
                            Status = st,
                            CreatedAt = now,
                            CreatedDate = now,
                            CreatedBy = actor
                        };
                        db.Areas.Add(row);
                        allAreas[code] = row;
                        added++;
                    }
                    else
                    {
                        row.AreaName = name;
                        row.AreaRootCode = rootCode;
                        if (r.AreaBUPattern is not null) row.AreaBUPattern = r.AreaBUPattern.Trim();
                        row.Status = st;
                        updated++;
                    }
                }

                // Kiểm tra cha tồn tại + tính lại Level toàn cây (chống vòng lặp)
                var memoLvl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int ResolveLevel(string key, out string? errMsg)
                {
                    errMsg = null;
                    if (memoLvl.TryGetValue(key, out var cached)) return cached;
                    if (!visiting.Add(key)) { errMsg = $"Phát hiện vòng lặp phân cấp tại khu vực '{key}'."; return 0; }
                    var node = allAreas[key];
                    int lvl = 1;
                    if (!string.IsNullOrWhiteSpace(node.AreaRootCode))
                    {
                        if (!allAreas.ContainsKey(node.AreaRootCode))
                        {
                            errMsg = $"Khu vực cha '{node.AreaRootCode}' không tồn tại.";
                            return 0;
                        }
                        var pLvl = ResolveLevel(node.AreaRootCode, out errMsg);
                        if (errMsg is not null) return 0;
                        lvl = pLvl + 1;
                    }
                    visiting.Remove(key);
                    memoLvl[key] = lvl;
                    return lvl;
                }

                foreach (var kv in allAreas)
                {
                    var lvl = ResolveLevel(kv.Key, out var errMsg);
                    if (errMsg is not null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = errMsg });
                    }
                    kv.Value.Level = lvl;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/areas/{areaCode}", async (string areaCode, MstAreaUpdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (areaCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var allAreas = (await db.Areas.Where(x => x.OrgId == t.OrgId).ToListAsync())
                    .ToDictionary(x => x.AreaCode, StringComparer.OrdinalIgnoreCase);
                if (!allAreas.TryGetValue(code, out var row))
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy khu vực '{code}'.", areaCode = code });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;

                if ((allCols && dto.AreaName is not null) || cols.Contains("AreaName"))
                {
                    var name = (dto.AreaName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên khu vực không được trống." });
                    }
                    row.AreaName = name;
                }
                if ((allCols && dto.AreaRootCode is not null) || cols.Contains("AreaRootCode"))
                {
                    var rootCode = string.IsNullOrWhiteSpace(dto.AreaRootCode) ? null : dto.AreaRootCode.Trim().ToUpperInvariant();
                    if (rootCode == code)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "Khu vực không thể là cha của chính nó." });
                    }
                    if (rootCode is not null && !allAreas.ContainsKey(rootCode))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Khu vực cha '{rootCode}' không tồn tại." });
                    }
                    row.AreaRootCode = rootCode;
                }
                if ((allCols && dto.Status is not null) || cols.Contains("Status"))
                {
                    var st = (dto.Status ?? "").Trim();
                    if (st is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                    }
                    row.Status = st;
                }
                if ((allCols && dto.AreaBUPattern is not null) || cols.Contains("AreaBUPattern"))
                    row.AreaBUPattern = dto.AreaBUPattern?.Trim();

                // Tính lại Level cho node và toàn bộ nhánh con cháu (phát hiện vòng lặp)
                var memoLvl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int ResolvePutLevel(string key, out string? errMsg)
                {
                    if (memoLvl.TryGetValue(key, out var cached)) { errMsg = null; return cached; }
                    if (!visiting.Add(key)) { errMsg = $"Phát hiện vòng lặp phân cấp tại khu vực '{key}'."; return 0; }
                    var node = allAreas[key];
                    int lvl = 1;
                    if (!string.IsNullOrWhiteSpace(node.AreaRootCode) && allAreas.ContainsKey(node.AreaRootCode))
                    {
                        var pLvl = ResolvePutLevel(node.AreaRootCode, out errMsg);
                        if (errMsg is not null) return 0;
                        lvl = pLvl + 1;
                    }
                    else
                    {
                        errMsg = null;
                    }
                    visiting.Remove(key);
                    memoLvl[key] = lvl;
                    return lvl;
                }
                foreach (var kv in allAreas)
                {
                    var lvl = ResolvePutLevel(kv.Key, out var errMsg);
                    if (errMsg is not null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = errMsg });
                    }
                    kv.Value.Level = lvl;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { areaCode = row.AreaCode, areaName = row.AreaName, areaRootCode = row.AreaRootCode, level = row.Level, status = row.Status, areaBUPattern = row.AreaBUPattern });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmMngDepartment.cs — Mst_Department (Departments)
        //    (Form gốc chỉ đọc; mở rộng thêm-cập nhật-đổi TT trên web có ghi chú GAP)
        // =========================================================================
        app.MapGet("/api/mst/departments", async (AppDbContext db, ITenantContext t, string? departmentCode, string? departmentName, string? flagActive) =>
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            var sql = "SELECT \"Id\", \"DepartmentCode\", \"DepartmentName\", \"Remark\", \"FlagActive\", \"LogLUDateTime\", \"LogLUBy\" FROM \"Departments\" WHERE \"OrgId\" = @orgId";
            AddParam(cmd, "@orgId", OrgParam(db, t.OrgId));
            if (!string.IsNullOrWhiteSpace(departmentCode))
            {
                sql += " AND UPPER(\"DepartmentCode\") LIKE @dc ESCAPE '\\'";
                AddParam(cmd, "@dc", EscapeLike(departmentCode.Trim().ToUpperInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(departmentName))
            {
                sql += " AND LOWER(COALESCE(\"DepartmentName\", '')) LIKE @dn ESCAPE '\\'";
                AddParam(cmd, "@dn", EscapeLike(departmentName.Trim().ToLowerInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                sql += " AND \"FlagActive\" = @fa";
                AddParam(cmd, "@fa", flagActive.Trim());
            }
            sql += " ORDER BY \"DepartmentCode\" ASC LIMIT 500";
            cmd.CommandText = sql;

            var items = new List<object>();
            await using var rdr = await cmd.ExecuteReaderAsync();
            int idx = 0;
            while (await rdr.ReadAsync())
            {
                items.Add(new
                {
                    index = ++idx,
                    id = rdr.GetInt64(0),
                    departmentCode = rdr.GetString(1),
                    departmentName = rdr.IsDBNull(2) ? null : rdr.GetString(2),
                    departmentDesc = rdr.IsDBNull(3) ? null : rdr.GetString(3),
                    flagActive = rdr.IsDBNull(4) ? "1" : rdr.GetString(4),
                    logLUDateTime = ReadNullableDate(rdr, 5),
                    logLUBy = rdr.IsDBNull(6) ? null : rdr.GetString(6)
                });
            }
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/departments", async (MstDepartmentSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.DepartmentCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Cần nhập Mã phòng ban (DepartmentCode)." });
            var fa = CleanFlag(dto.FlagActive, "1")!;
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstDepartmentNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var dup = await db.Departments.AnyAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == code);
            if (dup)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDepartmentExist", message = $"Phòng ban '{code}' đã tồn tại." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var name = dto.DepartmentName?.Trim();
            var desc = (dto.DepartmentDesc ?? dto.Remark)?.Trim();

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO \"Departments\" (\"OrgId\", \"DepartmentCode\", \"DepartmentName\", \"Remark\", \"FlagActive\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @remark, @fa, @now, @actor)";
                    AddParam(ins, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(ins, "@code", code);
                    AddParam(ins, "@name", name);
                    AddParam(ins, "@remark", desc);
                    AddParam(ins, "@fa", fa);
                    AddParam(ins, "@now", DateParam(db, now));
                    AddParam(ins, "@actor", actor);
                    await ins.ExecuteNonQueryAsync();
                }
                long newId = 0;
                await using (var sel = conn.CreateCommand())
                {
                    sel.Transaction = tx;
                    sel.CommandText = "SELECT \"Id\" FROM \"Departments\" WHERE \"OrgId\" = @orgId AND \"DepartmentCode\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    var scalar = await sel.ExecuteScalarAsync();
                    if (scalar is not null && scalar is not DBNull) newId = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
                }
                await tx.CommitAsync();
                return Results.Ok(new { id = newId, departmentCode = code, departmentName = name, departmentDesc = desc, flagActive = fa, logLUDateTime = now, logLUBy = actor, updated = false });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/departments/{code}", async (string code, MstDepartmentSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            long rowId = 0;
            string? curName = null, curRemark = null, curFlag = "1";
            await using (var sel = conn.CreateCommand())
            {
                sel.CommandText = "SELECT \"Id\", \"DepartmentName\", \"Remark\", \"FlagActive\" FROM \"Departments\" WHERE \"OrgId\" = @orgId AND \"DepartmentCode\" = @code";
                AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                AddParam(sel, "@code", c);
                await using var rdr = await sel.ExecuteReaderAsync();
                if (!await rdr.ReadAsync())
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDepartmentNotFound", message = $"Không tìm thấy phòng ban '{c}'." });
                rowId = rdr.GetInt64(0);
                curName = rdr.IsDBNull(1) ? null : rdr.GetString(1);
                curRemark = rdr.IsDBNull(2) ? null : rdr.GetString(2);
                curFlag = rdr.IsDBNull(3) ? "1" : rdr.GetString(3);
            }

            var newName = dto.DepartmentName is null ? curName : dto.DepartmentName.Trim();
            var descInput = dto.DepartmentDesc ?? dto.Remark;
            var newRemark = descInput is null ? curRemark : descInput.Trim();
            var newFlag = curFlag;
            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstDepartmentNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                newFlag = fa;
            }
            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE \"Departments\" SET \"DepartmentName\" = @name, \"Remark\" = @remark, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"DepartmentCode\" = @code";
            AddParam(upd, "@name", newName);
            AddParam(upd, "@remark", newRemark);
            AddParam(upd, "@fa", newFlag);
            AddParam(upd, "@now", DateParam(db, now));
            AddParam(upd, "@actor", actor);
            AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
            AddParam(upd, "@code", c);
            await upd.ExecuteNonQueryAsync();
            return Results.Ok(new { id = rowId, departmentCode = c, departmentName = newName, departmentDesc = newRemark, flagActive = newFlag, logLUDateTime = now, logLUBy = actor });
        }).RequireAuthorization();

        app.MapPost("/api/mst/departments/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            string? curFlag = null;
            await using (var sel = conn.CreateCommand())
            {
                sel.CommandText = "SELECT \"FlagActive\" FROM \"Departments\" WHERE \"OrgId\" = @orgId AND \"DepartmentCode\" = @code";
                AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                AddParam(sel, "@code", c);
                var scalar = await sel.ExecuteScalarAsync();
                if (scalar is null || scalar is DBNull)
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDepartmentNotFound", message = $"Không tìm thấy phòng ban '{c}'." });
                curFlag = Convert.ToString(scalar, CultureInfo.InvariantCulture);
            }
            var newFlag = curFlag == "1" ? "0" : "1";
            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE \"Departments\" SET \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"DepartmentCode\" = @code";
            AddParam(upd, "@fa", newFlag);
            AddParam(upd, "@now", DateParam(db, now));
            AddParam(upd, "@actor", actor);
            AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
            AddParam(upd, "@code", c);
            await upd.ExecuteNonQueryAsync();
            return Results.Ok(new { departmentCode = c, flagActive = newFlag, logLUDateTime = now, logLUBy = actor });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmPlant.cs — Mst_Plant (MstPlants)
        // =========================================================================
        app.MapGet("/api/mst/plants", async (AppDbContext db, ITenantContext t, string? plantCode, string? plantName, string? flagActive) =>
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            var sql = "SELECT \"Id\", \"PlantCode\", \"PlantName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstPlants\" WHERE \"OrgId\" = @orgId";
            AddParam(cmd, "@orgId", OrgParam(db, t.OrgId));
            if (!string.IsNullOrWhiteSpace(plantCode))
            {
                sql += " AND UPPER(\"PlantCode\") LIKE @pc ESCAPE '\\'";
                AddParam(cmd, "@pc", EscapeLike(plantCode.Trim().ToUpperInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(plantName))
            {
                sql += " AND LOWER(COALESCE(\"PlantName\", '')) LIKE @pn ESCAPE '\\'";
                AddParam(cmd, "@pn", EscapeLike(plantName.Trim().ToLowerInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                sql += " AND \"FlagActive\" = @fa";
                AddParam(cmd, "@fa", flagActive.Trim());
            }
            sql += " ORDER BY \"PlantCode\" ASC LIMIT 500";
            cmd.CommandText = sql;

            var items = new List<object>();
            await using var rdr = await cmd.ExecuteReaderAsync();
            int idx = 0;
            while (await rdr.ReadAsync())
            {
                items.Add(new
                {
                    index = ++idx,
                    id = rdr.GetInt64(0),
                    plantCode = rdr.GetString(1),
                    plantName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                    flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                    createdDate = ReadNullableDate(rdr, 4),
                    createdBy = rdr.IsDBNull(5) ? null : rdr.GetString(5),
                    logLUDateTime = ReadNullableDate(rdr, 6),
                    logLUBy = rdr.IsDBNull(7) ? null : rdr.GetString(7)
                });
            }
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/plants/save", async (MstPlantSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows)
                {
                    var code = (r.PlantCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Mã nhà máy (PlantCode) không được để trống." });
                    }

                    if (string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        await using var delCmd = conn.CreateCommand();
                        delCmd.Transaction = tx;
                        delCmd.CommandText = "DELETE FROM \"MstPlants\" WHERE \"OrgId\" = @orgId AND \"PlantCode\" = @code";
                        AddParam(delCmd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(delCmd, "@code", code);
                        var aff = await delCmd.ExecuteNonQueryAsync();
                        if (aff == 0)
                        {
                            await tx.RollbackAsync();
                            return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy PlantCode '{code}'.", plantCode = code });
                        }
                        deleted++;
                        continue;
                    }

                    var name = (r.PlantName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = $"Tên nhà máy của '{code}' không được để trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = conn.CreateCommand())
                    {
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstPlants\" WHERE \"OrgId\" = @orgId AND \"PlantCode\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }

                    if (!exists)
                    {
                        await using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO \"MstPlants\" (\"OrgId\", \"PlantCode\", \"PlantName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor, @now, @actor)";
                        AddParam(ins, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(ins, "@code", code);
                        AddParam(ins, "@name", name);
                        AddParam(ins, "@fa", fa);
                        AddParam(ins, "@now", DateParam(db, now));
                        AddParam(ins, "@actor", actor);
                        await ins.ExecuteNonQueryAsync();
                        added++;
                    }
                    else
                    {
                        await using var upd = conn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE \"MstPlants\" SET \"PlantName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"PlantCode\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                }
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/plants/{plantCode}", async (string plantCode, MstPlantUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (plantCode ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            string? curName = null, curFlag = "1";
            await using (var sel = conn.CreateCommand())
            {
                sel.CommandText = "SELECT \"PlantName\", \"FlagActive\" FROM \"MstPlants\" WHERE \"OrgId\" = @orgId AND \"PlantCode\" = @code";
                AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                AddParam(sel, "@code", code);
                await using var rdr = await sel.ExecuteReaderAsync();
                if (!await rdr.ReadAsync())
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy PlantCode '{code}'.", plantCode = code });
                curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
            }

            var newName = dto.PlantName is null ? curName : dto.PlantName.Trim();
            if (string.IsNullOrWhiteSpace(newName))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "PlantName không được để trống." });
            var newFlag = dto.FlagActive is null ? curFlag : dto.FlagActive.Trim();
            if (newFlag is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE \"MstPlants\" SET \"PlantName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"PlantCode\" = @code";
            AddParam(upd, "@name", newName);
            AddParam(upd, "@fa", newFlag);
            AddParam(upd, "@now", DateParam(db, now));
            AddParam(upd, "@actor", actor);
            AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
            AddParam(upd, "@code", code);
            await upd.ExecuteNonQueryAsync();
            return Results.Ok(new { plantCode = code, plantName = newName, flagActive = newFlag });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmPortType.cs — Mst_PortType (PortTypeMsts)
        // =========================================================================
        app.MapGet("/api/mst/port-types", async (AppDbContext db, ITenantContext t, string? portType, string? portTypeName, string? status) =>
        {
            var q = db.PortTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(portType))
            {
                var c = EscapeLike(portType.Trim().ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.PortType, c, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(portTypeName))
            {
                var n = EscapeLike(portTypeName.Trim());
                q = q.Where(x => x.PortTypeName != null && EF.Functions.Like(x.PortTypeName, n, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim();
                q = q.Where(x => x.Status == s);
            }
            var list = await q.OrderBy(x => x.PortType).Take(500).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                portType = x.PortType,
                portTypeName = x.PortTypeName,
                status = x.Status,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/port-types/save", async (MstPortTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows)
                {
                    var code = (r.PortType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Mã loại cảng (PortType) không được để trống." });
                    }

                    if (string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        var rowDel = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == code);
                        if (rowDel is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPortNotFound", message = $"Không tìm thấy loại cảng '{code}'." });
                        }
                        var usedByPort = await db.MstPorts.AnyAsync(p => p.OrgId == t.OrgId && p.PortType == code);
                        if (usedByPort)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Loại cảng '{code}' đang được tham chiếu tại danh mục cảng." });
                        }
                        db.PortTypeMsts.Remove(rowDel);
                        deleted++;
                        continue;
                    }

                    var name = (r.PortTypeName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = $"Tên loại cảng của '{code}' không được để trống." });
                    }
                    var st = CleanFlag(r.Status, "1")!;
                    if (st is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                    }

                    var row = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == code);
                    if (row is null)
                    {
                        row = new PortTypeMst
                        {
                            OrgId = t.OrgId,
                            PortType = code,
                            PortTypeName = name,
                            Status = st,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.PortTypeMsts.Add(row);
                        added++;
                    }
                    else
                    {
                        row.PortTypeName = name;
                        row.Status = st;
                        row.LogLUDateTime = now;
                        row.LogLUBy = actor;
                        updated++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/port-types/{portType}", async (string portType, MstPortTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (portType ?? "").Trim().ToUpperInvariant();
            var row = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == code);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPortNotFound", message = $"Không tìm thấy loại cảng '{code}'." });

            if (dto.PortTypeName is not null)
            {
                var name = dto.PortTypeName.Trim();
                if (name.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "PortTypeName không được trống." });
                row.PortTypeName = name;
            }
            if (dto.Status is not null)
            {
                var st = dto.Status.Trim();
                if (st is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                row.Status = st;
            }
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { portType = row.PortType, portTypeName = row.PortTypeName, status = row.Status });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmPaymentType.cs — Mst_PaymentType (MstPaymentTypes)
        // =========================================================================
        app.MapGet("/api/mst/payment-types", async (AppDbContext db, ITenantContext t, string? paymentType, string? paymentName, string? flagActive) =>
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            var sql = "SELECT \"Id\", \"PaymentType\", \"PaymentName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstPaymentTypes\" WHERE \"OrgId\" = @orgId";
            AddParam(cmd, "@orgId", OrgParam(db, t.OrgId));
            if (!string.IsNullOrWhiteSpace(paymentType))
            {
                sql += " AND UPPER(\"PaymentType\") LIKE @pt ESCAPE '\\'";
                AddParam(cmd, "@pt", EscapeLike(paymentType.Trim().ToUpperInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(paymentName))
            {
                sql += " AND LOWER(COALESCE(\"PaymentName\", '')) LIKE @pn ESCAPE '\\'";
                AddParam(cmd, "@pn", EscapeLike(paymentName.Trim().ToLowerInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                sql += " AND \"FlagActive\" = @fa";
                AddParam(cmd, "@fa", flagActive.Trim());
            }
            sql += " ORDER BY \"PaymentType\" ASC LIMIT 500";
            cmd.CommandText = sql;

            var items = new List<object>();
            await using var rdr = await cmd.ExecuteReaderAsync();
            int idx = 0;
            while (await rdr.ReadAsync())
            {
                items.Add(new
                {
                    index = ++idx,
                    id = rdr.GetInt64(0),
                    paymentType = rdr.GetString(1),
                    paymentName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                    flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                    createdDate = ReadNullableDate(rdr, 4),
                    createdBy = rdr.IsDBNull(5) ? null : rdr.GetString(5),
                    logLUDateTime = ReadNullableDate(rdr, 6),
                    logLUBy = rdr.IsDBNull(7) ? null : rdr.GetString(7)
                });
            }
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/payment-types/save", async (MstPaymentTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows)
                {
                    var code = (r.PaymentType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", message = "Mã loại thanh toán (PaymentType) không được để trống." });
                    }

                    if (string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        await using var delCmd = conn.CreateCommand();
                        delCmd.Transaction = tx;
                        delCmd.CommandText = "DELETE FROM \"MstPaymentTypes\" WHERE \"OrgId\" = @orgId AND \"PaymentType\" = @code";
                        AddParam(delCmd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(delCmd, "@code", code);
                        var aff = await delCmd.ExecuteNonQueryAsync();
                        if (aff == 0)
                        {
                            await tx.RollbackAsync();
                            return Results.NotFound(new { error = "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", message = $"Không tìm thấy loại thanh toán '{code}'." });
                        }
                        deleted++;
                        continue;
                    }

                    var name = (r.PaymentName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = $"Tên loại thanh toán của '{code}' không được để trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = conn.CreateCommand())
                    {
                        chk.Transaction = tx;
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstPaymentTypes\" WHERE \"OrgId\" = @orgId AND \"PaymentType\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }

                    if (!exists)
                    {
                        await using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO \"MstPaymentTypes\" (\"OrgId\", \"PaymentType\", \"PaymentName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor, @now, @actor)";
                        AddParam(ins, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(ins, "@code", code);
                        AddParam(ins, "@name", name);
                        AddParam(ins, "@fa", fa);
                        AddParam(ins, "@now", DateParam(db, now));
                        AddParam(ins, "@actor", actor);
                        await ins.ExecuteNonQueryAsync();
                        added++;
                    }
                    else
                    {
                        await using var upd = conn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE \"MstPaymentTypes\" SET \"PaymentName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"PaymentType\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                }
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/payment-types/{paymentType}", async (string paymentType, MstPaymentTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (paymentType ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            string? curName = null, curFlag = "1";
            await using (var sel = conn.CreateCommand())
            {
                sel.CommandText = "SELECT \"PaymentName\", \"FlagActive\" FROM \"MstPaymentTypes\" WHERE \"OrgId\" = @orgId AND \"PaymentType\" = @code";
                AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                AddParam(sel, "@code", code);
                await using var rdr = await sel.ExecuteReaderAsync();
                if (!await rdr.ReadAsync())
                    return Results.NotFound(new { error = "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", message = $"Không tìm thấy loại thanh toán '{code}'." });
                curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
            }

            var newName = dto.PaymentName is null ? curName : dto.PaymentName.Trim();
            if (string.IsNullOrWhiteSpace(newName))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "PaymentName không được để trống." });
            var newFlag = dto.FlagActive is null ? curFlag : dto.FlagActive.Trim();
            if (newFlag is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE \"MstPaymentTypes\" SET \"PaymentName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"PaymentType\" = @code";
            AddParam(upd, "@name", newName);
            AddParam(upd, "@fa", newFlag);
            AddParam(upd, "@now", DateParam(db, now));
            AddParam(upd, "@actor", actor);
            AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
            AddParam(upd, "@code", code);
            await upd.ExecuteNonQueryAsync();
            return Results.Ok(new { paymentType = code, paymentName = newName, flagActive = newFlag });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmSalesOrderType.cs — Mst_SoType (SalesOrderTypeMsts)
        // =========================================================================
        app.MapGet("/api/mst/salesorder-types", async (AppDbContext db, ITenantContext t, string? soType, string? soTypeName, string? status) =>
        {
            var q = db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soType))
            {
                var c = EscapeLike(soType.Trim().ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.SOType, c, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(soTypeName))
            {
                var n = EscapeLike(soTypeName.Trim());
                q = q.Where(x => x.SOTypeName != null && EF.Functions.Like(x.SOTypeName, n, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim();
                q = q.Where(x => x.Status == s);
            }
            var list = await q.OrderBy(x => x.SOType).Take(500).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                soType = x.SOType,
                soTypeName = x.SOTypeName,
                status = x.Status,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/salesorder-types/save", async (MstSoTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows)
                {
                    var code = (r.SOType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Mã loại đơn bán (SOType) không được để trống." });
                    }

                    if (string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        var rowDel = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == code);
                        if (rowDel is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSOTypeNotFound", message = $"Không tìm thấy loại đơn bán '{code}'." });
                        }
                        db.SalesOrderTypeMsts.Remove(rowDel);
                        deleted++;
                        continue;
                    }

                    var name = (r.SOTypeName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = $"Tên loại đơn bán của '{code}' không được để trống." });
                    }
                    var st = CleanFlag(r.Status, "1")!;
                    if (st is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                    }

                    var row = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == code);
                    if (row is null)
                    {
                        row = new SalesOrderTypeMst
                        {
                            OrgId = t.OrgId,
                            SOType = code,
                            SOTypeName = name,
                            Status = st,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.SalesOrderTypeMsts.Add(row);
                        added++;
                    }
                    else
                    {
                        row.SOTypeName = name;
                        row.Status = st;
                        row.LogLUDateTime = now;
                        row.LogLUBy = actor;
                        updated++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/salesorder-types/{soType}", async (string soType, MstSoTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (soType ?? "").Trim().ToUpperInvariant();
            var row = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == code);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSOTypeNotFound", message = $"Không tìm thấy loại đơn bán '{code}'." });

            if (dto.SOTypeName is not null)
            {
                var name = dto.SOTypeName.Trim();
                if (name.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "SOTypeName không được trống." });
                row.SOTypeName = name;
            }
            if (dto.Status is not null)
            {
                var st = dto.Status.Trim();
                if (st is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0 hoặc 1." });
                row.Status = st;
            }
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { soType = row.SOType, soTypeName = row.SOTypeName, status = row.Status });
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmSalesType.cs — Mst_DSalesType (MstDealerSalesTypes)
        // =========================================================================
        app.MapGet("/api/mst/salestypes/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var groupTypes = await db.DealerSalesGroupTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.SalesGroupType)
                .Select(x => new { salesGroupType = x.SalesGroupType, salesGroupTypeName = x.SalesGroupTypeName })
                .ToListAsync();
            return Results.Ok(new { groupTypes });
        }).RequireAuthorization();

        app.MapGet("/api/mst/salestypes", async (AppDbContext db, ITenantContext t, string? salesGroupType, string? salesType, string? flagActive) =>
        {
            var q = db.MstDealerSalesTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(salesGroupType))
            {
                var g = salesGroupType.Trim().ToUpperInvariant();
                q = q.Where(x => x.SalesGroupType == g);
            }
            if (!string.IsNullOrWhiteSpace(salesType))
            {
                var s = EscapeLike(salesType.Trim().ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.SalesType, s, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            var list = await q.OrderBy(x => x.SalesGroupType).ThenBy(x => x.SalesType).Take(500).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                salesGroupType = x.SalesGroupType,
                salesType = x.SalesType,
                salesTypeName = x.SalesTypeName,
                salesTypeNameVN = x.SalesTypeNameVN,
                salesTypeDes = x.SalesTypeDes,
                salesTypeDesVN = x.SalesTypeDesVN,
                flagActive = x.FlagActive,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/salestypes/save", async (MstSalesTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var activeGroups = (await db.DealerSalesGroupTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => x.SalesGroupType)
                .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in dto.Rows)
                {
                    var code = (r.SalesType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Mã loại bán (SalesType) không được để trống." });
                    }
                    if (!seenCodes.Add(code))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_SalesTypeFound", message = $"Trùng mã loại bán '{code}' trong cùng batch." });
                    }

                    if (string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        var rowDel = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == code);
                        if (rowDel is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.NotFound(new { error = "ErrHTC.CommonAppData_SalesTypeNotFound", message = $"Không tìm thấy loại bán '{code}'." });
                        }
                        db.MstDealerSalesTypes.Remove(rowDel);
                        deleted++;
                        continue;
                    }

                    var grp = (r.SalesGroupType ?? "").Trim().ToUpperInvariant();
                    var name = (r.SalesTypeName ?? "").Trim();
                    var nameVn = (r.SalesTypeNameVN ?? "").Trim();
                    if (grp.Length == 0 || name.Length == 0 || nameVn.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = $"SalesGroupType, SalesTypeName, SalesTypeNameVN của '{code}' không được để trống." });
                    }
                    if (!activeGroups.Contains(grp))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Nhóm loại bán '{grp}' không tồn tại hoặc không hoạt động." });
                    }

                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    var row = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == code);
                    if (string.Equals(r.Action, "NEW", StringComparison.OrdinalIgnoreCase) && row is not null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_SalesTypeFound", message = $"Mã loại bán '{code}' đã tồn tại." });
                    }

                    if (row is null)
                    {
                        row = new MstDealerSalesType
                        {
                            OrgId = t.OrgId,
                            SalesType = code,
                            SalesGroupType = grp,
                            SalesTypeName = name,
                            SalesTypeNameVN = nameVn,
                            SalesTypeDes = r.SalesTypeDes?.Trim(),
                            SalesTypeDesVN = r.SalesTypeDesVN?.Trim(),
                            FlagActive = fa,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.MstDealerSalesTypes.Add(row);
                        added++;
                    }
                    else
                    {
                        row.SalesGroupType = grp;
                        row.SalesTypeName = name;
                        row.SalesTypeNameVN = nameVn;
                        if (r.SalesTypeDes is not null) row.SalesTypeDes = r.SalesTypeDes.Trim();
                        if (r.SalesTypeDesVN is not null) row.SalesTypeDesVN = r.SalesTypeDesVN.Trim();
                        row.FlagActive = fa;
                        row.LogLUDateTime = now;
                        row.LogLUBy = actor;
                        updated++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/salestypes/{salesType}", async (string salesType, MstSalesTypeRowDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (salesType ?? "").Trim().ToUpperInvariant();
            var row = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == code);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_SalesTypeNotFound", message = $"Không tìm thấy loại bán '{code}'." });

            if (dto.SalesGroupType is not null)
            {
                var grp = dto.SalesGroupType.Trim().ToUpperInvariant();
                if (grp.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "SalesGroupType không được trống." });
                var grpValid = await db.DealerSalesGroupTypes.AnyAsync(x => x.OrgId == t.OrgId && x.SalesGroupType == grp && x.FlagActive == "1");
                if (!grpValid)
                    return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Nhóm loại bán '{grp}' không tồn tại hoặc không hoạt động." });
                row.SalesGroupType = grp;
            }
            if (dto.SalesTypeName is not null)
            {
                var name = dto.SalesTypeName.Trim();
                if (name.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "SalesTypeName không được trống." });
                row.SalesTypeName = name;
            }
            if (dto.SalesTypeNameVN is not null)
            {
                var nameVn = dto.SalesTypeNameVN.Trim();
                if (nameVn.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "SalesTypeNameVN không được trống." });
                row.SalesTypeNameVN = nameVn;
            }
            if (dto.SalesTypeDes is not null) row.SalesTypeDes = dto.SalesTypeDes.Trim();
            if (dto.SalesTypeDesVN is not null) row.SalesTypeDesVN = dto.SalesTypeDesVN.Trim();
            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                row.FlagActive = fa;
            }
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { salesType = row.SalesType, salesGroupType = row.SalesGroupType, salesTypeName = row.SalesTypeName, salesTypeNameVN = row.SalesTypeNameVN, flagActive = row.FlagActive });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmMstMapVinConsessionaryProgram.cs — Mst_Quota (Quotas)
        // =========================================================================
        app.MapGet("/api/mst/mapvin-consessionary/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.Status == "1"))
                .OrderBy(x => x.DealerCode)
                .Select(x => new { dealerCode = x.DealerCode, dealerName = x.DealerName })
                .ToListAsync();
            var models = await db.Masters
                .Where(x => x.OrgId == t.OrgId && x.Category == "Model" && x.Status == "1")
                .OrderBy(x => x.Code)
                .Select(x => new { modelCode = x.Code, modelName = x.Name })
                .ToListAsync();
            var specs = await db.CarSpecs
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.SpecCode)
                .Select(x => new { specCode = x.SpecCode, modelCode = x.ModelCode, specDesc = x.SpecDesc })
                .ToListAsync();
            return Results.Ok(new { dealers, models, specs });
        }).RequireAuthorization();

        app.MapGet("/api/mst/mapvin-consessionary", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? quotaCode, string? dateApplyFrom, string? dateApplyTo, string? endDate, string? flagActive) =>
        {
            var q = db.Quotas.Where(x => x.OrgId == t.OrgId && x.QuotaCode != null && x.QuotaCode != "");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(quotaCode))
            {
                var qc = EscapeLike(quotaCode.Trim().ToUpperInvariant());
                q = q.Where(x => x.QuotaCode != null && EF.Functions.Like(x.QuotaCode, qc, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            var dFrom = ParseFlexibleDate(dateApplyFrom);
            if (dFrom is not null) q = q.Where(x => x.SOApprDateFrom != null && x.SOApprDateFrom >= dFrom.Value.Date);
            var dTo = ParseFlexibleDate(dateApplyTo);
            if (dTo is not null) q = q.Where(x => x.SOApprDateToInit != null && x.SOApprDateToInit <= dTo.Value.Date.AddDays(1).AddSeconds(-1));
            var dEnd = ParseFlexibleDate(endDate);
            if (dEnd is not null) q = q.Where(x => x.SOApprDateTo != null && x.SOApprDateTo.Value.Date == dEnd.Value.Date);

            var rows = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.QuotaCode).Take(500).AsNoTracking().ToListAsync();
            var dealerMap = (await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var modelMap = (await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "Model").Select(x => new { x.Code, x.Name }).ToListAsync())
                .GroupBy(x => x.Code).ToDictionary(g => g.Key, g => g.First().Name);
            var specMap = (await db.CarSpecs.Where(x => x.OrgId == t.OrgId).Select(x => new { x.SpecCode, x.SpecDesc }).ToListAsync())
                .GroupBy(x => x.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var items = rows.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                quotaCode = x.QuotaCode,
                quotaName = x.QuotaName,
                dealerCode = x.DealerCode,
                dealerName = dealerMap.TryGetValue(x.DealerCode, out var dn) ? dn : null,
                soApprDateFrom = x.SOApprDateFrom,
                soApprDateToInit = x.SOApprDateToInit,
                soApprDateTo = x.SOApprDateTo,
                modelCondition = x.ModelCondition,
                modelNameCondition = x.ModelCondition != null && modelMap.TryGetValue(x.ModelCondition, out var mc) ? mc : null,
                specCondition = x.SpecCodeCondition,
                specDescCondition = x.SpecCodeCondition != null && specMap.TryGetValue(x.SpecCodeCondition, out var sc) ? sc : null,
                qtyCondition = x.QtyCondition,
                modelPromotion = x.ModelPromotion,
                modelNamePromotion = x.ModelPromotion != null && modelMap.TryGetValue(x.ModelPromotion, out var mp) ? mp : null,
                specPromotion = x.SpecCodePromotion,
                specDescPromotion = x.SpecCodePromotion != null && specMap.TryGetValue(x.SpecCodePromotion, out var sp) ? sp : null,
                qtyPromotion = x.QtyPromotion,
                flagActive = x.FlagActive,
                logLUDateTime = x.LogLUDateTime,
                logLUBy = x.LogLUBy
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/mapvin-consessionary/add-multi", async (MstQuotaBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_QuotaTblNotFound", message = "Không có dữ liệu chương trình để thêm." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var today = now.Date;

            var dealers = (await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerCode, x.FlagActive, x.Status }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "Model" && x.Status == "1").Select(x => x.Code).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(x => x.OrgId == t.OrgId).Select(x => new { x.SpecCode, x.ModelCode }).ToListAsync())
                .GroupBy(x => x.SpecCode).ToDictionary(g => g.Key, g => g.First().ModelCode, StringComparer.OrdinalIgnoreCase);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0;
                var existingQuotas = await db.Quotas
                    .Where(x => x.OrgId == t.OrgId && x.QuotaCode != null && x.QuotaCode != "")
                    .AsNoTracking().ToListAsync();
                var pendingAdded = new List<Quota>();
                var versionCode = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

                foreach (var r in dto.Rows)
                {
                    var qc = (r.QuotaCode ?? "").Trim().ToUpperInvariant();
                    var dc = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                    var mc = (r.ModelCondition ?? "").Trim().ToUpperInvariant();
                    var sc = (r.SpecCondition ?? "").Trim().ToUpperInvariant();
                    var mp = (r.ModelPromotion ?? "").Trim().ToUpperInvariant();
                    var sp = (r.SpecPromotion ?? "").Trim().ToUpperInvariant();

                    if (qc.Length == 0 || dc.Length == 0 || mc.Length == 0 || sc.Length == 0 || mp.Length == 0 || sp.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidValue", message = "Thiếu QuotaCode / DealerCode / Model / Spec bắt buộc." });
                    }

                    if (!dealers.TryGetValue(dc, out var dlr))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Đại lý '{dc}' không tồn tại." });
                    }
                    if (dlr.FlagActive != "1" && dlr.Status != "1")
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerClosed", message = $"Đại lý '{dc}' đã ngừng hoạt động." });
                    }

                    if ((models.Count > 0 && !models.Contains(mc)) || (models.Count > 0 && !models.Contains(mp)))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidModel", message = $"Model điều kiện '{mc}' hoặc ưu đãi '{mp}' không tồn tại." });
                    }
                    if ((specs.Count > 0 && !specs.ContainsKey(sc)) || (specs.Count > 0 && !specs.ContainsKey(sp)))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSpecCode", message = $"Spec điều kiện '{sc}' hoặc ưu đãi '{sp}' không tồn tại." });
                    }
                    if (string.Equals(sc, sp, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSpecCode", message = "Spec điều kiện và Spec ưu đãi không được trùng nhau." });
                    }

                    if (r.QtyCondition != 1m || r.QtyPromotion <= 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidValue", message = "Số lượng điều kiện bắt buộc = 1 và Số lượng ưu đãi phải > 0." });
                    }

                    var dFrom = r.SOApprDateFrom ?? ParseFlexibleDate(r.SOApprDateFromText);
                    var dTo = r.SOApprDateTo ?? ParseFlexibleDate(r.SOApprDateToText);
                    if (dFrom is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSOApprDateFrom", message = $"Ngày duyệt ĐH từ của '{qc}' không hợp lệ." });
                    }
                    if (dTo is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSOApprDateTo", message = $"Ngày duyệt ĐH đến của '{qc}' không hợp lệ." });
                    }
                    if (dTo.Value.Date < dFrom.Value.Date)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSOApprDateToAfterSOApprDateFrom", message = $"Ngày duyệt ĐH đến phải >= Ngày từ của '{qc}'." });
                    }
                    if (dFrom.Value.Date <= today)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidSOApprDateFromAfterSysDate", message = $"Ngày duyệt ĐH từ của '{qc}' phải sau ngày hiện tại." });
                    }

                    var dup = existingQuotas.Any(x => string.Equals(x.DealerCode, dc, StringComparison.OrdinalIgnoreCase) && string.Equals(x.QuotaCode, qc, StringComparison.OrdinalIgnoreCase))
                        || pendingAdded.Any(x => string.Equals(x.DealerCode, dc, StringComparison.OrdinalIgnoreCase) && string.Equals(x.QuotaCode, qc, StringComparison.OrdinalIgnoreCase));
                    if (dup)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_QuotaExist", message = $"Chương trình '{qc}' cho đại lý '{dc}' đã tồn tại." });
                    }

                    var fDate = dFrom.Value.Date;
                    var tDate = dTo.Value.Date;
                    bool overlap = existingQuotas.Concat(pendingAdded).Any(x =>
                        x.FlagActive == "1"
                        && string.Equals(x.DealerCode, dc, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.SpecCodeCondition, sc, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.SpecCodePromotion, sp, StringComparison.OrdinalIgnoreCase)
                        && x.SOApprDateFrom is not null && x.SOApprDateTo is not null
                        && fDate <= x.SOApprDateTo.Value.Date && x.SOApprDateFrom.Value.Date <= tDate);
                    if (overlap)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.mycheck_MstQuota_DateAndSpecCodeCondition_InvalidSOApprDateFromOrSOApprDateTo", message = $"Khoảng ngày hiệu lực của '{qc}' bị trùng lặp với chương trình khác cùng cặp Spec." });
                    }

                    var qRow = new Quota
                    {
                        OrgId = t.OrgId,
                        DealerCode = dc,
                        QuotaCode = qc,
                        QuotaName = r.QuotaName?.Trim(),
                        ModelCondition = mc,
                        SpecCodeCondition = sc,
                        QtyCondition = r.QtyCondition,
                        ModelPromotion = mp,
                        SpecCodePromotion = sp,
                        QtyPromotion = r.QtyPromotion,
                        SOApprDateFrom = fDate,
                        SOApprDateToInit = tDate,
                        SOApprDateTo = tDate,
                        FlagActive = CleanFlag(r.FlagActive, "1")!,
                        LogLUDateTime = now,
                        LogLUBy = actor,
                        ModelCode = "",
                        Period = "",
                        UpdatedAt = now
                    };
                    db.Quotas.Add(qRow);
                    pendingAdded.Add(qRow);

                    var mng = db.MngQuotas.Local.FirstOrDefault(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.SpecCode == sp)
                        ?? await db.MngQuotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.SpecCode == sp);
                    if (mng is null)
                    {
                        mng = new MngQuota
                        {
                            OrgId = t.OrgId,
                            DealerCode = dc,
                            SpecCode = sp,
                            QtyQuota = 0m,
                            FlagActive = "1",
                            UpdateDTime = now,
                            UpdateBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.MngQuotas.Add(mng);
                    }
                    db.MngQuotaHiss.Add(new MngQuotaHis
                    {
                        OrgId = t.OrgId,
                        VesionCode = versionCode,
                        DealerCode = dc,
                        SpecCode = sp,
                        QtyQuota = mng.QtyQuota,
                        FlagActive = "1",
                        FunctionName = "Mst_Quota_AddMultiX",
                        UpdateDTime = now,
                        UpdateBy = actor,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                    added++;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, message = "Import chương trình thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/mst/mapvin-consessionary/upd-multi", async (MstQuotaUpdBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_UpdMulti_Input_QuotaTblNotFound", message = "Không có dòng cần cập nhật." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int updated = 0;
                foreach (var r in dto.Rows)
                {
                    var dc = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                    var qc = (r.QuotaCode ?? "").Trim().ToUpperInvariant();
                    var row = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.QuotaCode == qc);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.Mst_Quota_CheckDB_QuotaNotFound", message = $"Không tìm thấy chương trình '{qc}' của đại lý '{dc}'." });
                    }
                    if (row.FlagActive != "1")
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_FlagActiveNotMatched", message = $"Chương trình '{qc}' đã khóa (FlagActive != 1), không thể cập nhật." });
                    }

                    if (r.QtyPromotion is not null)
                    {
                        if (r.QtyPromotion.Value <= 0)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidValue", message = "Số lượng ưu đãi phải > 0." });
                        }
                        row.QtyPromotion = r.QtyPromotion.Value;
                    }
                    if (r.SOApprDateTo is not null)
                    {
                        var newTo = r.SOApprDateTo.Value.Date;
                        if ((row.SOApprDateFrom is not null && newTo < row.SOApprDateFrom.Value.Date)
                            || (row.SOApprDateToInit is not null && newTo > row.SOApprDateToInit.Value.Date)
                            || (row.SOApprDateTo is not null && newTo >= row.SOApprDateTo.Value.Date))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_UpdMulti_Input_InvalidSOApprDateTo", message = "Ngày kết thúc mới phải >= ngày bắt đầu, <= ngày kết thúc ban đầu và nhỏ hơn ngày kết thúc hiện tại." });
                        }
                        row.SOApprDateTo = newTo;
                    }
                    if (r.QuotaName is not null) row.QuotaName = r.QuotaName.Trim();
                    if (r.FlagActive is not null)
                    {
                        var fa = r.FlagActive.Trim();
                        if (fa is not ("0" or "1"))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0 hoặc 1." });
                        }
                        row.FlagActive = fa;
                    }
                    if (row.FlagActive == "1" && row.SOApprDateFrom is not null && row.SOApprDateTo is not null)
                    {
                        var fDate = row.SOApprDateFrom.Value.Date;
                        var tDate = row.SOApprDateTo.Value.Date;
                        var overlap = await db.Quotas.AnyAsync(x =>
                            x.OrgId == t.OrgId && x.FlagActive == "1"
                            && x.DealerCode == row.DealerCode
                            && x.QuotaCode != row.QuotaCode
                            && x.SpecCodeCondition == row.SpecCodeCondition
                            && x.SpecCodePromotion == row.SpecCodePromotion
                            && x.SOApprDateFrom != null && x.SOApprDateTo != null
                            && fDate <= x.SOApprDateTo.Value && x.SOApprDateFrom.Value <= tDate);
                        if (overlap)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.mycheck_MstQuota_DateAndSpecCodeCondition_InvalidSOApprDateFromOrSOApprDateTo", message = $"Khoảng ngày hiệu lực của '{qc}' trùng với chương trình khác." });
                        }
                    }
                    row.LogLUDateTime = now;
                    row.LogLUBy = actor;
                    row.UpdatedAt = now;
                    updated++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/mapvin-consessionary/{dealerCode}/{quotaCode}", async (
            string dealerCode, string quotaCode, MstQuotaUpdRowDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dc = (dealerCode ?? "").Trim().ToUpperInvariant();
            var qc = (quotaCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.QuotaCode == qc);
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.Mst_Quota_CheckDB_QuotaNotFound", message = $"Không tìm thấy chương trình '{qc}' của đại lý '{dc}'." });
                }
                if (row.FlagActive != "1")
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_FlagActiveNotMatched", message = $"Chương trình '{qc}' đã khóa (FlagActive != 1), không thể cập nhật." });
                }

                if (dto.QtyPromotion is not null)
                {
                    if (dto.QtyPromotion.Value <= 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_AddMulti_Input_InvalidValue", message = "Số lượng ưu đãi phải > 0." });
                    }
                    row.QtyPromotion = dto.QtyPromotion.Value;
                }
                if (dto.SOApprDateTo is not null)
                {
                    var newTo = dto.SOApprDateTo.Value.Date;
                    if ((row.SOApprDateFrom is not null && newTo < row.SOApprDateFrom.Value.Date)
                        || (row.SOApprDateToInit is not null && newTo > row.SOApprDateToInit.Value.Date)
                        || (row.SOApprDateTo is not null && newTo >= row.SOApprDateTo.Value.Date))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_UpdMulti_Input_InvalidSOApprDateTo", message = "Ngày kết thúc mới phải >= ngày bắt đầu, <= ngày kết thúc ban đầu và nhỏ hơn ngày kết thúc hiện tại." });
                    }
                    row.SOApprDateTo = newTo;
                }
                if (dto.QuotaName is not null) row.QuotaName = dto.QuotaName.Trim();
                if (dto.FlagActive is not null)
                {
                    var fa = dto.FlagActive.Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    row.FlagActive = fa;
                }
                if (row.FlagActive == "1" && row.SOApprDateFrom is not null && row.SOApprDateTo is not null)
                {
                    var fDate = row.SOApprDateFrom.Value.Date;
                    var tDate = row.SOApprDateTo.Value.Date;
                    var overlap = await db.Quotas.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.FlagActive == "1"
                        && x.DealerCode == row.DealerCode
                        && x.QuotaCode != row.QuotaCode
                        && x.SpecCodeCondition == row.SpecCodeCondition
                        && x.SpecCodePromotion == row.SpecCodePromotion
                        && x.SOApprDateFrom != null && x.SOApprDateTo != null
                        && fDate <= x.SOApprDateTo.Value && x.SOApprDateFrom.Value <= tDate);
                    if (overlap)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.mycheck_MstQuota_DateAndSpecCodeCondition_InvalidSOApprDateFromOrSOApprDateTo", message = $"Khoảng ngày hiệu lực của '{qc}' trùng với chương trình khác." });
                    }
                }
                row.LogLUDateTime = DateTime.Now;
                row.LogLUBy = ActorOf(user);
                row.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { row.DealerCode, row.QuotaCode, row.QuotaName, row.QtyPromotion, row.SOApprDateTo, row.SOApprDateToInit, row.FlagActive });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/mst/mapvin-consessionary/del-multi", async (MstQuotaDelBatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_DelMulti_Input_QuotaTblNotFound", message = "Chưa chọn dòng chương trình cần xóa." });

            var today = DateTime.Now.Date;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int deleted = 0;
                var affectedSpecs = new HashSet<(string DealerCode, string SpecPromotion)>();
                foreach (var r in dto.Rows)
                {
                    var dc = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                    var qc = (r.QuotaCode ?? "").Trim().ToUpperInvariant();
                    var row = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.QuotaCode == qc);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.Mst_Quota_CheckDB_QuotaNotFound", message = $"Không tìm thấy chương trình '{qc}' của đại lý '{dc}'." });
                    }
                    if (row.FlagActive != "1")
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_CheckDB_FlagActiveNotMatched", message = $"Chương trình '{qc}' đã khóa (FlagActive != 1), không được phép xóa." });
                    }
                    if (row.SOApprDateFrom is null || row.SOApprDateFrom.Value.Date <= today)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_DelMulti_Input_InvalidSOApprDateFromAfterSysDate", message = $"Chương trình '{qc}' đã tới/quá ngày hiệu lực, không được phép xóa." });
                    }

                    var dFromBound = row.SOApprDateFrom.Value.Date;
                    var usedInOrder = await (
                        from cv in db.CarVinMasters
                        join sol in db.SalesOrderLines on new { cv.OrgId, cv.ModelCode, cv.SpecCode, cv.ColorCode } equals new { sol.OrgId, ModelCode = (string?)sol.ModelCode, sol.SpecCode, sol.ColorCode }
                        join so in db.SalesOrders on sol.SalesOrderId equals so.Id
                        where cv.OrgId == t.OrgId
                            && cv.DealerCode == dc
                            && cv.ModelCode == row.ModelCondition
                            && sol.ApprovedDate != null
                            && sol.ApprovedDate.Value >= dFromBound
                        select cv.Id
                    ).AnyAsync();
                    if (usedInOrder)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_Quota_DelMulti_NotAllowDelete", message = $"Chương trình '{qc}' đã phát sinh xe/đơn hàng áp dụng, không được phép xóa." });
                    }

                    if (!string.IsNullOrWhiteSpace(row.SpecCodePromotion))
                        affectedSpecs.Add((dc, row.SpecCodePromotion));
                    db.Quotas.Remove(row);
                    deleted++;
                }
                await db.SaveChangesAsync();

                // Xóa MngQuotas nếu không còn chương trình nào tham chiếu cặp (DealerCode, SpecPromotion)
                foreach (var (dc, sp) in affectedSpecs)
                {
                    var stillUsed = await db.Quotas.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.SpecCodePromotion == sp);
                    if (!stillUsed)
                    {
                        var orphanMng = await db.MngQuotas.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.SpecCode == sp).ToListAsync();
                        if (orphanMng.Count > 0) db.MngQuotas.RemoveRange(orphanMng);
                    }
                }
                if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();

                await tx.CommitAsync();
                return Results.Ok(new { deleted, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmQLTienTrinhCapChungChi.cs — Mst_SalesManCertificate (chỉ đọc)
        // =========================================================================
        app.MapGet("/api/mst/cert-progress", async (AppDbContext db, ITenantContext t, string? smHyundaiCode, string? dealerCode) =>
        {
            var q = db.SalesManCertificates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode))
            {
                var sh = EscapeLike(smHyundaiCode.Trim().ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.SMHyundaiCode, sh, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode == dc);
            }

            var rows = await q.OrderBy(x => x.SMHyundaiCode).ThenBy(x => x.EffStartDate).Take(500).AsNoTracking().ToListAsync();
            var codes = rows.Select(r => r.SMHyundaiCode).Distinct().ToList();

            var dlMap = (await db.DlSalesMen
                .Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode != null && codes.Contains(x.SMHyundaiCode))
                .OrderByDescending(x => x.UpdatedAt)
                .Select(x => new { x.SMHyundaiCode, x.SMName })
                .ToListAsync())
                .GroupBy(x => x.SMHyundaiCode!)
                .ToDictionary(g => g.Key, g => g.First().SMName);

            var smMap = (await db.SalesMen
                .Where(x => x.OrgId == t.OrgId && (codes.Contains(x.SMHyundaiCode!) || codes.Contains(x.SalesManCode)))
                .Select(x => new { Key = x.SMHyundaiCode ?? x.SalesManCode, x.SalesManName })
                .ToListAsync())
                .GroupBy(x => x.Key)
                .ToDictionary(g => g.Key, g => g.First().SalesManName);

            var certNames = (await db.Masters
                .Where(x => x.OrgId == t.OrgId && x.Category == "Certificate")
                .Select(x => new { x.Code, x.Name })
                .ToListAsync())
                .GroupBy(x => x.Code)
                .ToDictionary(g => g.Key, g => g.First().Name);

            var items = rows.Select((r, i) =>
            {
                dlMap.TryGetValue(r.SMHyundaiCode, out var dlName);
                smMap.TryGetValue(r.SMHyundaiCode, out var smName);
                var certName = !string.IsNullOrWhiteSpace(r.CertificateName)
                    ? r.CertificateName
                    : (certNames.TryGetValue(r.CertificateCode, out var cn) ? cn : null);
                return new
                {
                    index = i + 1,
                    r.Id,
                    smCerNo = r.SMCerNo,
                    smHyundaiCode = r.SMHyundaiCode,
                    smName = dlName ?? smName,
                    smType = r.SMType,
                    certificateCode = r.CertificateCode,
                    certificateName = certName,
                    effStartCertificate = r.EffStartDate,
                    effEndCertificate = r.EffEndDate,
                    dealerCode = r.DealerCode,
                    logLUDateTime = r.UpdatedAt
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, notFound = items.Count == 0, items });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmQuanLyLSCongTac.cs — Mst_DlSalesMan (DlSalesMen)
        // =========================================================================
        app.MapGet("/api/mst/work-history/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.Status == "1"))
                .OrderBy(x => x.DealerCode)
                .Select(x => new { dealerCode = x.DealerCode, dealerName = x.DealerName })
                .ToListAsync();
            return Results.Ok(new { dealers });
        }).RequireAuthorization();

        app.MapGet("/api/mst/work-history", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? startDateFrom, string? startDateTo,
            string? endDateFrom, string? endDateTo, string? smHyundaiCode, string? smName) =>
        {
            var dc = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var sh = string.IsNullOrWhiteSpace(smHyundaiCode) ? null : smHyundaiCode.Trim().ToUpperInvariant();
            var snPat = string.IsNullOrWhiteSpace(smName) ? null : EscapeLike(smName.Trim());
            var sf = ParseFlexibleDate(startDateFrom);
            var st = ParseFlexibleDate(startDateTo);
            var ef = ParseFlexibleDate(endDateFrom);
            var et = ParseFlexibleDate(endDateTo);
            var stEnd = st?.Date.AddDays(1).AddSeconds(-1);
            var etEnd = et?.Date.AddDays(1).AddSeconds(-1);

            // Nhánh 1: Mst_DlSalesMan (DlSalesMen)
            var q1 = db.DlSalesMen.Where(x => x.OrgId == t.OrgId);
            if (dc is not null) q1 = q1.Where(x => x.DealerCode == dc);
            if (sh is not null) q1 = q1.Where(x => x.SMHyundaiCode == sh);
            if (snPat is not null) q1 = q1.Where(x => EF.Functions.Like(x.SMName, snPat, "\\"));
            if (sf is not null) q1 = q1.Where(x => x.StartDate != null && x.StartDate >= sf.Value.Date);
            if (stEnd is not null) q1 = q1.Where(x => x.StartDate != null && x.StartDate <= stEnd.Value);
            if (ef is not null) q1 = q1.Where(x => x.EndDate != null && x.EndDate >= ef.Value.Date);
            if (etEnd is not null) q1 = q1.Where(x => x.EndDate != null && x.EndDate <= etEnd.Value);

            var activeRows = await q1
                .OrderBy(x => x.SMHyundaiCode)
                .ThenBy(x => x.StartDate)
                .Take(500)
                .AsNoTracking().ToListAsync();

            // Nhánh 2: Mst_SalesManHistoryInactive (SalesManHistoryInactives) — UNION 1:1 nguồn
            var q2 = db.SalesManHistoryInactives.Where(x => x.OrgId == t.OrgId);
            if (dc is not null) q2 = q2.Where(x => x.DealerCode == dc);
            if (sh is not null) q2 = q2.Where(x => x.SMHyundaiCode == sh);
            if (sf is not null) q2 = q2.Where(x => x.SMStartDate != null && x.SMStartDate >= sf.Value.Date);
            if (stEnd is not null) q2 = q2.Where(x => x.SMStartDate != null && x.SMStartDate <= stEnd.Value);
            if (ef is not null) q2 = q2.Where(x => x.SMEndDate != null && x.SMEndDate >= ef.Value.Date);
            if (etEnd is not null) q2 = q2.Where(x => x.SMEndDate != null && x.SMEndDate <= etEnd.Value);
            if (snPat is not null)
            {
                var matchedByDl = db.DlSalesMen
                    .Where(d => d.OrgId == t.OrgId && EF.Functions.Like(d.SMName, snPat, "\\"))
                    .Select(d => d.SMCode);
                var matchedBySm = db.SalesMen
                    .Where(s => s.OrgId == t.OrgId && EF.Functions.Like(s.SalesManName, snPat, "\\"))
                    .Select(s => s.SalesManCode);
                q2 = q2.Where(x => matchedByDl.Contains(x.SMCode) || matchedBySm.Contains(x.SMCode));
            }
            var inactiveRows = await q2
                .OrderBy(x => x.SMHyundaiCode)
                .ThenBy(x => x.SMStartDate)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var smMeta = (await db.SalesMen
                .Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.SalesManCode, x.SMHyundaiCode, x.SalesManName, x.SalesType })
                .ToListAsync());
            var smTypes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var smNames = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in smMeta)
            {
                if (!string.IsNullOrWhiteSpace(m.SMHyundaiCode))
                {
                    smTypes.TryAdd(m.SMHyundaiCode, m.SalesType);
                    smNames.TryAdd(m.SMHyundaiCode, m.SalesManName);
                }
                if (!string.IsNullOrWhiteSpace(m.SalesManCode))
                {
                    smTypes.TryAdd(m.SalesManCode, m.SalesType);
                    smNames.TryAdd(m.SalesManCode, m.SalesManName);
                }
            }
            foreach (var d in await db.DlSalesMen.Where(x => x.OrgId == t.OrgId).Select(x => new { x.SMCode, x.SMHyundaiCode, x.SMName }).ToListAsync())
            {
                if (!string.IsNullOrWhiteSpace(d.SMHyundaiCode)) smNames.TryAdd(d.SMHyundaiCode, d.SMName);
                if (!string.IsNullOrWhiteSpace(d.SMCode)) smNames.TryAdd(d.SMCode, d.SMName);
            }

            string? ResolveType(string smCode, string? hyCode)
            {
                if (!string.IsNullOrWhiteSpace(hyCode) && smTypes.TryGetValue(hyCode, out var t1)) return t1;
                return smTypes.TryGetValue(smCode, out var t2) ? t2 : null;
            }
            string ResolveName(string smCode, string? hyCode)
            {
                if (!string.IsNullOrWhiteSpace(hyCode) && smNames.TryGetValue(hyCode, out var n1) && !string.IsNullOrWhiteSpace(n1)) return n1;
                return smNames.TryGetValue(smCode, out var n2) && !string.IsNullOrWhiteSpace(n2) ? n2 : smCode;
            }

            var combined = activeRows.Select(x => new
            {
                x.Id,
                smCode = x.SMCode,
                smHyundaiCode = x.SMHyundaiCode,
                smName = x.SMName,
                startDate = x.StartDate,
                endDate = x.EndDate,
                smReason = x.SMReason,
                smDesc = x.SMDesc,
                dealerCode = x.DealerCode,
                smType = ResolveType(x.SMCode, x.SMHyundaiCode),
                smStatus = x.SMStatus,
                source = "DlSalesMen"
            })
            .Concat(inactiveRows.Select(x => new
            {
                x.Id,
                smCode = x.SMCode,
                smHyundaiCode = x.SMHyundaiCode,
                smName = ResolveName(x.SMCode, x.SMHyundaiCode),
                startDate = x.SMStartDate,
                endDate = x.SMEndDate,
                smReason = x.SMReason,
                smDesc = x.SMDesc,
                dealerCode = x.DealerCode,
                smType = ResolveType(x.SMCode, x.SMHyundaiCode),
                smStatus = x.SMStatus,
                source = "SalesManHistoryInactives"
            }))
            .OrderBy(x => x.smHyundaiCode)
            .ThenBy(x => x.startDate)
            .Take(500)
            .Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                x.smCode,
                x.smHyundaiCode,
                x.smName,
                x.startDate,
                x.endDate,
                x.smReason,
                x.smDesc,
                x.dealerCode,
                x.smType,
                x.smStatus,
                x.source
            })
            .ToList();

            return Results.Ok(new { count = combined.Count, notFound = combined.Count == 0, items = combined });
        }).RequireAuthorization();

        app.MapPost("/api/mst/work-history/save", async (MstWorkHistorySaveBatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_UpdateMulti_Input_Mst_SalesManTblNotFound", message = "Dữ liệu không thay đổi!" });

            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int updated = 0;
                foreach (var r in dto.Rows)
                {
                    var code = (r.SMCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMCode", message = "Thiếu SMCode cần cập nhật." });
                    }
                    var row = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesManNotFound", message = $"Không tìm thấy nhân viên '{code}'." });
                    }

                    if (r.SMReason is not null) row.SMReason = r.SMReason.Trim();
                    if (r.SMDesc is not null) row.SMDesc = r.SMDesc.Trim();
                    row.UpdatedAt = now;
                    updated++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = "Thao tác thành công." });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/work-history/{smCode}", async (string smCode, MstWorkHistoryRowDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (smCode ?? "").Trim().ToUpperInvariant();
            var row = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesManNotFound", message = $"Không tìm thấy nhân viên '{code}'." });

            if (dto.SMReason is not null) row.SMReason = dto.SMReason.Trim();
            if (dto.SMDesc is not null) row.SMDesc = dto.SMDesc.Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.SMCode, row.SMHyundaiCode, row.SMName, row.SMReason, row.SMDesc, row.UpdatedAt });
        }).RequireAuthorization();
    }
}

public sealed record MstAreaRowDto(string? AreaCode, string? AreaName, string? AreaRootCode, string? Status, string? AreaBUPattern, string? Action);
public sealed record MstAreaSaveBatchDto(List<MstAreaRowDto>? Rows);
public sealed record MstAreaUpdDto(string? AreaName, string? AreaRootCode, string? Status, string? AreaBUPattern, string? FtColsUpd);

public sealed record MstDepartmentSaveDto(string? DepartmentCode, string? DepartmentName, string? DepartmentDesc, string? Remark, string? FlagActive);

public sealed record MstPlantRowDto(string? PlantCode, string? PlantName, string? FlagActive, string? Action);
public sealed record MstPlantSaveBatchDto(List<MstPlantRowDto>? Rows);
public sealed record MstPlantUpdDto(string? PlantName, string? FlagActive);

public sealed record MstPortTypeRowDto(string? PortType, string? PortTypeName, string? Status, string? Action);
public sealed record MstPortTypeSaveBatchDto(List<MstPortTypeRowDto>? Rows);
public sealed record MstPortTypeUpdDto(string? PortTypeName, string? Status);

public sealed record MstPaymentTypeRowDto(string? PaymentType, string? PaymentName, string? FlagActive, string? Action);
public sealed record MstPaymentTypeSaveBatchDto(List<MstPaymentTypeRowDto>? Rows);
public sealed record MstPaymentTypeUpdDto(string? PaymentName, string? FlagActive);

public sealed record MstSoTypeRowDto(string? SOType, string? SOTypeName, string? Status, string? Action);
public sealed record MstSoTypeSaveBatchDto(List<MstSoTypeRowDto>? Rows);
public sealed record MstSoTypeUpdDto(string? SOTypeName, string? Status);

public sealed record MstSalesTypeRowDto(
    string? SalesGroupType, string? SalesType, string? SalesTypeName, string? SalesTypeNameVN,
    string? SalesTypeDes, string? SalesTypeDesVN, string? FlagActive, string? Action);
public sealed record MstSalesTypeSaveBatchDto(List<MstSalesTypeRowDto>? Rows);

public sealed record MstQuotaAddRowDto(
    string? QuotaCode, string? QuotaName, string? DealerCode,
    DateTime? SOApprDateFrom, DateTime? SOApprDateTo, string? SOApprDateFromText, string? SOApprDateToText,
    string? ModelCondition, string? SpecCondition, decimal QtyCondition,
    string? ModelPromotion, string? SpecPromotion, decimal QtyPromotion,
    string? FlagActive, bool? StrictAfterSysDate);
public sealed record MstQuotaBatchDto(List<MstQuotaAddRowDto>? Rows);
public sealed record MstQuotaUpdRowDto(string? DealerCode, string? QuotaCode, string? QuotaName, decimal? QtyPromotion, DateTime? SOApprDateTo, string? FlagActive);
public sealed record MstQuotaUpdBatchDto(List<MstQuotaUpdRowDto>? Rows);
public sealed record MstQuotaKeyDto(string? DealerCode, string? QuotaCode, bool? Force);
public sealed record MstQuotaDelBatchDto(List<MstQuotaKeyDto>? Rows);

public sealed record MstWorkHistoryRowDto(string? SMCode, string? SMReason, string? SMDesc);
public sealed record MstWorkHistorySaveBatchDto(List<MstWorkHistoryRowDto>? Rows);
