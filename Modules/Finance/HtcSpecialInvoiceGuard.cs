using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

public sealed record HtcSpecialInvoiceError(string Code, string Message);

/// <summary>
/// Kiểm đại lý và từng xe trước khi lập hóa đơn đặc biệt HTC, port `VAT_HTCInvoiceCreate_Special`
/// (2010.HTC DataWH/Biz.HTC.WH.cs:117634-117851; bản 20190816 ở BizHTC.HDDTIntergration.cs:8329 giống vậy, chỉ khác là luật trùng hóa đơn áp cho hóa đơn thay thế).
/// Hóa đơn HTC/TCG và đề nghị giấy tờ trong app đều có hai bộ bảng nên phải tra cả hai.
/// </summary>
public static class HtcSpecialInvoiceGuard
{
    private const string Fn = "ErrHTC.VAT_HTCInvoiceCreate_Special_";
    private const string HrCkd = "HR-CKD";
    private static readonly List<string> InvoiceAlive = ["P", "F", "A"];
    private static readonly List<string> DocReqApproved = ["A1", "A2", "F"];

    /// <summary>Không lỗi thì trả giá xe xuất hóa đơn (`Car_Car.UnitPriceActual`) theo VIN viết hoa.</summary>
    public static async Task<(HtcSpecialInvoiceError? Error, Dictionary<string, decimal?> Prices)> CheckAsync(
        AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, string dealerCode, IEnumerable<string> vinInputs)
    {
        var prices = new Dictionary<string, decimal?>();
        (HtcSpecialInvoiceError?, Dictionary<string, decimal?>) Fail(string code, string message) => (new(code, message), prices);

        var dealer = Code(dealerCode);
        var master = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dealer);
        if (master is null) return Fail("ErrHTC.CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealer}'.");
        // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
        if ((string.IsNullOrWhiteSpace(master.FlagActive) ? master.Status : master.FlagActive) != "1")
            return Fail("ErrHTC.CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{dealer}' đã ngừng hoạt động.");

        var vins = vinInputs.Select(Code).ToList();
        var rows = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && (vins.Contains(c.VIN.ToUpper()) || (c.MappedVin != null && vins.Contains(c.MappedVin.ToUpper()))))
            .OrderBy(c => c.Id).ToListAsync();
        foreach (var vin in vins)
        {
            var vinRow = rows.FirstOrDefault(c => Code(c.VIN) == vin);
            if (vinRow is null) return Fail("ErrHTC.CommonAppData_CarVINNotFound", $"Không tìm thấy xe có số VIN '{vin}'.");

            var car = rows.Where(c => MappedVin(c) == vin).OrderByDescending(c => Code(c.MappedVin) == vin).FirstOrDefault();
            if (car is null) return Fail(Fn + "VINUnMap", $"Số VIN '{vin}' chưa được map với xe nào.");
            if (Code(car.DealerCode) != dealer)
                return Fail(Fn + "InvalidDealerCode", $"Xe VIN '{vin}' thuộc đại lý '{car.DealerCode}', không khớp đại lý '{dealer}' trên hóa đơn.");
            prices[vin] = car.UnitPriceActual;

            if (await FindHtcInvoiceAsync(db, conn, tx, orgId, vin) is { } invoiceCode)
                return Fail(Fn + "ExistHTCInvoice", $"Số VIN '{vin}' đã có hóa đơn HTC '{invoiceCode}' đang hiệu lực.");

            if (Code(vinRow.ModelCode) == HrCkd)
            {
                // Màn cập nhật hóa đơn nhà máy của app có đường chỉ ghi vào CarVinInvoiceInfos.
                if (string.IsNullOrWhiteSpace(vinRow.InvoiceNoFactory) && !await db.CarVinInvoiceInfos.AnyAsync(x =>
                        x.OrgId == orgId && x.VIN.ToUpper() == vin && x.InvoiceNoFactory != null && x.InvoiceNoFactory.Trim() != ""))
                    return Fail("ErrHTC.VAT_HTCnvoiceCreate_Special_InvalidDetail_SpecCKD_InvoiceNoFactoryNotNull", // chính tả của nguồn
                        $"Xe {HrCkd} VIN '{vin}' chưa có số hóa đơn nhà máy.");
            }
            else if (!await HasTcgInvoiceAsync(db, conn, tx, orgId, vin))
                return Fail(Fn + "TCGInvoiceNotExist", $"Xe VIN '{vin}' chưa có hóa đơn TCG đã duyệt.");

            if (!await HasDocReqAsync(db, orgId, vin, Code(car.CarId)))
                return Fail(Fn + "CarDocReqNotExist", $"Xe VIN '{vin}' chưa có đề nghị giấy tờ đã duyệt (A1, A2 hoặc F).");
        }
        return (null, prices);
    }

    internal static async Task<string?> FindHtcInvoiceAsync(AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, string vin)
    {
        var fin = await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
            "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE UPPER(VIN) = @v AND HTCStatusDetail IN ('P','F','A') AND IsDeviceRow = 0 LIMIT 1",
            ("@v", vin));
        if (fin is not null) return FinanceModuleEndpoints.S(fin, "HTCInvoiceCode");
        // Hóa đơn gốc bị thay thế ở bộ bảng này chỉ đổi trạng thái đầu hóa đơn nên phải xét cả đầu lẫn dòng.
        return await (from d in db.VatInvoiceCars
                      join h in db.VatInvoices on d.VatInvoiceId equals h.Id
                      where d.OrgId == orgId && h.OrgId == orgId && d.VIN.ToUpper() == vin
                          && InvoiceAlive.Contains(d.HTCStatusDetail) && h.VatHTCStatus != "R" && h.VatHTCStatus != "C"
                      select h.HTCInvoiceCode).FirstOrDefaultAsync();
    }

    private static async Task<bool> HasTcgInvoiceAsync(AppDbContext db, DbConnection conn, DbTransaction tx, Guid orgId, string vin)
        => await FinanceModuleEndpoints.QuerySingleTxAsync(conn, tx,
               "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoiceDetail WHERE UPPER(VIN) = @v AND TCGStatusDetail NOT IN ('R','C','P') LIMIT 1",
               ("@v", vin)) is not null
           || await db.VatTcgInvoiceDetails.AnyAsync(d => d.OrgId == orgId && d.VIN.ToUpper() == vin
               && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C" && d.TCGStatusDetail != "P");

    /// <summary>Đề nghị TCG nằm ở bảng riêng trong nguồn (Car_DocReqTCGList) nên không tính.</summary>
    private static async Task<bool> HasDocReqAsync(AppDbContext db, Guid orgId, string vin, string carId)
        => await (from d in db.DocReqCars
                  join h in db.DocReqs on d.DocReqId equals h.Id
                  where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG"
                      && d.Vin.ToUpper() == vin && DocReqApproved.Contains(d.DRDtlStatus)
                  select d.Id).AnyAsync()
           // Bộ bảng thứ hai chỉ có một cột chứa VIN hoặc mã xe.
           || await (from d in db.CarDocRequestCars
                     join h in db.CarDocRequests on d.RequestId equals h.Id
                     where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG"
                         && (d.CarId.ToUpper() == vin || (carId != "" && d.CarId.ToUpper() == carId))
                         && DocReqApproved.Contains(d.DRDtlStatus ?? h.Status)
                     select d.Id).AnyAsync();

    /// <summary>`Car_Car.VIN`: dòng chưa ghép thì cột VIN chỉ là VIN rảnh hoặc mã xe (như DeliveryOrderCreator).</summary>
    private static string MappedVin(CarVinMaster c) =>
        Code(c.MappedVin) is { Length: > 0 } mapped ? mapped
        : c.VINFreeStatus == "1" || (c.VINFreeStatus != "0" && Code(c.VIN) == Code(c.CarId)) ? "" : Code(c.VIN);

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
