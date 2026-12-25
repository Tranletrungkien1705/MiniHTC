using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Ngân hàng / Hóa đơn GTGT / Bảo lãnh / Kế toán — Wave 3 (10 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (TError.ErrHTC.*), tính toán chuẩn, transaction + rollback
/// và partial PUT anti-wipe được cô lập hoàn toàn trong file này; gọi từ FinanceModuleEndpoints.cs — 0 dòng sửa trong Program.cs.
/// </summary>
public static class FinanceModuleWave3Endpoints
{
    private static readonly SemaphoreSlim _schemaLock = new(1, 1);
    private static volatile bool _schemaReady;

    private static readonly HashSet<string> ValidTypeApprTCF = new(StringComparer.OrdinalIgnoreCase) { "ONLINE", "OFFLINE" };
    private static readonly HashSet<string> ValidFlagisHTC = new(StringComparer.Ordinal) { "1", "2" };
    private static readonly HashSet<string> ValidTypeRDReqIv = new(StringComparer.OrdinalIgnoreCase) { "DEALER", "BANKBL", "BANKLC" };
    private static string LikePattern(string input) => FinanceModuleEndpoints.LikePattern(input);

    // Dùng chung ResolveDealerScopeAsync từ FinanceModuleEndpoints (hỗ trợ JWT + fallback SysUsers)

    public static void MapFinanceWave3Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmPaymentType.cs — Danh mục Hình thức Thanh toán (Mst_PaymentType)
        //    Biz gốc: CommonSaveMasterData (TERP.BizHTC/BizHTC.Common.cs)
        // =========================================================================
        g.MapGet("/payment-types", async (
            AppDbContext db, string? paymentType, string? paymentName, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT PaymentType, PaymentName, FlagActive, LogLUDateTime, LogLUBy
                        FROM Fin_Mst_PaymentType WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(paymentType))
            {
                sql += " AND UPPER(PaymentType) LIKE @pt ESCAPE '\\'";
                prms.Add(("@pt", LikePattern(paymentType.ToUpperInvariant())));
            }
            if (!string.IsNullOrWhiteSpace(paymentName))
            {
                sql += " AND LOWER(PaymentName) LIKE @pn ESCAPE '\\'";
                prms.Add(("@pn", LikePattern(paymentName.ToLowerInvariant())));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                sql += " AND FlagActive = @fa";
                prms.Add(("@fa", flagActive.Trim()));
            }
            sql += " ORDER BY PaymentType ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/payment-types", async (AppDbContext db, ClaimsPrincipal user, FinPaymentTypeSaveBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var rows = dto.Items ?? new List<FinPaymentTypeItemDto>();
            if (rows.Count == 0 && (dto.PaymentType is not null || dto.PaymentName is not null))
            {
                rows.Add(new FinPaymentTypeItemDto(dto.PaymentType, dto.PaymentName, dto.FlagActive, dto.Action));
            }
            if (rows.Count == 0)
                return Err(400, "ErrHTC.CommonSaveMasterData_TableNotFound", "Danh sách hình thức thanh toán đầu vào không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var saved = 0;
                var deleted = 0;
                foreach (var r in rows)
                {
                    var code = (r.PaymentType ?? "").Trim().ToUpperInvariant();
                    var name = (r.PaymentName ?? "").Trim();
                    var action = (r.Action ?? "UPSERT").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(code))
                        return Err(400, "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", "Mã hình thức thanh toán (PaymentType) không được để trống.");

                    if (action == "DELETE")
                    {
                        await ExecTxAsync(conn, tx, "DELETE FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", code));
                        deleted++;
                        continue;
                    }

                    if (string.IsNullOrEmpty(name))
                        return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", $"Tên hình thức thanh toán của mã '{code}' không được để trống.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", code));
                    var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? (cur is not null ? S(cur, "FlagActive") : "1") : r.FlagActive.Trim();
                    if (cur is null)
                    {
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Mst_PaymentType (PaymentType, PaymentName, FlagActive, LogLUDateTime, LogLUBy)
                            VALUES (@c, @n, @fa, @now, @by)",
                            ("@c", code), ("@n", name), ("@fa", fa), ("@now", now), ("@by", actor));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Mst_PaymentType SET PaymentName = @n, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                            WHERE PaymentType = @c",
                            ("@c", code), ("@n", name), ("@fa", fa), ("@now", now), ("@by", actor));
                    }
                    saved++;
                }

                await tx.CommitAsync();
                return Results.Ok(new { saved, deleted });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPut("/payment-types/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinPaymentTypeItemDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", $"Không tìm thấy hình thức thanh toán '{key}'.");

            var newName = dto.PaymentName is not null ? dto.PaymentName.Trim() : S(cur, "PaymentName");
            if (string.IsNullOrEmpty(newName))
                return Err(400, "ErrHTC.CommonSaveMasterData_SpecialRecheck", "Tên hình thức thanh toán không được để trống.");

            var newFa = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Mst_PaymentType SET PaymentName = @n, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentType = @c",
                ("@c", key), ("@n", newName), ("@fa", string.IsNullOrEmpty(newFa) ? "1" : newFa), ("@now", now), ("@by", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", key)));
        });

        g.MapDelete("/payment-types/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.PaymentPaymentCreate_InvalidPaymentType", $"Không tìm thấy hình thức thanh toán '{key}'.");

            await ExecAsync(conn, "DELETE FROM Fin_Mst_PaymentType WHERE PaymentType = @c", ("@c", key));
            return Results.Ok(new { deleted = true, paymentType = key });
        });

        // =========================================================================
        // 2. FrmMngPM_ApproveAuto.cs — Duyệt tự động Thanh toán Ngân hàng TCF
        //    Biz gốc: OS_DMS_TCF_WA_Bank_BankStatementDtl_Get + PaymentPaymentApprove_Approve_New20210601
        // =========================================================================
        g.MapGet("/pm-approve-auto", async (
            AppDbContext db, ClaimsPrincipal user, string? typeApprTCF, string? dateFrom, string? dateTo,
            string? paymentStatus, string? dealerCode, string? statusMapTCF) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT PaymentNo, DealerCode, PaymentType, BankCodeSend, BankCodeReceive,
                               BankAccountReceive, TotalAmount, PaymentStatus, StatusMapTCF, TypeApprTCF,
                               AccountingRecordNo, PaymentEndDate, TCF_AutoId, TCF_BSInputNo,
                               TCF_RemarkTranfer, TCF_MaGiaoDich, TCF_ValGhiCo, FlagLoaiGD,
                               ApprovedADate, ApprovedABy, ApprovedFDate, ApprovedFBy,
                               LogLUDateTime, LogLUBy
                        FROM Fin_Pmt_PaymentAuto WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(typeApprTCF))
            {
                var t = typeApprTCF.Trim().ToUpperInvariant();
                if (!ValidTypeApprTCF.Contains(t))
                    return Err(400, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid",
                        $"Loại duyệt tự động TCF '{typeApprTCF}' không hợp lệ (chỉ nhận ONLINE hoặc OFFLINE).");
                sql += " AND UPPER(TypeApprTCF) = @t";
                prms.Add(("@t", t));
            }
            if (!string.IsNullOrWhiteSpace(dateFrom))
            {
                sql += " AND PaymentEndDate >= @df";
                prms.Add(("@df", dateFrom.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(dateTo))
            {
                var dtTo = dateTo.Trim();
                if (dtTo.Length == 10) dtTo += " 23:59:59";
                sql += " AND PaymentEndDate <= @dt";
                prms.Add(("@dt", dtTo));
            }
            if (!string.IsNullOrWhiteSpace(paymentStatus))
            {
                sql += " AND PaymentStatus = @st";
                prms.Add(("@st", paymentStatus.Trim()));
            }
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(db, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer))
            {
                sql += " AND DealerCode = @dc";
                prms.Add(("@dc", effDealer));
            }
            if (!string.IsNullOrWhiteSpace(statusMapTCF))
            {
                sql += " AND StatusMapTCF = @sm";
                prms.Add(("@sm", statusMapTCF.Trim()));
            }
            sql += " ORDER BY PaymentEndDate DESC, PaymentNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            decimal sumTotal = 0m;
            foreach (var r in items) sumTotal += D(r, "TotalAmount");
            return Results.Ok(new { count = items.Count, totalAmount = sumTotal, items });
        });

        g.MapPost("/pm-approve-auto", async (AppDbContext db, ClaimsPrincipal user, FinPmAutoCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var pmNo = (dto.PaymentNo ?? "").Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var pmType = string.IsNullOrWhiteSpace(dto.PaymentType) ? "TTBL" : dto.PaymentType.Trim().ToUpperInvariant();
            var tcfType = string.IsNullOrWhiteSpace(dto.TypeApprTCF) ? "ONLINE" : dto.TypeApprTCF.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(pmNo))
                return Err(400, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblInvalid", "Số chứng từ thanh toán (PaymentNo) không được để trống.");
            if (string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid", "Mã đại lý (DealerCode) không được để trống.");
            if (!ValidTypeApprTCF.Contains(tcfType))
                return Err(400, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid", "TypeApprTCF chỉ nhận ONLINE hoặc OFFLINE.");
            if ((dto.TotalAmount ?? 0m) <= 0m)
                return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid", "Tổng tiền thanh toán phải lớn hơn 0.");

            var conn = await OpenConnAsync(db);
            var exists = await QuerySingleAsync(conn, "SELECT PaymentNo FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", pmNo));
            if (exists is not null)
                return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid", $"Chứng từ thanh toán '{pmNo}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            var endDate = string.IsNullOrWhiteSpace(dto.PaymentEndDate) ? DateTime.Now.ToString("yyyy-MM-dd") : dto.PaymentEndDate.Trim();
            var mapStatus = string.IsNullOrWhiteSpace(dto.StatusMapTCF) ? "1" : dto.StatusMapTCF.Trim();

            await ExecAsync(conn, @"
                INSERT INTO Fin_Pmt_PaymentAuto
                (PaymentNo, DealerCode, PaymentType, BankCodeSend, BankCodeReceive, BankAccountReceive,
                 TotalAmount, PaymentStatus, StatusMapTCF, TypeApprTCF, AccountingRecordNo, PaymentEndDate,
                 TCF_AutoId, TCF_BSInputNo, TCF_RemarkTranfer, TCF_MaGiaoDich, TCF_ValGhiCo,
                 LogLUDateTime, LogLUBy)
                VALUES (@no, @dc, @pt, @bks, @bkr, @bar, @amt, 'P', @sm, @ttcf, @acc, @ped,
                        @aid, @bs, @rmk, @mgd, @vgc, @now, @by)",
                ("@no", pmNo), ("@dc", dealer), ("@pt", pmType),
                ("@bks", dto.BankCodeSend?.Trim() ?? "TCB"), ("@bkr", dto.BankCodeReceive?.Trim() ?? "VTB"),
                ("@bar", dto.BankAccountReceive?.Trim() ?? "112000188888"),
                ("@amt", dto.TotalAmount ?? 0m), ("@sm", mapStatus), ("@ttcf", tcfType),
                ("@acc", dto.AccountingRecordNo?.Trim() ?? $"KT-{pmNo}"), ("@ped", endDate),
                ("@aid", dto.TCF_AutoId?.Trim() ?? $"AUTO-{pmNo}"), ("@bs", dto.TCF_BSInputNo?.Trim() ?? $"BS-{DateTime.Now:yyyyMMdd}"),
                ("@rmk", dto.TCF_RemarkTranfer?.Trim() ?? $"{dealer} {pmType}"), ("@mgd", dto.TCF_MaGiaoDich?.Trim() ?? $"TXN-{pmNo}"),
                ("@vgc", dto.TCF_ValGhiCo ?? dto.TotalAmount ?? 0m), ("@now", now), ("@by", actor));

            return Results.Created($"/api/fin/pm-approve-auto/{pmNo}",
                await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", pmNo)));
        });

        g.MapPut("/pm-approve-auto/{paymentNo}", async (string paymentNo, AppDbContext db, ClaimsPrincipal user, FinPmAutoPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblNotFound", $"Không tìm thấy chứng từ thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") == "F")
                return Err(400, "ErrHTC.Pmt_Payment_Save_InvalidPaymentStatus", $"Chứng từ '{key}' đã hoàn tất ('F'), không thể chỉnh sửa.");

            if (dto.TypeApprTCF is not null && !ValidTypeApprTCF.Contains(dto.TypeApprTCF.Trim()))
                return Err(400, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid", "TypeApprTCF không hợp lệ.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Pmt_PaymentAuto SET
                    AccountingRecordNo = @acc, PaymentEndDate = @ped, StatusMapTCF = @sm,
                    TypeApprTCF = @ttcf, TCF_RemarkTranfer = @rmk, TCF_MaGiaoDich = @mgd,
                    TCF_ValGhiCo = @vgc, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentNo = @no",
                ("@no", key),
                ("@acc", dto.AccountingRecordNo is not null ? dto.AccountingRecordNo.Trim() : S(cur, "AccountingRecordNo")),
                ("@ped", dto.PaymentEndDate is not null ? dto.PaymentEndDate.Trim() : S(cur, "PaymentEndDate")),
                ("@sm", dto.StatusMapTCF is not null ? dto.StatusMapTCF.Trim() : S(cur, "StatusMapTCF")),
                ("@ttcf", dto.TypeApprTCF is not null ? dto.TypeApprTCF.Trim().ToUpperInvariant() : S(cur, "TypeApprTCF")),
                ("@rmk", dto.TCF_RemarkTranfer is not null ? dto.TCF_RemarkTranfer.Trim() : S(cur, "TCF_RemarkTranfer")),
                ("@mgd", dto.TCF_MaGiaoDich is not null ? dto.TCF_MaGiaoDich.Trim() : S(cur, "TCF_MaGiaoDich")),
                ("@vgc", dto.TCF_ValGhiCo ?? D(cur, "TCF_ValGhiCo")),
                ("@now", now), ("@by", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", key)));
        });

        g.MapDelete("/pm-approve-auto/{paymentNo}", async (string paymentNo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = paymentNo.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblNotFound", $"Không tìm thấy chứng từ thanh toán '{key}'.");
            if (S(cur, "PaymentStatus") != "P")
                return Err(400, "ErrHTC.Pmt_Payment_Save_InvalidPaymentStatus", "Chỉ được xóa chứng từ thanh toán ở trạng thái 'P'.");

            await ExecAsync(conn, "DELETE FROM Fin_Pmt_PaymentAuto WHERE PaymentNo = @no", ("@no", key));
            return Results.Ok(new { deleted = true, paymentNo = key });
        });

        g.MapPost("/pm-approve-auto/run", async (AppDbContext db, ClaimsPrincipal user, FinPmAutoRunDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var apprType = (dto.ApproveType ?? "").Trim().ToUpperInvariant();
            var tcfType = (dto.TypeApprTCF ?? "").Trim().ToUpperInvariant();
            var dateFrom = (dto.DateFrom ?? "").Trim();
            var dateTo = (dto.DateTo ?? "").Trim();

            if (apprType != "A" && apprType != "F")
                return Err(400, "ErrHTC.PaymentPaymentApprove_InvalidFlagUnapprove", "ApproveType chỉ nhận 'A' (Duyệt tự động A) hoặc 'F' (Duyệt tự động F).");
            if (!ValidTypeApprTCF.Contains(tcfType))
                return Err(400, "ErrHTC.OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid", "TypeApprTCF chỉ nhận ONLINE hoặc OFFLINE.");
            if (string.IsNullOrEmpty(dateFrom) || string.IsNullOrEmpty(dateTo))
                return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid", "Ngày tiền về từ (DateFrom) và đến (DateTo) không được trống.");
            if (string.CompareOrdinal(dateFrom, dateTo) > 0)
                return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid", "Ngày tiền về từ không được lớn hơn ngày tiền về đến.");

            var dateToEff = dateTo.Length == 10 ? dateTo + " 23:59:59" : dateTo;
            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var targetCurrentStatus = apprType == "A" ? "P" : "A";
            var filterNos = (dto.PaymentNos ?? new List<string>()).Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var candidates = await QueryRowsTxAsync(conn, tx, @"
                    SELECT * FROM Fin_Pmt_PaymentAuto
                    WHERE PaymentStatus = @st AND StatusMapTCF = '1'
                      AND UPPER(TypeApprTCF) = @ttcf
                      AND PaymentEndDate >= @df AND PaymentEndDate <= @dt",
                    ("@st", targetCurrentStatus), ("@ttcf", tcfType), ("@df", dateFrom), ("@dt", dateToEff));

                var processed = new List<string>();
                foreach (var c in candidates)
                {
                    var no = S(c, "PaymentNo");
                    if (filterNos.Count > 0 && !filterNos.Contains(no)) continue;
                    // Đối soát 5 điều kiện sao kê TCF gốc (BizHTC.TCFIntergration.cs:7805,7847)
                    var tcfMismatch = D(c, "TotalAmount") != D(c, "TCF_ValGhiCo")
                        || I(c, "FlagLoaiGD") != 1
                        || string.IsNullOrWhiteSpace(S(c, "PaymentType"))
                        || string.IsNullOrWhiteSpace(S(c, "DealerCode"))
                        || string.IsNullOrWhiteSpace(S(c, "BankAccountReceive"));
                    if (tcfMismatch)
                    {
                        if (filterNos.Contains(no))
                            return Err(400, "ErrHTC.PaymentPaymentApprove_DataTCFInvalid",
                                $"Chứng từ '{no}' không khớp dữ liệu đối soát TCF (TotalAmount != TCF_ValGhiCo hoặc thiếu thông tin / FlagLoaiGD != 1).");
                        continue;
                    }
                    if (apprType == "F")
                    {
                        if (string.IsNullOrWhiteSpace(S(c, "PaymentEndDate")) || string.IsNullOrWhiteSpace(S(c, "AccountingRecordNo")))
                            continue;
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Pmt_PaymentAuto SET
                                PaymentStatus = 'F', ApprovedFDate = @now, ApprovedFBy = @by,
                                LogLUDateTime = @now, LogLUBy = @by
                            WHERE PaymentNo = @no", ("@now", now), ("@by", actor), ("@no", no));
                    }
                    else
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_Pmt_PaymentAuto SET
                                PaymentStatus = 'A', ApprovedADate = @now, ApprovedABy = @by,
                                LogLUDateTime = @now, LogLUBy = @by
                            WHERE PaymentNo = @no", ("@now", now), ("@by", actor), ("@no", no));
                    }
                    processed.Add(no);
                }

                await tx.CommitAsync();
                db.ChangeTracker.Clear();
                return Results.Ok(new { approveType = apprType, typeApprTCF = tcfType, approvedCount = processed.Count, paymentNos = processed });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 3. FrmNewHTCSpecialInvoice.cs — Tạo Hóa đơn GTGT đặc biệt HTC (FlagInvoice='0')
        //    Bảng gốc: VAT_HTCInvoice + VAT_HTCInvoiceDetail (InvoiceIDType='OTHER')
        // =========================================================================
        g.MapGet("/htc-special-invoices", async (
            AppDbContext db, ClaimsPrincipal user, string? htcInvoiceCode, string? dealerCode, string? status, string? vin) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT m.HTCInvoiceCode, m.HTCInvoiceNo, m.HTCInvoiceDate, m.InvoiceIDCode, m.InvoiceIDType,
                               m.DealerCode, m.BankCode, m.CompanyName, m.TaxCode, m.BuyerName, m.PaymentMethod,
                               m.FlagisHTC, m.VatHTCStatus, m.VAT, m.CONGTIEN_HANG, m.CONGTIEN_THUEGTGT,
                               m.CONGTIEN_TT, m.FlagInvoice, m.SourceInvoiceCode, m.RefNo,
                               m.CreatedDate, m.CreatedBy, m.ApprovedDate, m.ApprovedBy, m.LogLUDateTime, m.LogLUBy
                        FROM Fin_VAT_HTCInvoice m
                        WHERE m.FlagInvoice = '0'";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(db, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) { sql += " AND m.HTCInvoiceCode LIKE @c ESCAPE '\\'"; prms.Add(("@c", LikePattern(htcInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND m.DealerCode = @dc"; prms.Add(("@dc", effDealer)); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND m.VatHTCStatus = @st"; prms.Add(("@st", status.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_VAT_HTCInvoiceDetail d WHERE d.HTCInvoiceCode = m.HTCInvoiceCode AND UPPER(d.VIN) = @vin)";
                prms.Add(("@vin", vin.Trim().ToUpperInvariant()));
            }
            sql += " ORDER BY m.CreatedDate DESC, m.HTCInvoiceCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/htc-special-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var key = code.Trim();
            var master = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c AND FlagInvoice = '0'", ("@c", key));
            if (master is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceCreate_Special", $"Không tìm thấy hóa đơn đặc biệt HTC '{key}'.");
            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c ORDER BY Id ASC",
                new List<(string, object?)> { ("@c", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/htc-special-invoices", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinHtcSpecialInvoiceCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.HTCInvoiceCode?.Trim() is { Length: > 0 and < 5 })
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_InvalidHTCInvoiceCode", "Mã hóa đơn HTC (HTCInvoiceCode) phải có ít nhất 5 ký tự.");
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var invIdType = string.IsNullOrWhiteSpace(dto.InvoiceIDType) ? "OTHER" : dto.InvoiceIDType.Trim().ToUpperInvariant();
            if (invIdType != "OTHER")
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_InvalidInvoiceIDType", $"Hóa đơn đặc biệt chỉ nhận loại ký hiệu 'OTHER' (đang chọn '{invIdType}').");

            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_InvalidDealerCode", "Mã đại lý (DealerCode) không được để trống.");

            var details = dto.Details ?? new List<FinHtcSpecialInvoiceDetailDto>();
            if (details.Count == 0)
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_TableDetailBeBlank", "Danh sách xe chi tiết không được để trống.");

            var seenVins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in details)
            {
                var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin))
                    return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_VINUnMap", "Số VIN trên dòng chi tiết không được để trống.");
                if (!seenVins.Add(vin))
                    return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_DuplicateKeyDetail", $"Có xe trùng số VIN '{vin}' trong danh sách.");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var invCode = string.IsNullOrWhiteSpace(dto.HTCInvoiceCode)
                ? $"HTCS-{DateTime.Now:yyyyMMddHHmmss}"
                : dto.HTCInvoiceCode.Trim().ToUpperInvariant();
            var invIdCode = string.IsNullOrWhiteSpace(dto.InvoiceIDCode) ? "1C26TYY-OTHER" : dto.InvoiceIDCode.Trim();
            var bankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? "DEALER" : dto.BankCode.Trim();
            var flagisHtc = string.IsNullOrWhiteSpace(dto.FlagisHTC) ? "1" : dto.FlagisHTC.Trim();
            if (!ValidFlagisHTC.Contains(flagisHtc))
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidFlagisHTC", "FlagisHTC chỉ nhận '1' (HTC) hoặc '2' (HTCLD).");

            // Mở transaction qua EF để đọc CarVinMasters chung giao dịch với các bảng Fin_*
            await using var efTx = await db.Database.BeginTransactionAsync();
            var tx = efTx.GetDbTransaction();
            try
            {
                var dupCode = await QuerySingleTxAsync(conn, tx, "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", invCode));
                if (dupCode is not null)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_Special_InvalidHTCInvoiceCode", $"Mã hóa đơn '{invCode}' đã tồn tại.");

                var (carErr, prices) = await HtcSpecialInvoiceGuard.CheckAsync(db, conn, tx, t.OrgId, dealer, seenVins);
                if (carErr is not null) return Err(400, carErr.Code, carErr.Message);

                decimal sumHang = 0m, sumThue = 0m, sumTt = 0m;
                var computed = new List<(FinHtcSpecialInvoiceDetailDto Dto, string Vin, decimal VatRate, decimal PriceTt, decimal Thue, decimal DonGia)>();
                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    var vatRate = d.HTCVAT ?? dto.VAT ?? 10m;
                    var priceTt = prices[vin] ?? 0m; // nguồn luôn ghi đè giá gửi lên bằng Car_Car.UnitPriceActual
                    // Công thức gốc FrmNewHTCSpecialInvoice.cs:471-475
                    var thue = Math.Round(priceTt / 100m * vatRate, 0, MidpointRounding.AwayFromZero);
                    var donGia = priceTt - thue;
                    sumHang += donGia;
                    sumThue += thue;
                    sumTt += priceTt;
                    computed.Add((d, vin, vatRate, priceTt, thue, donGia));
                }

                var headerVat = dto.VAT ?? computed[0].VatRate;
                var invDate = string.IsNullOrWhiteSpace(dto.HTCInvoiceDate) ? DateTime.Now.ToString("yyyy-MM-dd") : dto.HTCInvoiceDate.Trim();
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_VAT_HTCInvoice
                    (HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate, InvoiceIDCode, InvoiceIDType,
                     DealerCode, BankCode, CompanyName, TaxCode, BuyerName, PaymentMethod, FlagisHTC,
                     VatHTCStatus, VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                     SourceInvoiceCode, FlagInvoice, CreatedDate, CreatedBy, LogLUDateTime, LogLUBy)
                    VALUES (@c, @no, @dt, @idc, @idt, @dc, @bk, @cn, @txc, @bn, @pm, @fh,
                            'P', @vat, @hang, @thue, @tt, 'INVOICEROOT', '0', @now, @by, @now, @by)",
                    ("@c", invCode), ("@no", dto.HTCInvoiceNo?.Trim() ?? ""), ("@dt", invDate),
                    ("@idc", invIdCode), ("@idt", invIdType), ("@dc", dealer), ("@bk", bankCode),
                    ("@cn", dto.CompanyName?.Trim() ?? $"Đại lý {dealer}"), ("@txc", dto.TaxCode?.Trim() ?? ""),
                    ("@bn", dto.BuyerName?.Trim() ?? ""), ("@pm", string.IsNullOrWhiteSpace(dto.PaymentMethod) ? "CK" : dto.PaymentMethod.Trim()),
                    ("@fh", flagisHtc), ("@vat", headerVat), ("@hang", sumHang), ("@thue", sumThue), ("@tt", sumTt),
                    ("@now", now), ("@by", actor));

                foreach (var item in computed)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_VAT_HTCInvoiceDetail
                        (HTCInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionMonth,
                         CustomsClearanceDate, InvoiceNoFactory, SpecCode, ActualSpec,
                         DonGia, HTCUnitPrice, HTCVAT, TIENTHUEGTGT, ThanhTien, IsDeviceRow,
                         HTCStatusDetail, LogLUDateTime, LogLUBy)
                        VALUES (@c, @vin, @eng, @br, @ct, @pm, @ccd, @inf, @sc, @aspec, @dg, @up, @vat, @thue, @tt, 0,
                                'P', @now, @by)",
                        ("@c", invCode), ("@vin", item.Vin),
                        ("@eng", item.Dto.EngineNo?.Trim() ?? ""),
                        ("@br", item.Dto.BrandName?.Trim() ?? "Ô tô hiệu Hyundai mới 100%"),
                        ("@ct", item.Dto.CarType?.Trim() ?? "Ô tô con"),
                        ("@pm", item.Dto.ProductionMonth?.Trim() ?? ""),
                        ("@ccd", item.Dto.CustomsClearanceDate?.Trim() ?? ""),
                        ("@inf", item.Dto.InvoiceNoFactory?.Trim() ?? ""),
                        ("@sc", item.Dto.SpecCode?.Trim() ?? ""),
                        ("@aspec", item.Dto.ActualSpec?.Trim() ?? item.Dto.SpecCode?.Trim() ?? ""),
                        ("@dg", item.DonGia), ("@up", item.PriceTt), ("@vat", item.VatRate),
                        ("@thue", item.Thue), ("@tt", item.PriceTt),
                        ("@now", now), ("@by", actor));
                }

                await efTx.CommitAsync();
            }
            catch
            {
                await efTx.RollbackAsync();
                throw;
            }
            db.ChangeTracker.Clear();
            return Results.Created($"/api/fin/htc-special-invoices/{invCode}",
                await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", invCode)));
        });

        g.MapPut("/htc-special-invoices/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinHtcSpecialInvoicePatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c AND FlagInvoice = '0'", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceCreate_Special", $"Không tìm thấy hóa đơn đặc biệt HTC '{key}'.");
            if (S(cur, "VatHTCStatus") != "P")
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidDetailHTCStatusDetail", $"Chỉ được sửa hóa đơn ở trạng thái 'P' (hiện tại: '{S(cur, "VatHTCStatus")}').");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_VAT_HTCInvoice SET
                    HTCInvoiceNo = @no, HTCInvoiceDate = @dt, InvoiceIDCode = @idc, InvoiceIDType = @idt,
                    CompanyName = @cn, TaxCode = @txc, BuyerName = @bn, PaymentMethod = @pm, BankCode = @bk,
                    LogLUDateTime = @now, LogLUBy = @by
                WHERE HTCInvoiceCode = @c AND FlagInvoice = '0'",
                ("@c", key),
                ("@no", dto.HTCInvoiceNo is not null ? dto.HTCInvoiceNo.Trim() : S(cur, "HTCInvoiceNo")),
                ("@dt", dto.HTCInvoiceDate is not null ? dto.HTCInvoiceDate.Trim() : S(cur, "HTCInvoiceDate")),
                ("@idc", dto.InvoiceIDCode is not null ? dto.InvoiceIDCode.Trim() : S(cur, "InvoiceIDCode")),
                ("@idt", dto.InvoiceIDType is not null ? dto.InvoiceIDType.Trim().ToUpperInvariant() : S(cur, "InvoiceIDType")),
                ("@cn", dto.CompanyName is not null ? dto.CompanyName.Trim() : S(cur, "CompanyName")),
                ("@txc", dto.TaxCode is not null ? dto.TaxCode.Trim() : S(cur, "TaxCode")),
                ("@bn", dto.BuyerName is not null ? dto.BuyerName.Trim() : S(cur, "BuyerName")),
                ("@pm", dto.PaymentMethod is not null ? dto.PaymentMethod.Trim() : S(cur, "PaymentMethod")),
                ("@bk", dto.BankCode is not null ? dto.BankCode.Trim() : S(cur, "BankCode")),
                ("@now", now), ("@by", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key)));
        });

        g.MapDelete("/htc-special-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c AND FlagInvoice = '0'", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceCreate_Special", $"Không tìm thấy hóa đơn đặc biệt HTC '{key}'.");
            if (S(cur, "VatHTCStatus") != "P")
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidDetailHTCStatusDetail", "Chỉ được xóa hóa đơn đặc biệt ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c", ("@c", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, htcInvoiceCode = key });
        });

        g.MapPost("/htc-special-invoices/{code}/approve", async (string code, AppDbContext db, ClaimsPrincipal user, FinSpecialApproveDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c AND FlagInvoice = '0'", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceCreate_Special", $"Không tìm thấy hóa đơn đặc biệt HTC '{key}'.");

            var reject = dto?.Reject == true;
            var curStatus = S(cur, "VatHTCStatus");
            if (curStatus != "P")
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidDetailHTCStatusDetail", $"Hóa đơn '{key}' đang ở trạng thái '{curStatus}', chỉ xử lý được khi 'P'.");

            var newSt = reject ? "R" : "A";
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET
                        VatHTCStatus = @st, ApprovedDate = @now, ApprovedBy = @by,
                        LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c", ("@st", newSt), ("@now", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoiceDetail SET
                        HTCStatusDetail = @st, ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c", ("@st", newSt), ("@now", now), ("@by", actor), ("@c", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key)));
        });

        // =========================================================================
        // 4. FrmThuHoiHDHTC.cs — Thu hồi Hóa đơn GTGT HTC/HTCLD
        //    Biz gốc: VAT_HTCInvoice_Invoice_Invoice_Deleted (BizHTC.InvoiceHTC_TCG.cs:2220)
        // =========================================================================
        g.MapGet("/thuhoi-hd-htc", async (
            AppDbContext db, string? htcInvoiceCode, string? htcInvoiceNo, string? flagisHTC, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate, InvoiceIDCode, DealerCode,
                               FlagisHTC, VatHTCStatus, CONGTIEN_TT, Adj_DeleteReason, OS_HDDT_InvoiceCode,
                               LogLUDateTime, LogLUBy
                        FROM Fin_VAT_HTCInvoice WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) { sql += " AND HTCInvoiceCode LIKE @c ESCAPE '\\'"; prms.Add(("@c", LikePattern(htcInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(htcInvoiceNo)) { sql += " AND HTCInvoiceNo LIKE @n ESCAPE '\\'"; prms.Add(("@n", LikePattern(htcInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND VatHTCStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY LogLUDateTime DESC, HTCInvoiceCode DESC LIMIT 500";
            var invoices = await QueryRowsAsync(conn, sql, prms);

            var logs = await QueryRowsAsync(conn, @"
                SELECT Id, InvoiceScope, InvoiceCode, InvoiceNo, FlagisHTC, DeleteDTime, DeleteReason,
                       Email, AttachedDelFileName, CreatedDate, CreatedBy
                FROM Fin_VAT_InvoiceRevokeLog WHERE InvoiceScope = 'HTC'
                ORDER BY Id DESC LIMIT 500", new List<(string, object?)>());
            return Results.Ok(new { count = invoices.Count, invoices, logs });
        });

        g.MapPost("/thuhoi-hd-htc", async (AppDbContext db, ClaimsPrincipal user, FinThuHoiHdHtcDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var invCode = (dto.HTCInvoiceCode ?? "").Trim();
            var flagisHtc = (dto.FlagisHTC ?? "").Trim();
            var delDTime = (dto.DeleteDTime ?? "").Trim();
            var delReason = (dto.DeleteReason ?? "").Trim();
            var email = (dto.Email ?? "").Trim();

            if (string.IsNullOrEmpty(invCode))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeInvalid",
                    "Mã hóa đơn HTC (HTCInvoiceCode) không được để trống.");
            if (!ValidFlagisHTC.Contains(flagisHtc))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strFlagisHTCInvalid",
                    "Pháp nhân không hợp lệ (FlagisHTC chỉ nhận '1' hoặc '2').");
            if (string.IsNullOrEmpty(delDTime))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid",
                    "Ngày thu hồi không được để trống.");
            if (string.IsNullOrEmpty(delReason))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid",
                    "Lý do thu hồi không được để trống.");
            if (string.IsNullOrEmpty(email) || !email.Contains('@'))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid",
                    "Email nhận không hợp lệ hoặc đang để trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx,
                    "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c AND FlagisHTC = @fh",
                    ("@c", invCode), ("@fh", flagisHtc));
                if (cur is null)
                    return Err(404, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeNotFound",
                        $"Không tìm thấy hóa đơn HTC '{invCode}' thuộc pháp nhân '{flagisHtc}'.");
                if (S(cur, "VatHTCStatus") == "C" || S(cur, "VatHTCStatus") == "P")
                    return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeInvalid",
                        $"Hóa đơn HTC '{invCode}' đang ở trạng thái '{S(cur, "VatHTCStatus")}', chỉ thu hồi được hóa đơn đã duyệt/phát hành.");

                var adj = await QuerySingleTxAsync(conn, tx, @"
                    SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice
                    WHERE RefNo = @c AND SourceInvoiceCode = 'INVOICEADJ' AND VatHTCStatus <> 'C'", ("@c", invCode));
                if (adj is not null)
                    return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_HTCInvoiceCode_InvoiceadjExist",
                        $"Hóa đơn '{invCode}' đang có hóa đơn điều chỉnh '{S(adj, "HTCInvoiceCode")}' chưa thu hồi/hủy.");

                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET
                        VatHTCStatus = 'C', Adj_DeleteReason = @rsn, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@rsn", delReason), ("@now", now), ("@by", actor), ("@c", invCode));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoiceDetail SET
                        HTCStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", invCode));

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_VAT_InvoiceRevokeLog
                    (InvoiceScope, InvoiceCode, InvoiceNo, FlagisHTC, DeleteDTime, DeleteReason,
                     Email, AttachedDelFileName, AttachedDelFileBase64, CreatedDate, CreatedBy)
                    VALUES ('HTC', @c, @no, @fh, @dt, @rsn, @em, @fn, @b64, @now, @by)",
                    ("@c", invCode), ("@no", S(cur, "HTCInvoiceNo")), ("@fh", flagisHtc),
                    ("@dt", delDTime), ("@rsn", delReason), ("@em", email),
                    ("@fn", dto.AttachedDelFileName?.Trim() ?? ""),
                    ("@b64", dto.AttachedDelFileBase64?.Trim() ?? ""),
                    ("@now", now), ("@by", actor));

                await tx.CommitAsync();
                return Results.Ok(new
                {
                    revoked = true,
                    invoice = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", invCode))
                });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 5. FrmThuHoiHDTCG.cs — Thu hồi Hóa đơn GTGT TCG
        //    Biz gốc: VAT_TCGInvoice_Invoice_Invoice_Deleted (BizHTC.InvoiceHTC_TCG.cs:1398)
        // =========================================================================
        g.MapGet("/thuhoi-hd-tcg", async (
            AppDbContext db, string? tcgInvoiceCode, string? tcgInvoiceNo, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT TCGInvoiceCode, TCGInvoiceNo, TCGInvoiceDate, InvoiceIDCode, DealerCode,
                               FlagisHTC, VatTCGStatus, CONGTIEN_TT, Adj_DeleteReason, OS_HDDT_InvoiceCode,
                               LogLUDateTime, LogLUBy
                        FROM Fin_VAT_TCGInvoice WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(tcgInvoiceCode)) { sql += " AND TCGInvoiceCode LIKE @c ESCAPE '\\'"; prms.Add(("@c", LikePattern(tcgInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(tcgInvoiceNo)) { sql += " AND TCGInvoiceNo LIKE @n ESCAPE '\\'"; prms.Add(("@n", LikePattern(tcgInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND VatTCGStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY LogLUDateTime DESC, TCGInvoiceCode DESC LIMIT 500";
            var invoices = await QueryRowsAsync(conn, sql, prms);

            var logs = await QueryRowsAsync(conn, @"
                SELECT Id, InvoiceScope, InvoiceCode, InvoiceNo, FlagisHTC, DeleteDTime, DeleteReason,
                       Email, AttachedDelFileName, CreatedDate, CreatedBy
                FROM Fin_VAT_InvoiceRevokeLog WHERE InvoiceScope = 'TCG'
                ORDER BY Id DESC LIMIT 500", new List<(string, object?)>());
            return Results.Ok(new { count = invoices.Count, invoices, logs });
        });

        g.MapPost("/thuhoi-hd-tcg", async (AppDbContext db, ClaimsPrincipal user, FinThuHoiHdTcgDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var invCode = (dto.TCGInvoiceCode ?? "").Trim();
            var delDTime = (dto.DeleteDTime ?? "").Trim();
            var delReason = (dto.DeleteReason ?? "").Trim();
            var email = (dto.Email ?? "").Trim();

            if (string.IsNullOrEmpty(invCode))
                return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeInvalid",
                    "Mã hóa đơn TCG (TCGInvoiceCode) không được để trống.");
            if (string.IsNullOrEmpty(delDTime))
                return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid",
                    "Ngày thu hồi không được để trống.");
            if (string.IsNullOrEmpty(delReason))
                return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid",
                    "Lý do thu hồi không được để trống.");
            if (string.IsNullOrEmpty(email) || !email.Contains('@'))
                return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid",
                    "Email nhận không hợp lệ hoặc đang để trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx,
                    "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", invCode));
                if (cur is null)
                    return Err(404, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeNotFound",
                        $"Không tìm thấy hóa đơn TCG '{invCode}'.");
                if (S(cur, "VatTCGStatus") == "C" || S(cur, "VatTCGStatus") == "P")
                    return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeInvalid",
                        $"Hóa đơn TCG '{invCode}' đang ở trạng thái '{S(cur, "VatTCGStatus")}', chỉ thu hồi được hóa đơn đã duyệt/phát hành.");

                var htcLinked = await QuerySingleTxAsync(conn, tx, @"
                    SELECT hd.HTCInvoiceCode, hd.VIN
                    FROM Fin_VAT_TCGInvoiceDetail td
                    INNER JOIN Fin_VAT_HTCInvoiceDetail hd ON UPPER(hd.VIN) = UPPER(td.VIN)
                    WHERE td.TCGInvoiceCode = @c AND hd.HTCStatusDetail IN ('P','A','F')", ("@c", invCode));
                if (htcLinked is not null)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceApprove_ExistHTCInvoice",
                        $"VIN '{S(htcLinked, "VIN")}' đã lên hóa đơn HTC '{S(htcLinked, "HTCInvoiceCode")}' đang hiệu lực, không thể thu hồi TCG.");

                var adj = await QuerySingleTxAsync(conn, tx, @"
                    SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoice
                    WHERE RefNo = @c AND SourceInvoiceCode = 'INVOICEADJ' AND VatTCGStatus <> 'C'", ("@c", invCode));
                if (adj is not null)
                    return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_TCGInvoiceCode_InvoiceadjExist",
                        $"Hóa đơn TCG '{invCode}' đang có hóa đơn điều chỉnh '{S(adj, "TCGInvoiceCode")}' chưa thu hồi/hủy.");

                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoice SET
                        VatTCGStatus = 'C', Adj_DeleteReason = @rsn, LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@rsn", delReason), ("@now", now), ("@by", actor), ("@c", invCode));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoiceDetail SET
                        TCGStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", invCode));

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_VAT_InvoiceRevokeLog
                    (InvoiceScope, InvoiceCode, InvoiceNo, FlagisHTC, DeleteDTime, DeleteReason,
                     Email, AttachedDelFileName, AttachedDelFileBase64, CreatedDate, CreatedBy)
                    VALUES ('TCG', @c, @no, @fh, @dt, @rsn, @em, @fn, @b64, @now, @by)",
                    ("@c", invCode), ("@no", S(cur, "TCGInvoiceNo")), ("@fh", S(cur, "FlagisHTC")),
                    ("@dt", delDTime), ("@rsn", delReason), ("@em", email),
                    ("@fn", dto.AttachedDelFileName?.Trim() ?? ""),
                    ("@b64", dto.AttachedDelFileBase64?.Trim() ?? ""),
                    ("@now", now), ("@by", actor));

                await tx.CommitAsync();
                return Results.Ok(new
                {
                    revoked = true,
                    invoice = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", invCode))
                });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 6 & 7. FrmTaoCVanGiaHan_PhatHanhBL.cs + FrmQLCVanGiaHan_PhatHanhBL.cs
        //        Bảng gốc: Pmt_GrtClaimExt + Pmt_GrtClaimExtDtl (Biz.HTC.PaymentGrtExt.cs)
        // =========================================================================
        g.MapGet("/cvan-giahan-bl/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? bankCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT d.CarID, d.VIN, d.ModelCode, d.SpecCode, d.GuaranteeNo,
                               g.DealerCode, g.BankCode, g.FlagisHTC, d.DateStart AS GrtDateStart,
                               d.DateEnd AS GrtDateEnd, d.DateExpired AS GrtDateExpired,
                               d.GrtValue AS GrtValue, d.GrtValueOrg AS GrtValueOrg, d.GrtDetailStatus
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE d.GrtDetailStatus NOT IN ('R', 'C')";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(db, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND g.DealerCode = @dc"; prms.Add(("@dc", effDealer)); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND g.BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            sql += " ORDER BY d.GuaranteeNo DESC, d.CarID ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/cvan-giahan-bl", async (
            AppDbContext db, ClaimsPrincipal user, string? grtClaimExtNo, string? dealerCode, string? bankCode,
            string? flagisHTC, string? status, string? createdFrom, string? createdTo,
            string? signDateFrom, string? signDateTo, string? guaranteeNo, string? bankGuaranteeNo,
            string? vin, string? dlrCtrNo, string? carId) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT m.GrtClaimExtNo, m.DealerCode, m.BankCode, m.GrtClaimExtType, m.NumberOfGuaranteeExt,
                               m.TotalCarId_NoStart, m.TotalGrtValue, m.FlagisHTC, m.GrtClaimExtStatus,
                               m.SignDateTime, m.SignBy, m.FileSigned, m.EmailSentTo,
                               m.CreatedDateTime, m.CreatedBy, m.CancelDateTime, m.CancelBy,
                               m.Remark, m.LUDateTime, m.LUBy, m.LogLUDateTime, m.LogLUBy
                        FROM Fin_Pmt_GrtClaimExt m
                        LEFT JOIN Fin_Pmt_GrtClaimExtDtl d ON d.GrtClaimExtNo = m.GrtClaimExtNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(db, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(grtClaimExtNo)) { sql += " AND m.GrtClaimExtNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(grtClaimExtNo))); }
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND m.DealerCode = @dc"; prms.Add(("@dc", effDealer)); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND m.BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND m.FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND m.GrtClaimExtStatus = @st"; prms.Add(("@st", status.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(signDateFrom)) { sql += " AND m.SignDateTime >= @sf"; prms.Add(("@sf", signDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(signDateTo)) { sql += " AND m.SignDateTime <= @st2"; prms.Add(("@st2", signDateTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @gn ESCAPE '\\'"; prms.Add(("@gn", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND d.BankGuaranteeNo LIKE @bgn ESCAPE '\\'"; prms.Add(("@bgn", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vn ESCAPE '\\'"; prms.Add(("@vn", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND d.DlrCtrNo LIKE @dc2 ESCAPE '\\'"; prms.Add(("@dc2", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            sql += " ORDER BY m.CreatedDateTime DESC, m.GrtClaimExtNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/cvan-giahan-bl/{no}", async (string no, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.Pmt_GrtClaimExt_CheckDB_GrtClaimExtNoNotFound", $"Không tìm thấy công văn bảo lãnh '{key}'.");
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExtDtl WHERE GrtClaimExtNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/cvan-giahan-bl", async (AppDbContext db, ClaimsPrincipal user, FinGrtClaimExtSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var extNo = (dto.GrtClaimExtNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(extNo) || extNo.Length < 4)
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_Save_InvalidGrtClaimExtNo", "Số công văn (GrtClaimExtNo) không hợp lệ (tối thiểu 4 ký tự).");

            var flagisHtc = (dto.FlagisHTC ?? "1").Trim();
            if (!ValidFlagisHTC.Contains(flagisHtc))
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_InvalidFlagisHTC", "Pháp nhân (FlagisHTC) chỉ nhận '1' (HTC) hoặc '2' (HTCLD).");

            var details = dto.Details ?? new List<FinGrtClaimExtDetailDto>();
            if (details.Count == 0)
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_GrtClaimExtDtlTblNotFound", "Danh sách xe chi tiết công văn không được rỗng.");

            var dealer = (dto.DealerCode ?? "").Trim();
            if (string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_GrtClaimExtDtlInvalid", "Mã đại lý (DealerCode) không được để trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                // Kiểm tra VIN tồn tại trong Fin_Pmt_GuaranteeDetail & khớp FlagisHTC (FrmTaoCVanGiaHan_PhatHanhBL.cs:443-450)
                var grtMetaByVin = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in details)
                {
                    var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                    var grtRow = await QuerySingleTxAsync(conn, tx, @"
                        SELECT d.VIN, d.CarID, d.GuaranteeNo, g.FlagisHTC, g.BankGuaranteeNo, g.GuaranteeType, g.DateOpen,
                               d.DateExpired, d.UnitPriceActual, d.ModelCode, d.SpecCode, d.ColorCode,
                               d.FlagDealerContractDMS40, d.DlrCtrNo, g.BankCode, g.BankCodeMonitor, d.TransportMinutesNo
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE UPPER(d.VIN) = @vin AND d.GrtDetailStatus NOT IN ('R','C')
                        ORDER BY d.Id DESC LIMIT 1", ("@vin", vin));
                    if (grtRow is null)
                        return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_GrtClaimExtDtlInvalid",
                            $"Số VIN '{vin}' chưa có hồ sơ bảo lãnh hiệu lực trong hệ thống.");
                    if (!string.Equals(S(grtRow, "FlagisHTC"), flagisHtc, StringComparison.Ordinal))
                        return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_InvalidFlagisHTC",
                            $"Xe VIN '{vin}' thuộc pháp nhân '{S(grtRow, "FlagisHTC")}', không khớp FlagisHTC '{flagisHtc}'.");
                    grtMetaByVin[vin] = grtRow;
                }

                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", extNo));
                if (cur is not null && S(cur, "GrtClaimExtStatus") != "P")
                    return Err(400, "ErrHTC.Pmt_GrtClaimExt_Save_InvalidGrtClaimExtStatus", $"Công văn '{extNo}' đã xử lý ({S(cur, "GrtClaimExtStatus")}), chỉ sửa được khi trạng thái 'P'.");

                decimal totalGrtVal = 0m;
                foreach (var d in details) totalGrtVal += d.GrtValue ?? 0m;

                var bankCode = (dto.BankCode ?? details.FirstOrDefault()?.BankCode ?? "VCB").Trim();
                var extType = string.IsNullOrWhiteSpace(dto.GrtClaimExtType) ? "GIAHAN" : dto.GrtClaimExtType.Trim().ToUpperInvariant();
                var numExt = dto.NumberOfGuaranteeExt ?? 1;

                if (cur is null)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GrtClaimExt
                        (GrtClaimExtNo, DealerCode, BankCode, GrtClaimExtType, NumberOfGuaranteeExt,
                         TotalCarId_NoStart, TotalGrtValue, FlagisHTC, GrtClaimExtStatus,
                         CreatedDateTime, CreatedBy, Remark, LUDateTime, LUBy, LogLUDateTime, LogLUBy)
                        VALUES (@no, @dc, @bk, @tp, @num, @cnt, @val, @fh, 'P', @now, @by, @rmk, @now, @by, @now, @by)",
                        ("@no", extNo), ("@dc", dealer), ("@bk", bankCode), ("@tp", extType),
                        ("@num", numExt), ("@cnt", details.Count), ("@val", totalGrtVal), ("@fh", flagisHtc),
                        ("@now", now), ("@by", actor), ("@rmk", dto.Remark?.Trim() ?? ""));
                }
                else
                {
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GrtClaimExt SET
                            DealerCode = @dc, BankCode = @bk, GrtClaimExtType = @tp, NumberOfGuaranteeExt = @num,
                            TotalCarId_NoStart = @cnt, TotalGrtValue = @val, FlagisHTC = @fh,
                            Remark = @rmk, LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GrtClaimExtNo = @no",
                        ("@no", extNo), ("@dc", dealer), ("@bk", bankCode), ("@tp", extType),
                        ("@num", numExt), ("@cnt", details.Count), ("@val", totalGrtVal), ("@fh", flagisHtc),
                        ("@rmk", dto.Remark?.Trim() ?? S(cur, "Remark")), ("@now", now), ("@by", actor));
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GrtClaimExtDtl WHERE GrtClaimExtNo = @no", ("@no", extNo));
                }

                foreach (var d in details)
                {
                    var vin = d.VIN?.Trim().ToUpperInvariant() ?? "";
                    grtMetaByVin.TryGetValue(vin, out var grtRow);
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GrtClaimExtDtl
                        (GrtClaimExtNo, CarID, VIN, DealerCode, BankCode, GuaranteeNo, GrtClaimExtType,
                         GrtDateStart, GrtDateEnd, GrtDateExpired, GrtValue, GrtValueOrg,
                         NumberOfGuaranteeExt, GrtClaimExtStatusDtl, Remark,
                         BankGuaranteeNo, GuaranteeType, DateOpen, DateExpired, UnitPriceActual,
                         ModelCode, SpecCode, ColorCode, FlagDealerContractDMS40, DlrCtrNo,
                         DocDeliveryReqDate, GrtBankCode, MonitorBankCode, TransportMinutesNo,
                         LogLUDateTime, LogLUBy)
                        VALUES (@no, @cid, @vin, @dc, @bk, @grt, @tp, @ds, @de, @dx, @gv, @gvo, @num, 'P', @rmk,
                                @bgn, @gtp, @dop, @dexp, @upa, @mc, @sc, @cc, @fd40, @dctr, @ddrd, @gbk, @mbk, @tm, @now, @by)",
                        ("@no", extNo),
                        ("@cid", !string.IsNullOrWhiteSpace(d.CarID) ? d.CarID.Trim() : (grtRow is not null ? S(grtRow, "CarID") : "")),
                        ("@vin", vin),
                        ("@dc", string.IsNullOrWhiteSpace(d.DealerCode) ? dealer : d.DealerCode.Trim()),
                        ("@bk", string.IsNullOrWhiteSpace(d.BankCode) ? bankCode : d.BankCode.Trim()),
                        ("@grt", !string.IsNullOrWhiteSpace(d.GuaranteeNo) ? d.GuaranteeNo.Trim() : (grtRow is not null ? S(grtRow, "GuaranteeNo") : "")),
                        ("@tp", extType),
                        ("@ds", d.GrtDateStart?.Trim() ?? ""), ("@de", d.GrtDateEnd?.Trim() ?? ""),
                        ("@dx", !string.IsNullOrWhiteSpace(d.GrtDateExpired) ? d.GrtDateExpired.Trim() : (grtRow is not null ? S(grtRow, "DateExpired") : "")),
                        ("@gv", d.GrtValue ?? 0m), ("@gvo", d.GrtValueOrg ?? d.GrtValue ?? 0m),
                        ("@num", d.NumberOfGuaranteeExt ?? numExt), ("@rmk", d.Remark?.Trim() ?? ""),
                        ("@bgn", grtRow is not null ? S(grtRow, "BankGuaranteeNo") : ""),
                        ("@gtp", grtRow is not null ? S(grtRow, "GuaranteeType") : ""),
                        ("@dop", grtRow is not null ? S(grtRow, "DateOpen") : ""),
                        ("@dexp", grtRow is not null ? S(grtRow, "DateExpired") : ""),
                        ("@upa", grtRow is not null ? D(grtRow, "UnitPriceActual") : 0m),
                        ("@mc", grtRow is not null ? S(grtRow, "ModelCode") : ""),
                        ("@sc", grtRow is not null ? S(grtRow, "SpecCode") : ""),
                        ("@cc", grtRow is not null ? S(grtRow, "ColorCode") : ""),
                        ("@fd40", grtRow is not null ? S(grtRow, "FlagDealerContractDMS40") : ""),
                        ("@dctr", grtRow is not null ? S(grtRow, "DlrCtrNo") : ""),
                        ("@ddrd", ""),
                        ("@gbk", grtRow is not null ? S(grtRow, "BankCode") : ""),
                        ("@mbk", grtRow is not null ? S(grtRow, "BankCodeMonitor") : ""),
                        ("@tm", grtRow is not null ? S(grtRow, "TransportMinutesNo") : ""),
                        ("@now", now), ("@by", actor));
                }

                await tx.CommitAsync();
                return Results.Created($"/api/fin/cvan-giahan-bl/{extNo}",
                    await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", extNo)));
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPost("/cvan-giahan-bl/gen-auto", async (AppDbContext db, ClaimsPrincipal user, FinGrtClaimExtGenAutoDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var cars = dto.Cars ?? new List<FinGrtClaimExtDetailDto>();
            if (cars.Count == 0)
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblNotFound", "Bảng xe đầu vào để gen tự động công văn không được rỗng.");

            var flagisHtc = (dto.FlagisHTC ?? "1").Trim();
            if (!ValidFlagisHTC.Contains(flagisHtc))
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_InvalidFlagisHTC", "Pháp nhân (FlagisHTC) chỉ nhận '1' hoặc '2'.");

            foreach (var c in cars)
            {
                if (string.IsNullOrWhiteSpace(c.VIN) || string.IsNullOrWhiteSpace(c.DealerCode))
                    return Err(400, "ErrHTC.Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblInvalid", "Mỗi xe đầu vào cần có đủ VIN và DealerCode.");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var extType = string.IsNullOrWhiteSpace(dto.GrtClaimExtType) ? "GIAHAN" : dto.GrtClaimExtType.Trim().ToUpperInvariant();
            var numExt = dto.NumberOfGuaranteeExt ?? 1;
            var groups = cars.GroupBy(c => (Dealer: c.DealerCode!.Trim(), Bank: string.IsNullOrWhiteSpace(c.BankCode) ? "VCB" : c.BankCode!.Trim()));

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var grtAutoByVin = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in cars)
                {
                    var vin = c.VIN!.Trim().ToUpperInvariant();
                    var grtRow = await QuerySingleTxAsync(conn, tx, @"
                        SELECT d.VIN, d.CarID, d.GuaranteeNo, g.FlagisHTC, g.BankGuaranteeNo, g.GuaranteeType, g.DateOpen,
                               d.DateExpired, d.UnitPriceActual, d.ModelCode, d.SpecCode, d.ColorCode,
                               d.FlagDealerContractDMS40, d.DlrCtrNo, g.BankCode, g.BankCodeMonitor, d.TransportMinutesNo
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE UPPER(d.VIN) = @vin AND d.GrtDetailStatus NOT IN ('R','C')
                        ORDER BY d.Id DESC LIMIT 1", ("@vin", vin));
                    if (grtRow is null)
                        return Err(400, "ErrHTC.Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblInvalid",
                            $"Xe VIN '{vin}' không tồn tại trong danh sách xe bảo lãnh hiệu lực.");
                    if (!string.Equals(S(grtRow, "FlagisHTC"), flagisHtc, StringComparison.Ordinal))
                        return Err(400, "ErrHTC.Pmt_GrtClaimExt_SaveX_Input_Pmt_InvalidFlagisHTC",
                            $"Xe VIN '{vin}' thuộc pháp nhân '{S(grtRow, "FlagisHTC")}', không khớp FlagisHTC '{flagisHtc}'.");
                    grtAutoByVin[vin] = grtRow;
                }

                var createdNos = new List<string>();
                var seq = 1;
                foreach (var grp in groups)
                {
                    var extNo = $"GCE-{DateTime.Now:yyyyMMddHHmmss}-{seq++:D2}";
                    decimal totalVal = 0m;
                    foreach (var item in grp) totalVal += item.GrtValue ?? 0m;

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GrtClaimExt
                        (GrtClaimExtNo, DealerCode, BankCode, GrtClaimExtType, NumberOfGuaranteeExt,
                         TotalCarId_NoStart, TotalGrtValue, FlagisHTC, GrtClaimExtStatus,
                         CreatedDateTime, CreatedBy, Remark, LUDateTime, LUBy, LogLUDateTime, LogLUBy)
                        VALUES (@no, @dc, @bk, @tp, @num, @cnt, @val, @fh, 'P', @now, @by, @rmk, @now, @by, @now, @by)",
                        ("@no", extNo), ("@dc", grp.Key.Dealer), ("@bk", grp.Key.Bank), ("@tp", extType),
                        ("@num", numExt), ("@cnt", grp.Count()), ("@val", totalVal), ("@fh", flagisHtc),
                        ("@now", now), ("@by", actor), ("@rmk", dto.Remark?.Trim() ?? "Tạo tự động"));

                    foreach (var d in grp)
                    {
                        var vin = d.VIN!.Trim().ToUpperInvariant();
                        grtAutoByVin.TryGetValue(vin, out var grtRow);
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Pmt_GrtClaimExtDtl
                            (GrtClaimExtNo, CarID, VIN, DealerCode, BankCode, GuaranteeNo, GrtClaimExtType,
                             GrtDateStart, GrtDateEnd, GrtDateExpired, GrtValue, GrtValueOrg,
                             NumberOfGuaranteeExt, GrtClaimExtStatusDtl, Remark,
                             BankGuaranteeNo, GuaranteeType, DateOpen, DateExpired, UnitPriceActual,
                             ModelCode, SpecCode, ColorCode, FlagDealerContractDMS40, DlrCtrNo,
                             DocDeliveryReqDate, GrtBankCode, MonitorBankCode, TransportMinutesNo,
                             LogLUDateTime, LogLUBy)
                            VALUES (@no, @cid, @vin, @dc, @bk, @grt, @tp, @ds, @de, @dx, @gv, @gvo, @num, 'P', @rmk,
                                    @bgn, @gtp, @dop, @dexp, @upa, @mc, @sc, @cc, @fd40, @dctr, @ddrd, @gbk, @mbk, @tm, @now, @by)",
                            ("@no", extNo),
                            ("@cid", !string.IsNullOrWhiteSpace(d.CarID) ? d.CarID.Trim() : (grtRow is not null ? S(grtRow, "CarID") : "")),
                            ("@vin", vin),
                            ("@dc", grp.Key.Dealer), ("@bk", grp.Key.Bank),
                            ("@grt", !string.IsNullOrWhiteSpace(d.GuaranteeNo) ? d.GuaranteeNo.Trim() : (grtRow is not null ? S(grtRow, "GuaranteeNo") : "")),
                            ("@tp", extType), ("@ds", d.GrtDateStart?.Trim() ?? ""), ("@de", d.GrtDateEnd?.Trim() ?? ""),
                            ("@dx", !string.IsNullOrWhiteSpace(d.GrtDateExpired) ? d.GrtDateExpired.Trim() : (grtRow is not null ? S(grtRow, "DateExpired") : "")),
                            ("@gv", d.GrtValue ?? 0m), ("@gvo", d.GrtValueOrg ?? d.GrtValue ?? 0m),
                            ("@num", d.NumberOfGuaranteeExt ?? numExt), ("@rmk", d.Remark?.Trim() ?? ""),
                            ("@bgn", grtRow is not null ? S(grtRow, "BankGuaranteeNo") : ""),
                            ("@gtp", grtRow is not null ? S(grtRow, "GuaranteeType") : ""),
                            ("@dop", grtRow is not null ? S(grtRow, "DateOpen") : ""),
                            ("@dexp", grtRow is not null ? S(grtRow, "DateExpired") : ""),
                            ("@upa", grtRow is not null ? D(grtRow, "UnitPriceActual") : 0m),
                            ("@mc", grtRow is not null ? S(grtRow, "ModelCode") : ""),
                            ("@sc", grtRow is not null ? S(grtRow, "SpecCode") : ""),
                            ("@cc", grtRow is not null ? S(grtRow, "ColorCode") : ""),
                            ("@fd40", grtRow is not null ? S(grtRow, "FlagDealerContractDMS40") : ""),
                            ("@dctr", grtRow is not null ? S(grtRow, "DlrCtrNo") : ""),
                            ("@ddrd", ""),
                            ("@gbk", grtRow is not null ? S(grtRow, "BankCode") : ""),
                            ("@mbk", grtRow is not null ? S(grtRow, "BankCodeMonitor") : ""),
                            ("@tm", grtRow is not null ? S(grtRow, "TransportMinutesNo") : ""),
                            ("@now", now), ("@by", actor));
                    }
                    createdNos.Add(extNo);
                }
                await tx.CommitAsync();
                return Results.Ok(new { generatedCount = createdNos.Count, grtClaimExtNos = createdNos });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPut("/cvan-giahan-bl/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinGrtClaimExtPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_GrtClaimExt_CheckDB_GrtClaimExtNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "GrtClaimExtStatus") != "P")
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_Save_InvalidGrtClaimExtStatus", "Chỉ được cập nhật công văn đang ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Pmt_GrtClaimExt SET
                    BankCode = @bk, NumberOfGuaranteeExt = @num, EmailSentTo = @em, Remark = @rmk,
                    LUDateTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE GrtClaimExtNo = @no",
                ("@no", key),
                ("@bk", dto.BankCode is not null ? dto.BankCode.Trim() : S(cur, "BankCode")),
                ("@num", dto.NumberOfGuaranteeExt ?? I(cur, "NumberOfGuaranteeExt")),
                ("@em", dto.EmailSentTo is not null ? dto.EmailSentTo.Trim() : S(cur, "EmailSentTo")),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key)));
        });

        g.MapPost("/cvan-giahan-bl/{no}/sign-send", async (string no, AppDbContext db, ClaimsPrincipal user, FinGrtClaimExtSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_GrtClaimExt_CheckDB_GrtClaimExtNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "GrtClaimExtStatus") != "P")
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_CheckDB_StatusNotMatched", $"Công văn '{key}' phải ở trạng thái 'P' mới được ký số và gửi email.");

            var actor = GetUser(user);
            var now = NowStr();
            var fileSigned = string.IsNullOrWhiteSpace(dto?.FileSigned) ? $"{key}_signed.pdf" : dto!.FileSigned!.Trim();
            var emailTo = string.IsNullOrWhiteSpace(dto?.EmailSentTo) ? $"bank-{S(cur, "BankCode").ToLowerInvariant()}@partner.vn" : dto!.EmailSentTo!.Trim();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimExt SET
                        GrtClaimExtStatus = 'A', SignDateTime = @now, SignBy = @by,
                        FileSigned = @fs, EmailSentTo = @em,
                        Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimExtNo = @no",
                    ("@now", now), ("@by", actor), ("@fs", fileSigned), ("@em", emailTo),
                    ("@rmk", dto?.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimExtDtl SET GrtClaimExtStatusDtl = 'A' WHERE GrtClaimExtNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key)));
        });

        g.MapPost("/cvan-giahan-bl/{no}/cancel", async (string no, AppDbContext db, ClaimsPrincipal user, FinGrtClaimExtCancelDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_GrtClaimExt_CheckDB_GrtClaimExtNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "GrtClaimExtStatus") != "A")
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_CheckDB_StatusNotMatched", $"Chỉ được hủy công văn đang ở trạng thái 'A' (hiện tại: '{S(cur, "GrtClaimExtStatus")}').");

            var actor = GetUser(user);
            var now = NowStr();
            var rmk = dto?.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark");
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimExt SET
                        GrtClaimExtStatus = 'C', CancelDateTime = @now, CancelBy = @by,
                        Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GrtClaimExtNo = @no", ("@now", now), ("@by", actor), ("@rmk", rmk), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GrtClaimExtDtl SET GrtClaimExtStatusDtl = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE GrtClaimExtNo = @no",
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key)));
        });

        g.MapDelete("/cvan-giahan-bl/{no}", async (string no, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_GrtClaimExt_CheckDB_GrtClaimExtNoNotFound", $"Không tìm thấy công văn '{key}'.");
            if (S(cur, "GrtClaimExtStatus") != "P")
                return Err(400, "ErrHTC.Pmt_GrtClaimExt_CheckDB_StatusNotMatched", "Chỉ được xóa công văn đang ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GrtClaimExtDtl WHERE GrtClaimExtNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_GrtClaimExt WHERE GrtClaimExtNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, grtClaimExtNo = key });
        });

        // =========================================================================
        // 8. FrmQuanLyThanhToanAVN.cs — Quản lý Thanh toán AVN
        //    Bảng gốc: Pmt_PaymentAVN + Pmt_PaymentAVNDetail (DMS40/0.34.Contract.cs)
        // =========================================================================
        g.MapGet("/payment-avn", async (
            AppDbContext db, string? paymentAVNNo, string? pmtMonth, string? paymentAVNStatus,
            string? htvSignStatus, string? tcmsSignStatus, string? createdFrom, string? createdTo, string? vin) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT DISTINCT p.PaymentAVNNo, p.PmtMonth, p.CreateDateTime, p.CreateBy, p.AmountTotal,
                               p.HTVSignDTime, p.HTVSignStatus, p.TCMSSignDTime, p.TCMSSignStatus,
                               p.FilePath, p.PaymentAVNStatus, p.App1DTime, p.App1By, p.App2DTime, p.App2By,
                               p.CancelDTime, p.CancelBy, p.Remark, p.LogLUDateTime, p.LogLUBy
                        FROM Fin_Pmt_PaymentAVN p
                        LEFT JOIN Fin_Pmt_PaymentAVNDetail d ON d.PaymentAVNNo = p.PaymentAVNNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(paymentAVNNo)) { sql += " AND p.PaymentAVNNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(paymentAVNNo))); }
            if (!string.IsNullOrWhiteSpace(pmtMonth)) { sql += " AND p.PmtMonth = @pm"; prms.Add(("@pm", pmtMonth.Trim())); }
            if (!string.IsNullOrWhiteSpace(paymentAVNStatus)) { sql += " AND p.PaymentAVNStatus = @st"; prms.Add(("@st", paymentAVNStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(htvSignStatus)) { sql += " AND p.HTVSignStatus = @hs"; prms.Add(("@hs", htvSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(tcmsSignStatus)) { sql += " AND p.TCMSSignStatus = @ts"; prms.Add(("@ts", tcmsSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND p.CreateDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND p.CreateDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY p.CreateDateTime DESC, p.PaymentAVNNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            decimal total = 0m;
            foreach (var r in items) total += D(r, "AmountTotal");
            return Results.Ok(new { count = items.Count, sumAmountTotal = total, items });
        });

        g.MapGet("/payment-avn/{no}", async (string no, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê thanh toán AVN '{key}'.");
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVNDetail WHERE PaymentAVNNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/payment-avn", async (AppDbContext db, ClaimsPrincipal user, FinPaymentAvnSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var avnNo = string.IsNullOrWhiteSpace(dto.PaymentAVNNo)
                ? $"AVN-{DateTime.Now:yyyyMMddHHmmss}"
                : dto.PaymentAVNNo.Trim().ToUpperInvariant();
            var pmtMonth = (dto.PmtMonth ?? "").Trim();
            if (string.IsNullOrEmpty(pmtMonth))
                return Err(400, "ErrHTC.Pmt_PaymentAVN_Save", "Tháng thanh toán (PmtMonth, ví dụ 2026-12) không được để trống.");

            var details = dto.Details ?? new List<FinPaymentAvnDetailDto>();
            if (details.Count == 0)
                return Err(400, "ErrHTC.Pmt_PaymentAVN_Save_Input_Pmt_PaymentAVNDetailTblNotFound", "Danh sách xe thiết bị AVN không được rỗng.");

            foreach (var d in details)
            {
                if (string.IsNullOrWhiteSpace(d.VIN))
                    return Err(400, "ErrHTC.Pmt_PaymentAVN_Save_InvalidVIN", "Số VIN chi tiết AVN không được để trống.");
                if (string.IsNullOrWhiteSpace(d.AVNCode))
                    return Err(400, "ErrHTC.Pmt_PaymentAVN_Save_InvalidAVNCode", $"Mã thiết bị AVNCode của xe '{d.VIN}' không được để trống.");
                if ((d.UnitPriceAVN ?? 0m) < 0m)
                    return Err(400, "ErrHTC.Pmt_PaymentAVN_Save", $"Đơn giá thiết bị AVN của xe '{d.VIN}' không được âm.");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var dup = await QuerySingleTxAsync(conn, tx, "SELECT PaymentAVNNo FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", avnNo));
                if (dup is not null)
                {
                    await tx.RollbackAsync();
                    return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoExist", $"Bảng kê thanh toán AVN '{avnNo}' đã tồn tại.");
                }

                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    var existVin = await QuerySingleTxAsync(conn, tx, @"
                        SELECT av.PaymentAVNNo
                        FROM Fin_Pmt_PaymentAVNDetail av
                        INNER JOIN Fin_Pmt_PaymentAVN m ON m.PaymentAVNNo = av.PaymentAVNNo
                        WHERE UPPER(av.VIN) = @vin AND m.PaymentAVNStatus <> 'C'",
                        ("@vin", vin));
                    if (existVin is not null)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Pmt_PaymentAVN_Save_InvalidVIN",
                            $"Xe VIN '{vin}' đã thuộc bảng kê thanh toán AVN '{S(existVin, "PaymentAVNNo")}'.");
                    }
                }

                decimal amountTotal = 0m;
                foreach (var d in details) amountTotal += d.UnitPriceAVN ?? 0m;

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Pmt_PaymentAVN
                    (PaymentAVNNo, PmtMonth, CreateDateTime, CreateBy, AmountTotal,
                     HTVSignStatus, TCMSSignStatus, FilePath, PaymentAVNStatus, LogLUDateTime, LogLUBy)
                    VALUES (@no, @pm, @now, @by, @amt, 'P', 'P', @fp, 'P', @now, @by)",
                    ("@no", avnNo), ("@pm", pmtMonth), ("@now", now), ("@by", actor),
                    ("@amt", amountTotal), ("@fp", dto.FilePath?.Trim() ?? ""));

                foreach (var d in details)
                {
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_PaymentAVNDetail
                        (PaymentAVNNo, VIN, CarID, ModelCode, ModelName, SpecCode, SpecDescription,
                         EngineNo, InStorageDate, AVNDate, SerialNo, AVNCode, UnitPriceAVN,
                         PaymentAVNDtlStatus, FlagPmtAVN)
                        VALUES (@no, @vin, @cid, @mc, @mn, @sc, @sd, @eng, @isd, @ad, @sn, @ac, @up, 'P', '0')",
                        ("@no", avnNo), ("@vin", d.VIN!.Trim().ToUpperInvariant()),
                        ("@cid", d.CarID?.Trim() ?? d.VIN!.Trim().ToUpperInvariant()),
                        ("@mc", d.ModelCode?.Trim() ?? ""), ("@mn", d.ModelName?.Trim() ?? ""),
                        ("@sc", d.SpecCode?.Trim() ?? ""), ("@sd", d.SpecDescription?.Trim() ?? ""),
                        ("@eng", d.EngineNo?.Trim() ?? ""), ("@isd", d.InStorageDate?.Trim() ?? ""),
                        ("@ad", d.AVNDate?.Trim() ?? ""), ("@sn", d.SerialNo?.Trim() ?? ""),
                        ("@ac", d.AVNCode!.Trim()), ("@up", d.UnitPriceAVN ?? 0m));
                }

                await tx.CommitAsync();
                return Results.Created($"/api/fin/payment-avn/{avnNo}",
                    await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", avnNo)));
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPut("/payment-avn/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentAvnPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "P")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_Save_InvalidPaymentAVNStatus", "Chỉ sửa được bảng kê AVN đang ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Pmt_PaymentAVN SET
                    PmtMonth = @pm, FilePath = @fp, Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentAVNNo = @no",
                ("@no", key),
                ("@pm", dto.PmtMonth is not null ? dto.PmtMonth.Trim() : S(cur, "PmtMonth")),
                ("@fp", dto.FilePath is not null ? dto.FilePath.Trim() : S(cur, "FilePath")),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapPost("/payment-avn/{no}/approve1", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "P" || S(cur, "HTVSignStatus") != "P" || S(cur, "TCMSSignStatus") != "P")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_StatusNotMatched", "Bảng kê phải ở trạng thái P / chưa ký mới duyệt A1 được.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_PaymentAVN SET
                        PaymentAVNStatus = 'A1', App1DTime = @now, App1By = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentAVNNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_Pmt_PaymentAVNDetail SET PaymentAVNDtlStatus = 'A1' WHERE PaymentAVNNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapPost("/payment-avn/{no}/approve2", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "A1")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_StatusNotMatched", "Bảng kê phải ở trạng thái A1 mới duyệt A2 được.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_PaymentAVN SET
                        PaymentAVNStatus = 'A2', App2DTime = @now, App2By = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentAVNNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_Pmt_PaymentAVNDetail SET PaymentAVNDtlStatus = 'A2' WHERE PaymentAVNNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapPost("/payment-avn/{no}/htv-sign", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentAvnSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "A2")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_StatusNotMatched", "Bảng kê phải ở trạng thái A2 trước khi HTV ký.");
            if (S(cur, "HTVSignStatus") == "A")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_HTVApproveAndSign", "HTV đã ký bảng kê này trước đó.");
            // Thứ tự chuẩn 0.34.Contract.cs: TCMS ký trước (A2, TCMS='A') -> HTV ký sau -> hoàn tất 'F' + FlagPmtAVN='1'
            if (S(cur, "TCMSSignStatus") != "A")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_HTVApproveAndSign", "TCMS phải ký trước khi HTV ký xác nhận hoàn tất bảng kê AVN.");

            var actor = GetUser(user);
            var now = NowStr();
            var fp = string.IsNullOrWhiteSpace(dto?.FilePath) ? (string.IsNullOrWhiteSpace(S(cur, "FilePath")) ? $"{key}_signed.pdf" : S(cur, "FilePath")) : dto!.FilePath!.Trim();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_PaymentAVN SET
                        HTVSignStatus = 'A', HTVSignDTime = @now, PaymentAVNStatus = 'F',
                        FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentAVNNo = @no", ("@now", now), ("@fp", fp), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_Pmt_PaymentAVNDetail SET PaymentAVNDtlStatus = 'F', FlagPmtAVN = '1' WHERE PaymentAVNNo = @no",
                    ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapPost("/payment-avn/{no}/tcms-sign", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentAvnSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "A2")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_StatusNotMatched", "Bảng kê phải đã duyệt A2 trước khi ký TCMS.");
            if (S(cur, "TCMSSignStatus") == "A")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_TCMSApproveAndSign", "TCMS đã ký bảng kê này trước đó.");

            var actor = GetUser(user);
            var now = NowStr();
            var fp = string.IsNullOrWhiteSpace(dto?.FilePath) ? (string.IsNullOrWhiteSpace(S(cur, "FilePath")) ? $"{key}_signed.pdf" : S(cur, "FilePath")) : dto!.FilePath!.Trim();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_PaymentAVN SET
                        TCMSSignStatus = 'A', TCMSSignDTime = @now, PaymentAVNStatus = 'A2',
                        FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentAVNNo = @no", ("@now", now), ("@fp", fp), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_Pmt_PaymentAVNDetail SET PaymentAVNDtlStatus = 'A2' WHERE PaymentAVNNo = @no",
                    ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapPost("/payment-avn/{no}/cancel", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            var st = S(cur, "PaymentAVNStatus");
            if (st != "P" || S(cur, "HTVSignStatus") != "P" || S(cur, "TCMSSignStatus") != "P")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_Cancel", $"Chỉ hủy được bảng kê ở trạng thái P / chưa ký (hiện tại: '{st}').");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_PaymentAVN SET
                        PaymentAVNStatus = 'C', CancelDTime = @now, CancelBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentAVNNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_Pmt_PaymentAVNDetail SET PaymentAVNDtlStatus = 'C' WHERE PaymentAVNNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key)));
        });

        g.MapDelete("/payment-avn/{no}", async (string no, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Pmt_PaymentAVN_CheckDB_PaymentAVNNoNotFound", $"Không tìm thấy bảng kê AVN '{key}'.");
            if (S(cur, "PaymentAVNStatus") != "P")
                return Err(400, "ErrHTC.Pmt_PaymentAVN_CheckDB_StatusNotMatched", "Chỉ xóa được bảng kê AVN ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_PaymentAVNDetail WHERE PaymentAVNNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Pmt_PaymentAVN WHERE PaymentAVNNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, paymentAVNNo = key });
        });

        // =========================================================================
        // 9. FrmPrintRDInvoice.cs — Quản lý & In Hóa đơn Đề nghị Chuộc xe (RD_ReqInvoice)
        //    Biz gốc: RD_ReqInvoice_Get / RD_ReqInvoiceCreate
        // =========================================================================
        g.MapGet("/rd-invoices", async (
            AppDbContext db, string? reqIVNo, string? bankCodeMonitor, string? provinceCode,
            string? dealerCode, string? typeRDReqIv, string? status, string? vin,
            string? createdDateFrom, string? createdDateTo, string? approvedDateFrom, string? approvedDateTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT d.Id, d.ReqIVNo, m.CreatedDate, m.CreatedBy, m.ReqIVStatus, m.ApprovedDate, m.ApprovedBy,
                               d.VIN, d.CarId, d.DealerCode, d.DealerName, d.TypeRDReqIv, d.RDReqIvDtlStatus,
                               d.MortageBankCode, d.BankCodeMonitor, d.GuaranteeNo, d.PGDateExpired,
                               d.HTCInvoiceNo, d.TCGInvoiceNo, d.InvoiceNoFactory, d.CONo, d.CQNo,
                               d.DeclarationNo, d.EngineNo, d.SpecDescription, d.DlrCtrNo,
                               d.TransportMinutesNo, d.ProvinceCode, d.ProvinceName, d.NumberCopy,
                               m.PrintCount, m.LastPrintedAt
                        FROM Fin_RD_ReqInvoiceDtl d
                        INNER JOIN Fin_RD_ReqInvoice m ON m.ReqIVNo = d.ReqIVNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(reqIVNo)) { sql += " AND d.ReqIVNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(reqIVNo))); }
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor)) { sql += " AND d.BankCodeMonitor = @bm"; prms.Add(("@bm", bankCodeMonitor.Trim())); }
            if (!string.IsNullOrWhiteSpace(provinceCode))
            {
                var pc = provinceCode.Trim().ToUpperInvariant();
                if (pc == "OTHER")
                    sql += " AND d.ProvinceCode NOT IN ('4', '8')";
                else
                {
                    sql += " AND d.ProvinceCode = @pc";
                    prms.Add(("@pc", provinceCode.Trim()));
                }
            }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND d.DealerCode = @dc"; prms.Add(("@dc", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(typeRDReqIv)) { sql += " AND UPPER(d.TypeRDReqIv) = @tp"; prms.Add(("@tp", typeRDReqIv.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND d.RDReqIvDtlStatus = @st"; prms.Add(("@st", status.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND UPPER(d.VIN) LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND m.CreatedDate >= @cdf"; prms.Add(("@cdf", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND m.CreatedDate <= @cdt"; prms.Add(("@cdt", createdDateTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(approvedDateFrom)) { sql += " AND m.ApprovedDate >= @adf"; prms.Add(("@adf", approvedDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(approvedDateTo)) { sql += " AND m.ApprovedDate <= @adt"; prms.Add(("@adt", approvedDateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY m.CreatedDate DESC, d.ReqIVNo DESC, d.Id ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/rd-invoices/{reqIVNo}", async (string reqIVNo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị hóa đơn chuộc xe '{key}'.");
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/rd-invoices", async (AppDbContext db, ClaimsPrincipal user, FinRdReqInvoiceCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var reqNo = (dto.ReqIVNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(reqNo) || reqNo.Length < 5)
                return Err(400, "ErrHTC.RD_ReqInvoiceCreate_InvalidReqIVNo", "Số đề nghị hóa đơn chuộc xe (ReqIVNo) không được để trống và phải tối thiểu 5 ký tự.");
            var details = dto.Details ?? new List<FinRdReqInvoiceDtlDto>();
            if (details.Count == 0)
                return Err(400, "ErrHTC.RD_ReqInvoiceCreate_TableDetailBeBlank", "Danh sách xe đề nghị hóa đơn chuộc xe không được để trống.");

            var seenVins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in details)
            {
                var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin))
                    return Err(400, "ErrHTC.RD_ReqInvoiceCreate_CarIdNotFound", "Số VIN chi tiết không được để trống.");
                if (!seenVins.Add(vin))
                    return Err(400, "ErrHTC.RD_ReqInvoiceCreate_DuplicateKeyDetail", $"Trùng số VIN '{vin}' trong đề nghị.");
                var tp = (d.TypeRDReqIv ?? "DEALER").Trim().ToUpperInvariant();
                if (!ValidTypeRDReqIv.Contains(tp))
                    return Err(400, "ErrHTC.RD_ReqInvoiceCreate_InvalidTypeRDReqIv", $"Loại ĐNHS '{tp}' không hợp lệ (DEALER/BANKBL/BANKLC).");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var dup = await QuerySingleTxAsync(conn, tx, "SELECT ReqIVNo FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", reqNo));
                if (dup is not null)
                {
                    await tx.RollbackAsync();
                    return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlFound", $"Số đề nghị '{reqNo}' đã tồn tại.");
                }

                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    var otherVin = await QuerySingleTxAsync(conn, tx,
                        "SELECT ReqIVNo FROM Fin_RD_ReqInvoiceDtl WHERE UPPER(VIN) = @vin AND RDReqIvDtlStatus NOT IN ('R', 'C')",
                        ("@vin", vin));
                    if (otherVin is not null)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.RD_ReqInvoiceCreate_ExistOther",
                            $"Xe VIN '{vin}' đang nằm trong đề nghị hóa đơn chuộc xe khác '{S(otherVin, "ReqIVNo")}'.");
                    }
                }

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_RD_ReqInvoice
                    (ReqIVNo, CreatedDate, CreatedBy, ReqIVStatus, Remark, PrintCount, LogLUDateTime, LogLUBy)
                    VALUES (@no, @now, @by, 'P', @rmk, 0, @now, @by)",
                    ("@no", reqNo), ("@now", now), ("@by", actor), ("@rmk", dto.Remark?.Trim() ?? ""));

                foreach (var d in details)
                {
                    var vin = d.VIN!.Trim().ToUpperInvariant();
                    var tp = (d.TypeRDReqIv ?? "DEALER").Trim().ToUpperInvariant();
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RD_ReqInvoiceDtl
                        (ReqIVNo, VIN, CarId, DealerCode, DealerName, TypeRDReqIv, RDReqIvDtlStatus,
                         MortageBankCode, BankCodeMonitor, GuaranteeNo, PGDateExpired,
                         HTCInvoiceNo, TCGInvoiceNo, InvoiceNoFactory, CONo, CQNo, DeclarationNo,
                         EngineNo, SpecDescription, DlrCtrNo, TransportMinutesNo,
                         ProvinceCode, ProvinceName, NumberCopy, Remark, LogLUDateTime, LogLUBy)
                        VALUES (@no, @vin, @cid, @dc, @dn, @tp, 'P', @mb, @bm, @grt, @dx,
                                @htc, @tcg, @inf, @co, @cq, @dec, @eng, @sd, @dlr, @tm, @pc, @pn, @nc, @rmk, @now, @by)",
                        ("@no", reqNo), ("@vin", vin), ("@cid", d.CarId?.Trim() ?? vin),
                        ("@dc", d.DealerCode?.Trim() ?? ""), ("@dn", d.DealerName?.Trim() ?? ""),
                        ("@tp", tp), ("@mb", d.MortageBankCode?.Trim() ?? ""),
                        ("@bm", d.BankCodeMonitor?.Trim() ?? ""), ("@grt", d.GuaranteeNo?.Trim() ?? ""),
                        ("@dx", d.PGDateExpired?.Trim() ?? ""), ("@htc", d.HTCInvoiceNo?.Trim() ?? ""),
                        ("@tcg", d.TCGInvoiceNo?.Trim() ?? ""), ("@inf", d.InvoiceNoFactory?.Trim() ?? ""),
                        ("@co", d.CONo?.Trim() ?? ""), ("@cq", d.CQNo?.Trim() ?? ""),
                        ("@dec", d.DeclarationNo?.Trim() ?? ""), ("@eng", d.EngineNo?.Trim() ?? ""),
                        ("@sd", d.SpecDescription?.Trim() ?? ""), ("@dlr", d.DlrCtrNo?.Trim() ?? ""),
                        ("@tm", d.TransportMinutesNo?.Trim() ?? ""),
                        ("@pc", string.IsNullOrWhiteSpace(d.ProvinceCode) ? "4" : d.ProvinceCode.Trim()),
                        ("@pn", string.IsNullOrWhiteSpace(d.ProvinceName) ? "Hà Nội" : d.ProvinceName.Trim()),
                        ("@nc", d.NumberCopy ?? 1), ("@rmk", d.Remark?.Trim() ?? ""), ("@now", now), ("@by", actor));
                }

                await tx.CommitAsync();
                return Results.Created($"/api/fin/rd-invoices/{reqNo}",
                    await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", reqNo)));
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPut("/rd-invoices/{reqIVNo}", async (string reqIVNo, AppDbContext db, ClaimsPrincipal user, FinRdReqInvoicePatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị '{key}'.");
            if (S(cur, "ReqIVStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ được sửa đề nghị đang ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_RD_ReqInvoice SET Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by WHERE ReqIVNo = @no",
                ("@no", key),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key)));
        });

        g.MapDelete("/rd-invoices/{reqIVNo}", async (string reqIVNo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị '{key}'.");
            if (S(cur, "ReqIVStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ được xóa đề nghị ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, reqIVNo = key });
        });

        g.MapDelete("/rd-invoices/{reqIVNo}/details/{vin}", async (string reqIVNo, string vin, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var vKey = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị '{key}'.");
            if (S(cur, "ReqIVStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ được xóa chi tiết đề nghị ở trạng thái 'P'.");

            var dtl = await QuerySingleAsync(conn, "SELECT RDReqIvDtlStatus FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no AND UPPER(VIN) = @vin", ("@no", key), ("@vin", vKey));
            if (dtl is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy VIN '{vKey}' trong đề nghị '{key}'.");
            if (S(dtl, "RDReqIvDtlStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", $"Chi tiết VIN '{vKey}' phải ở trạng thái 'P' mới được xóa.");

            await ExecAsync(conn, "DELETE FROM Fin_RD_ReqInvoiceDtl WHERE ReqIVNo = @no AND UPPER(VIN) = @vin", ("@no", key), ("@vin", vKey));
            return Results.Ok(new { deleted = true, reqIVNo = key, vin = vKey });
        });

        g.MapPost("/rd-invoices/{reqIVNo}/approve", async (string reqIVNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị '{key}'.");
            if (S(cur, "ReqIVStatus") != "P")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ duyệt được đề nghị đang ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_RD_ReqInvoice SET ReqIVStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE ReqIVNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_RD_ReqInvoiceDtl SET RDReqIvDtlStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE ReqIVNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key)));
        });

        g.MapPost("/rd-invoices/{reqIVNo}/print", async (string reqIVNo, AppDbContext db, ClaimsPrincipal user, FinRdPrintDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = reqIVNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_RD_ReqInvoiceDtlNotFound", $"Không tìm thấy đề nghị '{key}'.");
            if (S(cur, "ReqIVStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_RD_ReqInvoiceDtl_RDReqIvDtlStatusNotMatched", "Chỉ được in đề nghị hóa đơn chuộc xe đã duyệt ('A').");

            var copies = dto?.NumberCopy ?? 1;
            if (copies < 1) copies = 1;
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_RD_ReqInvoice SET PrintCount = PrintCount + 1, LastPrintedAt = @now, LogLUDateTime = @now, LogLUBy = @by
                    WHERE ReqIVNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_RD_ReqInvoiceDtl SET NumberCopy = @nc, LogLUDateTime = @now, LogLUBy = @by
                    WHERE ReqIVNo = @no", ("@nc", copies), ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
                db.ChangeTracker.Clear();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqInvoice WHERE ReqIVNo = @no", ("@no", key)));
        });

        // =========================================================================
        // 10. FrmRptPenaltyPmtDelay.cs — Tính & Theo dõi Phạt Thanh toán chậm
        //     Bảng gốc: Rpt_PenaltyPmtDelay / Ord_SalesOrder (FlagPmtDelayDone)
        // =========================================================================
        g.MapGet("/penalty-pmt-delay", async (
            AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? soCode, string? flagPmtDelayDone,
            string? apprDateFrom, string? apprDateTo, string? paymentEndDateTo, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT Id, SOCode, DealerCode, FlagisHTC, OSO_ApprovedDate2, OSOD_MinApprovedDate,
                               TotalApprovedQuantity, TotalUnitPriceActual,
                               Max_QtyDateDelayPmtCoc, Max_QtyDateDelayOpenGrm, Max_QtyDateDelayPmtGrm,
                               Max_QtyDateDelay60Pmt, Max_QtyDateDelay100Pmt, Max_QtyDelay40PmtRemain,
                               TotalDatePenalty, MDC_PenaltyPercent, AmountPenaltyTTC, PenalizeActual,
                               FlagEarlyCancel, FlagPmtDelayDone, PaymentEndDateTo, Remark, LogLUDateTime, LogLUBy
                        FROM Fin_Rpt_PenaltyPmtDelay WHERE 1=1";
            var prms = new List<(string, object?)>();
            var effDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(db, user, dealerCode);
            if (!string.IsNullOrWhiteSpace(effDealer)) { sql += " AND DealerCode = @dc"; prms.Add(("@dc", effDealer)); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND SOCode LIKE @so ESCAPE '\\'"; prms.Add(("@so", LikePattern(soCode))); }
            if (!string.IsNullOrWhiteSpace(flagPmtDelayDone)) { sql += " AND FlagPmtDelayDone = @fd"; prms.Add(("@fd", flagPmtDelayDone.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(apprDateFrom)) { sql += " AND OSOD_MinApprovedDate >= @af"; prms.Add(("@af", apprDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(apprDateTo)) { sql += " AND OSOD_MinApprovedDate <= @at"; prms.Add(("@at", apprDateTo.Trim())); }
            if (!string.IsNullOrWhiteSpace(paymentEndDateTo)) { sql += " AND PaymentEndDateTo <= @pet"; prms.Add(("@pet", paymentEndDateTo.Trim())); }
            sql += " ORDER BY OSOD_MinApprovedDate DESC, SOCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);

            decimal totalPenaltyTtc = 0m, totalPenalizeActual = 0m;
            foreach (var r in items)
            {
                totalPenaltyTtc += D(r, "AmountPenaltyTTC");
                totalPenalizeActual += D(r, "PenalizeActual");
            }
            return Results.Ok(new { count = items.Count, totalAmountPenaltyTTC = totalPenaltyTtc, totalPenalizeActual, items });
        });

        g.MapPost("/penalty-pmt-delay", async (AppDbContext db, ClaimsPrincipal user, FinPenaltyPmtDelayCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var soCode = (dto.SOCode ?? "").Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(soCode) || string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.Rpt_PenaltyPmtDelay", "Số đơn hàng (SOCode) và Mã đại lý (DealerCode) không được để trống.");
            if ((dto.TotalUnitPriceActual ?? 0m) < 0m || (dto.MDC_PenaltyPercent ?? 0m) < 0m)
                return Err(400, "ErrHTC.Rpt_PenaltyPmtDelay", "Giá trị đơn hàng và tỷ lệ phạt không được âm.");
            if (dto.PenalizeActual.HasValue && dto.PenalizeActual.Value < 0m)
                return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_InvalidValue", "Số tiền phạt thực tế (PenalizeActual) không được nhỏ hơn 0.");

            var conn = await OpenConnAsync(db);
            var exists = await QuerySingleAsync(conn, "SELECT SOCode FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", soCode));
            if (exists is not null)
                return Err(400, "ErrHTC.Rpt_PenaltyPmtDelay", $"Đơn hàng '{soCode}' đã tồn tại trong bảng phạt thanh toán chậm.");

            var dCoc = dto.Max_QtyDateDelayPmtCoc ?? 0;
            var dOpenGrm = dto.Max_QtyDateDelayOpenGrm ?? 0;
            var dPmtGrm = dto.Max_QtyDateDelayPmtGrm ?? 0;
            var d60 = dto.Max_QtyDateDelay60Pmt ?? 0;
            var d100 = dto.Max_QtyDateDelay100Pmt ?? 0;
            var d40Rem = dto.Max_QtyDelay40PmtRemain ?? 0;
            // Chuẩn RptSQLQuery.cs:28750, 28803: TotalDatePenalty mặc định lấy Max_QtyDateDelay100Pmt, chia 360 ngày/năm
            var totalDays = dto.TotalDatePenalty ?? d100;
            var totalPrice = dto.TotalUnitPriceActual ?? 0m;
            var pct = dto.MDC_PenaltyPercent ?? 12m;
            var amtTtc = dto.AmountPenaltyTTC ?? Math.Round(totalDays * (pct / 100m / 360m) * totalPrice, 2, MidpointRounding.AwayFromZero);
            var penActual = dto.PenalizeActual ?? Math.Round(amtTtc, 0, MidpointRounding.AwayFromZero);
            var flagisHtc = ValidFlagisHTC.Contains((dto.FlagisHTC ?? "").Trim()) ? dto.FlagisHTC!.Trim() : "1";

            var actor = GetUser(user);
            var now = NowStr();
            var apprDate = string.IsNullOrWhiteSpace(dto.OSOD_MinApprovedDate) ? DateTime.Now.ToString("yyyy-MM-dd") : dto.OSOD_MinApprovedDate.Trim();

            await ExecAsync(conn, @"
                INSERT INTO Fin_Rpt_PenaltyPmtDelay
                (SOCode, DealerCode, FlagisHTC, OSO_ApprovedDate2, OSOD_MinApprovedDate, TotalApprovedQuantity,
                 TotalUnitPriceActual, Max_QtyDateDelayPmtCoc, Max_QtyDateDelayOpenGrm, Max_QtyDateDelayPmtGrm,
                 Max_QtyDateDelay60Pmt, Max_QtyDateDelay100Pmt, Max_QtyDelay40PmtRemain,
                 TotalDatePenalty, MDC_PenaltyPercent, AmountPenaltyTTC, PenalizeActual,
                 FlagEarlyCancel, FlagPmtDelayDone, PaymentEndDateTo, Remark, LogLUDateTime, LogLUBy)
                VALUES (@so, @dc, @fh, @ad2, @ad1, @qty, @price, @dcoc, @dog, @dpg, @d60, @d100, @d40,
                        @tdp, @pct, @attc, @pa, @fec, '0', @ped, @rmk, @now, @by)",
                ("@so", soCode), ("@dc", dealer), ("@fh", flagisHtc),
                ("@ad2", dto.OSO_ApprovedDate2?.Trim() ?? apprDate), ("@ad1", apprDate),
                ("@qty", dto.TotalApprovedQuantity ?? 1), ("@price", totalPrice),
                ("@dcoc", dCoc), ("@dog", dOpenGrm), ("@dpg", dPmtGrm), ("@d60", d60), ("@d100", d100), ("@d40", d40Rem),
                ("@tdp", totalDays), ("@pct", pct), ("@attc", amtTtc), ("@pa", penActual),
                ("@fec", string.IsNullOrWhiteSpace(dto.FlagEarlyCancel) ? "0" : dto.FlagEarlyCancel.Trim()),
                ("@ped", dto.PaymentEndDateTo?.Trim() ?? DateTime.Now.ToString("yyyy-MM-dd")),
                ("@rmk", dto.Remark?.Trim() ?? ""), ("@now", now), ("@by", actor));

            return Results.Created($"/api/fin/penalty-pmt-delay/{soCode}",
                await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", soCode)));
        });

        g.MapPut("/penalty-pmt-delay/{soCode}", async (string soCode, AppDbContext db, ClaimsPrincipal user, FinPenaltyPmtDelayPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = soCode.Trim().ToUpperInvariant();
            if (dto.PenalizeActual.HasValue && dto.PenalizeActual.Value < 0m)
                return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_InvalidValue", "Số tiền phạt thực tế (PenalizeActual) không được nhỏ hơn 0.");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key));
            if (cur is null)
                return Err(404, "ErrHTC.Rpt_PenaltyPmtDelay", $"Không tìm thấy bản ghi phạt thanh toán chậm cho đơn '{key}'.");

            var newTotalDays = dto.TotalDatePenalty ?? I(cur, "TotalDatePenalty");
            var newPct = dto.MDC_PenaltyPercent ?? D(cur, "MDC_PenaltyPercent");
            var newPrice = dto.TotalUnitPriceActual ?? D(cur, "TotalUnitPriceActual");
            var newAmtTtc = dto.AmountPenaltyTTC ?? Math.Round(newTotalDays * (newPct / 100m / 360m) * newPrice, 2, MidpointRounding.AwayFromZero);
            var newPenActual = dto.PenalizeActual ?? D(cur, "PenalizeActual");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Rpt_PenaltyPmtDelay SET
                    TotalUnitPriceActual = @price, TotalDatePenalty = @tdp, MDC_PenaltyPercent = @pct,
                    AmountPenaltyTTC = @attc, PenalizeActual = @pa,
                    FlagEarlyCancel = @fec, Remark = @rmk, LogLUDateTime = @now, LogLUBy = @by
                WHERE SOCode = @so",
                ("@so", key), ("@price", newPrice), ("@tdp", newTotalDays), ("@pct", newPct),
                ("@attc", newAmtTtc), ("@pa", newPenActual),
                ("@fec", dto.FlagEarlyCancel is not null ? dto.FlagEarlyCancel.Trim() : S(cur, "FlagEarlyCancel")),
                ("@rmk", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@now", now), ("@by", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key)));
        });

        g.MapPost("/penalty-pmt-delay/{soCode}/mark-done", async (string soCode, AppDbContext db, ClaimsPrincipal user, FinPenaltyMarkDoneDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = soCode.Trim().ToUpperInvariant();
            if (dto?.PenalizeActual is not null && dto.PenalizeActual.Value < 0m)
                return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_InvalidValue", "Số tiền phạt thực tế (PenalizeActual) không được nhỏ hơn 0.");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key));
            if (cur is null)
                return Err(404, "ErrHTC.Rpt_PenaltyPmtDelay", $"Không tìm thấy bản ghi phạt thanh toán chậm cho đơn '{key}'.");

            var doneVal = string.IsNullOrWhiteSpace(dto?.FlagPmtDelayDone) ? "1" : dto!.FlagPmtDelayDone!.Trim();
            if (doneVal != "0" && doneVal != "1")
                return Err(400, "ErrHTC.Rpt_PenaltyPmtDelay", "FlagPmtDelayDone chỉ nhận '0' hoặc '1'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Rpt_PenaltyPmtDelay SET
                    FlagPmtDelayDone = @fd, PenalizeActual = @pa, LogLUDateTime = @now, LogLUBy = @by
                WHERE SOCode = @so",
                ("@fd", doneVal),
                ("@pa", dto?.PenalizeActual ?? D(cur, "PenalizeActual")),
                ("@now", now), ("@by", actor), ("@so", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key)));
        });

        g.MapPost("/penalty-pmt-delay/{soCode}/early-cancel", async (string soCode, AppDbContext db, ClaimsPrincipal user, FinPenaltyMarkDoneDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = soCode.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key));
            if (cur is null)
                return Err(404, "ErrHTC.Rpt_PenaltyPmtDelay", $"Không tìm thấy bản ghi phạt thanh toán chậm cho đơn '{key}'.");

            var val = string.IsNullOrWhiteSpace(dto?.FlagPmtDelayDone) ? "1" : dto!.FlagPmtDelayDone!.Trim();
            if (val != "0" && val != "1")
                return Err(400, "ErrHTC.Rpt_PenaltyPmtDelay", "Giá trị FlagEarlyCancel chỉ nhận '0' hoặc '1'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Rpt_PenaltyPmtDelay SET FlagEarlyCancel = @fec, LogLUDateTime = @now, LogLUBy = @by WHERE SOCode = @so",
                ("@fec", val), ("@now", now), ("@by", actor), ("@so", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", key)));
        });
    }

    // =========================================================================
    // Schema SQLite + Postgres idempotent + Seed dữ liệu chuẩn 2010.HTC
    // =========================================================================
    internal static async Task EnsureSchemaAsync(AppDbContext db)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync();
        try
        {
            if (_schemaReady) return;
            // Đảm bảo toàn bộ bảng dùng chung W1/W2 (Fin_VAT_HTCInvoice*, Fin_VAT_TCGInvoice*, Fin_Pmt_Guarantee*) được tạo chuẩn trước, 0 schema drift
            await FinanceModuleEndpoints.EnsureSchemaAsync(db);

            var isPg = db.Database.IsNpgsql();
            var idCol = isPg ? "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
            var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
            var conn = await OpenConnAsync(db);

            var ddls = new[]
            {
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_PaymentType (
                    PaymentType TEXT PRIMARY KEY,
                    PaymentName TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_PaymentAuto (
                    PaymentNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    PaymentType TEXT NOT NULL DEFAULT 'TTBL',
                    BankCodeSend TEXT NOT NULL DEFAULT '',
                    BankCodeReceive TEXT NOT NULL DEFAULT '',
                    BankAccountReceive TEXT NOT NULL DEFAULT '',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    PaymentStatus TEXT NOT NULL DEFAULT 'P',
                    StatusMapTCF TEXT NOT NULL DEFAULT '1',
                    TypeApprTCF TEXT NOT NULL DEFAULT 'ONLINE',
                    AccountingRecordNo TEXT NOT NULL DEFAULT '',
                    PaymentEndDate TEXT NOT NULL DEFAULT '',
                    TCF_AutoId TEXT NOT NULL DEFAULT '',
                    TCF_BSInputNo TEXT NOT NULL DEFAULT '',
                    TCF_RemarkTranfer TEXT NOT NULL DEFAULT '',
                    TCF_MaGiaoDich TEXT NOT NULL DEFAULT '',
                    TCF_ValGhiCo {numCol} NOT NULL DEFAULT 0,
                    ApprovedADate TEXT NOT NULL DEFAULT '',
                    ApprovedABy TEXT NOT NULL DEFAULT '',
                    ApprovedFDate TEXT NOT NULL DEFAULT '',
                    ApprovedFBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_InvoiceRevokeLog (
                    Id {idCol},
                    InvoiceScope TEXT NOT NULL DEFAULT 'HTC',
                    InvoiceCode TEXT NOT NULL DEFAULT '',
                    InvoiceNo TEXT NOT NULL DEFAULT '',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    DeleteDTime TEXT NOT NULL DEFAULT '',
                    DeleteReason TEXT NOT NULL DEFAULT '',
                    Email TEXT NOT NULL DEFAULT '',
                    AttachedDelFileName TEXT NOT NULL DEFAULT '',
                    AttachedDelFileBase64 TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_GrtClaimExt (
                    GrtClaimExtNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    GrtClaimExtType TEXT NOT NULL DEFAULT 'GIAHAN',
                    NumberOfGuaranteeExt INT NOT NULL DEFAULT 1,
                    TotalCarId_NoStart INT NOT NULL DEFAULT 0,
                    TotalGrtValue {numCol} NOT NULL DEFAULT 0,
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    GrtClaimExtStatus TEXT NOT NULL DEFAULT 'P',
                    SignDateTime TEXT NOT NULL DEFAULT '',
                    SignBy TEXT NOT NULL DEFAULT '',
                    FileSigned TEXT NOT NULL DEFAULT '',
                    EmailSentTo TEXT NOT NULL DEFAULT '',
                    CreatedDateTime TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    CancelDateTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_GrtClaimExtDtl (
                    Id {idCol},
                    GrtClaimExtNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    GrtClaimExtType TEXT NOT NULL DEFAULT 'GIAHAN',
                    GrtDateStart TEXT NOT NULL DEFAULT '',
                    GrtDateEnd TEXT NOT NULL DEFAULT '',
                    GrtDateExpired TEXT NOT NULL DEFAULT '',
                    GrtValue {numCol} NOT NULL DEFAULT 0,
                    GrtValueOrg {numCol} NOT NULL DEFAULT 0,
                    NumberOfGuaranteeExt INT NOT NULL DEFAULT 1,
                    GrtClaimExtStatusDtl TEXT NOT NULL DEFAULT 'P',
                    Remark TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_PaymentAVN (
                    PaymentAVNNo TEXT PRIMARY KEY,
                    PmtMonth TEXT NOT NULL DEFAULT '',
                    CreateDateTime TEXT NOT NULL DEFAULT '',
                    CreateBy TEXT NOT NULL DEFAULT '',
                    AmountTotal {numCol} NOT NULL DEFAULT 0,
                    HTVSignDTime TEXT NOT NULL DEFAULT '',
                    HTVSignStatus TEXT NOT NULL DEFAULT 'P',
                    TCMSSignDTime TEXT NOT NULL DEFAULT '',
                    TCMSSignStatus TEXT NOT NULL DEFAULT 'P',
                    FilePath TEXT NOT NULL DEFAULT '',
                    PaymentAVNStatus TEXT NOT NULL DEFAULT 'P',
                    App1DTime TEXT NOT NULL DEFAULT '',
                    App1By TEXT NOT NULL DEFAULT '',
                    App2DTime TEXT NOT NULL DEFAULT '',
                    App2By TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_PaymentAVNDetail (
                    Id {idCol},
                    PaymentAVNNo TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    ModelName TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    InStorageDate TEXT NOT NULL DEFAULT '',
                    AVNDate TEXT NOT NULL DEFAULT '',
                    SerialNo TEXT NOT NULL DEFAULT '',
                    AVNCode TEXT NOT NULL DEFAULT '',
                    UnitPriceAVN {numCol} NOT NULL DEFAULT 0,
                    PaymentAVNDtlStatus TEXT NOT NULL DEFAULT 'P',
                    FlagPmtAVN TEXT NOT NULL DEFAULT '1'
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RD_ReqInvoice (
                    ReqIVNo TEXT PRIMARY KEY,
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    ReqIVStatus TEXT NOT NULL DEFAULT 'P',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    PrintCount INT NOT NULL DEFAULT 0,
                    LastPrintedAt TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RD_ReqInvoiceDtl (
                    Id {idCol},
                    ReqIVNo TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarId TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DealerName TEXT NOT NULL DEFAULT '',
                    TypeRDReqIv TEXT NOT NULL DEFAULT 'DEALER',
                    RDReqIvDtlStatus TEXT NOT NULL DEFAULT 'P',
                    MortageBankCode TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    PGDateExpired TEXT NOT NULL DEFAULT '',
                    HTCInvoiceNo TEXT NOT NULL DEFAULT '',
                    TCGInvoiceNo TEXT NOT NULL DEFAULT '',
                    InvoiceNoFactory TEXT NOT NULL DEFAULT '',
                    CONo TEXT NOT NULL DEFAULT '',
                    CQNo TEXT NOT NULL DEFAULT '',
                    DeclarationNo TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    TransportMinutesNo TEXT NOT NULL DEFAULT '',
                    ProvinceCode TEXT NOT NULL DEFAULT '4',
                    ProvinceName TEXT NOT NULL DEFAULT 'Hà Nội',
                    NumberCopy INT NOT NULL DEFAULT 1,
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Rpt_PenaltyPmtDelay (
                    Id {idCol},
                    SOCode TEXT NOT NULL DEFAULT '' UNIQUE,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    OSO_ApprovedDate2 TEXT NOT NULL DEFAULT '',
                    OSOD_MinApprovedDate TEXT NOT NULL DEFAULT '',
                    TotalApprovedQuantity INT NOT NULL DEFAULT 1,
                    TotalUnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    Max_QtyDateDelayPmtCoc INT NOT NULL DEFAULT 0,
                    Max_QtyDateDelayOpenGrm INT NOT NULL DEFAULT 0,
                    Max_QtyDateDelayPmtGrm INT NOT NULL DEFAULT 0,
                    Max_QtyDateDelay60Pmt INT NOT NULL DEFAULT 0,
                    Max_QtyDateDelay100Pmt INT NOT NULL DEFAULT 0,
                    Max_QtyDelay40PmtRemain INT NOT NULL DEFAULT 0,
                    TotalDatePenalty INT NOT NULL DEFAULT 0,
                    MDC_PenaltyPercent {numCol} NOT NULL DEFAULT 12,
                    AmountPenaltyTTC {numCol} NOT NULL DEFAULT 0,
                    PenalizeActual {numCol} NOT NULL DEFAULT 0,
                    FlagEarlyCancel TEXT NOT NULL DEFAULT '0',
                    FlagPmtDelayDone TEXT NOT NULL DEFAULT '0',
                    PaymentEndDateTo TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )"
            };

            foreach (var ddl in ddls)
                await ExecAsync(conn, ddl);

            // Idempotent ALTER bổ sung cột thực từ AUDIT FIX QUEUE W3
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_PaymentAuto", "FlagLoaiGD", "INT NOT NULL DEFAULT 1");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GrtClaimExt", "LUDateTime", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GrtClaimExt", "LUBy", "TEXT NOT NULL DEFAULT ''");
            foreach (var col in new[] { "LogLUDateTime", "LogLUBy", "BankGuaranteeNo", "GuaranteeType", "DateOpen", "DateExpired", "ModelCode", "SpecCode", "ColorCode", "FlagDealerContractDMS40", "DlrCtrNo", "DocDeliveryReqDate", "GrtBankCode", "MonitorBankCode", "TransportMinutesNo" })
                await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GrtClaimExtDtl", col, "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GrtClaimExtDtl", "UnitPriceActual", $"{numCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_Rpt_PenaltyPmtDelay", "FlagisHTC", "TEXT NOT NULL DEFAULT '1'");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_PaymentAVN", "Remark", "TEXT NOT NULL DEFAULT ''");

            // Seed idempotent dữ liệu khởi tạo nếu bảng rỗng
            var now = NowStr();
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var ptCount = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Mst_PaymentType");
            if (ptCount is not null && I(ptCount, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Mst_PaymentType (PaymentType, PaymentName, FlagActive, LogLUDateTime, LogLUBy) VALUES
                    ('TTC', 'Thanh toán tiền cọc', '1', @now, 'system'),
                    ('TTBL', 'Thanh toán bảo lãnh', '1', @now, 'system'),
                    ('TTLC', 'Thanh toán thư tín dụng L/C', '1', @now, 'system'),
                    ('TTTM', 'Thanh toán tiền mặt / Chuyển khoản trực tiếp', '1', @now, 'system')", ("@now", now));
            }

            var pmCount = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Pmt_PaymentAuto");
            if (pmCount is not null && I(pmCount, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Pmt_PaymentAuto
                    (PaymentNo, DealerCode, PaymentType, BankCodeSend, BankCodeReceive, BankAccountReceive, TotalAmount, PaymentStatus, StatusMapTCF, TypeApprTCF, AccountingRecordNo, PaymentEndDate, TCF_AutoId, TCF_BSInputNo, TCF_RemarkTranfer, TCF_MaGiaoDich, TCF_ValGhiCo, LogLUDateTime, LogLUBy)
                    VALUES
                    ('PM-AUTO-001', 'VN049', 'TTBL', 'TCB', 'VTB', '112000188888', 580000000, 'P', '1', 'ONLINE', 'KT-2026-001', @dt, 'TCF-1001', 'BS-202612-01', 'VN049 TTBL XE ACCENT', 'TXN-9001', 580000000, @now, 'system'),
                    ('PM-AUTO-002', 'VN015', 'TTC', 'MBB', 'VTB', '112000188888', 210000000, 'A', '1', 'OFFLINE', 'KT-2026-002', @dt, 'TCF-1002', 'BS-202612-02', 'VN015 TTC XE CRETA', 'TXN-9002', 210000000, @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var avnCount = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Pmt_PaymentAVN");
            if (avnCount is not null && I(avnCount, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Pmt_PaymentAVN
                    (PaymentAVNNo, PmtMonth, CreateDateTime, CreateBy, AmountTotal, HTVSignStatus, TCMSSignStatus, PaymentAVNStatus, LogLUDateTime, LogLUBy)
                    VALUES ('AVN-202612-001', '2026-12', @now, 'system', 18500000, 'P', 'P', 'P', @now, 'system')", ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Pmt_PaymentAVNDetail
                    (PaymentAVNNo, VIN, CarID, ModelCode, ModelName, SpecCode, SpecDescription, EngineNo, InStorageDate, AVNDate, SerialNo, AVNCode, UnitPriceAVN, PaymentAVNDtlStatus, FlagPmtAVN)
                    VALUES ('AVN-202612-001', 'RLUB1234567890001', 'CAR-AVN-01', 'ACCENT', 'Hyundai Accent 2026', 'ACC-1.5AT', 'Accent 1.5 AT Đặc biệt', 'G4FM90001', @dt, @dt, 'SN-AVN-001', 'AVN-HC-01', 18500000, 'P', '0')", ("@dt", today));
            }

            var rdCount = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_RD_ReqInvoice");
            if (rdCount is not null && I(rdCount, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_RD_ReqInvoice
                    (ReqIVNo, CreatedDate, CreatedBy, ReqIVStatus, Remark, PrintCount, LogLUDateTime, LogLUBy)
                    VALUES ('RDIV-202612-001', @now, 'system', 'P', 'Đề nghị in hóa đơn chuộc xe mẫu', 0, @now, 'system')", ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_RD_ReqInvoiceDtl
                    (ReqIVNo, VIN, CarId, DealerCode, DealerName, TypeRDReqIv, RDReqIvDtlStatus, MortageBankCode, BankCodeMonitor, GuaranteeNo, PGDateExpired, HTCInvoiceNo, TCGInvoiceNo, InvoiceNoFactory, CONo, CQNo, DeclarationNo, EngineNo, SpecDescription, DlrCtrNo, TransportMinutesNo, ProvinceCode, ProvinceName, NumberCopy, LogLUDateTime, LogLUBy)
                    VALUES ('RDIV-202612-001', 'RLUB1234567890002', 'CAR-RD-01', 'VN049', 'Hyundai Đông Đô', 'BANKBL', 'P', 'VCB', 'TCB', 'GRT-2026-001', @dt, '0000101', '0000201', 'INVF-001', 'CO-001', 'CQ-001', 'TK-001', 'G4FL80001', 'Creta 1.5 Cao cấp', 'DLRCTR-001', 'BBBG-001', '4', 'Hà Nội', 1, @now, 'system')", ("@dt", today), ("@now", now));
            }

            var penCount = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Rpt_PenaltyPmtDelay");
            if (penCount is not null && I(penCount, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Rpt_PenaltyPmtDelay
                    (SOCode, DealerCode, OSO_ApprovedDate2, OSOD_MinApprovedDate, TotalApprovedQuantity, TotalUnitPriceActual, Max_QtyDateDelayPmtCoc, Max_QtyDateDelayOpenGrm, Max_QtyDateDelayPmtGrm, Max_QtyDateDelay60Pmt, Max_QtyDateDelay100Pmt, Max_QtyDelay40PmtRemain, TotalDatePenalty, MDC_PenaltyPercent, AmountPenaltyTTC, PenalizeActual, FlagEarlyCancel, FlagPmtDelayDone, PaymentEndDateTo, Remark, LogLUDateTime, LogLUBy)
                    VALUES ('SO-202612-001', 'VN049', @dt, @dt, 2, 1160000000, 3, 2, 0, 0, 0, 0, 5, 12, 1933333.33, 1933333, '0', '0', @dt, 'Mẫu theo dõi phạt chậm TT', @now, 'system')", ("@dt", today), ("@now", now));
            }

            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    private static async Task EnsureColumnAsync(DbConnection conn, bool isPg, string table, string column, string colDef)
    {
        if (isPg)
        {
            var exists = await QuerySingleAsync(conn,
                "SELECT 1 AS X FROM information_schema.columns WHERE LOWER(table_name) = LOWER(@t) AND LOWER(column_name) = LOWER(@c)",
                ("@t", table), ("@c", column));
            if (exists is null)
                await ExecAsync(conn, $"ALTER TABLE {table} ADD COLUMN {column} {colDef}");
            return;
        }

        var cols = await QueryRowsAsync(conn, $"PRAGMA table_info({table})", new List<(string, object?)>());
        if (!cols.Any(r => string.Equals(S(r, "name"), column, StringComparison.OrdinalIgnoreCase)))
            await ExecAsync(conn, $"ALTER TABLE {table} ADD COLUMN {column} {colDef}");
    }

    private static async Task<DbConnection> OpenConnAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        return conn;
    }

    private static async Task<int> ExecAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<int> ExecTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<Dictionary<string, object?>>> QueryRowsAsync(DbConnection conn, string sql, List<(string Name, object? Value)> prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        var list = new List<Dictionary<string, object?>>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rd.FieldCount; i++)
                row[rd.GetName(i)] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    private static async Task<List<Dictionary<string, object?>>> QueryRowsTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        var list = new List<Dictionary<string, object?>>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rd.FieldCount; i++)
                row[rd.GetName(i)] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    private static async Task<Dictionary<string, object?>?> QuerySingleAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms)
    {
        var list = await QueryRowsAsync(conn, sql, prms.ToList());
        return list.Count > 0 ? list[0] : null;
    }

    private static async Task<Dictionary<string, object?>?> QuerySingleTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        var list = await QueryRowsTxAsync(conn, tx, sql, prms);
        return list.Count > 0 ? list[0] : null;
    }

    private static string S(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";

    private static decimal D(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && decimal.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m;

    private static int I(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var i) ? i : 0;

    private static string GetUser(ClaimsPrincipal user)
        => user.FindFirstValue("sub") ?? user.Identity?.Name ?? "system";

    private static string NowStr() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    private static IResult Err(int status, string errorCode, string message)
        => Results.Json(new { errorCode, error = message }, statusCode: status);
}

// =========================================================================
// DTOs cho 10 màn Finance Wave 3
// =========================================================================
public record FinPaymentTypeItemDto(string? PaymentType, string? PaymentName, string? FlagActive, string? Action = null);
public record FinPaymentTypeSaveBatchDto(string? PaymentType, string? PaymentName, string? FlagActive, string? Action, List<FinPaymentTypeItemDto>? Items);

public record FinPmAutoCreateDto(
    string? PaymentNo, string? DealerCode, string? PaymentType, string? BankCodeSend,
    string? BankCodeReceive, string? BankAccountReceive, decimal? TotalAmount,
    string? StatusMapTCF, string? TypeApprTCF, string? AccountingRecordNo, string? PaymentEndDate,
    string? TCF_AutoId, string? TCF_BSInputNo, string? TCF_RemarkTranfer, string? TCF_MaGiaoDich, decimal? TCF_ValGhiCo);
public record FinPmAutoPatchDto(
    string? AccountingRecordNo, string? PaymentEndDate, string? StatusMapTCF,
    string? TypeApprTCF, string? TCF_RemarkTranfer, string? TCF_MaGiaoDich, decimal? TCF_ValGhiCo = null);
public record FinPmAutoRunDto(string? ApproveType, string? TypeApprTCF, string? DateFrom, string? DateTo, List<string>? PaymentNos);

public record FinHtcSpecialInvoiceDetailDto(
    string? VIN, string? EngineNo, string? BrandName, string? CarType,
    string? ProductionMonth, string? CustomsClearanceDate, string? InvoiceNoFactory,
    string? SpecCode, string? ActualSpec, decimal? HTCUnitPrice, decimal? HTCVAT);
public record FinHtcSpecialInvoiceCreateDto(
    string? HTCInvoiceCode, string? HTCInvoiceNo, string? HTCInvoiceDate,
    string? InvoiceIDCode, string? InvoiceIDType, string? DealerCode, string? BankCode,
    string? CompanyName, string? TaxCode, string? BuyerName, string? PaymentMethod,
    string? FlagisHTC, decimal? VAT, List<FinHtcSpecialInvoiceDetailDto>? Details);
public record FinHtcSpecialInvoicePatchDto(
    string? HTCInvoiceNo, string? HTCInvoiceDate, string? InvoiceIDCode,
    string? CompanyName, string? BuyerName, string? BankCode,
    string? InvoiceIDType = null, string? TaxCode = null, string? PaymentMethod = null);
public record FinSpecialApproveDto(bool? Reject);

public record FinThuHoiHdHtcDto(
    string? HTCInvoiceCode, string? FlagisHTC, string? DeleteDTime,
    string? DeleteReason, string? Email, string? AttachedDelFileName, string? AttachedDelFileBase64);
public record FinThuHoiHdTcgDto(
    string? TCGInvoiceCode, string? DeleteDTime,
    string? DeleteReason, string? Email, string? AttachedDelFileName, string? AttachedDelFileBase64);

public record FinGrtClaimExtDetailDto(
    string? CarID, string? VIN, string? DealerCode, string? BankCode, string? GuaranteeNo,
    string? GrtDateStart, string? GrtDateEnd, string? GrtDateExpired,
    decimal? GrtValue, decimal? GrtValueOrg, int? NumberOfGuaranteeExt, string? Remark);
public record FinGrtClaimExtSaveDto(
    string? GrtClaimExtNo, string? DealerCode, string? BankCode, string? GrtClaimExtType,
    int? NumberOfGuaranteeExt, string? FlagisHTC, string? Remark, List<FinGrtClaimExtDetailDto>? Details);
public record FinGrtClaimExtGenAutoDto(
    string? GrtClaimExtType, int? NumberOfGuaranteeExt, string? FlagisHTC, string? Remark, List<FinGrtClaimExtDetailDto>? Cars);
public record FinGrtClaimExtPatchDto(string? BankCode, int? NumberOfGuaranteeExt, string? EmailSentTo, string? Remark);
public record FinGrtClaimExtCancelDto(string? Remark = null);
public record FinGrtClaimExtSignDto(string? FileSigned, string? EmailSentTo, string? Remark);

public record FinPaymentAvnDetailDto(
    string? VIN, string? CarID, string? ModelCode, string? ModelName,
    string? SpecCode, string? SpecDescription, string? EngineNo,
    string? InStorageDate, string? AVNDate, string? SerialNo, string? AVNCode, decimal? UnitPriceAVN);
public record FinPaymentAvnSaveDto(
    string? PaymentAVNNo, string? PmtMonth, string? FilePath, List<FinPaymentAvnDetailDto>? Details);
public record FinPaymentAvnPatchDto(string? PmtMonth, string? FilePath, string? Remark = null);
public record FinPaymentAvnSignDto(string? FilePath);

public record FinRdReqInvoiceDtlDto(
    string? VIN, string? CarId, string? DealerCode, string? DealerName,
    string? TypeRDReqIv, string? MortageBankCode, string? BankCodeMonitor,
    string? GuaranteeNo, string? PGDateExpired, string? HTCInvoiceNo, string? TCGInvoiceNo,
    string? InvoiceNoFactory, string? CONo, string? CQNo, string? DeclarationNo,
    string? EngineNo, string? SpecDescription, string? DlrCtrNo, string? TransportMinutesNo,
    string? ProvinceCode, string? ProvinceName, int? NumberCopy, string? Remark);
public record FinRdReqInvoiceCreateDto(string? ReqIVNo, string? Remark, List<FinRdReqInvoiceDtlDto>? Details);
public record FinRdReqInvoicePatchDto(string? Remark);
public record FinRdPrintDto(int? NumberCopy);

public record FinPenaltyPmtDelayCreateDto(
    string? SOCode, string? DealerCode, string? OSO_ApprovedDate2, string? OSOD_MinApprovedDate,
    int? TotalApprovedQuantity, decimal? TotalUnitPriceActual,
    int? Max_QtyDateDelayPmtCoc, int? Max_QtyDateDelayOpenGrm, int? Max_QtyDateDelayPmtGrm,
    int? Max_QtyDateDelay60Pmt, int? Max_QtyDateDelay100Pmt, int? Max_QtyDelay40PmtRemain,
    int? TotalDatePenalty, decimal? MDC_PenaltyPercent, decimal? AmountPenaltyTTC,
    decimal? PenalizeActual, string? FlagEarlyCancel, string? PaymentEndDateTo, string? Remark, string? FlagisHTC = null);
public record FinPenaltyPmtDelayPatchDto(
    decimal? TotalUnitPriceActual, int? TotalDatePenalty, decimal? MDC_PenaltyPercent,
    decimal? AmountPenaltyTTC, decimal? PenalizeActual, string? FlagEarlyCancel, string? Remark);
public record FinPenaltyMarkDoneDto(string? FlagPmtDelayDone, decimal? PenalizeActual);
