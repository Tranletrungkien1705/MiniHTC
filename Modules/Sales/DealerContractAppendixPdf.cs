using System.Globalization;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Xếp nội dung PLHĐ của form HTC thành các khối để <see cref="Dms40DealerContractPdf.Render"/> vẽ (nguồn :5252-6435).</summary>
public static class DealerContractAppendixPdf
{
    public static List<Dms40PdfBlock> Compose(
        DmsDealerContract c, IReadOnlyList<Dms40CtrCar> cars, PrincipleContract principle, Dealer? dealer, Dealer? htc)
    {
        static string N(decimal v) => v.ToString("#,##0", CultureInfo.InvariantCulture);
        static string Dmy(DateTime? v) => v is null ? "" : $"{v.Value.Day} tháng {v.Value.Month} năm {v.Value.Year}";

        var groups = Dms40DealerContractPdf.GroupCars(cars);
        var total = groups.Sum(g => g.Amount);
        var words = Dms40DealerContractPdf.SpeakMoney(Convert.ToInt64(total), "đồng");
        var principleRef = $"{principle.PrincipleContractNo} ký ngày {Dmy(principle.PrincipleContractDate)}";
        // Nguồn :5351-5385: mỗi tài khoản một dòng, ngăn bằng xuống dòng hoặc 5 dấu cách, tự thêm gạch đầu dòng.
        var accounts = principle.BankInfo.Split(new[] { "\n", "     " }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.StartsWith('-') ? x : "- " + x);

        var blocks = new List<Dms40PdfBlock>
        {
            new("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", Bold: true, Center: true),
            new("Độc lập - Tự do - Hạnh phúc", Italic: true, Center: true),
            new("----o0o----", Bold: true, Center: true),
            new("PHỤ LỤC HỢP ĐỒNG", Bold: true, Center: true),
            new("SỐ :" + c.DlrCtrNo, Bold: true, Center: true),
            new("- Căn cứ Bộ luật dân sự số 91/2015/QH13 được Quốc hội nước Cộng hòa XHCN Việt Nam ban hành ngày 24/11/2015 và các văn bản hướng dẫn thi hành;", Italic: true),
            new("- Căn cứ Luật thương mại số 35/2005/QH11 được Quốc hội nước Cộng hòa XHCN Việt Nam khóa XI, kỳ họp thứ 7 thông qua ngày 14/6/2015 và các văn bản hướng dẫn thi hành;", Italic: true),
            new("- Căn cứ vào các văn bản pháp luật hiện hành của Việt Nam;", Italic: true),
            new($"- Căn cứ vào Hợp Đồng Nguyên Tắc Mua Bán Hàng Hóa số {principleRef}.", Italic: true),
            new("- Căn cứ vào nhu cầu và khả năng mua bán của hai bên tham gia Hợp đồng này.", Italic: true),
            new($"Hôm nay, ngày {Dmy(c.ContractDate)}, chúng tôi gồm:", Bold: true),

            new("BÊN A: CÔNG TY CỔ PHẦN LIÊN DOANH Ô TÔ HYUNDAI THÀNH CÔNG VIỆT NAM", Bold: true),
            new("Địa chỉ: Khu công nghiệp Gián Khẩu, xã Gia Trấn, tỉnh Ninh Bình."),
            new("Mã số thuế: 2700919392"),
            new("Điện thoại: 02437951116"),
            new("Fax: 04 37951672/37951117"),
            new("Số tài khoản:\n- 8681166886688 tại Ngân hàng MB - CN Hoàng Quốc Việt.\n- 2266686868 tại Ngân hàng Vietcombank - CN Sở Giao Dịch.\n- 2148828666 tại Ngân hàng BIDV - CN Đông Hà Nội.\n- 110602929688 tại Ngân hàng VietinBank - CN Chương Dương.\n- 986596666 tại Ngân hàng VPBank - Hội Sở.\n- 686686686 tại Ngân hàng VIB – CN Đống Đa.\n- 88888888 tại Ngân hàng EximBank – CN Ba Đình.\n- 1086669696969 tại Ngân hàng PGBank - CN Hà Nội."),
            new("Đại diện: " + htc?.CtrNoSigner?.Trim()),
            new("Chức vụ: " + htc?.CtrNoSignerPosition?.Trim()),

            new("BÊN B: " + dealer?.CompanyName?.Trim().ToUpper(), Bold: true),
            new("Địa chỉ: " + dealer?.CompanyAddress?.Trim()),
            new("Mã số thuế: " + dealer?.TaxCode?.Trim()),
            new("Điện thoại: " + dealer?.DealerPhoneNo?.Trim()),
            new("Fax: " + dealer?.DealerFaxNo?.Trim()),
            new("Số tài khoản:\n" + string.Join("\n", accounts)),
            new("Đại diện: " + dealer?.CtrNoSigner?.Trim()),
            new("Chức vụ: " + dealer?.CtrNoSignerPosition?.Trim()),
            new("Trên cơ sở Đơn đặt hàng của Bên B, sau khi thỏa thuận hai bên thống nhất ký kết Phụ Lục Hợp đồng mua bán cho (các) đơn hàng sau:"),
        };

        var orders = new List<string[]> { new[] { "STT", "Tên đơn hàng", "Xác nhận ngày" } };
        orders.AddRange(cars.GroupBy(x => x.SoCode).Select((g, i) => new[]
            { N(i + 1), g.Key, g.First().SoApprovedDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "" }));
        blocks.Add(new("", Rows: orders, Widths: new[] { 10d, 35, 20 }, RightAlign: new[] { true, false, false }));
        blocks.Add(new("theo các điều khoản và điều kiện như sau:"));

        blocks.Add(new("ĐIỀU 1: NỘI DUNG", Bold: true));
        blocks.Add(new($"Bên A đồng ý bán và Bên B đồng ý mua Lô xe ô tô mang nhãn hiệu Hyundai với tổng giá trị là: {N(total)} VNĐ (Bằng chữ: {words}).\nXe Ô tô bao gồm:\n(i) xe nguyên chiếc chưa bao gồm trang thiết bị mặc định - theo từng kiểu loại xe và:\n(ii) trang thiết bị mặc định - theo từng kiểu loại xe (AVN, Audio, Sạc điện….)\nCụ thể như sau:"));
        var rows = new List<string[]> { new[] { "STT", "TÊN XE", "SỐ LƯỢNG\n(Chiếc)", "ĐƠN GIÁ\n(VNĐ)", "THÀNH TIỀN\n(VNĐ)" } };
        rows.AddRange(groups.Select((g, i) => new[]
        {
            N(i + 1),
            $"Xe Ô tô (Sau đây gọi tắt là Xe):\n- Nhãn hiệu: HYUNDAI\n- Kiểu loại: {g.Car.SpecDesc}\n- Số lượng chỗ ngồi: {g.Car.Seats}\n- Xuất xứ: {g.Car.OriginNo}\n- Tình trạng: mới 100%\nVà các thông số khác theo Đơn hàng xác nhận số: {g.SoCodes}",
            N(g.Quantity), N(g.Car.UnitPrice), N(g.Amount),
        }));
        rows.Add(new[] { "", "Tổng cộng: " + words, N(groups.Sum(g => g.Quantity)), "", N(total) });
        blocks.Add(new("", Rows: rows, Widths: new[] { 10d, 35, 20, 32, 33 }, RightAlign: new[] { true, false, true, true, true }));

        blocks.Add(new(c.DCPType?.Trim() is "CKD.LC" or "CBU.LC"
            ? "Tổng đơn giá trên đã bao gồm Đầu AVN/AUDIO (là trang thiết bị mặc định - theo từng kiểu loại xe), thuế nhập khẩu, chi phí vận chuyển, thuế Giá trị gia tăng, thuế Tiêu thụ đặc biệt của Bên A nhưng không bao gồm thuế trước bạ, phí đăng ký, lưu hành xe và các chi phí liên quan khác của Bên B."
            : "Tổng đơn giá đã bao gồm (i) xe nguyên chiếc chưa bao gồm trang thiết bị mặc định - theo từng kiểu loại xe và (ii) trang thiết bị mặc định - theo từng kiểu loại xe (AVN, Audio, Sạc điện…), thuế nhập khẩu, chi phí vận chuyển, thuế giá trị gia tăng, thuế tiêu thụ đặc biệt của Bên A nhưng không bao gồm lệ phí trước bạ, phí đăng ký, lưu hành xe và các chi phí liên quan khác của Bên B.\nTổng đơn giá này có thể thay đổi theo quyết định của Bên A vào bất kỳ thời điểm nào trước thời điểm Bên A xuất Hóa đơn GTGT cho Bên B.",
            Lead: "Ghi chú: ", Italic: true));

        blocks.AddRange(DealerContractAppendix.PaymentTerms(c.DCPType,
            c.DepositPercent?.ToString("0.##", CultureInfo.InvariantCulture) ?? "",
            c.GuaranteeDays?.ToString(CultureInfo.InvariantCulture) ?? "").Select(x => new Dms40PdfBlock(x.Text, Lead: x.Bold)));

        blocks.Add(new("ĐIỀU 3: ĐIỀU KHOẢN KHÁC", Bold: true));
        blocks.Add(new($"- Phụ lục Hợp đồng này là một phần không thể tách rời của Hợp Đồng Nguyên Tắc Mua Bán Hàng hóa số: {principleRef}."));
        blocks.Add(new($"- Các điều khoản khác của Hợp Đồng Nguyên Tắc Mua Bán Hàng hóa số: {principleRef} vẫn được giữ nguyên."));
        blocks.Add(new("- Phụ lục Hợp đồng này được lập thành 02 bản tiếng Việt, mỗi bên giữ 01 bản có giá trị pháp lý như nhau."));
        blocks.Add(new("", KeepSpace: 110, Rows: new List<string[]> { new[] { "ĐẠI DIỆN BÊN A", "ĐẠI DIỆN BÊN B" } }, Widths: new[] { 1d, 1 }));
        return blocks;
    }
}
