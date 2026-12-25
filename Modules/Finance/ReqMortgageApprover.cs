using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Kết quả duyệt đề nghị thế chấp; Code khác null là bị chặn và chưa ghi gì.</summary>
public sealed record ReqMortgageApproveResult(
    string? Code, string? Message, ReqMortgage? Header = null, ReqMortgageCar? FirstLine = null, int RemainingPending = 0, int CarsUpdated = 0)
{
    public bool NotFound => Code?.EndsWith("NotFound", StringComparison.Ordinal) == true;
}

/// <summary>Duyệt đề nghị thế chấp theo `RM_ReqMortgageDtl_ApproveX` (BizHTC.GiaiChap.cs:1277-1585).</summary>
public static class ReqMortgageApprover
{
    private static string Std(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <param name="vins">null = mọi dòng đang chờ duyệt của phiếu.</param>
    public static async Task<ReqMortgageApproveResult> ApproveAsync(
        AppDbContext db, Guid orgId, string reqRMNo, IReadOnlyCollection<string>? vins, string actor, DateTime now)
    {
        var no = Std(reqRMNo);
        var header = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == orgId && x.ReqRMNo.ToUpper() == no);
        if (header is null)
            return new("RM_ReqMortgage_CheckDB_ReqMortgageNotFound", $"Không tìm thấy đề nghị thế chấp '{no}'.");
        if (header.Status != "P")
            return new("RM_ReqMortgage_CheckDB_RMStatusNotMatched", $"Đề nghị thế chấp '{no}' đang '{header.Status}', chỉ duyệt khi 'P' (chờ duyệt).");

        var bankCode = Std(header.MortageBankCode);
        var bank = await db.MstBanks.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.BankCode.ToUpper() == bankCode);
        if (bank is null)
            return new("Mst_Bank_CheckDB_BankFound", $"Không tìm thấy ngân hàng nhận thế chấp '{header.MortageBankCode}'.");
        if (bank.FlagActive != "1")
            return new("Mst_Bank_CheckDB_StatusNotMatched", $"Ngân hàng nhận thế chấp '{header.MortageBankCode}' đã ngừng hoạt động.");

        var all = await db.ReqMortgageCars.Where(x => x.OrgId == orgId && x.ReqMortgageId == header.Id).ToListAsync();
        var lines = new List<ReqMortgageCar>();
        if (vins is null) lines = all.Where(x => x.RMDtlStatus == "P").ToList();
        else
            foreach (var vin in vins.Select(Std).Distinct())
            {
                var line = all.FirstOrDefault(x => Std(x.VIN) == vin);
                if (line is null)
                    return new("RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", $"Không tìm thấy VIN '{vin}' trong đề nghị '{no}'.");
                if (line.RMDtlStatus != "P")
                    return new("RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", $"VIN '{vin}' đang '{line.RMDtlStatus}', chỉ duyệt khi 'P' (chờ duyệt).");
                lines.Add(line);
            }
        if (lines.Count == 0)
            return new("RM_ReqMortgageDtl_Approve_TableDetailBeBlank", "Không có xe nào chờ duyệt thế chấp.");

        foreach (var line in lines)
        {
            line.RMDtlStatus = "A";
            line.ApprovedDate = now; line.ApprovedBy = actor;
            line.MortageStartDate = now.Date;
            line.MortageBankCode = header.MortageBankCode;
            line.LogLUDateTime = now; line.LogLUBy = actor;
        }

        var pending = all.Count(x => x.RMDtlStatus == "P");
        if (pending == 0)
        {
            header.Status = "A";
            header.ApprovedAt = now; header.ApprovedBy = actor;
            header.LUDateTime = now; header.LUBy = actor;
            header.LogLUDateTime = now; header.LogLUBy = actor;
        }

        var cars = await MarkCarsMortgagedAsync(db, orgId, lines.Select(x => x.VIN), header.MortageBankCode, actor, now);
        await db.SaveChangesAsync(); // một lần lưu = một transaction cho dòng, đầu phiếu và hồ sơ xe
        return new(null, null, header, lines[0], pending, cars);
    }

    /// <summary>Cập nhật Car_VIN khi duyệt thế chấp (:1537-1580). Chưa lưu; VIN không có hồ sơ xe thì bỏ qua như inner join của nguồn.</summary>
    public static async Task<int> MarkCarsMortgagedAsync(
        AppDbContext db, Guid orgId, IEnumerable<string> vins, string bankCode, string actor, DateTime now)
    {
        var cars = await FindCarsAsync(db, orgId, vins);
        foreach (var car in cars)
        {
            car.MortageBankCode = bankCode;
            car.MortageStartDate = now.Date;
            car.RedeemDate = null;
            car.LogLUDateTime = now; car.LogLUBy = actor;
        }
        return cars.Count;
    }

    /// <summary>Cập nhật Car_VIN khi giải chấp (RD_ReqRedeemDtl_ApproveX, :3149-3155). Chưa lưu.</summary>
    public static async Task<int> MarkCarsRedeemedAsync(
        AppDbContext db, Guid orgId, IEnumerable<string> vins, string actor, DateTime now)
    {
        var cars = await FindCarsAsync(db, orgId, vins);
        foreach (var car in cars)
        {
            car.MortageBankCode = "HTC.HO";
            car.RedeemDate = now.Date;
            car.MortageStartDate = null;
            car.LogLUDateTime = now; car.LogLUBy = actor;
        }
        return cars.Count;
    }

    private static Task<List<CarVinMaster>> FindCarsAsync(AppDbContext db, Guid orgId, IEnumerable<string> vins)
    {
        var keys = vins.Select(Std).Distinct().ToList();
        return db.CarVinMasters.Where(x => x.OrgId == orgId && keys.Contains(x.VIN.ToUpper())).ToListAsync();
    }
}
