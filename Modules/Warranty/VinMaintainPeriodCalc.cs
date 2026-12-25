using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Trạng thái kỳ bảo dưỡng hiện tại của một VIN trong kho (`VIN_MaintainPeriod`).</summary>
public sealed record VinMaintainPeriodRow(
    string Vin, string? ModelCode, string? SpecCode, string? StorageCode, DateTime StoreDate,
    int MtnTimes, DateTime MtnLastDate, DateTime MtnNextDate)
{
    public int MtnTimesNext => MtnTimes + 1;

    /// <summary>`datediff(day, MtnNextDate, @dtimeSys)`: dương là đã quá hạn.</summary>
    public int OverDate(DateTime today) => (today.Date - MtnNextDate.Date).Days;
}

/// <summary>
/// Chọn VIN đến hạn bảo dưỡng, suy loại bảo dưỡng và kiểm loại khi import.
/// Nguồn 2010.HTC: BizHTC.StorageFG.cs:2555-2776 và SqlTemplate_VIN_MaintainPeriod (BizHTC.zSqlTemplate.StorageFG.cs:93).
/// App không có bảng `VIN_MaintainPeriod`, nên trạng thái được dựng lại từ xe trong kho + lịch sử `CarMaintenances`.
/// </summary>
public static class VinMaintainPeriodCalc
{
    public const string Permanent = "PERMANENT";
    public const string Stock = "STOCK";
    /// <summary>`TConst.StorageMtnVINFG.Default_QtyDateMtn`.</summary>
    public const int QtyDateMtn = 15;
    /// <summary>`TConst.StorageMtnVINFG.Default_QtyOverDate`: lấy cả xe còn 2 ngày nữa mới đến hạn.</summary>
    public const int QtyOverDate = -2;

    // Giá trị `TConst.RefTypeMtn`, giữ nguyên lỗi chính tả của nguồn.
    private const string RefMtn = "MAINTAINANCE";
    private const string RefMtnExt = "MANTAINNACEEXT";
    private const string RefDeliveryOrder = "DELIVERYORDER";

    private static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static async Task<List<VinMaintainPeriodRow>> LoadPeriodsAsync(AppDbContext db, Guid orgId, List<string>? vins = null)
    {
        var carQ = db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == orgId && v.VIN != "" && v.StoreDate != null
            && (v.FlagActive == null || v.FlagActive == "1")
            // Xe đã giao đại lý bị nguồn xóa khỏi VIN_MaintainPeriod (myVIN_MaintainPeriod_DeleteX).
            && (v.DeliveryStatus == null || v.DeliveryStatus != "F"));
        var histQ = db.CarMaintenances.AsNoTracking().Where(m => m.OrgId == orgId);
        if (vins != null)
        {
            carQ = carQ.Where(v => vins.Contains(v.VIN));
            histQ = histQ.Where(m => vins.Contains(m.Vin));
        }

        var cars = await carQ
            .Select(v => new { v.VIN, v.ModelCode, v.SpecCode, v.StorageCodeCurrent, v.StoreDate })
            .ToListAsync();
        var hist = (await histQ.ToListAsync()).ToLookup(m => m.Vin, StringComparer.OrdinalIgnoreCase);

        return cars.DistinctBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
            .Select(c => BuildPeriod(c.VIN, c.ModelCode, c.SpecCode, c.StorageCodeCurrent, c.StoreDate!.Value, hist[c.VIN]))
            .OfType<VinMaintainPeriodRow>()
            .ToList();
    }

    /// <summary>Trả null khi chứng từ cuối của VIN là lệnh giao xe (VIN đã ra khỏi `VIN_MaintainPeriod`).</summary>
    public static VinMaintainPeriodRow? BuildPeriod(
        string vin, string? modelCode, string? specCode, string? storageCode, DateTime storeDate, IEnumerable<CarMaintenance> history)
    {
        var rows = history.OrderBy(m => m.Id).ToList();
        var lastOut = rows.FindLastIndex(m => Eq(m.MtnType, RefDeliveryOrder));
        if (lastOut >= 0 && lastOut == rows.Count - 1) return null;

        // Xe nhập kho lại được nguồn đếm từ 0, còn app đánh số tiếp nên phải trừ số lần trước khi xuất.
        static int MaxTimes(IEnumerable<CarMaintenance> r) =>
            r.Where(m => Eq(m.MtnType, RefMtn)).Select(m => m.MtnTimes).DefaultIfEmpty(0).Max();
        var current = rows.Skip(lastOut + 1).ToList();
        var times = Math.Max(0, MaxTimes(current) - MaxTimes(rows.Take(lastOut + 1)));

        // Chỉ bảo dưỡng và bảo dưỡng gia hạn dời hạn; chuyển kho giữ nguyên hạn cũ.
        var last = current.LastOrDefault(m => Eq(m.MtnType, RefMtn) || Eq(m.MtnType, RefMtnExt));
        var lastDate = (last?.MtnDate ?? storeDate).Date;
        var nextDate = last?.MtnNextDate?.Date ?? lastDate.AddDays(QtyDateMtn);
        return new VinMaintainPeriodRow(vin, modelCode, specCode, storageCode, storeDate, times, lastDate, nextDate);
    }

    /// <summary>Loại có `MtnTimes` = lần kế tiếp của model; không có thì loại có `MtnTimes` nhỏ nhất của model.</summary>
    public static string? ResolveMtnTp(IEnumerable<MstMaintainType> types, string? modelCode, int mtnTimesNext)
    {
        var ofModel = types.Where(x => Eq(x.ModelCode, modelCode)).OrderBy(x => x.MtnTimes).ThenBy(x => x.MtnTp).ToList();
        return (ofModel.FirstOrDefault(x => x.MtnTimes == mtnTimesNext) ?? ofModel.FirstOrDefault())?.MtnTp;
    }

    public static List<VinMaintainPeriodRow> SelectDue(
        IEnumerable<VinMaintainPeriodRow> periods, IReadOnlyCollection<MstMaintainType> types, string stoFMtnType, int qtyVin, DateTime today)
    {
        var permanent = Eq(stoFMtnType, Permanent);
        return periods
            .Where(p => p.OverDate(today) >= QtyOverDate && (permanent ? IsPermanentDue(p, types) : IsStockDue(p, types)))
            .OrderByDescending(p => p.OverDate(today)).ThenBy(p => p.StoreDate).ThenBy(p => p.Vin, StringComparer.Ordinal)
            .Take(qtyVin)
            .ToList();
    }

    private static bool IsPermanentDue(VinMaintainPeriodRow p, IReadOnlyCollection<MstMaintainType> types) =>
        (string.IsNullOrEmpty(p.StorageCode) || Eq(p.StorageCode, "KNB"))
        && types.Any(x => Eq(x.MtnTp, Permanent) && Eq(x.ModelCode, p.ModelCode))
        && !types.Any(x => Eq(x.MtnTp, Permanent) && Eq(x.ModelCode, p.ModelCode) && x.MtnTimes == p.MtnTimesNext)
        // Nguồn KHÔNG lọc ModelCode ở truy vấn con này; giữ nguyên.
        && !types.Any(x => !Eq(x.MtnTp, Permanent) && x.MtnTimes == p.MtnTimesNext);

    private static bool IsStockDue(VinMaintainPeriodRow p, IReadOnlyCollection<MstMaintainType> types) =>
        types.Any(x => !Eq(x.MtnTp, Permanent) && Eq(x.ModelCode, p.ModelCode) && x.MtnTimes == p.MtnTimesNext);

    /// <summary>PERMANENT chỉ nhận xe có loại PERMANENT; STOCK chỉ nhận xe có loại khác PERMANENT.</summary>
    public static bool IsImportTypeValid(string stoFMtnType, string? mtnTp) =>
        Eq(stoFMtnType, Permanent) ? Eq(mtnTp, Permanent)
        : !Eq(stoFMtnType, Stock) || !Eq(mtnTp, Permanent);
}
