using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record TransportRequestRemoveResult(int DeletedCars, bool RequestDeleted, string? Code = null, string? Error = null, int StatusCode = 200);

/// <summary>Tìm YCVT và xóa xe khỏi YCVT của lệnh xuất xe — FrmMngTransportRequest (btnSearch_Click, btnDelete_Click)
/// và Sto_TranspReq_Del_New20181119 nhánh CARTRANSPORT (Biz.HTC.WH.cs:108634-109085).</summary>
public static class TransportRequestCarRemover
{
    private static string Key(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>Bộ lọc của SalesService.SearchTranspReq (SalesService.cs:23042): số YCVT, VIN gần đúng; số lệnh, CarId khớp đúng.</summary>
    public static IQueryable<TransportRequest> ApplySearch(IQueryable<TransportRequest> query, AppDbContext db,
        string? transpReqNo, string? vin, string? doNo, string? carId, DateTime? dateFrom, DateTime? dateTo)
    {
        var (no, v, order, car) = (Key(transpReqNo?.Replace("%", "")), Key(vin?.Replace("%", "")), Key(doNo), Key(carId));
        if (no.Length > 0) query = query.Where(r => r.TranspReqNo.ToUpper().Contains(no));
        if (v.Length > 0) query = query.Where(r => db.TransportReqCars.Any(c => c.OrgId == r.OrgId && c.ReqId == r.Id && c.Vin.ToUpper().Contains(v)));
        if (order.Length > 0) query = query.Where(r => db.TransportReqCars.Any(c => c.OrgId == r.OrgId && c.ReqId == r.Id && c.DoNo != null && c.DoNo.ToUpper() == order));
        if (car.Length > 0) query = query.Where(r => db.TransportReqCars.Any(c => c.OrgId == r.OrgId && c.ReqId == r.Id && c.CarId != null && c.CarId.ToUpper() == car));
        if (dateFrom is { } first)
        {
            var start = first.Date;
            query = query.Where(r => r.CreatedDate >= start);
        }
        if (dateTo is { } last)
        {
            // Nguồn lưu CreatedDate chỉ có ngày nên "<= đến ngày" gồm cả ngày đó; ở đây cột có giờ.
            var end = last.Date.AddDays(1);
            query = query.Where(r => r.CreatedDate < end);
        }
        return query;
    }

    /// <summary>Nguồn cho xóa ở mọi trạng thái phiếu (chốt 'P' đã bị bỏ), chỉ chặn khi còn biên bản hiệu lực hoặc xe đã giao tới
    /// đại lý; hết xe thì xóa luôn phiếu.</summary>
    public static async Task<TransportRequestRemoveResult> RemoveCarsAsync(AppDbContext db, Guid orgId, string transpReqNo, IEnumerable<string?> vins)
    {
        static TransportRequestRemoveResult Fail(string code, string error, int status = 400) => new(0, false, code, error, status);

        var no = Key(transpReqNo);
        var picked = vins.Select(Key).Where(v => v.Length > 0).Distinct().ToList();
        if (picked.Count == 0) return Fail("ErrHTC.Sto_TranspReqDtl_Del", "Hãy chọn dữ liệu: chưa chọn xe cần xóa khỏi YCVT.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var req = await db.TransportRequests.FirstOrDefaultAsync(r => r.OrgId == orgId && r.TranspReqNo.ToUpper() == no);
        if (req is null) return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"Không tìm thấy yêu cầu vận chuyển '{no}'.", 404);

        // Bảng này chứa cả YCVT điều chuyển kho (không có cột loại); loại đó có điều kiện chặn riêng ở RearrangeTranspReqMaintenance.
        if (await db.TransportReqCars.AnyAsync(c => c.OrgId == orgId && c.ReqId == req.Id && c.DoNo != null
                && db.StorageRearranges.Any(s => s.OrgId == orgId && s.SCNo.ToUpper() == c.DoNo.ToUpper())))
            return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"'{no}' là YCVT nội bộ theo lệnh điều chuyển, hãy xóa ở màn quản lý YCVT nội bộ.");

        var rows = await db.TransportReqCars.Where(c => c.OrgId == orgId && c.ReqId == req.Id && picked.Contains(c.Vin.ToUpper())).ToListAsync();
        var missing = picked.Except(rows.Select(c => Key(c.Vin))).FirstOrDefault();
        if (missing is not null) return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"VIN '{missing}' không thuộc YCVT '{no}'.", 404);

        // 1. Sto_DlvMinutes: biên bản giao nhận cùng YCVT + VIN, cả hai phía đều chưa từ chối/hủy.
        var dlv = await (from m in db.TranspDlvConfirms
                         join c in db.TranspDlvConfirmCars on m.Id equals c.TranspDlvConfirmId
                         where m.OrgId == orgId && c.OrgId == orgId && m.TranspReqNo != null && m.TranspReqNo.ToUpper() == no && picked.Contains(c.VIN.ToUpper())
                               && m.FDlvMnStatus != "R" && m.FDlvMnStatus != "C" && m.TDlvMnStatus != "R" && m.TDlvMnStatus != "C"
                         select new { m.DlvMinutesNo, c.VIN }).FirstOrDefaultAsync();
        if (dlv is not null)
            return Fail("ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist", $"VIN '{dlv.VIN}' đã có biên bản giao nhận '{dlv.DlvMinutesNo}', không thể xóa khỏi YCVT.");

        // 2. Car_TransportMinutesDetail theo CarId, của bất kỳ biên bản vận chuyển nào.
        var carIds = rows.Select(c => Key(c.CarId)).Where(x => x.Length > 0).ToList();
        var minutes = await (from d in db.TransportMinutesCars
                             join m in db.TransportMinutes on d.MinutesId equals m.Id
                             where d.OrgId == orgId && m.OrgId == orgId && d.DtlStatus != "R" && d.DtlStatus != "C"
                                   && (picked.Contains(d.Vin.ToUpper()) || (d.CarId != null && carIds.Contains(d.CarId.ToUpper())))
                             select new { m.TransportMinutesNo, d.Vin, d.CarId }).ToListAsync();

        // 3. Car_DeliveryOrderDetail đã có DeliveryEndDate (xe đã giao tới đại lý).
        var delivered = await (from d in db.DeliveryOrderCars
                               join h in db.DeliveryOrders on d.DoId equals h.Id
                               where d.OrgId == orgId && h.OrgId == orgId && d.DeliveryEndDate != null
                                     && (picked.Contains(d.Vin.ToUpper()) || (d.CarId != null && carIds.Contains(d.CarId.ToUpper())))
                               select new { h.DoNo, d.Vin, d.CarId, d.DeliveryEndDate }).ToListAsync();

        foreach (var c in rows)
        {
            // Nguồn nối bằng CarId; dòng của app có thể thiếu CarId, khi đó mới so VIN.
            bool SameCar(string? carId, string? vin) => Key(c.CarId).Length > 0 && Key(carId).Length > 0 ? Key(c.CarId) == Key(carId) : Key(c.Vin) == Key(vin);

            if (minutes.FirstOrDefault(m => SameCar(m.CarId, m.Vin)) is { } tm)
                return Fail("ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist", $"VIN '{c.Vin}' đã có biên bản vận chuyển '{tm.TransportMinutesNo}', không thể xóa khỏi YCVT.");

            // Dòng YCVT của app có thể thiếu số lệnh xuất xe: khi đó chỉ tính lần giao từ ngày lập phiếu, để lần giao cũ không chặn nhầm.
            if (delivered.FirstOrDefault(d => SameCar(d.CarId, d.Vin)
                    && (Key(c.DoNo).Length > 0 ? Key(d.DoNo) == Key(c.DoNo) : d.DeliveryEndDate >= req.CreatedDate.Date)) is { } done)
                return Fail("ErrHTC.Car_TransportReqDetail_Del_DeliveryFinished", $"VIN '{c.Vin}' trong lệnh xuất xe '{done.DoNo}' đã giao tới đại lý ngày {done.DeliveryEndDate:dd/MM/yyyy}, không thể xóa khỏi YCVT.");
        }

        db.TransportReqCars.RemoveRange(rows);
        await db.SaveChangesAsync();
        var empty = !await db.TransportReqCars.AnyAsync(c => c.OrgId == orgId && c.ReqId == req.Id);
        if (empty)
        {
            db.TransportRequests.Remove(req);
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return new(rows.Count, empty);
    }
}
