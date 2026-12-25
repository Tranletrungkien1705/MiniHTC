using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Bảng kê hóa đơn theo xe khi duyệt/hủy, theo `VAT_HTCInvoiceApproveX` (2010.HTC BizHTC.HDDTIntergration.cs:5694).</summary>
public sealed class HtcInvoiceCarListTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "CAR1" },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", CarId = "CAR2" },
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "VIN3", CarId = "CAR3" });   // xe của tổ chức khác
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<VatInvoice> InvoiceAsync(string code, string? source, params string[] vins)
    {
        var inv = new VatInvoice
        {
            OrgId = Org, HTCInvoiceCode = code, HTCInvoiceNo = "0000123", HTCInvoiceDate = new(2026, 12, 20), DealerCode = "DL01",
            SourceInvoiceCode = source, VatHTCStatus = "F", CreatedDate = new(2026, 12, 1), CreatedBy = "tao"
        };
        _db.Add(inv);
        await _db.SaveChangesAsync();
        _db.AddRange(vins.Select(v => new VatInvoiceCar { OrgId = Org, VatInvoiceId = inv.Id, VIN = v, HTCStatusDetail = "F" }));
        await _db.SaveChangesAsync();
        return inv;
    }

    [Fact]
    public async Task Duyet_sinh_bang_ke_theo_xe_va_huy_thi_xoa()
    {
        var inv = await InvoiceAsync("HD001", "INVOICEROOT", "VIN1", "VIN2", "VIN3");

        await HtcInvoiceCarList.ApproveAsync(_db, inv);
        await HtcInvoiceCarList.ApproveAsync(_db, inv);   // gọi lại không nhân đôi dòng

        var list = await _db.InvoiceLists.AsNoTracking().SingleAsync();
        Assert.Equal(("HD001", new DateTime(2026, 12, 1), "tao"), (list.InvoiceListCode, list.CreatedDate, list.CreatedBy));
        var lines = await _db.InvoiceLines.AsNoTracking().OrderBy(l => l.CarId).ToListAsync();
        Assert.Equal(new[] { "CAR1", "CAR2" }, lines.Select(l => l.CarId));
        Assert.All(lines, l => Assert.Equal((list.Id, "HD001", "0000123", new DateTime(2026, 12, 20), "DL01"),
            (l.ListId, l.InvoiceListCode, l.InvoiceNo, l.InvoiceDate!.Value, l.InvoiceDealerCode)));

        await HtcInvoiceCarList.RemoveAsync(_db, inv);
        Assert.Empty(await _db.InvoiceLines.ToListAsync());
        Assert.Empty(await _db.InvoiceLists.ToListAsync());
    }

    [Fact]
    public async Task Hoa_don_dieu_chinh_khong_sinh_bang_ke()
    {
        await HtcInvoiceCarList.ApproveAsync(_db, await InvoiceAsync("HDDC1", "INVOICEADJ", "VIN1"));

        Assert.Empty(await _db.InvoiceLists.ToListAsync());
        Assert.Empty(await _db.InvoiceLines.ToListAsync());
    }

    [Fact]
    public async Task Xe_da_co_trong_bang_ke_khac_khong_them_lai_va_huy_giu_bang_ke_con_xe()
    {
        var manual = new InvoiceList { OrgId = Org, InvoiceListCode = "IVL1" };
        _db.Add(manual);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new InvoiceLine { OrgId = Org, ListId = manual.Id, InvoiceListCode = "IVL1", CarId = "CAR1", Vin = "VIN1", InvoiceNo = "1" },
            new InvoiceLine { OrgId = Org, ListId = manual.Id, InvoiceListCode = "IVL1", CarId = "CAR9", Vin = "VIN9", InvoiceNo = "2" });
        await _db.SaveChangesAsync();
        var inv = await InvoiceAsync("HD001", "INVOICEREPLACE", "VIN1", "VIN2");

        await HtcInvoiceCarList.ApproveAsync(_db, inv);
        Assert.Equal("CAR2", (await _db.InvoiceLines.AsNoTracking().SingleAsync(l => l.InvoiceListCode == "HD001")).CarId);

        await HtcInvoiceCarList.RemoveAsync(_db, inv);
        Assert.Equal("CAR9", (await _db.InvoiceLines.AsNoTracking().SingleAsync()).CarId);
        Assert.Equal("IVL1", (await _db.InvoiceLists.AsNoTracking().SingleAsync()).InvoiceListCode);
    }

    [Fact]
    public async Task Module_tai_chinh_duyet_sinh_va_huy_xoa_trong_cung_giao_dich()
    {
        await ExecAsync(@"
            CREATE TABLE Fin_VAT_HTCInvoice (HTCInvoiceCode TEXT, HTCInvoiceNo TEXT, HTCInvoiceDate TEXT, DealerCode TEXT,
                SourceInvoiceCode TEXT, InvoiceAdjType TEXT, CreatedDate TEXT, CreatedBy TEXT);
            CREATE TABLE Fin_VAT_HTCInvoiceDetail (HTCInvoiceCode TEXT, VIN TEXT, HTCStatusDetail TEXT, IsDeviceRow INT);
            CREATE TABLE Fin_Car_InvoiceList (InvoiceListCode TEXT PRIMARY KEY, CreatedDate TEXT, CreatedBy TEXT, FlagActive TEXT, LogLUDateTime TEXT, LogLUBy TEXT);
            CREATE TABLE Fin_Car_InvoiceListDetail (Id INTEGER PRIMARY KEY AUTOINCREMENT, CarId TEXT, VIN TEXT, InvoiceListCode TEXT,
                InvoiceNo TEXT, InvoiceDate TEXT, InvoiceDealerCode TEXT, FlagActive TEXT, LogLUDateTime TEXT, LogLUBy TEXT);
            INSERT INTO Fin_VAT_HTCInvoice VALUES
                ('hd001', '0000123', '2026-12-20', 'DL01', 'INVOICEROOT', '', '2026-12-01', 'tao'),
                ('HDDC1', '0000124', '2026-12-21', 'DL01', 'INVOICEADJ', 'ADJINCREASE', '2026-12-01', 'tao');
            INSERT INTO Fin_VAT_HTCInvoiceDetail VALUES ('hd001', 'VIN1', 'F', 0), ('hd001', 'VIN1', 'F', 1), ('HDDC1', 'VIN2', 'F', 0);");

        await using var tx = await _cn.BeginTransactionAsync();
        await HtcInvoiceCarList.ApproveFinAsync(_cn, tx, Org, "HDDC1", "2026-12-25 10:00:00", "duyet");
        Assert.Empty(await RowsAsync(tx));

        await HtcInvoiceCarList.ApproveFinAsync(_cn, tx, Org, "hd001", "2026-12-25 10:00:00", "duyet");
        Assert.Equal(new[] { "HD001|tao|CAR1|VIN1|0000123|2026-12-20|DL01" }, await RowsAsync(tx));

        await HtcInvoiceCarList.RemoveFinAsync(_cn, tx, Org, "hd001");
        Assert.Empty(await RowsAsync(tx));
        await tx.CommitAsync();
    }

    private async Task ExecAsync(string sql)
    {
        await using var cmd = _cn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<List<string>> RowsAsync(System.Data.Common.DbTransaction tx)
    {
        await using var cmd = _cn.CreateCommand();
        cmd.Transaction = (SqliteTransaction)tx;
        cmd.CommandText = @"SELECT h.InvoiceListCode || '|' || h.CreatedBy || '|' || COALESCE(d.CarId || '|' || d.VIN || '|' || d.InvoiceNo || '|' || d.InvoiceDate || '|' || d.InvoiceDealerCode, '')
                            FROM Fin_Car_InvoiceList h LEFT JOIN Fin_Car_InvoiceListDetail d ON d.InvoiceListCode = h.InvoiceListCode";
        var rows = new List<string>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync()) rows.Add(rd.GetString(0));
        return rows;
    }
}
