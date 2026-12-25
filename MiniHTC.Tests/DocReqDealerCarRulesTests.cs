using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Đại lý lập đề nghị giấy tờ loại DEALER theo `CarDocReqCreateTypeCRRDealerX_New20230306` (2010.HTC).</summary>
public sealed class DocReqDealerCarRulesTests : IAsyncLifetime
{
    private const string Pre = "ErrHTC.CarDocReqCreateDealer_";
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime ApprovedAt = new(2026, 3, 2, 15, 30, 0); // thứ Hai
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;
    private CarVinMaster _car = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _car = new CarVinMaster { OrgId = Org, CarId = "CAR1", VIN = "VIN1", DealerCode = "D01", UnitPriceActual = 1_000m };
        _db.AddRange(_car, new CarVinMaster { OrgId = Org, CarId = "CAR2", VIN = "VIN2", DealerCode = "D01" });
        // 02/03 đến 08/03/2026: thứ Bảy và Chủ nhật là ngày nghỉ (StatusValue = 1).
        for (var i = 0; i < 7; i++)
            _db.Add(new MstCalendar { OrgId = Org, CalendarType = "WorkingDay", Date = ApprovedAt.Date.AddDays(i), StatusValue = i < 5 ? "0" : "1" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task AddGuarantee(string bank, string detailStatus, decimal value = 0m, Guid? org = null)
    {
        var g = new BankGuarantee { OrgId = org ?? Org, GuaranteeNo = "BL" + bank + detailStatus, DealerCode = "D01", BankCode = bank, Status = "A" };
        _db.Add(g);
        await _db.SaveChangesAsync();
        _db.Add(new BankGuaranteeDtl { OrgId = org ?? Org, GuaranteeId = g.Id, CarId = "CAR1", VIN = "VIN1", GuaranteeDetailStatus = detailStatus, GrtValue = value });
        await _db.SaveChangesAsync();
    }

    private async Task AddPayment(string no, string status, decimal amount, string? guaranteeNo = null)
    {
        _db.Add(new PmtPayment { OrgId = Org, PaymentNo = no, DealerCode = "D01", PaymentStatus = status });
        _db.Add(new PmtPaymentDetail { OrgId = Org, PaymentNo = no, CarId = "CAR1", GuaranteeNo = guaranteeNo, Amount = amount, AmountTotal = 9_999m });
        await _db.SaveChangesAsync();
    }

    private async Task AddA1(string type = "DEALER", bool dateOnLine = true)
    {
        var h = new DocReq { OrgId = Org, DocReqNo = "DROLD", DealerCode = "D01", TypeCRR = type, Status = "A1", ApprovedDate1 = ApprovedAt };
        _db.Add(h);
        await _db.SaveChangesAsync();
        _db.Add(new DocReqCar { OrgId = Org, DocReqId = h.Id, Vin = "VIN2", DealerCode = "D01", DRDtlStatus = "A1", ApprovedDate1 = dateOnLine ? ApprovedAt : null });
        await _db.SaveChangesAsync();
    }

    private Task<DocReqDealerCarRules.OverdueDocReq?> Overdue(int dayOfMarch, string dealer = "D01", Guid? org = null) =>
        DocReqDealerCarRules.FindOverdueA1Async(_db, org ?? Org, dealer, new DateTime(2026, 3, dayOfMarch));

    private async Task<string?> Check(DocReqDealerCarRules.OverdueDocReq? overdue = null) =>
        (await DocReqDealerCarRules.CheckCarAsync(_db, Org, _car, overdue))?.Code;

    [Theory]
    [InlineData("DEALER", "A", null)]
    [InlineData("TCGBANK", "A", null)]
    [InlineData("BIDV", "R", null)]
    [InlineData("BIDV", "C", null)]
    [InlineData("BIDV", "A", "ExistGuaranteeDetail")]
    [InlineData("DEALER", "P", "InvalidGuaranteeDetailStatus")]
    [InlineData("DEALER", "F", "InvalidGuaranteeDetailStatus")]
    public async Task Chi_nhan_bao_lanh_da_duyet_cua_dealer_hoac_tcg(string bank, string detailStatus, string? code)
    {
        await AddGuarantee(bank, detailStatus);

        Assert.Equal(code is null ? null : Pre + code, await Check());
    }

    [Fact]
    public async Task Bo_qua_bao_lanh_cua_to_chuc_khac()
    {
        await AddGuarantee("BIDV", "P", org: OtherOrg);

        Assert.Null(await Check());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task De_nghi_a1_du_4_ngay_lam_viec_thi_moi_qua_han(bool dateOnLine)
    {
        await AddA1(dateOnLine: dateOnLine);

        Assert.Null(await Overdue(4));                       // 02, 03, 04/03 = 3 ngày
        Assert.Equal(4, (await Overdue(5))!.WorkingDays);    // thêm 05/03 = 4 ngày
        Assert.Equal(5, (await Overdue(8))!.WorkingDays);    // thứ Bảy, Chủ nhật không tính
        Assert.Null(await Overdue(8, dealer: "D02"));
        Assert.Null(await Overdue(8, org: OtherOrg));
    }

    [Fact]
    public async Task De_nghi_tcg_khong_kich_hoat_luat()
    {
        await AddA1("DEALERTCG");

        Assert.Null(await Overdue(8));
    }

    [Fact]
    public async Task Chi_kiem_100_phan_tram_khi_co_de_nghi_a1_qua_han()
    {
        await AddA1();
        await AddGuarantee("DEALER", "A", 700m);
        await AddPayment("PM1", "F", 200m);
        await AddPayment("PM2", "A", 500m);           // chưa hoàn tất nên không tính
        await AddPayment("PM3", "F", 500m, "BLX");    // trả theo bảo lãnh nên không tính

        Assert.Null(await Check());
        // (200 + 700) * 100 / 1000 = 90%
        Assert.Equal(Pre + "CarIdNotDutyCompleted01", await Check(await Overdue(5)));

        await AddPayment("PM4", "F", 100m);           // đủ (300 + 700) = 100%
        Assert.Null(await Check(await Overdue(5)));
    }
}
