using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Tạo đề nghị giấy tờ NORMAL/SPECIAL theo `CarDocReqCreateNormalOrSpecialX_New20230306` (2010.HTC).</summary>
public sealed class DocReqNormalSpecialCreatorTests : IAsyncLifetime
{
    private const string Pre = "CarDocReqCreateNormalOrSpecialX_";
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(Car(Org, "1"), Car(Org, "2"), Car(OtherOrg, "9"));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Car(Guid org, string n) => new()
    { OrgId = org, CarId = "CAR" + n, VIN = "VIN" + n, DealerCode = "D01", MortageStartDate = new(2026, 1, 5) };

    private async Task AddGuarantee(string n, string bank, string status = "A", string detailStatus = "A", Guid? org = null)
    {
        var g = new BankGuarantee { OrgId = org ?? Org, GuaranteeNo = "BL" + n + bank, DealerCode = "D01", BankCode = bank, Status = status };
        _db.Add(g);
        await _db.SaveChangesAsync();
        _db.Add(new BankGuaranteeDtl { OrgId = org ?? Org, GuaranteeId = g.Id, CarId = "CAR" + n, VIN = "VIN" + n, GuaranteeDetailStatus = detailStatus });
        await _db.SaveChangesAsync();
    }

    private async Task AddDocReq(string no, string type, string status, string vin, Guid? org = null)
    {
        var d = new DocReq { OrgId = org ?? Org, DocReqNo = no, DealerCode = "D01", TypeCRR = type, Status = status };
        _db.Add(d);
        await _db.SaveChangesAsync();
        _db.Add(new DocReqCar { OrgId = org ?? Org, DocReqId = d.Id, Vin = vin, DRDtlStatus = status });
        await _db.SaveChangesAsync();
    }

    private async Task<string?> Create(string type, params string[] vins) =>
        (await DocReqNormalSpecialCreator.CreateAsync(_db,
            new DocReq { OrgId = Org, DocReqNo = "DRNEW", DealerCode = "D01", TypeCRR = type, CreatedBy = "u1" },
            vins.Select(v => new DocReqCar { OrgId = Org, Vin = v, DealerCode = "D01" }).ToList())).Code;

    private Task<DocReqCar> NewLine() => (from c in _db.DocReqCars
                                          join h in _db.DocReqs on c.DocReqId equals h.Id
                                          where h.DocReqNo == "DRNEW"
                                          select c).AsNoTracking().SingleAsync();

    [Fact]
    public async Task Normal_co_bao_lanh_ngan_hang_thi_tao_va_ngan_hang_xac_nhan_luon()
    {
        await AddGuarantee("1", "BIDV");

        Assert.Null(await Create("NORMAL", "VIN1"));

        var line = await NewLine();
        Assert.Equal(("CAR1", "P", "A", "u1"), (line.CarId, line.DRDtlStatus, line.BankApprStatus, line.BankApprBy));
        Assert.NotNull(line.BankApprDTime);
    }

    [Theory]
    [InlineData(null, "A", "A", "GrtNotFound")]
    [InlineData("BIDV", "P", "A", "GrtNotFound")]
    [InlineData("BIDV", "A", "F", "GrtNotFound")]
    [InlineData("DEALER", "A", "A", "InvalidGrtBankCodeDealer")]
    public async Task Normal_sai_bao_lanh_thi_chan(string? bank, string status, string detailStatus, string code)
    {
        if (bank is not null) await AddGuarantee("1", bank, status, detailStatus);

        Assert.Equal(Pre + code, await Create("NORMAL", "VIN1"));
        Assert.False(await _db.DocReqs.AnyAsync());
    }

    [Fact]
    public async Task Bao_lanh_va_xe_cua_to_chuc_khac_khong_duoc_tinh()
    {
        await AddGuarantee("1", "BIDV", org: OtherOrg);

        Assert.Equal(Pre + "GrtNotFound", await Create("NORMAL", "VIN1"));
        Assert.Equal("CommonAppData_CarVINNotFound", await Create("NORMAL", "VIN9"));
    }

    [Theory]
    [InlineData("P", true)]
    [InlineData("A1", true)]
    [InlineData("F", true)]
    [InlineData("R", false)]
    [InlineData("C", false)]
    public async Task Normal_xe_o_de_nghi_khac_thi_chan_theo_trang_thai(string status, bool blocked)
    {
        await AddGuarantee("1", "BIDV");
        await AddDocReq("DROLD", "DEALER", status, "VIN1");

        Assert.Equal(blocked ? Pre + "CarIdBelongToAnotherDocReq" : null, await Create("NORMAL", "VIN1"));
    }

    [Fact]
    public async Task De_nghi_cua_to_chuc_khac_khong_chan()
    {
        await AddGuarantee("1", "BIDV");
        await AddDocReq("DROLD", "NORMAL", "P", "VIN1", OtherOrg);

        Assert.Null(await Create("NORMAL", "VIN1"));
    }

    [Fact]
    public async Task Xe_co_co_FlagDocReq_0_thi_chan()
    {
        await AddGuarantee("1", "BIDV");
        (await _db.CarVinMasters.SingleAsync(c => c.VIN == "VIN1")).FlagDocReq = "0";
        await _db.SaveChangesAsync();

        Assert.Equal("CarDocReqCreateDealer_CarIdCantCreatDocReq", await Create("NORMAL", "VIN1"));
    }

    [Fact]
    public async Task Special_co_dung_mot_de_nghi_normal_thi_tao_va_cho_ngan_hang_xac_nhan()
    {
        await AddDocReq("DR1", "NORMAL", "A2", "VIN1");

        Assert.Null(await Create("SPECIAL", "VIN1"));

        var line = await NewLine();
        Assert.Equal("P", line.BankApprStatus);
        Assert.Null(line.BankApprDTime);
        Assert.Null(line.BankApprBy);
        // Lần hai: xe đã có NORMAL và SPECIAL.
        Assert.Equal(Pre + "Exist2DNGT", await Create("SPECIAL", "VIN1"));
    }

    [Fact]
    public async Task Special_thieu_hoac_sai_loai_de_nghi_truoc_thi_chan()
    {
        Assert.Equal(Pre + "NotExistDNGTNormal", await Create("SPECIAL", "VIN1"));
        await AddDocReq("DR1", "DEALER", "P", "VIN1");
        Assert.Equal(Pre + "InvalidCarDocReqPrev_TypeCRR", await Create("SPECIAL", "VIN1"));
    }

    [Fact]
    public async Task Special_bao_lanh_cho_duyet_hoac_thieu_ngay_the_chap_thi_chan()
    {
        await AddDocReq("DR1", "NORMAL", "A2", "VIN1");
        await AddDocReq("DR2", "NORMAL", "A2", "VIN2");
        await AddGuarantee("1", "BIDV", detailStatus: "P");
        (await _db.CarVinMasters.SingleAsync(c => c.VIN == "VIN2")).MortageStartDate = null;
        await _db.SaveChangesAsync();

        Assert.Equal(Pre + "InvalidGuaranteeDetailStatus", await Create("SPECIAL", "VIN1"));
        Assert.Equal("CommonAppData_CarDocReqCreateDealer_MortageStartDateNotAllowNull", await Create("SPECIAL", "VIN2"));
    }

    [Theory]
    [InlineData("P", null, Pre + "ExistRedeem")]
    [InlineData("A", "DR1", Pre + "ExistRedeem")]
    [InlineData("P", "DRKHAC", null)]
    [InlineData("R", "DR1", null)]
    public async Task Special_xe_da_co_de_nghi_giai_chap(string status, string? drListCode, string? code)
    {
        await AddDocReq("DR1", "NORMAL", "A2", "VIN1");
        _db.Add(new RedeemRequestLine { OrgId = Org, VIN = "VIN1", DMReqDtlStatus = status, DRListCode = drListCode });
        await _db.SaveChangesAsync();

        Assert.Equal(code, await Create("SPECIAL", "VIN1"));
    }

    [Fact]
    public async Task Special_xe_da_co_de_nghi_giao_ho_so_thi_chan()
    {
        await AddDocReq("DR1", "NORMAL", "A2", "VIN1");
        _db.Add(new RedeemInvoiceRequestLine { OrgId = Org, VIN = "VIN1", RDReqIvDtlStatus = "A" });
        await _db.SaveChangesAsync();

        Assert.Equal(Pre + "ExistRDInvoice", await Create("SPECIAL", "VIN1"));
    }

    [Theory]
    [InlineData("VCB", Pre + "InvlaidGrtBankCode")]
    [InlineData("BIDV", null)]
    public async Task Special_cac_xe_phai_cung_ngan_hang_bao_lanh(string bank2, string? code)
    {
        await AddDocReq("DR1", "NORMAL", "A2", "VIN1");
        await AddDocReq("DR2", "NORMAL", "A2", "VIN2");
        await AddGuarantee("1", "BIDV");
        await AddGuarantee("2", bank2, "F", "F");

        Assert.Equal(code, await Create("SPECIAL", "VIN1", "VIN2"));
    }
}
