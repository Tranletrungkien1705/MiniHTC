using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Mod-Master Wave 5 FINAL — port 1:1 15 màn danh mục / cấu hình Master còn lại từ 2010.HTC &amp; 2021.1.VinaCoreDMS.
/// Đăng ký từ <see cref="MasterModuleEndpoints.MapMasterModuleEndpoints"/> để giữ 0 dòng chạm Program.cs.
/// </summary>
public static class MasterModuleWave5Endpoints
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

    private static (int Page, int PageSize, int Skip) NormalizePage(int? page, int? pageSize)
    {
        var p = page is > 0 ? page.Value : 1;
        var ps = pageSize is > 0 and <= 500 ? pageSize.Value : 50;
        return (p, ps, (p - 1) * ps);
    }

    private static string HashPwd(string raw)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static bool IsSysAdmin(ClaimsPrincipal user)
        => user.IsInRole("admin")
            || string.Equals(user.FindFirst("role")?.Value, "admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(user.FindFirst("FlagSysAdmin")?.Value, "1", StringComparison.Ordinal);

    private static async Task<bool> CheckHtcDirectAsync(AppDbContext db, Guid orgId, ClaimsPrincipal user)
    {
        var flagClaim = user.FindFirst("FlagDirect")?.Value ?? user.FindFirst("flagDirect")?.Value;
        if (string.Equals(flagClaim, "0", StringComparison.Ordinal))
            return false;
        if (IsSysAdmin(user) || string.Equals(flagClaim, "1", StringComparison.Ordinal))
            return true;
        var claimDealer = (user.FindFirst("dealerCode")?.Value
            ?? user.FindFirst("dealer_code")?.Value
            ?? user.FindFirst("DealerCode")?.Value)?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(claimDealer) || claimDealer == "HTC")
            return true;
        var dealer = await db.Dealers.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode == claimDealer);
        return dealer is not null && string.Equals(dealer.FlagDirect, "1", StringComparison.Ordinal);
    }

    /// <summary>
    /// Phạm vi Dealer/HTC: nếu tài khoản gắn claim dealerCode mà không phải role admin thì khóa theo dealer của người gọi.
    /// </summary>
    private static string? ResolveDealerScope(ClaimsPrincipal user, string? requestedDealer)
    {
        var isAdmin = IsSysAdmin(user);
        var claimDealer = user.FindFirst("dealerCode")?.Value
            ?? user.FindFirst("dealer_code")?.Value
            ?? user.FindFirst("DealerCode")?.Value;
        if (!isAdmin && !string.IsNullOrWhiteSpace(claimDealer))
            return claimDealer.Trim().ToUpperInvariant();
        return string.IsNullOrWhiteSpace(requestedDealer) ? null : requestedDealer.Trim().ToUpperInvariant();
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
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave5Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static async Task RollbackSafeAsync(IDbContextTransaction tx, AppDbContext db)
    {
        try { await tx.RollbackAsync(); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave5Endpoints non-critical fallback: {ex.Message}"); }
        db.ChangeTracker.Clear();
    }

    private static async Task RebuildMapVinEffChainAsync(AppDbContext db, Guid orgId, string modelCode, DateTime sysDate, bool preserveLastEnd = false)
    {
        var chain = await db.ConfigMapVinInputs
            .AsTracking() // vinacore:tracked-write
            .Where(c => c.OrgId == orgId && c.ModelCode == modelCode)
            .OrderBy(c => c.EffDateStart)
            .ThenBy(c => c.Id)
            .ToListAsync();
        if (chain.Count == 0) return;
        for (int i = 0; i < chain.Count - 1; i++)
            chain[i].EffDateEnd = chain[i + 1].EffDateStart.Date.AddDays(-1);
        if (!preserveLastEnd)
            chain[^1].EffDateEnd = new DateTime(9999, 12, 31);
        foreach (var c in chain)
        {
            if (c.EffDateEnd < sysDate.Date)
                c.FlagActive = "0";
        }
    }

    /// <summary>
    /// Đảm bảo schema SQLite/Postgres idempotent và seed dữ liệu nền cho 15 màn Wave 5.
    /// </summary>
    internal static async Task EnsureMasterWave5SchemaAndSeedAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsNpgsql())
        {
            var pgSqls = new[]
            {
                "CREATE TABLE IF NOT EXISTS public.\"AutoMapVinDistSumRates\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ModelCode\" text NOT NULL DEFAULT '', \"SpecCode\" text NOT NULL DEFAULT '', \"ColorExtCode\" text NOT NULL DEFAULT '', \"MBVal\" numeric NULL, \"MTVal\" numeric NULL, \"MNVal\" numeric NULL, \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"AutoMapVinStorageRates\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"StorageCode\" text NOT NULL DEFAULT '', \"ModelCode\" text NOT NULL DEFAULT '', \"SpecCode\" text NOT NULL DEFAULT '', \"ColorExtCode\" text NOT NULL DEFAULT '', \"MBVal\" numeric NULL, \"MTVal\" numeric NULL, \"MNVal\" numeric NULL, \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"ConfigMapVinInputs\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CfgATMVIpCode\" text NOT NULL DEFAULT '', \"ModelCode\" text NOT NULL DEFAULT '', \"EffDateStart\" timestamp NOT NULL, \"EffDateEnd\" timestamp NOT NULL, \"CreateDTime\" timestamp NULL, \"CreateBy\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"ConfigMapVinInputDtls\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CfgATMVIpCode\" text NOT NULL DEFAULT '', \"ModelCode\" text NOT NULL DEFAULT '', \"DCPType\" text NULL, \"ValPmtDepositPercentFrom\" numeric NULL, \"ValPmtDepositPercentTo\" numeric NULL, \"FlagIsExistGuarantee\" text NOT NULL DEFAULT '0', \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"TcgCarPrices\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"SOType\" text NOT NULL DEFAULT '', \"SpecCode\" text NOT NULL DEFAULT '', \"EffectiveDate\" timestamp NOT NULL, \"Price\" numeric NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"Remark\" text NULL, \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstMinInventories\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"SpecCode\" text NOT NULL DEFAULT '', \"ModelCode\" text NULL, \"QtyInv\" numeric NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL, \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NOT NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"DOATSettingTimes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DOATSTNo\" text NOT NULL DEFAULT '', \"FlagFirstRunTime\" text NOT NULL DEFAULT '0', \"FlagSecondRunTime\" text NOT NULL DEFAULT '0', \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedBy\" text NULL, \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstParams\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealerCode\" text NOT NULL DEFAULT '', \"ParamCode\" text NOT NULL DEFAULT '', \"ParamType\" text NOT NULL DEFAULT '', \"ParamValue\" text NULL, \"Description\" text NULL, \"CreatedAt\" timestamp NOT NULL DEFAULT now(), \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"InvoiceIDs\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"InvoiceIDCode\" text NOT NULL DEFAULT '', \"InvoiceIDType\" text NOT NULL DEFAULT '', \"EffectiveDate\" timestamp NOT NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL, \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL, \"CreatedAt\" timestamp NOT NULL DEFAULT now())",
                "ALTER TABLE public.\"MstParams\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"MstParams\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"InvoiceIDs\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"InvoiceIDs\" ADD COLUMN IF NOT EXISTS \"CreatedBy\" text NULL",
                "ALTER TABLE public.\"InvoiceIDs\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"InvoiceIDs\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"DOATConditionModels\" ADD COLUMN IF NOT EXISTS \"PmtMethodNo\" text NULL",
                "ALTER TABLE public.\"DOATConditionModels\" ADD COLUMN IF NOT EXISTS \"DutyCompletePercentFrom\" numeric NOT NULL DEFAULT 0",
                "ALTER TABLE public.\"DOATConditionModels\" ADD COLUMN IF NOT EXISTS \"DutyCompletePercentTo\" numeric NOT NULL DEFAULT 0",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagLXX\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagLDC\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagYCDT\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagMapVIN\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagDealerActive\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagQCEndDate\" text NOT NULL DEFAULT '0'",
                "ALTER TABLE public.\"DOATConditions\" ADD COLUMN IF NOT EXISTS \"FlagDutyCompletePercent\" text NOT NULL DEFAULT '0'",
                "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"ContractType\" text NULL",
                "ALTER TABLE public.\"CarVinMasters\" ADD COLUMN IF NOT EXISTS \"CarId\" text NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"LastestUpdDateTime\" timestamp NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"UpdateStatusDtime\" timestamp NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"UpdateStatusBy\" text NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"SMStatus\" text NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"SMReason\" text NULL",
                "ALTER TABLE public.\"ConfigMapVinInputs\" ADD COLUMN IF NOT EXISTS \"CreateDTime\" timestamp NULL",
                "ALTER TABLE public.\"ConfigMapVinInputs\" ADD COLUMN IF NOT EXISTS \"CreateBy\" text NULL",
                "ALTER TABLE public.\"SalesMen\" ADD COLUMN IF NOT EXISTS \"SMDesc\" text NULL"
            };
            foreach (var sql in pgSqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave5Endpoints non-critical fallback: {ex.Message}"); }
            }
        }
        else if (db.Database.IsSqlite())
        {
            var sqliteCreates = new[]
            {
                "CREATE TABLE IF NOT EXISTS \"AutoMapVinDistSumRates\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ModelCode\" TEXT NOT NULL DEFAULT '', \"SpecCode\" TEXT NOT NULL DEFAULT '', \"ColorExtCode\" TEXT NOT NULL DEFAULT '', \"MBVal\" REAL NULL, \"MTVal\" REAL NULL, \"MNVal\" REAL NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"AutoMapVinStorageRates\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"StorageCode\" TEXT NOT NULL DEFAULT '', \"ModelCode\" TEXT NOT NULL DEFAULT '', \"SpecCode\" TEXT NOT NULL DEFAULT '', \"ColorExtCode\" TEXT NOT NULL DEFAULT '', \"MBVal\" REAL NULL, \"MTVal\" REAL NULL, \"MNVal\" REAL NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"ConfigMapVinInputs\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CfgATMVIpCode\" TEXT NOT NULL DEFAULT '', \"ModelCode\" TEXT NOT NULL DEFAULT '', \"EffDateStart\" TEXT NOT NULL, \"EffDateEnd\" TEXT NOT NULL, \"CreateDTime\" TEXT NULL, \"CreateBy\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"ConfigMapVinInputDtls\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CfgATMVIpCode\" TEXT NOT NULL DEFAULT '', \"ModelCode\" TEXT NOT NULL DEFAULT '', \"DCPType\" TEXT NULL, \"ValPmtDepositPercentFrom\" REAL NULL, \"ValPmtDepositPercentTo\" REAL NULL, \"FlagIsExistGuarantee\" TEXT NOT NULL DEFAULT '0', \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"TcgCarPrices\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SOType\" TEXT NOT NULL DEFAULT '', \"SpecCode\" TEXT NOT NULL DEFAULT '', \"EffectiveDate\" TEXT NOT NULL, \"Price\" REAL NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"Remark\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstMinInventories\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"SpecCode\" TEXT NOT NULL DEFAULT '', \"ModelCode\" TEXT NULL, \"QtyInv\" REAL NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"DOATSettingTimes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DOATSTNo\" TEXT NOT NULL DEFAULT '', \"FlagFirstRunTime\" TEXT NOT NULL DEFAULT '0', \"FlagSecondRunTime\" TEXT NOT NULL DEFAULT '0', \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedBy\" TEXT NULL, \"CreatedAt\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstParams\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealerCode\" TEXT NOT NULL DEFAULT '', \"ParamCode\" TEXT NOT NULL DEFAULT '', \"ParamType\" TEXT NOT NULL DEFAULT '', \"ParamValue\" TEXT NULL, \"Description\" TEXT NULL, \"CreatedAt\" TEXT NOT NULL DEFAULT (datetime('now')), \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"InvoiceIDs\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"InvoiceIDCode\" TEXT NOT NULL DEFAULT '', \"InvoiceIDType\" TEXT NOT NULL DEFAULT '', \"EffectiveDate\" TEXT NOT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL, \"CreatedAt\" TEXT NOT NULL DEFAULT (datetime('now')))"
            };
            foreach (var sql in sqliteCreates)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave5Endpoints non-critical fallback: {ex.Message}"); }
            }

            await EnsureSqliteColumnAsync(db, "MstParams", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstParams", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "InvoiceIDs", "CreatedDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "InvoiceIDs", "CreatedBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "InvoiceIDs", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "InvoiceIDs", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DOATConditionModels", "PmtMethodNo", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "DOATConditionModels", "DutyCompletePercentFrom", "REAL NOT NULL DEFAULT 0");
            await EnsureSqliteColumnAsync(db, "DOATConditionModels", "DutyCompletePercentTo", "REAL NOT NULL DEFAULT 0");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagLXX", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagLDC", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagYCDT", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagMapVIN", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagDealerActive", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagQCEndDate", "TEXT NOT NULL DEFAULT '0'");
            await EnsureSqliteColumnAsync(db, "DOATConditions", "FlagDutyCompletePercent", "TEXT NOT NULL DEFAULT '0'");
            await EnsureSqliteColumnAsync(db, "CarVinMasters", "ContractType", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "CarVinMasters", "CarId", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "LastestUpdDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "UpdateStatusDtime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "UpdateStatusBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "SMStatus", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "SMReason", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "ConfigMapVinInputs", "CreateDTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "ConfigMapVinInputs", "CreateBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesMen", "SMDesc", "TEXT NULL");
        }

        var orgId = TenantContext.DefaultOrgId;
        var now = DateTime.Now;
        var today = now.Date;

        // Seed tối thiểu cho các bảng Wave 5 nếu trống
        if (!await db.MstMinInventories.AnyAsync(x => x.OrgId == orgId))
        {
            var firstSpec = await db.CarSpecs.Where(x => x.OrgId == orgId).Select(x => new { x.SpecCode, x.ModelCode }).FirstOrDefaultAsync();
            if (firstSpec is not null)
            {
                db.MstMinInventories.Add(new MstMinInventory
                {
                    OrgId = orgId,
                    SpecCode = firstSpec.SpecCode,
                    ModelCode = firstSpec.ModelCode,
                    QtyInv = 5,
                    FlagActive = "1",
                    CreatedDate = now,
                    CreatedBy = "system",
                    LogLUDateTime = now,
                    LogLUBy = "system"
                });
            }
        }

        if (!await db.MstParams.AnyAsync(x => x.OrgId == orgId && (x.ParamType == "TYPE_DKSC" || x.ParamType == "TYPE_DKSC_PARTQUOTATION")))
        {
            db.MstParams.AddRange(
                new MstParam { OrgId = orgId, DealerCode = "HTC", ParamType = "TYPE_DKSC", ParamCode = "TERM_OF_REPAIR", ParamValue = "Quý khách vui lòng kiểm tra kỹ xe trước khi rời xưởng.", Description = "Điều khoản sửa chữa", LogLUDateTime = now, LogLUBy = "system" },
                new MstParam { OrgId = orgId, DealerCode = "HTC", ParamType = "TYPE_DKSC_PARTQUOTATION", ParamCode = "TERM_OF_PART_QUOTATION", ParamValue = "Báo giá phụ tùng có hiệu lực trong 07 ngày.", Description = "Điều khoản báo giá phụ tùng", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.SysUsers.AnyAsync(x => x.OrgId == orgId && x.UserCode == "KIEN"))
        {
            // Mật khẩu ban đầu chỉ lấy từ biến môi trường; tài khoản đã có thì không ghi gì.
            var adminPassword = Environment.GetEnvironmentVariable("SEED_ADMIN_PASSWORD");
            if (string.IsNullOrWhiteSpace(adminPassword)) Serilog.Log.Warning("Thiếu SEED_ADMIN_PASSWORD: không tạo tài khoản quản trị KIEN.");
            else db.SysUsers.Add(new SysUser
            {
                OrgId = orgId,
                UserCode = "KIEN",
                UserName = "Kien Admin",
                UserPasswordHash = HashPwd(adminPassword),
                FlagSysAdmin = "1",
                FlagSysViewer = "0",
                FlagActive = "1"
            });
        }

        if (!await db.InvoiceIDs.AnyAsync(x => x.OrgId == orgId && x.InvoiceIDType == "HTCLD"))
        {
            db.InvoiceIDs.Add(new InvoiceID
            {
                OrgId = orgId,
                InvoiceIDCode = "1C26TLD",
                InvoiceIDType = "HTCLD",
                EffectiveDate = today,
                FlagActive = "1",
                CreatedDate = now,
                CreatedBy = "system",
                LogLUDateTime = now,
                LogLUBy = "system"
            });
        }

        if (!await db.CarModelStds.AnyAsync(x => x.OrgId == orgId))
        {
            db.CarModelStds.AddRange(
                new CarModelStd { OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent", FlagActive = "1", FlagBusinessPlan = "1", CreatedAt = now, UpdatedAt = now, CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new CarModelStd { OrgId = orgId, ModelCode = "SANTA", ModelName = "Hyundai Santa Fe", FlagActive = "1", FlagBusinessPlan = "1", CreatedAt = now, UpdatedAt = now, CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.Storages.AnyAsync(x => x.OrgId == orgId))
        {
            db.Storages.AddRange(
                new Storage { OrgId = orgId, StorageCode = "KHO_MB", StorageName = "Kho Miền Bắc", ProvinceCode = "01", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system", UpdatedAt = now },
                new Storage { OrgId = orgId, StorageCode = "KHO_MN", StorageName = "Kho Miền Nam", ProvinceCode = "79", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system", UpdatedAt = now }
            );
        }

        if (!await db.ContractTypeMsts.AnyAsync(x => x.OrgId == orgId))
        {
            db.ContractTypeMsts.AddRange(
                new ContractTypeMst { OrgId = orgId, ContractType = "PLHD01", ContractTypeDesc = "Phụ lục hợp đồng chuẩn", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system", UpdatedAt = now },
                new ContractTypeMst { OrgId = orgId, ContractType = "PLHD02", ContractTypeDesc = "Phụ lục hợp đồng trả góp", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system", UpdatedAt = now }
            );
        }

        if (!await db.CarVinMasters.AnyAsync(x => x.OrgId == orgId))
        {
            db.CarVinMasters.Add(new CarVinMaster
            {
                OrgId = orgId,
                VIN = "VINW5TEST00000001",
                CarId = "CARW5_001",
                ModelCode = "ACCENT",
                SpecCode = "ACC15AT",
                ColorCode = "WHT",
                DealerCode = "DL01",
                SOCode = "SO_W5_001",
                ContractType = "PLHD01",
                FlagActive = "1",
                CreatedDate = now,
                CreatedBy = "system",
                LogLUDateTime = now,
                LogLUBy = "system"
            });
        }

        if (!await db.DealerCustomers.AnyAsync(x => x.OrgId == orgId))
        {
            db.DealerCustomers.Add(new DealerCustomer
            {
                OrgId = orgId,
                CustomerCode = "KH_W5_01",
                DealerCode = "DL01",
                CusTypeCode = "CANHAN",
                FullName = "Khách hàng Wave 5",
                Address = "Hà Nội",
                PhoneNo = "0901234567",
                CreatedBy = "system",
                CreatedAt = now,
                CreatedDate = now,
                LogLUDateTime = now,
                LogLUBy = "system"
            });
        }

        if (!await db.DealerDeals.AnyAsync(x => x.OrgId == orgId))
        {
            var dl = new DealerDeal
            {
                OrgId = orgId,
                DealNo = "DEAL_W5_01",
                DealerCode = "DL01",
                CustomerCodeBuyer = "KH_W5_01",
                SalesType = "LE",
                FlagPDI = "1",
                DealDate = today,
                CreatedAt = now,
                CreatedDate = now,
                CreatedBy = "system",
                LogLUDateTime = now,
                LogLUBy = "system"
            };
            db.DealerDeals.Add(dl);
            await db.SaveChangesAsync();
            db.DealerDealDetails.Add(new DealerDealDetail
            {
                OrgId = orgId,
                DealId = dl.Id,
                CarId = "CARW5_001",
                VIN = "VINW5TEST00000001",
                PlateNo = "30A-11111",
                PriceAFVAT = 550000000m,
                FlagCurrent = "1"
            });
        }

        if (!await db.InvoiceIDs.AnyAsync(x => x.OrgId == orgId && x.InvoiceIDType == "TCG"))
        {
            db.InvoiceIDs.Add(new InvoiceID
            {
                OrgId = orgId,
                InvoiceIDCode = "1C26TCG",
                InvoiceIDType = "TCG",
                EffectiveDate = today,
                FlagActive = "1",
                CreatedDate = now,
                CreatedBy = "system",
                LogLUDateTime = now,
                LogLUBy = "system"
            });
        }

        var missingExtColors = await db.MstCarColors
            .Where(c => c.OrgId == orgId && (c.ColorExtCode == null || c.ColorExtCode == ""))
            .ToListAsync();
        foreach (var mc in missingExtColors)
        {
            mc.ColorExtCode = mc.ColorCode;
        }

        if (!await db.Masters.AnyAsync(x => x.OrgId == orgId && x.Category == "PaymentMethod"))
        {
            db.Masters.AddRange(
                new MasterItem { OrgId = orgId, Category = "PaymentMethod", Code = "TT", Name = "Thanh toán 100% (Trả thẳng)", Status = "1", CreatedAt = now },
                new MasterItem { OrgId = orgId, Category = "PaymentMethod", Code = "TG", Name = "Trả góp / Ngân hàng", Status = "1", CreatedAt = now },
                new MasterItem { OrgId = orgId, Category = "PaymentMethod", Code = "BL", Name = "Bảo lãnh ngân hàng", Status = "1", CreatedAt = now }
            );
        }

        await db.SaveChangesAsync();
    }

    public static void MapMasterWave5Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureMasterWave5SchemaAndSeedAsync(app).GetAwaiter().GetResult();

        // =========================================================================
        // 1. FrmAuto_MapVIN_Storage_Available.cs — Auto_MapVIN_DistributionSumRate
        // =========================================================================
        app.MapGet("/api/mst/auto-mapvin-storage-available/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .Select(x => new { x.ModelCode, x.SpecCode, x.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.ColorExtCode)
                .Select(x => new { x.ModelCode, colorExtCode = string.IsNullOrEmpty(x.ColorExtCode) ? x.ColorCode : x.ColorExtCode, x.ColorExtName, x.ColorExtNameVN })
                .Distinct().ToListAsync();
            return Results.Ok(new { models, specs, colors });
        }).RequireAuthorization();

        app.MapGet("/api/mst/auto-mapvin-storage-available", async (
            AppDbContext db, ITenantContext t,
            string? modelCode, string? specCode, string? colorExtCode, int? page, int? pageSize) =>
        {
            var q = db.AutoMapVinDistSumRates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim();
                q = q.Where(x => x.SpecCode == sc);
            }
            if (!string.IsNullOrWhiteSpace(colorExtCode))
            {
                var cc = colorExtCode.Trim();
                q = q.Where(x => x.ColorExtCode == cc);
            }

            var ordered = q.OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorExtCode);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            var items = rows.Select((r, i) =>
            {
                colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var clr);
                return new
                {
                    index = skip + i + 1,
                    r.Id,
                    r.ModelCode,
                    modelName = models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
                    r.SpecCode,
                    specDescription = specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd) ? sd : null,
                    r.ColorExtCode,
                    colorExtName = clr?.ColorExtName,
                    colorExtNameVN = clr?.ColorExtNameVN,
                    r.MBVal,
                    r.MTVal,
                    r.MNVal,
                    totalRate = (r.MBVal ?? 0m) + (r.MTVal ?? 0m) + (r.MNVal ?? 0m),
                    r.LogLUDateTime,
                    r.LogLUBy
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/auto-mapvin-storage-available/save", async (
            MstAutoMapVinDistSumSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_Input_Auto_MapVIN_DistributionSumRateTblNotFound", message = "Không có dữ liệu phân bổ để lưu." });

            var isDelete = string.Equals((dto.FlagIsDelete ?? "0").Trim(), "1", StringComparison.Ordinal);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidModelCode", message = $"Model '{mc}' không tồn tại." });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidSpecCode", message = $"Spec '{sp}' không khớp Model '{mc}'." });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidColorExtCode", message = $"Màu ngoại thất '{ce}' không khớp Model '{mc}'." });
                if (!isDelete)
                {
                    var mb = r.MBVal ?? 0m;
                    var mt = r.MTVal ?? 0m;
                    var mn = r.MNVal ?? 0m;
                    if (mb < 0 || mt < 0 || mn < 0 || (mb + mt + mn) != 100m)
                        return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidValue", message = "Tỷ lệ MB + MT + MN phải >= 0 và tổng bằng 100%." });
                }
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var keys = dto.Rows.Select(r => ((r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
                var existing = await db.AutoMapVinDistSumRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
                var toDelete = existing.Where(x => keys.Contains((x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
                db.AutoMapVinDistSumRates.RemoveRange(toDelete);

                var inserted = 0;
                if (!isDelete)
                {
                    foreach (var r in dto.Rows)
                    {
                        db.AutoMapVinDistSumRates.Add(new AutoMapVinDistSumRate
                        {
                            OrgId = t.OrgId,
                            ModelCode = (r.ModelCode ?? "").Trim(),
                            SpecCode = (r.SpecCode ?? "").Trim(),
                            ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                            MBVal = r.MBVal ?? 0m,
                            MTVal = r.MTVal ?? 0m,
                            MNVal = r.MNVal ?? 0m,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                        inserted++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { flagIsDelete = isDelete ? "1" : "0", deleted = toDelete.Count, inserted, message = "Lưu thiết lập phân bổ theo tổng hàng có thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmAuto_MapVIN_StorageRate.cs — Auto_MapVIN_StorageRate
        // =========================================================================
        app.MapGet("/api/mst/auto-mapvin-storage-rate/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var storages = await db.Storages.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.StorageCode).Select(x => new { x.StorageCode, x.StorageName }).ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .Select(x => new { x.ModelCode, x.SpecCode, x.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.ColorExtCode)
                .Select(x => new { x.ModelCode, colorExtCode = string.IsNullOrEmpty(x.ColorExtCode) ? x.ColorCode : x.ColorExtCode, x.ColorExtName, x.ColorExtNameVN })
                .Distinct().ToListAsync();
            return Results.Ok(new { storages, models, specs, colors });
        }).RequireAuthorization();

        app.MapGet("/api/mst/auto-mapvin-storage-rate", async (
            AppDbContext db, ITenantContext t,
            string? storageCode, string? modelCode, string? specCode, string? colorExtCode, int? page, int? pageSize) =>
        {
            var q = db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim();
                q = q.Where(x => x.StorageCode == st);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim();
                q = q.Where(x => x.SpecCode == sc);
            }
            if (!string.IsNullOrWhiteSpace(colorExtCode))
            {
                var cc = colorExtCode.Trim();
                q = q.Where(x => x.ColorExtCode == cc);
            }

            var ordered = q.OrderBy(x => x.StorageCode).ThenBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorExtCode);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => new { s.StorageCode, s.StorageName }).ToListAsync())
                .GroupBy(s => s.StorageCode).ToDictionary(g => g.Key, g => g.First().StorageName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToDictionary(g => g.Key, g => g.First().ColorExtName);

            var items = rows.Select((r, i) => new
            {
                index = skip + i + 1,
                r.Id,
                r.StorageCode,
                storageName = storages.TryGetValue(r.StorageCode, out var stn) ? stn : null,
                r.ModelCode,
                modelName = models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
                r.SpecCode,
                specDescription = specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd) ? sd : null,
                r.ColorExtCode,
                colorExtName = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cn) ? cn : null,
                r.MBVal,
                r.MTVal,
                r.MNVal,
                totalRate = (r.MBVal ?? 0m) + (r.MTVal ?? 0m) + (r.MNVal ?? 0m),
                r.LogLUDateTime,
                r.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/auto-mapvin-storage-rate/save", async (
            MstAutoMapVinStorageRateSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_Input_Auto_MapVIN_StorageRateTblNotFound", message = "Không có dữ liệu tỷ lệ kho để lưu." });

            var isDelete = string.Equals((dto.FlagIsDelete ?? "0").Trim(), "1", StringComparison.Ordinal);
            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in dto.Rows)
            {
                var st = (r.StorageCode ?? "").Trim();
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!storages.Contains(st))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidStorageCode", message = $"Kho '{st}' không tồn tại." });
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidModelCode", message = $"Model '{mc}' không tồn tại." });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidSpecCode", message = $"Spec '{sp}' không khớp Model '{mc}'." });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidColorExtCode", message = $"Màu '{ce}' không khớp Model '{mc}'." });
                if (!isDelete)
                {
                    var mb = r.MBVal ?? 0m;
                    var mt = r.MTVal ?? 0m;
                    var mn = r.MNVal ?? 0m;
                    if (mb < 0 || mt < 0 || mn < 0 || (mb + mt + mn) != 100m)
                        return Results.BadRequest(new { error = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidValue", message = "Tỷ lệ MB + MT + MN phải >= 0 và tổng bằng 100%." });
                }
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var keys = dto.Rows.Select(r => ((r.StorageCode ?? "").Trim(), (r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
                var existing = await db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
                var toDelete = existing.Where(x => keys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
                db.AutoMapVinStorageRates.RemoveRange(toDelete);

                var inserted = 0;
                if (!isDelete)
                {
                    foreach (var r in dto.Rows)
                    {
                        db.AutoMapVinStorageRates.Add(new AutoMapVinStorageRate
                        {
                            OrgId = t.OrgId,
                            StorageCode = (r.StorageCode ?? "").Trim(),
                            ModelCode = (r.ModelCode ?? "").Trim(),
                            SpecCode = (r.SpecCode ?? "").Trim(),
                            ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                            MBVal = r.MBVal ?? 0m,
                            MTVal = r.MTVal ?? 0m,
                            MNVal = r.MNVal ?? 0m,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                        inserted++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { flagIsDelete = isDelete ? "1" : "0", deleted = toDelete.Count, inserted, message = "Lưu tỷ lệ phân bổ theo kho thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 3 & 4. FrmMngConfig_MapVINCarCarInput.cs & FrmConfig_MapVINCarCarInput.cs
        // =========================================================================
        app.MapGet("/api/mst/mng-config-mapvin-carinput/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var paymentTypes = new List<object>();
            try
            {
                var conn = db.Database.GetDbConnection();
                if (conn.State != ConnectionState.Open) await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT \"PaymentType\", \"PaymentName\" FROM \"MstPaymentTypes\" WHERE \"OrgId\" = @orgId AND \"FlagActive\" = '1' ORDER BY \"PaymentType\" ASC";
                var p = cmd.CreateParameter();
                p.ParameterName = "@orgId";
                p.Value = db.Database.IsSqlite() ? t.OrgId.ToString().ToUpperInvariant() : t.OrgId;
                cmd.Parameters.Add(p);
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                    paymentTypes.Add(new { dcpType = rdr.GetString(0), dcpTypeName = rdr.IsDBNull(1) ? "" : rdr.GetString(1) });
            }
            catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave5Endpoints non-critical fallback: {ex.Message}"); }
            if (paymentTypes.Count == 0)
            {
                var mPts = await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "PaymentType" && x.Status == "1")
                    .OrderBy(x => x.Code).Select(x => new { dcpType = x.Code, dcpTypeName = x.Name }).ToListAsync();
                paymentTypes.AddRange(mPts);
            }
            return Results.Ok(new { models, paymentTypes });
        }).RequireAuthorization();

        app.MapGet("/api/mst/mng-config-mapvin-carinput", async (
            AppDbContext db, ITenantContext t,
            string? cfgATMVIpCode, string? modelCode, string? flagActive, DateTime? effDateFrom, DateTime? effDateTo, int? page, int? pageSize) =>
        {
            var q = db.ConfigMapVinInputs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cfgATMVIpCode))
            {
                var ptn = EscapeLike(cfgATMVIpCode);
                q = q.Where(x => EF.Functions.Like(x.CfgATMVIpCode, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            if (effDateFrom is not null)
            {
                var d = effDateFrom.Value.Date;
                q = q.Where(x => x.EffDateStart >= d);
            }
            if (effDateTo is not null)
            {
                var d = effDateTo.Value.Date;
                q = q.Where(x => x.EffDateStart <= d);
            }

            var ordered = q.OrderBy(x => x.ModelCode).ThenBy(x => x.EffDateStart);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var heads = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var codes = heads.Select(h => h.CfgATMVIpCode).ToList();
            var dtlCounts = (await db.ConfigMapVinInputDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.CfgATMVIpCode))
                .Select(d => d.CfgATMVIpCode).ToListAsync())
                .GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            var items = heads.Select((h, i) => new
            {
                index = skip + i + 1,
                h.Id,
                h.CfgATMVIpCode,
                h.ModelCode,
                modelName = models.TryGetValue(h.ModelCode, out var mn) ? mn : null,
                h.EffDateStart,
                h.EffDateEnd,
                h.FlagActive,
                detailCount = dtlCounts.TryGetValue(h.CfgATMVIpCode, out var dc) ? dc : 0,
                h.LogLUDateTime,
                h.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPut("/api/mst/mng-config-mapvin-carinput/{cfgCode}", async (
            string cfgCode, MstConfigMapVinHeadUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (cfgCode ?? "").Trim();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputInvalid", message = "Thiếu mã cấu hình." });

            var head = await db.ConfigMapVinInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code);
            if (head is null)
                return Results.NotFound(new { error = "ErrHTC.Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputNotFound", message = $"Không tìm thấy cấu hình '{code}'." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            var actor = ActorOf(user);
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var effEndChanged = false;
                if ((touchAll || ft.Contains("EffDateEnd")) && dto.EffDateEnd is not null)
                {
                    if (dto.EffDateEnd.Value.Date < head.EffDateStart.Date)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidEffDateEndAfterEffDateStart", message = "Ngày hết hiệu lực không được nhỏ hơn ngày bắt đầu." });
                    }
                    if (head.EffDateEnd.Date != dto.EffDateEnd.Value.Date)
                    {
                        head.EffDateEnd = dto.EffDateEnd.Value.Date;
                        effEndChanged = true;
                    }
                }
                if ((touchAll || ft.Contains("FlagActive")) && dto.FlagActive is not null)
                {
                    var fa = dto.FlagActive.Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Update_InvalidValue", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    if (head.FlagActive == "0" && fa == "1")
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Update_InvalidValue", message = "Không được phép bật lại FlagActive=1 cho cấu hình đã ngừng." });
                    }
                    head.FlagActive = fa;
                }
                head.LogLUDateTime = now;
                head.LogLUBy = actor;
                await db.SaveChangesAsync();
                if (effEndChanged)
                {
                    await RebuildMapVinEffChainAsync(db, t.OrgId, head.ModelCode, now.Date, preserveLastEnd: true);
                    await db.SaveChangesAsync();
                }
                await tx.CommitAsync();
                return Results.Ok(new { head.CfgATMVIpCode, head.ModelCode, head.EffDateStart, head.EffDateEnd, head.FlagActive, message = "Cập nhật cấu hình thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapGet("/api/mst/config-mapvin-carinput/{cfgCode}", async (string cfgCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (cfgCode ?? "").Trim();
            var head = await db.ConfigMapVinInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code);
            if (head is null)
                return Results.NotFound(new { error = "ErrHTC.Config_MapVINCarCarInput_CheckDB_CfgATMVIpCodeNotFound", message = $"Không tìm thấy cấu hình '{code}'." });

            var details = await db.ConfigMapVinInputDtls
                .Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code)
                .OrderBy(x => x.DCPType).ThenBy(x => x.Id)
                .AsNoTracking().ToListAsync();
            return Results.Ok(new { head, details });
        }).RequireAuthorization();

        app.MapPost("/api/mst/config-mapvin-carinput", async (
            MstConfigMapVinCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var model = (dto.ModelCode ?? "").Trim();
            if (model.Length == 0 || !await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == model))
                return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Update_InvalidValue", message = "ModelCode không hợp lệ." });

            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidEffDateStart", message = "Ngày bắt đầu hiệu lực bắt buộc nhập." });

            var sys = DateTime.Now.Date;
            var effStart = dto.EffDateStart.Value.Date;
            if (effStart < sys.AddDays(1))
                return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidEffDateStartAfterSysDate", message = "Ngày bắt đầu hiệu lực phải từ ngày mai trở đi." });

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlNotFound", message = "Cần ít nhất 1 dòng chi tiết điều kiện CẦU map VIN." });

            foreach (var r in dto.Rows)
            {
                var f = r.ValPmtDepositPercentFrom ?? 0m;
                var to = r.ValPmtDepositPercentTo ?? 0m;
                if (f < 0 || f > 100 || to < 0 || to > 100)
                    return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidValue", message = "Tỷ lệ % cọc từ/đến phải nằm trong [0, 100]." });
                var g = (r.FlagIsExistGuarantee ?? "0").Trim();
                if (g is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidValue", message = "FlagIsExistGuarantee chỉ nhận 0 hoặc 1." });
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (await db.ConfigMapVinInputs.AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode == model && c.EffDateStart == effStart))
                {
                    await RollbackSafeAsync(tx, db);
                    return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive", message = $"Model '{model}' đã có cấu hình tại ngày {effStart:yyyy-MM-dd}." });
                }

                var cfgCode = string.IsNullOrWhiteSpace(dto.CfgATMVIpCode)
                    ? $"CFGMV{now:yyMMddHHmmss}"
                    : dto.CfgATMVIpCode.Trim().ToUpperInvariant();

                if (await db.ConfigMapVinInputs.AnyAsync(c => c.OrgId == t.OrgId && c.CfgATMVIpCode == cfgCode))
                {
                    await RollbackSafeAsync(tx, db);
                    return Results.BadRequest(new { error = "ErrHTC.Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive", message = $"Mã cấu hình '{cfgCode}' đã tồn tại." });
                }

                var head = new ConfigMapVinInput
                {
                    OrgId = t.OrgId,
                    CfgATMVIpCode = cfgCode,
                    ModelCode = model,
                    EffDateStart = effStart,
                    EffDateEnd = new DateTime(9999, 12, 31),
                    FlagActive = "1",
                    LogLUDateTime = now,
                    LogLUBy = actor
                };
                db.ConfigMapVinInputs.Add(head);

                foreach (var r in dto.Rows)
                {
                    db.ConfigMapVinInputDtls.Add(new ConfigMapVinInputDtl
                    {
                        OrgId = t.OrgId,
                        CfgATMVIpCode = cfgCode,
                        ModelCode = model,
                        DCPType = r.DCPType?.Trim(),
                        ValPmtDepositPercentFrom = r.ValPmtDepositPercentFrom ?? 0m,
                        ValPmtDepositPercentTo = r.ValPmtDepositPercentTo ?? 0m,
                        FlagIsExistGuarantee = (r.FlagIsExistGuarantee ?? "0").Trim(),
                        FlagActive = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim(),
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                }

                await db.SaveChangesAsync();
                await RebuildMapVinEffChainAsync(db, t.OrgId, model, sys);
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new { cfgATMVIpCode = cfgCode, modelCode = model, effDateStart = effStart, detailCount = dto.Rows.Count, message = "Tạo cấu hình CẦU map VIN thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmTCGCarPrice.cs — Mst_TCGCarPrice
        // =========================================================================
        app.MapGet("/api/mst/tcg-car-prices/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var soTypes = await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId && x.Status == "1")
                .OrderBy(x => x.SOType).Select(x => new { x.SOType, x.SOTypeName }).ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .Select(x => new { x.SpecCode, x.ModelCode, x.SpecDesc }).ToListAsync();
            return Results.Ok(new { soTypes, specs });
        }).RequireAuthorization();

        app.MapGet("/api/mst/tcg-car-prices", async (
            AppDbContext db, ITenantContext t,
            string? soType, string? specCode, string? flagActive, DateTime? asOfDate, bool? latestOnly, int? page, int? pageSize) =>
        {
            var q = db.TcgCarPrices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soType))
            {
                var st = soType.Trim();
                q = q.Where(x => x.SOType == st);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim();
                q = q.Where(x => x.SpecCode == sp);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }

            var ordered = q.OrderBy(x => x.SOType).ThenBy(x => x.SpecCode).ThenByDescending(x => x.EffectiveDate);
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            int total;
            List<TcgCarPrice> rows;
            if (latestOnly == true)
            {
                var pivotNextDay = (asOfDate ?? DateTime.Now).Date.AddDays(1);
                var filtered = await ordered.Where(x => x.EffectiveDate < pivotNextDay).AsNoTracking().ToListAsync();
                var latest = filtered
                    .GroupBy(x => new { x.SOType, x.SpecCode })
                    .Select(g => g.OrderByDescending(x => x.EffectiveDate).First())
                    .ToList();
                total = latest.Count;
                rows = latest.Skip(skip).Take(ps).ToList();
            }
            else
            {
                total = await ordered.CountAsync();
                rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            }

            var soMap = (await db.SalesOrderTypeMsts.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SOType, s.SOTypeName }).ToListAsync())
                .GroupBy(s => s.SOType).ToDictionary(g => g.Key, g => g.First().SOTypeName);
            var spMap = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var items = rows.Select((r, i) =>
            {
                spMap.TryGetValue(r.SpecCode, out var spInfo);
                return new
                {
                    index = skip + i + 1,
                    r.Id,
                    r.SOType,
                    soTypeName = soMap.TryGetValue(r.SOType, out var stn) ? stn : null,
                    r.SpecCode,
                    modelCode = spInfo?.ModelCode,
                    specDescription = spInfo?.SpecDesc,
                    r.EffectiveDate,
                    unitPrice = r.Price,
                    r.Price,
                    r.FlagActive,
                    r.Remark,
                    r.LogLUDateTime,
                    r.LogLUBy
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/tcg-car-prices/save", async (
            MstTcgCarPriceSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Không có dữ liệu giá xe TCG để lưu." });

            var soTypes = (await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId && x.Status == "1").Select(x => x.SOType).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").Select(x => x.SpecCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int created = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows)
                {
                    var act = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                    var soType = (r.SOType ?? "").Trim();
                    var spec = (r.SpecCode ?? "").Trim();
                    var eff = ParseFlexibleDate(r.EffectiveDate)?.Date;
                    if (soType.Length == 0 || spec.Length == 0 || eff is null)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu khóa (SOType, SpecCode, EffectiveDate)." });
                    }

                    var existing = await db.TcgCarPrices.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.SOType == soType && x.SpecCode == spec && x.EffectiveDate == eff.Value);

                    if (act == "DELETE")
                    {
                        if (existing is not null)
                        {
                            db.TcgCarPrices.Remove(existing);
                            deleted++;
                        }
                        continue;
                    }

                    if (!soTypes.Contains(soType))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Loại đơn hàng '{soType}' không tồn tại hoặc ngừng hoạt động." });
                    }
                    if (!specs.Contains(spec))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"SpecCode '{spec}' không tồn tại." });
                    }
                    var price = r.Price ?? r.UnitPrice ?? 0m;
                    if (price < 0m)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_TCGCarPriceGet", message = "Đơn giá TCG không được âm." });
                    }
                    var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    if (existing is null)
                    {
                        db.TcgCarPrices.Add(new TcgCarPrice
                        {
                            OrgId = t.OrgId,
                            SOType = soType,
                            SpecCode = spec,
                            EffectiveDate = eff.Value,
                            Price = price,
                            FlagActive = fa,
                            Remark = r.Remark?.Trim(),
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                        created++;
                    }
                    else
                    {
                        existing.Price = price;
                        existing.FlagActive = fa;
                        if (r.Remark is not null) existing.Remark = r.Remark.Trim();
                        existing.LogLUDateTime = now;
                        existing.LogLUBy = actor;
                        updated++;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { created, updated, deleted, message = "Lưu bảng giá xe TCG thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/tcg-car-prices/{id:long}", async (
            long id, MstTcgCarPricePatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var row = await db.TcgCarPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_TCGCarPriceGet", message = $"Không tìm thấy giá xe TCG #{id}." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            if ((touchAll || ft.Contains("Price") || ft.Contains("UnitPrice")) && (dto.Price ?? dto.UnitPrice) is decimal p)
            {
                if (p < 0m) return Results.BadRequest(new { error = "ErrHTC.Mst_TCGCarPriceGet", message = "Đơn giá TCG không được âm." });
                row.Price = p;
            }
            if ((touchAll || ft.Contains("FlagActive")) && dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0/1." });
                row.FlagActive = fa;
            }
            if ((touchAll || ft.Contains("Remark")) && dto.Remark is not null)
                row.Remark = dto.Remark.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.SpecCode, row.EffectiveDate, row.Price, row.FlagActive, row.Remark, message = "Cập nhật thành công!" });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmUpdateSalesMan.cs — Mst_SalesMan & Mst_DlSalesMan
        // =========================================================================
        app.MapGet("/api/mst/update-salesman/lookups", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scopedDealer = ResolveDealerScope(user, null);
            var dq = db.Dealers.Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.Status == "1"));
            if (scopedDealer is not null) dq = dq.Where(x => x.DealerCode == scopedDealer);
            var dealers = await dq.OrderBy(x => x.DealerCode).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();
            var departments = await db.Departments.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.DepartmentCode).Select(x => new { x.DepartmentCode, x.DepartmentName }).ToListAsync();
            var smTypes = await db.SalesManTypes.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.DepartmentCode).ThenBy(x => x.SMType)
                .Select(x => new { x.DepartmentCode, x.SMType, x.SMTypeName, x.FlagEmail }).ToListAsync();
            var positions = await db.MstPositions.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.PositionCode).Select(x => new { x.PositionCode, x.PositionDesc }).ToListAsync();
            var qualifications = await db.MstQualifications.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.QualificationCode).Select(x => new { x.QualificationCode, x.QualificationName }).ToListAsync();
            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ProvinceCode).Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();
            var certNames = (await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "Certificate")
                .Select(x => new { x.Code, x.Name }).ToListAsync())
                .GroupBy(x => x.Code).ToDictionary(g => g.Key, g => g.First().Name);
            var rawCerts = await db.SalesManTypeCertificates.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.SMType).ThenBy(x => x.CertificateCode).AsNoTracking().ToListAsync();
            var certificates = rawCerts.Select(x => new
            {
                x.DepartmentCode,
                x.SMType,
                x.CertificateCode,
                certificateName = certNames.TryGetValue(x.CertificateCode, out var cn) ? cn : x.CertificateCode
            }).ToList();
            return Results.Ok(new { dealers, departments, smTypes, positions, qualifications, provinces, certificates });
        }).RequireAuthorization();

        app.MapGet("/api/mst/update-salesman", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? departmentCode, string? smType, string? smCode, string? smName, string? smStatus, int? page, int? pageSize) =>
        {
            var scopedDealer = ResolveDealerScope(user, dealerCode);
            var q = db.SalesMen.Where(x => x.OrgId == t.OrgId);
            if (scopedDealer is not null) q = q.Where(x => x.DealerCode == scopedDealer);
            if (!string.IsNullOrWhiteSpace(departmentCode))
            {
                var dc = departmentCode.Trim();
                q = q.Where(x => x.DepartmentCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(smType))
            {
                var st = smType.Trim();
                q = q.Where(x => x.SalesType == st);
            }
            if (!string.IsNullOrWhiteSpace(smCode))
            {
                var ptn = EscapeLike(smCode);
                q = q.Where(x => EF.Functions.Like(x.SalesManCode, ptn, "\\") || (x.SMHyundaiCode != null && EF.Functions.Like(x.SMHyundaiCode, ptn, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(smName))
            {
                var ptn = EscapeLike(smName);
                q = q.Where(x => EF.Functions.Like(x.SalesManName, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(smStatus))
            {
                var ss = smStatus.Trim();
                q = q.Where(x => (x.SMStatus ?? x.Status) == ss);
            }

            var ordered = q.OrderBy(x => x.DealerCode).ThenBy(x => x.SalesManCode);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var smCodes = rows.Select(r => r.SalesManCode).ToList();
            var dlMap = (await db.DlSalesMen.Where(d => d.OrgId == t.OrgId && smCodes.Contains(d.SMCode)).AsNoTracking().ToListAsync())
                .GroupBy(d => d.SMCode).ToDictionary(g => g.Key, g => g.First());

            var items = rows.Select((s, i) =>
            {
                dlMap.TryGetValue(s.SalesManCode, out var dl);
                return new
                {
                    index = skip + i + 1,
                    s.Id,
                    dealerCode = s.DealerCode,
                    smCode = s.SalesManCode,
                    departmentCode = s.DepartmentCode,
                    smType = s.SalesType,
                    smName = s.SalesManName,
                    smGender = s.Gender ?? dl?.SMGender,
                    smDateOfBirth = s.DateOfBirth ?? dl?.DateOfBirth,
                    smPhoneNo = s.Phone ?? dl?.SMPhoneNo,
                    smEmail = s.Email,
                    smAddress = s.Address,
                    provinceCode = s.ProvinceCode,
                    smPosition = s.Position,
                    smPositionCode = s.PositionCode,
                    qualificationCode = s.QualificationCode,
                    smSpecialized = s.Specialized,
                    certificateCode = s.CertificateCode,
                    smYearExperence = s.YearExperience,
                    startDate = s.StartDate ?? dl?.StartDate,
                    endDate = s.EndDate ?? dl?.EndDate,
                    smStatus = s.SMStatus ?? dl?.SMStatus ?? (s.Status == "1" ? "1" : "0"),
                    flagActive = s.Status,
                    smHyundaiCode = s.SMHyundaiCode ?? dl?.SMHyundaiCode,
                    identityCardNo = s.IdentityCardNo ?? dl?.IdentityCardNo,
                    smReason = s.SMReason ?? dl?.SMReason,
                    smDesc = s.SMDesc ?? dl?.SMDesc,
                    websiteLink = s.WebsiteLink,
                    facebookLink = s.FacebookLink,
                    fanpageLink = s.FanpageLink,
                    groupLink = s.GroupLink,
                    zaloLink = s.ZaloLink,
                    accountHTA = s.AccountHTA ?? dl?.AccountHTA,
                    bdhStatus = dl?.BDHStatus,
                    challengeStartDate = dl?.ChallengeStartDate,
                    challengeEndDate = dl?.ChallengeEndDate,
                    qualityRank = dl?.QualityRank,
                    lastestUpdDateTime = s.LastestUpdDateTime
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPut("/api/mst/update-salesman/{smCode}", async (
            string smCode, MstUpdateSalesManDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (smCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMCode", message = "Thiếu mã nhân viên (SMCode)." });

            var scopedDealer = ResolveDealerScope(user, null);
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            if (sm is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_SalesMan_Update", message = $"Không tìm thấy nhân viên '{code}'." });
            if (scopedDealer is not null && !string.Equals(sm.DealerCode, scopedDealer, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_CreateMulti_SalesManExistInDealer", message = "Không được phép sửa nhân viên thuộc đại lý khác." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            bool Has(string col) => touchAll || ft.Contains(col);

            var nextName = Has("SMName") && dto.SMName is not null ? dto.SMName.Trim() : sm.SalesManName;
            if (string.IsNullOrWhiteSpace(nextName))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMName", message = "Họ và tên nhân viên không được để trống." });

            var nextPhone = Has("SMPhoneNo") && dto.SMPhoneNo is not null ? dto.SMPhoneNo.Trim() : (sm.Phone ?? "");
            if (!string.IsNullOrWhiteSpace(nextPhone) && !Regex.IsMatch(nextPhone, @"^0\d{8,11}$"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMPhoneNo", message = "Số điện thoại không hợp lệ." });

            var nextEmail = Has("SMEmail") && dto.SMEmail is not null ? dto.SMEmail.Trim() : sm.Email;
            if (!string.IsNullOrWhiteSpace(nextEmail) && !Regex.IsMatch(nextEmail, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMEmail", message = "Email không hợp lệ." });

            var nextDept = Has("DepartmentCode") && dto.DepartmentCode is not null ? dto.DepartmentCode.Trim() : sm.DepartmentCode;
            var nextType = Has("SMType") && dto.SMType is not null ? dto.SMType.Trim() : sm.SalesType;
            if (!string.IsNullOrWhiteSpace(nextDept) && !string.IsNullOrWhiteSpace(nextType))
            {
                var smTypeRow = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == nextDept && x.SMType == nextType);
                if (smTypeRow is not null && smTypeRow.FlagEmail == "1" && string.IsNullOrWhiteSpace(nextEmail))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMEmail", message = $"Loại nhân viên '{nextType}' bắt buộc nhập Email." });
            }

            var curStatus = (sm.SMStatus ?? (sm.Status == "1" ? "1" : "0")).Trim();
            var nextStatus = Has("SMStatus") && dto.SMStatus is not null ? dto.SMStatus.Trim() : curStatus;
            if (nextStatus is not ("0" or "1" or "2" or "3"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMStatus", message = "Trạng thái nhân sự phải thuộc 0 (Nghỉ việc), 1 (Chính thức), 2 (Thử việc), 3 (CTV)." });

            // Máy trạng thái có hướng (Biz.HTC.WH.cs:18957-19000): 1->{1,0}, 2->{2,1,0}, 3->{3,1,0}
            var statusTransitionOk = curStatus switch
            {
                "1" => nextStatus is "1" or "0",
                "2" => nextStatus is "2" or "1" or "0",
                "3" => nextStatus is "3" or "1" or "0",
                _ => true
            };
            if (!statusTransitionOk)
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMStatus", message = $"Không thể chuyển trạng thái nhân sự từ '{curStatus}' sang '{nextStatus}'." });

            var nextStart = Has("StartDate") ? (ParseFlexibleDate(dto.StartDate) ?? sm.StartDate) : sm.StartDate;
            var nextEnd = Has("EndDate") ? (string.IsNullOrWhiteSpace(dto.EndDate) ? null : ParseFlexibleDate(dto.EndDate)) : sm.EndDate;
            if (nextStatus != "0" && nextStart is null)
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMStartDate", message = "Ngày bắt đầu làm việc bắt buộc nhập." });
            if (nextStatus != "0" && nextStart is not null)
            {
                var smHy = string.IsNullOrWhiteSpace(sm.SMHyundaiCode) ? null : sm.SMHyundaiCode.Trim();
                var histQ = db.SalesManHistoryInactives
                    .Where(x => x.OrgId == t.OrgId && x.SMEndDate != null);
                histQ = smHy is not null
                    ? histQ.Where(x => x.SMCode == code || x.SMHyundaiCode == smHy)
                    : histQ.Where(x => x.SMCode == code);
                var maxInactiveEnd = await histQ
                    .OrderByDescending(x => x.SMEndDate)
                    .Select(x => x.SMEndDate)
                    .FirstOrDefaultAsync();
                if (maxInactiveEnd is not null && nextStart.Value.Date <= maxInactiveEnd.Value.Date)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMStartDate", message = $"Ngày bắt đầu ({nextStart.Value:yyyy-MM-dd}) phải lớn hơn ngày kết thúc nghỉ việc gần nhất ({maxInactiveEnd.Value:yyyy-MM-dd})." });
            }
            if (nextStart is not null && nextEnd is not null && nextEnd.Value.Date < nextStart.Value.Date)
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidStartDateAfterEndDate", message = "Ngày kết thúc không được nhỏ hơn ngày bắt đầu." });

            var nextReason = Has("SMReason") && dto.SMReason is not null ? dto.SMReason.Trim() : sm.SMReason;
            var nextDesc = Has("SMDesc") && dto.SMDesc is not null ? dto.SMDesc.Trim() : sm.SMDesc;
            if (nextStatus == "0" && string.IsNullOrWhiteSpace(nextReason))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMReason", message = "Nghỉ việc (SMStatus=0) bắt buộc nhập lý do (SMReason)." });
            if (nextStatus == "0" && string.IsNullOrWhiteSpace(nextDesc))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSMDesc", message = "Nghỉ việc (SMStatus=0) bắt buộc nhập diễn giải (SMDesc)." });

            var nextIdNo = Has("IdentityCardNo") && dto.IdentityCardNo is not null ? dto.IdentityCardNo.Trim() : sm.IdentityCardNo;
            if (!string.IsNullOrWhiteSpace(nextIdNo))
            {
                var conflict = await db.SalesMen.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.SalesManCode != code && x.IdentityCardNo == nextIdNo && x.Status == "1" && x.DealerCode != sm.DealerCode);
                if (conflict is not null)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidSaleManWorking", message = $"CMND/CCCD '{nextIdNo}' đang hoạt động tại đại lý '{conflict.DealerCode}'." });
            }

            if (string.Equals(nextType, "TVBH", StringComparison.OrdinalIgnoreCase))
            {
                var web = Has("WebsiteLink") && dto.WebsiteLink is not null ? dto.WebsiteLink.Trim() : sm.WebsiteLink;
                var fb = Has("FacebookLink") && dto.FacebookLink is not null ? dto.FacebookLink.Trim() : sm.FacebookLink;
                var fp = Has("FanpageLink") && dto.FanpageLink is not null ? dto.FanpageLink.Trim() : sm.FanpageLink;
                var grp = Has("GroupLink") && dto.GroupLink is not null ? dto.GroupLink.Trim() : sm.GroupLink;
                var zalo = Has("ZaloLink") && dto.ZaloLink is not null ? dto.ZaloLink.Trim() : sm.ZaloLink;
                if (string.IsNullOrWhiteSpace(web))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidWebsiteLink", message = "TVBH bắt buộc có WebsiteLink." });
                if (string.IsNullOrWhiteSpace(fb))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidFacebookLink", message = "TVBH bắt buộc có FacebookLink." });
                if (string.IsNullOrWhiteSpace(fp))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidFanpageLink", message = "TVBH bắt buộc có FanpageLink." });
                if (string.IsNullOrWhiteSpace(grp))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidGroupLink", message = "TVBH bắt buộc có GroupLink." });
                if (string.IsNullOrWhiteSpace(zalo))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_SalesMan_Update_InvalidZaloLink", message = "TVBH bắt buộc có ZaloLink." });
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var wasActive = string.Equals(sm.Status, "1", StringComparison.Ordinal);
                var oldSmStatus = sm.SMStatus ?? curStatus;
                var oldStatusFlag = sm.Status;
                var oldStartDate = sm.StartDate;
                var oldEndDate = sm.EndDate;
                var deptOld = sm.DepartmentCode ?? "";
                var typeOld = sm.SalesType ?? "";
                var certOld = sm.CertificateCode ?? "";
                sm.SalesManName = nextName;
                if (Has("DepartmentCode") && dto.DepartmentCode is not null) sm.DepartmentCode = nextDept;
                if (Has("SMType") && dto.SMType is not null) sm.SalesType = nextType;
                if (Has("SMGender") && dto.SMGender is not null) sm.Gender = dto.SMGender.Trim();
                if (Has("SMDateOfBirth") && dto.SMDateOfBirth is not null) sm.DateOfBirth = ParseFlexibleDate(dto.SMDateOfBirth);
                if (Has("SMPhoneNo") && dto.SMPhoneNo is not null) sm.Phone = nextPhone;
                if (Has("SMEmail") && dto.SMEmail is not null) sm.Email = nextEmail;
                if (Has("SMAddress") && dto.SMAddress is not null) sm.Address = dto.SMAddress.Trim();
                if (Has("ProvinceCode") && dto.ProvinceCode is not null) sm.ProvinceCode = dto.ProvinceCode.Trim();
                if (Has("SMPosition") && dto.SMPosition is not null) sm.Position = dto.SMPosition.Trim();
                if (Has("SMPositionCode") && dto.SMPositionCode is not null) sm.PositionCode = dto.SMPositionCode.Trim();
                if (Has("QualificationCode") && dto.QualificationCode is not null) sm.QualificationCode = dto.QualificationCode.Trim();
                if (Has("SMSpecialized") && dto.SMSpecialized is not null) sm.Specialized = dto.SMSpecialized.Trim();
                if (Has("CertificateCode") && dto.CertificateCode is not null) sm.CertificateCode = dto.CertificateCode.Trim();
                if (Has("SMYearExperence") && dto.SMYearExperence is not null) sm.YearExperience = dto.SMYearExperence.Trim();
                sm.StartDate = nextStart;
                var reactivating = nextStatus != "0" && curStatus == "0";
                sm.EndDate = reactivating ? null : nextEnd;
                sm.SMStatus = nextStatus;
                sm.Status = nextStatus == "0" ? "0" : "1";
                sm.UpdateStatusDtime = now;
                sm.UpdateStatusBy = actor;
                sm.SMReason = nextStatus == "0" ? nextReason : null;
                sm.SMDesc = nextStatus == "0" ? nextDesc : (reactivating ? null : (Has("SMDesc") ? nextDesc : sm.SMDesc));
                if (Has("SMHyundaiCode") && dto.SMHyundaiCode is not null) sm.SMHyundaiCode = dto.SMHyundaiCode.Trim();
                sm.IdentityCardNo = nextIdNo;
                if (Has("WebsiteLink") && dto.WebsiteLink is not null) sm.WebsiteLink = dto.WebsiteLink.Trim();
                if (Has("FacebookLink") && dto.FacebookLink is not null) sm.FacebookLink = dto.FacebookLink.Trim();
                if (Has("FanpageLink") && dto.FanpageLink is not null) sm.FanpageLink = dto.FanpageLink.Trim();
                if (Has("GroupLink") && dto.GroupLink is not null) sm.GroupLink = dto.GroupLink.Trim();
                if (Has("ZaloLink") && dto.ZaloLink is not null) sm.ZaloLink = dto.ZaloLink.Trim();
                if (Has("AccountHTA") && dto.AccountHTA is not null) sm.AccountHTA = dto.AccountHTA.Trim();

                // LastestUpdDateTime chỉ cập nhật khi đổi ngày nghỉ việc (inactive) hoặc đổi phòng/loại/chứng chỉ (Biz.HTC.WH.cs:19134-19145)
                var inactiveEndChanged = nextStatus == "0" && oldEndDate?.Date != sm.EndDate?.Date;
                var roleOrCertChanged = !string.Equals(deptOld, sm.DepartmentCode ?? "", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(typeOld, sm.SalesType ?? "", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(certOld, sm.CertificateCode ?? "", StringComparison.OrdinalIgnoreCase);
                if (inactiveEndChanged || roleOrCertChanged)
                    sm.LastestUpdDateTime = now;

                if (nextStatus == "0" && wasActive)
                {
                    db.SalesManHistoryInactives.Add(new SalesManHistoryInactive
                    {
                        OrgId = t.OrgId,
                        SMCode = code,
                        SMHyundaiCode = sm.SMHyundaiCode,
                        DealerCode = sm.DealerCode,
                        SMStatus = oldSmStatus,
                        IdentityCardNo = nextIdNo,
                        SMFlagActive = oldStatusFlag,
                        SMStartDate = oldStartDate,
                        SMEndDate = sm.EndDate ?? now.Date,
                        SMReason = nextReason,
                        SMDesc = nextDesc,
                        InactiveDateTime = now,
                        InactiveBy = actor
                    });
                }

                if (!string.Equals(deptOld, sm.DepartmentCode ?? "", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(typeOld, sm.SalesType ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    db.SalesManUpdDeptSMTypeHiss.Add(new SalesManUpdDeptSMTypeHis
                    {
                        OrgId = t.OrgId,
                        SMCode = code,
                        DepartmentCodeOld = deptOld,
                        DepartmentCodeNew = sm.DepartmentCode ?? "",
                        SMTypeOld = typeOld,
                        SMTypeNew = sm.SalesType ?? "",
                        UpdDTime = now,
                        UpdBy = actor
                    });
                }

                var dl = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
                if (dl is not null)
                {
                    dl.SMName = sm.SalesManName;
                    dl.SMGender = sm.Gender;
                    dl.DateOfBirth = sm.DateOfBirth;
                    dl.SMPhoneNo = sm.Phone;
                    dl.IdentityCardNo = sm.IdentityCardNo;
                    dl.SMHyundaiCode = sm.SMHyundaiCode;
                    dl.StartDate = sm.StartDate;
                    dl.EndDate = sm.EndDate;
                    dl.SMStatus = sm.SMStatus ?? "1";
                    dl.SMReason = sm.SMReason;
                    dl.SMDesc = sm.SMDesc;
                    dl.AccountHTA = sm.AccountHTA;
                    if (Has("BDHStatus") && dto.BDHStatus is not null) dl.BDHStatus = dto.BDHStatus.Trim();
                    if (Has("QualityRank") && dto.QualityRank is not null) dl.QualityRank = dto.QualityRank.Trim();
                    dl.UpdatedAt = now;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { sm.SalesManCode, smName = sm.SalesManName, sm.SalesManName, sm.SMStatus, sm.Status, sm.DepartmentCode, sm.SalesType, sm.LastestUpdDateTime, message = "Cập nhật nhân viên thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmReportMinInventory.cs — Mst_MinInventory
        // =========================================================================
        app.MapGet("/api/mst/min-inventories/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .Select(x => new { x.SpecCode, x.ModelCode, x.SpecDesc }).ToListAsync();
            return Results.Ok(new { models, specs });
        }).RequireAuthorization();

        app.MapGet("/api/mst/min-inventories", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? specCode, string? flagActive, int? page, int? pageSize) =>
        {
            var q = db.MstMinInventories.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var ptn = EscapeLike(specCode);
                q = q.Where(x => EF.Functions.Like(x.SpecCode, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }

            var ordered = q.OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var items = rows.Select((r, i) => new
            {
                index = skip + i + 1,
                r.Id,
                r.ModelCode,
                modelName = r.ModelCode is not null && models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
                r.SpecCode,
                specDescription = specs.TryGetValue(r.SpecCode, out var sd) ? sd : null,
                r.QtyInv,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/min-inventories/createmulti", async (
            MstMinInventoryBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_TableBlank", message = "Danh sách tồn kho tối thiểu trống." });

            var activeModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1").Select(m => m.ModelCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specSet = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").Select(s => new { s.SpecCode, s.ModelCode }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelCode ?? "", StringComparer.OrdinalIgnoreCase);

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var r in dto.Rows)
                {
                    var spec = (r.SpecCode ?? "").Trim();
                    var mc = (r.ModelCode ?? "").Trim();
                    if (spec.Length == 0 || !specSet.TryGetValue(spec, out var specModel))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidSpecCode", message = $"SpecCode '{spec}' không hợp lệ hoặc đã ngừng hoạt động." });
                    }
                    if (mc.Length == 0 || !activeModels.Contains(mc))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidModelCode", message = $"ModelCode '{mc}' không hợp lệ hoặc đã ngừng hoạt động." });
                    }
                    if (!string.Equals(specModel, mc, StringComparison.OrdinalIgnoreCase))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"SpecCode '{spec}' không khớp với ModelCode '{mc}'." });
                    }
                    if ((r.QtyInv ?? -1m) < 0m)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Tồn kho tối thiểu phải >= 0." });
                    }
                    var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    if (!seen.Add(spec) || await db.MstMinInventories.AnyAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstMinInventoryExist", message = $"SpecCode '{spec}' đã tồn tại định mức tồn tối thiểu." });
                    }

                    db.MstMinInventories.Add(new MstMinInventory
                    {
                        OrgId = t.OrgId,
                        SpecCode = spec,
                        ModelCode = mc,
                        QtyInv = r.QtyInv ?? 0m,
                        FlagActive = fa,
                        CreatedDate = now,
                        CreatedBy = actor,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { created = dto.Rows.Count, message = "Thêm định mức tồn kho tối thiểu thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/min-inventories/{specCode}", async (
            string specCode, string? modelCode, MstMinInventoryRowDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var spec = (specCode ?? "").Trim();
            var mc = (dto.ModelCode ?? modelCode ?? "").Trim();
            var q = db.MstMinInventories.Where(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (mc.Length > 0) q = q.Where(x => x.ModelCode == mc);
            var row = await q.FirstOrDefaultAsync();
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"Không tìm thấy SpecCode '{spec}'{(mc.Length > 0 ? $" / Model '{mc}'" : "")}." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            if ((touchAll || ft.Contains("QtyInv")) && dto.QtyInv is decimal qVal)
            {
                if (qVal < 0m) return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Tồn kho tối thiểu phải >= 0." });
                row.QtyInv = qVal;
            }
            if ((touchAll || ft.Contains("FlagActive")) && dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chỉ nhận 0/1." });
                row.FlagActive = fa;
            }
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.SpecCode, row.ModelCode, row.QtyInv, row.FlagActive, message = "Cập nhật tồn kho tối thiểu thành công!" });
        }).RequireAuthorization();

        app.MapDelete("/api/mst/min-inventories/{specCode}", async (string specCode, string? modelCode, AppDbContext db, ITenantContext t) =>
        {
            var spec = (specCode ?? "").Trim();
            var mc = (modelCode ?? "").Trim();
            var q = db.MstMinInventories.Where(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (mc.Length > 0) q = q.Where(x => x.ModelCode == mc);
            var row = await q.FirstOrDefaultAsync();
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"Không tìm thấy SpecCode '{spec}'{(mc.Length > 0 ? $" / Model '{mc}'" : "")}." });
            db.MstMinInventories.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = spec, modelCode = row.ModelCode, message = "Đã xóa định mức tồn tối thiểu." });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmMst_DOATConditionCreate.cs — Mst_DOATCondition & Mst_DOATConditionDtl
        // =========================================================================
        app.MapGet("/api/mst/doat-conditions/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var paymentMethods = await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "PaymentMethod" && x.Status == "1")
                .OrderBy(x => x.Code).Select(x => new { pmtMethodNo = x.Code, pmtMethodName = x.Name }).ToListAsync();
            return Results.Ok(new { models, paymentMethods });
        }).RequireAuthorization();

        app.MapGet("/api/mst/doat-conditions", async (
            AppDbContext db, ITenantContext t, string? doatConditionCode, string? flagActive, int? page, int? pageSize) =>
        {
            var q = db.DOATConditions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(doatConditionCode))
            {
                var ptn = EscapeLike(doatConditionCode);
                q = q.Where(x => EF.Functions.Like(x.DOATConditionCode, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            var ordered = q.OrderByDescending(x => x.Id);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var ids = rows.Select(r => r.Id).ToList();
            var dtlCounts = (await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && ids.Contains(m.DOATConditionId))
                .Select(m => m.DOATConditionId).ToListAsync())
                .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

            var items = rows.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                x.DOATConditionCode,
                x.EffDateStart,
                x.EffDateEnd,
                x.FlagLXX,
                x.FlagLDC,
                x.FlagYCDT,
                x.FlagMapVIN,
                x.FlagDealerActive,
                x.FlagQCEndDate,
                x.FlagCQEndDate,
                x.FlagTaxPaymentDate,
                x.FlagDutyCompletePercent,
                x.FlagActive,
                detailCount = dtlCounts.TryGetValue(x.Id, out var c) ? c : 0,
                x.CreatedAt,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapGet("/api/mst/doat-conditions/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var head = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == c);
            if (head is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_DOATCondition_CheckDB_DOATConditionNotFound", message = $"Không tìm thấy mã điều kiện '{c}'." });

            var details = await db.DOATConditionModels.Where(x => x.OrgId == t.OrgId && x.DOATConditionId == head.Id)
                .OrderBy(x => x.ModelCode).ThenBy(x => x.PmtMethodNo)
                .Select(x => new { x.Id, x.ModelCode, x.PmtMethodNo, x.DutyCompletePercentFrom, x.DutyCompletePercentTo })
                .ToListAsync();
            return Results.Ok(new { head, details });
        }).RequireAuthorization();

        app.MapPost("/api/mst/doat-conditions", async (
            MstDoatConditionCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidEffDateStart", message = "Ngày bắt đầu hiệu lực bắt buộc nhập." });
            if (dto.EffDateEnd is null)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidEffDateEnd", message = "Ngày kết thúc hiệu lực bắt buộc nhập." });

            var start = dto.EffDateStart.Value.Date;
            var end = dto.EffDateEnd.Value.Date;
            if (start < DateTime.Now.Date)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidEffDateStartAfterSysDate", message = "Ngày bắt đầu hiệu lực không được nhỏ hơn hôm nay." });
            if (end < start)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidEffDateEndAfterEffDateStart", message = "Ngày kết thúc phải >= ngày bắt đầu." });

            var flagDutyPct = (dto.FlagDutyCompletePercent ?? "0").Trim() == "1";
            var details = (dto.Details ?? []).Where(d => !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();
            if (flagDutyPct && details.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_Input_DOATConditionDtlNotFound", message = "Khi bật FlagDutyCompletePercent phải có ít nhất 1 dòng chi tiết Model." });

            var validModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1").Select(m => m.ModelCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var validPmtMethods = (await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "PaymentMethod" && m.Status == "1").Select(m => m.Code).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var d in details)
            {
                var mc = d.ModelCode!.Trim().ToUpperInvariant();
                if (!validModels.Contains(mc))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstCarModelNotFound", message = $"Model '{mc}' không tồn tại hoặc ngừng hoạt động." });
                var pmt = (d.PmtMethodNo ?? "").Trim().ToUpperInvariant();
                if ((pmt.Length > 0 || flagDutyPct) && (pmt.Length == 0 || !validPmtMethods.Contains(pmt)))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_Input_DOATConditionDtlInvalid", message = $"Hình thức thanh toán '{pmt}' không tồn tại trong danh mục PaymentMethod." });
                if (d.DutyCompletePercentFrom < 0m || d.DutyCompletePercentFrom > 100m
                    || d.DutyCompletePercentTo < 0m || d.DutyCompletePercentTo > 100m
                    || d.DutyCompletePercentTo < d.DutyCompletePercentFrom)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidDutyCompleteVal", message = "% hoàn thành nghĩa vụ từ/đến phải nằm trong [0, 100] và đến >= từ." });
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var code = string.IsNullOrWhiteSpace(dto.DOATConditionCode)
                    ? $"DOAT{now:yyMMddHHmmss}"
                    : dto.DOATConditionCode.Trim().ToUpperInvariant();
                if (await db.DOATConditions.AnyAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == code))
                {
                    await RollbackSafeAsync(tx, db);
                    return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_CheckDB_DOATConditionExist", message = $"Mã điều kiện '{code}' đã tồn tại." });
                }

                var head = new DOATCondition
                {
                    OrgId = t.OrgId,
                    DOATConditionCode = code,
                    EffDateStart = start,
                    EffDateEnd = end,
                    FlagLXX = dto.FlagLXX == "0" ? "0" : "1",
                    FlagLDC = dto.FlagLDC == "0" ? "0" : "1",
                    FlagYCDT = dto.FlagYCDT == "0" ? "0" : "1",
                    FlagMapVIN = dto.FlagMapVIN == "0" ? "0" : "1",
                    FlagDealerActive = dto.FlagDealerActive == "0" ? "0" : "1",
                    FlagQCEndDate = dto.FlagQCEndDate == "1" ? "1" : "0",
                    FlagCQEndDate = dto.FlagQCEndDate == "1" ? "1" : "0",
                    FlagTaxPaymentDate = dto.FlagTaxPaymentDate == "1" ? "1" : "0",
                    FlagDutyCompletePercent = flagDutyPct ? "1" : "0",
                    FlagDutyComplete = flagDutyPct ? "1" : "0",
                    FlagModel = details.Count > 0 ? "1" : "0",
                    FlagActive = "1",
                    CreatedAt = now,
                    CreatedBy = actor,
                    LogLUDateTime = now,
                    LogLUBy = actor
                };
                db.DOATConditions.Add(head);
                await db.SaveChangesAsync();

                foreach (var d in details)
                {
                    db.DOATConditionModels.Add(new DOATConditionModel
                    {
                        OrgId = t.OrgId,
                        DOATConditionId = head.Id,
                        ModelCode = d.ModelCode!.Trim().ToUpperInvariant(),
                        PmtMethodNo = string.IsNullOrWhiteSpace(d.PmtMethodNo) ? null : d.PmtMethodNo.Trim().ToUpperInvariant(),
                        DutyCompletePercentFrom = d.DutyCompletePercentFrom,
                        DutyCompletePercentTo = d.DutyCompletePercentTo
                    });
                }

                db.DOATConditionHists.Add(new DOATConditionHist
                {
                    OrgId = t.OrgId,
                    DOATConditionCode = head.DOATConditionCode,
                    EffDateStart = head.EffDateStart,
                    EffDateEnd = head.EffDateEnd,
                    CreateDTime = head.CreatedAt,
                    CreateBy = head.CreatedBy,
                    FlagLXX = head.FlagLXX,
                    FlagLDC = head.FlagLDC,
                    FlagYCDT = head.FlagYCDT,
                    FlagMapVIN = head.FlagMapVIN,
                    FlagDealerActive = head.FlagDealerActive,
                    FlagQCEndDate = head.FlagQCEndDate,
                    FlagTaxPaymentDate = head.FlagTaxPaymentDate,
                    FlagDutyCompletePercent = head.FlagDutyCompletePercent,
                    CreateHstDateTime = now,
                    CreateHstBy = actor,
                    FlagActive = head.FlagActive,
                    LogLUDateTime = now,
                    LogLUBy = actor,
                    FunctionName = "MST_DOATCONDITION_ADD",
                    RefType = "ADD"
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { head.Id, head.DOATConditionCode, detailCount = details.Count, message = "Tạo mới điều kiện tạo LXX tự động thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/doat-conditions/{code}", async (
            string code, MstDoatConditionUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var head = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == c);
            if (head is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_DOATCondition_CheckDB_DOATConditionNotFound", message = $"Không tìm thấy mã điều kiện '{c}'." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            var actor = ActorOf(user);
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if ((touchAll || ft.Contains("EffDateEnd")) && dto.EffDateEnd is not null)
                {
                    if (dto.EffDateEnd.Value.Date < head.EffDateStart.Date)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Update_InvalidEffDateEndAfterEffDateStart", message = "Ngày kết thúc phải >= ngày bắt đầu." });
                    }
                    head.EffDateEnd = dto.EffDateEnd.Value.Date;
                }
                if ((touchAll || ft.Contains("FlagActive")) && dto.FlagActive is not null)
                {
                    var fa = dto.FlagActive.Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Mst_DOATCondition_Add_InvalidVal", message = "FlagActive chỉ nhận 0/1." });
                    }
                    head.FlagActive = fa;
                }
                head.LogLUDateTime = now;
                head.LogLUBy = actor;

                db.DOATConditionHists.Add(new DOATConditionHist
                {
                    OrgId = t.OrgId,
                    DOATConditionCode = head.DOATConditionCode,
                    EffDateStart = head.EffDateStart,
                    EffDateEnd = head.EffDateEnd,
                    CreateDTime = head.CreatedAt,
                    CreateBy = head.CreatedBy,
                    FlagLXX = head.FlagLXX,
                    FlagLDC = head.FlagLDC,
                    FlagYCDT = head.FlagYCDT,
                    FlagMapVIN = head.FlagMapVIN,
                    FlagDealerActive = head.FlagDealerActive,
                    FlagQCEndDate = head.FlagQCEndDate,
                    FlagTaxPaymentDate = head.FlagTaxPaymentDate,
                    FlagDutyCompletePercent = head.FlagDutyCompletePercent,
                    CreateHstDateTime = now,
                    CreateHstBy = actor,
                    FlagActive = head.FlagActive,
                    LogLUDateTime = now,
                    LogLUBy = actor
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { head.DOATConditionCode, head.EffDateEnd, head.FlagActive, message = "Cập nhật điều kiện DOAT thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmMst_DOATSettingTime.cs — Mst_DOATSettingTime
        // =========================================================================
        app.MapGet("/api/mst/doat-setting-times", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.DOATSettingTimes.Where(x => x.OrgId == t.OrgId)
                .OrderByDescending(x => x.Id).Take(200)
                .Select(x => new
                {
                    x.Id,
                    x.DOATSTNo,
                    x.FlagFirstRunTime,
                    x.FlagSecondRunTime,
                    x.FlagActive,
                    x.CreatedBy,
                    createDTime = x.CreatedAt,
                    x.LogLUDateTime,
                    x.LogLUBy
                }).ToListAsync();
            var active = items.FirstOrDefault(x => x.FlagActive == "1");
            return Results.Ok(new { count = items.Count, active, items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/doat-setting-times", async (
            MstDoatSettingTimeSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var actor = ActorOf(user);
            var now = DateTime.Now;
            var yyMM = now.ToString("yyMM", CultureInfo.InvariantCulture);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var counter = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == "Seq_DOATSTNo");
                if (counter is null)
                {
                    counter = new SeqCounter { OrgId = t.OrgId, SeqTableName = "Seq_DOATSTNo", LastValue = 0 };
                    db.SeqCounters.Add(counter);
                }
                counter.LastValue += 1;
                var no = $"{yyMM}DOATST{(counter.LastValue % 100000):00000}";

                var othersActive = await db.DOATSettingTimes.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").ToListAsync();
                foreach (var old in othersActive)
                {
                    old.FlagActive = "0";
                    old.LogLUDateTime = now;
                    old.LogLUBy = actor;
                }

                var row = new DOATSettingTime
                {
                    OrgId = t.OrgId,
                    DOATSTNo = no,
                    FlagFirstRunTime = dto.FlagFirstRunTime == "1" || dto.FlagFirstRunTime == "true" ? "1" : "0",
                    FlagSecondRunTime = dto.FlagSecondRunTime == "1" || dto.FlagSecondRunTime == "true" ? "1" : "0",
                    FlagActive = "1",
                    CreatedBy = actor,
                    CreatedAt = now,
                    LogLUDateTime = now,
                    LogLUBy = actor
                };
                db.DOATSettingTimes.Add(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { row.Id, row.DOATSTNo, row.FlagFirstRunTime, row.FlagSecondRunTime, row.FlagActive, row.CreatedBy, createDTime = row.CreatedAt, message = "Lưu thiết lập job chạy tự động LXX thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmUpdContractTypeForCar.cs — Car_Car / CarVinMaster
        // =========================================================================
        app.MapGet("/api/mst/upd-contract-type-for-car/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var contractTypes = await db.ContractTypeMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ContractType).Select(x => new { x.ContractType, x.ContractTypeDesc }).ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            return Results.Ok(new { contractTypes, models });
        }).RequireAuthorization();

        app.MapGet("/api/mst/upd-contract-type-for-car", async (
            AppDbContext db, ITenantContext t, string? carId, string? modelCode, string? contractType, int? page, int? pageSize) =>
        {
            var q = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var ptn = EscapeLike(carId.ToUpperInvariant());
                q = q.Where(x => EF.Functions.Like(x.VIN, ptn, "\\") || (x.CarId != null && EF.Functions.Like(x.CarId, ptn, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(contractType))
            {
                var ct = contractType.Trim();
                q = q.Where(x => x.ContractType == ct);
            }

            var ordered = q.OrderByDescending(x => x.LogLUDateTime).ThenBy(x => x.VIN);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var items = rows.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                carId = string.IsNullOrWhiteSpace(x.CarId) ? x.VIN : x.CarId,
                x.VIN,
                x.ModelCode,
                x.SpecCode,
                x.ColorCode,
                soCode = x.SOCode,
                x.ContractType,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/upd-contract-type-for-car/save", async (
            MstUpdContractTypeForCarDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Update_ContractTypeForCarX_Input_Car_CarTblNotFound", message = "Danh sách xe trống." });

            var rows = dto.Rows.Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Update_ContractTypeForCarX_Input_Car_CarTblInvalid", message = "Thiếu mã CarID/VIN." });

            var validTypes = (await db.ContractTypeMsts.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .Select(c => c.ContractType).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var allTypes = (await db.ContractTypeMsts.Where(c => c.OrgId == t.OrgId)
                .Select(c => c.ContractType).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rows)
            {
                var ct = (r.ContractTypeNew ?? r.ContractType ?? "").Trim();
                if (ct.Length == 0 || !allTypes.Contains(ct))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", message = $"Không tìm thấy loại hợp đồng '{ct}'." });
                if (!validTypes.Contains(ct))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_ContractType_CheckDB_FlagActiveNotMatch", message = $"Loại hợp đồng '{ct}' đã ngừng hoạt động." });
            }

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var ids = rows.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToHashSet();
                var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (ids.Contains(c.VIN) || (c.CarId != null && ids.Contains(c.CarId)))).ToListAsync();
                int updated = 0;
                foreach (var r in rows)
                {
                    var key = r.CarId!.Trim().ToUpperInvariant();
                    var car = cars.FirstOrDefault(c => string.Equals(c.VIN, key, StringComparison.OrdinalIgnoreCase) || string.Equals(c.CarId, key, StringComparison.OrdinalIgnoreCase));
                    if (car is null || car.FlagActive == "0")
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.Update_ContractTypeForCarX_Input_Car_CarTblInvalid", message = $"Xe '{key}' không tồn tại hoặc đã ngừng hoạt động." });
                    }
                    car.ContractType = (r.ContractTypeNew ?? r.ContractType ?? "").Trim();
                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = $"Đã cập nhật mã mẫu PLHĐ cho {updated} xe!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmParam.cs — Mst_Param (TCM_Sv)
        // =========================================================================
        app.MapGet("/api/mst/params/lookups", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scopedDealer = ResolveDealerScope(user, null);
            var dq = db.Dealers.Where(x => x.OrgId == t.OrgId && (x.FlagActive == "1" || x.Status == "1"));
            if (scopedDealer is not null) dq = dq.Where(x => x.DealerCode == scopedDealer);
            var dealers = await dq.OrderBy(x => x.DealerCode).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();
            var pq = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (scopedDealer is not null) pq = pq.Where(x => x.DealerCode == scopedDealer);
            var paramTypes = await pq.Select(x => x.ParamType).Distinct().OrderBy(x => x).ToListAsync();
            return Results.Ok(new { dealers, paramTypes });
        }).RequireAuthorization();

        app.MapGet("/api/mst/params", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? paramType, string? paramCode, int? page, int? pageSize) =>
        {
            var scopedDealer = ResolveDealerScope(user, dealerCode);
            var q = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (scopedDealer is not null) q = q.Where(x => x.DealerCode == scopedDealer);
            if (!string.IsNullOrWhiteSpace(paramType))
            {
                var pt = paramType.Trim();
                q = q.Where(x => x.ParamType == pt);
            }
            if (!string.IsNullOrWhiteSpace(paramCode))
            {
                var ptn = EscapeLike(paramCode);
                q = q.Where(x => EF.Functions.Like(x.ParamCode, ptn, "\\"));
            }
            var ordered = q.OrderBy(x => x.DealerCode).ThenBy(x => x.ParamType).ThenBy(x => x.ParamCode);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var items = rows.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                x.DealerCode,
                x.ParamType,
                x.ParamCode,
                x.ParamValue,
                x.Description,
                x.CreatedAt,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/params", async (
            MstParamSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scopedDealer = ResolveDealerScope(user, null);
            var reqDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (scopedDealer is not null && reqDealer.Length > 0 && !string.Equals(reqDealer, scopedDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotUpdate", message = $"Không được phép thêm tham số cho đại lý '{reqDealer}'." }, statusCode: 403);
            var dealer = scopedDealer ?? (reqDealer.Length > 0 ? reqDealer : "HTC");
            var ptype = (dto.ParamType ?? "").Trim();
            var pcode = (dto.ParamCode ?? "").Trim();
            if (ptype.Length == 0 || pcode.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Create", message = "ParamType và ParamCode bắt buộc nhập." });

            if (await db.MstParams.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ParamType == ptype && x.ParamCode == pcode))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_ParamCodeExist", message = $"Tham số ({dealer}, {ptype}, {pcode}) đã tồn tại." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var row = new MstParam
            {
                OrgId = t.OrgId,
                DealerCode = dealer,
                ParamType = ptype,
                ParamCode = pcode,
                ParamValue = dto.ParamValue?.Trim(),
                Description = dto.Description?.Trim(),
                CreatedAt = now,
                LogLUDateTime = now,
                LogLUBy = actor
            };
            db.MstParams.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ParamType, row.ParamCode, row.ParamValue, row.Description, message = "Thêm tham số thành công!" });
        }).RequireAuthorization();

        app.MapPut("/api/mst/params/{dealerCode}/{paramCode}", async (
            string dealerCode, string paramCode, MstParamSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var requestedDc = (dealerCode ?? "").Trim().ToUpperInvariant();
            var scopedDealer = ResolveDealerScope(user, null);
            if (scopedDealer is not null && !string.Equals(requestedDc, scopedDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotUpdate", message = $"Không được phép sửa tham số của đại lý '{requestedDc}'." }, statusCode: 403);
            var dc = requestedDc;
            var pc = (paramCode ?? "").Trim();
            var row = await db.MstParams.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DealerCode == dc && x.ParamCode == pc
                && (string.IsNullOrWhiteSpace(dto.ParamType) || x.ParamType == dto.ParamType.Trim()));
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Param_NotExist", message = $"Không tìm thấy tham số ({dc}, {pc})." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            if ((touchAll || ft.Contains("ParamValue")) && dto.ParamValue is not null)
                row.ParamValue = dto.ParamValue.Trim();
            if ((touchAll || ft.Contains("Description")) && dto.Description is not null)
                row.Description = dto.Description.Trim();
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ParamType, row.ParamCode, row.ParamValue, row.Description, message = "Cập nhật tham số thành công!" });
        }).RequireAuthorization();

        app.MapDelete("/api/mst/params/{dealerCode}/{paramCode}", async (
            string dealerCode, string paramCode, string? paramType, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var requestedDc = (dealerCode ?? "").Trim().ToUpperInvariant();
            var scopedDealer = ResolveDealerScope(user, null);
            if (scopedDealer is not null && !string.Equals(requestedDc, scopedDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotUpdate", message = $"Không được phép xóa tham số của đại lý '{requestedDc}'." }, statusCode: 403);
            var dc = requestedDc;
            var pc = (paramCode ?? "").Trim();
            var row = await db.MstParams.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DealerCode == dc && x.ParamCode == pc
                && (string.IsNullOrWhiteSpace(paramType) || x.ParamType == paramType.Trim()));
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Param_NotExist", message = $"Không tìm thấy tham số ({dc}, {pc})." });
            db.MstParams.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = pc, dealerCode = dc, message = "Đã xóa tham số." });
        }).RequireAuthorization();

        // =========================================================================
        // 12 & 13. FrmInvoiceID_HTCLD.cs & FrmInvoiceID_TCG.cs — Mst_InvoiceID
        // =========================================================================
        app.MapGet("/api/mst/invoice-ids", async (
            AppDbContext db, ITenantContext t, string? type, string? invoiceIdCode, string? flagActive, int? page, int? pageSize) =>
        {
            var q = db.InvoiceIDs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type))
            {
                var tp = type.Trim().ToUpperInvariant();
                if (tp == "HTCLD")
                    q = q.Where(x => x.InvoiceIDType == "HTCLD" || x.InvoiceIDType == "HTCVN");
                else
                    q = q.Where(x => x.InvoiceIDType == tp);
            }
            if (!string.IsNullOrWhiteSpace(invoiceIdCode))
            {
                var ptn = EscapeLike(invoiceIdCode);
                q = q.Where(x => EF.Functions.Like(x.InvoiceIDCode, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            var ordered = q.OrderByDescending(x => x.Id);
            var total = await ordered.CountAsync();
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var rows = await ordered.Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var items = rows.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                x.InvoiceIDCode,
                x.InvoiceIDType,
                x.EffectiveDate,
                x.FlagActive,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/mst/invoice-ids", async (
            MstInvoiceIdCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (!await CheckHtcDirectAsync(db, t.OrgId, user))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerInvalidFlagDirect", message = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được phép tạo số hiệu hóa đơn." });

            var tp = (dto.InvoiceIDType ?? "").Trim().ToUpperInvariant();
            if (tp is not ("HTC" or "HTCLD" or "HTCVN" or "TCG"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_InvoiceIDCreate_InvalidInvoiceIDType", message = "InvoiceIDType phải là HTC | HTCLD | HTCVN | TCG." });

            var code = (dto.InvoiceIDCode ?? "").Trim();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "ErrHTC.Mst_InvoiceIDCreate_InvalidstrInvoiceIDCode", message = "Số hiệu hóa đơn phải có tối thiểu 5 ký tự." });

            var effParsed = ParseFlexibleDate(dto.EffectiveDate);
            if (effParsed is null)
                return Results.BadRequest(new { error = "ErrHTC.Mst_InvoiceIDCreate", message = "Ngày hiệu lực bắt buộc nhập đúng định dạng (yyyy-MM-dd)." });

            var eff = effParsed.Value.Date;
            if (eff < DateTime.Now.Date)
                return Results.BadRequest(new { error = "ErrHTC.Mst_InvoiceIDCreate_InvalidInvoiceIDType", message = "Ngày hiệu lực không được ở quá khứ." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (await db.InvoiceIDs.AnyAsync(x => x.OrgId == t.OrgId && x.InvoiceIDType == tp && x.InvoiceIDCode == code))
                {
                    await RollbackSafeAsync(tx, db);
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Mst_InvoiceIDExist", message = $"Số hiệu '{code}' ({tp}) đã tồn tại." });
                }

                // Tự động tắt FlagActive = "0" các bản ghi cũ cùng InvoiceIDType (Biz.HTC.WH.cs:115678-115690)
                var prevActives = await db.InvoiceIDs
                    .Where(x => x.OrgId == t.OrgId && x.InvoiceIDType == tp && x.FlagActive == "1")
                    .ToListAsync();
                foreach (var prev in prevActives)
                {
                    prev.FlagActive = "0";
                    prev.LogLUDateTime = now;
                    prev.LogLUBy = actor;
                }

                var row = new InvoiceID
                {
                    OrgId = t.OrgId,
                    InvoiceIDCode = code,
                    InvoiceIDType = tp,
                    EffectiveDate = eff,
                    FlagActive = "1",
                    CreatedDate = now,
                    CreatedBy = actor,
                    LogLUDateTime = now,
                    LogLUBy = actor,
                    CreatedAt = now
                };
                db.InvoiceIDs.Add(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { row.Id, row.InvoiceIDCode, row.InvoiceIDType, row.EffectiveDate, row.FlagActive, deactivatedCount = prevActives.Count, message = "Thêm mới số hiệu hóa đơn thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/invoice-ids/{type}/{code}", async (
            string type, string code, MstInvoiceIdPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var tp = type.Trim().ToUpperInvariant();
            var cd = code.Trim();
            var row = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDType == tp && x.InvoiceIDCode == cd);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", message = $"Không tìm thấy số hiệu '{cd}' ({tp})." });

            var ft = ParseFtCols(dto.FtColsUpd);
            var touchAll = ft.Count == 0;
            if ((touchAll || ft.Contains("FlagActive")) && dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_InvoiceIDCreate_InvalidInvoiceIDType", message = "FlagActive chỉ nhận 0/1." });
                row.FlagActive = fa;
            }
            if ((touchAll || ft.Contains("EffectiveDate")) && !string.IsNullOrWhiteSpace(dto.EffectiveDate))
            {
                var eff = ParseFlexibleDate(dto.EffectiveDate);
                if (eff is not null) row.EffectiveDate = eff.Value.Date;
            }
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = ActorOf(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.InvoiceIDCode, row.InvoiceIDType, row.EffectiveDate, row.FlagActive, message = "Cập nhật số hiệu hóa đơn thành công!" });
        }).RequireAuthorization();

        app.MapDelete("/api/mst/invoice-ids/{type}/{code}", async (string type, string code, AppDbContext db, ITenantContext t) =>
        {
            var tp = type.Trim().ToUpperInvariant();
            var cd = code.Trim();
            var row = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDType == tp && x.InvoiceIDCode == cd);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", message = $"Không tìm thấy số hiệu '{cd}' ({tp})." });
            db.InvoiceIDs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = cd, type = tp, message = "Đã xóa số hiệu hóa đơn." });
        }).RequireAuthorization();

        // =========================================================================
        // 14. FrmUpdateSupport.cs — Support cập nhật KH & biển số trên DLS_Deal
        // =========================================================================
        app.MapGet("/api/mst/update-support/deals", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealNo, string? dealerCode, string? carId) =>
        {
            var scopedDealer = ResolveDealerScope(user, dealerCode);
            var dq = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (scopedDealer is not null) dq = dq.Where(x => x.DealerCode == scopedDealer);
            if (!string.IsNullOrWhiteSpace(dealNo))
            {
                var ptn = EscapeLike(dealNo.ToUpperInvariant());
                dq = dq.Where(x => EF.Functions.Like(x.DealNo, ptn, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var carPtn = EscapeLike(carId.Trim().ToUpperInvariant());
                dq = dq.Where(d => db.DealerDealDetails.Any(l =>
                    l.OrgId == t.OrgId
                    && l.DealId == d.Id
                    && (EF.Functions.Like(l.CarId, carPtn, "\\") || (l.VIN != null && EF.Functions.Like(l.VIN, carPtn, "\\")))));
            }
            var deals = await dq.OrderByDescending(x => x.Id).Take(200).AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToList();
            var dtls = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            var dtlByDeal = dtls.GroupBy(x => x.DealId).ToDictionary(g => g.Key, g => g.ToList());

            var items = deals.Select(d =>
            {
                dtlByDeal.TryGetValue(d.Id, out var lines);
                lines ??= [];
                return new
                {
                    d.Id,
                    d.DealNo,
                    d.DealerCode,
                    d.CustomerCodeBuyer,
                    d.CustomerCodeHolder,
                    d.CustomerCodeDriver,
                    d.DealDate,
                    d.LogLUDateTime,
                    d.LogLUBy,
                    details = lines.Select(l => new { l.Id, l.CarId, l.VIN, l.PlateNo, l.CusInvoiceNo }).ToList()
                };
            }).ToList();

            var cq = db.DealerCustomers.Where(c => c.OrgId == t.OrgId);
            if (scopedDealer is not null) cq = cq.Where(c => c.DealerCode == scopedDealer);
            var customers = await cq.OrderBy(c => c.CustomerCode).Take(200)
                .Select(c => new { c.CustomerCode, c.FullName, c.DealerCode, c.PhoneNo }).ToListAsync();

            return Results.Ok(new { count = items.Count, items, customers });
        }).RequireAuthorization();

        app.MapPost("/api/mst/update-support/deal-customer", async (
            MstSupportDealCustomerBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = "Chưa có dữ liệu giao dịch để cập nhật." });

            var scopedDealer = ResolveDealerScope(user, null);
            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int updated = 0;
                foreach (var r in dto.Rows)
                {
                    var dealNo = (r.DealNo ?? "").Trim();
                    var deal = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == dealNo);
                    if (deal is null)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Không tìm thấy giao dịch '{dealNo}'." });
                    }
                    if (string.Equals(deal.FlagInitDeal, "1", StringComparison.Ordinal))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Giao dịch '{dealNo}' là giao dịch khởi tạo (FlagInitDeal=1), không được sửa." });
                    }
                    if (scopedDealer is not null && !string.Equals(deal.DealerCode, scopedDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Giao dịch '{dealNo}' không thuộc đại lý hiện tại." });
                    }
                    if (!string.IsNullOrWhiteSpace(r.CustomerCodeBuyer))
                    {
                        var cb = r.CustomerCodeBuyer.Trim();
                        if (!await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cb))
                        {
                            await RollbackSafeAsync(tx, db);
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_CustomerNotFound", message = $"Không tìm thấy khách hàng mua '{cb}'." });
                        }
                        deal.CustomerCodeBuyer = cb;
                    }
                    if (r.CustomerCodeHolder is not null)
                    {
                        var ch = r.CustomerCodeHolder.Trim();
                        if (ch.Length > 0 && !await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == ch))
                        {
                            await RollbackSafeAsync(tx, db);
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_CustomerNotFound", message = $"Không tìm thấy khách hàng đứng tên '{ch}'." });
                        }
                        deal.CustomerCodeHolder = ch;
                    }
                    if (r.CustomerCodeDriver is not null)
                    {
                        var cd = r.CustomerCodeDriver.Trim();
                        if (cd.Length > 0 && !await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cd))
                        {
                            await RollbackSafeAsync(tx, db);
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_CustomerNotFound", message = $"Không tìm thấy người lái '{cd}'." });
                        }
                        deal.CustomerCodeDriver = cd;
                    }
                    deal.LogLUDateTime = now;
                    deal.LogLUBy = actor;
                    updated++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = $"Cập nhật thông tin khách hàng cho {updated} giao dịch thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/mst/update-support/deal-plateno", async (
            MstSupportDealPlateNoBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealDetailNotFound", message = "Chưa có dữ liệu biển số để cập nhật." });

            var scopedDealer = ResolveDealerScope(user, null);
            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int updated = 0;
                foreach (var r in dto.Rows)
                {
                    var dealNo = (r.DealNo ?? "").Trim();
                    var carId = (r.CarId ?? "").Trim();
                    var deal = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == dealNo);
                    if (deal is null)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Không tìm thấy giao dịch '{dealNo}'." });
                    }
                    if (string.Equals(deal.FlagInitDeal, "1", StringComparison.Ordinal))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Giao dịch '{dealNo}' là giao dịch khởi tạo (FlagInitDeal=1), không được sửa." });
                    }
                    if (scopedDealer is not null && !string.Equals(deal.DealerCode, scopedDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", message = $"Giao dịch '{dealNo}' không thuộc đại lý hiện tại." });
                    }
                    var dtl = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == deal.Id && x.CarId == carId);
                    if (dtl is null)
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_DealerSalesDealDetailNotFound", message = $"Không tìm thấy xe '{carId}' trong giao dịch '{dealNo}'." });
                    }
                    var dtlCarId = dtl.CarId;
                    var dtlVin = string.IsNullOrWhiteSpace(dtl.VIN) ? null : dtl.VIN;
                    var carQ = db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == t.OrgId);
                    carQ = dtlVin is not null
                        ? carQ.Where(c => c.CarId == dtlCarId || c.VIN == dtlCarId || c.VIN == dtlVin)
                        : carQ.Where(c => c.CarId == dtlCarId || c.VIN == dtlCarId);
                    var carRow = await carQ.FirstOrDefaultAsync();
                    if (carRow is null || !string.Equals(carRow.FlagActive, "1", StringComparison.Ordinal))
                    {
                        await RollbackSafeAsync(tx, db);
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarCarIdNotFound", message = $"Xe '{carId}' không tồn tại trong CarVinMasters hoặc đã ngừng hoạt động." });
                    }
                    dtl.PlateNo = (r.PlateNo ?? "").Trim().ToUpperInvariant();
                    deal.LogLUDateTime = now;
                    deal.LogLUBy = actor;
                    updated++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = $"Cập nhật biển số cho {updated} xe thành công!" });
            }
            catch
            {
                await RollbackSafeAsync(tx, db);
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 15. FrmChangePassword.cs — Sys_User (redact mật khẩu 100%)
        // =========================================================================
        app.MapGet("/api/mst/change-password/profile", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userCode) =>
        {
            var actorCode = ActorOf(user).Trim().ToUpperInvariant();
            var isAdmin = IsSysAdmin(user);
            var code = (string.IsNullOrWhiteSpace(userCode) ? actorCode : userCode).Trim().ToUpperInvariant();
            if (!isAdmin && !string.Equals(code, actorCode, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrHTC.CommonAppData_SysUserNotAdmin", message = "Không có quyền xem hồ sơ người dùng khác." }, statusCode: 403);

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (u is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_SysUserNotFound", message = $"Không tìm thấy người dùng '{code}'." });

            return Results.Ok(new { found = true, isSysAdmin = isAdmin, profile = new { u.UserCode, u.UserName, u.DealerCode, u.FlagActive } });
        }).RequireAuthorization();

        app.MapPost("/api/mst/change-password", async (
            MstChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var actorCode = ActorOf(user).Trim().ToUpperInvariant();
            var isAdmin = IsSysAdmin(user);
            var code = (string.IsNullOrWhiteSpace(dto.UserCode) ? actorCode : dto.UserCode).Trim().ToUpperInvariant();
            if (!isAdmin && !string.Equals(code, actorCode, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrHTC.CommonAppData_SysUserNotAdmin", message = "Chỉ quản trị viên mới được đổi mật khẩu của người dùng khác." }, statusCode: 403);

            var oldPwd = dto.CurrentPassword ?? "";
            var newPwd = dto.NewPassword ?? "";
            var confirmPwd = dto.ConfirmPassword ?? "";

            if (oldPwd.Length == 0 || newPwd.Length == 0 || confirmPwd.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonChangeUserPassword", message = "Vui lòng nhập đầy đủ mật khẩu hiện tại, mật khẩu mới và xác nhận." });

            if (newPwd.Length < 6 || newPwd.Length > 30)
                return Results.BadRequest(new { error = "ErrHTC.CommonChangeUserPassword", message = "Mật khẩu mới phải từ 6 đến 30 ký tự." });

            if (!string.Equals(newPwd, confirmPwd, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "ErrHTC.CommonChangeUserPassword", message = "Mật khẩu xác nhận không khớp." });

            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_SysUserNotFound", message = $"Không tìm thấy người dùng '{code}'." });

            if (!string.Equals(row.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_SysUserInvalidFlagActive", message = $"Tài khoản '{code}' đã ngừng hoạt động (FlagActive != 1)." });

            if (!string.Equals(row.UserPasswordHash, HashPwd(oldPwd), StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrHTC.CommonChangeUserPassword_InvalidPasswordOld", message = "Mật khẩu hiện tại không đúng." });

            row.UserPasswordHash = HashPwd(newPwd);
            await db.SaveChangesAsync();
            return Results.Ok(new { userCode = row.UserCode, changed = true, message = "Đổi mật khẩu thành công!" });
        }).RequireAuthorization();
    }
}

public sealed record MstAutoMapVinDistSumRowDto(string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);
public sealed record MstAutoMapVinDistSumSaveDto(string? FlagIsDelete, List<MstAutoMapVinDistSumRowDto>? Rows);

public sealed record MstAutoMapVinStorageRateRowDto(string? StorageCode, string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);
public sealed record MstAutoMapVinStorageRateSaveDto(string? FlagIsDelete, List<MstAutoMapVinStorageRateRowDto>? Rows);

public sealed record MstConfigMapVinHeadUpdDto(DateTime? EffDateEnd, string? FlagActive, string? FtColsUpd);
public sealed record MstConfigMapVinDtlRowDto(string? DCPType, decimal? ValPmtDepositPercentFrom, decimal? ValPmtDepositPercentTo, string? FlagIsExistGuarantee, string? FlagActive);
public sealed record MstConfigMapVinCreateDto(string? CfgATMVIpCode, string? ModelCode, DateTime? EffDateStart, List<MstConfigMapVinDtlRowDto>? Rows);

public sealed record MstTcgCarPriceRowDto(string? Action, string? SOType, string? SpecCode, string? EffectiveDate, decimal? Price, decimal? UnitPrice, string? FlagActive, string? Remark);
public sealed record MstTcgCarPriceSaveDto(List<MstTcgCarPriceRowDto>? Rows);
public sealed record MstTcgCarPricePatchDto(decimal? Price, decimal? UnitPrice, string? FlagActive, string? Remark, string? FtColsUpd);

public sealed record MstUpdateSalesManDto(
    string? DepartmentCode, string? SMType, string? SMName, string? SMGender, string? SMDateOfBirth,
    string? SMPhoneNo, string? SMEmail, string? SMAddress, string? ProvinceCode,
    string? SMPosition, string? SMPositionCode, string? QualificationCode, string? SMSpecialized,
    string? CertificateCode, string? SMYearExperence, string? StartDate, string? EndDate,
    string? SMStatus, string? SMReason, string? SMDesc, string? SMHyundaiCode, string? IdentityCardNo,
    string? WebsiteLink, string? FacebookLink, string? FanpageLink, string? GroupLink, string? ZaloLink,
    string? AccountHTA, string? BDHStatus, string? QualityRank, string? FtColsUpd);

public sealed record MstMinInventoryRowDto(string? SpecCode, string? ModelCode, decimal? QtyInv, string? FlagActive, string? FtColsUpd);
public sealed record MstMinInventoryBatchDto(List<MstMinInventoryRowDto>? Rows);

public sealed record MstDoatConditionDtlDto(string? ModelCode, string? PmtMethodNo, decimal DutyCompletePercentFrom, decimal DutyCompletePercentTo);
public sealed record MstDoatConditionCreateDto(
    string? DOATConditionCode, DateTime? EffDateStart, DateTime? EffDateEnd,
    string? FlagLXX, string? FlagLDC, string? FlagYCDT, string? FlagMapVIN,
    string? FlagDealerActive, string? FlagQCEndDate, string? FlagTaxPaymentDate, string? FlagDutyCompletePercent,
    List<MstDoatConditionDtlDto>? Details);
public sealed record MstDoatConditionUpdateDto(DateTime? EffDateEnd, string? FlagActive, string? FtColsUpd);

public sealed record MstDoatSettingTimeSaveDto(string? FlagFirstRunTime, string? FlagSecondRunTime);

public sealed record MstUpdContractTypeForCarRowDto(string? CarId, string? ContractType, string? ContractTypeNew);
public sealed record MstUpdContractTypeForCarDto(List<MstUpdContractTypeForCarRowDto>? Rows);

public sealed record MstParamSaveDto(string? DealerCode, string? ParamType, string? ParamCode, string? ParamValue, string? Description, string? FtColsUpd);

public sealed record MstInvoiceIdCreateDto(string? InvoiceIDCode, string? InvoiceIDType, string? EffectiveDate);
public sealed record MstInvoiceIdPatchDto(string? EffectiveDate, string? FlagActive, string? FtColsUpd);

public sealed record MstSupportDealCustomerRowDto(string? DealNo, string? CustomerCodeBuyer, string? CustomerCodeHolder, string? CustomerCodeDriver);
public sealed record MstSupportDealCustomerBatchDto(List<MstSupportDealCustomerRowDto>? Rows);
public sealed record MstSupportDealPlateNoRowDto(string? DealNo, string? CarId, string? PlateNo);
public sealed record MstSupportDealPlateNoBatchDto(List<MstSupportDealPlateNoRowDto>? Rows);

public sealed record MstChangePasswordDto(string? UserCode, string? CurrentPassword, string? NewPassword, string? ConfirmPassword);
