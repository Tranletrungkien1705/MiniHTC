using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Bảng kê hóa đơn theo xe (Car_InvoiceList/Car_InvoiceListDetail) tự sinh khi duyệt và tự gỡ khi hủy hóa đơn HTC —
/// port khối "dt_Car_InvoiceList" của VAT_HTCInvoiceApproveX (2010.HTC BizHTC.HDDTIntergration.cs:5694-5955).
/// Mã bảng kê = mã hóa đơn. Có hai bộ bảng: EF (InvoiceLists/InvoiceLines) và SQL của module Tài chính (Fin_Car_InvoiceList*).
/// Nơi gọi phải mở sẵn transaction.
/// </summary>
public static class HtcInvoiceCarList
{
    public sealed record Car(string CarId, string Vin);

    /// <summary>Dòng bảng kê đang có; FromInvoice = mã bảng kê là mã một hóa đơn gốc/thay thế.</summary>
    public sealed record Listed(string? CarId, string? Vin, bool FromInvoice);

    private static string Std(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>Chỉ hóa đơn gốc và thay thế có bảng kê. Loại nguồn trống (dữ liệu cũ của app) là hóa đơn gốc, trừ khi có loại điều chỉnh.</summary>
    public static bool HasList(string? sourceInvoiceCode, string? invoiceAdjType)
        => Std(sourceInvoiceCode) switch
        {
            HtcInvoiceImportRules.Root or HtcInvoiceImportRules.Replace => true,
            "" => Std(invoiceAdjType) is "" or HtcInvoiceImportRules.Normal,
            _ => false
        };

    private static bool Same(Car c, Listed l) => Std(l.CarId) == Std(c.CarId) || Std(l.Vin) == Std(c.Vin);

    /// <summary>
    /// Đủ số xe đã nằm trong bảng kê sinh từ hóa đơn thì không làm gì; ngược lại tạo đầu bảng kê (nếu chưa có)
    /// và thêm các xe chưa thuộc bảng kê nào.
    /// </summary>
    public static (bool CreateHeader, List<Car> Add) Plan(
        int detailCount, IReadOnlyCollection<Car> cars, IReadOnlyCollection<Listed> listed, bool headerExists)
    {
        if (listed.Count(l => l.FromInvoice && cars.Any(c => Same(c, l))) >= detailCount)
            return (false, new List<Car>());
        return (!headerExists, cars.Where(c => !listed.Any(l => Same(c, l))).ToList());
    }

    // ===== Bộ EF: VatInvoice → InvoiceList/InvoiceLine =====

    public static async Task ApproveAsync(AppDbContext db, VatInvoice inv)
    {
        if (!HasList(inv.SourceInvoiceCode, inv.InvoiceAdjType)) return;
        var details = await db.VatInvoiceCars
            .Where(c => c.OrgId == inv.OrgId && c.VatInvoiceId == inv.Id && c.HTCStatusDetail != "R" && c.HTCStatusDetail != "C")
            .Select(c => c.VIN).ToListAsync();
        var cars = await LoadCarsAsync(db, inv.OrgId, details);
        var lines = await FindLinesAsync(db, inv.OrgId, cars);
        var codes = lines.Where(l => l.InvoiceListCode != null).Select(l => l.InvoiceListCode!).Distinct().ToList();
        var fromInvoice = (await db.VatInvoices.Where(v => v.OrgId == inv.OrgId && codes.Contains(v.HTCInvoiceCode))
                .Select(v => new { v.HTCInvoiceCode, v.SourceInvoiceCode, v.InvoiceAdjType }).ToListAsync())
            .Where(v => HasList(v.SourceInvoiceCode, v.InvoiceAdjType)).Select(v => v.HTCInvoiceCode).ToHashSet();
        var header = await db.InvoiceLists.FirstOrDefaultAsync(l => l.OrgId == inv.OrgId && l.InvoiceListCode == inv.HTCInvoiceCode);

        var (createHeader, add) = Plan(details.Count, cars,
            lines.Select(l => new Listed(l.CarId, l.Vin, l.InvoiceListCode != null && fromInvoice.Contains(l.InvoiceListCode))).ToList(),
            header is not null);
        if (createHeader)
        {
            header = new InvoiceList
            {
                OrgId = inv.OrgId, InvoiceListCode = inv.HTCInvoiceCode,
                CreatedDate = inv.CreatedDate ?? inv.CreatedAt, CreatedBy = inv.CreatedBy
            };
            db.InvoiceLists.Add(header);
            await db.SaveChangesAsync();   // cần Id cho ListId
        }
        foreach (var c in add)
            db.InvoiceLines.Add(new InvoiceLine
            {
                OrgId = inv.OrgId, ListId = header!.Id, InvoiceListCode = header.InvoiceListCode, CarId = c.CarId, Vin = c.Vin,
                InvoiceNo = inv.HTCInvoiceNo, InvoiceDate = inv.HTCInvoiceDate, DealerCode = inv.DealerCode, InvoiceDealerCode = inv.DealerCode
            });
        await db.SaveChangesAsync();
    }

    /// <summary>Gỡ mọi xe của hóa đơn khỏi bảng kê, rồi xóa bảng kê không còn xe.</summary>
    public static async Task RemoveAsync(AppDbContext db, VatInvoice inv)
    {
        var vins = await db.VatInvoiceCars.Where(c => c.OrgId == inv.OrgId && c.VatInvoiceId == inv.Id).Select(c => c.VIN).ToListAsync();
        var lines = await FindLinesAsync(db, inv.OrgId, await LoadCarsAsync(db, inv.OrgId, vins));
        var listIds = lines.Select(l => l.ListId).Distinct().ToList();
        db.InvoiceLines.RemoveRange(lines);
        await db.SaveChangesAsync();
        db.InvoiceLists.RemoveRange(await db.InvoiceLists
            .Where(h => h.OrgId == inv.OrgId && listIds.Contains(h.Id) && !db.InvoiceLines.Any(l => l.OrgId == h.OrgId && l.ListId == h.Id))
            .ToListAsync());
        await db.SaveChangesAsync();
    }

    // Nguồn inner join Car_Car: VIN không có trong danh mục xe thì bỏ qua. Xe chưa có CarId dùng VIN như các màn khác của app.
    private static async Task<List<Car>> LoadCarsAsync(AppDbContext db, Guid orgId, List<string> vins)
    {
        var keys = vins.Select(Std).Where(v => v.Length > 0).Distinct().ToList();
        return (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && keys.Contains(c.VIN.ToUpper()))
                .OrderBy(c => c.Id).Select(c => new { c.VIN, c.CarId }).ToListAsync())
            .DistinctBy(c => Std(c.VIN)).Select(c => ToCar(c.VIN, c.CarId)).ToList();
    }

    private static Car ToCar(string vin, string? carId) => new(string.IsNullOrWhiteSpace(carId) ? Std(vin) : carId.Trim(), Std(vin));

    private static Task<List<InvoiceLine>> FindLinesAsync(AppDbContext db, Guid orgId, List<Car> cars)
    {
        var ids = cars.Select(c => Std(c.CarId)).ToList();
        var vins = cars.Select(c => c.Vin).ToList();
        return db.InvoiceLines
            .Where(l => l.OrgId == orgId && ((l.CarId != null && ids.Contains(l.CarId.ToUpper())) || vins.Contains(l.Vin.ToUpper())))
            .ToListAsync();
    }

    // ===== Bộ SQL: Fin_VAT_HTCInvoice → Fin_Car_InvoiceList/Fin_Car_InvoiceListDetail (schema do Wave 6 tạo) =====

    private const string FinMatch = "(UPPER(d.CarId) = @cid OR UPPER(d.VIN) = @vin)";

    public static async Task ApproveFinAsync(DbConnection conn, DbTransaction tx, Guid orgId, string invoiceCode, string now, string actor)
    {
        var inv = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
            "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", invoiceCode));
        if (inv is null || !HasList(S(inv, "SourceInvoiceCode"), S(inv, "InvoiceAdjType"))) return;

        var (detailCount, cars) = await LoadFinCarsAsync(conn, tx, orgId, invoiceCode, " AND HTCStatusDetail NOT IN ('R','C')");
        var listed = new List<Listed>();
        foreach (var c in cars)
            foreach (var r in await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx, $@"
                SELECT d.CarId, d.VIN, h.HTCInvoiceCode, h.SourceInvoiceCode, h.InvoiceAdjType
                FROM Fin_Car_InvoiceListDetail d
                LEFT JOIN Fin_VAT_HTCInvoice h ON UPPER(h.HTCInvoiceCode) = UPPER(d.InvoiceListCode)
                WHERE {FinMatch}", ("@cid", Std(c.CarId)), ("@vin", c.Vin)))
                listed.Add(new Listed(S(r, "CarId"), S(r, "VIN"),
                    S(r, "HTCInvoiceCode").Length > 0 && HasList(S(r, "SourceInvoiceCode"), S(r, "InvoiceAdjType"))));

        // API bảng kê tra mã theo chữ hoa.
        var listCode = Std(invoiceCode);
        var header = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
            "SELECT InvoiceListCode FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c", ("@c", listCode));

        var (createHeader, add) = Plan(detailCount, cars, listed, header is not null);
        if (createHeader)
            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_Car_InvoiceList (InvoiceListCode, CreatedDate, CreatedBy, FlagActive, LogLUDateTime, LogLUBy)
                VALUES (@c, @cd, @cb, '1', @now, @by)",
                ("@c", listCode), ("@cd", S(inv, "CreatedDate")), ("@cb", S(inv, "CreatedBy")), ("@now", now), ("@by", actor));
        foreach (var c in add)
            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_Car_InvoiceListDetail
                (CarId, VIN, InvoiceListCode, InvoiceNo, InvoiceDate, InvoiceDealerCode, FlagActive, LogLUDateTime, LogLUBy)
                VALUES (@cid, @vin, @c, @no, @dt, @dl, '1', @now, @by)",
                ("@cid", c.CarId), ("@vin", c.Vin), ("@c", listCode), ("@no", S(inv, "HTCInvoiceNo")),
                ("@dt", S(inv, "HTCInvoiceDate")), ("@dl", S(inv, "DealerCode")), ("@now", now), ("@by", actor));
    }

    /// <summary>Gỡ mọi xe của hóa đơn khỏi bảng kê, rồi xóa bảng kê không còn xe.</summary>
    public static async Task RemoveFinAsync(DbConnection conn, DbTransaction tx, Guid orgId, string invoiceCode)
    {
        var (_, cars) = await LoadFinCarsAsync(conn, tx, orgId, invoiceCode, "");
        var listCodes = new HashSet<string>();
        foreach (var c in cars)
        {
            var rows = await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx,
                $"SELECT d.Id, d.InvoiceListCode FROM Fin_Car_InvoiceListDetail d WHERE {FinMatch}", ("@cid", Std(c.CarId)), ("@vin", c.Vin));
            foreach (var r in rows)
            {
                listCodes.Add(S(r, "InvoiceListCode"));
                await FinanceModuleEndpoints.ExecTxAsync(conn, tx, "DELETE FROM Fin_Car_InvoiceListDetail WHERE Id = @id", ("@id", r["Id"]));
            }
        }
        foreach (var code in listCodes)
            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                DELETE FROM Fin_Car_InvoiceList WHERE InvoiceListCode = @c
                  AND NOT EXISTS (SELECT 1 FROM Fin_Car_InvoiceListDetail d WHERE d.InvoiceListCode = @c)", ("@c", code));
    }

    private static async Task<(int DetailCount, List<Car> Cars)> LoadFinCarsAsync(
        DbConnection conn, DbTransaction tx, Guid orgId, string invoiceCode, string statusFilter)
    {
        var details = await FinanceModuleEndpoints.QueryRowsTxAsync(conn, tx,
            "SELECT VIN FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @c AND IsDeviceRow = 0" + statusFilter, ("@c", invoiceCode));
        var cars = new List<Car>();
        foreach (var vin in details.Select(d => Std(S(d, "VIN"))).Where(v => v.Length > 0).Distinct())
        {
            var car = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
                "SELECT \"CarId\" FROM \"CarVinMasters\" WHERE \"OrgId\" = @org AND UPPER(\"VIN\") = @vin ORDER BY \"Id\" LIMIT 1",
                ("@org", orgId), ("@vin", vin));
            if (car is not null) cars.Add(ToCar(vin, S(car, "CarId")));
        }
        return (details.Count, cars);
    }

    private static string S(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.S(row, key);
}
