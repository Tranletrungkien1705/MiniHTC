using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using PdfSharpCore;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;

namespace MiniHTC.Modules.Sales;

/// <summary>Một xe trong hợp đồng, đã nối mẫu xe và đơn hàng.</summary>
public sealed record Dms40CtrCar(
    string SpecCode, string SpecDesc, int? Seats, string OriginNo, double ProductionYear, string SoCode, DateTime? SoApprovedDate, decimal UnitPrice);

/// <summary>Một dòng "Danh sách xe" của phụ lục: các xe cùng mẫu, đơn giá, xuất xứ, năm sản xuất.</summary>
public sealed record Dms40CtrCarGroup(Dms40CtrCar Car, string SoCodes, int Quantity, decimal Amount);

/// <summary>Một khối trong phụ lục: đoạn văn (phần đậm <paramref name="Lead"/> đứng trước) hoặc bảng khi có <paramref name="Rows"/> (dòng đầu là tiêu đề).</summary>
public sealed record Dms40PdfBlock(
    string Text, string? Lead = null, bool Bold = false, bool Italic = false, bool Center = false, double Indent = 0,
    double KeepSpace = 0, List<string[]>? Rows = null, double[]? Widths = null, bool[]? RightAlign = null);

/// <summary>
/// Dựng phụ lục hợp đồng đại lý DMS40 theo `CreatePDF`/`Add_Content_To_PDF`
/// (FrmMngDMS40_CT_DealerContractDealer.cs:5212-6815, 2010.HTC). Câu chữ giữ nguyên văn của nguồn.
/// </summary>
public static class Dms40DealerContractPdf
{
    public static string FileName(string dlrCtrNo) => dlrCtrNo.Trim().Replace("/", "_") + ".pdf";

    /// <summary>Gom theo mẫu, đơn giá, xuất xứ, năm sản xuất, giữ thứ tự xuất hiện (:5560-5660).</summary>
    public static List<Dms40CtrCarGroup> GroupCars(IEnumerable<Dms40CtrCar> cars) =>
        cars.GroupBy(c => (c.SpecCode, c.UnitPrice, c.OriginNo, c.ProductionYear))
            .Select(g => new Dms40CtrCarGroup(g.First(), string.Join("; ", g.Select(c => c.SoCode).Distinct()), g.Count(), g.Count() * g.Key.UnitPrice))
            .ToList();

    /// <summary>`StringUtils.LongInt2VNSpeakString` (CommonUtils.cs:91).</summary>
    public static string SpeakMoney(long n, string unit)
    {
        if (n.ToString(CultureInfo.InvariantCulture).Length > 18) return "Số quá lớn";
        if (n == 0) return "Không " + unit;
        string s;
        if (n > 999)
        {
            string[] units = { unit, "ngàn", "triệu", "tỷ", "ngàn tỷ", "triệu tỷ" };
            s = "";
            for (var i = 0; n > 0; i++, n /= 1000)
            {
                var g = n % 1000;
                if (i == 0) s = g > 0 ? SpeakMoney(g, unit) : unit;
                else if (g > 0) s = SpeakMoney(g, units[i]) + (s == unit ? " " : ", ") + s.ToLowerInvariant();
            }
            return s;
        }
        string[] digits = { "không", "một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín" };
        var (h, t, d) = (n / 100, n / 10 % 10, n % 10);
        if (t == 0)
            s = h == 0 ? digits[d] : digits[h] + " trăm" + (d != 0 ? " lẻ " + digits[d] : "");
        else
            s = (h > 0 ? digits[h] + " trăm " : "") + (t == 1 ? "mười" : digits[t] + " mươi")
                + (d == 0 ? "" : d == 5 ? " lăm" : d == 1 && t > 1 ? " mốt" : " " + digits[d]);
        return char.ToUpperInvariant(s[0]) + s[1..] + " " + unit;
    }

    /// <summary>Tệp phụ lục chưa ký; lỗi trả bằng tiếng Việt và không có tệp.</summary>
    public static async Task<(byte[]? Pdf, string? Error)> CreateAsync(AppDbContext db, Guid orgId, DmsDealerContract c)
    {
        var dtls = await db.DmsDealerContractDtls.AsNoTracking()
            .Where(l => l.OrgId == orgId && l.DlrCtrNo == c.DlrCtrNo).OrderBy(l => l.Id).ToListAsync();
        if (dtls.Count == 0) return (null, "Lưới danh sách xe trống!");

        var carIds = dtls.Select(l => l.CarId).Distinct().ToList();
        var cars = await db.CarVinMasters.AsNoTracking()
            .Where(v => v.OrgId == orgId && (carIds.Contains(v.VIN) || (v.CarId != null && carIds.Contains(v.CarId)))).ToListAsync();
        var specCodes = cars.Select(v => v.SpecCode).Where(s => s != null).Distinct().ToList();
        var specs = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode)).ToListAsync();

        var list = new List<Dms40CtrCar>();
        foreach (var l in dtls)
        {
            var car = cars.FirstOrDefault(v => v.CarId == l.CarId) ?? cars.FirstOrDefault(v => v.VIN == l.CarId);
            var spec = specs.FirstOrDefault(s => s.SpecCode == car?.SpecCode);
            if (car == null || spec == null) return (null, $"Xe '{l.CarId}' chưa có mẫu xe (Spec) nên không sinh được phụ lục hợp đồng.");
            list.Add(new Dms40CtrCar(spec.SpecCode, spec.SpecDesc ?? "", spec.NumberOfSeats, l.OriginNo ?? "", l.ProductionYear, car.SOCode ?? "", l.ApprovedDate, l.UnitPrice));
        }

        var principle = await db.PrincipleContracts.AsNoTracking()
            .Where(p => p.OrgId == orgId && p.DealerCode == c.DealerCode && p.FlagActive == "1")
            .OrderByDescending(p => p.PrincipleContractDate).FirstOrDefaultAsync();
        if (principle == null) return (null, $"Đại lý '{c.DealerCode}' chưa có hợp đồng nguyên tắc!");
        var dealers = await db.Dealers.AsNoTracking()
            .Where(d => d.OrgId == orgId && (d.DealerCode == c.DealerCode || d.DealerCode == "HTC")).ToListAsync();

        var (blocks, error) = Compose(c, list, principle, dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode), dealers.FirstOrDefault(d => d.DealerCode == "HTC"));
        return blocks == null ? (null, error) : (Render(blocks, "PHỤ LỤC HỢP ĐỒNG " + c.DlrCtrNo), null);
    }

    /// <summary>Nội dung phụ lục; phương thức thanh toán ngoài bảy mã của nguồn thì chặn (:6776).</summary>
    public static (List<Dms40PdfBlock>? Blocks, string? Error) Compose(
        DmsDealerContract c, IReadOnlyList<Dms40CtrCar> cars, PrincipleContract principle, Dealer? dealer, Dealer? htc)
    {
        var dcptype = (c.DCPType ?? "").Trim();
        var pay = PaymentTerms(dcptype, Num(c.DepositPercent), c.GuaranteeDays?.ToString(CultureInfo.InvariantCulture) ?? "");
        if (pay == null) return (null, $"Phương thức thanh toán {dcptype} không hợp lệ!");

        var groups = GroupCars(cars);
        var total = groups.Sum(g => g.Amount);
        var strDocGiaTriHopDong = SpeakMoney((long)Math.Round(total), "đồng");
        var principleContractNo = principle.PrincipleContractNo;
        var (principleContractDay, principleContractMonth, principleContractYear) =
            (principle.PrincipleContractDate.Day, principle.PrincipleContractDate.Month, principle.PrincipleContractDate.Year);
        var (contractDay, contractMonth, contractYear) = (c.ContractDate?.Day, c.ContractDate?.Month, c.ContractDate?.Year);
        var strDaiDienHTC = htc?.CtrNoSigner?.Trim();
        var strChuVuHTC = htc?.CtrNoSignerPosition?.Trim();
        var strCompany = dealer?.CompanyName?.Trim() ?? "";
        var strDealerAddress = dealer?.CompanyAddress?.Trim();
        var strTaxNo = dealer?.TaxCode?.Trim();
        var strPhoneNo = dealer?.DealerPhoneNo?.Trim();
        var strFaxNo = dealer?.DealerFaxNo?.Trim();
        var strPIC = dealer?.CtrNoSigner?.Trim();
        var strTitle = dealer?.CtrNoSignerPosition?.Trim();
        var strAccount = string.Join("\n        ", principle.BankInfo.Split(new[] { "\n", "     " }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.StartsWith('-') ? a : "- " + a));

        var b = new List<Dms40PdfBlock>
        {
            new("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", Bold: true, Center: true),
            new("Độc lập - Tự do - Hạnh phúc", Italic: true, Center: true),
            new("----o0o----", Bold: true, Center: true),
            new("PHỤ LỤC HỢP ĐỒNG", Bold: true, Center: true),
            new("SỐ :" + c.DlrCtrNo, Bold: true, Center: true),
            new(@"- Căn cứ Bộ luật dân sự số 91/2015/QH13 được Quốc hội nước Cộng hòa XHCN Việt Nam ban hành ngày 24/11/2015 và các văn bản hướng dẫn thi hành;", Italic: true, Indent: 20),
            new(@"- Căn cứ Luật thương mại số 36/2005/QH11 được Quốc hội nước Cộng hòa XHCN Việt Nam khóa XI, kỳ họp thứ 7 thông qua ngày 14/6/2015 và các văn bản hướng dẫn thi hành;", Italic: true, Indent: 20),
            new(@"- Căn cứ vào các văn bản pháp luật hiện hành của Việt Nam;", Italic: true, Indent: 20),
            new("- Căn cứ vào Hợp Đồng Nguyên Tắc Mua Bán Hàng Hóa số " + principleContractNo + " ký ngày " + principleContractDay + " tháng " + principleContractMonth + " năm " + principleContractYear + ".", Italic: true, Indent: 20),
            new("- Căn cứ vào nhu cầu và khả năng mua bán của hai bên tham gia Hợp đồng này.", Italic: true, Indent: 20),
            new(@"Hôm nay, ngày " + contractDay + " tháng " + contractMonth + " năm " + contractYear + ", chúng tôi gồm:", Bold: true),
            new(@"BÊN A: CÔNG TY CỔ PHẦN LIÊN DOANH Ô TÔ HYUNDAI THÀNH CÔNG VIỆT NAM", Bold: true),
            new(@"Địa chỉ        : Khu công nghiệp Gián Khẩu, xã Gia Trấn, tỉnh Ninh Bình."),
            new(@"Mã số thuế  : 2700919392"),
            new(@"Điện thoại   : 02437951116"),
            new(@"Fax: 04 37951672/37951117"),
            new(HtcAccounts),
            new(@"Đại diện       : " + strDaiDienHTC),
            new(@"Chức vụ: " + strChuVuHTC),
            new(@"BÊN B: " + strCompany.ToUpper(), Bold: true),
            new(@"Địa chỉ         : " + strDealerAddress),
            new(@"Mã số thuế  : " + strTaxNo),
            new(@"Điện thoại   : " + strPhoneNo),
            new(@"Fax: " + strFaxNo),
            new(@"Số tài khoản:  " + strAccount),
            new(@"Đại diện       : " + strPIC),
            new(@"Chức vụ: " + strTitle),
            new(dcptype != "LC"
                ? @"Trên cơ sở Đơn đặt hàng của Bên B, sau khi thỏa thuận hai bên thống nhất ký kết Phụ Lục Hợp đồng mua bán cho (các) đơn hàng sau:"
                : @"Trên cơ sở Đơn đặt hàng của Bên B, sau khi thỏa thuận hai Bên thống nhất ký kết Phụ lục Hợp đồng mua bán cho (các) đơn hàng theo các điều khoản và điều kiện như sau: "),
        };

        var orders = new List<string[]> { new[] { "STT", "Tên đơn hàng", "Xác nhận ngày" } };
        orders.AddRange(cars.GroupBy(x => x.SoCode).Select((g, i) => new[]
            { (i + 1).ToString(CultureInfo.InvariantCulture), g.Key, g.First().SoApprovedDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "" }));
        b.Add(new("", Rows: orders, Widths: new[] { 10d, 35, 20 }, RightAlign: new[] { true, false, false }));
        if (dcptype != "LC") b.Add(new(@"theo các điều khoản và điều kiện như sau:"));

        b.Add(new(@"ĐIỀU 1: NỘI DUNG", Bold: true));
        b.Add(new("Bên A đồng ý bán và Bên B đồng ý mua Lô xe ô tô mang nhãn hiệu Hyundai với tổng giá trị là: "
            + Money(total) + " VNĐ (Bằng chữ: " + strDocGiaTriHopDong + ").\nXe Ô tô bao gồm:\n"
            + "(i) xe nguyên chiếc chưa bao gồm trang thiết bị mặc định - theo từng kiểu loại xe và:\n"
            + "(ii) trang thiết bị mặc định - theo từng kiểu loại xe (AVN, Audio, Sạc điện….)\nCụ thể như sau: "));

        var rows = new List<string[]> { new[] { "STT", "TÊN XE", "SỐ LƯỢNG\n(Chiếc)", "ĐƠN GIÁ\n(VNĐ)", "THÀNH TIỀN\n(VNĐ)" } };
        rows.AddRange(groups.Select((g, i) => new[]
        {
            (i + 1).ToString(CultureInfo.InvariantCulture),
            "Xe Ô tô (Sau đây gọi tắt là Xe):\n - Nhãn hiệu: HYUNDAI\n - Kiểu loại: " + g.Car.SpecDesc
                + "\n - Số lượng chỗ ngồi: " + g.Car.Seats + "\n - Xuất xứ: " + g.Car.OriginNo
                + "\n - Tình trạng: mới 100%\nVà các thông số khác theo Đơn hàng xác nhận số: " + g.SoCodes,
            Money(g.Quantity), Money(g.Car.UnitPrice), Money(g.Amount),
        }));
        rows.Add(new[] { "", "Tổng cộng: " + strDocGiaTriHopDong, Money(groups.Sum(g => g.Quantity)), "", Money(total) });
        b.Add(new("", Rows: rows, Widths: new[] { 10d, 35, 20, 32, 33 }, RightAlign: new[] { true, false, true, true, true }));

        b.Add(new(dcptype is "CKD.LC" or "CBU.LC"
            ? " Tổng đơn giá trên đã bao gồm Đầu AVN/AUDIO (là trang thiết bị mặc định - theo từng kiểu loại xe), thuế nhập khẩu, chi phí vận chuyển, thuế Giá trị gia tăng, thuế Tiêu thụ đặc biệt của Bên A nhưng không bao gồm thuế trước bạ, phí đăng ký, lưu hành xe và các chi phí liên quan khác của Bên B."
            : " Tổng đơn giá đã bao gồm (i) xe nguyên chiếc chưa bao gồm trang thiết bị mặc định - theo từng kiểu loại xe và (ii) trang thiết bị mặc định - theo từng kiểu loại xe (AVN, Audio, Sạc điện…), thuế nhập khẩu, chi phí vận chuyển, thuế giá trị gia tăng, thuế tiêu thụ đặc biệt của Bên A nhưng không bao gồm lệ phí trước bạ, phí đăng ký, lưu hành xe và các chi phí liên quan khác của Bên B. \nTổng đơn giá này có thể thay đổi theo quyết định của Bên A vào bất kỳ thời điểm nào trước thời điểm Bên A xuất Hóa đơn GTGT cho Bên B.",
            Lead: "Ghi chú: ", Italic: true));

        b.AddRange(pay);

        b.Add(new(@"ĐIỀU 3: ĐIỀU KHOẢN KHÁC", Bold: true));
        b.Add(new(@"- Phụ lục Hợp đồng này là một phần không thể tách rời của Hợp Đồng Nguyên Tắc Mua Bán Hàng hóa số: " + principleContractNo + " ký ngày " + principleContractDay + " tháng " + principleContractMonth + " năm " + principleContractYear + "."));
        b.Add(new(@"- Các điều khoản khác của Hợp Đồng Nguyên Tắc Mua Bán Hàng hóa số: " + principleContractNo + " ký ngày " + principleContractDay + " tháng " + principleContractMonth + " năm " + principleContractYear + " vẫn được giữ nguyên."));
        b.Add(new(@"- Phụ lục Hợp đồng này được lập thành 02 bản tiếng Việt, mỗi bên giữ 01 bản có giá trị pháp lý như nhau."));
        // Chừa chỗ cho hình chữ ký số của hai bên ở trang cuối.
        b.Add(new("", KeepSpace: 110, Rows: new List<string[]> { new[] { @"ĐẠI DIỆN BÊN A", @"ĐẠI DIỆN BÊN B" } }, Widths: new[] { 1d, 1 }));
        return (b, null);
    }

    private const string HtcAccounts = 
        "Số tài khoản:  - 8681166886688 tại Ngân hàng MB - CN Hoàng Quốc Việt. \r\n"
        + "                       - 2266686868 tại Ngân hàng Vietcombank - CN Sở Giao Dịch.\r\n"
        + "                       - 2148828666 tại Ngân hàng BIDV - CN Đông Hà Nội.\r\n"
        + "                       - 110602929688 tại Ngân hàng VietinBank - CN Chương Dương.\r\n"
        + "                       - 986596666 tại Ngân hàng VPBank - Hội Sở.\r\n"
        + "                       - 686686686 tại Ngân hàng VIB – CN Đống Đa.\r\n"
        + "                       - 88888888 tại Ngân hàng EximBank – CN Ba Đình.\r\n"
        + "                       - 1086669696969 tại Ngân hàng PGBank - CN Hà Nội.";

    /// <summary>ĐIỀU 2 theo mã phương thức thanh toán (:6028-6775). Các mã trong một nhóm có cùng câu chữ, chỉ khác tỷ lệ và số ngày.</summary>
    private static List<Dms40PdfBlock>? PaymentTerms(string dcptype, string depositpercent, string guaranteedays) => dcptype switch
    {
        "CKD.BL" or "BL" or "LC" or "100" => Policy(depositpercent, guaranteedays),
        "CBU.BL" => BankGuarantee("30", "70", "30", tcg: false),
        "TCG.BL" => BankGuarantee("15", "85", "15", tcg: true),
        "CKD.LC" => LetterOfCredit("15", "85", "15"),
        "CBU.LC" => LetterOfCredit("30", "70", "30"),
        _ => null,
    };

    private static List<Dms40PdfBlock> Policy(string depositpercent, string guaranteedays) => new()
    {
        new(@"ĐIỀU 2: THANH TOÁN", Bold: true),
        new("Hai bên cùng thống nhất các điều kiện thanh toán như sau:\r\nTổng giá trị của Phụ lục Hợp đồng này được thanh toán làm hai đợt cụ thể là:"),
        new(" Trong thời hạn quy định theo Chính sách của Bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B (1) thanh toán tiền tương đương tối thiểu " + depositpercent + "% tổng giá trị của Phụ lục Hợp đồng này; và (2) xuất trình hoặc ủy quyền cho Ngân hàng phát hành (Ngân hàng phục vụ Bên B) xuất trình Bản gốc Bảo lãnh thanh toán (hoặc LC) có điều khoản cho phép giao hàng từng phần, có giá trị bằng giá trị phần còn lại của Phụ lục Hợp đồng này sau khi trừ đi giá trị phải thanh toán ở phần (1) cho Bên A. Ngân hàng phục vụ Bên B phải là Ngân hàng được Bên A chấp nhận.\r\nTrường hợp Bên B hoàn thành thanh toán 100% giá trị của từng hồ sơ xe cho Bên A, Bên A tiến hành bàn giao số lượng hồ sơ xe đó cho Bên B và/hoặc Bên thứ ba do Bên B chỉ định.\r\nTrường hợp phát hành LC, điều khoản của LC phải bao gồm tối thiểu các nội dung sau:", Lead: "2.1     Đợt 1:"),
        new(" Bên B sử dụng sản phẩm Upas LC:", Lead: "Trường hợp 1:"),
        new(@"-  Thời hạn UPAS LC không quá 365 ngày nhưng Bên A được nhận tiền trong vòng 15 ngày kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp."),
        new(@"-  Ngân hàng thông báo LC: theo thông báo của Bên A tại thời điểm phát hành LC."),
        new(" Bên B sử dụng sản phẩm LC nội bộ trả chậm được thanh toán trước hạn:", Lead: "Trường hợp 2:"),
        new(@"-  Thời hạn thanh toán của LC nội bộ trả chậm không quá 365 ngày kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp. Bên A có quyền gửi văn bản đề nghị Ngân hàng thanh toán trước hạn LC trong vòng 15 ngày kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng). Trong trường hợp đó, phí thanh toán trước hạn được quy định như sau:"),
        new("•  " + "Trường hợp Ngân hàng thanh toán trước hạn cho Bên A trước ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng): Bên A chịu phí thanh toán trước hạn từ ngày Bên A được thanh toán trước hạn đến hết ngày thứ 14 kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp. Bên B chịu phí thanh toán trước hạn từ ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp đến ngày tất toán giao dịch thanh toán trước hạn LC.\n", Indent: 12),
        new("•  " + "Trường hợp Ngân hàng thanh toán trước hạn cho Bên A vào ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng): Bên B chịu phí thanh toán trước hạn từ ngày bên A được thanh toán trước hạn đến ngày tất toán giao dịch thanh toán trước hạn LC. Trường hợp ngày thứ 15 kể từ ngày biên bản giao nhận bộ chứng từ cho Ngân hàng rơi vào ngày nghỉ ( thứ 7, Chủ nhật, hoặc ngày nghỉ lễ theo quy định của nhà nước) thì việc thanh toán sẽ được thực hiện vào ngày làm việc liền kề trước các ngày nghỉ nêu trên và phí thanh toán trước hạn do Bên B chịu phí\n", Indent: 12),
        new(@"-  Bên B được phép thanh toán từng phần bộ chứng từ trước ngày đến hạn thanh toán của LC."),
        new(" Bên B sử dụng sản phẩm LC trả chậm:", Lead: "Trường hợp 3:"),
        new(@"-  Thời hạn LC trả chậm không quá 15 ngày kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp."),
        new(@"-  Bên B được phép thanh toán từng phần bộ chứng từ trước ngày đến hạn thanh toán của LC."),
        new(" Trường hợp có sự thay đổi về đơn giá, Các Bên theo quy định và chính sách của Bên A làm Phụ lục Điều chỉnh và thanh toán theo Phụ lục Điều chỉnh.", Lead: "Lưu ý:"),
        new(" Bên B thanh toán phần còn lại cho Bên A tương đương giá trị phải thanh toán còn lại của từng hồ sơ xe thực tế Bên B đã nhận xe từ Bên A hoặc đại diện theo ủy quyền của Bên A theo Phụ lục Hợp đồng này trong vòng " + guaranteedays + " ngày (Bên A không thu bất cứ loại phí, lãi vay trong vòng " + guaranteedays + " ngày này), kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi số lượng hồ sơ xe đó (tương ứng số lượng xe mà Bên B đã nhận bàn giao) cho Ngân hàng và/hoặc Bên thứ ba chuyển phát do Ngân hàng chỉ định.", Lead: "2.2     Đợt 2:"),
        new(@"Để được nhận xe, trên hệ thống DMS, Bên A ghi nhận Bên B đã hoàn thành nghĩa vụ thanh toán Đợt 1 theo quy định của Khoản 2.1 Điều 2 Phụ lục Hợp đồng này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và Hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận, cho Ngân hàng."),
        new("Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng.", Lead: "2.3     "),
        new("Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B thanh toán cho Bên A bằng chuyển khoản ngân hàng.", Lead: "2.4     "),
    };

    private static List<Dms40PdfBlock> BankGuarantee(string dep, string rest, string days, bool tcg)
    {
        var b = new List<Dms40PdfBlock>
        {
            new(@"ĐIỀU 2: THANH TOÁN", Bold: true),
            new("Hai bên cùng thống nhất các điều kiện thanh toán như sau:\r\nTổng giá trị của Phụ lục Hợp đồng này, được trả tiền làm hai đợt cụ thể là:"),
            new(" " + "Trong thời hạn quy định theo Chính sách của bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B i) trả tiền tương đương tối thiểu " + dep + "% tổng giá trị của Phụ lục Hợp đồng này; và ii) xuất trình và giao hoặc ủy quyền cho Ngân hàng phát hành xuất trình và giao Bản gốc Bảo lãnh thanh toán của Ngân hàng được Bên A chấp nhận có giá trị tối đa " + rest + "% tổng giá trị của Phụ lục này cho Bên A.\r\nBản gốc Bảo lãnh thanh toán này đã có hiệu lực từ ngày phát hành hoặc tự động có hiệu lực toàn bộ kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi bất cứ hồ sơ xe nào lần đầu tiên theo quy định nêu trên cho Ngân hàng phục vụ Bên B hoặc bên thứ ba chuyển phát do ngân hàng phát hành bảo lãnh chỉ định. Bảo lãnh thanh toán này có hiệu lực từng phần theo giá trị số lượng hồ sơ xe tương ứng số xe mà Bên B đã nhận từ Bên A hoặc đại diện ủy quyền của Bên A (Chi tiết số xe thực tế trong Biên bản giao nhận xe được đại diện có thẩm quyền của Bên B xác nhận) và trong vòng " + days + " ngày kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi/bàn giao số lượng hồ sơ xe đó cho Ngân hàng phát hành bảo lãnh của Bên B. Giá trị bảo lãnh thanh toán này tối đa phải bằng " + rest + "% Tổng giá trị của Phụ lục Hợp đồng này.", Lead: "2.1     Đợt 1:"),
            new(" " + "Trường hợp có sự thay đổi về đơn giá Các Bên theo quy định và chính sách của HTCVN làm Phụ lục Điều chỉnh và thanh toán theo Phụ lục Điều chỉnh.", Lead: "Lưu ý:"),
            new(" " + "Bên B trả tiền tương đương " + rest + "% giá trị của từng hồ sơ xe thực tế Bên B đã nhận xe từ Bên A hoặc đại diện theo ủy quyền của Bên A của Phụ lục Hợp đồng này trong vòng không quá " + days + " ngày, kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A (Bên nhận Bảo lãnh) gửi số lượng hồ sơ xe đó (tương ứng số lượng xe mà bên B đã nhận bàn giao) cho Ngân hàng phát hành bảo lãnh của Bên B và/hoặc Bên thứ ba chuyển phát do ngân hàng phát hành Bảo lãnh (Ngân hàng phục vụ Bên B) chỉ định. Để được nhận xe, trên hệ thống DMS, HTCVN ghi nhận Bên B đã hoàn thành thanh toán Đợt 1 quy định của Khoản 2.1 Điều 2 Phụ lục này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận, chô Ngân hàng phát hành Bảo lãnh. Bên A không thu bất cứ loại phí, lãi vay trong vòng " + days + " ngày mà Bên B sử dụng Bảo lãnh của Ngân hàng.", Lead: "2.2     Đợt 2:"),
        };
        if (tcg)
        {
            b.Add(new(@"2.3     Bảo lãnh thanh toán/Cam kết thanh toán của Công ty cổ phần Tập đoàn Thành Công (“Tập đoàn Thành Công”)", Bold: true));
            b.Add(new(@"-  Bên B có thể sử dụng Bảo lãnh thanh toán/Cam kết thanh toán của Tập đoàn Thành Công thay thế cho việc thanh toán tiền cọc và Bảo lãnh ngân hàng nhưng phải chịu Chi phí chậm trả theo các mốc phải hoàn thành thanh toán theo chính sách của HTCVN trong từng thời kỳ.", Indent: 20));
            b.Add(new(@"-  Chi phí chậm trả được tính theo lãi suất công bố của HTCVN và được thông báo bằng văn đến Bên B, đồng thời Chi phí chậm trả được chốt vào ngày 05 hàng tháng và phải được thanh toán không muộn hơn ngày 25 của tháng đó.", Indent: 20));
            b.Add(new(@"-  Trường hợp Bên B không xuất trình bảo lãnh của Tập đoàn Thành Công, Bên B sẽ phải thực hiện việc thanh toán theo quy định tại Điều 2.1 và 2.2 của Hợp đồng.", Indent: 20));
        }
        b.Add(new("Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng.", Lead: tcg ? "2.4     " : "2.3     "));
        b.Add(new("Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B thanh toán cho Bên A bằng chuyển khoản.", Lead: tcg ? "2.5     " : "2.4     "));
        return b;
    }

    private static List<Dms40PdfBlock> LetterOfCredit(string dep, string rest, string days) => new()
    {
        new(@"ĐIỀU 2: THANH TOÁN", Bold: true),
        new("Hai bên cùng thống nhất các điều kiện thanh toán như sau:\r\nTổng giá trị của Phụ lục Hợp đồng này, được trả tiền làm hai đợt cụ thể là:"),
        new(" " + "Trong thời hạn quy định theo Chính sách của bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B i) trả tiền tương đương tối thiểu " + dep + "% tổng giá trị của Phụ lục Hợp đồng này; và ii) yêu cầu Ngân hàng được Bên A chấp nhận phát hành LC nội địa cho Bên A hưởng lợi với các điều kiện sau:\r\n•  LC nội địa có giá trị tối đa " + rest + "% tổng giá trị của Phụ lục hợp đồng này.\r\n•  Thời hạn thanh toán của LC nội địa: trong vòng " + days + " ngày kể từ ngày Ngân hàng phát hành LC nội địa nhận được bộ hồ sơ xe hợp lệ.\r\n•  Có điều khoản cho phép giao hàng từng phần.\r\n•  Ngân hàng thông báo LC: theo thông báo của Bên A tại thời điểm phát hành LC.", Lead: "2.1     Đợt 1:"),
        new(" " + "Bên A xuất trình bộ hồ sơ xe tương ứng với số xe mà Bên B đã nhận từ Bên A hoặc đại diện ủy quyền của Bên A (Chi tiết số xe thực tế trong Biên bản giao nhận xe được đại diện có thẩm quyền của Bên B xác nhận) đến Ngân hàng phát hành LC nội địa để được thanh toán theo quy định của LC. Ngân hàng phát hành LC nội địa trả tiền tương đương giá trị đòi tiền theo LC của bộ hồ sơ xe do Bên A xuất trình đến trong vòng " + days + " ngày kể từ ngày Ngân hàng phát hành nhận được bộ hồ sơ xe hợp lệ.\r\nĐể được nhận xe, trên Hệ thống DMS, HTCVN ghi nhận Bên B đã hoàn thành thanh toán Đợt 1 quy định của Khoản 2.1 Điều 2 Phụ lục này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận cho Ngân hàng phát hànhLC nội địa . Bên A không thu bất cứ loại phí, lãi vay trong vòng ..." + days + "... ngày kể từ ngày hồ sơ xe hợp lệ được Bên A xuất trình đến Ngân hàng phát hành LC nội địa.", Lead: "2.2     Đợt 2:"),
        new("Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng.", Lead: "2.3     "),
        new("Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B/Ngân hàng phát hành LC nội địa thanh toán vào tài khoản của Bên A.", Lead: "2.4     "),
    };

    private static string Money(decimal v) => v.ToString("#,##0", CultureInfo.InvariantCulture);
    private static string Num(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    // ===== Vẽ PDF =====
    private const double Left = 45, Right = 36, Top = 36, Bottom = 40, LineHeight = 15, CellPad = 4;

    public static byte[] Render(IReadOnlyList<Dms40PdfBlock> blocks, string title)
    {
        HtcLowMemPdfWriter.EnsureFontResolver();
        var opts = new XPdfFontOptions(PdfFontEncoding.Unicode);
        XFont Font(XFontStyle style) => new(HtcLowMemPdfWriter.FontFamilyName, 10.5, style, opts);
        var (regular, bold, italic) = (Font(XFontStyle.Regular), Font(XFontStyle.Bold), Font(XFontStyle.Italic));

        using var doc = new PdfDocument();
        doc.Info.Title = title;
        XGraphics gfx = null!;
        double y = 0, width = 0, limit = 0;

        void NewPage()
        {
            gfx?.Dispose();
            var page = doc.AddPage();
            page.Size = PageSize.A4;
            gfx = XGraphics.FromPdfPage(page);
            (y, width, limit) = (Top, page.Width.Point - Left - Right, page.Height.Point - Bottom);
        }

        // Ngắt dòng theo từ; mỗi dòng giữ từ kèm phông để phần dẫn đậm nằm chung dòng với phần thường.
        List<List<(string Word, XFont Font)>> Wrap(IEnumerable<(string Text, XFont Font)> runs, double maxWidth)
        {
            var lines = new List<List<(string, XFont)>> { new() };
            double used = 0;
            foreach (var (text, font) in runs)
            {
                var parts = text.Replace("\r", "").Split('\n');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) { lines.Add(new()); used = 0; }
                    foreach (var raw in parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var word = raw;
                        while (word.Length > 1 && gfx.MeasureString(word, font).Width > maxWidth)
                        {
                            var n = word.Length - 1;
                            while (n > 1 && gfx.MeasureString(word[..n], font).Width > maxWidth) n--;
                            if (lines[^1].Count > 0) lines.Add(new());
                            lines[^1].Add((word[..n], font));
                            lines.Add(new());
                            used = 0;
                            word = word[n..];
                        }
                        var w = gfx.MeasureString(word + " ", font).Width;
                        if (used > 0 && used + w > maxWidth) { lines.Add(new()); used = 0; }
                        lines[^1].Add((word, font));
                        used += w;
                    }
                }
            }
            if (lines.Count > 1 && lines[^1].Count == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        void DrawLine(List<(string Word, XFont Font)> line, double x, double top, double maxWidth, int align)
        {
            if (align != 0)
            {
                var total = line.Sum(w => gfx.MeasureString(w.Word + " ", w.Font).Width);
                x += Math.Max(0, maxWidth - total) / (align == 1 ? 2 : 1);
            }
            foreach (var (word, font) in line)
            {
                gfx.DrawString(word, font, XBrushes.Black, new XPoint(x, top + 11));
                x += gfx.MeasureString(word + " ", font).Width;
            }
        }

        NewPage();
        foreach (var block in blocks)
        {
            if (block.Rows == null)
            {
                var body = block.Bold ? bold : block.Italic ? italic : regular;
                var runs = new List<(string, XFont)>();
                if (block.Lead != null) runs.Add((block.Lead, bold));
                runs.Add((block.Text, body));
                foreach (var line in Wrap(runs, width - block.Indent))
                {
                    if (y + LineHeight > limit) NewPage();
                    DrawLine(line, Left + block.Indent, y, width - block.Indent, block.Center ? 1 : 0);
                    y += LineHeight;
                }
                y += 4;
                continue;
            }

            var signature = block.KeepSpace > 0;
            if (y + block.KeepSpace > limit) NewPage();
            var unit = width / block.Widths!.Sum();
            for (var r = 0; r < block.Rows.Count; r++)
            {
                var head = r == 0;
                var cells = block.Rows[r].Select((t, i) => Wrap(new[] { (t, head ? bold : regular) }, block.Widths![i] * unit - 2 * CellPad)).ToList();
                var height = cells.Max(c => c.Count) * LineHeight + 2 * CellPad;
                if (y + height > limit) NewPage();
                var x = Left;
                for (var i = 0; i < cells.Count; i++)
                {
                    var w = block.Widths![i] * unit;
                    if (!signature) gfx.DrawRectangle(XPens.Black, x, y, w, height);
                    for (var k = 0; k < cells[i].Count; k++)
                        DrawLine(cells[i][k], x + CellPad, y + CellPad + k * LineHeight, w - 2 * CellPad, head ? 1 : block.RightAlign![i] ? 2 : 0);
                    x += w;
                }
                y += height;
            }
            y += 6;
        }
        gfx.Dispose();

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }
}
