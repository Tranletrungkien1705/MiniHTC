using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Luật xe lái thử gắn với cờ `Car_Car.FlagTestCar` — port `BizHTC.Car.cs`: `Car_TestCar_SaveX`(5705), `_ApproveX`(6384),
/// `_FinishedX`(6762), `Car_TestCarDtl_CancelX`(7215), `_RejectX`(7677). `Car_Car` của app là <see cref="CarVinMaster"/>.
/// Duyệt và kết thúc bật cờ, hủy dòng tắt cờ. Hàm trả chuỗi lỗi, null là hợp lệ.
/// </summary>
public static class TestCarFlagRules
{
    public const string Active = "1";
    public const string Inactive = "0";

    /// <summary>`Car_TestCar_Save_InvalidTestCarStatus` (:5802): sửa/xóa chỉ khi đề nghị còn chờ duyệt.</summary>
    public static string? CheckEditable(CarTestCar? h) =>
        h is null || h.TestCarStatus == "P" ? null : $"Đề nghị đang '{h.TestCarStatus}', chỉ sửa hoặc xóa được khi chờ duyệt (P).";

    /// <summary>`Car_TestCar_Save_Input_InvalidCar` (:6007): xe đang là xe lái thử thì không đăng ký thêm.</summary>
    public static async Task<string?> CheckCarsFreeAsync(AppDbContext db, Guid orgId, IEnumerable<string?> carKeys)
    {
        var busy = (await FindCarsAsync(db, orgId, carKeys)).FirstOrDefault(c => c.FlagTestCar == Active);
        return busy is null ? null : $"Xe {busy.CarId ?? busy.VIN} đang là xe lái thử, không đăng ký thêm được.";
    }

    /// <summary>Ghi cờ về xe của các dòng. Không tự lưu: nơi gọi SaveChanges cùng lúc với trạng thái đề nghị.</summary>
    public static async Task SetFlagAsync(AppDbContext db, Guid orgId, IEnumerable<CarTestCarDtl> lines, string flag, DateTime now, string who)
    {
        foreach (var car in await FindCarsAsync(db, orgId, lines.Select(Key)))
        {
            car.FlagTestCar = flag;
            car.LogLUDateTime = now;
            car.LogLUBy = who;
        }
    }

    /// <summary>Hủy dòng đã kết thúc (F → C, tắt cờ) hoặc trả dòng đã duyệt về chờ duyệt (A → P, giữ cờ).
    /// Có lưu rồi mới kiểm trùng như nguồn, nên nơi gọi phải mở transaction và chỉ commit khi kết quả là null.</summary>
    public static async Task<string?> ApplyLineActionAsync(AppDbContext db, Guid orgId, CarTestCarDtl line, bool cancel, DateTime now, string who)
    {
        if (line.TestCarStatusDtl != (cancel ? "F" : "A"))
            return $"Dòng xe {line.CarId} đang '{line.TestCarStatusDtl}' — {(cancel ? "chỉ huỷ dòng ĐÃ kết thúc (F)" : "chỉ từ chối dòng ĐÃ duyệt (A)")}.";

        var car = (await FindCarsAsync(db, orgId, [Key(line)])).FirstOrDefault();
        if (car is null) return $"Không tìm thấy xe {line.CarId}.";
        if ((car.FlagActive ?? Active) != Active) return $"Xe {line.CarId} không còn hoạt động.";
        // Nguồn so đúng một giá trị ở mỗi nhánh: cờ trống không chặn nhánh nào (:7330, :7792).
        if (cancel && car.FlagTestCar == Inactive) return $"Xe {line.CarId} không phải xe lái thử, không huỷ được.";
        if (!cancel && car.FlagTestCar == Active) return $"Xe {line.CarId} đang là xe lái thử, không từ chối được.";

        line.TestCarStatusDtl = cancel ? "C" : "P";
        if (cancel) await SetFlagAsync(db, orgId, [line], Inactive, now, who);
        await db.SaveChangesAsync();

        // Hai hàm theo dòng đếm cả 'F', khác `mycheck_Car_TestCar_CarId` chỉ đếm P/A.
        var alive = await db.CarTestCarDtls.CountAsync(x => x.OrgId == orgId && x.CarId == line.CarId
            && (x.TestCarStatusDtl == "P" || x.TestCarStatusDtl == "A" || x.TestCarStatusDtl == "F"));
        return alive > 1 ? $"Xe {line.CarId} đang nằm trong nhiều hơn một đề nghị lái thử còn hiệu lực (P/A/F)." : null;
    }

    private static string Key(CarTestCarDtl l) => string.IsNullOrWhiteSpace(l.CarId) ? l.VIN : l.CarId;

    private static async Task<List<CarVinMaster>> FindCarsAsync(AppDbContext db, Guid orgId, IEnumerable<string?> carKeys)
    {
        var keys = carKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim())
            .SelectMany(k => new[] { k, k.ToUpperInvariant() }).Distinct().ToList();
        return await db.CarVinMasters
            .Where(c => c.OrgId == orgId && ((c.CarId != null && keys.Contains(c.CarId)) || keys.Contains(c.VIN))).ToListAsync();
    }
}
