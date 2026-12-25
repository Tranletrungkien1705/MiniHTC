using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

public sealed record BankingTransSaveError(string Code, string Message);

/// <summary>Các trường nhánh giải ngân thanh toán (GNTT) mà nguồn kiểm khi lưu.</summary>
public sealed record BankingTransPmtCheck
{
    public string? PaymentNo { get; init; }
    public int LoanPeriod { get; init; }
    public decimal InterestRate { get; init; }
    public DateTime? DisbursementRequestDate { get; init; }
    public DateTime? FirstInterestPmtDate { get; init; }
    public string? CreditContractNo { get; init; }
    public DateTime? CreditContractDate { get; init; }
    public string? Purpose { get; init; }
    public string? Representative { get; init; }
    public string? FlagAuthority { get; init; }
    public string? AuthorityInfo { get; init; }
    public string? PaymentAccount { get; init; }
    public decimal? LoanLimit { get; init; }
    public decimal? AmountDisbursed { get; init; }
}

/// <summary>
/// Quy tắc lưu đề nghị giao dịch ngân hàng: FrmDeNghiGDNganHang.cs:2716-3566 (btnSave_Click) và phần kiểm phía máy chủ
/// của RQ_BankingTransactions_SaveX_20220817 (BizHTC.VietinBank.cs:7638).
/// </summary>
public static class BankingTransSaveGuard
{
    private const string LcWithDeposit = "UPLCBGUT";
    private const string HtcCompany = "Công ty Cổ phần Liên doanh Ô tô Hyundai Thành Công Việt Nam";
    private const string HtcAddress = "Khu công nghiệp Gián Khẩu, Xã Gia Trấn, Huyện Gia Viễn, Tỉnh Ninh Bình";
    private const string HtcTaxCode = "2700919392";
    private const string HtcOffice = "Tầng 12, Thành Công Tower, số 79 Dịch Vọng Hậu, Quận Cầu Giấy, Hà Nội";

    public static bool IsVietinBank(string? bankCode) => (bankCode ?? "").Contains("VIETINBANK", StringComparison.OrdinalIgnoreCase);

    /// <summary>Nhánh GNTT. <paramref name="accountMatches"/>: số tài khoản đang hoạt động của đại lý trùng số đã chọn, nguồn đòi đúng 1.</summary>
    public static BankingTransSaveError? CheckPmt(string bankCode, string? bankLending, BankingTransPmtCheck p, int accountMatches)
    {
        if (Blank(p.PaymentNo)) return Invalid("Chưa điền số thanh toán!");
        if (!string.Equals(bankCode.Trim(), (bankLending ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            return new("ErrHTC.RQ_BankingTransactions_Save_BankLendingNotMatched",
                $"Ngân hàng cho vay của thanh toán '{p.PaymentNo!.Trim()}' không phải ngân hàng của đề nghị!");
        if (p.DisbursementRequestDate is null) return Invalid("Giải ngân thanh toán chưa chọn Ngày đề nghị giải ngân!");
        if (p.LoanPeriod < 0) return Invalid("Kỳ hạn vay không được nhỏ hơn 0!");
        if (p.InterestRate < 0) return Invalid("Lãi suất phải lớn hơn hoặc bằng 0!");
        if (!IsVietinBank(bankCode)) return null;

        if (p.FirstInterestPmtDate is null) return Invalid("Giải ngân thanh toán chưa chọn Ngày trả lãi đầu tiên!");
        if (Blank(p.CreditContractNo)) return Invalid("Giải ngân thanh toán chưa có Số hợp đồng Cấp tín dụng!");
        if (p.CreditContractDate is null) return Invalid("Giải ngân thanh toán chưa có Ngày hợp đồng cấp tín dụng!");
        if (Blank(p.Purpose)) return Invalid("Giải ngân thanh toán chưa có Mục đích sử dụng khoản nợ!");
        if (Blank(p.Representative)) return Invalid("Giải ngân thanh toán chưa có Người đại diện!");
        if (On(p.FlagAuthority) && Blank(p.AuthorityInfo)) return Invalid("Giải ngân thanh toán chưa có Thông tin ủy quyền!");
        if (Blank(p.PaymentAccount)) return Invalid("Giải ngân thanh toán chưa có Số tài khoản thanh toán!");
        if (p.LoanLimit is null) return Invalid("Giải ngân thanh toán chưa có Số tiền cam kết cho vay!");
        if (p.LoanLimit < 0) return Invalid("Giải ngân thanh toán Số tiền cam kết cho vay phải là số nguyên dương!");
        if (p.AmountDisbursed is null) return Invalid("Giải ngân thanh toán chưa có Số tiền đã giải ngân!");
        if (p.AmountDisbursed < 0) return Invalid("Giải ngân thanh toán Số tiền đã giải ngân phải là số nguyên dương!");
        if (accountMatches != 1) return Invalid("Giải ngân thanh toán Số tài khoản thanh toán không hợp lệ!");
        return null;
    }

    /// <summary>Kiểm nhánh GNTT trên bộ bảng Fin_*; trả kèm ngân hàng của tài khoản thanh toán.</summary>
    internal static async Task<(BankingTransSaveError? Error, string PaymentBankCode)> CheckFinPmtAsync(
        DbConnection conn, string dealerCode, string bankCode, BankingTransPmtCheck p)
    {
        var payment = await FinanceModuleEndpoints.QuerySingleAsync(conn,
            "SELECT BankLending FROM Fin_Pmt_Payment WHERE PaymentNo = @pm", ("@pm", (p.PaymentNo ?? "").Trim()));
        var accounts = IsVietinBank(bankCode)
            ? await FinanceModuleEndpoints.QueryRowsAsync(conn,
                "SELECT BankCode FROM Fin_Mst_BankAccount WHERE AccountNo = @acc AND DealerCode = @dl AND FlagActive = '1'",
                new List<(string, object?)> { ("@acc", (p.PaymentAccount ?? "").Trim()), ("@dl", dealerCode) })
            : [];
        var error = CheckPmt(bankCode, payment is null ? null : FinanceModuleEndpoints.S(payment, "BankLending"), p, accounts.Count);
        return (error, accounts.Count == 1 ? FinanceModuleEndpoints.S(accounts[0], "BankCode") : "");
    }

    public static DateTime? ParseDate(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Kiểm trọn gói chi tiết đề nghị và chuẩn hoá các trường nguồn tự điền hoặc bỏ trống khi lưu.</summary>
    public static async Task<(BankingTransSaveError? Error, RqBtDetailDto Dto)> PrepareDetailAsync(
        AppDbContext db, Guid orgId, string? bankCode, string? dealerCode, RqBtDetailDto dto)
    {
        (BankingTransSaveError?, RqBtDetailDto) Fail(string message) => (Invalid(message), dto);

        var bank = (bankCode ?? "").Trim();
        if (bank == "") return Fail("Chưa chọn ngân hàng!");

        var hasPmt = dto.Pmt is not null || Any(dto.PmtDtls);
        var hasPmtLc = dto.PmtLC is not null || Any(dto.PmtLCDtls);
        var hasGrt = dto.Grt is not null || Any(dto.GrtDtls);
        var hasLc = dto.GrtLC is not null || Any(dto.GrtLCDtls);
        if (hasPmt && hasPmtLc) return Fail("Chỉ được chọn Giải ngân thanh toán hoặc Giải ngân trả nợ LC!");
        if (hasGrt && hasLc) return Fail("Chỉ được chọn Phát hành BL hoặc Phát hành LC!");

        var assembly = await AssemblyByCarAsync(db, orgId,
            (dto.PmtDtls ?? []).Select(d => d.CarId).Concat((dto.GrtDtls ?? []).Select(d => d.CarId)).Concat((dto.GrtLCDtls ?? []).Select(d => d.CarId)));

        if (hasPmt)
        {
            var p = dto.Pmt;
            var paymentNo = (p?.PaymentNo ?? "").Trim();
            var payment = await db.PmtPayments.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.PaymentNo == paymentNo);
            if (paymentNo != "" && payment is null) return Fail($"Số thanh toán '{paymentNo}' không tồn tại.");

            var vietin = IsVietinBank(bank);
            var accountNo = (p?.PaymentAccount ?? "").Trim();
            var accountBanks = vietin && accountNo != ""
                ? await db.BankAccounts.Where(a => a.OrgId == orgId && a.AccountNo == accountNo && a.DealerCode == dealerCode && a.FlagActive == "1")
                    .Select(a => a.BankCode).ToListAsync()
                : [];
            var error = CheckPmt(bank, payment?.BankLending, new BankingTransPmtCheck
            {
                PaymentNo = p?.PaymentNo, LoanPeriod = p?.LoanPeriod ?? 0, InterestRate = p?.InterestRate ?? 0m,
                DisbursementRequestDate = p?.DisbursementRequestDate, FirstInterestPmtDate = p?.FirstInterestPmtDate,
                CreditContractNo = p?.CreditContractNo, CreditContractDate = p?.CreditContractDate, Purpose = p?.Purpose,
                Representative = p?.Representative, FlagAuthority = p?.FlagAuthority, AuthorityInfo = p?.AuthorityInfo,
                PaymentAccount = p?.PaymentAccount, LoanLimit = p?.LoanLimit, AmountDisbursed = p?.AmountDisbursed
            }, accountBanks.Count);
            if (error is not null) return (error, dto);
            if (MissingCar(assembly, dto.PmtDtls?.Select(d => d.CarId)) is { } carError) return Fail(carError);

            // Nguồn chỉ ghi nhóm trường uỷ quyền, tài khoản, hạn mức khi ngân hàng là VIETINBANK.
            dto = dto with
            {
                Pmt = vietin
                    ? p! with { BkTransType = "GNTT", FlagAuthority = On(p.FlagAuthority) ? "1" : "0", PaymentAccount = accountNo, PaymentBankCode = accountBanks[0]?.Trim() }
                    : p! with { BkTransType = "GNTT", Representative = null, FlagAuthority = null, AuthorityInfo = null, PaymentAccount = null, PaymentBankCode = null, LoanLimit = null, AmountDisbursed = null }
            };
        }

        if (hasGrt)
        {
            if (dto.Grt?.DisbursementRequestDate is null) return Fail("Phát hành BL chưa chọn Ngày đề nghị giải ngân!");
            if (!Any(dto.GrtDtls)) return Fail("Chưa chọn xe BL/LC!");
            if (MissingCar(assembly, dto.GrtDtls!.Select(d => d.CarId)) is { } carError) return Fail(carError);
            if (MixedAssembly(dto.GrtDtls!.Select(d => assembly[Key(d.CarId)])))
                return Fail("Các xe Phát hành BL/LC không cùng loại xe (Trạng thái lắp ráp)!");
            dto = dto with
            {
                Grt = dto.Grt with
                {
                    BkTransType = "BLLC", GrtReceive = Or(dto.Grt.GrtReceive, HtcCompany),
                    GrtReceiveAddress = Or(dto.Grt.GrtReceiveAddress, HtcAddress), BizResNumber = Or(dto.Grt.BizResNumber, HtcTaxCode)
                }
            };
        }

        if (hasLc)
        {
            if (dto.GrtLC is not { } lc) return Fail("Chưa có thông tin phát hành LC!");
            if (!Any(dto.GrtLCDtls)) return Fail("Danh sách xe trống!");
            if (MissingCar(assembly, dto.GrtLCDtls!.Select(d => d.CarId)) is { } carError) return Fail(carError);
            if (MixedAssembly(dto.GrtLCDtls!.Select(d => assembly[Key(d.CarId)])))
                return Fail("Các xe Phát hành BL/LC không cùng loại xe (Trạng thái lắp ráp)!");
            lc = lc with
            {
                BkTransType = "LC", GrtLCReceive = Or(lc.GrtLCReceive, HtcCompany), GrtLCReceiveAddress = Or(lc.GrtLCReceiveAddress, HtcAddress),
                BizResNumber = Or(lc.BizResNumber, HtcTaxCode), GrtLCRecPersonAddress = Or(lc.GrtLCRecPersonAddress, HtcOffice)
            };
            // Vế ứng trước (LCUT) chỉ có nghĩa với hình thức UPAS LC bù giá ứng trước.
            if ((lc.GrtLCType ?? "").Trim() != LcWithDeposit)
                lc = lc with { PaymentNo = null, AmountLCUT = 0m, ProportionLCUT = 0m, DateTTCLCUTValue = null, DateLCUTValue = null, BankCodeLCUT = null, BankAccountLCUT = null };
            dto = dto with { GrtLC = lc };
        }

        var asset = On(dto.Wrt?.AssetGrtFlag);
        if (dto.Wrt is { } w)
        {
            bool margin = On(w.AdditionalMarginFlag), credit = On(w.CreditAmountFlag), other = On(w.OtherFlag);
            if (margin && w.AdditionalMarginAmout is null) return Fail("Số tiền ký quỹ bổ sung HTĐB không được để trống!");
            if (margin && w.AdditionalMarginAmout < 0) return Fail("Số tiền ký quỹ bổ sung HTĐB không được nhỏ hơn 0!");
            if (credit && w.CreditAmount is null) return Fail("Số tiền tín chấp HTĐB không được để trống!");
            if (credit && w.CreditAmount < 0) return Fail("Số tiền tín chấp HTĐB không được nhỏ hơn 0!");
            if (other && w.OtherAmount is null) return Fail("Số tiền TSĐB khác HTĐB không được để trống!");
            if (other && w.OtherAmount < 0) return Fail("Số tiền TSĐB khác HTĐB không được nhỏ hơn 0!");
            if (asset && !Any(dto.WrtDtls)) return Fail("Chưa chọn xe HTĐB!");
            dto = dto with
            {
                Wrt = w with
                {
                    BkTransType = "HTDB",
                    AdditionalMarginFlag = margin ? "1" : "0", AdditionalMarginAmout = margin ? w.AdditionalMarginAmout : 0m, AdditionalMarginRemark = "",
                    CreditAmountFlag = credit ? "1" : "0", CreditAmount = credit ? w.CreditAmount : 0m, CreditAmountRemark = "",
                    OtherFlag = other ? "1" : "0", OtherAmount = other ? w.OtherAmount : 0m, OtherRemark = other ? w.OtherRemark : "",
                    AssetGrtFlag = asset ? "1" : "0", TotalAssetAmount = asset ? w.TotalAssetAmount : 0m, TotalAssetGrtAmount = asset ? w.TotalAssetGrtAmount : 0m
                }
            };
        }
        // Nguồn chỉ gửi danh sách xe và hợp đồng đảm bảo khi có chọn "Tài sản đảm bảo là xe".
        if (!asset) dto = dto with { WrtDtls = null, WrtCtrs = null };

        if (hasGrt && MixedAssembly((dto.Ctrs ?? []).Select(c => c.AssemblyStatus)))
            return Fail("Các xe trong đề nghị không cùng loại xe (Trạng thái lắp ráp)!");

        if (hasPmtLc)
        {
            var l = dto.PmtLC;
            if ((dto.PmtLCDtls ?? []).All(d => Blank(d.BankGuaranteeNo))) return Fail("Số LC trống!");
            if (dto.PmtLCDtls!.All(d => d.AmountDisbursement is null)) return Fail("Số tiền chuyển trống!");
            if (dto.PmtLCDtls!.Any(d => d.AmountDisbursement < 0)) return Fail("Số tiền nhận nợ phải >= 0!");
            if (l?.LoanPeriod is null) return Fail("Kỳ hạn vay (tháng) trống!");
            if (l.LoanPeriod <= 0) return Fail("Kỳ hạn vay phải lớn hơn 0!");
            if (l.LoanPeriodDate is null) return Fail("Thời hạn vay đến ngày trống!");
            if (l.InterestRate is null) return Fail("Lãi suất (%/năm) trống!");
            if (l.InterestRate < 0) return Fail("Lãi suất phải lớn hơn hoặc bằng 0!");
            dto = dto with { PmtLC = l with { BkTransType = "GNTTLC", DisbursementType = "GNTTLC" } };
        }

        if (!hasPmt && !hasPmtLc && !hasGrt && !hasLc && dto.Wrt is null && !Any(dto.Ctrs)) return Fail("Không có dữ liệu!");
        return (null, dto);
    }

    /// <summary>Trạng thái lắp ráp theo xe; chỉ có mặt xe đang hoạt động và có spec, như câu kiểm xe của nguồn.</summary>
    private static async Task<Dictionary<string, string?>> AssemblyByCarAsync(AppDbContext db, Guid orgId, IEnumerable<string?> carIds)
    {
        var ids = carIds.Select(Key).Where(x => x != "").Distinct().ToList();
        var result = new Dictionary<string, string?>();
        if (ids.Count == 0) return result;
        var cars = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && (ids.Contains(c.CarId!) || ids.Contains(c.VIN)))
            .Select(c => new { c.CarId, c.VIN, c.SpecCode, c.FlagActive }).ToListAsync();
        var specCodes = cars.Select(c => c.SpecCode ?? "").Distinct().ToList();
        var specs = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode))
            .Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync();
        foreach (var id in ids)
        {
            var car = cars.FirstOrDefault(c => c.CarId == id) ?? cars.FirstOrDefault(c => c.VIN == id);
            if (car is null || (car.FlagActive ?? "1") != "1") continue;
            if (specs.FirstOrDefault(s => s.SpecCode == car.SpecCode) is { } spec) result[id] = spec.AssemblyStatus;
        }
        return result;
    }

    private static string? MissingCar(Dictionary<string, string?> assembly, IEnumerable<string?>? carIds)
    {
        foreach (var id in carIds ?? [])
            if (!assembly.ContainsKey(Key(id))) return $"Xe '{Key(id)}' không tồn tại, ngừng hoạt động hoặc chưa có spec!";
        return null;
    }

    private static bool MixedAssembly(IEnumerable<string?> statuses)
    {
        var first = "";
        foreach (var status in statuses)
        {
            var cur = Key(status);
            if (first == "") first = cur;
            else if (first != cur) return true;
        }
        return false;
    }

    private static BankingTransSaveError Invalid(string message) => new("ErrHTC.RQ_BankingTransactions_Save_InvalidValue", message);
    private static bool Any<T>(List<T>? rows) => rows is { Count: > 0 };
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
    private static bool On(string? flag) => Key(flag) == "1";
    private static string Key(string? s) => (s ?? "").Trim();
    private static string? Or(string? value, string fallback) => Blank(value) ? fallback : value;
}
