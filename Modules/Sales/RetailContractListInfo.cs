using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>
/// Thông tin khách sở hữu, người giao dịch và nhân viên HTC phụ trách trên lưới hợp đồng bán lẻ —
/// port phần nối bảng của `Dlr_Contract_GetX_New20190619` (2010.HTC `TERP.BizHTC/BizHTC.Contract.cs:7168`).
/// </summary>
public record RetailContractListInfo
{
    public string? IDCardNo { get; set; }
    public string? IDCardType { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? Address { get; set; }
    public string? PhoneNo { get; set; }
    public string? ProvinceName { get; set; }
    public string? DistrictName { get; set; }
    public string? TransactorName { get; set; }
    public string? TransactorAddress { get; set; }
    public string? TransactorPhoneNo { get; set; }
    public string? TransactorProvinceName { get; set; }
    public string? TransactorDistrictName { get; set; }
    public string? HTCStaffInCharge { get; set; }

    /// <summary>Điền thông tin cho từng dòng; <paramref name="rows"/> cùng thứ tự với <paramref name="contracts"/>.</summary>
    public static async Task FillAsync(AppDbContext db, Guid orgId, IReadOnlyList<DlrContract> contracts, IReadOnlyList<RetailContractListInfo> rows)
    {
        if (rows.Count == 0) return;
        var customerCodes = contracts.Select(c => Norm(c.CustomerCode)).Concat(contracts.Select(c => Norm(c.TransactorCode))).Where(c => c != "").Distinct().ToList();
        var customers = (await db.DealerCustomers.AsNoTracking().Where(c => c.OrgId == orgId && customerCodes.Contains(c.CustomerCode.ToUpper())).ToListAsync())
            .GroupBy(c => Norm(c.CustomerCode)).ToDictionary(g => g.Key, g => g.First());
        var staff = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.DealerCode, d.HTCStaffInCharge }).ToListAsync())
            .GroupBy(d => Norm(d.DealerCode)).ToDictionary(g => g.Key, g => g.First().HTCStaffInCharge);
        // Như nguồn: chỉ tỉnh lọc cờ hiệu lực, huyện nối theo cặp tỉnh + huyện.
        var provinces = (await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == orgId && p.FlagActive == "1").Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync())
            .GroupBy(p => Norm(p.ProvinceCode)).ToDictionary(g => g.Key, g => g.First().ProvinceName);
        var districts = (await db.MstDistricts.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.ProvinceCode, d.DistrictCode, d.DistrictName }).ToListAsync())
            .GroupBy(d => (Norm(d.ProvinceCode), Norm(d.DistrictCode))).ToDictionary(g => g.Key, g => g.First().DistrictName);

        for (var i = 0; i < rows.Count; i++)
        {
            var (c, row) = (contracts[i], rows[i]);
            var owner = customers.GetValueOrDefault(Norm(c.CustomerCode));
            var transactor = customers.GetValueOrDefault(Norm(c.TransactorCode));
            // Hợp đồng của app có lưu sẵn giấy tờ khách: dùng khi hồ sơ khách để trống.
            row.IDCardNo = First(owner?.IDCardNo, c.IDCardNo);
            row.IDCardType = First(owner?.IDCardType, c.IDCardType);
            row.DateOfBirth = owner?.DateOfBirth ?? (c.DateOfBirth == default ? (DateTime?)null : c.DateOfBirth);
            row.Address = owner?.Address;
            row.PhoneNo = owner?.PhoneNo;
            row.ProvinceName = provinces.GetValueOrDefault(Norm(owner?.ProvinceCode));
            row.DistrictName = districts.GetValueOrDefault((Norm(owner?.ProvinceCode), Norm(owner?.DistrictCode)));
            row.TransactorName = transactor?.FullName;
            row.TransactorAddress = transactor?.Address;
            row.TransactorPhoneNo = transactor?.PhoneNo;
            row.TransactorProvinceName = provinces.GetValueOrDefault(Norm(transactor?.ProvinceCode));
            row.TransactorDistrictName = districts.GetValueOrDefault((Norm(transactor?.ProvinceCode), Norm(transactor?.DistrictCode)));
            row.HTCStaffInCharge = staff.GetValueOrDefault(Norm(c.DealerCode));
        }
    }

    private static string? First(string? a, string? b) => !string.IsNullOrWhiteSpace(a) ? a : string.IsNullOrWhiteSpace(b) ? null : b;
    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
