using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Một giá trị hạng mục trong lượt lưu đánh giá (bảng `StoF_MaintainMix` mà form gửi lên).</summary>
public sealed record StoFMaintainEvalMix(string? VIN, string? MtnTp, string? ModelCode, string? MtnTkCode, string? MtnTkItemCode, string? MtnVal, string? Remark);

/// <summary>
/// Phần ghi của `FrmMaintenanceSlipList`: xóa phiếu bảo dưỡng (`StoF_Maintain_Save_New20181115` với
/// `strFlagIsDelete = "1"`, `BizHTC.StorageFG.Frm.cs:106`) và ghi giá trị hạng mục khi lưu đánh giá
/// (`StoF_Maintain_SaveEval_New20181115`, :1011). Không tự lưu: nơi gọi SaveChanges một lần cho cả phiếu.
/// </summary>
public static class StoFMaintainSlipWriter
{
    /// <summary>Đánh dấu xóa phiếu cùng hai bảng con. Phiếu không tồn tại thì coi như xong (Deleted = false), như nguồn.</summary>
    public static async Task<(bool Deleted, string? Error)> DeleteAsync(AppDbContext db, Guid orgId, string sfMtnNo)
    {
        var slip = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == orgId && x.SfMtnNo == sfMtnNo);
        if (slip is null) return (false, null);
        if (slip.MtnStatus != "P") return (false, "Phiếu đã duyệt, không được xóa (MtnStatus phải = 'P').");

        db.StoFMaintainMains.RemoveRange(await db.StoFMaintainMains
            .Where(x => x.OrgId == orgId && (x.StoFMaintainId == slip.Id || x.SfMtnNo == sfMtnNo)).ToListAsync());
        db.StoFMaintainMixes.RemoveRange(await db.StoFMaintainMixes
            .Where(x => x.OrgId == orgId && x.SF_MtnNo == sfMtnNo).ToListAsync());
        db.StoFMaintains.Remove(slip);
        return (true, null);
    }

    /// <summary>Thay giá trị hạng mục của các xe được đánh giá. Trả thông báo lỗi, hoặc null khi hợp lệ.</summary>
    public static async Task<string?> ReplaceEvalMixesAsync(AppDbContext db, Guid orgId, string sfMtnNo,
        IReadOnlyCollection<StoFMaintainMain> mains, IEnumerable<string?> evalVins, IReadOnlyCollection<StoFMaintainEvalMix>? mixes,
        DateTime now, string who)
    {
        if (mixes is null || mixes.Count == 0) return "Chi tiết hạng mục (StoF_MaintainMix) không được trống.";

        var itemCodes = mixes.Select(x => Norm(x.MtnTkItemCode)).Distinct().ToList();
        var items = await db.MstMaintainTaskItems.AsNoTracking()
            .Where(x => x.OrgId == orgId && itemCodes.Contains(x.MtnTkItemCode.ToUpper())).ToListAsync();

        var rows = new List<StoFMaintainMix>();
        foreach (var x in mixes)
        {
            string vin = Norm(x.VIN), task = Norm(x.MtnTkCode), code = Norm(x.MtnTkItemCode);
            var main = mains.FirstOrDefault(c => c.VIN == vin);
            if (main is null) return $"VIN '{vin}' không thuộc phiếu {sfMtnNo}.";
            // `Mst_MaintainTaskItem_CheckDB(…, Flag.Yes, Flag.Active)` (BizHTC.MasterData.StorageFG.cs:131).
            var item = items.FirstOrDefault(i => Norm(i.MtnTkCode) == task && Norm(i.MtnTkItemCode) == code);
            if (item is null) return $"Không tìm thấy hạng mục bảo dưỡng '{task}/{code}'.";
            if (item.FlagActive != "1") return $"Hạng mục bảo dưỡng '{task}/{code}' đã ngừng sử dụng.";
            rows.Add(new StoFMaintainMix
            {
                OrgId = orgId, SF_MtnNo = sfMtnNo, VIN = vin,
                MtnTp = x.MtnTp ?? main.MtnTp, ModelCode = x.ModelCode ?? main.ModelCode,
                MtnTkCode = task, MtnTkItemCode = code, MtnVal = ToFlag(x.MtnVal) ?? "",
                MtnStatusMix = "A", Remark = x.Remark, LogLUDateTime = now, LogLUBy = who
            });
        }

        // Nguồn xóa cả phiếu rồi ghi lại vì form luôn gửi đủ xe; API cho gửi một phần nên chỉ thay các xe có trong lượt này.
        var vins = evalVins.Select(Norm).Concat(rows.Select(r => r.VIN)).Distinct().ToList();
        db.StoFMaintainMixes.RemoveRange(await db.StoFMaintainMixes
            .Where(x => x.OrgId == orgId && x.SF_MtnNo == sfMtnNo && vins.Contains(x.VIN)).ToListAsync());
        db.StoFMaintainMixes.AddRange(rows);
        return null;
    }

    /// <summary>OK thành "1", NG thành "0", giá trị khác giữ nguyên (`MaintenanceService.cs:789`).</summary>
    public static string? ToFlag(string? value) => Norm(value) switch { "OK" => "1", "NG" => "0", _ => value };

    private static string Norm(string? value) => (value ?? "").Trim().ToUpperInvariant();
}
