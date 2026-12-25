using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Kiểm danh mục trước khi ghi giá xe — port `FrmCarPrice.btnImpExecl_Click` (`FrmCarPrice.cs:164-198`):
/// spec rồi tới màu phải đang hiệu lực và thuộc đúng model; để trống cũng bị chặn.
/// KHÔNG kiểm "một spec chỉ một giá": khối SpecialRecheck của nguồn đã bị comment (`Biz.HTC.WH.cs:270-304`);
/// bật lại sẽ chặn cả giá khác màu, khác ngày hiệu lực, khác loại đơn của cùng spec.
/// </summary>
public static class CarPriceMasterGuard
{
    /// <summary>Trả null khi hợp lệ. Các mã phải được Trim + viết hoa trước khi gọi.</summary>
    public static async Task<(string Error, string Message)?> CheckAsync(AppDbContext db, Guid orgId, string model, string spec, string color)
    {
        if (!await db.CarSpecs.AnyAsync(s => s.OrgId == orgId && s.ModelCode == model && s.SpecCode == spec && s.FlagActive == "1"))
            return ("ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", $"Mã spec '{spec}' của Mã model '{model}' không hợp lệ!");
        if (!await db.MstCarColors.AnyAsync(c => c.OrgId == orgId && c.ModelCode == model && c.ColorCode == color && c.FlagActive == "1"))
            return ("ErrHTC.CommonAppData_MstModelNotMatchWithColor", $"Mã màu '{color}' của Mã model '{model}' không hợp lệ!");
        return null;
    }
}
