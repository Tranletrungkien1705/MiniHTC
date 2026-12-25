using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Legacy;

/// <summary>Xe có màu khác màu của CarID hợp đồng đã chọn cho nó.</summary>
public sealed record RetailContractColorMismatch(string CarId, string VinColorCode, string ContractColorCode);
/// <summary><paramref name="CtrCarIds"/>: CarID hợp đồng dùng cho từng xe, theo thứ tự truyền vào. <paramref name="Mismatches"/> khác null: chỉ là cảnh báo, xác nhận thì được lưu.</summary>
public sealed record RetailContractColorResult(string? Code, string? Message, IReadOnlyList<string?> CtrCarIds, IReadOnlyList<RetailContractColorMismatch>? Mismatches = null);

/// <summary>
/// Bước màn hình kiểm trước khi lưu giao dịch từ hợp đồng bán lẻ — port `FrmNewDealFromRetail`
/// (2010.HTC `TERP.HTCClient/Views/SalesDealer/FrmNewDealFromRetail.cs:440`). Các quy tắc ghi giao dịch nằm ở `RetailDealCreator`.
/// </summary>
public static class RetailContractColorCheck
{
    /// <summary>Chỉ đọc. Hợp đồng, xe hay CarID hợp đồng không tìm thấy thì bỏ qua, để bước tạo giao dịch báo lỗi đúng quy tắc của nó.</summary>
    public static async Task<RetailContractColorResult> CheckAsync(
        AppDbContext db, Guid orgId, string? contractNo, IReadOnlyList<(string CarId, string? CtrCarId)> cars, bool confirmed)
    {
        var ids = cars.Select(c => c.CtrCarId).ToList();
        var no = Norm(contractNo);
        var status = await db.DlrContracts.Where(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == no).Select(c => c.Status).FirstOrDefaultAsync();
        if (status is null) return new(null, null, ids);
        // Màn chọn hợp đồng chỉ cho lấy hợp đồng đã xác nhận (FrmMngRetailContractHTC.cs:816, :1569).
        if (status != "A")
            return new("ErrHTC.CommonAppData_ContractDealerContractStatusNotMatched", "Hợp đồng trạng thái 'A' mới được tạo giao dịch!", ids);

        var contractCars = await db.DlrContractCars.AsNoTracking()
            .Where(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == no).OrderBy(c => c.Id).ToListAsync();
        var codes = cars.Select(c => Norm(c.CarId)).ToList();
        var masters = await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId
            && (codes.Contains(c.VIN.ToUpper()) || (c.CarId != null && codes.Contains(c.CarId.ToUpper())))).ToListAsync();

        var mismatches = new List<RetailContractColorMismatch>();
        for (var i = 0; i < cars.Count; i++)
        {
            var car = masters.FirstOrDefault(m => Norm(m.VIN) == codes[i]) ?? masters.FirstOrDefault(m => Norm(m.CarId) == codes[i]);
            var chosen = contractCars.FirstOrDefault(c => Norm(c.CtrCarId) == Norm(ids[i]));
            // Nguồn viết `if (StringEqualIgnoreCase(...))`, thiếu dấu phủ định so với chú thích "nếu 2 màu khác nhau" và câu cảnh báo.
            if (car is null || chosen is null || Norm(chosen.ColorCode) == Norm(car.ColorCode)) continue;
            mismatches.Add(new(codes[i], Norm(car.ColorCode), Norm(chosen.ColorCode)));

            // Đã xác nhận: lấy CarID chưa giao đúng màu xe trong cùng hợp đồng; không có thì giữ nguyên để bước tạo chặn.
            var sameColor = contractCars.FirstOrDefault(c => c.FlagCancel == "0" && c.FlagDelivery == "0"
                && Norm(c.ModelCode) == Norm(chosen.ModelCode) && Norm(c.SpecCode) == Norm(chosen.SpecCode) && Norm(c.ColorCode) == Norm(car.ColorCode)
                && !ids.Any(x => Norm(x) == Norm(c.CtrCarId)));
            if (sameColor is not null) ids[i] = sameColor.CtrCarId;
        }

        if (mismatches.Count == 0 || confirmed) return new(null, null, ids);
        return new("ErrHTC.DealerSalesDealWarning_InputDetailNotColorDlrContract",
            string.Join(" ", mismatches.Select(m => $"Màu Vin: {m.VinColorCode} khác với màu trong HĐ bán lẻ: {m.ContractColorCode} (xe {m.CarId}).")),
            cars.Select(c => c.CtrCarId).ToList(), mismatches);
    }

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
