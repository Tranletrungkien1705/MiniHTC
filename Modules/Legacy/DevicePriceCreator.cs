using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Thêm giá thiết bị theo spec: port kiểm dữ liệu của `FrmMst_DevicePrice_Spec.btnImpExecl_Click` (FrmMst_DevicePrice_Spec.cs:252-379)
/// và `Mst_DevicePrice_Spec_CreateMulti` (`DataWH/Biz.HTC.WH.cs:198953`). Nguồn chỉ thêm mới, trùng khóa thì báo lỗi.
/// </summary>
public static class DevicePriceCreator
{
    private const string Prefix = "ErrHTC.Mst_DevicePrice_Spec_CreateMulti_";

    /// <summary>Có lỗi thì không ghi gì và Row là null.</summary>
    public static async Task<(DevicePrice? Row, string? Code, string? Message)> CreateAsync(AppDbContext db, Guid orgId, DevicePriceDto dto, DateTime now)
    {
        string spec = Norm(dto.SpecCode), type = Norm(dto.DeviceTypeCode), device = Norm(dto.DeviceCode), name = (dto.DeviceName ?? "").Trim();
        if (spec == "") return (null, "ErrHTC.CommonAppData_MstSpecCodeNotFound", "Mã Spec không được trống!");
        if (type == "") return (null, "ErrHTC.CommonAppData_Mst_DeviceType_SpecNotFound", "Mã loại thiết bị không được trống!");
        if (device == "") return (null, Prefix + "InvalidDeviceCode", "Mã thiết bị không được trống!");
        if (name == "") return (null, Prefix + "InvalidDeviceName", "Tên thiết bị xuất hóa đơn không được trống!");
        if (dto.Price is not { } price) return (null, Prefix + "InvalidPrice", "Giá thiết bị không được trống!");
        if (price != decimal.Truncate(price) || price > long.MaxValue) return (null, Prefix + "InvalidPrice", "Giá thiết bị phải là số nguyên!");
        if (price < 0) return (null, Prefix + "InvalidPrice", "Giá thiết bị phải >= 0!");
        if (dto.VAT is not { } vat) return (null, Prefix + "InvalidVAT", "VAT(%) không được trống!");
        if (vat is < 0 or > 100) return (null, Prefix + "InvalidVAT", "VAT(%) phải >= 0 và <= 100!");
        if (dto.EffectiveDate?.Date is not { } date) return (null, Prefix + "InvalidEffectiveDate", "Ngày hiệu lực không được trống!");
        // Khoảng ngày của `CUtils.StandardizeDate` (TERP.Utils/Utils.cs:430).
        if (date < new DateTime(1900, 1, 1) || date > new DateTime(2100, 1, 1))
            return (null, Prefix + "InvalidEffectiveDate", "Ngày hiệu lực phải từ 1900-01-01 đến 2100-01-01!");

        try
        {
            // Serializable: bảng không có khóa duy nhất nên hai lượt thêm cùng lúc vẫn phải bị coi là trùng.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var carSpec = await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.SpecCode.ToUpper() == spec);
            if (carSpec is null)
                return (null, "ErrHTC.CommonAppData_MstSpecCodeNotFound", $"Mã Spec '{spec}' không tồn tại trong hệ thống!");
            // Nguồn chỉ đòi cặp này tồn tại, không xét cờ hoạt động (strFlagActiveListToCheck = "").
            if (!await db.DeviceTypeSpecs.AnyAsync(x => x.OrgId == orgId && x.DeviceTypeCode.ToUpper() == type && x.SpecCode.ToUpper() == spec))
                return (null, "ErrHTC.CommonAppData_Mst_DeviceType_SpecNotFound", $"Mã loại thiết bị '{type}' và Mã Spec '{spec}' không tồn tại trong hệ thống!");
            // Dữ liệu cũ của app lưu mã loại thiết bị chưa chuẩn hóa.
            if (await db.DevicePrices.AnyAsync(x => x.OrgId == orgId && x.SpecCode == spec && x.DeviceTypeCode!.Trim().ToUpper() == type
                    && x.DeviceCode == device && x.EffectiveDate == date))
                return (null, "ErrHTC.CommonAppData_Mst_DevicePrice_SpecExist",
                    $"Giá thiết bị của Mã Spec '{spec}', Mã loại thiết bị '{type}', Mã thiết bị '{device}', Ngày hiệu lực '{date:yyyy-MM-dd}' đã tồn tại!");

            var row = new DevicePrice
            {
                OrgId = orgId, SpecCode = spec, SpecDescription = carSpec.SpecDesc ?? dto.SpecDescription,
                DeviceTypeCode = type, DeviceCode = device, DeviceName = name,
                Price = price, VAT = vat, PriceVAT = Math.Round(price * (1 + vat / 100m), 2),
                EffectiveDate = date, Status = "1", UpdatedAt = now
            };
            db.DevicePrices.Add(row);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (row, null, null);
        }
        catch (Exception ex) when (IsSerializationConflict(ex))
        {
            db.ChangeTracker.Clear();
            return (null, "CONFLICT", "Giá thiết bị vừa được người khác thay đổi, vui lòng tải lại rồi thử lại.");
        }
    }

    private static bool IsSerializationConflict(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is DbException { SqlState: "40001" }) return true;
        return false;
    }

    private static string Norm(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
