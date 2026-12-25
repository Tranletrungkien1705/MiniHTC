using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;

namespace MiniHTC.Services;

/// <summary>Dòng xe của lệnh đóng thùng theo lưới chi tiết FrmMngRearCBSC (SalesService.cs:28165-28260).</summary>
public sealed record RearCbOrderCar(
    long Id, string VIN, string? SpecCode, string? EngineNo, string? ColorCode, string? StorageCodeFrom, string? StorageCodeTo,
    DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? CBReqNo, string? TenLoaiThung, string? Remark, string RearCBDtlStatus,
    DateTime? RearCBOutDate, DateTime? RearCBEndDate, DateTime? ConfirmDate, string? ConfirmBy,
    string? ModelCode, string? SpecDesc, string? ActualSpec, string? ActualSpecDesc, string? ColorExtNameVN, string? ColorIntNameVN,
    string? SerialNo, string? TypeCB, DateTime? InspectionDate, string? LoaiThung, string? CBReqDtlStatus);

public sealed record RearCbOrderCarUpdateDto(DateTime? ExpectedEndDate, string? Remark);

public sealed record RearCbOrderUpdateResult(StoRearCBDtl? Car, string? Code = null, string? Error = null, int StatusCode = 200);

/// <summary>Quản lý lệnh đóng thùng — FrmMngRearCBSC (2010.HTC): chi tiết xe, cập nhật từng xe, bản in.</summary>
public static class RearCbOrderManager
{
    public static void MapRearCbOrderManagerEndpoints(this RouteGroupBuilder g)
    {
        // Form cũ gọi StorageRearCBDetailUpdate lần lượt từng xe, mỗi xe một giao dịch.
        g.MapPut("/rearcb-sc/{no}/cars/{vin}", async (
            string no, string vin, RearCbOrderCarUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var denied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (denied != null) return denied;

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";
            var r = await UpdateCarAsync(db, t.OrgId, no, vin, dto.ExpectedEndDate, dto.Remark, who);
            return r.Car is { } car
                ? Results.Ok(new { stoRearCBNo = no.Trim().ToUpperInvariant(), car.VIN, car.ExpectedEndDate, car.Remark, car.ConfirmDate, car.ConfirmBy })
                : Results.Json(new { error = r.Error, code = r.Code }, statusCode: r.StatusCode);
        });

        g.MapGet("/rearcb-sc/{no}/print.pdf", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var blocks = await ComposePrintAsync(db, t.OrgId, key);
            return blocks is null
                ? Results.NotFound(new { error = $"Không có dữ liệu để in lệnh đóng thùng '{key}'." })
                : Results.File(Dms40DealerContractPdf.Render(blocks, key), "application/pdf", $"LenhDongThung_{key.Replace('/', '_')}.pdf");
        });
    }

    /// <summary>Nối hồ sơ xe và yêu cầu đóng thùng như Sto_RearrangeCB_GetX_New20181119 (Biz.HTC.WH.cs:114520-114548).</summary>
    public static async Task<List<RearCbOrderCar>> LoadCarsAsync(AppDbContext db, Guid orgId, long orderId)
    {
        var dtls = await db.StoRearCBDtls.AsNoTracking().Where(d => d.OrgId == orgId && d.StoRearCBId == orderId).OrderBy(d => d.Id).ToListAsync();
        var vins = dtls.Select(d => d.VIN).Distinct().ToList();

        var masters = (await db.CarVinMasters.AsNoTracking().Where(v => v.OrgId == orgId && vins.Contains(v.VIN)).ToListAsync())
            .ToLookup(v => v.VIN);
        var requests = (await (from d in db.StoCBReqDtls.AsNoTracking()
                               join h in db.StoCBReqs.AsNoTracking() on d.StoCBReqId equals h.Id
                               where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN) && d.CBReqDtlStatus != "R" && d.CBReqDtlStatus != "C"
                               select new { h.CBReqNo, Dtl = d }).ToListAsync())
            .ToLookup(x => (x.CBReqNo, x.Dtl.VIN, x.Dtl.StorageCodeFrom ?? ""), x => x.Dtl);

        var found = masters.SelectMany(x => x).ToList();
        var specCodes = dtls.Select(d => d.SpecCode).Concat(found.SelectMany(v => new[] { v.SpecCode, v.ActualSpec }))
            .Where(s => s != null).Select(s => s!).Distinct().ToList();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode)).ToListAsync())
            .ToLookup(s => s.SpecCode, s => s.SpecDesc);
        var models = found.Where(v => v.ModelCode != null).Select(v => v.ModelCode!).Distinct().ToList();
        var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId && models.Contains(c.ModelCode)).ToListAsync())
            .ToLookup(c => (c.ModelCode, c.ColorCode));

        return dtls.Select(d =>
        {
            var cv = masters[d.VIN].FirstOrDefault();
            var req = requests[(d.CBReqNo ?? "", d.VIN, d.StorageCodeFrom ?? "")].FirstOrDefault();
            var specCode = d.SpecCode ?? cv?.SpecCode;
            var colorCode = d.ColorCode ?? cv?.ColorCode;
            var color = colors[(cv?.ModelCode ?? "", colorCode ?? "")].FirstOrDefault();
            return new RearCbOrderCar(
                d.Id, d.VIN, specCode, d.EngineNo ?? cv?.EngineNo, colorCode, d.StorageCodeFrom, d.StorageCodeTo,
                d.ExpectedStartDate, d.ExpectedEndDate, d.CBReqNo, d.TenLoaiThung, d.Remark, d.RearCBDtlStatus,
                d.RearCBOutDate, d.RearCBEndDate, d.ConfirmDate, d.ConfirmBy,
                cv?.ModelCode, specs[specCode ?? ""].FirstOrDefault(), cv?.ActualSpec, specs[cv?.ActualSpec ?? ""].FirstOrDefault(),
                color?.ColorExtNameVN, color?.ColorIntNameVN,
                cv?.SerialNo, cv?.TypeCB, cv?.InspectionDate, req?.LoaiThung, req?.CBReqDtlStatus);
        }).ToList();
    }

    /// <summary>
    /// StorageRearCBDetailUpdate_New20181119 (Biz.HTC.WH.cs:115408-115560): ghi ngày giao xe dự kiến, ghi chú và dấu xác nhận;
    /// nguồn không xét trạng thái lệnh.
    /// </summary>
    public static async Task<RearCbOrderUpdateResult> UpdateCarAsync(
        AppDbContext db, Guid orgId, string stoRearCBNo, string vin, DateTime? expectedEndDate, string? remark, string who)
    {
        const string BadDate = "ErrHTC.StorageStorageRearrangeDetailUpdate_InvalidExpectedEndDate";
        var no = stoRearCBNo.Trim().ToUpperInvariant();
        var v = vin.Trim().ToUpperInvariant();

        var car = await (from d in db.StoRearCBDtls
                         join h in db.StoRearCBs on d.StoRearCBId equals h.Id
                         where d.OrgId == orgId && h.OrgId == orgId && h.StoRearCBNo == no && d.VIN == v
                         select d).FirstOrDefaultAsync();
        if (car is null)
            return new(null, "ErrHTC.StorageStorageRearrangeDetailUpdate_StorageRearrangeDetailNotFound", $"VIN '{v}' không có trong lệnh đóng thùng '{no}'.", 404);

        // Ngày trống trong nguồn thành 0001-01-01 nên cũng bị chặn; khoảng 1900-2100 theo StandardizeDate (Utils.cs:430).
        if (expectedEndDate?.Date is not { } end || end < new DateTime(1900, 1, 1) || end > new DateTime(2100, 1, 1))
            return new(null, BadDate, $"Ngày giao xe dự kiến không hợp lệ cho VIN '{v}'.", 400);
        if (car.ExpectedStartDate is not { } start)
            return new(null, BadDate, $"VIN '{v}' chưa có ngày vận tải nên không cập nhật được ngày giao xe dự kiến.", 400);
        if (start.Date > end)
            return new(null, BadDate, $"Ngày giao xe dự kiến ({end:dd/MM/yyyy}) nhỏ hơn ngày vận tải ({start:dd/MM/yyyy}) của VIN '{v}'.", 400);

        car.ExpectedEndDate = end;
        car.Remark = remark;
        car.ConfirmDate = DateTime.Today;
        car.ConfirmBy = who;
        await db.SaveChangesAsync();
        return new(car);
    }

    /// <summary>Bản in lệnh đóng thùng (btnPrint_Click + RearCBRpt.xml): kho đến lấy theo xe đầu tiên. Null khi không có dữ liệu.</summary>
    public static async Task<List<Dms40PdfBlock>?> ComposePrintAsync(AppDbContext db, Guid orgId, string stoRearCBNo)
    {
        var order = await db.StoRearCBs.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.StoRearCBNo == stoRearCBNo);
        if (order is null) return null;
        var cars = await LoadCarsAsync(db, orgId, order.Id);
        if (cars.Count == 0) return null;

        var toCode = cars[0].StorageCodeTo;
        var storageTo = await db.Storages.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == orgId && s.StorageCode == toCode);

        static string Day(DateTime? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
        static string Lines(params string?[] parts) => string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

        var rows = new List<string[]> { new[] { "STT", "Mã model\nMô tả\nMô tả thực tế", "Màu", "VIN\nSố máy", "Loại thùng", "Kho xuất", "Ngày vận tải", "Ghi chú" } };
        rows.AddRange(cars.Select((c, i) => new[]
        {
            (i + 1).ToString(CultureInfo.InvariantCulture), Lines(c.ModelCode, c.SpecDesc, c.ActualSpecDesc), c.ColorExtNameVN ?? "", Lines(c.VIN, c.EngineNo),
            c.LoaiThung ?? "", c.StorageCodeFrom ?? "", Day(c.ExpectedStartDate), c.Remark ?? "",
        }));

        return new List<Dms40PdfBlock>
        {
            new("LỆNH ĐÓNG THÙNG", Bold: true, Center: true),
            new("Số: " + order.StoRearCBNo, Center: true),
            new(Day(order.CreatedDate), Lead: "Ngày tạo: "),
            new(Lines(toCode, storageTo?.StorageName).Replace("\n", " - "), Lead: "Kho đến: "),
            new(storageTo?.StorageAddress ?? "", Lead: "Địa chỉ giao hàng: "),
            new("", Rows: rows, Widths: new[] { 6d, 22, 10, 24, 10, 9, 11, 8 }, RightAlign: new bool[8]),
        };
    }
}
