namespace MiniHTC.Models;

/// <summary>Tỉ lệ nợ phải thu theo chính sách bán — các cột tỉ lệ của `Mst_SalesPolicy` (đơn vị %, 30 = 30%).
/// Mã/tên chính sách vẫn ở danh mục chung `SalesPolicy`; ở đây chỉ giữ phần tỉ lệ mà danh mục Code/Name không chứa được.</summary>
public sealed class SalesPolicyDebtRatio
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string SPCode { get; set; } = "";
    public decimal? SOU_P01 { get; set; }   // đơn ngoài kế hoạch (SOType = U)
    public decimal? SOP_P01 { get; set; }   // đơn kế hoạch, đã giao, CBU
    public decimal? SOP_P02 { get; set; }   // đơn kế hoạch, đã giao, CKD
    public decimal? SOP_P11 { get; set; }   // đơn kế hoạch, chưa giao, CBU
    public decimal? SOP_P12 { get; set; }   // đơn kế hoạch, chưa giao, CKD
    public DateTime? LogLUDateTime { get; set; }
    public string? LogLUBy { get; set; }
}
