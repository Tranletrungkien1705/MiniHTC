using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using static MiniHTC.Services.FinanceModuleEndpoints;

namespace MiniHTC.Services;

/// <summary>Một xe của lô import hóa đơn TCG sau khi hệ thống tự lấy giá/VAT/mô tả (`#input_Car_Car_Full_Filter`).</summary>
public sealed record TcgImportLine(
    string Vin, string DealerCode, string InvoiceNo, string InvoiceDate, string InvoiceIdCode,
    string SourceInvoiceCode, string RefNo, string OsInvoiceCode,
    decimal UnitPrice, decimal Vat, string InvoiceAdjType,
    string BrandName, string CarType, string EngineNo, string ProductionYear, string ProductionMonth,
    string CustomsClearanceDate, string InvoiceNoFactory, string InvoiceFactorySearch, string SpecCode, string ActualSpec)
{
    /// <summary>Tiền ghi lên hóa đơn luôn dương (`Abs(t.TCGUnitPrice)`); chiều tăng/giảm nằm ở <see cref="InvoiceAdjType"/>.</summary>
    public decimal Amount => Math.Abs(UnitPrice);

    // Nguồn còn gom theo ConditionBankCode, nhưng biểu thức CASE + IsNull của nó luôn ra 'DEALER' nên không tách nhóm.
    public object GroupKey => (OsInvoiceCode, InvoiceNo, InvoiceIdCode, Vat, InvoiceDate, SourceInvoiceCode, InvoiceAdjType, RefNo);
}

/// <summary>
/// Giá, VAT, loại điều chỉnh và ràng buộc hóa đơn gốc khi import hóa đơn TCG —
/// port `VAT_TCGInvoice_ImportX_New20201210` (BizHTC.HDDTIntergration.cs:16389) và phần kiểm RefNo của
/// `VAT_TCGInvoiceCreateX_20201210` (:14512).
/// </summary>
public static class TcgInvoiceImportPricing
{
    public const string SourceRoot = "INVOICEROOT";
    public const string SourceAdj = "INVOICEADJ";
    public const string SourceReplace = "INVOICEREPLACE";
    public const string AdjNormal = "NORMAL";
    public const string AdjIncrease = "ADJINCREASE";
    public const string AdjDecrease = "ADJDESCREASE"; // nguồn viết sai chính tả, giữ nguyên

    /// <summary>Hóa đơn điều chỉnh lấy phần chênh so với giá đã xuất, loại khác lấy nguyên giá xe (:16655-16661).</summary>
    public static decimal UnitPrice(string sourceInvoiceCode, decimal? tcgUnitPrice, decimal tInvoicePrice)
        => (tcgUnitPrice ?? 0m) - (sourceInvoiceCode == SourceAdj ? tInvoicePrice : 0m);

    public static string AdjType(string sourceInvoiceCode, decimal unitPrice)
        => sourceInvoiceCode != SourceAdj || unitPrice == 0m ? AdjNormal : unitPrice < 0m ? AdjDecrease : AdjIncrease;

    public static string BrandName(CarInvoiceSpec? spec) => spec switch
    {
        null => "",
        { NumberOfSeats: 0 } => $"{spec.VehiclesType} hiệu HYUNDAI mới 100%",
        { NumberOfSeats: > 0 } => $"{spec.VehiclesType} {spec.NumberOfSeats} chỗ ngồi hiệu HYUNDAI mới 100%",
        _ => ""
    };

    /// <summary>Dựng dòng hóa đơn cho cả lô; Error khác null khi có xe giá 0 (:16781-16845). Các ô bắt buộc đã được endpoint kiểm.</summary>
    public static async Task<(List<TcgImportLine> Lines, string? Error)> BuildLinesAsync(
        AppDbContext db, Guid orgId, DbConnection conn, IReadOnlyCollection<FinImportTcgRowDto> rows)
    {
        var vins = rows.Select(r => Up(r.VIN)).ToList();
        var cars = (await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper())).ToListAsync())
            .ToLookup(c => Up(c.VIN));
        var specCodes = cars.SelectMany(g => g).Select(c => Up(c.ActualSpec)).Where(s => s != "").Distinct().ToList();
        var specs = (await db.CarInvoiceSpecs.AsNoTracking()
                .Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode.ToUpper())).ToListAsync())
            .ToLookup(s => Up(s.SpecCode));

        var lines = new List<TcgImportLine>();
        foreach (var r in rows)
        {
            var vin = Up(r.VIN);
            var source = Up(r.SourceInvoiceCode);
            var car = cars[vin].FirstOrDefault();
            var spec = specs[Up(car?.ActualSpec)].FirstOrDefault();
            var invoiced = source == SourceAdj ? await InvoicedPriceAsync(conn, vin) : 0m;
            var price = UnitPrice(source, car?.TCGUnitPrice, invoiced);
            if (price == 0m)
                return (lines, source == SourceAdj && car?.TCGUnitPrice is not null
                    ? $"VIN '{vin}' không có chênh lệch giữa giá TCG và giá đã xuất hóa đơn nên không lập được hóa đơn điều chỉnh!"
                    : $"VIN '{vin}' chưa có đơn giá TCG (đơn giá = 0) nên không tạo được hóa đơn!");

            lines.Add(new TcgImportLine(
                vin, (r.DealerCode ?? "").Trim(), Up(r.TCGInvoiceNo), (r.TCGInvoiceDate ?? "").Trim(), Up(r.InvoiceIDCode),
                source, Up(r.RefNo), Up(r.OS_HDDT_InvoiceCode),
                price, spec?.VAT ?? 0m, AdjType(source, price),
                BrandName(spec), spec?.CarType ?? "", car?.EngineNo ?? "", car?.ProductionYearActual ?? "", car?.ProductionMonth ?? "",
                car?.CustomsClearanceDate?.ToString("yyyy-MM-dd") ?? "", car?.InvoiceNoFactory ?? "", car?.InvoiceFactorySearch ?? "",
                car?.SpecCode ?? "", car?.ActualSpec ?? ""));
        }
        return (lines, null);
    }

    /// <summary>
    /// `Car_VIN.TInvoicePrice`: nguồn luôn ghi lại cột này bằng tổng các dòng hóa đơn 'F' của xe, điều chỉnh giảm mang dấu âm
    /// (`VAT_TCGInvoice_UpdTInvoicePrice` :17285-17345), nên tính thẳng từ hóa đơn thay vì giữ thêm một cột phải đồng bộ.
    /// </summary>
    public static async Task<decimal> InvoicedPriceAsync(DbConnection conn, string vin)
    {
        var rows = await QueryRowsAsync(conn, @"
            SELECT d.TCGUnitPrice, h.InvoiceAdjType
            FROM Fin_VAT_TCGInvoiceDetail d INNER JOIN Fin_VAT_TCGInvoice h ON h.TCGInvoiceCode = d.TCGInvoiceCode
            WHERE UPPER(d.VIN) = @v AND d.TCGStatusDetail = 'F'", new() { ("@v", Up(vin)) });
        return rows.Sum(r => D(r, "TCGUnitPrice") * (S(r, "InvoiceAdjType") == AdjDecrease ? -1 : 1));
    }

    /// <summary>
    /// Kiểm hóa đơn tham chiếu của một nhóm điều chỉnh/thay thế, và với thay thế thì chuyển hóa đơn gốc F → C.
    /// Trả lỗi thì nơi gọi phải rollback. Hóa đơn gốc (INVOICEROOT) không cần tham chiếu.
    /// </summary>
    public static async Task<(string Code, string Message)?> ApplyReferenceAsync(
        DbConnection conn, DbTransaction tx, string sourceInvoiceCode, string refNo, IEnumerable<string> vins, string now, string actor)
    {
        if (sourceInvoiceCode == SourceRoot) return null;
        if (sourceInvoiceCode is not (SourceAdj or SourceReplace))
            return ("ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_SourceInvoiceCodeInvalid",
                $"Loại hóa đơn '{sourceInvoiceCode}' không hợp lệ (INVOICEROOT, INVOICEADJ hoặc INVOICEREPLACE)!");

        var root = await QuerySingleTxAsync(conn, tx,
            "SELECT TCGInvoiceCode, SourceInvoiceCode FROM Fin_VAT_TCGInvoice WHERE UPPER(TCGInvoiceCode) = @c AND VatTCGStatus = 'F'", ("@c", refNo));
        if (root is null)
            return ("ErrHTC.VAT_TCGInvoiceCreate_InvalidRefNo", $"Không tìm thấy hóa đơn gốc '{refNo}' đã duyệt để điều chỉnh/thay thế!");
        var rootCode = S(root, "TCGInvoiceCode");

        var rootVins = (await QueryRowsTxAsync(conn, tx, "SELECT VIN FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c", ("@c", rootCode)))
            .Select(r => Up(S(r, "VIN"))).ToHashSet();
        foreach (var vin in vins)
        {
            if (!rootVins.Contains(vin))
                return ("ErrHTC.VAT_TCGInvoice_CheckExistVINInInvoiceReplaceAndAdj", $"VIN '{vin}' không có trong hóa đơn gốc '{rootCode}'!");
            var pending = await QuerySingleTxAsync(conn, tx,
                "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoiceDetail WHERE UPPER(VIN) = @v AND TCGStatusDetail = 'P'", ("@v", vin));
            if (pending is not null)
                return ("ErrHTC.VAT_TCGInvoice_VINExist2InvoicePending", $"VIN '{vin}' còn hóa đơn TCG chờ duyệt '{S(pending, "TCGInvoiceCode")}'!");
        }

        // Hóa đơn điều chỉnh không được điều chỉnh/thay thế tiếp; hóa đơn thay thế chỉ được điều chỉnh (:18120-18233).
        var rootSource = Up(S(root, "SourceInvoiceCode"));
        if (rootSource != SourceRoot && !(rootSource == SourceReplace && sourceInvoiceCode == SourceAdj))
            return ("ErrHTC.VAT_TCGInvoice_CheckAllSourceInvoiceCode_InvalidCheckAllSourceInvoiceCode",
                $"Hóa đơn '{rootCode}' là hóa đơn {(rootSource == SourceAdj ? "điều chỉnh" : "thay thế")} nên không được {(sourceInvoiceCode == SourceAdj ? "điều chỉnh" : "thay thế")} tiếp!");
        if (sourceInvoiceCode == SourceAdj) return null;

        var adj = await QuerySingleTxAsync(conn, tx, @"
            SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoice
            WHERE UPPER(RefNo) = @c AND VatTCGStatus NOT IN ('R','C') AND SourceInvoiceCode NOT IN ('INVOICEREPLACE','INVOICEROOT')", ("@c", refNo));
        if (adj is not null)
            return ("ErrHTC.VAT_TCGInvoice_CheckExistInvoiceReplaceOrAdj",
                $"Hóa đơn '{rootCode}' đã có hóa đơn điều chỉnh '{S(adj, "TCGInvoiceCode")}' còn hiệu lực nên không thay thế được!");

        await ExecTxAsync(conn, tx, "UPDATE Fin_VAT_TCGInvoice SET VatTCGStatus = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE TCGInvoiceCode = @c",
            ("@now", now), ("@by", actor), ("@c", rootCode));
        await ExecTxAsync(conn, tx, "UPDATE Fin_VAT_TCGInvoiceDetail SET TCGStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE TCGInvoiceCode = @c AND TCGStatusDetail = 'F'",
            ("@now", now), ("@by", actor), ("@c", rootCode));
        return null;
    }

    /// <summary>
    /// Xe chưa có giá TCG thì nhận giá từ bảng giá bán TCG theo spec khi cập nhật hóa đơn nhà máy
    /// (`Car_VIN_UpdMulti_InvoiceFactory_New20210111`, BizHTC.Car.cs:2017-2030). Nơi gọi tự SaveChanges.
    /// </summary>
    public static async Task FillUnitPriceAsync(AppDbContext db, Guid orgId, IEnumerable<CarVinMaster> cars)
    {
        var missing = cars.Where(c => c.TCGUnitPrice is null && !string.IsNullOrWhiteSpace(c.SpecCode)).ToList();
        if (missing.Count == 0) return;
        var codes = missing.Select(c => Up(c.SpecCode)).Distinct().ToList();
        var prices = (await db.TcgSalePrices.AsNoTracking()
                .Where(p => p.OrgId == orgId && codes.Contains(p.SpecCode.ToUpper())).ToListAsync())
            .ToLookup(p => Up(p.SpecCode));
        foreach (var car in missing)
            car.TCGUnitPrice = prices[Up(car.SpecCode)].FirstOrDefault()?.UnitPrice;
    }

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
