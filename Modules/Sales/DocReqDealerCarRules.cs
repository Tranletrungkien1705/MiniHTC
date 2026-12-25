using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>
/// Kiểm bảo lãnh và nghĩa vụ 100% của từng xe khi đại lý lập đề nghị giấy tờ loại DEALER — port
/// `CarDocReqCreateTypeCRRDealerX_New20230306` (2010.HTC `DataWH/BizHTC.zTemp.cs:8826-9045`).
/// </summary>
public static class DocReqDealerCarRules
{
    private const string P = "ErrHTC.CarDocReqCreateDealer_";

    /// <summary>Số ngày làm việc (tính cả ngày duyệt và hôm nay) để luật 100% nghĩa vụ có hiệu lực.</summary>
    private const int OverdueWorkingDays = 4;

    /// <summary>Xe có đề nghị dừng ở A1 lâu nhất của đại lý, đã đủ 4 ngày làm việc.</summary>
    public sealed record OverdueDocReq(string DocReqNo, string Vin, DateTime ApprovedDate1, int WorkingDays);

    /// <summary>Trả null khi đại lý không có đề nghị A1 nào quá hạn, lúc đó không kiểm 100% nghĩa vụ.</summary>
    public static async Task<OverdueDocReq?> FindOverdueA1Async(AppDbContext db, Guid orgId, string dealerCode, DateTime today)
    {
        var dealer = Code(dealerCode);
        // Đề nghị TCG nằm ở bảng riêng trong nguồn nên không tính. Một đường duyệt cấp 1 của app chỉ ghi ngày ở đầu đề nghị.
        var oldest = await (from d in db.DocReqCars.Where(x => x.OrgId == orgId && x.DRDtlStatus == "A1")
                            join h in db.DocReqs.Where(x => x.OrgId == orgId && x.TypeCRR != "DEALERTCG") on d.DocReqId equals h.Id
                            where (d.ApprovedDate1 ?? h.ApprovedDate1) != null
                                && db.CarVinMasters.Any(c => c.OrgId == orgId && c.VIN == d.Vin
                                    && c.DealerCode != null && c.DealerCode.ToUpper() == dealer)
                            orderby d.ApprovedDate1 ?? h.ApprovedDate1, d.Id
                            select new { h.DocReqNo, d.Vin, ApprovedDate1 = d.ApprovedDate1 ?? h.ApprovedDate1 }).FirstOrDefaultAsync();
        if (oldest is null) return null;

        var fromDate = oldest.ApprovedDate1!.Value.Date;
        var toDate = today.Date;
        var workingDays = await db.MstCalendars.CountAsync(c => c.OrgId == orgId && c.CalendarType == "WorkingDay"
            && c.StatusValue == "0" && c.Date >= fromDate && c.Date <= toDate);
        return workingDays >= OverdueWorkingDays ? new(oldest.DocReqNo, oldest.Vin, fromDate, workingDays) : null;
    }

    /// <summary>Trả null khi xe đạt.</summary>
    public static async Task<(string Code, string Message)?> CheckCarAsync(AppDbContext db, Guid orgId, CarVinMaster car, OverdueDocReq? overdue)
    {
        var vin = Code(car.VIN);
        var carId = Code(car.CarId) is { Length: > 0 } id ? id : vin;
        var keys = new List<string> { carId, vin };

        // Dòng bảo lãnh cũ chỉ có VIN hoặc ghi VIN vào cột CarId.
        var guarantees = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == orgId
                                    && x.GuaranteeDetailStatus != "R" && x.GuaranteeDetailStatus != "C"
                                    && ((x.CarId != null && x.CarId != "" && keys.Contains(x.CarId.ToUpper()))
                                        || ((x.CarId == null || x.CarId == "") && x.VIN.ToUpper() == vin)))
                                join g in db.BankGuarantees.Where(x => x.OrgId == orgId) on d.GuaranteeId equals g.Id
                                orderby d.Id
                                select new { g.GuaranteeNo, g.BankCode, d.GuaranteeDetailStatus, d.GrtValue }).ToListAsync();
        foreach (var g in guarantees)
        {
            if (Code(g.GuaranteeDetailStatus) != "A")
                return (P + "InvalidGuaranteeDetailStatus",
                    $"Bảo lãnh '{g.GuaranteeNo}' của xe '{carId}' đang ở trạng thái '{g.GuaranteeDetailStatus}', phải là đã duyệt ('A').");
            if (Code(g.BankCode) is not ("DEALER" or "TCGBANK"))
                return (P + "ExistGuaranteeDetail",
                    $"Xe '{carId}' có bảo lãnh '{g.GuaranteeNo}' của ngân hàng '{g.BankCode}', đại lý chỉ lập được đề nghị cho xe có bảo lãnh DEALER hoặc TCGBANK.");
        }

        if (overdue is null) return null;

        // Lấy Amount của từng phiếu: AmountTotal trong app là số lũy kế, cộng lại sẽ bị trùng.
        var deposits = await (from d in db.PmtPaymentDetails.Where(x => x.OrgId == orgId && (x.GuaranteeNo == null || x.GuaranteeNo == "")
                                  && x.CarId != null && keys.Contains(x.CarId.ToUpper()))
                              join h in db.PmtPayments.Where(x => x.OrgId == orgId && x.PaymentStatus == "F") on d.PaymentNo equals h.PaymentNo
                              select d.Amount ?? 0m).ToListAsync();
        var price = car.UnitPriceActual ?? 0m;
        var percent = price > 0m ? (deposits.Sum() + guarantees.Sum(g => g.GrtValue)) * 100m / price : 0m;
        return percent < 100m
            ? (P + "CarIdNotDutyCompleted01",
                $"Xe '{carId}' mới hoàn thành {percent:0.##}% nghĩa vụ (cần 100%), vì đề nghị '{overdue.DocReqNo}' (xe '{overdue.Vin}') đã ở trạng thái A1 {overdue.WorkingDays} ngày làm việc.")
            : null;
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
