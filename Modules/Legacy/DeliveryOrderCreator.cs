using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record DeliveryOrderIssue(string Code, string Message, string? Car = null);

/// <summary>
/// Kiểm xe rồi tạo lệnh xuất xe — port `CarDeliveryOrderCreate_New20181119` (2010.HTC `DataWH/Biz.HTC.WH.cs:47793-48482`)
/// và `myCar_CheckCar` (`BizHTC.Car.cs:85`). App gộp `Car_Car` và `Car_VIN` vào <see cref="CarVinMaster"/>:
/// dòng xe trỏ về dòng VIN bằng MappedVin, hoặc chính nó là dòng VIN.
/// </summary>
public static class DeliveryOrderCreator
{
    /// <summary>Lệnh và dòng lệnh ở các trạng thái này vẫn đang giữ xe.</summary>
    private static readonly string[] HoldingStatuses = ["P", "A", "A1", "A2", "F"];

    /// <summary>
    /// Dòng nhận mã xe (CarId) hoặc VIN; VIN giao, mã xe và kho xuất luôn lấy từ hồ sơ xe.
    /// Trả null khi đã lưu lệnh và khóa đổi VIN; có lỗi thì không ghi gì.
    /// </summary>
    public static async Task<DeliveryOrderIssue?> CreateAsync(
        AppDbContext db, DeliveryOrder order, IReadOnlyList<DeliveryOrderCar> lines, DateTime now)
    {
        try
        {
            // Serializable: hai người lập lệnh cùng lúc không xuất trùng một xe.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var (cars, issue) = await CheckAsync(db, order.OrgId, order.DealerCode, lines, now);
            if (issue is not null) return issue;

            db.DeliveryOrders.Add(order);
            await db.SaveChangesAsync();
            foreach (var line in lines) line.DoId = order.Id;
            db.DeliveryOrderCars.AddRange(lines);
            foreach (var car in cars)
            {
                car.FlagAllowChangeVIN = "0";
                car.LogLUDateTime = now;
                car.LogLUBy = order.CreatedBy;
            }
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return null;
        }
        catch (Exception ex) when (IsSerializationConflict(ex))
        {
            db.ChangeTracker.Clear();
            return new("CarDeliveryOrderCreate", "Có người khác vừa lập lệnh xuất xe cùng lúc, vui lòng thử lại.");
        }
    }

    private static async Task<(List<CarVinMaster> Cars, DeliveryOrderIssue? Issue)> CheckAsync(
        AppDbContext db, Guid orgId, string dealerCode, IReadOnlyList<DeliveryOrderCar> lines, DateTime now)
    {
        var cars = new List<CarVinMaster>();
        (List<CarVinMaster>, DeliveryOrderIssue?) Bad(string code, string message, string? car = null) => (cars, new(code, message, car));

        var dealer = Code(dealerCode);
        var master = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dealer);
        if (master is null) return Bad("CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealer}'.");
        // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
        if ((string.IsNullOrWhiteSpace(master.FlagActive) ? master.Status : master.FlagActive) != "1")
            return Bad("CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{dealer}' đã ngừng hoạt động.");
        if (lines.Count == 0) return Bad("CarDeliveryOrderCreate_TableDetailBeBlank", "Lệnh xuất xe chưa có xe nào.");

        var keys = lines.Select(Key).Distinct().ToList();
        var rows = await db.CarVinMasters.Where(c => c.OrgId == orgId
            && ((c.CarId != null && keys.Contains(c.CarId.ToUpper()))
                || (c.MappedVin != null && keys.Contains(c.MappedVin.ToUpper()))
                || keys.Contains(c.VIN.ToUpper()))).ToListAsync();
        var vins = rows.Select(MappedVin).Where(v => v != "").Distinct().ToList();
        var vinRows = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper())).ToListAsync())
            .ToLookup(c => Code(c.VIN));

        var checkedCars = new List<(string CarId, string Vin, CarVinMaster VinRow)>();
        foreach (var line in lines)
        {
            var key = Key(line);
            var car = rows.Where(c => Code(c.CarId) == key || Code(c.MappedVin) == key || Code(c.VIN) == key)
                .OrderByDescending(c => Code(c.CarId) == key).ThenByDescending(c => Code(c.MappedVin) == key).ThenBy(c => c.Id)
                .FirstOrDefault();
            if (car is null) return Bad("CommonAppData_CarCarIdNotFound", $"Xe '{key}' không tồn tại.", key);
            if (cars.Contains(car)) return Bad("CarDeliveryOrderCreate_DuplicateKeyDetail", $"Xe '{key}' bị trùng trong lệnh.", key);

            if (!Allows(car.FlagActive, "1")) return Bad("CommonAppData_CarInvalidFlagActive", $"Xe '{key}' không còn hoạt động.", key);
            if (!Allows(car.DeliveryStatus, "P"))
                return Bad("CommonAppData_CarInvalidDeliveryStatus", $"Xe '{key}' đã được duyệt xuất hoặc đã giao (trạng thái giao {car.DeliveryStatus}).", key);
            if (!Allows(car.FlagAllowChangeVIN, "1"))
                return Bad("CommonAppData_CarInvalidFlagAllowChangeVIN", $"Xe '{key}' đang bị khóa đổi VIN (đã có lệnh xuất xe hoặc bị chặn).", key);
            var vin = MappedVin(car);
            if (vin == "") return Bad("CommonAppData_CarVINFree", $"Xe '{key}' chưa ghép VIN.", key);
            if (Code(car.DealerCode) != dealer) return Bad("CommonAppData_CarDealerAccessDeny", $"Xe '{key}' không thuộc đại lý '{dealer}'.", key);

            var vinRow = vinRows[vin].FirstOrDefault();
            if (vinRow is null) return Bad("CommonAppData_CarVINNotFound", $"VIN {vin} không tồn tại.", key);
            if (string.IsNullOrWhiteSpace(vinRow.StorageCodeCurrent))
                return Bad("CarDeliveryOrderCreate_DetailStorageCodeCurrentBeBlank", $"VIN {vin} chưa có kho hiện tại.", key);
            // Nguồn kiểm lại CQStartDate của xe CKD sau khi lưu; điều kiện ở đây đã bao trùm.
            if (vinRow.CQStartDate is not { } cqStart || cqStart > now.Date)
                return Bad("CarDeliveryOrderCreate_InvalidDetailCQStartDate", $"VIN {vin} chưa kiểm tra chất lượng (ngày bắt đầu CQ trống hoặc sau hôm nay).", key);

            line.Vin = vin;
            line.DeliveryVIN = vin;
            line.CarId = Code(car.CarId) is { Length: > 0 } id ? id : vin;
            line.StorageCode = Code(vinRow.StorageCodeCurrent);
            line.ModelCode ??= car.ModelCode;
            line.ColorCode ??= car.ColorCode;
            cars.Add(car);
            checkedCars.Add((line.CarId, vin, vinRow));
        }

        var carIds = checkedCars.Select(c => c.CarId).ToList();
        vins = checkedCars.Select(c => c.Vin).ToList();
        // Dòng lệnh cũ của app chưa có CarId thì nhận xe theo VIN.
        static bool Same(string? carId, string? vin, (string CarId, string Vin, CarVinMaster VinRow) car) =>
            Code(carId) is { Length: > 0 } id ? id == car.CarId : Code(vin) == car.Vin;

        var deliveries = await db.DeliveryOrderCars.AsNoTracking()
            .Where(d => d.OrgId == orgId && d.ConfirmStatus != "R" && d.ConfirmStatus != "C"
                && ((d.CarId != null && carIds.Contains(d.CarId.ToUpper())) || vins.Contains(d.Vin.ToUpper())))
            .Select(d => new { d.DoId, d.CarId, d.Vin, d.ConfirmStatus, d.DeliveryEndDate }).ToListAsync();
        var openMoves = (await db.StorageRearrangeDetails.AsNoTracking()
                .Where(d => d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.RearrangeEndDate == null
                    && d.RearrangeDtlStatus != "R" && d.RearrangeDtlStatus != "C")
                .Select(d => d.VIN).ToListAsync()).Select(Code).ToHashSet();
        var openRetrieves = await db.CarRetrieves.AsNoTracking()
            .Where(r => r.OrgId == orgId && r.RetrieveEndDate == null && r.RetrieveDtlStatus != "R" && r.RetrieveDtlStatus != "C"
                && ((r.CarId != null && carIds.Contains(r.CarId.ToUpper())) || vins.Contains(r.Vin.ToUpper())))
            .Select(r => new { r.CarId, r.Vin }).ToListAsync();
        var boxOrders = (await db.StoRearCBDtls.AsNoTracking()
                .Where(d => d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.RearCBDtlStatus != "R" && d.RearCBDtlStatus != "C")
                .Select(d => new { d.VIN, d.RearCBEndDate }).ToListAsync())
            .ToLookup(d => Code(d.VIN));
        var boxReqs = (await db.StoCBReqDtls.AsNoTracking()
                .Where(d => d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.CBReqDtlStatus != "R" && d.CBReqDtlStatus != "C")
                .Select(d => d.VIN).ToListAsync()).Select(Code).ToHashSet();

        foreach (var car in checkedCars)
        {
            var pending = deliveries.Any(d => Same(d.CarId, d.Vin, car) && d.DeliveryEndDate == null) ? "lệnh xuất xe khác"
                : openMoves.Contains(car.Vin) ? "lệnh điều chuyển kho"
                : openRetrieves.Any(r => Same(r.CarId, r.Vin, car)) ? "lệnh thu hồi"
                : boxOrders[car.Vin].Any(d => d.RearCBEndDate == null) ? "lệnh đóng thùng"
                : boxReqs.Contains(car.Vin) && !boxOrders.Contains(car.Vin) ? "yêu cầu đóng thùng"
                : null;
            if (pending is not null)
                return Bad("CarDeliveryOrder_Create_ExistOther_NotFinshised", $"Xe '{car.CarId}' đang thuộc {pending} chưa kết thúc.", car.CarId);
        }

        // Lệnh cũ đã giao xong mà chưa bị từ chối hoặc hủy thì vẫn giữ xe.
        var doIds = deliveries.Select(d => d.DoId).Distinct().ToList();
        var holders = await db.DeliveryOrders.AsNoTracking()
            .Where(o => o.OrgId == orgId && doIds.Contains(o.Id) && HoldingStatuses.Contains(o.Status))
            .ToDictionaryAsync(o => o.Id, o => o.DoNo);
        foreach (var car in checkedCars)
        {
            var held = deliveries.FirstOrDefault(d => Same(d.CarId, d.Vin, car) && HoldingStatuses.Contains(d.ConfirmStatus) && holders.ContainsKey(d.DoId));
            if (held is not null)
                return Bad("CarDeliveryOrderCreate_CarIdBelongToAnotherDeliveryOrder", $"Xe '{car.CarId}' đã thuộc lệnh xuất xe {holders[held.DoId]}.", car.CarId);
        }

        // Xe CBU phải có ngày nộp thuế và ngày thông quan; nguồn nối quy cách theo ActualSpec nên xe chưa có quy cách thực tế không bị chặn.
        var specCodes = checkedCars.Select(c => Code(c.VinRow.ActualSpec)).Distinct().ToList();
        var cbuSpecs = (await db.CarSpecs.AsNoTracking()
                .Where(s => s.OrgId == orgId && s.AssemblyStatus == "CBU" && specCodes.Contains(s.SpecCode.ToUpper()))
                .Select(s => s.SpecCode).ToListAsync()).Select(Code).ToHashSet();
        var declarationNos = checkedCars.Select(c => Code(c.VinRow.DeclarationNo)).Distinct().ToList();
        var taxedNos = (await db.CtTkhqs.AsNoTracking()
                .Where(k => k.OrgId == orgId && k.TaxPaymentDate != null && declarationNos.Contains(k.DeclarationNo.ToUpper()))
                .Select(k => k.DeclarationNo).ToListAsync()).Select(Code).ToHashSet();
        // Tờ khai lập trước khi app ghi Car_VIN.DeclarationNo chỉ có liên kết ở CtTkhqVins.
        var taxedVins = (await (from v in db.CtTkhqVins.AsNoTracking()
                                join k in db.CtTkhqs.AsNoTracking() on v.CtTkhqId equals k.Id
                                where v.OrgId == orgId && k.OrgId == orgId && k.TaxPaymentDate != null && vins.Contains(v.Vin.ToUpper())
                                select v.Vin).ToListAsync()).Select(Code).ToHashSet();
        foreach (var car in checkedCars.Where(c => cbuSpecs.Contains(Code(c.VinRow.ActualSpec))))
        {
            var declarationNo = Code(car.VinRow.DeclarationNo);
            var taxed = car.VinRow.TaxPaymentDate != null
                || (declarationNo != "" ? taxedNos.Contains(declarationNo) : taxedVins.Contains(car.Vin));
            if (!taxed || car.VinRow.CustomsClearanceDate == null)
                return Bad("CarDeliveryOrderCreate_TblCarVIN_InvalidTaxPaymentDateorCQEndDateOrCustomsClearanceDate",
                    $"VIN {car.Vin} là xe CBU, chưa có {(taxed ? "ngày thông quan" : "ngày nộp thuế")}.", car.CarId);
        }
        return (cars, null);
    }

    /// <summary>`Car_Car.VIN`: dòng chưa ghép thì cột VIN chỉ là VIN rảnh hoặc mã xe.</summary>
    private static string MappedVin(CarVinMaster c) =>
        Code(c.MappedVin) is { Length: > 0 } mapped ? mapped
        : c.VINFreeStatus == "1" || (c.VINFreeStatus != "0" && Code(c.VIN) == Code(c.CarId)) ? "" : Code(c.VIN);

    /// <summary>Nguồn so bằng `list.Contains(giá trị)` nên cột trống vẫn qua.</summary>
    private static bool Allows(string? value, string expected) => Code(value) is "" || Code(value) == expected;

    private static string Key(DeliveryOrderCar line) => Code(line.CarId) is { Length: > 0 } id ? id : Code(line.Vin);

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();

    // EF bọc lỗi của Postgres trong ngoại lệ khác nên phải dò cả chuỗi InnerException.
    private static bool IsSerializationConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is DbException { SqlState: "40001" }) return true;
        return false;
    }
}
