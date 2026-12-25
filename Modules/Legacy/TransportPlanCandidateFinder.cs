using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;

namespace MiniHTC.Modules.Legacy;

/// <summary>Một dòng VIN được phép lên kế hoạch vận tải (bảng `Car_VIN_Rearr` của nguồn).</summary>
public sealed record TransportPlanCandidate(
    string Vin, string? SpecCode, string? ModelCode, string? ColorCode, string? EngineNo,
    string? StorageCodeInit, string? StorageCodeCurrent, DateTime? StoreDate, DateTime? CQStartDate, DateTime? CQEndDate,
    string? ActualSpec, string? SerialNo, string? CarId, string? DealerCode, string? DeliveryStatus, string? FlagActive,
    string? ModelName, string? DealerName, string FlagRetrieve, string? WorkOrderNo, string? RefNo, string? LCTemp,
    DateTime ShippingDateStart, DateTime? ShippingDateEnd, DateTime ShippingDateEndExpected);

public sealed record TransportPlanPrepareDto(List<string>? Vins, string? IsNotUse = null);

/// <summary>
/// Chọn VIN khả chuyển và sinh mã FVIN — port `CarVINRearrGet_New20181115` (`BizHTC.Car.cs:4490`)
/// và nút "Lên kế hoạch vận tải" của `FrmListPlanTransport.cs:234`.
/// App gộp `Car_VIN` + `Car_Car` vào <see cref="CarVinMaster"/>: chứng từ khớp theo CarId, thiếu CarId thì khớp theo VIN.
/// </summary>
public static class TransportPlanCandidateFinder
{
    public const string SeqTableName = "Seq_Car";  // SequenceTypeDMS.FVIN dùng chung bộ đếm với mã xe
    public const string RetrieveDealerCode = "HTC";
    private static readonly DateTime ReleaseDate = new(2013, 12, 28); // nguồn ghi cứng ngày release YCVT

    private sealed record DeliveryRow(string? DoNo, string? CarId, string VinKey, DateTime? OutDate, DateTime? EndDate, string Status);
    private sealed record RetrieveRow(string? OrderNo, string? DoNo, string? CarId, string VinKey, DateTime? OutDate, DateTime? EndDate, string Status);
    private sealed record RearrangeRow(string OrderNo, string VinKey, DateTime? OutDate, DateTime? EndDate, string Status);
    private sealed record TranspReqRow(string? RefOrdNo, string? CarId, string VinKey);

    /// <param name="isNotUse">Ô "Bỏ đi các KH pending": bỏ VIN mà mọi kế hoạch hiện có đều đang "P".</param>
    public static async Task<List<TransportPlanCandidate>> FindAsync(AppDbContext db, Guid orgId, bool isNotUse)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;

        var packings = await db.PackingLists.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync();
        var plByNo = packings.GroupBy(p => p.PLNo, cmp).ToDictionary(g => g.Key, g => g.First(), cmp);
        var plById = packings.ToDictionary(p => p.Id);
        // Màn tạo packing list của app chỉ ghi dòng PackingListVin, chưa ghi ngược CarVinMaster.PackingListNo.
        var plByVin = (await db.PackingListVins.AsNoTracking().Where(v => v.OrgId == orgId).OrderByDescending(v => v.Id)
                .Select(v => new { v.Vin, v.PLId }).ToListAsync())
            .Where(v => plById.ContainsKey(v.PLId))
            .GroupBy(v => v.Vin, cmp).ToDictionary(g => g.Key, g => plById[g.First().PLId], cmp);

        var cars = await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && c.VIN != "")
            .Select(c => new
            {
                c.VIN, c.MappedVin, c.PackingListNo, c.SpecCode, c.ModelCode, c.ColorCode, c.EngineNo, c.StorageCodeInit, c.StorageCodeCurrent,
                c.StoreDate, c.CQStartDate, c.CQEndDate, c.ActualSpec, c.SerialNo, c.CarId, c.DealerCode, c.DeliveryStatus, c.FlagActive, c.WorkOrderNo
            }).ToListAsync();
        // Xe đặt hàng đã ghép VIN là dòng khác, trỏ về VIN bằng MappedVin (= `Car_Car.VIN`).
        var orderCars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && c.MappedVin != null && c.MappedVin != "")
                .Select(c => new { MappedVin = c.MappedVin!, c.CarId, c.DealerCode, c.DeliveryStatus, c.FlagActive }).ToListAsync())
            .GroupBy(c => c.MappedVin, cmp).ToDictionary(g => g.Key, g => g.First(), cmp);

        var deliveries = await (from d in db.DeliveryOrderCars.AsNoTracking().Where(x => x.OrgId == orgId)
                                join h in db.DeliveryOrders.AsNoTracking().Where(x => x.OrgId == orgId) on d.DoId equals h.Id
                                select new DeliveryRow(h.DoNo, d.CarId, d.DeliveryVIN == null || d.DeliveryVIN == "" ? d.Vin : d.DeliveryVIN,
                                    d.DeliveryOutDate, d.DeliveryEndDate, d.ConfirmStatus)).ToListAsync();
        var retrieves = await db.CarRetrieves.AsNoTracking().Where(r => r.OrgId == orgId)
            .Select(r => new RetrieveRow(r.RetrieveOrderNo, r.DeliveryOrderNo, r.CarId, r.Vin, r.RetrieveOutDate, r.RetrieveEndDate, r.RetrieveDtlStatus)).ToListAsync();
        var rearranges = await (from d in db.StorageRearrangeDetails.AsNoTracking().Where(x => x.OrgId == orgId)
                                join h in db.StorageRearranges.AsNoTracking().Where(x => x.OrgId == orgId) on d.StorageRearrangeId equals h.Id
                                select new RearrangeRow(h.SCNo, d.VIN, d.RearrangeOutDate, d.RearrangeEndDate, d.RearrangeDtlStatus)).ToListAsync();
        // `Sto_TranspReqDtl` đang nằm ở hai bảng của app; chỉ dòng "A"/"F" mới chặn việc lên kế hoạch lại.
        var requests = await db.RetrieveReqCars.AsNoTracking()
            .Where(x => x.OrgId == orgId && (x.TranspReqDtlStatus == "A" || x.TranspReqDtlStatus == "F"))
            .Select(x => new TranspReqRow(x.RefOrdNo, x.CarId, x.Vin)).ToListAsync();
        requests.AddRange(await db.TransportReqCars.AsNoTracking()
            .Where(x => x.OrgId == orgId && (x.TransportReqDtlStatus == "A" || x.TransportReqDtlStatus == "F"))
            .Select(x => new TranspReqRow(x.DoNo, x.CarId, x.Vin)).ToListAsync());

        var deliveryByVin = deliveries.ToLookup(x => x.VinKey, cmp);
        var deliveryByCar = deliveries.Where(x => HasText(x.CarId)).ToLookup(x => x.CarId!, cmp);
        var retrieveByVin = retrieves.ToLookup(x => x.VinKey, cmp);
        var retrieveByCar = retrieves.Where(x => HasText(x.CarId)).ToLookup(x => x.CarId!, cmp);
        var rearrangeByVin = rearranges.ToLookup(x => x.VinKey, cmp);
        var requestByRef = requests.Where(x => HasText(x.RefOrdNo)).ToLookup(x => x.RefOrdNo!, cmp);

        var pendingOnlyVins = isNotUse
            ? (await db.TransportPlans.AsNoTracking().Where(p => p.OrgId == orgId && p.Vin != null && p.Vin != "")
                    .Select(p => new { Vin = p.Vin!, p.TPStatus }).ToListAsync())
                .GroupBy(p => p.Vin, cmp).Where(g => g.All(p => p.TPStatus == "P")).Select(g => g.Key).ToHashSet(cmp)
            : new HashSet<string>(cmp);

        var modelNames = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == orgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
            .GroupBy(m => m.ModelCode, cmp).ToDictionary(g => g.Key, g => g.First().ModelName, cmp);
        var dealerByCode = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
            .GroupBy(d => d.DealerCode, cmp).ToDictionary(g => g.Key, g => g.First().DealerName, cmp);
        var contracts = (await db.CtContractOverseas.AsNoTracking().Where(c => c.OrgId == orgId).Select(c => c.ContractNo).ToListAsync()).ToHashSet(cmp);
        var contractByLc = (await db.CtLcs.AsNoTracking().Where(l => l.OrgId == orgId).Select(l => new { l.LCNo, l.ContractNo }).ToListAsync())
            .Where(l => contracts.Contains(l.ContractNo))
            .GroupBy(l => l.LCNo, cmp).ToDictionary(g => g.Key, g => g.First().ContractNo, cmp);
        var piByWorkOrder = (await db.OrdPerformanceInvoiceDetails.AsNoTracking().Where(d => d.OrgId == orgId && d.WorkOrderNo != null && d.WorkOrderNo != "").ToListAsync())
            .ToLookup(d => d.WorkOrderNo!, cmp);

        var result = new List<TransportPlanCandidate>();
        foreach (var cv in cars.GroupBy(c => c.VIN, cmp).Select(g => g.First()).OrderBy(c => c.VIN, StringComparer.Ordinal))
        {
            PackingList? pl;
            if (HasText(cv.PackingListNo)) plByNo.TryGetValue(cv.PackingListNo!, out pl);
            else plByVin.TryGetValue(cv.VIN, out pl);
            if (pl is null || pl.ShippingDateStart < ReleaseDate || pl.ShippingDateEnd < ReleaseDate || cv.CQStartDate < ReleaseDate) continue;
            if (pendingOnlyVins.Contains(cv.VIN)) continue;

            orderCars.TryGetValue(cv.VIN, out var order);
            var carId = order is null ? cv.CarId : order.CarId;
            var dealerCode = order is null ? cv.DealerCode : order.DealerCode;

            var flags = GetRetrieveFlags(cv.VIN, carId, HasText(cv.StorageCodeCurrent),
                OfCar(deliveryByVin, deliveryByCar, cv.VIN, carId, x => x.CarId),
                OfCar(retrieveByVin, retrieveByCar, cv.VIN, carId, x => x.CarId),
                rearrangeByVin[cv.VIN].ToList(), requestByRef);
            if (flags.Count == 0) continue;

            // LCTemp/RefNo lấy từ dòng PI khớp đủ năm khoá; nhiều dòng PI khớp thì nguồn trả nhiều dòng.
            var contractNo = contractByLc.GetValueOrDefault(pl.LcNo);
            var pis = HasText(cv.WorkOrderNo) && contractNo is not null
                ? piByWorkOrder[cv.WorkOrderNo!].Where(d => Same(d.SpecCode, cv.SpecCode) && Same(d.ModelCode, cv.ModelCode)
                    && Same(d.ColorCode, cv.ColorCode) && Same(d.ContractNo, contractNo)).ToList()
                : new List<OrdPerformanceInvoiceDetail>();

            foreach (var flag in flags)
                foreach (var pi in pis.DefaultIfEmpty())
                    result.Add(new TransportPlanCandidate(
                        cv.VIN, cv.SpecCode, cv.ModelCode, cv.ColorCode, cv.EngineNo, cv.StorageCodeInit, cv.StorageCodeCurrent,
                        cv.StoreDate, cv.CQStartDate, cv.CQEndDate, cv.ActualSpec, cv.SerialNo, carId,
                        flag == "1" ? RetrieveDealerCode : dealerCode, // FrmListPlanTransport.cs:133: xe thu hồi hiện đại lý "HTC"
                        order is null ? cv.DeliveryStatus : order.DeliveryStatus, order is null ? cv.FlagActive : order.FlagActive,
                        cv.ModelCode is null ? null : modelNames.GetValueOrDefault(cv.ModelCode),
                        dealerCode is null ? null : dealerByCode.GetValueOrDefault(dealerCode),
                        flag, cv.WorkOrderNo, pi?.RefNo, pi?.LCTemp, pl.ShippingDateStart, pl.ShippingDateEnd, pl.ShippingDateEndExpected));
        }
        return result;
    }

    /// <summary>
    /// Dựng dòng kế hoạch cho các VIN đã chọn, mỗi dòng một mã
    /// `yyMM + "FVIN" + 5 số + "_" + LCTemp + "_" + ModelCode + "_" + ColorCode`.
    /// Chưa ghi kế hoạch: như nguồn, người dùng nhập ExpectedDate rồi lưu qua `/api/sales/transp-plans/import`.
    /// </summary>
    public static async Task<(string? Error, List<SalesImportTranspPlanRowDto> Rows)> PrepareAsync(
        AppDbContext db, Guid orgId, IEnumerable<string>? vins, bool isNotUse, DateTime now)
    {
        var rows = new List<SalesImportTranspPlanRowDto>();
        var picked = (vins ?? Enumerable.Empty<string>()).Where(HasText).Select(v => v.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (picked.Count == 0) return ("Hãy chọn xe.", rows);

        var candidates = (await FindAsync(db, orgId, isNotUse)).Where(c => picked.Contains(c.Vin)).ToList();
        picked.ExceptWith(candidates.Select(c => c.Vin));
        if (picked.Count > 0) return ($"VIN không được phép lên kế hoạch vận tải: {string.Join(", ", picked)}.", rows);

        var seq = await TakeSequenceAsync(db, orgId, candidates.Count);
        foreach (var c in candidates)
        {
            var fvin = $"{now:yyMM}FVIN{seq++ % 100000:00000}_{c.LCTemp}_{c.ModelCode}_{c.ColorCode}";
            rows.Add(new SalesImportTranspPlanRowDto(fvin, c.Vin, "1", c.ModelCode, c.SpecCode, c.ActualSpec, c.ColorCode,
                c.StorageCodeCurrent, c.DealerCode, c.CQStartDate, null, c.RefNo, c.CarId, c.LCTemp));
        }
        return (null, rows);
    }

    /// <summary>Lấy liền <paramref name="count"/> số, trả về số đầu. UPDATE khoá dòng nên hai người bấm cùng lúc không trùng mã.</summary>
    private static async Task<long> TakeSequenceAsync(AppDbContext db, Guid orgId, int count)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var counter = db.SeqCounters.Where(x => x.OrgId == orgId && x.SeqTableName == SeqTableName);
        if (await counter.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastValue, x => x.LastValue + count)) == 0)
        {
            db.SeqCounters.Add(new SeqCounter { OrgId = orgId, SeqTableName = SeqTableName, LastValue = count });
            await db.SaveChangesAsync();
        }
        var last = await counter.AsNoTracking().OrderBy(x => x.Id).Select(x => x.LastValue).FirstAsync();
        await tx.CommitAsync();
        return last - count + 1;
    }

    /// <summary>Sáu nhánh UNION của nguồn. Rỗng = không được lên kế hoạch; một VIN có thể có cả "0" lẫn "1".</summary>
    private static SortedSet<string> GetRetrieveFlags(string vin, string? carId, bool inStorage,
        List<DeliveryRow> deliveries, List<RetrieveRow> retrieves, List<RearrangeRow> rearranges, ILookup<string, TranspReqRow> requestByRef)
    {
        var flags = new SortedSet<string>(StringComparer.Ordinal);
        bool OfThisCar(TranspReqRow r) => HasText(carId) && HasText(r.CarId) ? Same(r.CarId, carId) : Same(r.VinKey, vin);
        bool Requested(string? refNo, Func<TranspReqRow, bool> match) => HasText(refNo) && requestByRef[refNo!].Any(match);

        // 1. Chưa phát sinh lệnh nào, kể cả lệnh đã huỷ (nguồn không lọc trạng thái).
        if (deliveries.Count == 0 && rearranges.Count == 0 && retrieves.Count == 0) flags.Add("0");

        // 2. Lệnh thu hồi đã duyệt, chưa xuất kho, chưa có YCVT "A"/"F".
        var openRetrieves = retrieves.Where(r => r.OutDate is null && r.EndDate is null && r.Status is ("A" or "F")).ToList();
        if (openRetrieves.Count > 0 && !openRetrieves.Any(r => Requested(r.OrderNo, OfThisCar))) flags.Add("1");

        // 3. Lệnh xuất xe chưa kết thúc, chưa có YCVT "A"/"F".
        var openDeliveries = deliveries.Where(d => Same(d.VinKey, vin) && d.OutDate is null && d.EndDate is null && d.Status is not ("R" or "C")).ToList();
        var deliveryRequested = openDeliveries.Any(d => Requested(d.DoNo, r => Same(r.VinKey, vin) && OfThisCar(r)));
        if (openDeliveries.Count > 0 && !deliveryRequested) flags.Add("0");

        // 4. Lệnh điều chuyển chưa kết thúc, chưa có YCVT "A"/"F" (nguồn không lọc trạng thái lệnh).
        var openRearranges = rearranges.Where(r => r.OutDate is null && r.EndDate is null).ToList();
        var rearrangeRequested = openRearranges.Any(r => Requested(r.OrderNo, x => Same(x.VinKey, vin)));
        if (openRearranges.Count > 0 && !rearrangeRequested) flags.Add("0");

        // 5. Điều chuyển đã xong, sau lần xuất xe đã xong/đã huỷ gần nhất ⇒ điều chuyển tiếp được.
        if (!rearrangeRequested)
        {
            var doneRearranges = rearranges.Where(r => r.EndDate is not null && r.Status is ("F" or "A2")).ToList();
            var movable = deliveries.Count == 0
                ? doneRearranges.Count > 0
                : deliveries.Any(d => d.EndDate is not null && d.Status is ("F" or "C")
                    && RetrieveDoneOrNone(retrieves.Where(r => Same(r.DoNo, d.DoNo)).ToList())
                    && doneRearranges.Any(r => r.EndDate > d.EndDate || (r.EndDate == d.EndDate && inStorage)));
            if (movable) flags.Add("0");
        }

        // 5.1. Thu hồi đã xong của lệnh xuất đã huỷ, và thu hồi sau lần điều chuyển (nếu có).
        // Điều kiện `cdod2` của nguồn luôn đúng (vế ON tự mâu thuẫn với INNER JOIN) nên không có tác dụng lọc.
        if (!deliveryRequested && retrieves.Any(r => IsRetrieveDone(r)
                && deliveries.Any(d => Same(d.DoNo, r.DoNo) && d.EndDate is not null && d.Status == "C")
                && (rearranges.Count == 0 || rearranges.Any(x => r.EndDate > x.EndDate))))
            flags.Add("0");

        return flags;
    }

    private static bool IsRetrieveDone(RetrieveRow r) => r.EndDate is not null && r.Status is ("F" or "A");
    private static bool RetrieveDoneOrNone(List<RetrieveRow> rows) => rows.Count == 0 || rows.Any(IsRetrieveDone);

    private static List<T> OfCar<T>(ILookup<string, T> byVin, ILookup<string, T> byCar, string vin, string? carId, Func<T, string?> carOf) =>
        HasText(carId) ? byCar[carId!].Concat(byVin[vin].Where(x => !HasText(carOf(x)))).ToList() : byVin[vin].ToList();

    private static bool HasText(string? s) => !string.IsNullOrWhiteSpace(s);
    private static bool Same(string? a, string? b) => HasText(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
