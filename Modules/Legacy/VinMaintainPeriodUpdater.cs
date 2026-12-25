using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Cập nhật kỳ bảo dưỡng của VIN — port `myVIN_MaintainPeriod_UpdMtnExtX` (`BizHTC.StorageFG.cs:1713`),
/// nhánh `RefTypeMtn.MtnExt` của `myVIN_MaintainPeriod_UpdX` (:1037).
/// App không có bảng `VIN_MaintainPeriod` riêng: kỳ hiện tại của VIN suy từ lịch sử <see cref="CarMaintenance"/>,
/// nên thêm một dòng lịch sử cũng chính là cập nhật kỳ.
/// </summary>
public static class VinMaintainPeriodUpdater
{
    public const string RefTypeMtn = "MAINTAINANCE";        // TConst.RefTypeMtn.Mtn
    public const string RefTypeMtnExt = "MANTAINNACEEXT";   // TConst.RefTypeMtn.MtnExt (nguồn viết sai chính tả)
    public const string MtnTpPermanent = "PERMANENT";       // TConst.MtnTypeInput.Permanent
    public const int DefaultQtyDateMtn = 15;                // TConst.StorageMtnVINFG.Default_QtyDateMtn

    /// <summary>Thêm dòng lịch sử khi xe RA bảo dưỡng gia hạn. Không tự lưu: nơi gọi SaveChanges một lần cùng dòng phiếu.
    /// Trả null khi VIN chưa có kỳ bảo dưỡng (`VIN_MaintainPeriod_CheckDB`, :88).</summary>
    public static async Task<CarMaintenance?> AddMtnExtOutAsync(AppDbContext db, Guid orgId, StoFMaintainMain line, DateTime now, string who)
    {
        if (line.MtnExtEndDTime is not DateTime end) throw new ArgumentException("Dòng phiếu chưa có MtnExtEndDTime.", nameof(line));

        var car = await db.CarVinMasters.AsNoTracking().FirstOrDefaultAsync(v => v.OrgId == orgId && v.VIN == line.VIN);
        var hist = db.CarMaintenances.Where(x => x.OrgId == orgId && x.Vin == line.VIN);
        // Nguồn mở kỳ với MtnTimes = 0 lúc xe nhập kho (`myVIN_MaintainPeriod_AddX_New20180405`) ⇒ có StoreDate là đã có kỳ.
        if (car?.StoreDate is null && !await hist.AnyAsync()) return null;

        // Bảo dưỡng gia hạn KHÔNG tăng số lần; chỉ bảo dưỡng định kỳ (Mtn) mới +1.
        var times = await hist.Where(x => x.MtnType == RefTypeMtn).MaxAsync(x => (int?)x.MtnTimes) ?? 0;
        var model = car?.ModelCode ?? line.ModelCode;
        var mtnTp = await db.MstMaintainTypes
            .Where(x => x.OrgId == orgId && x.ModelCode == model && x.MtnTimes == times)
            .OrderBy(x => x.Id).Select(x => x.MtnTp).FirstOrDefaultAsync();

        var row = new CarMaintenance
        {
            OrgId = orgId, Vin = line.VIN,
            StorageCode = car?.StorageCodeCurrent ?? line.StorageCodeCurrent, StoreDate = car?.StoreDate, ModelCode = model,
            MtnType = RefTypeMtnExt, RefNo = line.SfMtnNo, MtnTimes = times, MtnTp = mtnTp ?? MtnTpPermanent,
            MtnDate = end.Date, MtnNextDate = end.Date.AddDays(DefaultQtyDateMtn),
            MtnExtStartDTime = line.MtnExtStartDTime?.Date, MtnExtEndDTime = end.Date,
            UserCode = line.UserCodeMtnExt, Remark = line.MtnExtRemark,
            CreatedAt = now, CreatedBy = who
        };
        db.CarMaintenances.Add(row);
        return row;
    }
}
