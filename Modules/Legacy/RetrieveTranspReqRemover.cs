using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

public sealed record RetrieveTranspReqRemoveResult(int DeletedCars, bool RequestDeleted, string? Code = null, string? Error = null, int StatusCode = 200);

/// <summary>Xóa xe khỏi YCVT thu hồi — FrmMngRetrieveTransReq.btnDelete_Click và Sto_TranspReq_Del_New20181119
/// nhánh CARRETRIEVE (Biz.HTC.WH.cs:108634-109085).</summary>
public static class RetrieveTranspReqRemover
{
    /// <summary>Nguồn cho xóa ở mọi trạng thái phiếu (chốt 'P' đã bị bỏ), chỉ chặn khi còn BBGN hiệu lực hoặc lệnh thu hồi
    /// đã giao/đã nhận xe; hết xe thì xóa luôn phiếu.</summary>
    public static async Task<RetrieveTranspReqRemoveResult> RemoveCarsAsync(AppDbContext db, Guid orgId, string transpReqNo, IEnumerable<string?> vins)
    {
        static RetrieveTranspReqRemoveResult Fail(string code, string error, int status = 400) => new(0, false, code, error, status);
        static bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        var no = transpReqNo.Trim().ToUpperInvariant();
        var picked = vins.Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
        if (picked.Count == 0) return Fail("ErrHTC.Sto_TranspReqDtl_Del", "Hãy chọn dữ liệu: chưa chọn xe cần xóa khỏi YCVT.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var req = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == orgId && x.TranspReqNo == no && x.TranspReqType == "Retrieve");
        if (req is null) return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"Không tìm thấy YCVT thu hồi '{no}'.", 404);

        var rows = await db.RetrieveReqCars.Where(c => c.OrgId == orgId && c.ReqId == req.Id && picked.Contains(c.Vin)).ToListAsync();
        var missing = picked.Except(rows.Select(c => c.Vin)).FirstOrDefault();
        if (missing is not null) return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"VIN '{missing}' không thuộc YCVT '{no}'.", 404);

        var minutes = await (from m in db.TranspDlvConfirms
                             join c in db.TranspDlvConfirmCars on m.Id equals c.TranspDlvConfirmId
                             where m.OrgId == orgId && c.OrgId == orgId && m.TranspReqNo != null && m.TranspReqNo.ToUpper() == no && picked.Contains(c.VIN)
                                   && m.FDlvMnStatus != "R" && m.FDlvMnStatus != "C" && m.TDlvMnStatus != "R" && m.TDlvMnStatus != "C"
                             select new { m.DlvMinutesNo, c.VIN }).FirstOrDefaultAsync();
        if (minutes is not null)
            return Fail("ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist", $"VIN '{minutes.VIN}' đã có biên bản giao nhận '{minutes.DlvMinutesNo}', không thể xóa khỏi YCVT.");

        var carIds = rows.Where(c => c.CarId != null).Select(c => c.CarId!).ToList();
        var moved = await db.CarRetrieves.AsNoTracking()
            .Where(r => r.OrgId == orgId && (r.RetrieveOutDate != null || r.RetrieveEndDate != null)
                && (picked.Contains(r.Vin) || (r.CarId != null && carIds.Contains(r.CarId))))
            .ToListAsync();
        foreach (var c in rows)
        {
            // Dòng YCVT của app có thể thiếu số lệnh thu hồi: khi đó chỉ tính lần giao/nhận từ ngày lập phiếu, để lần thu hồi cũ không chặn nhầm.
            var done = moved.FirstOrDefault(r => (Same(r.Vin, c.Vin) || Same(r.CarId, c.CarId))
                && (string.IsNullOrWhiteSpace(c.RefOrdNo)
                    ? r.RetrieveOutDate >= req.CreatedDate.Date || r.RetrieveEndDate >= req.CreatedDate.Date
                    : Same(r.RetrieveOrderNo, c.RefOrdNo)));
            if (done is not null)
                return Fail("ErrHTC.Sto_TranspReqDtl_RetrieveFinished", $"VIN '{c.Vin}' trong lệnh thu hồi '{done.RetrieveOrderNo}' đã giao hoặc đã nhận xe, không thể xóa YCVT thu hồi.");
        }

        db.RetrieveReqCars.RemoveRange(rows);
        await db.SaveChangesAsync();
        var empty = !await db.RetrieveReqCars.AnyAsync(c => c.OrgId == orgId && c.ReqId == req.Id);
        if (empty)
        {
            db.RetrieveRequests.Remove(req);
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return new(rows.Count, empty);
    }
}
