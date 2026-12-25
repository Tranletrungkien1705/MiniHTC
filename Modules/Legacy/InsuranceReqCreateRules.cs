using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

public sealed record InsuranceReqLine(string? Vin, string? TransporterCode, int InsuranceDay, string? RefOrdType, string? RefOrdNo);
public sealed record InsuranceReqIssue(string Code, string Message, string Vin);

/// <summary>Kiểm dòng xe khi tạo yêu cầu bảo hiểm — `Ins_InsuranceReqCreate_New20181119` (2010.HTC `Biz.HTC.WH.cs`:121611-122062).</summary>
public static class InsuranceReqCreateRules
{
    /// <summary>Trả lỗi đầu tiên theo đúng thứ tự nguồn, null nếu tạo được.</summary>
    public static async Task<InsuranceReqIssue?> CheckAsync(AppDbContext db, Guid orgId, IReadOnlyList<InsuranceReqLine> lines, DateTime now)
    {
        // Chỉ nhận lệnh lập từ ngày 15 của tháng trước.
        var prev = now.AddMonths(-1);
        var limit = new DateTime(prev.Year, prev.Month, 15);

        var seen = new HashSet<string>();
        foreach (var line in lines)
        {
            string vin = Code(line.Vin), transporter = Code(line.TransporterCode), refType = Code(line.RefOrdType), refNo = Code(line.RefOrdNo);
            InsuranceReqIssue Bad(string code, string message) => new(code, $"VIN {vin}: {message}", vin);

            if (!seen.Add(vin)) return Bad("Ins_InsuranceReqCreate_DuplicateKeyDetail", "bị trùng trong yêu cầu.");
            if (transporter.Length > 0 && !await db.Transporters.AnyAsync(x => x.OrgId == orgId && x.TransporterCode.ToUpper() == transporter))
                return Bad("Ins_InsuranceReqCreate_InvalidDetailTransporterCodeNotExits", $"đơn vị vận tải {transporter} không tồn tại.");
            if (line.InsuranceDay < 0) return Bad("Ins_InsuranceReqCreate_InvalidDetailInsuranceDay", "số ngày bảo hiểm không được âm.");
            if (!await db.CarVinMasters.AnyAsync(c => c.OrgId == orgId && c.VIN.ToUpper() == vin))
                return Bad("CommonAppData_CarVINNotFound", "không tồn tại.");

            // Mỗi loại lệnh: tên lệnh, mã lỗi không tìm thấy, mã lỗi quá hạn, truy vấn ngày lập lệnh.
            (string Name, string NotFound, string TooOld, IQueryable<DateTime> Dates)? order = refType switch
            {
                "CARTRANSPORT" => ("lệnh xuất xe", "NotExistCDOD", "CDODNotValid",
                    from d in db.DeliveryOrderCars
                    join h in db.DeliveryOrders on d.DoId equals h.Id
                    where d.OrgId == orgId && h.OrgId == orgId && h.DoNo.ToUpper() == refNo
                        && (d.DeliveryVIN == null || d.DeliveryVIN == "" ? d.Vin : d.DeliveryVIN).ToUpper() == vin
                        && h.Status != "R" && h.Status != "C" && d.ConfirmStatus != "R" && d.ConfirmStatus != "C"
                    select h.CreatedAt),
                "STORAGEREARRANGE" => ("lệnh điều chuyển", "NotExistStorageRearr", "StorageRearrDtlNotValid",
                    from d in db.StorageRearrangeDetails
                    join h in db.StorageRearranges on d.StorageRearrangeId equals h.Id
                    where d.OrgId == orgId && h.OrgId == orgId && h.SCNo.ToUpper() == refNo && d.VIN.ToUpper() == vin
                        && h.Status != "R" && h.Status != "C" && d.RearrangeDtlStatus != "R" && d.RearrangeDtlStatus != "C"
                    select h.CreatedDate),
                // Nguồn chỉ xét trạng thái dòng của lệnh thu hồi, không xét trạng thái đầu lệnh.
                "CARRETRIEVE" => ("lệnh thu hồi", "NotExistCarRetrieve", "CarReieveDtlNotValid",
                    from r in db.CarRetrieves
                    where r.OrgId == orgId && r.RetrieveOrderNo != null && r.RetrieveOrderNo.ToUpper() == refNo && r.Vin.ToUpper() == vin
                        && r.RetrieveDtlStatus != "R" && r.RetrieveDtlStatus != "C"
                    select r.CreatedDate),
                "STORAGEREARRCB" => ("lệnh đóng thùng", "NotExistStorageRearrCB", "StoRearrCBNotValid",
                    from d in db.StoRearCBDtls
                    join h in db.StoRearCBs on d.StoRearCBId equals h.Id
                    where d.OrgId == orgId && h.OrgId == orgId && h.StoRearCBNo.ToUpper() == refNo && d.VIN.ToUpper() == vin
                        && h.RearCBStatus != "R" && h.RearCBStatus != "C" && d.RearCBDtlStatus != "R" && d.RearCBDtlStatus != "C"
                    select h.CreatedDate),
                _ => null
            };
            if (order is not { } o) return Bad("Ins_InsuranceReqCreate_InvalidDetailRefOrdType", $"loại lệnh '{refType}' không hợp lệ.");

            var dates = await o.Dates.Take(1).ToListAsync();
            if (dates.Count == 0) return Bad($"Ins_InsuranceReqCreate_{o.NotFound}", $"không thuộc {o.Name} {refNo} còn hiệu lực.");
            if (dates[0] < limit)
                return Bad($"Ins_InsuranceReqCreate_{o.TooOld}", $"{o.Name} {refNo} lập ngày {dates[0]:dd/MM/yyyy}, trước hạn {limit:dd/MM/yyyy}.");

            if (await (from d in db.InsuranceReqDtls
                       join h in db.InsuranceReqs on d.InsuranceReqId equals h.Id
                       where d.OrgId == orgId && h.OrgId == orgId && d.VIN.ToUpper() == vin && d.RefOrdNo != null && d.RefOrdNo.Trim().ToUpper() == refNo
                           && h.Status != "R" && h.Status != "C" && d.InsReqDtlStatus != "R" && d.InsReqDtlStatus != "C"
                       select d.Id).AnyAsync())
                return Bad("Ins_InsuranceReqCreate_ExistInsReqDtl_Other", $"đã có yêu cầu bảo hiểm khác cho {o.Name} {refNo}.");
        }
        return null;
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
