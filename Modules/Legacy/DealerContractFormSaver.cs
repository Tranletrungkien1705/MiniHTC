using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Lưu mẫu in hợp đồng của đại lý kèm 10 nội dung điều khoản — port `Dlr_Mst_DealerContractForm_SaveX_New20181119`
/// (2010.HTC `DataWH/Biz.HTC.WH.cs:131084`) và văn bản bảo hành mặc định ở `FrmDlr_Mst_DealerContractForm.cs:164-170`.
/// Quyền theo đại lý do endpoint kiểm.
/// </summary>
public static class DealerContractFormSaver
{
    /// <summary>Nguồn khai báo cả 10 cột là nvarchar(4000).</summary>
    public const int MaxClauseLength = 4000;

    // Ghép bằng \n để không phụ thuộc kiểu xuống dòng của tệp mã nguồn.
    public static readonly string DefaultWarrantly = string.Join("\n",
        "a. Bên A có nghĩa vụ cung cấp cho bên B 01 sổ bảo hành tại thời điểm giao xe.",
        "b. Thời hạn bảo hành:",
        "     - Bên Bán chỉ bảo hành theo quy định của pháp luật và chính sách của Nhà sản xuất/Nhà nhập khẩu nhưng quãng đường đi tối đa không quá 100.000 (Một trăm nghìn) Km hoặc 36 tháng kể từ ngày Bên Mua nhận xe, thùy theo điều kiện nào đến trước.",
        "c. Điều kiện và quy trình bảo hành:",
        "    Tuân theo quy định về bảo hành của Công ty Cổ phần Liên doanh Ô tô Hyundai Thành Công Việt Nam (HTC-VN).",
        "d. Địa điểm bảo hành: Tại các Đại lý và trạm dịch vụ ủy quyền của HTC trên toàn quốc.");

    /// <summary>Thêm hoặc cập nhật theo khóa (đại lý, mã mẫu). Có lỗi thì không ghi gì.
    /// Điều khoản null = nơi gọi không gửi, giữ giá trị cũ.</summary>
    public static async Task<(DealerContractForm? Row, string? Code, string? Error)> SaveAsync(
        AppDbContext db, Guid orgId, DealerContractFormDto dto, DateTime now, string who)
    {
        var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
        var fno = (dto.ContractFNo ?? "").Trim().ToUpperInvariant();
        if (dealer.Length == 0) return (null, null, "Chưa nhập mã đại lý.");
        if (fno.Length == 0) return (null, null, "Chưa chọn mã mẫu hợp đồng.");

        foreach (var (label, value) in new[]
        {
            ("1.1 Lưu ý", dto.Note), ("1.2 Khuyến mại", dto.Promotion), ("2.1 Thời hạn thanh toán", dto.TimePayment),
            ("2.2 Hình thức thanh toán", dto.MethodPayment), ("Điều 3: Thời gian và địa điểm giao xe", dto.TimeAndAddressDelivery),
            ("Điều 4: Thời điểm chuyển quyền sở hữu xe", dto.TimeOwnerTransfer), ("5.1 Quyền và trách nhiệm của Bên bán", dto.RightAndResponsibilityPartySeller),
            ("5.2 Quyền và trách nhiệm của Bên mua", dto.RightAndResponsibilityPartyBuyer), ("Điều 6: Bảo hành", dto.Warrantly), ("Điều 7: Điều khoản chung", dto.OtherTerms),
        })
            if (value?.Trim().Length > MaxClauseLength)
                return (null, null, $"Nội dung \"{label}\" dài quá {MaxClauseLength} ký tự.");

        var master = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dealer);
        if (master is null)
            return (null, "ErrHTC.CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealer}'.");
        // Đại lý tạo trên app có thể chưa có FlagActive, khi đó trạng thái nằm ở Status.
        if ((string.IsNullOrWhiteSpace(master.FlagActive) ? master.Status : master.FlagActive) != "1")
            return (null, "ErrHTC.CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{dealer}' đã ngừng hoạt động.");

        var row = await db.DealerContractForms.FirstOrDefaultAsync(x =>
            x.OrgId == orgId && x.DealerCode.ToUpper() == dealer && x.ContractFNo.ToUpper() == fno);
        if (row is null)
        {
            row = new DealerContractForm { OrgId = orgId, DealerCode = master.DealerCode, ContractFNo = fno, CreatedDate = now, CreatedBy = who };
            db.DealerContractForms.Add(row);
        }

        row.ContractFName = dto.ContractFName;
        // Nguồn luôn đặt lại Active khi lưu; app cho phép gửi cờ khác.
        row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
        row.Note = dto.Note?.Trim() ?? row.Note;
        row.Promotion = dto.Promotion?.Trim() ?? row.Promotion;
        row.TimePayment = dto.TimePayment?.Trim() ?? row.TimePayment;
        row.MethodPayment = dto.MethodPayment?.Trim() ?? row.MethodPayment;
        row.TimeAndAddressDelivery = dto.TimeAndAddressDelivery?.Trim() ?? row.TimeAndAddressDelivery;
        row.TimeOwnerTransfer = dto.TimeOwnerTransfer?.Trim() ?? row.TimeOwnerTransfer;
        row.RightAndResponsibilityPartySeller = dto.RightAndResponsibilityPartySeller?.Trim() ?? row.RightAndResponsibilityPartySeller;
        row.RightAndResponsibilityPartyBuyer = dto.RightAndResponsibilityPartyBuyer?.Trim() ?? row.RightAndResponsibilityPartyBuyer;
        row.Warrantly = dto.Warrantly?.Trim() ?? row.Warrantly ?? DefaultWarrantly;
        row.OtherTerms = dto.OtherTerms?.Trim() ?? row.OtherTerms;
        row.UpdatedAt = now;
        row.LogLUBy = who;
        await db.SaveChangesAsync();
        return (row, null, null);
    }
}
