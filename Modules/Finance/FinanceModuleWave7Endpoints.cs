using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Ngân hàng / Chiết khấu / Giải chấp / Chi phí tài chính — Wave 7 FINAL (16 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (ErrHTC.*), dealer/HTC/bank scoping (kèm fallback SysUsers),
/// transaction + rollback, và partial PUT anti-wipe được cô lập hoàn toàn trong file này.
/// 0 dòng sửa trong Program.cs; chỉ gắn +1 dòng app.MapFinanceWave7Endpoints() trong FinanceModuleEndpoints.cs.
/// </summary>
public static class FinanceModuleWave7Endpoints
{
    private static readonly SemaphoreSlim _wave7SchemaLock = new(1, 1);
    private static volatile bool _wave7SchemaReady;

    private static readonly HashSet<string> ValidBankMonitor2 = new(StringComparer.Ordinal) { "0", "1" };
    private static readonly HashSet<string> ValidBankMonitor3 = new(StringComparer.Ordinal) { "0", "1", "2" };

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
        => DateTime.TryParseExact((raw ?? "").Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
           || DateTime.TryParse((raw ?? "").Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);

    private static IResult CsvResult(string fileName, string[] headers, List<Dictionary<string, object?>> rows)
    {
        var sb = new StringBuilder();
        sb.Append('\ufeff');
        sb.AppendLine(string.Join(",", headers));
        foreach (var r in rows)
        {
            var vals = headers.Select(h =>
            {
                var raw = r.TryGetValue(h, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
                return "\"" + raw.Replace("\"", "\"\"") + "\"";
            });
            sb.AppendLine(string.Join(",", vals));
        }
        return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", fileName);
    }

    public static void MapFinanceWave7Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmBankTransportMinutes.cs (TERP.BankClient) — Biên bản bàn giao xe phía Ngân hàng
        //    Bảng gốc: Car_TransportMinutes, Car_TransportMinutesDetail
        // =========================================================================
        g.MapGet("/bank/transport-minutes", async (
            AppDbContext db, ClaimsPrincipal user,
            string? transportMinutesNo, string? dealerCode, string? transportMinutesStatus,
            string? carId, string? vin, string? soCode, string? dlrCtrNo, string? guaranteeNo,
            string? bankCode, string? bankCodeMonitor,
            string? createdFrom, string? createdTo, string? approveFrom, string? approveTo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT DISTINCT m.TransportMinutesNo, m.DealerCode, m.DLCreatedDateTime, m.DLApprDateTime,
                               m.DLTransportMinutesStatus, m.HTCAppr2DateTime, m.HTCTransportMinutesStatus,
                               m.TransportMinutesStatus, m.FilePath, m.Remark, m.FlagWH, m.LogLUDateTime, m.LogLUBy
                        FROM Fin_Bank_TransportMinutes m
                        LEFT JOIN Fin_Bank_TransportMinutesDetail d ON m.TransportMinutesNo = d.TransportMinutesNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                sql += " AND (d.BankCode = @sbk OR d.BankCodeMonitor = @sbk)";
                prms.Add(("@sbk", scopeBank));
            }
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
            {
                sql += " AND d.BankCodeMonitor = @bm";
                prms.Add(("@bm", bankCodeMonitor.Trim().ToUpperInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(transportMinutesNo)) { sql += " AND m.TransportMinutesNo LIKE @tm ESCAPE '\\'"; prms.Add(("@tm", LikePattern(transportMinutesNo))); }
            if (!string.IsNullOrWhiteSpace(transportMinutesStatus)) { sql += " AND m.TransportMinutesStatus = @st"; prms.Add(("@st", transportMinutesStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND d.SO_Code LIKE @so ESCAPE '\\'"; prms.Add(("@so", LikePattern(soCode))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND d.DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grt ESCAPE '\\'"; prms.Add(("@grt", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.DLCreatedDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.DLCreatedDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(approveFrom)) { sql += " AND m.HTCAppr2DateTime >= @af"; prms.Add(("@af", approveFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(approveTo)) { sql += " AND m.HTCAppr2DateTime <= @at"; prms.Add(("@at", approveTo.Trim() + " 23:59:59")); }
            if (checkWH == true) { sql += " AND m.FlagWH = '1'"; }
            sql += " ORDER BY m.DLCreatedDateTime DESC, m.TransportMinutesNo DESC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            var dtls = await QueryRowsAsync(conn, "SELECT * FROM Fin_Bank_TransportMinutesDetail ORDER BY TransportMinutesNo ASC, Id ASC", new());
            var dtlMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dtls)
            {
                var k = S(d, "TransportMinutesNo");
                if (!dtlMap.TryGetValue(k, out var list)) { list = new(); dtlMap[k] = list; }
                list.Add(d);
            }
            foreach (var m in masters)
            {
                var k = S(m, "TransportMinutesNo");
                m["Details"] = dtlMap.TryGetValue(k, out var dl) ? dl : new List<Dictionary<string, object?>>();
            }
            return Results.Ok(new { count = masters.Count, items = masters });
        });

        g.MapGet("/bank/transport-minutes/export", async (
            AppDbContext db, ClaimsPrincipal user,
            string? transportMinutesNo, string? dealerCode, string? transportMinutesStatus,
            string? carId, string? vin, string? soCode, string? dlrCtrNo, string? guaranteeNo,
            string? bankCode, string? bankCodeMonitor,
            string? createdFrom, string? createdTo, string? approveFrom, string? approveTo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT m.TransportMinutesNo, m.DealerCode, m.DLCreatedDateTime, m.DLApprDateTime, m.HTCAppr2DateTime,
                               m.TransportMinutesStatus, d.CarID, d.VIN, d.ModelCode, d.SpecCode, d.ColorCode, d.EngineNo,
                               d.SO_Code, d.DlrCtrNo, d.DeliveryOrderNo, d.DeliveryEndDate, d.GuaranteeNo, d.BankCode, d.BankCodeMonitor
                        FROM Fin_Bank_TransportMinutes m
                        LEFT JOIN Fin_Bank_TransportMinutesDetail d ON m.TransportMinutesNo = d.TransportMinutesNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank)) { sql += " AND (d.BankCode = @sbk OR d.BankCodeMonitor = @sbk)"; prms.Add(("@sbk", scopeBank)); }
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor)) { sql += " AND d.BankCodeMonitor = @bm"; prms.Add(("@bm", bankCodeMonitor.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(transportMinutesNo)) { sql += " AND m.TransportMinutesNo LIKE @tm ESCAPE '\\'"; prms.Add(("@tm", LikePattern(transportMinutesNo))); }
            if (!string.IsNullOrWhiteSpace(transportMinutesStatus)) { sql += " AND m.TransportMinutesStatus = @st"; prms.Add(("@st", transportMinutesStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND d.SO_Code LIKE @so ESCAPE '\\'"; prms.Add(("@so", LikePattern(soCode))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND d.DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grt ESCAPE '\\'"; prms.Add(("@grt", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.DLCreatedDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.DLCreatedDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(approveFrom)) { sql += " AND m.HTCAppr2DateTime >= @af"; prms.Add(("@af", approveFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(approveTo)) { sql += " AND m.HTCAppr2DateTime <= @at"; prms.Add(("@at", approveTo.Trim() + " 23:59:59")); }
            if (checkWH == true) { sql += " AND m.FlagWH = '1'"; }
            sql += " ORDER BY m.DLCreatedDateTime DESC, m.TransportMinutesNo DESC";
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("bank_transport_minutes.csv",
                new[] { "TransportMinutesNo", "DealerCode", "DLCreatedDateTime", "HTCAppr2DateTime", "TransportMinutesStatus", "CarID", "VIN", "ModelCode", "SO_Code", "DlrCtrNo", "GuaranteeNo", "BankCode", "BankCodeMonitor", "DeliveryEndDate" },
                rows);
        });

        // =========================================================================
        // 2. FrmDeliveryPlan.cs (TERP.BankClient) — Kế hoạch giao xe phía Ngân hàng
        //    Port Rpt_Share_HTCStock03 / _WH
        // =========================================================================
        g.MapGet("/bank/delivery-plan", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? bankCode, string? flagMonitorBank, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var fMonitor = string.IsNullOrWhiteSpace(flagMonitorBank) ? "0" : flagMonitorBank.Trim();
            if (!ValidBankMonitor2.Contains(fMonitor))
                return Err(400, "ErrHTC.Car_DeliveryOrder_Get_InvalidFlagBankCodeMonitor", "Loại bảo lãnh (flagMonitorBank: 0=NH giám sát, 1=NH phát hành) không hợp lệ.");

            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT d.CarID, d.VIN, d.ModelCode AS CCModelCode, d.SpecCode, d.SpecDescription AS CVSpecDescription,
                               d.ColorCode AS CVColorNameVn, d.SO_Code, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.BankGuaranteeNo,
                               d.GuaranteeNo, d.DateStart, d.DateEnd, d.DateExpired, d.GrtValue,
                               COALESCE(doD.DeliveryOutDate, '') AS DeliveryOutDate,
                               COALESCE(doD.DeliveryEndDate, '') AS DeliveryEndDate,
                               COALESCE(doD.TransportMinutesExpectedDate, '') AS TransportMinutesExpectedDate
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee m ON d.GuaranteeNo = m.GuaranteeNo
                        LEFT JOIN Fin_Bank_DeliveryOrderDetail doD ON d.CarID = doD.CarId
                        WHERE m.GuaranteeStatus IN ('A') AND d.GrtDetailStatus IN ('A')";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                if (fMonitor == "0") { sql += " AND m.BankCodeMonitor = @bk"; prms.Add(("@bk", scopeBank)); }
                else { sql += " AND m.BankCode = @bk"; prms.Add(("@bk", scopeBank)); }
            }
            if (checkWH == true) { sql += " AND m.FlagisHTC IN ('1','2')"; }
            sql += " ORDER BY m.DealerCode ASC, d.CarID ASC";

            var rows = await QueryRowsAsync(conn, sql, prms);
            var today = DateTime.Now.Date;
            var endOfWeek = today.AddDays(7 - (int)today.DayOfWeek);
            var items = new List<Dictionary<string, object?>>();
            var byBucket = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["DlvImmediate"] = 0,
                ["DlvThisWeek"] = 0,
                ["DlvNextWeek"] = 0
            };

            foreach (var r in rows)
            {
                var expRaw = S(r, "TransportMinutesExpectedDate");
                if (string.IsNullOrWhiteSpace(expRaw)) expRaw = S(r, "DeliveryEndDate");
                var rangeType = "DlvImmediate";
                var legend = "Giao ngay";
                if (TryParseDate(expRaw, out var expDt))
                {
                    if (expDt.Date <= today.AddDays(1)) { rangeType = "DlvImmediate"; legend = "Giao ngay"; }
                    else if (expDt.Date <= endOfWeek) { rangeType = "DlvThisWeek"; legend = "Trong tuần"; }
                    else { rangeType = "DlvNextWeek"; legend = "Tuần tới"; }
                }
                byBucket[rangeType]++;
                r["DELIVERYRANGETYPE"] = rangeType;
                r["DELIVERY_RANGE_LEGEND"] = legend;
                r["TOTAL1"] = 1;
                items.Add(r);
            }

            return Results.Ok(new
            {
                shareDateTime = NowStr(),
                flagMonitorBank = fMonitor,
                summary = byBucket,
                count = items.Count,
                items
            });
        });

        g.MapGet("/bank/delivery-plan/export", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? bankCode, string? flagMonitorBank, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var fMonitor = string.IsNullOrWhiteSpace(flagMonitorBank) ? "0" : flagMonitorBank.Trim();
            if (!ValidBankMonitor2.Contains(fMonitor))
                return Err(400, "ErrHTC.Car_DeliveryOrder_Get_InvalidFlagBankCodeMonitor", "Loại bảo lãnh (flagMonitorBank) không hợp lệ.");
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);
            var sql = @"SELECT d.CarID, d.VIN, d.ModelCode, d.SpecDescription, d.SO_Code, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.BankGuaranteeNo, d.GuaranteeNo, d.DateEnd
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee m ON d.GuaranteeNo = m.GuaranteeNo
                        WHERE m.GuaranteeStatus = 'A' AND d.GrtDetailStatus = 'A'";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                sql += fMonitor == "0" ? " AND m.BankCodeMonitor = @bk" : " AND m.BankCode = @bk";
                prms.Add(("@bk", scopeBank));
            }
            if (checkWH == true) { sql += " AND m.FlagisHTC IN ('1','2')"; }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("bank_delivery_plan.csv",
                new[] { "CarID", "VIN", "ModelCode", "SpecDescription", "SO_Code", "DealerCode", "BankCode", "BankCodeMonitor", "BankGuaranteeNo", "GuaranteeNo", "DateEnd" },
                rows);
        });

        // =========================================================================
        // 3. FrmMngGrtClaimPM.cs (TERP.BankClient) — Quản lý Công văn đòi nợ / Gia hạn BL phía Ngân hàng
        //    Port SearchGrtClaimExt (Pmt_GrtClaimExt, Pmt_GrtClaimExtDtl)
        // =========================================================================
        g.MapGet("/bank/grt-claim-pm", async (
            AppDbContext db, ClaimsPrincipal user,
            string? grtClaimExtNo, string? dealerCode, string? createdFrom, string? createdTo,
            string? signFrom, string? signTo, string? carId, string? vin,
            string? bankCode, string? bankCodeMonitor, string? guaranteeNo,
            string? bankGuaranteeNo, string? dlrCtrNo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);

            var sql = @"SELECT DISTINCT m.GrtClaimExtNo, m.CreatedDateTime, m.DealerCode, m.DealerCode AS DealerName,
                               m.NumberOfGuaranteeExt, m.TotalCarId_NoStart, m.SignDateTime, m.GrtClaimExtStatus,
                               m.FileSigned, m.EmailSentTo, m.FlagisHTC, m.Remark
                        FROM Fin_Pmt_GrtClaimExt m
                        LEFT JOIN Fin_Pmt_GrtClaimExtDtl d ON m.GrtClaimExtNo = d.GrtClaimExtNo
                        LEFT JOIN Fin_Pmt_Guarantee g ON d.GuaranteeNo = g.GuaranteeNo
                        LEFT JOIN Fin_Pmt_GuaranteeDetail gd ON d.GuaranteeNo = gd.GuaranteeNo AND d.CarID = gd.CarID
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank))
            {
                sql += " AND (d.BankCode = @sbk OR g.BankCodeMonitor = @sbk)";
                prms.Add(("@sbk", scopeBank));
            }
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor)) { sql += " AND g.BankCodeMonitor = @bm"; prms.Add(("@bm", bankCodeMonitor.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(grtClaimExtNo)) { sql += " AND m.GrtClaimExtNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(grtClaimExtNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grt ESCAPE '\\'"; prms.Add(("@grt", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND g.BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND gd.DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(signFrom)) { sql += " AND m.SignDateTime >= @sf"; prms.Add(("@sf", signFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(signTo)) { sql += " AND m.SignDateTime <= @st"; prms.Add(("@st", signTo.Trim() + " 23:59:59")); }
            if (checkWH == true) { sql += " AND m.GrtClaimExtStatus IN ('A','C')"; }
            sql += " ORDER BY m.CreatedDateTime DESC, m.GrtClaimExtNo DESC";

            var masters = await QueryRowsAsync(conn, sql, prms);
            var dtls = await QueryRowsAsync(conn, @"
                SELECT d.*, d.CarID AS CarId,
                       COALESCE(g.BankCodeMonitor, '') AS BankCodeMonitor,
                       COALESCE(g.BankGuaranteeNo, '') AS BankGuaranteeNo,
                       COALESCE(gd.DlrCtrNo, '') AS DlrCtrNo,
                       COALESCE(gd.ModelCode, '') AS ModelCode,
                       COALESCE(gd.SO_Code, '') AS SOCode,
                       COALESCE(gd.UnitPriceActual, 0) AS UnitPriceActual
                FROM Fin_Pmt_GrtClaimExtDtl d
                LEFT JOIN Fin_Pmt_Guarantee g ON d.GuaranteeNo = g.GuaranteeNo
                LEFT JOIN Fin_Pmt_GuaranteeDetail gd ON d.GuaranteeNo = gd.GuaranteeNo AND d.CarID = gd.CarID
                ORDER BY d.GrtClaimExtNo ASC, d.Id ASC", new());
            var dtlMap = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dtls)
            {
                var unit = D(d, "UnitPriceActual");
                var gv = D(d, "GrtValue");
                d["GRT_PERCENT"] = unit > 0 ? Math.Round(gv * 100m / unit, 2) : 0m;
                var k = S(d, "GrtClaimExtNo");
                if (!dtlMap.TryGetValue(k, out var list)) { list = new(); dtlMap[k] = list; }
                list.Add(d);
            }
            foreach (var m in masters)
            {
                var k = S(m, "GrtClaimExtNo");
                var fp = S(m, "FileSigned");
                m["FileName"] = fp.Contains('/') || fp.Contains('\\') ? Path.GetFileName(fp) : fp;
                m["Details"] = dtlMap.TryGetValue(k, out var dl) ? dl : new List<Dictionary<string, object?>>();
            }
            return Results.Ok(new { count = masters.Count, items = masters });
        });

        g.MapGet("/bank/grt-claim-pm/export", async (
            AppDbContext db, ClaimsPrincipal user,
            string? grtClaimExtNo, string? dealerCode, string? createdFrom, string? createdTo,
            string? signFrom, string? signTo, string? carId, string? vin,
            string? bankCode, string? bankCodeMonitor, string? guaranteeNo,
            string? bankGuaranteeNo, string? dlrCtrNo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, bankCode);
            var sql = @"SELECT m.GrtClaimExtNo, m.CreatedDateTime, m.DealerCode, m.DealerCode AS DealerName, m.NumberOfGuaranteeExt, m.TotalCarId_NoStart, m.SignDateTime, m.GrtClaimExtStatus,
                               d.CarID AS CarId, d.VIN, COALESCE(gd.ModelCode,'') AS ModelCode, COALESCE(gd.SO_Code,'') AS SOCode, d.GuaranteeNo, COALESCE(g.BankGuaranteeNo,'') AS BankGuaranteeNo, d.BankCode, COALESCE(g.BankCodeMonitor,'') AS BankCodeMonitor, d.GrtValue, COALESCE(gd.UnitPriceActual,0) AS UnitPriceActual, d.GrtClaimExtStatusDtl
                        FROM Fin_Pmt_GrtClaimExt m
                        LEFT JOIN Fin_Pmt_GrtClaimExtDtl d ON m.GrtClaimExtNo = d.GrtClaimExtNo
                        LEFT JOIN Fin_Pmt_Guarantee g ON d.GuaranteeNo = g.GuaranteeNo
                        LEFT JOIN Fin_Pmt_GuaranteeDetail gd ON d.GuaranteeNo = gd.GuaranteeNo AND d.CarID = gd.CarID
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank)) { sql += " AND (d.BankCode = @sbk OR g.BankCodeMonitor = @sbk)"; prms.Add(("@sbk", scopeBank)); }
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor)) { sql += " AND g.BankCodeMonitor = @bm"; prms.Add(("@bm", bankCodeMonitor.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(grtClaimExtNo)) { sql += " AND m.GrtClaimExtNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(grtClaimExtNo))); }
            if (!string.IsNullOrWhiteSpace(carId)) { sql += " AND d.CarID LIKE @cid ESCAPE '\\'"; prms.Add(("@cid", LikePattern(carId))); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) { sql += " AND d.GuaranteeNo LIKE @grt ESCAPE '\\'"; prms.Add(("@grt", LikePattern(guaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo)) { sql += " AND g.BankGuaranteeNo LIKE @bg ESCAPE '\\'"; prms.Add(("@bg", LikePattern(bankGuaranteeNo))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND gd.DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDateTime >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDateTime <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(signFrom)) { sql += " AND m.SignDateTime >= @sf"; prms.Add(("@sf", signFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(signTo)) { sql += " AND m.SignDateTime <= @st"; prms.Add(("@st", signTo.Trim() + " 23:59:59")); }
            if (checkWH == true) { sql += " AND m.GrtClaimExtStatus IN ('A','C')"; }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("bank_grt_claim_pm.csv",
                new[] { "GrtClaimExtNo", "CreatedDateTime", "DealerCode", "DealerName", "GrtClaimExtStatus", "CarId", "VIN", "GuaranteeNo", "BankGuaranteeNo", "BankCode", "BankCodeMonitor", "GrtValue", "UnitPriceActual", "GrtClaimExtStatusDtl" },
                rows);
        });

        // =========================================================================
        // 4. FrmDuKienDongTienTT.cs — Báo cáo dự kiến dòng tiền thanh toán (HTC only)
        //    Port Rpt_DuKienDongTienTT_New20181115
        // =========================================================================
        g.MapGet("/reports/du-kien-dong-tien-tt", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dateFrom, string? dateTo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var dfStr = string.IsNullOrWhiteSpace(dateFrom) ? DateTime.Now.ToString("yyyy-MM-dd") : dateFrom.Trim();
            var dtStr = string.IsNullOrWhiteSpace(dateTo) ? DateTime.Now.AddDays(60).ToString("yyyy-MM-dd") : dateTo.Trim();
            if (!TryParseDate(dfStr, out var dtFrom) || !TryParseDate(dtStr, out var dtTo))
                return Err(400, "ErrHTC.Rpt_DuKienDongTienTT_InvalidDateInput", "Khoảng ngày kết thúc bảo lãnh không hợp lệ.");
            if (dtFrom.Date > dtTo.Date)
                return Err(400, "ErrHTC.Rpt_DuKienDongTienTT_InvalidDateInput", "Ngày bắt đầu phải nhỏ hơn hoặc bằng ngày kết thúc.");
            if (dtFrom.Date < DateTime.Now.Date)
                return Err(400, "ErrHTC.Rpt_DuKienDongTienTT_InvalidDateInput02", "Ngày kết thúc bảo lãnh phải lớn hơn hoặc bằng ngày hiện tại.");

            var conn = await OpenConnAsync(db);
            var dfIso = dtFrom.ToString("yyyy-MM-dd");
            var dtIso = dtTo.ToString("yyyy-MM-dd");
            var rows = await QueryRowsAsync(conn, @"
                SELECT pgd.CarID AS CarId, pgd.VIN, pg.BankCode, pg.BankCodeMonitor,
                       COALESCE(b1.BankName, pg.BankName, pg.BankCode) AS BankName_BL,
                       COALESCE(b2.BankName, pg.BankCodeMonitor) AS BankName_GS,
                       pgd.SpecCode, pgd.SpecDescription, pgd.ModelCode,
                       pg.DealerCode, pg.GuaranteeNo, pg.DateOpen, pgd.DateExpired, pgd.DateStart, pgd.DateEnd,
                       pgd.UnitPriceActual, pgd.GrtValue AS GuaranteeValue, pgd.GrtValueOrg AS GuaranteeValueOrg,
                       pgd.PMPDAmount_Sum, pgd.PMPDAmount_SumForGuarantee,
                       COALESCE(tm.TransportMinutesNo, '') AS TransportMinutesNo
                FROM Fin_Pmt_GuaranteeDetail pgd
                INNER JOIN Fin_Pmt_Guarantee pg ON pg.GuaranteeNo = pgd.GuaranteeNo
                LEFT JOIN Fin_Mst_Bank b1 ON pg.BankCode = b1.BankCode
                LEFT JOIN Fin_Mst_Bank b2 ON pg.BankCodeMonitor = b2.BankCode
                LEFT JOIN Fin_Bank_TransportMinutesDetail tm ON tm.CarID = pgd.CarID AND tm.TransportMinutesDtlStatus NOT IN ('R','C')
                WHERE pg.GuaranteeStatus NOT IN ('R','C')
                  AND pgd.GrtDetailStatus NOT IN ('R','C')
                  AND UPPER(pg.BankCode) NOT IN ('DEALER','TCGBANK')
                  AND pg.BankCodeMonitor IS NOT NULL AND pg.BankCodeMonitor <> ''
                  AND pgd.DateStart IS NOT NULL AND pgd.DateStart <> ''
                  AND pgd.DateEnd >= @df AND pgd.DateEnd <= @dt
                ORDER BY pg.BankCodeMonitor ASC, pg.BankCode ASC, pgd.DateEnd ASC",
                new() { ("@df", dfIso), ("@dt", dtIso) });

            var details = new List<Dictionary<string, object?>>();
            var sumMap = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                var unitPrice = D(r, "UnitPriceActual");
                var pmtSum = D(r, "PMPDAmount_Sum");
                var pmtGrt = D(r, "PMPDAmount_SumForGuarantee");
                var grtVal = D(r, "GuaranteeValue");
                var pctAccum = unitPrice > 0 ? Math.Round(pmtSum * 100m / unitPrice, 8) : 0m;
                if (pctAccum >= 100m) continue;

                var pctGrt = unitPrice > 0 ? Math.Round(grtVal * 100m / unitPrice, 8) : 0m;
                var noPayment = Math.Max(0m, grtVal - pmtGrt);
                r["PMPPercentAccum"] = pctAccum;
                r["PMPPercentGrt"] = pctGrt;
                r["GuaranteeValueNoPayment"] = noPayment;
                details.Add(r);

                var bk = S(r, "BankCode");
                var bm = S(r, "BankCodeMonitor");
                var grpKey = $"{bm}|{bk}";
                if (!sumMap.TryGetValue(grpKey, out var agg))
                {
                    agg = new Dictionary<string, object?>
                    {
                        ["BankCode"] = bk,
                        ["BankCodeMonitor"] = bm,
                        ["BankName_BL"] = S(r, "BankName_BL"),
                        ["BankName_GS"] = S(r, "BankName_GS"),
                        ["CountCarId"] = 0,
                        ["GuaranteeValue"] = 0m,
                        ["AmountCarid"] = 0m,
                        ["GuaranteeValueNoPayment"] = 0m
                    };
                    sumMap[grpKey] = agg;
                }
                agg["CountCarId"] = I(agg, "CountCarId") + 1;
                agg["GuaranteeValue"] = D(agg, "GuaranteeValue") + grtVal;
                agg["AmountCarid"] = D(agg, "AmountCarid") + unitPrice;
                agg["GuaranteeValueNoPayment"] = D(agg, "GuaranteeValueNoPayment") + noPayment;
            }

            var summary = sumMap.Values.ToList();
            return Results.Ok(new
            {
                generatedAt = NowStr(),
                checkWH = checkWH == true,
                summaryCount = summary.Count,
                detailCount = details.Count,
                summary,
                details
            });
        });

        g.MapGet("/reports/du-kien-dong-tien-tt/export", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dateFrom, string? dateTo, string? mode) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var dfStr = string.IsNullOrWhiteSpace(dateFrom) ? DateTime.Now.ToString("yyyy-MM-dd") : dateFrom.Trim();
            var dtStr = string.IsNullOrWhiteSpace(dateTo) ? DateTime.Now.AddDays(60).ToString("yyyy-MM-dd") : dateTo.Trim();
            if (!TryParseDate(dfStr, out var dtFrom) || !TryParseDate(dtStr, out var dtTo) || dtFrom.Date > dtTo.Date)
                return Err(400, "ErrHTC.Rpt_DuKienDongTienTT_InvalidDateInput", "Khoảng ngày không hợp lệ.");
            if (dtFrom.Date < DateTime.Now.Date)
                return Err(400, "ErrHTC.Rpt_DuKienDongTienTT_InvalidDateInput02", "Ngày kết thúc bảo lãnh phải >= ngày hiện tại.");

            var conn = await OpenConnAsync(db);
            var rows = await QueryRowsAsync(conn, @"
                SELECT pgd.CarID AS CarId, pgd.VIN, pg.DealerCode, pg.GuaranteeNo, pg.BankCode, pg.BankCodeMonitor,
                       pg.DateOpen, pgd.DateExpired, pgd.DateStart, pgd.DateEnd, pgd.SpecCode,
                       pgd.UnitPriceActual, pgd.GrtValue AS GuaranteeValue, pgd.PMPDAmount_Sum, pgd.PMPDAmount_SumForGuarantee
                FROM Fin_Pmt_GuaranteeDetail pgd
                INNER JOIN Fin_Pmt_Guarantee pg ON pg.GuaranteeNo = pgd.GuaranteeNo
                WHERE pg.GuaranteeStatus NOT IN ('R','C') AND pgd.GrtDetailStatus NOT IN ('R','C')
                  AND UPPER(pg.BankCode) NOT IN ('DEALER','TCGBANK')
                  AND pg.BankCodeMonitor <> '' AND pgd.DateStart <> ''
                  AND pgd.DateEnd >= @df AND pgd.DateEnd <= @dt",
                new() { ("@df", dtFrom.ToString("yyyy-MM-dd")), ("@dt", dtTo.ToString("yyyy-MM-dd")) });

            var detailRows = new List<Dictionary<string, object?>>();
            foreach (var r in rows)
            {
                var unit = D(r, "UnitPriceActual");
                var pmt = D(r, "PMPDAmount_Sum");
                var pct = unit > 0 ? Math.Round(pmt * 100m / unit, 2) : 0m;
                if (pct >= 100m) continue;
                r["PMPPercentAccum"] = pct;
                r["GuaranteeValueNoPayment"] = Math.Max(0m, D(r, "GuaranteeValue") - D(r, "PMPDAmount_SumForGuarantee"));
                detailRows.Add(r);
            }
            return CsvResult("du_kien_dong_tien_tt.csv",
                new[] { "CarId", "VIN", "DealerCode", "GuaranteeNo", "BankCode", "BankCodeMonitor", "DateStart", "DateEnd", "UnitPriceActual", "GuaranteeValue", "PMPPercentAccum", "GuaranteeValueNoPayment" },
                detailRows);
        });

        // =========================================================================
        // 5. FrmXeThieuBBBG.cs — Báo cáo xe thiếu Biên bản bàn giao (HTC only)
        //    Port ReportXethieuBBBG (mySql_Rpt_BaoCaoXeThieuBBBG_New20190227)
        // =========================================================================
        g.MapGet("/reports/xe-thieu-bbbg", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dateReportTo, string? dealerCodeReject) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var reportDateStr = string.IsNullOrWhiteSpace(dateReportTo) ? DateTime.Now.ToString("yyyy-MM-dd") : dateReportTo.Trim();
            if (!TryParseDate(reportDateStr, out var rptDt))
                return Err(400, "ErrHTC.Rpt_BaoCaoXeThieuBBBG", "Ngày báo cáo (dateReportTo) không hợp lệ.");

            var rejectDealer = string.IsNullOrWhiteSpace(dealerCodeReject) ? "VS056" : dealerCodeReject.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var rptIso = rptDt.ToString("yyyy-MM-dd");

            var tmCars = await QueryRowsAsync(conn, @"
                SELECT DISTINCT d.CarID
                FROM Fin_Bank_TransportMinutesDetail d
                INNER JOIN Fin_Bank_TransportMinutes m ON m.TransportMinutesNo = d.TransportMinutesNo
                WHERE m.TransportMinutesStatus = 'A' AND d.TransportMinutesDtlStatus = 'A'
                  AND m.HTCAppr2DateTime <= @dt",
                new() { ("@dt", rptIso + " 23:59:59") });
            var hasBbbg = tmCars.Select(x => S(x, "CarID")).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var deliveries = await QueryRowsAsync(conn, @"
                SELECT DlvMnNo, RefOrdNo, DealerCode, VIN, CarID, TranspReqType, TransporterCode,
                       DlvStartDate, DlvEndDate, DeliveryExpectedDate, ExpectedDays, FDlvMnStatus, TDlvMnStatus
                FROM Fin_Sto_DlvMinutes
                WHERE FDlvMnStatus NOT IN ('R','C') AND TDlvMnStatus NOT IN ('R','C')
                  AND TranspReqType = 'CARTRANSPORT'
                  AND DlvStartDate <> '' AND DlvStartDate <= @dt
                  AND UPPER(DealerCode) <> @rej
                ORDER BY DealerCode ASC, DlvMnNo ASC",
                new() { ("@dt", rptIso + " 23:59:59"), ("@rej", rejectDealer) });

            var details = new List<Dictionary<string, object?>>();
            var byDealer = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in deliveries)
            {
                var cid = S(d, "CarID");
                if (hasBbbg.Contains(cid)) continue;

                var dlvEndRaw = S(d, "DlvEndDate");
                var dlvStartRaw = S(d, "DlvStartDate");
                var expDays = I(d, "ExpectedDays");
                DateTime xnbDt;
                if (TryParseDate(dlvEndRaw, out var endDt)) xnbDt = endDt.Date.AddDays(2);
                else if (TryParseDate(dlvStartRaw, out var stDt)) xnbDt = stDt.Date.AddDays(expDays + 2);
                else xnbDt = rptDt.Date;

                var delayDays = Math.Max(0, (int)(rptDt.Date - xnbDt).TotalDays);
                var inQuota = xnbDt > rptDt.Date ? 1 : 0;
                d["XNBBBGDK"] = xnbDt.ToString("yyyy-MM-dd");
                d["SoNgayChamBBBG"] = delayDays;
                d["TTChamBBBG"] = inQuota;
                d["DATERPT"] = rptIso;
                details.Add(d);

                var dl = S(d, "DealerCode");
                if (!byDealer.TryGetValue(dl, out var agg))
                {
                    agg = new Dictionary<string, object?>
                    {
                        ["DealerCode"] = dl,
                        ["DealerName"] = $"Đại lý {dl}",
                        ["AREANAMEDEALER"] = "Miền Bắc",
                        ["HTCSTAFFINCHARGE"] = "HTC-Staff",
                        ["TONGSOVIN"] = 0,
                        ["SOVINCHAMTRONGDINHMUC"] = 0,
                        ["DAYS_RANGEBBBG_1_2"] = 0,
                        ["DAYS_RANGEBBBG_3_6"] = 0,
                        ["DAYS_RANGEBBBG_7_10"] = 0,
                        ["DAYS_RANGEBBBG_11_15"] = 0,
                        ["DAYS_RANGEBBBG_15"] = 0,
                        ["TONGCHAMBBBG"] = 0,
                        ["TONGSONGAYCHAMTHEODAILY"] = 0
                    };
                    byDealer[dl] = agg;
                }
                agg["TONGSOVIN"] = I(agg, "TONGSOVIN") + 1;
                if (inQuota == 1)
                {
                    agg["SOVINCHAMTRONGDINHMUC"] = I(agg, "SOVINCHAMTRONGDINHMUC") + 1;
                }
                else
                {
                    agg["TONGCHAMBBBG"] = I(agg, "TONGCHAMBBBG") + 1;
                    agg["TONGSONGAYCHAMTHEODAILY"] = I(agg, "TONGSONGAYCHAMTHEODAILY") + delayDays;
                    if (delayDays <= 2) agg["DAYS_RANGEBBBG_1_2"] = I(agg, "DAYS_RANGEBBBG_1_2") + 1;
                    else if (delayDays <= 6) agg["DAYS_RANGEBBBG_3_6"] = I(agg, "DAYS_RANGEBBBG_3_6") + 1;
                    else if (delayDays <= 10) agg["DAYS_RANGEBBBG_7_10"] = I(agg, "DAYS_RANGEBBBG_7_10") + 1;
                    else if (delayDays <= 15) agg["DAYS_RANGEBBBG_11_15"] = I(agg, "DAYS_RANGEBBBG_11_15") + 1;
                    else agg["DAYS_RANGEBBBG_15"] = I(agg, "DAYS_RANGEBBBG_15") + 1;
                }
            }

            var summary = byDealer.Values.ToList();
            return Results.Ok(new { dateReportTo = rptIso, dealerCodeReject = rejectDealer, summaryCount = summary.Count, detailCount = details.Count, summary, details });
        });

        g.MapGet("/reports/xe-thieu-bbbg/export", async (AppDbContext db, ClaimsPrincipal user, string? dateReportTo) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var reportDateStr = string.IsNullOrWhiteSpace(dateReportTo) ? DateTime.Now.ToString("yyyy-MM-dd") : dateReportTo.Trim();
            if (!TryParseDate(reportDateStr, out var rptDt))
                return Err(400, "ErrHTC.Rpt_BaoCaoXeThieuBBBG", "Ngày báo cáo không hợp lệ.");

            var conn = await OpenConnAsync(db);
            var rows = await QueryRowsAsync(conn, @"
                SELECT d.DlvMnNo, d.RefOrdNo, d.DealerCode, d.VIN, d.CarID, d.DlvStartDate, d.DlvEndDate, d.ExpectedDays
                FROM Fin_Sto_DlvMinutes d
                WHERE d.FDlvMnStatus NOT IN ('R','C') AND d.TDlvMnStatus NOT IN ('R','C') AND d.TranspReqType = 'CARTRANSPORT'
                  AND d.DlvStartDate <= @dt AND UPPER(d.DealerCode) <> 'VS056'
                  AND NOT EXISTS (
                      SELECT 1 FROM Fin_Bank_TransportMinutesDetail tmd
                      INNER JOIN Fin_Bank_TransportMinutes tm ON tm.TransportMinutesNo = tmd.TransportMinutesNo
                      WHERE tmd.CarID = d.CarID AND tm.TransportMinutesStatus = 'A' AND tmd.TransportMinutesDtlStatus = 'A'
                  )",
                new() { ("@dt", rptDt.ToString("yyyy-MM-dd") + " 23:59:59") });
            return CsvResult("bao_cao_xe_thieu_bbbg_chi_tiet.csv",
                new[] { "DlvMnNo", "RefOrdNo", "DealerCode", "VIN", "CarID", "DlvStartDate", "DlvEndDate", "ExpectedDays" },
                rows);
        });

        // =========================================================================
        // 6. FrmUpdatePenaltyPmtDelayReal.cs — Cập nhật phạt chậm TT thực tế (HTC only)
        //    Port Ord_SalesOrder_UpdatePenalizeActual_New20181115
        // =========================================================================
        g.MapGet("/penalty-pmt-delay/update-real", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? soCode) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var conn = await OpenConnAsync(db);
            var sql = @"SELECT Id, SOCode, DealerCode, TotalApprovedQuantity, TotalUnitPriceActual,
                               TotalDatePenalty, MDC_PenaltyPercent, AmountPenaltyTTC, PenalizeActual,
                               FlagEarlyCancel, FlagPmtDelayDone, LogLUDateTime, LogLUBy
                        FROM Fin_Rpt_PenaltyPmtDelay WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(soCode)) { sql += " AND SOCode LIKE @so ESCAPE '\\'"; prms.Add(("@so", LikePattern(soCode))); }
            sql += " ORDER BY SOCode ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/penalty-pmt-delay/update-real", async (AppDbContext db, ClaimsPrincipal user, FinUpdatePenaltyRealDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null)
                return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_SalesOrderTblNotFound", "Danh sách cập nhật (Items) không được null.");
            if (dto.Items.Count == 0)
                return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_SalesOrderTblInvalid", "Danh sách cập nhật phải có ít nhất 1 dòng.");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in dto.Items)
            {
                var dl = (it.DealerCode ?? "").Trim().ToUpperInvariant();
                var so = (it.SOCode ?? "").Trim();
                if (string.IsNullOrEmpty(dl) || string.IsNullOrEmpty(so))
                    return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_SalesOrderTblInvalid", "DealerCode và SOCode không được để trống.");
                if (!seen.Add($"{dl}|{so}"))
                    return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_SalesOrderTblInvalid", $"Mã đại lý '{dl}', số ĐH '{so}' bị trùng trong danh sách.");
                if (!it.PenalizeActual.HasValue || it.PenalizeActual.Value < 0m || it.PenalizeActual.Value != decimal.Truncate(it.PenalizeActual.Value))
                    return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_InvalidValue", $"Số tiền phạt TTC thực tế của '{so}' phải là số nguyên >= 0.");
            }

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var updated = new List<Dictionary<string, object?>>();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var dl = it.DealerCode!.Trim().ToUpperInvariant();
                    var so = it.SOCode!.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", so));
                    if (cur is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual", $"Không tìm thấy đơn hàng '{so}' trong bảng phạt chậm thanh toán.");
                    }
                    if (!string.Equals(S(cur, "DealerCode"), dl, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.Ord_SalesOrder_UpdatePenalizeActual_Input_InvalidDealer", $"Đơn hàng '{so}' thuộc đại lý '{S(cur, "DealerCode")}', không khớp '{dl}'.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_Rpt_PenaltyPmtDelay SET PenalizeActual = @pa, LogLUDateTime = @now, LogLUBy = @by
                        WHERE SOCode = @so",
                        ("@pa", it.PenalizeActual!.Value), ("@now", now), ("@by", actor), ("@so", so));
                    var row = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_Rpt_PenaltyPmtDelay WHERE SOCode = @so", ("@so", so));
                    if (row is not null) updated.Add(row);
                }
                await tx.CommitAsync();
                return Results.Ok(new { updatedCount = updated.Count, items = updated });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // =========================================================================
        // 7 & 8. FrmReq_PaymentDiscount.cs & FrmMngReq_PaymentDiscount.cs — Đề nghị chiết khấu thanh toán
        //        Bảng gốc: Req_PaymentDiscount, Req_PaymentDiscountDtl
        // =========================================================================
        g.MapGet("/req-payment-discount/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { paymentDiscountNo = $"PDC.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/req-payment-discount/eligible-cars", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? dateEndFrom, string? dateEndTo,
            string? dateExpiredFrom, string? dateExpiredTo) =>
        {
            await EnsureSchemaAsync(db);
            var dfEnd = string.IsNullOrWhiteSpace(dateEndFrom) ? DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd") : dateEndFrom.Trim();
            var dtEnd = string.IsNullOrWhiteSpace(dateEndTo) ? DateTime.Now.AddDays(30).ToString("yyyy-MM-dd") : dateEndTo.Trim();
            var dfExp = string.IsNullOrWhiteSpace(dateExpiredFrom) ? dfEnd : dateExpiredFrom.Trim();
            var dtExp = string.IsNullOrWhiteSpace(dateExpiredTo) ? DateTime.Now.AddDays(90).ToString("yyyy-MM-dd") : dateExpiredTo.Trim();

            if (!TryParseDate(dfEnd, out var d1)) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateEndFrom", "Ngày kết thúc BL từ không hợp lệ.");
            if (!TryParseDate(dtEnd, out var d2)) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateEndTo", "Ngày kết thúc BL đến không hợp lệ.");
            if (!TryParseDate(dfExp, out var d3)) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateExpiredFrom", "Ngày hết hạn BL từ không hợp lệ.");
            if (!TryParseDate(dtExp, out var d4)) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateExpiredTo", "Ngày hết hạn BL đến không hợp lệ.");
            if (d1.Date > d3.Date) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateExpiredFrom", "DateEndFrom không được lớn hơn DateExpiredFrom.");
            if (d2.Date > d4.Date) return Err(400, "ErrHTC.CarCarGet_ForReqPaymentDiscount_InvalidDateExpiredTo", "DateEndTo không được lớn hơn DateExpiredTo.");

            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT m.DealerCode, d.GuaranteeNo, m.BankGuaranteeNo, m.DateOpen, m.BankCode,
                               d.SpecDescription, d.SO_Code AS SOCode, d.CarID AS CarId, d.VIN,
                               m.DateEnd AS PG_DateEnd, '0' AS FlagGuaranteeCarCancel,
                               d.UnitPriceActual, d.GrtValue AS GuaranteeValue,
                               d.DateStart, m.Term, d.DateEnd, d.DateExpired
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee m ON d.GuaranteeNo = m.GuaranteeNo
                        WHERE m.GuaranteeStatus IN ('A','F') AND d.GrtDetailStatus IN ('A','F')
                          AND d.DateEnd >= @df AND d.DateEnd <= @dt
                          AND d.DateExpired >= @ef AND d.DateExpired <= @et
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_Req_PaymentDiscountDtl pdd
                              INNER JOIN Fin_Req_PaymentDiscount pd ON pd.PaymentDiscountNo = pdd.PaymentDiscountNo
                              WHERE pdd.VIN = d.VIN AND pd.PmtDctStatus <> 'C'
                          )";
            var prms = new List<(string, object?)>
            {
                ("@df", d1.ToString("yyyy-MM-dd")), ("@dt", d2.ToString("yyyy-MM-dd")),
                ("@ef", d3.ToString("yyyy-MM-dd")), ("@et", d4.ToString("yyyy-MM-dd"))
            };
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            sql += " ORDER BY d.DateExpired ASC, d.CarID ASC";

            var rows = await QueryRowsAsync(conn, sql, prms);
            foreach (var r in rows)
            {
                var gv = D(r, "GuaranteeValue");
                var p1Amt = Math.Round(gv * 0.5m, 0);
                var p1Pct = 1.5m;
                var p1Price = Math.Round(p1Amt * p1Pct / 100m, 0);
                r["PaymentEndDatePhase1"] = DateTime.Now.ToString("yyyy-MM-dd");
                r["AmountPhase1"] = p1Amt;
                r["DiscountDateNumberPhase1"] = 10;
                r["DiscountPercentPhase1"] = p1Pct;
                r["DiscountPricePhase1"] = p1Price;
                r["PaymentEndDatePhase2"] = "";
                r["AmountPhase2"] = 0m;
                r["DiscountDateNumberPhase2"] = 0;
                r["DiscountPercentPhase2"] = 0m;
                r["DiscountPricePhase2"] = 0m;
                r["PaymentEndDatePhase3"] = "";
                r["AmountPhase3"] = 0m;
                r["DiscountDateNumberPhase3"] = 0;
                r["DiscountPercentPhase3"] = 0m;
                r["DiscountPricePhase3"] = 0m;
                r["TotalAmount"] = p1Amt;
                r["TotalDiscountPrice"] = p1Price;
            }
            return Results.Ok(new { count = rows.Count, items = rows });
        });

        g.MapGet("/req-payment-discount", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentDiscountNo, string? dealerCode, string? pmtDctStatus,
            string? dlrSignStatus, string? htcSignStatus, string? vin,
            string? createFrom, string? createTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT DISTINCT m.PaymentDiscountNo, m.DealerCode, m.CreateDTime, m.CreateBy,
                               m.PmtDctStatus, m.DlrSignStatus, m.HTCSignStatus,
                               m.HTCApprDTime, m.HTCApprBy, m.DlrSignDTime, m.DlrSignBy,
                               m.HTCSignDTime, m.HTCSignBy, m.CancelDTime, m.CancelBy,
                               m.RejectDTime, m.RejectBy, m.RejectReason, m.CA_Subject, m.CA_Issuer,
                               m.TotalAmount, m.TotalDiscountPrice, m.Remark
                        FROM Fin_Req_PaymentDiscount m
                        LEFT JOIN Fin_Req_PaymentDiscountDtl d ON m.PaymentDiscountNo = d.PaymentDiscountNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentDiscountNo)) { sql += " AND m.PaymentDiscountNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(paymentDiscountNo))); }
            if (!string.IsNullOrWhiteSpace(pmtDctStatus)) { sql += " AND m.PmtDctStatus = @ps"; prms.Add(("@ps", pmtDctStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) { sql += " AND m.DlrSignStatus = @ds"; prms.Add(("@ds", dlrSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) { sql += " AND m.HTCSignStatus = @hs"; prms.Add(("@hs", htcSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createFrom)) { sql += " AND m.CreateDTime >= @cf"; prms.Add(("@cf", createFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createTo)) { sql += " AND m.CreateDTime <= @ct"; prms.Add(("@ct", createTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY m.CreateDTime DESC, m.PaymentDiscountNo DESC";

            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/req-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy đề nghị chiết khấu '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(master, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/req-payment-discount", async (AppDbContext db, ClaimsPrincipal user, FinReqPaymentDiscountSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlNotFound", "Danh sách chi tiết xe chiết khấu thanh toán không được rỗng.");

            var conn = await OpenConnAsync(db);
            var resolvedDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dto.DealerCode);
            var dealerCode = !string.IsNullOrWhiteSpace(dto.DealerCode) ? dto.DealerCode.Trim().ToUpperInvariant() : (resolvedDealer ?? "");
            if (string.IsNullOrWhiteSpace(dealerCode) || dealerCode == "__NO_DEALER_CLAIM__")
                return Err(400, "ErrHTC.Req_PaymentDiscount_Save", "Mã đại lý (DealerCode) không được để trống.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dealerCode);
            if (dlErr is not null) return dlErr;

            var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dto.Details)
            {
                var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(v) || !seenVin.Add(v))
                    return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid", $"VIN rỗng hoặc bị trùng trong chi tiết: '{v}'.");
                if ((d.TotalAmount ?? 0m) < 0m || (d.TotalDiscountPrice ?? 0m) < 0m)
                    return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid", $"Số tiền thanh toán / chiết khấu của VIN '{v}' không hợp lệ.");
            }

            var no = string.IsNullOrWhiteSpace(dto.PaymentDiscountNo)
                ? $"PDC.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}"
                : dto.PaymentDiscountNo.Trim().ToUpperInvariant();
            var dup = await QuerySingleAsync(conn, "SELECT PaymentDiscountNo FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", no));
            if (dup is not null)
                return Err(409, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountExist", $"Đề nghị chiết khấu '{no}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            var totAmt = dto.Details.Sum(x => x.TotalAmount ?? ((x.AmountPhase1 ?? 0m) + (x.AmountPhase2 ?? 0m) + (x.AmountPhase3 ?? 0m)));
            var totDisc = dto.Details.Sum(x => x.TotalDiscountPrice ?? ((x.DiscountPricePhase1 ?? 0m) + (x.DiscountPricePhase2 ?? 0m) + (x.DiscountPricePhase3 ?? 0m)));

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_Req_PaymentDiscount
                    (PaymentDiscountNo, DealerCode, CreateDTime, CreateBy, PmtDctStatus, DlrSignStatus, HTCSignStatus,
                     TotalAmount, TotalDiscountPrice, Remark, LogLUDateTime, LogLUBy)
                    VALUES (@no, @dl, @now, @by, 'NS', 'P', 'P', @ta, @td, @rm, @now, @by)",
                    ("@no", no), ("@dl", dealerCode), ("@now", now), ("@by", actor),
                    ("@ta", totAmt), ("@td", totDisc), ("@rm", dto.Remark?.Trim() ?? ""));

                foreach (var d in dto.Details)
                {
                    var p1Amt = d.AmountPhase1 ?? 0m;
                    var p2Amt = d.AmountPhase2 ?? 0m;
                    var p3Amt = d.AmountPhase3 ?? 0m;
                    var p1Disc = d.DiscountPricePhase1 ?? Math.Round(p1Amt * (d.DiscountPercentPhase1 ?? 0m) / 100m, 0);
                    var p2Disc = d.DiscountPricePhase2 ?? Math.Round(p2Amt * (d.DiscountPercentPhase2 ?? 0m) / 100m, 0);
                    var p3Disc = d.DiscountPricePhase3 ?? Math.Round(p3Amt * (d.DiscountPercentPhase3 ?? 0m) / 100m, 0);
                    var rowTot = d.TotalAmount ?? (p1Amt + p2Amt + p3Amt);
                    var rowDisc = d.TotalDiscountPrice ?? (p1Disc + p2Disc + p3Disc);

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_Req_PaymentDiscountDtl
                        (PaymentDiscountNo, DealerCode, GuaranteeNo, BankGuaranteeNo, DateOpen, BankCode, SpecDescription,
                         SO_Code, CarID, VIN, PG_DateEnd, FlagGuaranteeCarCancel, UnitPriceActual, GuaranteeValue,
                         DateStart, Term, DateEnd,
                         PaymentEndDatePhase1, AmountPhase1, DiscountDateNumberPhase1, DiscountPercentPhase1, DiscountPricePhase1,
                         PaymentEndDatePhase2, AmountPhase2, DiscountDateNumberPhase2, DiscountPercentPhase2, DiscountPricePhase2,
                         PaymentEndDatePhase3, AmountPhase3, DiscountDateNumberPhase3, DiscountPercentPhase3, DiscountPricePhase3,
                         TotalAmount, TotalDiscountPrice, LogLUDateTime, LogLUBy)
                        VALUES (@no, @dl, @grt, @bgn, @do, @bk, @sp, @so, @cid, @vin, @pge, @fgc, @up, @gv,
                                @ds, @tm, @de,
                                @pe1, @a1, @dn1, @dp1, @dr1,
                                @pe2, @a2, @dn2, @dp2, @dr2,
                                @pe3, @a3, @dn3, @dp3, @dr3,
                                @ta, @td, @now, @by)",
                        ("@no", no), ("@dl", dealerCode),
                        ("@grt", d.GuaranteeNo?.Trim() ?? ""), ("@bgn", d.BankGuaranteeNo?.Trim() ?? ""),
                        ("@do", d.DateOpen?.Trim() ?? ""), ("@bk", d.BankCode?.Trim() ?? ""),
                        ("@sp", d.SpecDescription?.Trim() ?? ""), ("@so", d.SOCode?.Trim() ?? ""),
                        ("@cid", string.IsNullOrWhiteSpace(d.CarId) ? d.VIN!.Trim().ToUpperInvariant() : d.CarId.Trim()),
                        ("@vin", d.VIN!.Trim().ToUpperInvariant()), ("@pge", d.PG_DateEnd?.Trim() ?? ""),
                        ("@fgc", string.IsNullOrWhiteSpace(d.FlagGuaranteeCarCancel) ? "0" : d.FlagGuaranteeCarCancel.Trim()),
                        ("@up", d.UnitPriceActual ?? 0m), ("@gv", d.GuaranteeValue ?? 0m),
                        ("@ds", d.DateStart?.Trim() ?? ""), ("@tm", d.Term ?? 0), ("@de", d.DateEnd?.Trim() ?? ""),
                        ("@pe1", d.PaymentEndDatePhase1?.Trim() ?? ""), ("@a1", p1Amt), ("@dn1", d.DiscountDateNumberPhase1 ?? 0), ("@dp1", d.DiscountPercentPhase1 ?? 0m), ("@dr1", p1Disc),
                        ("@pe2", d.PaymentEndDatePhase2?.Trim() ?? ""), ("@a2", p2Amt), ("@dn2", d.DiscountDateNumberPhase2 ?? 0), ("@dp2", d.DiscountPercentPhase2 ?? 0m), ("@dr2", p2Disc),
                        ("@pe3", d.PaymentEndDatePhase3?.Trim() ?? ""), ("@a3", p3Amt), ("@dn3", d.DiscountDateNumberPhase3 ?? 0), ("@dp3", d.DiscountPercentPhase3 ?? 0m), ("@dr3", p3Disc),
                        ("@ta", rowTot), ("@td", rowDisc), ("@now", now), ("@by", actor));
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", no));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no ORDER BY Id ASC", new() { ("@no", no) });
            return Results.Created($"/api/fin/req-payment-discount/{Uri.EscapeDataString(no)}", new { master, details });
        });

        g.MapPut("/req-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinReqPaymentDiscountSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy đề nghị chiết khấu '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "P")
                return Err(400, "ErrHTC.Req_PaymentDiscount_Save_InvalidDlrSignStatus", "Chỉ được cập nhật đề nghị chiết khấu ở trạng thái NS / P / P.");

            if (dto.Details is not null && dto.Details.Count > 0)
            {
                var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in dto.Details)
                {
                    var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(v) || !seenVin.Add(v))
                        return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid", $"VIN rỗng hoặc bị trùng trong chi tiết: '{v}'.");
                    if ((d.UnitPriceActual ?? 0m) < 0m || (d.GuaranteeValue ?? 0m) < 0m ||
                        (d.AmountPhase1 ?? 0m) < 0m || (d.DiscountPricePhase1 ?? 0m) < 0m ||
                        (d.AmountPhase2 ?? 0m) < 0m || (d.DiscountPricePhase2 ?? 0m) < 0m ||
                        (d.AmountPhase3 ?? 0m) < 0m || (d.DiscountPricePhase3 ?? 0m) < 0m ||
                        (d.TotalAmount ?? 0m) < 0m || (d.TotalDiscountPrice ?? 0m) < 0m)
                        return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid", $"Số tiền thanh toán / chiết khấu của VIN '{v}' không được âm.");
                }
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var totAmt = D(cur, "TotalAmount");
                var totDisc = D(cur, "TotalDiscountPrice");
                if (dto.Details is not null && dto.Details.Count > 0)
                {
                    var oldRows = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no", ("@no", key));
                    var oldByVin = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var r in oldRows)
                    {
                        var ov = S(r, "VIN").Trim().ToUpperInvariant();
                        if (!string.IsNullOrEmpty(ov) && !oldByVin.ContainsKey(ov)) oldByVin[ov] = r;
                    }

                    await ExecTxAsync(conn, tx, "DELETE FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no", ("@no", key));
                    totAmt = 0m;
                    totDisc = 0m;
                    foreach (var d in dto.Details)
                    {
                        var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                        oldByVin.TryGetValue(v, out var old);

                        var p1Amt = d.AmountPhase1 ?? (old is not null ? D(old, "AmountPhase1") : 0m);
                        var p1Days = d.DiscountDateNumberPhase1 ?? (old is not null ? I(old, "DiscountDateNumberPhase1") : 0);
                        var p1Pct = d.DiscountPercentPhase1 ?? (old is not null ? D(old, "DiscountPercentPhase1") : 0m);
                        var p1Disc = d.DiscountPricePhase1 ?? ((d.AmountPhase1.HasValue || d.DiscountPercentPhase1.HasValue || old is null)
                            ? Math.Round(p1Amt * p1Pct / 100m, 0)
                            : D(old, "DiscountPricePhase1"));

                        var p2Amt = d.AmountPhase2 ?? (old is not null ? D(old, "AmountPhase2") : 0m);
                        var p2Days = d.DiscountDateNumberPhase2 ?? (old is not null ? I(old, "DiscountDateNumberPhase2") : 0);
                        var p2Pct = d.DiscountPercentPhase2 ?? (old is not null ? D(old, "DiscountPercentPhase2") : 0m);
                        var p2Disc = d.DiscountPricePhase2 ?? ((d.AmountPhase2.HasValue || d.DiscountPercentPhase2.HasValue || old is null)
                            ? Math.Round(p2Amt * p2Pct / 100m, 0)
                            : D(old, "DiscountPricePhase2"));

                        var p3Amt = d.AmountPhase3 ?? (old is not null ? D(old, "AmountPhase3") : 0m);
                        var p3Days = d.DiscountDateNumberPhase3 ?? (old is not null ? I(old, "DiscountDateNumberPhase3") : 0);
                        var p3Pct = d.DiscountPercentPhase3 ?? (old is not null ? D(old, "DiscountPercentPhase3") : 0m);
                        var p3Disc = d.DiscountPricePhase3 ?? ((d.AmountPhase3.HasValue || d.DiscountPercentPhase3.HasValue || old is null)
                            ? Math.Round(p3Amt * p3Pct / 100m, 0)
                            : D(old, "DiscountPricePhase3"));

                        var rowTot = d.TotalAmount ?? (p1Amt + p2Amt + p3Amt);
                        var rowDisc = d.TotalDiscountPrice ?? (p1Disc + p2Disc + p3Disc);
                        if (rowTot < 0m || rowDisc < 0m)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid", $"Tổng tiền thanh toán / chiết khấu của VIN '{v}' không được âm.");
                        }

                        totAmt += rowTot;
                        totDisc += rowDisc;
                        var cid = !string.IsNullOrWhiteSpace(d.CarId)
                            ? d.CarId.Trim()
                            : (old is not null && !string.IsNullOrWhiteSpace(S(old, "CarID")) ? S(old, "CarID") : v);
                        var flagGrtCancel = d.FlagGuaranteeCarCancel is not null
                            ? d.FlagGuaranteeCarCancel.Trim()
                            : (old is not null && !string.IsNullOrWhiteSpace(S(old, "FlagGuaranteeCarCancel")) ? S(old, "FlagGuaranteeCarCancel") : "0");

                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_Req_PaymentDiscountDtl
                            (PaymentDiscountNo, DealerCode, GuaranteeNo, BankGuaranteeNo, DateOpen, BankCode, SpecDescription,
                             SO_Code, CarID, VIN, PG_DateEnd, FlagGuaranteeCarCancel, UnitPriceActual, GuaranteeValue,
                             DateStart, Term, DateEnd,
                             PaymentEndDatePhase1, AmountPhase1, DiscountDateNumberPhase1, DiscountPercentPhase1, DiscountPricePhase1,
                             PaymentEndDatePhase2, AmountPhase2, DiscountDateNumberPhase2, DiscountPercentPhase2, DiscountPricePhase2,
                             PaymentEndDatePhase3, AmountPhase3, DiscountDateNumberPhase3, DiscountPercentPhase3, DiscountPricePhase3,
                             TotalAmount, TotalDiscountPrice, LogLUDateTime, LogLUBy)
                            VALUES (@no, @dl, @grt, @bgn, @do, @bk, @sp, @so, @cid, @vin, @pge, @fgc, @up, @gv,
                                    @ds, @tm, @de,
                                    @pe1, @a1, @dn1, @dp1, @dr1,
                                    @pe2, @a2, @dn2, @dp2, @dr2,
                                    @pe3, @a3, @dn3, @dp3, @dr3,
                                    @ta, @td, @now, @by)",
                            ("@no", key), ("@dl", S(cur, "DealerCode")),
                            ("@grt", d.GuaranteeNo is not null ? d.GuaranteeNo.Trim() : (old is not null ? S(old, "GuaranteeNo") : "")),
                            ("@bgn", d.BankGuaranteeNo is not null ? d.BankGuaranteeNo.Trim() : (old is not null ? S(old, "BankGuaranteeNo") : "")),
                            ("@do", d.DateOpen is not null ? d.DateOpen.Trim() : (old is not null ? S(old, "DateOpen") : "")),
                            ("@bk", d.BankCode is not null ? d.BankCode.Trim() : (old is not null ? S(old, "BankCode") : "")),
                            ("@sp", d.SpecDescription is not null ? d.SpecDescription.Trim() : (old is not null ? S(old, "SpecDescription") : "")),
                            ("@so", d.SOCode is not null ? d.SOCode.Trim() : (old is not null ? S(old, "SO_Code") : "")),
                            ("@cid", cid), ("@vin", v),
                            ("@pge", d.PG_DateEnd is not null ? d.PG_DateEnd.Trim() : (old is not null ? S(old, "PG_DateEnd") : "")),
                            ("@fgc", flagGrtCancel),
                            ("@up", d.UnitPriceActual ?? (old is not null ? D(old, "UnitPriceActual") : 0m)),
                            ("@gv", d.GuaranteeValue ?? (old is not null ? D(old, "GuaranteeValue") : 0m)),
                            ("@ds", d.DateStart is not null ? d.DateStart.Trim() : (old is not null ? S(old, "DateStart") : "")),
                            ("@tm", d.Term ?? (old is not null ? I(old, "Term") : 0)),
                            ("@de", d.DateEnd is not null ? d.DateEnd.Trim() : (old is not null ? S(old, "DateEnd") : "")),
                            ("@pe1", d.PaymentEndDatePhase1 is not null ? d.PaymentEndDatePhase1.Trim() : (old is not null ? S(old, "PaymentEndDatePhase1") : "")),
                            ("@a1", p1Amt), ("@dn1", p1Days), ("@dp1", p1Pct), ("@dr1", p1Disc),
                            ("@pe2", d.PaymentEndDatePhase2 is not null ? d.PaymentEndDatePhase2.Trim() : (old is not null ? S(old, "PaymentEndDatePhase2") : "")),
                            ("@a2", p2Amt), ("@dn2", p2Days), ("@dp2", p2Pct), ("@dr2", p2Disc),
                            ("@pe3", d.PaymentEndDatePhase3 is not null ? d.PaymentEndDatePhase3.Trim() : (old is not null ? S(old, "PaymentEndDatePhase3") : "")),
                            ("@a3", p3Amt), ("@dn3", p3Days), ("@dp3", p3Pct), ("@dr3", p3Disc),
                            ("@ta", rowTot), ("@td", rowDisc), ("@now", now), ("@by", actor));
                    }
                }
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_Req_PaymentDiscount SET
                        Remark = @rm, TotalAmount = @ta, TotalDiscountPrice = @td, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentDiscountNo = @no",
                    ("@rm", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                    ("@ta", totAmt), ("@td", totDisc), ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapDelete("/req-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy đề nghị chiết khấu '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "P")
                return Err(400, "ErrHTC.Req_PaymentDiscount_Save_InvalidDlrSignStatus", "Chỉ được xóa đề nghị chiết khấu ở trạng thái NS / P / P.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Req_PaymentDiscountDtl WHERE PaymentDiscountNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, paymentDiscountNo = key });
        });

        g.MapPost("/req-payment-discount/{no}/htc-approve", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy '{key}'.");
            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "P")
                return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "HTC duyệt yêu cầu trạng thái NS / P / P.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Req_PaymentDiscount SET HTCSignStatus = 'A', HTCApprDTime = @now, HTCApprBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key)));
        });

        g.MapPost("/req-payment-discount/{no}/dlr-sign", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "A")
                return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "Đại lý ký số yêu cầu trạng thái NS / P / A.");

            var caSubject = (dto?.CA_Subject ?? "").Trim();
            var caIssuer = (dto?.CA_Issuer ?? "").Trim();
            if (!string.IsNullOrEmpty(caSubject))
            {
                var ca = await QuerySingleAsync(conn, "SELECT AutoID FROM Fin_Dlr_CA WHERE DealerCode = @dl AND CaSubject = @cs AND FlagActive = '1'",
                    ("@dl", S(cur, "DealerCode")), ("@cs", caSubject));
                if (ca is null)
                    return Err(400, "ErrHTC.Dlr_CA_Get", $"Chữ ký số '{caSubject}' không tồn tại hoặc ngừng hoạt động cho đại lý '{S(cur, "DealerCode")}'.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Req_PaymentDiscount SET
                    DlrSignStatus = 'A1', DlrSignDTime = @now, DlrSignBy = @by,
                    CA_Subject = @cs, CA_Issuer = @ci, FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentDiscountNo = @no",
                ("@now", now), ("@by", actor), ("@cs", caSubject), ("@ci", caIssuer), ("@fp", dto?.FilePath?.Trim() ?? S(cur, "FilePath")), ("@no", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key)));
        });

        g.MapPost("/req-payment-discount/{no}/htc-sign", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy '{key}'.");
            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "A1" || S(cur, "HTCSignStatus") != "A")
                return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "HTC ký số yêu cầu trạng thái NS / A1 / A.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Req_PaymentDiscount SET
                    HTCSignStatus = 'A2', PmtDctStatus = 'S', HTCSignDTime = @now, HTCSignBy = @by,
                    FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentDiscountNo = @no",
                ("@now", now), ("@by", actor), ("@fp", dto?.FilePath?.Trim() ?? S(cur, "FilePath")), ("@no", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key)));
        });

        g.MapPost("/req-payment-discount/{no}/htc-reject", async (string no, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountActionDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var action = string.IsNullOrWhiteSpace(dto?.Action) ? "REJECT" : dto!.Action!.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy '{key}'.");

            var pmtSt = S(cur, "PmtDctStatus");
            var dlrSt = S(cur, "DlrSignStatus");
            var htcSt = S(cur, "HTCSignStatus");
            var actor = GetUser(user);
            var now = NowStr();

            if (action == "REJECT")
            {
                if (pmtSt != "NS" || dlrSt != "P" || htcSt != "P")
                    return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "Chỉ từ chối đề nghị ở trạng thái NS / P / P.");
                await ExecAsync(conn, @"
                    UPDATE Fin_Req_PaymentDiscount SET
                        PmtDctStatus = 'C', HTCSignStatus = 'R', RejectDTime = @now, RejectBy = @by,
                        RejectReason = @rr, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentDiscountNo = @no",
                    ("@now", now), ("@by", actor), ("@rr", dto?.Reason?.Trim() ?? ""), ("@no", key));
            }
            else if (action == "FINISH")
            {
                if (pmtSt != "S" || dlrSt != "A1" || htcSt != "A2")
                    return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "Hoàn thành đề nghị yêu cầu trạng thái S / A1 / A2.");
                await ExecAsync(conn, @"
                    UPDATE Fin_Req_PaymentDiscount SET PmtDctStatus = 'F', LogLUDateTime = @now, LogLUBy = @by
                    WHERE PaymentDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", key));
            }
            else
            {
                return Err(400, "ErrHTC.Req_PaymentDiscount_HTCReject", "Action chỉ nhận 'REJECT' hoặc 'FINISH'.");
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key)));
        });

        g.MapPost("/req-payment-discount/{no}/htc-cancel", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.Req_PaymentDiscount_CheckDB_PaymentDiscountNotFound", $"Không tìm thấy '{key}'.");
            if (S(cur, "PmtDctStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "A")
                return Err(400, "ErrHTC.Req_PaymentDiscount_CheckDB_StatusNotMatched", "HTC hủy duyệt yêu cầu trạng thái NS / P / A.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_Req_PaymentDiscount SET PmtDctStatus = 'C', HTCSignStatus = 'C', CancelDTime = @now, CancelBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE PaymentDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_Req_PaymentDiscount WHERE PaymentDiscountNo = @no", ("@no", key)));
        });

        g.MapGet("/req-payment-discount/export", async (
            AppDbContext db, ClaimsPrincipal user,
            string? paymentDiscountNo, string? dealerCode, string? pmtDctStatus,
            string? dlrSignStatus, string? htcSignStatus, string? vin,
            string? createFrom, string? createTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT m.PaymentDiscountNo, m.DealerCode, m.CreateDTime, m.PmtDctStatus, m.DlrSignStatus, m.HTCSignStatus,
                               d.VIN, d.CarID, d.GuaranteeNo, d.BankGuaranteeNo, d.BankCode, d.TotalAmount, d.TotalDiscountPrice
                        FROM Fin_Req_PaymentDiscount m
                        LEFT JOIN Fin_Req_PaymentDiscountDtl d ON m.PaymentDiscountNo = d.PaymentDiscountNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(paymentDiscountNo)) { sql += " AND m.PaymentDiscountNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(paymentDiscountNo))); }
            if (!string.IsNullOrWhiteSpace(pmtDctStatus)) { sql += " AND m.PmtDctStatus = @ps"; prms.Add(("@ps", pmtDctStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) { sql += " AND m.DlrSignStatus = @ds"; prms.Add(("@ds", dlrSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) { sql += " AND m.HTCSignStatus = @hs"; prms.Add(("@hs", htcSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createFrom)) { sql += " AND m.CreateDTime >= @cf"; prms.Add(("@cf", createFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createTo)) { sql += " AND m.CreateDTime <= @ct"; prms.Add(("@ct", createTo.Trim() + " 23:59:59")); }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("req_payment_discount.csv",
                new[] { "PaymentDiscountNo", "DealerCode", "CreateDTime", "PmtDctStatus", "DlrSignStatus", "HTCSignStatus", "VIN", "CarID", "GuaranteeNo", "BankCode", "TotalAmount", "TotalDiscountPrice" },
                rows);
        });

        // =========================================================================
        // 9, 10 & 11. FrmMngPaymentReqDiscountDealer.cs + FrmImportExl_PaymentReqDiscount.cs + FrmPayReDiscount.cs
        //             Bảng gốc: PRD_PaymentReqDiscount, PRD_PaymentReqDiscountDtl
        // =========================================================================
        g.MapGet("/prd-payment-discount/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { prDiscountNo = $"PRD.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/prd-payment-discount/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? vin, string? dealerCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT d.CarID AS CarId, d.VIN, d.SpecCode, d.SpecDescription,
                               COALESCE(doD.DeliveryOutDate, '') AS DeliveryOutDate,
                               COALESCE(doD.DeliveryEndDate, '') AS DeliveryEndDate,
                               COALESCE(doD.DeliveryEndDate, '') AS DeliveryDate,
                               d.DlrCtrNo AS DlrContractNo, d.UnitPriceActual, m.DealerCode
                        FROM Fin_Pmt_GuaranteeDetail d
                        INNER JOIN Fin_Pmt_Guarantee m ON d.GuaranteeNo = m.GuaranteeNo
                        LEFT JOIN Fin_Bank_DeliveryOrderDetail doD ON d.CarID = doD.CarId
                        WHERE NOT EXISTS (
                            SELECT 1 FROM Fin_PRD_PaymentReqDiscountDtl prd
                            INNER JOIN Fin_PRD_PaymentReqDiscount prm ON prm.PRDiscountNo = prd.PRDiscountNo
                            WHERE prd.VIN = d.VIN
                        )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY d.CarID ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/prd-payment-discount", async (
            AppDbContext db, ClaimsPrincipal user,
            string? prDiscountNo, string? dealerCode, string? areaCode, string? spsrCode,
            string? prDiscountStatus, string? vin, string? createdFrom, string? createdTo,
            string? apprFrom, string? apprTo, bool? checkWH) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT DISTINCT m.PRDiscountNo, m.DealerCode, m.DealerName, m.AreaCode, m.SPSRCode,
                               m.PRDiscountStatus, m.CreatedDate, m.CreatedBy, m.Appr1Date, m.Appr1By,
                               m.Appr2Date, m.Appr2By, m.TotalDealerRequest, m.TotalHTCAppr, m.FlagWH, m.Remark,
                               (SELECT COUNT(*) FROM Fin_PRD_PaymentReqDiscountDtl dc WHERE dc.PRDiscountNo = m.PRDiscountNo) AS CarCount
                        FROM Fin_PRD_PaymentReqDiscount m
                        LEFT JOIN Fin_PRD_PaymentReqDiscountDtl d ON m.PRDiscountNo = d.PRDiscountNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(prDiscountNo)) { sql += " AND m.PRDiscountNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(prDiscountNo))); }
            if (!string.IsNullOrWhiteSpace(areaCode)) { sql += " AND m.AreaCode = @ac"; prms.Add(("@ac", areaCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(spsrCode)) { sql += " AND m.SPSRCode = @sp"; prms.Add(("@sp", spsrCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(prDiscountStatus)) { sql += " AND m.PRDiscountStatus = @st"; prms.Add(("@st", prDiscountStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDate >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDate <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(apprFrom)) { sql += " AND m.Appr2Date >= @af"; prms.Add(("@af", apprFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(apprTo)) { sql += " AND m.Appr2Date <= @at"; prms.Add(("@at", apprTo.Trim() + " 23:59:59")); }
            if (checkWH == true) { sql += " AND m.FlagWH = '1'"; }
            sql += " ORDER BY m.CreatedDate DESC, m.PRDiscountNo DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/prd-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.PRD_PaymentReqDiscount_Save_InvalidPRDiscountNo", $"Không tìm thấy đề nghị hỗ trợ bán hàng '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(master, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/prd-payment-discount", async (AppDbContext db, ClaimsPrincipal user, FinPrdPaymentDiscountCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Create_TableDetailBeBlank", "Danh sách xe đề nghị hỗ trợ bán hàng không được rỗng.");

            var conn = await OpenConnAsync(db);
            var resolvedDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dto.DealerCode);
            var dealerCode = !string.IsNullOrWhiteSpace(dto.DealerCode) ? dto.DealerCode.Trim().ToUpperInvariant() : (resolvedDealer ?? "");
            if (string.IsNullOrWhiteSpace(dealerCode) || dealerCode == "__NO_DEALER_CLAIM__")
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount", "Mã đại lý (DealerCode) không được trống.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dealerCode);
            if (dlErr is not null) return dlErr;

            var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dto.Details)
            {
                var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(v) || !seenVin.Add(v))
                    return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Create_VINUsed", $"VIN rỗng hoặc bị trùng trong chi tiết: '{v}'.");
                if (!d.AmountDealerRequest.HasValue || d.AmountDealerRequest.Value < 0m)
                    return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Create_InvalidAmountDealerRequest", $"Số tiền ĐL đề nghị cho VIN '{v}' phải >= 0.");
                var dupVin = await QuerySingleAsync(conn, "SELECT PRDiscountNo FROM Fin_PRD_PaymentReqDiscountDtl WHERE VIN = @vin LIMIT 1", ("@vin", v));
                if (dupVin is not null)
                    return Err(409, "ErrHTC.PRD_PaymentReqDiscount_Create_VINUsed", $"VIN '{v}' đã được sử dụng trong đề nghị '{S(dupVin, "PRDiscountNo")}'.");
            }

            var no = string.IsNullOrWhiteSpace(dto.PRDiscountNo)
                ? $"PRD.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}"
                : dto.PRDiscountNo.Trim().ToUpperInvariant();
            var dupMaster = await QuerySingleAsync(conn, "SELECT PRDiscountNo FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", no));
            if (dupMaster is not null)
                return Err(409, "ErrHTC.PRD_PaymentReqDiscount_Save_InvalidPRDiscountNo", $"Số đề nghị '{no}' đã tồn tại.");

            var actor = GetUser(user);
            var now = NowStr();
            var totalDlr = dto.Details.Sum(x => x.AmountDealerRequest ?? 0m);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_PRD_PaymentReqDiscount
                    (PRDiscountNo, DealerCode, DealerName, AreaCode, SPSRCode, PRDiscountStatus, CreatedDate, CreatedBy,
                     TotalDealerRequest, TotalHTCAppr, FlagWH, Remark, LogLUDateTime, LogLUBy)
                    VALUES (@no, @dl, @dn, @ac, @sp, 'P', @now, @by, @td, 0, '0', @rm, @now, @by)",
                    ("@no", no), ("@dl", dealerCode), ("@dn", string.IsNullOrWhiteSpace(dto.DealerName) ? $"Đại lý {dealerCode}" : dto.DealerName.Trim()),
                    ("@ac", dto.AreaCode?.Trim() ?? "MB"), ("@sp", dto.SPSRCode?.Trim() ?? "SPSR-2026"),
                    ("@now", now), ("@by", actor), ("@td", totalDlr), ("@rm", dto.Remark?.Trim() ?? ""));

                foreach (var d in dto.Details)
                {
                    var v = d.VIN!.Trim().ToUpperInvariant();
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_PRD_PaymentReqDiscountDtl
                        (PRDiscountNo, CarID, VIN, SpecCode, SpecDescription, DeliveryOutDate, DeliveryEndDate, DeliveryDate,
                         DlrContractNo, SMName, CusInvoiceDate, UnitPriceActual, AmountDealerRequest, AmountHTCAppr,
                         CustomerName, HTCApprDate, Status, LogLUDateTime, LogLUBy)
                        VALUES (@no, @cid, @vin, @sc, @sd, @do, @de, @dd, @ctr, @sm, @ivd, @up, @adr, 0, @cn, @had, 'P', @now, @by)",
                        ("@no", no), ("@cid", string.IsNullOrWhiteSpace(d.CarId) ? v : d.CarId.Trim()), ("@vin", v),
                        ("@sc", d.SpecCode?.Trim() ?? ""), ("@sd", d.SpecDescription?.Trim() ?? ""),
                        ("@do", d.DeliveryOutDate?.Trim() ?? ""), ("@de", d.DeliveryEndDate?.Trim() ?? ""), ("@dd", d.DeliveryDate?.Trim() ?? ""),
                        ("@ctr", d.DlrContractNo?.Trim() ?? ""), ("@sm", d.SMName?.Trim() ?? ""), ("@ivd", d.CusInvoiceDate?.Trim() ?? ""),
                        ("@up", d.UnitPriceActual ?? 0m), ("@adr", d.AmountDealerRequest ?? 0m),
                        ("@cn", d.CustomerName?.Trim() ?? ""), ("@had", d.HTCApprDate?.Trim() ?? ""), ("@now", now), ("@by", actor));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", no));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no ORDER BY Id ASC", new() { ("@no", no) });
            return Results.Created($"/api/fin/prd-payment-discount/{Uri.EscapeDataString(no)}", new { master, details });
        });

        g.MapPut("/prd-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user, FinPrdPaymentDiscountCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.PRD_PaymentReqDiscount_Save_InvalidPRDiscountNo", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "PRDiscountStatus") != "P")
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Save_InvalidUpdate", $"Chỉ được sửa đề nghị '{key}' khi trạng thái là 'P'.");
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Save_Input_PRD_PaymentReqDiscountDtlTblNotFound", "Danh sách chi tiết xe không được rỗng.");

            var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dto.Details)
            {
                var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(v) || !seenVin.Add(v))
                    return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Create_VINUsed", $"VIN rỗng hoặc bị trùng trong chi tiết: '{v}'.");
                if (!d.AmountDealerRequest.HasValue || d.AmountDealerRequest.Value < 0m)
                    return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Save_InvalidAmountDealerRequest", "Số tiền ĐL đề nghị phải >= 0.");
            }

            var actor = GetUser(user);
            var now = NowStr();
            var totalDlr = dto.Details.Sum(x => x.AmountDealerRequest ?? 0m);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var oldRows = await QueryRowsTxAsync(conn, tx, "SELECT * FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no", ("@no", key));
                var oldByVin = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in oldRows)
                {
                    var ov = S(r, "VIN").Trim().ToUpperInvariant();
                    if (!string.IsNullOrEmpty(ov) && !oldByVin.ContainsKey(ov)) oldByVin[ov] = r;
                }

                await ExecTxAsync(conn, tx, "DELETE FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no", ("@no", key));
                foreach (var d in dto.Details)
                {
                    var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                    oldByVin.TryGetValue(v, out var old);
                    var cid = !string.IsNullOrWhiteSpace(d.CarId)
                        ? d.CarId.Trim()
                        : (old is not null && !string.IsNullOrWhiteSpace(S(old, "CarID")) ? S(old, "CarID") : v);

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_PRD_PaymentReqDiscountDtl
                        (PRDiscountNo, CarID, VIN, SpecCode, SpecDescription, DeliveryOutDate, DeliveryEndDate, DeliveryDate,
                         DlrContractNo, SMName, CusInvoiceDate, UnitPriceActual, AmountDealerRequest, AmountHTCAppr,
                         CustomerName, HTCApprDate, Status, LogLUDateTime, LogLUBy)
                        VALUES (@no, @cid, @vin, @sc, @sd, @do, @de, @dd, @ctr, @sm, @ivd, @up, @adr, @aha, @cn, @had, 'P', @now, @by)",
                        ("@no", key), ("@cid", cid), ("@vin", v),
                        ("@sc", d.SpecCode is not null ? d.SpecCode.Trim() : (old is not null ? S(old, "SpecCode") : "")),
                        ("@sd", d.SpecDescription is not null ? d.SpecDescription.Trim() : (old is not null ? S(old, "SpecDescription") : "")),
                        ("@do", d.DeliveryOutDate is not null ? d.DeliveryOutDate.Trim() : (old is not null ? S(old, "DeliveryOutDate") : "")),
                        ("@de", d.DeliveryEndDate is not null ? d.DeliveryEndDate.Trim() : (old is not null ? S(old, "DeliveryEndDate") : "")),
                        ("@dd", d.DeliveryDate is not null ? d.DeliveryDate.Trim() : (old is not null ? S(old, "DeliveryDate") : "")),
                        ("@ctr", d.DlrContractNo is not null ? d.DlrContractNo.Trim() : (old is not null ? S(old, "DlrContractNo") : "")),
                        ("@sm", d.SMName is not null ? d.SMName.Trim() : (old is not null ? S(old, "SMName") : "")),
                        ("@ivd", d.CusInvoiceDate is not null ? d.CusInvoiceDate.Trim() : (old is not null ? S(old, "CusInvoiceDate") : "")),
                        ("@up", d.UnitPriceActual ?? (old is not null ? D(old, "UnitPriceActual") : 0m)),
                        ("@adr", d.AmountDealerRequest ?? 0m),
                        ("@aha", d.AmountHTCAppr ?? (old is not null ? D(old, "AmountHTCAppr") : 0m)),
                        ("@cn", d.CustomerName is not null ? d.CustomerName.Trim() : (old is not null ? S(old, "CustomerName") : "")),
                        ("@had", d.HTCApprDate is not null ? d.HTCApprDate.Trim() : (old is not null ? S(old, "HTCApprDate") : "")),
                        ("@now", now), ("@by", actor));
                }
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_PRD_PaymentReqDiscount SET
                        SPSRCode = @sp, TotalDealerRequest = @td, Remark = @rm, LogLUDateTime = @now, LogLUBy = @by
                    WHERE PRDiscountNo = @no",
                    ("@sp", dto.SPSRCode is not null ? dto.SPSRCode.Trim() : S(cur, "SPSRCode")),
                    ("@td", totalDlr), ("@rm", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                    ("@now", now), ("@by", actor), ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", key));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            return Results.Ok(new { master, details });
        });

        g.MapDelete("/prd-payment-discount/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", key));
            if (cur is null) return Err(404, "ErrHTC.PRD_PaymentReqDiscount_Delete", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "PRDiscountStatus") != "P")
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Delete", $"Chỉ được xóa đề nghị '{key}' ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, prDiscountNo = key });
        });

        g.MapPost("/prd-payment-discount/import-multi", async (AppDbContext db, ClaimsPrincipal user, FinPrdImportMultiDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Items is null || dto.Items.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_UpdateMulti_Input_PRD_PaymentReqDiscountDtlTblNotFound", "Danh sách import số tiền hỗ trợ không được rỗng.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            var touchedMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var it in dto.Items)
                {
                    var no = (it.PRDiscountNo ?? "").Trim();
                    var vin = (it.VIN ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(no) || string.IsNullOrEmpty(vin))
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PRD_PaymentReqDiscount_UpdateMulti", "PRDiscountNo và VIN không được trống.");
                    }
                    if (!it.AmountHTCAppr.HasValue || it.AmountHTCAppr.Value < 0m)
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PRD_PaymentReqDiscount_UpdateMulti_InvalidAmountHTCAppr", $"Số tiền HTC duyệt của VIN '{vin}' phải >= 0.");
                    }
                    var mstRow = await QuerySingleTxAsync(conn, tx,
                        "SELECT PRDiscountStatus FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no",
                        ("@no", no));
                    if (mstRow is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.CommonAppData_PaymentReqDiscountNotFound", $"Không tìm thấy đề nghị hỗ trợ bán hàng '{no}'.");
                    }
                    var mstSt = S(mstRow, "PRDiscountStatus");
                    if (mstSt != "A1" && mstSt != "A2")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.CommonAppData_PaymentReqDiscountInvalidPRDiscountStatus", $"Đề nghị '{no}' có trạng thái '{mstSt}'; chỉ import được khi trạng thái là 'A1' hoặc 'A2'.");
                    }
                    var row = await QuerySingleTxAsync(conn, tx,
                        "SELECT Id FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no AND VIN = @vin",
                        ("@no", no), ("@vin", vin));
                    if (row is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.PRD_PaymentReqDiscount_UpdateMulti", $"Không tìm thấy VIN '{vin}' trong đề nghị '{no}'.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_PRD_PaymentReqDiscountDtl SET AmountHTCAppr = @amt, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PRDiscountNo = @no AND VIN = @vin",
                        ("@amt", it.AmountHTCAppr.Value), ("@now", now), ("@by", actor), ("@no", no), ("@vin", vin));
                    touchedMasters.Add(no);
                }

                foreach (var no in touchedMasters)
                {
                    var dtlRows = await QueryRowsTxAsync(conn, tx, "SELECT AmountHTCAppr FROM Fin_PRD_PaymentReqDiscountDtl WHERE PRDiscountNo = @no", ("@no", no));
                    var totalAppr = dtlRows.Sum(r => D(r, "AmountHTCAppr"));
                    await ExecTxAsync(conn, tx,
                        "UPDATE Fin_PRD_PaymentReqDiscount SET TotalHTCAppr = @ta, LogLUDateTime = @now, LogLUBy = @by WHERE PRDiscountNo = @no",
                        ("@ta", totalAppr), ("@now", now), ("@by", actor), ("@no", no));
                }
                await tx.CommitAsync();
                return Results.Ok(new { updatedCount = dto.Items.Count, prDiscountNos = touchedMasters.ToList() });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/prd-payment-discount/approve1", async (AppDbContext db, ClaimsPrincipal user, FinPrdActionListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.PRDiscountNos is null || dto.PRDiscountNos.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Approve1_Input_PRD_PaymentReqDiscountTblNotFound", "Chưa chọn đề nghị cần duyệt A1.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawNo in dto.PRDiscountNos)
                {
                    var no = rawNo.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", no));
                    if (cur is null || S(cur, "PRDiscountStatus") != "P")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Approve1", $"Đề nghị '{no}' không tồn tại hoặc không ở trạng thái 'P'.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_PRD_PaymentReqDiscount SET PRDiscountStatus = 'A1', Appr1Date = @now, Appr1By = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PRDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", no));
                }
                await tx.CommitAsync();
                return Results.Ok(new { approved1 = dto.PRDiscountNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/prd-payment-discount/approve2", async (AppDbContext db, ClaimsPrincipal user, FinPrdActionListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.PRDiscountNos is null || dto.PRDiscountNos.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Approve2_Input_PRD_PaymentReqDiscountTblNotFound", "Chưa chọn đề nghị cần duyệt A2.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawNo in dto.PRDiscountNos)
                {
                    var no = rawNo.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", no));
                    if (cur is null || S(cur, "PRDiscountStatus") != "A1")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Approve2", $"Đề nghị '{no}' phải ở trạng thái 'A1' mới được duyệt A2.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_PRD_PaymentReqDiscount SET PRDiscountStatus = 'A2', Appr2Date = @now, Appr2By = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE PRDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", no));
                }
                await tx.CommitAsync();
                return Results.Ok(new { approved2 = dto.PRDiscountNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/prd-payment-discount/cancel", async (AppDbContext db, ClaimsPrincipal user, FinPrdActionListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.PRDiscountNos is null || dto.PRDiscountNos.Count == 0)
                return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Cancel_Input_PRD_PaymentReqDiscountTblNotFound", "Chưa chọn đề nghị cần hủy duyệt A1.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawNo in dto.PRDiscountNos)
                {
                    var no = rawNo.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_PRD_PaymentReqDiscount WHERE PRDiscountNo = @no", ("@no", no));
                    if (cur is null || S(cur, "PRDiscountStatus") != "A1")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.PRD_PaymentReqDiscount_Cancel", $"Chỉ được hủy duyệt A1 về 'P' khi đề nghị '{no}' ở trạng thái 'A1'.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_PRD_PaymentReqDiscount SET PRDiscountStatus = 'P', Appr1Date = '', Appr1By = '', LogLUDateTime = @now, LogLUBy = @by
                        WHERE PRDiscountNo = @no", ("@now", now), ("@by", actor), ("@no", no));
                }
                await tx.CommitAsync();
                return Results.Ok(new { revertedToPending = dto.PRDiscountNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapGet("/prd-payment-discount/export", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? prDiscountStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT m.PRDiscountNo, m.DealerCode, m.SPSRCode, m.PRDiscountStatus, m.CreatedDate, m.Appr2Date,
                               d.VIN, d.CarID, d.SpecCode, d.UnitPriceActual, d.AmountDealerRequest, d.AmountHTCAppr, d.CustomerName
                        FROM Fin_PRD_PaymentReqDiscount m
                        LEFT JOIN Fin_PRD_PaymentReqDiscountDtl d ON m.PRDiscountNo = d.PRDiscountNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND m.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(prDiscountStatus)) { sql += " AND m.PRDiscountStatus = @st"; prms.Add(("@st", prDiscountStatus.Trim())); }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("prd_payment_req_discount.csv",
                new[] { "PRDiscountNo", "DealerCode", "SPSRCode", "PRDiscountStatus", "CreatedDate", "Appr2Date", "VIN", "CarID", "SpecCode", "UnitPriceActual", "AmountDealerRequest", "AmountHTCAppr", "CustomerName" },
                rows);
        });

        // =========================================================================
        // 12. FrmDMS40_SelectedBankMD.cs — Chọn ngân hàng nhận thế chấp cho HĐ Đại lý DMS40
        //     Port DMS40_CT_DealerContract_UpdateBankCodeMDAndSendMail_New20181115
        // =========================================================================
        g.MapGet("/dms40-selected-bank-md", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? dlrCtrNo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);

            var sql = @"SELECT DlrCtrNo, DealerCode, ContractDate, DlrSignStatus, HTCSignStatus, DlrCtrStatus,
                               BankCodeMD, DCPType, TotalAmount, UnitPriceActual, pmt_PMTermNo, CancelMinutesNo,
                               LUDTime, LUBy
                        FROM Fin_DMS40_CT_DealerContract
                        WHERE DlrSignStatus = 'A' AND HTCSignStatus = 'A2' AND DlrCtrStatus = 'S'";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            sql += " ORDER BY ContractDate DESC, DlrCtrNo DESC";

            var contracts = await QueryRowsAsync(conn, sql, prms);
            var bankDealers = await QueryRowsAsync(conn, "SELECT DealerCode, DealerName, BankCode, BankName, FlagBankGrt, FlagBankPmt, FlagActive FROM Fin_Mst_BankDealer WHERE FlagActive = '1' AND FlagBankGrt = '1'", new());
            var banks = await QueryRowsAsync(conn, "SELECT BankCode, BankName, BankCodeParent, FlagMortageBank, FlagActive FROM Fin_Mst_Bank WHERE FlagActive = '1' AND FlagMortageBank = '1'", new());
            var paymentTypes = await QueryRowsAsync(conn, "SELECT PaymentType, PaymentName, FlagActive FROM Fin_Mst_PaymentType WHERE FlagActive = '1'", new());
            return Results.Ok(new { count = contracts.Count, contracts, bankDealers, banks, paymentTypes });
        });

        g.MapPost("/dms40-selected-bank-md/{dlrCtrNo}/select", async (
            string dlrCtrNo, AppDbContext db, ClaimsPrincipal user, FinSelectBankMdDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var ctrKey = dlrCtrNo.Trim();
            var bankMd = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(bankMd))
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", "Mã ngân hàng nhận thế chấp (BankCodeMD) không được để trống.");

            var conn = await OpenConnAsync(db);
            var ctr = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @ctr", ("@ctr", ctrKey));
            if (ctr is null)
                return Err(404, "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", $"Không tìm thấy hợp đồng đại lý '{ctrKey}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(ctr, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(ctr, "DlrSignStatus") != "A" || S(ctr, "HTCSignStatus") != "A2" || S(ctr, "DlrCtrStatus") != "S")
                return Err(400, "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched", "Chỉ hợp đồng đã ký đủ (A / A2 / S) mới được chọn ngân hàng nhận thế chấp.");
            if (!string.IsNullOrWhiteSpace(S(ctr, "BankCodeMD")))
                return Err(400, "ErrHTC.DMS40_CT_DealerContract_Update_InvalidExistBankCodeMD", $"Hợp đồng '{ctrKey}' đã chọn ngân hàng nhận thế chấp '{S(ctr, "BankCodeMD")}'.");

            var pendingCancel = await db.DmsCancelMinutesSet.AsNoTracking()
                .Where(x => x.DlrCtrNo == ctrKey && x.CancelMinutesStatus != "C" && x.FlagIsDelete != "1")
                .Select(x => new { x.CancelMinutesNo, x.CancelMinutesStatus })
                .FirstOrDefaultAsync();
            if (pendingCancel is not null)
                return Err(400, "ErrHTC.DMS40_CT_DealerContract_Update_ExistCancelMinutesNoNotCancel",
                    $"Hợp đồng '{ctrKey}' còn biên bản hủy '{pendingCancel.CancelMinutesNo}' chưa hủy (trạng thái '{pendingCancel.CancelMinutesStatus}').");

            var childCtr = await QuerySingleAsync(conn,
                "SELECT DlrCtrNo, DlrCtrStatus FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNoParent = @ctr AND DlrCtrStatus <> 'C' LIMIT 1",
                ("@ctr", ctrKey));
            if (childCtr is not null)
                return Err(400, "ErrHTC.DMS40_CT_DealerContract_Update_ExistDlrCtrStatusNoNotCancel",
                    $"Hợp đồng '{ctrKey}' có hợp đồng điều chỉnh con '{S(childCtr, "DlrCtrNo")}' chưa hủy (trạng thái '{S(childCtr, "DlrCtrStatus")}').");

            var bankRow = await QuerySingleAsync(conn, "SELECT BankCode, BankName, FlagActive FROM Fin_Mst_Bank WHERE BankCode = @bk", ("@bk", bankMd));
            if (bankRow is null)
                return Err(400, "ErrHTC.CommonAppData_BankCodeNotFound", $"Mã ngân hàng '{bankMd}' không tồn tại.");
            if (S(bankRow, "FlagActive") != "1")
                return Err(400, "ErrBank.CmApp_Mst_Bank_FlagActiveNotMatched", $"Ngân hàng '{bankMd}' đang ngừng hoạt động.");

            var dealerCode = S(ctr, "DealerCode");
            var bdRow = await QuerySingleAsync(conn,
                "SELECT DealerCode, BankCode, FlagActive, FlagBankGrt FROM Fin_Mst_BankDealer WHERE DealerCode = @dl AND BankCode = @bk",
                ("@dl", dealerCode), ("@bk", bankMd));
            if (bdRow is null)
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound", $"Chưa thiết lập ngân hàng '{bankMd}' cho đại lý '{dealerCode}'.");
            if (S(bdRow, "FlagActive") != "1")
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", $"Thiết lập ngân hàng '{bankMd}' cho đại lý '{dealerCode}' đang ngừng hoạt động.");
            if (S(bdRow, "FlagBankGrt") != "1")
                return Err(400, "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", $"Ngân hàng '{bankMd}' chưa được cấp quyền bảo lãnh (FlagBankGrt = '1') cho đại lý '{dealerCode}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_CT_DealerContract
                SET BankCodeMD = @bk, LUDTime = @now, LUBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE DlrCtrNo = @ctr",
                ("@bk", bankMd), ("@now", now), ("@by", actor), ("@ctr", ctrKey));

            var updated = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @ctr", ("@ctr", ctrKey));
            return Results.Ok(new { updated, mailQueued = true, bankName = S(bankRow, "BankName") });
        });

        // =========================================================================
        // 13 & 14. FrmNewRedeem.cs & FrmMngRedeem.cs — Tạo mới & Quản lý Đề nghị giải chấp
        //          Bảng gốc: RD_ReqRedeem, RD_ReqRedeemDtl
        // =========================================================================
        g.MapGet("/redeems/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { reqDMNo = $"DM.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/redeems/eligible-cars", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? mortageBankCode, string? vin) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT d.VIN, d.CarID AS CarId, d.ModelCode, d.EngineNo, d.CQNo, d.CONo, d.DeclarationNo,
                               m.MortageBankCode, m.ReqRMNo, m.ApprovedDate,
                               COALESCE(g.DealerCode, '') AS DealerCode,
                               COALESCE(gd.GuaranteeNo, '') AS GuaranteeNo,
                               COALESCE(g.BankCode, '') AS PGBankCode,
                               COALESCE(gd.SpecDescription, d.ModelCode) AS SpecDesc
                        FROM Fin_RM_ReqMortgageDtl d
                        INNER JOIN Fin_RM_ReqMortgage m ON m.ReqRMNo = d.ReqRMNo
                        LEFT JOIN Fin_Pmt_GuaranteeDetail gd ON gd.VIN = d.VIN AND gd.GrtDetailStatus = 'A'
                        LEFT JOIN Fin_Pmt_Guarantee g ON g.GuaranteeNo = gd.GuaranteeNo
                        WHERE d.RMDtlStatus = 'A'
                          AND NOT EXISTS (
                              SELECT 1 FROM Fin_RD_ReqRedeemDtl rdd WHERE rdd.VIN = d.VIN AND rdd.DMReqDtlStatus IN ('P','A')
                          )";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND g.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(mortageBankCode)) { sql += " AND m.MortageBankCode = @bk"; prms.Add(("@bk", mortageBankCode.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            sql += " ORDER BY d.VIN ASC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/redeems", async (
            AppDbContext db, ClaimsPrincipal user,
            string? reqDMNo, string? dealerCode, string? mortageBankCode,
            string? typeDMReq, string? dmReqStatus, string? dmReqDtlStatus, string? vin,
            string? createdFrom, string? createdTo, string? approvedFrom, string? approvedTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var scopeBank = await FinanceModuleEndpoints.ResolveBankScopeAsync(conn, user, mortageBankCode);

            var sql = @"SELECT DISTINCT m.ReqDMNo, m.CreatedDate, m.CreatedBy, m.DMReqStatus, m.ApprovedDate, m.ApprovedBy, m.Remark,
                               COALESCE((SELECT d2.TypeDMReq FROM Fin_RD_ReqRedeemDtl d2 WHERE d2.ReqDMNo = m.ReqDMNo ORDER BY d2.Id ASC LIMIT 1), '') AS TypeDMReq,
                               COALESCE((SELECT d2.MortageBankCode FROM Fin_RD_ReqRedeemDtl d2 WHERE d2.ReqDMNo = m.ReqDMNo ORDER BY d2.Id ASC LIMIT 1), '') AS MortageBankCode,
                               (SELECT COUNT(*) FROM Fin_RD_ReqRedeemDtl d2 WHERE d2.ReqDMNo = m.ReqDMNo) AS CarCount
                        FROM Fin_RD_ReqRedeem m
                        LEFT JOIN Fin_RD_ReqRedeemDtl d ON m.ReqDMNo = d.ReqDMNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND d.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(scopeBank)) { sql += " AND d.MortageBankCode = @bk"; prms.Add(("@bk", scopeBank)); }
            if (!string.IsNullOrWhiteSpace(reqDMNo)) { sql += " AND m.ReqDMNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(reqDMNo))); }
            if (!string.IsNullOrWhiteSpace(typeDMReq)) { sql += " AND d.TypeDMReq = @tp"; prms.Add(("@tp", typeDMReq.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(dmReqStatus)) { sql += " AND m.DMReqStatus = @ms"; prms.Add(("@ms", dmReqStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(dmReqDtlStatus)) { sql += " AND d.DMReqDtlStatus = @ds"; prms.Add(("@ds", dmReqDtlStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND d.VIN LIKE @vin ESCAPE '\\'"; prms.Add(("@vin", LikePattern(vin.ToUpperInvariant()))); }
            if (!string.IsNullOrWhiteSpace(createdFrom)) { sql += " AND m.CreatedDate >= @cf"; prms.Add(("@cf", createdFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdTo)) { sql += " AND m.CreatedDate <= @ct"; prms.Add(("@ct", createdTo.Trim() + " 23:59:59")); }
            if (!string.IsNullOrWhiteSpace(approvedFrom)) { sql += " AND m.ApprovedDate >= @af"; prms.Add(("@af", approvedFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(approvedTo)) { sql += " AND m.ApprovedDate <= @at"; prms.Add(("@at", approvedTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY m.CreatedDate DESC, m.ReqDMNo DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/redeems/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RD_ReqRedeem_CheckDB_NotFound", $"Không tìm thấy đề nghị giải chấp '{key}'.");

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            var (claimDealer, claimBank) = await FinanceModuleEndpoints.ResolveUserOrgClaimsAsync(conn, user);
            if (!FinanceModuleEndpoints.IsHtcDirectUser(user, claimDealer, claimBank))
            {
                if (string.IsNullOrWhiteSpace(claimDealer) && string.IsNullOrWhiteSpace(claimBank))
                    return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess", "Tài khoản không có quyền truy cập đề nghị giải chấp.");
                if (!string.IsNullOrWhiteSpace(claimDealer) && details.Any(d => !string.Equals(S(d, "DealerCode"), claimDealer, StringComparison.OrdinalIgnoreCase)))
                    return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess", "Tài khoản đại lý không có quyền xem đề nghị giải chấp của đại lý khác.");
                if (!string.IsNullOrWhiteSpace(claimBank) && details.Any(d => !string.Equals(S(d, "MortageBankCode"), claimBank, StringComparison.OrdinalIgnoreCase)))
                    return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess", "Tài khoản ngân hàng không có quyền xem đề nghị giải chấp của ngân hàng khác.");
            }
            return Results.Ok(new { master, details });
        });

        g.MapPost("/redeems", async (AppDbContext db, ClaimsPrincipal user, FinRedeemCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.RD_ReqRedeem_Create_TableDetailBeBlank", "Danh sách xe đề nghị giải chấp không được rỗng.");

            var no = string.IsNullOrWhiteSpace(dto.ReqDMNo)
                ? $"DM.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}"
                : dto.ReqDMNo.Trim().ToUpperInvariant();
            if (no.Length < 5)
                return Err(400, "ErrHTC.RD_ReqRedeem_Create_InvalidReqDMNo", "Số đề nghị giải chấp phải >= 5 ký tự.");

            var conn = await OpenConnAsync(db);
            var dupMaster = await QuerySingleAsync(conn, "SELECT ReqDMNo FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", no));
            if (dupMaster is not null)
                return Err(409, "ErrHTC.RD_ReqRedeem_CheckDB_Exist", $"Đề nghị giải chấp '{no}' đã tồn tại.");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dto.Details)
            {
                var v = (d.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(v) || !seen.Add(v))
                    return Err(400, "ErrHTC.RD_ReqRedeem_Create_DuplicateKeyDetail", $"VIN rỗng hoặc bị trùng trong chi tiết: '{v}'.");
                var mbk = (d.MortageBankCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(mbk) || mbk == "HTC.HO")
                    return Err(400, "ErrHTC.RD_ReqRedeem_Create_InvalidMortageBankCode", $"Ngân hàng thế chấp của VIN '{v}' không hợp lệ (không được trống hoặc 'HTC.HO').");
                var activeRedeem = await QuerySingleAsync(conn, "SELECT ReqDMNo FROM Fin_RD_ReqRedeemDtl WHERE VIN = @vin AND DMReqDtlStatus = 'P' LIMIT 1", ("@vin", v));
                if (activeRedeem is not null)
                    return Err(409, "ErrHTC.RD_ReqRedeem_Create_ExistReqDMNo_StatusPending", $"VIN '{v}' đang có đề nghị giải chấp chờ duyệt '{S(activeRedeem, "ReqDMNo")}'.");

                var reqRmNo = (d.ReqRMNo ?? "").Trim();
                var rmSql = @"SELECT d.ReqRMNo, d.RMDtlStatus,
                                     COALESCE(NULLIF(d.ApprovedDate, ''), m.ApprovedDate) AS ApprovedDate
                              FROM Fin_RM_ReqMortgageDtl d
                              INNER JOIN Fin_RM_ReqMortgage m ON m.ReqRMNo = d.ReqRMNo
                              WHERE UPPER(d.VIN) = @vin";
                var rmPrms = new List<(string, object?)> { ("@vin", v) };
                if (!string.IsNullOrEmpty(reqRmNo))
                {
                    rmSql += " AND d.ReqRMNo = @rmno";
                    rmPrms.Add(("@rmno", reqRmNo));
                }
                rmSql += " ORDER BY d.Id DESC";
                var rmRows = await QueryRowsAsync(conn, rmSql, rmPrms);
                if (!string.IsNullOrEmpty(reqRmNo) && rmRows.Count == 0)
                    return Err(400, "ErrHTC.RD_ReqRedeem_Create_NotExistValidDocReq", $"Không tìm thấy hồ sơ thế chấp '{reqRmNo}' cho VIN '{v}'.");
                if (rmRows.Count > 0)
                {
                    var approvedRm = rmRows.FirstOrDefault(r => S(r, "RMDtlStatus") == "A");
                    if (approvedRm is null)
                        return Err(400, "ErrHTC.RD_ReqRedeem_Create_InvalidDocReq", $"VIN '{v}' chưa được duyệt thế chấp (RMDtlStatus phải là 'A').");
                    var appDateStr = S(approvedRm, "ApprovedDate");
                    if (!string.IsNullOrWhiteSpace(appDateStr) && TryParseDate(appDateStr, out var appDt) && appDt.Date > DateTime.Now.Date)
                        return Err(400, "ErrHTC.RD_ReqRedeem_Create_InvalidDate", $"Ngày duyệt thế chấp ({appDateStr}) của VIN '{v}' lớn hơn ngày hiện tại.");
                }
            }

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_RD_ReqRedeem (ReqDMNo, CreatedDate, CreatedBy, DMReqStatus, Remark, LogLUDateTime, LogLUBy)
                    VALUES (@no, @now, @by, 'P', @rm, @now, @by)",
                    ("@no", no), ("@now", now), ("@by", actor), ("@rm", dto.Remark?.Trim() ?? ""));

                foreach (var d in dto.Details)
                {
                    var v = d.VIN!.Trim().ToUpperInvariant();
                    var typeReq = string.IsNullOrWhiteSpace(d.TypeDMReq)
                        ? (string.IsNullOrWhiteSpace(d.GuaranteeNo) ? "DIRECT" : "GUARANTEE")
                        : d.TypeDMReq.Trim().ToUpperInvariant();
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_RD_ReqRedeemDtl
                        (ReqDMNo, CarID, VIN, DealerCode, DealerName, SpecDesc, EngineNo, CQNo, CONo, DeclarationNo,
                         MortageBankCode, GuaranteeNo, PGBankCode, ReqRMNo, DRListCode, TypeDMReq, DMReqDtlStatus, LogLUDateTime, LogLUBy)
                        VALUES (@no, @cid, @vin, @dl, @dn, @sd, @eng, @cq, @co, @dec, @mbk, @grt, @pgb, @rmn, @drl, @tp, 'P', @now, @by)",
                        ("@no", no), ("@cid", string.IsNullOrWhiteSpace(d.CarId) ? v : d.CarId.Trim()), ("@vin", v),
                        ("@dl", d.DealerCode?.Trim() ?? ""), ("@dn", d.DealerName?.Trim() ?? ""),
                        ("@sd", d.SpecDesc?.Trim() ?? ""), ("@eng", d.EngineNo?.Trim() ?? ""),
                        ("@cq", d.CQNo?.Trim() ?? ""), ("@co", d.CONo?.Trim() ?? ""), ("@dec", d.DeclarationNo?.Trim() ?? ""),
                        ("@mbk", d.MortageBankCode!.Trim().ToUpperInvariant()), ("@grt", d.GuaranteeNo?.Trim() ?? ""),
                        ("@pgb", d.PGBankCode?.Trim() ?? ""), ("@rmn", d.ReqRMNo?.Trim() ?? ""), ("@drl", d.DRListCode?.Trim() ?? ""),
                        ("@tp", typeReq), ("@now", now), ("@by", actor));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", no));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no ORDER BY Id ASC", new() { ("@no", no) });
            return Results.Created($"/api/fin/redeems/{Uri.EscapeDataString(no)}", new { master, details });
        });

        g.MapPost("/redeems/{no}/approve-details", async (string no, AppDbContext db, ClaimsPrincipal user, FinRedeemApproveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            if (dto.VINs is null || dto.VINs.Count == 0)
                return Err(400, "ErrHTC.RD_ReqRedeemDtl_Approve_TableDetailBeBlank", "Danh sách VIN cần duyệt giải chấp không được rỗng.");

            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", key));
            if (master is null)
                return Err(404, "ErrHTC.RD_ReqRedeem_CheckDB_NotFound", $"Không tìm thấy đề nghị giải chấp '{key}'.");
            if (S(master, "DMReqStatus") != "P")
                return Err(400, "ErrHTC.RD_ReqRedeem_CheckDB_DMReqStatusNotMatched", $"Đề nghị giải chấp '{key}' phải ở trạng thái 'P'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawVin in dto.VINs)
                {
                    var vin = rawVin.Trim().ToUpperInvariant();
                    var dtl = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no AND VIN = @vin", ("@no", key), ("@vin", vin));
                    if (dtl is null)
                    {
                        await tx.RollbackAsync();
                        return Err(404, "ErrHTC.RD_ReqRedeemDtl_CheckDB_NotFound", $"Không tìm thấy VIN '{vin}' trong đề nghị '{key}'.");
                    }
                    if (S(dtl, "DMReqDtlStatus") != "P")
                    {
                        await tx.RollbackAsync();
                        return Err(400, "ErrHTC.RD_ReqRedeemDtl_CheckDB_DMReqDtlStatusNotMatched", $"VIN '{vin}' phải ở trạng thái 'P' mới được duyệt.");
                    }
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RD_ReqRedeemDtl
                        SET DMReqDtlStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, FinishDate = @now, FinishBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqDMNo = @no AND VIN = @vin",
                        ("@now", now), ("@by", actor), ("@no", key), ("@vin", vin));
                }

                var pending = await QuerySingleTxAsync(conn, tx, "SELECT COUNT(*) AS Cnt FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no AND DMReqDtlStatus = 'P'", ("@no", key));
                if (pending is not null && I(pending, "Cnt") == 0)
                {
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_RD_ReqRedeem SET DMReqStatus = 'A', ApprovedDate = @now, ApprovedBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE ReqDMNo = @no", ("@now", now), ("@by", actor), ("@no", key));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var updMaster = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", key));
            var updDtls = await QueryRowsAsync(conn, "SELECT * FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no ORDER BY Id ASC", new() { ("@no", key) });
            return Results.Ok(new { master = updMaster, details = updDtls });
        });

        g.MapDelete("/redeems/{no}", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", key));
            if (master is null) return Err(404, "ErrHTC.RD_ReqRedeem_CheckDB_NotFound", $"Không tìm thấy '{key}'.");
            if (S(master, "DMReqStatus") != "P")
                return Err(400, "ErrHTC.RD_ReqRedeemDelete", $"Chỉ được xóa đề nghị giải chấp '{key}' ở trạng thái 'P'.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no", ("@no", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_RD_ReqRedeem WHERE ReqDMNo = @no", ("@no", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, reqDMNo = key });
        });

        g.MapDelete("/redeems/{no}/details/{vin}", async (string no, string vin, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = no.Trim();
            var vKey = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var dtl = await QuerySingleAsync(conn, "SELECT * FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no AND VIN = @vin", ("@no", key), ("@vin", vKey));
            if (dtl is null) return Err(404, "ErrHTC.RD_ReqRedeemDtl_CheckDB_NotFound", $"Không tìm thấy VIN '{vKey}' trong '{key}'.");
            if (S(dtl, "DMReqDtlStatus") != "P")
                return Err(400, "ErrHTC.RD_ReqRedeemDtlDelete", $"Chỉ được xóa dòng chi tiết ở trạng thái 'P'.");

            await ExecAsync(conn, "DELETE FROM Fin_RD_ReqRedeemDtl WHERE ReqDMNo = @no AND VIN = @vin", ("@no", key), ("@vin", vKey));
            return Results.Ok(new { deleted = true, reqDMNo = key, vin = vKey });
        });

        g.MapGet("/redeems/export", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? dmReqStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT m.ReqDMNo, m.CreatedDate, m.DMReqStatus, m.ApprovedDate, d.VIN, d.CarID, d.DealerCode, d.MortageBankCode, d.GuaranteeNo, d.TypeDMReq, d.DMReqDtlStatus
                        FROM Fin_RD_ReqRedeem m
                        LEFT JOIN Fin_RD_ReqRedeemDtl d ON m.ReqDMNo = d.ReqDMNo
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND d.DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(dmReqStatus)) { sql += " AND m.DMReqStatus = @ms"; prms.Add(("@ms", dmReqStatus.Trim())); }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("rd_req_redeem.csv",
                new[] { "ReqDMNo", "CreatedDate", "DMReqStatus", "ApprovedDate", "VIN", "CarID", "DealerCode", "MortageBankCode", "GuaranteeNo", "TypeDMReq", "DMReqDtlStatus" },
                rows);
        });

        // =========================================================================
        // 15 & 16. FrmDMS40_2019_NewDMS40_FnExp_Calc_FnExp_PmDc.cs & FrmDMS40_2019_MngDMS40_FnExp_Calc_FnExp_PmDc.cs
        //          Tính toán & Quản lý chi phí tài chính / chiết khấu thanh toán DMS40
        // =========================================================================
        g.MapGet("/fnexp-calc/next-no", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            return Results.Ok(new { caNo = $"CA.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" });
        });

        g.MapGet("/fnexp-calc/eligible-contracts", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT DlrCtrNo, DealerCode, ContractDate, BankCodeMD, DCPType, TotalAmount, UnitPriceActual,
                               DepositPercent, GuaranteePercent, GuaranteeDays, pmt_PMTermNo
                        FROM Fin_DMS40_CT_DealerContract
                        WHERE DlrSignStatus = 'A' AND HTCSignStatus = 'A2' AND DlrCtrStatus = 'S'";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            sql += " ORDER BY ContractDate DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/fnexp-calc", async (
            AppDbContext db, ClaimsPrincipal user,
            string? caNo, string? dlrCtrNo, string? dealerCode,
            string? fnExpStatus, string? dlrSignStatus, string? htcSignStatus,
            string? createFrom, string? createTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT CaNo, DlrCtrNo, DealerCode, DealerName, CreateDTime, CreateBy,
                               DlrSignStatus, HTCSignStatus, FnExpStatus, FnExpPercent, PmtDsTCGPercent, TermDate,
                               TotalFnExpAmt, TotalPmtDsAmt, FilePath, DlrAppr1DTime, HTCAppr1DTime, HTCAppr2DTime, DlrAppr2DTime,
                               CancelDTime, Remark
                        FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc
                        WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(caNo)) { sql += " AND CaNo LIKE @ca ESCAPE '\\'"; prms.Add(("@ca", LikePattern(caNo))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(fnExpStatus)) { sql += " AND FnExpStatus = @fs"; prms.Add(("@fs", fnExpStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) { sql += " AND DlrSignStatus = @ds"; prms.Add(("@ds", dlrSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) { sql += " AND HTCSignStatus = @hs"; prms.Add(("@hs", htcSignStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createFrom)) { sql += " AND CreateDTime >= @cf"; prms.Add(("@cf", createFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createTo)) { sql += " AND CreateDTime <= @ct"; prms.Add(("@ct", createTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY CreateDTime DESC, CaNo DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/fnexp-calc/{caNo}", async (string caNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = caNo.Trim();
            var conn = await OpenConnAsync(db);
            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
            if (master is null)
                return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy bảng tính chi phí TC '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(master, "DealerCode"));
            if (dlErr is not null) return dlErr;

            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl WHERE CaNo = @ca ORDER BY Id ASC", new() { ("@ca", key) });
            return Results.Ok(new { master, details });
        });

        g.MapPost("/fnexp-calc", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, FinFnExpSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_Input_DMS40_FnExp_Calc_FnExp_PmDcDtlTblNotFound", "Chi tiết bảng tính chi phí tài chính không được rỗng.");

            if (dto.FnExpPercent is not decimal fnPct || fnPct < 0m || fnPct > 100m)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_InvalidFnExpPercent", "Tỷ lệ chi phí tài chính (FnExpPercent) phải trong [0..100].");
            if (dto.PmtDsTCGPercent is not decimal pmtPct || pmtPct < 0m || pmtPct > 100m)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_InvalidPmtDsTCGPercent", "Tỷ lệ chiết khấu thanh toán TCG (PmtDsTCGPercent) phải trong [0..100].");

            var termPrevFrom = (dto.TermPrevFrom ?? "").Trim();
            var termPrevTo = (dto.TermPrevTo ?? "").Trim();
            var termFrom = (dto.TermFrom ?? "").Trim();
            var termTo = (dto.TermTo ?? "").Trim();
            if (!TryParseDate(termPrevFrom, out var dPrevFrom) || !TryParseDate(termPrevTo, out var dPrevTo) ||
                !TryParseDate(termFrom, out var dFrom) || !TryParseDate(termTo, out var dTo) ||
                !(dPrevFrom.Date < dPrevTo.Date && dPrevTo.Date < dFrom.Date && dFrom.Date < dTo.Date))
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_InvalidTermDate",
                    "Phải nhập đủ các kỳ tính và thỏa mãn: TermPrevFrom < TermPrevTo < TermFrom < TermTo.");
            termPrevFrom = dPrevFrom.ToString("yyyy-MM-dd");
            termPrevTo = dPrevTo.ToString("yyyy-MM-dd");
            termFrom = dFrom.ToString("yyyy-MM-dd");
            termTo = dTo.ToString("yyyy-MM-dd");

            var conn = await OpenConnAsync(db);
            var resolvedDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dto.DealerCode);
            var dealerCode = !string.IsNullOrWhiteSpace(dto.DealerCode) ? dto.DealerCode.Trim().ToUpperInvariant() : (resolvedDealer ?? "");
            if (string.IsNullOrWhiteSpace(dealerCode) || dealerCode == "__NO_DEALER_CLAIM__")
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save", "Mã đại lý (DealerCode) không được trống.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, dealerCode);
            if (dlErr is not null) return dlErr;

            var caNo = string.IsNullOrWhiteSpace(dto.CaNo) ? $"CA.{DateTime.Now:yyMMdd}.{Random.Shared.Next(100, 999)}" : dto.CaNo.Trim().ToUpperInvariant();
            var dup = await QuerySingleAsync(conn, "SELECT CaNo FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", caNo));
            if (dup is not null)
                return Err(409, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcExist", $"Bảng tính '{caNo}' đã tồn tại.");

            var (cars, carErrCode, carErr) = await FnExpPmDcCalculator.LoadCarsAsync(db, t.OrgId, dealerCode,
                dto.Details.Select(d => ((d.CarId ?? "").Trim(), (d.VIN ?? "").Trim().ToUpperInvariant())).ToList());
            if (carErr is not null) return Err(400, carErrCode!, carErr);

            var actor = GetUser(user);
            var now = NowStr();
            var termDate = string.IsNullOrWhiteSpace(dto.TermDate) ? DateTime.Now.ToString("yyyy-MM-dd") : dto.TermDate.Trim();
            decimal totFn = 0m, totDs = 0m;

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var (d, car) in dto.Details.Zip(cars))
                {
                    // Nguồn luôn tính lại trên máy chủ rồi ghi đè số tiền giao diện gửi lên.
                    var amt = FnExpPmDcCalculator.Calc(car, dFrom, dTo, dPrevTo, fnPct, pmtPct);
                    totFn += amt.FnTotalAmount;
                    totDs += amt.PDAmount;

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl
                        (CaNo, CarID, VIN, SpecCode, SO_Code, UnitPriceActual, DepositAmt, GrtAmt, PaymentDate, DaysCount, FnExpAmt, PmtDsTCGAmt, Remark, LogLUDateTime, LogLUBy)
                        VALUES (@ca, @cid, @vin, @sc, @so, @up, @dep, @grt, @pd, @days, @fna, @dsa, @rm, @now, @by)",
                        ("@ca", caNo), ("@cid", car.CarId), ("@vin", car.Vin),
                        ("@sc", car.SpecCode), ("@so", car.SOCode), ("@up", car.UnitPriceActual),
                        ("@dep", d.DepositAmt ?? 0m), ("@grt", d.GrtAmt ?? 0m), ("@pd", d.PaymentDate?.Trim() ?? termDate),
                        ("@days", d.DaysCount ?? 0), ("@fna", amt.FnTotalAmount), ("@dsa", amt.PDAmount), ("@rm", d.Remark?.Trim() ?? ""), ("@now", now), ("@by", actor));
                    await FnExpPmDcCalculator.SaveResultAsync(conn, tx, caNo, car, amt);
                }

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_DMS40_FnExp_Calc_FnExp_PmDc
                    (CaNo, DlrCtrNo, DealerCode, DealerName, CreateDTime, CreateBy, DlrSignStatus, HTCSignStatus, FnExpStatus,
                     FnExpPercent, PmtDsTCGPercent, TermDate, TermPrevFrom, TermPrevTo, TermFrom, TermTo, TotalFnExpAmt, TotalPmtDsAmt, Remark, LogLUDateTime, LogLUBy)
                    VALUES (@ca, @ctr, @dl, @dn, @now, @by, 'P', 'P', 'NS', @fp, @pp, @td, @tpf, @tpt, @tf0, @tt0, @tf, @tds, @rm, @now, @by)",
                    ("@ca", caNo), ("@ctr", dto.DlrCtrNo?.Trim() ?? ""), ("@dl", dealerCode),
                    ("@dn", string.IsNullOrWhiteSpace(dto.DealerName) ? $"Đại lý {dealerCode}" : dto.DealerName.Trim()),
                    ("@now", now), ("@by", actor), ("@fp", fnPct), ("@pp", pmtPct), ("@td", termDate),
                    ("@tpf", termPrevFrom), ("@tpt", termPrevTo), ("@tf0", termFrom), ("@tt0", termTo),
                    ("@tf", totFn), ("@tds", totDs), ("@rm", dto.Remark?.Trim() ?? ""));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var master = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", caNo));
            var details = await QueryRowsAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl WHERE CaNo = @ca ORDER BY Id ASC", new() { ("@ca", caNo) });
            return Results.Created($"/api/fin/fnexp-calc/{Uri.EscapeDataString(caNo)}", new { master, details });
        });

        g.MapDelete("/fnexp-calc/{caNo}", async (string caNo, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = caNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "FnExpStatus") != "NS" || S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "P")
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_InvalidDlrSignStatus", "Chỉ được xóa bảng tính ở trạng thái NS / P / P.");

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl WHERE CaNo = @ca", ("@ca", key));
                await ExecTxAsync(conn, tx, "DELETE FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(new { deleted = true, caNo = key });
        });

        g.MapPost("/fnexp-calc/dlr-approve1", async (AppDbContext db, ClaimsPrincipal user, FinFnExpCaListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            if (dto.CaNos is null || dto.CaNos.Count == 0)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_DlrApproved1Multi_TableBlank", "Chưa chọn bảng tính để đại lý duyệt bước 1.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawCa in dto.CaNos)
                {
                    var ca = rawCa.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", ca));
                    if (cur is null) { await tx.RollbackAsync(); return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{ca}'."); }
                    var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
                    if (dlErr is not null) { await tx.RollbackAsync(); return dlErr; }
                    if (S(cur, "DlrSignStatus") != "P" || S(cur, "HTCSignStatus") != "P" || S(cur, "FnExpStatus") != "NS")
                    { await tx.RollbackAsync(); return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_StatusNotMatched", $"'{ca}' phải ở trạng thái P / P / NS."); }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc SET DlrSignStatus = 'A1', DlrAppr1DTime = @now, DlrAppr1By = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE CaNo = @ca", ("@now", now), ("@by", actor), ("@ca", ca));
                }
                await tx.CommitAsync();
                return Results.Ok(new { dlrApproved1 = dto.CaNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/fnexp-calc/htc-approve1", async (AppDbContext db, ClaimsPrincipal user, FinFnExpCaListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;
            if (dto.CaNos is null || dto.CaNos.Count == 0)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_DlrApproved1Multi_TableBlank", "Chưa chọn bảng tính để HTC duyệt bước 1.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawCa in dto.CaNos)
                {
                    var ca = rawCa.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", ca));
                    if (cur is null) { await tx.RollbackAsync(); return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{ca}'."); }
                    if (S(cur, "DlrSignStatus") != "A1" || S(cur, "HTCSignStatus") != "P" || S(cur, "FnExpStatus") != "NS")
                    { await tx.RollbackAsync(); return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_StatusNotMatched", $"'{ca}' phải ở trạng thái A1 / P / NS."); }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc SET HTCSignStatus = 'A1', HTCAppr1DTime = @now, HTCAppr1By = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE CaNo = @ca", ("@now", now), ("@by", actor), ("@ca", ca));
                }
                await tx.CommitAsync();
                return Results.Ok(new { htcApproved1 = dto.CaNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/fnexp-calc/{caNo}/htc-approve2", async (string caNo, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;

            var key = caNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
            if (cur is null) return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{key}'.");
            if (S(cur, "DlrSignStatus") != "A1" || S(cur, "HTCSignStatus") != "A1" || S(cur, "FnExpStatus") != "NS")
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_StatusNotMatched", $"'{key}' phải ở trạng thái A1 / A1 / NS mới được HTC duyệt A2.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc
                SET HTCSignStatus = 'A2', HTCAppr2DTime = @now, HTCAppr2By = @by, FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                WHERE CaNo = @ca", ("@now", now), ("@by", actor), ("@fp", dto?.FilePath?.Trim() ?? S(cur, "FilePath")), ("@ca", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key)));
        });

        g.MapPost("/fnexp-calc/{caNo}/dlr-approve2", async (string caNo, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountSignDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = caNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
            if (cur is null) return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "DlrSignStatus") != "A1" || S(cur, "HTCSignStatus") != "A2" || S(cur, "FnExpStatus") != "NS")
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_StatusNotMatched", $"'{key}' phải ở trạng thái A1 / A2 / NS mới được Đại lý ký A2.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc
                SET DlrSignStatus = 'A2', FnExpStatus = 'S', DlrAppr2DTime = @now, DlrAppr2By = @by, FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by
                WHERE CaNo = @ca", ("@now", now), ("@by", actor), ("@fp", dto?.FilePath?.Trim() ?? S(cur, "FilePath")), ("@ca", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key)));
        });

        g.MapPost("/fnexp-calc/htc-cancel", async (AppDbContext db, ClaimsPrincipal user, FinFnExpCaListDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;
            if (dto.CaNos is null || dto.CaNos.Count == 0)
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_HTCCancelMulti_TableBlank", "Chưa chọn bảng tính cần hủy.");

            var conn = await OpenConnAsync(db);
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var rawCa in dto.CaNos)
                {
                    var ca = rawCa.Trim();
                    var cur = await QuerySingleTxAsync(conn, tx, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", ca));
                    if (cur is null) { await tx.RollbackAsync(); return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{ca}'."); }
                    var hSt = S(cur, "HTCSignStatus");
                    if (S(cur, "DlrSignStatus") != "A1" || (hSt != "P" && hSt != "A1") || S(cur, "FnExpStatus") != "NS")
                    { await tx.RollbackAsync(); return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_StatusNotMatched", $"'{ca}' phải ở trạng thái A1 / (P|A1) / NS."); }

                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc
                        SET DlrSignStatus = 'P', HTCSignStatus = 'P', CancelDTime = @now, CancelBy = @by, LogLUDateTime = @now, LogLUBy = @by
                        WHERE CaNo = @ca", ("@now", now), ("@by", actor), ("@ca", ca));
                }
                await tx.CommitAsync();
                return Results.Ok(new { cancelledToPending = dto.CaNos });
            }
            catch { await tx.RollbackAsync(); throw; }
        });

        g.MapPost("/fnexp-calc/{caNo}/update-file", async (string caNo, AppDbContext db, ClaimsPrincipal user, FinPaymentDiscountSignDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = caNo.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key));
            if (cur is null) return Err(404, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_CheckDB_DMS40_FnExp_Calc_FnExp_PmDcNotFound", $"Không tìm thấy '{key}'.");

            var dlErr = await FinanceModuleEndpoints.CheckDealerAccessAsync(conn, user, S(cur, "DealerCode"));
            if (dlErr is not null) return dlErr;

            if (S(cur, "FnExpStatus") != "NS")
                return Err(400, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Update", "Chỉ được cập nhật file đính kèm khi bảng tính chưa hoàn tất ký (NS).");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, "UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDc SET FilePath = @fp, LogLUDateTime = @now, LogLUBy = @by WHERE CaNo = @ca",
                ("@fp", dto.FilePath?.Trim() ?? ""), ("@now", now), ("@by", actor), ("@ca", key));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE CaNo = @ca", ("@ca", key)));
        });

        g.MapGet("/fnexp-calc/export", async (AppDbContext db, ClaimsPrincipal user, string? dealerCode, string? fnExpStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var scopeDealer = await FinanceModuleEndpoints.ResolveDealerScopeAsync(conn, user, dealerCode);
            var sql = @"SELECT CaNo, DlrCtrNo, DealerCode, DealerName, CreateDTime, DlrSignStatus, HTCSignStatus, FnExpStatus, FnExpPercent, PmtDsTCGPercent, TermDate, TotalFnExpAmt, TotalPmtDsAmt
                        FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(scopeDealer)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", scopeDealer)); }
            if (!string.IsNullOrWhiteSpace(fnExpStatus)) { sql += " AND FnExpStatus = @fs"; prms.Add(("@fs", fnExpStatus.Trim())); }
            var rows = await QueryRowsAsync(conn, sql, prms);
            return CsvResult("dms40_fnexp_calc.csv",
                new[] { "CaNo", "DlrCtrNo", "DealerCode", "DealerName", "CreateDTime", "DlrSignStatus", "HTCSignStatus", "FnExpStatus", "FnExpPercent", "PmtDsTCGPercent", "TermDate", "TotalFnExpAmt", "TotalPmtDsAmt" },
                rows);
        });
    }

    // =========================================================================
    // Schema SQLite + Postgres idempotent — kế thừa W1..W6 + bảng Wave 7
    // =========================================================================
    internal static async Task EnsureSchemaAsync(AppDbContext db)
    {
        await FinanceModuleWave6Endpoints.EnsureSchemaAsync(db);
        if (_wave7SchemaReady) return;
        await _wave7SchemaLock.WaitAsync();
        try
        {
            if (_wave7SchemaReady) return;
            var isPg = db.Database.IsNpgsql();
            var idCol = isPg ? "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
            var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
            var pctCol = isPg ? "DOUBLE PRECISION" : "REAL";
            var conn = await OpenConnAsync(db);

            var ddls = new[]
            {
                @"CREATE TABLE IF NOT EXISTS Fin_Bank_TransportMinutes (
                    TransportMinutesNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DLCreatedDateTime TEXT NOT NULL DEFAULT '',
                    DLApprDateTime TEXT NOT NULL DEFAULT '',
                    DLTransportMinutesStatus TEXT NOT NULL DEFAULT 'A',
                    HTCAppr2DateTime TEXT NOT NULL DEFAULT '',
                    HTCTransportMinutesStatus TEXT NOT NULL DEFAULT 'A',
                    TransportMinutesStatus TEXT NOT NULL DEFAULT 'A',
                    FilePath TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    FlagWH TEXT NOT NULL DEFAULT '0',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Bank_TransportMinutesDetail (
                    Id {idCol},
                    TransportMinutesNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    ColorCode TEXT NOT NULL DEFAULT '',
                    ColorNameCombine TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    SO_Code TEXT NOT NULL DEFAULT '',
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    DeliveryOrderNo TEXT NOT NULL DEFAULT '',
                    DeliveryEndDate TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    TransportMinutesDtlStatus TEXT NOT NULL DEFAULT 'A',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Sto_DlvMinutes (
                    DlvMnNo TEXT PRIMARY KEY,
                    RefOrdNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    TranspReqType TEXT NOT NULL DEFAULT 'CARTRANSPORT',
                    TransporterCode TEXT NOT NULL DEFAULT '',
                    DlvStartDate TEXT NOT NULL DEFAULT '',
                    DlvEndDate TEXT NOT NULL DEFAULT '',
                    DeliveryExpectedDate TEXT NOT NULL DEFAULT '',
                    ExpectedDays INT NOT NULL DEFAULT 2,
                    FDlvMnStatus TEXT NOT NULL DEFAULT 'A',
                    TDlvMnStatus TEXT NOT NULL DEFAULT 'A',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Req_PaymentDiscount (
                    PaymentDiscountNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CreateDTime TEXT NOT NULL DEFAULT '',
                    CreateBy TEXT NOT NULL DEFAULT '',
                    PmtDctStatus TEXT NOT NULL DEFAULT 'NS',
                    DlrSignStatus TEXT NOT NULL DEFAULT 'P',
                    HTCSignStatus TEXT NOT NULL DEFAULT 'P',
                    HTCApprDTime TEXT NOT NULL DEFAULT '',
                    HTCApprBy TEXT NOT NULL DEFAULT '',
                    DlrSignDTime TEXT NOT NULL DEFAULT '',
                    DlrSignBy TEXT NOT NULL DEFAULT '',
                    HTCSignDTime TEXT NOT NULL DEFAULT '',
                    HTCSignBy TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    RejectDTime TEXT NOT NULL DEFAULT '',
                    RejectBy TEXT NOT NULL DEFAULT '',
                    RejectReason TEXT NOT NULL DEFAULT '',
                    CA_Subject TEXT NOT NULL DEFAULT '',
                    CA_Issuer TEXT NOT NULL DEFAULT '',
                    FilePath TEXT NOT NULL DEFAULT '',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    TotalDiscountPrice {numCol} NOT NULL DEFAULT 0,
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Req_PaymentDiscountDtl (
                    Id {idCol},
                    PaymentDiscountNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    BankGuaranteeNo TEXT NOT NULL DEFAULT '',
                    DateOpen TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    SO_Code TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    PG_DateEnd TEXT NOT NULL DEFAULT '',
                    FlagGuaranteeCarCancel TEXT NOT NULL DEFAULT '0',
                    UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    GuaranteeValue {numCol} NOT NULL DEFAULT 0,
                    DateStart TEXT NOT NULL DEFAULT '',
                    Term INT NOT NULL DEFAULT 0,
                    DateEnd TEXT NOT NULL DEFAULT '',
                    PaymentEndDatePhase1 TEXT NOT NULL DEFAULT '',
                    AmountPhase1 {numCol} NOT NULL DEFAULT 0,
                    DiscountDateNumberPhase1 INT NOT NULL DEFAULT 0,
                    DiscountPercentPhase1 {pctCol} NOT NULL DEFAULT 0,
                    DiscountPricePhase1 {numCol} NOT NULL DEFAULT 0,
                    PaymentEndDatePhase2 TEXT NOT NULL DEFAULT '',
                    AmountPhase2 {numCol} NOT NULL DEFAULT 0,
                    DiscountDateNumberPhase2 INT NOT NULL DEFAULT 0,
                    DiscountPercentPhase2 {pctCol} NOT NULL DEFAULT 0,
                    DiscountPricePhase2 {numCol} NOT NULL DEFAULT 0,
                    PaymentEndDatePhase3 TEXT NOT NULL DEFAULT '',
                    AmountPhase3 {numCol} NOT NULL DEFAULT 0,
                    DiscountDateNumberPhase3 INT NOT NULL DEFAULT 0,
                    DiscountPercentPhase3 {pctCol} NOT NULL DEFAULT 0,
                    DiscountPricePhase3 {numCol} NOT NULL DEFAULT 0,
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    TotalDiscountPrice {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_PRD_PaymentReqDiscount (
                    PRDiscountNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DealerName TEXT NOT NULL DEFAULT '',
                    AreaCode TEXT NOT NULL DEFAULT '',
                    SPSRCode TEXT NOT NULL DEFAULT '',
                    PRDiscountStatus TEXT NOT NULL DEFAULT 'P',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    Appr1Date TEXT NOT NULL DEFAULT '',
                    Appr1By TEXT NOT NULL DEFAULT '',
                    Appr2Date TEXT NOT NULL DEFAULT '',
                    Appr2By TEXT NOT NULL DEFAULT '',
                    TotalDealerRequest {numCol} NOT NULL DEFAULT 0,
                    TotalHTCAppr {numCol} NOT NULL DEFAULT 0,
                    FlagWH TEXT NOT NULL DEFAULT '0',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_PRD_PaymentReqDiscountDtl (
                    Id {idCol},
                    PRDiscountNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    DeliveryOutDate TEXT NOT NULL DEFAULT '',
                    DeliveryEndDate TEXT NOT NULL DEFAULT '',
                    DeliveryDate TEXT NOT NULL DEFAULT '',
                    DlrContractNo TEXT NOT NULL DEFAULT '',
                    SMName TEXT NOT NULL DEFAULT '',
                    CusInvoiceDate TEXT NOT NULL DEFAULT '',
                    UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    AmountDealerRequest {numCol} NOT NULL DEFAULT 0,
                    AmountHTCAppr {numCol} NOT NULL DEFAULT 0,
                    CustomerName TEXT NOT NULL DEFAULT '',
                    HTCApprDate TEXT NOT NULL DEFAULT '',
                    Status TEXT NOT NULL DEFAULT 'P',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_RD_ReqRedeem (
                    ReqDMNo TEXT PRIMARY KEY,
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    DMReqStatus TEXT NOT NULL DEFAULT 'P',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RD_ReqRedeemDtl (
                    Id {idCol},
                    ReqDMNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DealerName TEXT NOT NULL DEFAULT '',
                    SpecDesc TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    CQNo TEXT NOT NULL DEFAULT '',
                    CONo TEXT NOT NULL DEFAULT '',
                    DeclarationNo TEXT NOT NULL DEFAULT '',
                    MortageBankCode TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    PGBankCode TEXT NOT NULL DEFAULT '',
                    ReqRMNo TEXT NOT NULL DEFAULT '',
                    DRListCode TEXT NOT NULL DEFAULT '',
                    TypeDMReq TEXT NOT NULL DEFAULT 'GUARANTEE',
                    DMReqDtlStatus TEXT NOT NULL DEFAULT 'P',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    FinishDate TEXT NOT NULL DEFAULT '',
                    FinishBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_FnExp_Calc_FnExp_PmDc (
                    CaNo TEXT PRIMARY KEY,
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    DealerName TEXT NOT NULL DEFAULT '',
                    CreateDTime TEXT NOT NULL DEFAULT '',
                    CreateBy TEXT NOT NULL DEFAULT '',
                    DlrSignStatus TEXT NOT NULL DEFAULT 'P',
                    HTCSignStatus TEXT NOT NULL DEFAULT 'P',
                    FnExpStatus TEXT NOT NULL DEFAULT 'NS',
                    FnExpPercent {pctCol} NOT NULL DEFAULT 0,
                    PmtDsTCGPercent {pctCol} NOT NULL DEFAULT 0,
                    TermDate TEXT NOT NULL DEFAULT '',
                    TotalFnExpAmt {numCol} NOT NULL DEFAULT 0,
                    TotalPmtDsAmt {numCol} NOT NULL DEFAULT 0,
                    FilePath TEXT NOT NULL DEFAULT '',
                    DlrAppr1DTime TEXT NOT NULL DEFAULT '',
                    DlrAppr1By TEXT NOT NULL DEFAULT '',
                    HTCAppr1DTime TEXT NOT NULL DEFAULT '',
                    HTCAppr1By TEXT NOT NULL DEFAULT '',
                    HTCAppr2DTime TEXT NOT NULL DEFAULT '',
                    HTCAppr2By TEXT NOT NULL DEFAULT '',
                    DlrAppr2DTime TEXT NOT NULL DEFAULT '',
                    DlrAppr2By TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl (
                    Id {idCol},
                    CaNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SO_Code TEXT NOT NULL DEFAULT '',
                    UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    DepositAmt {numCol} NOT NULL DEFAULT 0,
                    GrtAmt {numCol} NOT NULL DEFAULT 0,
                    PaymentDate TEXT NOT NULL DEFAULT '',
                    DaysCount INT NOT NULL DEFAULT 0,
                    FnExpAmt {numCol} NOT NULL DEFAULT 0,
                    PmtDsTCGAmt {numCol} NOT NULL DEFAULT 0,
                    Remark TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )"
            };

            foreach (var ddl in ddls)
                await ExecAsync(conn, ddl);

            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_DMS40_FnExp_Calc_FnExp_PmDc", "TermPrevFrom", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_DMS40_FnExp_Calc_FnExp_PmDc", "TermPrevTo", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_DMS40_FnExp_Calc_FnExp_PmDc", "TermFrom", "TEXT NOT NULL DEFAULT ''");
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_DMS40_FnExp_Calc_FnExp_PmDc", "TermTo", "TEXT NOT NULL DEFAULT ''");
            await FnExpPmDcCalculator.EnsureColumnsAsync(conn, isPg, numCol);

            // Idempotent seed dữ liệu mẫu Wave 7
            var now = NowStr();
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var pastDay = DateTime.Now.AddDays(-12).ToString("yyyy-MM-dd");

            var tmCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Bank_TransportMinutes");
            if (tmCnt is not null && I(tmCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Bank_TransportMinutes
                    (TransportMinutesNo, DealerCode, DLCreatedDateTime, DLApprDateTime, DLTransportMinutesStatus,
                     HTCAppr2DateTime, HTCTransportMinutesStatus, TransportMinutesStatus, FilePath, Remark, FlagWH, LogLUDateTime, LogLUBy)
                    VALUES ('BBBG-SEED-2026-001', 'VN049', @now, @now, 'A', @now, 'A', 'A', '/UploadedFiles/TM/BBBG-SEED-2026-001.pdf', 'BBBG đã ký 2 bên', '0', @now, 'system')",
                    ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Bank_TransportMinutesDetail
                    (TransportMinutesNo, CarID, VIN, ModelCode, SpecCode, ColorCode, ColorNameCombine, EngineNo, SO_Code,
                     DlrCtrNo, DeliveryOrderNo, DeliveryEndDate, GuaranteeNo, BankCode, BankCodeMonitor, TransportMinutesDtlStatus, LogLUDateTime, LogLUBy)
                    VALUES ('BBBG-SEED-2026-001', 'CAR-W4-001', 'RLUB123456789W401', 'ACCENT', 'ACC-1.5AT', 'W', 'Trắng / Đen', 'G4FGW4001', 'SO-W4-001',
                            'HD-SEED-2026-001', 'DO-SEED-2026-001', @dt, 'GRT-SEED-2026-001', 'TCB', 'VCB', 'A', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var stoCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Sto_DlvMinutes");
            if (stoCnt is not null && I(stoCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Sto_DlvMinutes
                    (DlvMnNo, RefOrdNo, DealerCode, VIN, CarID, TranspReqType, TransporterCode, DlvStartDate, DlvEndDate,
                     DeliveryExpectedDate, ExpectedDays, FDlvMnStatus, TDlvMnStatus, LogLUDateTime, LogLUBy)
                    VALUES
                    ('DLVMN-SEED-001', 'DO-SEED-2026-002', 'VN049', 'RLUB123456789W701', 'CAR-W7-001', 'CARTRANSPORT', 'VT-TC', @past, @past, @past, 2, 'A', 'A', @now, 'system'),
                    ('DLVMN-SEED-002', 'DO-SEED-2026-003', 'VN015', 'RLUB123456789W702', 'CAR-W7-002', 'CARTRANSPORT', 'VT-TC', @td, '', @td, 5, 'A', 'A', @now, 'system')",
                    ("@past", pastDay), ("@td", today), ("@now", now));
            }

            var pdCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_Req_PaymentDiscount");
            if (pdCnt is not null && I(pdCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_Req_PaymentDiscount
                    (PaymentDiscountNo, DealerCode, CreateDTime, CreateBy, PmtDctStatus, DlrSignStatus, HTCSignStatus,
                     TotalAmount, TotalDiscountPrice, Remark, LogLUDateTime, LogLUBy)
                    VALUES ('PDC-SEED-2026-001', 'VN049', @now, 'system', 'NS', 'P', 'P', 250000000, 3750000, 'Đề nghị chiết khấu thanh toán mẫu', @now, 'system')",
                    ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_Req_PaymentDiscountDtl
                    (PaymentDiscountNo, DealerCode, GuaranteeNo, BankGuaranteeNo, DateOpen, BankCode, SpecDescription, SO_Code, CarID, VIN,
                     UnitPriceActual, GuaranteeValue, DateStart, Term, DateEnd,
                     PaymentEndDatePhase1, AmountPhase1, DiscountDateNumberPhase1, DiscountPercentPhase1, DiscountPricePhase1,
                     TotalAmount, TotalDiscountPrice, LogLUDateTime, LogLUBy)
                    VALUES ('PDC-SEED-2026-001', 'VN049', 'GRT-SEED-2026-001', 'BL-TCB-2026-001', @dt, 'TCB', 'Accent 1.5 AT', 'SO-W4-001', 'CAR-W4-001', 'RLUB123456789W401',
                            600000000, 500000000, @dt, 30, @dt, @dt, 250000000, 10, 1.5, 3750000, 250000000, 3750000, @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var prdCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_PRD_PaymentReqDiscount");
            if (prdCnt is not null && I(prdCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_PRD_PaymentReqDiscount
                    (PRDiscountNo, DealerCode, DealerName, AreaCode, SPSRCode, PRDiscountStatus, CreatedDate, CreatedBy,
                     TotalDealerRequest, TotalHTCAppr, FlagWH, Remark, LogLUDateTime, LogLUBy)
                    VALUES ('PRD-SEED-2026-001', 'VN049', 'Hyundai Giải Phóng', 'MB', 'SPSR-2026-01', 'P', @now, 'system', 15000000, 0, '0', 'Hỗ trợ bán hàng tháng 12', @now, 'system')",
                    ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_PRD_PaymentReqDiscountDtl
                    (PRDiscountNo, CarID, VIN, SpecCode, SpecDescription, DeliveryOutDate, DeliveryEndDate, DeliveryDate,
                     DlrContractNo, SMName, CusInvoiceDate, UnitPriceActual, AmountDealerRequest, AmountHTCAppr,
                     CustomerName, HTCApprDate, Status, LogLUDateTime, LogLUBy)
                    VALUES ('PRD-SEED-2026-001', 'CAR-W7-PRD-01', 'RLUB123456789W790', 'ACC-1.5AT', 'Accent 1.5 AT', @dt, @dt, @dt,
                            'HD-BL-001', 'Nguyễn Văn B', @dt, 580000000, 15000000, 0, 'Trần Văn C', @dt, 'P', @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            var rdCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_RD_ReqRedeem");
            if (rdCnt is not null && I(rdCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_RD_ReqRedeem (ReqDMNo, CreatedDate, CreatedBy, DMReqStatus, Remark, LogLUDateTime, LogLUBy)
                    VALUES ('DM-SEED-2026-001', @now, 'system', 'P', 'Đề nghị giải chấp mẫu', @now, 'system')", ("@now", now));
                await ExecAsync(conn, @"INSERT INTO Fin_RD_ReqRedeemDtl
                    (ReqDMNo, CarID, VIN, DealerCode, DealerName, SpecDesc, EngineNo, CQNo, CONo, DeclarationNo,
                     MortageBankCode, GuaranteeNo, PGBankCode, ReqRMNo, TypeDMReq, DMReqDtlStatus, LogLUDateTime, LogLUBy)
                    VALUES ('DM-SEED-2026-001', 'CAR-W5-001', 'RLUB123456789W501', 'VN049', 'Hyundai Giải Phóng', 'Accent 1.5 AT', 'G4FGW5001', 'CQ-W5-001', 'CO-W5-001', 'TKHQ-W5-001',
                            'TCB', 'GRT-SEED-2026-001', 'TCB', 'RM-SEED-2026-001', 'GUARANTEE', 'P', @now, 'system')",
                    ("@now", now));
            }

            var feCnt = await QuerySingleAsync(conn, "SELECT COUNT(*) AS Cnt FROM Fin_DMS40_FnExp_Calc_FnExp_PmDc");
            if (feCnt is not null && I(feCnt, "Cnt") == 0)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_DMS40_FnExp_Calc_FnExp_PmDc
                    (CaNo, DlrCtrNo, DealerCode, DealerName, CreateDTime, CreateBy, DlrSignStatus, HTCSignStatus, FnExpStatus,
                     FnExpPercent, PmtDsTCGPercent, TermDate, TotalFnExpAmt, TotalPmtDsAmt, Remark, LogLUDateTime, LogLUBy)
                    VALUES ('CA-SEED-2026-001', 'HD-SEED-2026-001', 'VN049', 'Hyundai Giải Phóng', @now, 'system', 'P', 'P', 'NS',
                            8.5, 1.2, @dt, 4250000, 600000, 'Tính chi phí TC DMS40 mẫu', @now, 'system')",
                    ("@now", now), ("@dt", today));
                await ExecAsync(conn, @"INSERT INTO Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl
                    (CaNo, CarID, VIN, SpecCode, SO_Code, UnitPriceActual, DepositAmt, GrtAmt, PaymentDate, DaysCount, FnExpAmt, PmtDsTCGAmt, LogLUDateTime, LogLUBy)
                    VALUES ('CA-SEED-2026-001', 'CAR-W4-001', 'RLUB123456789W401', 'ACC-1.5AT', 'SO-W4-001', 600000000, 60000000, 540000000, @dt, 30, 4250000, 600000, @now, 'system')",
                    ("@dt", today), ("@now", now));
            }

            // Đảm bảo hợp đồng mẫu DMS40 chưa chọn BankCodeMD để test FrmDMS40_SelectedBankMD
            var openCtr = await QuerySingleAsync(conn, "SELECT DlrCtrNo FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = 'HD-W7-OPEN-001'");
            if (openCtr is null)
            {
                await ExecAsync(conn, @"INSERT INTO Fin_DMS40_CT_DealerContract
                    (DlrCtrNo, DealerCode, CreateDTime, CreateBy, ContractDate, DlrSignStatus, HTCSignStatus, DlrCtrStatus,
                     BankCodeMD, DCPType, TotalAmount, UnitPriceActual, DepositPercent, GuaranteePercent, GuaranteeDays, pmt_PMTermNo, LogLUDateTime, LogLUBy)
                    VALUES ('HD-W7-OPEN-001', 'VN049', @now, 'system', @dt, 'A', 'A2', 'S', '', 'BL', 600000000, 600000000, 10, 90, 30, 'PMT-SEED-2026-01', @now, 'system')",
                    ("@now", now), ("@dt", today));
            }

            _wave7SchemaReady = true;
        }
        finally
        {
            _wave7SchemaLock.Release();
        }
    }
}

// =========================================================================
// DTOs Wave 7 FINAL (16 màn Finance cuối cùng)
// =========================================================================
public record FinUpdatePenaltyRealItemDto(string? DealerCode, string? SOCode, decimal? PenalizeActual);
public record FinUpdatePenaltyRealDto(List<FinUpdatePenaltyRealItemDto>? Items);

public record FinReqPaymentDiscountDetailDto(
    string? GuaranteeNo, string? BankGuaranteeNo, string? DateOpen, string? BankCode,
    string? SpecDescription, string? SOCode, string? CarId, string? VIN, string? PG_DateEnd,
    string? FlagGuaranteeCarCancel, decimal? UnitPriceActual, decimal? GuaranteeValue,
    string? DateStart, int? Term, string? DateEnd,
    string? PaymentEndDatePhase1, decimal? AmountPhase1, int? DiscountDateNumberPhase1, decimal? DiscountPercentPhase1, decimal? DiscountPricePhase1,
    string? PaymentEndDatePhase2, decimal? AmountPhase2, int? DiscountDateNumberPhase2, decimal? DiscountPercentPhase2, decimal? DiscountPricePhase2,
    string? PaymentEndDatePhase3, decimal? AmountPhase3, int? DiscountDateNumberPhase3, decimal? DiscountPercentPhase3, decimal? DiscountPricePhase3,
    decimal? TotalAmount, decimal? TotalDiscountPrice);

public record FinReqPaymentDiscountSaveDto(
    string? PaymentDiscountNo, string? DealerCode, string? Remark, List<FinReqPaymentDiscountDetailDto>? Details);

public record FinPaymentDiscountSignDto(string? CA_Subject = null, string? CA_Issuer = null, string? FilePath = null);
public record FinPaymentDiscountActionDto(string? Action = null, string? Reason = null);

public record FinPrdPaymentDiscountDetailDto(
    string? CarId, string? VIN, string? SpecCode, string? SpecDescription,
    string? DeliveryOutDate, string? DeliveryEndDate, string? DeliveryDate,
    string? DlrContractNo, string? SMName, string? CusInvoiceDate,
    decimal? UnitPriceActual, decimal? AmountDealerRequest, decimal? AmountHTCAppr,
    string? CustomerName, string? HTCApprDate);

public record FinPrdPaymentDiscountCreateDto(
    string? PRDiscountNo, string? DealerCode, string? DealerName, string? AreaCode,
    string? SPSRCode, string? Remark, List<FinPrdPaymentDiscountDetailDto>? Details);

public record FinPrdImportItemDto(string? PRDiscountNo, string? VIN, decimal? AmountHTCAppr);
public record FinPrdImportMultiDto(List<FinPrdImportItemDto>? Items);
public record FinPrdActionListDto(List<string>? PRDiscountNos);

public record FinSelectBankMdDto(string? BankCodeMD);

public record FinRedeemDetailDto(
    string? CarId, string? VIN, string? DealerCode, string? DealerName, string? SpecDesc,
    string? EngineNo, string? CQNo, string? CONo, string? DeclarationNo,
    string? MortageBankCode, string? GuaranteeNo, string? PGBankCode,
    string? ReqRMNo, string? DRListCode, string? TypeDMReq);

public record FinRedeemCreateDto(string? ReqDMNo, string? Remark, List<FinRedeemDetailDto>? Details);
public record FinRedeemApproveDto(List<string>? VINs);

public record FinFnExpDetailDto(
    string? CarId, string? VIN, string? SpecCode, string? SOCode,
    decimal? UnitPriceActual, decimal? DepositAmt, decimal? GrtAmt,
    string? PaymentDate, int? DaysCount, decimal? FnExpAmt, decimal? PmtDsTCGAmt, string? Remark);

public record FinFnExpSaveDto(
    string? CaNo, string? DlrCtrNo, string? DealerCode, string? DealerName,
    decimal? FnExpPercent, decimal? PmtDsTCGPercent, string? TermDate,
    string? Remark, List<FinFnExpDetailDto>? Details,
    string? TermPrevFrom = null, string? TermPrevTo = null, string? TermFrom = null, string? TermTo = null);

public record FinFnExpCaListDto(List<string>? CaNos);
