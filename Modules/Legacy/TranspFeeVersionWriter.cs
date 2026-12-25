using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Một dòng nhập; TransporterCode và ModelCode có thể là danh sách phân cách bằng dấu phẩy.</summary>
public sealed record TranspFeeLine(string? ProvinceCodeFrom, string? DistrictCodeFrom, string? ProvinceCodeTo, string? DistrictCodeTo,
    string? TransporterCode, string? ModelCode, decimal ValFee, int ExpectedDays);
public sealed record TranspFeeVersionResult(int FeeRows, int HistRows, string? Code = null, string? Error = null);
public sealed record TranspFeeVersionSummary(string TfvCode, int Rows, DateTime UpdatedAt, string? FlagActive);

/// <summary>Tạo phiên bản cước phí vận tải — `Mst_TranspFeeVerGetCreate_New20181119` (2010.HTC `Biz.HTC.WH.cs`:97922-98476);
/// khóa chính và khóa ngoại theo `20140701.z1.UpgradeTranspFee.sql`.</summary>
public static class TranspFeeVersionWriter
{
    public static async Task<TranspFeeVersionResult> CreateAsync(AppDbContext db, Guid orgId, string tfvCode,
        IReadOnlyList<TranspFeeLine> lines, string? createdBy, DateTime now)
    {
        static TranspFeeVersionResult Fail(string code, string error) => new(0, 0, code, error);

        if (lines.Count == 0) return Fail("ErrHTC.Mst_TranspFeeVerCreate_TableDetailBeBlank", "Không có dữ liệu CPVT.");
        if (await db.TranspFeeVers.AnyAsync(v => v.OrgId == orgId && v.TFVCode == tfvCode))
            return Fail("ErrHTC.Mst_TranspFeeVerCreate", $"Phiên bản CPVT {tfvCode} đã tồn tại, hãy thử lại.");

        var input = (from l in lines
                     from model in (l.ModelCode ?? "").Split(',')
                     from transporter in (l.TransporterCode ?? "").Split(',')
                     select new FeeRow(Code(l.ProvinceCodeFrom), Code(l.DistrictCodeFrom), Code(l.ProvinceCodeTo), Code(l.DistrictCodeTo),
                         Code(transporter), Code(model), l.ValFee, l.ExpectedDays)).ToList();

        var seen = new HashSet<object>();
        foreach (var r in input)
        {
            if (!seen.Add(r.Key))
                return Fail("ErrHTC.Mst_TranspFeeVerCreate_DuplicateKeyDetail", $"Trùng dòng cước phí: {r.Label}.");
            if (r.DistrictFrom == r.DistrictTo && r.ProvinceFrom == r.ProvinceTo)
                return Fail("ErrHTC.Mst_TranspFeeVerCreate_InvalidDistrict", $"Nơi đi trùng nơi đến: {r.Label}.");
        }

        // Khóa ngoại của Mst_TranspFee: tỉnh + huyện, nhà vận tải, model phải có trong danh mục.
        var districts = (await db.MstDistricts.AsNoTracking().Where(d => d.OrgId == orgId)
            .Select(d => new { d.ProvinceCode, d.DistrictCode }).ToListAsync()).Select(d => (Code(d.ProvinceCode), Code(d.DistrictCode))).ToHashSet();
        var transporters = (await db.Transporters.AsNoTracking().Where(x => x.OrgId == orgId).Select(x => x.TransporterCode).ToListAsync()).Select(Code).ToHashSet();
        var models = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == orgId).Select(m => m.ModelCode).ToListAsync()).Select(Code).ToHashSet();
        foreach (var r in input)
        {
            var missing = !districts.Contains((r.ProvinceFrom, r.DistrictFrom)) ? $"nơi đi '{r.ProvinceFrom}/{r.DistrictFrom}'"
                : !districts.Contains((r.ProvinceTo, r.DistrictTo)) ? $"nơi đến '{r.ProvinceTo}/{r.DistrictTo}'"
                : !transporters.Contains(r.Transporter) ? $"nhà vận tải '{r.Transporter}'"
                : !models.Contains(r.Model) ? $"model '{r.Model}'"
                : null;
            if (missing is not null) return Fail("ErrHTC.Mst_TranspFeeVerCreate", $"Không có trong danh mục: {missing}.");
        }

        // Nguồn tự sinh chiều ngược lại cùng mức phí rồi SELECT DISTINCT; khóa chính không có mã phiên bản nên hai chiều khác phí là lỗi.
        var final = input.Concat(input.Select(r => r with
        {
            ProvinceFrom = r.ProvinceTo, DistrictFrom = r.DistrictTo, ProvinceTo = r.ProvinceFrom, DistrictTo = r.DistrictFrom,
        })).Distinct().ToList();
        var clash = final.GroupBy(r => r.Key).FirstOrDefault(g => g.Count() > 1);
        if (clash is not null)
            return Fail("ErrHTC.Mst_TranspFeeVerCreate_DuplicateKeyDetail", $"Chiều đi và chiều về khác mức phí hoặc số ngày: {clash.First().Label}.");

        var vers = await db.TranspFeeVers.Where(v => v.OrgId == orgId).ToListAsync();
        // Mst_TranspPenaltyVer được gộp vào bảng này, dòng mức phạt không thuộc biểu phí nên giữ lại.
        var old = await db.TranspFees.Where(f => f.OrgId == orgId && (f.FlagPenaltyVer == null || f.FlagPenaltyVer == "")).ToListAsync();

        // Dữ liệu tạo trước bản vá chưa có đầu phiên bản và ảnh chụp: chép sang lịch sử trước khi xóa để không mất.
        var known = vers.Select(v => v.TFVCode).ToHashSet();
        foreach (var g in old.GroupBy(f => f.TFVCode ?? "CU-" + tfvCode).Where(g => !known.Contains(g.Key)))
        {
            var savedAt = g.Max(f => f.UpdatedAt);
            db.TranspFeeVers.Add(new TranspFeeVer { OrgId = orgId, TFVCode = g.Key, CreatedDate = savedAt, FlagActive = "0" });
            db.TranspFeeHists.AddRange(g.Select(f => new TranspFeeHist
            {
                OrgId = orgId, TFVCode = g.Key, ProvinceCodeFrom = f.ProvinceCodeFrom, DistrictCodeFrom = f.DistrictCodeFrom,
                ProvinceCodeTo = f.ProvinceCodeTo, DistrictCodeTo = f.DistrictCodeTo, TransporterCode = f.TransporterCode,
                ModelCode = f.ModelCode, ValFee = f.ValFee, ExpectedDays = f.ExpectedDays, CreatedDate = savedAt,
            }));
        }

        db.TranspFees.RemoveRange(old);
        foreach (var v in vers) v.FlagActive = "0";
        db.TranspFeeVers.Add(new TranspFeeVer { OrgId = orgId, TFVCode = tfvCode, CreatedDate = now, CreatedBy = createdBy, FlagActive = "1" });
        db.TranspFees.AddRange(final.Select(r => new TranspFee
        {
            OrgId = orgId, TFVCode = tfvCode, ProvinceCodeFrom = r.ProvinceFrom, DistrictCodeFrom = r.DistrictFrom,
            ProvinceCodeTo = r.ProvinceTo, DistrictCodeTo = r.DistrictTo, TransporterCode = r.Transporter, ModelCode = r.Model,
            ValFee = r.ValFee, ExpectedDays = r.ExpectedDays, UpdatedAt = now,
        }));
        // Ảnh chụp giữ nguyên dòng nhập (chưa tách danh sách, không có chiều ngược).
        db.TranspFeeHists.AddRange(lines.Select(l => new TranspFeeHist
        {
            OrgId = orgId, TFVCode = tfvCode, ProvinceCodeFrom = Code(l.ProvinceCodeFrom), DistrictCodeFrom = Code(l.DistrictCodeFrom),
            ProvinceCodeTo = Code(l.ProvinceCodeTo), DistrictCodeTo = Code(l.DistrictCodeTo), TransporterCode = Code(l.TransporterCode),
            ModelCode = Code(l.ModelCode), ValFee = l.ValFee, ExpectedDays = l.ExpectedDays, CreatedDate = now,
        }));
        await db.SaveChangesAsync(); // một lần lưu = một transaction
        return new(final.Count, lines.Count);
    }

    /// <summary>Mọi phiên bản (kể cả hết hiệu lực, nay chỉ còn ở ảnh chụp) và phiên bản cũ chưa có đầu phiên bản.</summary>
    public static async Task<List<TranspFeeVersionSummary>> ListAsync(AppDbContext db, Guid orgId)
    {
        var vers = await db.TranspFeeVers.AsNoTracking().Where(v => v.OrgId == orgId).ToListAsync();
        var histCounts = await db.TranspFeeHists.Where(h => h.OrgId == orgId).GroupBy(h => h.TFVCode)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var fees = await db.TranspFees.Where(f => f.OrgId == orgId && f.TFVCode != null).GroupBy(f => f.TFVCode!)
            .Select(g => new { g.Key, Count = g.Count(), UpdatedAt = g.Max(f => f.UpdatedAt) }).ToListAsync();
        var known = vers.Select(v => v.TFVCode).ToHashSet();
        return vers.Select(v => new TranspFeeVersionSummary(v.TFVCode, histCounts.GetValueOrDefault(v.TFVCode), v.CreatedDate, v.FlagActive))
            .Concat(fees.Where(f => !known.Contains(f.Key)).Select(f => new TranspFeeVersionSummary(f.Key, f.Count, f.UpdatedAt, null)))
            .OrderByDescending(v => v.UpdatedAt).Take(200).ToList();
    }

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();

    private sealed record FeeRow(string ProvinceFrom, string DistrictFrom, string ProvinceTo, string DistrictTo,
        string Transporter, string Model, decimal ValFee, int ExpectedDays)
    {
        public object Key => (ProvinceFrom, DistrictFrom, ProvinceTo, DistrictTo, Transporter, Model);
        public string Label => $"{ProvinceFrom}/{DistrictFrom} đến {ProvinceTo}/{DistrictTo}, nhà vận tải {Transporter}, model {Model}";
    }
}
