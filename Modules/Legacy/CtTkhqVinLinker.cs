using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Gắn/gỡ số tờ khai hải quan trên xe — port `ContractTKHQCreate_New20181119` (`Biz.HTC.WH.cs:35936`)
/// và `ContractTKHQDelete_New20181119` (:36244). `Car_VIN` của app là <see cref="MiniHTC.Models.CarVinMaster"/>.
/// Hai hàm không tự lưu: nơi gọi SaveChanges cùng lúc với tờ khai.
/// </summary>
public static class CtTkhqVinLinker
{
    public const int MinLengthCode = 5;   // TConst.HTCConst.MinLengthCode
    public const string Ckd = "CKD";      // TConst.CarAssemblyStatus.CKD

    public sealed record LinkError(string Code, string Message, string Vin);

    /// <summary>Kiểm từng VIN theo thứ tự nguồn rồi ghi DeclarationNo về xe. Có lỗi thì không xe nào bị đổi.</summary>
    public static async Task<LinkError?> LinkAsync(AppDbContext db, Guid orgId, string declarationNo, IReadOnlyCollection<string> vins, DateTime now, string who)
    {
        // Gồm cả xe đã mang sẵn số tờ khai này: nguồn kiểm CKD trên mọi xe của tờ khai (:36165).
        var cars = await db.CarVinMasters
            .Where(c => c.OrgId == orgId && (vins.Contains(c.VIN) || c.DeclarationNo == declarationNo)).ToListAsync();
        // Tờ khai lập trước khi app ghi Car_VIN.DeclarationNo chỉ có liên kết ở CtTkhqVins.
        var links = await (from v in db.CtTkhqVins
                           join k in db.CtTkhqs on v.CtTkhqId equals k.Id
                           where v.OrgId == orgId && k.OrgId == orgId && vins.Contains(v.Vin)
                           select new { v.Vin, k.DeclarationNo }).ToListAsync();

        var seen = new HashSet<string>();
        foreach (var vin in vins)
        {
            if (!seen.Add(vin))
                return new("ContractTKHQCreate_DuplicateKeyDetail", $"VIN {vin} bị trùng trong danh sách.", vin);

            var car = cars.FirstOrDefault(c => c.VIN == vin);
            if (car is null)
                return new("CommonAppData_CarVINNotFound", $"Không có VIN {vin} trong hệ thống.", vin);

            var old = car.DeclarationNo?.Trim();
            if (string.IsNullOrEmpty(old)) old = links.FirstOrDefault(l => l.Vin == vin)?.DeclarationNo;
            if (!string.IsNullOrEmpty(old) && old != declarationNo)
                return new("ContractTKHQCreate_CarVINExistTKHQOther", $"VIN {vin} đã thuộc tờ khai hải quan {old}.", vin);
        }

        // Nguồn inner join Mst_CarSpec theo ActualSpec và chỉ chặn CKD: xe chưa có spec không bị chặn.
        var specs = cars.Where(c => c.ActualSpec != null).Select(c => c.ActualSpec!).Distinct().ToList();
        var ckdSpecs = await db.CarSpecs
            .Where(s => s.OrgId == orgId && s.AssemblyStatus == Ckd && specs.Contains(s.SpecCode)).Select(s => s.SpecCode).ToListAsync();
        var ckd = cars.FirstOrDefault(c => c.ActualSpec != null && ckdSpecs.Contains(c.ActualSpec));
        if (ckd is not null)
            return new("ContractTKHQCreate_CarVINTbl_InvalidAssemblyStatus", $"VIN {ckd.VIN} là xe CKD, tờ khai hải quan chỉ dành cho xe CBU.", ckd.VIN);

        foreach (var car in cars.Where(c => seen.Contains(c.VIN)))
        {
            car.DeclarationNo = declarationNo;
            car.LogLUDateTime = now;
            car.LogLUBy = who;
        }
        return null;
    }

    /// <summary>Xóa tờ khai thì trả xe về chưa có tờ khai và bỏ ngày nộp thuế (:36317).</summary>
    public static async Task UnlinkAsync(AppDbContext db, Guid orgId, string declarationNo, DateTime now, string who)
    {
        foreach (var car in await db.CarVinMasters.Where(c => c.OrgId == orgId && c.DeclarationNo == declarationNo).ToListAsync())
        {
            car.DeclarationNo = null;
            car.TaxPaymentDate = null;
            car.LogLUDateTime = now;
            car.LogLUBy = who;
        }
    }
}
