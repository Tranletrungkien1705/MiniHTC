namespace MiniHTC.Models;

/// <summary>Lịch sử sửa NGÀY GIAO DỊCH của từng xe — phần `DLS_DealDetail_Upd` mà
/// `DealerSalesDealUpdateDealDateMulti_New20230306` ghi (2010.HTC `Biz.HTC.WH.My.cs:18834`).</summary>
public sealed class DealDetailDealDateHisUpd
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string DealNo { get; set; } = "";
    public string CarId { get; set; } = "";
    public DateTime? DealDateOld { get; set; }
    public DateTime? DealDateNew { get; set; }
    public DateTime UpdDTime { get; set; } = DateTime.Now;
    public string? UpdBy { get; set; }
}
