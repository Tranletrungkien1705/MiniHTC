using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Sales;

/// <summary>Xóa xe và in phiếu YCVT nội bộ — port FrmMngRearrangeTranspReq (`btnDelete_Click`, `btnPrint_Click`)
/// và `Sto_TranspReq_Del_New20181119` nhánh STORAGEREARRANGE (Biz.HTC.WH.cs:108634).</summary>
public static class RearrangeTranspReqMaintenance
{
    private sealed record Line(string Vin, string? RefOrdNo, string? ModelCode, string? ColorCode, string? SpecDesc, string? EngineNo);

    private sealed record Doc(long Id, bool InRetrieveStore, string TranspReqNo, string TransporterCode, List<Line> Lines);

    /// <summary>YCVT nội bộ nằm ở hai kho dữ liệu: `TransportRequests` (màn tạo YCVT nội bộ) và `RetrieveRequests` loại StorageRearrange.</summary>
    private static async Task<Doc?> FindAsync(AppDbContext db, Guid orgId, string transpReqNo)
    {
        var key = transpReqNo.Trim().ToUpperInvariant();
        // TransportRequests không có cột loại: chỉ nhận phiếu gắn lệnh điều chuyển, tránh xóa nhầm YCVT của lệnh xuất xe.
        var tr = await db.TransportRequests.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == orgId && r.TranspReqNo.ToUpper() == key
            && db.TransportReqCars.Any(c => c.OrgId == orgId && c.ReqId == r.Id && c.DoNo != null
                && db.StorageRearranges.Any(s => s.OrgId == orgId && s.SCNo.ToUpper() == c.DoNo.ToUpper())));
        if (tr != null)
            return new Doc(tr.Id, false, tr.TranspReqNo, tr.TransporterCode,
                await db.TransportReqCars.Where(c => c.OrgId == orgId && c.ReqId == tr.Id).OrderBy(c => c.Id)
                    .Select(c => new Line(c.Vin, c.DoNo, c.ModelCode, c.ColorCode, c.SpecDesc, c.EngineNo)).ToListAsync());

        var rt = await db.RetrieveRequests.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == orgId
            && r.TranspReqNo.ToUpper() == key && r.TranspReqType == "StorageRearrange");
        if (rt == null) return null;
        return new Doc(rt.Id, true, rt.TranspReqNo, rt.TransporterCode,
            await db.RetrieveReqCars.Where(c => c.OrgId == orgId && c.ReqId == rt.Id).OrderBy(c => c.Id)
                .Select(c => new Line(c.Vin, c.RefOrdNo, null, null, null, null)).ToListAsync());
    }

    /// <summary>Xóa một xe khỏi YCVT; hết xe thì xóa luôn phiếu. Nguồn cho xóa ở mọi trạng thái phiếu (chốt 'P' đã bị bỏ),
    /// chỉ chặn khi còn BBGN hiệu lực hoặc lệnh điều chuyển đã xuất/đã nhận xe.</summary>
    public static async Task<(string? ErrCode, string? ErrMsg, bool RequestDeleted)> DeleteCarAsync(
        AppDbContext db, Guid orgId, string transpReqNo, string vin)
    {
        await using var tx = await db.Database.BeginTransactionAsync();

        var vinKey = vin.Trim().ToUpperInvariant();
        var doc = await FindAsync(db, orgId, transpReqNo);
        var line = doc?.Lines.FirstOrDefault(l => string.Equals(l.Vin, vinKey, StringComparison.OrdinalIgnoreCase));
        if (doc == null || line == null)
            return ("ErrHTC.Sto_TranspReqDtl_Del", $"Không tìm thấy VIN '{vinKey}' trong YCVT nội bộ '{transpReqNo.Trim()}'.", false);

        var reqKey = doc.TranspReqNo.ToUpperInvariant();
        var minutesNo = await (from m in db.TranspDlvConfirms
                               join c in db.TranspDlvConfirmCars on m.Id equals c.TranspDlvConfirmId
                               where m.OrgId == orgId && c.OrgId == orgId
                                   && m.TranspReqNo != null && m.TranspReqNo.ToUpper() == reqKey && c.VIN.ToUpper() == vinKey
                                   && m.FDlvMnStatus != "R" && m.FDlvMnStatus != "C"
                                   && m.TDlvMnStatus != "R" && m.TDlvMnStatus != "C"
                               select m.DlvMinutesNo).FirstOrDefaultAsync();
        if (minutesNo != null)
            return ("ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist",
                $"VIN '{vinKey}' đã có biên bản giao nhận '{minutesNo}' còn hiệu lực, không thể xóa khỏi YCVT.", false);

        var refNo = (line.RefOrdNo ?? "").Trim().ToUpperInvariant();
        var moved = await (from d in db.StorageRearrangeDetails
                           join h in db.StorageRearranges on d.StorageRearrangeId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId && h.SCNo.ToUpper() == refNo && d.VIN.ToUpper() == vinKey
                               && (d.RearrangeEndDate != null || d.RearrangeOutDate != null)
                           select d.Id).AnyAsync();
        if (moved)
            return ("ErrHTC.Sto_RearrangeTranspReqDtl_Del_RearFinished",
                $"VIN '{vinKey}' trong lệnh điều chuyển '{refNo}' đã xuất kho hoặc đã nhận xe, không thể xóa khỏi YCVT.", false);

        int requests;
        if (doc.InRetrieveStore)
        {
            await db.RetrieveReqCars.Where(c => c.OrgId == orgId && c.ReqId == doc.Id && c.Vin.ToUpper() == vinKey).ExecuteDeleteAsync();
            requests = await db.RetrieveRequests.Where(r => r.OrgId == orgId && r.Id == doc.Id
                && !db.RetrieveReqCars.Any(c => c.OrgId == orgId && c.ReqId == r.Id)).ExecuteDeleteAsync();
        }
        else
        {
            await db.TransportReqCars.Where(c => c.OrgId == orgId && c.ReqId == doc.Id && c.Vin.ToUpper() == vinKey).ExecuteDeleteAsync();
            requests = await db.TransportRequests.Where(r => r.OrgId == orgId && r.Id == doc.Id
                && !db.TransportReqCars.Any(c => c.OrgId == orgId && c.ReqId == r.Id)).ExecuteDeleteAsync();
        }

        await tx.CommitAsync();
        return (null, null, requests > 0);
    }

    /// <summary>Nội dung phiếu in: 8 tham số và các cột dữ liệu mà nguồn đưa vào CRRearTransReq (FrmShowReport.cs:1126,
    /// StoRearTranspReq.xml). Trả null khi không có phiếu hoặc phiếu không còn xe.</summary>
    public static async Task<List<Dms40PdfBlock>?> ComposePrintAsync(AppDbContext db, Guid orgId, string transpReqNo)
    {
        var doc = await FindAsync(db, orgId, transpReqNo);
        if (doc == null || doc.Lines.Count == 0) return null;

        var vins = doc.Lines.Select(l => l.Vin.ToUpperInvariant()).ToList();
        var moves = await (from d in db.StorageRearrangeDetails
                           join h in db.StorageRearranges on d.StorageRearrangeId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN.ToUpper())
                           select new { h.SCNo, d.VIN, d.StorageCodeFrom, d.StorageCodeTo, d.ExpectedStartDate, d.ExpectedEndDate }).ToListAsync();
        var masters = await db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == orgId && vins.Contains(v.VIN.ToUpper())).ToListAsync();
        var specCodes = masters.Select(v => v.SpecCode).ToList();
        var specs = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode)).ToListAsync();
        var colors = await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId).ToListAsync();

        static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        static string Dmy(DateTime? v) => v?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

        var rows = new List<string[]> { new[] { "STT", "Loại xe", "Số VIN", "Số máy", "Màu", "Lệnh điều chuyển", "Ngày đi", "Ngày đến" } };
        foreach (var l in doc.Lines)
        {
            var move = moves.FirstOrDefault(m => Same(m.VIN, l.Vin) && Same(m.SCNo, l.RefOrdNo));
            var car = masters.FirstOrDefault(v => Same(v.VIN, l.Vin));
            var model = car?.ModelCode ?? l.ModelCode;
            var colorCode = car?.ColorCode ?? l.ColorCode;
            var spec = specs.FirstOrDefault(s => Same(s.SpecCode, car?.SpecCode))?.SpecDesc ?? l.SpecDesc;
            var color = colors.FirstOrDefault(c => Same(c.ModelCode, model) && Same(c.ColorCode, colorCode))?.ColorExtNameVN;
            rows.Add(new[]
            {
                rows.Count.ToString(CultureInfo.InvariantCulture), $"{model} {spec}".Trim(), l.Vin, car?.EngineNo ?? l.EngineNo ?? "",
                color ?? "", l.RefOrdNo ?? "", Dmy(move?.ExpectedStartDate), Dmy(move?.ExpectedEndDate),
            });
        }

        // Nguồn lấy kho đi/kho đến của dòng xe đầu tiên cho cả phiếu.
        var first = moves.FirstOrDefault(m => Same(m.VIN, doc.Lines[0].Vin) && Same(m.SCNo, doc.Lines[0].RefOrdNo));
        var storages = await db.Storages.AsNoTracking().Where(s => s.OrgId == orgId).ToListAsync();
        var from = storages.FirstOrDefault(s => Same(s.StorageCode, first?.StorageCodeFrom));
        var to = storages.FirstOrDefault(s => Same(s.StorageCode, first?.StorageCodeTo));
        var transporterKey = doc.TransporterCode.ToUpperInvariant();
        var transporter = await db.Transporters.AsNoTracking()
            .FirstOrDefaultAsync(x => x.OrgId == orgId && x.TransporterCode.ToUpper() == transporterKey);

        return new List<Dms40PdfBlock>
        {
            new("YÊU CẦU VẬN TẢI NỘI BỘ", Bold: true, Center: true),
            new("Số: " + doc.TranspReqNo, Center: true),
            new(transporter?.TransporterName ?? "", Lead: "Đơn vị vận tải: "),
            new(transporter?.TransportContractNo ?? "", Lead: "Hợp đồng vận chuyển số: "),
            new(from?.StorageName ?? "", Lead: "Kho đi: "),
            new(from?.StorageAddress ?? "", Lead: "Địa chỉ kho đi: "),
            new(to?.StorageName ?? "", Lead: "Kho đến: "),
            new(to?.StorageAddress ?? "", Lead: "Địa chỉ kho đến: "),
            new("", Rows: rows, Widths: new[] { 7d, 16, 19, 14, 11, 15, 12, 12 },
                RightAlign: new[] { true, false, false, false, false, false, false, false }),
        };
    }
}
