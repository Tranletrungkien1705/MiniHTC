using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Lý do không cho sửa ngày giao dịch: mã HTTP, mã lỗi nguồn và thông báo cho người dùng.</summary>
public sealed record DealDateError(int Status, string Code, string Message);

/// <summary>
/// Sửa ngày giao dịch bán lẻ — port `DealerSalesDealUpdateDealDateMulti_New20230306`
/// (2010.HTC `DataWH/Biz.HTC.WH.My.cs:18412`, bản WS 64-bit đang gọi). Quyền "chỉ HTC" do endpoint kiểm.
/// </summary>
public static class DealDateUpdater
{
    /// <summary>Kiểm rồi sửa trên các thực thể đang theo dõi; KHÔNG tự lưu, nơi gọi SaveChanges một lần.
    /// Có lỗi thì chưa thực thể nào bị đổi. <paramref name="vin"/> rỗng = mọi xe của giao dịch.</summary>
    public static async Task<DealDateError?> ApplyAsync(AppDbContext db, Guid orgId, DealerDeal deal, string? vin, DateTime dealDate, DateTime now, string who)
    {
        dealDate = dealDate.Date;
        if (dealDate < new DateTime(1900, 1, 1) || dealDate > new DateTime(2100, 1, 1))   // CUtils.StandardizeDate
            return Bad("ErrHTC.DealerSalesDealUpdateDealDateMulti_DealDateInvalid", "Ngày giao dịch không hợp lệ.");

        // Nguồn dùng "0".Contains(cờ) nên cờ rỗng vẫn qua.
        if (!string.IsNullOrEmpty(deal.FlagInitDeal) && deal.FlagInitDeal != "0")
            return Bad("ErrHTC.CmApp_DealerSales_FlagInitDealNotMatched", $"Giao dịch {deal.DealNo} là giao dịch khởi tạo, không được sửa ngày.");

        var wanted = Norm(vin);
        var details = (await db.DealerDealDetails.Where(x => x.OrgId == orgId && x.DealId == deal.Id).ToListAsync())
            .Where(x => wanted.Length == 0 || VinOf(x) == wanted).ToList();
        if (details.Count == 0)
            return new(404, "ErrHTC.CommonAppData_DealerSalesDealDetailNotFound", $"Không tìm thấy xe {wanted} trong giao dịch {deal.DealNo}.");

        var warrantyMonths = new Dictionary<long, int>();
        foreach (var d in details)
        {
            var car = VinOf(d);
            var master = await db.CarVinMasters.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.VIN.ToUpper() == car);
            if (master is null)
                return Bad("ErrHTC.CommonAppData_CarVINNotFound", $"Xe {car} không có trong danh mục xe.");

            var model = Norm(master.ModelCode);
            var months = await db.WarrantyExpiresList
                .Where(w => w.OrgId == orgId && w.FlagActive == "1" && w.ModelCode.ToUpper() == model)
                .OrderBy(w => w.Id).Select(w => (int?)w.WarrantyMonths).FirstOrDefaultAsync();
            if (months is null)
                return Bad("ErrHTC.DealerSalesDealUpdatePlateNoMulti_WarrantyExpiresNotFound", $"Model {model} của xe {car} chưa khai báo hạn bảo hành.");
            warrantyMonths[d.Id] = months.Value;

            var contractNo = Norm(deal.DlrContractNo);
            var contract = await db.DlrContracts.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == contractNo);
            if (contract is null)
                return Bad("ErrHTC.Dlr_Contract_CheckDB_ContractNotFound", $"Không tìm thấy hợp đồng bán lẻ '{contractNo}' của giao dịch {deal.DealNo}.");
            if (dealDate < contract.ApproveDTime?.Date)
                return Bad("ErrHTC.DealerSalesDealUpdateDealDateMulti_DealDateInvalid",
                    $"Ngày giao dịch phải từ ngày duyệt hợp đồng bán lẻ ({contract.ApproveDTime:dd/MM/yyyy}) trở đi.");

            var (found, dlvStart) = await FindDlvStartDateAsync(db, orgId, deal.DealerCode, car);
            if (!found)
                return Bad("ErrHTC.DealerSalesDealUpdateDealDateMulti_DlvMinutesNotFound", $"Xe {car} chưa có biên bản giao nhận cho đại lý {deal.DealerCode}.");
            if (dealDate < dlvStart?.Date)
                return Bad("ErrHTC.DealerSalesDealUpdateDealDateMultiNotAllowSmallerDlvStartDate",
                    $"Ngày giao dịch phải từ ngày xuất kho của xe {car} ({dlvStart:dd/MM/yyyy}) trở đi.");
        }

        var oldDate = deal.DealDate;
        var reports = await db.HmcReports.Where(h => h.OrgId == orgId && h.DealNo == deal.DealNo).ToListAsync();
        var sbhRows = await db.SbhOnlines.Where(s => s.OrgId == orgId && s.DealNo == deal.DealNo).ToListAsync();

        deal.DealDate = dealDate;
        deal.CreatedDate = dealDate;   // nguồn ghi cả CreatedDate = DealDate
        deal.LogLUDateTime = now;
        deal.LogLUBy = who;
        foreach (var d in details)
        {
            var car = VinOf(d);
            d.WarrantyExpiresDate = dealDate.AddMonths(warrantyMonths[d.Id]);
            d.DeliveryDate = dealDate;
            d.LogLUDateTime = now;
            d.LogLUBy = who;
            foreach (var h in reports.Where(x => Norm(x.VIN) == car)) h.PerformDate = dealDate;

            // Xe đã có trên SBHOnline thì dữ liệu bên đó thành cũ: đưa về chờ đẩy lại qua SbhOnlinePusher.
            if (oldDate.Date != dealDate && !string.IsNullOrWhiteSpace(d.SBHOnlineCarId))
                foreach (var s in sbhRows.Where(x => Norm(x.VIN) == car))
                {
                    s.DeliveryDate = dealDate;
                    s.WarrantyExpiresDate = d.WarrantyExpiresDate;
                    s.PostStatus = "Pending";
                }

            db.DealDetailDealDateHisUpds.Add(new DealDetailDealDateHisUpd
            {
                OrgId = orgId, DealNo = deal.DealNo, CarId = d.CarId, DealDateOld = oldDate, DealDateNew = dealDate, UpdDTime = now, UpdBy = who
            });
        }
        return null;
    }

    /// <summary>Biên bản giao nhận của chính đại lý bán; không có thì lấy biên bản cũ nhất của đại lý từng bán ngang (F7) xe này.</summary>
    private static async Task<(bool Found, DateTime? DlvStart)> FindDlvStartDateAsync(AppDbContext db, Guid orgId, string dealerCode, string vin)
    {
        var minutes = await (from c in db.TranspDlvConfirmCars
                             join h in db.TranspDlvConfirms on c.TranspDlvConfirmId equals h.Id
                             where c.OrgId == orgId && h.OrgId == orgId && c.VIN.ToUpper() == vin
                             orderby h.CreatedAt, h.Id
                             select new { h.DealerCode, DlvStart = c.DlvStartDate ?? h.DlvStartDate }).ToListAsync();
        var own = minutes.FirstOrDefault(m => Norm(m.DealerCode) == Norm(dealerCode));
        if (own is not null) return (true, own.DlvStart);

        var f7Dealers = (await (from x in db.DealerDealDetails
                                join d in db.DealerDeals on x.DealId equals d.Id
                                where x.OrgId == orgId && d.OrgId == orgId && d.SalesType == "F7"
                                    && ((x.VIN != null && x.VIN.ToUpper() == vin) || x.CarId.ToUpper() == vin)
                                select d.DealerCode).ToListAsync()).Select(Norm).ToHashSet();
        var viaF7 = minutes.FirstOrDefault(m => f7Dealers.Contains(Norm(m.DealerCode)));
        return (viaF7 is not null, viaF7?.DlvStart);
    }

    // Dòng tạo từ màn giao dịch của Mini chỉ có CarId (dùng VIN làm mã xe).
    private static string VinOf(DealerDealDetail d) => Norm(string.IsNullOrWhiteSpace(d.VIN) ? d.CarId : d.VIN);
    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
    private static DealDateError Bad(string code, string message) => new(400, code, message);
}
