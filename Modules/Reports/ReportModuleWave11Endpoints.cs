using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 11 FINAL — 13 báo cáo cuối cùng (121..133 / 133 = 100% MOD_REPORTS):
/// 1) FrmBCChiTieuKinhDoanhKyVong.cs       — Rpt_SalesExpectedTarget_Get / _Save (delete)
/// 2) FrmBCChiTieuKinhDoanhKyVongDetail.cs — Rpt_SalesExpectedTarget_Get / _Calc / _Save
/// 3) FrmBCDuBaoDatHangHTMV.cs             — Ord_OrderPlan_HTMV_Get / _GetWH
/// 4) FrmBCDuBaoDatHangHTMVDetail.cs       — Ord_OrderPlan_HTMV_Get / _Update
/// 5) FrmBaoCaoTongHop.cs                  — Rpt_Sale_BaoCaoTongHopGet (27 chỉ số Rpt_BCTH)
/// 6) FrmPivotDuKienCoLXX.cs               — Rpt_CarDeliveryOrderExpect
/// 7) FrmPivotKHSX_Rpt.cs                  — MMS_Rpt_MnfPlanSummary_ForMonth
/// 8) FrmPivotMnfPlan_MnfSummary.cs        — MMS_Rpt_MnfPlan_MnfSummary
/// 9) FrmPivotMoi.cs                       — Rpt_BaoCaoMoi / Rpt_BaoCaoMoi_Mst
/// 10) FrmPivotRptSalesPolicy.cs           — Rpt_SPL_SPSupportRetail
/// 11) FrmPivotXNK.cs                      — Car_VIN_Get / SearchVinlistDetail
/// 12) FrmRptMaster.cs                     — RptMaster (8 phân hệ theo tháng)
/// 13) FrmRptMasterData.cs                 — Rpt_MasterData / Rpt_MasterData_WH
/// </summary>
public static class ReportModuleWave11Endpoints
{
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);

    private static readonly (string Code, string Label)[] BcthIndicators =
    {
        ("SALE_DOANHSOBANHANG", "Doanh số Bán Hàng"),
        ("SALE_BANLE", "Bán lẻ"),
        ("SALE_BANXETAXI", "Bán taxi"),
        ("SALE_BANNGANG", "Bán ngang"),
        ("SALE_DOANHSOTTC", "Doanh số bán thị trường chính"),
        ("SALE_XEBANTAITINH", "Xe Hyundai bán tại tỉnh"),
        ("SALE_TVBH", "Số lượng TVBH"),
        ("SALE_TONKHO", "Tồn kho"),
        ("SALE_XECHUAGIAOTRONGHD", "Số lượng xe chưa được giao trong hợp đông"),
        ("SALE_BOTON", "B/O tồn"),
        ("SALE_NHAPKHOHTC", "Xe nhập kho từ HTC"),
        ("SALE_MUANGANG", "Mua ngang"),
        ("SALE_TONKHONAMTRUOC", "Xe tồn kho năm trước"),
        ("SALE_DOANHSOBANHANGNAMTRUOC", "Doanh số bán hàng Cùng kỳ năm trước"),
        ("SALE_DOANHSOBANHANGTHANGTRUOC", "Doanh số bán hàng Tháng trước"),
        ("SALE_TONKHO6THANG", "Xe tồn kho trên 6 tháng"),
        ("CARSV_LUOTXEDV", "Lượt xe Dịch Vụ"),
        ("CARSV_LUOTXEHYUNDAI", "Lượt xe Hyundai"),
        ("CARSV_DOANHTHUDV", "Doanh Thu DV"),
        ("CARSV_DOANHTHUHYUNDAI", "Doanh thu xe Hyundai"),
        ("CARSV_LUOTXEHYUNDAITAITINH", "Lượt xe Hyundai tại tỉnh"),
        ("HCC_TONGKN", "Tổng số KN"),
        ("HCC_KNXULY", "KN đã được xử lý"),
        ("HCC_KNBANHANG", "KN về bán hàng"),
        ("HCC_KNDICHVU", "KN về dịch vụ"),
        ("HCC_KNHTC", "KN đến HTC"),
        ("SALE_PHATSINHTRONGKY", "Phát sinh hợp đồng trong kỳ"),
    };

    private static readonly Dictionary<string, int> ShopOrderMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["XH"] = 1,
        ["XS"] = 2,
        ["XLR"] = 3,
        ["XKTCL"] = 4,
        ["PRC"] = 5
    };

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static bool CheckWhFlag(string? checkWH) =>
        string.Equals(checkWH, "1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(checkWH, "true", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM-dd", "yyyy/MM/dd", "dd/MM/yyyy" },
                   CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
               || DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
    }

    private static bool TryParseMonth(string? s, out DateTime monthStart)
    {
        monthStart = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        if (DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM", "yyyy/MM", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            monthStart = new DateTime(parsed.Year, parsed.Month, 1);
            return true;
        }
        return false;
    }

    private static List<string> EnumerateMonths(DateTime fromMonth, DateTime toMonth)
    {
        var list = new List<string>();
        var cur = new DateTime(fromMonth.Year, fromMonth.Month, 1);
        var end = new DateTime(toMonth.Year, toMonth.Month, 1);
        while (cur <= end && list.Count < 48)
        {
            list.Add(cur.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            cur = cur.AddMonths(1);
        }
        return list;
    }

    private static async Task<(bool isHtc, string? userDealer)> ResolveDealerScopeAsync(
        AppDbContext db, Guid orgId, ClaimsPrincipal user, string? explicitUserDealer)
    {
        var role = (user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role") ?? "").Trim().ToLowerInvariant();
        var claimDealer = (user.FindFirstValue("dealer")
            ?? user.FindFirstValue("DealerCode")
            ?? user.FindFirstValue("dealer_code")
            ?? user.FindFirstValue("dealerCode")
            ?? "").Trim();
        var expDealer = (explicitUserDealer ?? "").Trim();

        static bool IsHtcCode(string code) =>
            string.Equals(code, "HTC", StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase);

        var isAdminOrHtcRole = role is "admin" or "htc" or "htc_staff" or "staff" or "manager";

        if (!string.IsNullOrEmpty(expDealer))
        {
            if (IsHtcCode(expDealer))
                return (isAdminOrHtcRole || IsHtcCode(claimDealer))
                    ? (true, null)
                    : (false, string.IsNullOrEmpty(claimDealer) ? "__NONE__" : claimDealer);

            var isDirectExp = await db.Dealers.AsNoTracking()
                .AnyAsync(d => d.OrgId == orgId && d.DealerCode == expDealer && d.FlagDirect == "1");
            if (isDirectExp && (isAdminOrHtcRole || string.Equals(claimDealer, expDealer, StringComparison.OrdinalIgnoreCase)))
                return (true, null);

            if (isAdminOrHtcRole || IsHtcCode(claimDealer))
                return (false, expDealer);
        }

        if (isAdminOrHtcRole)
            return (true, null);

        var eff = claimDealer;
        if (string.IsNullOrEmpty(eff))
            return (false, "__NONE__");

        if (IsHtcCode(eff))
            return (true, null);

        var isDirectClaim = await db.Dealers.AsNoTracking()
            .AnyAsync(d => d.OrgId == orgId && d.DealerCode == eff && d.FlagDirect == "1");
        return isDirectClaim ? (true, null) : (false, eff);
    }

    private static IResult? GuardDealerScope(bool isHtc, string? effUserDealer, string? requestedDealer, string errNs)
    {
        if (isHtc) return null;
        var safeNs = string.Equals(errNs, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNs;
        if (string.IsNullOrEmpty(effUserDealer) || effUserDealer == "__NONE__")
            return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = "Không xác định được phạm vi đại lý của người dùng." }, statusCode: 403);
        if (!string.IsNullOrWhiteSpace(requestedDealer) && !string.Equals(requestedDealer.Trim(), effUserDealer, StringComparison.OrdinalIgnoreCase))
            return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = $"Đại lý {effUserDealer} không có quyền truy cập dữ liệu của đại lý {requestedDealer}." }, statusCode: 403);
        return null;
    }

    private static IResult? GuardHtcOnly(bool isHtc, string? effUserDealer, string errNs)
    {
        if (isHtc && string.IsNullOrEmpty(effUserDealer)) return null;
        var safeNs = string.Equals(errNs, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNs;
        return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = "Chức năng chỉ dành cho tài khoản HTC." }, statusCode: 403);
    }

    private static string EscapeCsv(string s)
    {
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static IResult CsvResult(string fileName, string[] headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(EscapeCsv)));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", r.Select(v => EscapeCsv(Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""))));
        var bytes = new UTF8Encoding(true).GetBytes(sb.ToString());
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static string ComputeAreaFromDealer(string? dealerCode)
    {
        var dc = (dealerCode ?? "").Trim().ToUpperInvariant();
        if (dc.Contains("VN") || dc.Contains("HTC") || dc.Contains("VU")) return "MB";
        if (dc.Contains("VS")) return "MN";
        if (dc.Contains("VC")) return "MT";
        return "MB";
    }

    private static string TranslateRptMasterDataType(string? rptType) => (rptType ?? "").Trim().ToUpperInvariant() switch
    {
        "BANLE" => "Bán lẻ",
        "BANBUON" => "Bán buôn",
        "DATHANG" => "Đặt hàng",
        "TONKHOHTC" => "Tồn kho HTC",
        "TONKHODAILY" => "Tồn kho Đại lý",
        "TONKHOHTCDAILY" => "Tồn kho HTC + Đại lý",
        "TONBODAILY" => "Tồn B/O Đại lý",
        var other => other
    };

    private static string TranslatePivotMoiStatus(string? raw) => (raw ?? "").Trim() switch
    {
        "SELLCUSTOMER" => "Đã Bán Lẻ",
        "SELLDEALER" => "Đã Bán Ngang",
        "INSTOCK" => "Tại Kho",
        "ONWAY" => "Đang Trên Đường",
        "BUYDEALER" => "Tồn Mua Ngang",
        "UNKNOWN" => "Ngoại lệ",
        "BOChuaXuatKho" => "BO Xe Đã LXX Chưa Xuất Kho",
        "BODangMapVIN" => "BO Xe Đang MAPVIN",
        "BOKhongVINQuaKhu" => "BO tháng N- (Không Vin)",
        "BOKhongVINHienTai" => "BO tháng N (Không Vin)",
        "BOKhongVINTuongLai" => "BO Tháng N + (Không Vin)",
        var other => other
    };

    private static string TranslateDeliveryRangeType(string? raw) => (raw ?? "").Trim() switch
    {
        "DlvImmediate" => "Giao ngay",
        "DlvThisWeek" => "Trong tuần",
        "DlvNextWeek" => "Tuần tới",
        "DlvOverNextWeek" => "Chưa có KH",
        var other => other
    };

    private static DbParameter AddParam(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
        return p;
    }

    private static async Task ExecuteNonQueryAsync(DbConnection conn, string sql, params (string name, object? val)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, val) in parameters) AddParam(cmd, name, val);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string SqlStr(DbDataReader r, int idx) => r.IsDBNull(idx) ? "" : Convert.ToString(r.GetValue(idx), CultureInfo.InvariantCulture) ?? "";
    private static decimal SqlDec(DbDataReader r, int idx) => r.IsDBNull(idx) ? 0m : Convert.ToDecimal(r.GetValue(idx), CultureInfo.InvariantCulture);
    private static int SqlInt(DbDataReader r, int idx) => r.IsDBNull(idx) ? 0 : Convert.ToInt32(r.GetValue(idx), CultureInfo.InvariantCulture);

    // =========================================================================
    // TẦNG 1: SCHEMA IDEMPOTENT (SQLite + Postgres) & SEED CLEAN-DB
    // =========================================================================
    private static async Task EnsureSchemaAsync(AppDbContext db, Guid orgId)
    {
        await SchemaLock.WaitAsync();
        try
        {
            await ReportModuleSeeder.EnsureReadyAsync(db, orgId);

            var isPg = db.Database.IsNpgsql();
            var ddls = isPg
                ? new[]
                {
                    @"CREATE TABLE IF NOT EXISTS public.""RptBcthSnapshots"" (
                        ""Id"" bigserial PRIMARY KEY,
                        ""OrgId"" uuid NOT NULL,
                        ""DealerCode"" text NOT NULL,
                        ""DateReport"" text NOT NULL,
                        ""StatusReport"" text NOT NULL DEFAULT 'F',
                        ""Sale_DoanhSoBanHang"" numeric NOT NULL DEFAULT 0,
                        ""Sale_BanLe"" numeric NOT NULL DEFAULT 0,
                        ""Sale_BanXeTaxi"" numeric NOT NULL DEFAULT 0,
                        ""Sale_BanNgang"" numeric NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoTTC"" numeric NOT NULL DEFAULT 0,
                        ""Sale_XeBanTaiTinh"" numeric NOT NULL DEFAULT 0,
                        ""Sale_TVBH"" numeric NOT NULL DEFAULT 0,
                        ""Sale_TonKho"" numeric NOT NULL DEFAULT 0,
                        ""Sale_XeChuaGiaoTrongHD"" numeric NOT NULL DEFAULT 0,
                        ""Sale_BOTon"" numeric NOT NULL DEFAULT 0,
                        ""Sale_NhapKhoHTC"" numeric NOT NULL DEFAULT 0,
                        ""Sale_MuaNgang"" numeric NOT NULL DEFAULT 0,
                        ""Sale_TonKhoNamTruoc"" numeric NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoBanHangNamTruoc"" numeric NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoBanHangThangTruoc"" numeric NOT NULL DEFAULT 0,
                        ""Sale_TonKho6Thang"" numeric NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeDV"" numeric NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeHyundai"" numeric NOT NULL DEFAULT 0,
                        ""CarSv_DoanhThuDV"" numeric NOT NULL DEFAULT 0,
                        ""CarSv_DoanhThuHyundai"" numeric NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeHyundaiTaiTinh"" numeric NOT NULL DEFAULT 0,
                        ""HCC_TongKN"" numeric NOT NULL DEFAULT 0,
                        ""HCC_KNXuLy"" numeric NOT NULL DEFAULT 0,
                        ""HCC_KNBanHang"" numeric NOT NULL DEFAULT 0,
                        ""HCC_KNDichVu"" numeric NOT NULL DEFAULT 0,
                        ""HCC_KNHTC"" numeric NOT NULL DEFAULT 0,
                        ""Sale_PhatSinhTrongKy"" numeric NOT NULL DEFAULT 0
                    )",
                    @"CREATE TABLE IF NOT EXISTS public.""RptMasterDataByDealers"" (
                        ""Id"" bigserial PRIMARY KEY,
                        ""OrgId"" uuid NOT NULL,
                        ""RptType"" text NOT NULL,
                        ""DealerCode"" text NOT NULL,
                        ""ModelCode"" text NOT NULL,
                        ""SpecCode"" text NOT NULL,
                        ""ColorExtCode"" text NOT NULL,
                        ""RptMonth"" text NOT NULL,
                        ""Qty"" numeric NOT NULL DEFAULT 0
                    )",
                    @"CREATE TABLE IF NOT EXISTS public.""MnfPlMnfPlans"" (
                        ""Id"" bigserial PRIMARY KEY,
                        ""OrgId"" uuid NOT NULL,
                        ""LotNo"" text NOT NULL,
                        ""ShopCCCode"" text NOT NULL,
                        ""LineCode"" text NOT NULL,
                        ""OrderNo"" text NOT NULL,
                        ""SpecCode"" text NOT NULL,
                        ""SpecDescription"" text NOT NULL,
                        ""ModelCode"" text NOT NULL,
                        ""ModelName"" text NOT NULL,
                        ""ColorCode"" text NOT NULL,
                        ""ColorExtNameVN"" text NOT NULL,
                        ""ColorIntNameVN"" text NOT NULL,
                        ""MnfPlMonth"" text NOT NULL,
                        ""EffDate"" text NOT NULL,
                        ""QtyPlan"" integer NOT NULL DEFAULT 0,
                        ""QtyMnf"" integer NOT NULL DEFAULT 0,
                        ""MnfIdx"" text NOT NULL
                    )",
                    @"CREATE TABLE IF NOT EXISTS public.""RptSalesExpectedTargetSnapDtls"" (
                        ""Id"" bigserial PRIMARY KEY,
                        ""OrgId"" uuid NOT NULL,
                        ""RptSaleExpTgNo"" text NOT NULL,
                        ""AreaRootCode"" text NOT NULL,
                        ""PayloadJson"" text NOT NULL
                    )",
                    @"CREATE TABLE IF NOT EXISTS public.""RptSalesExpectedTargetSnapSpecs"" (
                        ""Id"" bigserial PRIMARY KEY,
                        ""OrgId"" uuid NOT NULL,
                        ""RptSaleExpTgNo"" text NOT NULL,
                        ""DealerCode"" text NOT NULL,
                        ""ProvinceCode"" text NOT NULL,
                        ""AreaRootCode"" text NOT NULL,
                        ""PayloadJson"" text NOT NULL
                    )"
                }
                : new[]
                {
                    @"CREATE TABLE IF NOT EXISTS ""RptBcthSnapshots"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""OrgId"" TEXT NOT NULL,
                        ""DealerCode"" TEXT NOT NULL,
                        ""DateReport"" TEXT NOT NULL,
                        ""StatusReport"" TEXT NOT NULL DEFAULT 'F',
                        ""Sale_DoanhSoBanHang"" REAL NOT NULL DEFAULT 0,
                        ""Sale_BanLe"" REAL NOT NULL DEFAULT 0,
                        ""Sale_BanXeTaxi"" REAL NOT NULL DEFAULT 0,
                        ""Sale_BanNgang"" REAL NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoTTC"" REAL NOT NULL DEFAULT 0,
                        ""Sale_XeBanTaiTinh"" REAL NOT NULL DEFAULT 0,
                        ""Sale_TVBH"" REAL NOT NULL DEFAULT 0,
                        ""Sale_TonKho"" REAL NOT NULL DEFAULT 0,
                        ""Sale_XeChuaGiaoTrongHD"" REAL NOT NULL DEFAULT 0,
                        ""Sale_BOTon"" REAL NOT NULL DEFAULT 0,
                        ""Sale_NhapKhoHTC"" REAL NOT NULL DEFAULT 0,
                        ""Sale_MuaNgang"" REAL NOT NULL DEFAULT 0,
                        ""Sale_TonKhoNamTruoc"" REAL NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoBanHangNamTruoc"" REAL NOT NULL DEFAULT 0,
                        ""Sale_DoanhSoBanHangThangTruoc"" REAL NOT NULL DEFAULT 0,
                        ""Sale_TonKho6Thang"" REAL NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeDV"" REAL NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeHyundai"" REAL NOT NULL DEFAULT 0,
                        ""CarSv_DoanhThuDV"" REAL NOT NULL DEFAULT 0,
                        ""CarSv_DoanhThuHyundai"" REAL NOT NULL DEFAULT 0,
                        ""CarSv_LuotXeHyundaiTaiTinh"" REAL NOT NULL DEFAULT 0,
                        ""HCC_TongKN"" REAL NOT NULL DEFAULT 0,
                        ""HCC_KNXuLy"" REAL NOT NULL DEFAULT 0,
                        ""HCC_KNBanHang"" REAL NOT NULL DEFAULT 0,
                        ""HCC_KNDichVu"" REAL NOT NULL DEFAULT 0,
                        ""HCC_KNHTC"" REAL NOT NULL DEFAULT 0,
                        ""Sale_PhatSinhTrongKy"" REAL NOT NULL DEFAULT 0
                    )",
                    @"CREATE TABLE IF NOT EXISTS ""RptMasterDataByDealers"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""OrgId"" TEXT NOT NULL,
                        ""RptType"" TEXT NOT NULL,
                        ""DealerCode"" TEXT NOT NULL,
                        ""ModelCode"" TEXT NOT NULL,
                        ""SpecCode"" TEXT NOT NULL,
                        ""ColorExtCode"" TEXT NOT NULL,
                        ""RptMonth"" TEXT NOT NULL,
                        ""Qty"" REAL NOT NULL DEFAULT 0
                    )",
                    @"CREATE TABLE IF NOT EXISTS ""MnfPlMnfPlans"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""OrgId"" TEXT NOT NULL,
                        ""LotNo"" TEXT NOT NULL,
                        ""ShopCCCode"" TEXT NOT NULL,
                        ""LineCode"" TEXT NOT NULL,
                        ""OrderNo"" TEXT NOT NULL,
                        ""SpecCode"" TEXT NOT NULL,
                        ""SpecDescription"" TEXT NOT NULL,
                        ""ModelCode"" TEXT NOT NULL,
                        ""ModelName"" TEXT NOT NULL,
                        ""ColorCode"" TEXT NOT NULL,
                        ""ColorExtNameVN"" TEXT NOT NULL,
                        ""ColorIntNameVN"" TEXT NOT NULL,
                        ""MnfPlMonth"" TEXT NOT NULL,
                        ""EffDate"" TEXT NOT NULL,
                        ""QtyPlan"" INTEGER NOT NULL DEFAULT 0,
                        ""QtyMnf"" INTEGER NOT NULL DEFAULT 0,
                        ""MnfIdx"" TEXT NOT NULL
                    )",
                    @"CREATE TABLE IF NOT EXISTS ""RptSalesExpectedTargetSnapDtls"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""OrgId"" TEXT NOT NULL,
                        ""RptSaleExpTgNo"" TEXT NOT NULL,
                        ""AreaRootCode"" TEXT NOT NULL,
                        ""PayloadJson"" TEXT NOT NULL
                    )",
                    @"CREATE TABLE IF NOT EXISTS ""RptSalesExpectedTargetSnapSpecs"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""OrgId"" TEXT NOT NULL,
                        ""RptSaleExpTgNo"" TEXT NOT NULL,
                        ""DealerCode"" TEXT NOT NULL,
                        ""ProvinceCode"" TEXT NOT NULL,
                        ""AreaRootCode"" TEXT NOT NULL,
                        ""PayloadJson"" TEXT NOT NULL
                    )"
                };

            foreach (var ddl in ddls)
            {
                try { await db.Database.ExecuteSqlRawAsync(ddl); }
                catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] ReportModuleWave11Endpoints non-critical fallback: {ex.Message}"); }
            }

            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                object orgVal = isPg ? orgId : orgId.ToString();
                var dealers = await db.Dealers.AsNoTracking()
                    .Where(d => d.OrgId == orgId && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                    .OrderBy(d => d.DealerCode)
                    .Take(6)
                    .Select(d => d.DealerCode)
                    .ToListAsync();
                if (dealers.Count == 0) dealers = new List<string> { "VN001", "VC001", "VS001" };

                // Seed RptBcthSnapshots nếu chưa có dữ liệu cho OrgId
                var bcthTbl = isPg ? "public.\"RptBcthSnapshots\"" : "\"RptBcthSnapshots\"";
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = string.Concat("SELECT COUNT(1) FROM ", bcthTbl, " WHERE \"OrgId\" = @orgId");
                    AddParam(chk, "@orgId", orgVal);
                    var cnt = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    if (cnt == 0)
                    {
                        var now = DateTime.UtcNow;
                        var prevMonth = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
                        var curMonth = new DateTime(now.Year, now.Month, 1);
                        var seedDates = new List<DateTime>
                        {
                            prevMonth,
                            curMonth,
                            new DateTime(now.Year - 3, 6, 1),
                            new DateTime(now.Year - 2, 6, 1),
                            new DateTime(now.Year - 1, 6, 1),
                        }.Distinct().ToList();

                        var insertSql = $@"INSERT INTO {bcthTbl} (
                            ""OrgId"", ""DealerCode"", ""DateReport"", ""StatusReport"",
                            ""Sale_DoanhSoBanHang"", ""Sale_BanLe"", ""Sale_BanXeTaxi"", ""Sale_BanNgang"", ""Sale_DoanhSoTTC"",
                            ""Sale_XeBanTaiTinh"", ""Sale_TVBH"", ""Sale_TonKho"", ""Sale_XeChuaGiaoTrongHD"", ""Sale_BOTon"",
                            ""Sale_NhapKhoHTC"", ""Sale_MuaNgang"", ""Sale_TonKhoNamTruoc"", ""Sale_DoanhSoBanHangNamTruoc"",
                            ""Sale_DoanhSoBanHangThangTruoc"", ""Sale_TonKho6Thang"",
                            ""CarSv_LuotXeDV"", ""CarSv_LuotXeHyundai"", ""CarSv_DoanhThuDV"", ""CarSv_DoanhThuHyundai"", ""CarSv_LuotXeHyundaiTaiTinh"",
                            ""HCC_TongKN"", ""HCC_KNXuLy"", ""HCC_KNBanHang"", ""HCC_KNDichVu"", ""HCC_KNHTC"", ""Sale_PhatSinhTrongKy""
                        ) VALUES (
                            @orgId, @dc, @dt, 'F',
                            @s1, @s2, @s3, @s4, @s5,
                            @s6, @s7, @s8, @s9, @s10,
                            @s11, @s12, @s13, @s14,
                            @s15, @s16,
                            @c1, @c2, @c3, @c4, @c5,
                            @h1, @h2, @h3, @h4, @h5, @s17
                        )";
                        for (int di = 0; di < dealers.Count; di++)
                        {
                            var dc = dealers[di];
                            var mult = di + 1;
                            foreach (var sd in seedDates)
                            {
                                await ExecuteNonQueryAsync(conn, insertSql,
                                    ("@orgId", orgVal),
                                    ("@dc", dc),
                                    ("@dt", sd.ToString("yyyy-MM-01", CultureInfo.InvariantCulture)),
                                    ("@s1", 45m * mult), ("@s2", 38m * mult), ("@s3", 3m * mult), ("@s4", 4m * mult), ("@s5", 32m * mult),
                                    ("@s6", 28m * mult), ("@s7", 12m + mult), ("@s8", 18m * mult), ("@s9", 9m * mult), ("@s10", 6m * mult),
                                    ("@s11", 40m * mult), ("@s12", 2m * mult), ("@s13", 5m * mult), ("@s14", 39m * mult),
                                    ("@s15", 42m * mult), ("@s16", 1m * mult),
                                    ("@c1", 210m * mult), ("@c2", 185m * mult), ("@c3", 320m * mult), ("@c4", 295m * mult), ("@c5", 160m * mult),
                                    ("@h1", 4m * mult), ("@h2", 4m * mult), ("@h3", 2m * mult), ("@h4", 2m * mult), ("@h5", 1m), ("@s17", 41m * mult));
                            }
                        }
                    }
                }

                // Seed RptMasterDataByDealers nếu trống
                var mdTbl = isPg ? "public.\"RptMasterDataByDealers\"" : "\"RptMasterDataByDealers\"";
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = string.Concat("SELECT COUNT(1) FROM ", mdTbl, " WHERE \"OrgId\" = @orgId");
                    AddParam(chk, "@orgId", orgVal);
                    var cnt = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    if (cnt == 0)
                    {
                        var curYm = DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                        var prevYm = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                        var spec = await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId);
                        var mdl = spec?.ModelCode ?? "ACCENT";
                        var spc = spec?.SpecCode ?? "ACC-AT";
                        var clr = await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId).Select(c => c.ColorExtCode).FirstOrDefaultAsync() ?? "W";

                        var insMd = $@"INSERT INTO {mdTbl} (""OrgId"", ""RptType"", ""DealerCode"", ""ModelCode"", ""SpecCode"", ""ColorExtCode"", ""RptMonth"", ""Qty"")
                                       VALUES (@orgId, @rt, @dc, @mc, @sc, @cc, @ym, @qty)";
                        var types = new[] { ("BANLE", 14m), ("BANBUON", 18m), ("DATHANG", 20m), ("TONKHOHTC", 12m), ("TONKHODAILY", 9m), ("TONBODAILY", 4m) };
                        foreach (var dc in dealers.Take(3))
                        {
                            foreach (var ym in new[] { prevYm, curYm })
                            {
                                foreach (var (rt, q) in types)
                                {
                                    await ExecuteNonQueryAsync(conn, insMd,
                                        ("@orgId", orgVal), ("@rt", rt), ("@dc", dc), ("@mc", mdl), ("@sc", spc), ("@cc", clr), ("@ym", ym), ("@qty", q));
                                }
                            }
                        }
                    }
                }

                // Seed MnfPlMnfPlans nếu trống
                var mnfTbl = isPg ? "public.\"MnfPlMnfPlans\"" : "\"MnfPlMnfPlans\"";
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = string.Concat("SELECT COUNT(1) FROM ", mnfTbl, " WHERE \"OrgId\" = @orgId");
                    AddParam(chk, "@orgId", orgVal);
                    var cnt = Convert.ToInt64(await chk.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    if (cnt == 0)
                    {
                        var curYm = DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                        var d1 = $"{curYm}-05";
                        var d2 = $"{curYm}-12";
                        var spec = await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId);
                        var mdl = spec?.ModelCode ?? "ACCENT";
                        var spc = spec?.SpecCode ?? "ACC-AT";
                        var desc = spec?.SpecDesc ?? "Accent 1.5 AT";
                        var mdlName = await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == orgId && m.ModelCode == mdl).Select(m => m.ModelName).FirstOrDefaultAsync() ?? "Hyundai Accent";
                        var insMnf = $@"INSERT INTO {mnfTbl} (
                            ""OrgId"", ""LotNo"", ""ShopCCCode"", ""LineCode"", ""OrderNo"",
                            ""SpecCode"", ""SpecDescription"", ""ModelCode"", ""ModelName"",
                            ""ColorCode"", ""ColorExtNameVN"", ""ColorIntNameVN"",
                            ""MnfPlMonth"", ""EffDate"", ""QtyPlan"", ""QtyMnf"", ""MnfIdx""
                        ) VALUES (
                            @orgId, @lot, @shop, @line, @ord,
                            @spc, @desc, @mdl, @mname,
                            @clr, @cext, @cint,
                            @ym, @eff, @qp, @qm, @idx
                        )";
                        var seedMnf = new[]
                        {
                            ("LOT-" + curYm.Replace("-", "") + "-01", "XH", "L1", "MNF-001", d1, 20, 18, "1.1.1"),
                            ("LOT-" + curYm.Replace("-", "") + "-01", "XS", "L1", "MNF-001", d1, 20, 17, "2.1.1"),
                            ("LOT-" + curYm.Replace("-", "") + "-01", "XLR", "L2", "MNF-001", d2, 20, 16, "3.2.1"),
                            ("LOT-" + curYm.Replace("-", "") + "-01", "XKTCL", "L2", "MNF-001", d2, 20, 15, "4.2.1"),
                        };
                        foreach (var (lot, shop, line, ord, eff, qp, qm, idx) in seedMnf)
                        {
                            await ExecuteNonQueryAsync(conn, insMnf,
                                ("@orgId", orgVal), ("@lot", lot), ("@shop", shop), ("@line", line), ("@ord", ord),
                                ("@spc", spc), ("@desc", desc), ("@mdl", mdl), ("@mname", mdlName),
                                ("@clr", "W-BK"), ("@cext", "Trắng"), ("@cint", "Đen"),
                                ("@ym", curYm), ("@eff", eff), ("@qp", qp), ("@qm", qm), ("@idx", idx));
                        }
                    }
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            // Seed OrdOrderPlanHtmvs / Details nếu trống (clean-DB safe cho W11-3 & W11-4)
            if (!await db.OrdOrderPlanHtmvs.AsNoTracking().AnyAsync(x => x.OrgId == orgId))
            {
                var nowUtc = DateTime.UtcNow;
                var opNo = $"OP-{nowUtc:yyyyMM}-01";
                db.OrdOrderPlanHtmvs.Add(new OrdOrderPlanHtmv
                {
                    OrgId = orgId,
                    OrderPlanNo = opNo,
                    PeriodDate = new DateTime(nowUtc.Year, nowUtc.Month, 1),
                    FlagIsMonth = "1",
                    CreatedDate = nowUtc,
                    CreatedBy = "system",
                    LogLUDateTime = nowUtc,
                    LogLUBy = "system"
                });
                var seedSpecs = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId).Take(2).ToListAsync();
                if (seedSpecs.Count == 0)
                {
                    db.OrdOrderPlanHtmvDetails.Add(new OrdOrderPlanHtmvDetail
                    {
                        OrgId = orgId, OrderPlanNo = opNo, SpecCode = "ACC-AT", ModelCode = "ACCENT",
                        QtyBOApp = 5, QtySalesOrderP = 12, QtyStock = 6, QtyBOHTMV = 3, QtyStockDealer = 8,
                        QtySalesOrderPlan = 15, QtySalesOrder = 14, QtyHTMVApp = 14,
                        LogLUDateTime = nowUtc, LogLUBy = "system"
                    });
                }
                else
                {
                    foreach (var sp in seedSpecs)
                    {
                        db.OrdOrderPlanHtmvDetails.Add(new OrdOrderPlanHtmvDetail
                        {
                            OrgId = orgId, OrderPlanNo = opNo, SpecCode = sp.SpecCode, ModelCode = sp.ModelCode,
                            QtyBOApp = 5, QtySalesOrderP = 12, QtyStock = 6, QtyBOHTMV = 3, QtyStockDealer = 8,
                            QtySalesOrderPlan = 15, QtySalesOrder = 14, QtyHTMVApp = 14,
                            LogLUDateTime = nowUtc, LogLUBy = "system"
                        });
                    }
                }
                await db.SaveChangesAsync();
            }
        }
        finally
        {
            SchemaLock.Release();
        }
    }

    // =========================================================================
    // HÀM TÍNH TOÁN CHỈ TIÊU KINH DOANH KỲ VỌNG (DÙNG CHUNG W11-2)
    // =========================================================================
    private static async Task<(List<ExpectedTargetDtlRow> dtl, List<ExpectedTargetSpecRow> spec)> ComputeExpectedTargetAsync(
        AppDbContext db, Guid orgId, int yearRpt, decimal totalSaleAmount)
    {
        var y3 = yearRpt - 3;
        var y2 = yearRpt - 2;
        var y1 = yearRpt - 1;

        var dealers = await db.Dealers.AsNoTracking()
            .Where(d => d.OrgId == orgId && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public" && (d.FlagActive == null || d.FlagActive == "1"))
            .OrderBy(d => d.DealerCode)
            .ToListAsync();
        var provinces = await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync();
        var areas = await db.Areas.AsNoTracking().Where(a => a.OrgId == orgId).ToListAsync();
        var regInfos = await db.RegistrationInfos.AsNoTracking().Where(r => r.OrgId == orgId).ToListAsync();
        var deals = await db.DealerDeals.AsNoTracking().Where(d => d.OrgId == orgId && d.DealerCodeBuyer == null).ToListAsync();
        var dealDtls = await db.DealerDealDetails.AsNoTracking().Where(d => d.OrgId == orgId).ToListAsync();
        var customers = await db.DealerCustomers.AsNoTracking().Where(c => c.OrgId == orgId).ToListAsync();

        var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Đọc RptBcthSnapshots theo 3 năm Y-3, Y-2, Y-1
        var bcthByDealerYear = new Dictionary<(string dealer, int year), (decimal banRa, decimal banTaiTinh)>();
        var isPg = db.Database.IsNpgsql();
        var bcthTbl = isPg ? "public.\"RptBcthSnapshots\"" : "\"RptBcthSnapshots\"";
        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT ""DealerCode"", ""DateReport"", ""Sale_DoanhSoBanHang"", ""Sale_XeBanTaiTinh""
                                 FROM {bcthTbl}
                                 WHERE ""OrgId"" = @orgId AND ""StatusReport"" = 'F' AND ""DealerCode"" <> 'HTC'";
            AddParam(cmd, "@orgId", isPg ? (object)orgId : orgId.ToString());
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var dc = SqlStr(r, 0).Trim();
                var dr = SqlStr(r, 1).Trim();
                if (dr.Length >= 4 && int.TryParse(dr[..4], out var yr) && dr.EndsWith("-01", StringComparison.Ordinal))
                {
                    var key = (dc.ToUpperInvariant(), yr);
                    bcthByDealerYear.TryGetValue(key, out var cur);
                    bcthByDealerYear[key] = (cur.banRa + SqlDec(r, 2), cur.banTaiTinh + SqlDec(r, 3));
                }
            }
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        // Lọc khách hàng mua xe tại tỉnh theo 3 năm từ DLS_Deal + DLS_DealDetail
        var dealById = deals.ToDictionary(d => d.Id);
        var custByKey = customers.GroupBy(c => $"{c.DealerCode}|{c.CustomerCode}".ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        var khTaiTinhByDealerYear = new Dictionary<(string dealer, int year), HashSet<string>>();
        var firstDealByDealer = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in deals)
        {
            if (!firstDealByDealer.TryGetValue(d.DealerCode, out var minDt) || d.DealDate < minDt)
                firstDealByDealer[d.DealerCode] = d.DealDate;
        }
        foreach (var dl in dealDtls)
        {
            if (!dealById.TryGetValue(dl.DealId, out var hdr)) continue;
            if (hdr.FlagInitDeal != "0") continue;
            var delivDt = dl.DeliveryDate ?? hdr.DealDate;
            var yr = delivDt.Year;
            if (yr != y3 && yr != y2 && yr != y1) continue;
            var dealerProv = dealers.FirstOrDefault(x => string.Equals(x.DealerCode, hdr.DealerCode, StringComparison.OrdinalIgnoreCase))?.ProvinceCode;
            if (custByKey.TryGetValue($"{hdr.DealerCode}|{hdr.CustomerCodeBuyer}".ToUpperInvariant(), out var cust)
                && !string.IsNullOrWhiteSpace(dealerProv)
                && string.Equals(cust.ProvinceCode, dealerProv, StringComparison.OrdinalIgnoreCase))
            {
                var key = (hdr.DealerCode.ToUpperInvariant(), yr);
                if (!khTaiTinhByDealerYear.TryGetValue(key, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    khTaiTinhByDealerYear[key] = set;
                }
                set.Add(hdr.CustomerCodeBuyer);
            }
        }

        var regByProvYear = regInfos
            .GroupBy(r => ($"{r.ProvinceCode}".Trim().ToUpperInvariant(), r.RegistYear.Trim()))
            .ToDictionary(g => g.Key, g => g.First());

        // Xây dựng dòng thô theo đại lý × tỉnh
        var specRows = new List<ExpectedTargetSpecRow>();
        foreach (var d in dealers)
        {
            var pCode = (d.ProvinceCode ?? "").Trim();
            provMap.TryGetValue(pCode, out var prov);
            var areaCode = (prov?.AreaCode ?? "").Trim();
            areaMap.TryGetValue(areaCode, out var area);
            var areaRoot = !string.IsNullOrWhiteSpace(area?.AreaRootCode)
                ? area!.AreaRootCode!.Trim().ToUpperInvariant()
                : ComputeAreaFromDealer(d.DealerCode);
            if (areaRoot is not ("MB" or "MT" or "MN")) areaRoot = ComputeAreaFromDealer(d.DealerCode);

            var dcKey = d.DealerCode.Trim().ToUpperInvariant();
            bcthByDealerYear.TryGetValue((dcKey, y3), out var b3);
            bcthByDealerYear.TryGetValue((dcKey, y2), out var b2);
            bcthByDealerYear.TryGetValue((dcKey, y1), out var b1);

            decimal kh3 = khTaiTinhByDealerYear.TryGetValue((dcKey, y3), out var s3) ? s3.Count : (b3.banTaiTinh > 0 ? b3.banTaiTinh : 0m);
            decimal kh2 = khTaiTinhByDealerYear.TryGetValue((dcKey, y2), out var s2) ? s2.Count : (b2.banTaiTinh > 0 ? b2.banTaiTinh : 0m);
            decimal kh1 = khTaiTinhByDealerYear.TryGetValue((dcKey, y1), out var s1) ? s1.Count : (b1.banTaiTinh > 0 ? b1.banTaiTinh : 0m);

            regByProvYear.TryGetValue((pCode.ToUpperInvariant(), y3.ToString(CultureInfo.InvariantCulture)), out var r3);
            regByProvYear.TryGetValue((pCode.ToUpperInvariant(), y2.ToString(CultureInfo.InvariantCulture)), out var r2);
            regByProvYear.TryGetValue((pCode.ToUpperInvariant(), y1.ToString(CultureInfo.InvariantCulture)), out var r1);
            regByProvYear.TryGetValue((pCode.ToUpperInvariant(), yearRpt.ToString(CultureInfo.InvariantCulture)), out var rNow);

            specRows.Add(new ExpectedTargetSpecRow
            {
                DealerCode = d.DealerCode,
                DealerName = d.DealerName,
                ProvinceCode = pCode,
                ProvinceName = prov?.ProvinceName ?? pCode,
                AreaRootCode = areaRoot,
                FirstDeal = firstDealByDealer.TryGetValue(d.DealerCode, out var fd) ? fd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
                TongSLXeDLBanRa_YM3 = b3.banRa,
                TongSLXeDLBanRaTaiTinh_YM3 = b3.banTaiTinh,
                TongSLKHMuaXeTaiTinh_YM3 = kh3,
                TongSLXeDLBanRa_YM2 = b2.banRa,
                TongSLXeDLBanRaTaiTinh_YM2 = b2.banTaiTinh,
                TongSLKHMuaXeTaiTinh_YM2 = kh2,
                TongSLXeDLBanRa_YM1 = b1.banRa,
                TongSLXeDLBanRaTaiTinh_YM1 = b1.banTaiTinh,
                TongSLKHMuaXeTaiTinh_YM1 = kh1,
                SoLuongXe_YM3 = r3?.Qty ?? 0m,
                ThiPhan_YM3 = r3?.RegistPercent ?? 0m,
                TongDungLuongThiTruong_YM3 = r3?.TotalAmount ?? 0m,
                SoLuongXe_YM2 = r2?.Qty ?? 0m,
                ThiPhan_YM2 = r2?.RegistPercent ?? 0m,
                TongDungLuongThiTruong_YM2 = r2?.TotalAmount ?? 0m,
                SoLuongXe_YM1 = r1?.Qty ?? 0m,
                ThiPhan_YM1 = r1?.RegistPercent ?? 0m,
                TongDungLuongThiTruong_YM1 = r1?.TotalAmount ?? 0m,
                DungLuongThiTruong_YN = rNow?.TotalAmount ?? 0m
            });
        }

        // Tính tỷ trọng cả nước & dung lượng thị trường theo công thức Rpt_SalesExpectedTarget_Calc
        var sumKh3 = specRows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM3);
        var sumKh2 = specRows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM2);
        var sumKh1 = specRows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM1);
        var sumDl3 = specRows.Sum(x => x.TongDungLuongThiTruong_YM3);
        var sumDl2 = specRows.Sum(x => x.TongDungLuongThiTruong_YM2);
        var sumDl1 = specRows.Sum(x => x.TongDungLuongThiTruong_YM1);

        foreach (var x in specRows)
        {
            x.TyTrongSoCaNuoc_YM3 = sumKh3 == 0 ? 0m : Math.Round(x.TongSLKHMuaXeTaiTinh_YM3 / sumKh3 * 100m, 2);
            x.TLKhaiThacDLSanLuongTaiTinh_YM3 = x.TongSLKHMuaXeTaiTinh_YM3 == 0 ? 0m : Math.Round(x.TongSLXeDLBanRa_YM3 / x.TongSLKHMuaXeTaiTinh_YM3 * 100m, 2);

            x.TyTrongSoCaNuoc_YM2 = sumKh2 == 0 ? 0m : Math.Round(x.TongSLKHMuaXeTaiTinh_YM2 / sumKh2 * 100m, 2);
            x.TLKhaiThacDLSanLuongTaiTinh_YM2 = x.TongSLKHMuaXeTaiTinh_YM2 == 0 ? 0m : Math.Round(x.TongSLXeDLBanRa_YM2 / x.TongSLKHMuaXeTaiTinh_YM2 * 100m, 2);

            x.TyTrongSoCaNuoc_YM1 = sumKh1 == 0 ? 0m : Math.Round(x.TongSLKHMuaXeTaiTinh_YM1 / sumKh1 * 100m, 2);
            x.TLKhaiThacDLSanLuongTaiTinh_YM1 = x.TongSLKHMuaXeTaiTinh_YM1 == 0 ? 0m : Math.Round(x.TongSLXeDLBanRa_YM1 / x.TongSLKHMuaXeTaiTinh_YM1 * 100m, 2);

            x.TrungBinhTyTrongSoCaNuoc = Math.Round((x.TyTrongSoCaNuoc_YM3 + x.TyTrongSoCaNuoc_YM2 + x.TyTrongSoCaNuoc_YM1) / 3m, 2);
            x.DungLuongTTTheoMucTieu = Math.Round(totalSaleAmount * x.TrungBinhTyTrongSoCaNuoc / 100m, 2);
            x.MaxTLSLXeTongXeTaiTinh = Math.Max(x.TLKhaiThacDLSanLuongTaiTinh_YM3, Math.Max(x.TLKhaiThacDLSanLuongTaiTinh_YM2, x.TLKhaiThacDLSanLuongTaiTinh_YM1));
            x.TBTLSLXeTongXeTaiTinh = Math.Round((x.TLKhaiThacDLSanLuongTaiTinh_YM3 + x.TLKhaiThacDLSanLuongTaiTinh_YM2 + x.TLKhaiThacDLSanLuongTaiTinh_YM1) / 3m, 2);
            x.TLKhaiThacSanLuongInit = Math.Round((x.TLKhaiThacDLSanLuongTaiTinh_YM2 + x.TLKhaiThacDLSanLuongTaiTinh_YM1) / 2m, 2);
            x.TLKhaiThacSanLuongActual = x.TLKhaiThacSanLuongInit;
            x.CTKVDLTheoDMS = Math.Round(x.DungLuongTTTheoMucTieu * x.TLKhaiThacSanLuongActual / 100m, 2);

            x.TTDongGopDSTheoTinh_YM3 = sumDl3 == 0 ? 0m : Math.Round(x.TongDungLuongThiTruong_YM3 / sumDl3 * 100m, 2);
            x.TTDongGopDSTheoTinh_YM2 = sumDl2 == 0 ? 0m : Math.Round(x.TongDungLuongThiTruong_YM2 / sumDl2 * 100m, 2);
            x.TTDongGopDSTheoTinh_YM1 = sumDl1 == 0 ? 0m : Math.Round(x.TongDungLuongThiTruong_YM1 / sumDl1 * 100m, 2);

            x.MucTieuThiPhanInit_YN = Math.Round((x.ThiPhan_YM1 + x.ThiPhan_YM2) / 2m, 2);
            x.MucTieuThiPhanActual_YN = x.MucTieuThiPhanInit_YN;
            x.TTDongGop_YN = Math.Round((x.TTDongGopDSTheoTinh_YM3 + x.TTDongGopDSTheoTinh_YM2 + x.TTDongGopDSTheoTinh_YM1) / 3m, 2);
            x.ThiPhan_YN_YM1 = Math.Round(x.TTDongGop_YN - x.ThiPhan_YM1, 2);
            if (x.DungLuongThiTruong_YN == 0)
            {
                var avgMkt = (x.TongDungLuongThiTruong_YM3 + x.TongDungLuongThiTruong_YM2 + x.TongDungLuongThiTruong_YM1) / 3m;
                x.DungLuongThiTruong_YN = Math.Round(avgMkt * x.TTDongGop_YN / 100m, 0);
            }
            x.SanLuongXeTaiTinh_YN = Math.Round(x.DungLuongThiTruong_YN * x.MucTieuThiPhanActual_YN / 100m, 2);
            x.CTKVTinhToan = Math.Round(x.SanLuongXeTaiTinh_YN * x.TLKhaiThacSanLuongActual / 100m, 2);
            x.BinhQuanPA = Math.Round((x.CTKVTinhToan + x.CTKVDLTheoDMS) / 2m, 0);
            x.DeXuatCTKV = Math.Max(x.BinhQuanPA, x.CTDLDangKy_YN);
        }

        var dtlRows = BuildExpectedTargetDtlFromSpecs(specRows, totalSaleAmount);
        return (dtlRows, specRows);
    }

    private static List<ExpectedTargetDtlRow> BuildExpectedTargetDtlFromSpecs(
        List<ExpectedTargetSpecRow> specs, decimal totalSaleAmount)
    {
        ExpectedTargetDtlRow Agg(string areaRootCode, string areaRootName, IEnumerable<ExpectedTargetSpecRow> src)
        {
            var list = src.ToList();
            var r = new ExpectedTargetDtlRow
            {
                AreaRootCode = areaRootCode,
                AreaRootName = areaRootName,
                TongSLXeDLBanRa_YM3 = list.Sum(x => x.TongSLXeDLBanRa_YM3),
                TongSLXeDLBanRaTaiTinh_YM3 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM3),
                TongSLKHMuaXeTaiTinh_YM3 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM3),
                TyTrongSoCaNuoc_YM3 = Math.Round(list.Sum(x => x.TyTrongSoCaNuoc_YM3), 2),
                TongSLXeDLBanRa_YM2 = list.Sum(x => x.TongSLXeDLBanRa_YM2),
                TongSLXeDLBanRaTaiTinh_YM2 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM2),
                TongSLKHMuaXeTaiTinh_YM2 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM2),
                TyTrongSoCaNuoc_YM2 = Math.Round(list.Sum(x => x.TyTrongSoCaNuoc_YM2), 2),
                TongSLXeDLBanRa_YM1 = list.Sum(x => x.TongSLXeDLBanRa_YM1),
                TongSLXeDLBanRaTaiTinh_YM1 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM1),
                TongSLKHMuaXeTaiTinh_YM1 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM1),
                TyTrongSoCaNuoc_YM1 = Math.Round(list.Sum(x => x.TyTrongSoCaNuoc_YM1), 2),
                SoLuongXe_YM3 = list.Sum(x => x.SoLuongXe_YM3),
                TongDungLuongThiTruong_YM3 = list.Sum(x => x.TongDungLuongThiTruong_YM3),
                TTDongGopDSTheoTinh_YM3 = Math.Round(list.Sum(x => x.TTDongGopDSTheoTinh_YM3), 2),
                SoLuongXe_YM2 = list.Sum(x => x.SoLuongXe_YM2),
                TongDungLuongThiTruong_YM2 = list.Sum(x => x.TongDungLuongThiTruong_YM2),
                TTDongGopDSTheoTinh_YM2 = Math.Round(list.Sum(x => x.TTDongGopDSTheoTinh_YM2), 2),
                SoLuongXe_YM1 = list.Sum(x => x.SoLuongXe_YM1),
                TongDungLuongThiTruong_YM1 = list.Sum(x => x.TongDungLuongThiTruong_YM1),
                TTDongGopDSTheoTinh_YM1 = Math.Round(list.Sum(x => x.TTDongGopDSTheoTinh_YM1), 2),
                DungLuongThiTruong_YN = list.Sum(x => x.DungLuongThiTruong_YN),
                SanLuongXeTaiTinh_YN = Math.Round(list.Sum(x => x.SanLuongXeTaiTinh_YN), 2),
                CTKVTinhToan = Math.Round(list.Sum(x => x.CTKVTinhToan), 2),
                CTDLDangKy_YN = Math.Round(list.Sum(x => x.CTDLDangKy_YN), 2),
                BinhQuanPA = Math.Round(list.Sum(x => x.BinhQuanPA), 2),
                DeXuatCTKV = Math.Round(list.Sum(x => x.DeXuatCTKV), 2)
            };
            r.TLKhaiThacDLSanLuongTaiTinh_YM3 = r.TongSLKHMuaXeTaiTinh_YM3 == 0 ? 0m : Math.Round(r.TongSLXeDLBanRa_YM3 / r.TongSLKHMuaXeTaiTinh_YM3 * 100m, 2);
            r.TLKhaiThacDLSanLuongTaiTinh_YM2 = r.TongSLKHMuaXeTaiTinh_YM2 == 0 ? 0m : Math.Round(r.TongSLXeDLBanRa_YM2 / r.TongSLKHMuaXeTaiTinh_YM2 * 100m, 2);
            r.TLKhaiThacDLSanLuongTaiTinh_YM1 = r.TongSLKHMuaXeTaiTinh_YM1 == 0 ? 0m : Math.Round(r.TongSLXeDLBanRa_YM1 / r.TongSLKHMuaXeTaiTinh_YM1 * 100m, 2);
            r.TrungBinhTyTrongSoCaNuoc = Math.Round((r.TyTrongSoCaNuoc_YM3 + r.TyTrongSoCaNuoc_YM2 + r.TyTrongSoCaNuoc_YM1) / 3m, 2);
            r.DungLuongTTTheoMucTieu = Math.Round(totalSaleAmount * r.TrungBinhTyTrongSoCaNuoc / 100m, 2);
            r.MaxTLSLXeTongXeTaiTinh = Math.Max(r.TLKhaiThacDLSanLuongTaiTinh_YM3, Math.Max(r.TLKhaiThacDLSanLuongTaiTinh_YM2, r.TLKhaiThacDLSanLuongTaiTinh_YM1));
            r.TBTLSLXeTongXeTaiTinh = Math.Round((r.TLKhaiThacDLSanLuongTaiTinh_YM3 + r.TLKhaiThacDLSanLuongTaiTinh_YM2 + r.TLKhaiThacDLSanLuongTaiTinh_YM1) / 3m, 2);
            r.TLKhaiThacSanLuongInit = Math.Round((r.TLKhaiThacDLSanLuongTaiTinh_YM2 + r.TLKhaiThacDLSanLuongTaiTinh_YM1) / 2m, 2);
            r.TLKhaiThacSanLuongActual = r.TLKhaiThacSanLuongInit;
            r.CTKVDLTheoDMS = Math.Round(r.DungLuongTTTheoMucTieu * r.TLKhaiThacSanLuongActual / 100m, 2);
            r.ThiPhan_YM3 = list.Count == 0 ? 0m : Math.Round(list.Average(x => x.ThiPhan_YM3), 2);
            r.ThiPhan_YM2 = list.Count == 0 ? 0m : Math.Round(list.Average(x => x.ThiPhan_YM2), 2);
            r.ThiPhan_YM1 = list.Count == 0 ? 0m : Math.Round(list.Average(x => x.ThiPhan_YM1), 2);
            r.MucTieuThiPhanInit_YN = Math.Round((r.ThiPhan_YM2 + r.ThiPhan_YM1) / 2m, 2);
            r.MucTieuThiPhanActual_YN = r.MucTieuThiPhanInit_YN;
            r.TTDongGop_YN = Math.Round((r.TTDongGopDSTheoTinh_YM3 + r.TTDongGopDSTheoTinh_YM2 + r.TTDongGopDSTheoTinh_YM1) / 3m, 2);
            r.ThiPhan_YN_YM1 = Math.Round(r.TTDongGop_YN - r.ThiPhan_YM1, 2);
            return r;
        }

        return new List<ExpectedTargetDtlRow>
        {
            Agg("MB", "MB", specs.Where(x => string.Equals(x.AreaRootCode, "MB", StringComparison.OrdinalIgnoreCase))),
            Agg("MT", "MT", specs.Where(x => string.Equals(x.AreaRootCode, "MT", StringComparison.OrdinalIgnoreCase))),
            Agg("MN", "MN", specs.Where(x => string.Equals(x.AreaRootCode, "MN", StringComparison.OrdinalIgnoreCase))),
            Agg("ALL", "Cả nước", specs)
        };
    }

    // =========================================================================
    // ĐĂNG KÝ 13 CỤM ENDPOINTS WAVE 11
    // =========================================================================
    public static void MapReportWave11Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod/reports").RequireAuthorization();

        // =====================================================================
        // 1. FrmBCChiTieuKinhDoanhKyVong — Rpt_SalesExpectedTarget_Get / Delete
        // =====================================================================
        static async Task<(IResult? err, List<SalesExpectedTarget> rows)> QuerySalesExpectedTargetListAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? rptSaleExpTgNo, int? yearRpt, string? createdFrom, string? createdTo, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<SalesExpectedTarget>());

            DateTime? cFrom = TryParseDate(createdFrom, out var f) ? f.Date : null;
            DateTime? cTo = TryParseDate(createdTo, out var td) ? td.Date.AddDays(1).AddTicks(-1) : null;
            if (cFrom != null && cTo != null && cFrom > cTo)
                return (Results.BadRequest(new { error = "ErrHTC.Rpt_SalesExpectedTarget_Get", message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), new List<SalesExpectedTarget>());

            var q = db.SalesExpectedTargets.AsNoTracking().Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rptSaleExpTgNo))
            {
                var pat = $"%{EscapeLike(rptSaleExpTgNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.RptSaleExpTgNo, pat, "\\"));
            }
            if (yearRpt != null) q = q.Where(x => x.YearRpt == yearRpt.Value);
            if (cFrom != null) q = q.Where(x => x.CreateDTime != null && x.CreateDTime >= cFrom.Value);
            if (cTo != null) q = q.Where(x => x.CreateDTime != null && x.CreateDTime <= cTo.Value);

            var rows = await q.OrderByDescending(x => x.CreateDTime).ThenBy(x => x.RptSaleExpTgNo).AsNoTracking().ToListAsync();
            return (null, rows);
        }

        g.MapGet("/sales-expected-target", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? rptSaleExpTgNo, int? yearRpt, string? createdFrom, string? createdTo, string? userDealerCode) =>
        {
            var (err, rows) = await QuerySalesExpectedTargetListAsync(db, t, user, rptSaleExpTgNo, yearRpt, createdFrom, createdTo, userDealerCode);
            if (err != null) return err;
            var items = rows.Select((x, i) => new
            {
                stt = i + 1,
                rptSaleExpTgNo = x.RptSaleExpTgNo,
                yearRpt = x.YearRpt,
                totalSaleAmount = x.TotalSaleAmount ?? 0m,
                createDTime = x.CreateDTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                createBy = x.CreateBy ?? "",
                logLUDateTime = x.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                logLUBy = x.LogLUBy ?? ""
            }).ToList();
            return Results.Ok(new
            {
                source = "Rpt_SalesExpectedTarget_Get (0.20.MapVIN.cs:44147)",
                errorCode = "ErrHTC.Rpt_SalesExpectedTarget_Get",
                count = items.Count,
                items
            });
        });

        g.MapPost("/sales-expected-target/delete", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            SalesExpectedTargetDeleteDto dto) =>
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;

            var no = (dto.RptSaleExpTgNo ?? "").Trim();
            if (string.IsNullOrEmpty(no))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SalesExpectedTarget_Save", message = "Vui lòng chọn mã báo cáo cần xóa (RptSaleExpTgNo)." });

            var head = await db.SalesExpectedTargets.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == no).ToListAsync();
            var dtl = await db.SalesExpectedTargetDtls.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == no).ToListAsync();
            var spec = await db.SalesExpectedTargetSpecs.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == no).ToListAsync();
            db.SalesExpectedTargets.RemoveRange(head);
            db.SalesExpectedTargetDtls.RemoveRange(dtl);
            db.SalesExpectedTargetSpecs.RemoveRange(spec);
            await db.SaveChangesAsync();

            var isPg = db.Database.IsNpgsql();
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                object orgVal = isPg ? t.OrgId : t.OrgId.ToString();
                var snapDtlTbl = isPg ? "public.\"RptSalesExpectedTargetSnapDtls\"" : "\"RptSalesExpectedTargetSnapDtls\"";
                var snapSpecTbl = isPg ? "public.\"RptSalesExpectedTargetSnapSpecs\"" : "\"RptSalesExpectedTargetSnapSpecs\"";
                await ExecuteNonQueryAsync(conn, $"DELETE FROM {snapDtlTbl} WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no", ("@orgId", orgVal), ("@no", no));
                await ExecuteNonQueryAsync(conn, $"DELETE FROM {snapSpecTbl} WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no", ("@orgId", orgVal), ("@no", no));
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            return Results.Ok(new { source = "Rpt_SalesExpectedTarget_Save (flagIsDelete=1)", rptSaleExpTgNo = no, deleted = head.Count });
        });

        g.MapGet("/sales-expected-target/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? rptSaleExpTgNo, int? yearRpt, string? createdFrom, string? createdTo, string? userDealerCode) =>
        {
            var (err, rows) = await QuerySalesExpectedTargetListAsync(db, t, user, rptSaleExpTgNo, yearRpt, createdFrom, createdTo, userDealerCode);
            if (err != null) return err;
            return CsvResult("Rpt_SalesExpectedTarget.csv",
                new[] { "STT", "RptSaleExpTgNo", "YearRpt", "TotalSaleAmount", "CreateDTime", "CreateBy" },
                rows.Select((x, i) => new object?[]
                {
                    i + 1, x.RptSaleExpTgNo, x.YearRpt, x.TotalSaleAmount ?? 0m,
                    x.CreateDTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "", x.CreateBy ?? ""
                }));
        });

        // =====================================================================
        // 2. FrmBCChiTieuKinhDoanhKyVongDetail — _Get / _Calc / _Save
        // =====================================================================
        static async Task<(IResult? err, SalesExpectedTarget? head, List<ExpectedTargetDtlRow> dtl, List<ExpectedTargetSpecRow> spec)> LoadExpectedTargetDetailAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? rptSaleExpTgNo, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, null, new List<ExpectedTargetDtlRow>(), new List<ExpectedTargetSpecRow>());

            var no = (rptSaleExpTgNo ?? "").Trim();
            if (string.IsNullOrEmpty(no))
            {
                var curYear = DateTime.UtcNow.Year;
                var (calcDtl, calcSpec) = await ComputeExpectedTargetAsync(db, t.OrgId, curYear, 76500m);
                return (null, new SalesExpectedTarget { RptSaleExpTgNo = "", YearRpt = curYear, TotalSaleAmount = 76500m }, calcDtl, calcSpec);
            }

            var head = await db.SalesExpectedTargets.AsNoTracking()
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == no);
            if (head == null)
            {
                return (Results.NotFound(new
                {
                    error = "ErrHTC.Rpt_SalesExpectedTarget_CheckDB_SalesExpectedTargetNotFound",
                    message = $"Không tìm thấy chỉ tiêu doanh số kỳ vọng '{no}'."
                }), null, new List<ExpectedTargetDtlRow>(), new List<ExpectedTargetSpecRow>());
            }

            var dtlList = new List<ExpectedTargetDtlRow>();
            var specList = new List<ExpectedTargetSpecRow>();
            var isPg = db.Database.IsNpgsql();
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                object orgVal = isPg ? t.OrgId : t.OrgId.ToString();
                var snapDtlTbl = isPg ? "public.\"RptSalesExpectedTargetSnapDtls\"" : "\"RptSalesExpectedTargetSnapDtls\"";
                var snapSpecTbl = isPg ? "public.\"RptSalesExpectedTargetSnapSpecs\"" : "\"RptSalesExpectedTargetSnapSpecs\"";

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = string.Concat("SELECT \"PayloadJson\" FROM ", snapDtlTbl, " WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no ORDER BY \"Id\"");
                    AddParam(cmd, "@orgId", orgVal);
                    AddParam(cmd, "@no", no);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        var item = System.Text.Json.JsonSerializer.Deserialize<ExpectedTargetDtlRow>(SqlStr(rd, 0));
                        if (item != null) dtlList.Add(item);
                    }
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = string.Concat("SELECT \"PayloadJson\" FROM ", snapSpecTbl, " WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no ORDER BY \"Id\"");
                    AddParam(cmd, "@orgId", orgVal);
                    AddParam(cmd, "@no", no);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        var item = System.Text.Json.JsonSerializer.Deserialize<ExpectedTargetSpecRow>(SqlStr(rd, 0));
                        if (item != null) specList.Add(item);
                    }
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            if (specList.Count == 0)
            {
                // Fallback từ 3 bảng gốc EF nếu bản ghi được tạo trước Wave 11
                var dealers = await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
                var provs = await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.ProvinceCode, p => p.ProvinceName);
                var dbSpecs = await db.SalesExpectedTargetSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId && s.RptSaleExpTgNo == no).OrderBy(s => s.DealerCode).ToListAsync();
                foreach (var s in dbSpecs)
                {
                    specList.Add(new ExpectedTargetSpecRow
                    {
                        DealerCode = s.DealerCode,
                        DealerName = dealers.GetValueOrDefault(s.DealerCode, s.DealerCode),
                        ProvinceCode = s.ProvinceCode ?? "",
                        ProvinceName = provs.GetValueOrDefault(s.ProvinceCode ?? "", s.ProvinceCode ?? ""),
                        AreaRootCode = s.AreaRootCode ?? "MB",
                        FirstDeal = s.FirstDeal?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                        TrungBinhTyTrongSoCaNuoc = s.TrungBinhTyTrongSoCaNuoc ?? 0m,
                        DungLuongTTTheoMucTieu = s.DungLuongTTTheoMucTieu ?? 0m,
                        MaxTLSLXeTongXeTaiTinh = s.MaxTLSLXeTongXeTaiTinh ?? 0m,
                        TBTLSLXeTongXeTaiTinh = s.TBTLSLXeTongXeTaiTinh ?? 0m,
                        TLKhaiThacSanLuongInit = s.TLKhaiThacSanLuongInit ?? 0m,
                        TLKhaiThacSanLuongActual = s.TLKhaiThacSanLuongInit ?? 0m
                    });
                }
                if (dtlList.Count == 0)
                    dtlList = BuildExpectedTargetDtlFromSpecs(specList, head.TotalSaleAmount ?? 0m);
            }

            return (null, head, dtlList, specList);
        }

        g.MapGet("/sales-expected-target-detail", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? rptSaleExpTgNo, string? userDealerCode) =>
        {
            var (err, head, dtl, spec) = await LoadExpectedTargetDetailAsync(db, t, user, rptSaleExpTgNo, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Rpt_SalesExpectedTarget_Get (0.20.MapVIN.cs:44147)",
                errorCode = "ErrHTC.Rpt_SalesExpectedTarget_Get",
                header = new
                {
                    rptSaleExpTgNo = head!.RptSaleExpTgNo,
                    yearRpt = head.YearRpt,
                    totalSaleAmount = head.TotalSaleAmount ?? 0m,
                    createDTime = head.CreateDTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                    createBy = head.CreateBy ?? ""
                },
                dtlCount = dtl.Count,
                specCount = spec.Count,
                dtl,
                spec
            });
        });

        g.MapPost("/sales-expected-target-detail/calc", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            SalesExpectedTargetCalcDto dto) =>
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;

            if (dto.YearRpt < 2000 || dto.YearRpt > 2100 || dto.TotalSaleAmount <= 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SalesExpectedTarget_Calc", message = "Năm báo cáo hoặc tổng sản lượng mục tiêu cả nước không hợp lệ." });

            var (dtl, spec) = await ComputeExpectedTargetAsync(db, t.OrgId, dto.YearRpt, dto.TotalSaleAmount);
            return Results.Ok(new
            {
                source = "Rpt_SalesExpectedTarget_Calc (0.20.MapVIN.cs:44405 / RptSQLQuery.cs:2980)",
                errorCode = "ErrHTC.Rpt_SalesExpectedTarget_Calc",
                yearRpt = dto.YearRpt,
                totalSaleAmount = dto.TotalSaleAmount,
                dtlCount = dtl.Count,
                specCount = spec.Count,
                dtl,
                spec
            });
        });

        g.MapPost("/sales-expected-target-detail/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            SalesExpectedTargetSaveDto dto) =>
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;

            if (dto.YearRpt < 2000 || dto.YearRpt > 2100 || dto.TotalSaleAmount <= 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SalesExpectedTarget_Save_InvalidValue", message = "Năm báo cáo hoặc tổng xe bán cả nước phải > 0." });
            if (dto.Specs == null || dto.Specs.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SalesExpectedTarget_Save_Input_Rpt_SalesExpectedTargetSpecTblNotFound", message = "Danh sách chi tiết theo đại lý không được trống." });

            var who = user.Identity?.Name ?? user.FindFirstValue("sub") ?? "kien";
            var now = DateTime.UtcNow;
            var rptNo = string.IsNullOrWhiteSpace(dto.RptSaleExpTgNo)
                ? $"SETG-{dto.YearRpt}-{now:yyyyMMddHHmmss}"
                : dto.RptSaleExpTgNo.Trim().ToUpperInvariant();

            // Tính lại 2 trường phụ thuộc điều chỉnh nếu người dùng sửa TLKhaiThacSanLuongActual / MucTieuThiPhanActual_YN / CTDLDangKy_YN
            var specsToSave = new List<ExpectedTargetSpecRow>();
            foreach (var s in dto.Specs)
            {
                s.CTKVDLTheoDMS = Math.Round(s.DungLuongTTTheoMucTieu * s.TLKhaiThacSanLuongActual / 100m, 2);
                s.SanLuongXeTaiTinh_YN = Math.Round(s.DungLuongThiTruong_YN * s.MucTieuThiPhanActual_YN / 100m, 2);
                s.CTKVTinhToan = Math.Round(s.SanLuongXeTaiTinh_YN * s.TLKhaiThacSanLuongActual / 100m, 2);
                s.BinhQuanPA = Math.Round((s.CTKVTinhToan + s.CTKVDLTheoDMS) / 2m, 0);
                s.DeXuatCTKV = Math.Max(s.BinhQuanPA, s.CTDLDangKy_YN);
                specsToSave.Add(s);
            }
            var dtlRows = BuildExpectedTargetDtlFromSpecs(specsToSave, dto.TotalSaleAmount);

            // Xoá 3 bảng chuẩn rồi chèn lại (1:1 _SaveX)
            var oldH = await db.SalesExpectedTargets.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldD = await db.SalesExpectedTargetDtls.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldS = await db.SalesExpectedTargetSpecs.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var createDt = oldH.FirstOrDefault()?.CreateDTime ?? now;
            var createBy = oldH.FirstOrDefault()?.CreateBy ?? who;
            db.SalesExpectedTargets.RemoveRange(oldH);
            db.SalesExpectedTargetDtls.RemoveRange(oldD);
            db.SalesExpectedTargetSpecs.RemoveRange(oldS);

            db.SalesExpectedTargets.Add(new SalesExpectedTarget
            {
                OrgId = t.OrgId,
                RptSaleExpTgNo = rptNo,
                YearRpt = dto.YearRpt,
                TotalSaleAmount = dto.TotalSaleAmount,
                CreateDTime = createDt,
                CreateBy = createBy,
                LogLUDateTime = now,
                LogLUBy = who
            });

            foreach (var d in dtlRows)
            {
                db.SalesExpectedTargetDtls.Add(new SalesExpectedTargetDtl
                {
                    OrgId = t.OrgId,
                    RptSaleExpTgNo = rptNo,
                    AreaRootCode = d.AreaRootCode,
                    TrungBinhTyTrongSoCaNuoc = d.TrungBinhTyTrongSoCaNuoc,
                    DungLuongTTTheoMucTieu = d.DungLuongTTTheoMucTieu,
                    MaxTLSLXeTongXeTaiTinh = d.MaxTLSLXeTongXeTaiTinh,
                    TBTLSLXeTongXeTaiTinh = d.TBTLSLXeTongXeTaiTinh,
                    TLKhaiThacSanLuongInit = d.TLKhaiThacSanLuongInit,
                    TLKhaiThacSanLuongActual = d.TLKhaiThacSanLuongActual,
                    CTKVDLTheoDMS = d.CTKVDLTheoDMS.ToString("0.##", CultureInfo.InvariantCulture)
                });
            }

            foreach (var s in specsToSave)
            {
                db.SalesExpectedTargetSpecs.Add(new SalesExpectedTargetSpec
                {
                    OrgId = t.OrgId,
                    RptSaleExpTgNo = rptNo,
                    DealerCode = s.DealerCode,
                    ProvinceCode = s.ProvinceCode,
                    AreaRootCode = s.AreaRootCode,
                    FirstDeal = TryParseDate(s.FirstDeal, out var fd) ? fd : null,
                    TrungBinhTyTrongSoCaNuoc = s.TrungBinhTyTrongSoCaNuoc,
                    DungLuongTTTheoMucTieu = s.DungLuongTTTheoMucTieu,
                    MaxTLSLXeTongXeTaiTinh = s.MaxTLSLXeTongXeTaiTinh,
                    TBTLSLXeTongXeTaiTinh = s.TBTLSLXeTongXeTaiTinh,
                    TLKhaiThacSanLuongInit = s.TLKhaiThacSanLuongInit
                });
            }

            await db.SaveChangesAsync();

            // Lưu snapshot đầy đủ 42 cột vào RptSalesExpectedTargetSnapDtls / Specs
            var isPg = db.Database.IsNpgsql();
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                object orgVal = isPg ? t.OrgId : t.OrgId.ToString();
                var snapDtlTbl = isPg ? "public.\"RptSalesExpectedTargetSnapDtls\"" : "\"RptSalesExpectedTargetSnapDtls\"";
                var snapSpecTbl = isPg ? "public.\"RptSalesExpectedTargetSnapSpecs\"" : "\"RptSalesExpectedTargetSnapSpecs\"";
                await ExecuteNonQueryAsync(conn, $"DELETE FROM {snapDtlTbl} WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no", ("@orgId", orgVal), ("@no", rptNo));
                await ExecuteNonQueryAsync(conn, $"DELETE FROM {snapSpecTbl} WHERE \"OrgId\" = @orgId AND \"RptSaleExpTgNo\" = @no", ("@orgId", orgVal), ("@no", rptNo));

                foreach (var d in dtlRows)
                {
                    await ExecuteNonQueryAsync(conn,
                        $"INSERT INTO {snapDtlTbl} (\"OrgId\", \"RptSaleExpTgNo\", \"AreaRootCode\", \"PayloadJson\") VALUES (@orgId, @no, @area, @json)",
                        ("@orgId", orgVal), ("@no", rptNo), ("@area", d.AreaRootCode),
                        ("@json", System.Text.Json.JsonSerializer.Serialize(d)));
                }
                foreach (var s in specsToSave)
                {
                    await ExecuteNonQueryAsync(conn,
                        $"INSERT INTO {snapSpecTbl} (\"OrgId\", \"RptSaleExpTgNo\", \"DealerCode\", \"ProvinceCode\", \"AreaRootCode\", \"PayloadJson\") VALUES (@orgId, @no, @dc, @pc, @area, @json)",
                        ("@orgId", orgVal), ("@no", rptNo), ("@dc", s.DealerCode), ("@pc", s.ProvinceCode), ("@area", s.AreaRootCode),
                        ("@json", System.Text.Json.JsonSerializer.Serialize(s)));
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            return Results.Ok(new
            {
                source = "Rpt_SalesExpectedTarget_Save (0.20.MapVIN.cs:45692)",
                rptSaleExpTgNo = rptNo,
                yearRpt = dto.YearRpt,
                totalSaleAmount = dto.TotalSaleAmount,
                dtlCount = dtlRows.Count,
                specCount = specsToSave.Count,
                dtl = dtlRows,
                spec = specsToSave
            });
        });

        g.MapGet("/sales-expected-target-detail/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? rptSaleExpTgNo, int? yearRpt, decimal? totalSaleAmount, string? userDealerCode) =>
        {
            List<ExpectedTargetSpecRow> spec;
            if (!string.IsNullOrWhiteSpace(rptSaleExpTgNo))
            {
                var (err, _, _, loaded) = await LoadExpectedTargetDetailAsync(db, t, user, rptSaleExpTgNo, userDealerCode);
                if (err != null) return err;
                spec = loaded;
            }
            else
            {
                await EnsureSchemaAsync(db, t.OrgId);
                var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
                if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied) return denied;
                (_, spec) = await ComputeExpectedTargetAsync(db, t.OrgId, yearRpt ?? DateTime.UtcNow.Year, totalSaleAmount ?? 76500m);
            }

            return CsvResult("Rpt_SalesExpectedTargetSpec.csv",
                new[]
                {
                    "STT", "AreaRootCode", "DealerCode", "DealerName", "ProvinceCode", "ProvinceName", "FirstDeal",
                    "TongSLXeDLBanRa_YM3", "TongSLKHMuaXeTaiTinh_YM3", "TyTrongSoCaNuoc_YM3", "TLKhaiThacDLSanLuongTaiTinh_YM3",
                    "TongSLXeDLBanRa_YM2", "TongSLKHMuaXeTaiTinh_YM2", "TyTrongSoCaNuoc_YM2", "TLKhaiThacDLSanLuongTaiTinh_YM2",
                    "TongSLXeDLBanRa_YM1", "TongSLKHMuaXeTaiTinh_YM1", "TyTrongSoCaNuoc_YM1", "TLKhaiThacDLSanLuongTaiTinh_YM1",
                    "TrungBinhTyTrongSoCaNuoc", "DungLuongTTTheoMucTieu", "MaxTLSLXeTongXeTaiTinh", "TBTLSLXeTongXeTaiTinh",
                    "TLKhaiThacSanLuongInit", "TLKhaiThacSanLuongActual", "CTKVDLTheoDMS",
                    "MucTieuThiPhanInit_YN", "MucTieuThiPhanActual_YN", "TTDongGop_YN", "DungLuongThiTruong_YN",
                    "SanLuongXeTaiTinh_YN", "CTKVTinhToan", "CTDLDangKy_YN", "BinhQuanPA", "DeXuatCTKV"
                },
                spec.Select((s, i) => new object?[]
                {
                    i + 1, s.AreaRootCode, s.DealerCode, s.DealerName, s.ProvinceCode, s.ProvinceName, s.FirstDeal,
                    s.TongSLXeDLBanRa_YM3, s.TongSLKHMuaXeTaiTinh_YM3, s.TyTrongSoCaNuoc_YM3, s.TLKhaiThacDLSanLuongTaiTinh_YM3,
                    s.TongSLXeDLBanRa_YM2, s.TongSLKHMuaXeTaiTinh_YM2, s.TyTrongSoCaNuoc_YM2, s.TLKhaiThacDLSanLuongTaiTinh_YM2,
                    s.TongSLXeDLBanRa_YM1, s.TongSLKHMuaXeTaiTinh_YM1, s.TyTrongSoCaNuoc_YM1, s.TLKhaiThacDLSanLuongTaiTinh_YM1,
                    s.TrungBinhTyTrongSoCaNuoc, s.DungLuongTTTheoMucTieu, s.MaxTLSLXeTongXeTaiTinh, s.TBTLSLXeTongXeTaiTinh,
                    s.TLKhaiThacSanLuongInit, s.TLKhaiThacSanLuongActual, s.CTKVDLTheoDMS,
                    s.MucTieuThiPhanInit_YN, s.MucTieuThiPhanActual_YN, s.TTDongGop_YN, s.DungLuongThiTruong_YN,
                    s.SanLuongXeTaiTinh_YN, s.CTKVTinhToan, s.CTDLDangKy_YN, s.BinhQuanPA, s.DeXuatCTKV
                }));
        });

        // =====================================================================
        // 3. FrmBCDuBaoDatHangHTMV — Ord_OrderPlan_HTMV_Get / _GetWH
        // =====================================================================
        static async Task<(IResult? err, string errCode, List<OrderPlanListRow> rows)> QueryOrderPlanHtmvListAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? flagIsMonth, string? orderPlanNo, string? createdFrom, string? createdTo, string? checkWH, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrHTC.Ord_OrderPlan_HTMV_GetWH" : "ErrHTC.Ord_OrderPlan_HTMV_Get";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, errCode, new List<OrderPlanListRow>());

            DateTime? cFrom = TryParseDate(createdFrom, out var cf) ? cf.Date : null;
            DateTime? cTo = TryParseDate(createdTo, out var ct) ? ct.Date.AddDays(1).AddTicks(-1) : null;
            if (cFrom != null && cTo != null && cFrom > cTo)
                return (Results.BadRequest(new { error = errCode, message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), errCode, new List<OrderPlanListRow>());

            var q = db.OrdOrderPlanHtmvs.AsNoTracking().Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagIsMonth))
                q = q.Where(x => x.FlagIsMonth == flagIsMonth.Trim());
            if (!string.IsNullOrWhiteSpace(orderPlanNo))
            {
                var pat = $"%{EscapeLike(orderPlanNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.OrderPlanNo, pat, "\\"));
            }
            if (cFrom != null) q = q.Where(x => x.CreatedDate >= cFrom.Value);
            if (cTo != null) q = q.Where(x => x.CreatedDate <= cTo.Value);

            var headers = await q.OrderByDescending(x => x.CreatedDate).ThenBy(x => x.OrderPlanNo).AsNoTracking().ToListAsync();
            var dtlCounts = await db.OrdOrderPlanHtmvDetails.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId)
                .GroupBy(d => d.OrderPlanNo)
                .Select(gr => new { OrderPlanNo = gr.Key, Cnt = gr.Count() })
                .ToDictionaryAsync(k => k.OrderPlanNo, v => v.Cnt);

            var cal = CultureInfo.InvariantCulture.Calendar;
            var rows = headers.Select(h =>
            {
                var isMonth = h.FlagIsMonth == "1";
                var pDt = h.PeriodDate ?? h.CreatedDate;
                var periodStr = isMonth
                    ? pDt.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    : $"{pDt.Year}-{cal.GetWeekOfYear(pDt, CalendarWeekRule.FirstDay, DayOfWeek.Monday)}";
                return new OrderPlanListRow
                {
                    OrderPlanNo = h.OrderPlanNo,
                    FlagIsMonth = h.FlagIsMonth ?? "1",
                    ReportTypeName = isMonth ? "Tháng" : "Tuần",
                    PeriodDateRaw = pDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    PeriodDisplay = periodStr,
                    CreatedDate = h.CreatedDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    CreatedBy = h.CreatedBy ?? "",
                    UpdateDTime = h.UpdateDTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                    SpecCount = dtlCounts.GetValueOrDefault(h.OrderPlanNo, 0)
                };
            }).ToList();

            return (null, errCode, rows);
        }

        g.MapGet("/order-plan-htmv", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? flagIsMonth, string? orderPlanNo, string? createdFrom, string? createdTo, string? checkWH, string? userDealerCode) =>
        {
            var (err, errCode, rows) = await QueryOrderPlanHtmvListAsync(db, t, user, flagIsMonth, orderPlanNo, createdFrom, createdTo, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = CheckWhFlag(checkWH) ? "Ord_OrderPlan_HTMV_GetWH (zTemp.0.30.Order.cs:9325)" : "Ord_OrderPlan_HTMV_Get (zTemp.0.30.Order.cs:9199)",
                errorCode = errCode,
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/order-plan-htmv/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? flagIsMonth, string? orderPlanNo, string? createdFrom, string? createdTo, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await QueryOrderPlanHtmvListAsync(db, t, user, flagIsMonth, orderPlanNo, createdFrom, createdTo, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Ord_OrderPlan_HTMV.csv",
                new[] { "STT", "OrderPlanNo", "FlagIsMonth", "ReportTypeName", "PeriodDisplay", "CreatedDate", "CreatedBy", "SpecCount" },
                rows.Select((x, i) => new object?[] { i + 1, x.OrderPlanNo, x.FlagIsMonth, x.ReportTypeName, x.PeriodDisplay, x.CreatedDate, x.CreatedBy, x.SpecCount }));
        });

        // =====================================================================
        // 4. FrmBCDuBaoDatHangHTMVDetail — Ord_OrderPlan_HTMV_Get / _Update
        // =====================================================================
        static async Task<(IResult? err, string errCode, OrderPlanListRow? header, List<OrderPlanDetailViewRow> modelRows, List<OrderPlanDetailViewRow> specRows)> LoadOrderPlanDetailAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? orderPlanNo, string? checkWH, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrHTC.Ord_OrderPlan_HTMV_GetWH" : "ErrHTC.Ord_OrderPlan_HTMV_Get";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, errCode, null, new List<OrderPlanDetailViewRow>(), new List<OrderPlanDetailViewRow>());

            var no = (orderPlanNo ?? "").Trim();
            OrdOrderPlanHtmv? hdr;
            if (string.IsNullOrEmpty(no))
            {
                hdr = await db.OrdOrderPlanHtmvs.AsNoTracking()
                    .Where(x => x.OrgId == t.OrgId)
                    .OrderByDescending(x => x.CreatedDate)
                    .FirstOrDefaultAsync();
            }
            else
            {
                hdr = await db.OrdOrderPlanHtmvs.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            }

            if (hdr == null)
            {
                return (Results.NotFound(new
                {
                    error = "Ord_OrderPlan_HTMV_Update_Input_OrderPlanNoNotFound",
                    message = $"Không tìm thấy kế hoạch đặt hàng HTMV '{no}'."
                }), errCode, null, new List<OrderPlanDetailViewRow>(), new List<OrderPlanDetailViewRow>());
            }

            var dtl = await db.OrdOrderPlanHtmvDetails.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.OrderPlanNo == hdr.OrderPlanNo)
                .OrderBy(d => d.ModelCode).ThenBy(d => d.SpecCode)
                .ToListAsync();
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var cal = CultureInfo.InvariantCulture.Calendar;
            var isMonth = hdr.FlagIsMonth == "1";
            var pDt = hdr.PeriodDate ?? hdr.CreatedDate;
            var headerRow = new OrderPlanListRow
            {
                OrderPlanNo = hdr.OrderPlanNo,
                FlagIsMonth = hdr.FlagIsMonth ?? "1",
                ReportTypeName = isMonth ? "Tháng" : "Tuần",
                PeriodDateRaw = pDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PeriodDisplay = isMonth
                    ? pDt.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    : $"{pDt.Year}-{cal.GetWeekOfYear(pDt, CalendarWeekRule.FirstDay, DayOfWeek.Monday)}",
                CreatedDate = hdr.CreatedDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                CreatedBy = hdr.CreatedBy ?? "",
                UpdateDTime = hdr.UpdateDTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                SpecCount = dtl.Count
            };

            var specRows = dtl.Select(x =>
            {
                var mdl = x.ModelCode ?? "";
                var total = x.QtyBOApp + x.QtySalesOrderP;
                var tong = x.QtyStock + x.QtyBOHTMV;
                var tonN1 = total - tong;
                var tonN = tonN1 - x.QtyHTMVApp;
                return new OrderPlanDetailViewRow
                {
                    ModelCode = mdl,
                    ModelName = models.GetValueOrDefault(mdl, mdl),
                    SpecCode = x.SpecCode,
                    SpecDescription = specs.GetValueOrDefault(x.SpecCode, x.SpecCode),
                    QtyBOApp = x.QtyBOApp,
                    QtySalesOrderP = x.QtySalesOrderP,
                    Total = total,
                    QtyStock = x.QtyStock,
                    QtyBOHTMV = x.QtyBOHTMV,
                    Tong = tong,
                    TonDHSauN1 = tonN1,
                    QtyStockDealer = x.QtyStockDealer,
                    QtySalesOrderPlan = x.QtySalesOrderPlan,
                    QtySalesOrder = x.QtySalesOrder,
                    QtyHTMVApp = x.QtyHTMVApp,
                    TonDHSauN = tonN
                };
            }).ToList();

            var modelRows = specRows
                .GroupBy(r => r.ModelCode)
                .OrderBy(gr => gr.Key)
                .Select(gr =>
                {
                    var boApp = gr.Sum(x => x.QtyBOApp);
                    var soP = gr.Sum(x => x.QtySalesOrderP);
                    var total = boApp + soP;
                    var stk = gr.Sum(x => x.QtyStock);
                    var boHtmv = gr.Sum(x => x.QtyBOHTMV);
                    var tong = stk + boHtmv;
                    var tonN1 = total - tong;
                    var htmvApp = gr.Sum(x => x.QtyHTMVApp);
                    return new OrderPlanDetailViewRow
                    {
                        ModelCode = gr.Key,
                        ModelName = gr.First().ModelName,
                        SpecCode = "",
                        SpecDescription = gr.First().ModelName,
                        QtyBOApp = boApp,
                        QtySalesOrderP = soP,
                        Total = total,
                        QtyStock = stk,
                        QtyBOHTMV = boHtmv,
                        Tong = tong,
                        TonDHSauN1 = tonN1,
                        QtyStockDealer = gr.Sum(x => x.QtyStockDealer),
                        QtySalesOrderPlan = gr.Sum(x => x.QtySalesOrderPlan),
                        QtySalesOrder = gr.Sum(x => x.QtySalesOrder),
                        QtyHTMVApp = htmvApp,
                        TonDHSauN = tonN1 - htmvApp
                    };
                }).ToList();

            return (null, errCode, headerRow, modelRows, specRows);
        }

        g.MapGet("/order-plan-htmv-detail", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? orderPlanNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, errCode, header, modelRows, specRows) = await LoadOrderPlanDetailAsync(db, t, user, orderPlanNo, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Ord_OrderPlan_HTMV_Get (zTemp.0.30.Order.cs:9199)",
                errorCode = errCode,
                header,
                modelCount = modelRows.Count,
                specCount = specRows.Count,
                modelRows,
                specRows
            });
        });

        g.MapPost("/order-plan-htmv-detail/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            OrderPlanHtmvDetailSaveDto dto) =>
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;

            if (dto.Lines == null || dto.Lines.Count == 0)
                return Results.BadRequest(new { error = "Ord_OrderPlan_HTMV_Update_Input_Ord_OrderPlan_HTMVDetailTblInvalid", message = "Bảng chi tiết cập nhật không được rỗng." });
            foreach (var l in dto.Lines)
            {
                if (l.QtySalesOrderPlan < 0 || l.QtySalesOrder < 0 || l.QtyHTMVApp < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Ord_OrderPlan_HTMV_Update_Input_InvalidValue", message = $"Số lượng dự báo/đặt hàng/HTMV duyệt cho spec {l.SpecCode} phải >= 0." });
            }

            var no = (dto.OrderPlanNo ?? "").Trim();
            var hdr = await db.OrdOrderPlanHtmvs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            if (hdr == null)
                return Results.NotFound(new { error = "Ord_OrderPlan_HTMV_Update_Input_OrderPlanNoNotFound", message = $"Không tìm thấy kế hoạch '{no}'." });

            var dbLines = await db.OrdOrderPlanHtmvDetails.Where(d => d.OrgId == t.OrgId && d.OrderPlanNo == no).ToListAsync();
            var who = user.Identity?.Name ?? user.FindFirstValue("sub") ?? "kien";
            var now = DateTime.UtcNow;
            var updated = 0;

            foreach (var l in dto.Lines)
            {
                if (l.QtySalesOrderPlan < 0 || l.QtySalesOrder < 0 || l.QtyHTMVApp < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Ord_OrderPlan_HTMV_Update_Input_InvalidValue", message = $"Số lượng dự báo/đặt hàng/HTMV duyệt cho spec {l.SpecCode} phải >= 0." });

                var target = dbLines.FirstOrDefault(x =>
                    string.Equals(x.SpecCode, (l.SpecCode ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(l.ModelCode) || string.Equals(x.ModelCode ?? "", l.ModelCode.Trim(), StringComparison.OrdinalIgnoreCase)));
                if (target == null)
                    return Results.BadRequest(new { error = "Ord_OrderPlan_HTMV_Update_Input_SpecCodeNotFound", message = $"Không tìm thấy SpecCode '{l.SpecCode}' trong kế hoạch '{no}'." });

                target.QtySalesOrderPlan = l.QtySalesOrderPlan;
                target.QtySalesOrder = l.QtySalesOrder;
                target.QtyHTMVApp = l.QtyHTMVApp;
                target.LogLUDateTime = now;
                target.LogLUBy = who;
                updated++;
            }

            hdr.UpdateDTime = now;
            hdr.UpdateBy = who;
            hdr.LogLUDateTime = now;
            hdr.LogLUBy = who;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                source = "Ord_OrderPlan_HTMV_Update (zTemp.0.30.Order.cs:10584)",
                orderPlanNo = no,
                updated
            });
        });

        g.MapGet("/order-plan-htmv-detail/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? orderPlanNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, header, _, specRows) = await LoadOrderPlanDetailAsync(db, t, user, orderPlanNo, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult($"Ord_OrderPlan_HTMVDetail_{header!.OrderPlanNo}.csv",
                new[] { "ModelCode", "SpecCode", "SpecDescription", "QtyBOApp", "QtySalesOrderP", "Total", "QtyStock", "QtyBOHTMV", "Tong", "TonDHSauN1", "QtyStockDealer", "QtySalesOrderPlan", "QtySalesOrder", "QtyHTMVApp", "TonDHSauN" },
                specRows.Select(x => new object?[] { x.ModelCode, x.SpecCode, x.SpecDescription, x.QtyBOApp, x.QtySalesOrderP, x.Total, x.QtyStock, x.QtyBOHTMV, x.Tong, x.TonDHSauN1, x.QtyStockDealer, x.QtySalesOrderPlan, x.QtySalesOrder, x.QtyHTMVApp, x.TonDHSauN }));
        });

        // =====================================================================
        // 5. FrmBaoCaoTongHop — Rpt_Sale_BaoCaoTongHopGet
        // =====================================================================
        static async Task<(IResult? err, string monthStr, List<string> mbDealers, List<string> mtDealers, List<string> mnDealers, List<BcthMatrixRow> rows)> RunBaoCaoTongHopAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? checkWH, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, "", new List<string>(), new List<string>(), new List<string>(), new List<BcthMatrixRow>());

            var mDt = TryParseMonth(month, out var parsedM)
                ? parsedM
                : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-1);
            var dateReport = mDt.ToString("yyyy-MM-01", CultureInfo.InvariantCulture);

            var dataByDealer = new Dictionary<string, decimal[]>(StringComparer.OrdinalIgnoreCase);
            var isPg = db.Database.IsNpgsql();
            var bcthTbl = isPg ? "public.\"RptBcthSnapshots\"" : "\"RptBcthSnapshots\"";
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"SELECT ""DealerCode"",
                    ""Sale_DoanhSoBanHang"", ""Sale_BanLe"", ""Sale_BanXeTaxi"", ""Sale_BanNgang"", ""Sale_DoanhSoTTC"",
                    ""Sale_XeBanTaiTinh"", ""Sale_TVBH"", ""Sale_TonKho"", ""Sale_XeChuaGiaoTrongHD"", ""Sale_BOTon"",
                    ""Sale_NhapKhoHTC"", ""Sale_MuaNgang"", ""Sale_TonKhoNamTruoc"", ""Sale_DoanhSoBanHangNamTruoc"",
                    ""Sale_DoanhSoBanHangThangTruoc"", ""Sale_TonKho6Thang"",
                    ""CarSv_LuotXeDV"", ""CarSv_LuotXeHyundai"", ""CarSv_DoanhThuDV"", ""CarSv_DoanhThuHyundai"", ""CarSv_LuotXeHyundaiTaiTinh"",
                    ""HCC_TongKN"", ""HCC_KNXuLy"", ""HCC_KNBanHang"", ""HCC_KNDichVu"", ""HCC_KNHTC"", ""Sale_PhatSinhTrongKy""
                    FROM {bcthTbl}
                    WHERE ""OrgId"" = @orgId AND ""DateReport"" = @dt AND ""StatusReport"" = 'F' AND ""DealerCode"" <> 'HTC'
                    ORDER BY ""DealerCode""";
                AddParam(cmd, "@orgId", isPg ? (object)t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@dt", dateReport);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var dc = SqlStr(r, 0).Trim();
                    var vals = new decimal[BcthIndicators.Length];
                    for (int k = 0; k < BcthIndicators.Length; k++) vals[k] = SqlDec(r, k + 1);
                    dataByDealer[dc] = vals;
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            var allDealers = dataByDealer.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var mb = allDealers.Where(d => d.Contains("VN", StringComparison.OrdinalIgnoreCase)).ToList();
            var mt = allDealers.Where(d => d.Contains("VC", StringComparison.OrdinalIgnoreCase)).ToList();
            var mn = allDealers.Where(d => d.Contains("VS", StringComparison.OrdinalIgnoreCase)).ToList();

            var matrix = new List<BcthMatrixRow>();
            for (int i = 0; i < BcthIndicators.Length; i++)
            {
                var (code, label) = BcthIndicators[i];
                var values = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                decimal sum = 0m;
                foreach (var dc in allDealers)
                {
                    var v = dataByDealer[dc][i];
                    values[dc] = v;
                    sum += v;
                }
                matrix.Add(new BcthMatrixRow
                {
                    Stt = i + 1,
                    ChiSo = code,
                    ChiSoText = label,
                    Values = values,
                    Summary = sum
                });
            }

            return (null, mDt.ToString("yyyy-MM", CultureInfo.InvariantCulture), mb, mt, mn, matrix);
        }

        g.MapGet("/bao-cao-tong-hop", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? checkWH, string? userDealerCode) =>
        {
            var (err, monthStr, mb, mt, mn, rows) = await RunBaoCaoTongHopAsync(db, t, user, month, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Rpt_Sale_BaoCaoTongHopGet (Delete.BizHTC.Report.cs:226570)",
                errorCode = "ErrHTC.Rpt_Sale_BaoCaoTongHopGet",
                month = monthStr,
                mbDealers = mb,
                mtDealers = mt,
                mnDealers = mn,
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/bao-cao-tong-hop/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? checkWH, string? userDealerCode) =>
        {
            var (err, monthStr, mb, mt, mn, rows) = await RunBaoCaoTongHopAsync(db, t, user, month, checkWH, userDealerCode);
            if (err != null) return err;
            var cols = mb.Concat(mt).Concat(mn).ToList();
            var headers = new[] { "TT", "ChiSo", "ChiTieu" }.Concat(cols).Concat(new[] { "Summary" }).ToArray();
            return CsvResult($"Bao_cao_Tong_Hop_{monthStr}.csv", headers,
                rows.Select(r => new object?[] { r.Stt, r.ChiSo, r.ChiSoText }
                    .Concat(cols.Select(c => (object?)r.Values.GetValueOrDefault(c, 0m)))
                    .Concat(new object?[] { r.Summary })
                    .ToArray()));
        });

        // =====================================================================
        // 6. FrmPivotDuKienCoLXX — Rpt_CarDeliveryOrderExpect
        // =====================================================================
        static async Task<(IResult? err, List<PivotDuKienCoLxxRow> rows)> RunPivotDuKienCoLxxAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            bool chkTTCoc, string? fromDate, string? toDate, string? checkWH, string? userDealerCode)
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<PivotDuKienCoLxxRow>());

            DateTime? fDt = TryParseDate(fromDate, out var f) ? f.Date : null;
            DateTime? tDt = TryParseDate(toDate, out var td) ? td.Date : null;
            if (fDt != null && tDt != null && fDt > tDt)
                return (Results.BadRequest(new { error = "ErrHTC.Rpt_CarDeliveryOrderExpect", message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), new List<PivotDuKienCoLxxRow>());

            var vins = await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.FlagAllowChangeVIN == "1" && !string.IsNullOrEmpty(c.VIN))
                .OrderBy(c => c.DealerCode).ThenBy(c => c.ModelCode).ThenBy(c => c.VIN)
                .ToListAsync();
            var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First().ColorExtNameVN ?? g.Key);
            var sos = (await db.SalesOrders.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SoCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var workingDays = await db.MstCalendars.AsNoTracking()
                .Where(m => m.OrgId == t.OrgId && m.CalendarType == "WORKINGDAY" && (m.StatusValue == "0" || m.StatusValue == null))
                .OrderBy(m => m.Date)
                .Select(m => m.Date.Date)
                .Distinct()
                .ToListAsync();

            DateTime AddWorkDays(DateTime baseDt, int addDays)
            {
                if (workingDays.Count == 0) return baseDt.Date.AddDays(addDays);
                var idx = workingDays.FindIndex(d => d >= baseDt.Date);
                if (idx < 0) return baseDt.Date.AddDays(addDays);
                var targetIdx = Math.Min(idx + addDays, workingDays.Count - 1);
                return workingDays[targetIdx];
            }

            var pmtMap = await (from d in db.PmtPaymentDetails.AsNoTracking()
                                join p in db.PmtPayments.AsNoTracking() on new { d.OrgId, d.PaymentNo } equals new { p.OrgId, p.PaymentNo }
                                where d.OrgId == t.OrgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F") && d.CarId != null
                                select new { d.CarId, d.GuaranteeNo, d.Amount, p.PaymentStatus })
                                .ToListAsync();
            var grtMap = await (from d in db.BankGuaranteeDtls.AsNoTracking()
                                join gH in db.BankGuarantees.AsNoTracking() on d.GuaranteeId equals gH.Id
                                where d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                select new { d.CarId, d.VIN, d.GrtValue })
                                .ToListAsync();

            var rows = new List<PivotDuKienCoLxxRow>();
            foreach (var c in vins)
            {
                var carId = c.CarId ?? c.VIN;
                var so = !string.IsNullOrWhiteSpace(c.SOCode) && sos.TryGetValue(c.SOCode!, out var foundSo) ? foundSo : null;
                var appr2 = so?.ApprovedDate2 ?? c.MapVINDate ?? DateTime.UtcNow.Date;
                var docReq = c.DocDeliveryReqDate ?? appr2;
                var cqExp = c.CQExpectedDate ?? appr2;

                var n1Df = AddWorkDays(appr2, 10);
                var n3Df = AddWorkDays(docReq, 4);
                var maxDf = new[] { n1Df, cqExp.Date, n3Df }.Max();

                var n1Pm = AddWorkDays(appr2, 5);
                var n3Pm = AddWorkDays(docReq, 4);
                var maxPm = new[] { n1Pm, cqExp.Date, n3Pm }.Max();

                var effExpected = chkTTCoc ? maxPm : maxDf;
                if (fDt != null && effExpected < fDt.Value) continue;
                if (tDt != null && effExpected > tDt.Value) continue;

                var carPmts = pmtMap.Where(p => string.Equals(p.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(p.CarId, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var depAF = carPmts.Where(p => string.IsNullOrEmpty(p.GuaranteeNo)).Sum(p => p.Amount ?? 0m);
                var depF = carPmts.Where(p => string.IsNullOrEmpty(p.GuaranteeNo) && p.PaymentStatus == "F").Sum(p => p.Amount ?? 0m);
                var grtPaid = carPmts.Where(p => !string.IsNullOrEmpty(p.GuaranteeNo)).Sum(p => p.Amount ?? 0m);
                var grtVal = grtMap.Where(x => string.Equals(x.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase)).Sum(x => x.GrtValue);

                var price = c.UnitPriceActual ?? 0m;
                var dutyAmt = depF + grtVal;
                var dutyAmtAf = depAF + grtVal;

                var effSpec = c.ActualSpec ?? c.SpecCode ?? "";
                var clrName = colors.GetValueOrDefault($"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant(), c.ColorCode ?? "");

                rows.Add(new PivotDuKienCoLxxRow
                {
                    DealerCode = c.DealerCode ?? "",
                    MDDealerName = dealers.GetValueOrDefault(c.DealerCode ?? "", c.DealerCode ?? ""),
                    ModelCode = c.ModelCode ?? "",
                    SpecCode = effSpec,
                    MCSSpecDescription = specs.GetValueOrDefault(effSpec, effSpec),
                    ColorCode = c.ColorCode ?? "",
                    MCCColorExtNameVN = clrName,
                    CarId = carId,
                    VIN = c.VIN,
                    CDOEXPECTEDDATEDF = maxDf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    CDOEXPECTEDDATEPM = maxPm.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    EffectiveExpectedDate = effExpected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    UnitPriceActual = price,
                    PMGDGuaranteeValue = grtVal,
                    PMPDAmountTotal_Guarantee = grtPaid,
                    PMPDAmountTotal_Deposit = depAF,
                    DutyCompletedAmount = dutyAmt,
                    DutyCompletedAmount_AF = dutyAmtAf,
                    GRT_PERCENT = price == 0 ? 0m : Math.Round(grtVal * 100m / price, 2),
                    GRT_PAYMENT_LEFT = grtVal - grtPaid,
                    PAYMENT_DEPOSIT_PERCENT = price == 0 ? 0m : Math.Round(depAF * 100m / price, 2),
                    DUTYCOMPLETED_PERCENT = price == 0 ? 0m : Math.Round(dutyAmt * 100m / price, 2),
                    DUTYCOMPLETED_PERCENT_AF = price == 0 ? 0m : Math.Round(dutyAmtAf * 100m / price, 2),
                    MYTOTAL = 1
                });
            }

            return (null, rows);
        }

        g.MapGet("/pivot-du-kien-co-lxx", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            bool? chkTTCoc, string? fromDate, string? toDate, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotDuKienCoLxxAsync(db, t, user, chkTTCoc ?? false, fromDate, toDate, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Rpt_CarDeliveryOrderExpect (Delete.BizHTC.Report.cs:226999)",
                errorCode = "ErrHTC.Rpt_CarDeliveryOrderExpect",
                chkTTCoc = chkTTCoc ?? false,
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/pivot-du-kien-co-lxx/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            bool? chkTTCoc, string? fromDate, string? toDate, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotDuKienCoLxxAsync(db, t, user, chkTTCoc ?? false, fromDate, toDate, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Bao_cao_du_kien_co_LXX.csv",
                new[] { "STT", "DealerCode", "DealerName", "ModelCode", "SpecCode", "SpecDescription", "ColorCode", "ColorName", "CarId", "VIN", "CDOExpectedDateDF", "CDOExpectedDatePM", "EffectiveExpectedDate", "UnitPriceActual", "GuaranteeValue", "DepositPaid", "GrtPercent", "PaymentDepositPercent", "DutyCompletedPercent", "DutyCompletedPercentAF" },
                rows.Select((x, i) => new object?[] { i + 1, x.DealerCode, x.MDDealerName, x.ModelCode, x.SpecCode, x.MCSSpecDescription, x.ColorCode, x.MCCColorExtNameVN, x.CarId, x.VIN, x.CDOEXPECTEDDATEDF, x.CDOEXPECTEDDATEPM, x.EffectiveExpectedDate, x.UnitPriceActual, x.PMGDGuaranteeValue, x.PMPDAmountTotal_Deposit, x.GRT_PERCENT, x.PAYMENT_DEPOSIT_PERCENT, x.DUTYCOMPLETED_PERCENT, x.DUTYCOMPLETED_PERCENT_AF }));
        });

        // =====================================================================
        // 7. FrmPivotKHSX_Rpt — MMS_Rpt_MnfPlanSummary_ForMonth
        // =====================================================================
        static async Task<(IResult? err, string monthStr, List<PivotKhsxRow> rows)> RunPivotKhsxRptAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, "", new List<PivotKhsxRow>());

            var mDt = string.IsNullOrWhiteSpace(month)
                ? new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1)
                : TryParseMonth(month, out var parsed)
                    ? parsed
                    : default;
            if (mDt == default)
                return (Results.BadRequest(new { error = "ErrHTC.RptMaster_SanXuat", message = "Tháng kế hoạch (yyyy-MM) không hợp lệ." }), "", new List<PivotKhsxRow>());

            var ym = mDt.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var rows = new List<PivotKhsxRow>();
            var isPg = db.Database.IsNpgsql();
            var mnfTbl = isPg ? "public.\"MnfPlMnfPlans\"" : "\"MnfPlMnfPlans\"";
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"SELECT ""LotNo"", ""ShopCCCode"", ""LineCode"", ""SpecCode"", ""SpecDescription"",
                    ""ModelCode"", ""ColorCode"", ""ColorExtNameVN"", ""ColorIntNameVN"", ""EffDate"", ""QtyPlan"", ""MnfIdx""
                    FROM {mnfTbl}
                    WHERE ""OrgId"" = @orgId AND ""MnfPlMonth"" = @ym";
                AddParam(cmd, "@orgId", isPg ? (object)t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@ym", ym);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var shop = SqlStr(r, 1);
                    var idxStr = SqlStr(r, 11);
                    var parts = idxStr.Split('.');
                    var shopIdx = parts.Length > 0 && int.TryParse(parts[0], out var si) ? si : ShopOrderMap.GetValueOrDefault(shop, 9);
                    var lotIdx = parts.Length > 2 && int.TryParse(parts[2], out var li) ? li : 0;
                    var ext = SqlStr(r, 7);
                    var intC = SqlStr(r, 8);
                    var combined = (ext != "ALL" && intC != "ALL") ? $"{ext}/{intC}" : ext;
                    rows.Add(new PivotKhsxRow
                    {
                        ShopCCCode = shop,
                        ShopCCCodeIdx = shopIdx,
                        LotNo = SqlStr(r, 0),
                        LotIdx = lotIdx,
                        LineCode = SqlStr(r, 2),
                        SpecCode = SqlStr(r, 3),
                        SpecDescription = SqlStr(r, 4),
                        ModelCode = SqlStr(r, 5),
                        ColorCode = SqlStr(r, 6),
                        VinColorVnCombined = combined,
                        Date = SqlStr(r, 9),
                        QtyPlan = SqlInt(r, 10)
                    });
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            rows = rows.OrderBy(x => x.ShopCCCodeIdx).ThenBy(x => x.LotIdx).ThenBy(x => x.Date).ToList();
            return (null, ym, rows);
        }

        g.MapGet("/pivot-khsx-rpt", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? userDealerCode) =>
        {
            var (err, ym, rows) = await RunPivotKhsxRptAsync(db, t, user, month, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "MMS_Rpt_MnfPlanSummary_ForMonth (FrmPivotKHSX_Rpt.cs:213)",
                errorCode = "ErrHTC.RptMaster_SanXuat",
                month = ym,
                totalQtyPlan = rows.Sum(x => x.QtyPlan),
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/pivot-khsx-rpt/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? month, string? userDealerCode) =>
        {
            var (err, ym, rows) = await RunPivotKhsxRptAsync(db, t, user, month, userDealerCode);
            if (err != null) return err;
            return CsvResult($"KHSX_RPT_{ym}.csv",
                new[] { "STT", "ShopCCCode", "LotNo", "LineCode", "ModelCode", "SpecCode", "SpecDescription", "ColorCode", "ColorCombined", "Date", "QtyPlan" },
                rows.Select((x, i) => new object?[] { i + 1, x.ShopCCCode, x.LotNo, x.LineCode, x.ModelCode, x.SpecCode, x.SpecDescription, x.ColorCode, x.VinColorVnCombined, x.Date, x.QtyPlan }));
        });

        // =====================================================================
        // 8. FrmPivotMnfPlan_MnfSummary — MMS_Rpt_MnfPlan_MnfSummary
        // =====================================================================
        static async Task<(IResult? err, List<PivotMnfSummaryRow> rows)> RunPivotMnfPlanSummaryAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<PivotMnfSummaryRow>());

            var fStr = TryParseDate(fromDate, out var f) ? f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "2000-01-01";
            var tStr = TryParseDate(toDate, out var td) ? td.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "2100-01-01";
            if (string.CompareOrdinal(fStr, tStr) > 0)
                return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), new List<PivotMnfSummaryRow>());

            var rows = new List<PivotMnfSummaryRow>();
            var isPg = db.Database.IsNpgsql();
            var mnfTbl = isPg ? "public.\"MnfPlMnfPlans\"" : "\"MnfPlMnfPlans\"";
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"SELECT ""LotNo"", ""ShopCCCode"", ""SpecCode"", ""SpecDescription"",
                    ""ModelCode"", ""ModelName"", ""ColorCode"", ""ColorExtNameVN"", ""EffDate"", ""QtyPlan"", ""QtyMnf""
                    FROM {mnfTbl}
                    WHERE ""OrgId"" = @orgId AND ""EffDate"" >= @fStr AND ""EffDate"" <= @tStr";
                AddParam(cmd, "@orgId", isPg ? (object)t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@fStr", fStr);
                AddParam(cmd, "@tStr", tStr);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    rows.Add(new PivotMnfSummaryRow
                    {
                        LotNo = SqlStr(r, 0),
                        ShopCCCode = SqlStr(r, 1),
                        SpecCode = SqlStr(r, 2),
                        SpecDescription = SqlStr(r, 3),
                        ModelCode = SqlStr(r, 4),
                        ModelName = SqlStr(r, 5),
                        ColorCode = SqlStr(r, 6),
                        ColorExtNameVN = SqlStr(r, 7),
                        EffDate = SqlStr(r, 8),
                        QtyPlan = SqlInt(r, 9),
                        QtyMnf = SqlInt(r, 10)
                    });
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            rows = rows.OrderBy(x => ShopOrderMap.GetValueOrDefault(x.ShopCCCode, 9))
                .ThenBy(x => x.LotNo)
                .ThenBy(x => x.EffDate)
                .ToList();
            return (null, rows);
        }

        g.MapGet("/pivot-mnf-plan-summary", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotMnfPlanSummaryAsync(db, t, user, fromDate, toDate, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "MMS_Rpt_MnfPlan_MnfSummary (FrmPivotMnfPlan_MnfSummary.cs:228)",
                errorCode = "ErrHTC.RptMaster_SanXuat",
                totalQtyPlan = rows.Sum(x => x.QtyPlan),
                totalQtyMnf = rows.Sum(x => x.QtyMnf),
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/pivot-mnf-plan-summary/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotMnfPlanSummaryAsync(db, t, user, fromDate, toDate, userDealerCode);
            if (err != null) return err;
            return CsvResult("PivotMnfPlan_MnfSummary.csv",
                new[] { "STT", "LotNo", "ShopCCCode", "ModelCode", "ModelName", "SpecCode", "SpecDescription", "ColorCode", "ColorExtNameVN", "EffDate", "QtyPlan", "QtyMnf" },
                rows.Select((x, i) => new object?[] { i + 1, x.LotNo, x.ShopCCCode, x.ModelCode, x.ModelName, x.SpecCode, x.SpecDescription, x.ColorCode, x.ColorExtNameVN, x.EffDate, x.QtyPlan, x.QtyMnf }));
        });

        // =====================================================================
        // 9. FrmPivotMoi — Rpt_BaoCaoMoi / Rpt_BaoCaoMoi_Mst
        // =====================================================================
        static async Task<(IResult? err, List<PivotMoiRow> rows)> RunPivotMoiAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? dealerCode, string? statusChung, string? checkWH, string? userDealerCode)
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, new List<PivotMoiRow>());

            var fDt = TryParseDate(fromDate, out var f) ? f.Date : new DateTime(1900, 1, 1);
            var tDt = TryParseDate(toDate, out var td) ? td.Date.AddDays(1).AddTicks(-1) : new DateTime(2100, 1, 1);
            if (fDt > tDt)
                return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), new List<PivotMoiRow>());

            var targetDealer = !isHtc ? effUserDealer : Clean(dealerCode);

            var cars = await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1") && (c.FlagEarlyCancel == null || c.FlagEarlyCancel == "0"))
                .ToListAsync();
            var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provs = (await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.AsNoTracking().Where(a => a.OrgId == t.OrgId).ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());
            var doCars = await db.DeliveryOrderCars.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .ToListAsync();
            var deals = await db.DealerDeals.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
            var dealDtls = await db.DealerDealDetails.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
            var sos = (await db.SalesOrders.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SoCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var sorMap = (await db.Dms40SoRoots.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SORCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var pmtMap = await (from d in db.PmtPaymentDetails.AsNoTracking()
                                join p in db.PmtPayments.AsNoTracking() on new { d.OrgId, d.PaymentNo } equals new { p.OrgId, p.PaymentNo }
                                where d.OrgId == t.OrgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F") && d.CarId != null
                                select new { d.CarId, d.GuaranteeNo, d.Amount })
                                .ToListAsync();
            var grtMap = await db.BankGuaranteeDtls.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F"))
                .ToListAsync();

            var today = DateTime.UtcNow.Date;
            var next1Week = today.AddDays(7 - (int)today.DayOfWeek);
            var next2Week = next1Week.AddDays(7);
            var curYm = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            var dealById = deals.ToDictionary(d => d.Id);
            var rows = new List<PivotMoiRow>();

            foreach (var c in cars)
            {
                var carId = c.CarId ?? c.VIN;
                var doCar = doCars.FirstOrDefault(x => string.Equals(x.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Vin, c.VIN, StringComparison.OrdinalIgnoreCase));
                var carDeals = dealDtls.Where(dd => string.Equals(dd.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(dd.VIN, c.VIN, StringComparison.OrdinalIgnoreCase))
                    .Select(dd => new { Detail = dd, Header = dealById.GetValueOrDefault(dd.DealId) })
                    .Where(x => x.Header != null)
                    .ToList();

                var retailSold = carDeals.Any(x => x.Header!.DealerCodeBuyer == null && x.Detail.DeliveryDate != null && x.Detail.DeliveryDate <= tDt && x.Detail.DeliveryDate >= fDt);
                if (retailSold) continue;

                string rawStatus;
                string ownerDealer;
                DateTime? dlvOut = doCar?.DeliveryOutDate;
                DateTime? dlvEnd = doCar?.DeliveryEndDate;

                if (doCar != null && dlvOut != null && dlvOut <= today)
                {
                    // Đã xuất kho khỏi HTC: phân loại INSTOCK / ONWAY / BUYDEALER
                    var initDeal = carDeals.FirstOrDefault(x => x.Header!.FlagInitDeal == "1");
                    var buyDealerDeal = carDeals.FirstOrDefault(x => x.Header!.FlagInitDeal == "0" && !string.IsNullOrEmpty(x.Header!.DealerCodeBuyer));
                    if (buyDealerDeal != null)
                    {
                        rawStatus = buyDealerDeal.Detail.DeliveryDate != null && buyDealerDeal.Detail.DeliveryDate <= tDt ? "BUYDEALER" : "UNKNOWN";
                        ownerDealer = buyDealerDeal.Header!.DealerCodeBuyer!;
                    }
                    else if (initDeal != null)
                    {
                        var stockedIn = initDeal.Detail.DeliveryDate != null && initDeal.Detail.DeliveryDate <= tDt;
                        rawStatus = stockedIn ? "INSTOCK" : "ONWAY";
                        ownerDealer = initDeal.Header!.DealerCode;
                    }
                    else
                    {
                        rawStatus = dlvEnd != null && dlvEnd <= tDt ? "INSTOCK" : "ONWAY";
                        ownerDealer = doCar.DealerCode ?? c.DealerCode ?? "";
                    }
                    if (rawStatus == "UNKNOWN") continue;
                }
                else
                {
                    // Back-Order chưa xuất kho HTC
                    if (doCar != null && dlvOut == null)
                        rawStatus = "BOChuaXuatKho";
                    else if (!string.IsNullOrWhiteSpace(c.VIN) && c.FlagMapVIN == "1")
                        rawStatus = "BODangMapVIN";
                    else
                    {
                        var soDate = sos.TryGetValue(c.SOCode ?? "", out var soObj) ? (soObj.ApprovedDate ?? soObj.CreatedAt) : (c.MapVINDate ?? today);
                        var soYm = soDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                        var cmp = string.CompareOrdinal(soYm, curYm);
                        rawStatus = cmp < 0 ? "BOKhongVINQuaKhu" : cmp == 0 ? "BOKhongVINHienTai" : "BOKhongVINTuongLai";
                    }
                    ownerDealer = c.DealerCode ?? doCar?.DealerCode ?? "";
                }

                if (!string.IsNullOrEmpty(targetDealer) && !string.Equals(ownerDealer, targetDealer, StringComparison.OrdinalIgnoreCase))
                    continue;

                var statusLabel = TranslatePivotMoiStatus(rawStatus);
                if (!string.IsNullOrWhiteSpace(statusChung)
                    && !string.Equals(rawStatus, statusChung.Trim(), StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(statusLabel, statusChung.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                dealers.TryGetValue(ownerDealer, out var dlr);
                string areaName = "";
                if (dlr != null && !string.IsNullOrEmpty(dlr.ProvinceCode) && provs.TryGetValue(dlr.ProvinceCode, out var pv) && !string.IsNullOrEmpty(pv.AreaCode) && areas.TryGetValue(pv.AreaCode, out var ar))
                    areaName = ar.AreaName;

                var refDt = c.CQStartDate ?? c.CQExpectedDate ?? new DateTime(2100, 1, 1);
                var dlvRangeRaw = refDt <= today ? "DlvImmediate"
                    : refDt < next1Week ? "DlvThisWeek"
                    : refDt < next2Week ? "DlvNextWeek"
                    : "DlvOverNextWeek";

                var carPmts = pmtMap.Where(p => string.Equals(p.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(p.CarId, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var depAmt = carPmts.Where(p => string.IsNullOrEmpty(p.GuaranteeNo)).Sum(p => p.Amount ?? 0m);
                var grtVal = grtMap.Where(g => string.Equals(g.CarId, carId, StringComparison.OrdinalIgnoreCase) || string.Equals(g.VIN, c.VIN, StringComparison.OrdinalIgnoreCase)).Sum(g => g.GrtValue);
                var price = c.UnitPriceActual ?? 0m;
                var dutyPct = price == 0 ? 0m : Math.Round((depAmt + grtVal) * 100m / price, 2);
                var dutyPctRange = dutyPct <= 0 ? "0%" : dutyPct < 100 ? "> 0% và < 100%" : "100%";

                int? dutyDays = dlvEnd != null ? (int)(today - dlvEnd.Value.Date).TotalDays : null;
                var dutyDaysRange = dutyDays switch
                {
                    > 0 and <= 15 => "1-15",
                    >= 16 and <= 30 => "16-30",
                    >= 31 and <= 60 => "31-60",
                    >= 61 and <= 90 => "61-90",
                    >= 91 and <= 180 => "91-180",
                    >= 181 and <= 360 => "181-360",
                    >= 361 => "Trên 360",
                    _ => ""
                };

                var effSpec = c.ActualSpec ?? c.SpecCode ?? "";
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant(), out var clrObj);
                sos.TryGetValue(c.SOCode ?? "", out var soHdr);
                var orderMonth = !string.IsNullOrEmpty(soHdr?.SORCode) && sorMap.TryGetValue(soHdr!.SORCode!, out var sor)
                    ? sor.OrderMonth?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? ""
                    : soHdr?.OrderMonth?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "";

                rows.Add(new PivotMoiRow
                {
                    CCDealerCode = ownerDealer,
                    CCDealerName = dlr?.DealerName ?? ownerDealer,
                    AreaNameDealer = areaName,
                    HTCStaffInCharge = dlr?.HTCStaffInCharge ?? "",
                    CarId = carId,
                    VIN = c.VIN,
                    ModelCode = c.ModelCode ?? "",
                    SpecCode = effSpec,
                    MCSSpecDescription = specs.GetValueOrDefault(effSpec, effSpec),
                    CVColorExtCode = clrObj?.ColorExtCode ?? c.ColorCode ?? "",
                    CVColorExtNameVN = clrObj?.ColorExtNameVN ?? "",
                    CVColorIntCode = clrObj?.ColorIntCode ?? "",
                    CVColorIntNameVN = clrObj?.ColorIntNameVN ?? "",
                    OSOSOCode = c.SOCode ?? "",
                    OSODApprovedDate = soHdr?.ApprovedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    OSODApprovedMonth = soHdr?.ApprovedDate?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "",
                    DosorOrderMonth = orderMonth,
                    StatusChungCode = rawStatus,
                    StatusChung = statusLabel,
                    TransDeliveryRangeType = TranslateDeliveryRangeType(dlvRangeRaw),
                    DutyCompletedPercentRange = dutyPctRange,
                    DutyDaysDeliveryEndDateRange = dutyDaysRange,
                    UnitPriceActual = price,
                    PMGDGuaranteeValue = grtVal,
                    GrtPercent = price == 0 ? 0m : Math.Round(grtVal * 100m / price, 2),
                    PaymentDepositPercent = price == 0 ? 0m : Math.Round(depAmt * 100m / price, 2),
                    CDODDeliveryOutDate = dlvOut?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CDODDeliveryEndDate = dlvEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CVProdtMonth = c.ProductionMonth ?? "",
                    CVProdtYear = !string.IsNullOrEmpty(c.VINYear) && c.VINYear!.Length >= 4 ? c.VINYear[..4] : "",
                    ProductionYearActual = c.ProductionYearActual ?? "",
                    COYear = c.CODate?.ToString("yyyy", CultureInfo.InvariantCulture) ?? "",
                    CustomsClearanceDate = c.CustomsClearanceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CCFlagMapVIN = c.FlagMapVIN ?? "0",
                    CCFlagCarDeliveryOrder = c.FlagCarDeliveryOrder ?? "0",
                    Total = 1
                });
            }

            return (null, rows.OrderBy(x => x.CCDealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.VIN).ToList());
        }

        g.MapGet("/pivot-moi", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? dealerCode, string? statusChung, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotMoiAsync(db, t, user, fromDate, toDate, dealerCode, statusChung, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Rpt_BaoCaoMoi / Rpt_BaoCaoMoi_Mst (BizHTC.Report.cs:31054 / RptSQLQuery.cs:15711)",
                errorCode = "ErrHTC.Rpt_BaoCaoMoi",
                count = rows.Count,
                totalUnitPrice = rows.Sum(x => x.UnitPriceActual),
                items = rows
            });
        });

        g.MapGet("/pivot-moi/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? fromDate, string? toDate, string? dealerCode, string? statusChung, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotMoiAsync(db, t, user, fromDate, toDate, dealerCode, statusChung, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Bao_cao_Pivot_Moi_ChiTiet.csv",
                new[] { "STT", "DealerCode", "DealerName", "AreaName", "CarId", "VIN", "ModelCode", "SpecDescription", "ColorExtNameVN", "ColorIntNameVN", "SOCode", "StatusChung", "DeliveryPlan", "DutyPercentRange", "DutyDaysRange", "UnitPriceActual", "GrtPercent", "PaymentDepositPercent", "DeliveryOutDate", "DeliveryEndDate", "COYear", "CustomsClearanceDate" },
                rows.Select((x, i) => new object?[] { i + 1, x.CCDealerCode, x.CCDealerName, x.AreaNameDealer, x.CarId, x.VIN, x.ModelCode, x.MCSSpecDescription, x.CVColorExtNameVN, x.CVColorIntNameVN, x.OSOSOCode, x.StatusChung, x.TransDeliveryRangeType, x.DutyCompletedPercentRange, x.DutyDaysDeliveryEndDateRange, x.UnitPriceActual, x.GrtPercent, x.PaymentDepositPercent, x.CDODDeliveryOutDate, x.CDODDeliveryEndDate, x.COYear, x.CustomsClearanceDate }));
        });

        // =====================================================================
        // 10. FrmPivotRptSalesPolicy — Rpt_SPL_SPSupportRetail
        // =====================================================================
        g.MapGet("/pivot-rpt-sales-policy/lookups", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;

            var dealers = await db.Dealers.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            var policies = await db.SalesPolicyMsts.AsNoTracking()
                .Where(p => p.OrgId == t.OrgId)
                .OrderBy(p => p.SPSRCode)
                .Select(p => new { p.SPSRCode, p.SPNo, p.Remark })
                .ToListAsync();
            return Results.Ok(new { dealers, policies });
        });

        static async Task<(IResult? err, List<PivotSalesPolicyRow> rows)> RunPivotSalesPolicyAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? spsrCode, string? dateFrom, string? dateTo,
            string? dateAmountFrom, string? dateAmountTo, string? spNo, string? checkWH, string? userDealerCode)
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<PivotSalesPolicyRow>());

            if (string.IsNullOrWhiteSpace(dateFrom) || !TryParseMonth(dateFrom, out var fMonth))
                return (Results.BadRequest(new { error = "ErrHTC.Rpt_SPL_SPSupportRetail_InvalidDateInput", message = "Hãy nhập tháng hỗ trợ bắt đầu (yyyy-MM)." }), new List<PivotSalesPolicyRow>());

            var tMonthEnd = TryParseMonth(dateTo, out var tm) ? tm.AddMonths(1).AddDays(-1) : new DateTime(2100, 1, 1);
            if (fMonth > tMonthEnd)
                return (Results.BadRequest(new { error = "ErrHTC.Rpt_SPL_SPSupportRetail_InvalidDateInput", message = "Tháng bắt đầu phải nhỏ hơn hoặc bằng tháng kết thúc." }), new List<PivotSalesPolicyRow>());

            DateTime? amtFrom = TryParseDate(dateAmountFrom, out var af) ? af.Date : null;
            DateTime? amtTo = TryParseDate(dateAmountTo, out var at) ? at.Date.AddDays(1).AddTicks(-1) : null;

            var srs = await db.SPSupportRetails.AsNoTracking()
                .Where(s => s.OrgId == t.OrgId && s.DateSupport >= fMonth && s.DateSupport <= tMonthEnd)
                .ToListAsync();

            var polMsts = (await db.SalesPolicyMsts.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.SPSRCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var polDtls = await db.SalesPolicyMstDetails.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
            var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var deals = await db.DealerDeals.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer == null && d.FlagInitDeal == "0").ToDictionaryAsync(d => d.Id);
            var dealDtls = await db.DealerDealDetails.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DealNoPrevious != null).ToListAsync();
            var doCars = await db.DeliveryOrderCars.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
            var grtClaims = await db.GrtClaims.AsNoTracking().Where(g => g.OrgId == t.OrgId).ToDictionaryAsync(g => g.Id, g => g.GrtClaimNo);
            var grtClaimDtls = await db.GrtClaimDetails.AsNoTracking().Where(g => g.OrgId == t.OrgId).ToListAsync();
            var prDtls = await db.PaymentReqDiscountVins.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync();
            var prHdrs = (await db.PaymentReqDiscounts.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.PRDiscountNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<PivotSalesPolicyRow>();
            foreach (var sr in srs)
            {
                if (!string.IsNullOrWhiteSpace(dealerCode) && !string.Equals(sr.DealerCode, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(spsrCode) && !string.Equals(sr.SPSRCode, spsrCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (amtFrom != null && (sr.HTCDatePayment == null || sr.HTCDatePayment < amtFrom)) continue;
                if (amtTo != null && (sr.HTCDatePayment == null || sr.HTCDatePayment > amtTo)) continue;

                polMsts.TryGetValue(sr.SPSRCode, out var pol);
                if (!string.IsNullOrWhiteSpace(spNo) && (pol == null || !pol.SPNo.Contains(spNo.Trim(), StringComparison.OrdinalIgnoreCase))) continue;

                cars.TryGetValue(sr.VIN, out var car);
                var mdlCode = sr.ModelCode ?? car?.ModelCode ?? "";
                var spcCode = sr.SpecCode ?? car?.ActualSpec ?? car?.SpecCode ?? "";
                dealers.TryGetValue(sr.DealerCode ?? "", out var dlr);
                var polDtl = pol != null ? polDtls.FirstOrDefault(x => x.PolicyId == pol.Id && (string.IsNullOrEmpty(x.DealerCode) || string.Equals(x.DealerCode, sr.DealerCode, StringComparison.OrdinalIgnoreCase))) : null;

                var ddMatch = dealDtls.FirstOrDefault(dd => (string.Equals(dd.VIN, sr.VIN, StringComparison.OrdinalIgnoreCase) || string.Equals(dd.CarId, car?.CarId, StringComparison.OrdinalIgnoreCase)) && deals.ContainsKey(dd.DealId));
                var dealHdr = ddMatch != null ? deals[ddMatch.DealId] : null;
                var doCar = doCars.FirstOrDefault(x => string.Equals(x.Vin, sr.VIN, StringComparison.OrdinalIgnoreCase));
                var grtDtl = grtClaimDtls.FirstOrDefault(x => string.Equals(x.VIN, sr.VIN, StringComparison.OrdinalIgnoreCase));
                var prDtl = prDtls.FirstOrDefault(x => string.Equals(x.VIN, sr.VIN, StringComparison.OrdinalIgnoreCase));
                var prHdr = !string.IsNullOrEmpty(sr.PRDiscountNo) && prHdrs.TryGetValue(sr.PRDiscountNo!, out var ph) ? ph
                    : (prDtl != null && prHdrs.TryGetValue(prDtl.PRDiscountNo, out var ph2) ? ph2 : null);

                rows.Add(new PivotSalesPolicyRow
                {
                    VIN = sr.VIN,
                    DealerCode = sr.DealerCode ?? "",
                    DealerName = dlr?.DealerName ?? sr.DealerCode ?? "",
                    AreaCodeDealer = ComputeAreaFromDealer(sr.DealerCode),
                    HTCStaffInCharge = dlr?.HTCStaffInCharge ?? "",
                    SPSRCode = sr.SPSRCode,
                    SPNo = pol?.SPNo ?? "",
                    SPSRType = pol?.SPSRType ?? "",
                    Remark = pol?.Remark ?? sr.Remark ?? "",
                    ModelCode = mdlCode,
                    ModelName = models.GetValueOrDefault(mdlCode, mdlCode),
                    SpecCode = spcCode,
                    SpecDescription = specs.GetValueOrDefault(spcCode, spcCode),
                    AmountSupport = polDtl?.AmountSupport ?? sr.AmountSupport,
                    SSRAmountSupport = sr.AmountSupport,
                    DateSupport = sr.DateSupport.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    GrtClaimNo = grtDtl != null ? grtClaims.GetValueOrDefault(grtDtl.GrtClaimId, "") : "",
                    HTCInvoiceNo = sr.HTCInvoiceNo ?? "",
                    HTCInvoiceDate = sr.HTCInvoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    DealDate = dealHdr?.DealDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    DateFullStatus = sr.DateFullStatus?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    DeliveryOutDate = doCar?.DeliveryOutDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    PRDiscountNo = sr.PRDiscountNo ?? prDtl?.PRDiscountNo ?? "",
                    Appr2Date = prHdr?.Approve2At?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    ProductionMonth = !string.IsNullOrEmpty(car?.ProductionMonth) && car!.ProductionMonth!.Length >= 4 ? car.ProductionMonth[..4] : "",
                    SMName = prDtl?.SMName ?? "",
                    HTCDatePayment = sr.HTCDatePayment?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    Total = 1
                });
            }

            return (null, rows.OrderBy(x => x.VIN).ToList());
        }

        g.MapGet("/pivot-rpt-sales-policy", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? spsrCode, string? dateFrom, string? dateTo,
            string? dateAmountFrom, string? dateAmountTo, string? spNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotSalesPolicyAsync(db, t, user, dealerCode, spsrCode, dateFrom, dateTo, dateAmountFrom, dateAmountTo, spNo, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Rpt_SPL_SPSupportRetail (Delete.BizHTC.Report.cs:194478)",
                errorCode = "ErrHTC.Rpt_SPL_SPSupportRetail",
                totalAmountSupport = rows.Sum(x => x.SSRAmountSupport),
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/pivot-rpt-sales-policy/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? spsrCode, string? dateFrom, string? dateTo,
            string? dateAmountFrom, string? dateAmountTo, string? spNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotSalesPolicyAsync(db, t, user, dealerCode, spsrCode, dateFrom, dateTo, dateAmountFrom, dateAmountTo, spNo, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Bao_cao_ho_tro_theo_CS.csv",
                new[] { "STT", "VIN", "SpecDescription", "DealerCode", "GrtClaimNo", "SSRAmountSupport", "DateSupport", "HTCInvoiceNo", "HTCInvoiceDate", "DealDate", "DateFullStatus", "Remark", "SPSRCode", "SPNo", "SPSRType", "AreaCodeDealer", "HTCStaffInCharge", "PRDiscountNo", "Appr2Date", "ProductionMonth", "SMName", "HTCDatePayment" },
                rows.Select((x, i) => new object?[] { i + 1, x.VIN, x.SpecDescription, x.DealerCode, x.GrtClaimNo, x.SSRAmountSupport, x.DateSupport, x.HTCInvoiceNo, x.HTCInvoiceDate, x.DealDate, x.DateFullStatus, x.Remark, x.SPSRCode, x.SPNo, x.SPSRType, x.AreaCodeDealer, x.HTCStaffInCharge, x.PRDiscountNo, x.Appr2Date, x.ProductionMonth, x.SMName, x.HTCDatePayment }));
        });

        // =====================================================================
        // 11. FrmPivotXNK — Car_VIN_Get / SearchVinlistDetail
        // =====================================================================
        static async Task<(IResult? err, List<PivotXnkRow> rows)> RunPivotXnkAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? plNo, string? contractNo, string? tkhqNo,
            string? shippingStartFrom, string? shippingStartTo,
            string? shippingEndFrom, string? shippingEndTo,
            string? cqStartFrom, string? cqStartTo,
            string? isConfirmTkng, string? checkWH, string? userDealerCode)
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<PivotXnkRow>());

            var q = db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = $"%{EscapeLike(vin.Trim())}%";
                q = q.Where(v => EF.Functions.Like(v.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(plNo))
            {
                var pat = $"%{EscapeLike(plNo.Trim())}%";
                q = q.Where(v => v.PackingListNo != null && EF.Functions.Like(v.PackingListNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(tkhqNo))
            {
                var pat = $"%{EscapeLike(tkhqNo.Trim())}%";
                q = q.Where(v => v.DeclarationNo != null && EF.Functions.Like(v.DeclarationNo, pat, "\\"));
            }
            if (TryParseDate(cqStartFrom, out var cqF)) q = q.Where(v => v.CQStartDate != null && v.CQStartDate >= cqF.Date);
            if (TryParseDate(cqStartTo, out var cqT)) q = q.Where(v => v.CQStartDate != null && v.CQStartDate <= cqT.Date.AddDays(1).AddTicks(-1));

            var vins = await q.OrderBy(v => v.VIN).AsNoTracking().ToListAsync();
            var pls = (await db.PackingLists.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tkhqs = (await db.CtTkhqs.AsNoTracking().Where(x => x.OrgId == t.OrgId).ToListAsync())
                .GroupBy(x => x.DeclarationNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var lcs = (await db.CtLcs.AsNoTracking().Where(l => l.OrgId == t.OrgId).ToListAsync())
                .GroupBy(l => l.LCNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());

            DateTime? ssFrom = TryParseDate(shippingStartFrom, out var ssf) ? ssf.Date : null;
            DateTime? ssTo = TryParseDate(shippingStartTo, out var sst) ? sst.Date.AddDays(1).AddTicks(-1) : null;
            DateTime? seFrom = TryParseDate(shippingEndFrom, out var sef) ? sef.Date : null;
            DateTime? seTo = TryParseDate(shippingEndTo, out var set) ? set.Date.AddDays(1).AddTicks(-1) : null;

            var rows = new List<PivotXnkRow>();
            foreach (var v in vins)
            {
                PackingList? pl = !string.IsNullOrEmpty(v.PackingListNo) && pls.TryGetValue(v.PackingListNo!, out var plObj) ? plObj : null;
                CtTkhq? tk = !string.IsNullOrEmpty(v.DeclarationNo) && tkhqs.TryGetValue(v.DeclarationNo!, out var tkObj) ? tkObj : null;
                CtLc? lc = pl != null && !string.IsNullOrEmpty(pl.LcNo) && lcs.TryGetValue(pl.LcNo, out var lcObj) ? lcObj : null;

                var ctrNo = lc?.ContractNo ?? "";
                if (!string.IsNullOrWhiteSpace(contractNo) && !ctrNo.Contains(contractNo.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (ssFrom != null && (pl == null || pl.ShippingDateStart < ssFrom)) continue;
                if (ssTo != null && (pl == null || pl.ShippingDateStart > ssTo)) continue;
                if (seFrom != null && (pl?.ShippingDateEnd == null || pl.ShippingDateEnd < seFrom)) continue;
                if (seTo != null && (pl?.ShippingDateEnd == null || pl.ShippingDateEnd > seTo)) continue;

                if (string.Equals(isConfirmTkng, "1", StringComparison.OrdinalIgnoreCase) && v.CODate == null) continue;
                if (string.Equals(isConfirmTkng, "0", StringComparison.OrdinalIgnoreCase) && v.CODate != null) continue;

                var effSpec = v.ActualSpec ?? v.SpecCode ?? "";
                colors.TryGetValue($"{v.ModelCode}|{v.ColorCode}".ToUpperInvariant(), out var clr);
                rows.Add(new PivotXnkRow
                {
                    CarId = v.CarId ?? "",
                    VIN = v.VIN,
                    EngineNo = v.EngineNo ?? "",
                    ModelCode = v.ModelCode ?? "",
                    SpecCode = effSpec,
                    SpecDescription = specs.GetValueOrDefault(effSpec, effSpec),
                    ColorExtCode = clr?.ColorExtCode ?? v.ColorCode ?? "",
                    ColorExtNameVN = clr?.ColorExtNameVN ?? "",
                    ColorIntCode = clr?.ColorIntCode ?? "",
                    ColorIntName = clr?.ColorIntName ?? "",
                    ContractNo = ctrNo,
                    ProductionMonth = v.ProductionMonth ?? "",
                    PackingListNo = v.PackingListNo ?? "",
                    DeclarationNo = v.DeclarationNo ?? "",
                    OpenDate = tk?.OpenDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    ShippingDateStart = pl?.ShippingDateStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    ShippingDateEnd = pl?.ShippingDateEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    PortCode = pl?.PortCode ?? tk?.PortCode ?? "",
                    StoreDate = v.StoreDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    StorageCodeInit = v.StorageCodeInit ?? "",
                    StorageCodeCurrent = v.StorageCodeCurrent ?? "",
                    CQExpectedDate = v.CQExpectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CQStartDate = v.CQStartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CQEndDate = v.CQEndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CustomsClearanceDate = v.CustomsClearanceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    CODate = v.CODate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    WorkOrderNo = v.WorkOrderNo ?? "",
                    Total = 1
                });
            }

            return (null, rows);
        }

        g.MapGet("/pivot-xnk", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? plNo, string? contractNo, string? tkhqNo,
            string? shippingStartFrom, string? shippingStartTo,
            string? shippingEndFrom, string? shippingEndTo,
            string? cqStartFrom, string? cqStartTo,
            string? isConfirmTkng, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotXnkAsync(db, t, user, vin, plNo, contractNo, tkhqNo,
                shippingStartFrom, shippingStartTo, shippingEndFrom, shippingEndTo, cqStartFrom, cqStartTo, isConfirmTkng, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "Car_VIN_Get / SearchVinlistDetail (Biz.HTC.WH.cs:59366)",
                errorCode = "ErrHTC.Car_VIN_Get",
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/pivot-xnk/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? plNo, string? contractNo, string? tkhqNo,
            string? shippingStartFrom, string? shippingStartTo,
            string? shippingEndFrom, string? shippingEndTo,
            string? cqStartFrom, string? cqStartTo,
            string? isConfirmTkng, string? checkWH, string? userDealerCode) =>
        {
            var (err, rows) = await RunPivotXnkAsync(db, t, user, vin, plNo, contractNo, tkhqNo,
                shippingStartFrom, shippingStartTo, shippingEndFrom, shippingEndTo, cqStartFrom, cqStartTo, isConfirmTkng, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Bao_cao_XNK.csv",
                new[] { "STT", "CarId", "VIN", "EngineNo", "ModelCode", "SpecDescription", "ColorExtCode", "ColorExtNameVN", "ContractNo", "ProductionMonth", "PackingListNo", "DeclarationNo", "OpenDate", "ShippingDateStart", "ShippingDateEnd", "PortCode", "StoreDate", "StorageCodeCurrent", "CQStartDate", "CQEndDate", "CustomsClearanceDate", "CODate", "WorkOrderNo" },
                rows.Select((x, i) => new object?[] { i + 1, x.CarId, x.VIN, x.EngineNo, x.ModelCode, x.SpecDescription, x.ColorExtCode, x.ColorExtNameVN, x.ContractNo, x.ProductionMonth, x.PackingListNo, x.DeclarationNo, x.OpenDate, x.ShippingDateStart, x.ShippingDateEnd, x.PortCode, x.StoreDate, x.StorageCodeCurrent, x.CQStartDate, x.CQEndDate, x.CustomsClearanceDate, x.CODate, x.WorkOrderNo }));
        });

        // =====================================================================
        // 12. FrmRptMaster — RptMaster (8 phân hệ theo tháng)
        // =====================================================================
        static async Task<(IResult? err, List<string> months, Dictionary<string, List<RptMasterMatrixRow>> sections)> RunRptMasterAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? monthFrom, string? monthTo,
            string? isBanLe, string? isTonKhoDaiLy, string? isBanBuonHTC, string? isTonKhoHTC,
            string? isNhapHang, string? isShipping, string? isSanXuat, string? isPI,
            string? checkWH, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, new List<string>(), new Dictionary<string, List<RptMasterMatrixRow>>());

            var mFrom = TryParseMonth(monthFrom, out var mf) ? mf : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-2);
            var mTo = TryParseMonth(monthTo, out var mt) ? mt : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            if (mFrom > mTo)
                return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Tháng bắt đầu phải nhỏ hơn hoặc bằng tháng kết thúc." }), new List<string>(), new Dictionary<string, List<RptMasterMatrixRow>>());

            var months = EnumerateMonths(mFrom, mTo);
            var fDt = mFrom;
            var tDt = mTo.AddMonths(1).AddTicks(-1);

            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}".ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First().Color_En_Combined ?? g.First().ColorExtNameVN ?? g.Key);

            var vins = await db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == t.OrgId).ToListAsync();
            var vinByCarId = vins.Where(v => !string.IsNullOrEmpty(v.CarId)).GroupBy(v => v.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var vinByVin = vins.GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            List<RptMasterMatrixRow> BuildMatrix(IEnumerable<(string model, string spec, string color, string ym, int qty)> points)
            {
                return points
                    .GroupBy(p => (p.model, p.spec, p.color))
                    .OrderBy(gr => gr.Key.model).ThenBy(gr => gr.Key.spec).ThenBy(gr => gr.Key.color)
                    .Select(gr =>
                    {
                        var byMonth = new Dictionary<string, int>();
                        foreach (var ym in months) byMonth[ym] = 0;
                        foreach (var p in gr) if (byMonth.ContainsKey(p.ym)) byMonth[p.ym] += p.qty;
                        return new RptMasterMatrixRow
                        {
                            ModelCode = gr.Key.model,
                            ModelName = models.GetValueOrDefault(gr.Key.model, gr.Key.model),
                            SpecCode = gr.Key.spec,
                            SpecDescription = specs.GetValueOrDefault(gr.Key.spec, gr.Key.spec),
                            ColorCode = gr.Key.color,
                            ColorName = colors.GetValueOrDefault($"{gr.Key.model}|{gr.Key.color}".ToUpperInvariant(), gr.Key.color),
                            MonthlyQty = byMonth,
                            Total = byMonth.Values.Sum()
                        };
                    }).ToList();
            }

            bool On(string? flag) => string.IsNullOrWhiteSpace(flag) || flag == "1" || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
            var sections = new Dictionary<string, List<RptMasterMatrixRow>>();

            if (On(isBanLe))
            {
                var deals = await db.DealerDeals.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer == null && d.FlagInitDeal == "0").ToDictionaryAsync(d => d.Id);
                var dtls = await db.DealerDealDetails.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DealNoPrevious != null).ToListAsync();
                var pts = new List<(string, string, string, string, int)>();
                foreach (var dl in dtls)
                {
                    if (!deals.TryGetValue(dl.DealId, out var hdr)) continue;
                    var dt = dl.DeliveryDate ?? hdr.DealDate;
                    if (dt < fDt || dt > tDt) continue;
                    var car = vinByCarId.GetValueOrDefault(dl.CarId) ?? (!string.IsNullOrEmpty(dl.VIN) ? vinByVin.GetValueOrDefault(dl.VIN!) : null);
                    pts.Add((car?.ModelCode ?? "ACCENT", car?.ActualSpec ?? car?.SpecCode ?? "ACC-AT", car?.ColorCode ?? "W", dt.ToString("yyyy-MM", CultureInfo.InvariantCulture), 1));
                }
                sections["BanLe"] = BuildMatrix(pts);
            }

            if (On(isBanBuonHTC))
            {
                var doCars = await db.DeliveryOrderCars.AsNoTracking()
                    .Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F") && d.DeliveryOutDate != null && d.DeliveryOutDate >= fDt && d.DeliveryOutDate <= tDt)
                    .ToListAsync();
                var pts = doCars.Select(d =>
                {
                    var car = (!string.IsNullOrEmpty(d.CarId) ? vinByCarId.GetValueOrDefault(d.CarId!) : null) ?? vinByVin.GetValueOrDefault(d.Vin);
                    return (d.ModelCode ?? car?.ModelCode ?? "ACCENT", car?.ActualSpec ?? car?.SpecCode ?? "ACC-AT", d.ColorCode ?? car?.ColorCode ?? "W", d.DeliveryOutDate!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture), 1);
                });
                sections["BanBuonHTC"] = BuildMatrix(pts);
            }

            if (On(isTonKhoDaiLy))
            {
                var pts = new List<(string, string, string, string, int)>();
                foreach (var ym in months)
                {
                    var mEnd = DateTime.ParseExact(ym + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).AddTicks(-1);
                    foreach (var v in vins.Where(x => x.SellStatus != "F" && x.StoreDate != null && x.StoreDate <= mEnd))
                        pts.Add((v.ModelCode ?? "ACCENT", v.ActualSpec ?? v.SpecCode ?? "ACC-AT", v.ColorCode ?? "W", ym, 1));
                }
                sections["TonKhoDaiLy"] = BuildMatrix(pts);
            }

            if (On(isTonKhoHTC))
            {
                var pts = new List<(string, string, string, string, int)>();
                foreach (var ym in months)
                {
                    var mEnd = DateTime.ParseExact(ym + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).AddTicks(-1);
                    foreach (var v in vins.Where(x => x.StoreDate != null && x.StoreDate <= mEnd && x.FlagCarDeliveryOrder != "1"))
                        pts.Add((v.ModelCode ?? "ACCENT", v.ActualSpec ?? v.SpecCode ?? "ACC-AT", v.ColorCode ?? "W", ym, 1));
                }
                sections["TonKhoHTC"] = BuildMatrix(pts);
            }

            if (On(isNhapHang))
            {
                var pts = vins.Where(v => v.StoreDate != null && v.StoreDate >= fDt && v.StoreDate <= tDt)
                    .Select(v => (v.ModelCode ?? "ACCENT", v.ActualSpec ?? v.SpecCode ?? "ACC-AT", v.ColorCode ?? "W", v.StoreDate!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture), 1));
                sections["NhapHang"] = BuildMatrix(pts);
            }

            if (On(isShipping))
            {
                var pls = (await db.PackingLists.AsNoTracking().Where(p => p.OrgId == t.OrgId && p.ShippingDateStart >= fDt && p.ShippingDateStart <= tDt).ToListAsync())
                    .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var pts = vins.Where(v => !string.IsNullOrEmpty(v.PackingListNo) && pls.ContainsKey(v.PackingListNo!))
                    .Select(v => (v.ModelCode ?? "ACCENT", v.ActualSpec ?? v.SpecCode ?? "ACC-AT", v.ColorCode ?? "W", pls[v.PackingListNo!].ShippingDateStart.ToString("yyyy-MM", CultureInfo.InvariantCulture), 1));
                sections["Shipping"] = BuildMatrix(pts);
            }

            if (On(isPI))
            {
                var pis = (await db.OrdPerformanceInvoices.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                    .GroupBy(p => p.RefNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var piDtls = await db.OrdPerformanceInvoiceDetails.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
                var pts = new List<(string, string, string, string, int)>();
                foreach (var d in piDtls)
                {
                    if (!pis.TryGetValue(d.RefNo, out var hdr)) continue;
                    var pm = (hdr.ProductionMonth ?? hdr.OrderMonth ?? "").Trim();
                    var ym = pm.Length >= 7 ? pm[..7] : hdr.CreatedDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    if (!months.Contains(ym)) continue;
                    pts.Add((d.ModelCode ?? hdr.ModelCode ?? "ACCENT", d.SpecCode ?? "ACC-AT", d.ColorCode ?? "W", ym, (int)(d.Quantity ?? 1m)));
                }
                sections["PI"] = BuildMatrix(pts);
            }

            if (On(isSanXuat))
            {
                var pts = new List<(string, string, string, string, int)>();
                var isPg = db.Database.IsNpgsql();
                var mnfTbl = isPg ? "public.\"MnfPlMnfPlans\"" : "\"MnfPlMnfPlans\"";
                var conn = db.Database.GetDbConnection();
                var shouldClose = conn.State != ConnectionState.Open;
                if (shouldClose) await conn.OpenAsync();
                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = string.Concat("SELECT \"ModelCode\", \"SpecCode\", \"ColorCode\", \"MnfPlMonth\", \"QtyMnf\" FROM ", mnfTbl, " WHERE \"OrgId\" = @orgId");
                    AddParam(cmd, "@orgId", isPg ? (object)t.OrgId : t.OrgId.ToString());
                    using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        var ym = SqlStr(r, 3);
                        if (months.Contains(ym))
                            pts.Add((SqlStr(r, 0), SqlStr(r, 1), SqlStr(r, 2), ym, SqlInt(r, 4)));
                    }
                }
                finally
                {
                    if (shouldClose) await conn.CloseAsync();
                }
                sections["SanXuat"] = BuildMatrix(pts);
            }

            return (null, months, sections);
        }

        g.MapGet("/rpt-master", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? monthFrom, string? monthTo,
            string? isBanLe, string? isTonKhoDaiLy, string? isBanBuonHTC, string? isTonKhoHTC,
            string? isNhapHang, string? isShipping, string? isSanXuat, string? isPI,
            string? checkWH, string? userDealerCode) =>
        {
            var (err, months, sections) = await RunRptMasterAsync(db, t, user, monthFrom, monthTo,
                isBanLe, isTonKhoDaiLy, isBanBuonHTC, isTonKhoHTC, isNhapHang, isShipping, isSanXuat, isPI, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = "RptMaster / _BanLe / _BanBuonHTC / _TonKhoHTC / _SanXuat (BizHTC.Report.cs:17642)",
                errorCode = "ErrHTC.RptMaster",
                months,
                sections
            });
        });

        g.MapGet("/rpt-master/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? monthFrom, string? monthTo,
            string? isBanLe, string? isTonKhoDaiLy, string? isBanBuonHTC, string? isTonKhoHTC,
            string? isNhapHang, string? isShipping, string? isSanXuat, string? isPI,
            string? section, string? checkWH, string? userDealerCode) =>
        {
            var (err, months, sections) = await RunRptMasterAsync(db, t, user, monthFrom, monthTo,
                isBanLe, isTonKhoDaiLy, isBanBuonHTC, isTonKhoHTC, isNhapHang, isShipping, isSanXuat, isPI, checkWH, userDealerCode);
            if (err != null) return err;

            var headers = new[] { "Section", "ModelCode", "ModelName", "SpecCode", "SpecDescription", "ColorCode", "ColorName" }
                .Concat(months).Concat(new[] { "Total" }).ToArray();
            var csvRows = new List<object?[]>();
            foreach (var kv in sections)
            {
                if (!string.IsNullOrWhiteSpace(section) && !string.Equals(section, "all", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(kv.Key, section.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var r in kv.Value)
                {
                    csvRows.Add(new object?[] { kv.Key, r.ModelCode, r.ModelName, r.SpecCode, r.SpecDescription, r.ColorCode, r.ColorName }
                        .Concat(months.Select(m => (object?)r.MonthlyQty.GetValueOrDefault(m, 0)))
                        .Concat(new object?[] { r.Total })
                        .ToArray());
                }
            }
            return CsvResult("Bao_cao_Master.csv", headers, csvRows);
        });

        // =====================================================================
        // 13. FrmRptMasterData — Rpt_MasterData / Rpt_MasterData_WH
        // =====================================================================
        g.MapGet("/rpt-master-data/lookups", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, null, "ErrHTC") is { } denied)
                return denied;

            var dq = db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public");
            if (!isHtc) dq = dq.Where(d => d.DealerCode == effUserDealer);
            var dealers = await dq.OrderBy(d => d.DealerCode).Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();

            var areas = await db.Areas.AsNoTracking()
                .Where(a => a.OrgId == t.OrgId && a.Level == 2)
                .OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName })
                .ToListAsync();

            var zones = await db.MstZones.AsNoTracking()
                .Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .OrderBy(z => z.ZoneCode)
                .Select(z => new { z.ZoneCode, z.ZoneName })
                .ToListAsync();

            return Results.Ok(new { isHtc, effUserDealer, dealers, areas, zones });
        });

        static async Task<(IResult? err, string errCode, List<RptMasterDataRow> rows)> RunRptMasterDataAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? zoneCode, string? monthFrom, string? monthTo, string? rptType, string? checkWH, string? userDealerCode)
        {
            await EnsureSchemaAsync(db, t.OrgId);
            var isWh = CheckWhFlag(checkWH);
            // Nguồn zTemp.Report.cs:7350 & Biz.HTC.WH.cs:167489 dùng chuỗi literal "Rpt_MasterData" / "Rpt_MasterData_WH"
            var errCode = isWh ? "Rpt_MasterData_WH" : "Rpt_MasterData";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, errCode, new List<RptMasterDataRow>());

            var mFromStr = TryParseMonth(monthFrom, out var mf) ? mf.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";
            var mToStr = TryParseMonth(monthTo, out var mt) ? mt.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";
            if (!string.IsNullOrEmpty(mFromStr) && !string.IsNullOrEmpty(mToStr) && string.CompareOrdinal(mFromStr, mToStr) > 0)
                return (Results.BadRequest(new { error = errCode, message = "Tháng bắt đầu phải nhỏ hơn hoặc bằng tháng kết thúc." }), errCode, new List<RptMasterDataRow>());

            var targetDealer = !isHtc ? effUserDealer : Clean(dealerCode);
            var targetArea = isHtc ? Clean(areaCode) : null;
            var targetZone = isHtc ? Clean(zoneCode) : null;

            var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dealerZones = (await db.DealerZones.AsNoTracking().Where(dz => dz.OrgId == t.OrgId && dz.FlagActive == "1").ToListAsync())
                .GroupBy(dz => dz.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ZoneCode, StringComparer.OrdinalIgnoreCase);
            var mstZones = (await db.MstZones.AsNoTracking().Where(z => z.OrgId == t.OrgId).ToListAsync())
                .GroupBy(z => z.ZoneCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ZoneName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var provs = (await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.AsNoTracking().Where(a => a.OrgId == t.OrgId).ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorExtCode}".ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First().ColorExtNameVN ?? g.Key);

            string? ResolveLevel2Area(string? dc)
            {
                if (string.IsNullOrEmpty(dc) || !dealers.TryGetValue(dc, out var dlr)) return null;
                if (string.IsNullOrEmpty(dlr.ProvinceCode) || !provs.TryGetValue(dlr.ProvinceCode, out var pv)) return null;
                if (string.IsNullOrEmpty(pv.AreaCode) || !areas.TryGetValue(pv.AreaCode, out var ar)) return null;
                return ar.Level == 3 ? ar.AreaRootCode : (ar.Level == 2 ? ar.AreaCode : null);
            }

            var rawRows = new List<(string rt, string dc, string mc, string sc, string cc, string ym, decimal qty)>();
            var isPg = db.Database.IsNpgsql();
            var mdTbl = isPg ? "public.\"RptMasterDataByDealers\"" : "\"RptMasterDataByDealers\"";
            var conn = db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"SELECT ""RptType"", ""DealerCode"", ""ModelCode"", ""SpecCode"", ""ColorExtCode"", ""RptMonth"", ""Qty""
                                     FROM {mdTbl} WHERE ""OrgId"" = @orgId";
                AddParam(cmd, "@orgId", isPg ? (object)t.OrgId : t.OrgId.ToString());
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var dc = SqlStr(r, 1);
                    var ym = SqlStr(r, 5);
                    if (!string.IsNullOrEmpty(targetDealer) && !string.Equals(dc, targetDealer, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(targetArea) && !string.Equals(ResolveLevel2Area(dc), targetArea, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(targetZone) && !string.Equals(dealerZones.GetValueOrDefault(dc, ""), targetZone, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(mFromStr) && string.CompareOrdinal(ym, mFromStr) < 0) continue;
                    if (!string.IsNullOrEmpty(mToStr) && string.CompareOrdinal(ym, mToStr) > 0) continue;
                    rawRows.Add((SqlStr(r, 0), dc, SqlStr(r, 2), SqlStr(r, 3), SqlStr(r, 4), ym, SqlDec(r, 6)));
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            // UNION ALL TONKHOHTCDAILY = Sum(TONKHOHTC + TONKHODAILY) đúng 1:1 Biz.HTC.WH.cs:167391-167422
            var combinedStock = rawRows
                .Where(x => x.rt is "TONKHOHTC" or "TONKHODAILY")
                .GroupBy(x => (x.dc, x.mc, x.sc, x.cc, x.ym))
                .Select(gr => (rt: "TONKHOHTCDAILY", dc: gr.Key.dc, mc: gr.Key.mc, sc: gr.Key.sc, cc: gr.Key.cc, ym: gr.Key.ym, qty: gr.Sum(x => x.qty)))
                .ToList();

            var allRows = rawRows.Concat(combinedStock)
                .Where(x => string.IsNullOrWhiteSpace(rptType)
                    || string.Equals(x.rt, rptType.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(TranslateRptMasterDataType(x.rt), rptType.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(x =>
                {
                    var zc = dealerZones.GetValueOrDefault(x.dc, "");
                    var zn = string.IsNullOrEmpty(zc) ? "" : mstZones.GetValueOrDefault(zc, zc);
                    return new RptMasterDataRow
                    {
                        RptTypeCode = x.rt,
                        RptType = TranslateRptMasterDataType(x.rt),
                        DealerCode = x.dc,
                        DealerName = dealers.TryGetValue(x.dc, out var dlr) ? dlr.DealerName : x.dc,
                        DealerArea = ComputeAreaFromDealer(x.dc),
                        ZoneCode = zc,
                        ZoneName = zn,
                        ModelCode = x.mc,
                        ModelName = models.GetValueOrDefault(x.mc, x.mc),
                        SpecCode = x.sc,
                        SpecDescription = specs.GetValueOrDefault(x.sc, x.sc),
                        ColorExtCode = x.cc,
                        ColorExtNameVN = colors.GetValueOrDefault($"{x.mc}|{x.cc}".ToUpperInvariant(), x.cc),
                        RptMonth = x.ym,
                        Qty = x.qty
                    };
                })
                .OrderBy(x => x.RptType).ThenBy(x => x.RptMonth).ThenBy(x => x.DealerCode).ThenBy(x => x.ModelCode)
                .ToList();

            return (null, errCode, allRows);
        }

        g.MapGet("/rpt-master-data", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? zoneCode, string? monthFrom, string? monthTo, string? rptType, string? checkWH, string? userDealerCode) =>
        {
            var (err, errCode, rows) = await RunRptMasterDataAsync(db, t, user, dealerCode, areaCode, zoneCode, monthFrom, monthTo, rptType, checkWH, userDealerCode);
            if (err != null) return err;
            return Results.Ok(new
            {
                source = CheckWhFlag(checkWH) ? "Rpt_MasterData_WH (Biz.HTC.WH.cs:167275)" : "Rpt_MasterData (zTemp.Report.cs:7329)",
                errorCode = errCode,
                totalQty = rows.Sum(x => x.Qty),
                count = rows.Count,
                items = rows
            });
        });

        g.MapGet("/rpt-master-data/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? zoneCode, string? monthFrom, string? monthTo, string? rptType, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunRptMasterDataAsync(db, t, user, dealerCode, areaCode, zoneCode, monthFrom, monthTo, rptType, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("Bao_cao_Pivot_tong_hop_hang_hoa.csv",
                new[] { "STT", "RptType", "DealerArea", "ZoneCode", "ZoneName", "DealerCode", "DealerName", "ModelCode", "ModelName", "SpecCode", "SpecDescription", "ColorExtCode", "ColorExtNameVN", "RptMonth", "Qty" },
                rows.Select((x, i) => new object?[] { i + 1, x.RptType, x.DealerArea, x.ZoneCode, x.ZoneName, x.DealerCode, x.DealerName, x.ModelCode, x.ModelName, x.SpecCode, x.SpecDescription, x.ColorExtCode, x.ColorExtNameVN, x.RptMonth, x.Qty }));
        });
    }

    // =========================================================================
    // DTOs & VIEW MODELS
    // =========================================================================
    public sealed record SalesExpectedTargetDeleteDto(string? RptSaleExpTgNo, string? UserDealerCode);
    public sealed record SalesExpectedTargetCalcDto(int YearRpt, decimal TotalSaleAmount, string? UserDealerCode);
    public sealed record SalesExpectedTargetSaveDto(string? RptSaleExpTgNo, int YearRpt, decimal TotalSaleAmount, List<ExpectedTargetSpecRow> Specs, string? UserDealerCode);
    public sealed record OrderPlanHtmvLineSaveDto(string SpecCode, string? ModelCode, decimal QtySalesOrderPlan, decimal QtySalesOrder, decimal QtyHTMVApp);
    public sealed record OrderPlanHtmvDetailSaveDto(string OrderPlanNo, List<OrderPlanHtmvLineSaveDto> Lines, string? UserDealerCode);

    public class ExpectedTargetDtlRow
    {
        public string AreaRootCode { get; set; } = "";
        public string AreaRootName { get; set; } = "";
        public decimal TongSLXeDLBanRa_YM3 { get; set; }
        public decimal TongSLXeDLBanRaTaiTinh_YM3 { get; set; }
        public decimal TongSLKHMuaXeTaiTinh_YM3 { get; set; }
        public decimal TyTrongSoCaNuoc_YM3 { get; set; }
        public decimal TLKhaiThacDLSanLuongTaiTinh_YM3 { get; set; }
        public decimal TongSLXeDLBanRa_YM2 { get; set; }
        public decimal TongSLXeDLBanRaTaiTinh_YM2 { get; set; }
        public decimal TongSLKHMuaXeTaiTinh_YM2 { get; set; }
        public decimal TyTrongSoCaNuoc_YM2 { get; set; }
        public decimal TLKhaiThacDLSanLuongTaiTinh_YM2 { get; set; }
        public decimal TongSLXeDLBanRa_YM1 { get; set; }
        public decimal TongSLXeDLBanRaTaiTinh_YM1 { get; set; }
        public decimal TongSLKHMuaXeTaiTinh_YM1 { get; set; }
        public decimal TyTrongSoCaNuoc_YM1 { get; set; }
        public decimal TLKhaiThacDLSanLuongTaiTinh_YM1 { get; set; }
        public decimal TrungBinhTyTrongSoCaNuoc { get; set; }
        public decimal DungLuongTTTheoMucTieu { get; set; }
        public decimal MaxTLSLXeTongXeTaiTinh { get; set; }
        public decimal TBTLSLXeTongXeTaiTinh { get; set; }
        public decimal TLKhaiThacSanLuongInit { get; set; }
        public decimal TLKhaiThacSanLuongActual { get; set; }
        public decimal CTKVDLTheoDMS { get; set; }
        public decimal SoLuongXe_YM3 { get; set; }
        public decimal ThiPhan_YM3 { get; set; }
        public decimal TongDungLuongThiTruong_YM3 { get; set; }
        public decimal TTDongGopDSTheoTinh_YM3 { get; set; }
        public decimal SoLuongXe_YM2 { get; set; }
        public decimal ThiPhan_YM2 { get; set; }
        public decimal TongDungLuongThiTruong_YM2 { get; set; }
        public decimal TTDongGopDSTheoTinh_YM2 { get; set; }
        public decimal SoLuongXe_YM1 { get; set; }
        public decimal ThiPhan_YM1 { get; set; }
        public decimal TongDungLuongThiTruong_YM1 { get; set; }
        public decimal TTDongGopDSTheoTinh_YM1 { get; set; }
        public decimal MucTieuThiPhanInit_YN { get; set; }
        public decimal MucTieuThiPhanActual_YN { get; set; }
        public decimal TTDongGop_YN { get; set; }
        public decimal ThiPhan_YN_YM1 { get; set; }
        public decimal DungLuongThiTruong_YN { get; set; }
        public decimal SanLuongXeTaiTinh_YN { get; set; }
        public decimal CTKVTinhToan { get; set; }
        public decimal CTDLDangKy_YN { get; set; }
        public decimal BinhQuanPA { get; set; }
        public decimal DeXuatCTKV { get; set; }
    }

    public sealed class ExpectedTargetSpecRow : ExpectedTargetDtlRow
    {
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string ProvinceCode { get; set; } = "";
        public string ProvinceName { get; set; } = "";
        public string FirstDeal { get; set; } = "";
    }

    private sealed class OrderPlanListRow
    {
        public string OrderPlanNo { get; set; } = "";
        public string FlagIsMonth { get; set; } = "";
        public string ReportTypeName { get; set; } = "";
        public string PeriodDateRaw { get; set; } = "";
        public string PeriodDisplay { get; set; } = "";
        public string CreatedDate { get; set; } = "";
        public string CreatedBy { get; set; } = "";
        public string UpdateDTime { get; set; } = "";
        public int SpecCount { get; set; }
    }

    private sealed class OrderPlanDetailViewRow
    {
        public string ModelCode { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public decimal QtyBOApp { get; set; }
        public decimal QtySalesOrderP { get; set; }
        public decimal Total { get; set; }
        public decimal QtyStock { get; set; }
        public decimal QtyBOHTMV { get; set; }
        public decimal Tong { get; set; }
        public decimal TonDHSauN1 { get; set; }
        public decimal QtyStockDealer { get; set; }
        public decimal QtySalesOrderPlan { get; set; }
        public decimal QtySalesOrder { get; set; }
        public decimal QtyHTMVApp { get; set; }
        public decimal TonDHSauN { get; set; }
    }

    private sealed class BcthMatrixRow
    {
        public int Stt { get; set; }
        public string ChiSo { get; set; } = "";
        public string ChiSoText { get; set; } = "";
        public Dictionary<string, decimal> Values { get; set; } = new();
        public decimal Summary { get; set; }
    }

    private sealed class PivotDuKienCoLxxRow
    {
        public string DealerCode { get; set; } = "";
        public string MDDealerName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string MCSSpecDescription { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string MCCColorExtNameVN { get; set; } = "";
        public string CarId { get; set; } = "";
        public string VIN { get; set; } = "";
        public string CDOEXPECTEDDATEDF { get; set; } = "";
        public string CDOEXPECTEDDATEPM { get; set; } = "";
        public string EffectiveExpectedDate { get; set; } = "";
        public decimal UnitPriceActual { get; set; }
        public decimal PMGDGuaranteeValue { get; set; }
        public decimal PMPDAmountTotal_Guarantee { get; set; }
        public decimal PMPDAmountTotal_Deposit { get; set; }
        public decimal DutyCompletedAmount { get; set; }
        public decimal DutyCompletedAmount_AF { get; set; }
        public decimal GRT_PERCENT { get; set; }
        public decimal GRT_PAYMENT_LEFT { get; set; }
        public decimal PAYMENT_DEPOSIT_PERCENT { get; set; }
        public decimal DUTYCOMPLETED_PERCENT { get; set; }
        public decimal DUTYCOMPLETED_PERCENT_AF { get; set; }
        public int MYTOTAL { get; set; }
    }

    private sealed class PivotKhsxRow
    {
        public string ShopCCCode { get; set; } = "";
        public int ShopCCCodeIdx { get; set; }
        public string LotNo { get; set; } = "";
        public int LotIdx { get; set; }
        public string LineCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string VinColorVnCombined { get; set; } = "";
        public string Date { get; set; } = "";
        public int QtyPlan { get; set; }
    }

    private sealed class PivotMnfSummaryRow
    {
        public string LotNo { get; set; } = "";
        public string ShopCCCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string ColorExtNameVN { get; set; } = "";
        public string EffDate { get; set; } = "";
        public int QtyPlan { get; set; }
        public int QtyMnf { get; set; }
    }

    private sealed class PivotMoiRow
    {
        public string CCDealerCode { get; set; } = "";
        public string CCDealerName { get; set; } = "";
        public string AreaNameDealer { get; set; } = "";
        public string HTCStaffInCharge { get; set; } = "";
        public string CarId { get; set; } = "";
        public string VIN { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string MCSSpecDescription { get; set; } = "";
        public string CVColorExtCode { get; set; } = "";
        public string CVColorExtNameVN { get; set; } = "";
        public string CVColorIntCode { get; set; } = "";
        public string CVColorIntNameVN { get; set; } = "";
        public string OSOSOCode { get; set; } = "";
        public string OSODApprovedDate { get; set; } = "";
        public string OSODApprovedMonth { get; set; } = "";
        public string DosorOrderMonth { get; set; } = "";
        public string StatusChungCode { get; set; } = "";
        public string StatusChung { get; set; } = "";
        public string TransDeliveryRangeType { get; set; } = "";
        public string DutyCompletedPercentRange { get; set; } = "";
        public string DutyDaysDeliveryEndDateRange { get; set; } = "";
        public decimal UnitPriceActual { get; set; }
        public decimal PMGDGuaranteeValue { get; set; }
        public decimal GrtPercent { get; set; }
        public decimal PaymentDepositPercent { get; set; }
        public string CDODDeliveryOutDate { get; set; } = "";
        public string CDODDeliveryEndDate { get; set; } = "";
        public string CVProdtMonth { get; set; } = "";
        public string CVProdtYear { get; set; } = "";
        public string ProductionYearActual { get; set; } = "";
        public string COYear { get; set; } = "";
        public string CustomsClearanceDate { get; set; } = "";
        public string CCFlagMapVIN { get; set; } = "";
        public string CCFlagCarDeliveryOrder { get; set; } = "";
        public int Total { get; set; }
    }

    private sealed class PivotSalesPolicyRow
    {
        public string VIN { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string AreaCodeDealer { get; set; } = "";
        public string HTCStaffInCharge { get; set; } = "";
        public string SPSRCode { get; set; } = "";
        public string SPNo { get; set; } = "";
        public string SPSRType { get; set; } = "";
        public string Remark { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public decimal AmountSupport { get; set; }
        public decimal SSRAmountSupport { get; set; }
        public string DateSupport { get; set; } = "";
        public string GrtClaimNo { get; set; } = "";
        public string HTCInvoiceNo { get; set; } = "";
        public string HTCInvoiceDate { get; set; } = "";
        public string DealDate { get; set; } = "";
        public string DateFullStatus { get; set; } = "";
        public string DeliveryOutDate { get; set; } = "";
        public string PRDiscountNo { get; set; } = "";
        public string Appr2Date { get; set; } = "";
        public string ProductionMonth { get; set; } = "";
        public string SMName { get; set; } = "";
        public string HTCDatePayment { get; set; } = "";
        public int Total { get; set; }
    }

    private sealed class PivotXnkRow
    {
        public string CarId { get; set; } = "";
        public string VIN { get; set; } = "";
        public string EngineNo { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorExtCode { get; set; } = "";
        public string ColorExtNameVN { get; set; } = "";
        public string ColorIntCode { get; set; } = "";
        public string ColorIntName { get; set; } = "";
        public string ContractNo { get; set; } = "";
        public string ProductionMonth { get; set; } = "";
        public string PackingListNo { get; set; } = "";
        public string DeclarationNo { get; set; } = "";
        public string OpenDate { get; set; } = "";
        public string ShippingDateStart { get; set; } = "";
        public string ShippingDateEnd { get; set; } = "";
        public string PortCode { get; set; } = "";
        public string StoreDate { get; set; } = "";
        public string StorageCodeInit { get; set; } = "";
        public string StorageCodeCurrent { get; set; } = "";
        public string CQExpectedDate { get; set; } = "";
        public string CQStartDate { get; set; } = "";
        public string CQEndDate { get; set; } = "";
        public string CustomsClearanceDate { get; set; } = "";
        public string CODate { get; set; } = "";
        public string WorkOrderNo { get; set; } = "";
        public int Total { get; set; }
    }

    private sealed class RptMasterMatrixRow
    {
        public string ModelCode { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string ColorName { get; set; } = "";
        public Dictionary<string, int> MonthlyQty { get; set; } = new();
        public int Total { get; set; }
    }

    private sealed class RptMasterDataRow
    {
        public string RptTypeCode { get; set; } = "";
        public string RptType { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string DealerArea { get; set; } = "";
        public string ZoneCode { get; set; } = "";
        public string ZoneName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorExtCode { get; set; } = "";
        public string ColorExtNameVN { get; set; } = "";
        public string RptMonth { get; set; } = "";
        public decimal Qty { get; set; }
    }
}
