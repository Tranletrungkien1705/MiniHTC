namespace MiniHTC.Models;

/// <summary>Vòng phân bổ đã dùng (`Auto_MapVIN_MapRoundSpec`), giữ qua các lượt chạy để đại lý không nhận lại cùng một vòng.</summary>
public sealed class AutoMapVinRound
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string ATMVNo { get; set; } = "";
    public DateTime ApprovedDate { get; set; }
    public string DealerCode { get; set; } = "";
    public string SpecCode { get; set; } = "";
    public string ModelCode { get; set; } = "";
    public string ColorExtCode { get; set; } = "";
    public int Idx { get; set; }
}

/// <summary>Số xe tối đa mỗi đại lý mới theo ngày duyệt và spec (`Mst_ATMV_QtyMaxForNewDealer`).</summary>
public sealed class MstAtmvQtyMaxForNewDealer
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public decimal QtyMax { get; set; }
    public string FlagActive { get; set; } = "1";
    public DateTime? LogLUDateTime { get; set; }
    public string? LogLUBy { get; set; }
}
