namespace MiniHTC.Models;

/// <summary>Suất tối thiểu 1 xe đã chia cho (đại lý, spec) trong tháng — `DMS40_Ord_SalesOrderRoot_ApprCacheFloor`
/// (2010.HTC `DMS40/0.30.Order.cs`, luật 2.2.1.a). Có dòng rồi thì các lượt duyệt sau trong tháng không chia lại.</summary>
public sealed class Dms40SoApprFloorCache
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public DateTime PeriodMonth { get; set; }
    public string DealerCode { get; set; } = "";
    public string SpecCode { get; set; } = "";
    public int QtyFloor { get; set; } = 1;
    public DateTime LogLUDateTime { get; set; } = DateTime.Now;
    public string? LogLUBy { get; set; }
}
