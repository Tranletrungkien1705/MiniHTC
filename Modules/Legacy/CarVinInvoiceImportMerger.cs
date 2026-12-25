using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Ghép dòng Excel với dữ liệu đang có của VIN — port `FrmCapNhatThongTinHoaDon.btnImportExcel_Click`
/// (`FrmCapNhatThongTinHoaDon.cs:184-230`): ô trống (kể cả toàn dấu cách, theo `Util.IsNullOrEmpty`) thì GIỮ giá trị cũ;
/// có một VIN không tồn tại thì dừng cả lô.
/// </summary>
public static class CarVinInvoiceImportMerger
{
    /// <summary>Giá trị hiệu lực: Excel, rồi bản đã nhập, rồi hồ sơ xe (Car_VIN).</summary>
    public static string? Pick(string? excel, string? saved, string? master = null)
        => !string.IsNullOrWhiteSpace(excel) ? excel : !string.IsNullOrWhiteSpace(saved) ? saved : master;

    /// <summary>Kiểm cả lô trước khi ghi; trả null khi hợp lệ. Khóa của hai từ điển là VIN đã Trim + viết hoa.</summary>
    public static (string Code, string Vin, string Message)? Check(IEnumerable<CarVinInvoiceInfo> excelRows,
        IReadOnlyDictionary<string, CarVinInvoiceInfo> saved, IReadOnlyDictionary<string, CarVinMaster> masters)
    {
        foreach (var x in excelRows)
        {
            if (!masters.TryGetValue(x.VIN, out var car))
                return ("CommonAppData_CarVINNotFound", x.VIN, $"Không tìm thấy VIN {x.VIN} trong hệ thống!");
            // Dòng không đụng ngày thế chấp thì không chặn vì dữ liệu cũ.
            if (x.MortageStartDate is null && x.MortageEndDate is null) continue;
            saved.TryGetValue(x.VIN, out var old);
            var start = x.MortageStartDate ?? old?.MortageStartDate ?? car.MortageStartDate;
            var end = x.MortageEndDate ?? old?.MortageEndDate ?? car.MortageEndDate;
            if (end < start)
                return ("InvalidMortageEndDate", x.VIN, $"VIN {x.VIN}: ngày kết thúc thế chấp phải >= ngày bắt đầu.");
        }
        return null;
    }

    /// <summary>Chỉ ghi các ô có giá trị trong Excel vào dòng đang lưu.</summary>
    public static void Apply(CarVinInvoiceInfo row, CarVinInvoiceInfo excel)
    {
        row.InvoiceNoFactory = Pick(excel.InvoiceNoFactory, row.InvoiceNoFactory);
        row.InvoiceFactoryDate = excel.InvoiceFactoryDate ?? row.InvoiceFactoryDate;
        row.InvoiceFactorySearch = Pick(excel.InvoiceFactorySearch, row.InvoiceFactorySearch);
        row.InvoiceSpecName = Pick(excel.InvoiceSpecName?.Trim(), row.InvoiceSpecName);   // biz StdString
        row.BillNo = Pick(excel.BillNo, row.BillNo);
        row.CQNo = Pick(excel.CQNo, row.CQNo);
        row.CONo = Pick(excel.CONo, row.CONo);
        row.MortageBankCode = Pick(excel.MortageBankCode, row.MortageBankCode);
        row.MortageStartDate = excel.MortageStartDate ?? row.MortageStartDate;
        row.MortageEndDate = excel.MortageEndDate ?? row.MortageEndDate;
        row.RedeemDate = excel.RedeemDate ?? row.RedeemDate;
        row.InvoiceNoTransferred = Pick(excel.InvoiceNoTransferred, row.InvoiceNoTransferred);
        row.InvoiceTransferredSearch = Pick(excel.InvoiceTransferredSearch, row.InvoiceTransferredSearch);
        row.InvoiceTransferredDate = excel.InvoiceTransferredDate ?? row.InvoiceTransferredDate;
    }
}
