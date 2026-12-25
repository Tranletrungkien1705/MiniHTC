using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

public sealed record CbReqLine(string? Vin, string? StorageCodeFrom, string? StorageCodeTo, string? LoaiThung);
public sealed record CbReqIssue(string Code, string Message, string Vin);

/// <summary>Kiểm dòng xe khi tạo yêu cầu đóng thùng — `Sto_CBReqCreate_New20181119` (2010.HTC `Biz.HTC.WH.cs`:113216-113440, 113482-113638).</summary>
public static class CbReqCreateRules
{
    /// <summary>Trả lỗi đầu tiên theo đúng thứ tự nguồn, null nếu tạo được.</summary>
    public static async Task<CbReqIssue?> CheckAsync(AppDbContext db, Guid orgId, IReadOnlyList<CbReqLine> lines)
    {
        var vins = lines.Select(l => Code(l.Vin)).Distinct().ToList();
        var storageCodes = lines.SelectMany(l => new[] { Code(l.StorageCodeFrom), Code(l.StorageCodeTo) }).Distinct().ToList();

        var storages = (await db.Storages.AsNoTracking()
                .Where(s => s.OrgId == orgId && storageCodes.Contains(s.StorageCode.ToUpper())).ToListAsync())
            .ToLookup(s => Code(s.StorageCode));
        var cars = (await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.VIN, c.TypeCB, c.StorageCodeCurrent }).ToListAsync())
            .ToLookup(c => Code(c.VIN));
        var boxTypes = (await db.LoaiThungMsts.AsNoTracking().Where(l => l.OrgId == orgId).Select(l => l.LoaiThung).ToListAsync())
            .Select(Code).ToHashSet();
        var openReqs = (await (from d in db.StoCBReqDtls.AsNoTracking()
                               join h in db.StoCBReqs.AsNoTracking() on d.StoCBReqId equals h.Id
                               where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN.ToUpper())
                                     && d.CBReqDtlStatus != "R" && d.CBReqDtlStatus != "C"
                               select new { d.VIN, d.StorageCodeFrom, h.CBReqNo }).ToListAsync())
            .ToLookup(x => Code(x.VIN));

        var seen = new HashSet<string>();
        foreach (var line in lines)
        {
            string vin = Code(line.Vin), fromCode = Code(line.StorageCodeFrom), toCode = Code(line.StorageCodeTo), boxType = Code(line.LoaiThung);
            CbReqIssue Bad(string code, string message) => new(code, message, vin);

            if (!seen.Add(vin)) return Bad("Sto_CBReqCreate_DuplicateKeyDetail", $"VIN {vin} bị trùng trong yêu cầu.");
            if (fromCode.Length == 0) return Bad("Sto_CBReqCreate_InvalidDetailStorageCodeFrom", $"VIN {vin}: chưa nhập kho đi.");
            if (!storages.Contains(fromCode)) return Bad("Sto_CBReqCreate_InvalidDetailStorageCodeFromNotExits", $"VIN {vin}: kho đi {fromCode} không tồn tại.");
            if (toCode.Length == 0) return Bad("Sto_CBReqCreate_InvalidDetailStorageCodeTo", $"VIN {vin}: chưa nhập kho đến.");
            var storageTo = storages[toCode].FirstOrDefault();
            if (storageTo is null) return Bad("Sto_CBReqCreate_InvalidDetailStorageCodeToNotExits", $"VIN {vin}: kho đến {toCode} không tồn tại.");
            if (storageTo.StorageType?.Trim() != "DT") return Bad("Sto_CBReqCreate_InvalidStorageType", $"VIN {vin}: kho đến {toCode} không phải kho đóng thùng (DT).");

            var car = cars[vin].FirstOrDefault();
            if (car is null) return Bad("CommonAppData_CarVINNotFound", $"VIN {vin} không tồn tại.");
            // CVTypeCB: Y = đã đóng thùng, N = chưa đóng thùng, NONE = xe thường; chỉ N được tạo.
            if (Code(car.TypeCB) != "N") return Bad("Sto_CBReqCreate_DetailInvalidTypeCB", $"VIN {vin} không ở trạng thái chưa đóng thùng (N).");
            if (Code(car.StorageCodeCurrent).Length == 0) return Bad("Sto_CBReqCreate_DetailStorageCodeCurrentBeBlank", $"VIN {vin} chưa có kho hiện tại.");

            var other = openReqs[vin].FirstOrDefault(x => Code(x.StorageCodeFrom) == fromCode);
            if (other is not null) return Bad("Sto_CBReqCreate_ExistCBReqNoForVIN", $"VIN {vin} đã thuộc yêu cầu đóng thùng {other.CBReqNo} cùng kho đi {fromCode}.");
            if (fromCode == toCode) return Bad("Sto_CBReqCreate_InvalidStorageCodeTo", $"VIN {vin}: kho đến phải khác kho đi.");
            if (!boxTypes.Contains(boxType)) return Bad("CommonAppData_LoaiThungNotFound", $"VIN {vin}: loại thùng '{boxType}' không có trong danh mục.");
        }

        // Kiểm sau của nguồn: xe còn chứng từ kho chưa kết thúc thì không tạo yêu cầu mới.
        var deliveries = (await db.DeliveryOrderCars.AsNoTracking()
                .Where(d => d.OrgId == orgId && d.ConfirmStatus != "R" && d.ConfirmStatus != "C"
                    && (vins.Contains(d.Vin.ToUpper()) || (d.DeliveryVIN != null && vins.Contains(d.DeliveryVIN.ToUpper()))))
                .Select(d => new { d.Vin, d.DeliveryVIN, d.DeliveryEndDate }).ToListAsync())
            .ToLookup(d => Code(string.IsNullOrWhiteSpace(d.DeliveryVIN) ? d.Vin : d.DeliveryVIN));
        var openMoves = (await db.StorageRearrangeDetails.AsNoTracking()
                .Where(d => d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.RearrangeEndDate == null
                    && d.RearrangeDtlStatus != "R" && d.RearrangeDtlStatus != "C")
                .Select(d => d.VIN).ToListAsync()).Select(Code).ToHashSet();
        var openRetrieves = (await db.CarRetrieves.AsNoTracking()
                .Where(r => r.OrgId == orgId && vins.Contains(r.Vin.ToUpper()) && r.RetrieveEndDate == null
                    && r.RetrieveDtlStatus != "R" && r.RetrieveDtlStatus != "C")
                .Select(r => r.Vin).ToListAsync()).Select(Code).ToHashSet();
        var boxOrders = (await db.StoRearCBDtls.AsNoTracking()
                .Where(d => d.OrgId == orgId && vins.Contains(d.VIN.ToUpper()) && d.RearCBDtlStatus != "R" && d.RearCBDtlStatus != "C")
                .Select(d => new { d.VIN, d.RearCBEndDate }).ToListAsync())
            .ToLookup(d => Code(d.VIN));

        foreach (var vin in vins)
        {
            var pending = deliveries[vin].Any(d => d.DeliveryEndDate == null) ? "lệnh xuất xe"
                : openMoves.Contains(vin) ? "lệnh điều chuyển kho"
                // Nguồn nối lệnh thu hồi qua dòng lệnh xuất xe nên chỉ xét khi xe có lệnh xuất còn hiệu lực.
                : deliveries.Contains(vin) && openRetrieves.Contains(vin) ? "lệnh thu hồi"
                : boxOrders[vin].Any(d => d.RearCBEndDate == null) ? "lệnh đóng thùng"
                : openReqs.Contains(vin) && !boxOrders.Contains(vin) ? "yêu cầu đóng thùng khác"
                : null;
            if (pending is not null) return new("Sto_CBReqCreate_VINBelongToAnother", $"VIN {vin} đang thuộc {pending} chưa kết thúc.", vin);
        }
        return null;
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
