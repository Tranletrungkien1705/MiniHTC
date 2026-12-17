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
/// MiniHTC Mod-Master Wave 4 — port 1:1 12 màn danh mục Master / Cấu hình / Mô hình xe từ 2010.HTC & 2021.1.VinaCoreDMS.
/// Đăng ký từ <see cref="MasterModuleEndpoints.MapMasterModuleEndpoints"/> để giữ 0 dòng chạm Program.cs.
/// </summary>
public static class MasterModuleWave4Endpoints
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

    private static (int Page, int PageSize, int Skip) NormalizePage(int? page, int? pageSize)
    {
        var p = page is > 0 ? page.Value : 1;
        var ps = pageSize is > 0 and <= 500 ? pageSize.Value : 50;
        return (p, ps, (p - 1) * ps);
    }

    private static void AddParam(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private static DbCommand CreateCmd(DbConnection conn, IDbContextTransaction? tx = null)
    {
        var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx.GetDbTransaction();
        return cmd;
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
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave4Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static string? ResolveDealerScopeW4(ClaimsPrincipal user, string? requestedDealer)
    {
        var isAdmin = user.IsInRole("admin")
            || string.Equals(user.FindFirst("role")?.Value, "admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(user.FindFirst("FlagSysAdmin")?.Value, "1", StringComparison.Ordinal);
        var claimDealer = user.FindFirst("dealerCode")?.Value
            ?? user.FindFirst("dealer_code")?.Value
            ?? user.FindFirst("DealerCode")?.Value;
        if (!isAdmin && !string.IsNullOrWhiteSpace(claimDealer))
            return claimDealer.Trim().ToUpperInvariant();
        return string.IsNullOrWhiteSpace(requestedDealer) ? null : requestedDealer.Trim().ToUpperInvariant();
    }

    private static async Task SyncMasterCatalogAsync(
        AppDbContext db, Guid orgId, string category, string code, string name, string status, bool delete = false)
    {
        var row = await db.Masters.FirstOrDefaultAsync(x => x.OrgId == orgId && x.Category == category && x.Code == code);
        if (delete)
        {
            if (row is not null) db.Masters.Remove(row);
            return;
        }
        if (row is null)
        {
            db.Masters.Add(new MasterItem
            {
                OrgId = orgId,
                Category = category,
                Code = code,
                Name = name,
                Status = status,
                CreatedAt = DateTime.Now
            });
        }
        else
        {
            row.Name = name;
            row.Status = status;
        }
    }

    /// <summary>
    /// Đảm bảo schema SQLite/Postgres idempotent và seed nền tối thiểu cho 12 màn danh mục Wave 4.
    /// </summary>
    internal static async Task EnsureMasterWave4SchemaAndSeedAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsNpgsql())
        {
            var pgSqls = new[]
            {
                "CREATE TABLE IF NOT EXISTS public.\"MstProvinces\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ProvinceCode\" text NOT NULL DEFAULT '', \"ProvinceName\" text NULL, \"AreaCode\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstDistricts\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ProvinceCode\" text NOT NULL DEFAULT '', \"DistrictCode\" text NOT NULL DEFAULT '', \"DistrictName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstDealerTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealerType\" text NOT NULL DEFAULT '', \"DealerTypeName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstCustomerBases\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CustomerBaseCode\" text NOT NULL DEFAULT '', \"CustomerBaseName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDate\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstCarCancelTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CarCancelType\" text NOT NULL DEFAULT '', \"CarCancelTypeName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstContractCancelTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ContractUpdateType\" text NOT NULL DEFAULT '', \"ContractUpdateTypeName\" text NULL, \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "CREATE TABLE IF NOT EXISTS public.\"MstCarModels\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ModelCode\" text NOT NULL DEFAULT '', \"ModelProductionCode\" text NULL, \"ModelName\" text NULL, \"FlagBusinessPlan\" text NOT NULL DEFAULT '1', \"FlagActive\" text NOT NULL DEFAULT '1', \"QuotaDate\" timestamp NULL, \"CreatedDate\" timestamp NULL DEFAULT now(), \"CreatedBy\" text NULL, \"LogLUDateTime\" timestamp NULL DEFAULT now(), \"LogLUBy\" text NULL)",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"AreaCode\" text NULL",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"FlagActive\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"CreatedBy\" text NULL",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"MstProvinces\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"MstDistricts\" ADD COLUMN IF NOT EXISTS \"FlagActive\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"MstDistricts\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"MstDistricts\" ADD COLUMN IF NOT EXISTS \"CreatedBy\" text NULL",
                "ALTER TABLE public.\"MstDistricts\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"MstDistricts\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"SalesManTypeCertificates\" ADD COLUMN IF NOT EXISTS \"CertificateName\" text NULL",
                "ALTER TABLE public.\"SalesManTypeCertificates\" ADD COLUMN IF NOT EXISTS \"FlagActive\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"SalesManTypeCertificates\" ADD COLUMN IF NOT EXISTS \"LogLUDate\" timestamp NULL",
                "ALTER TABLE public.\"SalesManTypeCertificates\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL"
            };
            foreach (var sql in pgSqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave4Endpoints non-critical fallback: {ex.Message}"); }
            }
        }
        else if (db.Database.IsSqlite())
        {
            var sqliteCreates = new[]
            {
                "CREATE TABLE IF NOT EXISTS \"MstProvinces\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ProvinceCode\" TEXT NOT NULL DEFAULT '', \"ProvinceName\" TEXT NULL, \"AreaCode\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstDistricts\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ProvinceCode\" TEXT NOT NULL DEFAULT '', \"DistrictCode\" TEXT NOT NULL DEFAULT '', \"DistrictName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstDealerTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealerType\" TEXT NOT NULL DEFAULT '', \"DealerTypeName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstCustomerBases\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CustomerBaseCode\" TEXT NOT NULL DEFAULT '', \"CustomerBaseName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDate\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstCarCancelTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CarCancelType\" TEXT NOT NULL DEFAULT '', \"CarCancelTypeName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstContractCancelTypes\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ContractUpdateType\" TEXT NOT NULL DEFAULT '', \"ContractUpdateTypeName\" TEXT NULL, \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                "CREATE TABLE IF NOT EXISTS \"MstCarModels\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ModelCode\" TEXT NOT NULL DEFAULT '', \"ModelProductionCode\" TEXT NULL, \"ModelName\" TEXT NULL, \"FlagBusinessPlan\" TEXT NOT NULL DEFAULT '1', \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"QuotaDate\" TEXT NULL, \"CreatedDate\" TEXT NULL, \"CreatedBy\" TEXT NULL, \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)"
            };
            foreach (var sql in sqliteCreates)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] MasterModuleWave4Endpoints non-critical fallback: {ex.Message}"); }
            }

            await EnsureSqliteColumnAsync(db, "MstProvinces", "AreaCode", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstProvinces", "FlagActive", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "MstProvinces", "CreatedDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstProvinces", "CreatedBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstProvinces", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstProvinces", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstDistricts", "FlagActive", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "MstDistricts", "CreatedDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstDistricts", "CreatedBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstDistricts", "LogLUDateTime", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "MstDistricts", "LogLUBy", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesManTypeCertificates", "CertificateName", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesManTypeCertificates", "FlagActive", "TEXT NOT NULL DEFAULT '1'");
            await EnsureSqliteColumnAsync(db, "SalesManTypeCertificates", "LogLUDate", "TEXT NULL");
            await EnsureSqliteColumnAsync(db, "SalesManTypeCertificates", "LogLUBy", "TEXT NULL");
        }

        var orgId = TenantContext.DefaultOrgId;
        var now = DateTime.Now;

        // Seed nền không ghi đè dữ liệu sẵn có
        if (!await db.Areas.AnyAsync(x => x.OrgId == orgId))
        {
            db.Areas.AddRange(
                new Area { OrgId = orgId, AreaCode = "MB", AreaName = "Miền Bắc", Level = 1, Status = "1", CreatedDate = now, CreatedBy = "system" },
                new Area { OrgId = orgId, AreaCode = "MN", AreaName = "Miền Nam", Level = 1, Status = "1", CreatedDate = now, CreatedBy = "system" }
            );
        }

        if (!await db.MstProvinces.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstProvinces.AddRange(
                new MstProvince { OrgId = orgId, ProvinceCode = "01", ProvinceName = "Hà Nội", AreaCode = "MB", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstProvince { OrgId = orgId, ProvinceCode = "79", ProvinceName = "TP. Hồ Chí Minh", AreaCode = "MN", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.MstDistricts.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstDistricts.AddRange(
                new MstDistrict { OrgId = orgId, ProvinceCode = "01", DistrictCode = "0", DistrictName = "Hà Nội", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstDistrict { OrgId = orgId, ProvinceCode = "01", DistrictCode = "001", DistrictName = "Quận Ba Đình", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstDistrict { OrgId = orgId, ProvinceCode = "79", DistrictCode = "0", DistrictName = "TP. Hồ Chí Minh", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstDistrict { OrgId = orgId, ProvinceCode = "79", DistrictCode = "760", DistrictName = "Quận 1", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.CarSpecs.AnyAsync(x => x.OrgId == orgId))
        {
            db.CarSpecs.AddRange(
                new CarSpec { OrgId = orgId, SpecCode = "ACC15AT", ModelCode = "ACCENT", SpecDesc = "Accent 1.5 AT Đặc biệt", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new CarSpec { OrgId = orgId, SpecCode = "SNT25AT", ModelCode = "SANTA", SpecDesc = "Santa Fe 2.5 AT", FlagActive = "1", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.MstCarColors.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstCarColors.AddRange(
                new MstCarColor
                {
                    OrgId = orgId, ModelCode = "ACCENT", ColorCode = "WHT", ColorExtType = "SOLID",
                    ColorExtCode = "PW6", ColorExtName = "Polar White", ColorExtNameVN = "Trắng",
                    ColorIntCode = "BLK", ColorIntName = "Black", ColorIntNameVN = "Đen",
                    ColorFee = 0m, FlagActive = "1", Remark = "Màu tiêu chuẩn",
                    CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system"
                },
                new MstCarColor
                {
                    OrgId = orgId, ModelCode = "SANTA", ColorCode = "BLK", ColorExtType = "METALLIC",
                    ColorExtCode = "ABT", ColorExtName = "Abyss Black", ColorExtNameVN = "Đen ánh kim",
                    ColorIntCode = "BRN", ColorIntName = "Brown", ColorIntNameVN = "Nâu",
                    ColorFee = 5000000m, FlagActive = "1", Remark = "Màu đặc biệt",
                    CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system"
                }
            );
        }

        if (!await db.MstCarColorSpecs.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstCarColorSpecs.AddRange(
                new MstCarColorSpec { OrgId = orgId, ModelCode = "ACCENT", ColorCode = "WHT", SpecCode = "ACC15AT", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" },
                new MstCarColorSpec { OrgId = orgId, ModelCode = "SANTA", ColorCode = "BLK", SpecCode = "SNT25AT", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.MstSettingRunJobs.AnyAsync(x => x.OrgId == orgId))
        {
            db.MstSettingRunJobs.Add(new MstSettingRunJob
            {
                OrgId = orgId,
                JobCode = "AUTO_APPRORD_AMPLITUDEAPPRORD",
                JobName = "Duyệt đơn hàng dự kiến",
                FlagActive = "1",
                CreatedDate = now,
                CreatedBy = "system",
                LogLUDateTime = now,
                LogLUBy = "system",
                UpdatedAt = now
            });
        }

        if (!await db.MstParams.AnyAsync(x => x.OrgId == orgId && x.ParamType == "MCC"))
        {
            db.MstParams.AddRange(
                new MstParam { OrgId = orgId, DealerCode = "DL01", ParamCode = "MCC", ParamType = "MCC", ParamValue = "FIFO", Description = "Phương pháp tính giá vốn xuất kho", CreatedAt = now, LogLUDateTime = now, LogLUBy = "system" },
                new MstParam { OrgId = orgId, DealerCode = "DL01", ParamCode = "DateMCC", ParamType = "MCC", ParamValue = "", Description = "Thời điểm tính giá vốn bình quân", CreatedAt = now, LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!await db.SalesManTypes.AnyAsync(x => x.OrgId == orgId))
        {
            db.SalesManTypes.AddRange(
                new SalesManType { OrgId = orgId, SMType = "TVBH", SMTypeName = "Tư vấn bán hàng", DepartmentCode = "KD", FlagActive = "1" },
                new SalesManType { OrgId = orgId, SMType = "ADMIN", SMTypeName = "Admin bán hàng", DepartmentCode = "KD", FlagActive = "1" }
            );
        }

        if (!await db.Dealers.AnyAsync(x => x.OrgId == orgId))
        {
            db.Dealers.Add(new Dealer { OrgId = orgId, DealerCode = "DL01", DealerName = "Hyundai Giải Phóng", Status = "1", FlagActive = "1", CreatedAt = now });
        }

        if (!await db.SalesMen.AnyAsync(x => x.OrgId == orgId))
        {
            db.SalesMen.Add(new SalesMan { OrgId = orgId, SalesManCode = "SM001", SalesManName = "Nguyễn Văn An", DealerCode = "DL01", DepartmentCode = "KD", SalesType = "TVBH", SMHyundaiCode = "HYU001", Status = "1" });
        }

        await db.SaveChangesAsync();

        if (!await db.TrainingCourses.AnyAsync(x => x.OrgId == orgId))
        {
            var c = new TrainingCourse
            {
                OrgId = orgId,
                TrainingUserCode = "DT_2026_01",
                TrainingName = "Kỹ năng tư vấn bán hàng chuyên nghiệp",
                Department = "KD",
                DealerCode = "DL01",
                TrainerCode = "NOIBO",
                TrainerName = "Trần Minh Tuấn",
                FlagActive = "1",
                UpdatedAt = now,
                LogLUBy = "system"
            };
            db.TrainingCourses.Add(c);
            await db.SaveChangesAsync();

            if (!await db.TrainingParticipants.AnyAsync(x => x.OrgId == orgId))
            {
                db.TrainingParticipants.Add(new TrainingParticipant
                {
                    OrgId = orgId,
                    CourseId = c.Id,
                    TrainingDtlCode = "DTL_2026_001",
                    SMHyundaiCode = "HYU001",
                    SMName = "Nguyễn Văn An",
                    OrganizeDate = now.Date.AddDays(-7),
                    FormalityTraining = "OFFLINE",
                    Place = "Hà Nội",
                    ResultIn = "75",
                    ResultOut = "90",
                    FlagActive = "1"
                });
                await db.SaveChangesAsync();
            }
        }

        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();

        await SeedTwoColTableAsync(db, conn, orgId, "MstDealerTypes", "DealerType", "DealerTypeName",
            [("3S", "Đại lý 3S (Sales - Service - Spare parts)"), ("1S", "Đại lý 1S (Showroom)")]);
        await SeedTwoColTableAsync(db, conn, orgId, "MstCarCancelTypes", "CarCancelType", "CarCancelTypeName",
            [("HUY_KH", "Khách hàng thay đổi nhu cầu"), ("HUY_HT", "Hủy điều chuyển hệ thống")]);

        // MstCustomerBases (không có CreatedDate/CreatedBy ở bảng gốc)
        await using (var chk = CreateCmd(conn))
        {
            chk.CommandText = "SELECT COUNT(1) FROM \"MstCustomerBases\" WHERE \"OrgId\" = @orgId";
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            if (Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0)
            {
                foreach (var (code, name) in new[] { ("WALKIN", "Khách vãng lai Showroom"), ("ONLINE", "Khách hàng đăng ký trực tuyến") })
                {
                    await using var ins = CreateCmd(conn);
                    ins.CommandText = "INSERT INTO \"MstCustomerBases\" (\"OrgId\", \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", \"LogLUDate\", \"LogLUBy\") VALUES (@orgId, @c, @n, '1', @now, 'system')";
                    AddParam(ins, "@orgId", OrgParam(db, orgId));
                    AddParam(ins, "@c", code);
                    AddParam(ins, "@n", name);
                    AddParam(ins, "@now", DateParam(db, now));
                    await ins.ExecuteNonQueryAsync();
                }
            }
        }

        // MstContractCancelTypes
        await using (var chk = CreateCmd(conn))
        {
            chk.CommandText = "SELECT COUNT(1) FROM \"MstContractCancelTypes\" WHERE \"OrgId\" = @orgId";
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            if (Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0)
            {
                foreach (var (code, name) in new[] { ("HUY_HD", "Hủy hợp đồng bán lẻ"), ("DIEU_CHINH", "Điều chỉnh thông tin hợp đồng") })
                {
                    await using var ins = CreateCmd(conn);
                    ins.CommandText = "INSERT INTO \"MstContractCancelTypes\" (\"OrgId\", \"ContractUpdateType\", \"ContractUpdateTypeName\", \"FlagActive\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @c, @n, '1', @now, 'system')";
                    AddParam(ins, "@orgId", OrgParam(db, orgId));
                    AddParam(ins, "@c", code);
                    AddParam(ins, "@n", name);
                    AddParam(ins, "@now", DateParam(db, now));
                    await ins.ExecuteNonQueryAsync();
                }
            }
        }

        // MstCarModels
        await using (var chk = CreateCmd(conn))
        {
            chk.CommandText = "SELECT COUNT(1) FROM \"MstCarModels\" WHERE \"OrgId\" = @orgId";
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            if (Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0)
            {
                foreach (var (mc, mpc, mn) in new[] { ("ACCENT", "HC", "Hyundai Accent"), ("SANTA", "TM", "Hyundai Santa Fe") })
                {
                    await using var ins = CreateCmd(conn);
                    ins.CommandText = "INSERT INTO \"MstCarModels\" (\"OrgId\", \"ModelCode\", \"ModelProductionCode\", \"ModelName\", \"FlagBusinessPlan\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @mc, @mpc, @mn, '1', '1', @now, 'system', @now, 'system')";
                    AddParam(ins, "@orgId", OrgParam(db, orgId));
                    AddParam(ins, "@mc", mc);
                    AddParam(ins, "@mpc", mpc);
                    AddParam(ins, "@mn", mn);
                    AddParam(ins, "@now", DateParam(db, now));
                    await ins.ExecuteNonQueryAsync();
                }
            }
        }

        // SalesManTypeCertificates (cập nhật tên & cờ hiệu lực nếu chưa có)
        await using (var chk = CreateCmd(conn))
        {
            chk.CommandText = "SELECT COUNT(1) FROM \"SalesManTypeCertificates\" WHERE \"OrgId\" = @orgId";
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            if (Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0)
            {
                foreach (var (dept, smt, cc, cn) in new[]
                {
                    ("KD", "TVBH", "CC_TVBH_01", "Chứng chỉ Tư vấn bán hàng chuẩn HTC"),
                    ("KD", "ADMIN", "CC_ADMIN_01", "Chứng chỉ Admin bán hàng")
                })
                {
                    await using var ins = CreateCmd(conn);
                    ins.CommandText = "INSERT INTO \"SalesManTypeCertificates\" (\"OrgId\", \"DepartmentCode\", \"SMType\", \"CertificateCode\", \"CertificateName\", \"FlagActive\", \"LogLUDate\", \"LogLUBy\", \"UpdatedAt\") VALUES (@orgId, @dept, @smt, @cc, @cn, '1', @now, 'system', @now)";
                    AddParam(ins, "@orgId", OrgParam(db, orgId));
                    AddParam(ins, "@dept", dept);
                    AddParam(ins, "@smt", smt);
                    AddParam(ins, "@cc", cc);
                    AddParam(ins, "@cn", cn);
                    AddParam(ins, "@now", DateParam(db, now));
                    await ins.ExecuteNonQueryAsync();
                }
            }
        }
    }

    private static async Task SeedTwoColTableAsync(
        AppDbContext db, DbConnection conn, Guid orgId, string table, string codeCol, string nameCol, (string Code, string Name)[] seeds)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(codeCol, "^[A-Za-z0-9_]+$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(nameCol, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQL identifier.");

        await using (var chk = CreateCmd(conn))
        {
            chk.CommandText = string.Concat("SELECT COUNT(1) FROM \"", table, "\" WHERE \"OrgId\" = @orgId");
            AddParam(chk, "@orgId", OrgParam(db, orgId));
            if (Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0) return;
        }
        var now = DateTime.Now;
        foreach (var (code, name) in seeds)
        {
            await using var ins = CreateCmd(conn);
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

    public static void MapMasterWave4Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureMasterWave4SchemaAndSeedAsync(app).GetAwaiter().GetResult();

        // =========================================================================
        // 1. FrmProvince.cs — Mst_Province (MstProvinces)
        // =========================================================================
        app.MapGet("/api/mst/provinces/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var areas = await db.Areas
                .Where(x => x.OrgId == t.OrgId && x.Status == "1")
                .OrderBy(x => x.AreaCode)
                .Take(500)
                .Select(x => new { x.AreaCode, x.AreaName })
                .ToListAsync();
            return Results.Ok(new { areas });
        }).RequireAuthorization();

        app.MapGet("/api/mst/provinces", async (AppDbContext db, ITenantContext t,
            string? provinceCode, string? provinceName, string? areaCode, string? flagActive, string? q,
            int? page, int? pageSize) =>
        {
            var qry = db.MstProvinces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode))
            {
                var c = provinceCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.ProvinceCode == c);
            }
            if (!string.IsNullOrWhiteSpace(areaCode))
            {
                var a = areaCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.AreaCode == a);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                qry = qry.Where(x => x.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(provinceName))
            {
                var pat = EscapeLike(provinceName);
                qry = qry.Where(x => x.ProvinceName != null && EF.Functions.Like(x.ProvinceName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x => EF.Functions.Like(x.ProvinceCode, pat, "\\")
                    || (x.ProvinceName != null && EF.Functions.Like(x.ProvinceName, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var list = await qry.OrderBy(x => x.ProvinceCode).Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                provinceCode = x.ProvinceCode,
                provinceName = x.ProvinceName,
                areaCode = x.AreaCode,
                flagActive = x.FlagActive,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/provinces/save", async (MstProvinceSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;

                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu ProvinceCode cần xóa." });
                    }
                    var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstProvinceNotFound", message = $"Không tìm thấy tỉnh/thành '{code}'.", provinceCode = code });
                    }
                    if (await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code && x.DistrictCode != "0"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Tỉnh/thành '{code}' đang có quận/huyện trực thuộc, không thể xóa." });
                    }
                    var zeroDistricts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId && x.ProvinceCode == code && x.DistrictCode == "0").ToListAsync();
                    if (zeroDistricts.Count > 0) db.MstDistricts.RemoveRange(zeroDistricts);
                    db.MstProvinces.Remove(row);
                    deleted++;
                }
                if (deleted > 0) await db.SaveChangesAsync();

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                    var name = (r.ProvinceName ?? "").Trim();
                    var area = (r.AreaCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0 || name.Length == 0 || area.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ProvinceCode, ProvinceName và AreaCode không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstProvinceNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    if (!await db.Areas.AnyAsync(x => x.OrgId == t.OrgId && x.AreaCode == area))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Khu vực '{area}' không tồn tại." });
                    }

                    var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code);
                    if (row is null)
                    {
                        row = new MstProvince
                        {
                            OrgId = t.OrgId,
                            ProvinceCode = code,
                            ProvinceName = name,
                            AreaCode = area,
                            FlagActive = fa,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.MstProvinces.Add(row);
                        added++;
                    }
                    else
                    {
                        row.ProvinceName = name;
                        row.AreaCode = area;
                        row.FlagActive = fa;
                        row.LogLUDateTime = now;
                        row.LogLUBy = actor;
                        updated++;
                    }

                    // Đồng bộ dòng quận/huyện mặc định DistrictCode = "0" theo FrmProvince nguồn
                    var dZero = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code && x.DistrictCode == "0");
                    if (dZero is null)
                    {
                        db.MstDistricts.Add(new MstDistrict
                        {
                            OrgId = t.OrgId,
                            ProvinceCode = code,
                            DistrictCode = "0",
                            DistrictName = name,
                            FlagActive = fa,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                    }
                    else
                    {
                        dZero.DistrictName = name;
                        dZero.FlagActive = fa;
                        dZero.LogLUDateTime = now;
                        dZero.LogLUBy = actor;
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

        app.MapPut("/api/mst/provinces/{provinceCode}", async (string provinceCode, MstProvinceUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (provinceCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code);
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstProvinceNotFound", message = $"Không tìm thấy tỉnh/thành '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;

                if ((allCols && dto.ProvinceName is not null) || cols.Contains("ProvinceName"))
                {
                    var name = (dto.ProvinceName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên tỉnh/thành không được trống." });
                    }
                    row.ProvinceName = name;
                }
                if ((allCols && dto.AreaCode is not null) || cols.Contains("AreaCode"))
                {
                    var area = (dto.AreaCode ?? "").Trim().ToUpperInvariant();
                    if (area.Length == 0 || !await db.Areas.AnyAsync(x => x.OrgId == t.OrgId && x.AreaCode == area))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = $"Khu vực '{area}' không tồn tại." });
                    }
                    row.AreaCode = area;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstProvinceNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    row.FlagActive = fa;
                }

                row.LogLUDateTime = DateTime.Now;
                row.LogLUBy = ActorOf(user);
                var dZero = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code && x.DistrictCode == "0");
                if (dZero is not null)
                {
                    dZero.DistrictName = row.ProvinceName;
                    dZero.FlagActive = row.FlagActive;
                    dZero.LogLUDateTime = row.LogLUDateTime;
                    dZero.LogLUBy = row.LogLUBy;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { provinceCode = row.ProvinceCode, provinceName = row.ProvinceName, areaCode = row.AreaCode, flagActive = row.FlagActive, row.LogLUDateTime, row.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmDistrict.cs — Mst_District (MstDistricts)
        // =========================================================================
        app.MapGet("/api/mst/districts/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var provinces = await db.MstProvinces
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ProvinceCode)
                .Take(500)
                .Select(x => new { x.ProvinceCode, x.ProvinceName, x.AreaCode })
                .ToListAsync();
            return Results.Ok(new { provinces });
        }).RequireAuthorization();

        app.MapGet("/api/mst/districts", async (AppDbContext db, ITenantContext t,
            string? provinceCode, string? districtCode, string? districtName, string? flagActive, string? q,
            int? page, int? pageSize) =>
        {
            var qry = db.MstDistricts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode))
            {
                var p = provinceCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.ProvinceCode == p);
            }
            if (!string.IsNullOrWhiteSpace(districtCode))
            {
                var d = districtCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.DistrictCode == d);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                qry = qry.Where(x => x.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(districtName))
            {
                var pat = EscapeLike(districtName);
                qry = qry.Where(x => x.DistrictName != null && EF.Functions.Like(x.DistrictName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x => EF.Functions.Like(x.DistrictCode, pat, "\\")
                    || (x.DistrictName != null && EF.Functions.Like(x.DistrictName, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var list = await qry.OrderBy(x => x.ProvinceCode).ThenBy(x => x.DistrictCode).Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                provinceCode = x.ProvinceCode,
                districtCode = x.DistrictCode,
                districtName = x.DistrictName,
                flagActive = x.FlagActive,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/districts/save", async (MstDistrictSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;

                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var prov = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                    var dist = (r.DistrictCode ?? "").Trim().ToUpperInvariant();
                    if (prov.Length == 0 || dist.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Cần ProvinceCode và DistrictCode để xóa." });
                    }
                    var row = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrCarSv.Ser_CustomerCar_SalesCreate_InvalidDistrictCode", message = $"Không tìm thấy quận/huyện '{dist}' thuộc tỉnh '{prov}'." });
                    }
                    db.MstDistricts.Remove(row);
                    deleted++;
                }
                if (deleted > 0) await db.SaveChangesAsync();

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var prov = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                    var dist = (r.DistrictCode ?? "").Trim().ToUpperInvariant();
                    var name = (r.DistrictName ?? "").Trim();
                    if (prov.Length == 0 || dist.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ProvinceCode, DistrictCode và DistrictName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    if (!await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstProvinceNotFound", message = $"Tỉnh/thành '{prov}' không tồn tại." });
                    }

                    var row = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist);
                    if (row is null)
                    {
                        row = new MstDistrict
                        {
                            OrgId = t.OrgId,
                            ProvinceCode = prov,
                            DistrictCode = dist,
                            DistrictName = name,
                            FlagActive = fa,
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.MstDistricts.Add(row);
                        added++;
                    }
                    else
                    {
                        row.DistrictName = name;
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

        app.MapPut("/api/mst/districts/{provinceCode}/{districtCode}", async (string provinceCode, string districtCode, MstDistrictUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var prov = (provinceCode ?? "").Trim().ToUpperInvariant();
            var dist = (districtCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist);
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrCarSv.Ser_CustomerCar_SalesCreate_InvalidDistrictCode", message = $"Không tìm thấy quận/huyện '{dist}' thuộc tỉnh '{prov}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;

                if ((allCols && dto.DistrictName is not null) || cols.Contains("DistrictName"))
                {
                    var name = (dto.DistrictName ?? "").Trim();
                    if (name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên quận/huyện không được trống." });
                    }
                    row.DistrictName = name;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    row.FlagActive = fa;
                }

                row.LogLUDateTime = DateTime.Now;
                row.LogLUBy = ActorOf(user);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { provinceCode = row.ProvinceCode, districtCode = row.DistrictCode, districtName = row.DistrictName, flagActive = row.FlagActive, row.LogLUDateTime, row.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmDealerType.cs — Mst_DealerType (MstDealerTypes)
        // =========================================================================
        app.MapGet("/api/mst/dealer-types", async (AppDbContext db, ITenantContext t,
            string? dealerType, string? dealerTypeName, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(dealerType))
                {
                    where += " AND \"DealerType\" = @dt";
                    AddParam(c, "@dt", dealerType.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND \"FlagActive\" = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(dealerTypeName))
                {
                    where += " AND COALESCE(\"DealerTypeName\", '') LIKE @dtn ESCAPE '\\'";
                    AddParam(c, "@dtn", EscapeLike(dealerTypeName));
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"DealerType\" LIKE @q ESCAPE '\\' OR COALESCE(\"DealerTypeName\", '') LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstDealerTypes\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"DealerType\", \"DealerTypeName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstDealerTypes\"", where, " ORDER BY \"DealerType\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);

                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        dealerType = rdr.GetString(1),
                        dealerTypeName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                        createdDate = ReadNullableDate(rdr, 4),
                        createdBy = rdr.IsDBNull(5) ? null : rdr.GetString(5),
                        logLUDateTime = ReadNullableDate(rdr, 6),
                        logLUBy = rdr.IsDBNull(7) ? null : rdr.GetString(7)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/dealer-types/save", async (MstDealerTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;

                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.DealerType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu DealerType cần xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"MstDealerTypes\" WHERE \"OrgId\" = @orgId AND \"DealerType\" = @code";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@code", code);
                    var aff = await del.ExecuteNonQueryAsync();
                    if (aff == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy loại đại lý '{code}'." });
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "DealerType", code, "", "0", delete: true);
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.DealerType ?? "").Trim().ToUpperInvariant();
                    var name = (r.DealerTypeName ?? "").Trim();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "DealerType và DealerTypeName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstDealerTypes\" WHERE \"OrgId\" = @orgId AND \"DealerType\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }

                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"MstDealerTypes\" (\"OrgId\", \"DealerType\", \"DealerTypeName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor, @now, @actor)";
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
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"MstDealerTypes\" SET \"DealerTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"DealerType\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "DealerType", code, name, fa);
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

        app.MapPut("/api/mst/dealer-types/{dealerType}", async (string dealerType, MstDealerTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dealerType ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curName = null, curFlag = "1";
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"DealerTypeName\", \"FlagActive\" FROM \"MstDealerTypes\" WHERE \"OrgId\" = @orgId AND \"DealerType\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                        curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy loại đại lý '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.DealerTypeName is not null) || cols.Contains("DealerTypeName"))
                {
                    var n = (dto.DealerTypeName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên loại đại lý không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFlag = fa;
                }

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"MstDealerTypes\" SET \"DealerTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"DealerType\" = @code";
                    AddParam(upd, "@name", curName);
                    AddParam(upd, "@fa", curFlag);
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@code", code);
                    await upd.ExecuteNonQueryAsync();
                }

                await SyncMasterCatalogAsync(db, t.OrgId, "DealerType", code, curName ?? "", curFlag);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { dealerType = code, dealerTypeName = curName, flagActive = curFlag, logLUDateTime = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmCustomerBase.cs — Mst_CustomerBase (MstCustomerBases)
        //    (Form gốc chỉ đọc; mở rộng CRUD trên web có ghi chú GAP)
        // =========================================================================
        app.MapGet("/api/mst/customer-bases", async (AppDbContext db, ITenantContext t,
            string? customerBaseCode, string? customerBaseName, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(customerBaseCode))
                {
                    where += " AND \"CustomerBaseCode\" = @cc";
                    AddParam(c, "@cc", customerBaseCode.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND \"FlagActive\" = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(customerBaseName))
                {
                    where += " AND COALESCE(\"CustomerBaseName\", '') LIKE @cn ESCAPE '\\'";
                    AddParam(c, "@cn", EscapeLike(customerBaseName));
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"CustomerBaseCode\" LIKE @q ESCAPE '\\' OR COALESCE(\"CustomerBaseName\", '') LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstCustomerBases\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", \"LogLUDate\", \"LogLUBy\" FROM \"MstCustomerBases\"", where, " ORDER BY \"CustomerBaseCode\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);
                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        customerBaseCode = rdr.GetString(1),
                        customerBaseName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                        logLUDate = ReadNullableDate(rdr, 4),
                        logLUBy = rdr.IsDBNull(5) ? null : rdr.GetString(5)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/customer-bases/save", async (MstCustomerBaseSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.CustomerBaseCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu CustomerBaseCode cần xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"MstCustomerBases\" WHERE \"OrgId\" = @orgId AND \"CustomerBaseCode\" = @code";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@code", code);
                    if (await del.ExecuteNonQueryAsync() == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy nguồn khách hàng '{code}'." });
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "CustomerBase", code, "", "0", delete: true);
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.CustomerBaseCode ?? "").Trim().ToUpperInvariant();
                    var name = (r.CustomerBaseName ?? "").Trim();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "CustomerBaseCode và CustomerBaseName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCustomerBaseNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstCustomerBases\" WHERE \"OrgId\" = @orgId AND \"CustomerBaseCode\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }
                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"MstCustomerBases\" (\"OrgId\", \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", \"LogLUDate\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor)";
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
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"MstCustomerBases\" SET \"CustomerBaseName\" = @name, \"FlagActive\" = @fa, \"LogLUDate\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"CustomerBaseCode\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "CustomerBase", code, name, fa);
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

        app.MapPut("/api/mst/customer-bases/{customerBaseCode}", async (string customerBaseCode, MstCustomerBaseUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (customerBaseCode ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curName = null, curFlag = "1";
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"CustomerBaseName\", \"FlagActive\" FROM \"MstCustomerBases\" WHERE \"OrgId\" = @orgId AND \"CustomerBaseCode\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                        curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy nguồn khách hàng '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.CustomerBaseName is not null) || cols.Contains("CustomerBaseName"))
                {
                    var n = (dto.CustomerBaseName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên nguồn khách hàng không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCustomerBaseNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFlag = fa;
                }

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"MstCustomerBases\" SET \"CustomerBaseName\" = @name, \"FlagActive\" = @fa, \"LogLUDate\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"CustomerBaseCode\" = @code";
                    AddParam(upd, "@name", curName);
                    AddParam(upd, "@fa", curFlag);
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@code", code);
                    await upd.ExecuteNonQueryAsync();
                }
                await SyncMasterCatalogAsync(db, t.OrgId, "CustomerBase", code, curName ?? "", curFlag);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { customerBaseCode = code, customerBaseName = curName, flagActive = curFlag, logLUDate = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmCertificate.cs — Mst_Certificate / Mst_SalesManTypeCertificate
        //    (Form gốc chỉ đọc; mở rộng CRUD trên web có ghi chú GAP)
        // =========================================================================
        app.MapGet("/api/mst/certificates/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var smTypes = await db.SalesManTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.SMType)
                .Take(500)
                .Select(x => new { x.SMType, x.SMTypeName, x.DepartmentCode })
                .ToListAsync();
            var departments = await db.Departments
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.DepartmentCode)
                .Take(500)
                .Select(x => new { x.DepartmentCode, x.DepartmentName })
                .ToListAsync();
            return Results.Ok(new { smTypes, departments });
        }).RequireAuthorization();

        app.MapGet("/api/mst/certificates", async (AppDbContext db, ITenantContext t,
            string? certificateCode, string? smType, string? departmentCode, string? flagActive, string? q,
            int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(certificateCode))
                {
                    where += " AND \"CertificateCode\" = @cc";
                    AddParam(c, "@cc", certificateCode.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(smType))
                {
                    where += " AND \"SMType\" = @st";
                    AddParam(c, "@st", smType.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(departmentCode))
                {
                    where += " AND \"DepartmentCode\" = @dc";
                    AddParam(c, "@dc", departmentCode.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND COALESCE(\"FlagActive\", '1') = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"CertificateCode\" LIKE @q ESCAPE '\\' OR COALESCE(\"CertificateName\", '') LIKE @q ESCAPE '\\' OR \"SMType\" LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"SalesManTypeCertificates\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"DepartmentCode\", \"SMType\", \"CertificateCode\", \"CertificateName\", COALESCE(\"FlagActive\", '1'), \"LogLUDate\", \"LogLUBy\" FROM \"SalesManTypeCertificates\"", where, " ORDER BY \"SMType\" ASC, \"CertificateCode\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);
                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        departmentCode = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                        smType = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        certificateCode = rdr.IsDBNull(3) ? "" : rdr.GetString(3),
                        certificateName = rdr.IsDBNull(4) ? "" : rdr.GetString(4),
                        flagActive = rdr.IsDBNull(5) ? "1" : rdr.GetString(5),
                        logLUDate = ReadNullableDate(rdr, 6),
                        logLUBy = rdr.IsDBNull(7) ? null : rdr.GetString(7)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/certificates/save", async (MstCertificateSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var smt = (r.SMType ?? "").Trim().ToUpperInvariant();
                    var cc = (r.CertificateCode ?? "").Trim().ToUpperInvariant();
                    if (smt.Length == 0 || cc.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Cần SMType và CertificateCode để xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"SalesManTypeCertificates\" WHERE \"OrgId\" = @orgId AND \"SMType\" = @smt AND \"CertificateCode\" = @cc";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@smt", smt);
                    AddParam(del, "@cc", cc);
                    if (await del.ExecuteNonQueryAsync() == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy chứng chỉ '{cc}' của '{smt}'." });
                    }
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var dept = (r.DepartmentCode ?? "KD").Trim().ToUpperInvariant();
                    var smt = (r.SMType ?? "").Trim().ToUpperInvariant();
                    var cc = (r.CertificateCode ?? "").Trim().ToUpperInvariant();
                    var cn = (r.CertificateName ?? "").Trim();
                    if (smt.Length == 0 || cc.Length == 0 || cn.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "SMType, CertificateCode và CertificateName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstSaleManTypeCertificateNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    if (!await db.SalesManTypes.AnyAsync(x => x.OrgId == t.OrgId && x.SMType == smt))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_SalesManTypeCertificate_Create", message = $"Loại NV '{smt}' không tồn tại." });
                    }

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"SalesManTypeCertificates\" WHERE \"OrgId\" = @orgId AND \"SMType\" = @smt AND \"CertificateCode\" = @cc";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@smt", smt);
                        AddParam(chk, "@cc", cc);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }
                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"SalesManTypeCertificates\" (\"OrgId\", \"DepartmentCode\", \"SMType\", \"CertificateCode\", \"CertificateName\", \"FlagActive\", \"LogLUDate\", \"LogLUBy\", \"UpdatedAt\") VALUES (@orgId, @dept, @smt, @cc, @cn, @fa, @now, @actor, @now)";
                        AddParam(ins, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(ins, "@dept", dept);
                        AddParam(ins, "@smt", smt);
                        AddParam(ins, "@cc", cc);
                        AddParam(ins, "@cn", cn);
                        AddParam(ins, "@fa", fa);
                        AddParam(ins, "@now", DateParam(db, now));
                        AddParam(ins, "@actor", actor);
                        await ins.ExecuteNonQueryAsync();
                        added++;
                    }
                    else
                    {
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"SalesManTypeCertificates\" SET \"DepartmentCode\" = @dept, \"CertificateName\" = @cn, \"FlagActive\" = @fa, \"LogLUDate\" = @now, \"LogLUBy\" = @actor, \"UpdatedAt\" = @now WHERE \"OrgId\" = @orgId AND \"SMType\" = @smt AND \"CertificateCode\" = @cc";
                        AddParam(upd, "@dept", dept);
                        AddParam(upd, "@cn", cn);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@smt", smt);
                        AddParam(upd, "@cc", cc);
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
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/certificates/{smType}/{certificateCode}", async (string smType, string certificateCode, MstCertificateUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var smt = (smType ?? "").Trim().ToUpperInvariant();
            var cc = (certificateCode ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curDept = "KD", curName = "", curFlag = "1";
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"DepartmentCode\", \"CertificateName\", COALESCE(\"FlagActive\", '1') FROM \"SalesManTypeCertificates\" WHERE \"OrgId\" = @orgId AND \"SMType\" = @smt AND \"CertificateCode\" = @cc";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@smt", smt);
                    AddParam(sel, "@cc", cc);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curDept = rdr.IsDBNull(0) ? "KD" : rdr.GetString(0);
                        curName = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
                        curFlag = rdr.IsDBNull(2) ? "1" : rdr.GetString(2);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_BizDataClosed", message = $"Không tìm thấy chứng chỉ '{cc}' của '{smt}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.DepartmentCode is not null) || cols.Contains("DepartmentCode"))
                    curDept = string.IsNullOrWhiteSpace(dto.DepartmentCode) ? curDept : dto.DepartmentCode.Trim().ToUpperInvariant();
                if ((allCols && dto.CertificateName is not null) || cols.Contains("CertificateName"))
                {
                    var n = (dto.CertificateName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên chứng chỉ không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstSaleManTypeCertificateNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFlag = fa;
                }

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"SalesManTypeCertificates\" SET \"DepartmentCode\" = @dept, \"CertificateName\" = @cn, \"FlagActive\" = @fa, \"LogLUDate\" = @now, \"LogLUBy\" = @actor, \"UpdatedAt\" = @now WHERE \"OrgId\" = @orgId AND \"SMType\" = @smt AND \"CertificateCode\" = @cc";
                    AddParam(upd, "@dept", curDept);
                    AddParam(upd, "@cn", curName);
                    AddParam(upd, "@fa", curFlag);
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@smt", smt);
                    AddParam(upd, "@cc", cc);
                    await upd.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
                return Results.Ok(new { smType = smt, certificateCode = cc, departmentCode = curDept, certificateName = curName, flagActive = curFlag, logLUDate = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmCarCancelType.cs — Mst_CarCancelType (MstCarCancelTypes)
        // =========================================================================
        app.MapGet("/api/mst/car-cancel-types", async (AppDbContext db, ITenantContext t,
            string? carCancelType, string? carCancelTypeName, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(carCancelType))
                {
                    where += " AND \"CarCancelType\" = @ct";
                    AddParam(c, "@ct", carCancelType.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND \"FlagActive\" = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(carCancelTypeName))
                {
                    where += " AND COALESCE(\"CarCancelTypeName\", '') LIKE @ctn ESCAPE '\\'";
                    AddParam(c, "@ctn", EscapeLike(carCancelTypeName));
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"CarCancelType\" LIKE @q ESCAPE '\\' OR COALESCE(\"CarCancelTypeName\", '') LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstCarCancelTypes\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"CarCancelType\", \"CarCancelTypeName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstCarCancelTypes\"", where, " ORDER BY \"CarCancelType\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);
                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        carCancelType = rdr.GetString(1),
                        carCancelTypeName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                        createdDate = ReadNullableDate(rdr, 4),
                        createdBy = rdr.IsDBNull(5) ? null : rdr.GetString(5),
                        logLUDateTime = ReadNullableDate(rdr, 6),
                        logLUBy = rdr.IsDBNull(7) ? null : rdr.GetString(7)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/car-cancel-types/save", async (MstCarCancelTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.CarCancelType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu CarCancelType cần xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"MstCarCancelTypes\" WHERE \"OrgId\" = @orgId AND \"CarCancelType\" = @code";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@code", code);
                    if (await del.ExecuteNonQueryAsync() == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CarCarCancel_InvalidCarCancelType", message = $"Không tìm thấy lý do hủy xe '{code}'." });
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "CarCancelType", code, "", "0", delete: true);
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.CarCancelType ?? "").Trim().ToUpperInvariant();
                    var name = (r.CarCancelTypeName ?? "").Trim();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "CarCancelType và CarCancelTypeName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstCarCancelTypes\" WHERE \"OrgId\" = @orgId AND \"CarCancelType\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }
                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"MstCarCancelTypes\" (\"OrgId\", \"CarCancelType\", \"CarCancelTypeName\", \"FlagActive\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor, @now, @actor)";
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
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"MstCarCancelTypes\" SET \"CarCancelTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"CarCancelType\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "CarCancelType", code, name, fa);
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

        app.MapPut("/api/mst/car-cancel-types/{carCancelType}", async (string carCancelType, MstCarCancelTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (carCancelType ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curName = null, curFlag = "1";
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"CarCancelTypeName\", \"FlagActive\" FROM \"MstCarCancelTypes\" WHERE \"OrgId\" = @orgId AND \"CarCancelType\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                        curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CarCarCancel_InvalidCarCancelType", message = $"Không tìm thấy lý do hủy xe '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.CarCancelTypeName is not null) || cols.Contains("CarCancelTypeName"))
                {
                    var n = (dto.CarCancelTypeName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên lý do hủy xe không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFlag = fa;
                }

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"MstCarCancelTypes\" SET \"CarCancelTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"CarCancelType\" = @code";
                    AddParam(upd, "@name", curName);
                    AddParam(upd, "@fa", curFlag);
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@code", code);
                    await upd.ExecuteNonQueryAsync();
                }
                await SyncMasterCatalogAsync(db, t.OrgId, "CarCancelType", code, curName ?? "", curFlag);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { carCancelType = code, carCancelTypeName = curName, flagActive = curFlag, logLUDateTime = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmContractCancelType.cs — Mst_ContractCancelType (MstContractCancelTypes)
        // =========================================================================
        app.MapGet("/api/mst/contract-cancel-types", async (AppDbContext db, ITenantContext t,
            string? contractUpdateType, string? contractUpdateTypeName, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(contractUpdateType))
                {
                    where += " AND \"ContractUpdateType\" = @ct";
                    AddParam(c, "@ct", contractUpdateType.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND \"FlagActive\" = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(contractUpdateTypeName))
                {
                    where += " AND COALESCE(\"ContractUpdateTypeName\", '') LIKE @ctn ESCAPE '\\'";
                    AddParam(c, "@ctn", EscapeLike(contractUpdateTypeName));
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"ContractUpdateType\" LIKE @q ESCAPE '\\' OR COALESCE(\"ContractUpdateTypeName\", '') LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstContractCancelTypes\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"ContractUpdateType\", \"ContractUpdateTypeName\", \"FlagActive\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstContractCancelTypes\"", where, " ORDER BY \"ContractUpdateType\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);
                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        contractUpdateType = rdr.GetString(1),
                        contractUpdateTypeName = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        flagActive = rdr.IsDBNull(3) ? "1" : rdr.GetString(3),
                        logLUDateTime = ReadNullableDate(rdr, 4),
                        logLUBy = rdr.IsDBNull(5) ? null : rdr.GetString(5)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/contract-cancel-types/save", async (MstContractCancelTypeSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ContractUpdateType ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu ContractUpdateType cần xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"MstContractCancelTypes\" WHERE \"OrgId\" = @orgId AND \"ContractUpdateType\" = @code";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@code", code);
                    if (await del.ExecuteNonQueryAsync() == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.ContractDealerContractCancel", message = $"Không tìm thấy loại hủy HĐ '{code}'." });
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "ContractCancelType", code, "", "0", delete: true);
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ContractUpdateType ?? "").Trim().ToUpperInvariant();
                    var name = (r.ContractUpdateTypeName ?? "").Trim();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ContractUpdateType và ContractUpdateTypeName không được trống." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstContractCancelTypes\" WHERE \"OrgId\" = @orgId AND \"ContractUpdateType\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }
                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"MstContractCancelTypes\" (\"OrgId\", \"ContractUpdateType\", \"ContractUpdateTypeName\", \"FlagActive\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @name, @fa, @now, @actor)";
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
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"MstContractCancelTypes\" SET \"ContractUpdateTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"ContractUpdateType\" = @code";
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "ContractCancelType", code, name, fa);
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

        app.MapPut("/api/mst/contract-cancel-types/{contractUpdateType}", async (string contractUpdateType, MstContractCancelTypeUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (contractUpdateType ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curName = null, curFlag = "1";
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"ContractUpdateTypeName\", \"FlagActive\" FROM \"MstContractCancelTypes\" WHERE \"OrgId\" = @orgId AND \"ContractUpdateType\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curName = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                        curFlag = rdr.IsDBNull(1) ? "1" : rdr.GetString(1);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.ContractDealerContractCancel", message = $"Không tìm thấy loại hủy HĐ '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.ContractUpdateTypeName is not null) || cols.Contains("ContractUpdateTypeName"))
                {
                    var n = (dto.ContractUpdateTypeName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Tên loại hủy HĐ không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFlag = fa;
                }

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"MstContractCancelTypes\" SET \"ContractUpdateTypeName\" = @name, \"FlagActive\" = @fa, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"ContractUpdateType\" = @code";
                    AddParam(upd, "@name", curName);
                    AddParam(upd, "@fa", curFlag);
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@code", code);
                    await upd.ExecuteNonQueryAsync();
                }
                await SyncMasterCatalogAsync(db, t.OrgId, "ContractCancelType", code, curName ?? "", curFlag);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { contractUpdateType = code, contractUpdateTypeName = curName, flagActive = curFlag, logLUDateTime = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmColor.cs — Mst_CarColor & Mst_CarColorSpec (MstCarColors, MstCarColorSpecs)
        // =========================================================================
        app.MapGet("/api/mst/car-colors/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var specs = await db.CarSpecs
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .Take(500)
                .Select(x => new { x.ModelCode, x.SpecCode, x.SpecDesc })
                .ToListAsync();

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var modelMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = CreateCmd(conn))
            {
                cmd.CommandText = "SELECT \"ModelCode\", \"ModelName\" FROM \"MstCarModels\" WHERE \"OrgId\" = @orgId AND \"FlagActive\" = '1' ORDER BY \"ModelCode\" ASC LIMIT 500";
                AddParam(cmd, "@orgId", OrgParam(db, t.OrgId));
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                    modelMap[rdr.GetString(0)] = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
            }
            var masterModels = await db.Masters
                .Where(x => x.OrgId == t.OrgId && x.Category == "Model" && x.Status == "1")
                .OrderBy(x => x.Code)
                .Take(500)
                .Select(x => new { x.Code, x.Name })
                .ToListAsync();
            foreach (var mm in masterModels)
            {
                if (!modelMap.ContainsKey(mm.Code))
                    modelMap[mm.Code] = mm.Name ?? "";
            }
            var models = modelMap.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new { modelCode = kv.Key, modelName = kv.Value })
                .ToList();
            return Results.Ok(new { models, specs });
        }).RequireAuthorization();

        app.MapGet("/api/mst/car-colors", async (AppDbContext db, ITenantContext t,
            string? modelCode, string? colorCode, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var qry = db.MstCarColors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var m = modelCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.ModelCode == m);
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var c = colorCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.ColorCode == c);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                qry = qry.Where(x => x.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x => EF.Functions.Like(x.ModelCode, pat, "\\")
                    || EF.Functions.Like(x.ColorCode, pat, "\\")
                    || (x.ColorExtNameVN != null && EF.Functions.Like(x.ColorExtNameVN, pat, "\\"))
                    || (x.ColorIntNameVN != null && EF.Functions.Like(x.ColorIntNameVN, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var list = await qry.OrderBy(x => x.ModelCode).ThenBy(x => x.ColorCode).Skip(skip).Take(ps).AsNoTracking().ToListAsync();

            var keys = list.Select(x => x.ModelCode).Distinct().ToList();
            var specLinks = keys.Count == 0
                ? new List<MstCarColorSpec>()
                : await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId && keys.Contains(s.ModelCode)).OrderBy(s => s.SpecCode).AsNoTracking().ToListAsync();

            var items = list.Select((x, i) =>
            {
                var specs = specLinks
                    .Where(s => s.ModelCode == x.ModelCode && s.ColorCode == x.ColorCode)
                    .Select(s => s.SpecCode)
                    .ToList();
                return new
                {
                    index = skip + i + 1,
                    x.Id,
                    modelCode = x.ModelCode,
                    colorCode = x.ColorCode,
                    specCodes = string.Join(",", specs),
                    colorExtType = x.ColorExtType,
                    colorExtCode = x.ColorExtCode,
                    colorExtName = x.ColorExtName,
                    colorExtNameVN = x.ColorExtNameVN,
                    colorIntCode = x.ColorIntCode,
                    colorIntName = x.ColorIntName,
                    colorIntNameVN = x.ColorIntNameVN,
                    colorFee = x.ColorFee,
                    flagActive = x.FlagActive,
                    remark = x.Remark,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/car-colors/save", async (MstCarColorSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var activeSpecs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .Select(s => new { s.ModelCode, s.SpecCode })
                .ToListAsync();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;

                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                    var cc = (r.ColorCode ?? "").Trim().ToUpperInvariant();
                    if (mc.Length == 0 || cc.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Cần ModelCode và ColorCode để xóa." });
                    }
                    var row = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ColorCode == cc);
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.Mst_CarColor_CheckDB_CarColorNotFound", message = $"Không tìm thấy màu '{cc}' của dòng xe '{mc}'." });
                    }
                    var links = await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId && s.ModelCode == mc && s.ColorCode == cc).ToListAsync();
                    db.MstCarColorSpecs.RemoveRange(links);
                    db.MstCarColors.Remove(row);
                    deleted++;
                }
                if (deleted > 0) await db.SaveChangesAsync();

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                    var cc = (r.ColorCode ?? "").Trim().ToUpperInvariant();
                    if (mc.Length == 0 || cc.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ModelCode và ColorCode không được trống." });
                    }
                    if (r.ColorFee < 0m)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarColor_Save", message = "Phụ phí màu (ColorFee) không được âm." });
                    }
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarColorInvalidFlagActive", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }

                    var parsedSpecs = (r.SpecCodes ?? "")
                        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => s.ToUpperInvariant())
                        .Distinct()
                        .ToList();

                    if (parsedSpecs.Count > 0 && activeSpecs.Count > 0)
                    {
                        foreach (var sp in parsedSpecs)
                        {
                            var okSpec = activeSpecs.Any(s => string.Equals(s.ModelCode, mc, StringComparison.OrdinalIgnoreCase) && string.Equals(s.SpecCode, sp, StringComparison.OrdinalIgnoreCase));
                            if (!okSpec)
                            {
                                await tx.RollbackAsync();
                                db.ChangeTracker.Clear();
                                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"Mã spec '{sp}' không hợp lệ với Model '{mc}'." });
                            }
                        }
                    }

                    var row = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ColorCode == cc);
                    if (row is null)
                    {
                        row = new MstCarColor
                        {
                            OrgId = t.OrgId,
                            ModelCode = mc,
                            ColorCode = cc,
                            ColorExtType = r.ColorExtType?.Trim().ToUpperInvariant(),
                            ColorExtCode = r.ColorExtCode?.Trim().ToUpperInvariant(),
                            ColorExtName = r.ColorExtName?.Trim(),
                            ColorExtNameVN = r.ColorExtNameVN?.Trim(),
                            ColorIntCode = r.ColorIntCode?.Trim().ToUpperInvariant(),
                            ColorIntName = r.ColorIntName?.Trim(),
                            ColorIntNameVN = r.ColorIntNameVN?.Trim(),
                            ColorFee = r.ColorFee,
                            FlagActive = fa,
                            Remark = r.Remark?.Trim(),
                            CreatedDate = now,
                            CreatedBy = actor,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        };
                        db.MstCarColors.Add(row);
                        added++;
                    }
                    else
                    {
                        row.ColorExtType = r.ColorExtType?.Trim().ToUpperInvariant() ?? row.ColorExtType;
                        row.ColorExtCode = r.ColorExtCode?.Trim().ToUpperInvariant() ?? row.ColorExtCode;
                        row.ColorExtName = r.ColorExtName?.Trim() ?? row.ColorExtName;
                        row.ColorExtNameVN = r.ColorExtNameVN?.Trim() ?? row.ColorExtNameVN;
                        row.ColorIntCode = r.ColorIntCode?.Trim().ToUpperInvariant() ?? row.ColorIntCode;
                        row.ColorIntName = r.ColorIntName?.Trim() ?? row.ColorIntName;
                        row.ColorIntNameVN = r.ColorIntNameVN?.Trim() ?? row.ColorIntNameVN;
                        row.ColorFee = r.ColorFee;
                        row.FlagActive = fa;
                        if (r.Remark is not null) row.Remark = r.Remark.Trim();
                        row.LogLUDateTime = now;
                        row.LogLUBy = actor;
                        updated++;
                    }

                    if (r.SpecCodes is not null)
                    {
                        var oldLinks = await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId && s.ModelCode == mc && s.ColorCode == cc).ToListAsync();
                        db.MstCarColorSpecs.RemoveRange(oldLinks);
                        foreach (var sp in parsedSpecs)
                        {
                            db.MstCarColorSpecs.Add(new MstCarColorSpec
                            {
                                OrgId = t.OrgId,
                                ModelCode = mc,
                                ColorCode = cc,
                                SpecCode = sp,
                                CreatedDate = now,
                                CreatedBy = actor,
                                LogLUDateTime = now,
                                LogLUBy = actor
                            });
                        }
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

        app.MapPut("/api/mst/car-colors/{modelCode}/{colorCode}", async (string modelCode, string colorCode, MstCarColorUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var mc = (modelCode ?? "").Trim().ToUpperInvariant();
            var cc = (colorCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ColorCode == cc);
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.Mst_CarColor_CheckDB_CarColorNotFound", message = $"Không tìm thấy màu '{cc}' của dòng xe '{mc}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;

                if ((allCols && dto.ColorExtType is not null) || cols.Contains("ColorExtType")) row.ColorExtType = dto.ColorExtType?.Trim().ToUpperInvariant();
                if ((allCols && dto.ColorExtCode is not null) || cols.Contains("ColorExtCode")) row.ColorExtCode = dto.ColorExtCode?.Trim().ToUpperInvariant();
                if ((allCols && dto.ColorExtName is not null) || cols.Contains("ColorExtName")) row.ColorExtName = dto.ColorExtName?.Trim();
                if ((allCols && dto.ColorExtNameVN is not null) || cols.Contains("ColorExtNameVN")) row.ColorExtNameVN = dto.ColorExtNameVN?.Trim();
                if ((allCols && dto.ColorIntCode is not null) || cols.Contains("ColorIntCode")) row.ColorIntCode = dto.ColorIntCode?.Trim().ToUpperInvariant();
                if ((allCols && dto.ColorIntName is not null) || cols.Contains("ColorIntName")) row.ColorIntName = dto.ColorIntName?.Trim();
                if ((allCols && dto.ColorIntNameVN is not null) || cols.Contains("ColorIntNameVN")) row.ColorIntNameVN = dto.ColorIntNameVN?.Trim();
                if ((allCols && dto.Remark is not null) || cols.Contains("Remark")) row.Remark = dto.Remark?.Trim();

                if ((allCols && dto.ColorFee.HasValue) || cols.Contains("ColorFee"))
                {
                    if ((dto.ColorFee ?? 0m) < 0m)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarColor_Save", message = "ColorFee không được âm." });
                    }
                    row.ColorFee = dto.ColorFee ?? row.ColorFee;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarColorInvalidFlagActive", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    row.FlagActive = fa;
                }

                var actor = ActorOf(user);
                var now = DateTime.Now;
                if ((allCols && dto.SpecCodes is not null) || cols.Contains("SpecCodes"))
                {
                    var parsedSpecs = (dto.SpecCodes ?? "")
                        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => s.ToUpperInvariant())
                        .Distinct()
                        .ToList();
                    foreach (var sp in parsedSpecs)
                    {
                        if (!await db.CarSpecs.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == mc && s.SpecCode == sp && s.FlagActive == "1"))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"Mã spec '{sp}' không hợp lệ với Model '{mc}'." });
                        }
                    }
                    var oldLinks = await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId && s.ModelCode == mc && s.ColorCode == cc).ToListAsync();
                    db.MstCarColorSpecs.RemoveRange(oldLinks);
                    foreach (var sp in parsedSpecs)
                    {
                        db.MstCarColorSpecs.Add(new MstCarColorSpec
                        {
                            OrgId = t.OrgId, ModelCode = mc, ColorCode = cc, SpecCode = sp,
                            CreatedDate = now, CreatedBy = actor, LogLUDateTime = now, LogLUBy = actor
                        });
                    }
                }

                row.LogLUDateTime = now;
                row.LogLUBy = actor;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    modelCode = row.ModelCode, colorCode = row.ColorCode,
                    colorExtType = row.ColorExtType, colorExtCode = row.ColorExtCode, colorExtName = row.ColorExtName, colorExtNameVN = row.ColorExtNameVN,
                    colorIntCode = row.ColorIntCode, colorIntName = row.ColorIntName, colorIntNameVN = row.ColorIntNameVN,
                    colorFee = row.ColorFee, flagActive = row.FlagActive, remark = row.Remark, row.LogLUDateTime, row.LogLUBy
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmModel.cs — Mst_CarModel (MstCarModels)
        // =========================================================================
        app.MapGet("/api/mst/car-models", async (AppDbContext db, ITenantContext t,
            string? modelCode, string? modelProductionCode, string? flagBusinessPlan, string? flagActive, string? q,
            int? page, int? pageSize) =>
        {
            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();

            var where = " WHERE \"OrgId\" = @orgId";
            void BindFilters(DbCommand c)
            {
                AddParam(c, "@orgId", OrgParam(db, t.OrgId));
                if (!string.IsNullOrWhiteSpace(modelCode))
                {
                    where += " AND \"ModelCode\" = @mc";
                    AddParam(c, "@mc", modelCode.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(modelProductionCode))
                {
                    where += " AND \"ModelProductionCode\" = @mpc";
                    AddParam(c, "@mpc", modelProductionCode.Trim().ToUpperInvariant());
                }
                if (!string.IsNullOrWhiteSpace(flagBusinessPlan))
                {
                    where += " AND \"FlagBusinessPlan\" = @fbp";
                    AddParam(c, "@fbp", flagBusinessPlan.Trim());
                }
                if (!string.IsNullOrWhiteSpace(flagActive))
                {
                    where += " AND \"FlagActive\" = @fa";
                    AddParam(c, "@fa", flagActive.Trim());
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    where += " AND (\"ModelCode\" LIKE @q ESCAPE '\\' OR COALESCE(\"ModelName\", '') LIKE @q ESCAPE '\\' OR COALESCE(\"ModelProductionCode\", '') LIKE @q ESCAPE '\\')";
                    AddParam(c, "@q", EscapeLike(q));
                }
            }

            long total;
            await using (var cntCmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cntCmd);
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstCarModels\"" + where;
                total = Convert.ToInt64(await cntCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            var items = new List<object>();
            await using (var cmd = CreateCmd(conn))
            {
                where = " WHERE \"OrgId\" = @orgId";
                BindFilters(cmd);
                cmd.CommandText = string.Concat("SELECT \"Id\", \"ModelCode\", \"ModelProductionCode\", \"ModelName\", \"FlagBusinessPlan\", \"FlagActive\", \"QuotaDate\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\" FROM \"MstCarModels\"", where, " ORDER BY \"ModelCode\" ASC LIMIT @ps OFFSET @skip");
                AddParam(cmd, "@ps", ps);
                AddParam(cmd, "@skip", skip);
                await using var rdr = await cmd.ExecuteReaderAsync();
                int idx = 0;
                while (await rdr.ReadAsync())
                {
                    items.Add(new
                    {
                        index = skip + (++idx),
                        id = rdr.GetInt64(0),
                        modelCode = rdr.GetString(1),
                        modelProductionCode = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        modelName = rdr.IsDBNull(3) ? "" : rdr.GetString(3),
                        flagBusinessPlan = rdr.IsDBNull(4) ? "1" : rdr.GetString(4),
                        flagActive = rdr.IsDBNull(5) ? "1" : rdr.GetString(5),
                        quotaDate = ReadNullableDate(rdr, 6),
                        createdDate = ReadNullableDate(rdr, 7),
                        createdBy = rdr.IsDBNull(8) ? null : rdr.GetString(8),
                        logLUDateTime = ReadNullableDate(rdr, 9),
                        logLUBy = rdr.IsDBNull(10) ? null : rdr.GetString(10)
                    });
                }
            }
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/car-models/save", async (MstCarModelSaveBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotFound", message = "Chưa có dòng dữ liệu cần lưu." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, updated = 0, deleted = 0;
                foreach (var r in dto.Rows.Where(x => string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Thiếu ModelCode cần xóa." });
                    }
                    await using var del = CreateCmd(conn, tx);
                    del.CommandText = "DELETE FROM \"MstCarModels\" WHERE \"OrgId\" = @orgId AND \"ModelCode\" = @code";
                    AddParam(del, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(del, "@code", code);
                    if (await del.ExecuteNonQueryAsync() == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"Không tìm thấy model xe '{code}'." });
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "Model", code, "", "0", delete: true);
                    deleted++;
                }

                foreach (var r in dto.Rows.Where(x => !string.Equals(x.Action, "DELETE", StringComparison.OrdinalIgnoreCase)))
                {
                    var code = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                    var name = (r.ModelName ?? "").Trim();
                    var mpc = (r.ModelProductionCode ?? "").Trim().ToUpperInvariant();
                    if (code.Length == 0 || name.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ModelCode và ModelName không được trống." });
                    }
                    var fbp = CleanFlag(r.FlagBusinessPlan, "1")!;
                    var fa = CleanFlag(r.FlagActive, "1")!;
                    if (fbp is not ("0" or "1") || fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarModelNotMatch", message = "FlagBusinessPlan và FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    var qd = ParseFlexibleDate(r.QuotaDate);

                    bool exists;
                    await using (var chk = CreateCmd(conn, tx))
                    {
                        chk.CommandText = "SELECT COUNT(1) FROM \"MstCarModels\" WHERE \"OrgId\" = @orgId AND \"ModelCode\" = @code";
                        AddParam(chk, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(chk, "@code", code);
                        exists = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
                    }
                    if (!exists)
                    {
                        await using var ins = CreateCmd(conn, tx);
                        ins.CommandText = "INSERT INTO \"MstCarModels\" (\"OrgId\", \"ModelCode\", \"ModelProductionCode\", \"ModelName\", \"FlagBusinessPlan\", \"FlagActive\", \"QuotaDate\", \"CreatedDate\", \"CreatedBy\", \"LogLUDateTime\", \"LogLUBy\") VALUES (@orgId, @code, @mpc, @name, @fbp, @fa, @qd, @now, @actor, @now, @actor)";
                        AddParam(ins, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(ins, "@code", code);
                        AddParam(ins, "@mpc", string.IsNullOrEmpty(mpc) ? null : mpc);
                        AddParam(ins, "@name", name);
                        AddParam(ins, "@fbp", fbp);
                        AddParam(ins, "@fa", fa);
                        AddParam(ins, "@qd", DateParam(db, qd));
                        AddParam(ins, "@now", DateParam(db, now));
                        AddParam(ins, "@actor", actor);
                        await ins.ExecuteNonQueryAsync();
                        added++;
                    }
                    else
                    {
                        await using var upd = CreateCmd(conn, tx);
                        upd.CommandText = "UPDATE \"MstCarModels\" SET \"ModelProductionCode\" = @mpc, \"ModelName\" = @name, \"FlagBusinessPlan\" = @fbp, \"FlagActive\" = @fa, \"QuotaDate\" = @qd, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"ModelCode\" = @code";
                        AddParam(upd, "@mpc", string.IsNullOrEmpty(mpc) ? null : mpc);
                        AddParam(upd, "@name", name);
                        AddParam(upd, "@fbp", fbp);
                        AddParam(upd, "@fa", fa);
                        AddParam(upd, "@qd", DateParam(db, qd));
                        AddParam(upd, "@now", DateParam(db, now));
                        AddParam(upd, "@actor", actor);
                        AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                        AddParam(upd, "@code", code);
                        await upd.ExecuteNonQueryAsync();
                        updated++;
                    }
                    await SyncMasterCatalogAsync(db, t.OrgId, "Model", code, name, fa);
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

        app.MapPut("/api/mst/car-models/{modelCode}", async (string modelCode, MstCarModelUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (modelCode ?? "").Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                string? curMpc = null, curName = null, curFbp = "1", curFa = "1";
                DateTime? curQd = null;
                bool found = false;
                await using (var sel = CreateCmd(conn, tx))
                {
                    sel.CommandText = "SELECT \"ModelProductionCode\", \"ModelName\", \"FlagBusinessPlan\", \"FlagActive\", \"QuotaDate\" FROM \"MstCarModels\" WHERE \"OrgId\" = @orgId AND \"ModelCode\" = @code";
                    AddParam(sel, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(sel, "@code", code);
                    await using var rdr = await sel.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        found = true;
                        curMpc = rdr.IsDBNull(0) ? null : rdr.GetString(0);
                        curName = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
                        curFbp = rdr.IsDBNull(2) ? "1" : rdr.GetString(2);
                        curFa = rdr.IsDBNull(3) ? "1" : rdr.GetString(3);
                        curQd = ReadNullableDate(rdr, 4);
                    }
                }
                if (!found)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"Không tìm thấy model xe '{code}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.ModelProductionCode is not null) || cols.Contains("ModelProductionCode"))
                    curMpc = string.IsNullOrWhiteSpace(dto.ModelProductionCode) ? null : dto.ModelProductionCode.Trim().ToUpperInvariant();
                if ((allCols && dto.ModelName is not null) || cols.Contains("ModelName"))
                {
                    var n = (dto.ModelName ?? "").Trim();
                    if (n.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "ModelName không được trống." });
                    }
                    curName = n;
                }
                if ((allCols && dto.FlagBusinessPlan is not null) || cols.Contains("FlagBusinessPlan"))
                {
                    var v = (dto.FlagBusinessPlan ?? "").Trim();
                    if (v is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarModelNotMatch", message = "FlagBusinessPlan chỉ nhận 0 hoặc 1." });
                    }
                    curFbp = v;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var v = (dto.FlagActive ?? "").Trim();
                    if (v is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarModelNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    curFa = v;
                }
                if ((allCols && dto.QuotaDate is not null) || cols.Contains("QuotaDate"))
                    curQd = ParseFlexibleDate(dto.QuotaDate);

                var now = DateTime.Now;
                var actor = ActorOf(user);
                await using (var upd = CreateCmd(conn, tx))
                {
                    upd.CommandText = "UPDATE \"MstCarModels\" SET \"ModelProductionCode\" = @mpc, \"ModelName\" = @name, \"FlagBusinessPlan\" = @fbp, \"FlagActive\" = @fa, \"QuotaDate\" = @qd, \"LogLUDateTime\" = @now, \"LogLUBy\" = @actor WHERE \"OrgId\" = @orgId AND \"ModelCode\" = @code";
                    AddParam(upd, "@mpc", curMpc);
                    AddParam(upd, "@name", curName);
                    AddParam(upd, "@fbp", curFbp);
                    AddParam(upd, "@fa", curFa);
                    AddParam(upd, "@qd", DateParam(db, curQd));
                    AddParam(upd, "@now", DateParam(db, now));
                    AddParam(upd, "@actor", actor);
                    AddParam(upd, "@orgId", OrgParam(db, t.OrgId));
                    AddParam(upd, "@code", code);
                    await upd.ExecuteNonQueryAsync();
                }

                await SyncMasterCatalogAsync(db, t.OrgId, "Model", code, curName ?? "", curFa);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { modelCode = code, modelProductionCode = curMpc, modelName = curName, flagBusinessPlan = curFbp, flagActive = curFa, quotaDate = curQd, logLUDateTime = now, logLUBy = actor });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmQLTienTrinhThamGiaKhoaDT.cs — Mst_TrainingDtl (chỉ đọc)
        // =========================================================================
        app.MapGet("/api/mst/training-progress", async (AppDbContext db, ITenantContext t,
            string? smHyundaiCode, string? trainingUserCode, string? q, int? page, int? pageSize) =>
        {
            var qry = from p in db.TrainingParticipants
                      join c in db.TrainingCourses on new { p.OrgId, Id = p.CourseId } equals new { c.OrgId, c.Id }
                      where p.OrgId == t.OrgId
                      select new { p, c };

            if (!string.IsNullOrWhiteSpace(smHyundaiCode))
            {
                var sm = smHyundaiCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.p.SMHyundaiCode == sm);
            }
            if (!string.IsNullOrWhiteSpace(trainingUserCode))
            {
                var tc = trainingUserCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.c.TrainingUserCode == tc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x =>
                    (x.p.SMHyundaiCode != null && EF.Functions.Like(x.p.SMHyundaiCode, pat, "\\"))
                    || (x.p.SMName != null && EF.Functions.Like(x.p.SMName, pat, "\\"))
                    || EF.Functions.Like(x.c.TrainingUserCode, pat, "\\")
                    || (x.c.TrainingName != null && EF.Functions.Like(x.c.TrainingName, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var rows = await qry
                .OrderByDescending(x => x.p.OrganizeDate)
                .ThenBy(x => x.c.TrainingUserCode)
                .Skip(skip)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var smHyCodes = rows.Select(r => r.p.SMHyundaiCode).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var salesmen = smHyCodes.Count == 0
                ? new()
                : await db.SalesMen
                    .Where(s => s.OrgId == t.OrgId && s.SMHyundaiCode != null && smHyCodes.Contains(s.SMHyundaiCode))
                    .AsNoTracking().ToListAsync();

            var dealerCodes = rows.Select(r => r.c.DealerCode)
                .Concat(salesmen.Select(s => s.DealerCode))
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!)
                .Distinct()
                .ToList();
            var dealers = dealerCodes.Count == 0
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : await db.Dealers
                    .Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                    .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, i) =>
            {
                var sm = salesmen.FirstOrDefault(s => string.Equals(s.SMHyundaiCode, r.p.SMHyundaiCode, StringComparison.OrdinalIgnoreCase));
                var dCode = r.c.DealerCode ?? sm?.DealerCode ?? "";
                var dName = !string.IsNullOrWhiteSpace(dCode) && dealers.TryGetValue(dCode, out var dn) ? dn : dCode;
                return new
                {
                    index = skip + i + 1,
                    r.p.Id,
                    trainingDtlCode = r.p.TrainingDtlCode,
                    trainingUserCode = r.c.TrainingUserCode,
                    trainingName = r.c.TrainingName,
                    smHyundaiCode = r.p.SMHyundaiCode,
                    smName = r.p.SMName ?? sm?.SalesManName ?? "",
                    dealerCode = dCode,
                    dealerName = dName,
                    formalityTraining = r.p.FormalityTraining,
                    organizeDate = r.p.OrganizeDate,
                    place = r.p.Place,
                    resultIn = r.p.ResultIn,
                    resultOut = r.p.ResultOut,
                    flagActive = r.p.FlagActive
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                total,
                page = pg,
                pageSize = ps,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)),
                notFound = items.Count == 0 && (!string.IsNullOrWhiteSpace(smHyundaiCode) || !string.IsNullOrWhiteSpace(trainingUserCode) || !string.IsNullOrWhiteSpace(q)),
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmJobDuyetDonHangDuKien.cs — Mst_SettingRunJob (MstSettingRunJobs)
        // =========================================================================
        app.MapGet("/api/mst/setting-run-jobs", async (AppDbContext db, ITenantContext t,
            string? jobCode, string? flagActive, string? q, int? page, int? pageSize) =>
        {
            var qry = db.MstSettingRunJobs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(jobCode))
            {
                var jc = jobCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.JobCode == jc);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                qry = qry.Where(x => x.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x => EF.Functions.Like(x.JobCode, pat, "\\")
                    || (x.JobName != null && EF.Functions.Like(x.JobName, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var list = await qry.OrderBy(x => x.JobCode).Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                jobCode = x.JobCode,
                jobName = x.JobName,
                flagActive = x.FlagActive,
                x.CreatedDate,
                x.CreatedBy,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            }).ToList();
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/setting-run-jobs/save", async (MstSettingRunJobSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var jc = string.IsNullOrWhiteSpace(dto.JobCode) ? "AUTO_APPRORD_AMPLITUDEAPPRORD" : dto.JobCode.Trim().ToUpperInvariant();
            var fa = CleanFlag(dto.FlagActive, "1")!;
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_SettingRunJob_CheckDB_StatusNotMatched", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstSettingRunJobs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JobCode == jc);
                var created = row is null;
                if (row is null)
                {
                    row = new MstSettingRunJob
                    {
                        OrgId = t.OrgId,
                        JobCode = jc,
                        JobName = string.IsNullOrWhiteSpace(dto.JobName) ? "Duyệt đơn hàng dự kiến" : dto.JobName.Trim(),
                        FlagActive = fa,
                        CreatedDate = now,
                        CreatedBy = actor,
                        LogLUDateTime = now,
                        LogLUBy = actor,
                        UpdatedAt = now
                    };
                    db.MstSettingRunJobs.Add(row);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(dto.JobName)) row.JobName = dto.JobName.Trim();
                    row.FlagActive = fa;
                    row.LogLUDateTime = now;
                    row.LogLUBy = actor;
                    row.UpdatedAt = now;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { row.Id, jobCode = row.JobCode, jobName = row.JobName, flagActive = row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, created, message = "Thiết lập thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/setting-run-jobs/{jobCode}", async (string jobCode, MstSettingRunJobUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var jc = (jobCode ?? "").Trim().ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstSettingRunJobs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JobCode == jc);
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_CheckDB_JobCodeNotFound", message = $"Không tìm thấy job '{jc}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.JobName is not null) || cols.Contains("JobName"))
                {
                    var jn = (dto.JobName ?? "").Trim();
                    if (jn.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_SettingRunJob_Save", message = "Tên job không được trống." });
                    }
                    row.JobName = jn;
                }
                if ((allCols && dto.FlagActive is not null) || cols.Contains("FlagActive"))
                {
                    var fa = (dto.FlagActive ?? "").Trim();
                    if (fa is not ("0" or "1"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrHTC.Mst_SettingRunJob_CheckDB_StatusNotMatched", message = "FlagActive chỉ nhận 0 hoặc 1." });
                    }
                    row.FlagActive = fa;
                }

                row.LogLUDateTime = DateTime.Now;
                row.LogLUBy = ActorOf(user);
                row.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { row.Id, jobCode = row.JobCode, jobName = row.JobName, flagActive = row.FlagActive, row.LogLUDateTime, row.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmParamInventory.cs — Mst_Param (MstParams)
        // =========================================================================
        app.MapGet("/api/mst/param-inventory/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(x => x.OrgId == t.OrgId && x.Status == "1")
                .OrderBy(x => x.DealerCode)
                .Take(500)
                .Select(x => new { x.DealerCode, x.DealerName })
                .ToListAsync();
            return Results.Ok(new { dealers });
        }).RequireAuthorization();

        app.MapGet("/api/mst/param-inventory", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? paramType, string? paramCode, string? q, int? page, int? pageSize) =>
        {
            var qry = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var d = dealerCode.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.DealerCode == d);
            }
            if (!string.IsNullOrWhiteSpace(paramType))
            {
                var pt = paramType.Trim().ToUpperInvariant();
                qry = qry.Where(x => x.ParamType == pt);
            }
            if (!string.IsNullOrWhiteSpace(paramCode))
            {
                var pc = paramCode.Trim();
                var pcUp = pc.ToUpperInvariant();
                qry = qry.Where(x => x.ParamCode == pc || x.ParamCode.ToUpper() == pcUp);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLike(q);
                qry = qry.Where(x => EF.Functions.Like(x.ParamCode, pat, "\\")
                    || (x.ParamValue != null && EF.Functions.Like(x.ParamValue, pat, "\\"))
                    || (x.Description != null && EF.Functions.Like(x.Description, pat, "\\")));
            }

            var (pg, ps, skip) = NormalizePage(page, pageSize);
            var total = await qry.CountAsync();
            var list = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.ParamType).ThenBy(x => x.ParamCode).Skip(skip).Take(ps).AsNoTracking().ToListAsync();
            var items = list.Select((x, i) => new
            {
                index = skip + i + 1,
                x.Id,
                dealerCode = x.DealerCode,
                paramCode = x.ParamCode,
                paramType = x.ParamType,
                paramValue = x.ParamValue,
                description = x.Description,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();
            return Results.Ok(new { count = items.Count, total, page = pg, pageSize = ps, totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)ps)), items });
        }).RequireAuthorization();

        app.MapPost("/api/mst/param-inventory/save", async (MstParamInventorySaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scopedDealer = ResolveDealerScopeW4(user, dto.DealerCode);
            var dealer = string.IsNullOrWhiteSpace(scopedDealer) ? "DL01" : scopedDealer;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode) && !string.Equals(dto.DealerCode.Trim(), dealer, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "Không được phép cập nhật tham số kho của đại lý khác." });

            var mcc = (dto.MethodCostCapital ?? "").Trim().ToUpperInvariant();
            var dateMcc = (dto.DateCostCapital ?? "").Trim().ToUpperInvariant();

            if (mcc is not ("FIFO" or "AVERAGE"))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "Phương pháp tính giá vốn chỉ nhận FIFO hoặc AVERAGE." });

            if (mcc == "AVERAGE" && dateMcc is not ("BIS" or "BM"))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "Bạn chưa chọn thời điểm tính giá vốn (BIS hoặc BM)." });

            if (mcc == "FIFO") dateMcc = "";

            if (!await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_NotExist", message = $"Đại lý '{dealer}' không tồn tại." });

            var actor = ActorOf(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                async Task UpsertParamAsync(string code, string val, string desc)
                {
                    var p = await db.MstParams.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ParamCode == code);
                    if (p is null)
                    {
                        db.MstParams.Add(new MstParam
                        {
                            OrgId = t.OrgId,
                            DealerCode = dealer,
                            ParamCode = code,
                            ParamType = "MCC",
                            ParamValue = val,
                            Description = desc,
                            CreatedAt = now,
                            LogLUDateTime = now,
                            LogLUBy = actor
                        });
                    }
                    else
                    {
                        p.ParamType = "MCC";
                        p.ParamValue = val;
                        p.Description ??= desc;
                        p.LogLUDateTime = now;
                        p.LogLUBy = actor;
                    }
                }

                await UpsertParamAsync("MCC", mcc, "Phương pháp tính giá vốn xuất kho");
                await UpsertParamAsync("DateMCC", dateMcc, "Thời điểm tính giá vốn bình quân");
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { dealerCode = dealer, methodCostCapital = mcc, dateCostCapital = dateMcc, logLUDateTime = now, logLUBy = actor, message = "Đã lưu cấu hình phương pháp tính giá vốn!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/mst/param-inventory/{dealerCode}/{paramCode}", async (string dealerCode, string paramCode, MstParamInventoryUpdDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scopedDealer = ResolveDealerScopeW4(user, dealerCode);
            var dealer = string.IsNullOrWhiteSpace(scopedDealer) ? (dealerCode ?? "").Trim().ToUpperInvariant() : scopedDealer;
            if (!string.IsNullOrWhiteSpace(dealerCode) && !string.Equals(dealerCode.Trim(), dealer, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "Không được phép cập nhật tham số kho của đại lý khác." });

            var rawCode = (paramCode ?? "").Trim();
            var pCodeUpper = rawCode.ToUpperInvariant();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var row = await db.MstParams.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && (x.ParamCode == rawCode || x.ParamCode == pCodeUpper || (pCodeUpper == "DATEMCC" && x.ParamCode == "DateMCC")));
                if (row is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new { error = "ErrCarSv.Mst_Param_NotExist", message = $"Không tìm thấy tham số '{rawCode}' cho đại lý '{dealer}'." });
                }

                var cols = ParseFtCols(dto.FtColsUpd);
                bool allCols = cols.Count == 0;
                if ((allCols && dto.ParamValue is not null) || cols.Contains("ParamValue"))
                {
                    var val = (dto.ParamValue ?? "").Trim().ToUpperInvariant();
                    if (pCodeUpper == "MCC" && val is not ("FIFO" or "AVERAGE"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "ParamValue của MCC chỉ nhận FIFO hoặc AVERAGE." });
                    }
                    if (pCodeUpper == "DATEMCC" && val.Length > 0 && val is not ("BIS" or "BM"))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "ErrCarSv.Mst_Param_Update", message = "ParamValue của DateMCC chỉ nhận BIS hoặc BM." });
                    }
                    row.ParamValue = val;
                }
                if ((allCols && dto.Description is not null) || cols.Contains("Description"))
                    row.Description = dto.Description?.Trim();

                row.LogLUDateTime = DateTime.Now;
                row.LogLUBy = ActorOf(user);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { dealerCode = row.DealerCode, paramCode = row.ParamCode, paramType = row.ParamType, paramValue = row.ParamValue, description = row.Description, row.LogLUDateTime, row.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();
    }
}

public sealed record MstProvinceRowDto(string? ProvinceCode, string? ProvinceName, string? AreaCode, string? FlagActive, string? Action);
public sealed record MstProvinceSaveBatchDto(List<MstProvinceRowDto>? Rows);
public sealed record MstProvinceUpdDto(string? ProvinceName, string? AreaCode, string? FlagActive, string? FtColsUpd);

public sealed record MstDistrictRowDto(string? ProvinceCode, string? DistrictCode, string? DistrictName, string? FlagActive, string? Action);
public sealed record MstDistrictSaveBatchDto(List<MstDistrictRowDto>? Rows);
public sealed record MstDistrictUpdDto(string? DistrictName, string? FlagActive, string? FtColsUpd);

public sealed record MstDealerTypeRowDto(string? DealerType, string? DealerTypeName, string? FlagActive, string? Action);
public sealed record MstDealerTypeSaveBatchDto(List<MstDealerTypeRowDto>? Rows);
public sealed record MstDealerTypeUpdDto(string? DealerTypeName, string? FlagActive, string? FtColsUpd);

public sealed record MstCustomerBaseRowDto(string? CustomerBaseCode, string? CustomerBaseName, string? FlagActive, string? Action);
public sealed record MstCustomerBaseSaveBatchDto(List<MstCustomerBaseRowDto>? Rows);
public sealed record MstCustomerBaseUpdDto(string? CustomerBaseName, string? FlagActive, string? FtColsUpd);

public sealed record MstCertificateRowDto(string? DepartmentCode, string? SMType, string? CertificateCode, string? CertificateName, string? FlagActive, string? Action);
public sealed record MstCertificateSaveBatchDto(List<MstCertificateRowDto>? Rows);
public sealed record MstCertificateUpdDto(string? DepartmentCode, string? CertificateName, string? FlagActive, string? FtColsUpd);

public sealed record MstCarCancelTypeRowDto(string? CarCancelType, string? CarCancelTypeName, string? FlagActive, string? Action);
public sealed record MstCarCancelTypeSaveBatchDto(List<MstCarCancelTypeRowDto>? Rows);
public sealed record MstCarCancelTypeUpdDto(string? CarCancelTypeName, string? FlagActive, string? FtColsUpd);

public sealed record MstContractCancelTypeRowDto(string? ContractUpdateType, string? ContractUpdateTypeName, string? FlagActive, string? Action);
public sealed record MstContractCancelTypeSaveBatchDto(List<MstContractCancelTypeRowDto>? Rows);
public sealed record MstContractCancelTypeUpdDto(string? ContractUpdateTypeName, string? FlagActive, string? FtColsUpd);

public sealed record MstCarColorRowDto(
    string? ModelCode, string? ColorCode, string? SpecCodes,
    string? ColorExtType, string? ColorExtCode, string? ColorExtName, string? ColorExtNameVN,
    string? ColorIntCode, string? ColorIntName, string? ColorIntNameVN,
    decimal ColorFee, string? FlagActive, string? Remark, string? Action);
public sealed record MstCarColorSaveBatchDto(List<MstCarColorRowDto>? Rows);
public sealed record MstCarColorUpdDto(
    string? SpecCodes, string? ColorExtType, string? ColorExtCode, string? ColorExtName, string? ColorExtNameVN,
    string? ColorIntCode, string? ColorIntName, string? ColorIntNameVN,
    decimal? ColorFee, string? FlagActive, string? Remark, string? FtColsUpd);

public sealed record MstCarModelRowDto(
    string? ModelCode, string? ModelProductionCode, string? ModelName,
    string? FlagBusinessPlan, string? FlagActive, string? QuotaDate, string? Action);
public sealed record MstCarModelSaveBatchDto(List<MstCarModelRowDto>? Rows);
public sealed record MstCarModelUpdDto(
    string? ModelProductionCode, string? ModelName,
    string? FlagBusinessPlan, string? FlagActive, string? QuotaDate, string? FtColsUpd);

public sealed record MstSettingRunJobSaveDto(string? JobCode, string? JobName, string? FlagActive);
public sealed record MstSettingRunJobUpdDto(string? JobName, string? FlagActive, string? FtColsUpd);

public sealed record MstParamInventorySaveDto(string? DealerCode, string? MethodCostCapital, string? DateCostCapital);
public sealed record MstParamInventoryUpdDto(string? ParamValue, string? Description, string? FtColsUpd);
