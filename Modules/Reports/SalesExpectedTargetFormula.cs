using System.Globalization;
using MiniHTC.Models;
using static MiniHTC.Services.ReportModuleWave11Endpoints;

namespace MiniHTC.Services;

/// <summary>
/// Công thức chỉ tiêu kinh doanh kỳ vọng — port `mySql_Rpt_SalesExpectedTarget_Calc` (`RptSQLQuery.cs:2980`)
/// và phần tính lại dòng miền của `Rpt_SalesExpectedTarget_SaveX` (`DMS40/0.20.MapVIN.cs:44942`).
/// Tỷ lệ giữ nguyên độ chính xác như cột float của nguồn, chỉ làm tròn ở những chỗ nguồn gọi Round.
/// </summary>
public static class SalesExpectedTargetFormula
{
    // ROUND của SQL Server làm tròn nửa ra xa số 0, Math.Round mặc định thì không.
    private static decimal Round0(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);

    private static decimal Percent(decimal part, decimal total) => total == 0m ? 0m : part / total * 100m;

    /// <summary>`BinhQuanPA = Round((CTKVTinhToan + CTKVDLTheoDMS) / 3, -2)` (`RptSQLQuery.cs:3949`).</summary>
    public static decimal AveragePlans(decimal ctkvTinhToan, decimal ctkvDlTheoDms) =>
        Round0((ctkvTinhToan + ctkvDlTheoDms) / 3m / 100m) * 100m;

    /// <summary>Tính mọi chỉ tiêu cấp đại lý từ số thô ba năm; <paramref name="totalAmountYn"/> là `Mst_RegistrationInfo.TotalAmount` của tỉnh ở năm báo cáo (0 nếu chưa nhập).</summary>
    public static void ApplyDealers(List<ExpectedTargetSpecRow> rows, decimal totalSaleAmount, Func<ExpectedTargetSpecRow, decimal> totalAmountYn)
    {
        var kh3 = rows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM3);
        var kh2 = rows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM2);
        var kh1 = rows.Sum(x => x.TongSLKHMuaXeTaiTinh_YM1);
        var dl3 = rows.Sum(x => x.TongDungLuongThiTruong_YM3);
        var dl2 = rows.Sum(x => x.TongDungLuongThiTruong_YM2);
        var dl1 = rows.Sum(x => x.TongDungLuongThiTruong_YM1);

        foreach (var x in rows)
        {
            x.TyTrongSoCaNuoc_YM3 = Percent(x.TongSLKHMuaXeTaiTinh_YM3, kh3);
            x.TyTrongSoCaNuoc_YM2 = Percent(x.TongSLKHMuaXeTaiTinh_YM2, kh2);
            x.TyTrongSoCaNuoc_YM1 = Percent(x.TongSLKHMuaXeTaiTinh_YM1, kh1);
            ApplyExploitRates(x);
            x.DungLuongTTTheoMucTieu = Round0(totalSaleAmount * x.TrungBinhTyTrongSoCaNuoc / 100m);
            x.TLKhaiThacSanLuongActual = x.TLKhaiThacSanLuongInit;

            x.TTDongGopDSTheoTinh_YM3 = Percent(x.TongDungLuongThiTruong_YM3, dl3);
            x.TTDongGopDSTheoTinh_YM2 = Percent(x.TongDungLuongThiTruong_YM2, dl2);
            x.TTDongGopDSTheoTinh_YM1 = Percent(x.TongDungLuongThiTruong_YM1, dl1);
            x.TTDongGop_YN = (x.TTDongGopDSTheoTinh_YM3 + x.TTDongGopDSTheoTinh_YM2 + x.TTDongGopDSTheoTinh_YM1) / 3m;
            x.ThiPhan_YN_YM1 = x.TTDongGop_YN - x.ThiPhan_YM1;
            x.MucTieuThiPhanInit_YN = (x.ThiPhan_YM1 + x.ThiPhan_YM2) / 2m;
            x.MucTieuThiPhanActual_YN = x.MucTieuThiPhanInit_YN;
            // Nguồn nhân thẳng với tỷ trọng tính theo %, không chia 100.
            x.DungLuongThiTruong_YN = Round0(totalAmountYn(x) * x.TTDongGop_YN);
            ApplyAdjustments(x);
        }
    }

    /// <summary>Tính lại các cột phụ thuộc ba số người dùng được điều chỉnh (tỷ lệ khai thác, mục tiêu thị phần, chỉ tiêu đại lý đăng ký).</summary>
    public static void ApplyAdjustments(ExpectedTargetSpecRow x)
    {
        x.CTKVDLTheoDMS = Round0(x.DungLuongTTTheoMucTieu * x.TLKhaiThacSanLuongActual) / 100m;
        x.SanLuongXeTaiTinh_YN = Round0(x.DungLuongThiTruong_YN * x.MucTieuThiPhanActual_YN) / 100m;
        x.CTKVTinhToan = Round0(x.SanLuongXeTaiTinh_YN * x.TLKhaiThacSanLuongActual) / 100m;
        x.BinhQuanPA = AveragePlans(x.CTKVTinhToan, x.CTKVDLTheoDMS);
        x.DeXuatCTKV = Math.Max(x.BinhQuanPA, x.CTDLDangKy_YN);
    }

    /// <summary>Chặn số điều chỉnh âm như `FrmBCChiTieuKinhDoanhKyVongDetail.btnImport_Click`; null là hợp lệ.</summary>
    public static string? FindInvalidAdjustment(IEnumerable<ExpectedTargetSpecRow> rows, int yearRpt)
    {
        foreach (var x in rows)
        {
            if (x.TLKhaiThacSanLuongActual < 0) return $"Đại lý {x.DealerCode}: Tỷ lệ khai thác năm {yearRpt} điều chỉnh phải >= 0.";
            if (x.MucTieuThiPhanActual_YN < 0) return $"Đại lý {x.DealerCode}: Mục tiêu TP năm {yearRpt} (Đ/ chỉnh) phải >= 0.";
            if (x.CTDLDangKy_YN < 0) return $"Đại lý {x.DealerCode}: Chỉ tiêu năm {yearRpt} ĐL đăng ký phải >= 0.";
        }
        return null;
    }

    /// <summary>
    /// `#tblMst_RegistrationInfo_VungMien`: trung bình `TotalAmount` các tỉnh của từng miền ở năm báo cáo.
    /// Nguồn lọc `Mst_Area.Level = 3`; cây khu vực của app có miền ở gốc nên nhận theo mã miền thay vì theo cấp.
    /// </summary>
    public static Dictionary<string, decimal> AverageTotalAmountByRegion(
        IEnumerable<RegistrationInfo> registrations, IEnumerable<MstProvince> provinces, IEnumerable<Area> areas, int yearRpt)
    {
        static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
        static string? Region(Area a) =>
            Up(a.AreaRootCode) is "MB" or "MT" or "MN" ? Up(a.AreaRootCode)
            : Up(a.AreaCode) is "MB" or "MT" or "MN" ? Up(a.AreaCode)
            : null;

        var year = yearRpt.ToString(CultureInfo.InvariantCulture);
        return (from r in registrations
                where r.RegistYear.Trim() == year
                join p in provinces on Up(r.ProvinceCode) equals Up(p.ProvinceCode)
                join a in areas on Up(p.AreaCode) equals Up(a.AreaCode)
                let region = Region(a)
                where region != null
                group r.TotalAmount by region)
            .ToDictionary(g => g.Key!, g => g.Average());
    }

    /// <summary>
    /// Dòng theo miền + dòng cả nước. <paramref name="saving"/>: khi lưu, nguồn lấy tỷ lệ khai thác điều chỉnh là tổng của các đại lý;
    /// khi tính thì bằng tỷ lệ hệ thống.
    /// </summary>
    public static List<ExpectedTargetDtlRow> BuildRegions(
        List<ExpectedTargetSpecRow> specs, decimal totalSaleAmount, IReadOnlyDictionary<string, decimal> averageTotalAmount, bool saving)
    {
        ExpectedTargetDtlRow Sum(string code, string name, IEnumerable<ExpectedTargetSpecRow> src)
        {
            var list = src.ToList();
            var r = new ExpectedTargetDtlRow
            {
                AreaRootCode = code,
                AreaRootName = name,
                TongSLXeDLBanRa_YM3 = list.Sum(x => x.TongSLXeDLBanRa_YM3),
                TongSLXeDLBanRaTaiTinh_YM3 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM3),
                TongSLKHMuaXeTaiTinh_YM3 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM3),
                TyTrongSoCaNuoc_YM3 = list.Sum(x => x.TyTrongSoCaNuoc_YM3),
                TongSLXeDLBanRa_YM2 = list.Sum(x => x.TongSLXeDLBanRa_YM2),
                TongSLXeDLBanRaTaiTinh_YM2 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM2),
                TongSLKHMuaXeTaiTinh_YM2 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM2),
                TyTrongSoCaNuoc_YM2 = list.Sum(x => x.TyTrongSoCaNuoc_YM2),
                TongSLXeDLBanRa_YM1 = list.Sum(x => x.TongSLXeDLBanRa_YM1),
                TongSLXeDLBanRaTaiTinh_YM1 = list.Sum(x => x.TongSLXeDLBanRaTaiTinh_YM1),
                TongSLKHMuaXeTaiTinh_YM1 = list.Sum(x => x.TongSLKHMuaXeTaiTinh_YM1),
                TyTrongSoCaNuoc_YM1 = list.Sum(x => x.TyTrongSoCaNuoc_YM1),
                SoLuongXe_YM3 = list.Sum(x => x.SoLuongXe_YM3),
                ThiPhan_YM3 = list.Sum(x => x.ThiPhan_YM3),
                TongDungLuongThiTruong_YM3 = list.Sum(x => x.TongDungLuongThiTruong_YM3),
                TTDongGopDSTheoTinh_YM3 = list.Sum(x => x.TTDongGopDSTheoTinh_YM3),
                SoLuongXe_YM2 = list.Sum(x => x.SoLuongXe_YM2),
                ThiPhan_YM2 = list.Sum(x => x.ThiPhan_YM2),
                TongDungLuongThiTruong_YM2 = list.Sum(x => x.TongDungLuongThiTruong_YM2),
                TTDongGopDSTheoTinh_YM2 = list.Sum(x => x.TTDongGopDSTheoTinh_YM2),
                SoLuongXe_YM1 = list.Sum(x => x.SoLuongXe_YM1),
                ThiPhan_YM1 = list.Sum(x => x.ThiPhan_YM1),
                TongDungLuongThiTruong_YM1 = list.Sum(x => x.TongDungLuongThiTruong_YM1),
                TTDongGopDSTheoTinh_YM1 = list.Sum(x => x.TTDongGopDSTheoTinh_YM1),
                MucTieuThiPhanActual_YN = list.Sum(x => x.MucTieuThiPhanActual_YN),
                ThiPhan_YN_YM1 = list.Sum(x => x.ThiPhan_YN_YM1),
                CTKVTinhToan = list.Sum(x => x.CTKVTinhToan),
                CTDLDangKy_YN = list.Sum(x => x.CTDLDangKy_YN),
                BinhQuanPA = list.Sum(x => x.BinhQuanPA),
                DeXuatCTKV = list.Sum(x => x.DeXuatCTKV)
            };
            ApplyExploitRates(r);
            r.DungLuongTTTheoMucTieu = Round0(totalSaleAmount * r.TrungBinhTyTrongSoCaNuoc) / 100m;
            r.TLKhaiThacSanLuongActual = saving ? list.Sum(x => x.TLKhaiThacSanLuongActual) : r.TLKhaiThacSanLuongInit;
            r.CTKVDLTheoDMS = Round0(r.DungLuongTTTheoMucTieu * r.TLKhaiThacSanLuongActual) / 100m;
            r.MucTieuThiPhanInit_YN = (r.ThiPhan_YM2 + r.ThiPhan_YM1) / 2m;
            r.TTDongGop_YN = (r.TTDongGopDSTheoTinh_YM3 + r.TTDongGopDSTheoTinh_YM2 + r.TTDongGopDSTheoTinh_YM1) / 3m;
            return r;
        }

        var regions = new[] { "MB", "MT", "MN" }
            .Select(code => Sum(code, code, specs.Where(x => string.Equals(x.AreaRootCode, code, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        foreach (var r in regions)
            r.DungLuongThiTruong_YN = Round0(averageTotalAmount.GetValueOrDefault(r.AreaRootCode) * r.TTDongGop_YN);

        var all = Sum("ALL", "Cả nước", specs);
        all.DungLuongThiTruong_YN = regions.Sum(r => r.DungLuongThiTruong_YN);
        regions.Add(all);
        // Khác cấp đại lý: ở cấp miền nguồn không chia 100.
        foreach (var r in regions)
            r.SanLuongXeTaiTinh_YN = Round0(r.DungLuongThiTruong_YN * r.MucTieuThiPhanActual_YN);
        return regions;
    }

    private static void ApplyExploitRates(ExpectedTargetDtlRow x)
    {
        x.TLKhaiThacDLSanLuongTaiTinh_YM3 = Percent(x.TongSLXeDLBanRa_YM3, x.TongSLKHMuaXeTaiTinh_YM3);
        x.TLKhaiThacDLSanLuongTaiTinh_YM2 = Percent(x.TongSLXeDLBanRa_YM2, x.TongSLKHMuaXeTaiTinh_YM2);
        x.TLKhaiThacDLSanLuongTaiTinh_YM1 = Percent(x.TongSLXeDLBanRa_YM1, x.TongSLKHMuaXeTaiTinh_YM1);
        x.TBTLSLXeTongXeTaiTinh = (x.TLKhaiThacDLSanLuongTaiTinh_YM3 + x.TLKhaiThacDLSanLuongTaiTinh_YM2 + x.TLKhaiThacDLSanLuongTaiTinh_YM1) / 3m;
        // Nguồn đã bỏ (comment) bản tính theo TyTrongSoCaNuoc, thay bằng trung bình tỷ lệ khai thác (`RptSQLQuery.cs:3480`).
        x.TrungBinhTyTrongSoCaNuoc = x.TBTLSLXeTongXeTaiTinh;
        x.MaxTLSLXeTongXeTaiTinh = Math.Max(x.TLKhaiThacDLSanLuongTaiTinh_YM3, Math.Max(x.TLKhaiThacDLSanLuongTaiTinh_YM2, x.TLKhaiThacDLSanLuongTaiTinh_YM1));
        x.TLKhaiThacSanLuongInit = (x.TLKhaiThacDLSanLuongTaiTinh_YM2 + x.TLKhaiThacDLSanLuongTaiTinh_YM1) / 2m;
    }
}
