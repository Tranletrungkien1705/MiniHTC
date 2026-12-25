using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Kiểm xe rồi tạo hợp đồng đại lý — port `ContractDealerContractCreate_New20181119`
/// (2010.HTC `DataWH/Biz.HTC.WH.cs:28960`) và `myCar_CheckCar` (`BizHTC.Car.cs:85`).
/// </summary>
public static class DealerContractCarGuard
{
    /// <summary>Hợp đồng ở các trạng thái này vẫn đang giữ xe.</summary>
    private static readonly string[] HoldingStatuses = ["P", "A", "A1", "A2", "F"];

    /// <summary>Có lỗi thì không ghi gì. <paramref name="cars"/> là mã xe và đơn giá nơi gọi khai báo;
    /// đơn giá lưu lại luôn lấy từ xe, tổng khai báo phải khớp tổng đó.</summary>
    public static async Task<(DealerContract? Row, string? Code, string? Error)> CreateAsync(
        AppDbContext db, Guid orgId, string contractNo, string? contractNoUser, string dealerCode, DateTime? contractDate,
        IReadOnlyList<(string CarId, decimal UnitPrice)> cars)
    {
        try
        {
            // Serializable: hai người lập hợp đồng cùng lúc không giữ trùng một xe.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var declaredTotal = cars.Sum(c => c.UnitPrice);
            if (declaredTotal <= 0)
                return (null, "ErrHTC.ContractDealerContractCreate_InvalidTotalAmount", "Tổng tiền hợp đồng phải lớn hơn 0.");

            var dealer = Code(dealerCode);
            var master = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dealer);
            if (master is null)
                return (null, "ErrHTC.CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealer}'.");
            // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
            if ((string.IsNullOrWhiteSpace(master.FlagActive) ? master.Status : master.FlagActive) != "1")
                return (null, "ErrHTC.CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{dealer}' đã ngừng hoạt động.");

            // Dữ liệu cũ của app dùng VIN làm mã xe; ưu tiên dòng khớp CarId.
            var inputs = cars.Select(c => Code(c.CarId)).ToList();
            var candidates = await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId
                && ((c.CarId != null && inputs.Contains(c.CarId.ToUpper())) || inputs.Contains(c.VIN.ToUpper()))).ToListAsync();

            var lines = new List<(string CarId, decimal UnitPrice)>();
            var heldCodes = new List<string>();
            foreach (var input in inputs)
            {
                var car = candidates.Where(c => Code(c.CarId) == input || Code(c.VIN) == input)
                    .OrderByDescending(c => Code(c.CarId) == input).ThenBy(c => c.Id).FirstOrDefault();
                if (car is null)
                    return (null, "ErrHTC.CommonAppData_CarCarIdNotFound", $"Xe '{input}' không tồn tại.");
                if ((car.FlagActive ?? "1") != "1")
                    return (null, "ErrHTC.CommonAppData_CarInvalidFlagActive", $"Xe '{input}' không còn hoạt động.");
                if (Code(car.DealerCode) != dealer)
                    return (null, "ErrHTC.CommonAppData_CarDealerAccessDeny", $"Xe '{input}' không thuộc đại lý '{dealer}'.");
                if (car.UnitPriceActual is not { } price)
                    return (null, "ErrHTC.ContractDealerContractCreate", $"Xe '{input}' chưa có đơn giá thực tế.");

                var vin = Code(car.VIN);
                var carId = Code(car.CarId) is { Length: > 0 } id ? id : vin;
                if (lines.Any(l => l.CarId == carId))
                    return (null, "ErrHTC.ContractDealerContractCreate_DuplicateKeyDetail", $"Xe {carId} bị trùng!");
                lines.Add((carId, price));
                heldCodes.Add(carId);
                if (vin.Length > 0) heldCodes.Add(vin);
            }

            var total = lines.Sum(l => l.UnitPrice);
            if (total != declaredTotal)
                return (null, "ErrHTC.ContractDealerContractCreate_CheckSumAmountFailed",
                    $"Tổng tiền khai báo {declaredTotal:#,##0.##} khác tổng đơn giá thực tế {total:#,##0.##} ("
                    + string.Join("; ", lines.Select(l => $"{l.CarId}: {l.UnitPrice:#,##0.##}")) + ").");

            var held = await (from d in db.DealerContractDetails.Where(x => x.OrgId == orgId && heldCodes.Contains(x.CarId.ToUpper()))
                              join h in db.DealerContracts.Where(x => x.OrgId == orgId && HoldingStatuses.Contains(x.Status))
                                  on d.DealerContractId equals h.Id
                              select new { d.CarId, h.DealerContractNo, h.Status }).FirstOrDefaultAsync();
            if (held is not null)
                return (null, "ErrHTC.ContractDealerContractCreate_CarIdBelongToAnotherDealerContract",
                    $"Xe '{held.CarId}' đã thuộc hợp đồng '{held.DealerContractNo}' (trạng thái {held.Status}).");

            var row = new DealerContract
            {
                OrgId = orgId, DealerContractNo = contractNo, DealerContractNoUser = contractNoUser, DealerCode = dealer,
                ContractDate = contractDate, TotalAmount = total, Status = "P",
            };
            db.DealerContracts.Add(row);
            await db.SaveChangesAsync();
            // Nguồn khoá dòng bằng SỐ hợp đồng và có trạng thái DÒNG riêng, đặt "P" khi tạo.
            db.DealerContractDetails.AddRange(lines.Select(l => new DealerContractDetail
            {
                OrgId = orgId, DealerContractId = row.Id, DealerContractNo = contractNo, ContractDetailStatus = "P",
                CarId = l.CarId, UnitPrice = l.UnitPrice,
            }));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (row, null, null);
        }
        catch (Exception ex) when (IsSerializationConflict(ex))
        {
            db.ChangeTracker.Clear();
            return (null, "ErrHTC.ContractDealerContractCreate", "Có người khác vừa lập hợp đồng cùng lúc, vui lòng thử lại.");
        }
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();

    // EF bọc lỗi của Postgres trong ngoại lệ khác nên phải dò cả chuỗi InnerException.
    private static bool IsSerializationConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is DbException { SqlState: "40001" }) return true;
        return false;
    }
}
