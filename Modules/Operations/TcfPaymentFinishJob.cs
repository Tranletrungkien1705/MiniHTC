using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Modules.Legacy;

namespace MiniHTC.Services;

/// <summary>Một dòng sao kê ngân hàng do TCF trả về (`Bank_BankStatementDtl`).</summary>
public sealed record TcfStatementLine(string AutoId, string BSInputNo, DateTime? PostedAt, decimal? CreditAmount, string Remark,
    string AccountNo, string AccountingRecordNo, string FlagLoaiGD);

public sealed record TcfFinishResult(IReadOnlyList<string> Approved, IReadOnlyList<string> Skipped);

/// <summary>
/// Hoàn tất thanh toán theo sao kê TCF — `Job_Auto_PaymentFinish` (2010.HTC `TCFIntergration/BizHTC.TCFIntergration.cs:8131-8790`):
/// phiếu chờ duyệt trong 5 ngày gần nhất chỉ được duyệt khi khớp một dòng tiền vào về tài khoản nhận, số tiền và nội dung.
/// Cấu hình: TCF_API_URL, TCF_GW_USER, TCF_GW_PASSWORD, TCF_WA_USER, TCF_WA_PASSWORD.
/// </summary>
public static class TcfPaymentFinishJob
{
    /// <summary>Gọi TCF lấy sao kê. Chạy TRƯỚC khi mở giao dịch. Trả null là không có phiếu chờ nên không gọi.</summary>
    public static async Task<List<TcfStatementLine>?> FetchAsync(AppDbContext db, Guid orgId, HttpClient http, IConfiguration cfg, DateTime now)
    {
        var from = now.Date.AddDays(-5);
        var payments = await db.PmtPayments.AsNoTracking()
            .Where(p => p.OrgId == orgId && p.PaymentStatus == "P" && p.CreatedDate >= from && p.CreatedDate <= now)
            .Select(p => p.BankAccountReceive).ToListAsync();
        if (payments.Count == 0) return null;

        string[] keys = ["TCF_API_URL", "TCF_GW_USER", "TCF_GW_PASSWORD", "TCF_WA_USER", "TCF_WA_PASSWORD"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0)
            throw new Dms40SoAutoStop(503, $"Chưa cấu hình kết nối TCF ({string.Join(", ", missing)}) — chưa duyệt phiếu thanh toán nào.");

        // Số tài khoản được ghép vào mệnh đề lọc của TCF nên bỏ giá trị có ký tự lạ.
        var accounts = payments.Select(Up).Where(a => a != "" && a.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ' ')).Distinct().ToList();
        if (accounts.Count == 0) return null;
        var body = new Dictionary<string, string>
        {
            ["Tid"] = now.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture),
            ["GwUserCode"] = cfg["TCF_GW_USER"]!, ["GwPassword"] = cfg["TCF_GW_PASSWORD"]!,
            ["WAUserCode"] = cfg["TCF_WA_USER"]!, ["WAUserPassword"] = cfg["TCF_WA_PASSWORD"]!,
            ["Ft_RecordStart"] = "0", ["Ft_RecordCount"] = "12345600", ["Rt_Cols_Bank_BankStatementDtl"] = "*",
            ["Ft_WhereClause"] = string.Create(CultureInfo.InvariantCulture,
                $"Bank_BankStatementDtl.ThoiDiemGiaoDichDTime >= '{from:yyyy-MM-dd HH:mm:ss}'  and Bank_BankStatementDtl.ThoiDiemGiaoDichDTime <= '{now:yyyy-MM-dd HH:mm:ss}'  and Bank_BankStatementDtl.PaymentCodeDMS isnull  and Bank_BankStatementDtl.AccountNoBankNhan in '{string.Join(",", accounts)}'"),
        };
        try
        {
            using var res = await http.PostAsJsonAsync(cfg["TCF_API_URL"]!.Trim().TrimEnd('/') + "/api/BankBankStatement/WA_Bank_BankStatementDtl_Get", body,
                new JsonSerializerOptions());   // giữ nguyên hoa thường của tên trường
            if (!res.IsSuccessStatusCode) throw Bad($"HTTP {(int)res.StatusCode}");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Success", out var ok) || ok.ValueKind != JsonValueKind.True)
                throw Bad("TCF báo không thành công");
            if (!root.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("Lst_Bank_BankStatementDtl", out var list) || list.ValueKind != JsonValueKind.Array)
                throw Bad("dữ liệu trả về thiếu danh sách sao kê");
            return list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => new TcfStatementLine(Text(e, "AutoId"), Text(e, "BSInputNo"),
                DateTime.TryParse(Text(e, "ThoiDiemHachToanDTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null,
                decimal.TryParse(Text(e, "ValGhiCo"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null,
                Text(e, "RemarkNDCT"), Text(e, "AccountNoBankNhan"), Text(e, "SoChungTuKT"), Text(e, "FlagLoaiGD"))).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException or InvalidOperationException)
        {
            throw Bad("không kết nối được hoặc dữ liệu sai định dạng");
        }
    }

    /// <summary>Đối chiếu và duyệt trong giao dịch của nơi gọi; phiếu vi phạm kiểm tra thì bỏ qua, duyệt tiếp phiếu sau như nguồn.</summary>
    public static async Task<TcfFinishResult> ApproveAsync(AppDbContext db, Guid orgId, DateTime now, IReadOnlyList<TcfStatementLine> lines)
    {
        if (lines.Count == 0) return new([], []);
        var from = now.Date.AddDays(-5);
        var payments = await db.PmtPayments.AsTracking()
            .Where(p => p.OrgId == orgId && p.PaymentStatus == "P" && p.CreatedDate >= from && p.CreatedDate <= now).OrderBy(p => p.PaymentNo).ToListAsync();
        var nos = payments.Select(p => p.PaymentNo).ToList();
        var types = (await (from d in db.PmtPaymentDetails
                            join g in db.BankGuarantees.Where(x => x.OrgId == orgId) on d.GuaranteeNo equals g.GuaranteeNo into gs
                            from g in gs.DefaultIfEmpty()
                            where d.OrgId == orgId && nos.Contains(d.PaymentNo)
                            select new { d.PaymentNo, d.GuaranteeNo, GuaranteeType = g == null ? null : g.GuaranteeType }).ToListAsync())
            .ToLookup(x => x.PaymentNo, x => PaymentType(x.GuaranteeNo, x.GuaranteeType));
        var activeDealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId && d.FlagActive == "1").Select(d => d.DealerCode).ToListAsync()).Select(Up).ToHashSet();

        List<string> approved = [], skipped = [];
        foreach (var p in payments)
        {
            var line = Match(lines, p.PaymentNo, p.DealerCode, p.BankAccountReceive, p.TotalAmount, types[p.PaymentNo].OfType<string>().Distinct().ToList());
            if (line is null) continue;
            // Kiểm trước khi ghi cho kết quả giống nguồn (kiểm sau ghi rồi hoàn tác): các phép cộng dồn đều tính cả phiếu 'P'.
            var error = !activeDealers.Contains(Up(p.DealerCode)) ? $"đại lý {p.DealerCode} không tồn tại hoặc đã ngừng hoạt động"
                : await CheckAsync(db, orgId, p.PaymentNo)
                  ?? (await PmtCheck.OverDeposit(db, orgId, p.PaymentNo) is null ? null : "tổng cọc và bảo lãnh vượt giá xe");
            if (error is not null) { skipped.Add($"{p.PaymentNo}: {error}"); continue; }

            p.PaymentStatus = "A";
            p.AccountingRecordNo = line.AccountingRecordNo;
            p.TCF_RemarkTranfer = line.Remark;
            p.TCF_AutoId = line.AutoId;
            p.TCF_BSInputNo = line.BSInputNo;
            p.FlagDMS_TCF = "1";
            p.PaymentEndDate = line.PostedAt?.Date;
            p.ApprovedDate = now;
            p.ApprovedBy = "WSHTC";   // nguồn ghi cứng tài khoản hệ thống khi khớp TCF
            p.RemarkReason = "";
            p.LogLUDateTime = now;
            p.LogLUBy = "HTC.JobAppPayment";
            approved.Add(p.PaymentNo);
        }
        return new(approved, skipped);
    }

    /// <summary>TTC: cọc; TTBL: bảo lãnh; TTLC: LC. Loại bảo lãnh khác thì nguồn để trống nên không khớp được.</summary>
    public static string? PaymentType(string? guaranteeNo, string? guaranteeType) =>
        string.IsNullOrWhiteSpace(guaranteeNo) ? "TTC" : Up(guaranteeType) switch { "BL" => "TTBL", "LCUP" or "LCTC" => "TTLC", _ => null };

    /// <summary>
    /// Khớp tài khoản nhận, số tiền và nội dung có đủ số phiếu, loại thanh toán, mã đại lý; lấy dòng hạch toán mới nhất,
    /// rồi mới xét dòng đó phải là ghi Có (FlagLoaiGD = 1) như nguồn.
    /// </summary>
    public static TcfStatementLine? Match(IReadOnlyList<TcfStatementLine> lines, string paymentNo, string dealerCode, string? account, decimal? amount, IReadOnlyList<string> types)
    {
        bool Has(TcfStatementLine l, string s) => l.Remark.Contains(s, StringComparison.OrdinalIgnoreCase);
        var last = lines.Where(l => Up(account) != "" && Up(l.AccountNo) == Up(account) && l.CreditAmount is not null && l.CreditAmount == amount
                && Has(l, paymentNo) && Has(l, dealerCode) && types.Any(t => Has(l, t)))
            .OrderByDescending(l => l.PostedAt ?? DateTime.MinValue).FirstOrDefault();
        return last?.FlagLoaiGD == "1" ? last : null;
    }

    /// <summary>`myPmt_Payment_Check_01` (2010.HTC `BizHTC.Payment.cs:1224`). Trả câu lỗi, null là hợp lệ.</summary>
    private static async Task<string?> CheckAsync(AppDbContext db, Guid orgId, string paymentNo)
    {
        var details = await db.PmtPaymentDetails.AsNoTracking().Where(d => d.OrgId == orgId && d.PaymentNo == paymentNo && d.CarId != null).ToListAsync();
        var carIds = details.Select(d => d.CarId!).Distinct().ToList();
        var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && c.CarId != null && carIds.Contains(c.CarId)).ToListAsync())
            .GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());
        var carByVin = cars.Values.Where(c => !string.IsNullOrWhiteSpace(c.VIN)).GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First().CarId!);
        var vins = carByVin.Keys.ToList();
        var guarantees = (await (from d in db.BankGuaranteeDtls
                                 join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                 where d.OrgId == orgId && g.OrgId == orgId && ((d.CarId != null && carIds.Contains(d.CarId)) || vins.Contains(d.VIN))
                                 select new { d.CarId, d.VIN, g.GuaranteeNo, d.GuaranteeDetailStatus, d.GrtValue }).ToListAsync())
            .Select(g => (Car: string.IsNullOrWhiteSpace(g.CarId) ? carByVin.GetValueOrDefault(g.VIN, "") : g.CarId, g.GuaranteeNo, Status: g.GuaranteeDetailStatus, Value: g.GrtValue)).ToList();
        var paid = (await (from d in db.PmtPaymentDetails
                           join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                           where d.OrgId == orgId && p.OrgId == orgId && d.CarId != null && carIds.Contains(d.CarId)
                                 && (p.PaymentStatus == "P" || p.PaymentStatus == "A" || p.PaymentStatus == "F")
                           select new { d.CarId, d.GuaranteeNo, d.Amount }).ToListAsync())
            .ToLookup(x => x.CarId!, x => (Deposit: string.IsNullOrWhiteSpace(x.GuaranteeNo), Amount: x.Amount ?? 0m));

        foreach (var d in details)
        {
            var car = cars.GetValueOrDefault(d.CarId!);
            if (car?.FlagActive is not null && car.FlagActive != "1") return $"xe {d.CarId} đã bị hủy";
            var isDeposit = string.IsNullOrWhiteSpace(d.GuaranteeNo);
            var deposits = paid[d.CarId!].Where(x => x.Deposit).Sum(x => x.Amount);
            var byGuarantee = paid[d.CarId!].Where(x => !x.Deposit).Sum(x => x.Amount);
            if (d.Amount < 0m)
            {
                if ((isDeposit ? deposits : byGuarantee) < 0m) return $"xe {d.CarId} rút quá số đã nộp";
                continue;
            }
            if (d.Amount is null or 0m) continue;

            if (!isDeposit && guarantees.Any(g => g.Car == d.CarId && g.GuaranteeNo == d.GuaranteeNo && g.Status is not ("A" or "F")))
                return $"bảo lãnh {d.GuaranteeNo} của xe {d.CarId} chưa có hiệu lực";
            var active = guarantees.Where(g => g.Car == d.CarId && g.Status is "A" or "F").Select(g => g.Value).DefaultIfEmpty(0m).ToList();
            foreach (var value in active)
            {
                // Nguồn dùng cùng phép so "cọc vượt nghĩa vụ" cho cả dòng nộp bảo lãnh, dù ghi chú nói là kiểm cọc đã đủ.
                if (car?.UnitPriceActual is decimal price && paid[d.CarId!].Any(x => x.Deposit) && Math.Round(deposits - (price - value), 2) > 0m)
                    return $"xe {d.CarId} có tổng cọc vượt nghĩa vụ cọc";
                if (!isDeposit && Math.Round(byGuarantee - value, 2) > 0m) return $"xe {d.CarId} có tổng thanh toán vượt giá trị bảo lãnh";
            }
            if (car?.UnitPriceActual is decimal total && Math.Round(deposits + byGuarantee - total, 2) > 0m) return $"xe {d.CarId} có tổng thanh toán vượt giá xe";
        }
        return null;
    }

    private static Dms40SoAutoStop Bad(string why) => new(502, $"Lấy sao kê từ TCF không thành công ({why}) — chưa duyệt phiếu thanh toán nào.");

    private static string Text(JsonElement e, string name) => !e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? "" : v.ToString().Trim();

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
