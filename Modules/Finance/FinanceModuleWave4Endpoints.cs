using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Bảo lãnh / Thanh toán / Đòi nợ BL / Hóa đơn GTGT — Wave 4 (12 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent gọi qua FinanceModuleEndpoints.EnsureSchemaAsync), guards mã lỗi gốc (ErrHTC.*),
/// dealer/HTC scoping, transaction + rollback + ChangeTracker.Clear(), và partial PUT anti-wipe được cô lập hoàn toàn trong file này.
/// 0 dòng sửa trong Program.cs.
/// </summary>
public static class FinanceModuleWave4Endpoints
{
    private const int WARNING_PERIOD_DAYS = 3; // TConst.HTCConst.WarningPeriod
    private const int MIN_LENGTH_CODE = 5;     // TConst.HTCConst.MinLengthCode

    private static readonly HashSet<string> ValidPaymentTypes = new(StringComparer.Ordinal) { "PMT", "PMC", "PMA" };
    private static readonly HashSet<string> ValidFlagisHTC = new(StringComparer.Ordinal) { "1", "2" };
    private static readonly HashSet<string> ValidGrtClaimTypes = new(StringComparer.Ordinal) { "DN", "YC" };
    private static readonly HashSet<string> ValidFlags = new(StringComparer.Ordinal) { "0", "1" };

    // Chuyển tiếp dùng chung helper từ FinanceModuleEndpoints (tránh trùng lặp code)
    private static Task EnsureSchemaAsync(AppDbContext db) => FinanceModuleEndpoints.EnsureSchemaAsync(db);
    private static Task<DbConnection> OpenConnAsync(AppDbContext db) => FinanceModuleEndpoints.OpenConnAsync(db);
    private static Task<int> ExecAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms) => FinanceModuleEndpoints.ExecAsync(conn, sql, prms);
    private static Task<int> ExecTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms) => FinanceModuleEndpoints.ExecTxAsync(conn, tx, sql, prms);
    private static Task<List<Dictionary<string, object?>>> QueryRowsAsync(DbConnection conn, string sql, List<(string Name, object? Value)> prms) => FinanceModuleEndpoints.QueryRowsAsync(conn, sql, prms);
    private static Task<Dictionary<string, object?>?> QuerySingleAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms) => FinanceModuleEndpoints.QuerySingleAsync(conn, sql, prms);
    private static Task<List<Dictionary<string, object?>>> QueryRowsTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms) => FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, sql, prms);
    private static Task<Dictionary<string, object?>?> QuerySingleTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms) => FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx, sql, prms);
    private static string LikePattern(string input) => FinanceModuleEndpoints.LikePattern(input);
    private static string S(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.S(row, key);
    private static decimal D(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.D(row, key);
    private static string GetUser(ClaimsPrincipal user) => FinanceModuleEndpoints.GetUser(user);
    private static string NowStr() => FinanceModuleEndpoints.NowStr();
    private static IResult Err(int status, string errorCode, string message) => FinanceModuleEndpoints.Err(status, errorCode, message);

    private static int I(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static bool TryParseDate(string? raw, out DateTime dt)
        => DateTime.TryParse((raw ?? "").Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);

    // =========================================================================
    // Helpers: Phân quyền Đại lý / HTC Direct & Redact dữ liệu nhạy cảm
    // =========================================================================
    private static string? GetClaimDealerCode(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue("dealer_code") ?? user.FindFirstValue("DealerCode");
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static bool IsHtcDirectUser(ClaimsPrincipal user)
    {
        var flagDirect = user.FindFirstValue("flag_direct") ?? user.FindFirstValue("FlagDirect");
        if (string.Equals(flagDirect?.Trim(), "0", StringComparison.Ordinal)) return false;

        var claimDealer = GetClaimDealerCode(user);
        if (!string.IsNullOrWhiteSpace(claimDealer) && !string.Equals(claimDealer, "HTC", StringComparison.OrdinalIgnoreCase))
            return false;

        var roles = user.FindAll("role").Concat(user.FindAll(ClaimTypes.Role))
            .Select(c => c.Value.Trim().ToLowerInvariant()).ToList();
        if (roles.Contains("dealer") && !roles.Contains("admin") && !roles.Contains("htc"))
            return false;

        return true;
    }

    private static string? ResolveDealerScope(ClaimsPrincipal user, string? requestedDealerCode)
    {
        if (!IsHtcDirectUser(user))
        {
            var claimDealer = GetClaimDealerCode(user);
            return !string.IsNullOrWhiteSpace(claimDealer) ? claimDealer : "__NO_DEALER_CLAIM__";
        }
        return string.IsNullOrWhiteSpace(requestedDealerCode) ? null : requestedDealerCode.Trim();
    }

    private static IResult? CheckHTCDirect(ClaimsPrincipal user)
    {
        if (!IsHtcDirectUser(user))
        {
            return Err(403, "ErrHTC.CommonAppData_MstDealerInvalidFlagDirect",
                "Chỉ tài khoản trực thuộc HTC (FlagDirect = '1') mới được phép thực hiện thao tác này.");
        }
        return null;
    }

    private static IResult? CheckDealerAccess(ClaimsPrincipal user, string recordDealerCode)
    {
        if (IsHtcDirectUser(user)) return null;
        var claimDealer = GetClaimDealerCode(user);
        if (string.IsNullOrWhiteSpace(claimDealer) ||
            !string.Equals(claimDealer, (recordDealerCode ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess",
                $"Tài khoản đại lý không có quyền truy cập dữ liệu của đại lý '{recordDealerCode}'.");
        }
        return null;
    }

    private static void RedactSensitive(Dictionary<string, object?> row)
    {
        foreach (var k in new[] { "AccessToken", "AuthCode", "Password", "PasswordEbanking", "Secret", "ClientSecret" })
        {
            if (row.ContainsKey(k) && !string.IsNullOrEmpty(S(row, k)))
                row[k] = "***REDACTED***";
        }
    }

    public static void MapFinanceWave4Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmEditGrtExpiredDate.cs — Sửa ngày hết hạn bảo lãnh
        //    Biz gốc: Pmt_GuaranteeDetail_UpdateDateExpired_Cal (BizHTC.TCFIntergration.cs:2112)
        // =========================================================================
        g.MapGet("/grt-expired-date", async (
            AppDbContext db, ClaimsPrincipal user,
            string? guaranteeNo, string? carId, string? vin, string? dealerCode, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT d.Id, d.GuaranteeNo, d.CarID, d.VIN, d.ModelCode, d.ColorCode, d.SO_Code,
                               d.DateStart, d.DateEnd, d.DateExpired, d.DateWarning,
                               d.GrtValue, d.GrtValueOrg, d.UnitPriceActual, d.GrtPercent,
                               d.GrtDetailStatus, d.FlagGrtExt, d.NumberOfDaysDeferredPayment,
                               g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeStatus, g.TermWarning,
                               d.LogLUDateTime, d.LogLUBy
                        FROM Fin_Pmt_GuaranteeDetail d
                        LEFT JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grtNo ESCAPE '\\'"; prms.Add(("@grtNo", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @car ESCAPE '\\'"; prms.Add(("@car", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND d.GrtDetailStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY d.GuaranteeNo DESC, d.Id ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/grt-expired-date/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditGrtExpiredDateBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null)
                return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateExpired_Input_PmtGuaranteeDetailTblNotFound", "Không có bảng dữ liệu Pmt_GuaranteeDetail đầu vào.");
            if (dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateExpired_Input_PmtGuaranteeDetailTblInvalid", "Danh sách chi tiết cập nhật ngày hết hạn trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var grtNo = (item.GuaranteeNo ?? "").Trim();
                    var carId = (item.CarId ?? "").Trim();
                    if (!TryParseDate(item.DateExpired, out var dtExp))
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateExpired_InvalidDateExpired", $"Ngày hết hạn không hợp lệ cho xe '{carId}'.");

                    var grt = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (grt is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{grtNo}'.");
                    if (S(grt, "GuaranteeStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", $"Bảo lãnh '{grtNo}' không ở trạng thái 'A'.");

                    var dtl = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (dtl is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeDetailNotFound", $"Không tìm thấy xe '{carId}' trong bảo lãnh '{grtNo}'.");
                    if (S(dtl, "GrtDetailStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeDetailStatusNotMatched", $"Chi tiết xe '{carId}' không ở trạng thái 'A'.");

                    // Khớp FrmEditGrtExpiredDate.cs:191-205: nếu DateEnd đã có giá trị thì chặn cập nhật DateExpired
                    if (!string.IsNullOrWhiteSpace(S(dtl, "DateEnd")))
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateExpired_InvalidDateExpired",
                            $"Ngày kết thúc đang có giá trị ({S(dtl, "DateEnd")}). Không thể cập nhật ngày Hết hạn cho xe '{carId}'.");

                    var dateWarning = dtExp.AddDays(-WARNING_PERIOD_DAYS);
                    if (TryParseDate(S(dtl, "DateStart"), out var dtStart))
                    {
                        if (dtStart.Date >= dtExp.Date)
                            return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateExpired_InvalidDateExpired",
                                $"Ngày hết hạn ({dtExp:yyyy-MM-dd}) phải lớn hơn ngày bắt đầu ({dtStart:yyyy-MM-dd}).");
                        var termWarn = I(grt, "TermWarning");
                        var warnInput = dtStart.AddDays(termWarn);
                        if (warnInput < dateWarning) dateWarning = warnInput;
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GuaranteeDetail
                        SET DateExpired = @de, DateWarning = @dw, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@de", dtExp.ToString("yyyy-MM-dd")),
                        ("@dw", dateWarning.ToString("yyyy-MM-dd")),
                        ("@now", now), ("@by", actor), ("@g", grtNo), ("@c", carId));

                    var row = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (row is not null) updated.Add(row);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 2. FrmEditGrtSoNgayTCLC.cs — Sửa số ngày trả chậm LC & Phí phát hành BL
        //    Biz gốc: Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment (BizHTC.TCFIntergration.cs:6303)
        // =========================================================================
        g.MapGet("/grt-tclc", async (
            AppDbContext db, ClaimsPrincipal user,
            string? guaranteeNo, string? bankGuaranteeNo, string? dealerCode, string? guaranteeType, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankName, g.BankGuaranteeNo,
                               g.GuaranteeType, g.GuaranteeStatus, g.NumberOfDaysDeferredPayment, g.Fee,
                               g.DateOpen, g.DateExpired, g.TotalAmount, g.LogLUDateTime, g.LogLUBy,
                               (SELECT COUNT(*) FROM Fin_Pmt_GuaranteeDetail d WHERE d.GuaranteeNo = g.GuaranteeNo) AS CarCount
                        FROM Fin_Pmt_Guarantee g WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND g.GuaranteeNo LIKE @g ESCAPE '\\'"; prms.Add(("@g", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND g.BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeType)) { sql += " AND g.GuaranteeType = @gt"; prms.Add(("@gt", guaranteeType.Trim())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND g.GuaranteeStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY g.GuaranteeNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/grt-tclc/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditGrtTclcBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null)
                return Err(400, "ErrHTC.Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_Input_PmtGuaranteeTblNotFound", "Không có dữ liệu bảng Pmt_Guarantee.");
            if (dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_Input_PmtGuaranteeTblInvalid", "Danh sách cập nhật số ngày trả chậm LC trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var grtNo = (item.GuaranteeNo ?? "").Trim();
                    if (!item.NumberOfDaysDeferredPayment.HasValue && !item.Fee.HasValue)
                        return Err(400, "ErrHTC.Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_Input_PmtGuaranteeTblInvalid",
                            $"Số ngày trả chậm LC và Phí phát hành của '{grtNo}' không được cùng trống.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (cur is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{grtNo}'.");
                    if (S(cur, "GuaranteeStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", $"Bảo lãnh '{grtNo}' phải ở trạng thái 'A'.");

                    var days = item.NumberOfDaysDeferredPayment ?? I(cur, "NumberOfDaysDeferredPayment");
                    var fee = item.Fee ?? D(cur, "Fee");

                    if (days < 0)
                        return Err(400, "ErrHTC.Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_InvalidNumberOfDaysDeferredPayment",
                            "Số ngày trả chậm LC phải >= 0.");
                    if (fee < 0m || fee > 100m)
                        return Err(400, "ErrHTC.Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_InvalidFee",
                            "Phí phát hành bảo lãnh phải trong khoảng [0..100].");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Guarantee
                        SET NumberOfDaysDeferredPayment = @days, Fee = @fee, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g",
                        ("@days", days), ("@fee", fee), ("@now", now), ("@by", actor), ("@g", grtNo));

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GuaranteeDetail
                        SET NumberOfDaysDeferredPayment = @days, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g",
                        ("@days", days), ("@now", now), ("@by", actor), ("@g", grtNo));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (row is not null) updated.Add(row);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 3. FrmEditGrtValue.cs — Cập nhật giá trị bảo lãnh chi tiết & tổng master
        //    Biz gốc: PaymentGuaranteeDetailUpdateMulti_GuaranteeValue (Biz.HTC.WH.My.cs:15458)
        // =========================================================================
        g.MapGet("/grt-value", async (
            AppDbContext db, ClaimsPrincipal user,
            string? guaranteeNo, string? carId, string? vin, string? soCode, string? dealerCode, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT d.Id, d.GuaranteeNo, d.CarID, d.VIN, d.SO_Code, d.ModelCode, d.SpecDescription,
                               d.GrtValue, d.GrtValueOrg, d.UnitPriceActual, d.GrtPercent,
                               d.GrtDetailStatus, g.DealerCode, g.BankCode, g.GuaranteeStatus, g.TotalAmount,
                               d.LogLUDateTime, d.LogLUBy
                        FROM Fin_Pmt_GuaranteeDetail d
                        LEFT JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @g ESCAPE '\\'"; prms.Add(("@g", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @c ESCAPE '\\'"; prms.Add(("@c", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @v ESCAPE '\\'"; prms.Add(("@v", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND d.SO_Code LIKE @so ESCAPE '\\'"; prms.Add(("@so", LikePattern(soCode))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND d.GrtDetailStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY d.GuaranteeNo DESC, d.Id ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/grt-value/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditGrtValueBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdateMulti_GuaranteeValue_Input_PmtGuaranteeDetailTblNotFound",
                    "Không có dữ liệu chi tiết Pmt_GuaranteeDetail đầu vào.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var touchedGrt = new HashSet<string>(StringComparer.Ordinal);
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var grtNo = (item.GuaranteeNo ?? "").Trim();
                    var carId = (item.CarId ?? "").Trim();
                    var newVal = item.GrtValue ?? item.GuaranteeValue;
                    if (!newVal.HasValue || newVal.Value < 0m)
                        return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidGrtValNew", $"Giá trị bảo lãnh mới của '{carId}' không hợp lệ (< 0).");

                    var grt = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (grt is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{grtNo}'.");
                    if (S(grt, "GuaranteeStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", $"Bảo lãnh '{grtNo}' không ở trạng thái 'A'.");

                    var dtl = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (dtl is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeDetailNotFound", $"Không tìm thấy xe '{carId}' trong bảo lãnh '{grtNo}'.");
                    if (S(dtl, "GrtDetailStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeDetailStatusNotMatched", $"Chi tiết xe '{carId}' không ở trạng thái 'A'.");

                    var unitPrice = D(dtl, "UnitPriceActual");
                    if (unitPrice > 0m && newVal.Value > unitPrice)
                        return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidGrtValNew",
                            $"Giá trị bảo lãnh mới ({newVal.Value}) không được vượt quá giá xe thực tế ({unitPrice}).");

                    var pct = unitPrice > 0m ? Math.Round((newVal.Value * 100m) / unitPrice, 8, MidpointRounding.AwayFromZero) : D(dtl, "GrtPercent");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GuaranteeDetail
                        SET GrtValue = @val, GrtPercent = @pct, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@val", newVal.Value), ("@pct", pct), ("@now", now), ("@by", actor), ("@g", grtNo), ("@c", carId));

                    touchedGrt.Add(grtNo);
                    var row = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (row is not null) updated.Add(row);
                }

                // Tính lại TotalAmount trên Fin_Pmt_Guarantee bằng C# (không dùng SumAsync)
                foreach (var grtNo in touchedGrt)
                {
                    var dtlRows = await QueryRowsTxAsync(conn, tx,
                        "SELECT GrtValue, GrtDetailStatus FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g", ("@g", grtNo));
                    var totalAmt = dtlRows.Where(r => S(r, "GrtDetailStatus") != "C").Sum(r => D(r, "GrtValue"));
                    await ExecTxAsync(conn, tx,
                        "UPDATE Fin_Pmt_Guarantee SET TotalAmount = @tot, LogLUDateTime = @now, LogLUBy = @by WHERE GuaranteeNo = @g",
                        ("@tot", totalAmt), ("@now", now), ("@by", actor), ("@g", grtNo));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 4. FrmEditDateRecieveGrtRoot.cs — Cập nhật ngày nhận LC/BL gốc theo BankGuaranteeNo
        //    Biz gốc: PaymentGuarantee_UpdMulti_DateRecieveGrtRoot (Biz.HTC.WH.cs:43156)
        // =========================================================================
        g.MapGet("/grt-date-recieve-root", async (
            AppDbContext db, ClaimsPrincipal user,
            string? bankGuaranteeNo, string? guaranteeNo, string? dealerCode, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT GuaranteeNo, BankGuaranteeNo, DealerCode, BankCode, BankName,
                               GuaranteeType, GuaranteeStatus, DateOpen, DateExpired, DateRecieveGrtRoot,
                               TotalAmount, LogLUDateTime, LogLUBy
                        FROM Fin_Pmt_Guarantee WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND GuaranteeNo LIKE @g ESCAPE '\\'"; prms.Add(("@g", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND GuaranteeStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY GuaranteeNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/grt-date-recieve-root/check-duplicates", async (AppDbContext db, FinEditDateRecieveGrtRootBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var duplicates = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in dto.Items ?? new())
            {
                var bgNo = (item.BankGuaranteeNo ?? "").Trim();
                if (string.IsNullOrEmpty(bgNo)) continue;
                var rows = await QueryRowsAsync(conn,
                    "SELECT GuaranteeNo, BankGuaranteeNo, DealerCode, DateRecieveGrtRoot FROM Fin_Pmt_Guarantee WHERE BankGuaranteeNo = @bg",
                    new List<(string, object?)> { ("@bg", bgNo) });
                if (!seen.Add(bgNo) || rows.Count > 1)
                    duplicates.Add(new { BankGuaranteeNo = bgNo, matchCount = rows.Count, guarantees = rows.Select(r => S(r, "GuaranteeNo")).ToList() });
            }
            return Results.Ok(new { hasDuplicates = duplicates.Count > 0, duplicates });
        });

        g.MapPost("/grt-date-recieve-root/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditDateRecieveGrtRootBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.PaymentGuarantee_UpdMulti_DateRecieveGrtRoot_Input_PmtGuaranteeDetailTblNotFound",
                    "Không có dữ liệu cập nhật ngày nhận bảo lãnh gốc.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var bgNo = (item.BankGuaranteeNo ?? "").Trim();
                    if (string.IsNullOrEmpty(bgNo))
                        return Err(400, "ErrHTC.PaymentGuarantee_UpdMulti_DateRecieveGrtRoot_BankGuaranteeNoExist", "Số bảo lãnh ngân hàng không được trống.");
                    if (!TryParseDate(item.DateRecieveGrtRoot, out var dtRec))
                        return Err(400, "ErrHTC.CommonInvalidTid", $"Ngày nhận LC/BL gốc của số bảo lãnh '{bgNo}' không hợp lệ.");

                    var matches = await QueryRowsTxAsync(conn, tx,
                        "SELECT GuaranteeNo FROM Fin_Pmt_Guarantee WHERE BankGuaranteeNo = @bg", ("@bg", bgNo));
                    if (matches.Count == 0)
                        return Err(404, "ErrHTC.PaymentGuarantee_UpdMulti_DateRecieveGrtRoot_BankGuaranteeNoExist",
                            $"Số bảo lãnh ngân hàng '{bgNo}' không tồn tại trong hệ thống.");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Guarantee
                        SET DateRecieveGrtRoot = @dt, LogLUDateTime = @now, LogLUBy = @by
                        WHERE BankGuaranteeNo = @bg",
                        ("@dt", dtRec.ToString("yyyy-MM-dd")), ("@now", now), ("@by", actor), ("@bg", bgNo));

                    var rows = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE BankGuaranteeNo = @bg", ("@bg", bgNo));
                    updated.AddRange(rows);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 5 & 6. FrmNewPM.cs & FrmMngPM.cs — Tạo & Quản lý Phiếu Thanh toán (Pmt_Payment)
        //        Biz gốc: Pmt_Payment_Save_New20190702, Pmt_Payment_GetX_New20210521,
        //        PaymentPaymentApprove_Approve_New20181119, Reject, Cancel, Confirm, UndoConfirm
        // =========================================================================
        g.MapGet("/payments/next-no", (string? dealerCode) =>
        {
            var dl = string.IsNullOrWhiteSpace(dealerCode) ? "HTC" : dealerCode.Trim().ToUpperInvariant();
            return Results.Ok(new { paymentNo = $"PM.{dl}.{DateTime.Now:yyMMddHHmmss}" });
        });

        g.MapGet("/payments", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentNo, string? paymentType, string? dealerCode, string? paymentStatus,
            string? bankPaymentNo, string? accountingRecordNo, string? guaranteeNo,
            string? carId, string? vin, string? createdDateFrom, string? createdDateTo,
            string? pmEndDateFrom, string? pmEndDateTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT p.PaymentNo, p.DealerCode, p.PaymentType, p.BankCodeSend, p.BankCodeReceive,
                               p.BankAccountSend, p.BankAccountReceive, p.BankPaymentNo, p.AccountingRecordNo,
                               p.TotalAmount, p.PaymentStatus, p.Funds, p.BankLending, p.InterestRate,
                               p.LoanPeriod, p.GuaranteeType, p.FlagisHTC, p.CreatedDate, p.CreatedBy,
                               p.ApprovedDate, p.ApprovedBy, p.PaymentEndDate, p.ConfirmDate, p.ConfirmBy,
                               p.Remark, p.LogLUDateTime, p.LogLUBy
                        FROM Fin_Pmt_Payment p
                        LEFT JOIN Fin_Pmt_PaymentDetail d ON d.PaymentNo = p.PaymentNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND p.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentNo)) { sql += " AND p.PaymentNo LIKE @pno ESCAPE '\\'"; prms.Add(("@pno", LikePattern(paymentNo))); }
            if (!string.IsNullOrWhiteSpace(paymentType)) { sql += " AND p.PaymentType = @pt"; prms.Add(("@pt", paymentType.Trim())); }
            if (!string.IsNullOrWhiteSpace(paymentStatus)) { sql += " AND p.PaymentStatus = @pst"; prms.Add(("@pst", paymentStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankPaymentNo)) { sql += " AND p.BankPaymentNo LIKE @bp ESCAPE '\\'"; prms.Add(("@bp", LikePattern(bankPaymentNo))); }
            if (!string.IsNullOrWhiteSpace(accountingRecordNo)) { sql += " AND p.AccountingRecordNo LIKE @ac ESCAPE '\\'"; prms.Add(("@ac", LikePattern(accountingRecordNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grt ESCAPE '\\'"; prms.Add(("@grt", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarId LIKE @car ESCAPE '\\'"; prms.Add(("@car", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND substr(p.CreatedDate, 1, 10) >= @cdf"; prms.Add(("@cdf", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND substr(p.CreatedDate, 1, 10) <= @cdt"; prms.Add(("@cdt", createdDateTo.Trim())); }
            if (!string.IsNullOrWhiteSpace(pmEndDateFrom)) { sql += " AND substr(p.PaymentEndDate, 1, 10) >= @pef"; prms.Add(("@pef", pmEndDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(pmEndDateTo)) { sql += " AND substr(p.PaymentEndDate, 1, 10) <= @pet"; prms.Add(("@pet", pmEndDateTo.Trim())); }
            sql += " ORDER BY p.CreatedDate DESC, p.PaymentNo DESC LIMIT 500";

            var items = await QueryRowsAsync(conn, sql, prms);
            foreach (var r in items) RedactSensitive(r);
            var totalAmount = items.Sum(r => D(r, "TotalAmount"));
            return Results.Ok(new { count = items.Count, totalAmount, items });
        });

        g.MapGet("/payments/{paymentNo}", async (string paymentNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var key = paymentNo.Trim();
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");

            var scopeErr = CheckDealerAccess(user, S(header, "DealerCode"));
            if (scopeErr is not null) return scopeErr;
            RedactSensitive(header);

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_Pmt_PaymentDetail WHERE PaymentNo = @p ORDER BY Id ASC",
                new List<(string, object?)> { ("@p", key) });
            return Results.Ok(new { header, details });
        });

        g.MapPost("/payments", async (AppDbContext db, ClaimsPrincipal user, FinPaymentSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var isDelete = string.Equals((dto.FlagIsDelete ?? "").Trim(), "1", StringComparison.Ordinal);
            var paymentNo = (dto.PaymentNo ?? "").Trim();
            if (paymentNo.Length < MIN_LENGTH_CODE)
                return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidPaymentNo", "Số thanh toán phải từ 5 ký tự trở lên.");

            var conn = await OpenConnAsync(db);
            var existing = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", paymentNo));

            if (existing is not null)
            {
                var scopeErr = CheckDealerAccess(user, S(existing, "DealerCode"));
                if (scopeErr is not null) return scopeErr;
                if (S(existing, "PaymentStatus") != "P")
                    return Err(400, "ErrHTC.Pmt_Payment_Save_InvalidPaymentStatus",
                        $"Phiếu thanh toán '{paymentNo}' đang ở trạng thái '{S(existing, "PaymentStatus")}', chỉ được sửa/xóa khi ở trạng thái 'P'.");
            }

            if (isDelete)
            {
                if (existing is null)
                    return Results.Ok(new { deleted = false, paymentNo });
                await using var txDel = await conn.BeginTransactionAsync();
                try
                {
                    await ExecTxAsync(conn, txDel, "DELETE FROM Fin_Pmt_PaymentDetail WHERE PaymentNo = @p", ("@p", paymentNo));
                    await ExecTxAsync(conn, txDel, "DELETE FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", paymentNo));
                    await txDel.CommitAsync();
                    db.ChangeTracker.Clear();
                }
                catch { await txDel.RollbackAsync(); throw; }
                return Results.Ok(new { deleted = true, paymentNo });
            }

            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dlrAccessErr = CheckDealerAccess(user, dto.DealerCode);
                if (dlrAccessErr is not null) return dlrAccessErr;
            }
            var dealerCode = ResolveDealerScope(user, dto.DealerCode) ?? "";
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Err(400, "ErrHTC.CommonAppData_MstDealerCannotAccess", "Mã đại lý (DealerCode) không được trống.");

            var paymentType = (dto.PaymentType ?? "PMT").Trim().ToUpperInvariant();
            if (!ValidPaymentTypes.Contains(paymentType))
                return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", "Loại thanh toán phải là 'PMT', 'PMC' hoặc 'PMA'.");

            var isNormal = paymentType is "PMT" or "PMC";
            var totalAmt = dto.TotalAmount ?? 0m;
            if (isNormal && totalAmt <= 0m)
                return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidTotalAmount", "Tổng tiền thanh toán PMT/PMC phải > 0.");
            if (!isNormal && totalAmt > 0m)
                return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidTotalAmount", "Tổng tiền điều chỉnh PMA phải <= 0.");

            var funds = (dto.Funds ?? "1").Trim();
            if (!ValidFlags.Contains(funds))
                return Err(400, "ErrHTC.PaymentPaymentCreate_FundsInValid", "Nguồn tiền (Funds) phải là '0' (Vốn vay) hoặc '1' (Vốn tự có).");
            var bankLending = (dto.BankLending ?? "").Trim();
            if (funds == "0" && string.IsNullOrWhiteSpace(bankLending))
                return Err(400, "ErrHTC.PaymentPaymentCreate_BankLendingEmpty", "Nguồn tiền vốn vay bắt buộc chọn Ngân hàng cho vay.");

            var bankAccountReceive = (dto.BankAccountReceive ?? "").Trim();
            if (string.IsNullOrWhiteSpace(bankAccountReceive))
                return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidBankAccountReceive", "Tài khoản nhận (BankAccountReceive) không được để trống.");

            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.PaymentPaymentCreate_TableDetailBeBlank", "Danh sách chi tiết xe thanh toán không được trống.");

            var seenCars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            decimal sumAmt = 0m;
            foreach (var d in dto.Details)
            {
                var cid = (d.CarId ?? "").Trim();
                if (string.IsNullOrEmpty(cid) || !seenCars.Add(cid))
                    return Err(400, "ErrHTC.PaymentPaymentCreate_DuplicateKeyDetail", $"Mã xe '{cid}' bị trùng hoặc trống trong chi tiết thanh toán.");
                if (isNormal && d.Amount <= 0m)
                    return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidDetailAmount", $"Số tiền chi tiết xe '{cid}' phải > 0.");
                if (!isNormal && d.Amount == 0m)
                    return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidDetailAmount", $"Số tiền điều chỉnh xe '{cid}' phải khác 0.");
                sumAmt = Math.Round(sumAmt + d.Amount, 2, MidpointRounding.AwayFromZero);
            }

            if (Math.Round(totalAmt, 2, MidpointRounding.AwayFromZero) != sumAmt)
                return Err(400, "ErrHTC.PaymentPaymentCreate_CheckSumAmountFailed",
                    $"Tổng tiền thanh toán ({totalAmt}) không khớp tổng chi tiết ({sumAmt}).");

            var actor = GetUser(user);
            var now = NowStr();
            var createdDate = existing is not null ? S(existing, "CreatedDate") : now;
            var createdBy = existing is not null ? S(existing, "CreatedBy") : actor;

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_PaymentDetail WHERE PaymentNo = @p", ("@p", paymentNo));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", paymentNo));

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Pmt_Payment
                    (PaymentNo, DealerCode, PaymentType, BankCodeSend, BankCodeReceive, BankAccountSend, BankAccountReceive,
                     BankPaymentNo, AccountingRecordNo, TotalAmount, PaymentStatus, Funds, BankLending, InterestRate,
                     LoanPeriod, GuaranteeType, FlagisHTC, CreatedDate, CreatedBy, ApprovedDate, ApprovedBy,
                     PaymentEndDate, ConfirmDate, ConfirmBy, Remark, LogLUDateTime, LogLUBy)
                    VALUES
                    (@pno, @dl, @pt, @bcs, @bcr, @bas, @bar,
                     @bpno, '', @tot, 'P', @funds, @bl, @ir,
                     @lp, @gt, @fhtc, @cd, @cb, '', '',
                     '', '', '', @rem, @now, @by)",
                    ("@pno", paymentNo),
                    ("@dl", dealerCode),
                    ("@pt", paymentType),
                    ("@bcs", (dto.BankCodeSend ?? "").Trim()),
                    ("@bcr", (dto.BankCodeReceive ?? "VTB").Trim()),
                    ("@bas", (dto.BankAccountSend ?? "").Trim()),
                    ("@bar", bankAccountReceive),
                    ("@bpno", (dto.BankPaymentNo ?? "").Trim()),
                    ("@tot", totalAmt),
                    ("@funds", funds),
                    ("@bl", bankLending),
                    ("@ir", dto.InterestRate ?? 0m),
                    ("@lp", dto.LoanPeriod ?? 0),
                    ("@gt", (dto.GuaranteeType ?? "").Trim()),
                    ("@fhtc", ValidFlagisHTC.Contains((dto.FlagisHTC ?? "").Trim()) ? dto.FlagisHTC!.Trim() : "1"),
                    ("@cd", createdDate),
                    ("@cb", createdBy),
                    ("@rem", (dto.Remark ?? "").Trim()),
                    ("@now", now),
                    ("@by", actor));

                foreach (var d in dto.Details)
                {
                    var unitP = d.UnitPriceActual ?? 0m;
                    var pctCur = unitP > 0m ? Math.Round((d.Amount * 100m) / unitP, 4, MidpointRounding.AwayFromZero) : (d.PercentCurrent ?? 0m);
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_PaymentDetail
                        (PaymentNo, CarId, VIN, GuaranteeNo, DlrCtrNo, ModelCode, SpecDescription,
                         Amount, PercentCurrent, AmountAccum, PercentAccum, UnitPriceActual, LogLUDateTime, LogLUBy)
                        VALUES
                        (@pno, @cid, @vin, @grt, @dlrctr, @mc, @sd,
                         @amt, @pc, @aa, @pa, @up, @now, @by)",
                        ("@pno", paymentNo),
                        ("@cid", d.CarId!.Trim()),
                        ("@vin", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@grt", (d.GuaranteeNo ?? "").Trim()),
                        ("@dlrctr", (d.DlrCtrNo ?? "").Trim()),
                        ("@mc", (d.ModelCode ?? "").Trim()),
                        ("@sd", (d.SpecDescription ?? "").Trim()),
                        ("@amt", d.Amount),
                        ("@pc", pctCur),
                        ("@aa", d.AmountAccum ?? 0m),
                        ("@pa", d.PercentAccum ?? 0m),
                        ("@up", unitP),
                        ("@now", now),
                        ("@by", actor));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var savedHeader = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", paymentNo));
            var savedDetails = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_PaymentDetail WHERE PaymentNo = @p ORDER BY Id ASC", new List<(string, object?)> { ("@p", paymentNo) });
            return Results.Ok(new { header = savedHeader, details = savedDetails });
        });

        g.MapPut("/payments/{paymentNo}", async (string paymentNo, AppDbContext db, ClaimsPrincipal user, FinPaymentPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");

            var scopeErr = CheckDealerAccess(user, S(cur, "DealerCode"));
            if (scopeErr is not null) return scopeErr;
            if (S(cur, "PaymentStatus") != "P")
                return Err(400, "ErrHTC.Pmt_Payment_Save_InvalidPaymentStatus", "Chỉ cho phép sửa phiếu thanh toán ở trạng thái 'P'.");

            var newFunds = dto.Funds is not null ? dto.Funds.Trim() : S(cur, "Funds");
            if (!ValidFlags.Contains(newFunds))
                return Err(400, "ErrHTC.PaymentPaymentCreate_FundsInValid", "Nguồn tiền phải là '0' hoặc '1'.");
            var newBankLending = dto.BankLending is not null ? dto.BankLending.Trim() : S(cur, "BankLending");
            if (newFunds == "0" && string.IsNullOrWhiteSpace(newBankLending))
                return Err(400, "ErrHTC.PaymentPaymentCreate_BankLendingEmpty", "Nguồn tiền vốn vay bắt buộc có Ngân hàng cho vay.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET BankCodeSend = @bcs, BankCodeReceive = @bcr, BankAccountSend = @bas, BankAccountReceive = @bar,
                        BankPaymentNo = @bpno, Funds = @funds, BankLending = @bl, InterestRate = @ir,
                        LoanPeriod = @lp, GuaranteeType = @gt, Remark = @rem, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@bcs", dto.BankCodeSend is not null ? dto.BankCodeSend.Trim() : S(cur, "BankCodeSend")),
                    ("@bcr", dto.BankCodeReceive is not null ? dto.BankCodeReceive.Trim() : S(cur, "BankCodeReceive")),
                    ("@bas", dto.BankAccountSend is not null ? dto.BankAccountSend.Trim() : S(cur, "BankAccountSend")),
                    ("@bar", dto.BankAccountReceive is not null ? dto.BankAccountReceive.Trim() : S(cur, "BankAccountReceive")),
                    ("@bpno", dto.BankPaymentNo is not null ? dto.BankPaymentNo.Trim() : S(cur, "BankPaymentNo")),
                    ("@funds", newFunds),
                    ("@bl", newBankLending),
                    ("@ir", dto.InterestRate ?? D(cur, "InterestRate")),
                    ("@lp", dto.LoanPeriod ?? I(cur, "LoanPeriod")),
                    ("@gt", dto.GuaranteeType is not null ? dto.GuaranteeType.Trim() : S(cur, "GuaranteeType")),
                    ("@rem", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                    ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapPost("/payments/{paymentNo}/approve", async (string paymentNo, AppDbContext db, ClaimsPrincipal user, FinPaymentActionDto? dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Phiếu '{key}' phải ở trạng thái 'P' mới được duyệt.");

            var actor = GetUser(user);
            var now = NowStr();
            var accNo = dto?.AccountingRecordNo is not null ? dto.AccountingRecordNo.Trim() : S(cur, "AccountingRecordNo");
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET PaymentStatus = 'A', AccountingRecordNo = @acc, ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@acc", accNo), ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapPost("/payments/{paymentNo}/reject", async (string paymentNo, AppDbContext db, ClaimsPrincipal user, FinPaymentActionDto? dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Phiếu '{key}' phải ở trạng thái 'P' mới được từ chối.");

            var actor = GetUser(user);
            var now = NowStr();
            var rem = dto?.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark");
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET PaymentStatus = 'R', Remark = @rem, ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@rem", rem), ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapPost("/payments/{paymentNo}/cancel", async (string paymentNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Chỉ hủy được phiếu ở trạng thái 'A' (hiện tại: '{S(cur, "PaymentStatus")}').");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET PaymentStatus = 'C', ConfirmDate = @now, ConfirmBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapPost("/payments/{paymentNo}/confirm", async (string paymentNo, AppDbContext db, ClaimsPrincipal user, FinPaymentConfirmDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var accNo = (dto.AccountingRecordNo ?? "").Trim();
            if (accNo.Length < MIN_LENGTH_CODE)
                return Err(400, "ErrHTC.PaymentPaymentConfirm_InvalidAccountingRecordNo", "Số chứng từ kế toán phải có tối thiểu 5 ký tự.");
            if (!TryParseDate(dto.PaymentEndDate, out var dtEnd))
                return Err(400, "ErrHTC.PaymentPaymentConfirm_InvalidPaymentEndDate", "Ngày tiền về (PaymentEndDate) không hợp lệ.");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Phiếu '{key}' phải ở trạng thái 'A' mới được xác nhận hoàn tất.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET PaymentStatus = 'F', AccountingRecordNo = @acc, PaymentEndDate = @pe,
                        ConfirmDate = @now, ConfirmBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@acc", accNo), ("@pe", dtEnd.ToString("yyyy-MM-dd")), ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapPost("/payments/{paymentNo}/undo-confirm", async (string paymentNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "F")
                return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Phiếu '{key}' phải ở trạng thái 'F' mới được hoàn duyệt.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Payment
                    SET PaymentStatus = 'A', LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentNo = @p",
                    ("@now", now), ("@by", actor), ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key)));
        });

        g.MapDelete("/payments/{paymentNo}", async (string paymentNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{key}'.");

            var scopeErr = CheckDealerAccess(user, S(cur, "DealerCode"));
            if (scopeErr is not null) return scopeErr;
            if (S(cur, "PaymentStatus") != "P")
                return Err(400, "ErrHTC.Pmt_Payment_Save_InvalidPaymentStatus", "Chỉ được xóa phiếu thanh toán ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_PaymentDetail WHERE PaymentNo = @p", ("@p", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, paymentNo = key });
        });

        // =========================================================================
        // 7. FrmEditPMPayEndDate.cs — Xác nhận / Cập nhật ngày tiền về & chứng từ trên PM
        //    Biz gốc: PaymentPaymentConfirm_New20181119 (Biz.HTC.WH.cs:45650)
        // =========================================================================
        g.MapGet("/pm-pay-end-date", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentNo, string? dealerCode, string? paymentStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT PaymentNo, DealerCode, PaymentType, AccountingRecordNo, PaymentEndDate,
                               TotalAmount, PaymentStatus, CreatedDate, ConfirmDate, ConfirmBy, LogLUDateTime
                        FROM Fin_Pmt_Payment WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentNo)) { sql += " AND PaymentNo LIKE @p ESCAPE '\\'"; prms.Add(("@p", LikePattern(paymentNo))); }
            if (!string.IsNullOrWhiteSpace(paymentStatus)) { sql += " AND PaymentStatus = @st"; prms.Add(("@st", paymentStatus.Trim())); }
            sql += " ORDER BY CreatedDate DESC, PaymentNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/pm-pay-end-date/batch-confirm", async (AppDbContext db, ClaimsPrincipal user, FinPmPayEndDateBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_Payment_UpdateFinancial_TableBlank", "Danh sách xác nhận ngày tiền về trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var key = (item.PaymentNo ?? "").Trim();
                    var accNo = (item.AccountingRecordNo ?? "").Trim();
                    if (accNo.Length < MIN_LENGTH_CODE)
                        return Err(400, "ErrHTC.PaymentPaymentConfirm_InvalidAccountingRecordNo", $"Số chứng từ của '{key}' phải từ 5 ký tự trở lên.");
                    if (!TryParseDate(item.PaymentEndDate, out var dtEnd))
                        return Err(400, "ErrHTC.PaymentPaymentConfirm_InvalidPaymentEndDate", $"Ngày tiền về của '{key}' không hợp lệ.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
                    if (cur is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy thanh toán '{key}'.");
                    if (S(cur, "PaymentStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Thanh toán '{key}' phải ở trạng thái 'A' mới xác nhận được ngày tiền về.");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Payment
                        SET PaymentStatus = 'F', AccountingRecordNo = @acc, PaymentEndDate = @pe,
                            ConfirmDate = @now, ConfirmBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PaymentNo = @p",
                        ("@acc", accNo), ("@pe", dtEnd.ToString("yyyy-MM-dd")), ("@now", now), ("@by", actor), ("@p", key));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
                    if (row is not null) updated.Add(row);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 8. FrmUpdateChungTuKT.cs — Cập nhật chứng từ kế toán trên PM đã hoàn tất ('F')
        //    Biz gốc: Pmt_Payment_UpdateFinancial (BizHTC.TCFIntergration.cs:2737)
        // =========================================================================
        g.MapGet("/pm-chung-tu-kt", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentNo, string? dealerCode, string? accountingRecordNo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT PaymentNo, DealerCode, PaymentType, TotalAmount, AccountingRecordNo,
                               PaymentEndDate, PaymentStatus, ConfirmDate, ConfirmBy, LogLUDateTime, LogLUBy
                        FROM Fin_Pmt_Payment WHERE PaymentStatus = 'F'";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentNo)) { sql += " AND PaymentNo LIKE @p ESCAPE '\\'"; prms.Add(("@p", LikePattern(paymentNo))); }
            if (!string.IsNullOrWhiteSpace(accountingRecordNo)) { sql += " AND AccountingRecordNo LIKE @ac ESCAPE '\\'"; prms.Add(("@ac", LikePattern(accountingRecordNo))); }
            sql += " ORDER BY ConfirmDate DESC, PaymentNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/pm-chung-tu-kt/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinUpdateCtktBatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_Payment_UpdateFinancial_TableBlank", "Danh sách cập nhật chứng từ kế toán trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var key = (item.PaymentNo ?? "").Trim();
                    var newAcc = (item.NewAccountingRecordNo ?? item.AccountingRecordNo ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(newAcc))
                        return Err(400, "ErrHTC.PaymentPaymentConfirm_InvalidAccountingRecordNo", $"Số chứng từ kế toán mới của '{key}' không được trống.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
                    if (cur is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy thanh toán '{key}'.");
                    if (S(cur, "PaymentStatus") != "F")
                        return Err(400, "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", $"Chỉ cập nhật chứng từ KT cho thanh toán trạng thái 'F' ('{key}' đang ở '{S(cur, "PaymentStatus")}').");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Payment
                        SET AccountingRecordNo = @acc, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PaymentNo = @p",
                        ("@acc", newAcc), ("@now", now), ("@by", actor), ("@p", key));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Payment WHERE PaymentNo = @p", ("@p", key));
                    if (row is not null) updated.Add(row);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, items = updated });
        });

        // =========================================================================
        // 9 & 10. FrmNewGrtClaim.cs & FrmMngGrtClaim.cs — Công văn Đòi nợ Bảo lãnh (Pmt_GrtClaim)
        //         Biz gốc: Pmt_GrtClaimCreate_Multi_New20190312, Pmt_GrtClaim_Get_New20181119,
        //         Pmt_GrtClaim_Approve, Pmt_GrtClaim_SignAndSendMail, Pmt_GrtClaim_RejectGrtClaim,
        //         Pmt_GrtClaim_CancelMulti, Pmt_GrtClaim_DelMulti
        // =========================================================================
        g.MapGet("/grt-claims/next-no", (string? dealerCode) =>
        {
            var dl = string.IsNullOrWhiteSpace(dealerCode) ? "HTC" : dealerCode.Trim().ToUpperInvariant();
            return Results.Ok(new { grtClaimNo = $"GC.{dl}.{DateTime.Now:yyMMddHHmmss}" });
        });

        g.MapGet("/grt-claims", async (
            AppDbContext db, ClaimsPrincipal user,
            string? grtClaimNo, string? dealerCode, string? signStatus,
            string? grtClaimTypeCode, string? flagisHTC, string? bankCode,
            string? carId, string? vin, string? createdDateFrom, string? createdDateTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT c.GrtClaimNo, c.DealerCode, c.FlagisHTC, c.GrtClaimTypeCode,
                               c.BankCode, c.BankCodeMonitor, c.SignStatus, c.SignDate, c.SignBy,
                               c.FileSigned, c.EmailSendStatus, c.EmailSendDate, c.Remark,
                               c.CreatedDate, c.CreatedBy, c.CancelDate, c.CancelBy,
                               c.LogLUDateTime, c.LogLUBy
                        FROM Fin_Pmt_GrtClaim c
                        LEFT JOIN Fin_Pmt_GrtClaimDetail d ON d.GrtClaimNo = c.GrtClaimNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = ResolveDealerScope(user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND c.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(grtClaimNo)) { sql += " AND c.GrtClaimNo LIKE @gc ESCAPE '\\'"; prms.Add(("@gc", LikePattern(grtClaimNo))); }
            if (!string.IsNullOrWhiteSpace(signStatus)) { sql += " AND c.SignStatus = @ss"; prms.Add(("@ss", signStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(grtClaimTypeCode)) { sql += " AND c.GrtClaimTypeCode = @gt"; prms.Add(("@gt", grtClaimTypeCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND c.FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND (c.BankCode = @bk OR c.BankCodeMonitor = @bk)"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarId LIKE @car ESCAPE '\\'"; prms.Add(("@car", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND substr(c.CreatedDate, 1, 10) >= @cdf"; prms.Add(("@cdf", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND substr(c.CreatedDate, 1, 10) <= @cdt"; prms.Add(("@cdt", createdDateTo.Trim())); }
            sql += " ORDER BY c.CreatedDate DESC, c.GrtClaimNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/grt-claims/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn đòi nợ bảo lãnh '{key}'.");

            var scopeErr = CheckDealerAccess(user, S(header, "DealerCode"));
            if (scopeErr is not null) return scopeErr;

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_Pmt_GrtClaimDetail WHERE GrtClaimNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { header, details });
        });

        g.MapPost("/grt-claims", async (AppDbContext db, ClaimsPrincipal user, FinGrtClaimCreateDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var claimNo = (dto.GrtClaimNo ?? "").Trim();
            if (claimNo.Length < MIN_LENGTH_CODE)
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InvalidGrtClaimNo", "Số công văn đòi nợ bảo lãnh phải từ 5 ký tự trở lên.");

            var dealer = (dto.DealerCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dealer))
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_TableMstBeBlank", "Mã đại lý (DealerCode) không được trống.");

            var flagisHTC = (dto.FlagisHTC ?? "1").Trim();
            if (!ValidFlagisHTC.Contains(flagisHTC))
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InvalidFlagisHTC", "FlagisHTC phải là '1' (HTC) hoặc '2' (HTCLD).");

            var claimType = (dto.GrtClaimTypeCode ?? "DN").Trim().ToUpperInvariant();
            if (!ValidGrtClaimTypes.Contains(claimType))
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InValidGrtClaimTypeCode", "Loại công văn (GrtClaimTypeCode) phải là 'DN' hoặc 'YC'.");

            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_TableDetailBeBlank", "Chi tiết công văn đòi nợ bảo lãnh không được trống.");

            var conn = await OpenConnAsync(db);
            var dupClaim = await QuerySingleAsync(conn, "SELECT GrtClaimNo FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", claimNo));
            if (dupClaim is not null)
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InvalidGrtClaimNo", $"Số công văn '{claimNo}' đã tồn tại.");

            var seenCars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var baseBank = (string.IsNullOrWhiteSpace(dto.BankCode) ? (dto.Details[0].BankCode ?? "") : dto.BankCode).Trim();
            var baseMonitor = (string.IsNullOrWhiteSpace(dto.BankCodeMonitor) ? (dto.Details[0].BankCodeMonitor ?? "") : dto.BankCodeMonitor).Trim();

            foreach (var d in dto.Details)
            {
                var cid = (d.CarId ?? "").Trim();
                var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(cid) || string.IsNullOrEmpty(vin) || !seenCars.Add(cid))
                    return Err(400, "ErrHTC.Pmt_GrtClaimCreate_DuplicateKeyDetail", $"Mã xe '{cid}' hoặc VIN '{vin}' bị trùng hoặc trống.");

                var bCode = (d.BankCode ?? baseBank).Trim();
                if (string.IsNullOrEmpty(baseBank)) baseBank = bCode;
                if (!string.Equals(baseBank, bCode, StringComparison.OrdinalIgnoreCase))
                    return Err(400, "ErrHTC.Pmt_GrtClaimOtherBank", "Các xe trong công văn phải cùng Ngân hàng phát hành bảo lãnh.");

                var mCode = (d.BankCodeMonitor ?? baseMonitor).Trim();
                if (claimType == "DN" && !string.Equals(baseMonitor, mCode, StringComparison.OrdinalIgnoreCase))
                    return Err(400, "ErrHTC.Pmt_GrtClaimOtherBankMonitor", "Công văn ĐN yêu cầu các xe cùng Ngân hàng giám sát.");

                // Kiểm tra trùng xe đang ở công văn khác chưa hủy (VinSignStatus != 'C') cùng loại công văn
                var conflict = await QuerySingleAsync(conn, @"
                    SELECT d.GrtClaimNo, d.CarId, d.VIN, d.VinSignStatus
                    FROM Fin_Pmt_GrtClaimDetail d
                    INNER JOIN Fin_Pmt_GrtClaim c ON c.GrtClaimNo = d.GrtClaimNo
                    WHERE d.CarId = @cid AND d.VIN = @vin AND d.VinSignStatus <> 'C' AND c.GrtClaimTypeCode = @gt",
                    ("@cid", cid), ("@vin", vin), ("@gt", claimType));
                if (conflict is not null)
                    return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InValidVinSignStatus",
                        $"Xe '{cid}' (VIN '{vin}') đã thuộc công văn '{S(conflict, "GrtClaimNo")}' chưa hủy.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Pmt_GrtClaim
                    (GrtClaimNo, DealerCode, FlagisHTC, GrtClaimTypeCode, BankCode, BankCodeMonitor,
                     SignStatus, SignDate, SignBy, FileSigned, EmailSendStatus, EmailSendDate,
                     Remark, CreatedDate, CreatedBy, CancelDate, CancelBy, LogLUDateTime, LogLUBy)
                    VALUES
                    (@no, @dl, @fh, @gt, @bk, @bm,
                     'P', '', '', '', '', '',
                     @rem, @now, @by, '', '', @now, @by)",
                    ("@no", claimNo), ("@dl", dealer), ("@fh", flagisHTC), ("@gt", claimType),
                    ("@bk", baseBank), ("@bm", baseMonitor), ("@rem", (dto.Remark ?? "").Trim()),
                    ("@now", now), ("@by", actor));

                foreach (var d in dto.Details)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GrtClaimDetail
                        (GrtClaimNo, CarId, VIN, GuaranteeNo, BankGuaranteeNo, DlrCtrNo,
                         GuaranteeValue, DateOpen, DateStart, DateExpired, VinSignStatus, LogLUDateTime, LogLUBy)
                        VALUES
                        (@no, @cid, @vin, @grt, @bg, @dlrctr,
                         @gv, @do, @ds, @de, 'P', @now, @by)",
                        ("@no", claimNo),
                        ("@cid", d.CarId!.Trim()),
                        ("@vin", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@grt", (d.GuaranteeNo ?? "").Trim()),
                        ("@bg", (d.BankGuaranteeNo ?? "").Trim()),
                        ("@dlrctr", (d.DlrCtrNo ?? "").Trim()),
                        ("@gv", d.GuaranteeValue ?? 0m),
                        ("@do", (d.DateOpen ?? "").Trim()),
                        ("@ds", (d.DateStart ?? "").Trim()),
                        ("@de", (d.DateExpired ?? "").Trim()),
                        ("@now", now), ("@by", actor));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", claimNo));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimDetail WHERE GrtClaimNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", claimNo) });
            return Results.Ok(new { header, details });
        });

        g.MapPut("/grt-claims/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinGrtClaimPatchDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", "Chỉ sửa được công văn khi ở trạng thái 'P'.");

            var newFlag = dto.FlagisHTC is not null ? dto.FlagisHTC.Trim() : S(cur, "FlagisHTC");
            if (!ValidFlagisHTC.Contains(newFlag))
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InvalidFlagisHTC", "FlagisHTC phải là '1' hoặc '2'.");
            var newType = dto.GrtClaimTypeCode is not null ? dto.GrtClaimTypeCode.Trim().ToUpperInvariant() : S(cur, "GrtClaimTypeCode");
            if (!ValidGrtClaimTypes.Contains(newType))
                return Err(400, "ErrHTC.Pmt_GrtClaimCreate_InValidGrtClaimTypeCode", "GrtClaimTypeCode phải là 'DN' hoặc 'YC'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaim
                    SET FlagisHTC = @fh, GrtClaimTypeCode = @gt, BankCode = @bk, BankCodeMonitor = @bm,
                        Remark = @rem, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@fh", newFlag), ("@gt", newType),
                    ("@bk", dto.BankCode is not null ? dto.BankCode.Trim() : S(cur, "BankCode")),
                    ("@bm", dto.BankCodeMonitor is not null ? dto.BankCodeMonitor.Trim() : S(cur, "BankCodeMonitor")),
                    ("@rem", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key)));
        });

        g.MapPost("/grt-claims/{no}/approve", async (string no, AppDbContext db, ClaimsPrincipal user, FinGrtClaimApproveDto? dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", $"Công văn '{key}' phải ở trạng thái 'P' mới được duyệt/ký.");

            var actor = GetUser(user);
            var now = NowStr();
            var fileSigned = string.IsNullOrWhiteSpace(dto?.FileSigned) ? $"{key}_signed.pdf" : dto!.FileSigned!.Trim();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaim
                    SET SignStatus = 'A', SignDate = @now, SignBy = @by, FileSigned = @fs, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@fs", fileSigned), ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimDetail
                    SET VinSignStatus = 'A', LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimDetail WHERE GrtClaimNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { header, details });
        });

        g.MapPost("/grt-claims/{no}/sign-send", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", $"Công văn '{key}' phải ở trạng thái 'A' mới được gửi email ngân hàng.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaim
                    SET EmailSendStatus = 'SENT', EmailSendDate = @now, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key)));
        });

        g.MapPost("/grt-claims/{no}/reject", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "C")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", $"Chỉ gửi thông báo từ chối cho công văn ở trạng thái 'C' (hiện tại: '{S(cur, "SignStatus")}').");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaim
                    SET EmailSendStatus = 'REJECT_SENT', EmailSendDate = @now, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key)));
        });

        g.MapPost("/grt-claims/{no}/cancel", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", $"Công văn '{key}' phải ở trạng thái 'A' mới được hủy.");

            var badDtl = await QuerySingleAsync(conn,
                "SELECT CarId, VinSignStatus FROM Fin_Pmt_GrtClaimDetail WHERE GrtClaimNo = @no AND VinSignStatus <> 'A'",
                ("@no", key));
            if (badDtl is not null)
                return Err(400, "ErrHTC.Pmt_GrtClaim_CancelMulti_InValidVinSignStatus",
                    $"Chi tiết xe '{S(badDtl, "CarId")}' có trạng thái '{S(badDtl, "VinSignStatus")}' khác 'A'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaim
                    SET SignStatus = 'C', CancelDate = @now, CancelBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimDetail
                    SET VinSignStatus = 'C', LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key)));
        });

        g.MapDelete("/grt-claims/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_GrtClaimNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "SignStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_Pmt_GrtClaimInvalidSignStatus", "Chỉ được xóa công văn khi ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GrtClaimDetail WHERE GrtClaimNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GrtClaim WHERE GrtClaimNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, grtClaimNo = key });
        });

        // =========================================================================
        // 11. FrmInvoiceID_HTC.cs — Danh mục Số hiệu Hóa đơn HTC (Mst_InvoiceID, Type='HTC')
        //     Biz gốc: Mst_InvoiceIDCreate_New20181115 (Delete.BizHTC.Report.cs:81331)
        // =========================================================================
        g.MapGet("/invoice-id/htc", async (AppDbContext db, string? invoiceIDCode, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT InvoiceIDCode, InvoiceIDType, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy
                        FROM Fin_Mst_InvoiceID WHERE InvoiceIDType = 'HTC'";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(invoiceIDCode)) { sql += " AND InvoiceIDCode LIKE @c ESCAPE '\\'"; prms.Add(("@c", LikePattern(invoiceIDCode))); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY FlagActive DESC, CreatedDate DESC, InvoiceIDCode ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/invoice-id/htc", async (AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdHtcDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var code = (dto.InvoiceIDCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < MIN_LENGTH_CODE)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate_InvalidstrInvoiceIDCode", $"Số hiệu hóa đơn HTC bắt buộc tối thiểu {MIN_LENGTH_CODE} ký tự.");

            if (!TryParseDate(dto.CreatedDate, out var dtEff))
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực bắt buộc nhập đúng định dạng (yyyy-MM-dd).");
            if (dtEff.Date < DateTime.Now.Date)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực không hợp lệ (không được nhỏ hơn ngày hiện tại).");

            var conn = await OpenConnAsync(db);
            var dup = await QuerySingleAsync(conn,
                "SELECT InvoiceIDCode FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'",
                ("@c", code));
            if (dup is not null)
                return Err(400, "ErrHTC.CommonAppData_Mst_InvoiceIDFound", $"Ký hiệu hóa đơn HTC '{code}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx,
                    "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = 'HTC'",
                    ("@now", now), ("@by", actor));
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Mst_InvoiceID (InvoiceIDCode, InvoiceIDType, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES (@c, 'HTC', @dt, @by, '1', @now, @by)",
                    ("@c", code), ("@dt", dtEff.ToString("yyyy-MM-dd")), ("@by", actor), ("@now", now));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var saved = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'", ("@c", code));
            return Results.Ok(saved);
        });

        g.MapPut("/invoice-id/htc/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdHtcUpdateDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn HTC '{key}'.");

            var newFlag = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (!ValidFlags.Contains(newFlag))
                return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidFlagActive", "FlagActive phải là '0' hoặc '1'.");

            var newDate = S(cur, "CreatedDate");
            if (dto.CreatedDate is not null)
            {
                if (!TryParseDate(dto.CreatedDate, out var dtEff))
                    return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực không đúng định dạng (yyyy-MM-dd).");
                newDate = dtEff.ToString("yyyy-MM-dd");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                if (newFlag == "1")
                {
                    await ExecTxAsync(conn, tx,
                        "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = 'HTC' AND InvoiceIDCode <> @c",
                        ("@now", now), ("@by", actor), ("@c", key));
                }
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Mst_InvoiceID
                    SET CreatedDate = @dt, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                    WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'",
                    ("@dt", newDate), ("@fa", newFlag), ("@now", now), ("@by", actor), ("@c", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'", ("@c", key)));
        });

        g.MapDelete("/invoice-id/htc/{code}", async (string code, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn HTC '{key}'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx,
                    "DELETE FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'HTC'", ("@c", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, invoiceIDCode = key, invoiceIDType = "HTC" });
        });

        // =========================================================================
        // 12. FrmMst_InvoiceSetup.cs — Thiết lập Xuất hóa đơn theo Model (Mst_InvoiceSetup)
        //     Biz gốc: Mst_InvoiceSetup_Get / CreateMulti / Update (Biz.HTC.WH.cs:200834-201716)
        // =========================================================================
        g.MapGet("/invoice-setup", async (AppDbContext db, string? modelCode, string? flagInvoiceHTMV, string? flagInvoiceTCG) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT ModelCode, ModelName, FlagInvoiceHTMV, FlagInvoiceTCG, LogLUDateTime, LogLUBy
                        FROM Fin_Mst_InvoiceSetup WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND UPPER(ModelCode) LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(flagInvoiceHTMV)) { sql += " AND FlagInvoiceHTMV = @fh"; prms.Add(("@fh", flagInvoiceHTMV.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagInvoiceTCG)) { sql += " AND FlagInvoiceTCG = @ft"; prms.Add(("@ft", flagInvoiceTCG.Trim())); }
            sql += " ORDER BY ModelCode ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/invoice-setup", async (AppDbContext db, ClaimsPrincipal user, FinInvoiceSetupCreateDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var rows = dto.Items ?? (string.IsNullOrWhiteSpace(dto.ModelCode)
                ? new List<FinInvoiceSetupItemDto>()
                : new List<FinInvoiceSetupItemDto> { new(dto.ModelCode, dto.ModelName, dto.FlagInvoiceHTMV, dto.FlagInvoiceTCG) });

            if (rows.Count == 0)
                return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_TableBlank", "Danh sách thiết lập hóa đơn Model trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var created = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in rows)
                {
                    var mc = (item.ModelCode ?? "").Trim().ToUpperInvariant();
                    var fHtmv = (item.FlagInvoiceHTMV ?? "").Trim();
                    var fTcg = (item.FlagInvoiceTCG ?? "").Trim();

                    if (string.IsNullOrEmpty(mc))
                        return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_TableBlank", "ModelCode không được để trống.");
                    if (!ValidFlags.Contains(fHtmv))
                        return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceHTMV", $"FlagInvoiceHTMV của '{mc}' phải là '0' hoặc '1'.");
                    if (!ValidFlags.Contains(fTcg))
                        return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceTCG", $"FlagInvoiceTCG của '{mc}' phải là '0' hoặc '1'.");

                    var dup = await QuerySingleTxAsync(conn, tx, "SELECT ModelCode FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", mc));
                    if (dup is not null)
                        return Err(400, "ErrHTC.CommonAppData_Mst_InvoiceSetupExist", $"Thiết lập hóa đơn cho model '{mc}' đã tồn tại.");

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Mst_InvoiceSetup (ModelCode, ModelName, FlagInvoiceHTMV, FlagInvoiceTCG, LogLUDateTime, LogLUBy)
                        VALUES (@mc, @mn, @fh, @ft, @now, @by)",
                        ("@mc", mc), ("@mn", (item.ModelName ?? mc).Trim()), ("@fh", fHtmv), ("@ft", fTcg), ("@now", now), ("@by", actor));

                    var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", mc));
                    if (saved is not null) created.Add(saved);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { count = created.Count, items = created });
        });

        g.MapPut("/invoice-setup/{modelCode}", async (string modelCode, AppDbContext db, ClaimsPrincipal user, FinInvoiceSetupItemDto dto) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = modelCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceSetupNotFound", $"Không tìm thấy thiết lập hóa đơn model '{key}'.");

            var fHtmv = dto.FlagInvoiceHTMV is not null ? dto.FlagInvoiceHTMV.Trim() : S(cur, "FlagInvoiceHTMV");
            var fTcg = dto.FlagInvoiceTCG is not null ? dto.FlagInvoiceTCG.Trim() : S(cur, "FlagInvoiceTCG");
            if (!ValidFlags.Contains(fHtmv))
                return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceHTMV", "FlagInvoiceHTMV phải là '0' hoặc '1'.");
            if (!ValidFlags.Contains(fTcg))
                return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceTCG", "FlagInvoiceTCG phải là '0' hoặc '1'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Mst_InvoiceSetup
                    SET ModelName = @mn, FlagInvoiceHTMV = @fh, FlagInvoiceTCG = @ft, LogLUDateTime = @now, LogLUBy = @by
                    WHERE ModelCode = @mc",
                    ("@mn", dto.ModelName is not null ? dto.ModelName.Trim() : S(cur, "ModelName")),
                    ("@fh", fHtmv), ("@ft", fTcg), ("@now", now), ("@by", actor), ("@mc", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", key)));
        });

        g.MapDelete("/invoice-setup/{modelCode}", async (string modelCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = CheckHTCDirect(user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = modelCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceSetupNotFound", $"Không tìm thấy thiết lập hóa đơn model '{key}'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_InvoiceSetup WHERE ModelCode = @mc", ("@mc", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, modelCode = key });
        });
    }

    // =========================================================================
    // Schema SQLite + Postgres idempotent — gọi bên trong FinanceModuleEndpoints.EnsureSchemaAsync
    // =========================================================================
    internal static async Task EnsureWave4SchemaAsync(DbConnection conn, bool isPg)
    {
        var idCol = isPg ? "BIGSERIAL PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
        var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
        var pctCol = isPg ? "DOUBLE PRECISION" : "REAL";

        var ddls = new[]
        {
            $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_Payment (
                PaymentNo TEXT PRIMARY KEY,
                DealerCode TEXT NOT NULL DEFAULT '',
                PaymentType TEXT NOT NULL DEFAULT 'PMT',
                BankCodeSend TEXT NOT NULL DEFAULT '',
                BankCodeReceive TEXT NOT NULL DEFAULT '',
                BankAccountSend TEXT NOT NULL DEFAULT '',
                BankAccountReceive TEXT NOT NULL DEFAULT '',
                BankPaymentNo TEXT NOT NULL DEFAULT '',
                AccountingRecordNo TEXT NOT NULL DEFAULT '',
                TotalAmount {numCol} NOT NULL DEFAULT 0,
                PaymentStatus TEXT NOT NULL DEFAULT 'P',
                Funds TEXT NOT NULL DEFAULT '1',
                BankLending TEXT NOT NULL DEFAULT '',
                InterestRate {pctCol} NOT NULL DEFAULT 0,
                LoanPeriod INT NOT NULL DEFAULT 0,
                GuaranteeType TEXT NOT NULL DEFAULT '',
                FlagisHTC TEXT NOT NULL DEFAULT '1',
                CreatedDate TEXT NOT NULL DEFAULT '',
                CreatedBy TEXT NOT NULL DEFAULT '',
                ApprovedDate TEXT NOT NULL DEFAULT '',
                ApprovedBy TEXT NOT NULL DEFAULT '',
                PaymentEndDate TEXT NOT NULL DEFAULT '',
                ConfirmDate TEXT NOT NULL DEFAULT '',
                ConfirmBy TEXT NOT NULL DEFAULT '',
                Remark TEXT NOT NULL DEFAULT '',
                LogLUDateTime TEXT NOT NULL DEFAULT '',
                LogLUBy TEXT NOT NULL DEFAULT ''
            )",
            $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_PaymentDetail (
                Id {idCol},
                PaymentNo TEXT NOT NULL DEFAULT '',
                CarId TEXT NOT NULL DEFAULT '',
                VIN TEXT NOT NULL DEFAULT '',
                GuaranteeNo TEXT NOT NULL DEFAULT '',
                DlrCtrNo TEXT NOT NULL DEFAULT '',
                ModelCode TEXT NOT NULL DEFAULT '',
                SpecDescription TEXT NOT NULL DEFAULT '',
                Amount {numCol} NOT NULL DEFAULT 0,
                PercentCurrent {pctCol} NOT NULL DEFAULT 0,
                AmountAccum {numCol} NOT NULL DEFAULT 0,
                PercentAccum {pctCol} NOT NULL DEFAULT 0,
                UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                LogLUDateTime TEXT NOT NULL DEFAULT '',
                LogLUBy TEXT NOT NULL DEFAULT ''
            )",
            @"CREATE TABLE IF NOT EXISTS Fin_Pmt_GrtClaim (
                GrtClaimNo TEXT PRIMARY KEY,
                DealerCode TEXT NOT NULL DEFAULT '',
                FlagisHTC TEXT NOT NULL DEFAULT '1',
                GrtClaimTypeCode TEXT NOT NULL DEFAULT 'DN',
                BankCode TEXT NOT NULL DEFAULT '',
                BankCodeMonitor TEXT NOT NULL DEFAULT '',
                SignStatus TEXT NOT NULL DEFAULT 'P',
                SignDate TEXT NOT NULL DEFAULT '',
                SignBy TEXT NOT NULL DEFAULT '',
                FileSigned TEXT NOT NULL DEFAULT '',
                EmailSendStatus TEXT NOT NULL DEFAULT '',
                EmailSendDate TEXT NOT NULL DEFAULT '',
                Remark TEXT NOT NULL DEFAULT '',
                CreatedDate TEXT NOT NULL DEFAULT '',
                CreatedBy TEXT NOT NULL DEFAULT '',
                CancelDate TEXT NOT NULL DEFAULT '',
                CancelBy TEXT NOT NULL DEFAULT '',
                LogLUDateTime TEXT NOT NULL DEFAULT '',
                LogLUBy TEXT NOT NULL DEFAULT ''
            )",
            $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_GrtClaimDetail (
                Id {idCol},
                GrtClaimNo TEXT NOT NULL DEFAULT '',
                CarId TEXT NOT NULL DEFAULT '',
                VIN TEXT NOT NULL DEFAULT '',
                GuaranteeNo TEXT NOT NULL DEFAULT '',
                BankGuaranteeNo TEXT NOT NULL DEFAULT '',
                DlrCtrNo TEXT NOT NULL DEFAULT '',
                GuaranteeValue {numCol} NOT NULL DEFAULT 0,
                DateOpen TEXT NOT NULL DEFAULT '',
                DateStart TEXT NOT NULL DEFAULT '',
                DateExpired TEXT NOT NULL DEFAULT '',
                VinSignStatus TEXT NOT NULL DEFAULT 'P',
                LogLUDateTime TEXT NOT NULL DEFAULT '',
                LogLUBy TEXT NOT NULL DEFAULT ''
            )",
            @"CREATE TABLE IF NOT EXISTS Fin_Mst_InvoiceSetup (
                ModelCode TEXT PRIMARY KEY,
                ModelName TEXT NOT NULL DEFAULT '',
                FlagInvoiceHTMV TEXT NOT NULL DEFAULT '1',
                FlagInvoiceTCG TEXT NOT NULL DEFAULT '1',
                LogLUDateTime TEXT NOT NULL DEFAULT '',
                LogLUBy TEXT NOT NULL DEFAULT ''
            )"
        };

        foreach (var ddl in ddls)
            await ExecAsync(conn, ddl);

        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "Funds", "TEXT NOT NULL DEFAULT '1'");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "BankLending", "TEXT NOT NULL DEFAULT ''");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "InterestRate", $"{pctCol} NOT NULL DEFAULT 0");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "LoanPeriod", "INT NOT NULL DEFAULT 0");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "GuaranteeType", "TEXT NOT NULL DEFAULT ''");

        // Seed idempotent dữ liệu mẫu khi bảng trống để toàn bộ 12 màn UI hoạt động ngay
        var now = NowStr();
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var nextMonth = DateTime.Now.AddDays(30).ToString("yyyy-MM-dd");

        var grtCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Pmt_Guarantee");
        if (grtCnt is not null && I(grtCnt, "Cnt") == 0)
        {
            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_Guarantee
                (GuaranteeNo, CreatedDate, CreatedBy, DealerCode, BankCode, BankName, BankGuaranteeNo,
                 DateOpen, DateExpired, DateEnd, Term, TermActual, TermWarning, GuaranteeStatus,
                 TotalAmount, ApprovedDate, ApprovedBy, BankCodeMonitor, GuaranteeType, Fee,
                 NumberOfDaysDeferredPayment, FlagisHTC, LogLUDateTime, LogLUBy)
                VALUES
                ('GRT-SEED-2026-001', @now, 'system', 'VN049', 'TCB', 'Techcombank', 'BL-TCB-2026-001',
                 @dt, @exp, '', 30, 30, 3, 'A',
                 500000000, @now, 'system', 'VCB', 'BL', 1.2,
                 15, '1', @now, 'system')",
                ("@now", now), ("@dt", today), ("@exp", nextMonth));

            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_GuaranteeDetail
                (GuaranteeNo, CarID, VIN, ModelCode, ColorCode, SpecCode, SpecDescription, SO_Code,
                 DateStart, DateEnd, DateWarning, DateExpired, GrtValue, GrtValueOrg, UnitPriceActual,
                 GrtPercent, GrtDetailStatus, FlagGrtExt, NumberOfDaysDeferredPayment, FlagisHTC, LogLUDateTime, LogLUBy)
                VALUES
                ('GRT-SEED-2026-001', 'CAR-W4-001', 'RLUB123456789W401', 'ACCENT', 'W', 'ACC-1.5AT', 'Accent 1.5 AT', 'SO-W4-001',
                 @dt, '', @warn, @exp, 500000000, 500000000, 600000000,
                 83.33333333, 'A', '0', 15, '1', @now, 'system')",
                ("@dt", today), ("@warn", DateTime.Now.AddDays(3).ToString("yyyy-MM-dd")), ("@exp", nextMonth), ("@now", now));
        }

        var pmCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Pmt_Payment");
        if (pmCnt is not null && I(pmCnt, "Cnt") == 0)
        {
            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_Payment
                (PaymentNo, DealerCode, PaymentType, BankCodeSend, BankCodeReceive, BankAccountSend, BankAccountReceive,
                 BankPaymentNo, AccountingRecordNo, TotalAmount, PaymentStatus, Funds, BankLending, InterestRate,
                 LoanPeriod, GuaranteeType, FlagisHTC, CreatedDate, CreatedBy, ApprovedDate, ApprovedBy,
                 PaymentEndDate, ConfirmDate, ConfirmBy, Remark, LogLUDateTime, LogLUBy)
                VALUES
                ('PM-SEED-2026-001', 'VN049', 'PMT', 'TCB', 'VTB', '190011223344', '112000188888',
                 'UNC-2026-001', '', 500000000, 'A', '1', '', 0,
                 0, 'BL', '1', @now, 'system', @now, 'system',
                 '', '', '', 'Thanh toán mẫu trạng thái A (chờ xác nhận tiền về)', @now, 'system'),
                ('PM-SEED-2026-002', 'VN049', 'PMC', 'MBB', 'VTB', '001122334455', '112000188888',
                 'UNC-2026-002', 'KT-2026-9001', 350000000, 'F', '0', 'MBB', 8.5,
                 90, 'BL', '1', @now, 'system', @now, 'system',
                 @dt, @now, 'system', 'Thanh toán mẫu trạng thái F (chờ cập nhật CTKT)', @now, 'system')",
                ("@now", now), ("@dt", today));

            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_PaymentDetail
                (PaymentNo, CarId, VIN, GuaranteeNo, DlrCtrNo, ModelCode, SpecDescription,
                 Amount, PercentCurrent, AmountAccum, PercentAccum, UnitPriceActual, LogLUDateTime, LogLUBy)
                VALUES
                ('PM-SEED-2026-001', 'CAR-W4-001', 'RLUB123456789W401', 'GRT-SEED-2026-001', 'DLRCTR-W4-01', 'ACCENT', 'Accent 1.5 AT',
                 500000000, 83.3333, 0, 0, 600000000, @now, 'system'),
                ('PM-SEED-2026-002', 'CAR-W4-002', 'RLUB123456789W402', 'GRT-SEED-2026-001', 'DLRCTR-W4-02', 'CRETA', 'Creta 1.5 Cao cấp',
                 350000000, 50, 0, 0, 700000000, @now, 'system')",
                ("@now", now));
        }

        var gcCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Pmt_GrtClaim");
        if (gcCnt is not null && I(gcCnt, "Cnt") == 0)
        {
            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_GrtClaim
                (GrtClaimNo, DealerCode, FlagisHTC, GrtClaimTypeCode, BankCode, BankCodeMonitor,
                 SignStatus, Remark, CreatedDate, CreatedBy, LogLUDateTime, LogLUBy)
                VALUES
                ('GC.VN049.261201', 'VN049', '1', 'DN', 'TCB', 'VCB',
                 'P', 'Công văn đề nghị thực hiện bảo lãnh mẫu', @now, 'system', @now, 'system')",
                ("@now", now));

            await ExecAsync(conn, @"INSERT INTO Fin_Pmt_GrtClaimDetail
                (GrtClaimNo, CarId, VIN, GuaranteeNo, BankGuaranteeNo, DlrCtrNo,
                 GuaranteeValue, DateOpen, DateStart, DateExpired, VinSignStatus, LogLUDateTime, LogLUBy)
                VALUES
                ('GC.VN049.261201', 'CAR-W4-001', 'RLUB123456789W401', 'GRT-SEED-2026-001', 'BL-TCB-2026-001', 'DLRCTR-W4-01',
                 500000000, @dt, @dt, @exp, 'P', @now, 'system')",
                ("@dt", today), ("@exp", nextMonth), ("@now", now));
        }

        var invIdHtcCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_InvoiceID WHERE InvoiceIDType = 'HTC'");
        if (invIdHtcCnt is not null && I(invIdHtcCnt, "Cnt") == 0)
        {
            await ExecAsync(conn, @"INSERT INTO Fin_Mst_InvoiceID
                (InvoiceIDCode, InvoiceIDType, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                VALUES ('1C26THT', 'HTC', @dt, 'system', '1', @now, 'system')",
                ("@dt", today), ("@now", now));
        }

        var setupCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_InvoiceSetup");
        if (setupCnt is not null && I(setupCnt, "Cnt") == 0)
        {
            await ExecAsync(conn, @"INSERT INTO Fin_Mst_InvoiceSetup
                (ModelCode, ModelName, FlagInvoiceHTMV, FlagInvoiceTCG, LogLUDateTime, LogLUBy) VALUES
                ('ACCENT', 'HYUNDAI ACCENT', '1', '1', @now, 'system'),
                ('CRETA', 'HYUNDAI CRETA', '1', '1', @now, 'system'),
                ('TUCSON', 'HYUNDAI TUCSON', '1', '0', @now, 'system')",
                ("@now", now));
        }
    }
}

// =========================================================================
// DTOs Wave 4 (12 màn Finance)
// =========================================================================
public record FinEditGrtExpiredDateItemDto(string? GuaranteeNo, string? CarId, string? DateExpired);
public record FinEditGrtExpiredDateBatchDto(List<FinEditGrtExpiredDateItemDto>? Items);

public record FinEditGrtTclcItemDto(string? GuaranteeNo, int? NumberOfDaysDeferredPayment, decimal? Fee);
public record FinEditGrtTclcBatchDto(List<FinEditGrtTclcItemDto>? Items);

public record FinEditGrtValueItemDto(string? GuaranteeNo, string? CarId, decimal? GrtValue, decimal? GuaranteeValue);
public record FinEditGrtValueBatchDto(List<FinEditGrtValueItemDto>? Items);

public record FinEditDateRecieveGrtRootItemDto(string? BankGuaranteeNo, string? DateRecieveGrtRoot);
public record FinEditDateRecieveGrtRootBatchDto(List<FinEditDateRecieveGrtRootItemDto>? Items);

public record FinPaymentDetailItemDto(
    string? CarId, string? VIN, string? GuaranteeNo, string? DlrCtrNo,
    string? ModelCode, string? SpecDescription, decimal Amount,
    decimal? PercentCurrent, decimal? AmountAccum, decimal? PercentAccum, decimal? UnitPriceActual);

public record FinPaymentSaveDto(
    string? FlagIsDelete, string? PaymentNo, string? PaymentType, string? DealerCode,
    string? BankCodeSend, string? BankCodeReceive, string? BankAccountSend, string? BankAccountReceive,
    string? BankPaymentNo, decimal? TotalAmount, string? Funds, string? BankLending,
    decimal? InterestRate, int? LoanPeriod, string? GuaranteeType, string? FlagisHTC,
    string? Remark, List<FinPaymentDetailItemDto>? Details);

public record FinPaymentPatchDto(
    string? BankCodeSend, string? BankCodeReceive, string? BankAccountSend, string? BankAccountReceive,
    string? BankPaymentNo, string? Funds, string? BankLending, decimal? InterestRate,
    int? LoanPeriod, string? GuaranteeType, string? Remark);

public record FinPaymentActionDto(string? AccountingRecordNo, string? Remark);
public record FinPaymentConfirmDto(string? AccountingRecordNo, string? PaymentEndDate);

public record FinPmPayEndDateItemDto(string? PaymentNo, string? AccountingRecordNo, string? PaymentEndDate);
public record FinPmPayEndDateBatchDto(List<FinPmPayEndDateItemDto>? Items);

public record FinUpdateCtktItemDto(string? PaymentNo, string? NewAccountingRecordNo, string? AccountingRecordNo);
public record FinUpdateCtktBatchDto(List<FinUpdateCtktItemDto>? Items);

public record FinGrtClaimDetailItemDto(
    string? CarId, string? VIN, string? GuaranteeNo, string? BankGuaranteeNo,
    string? DlrCtrNo, string? BankCode, string? BankCodeMonitor,
    decimal? GuaranteeValue, string? DateOpen, string? DateStart, string? DateExpired);

public record FinGrtClaimCreateDto(
    string? GrtClaimNo, string? DealerCode, string? FlagisHTC, string? GrtClaimTypeCode,
    string? BankCode, string? BankCodeMonitor, string? Remark, List<FinGrtClaimDetailItemDto>? Details);

public record FinGrtClaimPatchDto(
    string? FlagisHTC, string? GrtClaimTypeCode, string? BankCode, string? BankCodeMonitor, string? Remark);

public record FinGrtClaimApproveDto(string? FileSigned);

public record FinMstInvoiceIdHtcDto(string? InvoiceIDCode, string? CreatedDate);
public record FinMstInvoiceIdHtcUpdateDto(string? CreatedDate, string? FlagActive);

public record FinInvoiceSetupItemDto(string? ModelCode, string? ModelName, string? FlagInvoiceHTMV, string? FlagInvoiceTCG);
public record FinInvoiceSetupCreateDto(
    string? ModelCode, string? ModelName, string? FlagInvoiceHTMV, string? FlagInvoiceTCG,
    List<FinInvoiceSetupItemDto>? Items);
