using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Một đoạn điều khoản PLHĐ: phần đậm đứng trước, phần thường theo sau.</summary>
public sealed record AppendixText(string Bold, string Text);

/// <summary>
/// Phụ lục hợp đồng (PLHĐ) phía HTC — port `CreatePDF`/`Add_Content_To_PDF` (2010.HTC FrmMngDMS40_CT_DealerContractHtc.cs:4730/4882)
/// và `btnPrint_Click` (:2048). Câu chữ Điều 2 của form HTC KHÁC form đại lý (<see cref="Dms40DealerContractPdf"/>), chỉ dùng chung phần vẽ.
/// </summary>
public static class DealerContractAppendix
{
    public static async Task<(byte[]? Pdf, string? Error)> CreateAsync(AppDbContext db, Guid orgId, DmsDealerContract c)
    {
        var dtls = await db.DmsDealerContractDtls.AsNoTracking()
            .Where(l => l.OrgId == orgId && l.DlrCtrNo == c.DlrCtrNo).OrderBy(l => l.Id).ToListAsync();
        if (dtls.Count == 0) return (null, "Lưới danh sách xe trống!");

        var principle = await db.PrincipleContracts.AsNoTracking()
            .Where(x => x.OrgId == orgId && x.DealerCode == c.DealerCode && x.FlagActive == "1")
            .OrderByDescending(x => x.PrincipleContractDate).FirstOrDefaultAsync();
        if (principle is null) return (null, $"Đại lý '{c.DealerCode}' chưa có hợp đồng nguyên tắc!");

        var carIds = dtls.Select(l => l.CarId).Distinct().ToList();
        var cars = await db.CarVinMasters.AsNoTracking()
            .Where(v => v.OrgId == orgId && (carIds.Contains(v.VIN) || (v.CarId != null && carIds.Contains(v.CarId)))).ToListAsync();
        var specCodes = cars.Where(v => v.SpecCode != null).Select(v => v.SpecCode!).Distinct().ToList();
        var specs = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode)).ToListAsync();
        var soLines = await db.SalesOrderLines.AsNoTracking()
            .Where(l => l.OrgId == orgId && l.CarId != null && carIds.Contains(l.CarId)).ToListAsync();
        var soIds = soLines.Select(l => l.SalesOrderId).Distinct().ToList();
        var orders = await db.SalesOrders.AsNoTracking().Where(o => o.OrgId == orgId && soIds.Contains(o.Id)).ToListAsync();
        var dealers = await db.Dealers.AsNoTracking()
            .Where(d => d.OrgId == orgId && (d.DealerCode == c.DealerCode || d.DealerCode == DealerContractSigner.HtcDealerCode)).ToListAsync();

        var rows = new List<Dms40CtrCar>();
        foreach (var l in dtls)
        {
            var car = cars.FirstOrDefault(v => v.CarId == l.CarId) ?? cars.FirstOrDefault(v => v.VIN == l.CarId);
            var spec = specs.FirstOrDefault(s => s.SpecCode == car?.SpecCode);
            if (car is null || spec is null) return (null, $"Xe '{l.CarId}' chưa có mẫu xe (Spec) nên không sinh được phụ lục hợp đồng.");
            var soLine = soLines.FirstOrDefault(x => x.CarId == l.CarId);
            var so = orders.FirstOrDefault(o => o.Id == soLine?.SalesOrderId);
            rows.Add(new Dms40CtrCar(spec.SpecCode, spec.SpecDesc ?? "", spec.NumberOfSeats, l.OriginNo ?? "", l.ProductionYear,
                so?.SoCode ?? car.SOCode ?? "", l.ApprovedDate ?? soLine?.ApprovedDate, l.UnitPrice));
        }

        var blocks = DealerContractAppendixPdf.Compose(c, rows, principle,
            dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode), dealers.FirstOrDefault(d => d.DealerCode == DealerContractSigner.HtcDealerCode));
        return (Dms40DealerContractPdf.Render(blocks, "PHỤ LỤC HỢP ĐỒNG " + c.DlrCtrNo), null);
    }

    /// <summary>
    /// Điều 2 theo phương thức thanh toán (`DCPType`), nguyên văn nguồn :5498-6405. Sáu mẫu in của `btnPrint_Click`:
    /// CBU.BL · CKD.BL/BL · CBU.LC · CKD.LC/LC · 100 · TCG.BL; mã khác rơi vào mẫu "Xe 100%" như nguồn.
    /// </summary>
    public static IReadOnlyList<AppendixText> PaymentTerms(string? dcpType, string deposit, string days) => (dcpType ?? "").Trim() switch
    {
        "CBU.BL" => CbuBl,
        "CBU.LC" => CbuLc,
        "TCG.BL" => TcgBl,
        "CKD.LC" or "LC" => Ckd(deposit, days, "LC nội bộ trả chậm"),
        _ => Ckd(deposit, days, "LC trả chậm"),
    };

    // Ba mẫu CKD.BL, CKD.LC và 100 của nguồn chỉ khác nhau tên loại LC ở "Trường hợp 2".
    private static AppendixText[] Ckd(string deposit, string days, string lcName) => new AppendixText[]
    {
        new(@"ĐIỀU 2: THANH TOÁN", ""),
        new("", "Hai bên cùng thống nhất các điều kiện thanh toán như sau:\nTổng giá trị của Phụ lục Hợp đồng này được thanh toán làm hai đợt cụ thể là:"),
        new("2.1     Đợt 1:", " Trong thời hạn quy định theo Chính sách của Bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B (1) thanh toán tiền tương đương tối thiểu " + deposit + "% tổng giá trị của Phụ lục Hợp đồng này; và (2) xuất trình hoặc ủy quyền cho Ngân hàng phát hành (Ngân hàng phục vụ Bên B) xuất trình Bản gốc Bảo lãnh thanh toán (hoặc LC) có điều khoản cho phép giao hàng từng phần, có giá trị bằng giá trị phần còn lại của Phụ lục Hợp đồng này sau khi trừ đi giá trị phải thanh toán ở phần (1) cho Bên A. Ngân hàng phục vụ Bên B phải là Ngân hàng được Bên A chấp nhận.\nTrường hợp Bên B hoàn thành thanh toán 100% giá trị của từng hồ sơ xe cho Bên A, Bên A tiến hành bàn giao số lượng hồ sơ xe đó cho Bên B và/hoặc Bên thứ ba do Bên B chỉ định.\nTrường hợp phát hành LC, điều khoản của LC phải bao gồm tối thiểu các nội dung sau:"),
        new("Trường hợp 1:", " Bên B sử dụng sản phẩm Upas LC:"),
        new("", @"-  Thời hạn UPAS LC không quá 365 ngày nhưng Bên A được nhận tiền trong vòng 15 ngày kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp."),
        new("", @"-  Ngân hàng thông báo LC: theo thông báo của Bên A tại thời điểm phát hành LC."),
        new("Trường hợp 2:", " Bên B sử dụng sản phẩm LC nội bộ trả chậm được thanh toán trước hạn:"),
        new("", @"-  Thời hạn thanh toán của " + lcName + @" không quá 365 ngày kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp. Bên A có quyền gửi văn bản đề nghị Ngân hàng thanh toán trước hạn LC trong vòng 15 ngày kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng). Trong trường hợp đó, phí thanh toán trước hạn được quy định như sau:"),
        new("", "•  " + "Trường hợp Ngân hàng thanh toán trước hạn cho Bên A trước ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng): Bên A chịu phí thanh toán trước hạn từ ngày Bên A được thanh toán trước hạn đến hết ngày thứ 14 kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp. Bên B chịu phí thanh toán trước hạn từ ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp đến ngày tất toán giao dịch thanh toán trước hạn LC.\n"),
        new("", "•  " + "Trường hợp Ngân hàng thanh toán trước hạn cho Bên A vào ngày thứ 15 kể từ ngày Ngân hàng nhận được bộ chứng từ xe phù hợp (ngày biên bản giao nhận bộ chứng từ cho Ngân hàng): Bên B chịu phí thanh toán trước hạn từ ngày bên A được thanh toán trước hạn đến ngày tất toán giao dịch thanh toán trước hạn LC. Trường hợp ngày thứ 15 kể từ ngày biên bản giao nhận bộ chứng từ cho Ngân hàng rơi vào ngày nghỉ ( thứ 7, Chủ nhật, hoặc ngày nghỉ lễ theo quy định của nhà nước) thì việc thanh toán sẽ được thực hiện vào ngày làm việc liền kề trước các ngày nghỉ nêu trên và phí thanh toán trước hạn do Bên B chịu phí\n"),
        new("", @"-  Bên B được phép thanh toán từng phần bộ chứng từ trước ngày đến hạn thanh toán của LC."),
        new("Trường hợp 3:", " Bên B sử dụng sản phẩm LC trả chậm:"),
        new("", @"-  Thời hạn LC trả chậm không quá 15 ngày kể từ ngày Ngân hàng nhận được bộ hồ sơ xe phù hợp."),
        new("", @"-  Bên B được phép thanh toán từng phần bộ chứng từ trước ngày đến hạn thanh toán của LC."),
        new("Lưu ý:", " Trường hợp có sự thay đổi về đơn giá, Các Bên theo quy định và chính sách của Bên A làm Phụ lục Điều chỉnh và thanh toán theo Phụ lục Điều chỉnh."),
        new("2.2     Đợt 2:", " Bên B thanh toán phần còn lại cho Bên A tương đương giá trị phải thanh toán còn lại của từng hồ sơ xe thực tế Bên B đã nhận xe từ Bên A hoặc đại diện theo ủy quyền của Bên A theo Phụ lục Hợp đồng này trong vòng " + days + " ngày (Bên A không thu bất cứ loại phí, lãi vay trong vòng " + days + " ngày này), kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi số lượng hồ sơ xe đó (tương ứng số lượng xe mà Bên B đã nhận bàn giao) cho Ngân hàng và/hoặc Bên thứ ba chuyển phát do Ngân hàng chỉ định."),
        new("", @"Để được nhận xe, trên hệ thống DMS, Bên A ghi nhận Bên B đã hoàn thành nghĩa vụ thanh toán Đợt 1 theo quy định của Khoản 2.1 Điều 2 Phụ lục Hợp đồng này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và Hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận, cho Ngân hàng."),
        new("2.3     ", "Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng."),
        new("2.4     ", "Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B thanh toán cho Bên A bằng chuyển khoản ngân hàng."),
    };

    private static readonly AppendixText[] CbuBl =
    {
        new(@"ĐIỀU 2: THANH TOÁN", ""),
        new("", "Hai bên cùng thống nhất các điều kiện thanh toán như sau:\nTổng giá trị của Phụ lục Hợp đồng này, được trả tiền làm hai đợt cụ thể là:"),
        new("2.1     Đợt 1:", "Trong thời hạn quy định theo Chính sách của bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B i) trả tiền tương đương tối thiểu 30% tổng giá trị của Phụ lục Hợp đồng này; và ii) xuất trình và giao hoặc ủy quyền cho Ngân hàng phát hành xuất trình và giao Bản gốc Bảo lãnh thanh toán của Ngân hàng được Bên A chấp nhận có giá trị tối đa 70% tổng giá trị của Phụ lục này cho Bên A.\nBản gốc Bảo lãnh thanh toán này đã có hiệu lực từ ngày phát hành hoặc tự động có hiệu lực toàn bộ kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi bất cứ hồ sơ xe nào lần đầu tiên theo quy định nêu trên cho Ngân hàng phục vụ Bên B hoặc bên thứ ba chuyển phát do ngân hàng phát hành bảo lãnh chỉ định. Bảo lãnh thanh toán này có hiệu lực từng phần theo giá trị số lượng hồ sơ xe tương ứng số xe mà Bên B đã nhận từ Bên A hoặc đại diện ủy quyền của Bên A (Chi tiết số xe thực tế trong Biên bản giao nhận xe được đại diện có thẩm quyền của Bên B xác nhận) và trong vòng 30 ngày kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi/bàn giao số lượng hồ sơ xe đó cho Ngân hàng phát hành bảo lãnh của Bên B. Giá trị bảo lãnh thanh toán này tối đa phải bằng 70% Tổng giá trị của Phụ lục Hợp đồng này."),
        new("Lưu ý:", "Trường hợp có sự thay đổi về đơn giá Các Bên theo quy định và chính sách của HTCVN làm Phụ lục Điều chỉnh và thanh toán theo Phụ lục Điều chỉnh."),
        new("2.2     Đợt 2:", "Bên B trả tiền tương đương 70% giá trị của từng hồ sơ xe thực tế Bên B đã nhận xe từ Bên A hoặc đại diện theo ủy quyền của Bên A của Phụ lục Hợp đồng này trong vòng không quá 30 ngày, kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A (Bên nhận Bảo lãnh) gửi số lượng hồ sơ xe đó (tương ứng số lượng xe mà bên B đã nhận bàn giao) cho Ngân hàng phát hành bảo lãnh của Bên B và/hoặc Bên thứ ba chuyển phát do ngân hàng phát hành Bảo lãnh (Ngân hàng phục vụ Bên B) chỉ định. Để được nhận xe, trên hệ thống DMS, HTCVN ghi nhận Bên B đã hoàn thành thanh toán Đợt 1 quy định của Khoản 2.1 Điều 2 Phụ lục này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận, chô Ngân hàng phát hành Bảo lãnh. Bên A không thu bất cứ loại phí, lãi vay trong vòng 30 ngày mà Bên B sử dụng Bảo lãnh của Ngân hàng."),
        new("2.3     ", "Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng."),
        new("2.4     ", "Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B thanh toán cho Bên A bằng chuyển khoản."),
    };

    private static readonly AppendixText[] CbuLc =
    {
        new(@"ĐIỀU 2: THANH TOÁN", ""),
        new("", "Hai bên cùng thống nhất các điều kiện thanh toán như sau:\nTổng giá trị của Phụ lục Hợp đồng này, được trả tiền làm hai đợt cụ thể là:"),
        new("2.1     Đợt 1:", "Trong thời hạn quy định theo Chính sách của bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B i) trả tiền tương đương tối thiểu 30% tổng giá trị của Phụ lục Hợp đồng này; và ii) yêu cầu Ngân hàng được Bên A chấp nhận phát hành LC nội địa cho Bên A hưởng lợi với các điều kiện sau:\n•  LC nội địa có giá trị tối đa 70% tổng giá trị của Phụ lục hợp đồng này.\n•  Thời hạn thanh toán của LC nội địa: trong vòng 30 ngày kể từ ngày Ngân hàng phát hành LC nội địa nhận được bộ hồ sơ xe hợp lệ.\n•  Có điều khoản cho phép giao hàng từng phần.\n•  Ngân hàng thông báo LC: theo thông báo của Bên A tại thời điểm phát hành LC."),
        new("2.2     Đợt 2:", "Bên A xuất trình bộ hồ sơ xe tương ứng với số xe mà Bên B đã nhận từ Bên A hoặc đại diện ủy quyền của Bên A (Chi tiết số xe thực tế trong Biên bản giao nhận xe được đại diện có thẩm quyền của Bên B xác nhận) đến Ngân hàng phát hành LC nội địa để được thanh toán theo quy định của LC. Ngân hàng phát hành LC nội địa trả tiền tương đương giá trị đòi tiền theo LC của bộ hồ sơ xe do Bên A xuất trình đến trong vòng 30 ngày kể từ ngày Ngân hàng phát hành nhận được bộ hồ sơ xe hợp lệ.\nĐể được nhận xe, trên Hệ thống DMS, HTCVN ghi nhận Bên B đã hoàn thành thanh toán Đợt 1 quy định của Khoản 2.1 Điều 2 Phụ lục này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận cho Ngân hàng phát hànhLC nội địa . Bên A không thu bất cứ loại phí, lãi vay trong vòng ...30... ngày kể từ ngày hồ sơ xe hợp lệ được Bên A xuất trình đến Ngân hàng phát hành LC nội địa."),
        new("2.3     ", "Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng."),
        new("2.4     ", "Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B/Ngân hàng phát hành LC nội địa thanh toán vào tài khoản của Bên A."),
    };

    private static readonly AppendixText[] TcgBl =
    {
        new(@"ĐIỀU 2: THANH TOÁN", ""),
        new("", "Hai bên cùng thống nhất các điều kiện thanh toán như sau:\nTổng giá trị của Phụ lục Hợp đồng này, được trả tiền làm hai đợt cụ thể là:"),
        new("2.1     Đợt 1:", "Trong thời hạn quy định theo Chính sách của bên A, kể từ ngày Bên A xác nhận Đơn hàng, Bên B i) trả tiền tương đương tối thiểu 15% tổng giá trị của Phụ lục Hợp đồng này; và ii) xuất trình và giao hoặc ủy quyền cho Ngân hàng phát hành xuất trình và giao Bản gốc Bảo lãnh thanh toán của Ngân hàng được Bên A chấp nhận có giá trị tối đa 85% tổng giá trị của Phụ lục này cho Bên A.\nBản gốc Bảo lãnh thanh toán này đã có hiệu lực từ ngày phát hành hoặc tự động có hiệu lực toàn bộ kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi bất cứ hồ sơ xe nào lần đầu tiên theo quy định nêu trên cho Ngân hàng phục vụ Bên B hoặc bên thứ ba chuyển phát do ngân hàng phát hành bảo lãnh chỉ định. Bảo lãnh thanh toán này có hiệu lực từng phần theo giá trị số lượng hồ sơ xe tương ứng số xe mà Bên B đã nhận từ Bên A hoặc đại diện ủy quyền của Bên A (Chi tiết số xe thực tế trong Biên bản giao nhận xe được đại diện có thẩm quyền của Bên B xác nhận) và trong vòng 15 ngày kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A gửi/bàn giao số lượng hồ sơ xe đó cho Ngân hàng phát hành bảo lãnh của Bên B. Giá trị bảo lãnh thanh toán này tối đa phải bằng 85% Tổng giá trị của Phụ lục Hợp đồng này."),
        new("Lưu ý:", "Trường hợp có sự thay đổi về đơn giá Các Bên theo quy định và chính sách của HTCVN làm Phụ lục Điều chỉnh và thanh toán theo Phụ lục Điều chỉnh."),
        new("2.2     Đợt 2:", "Bên B trả tiền tương đương 85% giá trị của từng hồ sơ xe thực tế Bên B đã nhận xe từ Bên A hoặc đại diện theo ủy quyền của Bên A của Phụ lục Hợp đồng này trong vòng không quá 15 ngày, kể từ ngày Bên A hoặc Ngân hàng phục vụ Bên A (Bên nhận Bảo lãnh) gửi số lượng hồ sơ xe đó (tương ứng số lượng xe mà bên B đã nhận bàn giao) cho Ngân hàng phát hành bảo lãnh của Bên B và/hoặc Bên thứ ba chuyển phát do ngân hàng phát hành Bảo lãnh (Ngân hàng phục vụ Bên B) chỉ định. Để được nhận xe, trên hệ thống DMS, HTCVN ghi nhận Bên B đã hoàn thành thanh toán Đợt 1 quy định của Khoản 2.1 Điều 2 Phụ lục này. Bên A chịu trách nhiệm về tính hợp pháp của hồ sơ xe và bàn giao đầy đủ toàn bộ hồ sơ xe hợp lệ theo quy định của pháp luật của từng xe và hóa đơn GTGT của số lượng mà thực tế Bên B đã nhận, chô Ngân hàng phát hành Bảo lãnh. Bên A không thu bất cứ loại phí, lãi vay trong vòng 15 ngày mà Bên B sử dụng Bảo lãnh của Ngân hàng."),
        new(@"2.3     Bảo lãnh thanh toán/Cam kết thanh toán của Công ty cổ phần Tập đoàn Thành Công (“Tập đoàn Thành Công”)", ""),
        new("", @"-  Bên B có thể sử dụng Bảo lãnh thanh toán/Cam kết thanh toán của Tập đoàn Thành Công thay thế cho việc thanh toán tiền cọc và Bảo lãnh ngân hàng nhưng phải chịu Chi phí chậm trả theo các mốc phải hoàn thành thanh toán theo chính sách của HTCVN trong từng thời kỳ."),
        new("", @"-	Chi phí chậm trả được tính theo lãi suất công bố của HTCVN và được thông báo bằng văn đến Bên B, đồng thời Chi phí chậm trả được chốt vào ngày 05 hàng tháng và phải được thanh toán không muộn hơn ngày 25 của tháng đó."),
        new("", @"-	Trường hợp Bên B không xuất trình bảo lãnh của Tập đoàn Thành Công, Bên B sẽ phải thực hiện việc thanh toán theo quy định tại Điều 2.1 và 2.2 của Hợp đồng."),
        new("2.4     ", "Đồng tiền thanh toán: Thanh toán bằng tiền Việt Nam đồng."),
        new("2.5     ", "Phương thức thanh toán: Mọi khoản tiền sẽ được Bên B thanh toán cho Bên A bằng chuyển khoản."),
    };
}
