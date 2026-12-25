using System.Data.Common;
using System.Globalization;
using System.Net.Mail;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Ngân hàng / Bảo lãnh / Thế chấp / Hóa đơn GTGT — Wave 5 (14 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (ErrHTC.*), dealer/HTC scoping,
/// transaction + rollback + ChangeTracker.Clear(), và partial PUT anti-wipe được cô lập hoàn toàn trong file này.
/// 0 dòng sửa trong Program.cs; chỉ gắn +1 dòng app.MapFinanceWave5Endpoints() trong FinanceModuleEndpoints.cs.
/// </summary>
public static class FinanceModuleWave5Endpoints
{
    private static readonly SemaphoreSlim _wave5SchemaLock = new(1, 1);
    private static volatile bool _wave5SchemaReady;

    private static readonly HashSet<string> ValidFlags = new(StringComparer.Ordinal) { "0", "1" };
    private static readonly HashSet<string> ValidFlagisHTC = new(StringComparer.Ordinal) { "1", "2" };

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

    private static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // =========================================================================
    // Helpers: Phân quyền Đại lý / HTC Direct & Redact
    // =========================================================================
    // Dùng chung CheckHTCDirectAsync / CheckDealerAccessAsync / ResolveDealerScopeAsync từ FinanceModuleEndpoints

    public static void MapFinanceWave5Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmNewGrt.cs — Tạo mới Bảo lãnh & File đính kèm (Pmt_Guarantee)
        //    Bổ sung next-no + attach-files dùng chung với /api/fin/guarantees (W2)
        // =========================================================================
        g.MapGet("/guarantees/next-no", async (AppDbContext db, string? dealerCode) =>
        {
            await EnsureSchemaAsync(db);
            var dl = string.IsNullOrWhiteSpace(dealerCode) ? "HTC" : dealerCode.Trim().ToUpperInvariant();
            var suffix = Random.Shared.Next(100, 999);
            return Results.Ok(new { guaranteeNo = $"GRT.{dl}.{DateTime.Now:yyMMddHHmm}{suffix}" });
        });

        g.MapPost("/guarantees/{grtNo}/attach-files", async (string grtNo, AppDbContext db, ClaimsPrincipal user, FinGrtAttachFilesBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (dto.Files is null || dto.Files.Count == 0)
                return Err(400, "ErrHTC.PaymentGuarantee_SaveFile_Input_GuaranteeAttachFileTblNotFound", "Danh sách file đính kèm bảo lãnh không được rỗng.");

            foreach (var f in dto.Files)
            {
                if (string.IsNullOrWhiteSpace(f.GrtFileName))
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGrtFileName", "Tên file đính kèm (GrtFileName) không được để trống.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var f in dto.Files)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GuaranteeAttachFile (GuaranteeNo, GrtFileName, GrtFilePath, FileSizeBytes, LogLUDateTime, LogLUBy)
                        VALUES (@g, @fn, @fp, @sz, @now, @by)",
                        ("@g", key), ("@fn", f.GrtFileName!.Trim()),
                        ("@fp", f.GrtFilePath?.Trim() ?? ""), ("@sz", f.FileSizeBytes ?? 0),
                        ("@now", now), ("@by", actor));
                }
                await ExecTxAsync(conn, tx,
                    "UPDATE Fin_Pmt_Guarantee SET FlagUpdateGrtFile = '1', LogLUDateTime = @now, LogLUBy = @by WHERE GuaranteeNo = @g",
                    ("@now", now), ("@by", actor), ("@g", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var files = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g ORDER BY Id ASC",
                new List<(string, object?)> { ("@g", key) });
            return Results.Ok(new { guaranteeNo = key, count = files.Count, files });
        });

        g.MapDelete("/guarantees/{grtNo}/attach-files/{fileId:long}", async (string grtNo, long fileId, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "GuaranteeStatus") == "A")
                return Err(400, "ErrHTC.PaymentGuarantee_SaveFile_NotAllowDeleteFile", "Không được phép xóa file đính kèm của bảo lãnh đã duyệt (A).");

            var n = await ExecAsync(conn, "DELETE FROM Fin_Pmt_GuaranteeAttachFile WHERE Id = @id AND GuaranteeNo = @g", ("@id", fileId), ("@g", key));
            if (n == 0)
                return Err(404, "ErrHTC.PaymentGuarantee_SaveFile_Input_GuaranteeAttachFileTblNotFound", $"Không tìm thấy file đính kèm #{fileId} của bảo lãnh '{key}'.");

            return Results.Ok(new { deleted = true, guaranteeNo = key, id = fileId });
        });

        // =========================================================================
        // 2. FrmUpdate_Pmt_Payment.cs — Cập nhật Lãi suất & Kỳ hạn vay (Pmt_Payment)
        //    Biz gốc: Pmt_Payment_UpdateInterestRate_LoanPeriod (BizHTC.MBBank.cs:3703)
        // =========================================================================
        g.MapGet("/pm-interest-rate", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentNo, string? dealerCode, string? vin, string? paymentStatus, string? funds) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT p.PaymentNo, p.DealerCode, p.PaymentType, p.Funds, p.BankLending,
                               p.BankCodeSend, p.BankCodeReceive, p.TotalAmount, p.PaymentStatus,
                               p.InterestRate, p.LoanPeriod, p.CreatedDate, p.LogLUDateTime, p.LogLUBy,
                               COALESCE(d.CarId, '') AS CarId, COALESCE(d.VIN, '') AS VIN
                        FROM Fin_Pmt_Payment p
                        LEFT JOIN Fin_Pmt_PaymentDetail d ON d.PaymentNo = p.PaymentNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND p.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentNo)) { sql += " AND p.PaymentNo LIKE @pm ESCAPE '\\'"; prms.Add(("@pm", LikePattern(paymentNo))); }
            if (!string.IsNullOrWhiteSpace(paymentStatus)) { sql += " AND p.PaymentStatus = @st"; prms.Add(("@st", paymentStatus.Trim())); }
            var effFunds = string.IsNullOrWhiteSpace(funds) ? "0" : funds.Trim();
            if (!string.Equals(effFunds, "ALL", StringComparison.OrdinalIgnoreCase)) { sql += " AND p.Funds = @fn"; prms.Add(("@fn", effFunds)); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY p.CreatedDate DESC, p.PaymentNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/pm-interest-rate/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinUpdatePmInterestBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_Payment_UpdateInterestRate_LoanPeriod_TableBlank",
                    "Bảng dữ liệu cập nhật Lãi suất / Kỳ hạn vay (Pmt_Payment) không được rỗng.");

            foreach (var it in dto.Items)
            {
                if (string.IsNullOrWhiteSpace(it.PaymentNo))
                    return Err(400, "ErrHTC.CommonAppData_PaymentPaymentNotFound", "Số thanh toán (PaymentNo) không được để trống.");
                if (!it.InterestRate.HasValue || it.InterestRate.Value < 0m || it.InterestRate.Value > 100m)
                    return Err(400, "ErrHTC.Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidInterestRate",
                        $"Lãi suất thanh toán '{it.PaymentNo}' phải nằm trong khoảng [0, 100].");
                if (!it.LoanPeriod.HasValue || it.LoanPeriod.Value < 0)
                    return Err(400, "ErrHTC.Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidLoanPeriod",
                        $"Kỳ hạn vay thanh toán '{it.PaymentNo}' phải >= 0.");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<string>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var pmNo = it.PaymentNo!.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT PaymentNo FROM Fin_Pmt_Payment WHERE PaymentNo = @pm", ("@pm", pmNo));
                    if (cur is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{pmNo}'.");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Payment
                        SET InterestRate = @rate, LoanPeriod = @period, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PaymentNo = @pm",
                        ("@rate", it.InterestRate!.Value),
                        ("@period", it.LoanPeriod!.Value),
                        ("@now", now), ("@by", actor), ("@pm", pmNo));
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_PaymentDetail
                        SET InterestRate = @rate, LoanPeriod = @period, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PaymentNo = @pm",
                        ("@rate", it.InterestRate!.Value),
                        ("@period", it.LoanPeriod!.Value),
                        ("@now", now), ("@by", actor), ("@pm", pmNo));
                    updated.Add(pmNo);
                }
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, paymentNos = updated });
        });

        // =========================================================================
        // 3 & 4. FrmNewRM_ReqMortgage.cs & FrmMngRM_ReqMortgage.cs
        //        Đề nghị thế chấp xe (RM_ReqMortgage + RM_ReqMortgageDtl)
        //        Biz gốc: BizHTC.GiaiChap.cs (RM_ReqMortgage_Create / Get / Approve / Delete)
        // =========================================================================
        g.MapGet("/rm-mortgages/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { reqRMNo = $"RM.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/rm-mortgages/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? mortageBankCode, string? vin, string? modelCode) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            // Lấy các VIN từ Fin_Pmt_GuaranteeDetail hoặc Fin_VAT_HTCInvoiceDetail chưa nằm trong RM_ReqMortgageDtl đang hiệu lực (P/A)
            var sql = @"SELECT DISTINCT d.VIN, d.CarID, d.ModelCode, d.SpecDescription, g.BankCode AS GuaranteeBankCode
                        FROM Fin_Pmt_GuaranteeDetail d
                        LEFT JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE d.VIN <> ''
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_RM_ReqMortgageDtl r WHERE r.VIN = d.VIN AND r.RMDtlStatus IN ('P', 'A')
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(mortageBankCode)) { sql += " AND g.BankCode = @bk"; prms.Add(("@bk", mortageBankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND UPPER(d.ModelCode) LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode.ToUpperInvariant()))); }
            sql += " ORDER BY d.VIN ASC LIMIT 200";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/rm-mortgages", async (
            AppDbContext db, ClaimsPrincipal user,
            string? reqRMNo, string? mortageBankCode, string? rmStatus, string? rmDtlStatus,
            string? vin, string? carId, string? createFrom, string? createTo, string? approveDateFrom, string? approveDateTo) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT m.ReqRMNo, m.MortageBankCode, b.BankName AS MortageBankName,
                               m.MortageDate, m.RMStatus, m.CreatedDate, m.CreatedBy,
                               m.ApprovedDate, m.ApprovedBy, m.Remark, m.LUDateTime, m.LUBy, m.LogLUDateTime, m.LogLUBy
                        FROM Fin_RM_ReqMortgage m
                        LEFT JOIN Fin_Mst_Bank b ON b.BankCode = m.MortageBankCode
                        LEFT JOIN Fin_RM_ReqMortgageDtl d ON d.ReqRMNo = m.ReqRMNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(reqRMNo)) { sql += " AND m.ReqRMNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(reqRMNo))); }
            if (!string.IsNullOrWhiteSpace(mortageBankCode)) { sql += " AND m.MortageBankCode = @bk"; prms.Add(("@bk", mortageBankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(rmStatus)) { sql += " AND m.RMStatus = @st"; prms.Add(("@st", rmStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(rmDtlStatus)) { sql += " AND d.RMDtlStatus = @dst"; prms.Add(("@dst", rmDtlStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND UPPER(d.CarID) LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createFrom)) { sql += " AND m.CreatedDate >= @cf"; prms.Add(("@cf", createFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createTo)) { sql += " AND m.CreatedDate <= @ct"; prms.Add(("@ct", createTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(approveDateFrom)) { sql += " AND m.ApprovedDate >= @adf"; prms.Add(("@adf", approveDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(approveDateTo)) { sql += " AND m.ApprovedDate <= @adt"; prms.Add(("@adt", approveDateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY m.CreatedDate DESC, m.ReqRMNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/rm-mortgages/{reqRMNo}", async (string reqRMNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, @"
                SELECT m.*, b.BankName AS MortageBankName
                FROM Fin_RM_ReqMortgage m
                LEFT JOIN Fin_Mst_Bank b ON b.BankCode = m.MortageBankCode
                WHERE m.ReqRMNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{key}'.");

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/rm-mortgages", async (AppDbContext db, ClaimsPrincipal user, FinRmReqMortgageCreateDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var reqRMNo = string.IsNullOrWhiteSpace(dto.ReqRMNo) ? $"RM.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" : dto.ReqRMNo.Trim();
            if (reqRMNo.Length < 4)
                return Err(400, "ErrHTC.RM_ReqMortgage_Create_InvalidReqRMNo", "Số đề nghị thế chấp (ReqRMNo) không hợp lệ.");

            var bankCode = (dto.MortageBankCode ?? "").Trim();
            if (string.IsNullOrEmpty(bankCode))
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Ngân hàng bàn giao tài sản (MortageBankCode) không được để trống.");

            var details = dto.Details ?? new List<FinRmReqMortgageDtlDto>();
            if (details.Count == 0)
                return Err(400, "ErrHTC.RM_ReqMortgage_Create_TableDetailBeBlank", "Danh sách xe thế chấp không được rỗng.");

            var seenVins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in details)
            {
                var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin))
                    return Err(400, "ErrHTC.RM_ReqMortgage_Create_TableDetailBeBlank", "Số VIN chi tiết thế chấp không được để trống.");
                if (!seenVins.Add(vin))
                    return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlExist", $"Trùng số VIN '{vin}' trong đề nghị thế chấp.");
            }

            var conn = await OpenConnAsync(db);
            var bankRow = await QuerySingleAsync(conn, "SELECT BankCode, FlagMortageBank FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
            if (bankRow is null)
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Không tìm thấy ngân hàng hoạt động '{bankCode}'.");
            if (S(bankRow, "FlagMortageBank") != "1")
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Ngân hàng '{bankCode}' chưa được cấu hình nhận thế chấp (FlagMortageBank = '1').");

            var dupMaster = await QuerySingleAsync(conn, "SELECT ReqRMNo FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", reqRMNo));
            if (dupMaster is not null)
                return Err(400, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageExist", $"Số đề nghị thế chấp '{reqRMNo}' đã tồn tại.");

            foreach (var d in details)
            {
                var vin = d.VIN!.Trim().ToUpperInvariant();
                var knownCar = await QuerySingleAsync(conn, @"
                    SELECT VIN FROM Fin_Pmt_GuaranteeDetail WHERE UPPER(VIN) = @vin
                    UNION ALL SELECT VIN FROM Fin_VAT_HTCInvoiceDetail WHERE UPPER(VIN) = @vin
                    UNION ALL SELECT VIN FROM Fin_BankGpsDealer WHERE UPPER(VIN) = @vin
                    LIMIT 1", ("@vin", vin));
                if (knownCar is null)
                    return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound",
                        $"Không tìm thấy dữ liệu xe VIN '{vin}' trong hệ thống bảo lãnh/hóa đơn/GPS để lập thế chấp.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            var mortageDate = string.IsNullOrWhiteSpace(dto.MortageDate) ? now : dto.MortageDate.Trim();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    var activeVin = await QuerySingleTxAsync(conn, tx,
                        "SELECT ReqRMNo FROM Fin_RM_ReqMortgageDtl WHERE UPPER(VIN) = @vin AND RMDtlStatus IN ('P', 'A')",
                        ("@vin", vin));
                    if (activeVin is not null)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlExist",
                            $"Xe VIN '{vin}' đang nằm trong đề nghị thế chấp hiệu lực '{S(activeVin, "ReqRMNo")}'.");
                    }
                }

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_RM_ReqMortgage
                    (ReqRMNo, MortageBankCode, MortageDate, RMStatus, CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, Remark, LUDateTime, LUBy, LogLUDateTime, LogLUBy)
                    VALUES (@no, @bk, @md, 'P', @now, @by, '', '', @rmk, @now, @by, @now, @by)",
                    ("@no", reqRMNo), ("@bk", bankCode), ("@md", mortageDate),
                    ("@now", now), ("@by", actor), ("@rmk", dto.Remark?.Trim() ?? ""));

                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RM_ReqMortgageDtl
                        (ReqRMNo, VIN, CarID, ModelCode, EngineNo, CQNo, CONo, DeclarationNo, CODate,
                         OrderNoMnfPlMMS, DRDtlStatus, RMDtlStatus, ApprovedDate, ApprovedBy, ReqDMNo, RedeemDate,
                         DealerCode, MortageBankCode, Remark, MMSDocReqIdx, LogLUDateTime, LogLUBy)
                        VALUES (@no, @vin, @cid, @mc, @eng, @cq, @co, @dec, @cod, @ord, @dr, 'P', '', '', '', '',
                                @dc, @bk, @drmk, @idx, @now, @by)",
                        ("@no", reqRMNo), ("@vin", vin),
                        ("@cid", string.IsNullOrWhiteSpace(d.CarID) ? vin : d.CarID.Trim()),
                        ("@mc", d.ModelCode?.Trim() ?? ""), ("@eng", d.EngineNo?.Trim() ?? ""),
                        ("@cq", d.CQNo?.Trim() ?? ""), ("@co", d.CONo?.Trim() ?? ""),
                        ("@dec", d.DeclarationNo?.Trim() ?? ""), ("@cod", d.CODate?.Trim() ?? ""),
                        ("@ord", d.OrderNoMnfPlMMS?.Trim() ?? ""), ("@dr", d.DRDtlStatus?.Trim() ?? "A"),
                        ("@dc", d.DealerCode?.Trim() ?? ""), ("@bk", bankCode),
                        ("@drmk", d.Remark?.Trim() ?? ""), ("@idx", d.MMSDocReqIdx?.Trim() ?? ""),
                        ("@now", now), ("@by", actor));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", reqRMNo));
            var savedDtls = await QueryRowsAsync(conn, "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", reqRMNo) });
            return Results.Created($"/api/fin/rm-mortgages/{reqRMNo}", new { master, details = savedDtls });
        });

        g.MapPut("/rm-mortgages/{reqRMNo}", async (string reqRMNo, AppDbContext db, ClaimsPrincipal user, FinRmReqMortgagePatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{key}'.");
            if (S(cur, "RMStatus") != "P")
                return Err(400, "ErrHTC.RM_ReqMortgage_CheckDB_RMStatusNotMatched", "Chỉ được cập nhật đề nghị thế chấp đang ở trạng thái 'P'.");

            var bankCode = dto.MortageBankCode is not null ? dto.MortageBankCode.Trim() : S(cur, "MortageBankCode");
            if (dto.MortageBankCode is not null)
            {
                var bk = await QuerySingleAsync(conn, "SELECT BankCode FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
                if (bk is null)
                    return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Ngân hàng '{bankCode}' không tồn tại hoặc ngừng hoạt động.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_RM_ReqMortgage
                SET MortageBankCode = @bk, MortageDate = @md, Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                WHERE ReqRMNo = @no",
                ("@bk", bankCode),
                ("@md", dto.MortageDate is not null ? dto.MortageDate.Trim() : S(cur, "MortageDate")),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor), ("@no", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key)));
        });

        g.MapPost("/rm-mortgages/{reqRMNo}/approve-details", async (string reqRMNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinRmVinBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            if (dto.VINs is null || dto.VINs.Count == 0)
                return Err(400, "ErrHTC.RM_ReqMortgageDtl_Approve_TableDetailBeBlank", "Danh sách VIN duyệt thế chấp không được rỗng.");

            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{key}'.");
            if (S(master, "RMStatus") != "P")
                return Err(400, "ErrHTC.RM_ReqMortgage_CheckDB_RMStatusNotMatched", "Chỉ được duyệt chi tiết khi đề nghị thế chấp đang ở trạng thái 'P'.");
            var bankCode = S(master, "MortageBankCode");
            var bank = await QuerySingleAsync(conn, "SELECT FlagActive FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", bankCode));
            if (bank is null)
                return Err(400, "ErrHTC.Mst_Bank_CheckDB_BankFound", $"Không tìm thấy ngân hàng nhận thế chấp '{bankCode}'.");
            if (S(bank, "FlagActive") != "1")
                return Err(400, "ErrHTC.Mst_Bank_CheckDB_StatusNotMatched", $"Ngân hàng nhận thế chấp '{bankCode}' đã ngừng hoạt động.");

            var actor = GetUser(user);
            var now = NowStr();
            var carsUpdated = 0;
            // Mở transaction qua EF để ghi CarVinMasters chung giao dịch với các bảng Fin_*
            await using var efTx = await db.Database.BeginTransactionAsync();
            var tx = efTx.GetDbTransaction();
            try
            {
                foreach (var rawVin in dto.VINs)
                {
                    var vin = (rawVin ?? "").Trim().ToUpperInvariant();
                    var dtl = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no AND UPPER(VIN) = @vin",
                        ("@no", key), ("@vin", vin));
                    if (dtl is null)
                    {
                        await efTx.RollbackAsync();
                        return Err(404, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", $"Không tìm thấy VIN '{vin}' trong '{key}'.");
                    }
                    if (S(dtl, "RMDtlStatus") != "P")
                    {
                        await efTx.RollbackAsync();
                        return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", $"VIN '{vin}' phải ở trạng thái 'P' mới được duyệt thế chấp.");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RM_ReqMortgageDtl
                        SET RMDtlStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqRMNo = @no AND UPPER(VIN) = @vin",
                        ("@now", now), ("@by", actor), ("@no", key), ("@vin", vin));
                }

                // Kiểm tra trạng thái còn lại để cập nhật master RMStatus
                var allDtls = await QueryRowsTxAsync(conn, tx, "SELECT RMDtlStatus FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no", ("@no", key));
                if (allDtls.Count > 0 && allDtls.All(r => S(r, "RMDtlStatus") != "P"))
                {
                    var nextStatus = allDtls.All(r => S(r, "RMDtlStatus") == "F") ? "F" : "A";
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RM_ReqMortgage
                        SET RMStatus = @st, ApprovedDate = @now, ApprovedBy = @by, LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqRMNo = @no",
                        ("@st", nextStatus), ("@now", now), ("@by", actor), ("@no", key));
                }

                carsUpdated = await ReqMortgageApprover.MarkCarsMortgagedAsync(db, t.OrgId, dto.VINs, bankCode, actor, DateTime.Now);
                await db.SaveChangesAsync();
                await efTx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await efTx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                carsUpdated,
                master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key)),
                details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", key) })
            });
        });

        g.MapPost("/rm-mortgages/{reqRMNo}/redeem-details", async (string reqRMNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinRmRedeemBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            if (dto.VINs is null || dto.VINs.Count == 0)
                return Err(400, "ErrHTC.RM_ReqMortgageDtl_Approve_TableDetailBeBlank", "Danh sách VIN giải chấp không được rỗng.");

            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{key}'.");

            var reqDMNo = string.IsNullOrWhiteSpace(dto.ReqDMNo) ? $"DM.{DateTime.Now:yyMMddHHmm}" : dto.ReqDMNo.Trim();
            var actor = GetUser(user);
            var now = NowStr();

            await using var efTx = await db.Database.BeginTransactionAsync();
            var tx = efTx.GetDbTransaction();
            try
            {
                foreach (var rawVin in dto.VINs)
                {
                    var vin = (rawVin ?? "").Trim().ToUpperInvariant();
                    var dtl = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no AND UPPER(VIN) = @vin",
                        ("@no", key), ("@vin", vin));
                    if (dtl is null)
                    {
                        await efTx.RollbackAsync();
                        return Err(404, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", $"Không tìm thấy VIN '{vin}' trong '{key}'.");
                    }
                    if (S(dtl, "RMDtlStatus") != "A")
                    {
                        await efTx.RollbackAsync();
                        return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", $"VIN '{vin}' phải ở trạng thái đang thế chấp 'A' mới được giải chấp.");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RM_ReqMortgageDtl
                        SET RMDtlStatus = 'F', ReqDMNo = @dm, RedeemDate = @now, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqRMNo = @no AND UPPER(VIN) = @vin",
                        ("@dm", reqDMNo), ("@now", now), ("@by", actor), ("@no", key), ("@vin", vin));
                }

                var allDtls = await QueryRowsTxAsync(conn, tx, "SELECT RMDtlStatus FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no", ("@no", key));
                if (allDtls.Count > 0 && allDtls.All(r => S(r, "RMDtlStatus") == "F"))
                {
                    await ExecTxAsync(conn, tx,
                        "UPDATE Fin_RM_ReqMortgage SET RMStatus = 'F', FinishDate = @now, FinishBy = @by, LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by WHERE ReqRMNo = @no",
                        ("@now", now), ("@by", actor), ("@no", key));
                }

                // Không trả hồ sơ xe về HTC thì xe đã giải chấp vẫn hiện đang thế chấp (nguồn GiaiChap.cs:3149-3155)
                await ReqMortgageApprover.MarkCarsRedeemedAsync(db, t.OrgId, dto.VINs, actor, DateTime.Now);
                await db.SaveChangesAsync();
                await efTx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await efTx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key)),
                details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", key) })
            });
        });

        g.MapDelete("/rm-mortgages/{reqRMNo}/details/{vin}", async (string reqRMNo, string vin, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            var vKey = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var dtl = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no AND UPPER(VIN) = @vin",
                ("@no", key), ("@vin", vKey));
            if (dtl is null)
                return Err(404, "ErrHTC.RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", $"Không tìm thấy VIN '{vKey}' trong '{key}'.");
            if (S(dtl, "RMDtlStatus") != "P")
                return Err(400, "ErrHTC.RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", "Chỉ được xóa chi tiết đề nghị thế chấp ở trạng thái 'P'.");

            await ExecAsync(conn, "DELETE FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no AND UPPER(VIN) = @vin", ("@no", key), ("@vin", vKey));
            return Results.Ok(new { deleted = true, reqRMNo = key, vin = vKey });
        });

        g.MapDelete("/rm-mortgages/{reqRMNo}", async (string reqRMNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqRMNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{key}'.");
            if (S(cur, "RMStatus") != "P")
                return Err(400, "ErrHTC.RM_ReqMortgage_CheckDB_RMStatusNotMatched", "Chỉ được xóa đề nghị thế chấp ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RM_ReqMortgageDtl WHERE ReqRMNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RM_ReqMortgage WHERE ReqRMNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, reqRMNo = key });
        });

        // =========================================================================
        // 5 & 6. FrmTaoBBBGTheoHoiPhieu.cs & FrmQuanLyBBBGTheoHoiPhieu.cs
        //        Biên bản bàn giao theo hối phiếu (Car_BankBillMinutes + Dtl)
        //        Biz gốc: BizHTC.zTemp.cs (Car_BankBillMinutes_Get / Save / UpdateMulti)
        // =========================================================================
        g.MapGet("/bank-bill-minutes/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { bankBillMnNo = $"BBBG.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/bank-bill-minutes", async (
            AppDbContext db, ClaimsPrincipal user,
            string? bankBillMnNo, string? bankCode, string? vin, string? dateFrom, string? dateTo) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT m.BankBillMnNo, m.BankGuarenteeCode, m.BankBillDate, m.BankCode,
                               COALESCE(NULLIF(m.MB_BankName, ''), b.BankName, '') AS MB_BankName,
                               m.BankBillReciveDate, m.CreatedDateTime, m.CreatedBy, m.Remark,
                               m.LUDateTime, m.LUBy, m.LogLUDateTime, m.LogLUBy
                        FROM Fin_Car_BankBillMinutes m
                        LEFT JOIN Fin_Mst_Bank b ON b.BankCode = m.BankCode
                        LEFT JOIN Fin_Car_BankBillMinutesDtl d ON d.BankBillMnNo = m.BankBillMnNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(bankBillMnNo)) { sql += " AND m.BankBillMnNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(bankBillMnNo))); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND m.BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(dateFrom)) { sql += " AND m.BankBillDate >= @df"; prms.Add(("@df", dateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateTo)) { sql += " AND m.BankBillDate <= @dt"; prms.Add(("@dt", dateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY m.CreatedDateTime DESC, m.BankBillMnNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/bank-bill-minutes/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, @"
                SELECT m.*, COALESCE(NULLIF(m.MB_BankName, ''), b.BankName, '') AS MB_BankName
                FROM Fin_Car_BankBillMinutes m
                LEFT JOIN Fin_Mst_Bank b ON b.BankCode = m.BankCode
                WHERE m.BankBillMnNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.Car_BankBillMinutes_CheckDB_BankBillMinutesNotFound", $"Không tìm thấy biên bản bàn giao '{key}'.");

            var details = await QueryRowsAsync(conn, @"
                SELECT d.*,
                       COALESCE(vh.OS_HDDT_InvoiceCode, '') AS vh_OS_HDDT_InvoiceCode,
                       COALESCE(vt.OS_HDDT_InvoiceCode, '') AS vt_OS_HDDT_InvoiceCode
                FROM Fin_Car_BankBillMinutesDtl d
                LEFT JOIN Fin_VAT_HTCInvoice vh ON (d.HTCInvoiceCode <> '' AND vh.HTCInvoiceCode = d.HTCInvoiceCode)
                                                OR (d.HTCInvoiceCode = '' AND d.HTCInvoiceNo <> '' AND vh.HTCInvoiceNo = d.HTCInvoiceNo)
                LEFT JOIN Fin_VAT_TCGInvoice vt ON (d.TCGInvoiceCode <> '' AND vt.TCGInvoiceCode = d.TCGInvoiceCode)
                                                OR (d.TCGInvoiceCode = '' AND d.TCGInvoiceNo <> '' AND vt.TCGInvoiceNo = d.TCGInvoiceNo)
                WHERE d.BankBillMnNo = @no
                ORDER BY d.Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/bank-bill-minutes", async (AppDbContext db, ClaimsPrincipal user, FinBankBillMinutesCreateDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Details is null)
                return Err(400, "ErrHTC.Car_BankBillMinutes_Save_Input_BankBillMinutesDtlTblNotFound", "Bảng chi tiết Car_BankBillMinutesDtl không được null.");
            if (dto.Details.Count == 0)
                return Err(400, "ErrHTC.Car_BankBillMinutes_Save_Input_BankBillMinutesDtlTblInvalid", "Danh sách VIN lập biên bản bàn giao không được rỗng.");

            var conn = await OpenConnAsync(db);
            var mnNo = string.IsNullOrWhiteSpace(dto.BankBillMnNo)
                ? $"BBBG.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}"
                : dto.BankBillMnNo.Trim();

            var dup = await QuerySingleAsync(conn, "SELECT BankBillMnNo FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", mnNo));
            if (dup is not null)
                return Err(400, "ErrHTC.Car_BankBillMinutes_CheckDB_BankBillMinutesExist", $"Số biên bản bàn giao '{mnNo}' đã tồn tại.");

            var bankCode = (dto.BankCode ?? "").Trim();
            var bankName = "";
            if (!string.IsNullOrEmpty(bankCode))
            {
                var bk = await QuerySingleAsync(conn, "SELECT BankCode, BankName FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
                if (bk is null)
                    return Err(400, "ErrHTC.Car_BankBillMinutes_Save_NotExitsBankCode", $"Mã ngân hàng '{bankCode}' không tồn tại hoặc ngừng hoạt động.");
                bankName = S(bk, "BankName");
            }

            var seenVins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var guaranteeBanks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resolvedLines = new List<(
                FinBankBillMinutesDtlDto Dto, string Vin, string CarId, string GrtBank, string BankGrtNo,
                string SpecCode, string SpecDesc, string DlrCtrNo, string TmNo, string DateStart, decimal ClaimAmt,
                string GuaranteeNo, string GrtDateOpen, decimal GrtAmt, decimal GrtPmtAf, int DefDays,
                string HtcInvCode, string HtcInvNo, string HtcInvDate, string TcgInvCode, string TcgInvNo, string TcgInvDate)>();

            foreach (var d in dto.Details)
            {
                var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin) || !seenVins.Add(vin))
                    return Err(400, "ErrHTC.Car_BankBillMinutes_Save_Input_BankBillMinutesDtlTblInvalid", $"Số VIN rỗng hoặc trùng lặp: '{vin}'.");

                var grt = await QuerySingleAsync(conn, @"
                    SELECT gd.GuaranteeNo, gd.CarID, gd.SpecCode, gd.SpecDescription, gd.DlrCtrNo, gd.TransportMinutesNo,
                           gd.DateStart, gd.GrtValue, gd.PMPDAmount_SumForGuarantee, gd.NumberOfDaysDeferredPayment,
                           g.BankCode, g.BankGuaranteeNo, g.DateOpen
                    FROM Fin_Pmt_GuaranteeDetail gd
                    INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = gd.GuaranteeNo
                    WHERE UPPER(gd.VIN) = @vin AND gd.GrtDetailStatus = 'A'
                    ORDER BY gd.Id DESC LIMIT 1", ("@vin", vin));
                if (grt is null)
                    return Err(400, "ErrHTC.Car_BankBillMinutes_Save_Input_NotExitsGuarantee",
                        $"Xe VIN '{vin}' chưa có bảo lãnh đã duyệt hiệu lực ('A') nên không thể lập BBBG theo hối phiếu.");

                var gBank = S(grt, "BankCode");
                if (!string.IsNullOrEmpty(gBank)) guaranteeBanks.Add(gBank);

                var htcInv = await QuerySingleAsync(conn, @"
                    SELECT vh.HTCInvoiceCode, vh.HTCInvoiceNo, vh.HTCInvoiceDate
                    FROM Fin_VAT_HTCInvoiceDetail vd
                    INNER JOIN Fin_VAT_HTCInvoice vh ON vh.HTCInvoiceCode = vd.HTCInvoiceCode
                    WHERE UPPER(vd.VIN) = @vin AND vd.HTCStatusDetail IN ('P','A','F') AND vd.IsDeviceRow = 0
                    ORDER BY vd.Id DESC LIMIT 1", ("@vin", vin));
                var tcgInv = await QuerySingleAsync(conn, @"
                    SELECT vt.TCGInvoiceCode, vt.TCGInvoiceNo, vt.TCGInvoiceDate
                    FROM Fin_VAT_TCGInvoiceDetail vd
                    INNER JOIN Fin_VAT_TCGInvoice vt ON vt.TCGInvoiceCode = vd.TCGInvoiceCode
                    WHERE UPPER(vd.VIN) = @vin AND vd.TCGStatusDetail IN ('P','A','F')
                    ORDER BY vd.Id DESC LIMIT 1", ("@vin", vin));

                resolvedLines.Add((
                    d, vin,
                    string.IsNullOrWhiteSpace(d.CarId) ? S(grt, "CarID") : d.CarId.Trim(),
                    string.IsNullOrWhiteSpace(d.GuaranteeBankCode) ? gBank : d.GuaranteeBankCode.Trim(),
                    string.IsNullOrWhiteSpace(d.BankGuaranteeNo) ? S(grt, "BankGuaranteeNo") : d.BankGuaranteeNo.Trim(),
                    string.IsNullOrWhiteSpace(d.SpecCode) ? S(grt, "SpecCode") : d.SpecCode.Trim(),
                    string.IsNullOrWhiteSpace(d.SpecDescription) ? S(grt, "SpecDescription") : d.SpecDescription.Trim(),
                    string.IsNullOrWhiteSpace(d.DlrCtrNo) ? S(grt, "DlrCtrNo") : d.DlrCtrNo.Trim(),
                    string.IsNullOrWhiteSpace(d.TransportMinutesNo) ? S(grt, "TransportMinutesNo") : d.TransportMinutesNo.Trim(),
                    string.IsNullOrWhiteSpace(d.GuarenteeDateStart) ? S(grt, "DateStart") : d.GuarenteeDateStart.Trim(),
                    d.ClaimAmount ?? D(grt, "GrtValue"),
                    S(grt, "GuaranteeNo"), S(grt, "DateOpen"),
                    D(grt, "GrtValue"), D(grt, "PMPDAmount_SumForGuarantee"), I(grt, "NumberOfDaysDeferredPayment"),
                    htcInv is not null ? S(htcInv, "HTCInvoiceCode") : "",
                    !string.IsNullOrWhiteSpace(d.HTCInvoiceNo) ? d.HTCInvoiceNo.Trim() : (htcInv is not null ? S(htcInv, "HTCInvoiceNo") : ""),
                    htcInv is not null ? S(htcInv, "HTCInvoiceDate") : "",
                    tcgInv is not null ? S(tcgInv, "TCGInvoiceCode") : "",
                    !string.IsNullOrWhiteSpace(d.TCGInvoiceNo) ? d.TCGInvoiceNo.Trim() : (tcgInv is not null ? S(tcgInv, "TCGInvoiceNo") : ""),
                    tcgInv is not null ? S(tcgInv, "TCGInvoiceDate") : ""
                ));
            }

            if (guaranteeBanks.Count > 1)
                return Err(400, "ErrHTC.Car_BankBillMinutes_Save_ListVINMoreThanOneBankGuarantee",
                    "Danh sách VIN thuộc nhiều hơn một ngân hàng bảo lãnh khác nhau.");

            var actor = GetUser(user);
            var now = NowStr();
            var billDate = string.IsNullOrWhiteSpace(dto.BankBillDate) ? now[..10] : dto.BankBillDate.Trim();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Car_BankBillMinutes
                    (BankBillMnNo, BankGuarenteeCode, BankBillDate, BankCode, MB_BankName, BankBillReciveDate,
                     CreatedDateTime, CreatedBy, Remark, LUDateTime, LUBy, LogLUDateTime, LogLUBy)
                    VALUES (@no, @bgc, @bd, @bk, @bn, @brd, @now, @by, @rmk, @now, @by, @now, @by)",
                    ("@no", mnNo), ("@bgc", guaranteeBanks.FirstOrDefault() ?? ""), ("@bd", billDate),
                    ("@bk", bankCode), ("@bn", bankName), ("@brd", dto.BankBillReciveDate?.Trim() ?? ""),
                    ("@now", now), ("@by", actor), ("@rmk", dto.Remark?.Trim() ?? ""));

                foreach (var x in resolvedLines)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Car_BankBillMinutesDtl
                        (BankBillMnNo, VIN, CarId, SpecCode, SpecDescription, EngineNo, CabinCONo, CONo, DeclarationNo, CQNo,
                         BankGuaranteeNo, GuaranteeBankCode, DlrCtrNo, HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate,
                         TCGInvoiceCode, TCGInvoiceNo, TCGInvoiceDate, InvoiceNoFactory,
                         MD_CompanyName, TransportMinutesNo, GuaranteeNo, GuarenteeDateStart, GuarenteeDateOpen,
                         GuarenteeAmont, GuarenteePmtAmount_AF, NumberOfDaysDeferredPayment, ClaimAmount, LogLUDateTime, LogLUBy)
                        VALUES (@no, @vin, @cid, @sc, @sd, @eng, @cab, @co, @dec, @cq,
                                @bgno, @gbk, @ctr, @htcc, @htc, @htcd, @tcgc, @tcg, @tcgd, @inf,
                                @md, @tm, @gno, @gds, @gdo, @gamt, @gpaf, @defd, @amt, @now, @by)",
                        ("@no", mnNo), ("@vin", x.Vin), ("@cid", x.CarId), ("@sc", x.SpecCode), ("@sd", x.SpecDesc),
                        ("@eng", x.Dto.EngineNo?.Trim() ?? ""), ("@cab", x.Dto.CabinCONo?.Trim() ?? ""),
                        ("@co", x.Dto.CONo?.Trim() ?? ""), ("@dec", x.Dto.DeclarationNo?.Trim() ?? ""), ("@cq", x.Dto.CQNo?.Trim() ?? ""),
                        ("@bgno", x.BankGrtNo), ("@gbk", x.GrtBank), ("@ctr", x.DlrCtrNo),
                        ("@htcc", x.HtcInvCode), ("@htc", x.HtcInvNo), ("@htcd", x.HtcInvDate),
                        ("@tcgc", x.TcgInvCode), ("@tcg", x.TcgInvNo), ("@tcgd", x.TcgInvDate),
                        ("@inf", x.Dto.InvoiceNoFactory?.Trim() ?? ""), ("@md", x.Dto.MD_CompanyName?.Trim() ?? ""),
                        ("@tm", x.TmNo), ("@gno", x.GuaranteeNo), ("@gds", x.DateStart), ("@gdo", x.GrtDateOpen),
                        ("@gamt", x.GrtAmt), ("@gpaf", x.GrtPmtAf), ("@defd", x.DefDays),
                        ("@amt", x.ClaimAmt), ("@now", now), ("@by", actor));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Created($"/api/fin/bank-bill-minutes/{mnNo}", new
            {
                master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", mnNo)),
                details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Car_BankBillMinutesDtl WHERE BankBillMnNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", mnNo) })
            });
        });

        g.MapPost("/bank-bill-minutes/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinBankBillMinutesBatchUpdateDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Car_BankBillMinutes_UpdateMulti_Input_Car_BankBillMinutesTblNotFound",
                    "Bảng dữ liệu Car_BankBillMinutes cập nhật không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<string>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var key = (it.BankBillMnNo ?? "").Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", key));
                    if (cur is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.Car_BankBillMinutes_CheckDB_BankBillMinutesNotFound", $"Không tìm thấy BBBG '{key}'.");
                    }

                    var bankCode = it.BankCode is not null ? it.BankCode.Trim() : S(cur, "BankCode");
                    var bankName = S(cur, "MB_BankName");
                    if (it.BankCode is not null && !string.IsNullOrEmpty(bankCode))
                    {
                        var bk = await QuerySingleTxAsync(conn, tx, "SELECT BankName FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
                        if (bk is null)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.Car_BankBillMinutes_Save_NotExitsBankCode", $"Mã ngân hàng '{bankCode}' không tồn tại.");
                        }
                        bankName = S(bk, "BankName");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Car_BankBillMinutes
                        SET BankCode = @bk, MB_BankName = @bn, BankBillDate = @bd, BankBillReciveDate = @brd,
                            Remark = @rmk, LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE BankBillMnNo = @no",
                        ("@bk", bankCode), ("@bn", bankName),
                        ("@bd", it.BankBillDate is not null ? it.BankBillDate.Trim() : S(cur, "BankBillDate")),
                        ("@brd", it.BankBillReciveDate is not null ? it.BankBillReciveDate.Trim() : S(cur, "BankBillReciveDate")),
                        ("@rmk", it.Remark is not null ? it.Remark.Trim() : S(cur, "Remark")),
                        ("@now", now), ("@by", actor), ("@no", key));
                    updated.Add(key);
                }
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { updatedCount = updated.Count, bankBillMnNos = updated });
        });

        g.MapPut("/bank-bill-minutes/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinBankBillMinutesItemDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Car_BankBillMinutes_CheckDB_BankBillMinutesNotFound", $"Không tìm thấy BBBG '{key}'.");

            var bankCode = dto.BankCode is not null ? dto.BankCode.Trim() : S(cur, "BankCode");
            var bankName = S(cur, "MB_BankName");
            if (dto.BankCode is not null && !string.IsNullOrEmpty(bankCode))
            {
                var bk = await QuerySingleAsync(conn, "SELECT BankName FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
                if (bk is null)
                    return Err(400, "ErrHTC.Car_BankBillMinutes_Save_NotExitsBankCode", $"Mã ngân hàng '{bankCode}' không tồn tại.");
                bankName = S(bk, "BankName");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Car_BankBillMinutes
                SET BankCode = @bk, MB_BankName = @bn, BankBillDate = @bd, BankBillReciveDate = @brd,
                    Remark = @rmk, LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE BankBillMnNo = @no",
                ("@bk", bankCode), ("@bn", bankName),
                ("@bd", dto.BankBillDate is not null ? dto.BankBillDate.Trim() : S(cur, "BankBillDate")),
                ("@brd", dto.BankBillReciveDate is not null ? dto.BankBillReciveDate.Trim() : S(cur, "BankBillReciveDate")),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor), ("@no", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", key)));
        });

        g.MapDelete("/bank-bill-minutes/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT BankBillMnNo FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Car_BankBillMinutes_CheckDB_BankBillMinutesNotFound", $"Không tìm thấy BBBG '{key}'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Car_BankBillMinutesDtl WHERE BankBillMnNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Car_BankBillMinutes WHERE BankBillMnNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, bankBillMnNo = key });
        });

        // =========================================================================
        // 7. FrmDeNghiGDNganHang.cs — Tạo mới / Chi tiết Đề nghị Giao dịch Ngân hàng
        //    Bổ sung next-no, GET detail, save-full (Pmt + Grt + AttachFiles), partial PUT
        //    dùng chung với W1 /api/fin/rq-banking-trans
        // =========================================================================
        g.MapGet("/rq-banking-trans/next-no", async (AppDbContext db, string? dealerCode) =>
        {
            await EnsureSchemaAsync(db);
            var dl = string.IsNullOrWhiteSpace(dealerCode) ? "VN049" : dealerCode.Trim().ToUpperInvariant();
            return Results.Ok(new { rqBankingTransNo = $"BK.{dl}.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/rq-banking-trans/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị GD ngân hàng '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(master, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var pmts = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransPmt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            var grts = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransGrt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            var attachFiles = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no AND FlagDeleted <> '1' ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });

            return Results.Ok(new { master, pmts, grts, attachFiles });
        });

        g.MapPost("/rq-banking-trans/save-full", async (AppDbContext db, ClaimsPrincipal user, FinRqBankingFullSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var dealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dto.DealerCode) ?? "";
            if (string.IsNullOrWhiteSpace(dealer))
                return Err(400, "ErrHTC.CommonAppData_MstDealerNotFound", "Mã đại lý (DealerCode) không được để trống.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dealer);
            if (dlErr is not null) return dlErr;

            var bankCode = (dto.BankCode ?? "").Trim();
            if (string.IsNullOrEmpty(bankCode))
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Mã ngân hàng (BankCode) không được để trống.");

            var bankRow = await QuerySingleAsync(conn, "SELECT BankCode, BankName FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
            if (bankRow is null)
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Mã ngân hàng '{bankCode}' không tồn tại hoặc ngừng hoạt động.");

            var paymentBankCode = "";
            if (dto.Pmt is not null)
            {
                if (dto.Pmt.TransferAmount.HasValue && dto.Pmt.TransferAmount.Value <= 0m)
                    return Err(400, "ErrHTC.RQ_BankingTransPmt_CheckDB_TransferAmountInvalid", "Số tiền giải ngân / chuyển khoản (TransferAmount) phải lớn hơn 0.");
                if (!string.IsNullOrWhiteSpace(dto.Pmt.PaymentNo))
                {
                    var pmCheck = await QuerySingleAsync(conn, "SELECT PaymentNo FROM Fin_Pmt_Payment WHERE PaymentNo = @pm", ("@pm", dto.Pmt.PaymentNo.Trim()));
                    if (pmCheck is null)
                        return Err(400, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Số thanh toán '{dto.Pmt.PaymentNo.Trim()}' không tồn tại.");
                }
                (var pmtErr, paymentBankCode) = await BankingTransSaveGuard.CheckFinPmtAsync(conn, dealer, bankCode, new BankingTransPmtCheck
                {
                    PaymentNo = dto.Pmt.PaymentNo, LoanPeriod = dto.Pmt.LoanPeriod ?? 0, InterestRate = dto.Pmt.DisbursementInterestRate ?? 0m,
                    DisbursementRequestDate = BankingTransSaveGuard.ParseDate(dto.Pmt.DisbursementRequestDate),
                    FirstInterestPmtDate = BankingTransSaveGuard.ParseDate(dto.Pmt.FirstInterestPmtDate),
                    CreditContractNo = dto.Pmt.CreditContractNo, CreditContractDate = BankingTransSaveGuard.ParseDate(dto.Pmt.CreditContractDate),
                    Purpose = dto.Pmt.Purpose, Representative = dto.Pmt.Representative, FlagAuthority = dto.Pmt.FlagAuthority,
                    AuthorityInfo = dto.Pmt.AuthorityInfo, PaymentAccount = dto.Pmt.PaymentAccount,
                    LoanLimit = dto.Pmt.LoanLimit, AmountDisbursed = dto.Pmt.AmountDisbursed
                });
                if (pmtErr is not null) return Err(400, pmtErr.Code, pmtErr.Message);
            }

            if (dto.Grt is not null)
            {
                if (BankingTransSaveGuard.ParseDate(dto.Grt.DisbursementRequestDate) is null)
                    return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidValue", "Phát hành BL chưa chọn Ngày đề nghị giải ngân!");
                if (dto.Grt.TotalAmount.HasValue && dto.Grt.TotalAmount.Value <= 0m)
                    return Err(400, "ErrHTC.RQ_BankingTransGrt_CheckDB_TotalAmountInvalid", "Tổng số tiền đề nghị phát hành bảo lãnh phải lớn hơn 0.");
                if (!string.IsNullOrWhiteSpace(dto.Grt.GuaranteeNo))
                {
                    var grtCheck = await QuerySingleAsync(conn, "SELECT GuaranteeNo FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", dto.Grt.GuaranteeNo.Trim()));
                    if (grtCheck is null)
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Số bảo lãnh '{dto.Grt.GuaranteeNo.Trim()}' không tồn tại.");
                }
            }

            var transNo = string.IsNullOrWhiteSpace(dto.RQ_BankingTransNo)
                ? $"BK.{dealer.ToUpperInvariant()}.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}"
                : dto.RQ_BankingTransNo.Trim();

            // Không gửi lại nhánh giải ngân thì ngân hàng mới vẫn phải khớp ngân hàng cho vay của thanh toán đã lưu.
            if (dto.Pmt is null && await QuerySingleAsync(conn, @"
                    SELECT p.PaymentNo FROM Fin_RQ_BankingTransPmt t JOIN Fin_Pmt_Payment p ON p.PaymentNo = t.PaymentNo
                    WHERE t.RQ_BankingTransNo = @no AND p.BankLending <> @bk", ("@no", transNo), ("@bk", bankCode)) is { } otherBank)
                return Err(400, "ErrHTC.RQ_BankingTransactions_Save_BankLendingNotMatched",
                    $"Ngân hàng cho vay của thanh toán '{S(otherBank, "PaymentNo")}' không phải ngân hàng của đề nghị!");

            var actor = GetUser(user);
            var now = NowStr();
            var bankName = string.IsNullOrWhiteSpace(dto.MB_BankName) ? S(bankRow, "BankName") : dto.MB_BankName.Trim();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", transNo));
                if (cur is not null)
                {
                    var st = S(cur, "BkTransStatus");
                    if (st != "P" && st != "A")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidBkTransStatus",
                            $"Chỉ được sửa đề nghị giao dịch ngân hàng ở trạng thái 'P' hoặc 'A' (hiện tại '{st}').");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RQ_BankingTransactions
                        SET BankCode = @bk, MB_BankName = @bn, DealerCode = @dl, MD_DealerName = @dn,
                            BizResNumber = @biz, LoanType = @lt, Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                        WHERE RQ_BankingTransNo = @no",
                        ("@bk", bankCode), ("@bn", bankName), ("@dl", dealer),
                        ("@dn", dto.MD_DealerName is not null ? dto.MD_DealerName.Trim() : S(cur, "MD_DealerName")),
                        ("@biz", dto.BizResNumber is not null ? dto.BizResNumber.Trim() : S(cur, "BizResNumber")),
                        ("@lt", dto.LoanType is not null ? dto.LoanType.Trim() : S(cur, "LoanType")),
                        ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                        ("@now", now), ("@by", actor), ("@no", transNo));
                }
                else
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RQ_BankingTransactions
                        (RQ_BankingTransNo, BankCode, MB_BankName, DealerCode, MD_DealerName, BizResNumber, LoanType,
                         CreatedDate, CreatedBy, Remark, BkTransStatus, BkTransBankStatus, LogLUDateTime, LogLUBy)
                        VALUES (@no, @bk, @bn, @dl, @dn, @biz, @lt, @now, @by, @rmk, 'P', 'P', @now, @by)",
                        ("@no", transNo), ("@bk", bankCode), ("@bn", bankName), ("@dl", dealer),
                        ("@dn", dto.MD_DealerName?.Trim() ?? dealer), ("@biz", dto.BizResNumber?.Trim() ?? ""),
                        ("@lt", dto.LoanType?.Trim() ?? "BL"), ("@now", now), ("@by", actor),
                        ("@rmk", dto.Remark?.Trim() ?? ""));
                }

                if (dto.Pmt is not null)
                {
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_RQ_BankingTransPmt WHERE RQ_BankingTransNo = @no", ("@no", transNo));
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RQ_BankingTransPmt
                        (RQ_BankingTransNo, BkTransType, PaymentNo, PaymentType, DisbursementType, TransferAmount,
                         LoanPeriod, DisbursementTerm, DisbursementInterestRate, FirstInterestPmtDate,
                         CreditContractNo, CreditContractDate, Purpose, InvoiceNo, FlagAuthority,
                         Representative, AuthorityInfo, PaymentAccount, LoanLimit, AmountDisbursed,
                         DisbursementRequestDate, PaymentBankCode, LogLUDateTime, LogLUBy)
                        VALUES (@no, @btt, @pno, @pt, @dt, @ta, @lp, @dterm, @drate, @fid,
                                @ccno, @ccd, @purp, @inv, @fa, @rep, @auth, @pacc, @llim, @adis, @drd, @pbk, @now, @by)",
                        ("@no", transNo), ("@btt", dto.Pmt.BkTransType?.Trim() ?? "PMT"),
                        ("@pno", dto.Pmt.PaymentNo?.Trim() ?? ""), ("@pt", dto.Pmt.PaymentType?.Trim() ?? "PMT"),
                        ("@dt", dto.Pmt.DisbursementType?.Trim() ?? "CK"), ("@ta", dto.Pmt.TransferAmount ?? 0m),
                        ("@lp", dto.Pmt.LoanPeriod ?? 0), ("@dterm", dto.Pmt.DisbursementTerm ?? 0),
                        ("@drate", dto.Pmt.DisbursementInterestRate ?? 0m), ("@fid", dto.Pmt.FirstInterestPmtDate?.Trim() ?? ""),
                        ("@ccno", dto.Pmt.CreditContractNo?.Trim() ?? ""), ("@ccd", dto.Pmt.CreditContractDate?.Trim() ?? ""),
                        ("@purp", dto.Pmt.Purpose?.Trim() ?? ""), ("@inv", dto.Pmt.InvoiceNo?.Trim() ?? ""),
                        ("@fa", dto.Pmt.FlagAuthority?.Trim() ?? "0"), ("@rep", dto.Pmt.Representative?.Trim() ?? ""),
                        ("@auth", dto.Pmt.AuthorityInfo?.Trim() ?? ""), ("@pacc", dto.Pmt.PaymentAccount?.Trim() ?? ""),
                        ("@llim", dto.Pmt.LoanLimit ?? 0m), ("@adis", dto.Pmt.AmountDisbursed ?? 0m),
                        ("@drd", dto.Pmt.DisbursementRequestDate!.Trim()), ("@pbk", paymentBankCode),
                        ("@now", now), ("@by", actor));
                }

                if (dto.Grt is not null)
                {
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_RQ_BankingTransGrt WHERE RQ_BankingTransNo = @no", ("@no", transNo));
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RQ_BankingTransGrt
                        (RQ_BankingTransNo, GuaranteeNo, BankGuaranteeNo, GrtReceive, GrtReceiveAddress,
                         GrtTerm, GrtDateStart, GrtLatePmtDate, TotalAmount, DateExpired, DisbursementRequestDate, LogLUDateTime, LogLUBy)
                        VALUES (@no, @gno, @bgno, @gr, @gra, @gt, @gds, @glpd, @ta, @dexp, @drd, @now, @by)",
                        ("@no", transNo), ("@gno", dto.Grt.GuaranteeNo?.Trim() ?? ""),
                        ("@bgno", dto.Grt.BankGuaranteeNo?.Trim() ?? ""), ("@gr", dto.Grt.GrtReceive?.Trim() ?? ""),
                        ("@gra", dto.Grt.GrtReceiveAddress?.Trim() ?? ""), ("@gt", dto.Grt.GrtTerm ?? 30),
                        ("@gds", dto.Grt.GrtDateStart?.Trim() ?? now[..10]), ("@glpd", dto.Grt.GrtLatePmtDate?.Trim() ?? ""),
                        ("@ta", dto.Grt.TotalAmount ?? 0m), ("@dexp", dto.Grt.DateExpired?.Trim() ?? ""),
                        ("@drd", dto.Grt.DisbursementRequestDate!.Trim()),
                        ("@now", now), ("@by", actor));
                }

                if (dto.AttachFiles is not null && dto.AttachFiles.Count > 0)
                {
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no", ("@no", transNo));
                    var idx = 0;
                    foreach (var f in dto.AttachFiles)
                    {
                        if (string.IsNullOrWhiteSpace(f.BkTransFileName)) continue;
                        idx++;
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_RQ_BankingTransAttachFile
                            (RQ_BankingTransNo, BkTransFileType, BkTransFileName, BkTransFilePath, FileSizeKB, FileIndex, FlagPush, FlagDlrCtr, FlagDeleted, LogLUDateTime, LogLUBy)
                            VALUES (@no, @ft, @fn, @fp, @sz, @idx, '0', '0', '0', @now, @by)",
                            ("@no", transNo), ("@ft", f.BkTransFileType?.Trim() ?? "PDF"),
                            ("@fn", f.BkTransFileName.Trim()), ("@fp", f.BkTransFilePath?.Trim() ?? ""),
                            ("@sz", f.FileSizeKB ?? 0m), ("@idx", idx), ("@now", now), ("@by", actor));
                    }
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", transNo)),
                pmts = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransPmt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", transNo) }),
                grts = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransGrt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", transNo) }),
                attachFiles = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no AND FlagDeleted <> '1' ORDER BY Id ASC", new List<(string, object?)> { ("@no", transNo) })
            });
        });

        g.MapPut("/rq-banking-trans/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinRqBankingPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị GD ngân hàng '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var st = S(cur, "BkTransStatus");
            if (st != "P" && st != "A")
                return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidBkTransStatus", $"Chỉ được sửa đề nghị ở trạng thái 'P'/'A'.");

            // Kiểm trên bản ghi SAU khi gộp, để sửa từng phần không làm mất trường nguồn bắt buộc.
            var paymentBankCode = "";
            var savedPmt = dto.Pmt is null ? null : await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransPmt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC LIMIT 1", ("@no", key));
            if (dto.Pmt is not null && savedPmt is not null)
            {
                (var pmtErr, paymentBankCode) = await BankingTransSaveGuard.CheckFinPmtAsync(conn, S(cur, "DealerCode"), S(cur, "BankCode"), new BankingTransPmtCheck
                {
                    PaymentNo = S(savedPmt, "PaymentNo"), LoanPeriod = dto.Pmt.LoanPeriod ?? I(savedPmt, "LoanPeriod"),
                    InterestRate = dto.Pmt.DisbursementInterestRate ?? D(savedPmt, "DisbursementInterestRate"),
                    DisbursementRequestDate = BankingTransSaveGuard.ParseDate(dto.Pmt.DisbursementRequestDate ?? S(savedPmt, "DisbursementRequestDate")),
                    FirstInterestPmtDate = BankingTransSaveGuard.ParseDate(dto.Pmt.FirstInterestPmtDate ?? S(savedPmt, "FirstInterestPmtDate")),
                    CreditContractNo = dto.Pmt.CreditContractNo ?? S(savedPmt, "CreditContractNo"),
                    CreditContractDate = BankingTransSaveGuard.ParseDate(dto.Pmt.CreditContractDate ?? S(savedPmt, "CreditContractDate")),
                    Purpose = dto.Pmt.Purpose ?? S(savedPmt, "Purpose"), Representative = S(savedPmt, "Representative"),
                    FlagAuthority = S(savedPmt, "FlagAuthority"), AuthorityInfo = S(savedPmt, "AuthorityInfo"),
                    PaymentAccount = dto.Pmt.PaymentAccount ?? S(savedPmt, "PaymentAccount"),
                    LoanLimit = D(savedPmt, "LoanLimit"), AmountDisbursed = D(savedPmt, "AmountDisbursed")
                });
                if (pmtErr is not null) return Err(400, pmtErr.Code, pmtErr.Message);
            }
            if (dto.Grt is not null
                && await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransGrt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC LIMIT 1", ("@no", key)) is { } savedGrt
                && BankingTransSaveGuard.ParseDate(dto.Grt.DisbursementRequestDate ?? S(savedGrt, "DisbursementRequestDate")) is null)
                return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidValue", "Phát hành BL chưa chọn Ngày đề nghị giải ngân!");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_RQ_BankingTransactions
                    SET BizResNumber = @biz, LoanType = @lt, Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                    WHERE RQ_BankingTransNo = @no",
                    ("@biz", dto.BizResNumber is not null ? dto.BizResNumber.Trim() : S(cur, "BizResNumber")),
                    ("@lt", dto.LoanType is not null ? dto.LoanType.Trim() : S(cur, "LoanType")),
                    ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                    ("@now", now), ("@by", actor), ("@no", key));

                if (dto.Pmt is not null)
                {
                    var curPmt = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_RQ_BankingTransPmt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC LIMIT 1", ("@no", key));
                    if (curPmt is not null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_RQ_BankingTransPmt
                            SET TransferAmount = @ta, LoanPeriod = @lp, DisbursementTerm = @dterm,
                                DisbursementInterestRate = @drate, FirstInterestPmtDate = @fid,
                                CreditContractNo = @ccno, CreditContractDate = @ccd, Purpose = @purp,
                                PaymentAccount = @pacc, DisbursementRequestDate = @drd, PaymentBankCode = @pbk, LogLUDateTime = @now, LogLUBy = @by
                            WHERE Id = @id",
                            ("@drd", (dto.Pmt.DisbursementRequestDate ?? S(curPmt, "DisbursementRequestDate")).Trim()), ("@pbk", paymentBankCode),
                            ("@ta", dto.Pmt.TransferAmount ?? D(curPmt, "TransferAmount")),
                            ("@lp", dto.Pmt.LoanPeriod ?? I(curPmt, "LoanPeriod")),
                            ("@dterm", dto.Pmt.DisbursementTerm ?? I(curPmt, "DisbursementTerm")),
                            ("@drate", dto.Pmt.DisbursementInterestRate ?? D(curPmt, "DisbursementInterestRate")),
                            ("@fid", dto.Pmt.FirstInterestPmtDate is not null ? dto.Pmt.FirstInterestPmtDate.Trim() : S(curPmt, "FirstInterestPmtDate")),
                            ("@ccno", dto.Pmt.CreditContractNo is not null ? dto.Pmt.CreditContractNo.Trim() : S(curPmt, "CreditContractNo")),
                            ("@ccd", dto.Pmt.CreditContractDate is not null ? dto.Pmt.CreditContractDate.Trim() : S(curPmt, "CreditContractDate")),
                            ("@purp", dto.Pmt.Purpose is not null ? dto.Pmt.Purpose.Trim() : S(curPmt, "Purpose")),
                            ("@pacc", dto.Pmt.PaymentAccount is not null ? dto.Pmt.PaymentAccount.Trim() : S(curPmt, "PaymentAccount")),
                            ("@now", now), ("@by", actor), ("@id", I(curPmt, "Id")));
                    }
                }

                if (dto.Grt is not null)
                {
                    var curGrt = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_RQ_BankingTransGrt WHERE RQ_BankingTransNo = @no ORDER BY Id ASC LIMIT 1", ("@no", key));
                    if (curGrt is not null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_RQ_BankingTransGrt
                            SET GrtReceive = @gr, GrtReceiveAddress = @gra, GrtTerm = @gt,
                                GrtDateStart = @gds, GrtLatePmtDate = @glpd, TotalAmount = @ta, DateExpired = @dexp,
                                DisbursementRequestDate = @drd, LogLUDateTime = @now, LogLUBy = @by
                            WHERE Id = @id",
                            ("@drd", (dto.Grt.DisbursementRequestDate ?? S(curGrt, "DisbursementRequestDate")).Trim()),
                            ("@gr", dto.Grt.GrtReceive is not null ? dto.Grt.GrtReceive.Trim() : S(curGrt, "GrtReceive")),
                            ("@gra", dto.Grt.GrtReceiveAddress is not null ? dto.Grt.GrtReceiveAddress.Trim() : S(curGrt, "GrtReceiveAddress")),
                            ("@gt", dto.Grt.GrtTerm ?? I(curGrt, "GrtTerm")),
                            ("@gds", dto.Grt.GrtDateStart is not null ? dto.Grt.GrtDateStart.Trim() : S(curGrt, "GrtDateStart")),
                            ("@glpd", dto.Grt.GrtLatePmtDate is not null ? dto.Grt.GrtLatePmtDate.Trim() : S(curGrt, "GrtLatePmtDate")),
                            ("@ta", dto.Grt.TotalAmount ?? D(curGrt, "TotalAmount")),
                            ("@dexp", dto.Grt.DateExpired is not null ? dto.Grt.DateExpired.Trim() : S(curGrt, "DateExpired")),
                            ("@now", now), ("@by", actor), ("@id", I(curGrt, "Id")));
                    }
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key)));
        });

        // =========================================================================
        // 8. FrmTaoThanhToanAVN.cs — Tạo mới Thanh toán AVN (Pmt_PaymentAVN)
        //    Bổ sung next-no + eligible-cars dùng chung với W3 /api/fin/payment-avn
        // =========================================================================
        g.MapGet("/payment-avn/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { paymentAVNNo = $"AVN.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/payment-avn/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? vin, string? modelCode) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT d.VIN, d.CarID, d.ModelCode, d.SpecCode, d.SpecDescription,
                               COALESCE((SELECT rm.EngineNo FROM Fin_RM_ReqMortgageDtl rm WHERE UPPER(rm.VIN) = UPPER(d.VIN) AND rm.EngineNo <> '' ORDER BY rm.Id DESC LIMIT 1),
                                        (SELECT vh.EngineNo FROM Fin_VAT_HTCInvoiceDetail vh WHERE UPPER(vh.VIN) = UPPER(d.VIN) AND vh.EngineNo <> '' ORDER BY vh.Id DESC LIMIT 1), '') AS EngineNo,
                               d.VHHTCInvoiceDate AS InStorageDate,
                               d.DateStart AS AVNDate,
                               d.SO_Code AS SerialNo,
                               COALESCE((SELECT u.AVNCode FROM Fin_Mst_UnitPriceAVN u WHERE u.FlagActive = '1' AND (UPPER(u.AVNCode) = UPPER(d.SpecCode) OR UPPER(u.AVNCode) = UPPER(d.ModelCode)) ORDER BY u.EffDateTime DESC LIMIT 1), d.SpecCode, '') AS AVNCode,
                               COALESCE((SELECT u.UnitPriceAVN FROM Fin_Mst_UnitPriceAVN u WHERE u.FlagActive = '1' AND (UPPER(u.AVNCode) = UPPER(d.SpecCode) OR UPPER(u.AVNCode) = UPPER(d.ModelCode)) ORDER BY u.EffDateTime DESC LIMIT 1), 0) AS UnitPriceAVN
                        FROM Fin_Pmt_GuaranteeDetail d
                        WHERE d.VIN <> ''
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_Pmt_PaymentAVNDetail av
                              INNER JOIN Fin_Pmt_PaymentAVN m ON m.PaymentAVNNo = av.PaymentAVNNo
                              WHERE UPPER(av.VIN) = UPPER(d.VIN) AND m.PaymentAVNStatus <> 'C'
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND UPPER(d.ModelCode) LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode.ToUpperInvariant()))); }
            sql += " ORDER BY d.VIN ASC LIMIT 200";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        // =========================================================================
        // 9 & 10. FrmNewRDInvoice.cs & FrmMngRDInvoice.cs
        //         Đề nghị giao hồ sơ / Hóa đơn giải chấp RD (RD_ReqInvoice)
        //         Bổ sung next-no, eligible-cars, approve-details dùng chung với W3 /api/fin/rd-invoices
        // =========================================================================
        g.MapGet("/rd-invoices/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { reqIVNo = $"RDIV.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/rd-invoices/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? vin) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT gd.VIN, gd.CarID AS CarId, g.DealerCode, g.BankCode AS MortageBankCode,
                               g.BankCodeMonitor, gd.GuaranteeNo, gd.DateExpired AS PGDateExpired,
                               gd.SpecDescription, gd.DlrCtrNo, gd.TransportMinutesNo
                        FROM Fin_Pmt_GuaranteeDetail gd
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = gd.GuaranteeNo
                        WHERE gd.VIN <> ''
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_RD_ReqInvoiceDtl r WHERE UPPER(r.VIN) = UPPER(gd.VIN)
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(gd.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY gd.VIN ASC LIMIT 200";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/rd-invoices/{reqIVNo}/approve-details", async (string reqIVNo, AppDbContext db, ClaimsPrincipal user, FinRdVinBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            if (dto.VINs is null || dto.VINs.Count == 0)
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", "Danh sách VIN duyệt đề nghị giao hồ sơ không được rỗng.");

            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị hóa đơn chuộc xe '{key}'.");
            if (S(master, "ReqIVStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ được duyệt chi tiết khi đề nghị ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawVin in dto.VINs)
                {
                    var vin = (rawVin ?? "").Trim().ToUpperInvariant();
                    var dtl = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no AND UPPER(VIN) = @vin",
                        ("@no", key), ("@vin", vin));
                    if (dtl is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy VIN '{vin}' trong đề nghị '{key}'.");
                    }
                    if (S(dtl, "RDReqIvDtlStatus") != "P")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", $"VIN '{vin}' phải ở trạng thái 'P' mới được duyệt.");
                    }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RD_ReqInvoiceDtl
                        SET RDReqIvDtlStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqIVNo = @no AND UPPER(VIN) = @vin",
                        ("@now", now), ("@by", actor), ("@no", key), ("@vin", vin));
                }

                var allDtls = await QueryRowsTxAsync(conn, tx, "SELECT RDReqIvDtlStatus FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no", ("@no", key));
                if (allDtls.Count > 0 && allDtls.All(r => S(r, "RDReqIvDtlStatus") == "A"))
                {
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RD_ReqInvoice
                        SET ReqIVStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqIVNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key)),
                details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no ORDER BY Id ASC", new List<(string, object?)> { ("@no", key) })
            });
        });

        // =========================================================================
        // 11 & 12. FrmNewHTCInvoice.cs & FrmNewTCGInvoice.cs
        //          Bổ sung next-code + eligible-vins dùng chung với W1 /api/fin/htc-invoices & /tcg-invoices
        // =========================================================================
        g.MapGet("/htc-invoices/next-code", async (AppDbContext db, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var prefix = string.Equals(flagisHTC?.Trim(), "2", StringComparison.Ordinal) ? "HTCLD" : "HTCIV";
            var invType = string.Equals(flagisHTC?.Trim(), "2", StringComparison.Ordinal) ? "HTCLD" : "HTC";
            var conn = await OpenConnAsync(db);
            var idRows = await QueryRowsAsync(conn,
                "SELECT InvoiceIDCode FROM Fin_Mst_InvoiceID WHERE InvoiceIDType = @tp AND FlagActive = '1' ORDER BY CreatedDate DESC",
                new List<(string, object?)> { ("@tp", invType) });
            return Results.Ok(new
            {
                htcInvoiceCode = $"{prefix}.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}",
                invoiceIDCodes = idRows.Select(r => S(r, "InvoiceIDCode")).ToList()
            });
        });

        g.MapGet("/htc-invoices/eligible-vins", async (AppDbContext db, ClaimsPrincipal user, string? vin, string? dealerCode, string? modelCode) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT d.VIN, d.ModelCode, d.SpecCode, d.SpecDescription, d.UnitPriceActual, g.DealerCode
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        LEFT JOIN Fin_Mst_InvoiceSetup s ON s.ModelCode = d.ModelCode
                        WHERE d.VIN <> ''
                          AND COALESCE(s.FlagInvoiceHTMV, '1') = '1'
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_VAT_HTCInvoiceDetail h WHERE UPPER(h.VIN) = UPPER(d.VIN) AND h.HTCStatusDetail IN ('P','A','F')
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND UPPER(d.ModelCode) LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY d.VIN ASC LIMIT 200";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/tcg-invoices/next-code", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var idRows = await QueryRowsAsync(conn,
                "SELECT InvoiceIDCode FROM Fin_Mst_InvoiceID WHERE InvoiceIDType = 'TCG' AND FlagActive = '1' ORDER BY CreatedDate DESC",
                new List<(string, object?)>());
            return Results.Ok(new
            {
                tcgInvoiceCode = $"TCGIV.{DateTime.Now:yyMMddHHmm}{Random.Shared.Next(100, 999)}",
                invoiceIDCodes = idRows.Select(r => S(r, "InvoiceIDCode")).ToList()
            });
        });

        g.MapGet("/tcg-invoices/eligible-vins", async (AppDbContext db, ClaimsPrincipal user, string? vin, string? dealerCode, string? modelCode) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT d.VIN, d.ModelCode, d.SpecCode, d.SpecDescription, d.UnitPriceActual, g.DealerCode
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        LEFT JOIN Fin_Mst_InvoiceSetup s ON s.ModelCode = d.ModelCode
                        WHERE d.VIN <> ''
                          AND COALESCE(s.FlagInvoiceTCG, '1') = '1'
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_VAT_TCGInvoiceDetail t WHERE UPPER(t.VIN) = UPPER(d.VIN) AND t.TCGStatusDetail IN ('P','A','F')
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { sql += " AND UPPER(d.ModelCode) LIKE @mc ESCAPE '\\'"; prms.Add(("@mc", LikePattern(modelCode.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY d.VIN ASC LIMIT 200";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        // =========================================================================
        // 13. FrmBank.cs — Danh mục Ngân hàng (Mst_Bank)
        //     Biz gốc: CommonSaveMasterData / Mst_Bank (FrmBank.cs)
        // =========================================================================
        g.MapGet("/mst-bank", async (
            AppDbContext db, string? bankCode, string? bankName,
            string? flagPaymentBank, string? flagMortageBank, string? flagMonitorBank, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT BankCode, BankCodeParent, BankName, Address, PhoneNo, FaxNo, BankBUCode, BankBUPattern,
                               ProvinceCode, BenBankCode, PICEmail, FlagPaymentBank, FlagMortageBank, FlagMonitorBank,
                               NumberOfGuaranteeExt, FlagActive, LogLUDateTime, LogLUBy
                        FROM Fin_Mst_Bank WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND UPPER(BankCode) LIKE @bk ESCAPE '\\'"; prms.Add(("@bk", LikePattern(bankCode.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(bankName)) { sql += " AND LOWER(BankName) LIKE @bn ESCAPE '\\'"; prms.Add(("@bn", LikePattern(bankName.ToLowerInvariant()))); }
            if (!string.IsNullOrWhiteSpace(flagPaymentBank)) { sql += " AND FlagPaymentBank = @fp"; prms.Add(("@fp", flagPaymentBank.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagMortageBank)) { sql += " AND FlagMortageBank = @fm"; prms.Add(("@fm", flagMortageBank.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagMonitorBank)) { sql += " AND FlagMonitorBank = @fmo"; prms.Add(("@fmo", flagMonitorBank.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY BankCode ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-bank", async (AppDbContext db, ClaimsPrincipal user, FinMstBankBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var rows = dto.Items ?? new List<FinMstBankItemDto>();
            if (rows.Count == 0 && !string.IsNullOrWhiteSpace(dto.BankCode))
            {
                rows.Add(new FinMstBankItemDto(
                    dto.BankCode, dto.BankCodeParent, dto.BankName, dto.Address, dto.PhoneNo, dto.FaxNo,
                    dto.BankBUCode, dto.BankBUPattern, dto.ProvinceCode, dto.BenBankCode, dto.PICEmail,
                    dto.FlagPaymentBank, dto.FlagMortageBank, dto.FlagMonitorBank, dto.NumberOfGuaranteeExt,
                    dto.FlagActive, dto.Action));
            }
            if (rows.Count == 0)
                return Err(400, "ErrHTC.CommonSaveMasterData_TableNotFound", "Danh sách ngân hàng đầu vào không được rỗng.");

            foreach (var r in rows)
            {
                var code = (r.BankCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code))
                    return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Mã ngân hàng (BankCode) không được để trống.");
                var action = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                if (action == "DELETE") continue;

                var parent = string.IsNullOrWhiteSpace(r.BankCodeParent) ? "ALL" : r.BankCodeParent.Trim().ToUpperInvariant();
                var fp = string.IsNullOrWhiteSpace(r.FlagPaymentBank) ? "1" : r.FlagPaymentBank.Trim();
                var fm = string.IsNullOrWhiteSpace(r.FlagMortageBank) ? "0" : r.FlagMortageBank.Trim();
                var fmo = string.IsNullOrWhiteSpace(r.FlagMonitorBank) ? "0" : r.FlagMonitorBank.Trim();
                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (!ValidFlags.Contains(fp) || !ValidFlags.Contains(fm) || !ValidFlags.Contains(fmo) || !ValidFlags.Contains(fa))
                    return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"Các cờ Flag* của ngân hàng '{code}' phải là '0' hoặc '1'.");

                // Rule gốc FrmBank.cs:521: Chỉ hội sở (BankCodeParent == 'ALL') mới được làm ngân hàng giám sát
                if (fmo == "1" && !string.Equals(parent, "ALL", StringComparison.OrdinalIgnoreCase))
                    return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck",
                        $"Ngân hàng '{code}': chỉ hội sở (BankCodeParent = 'ALL') mới được gán FlagMonitorBank = '1'.");
                if ((r.NumberOfGuaranteeExt ?? 0) < 0)
                    return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck",
                        $"Ngân hàng '{code}': số lần gia hạn bảo lãnh (NumberOfGuaranteeExt) không được âm.");

                if (!string.IsNullOrWhiteSpace(r.PICEmail))
                {
                    foreach (var part in r.PICEmail.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!IsValidEmail(part.Trim()))
                            return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"Email PIC '{part.Trim()}' của ngân hàng '{code}' không hợp lệ.");
                    }
                }
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var saved = 0;
            var deleted = 0;

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var r in rows)
                {
                    var code = r.BankCode!.Trim().ToUpperInvariant();
                    var action = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                    if (action == "DELETE")
                    {
                        var refUse = await QuerySingleTxAsync(conn, tx, @"
                            SELECT BankCode FROM Fin_Pmt_Guarantee WHERE BankCode = @bk
                            UNION ALL SELECT BankCode FROM Fin_Mst_BankAccount WHERE BankCode = @bk
                            UNION ALL SELECT BankCode FROM Fin_Mst_BankDealer WHERE BankCode = @bk
                            LIMIT 1", ("@bk", code));
                        if (refUse is not null)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.Mst_Bank_CheckDB_BankExist", $"Ngân hàng '{code}' đang được sử dụng trong dữ liệu nghiệp vụ, không thể xóa.");
                        }
                        deleted += await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", code));
                        continue;
                    }

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", code));
                    var parent = r.BankCodeParent is not null ? r.BankCodeParent.Trim().ToUpperInvariant() : (cur is not null ? S(cur, "BankCodeParent") : "ALL");
                    var fp = r.FlagPaymentBank is not null ? r.FlagPaymentBank.Trim() : (cur is not null ? S(cur, "FlagPaymentBank") : "1");
                    var fm = r.FlagMortageBank is not null ? r.FlagMortageBank.Trim() : (cur is not null ? S(cur, "FlagMortageBank") : "0");
                    var fmo = r.FlagMonitorBank is not null ? r.FlagMonitorBank.Trim() : (cur is not null ? S(cur, "FlagMonitorBank") : "0");
                    var fa = r.FlagActive is not null ? r.FlagActive.Trim() : (cur is not null ? S(cur, "FlagActive") : "1");

                    if (cur is null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_Bank
                            (BankCode, BankCodeParent, BankName, Address, PhoneNo, FaxNo, BankBUCode, BankBUPattern,
                             ProvinceCode, BenBankCode, PICEmail, FlagPaymentBank, FlagMortageBank, FlagMonitorBank,
                             NumberOfGuaranteeExt, FlagActive, LogLUDateTime, LogLUBy)
                            VALUES (@bk, @par, @bn, @addr, @ph, @fax, @bu, @bup, @prov, @ben, @mail, @fp, @fm, @fmo, @ext, @fa, @now, @by)",
                            ("@bk", code), ("@par", string.IsNullOrEmpty(parent) ? "ALL" : parent),
                            ("@bn", r.BankName?.Trim() ?? code), ("@addr", r.Address?.Trim() ?? ""),
                            ("@ph", r.PhoneNo?.Trim() ?? ""), ("@fax", r.FaxNo?.Trim() ?? ""),
                            ("@bu", r.BankBUCode?.Trim() ?? ""), ("@bup", r.BankBUPattern?.Trim() ?? ""),
                            ("@prov", r.ProvinceCode?.Trim() ?? ""), ("@ben", r.BenBankCode?.Trim() ?? ""),
                            ("@mail", r.PICEmail?.Trim() ?? ""), ("@fp", fp), ("@fm", fm), ("@fmo", fmo),
                            ("@ext", r.NumberOfGuaranteeExt ?? 0), ("@fa", fa), ("@now", now), ("@by", actor));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Mst_Bank
                            SET BankCodeParent = @par, BankName = @bn, Address = @addr, PhoneNo = @ph, FaxNo = @fax,
                                BankBUCode = @bu, BankBUPattern = @bup, ProvinceCode = @prov, BenBankCode = @ben,
                                PICEmail = @mail, FlagPaymentBank = @fp, FlagMortageBank = @fm, FlagMonitorBank = @fmo,
                                NumberOfGuaranteeExt = @ext, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                            WHERE BankCode = @bk",
                            ("@par", parent),
                            ("@bn", r.BankName is not null ? r.BankName.Trim() : S(cur, "BankName")),
                            ("@addr", r.Address is not null ? r.Address.Trim() : S(cur, "Address")),
                            ("@ph", r.PhoneNo is not null ? r.PhoneNo.Trim() : S(cur, "PhoneNo")),
                            ("@fax", r.FaxNo is not null ? r.FaxNo.Trim() : S(cur, "FaxNo")),
                            ("@bu", r.BankBUCode is not null ? r.BankBUCode.Trim() : S(cur, "BankBUCode")),
                            ("@bup", r.BankBUPattern is not null ? r.BankBUPattern.Trim() : S(cur, "BankBUPattern")),
                            ("@prov", r.ProvinceCode is not null ? r.ProvinceCode.Trim() : S(cur, "ProvinceCode")),
                            ("@ben", r.BenBankCode is not null ? r.BenBankCode.Trim() : S(cur, "BenBankCode")),
                            ("@mail", r.PICEmail is not null ? r.PICEmail.Trim() : S(cur, "PICEmail")),
                            ("@fp", fp), ("@fm", fm), ("@fmo", fmo),
                            ("@ext", r.NumberOfGuaranteeExt ?? I(cur, "NumberOfGuaranteeExt")),
                            ("@fa", fa), ("@now", now), ("@by", actor), ("@bk", code));
                    }
                    saved++;
                }
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { saved, deleted });
        });

        g.MapPut("/mst-bank/{bankCode}", async (string bankCode, AppDbContext db, ClaimsPrincipal user, FinMstBankItemDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = bankCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", key));
            if (cur is null)
                return Err(404, "ErrHTC.Mst_Bank_CheckDB_BankFound", $"Không tìm thấy ngân hàng '{key}'.");

            var parent = dto.BankCodeParent is not null ? dto.BankCodeParent.Trim().ToUpperInvariant() : S(cur, "BankCodeParent");
            var fp = dto.FlagPaymentBank is not null ? dto.FlagPaymentBank.Trim() : S(cur, "FlagPaymentBank");
            var fm = dto.FlagMortageBank is not null ? dto.FlagMortageBank.Trim() : S(cur, "FlagMortageBank");
            var fmo = dto.FlagMonitorBank is not null ? dto.FlagMonitorBank.Trim() : S(cur, "FlagMonitorBank");
            var fa = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");

            if (!ValidFlags.Contains(fp) || !ValidFlags.Contains(fm) || !ValidFlags.Contains(fmo) || !ValidFlags.Contains(fa))
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "Các cờ Flag* phải là '0' hoặc '1'.");
            if (fmo == "1" && !string.Equals(parent, "ALL", StringComparison.OrdinalIgnoreCase))
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "Chỉ hội sở (BankCodeParent = 'ALL') mới được làm ngân hàng giám sát.");
            if ((dto.NumberOfGuaranteeExt ?? I(cur, "NumberOfGuaranteeExt")) < 0)
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "Số lần gia hạn bảo lãnh (NumberOfGuaranteeExt) không được âm.");

            var emailStr = dto.PICEmail is not null ? dto.PICEmail.Trim() : S(cur, "PICEmail");
            if (!string.IsNullOrWhiteSpace(emailStr))
            {
                foreach (var part in emailStr.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!IsValidEmail(part.Trim()))
                        return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"Email PIC '{part.Trim()}' không hợp lệ.");
                }
            }

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_Bank
                SET BankCodeParent = @par, BankName = @bn, Address = @addr, PhoneNo = @ph, FaxNo = @fax,
                    BankBUCode = @bu, BankBUPattern = @bup, ProvinceCode = @prov, BenBankCode = @ben,
                    PICEmail = @mail, FlagPaymentBank = @fp, FlagMortageBank = @fm, FlagMonitorBank = @fmo,
                    NumberOfGuaranteeExt = @ext, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                WHERE BankCode = @bk",
                ("@par", parent),
                ("@bn", dto.BankName is not null ? dto.BankName.Trim() : S(cur, "BankName")),
                ("@addr", dto.Address is not null ? dto.Address.Trim() : S(cur, "Address")),
                ("@ph", dto.PhoneNo is not null ? dto.PhoneNo.Trim() : S(cur, "PhoneNo")),
                ("@fax", dto.FaxNo is not null ? dto.FaxNo.Trim() : S(cur, "FaxNo")),
                ("@bu", dto.BankBUCode is not null ? dto.BankBUCode.Trim() : S(cur, "BankBUCode")),
                ("@bup", dto.BankBUPattern is not null ? dto.BankBUPattern.Trim() : S(cur, "BankBUPattern")),
                ("@prov", dto.ProvinceCode is not null ? dto.ProvinceCode.Trim() : S(cur, "ProvinceCode")),
                ("@ben", dto.BenBankCode is not null ? dto.BenBankCode.Trim() : S(cur, "BenBankCode")),
                ("@mail", emailStr), ("@fp", fp), ("@fm", fm), ("@fmo", fmo),
                ("@ext", dto.NumberOfGuaranteeExt ?? I(cur, "NumberOfGuaranteeExt")),
                ("@fa", fa), ("@now", now), ("@by", actor), ("@bk", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", key)));
        });

        g.MapDelete("/mst-bank/{bankCode}", async (string bankCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = bankCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT BankCode FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", key));
            if (cur is null)
                return Err(404, "ErrHTC.Mst_Bank_CheckDB_BankFound", $"Không tìm thấy ngân hàng '{key}'.");

            var refUse = await QuerySingleAsync(conn, @"
                SELECT BankCode FROM Fin_Pmt_Guarantee WHERE BankCode = @bk
                UNION ALL SELECT BankCode FROM Fin_Mst_BankAccount WHERE BankCode = @bk
                UNION ALL SELECT BankCode FROM Fin_Mst_BankDealer WHERE BankCode = @bk
                LIMIT 1", ("@bk", key));
            if (refUse is not null)
                return Err(400, "ErrHTC.Mst_Bank_CheckDB_BankExist", $"Ngân hàng '{key}' đang phát sinh dữ liệu bảo lãnh/tài khoản, không thể xóa.");

            await ExecAsync(conn, "DELETE FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", key));
            return Results.Ok(new { deleted = true, bankCode = key });
        });

        // =========================================================================
        // 14. FrmMstAccountBank.cs — Danh mục Tài khoản Ngân hàng (Mst_BankAccount)
        //     Biz gốc: Mst_BankAccount_Save_New20190701 (Biz.HTC.WH.My.cs:9140)
        // =========================================================================
        g.MapGet("/mst-bank-accounts", async (
            AppDbContext db, ClaimsPrincipal user,
            string? accountNo, string? bankCode, string? dealerCode, string? flagAccGrtClaim, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT a.AccountNo, a.AccountName, a.BankCode, COALESCE(b.BankName, '') AS BankName,
                               a.DealerCode,
                               COALESCE((SELECT dl.DealerName FROM Fin_Mst_BankDealer dl WHERE dl.DealerCode = a.DealerCode AND dl.DealerName <> '' ORDER BY dl.Id DESC LIMIT 1), a.DealerCode) AS DealerName,
                               a.FlagAccGrtClaim, a.FlagActive, a.FlagisHTC, a.LogLUDateTime, a.LogLUBy
                        FROM Fin_Mst_BankAccount a
                        LEFT JOIN Fin_Mst_Bank b ON b.BankCode = a.BankCode
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND a.DealerCode = @dl"; prms.Add(("@dl", effDealer)); }
            if (!string.IsNullOrWhiteSpace(accountNo)) { sql += " AND a.AccountNo LIKE @acc ESCAPE '\\'"; prms.Add(("@acc", LikePattern(accountNo))); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND a.BankCode = @bk"; prms.Add(("@bk", bankCode.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(flagAccGrtClaim)) { sql += " AND a.FlagAccGrtClaim = @fg"; prms.Add(("@fg", flagAccGrtClaim.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND a.FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY a.DealerCode ASC, a.AccountNo ASC, a.BankCode ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-bank-accounts", async (AppDbContext db, ClaimsPrincipal user, FinMstBankAccountBatchDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var rows = dto.Items ?? new List<FinMstBankAccountItemDto>();
            if (rows.Count == 0 && !string.IsNullOrWhiteSpace(dto.AccountNo))
            {
                rows.Add(new FinMstBankAccountItemDto(
                    dto.AccountNo, dto.AccountName, dto.BankCode, dto.DealerCode,
                    dto.FlagAccGrtClaim, dto.FlagActive, dto.FlagisHTC, dto.Action));
            }
            if (rows.Count == 0)
                return Err(400, "ErrHTC.Mst_BankAccount_Save_Input_Mst_BankAccountTblNotFound",
                    "Bảng dữ liệu tài khoản ngân hàng (Mst_BankAccount) không được rỗng.");

            var conn = await OpenConnAsync(db);
            var seenKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rows)
            {
                var accNo = (r.AccountNo ?? "").Trim();
                if (string.IsNullOrEmpty(accNo))
                    return Err(400, "ErrHTC.Mst_BankAccount_Get", "Số tài khoản (AccountNo) không được để trống.");

                var bkCode = (r.BankCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(bkCode))
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_InValidBankCode", $"Mã ngân hàng của tài khoản '{accNo}' không được để trống.");

                var action = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                if (action == "DELETE") continue;

                if (!seenKey.Add($"{accNo}|{bkCode}"))
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_DuplicateAccountNo", $"Trùng cặp (AccountNo, BankCode) = ({accNo}, {bkCode}) trong danh sách lưu.");

                var dl = (r.DealerCode ?? "").Trim();
                if (string.IsNullOrEmpty(dl))
                    return Err(400, "ErrHTC.CommonAppData_MstDealerNotFound", $"Mã đại lý của tài khoản '{accNo}' không được để trống.");

                var fg = string.IsNullOrWhiteSpace(r.FlagAccGrtClaim) ? "0" : r.FlagAccGrtClaim.Trim();
                if (!ValidFlags.Contains(fg))
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_InvalidFlagAccGrtClaim", $"Cờ TK công văn (FlagAccGrtClaim) của '{accNo}' phải là '0' hoặc '1'.");

                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (!ValidFlags.Contains(fa))
                    return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"FlagActive của '{accNo}' phải là '0' hoặc '1'.");

                var fhtc = string.IsNullOrWhiteSpace(r.FlagisHTC) ? "1" : r.FlagisHTC.Trim();
                if (!ValidFlagisHTC.Contains(fhtc))
                    return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"FlagisHTC của '{accNo}' phải là '1' (HTC) hoặc '2' (HTCLD).");

                var bk = await QuerySingleAsync(conn, "SELECT BankCode FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", bkCode));
                if (bk is null)
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_InValidBankCode", $"Mã ngân hàng '{bkCode}' của tài khoản '{accNo}' không tồn tại trong Mst_Bank.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            var saved = 0;
            var deleted = 0;

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var r in rows)
                {
                    var accNo = r.AccountNo!.Trim();
                    var bkCode = r.BankCode!.Trim().ToUpperInvariant();
                    var action = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                    if (action == "DELETE")
                    {
                        deleted += await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", accNo), ("@bk", bkCode));
                        continue;
                    }

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", accNo), ("@bk", bkCode));
                    var fg = string.IsNullOrWhiteSpace(r.FlagAccGrtClaim) ? (cur is not null ? S(cur, "FlagAccGrtClaim") : "0") : r.FlagAccGrtClaim.Trim();
                    var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? (cur is not null ? S(cur, "FlagActive") : "1") : r.FlagActive.Trim();
                    var fhtc = string.IsNullOrWhiteSpace(r.FlagisHTC) ? (cur is not null ? S(cur, "FlagisHTC") : "1") : r.FlagisHTC.Trim();

                    if (cur is null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_BankAccount
                            (AccountNo, AccountName, BankCode, DealerCode, FlagAccGrtClaim, FlagActive, FlagisHTC, LogLUDateTime, LogLUBy)
                            VALUES (@acc, @an, @bk, @dl, @fg, @fa, @fhtc, @now, @by)",
                            ("@acc", accNo), ("@an", r.AccountName?.Trim() ?? accNo),
                            ("@bk", bkCode), ("@dl", r.DealerCode!.Trim()),
                            ("@fg", fg), ("@fa", fa), ("@fhtc", fhtc), ("@now", now), ("@by", actor));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Mst_BankAccount
                            SET AccountName = @an, DealerCode = @dl, FlagAccGrtClaim = @fg,
                                FlagActive = @fa, FlagisHTC = @fhtc, LogLUDateTime = @now, LogLUBy = @by
                            WHERE AccountNo = @acc AND BankCode = @bk",
                            ("@an", r.AccountName is not null ? r.AccountName.Trim() : S(cur, "AccountName")),
                            ("@dl", r.DealerCode!.Trim()),
                            ("@fg", fg), ("@fa", fa), ("@fhtc", fhtc),
                            ("@now", now), ("@by", actor), ("@acc", accNo), ("@bk", bkCode));
                    }
                    saved++;
                }
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { saved, deleted });
        });

        g.MapPut("/mst-bank-accounts/{accountNo}", async (string accountNo, string? bankCode, AppDbContext db, ClaimsPrincipal user, FinMstBankAccountItemDto dto) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = accountNo.Trim();
            var conn = await OpenConnAsync(db);
            Dictionary<string, object?>? cur;
            var keyBank = !string.IsNullOrWhiteSpace(bankCode) ? bankCode.Trim().ToUpperInvariant() : (dto.BankCode is not null ? dto.BankCode.Trim().ToUpperInvariant() : "");
            if (!string.IsNullOrEmpty(keyBank))
            {
                cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", key), ("@bk", keyBank));
            }
            else
            {
                var matches = await QueryRowsAsync(conn, "SELECT * FROM Fin_Mst_BankAccount WHERE AccountNo = @acc", new List<(string, object?)> { ("@acc", key) });
                if (matches.Count > 1)
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_InValidBankCode", $"Số tài khoản '{key}' tồn tại ở nhiều ngân hàng, cần truyền thêm tham số bankCode.");
                cur = matches.Count == 1 ? matches[0] : null;
            }
            if (cur is null)
                return Err(404, "ErrHTC.Mst_BankAccount_Get", $"Không tìm thấy tài khoản ngân hàng '{key}'.");

            var curBank = S(cur, "BankCode");
            var bkCode = dto.BankCode is not null ? dto.BankCode.Trim().ToUpperInvariant() : curBank;
            if (dto.BankCode is not null)
            {
                var bk = await QuerySingleAsync(conn, "SELECT BankCode FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", bkCode));
                if (bk is null)
                    return Err(400, "ErrHTC.Mst_BankAccount_Save_InValidBankCode", $"Mã ngân hàng '{bkCode}' không tồn tại.");
            }

            var fg = dto.FlagAccGrtClaim is not null ? dto.FlagAccGrtClaim.Trim() : S(cur, "FlagAccGrtClaim");
            if (!ValidFlags.Contains(fg))
                return Err(400, "ErrHTC.Mst_BankAccount_Save_InvalidFlagAccGrtClaim", "FlagAccGrtClaim phải là '0' hoặc '1'.");

            var fa = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (!ValidFlags.Contains(fa))
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "FlagActive phải là '0' hoặc '1'.");

            var fhtc = dto.FlagisHTC is not null ? dto.FlagisHTC.Trim() : S(cur, "FlagisHTC");
            if (!ValidFlagisHTC.Contains(fhtc))
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "FlagisHTC phải là '1' (HTC) hoặc '2' (HTCLD).");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_BankAccount
                SET AccountName = @an, BankCode = @bk, DealerCode = @dl, FlagAccGrtClaim = @fg,
                    FlagActive = @fa, FlagisHTC = @fhtc, LogLUDateTime = @now, LogLUBy = @by
                WHERE AccountNo = @acc AND BankCode = @curBk",
                ("@an", dto.AccountName is not null ? dto.AccountName.Trim() : S(cur, "AccountName")),
                ("@bk", bkCode),
                ("@dl", dto.DealerCode is not null ? dto.DealerCode.Trim() : S(cur, "DealerCode")),
                ("@fg", fg), ("@fa", fa), ("@fhtc", fhtc),
                ("@now", now), ("@by", actor), ("@acc", key), ("@curBk", curBank));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", key), ("@bk", bkCode)));
        });

        g.MapDelete("/mst-bank-accounts/{accountNo}", async (string accountNo, string? bankCode, AppDbContext db, ClaimsPrincipal user) =>
        {
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            await EnsureSchemaAsync(db);
            var key = accountNo.Trim();
            var conn = await OpenConnAsync(db);
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var bk = bankCode.Trim().ToUpperInvariant();
                var n = await ExecAsync(conn, "DELETE FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", key), ("@bk", bk));
                if (n == 0)
                    return Err(404, "ErrHTC.Mst_BankAccount_Get", $"Không tìm thấy tài khoản ngân hàng '{key}' ({bk}).");
                return Results.Ok(new { deleted = true, accountNo = key, bankCode = bk });
            }

            var matches = await QueryRowsAsync(conn, "SELECT AccountNo, BankCode FROM Fin_Mst_BankAccount WHERE AccountNo = @acc", new List<(string, object?)> { ("@acc", key) });
            if (matches.Count == 0)
                return Err(404, "ErrHTC.Mst_BankAccount_Get", $"Không tìm thấy tài khoản ngân hàng '{key}'.");
            if (matches.Count > 1)
                return Err(400, "ErrHTC.Mst_BankAccount_Save_InValidBankCode", $"Số tài khoản '{key}' tồn tại ở nhiều ngân hàng, cần truyền thêm tham số bankCode.");

            var onlyBk = S(matches[0], "BankCode");
            await ExecAsync(conn, "DELETE FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND BankCode = @bk", ("@acc", key), ("@bk", onlyBk));
            return Results.Ok(new { deleted = true, accountNo = key, bankCode = onlyBk });
        });
    }

    // =========================================================================
    // Schema SQLite + Postgres idempotent — gọi chung FinanceModuleEndpoints.EnsureSchemaAsync
    // =========================================================================
    internal static async Task EnsureSchemaAsync(AppDbContext db)
    {
        await FinanceModuleEndpoints.EnsureSchemaAsync(db);
        await FinanceModuleWave3Endpoints.EnsureSchemaAsync(db);
        if (_wave5SchemaReady) return;
        await _wave5SchemaLock.WaitAsync();
        try
        {
            if (_wave5SchemaReady) return;
            var isPg = db.Database.IsNpgsql();
            var idCol = isPg ? "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
            var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
            var pctCol = isPg ? "DOUBLE PRECISION" : "REAL";
            var conn = await OpenConnAsync(db);

            var ddls = new[]
            {
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_Bank (
                    BankCode TEXT PRIMARY KEY,
                    BankCodeParent TEXT NOT NULL DEFAULT 'ALL',
                    BankName TEXT NOT NULL DEFAULT '',
                    Address TEXT NOT NULL DEFAULT '',
                    PhoneNo TEXT NOT NULL DEFAULT '',
                    FaxNo TEXT NOT NULL DEFAULT '',
                    BankBUCode TEXT NOT NULL DEFAULT '',
                    BankBUPattern TEXT NOT NULL DEFAULT '',
                    ProvinceCode TEXT NOT NULL DEFAULT '',
                    BenBankCode TEXT NOT NULL DEFAULT '',
                    PICEmail TEXT NOT NULL DEFAULT '',
                    FlagPaymentBank TEXT NOT NULL DEFAULT '1',
                    FlagMortageBank TEXT NOT NULL DEFAULT '0',
                    FlagMonitorBank TEXT NOT NULL DEFAULT '0',
                    NumberOfGuaranteeExt INT NOT NULL DEFAULT 0,
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_BankAccount (
                    AccountNo TEXT NOT NULL,
                    AccountName TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    FlagAccGrtClaim TEXT NOT NULL DEFAULT '0',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT '',
                    PRIMARY KEY (AccountNo, BankCode)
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
                    LogLUBy TEXT NOT NULL DEFAULT ''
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
                @"CREATE TABLE IF NOT EXISTS Fin_RM_ReqMortgage (
                    ReqRMNo TEXT PRIMARY KEY,
                    MortageBankCode TEXT NOT NULL DEFAULT '',
                    MortageDate TEXT NOT NULL DEFAULT '',
                    RMStatus TEXT NOT NULL DEFAULT 'P',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RM_ReqMortgageDtl (
                    Id {idCol},
                    ReqRMNo TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    CQNo TEXT NOT NULL DEFAULT '',
                    CONo TEXT NOT NULL DEFAULT '',
                    DeclarationNo TEXT NOT NULL DEFAULT '',
                    CODate TEXT NOT NULL DEFAULT '',
                    OrderNoMnfPlMMS TEXT NOT NULL DEFAULT '',
                    DRDtlStatus TEXT NOT NULL DEFAULT 'A',
                    RMDtlStatus TEXT NOT NULL DEFAULT 'P',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    ReqDMNo TEXT NOT NULL DEFAULT '',
                    RedeemDate TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Car_BankBillMinutes (
                    BankBillMnNo TEXT PRIMARY KEY,
                    BankGuarenteeCode TEXT NOT NULL DEFAULT '',
                    BankBillDate TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    MB_BankName TEXT NOT NULL DEFAULT '',
                    BankBillReciveDate TEXT NOT NULL DEFAULT '',
                    CreatedDateTime TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LUDateTime TEXT NOT NULL DEFAULT '',
                    LUBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Car_BankBillMinutesDtl (
                    Id {idCol},
                    BankBillMnNo TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarId TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    CabinCONo TEXT NOT NULL DEFAULT '',
                    CONo TEXT NOT NULL DEFAULT '',
                    DeclarationNo TEXT NOT NULL DEFAULT '',
                    CQNo TEXT NOT NULL DEFAULT '',
                    BankGuaranteeNo TEXT NOT NULL DEFAULT '',
                    GuaranteeBankCode TEXT NOT NULL DEFAULT '',
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    HTCInvoiceNo TEXT NOT NULL DEFAULT '',
                    TCGInvoiceNo TEXT NOT NULL DEFAULT '',
                    InvoiceNoFactory TEXT NOT NULL DEFAULT '',
                    MD_CompanyName TEXT NOT NULL DEFAULT '',
                    TransportMinutesNo TEXT NOT NULL DEFAULT '',
                    GuarenteeDateStart TEXT NOT NULL DEFAULT '',
                    ClaimAmount {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RQ_BankingTransPmt (
                    Id {idCol},
                    RQ_BankingTransNo TEXT NOT NULL DEFAULT '',
                    BkTransType TEXT NOT NULL DEFAULT 'PMT',
                    PaymentNo TEXT NOT NULL DEFAULT '',
                    PaymentType TEXT NOT NULL DEFAULT 'PMT',
                    DisbursementType TEXT NOT NULL DEFAULT 'CK',
                    TransferAmount {numCol} NOT NULL DEFAULT 0,
                    LoanPeriod INT NOT NULL DEFAULT 0,
                    DisbursementTerm INT NOT NULL DEFAULT 0,
                    DisbursementInterestRate {pctCol} NOT NULL DEFAULT 0,
                    FirstInterestPmtDate TEXT NOT NULL DEFAULT '',
                    CreditContractNo TEXT NOT NULL DEFAULT '',
                    CreditContractDate TEXT NOT NULL DEFAULT '',
                    Purpose TEXT NOT NULL DEFAULT '',
                    InvoiceNo TEXT NOT NULL DEFAULT '',
                    FlagAuthority TEXT NOT NULL DEFAULT '0',
                    Representative TEXT NOT NULL DEFAULT '',
                    AuthorityInfo TEXT NOT NULL DEFAULT '',
                    PaymentAccount TEXT NOT NULL DEFAULT '',
                    LoanLimit {numCol} NOT NULL DEFAULT 0,
                    AmountDisbursed {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RQ_BankingTransGrt (
                    Id {idCol},
                    RQ_BankingTransNo TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    BankGuaranteeNo TEXT NOT NULL DEFAULT '',
                    GrtReceive TEXT NOT NULL DEFAULT '',
                    GrtReceiveAddress TEXT NOT NULL DEFAULT '',
                    GrtTerm INT NOT NULL DEFAULT 30,
                    GrtDateStart TEXT NOT NULL DEFAULT '',
                    GrtLatePmtDate TEXT NOT NULL DEFAULT '',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    DateExpired TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )"
            };

            foreach (var ddl in ddls)
                await ExecAsync(conn, ddl);

            // Idempotent ALTER bổ sung cột cho bảng dùng chung (AUDIT FIX QUEUE W5)
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_PaymentDetail", "InterestRate", $"{pctCol} NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_PaymentDetail", "LoanPeriod", "INT NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgage", "LUDateTime", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgage", "LUBy", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgage", "FinishDate", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgage", "FinishBy", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "DealerCode", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "MortageBankCode", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "FinishDate", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "FinishBy", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "Remark", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RM_ReqMortgageDtl", "MMSDocReqIdx", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "HTCInvoiceCode", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "HTCInvoiceDate", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "TCGInvoiceCode", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "TCGInvoiceDate", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "GuaranteeNo", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "GuarenteeDateOpen", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "GuarenteeAmont", $"{numCol} NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "GuarenteePmtAmount_AF", $"{numCol} NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Car_BankBillMinutesDtl", "NumberOfDaysDeferredPayment", "INT NOT NULL DEFAULT 0");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransPmt", "DisbursementRequestDate", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransPmt", "PaymentBankCode", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransGrt", "DisbursementRequestDate", "TEXT NOT NULL DEFAULT ''");

            // Seed idempotent dữ liệu mẫu Wave 5
            var now = NowStr();
            var today = DateTime.Now.ToString("yyyy-MM-dd");

            var bankCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_Bank");
            if (bankCnt is not null && I(bankCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_Bank
                    (BankCode, BankCodeParent, BankName, Address, PhoneNo, ProvinceCode, BenBankCode, PICEmail,
                     FlagPaymentBank, FlagMortageBank, FlagMonitorBank, NumberOfGuaranteeExt, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES
                    ('TCB', 'ALL', 'Ngân hàng TMCP Kỹ thương Việt Nam (Techcombank)', '191 Bà Triệu, Hà Nội', '02439446368', '4', '01310001', 'tcb.fin@techcombank.com.vn', '1', '1', '1', 2, '1', @now, 'system'),
                    ('VCB', 'ALL', 'Ngân hàng TMCP Ngoại thương Việt Nam (Vietcombank)', '198 Trần Quang Khải, Hà Nội', '02439343137', '4', '01203001', 'vcb.corp@vietcombank.com.vn', '1', '1', '1', 2, '1', @now, 'system'),
                    ('VTB', 'ALL', 'Ngân hàng TMCP Công thương Việt Nam (VietinBank)', '108 Trần Hưng Đạo, Hà Nội', '02439421030', '4', '01201001', 'vtb.corp@vietinbank.vn', '1', '1', '1', 1, '1', @now, 'system'),
                    ('MBB', 'ALL', 'Ngân hàng TMCP Quân đội (MBBank)', '63 Lê Văn Lương, Hà Nội', '02462661088', '4', '01311001', 'mbb.corp@mbbank.com.vn', '1', '1', '1', 1, '1', @now, 'system'),
                    ('BIDV', 'ALL', 'Ngân hàng TMCP Đầu tư và Phát triển VN (BIDV)', '194 Trần Quang Khải, Hà Nội', '02422200588', '4', '01202001', 'bidv.corp@bidv.com.vn', '1', '1', '1', 1, '1', @now, 'system')",
                    ("@now", now));
            }

            var accCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_BankAccount");
            if (accCnt is not null && I(accCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_BankAccount
                    (AccountNo, AccountName, BankCode, DealerCode, FlagAccGrtClaim, FlagActive, FlagisHTC, LogLUDateTime, LogLUBy)
                    VALUES
                    ('112000188888', 'Công ty CP Hyundai Thành Công VN', 'VTB', 'HTC', '1', '1', '1', @now, 'system'),
                    ('190011223344', 'Đại lý Hyundai Giải Phóng - VN049', 'TCB', 'VN049', '1', '1', '1', @now, 'system'),
                    ('001122334455', 'Đại lý Hyundai Hà Đông - VN015', 'MBB', 'VN015', '0', '1', '1', @now, 'system')",
                    ("@now", now));
            }

            var rmCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_RM_ReqMortgage");
            if (rmCnt is not null && I(rmCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_RM_ReqMortgage
                    (ReqRMNo, MortageBankCode, MortageDate, RMStatus, CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, Remark, LogLUDateTime, LogLUBy)
                    VALUES
                    ('RM-SEED-2026-001', 'TCB', @dt, 'P', @now, 'system', '', '', 'Đề nghị thế chấp xe mẫu Wave 5', @now, 'system')",
                    ("@dt", today), ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_RM_ReqMortgageDtl
                    (ReqRMNo, VIN, CarID, ModelCode, EngineNo, CQNo, CONo, DeclarationNo, CODate,
                     OrderNoMnfPlMMS, DRDtlStatus, RMDtlStatus, LogLUDateTime, LogLUBy)
                    VALUES
                    ('RM-SEED-2026-001', 'RLUB123456789W501', 'CAR-W5-001', 'ACCENT', 'G4FGW5001', 'CQ-W5-001', 'CO-W5-001', 'TKHQ-W5-001', @dt,
                     'ORD-W5-001', 'A', 'P', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var bbbgCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Car_BankBillMinutes");
            if (bbbgCnt is not null && I(bbbgCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Car_BankBillMinutes
                    (BankBillMnNo, BankGuarenteeCode, BankBillDate, BankCode, MB_BankName, BankBillReciveDate,
                     CreatedDateTime, CreatedBy, Remark, LUDateTime, LUBy, LogLUDateTime, LogLUBy)
                    VALUES
                    ('BBBG-SEED-2026-001', 'TCB', @dt, 'VTB', 'Ngân hàng TMCP Công thương Việt Nam (VietinBank)', @dt,
                     @now, 'system', 'Biên bản bàn giao hối phiếu mẫu Wave 5', @now, 'system', @now, 'system')",
                    ("@dt", today), ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Car_BankBillMinutesDtl
                    (BankBillMnNo, VIN, CarId, SpecCode, SpecDescription, EngineNo, CONo, DeclarationNo, CQNo,
                     BankGuaranteeNo, GuaranteeBankCode, DlrCtrNo, MD_CompanyName, GuarenteeDateStart, ClaimAmount, LogLUDateTime, LogLUBy)
                    VALUES
                    ('BBBG-SEED-2026-001', 'RLUB123456789W401', 'CAR-W4-001', 'ACC-1.5AT', 'Accent 1.5 AT', 'G4FGW4001', 'CO-W4-001', 'TKHQ-W4-001', 'CQ-W4-001',
                     'BL-TCB-2026-001', 'TCB', 'DLRCTR-W4-01', 'Hyundai Giải Phóng', @dt, 500000000, @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            _wave5SchemaReady = true;
        }
        finally
        {
            _wave5SchemaLock.Release();
        }
    }
}

// =========================================================================
// DTOs Wave 5 (14 màn Finance)
// =========================================================================
public record FinGrtAttachFileItemDto(string? GrtFileName, string? GrtFilePath, long? FileSizeBytes);
public record FinGrtAttachFilesBatchDto(List<FinGrtAttachFileItemDto>? Files);

public record FinUpdatePmInterestItemDto(string? PaymentNo, decimal? InterestRate, int? LoanPeriod);
public record FinUpdatePmInterestBatchDto(List<FinUpdatePmInterestItemDto>? Items);

public record FinRmReqMortgageDtlDto(
    string? VIN, string? CarID, string? ModelCode, string? EngineNo,
    string? CQNo, string? CONo, string? DeclarationNo, string? CODate,
    string? OrderNoMnfPlMMS, string? DRDtlStatus,
    string? DealerCode = null, string? Remark = null, string? MMSDocReqIdx = null);

public record FinRmReqMortgageCreateDto(
    string? ReqRMNo, string? MortageBankCode, string? MortageDate, string? Remark,
    List<FinRmReqMortgageDtlDto>? Details);

public record FinRmReqMortgagePatchDto(string? MortageBankCode, string? MortageDate, string? Remark);
public record FinRmVinBatchDto(List<string>? VINs);
public record FinRmRedeemBatchDto(string? ReqDMNo, List<string>? VINs);

public record FinBankBillMinutesDtlDto(
    string? VIN, string? CarId, string? SpecCode, string? SpecDescription,
    string? EngineNo, string? CabinCONo, string? CONo, string? DeclarationNo, string? CQNo,
    string? BankGuaranteeNo, string? GuaranteeBankCode, string? DlrCtrNo,
    string? HTCInvoiceNo, string? TCGInvoiceNo, string? InvoiceNoFactory,
    string? MD_CompanyName, string? TransportMinutesNo, string? GuarenteeDateStart, decimal? ClaimAmount);

public record FinBankBillMinutesCreateDto(
    string? BankBillMnNo, string? BankCode, string? BankBillDate, string? BankBillReciveDate,
    string? Remark, List<FinBankBillMinutesDtlDto>? Details);

public record FinBankBillMinutesItemDto(
    string? BankBillMnNo, string? BankCode, string? BankBillDate, string? BankBillReciveDate, string? Remark);
public record FinBankBillMinutesBatchUpdateDto(List<FinBankBillMinutesItemDto>? Items);

public record FinRqBankingPmtSubDto(
    string? BkTransType, string? PaymentNo, string? PaymentType, string? DisbursementType,
    decimal? TransferAmount, int? LoanPeriod, int? DisbursementTerm, decimal? DisbursementInterestRate,
    string? FirstInterestPmtDate, string? CreditContractNo, string? CreditContractDate,
    string? Purpose, string? InvoiceNo, string? FlagAuthority, string? Representative,
    string? AuthorityInfo, string? PaymentAccount, decimal? LoanLimit, decimal? AmountDisbursed,
    string? DisbursementRequestDate = null);

public record FinRqBankingGrtSubDto(
    string? GuaranteeNo, string? BankGuaranteeNo, string? GrtReceive, string? GrtReceiveAddress,
    int? GrtTerm, string? GrtDateStart, string? GrtLatePmtDate, decimal? TotalAmount, string? DateExpired,
    string? DisbursementRequestDate = null);

public record FinRqBankingFullSaveDto(
    string? RQ_BankingTransNo, string? BankCode, string? MB_BankName,
    string? DealerCode, string? MD_DealerName, string? BizResNumber, string? LoanType, string? Remark,
    FinRqBankingPmtSubDto? Pmt, FinRqBankingGrtSubDto? Grt, List<FinRqAttachFileDto>? AttachFiles);

public record FinRqBankingPatchDto(
    string? BizResNumber, string? LoanType, string? Remark,
    FinRqBankingPmtSubDto? Pmt = null, FinRqBankingGrtSubDto? Grt = null);

public record FinRdVinBatchDto(List<string>? VINs);

public record FinMstBankItemDto(
    string? BankCode, string? BankCodeParent, string? BankName, string? Address,
    string? PhoneNo, string? FaxNo, string? BankBUCode, string? BankBUPattern,
    string? ProvinceCode, string? BenBankCode, string? PICEmail,
    string? FlagPaymentBank, string? FlagMortageBank, string? FlagMonitorBank,
    int? NumberOfGuaranteeExt, string? FlagActive, string? Action);

public record FinMstBankBatchDto(
    string? BankCode, string? BankCodeParent, string? BankName, string? Address,
    string? PhoneNo, string? FaxNo, string? BankBUCode, string? BankBUPattern,
    string? ProvinceCode, string? BenBankCode, string? PICEmail,
    string? FlagPaymentBank, string? FlagMortageBank, string? FlagMonitorBank,
    int? NumberOfGuaranteeExt, string? FlagActive, string? Action,
    List<FinMstBankItemDto>? Items);

public record FinMstBankAccountItemDto(
    string? AccountNo, string? AccountName, string? BankCode, string? DealerCode,
    string? FlagAccGrtClaim, string? FlagActive, string? FlagisHTC, string? Action);

public record FinMstBankAccountBatchDto(
    string? AccountNo, string? AccountName, string? BankCode, string? DealerCode,
    string? FlagAccGrtClaim, string? FlagActive, string? FlagisHTC, string? Action,
    List<FinMstBankAccountItemDto>? Items);
