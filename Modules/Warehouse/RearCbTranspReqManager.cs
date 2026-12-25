using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;

namespace MiniHTC.Services;

/// <summary>Dòng xe của YCVT đóng thùng theo lưới chi tiết FrmMngRearCBTranspReq (SalesService.cs:23130-23270).</summary>
public sealed record RearCbTranspReqCar(
    string Vin, string? StoRearCBNo, string? StorageCodeFrom, string? StorageCodeTo,
    DateTime? ExpectedStartDate, DateTime? ExpectedEndDate,
    string? ModelCode, string? SpecCode, string? SpecDesc, string? ActualSpec, string? ActualSpecDesc,
    string? ColorCode, string? ColorExtNameVN, string? EngineNo, string? SerialNo, string? TypeCB, string? LoaiThung,
    string TranspReqDtlStatus, string? TranspReqType, string? CarId, DateTime? LogLUDateTime, string? LogLUBy);

public sealed record RearCbTranspReqDeleteResult(int DeletedCars, bool RequestDeleted, string? Code = null, string? Error = null, int StatusCode = 200);

/// <summary>Quản lý YCVT đóng thùng — FrmMngRearCBTranspReq (2010.HTC): lọc, chi tiết xe, xóa xe/yêu cầu, bản in.</summary>
public static class RearCbTranspReqManager
{
    private const string HeaderType = "StorageRearrCB";

    public static void MapRearCbTranspReqManagerEndpoints(this RouteGroupBuilder g)
    {
        // Sto_TranspReq_Del_New20181119 — ?vin=A&vin=B, form cũ cũng bắt buộc tích chọn xe.
        g.MapDelete("/rearcb-transpreqs/{no}", async (
            string no, [FromQuery(Name = "vin")] string[]? vin, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied != null) return denied;

            var r = await DeleteCarsAsync(db, t.OrgId, no, vin ?? Array.Empty<string>());
            return r.Error is null
                ? Results.Ok(new { transpReqNo = no.Trim().ToUpperInvariant(), deletedCars = r.DeletedCars, requestDeleted = r.RequestDeleted })
                : Results.Json(new { error = r.Error, code = r.Code }, statusCode: r.StatusCode);
        });

        g.MapGet("/rearcb-transpreqs/{no}/print.pdf", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var blocks = await ComposePrintAsync(db, t.OrgId, key);
            return blocks is null
                ? Results.NotFound(new { error = $"Không có dữ liệu để in YCVT đóng thùng '{key}'." })
                : Results.File(Dms40DealerContractPdf.Render(blocks, key), "application/pdf", $"YCVT_DongThung_{key.Replace('/', '_')}.pdf");
        });
    }

    /// <summary>Điều kiện tìm của SearchTranspReq (SalesService.cs:23059-23096): số YCVT và VIN tìm gần đúng, số lệnh khớp đúng.</summary>
    public static IQueryable<RetrieveRequest> ApplySearch(
        IQueryable<RetrieveRequest> query, AppDbContext db, string? transpReqNo, string? vin, string? stoRearCBNo, DateTime? dateFrom, DateTime? dateTo)
    {
        static string Clean(string? s) => (s ?? "").Replace("%", "").Trim().ToUpperInvariant();
        var (no, v, rearNo) = (Clean(transpReqNo), Clean(vin), Clean(stoRearCBNo));
        if (no.Length > 0) query = query.Where(r => r.TranspReqNo.Contains(no));
        if (v.Length > 0) query = query.Where(r => db.RetrieveReqCars.Any(c => c.OrgId == r.OrgId && c.ReqId == r.Id && c.Vin.Contains(v)));
        if (rearNo.Length > 0) query = query.Where(r => db.RetrieveReqCars.Any(c => c.OrgId == r.OrgId && c.ReqId == r.Id && c.RefOrdNo == rearNo));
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

    /// <summary>Nối hồ sơ xe, lệnh đóng thùng, yêu cầu đóng thùng như Sto_TranspReq_GetX_New20181119 (Biz.HTC.WH.cs:175800-175895).</summary>
    public static async Task<List<RearCbTranspReqCar>> LoadCarsAsync(AppDbContext db, Guid orgId, long reqId)
    {
        var cars = await db.RetrieveReqCars.AsNoTracking().Where(c => c.OrgId == orgId && c.ReqId == reqId).OrderBy(c => c.Id).ToListAsync();
        var vins = cars.Select(c => c.Vin).Distinct().ToList();
        var rearNos = cars.Where(c => c.RefOrdNo != null).Select(c => c.RefOrdNo!).Distinct().ToList();

        var masters = (await db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == orgId && vins.Contains(v.VIN)).ToListAsync())
            .ToLookup(v => v.VIN);
        var rears = (await (from d in db.StoRearCBDtls.AsNoTracking()
                            join h in db.StoRearCBs.AsNoTracking() on d.StoRearCBId equals h.Id
                            where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN) && rearNos.Contains(h.StoRearCBNo)
                            select new { h.StoRearCBNo, Dtl = d }).ToListAsync())
            .ToLookup(x => (x.StoRearCBNo, x.Dtl.VIN), x => x.Dtl);
        var crates = (await (from d in db.StoCBReqDtls.AsNoTracking()
                             join h in db.StoCBReqs.AsNoTracking() on d.StoCBReqId equals h.Id
                             where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN) && d.CBReqDtlStatus != "R" && d.CBReqDtlStatus != "C"
                             select new { h.CBReqNo, d.VIN, d.LoaiThung }).ToListAsync())
            .ToLookup(x => (x.CBReqNo, x.VIN), x => x.LoaiThung);

        var found = masters.SelectMany(x => x).ToList();
        var specCodes = found.SelectMany(v => new[] { v.SpecCode, v.ActualSpec }).Where(s => s != null).Select(s => s!).Distinct().ToList();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode)).ToListAsync())
            .ToLookup(s => s.SpecCode, s => s.SpecDesc);
        var colorCodes = found.Where(v => v.ColorCode != null).Select(v => v.ColorCode!).Distinct().ToList();
        var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId && colorCodes.Contains(c.ColorCode)).ToListAsync())
            .ToLookup(c => (c.ModelCode, c.ColorCode), c => c.ColorExtNameVN);

        return cars.Select(c =>
        {
            var cv = masters[c.Vin].FirstOrDefault();
            var src = rears[(c.RefOrdNo ?? "", c.Vin)].FirstOrDefault();
            return new RearCbTranspReqCar(
                c.Vin, c.RefOrdNo, src?.StorageCodeFrom, src?.StorageCodeTo ?? c.StorageCode,
                src?.ExpectedStartDate, src?.ExpectedEndDate,
                cv?.ModelCode, cv?.SpecCode, specs[cv?.SpecCode ?? ""].FirstOrDefault(), cv?.ActualSpec, specs[cv?.ActualSpec ?? ""].FirstOrDefault(),
                cv?.ColorCode, colors[(cv?.ModelCode ?? "", cv?.ColorCode ?? "")].FirstOrDefault(), cv?.EngineNo, cv?.SerialNo,
                cv?.TypeCB == "NONE" ? null : cv?.TypeCB, crates[(src?.CBReqNo ?? "", c.Vin)].FirstOrDefault(),
                c.TranspReqDtlStatus, c.TranspReqType, c.CarId, c.LogLUDateTime, c.LogLUBy);
        }).ToList();
    }

    /// <summary>
    /// Sto_TranspReq_Del_New20181119 (Biz.HTC.WH.cs:108634-109060): xóa được ở mọi trạng thái miễn xe chưa có biên bản giao nhận còn hiệu lực;
    /// hết dòng xe thì xóa luôn yêu cầu.
    /// </summary>
    public static async Task<RearCbTranspReqDeleteResult> DeleteCarsAsync(AppDbContext db, Guid orgId, string transpReqNo, IEnumerable<string> vins)
    {
        static RearCbTranspReqDeleteResult Fail(string code, string error, int status = 400) => new(0, false, code, error, status);

        var no = transpReqNo.Trim().ToUpperInvariant();
        var picked = vins.Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
        if (picked.Count == 0) return Fail("ErrHTC.Sto_TranspReqDtl_Del", "Hãy chọn dữ liệu: chưa chọn xe cần xóa khỏi YCVT.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var req = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == orgId && x.TranspReqNo == no && x.TranspReqType == HeaderType);
        if (req is null) return Fail("ErrHTC.Sto_TranspReqDtl_Del", $"Không tìm thấy YCVT đóng thùng '{no}'.", 404);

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

    /// <summary>Bản in YCVT đóng thùng (btnPrint_Click + StoRearCBTranspReq.xml): kho đi/đến lấy theo xe đầu tiên. Null khi không có dữ liệu.</summary>
    public static async Task<List<Dms40PdfBlock>?> ComposePrintAsync(AppDbContext db, Guid orgId, string transpReqNo)
    {
        var req = await db.RetrieveRequests.AsNoTracking()
            .FirstOrDefaultAsync(x => x.OrgId == orgId && x.TranspReqNo == transpReqNo && x.TranspReqType == HeaderType);
        if (req is null) return null;
        var cars = await LoadCarsAsync(db, orgId, req.Id);
        if (cars.Count == 0) return null;

        var (fromCode, toCode) = (cars[0].StorageCodeFrom, cars[0].StorageCodeTo);
        var storageFrom = await db.Storages.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId && s.StorageCode == fromCode);
        var storageTo = await db.Storages.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId && s.StorageCode == toCode);
        var transporter = await db.Transporters.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.TransporterCode == req.TransporterCode);

        static string Day(DateTime? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
        static string Lines(params string?[] parts) => string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

        var rows = new List<string[]> { new[] { "STT", "Loại xe\nĐặc tả\nMô tả thực tế", "Màu", "VIN\nSố máy", "Loại thùng", "Số lệnh đóng thùng", "Ngày vận tải\nNgày nhận dự kiến" } };
        rows.AddRange(cars.Select((c, i) => new[]
        {
            (i + 1).ToString(CultureInfo.InvariantCulture), Lines(c.ModelCode, c.SpecDesc, c.ActualSpecDesc), c.ColorExtNameVN ?? "", Lines(c.Vin, c.EngineNo),
            c.LoaiThung ?? "", c.StoRearCBNo ?? "", Lines(Day(c.ExpectedStartDate), Day(c.ExpectedEndDate)),
        }));

        return new List<Dms40PdfBlock>
        {
            new("YÊU CẦU VẬN TẢI ĐÓNG THÙNG", Bold: true, Center: true),
            new("Số: " + req.TranspReqNo, Center: true),
            new(transporter?.TransporterName ?? "", Lead: "Đơn vị vận tải: "),
            new(transporter?.TransportContractNo ?? "", Lead: "Số hợp đồng: "),
            new(storageFrom?.StorageName ?? "", Lead: "Kho xuất: "),
            new(storageFrom?.StorageAddress ?? "", Lead: "Địa chỉ: "),
            new(storageTo?.StorageName ?? "", Lead: "Kho đến: "),
            new(storageTo?.StorageAddress ?? "", Lead: "Địa chỉ: "),
            new("", Rows: rows, Widths: new[] { 6d, 24, 11, 26, 11, 15, 16 }, RightAlign: new bool[7]),
        };
    }
}
