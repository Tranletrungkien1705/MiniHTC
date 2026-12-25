using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

public sealed class OrderSuggestionStockCalcTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        foreach (var d in new[] { "HTC", "DL1", "DL2" })
            db.Dealers.Add(new Dealer { OrgId = Org, DealerCode = d, DealerName = d, FlagActive = "1" });
        db.MstCarColors.Add(new MstCarColor { OrgId = Org, ModelCode = "TUCSON", ColorCode = "RED", ColorExtCode = "EXT1" });
        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", DealerCode = "DL1", Status = "A2" };
        db.SalesOrders.Add(so);
        await db.SaveChangesAsync();
        db.SalesOrderLines.Add(new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "TUCSON", SpecCode = "S1", ColorCode = "RED", ApprovedDate = new DateTime(2026, 11, 5) });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static CarVinMaster Car(string id, string vin, string deliveryStatus, string spec = "S1") => new()
    {
        OrgId = Org, CarId = id, VIN = vin, SOCode = "SO1", DealerCode = "DL1", ModelCode = "TUCSON", SpecCode = spec, RootSpec = spec,
        ColorCode = "RED", DeliveryStatus = deliveryStatus, FlagActive = "1"
    };

    private static async Task DealAsync(AppDbContext db, string no, string seller, string? buyer, string init, string carId,
        DateTime? delivered, string? contract = null, string status = "A")
    {
        var h = new DealerDeal { OrgId = Org, DealNo = no, DealerCode = seller, DealerCodeBuyer = buyer, FlagInitDeal = init, DlrContractNo = contract, CreatedDate = new DateTime(2026, 11, 1) };
        db.DealerDeals.Add(h);
        await db.SaveChangesAsync();
        db.DealerDealDetails.Add(new DealerDealDetail { OrgId = Org, DealId = h.Id, CarId = carId, DeliveryDate = delivered, DeliveryStatus = status });
        await db.SaveChangesAsync();
    }

    private static async Task DeliveryOrderAsync(AppDbContext db, string no, string carId, string vin, DateTime? outDate)
    {
        var h = new DeliveryOrder { OrgId = Org, DoNo = no, DealerCode = "DL1" };
        db.DeliveryOrders.Add(h);
        await db.SaveChangesAsync();
        db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = h.Id, CarId = carId, Vin = vin, ConfirmStatus = "A", DeliveryOutDate = outDate });
        await db.SaveChangesAsync();
    }

    private static async Task ContractAsync(AppDbContext db, string no, int qty, DateTime created, string? buyer = null)
    {
        var h = new DlrContract { OrgId = Org, DlrContractNo = no, DealerCode = "DL1", DealerCodeBuyer = buyer, CreatedDate = created };
        db.DlrContracts.Add(h);
        await db.SaveChangesAsync();
        db.DlrContractDetails.Add(new DlrContractDetail { OrgId = Org, ContractId = h.Id, DlrContractNo = no, ModelCode = "TUCSON", SpecCode = "S1", ColorCode = "RED", Qty = qty });
        await db.SaveChangesAsync();
    }

    private static async Task CancelAsync(AppDbContext db, string no, string contract, decimal qty, string status)
    {
        db.DlrContractCancels.Add(new DlrContractCancel { OrgId = Org, ContractCNo = no, DealerCode = "DL1", ContractCancelStatus = status, CreatedDate = Now.Date });
        db.DlrContractCancelDtls.Add(new DlrContractCancelDtl { OrgId = Org, ContractCNo = no, DlrContractNo = contract, ModelCode = "TUCSON", SpecCode = "S1", ColorCode = "RED", Qty = qty });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Ton_hop_dong_ban_le_tru_da_giao_va_huy_da_duyet()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("C1", "V1", "F"), Car("C2", "V2", "F"), Car("C3", "V3", "F"));
        await ContractAsync(db, "HD1", 5, new DateTime(2025, 1, 1));
        await ContractAsync(db, "HD2", 1, new DateTime(2026, 5, 1));                 // đã giao hết
        await ContractAsync(db, "HD_CU", 9, new DateTime(2024, 12, 31));             // trước 01/01 năm trước
        await ContractAsync(db, "HD_NGANG", 9, new DateTime(2026, 5, 1), "DL2");     // bán ngang
        await DealAsync(db, "D1", "DL1", null, "0", "C1", new DateTime(2026, 11, 2), "HD1");
        await DealAsync(db, "D2", "DL1", null, "0", "C2", new DateTime(2026, 11, 2), "HD1", status: "P");   // chưa xác nhận giao
        await DealAsync(db, "D3", "DL1", null, "0", "C3", new DateTime(2026, 11, 2), "HD2");
        await CancelAsync(db, "H1", "HD1", 2, "A");
        await CancelAsync(db, "H2", "HD1", 1, "P");                                  // phiếu hủy chưa duyệt

        var stock = await OrderSuggestionStockCalc.LoadAsync(db, Org, new[] { "DL1" }, Now);

        // 5 ký − 1 đã giao − 2 hủy đã duyệt = 2
        var row = Assert.Single(stock.RetailContractBacklog);
        Assert.Equal(("DL1", "TUCSON", "S1", "EXT1"), row.Key);
        Assert.Equal(2, row.Value);
    }

    [Fact]
    public async Task Ton_dau_ky_gom_back_order_chua_map_VIN_va_loai_xe_da_ban()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(
            Car("BO_CHUA_VIN", "", "P"),              // đếm: đơn đã duyệt, chưa có VIN
            Car("BO_CHUA_DUYET", "", "P", "S9"),      // loại: không có dòng đơn đã duyệt
            Car("BO_CHUA_XUAT", "V2", "A"),           // đếm: có lệnh nhưng chưa xuất kho
            Car("BIEN_BAN", "V3", "A"),               // loại: đã có biên bản giao
            Car("TAI_KHO", "V4", "F"),                // đếm: đại lý đã nhận
            Car("TREN_DUONG", "V5", "F"),             // đếm: đã xuất, đại lý chưa nhận
            Car("DA_BAN", "V6", "F"),                 // loại: đã giao khách
            Car("BAN_NGANG", "V7", "F"));             // tính cho DL2
        await db.SaveChangesAsync();

        var outDate = new DateTime(2026, 12, 1);
        await DeliveryOrderAsync(db, "DO2", "BO_CHUA_XUAT", "V2", null);
        await DeliveryOrderAsync(db, "DO3", "BIEN_BAN", "V3", null);
        var minutes = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB3", TranspReqType = "CARTRANSPORT", RefOrdNo = "DO3", FDlvMnStatus = "A", TDlvMnStatus = "P" };
        db.TranspDlvConfirms.Add(minutes);
        await db.SaveChangesAsync();
        db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = minutes.Id, VIN = "V3" });
        await db.SaveChangesAsync();

        await DeliveryOrderAsync(db, "DO4", "TAI_KHO", "V4", outDate);
        await DealAsync(db, "I4", "HTC", "DL1", "1", "TAI_KHO", outDate);
        await DeliveryOrderAsync(db, "DO5", "TREN_DUONG", "V5", outDate);
        await DealAsync(db, "I5", "HTC", "DL1", "1", "TREN_DUONG", null);
        await DeliveryOrderAsync(db, "DO6", "DA_BAN", "V6", outDate);
        await DealAsync(db, "I6", "HTC", "DL1", "1", "DA_BAN", outDate);
        await DealAsync(db, "R6", "DL1", null, "0", "DA_BAN", new DateTime(2026, 12, 10));
        await DeliveryOrderAsync(db, "DO7", "BAN_NGANG", "V7", outDate);
        await DealAsync(db, "I7", "HTC", "DL1", "1", "BAN_NGANG", outDate);
        await DealAsync(db, "N7", "DL1", "DL2", "0", "BAN_NGANG", new DateTime(2026, 12, 10));

        var stock = (await OrderSuggestionStockCalc.LoadAsync(db, Org, new[] { "DL1", "DL2" }, Now)).OpeningStockAndBackOrder;

        Assert.Equal(2, stock.Count);
        Assert.Equal(4, stock[("DL1", "TUCSON", "S1", "EXT1")]);
        Assert.Equal(1, stock[("DL2", "TUCSON", "S1", "EXT1")]);

        // Chỉ xem DL2 thì không thấy tồn của DL1; tổ chức khác không thấy gì.
        Assert.Equal("DL2", Assert.Single((await OrderSuggestionStockCalc.LoadAsync(db, Org, new[] { "DL2" }, Now)).OpeningStockAndBackOrder).Key.Dealer);
        Assert.Empty((await OrderSuggestionStockCalc.LoadAsync(db, Guid.NewGuid(), new[] { "DL1", "DL2" }, Now)).OpeningStockAndBackOrder);
    }
}
