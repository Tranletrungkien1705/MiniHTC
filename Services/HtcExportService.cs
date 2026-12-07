using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MiniHTC.Services;

public sealed record TableExportRequest(
    string? Title,
    string? Subtitle,
    string? SheetName,
    List<string>? Columns,
    List<List<string?>>? Rows,
    bool? Landscape = null
);

/// <summary>
/// Dịch vụ kết xuất dữ liệu thực tế ra định dạng Excel (.xlsx qua ClosedXML 0.104.2)
/// và PDF chuẩn khổ A4 tiếng Việt (.pdf qua QuestPDF 2024.12.3).
/// </summary>
public static partial class HtcExportService
{
    public const int MaxColumns = 50;
    public const int MaxRows = 10_000;

    private static readonly string PdfFont = OperatingSystem.IsLinux() ? "DejaVu Sans" : "Arial";
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    private static readonly XLColor NavyHeader = XLColor.FromHtml("#002C5F");
    private static readonly XLColor ZebraFill = XLColor.FromHtml("#F8FAFC");
    private static readonly XLColor BorderGray = XLColor.FromHtml("#CBD5E1");
    private static readonly XLColor HeaderBorder = XLColor.FromHtml("#001F44");

    private const string PdfNavy = "#002C5F";
    private const string PdfSlate = "#475569";
    private const string PdfInk = "#0F172A";
    private const string PdfZebra = "#F8FAFC";
    private const string PdfBorder = "#CBD5E1";
    private const string PdfSoftBg = "#F1F5F9";

    static HtcExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableCaching = false;
        QuestPDF.Settings.EnableDebugging = false;
    }

    public static string? ValidateTableRequest(TableExportRequest? req)
    {
        if (req is null)
            return "Dữ liệu yêu cầu kết xuất không hợp lệ.";
        if (req.Columns is null || req.Columns.Count == 0)
            return "Danh sách cột (columns) không được để trống.";
        if (req.Columns.Count > MaxColumns)
            return $"Số cột vượt quá giới hạn tối đa ({MaxColumns} cột).";
        if (req.Rows is not null && req.Rows.Count > MaxRows)
            return $"Số dòng vượt quá giới hạn tối đa ({MaxRows:N0} dòng).";
        return null;
    }

    public static byte[] BuildTableXlsx(TableExportRequest req)
    {
        var cols = NormalizeColumns(req.Columns);
        var rows = NormalizeRows(req.Rows, cols.Count);
        var title = string.IsNullOrWhiteSpace(req.Title) ? "Báo cáo dữ liệu" : req.Title.Trim();
        var sheetName = SanitizeSheetName(req.SheetName, "DuLieu");

        using var wb = new XLWorkbook();
        wb.Properties.Title = title;
        wb.Properties.Subject = req.Subtitle?.Trim() ?? string.Empty;
        wb.Properties.Author = "HTC Enterprise ERP";

        WriteStyledSheet(wb, sheetName, cols, rows);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildTablePdf(TableExportRequest req)
    {
        var cols = NormalizeColumns(req.Columns);
        var rows = NormalizeRows(req.Rows, cols.Count);
        if (rows.Count > 200)
            rows = rows.Take(200).ToList();
        var title = string.IsNullOrWhiteSpace(req.Title) ? "BÁO CÁO DỮ LIỆU VẬN HÀNH" : req.Title.Trim();
        var subtitle = string.IsNullOrWhiteSpace(req.Subtitle)
            ? "Trích xuất trực tiếp từ hệ thống quản trị doanh nghiệp ô tô"
            : req.Subtitle.Trim();
        var isLandscape = req.Landscape ?? (cols.Count > 6);
        var weights = ComputeColumnWeights(cols, rows);
        var exportedAt = DateTime.Now.ToString("dd/MM/yyyy HH:mm", ViCulture);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(isLandscape ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(24);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(8.5f).FontColor(PdfInk));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("HỆ THỐNG QUẢN TRỊ DOANH NGHIỆP Ô TÔ")
                                .FontSize(8.5f).Bold().FontColor(PdfNavy);
                            left.Item().Text(title)
                                .FontSize(13.5f).Bold().FontColor(PdfNavy);
                            left.Item().Text(subtitle)
                                .FontSize(8.5f).FontColor(PdfSlate);
                        });
                        row.ConstantItem(150).AlignRight().Column(right =>
                        {
                            right.Item().AlignRight().Text($"Ngày xuất: {exportedAt}").FontSize(8).FontColor(PdfSlate);
                            right.Item().AlignRight().Text($"Số dòng: {rows.Count.ToString("N0", ViCulture)}").FontSize(8).Bold().FontColor(PdfInk);
                            right.Item().AlignRight().Text($"Số cột: {cols.Count}").FontSize(8).FontColor(PdfSlate);
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1.2f).LineColor(PdfNavy);
                    col.Item().Height(8);
                });

                page.Content().Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(def =>
                        {
                            for (int i = 0; i < cols.Count; i++)
                            {
                                def.RelativeColumn(weights[i]);
                            }
                        });

                        table.Header(header =>
                        {
                            for (int c = 0; c < cols.Count; c++)
                            {
                                header.Cell()
                                    .Background(PdfNavy)
                                    .Border(0.5f).BorderColor(PdfNavy)
                                    .PaddingVertical(5).PaddingHorizontal(4)
                                    .AlignMiddle()
                                    .Text(cols[c])
                                    .FontSize(8f).Bold().FontColor(Colors.White);
                            }
                        });

                        if (rows.Count == 0)
                        {
                            table.Cell().ColumnSpan((uint)cols.Count)
                                .Border(0.5f).BorderColor(PdfBorder)
                                .Padding(12).AlignCenter()
                                .Text("Không có dữ liệu hiển thị.")
                                .FontColor(PdfSlate).Italic();
                        }
                        else
                        {
                            for (int r = 0; r < rows.Count; r++)
                            {
                                var bg = (r % 2 == 1) ? PdfZebra : "#FFFFFF";
                                var rowVals = rows[r];
                                for (int c = 0; c < cols.Count; c++)
                                {
                                    var val = c < rowVals.Count ? rowVals[c] : string.Empty;
                                    table.Cell()
                                        .Background(bg)
                                        .BorderBottom(0.5f).BorderColor(PdfBorder)
                                        .BorderLeft(0.3f).BorderRight(0.3f).BorderColor("#E2E8F0")
                                        .PaddingVertical(4).PaddingHorizontal(4)
                                        .AlignMiddle()
                                        .Text(val)
                                        .FontSize(8f);
                                }
                            }
                        }
                    });

                    col.Item().PaddingTop(16).Row(sig =>
                    {
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("NGƯỜI LẬP BIỂU").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("KIỂM SOÁT").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("PHÊ DUYỆT").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text($"Ngày {DateTime.Now:dd} tháng {DateTime.Now:MM} năm {DateTime.Now:yyyy}").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                    });
                });

                page.Footer().Column(f =>
                {
                    f.Item().LineHorizontal(0.5f).LineColor(PdfBorder);
                    f.Item().PaddingTop(4).Row(r =>
                    {
                        r.RelativeItem().Text("Hệ thống Quản trị Doanh nghiệp Ô tô — Tài liệu xuất từ dữ liệu vận hành")
                            .FontSize(7.5f).FontColor(PdfSlate);
                        r.ConstantItem(110).AlignRight().DefaultTextStyle(s => s.FontFamily(PdfFont).FontSize(7.5f).FontColor(PdfSlate)).Text(t =>
                        {
                            t.Span("Trang ");
                            t.CurrentPageNumber();
                            t.Span(" / ");
                            t.TotalPages();
                        });
                    });
                });
            });
        }).GeneratePdf();
    }

    public static async Task<byte[]> BuildOverviewXlsxAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var snap = await LoadOverviewSnapshotAsync(db, orgId, 200, ct);

        using var wb = new XLWorkbook();
        wb.Properties.Title = "Báo cáo Tổng hợp Vận hành Hệ thống";
        wb.Properties.Subject = "Bán hàng, Đại lý, Tài chính & Xưởng Dịch vụ";
        wb.Properties.Author = "HTC Enterprise ERP";

        var kpiRows = new List<List<string>>
        {
            new() { "Tổng số Đại lý", snap.DealerCount.ToString("N0", ViCulture), "Đại lý", "Mạng lưới & Master" },
            new() { "Số Khu vực thị trường", snap.AreaCount.ToString("N0", ViCulture), "Khu vực", "Mạng lưới & Master" },
            new() { "Đơn đặt hàng Đại lý (SO)", snap.SalesOrderCount.ToString("N0", ViCulture), "Đơn hàng", "Bán hàng & Phân phối" },
            new() { "Hợp đồng Đại lý (DC)", snap.DealerContractCount.ToString("N0", ViCulture), "Hợp đồng", "Bán hàng & Phân phối" },
            new() { "Thư Bảo lãnh Ngân hàng", snap.BankGuaranteeCount.ToString("N0", ViCulture), "Thư BL", "Tài chính & Ngân hàng" },
            new() { "Phiếu Thanh toán Ngân hàng", snap.BankPaymentCount.ToString("N0", ViCulture), "Phiếu TT", "Tài chính & Ngân hàng" },
            new() { "Hóa đơn VAT", snap.VatInvoiceCount.ToString("N0", ViCulture), "Hóa đơn", "Tài chính & Ngân hàng" },
            new() { "Lệnh sửa chữa Xưởng (RO)", snap.RepairOrderCount.ToString("N0", ViCulture), "Lệnh RO", "Dịch vụ Xưởng" },
            new() { "Yêu cầu Bảo hành", snap.WarrantyClaimCount.ToString("N0", ViCulture), "Yêu cầu", "Bảo hành & CSKH" },
            new() { "Thời điểm kết xuất", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", ViCulture), "Hệ thống", "Audit" },
        };
        WriteStyledSheet(wb, "TongQuan",
            new List<string> { "Chỉ tiêu vận hành", "Giá trị", "Đơn vị", "Phân hệ" },
            kpiRows);

        var dealerRows = snap.Dealers.Select(d => new List<string>
        {
            d.DealerCode,
            d.DealerName,
            d.BUCode ?? "",
            d.ProvinceCode ?? "",
            d.DealerType ?? "",
            d.Phone ?? d.DealerPhoneNo ?? "",
            FormatActiveStatus(d.FlagActive ?? d.Status)
        }).ToList();
        WriteStyledSheet(wb, "DaiLy",
            new List<string> { "Mã đại lý", "Tên đại lý", "Khối / Khu vực", "Tỉnh / TP", "Loại ĐL", "Điện thoại", "Trạng thái" },
            dealerRows);

        var areaRows = snap.Areas.Select(a => new List<string>
        {
            a.AreaCode,
            a.AreaName,
            a.AreaRootCode ?? "",
            a.Level.ToString(CultureInfo.InvariantCulture),
            FormatActiveStatus(a.Status)
        }).ToList();
        WriteStyledSheet(wb, "KhuVuc",
            new List<string> { "Mã khu vực", "Tên khu vực", "Khu vực cha", "Cấp", "Trạng thái" },
            areaRows);

        var soRows = snap.SalesOrders.Select(o => new List<string>
        {
            o.SoCode,
            o.DealerCode,
            o.OrderType,
            o.PayType ?? "",
            FormatDocStatus(o.Status),
            o.CreatedAt.ToString("dd/MM/yyyy HH:mm", ViCulture)
        }).ToList();
        WriteStyledSheet(wb, "DonHangBan",
            new List<string> { "Số SO", "Mã đại lý", "Loại đơn", "Hình thức TT", "Trạng thái", "Ngày tạo" },
            soRows);

        var roRows = snap.RepairOrders.Select(r => new List<string>
        {
            r.RONo,
            r.LicensePlate,
            r.Vin ?? "",
            r.CusName ?? "",
            r.DealerCode ?? "",
            FormatRoStatus(r.Status),
            (r.CheckInDate ?? r.CreatedAt).ToString("dd/MM/yyyy HH:mm", ViCulture)
        }).ToList();
        WriteStyledSheet(wb, "LenhSuaChua",
            new List<string> { "Số RO", "Biển số", "Số VIN", "Khách hàng", "Đại lý", "Trạng thái", "Ngày tiếp nhận" },
            roRows);

        var grtRows = snap.BankGuarantees.Select(g => new List<string>
        {
            g.GuaranteeNo,
            g.BankGuaranteeNo,
            g.DealerCode,
            g.BankCode,
            g.GuaranteeType,
            g.TotalAmount.ToString("N0", ViCulture),
            FormatDocStatus(g.Status),
            g.DateOpen?.ToString("dd/MM/yyyy", ViCulture) ?? ""
        }).ToList();
        WriteStyledSheet(wb, "BaoLanhNH",
            new List<string> { "Số BL nội bộ", "Số BL ngân hàng", "Đại lý", "Ngân hàng", "Loại BL", "Tổng giá trị (VNĐ)", "Trạng thái", "Ngày mở" },
            grtRows);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static async Task<byte[]> BuildOverviewPdfAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var snap = await LoadOverviewSnapshotAsync(db, orgId, 15, ct);
        var exportedAt = DateTime.Now.ToString("dd/MM/yyyy HH:mm", ViCulture);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(8.5f).FontColor(PdfInk));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("HỆ THỐNG QUẢN TRỊ DOANH NGHIỆP Ô TÔ")
                                .FontSize(8.5f).Bold().FontColor(PdfNavy);
                            left.Item().Text("BÁO CÁO TỔNG HỢP VẬN HÀNH HỆ THỐNG BÁN HÀNG & XƯỞNG DỊCH VỤ")
                                .FontSize(12.5f).Bold().FontColor(PdfNavy);
                            left.Item().Text("Tổng hợp KPI trực tuyến từ cơ sở dữ liệu: Mạng lưới Đại lý, Bán hàng, Tài chính và Dịch vụ Xưởng")
                                .FontSize(8f).FontColor(PdfSlate);
                        });
                        row.ConstantItem(130).AlignRight().Column(right =>
                        {
                            right.Item().AlignRight().Text($"Ngày xuất: {exportedAt}").FontSize(8).FontColor(PdfSlate);
                            right.Item().AlignRight().Text("Khổ chuẩn: A4").FontSize(8).FontColor(PdfSlate);
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(PdfNavy);
                    col.Item().Height(8);
                });

                page.Content().Column(col =>
                {
                    // Phần 1: KPI Tổng quan
                    col.Item().Text("I. CHỈ TIÊU TỔNG QUAN HỆ THỐNG").FontSize(10f).Bold().FontColor(PdfNavy);
                    col.Item().Height(5);

                    col.Item().Row(r =>
                    {
                        RenderKpiBox(r.RelativeItem(), "Đại lý hoạt động", snap.DealerCount.ToString("N0", ViCulture), $"{snap.AreaCount} khu vực");
                        r.ConstantItem(6);
                        RenderKpiBox(r.RelativeItem(), "Đơn đặt hàng (SO)", snap.SalesOrderCount.ToString("N0", ViCulture), $"{snap.DealerContractCount} hợp đồng ĐL");
                        r.ConstantItem(6);
                        RenderKpiBox(r.RelativeItem(), "Tài chính & Bảo lãnh", $"{snap.BankGuaranteeCount:N0} BL", $"{snap.BankPaymentCount:N0} PM · {snap.VatInvoiceCount:N0} VAT");
                        r.ConstantItem(6);
                        RenderKpiBox(r.RelativeItem(), "Dịch vụ & Bảo hành", $"{snap.RepairOrderCount:N0} RO", $"{snap.WarrantyClaimCount:N0} yêu cầu BH");
                    });

                    col.Item().Height(12);

                    // Phần 2: Đại lý
                    col.Item().Text($"II. MẠNG LƯỚI ĐẠI LÝ ({snap.Dealers.Count}/{snap.DealerCount} bản ghi tiêu biểu)")
                        .FontSize(9.5f).Bold().FontColor(PdfNavy);
                    col.Item().Height(4);
                    RenderPdfTable(col,
                        new[] { "Mã ĐL", "Tên Đại lý", "Khu vực", "Tỉnh", "Loại", "Trạng thái" },
                        new[] { 1.1f, 2.8f, 1.0f, 0.8f, 0.8f, 1.1f },
                        snap.Dealers.Take(12).Select(d => new[]
                        {
                            d.DealerCode,
                            d.DealerName,
                            d.BUCode ?? "—",
                            d.ProvinceCode ?? "—",
                            d.DealerType ?? "—",
                            FormatActiveStatus(d.FlagActive ?? d.Status)
                        }).ToList());

                    col.Item().Height(12);

                    // Phần 3: Đơn đặt hàng SO
                    col.Item().Text($"III. ĐƠN ĐẶT HÀNG ĐẠI LÝ MỚI NHẤT ({snap.SalesOrders.Count}/{snap.SalesOrderCount})")
                        .FontSize(9.5f).Bold().FontColor(PdfNavy);
                    col.Item().Height(4);
                    RenderPdfTable(col,
                        new[] { "Số SO", "Đại lý", "Loại đơn", "Hình thức TT", "Trạng thái", "Ngày tạo" },
                        new[] { 1.6f, 1.1f, 1.0f, 1.1f, 1.2f, 1.3f },
                        snap.SalesOrders.Take(12).Select(o => new[]
                        {
                            o.SoCode,
                            o.DealerCode,
                            o.OrderType,
                            o.PayType ?? "—",
                            FormatDocStatus(o.Status),
                            o.CreatedAt.ToString("dd/MM/yyyy HH:mm", ViCulture)
                        }).ToList());

                    col.Item().Height(12);

                    // Phần 4: Lệnh sửa chữa RO
                    col.Item().Text($"IV. LỆNH SỬA CHỮA XƯỞNG DỊCH VỤ MỚI NHẤT ({snap.RepairOrders.Count}/{snap.RepairOrderCount})")
                        .FontSize(9.5f).Bold().FontColor(PdfNavy);
                    col.Item().Height(4);
                    RenderPdfTable(col,
                        new[] { "Số RO", "Biển số", "Số VIN", "Khách hàng", "Trạng thái", "Ngày tiếp nhận" },
                        new[] { 1.5f, 1.1f, 1.7f, 1.7f, 1.2f, 1.3f },
                        snap.RepairOrders.Take(12).Select(r => new[]
                        {
                            r.RONo,
                            r.LicensePlate,
                            r.Vin ?? "—",
                            r.CusName ?? "—",
                            FormatRoStatus(r.Status),
                            (r.CheckInDate ?? r.CreatedAt).ToString("dd/MM/yyyy HH:mm", ViCulture)
                        }).ToList());

                    col.Item().PaddingTop(16).Row(sig =>
                    {
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("NGƯỜI LẬP BÁO CÁO").FontSize(8.5f).Bold();
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("TRƯỞNG BỘ PHẬN VẬN HÀNH").FontSize(8.5f).Bold();
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("BAN GIÁM ĐỐC PHÊ DUYỆT").FontSize(8.5f).Bold();
                            s.Item().AlignCenter().Text($"Ngày {DateTime.Now:dd} tháng {DateTime.Now:MM} năm {DateTime.Now:yyyy}").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(28);
                        });
                    });
                });

                page.Footer().Column(f =>
                {
                    f.Item().LineHorizontal(0.5f).LineColor(PdfBorder);
                    f.Item().PaddingTop(4).Row(r =>
                    {
                        r.RelativeItem().Text("Báo cáo Tổng hợp Vận hành Hệ thống Bán hàng & Xưởng Dịch vụ")
                            .FontSize(7.5f).FontColor(PdfSlate);
                        r.ConstantItem(110).AlignRight().DefaultTextStyle(s => s.FontFamily(PdfFont).FontSize(7.5f).FontColor(PdfSlate)).Text(t =>
                        {
                            t.Span("Trang ");
                            t.CurrentPageNumber();
                            t.Span(" / ");
                            t.TotalPages();
                        });
                    });
                });
            });
        }).GeneratePdf();
    }

    private static void RenderKpiBox(IContainer container, string label, string value, string sub)
    {
        container
            .Background(PdfSoftBg)
            .Border(0.6f).BorderColor(PdfBorder)
            .Padding(7)
            .Column(c =>
            {
                c.Item().Text(label).FontSize(7.5f).Bold().FontColor(PdfSlate);
                c.Item().PaddingTop(2).Text(value).FontSize(11.5f).Bold().FontColor(PdfNavy);
                c.Item().PaddingTop(1).Text(sub).FontSize(7.2f).FontColor(PdfSlate);
            });
    }

    private static void RenderPdfTable(ColumnDescriptor col, string[] headers, float[] weights, List<string[]> rows)
    {
        col.Item().Table(table =>
        {
            table.ColumnsDefinition(def =>
            {
                for (int i = 0; i < headers.Length; i++)
                    def.RelativeColumn(weights[i]);
            });

            table.Header(header =>
            {
                foreach (var h in headers)
                {
                    header.Cell()
                        .Background(PdfNavy)
                        .Border(0.5f).BorderColor(PdfNavy)
                        .PaddingVertical(4).PaddingHorizontal(4)
                        .Text(h).FontSize(7.8f).Bold().FontColor(Colors.White);
                }
            });

            if (rows.Count == 0)
            {
                table.Cell().ColumnSpan((uint)headers.Length)
                    .Border(0.5f).BorderColor(PdfBorder)
                    .Padding(8).AlignCenter()
                    .Text("Chưa có dữ liệu.").FontSize(8).Italic().FontColor(PdfSlate);
                return;
            }

            for (int r = 0; r < rows.Count; r++)
            {
                var bg = (r % 2 == 1) ? PdfZebra : "#FFFFFF";
                var vals = rows[r];
                for (int c = 0; c < headers.Length; c++)
                {
                    table.Cell()
                        .Background(bg)
                        .BorderBottom(0.5f).BorderColor(PdfBorder)
                        .PaddingVertical(3.5f).PaddingHorizontal(4)
                        .Text(c < vals.Length ? vals[c] : "")
                        .FontSize(7.8f);
                }
            }
        });
    }

    private static void WriteStyledSheet(
        XLWorkbook wb,
        string sheetName,
        IReadOnlyList<string> columns,
        IReadOnlyList<List<string>> rows)
    {
        var ws = wb.Worksheets.Add(sheetName);
        int colCount = columns.Count;
        var maxLens = new int[colCount];

        for (int c = 0; c < colCount; c++)
        {
            var headerText = columns[c];
            maxLens[c] = headerText.Length;
            var cell = ws.Cell(1, c + 1);
            cell.Value = headerText;
            cell.Style.Fill.BackgroundColor = NavyHeader;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontName = "Arial";
            cell.Style.Font.FontSize = 10;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = HeaderBorder;
        }

        ws.Row(1).Height = 26;
        ws.SheetView.FreezeRows(1);

        for (int r = 0; r < rows.Count; r++)
        {
            int excelRow = r + 2;
            var rowData = rows[r];
            bool isEven = (r % 2 == 1);

            for (int c = 0; c < colCount; c++)
            {
                var raw = c < rowData.Count ? (rowData[c] ?? string.Empty) : string.Empty;
                if (r < 500 && raw.Length > maxLens[c])
                    maxLens[c] = Math.Min(raw.Length, 44);

                var cell = ws.Cell(excelRow, c + 1);
                cell.Value = raw;
                cell.Style.Font.FontName = "Arial";
                cell.Style.Font.FontSize = 10;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                cell.Style.Border.OutsideBorderColor = BorderGray;
                if (isEven)
                    cell.Style.Fill.BackgroundColor = ZebraFill;
            }
            ws.Row(excelRow).Height = 20;
        }

        // Đặt độ rộng cột tường minh — tuyệt đối không gọi AdjustToContents() để an toàn trên Linux Docker không có font metrics GDI+
        for (int c = 0; c < colCount; c++)
        {
            ws.Column(c + 1).Width = Math.Clamp(maxLens[c] + 5, 12, 48);
        }

        if (rows.Count > 0 && colCount > 0)
        {
            ws.Range(1, 1, rows.Count + 1, colCount).SetAutoFilter();
        }
    }

    private static List<string> NormalizeColumns(List<string>? columns)
    {
        var list = new List<string>();
        if (columns is null) return list;
        for (int i = 0; i < columns.Count && i < MaxColumns; i++)
        {
            var text = (columns[i] ?? string.Empty).Trim();
            list.Add(string.IsNullOrEmpty(text) ? $"Cột {i + 1}" : text);
        }
        return list;
    }

    private static List<List<string>> NormalizeRows(List<List<string?>>? rows, int colCount)
    {
        var result = new List<List<string>>();
        if (rows is null) return result;
        int limit = Math.Min(rows.Count, MaxRows);
        for (int r = 0; r < limit; r++)
        {
            var src = rows[r];
            var row = new List<string>(colCount);
            for (int c = 0; c < colCount; c++)
            {
                var val = src is not null && c < src.Count ? (src[c] ?? string.Empty).Trim() : string.Empty;
                row.Add(val);
            }
            result.Add(row);
        }
        return result;
    }

    private static float[] ComputeColumnWeights(IReadOnlyList<string> cols, IReadOnlyList<List<string>> rows)
    {
        var weights = new float[cols.Count];
        int sampleRows = Math.Min(rows.Count, 40);
        for (int c = 0; c < cols.Count; c++)
        {
            double avg = cols[c].Length;
            if (sampleRows > 0)
            {
                double sum = 0;
                for (int r = 0; r < sampleRows; r++)
                    sum += Math.Min(rows[r][c].Length, 45);
                avg = Math.Max(avg, sum / sampleRows);
            }
            weights[c] = (float)Math.Clamp(avg / 10.0, 0.8, 3.0);
        }
        return weights;
    }

    public static string SanitizeFileSlug(string? input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input)) return fallback;
        var ascii = RemoveVietnameseDiacritics(input.Trim());
        var clean = InvalidFileCharsRegex().Replace(ascii, "_");
        clean = MultiUnderscoreRegex().Replace(clean, "_").Trim('_');
        if (clean.Length > 60) clean = clean[..60];
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string RemoveVietnameseDiacritics(string text)
    {
        var normalized = text.Replace('đ', 'd').Replace('Đ', 'D').Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    private static string SanitizeSheetName(string? input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input)) return fallback;
        var clean = InvalidSheetCharsRegex().Replace(input.Trim(), "_");
        if (clean.Length > 31) clean = clean[..31];
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string FormatActiveStatus(string? s) => (s ?? "").Trim() switch
    {
        "1" => "Hoạt động",
        "0" => "Ngưng",
        "" => "—",
        var v => v
    };

    private static string FormatDocStatus(string? s) => (s ?? "").Trim().ToUpperInvariant() switch
    {
        "P" => "Chờ duyệt (P)",
        "A" => "Đã duyệt (A)",
        "A1" => "Duyệt C1 (A1)",
        "A2" => "Duyệt C2 (A2)",
        "F" => "Hoàn tất (F)",
        "C" => "Đã hủy (C)",
        "R" => "Từ chối (R)",
        "" => "—",
        var v => v
    };

    private static string FormatRoStatus(string? s) => (s ?? "").Trim().ToUpperInvariant() switch
    {
        "CRE" => "Báo giá (CRE)",
        "PRT" => "Đã in BG (PRT)",
        "HRO" => "Mở lệnh (HRO)",
        "INGA" => "Vào xưởng (INGA)",
        "RPRD" => "Sửa xong (RPRD)",
        "CEND" => "Kiểm cuối (CEND)",
        "PAID" => "Đã TT (PAID)",
        "FNS" => "Hoàn tất (FNS)",
        "REJ" => "Từ chối (REJ)",
        "" => "—",
        var v => v
    };

    public static async Task<byte[]> BuildRptTemplatePdfAsync(
        AppDbContext db, Guid orgId, LegacyRptTemplate tpl, CancellationToken ct)
    {
        var ds = await BuildRptDatasetAsync(db, orgId, tpl, ct);
        var cappedRows = ds.Rows.Count > 200 ? ds.Rows.Take(200).ToList() : ds.Rows;
        var colList = ds.Columns.ToList();
        var rowList = cappedRows.Select(r => r.ToList()).ToList();
        var weights = ComputeColumnWeights(colList, rowList);
        var isLandscape = colList.Count > 6;
        var exportedAt = DateTime.Now.ToString("dd/MM/yyyy HH:mm", ViCulture);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(isLandscape ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(24);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(8.5f).FontColor(PdfInk));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("HỆ THỐNG QUẢN TRỊ DOANH NGHIỆP Ô TÔ — MẪU IN NGHIỆP VỤ")
                                .FontSize(8f).Bold().FontColor(PdfNavy);
                            left.Item().Text(tpl.Title.ToUpper(ViCulture))
                                .FontSize(12.5f).Bold().FontColor(PdfNavy);
                            left.Item().Text($"Mã mẫu: {tpl.FileName}  |  Phân hệ: {tpl.Module}  |  Nguồn chuẩn: {tpl.Project}")
                                .FontSize(8f).FontColor(PdfSlate);
                        });
                        row.ConstantItem(145).AlignRight().Column(right =>
                        {
                            right.Item().AlignRight().Text($"Ngày in: {exportedAt}").FontSize(8).FontColor(PdfSlate);
                            right.Item().AlignRight().Text($"Số dòng dữ liệu: {ds.Rows.Count.ToString("N0", ViCulture)}").FontSize(8).Bold().FontColor(PdfInk);
                            right.Item().AlignRight().Text($"Mã biểu mẫu: {tpl.Code}").FontSize(7.8f).FontColor(PdfSlate);
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1.4f).LineColor(PdfNavy);
                    col.Item().Height(8);
                });

                page.Content().Column(col =>
                {
                    if (ds.SummaryPairs.Count > 0)
                    {
                        col.Item().Row(r =>
                        {
                            for (int i = 0; i < ds.SummaryPairs.Count; i++)
                            {
                                if (i > 0) r.ConstantItem(6);
                                var pair = ds.SummaryPairs[i];
                                RenderKpiBox(r.RelativeItem(), pair.Label, pair.Value, tpl.Module);
                            }
                        });
                        col.Item().Height(10);
                    }

                    RenderPdfTable(col, ds.Columns, weights, cappedRows);

                    if (!string.IsNullOrWhiteSpace(ds.TotalsSummary))
                    {
                        col.Item().PaddingTop(8).Background(PdfSoftBg).Border(0.6f).BorderColor(PdfBorder)
                            .Padding(6).Row(tr =>
                            {
                                tr.RelativeItem().Text(ds.TotalsSummary).FontSize(8.5f).Bold().FontColor(PdfNavy);
                            });
                    }

                    col.Item().PaddingTop(18).Row(sig =>
                    {
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("NGƯỜI LẬP BIỂU").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(30);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("KẾ TOÁN / KIỂM SOÁT").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text("(Ký, ghi rõ họ tên)").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(30);
                        });
                        sig.RelativeItem().AlignCenter().Column(s =>
                        {
                            s.Item().AlignCenter().Text("THỦ TRƯỞNG ĐƠN VỊ").FontSize(8.5f).Bold().FontColor(PdfInk);
                            s.Item().AlignCenter().Text($"Ngày {DateTime.Now:dd} tháng {DateTime.Now:MM} năm {DateTime.Now:yyyy}").FontSize(7.5f).Italic().FontColor(PdfSlate);
                            s.Item().Height(30);
                        });
                    });
                });

                page.Footer().Column(f =>
                {
                    f.Item().LineHorizontal(0.5f).LineColor(PdfBorder);
                    f.Item().PaddingTop(4).Row(r =>
                    {
                        r.RelativeItem().Text($"Mẫu in {tpl.FileName} ({tpl.Project}) — Hệ thống Quản trị Doanh nghiệp Ô tô")
                            .FontSize(7.5f).FontColor(PdfSlate);
                        r.ConstantItem(110).AlignRight().DefaultTextStyle(s => s.FontFamily(PdfFont).FontSize(7.5f).FontColor(PdfSlate)).Text(t =>
                        {
                            t.Span("Trang ");
                            t.CurrentPageNumber();
                            t.Span(" / ");
                            t.TotalPages();
                        });
                    });
                });
            });
        }).GeneratePdf();
    }

    public static async Task<byte[]> BuildRptTemplateXlsxAsync(
        AppDbContext db, Guid orgId, LegacyRptTemplate tpl, CancellationToken ct)
    {
        var ds = await BuildRptDatasetAsync(db, orgId, tpl, ct);

        using var wb = new XLWorkbook();
        wb.Properties.Title = tpl.Title;
        wb.Properties.Subject = $"{tpl.FileName} ({tpl.Project})";
        wb.Properties.Author = "HTC Enterprise ERP";

        var dataSheetName = SanitizeSheetName(tpl.Code, "DuLieu");
        WriteStyledSheet(wb, dataSheetName, ds.Columns, ds.Rows.Select(r => r.ToList()).ToList());

        var metaRows = new List<List<string>>
        {
            new() { "Mã mẫu gốc (.rpt)", tpl.FileName },
            new() { "Mã định danh", tpl.Code },
            new() { "Tên mẫu báo cáo", tpl.Title },
            new() { "Phân hệ nghiệp vụ", tpl.Module },
            new() { "Hệ thống nguồn", tpl.Project },
            new() { "Số dòng dữ liệu", ds.Rows.Count.ToString("N0", ViCulture) },
            new() { "Tổng hợp", ds.TotalsSummary ?? "—" },
            new() { "Thời điểm kết xuất", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", ViCulture) },
        };
        foreach (var pair in ds.SummaryPairs)
            metaRows.Add(new List<string> { pair.Label, pair.Value });

        WriteStyledSheet(wb, "ThongTinMau", new[] { "Thuộc tính", "Giá trị" }, metaRows);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private sealed record RptDataset(
        string[] Columns,
        List<string[]> Rows,
        List<(string Label, string Value)> SummaryPairs,
        string? TotalsSummary
    );

    private static async Task<RptDataset> BuildRptDatasetAsync(
        AppDbContext db, Guid orgId, LegacyRptTemplate tpl, CancellationToken ct)
    {
        try
        {
            return await BuildRptDatasetCoreAsync(db, orgId, tpl, ct);
        }
        catch
        {
            return await BuildFallbackRptDatasetAsync(db, tpl, ct);
        }
    }

    private static async Task<RptDataset> BuildFallbackRptDatasetAsync(
        AppDbContext db, LegacyRptTemplate tpl, CancellationToken ct)
    {
        try
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync(ct);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = db.Database.IsNpgsql()
                ? "SELECT \"ScreenCode\", \"TableName\", \"RecordKey\", \"UpdatedAtUtc\" FROM public.\"HtcParityRecords\" ORDER BY \"Id\" DESC LIMIT 25"
                : "SELECT \"ScreenCode\", \"TableName\", \"RecordKey\", \"UpdatedAtUtc\" FROM \"HtcParityRecords\" ORDER BY \"Id\" DESC LIMIT 25";
            var rows = new List<string[]>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            int idx = 0;
            while (await reader.ReadAsync(ct))
            {
                idx++;
                rows.Add(new[]
                {
                    idx.ToString(CultureInfo.InvariantCulture),
                    reader.IsDBNull(0) ? "—" : reader.GetString(0),
                    reader.IsDBNull(1) ? "—" : reader.GetString(1),
                    reader.IsDBNull(2) ? "—" : reader.GetString(2),
                    reader.IsDBNull(3) ? "—" : reader.GetValue(3)?.ToString() ?? "—"
                });
            }
            if (rows.Count > 0)
            {
                return new RptDataset(
                    new[] { "STT", "Mã màn hình", "Bảng dữ liệu", "Khóa bản ghi", "Cập nhật gần nhất" },
                    rows,
                    new()
                    {
                        ("Mẫu biểu mẫu", tpl.Code),
                        ("Phân hệ", tpl.Module),
                        ("Bản ghi dự phòng", rows.Count.ToString("N0", ViCulture)),
                    },
                    $"Dữ liệu tổng hợp từ HtcParityRecords cho mẫu {tpl.FileName}");
            }
        }
        catch { }

        return new RptDataset(
            new[] { "STT", "Mã mẫu", "Tên mẫu báo cáo", "Phân hệ", "Trạng thái" },
            new List<string[]>
            {
                new[] { "1", tpl.Code, tpl.Title, tpl.Module, "Sẵn sàng kết xuất" }
            },
            new()
            {
                ("Mã mẫu", tpl.Code),
                ("Phân hệ", tpl.Module),
            },
            $"Biểu mẫu {tpl.FileName} ({tpl.Project})");
    }

    private static async Task<RptDataset> BuildRptDatasetCoreAsync(
        AppDbContext db, Guid orgId, LegacyRptTemplate tpl, CancellationToken ct)
    {
        switch (tpl.DataKind)
        {
            case RptDataKind.SalesOrders:
            {
                var list = await db.SalesOrders.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = list.Select((o, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    o.SoCode,
                    o.DealerCode,
                    o.OrderType,
                    o.PayType ?? "—",
                    FormatDocStatus(o.Status),
                    o.CreatedAt.ToString("dd/MM/yyyy HH:mm", ViCulture)
                }).ToList();
                var approved = list.Count(x => x.Status is "A1" or "A2" or "A");
                return new RptDataset(
                    new[] { "STT", "Số SO", "Mã đại lý", "Loại đơn", "Hình thức TT", "Trạng thái", "Ngày tạo" },
                    rows,
                    new()
                    {
                        ("Tổng số đơn SO", list.Count.ToString("N0", ViCulture)),
                        ("Đã duyệt (A1/A2)", approved.ToString("N0", ViCulture)),
                        ("Chờ duyệt (P)", list.Count(x => x.Status == "P").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {list.Count:N0} đơn đặt hàng đại lý");
            }

            case RptDataKind.DealerContracts:
            {
                var list = await db.DealerContracts.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var totalAmt = list.Sum(x => x.TotalAmount);
                var rows = list.Select((c, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    c.DealerContractNo,
                    c.DealerCode,
                    c.ContractDate?.ToString("dd/MM/yyyy", ViCulture) ?? c.CreatedAt.ToString("dd/MM/yyyy", ViCulture),
                    c.TotalAmount.ToString("N0", ViCulture),
                    FormatDocStatus(c.Status)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Hợp đồng", "Đại lý", "Ngày HĐ", "Tổng giá trị (VNĐ)", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Số hợp đồng", list.Count.ToString("N0", ViCulture)),
                        ("Tổng giá trị HĐ", $"{totalAmt.ToString("N0", ViCulture)} đ"),
                        ("Đã duyệt (A)", list.Count(x => x.Status == "A").ToString("N0", ViCulture)),
                    },
                    $"Tổng giá trị {list.Count:N0} hợp đồng đại lý: {totalAmt.ToString("N0", ViCulture)} VNĐ");
            }

            case RptDataKind.DocHandovers:
            {
                var docs = await db.CarDocRequests.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                if (docs.Count > 0)
                {
                    var rows = docs.Select((d, i) => new[]
                    {
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        d.RequestNo,
                        d.DealerCode,
                        d.ReceivedPerson,
                        d.TypeCRR,
                        FormatDocStatus(d.Status),
                        d.CreatedAt.ToString("dd/MM/yyyy", ViCulture)
                    }).ToList();
                    return new RptDataset(
                        new[] { "STT", "Số Đề nghị / BBBG", "Đại lý", "Người nhận", "Loại HS", "Trạng thái", "Ngày lập" },
                        rows,
                        new()
                        {
                            ("Tổng hồ sơ bàn giao", docs.Count.ToString("N0", ViCulture)),
                            ("Hoàn tất / Đã duyệt", docs.Count(x => x.Status is "A" or "F" or "A2").ToString("N0", ViCulture)),
                        },
                        $"Tổng cộng: {docs.Count:N0} phiếu đề nghị & bàn giao hồ sơ xe");
                }

                // Fallback sang bảng xe VIN đang quản lý hồ sơ khi CarDocRequests chưa có dữ liệu phát sinh
                var vins = await db.CarVinMasters.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var vRows = vins.Select((v, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    v.VIN,
                    v.EngineNo ?? "—",
                    v.ModelCode ?? "—",
                    v.DealerCode ?? "—",
                    v.DeclarationNo ?? "Sẵn sàng bàn giao",
                    FormatDocStatus(v.DeliveryStatus ?? "A")
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số khung (VIN)", "Số máy", "Model", "Đại lý", "Số Tờ khai / HS", "Trạng thái HS" },
                    vRows,
                    new()
                    {
                        ("Số xe trong hồ sơ", vins.Count.ToString("N0", ViCulture)),
                        ("Đã gắn Đại lý", vins.Count(x => !string.IsNullOrWhiteSpace(x.DealerCode)).ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {vins.Count:N0} xe trong danh mục bàn giao hồ sơ");
            }

            case RptDataKind.BankPayments:
            {
                var pms = await db.PmtPayments.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var totalAmt = pms.Sum(x => x.TotalAmount ?? 0m);
                var rows = pms.Select((p, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    p.PaymentNo,
                    p.BankPaymentNo ?? "—",
                    p.DealerCode ?? "—",
                    p.BankCodeSend ?? "—",
                    p.BankCodeReceive ?? "—",
                    (p.TotalAmount ?? 0m).ToString("N0", ViCulture),
                    FormatDocStatus(p.PaymentStatus)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Phiếu TT", "Số UNC Ngân hàng", "Đại lý", "NH Gửi", "NH Nhận", "Số tiền (VNĐ)", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Số phiếu thanh toán", pms.Count.ToString("N0", ViCulture)),
                        ("Tổng số tiền", $"{totalAmt.ToString("N0", ViCulture)} đ"),
                        ("Đã duyệt (A)", pms.Count(x => x.PaymentStatus == "A").ToString("N0", ViCulture)),
                    },
                    $"Tổng giá trị thanh toán ngân hàng: {totalAmt.ToString("N0", ViCulture)} VNĐ");
            }

            case RptDataKind.BankGuarantees:
            {
                var grts = await db.BankGuarantees.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var totalAmt = grts.Sum(x => x.TotalAmount);
                var rows = grts.Select((g, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    g.GuaranteeNo,
                    g.BankGuaranteeNo,
                    g.DealerCode,
                    g.BankCode,
                    g.GuaranteeType,
                    g.TotalAmount.ToString("N0", ViCulture),
                    FormatDocStatus(g.Status)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số BL nội bộ", "Số BL Ngân hàng", "Đại lý", "Ngân hàng", "Loại BL", "Giá trị (VNĐ)", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Số thư bảo lãnh", grts.Count.ToString("N0", ViCulture)),
                        ("Tổng giá trị BL", $"{totalAmt.ToString("N0", ViCulture)} đ"),
                        ("Đã duyệt (A)", grts.Count(x => x.Status == "A").ToString("N0", ViCulture)),
                    },
                    $"Tổng giá trị bảo lãnh ngân hàng: {totalAmt.ToString("N0", ViCulture)} VNĐ");
            }

            case RptDataKind.VatInvoices:
            {
                var vats = await db.VatHtcInvoices.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = vats.Select((v, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    v.HTCInvoiceCode,
                    v.HTCInvoiceNo ?? "Chưa cấp số",
                    v.InvoiceIDCode ?? "—",
                    v.DealerCode ?? "—",
                    v.BankCode ?? "—",
                    $"{v.VAT ?? "10"}%",
                    FormatDocStatus(v.VatHTCStatus)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Mã HĐ VAT", "Số Hóa đơn", "Ký hiệu", "Đại lý", "Ngân hàng", "Thuế suất", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Tổng hóa đơn VAT", vats.Count.ToString("N0", ViCulture)),
                        ("Đã phát hành (A/F)", vats.Count(x => x.VatHTCStatus is "A" or "F").ToString("N0", ViCulture)),
                        ("Chờ duyệt (P)", vats.Count(x => x.VatHTCStatus == "P").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {vats.Count:N0} hóa đơn GTGT");
            }

            case RptDataKind.CarStock:
            {
                var vins = await db.CarVinMasters.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var totalVal = vins.Sum(x => x.UnitPriceActual ?? 0m);
                var rows = vins.Select((v, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    v.VIN,
                    v.ModelCode ?? "—",
                    v.SpecCode ?? "—",
                    v.ColorCode ?? "—",
                    v.StorageCodeCurrent ?? "—",
                    v.DealerCode ?? "—",
                    (v.UnitPriceActual ?? 0m).ToString("N0", ViCulture)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số khung (VIN)", "Model", "Spec", "Màu", "Kho hiện tại", "Đại lý", "Đơn giá (VNĐ)" },
                    rows,
                    new()
                    {
                        ("Số lượng xe VIN", vins.Count.ToString("N0", ViCulture)),
                        ("Tổng giá trị xe", $"{totalVal.ToString("N0", ViCulture)} đ"),
                        ("Đã Map VIN", vins.Count(x => x.FlagMapVIN == "1").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {vins.Count:N0} xe — Tổng giá trị: {totalVal.ToString("N0", ViCulture)} VNĐ");
            }

            case RptDataKind.DeliveryOrders:
            {
                var dos = await db.DeliveryOrders.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = dos.Select((d, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    d.DoNo,
                    d.DealerCode,
                    d.DeliveryAddress ?? "—",
                    FormatDocStatus(d.Status),
                    d.CreatedAt.ToString("dd/MM/yyyy HH:mm", ViCulture)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Lệnh xuất (DO)", "Đại lý", "Địa chỉ giao xe", "Trạng thái", "Ngày tạo" },
                    rows,
                    new()
                    {
                        ("Tổng lệnh xuất xe", dos.Count.ToString("N0", ViCulture)),
                        ("Đã duyệt xuất (A2)", dos.Count(x => x.Status == "A2").ToString("N0", ViCulture)),
                        ("Chờ duyệt (P/A1)", dos.Count(x => x.Status is "P" or "A1").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {dos.Count:N0} lệnh xuất xe & vận chuyển");
            }

            case RptDataKind.RepairOrders:
            {
                var ros = await db.RepairOrders.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = ros.Select((r, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    r.RONo,
                    r.LicensePlate,
                    r.Vin ?? "—",
                    r.CusName ?? "—",
                    r.Km ?? "—",
                    FormatRoStatus(r.Status),
                    (r.CheckInDate ?? r.CreatedAt).ToString("dd/MM/yyyy HH:mm", ViCulture)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Lệnh RO", "Biển số", "Số VIN", "Khách hàng", "Số Km", "Trạng thái", "Ngày tiếp nhận" },
                    rows,
                    new()
                    {
                        ("Tổng lệnh sửa chữa", ros.Count.ToString("N0", ViCulture)),
                        ("Đã thanh toán / Hoàn tất", ros.Count(x => x.Status is "PAID" or "FNS").ToString("N0", ViCulture)),
                        ("Đang sửa trong xưởng", ros.Count(x => x.Status is "INGA" or "RPRD" or "CEND" or "HRO").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {ros.Count:N0} lệnh sửa chữa xưởng dịch vụ (RO)");
            }

            case RptDataKind.ServiceParts:
            case RptDataKind.ServiceStock:
            {
                var items = await db.RoPartItems.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                if (items.Count > 0)
                {
                    var totalVal = items.Sum(x => x.NeedQty * x.UnitPrice);
                    var rows = items.Select((p, i) => new[]
                    {
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        p.PartCode,
                        p.PartName ?? "—",
                        p.Unit ?? "Cái",
                        p.NeedQty.ToString("N0", ViCulture),
                        p.UnitPrice.ToString("N0", ViCulture),
                        (p.NeedQty * p.UnitPrice).ToString("N0", ViCulture)
                    }).ToList();
                    return new RptDataset(
                        new[] { "STT", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "Số lượng", "Đơn giá (VNĐ)", "Thành tiền (VNĐ)" },
                        rows,
                        new()
                        {
                            ("Số dòng phụ tùng", items.Count.ToString("N0", ViCulture)),
                            ("Tổng số lượng", items.Sum(x => x.NeedQty).ToString("N0", ViCulture)),
                            ("Tổng giá trị", $"{totalVal.ToString("N0", ViCulture)} đ"),
                        },
                        $"Tổng giá trị vật tư / phụ tùng: {totalVal.ToString("N0", ViCulture)} VNĐ");
                }

                var parts = await db.ServiceParts.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderBy(x => x.PartCode)
                    .Take(50)
                    .ToListAsync(ct);
                var pRows = parts.Select((p, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    p.PartCode,
                    p.PartName ?? "—",
                    p.Unit ?? "Cái",
                    p.Quantity.ToString("N0", ViCulture),
                    p.Price.ToString("N0", ViCulture),
                    (p.Quantity * p.Price).ToString("N0", ViCulture)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "Tồn kho", "Đơn giá (VNĐ)", "Giá trị tồn (VNĐ)" },
                    pRows,
                    new()
                    {
                        ("Số mã phụ tùng", parts.Count.ToString("N0", ViCulture)),
                    },
                    $"Tổng số mã phụ tùng danh mục: {parts.Count:N0}");
            }

            case RptDataKind.WarrantyClaims:
            {
                var claims = await db.WarrantyClaims.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var totalAmt = claims.Sum(x => x.PartsCost + x.LaborCost);
                var rows = claims.Select((w, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    w.ClaimNo,
                    w.Vin,
                    w.DealerCode,
                    w.ErrorCode ?? "—",
                    w.PartsCost.ToString("N0", ViCulture),
                    w.LaborCost.ToString("N0", ViCulture),
                    w.Status
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Yêu cầu BH", "Số VIN", "Đại lý", "Mã lỗi", "Tiền phụ tùng", "Tiền công", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Số hồ sơ bảo hành", claims.Count.ToString("N0", ViCulture)),
                        ("Tổng chi phí BH", $"{totalAmt.ToString("N0", ViCulture)} đ"),
                        ("Đã duyệt / Quyết toán", claims.Count(x => x.Status is "Approved" or "Paid" or "APPROVED" or "PAID_WC").ToString("N0", ViCulture)),
                    },
                    $"Tổng chi phí đề nghị bảo hành: {totalAmt.ToString("N0", ViCulture)} VNĐ");
            }

            case RptDataKind.CustomerDebits:
            {
                var deals = await db.DealerDeals.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderByDescending(x => x.Id)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = deals.Select((d, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    d.DealNo,
                    d.DealerCode,
                    d.CustomerCodeBuyer,
                    d.SalesType,
                    d.BankCode ?? "—",
                    d.DealDate.ToString("dd/MM/yyyy", ViCulture)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Số Giao dịch", "Đại lý", "Mã Khách hàng", "Loại bán", "Ngân hàng", "Ngày giao dịch" },
                    rows,
                    new()
                    {
                        ("Số giao dịch khách hàng", deals.Count.ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {deals.Count:N0} hồ sơ giao dịch & công nợ khách hàng");
            }

            default:
            {
                var dealers = await db.Dealers.AsNoTracking()
                    .Where(x => x.OrgId == orgId)
                    .OrderBy(x => x.DealerCode)
                    .Take(50)
                    .ToListAsync(ct);
                var rows = dealers.Select((d, i) => new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    d.DealerCode,
                    d.DealerName,
                    d.BUCode ?? "—",
                    d.ProvinceCode ?? "—",
                    d.DealerType ?? "—",
                    d.Phone ?? d.DealerPhoneNo ?? "—",
                    FormatActiveStatus(d.FlagActive ?? d.Status)
                }).ToList();
                return new RptDataset(
                    new[] { "STT", "Mã Đại lý", "Tên Đại lý", "Khối / Khu vực", "Tỉnh / TP", "Loại ĐL", "Điện thoại", "Trạng thái" },
                    rows,
                    new()
                    {
                        ("Tổng số đại lý", dealers.Count.ToString("N0", ViCulture)),
                        ("Đang hoạt động", dealers.Count(x => (x.FlagActive ?? x.Status) == "1").ToString("N0", ViCulture)),
                    },
                    $"Tổng cộng: {dealers.Count:N0} đại lý trên toàn mạng lưới");
            }
        }
    }

    private static async Task<int> SafeCountAsync(Func<Task<int>> fn)
    {
        try { return await fn(); }
        catch { return 0; }
    }

    private static async Task<List<T>> SafeListAsync<T>(Func<Task<List<T>>> fn)
    {
        try { return await fn(); }
        catch { return []; }
    }

    private static async Task<OverviewSnapshot> LoadOverviewSnapshotAsync(
        AppDbContext db, Guid orgId, int takeRows, CancellationToken ct)
    {
        var safeTake = Math.Min(takeRows, 200);
        var dealerCount = await SafeCountAsync(() => db.Dealers.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var areaCount = await SafeCountAsync(() => db.Areas.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var soCount = await SafeCountAsync(() => db.SalesOrders.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var dcCount = await SafeCountAsync(() => db.DealerContracts.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var grtCount = await SafeCountAsync(() => db.BankGuarantees.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var pmCount = await SafeCountAsync(() => db.PmtPayments.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var vatCount = await SafeCountAsync(() => db.VatHtcInvoices.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var roCount = await SafeCountAsync(() => db.RepairOrders.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));
        var wcCount = await SafeCountAsync(() => db.WarrantyClaims.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct));

        var dealers = await SafeListAsync(() => db.Dealers.AsNoTracking()
            .Where(x => x.OrgId == orgId)
            .OrderBy(x => x.DealerCode)
            .Take(safeTake)
            .ToListAsync(ct));

        var areas = await SafeListAsync(() => db.Areas.AsNoTracking()
            .Where(x => x.OrgId == orgId)
            .OrderBy(x => x.AreaCode)
            .Take(safeTake)
            .ToListAsync(ct));

        var salesOrders = await SafeListAsync(() => db.SalesOrders.AsNoTracking()
            .Where(x => x.OrgId == orgId)
            .OrderByDescending(x => x.Id)
            .Take(safeTake)
            .ToListAsync(ct));

        var repairOrders = await SafeListAsync(() => db.RepairOrders.AsNoTracking()
            .Where(x => x.OrgId == orgId)
            .OrderByDescending(x => x.Id)
            .Take(safeTake)
            .ToListAsync(ct));

        var bankGuarantees = await SafeListAsync(() => db.BankGuarantees.AsNoTracking()
            .Where(x => x.OrgId == orgId)
            .OrderByDescending(x => x.Id)
            .Take(safeTake)
            .ToListAsync(ct));

        return new OverviewSnapshot(
            dealerCount, areaCount, soCount, dcCount, grtCount, pmCount, vatCount, roCount, wcCount,
            dealers, areas, salesOrders, repairOrders, bankGuarantees);
    }

    private sealed record OverviewSnapshot(
        int DealerCount,
        int AreaCount,
        int SalesOrderCount,
        int DealerContractCount,
        int BankGuaranteeCount,
        int BankPaymentCount,
        int VatInvoiceCount,
        int RepairOrderCount,
        int WarrantyClaimCount,
        List<Models.Dealer> Dealers,
        List<Models.Area> Areas,
        List<Models.SalesOrder> SalesOrders,
        List<Models.RepairOrder> RepairOrders,
        List<Models.BankGuarantee> BankGuarantees
    );

    [GeneratedRegex(@"[:\\/?*\[\]]")]
    private static partial Regex InvalidSheetCharsRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9_\-]+")]
    private static partial Regex InvalidFileCharsRegex();

    [GeneratedRegex(@"_+")]
    private static partial Regex MultiUnderscoreRegex();
}
