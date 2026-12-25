using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Kiểm xe rồi tạo đề nghị giấy tờ loại NORMAL/SPECIAL — port `CarDocReqCreateNormalOrSpecialX_New20230306`
/// (2010.HTC `DataWH/BizHTC.zTemp.cs:9311`). Loại DEALER/DEALERTCG chỉ lưu, không qua bộ kiểm này.
/// </summary>
public static class DocReqNormalSpecialCreator
{
    /// <summary>Đề nghị ở các trạng thái này vẫn đang giữ xe.</summary>
    private static readonly string[] HoldingStatuses = ["P", "A", "A1", "A2", "F"];
    private static readonly string[] DocumentsStatuses = ["A", "P", "F", "A1", "A2", "R", "C"];

    /// <summary>Có lỗi thì không ghi gì. VIN của <paramref name="lines"/> phải khác nhau.</summary>
    public static async Task<(string? Code, string? Error)> CreateAsync(AppDbContext db, DocReq head, IReadOnlyList<DocReqCar> lines)
    {
        try
        {
            // Serializable: hai người lập đề nghị cùng lúc không giữ trùng một xe.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            if (head.TypeCRR is "NORMAL" or "SPECIAL")
            {
                var (code, error) = await CheckAsync(db, head, lines);
                if (code is not null) return (code, error);

                // Loại NORMAL mặc định ngân hàng đã xác nhận, SPECIAL phải chờ ngân hàng.
                var special = head.TypeCRR == "SPECIAL";
                foreach (var l in lines)
                {
                    l.BankApprStatus = special ? "P" : "A";
                    l.BankApprDTime = special ? null : DateTime.Now;
                    l.BankApprBy = special ? null : head.CreatedBy;
                }
            }

            db.DocReqs.Add(head);
            await db.SaveChangesAsync();
            foreach (var l in lines) l.DocReqId = head.Id;
            db.DocReqCars.AddRange(lines);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (null, null);
        }
        catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "40001" })
        {
            db.ChangeTracker.Clear();
            return ("CarDocReqCreate", "Có người khác vừa lập đề nghị giấy tờ cùng lúc, vui lòng thử lại.");
        }
    }

    private static async Task<(string? Code, string? Error)> CheckAsync(AppDbContext db, DocReq head, IReadOnlyList<DocReqCar> lines)
    {
        const string P = "CarDocReqCreateNormalOrSpecialX_";
        var orgId = head.OrgId;
        var special = head.TypeCRR == "SPECIAL";
        var vins = lines.Select(l => Code(l.Vin)).ToList();

        var masters = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper())).OrderBy(c => c.Id).ToListAsync();
        // Bảng bảo lãnh của app khoá theo CarId, dòng cũ chỉ có VIN hoặc ghi VIN vào cột CarId.
        var carCodes = masters.SelectMany(c => new[] { Code(c.CarId), Code(c.VIN) }).Where(x => x != "").Distinct().ToList();
        var guarantees = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == orgId
                                    && ((x.CarId != null && carCodes.Contains(x.CarId.ToUpper())) || carCodes.Contains(x.VIN.ToUpper())))
                                join g in db.BankGuarantees.Where(x => x.OrgId == orgId) on d.GuaranteeId equals g.Id
                                orderby d.Id
                                select new { d.CarId, d.VIN, DetailStatus = d.GuaranteeDetailStatus, g.Status, g.BankCode, g.GuaranteeNo }).ToListAsync();
        // Đề nghị TCG nằm ở bảng riêng trong nguồn (Car_DocReqTCGList) nên không tính.
        var others = await (from d in db.DocReqCars.Where(x => x.OrgId == orgId && vins.Contains(x.Vin.ToUpper()))
                            join h in db.DocReqs.Where(x => x.OrgId == orgId && x.TypeCRR != "DEALERTCG") on d.DocReqId equals h.Id
                            orderby d.Id
                            select new { d.Vin, d.DRDtlStatus, h.Status, h.TypeCRR, h.DocReqNo }).ToListAsync();
        var redeems = await db.RedeemRequestLines.AsNoTracking().Where(x => special && x.OrgId == orgId && x.VIN != null
            && vins.Contains(x.VIN.ToUpper()) && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C").ToListAsync();
        var invoiceReqs = await db.RedeemInvoiceRequestLines.AsNoTracking().Where(x => special && x.OrgId == orgId && x.VIN != null
            && vins.Contains(x.VIN.ToUpper()) && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C").ToListAsync();

        var checkedCars = new List<CarVinMaster>();
        var specialBanks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines)
        {
            var vin = Code(l.Vin);
            var sameVin = masters.Where(c => Code(c.VIN) == vin).ToList();
            if (sameVin.Count == 0) return ("CommonAppData_CarVINNotFound", $"Không tìm thấy xe có số VIN '{vin}'.");
            if (Code(sameVin[0].DocumentsStatus) is { Length: > 0 } doc && !DocumentsStatuses.Contains(doc))
                return ("CommonAppData_CarInvalidDocumentsStatus", $"Trạng thái giấy tờ '{doc}' của xe '{vin}' không hợp lệ.");

            var inputCarId = Code(l.CarId);
            var car = sameVin.FirstOrDefault(c => Code(c.DealerCode) == Code(l.DealerCode)
                && (inputCarId == "" || inputCarId == CarKey(c.CarId, c.VIN)));
            if (car is null)
                return (P + "CarIdNotFound", $"Xe '{vin}' không khớp mã xe '{inputCarId}' hoặc không thuộc đại lý '{l.DealerCode}'.");
            var carId = CarKey(car.CarId, car.VIN);
            l.CarId = carId;
            checkedCars.Add(car);

            var carGrts = guarantees.Where(g => CarKey(g.CarId, g.VIN) is var k && (k == carId || k == vin)).ToList();
            if (!special)
            {
                var grt = carGrts.FirstOrDefault(g => g.DetailStatus == "A" && g.Status == "A");
                if (grt is null)
                    return (P + "GrtNotFound", $"Xe '{vin}' chưa có bảo lãnh ngân hàng đã duyệt, không lập được đề nghị loại thường.");
                if (Code(grt.BankCode) == "DEALER")
                    return (P + "InvalidGrtBankCodeDealer", $"Bảo lãnh '{grt.GuaranteeNo}' của xe '{vin}' là đại lý cam kết, đề nghị loại thường chỉ nhận bảo lãnh ngân hàng.");
                continue;
            }

            if (carGrts.FirstOrDefault(g => g.DetailStatus == "P") is { } pending)
                return (P + "InvalidGuaranteeDetailStatus", $"Bảo lãnh '{pending.GuaranteeNo}' của xe '{vin}' đang chờ duyệt.");

            var carDocs = others.Where(d => Code(d.Vin) == vin).ToList();
            var previous = carDocs.Where(d => d.DRDtlStatus is "P" or "A2").ToList();
            if (previous.Count == 0)
                return (P + "NotExistDNGTNormal", $"Xe '{vin}' chưa có đề nghị giấy tờ loại thường, không lập được đề nghị đặc biệt.");
            if (previous.Count > 1)
                return (P + "Exist2DNGT", $"Xe '{vin}' đã có 2 đề nghị giấy tờ: '{previous[0].DocReqNo}' và '{previous[1].DocReqNo}'.");
            if (previous[0].TypeCRR != "NORMAL")
                return (P + "InvalidCarDocReqPrev_TypeCRR", $"Đề nghị trước '{previous[0].DocReqNo}' của xe '{vin}' là loại {previous[0].TypeCRR}, phải là loại NORMAL.");
            if (car.MortageStartDate is null)
                return ("CommonAppData_CarDocReqCreateDealer_MortageStartDateNotAllowNull", $"Xe '{vin}' chưa có ngày bắt đầu thế chấp.");

            var normalNos = carDocs.Where(d => d.TypeCRR == "NORMAL" && d.DRDtlStatus is not ("R" or "C")).Select(d => Code(d.DocReqNo)).ToList();
            // Đề nghị giải chấp lập trên app có thể để trống số ĐNGT, khi đó tính theo VIN.
            if (redeems.Any(r => Code(r.VIN) == vin && (Code(r.DRListCode) == "" || normalNos.Contains(Code(r.DRListCode)))))
                return (P + "ExistRedeem", $"Xe '{vin}' đã có đề nghị giải chấp, không lập được đề nghị đặc biệt.");
            if (invoiceReqs.Any(r => Code(r.VIN) == vin))
                return (P + "ExistRDInvoice", $"Xe '{vin}' đã có đề nghị giao hồ sơ, không lập được đề nghị đặc biệt.");

            specialBanks.UnionWith(carGrts.Where(g => g.DetailStatus is ("A" or "F") && g.Status is ("A" or "F")).Select(g => Code(g.BankCode)).Where(b => b != ""));
        }

        // NORMAL không được trùng bất kỳ đề nghị nào đang hiệu lực; SPECIAL chỉ không được trùng SPECIAL khác.
        var held = others.FirstOrDefault(d => HoldingStatuses.Contains(d.DRDtlStatus) && HoldingStatuses.Contains(d.Status)
            && (!special || d.TypeCRR == "SPECIAL"));
        if (held is not null)
            return (P + "CarIdBelongToAnotherDocReq", $"Xe '{held.Vin}' đã nằm trong đề nghị giấy tờ '{held.DocReqNo}' (trạng thái {held.DRDtlStatus}).");
        if (specialBanks.Count > 1)
            return (P + "InvlaidGrtBankCode", $"Các xe trong đề nghị đặc biệt phải cùng ngân hàng bảo lãnh (đang có: {string.Join(", ", specialBanks)}).");
        if (checkedCars.FirstOrDefault(c => c.FlagDocReq?.Trim() == "0") is { } locked)
            return ("CarDocReqCreateDealer_CarIdCantCreatDocReq", $"Xe '{locked.VIN}' đang bị khoá, không được tạo đề nghị giấy tờ.");
        return (null, null);
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private static string CarKey(string? carId, string? vin) => Code(carId) is { Length: > 0 } id ? id : Code(vin);
}
