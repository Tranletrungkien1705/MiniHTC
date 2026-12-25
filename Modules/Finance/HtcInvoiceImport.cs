using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Lỗi nghiệp vụ khi import hóa đơn HTC; endpoint đổi thành HTTP 400 kèm mã lỗi gốc.</summary>
public sealed class HtcInvoiceImportException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Một dòng Mst_CarInvoice theo ActualSpec của xe.</summary>
public sealed record HtcInvoiceImportSpec(string VehiclesType, int NumberOfSeats, string CarType, decimal VAT);

/// <summary>Khóa gom hóa đơn (select distinct #tbl_VAT_HTCInvoice, BizHTC.HDDTIntergration.cs:2067-2085).</summary>
public sealed record HtcInvoiceImportKey(
    string OsCode, string No, string Dealer, string IdCode, decimal Vat, string BankCode,
    string Date, string Source, string AdjType, string RefNo);

/// <summary>Dòng xe đã tính giá. UnitPrice còn DẤU (âm = điều chỉnh giảm); khi ghi hóa đơn lấy trị tuyệt đối.</summary>
public sealed record HtcInvoiceImportLine(
    HtcInvoiceImportKey Key, string VIN, CarVinMaster? Car, decimal UnitPrice, string BrandName, string CarType);

public sealed record HtcInvoiceImportDevice(string VIN, string ActualSpec, string DeviceTypeCode, string DeviceTypeName, DevicePrice Price);

/// <summary>Quy tắc của VAT_HTCInvoice_ImportX_20201210 (BizHTC.HDDTIntergration.cs:1718-2392) và các bước nó gọi.</summary>
public static class HtcInvoiceImportRules
{
    public const string Root = "INVOICEROOT", Replace = "INVOICEREPLACE", Adj = "INVOICEADJ";
    public const string Normal = "NORMAL", AdjIncrease = "ADJINCREASE", AdjDecrease = "ADJDESCREASE"; // chính tả của nguồn

    public static string Std(string? s) => (s ?? "").Trim().ToUpperInvariant();

    // :1976-2064 — giá lấy từ xe, VAT lấy từ Mst_CarInvoice; DonGia/VAT của payload không dùng.
    public static HtcInvoiceImportLine BuildLine(FinImportHtcRowDto r, CarVinMaster? car, HtcInvoiceImportSpec? spec, string? bankCode)
    {
        var src = Std(r.SourceInvoiceCode);
        var price = (car?.UnitPriceActual ?? 0m) - (src == Adj ? car?.TInvoicePrice ?? 0m : 0m);
        var adjType = src != Adj || price == 0m ? Normal : price < 0m ? AdjDecrease : AdjIncrease;
        var bank = Std(bankCode);
        var brand = spec is null || spec.NumberOfSeats < 0 ? ""
            : spec.NumberOfSeats == 0 ? $"{spec.VehiclesType} hiệu HYUNDAI mới 100%"
            : $"{spec.VehiclesType} {spec.NumberOfSeats} chỗ ngồi hiệu HYUNDAI mới 100%";
        var date = DateTime.Parse(r.HTCInvoiceDate!.Trim(), CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = new HtcInvoiceImportKey(Std(r.OS_HDDT_InvoiceCode), Std(r.HTCInvoiceNo), Std(r.DealerCode), Std(r.InvoiceIDCode),
            spec?.VAT ?? 0m, bank.Length == 0 ? "DEALER" : bank, date, src, adjType, Std(r.RefNo));
        return new HtcInvoiceImportLine(key, Std(r.VIN), car, price, brand, spec?.CarType ?? "");
    }

    // :2096-2150 — có xe giá = 0 thì chặn cả lô, rồi mới gom hóa đơn.
    public static List<IGrouping<HtcInvoiceImportKey, HtcInvoiceImportLine>> Group(IEnumerable<HtcInvoiceImportLine> lines)
    {
        var list = lines.ToList();
        var zero = list.FirstOrDefault(x => x.UnitPrice == 0m);
        if (zero is not null)
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_InvalidValues",
                zero.Car is null ? $"Không tìm thấy xe VIN '{zero.VIN}' nên không có đơn giá để xuất hóa đơn."
                : zero.Key.Source == Adj ? $"Xe VIN '{zero.VIN}' không có chênh lệch giữa đơn giá thực tế và giá đã xuất hóa đơn, không thể điều chỉnh."
                : $"Đơn giá thực tế của xe VIN '{zero.VIN}' bằng 0, không thể xuất hóa đơn.");
        return list.GroupBy(x => x.Key).ToList();
    }

    // :2231-2272 — giá thiết bị còn hiệu lực mới nhất theo từng (VIN, loại thiết bị); :3915-4010 — kiểm trùng và kiểm spec thực tế.
    public static List<HtcInvoiceImportDevice> PickDevices(
        IEnumerable<CarVinMaster> cars, IEnumerable<DeviceCar> deviceCars, IEnumerable<DevicePrice> prices,
        IReadOnlyDictionary<string, string> deviceTypeNames, DateTime today)
    {
        var result = new List<HtcInvoiceImportDevice>();
        foreach (var car in cars)
        {
            var actualSpec = Std(car.ActualSpec);
            foreach (var type in deviceCars.Where(x => Std(x.VIN) == Std(car.VIN)).GroupBy(x => Std(x.DeviceTypeCode)))
            {
                if (!deviceTypeNames.TryGetValue(type.Key, out var typeName)) continue;
                var matched = type.SelectMany(dc => prices
                        .Where(p => Std(p.SpecCode) == Std(dc.SpecCode) && Std(p.DeviceTypeCode) == type.Key
                            && p.Status == "1" && p.EffectiveDate != null && p.EffectiveDate.Value.Date <= today.Date)
                        .Select(p => (Spec: Std(dc.SpecCode), Price: p)))
                    .ToList();
                if (matched.Count == 0) continue;
                var latest = matched.Max(x => x.Price.EffectiveDate!.Value.Date);
                var top = matched.Where(x => x.Price.EffectiveDate!.Value.Date == latest).ToList();
                if (top.Count > 1)
                    throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceCreate_DuplicateKeyDeviceDetail",
                        $"Xe VIN '{car.VIN}' có nhiều giá thiết bị loại '{type.Key}' cùng ngày hiệu lực {latest:yyyy-MM-dd}.");
                if (top[0].Spec != actualSpec)
                    throw new HtcInvoiceImportException("ErrHTC.CommonAppData_Mng_Device_CarExist",
                        $"Thiết bị loại '{type.Key}' của xe VIN '{car.VIN}' gắn theo spec '{top[0].Spec}', không khớp spec thực tế '{actualSpec}'.");
                result.Add(new HtcInvoiceImportDevice(Std(car.VIN), actualSpec, type.Key, typeName, top[0].Price));
            }
        }
        return result;
    }

    // VAT_HTCInvoice_CheckAllSourceInvoiceCode (:4869-4982)
    public static bool IsRefAllowed(string source, string refSource) => source switch
    {
        Adj => refSource is Root or Replace,
        Replace => refSource is not (Adj or Replace),
        _ => true
    };

    // VAT_HTCInvoice_UpdTInvoicePrice (:810-1093) — tổng giá đã xuất, điều chỉnh giảm tính âm.
    public static decimal SumInvoiced(IEnumerable<(decimal Price, string Status, string AdjType)> lines, bool finishedOnly)
        => lines.Where(x => finishedOnly ? x.Status == "F" : x.Status is not ("R" or "C"))
            .Sum(x => x.AdjType == AdjDecrease ? -x.Price : x.Price);
}

/// <summary>Đọc/ghi dữ liệu cho import hóa đơn HTC. Mọi hàm chạy trong transaction của endpoint.</summary>
internal static class HtcInvoiceImportStore
{
    private static string S(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.S(row, key);
    private static decimal D(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.D(row, key);

    internal static async Task<List<HtcInvoiceImportLine>> LoadLinesAsync(
        AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, List<FinImportHtcRowDto> rows)
    {
        var vins = rows.Select(r => HtcInvoiceImportRules.Std(r.VIN)).ToList();
        var cars = (await db.CarVinMasters.Where(x => x.OrgId == orgId && vins.Contains(x.VIN)).ToListAsync())
            .GroupBy(x => x.VIN).ToDictionary(x => x.Key, x => x.First());
        var lines = new List<HtcInvoiceImportLine>();
        foreach (var r in rows)
        {
            var vin = HtcInvoiceImportRules.Std(r.VIN);
            if (!cars.TryGetValue(vin, out var car))
            {
                lines.Add(HtcInvoiceImportRules.BuildLine(r, null, null, null));
                continue;
            }

            if (HtcInvoiceImportRules.Std(r.SourceInvoiceCode) == HtcInvoiceImportRules.Adj)
            {
                // Hóa đơn lập tay ở app chưa cập nhật Car_Car.TInvoicePrice nên tính lại từ dòng hóa đơn trước khi lấy chênh lệch.
                var invoiced = await InvoicedLinesAsync(conn, tx, vin);
                if (invoiced.Count > 0) car.TInvoicePrice = HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: true);
            }

            var specRow = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT VehiclesType, NumberOfSeats, CarType, VAT FROM Fin_Mst_CarInvoice WHERE UPPER(SpecCode) = @s",
                ("@s", HtcInvoiceImportRules.Std(car.ActualSpec)));
            var spec = specRow is null ? null
                : new HtcInvoiceImportSpec(S(specRow, "VehiclesType"), (int)D(specRow, "NumberOfSeats"), S(specRow, "CarType"), D(specRow, "VAT"));

            var guarantees = await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, @"
                SELECT DISTINCT g.GuaranteeNo, g.BankCode
                FROM Fin_Pmt_GuaranteeDetail d
                INNER JOIN Fin_Pmt_Guarantee g ON d.GuaranteeNo = g.GuaranteeNo
                WHERE (UPPER(d.VIN) = @vin OR (@car <> '' AND d.CarID = @car))
                  AND d.GrtDetailStatus NOT IN ('R','C') AND g.GuaranteeStatus NOT IN ('R','C')",
                ("@vin", vin), ("@car", (car.CarId ?? "").Trim()));
            // Ở nguồn, hai bảo lãnh hiệu lực làm xe bị nhân đôi dòng rồi vướng lỗi trùng khóa.
            if (guarantees.Count > 1)
                throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceCreate_DuplicateKeyDetail",
                    $"Xe VIN '{vin}' đang thuộc nhiều bảo lãnh còn hiệu lực: {string.Join(", ", guarantees.Select(g => S(g, "GuaranteeNo")))}.");

            var line = HtcInvoiceImportRules.BuildLine(r, car, spec, guarantees.Count == 1 ? S(guarantees[0], "BankCode") : null);

            // Xe đóng thùng lấy Loại xe theo số GCN thùng (:3808-3832).
            if (HtcInvoiceImportRules.Std(car.TypeCB) == "Y" && !string.IsNullOrWhiteSpace(car.CabinCertificateNo))
            {
                var cabin = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                    "SELECT CarType FROM Fin_Mst_CabinCertificate WHERE UPPER(CabinCertificateNo) = @c AND FlagActive = '1'",
                    ("@c", HtcInvoiceImportRules.Std(car.CabinCertificateNo)));
                if (cabin is not null) line = line with { CarType = S(cabin, "CarType").Trim() };
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>Các điều kiện chặn của VAT_HTCInvoiceCreateX_20201210/UpdateX cho một hóa đơn; trả mã hóa đơn tham chiếu thật.</summary>
    internal static async Task<string> CheckGroupAsync(
        DbConnection conn, DbTransaction tx, IGrouping<HtcInvoiceImportKey, HtcInvoiceImportLine> grp, bool checkNo = true)
    {
        var key = grp.Key;
        if (key.Source is not (HtcInvoiceImportRules.Root or HtcInvoiceImportRules.Replace or HtcInvoiceImportRules.Adj))
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_SourceInvoiceCodeInvalid",
                $"Loại hóa đơn '{key.Source}' không hợp lệ (INVOICEROOT, INVOICEREPLACE hoặc INVOICEADJ).");
        if (checkNo && key.No.Length < 7)
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength", $"Số hóa đơn HTC '{key.No}' phải có tối thiểu 7 ký tự.");
        if (checkNo && !double.TryParse(key.No, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat2", $"Số hóa đơn HTC '{key.No}' phải là chuỗi chữ số hợp lệ.");

        Dictionary<string, object?>? refInv = null;
        if (key.RefNo.Length > 0)
            refInv = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT HTCInvoiceCode, VatHTCStatus, SourceInvoiceCode FROM Fin_VAT_HTCInvoice WHERE UPPER(HTCInvoiceCode) = @r", ("@r", key.RefNo));
        if (key.Source != HtcInvoiceImportRules.Root)
        {
            if (refInv is null)
                throw new HtcInvoiceImportException("ErrHTC.CommonAppData_VAT_HTCInvoiceNotFound", $"Không tìm thấy hóa đơn tham chiếu '{key.RefNo}'.");
            if (S(refInv, "VatHTCStatus") != "F")
                throw new HtcInvoiceImportException("ErrHTC.CommonAppData_MstInvoiceIDInvalidVatHTCStatus",
                    $"Hóa đơn tham chiếu '{key.RefNo}' phải ở trạng thái đã duyệt ('F'); hiện tại: '{S(refInv, "VatHTCStatus")}'.");
        }

        foreach (var line in grp)
        {
            var car = line.Car!; // Group() đã chặn xe không tồn tại
            if (HtcInvoiceImportRules.Std(car.DealerCode) != key.Dealer)
                throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceCreate_InvalidDealerCode",
                    $"Xe VIN '{line.VIN}' thuộc đại lý '{car.DealerCode}', không khớp đại lý '{key.Dealer}' trên hóa đơn.");
            if (key.Source == HtcInvoiceImportRules.Root)
            {
                var exist = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                    "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE UPPER(VIN) = @v AND HTCStatusDetail IN ('P','F','A') AND IsDeviceRow = 0",
                    ("@v", line.VIN));
                if (exist is not null)
                    throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceImportNew_ExistHTCInvoice",
                        $"VIN '{line.VIN}' đã tồn tại trong hóa đơn HTC '{S(exist, "HTCInvoiceCode")}'.");
            }
            if (HtcInvoiceImportRules.Std(car.TypeCB) == "Y" && (string.IsNullOrWhiteSpace(car.CabinCONo) || string.IsNullOrWhiteSpace(car.CabinInvoiceNo)))
                throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoiceCreate",
                    $"Xe đóng thùng VIN '{line.VIN}' chưa có số nguồn gốc thùng hoặc số hóa đơn thùng.");
        }
        if (key.RefNo.Length == 0) return "";

        var refCode = refInv is null ? key.RefNo : S(refInv, "HTCInvoiceCode");
        var refVins = (await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx,
                "SELECT VIN FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @r AND IsDeviceRow = 0", ("@r", refCode)))
            .Select(x => HtcInvoiceImportRules.Std(S(x, "VIN"))).ToHashSet();
        var missing = grp.FirstOrDefault(x => !refVins.Contains(x.VIN));
        if (missing is not null)
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_CheckExistVINInInvoiceReplaceAndAdj",
                $"VIN '{missing.VIN}' không nằm trong hóa đơn tham chiếu '{key.RefNo}'.");
        if (key.Source == HtcInvoiceImportRules.Replace)
        {
            var adj = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx, @"
                SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice
                WHERE RefNo = @r AND VatHTCStatus NOT IN ('R','C') AND SourceInvoiceCode NOT IN ('INVOICEREPLACE','INVOICEROOT')", ("@r", refCode));
            if (adj is not null)
                throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_CheckExistInvoiceReplaceOrAdj",
                    $"Hóa đơn '{key.RefNo}' đã có hóa đơn điều chỉnh '{S(adj, "HTCInvoiceCode")}' còn hiệu lực, không thể thay thế.");
        }
        if (refInv is not null && !HtcInvoiceImportRules.IsRefAllowed(key.Source, HtcInvoiceImportRules.Std(S(refInv, "SourceInvoiceCode"))))
            throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_CheckAllSourceInvoiceCode_InvalidCheckAllSourceInvoiceCode",
                $"Hóa đơn tham chiếu '{key.RefNo}' loại '{S(refInv, "SourceInvoiceCode")}' không được dùng cho hóa đơn loại '{key.Source}'.");
        return refCode;
    }

    /// <summary>Ghi dòng thiết bị kèm theo xe (:4082-4110).</summary>
    internal static async Task InsertDevicesAsync(AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, string invoiceCode, List<CarVinMaster> cars)
    {
        var vins = cars.Select(x => x.VIN).ToList();
        var deviceCars = await db.DeviceCars.AsNoTracking().Where(x => x.OrgId == orgId && vins.Contains(x.VIN)).ToListAsync();
        if (deviceCars.Count == 0) return;
        var specs = deviceCars.Select(x => x.SpecCode ?? "").Distinct().ToList();
        var prices = await db.DevicePrices.AsNoTracking().Where(x => x.OrgId == orgId && x.Status == "1" && specs.Contains(x.SpecCode)).ToListAsync();
        var typeNames = (await db.DeviceTypes.AsNoTracking().Where(x => x.OrgId == orgId).ToListAsync())
            .GroupBy(x => HtcInvoiceImportRules.Std(x.DeviceTypeCode)).ToDictionary(x => x.Key, x => x.First().DeviceTypeName ?? "");
        foreach (var dev in HtcInvoiceImportRules.PickDevices(cars, deviceCars, prices, typeNames, DateTime.Today))
        {
            var vatTotal = dev.Price.Price * dev.Price.VAT * 0.01m;
            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_VAT_HTCInvoiceDeviceDetail
                (HTCInvoiceCode, VIN, SpecCode, SpecDescription, ActualSpec, ActualSpecDescription,
                 DeviceTypeCode, DeviceCode, DeviceName, DeviceTypeName, EffectiveDate, VAT, Price, VATTotal, PriceVAT)
                VALUES (@code, @vin, @spec, @sd, @spec, @sd, @dtc, @dc, @dn, @dtn, @ed, @vat, @price, @vtot, @pvat)",
                ("@code", invoiceCode), ("@vin", dev.VIN), ("@spec", dev.ActualSpec), ("@sd", dev.Price.SpecDescription ?? ""),
                ("@dtc", dev.DeviceTypeCode), ("@dc", dev.Price.DeviceCode), ("@dn", dev.Price.DeviceName ?? ""), ("@dtn", dev.DeviceTypeName),
                ("@ed", dev.Price.EffectiveDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("@vat", dev.Price.VAT), ("@price", dev.Price.Price), ("@vtot", vatTotal), ("@pvat", dev.Price.Price + vatTotal));
        }
    }

    /// <summary>Hóa đơn thay thế làm hóa đơn tham chiếu chuyển F → C cùng các dòng xe (:4119-4185).</summary>
    internal static async Task CancelReplacedAsync(DbConnection conn, DbTransaction tx, string refCode, string now, string actor)
    {
        await FinanceModuleEndpoints.ExecTxAsync(conn, tx,
            "UPDATE Fin_VAT_HTCInvoice SET VatHTCStatus = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE HTCInvoiceCode = @c",
            ("@now", now), ("@by", actor), ("@c", refCode));
        await FinanceModuleEndpoints.ExecTxAsync(conn, tx,
            "UPDATE Fin_VAT_HTCInvoiceDetail SET HTCStatusDetail = 'C', LogLUDateTime = @now, LogLUBy = @by WHERE HTCInvoiceCode = @c AND HTCStatusDetail = 'F'",
            ("@now", now), ("@by", actor), ("@c", refCode));
    }

    /// <summary>Chặn tổng giá đã xuất vượt đơn giá thực tế, rồi cập nhật Car_Car.TInvoicePrice (:810-1093).</summary>
    internal static async Task UpdateTInvoicePriceAsync(AppDbContext db, DbConnection conn, DbTransaction tx, List<CarVinMaster> cars, string actor)
    {
        foreach (var car in cars)
        {
            var invoiced = await InvoicedLinesAsync(conn, tx, HtcInvoiceImportRules.Std(car.VIN));
            var total = HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: false);
            if (total > car.UnitPriceActual)
                throw new HtcInvoiceImportException("ErrHTC.VAT_HTCInvoice_UpdTInvoicePrice_InvalidTInvoicePrice",
                    $"Tổng giá đã xuất hóa đơn của xe VIN '{car.VIN}' ({total:N0}) vượt đơn giá thực tế ({car.UnitPriceActual:N0}).");
            car.TInvoicePrice = HtcInvoiceImportRules.SumInvoiced(invoiced, finishedOnly: true);
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = actor;
        }
        await db.SaveChangesAsync();
    }

    internal static async Task<List<(decimal Price, string Status, string AdjType)>> InvoicedLinesAsync(DbConnection conn, DbTransaction tx, string vin)
        => (await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, @"
            SELECT d.HTCUnitPrice, d.HTCStatusDetail, h.InvoiceAdjType
            FROM Fin_VAT_HTCInvoiceDetail d INNER JOIN Fin_VAT_HTCInvoice h ON d.HTCInvoiceCode = h.HTCInvoiceCode
            WHERE UPPER(d.VIN) = @v AND d.IsDeviceRow = 0", ("@v", vin)))
            .Select(x => (D(x, "HTCUnitPrice"), S(x, "HTCStatusDetail"), S(x, "InvoiceAdjType"))).ToList();
}
