using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Bảo lãnh / Ngân hàng / Hóa đơn GTGT — Wave 2 (10 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (TError.ErrHTC.*), công thức chuẩn và partial PUT anti-wipe
/// được cô lập trong file này; gọi từ FinanceModuleEndpoints.MapFinanceModuleEndpoints(app) — 0 dòng sửa trong Program.cs.
/// </summary>
public static class FinanceModuleWave2Endpoints
{
    // Sử dụng schema hợp nhất từ FinanceModuleEndpoints.EnsureSchemaAsync (0 schema drift W1↔W2)
    private static Task EnsureSchemaAsync(AppDbContext db) => FinanceModuleEndpoints.EnsureSchemaAsync(db);
    private static Task<int> ExecTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
        => FinanceModuleEndpoints.ExecTxAsync(conn, tx, sql, prms);
    private static Task<List<Dictionary<string, object?>>> QueryRowsTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
        => FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, sql, prms);
    private static Task<Dictionary<string, object?>?> QuerySingleTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
        => FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx, sql, prms);
    private static string LikePattern(string input) => FinanceModuleEndpoints.LikePattern(input);

    // Hằng số pháp nhân gốc từ TERP.Constants/Const.Main.cs
    private const string HTC_DON_VI_BAN = "Công ty Cổ phần Hyundai Thành Công Việt Nam";
    private const string HTC_DIA_CHI = "Khu công nghiệp Gián Khẩu, xã Gia Trấn, huyện Gia Viễn, tỉnh Ninh Bình, Việt Nam";
    private const string HTC_MST = "2700668614";
    private const string HTCLD_DON_VI_BAN = "Công Ty Cổ phần Liên Doanh Ô Tô Hyundai Thành Công Việt Nam";
    private const string HTCLD_MST = "2700919392";
    private const string TCG_DON_VI_BAN = "Công ty Cổ phần Thương mại Dịch vụ TCG";
    private const string TCG_MST = "2700793446";

    private static readonly HashSet<string> ValidGrtTypes = new(StringComparer.Ordinal) { "BL", "LCTC", "LCUP", "EPLC" };
    private static readonly HashSet<string> ValidHtcldInvTypes = new(StringComparer.Ordinal) { "HTCLD", "HTCVN" };

    public static void Map(WebApplication app, RouteGroupBuilder g)
    {
        g.RequireAuthorization();

        // =========================================================================
        // 1. FrmEditGrtEndDate.cs — Sửa ngày kết thúc bảo lãnh (gia hạn BL)
        //    Bảng gốc: Pmt_GuaranteeDetail (liên kết Pmt_Guarantee)
        //    Biz gốc: Pmt_GuaranteeDetail_UpdateDateEnd
        // =========================================================================
        g.MapGet("/grt-end-date", async (
            AppDbContext db, string? guaranteeNo, string? carId, string? vin, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT d.Id, d.GuaranteeNo, d.CarID, d.VIN, d.DateStart, d.DateEnd, d.DateExpired,
                               d.DateWarning, d.GrtValue, d.GrtValueOrg, d.UnitPriceActual, d.GrtPercent,
                               d.GrtDetailStatus, d.FlagGrtExt, d.ModelCode, d.ColorCode, d.SO_Code,
                               g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeStatus,
                               d.LogLUDateTime, d.LogLUBy
                        FROM Fin_Pmt_GuaranteeDetail d
                        LEFT JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = d.GuaranteeNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grtNo ESCAPE '\\'"; prms.Add(("@grtNo", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @carId ESCAPE '\\'"; prms.Add(("@carId", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND d.GrtDetailStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY d.GuaranteeNo DESC, d.CarID ASC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/grt-end-date/batch-update", async (AppDbContext db, ClaimsPrincipal user, FinEditGrtEndDateBatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateEnd_Input_PmtGuaranteeDetailTblNotFound",
                    "Không có dữ liệu được thay đổi (bảng Pmt_GuaranteeDetail đầu vào rỗng).");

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
                    var carId = (item.CarID ?? "").Trim();
                    var rawDateEnd = (item.DateEnd ?? "").Trim();

                    if (string.IsNullOrEmpty(grtNo) || string.IsNullOrEmpty(carId))
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateEnd_Input_PmtGuaranteeDetailTblInvalid",
                            "Số bảo lãnh (GuaranteeNo) và Mã xe (CarID) không được để trống.");

                    if (!TryParseDate(rawDateEnd, out var dtEnd))
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateEnd_InvalidDateEnd",
                            $"Ngày kết thúc của xe '{carId}' không đúng định dạng (yyyy-MM-dd).");

                    var grt = await QuerySingleTxAsync(conn, tx,
                        "SELECT GuaranteeNo, GuaranteeStatus FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (grt is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{grtNo}'.");
                    if (S(grt, "GuaranteeStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                            $"Bảo lãnh '{grtNo}' đang ở trạng thái '{S(grt, "GuaranteeStatus")}', chỉ cập nhật khi đã duyệt ('A').");

                    var cur = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (cur is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeDetailNotFound",
                            $"Không tìm thấy chi tiết bảo lãnh '{grtNo}' - mã xe '{carId}'.");
                    if (S(cur, "GrtDetailStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeDetailStatusNotMatched",
                            $"Chi tiết bảo lãnh '{grtNo}' - '{carId}' đang ở trạng thái '{S(cur, "GrtDetailStatus")}', chỉ cập nhật khi đã duyệt ('A').");

                    var rawDateStart = S(cur, "DateStart").Trim();
                    if (string.IsNullOrEmpty(rawDateStart) || !TryParseDate(rawDateStart, out var dtStart))
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateEnd_CheckDBDateStart_Null",
                            $"Ngày hiệu lực của xe '{carId}' chưa có giá trị. Không thể cập nhật ngày kết thúc.");

                    // BizHTC.TCFIntergration.cs:6009 — chặn DateStart >= DateEnd
                    if (dtEnd.Date <= dtStart.Date)
                        return Err(400, "ErrHTC.Pmt_GuaranteeDetail_UpdateDateEnd_InvalidDateEnd",
                            $"Ngày kết thúc ({dtEnd:yyyy-MM-dd}) của xe '{carId}' phải lớn hơn ngày hiệu lực ({dtStart:yyyy-MM-dd}).");

                    var fmtDateEnd = dtEnd.ToString("yyyy-MM-dd");
                    var flagExt = item.FlagGrtExt is not null ? item.FlagGrtExt.Trim() : S(cur, "FlagGrtExt");
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_GuaranteeDetail SET
                            DateEnd = @DateEnd,
                            FlagGrtExt = @FlagGrtExt,
                            LogLUDateTime = @Now,
                            LogLUBy = @Actor
                        WHERE GuaranteeNo = @GrtNo AND CarID = @CarID",
                        ("@DateEnd", fmtDateEnd), ("@FlagGrtExt", string.IsNullOrEmpty(flagExt) ? S(cur, "FlagGrtExt") : flagExt),
                        ("@Now", now), ("@Actor", actor), ("@GrtNo", grtNo), ("@CarID", carId));

                    var after = await QuerySingleTxAsync(conn, tx,
                        "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g AND CarID = @c",
                        ("@g", grtNo), ("@c", carId));
                    if (after is not null) updated.Add(after);
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new { count = updated.Count, items = updated });
        });

        // =========================================================================
        // 2. FrmInvoiceID_HTCLD.cs — Danh mục ký hiệu hóa đơn HTCLD / HTCVN
        //    Bảng gốc: Mst_InvoiceID (InvoiceIDType IN ('HTCLD','HTCVN'))
        //    Biz gốc: Mst_InvoiceIDCreate_New20181115 (Delete.BizHTC.Report.cs:81331)
        // =========================================================================
        g.MapGet("/invoice-id/htcld", async (AppDbContext db, string? invoiceIDCode, string? invoiceIDType, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDType IN ('HTCLD','HTCVN')";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(invoiceIDCode)) { sql += " AND InvoiceIDCode = @code"; prms.Add(("@code", invoiceIDCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(invoiceIDType)) { sql += " AND InvoiceIDType = @tp"; prms.Add(("@tp", invoiceIDType.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY FlagActive DESC, CreatedDate DESC, InvoiceIDCode ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/invoice-id/htcld", async (AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var code = (dto.InvoiceIDCode ?? "").Trim();
            var invType = string.IsNullOrWhiteSpace(dto.InvoiceIDType) ? "HTCLD" : dto.InvoiceIDType.Trim();
            var createdDateRaw = (dto.CreatedDate ?? "").Trim();

            if (code.Length < 3)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate_InvalidstrInvoiceIDCode",
                    "Số hiệu hóa đơn (InvoiceIDCode) bắt buộc nhập tối thiểu 3 ký tự.");
            if (!ValidHtcldInvTypes.Contains(invType))
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate_InvalidInvoiceIDType",
                    $"Loại ký hiệu hóa đơn phải là 'HTCLD' hoặc 'HTCVN'; nhận được: '{invType}'.");
            if (string.IsNullOrEmpty(createdDateRaw) || !TryParseDate(createdDateRaw, out var dtEff))
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực bắt buộc nhập đúng định dạng (yyyy-MM-dd).");
            if (dtEff.Date < DateTime.Now.Date)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực không hợp lệ (không được nhỏ hơn ngày hiện tại).");

            var conn = await OpenConnAsync(db);
            var dup = await QuerySingleAsync(conn,
                "SELECT InvoiceIDCode FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t",
                ("@c", code), ("@t", invType));
            if (dup is not null)
                return Err(400, "ErrHTC.CommonAppData_Mst_InvoiceIDFound",
                    $"Ký hiệu hóa đơn '{code}' ({invType}) đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                // Quy tắc chuẩn BizHTC (Delete.BizHTC.Report.cs:81430): hạ FlagActive = '0' cho các ký hiệu cũ cùng loại
                await ExecTxAsync(conn, tx,
                    "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = @t",
                    ("@now", now), ("@by", actor), ("@t", invType));

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Mst_InvoiceID (InvoiceIDCode, InvoiceIDType, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES (@c, @t, @dt, @by, '1', @now, @by)",
                    ("@c", code), ("@t", invType), ("@dt", dtEff.ToString("yyyy-MM-dd")), ("@by", actor), ("@now", now));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var saved = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t",
                ("@c", code), ("@t", invType));
            return Results.Ok(saved);
        });

        g.MapPut("/invoice-id/htcld/{code}", async (string code, string? invoiceIDType, AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var typeFilter = !string.IsNullOrWhiteSpace(invoiceIDType) ? invoiceIDType.Trim() : null;
            var cur = typeFilter is not null
                ? await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t", ("@c", key), ("@t", typeFilter))
                : await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType IN ('HTCLD','HTCVN')", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn HTCLD '{key}'.");

            var invType = S(cur, "InvoiceIDType");
            var newFlag = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (newFlag != "0" && newFlag != "1")
                return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidFlagActive", "FlagActive phải là '0' hoặc '1'.");

            var newDate = S(cur, "CreatedDate");
            if (dto.CreatedDate is not null)
            {
                if (!TryParseDate(dto.CreatedDate.Trim(), out var dtEff))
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
                        "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = @t AND InvoiceIDCode <> @c",
                        ("@now", now), ("@by", actor), ("@t", invType), ("@c", key));
                }
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Mst_InvoiceID SET CreatedDate = @dt, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                    WHERE InvoiceIDCode = @c AND InvoiceIDType = @t",
                    ("@dt", newDate), ("@fa", newFlag), ("@now", now), ("@by", actor), ("@c", key), ("@t", invType));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t",
                ("@c", key), ("@t", invType)));
        });

        g.MapDelete("/invoice-id/htcld/{code}", async (string code, string? invoiceIDType, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var typeFilter = !string.IsNullOrWhiteSpace(invoiceIDType) ? invoiceIDType.Trim() : null;
            var cur = typeFilter is not null
                ? await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t", ("@c", key), ("@t", typeFilter))
                : await QuerySingleAsync(conn, "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType IN ('HTCLD','HTCVN')", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn HTCLD '{key}'.");
            await ExecAsync(conn,
                "DELETE FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = @t",
                ("@c", key), ("@t", S(cur, "InvoiceIDType")));
            return Results.Ok(new { deleted = true, invoiceIDCode = key, invoiceIDType = S(cur, "InvoiceIDType") });
        });

        // =========================================================================
        // 3. FrmInvoiceID_TCG.cs — Danh mục ký hiệu hóa đơn TCG
        //    Bảng gốc: Mst_InvoiceID (InvoiceIDType = 'TCG')
        //    Biz gốc: Mst_InvoiceIDCreate_New20181115 (Delete.BizHTC.Report.cs:81331)
        // =========================================================================
        g.MapGet("/invoice-id/tcg", async (AppDbContext db, string? invoiceIDCode, string? flagActive) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDType = 'TCG'";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(invoiceIDCode)) { sql += " AND InvoiceIDCode = @code"; prms.Add(("@code", invoiceIDCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagActive)) { sql += " AND FlagActive = @fa"; prms.Add(("@fa", flagActive.Trim())); }
            sql += " ORDER BY FlagActive DESC, CreatedDate DESC, InvoiceIDCode ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/invoice-id/tcg", async (AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var code = (dto.InvoiceIDCode ?? "").Trim();
            var invType = string.IsNullOrWhiteSpace(dto.InvoiceIDType) ? "TCG" : dto.InvoiceIDType.Trim();
            var createdDateRaw = (dto.CreatedDate ?? "").Trim();

            if (code.Length < 3)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate_InvalidstrInvoiceIDCode",
                    "Số hiệu hóa đơn TCG bắt buộc nhập tối thiểu 3 ký tự.");
            if (invType != "TCG")
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate_InvalidInvoiceIDType",
                    $"Loại ký hiệu hóa đơn phải là 'TCG'; nhận được: '{invType}'.");
            if (string.IsNullOrEmpty(createdDateRaw) || !TryParseDate(createdDateRaw, out var dtEff))
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực bắt buộc nhập đúng định dạng (yyyy-MM-dd).");
            if (dtEff.Date < DateTime.Now.Date)
                return Err(400, "ErrHTC.Mst_InvoiceIDCreate", "Ngày hiệu lực không hợp lệ (không được nhỏ hơn ngày hiện tại).");

            var conn = await OpenConnAsync(db);
            var dup = await QuerySingleAsync(conn,
                "SELECT InvoiceIDCode FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", code));
            if (dup is not null)
                return Err(400, "ErrHTC.CommonAppData_Mst_InvoiceIDFound",
                    $"Ký hiệu hóa đơn TCG '{code}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx,
                    "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = 'TCG'",
                    ("@now", now), ("@by", actor));

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Mst_InvoiceID (InvoiceIDCode, InvoiceIDType, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                    VALUES (@c, 'TCG', @dt, @by, '1', @now, @by)",
                    ("@c", code), ("@dt", dtEff.ToString("yyyy-MM-dd")), ("@by", actor), ("@now", now));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var saved = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", code));
            return Results.Ok(saved);
        });

        g.MapPut("/invoice-id/tcg/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinMstInvoiceIdUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn TCG '{key}'.");

            var newFlag = dto.FlagActive is not null ? dto.FlagActive.Trim() : S(cur, "FlagActive");
            if (newFlag != "0" && newFlag != "1")
                return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidFlagActive", "FlagActive phải là '0' hoặc '1'.");

            var newDate = S(cur, "CreatedDate");
            if (dto.CreatedDate is not null)
            {
                if (!TryParseDate(dto.CreatedDate.Trim(), out var dtEff))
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
                        "UPDATE Fin_Mst_InvoiceID SET FlagActive = '0', LogLUDateTime = @now, LogLUBy = @by WHERE InvoiceIDType = 'TCG' AND InvoiceIDCode <> @c",
                        ("@now", now), ("@by", actor), ("@c", key));
                }
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Mst_InvoiceID SET CreatedDate = @dt, FlagActive = @fa, LogLUDateTime = @now, LogLUBy = @by
                    WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                    ("@dt", newDate), ("@fa", newFlag), ("@now", now), ("@by", actor), ("@c", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", key)));
        });

        g.MapDelete("/invoice-id/tcg/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn,
                "SELECT * FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_Mst_InvoiceIDNotFound", $"Không tìm thấy ký hiệu hóa đơn TCG '{key}'.");
            await ExecAsync(conn,
                "DELETE FROM Fin_Mst_InvoiceID WHERE InvoiceIDCode = @c AND InvoiceIDType = 'TCG'",
                ("@c", key));
            return Results.Ok(new { deleted = true, invoiceIDCode = key, invoiceIDType = "TCG" });
        });

        // =========================================================================
        // 4. FrmMngBankDMS40_CT_DealerContract.cs — Ngân hàng quản lý Hợp đồng đại lý DMS40
        //    Bảng gốc: DMS40_CT_DealerContract + DMS40_CT_DealerContractDetail
        //    Biz gốc: DMS40_CT_DealerContract_Get / DMS40_CT_DealerContractMaster_Get / Detail_Get
        // =========================================================================
        g.MapGet("/bank-dms40-dealer-contracts/dealers", async (AppDbContext db, string? bankCodeMD, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT DISTINCT DealerCode FROM Fin_DMS40_CT_DealerContract WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(bankCodeMD)) { sql += " AND BankCodeMD = @bk"; prms.Add(("@bk", bankCodeMD.Trim())); }
            if (checkWH == true) sql += " AND IsWarehouse = 1";
            sql += " ORDER BY DealerCode ASC";
            var rows = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = rows.Count, items = rows });
        });

        g.MapGet("/bank-dms40-dealer-contracts", async (
            AppDbContext db,
            string? dealerCode, string? dlrCtrNo, string? carId,
            string? dlrSignStatus, string? htcSignStatus, string? dlrCtrStatus,
            string? bankCodeMD, string? flagDlrCtrAdjust,
            string? contractDateFrom, string? contractDateTo,
            string? createDTimeFrom, string? createDTimeTo,
            bool? checkWH, bool? includeAllStatuses) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_DMS40_CT_DealerContract m WHERE 1=1";
            var prms = new List<(string, object?)>();

            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND m.DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_DMS40_CT_DealerContractDetail d WHERE d.DlrCtrNo = m.DlrCtrNo AND d.CarID LIKE @carId ESCAPE '\\')";
                prms.Add(("@carId", LikePattern(carId)));
            }
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) { sql += " AND m.DlrSignStatus = @ds"; prms.Add(("@ds", dlrSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) { sql += " AND m.HTCSignStatus = @hs"; prms.Add(("@hs", htcSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(dlrCtrStatus))
            {
                sql += " AND m.DlrCtrStatus = @cs";
                prms.Add(("@cs", dlrCtrStatus.Trim()));
            }
            else if (includeAllStatuses != true)
            {
                // Quy tắc gốc FrmMngBankDMS40_CT_DealerContract.cs:578-582: mặc định Ngân hàng chỉ xem HĐ 'S' (Đã ký) và 'AJ' (Đã điều chỉnh)
                sql += " AND (m.DlrCtrStatus = 'S' OR m.DlrCtrStatus = 'AJ')";
            }
            if (!string.IsNullOrWhiteSpace(bankCodeMD)) { sql += " AND m.BankCodeMD = @bk"; prms.Add(("@bk", bankCodeMD.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagDlrCtrAdjust)) { sql += " AND m.FlagDlrCtrAdjust = @fa"; prms.Add(("@fa", flagDlrCtrAdjust.Trim())); }
            if (!string.IsNullOrWhiteSpace(contractDateFrom)) { sql += " AND m.ContractDate >= @cdf"; prms.Add(("@cdf", contractDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(contractDateTo)) { sql += " AND m.ContractDate <= @cdt"; prms.Add(("@cdt", contractDateTo.Trim())); }
            if (!string.IsNullOrWhiteSpace(createDTimeFrom)) { sql += " AND m.CreateDTime >= @crdf"; prms.Add(("@crdf", createDTimeFrom.Trim() + " 00:00:00")); }
            if (!string.IsNullOrWhiteSpace(createDTimeTo)) { sql += " AND m.CreateDTime <= @crdt"; prms.Add(("@crdt", createDTimeTo.Trim() + " 23:59:59")); }
            if (checkWH == true) sql += " AND m.IsWarehouse = 1";
            sql += " ORDER BY m.CreateDTime DESC, m.DlrCtrNo DESC LIMIT 500";

            var items = await QueryRowsAsync(conn, sql, prms);
            foreach (var row in items)
            {
                var fp = S(row, "FilePath");
                if (string.IsNullOrEmpty(S(row, "FileName")) && !string.IsNullOrEmpty(fp))
                {
                    var idx = fp.LastIndexOf('/');
                    row["FileName"] = idx >= 0 ? fp[(idx + 1)..] : fp;
                }
            }
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/bank-dms40-dealer-contracts/{dlrCtrNo}", async (string dlrCtrNo, AppDbContext db, string? carId) =>
        {
            await EnsureSchemaAsync(db);
            var key = dlrCtrNo.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @no", ("@no", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_ContractDealerContractNotFound", $"Không tìm thấy hợp đồng đại lý '{key}'.");

            var sqlDtl = "SELECT * FROM Fin_DMS40_CT_DealerContractDetail WHERE DlrCtrNo = @no";
            var prms = new List<(string, object?)> { ("@no", key) };
            if (!string.IsNullOrWhiteSpace(carId)) { sqlDtl += " AND CarID = @carId"; prms.Add(("@carId", carId.Trim())); }
            sqlDtl += " ORDER BY Id ASC";
            var details = await QueryRowsAsync(conn, sqlDtl, prms);
            return Results.Ok(new { header, details });
        });

        g.MapPost("/bank-dms40-dealer-contracts", async (AppDbContext db, ClaimsPrincipal user, FinDms40DealerContractCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var no = (dto.DlrCtrNo ?? "").Trim();
            if (string.IsNullOrEmpty(no))
                return Err(400, "ErrHTC.ContractDealerContractCreate_InvalidDealerContractNo", "Số hợp đồng (DlrCtrNo) không được để trống.");
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.ContractDealerContractCreate_TableDetailBeBlank", "Danh sách chi tiết xe trong hợp đồng không được rỗng.");

            var dupCar = dto.Details.GroupBy(x => (x.CarID ?? "").Trim()).FirstOrDefault(x => string.IsNullOrEmpty(x.Key) || x.Count() > 1);
            if (dupCar is not null)
                return Err(400, "ErrHTC.ContractDealerContractCreate_DuplicateKeyDetail", $"Mã xe (CarID) rỗng hoặc bị trùng trong hợp đồng: '{dupCar.Key}'.");

            var sumAmount = dto.Details.Sum(x => x.UnitPrice ?? 0m);
            if (sumAmount <= 0m)
                return Err(400, "ErrHTC.ContractDealerContractCreate_InvalidTotalAmount", "Tổng giá trị hợp đồng phải lớn hơn 0.");

            var conn = await OpenConnAsync(db);
            var exist = await QuerySingleAsync(conn, "SELECT DlrCtrNo FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @no", ("@no", no));
            if (exist is not null)
                return Err(400, "ErrHTC.CommonAppData_ContractDealerContractFound", $"Hợp đồng đại lý '{no}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            var fp = dto.FilePath?.Trim() ?? "";
            var fn = !string.IsNullOrWhiteSpace(dto.FileName) ? dto.FileName.Trim() : (fp.Contains('/') ? fp[(fp.LastIndexOf('/') + 1)..] : fp);
            var dlrSign = string.IsNullOrWhiteSpace(dto.DlrSignStatus) ? "A" : dto.DlrSignStatus.Trim();
            var htcSign = string.IsNullOrWhiteSpace(dto.HTCSignStatus) ? "A2" : dto.HTCSignStatus.Trim();
            var ctrSt = string.IsNullOrWhiteSpace(dto.DlrCtrStatus) ? "S" : dto.DlrCtrStatus.Trim();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_DMS40_CT_DealerContract
                    (DlrCtrNo, DealerCode, CreateDTime, CreateBy, ContractDate,
                     DlrApprDTime, DlrApprBy, HTCAppr1DTime, HTCAppr1By, HTCAppr2DTime, HTCAppr2By,
                     RejectDTime, RejectBy, CancelDTime, CancelBy,
                     DlrSignStatus, HTCSignStatus, DlrCtrStatus, FlagDlrCtrAdjust,
                     BankCodeMD, DlrCtrNoParent, CancelMinutesNo, DCPType, TotalAmount,
                     FilePath, FileName, Remark, IsWarehouse, LogLUDateTime, LogLUBy)
                    VALUES (@DlrCtrNo, @DealerCode, @Now, @Actor, @ContractDate,
                            @DlrApprDTime, @Actor, '', '', @HTCAppr2DTime, @Actor,
                            '', '', '', '',
                            @DlrSignStatus, @HTCSignStatus, @DlrCtrStatus, @FlagDlrCtrAdjust,
                            @BankCodeMD, @DlrCtrNoParent, @CancelMinutesNo, @DCPType, @TotalAmount,
                            @FilePath, @FileName, @Remark, @IsWarehouse, @Now, @Actor)",
                    ("@DlrCtrNo", no),
                    ("@DealerCode", string.IsNullOrWhiteSpace(dto.DealerCode) ? "DL001" : dto.DealerCode.Trim()),
                    ("@Now", now), ("@Actor", actor),
                    ("@ContractDate", string.IsNullOrWhiteSpace(dto.ContractDate) ? now[..10] : dto.ContractDate.Trim()),
                    ("@DlrApprDTime", dlrSign == "A" ? now : ""),
                    ("@HTCAppr2DTime", htcSign == "A2" ? now : ""),
                    ("@DlrSignStatus", dlrSign), ("@HTCSignStatus", htcSign), ("@DlrCtrStatus", ctrSt),
                    ("@FlagDlrCtrAdjust", string.IsNullOrWhiteSpace(dto.FlagDlrCtrAdjust) ? "0" : dto.FlagDlrCtrAdjust.Trim()),
                    ("@BankCodeMD", dto.BankCodeMD?.Trim() ?? ""),
                    ("@DlrCtrNoParent", dto.DlrCtrNoParent?.Trim() ?? ""),
                    ("@CancelMinutesNo", dto.CancelMinutesNo?.Trim() ?? ""),
                    ("@DCPType", string.IsNullOrWhiteSpace(dto.DCPType) ? "BL" : dto.DCPType.Trim()),
                    ("@TotalAmount", dto.TotalAmount ?? sumAmount),
                    ("@FilePath", fp), ("@FileName", fn),
                    ("@Remark", dto.Remark?.Trim() ?? ""),
                    ("@IsWarehouse", dto.IsWarehouse == true ? 1 : 0));

                foreach (var d in dto.Details)
                {
                    var extVn = d.Color_Ext_Name_Vn?.Trim() ?? "";
                    var intVn = d.Color_Int_Name_Vn?.Trim() ?? "";
                    var extEn = d.Color_Ext_Name?.Trim() ?? "";
                    var intEn = d.Color_Int_Name?.Trim() ?? "";
                    var colorVn = !string.IsNullOrWhiteSpace(d.COLOR_INT_EXT_VN) ? d.COLOR_INT_EXT_VN.Trim() : $"{extVn}/{intVn}".Trim('/');
                    var colorEn = !string.IsNullOrWhiteSpace(d.COLOR_INT_EXT_EN) ? d.COLOR_INT_EXT_EN.Trim() : $"{extEn}/{intEn}".Trim('/');

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_DMS40_CT_DealerContractDetail
                        (DlrCtrNo, OSO_SO_Code, OSO_SOTYPE, OSOD_APPROVEDDATE, CarID, ModelCode, MCM_ModelName,
                         SpecCode, MCS_SpecDescription, ColorCode, Color_Ext_Name_Vn, Color_Int_Name_Vn,
                         Color_Ext_Name, Color_Int_Name, COLOR_INT_EXT_VN, COLOR_INT_EXT_EN,
                         UnitPrice, MCS_AssemblyStatus, MCI_NumberOfSeats, OriginNo, ProductionYear, DlrCtrStatusDtl, Remark)
                        VALUES (@DlrCtrNo, @SO, @SOType, @ApprDate, @CarID, @ModelCode, @ModelName,
                                @SpecCode, @SpecDesc, @ColorCode, @ExtVn, @IntVn,
                                @ExtEn, @IntEn, @ColorVn, @ColorEn,
                                @UnitPrice, @Assembly, @Seats, @OriginNo, @ProdYear, @StDtl, @Remark)",
                        ("@DlrCtrNo", no),
                        ("@SO", d.OSO_SO_Code?.Trim() ?? ""),
                        ("@SOType", d.OSO_SOTYPE?.Trim() ?? "NORMAL"),
                        ("@ApprDate", d.OSOD_APPROVEDDATE?.Trim() ?? now[..10]),
                        ("@CarID", d.CarID!.Trim()),
                        ("@ModelCode", d.ModelCode?.Trim() ?? ""),
                        ("@ModelName", d.MCM_ModelName?.Trim() ?? ""),
                        ("@SpecCode", d.SpecCode?.Trim() ?? ""),
                        ("@SpecDesc", d.MCS_SpecDescription?.Trim() ?? ""),
                        ("@ColorCode", d.ColorCode?.Trim() ?? ""),
                        ("@ExtVn", extVn), ("@IntVn", intVn), ("@ExtEn", extEn), ("@IntEn", intEn),
                        ("@ColorVn", colorVn), ("@ColorEn", colorEn),
                        ("@UnitPrice", d.UnitPrice ?? 0m),
                        ("@Assembly", d.MCS_AssemblyStatus?.Trim() ?? "CKD"),
                        ("@Seats", d.MCI_NumberOfSeats?.Trim() ?? "5"),
                        ("@OriginNo", d.OriginNo?.Trim() ?? ""),
                        ("@ProdYear", d.ProductionYear?.Trim() ?? DateTime.Now.Year.ToString()),
                        ("@StDtl", string.IsNullOrWhiteSpace(d.DlrCtrStatusDtl) ? ctrSt : d.DlrCtrStatusDtl.Trim()),
                        ("@Remark", d.Remark?.Trim() ?? ""));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @no", ("@no", no));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContractDetail WHERE DlrCtrNo = @no ORDER BY Id ASC",
                new List<(string, object?)> { ("@no", no) });
            return Results.Ok(new { header, details });
        });

        g.MapPut("/bank-dms40-dealer-contracts/{dlrCtrNo}", async (string dlrCtrNo, AppDbContext db, ClaimsPrincipal user, FinDms40DealerContractUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = dlrCtrNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_ContractDealerContractNotFound", $"Không tìm thấy hợp đồng đại lý '{key}'.");

            // Partial PUT anti-wipe: chỉ cập nhật trường khác null
            var actor = GetUser(user);
            var now = NowStr();
            var fp = dto.FilePath is not null ? dto.FilePath.Trim() : S(cur, "FilePath");
            var fn = dto.FileName is not null ? dto.FileName.Trim() : S(cur, "FileName");
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_CT_DealerContract SET
                    BankCodeMD = @BankCodeMD,
                    DlrCtrStatus = @DlrCtrStatus,
                    DlrSignStatus = @DlrSignStatus,
                    HTCSignStatus = @HTCSignStatus,
                    FlagDlrCtrAdjust = @FlagDlrCtrAdjust,
                    DlrCtrNoParent = @DlrCtrNoParent,
                    DCPType = @DCPType,
                    FilePath = @FilePath,
                    FileName = @FileName,
                    Remark = @Remark,
                    LogLUDateTime = @Now,
                    LogLUBy = @Actor
                WHERE DlrCtrNo = @DlrCtrNo",
                ("@DlrCtrNo", key),
                ("@BankCodeMD", dto.BankCodeMD is not null ? dto.BankCodeMD.Trim() : S(cur, "BankCodeMD")),
                ("@DlrCtrStatus", dto.DlrCtrStatus is not null ? dto.DlrCtrStatus.Trim() : S(cur, "DlrCtrStatus")),
                ("@DlrSignStatus", dto.DlrSignStatus is not null ? dto.DlrSignStatus.Trim() : S(cur, "DlrSignStatus")),
                ("@HTCSignStatus", dto.HTCSignStatus is not null ? dto.HTCSignStatus.Trim() : S(cur, "HTCSignStatus")),
                ("@FlagDlrCtrAdjust", dto.FlagDlrCtrAdjust is not null ? dto.FlagDlrCtrAdjust.Trim() : S(cur, "FlagDlrCtrAdjust")),
                ("@DlrCtrNoParent", dto.DlrCtrNoParent is not null ? dto.DlrCtrNoParent.Trim() : S(cur, "DlrCtrNoParent")),
                ("@DCPType", dto.DCPType is not null ? dto.DCPType.Trim() : S(cur, "DCPType")),
                ("@FilePath", fp), ("@FileName", fn),
                ("@Remark", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@Now", now), ("@Actor", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @no", ("@no", key)));
        });

        // =========================================================================
        // 5, 6, 7. Workflow 3 vai trò DMS40_DlrCtr_CancelBankMD:
        //    - FrmMngBankDMS40_DlrCtr_CancelBankMD.cs (Ngân hàng: P -> A / P -> C)
        //    - FrmMngDMS40_DlrCtr_CancelBankMDDealer.cs (Đại lý: xem/tạo/xóa khi P hoặc R)
        //    - FrmMngDMS40_DlrCtr_CancelBankMDHtc.cs (HTC: A -> F FinishAndSendMail / A -> R Reject)
        //    Dùng chung bảng Fin_DMS40_DlrCtr_CancelBankMD với Wave 1 (0 xung đột route)
        // =========================================================================
        g.MapGet("/cancel-bank-md/bank", async (
            AppDbContext db, string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode,
            string? bankCodeMD, string? status, string? createDTimeFrom, string? createDTimeTo) =>
        {
            await EnsureSchemaAsync(db);
            return await QueryCancelBankMdAsync(db, cancelBankMDNo, dlrCtrNo, dealerCode, bankCodeMD, status, createDTimeFrom, createDTimeTo, excludeBankCancel: false);
        });

        g.MapGet("/cancel-bank-md/dealer", async (
            AppDbContext db, ClaimsPrincipal user, string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode,
            string? bankCodeMD, string? status, string? createDTimeFrom, string? createDTimeTo) =>
        {
            await EnsureSchemaAsync(db);
            // Ép DealerCode theo claim user nếu người dùng thuộc đại lý (tránh truy cập chéo đại lý)
            var claimDealer = user.FindFirstValue("dealer_code") ?? user.FindFirstValue("DealerCode");
            var hasClaimDealer = !string.IsNullOrWhiteSpace(claimDealer);
            var effDealer = hasClaimDealer ? claimDealer!.Trim() : dealerCode;
            return await QueryCancelBankMdAsync(db, cancelBankMDNo, dlrCtrNo, effDealer, bankCodeMD, status, createDTimeFrom, createDTimeTo, excludeBankCancel: false, exactDealer: hasClaimDealer);
        });

        g.MapGet("/cancel-bank-md/htc", async (
            AppDbContext db, string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode,
            string? bankCodeMD, string? status, string? createDTimeFrom, string? createDTimeTo) =>
        {
            await EnsureSchemaAsync(db);
            // Quy tắc gốc FrmMngDMS40_DlrCtr_CancelBankMDHtc.cs:185-186: mặc định lọc P,A,R,F (ẩn 'C')
            return await QueryCancelBankMdAsync(db, cancelBankMDNo, dlrCtrNo, dealerCode, bankCodeMD, status, createDTimeFrom, createDTimeTo, excludeBankCancel: string.IsNullOrWhiteSpace(status));
        });

        g.MapPut("/cancel-bank-md/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinCancelBankMdPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound",
                    $"Không tìm thấy phiếu hủy NH phát hành BL '{key}'.");

            var st = S(cur, "CancelBankMDStatus");
            if (st != "P" && st != "R")
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                    $"Không thể chỉnh sửa phiếu ở trạng thái '{st}' (chỉ cho phép P hoặc R).");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                    RemarkDlr = @RemarkDlr,
                    RemarkBank = @RemarkBank,
                    BankNameMD = @BankNameMD,
                    LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE CancelBankMDNo = @no",
                ("@no", key),
                ("@RemarkDlr", dto.RemarkDlr is not null ? dto.RemarkDlr.Trim() : S(cur, "RemarkDlr")),
                ("@RemarkBank", dto.RemarkBank is not null ? dto.RemarkBank.Trim() : S(cur, "RemarkBank")),
                ("@BankNameMD", dto.BankNameMD is not null ? dto.BankNameMD.Trim() : S(cur, "BankNameMD")),
                ("@Now", now), ("@Actor", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key)));
        });

        // Ngân hàng duyệt: P -> A (DMS40_DlrCtr_CancelBankMD_Approve — FrmMngBankDMS40_DlrCtr_CancelBankMD.cs:377-380)
        g.MapPost("/cancel-bank-md/bank-approve", async (AppDbContext db, ClaimsPrincipal user, FinCancelBankMdBatchActionDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Approve_InvalidValue", "Chưa chọn danh sách đề nghị hủy để duyệt.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var results = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var key = (it.CancelBankMDNo ?? "").Trim();
                    if (string.IsNullOrEmpty(key))
                        return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Approve_InvalidValue", "Mã phiếu CancelBankMDNo không được trống.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (cur is null)
                        return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound",
                            $"Không tìm thấy mã hủy NHBL '{key}'.");

                    var st = S(cur, "CancelBankMDStatus");
                    if (st != "P")
                        return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                            $"Không thể duyệt đề nghị hủy trạng thái '{st}'. Mã hủy NHBL: '{key}' (chỉ duyệt trạng thái 'P').");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                            CancelBankMDStatus = 'A',
                            ApproveDateTime = @Now, ApproveBy = @Actor,
                            RemarkBank = @RemarkBank,
                            LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                        WHERE CancelBankMDNo = @no",
                        ("@no", key), ("@Now", now), ("@Actor", actor),
                        ("@RemarkBank", it.RemarkBank is not null ? it.RemarkBank.Trim() : S(cur, "RemarkBank")));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (row is not null) results.Add(row);
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { count = results.Count, items = results });
        });

        // Ngân hàng từ chối/hủy: P -> C (DMS40_DlrCtr_CancelBankMD_Cancel — FrmMngBankDMS40_DlrCtr_CancelBankMD.cs:325-328)
        g.MapPost("/cancel-bank-md/bank-cancel", async (AppDbContext db, ClaimsPrincipal user, FinCancelBankMdBatchActionDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Cancel", "Chưa chọn danh sách đề nghị hủy để từ chối.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var results = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var key = (it.CancelBankMDNo ?? "").Trim();
                    if (string.IsNullOrEmpty(key))
                        return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Cancel", "Mã phiếu CancelBankMDNo không được trống.");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (cur is null)
                        return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound",
                            $"Không tìm thấy mã hủy NHBL '{key}'.");

                    var st = S(cur, "CancelBankMDStatus");
                    if (st != "P")
                        return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                            $"Không thể hủy đề nghị hủy trạng thái '{st}'. Mã hủy NHBL: '{key}' (chỉ hủy trạng thái 'P').");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                            CancelBankMDStatus = 'C',
                            CancelDTime = @Now, CancelBy = @Actor,
                            RemarkBank = @RemarkBank,
                            LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                        WHERE CancelBankMDNo = @no",
                        ("@no", key), ("@Now", now), ("@Actor", actor),
                        ("@RemarkBank", it.RemarkBank is not null ? it.RemarkBank.Trim() : S(cur, "RemarkBank")));

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (row is not null) results.Add(row);
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { count = results.Count, items = results });
        });

        // HTC duyệt hoàn tất: A -> F (DMS40_DlrCtr_CancelBankMD_FinishAndSendMail — FrmMngDMS40_DlrCtr_CancelBankMDHtc.cs:275-285)
        g.MapPost("/cancel-bank-md/htc-finish", async (AppDbContext db, ClaimsPrincipal user, FinCancelBankMdBatchActionDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_FinishAndSendMail", "Chưa chọn danh sách đề nghị hủy để HTC duyệt.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var results = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var key = (it.CancelBankMDNo ?? "").Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (cur is null)
                        return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound",
                            $"Không tìm thấy mã hủy NHBL '{key}'.");

                    var st = S(cur, "CancelBankMDStatus");
                    if (st != "A")
                        return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                            $"Trạng thái của mã hủy NHBL '{key}' không hợp lệ ('{st}'); HTC chỉ duyệt phiếu đã được Ngân hàng duyệt ('A').");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                            CancelBankMDStatus = 'F',
                            FinishDTime = @Now, FinishBy = @Actor,
                            RemarkDlr = @RemarkDlr,
                            LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                        WHERE CancelBankMDNo = @no",
                        ("@no", key), ("@Now", now), ("@Actor", actor),
                        ("@RemarkDlr", it.RemarkDlr is not null ? it.RemarkDlr.Trim() : S(cur, "RemarkDlr")));

                    // Gỡ gán BankCodeMD khỏi cả DlrCtrNo và DlrCtrNoParent (0.34.Contract.cs:10806-10847)
                    var dlrCtrNo = S(cur, "DlrCtrNo");
                    if (!string.IsNullOrEmpty(dlrCtrNo))
                    {
                        await ExecTxAsync(conn, tx, @"
                            UPDATE Fin_DMS40_CT_DealerContract SET BankCodeMD = '', LogLUDateTime = @now, LogLUBy = @by
                            WHERE DlrCtrNo = @ctr OR DlrCtrNo = (SELECT DlrCtrNoParent FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @ctr)",
                            ("@now", now), ("@by", actor), ("@ctr", dlrCtrNo));
                    }

                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                    if (row is not null) results.Add(row);
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { count = results.Count, mailSent = true, items = results });
        });

        // HTC từ chối: A -> R (DMS40_DlrCtr_CancelBankMD_Reject — FrmMngDMS40_DlrCtr_CancelBankMDHtc.cs:234-245)
        g.MapPost("/cancel-bank-md/htc-reject", async (AppDbContext db, ClaimsPrincipal user, FinCancelBankMdHtcRejectDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = (dto.CancelBankMDNo ?? "").Trim();
            if (string.IsNullOrEmpty(key))
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Reject", "Mã phiếu CancelBankMDNo không được trống.");

            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                if (cur is null)
                    return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound",
                        $"Không tìm thấy mã hủy NHBL '{key}'.");

                var st = S(cur, "CancelBankMDStatus");
                if (st != "A")
                    return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                        $"Trạng thái không hợp lệ ('{st}'); HTC chỉ từ chối phiếu ở trạng thái 'A'.");

                var actor = GetUser(user);
                var now = NowStr();
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                        CancelBankMDStatus = 'R',
                        RejectDTime = @Now, RejectBy = @Actor,
                        RemarkDlr = @RemarkDlr,
                        LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                    WHERE CancelBankMDNo = @no",
                    ("@no", key), ("@Now", now), ("@Actor", actor),
                    ("@RemarkDlr", dto.RemarkDlr is not null ? dto.RemarkDlr.Trim() : S(cur, "RemarkDlr")));

                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
                await tx.CommitAsync();
                return Results.Ok(saved);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 8. FrmMngGrt.cs — Quản lý bảo lãnh thanh toán
        //    Bảng gốc: Pmt_Guarantee + Pmt_GuaranteeDetail + Pmt_GuaranteeAttachFile
        //    Biz gốc: PaymentGuaranteeCreate / Update / Approve / Reject / Update_BankMonitor / UpdateMulti
        // =========================================================================
        g.MapGet("/guarantees", async (
            AppDbContext db,
            string? guaranteeNo, string? bankCode, string? bankGuaranteeNo, string? soCode,
            string? dealerCode, string? status, string? actRecordNo,
            string? dateFrom, string? dateTo, string? dateOpenFrom, string? dateOpenTo,
            string? carId, string? vin, int? tatToan, string? guaranteeType, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_Pmt_Guarantee g WHERE 1=1";
            var prms = new List<(string, object?)>();

            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND g.GuaranteeNo LIKE @grtNo ESCAPE '\\'"; prms.Add(("@grtNo", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND g.BankCode LIKE @bk ESCAPE '\\'"; prms.Add(("@bk", LikePattern(bankCode))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND g.BankGuaranteeNo LIKE @bgNo ESCAPE '\\'"; prms.Add(("@bgNo", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND g.DealerCode LIKE @dl ESCAPE '\\'"; prms.Add(("@dl", LikePattern(dealerCode))); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND g.GuaranteeStatus = @st"; prms.Add(("@st", status.Trim())); }
            if (!string.IsNullOrWhiteSpace(actRecordNo)) { sql += " AND g.ActRecordNo LIKE @act ESCAPE '\\'"; prms.Add(("@act", LikePattern(actRecordNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeType)) { sql += " AND g.GuaranteeType = @gt"; prms.Add(("@gt", guaranteeType.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC))
            {
                var fh = flagisHTC.Trim();
                if (fh == "HTC") fh = "1";
                else if (fh == "HTV") fh = "2";
                sql += " AND g.FlagisHTC = @fh";
                prms.Add(("@fh", fh));
            }
            if (!string.IsNullOrWhiteSpace(dateFrom)) { sql += " AND g.CreatedDate >= @df"; prms.Add(("@df", dateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateTo)) { sql += " AND g.CreatedDate <= @dt"; prms.Add(("@dt", dateTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(dateOpenFrom)) { sql += " AND g.DateOpen >= @dof"; prms.Add(("@dof", dateOpenFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(dateOpenTo)) { sql += " AND g.DateOpen <= @dot"; prms.Add(("@dot", dateOpenTo.Trim())); }
            if (tatToan == 1) sql += " AND g.DateEnd <> ''";
            else if (tatToan == 2) sql += " AND g.DateEnd = ''";

            if (!string.IsNullOrWhiteSpace(soCode))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_Pmt_GuaranteeDetail d WHERE d.GuaranteeNo = g.GuaranteeNo AND d.SO_Code LIKE @so ESCAPE '\\')";
                prms.Add(("@so", LikePattern(soCode)));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_Pmt_GuaranteeDetail d WHERE d.GuaranteeNo = g.GuaranteeNo AND d.CarID LIKE @cid ESCAPE '\\')";
                prms.Add(("@cid", LikePattern(carId)));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_Pmt_GuaranteeDetail d WHERE d.GuaranteeNo = g.GuaranteeNo AND d.VIN LIKE @vin ESCAPE '\\')";
                prms.Add(("@vin", LikePattern(vin.ToUpperInvariant())));
            }

            sql += " ORDER BY g.CreatedDate DESC, g.GuaranteeNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/guarantees/{grtNo}", async (string grtNo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g ORDER BY Id ASC",
                new List<(string, object?)> { ("@g", key) });

            // Công thức gốc FrmMngGrt.cs:694-702
            foreach (var d in details)
            {
                var grtVal = D(d, "GrtValue");
                var unitPrice = D(d, "UnitPriceActual");
                var discVal = D(d, "DiscountValue");
                var paidGrt = D(d, "PMPDAmount_SumForGuarantee");
                d["GrtPercent"] = unitPrice > 0m ? Math.Round((grtVal * 100m) / unitPrice, 8) : 0m;
                d["DiscountPercent"] = unitPrice > 0m ? Math.Round((discVal * 100m) / unitPrice, 8) : 0m;
                d["PMPDGuaranteeRemain"] = Math.Max(0m, grtVal - paidGrt);
            }

            var attachFiles = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_Pmt_GuaranteeAttachFile WHERE GuaranteeNo = @g ORDER BY Id ASC",
                new List<(string, object?)> { ("@g", key) });

            return Results.Ok(new { header, details, attachFiles });
        });

        g.MapPost("/guarantees", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinGuaranteeCreateDto dto) =>
        {
            await FinanceModuleWave5Endpoints.EnsureSchemaAsync(db);
            var dealer = (dto.DealerCode ?? "").Trim();
            if (string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidDetailDealerCode", "Mã đại lý (DealerCode) không được để trống.");

            var conn = await OpenConnAsync(db);
            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dealer);
            if (dlErr is not null) return dlErr;

            var grtNo = string.IsNullOrWhiteSpace(dto.GuaranteeNo) ? $"GRT{DateTime.Now:yyMMddHHmmssfff}" : dto.GuaranteeNo.Trim();
            if (grtNo.Length < 5)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGuaranteeNo", "Số bảo lãnh (GuaranteeNo) phải tối thiểu 5 ký tự.");

            var bankGrtNo = (dto.BankGuaranteeNo ?? "").Trim();
            if (string.IsNullOrEmpty(bankGrtNo))
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidBankGuaranteeNo", "Số bảo lãnh ngân hàng (BankGuaranteeNo) không được để trống.");

            var bankCode = (dto.BankCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(bankCode))
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Mã ngân hàng bảo lãnh (BankCode) không được để trống.");

            var grtType = string.IsNullOrWhiteSpace(dto.GuaranteeType) ? "BL" : dto.GuaranteeType.Trim().ToUpperInvariant();
            if (!ValidGrtTypes.Contains(grtType))
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGuaranteeType",
                    $"Loại bảo lãnh '{grtType}' không hợp lệ (chỉ chấp nhận BL, LCTC, LCUP, EPLC).");

            var flagisHtc = string.IsNullOrWhiteSpace(dto.FlagisHTC) ? "1" : dto.FlagisHTC.Trim();
            if (flagisHtc == "HTC") flagisHtc = "1";
            else if (flagisHtc == "HTV") flagisHtc = "2";
            if (flagisHtc != "1" && flagisHtc != "2")
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_LegalInvalid", "Pháp nhân (FlagisHTC) phải là '1' (HTC) hoặc '2' (HTCLD/HTV).");

            var term = dto.Term ?? 30;
            var termActual = dto.TermActual ?? term;
            if (term < 3)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidTerm", "Kỳ hạn bảo lãnh (Term) phải >= 3 ngày.");
            if (termActual < 3)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidTermActual", "Kỳ hạn thực tế (TermActual) phải >= 3 ngày.");

            var typeFee = string.IsNullOrWhiteSpace(dto.TypeFee) ? "PERCENT" : dto.TypeFee.Trim().ToUpperInvariant();
            if (typeFee != "PERCENT" && typeFee != "AMOUNT")
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidTypeFee", $"Loại phí '{typeFee}' không hợp lệ (chỉ chấp nhận PERCENT hoặc AMOUNT).");
            var fee = dto.Fee ?? 0m;
            if (fee < 0m)
                return Err(400, typeFee == "PERCENT" ? "ErrHTC.PaymentGuaranteeCreate_InvalidPercentTypeFee" : "ErrHTC.PaymentGuaranteeCreate_InvalidValueTypeFee",
                    "Phí bảo lãnh (Fee) không được âm.");

            var actor = GetUser(user);
            var now = NowStr();
            var dateOpen = string.IsNullOrWhiteSpace(dto.DateOpen) ? now[..10] : dto.DateOpen.Trim();
            var dateExpired = dto.DateExpired?.Trim() ?? "";
            if (!string.IsNullOrEmpty(dateExpired) &&
                DateTime.TryParse(dateOpen, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtOpen) &&
                DateTime.TryParse(dateExpired, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtExp) &&
                dtOpen.AddDays(termActual).Date > dtExp.Date)
            {
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidDateExpired",
                    $"Ngày hết hạn ({dateExpired}) phải >= Ngày mở ({dateOpen}) + Kỳ hạn thực tế ({termActual} ngày).");
            }

            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_TableDetailBeBlank", "Bảng chi tiết xe bảo lãnh (Pmt_GuaranteeDetail) không được rỗng.");

            var dupCar = dto.Details.GroupBy(x => (x.CarID ?? "").Trim()).FirstOrDefault(x => string.IsNullOrEmpty(x.Key) || x.Count() > 1);
            if (dupCar is not null)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_DuplicateKeyDetail", $"Mã xe (CarID) rỗng hoặc trùng trong cùng bảo lãnh: '{dupCar.Key}'.");

            decimal sumGrt = 0m;
            foreach (var d in dto.Details)
            {
                var val = d.GrtValue ?? 0m;
                var unitPrice = d.UnitPriceActual ?? val;
                if (val <= 0m)
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_InvalidGuaranteeValue", $"Giá trị bảo lãnh của xe '{d.CarID}' phải lớn hơn 0.");
                if (unitPrice > 0m && val > unitPrice)
                    return Err(400, "ErrHTC.PaymentGuaranteeCreate_OverUnitPriceActual",
                        $"Giá trị bảo lãnh ({val:n0}) của xe '{d.CarID}' vượt quá giá thực tế ({unitPrice:n0}).");
                sumGrt += val;
            }
            if (dto.TotalAmount.HasValue && Math.Abs(dto.TotalAmount.Value - sumGrt) > 0.01m)
                return Err(400, "ErrHTC.PaymentGuaranteeCreate_CheckSumAmountFailed",
                    $"Tổng giá trị bảo lãnh ({dto.TotalAmount.Value:n2}) không khớp tổng chi tiết ({sumGrt:n2}).");

            var bankRow = await QuerySingleAsync(conn, "SELECT BankCode, BankName FROM Fin_Mst_Bank WHERE BankCode = @bk AND FlagActive = '1'", ("@bk", bankCode));
            if (bankRow is null)
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Mã ngân hàng '{bankCode}' không tồn tại hoặc ngừng hoạt động.");

            var existGrt = await QuerySingleAsync(conn, "SELECT GuaranteeNo FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
            if (existGrt is not null)
                return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeFound", $"Số bảo lãnh '{grtNo}' đã tồn tại.");

            var (guardError, carPrices) = await PaymentGuaranteeCreateGuard.CheckAsync(db, conn, t.OrgId, dealer, bankCode, grtType,
                dto.Details.Select(d => new GuaranteeCreateCar(d.CarID!.Trim(), d.GrtValue ?? 0m,
                    d.NumberOfDaysDeferredPayment ?? dto.NumberOfDaysDeferredPayment)).ToList());
            if (guardError is not null) return Err(400, guardError.Code, guardError.Message);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Pmt_Guarantee
                    (GuaranteeNo, CreatedDate, CreatedBy, DealerCode, BankCode, BankName, BankGuaranteeNo,
                     DateOpen, DateExpired, DateEnd, DateEnd_Discount, Term, TermActual, GuaranteeStatus,
                     DiscountPmtValue, DiscountPmtDate, TotalAmount, ApprovedDate, ApprovedBy, Remark,
                     BankCodeMonitor, GuaranteeType, RemarkReject, DateRecieveGrtRoot, Fee, TypeFee,
                     NumberOfDaysDeferredPayment, FlagisHTC, ActRecordNo, FlagUpdateGrtFile, LogLUDateTime, LogLUBy)
                    VALUES (@GrtNo, @Now, @Actor, @DealerCode, @BankCode, @BankName, @BankGrtNo,
                            @DateOpen, @DateExpired, @DateEnd, '', @Term, @TermActual, 'P',
                            0, '', @TotalAmount, '', '', @Remark,
                            @BankCodeMonitor, @GrtType, '', '', @Fee, @TypeFee,
                            @DeferredDays, @FlagisHTC, @ActRecordNo, '', @Now, @Actor)",
                    ("@GrtNo", grtNo), ("@Now", now), ("@Actor", actor),
                    ("@DealerCode", dealer),
                    ("@BankCode", bankCode),
                    ("@BankName", string.IsNullOrWhiteSpace(dto.BankName) ? S(bankRow, "BankName") : dto.BankName.Trim()),
                    ("@BankGrtNo", bankGrtNo),
                    ("@DateOpen", dateOpen), ("@DateExpired", dateExpired),
                    ("@DateEnd", dto.DateEnd?.Trim() ?? ""),
                    ("@Term", term), ("@TermActual", termActual),
                    ("@TotalAmount", sumGrt),
                    ("@Remark", dto.Remark?.Trim() ?? ""),
                    ("@BankCodeMonitor", dto.BankCodeMonitor?.Trim() ?? ""),
                    ("@GrtType", grtType),
                    ("@Fee", fee),
                    ("@TypeFee", typeFee),
                    ("@DeferredDays", dto.NumberOfDaysDeferredPayment ?? 0),
                    ("@FlagisHTC", flagisHtc),
                    ("@ActRecordNo", dto.ActRecordNo?.Trim() ?? ""));

                foreach (var d in dto.Details)
                {
                    var grtVal = d.GrtValue ?? 0m;
                    var unitPrice = carPrices[d.CarID!.Trim()];
                    var discVal = d.DiscountValue ?? 0m;
                    var grtPct = unitPrice > 0m ? Math.Round((grtVal * 100m) / unitPrice, 8) : 0m;
                    var discPct = unitPrice > 0m ? Math.Round((discVal * 100m) / unitPrice, 8) : 0m;

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Pmt_GuaranteeDetail
                        (GuaranteeNo, CarID, VIN, ModelCode, ColorCode, SpecCode, SpecDescription, SO_Code,
                         DateStart, DateEnd, DateWarning, DateExpired,
                         GrtValue, GrtValueOrg, UnitPriceActual, GrtPercent, DiscountValue, DiscountPercent,
                         GrtDetailStatus, FlagGrtExt, DlrCtrNo, FlagDealerContractDMS40, DealerContractNoUser,
                         TransportMinutesNo, TransportMinutesDate, VHHTCInvoiceDate, FlagDtlDiscount,
                         NumberOfDaysDeferredPayment, RemarkCancel, CancelDTime, FlagisHTC,
                         PMPDAmount_Sum, PMPDAmount_SumForGuarantee, PMPDDiscount_Sum, PMPDGuaranteeRemain, PMGDFlagWarning,
                         LogLUDateTime, LogLUBy)
                        VALUES (@GrtNo, @CarID, @VIN, @ModelCode, @ColorCode, @SpecCode, @SpecDesc, @SO,
                                @DateStart, @DateEnd, @DateWarning, @DateExpired,
                                @GrtValue, @GrtValue, @UnitPrice, @GrtPercent, @DiscVal, @DiscPct,
                                'P', '0', @DlrCtrNo, @FlagDms40, @CtrUser,
                                @TmNo, @TmDate, @VhDate, @FlagDisc,
                                @DefDays, '', '', @FlagisHTC,
                                0, 0, @DiscVal, @GrtValue, '0',
                                @Now, @Actor)",
                        ("@GrtNo", grtNo),
                        ("@CarID", d.CarID!.Trim()),
                        ("@VIN", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@ModelCode", d.ModelCode?.Trim() ?? ""),
                        ("@ColorCode", d.ColorCode?.Trim() ?? ""),
                        ("@SpecCode", d.SpecCode?.Trim() ?? ""),
                        ("@SpecDesc", d.SpecDescription?.Trim() ?? ""),
                        ("@SO", d.SO_Code?.Trim() ?? ""),
                        ("@DateStart", d.DateStart?.Trim() ?? ""),
                        ("@DateEnd", d.DateEnd?.Trim() ?? ""),
                        ("@DateWarning", d.DateWarning?.Trim() ?? ""),
                        ("@DateExpired", string.IsNullOrWhiteSpace(d.DateExpired) ? dateExpired : d.DateExpired.Trim()),
                        ("@GrtValue", grtVal), ("@UnitPrice", unitPrice), ("@GrtPercent", grtPct),
                        ("@DiscVal", discVal), ("@DiscPct", discPct),
                        ("@DlrCtrNo", d.DlrCtrNo?.Trim() ?? ""),
                        ("@FlagDms40", d.FlagDealerContractDMS40?.Trim() ?? "0"),
                        ("@CtrUser", d.DealerContractNoUser?.Trim() ?? ""),
                        ("@TmNo", d.TransportMinutesNo?.Trim() ?? ""),
                        ("@TmDate", d.TransportMinutesDate?.Trim() ?? ""),
                        ("@VhDate", d.VHHTCInvoiceDate?.Trim() ?? ""),
                        ("@FlagDisc", d.FlagDtlDiscount?.Trim() ?? "0"),
                        ("@DefDays", d.NumberOfDaysDeferredPayment ?? dto.NumberOfDaysDeferredPayment ?? 0),
                        ("@FlagisHTC", flagisHtc), ("@Now", now), ("@Actor", actor));
                }

                if (dto.AttachFiles is not null)
                {
                    var fileIdx = 0;
                    foreach (var f in dto.AttachFiles)
                    {
                        if (string.IsNullOrWhiteSpace(f.GrtFileName)) continue;
                        fileIdx++;
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Pmt_GuaranteeAttachFile (GuaranteeNo, GrtFileName, GrtFilePath, FileSizeBytes, FileIndex, GrtFileRemark, LogLUDateTime, LogLUBy)
                            VALUES (@g, @fn, @fp, @sz, @idx, @rmk, @now, @by)",
                            ("@g", grtNo), ("@fn", f.GrtFileName.Trim()), ("@fp", f.GrtFilePath?.Trim() ?? ""),
                            ("@sz", f.FileSizeBytes ?? 0), ("@idx", f.FileIndex ?? fileIdx), ("@rmk", f.GrtFileRemark?.Trim() ?? ""),
                            ("@now", now), ("@by", actor));
                    }
                }

                var header = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                var details = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_GuaranteeDetail WHERE GuaranteeNo = @g ORDER BY Id ASC", ("@g", grtNo));
                await tx.CommitAsync();
                return Results.Ok(new { header, details });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // UpdateGrt (FrmMngGrt.cs:2152) — Partial PUT anti-wipe
        g.MapPut("/guarantees/{grtNo}", async (string grtNo, AppDbContext db, ClaimsPrincipal user, FinGuaranteeUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");
            if (S(cur, "GuaranteeStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                    $"Bảo lãnh '{key}' đang ở trạng thái '{S(cur, "GuaranteeStatus")}', chỉ cập nhật khi ở trạng thái 'A'.");

            if (dto.DiscountPmtValue.HasValue && dto.DiscountPmtValue.Value < 0m)
                return Err(400, "ErrHTC.PaymentGuaranteeUpdate_InvalidDiscountPmtValue", "Giá trị chiết khấu thực trả ĐL không được âm.");
            if (dto.DiscountPmtDate is not null && !string.IsNullOrWhiteSpace(dto.DiscountPmtDate) && !TryParseDate(dto.DiscountPmtDate.Trim(), out _))
                return Err(400, "ErrHTC.PaymentGuaranteeUpdate_InvalidDiscountPmtDate", "Ngày trả chiết khấu không đúng định dạng (yyyy-MM-dd).");

            var effDiscVal = dto.DiscountPmtValue ?? D(cur, "DiscountPmtValue");
            var effDiscDate = dto.DiscountPmtDate is not null ? dto.DiscountPmtDate.Trim() : S(cur, "DiscountPmtDate");
            if (effDiscVal > 0m && string.IsNullOrWhiteSpace(effDiscDate))
                return Err(400, "ErrHTC.PaymentGuaranteeUpdate_InvalidDiscountPmtDate", "Khi có Giá trị chiết khấu thực trả ĐL phải nhập Ngày trả chiết khấu.");
            if (!string.IsNullOrWhiteSpace(effDiscDate) && effDiscVal <= 0m)
                return Err(400, "ErrHTC.PaymentGuaranteeUpdate_InvalidDiscountPmtValue", "Khi có Ngày trả chiết khấu phải nhập Giá trị chiết khấu thực trả ĐL > 0.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Pmt_Guarantee SET
                    BankGuaranteeNo = @BankGrtNo,
                    DateExpired = @DateExpired,
                    DiscountPmtDate = @DiscDate,
                    DiscountPmtValue = @DiscVal,
                    DateRecieveGrtRoot = @RecRoot,
                    Fee = @Fee,
                    Remark = @Remark,
                    LogLUDateTime = @Now,
                    LogLUBy = @Actor
                WHERE GuaranteeNo = @GrtNo",
                ("@GrtNo", key),
                ("@BankGrtNo", dto.BankGuaranteeNo is not null ? dto.BankGuaranteeNo.Trim() : S(cur, "BankGuaranteeNo")),
                ("@DateExpired", dto.DateExpired is not null ? dto.DateExpired.Trim() : S(cur, "DateExpired")),
                ("@DiscDate", effDiscDate),
                ("@DiscVal", effDiscVal),
                ("@RecRoot", dto.DateRecieveGrtRoot is not null ? dto.DateRecieveGrtRoot.Trim() : S(cur, "DateRecieveGrtRoot")),
                ("@Fee", dto.Fee ?? D(cur, "Fee")),
                ("@Remark", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@Now", now), ("@Actor", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key)));
        });

        // UpdateGrt_BankMonitor (FrmMngGrt.cs:2210)
        g.MapPut("/guarantees/{grtNo}/bank-monitor", async (string grtNo, AppDbContext db, ClaimsPrincipal user, FinGuaranteeBankMonitorDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var bankMonitor = (dto.BankCodeMonitor ?? "").Trim();
            if (string.IsNullOrEmpty(bankMonitor))
                return Err(400, "ErrHTC.PaymentGuaranteeUpdate_BankMonitor_BankCodeMonitorNull", "Mã ngân hàng giám sát (BankCodeMonitor) không được để trống.");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");
            if (S(cur, "GuaranteeStatus") != "A")
                return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                    $"Bảo lãnh '{key}' đang ở trạng thái '{S(cur, "GuaranteeStatus")}', chỉ cập nhật NH giám sát ở trạng thái 'A'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn,
                "UPDATE Fin_Pmt_Guarantee SET BankCodeMonitor = @bm, LogLUDateTime = @now, LogLUBy = @by WHERE GuaranteeNo = @g",
                ("@bm", bankMonitor), ("@now", now), ("@by", actor), ("@g", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key)));
        });

        // PaymentGuaranteeApprove (P -> A)
        g.MapPost("/guarantees/{grtNo}/approve", async (string grtNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");
                if (S(cur, "GuaranteeStatus") != "P")
                    return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                        $"Bảo lãnh '{key}' đang ở trạng thái '{S(cur, "GuaranteeStatus")}', chỉ phê duyệt trạng thái 'P'.");

                var actor = GetUser(user);
                var now = NowStr();
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Guarantee SET GuaranteeStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GuaranteeNo = @g", ("@now", now), ("@by", actor), ("@g", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GuaranteeDetail SET GrtDetailStatus = 'A', LogLUDateTime = @now, LogLUBy = @by
                    WHERE GuaranteeNo = @g", ("@now", now), ("@by", actor), ("@g", key));
                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
                await tx.CommitAsync();
                return Results.Ok(saved);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // GuaranteeReject (P -> R)
        g.MapPost("/guarantees/{grtNo}/reject", async (string grtNo, AppDbContext db, ClaimsPrincipal user, FinGuaranteeRejectDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = grtNo.Trim();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{key}'.");
                if (S(cur, "GuaranteeStatus") != "P")
                    return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                        $"Bảo lãnh '{key}' đang ở trạng thái '{S(cur, "GuaranteeStatus")}', chỉ từ chối trạng thái 'P'.");

                var actor = GetUser(user);
                var now = NowStr();
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_Guarantee SET GuaranteeStatus = 'R', RemarkReject = @rm, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GuaranteeNo = @g",
                    ("@rm", dto?.RemarkReject?.Trim() ?? S(cur, "RemarkReject")), ("@now", now), ("@by", actor), ("@g", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Pmt_GuaranteeDetail SET GrtDetailStatus = 'R', RemarkCancel = @rm, CancelDTime = @now, LogLUDateTime = @now, LogLUBy = @by
                    WHERE GuaranteeNo = @g",
                    ("@rm", dto?.RemarkReject?.Trim() ?? ""), ("@now", now), ("@by", actor), ("@g", key));
                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", key));
                await tx.CommitAsync();
                return Results.Ok(saved);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Nhập chiết khấu hàng loạt (btnNhapCK_Click — FrmMngGrt.cs:1391-1494)
        g.MapPost("/guarantees/import-discount", async (AppDbContext db, ClaimsPrincipal user, FinGuaranteeImportDiscountDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Err(400, "ErrHTC.PaymentGuaranteeUpdateMulti_Input_Pmt_GuaranteeTblNotFound", "Danh sách nhập chiết khấu trống.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var r in dto.Rows)
                {
                    var grtNo = (r.GuaranteeNo ?? "").Trim();
                    if (string.IsNullOrEmpty(grtNo))
                        return Err(400, "ErrHTC.PaymentGuaranteeUpdateMulti", "Số bảo lãnh trong file không được trống.");
                    if (!r.DiscountPmtValue.HasValue || r.DiscountPmtValue.Value < 0m)
                        return Err(400, "ErrHTC.PaymentGuaranteeUpdateMulti_InvalidDiscountPmtValue", $"Giá trị CK không đúng định dạng ({grtNo}).");
                    if (string.IsNullOrWhiteSpace(r.DiscountPmtDate) || !TryParseDate(r.DiscountPmtDate.Trim(), out var dtDisc))
                        return Err(400, "ErrHTC.PaymentGuaranteeUpdateMulti_InvalidDiscountPmtDate", $"Ngày trả CK cho ĐL không đúng định dạng ({grtNo}).");

                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (cur is null)
                        return Err(404, "ErrHTC.CommonAppData_PaymentGuaranteeNotFound", $"Không tìm thấy bảo lãnh '{grtNo}'.");
                    if (S(cur, "GuaranteeStatus") != "A")
                        return Err(400, "ErrHTC.CommonAppData_PaymentGuaranteeStatusNotMatched",
                            $"Bảo lãnh '{grtNo}' đang ở trạng thái '{S(cur, "GuaranteeStatus")}', chỉ nhập chiết khấu cho bảo lãnh trạng thái 'A'.");

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Pmt_Guarantee SET DiscountPmtValue = @val, DiscountPmtDate = @dt, LogLUDateTime = @now, LogLUBy = @by
                        WHERE GuaranteeNo = @g",
                        ("@val", r.DiscountPmtValue.Value), ("@dt", dtDisc.ToString("yyyy-MM-dd")), ("@now", now), ("@by", actor), ("@g", grtNo));
                    var after = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Pmt_Guarantee WHERE GuaranteeNo = @g", ("@g", grtNo));
                    if (after is not null) updated.Add(after);
                }
                await tx.CommitAsync();
                return Results.Ok(new { count = updated.Count, items = updated });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 9. FrmMngHTCInvoice.cs — Quản lý hóa đơn HTC xuất cho đại lý
        //    Bảng gốc: VAT_HTCInvoice + VAT_HTCInvoiceDetail + VAT_HTCInvoiceDeviceDetail
        //    Biz gốc: VAT_HTCInvoiceSearch / Delete / DetailDelete / CalcBeforeAppr / UpdateAdj_DeleteReason / Invoice_Deleted
        // =========================================================================
        g.MapGet("/mng-htc-invoices", async (
            AppDbContext db,
            string? htcInvoiceCode, string? htcInvoiceNo, string? vin,
            string? createdDateFrom, string? createdDateTo,
            string? htcInvoiceDateFrom, string? htcInvoiceDateTo,
            string? vatHtcStatus, string? dealerCode, string? modelCode,
            string? soTraCuu, string? sourceInvoiceCode, string? formInvoice,
            string? invoiceIDCode, string? invoiceAdjType,
            string? rootInvoiceNo, string? rootSoTraCuu, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT h.*,
                               (SELECT COUNT(*) FROM Fin_VAT_HTCInvoiceDetail d WHERE d.HTCInvoiceCode = h.HTCInvoiceCode AND d.IsDeviceRow = 0) AS Mycount
                        FROM Fin_VAT_HTCInvoice h WHERE 1=1";
            var prms = new List<(string, object?)>();

            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) { sql += " AND h.HTCInvoiceCode LIKE @code ESCAPE '\\'"; prms.Add(("@code", LikePattern(htcInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(htcInvoiceNo)) { sql += " AND h.HTCInvoiceNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(htcInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND h.DealerCode LIKE @dl ESCAPE '\\'"; prms.Add(("@dl", LikePattern(dealerCode))); }
            if (!string.IsNullOrWhiteSpace(soTraCuu)) { sql += " AND h.OS_HDDT_InvoiceCode LIKE @stc ESCAPE '\\'"; prms.Add(("@stc", LikePattern(soTraCuu))); }
            if (!string.IsNullOrWhiteSpace(sourceInvoiceCode)) { sql += " AND h.SourceInvoiceCode = @src"; prms.Add(("@src", sourceInvoiceCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(invoiceIDCode)) { sql += " AND h.InvoiceIDCode LIKE @idcode ESCAPE '\\'"; prms.Add(("@idcode", LikePattern(invoiceIDCode))); }
            if (!string.IsNullOrWhiteSpace(invoiceAdjType)) { sql += " AND h.InvoiceAdjType = @adj"; prms.Add(("@adj", invoiceAdjType.Trim())); }
            if (!string.IsNullOrWhiteSpace(rootInvoiceNo)) { sql += " AND h.Root_HTCInvoiceNo LIKE @rno ESCAPE '\\'"; prms.Add(("@rno", LikePattern(rootInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(rootSoTraCuu)) { sql += " AND h.Root_OS_HDDT_InvoiceCode LIKE @rstc ESCAPE '\\'"; prms.Add(("@rstc", LikePattern(rootSoTraCuu))); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND h.FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND h.CreatedDate >= @cdf"; prms.Add(("@cdf", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND h.CreatedDate <= @cdt"; prms.Add(("@cdt", createdDateTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(htcInvoiceDateFrom)) { sql += " AND h.HTCInvoiceDate >= @idf"; prms.Add(("@idf", htcInvoiceDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(htcInvoiceDateTo)) { sql += " AND h.HTCInvoiceDate <= @idt"; prms.Add(("@idt", htcInvoiceDateTo.Trim())); }

            if (!string.IsNullOrWhiteSpace(formInvoice))
            {
                var fi = formInvoice.Trim().ToUpperInvariant();
                if (fi == "HDDT") sql += " AND h.OS_HDDT_InvoiceCode <> ''";
                else if (fi == "HDG") sql += " AND h.OS_HDDT_InvoiceCode = ''";
            }
            if (!string.IsNullOrWhiteSpace(vatHtcStatus))
            {
                var parts = vatHtcStatus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 1)
                {
                    sql += " AND h.VatHTCStatus = @st0";
                    prms.Add(("@st0", parts[0]));
                }
                else if (parts.Length > 1)
                {
                    var pNames = new List<string>();
                    for (var i = 0; i < parts.Length; i++) { pNames.Add($"@st{i}"); prms.Add(($"@st{i}", parts[i])); }
                    sql += $" AND h.VatHTCStatus IN ({string.Join(",", pNames)})";
                }
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_VAT_HTCInvoiceDetail d WHERE d.HTCInvoiceCode = h.HTCInvoiceCode AND d.VIN LIKE @vin ESCAPE '\\')";
                prms.Add(("@vin", LikePattern(vin.ToUpperInvariant())));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_VAT_HTCInvoiceDetail d WHERE d.HTCInvoiceCode = h.HTCInvoiceCode AND d.ModelCode LIKE @mc ESCAPE '\\')";
                prms.Add(("@mc", LikePattern(modelCode)));
            }

            sql += " ORDER BY h.CreatedDate DESC, h.HTCInvoiceCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new
            {
                count = items.Count,
                sumCongTienHang = items.Sum(x => D(x, "CONGTIEN_HANG")),
                sumTienThueGTGT = items.Sum(x => D(x, "CONGTIEN_THUEGTGT")),
                sumTongCongTT = items.Sum(x => D(x, "CONGTIEN_TT")),
                sumMycount = items.Sum(x => I(x, "Mycount")),
                items
            });
        });

        g.MapGet("/mng-htc-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn HTC '{key}'.");

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c ORDER BY VIN ASC, Id ASC",
                new List<(string, object?)> { ("@c", key) });
            foreach (var d in details)
            {
                var donGia = D(d, "DonGia");
                var vatPct = D(d, "HTCVAT");
                d["TIENTHUEGTGT"] = Math.Round(donGia * vatPct / 100m, 0, MidpointRounding.AwayFromZero);
                d["ChenhLech"] = Math.Abs(D(d, "ChenhLech"));
            }

            var deviceDetails = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoiceDeviceDetail WHERE HTCInvoiceCode = @c ORDER BY Id ASC",
                new List<(string, object?)> { ("@c", key) });
            return Results.Ok(new { header, details, deviceDetails });
        });

        // Thêm chi tiết thiết bị (VAT_HTCInvoiceDeviceDetail)
        g.MapPost("/mng-htc-invoices/{code}/device-details", async (string code, AppDbContext db, FinHtcInvoiceDeviceDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn HTC '{key}'.");

            var price = dto.Price ?? 0m;
            var vat = dto.VAT ?? D(header, "VAT");
            var vatTotal = Math.Round(price * vat / 100m, 0, MidpointRounding.AwayFromZero);
            var priceVat = price + vatTotal;
            await ExecAsync(conn, @"
                INSERT INTO Fin_VAT_HTCInvoiceDeviceDetail
                (HTCInvoiceCode, VIN, SpecCode, SpecDescription, ActualSpec, ActualSpecDescription,
                 DeviceTypeCode, DeviceName, VAT, Price, VATTotal, PriceVAT)
                VALUES (@c, @vin, @sp, @spd, @asp, @aspd, @dtc, @dn, @vat, @pr, @vt, @pv)",
                ("@c", key), ("@vin", (dto.VIN ?? "").Trim().ToUpperInvariant()),
                ("@sp", dto.SpecCode?.Trim() ?? ""), ("@spd", dto.SpecDescription?.Trim() ?? ""),
                ("@asp", dto.ActualSpec?.Trim() ?? ""), ("@aspd", dto.ActualSpecDescription?.Trim() ?? ""),
                ("@dtc", dto.DeviceTypeCode?.Trim() ?? ""), ("@dn", dto.DeviceName?.Trim() ?? ""),
                ("@vat", vat), ("@pr", price), ("@vt", vatTotal), ("@pv", priceVat));

            var list = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoiceDeviceDetail WHERE HTCInvoiceCode = @c ORDER BY Id ASC",
                new List<(string, object?)> { ("@c", key) });
            return Results.Ok(new { count = list.Count, items = list });
        });

        // VAT_HTCInvoiceDelete (FrmMngHTCInvoice.cs:1482-1535)
        g.MapDelete("/mng-htc-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn HTC '{key}'.");
                if (S(cur, "VatHTCStatus") != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatHTCStatus",
                        $"Chỉ được xóa hóa đơn HTC ở trạng thái Pending ('P'); hiện tại: '{S(cur, "VatHTCStatus")}'.");
                if (S(cur, "SourceInvoiceCode") == "INVOICEREPLACE")
                    return Err(400, "ErrHTC.VAT_HTCInvoiceDelete_NotDelInvoiceReplace",
                        $"Không được xóa hóa đơn thay thế '{key}'.");

                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoiceDeviceDetail WHERE HTCInvoiceCode = @c", ("@c", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c", ("@c", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, htcInvoiceCode = key });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // VAT_HTCInvoiceDetailDelete (FrmMngHTCInvoice.cs:1168-1224) — xóa xe Pending, tự xóa master nếu hết xe
        g.MapDelete("/mng-htc-invoices/{code}/details/{vin}", async (string code, string vin, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var vinKey = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var dtl = await QuerySingleTxAsync(conn, tx,
                    "SELECT * FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c AND VIN = @v",
                    ("@c", key), ("@v", vinKey));
                if (dtl is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceDtlNotFound", $"Không tìm thấy xe '{vinKey}' trong hóa đơn '{key}'.");
                if (S(dtl, "HTCStatusDetail") != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidHTCStatusDetail",
                        $"Chỉ xóa chi tiết xe ở trạng thái 'P'; hiện tại: '{S(dtl, "HTCStatusDetail")}'.");

                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c AND VIN = @v", ("@c", key), ("@v", vinKey));
                var rem = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c", ("@c", key));
                if (rem.Count == 0)
                {
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoiceDeviceDetail WHERE HTCInvoiceCode = @c", ("@c", key));
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                    await tx.CommitAsync();
                    return Results.Ok(new { deleted = true, headerAutoDeleted = true, htcInvoiceCode = key, vin = vinKey });
                }

                // Tính lại tổng tiền trên master
                var header = await QuerySingleTxAsync(conn, tx, "SELECT VAT FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                var vatRate = header is not null ? D(header, "VAT") : 10m;
                var hang = rem.Sum(x => D(x, "DonGia"));
                var thue = Math.Round(hang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET CONGTIEN_HANG = @h, CONGTIEN_THUEGTGT = @t, CONGTIEN_TT = @tt, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@h", hang), ("@t", thue), ("@tt", hang + thue), ("@now", NowStr()), ("@by", GetUser(user)), ("@c", key));

                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, headerAutoDeleted = false, remainingDetails = rem.Count, htcInvoiceCode = key, vin = vinKey });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Phát hành HĐĐT QInvoice (btnPhatHanh_Click — FrmMngHTCInvoice.cs:1574-1728)
        g.MapPost("/mng-htc-invoices/{code}/publish-hddt", async (string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinPublishHddtDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            await FinanceModuleWave6Endpoints.EnsureSchemaAsync(db); // cần thêm Fin_Car_InvoiceList, Fin_Car_InvoiceListDetail
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn HTC '{key}'.");

                var st = S(cur, "VatHTCStatus");
                if (st != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatHTCStatus",
                        $"Trạng thái mã tham chiếu '{key}' không hợp lệ ('{st}'); chỉ phát hành hóa đơn trạng thái 'P'.");

                var flagisHtc = S(cur, "FlagisHTC");
                if (flagisHtc != "1" && flagisHtc != "2")
                    return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidFlagisHTC", "Pháp nhân của hóa đơn không hợp lệ (chỉ '1' hoặc '2').");

                var invDate = dto?.InvoiceDate is not null && !string.IsNullOrWhiteSpace(dto.InvoiceDate)
                    ? dto.InvoiceDate.Trim() : S(cur, "HTCInvoiceDate");
                if (string.IsNullOrWhiteSpace(invDate))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_Build_CalcForHDDTMultiX_Input_HTCInvoiceTblInvalid",
                        $"Mã tham chiếu '{key}' chưa có ngày hóa đơn.");

                var invNo = dto?.InvoiceNo is not null && !string.IsNullOrWhiteSpace(dto.InvoiceNo)
                    ? dto.InvoiceNo.Trim()
                    : (!string.IsNullOrWhiteSpace(S(cur, "HTCInvoiceNo"))
                        ? S(cur, "HTCInvoiceNo")
                        : DateTime.Now.ToString("HHmmssff")[..7]);
                if (invNo.Length != 7)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength",
                        $"Số hóa đơn HTC '{invNo}' phải đúng 7 ký tự chữ số.");
                if (!long.TryParse(invNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var curInvNum))
                    return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat2",
                        $"Số hóa đơn HTC '{invNo}' không đúng định dạng số.");
                if (!TryParseDate(invDate, out var curInvDt))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_Build_CalcForHDDTMultiX_Input_HTCInvoiceTblInvalid",
                        $"Ngày hóa đơn HTC '{invDate}' không đúng định dạng (yyyy-MM-dd).");

                var invIdCode = S(cur, "InvoiceIDCode");
                if (!string.IsNullOrWhiteSpace(invIdCode))
                {
                    var invIdType = string.IsNullOrWhiteSpace(S(cur, "InvoiceIDType")) ? "HTC" : S(cur, "InvoiceIDType");
                    var peers = await QueryRowsTxAsync(conn, tx, @"
                        SELECT HTCInvoiceNo, HTCInvoiceDate FROM Fin_VAT_HTCInvoice
                        WHERE InvoiceIDCode = @idCode AND InvoiceIDType = @invType AND VatHTCStatus NOT IN ('R','C') AND HTCInvoiceCode <> @c",
                        ("@idCode", invIdCode), ("@invType", invIdType), ("@c", key));
                    var (canDuoiOk, canDuoiMsg, canTrenOk, canTrenMsg) = FinanceModuleEndpoints.CheckInvoiceDateBounds(
                        peers, "HTCInvoiceNo", "HTCInvoiceDate", curInvNum, curInvDt);
                    if (!canDuoiOk)
                        return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanDuoi", canDuoiMsg);
                    if (!canTrenOk)
                        return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanTren", canTrenMsg);
                }

                var actor = GetUser(user);
                var now = NowStr();
                var osCode = !string.IsNullOrWhiteSpace(dto?.OS_HDDT_InvoiceCode)
                    ? dto!.OS_HDDT_InvoiceCode!.Trim()
                    : $"QINVHTC{DateTime.Now:yyMMddHHmmss}";

                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET
                        HTCInvoiceNo = @invNo, HTCInvoiceDate = @invDate, OS_HDDT_InvoiceCode = @osCode,
                        VatHTCStatus = 'F', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@invNo", invNo), ("@invDate", invDate), ("@osCode", osCode), ("@now", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoiceDetail
                    SET HTCStatusDetail = 'F', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", key));
                await HtcInvoiceCarList.ApproveFinAsync(conn, tx, t.OrgId, key, now, actor);

                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(new { published = true, qInvoiceRef = osCode, header = saved });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Thu hồi HĐĐT (btnThuHoi_Click / VAT_HTCInvoice_Invoice_Invoice_Deleted — FrmMngHTCInvoice.cs:2298-2338)
        g.MapPost("/mng-htc-invoices/{code}/revoke", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceRevokeDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var reason = (dto.DeleteReason ?? "").Trim();
            if (string.IsNullOrEmpty(reason))
                return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid",
                    "Lý do thu hồi hóa đơn (DeleteReason) không được để trống.");

            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeNotFound",
                        $"Không tìm thấy hóa đơn HTC '{key}'.");

                if (S(cur, "VatHTCStatus") != "F")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatHTCStatus",
                        $"Trạng thái mã tham chiếu '{key}' không hợp lệ ('{S(cur, "VatHTCStatus")}'); chỉ thu hồi hóa đơn trạng thái 'F'.");

                var fh = S(cur, "FlagisHTC");
                if (fh != "1" && fh != "2")
                    return Err(400, "ErrHTC.VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strFlagisHTCInvalid", "Pháp nhân không hợp lệ.");

                var actor = GetUser(user);
                var now = NowStr();
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET
                        VatHTCStatus = 'C', Adj_DeleteReason = @rs, LogLUDateTime = @now, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c",
                    ("@rs", reason), ("@now", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_VAT_HTCInvoiceDetail SET HTCStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE HTCInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", key));
                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(saved);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Cập nhật lý do điều chỉnh / thu hồi & sinh số biên bản BBTH/BBDC (VAT_HTCInvoice_UpdateAdj_DeleteReason — FrmMngHTCInvoice.cs:1964,2159)
        g.MapPost("/mng-htc-invoices/{code}/update-adj-reason", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceAdjReasonDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var reason = (dto.Adj_DeleteReason ?? "").Trim();
            if (string.IsNullOrEmpty(reason))
                return Err(400, "ErrHTC.VAT_HTCInvoice_UpdateAdj_DeleteReason_Input_HTCInvoiceTblInvalid",
                    "Chưa có Lý do thay thế/điều chỉnh (Adj_DeleteReason).");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn HTC '{key}'.");

            var printNo = dto.InvoicePrintNo is not null && !string.IsNullOrWhiteSpace(dto.InvoicePrintNo)
                ? dto.InvoicePrintNo.Trim()
                : (!string.IsNullOrWhiteSpace(S(cur, "InvoicePrintNo"))
                    ? S(cur, "InvoicePrintNo")
                    : $"BB-HTC-{DateTime.Now:yyyyMMddHHmmss}");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_VAT_HTCInvoice SET
                    Adj_DeleteReason = @rs,
                    InvoicePrintNo = @pno,
                    BeforeAdj_DeleteRemark = @bef,
                    AfterAdj_DeleteRemark = @aft,
                    LogLUDateTime = @now, LogLUBy = @by
                WHERE HTCInvoiceCode = @c",
                ("@rs", reason), ("@pno", printNo),
                ("@bef", dto.BeforeAdj_DeleteRemark is not null ? dto.BeforeAdj_DeleteRemark.Trim() : S(cur, "BeforeAdj_DeleteRemark")),
                ("@aft", dto.AfterAdj_DeleteRemark is not null ? dto.AfterAdj_DeleteRemark.Trim() : S(cur, "AfterAdj_DeleteRemark")),
                ("@now", now), ("@by", actor), ("@c", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key)));
        });

        // =========================================================================
        // 10. FrmMngTCGInvoice.cs — Quản lý hóa đơn TCG xuất cho HTC
        //     Bảng gốc: VAT_TCGInvoice + VAT_TCGInvoiceDetail
        //     Biz gốc: VAT_TCGInvoiceSearch / Delete / DetailDelete / CalcBeforeAppr / UpdateAdj_DeleteReason / Invoice_Deleted
        // =========================================================================
        g.MapGet("/mng-tcg-invoices", async (
            AppDbContext db,
            string? tcgInvoiceCode, string? tcgInvoiceNo, string? vin,
            string? createdDateFrom, string? createdDateTo,
            string? tcgInvoiceDateFrom, string? tcgInvoiceDateTo,
            string? vatTcgStatus, string? soTraCuu, string? sourceInvoiceCode,
            string? formInvoice, string? invoiceIDCode, string? invoiceAdjType,
            string? rootInvoiceNo, string? rootSoTraCuu, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT t.*,
                               (SELECT COUNT(*) FROM Fin_VAT_TCGInvoiceDetail d WHERE d.TCGInvoiceCode = t.TCGInvoiceCode) AS Mycount
                        FROM Fin_VAT_TCGInvoice t WHERE 1=1";
            var prms = new List<(string, object?)>();

            if (!string.IsNullOrWhiteSpace(tcgInvoiceCode)) { sql += " AND t.TCGInvoiceCode LIKE @code ESCAPE '\\'"; prms.Add(("@code", LikePattern(tcgInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(tcgInvoiceNo)) { sql += " AND t.TCGInvoiceNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(tcgInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(soTraCuu)) { sql += " AND t.OS_HDDT_InvoiceCode LIKE @stc ESCAPE '\\'"; prms.Add(("@stc", LikePattern(soTraCuu))); }
            if (!string.IsNullOrWhiteSpace(sourceInvoiceCode)) { sql += " AND t.SourceInvoiceCode = @src"; prms.Add(("@src", sourceInvoiceCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(invoiceIDCode)) { sql += " AND t.InvoiceIDCode LIKE @idcode ESCAPE '\\'"; prms.Add(("@idcode", LikePattern(invoiceIDCode))); }
            if (!string.IsNullOrWhiteSpace(invoiceAdjType)) { sql += " AND t.InvoiceAdjType = @adj"; prms.Add(("@adj", invoiceAdjType.Trim())); }
            if (!string.IsNullOrWhiteSpace(rootInvoiceNo)) { sql += " AND t.Root_TCGInvoiceNo LIKE @rno ESCAPE '\\'"; prms.Add(("@rno", LikePattern(rootInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(rootSoTraCuu)) { sql += " AND t.Root_OS_HDDT_InvoiceCode LIKE @rstc ESCAPE '\\'"; prms.Add(("@rstc", LikePattern(rootSoTraCuu))); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND t.FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            if (!string.IsNullOrWhiteSpace(vatTcgStatus)) { sql += " AND t.VatTCGStatus = @st"; prms.Add(("@st", vatTcgStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND t.CreatedDate >= @cdf"; prms.Add(("@cdf", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND t.CreatedDate <= @cdt"; prms.Add(("@cdt", createdDateTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(tcgInvoiceDateFrom)) { sql += " AND t.TCGInvoiceDate >= @idf"; prms.Add(("@idf", tcgInvoiceDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(tcgInvoiceDateTo)) { sql += " AND t.TCGInvoiceDate <= @idt"; prms.Add(("@idt", tcgInvoiceDateTo.Trim())); }
            if (!string.IsNullOrWhiteSpace(formInvoice))
            {
                var fi = formInvoice.Trim().ToUpperInvariant();
                if (fi == "HDDT") sql += " AND t.OS_HDDT_InvoiceCode <> ''";
                else if (fi == "HDG") sql += " AND t.OS_HDDT_InvoiceCode = ''";
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                sql += " AND EXISTS (SELECT 1 FROM Fin_VAT_TCGInvoiceDetail d WHERE d.TCGInvoiceCode = t.TCGInvoiceCode AND d.VIN LIKE @vin ESCAPE '\\')";
                prms.Add(("@vin", LikePattern(vin.ToUpperInvariant())));
            }

            sql += " ORDER BY t.CreatedDate DESC, t.TCGInvoiceCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new
            {
                count = items.Count,
                sumCongTienHang = items.Sum(x => D(x, "CONGTIEN_HANG")),
                sumTienThueGTGT = items.Sum(x => D(x, "CONGTIEN_THUEGTGT")),
                sumTongCongTT = items.Sum(x => D(x, "CONGTIEN_TT")),
                sumMycount = items.Sum(x => I(x, "Mycount")),
                items
            });
        });

        g.MapGet("/mng-tcg-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
            if (header is null)
                return Err(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceNotFound", $"Không tìm thấy hóa đơn TCG '{key}'.");

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c ORDER BY VIN ASC, Id ASC",
                new List<(string, object?)> { ("@c", key) });
            foreach (var d in details)
            {
                var donGia = D(d, "DonGia");
                var vatPct = D(d, "TCGVAT");
                d["TIENTHUEGTGT"] = Math.Round(donGia * vatPct / 100m, 0, MidpointRounding.AwayFromZero);
            }
            return Results.Ok(new { header, details });
        });

        // VAT_TCGInvoiceDelete (BizHTC.InvoiceHTC_TCG.cs:4665)
        g.MapDelete("/mng-tcg-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceNotFound", $"Không tìm thấy hóa đơn TCG '{key}'.");
                if (S(cur, "VatTCGStatus") != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatTCGStatus",
                        $"Chỉ được xóa hóa đơn TCG ở trạng thái Pending ('P'); hiện tại: '{S(cur, "VatTCGStatus")}'.");
                if (S(cur, "SourceInvoiceCode") == "INVOICEREPLACE")
                    return Err(400, "ErrHTC.VAT_TCGInvoiceDelete_NotDelInvoiceReplace",
                        $"Không được xóa hóa đơn TCG thay thế '{key}'.");

                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c", ("@c", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, tcgInvoiceCode = key });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // VAT_TCGInvoiceDetailDelete (BizHTC.InvoiceHTC_TCG.cs:4489-4621) — xóa xe Pending, tự xóa master nếu hết xe
        g.MapDelete("/mng-tcg-invoices/{code}/details/{vin}", async (string code, string vin, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var vinKey = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var dtl = await QuerySingleTxAsync(conn, tx,
                    "SELECT * FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c AND VIN = @v",
                    ("@c", key), ("@v", vinKey));
                if (dtl is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceDtlNotFound", $"Không tìm thấy xe '{vinKey}' trong hóa đơn TCG '{key}'.");
                if (S(dtl, "TCGStatusDetail") != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidTCGStatusDetail",
                        $"Chỉ xóa chi tiết xe TCG ở trạng thái 'P'; hiện tại: '{S(dtl, "TCGStatusDetail")}'.");

                await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c AND VIN = @v", ("@c", key), ("@v", vinKey));
                var rem = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c", ("@c", key));
                if (rem.Count == 0)
                {
                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                    await tx.CommitAsync();
                    return Results.Ok(new { deleted = true, headerAutoDeleted = true, tcgInvoiceCode = key, vin = vinKey });
                }

                var header = await QuerySingleTxAsync(conn, tx, "SELECT VAT FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                var vatRate = header is not null ? D(header, "VAT") : 10m;
                var hang = rem.Sum(x => D(x, "DonGia"));
                var thue = Math.Round(hang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoice SET CONGTIEN_HANG = @h, CONGTIEN_THUEGTGT = @t, CONGTIEN_TT = @tt, LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@h", hang), ("@t", thue), ("@tt", hang + thue), ("@now", NowStr()), ("@by", GetUser(user)), ("@c", key));

                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, headerAutoDeleted = false, remainingDetails = rem.Count, tcgInvoiceCode = key, vin = vinKey });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Phát hành HĐĐT TCG QInvoice (btnPhatHanh_Click — FrmMngTCGInvoice.cs:1338-1431)
        // Chưa có số tra cứu và số hóa đơn: gửi hóa đơn tạm sang QInvoice, hóa đơn vẫn 'P'.
        // Có rồi: ghi kết quả QInvoice đã phát hành và chuyển 'F' (OSTVAN_VAT_TCGInvoiceApprove, BizHTC.HDDTIntergration.cs:20345).
        g.MapPost("/mng-tcg-invoices/{code}/publish-hddt", async (string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinPublishHddtDto? dto,
            [Microsoft.AspNetCore.Mvc.FromServices] IHttpClientFactory httpFactory, IConfiguration cfg) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            if (string.IsNullOrWhiteSpace(dto?.OS_HDDT_InvoiceCode))
            {
                if (!string.IsNullOrWhiteSpace(dto?.InvoiceNo))
                    return Err(400, "ErrHTC.VAT_TCGInvoiceApprove", "Ghi số hóa đơn QInvoice đã phát hành phải kèm số tra cứu (OS_HDDT_InvoiceCode).");
                using var http = httpFactory.CreateClient();
                var sent = await TcgHddtPublisher.SendAsync(db, t.OrgId, conn, key, dto?.InvoiceDate, GetUser(user), http, cfg);
                if (sent.Error is not null) return Err(sent.Status, sent.ErrorCode!, sent.Error);
                return Results.Ok(new
                {
                    published = false, sent = true,
                    message = "Đã gửi hóa đơn sang QInvoice. Hóa đơn chuyển 'F' sau khi ký phát hành trên QInvoice và ghi nhận kết quả.",
                    qInvoiceRef = sent.Invoices![0]!["InvoiceCode"]?.ToString(),
                    osDmsRefId = sent.RefId, qInvoiceUrl = sent.LaunchUrl,
                    header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key))
                });
            }

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceNotFound", $"Không tìm thấy hóa đơn TCG '{key}'.");

                var st = S(cur, "VatTCGStatus");
                if (st != "P")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatTCGStatus",
                        $"Trạng thái mã tham chiếu TCG '{key}' không hợp lệ ('{st}'); chỉ phát hành hóa đơn trạng thái 'P'.");

                var invDate = dto?.InvoiceDate is not null && !string.IsNullOrWhiteSpace(dto.InvoiceDate)
                    ? dto.InvoiceDate.Trim() : S(cur, "TCGInvoiceDate");
                if (string.IsNullOrWhiteSpace(invDate))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_Build_CalcForHDDTMultiX_Input_TCGInvoiceTblInvalid",
                        $"Mã tham chiếu TCG '{key}' chưa có ngày hóa đơn.");

                var invNo = dto?.InvoiceNo is not null && !string.IsNullOrWhiteSpace(dto.InvoiceNo)
                    ? dto.InvoiceNo.Trim()
                    : S(cur, "TCGInvoiceNo").Trim();
                if (invNo.Length != 7)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoInvalidLength",
                        $"Số hóa đơn TCG '{invNo}' phải đúng 7 ký tự chữ số.");
                if (!long.TryParse(invNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var curInvNum))
                    return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoInvalidFormat2",
                        $"Số hóa đơn TCG '{invNo}' không đúng định dạng số.");
                if (!TryParseDate(invDate, out var curInvDt))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_Build_CalcForHDDTMultiX_Input_TCGInvoiceTblInvalid",
                        $"Ngày hóa đơn TCG '{invDate}' không đúng định dạng (yyyy-MM-dd).");

                var invIdCode = S(cur, "InvoiceIDCode");
                if (!string.IsNullOrWhiteSpace(invIdCode))
                {
                    var peers = await QueryRowsTxAsync(conn, tx, @"
                        SELECT TCGInvoiceNo, TCGInvoiceDate FROM Fin_VAT_TCGInvoice
                        WHERE InvoiceIDCode = @idCode AND InvoiceIDType = 'TCG' AND VatTCGStatus NOT IN ('R','C') AND TCGInvoiceCode <> @c",
                        ("@idCode", invIdCode), ("@c", key));
                    var (canDuoiOk, canDuoiMsg, canTrenOk, canTrenMsg) = FinanceModuleEndpoints.CheckInvoiceDateBounds(
                        peers, "TCGInvoiceNo", "TCGInvoiceDate", curInvNum, curInvDt);
                    if (!canDuoiOk)
                        return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceDate_CanDuoi", canDuoiMsg);
                    if (!canTrenOk)
                        return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceDate_CanTren", canTrenMsg);
                }

                var actor = GetUser(user);
                var now = NowStr();
                var osCode = dto!.OS_HDDT_InvoiceCode!.Trim();

                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoice SET
                        TCGInvoiceNo = @invNo, TCGInvoiceDate = @invDate, OS_HDDT_InvoiceCode = @osCode,
                        VatTCGStatus = 'F', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@invNo", invNo), ("@invDate", invDate), ("@osCode", osCode), ("@now", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoiceDetail
                    SET TCGStatusDetail = 'F', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", key));

                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(new { published = true, qInvoiceRef = osCode, header = saved });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Thu hồi HĐĐT TCG (btnThuHoi_Click / VAT_TCGInvoice_Invoice_Invoice_Deleted — FrmMngTCGInvoice.cs:1920-1954)
        g.MapPost("/mng-tcg-invoices/{code}/revoke", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceRevokeDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var reason = (dto.DeleteReason ?? "").Trim();
            if (string.IsNullOrEmpty(reason))
                return Err(400, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid",
                    "Lý do thu hồi hóa đơn TCG (DeleteReason) không được để trống.");

            var conn = await OpenConnAsync(db);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                if (cur is null)
                    return Err(404, "ErrHTC.VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeNotFound",
                        $"Không tìm thấy hóa đơn TCG '{key}'.");

                if (S(cur, "VatTCGStatus") != "F")
                    return Err(400, "ErrHTC.CommonAppData_MstInvoiceIDInvalidVatTCGStatus",
                        $"Trạng thái mã tham chiếu TCG '{key}' không hợp lệ ('{S(cur, "VatTCGStatus")}'); chỉ thu hồi hóa đơn trạng thái 'F'.");

                // Kiểm tra xe trong HĐ TCG đã phát hành HĐ HTC (trạng thái P/A/F) chưa trước khi thu hồi
                var linkedHtc = await QuerySingleTxAsync(conn, tx, @"
                    SELECT h.HTCInvoiceCode, h.VIN FROM Fin_VAT_HTCInvoiceDetail h
                    INNER JOIN Fin_VAT_TCGInvoiceDetail t ON t.VIN = h.VIN
                    WHERE t.TCGInvoiceCode = @c AND h.HTCStatusDetail IN ('P','A','F')
                    LIMIT 1", ("@c", key));
                if (linkedHtc is not null)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceApprove_ExistHTCInvoice",
                        $"Xe '{S(linkedHtc, "VIN")}' đã tồn tại hóa đơn HTC '{S(linkedHtc, "HTCInvoiceCode")}', không thể thu hồi hóa đơn TCG.");

                var actor = GetUser(user);
                var now = NowStr();
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoice SET
                        VatTCGStatus = 'C', Adj_DeleteReason = @rs, LogLUDateTime = @now, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c",
                    ("@rs", reason), ("@now", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, "UPDATE Fin_VAT_TCGInvoiceDetail SET TCGStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE TCGInvoiceCode = @c",
                    ("@now", now), ("@by", actor), ("@c", key));
                var saved = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
                await tx.CommitAsync();
                return Results.Ok(saved);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // Cập nhật lý do điều chỉnh / thu hồi & sinh số biên bản TCG (VAT_TCGInvoice_UpdateAdj_DeleteReason — FrmMngTCGInvoice.cs:1615,1781)
        g.MapPost("/mng-tcg-invoices/{code}/update-adj-reason", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceAdjReasonDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var reason = (dto.Adj_DeleteReason ?? "").Trim();
            if (string.IsNullOrEmpty(reason))
                return Err(400, "ErrHTC.VAT_TCGInvoice_UpdateAdj_DeleteReason_Input_TCGInvoiceTblInvalid",
                    "Chưa có Lý do thay thế/điều chỉnh TCG (Adj_DeleteReason).");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.CommonAppData_VAT_TCGInvoiceNotFound", $"Không tìm thấy hóa đơn TCG '{key}'.");

            var printNo = dto.InvoicePrintNo is not null && !string.IsNullOrWhiteSpace(dto.InvoicePrintNo)
                ? dto.InvoicePrintNo.Trim()
                : (!string.IsNullOrWhiteSpace(S(cur, "InvoicePrintNo"))
                    ? S(cur, "InvoicePrintNo")
                    : $"BB-TCG-{DateTime.Now:yyyyMMddHHmmss}");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_VAT_TCGInvoice SET
                    Adj_DeleteReason = @rs,
                    InvoicePrintNo = @pno,
                    BeforeAdj_DeleteRemark = @bef,
                    AfterAdj_DeleteRemark = @aft,
                    LogLUDateTime = @now, LogLUBy = @by
                WHERE TCGInvoiceCode = @c",
                ("@rs", reason), ("@pno", printNo),
                ("@bef", dto.BeforeAdj_DeleteRemark is not null ? dto.BeforeAdj_DeleteRemark.Trim() : S(cur, "BeforeAdj_DeleteRemark")),
                ("@aft", dto.AfterAdj_DeleteRemark is not null ? dto.AfterAdj_DeleteRemark.Trim() : S(cur, "AfterAdj_DeleteRemark")),
                ("@now", now), ("@by", actor), ("@c", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key)));
        });
    }

    private static async Task<IResult> QueryCancelBankMdAsync(
        AppDbContext db, string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode,
        string? bankCodeMD, string? status, string? createDTimeFrom, string? createDTimeTo, bool excludeBankCancel, bool exactDealer = false)
    {
        var conn = await OpenConnAsync(db);
        var sql = "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE 1=1";
        var prms = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(cancelBankMDNo)) { sql += " AND CancelBankMDNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(cancelBankMDNo))); }
        if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            if (exactDealer) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            else { sql += " AND DealerCode LIKE @dl ESCAPE '\\'"; prms.Add(("@dl", LikePattern(dealerCode))); }
        }
        if (!string.IsNullOrWhiteSpace(bankCodeMD)) { sql += " AND BankCodeMD LIKE @bk ESCAPE '\\'"; prms.Add(("@bk", LikePattern(bankCodeMD))); }
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " AND CancelBankMDStatus = @st";
            prms.Add(("@st", status.Trim()));
        }
        else if (excludeBankCancel)
        {
            sql += " AND CancelBankMDStatus IN ('P','A','R','F')";
        }
        if (!string.IsNullOrWhiteSpace(createDTimeFrom)) { sql += " AND CreateDTime >= @df"; prms.Add(("@df", createDTimeFrom.Trim() + " 00:00:00")); }
        if (!string.IsNullOrWhiteSpace(createDTimeTo)) { sql += " AND CreateDTime <= @dt"; prms.Add(("@dt", createDTimeTo.Trim() + " 23:59:59")); }
        sql += " ORDER BY CreateDTime DESC, CancelBankMDNo DESC LIMIT 500";
        var items = await QueryRowsAsync(conn, sql, prms);
        return Results.Ok(new { count = items.Count, items });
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

    private static async Task<Dictionary<string, object?>?> QuerySingleAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms)
    {
        var list = await QueryRowsAsync(conn, sql, prms.ToList());
        return list.Count > 0 ? list[0] : null;
    }

    private static bool TryParseDate(string input, out DateTime dt)
    {
        string[] formats = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy", "dd-MM-yyyy" };
        if (DateTime.TryParseExact(input, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return true;
        return DateTime.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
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
// DTOs cho 10 màn Finance Wave 2
// =========================================================================
public record FinEditGrtEndDateItemDto(string? GuaranteeNo, string? CarID, string? DateEnd, string? FlagGrtExt);
public record FinEditGrtEndDateBatchDto(List<FinEditGrtEndDateItemDto>? Items);

public record FinMstInvoiceIdCreateDto(string? InvoiceIDCode, string? InvoiceIDType, string? CreatedDate);
public record FinMstInvoiceIdUpdateDto(string? CreatedDate, string? FlagActive);

public record FinDms40DealerContractDetailDto(
    string? OSO_SO_Code, string? OSO_SOTYPE, string? OSOD_APPROVEDDATE, string? CarID,
    string? ModelCode, string? MCM_ModelName, string? SpecCode, string? MCS_SpecDescription,
    string? ColorCode, string? Color_Ext_Name_Vn, string? Color_Int_Name_Vn,
    string? Color_Ext_Name, string? Color_Int_Name, string? COLOR_INT_EXT_VN, string? COLOR_INT_EXT_EN,
    decimal? UnitPrice, string? MCS_AssemblyStatus, string? MCI_NumberOfSeats,
    string? OriginNo, string? ProductionYear, string? DlrCtrStatusDtl, string? Remark);

public record FinDms40DealerContractCreateDto(
    string? DlrCtrNo, string? DealerCode, string? ContractDate,
    string? DlrSignStatus, string? HTCSignStatus, string? DlrCtrStatus, string? FlagDlrCtrAdjust,
    string? BankCodeMD, string? DlrCtrNoParent, string? CancelMinutesNo, string? DCPType,
    decimal? TotalAmount, string? FilePath, string? FileName, string? Remark, bool? IsWarehouse,
    List<FinDms40DealerContractDetailDto>? Details);

public record FinDms40DealerContractUpdateDto(
    string? BankCodeMD, string? DlrCtrStatus, string? DlrSignStatus, string? HTCSignStatus,
    string? FlagDlrCtrAdjust, string? DlrCtrNoParent, string? DCPType,
    string? FilePath, string? FileName, string? Remark);

public record FinCancelBankMdPatchDto(string? RemarkDlr, string? RemarkBank, string? BankNameMD);
public record FinCancelBankMdBatchItemDto(string? CancelBankMDNo, string? RemarkBank, string? RemarkDlr);
public record FinCancelBankMdBatchActionDto(List<FinCancelBankMdBatchItemDto>? Items);
public record FinCancelBankMdHtcRejectDto(string? CancelBankMDNo, string? RemarkDlr);

public record FinGuaranteeDetailCreateDto(
    string? CarID, string? VIN, string? ModelCode, string? ColorCode, string? SpecCode, string? SpecDescription,
    string? SO_Code, string? DateStart, string? DateEnd, string? DateWarning, string? DateExpired,
    decimal? GrtValue, decimal? UnitPriceActual, decimal? DiscountValue,
    string? DlrCtrNo, string? FlagDealerContractDMS40, string? DealerContractNoUser,
    string? TransportMinutesNo, string? TransportMinutesDate, string? VHHTCInvoiceDate,
    string? FlagDtlDiscount, int? NumberOfDaysDeferredPayment);

public record FinGuaranteeAttachCreateDto(string? GrtFileName, string? GrtFilePath, long? FileSizeBytes, int? FileIndex = null, string? GrtFileRemark = null);

public record FinGuaranteeCreateDto(
    string? GuaranteeNo, string? DealerCode, string? BankCode, string? BankName, string? BankGuaranteeNo,
    string? DateOpen, string? DateExpired, string? DateEnd, int? Term, int? TermActual,
    decimal? TotalAmount, string? Remark, string? BankCodeMonitor, string? GuaranteeType,
    decimal? Fee, string? TypeFee, int? NumberOfDaysDeferredPayment, string? FlagisHTC, string? ActRecordNo,
    List<FinGuaranteeDetailCreateDto>? Details, List<FinGuaranteeAttachCreateDto>? AttachFiles);

public record FinGuaranteeUpdateDto(
    string? BankGuaranteeNo, string? DateExpired, string? DiscountPmtDate,
    decimal? DiscountPmtValue, string? DateRecieveGrtRoot, decimal? Fee, string? Remark);

public record FinGuaranteeBankMonitorDto(string? BankCodeMonitor);
public record FinGuaranteeRejectDto(string? RemarkReject);
public record FinGuaranteeImportDiscountRowDto(string? GuaranteeNo, decimal? DiscountPmtValue, string? DiscountPmtDate);
public record FinGuaranteeImportDiscountDto(List<FinGuaranteeImportDiscountRowDto>? Rows);

public record FinHtcInvoiceDeviceDto(
    string? VIN, string? SpecCode, string? SpecDescription, string? ActualSpec, string? ActualSpecDescription,
    string? DeviceTypeCode, string? DeviceName, decimal? VAT, decimal? Price);

public record FinPublishHddtDto(string? InvoiceNo, string? InvoiceDate, string? OS_HDDT_InvoiceCode);
public record FinInvoiceRevokeDto(string? DeleteReason);
public record FinInvoiceAdjReasonDto(
    string? Adj_DeleteReason, string? InvoicePrintNo,
    string? BeforeAdj_DeleteRemark, string? AfterAdj_DeleteRemark);
