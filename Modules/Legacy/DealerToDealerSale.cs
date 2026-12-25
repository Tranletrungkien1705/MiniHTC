using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Lý do không cho đại lý bán xe cho đại lý khác: mã lỗi nguồn và thông báo cho người dùng.</summary>
public sealed record DealerToDealerError(string Code, string Message);

/// <summary>Xe đủ điều kiện bán ngang. <see cref="Held"/> là dòng giao dịch bên bán đã mua xe vào,
/// null khi app không có giao dịch khởi tạo HTC → đại lý của xe.</summary>
public sealed record DealerToDealerCar(CarVinMaster Car, string CarId, DealerDealDetail? Held, string? PreviousDealNo, IReadOnlyList<DealerDealDetail> Past);

/// <summary>
/// Đại lý bán xe cho đại lý — port `DealerSalesDealCreate_SellToDealer_New20230306` (2010.HTC `DataWH/Biz.HTC.WH.cs:90614`),
/// `myDealerSales_CheckCarOfDealer` (`BizHTC.DealerSales.cs:410`) và `myDLS_Deal_PostUpdWhenCreate_New20190401` (`Biz.HTC.WH.cs:89275`).
/// Không hàm nào tự lưu: nơi gọi SaveChanges trong transaction của mình.
/// </summary>
public static class DealerToDealerSale
{
    public const string HtcPublicDealerCode = "HTC.PUBLIC";

    /// <summary>Kiểm trước khi tạo giao dịch. VIN không có trong danh mục xe thì bỏ qua, nơi gọi tự báo lỗi.</summary>
    public static async Task<(DealerToDealerError? Error, Dictionary<string, DealerToDealerCar> Cars)> CheckAsync(
        AppDbContext db, Guid orgId, string? sellerCode, string? buyerCode, DateTime dealDate, IReadOnlyCollection<string> vins, DateTime now)
    {
        var cars = new Dictionary<string, DealerToDealerCar>();
        (DealerToDealerError?, Dictionary<string, DealerToDealerCar>) Bad(string code, string message) => (new("ErrHTC." + code, message), cars);

        if (dealDate.Date > now.Date || dealDate < new DateTime(1900, 1, 1))
            return Bad("DealerSalesDealCreate_SellToDealer_InvalidDealDate", $"Ngày giao dịch {dealDate:dd/MM/yyyy} không hợp lệ: không được sau ngày hôm nay.");

        var seller = Norm(sellerCode);
        var buyer = Norm(buyerCode);
        var dealer = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == seller);
        if (dealer is null)
            return Bad("CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý bán '{seller}'.");
        // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
        if ((string.IsNullOrWhiteSpace(dealer.FlagActive) ? dealer.Status : dealer.FlagActive) != "1")
            return Bad("CommonAppData_MstDealerInvalidFlagActive", $"Đại lý bán '{seller}' đã ngừng hoạt động.");

        if (!await db.DealerCustomers.AnyAsync(c => c.OrgId == orgId && c.CustomerCode.ToUpper() == buyer && c.DealerCode.ToUpper() == HtcPublicDealerCode))
            return Bad("DealerSalesDealCreate_SellToDealer_CustomerNotFound", $"Đại lý mua '{buyer}' chưa được khai báo là khách hàng của {HtcPublicDealerCode}.");

        var pastBuyers = new Dictionary<string, HashSet<string>>();
        foreach (var vin in vins.Select(Norm).Distinct())
        {
            var car = await db.CarVinMasters.Where(c => c.OrgId == orgId && c.VIN.ToUpper() == vin).OrderBy(c => c.Id).FirstOrDefaultAsync();
            if (car is null) continue;

            // Dòng giao dịch của app có nơi ghi mã xe, có nơi ghi VIN vào CarId.
            var carId = Norm(car.CarId) is { Length: > 0 } id ? id : vin;
            var past = await (from x in db.DealerDealDetails
                              join d in db.DealerDeals on x.DealId equals d.Id
                              where x.OrgId == orgId && d.OrgId == orgId
                                  && (x.CarId.ToUpper() == carId || x.CarId.ToUpper() == vin || (x.VIN != null && x.VIN.ToUpper() == vin))
                              select new { Detail = x, Deal = d }).ToListAsync();
            var held = past.Where(p => Norm(p.Deal.DealerCodeBuyer) == seller)
                .OrderByDescending(p => p.Deal.DealNo, StringComparer.Ordinal).FirstOrDefault();

            // Nguồn luôn có giao dịch khởi tạo HTC → đại lý đặt hàng; app chỉ sinh nó ở luồng duyệt tự động,
            // xe thiếu giao dịch đó thì đại lý đặt hàng lấy từ danh mục xe.
            var initBuyer = past.Any(p => p.Deal.FlagInitDeal == "1") ? "" : Norm(car.DealerCode);
            if (held is null && initBuyer != seller)
                return Bad("CmApp_DealerSales_CarIdNotFound", $"Xe {vin} không thuộc đại lý bán '{seller}'.");
            if (!string.IsNullOrEmpty(car.FlagActive) && car.FlagActive != "1")
                return Bad("CmApp_DealerSales_CarInvalidFlagActive", $"Xe {vin} không còn hoạt động.");
            if (held is null ? past.Count > 0 : held.Detail.FlagCurrent != "1")
                return Bad("CmApp_DealerSales_CarInvalidFlagCurrent", $"Xe {vin} đã được đại lý '{seller}' bán đi trước đó.");

            pastBuyers[vin] = past.Select(p => Norm(p.Deal.DealerCodeBuyer)).Append(initBuyer).ToHashSet();
            cars[vin] = new(car, held?.Detail.CarId ?? carId, held?.Detail, held?.Deal.DealNo, past.Select(p => p.Detail).ToList());
        }

        // Post Check CycleDeal: xe từng bán cho chính đại lý mua này.
        var cycle = pastBuyers.FirstOrDefault(p => p.Value.Contains(buyer)).Key;
        if (cycle is not null)
            return Bad("DealerSalesDealCreate_SellToDealer_SellCycle", $"Xe {cycle} đã từng được bán cho đại lý '{buyer}', không được bán quay vòng.");
        return (null, cars);
    }

    /// <summary>Chuyển xe khỏi các giao dịch cũ, trả số giao dịch trước để ghi vào `DealNoPrevious` của dòng mới.</summary>
    public static string? HandOver(DealerToDealerCar car)
    {
        car.Car.SellStatus = "A";
        foreach (var d in car.Past) d.FlagCurrent = "0";
        return car.PreviousDealNo;
    }

    /// <summary>Trả lại những gì <see cref="HandOver"/> đã đổi khi xóa giao dịch bán ngang (`DealerSalesDealDelete_New20210412`).</summary>
    public static async Task RevertAsync(AppDbContext db, Guid orgId, DealerDeal deal, IReadOnlyCollection<DealerDealDetail> details)
    {
        if (string.IsNullOrWhiteSpace(deal.DealerCodeBuyer)) return;
        foreach (var d in details)
        {
            var vin = Norm(d.VIN);
            var carId = Norm(d.CarId);
            foreach (var car in await db.CarVinMasters.Where(c => c.OrgId == orgId
                && ((vin != "" && c.VIN.ToUpper() == vin) || (c.CarId != null && c.CarId.ToUpper() == carId))).ToListAsync())
                car.SellStatus = "P";

            if (d.FlagCurrent != "1" || string.IsNullOrEmpty(d.DealNoPrevious)) continue;
            var previous = await (from x in db.DealerDealDetails
                                  join p in db.DealerDeals on x.DealId equals p.Id
                                  where x.OrgId == orgId && p.OrgId == orgId && p.DealNo == d.DealNoPrevious && x.CarId.ToUpper() == carId
                                  select x).ToListAsync();
            foreach (var x in previous) x.FlagCurrent = "1";
        }

        if (string.IsNullOrEmpty(deal.DlrContractNo)) return;
        foreach (var c in await db.DlrContracts.Where(c => c.OrgId == orgId && c.DlrContractNo == deal.DlrContractNo).ToListAsync())
            c.FlagDealFinish = "0";
        var ctrCarIds = details.Where(d => d.CtrCarId != null).Select(d => d.CtrCarId!).ToList();
        foreach (var c in await db.DlrContractCars.Where(c => c.OrgId == orgId && c.DlrContractNo == deal.DlrContractNo && ctrCarIds.Contains(c.CtrCarId)).ToListAsync())
            c.FlagDelivery = "0";
    }

    /// <summary>Hai người bán cùng một xe cùng lúc: transaction Serializable chặn người sau, đổi lỗi đó thành 409.</summary>
    public static async ValueTask<object?> ConflictFilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (Exception ex) when (IsSerializationConflict(ex))
        {
            return Results.Conflict(new { error = "Có người khác vừa lập giao dịch cùng lúc, vui lòng thử lại.", code = "ErrHTC.DealerSalesDealCreate_SellToDealer" });
        }
    }

    private static bool IsSerializationConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is DbException { SqlState: "40001" }) return true;
        return false;
    }

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
