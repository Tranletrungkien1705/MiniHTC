using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Ngân hàng / Bảo lãnh / Hóa đơn / Danh mục — Wave 6 (14 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (ErrHTC.*), dealer/HTC/bank scoping,
/// transaction + rollback, và partial PUT anti-wipe được cô lập hoàn toàn trong file này.
/// 0 dòng sửa trong Program.cs; chỉ gắn +1 dòng app.MapFinanceWave6Endpoints() trong FinanceModuleEndpoints.cs.
/// </summary>
public static class FinanceModuleWave6Endpoints
{
    private static readonly SemaphoreSlim _wave6SchemaLock = new(1, 1);
    private static volatile bool _wave6SchemaReady;

    private static readonly HashSet<string> ValidFlags = new(StringComparer.Ordinal) { "0", "1" };
    private static readonly HashSet<string> ValidBankMonitorFlags = new(StringComparer.Ordinal) { "0", "1", "2" };

    private const long MAX_GRT_ATTACH_TOTAL_BYTES = 5_242_880; // 5 MB theo FrmPopUpFile_BL.cs

    // Dùng chung ADO.NET helpers từ FinanceModuleEndpoints (tránh trùng lặp)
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

    private static long L(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // =========================================================================
    // Helpers: Phân quyền Đại lý / HTC Direct / Ngân hàng
    // =========================================================================
    // Dùng chung CheckHTCDirectAsync / CheckDealerAccessAsync / ResolveDealerScopeAsync / ResolveBankScopeAsync từ FinanceModuleEndpoints

    private static bool TryParseDate(string? raw, out DateTime dt)
        => DateTime.TryParseExact((raw ?? "").Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
           || DateTime.TryParse((raw ?? "").Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);

    public static void MapFinanceWave6Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmEditGrt.cs — Cập nhật chi tiết bảo lãnh (DateStart, DateExpired, GrtValue)
        //    Bảng gốc: Pmt_Guarantee, Pmt_GuaranteeDetail
        // =========================================================================
        g.MapGet("/guarantees/details", async (
            AppDbContext db, ClaimsPrincipal user,
            string? guaranteeNo, string? carId, string? vin, string? dealerCode, string? grtDetailStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT d.Id, d.GuaranteeNo, d.CarID, d.VIN, d.ModelCode, d.ColorCode, d.SpecCode, d.SpecDescription,
                               d.SO_Code, d.DateStart, d.DateEnd, d.DateWarning, d.DateExpired,
                               d.GrtValue, d.GrtValueOrg, d.UnitPriceActual, d.GrtPercent,
                               d.DiscountValue, d.DiscountPercent, d.GrtDetailStatus, d.FlagGrtExt,
                               d.FlagDtlDiscount, d.DlrCtrNo, d.DateStartUpdateDTime,
                               m.DealerCode, m.BankCode, m.BankName, m.BankGuaranteeNo, m.GuaranteeStatus,
                               m.Term, m.TermActual, m.TermWarning, m.DateExpired AS HeaderDateExpired
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee m ON d.GuaranteeNo = m.GuaranteeNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @g ESCAPE '\\'"; prms.Add(("@g", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(grtDetailStatus)) { sql += " AND d.GrtDetailStatus = @st"; prms.Add(("@st", grtDetailStatus.Trim())); }
            sql += " ORDER BY d.GuaranteeNo DESC, d.CarID ASC";

            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPut("/guarantees/{grtNo}/details/{carId}", async (
            string grtNo, string carId, AppDbContext db, ClaimsPrincipal user, FinEditGrtDetailDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var gKey = grtNo.Trim();
            var cKey = carId.Trim();
            var conn = await OpenConnAsync(db);
            var grt = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey));
            if (grt is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{gKey}'.");
            if (S(grt, "GuaranteeStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", $"Bảo lãnh '{gKey}' phải ở trạng thái 'A' mới được chỉnh sửa chi tiết.");

            var dtl = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                ("@g", gKey), ("@c", cKey));
            if (dtl is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeDetailNotFound", $"Không tìm thấy xe '{cKey}' trong bảo lãnh '{gKey}'.");
            if (S(dtl, "GrtDetailStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeDetailStatusNotMatched", $"Chi tiết xe '{cKey}' phải ở trạng thái 'A'.");

            var grtVal = dto.GrtValue ?? D(dtl, "GrtValue");
            if (grtVal < 0)
                return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidGrtValNew", "Giá trị bảo lãnh mới (GrtValue) không được nhỏ hơn 0.");

            var dateExpRaw = dto.DateExpired is not null ? dto.DateExpired.Trim() : S(dtl, "DateExpired");
            if (!TryParseDate(dateExpRaw, out var dtExp))
                return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateParams", "Ngày hết hạn (DateExpired) không hợp lệ.");

            var dateStartRaw = dto.DateStart is not null ? dto.DateStart.Trim() : S(dtl, "DateStart");
            var dateEndRaw = S(dtl, "DateEnd");
            var dateWarningDt = dtExp.AddDays(-3);
            if (!string.IsNullOrWhiteSpace(dateStartRaw))
            {
                if (!TryParseDate(dateStartRaw, out var dtStart))
                    return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateParams", "Ngày hiệu lực (DateStart) không hợp lệ.");
                if (dtStart.Date > dtExp.Date)
                    return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateExpired", "Ngày hiệu lực (DateStart) không được lớn hơn ngày hết hạn (DateExpired).");
                var termDays = I(grt, "Term");
                var termWarning = I(grt, "TermWarning");
                dateStartRaw = dtStart.ToString("yyyy-MM-dd");
                dateEndRaw = dtStart.AddDays(termDays).ToString("yyyy-MM-dd");
                var warnByInput = dtStart.AddDays(termWarning);
                if (warnByInput < dateWarningDt) dateWarningDt = warnByInput;
            }

            var flagDtlDiscount = dto.FlagDtlDiscount is not null ? dto.FlagDtlDiscount.Trim() : S(dtl, "FlagDtlDiscount");
            var actor = GetUser(user);
            var now = NowStr();
            var unitPrice = D(dtl, "UnitPriceActual");
            var grtPct = unitPrice > 0 ? Math.Round(grtVal * 100m / unitPrice, 8) : D(dtl, "GrtPercent");

            await ExecAsync(conn, @"
                UPDATE Fin_Pmt_GuaranteeDetail SET
                    DateStart = @ds, DateEnd = @de, DateWarning = @dw, DateExpired = @dexp,
                    GrtValue = @gv, GrtPercent = @gp, FlagDtlDiscount = @fdd,
                    DateStartUpdateDTime = @now, LogLUDateTime = @now, LogLUBy = @by
                WHERE GuaranteeNo = @g AND CarID = @c",
                ("@ds", dateStartRaw), ("@de", dateEndRaw), ("@dw", dateWarningDt.ToString("yyyy-MM-dd")),
                ("@dexp", dtExp.ToString("yyyy-MM-dd")), ("@gv", grtVal), ("@gp", grtPct),
                ("@fdd", string.IsNullOrWhiteSpace(flagDtlDiscount) ? "0" : flagDtlDiscount),
                ("@now", now), ("@by", actor), ("@g", gKey), ("@c", cKey));

            var updated = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c", ("@g", gKey), ("@c", cKey));
            return Results.Ok(updated);
        });

        g.MapPost("/guarantees/details/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditGrtBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdateMulti_GuaranteeValue_Input_PmtGuaranteeDetailTblNotFound", "Danh sách chi tiết bảo lãnh cần cập nhật không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updatedList = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var item in dto.Items)
                {
                    var gKey = (item.GuaranteeNo ?? "").Trim();
                    var cKey = (item.CarID ?? "").Trim();
                    if (string.IsNullOrEmpty(gKey) || string.IsNullOrEmpty(cKey))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateParams", "GuaranteeNo và CarID không được để trống.");
                    }
                    var grt = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey));
                    if (grt is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{gKey}'.");
                    }
                    if (S(grt, "GuaranteeStatus") != "A")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", $"Bảo lãnh '{gKey}' phải ở trạng thái 'A'.");
                    }
                    var dtl = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c", ("@g", gKey), ("@c", cKey));
                    if (dtl is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeDetailNotFound", $"Không tìm thấy xe '{cKey}' trong bảo lãnh '{gKey}'.");
                    }
                    if (S(dtl, "GrtDetailStatus") != "A")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeDetailStatusNotMatched", $"Chi tiết xe '{cKey}' phải ở trạng thái 'A'.");
                    }

                    var grtVal = item.GrtValue ?? D(dtl, "GrtValue");
                    if (grtVal < 0)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidGrtValNew", $"Giá trị bảo lãnh mới của '{cKey}' không hợp lệ.");
                    }
                    var dateExpRaw = item.DateExpired is not null ? item.DateExpired.Trim() : S(dtl, "DateExpired");
                    if (!TryParseDate(dateExpRaw, out var dtExp))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateParams", $"Ngày hết hạn của '{cKey}' không hợp lệ.");
                    }
                    var dateStartRaw = item.DateStart is not null ? item.DateStart.Trim() : S(dtl, "DateStart");
                    var dateEndRaw = S(dtl, "DateEnd");
                    var dateWarningDt = dtExp.AddDays(-3);
                    if (!string.IsNullOrWhiteSpace(dateStartRaw))
                    {
                        if (!TryParseDate(dateStartRaw, out var dtStart))
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateParams", $"Ngày hiệu lực của '{cKey}' không hợp lệ.");
                        }
                        if (dtStart.Date > dtExp.Date)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.PaymentGuaranteeDetailUpdate_InvalidDateExpired", $"Ngày hiệu lực của '{cKey}' không được lớn hơn ngày hết hạn.");
                        }
                        dateStartRaw = dtStart.ToString("yyyy-MM-dd");
                        dateEndRaw = dtStart.AddDays(I(grt, "Term")).ToString("yyyy-MM-dd");
                        var warnInput = dtStart.AddDays(I(grt, "TermWarning"));
                        if (warnInput < dateWarningDt) dateWarningDt = warnInput;
                    }
                    var unitPrice = D(dtl, "UnitPriceActual");
                    var grtPct = unitPrice > 0 ? Math.Round(grtVal * 100m / unitPrice, 8) : D(dtl, "GrtPercent");
                    var flagDtlDiscount = item.FlagDtlDiscount is not null ? item.FlagDtlDiscount.Trim() : S(dtl, "FlagDtlDiscount");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GuaranteeDetail SET
                            DateStart = @ds, DateEnd = @de, DateWarning = @dw, DateExpired = @dexp,
                            GrtValue = @gv, GrtPercent = @gp, FlagDtlDiscount = @fdd,
                            DateStartUpdateDTime = @now, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@ds", dateStartRaw), ("@de", dateEndRaw), ("@dw", dateWarningDt.ToString("yyyy-MM-dd")),
                        ("@dexp", dtExp.ToString("yyyy-MM-dd")), ("@gv", grtVal), ("@gp", grtPct),
                        ("@fdd", string.IsNullOrWhiteSpace(flagDtlDiscount) ? "0" : flagDtlDiscount),
                        ("@now", now), ("@by", actor), ("@g", gKey), ("@c", cKey));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c", ("@g", gKey), ("@c", cKey));
                    if (row is not null) updatedList.Add(row);
                }
                await tx.CommitAsync();
                return Results.Ok(new { updatedCount = updatedList.Count, items = updatedList });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 2. FrmSearchGuarantee.cs — Tìm bảo lãnh/LC cho Đề nghị GD Ngân hàng
        //    Port Pmt_Guarantee_GetForRQ_BankingTrans
        // =========================================================================
        g.MapGet("/guarantees/search-for-bank-trans", async (
            AppDbContext db, ClaimsPrincipal user,
            string? bankGuaranteeNo, string? bankCode, string? guaranteeType,
            string? dealerCode, string? dateOpenFrom, string? dateOpenTo,
            string? dateExpiredFrom, string? dateExpiredTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT GuaranteeNo, BankGuaranteeNo, DealerCode, BankCode, BankName, GuaranteeType,
                               DateOpen, DateExpired, TotalAmount, GuaranteeStatus
                        FROM Fin_Pmt_Guarantee
                        WHERE GuaranteeStatus IN ('A', 'F')";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(guaranteeType)) { sql += " AND GuaranteeType = @gt"; prms.Add(("@gt", guaranteeType.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateOpenFrom)) { sql += " AND DateOpen >= @dof"; prms.Add(("@dof", dateOpenFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateOpenTo)) { sql += " AND DateOpen <= @dot"; prms.Add(("@dot", dateOpenTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(dateExpiredFrom)) { sql += " AND DateExpired >= @def"; prms.Add(("@def", dateExpiredFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateExpiredTo)) { sql += " AND DateExpired <= @det"; prms.Add(("@det", dateExpiredTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY DateOpen DESC, GuaranteeNo DESC";

            var rows = await QueryRowsAsync(conn, sql, prms);
            var dtls = await QueryRowsAsync(conn, "SELECT GuaranteeNo, GrtValue, PMPDAmount_SumForGuarantee, GrtDetailStatus FROM Fin_Pmt_GuaranteeDetail WHERE GrtDetailStatus IN ('A','F')", new());
            var byGrt = new Dictionary<string, (decimal Amount, decimal AmountPmt)>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dtls)
            {
                var gNo = S(d, "GuaranteeNo");
                byGrt.TryGetValue(gNo, out var cur);
                byGrt[gNo] = (cur.Amount + D(d, "GrtValue"), cur.AmountPmt + D(d, "PMPDAmount_SumForGuarantee"));
            }

            foreach (var r in rows)
            {
                var gNo = S(r, "GuaranteeNo");
                if (byGrt.TryGetValue(gNo, out var agg))
                {
                    r["Amount"] = agg.Amount > 0 ? agg.Amount : D(r, "TotalAmount");
                    r["AmountPmt"] = agg.AmountPmt;
                }
                else
                {
                    r["Amount"] = D(r, "TotalAmount");
                    r["AmountPmt"] = 0m;
                }
            }
            return Results.Ok(new { count = rows.Count, items = rows });
        });

        // =========================================================================
        // 3. FrmUpdateGrtFile.cs / FrmPopUpFile_BL.cs — Lưu & Xác nhận file đính kèm BL (<= 5MB)
        //    Port PaymentGuarantee_SaveFile
        // =========================================================================
        g.MapGet("/guarantees/{grtNo}/attach-files", async (string grtNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var gKey = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var grt = await QuerySingleAsync(conn, "SELECT GuaranteeNo, DealerCode, BankCode, BankGuaranteeNo, GuaranteeStatus, FlagUpdateGrtFile FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey));
            if (grt is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{gKey}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(grt, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var files = await QueryRowsAsync(conn,
                "SELECT Id, GuaranteeNo, FileIndex, GrtFileName, GrtFilePath, GrtFileRemark, FileSizeBytes, LogLUDateTime, LogLUBy FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g ORDER BY FileIndex ASC, Id ASC",
                new() { ("@g", gKey) });
            long totalSize = 0;
            foreach (var f in files) totalSize += L(f, "FileSizeBytes");
            return Results.Ok(new { guarantee = grt, totalSizeBytes = totalSize, maxSizeBytes = MAX_GRT_ATTACH_TOTAL_BYTES, items = files });
        });

        g.MapPost("/guarantees/{grtNo}/attach-files/save", async (string grtNo, AppDbContext db, ClaimsPrincipal user, FinSaveGrtFilesDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var gKey = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var grt = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey));
            if (grt is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{gKey}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(grt, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (dto.Files is null)
                return Err(400, "ErrHTC.PaymentGuarantee_SaveFile_Input_GuaranteeAttachFileTblNotFound", "Danh sách file đính kèm bảo lãnh (Files) không được null.");

            long totalBytes = 0;
            foreach (var f in dto.Files)
            {
                if (string.IsNullOrWhiteSpace(f.GrtFileName))
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGrtFileName", "Tên file đính kèm (GrtFileName) không được để trống.");
                if (string.IsNullOrWhiteSpace(f.GrtFilePath))
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGrtFilePath", "Đường dẫn file đính kèm (GrtFilePath) không được để trống.");
                if ((f.FileSizeBytes ?? 0) <= 0)
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidValues", "Kích thước file đính kèm (FileSizeBytes) phải lớn hơn 0.");
                totalBytes += f.FileSizeBytes!.Value;
            }
            if (totalBytes > MAX_GRT_ATTACH_TOTAL_BYTES)
                return Err(400, "ErrHTC.PaymentGuarantee_SaveFile_NotAllowAddFile", $"Không lưu do file bảo lãnh tổng dung lượng ({totalBytes} bytes) > 5MB ({MAX_GRT_ATTACH_TOTAL_BYTES} bytes).");

            var (claimDealer, claimBank) = await FinanceModuleEndpoints.ResolveUserOrgClaimsAsync(conn, user);
            if (!FinanceModuleEndpoints.IsHtcDirectUser(user, claimDealer, claimBank))
            {
                var gStatus = S(grt, "GuaranteeStatus");
                var curFiles = await QueryRowsAsync(conn, "SELECT GrtFileName, GrtFilePath FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g", new() { ("@g", gKey) });
                var incomingKeys = dto.Files.Select(x => $"{x.GrtFileName!.Trim()}|{x.GrtFilePath!.Trim()}").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var hasDeletion = curFiles.Any(cf => !incomingKeys.Contains($"{S(cf, "GrtFileName")}|{S(cf, "GrtFilePath")}"));
                if (hasDeletion && gStatus != "P")
                    return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", "Đại lý chỉ được xóa file đính kèm khi bảo lãnh ở trạng thái 'P'.");
                if (gStatus is not ("A" or "P"))
                    return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched", "Đại lý chỉ được cập nhật file đính kèm khi bảo lãnh ở trạng thái 'P' hoặc 'A'.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g", ("@g", gKey));
                var idx = 0;
                foreach (var f in dto.Files)
                {
                    idx++;
                    var fileIdx = int.TryParse(f.FileIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIdx) ? parsedIdx : idx;
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GuaranteeAttachFile
                        (GuaranteeNo, FileIndex, GrtFileName, GrtFilePath, GrtFileRemark, FileSizeBytes, LogLUDateTime, LogLUBy)
                        VALUES (@g, @fi, @fn, @fp, @rm, @sz, @now, @by)",
                        ("@g", gKey), ("@fi", fileIdx), ("@fn", f.GrtFileName!.Trim()),
                        ("@fp", f.GrtFilePath?.Trim() ?? ""), ("@rm", f.GrtFileRemark?.Trim() ?? ""),
                        ("@sz", f.FileSizeBytes ?? 0), ("@now", now), ("@by", actor));
                }
                await ExecTxAsync(conn, tx,
                    "UPDATE Fin_Pmt_Guarantee SET FlagUpdateGrtFile = '1', LogLUDateTime = @now, LogLUBy = @by WHERE GuaranteeNo = @g",
                    ("@now", now), ("@by", actor), ("@g", gKey));
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var saved = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g ORDER BY Id ASC", new() { ("@g", gKey) });
            return Results.Ok(new { guaranteeNo = gKey, totalSizeBytes = totalBytes, count = saved.Count, items = saved });
        });

        g.MapPost("/guarantees/{grtNo}/attach-files/confirm", async (string grtNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var gKey = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var grt = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey));
            if (grt is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{gKey}'.");

            var now = NowStr();
            var actor = GetUser(user);
            await ExecAsync(conn, "UPDATE Fin_Pmt_Guarantee SET FlagUpdateGrtFile = '2', LogLUDateTime = @now, LogLUBy = @by WHERE GuaranteeNo = @g",
                ("@now", now), ("@by", actor), ("@g", gKey));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT GuaranteeNo, FlagUpdateGrtFile, LogLUDateTime, LogLUBy FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", gKey)));
        });

        // =========================================================================
        // 4 & 5. FrmNewInvoice.cs & FrmMngInvoice.cs (Sales/Payment) — Bảng kê hóa đơn xe
        //        Bảng gốc: Car_InvoiceList, Car_InvoiceListDetail
        // =========================================================================
        g.MapGet("/car-invoice-lists/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var seq = Random.Shared.Next(1000, 9999);
            return Results.Ok(new { invoiceListCode = $"IVL.{DateTime.Now:yyMMddHHmm}.{seq}" });
        });

        g.MapGet("/car-invoice-lists", async (
            AppDbContext db, ClaimsPrincipal user,
            string? invoiceListCode, string? invoiceNo, string? vin, string? carId,
            string? createdDateFrom, string? createdDateTo, string? dealerCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT DISTINCT cil.InvoiceListCode, cil.CreatedDate, cil.CreatedBy, cil.FlagActive, cil.LogLUDateTime, cil.LogLUBy
                        FROM Fin_Car_InvoiceList cil
                        LEFT JOIN Fin_Car_InvoiceListDetail cild ON cil.InvoiceListCode = cild.InvoiceListCode
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND cild.InvoiceDealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(invoiceListCode)) { sql += " AND cil.InvoiceListCode LIKE @ilc ESCAPE '\\'"; prms.Add(("@ilc", LikePattern(invoiceListCode))); }
            if (!string.IsNullOrWhiteSpace(invoiceNo)) { sql += " AND cild.InvoiceNo LIKE @ino ESCAPE '\\'"; prms.Add(("@ino", LikePattern(invoiceNo))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND cild.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND cild.CarId LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND cil.CreatedDate >= @df"; prms.Add(("@df", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND cil.CreatedDate <= @dt"; prms.Add(("@dt", createdDateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY cil.CreatedDate DESC, cil.InvoiceListCode DESC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = masters.Count, items = masters });
        });

        g.MapGet("/car-invoice-lists/{invoiceListCode}", async (string invoiceListCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = invoiceListCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", key));
            if (master is null)
                return Err(404, "ErrHTC.CommonAppData_CarInvoiceListNotFound", $"Không tìm thấy bảng kê hóa đơn '{key}'.");

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Car_InvoiceListDetail WHERE InvoiceListCode = @c ORDER BY Id ASC", new() { ("@c", key) });
            var (claimDealer, claimBank) = await FinanceModuleEndpoints.ResolveUserOrgClaimsAsync(conn, user);
            if (!FinanceModuleEndpoints.IsHtcDirectUser(user, claimDealer, claimBank))
            {
                if (string.IsNullOrWhiteSpace(claimDealer) ||
                    details.Any(d => !string.Equals(S(d, "InvoiceDealerCode"), claimDealer, StringComparison.OrdinalIgnoreCase)))
                {
                    return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess", "Tài khoản đại lý không có quyền xem bảng kê chứa xe của đại lý khác.");
                }
            }
            return Results.Ok(new { master, details });
        });

        g.MapPost("/car-invoice-lists", async (AppDbContext db, ClaimsPrincipal user, FinCarInvoiceListCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.CarInvoiceListCreate_TableDetailBeBlank", "Chi tiết bảng kê hóa đơn (Details) không được để trống.");

            var conn = await OpenConnAsync(db);
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dto.Details)
            {
                var carId = (d.CarId ?? "").Trim();
                var invNo = (d.InvoiceNo ?? "").Trim();
                var dlCode = (d.InvoiceDealerCode ?? "").Trim();
                if (string.IsNullOrEmpty(carId) || string.IsNullOrEmpty(invNo))
                    return Err(400, "ErrHTC.CarInvoiceListCreate", "Mỗi dòng chi tiết phải có Mã xe (CarId) và Số hóa đơn (InvoiceNo).");
                var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dlCode);
                if (dlErr is not null) return dlErr;
                if (!seenKeys.Add(carId))
                    return Err(400, "ErrHTC.CarInvoiceListCreate_DuplicateKeyDetail", $"Mã xe '{carId}' bị trùng trong bảng kê hóa đơn.");
                var dupCarDb = await QuerySingleAsync(conn, "SELECT InvoiceListCode FROM Fin_Car_InvoiceListDetail WHERE CarId = @cid LIMIT 1", ("@cid", carId));
                if (dupCarDb is not null)
                    return Err(409, "ErrHTC.CarInvoiceListCreate_DuplicateKeyDetail", $"Mã xe '{carId}' đã tồn tại trong bảng kê hóa đơn '{S(dupCarDb, "InvoiceListCode")}'.");
            }

            var code = string.IsNullOrWhiteSpace(dto.InvoiceListCode)
                ? $"IVL.{DateTime.Now:yyMMddHHmm}.{Random.Shared.Next(1000, 9999)}"
                : dto.InvoiceListCode.Trim().ToUpperInvariant();
            var actor = GetUser(user);
            var now = NowStr();
            var createdDate = string.IsNullOrWhiteSpace(dto.CreatedDate) ? now : dto.CreatedDate.Trim();

            var existing = await QuerySingleAsync(conn, "SELECT InvoiceListCode FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", code));
            if (existing is not null)
                return Err(409, "ErrHTC.CommonAppData_CarInvoiceListFound", $"Số tham chiếu bảng kê hóa đơn '{code}' đã tồn tại.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Car_InvoiceList (InvoiceListCode, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES (@c, @cd, @cb, '1', @now, @by)",
                    ("@c", code), ("@cd", createdDate), ("@cb", actor), ("@now", now), ("@by", actor));

                foreach (var d in dto.Details)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Car_InvoiceListDetail
                        (CarId, VIN, InvoiceListCode, InvoiceNo, InvoiceDate, InvoiceDealerCode, FlagActive, LogLUDateTime, LogLUBy)
                        VALUES (@cid, @vin, @ilc, @ino, @idt, @dl, '1', @now, @by)",
                        ("@cid", d.CarId!.Trim()), ("@vin", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@ilc", code), ("@ino", d.InvoiceNo!.Trim()),
                        ("@idt", string.IsNullOrWhiteSpace(d.InvoiceDate) ? DateTime.Now.ToString("yyyy-MM-dd") : d.InvoiceDate.Trim()),
                        ("@dl", d.InvoiceDealerCode?.Trim() ?? ""), ("@now", now), ("@by", actor));
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", code));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Car_InvoiceListDetail WHERE InvoiceListCode = @c ORDER BY Id ASC", new() { ("@c", code) });
            return Results.Created($"/api/fin/car-invoice-lists/{Uri.EscapeDataString(code)}", new { master, details });
        });

        g.MapDelete("/car-invoice-lists/{invoiceListCode}", async (string invoiceListCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = invoiceListCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_CarInvoiceListNotFound", $"Không tìm thấy bảng kê hóa đơn '{key}'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Car_InvoiceListDetail WHERE InvoiceListCode = @c", ("@c", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", key));
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            return Results.Ok(new { deleted = true, invoiceListCode = key });
        });

        // =========================================================================
        // 6. FrmDealerBank.cs — Thiết lập Ngân hàng - Đại lý (Mst_BankDealer)
        // =========================================================================
        g.MapGet("/mst-bank-dealer", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? bankCode, string? flagActive, string? flagBankGrt, string? flagBankPmt) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT bd.DealerCode, bd.DealerName, bd.BankCode,
                               COALESCE(NULLIF(bd.BankName, ''), mb.BankName, '') AS BankName,
                               bd.CreditContractNo, bd.CreditContractDate, bd.CreditAmount,
                               bd.BankBranchCode, bd.BankBranchName,
                               bd.FlagBankGrt, bd.FlagBankPmt, bd.FlagActive, bd.Remark,
                               bd.LogLUDateTime, bd.LogLUBy
                        FROM Fin_Mst_BankDealer bd
                        LEFT JOIN Fin_Mst_Bank mb ON bd.BankCode = mb.BankCode
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND bd.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND bd.BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND bd.FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagBankGrt)) { sql += " AND bd.FlagBankGrt = @fbg"; prms.Add(("@fbg", flagBankGrt.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagBankPmt)) { sql += " AND bd.FlagBankPmt = @fbp"; prms.Add(("@fbp", flagBankPmt.Trim())); }
            sql += " ORDER BY bd.DealerCode ASC, bd.BankCode ASC";

            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-bank-dealer", async (AppDbContext db, ClaimsPrincipal user, FinMstBankDealerDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var bk = (dto.BankCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(dl))
                return Err(400, "ErrHTC.CommonAppData_MstDealerNotFound", "Mã đại lý (DealerCode) không được để trống.");
            if (string.IsNullOrEmpty(bk))
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Mã ngân hàng (BankCode) không được để trống.");

            var fGrt = string.IsNullOrWhiteSpace(dto.FlagBankGrt) ? "0" : dto.FlagBankGrt.Trim();
            var fPmt = string.IsNullOrWhiteSpace(dto.FlagBankPmt) ? "0" : dto.FlagBankPmt.Trim();
            var fAct = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (!ValidFlags.Contains(fGrt))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", "FlagBankGrt chỉ nhận '0' hoặc '1'.");
            if (!ValidFlags.Contains(fPmt))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", "FlagBankPmt chỉ nhận '0' hoặc '1'.");
            if (!ValidFlags.Contains(fAct))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", "FlagActive chỉ nhận '0' hoặc '1'.");
            if ((dto.CreditAmount ?? 0m) < 0m)
                return Err(400, "ErrHTC.Mst_BankDealer_Create", "Số tiền cam kết cho vay (CreditAmount) phải >= 0.");

            var conn = await OpenConnAsync(db);
            var bankRow = await QuerySingleAsync(conn, "SELECT BankCode, BankName, FlagActive FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", bk));
            if (bankRow is null)
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Mã ngân hàng '{bk}' không tồn tại trong Mst_Bank.");
            if (S(bankRow, "FlagActive") != "1")
                return Err(400, "ErrBank.CmApp_Mst_Bank_FlagActiveNotMatched", $"Ngân hàng '{bk}' đã ngừng hoạt động (FlagActive <> '1').");

            var dup = await QuerySingleAsync(conn, "SELECT DealerCode FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk", ("@dl", dl), ("@bk", bk));
            if (dup is not null)
                return Err(409, "ErrHTC.Mst_BankDealer_CheckDB_BankDealerExist", $"Thiết lập ngân hàng '{bk}' cho đại lý '{dl}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                INSERT INTO Fin_Mst_BankDealer
                (DealerCode, DealerName, BankCode, BankName, CreditContractNo, CreditContractDate, CreditAmount,
                 BankBranchCode, BankBranchName, FlagBankGrt, FlagBankPmt, FlagActive, Remark, LogLUDateTime, LogLUBy)
                VALUES (@dl, @dn, @bk, @bn, @ccn, @ccd, @ca, @bbc, @bbn, @fbg, @fbp, @fa, @rm, @now, @by)",
                ("@dl", dl), ("@dn", dto.DealerName?.Trim() ?? dl),
                ("@bk", bk), ("@bn", string.IsNullOrWhiteSpace(dto.BankName) ? S(bankRow, "BankName") : dto.BankName.Trim()),
                ("@ccn", dto.CreditContractNo?.Trim() ?? ""), ("@ccd", dto.CreditContractDate?.Trim() ?? ""),
                ("@ca", dto.CreditAmount ?? 0m), ("@bbc", dto.BankBranchCode?.Trim() ?? ""), ("@bbn", dto.BankBranchName?.Trim() ?? ""),
                ("@fbg", fGrt), ("@fbp", fPmt), ("@fa", fAct), ("@rm", dto.Remark?.Trim() ?? ""),
                ("@now", now), ("@by", actor));

            var created = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk", ("@dl", dl), ("@bk", bk));
            return Results.Created($"/api/fin/mst-bank-dealer/{Uri.EscapeDataString(dl)}/{Uri.EscapeDataString(bk)}", created);
        });

        g.MapPut("/mst-bank-dealer/{dealerCode}/{bankCode}", async (
            string dealerCode, string bankCode, AppDbContext db, ClaimsPrincipal user, FinMstBankDealerDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var dl = dealerCode.Trim().ToUpperInvariant();
            var bk = bankCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk", ("@dl", dl), ("@bk", bk));
            if (cur is null)
                return Err(404, "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound", $"Không tìm thấy thiết lập NH '{bk}' cho đại lý '{dl}'.");

            var fGrt = dto.FlagBankGrt is not null ? dto.FlagBankGrt.Trim() : S(cur, "FlagBankGrt");
            var fPmt = dto.FlagBankPmt is not null ? dto.FlagBankPmt.Trim() : S(cur, "FlagBankPmt");
            var fAct = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (!ValidFlags.Contains(fGrt))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", "FlagBankGrt chỉ nhận '0' hoặc '1'.");
            if (!ValidFlags.Contains(fPmt))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", "FlagBankPmt chỉ nhận '0' hoặc '1'.");
            if (!ValidFlags.Contains(fAct))
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", "FlagActive chỉ nhận '0' hoặc '1'.");
            var creditAmt = dto.CreditAmount ?? D(cur, "CreditAmount");
            if (creditAmt < 0m)
                return Err(400, "ErrHTC.Mst_BankDealer_Update", "Số tiền cam kết cho vay (CreditAmount) phải >= 0.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_BankDealer SET
                    DealerName = @dn, BankName = @bn, CreditContractNo = @ccn, CreditContractDate = @ccd,
                    CreditAmount = @ca, BankBranchCode = @bbc, BankBranchName = @bbn,
                    FlagBankGrt = @fbg, FlagBankPmt = @fbp, FlagActive = @fa, Remark = @rm,
                    LogLUDateTime = @now, LogLUBy = @by
                WHERE DealerCode = @dl AND BankCode = @bk",
                ("@dn", dto.DealerName is not null ? dto.DealerName.Trim() : S(cur, "DealerName")),
                ("@bn", dto.BankName is not null ? dto.BankName.Trim() : S(cur, "BankName")),
                ("@ccn", dto.CreditContractNo is not null ? dto.CreditContractNo.Trim() : S(cur, "CreditContractNo")),
                ("@ccd", dto.CreditContractDate is not null ? dto.CreditContractDate.Trim() : S(cur, "CreditContractDate")),
                ("@ca", creditAmt),
                ("@bbc", dto.BankBranchCode is not null ? dto.BankBranchCode.Trim() : S(cur, "BankBranchCode")),
                ("@bbn", dto.BankBranchName is not null ? dto.BankBranchName.Trim() : S(cur, "BankBranchName")),
                ("@fbg", fGrt), ("@fbp", fPmt), ("@fa", fAct),
                ("@rm", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor), ("@dl", dl), ("@bk", bk));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk", ("@dl", dl), ("@bk", bk)));
        });

        g.MapDelete("/mst-bank-dealer/{dealerCode}/{bankCode}", async (string dealerCode, string bankCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var dl = dealerCode.Trim().ToUpperInvariant();
            var bk = bankCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var n = await ExecAsync(conn, "DELETE FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk", ("@dl", dl), ("@bk", bk));
            return n == 0
                ? Err(404, "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound", $"Không tìm thấy thiết lập NH '{bk}' cho đại lý '{dl}'.")
                : Results.Ok(new { deleted = true, dealerCode = dl, bankCode = bk });
        });

        // =========================================================================
        // 7. FrmMst_AVNPrice.cs — Thiết lập Bảng giá AVN (Mst_UnitPriceAVN)
        // =========================================================================
        g.MapGet("/mst-avn-price", async (AppDbContext db, string? avnCode, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT AVNCode, UnitPriceAVN, EffDateTime, FlagActive, LogLUDateTime, LogLUBy FROM Fin_Mst_UnitPriceAVN WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(avnCode)) { sql += " AND AVNCode LIKE @ac ESCAPE '\\'"; prms.Add(("@ac", LikePattern(avnCode))); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY AVNCode ASC, EffDateTime DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-avn-price/save", async (AppDbContext db, ClaimsPrincipal user, FinMstAvnPriceSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Mst_UnitPriceAVN_Save_Input_Mst_UnitPriceAVNTblNotFound", "Danh sách bảng giá AVN (Items) không được rỗng.");

            var isDelete = string.Equals(dto.FlagIsDelete?.Trim(), "1", StringComparison.Ordinal);
            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var today = DateTime.Now.ToString("yyyy-MM-dd");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var code = (it.AVNCode ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(code))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_UnitPriceAVN_Save", "Mã AVN (AVNCode) không được để trống.");
                    }
                    var price = it.UnitPriceAVN ?? 0m;
                    if (price < 0m)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_UnitPriceAVN_Save_InvalidUnitPriceAVN", $"Đơn giá AVN của '{code}' không được nhỏ hơn 0.");
                    }
                    var eff = string.IsNullOrWhiteSpace(it.EffDateTime) ? today : it.EffDateTime.Trim();
                    var fAct = string.IsNullOrWhiteSpace(it.FlagActive) ? "1" : it.FlagActive.Trim();

                    if (isDelete)
                    {
                        var used = await QuerySingleTxAsync(conn, tx, "SELECT AVNCode FROM Fin_Pmt_PaymentAVNDetail WHERE AVNCode = @ac LIMIT 1", ("@ac", code));
                        if (used is not null)
                        {
                            await tx.RollbackAsync();
                            return Err(409, "ErrHTC.Mst_UnitPriceAVN_Save_ExistAVNCode", $"Không thể xóa mã AVN '{code}' vì đã phát sinh thanh toán AVN.");
                        }
                        var deletedRows = await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_UnitPriceAVN WHERE AVNCode = @ac AND EffDateTime = @eff", ("@ac", code), ("@eff", eff));
                        if (deletedRows == 0)
                        {
                            await tx.RollbackAsync();
                            return Err(404, "ErrHTC.CommonAppData_MstUnitPriceAVNNotFound", $"Không tìm thấy giá AVN '{code}' hiệu lực '{eff}' để xóa.");
                        }
                    }
                    else
                    {
                        var existing = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_UnitPriceAVN WHERE AVNCode = @ac AND EffDateTime = @eff", ("@ac", code), ("@eff", eff));
                        if (existing is null)
                        {
                            await ExecTxAsync(conn, tx, @"
                                INSERT INTO Fin_Mst_UnitPriceAVN (AVNCode, UnitPriceAVN, EffDateTime, FlagActive, LogLUDateTime, LogLUBy)
                                VALUES (@ac, @pr, @eff, @fa, @now, @by)",
                                ("@ac", code), ("@pr", price), ("@eff", eff), ("@fa", fAct), ("@now", now), ("@by", actor));
                        }
                        else
                        {
                            await ExecTxAsync(conn, tx, @"
                                UPDATE Fin_Mst_UnitPriceAVN SET UnitPriceAVN = @pr, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                                WHERE AVNCode = @ac AND EffDateTime = @eff",
                                ("@pr", price), ("@fa", fAct), ("@now", now), ("@by", actor), ("@ac", code), ("@eff", eff));
                        }
                    }
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var items = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_UnitPriceAVN ORDER BY AVNCode ASC, EffDateTime DESC", new());
            return Results.Ok(new { saved = true, count = items.Count, items });
        });

        // =========================================================================
        // 8. FrmCarSpecInvoice.cs — Thiết lập Đặc tả xe xuất hóa đơn (Mst_CarInvoice)
        // =========================================================================
        g.MapGet("/mst-car-invoice", async (AppDbContext db, string? specCode, string? vehiclesType, string? carType) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT SpecCode, VehiclesType, NumberOfSeats, CarType, VAT, LogLUDateTime, LogLUBy FROM Fin_Mst_CarInvoice WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(specCode)) { sql += " AND SpecCode LIKE @sc ESCAPE '\\'"; prms.Add(("@sc", LikePattern(specCode.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(vehiclesType)) { sql += " AND VehiclesType LIKE @vt ESCAPE '\\'"; prms.Add(("@vt", LikePattern(vehiclesType))); }
            if (!string.IsNullOrWhiteSpace(carType)) { sql += " AND CarType LIKE @ct ESCAPE '\\'"; prms.Add(("@ct", LikePattern(carType))); }
            sql += " ORDER BY SpecCode ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-car-invoice/batch", async (AppDbContext db, ClaimsPrincipal user, FinMstCarInvoiceBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Mst_CarInvoiceCreate", "Danh sách đặc tả hóa đơn xe (Items) không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var spec = (it.SpecCode ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(spec))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_CarInvoiceCreate", "SpecCode không được để trống.");
                    }
                    if (string.Equals(it.Action?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_CarInvoice WHERE SpecCode = @sc", ("@sc", spec));
                        continue;
                    }
                    var vt = (it.VehiclesType ?? "").Trim();
                    var ct = (it.CarType ?? "").Trim();
                    var vat = it.VAT ?? 10;
                    var seats = it.NumberOfSeats ?? 5;
                    if (string.IsNullOrEmpty(vt) || string.IsNullOrEmpty(ct))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_CarInvoiceCreate", $"Nhãn hiệu (VehiclesType) và Loại xe (CarType) của '{spec}' không được để trống.");
                    }
                    if (vat < 0 || vat > 100 || seats < 0)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_CarInvoiceCreate", $"VAT (0..100) hoặc Số chỗ ngồi (>=0) của '{spec}' không hợp lệ.");
                    }

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_CarInvoice WHERE SpecCode = @sc", ("@sc", spec));
                    if (cur is null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_CarInvoice (SpecCode, VehiclesType, NumberOfSeats, CarType, VAT, LogLUDateTime, LogLUBy)
                            VALUES (@sc, @vt, @ns, @ct, @vat, @now, @by)",
                            ("@sc", spec), ("@vt", vt), ("@ns", seats), ("@ct", ct), ("@vat", vat), ("@now", now), ("@by", actor));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Mst_CarInvoice SET VehiclesType = @vt, NumberOfSeats = @ns, CarType = @ct, VAT = @vat, LogLUDateTime = @now, LogLUBy = @by
                            WHERE SpecCode = @sc",
                            ("@vt", vt), ("@ns", seats), ("@ct", ct), ("@vat", vat), ("@now", now), ("@by", actor), ("@sc", spec));
                    }
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            var items = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_CarInvoice ORDER BY SpecCode ASC", new());
            return Results.Ok(new { saved = true, count = items.Count, items });
        });

        g.MapPut("/mst-car-invoice/{specCode}", async (string specCode, AppDbContext db, ClaimsPrincipal user, FinMstCarInvoiceItemDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = specCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_CarInvoice WHERE SpecCode = @sc", ("@sc", key));
            if (cur is null)
                return Err(404, "ErrHTC.Mst_CarInvoiceGet", $"Không tìm thấy đặc tả hóa đơn '{key}'.");

            var vt = dto.VehiclesType is not null ? dto.VehiclesType.Trim() : S(cur, "VehiclesType");
            var ct = dto.CarType is not null ? dto.CarType.Trim() : S(cur, "CarType");
            var vat = dto.VAT ?? I(cur, "VAT");
            var seats = dto.NumberOfSeats ?? I(cur, "NumberOfSeats");
            if (string.IsNullOrEmpty(vt) || string.IsNullOrEmpty(ct) || vat < 0 || vat > 100 || seats < 0)
                return Err(400, "ErrHTC.Mst_CarInvoiceCreate", "Dữ liệu cập nhật đặc tả xe xuất hóa đơn không hợp lệ.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_CarInvoice SET VehiclesType = @vt, NumberOfSeats = @ns, CarType = @ct, VAT = @vat, LogLUDateTime = @now, LogLUBy = @by
                WHERE SpecCode = @sc",
                ("@vt", vt), ("@ns", seats), ("@ct", ct), ("@vat", vat), ("@now", now), ("@by", actor), ("@sc", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_CarInvoice WHERE SpecCode = @sc", ("@sc", key)));
        });

        g.MapDelete("/mst-car-invoice/{specCode}", async (string specCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = specCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var n = await ExecAsync(conn, "DELETE FROM Fin_Mst_CarInvoice WHERE SpecCode = @sc", ("@sc", key));
            return n == 0
                ? Err(404, "ErrHTC.Mst_CarInvoiceGet", $"Không tìm thấy đặc tả hóa đơn '{key}'.")
                : Results.Ok(new { deleted = true, specCode = key });
        });

        // =========================================================================
        // 9. FrmQLTTXeXuatHoaDon.cs — Quản lý Giấy chứng nhận thùng xe xuất hóa đơn
        //    Bảng gốc: Mst_CabinCertificate
        // =========================================================================
        g.MapGet("/mst-cabin-certificate", async (AppDbContext db, string? cabinCertificateNo, string? carType, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT CabinCertificateNo, CarType, FlagActive, LogLUDateTime, LogLUBy FROM Fin_Mst_CabinCertificate WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(cabinCertificateNo)) { sql += " AND CabinCertificateNo LIKE @cc ESCAPE '\\'"; prms.Add(("@cc", LikePattern(cabinCertificateNo.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(carType)) { sql += " AND CarType LIKE @ct ESCAPE '\\'"; prms.Add(("@ct", LikePattern(carType))); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY CabinCertificateNo ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-cabin-certificate/batch", async (AppDbContext db, ClaimsPrincipal user, FinMstCabinCertBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Mst_CabinCertificate_CabinCertificateNoNotFound", "Danh sách số GCN thùng xe không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var certNo = (it.CabinCertificateNo ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(certNo))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_CabinCertificate_CabinCertificateNoNotFound", "Số GCN thùng (CabinCertificateNo) không được để trống.");
                    }
                    if (string.Equals(it.Action?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase))
                    {
                        await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_CabinCertificate WHERE CabinCertificateNo = @cc", ("@cc", certNo));
                        continue;
                    }
                    var carType = (it.CarType ?? "").Trim();
                    var fAct = string.IsNullOrWhiteSpace(it.FlagActive) ? "1" : it.FlagActive.Trim();
                    if (!ValidFlags.Contains(fAct))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_CabinCertificate_FlagActiveNotMatched", "FlagActive chỉ nhận '0' hoặc '1'.");
                    }

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_CabinCertificate WHERE CabinCertificateNo = @cc", ("@cc", certNo));
                    if (cur is null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_CabinCertificate (CabinCertificateNo, CarType, FlagActive, LogLUDateTime, LogLUBy)
                            VALUES (@cc, @ct, @fa, @now, @by)",
                            ("@cc", certNo), ("@ct", carType), ("@fa", fAct), ("@now", now), ("@by", actor));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Mst_CabinCertificate SET CarType = @ct, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                            WHERE CabinCertificateNo = @cc",
                            ("@ct", carType), ("@fa", fAct), ("@now", now), ("@by", actor), ("@cc", certNo));
                    }
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            var items = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_CabinCertificate ORDER BY CabinCertificateNo ASC", new());
            return Results.Ok(new { saved = true, count = items.Count, items });
        });

        g.MapPut("/mst-cabin-certificate/{certNo}", async (string certNo, AppDbContext db, ClaimsPrincipal user, FinMstCabinCertItemDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = certNo.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_CabinCertificate WHERE CabinCertificateNo = @cc", ("@cc", key));
            if (cur is null)
                return Err(404, "ErrHTC.Mst_CabinCertificate_CabinCertificateNoNotFound", $"Không tìm thấy số GCN thùng '{key}'.");

            var fAct = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (!ValidFlags.Contains(fAct))
                return Err(400, "ErrHTC.Mst_CabinCertificate_FlagActiveNotMatched", "FlagActive chỉ nhận '0' hoặc '1'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_CabinCertificate SET CarType = @ct, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                WHERE CabinCertificateNo = @cc",
                ("@ct", dto.CarType is not null ? dto.CarType.Trim() : S(cur, "CarType")),
                ("@fa", fAct), ("@now", now), ("@by", actor), ("@cc", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_CabinCertificate WHERE CabinCertificateNo = @cc", ("@cc", key)));
        });

        g.MapDelete("/mst-cabin-certificate/{certNo}", async (string certNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = certNo.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var n = await ExecAsync(conn, "DELETE FROM Fin_Mst_CabinCertificate WHERE CabinCertificateNo = @cc", ("@cc", key));
            return n == 0
                ? Err(404, "ErrHTC.Mst_CabinCertificate_CabinCertificateNoNotFound", $"Không tìm thấy số GCN thùng '{key}'.")
                : Results.Ok(new { deleted = true, cabinCertificateNo = key });
        });

        // =========================================================================
        // 10. FrmMst_Dieu_Khoan_ThanhToan.cs + FrmNew_Dieu_Khoan_ThanhToan.cs
        //     Điều khoản thanh toán PLHĐ theo Model (Mst_PaymentTerm + Mst_PaymentTermDetail)
        // =========================================================================
        g.MapGet("/mst-payment-terms/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { pmTermNo = $"PMT.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/mst-payment-terms", async (AppDbContext db, string? pmTermNo, string? modelCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT m.PMTermNo, m.EffectiveDateFrom, m.EffectiveDateTo,
                               m.DepositPercent, m.GuaranteePercent, m.GuaranteeDays,
                               m.DepositDutyEndDays, m.GuaranteeEndDays, m.DepositDealDateDays,
                               m.LogLUDateTime, m.LogLUBy
                        FROM Fin_Mst_PaymentTerm m
                        LEFT JOIN Fin_Mst_PaymentTermDetail d ON m.PMTermNo = d.PMTermNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(pmTermNo)) { sql += " AND m.PMTermNo LIKE @pt ESCAPE '\\'"; prms.Add(("@pt", LikePattern(pmTermNo))); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND d.ModelCode LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode))); }
            sql += " ORDER BY m.PMTermNo ASC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_PaymentTermDetail ORDER BY PMTermNo ASC, ModelCode ASC", new());
            var dtlMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in details)
            {
                var k = S(d, "PMTermNo");
                if (!dtlMap.TryGetValue(k, out var list)) { list = new(); dtlMap[k] = list; }
                list.Add(d);
            }
            foreach (var m in masters)
            {
                var k = S(m, "PMTermNo");
                m["Details"] = dtlMap.TryGetValue(k, out var list) ? list : new List<Dictionary<string, object?>>();
            }
            return Results.Ok(new { count = masters.Count, items = masters });
        });

        g.MapGet("/mst-payment-terms/{pmTermNo}", async (string pmTermNo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = pmTermNo.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", key));
            if (master is null)
                return Err(404, "ErrHTC.CommonAppData_MstPaymentTermNotFound", $"Không tìm thấy điều khoản thanh toán '{key}'.");
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_PaymentTermDetail WHERE PMTermNo = @pt ORDER BY ModelCode ASC", new() { ("@pt", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/mst-payment-terms", async (AppDbContext db, ClaimsPrincipal user, FinPaymentTermDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var pmTermNo = string.IsNullOrWhiteSpace(dto.PMTermNo)
                ? $"PMT.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}"
                : dto.PMTermNo.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(pmTermNo))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_PMTermNoIsEmpty", "Mã điều khoản (PMTermNo) không được để trống.");
            if (string.IsNullOrWhiteSpace(dto.EffectiveDateFrom))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_EffectiveDateFromIsEmpty", "Chưa nhập Ngày XNĐH từ (EffectiveDateFrom).");
            if (!TryParseDate(dto.EffectiveDateFrom, out var dtFrom))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_EffectiveDateFromIsNotDate", "Ngày XNĐH từ không đúng định dạng ngày.");
            if (string.IsNullOrWhiteSpace(dto.EffectiveDateTo))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_EffectiveDateToIsEmpty", "Chưa nhập Ngày XNĐH đến (EffectiveDateTo).");
            if (!TryParseDate(dto.EffectiveDateTo, out var dtTo))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_EffectiveDateToIsNotDate", "Ngày XNĐH đến không đúng định dạng ngày.");
            if (dtTo.Date < dtFrom.Date)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_InvalidEffectiveDate", "Ngày XNĐH đến phải lớn hơn hoặc bằng Ngày XNĐH từ.");

            if (!dto.DepositPercent.HasValue)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_DepositPercentIsEmpty", "Chưa nhập % Cọc (DepositPercent).");
            if (dto.DepositPercent.Value < 0m)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_InvalidDepositPercent", "% Cọc phải >= 0.");
            if (!dto.GuaranteePercent.HasValue)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_GuaranteePercentIsEmpty", "Chưa nhập % Bảo lãnh (GuaranteePercent).");
            if (dto.GuaranteePercent.Value < 0m)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteePercent", "% Bảo lãnh phải >= 0.");
            if (!dto.GuaranteeDays.HasValue)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_GuaranteeDaysIsEmpty", "Chưa nhập Số ngày gia hạn bảo lãnh (GuaranteeDays).");
            if (dto.GuaranteeDays.Value < 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteeDays", "Số ngày gia hạn bảo lãnh phải >= 0.");
            if (!dto.DepositDutyEndDays.HasValue)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysIsEmpty", "Chưa nhập Thời hạn TTC (DepositDutyEndDays).");
            if (dto.DepositDutyEndDays.Value < 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysInvalid", "Thời hạn TTC phải >= 0.");
            if (!dto.GuaranteeEndDays.HasValue)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysIsEmpty", "Chưa nhập Thời hạn PHBL (GuaranteeEndDays).");
            if (dto.GuaranteeEndDays.Value < 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysInvalid", "Thời hạn PHBL phải >= 0.");
            var dealDays = dto.DepositDealDateDays ?? 0;
            if (dealDays < 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_InvalidDepositDealDateDays", "Số ngày tính cọc phải >= 0.");
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Create_TableDtlBlank", "Danh sách Model áp dụng không được để trống.");

            var conn = await OpenConnAsync(db);
            var dup = await QuerySingleAsync(conn, "SELECT PMTermNo FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", pmTermNo));
            if (dup is not null)
                return Err(409, "ErrHTC.CommonAppData_MstPaymentTermExist", $"Mã điều khoản thanh toán '{pmTermNo}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Mst_PaymentTerm
                    (PMTermNo, EffectiveDateFrom, EffectiveDateTo, DepositPercent, GuaranteePercent, GuaranteeDays,
                     DepositDutyEndDays, GuaranteeEndDays, DepositDealDateDays, LogLUDateTime, LogLUBy)
                    VALUES (@pt, @df, @dt, @dp, @gp, @gd, @dded, @ged, @dddd, @now, @by)",
                    ("@pt", pmTermNo), ("@df", dtFrom.ToString("yyyy-MM-dd")), ("@dt", dtTo.ToString("yyyy-MM-dd")),
                    ("@dp", dto.DepositPercent.Value), ("@gp", dto.GuaranteePercent.Value), ("@gd", dto.GuaranteeDays.Value),
                    ("@dded", dto.DepositDutyEndDays.Value), ("@ged", dto.GuaranteeEndDays.Value), ("@dddd", dealDays),
                    ("@now", now), ("@by", actor));

                var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in dto.Details)
                {
                    var mc = (d.ModelCode ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(mc))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.CommonAppData_MstCarModelNotFound", "ModelCode trong chi tiết không được để trống.");
                    }
                    if (!seenModels.Add(mc))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Mst_PaymentTerm_Create", $"Model '{mc}' bị trùng trong danh sách chi tiết.");
                    }
                    var dfStr = dtFrom.ToString("yyyy-MM-dd");
                    var dtStr = dtTo.ToString("yyyy-MM-dd");
                    var overlaps = await QueryRowsTxAsync(conn, tx, @"
                        SELECT pt.PMTermNo, pt.EffectiveDateFrom, pt.EffectiveDateTo
                        FROM Fin_Mst_PaymentTermDetail ptd
                        INNER JOIN Fin_Mst_PaymentTerm pt ON ptd.PMTermNo = pt.PMTermNo
                        WHERE ptd.ModelCode = @mc AND pt.PMTermNo <> @pt
                          AND pt.EffectiveDateFrom <= @dt AND pt.EffectiveDateTo >= @df",
                        ("@mc", mc), ("@pt", pmTermNo), ("@df", dfStr), ("@dt", dtStr));
                    if (overlaps.Count > 0)
                    {
                        var ov = overlaps[0];
                        var ovFrom = S(ov, "EffectiveDateFrom");
                        var ovTo = S(ov, "EffectiveDateTo");
                        await tx.RollbackAsync();
                        if (string.Compare(dfStr, ovFrom, StringComparison.Ordinal) >= 0 && string.Compare(dfStr, ovTo, StringComparison.Ordinal) <= 0)
                            return Err(409, "ErrHTC.CommonAppData_Mst_PaymentTermDetail_EffectiveDateFromExist",
                                $"Model '{mc}' đã có điều khoản '{S(ov, "PMTermNo")}' trùng khoảng ngày bắt đầu ({ovFrom}..{ovTo}).");
                        return Err(409, "ErrHTC.CommonAppData_Mst_PaymentTermDetail_EffectiveDateToExist",
                            $"Model '{mc}' đã có điều khoản '{S(ov, "PMTermNo")}' trùng khoảng ngày kết thúc ({ovFrom}..{ovTo}).");
                    }
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Mst_PaymentTermDetail (PMTermNo, ModelCode, ModelName, LogLUDateTime, LogLUBy)
                        VALUES (@pt, @mc, @mn, @now, @by)",
                        ("@pt", pmTermNo), ("@mc", mc), ("@mn", string.IsNullOrWhiteSpace(d.ModelName) ? mc : d.ModelName.Trim()),
                        ("@now", now), ("@by", actor));
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", pmTermNo));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_PaymentTermDetail WHERE PMTermNo = @pt ORDER BY ModelCode ASC", new() { ("@pt", pmTermNo) });
            return Results.Created($"/api/fin/mst-payment-terms/{Uri.EscapeDataString(pmTermNo)}", new { master, details });
        });

        g.MapPut("/mst-payment-terms/{pmTermNo}", async (string pmTermNo, AppDbContext db, ClaimsPrincipal user, FinPaymentTermDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = pmTermNo.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(key))
                return Err(400, "ErrHTC.Mst_PaymentTerm_Update_PMTermNoIsEmpty", "Mã điều khoản (PMTermNo) không được để trống.");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_MstPaymentTermNotFound", $"Không tìm thấy điều khoản thanh toán '{key}'.");

            var dfRaw = dto.EffectiveDateFrom is not null ? dto.EffectiveDateFrom.Trim() : S(cur, "EffectiveDateFrom");
            var dtRaw = dto.EffectiveDateTo is not null ? dto.EffectiveDateTo.Trim() : S(cur, "EffectiveDateTo");
            if (!TryParseDate(dfRaw, out var dtFrom) || !TryParseDate(dtRaw, out var dtTo) || dtTo.Date < dtFrom.Date)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Update_InvalidEffectiveDate", "Khoảng ngày XNĐH (EffectiveDateFrom .. EffectiveDateTo) không hợp lệ.");

            var dp = dto.DepositPercent ?? D(cur, "DepositPercent");
            var gp = dto.GuaranteePercent ?? D(cur, "GuaranteePercent");
            var gd = dto.GuaranteeDays ?? I(cur, "GuaranteeDays");
            var dded = dto.DepositDutyEndDays ?? I(cur, "DepositDutyEndDays");
            var ged = dto.GuaranteeEndDays ?? I(cur, "GuaranteeEndDays");
            var dddd = dto.DepositDealDateDays ?? I(cur, "DepositDealDateDays");
            if (dp < 0m) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_InvalidDepositPercent", "% Cọc phải >= 0.");
            if (gp < 0m) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_InvalidGuaranteePercent", "% Bảo lãnh phải >= 0.");
            if (gd < 0) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_InvalidGuaranteeDays", "Số ngày gia hạn BL phải >= 0.");
            if (dded < 0) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_DepositDutyEndDaysInvalid", "Thời hạn TTC phải >= 0.");
            if (ged < 0) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_GuaranteeEndDaysInvalid", "Thời hạn PHBL phải >= 0.");
            if (dddd < 0) return Err(400, "ErrHTC.Mst_PaymentTerm_Update_InvalidDepositDealDateDays", "Số ngày tính cọc phải >= 0.");

            if (dto.Details is not null && dto.Details.Count == 0)
                return Err(400, "ErrHTC.Mst_PaymentTerm_Update_TableDtlBlank", "Danh sách Model áp dụng không được để trống.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Mst_PaymentTerm SET
                        EffectiveDateFrom = @df, EffectiveDateTo = @dt,
                        DepositPercent = @dp, GuaranteePercent = @gp, GuaranteeDays = @gd,
                        DepositDutyEndDays = @dded, GuaranteeEndDays = @ged, DepositDealDateDays = @dddd,
                        LogLUDateTime = @now, LogLUBy = @by
                    WHERE PMTermNo = @pt",
                    ("@df", dtFrom.ToString("yyyy-MM-dd")), ("@dt", dtTo.ToString("yyyy-MM-dd")),
                    ("@dp", dp), ("@gp", gp), ("@gd", gd), ("@dded", dded), ("@ged", ged), ("@dddd", dddd),
                    ("@now", now), ("@by", actor), ("@pt", key));

                if (dto.Details is not null)
                {
                    var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var dfStr = dtFrom.ToString("yyyy-MM-dd");
                    var dtStr = dtTo.ToString("yyyy-MM-dd");
                    foreach (var d in dto.Details)
                    {
                        var mc = (d.ModelCode ?? "").Trim().ToUpperInvariant();
                        if (string.IsNullOrEmpty(mc))
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.CommonAppData_MstCarModelNotFound", "ModelCode trong chi tiết không được để trống.");
                        }
                        if (!seenModels.Add(mc))
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.Mst_PaymentTerm_Update", $"Model '{mc}' bị trùng trong danh sách chi tiết.");
                        }
                        var overlaps = await QueryRowsTxAsync(conn, tx, @"
                            SELECT pt.PMTermNo, pt.EffectiveDateFrom, pt.EffectiveDateTo
                            FROM Fin_Mst_PaymentTermDetail ptd
                            INNER JOIN Fin_Mst_PaymentTerm pt ON ptd.PMTermNo = pt.PMTermNo
                            WHERE ptd.ModelCode = @mc AND pt.PMTermNo <> @pt
                              AND pt.EffectiveDateFrom <= @dt AND pt.EffectiveDateTo >= @df",
                            ("@mc", mc), ("@pt", key), ("@df", dfStr), ("@dt", dtStr));
                        if (overlaps.Count > 0)
                        {
                            var ov = overlaps[0];
                            var ovFrom = S(ov, "EffectiveDateFrom");
                            var ovTo = S(ov, "EffectiveDateTo");
                            await tx.RollbackAsync();
                            if (string.Compare(dfStr, ovFrom, StringComparison.Ordinal) >= 0 && string.Compare(dfStr, ovTo, StringComparison.Ordinal) <= 0)
                                return Err(409, "ErrHTC.CommonAppData_Mst_PaymentTermDetail_EffectiveDateFromExist",
                                    $"Model '{mc}' đã có điều khoản '{S(ov, "PMTermNo")}' trùng khoảng ngày bắt đầu ({ovFrom}..{ovTo}).");
                            return Err(409, "ErrHTC.CommonAppData_Mst_PaymentTermDetail_EffectiveDateToExist",
                                $"Model '{mc}' đã có điều khoản '{S(ov, "PMTermNo")}' trùng khoảng ngày kết thúc ({ovFrom}..{ovTo}).");
                        }
                    }
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_PaymentTermDetail WHERE PMTermNo = @pt", ("@pt", key));
                    foreach (var d in dto.Details)
                    {
                        var mc = (d.ModelCode ?? "").Trim().ToUpperInvariant();
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_PaymentTermDetail (PMTermNo, ModelCode, ModelName, LogLUDateTime, LogLUBy)
                            VALUES (@pt, @mc, @mn, @now, @by)",
                            ("@pt", key), ("@mc", mc), ("@mn", string.IsNullOrWhiteSpace(d.ModelName) ? mc : d.ModelName.Trim()),
                            ("@now", now), ("@by", actor));
                    }
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", key));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_PaymentTermDetail WHERE PMTermNo = @pt ORDER BY ModelCode ASC", new() { ("@pt", key) });
            return Results.Ok(new { master, details });
        });

        g.MapDelete("/mst-payment-terms/{pmTermNo}", async (string pmTermNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = pmTermNo.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT PMTermNo FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_MstPaymentTermNotFound", $"Không tìm thấy điều khoản thanh toán '{key}'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_PaymentTermDetail WHERE PMTermNo = @pt", ("@pt", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_PaymentTerm WHERE PMTermNo = @pt", ("@pt", key));
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            return Results.Ok(new { deleted = true, pmTermNo = key });
        });

        // =========================================================================
        // 11. FrmQLChuKyDienTu.cs — Quản lý Chữ ký số điện tử Đại lý (Dlr_CA)
        // =========================================================================
        g.MapGet("/dlr-ca", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? caSubject, string? caIsSuer, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = "SELECT AutoID, DealerCode, CaSubject, CaIsSuer, FlagActive, LogLUDateTime, LogLUBy FROM Fin_Dlr_CA WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(caSubject)) { sql += " AND CaSubject LIKE @cs ESCAPE '\\'"; prms.Add(("@cs", LikePattern(caSubject))); }
            if (!string.IsNullOrWhiteSpace(caIsSuer)) { sql += " AND CaIsSuer LIKE @ci ESCAPE '\\'"; prms.Add(("@ci", LikePattern(caIsSuer))); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY AutoID ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/dlr-ca", async (AppDbContext db, ClaimsPrincipal user, FinDlrCaItemDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var subj = (dto.CaSubject ?? "").Trim();
            var issuer = (dto.CaIsSuer ?? "").Trim();
            if (string.IsNullOrEmpty(dl) || string.IsNullOrEmpty(subj) || string.IsNullOrEmpty(issuer))
                return Err(400, "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", "Mã đại lý (DealerCode), Tên chữ ký (CaSubject) và Nhà cung cấp (CaIsSuer) không được để trống.");

            var conn = await OpenConnAsync(db);
            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dl);
            if (dlErr is not null) return dlErr;

            var fAct = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (!ValidFlags.Contains(fAct))
                return Err(400, "ErrHTC.Dlr_CA_Get", "FlagActive chỉ nhận '0' hoặc '1'.");

            var dup = await QuerySingleAsync(conn,
                "SELECT AutoID FROM Fin_Dlr_CA WHERE DealerCode = @dl AND CaSubject = @cs AND CaIsSuer = @ci",
                ("@dl", dl), ("@cs", subj), ("@ci", issuer));
            if (dup is not null)
                return Err(409, "ErrHTC.CommonAppData_BizCheckUKKeyNotUnique", $"Chữ ký '{subj}' thuộc đại lý '{dl}' do '{issuer}' cấp đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                INSERT INTO Fin_Dlr_CA (DealerCode, CaSubject, CaIsSuer, FlagActive, LogLUDateTime, LogLUBy)
                VALUES (@dl, @cs, @ci, @fa, @now, @by)",
                ("@dl", dl), ("@cs", subj), ("@ci", issuer), ("@fa", fAct), ("@now", now), ("@by", actor));
            var created = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Dlr_CA WHERE DealerCode = @dl AND CaSubject = @cs AND CaIsSuer = @ci",
                ("@dl", dl), ("@cs", subj), ("@ci", issuer));
            return Results.Created($"/api/fin/dlr-ca/{I(created!, "AutoID")}", created);
        });

        g.MapPut("/dlr-ca/{autoId:long}", async (long autoId, AppDbContext db, ClaimsPrincipal user, FinDlrCaItemDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Dlr_CA WHERE AutoID = @id", ("@id", autoId));
            if (cur is null)
                return Err(404, "ErrHTC.Dlr_CA_Get", $"Không tìm thấy chữ ký điện tử AutoID={autoId}.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var fAct = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (!ValidFlags.Contains(fAct))
                return Err(400, "ErrHTC.Dlr_CA_Get", "FlagActive chỉ nhận '0' hoặc '1'.");

            var subj = dto.CaSubject is not null ? dto.CaSubject.Trim() : S(cur, "CaSubject");
            var issuer = dto.CaIsSuer is not null ? dto.CaIsSuer.Trim() : S(cur, "CaIsSuer");
            if (string.IsNullOrEmpty(subj) || string.IsNullOrEmpty(issuer))
                return Err(400, "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", "CaSubject và CaIsSuer không được rỗng.");

            var dupUk = await QuerySingleAsync(conn,
                "SELECT AutoID FROM Fin_Dlr_CA WHERE DealerCode = @dl AND CaSubject = @cs AND CaIsSuer = @ci AND AutoID <> @id",
                ("@dl", S(cur, "DealerCode")), ("@cs", subj), ("@ci", issuer), ("@id", autoId));
            if (dupUk is not null)
                return Err(409, "ErrHTC.CommonAppData_BizCheckUKKeyNotUnique", $"Chữ ký '{subj}' thuộc đại lý '{S(cur, "DealerCode")}' do '{issuer}' cấp đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Dlr_CA SET CaSubject = @cs, CaIsSuer = @ci, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                WHERE AutoID = @id",
                ("@cs", subj), ("@ci", issuer), ("@fa", fAct), ("@now", now), ("@by", actor), ("@id", autoId));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Dlr_CA WHERE AutoID = @id", ("@id", autoId)));
        });

        g.MapDelete("/dlr-ca/{autoId:long}", async (long autoId, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Dlr_CA WHERE AutoID = @id", ("@id", autoId));
            if (cur is null)
                return Err(404, "ErrHTC.Dlr_CA_Get", $"Không tìm thấy chữ ký điện tử AutoID={autoId}.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            await ExecAsync(conn, "DELETE FROM Fin_Dlr_CA WHERE AutoID = @id", ("@id", autoId));
            return Results.Ok(new { deleted = true, autoId });
        });

        // =========================================================================
        // 12. FrmBankCarMortage.cs (TERP.BankClient) — Xe đang thế chấp tại Ngân hàng
        //     Port SearchCarVINBankMortage / Bank_CarVIN_Mortage_Get
        // =========================================================================
        g.MapGet("/bank/car-mortgage", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? carId, string? soCode, string? vin,
            string? bankCode, string? dateFrom, string? dateTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT VIN, CarId, SOCode, DealerCode, CVSpecCode, CVMortageBankCode, MBBankName,
                               CVMortageStartDate, RedeemDate, CONo, CODate, CQNo, CQEndDate,
                               CDDeclarationNo, CDCreatedDate, StorageCodeInit, StorageCodeCurrent, StoreDate,
                               TransportMinutesNo, TransportMinutesDate, DlvStartDate, DlvEndDate,
                               CDODDeliveryStartDate, LogLUDateTime, LogLUBy
                        FROM Fin_Bank_CarVINMortage
                        WHERE (RedeemDate IS NULL OR RedeemDate = '')";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank)) { sql += " AND CVMortageBankCode = @bk"; prms.Add(("@bk", scopeBank)); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND CarId LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND SOCode = @so"; prms.Add(("@so", soCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(dateFrom)) { sql += " AND CVMortageStartDate >= @df"; prms.Add(("@df", dateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateTo)) { sql += " AND CVMortageStartDate <= @dt"; prms.Add(("@dt", dateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY CVMortageStartDate DESC, VIN ASC";

            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        // =========================================================================
        // 13. FrmBankGrt.cs (TERP.BankClient) — Tra cứu Bảo lãnh & Tất toán phía Ngân hàng
        //     Port Pmt_Guarantee_Get_New20200327
        // =========================================================================
        g.MapGet("/bank/guarantees", async (
            AppDbContext db, ClaimsPrincipal user,
            string? guaranteeNo, string? bankCode, string? bankGuaranteeNo, string? soCode,
            string? dealerCode, string? guaranteeStatus, string? createdFrom, string? createdTo,
            string? dateOpenFrom, string? dateOpenTo, string? carId, string? vin,
            string? tatToan, string? flagBankMonitor) =>
        {
            await EnsureSchemaAsync(db);
            var fMonitor = string.IsNullOrWhiteSpace(flagBankMonitor) ? "0" : flagBankMonitor.Trim();
            if (!ValidBankMonitorFlags.Contains(fMonitor))
                return Err(400, "ErrHTC.Car_DeliveryOrder_Get_InvalidFlagBankCodeMonitor", "Loại bảo lãnh (flagBankMonitor: 0=Giám sát, 1=Phát hành, 2=Cả hai) không hợp lệ.");

            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT DISTINCT m.GuaranteeNo, m.CreatedDate, m.CreatedBy, m.DealerCode, m.BankCode, m.BankName,
                               m.BankGuaranteeNo, m.BankCodeMonitor, m.GuaranteeType, m.DateOpen, m.DateEnd, m.DateExpired,
                               m.Term, m.TermActual, m.TermWarning, m.GuaranteeStatus, m.DiscountPmtValue, m.TotalAmount,
                               m.ApprovedDate, m.ApprovedBy, m.Remark
                        FROM Fin_Pmt_Guarantee m
                        LEFT JOIN Fin_Pmt_GuaranteeDetail d ON m.GuaranteeNo = d.GuaranteeNo
                        WHERE m.GuaranteeStatus IN ('A', 'F')";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                if (fMonitor == "0") { sql += " AND m.BankCodeMonitor = @sbk"; prms.Add(("@sbk", scopeBank)); }
                else if (fMonitor == "1") { sql += " AND m.BankCode = @sbk"; prms.Add(("@sbk", scopeBank)); }
                else { sql += " AND (m.BankCodeMonitor = @sbk OR m.BankCode = @sbk)"; prms.Add(("@sbk", scopeBank)); }
            }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND m.GuaranteeNo LIKE @g ESCAPE '\\'"; prms.Add(("@g", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND m.BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeStatus)) { sql += " AND m.GuaranteeStatus = @gs"; prms.Add(("@gs", guaranteeStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDate >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDate <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(dateOpenFrom)) { sql += " AND m.DateOpen >= @dof"; prms.Add(("@dof", dateOpenFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateOpenTo)) { sql += " AND m.DateOpen <= @dot"; prms.Add(("@dot", dateOpenTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND d.SO_Code = @so"; prms.Add(("@so", soCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (tatToan == "1") { sql += " AND m.GuaranteeStatus = 'F'"; }
            else if (tatToan == "2") { sql += " AND m.GuaranteeStatus = 'A'"; }
            sql += " ORDER BY m.DateOpen DESC, m.GuaranteeNo DESC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            var dtls = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeDetail ORDER BY GuaranteeNo ASC, Id ASC", new());
            var files = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeAttachFile ORDER BY GuaranteeNo ASC, Id ASC", new());

            var dtlMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dtls)
            {
                var unit = D(d, "UnitPriceActual");
                var gv = D(d, "GrtValue");
                var paidGrt = D(d, "PMPDAmount_SumForGuarantee");
                var paidSum = D(d, "PMPDAmount_Sum");
                d["PMGDPercentGP"] = unit > 0 ? Math.Round(gv * 100m / unit, 2) : 0m;
                d["PMPDGuaranteeRemain"] = gv - paidGrt;
                d["PMPDPercentGG"] = gv > 0 ? Math.Round(paidGrt * 100m / gv, 2) : 0m;
                d["PMPDRemain"] = unit - paidSum;
                var k = S(d, "GuaranteeNo");
                if (!dtlMap.TryGetValue(k, out var list)) { list = new(); dtlMap[k] = list; }
                list.Add(d);
            }
            var fileMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                var k = S(f, "GuaranteeNo");
                if (!fileMap.TryGetValue(k, out var list)) { list = new(); fileMap[k] = list; }
                list.Add(f);
            }
            foreach (var m in masters)
            {
                var k = S(m, "GuaranteeNo");
                m["Details"] = dtlMap.TryGetValue(k, out var dl) ? dl : new List<Dictionary<string, object?>>();
                m["AttachFiles"] = fileMap.TryGetValue(k, out var fl) ? fl : new List<Dictionary<string, object?>>();
            }
            return Results.Ok(new { count = masters.Count, items = masters });
        });

        // =========================================================================
        // 14. FrmBankDO.cs (TERP.BankClient) — Lệnh xuất xe phía Ngân hàng
        //     Port Car_DeliveryOrder_Get
        // =========================================================================
        g.MapGet("/bank/delivery-orders", async (
            AppDbContext db, ClaimsPrincipal user,
            string? deliveryOrderNo, string? dealerCode, string? soCode, string? deliveryOrderStatus,
            string? createdFrom, string? createdTo, string? carId, string? vin,
            string? bankCode, string? bankGuaranteeNo, string? flagBankMonitor) =>
        {
            await EnsureSchemaAsync(db);
            var fMonitor = string.IsNullOrWhiteSpace(flagBankMonitor) ? "0" : flagBankMonitor.Trim();
            if (!ValidBankMonitorFlags.Contains(fMonitor))
                return Err(400, "ErrHTC.Car_DeliveryOrder_Get_InvalidFlagBankCodeMonitor", "Loại bảo lãnh (flagBankMonitor: 0=Giám sát, 1=Phát hành, 2=Cả hai) không hợp lệ.");

            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT DISTINCT cdo.DeliveryOrderNo, cdo.DealerCode, cdo.DeliveryAddress,
                               cdo.TransportCompanyName, cdo.TransportCompanyPhoneNo, cdo.DeliveryOrderStatus,
                               cdo.CreatedDate, cdo.CreatedBy, cdo.ApprovedDate1, cdo.ApprovedDate2
                        FROM Fin_Bank_DeliveryOrder cdo
                        LEFT JOIN Fin_Bank_DeliveryOrderDetail cdod ON cdo.DeliveryOrderNo = cdod.DeliveryOrderNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND cdo.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                if (fMonitor == "0") { sql += " AND cdod.BankCodeMonitor = @sbk"; prms.Add(("@sbk", scopeBank)); }
                else if (fMonitor == "1") { sql += " AND cdod.PMGBankCode = @sbk"; prms.Add(("@sbk", scopeBank)); }
                else { sql += " AND (cdod.BankCodeMonitor = @sbk OR cdod.PMGBankCode = @sbk)"; prms.Add(("@sbk", scopeBank)); }
            }
            if (!string.IsNullOrWhiteSpace(deliveryOrderNo)) { sql += " AND cdo.DeliveryOrderNo LIKE @do ESCAPE '\\'"; prms.Add(("@do", LikePattern(deliveryOrderNo))); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND cdod.CCSOCode = @so"; prms.Add(("@so", soCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(deliveryOrderStatus)) { sql += " AND cdo.DeliveryOrderStatus = @st"; prms.Add(("@st", deliveryOrderStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND cdo.CreatedDate >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND cdo.CreatedDate <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND cdod.CarId LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND cdod.DeliveryVIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND cdod.PMGBankGuaranteeNo LIKE @bgn ESCAPE '\\'"; prms.Add(("@bgn", LikePattern(bankGuaranteeNo))); }
            sql += " ORDER BY cdo.CreatedDate DESC, cdo.DeliveryOrderNo DESC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            var dtls = await QueryRowsAsync(conn, "SELECT * FROM Fin_Bank_DeliveryOrderDetail ORDER BY DeliveryOrderNo ASC, Id ASC", new());
            var dtlMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dtls)
            {
                var k = S(d, "DeliveryOrderNo");
                if (!dtlMap.TryGetValue(k, out var list)) { list = new(); dtlMap[k] = list; }
                list.Add(d);
            }
            foreach (var m in masters)
            {
                var k = S(m, "DeliveryOrderNo");
                m["Details"] = dtlMap.TryGetValue(k, out var list) ? list : new List<Dictionary<string, object?>>();
            }
            return Results.Ok(new { count = masters.Count, items = masters });
        });
    }

    // =========================================================================
    // Schema SQLite + Postgres idempotent — gọi chung FinanceModuleEndpoints + Wave 5
    // =========================================================================
    internal static async Task EnsureSchemaAsync(AppDbContext db)
    {
        await FinanceModuleEndpoints.EnsureSchemaAsync(db);
        await FinanceModuleWave5Endpoints.EnsureSchemaAsync(db);
        if (_wave6SchemaReady) return;
        await _wave6SchemaLock.WaitAsync();
        try
        {
            if (_wave6SchemaReady) return;
            var isPg = db.Database.IsNpgsql();
            var idCol = isPg ? "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
            var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
            var pctCol = isPg ? "DOUBLE PRECISION" : "REAL";
            var conn = await OpenConnAsync(db);

            var ddls = new[]
            {
                @"CREATE TABLE IF NOT EXISTS Fin_Car_InvoiceList (
                    InvoiceListCode TEXT PRIMARY KEY,
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Car_InvoiceListDetail (
                    Id {idCol},
                    CarId TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    InvoiceListCode TEXT NOT NULL DEFAULT '',
                    InvoiceNo TEXT NOT NULL DEFAULT '',
                    InvoiceDate TEXT NOT NULL DEFAULT '',
                    InvoiceDealerCode TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Mst_BankDealer (
                    Id {idCol},
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DealerName TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    BankName TEXT NOT NULL DEFAULT '',
                    CreditContractNo TEXT NOT NULL DEFAULT '',
                    CreditContractDate TEXT NOT NULL DEFAULT '',
                    CreditAmount {numCol} NOT NULL DEFAULT 0,
                    BankBranchCode TEXT NOT NULL DEFAULT '',
                    BankBranchName TEXT NOT NULL DEFAULT '',
                    FlagBankGrt TEXT NOT NULL DEFAULT '0',
                    FlagBankPmt TEXT NOT NULL DEFAULT '0',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT '',
                    UNIQUE(DealerCode, BankCode)
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Mst_UnitPriceAVN (
                    Id {idCol},
                    AVNCode TEXT NOT NULL DEFAULT '',
                    UnitPriceAVN {numCol} NOT NULL DEFAULT 0,
                    EffDateTime TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT '',
                    UNIQUE(AVNCode, EffDateTime)
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_CarInvoice (
                    SpecCode TEXT PRIMARY KEY,
                    VehiclesType TEXT NOT NULL DEFAULT '',
                    NumberOfSeats INT NOT NULL DEFAULT 5,
                    CarType TEXT NOT NULL DEFAULT '',
                    VAT INT NOT NULL DEFAULT 10,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_CabinCertificate (
                    CabinCertificateNo TEXT PRIMARY KEY,
                    CarType TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Mst_PaymentTerm (
                    PMTermNo TEXT PRIMARY KEY,
                    EffectiveDateFrom TEXT NOT NULL DEFAULT '',
                    EffectiveDateTo TEXT NOT NULL DEFAULT '',
                    DepositPercent {pctCol} NOT NULL DEFAULT 0,
                    GuaranteePercent {pctCol} NOT NULL DEFAULT 0,
                    GuaranteeDays INT NOT NULL DEFAULT 0,
                    DepositDutyEndDays INT NOT NULL DEFAULT 0,
                    GuaranteeEndDays INT NOT NULL DEFAULT 0,
                    DepositDealDateDays INT NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Mst_PaymentTermDetail (
                    Id {idCol},
                    PMTermNo TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    ModelName TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Dlr_CA (
                    AutoID {idCol},
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CaSubject TEXT NOT NULL DEFAULT '',
                    CaIsSuer TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Bank_CarVINMortage (
                    VIN TEXT PRIMARY KEY,
                    CarId TEXT NOT NULL DEFAULT '',
                    SOCode TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CVSpecCode TEXT NOT NULL DEFAULT '',
                    CVMortageBankCode TEXT NOT NULL DEFAULT '',
                    MBBankName TEXT NOT NULL DEFAULT '',
                    CVMortageStartDate TEXT NOT NULL DEFAULT '',
                    RedeemDate TEXT NOT NULL DEFAULT '',
                    CONo TEXT NOT NULL DEFAULT '',
                    CODate TEXT NOT NULL DEFAULT '',
                    CQNo TEXT NOT NULL DEFAULT '',
                    CQEndDate TEXT NOT NULL DEFAULT '',
                    CDDeclarationNo TEXT NOT NULL DEFAULT '',
                    CDCreatedDate TEXT NOT NULL DEFAULT '',
                    StorageCodeInit TEXT NOT NULL DEFAULT '',
                    StorageCodeCurrent TEXT NOT NULL DEFAULT '',
                    StoreDate TEXT NOT NULL DEFAULT '',
                    TransportMinutesNo TEXT NOT NULL DEFAULT '',
                    TransportMinutesDate TEXT NOT NULL DEFAULT '',
                    DlvStartDate TEXT NOT NULL DEFAULT '',
                    DlvEndDate TEXT NOT NULL DEFAULT '',
                    CDODDeliveryStartDate TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Bank_DeliveryOrder (
                    DeliveryOrderNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DeliveryAddress TEXT NOT NULL DEFAULT '',
                    TransportCompanyName TEXT NOT NULL DEFAULT '',
                    TransportCompanyPhoneNo TEXT NOT NULL DEFAULT '',
                    DeliveryOrderStatus TEXT NOT NULL DEFAULT 'A',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    ApprovedDate1 TEXT NOT NULL DEFAULT '',
                    ApprovedDate2 TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Bank_DeliveryOrderDetail (
                    Id {idCol},
                    DeliveryOrderNo TEXT NOT NULL DEFAULT '',
                    CarId TEXT NOT NULL DEFAULT '',
                    StorageCode TEXT NOT NULL DEFAULT '',
                    DeliveryVIN TEXT NOT NULL DEFAULT '',
                    DeliveryOutDate TEXT NOT NULL DEFAULT '',
                    TransportMinutesExpectedDate TEXT NOT NULL DEFAULT '',
                    DeliveryEndDate TEXT NOT NULL DEFAULT '',
                    DeliveryRemark TEXT NOT NULL DEFAULT '',
                    ConfirmStatus TEXT NOT NULL DEFAULT 'P',
                    ConfirmRemark TEXT NOT NULL DEFAULT '',
                    ConfirmDate TEXT NOT NULL DEFAULT '',
                    ConfirmBy TEXT NOT NULL DEFAULT '',
                    PMGGuaranteeNo TEXT NOT NULL DEFAULT '',
                    PMGDealerCode TEXT NOT NULL DEFAULT '',
                    PMGBankCode TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    PMGBankGuaranteeNo TEXT NOT NULL DEFAULT '',
                    PMGDGuaranteeValue {numCol} NOT NULL DEFAULT 0,
                    PMGDGuaranteeValueOrg {numCol} NOT NULL DEFAULT 0,
                    CCSOCode TEXT NOT NULL DEFAULT '',
                    CCUnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    CVSpecCode TEXT NOT NULL DEFAULT '',
                    CVModelCode TEXT NOT NULL DEFAULT '',
                    CVColorCode TEXT NOT NULL DEFAULT '',
                    CVEngineNo TEXT NOT NULL DEFAULT '',
                    GrtPercent {pctCol} NOT NULL DEFAULT 0,
                    MCP_CV_SpecDescription TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                // Bảo đảm bảng W3 tồn tại nếu W6 kiểm tra tham chiếu AVN
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_PaymentAVNDetail (
                    Id {idCol},
                    PaymentNo TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    AVNCode TEXT NOT NULL DEFAULT '',
                    UnitPriceAVN {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )"
            };

            foreach (var ddl in ddls)
                await ExecAsync(conn, ddl);

            // Idempotent ALTER bổ sung cột cho bảng dùng chung W1-W5
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_GuaranteeAttachFile", "FileIndex", "INT NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_GuaranteeAttachFile", "GrtFileRemark", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_GuaranteeDetail", "DateStartUpdateDTime", "TEXT NOT NULL DEFAULT ''");

            // Seed idempotent dữ liệu mẫu Wave 6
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

            var ivlCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Car_InvoiceList");
            if (ivlCnt is not null && I(ivlCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Car_InvoiceList (InvoiceListCode, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES ('IVL-SEED-2026-001', @now, 'system', '1', @now, 'system')", ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Car_InvoiceListDetail
                    (CarId, VIN, InvoiceListCode, InvoiceNo, InvoiceDate, InvoiceDealerCode, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES
                    ('CAR-W4-001', 'RLUB123456789W401', 'IVL-SEED-2026-001', '0000125', @dt, 'VN049', '1', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var bdCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_BankDealer");
            if (bdCnt is not null && I(bdCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_BankDealer
                    (DealerCode, DealerName, BankCode, BankName, CreditContractNo, CreditContractDate, CreditAmount,
                     BankBranchCode, BankBranchName, FlagBankGrt, FlagBankPmt, FlagActive, Remark, LogLUDateTime, LogLUBy)
                    VALUES
                    ('VN049', 'Hyundai Giải Phóng', 'TCB', 'Ngân hàng TMCP Kỹ thương Việt Nam (Techcombank)', 'HDTD-VN049-01', @dt, 50000000000, 'TCB-HN', 'TCB Chi nhánh Hà Nội', '1', '1', '1', 'Hạn mức BL & TT', @now, 'system'),
                    ('VN015', 'Hyundai Hà Đông', 'MBB', 'Ngân hàng TMCP Quân đội (MBBank)', 'HDTD-VN015-01', @dt, 30000000000, 'MBB-HD', 'MBB Chi nhánh Hà Đông', '1', '1', '1', 'Hạn mức BL & TT', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var avnCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_UnitPriceAVN");
            if (avnCnt is not null && I(avnCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_UnitPriceAVN (AVNCode, UnitPriceAVN, EffDateTime, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES
                    ('AVN-ACCENT-2026', 12000000, @dt, '1', @now, 'system'),
                    ('AVN-TUCSON-2026', 18500000, @dt, '1', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var ciCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_CarInvoice");
            if (ciCnt is not null && I(ciCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_CarInvoice (SpecCode, VehiclesType, NumberOfSeats, CarType, VAT, LogLUDateTime, LogLUBy)
                    VALUES
                    ('ACC-1.5AT', 'HYUNDAI', 5, 'Xe ô tô con 5 chỗ', 10, @now, 'system'),
                    ('TUC-2.0AT', 'HYUNDAI', 5, 'Xe ô tô con 5 chỗ SUV', 10, @now, 'system')",
                    ("@now", now));
            }

            var ccCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_CabinCertificate");
            if (ccCnt is not null && I(ccCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_CabinCertificate (CabinCertificateNo, CarType, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES
                    ('GCN-PORTER-001', 'Xe tải thùng mui bạt', '1', @now, 'system'),
                    ('GCN-MIGHTY-002', 'Xe tải thùng kín', '1', @now, 'system')",
                    ("@now", now));
            }

            var ptCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_PaymentTerm");
            if (ptCnt is not null && I(ptCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_PaymentTerm
                    (PMTermNo, EffectiveDateFrom, EffectiveDateTo, DepositPercent, GuaranteePercent, GuaranteeDays,
                     DepositDutyEndDays, GuaranteeEndDays, DepositDealDateDays, LogLUDateTime, LogLUBy)
                    VALUES
                    ('PMT-SEED-2026-01', @dt, @exp, 10, 90, 30, 5, 10, 3, @now, 'system')",
                    ("@dt", today), ("@exp", nextMonth), ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_PaymentTermDetail (PMTermNo, ModelCode, ModelName, LogLUDateTime, LogLUBy)
                    VALUES
                    ('PMT-SEED-2026-01', 'ACCENT', 'Hyundai Accent', @now, 'system'),
                    ('PMT-SEED-2026-01', 'TUCSON', 'Hyundai Tucson', @now, 'system')",
                    ("@now", now));
            }

            var caCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Dlr_CA");
            if (caCnt is not null && I(caCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Dlr_CA (DealerCode, CaSubject, CaIsSuer, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES
                    ('VN049', 'CN=Công ty CP Ô tô Hyundai Giải Phóng', 'VNPT-CA', '1', @now, 'system'),
                    ('VN015', 'CN=Công ty TNHH Hyundai Hà Đông', 'Viettel-CA', '1', @now, 'system')",
                    ("@now", now));
            }

            var bcmCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Bank_CarVINMortage");
            if (bcmCnt is not null && I(bcmCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Bank_CarVINMortage
                    (VIN, CarId, SOCode, DealerCode, CVSpecCode, CVMortageBankCode, MBBankName, CVMortageStartDate, RedeemDate,
                     CONo, CODate, CQNo, CQEndDate, CDDeclarationNo, CDCreatedDate, StorageCodeInit, StorageCodeCurrent,
                     StoreDate, TransportMinutesNo, TransportMinutesDate, DlvStartDate, DlvEndDate, CDODDeliveryStartDate, LogLUDateTime, LogLUBy)
                    VALUES
                    ('RLUB123456789W501', 'CAR-W5-001', 'SO-W5-001', 'VN049', 'ACC-1.5AT', 'TCB', 'Ngân hàng TMCP Kỹ thương Việt Nam (Techcombank)', @dt, '',
                     'CO-W5-001', @dt, 'CQ-W5-001', @exp, 'TKHQ-W5-001', @dt, 'KHO-NB', 'KHO-VN049',
                     @dt, 'BBBG-W5-001', @dt, @dt, @dt, @dt, @now, 'system')",
                    ("@dt", today), ("@exp", nextMonth), ("@now", now));
            }

            var bdoCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Bank_DeliveryOrder");
            if (bdoCnt is not null && I(bdoCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Bank_DeliveryOrder
                    (DeliveryOrderNo, DealerCode, DeliveryAddress, TransportCompanyName, TransportCompanyPhoneNo,
                     DeliveryOrderStatus, CreatedDate, CreatedBy, ApprovedDate1, ApprovedDate2, LogLUDateTime, LogLUBy)
                    VALUES
                    ('DO-SEED-2026-001', 'VN049', 'Km 10 Ngọc Hồi, Thanh Trì, Hà Nội', 'Vận tải VinaCore Logistics', '02438611223',
                     'A', @now, 'system', @now, @now, @now, 'system')",
                    ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Bank_DeliveryOrderDetail
                    (DeliveryOrderNo, CarId, StorageCode, DeliveryVIN, DeliveryOutDate, TransportMinutesExpectedDate,
                     DeliveryEndDate, DeliveryRemark, ConfirmStatus, PMGGuaranteeNo, PMGDealerCode, PMGBankCode,
                     BankCodeMonitor, PMGBankGuaranteeNo, PMGDGuaranteeValue, PMGDGuaranteeValueOrg, CCSOCode,
                     CCUnitPriceActual, CVSpecCode, CVModelCode, CVColorCode, CVEngineNo, GrtPercent, MCP_CV_SpecDescription, LogLUDateTime, LogLUBy)
                    VALUES
                    ('DO-SEED-2026-001', 'CAR-W4-001', 'KHO-NB', 'RLUB123456789W401', @dt, @dt,
                     @dt, 'Xuất xe theo BL BL-TCB-2026-001', 'P', 'GRT-SEED-2026-001', 'VN049', 'TCB',
                     'VCB', 'BL-TCB-2026-001', 500000000, 500000000, 'SO-W4-001',
                     600000000, 'ACC-1.5AT', 'ACCENT', 'W', 'G4FGW4001', 83.33, 'Accent 1.5 AT', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            _wave6SchemaReady = true;
        }
        finally
        {
            _wave6SchemaLock.Release();
        }
    }
}

// =========================================================================
// DTOs Wave 6 (14 màn Finance)
// =========================================================================
public record FinEditGrtDetailDto(
    string? GuaranteeNo, string? CarID, string? DateStart, string? DateExpired,
    decimal? GrtValue, string? FlagDtlDiscount);

public record FinEditGrtBatchDto(List<FinEditGrtDetailDto>? Items);

public record FinGrtAttachFileSaveItemDto(
    string? FileIndex, string? GrtFileName, string? GrtFilePath, string? GrtFileRemark, long? FileSizeBytes);

public record FinSaveGrtFilesDto(List<FinGrtAttachFileSaveItemDto>? Files);

public record FinCarInvoiceListDetailDto(
    string? CarId, string? VIN, string? InvoiceNo, string? InvoiceDate, string? InvoiceDealerCode);

public record FinCarInvoiceListCreateDto(
    string? InvoiceListCode, string? CreatedDate, List<FinCarInvoiceListDetailDto>? Details);

public record FinMstBankDealerDto(
    string? DealerCode, string? DealerName, string? BankCode, string? BankName,
    string? CreditContractNo, string? CreditContractDate, decimal? CreditAmount,
    string? BankBranchCode, string? BankBranchName,
    string? FlagBankGrt, string? FlagBankPmt, string? FlagActive, string? Remark);

public record FinMstAvnPriceItemDto(
    string? AVNCode, decimal? UnitPriceAVN, string? EffDateTime, string? FlagActive);

public record FinMstAvnPriceSaveDto(string? FlagIsDelete, List<FinMstAvnPriceItemDto>? Items);

public record FinMstCarInvoiceItemDto(
    string? SpecCode, string? VehiclesType, int? NumberOfSeats, string? CarType, int? VAT, string? Action);

public record FinMstCarInvoiceBatchDto(List<FinMstCarInvoiceItemDto>? Items);

public record FinMstCabinCertItemDto(
    string? CabinCertificateNo, string? CarType, string? FlagActive, string? Action);

public record FinMstCabinCertBatchDto(List<FinMstCabinCertItemDto>? Items);

public record FinPaymentTermDetailDto(string? ModelCode, string? ModelName);

public record FinPaymentTermDto(
    string? PMTermNo, string? EffectiveDateFrom, string? EffectiveDateTo,
    decimal? DepositPercent, decimal? GuaranteePercent, int? GuaranteeDays,
    int? DepositDutyEndDays, int? GuaranteeEndDays, int? DepositDealDateDays,
    List<FinPaymentTermDetailDto>? Details);

public record FinDlrCaItemDto(
    string? DealerCode, string? CaSubject, string? CaIsSuer, string? FlagActive);
