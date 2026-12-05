using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Module Tài chính / Ngân hàng / Hóa đơn GTGT — Wave 1 (10 màn nghiệp vụ port 1:1 từ 2010.HTC ERP.V15.DataWH.Release.20220125).
/// Toàn bộ schema (SQLite + Postgres idempotent), guards mã lỗi gốc (ErrHTC.* / ErrBank.*), anti-wipe partial update
/// và endpoints đều cô lập trong file này; Program.cs chỉ gắn đúng 1 dòng app.MapFinanceModuleEndpoints().
/// </summary>
public static class FinanceModuleEndpoints
{
    private static readonly SemaphoreSlim _schemaLock = new(1, 1);
    private static volatile bool _schemaReady;

    // Hằng số pháp nhân & đơn vị bán gốc từ TERP.Constants/Const.Main.cs (HTCInvoiceInfo / HTCLDInvoiceInfo / TCGInvoiceInfo)
    private const string HTC_DON_VI_BAN = "Công ty Cổ phần Hyundai Thành Công Việt Nam";
    private const string HTC_DIA_CHI = "Khu công nghiệp Gián Khẩu, xã Gia Trấn, huyện Gia Viễn, tỉnh Ninh Bình, Việt Nam";
    private const string HTC_MST = "2700668614";
    private const string HTCLD_DON_VI_BAN = "Công Ty Cổ phần Liên Doanh Ô Tô Hyundai Thành Công Việt Nam";
    private const string HTCLD_MST = "2700919392";
    private const string TCG_DON_VI_BAN = "Công ty Cổ phần Thương mại Dịch vụ TCG";
    private const string TCG_MST = "2700793446";
    private const string HINH_THUC_TT_CK = "CK";
    private const string INVOICE_ROOT = "INVOICEROOT";

    public static void MapFinanceModuleEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/fin").RequireAuthorization();

        // =========================================================================
        // 1. FrmBank_MngQLDinhViXeTaiDaiLy.cs — Quản lý định vị xe tại Đại lý
        //    Bảng gốc: Car_VIN ⋈ Sto_StoBalanceGPS ⋈ Pmt_Guarantee (Veloca_Car_VIN_GetNoSession)
        // =========================================================================
        g.MapGet("/bank-gps-dealer", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? vin, string? gpsDvNo, string? bankCode, string? gpsStatus) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT VIN, GPSDvNo, DealerCode, StorageCodeCurrent, ModelCode, SpecDescription,
                               BankCode, BankCodeMonitor, GuaranteeNo, GuaranteeDetailStatus,
                               DeliveryOrderNo, DeliveryEndDate_Dealer, DeliveryDate_EndCustomer,
                               Latitude, Longitude, GpsStatus, LastSignalTime, UserCode, VelocaPortalUrl,
                               LogLUDateTime, LogLUBy
                        FROM Fin_BankGpsDealer WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dealerCode"; prms.Add(("@dealerCode", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND VIN = @vin"; prms.Add(("@vin", vin.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) { sql += " AND GPSDvNo = @gpsDvNo"; prms.Add(("@gpsDvNo", gpsDvNo.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND (BankCode = @bankCode OR BankCodeMonitor = @bankCode)"; prms.Add(("@bankCode", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(gpsStatus)) { sql += " AND GpsStatus = @gpsStatus"; prms.Add(("@gpsStatus", gpsStatus.Trim())); }
            sql += " ORDER BY VIN ASC";

            var rows = await QueryRowsAsync(conn, sql, prms);
            var effDealer = string.IsNullOrWhiteSpace(dealerCode) ? "HTC" : dealerCode.Trim();
            var effUser = GetUser(user);
            var velocaUrl = $"https://hyundai.veloca.vn:8789/QLxetaidaily.html?dealercode={Uri.EscapeDataString(effDealer)}&usercode={Uri.EscapeDataString(effUser)}";
            return Results.Ok(new { count = rows.Count, velocaUrl, items = rows });
        });

        g.MapPost("/bank-gps-dealer", async (AppDbContext db, ClaimsPrincipal user, FinBankGpsDealerDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(vin))
                return Err(400, "ErrHTC.Veloca_Car_VIN_GetNoSession", "Số VIN không được để trống.");

            var conn = await OpenConnAsync(db);
            var existing = await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsDealer WHERE VIN = @vin", ("@vin", vin));
            var gpsDvNo = dto.GPSDvNo is not null ? dto.GPSDvNo.Trim() : (existing is not null ? S(existing, "GPSDvNo") : "");
            if (string.IsNullOrEmpty(gpsDvNo))
                return Err(400, "ErrHTC.Veloca_Car_VIN_GetNoSession", "Mã thiết bị GPS (GPSDvNo) không được để trống.");

            var dealer = dto.DealerCode is not null
                ? (string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim())
                : (existing is not null ? S(existing, "DealerCode") : "HTC");
            var actor = GetUser(user);
            var now = NowStr();
            var portalUrl = $"https://hyundai.veloca.vn:8789/QLxetaidaily.html?dealercode={Uri.EscapeDataString(dealer)}&usercode={Uri.EscapeDataString(actor)}";

            if (existing is null)
            {
                await ExecAsync(conn, @"
                    INSERT INTO Fin_BankGpsDealer
                    (VIN, GPSDvNo, DealerCode, StorageCodeCurrent, ModelCode, SpecDescription,
                     BankCode, BankCodeMonitor, GuaranteeNo, GuaranteeDetailStatus,
                     DeliveryOrderNo, DeliveryEndDate_Dealer, DeliveryDate_EndCustomer,
                     Latitude, Longitude, GpsStatus, LastSignalTime, UserCode, VelocaPortalUrl, LogLUDateTime, LogLUBy)
                    VALUES (@VIN, @GPSDvNo, @DealerCode, @StorageCodeCurrent, @ModelCode, @SpecDescription,
                            @BankCode, @BankCodeMonitor, @GuaranteeNo, @GuaranteeDetailStatus,
                            @DeliveryOrderNo, @DeliveryEndDate_Dealer, @DeliveryDate_EndCustomer,
                            @Latitude, @Longitude, @GpsStatus, @LastSignalTime, @UserCode, @VelocaPortalUrl, @LogLUDateTime, @LogLUBy)",
                    ("@VIN", vin), ("@GPSDvNo", gpsDvNo), ("@DealerCode", dealer),
                    ("@StorageCodeCurrent", dto.StorageCodeCurrent?.Trim() ?? ""),
                    ("@ModelCode", dto.ModelCode?.Trim() ?? ""),
                    ("@SpecDescription", dto.SpecDescription?.Trim() ?? ""),
                    ("@BankCode", dto.BankCode?.Trim() ?? ""),
                    ("@BankCodeMonitor", dto.BankCodeMonitor?.Trim() ?? ""),
                    ("@GuaranteeNo", dto.GuaranteeNo?.Trim() ?? ""),
                    ("@GuaranteeDetailStatus", string.IsNullOrWhiteSpace(dto.GuaranteeDetailStatus) ? "A" : dto.GuaranteeDetailStatus.Trim()),
                    ("@DeliveryOrderNo", dto.DeliveryOrderNo?.Trim() ?? ""),
                    ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer?.Trim() ?? ""),
                    ("@DeliveryDate_EndCustomer", dto.DeliveryDate_EndCustomer?.Trim() ?? ""),
                    ("@Latitude", dto.Latitude ?? 0m), ("@Longitude", dto.Longitude ?? 0m),
                    ("@GpsStatus", string.IsNullOrWhiteSpace(dto.GpsStatus) ? "ONLINE" : dto.GpsStatus.Trim()),
                    ("@LastSignalTime", string.IsNullOrWhiteSpace(dto.LastSignalTime) ? now : dto.LastSignalTime.Trim()),
                    ("@UserCode", actor), ("@VelocaPortalUrl", portalUrl),
                    ("@LogLUDateTime", now), ("@LogLUBy", actor));
            }
            else
            {
                // Anti-wipe partial update: chỉ ghi đè trường có gửi giá trị khác null
                await ExecAsync(conn, @"
                    UPDATE Fin_BankGpsDealer SET
                        GPSDvNo = @GPSDvNo, DealerCode = @DealerCode,
                        StorageCodeCurrent = @StorageCodeCurrent, ModelCode = @ModelCode, SpecDescription = @SpecDescription,
                        BankCode = @BankCode, BankCodeMonitor = @BankCodeMonitor, GuaranteeNo = @GuaranteeNo,
                        GuaranteeDetailStatus = @GuaranteeDetailStatus, DeliveryOrderNo = @DeliveryOrderNo,
                        DeliveryEndDate_Dealer = @DeliveryEndDate_Dealer, DeliveryDate_EndCustomer = @DeliveryDate_EndCustomer,
                        Latitude = @Latitude, Longitude = @Longitude, GpsStatus = @GpsStatus,
                        LastSignalTime = @LastSignalTime, VelocaPortalUrl = @VelocaPortalUrl,
                        LogLUDateTime = @LogLUDateTime, LogLUBy = @LogLUBy
                    WHERE VIN = @VIN",
                    ("@VIN", vin),
                    ("@GPSDvNo", dto.GPSDvNo is not null ? gpsDvNo : S(existing, "GPSDvNo")),
                    ("@DealerCode", dto.DealerCode is not null ? dealer : S(existing, "DealerCode")),
                    ("@StorageCodeCurrent", dto.StorageCodeCurrent is not null ? dto.StorageCodeCurrent.Trim() : S(existing, "StorageCodeCurrent")),
                    ("@ModelCode", dto.ModelCode is not null ? dto.ModelCode.Trim() : S(existing, "ModelCode")),
                    ("@SpecDescription", dto.SpecDescription is not null ? dto.SpecDescription.Trim() : S(existing, "SpecDescription")),
                    ("@BankCode", dto.BankCode is not null ? dto.BankCode.Trim() : S(existing, "BankCode")),
                    ("@BankCodeMonitor", dto.BankCodeMonitor is not null ? dto.BankCodeMonitor.Trim() : S(existing, "BankCodeMonitor")),
                    ("@GuaranteeNo", dto.GuaranteeNo is not null ? dto.GuaranteeNo.Trim() : S(existing, "GuaranteeNo")),
                    ("@GuaranteeDetailStatus", dto.GuaranteeDetailStatus is not null ? dto.GuaranteeDetailStatus.Trim() : S(existing, "GuaranteeDetailStatus")),
                    ("@DeliveryOrderNo", dto.DeliveryOrderNo is not null ? dto.DeliveryOrderNo.Trim() : S(existing, "DeliveryOrderNo")),
                    ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer is not null ? dto.DeliveryEndDate_Dealer.Trim() : S(existing, "DeliveryEndDate_Dealer")),
                    ("@DeliveryDate_EndCustomer", dto.DeliveryDate_EndCustomer is not null ? dto.DeliveryDate_EndCustomer.Trim() : S(existing, "DeliveryDate_EndCustomer")),
                    ("@Latitude", dto.Latitude ?? D(existing, "Latitude")),
                    ("@Longitude", dto.Longitude ?? D(existing, "Longitude")),
                    ("@GpsStatus", dto.GpsStatus is not null ? dto.GpsStatus.Trim() : S(existing, "GpsStatus")),
                    ("@LastSignalTime", dto.LastSignalTime is not null ? dto.LastSignalTime.Trim() : now),
                    ("@VelocaPortalUrl", portalUrl),
                    ("@LogLUDateTime", now), ("@LogLUBy", actor));
            }
            var saved = await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsDealer WHERE VIN = @vin", ("@vin", vin));
            return Results.Ok(saved);
        });

        g.MapPatch("/bank-gps-dealer/{vin}", async (string vin, AppDbContext db, ClaimsPrincipal user, FinBankGpsDealerDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var existing = await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsDealer WHERE VIN = @vin", ("@vin", key));
            if (existing is null)
                return Err(404, "ErrHTC.Veloca_Car_VIN_GetNoSession", $"Không tìm thấy VIN '{key}' trong định vị xe tại đại lý.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_BankGpsDealer SET
                    GPSDvNo = @GPSDvNo, DealerCode = @DealerCode, StorageCodeCurrent = @StorageCodeCurrent,
                    ModelCode = @ModelCode, SpecDescription = @SpecDescription, BankCode = @BankCode,
                    BankCodeMonitor = @BankCodeMonitor, GuaranteeNo = @GuaranteeNo, GuaranteeDetailStatus = @GuaranteeDetailStatus,
                    DeliveryOrderNo = @DeliveryOrderNo, DeliveryEndDate_Dealer = @DeliveryEndDate_Dealer,
                    DeliveryDate_EndCustomer = @DeliveryDate_EndCustomer, Latitude = @Latitude, Longitude = @Longitude,
                    GpsStatus = @GpsStatus, LastSignalTime = @LastSignalTime, LogLUDateTime = @LogLUDateTime, LogLUBy = @LogLUBy
                WHERE VIN = @VIN",
                ("@VIN", key),
                ("@GPSDvNo", dto.GPSDvNo is not null ? dto.GPSDvNo.Trim() : S(existing, "GPSDvNo")),
                ("@DealerCode", dto.DealerCode is not null ? dto.DealerCode.Trim() : S(existing, "DealerCode")),
                ("@StorageCodeCurrent", dto.StorageCodeCurrent is not null ? dto.StorageCodeCurrent.Trim() : S(existing, "StorageCodeCurrent")),
                ("@ModelCode", dto.ModelCode is not null ? dto.ModelCode.Trim() : S(existing, "ModelCode")),
                ("@SpecDescription", dto.SpecDescription is not null ? dto.SpecDescription.Trim() : S(existing, "SpecDescription")),
                ("@BankCode", dto.BankCode is not null ? dto.BankCode.Trim() : S(existing, "BankCode")),
                ("@BankCodeMonitor", dto.BankCodeMonitor is not null ? dto.BankCodeMonitor.Trim() : S(existing, "BankCodeMonitor")),
                ("@GuaranteeNo", dto.GuaranteeNo is not null ? dto.GuaranteeNo.Trim() : S(existing, "GuaranteeNo")),
                ("@GuaranteeDetailStatus", dto.GuaranteeDetailStatus is not null ? dto.GuaranteeDetailStatus.Trim() : S(existing, "GuaranteeDetailStatus")),
                ("@DeliveryOrderNo", dto.DeliveryOrderNo is not null ? dto.DeliveryOrderNo.Trim() : S(existing, "DeliveryOrderNo")),
                ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer is not null ? dto.DeliveryEndDate_Dealer.Trim() : S(existing, "DeliveryEndDate_Dealer")),
                ("@DeliveryDate_EndCustomer", dto.DeliveryDate_EndCustomer is not null ? dto.DeliveryDate_EndCustomer.Trim() : S(existing, "DeliveryDate_EndCustomer")),
                ("@Latitude", dto.Latitude ?? D(existing, "Latitude")),
                ("@Longitude", dto.Longitude ?? D(existing, "Longitude")),
                ("@GpsStatus", dto.GpsStatus is not null ? dto.GpsStatus.Trim() : S(existing, "GpsStatus")),
                ("@LastSignalTime", dto.LastSignalTime is not null ? dto.LastSignalTime.Trim() : S(existing, "LastSignalTime")),
                ("@LogLUDateTime", now), ("@LogLUBy", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsDealer WHERE VIN = @vin", ("@vin", key)));
        });

        g.MapDelete("/bank-gps-dealer/{vin}", async (string vin, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var n = await ExecAsync(conn, "DELETE FROM Fin_BankGpsDealer WHERE VIN = @vin", ("@vin", key));
            return n == 0 ? Err(404, "ErrHTC.Veloca_Car_VIN_GetNoSession", $"Không tìm thấy VIN '{key}'.") : Results.Ok(new { deleted = true, vin = key });
        });

        // =========================================================================
        // 2. FrmBank_MngQLDinhViXeTrenDuong.cs — Quản lý lịch trình xe trên đường
        //    Bảng gốc: Car_VIN ⋈ Car_DeliveryOrder ⋈ Mst_Transporter (Veloca_Car_VIN_GetNoSession)
        // =========================================================================
        g.MapGet("/bank-gps-transit", async (
            AppDbContext db, ClaimsPrincipal user,
            string? dealerCode, string? vin, string? deliveryOrderNo, string? routeStatus, string? bankCode) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = @"SELECT VIN, GPSDvNo, DealerCode, StorageCodeCurrent, ModelCode, SpecDescription,
                               DeliveryOrderNo, ApprovedDate1, ApprovedDate2, DeliveryOutDate, DeliveryExpectedDate,
                               DeliveryEndDate_Dealer, TransporterName, BankCode, BankCodeMonitor,
                               CurrentLat, CurrentLng, SpeedKmh, RouteStatus, UserCode, VelocaPortalUrl,
                               LogLUDateTime, LogLUBy
                        FROM Fin_BankGpsTransit WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dealerCode"; prms.Add(("@dealerCode", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vin)) { sql += " AND VIN = @vin"; prms.Add(("@vin", vin.Trim().ToUpperInvariant())); }
            if (!string.IsNullOrWhiteSpace(deliveryOrderNo)) { sql += " AND DeliveryOrderNo = @doNo"; prms.Add(("@doNo", deliveryOrderNo.Trim())); }
            if (!string.IsNullOrWhiteSpace(routeStatus)) { sql += " AND RouteStatus = @rs"; prms.Add(("@rs", routeStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND (BankCode = @bk OR BankCodeMonitor = @bk)"; prms.Add(("@bk", bankCode.Trim())); }
            sql += " ORDER BY VIN ASC";

            var rows = await QueryRowsAsync(conn, sql, prms);
            var effDealer = string.IsNullOrWhiteSpace(dealerCode) ? "HTC" : dealerCode.Trim();
            var effUser = GetUser(user);
            var velocaUrl = $"https://gsht.veloca.vn:8789/QLxetrenduong.html?dealercode={Uri.EscapeDataString(effDealer)}&usercode={Uri.EscapeDataString(effUser)}";
            return Results.Ok(new { count = rows.Count, velocaUrl, items = rows });
        });

        g.MapPost("/bank-gps-transit", async (AppDbContext db, ClaimsPrincipal user, FinBankGpsTransitDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(vin))
                return Err(400, "ErrHTC.Veloca_Car_VIN_GetNoSession", "Số VIN không được để trống.");

            var conn = await OpenConnAsync(db);
            var existing = await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsTransit WHERE VIN = @vin", ("@vin", vin));
            var doNo = dto.DeliveryOrderNo is not null ? dto.DeliveryOrderNo.Trim() : (existing is not null ? S(existing, "DeliveryOrderNo") : "");
            if (string.IsNullOrEmpty(doNo))
                return Err(400, "ErrHTC.Veloca_Car_VIN_GetNoSession", "Số lệnh giao hàng (DeliveryOrderNo) không được để trống.");

            var dealer = dto.DealerCode is not null
                ? (string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim())
                : (existing is not null ? S(existing, "DealerCode") : "HTC");
            var actor = GetUser(user);
            var now = NowStr();
            var portalUrl = $"https://gsht.veloca.vn:8789/QLxetrenduong.html?dealercode={Uri.EscapeDataString(dealer)}&usercode={Uri.EscapeDataString(actor)}";

            if (existing is null)
            {
                await ExecAsync(conn, @"
                    INSERT INTO Fin_BankGpsTransit
                    (VIN, GPSDvNo, DealerCode, StorageCodeCurrent, ModelCode, SpecDescription,
                     DeliveryOrderNo, ApprovedDate1, ApprovedDate2, DeliveryOutDate, DeliveryExpectedDate,
                     DeliveryEndDate_Dealer, TransporterName, BankCode, BankCodeMonitor,
                     CurrentLat, CurrentLng, SpeedKmh, RouteStatus, UserCode, VelocaPortalUrl, LogLUDateTime, LogLUBy)
                    VALUES (@VIN, @GPSDvNo, @DealerCode, @StorageCodeCurrent, @ModelCode, @SpecDescription,
                            @DeliveryOrderNo, @ApprovedDate1, @ApprovedDate2, @DeliveryOutDate, @DeliveryExpectedDate,
                            @DeliveryEndDate_Dealer, @TransporterName, @BankCode, @BankCodeMonitor,
                            @CurrentLat, @CurrentLng, @SpeedKmh, @RouteStatus, @UserCode, @VelocaPortalUrl, @LogLUDateTime, @LogLUBy)",
                    ("@VIN", vin), ("@GPSDvNo", dto.GPSDvNo?.Trim() ?? ""), ("@DealerCode", dealer),
                    ("@StorageCodeCurrent", dto.StorageCodeCurrent?.Trim() ?? ""),
                    ("@ModelCode", dto.ModelCode?.Trim() ?? ""),
                    ("@SpecDescription", dto.SpecDescription?.Trim() ?? ""),
                    ("@DeliveryOrderNo", doNo),
                    ("@ApprovedDate1", dto.ApprovedDate1?.Trim() ?? ""),
                    ("@ApprovedDate2", dto.ApprovedDate2?.Trim() ?? ""),
                    ("@DeliveryOutDate", dto.DeliveryOutDate?.Trim() ?? now[..10]),
                    ("@DeliveryExpectedDate", dto.DeliveryExpectedDate?.Trim() ?? ""),
                    ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer?.Trim() ?? ""),
                    ("@TransporterName", dto.TransporterName?.Trim() ?? ""),
                    ("@BankCode", dto.BankCode?.Trim() ?? ""),
                    ("@BankCodeMonitor", dto.BankCodeMonitor?.Trim() ?? ""),
                    ("@CurrentLat", dto.CurrentLat ?? 0m), ("@CurrentLng", dto.CurrentLng ?? 0m),
                    ("@SpeedKmh", dto.SpeedKmh ?? 0m),
                    ("@RouteStatus", string.IsNullOrWhiteSpace(dto.RouteStatus) ? "IN_TRANSIT" : dto.RouteStatus.Trim()),
                    ("@UserCode", actor), ("@VelocaPortalUrl", portalUrl),
                    ("@LogLUDateTime", now), ("@LogLUBy", actor));
            }
            else
            {
                await ExecAsync(conn, @"
                    UPDATE Fin_BankGpsTransit SET
                        GPSDvNo = @GPSDvNo, DealerCode = @DealerCode, StorageCodeCurrent = @StorageCodeCurrent,
                        ModelCode = @ModelCode, SpecDescription = @SpecDescription, DeliveryOrderNo = @DeliveryOrderNo,
                        ApprovedDate1 = @ApprovedDate1, ApprovedDate2 = @ApprovedDate2, DeliveryOutDate = @DeliveryOutDate,
                        DeliveryExpectedDate = @DeliveryExpectedDate, DeliveryEndDate_Dealer = @DeliveryEndDate_Dealer,
                        TransporterName = @TransporterName, BankCode = @BankCode, BankCodeMonitor = @BankCodeMonitor,
                        CurrentLat = @CurrentLat, CurrentLng = @CurrentLng, SpeedKmh = @SpeedKmh,
                        RouteStatus = @RouteStatus, VelocaPortalUrl = @VelocaPortalUrl,
                        LogLUDateTime = @LogLUDateTime, LogLUBy = @LogLUBy
                    WHERE VIN = @VIN",
                    ("@VIN", vin),
                    ("@GPSDvNo", dto.GPSDvNo is not null ? dto.GPSDvNo.Trim() : S(existing, "GPSDvNo")),
                    ("@DealerCode", dto.DealerCode is not null ? dealer : S(existing, "DealerCode")),
                    ("@StorageCodeCurrent", dto.StorageCodeCurrent is not null ? dto.StorageCodeCurrent.Trim() : S(existing, "StorageCodeCurrent")),
                    ("@ModelCode", dto.ModelCode is not null ? dto.ModelCode.Trim() : S(existing, "ModelCode")),
                    ("@SpecDescription", dto.SpecDescription is not null ? dto.SpecDescription.Trim() : S(existing, "SpecDescription")),
                    ("@DeliveryOrderNo", dto.DeliveryOrderNo is not null ? doNo : S(existing, "DeliveryOrderNo")),
                    ("@ApprovedDate1", dto.ApprovedDate1 is not null ? dto.ApprovedDate1.Trim() : S(existing, "ApprovedDate1")),
                    ("@ApprovedDate2", dto.ApprovedDate2 is not null ? dto.ApprovedDate2.Trim() : S(existing, "ApprovedDate2")),
                    ("@DeliveryOutDate", dto.DeliveryOutDate is not null ? dto.DeliveryOutDate.Trim() : S(existing, "DeliveryOutDate")),
                    ("@DeliveryExpectedDate", dto.DeliveryExpectedDate is not null ? dto.DeliveryExpectedDate.Trim() : S(existing, "DeliveryExpectedDate")),
                    ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer is not null ? dto.DeliveryEndDate_Dealer.Trim() : S(existing, "DeliveryEndDate_Dealer")),
                    ("@TransporterName", dto.TransporterName is not null ? dto.TransporterName.Trim() : S(existing, "TransporterName")),
                    ("@BankCode", dto.BankCode is not null ? dto.BankCode.Trim() : S(existing, "BankCode")),
                    ("@BankCodeMonitor", dto.BankCodeMonitor is not null ? dto.BankCodeMonitor.Trim() : S(existing, "BankCodeMonitor")),
                    ("@CurrentLat", dto.CurrentLat ?? D(existing, "CurrentLat")),
                    ("@CurrentLng", dto.CurrentLng ?? D(existing, "CurrentLng")),
                    ("@SpeedKmh", dto.SpeedKmh ?? D(existing, "SpeedKmh")),
                    ("@RouteStatus", dto.RouteStatus is not null ? dto.RouteStatus.Trim() : S(existing, "RouteStatus")),
                    ("@VelocaPortalUrl", portalUrl),
                    ("@LogLUDateTime", now), ("@LogLUBy", actor));
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsTransit WHERE VIN = @vin", ("@vin", vin)));
        });

        g.MapPatch("/bank-gps-transit/{vin}", async (string vin, AppDbContext db, ClaimsPrincipal user, FinBankGpsTransitDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var existing = await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsTransit WHERE VIN = @vin", ("@vin", key));
            if (existing is null)
                return Err(404, "ErrHTC.Veloca_Car_VIN_GetNoSession", $"Không tìm thấy lịch trình VIN '{key}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_BankGpsTransit SET
                    GPSDvNo = @GPSDvNo, DeliveryExpectedDate = @DeliveryExpectedDate,
                    DeliveryEndDate_Dealer = @DeliveryEndDate_Dealer, TransporterName = @TransporterName,
                    CurrentLat = @CurrentLat, CurrentLng = @CurrentLng, SpeedKmh = @SpeedKmh,
                    RouteStatus = @RouteStatus, LogLUDateTime = @LogLUDateTime, LogLUBy = @LogLUBy
                WHERE VIN = @VIN",
                ("@VIN", key),
                ("@GPSDvNo", dto.GPSDvNo is not null ? dto.GPSDvNo.Trim() : S(existing, "GPSDvNo")),
                ("@DeliveryExpectedDate", dto.DeliveryExpectedDate is not null ? dto.DeliveryExpectedDate.Trim() : S(existing, "DeliveryExpectedDate")),
                ("@DeliveryEndDate_Dealer", dto.DeliveryEndDate_Dealer is not null ? dto.DeliveryEndDate_Dealer.Trim() : S(existing, "DeliveryEndDate_Dealer")),
                ("@TransporterName", dto.TransporterName is not null ? dto.TransporterName.Trim() : S(existing, "TransporterName")),
                ("@CurrentLat", dto.CurrentLat ?? D(existing, "CurrentLat")),
                ("@CurrentLng", dto.CurrentLng ?? D(existing, "CurrentLng")),
                ("@SpeedKmh", dto.SpeedKmh ?? D(existing, "SpeedKmh")),
                ("@RouteStatus", dto.RouteStatus is not null ? dto.RouteStatus.Trim() : S(existing, "RouteStatus")),
                ("@LogLUDateTime", now), ("@LogLUBy", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_BankGpsTransit WHERE VIN = @vin", ("@vin", key)));
        });

        g.MapDelete("/bank-gps-transit/{vin}", async (string vin, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = vin.Trim().ToUpperInvariant();
            var conn = await OpenConnAsync(db);
            var n = await ExecAsync(conn, "DELETE FROM Fin_BankGpsTransit WHERE VIN = @vin", ("@vin", key));
            return n == 0 ? Err(404, "ErrHTC.Veloca_Car_VIN_GetNoSession", $"Không tìm thấy VIN '{key}'.") : Results.Ok(new { deleted = true, vin = key });
        });

        // =========================================================================
        // 3. FrmDetailHTCInvoice.cs — Chi tiết hóa đơn HTC xuất cho đại lý
        //    Bảng gốc: VAT_HTCInvoice + VAT_HTCInvoiceDetail + VAT_HTCInvoiceDeviceDetail
        //    Biz gốc: VAT_HTCInvoiceUpdate, VAT_HTCInvoiceApprove
        // =========================================================================
        g.MapGet("/htc-invoices", async (
            AppDbContext db, string? htcInvoiceCode, string? htcInvoiceNo, string? dealerCode, string? vatHtcStatus, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_VAT_HTCInvoice WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) { sql += " AND HTCInvoiceCode LIKE @code ESCAPE '\\'"; prms.Add(("@code", LikePattern(htcInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(htcInvoiceNo)) { sql += " AND HTCInvoiceNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(htcInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(vatHtcStatus)) { sql += " AND VatHTCStatus = @st"; prms.Add(("@st", vatHtcStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            sql += " ORDER BY CreatedDate DESC, HTCInvoiceCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/htc-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @code", ("@code", key));
            if (header is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceUpdate", $"Không tìm thấy hóa đơn HTC '{key}'.");

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_HTCInvoiceDetail WHERE HTCInvoiceCode = @code ORDER BY VIN ASC, IsDeviceRow ASC, Id ASC",
                new List<(string, object?)> { ("@code", key) });

            // Nhóm bảng kê theo ProductionYear giống FrmDetailHTCInvoice.cs:560-597
            var bangKe = details
                .GroupBy(r => S(r, "ProductionYear"))
                .Select((grp, i) => new
                {
                    index = i + 1,
                    productionYear = grp.Key,
                    brandName = "Hàng hóa",
                    unit = "Chiếc",
                    qty = grp.Count(),
                    thanhTien = grp.Sum(r => D(r, "ThanhTien"))
                }).ToList();

            return Results.Ok(new { header, details, bangKe });
        });

        g.MapPost("/htc-invoices", async (AppDbContext db, ClaimsPrincipal user, FinHtcInvoiceCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;
            var flagisHtc = string.IsNullOrWhiteSpace(dto.FlagisHTC) ? "1" : dto.FlagisHTC.Trim();
            if (flagisHtc != "1" && flagisHtc != "2")
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidFlagisHTC", "FlagisHTC phải là '1' (HTC) hoặc '2' (HTCLD).");
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidDealerCode", "DealerCode không được để trống.");
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_TableDetailBeBlank", "Danh sách chi tiết xe (VAT_HTCInvoiceDetail) không được rỗng.");

            var dupVin = dto.Details.Where(x => x.IsDeviceRow != 1).GroupBy(x => (x.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(x => string.IsNullOrEmpty(x.Key) || x.Count() > 1);
            if (dupVin is not null)
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_DuplicateKeyDetail", $"VIN rỗng hoặc bị trùng trong chi tiết hóa đơn: '{dupVin.Key}'.");

            var conn = await OpenConnAsync(db);
            var code = string.IsNullOrWhiteSpace(dto.HTCInvoiceCode) ? $"HTCINV{DateTime.Now:yyMMddHHmmssfff}" : dto.HTCInvoiceCode.Trim();
            if (code.Length < 5)
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidHTCInvoiceCode", "Mã hóa đơn HTC (HTCInvoiceCode) phải có ít nhất 5 ký tự.");
            var existing = await QuerySingleAsync(conn, "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", code));
            if (existing is not null)
                return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_InvalidHTCInvoiceCode", $"Mã hóa đơn '{code}' đã tồn tại.");

            var setups = await QueryRowsAsync(conn, "SELECT ModelCode, FlagInvoiceHTMV FROM Fin_Mst_InvoiceSetup", new List<(string, object?)>());
            foreach (var d in dto.Details.Where(x => x.IsDeviceRow != 1))
            {
                var modelKey = (d.ModelCode ?? d.CarType ?? "").Trim();
                if (!string.IsNullOrEmpty(modelKey))
                {
                    var stRow = setups.FirstOrDefault(s => string.Equals(S(s, "ModelCode"), modelKey, StringComparison.OrdinalIgnoreCase));
                    if (stRow is not null && S(stRow, "FlagInvoiceHTMV") != "1")
                        return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceHTMV",
                            $"Model '{modelKey}' chưa bật cờ xuất hóa đơn HTC/HTMV (FlagInvoiceHTMV = '1').");
                }
            }

            var vatRate = dto.VAT ?? 10m;
            decimal congTienHang = dto.Details.Sum(x => x.DonGia ?? x.HTCUnitPrice ?? 0m)
                + (dto.DeviceDetails?.Sum(x => x.Price ?? 0m) ?? 0m);
            decimal congTienThue = Math.Round(congTienHang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
            decimal congTienTT = congTienHang + congTienThue;

            var sellerName = flagisHtc == "2" ? HTCLD_DON_VI_BAN : HTC_DON_VI_BAN;
            var sellerMst = flagisHtc == "2" ? HTCLD_MST : HTC_MST;
            var actor = GetUser(user);
            var now = NowStr();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                if (string.IsNullOrWhiteSpace(dto.InvoiceAdjType))
                {
                    foreach (var d in dto.Details.Where(x => x.IsDeviceRow != 1))
                    {
                        var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                        var existVin = await QuerySingleTxAsync(conn, tx,
                            "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE UPPER(VIN) = @vin AND HTCStatusDetail IN ('P','A','F') AND IsDeviceRow = 0",
                            ("@vin", vin));
                        if (existVin is not null)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.VAT_HTCInvoiceCreate_ExistHTCInvoice",
                                $"Xe VIN '{vin}' đã thuộc hóa đơn HTC hiệu lực '{S(existVin, "HTCInvoiceCode")}'.");
                        }
                    }
                }

                await ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_VAT_HTCInvoice
                (HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate, InvoiceIDCode, InvoiceIDType,
                 DealerCode, CompanyName, CompanyAddress, TaxCode, BuyerName, BuyerBankAccount, PaymentMethod,
                 FlagisHTC, SellerName, SellerAddress, SellerTaxCode, VatHTCStatus,
                 VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                 SourceInvoiceCode, SourceInvoiceName, InvoiceAdjType, RefNo, OS_HDDT_InvoiceCode,
                 InvoicePrintNo, Adj_DeleteReason, BeforeAdj_DeleteRemark, AfterAdj_DeleteRemark, FlagInvoice,
                 CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, LogLUDateTime, LogLUBy)
                VALUES (@HTCInvoiceCode, @HTCInvoiceNo, @HTCInvoiceDate, @InvoiceIDCode, 'HTC',
                        @DealerCode, @CompanyName, @CompanyAddress, @TaxCode, @BuyerName, @BuyerBankAccount, @PaymentMethod,
                        @FlagisHTC, @SellerName, @SellerAddress, @SellerTaxCode, 'P',
                        @VAT, @CONGTIEN_HANG, @CONGTIEN_THUEGTGT, @CONGTIEN_TT,
                        @SourceInvoiceCode, @SourceInvoiceName, @InvoiceAdjType, @RefNo, @OS_HDDT_InvoiceCode,
                        @InvoicePrintNo, '', '', '', @FlagInvoice,
                        @CreatedDate, @CreatedBy, '', '', @LogLUDateTime, @LogLUBy)",
                    ("@HTCInvoiceCode", code),
                    ("@HTCInvoiceNo", dto.HTCInvoiceNo?.Trim() ?? ""),
                    ("@HTCInvoiceDate", dto.HTCInvoiceDate?.Trim() ?? now[..10]),
                    ("@InvoiceIDCode", dto.InvoiceIDCode?.Trim() ?? "AA/22E"),
                    ("@DealerCode", dto.DealerCode.Trim()),
                    ("@CompanyName", dto.CompanyName?.Trim() ?? ""),
                    ("@CompanyAddress", dto.CompanyAddress?.Trim() ?? ""),
                    ("@TaxCode", dto.TaxCode?.Trim() ?? ""),
                    ("@BuyerName", dto.BuyerName?.Trim() ?? ""),
                    ("@BuyerBankAccount", dto.BuyerBankAccount?.Trim() ?? ""),
                    ("@PaymentMethod", string.IsNullOrWhiteSpace(dto.PaymentMethod) ? HINH_THUC_TT_CK : dto.PaymentMethod.Trim()),
                    ("@FlagisHTC", flagisHtc), ("@SellerName", sellerName), ("@SellerAddress", HTC_DIA_CHI), ("@SellerTaxCode", sellerMst),
                    ("@VAT", vatRate), ("@CONGTIEN_HANG", congTienHang), ("@CONGTIEN_THUEGTGT", congTienThue), ("@CONGTIEN_TT", congTienTT),
                    ("@SourceInvoiceCode", string.IsNullOrWhiteSpace(dto.SourceInvoiceCode) ? INVOICE_ROOT : dto.SourceInvoiceCode.Trim().ToUpperInvariant()),
                    ("@SourceInvoiceName", string.IsNullOrWhiteSpace(dto.SourceInvoiceName) ? "Hóa đơn gốc" : dto.SourceInvoiceName.Trim()),
                    ("@InvoiceAdjType", dto.InvoiceAdjType?.Trim() ?? ""),
                    ("@RefNo", dto.RefNo?.Trim() ?? ""),
                    ("@OS_HDDT_InvoiceCode", dto.OS_HDDT_InvoiceCode?.Trim() ?? ""),
                    ("@InvoicePrintNo", dto.InvoicePrintNo?.Trim() ?? ""),
                    ("@FlagInvoice", string.IsNullOrWhiteSpace(dto.FlagInvoice) ? "1" : dto.FlagInvoice.Trim()),
                    ("@CreatedDate", now), ("@CreatedBy", actor), ("@LogLUDateTime", now), ("@LogLUBy", actor));

                foreach (var d in dto.Details)
                {
                    var price = d.DonGia ?? d.HTCUnitPrice ?? 0m;
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_VAT_HTCInvoiceDetail
                        (HTCInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionYear, ProductionMonth,
                         CustomsClearanceDate, InvoiceNoFactory, SpecCode, Unit, Qty, DonGia, HTCUnitPrice, HTCVAT, ThanhTien, HTCStatusDetail, IsDeviceRow)
                        VALUES (@HTCInvoiceCode, @VIN, @EngineNo, @BrandName, @CarType, @ProductionYear, @ProductionMonth,
                                @CustomsClearanceDate, @InvoiceNoFactory, @SpecCode, 'Chiếc', 1, @DonGia, @HTCUnitPrice, @HTCVAT, @ThanhTien, 'P', @IsDeviceRow)",
                        ("@HTCInvoiceCode", code),
                        ("@VIN", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@EngineNo", d.EngineNo?.Trim() ?? ""),
                        ("@BrandName", d.BrandName?.Trim() ?? ""),
                        ("@CarType", d.CarType?.Trim() ?? ""),
                        ("@ProductionYear", d.ProductionYear?.Trim() ?? DateTime.Now.Year.ToString()),
                        ("@ProductionMonth", d.ProductionMonth?.Trim() ?? ""),
                        ("@CustomsClearanceDate", d.CustomsClearanceDate?.Trim() ?? ""),
                        ("@InvoiceNoFactory", d.InvoiceNoFactory?.Trim() ?? ""),
                        ("@SpecCode", d.SpecCode?.Trim() ?? ""),
                        ("@DonGia", price), ("@HTCUnitPrice", d.HTCUnitPrice ?? price),
                        ("@HTCVAT", d.HTCVAT ?? vatRate), ("@ThanhTien", price),
                        ("@IsDeviceRow", d.IsDeviceRow ?? 0));
                }

                if (dto.DeviceDetails is not null)
                {
                    foreach (var dev in dto.DeviceDetails)
                    {
                        var devVat = dev.VAT ?? vatRate;
                        var devPrice = dev.Price ?? 0m;
                        var devVatTotal = Math.Round(devPrice * devVat / 100m, 0, MidpointRounding.AwayFromZero);
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_VAT_HTCInvoiceDeviceDetail
                            (HTCInvoiceCode, VIN, SpecCode, SpecDescription, ActualSpec, ActualSpecDescription,
                             DeviceTypeCode, DeviceName, VAT, Price, VATTotal, PriceVAT)
                            VALUES (@code, @vin, @sc, @sd, @asc, @asd, @dtc, @dn, @vat, @price, @vtot, @pvat)",
                            ("@code", code),
                            ("@vin", (dev.VIN ?? "").Trim().ToUpperInvariant()),
                            ("@sc", dev.SpecCode?.Trim() ?? ""), ("@sd", dev.SpecDescription?.Trim() ?? ""),
                            ("@asc", dev.ActualSpec?.Trim() ?? ""), ("@asd", dev.ActualSpecDescription?.Trim() ?? ""),
                            ("@dtc", dev.DeviceTypeCode?.Trim() ?? ""), ("@dn", dev.DeviceName?.Trim() ?? ""),
                            ("@vat", devVat), ("@price", devPrice), ("@vtot", devVatTotal), ("@pvat", devPrice + devVatTotal));
                    }
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", code)));
        });

        // VAT_HTCInvoiceUpdate (FrmDetailHTCInvoice.cs:454, Delete.BizHTC.Report.cs:87991-88153)
        g.MapPut("/htc-invoices/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinHtcInvoiceUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceUpdate", $"Không tìm thấy hóa đơn HTC '{key}'.");
            if (S(cur, "VatHTCStatus") != "P")
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate", $"Chỉ được cập nhật hóa đơn HTC ở trạng thái Pending ('P'); hiện tại: '{S(cur, "VatHTCStatus")}'.");

            var invNo = dto.HTCInvoiceNo is not null ? dto.HTCInvoiceNo.Trim() : S(cur, "HTCInvoiceNo");
            if (string.IsNullOrEmpty(invNo))
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat1", "Số hóa đơn HTC (HTCInvoiceNo) không được để trống.");
            if (invNo.Length < 7)
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength", "Số hóa đơn HTC phải có tối thiểu 7 ký tự.");
            if (!double.TryParse(invNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat2", "Số hóa đơn HTC phải là chuỗi chữ số hợp lệ.");

            var invIdCode = dto.InvoiceIDCode is not null ? dto.InvoiceIDCode.Trim() : S(cur, "InvoiceIDCode");
            if (string.IsNullOrEmpty(invIdCode))
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate", "Ký hiệu hóa đơn (InvoiceIDCode) không được để trống.");

            var invDate = dto.HTCInvoiceDate is not null ? dto.HTCInvoiceDate.Trim() : S(cur, "HTCInvoiceDate");
            if (!DateTime.TryParse(invDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var curInvDt))
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceDate", "Ngày hóa đơn HTC (HTCInvoiceDate) không đúng định dạng.");

            var dup = await QuerySingleAsync(conn,
                @"SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice
                  WHERE InvoiceIDCode = @idCode AND InvoiceIDType = 'HTC' AND HTCInvoiceNo = @invNo AND HTCInvoiceCode <> @code",
                ("@idCode", invIdCode), ("@invNo", invNo), ("@code", key));
            if (dup is not null)
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoExist", $"Số hóa đơn '{invNo}' đã tồn tại ở ký hiệu '{invIdCode}'.");

            // Guard cận dưới / cận trên ngày hóa đơn theo thứ tự số hóa đơn tăng dần (Delete.BizHTC.Report.cs:88154-88283)
            if (long.TryParse(invNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var curInvNum))
            {
                var peers = await QueryRowsAsync(conn,
                    @"SELECT HTCInvoiceNo, HTCInvoiceDate FROM Fin_VAT_HTCInvoice
                      WHERE InvoiceIDCode = @idCode AND InvoiceIDType = 'HTC' AND VatHTCStatus NOT IN ('R','C') AND HTCInvoiceCode <> @code",
                    new List<(string, object?)> { ("@idCode", invIdCode), ("@code", key) });
                var (canDuoiOk, canDuoiMsg, canTrenOk, canTrenMsg) = CheckInvoiceDateBounds(peers, "HTCInvoiceNo", "HTCInvoiceDate", curInvNum, curInvDt);
                if (!canDuoiOk)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanDuoi", canDuoiMsg);
                if (!canTrenOk)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanTren", canTrenMsg);
            }

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_VAT_HTCInvoice SET
                    HTCInvoiceNo = @HTCInvoiceNo,
                    HTCInvoiceDate = @HTCInvoiceDate,
                    InvoiceIDCode = @InvoiceIDCode,
                    BuyerName = @BuyerName,
                    BuyerBankAccount = @BuyerBankAccount,
                    PaymentMethod = @PaymentMethod,
                    LogLUDateTime = @LogLUDateTime,
                    LogLUBy = @LogLUBy
                WHERE HTCInvoiceCode = @HTCInvoiceCode",
                ("@HTCInvoiceCode", key),
                ("@HTCInvoiceNo", invNo),
                ("@HTCInvoiceDate", invDate),
                ("@InvoiceIDCode", invIdCode),
                ("@BuyerName", dto.BuyerName is not null ? dto.BuyerName.Trim() : S(cur, "BuyerName")),
                ("@BuyerBankAccount", dto.BuyerBankAccount is not null ? dto.BuyerBankAccount.Trim() : S(cur, "BuyerBankAccount")),
                ("@PaymentMethod", dto.PaymentMethod is not null ? dto.PaymentMethod.Trim() : S(cur, "PaymentMethod")),
                ("@LogLUDateTime", now), ("@LogLUBy", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key)));
        });

        // VAT_HTCInvoiceApprove (FrmDetailHTCInvoice.cs: in trên phôi -> duyệt P->F hoặc hủy F->C)
        g.MapPost("/htc-invoices/{code}/approve", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceApproveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var flagUnapprove = (dto.FlagUnapprove ?? "0").Trim();
            if (flagUnapprove != "0" && flagUnapprove != "1")
                return Err(400, "ErrHTC.VAT_HTCInvoiceApprove_InvalidFlagUnapprove", "FlagUnapprove phải là '0' (Duyệt) hoặc '1' (Hủy).");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_HTCInvoiceApprove", $"Không tìm thấy hóa đơn HTC '{key}'.");

            var st = S(cur, "VatHTCStatus");
            var approve = flagUnapprove == "0";
            if (approve && st != "P")
                return Err(400, "ErrHTC.VAT_HTCInvoiceApprove", $"Chỉ duyệt hóa đơn trạng thái 'P'; hiện tại: '{st}'.");
            if (!approve && st != "F")
                return Err(400, "ErrHTC.VAT_HTCInvoiceApprove", $"Chỉ hủy hóa đơn trạng thái 'F'; hiện tại: '{st}'.");
            if (approve && string.IsNullOrWhiteSpace(S(cur, "HTCInvoiceNo")))
                return Err(400, "ErrHTC.VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat1", "Chưa có số hóa đơn HTCInvoiceNo để duyệt.");

            var newSt = approve ? "F" : "C";
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoice SET VatHTCStatus = @st, ApprovedDate = @dt, ApprovedBy = @by, LogLUDateTime = @dt, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c", ("@st", newSt), ("@dt", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_HTCInvoiceDetail SET
                        HTCStatusDetail = @st, ApprovedDate = @dt, ApprovedBy = @by, LogLUDateTime = @dt, LogLUBy = @by
                    WHERE HTCInvoiceCode = @c", ("@st", newSt), ("@dt", now), ("@by", actor), ("@c", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_HTCInvoice WHERE HTCInvoiceCode = @c", ("@c", key)));
        });

        // =========================================================================
        // 4. FrmDetailTCGInvoice.cs — Chi tiết hóa đơn TCG xuất cho HTC
        //    Bảng gốc: VAT_TCGInvoice + VAT_TCGInvoiceDetail
        //    Biz gốc: VAT_TCGInvoiceUpdate, VAT_TCGInvoiceApprove (BizHTC.InvoiceHTC_TCG.cs:3586),
        //             VAT_TCGInvoice_UpdateAdj_DeleteReasonX (BizHTC.HDDTIntergration.cs:13381)
        // =========================================================================
        g.MapGet("/tcg-invoices", async (
            AppDbContext db, string? tcgInvoiceCode, string? tcgInvoiceNo, string? vatTcgStatus, string? flagisHTC) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_VAT_TCGInvoice WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(tcgInvoiceCode)) { sql += " AND TCGInvoiceCode LIKE @code ESCAPE '\\'"; prms.Add(("@code", LikePattern(tcgInvoiceCode))); }
            if (!string.IsNullOrWhiteSpace(tcgInvoiceNo)) { sql += " AND TCGInvoiceNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(tcgInvoiceNo))); }
            if (!string.IsNullOrWhiteSpace(vatTcgStatus)) { sql += " AND VatTCGStatus = @st"; prms.Add(("@st", vatTcgStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(flagisHTC)) { sql += " AND FlagisHTC = @fh"; prms.Add(("@fh", flagisHTC.Trim())); }
            sql += " ORDER BY CreatedDate DESC, TCGInvoiceCode DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/tcg-invoices/{code}", async (string code, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @code", ("@code", key));
            if (header is null)
                return Err(404, "ErrHTC.VAT_TCGInvoiceApprove", $"Không tìm thấy hóa đơn TCG '{key}'.");

            var details = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @code ORDER BY BrandName ASC, CarType ASC, VIN ASC",
                new List<(string, object?)> { ("@code", key) });

            var bangKe = details
                .GroupBy(r => S(r, "ProductionYear"))
                .Select((grp, i) => new
                {
                    index = i + 1,
                    productionYear = grp.Key,
                    brandName = "Hàng hóa",
                    unit = "Chiếc",
                    qty = grp.Count(),
                    thanhTien = grp.Sum(r => D(r, "ThanhTien"))
                }).ToList();

            // FrmDetailTCGInvoice.cs:495, 685 — cảnh báo số lượng xe >= 9 không thể in trên phôi trực tiếp
            return Results.Ok(new { header, details, bangKe, exceedPrintLimit = details.Count >= 9 });
        });

        g.MapPost("/tcg-invoices", async (AppDbContext db, ClaimsPrincipal user, FinTcgInvoiceCreateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var htcErr = await CheckHTCDirectAsync(db, user);
            if (htcErr is not null) return htcErr;
            var flagisHtc = string.IsNullOrWhiteSpace(dto.FlagisHTC) ? "1" : dto.FlagisHTC.Trim();
            if (flagisHtc != "1" && flagisHtc != "2")
                return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Input_FlagisHTCInvalid", "FlagisHTC phải là '1' (HTC) hoặc '2' (HTCLD).");
            if (dto.Details is null || dto.Details.Count == 0)
                return Err(400, "ErrHTC.VAT_TCGInvoiceApprove_TableDetailBlank", "Danh sách chi tiết xe (VAT_TCGInvoiceDetail) không được rỗng.");

            var dupTcgVin = dto.Details.GroupBy(x => (x.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(x => string.IsNullOrEmpty(x.Key) || x.Count() > 1);
            if (dupTcgVin is not null)
                return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_VINInvalid", $"VIN rỗng hoặc bị trùng trong chi tiết hóa đơn TCG: '{dupTcgVin.Key}'.");

            var conn = await OpenConnAsync(db);
            var code = string.IsNullOrWhiteSpace(dto.TCGInvoiceCode) ? $"TCGINV{DateTime.Now:yyMMddHHmmssfff}" : dto.TCGInvoiceCode.Trim();
            if (code.Length < 5)
                return Err(400, "ErrHTC.VAT_TCGInvoiceCreate_InvalidTCGInvoiceCode", "Mã hóa đơn TCG (TCGInvoiceCode) phải có ít nhất 5 ký tự.");
            var existing = await QuerySingleAsync(conn, "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", code));
            if (existing is not null)
                return Err(400, "ErrHTC.VAT_TCGInvoice_Import", $"Mã hóa đơn TCG '{code}' đã tồn tại.");

            var setups = await QueryRowsAsync(conn, "SELECT ModelCode, FlagInvoiceTCG FROM Fin_Mst_InvoiceSetup", new List<(string, object?)>());
            foreach (var d in dto.Details)
            {
                var modelKey = (d.ModelCode ?? d.CarType ?? "").Trim();
                if (!string.IsNullOrEmpty(modelKey))
                {
                    var stRow = setups.FirstOrDefault(s => string.Equals(S(s, "ModelCode"), modelKey, StringComparison.OrdinalIgnoreCase));
                    if (stRow is not null && S(stRow, "FlagInvoiceTCG") != "1")
                        return Err(400, "ErrHTC.Mst_InvoiceSetup_CreateMulti_InvalidFlagInvoiceTCG",
                            $"Model '{modelKey}' chưa bật cờ xuất hóa đơn TCG (FlagInvoiceTCG = '1').");
                }
            }

            var vatRate = dto.VAT ?? 10m;
            decimal congTienHang = dto.Details.Sum(x => x.DonGia ?? x.TCGUnitPrice ?? 0m);
            decimal congTienThue = Math.Round(congTienHang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
            decimal congTienTT = congTienHang + congTienThue;

            var buyerCompany = flagisHtc == "2" ? HTCLD_DON_VI_BAN : HTC_DON_VI_BAN;
            var buyerMst = flagisHtc == "2" ? HTCLD_MST : HTC_MST;
            var actor = GetUser(user);
            var now = NowStr();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                if (string.IsNullOrWhiteSpace(dto.InvoiceAdjType))
                {
                    foreach (var d in dto.Details)
                    {
                        var vin = (d.VIN ?? "").Trim().ToUpperInvariant();
                        var existVin = await QuerySingleTxAsync(conn, tx,
                            "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoiceDetail WHERE UPPER(VIN) = @vin AND TCGStatusDetail IN ('P','A','F')",
                            ("@vin", vin));
                        if (existVin is not null)
                        {
                            await tx.RollbackAsync();
                            return Err(400, "ErrHTC.VAT_TCGInvoiceCreate_ExistTCGInvoice",
                                $"Xe VIN '{vin}' đã thuộc hóa đơn TCG hiệu lực '{S(existVin, "TCGInvoiceCode")}'.");
                        }
                    }
                }

                await ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_VAT_TCGInvoice
                (TCGInvoiceCode, TCGInvoiceNo, TCGInvoiceDate, InvoiceIDCode, InvoiceIDType,
                 FlagisHTC, SellerName, SellerAddress, SellerTaxCode,
                 BuyerName, BuyerCompany, BuyerAddress, BuyerBankAccount, BuyerTaxCode, PaymentMethod,
                 VatTCGStatus, VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                 SourceInvoiceCode, SourceInvoiceName, InvoiceAdjType, RefNo, OS_HDDT_InvoiceCode,
                 Root_TCGInvoiceNo, Root_OS_HDDT_InvoiceCode, Root_TCGInvoiceDate,
                 InvoicePrintNo, Adj_DeleteReason, BeforeAdj_DeleteRemark, AfterAdj_DeleteRemark, FlagInvoice, DealerCode,
                 CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, LogLUDateTime, LogLUBy)
                VALUES (@TCGInvoiceCode, @TCGInvoiceNo, @TCGInvoiceDate, @InvoiceIDCode, 'TCG',
                        @FlagisHTC, @SellerName, @SellerAddress, @SellerTaxCode,
                        @BuyerName, @BuyerCompany, @BuyerAddress, @BuyerBankAccount, @BuyerTaxCode, @PaymentMethod,
                        'P', @VAT, @CONGTIEN_HANG, @CONGTIEN_THUEGTGT, @CONGTIEN_TT,
                        @SourceInvoiceCode, @SourceInvoiceName, @InvoiceAdjType, @RefNo, @OS_HDDT_InvoiceCode,
                        @Root_TCGInvoiceNo, @Root_OS_HDDT_InvoiceCode, @Root_TCGInvoiceDate,
                        @InvoicePrintNo, '', '', '', @FlagInvoice, @DealerCode,
                        @CreatedDate, @CreatedBy, '', '', @LogLUDateTime, @LogLUBy)",
                    ("@TCGInvoiceCode", code),
                    ("@TCGInvoiceNo", dto.TCGInvoiceNo?.Trim() ?? ""),
                    ("@TCGInvoiceDate", dto.TCGInvoiceDate?.Trim() ?? now[..10]),
                    ("@InvoiceIDCode", dto.InvoiceIDCode?.Trim() ?? "TG/22E"),
                    ("@FlagisHTC", flagisHtc),
                    ("@SellerName", TCG_DON_VI_BAN), ("@SellerAddress", HTC_DIA_CHI), ("@SellerTaxCode", TCG_MST),
                    ("@BuyerName", dto.BuyerName?.Trim() ?? ""),
                    ("@BuyerCompany", buyerCompany), ("@BuyerAddress", HTC_DIA_CHI),
                    ("@BuyerBankAccount", dto.BuyerBankAccount?.Trim() ?? ""),
                    ("@BuyerTaxCode", buyerMst),
                    ("@PaymentMethod", string.IsNullOrWhiteSpace(dto.PaymentMethod) ? HINH_THUC_TT_CK : dto.PaymentMethod.Trim()),
                    ("@VAT", vatRate), ("@CONGTIEN_HANG", congTienHang), ("@CONGTIEN_THUEGTGT", congTienThue), ("@CONGTIEN_TT", congTienTT),
                    ("@SourceInvoiceCode", string.IsNullOrWhiteSpace(dto.SourceInvoiceCode) ? INVOICE_ROOT : dto.SourceInvoiceCode.Trim().ToUpperInvariant()),
                    ("@SourceInvoiceName", string.IsNullOrWhiteSpace(dto.SourceInvoiceName) ? "Hóa đơn gốc" : dto.SourceInvoiceName.Trim()),
                    ("@InvoiceAdjType", dto.InvoiceAdjType?.Trim() ?? ""),
                    ("@RefNo", dto.RefNo?.Trim() ?? ""),
                    ("@OS_HDDT_InvoiceCode", dto.OS_HDDT_InvoiceCode?.Trim() ?? ""),
                    ("@Root_TCGInvoiceNo", dto.Root_TCGInvoiceNo?.Trim() ?? ""),
                    ("@Root_OS_HDDT_InvoiceCode", dto.Root_OS_HDDT_InvoiceCode?.Trim() ?? ""),
                    ("@Root_TCGInvoiceDate", dto.Root_TCGInvoiceDate?.Trim() ?? ""),
                    ("@InvoicePrintNo", dto.InvoicePrintNo?.Trim() ?? ""),
                    ("@FlagInvoice", string.IsNullOrWhiteSpace(dto.FlagInvoice) ? "1" : dto.FlagInvoice.Trim()),
                    ("@DealerCode", dto.DealerCode?.Trim() ?? ""),
                    ("@CreatedDate", now), ("@CreatedBy", actor), ("@LogLUDateTime", now), ("@LogLUBy", actor));

                foreach (var d in dto.Details)
                {
                    var price = d.DonGia ?? d.TCGUnitPrice ?? 0m;
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_VAT_TCGInvoiceDetail
                        (TCGInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionYear, ProductionMonth,
                         CustomsClearanceDate, InvoiceNoFactory, SpecCode, Unit, Qty, DonGia, TCGUnitPrice, TCGVAT, ThanhTien, TCGStatusDetail)
                        VALUES (@TCGInvoiceCode, @VIN, @EngineNo, @BrandName, @CarType, @ProductionYear, @ProductionMonth,
                                @CustomsClearanceDate, @InvoiceNoFactory, @SpecCode, 'Chiếc', 1, @DonGia, @TCGUnitPrice, @TCGVAT, @ThanhTien, 'P')",
                        ("@TCGInvoiceCode", code),
                        ("@VIN", (d.VIN ?? "").Trim().ToUpperInvariant()),
                        ("@EngineNo", d.EngineNo?.Trim() ?? ""),
                        ("@BrandName", d.BrandName?.Trim() ?? ""),
                        ("@CarType", d.CarType?.Trim() ?? ""),
                        ("@ProductionYear", d.ProductionYear?.Trim() ?? DateTime.Now.Year.ToString()),
                        ("@ProductionMonth", d.ProductionMonth?.Trim() ?? ""),
                        ("@CustomsClearanceDate", d.CustomsClearanceDate?.Trim() ?? ""),
                        ("@InvoiceNoFactory", d.InvoiceNoFactory?.Trim() ?? ""),
                        ("@SpecCode", d.SpecCode?.Trim() ?? ""),
                        ("@DonGia", price), ("@TCGUnitPrice", d.TCGUnitPrice ?? price),
                        ("@TCGVAT", d.TCGVAT ?? vatRate), ("@ThanhTien", price));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", code)));
        });

        g.MapPut("/tcg-invoices/{code}", async (string code, AppDbContext db, ClaimsPrincipal user, FinTcgInvoiceUpdateDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_TCGInvoiceApprove", $"Không tìm thấy hóa đơn TCG '{key}'.");
            if (S(cur, "VatTCGStatus") != "P")
                return Err(400, "ErrHTC.VAT_TCGInvoiceApprove", $"Chỉ cập nhật hóa đơn TCG ở trạng thái 'P'; hiện tại: '{S(cur, "VatTCGStatus")}'.");

            var invNo = dto.TCGInvoiceNo is not null ? dto.TCGInvoiceNo.Trim() : S(cur, "TCGInvoiceNo");
            if (string.IsNullOrEmpty(invNo))
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoInvalidFormat1", "Số hóa đơn TCG (TCGInvoiceNo) không được để trống.");
            if (invNo.Length != 7)
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoInvalidLength", "Số hóa đơn TCG phải có đúng 7 ký tự số.");
            if (!long.TryParse(invNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var curInvNum))
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoInvalidFormat2", "Số hóa đơn TCG phải là chuỗi số nguyên hợp lệ.");

            var invDate = dto.TCGInvoiceDate is not null ? dto.TCGInvoiceDate.Trim() : S(cur, "TCGInvoiceDate");
            if (!DateTime.TryParse(invDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var curInvDt))
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceDate", "Ngày hóa đơn TCG (TCGInvoiceDate) không đúng định dạng.");

            var invIdCode = dto.InvoiceIDCode is not null ? dto.InvoiceIDCode.Trim() : S(cur, "InvoiceIDCode");
            var dup = await QuerySingleAsync(conn,
                @"SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoice
                  WHERE InvoiceIDCode = @idCode AND InvoiceIDType = 'TCG' AND TCGInvoiceNo = @invNo AND TCGInvoiceCode <> @code",
                ("@idCode", invIdCode), ("@invNo", invNo), ("@code", key));
            if (dup is not null)
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoExist", $"Số hóa đơn TCG '{invNo}' đã tồn tại ở ký hiệu '{invIdCode}'.");

            // Guard cận dưới / cận trên ngày hóa đơn TCG (BizHTC.InvoiceHTC_TCG.cs:4366-4432)
            var peers = await QueryRowsAsync(conn,
                @"SELECT TCGInvoiceNo, TCGInvoiceDate FROM Fin_VAT_TCGInvoice
                  WHERE InvoiceIDCode = @idCode AND InvoiceIDType = 'TCG' AND VatTCGStatus NOT IN ('R','C') AND TCGInvoiceCode <> @code",
                new List<(string, object?)> { ("@idCode", invIdCode), ("@code", key) });
            var (canDuoiOk, canDuoiMsg, canTrenOk, canTrenMsg) = CheckInvoiceDateBounds(peers, "TCGInvoiceNo", "TCGInvoiceDate", curInvNum, curInvDt);
            if (!canDuoiOk)
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceDate_CanDuoi", canDuoiMsg);
            if (!canTrenOk)
                return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceDate_CanTren", canTrenMsg);

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_VAT_TCGInvoice SET
                    TCGInvoiceNo = @TCGInvoiceNo, TCGInvoiceDate = @TCGInvoiceDate, InvoiceIDCode = @InvoiceIDCode,
                    BuyerName = @BuyerName, BuyerBankAccount = @BuyerBankAccount,
                    Adj_DeleteReason = @Adj_DeleteReason, BeforeAdj_DeleteRemark = @BeforeAdj_DeleteRemark,
                    AfterAdj_DeleteRemark = @AfterAdj_DeleteRemark, InvoicePrintNo = @InvoicePrintNo,
                    LogLUDateTime = @LogLUDateTime, LogLUBy = @LogLUBy
                WHERE TCGInvoiceCode = @TCGInvoiceCode",
                ("@TCGInvoiceCode", key),
                ("@TCGInvoiceNo", invNo),
                ("@TCGInvoiceDate", invDate),
                ("@InvoiceIDCode", invIdCode),
                ("@BuyerName", dto.BuyerName is not null ? dto.BuyerName.Trim() : S(cur, "BuyerName")),
                ("@BuyerBankAccount", dto.BuyerBankAccount is not null ? dto.BuyerBankAccount.Trim() : S(cur, "BuyerBankAccount")),
                ("@Adj_DeleteReason", dto.Adj_DeleteReason is not null ? dto.Adj_DeleteReason.Trim() : S(cur, "Adj_DeleteReason")),
                ("@BeforeAdj_DeleteRemark", dto.BeforeAdj_DeleteRemark is not null ? dto.BeforeAdj_DeleteRemark.Trim() : S(cur, "BeforeAdj_DeleteRemark")),
                ("@AfterAdj_DeleteRemark", dto.AfterAdj_DeleteRemark is not null ? dto.AfterAdj_DeleteRemark.Trim() : S(cur, "AfterAdj_DeleteRemark")),
                ("@InvoicePrintNo", dto.InvoicePrintNo is not null ? dto.InvoicePrintNo.Trim() : S(cur, "InvoicePrintNo")),
                ("@LogLUDateTime", now), ("@LogLUBy", actor));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key)));
        });

        // VAT_TCGInvoiceApprove (BizHTC.InvoiceHTC_TCG.cs:3586-3760)
        g.MapPost("/tcg-invoices/{code}/approve", async (string code, AppDbContext db, ClaimsPrincipal user, FinInvoiceApproveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = code.Trim();
            var flagUnapprove = (dto.FlagUnapprove ?? "0").Trim();
            if (flagUnapprove != "0" && flagUnapprove != "1")
                return Err(400, "ErrHTC.VAT_TCGInvoiceApprove1_InvalidFlagUnapprove", "FlagUnapprove phải là '0' (Duyệt) hoặc '1' (Hủy).");

            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key));
            if (cur is null)
                return Err(404, "ErrHTC.VAT_TCGInvoiceApprove", $"Không tìm thấy hóa đơn TCG '{key}'.");

            var st = S(cur, "VatTCGStatus");
            var approve = flagUnapprove == "0";
            if (approve && st != "P")
                return Err(400, "ErrHTC.VAT_TCGInvoiceApprove", $"Chỉ duyệt hóa đơn TCG trạng thái 'P'; hiện tại: '{st}'.");
            if (!approve && st != "F")
                return Err(400, "ErrHTC.VAT_TCGInvoiceApprove", $"Chỉ hủy hóa đơn TCG trạng thái 'F'; hiện tại: '{st}'.");
            if (approve && string.IsNullOrWhiteSpace(S(cur, "TCGInvoiceNo")))
                return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_TCGInvoiceNoInvalid", "Chưa có số hóa đơn TCGInvoiceNo để duyệt.");

            if (!approve)
            {
                // BizHTC.InvoiceHTC_TCG.cs:3691-3744 — kiểm tra detail & không tồn tại VAT_HTCInvoiceDetail ('A','P','F') của VIN
                var details = await QueryRowsAsync(conn, "SELECT VIN FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = @c", new() { ("@c", key) });
                if (details.Count == 0)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceApprove_TableDetailBlank", "Hóa đơn TCG không có dòng chi tiết VIN.");
                foreach (var d in details)
                {
                    var vinVal = S(d, "VIN");
                    var htcDtl = await QuerySingleAsync(conn,
                        "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE VIN = @vin AND HTCStatusDetail IN ('A','P','F')",
                        ("@vin", vinVal));
                    if (htcDtl is not null)
                        return Err(400, "ErrHTC.VAT_TCGInvoiceApprove_ExistHTCInvoice",
                            $"Không thể hủy hóa đơn TCG '{key}': VIN '{vinVal}' đang tồn tại hóa đơn HTC '{S(htcDtl, "HTCInvoiceCode")}' chưa hủy.");
                }
            }

            var newSt = approve ? "F" : "C";
            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoice SET VatTCGStatus = @st, ApprovedDate = @dt, ApprovedBy = @by, LogLUDateTime = @dt, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c", ("@st", newSt), ("@dt", now), ("@by", actor), ("@c", key));
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_VAT_TCGInvoiceDetail SET
                        TCGStatusDetail = @st, ApprovedDate = @dt, ApprovedBy = @by, LogLUDateTime = @dt, LogLUBy = @by
                    WHERE TCGInvoiceCode = @c", ("@st", newSt), ("@dt", now), ("@by", actor), ("@c", key));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = @c", ("@c", key)));
        });

        // =========================================================================
        // 5. FrmDMS40_DlrCtr_CancelBankMD.cs — Hủy ngân hàng phát hành bảo lãnh
        //    Bảng gốc: DMS40_DlrCtr_CancelBankMD
        //    Biz gốc: DMS40_DlrCtr_CancelBankMD_Save / _Finish / _Reject (0.34.Contract.cs:9029-10610)
        // =========================================================================
        g.MapGet("/cancel-bank-md", async (
            AppDbContext db, string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode, string? bankCodeMD, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(cancelBankMDNo)) { sql += " AND CancelBankMDNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(cancelBankMDNo))); }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) { sql += " AND DlrCtrNo LIKE @ctr ESCAPE '\\'"; prms.Add(("@ctr", LikePattern(dlrCtrNo))); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankCodeMD)) { sql += " AND BankCodeMD = @bk"; prms.Add(("@bk", bankCodeMD.Trim())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND CancelBankMDStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY CreateDTime DESC, CancelBankMDNo DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/cancel-bank-md", async (AppDbContext db, ClaimsPrincipal user, FinCancelBankMdSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var dlrCtrNo = (dto.DlrCtrNo ?? "").Trim();
            var bankCode = (dto.BankCodeMD ?? "").Trim();
            var cancelNo = (dto.CancelBankMDNo ?? "").Trim();

            var conn = await OpenConnAsync(db);
            if (isDelete)
            {
                if (string.IsNullOrEmpty(cancelNo))
                    return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save", "Thiếu số phiếu CancelBankMDNo để xóa.");
                var curDel = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", cancelNo));
                if (curDel is null) return Results.Ok(new { deleted = true, cancelBankMDNo = cancelNo });
                var stDel = S(curDel, "CancelBankMDStatus");
                if (stDel != "P" && stDel != "R")
                    return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save_InvalidCancelBankMDStatus",
                        $"Chỉ được xóa phiếu ở trạng thái 'P' hoặc 'R'; hiện tại: '{stDel}'.");
                await ExecAsync(conn, "DELETE FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", cancelNo));
                return Results.Ok(new { deleted = true, cancelBankMDNo = cancelNo });
            }

            var existing = string.IsNullOrEmpty(cancelNo)
                ? null
                : await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", cancelNo));
            var effDlrCtrNo = dto.DlrCtrNo is not null ? dlrCtrNo : (existing is not null ? S(existing, "DlrCtrNo") : "");
            var effBankCode = dto.BankCodeMD is not null ? bankCode : (existing is not null ? S(existing, "BankCodeMD") : "");
            if (string.IsNullOrEmpty(effDlrCtrNo))
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save", "Số phụ lục hợp đồng (DlrCtrNo) không được để trống.");
            if (string.IsNullOrEmpty(effBankCode))
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save", "Mã ngân hàng phát hành bảo lãnh (BankCodeMD) không được để trống.");

            // Quy tắc sinh số phiếu gốc: _strDlrCtrNo + "." + SequenceGet(CancelBankMDNo)
            if (string.IsNullOrEmpty(cancelNo))
                cancelNo = $"{effDlrCtrNo}.CBMD{DateTime.Now:yyMMddHHmmss}";

            var actor = GetUser(user);
            var now = NowStr();
            if (existing is null)
            {
                await ExecAsync(conn, @"
                    INSERT INTO Fin_DMS40_DlrCtr_CancelBankMD
                    (CancelBankMDNo, DlrCtrNo, DealerCode, BankCodeMD, BankNameMD,
                     CreateDTime, CreateBy, LUDTime, LUBy, ApproveDateTime, ApproveBy, CancelDTime, CancelBy,
                     RejectDTime, RejectBy, CancelBankMDStatus, RemarkDlr, RemarkBank, LogLUDateTime, LogLUBy)
                    VALUES (@CancelBankMDNo, @DlrCtrNo, @DealerCode, @BankCodeMD, @BankNameMD,
                            @Now, @Actor, @Now, @Actor, '', '', '', '', '', '', 'P', @RemarkDlr, '', @Now, @Actor)",
                    ("@CancelBankMDNo", cancelNo), ("@DlrCtrNo", effDlrCtrNo),
                    ("@DealerCode", string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim()),
                    ("@BankCodeMD", effBankCode), ("@BankNameMD", dto.BankNameMD?.Trim() ?? ""),
                    ("@RemarkDlr", dto.RemarkDlr?.Trim() ?? ""), ("@Now", now), ("@Actor", actor));
            }
            else
            {
                var curSt = S(existing, "CancelBankMDStatus");
                if (curSt != "P" && curSt != "R")
                    return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save_InvalidCancelBankMDStatus",
                        $"Không thể sửa phiếu '{cancelNo}' khi CancelBankMDStatus = '{curSt}' (chỉ cho phép P, R).");
                await ExecAsync(conn, @"
                    UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                        DlrCtrNo = @DlrCtrNo, DealerCode = @DealerCode, BankCodeMD = @BankCodeMD,
                        BankNameMD = @BankNameMD, RemarkDlr = @RemarkDlr,
                        LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                    WHERE CancelBankMDNo = @CancelBankMDNo",
                    ("@CancelBankMDNo", cancelNo),
                    ("@DlrCtrNo", effDlrCtrNo),
                    ("@DealerCode", dto.DealerCode is not null ? dto.DealerCode.Trim() : S(existing, "DealerCode")),
                    ("@BankCodeMD", effBankCode),
                    ("@BankNameMD", dto.BankNameMD is not null ? dto.BankNameMD.Trim() : S(existing, "BankNameMD")),
                    ("@RemarkDlr", dto.RemarkDlr is not null ? dto.RemarkDlr.Trim() : S(existing, "RemarkDlr")),
                    ("@Now", now), ("@Actor", actor));
            }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", cancelNo)));
        });

        // Đủ 4 chuyển trạng thái chuẩn DMS40_DlrCtr_CancelBankMD (0.34.Contract.cs:9675-10480):
        // P -> A (Ngân hàng duyệt), P -> C (Ngân hàng hủy), A -> F (HTC duyệt hoàn tất), A -> R (HTC từ chối)
        g.MapPost("/cancel-bank-md/{no}/approve", async (string no, AppDbContext db, ClaimsPrincipal user, FinCancelBankMdActionDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", $"Không tìm thấy phiếu hủy NH BL '{key}'.");
            if (S(cur, "CancelBankMDStatus") != "P")
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched", $"Chỉ ngân hàng duyệt phiếu ở trạng thái 'P'; hiện tại: '{S(cur, "CancelBankMDStatus")}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                    CancelBankMDStatus = 'A', ApproveDateTime = @Now, ApproveBy = @Actor,
                    RemarkBank = @RemarkBank, LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE CancelBankMDNo = @no",
                ("@no", key), ("@Now", now), ("@Actor", actor),
                ("@RemarkBank", dto?.RemarkBank is not null ? dto.RemarkBank.Trim() : S(cur, "RemarkBank")));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key)));
        });

        g.MapPost("/cancel-bank-md/{no}/cancel", async (string no, AppDbContext db, ClaimsPrincipal user, FinCancelBankMdActionDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", $"Không tìm thấy phiếu hủy NH BL '{key}'.");
            if (S(cur, "CancelBankMDStatus") != "P")
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched", $"Chỉ ngân hàng hủy phiếu ở trạng thái 'P'; hiện tại: '{S(cur, "CancelBankMDStatus")}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                    CancelBankMDStatus = 'C', CancelDTime = @Now, CancelBy = @Actor,
                    RemarkBank = @RemarkBank, LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE CancelBankMDNo = @no",
                ("@no", key), ("@Now", now), ("@Actor", actor),
                ("@RemarkBank", dto?.RemarkBank is not null ? dto.RemarkBank.Trim() : S(cur, "RemarkBank")));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key)));
        });

        g.MapPost("/cancel-bank-md/{no}/finish", async (string no, AppDbContext db, ClaimsPrincipal user, FinCancelBankMdActionDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", $"Không tìm thấy phiếu hủy NH BL '{key}'.");
            if (S(cur, "CancelBankMDStatus") != "A")
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched", $"HTC chỉ hoàn tất phiếu đã được ngân hàng duyệt ('A'); hiện tại: '{S(cur, "CancelBankMDStatus")}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                    UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                        CancelBankMDStatus = 'F', FinishDTime = @Now, FinishBy = @Actor,
                        RemarkDlr = @RemarkDlr, LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                    WHERE CancelBankMDNo = @no",
                    ("@no", key), ("@Now", now), ("@Actor", actor),
                    ("@RemarkDlr", dto?.RemarkDlr is not null ? dto.RemarkDlr.Trim() : S(cur, "RemarkDlr")));
                // 0.34.Contract.cs:10806-10847: xóa BankCodeMD trên cả DlrCtrNo và DlrCtrNoParent
                var dlrCtrNo = S(cur, "DlrCtrNo");
                if (!string.IsNullOrEmpty(dlrCtrNo))
                {
                    await ExecTxAsync(conn, tx, @"
                        UPDATE Fin_DMS40_CT_DealerContract SET BankCodeMD = '', LogLUDateTime = @Now, LogLUBy = @Actor
                        WHERE DlrCtrNo = @ctr OR DlrCtrNo = (SELECT DlrCtrNoParent FROM Fin_DMS40_CT_DealerContract WHERE DlrCtrNo = @ctr)",
                        ("@Now", now), ("@Actor", actor), ("@ctr", dlrCtrNo));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key)));
        });

        g.MapPost("/cancel-bank-md/{no}/reject", async (string no, AppDbContext db, ClaimsPrincipal user, FinCancelBankMdActionDto? dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", $"Không tìm thấy phiếu hủy NH BL '{key}'.");
            if (S(cur, "CancelBankMDStatus") != "A")
                return Err(400, "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched", $"HTC chỉ từ chối phiếu ở trạng thái 'A'; hiện tại: '{S(cur, "CancelBankMDStatus")}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_DMS40_DlrCtr_CancelBankMD SET
                    CancelBankMDStatus = 'R', RejectDTime = @Now, RejectBy = @Actor,
                    RemarkDlr = @RemarkDlr, LUDTime = @Now, LUBy = @Actor, LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE CancelBankMDNo = @no",
                ("@no", key), ("@Now", now), ("@Actor", actor),
                ("@RemarkDlr", dto?.RemarkDlr is not null ? dto.RemarkDlr.Trim() : S(cur, "RemarkDlr")));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE CancelBankMDNo = @no", ("@no", key)));
        });

        // =========================================================================
        // 6. FrmEBank_MBBank.cs — Kết nối E-Banking MB Bank & MBBank_MakeBulkPayment_v2_1
        //    Nguồn: FrmEBank_MBBank.cs + FrmMngPM.cs:1648-1807 + BizHTC.MBBank.cs:3981-4275
        // =========================================================================
        g.MapGet("/ebank-mbbank", async (AppDbContext db, string? dealerCode, string? bulkInfo, string? status) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_EBank_MBBankBulk WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(bulkInfo)) { sql += " AND BulkInfo = @bi"; prms.Add(("@bi", bulkInfo.Trim())); }
            if (!string.IsNullOrWhiteSpace(status)) { sql += " AND PmtBankingStatus = @st"; prms.Add(("@st", status.Trim())); }
            sql += " ORDER BY CreatedDate DESC, BulkInfo DESC";
            var items = await QueryRowsAsync(conn, sql, prms);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/ebank-mbbank/{bulkInfo}", async (string bulkInfo, AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var key = bulkInfo.Trim();
            var conn = await OpenConnAsync(db);
            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_EBank_MBBankBulk WHERE BulkInfo = @bi", ("@bi", key));
            if (header is null)
                return Err(404, "ErrHTC.MBBank_MakeBulkPayment_v2_1", $"Không tìm thấy lô thanh toán MB Bank '{key}'.");
            var lines = await QueryRowsAsync(conn, "SELECT * FROM Fin_EBank_MBBankBulkItem WHERE BulkInfo = @bi ORDER BY Id ASC", new() { ("@bi", key) });
            return Results.Ok(new { header, lines });
        });

        g.MapPost("/ebank-mbbank/bulk-payment", async (AppDbContext db, ClaimsPrincipal user, FinMbBankBulkPaymentDto dto) =>
        {
            await EnsureSchemaAsync(db);
            // FrmMngPM.cs:1757-1762 — kiểm tra phiên đăng nhập MB E-Banking từ FrmEBank_MBBank
            if (string.IsNullOrWhiteSpace(dto.CorpIdEbanking) || string.IsNullOrWhiteSpace(dto.UserNameEbanking) || string.IsNullOrWhiteSpace(dto.SessionId))
                return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1", "Đẩy lệnh bị hủy do chưa đăng nhập tài khoản Ngân hàng (thiếu CorpId/UserName/SessionId)!");

            if (dto.Payments is null || dto.Payments.Count == 0)
                return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1_Input_PaymentTblInvalid", "Danh sách thanh toán (Pmt_Payment) không được rỗng.");

            // Kiểm tra từng dòng theo FrmMngPM.cs:1669-1729 & BizHTC.MBBank.cs:4140-4268
            var sendBanks = new HashSet<string>(StringComparer.Ordinal);
            var sendAccounts = new HashSet<string>(StringComparer.Ordinal);
            var dealers = new HashSet<string>(StringComparer.Ordinal);

            foreach (var p in dto.Payments)
            {
                var pNo = (p.PaymentNo ?? "").Trim();
                if (string.IsNullOrEmpty(pNo))
                    return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1_Input_PaymentTbl_PaymentNoInvalid", "Số phiếu thanh toán (PaymentNo) không được để trống.");

                var parentBank = (p.BankCodeSendParent ?? "").Trim();
                if (parentBank != "MB.HO")
                    return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1_InvalidBankCodeSend",
                        $"Thanh toán {pNo} có ngân hàng gửi '{parentBank}' chưa hỗ trợ đẩy lệnh MB E-Banking (yêu cầu BankCodeSendParent == 'MB.HO').");

                var pSt = string.IsNullOrWhiteSpace(p.PaymentStatus) ? "P" : p.PaymentStatus.Trim();
                if (pSt != "P")
                    return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1", $"'Trạng thái TT' của thanh toán '{pNo}' không hợp lệ (yêu cầu 'P', hiện tại '{pSt}').");

                sendBanks.Add((p.BankCodeSend ?? "").Trim());
                sendAccounts.Add((p.BankAccountSend ?? "").Trim());
                dealers.Add((p.DealerCode ?? "HTC").Trim());
            }

            if (dealers.Count > 1)
                return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1", "Không thể đẩy lệnh thanh toán của nhiều đại lý trong cùng 1 lô!");
            if (sendBanks.Count > 1)
                return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1_InvalidBankCodeSend", "Các thanh toán không cùng 'NH gửi' (BankCodeSend)!");
            if (sendAccounts.Count > 1)
                return Err(400, "ErrHTC.MBBank_MakeBulkPayment_v2_1_InvalidBankCodeSend", "Các thanh toán không cùng 'Số TK gửi' (BankAccountSend)!");

            var conn = await OpenConnAsync(db);
            var now = NowStr();
            var actor = GetUser(user);
            var bulkInfo = $"{DateTime.Now:yyMM}MB{DateTime.Now:ddHHmmssfff}";
            var dealerCode = dealers.First();
            var bankCodeSend = sendBanks.First();
            var bankAcctSend = sendAccounts.First();
            var totalAmt = dto.Payments.Sum(x => x.TotalAmount ?? 0m);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_EBank_MBBankBulk
                (BulkInfo, CorpIdEbanking, UserNameEbanking, SessionId, TransferType,
                 DealerCode, BankCodeSend, BankAccountSend, PaymentCount, TotalAmount,
                 PmtBankingStatus, EBankUrl, CreatedDate, CreatedBy, LogLUDateTime, LogLUBy)
                VALUES (@BulkInfo, @CorpId, @User, @SessionId, @TransferType,
                        @DealerCode, @BankCodeSend, @BankAccountSend, @Count, @TotalAmount,
                        '1', @EBankUrl, @Now, @Actor, @Now, @Actor)",
                    ("@BulkInfo", bulkInfo),
                    ("@CorpId", dto.CorpIdEbanking.Trim()),
                    ("@User", dto.UserNameEbanking.Trim()),
                    ("@SessionId", dto.SessionId.Trim()),
                    ("@TransferType", string.IsNullOrWhiteSpace(dto.TransferType) ? "INHOUSE" : dto.TransferType.Trim()),
                    ("@DealerCode", dealerCode), ("@BankCodeSend", bankCodeSend), ("@BankAccountSend", bankAcctSend),
                    ("@Count", dto.Payments.Count), ("@TotalAmount", totalAmt),
                    ("@EBankUrl", dto.EBankUrl?.Trim() ?? "https://ebank.mbbank.com.vn/corp"),
                    ("@Now", now), ("@Actor", actor));

                for (var i = 0; i < dto.Payments.Count; i++)
                {
                    var p = dto.Payments[i];
                    var lineId = $"{bulkInfo}{i}";
                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_EBank_MBBankBulkItem
                        (BulkInfo, LineId, PaymentNo, DealerCode, BankCodeSend, BankCodeSendParent,
                         BankAccountSend, BankCodeReceive, BankAccountReceive, TotalAmount, PaymentStatus, PmtBakingStatus)
                        VALUES (@BulkInfo, @LineId, @PaymentNo, @DealerCode, @BankCodeSend, @BankCodeSendParent,
                                @BankAccountSend, @BankCodeReceive, @BankAccountReceive, @TotalAmount, 'P', '1')",
                        ("@BulkInfo", bulkInfo), ("@LineId", lineId), ("@PaymentNo", p.PaymentNo!.Trim()),
                        ("@DealerCode", dealerCode), ("@BankCodeSend", bankCodeSend), ("@BankCodeSendParent", "MB.HO"),
                        ("@BankAccountSend", bankAcctSend),
                        ("@BankCodeReceive", p.BankCodeReceive?.Trim() ?? ""),
                        ("@BankAccountReceive", p.BankAccountReceive?.Trim() ?? ""),
                        ("@TotalAmount", p.TotalAmount ?? 0m));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_EBank_MBBankBulk WHERE BulkInfo = @bi", ("@bi", bulkInfo));
            var lines = await QueryRowsAsync(conn, "SELECT * FROM Fin_EBank_MBBankBulkItem WHERE BulkInfo = @bi ORDER BY Id ASC", new() { ("@bi", bulkInfo) });
            return Results.Ok(new { message = "Đẩy lệnh thanh toán thành công!", header, lines });
        });

        // =========================================================================
        // 7. FrmEBank_VietinBank.cs — Kết nối OAuth2 E-Banking VietinBank
        //    Nguồn: FrmEBank_VietinBank.cs (cas/oauth2.0/authorize + accessToken)
        // =========================================================================
        g.MapGet("/ebank-vietin/authorize-url", (string? clientId, string? redirectUri) =>
        {
            var cid = string.IsNullOrWhiteSpace(clientId) ? "nc9" : clientId.Trim();
            var ruri = string.IsNullOrWhiteSpace(redirectUri) ? "http://127.0.0.1/" : redirectUri.Trim();
            var url = $"https://webdemo.vietinbank.vn/cas/oauth2.0/authorize?response_type=code&client_id={Uri.EscapeDataString(cid)}&redirect_uri={Uri.EscapeDataString(ruri)}";
            return Results.Ok(new { authorizeUrl = url, tokenEndpoint = "https://webdemo.vietinbank.vn/cas/oauth2.0/accessToken", clientId = cid, redirectUri = ruri });
        });

        g.MapGet("/ebank-vietin", async (AppDbContext db, string? dealerCode, string? tokenStatus, string? clientId) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_EBank_VietinToken WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(tokenStatus)) { sql += " AND TokenStatus = @st"; prms.Add(("@st", tokenStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(clientId)) { sql += " AND ClientId = @cid"; prms.Add(("@cid", clientId.Trim())); }
            sql += " ORDER BY CreatedDate DESC, TokenId DESC LIMIT 500";
            var items = await QueryRowsAsync(conn, sql, prms);
            foreach (var it in items) RedactVietinRow(it);
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/ebank-vietin/exchange", async (AppDbContext db, ClaimsPrincipal user, FinVietinExchangeDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var authCode = (dto.AuthCode ?? "").Trim();
            if (string.IsNullOrEmpty(authCode))
                return Err(400, "ErrHTC.RQ_BankingTransactions_PushBank", "Mã xác thực OAuth2 (strCode) không được để trống.");

            var cid = string.IsNullOrWhiteSpace(dto.ClientId) ? "nc9" : dto.ClientId.Trim();
            var ruri = string.IsNullOrWhiteSpace(dto.RedirectUri) ? "http://127.0.0.1/" : dto.RedirectUri.Trim();
            var expiresIn = dto.ExpiresIn is > 0 ? dto.ExpiresIn.Value : 3600;
            var accessToken = string.IsNullOrWhiteSpace(dto.AccessToken)
                ? $"VTB-{cid}-{Guid.NewGuid():N}"
                : dto.AccessToken.Trim();
            var tokenId = $"VTBTOK{DateTime.Now:yyMMddHHmmssfff}";
            var actor = GetUser(user);
            var nowDt = DateTime.Now;
            var now = nowDt.ToString("yyyy-MM-dd HH:mm:ss");
            var expAt = nowDt.AddSeconds(expiresIn).ToString("yyyy-MM-dd HH:mm:ss");
            var authUrl = $"https://webdemo.vietinbank.vn/cas/oauth2.0/authorize?response_type=code&client_id={Uri.EscapeDataString(cid)}&redirect_uri={Uri.EscapeDataString(ruri)}";

            var conn = await OpenConnAsync(db);
            await ExecAsync(conn, @"
                INSERT INTO Fin_EBank_VietinToken
                (TokenId, ClientId, RedirectUri, AuthUrl, AuthCode, AccessToken, ExpiresIn,
                 TokenStatus, DealerCode, UserCode, RefBankCode, Remark, CreatedDate, ExpiresAt, LogLUDateTime, LogLUBy)
                VALUES (@TokenId, @ClientId, @RedirectUri, @AuthUrl, @AuthCode, @AccessToken, @ExpiresIn,
                        'ACTIVE', @DealerCode, @UserCode, @RefBankCode, @Remark, @Now, @ExpiresAt, @Now, @UserCode)",
                ("@TokenId", tokenId), ("@ClientId", cid), ("@RedirectUri", ruri), ("@AuthUrl", authUrl),
                ("@AuthCode", authCode), ("@AccessToken", accessToken), ("@ExpiresIn", expiresIn),
                ("@DealerCode", string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim()),
                ("@UserCode", actor), ("@RefBankCode", dto.RefBankCode?.Trim() ?? ""),
                ("@Remark", dto.Remark?.Trim() ?? ""), ("@Now", now), ("@ExpiresAt", expAt));

            var savedTok = await QuerySingleAsync(conn, "SELECT * FROM Fin_EBank_VietinToken WHERE TokenId = @id", ("@id", tokenId));
            if (savedTok is not null) RedactVietinRow(savedTok);
            return Results.Ok(savedTok);
        });

        g.MapPatch("/ebank-vietin/{tokenId}", async (string tokenId, AppDbContext db, ClaimsPrincipal user, FinVietinPatchDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = tokenId.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_EBank_VietinToken WHERE TokenId = @id", ("@id", key));
            if (cur is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_PushBank", $"Không tìm thấy phiên VietinBank '{key}'.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_EBank_VietinToken SET
                    TokenStatus = @TokenStatus, RefBankCode = @RefBankCode, Remark = @Remark,
                    LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE TokenId = @id",
                ("@id", key),
                ("@TokenStatus", dto.TokenStatus is not null ? dto.TokenStatus.Trim() : S(cur, "TokenStatus")),
                ("@RefBankCode", dto.RefBankCode is not null ? dto.RefBankCode.Trim() : S(cur, "RefBankCode")),
                ("@Remark", dto.Remark is not null ? dto.Remark.Trim() : S(cur, "Remark")),
                ("@Now", now), ("@Actor", actor));
            var patchedTok = await QuerySingleAsync(conn, "SELECT * FROM Fin_EBank_VietinToken WHERE TokenId = @id", ("@id", key));
            if (patchedTok is not null) RedactVietinRow(patchedTok);
            return Results.Ok(patchedTok);
        });

        // =========================================================================
        // 8. FrmImportNewHTCInvoice.cs — Import hóa đơn HTC xuất cho đại lý
        //    Biz gốc: VAT_HTCInvoice_ImportX_20201210 (BizHTC.HDDTIntergration.cs:1718-1965)
        // =========================================================================
        g.MapGet("/import-htc-invoice/logs", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var items = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_ImportLog WHERE InvoiceKind = 'HTC' ORDER BY CreatedDate DESC, Id DESC",
                new List<(string, object?)>());
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/import-htc-invoice", async (AppDbContext db, ClaimsPrincipal user, FinImportHtcInvoiceDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var flagisHtc = (dto.FlagisHTC ?? "").Trim();
            if (flagisHtc != "1" && flagisHtc != "2")
                return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Input_FlagisHTCInvalid", "Chưa chọn pháp nhân hợp lệ (FlagisHTC phải là '1' HTC hoặc '2' HTCLD)!");

            var flagInvoice = (dto.FlagInvoice ?? "1").Trim();
            if (flagInvoice != "1" && flagInvoice != "0")
                return Err(400, "ErrHTC.VAT_HTCInvoice_Import", "Chưa chọn Dữ liệu hóa đơn hợp lệ ('1' Thông thường / '0' Đặc biệt)!");

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Input_Car_CarTblInvalid", "Danh sách dòng import hóa đơn HTC không được rỗng.");

            // Validate từng dòng đúng thứ tự FrmImportNewHTCInvoice.cs:499-545 & BizHTC.HDDTIntergration.cs:1836-1934
            var seenVinsHtc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in dto.Rows)
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_VINInvalid", "VIN không được để trống!");
                if (!seenVinsHtc.Add(vin))
                    return Err(400, "ErrHTC.VAT_HTCInvoiceImportNew_DuplicateKeyDetail", $"Số VIN '{vin}' bị trùng trong lô import hóa đơn HTC!");
                var invNo = (r.HTCInvoiceNo ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(invNo))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_HTCInvoiceNoInvalid", $"Số hóa đơn của VIN {vin} không được để trống!");
                var invDate = (r.HTCInvoiceDate ?? "").Trim();
                if (string.IsNullOrEmpty(invDate) || !DateTime.TryParse(invDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_HTCInvoiceDateInvalid", $"Ngày hóa đơn của VIN {vin} không hợp lệ!");
                var dealer = (r.DealerCode ?? "").Trim();
                if (string.IsNullOrEmpty(dealer))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_DealerCodeInvalid", $"Mã đại lý (DealerCode) của VIN {vin} không được để trống!");
                var srcCode = (r.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(srcCode))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_SourceInvoiceCodeInvalid", $"Loại hóa đơn (SourceInvoiceCode) của VIN {vin} không được để trống!");
                if (srcCode != INVOICE_ROOT && string.IsNullOrWhiteSpace(r.RefNo))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_TInvoiceCodeInvalid", $"Mã tham chiếu HĐ gốc (RefNo) của VIN {vin} không được để trống khi loại HĐ khác INVOICEROOT!");
                if (string.IsNullOrWhiteSpace(r.InvoiceIDCode))
                    return Err(400, "ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_InvoiceIDCodeInvalid", $"Ký hiệu hóa đơn (InvoiceIDCode) của VIN {vin} không được để trống!");
            }

            var conn = await OpenConnAsync(db);
            foreach (var vin in seenVinsHtc)
            {
                var dupVinDb = await QuerySingleAsync(conn,
                    "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoiceDetail WHERE VIN = @v AND HTCStatusDetail IN ('P','F')",
                    ("@v", vin));
                if (dupVinDb is not null)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceImportNew_ExistHTCInvoice",
                        $"VIN '{vin}' đã tồn tại trong hóa đơn HTC '{S(dupVinDb, "HTCInvoiceCode")}'.");
            }
            var groups = dto.Rows.GroupBy(r => new
            {
                No = r.HTCInvoiceNo!.Trim().ToUpperInvariant(),
                Dt = r.HTCInvoiceDate!.Trim(),
                Dl = r.DealerCode!.Trim(),
                IdCode = r.InvoiceIDCode!.Trim().ToUpperInvariant(),
                Src = r.SourceInvoiceCode!.Trim().ToUpperInvariant()
            }).ToList();
            foreach (var grp in groups)
            {
                var dupNoDb = await QuerySingleAsync(conn,
                    "SELECT HTCInvoiceCode FROM Fin_VAT_HTCInvoice WHERE InvoiceIDCode = @id AND HTCInvoiceNo = @no AND VatHTCStatus NOT IN ('R','C')",
                    ("@id", grp.Key.IdCode), ("@no", grp.Key.No));
                if (dupNoDb is not null)
                    return Err(400, "ErrHTC.VAT_HTCInvoiceImportNew_HTCInvoiceNoExist",
                        $"Số hóa đơn HTC '{grp.Key.No}' (ký hiệu '{grp.Key.IdCode}') đã tồn tại trong hệ thống.");
            }
            var actor = GetUser(user);
            var now = NowStr();
            var sellerName = flagisHtc == "2" ? HTCLD_DON_VI_BAN : HTC_DON_VI_BAN;
            var sellerMst = flagisHtc == "2" ? HTCLD_MST : HTC_MST;
            var createdCodes = new List<string>();

            var seq = 0;
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var grp in groups)
                {
                    seq++;
                    var code = $"HTCIMP{DateTime.Now:yyMMddHHmmssfff}{seq:D2}";
                    var first = grp.First();
                    var vatRate = first.VAT ?? 10m;
                    var congHang = grp.Sum(x => x.DonGia ?? 0m);
                    var congThue = Math.Round(congHang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
                    var congTT = congHang + congThue;

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_VAT_HTCInvoice
                        (HTCInvoiceCode, HTCInvoiceNo, HTCInvoiceDate, InvoiceIDCode, InvoiceIDType,
                         DealerCode, CompanyName, CompanyAddress, TaxCode, BuyerName, BuyerBankAccount, PaymentMethod,
                         FlagisHTC, SellerName, SellerAddress, SellerTaxCode, VatHTCStatus,
                         VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                         SourceInvoiceCode, SourceInvoiceName, InvoiceAdjType, RefNo, OS_HDDT_InvoiceCode,
                         InvoicePrintNo, Adj_DeleteReason, BeforeAdj_DeleteRemark, AfterAdj_DeleteRemark, FlagInvoice,
                         CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, LogLUDateTime, LogLUBy)
                        VALUES (@Code, @No, @Dt, @IdCode, 'HTC',
                                @Dl, '', '', '', '', '', 'CK',
                                @FlagisHTC, @SellerName, @SellerAddress, @SellerMst, 'F',
                                @VAT, @Hang, @Thue, @TT,
                                @Src, @SrcName, '', @RefNo, @OsCode,
                                '', '', '', '', @FlagInv,
                                @Now, @Actor, @Now, @Actor, @Now, @Actor)",
                        ("@Code", code), ("@No", grp.Key.No), ("@Dt", grp.Key.Dt), ("@IdCode", grp.Key.IdCode),
                        ("@Dl", grp.Key.Dl), ("@FlagisHTC", flagisHtc), ("@SellerName", sellerName),
                        ("@SellerAddress", HTC_DIA_CHI), ("@SellerMst", sellerMst),
                        ("@VAT", vatRate), ("@Hang", congHang), ("@Thue", congThue), ("@TT", congTT),
                        ("@Src", grp.Key.Src), ("@SrcName", grp.Key.Src == INVOICE_ROOT ? "Hóa đơn gốc" : "Hóa đơn điều chỉnh/thay thế"),
                        ("@RefNo", first.RefNo?.Trim().ToUpperInvariant() ?? ""),
                        ("@OsCode", first.OS_HDDT_InvoiceCode?.Trim().ToUpperInvariant() ?? ""),
                        ("@FlagInv", flagInvoice), ("@Now", now), ("@Actor", actor));

                    foreach (var r in grp)
                    {
                        var price = r.DonGia ?? 0m;
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_VAT_HTCInvoiceDetail
                            (HTCInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionYear, ProductionMonth,
                             CustomsClearanceDate, InvoiceNoFactory, SpecCode, Unit, Qty, DonGia, HTCUnitPrice, HTCVAT, ThanhTien, HTCStatusDetail, IsDeviceRow)
                            VALUES (@Code, @VIN, '', @BrandName, '', @ProdYear, '', '', '', @SpecCode, 'Chiếc', 1, @Price, @Price, @VAT, @Price, 'F', 0)",
                            ("@Code", code), ("@VIN", r.VIN!.Trim().ToUpperInvariant()),
                            ("@BrandName", r.ActualSpec?.Trim() ?? "Xe ô tô Hyundai"),
                            ("@ProdYear", DateTime.Now.Year.ToString()),
                            ("@SpecCode", r.ActualSpec?.Trim() ?? ""),
                            ("@Price", price), ("@VAT", r.VAT ?? vatRate));
                    }
                    createdCodes.Add(code);
                }

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_VAT_ImportLog (InvoiceKind, FlagisHTC, FlagInvoice, RowCount, InvoiceCount, CreatedCodes, CreatedDate, CreatedBy)
                    VALUES ('HTC', @fh, @fi, @rc, @ic, @codes, @now, @by)",
                    ("@fh", flagisHtc), ("@fi", flagInvoice), ("@rc", dto.Rows.Count),
                    ("@ic", createdCodes.Count), ("@codes", string.Join(",", createdCodes)), ("@now", now), ("@by", actor));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                message = "Tạo hóa đơn HTC xuất cho đại lý thành công",
                importedRows = dto.Rows.Count,
                createdInvoices = createdCodes.Count,
                invoiceCodes = createdCodes
            });
        });

        // =========================================================================
        // 9. FrmImportNewTCGInvoice.cs — Import hóa đơn TCG xuất cho đại lý / HTC
        //    Biz gốc: VAT_TCGInvoice_ImportX (BizHTC.HDDTIntergration.cs:15258-16522)
        // =========================================================================
        g.MapGet("/import-tcg-invoice/logs", async (AppDbContext db) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var items = await QueryRowsAsync(conn,
                "SELECT * FROM Fin_VAT_ImportLog WHERE InvoiceKind = 'TCG' ORDER BY CreatedDate DESC, Id DESC",
                new List<(string, object?)>());
            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/import-tcg-invoice", async (AppDbContext db, ClaimsPrincipal user, FinImportTcgInvoiceDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var flagisHtc = (dto.FlagisHTC ?? "").Trim();
            if (flagisHtc != "1" && flagisHtc != "2")
                return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Input_FlagisHTCInvalid", "Chưa chọn pháp nhân hợp lệ (FlagisHTC phải là '1' HTC hoặc '2' HTCLD)!");

            var flagInvoice = (dto.FlagInvoice ?? "1").Trim();
            if (flagInvoice != "1" && flagInvoice != "0")
                return Err(400, "ErrHTC.VAT_TCGInvoice_Import", "Chưa chọn Dữ liệu hóa đơn hợp lệ ('1' Thông thường / '0' Đặc biệt)!");

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Input_Car_CarTblInvalid", "Danh sách dòng import hóa đơn TCG không được rỗng.");

            // Validate đúng thứ tự FrmImportNewTCGInvoice.cs:188-233 & BizHTC.HDDTIntergration.cs:15346-16552
            var seenVinsTcg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in dto.Rows)
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vin))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_VINInvalid", "VIN không được để trống!");
                if (!seenVinsTcg.Add(vin))
                    return Err(400, "ErrHTC.VAT_TCGInvoiceCreate_DuplicateKeyDetail", $"Số VIN '{vin}' bị trùng trong lô import hóa đơn TCG!");
                // BizHTC.HDDTIntergration.cs:16541-16552 — bắt buộc DealerCode khi FlagInvoice == "1" (Thông thường)
                if (flagInvoice == "1" && string.IsNullOrWhiteSpace(r.DealerCode))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_DealerCodeInvalid", $"Mã đại lý (DealerCode) của VIN {vin} không được để trống khi loại hóa đơn là Thông thường!");
                var invNo = (r.TCGInvoiceNo ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(invNo))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_TCGInvoiceNoInvalid", $"Số hóa đơn TCG của VIN {vin} không được để trống!");
                var invDate = (r.TCGInvoiceDate ?? "").Trim();
                if (string.IsNullOrEmpty(invDate) || !DateTime.TryParse(invDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_TCGInvoiceDateInvalid", $"Ngày hóa đơn TCG của VIN {vin} không đúng định dạng!");
                var srcCode = (r.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(srcCode))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_SourceInvoiceCodeInvalid", $"Loại hóa đơn của VIN {vin} không được để trống!");
                if (srcCode != INVOICE_ROOT && string.IsNullOrWhiteSpace(r.RefNo))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_InvalidValues", $"Mã tham chiếu HĐ gốc (RefNo) của VIN {vin} không được để trống!");
                if (string.IsNullOrWhiteSpace(r.InvoiceIDCode))
                    return Err(400, "ErrHTC.VAT_TCGInvoice_ImportX_Car_Car_InvoiceIDCodeInvalid", $"Ký hiệu hóa đơn của VIN {vin} không được để trống!");
            }

            var conn = await OpenConnAsync(db);
            foreach (var vin in seenVinsTcg)
            {
                var dupVinDb = await QuerySingleAsync(conn,
                    "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoiceDetail WHERE VIN = @v AND TCGStatusDetail IN ('P','F')",
                    ("@v", vin));
                if (dupVinDb is not null)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceCreate_ExistTCGInvoice",
                        $"VIN '{vin}' đã tồn tại trong hóa đơn TCG '{S(dupVinDb, "TCGInvoiceCode")}'.");
            }
            var groups = dto.Rows.GroupBy(r => new
            {
                No = r.TCGInvoiceNo!.Trim().ToUpperInvariant(),
                Dt = r.TCGInvoiceDate!.Trim(),
                IdCode = r.InvoiceIDCode!.Trim().ToUpperInvariant(),
                Src = r.SourceInvoiceCode!.Trim().ToUpperInvariant()
            }).ToList();
            foreach (var grp in groups)
            {
                var dupNoDb = await QuerySingleAsync(conn,
                    "SELECT TCGInvoiceCode FROM Fin_VAT_TCGInvoice WHERE InvoiceIDCode = @id AND TCGInvoiceNo = @no AND VatTCGStatus NOT IN ('R','C')",
                    ("@id", grp.Key.IdCode), ("@no", grp.Key.No));
                if (dupNoDb is not null)
                    return Err(400, "ErrHTC.VAT_TCGInvoiceUpdate_TCGInvoiceNoExist",
                        $"Số hóa đơn TCG '{grp.Key.No}' (ký hiệu '{grp.Key.IdCode}') đã tồn tại trong hệ thống.");
            }
            var actor = GetUser(user);
            var now = NowStr();
            var buyerCompany = flagisHtc == "2" ? HTCLD_DON_VI_BAN : HTC_DON_VI_BAN;
            var buyerMst = flagisHtc == "2" ? HTCLD_MST : HTC_MST;
            var createdCodes = new List<string>();

            var seq = 0;
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var grp in groups)
                {
                    seq++;
                    var code = $"TCGIMP{DateTime.Now:yyMMddHHmmssfff}{seq:D2}";
                    var first = grp.First();
                    var vatRate = first.VAT ?? 10m;
                    var congHang = grp.Sum(x => x.DonGia ?? 0m);
                    var congThue = Math.Round(congHang * vatRate / 100m, 0, MidpointRounding.AwayFromZero);
                    var congTT = congHang + congThue;
                    // FrmImportNewTCGInvoice.cs:349 — hóa đơn đặc biệt ('0') không gán DealerCode
                    var dealerCode = flagInvoice == "0" ? "" : (first.DealerCode?.Trim() ?? "");

                    await ExecTxAsync(conn, tx, @"
                        INSERT INTO Fin_VAT_TCGInvoice
                        (TCGInvoiceCode, TCGInvoiceNo, TCGInvoiceDate, InvoiceIDCode, InvoiceIDType,
                         FlagisHTC, SellerName, SellerAddress, SellerTaxCode,
                         BuyerName, BuyerCompany, BuyerAddress, BuyerBankAccount, BuyerTaxCode, PaymentMethod,
                         VatTCGStatus, VAT, CONGTIEN_HANG, CONGTIEN_THUEGTGT, CONGTIEN_TT,
                         SourceInvoiceCode, SourceInvoiceName, InvoiceAdjType, RefNo, OS_HDDT_InvoiceCode,
                         Root_TCGInvoiceNo, Root_OS_HDDT_InvoiceCode, Root_TCGInvoiceDate,
                         InvoicePrintNo, Adj_DeleteReason, BeforeAdj_DeleteRemark, AfterAdj_DeleteRemark, FlagInvoice, DealerCode,
                         CreatedDate, CreatedBy, ApprovedDate, ApprovedBy, LogLUDateTime, LogLUBy)
                        VALUES (@Code, @No, @Dt, @IdCode, 'TCG',
                                @FlagisHTC, @SellerName, @SellerAddress, @SellerMst,
                                '', @BuyerCompany, @SellerAddress, '', @BuyerMst, 'CK',
                                'F', @VAT, @Hang, @Thue, @TT,
                                @Src, @SrcName, '', @RefNo, @OsCode,
                                '', '', '',
                                '', '', '', '', @FlagInv, @Dl,
                                @Now, @Actor, @Now, @Actor, @Now, @Actor)",
                        ("@Code", code), ("@No", grp.Key.No), ("@Dt", grp.Key.Dt), ("@IdCode", grp.Key.IdCode),
                        ("@FlagisHTC", flagisHtc), ("@SellerName", TCG_DON_VI_BAN),
                        ("@SellerAddress", HTC_DIA_CHI), ("@SellerMst", TCG_MST),
                        ("@BuyerCompany", buyerCompany), ("@BuyerMst", buyerMst),
                        ("@VAT", vatRate), ("@Hang", congHang), ("@Thue", congThue), ("@TT", congTT),
                        ("@Src", grp.Key.Src), ("@SrcName", grp.Key.Src == INVOICE_ROOT ? "Hóa đơn gốc" : "Hóa đơn điều chỉnh/thay thế"),
                        ("@RefNo", first.RefNo?.Trim().ToUpperInvariant() ?? ""),
                        ("@OsCode", first.OS_HDDT_InvoiceCode?.Trim().ToUpperInvariant() ?? ""),
                        ("@FlagInv", flagInvoice), ("@Dl", dealerCode), ("@Now", now), ("@Actor", actor));

                    foreach (var r in grp)
                    {
                        var price = r.DonGia ?? 0m;
                        await ExecTxAsync(conn, tx, @"
                            INSERT INTO Fin_VAT_TCGInvoiceDetail
                            (TCGInvoiceCode, VIN, EngineNo, BrandName, CarType, ProductionYear, ProductionMonth,
                             CustomsClearanceDate, InvoiceNoFactory, SpecCode, Unit, Qty, DonGia, TCGUnitPrice, TCGVAT, ThanhTien, TCGStatusDetail)
                            VALUES (@Code, @VIN, '', @BrandName, '', @ProdYear, '', '', '', @SpecCode, 'Chiếc', 1, @Price, @Price, @VAT, @Price, 'F')",
                            ("@Code", code), ("@VIN", r.VIN!.Trim().ToUpperInvariant()),
                            ("@BrandName", r.ActualSpec?.Trim() ?? "Xe ô tô Hyundai"),
                            ("@ProdYear", DateTime.Now.Year.ToString()),
                            ("@SpecCode", r.ActualSpec?.Trim() ?? ""),
                            ("@Price", price), ("@VAT", r.VAT ?? vatRate));
                    }
                    createdCodes.Add(code);
                }

                await ExecTxAsync(conn, tx, @"
                    INSERT INTO Fin_VAT_ImportLog (InvoiceKind, FlagisHTC, FlagInvoice, RowCount, InvoiceCount, CreatedCodes, CreatedDate, CreatedBy)
                    VALUES ('TCG', @fh, @fi, @rc, @ic, @codes, @now, @by)",
                    ("@fh", flagisHtc), ("@fi", flagInvoice), ("@rc", dto.Rows.Count),
                    ("@ic", createdCodes.Count), ("@codes", string.Join(",", createdCodes)), ("@now", now), ("@by", actor));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }

            return Results.Ok(new
            {
                message = "Tạo hóa đơn TCG xuất cho đại lý thành công",
                importedRows = dto.Rows.Count,
                createdInvoices = createdCodes.Count,
                invoiceCodes = createdCodes
            });
        });

        // =========================================================================
        // 10. FrmQL_DeNghiGDNganHang.cs — Quản lý đề nghị giao dịch ngân hàng (VPBank/VietinBank/VIB)
        //     Bảng gốc: RQ_BankingTransactions + RQ_BankingTransAttachFile
        //     Biz gốc: RQ_BankingTransactions_Get / _Save / _Cancel / _PushBank (BizHTC.VietinBank.cs)
        // =========================================================================
        g.MapGet("/rq-banking-trans", async (
            AppDbContext db,
            string? rqBankingTransNo, string? dealerCode, string? bankCode, string? refBankCode,
            string? bkTransStatus, string? bkTransBankStatus, string? createdDateFrom, string? createdDateTo) =>
        {
            await EnsureSchemaAsync(db);
            var conn = await OpenConnAsync(db);
            var sql = "SELECT * FROM Fin_RQ_BankingTransactions WHERE 1=1";
            var prms = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(rqBankingTransNo)) { sql += " AND RQ_BankingTransNo LIKE @no ESCAPE '\\'"; prms.Add(("@no", LikePattern(rqBankingTransNo))); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { sql += " AND DealerCode = @dl"; prms.Add(("@dl", dealerCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(bankCode)) { sql += " AND BankCode = @bk"; prms.Add(("@bk", bankCode.Trim())); }
            if (!string.IsNullOrWhiteSpace(refBankCode)) { sql += " AND RefBankCode LIKE @ref ESCAPE '\\'"; prms.Add(("@ref", LikePattern(refBankCode))); }
            if (!string.IsNullOrWhiteSpace(bkTransStatus)) { sql += " AND BkTransStatus = @st"; prms.Add(("@st", bkTransStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(bkTransBankStatus)) { sql += " AND BkTransBankStatus = @bst"; prms.Add(("@bst", bkTransBankStatus.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateFrom)) { sql += " AND CreatedDate >= @df"; prms.Add(("@df", createdDateFrom.Trim())); }
            if (!string.IsNullOrWhiteSpace(createdDateTo)) { sql += " AND CreatedDate <= @dt"; prms.Add(("@dt", createdDateTo.Trim() + " 23:59:59")); }
            sql += " ORDER BY CreatedDate DESC, RQ_BankingTransNo DESC LIMIT 500";

            var items = await QueryRowsAsync(conn, sql, prms);
            var files = new List<Dictionary<string, object?>>();
            if (items.Count > 0)
            {
                var fpNames = new List<string>();
                var fPrms = new List<(string, object?)>();
                for (var i = 0; i < items.Count; i++)
                {
                    fpNames.Add($"@f{i}");
                    fPrms.Add(($"@f{i}", S(items[i], "RQ_BankingTransNo")));
                }
                files = await QueryRowsAsync(conn,
                    $"SELECT * FROM Fin_RQ_BankingTransAttachFile WHERE FlagDeleted <> '1' AND RQ_BankingTransNo IN ({string.Join(",", fpNames)}) ORDER BY Id ASC",
                    fPrms);
            }
            return Results.Ok(new { count = items.Count, items, files });
        });

        g.MapPost("/rq-banking-trans", async (AppDbContext db, ClaimsPrincipal user, FinRqBankingTransSaveDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var no = (dto.RQ_BankingTransNo ?? "").Trim();
            var conn = await OpenConnAsync(db);

            if (isDelete)
            {
                if (string.IsNullOrEmpty(no))
                    return Err(400, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", "Thiếu số đề nghị RQ_BankingTransNo để xóa.");
                var curDel = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", no));
                if (curDel is null)
                    return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị '{no}'.");
                // FrmQL_DeNghiGDNganHang.cs:399-403 — chỉ xóa khi 2 trạng thái đều là 'P' - 'P'
                if (S(curDel, "BkTransStatus") != "P" || S(curDel, "BkTransBankStatus") != "P")
                    return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidBkTransStatus", "Không thể xóa nếu hai trạng thái khác 'P' - 'P'!");

                await using var txDel = await conn.BeginTransactionAsync();
                try
                {
                    await ExecTxAsync(conn, txDel, "DELETE FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no", ("@no", no));
                    await ExecTxAsync(conn, txDel, "DELETE FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", no));
                    await txDel.CommitAsync();
                }
                catch { await txDel.RollbackAsync(); throw; }
                return Results.Ok(new { deleted = true, rqBankingTransNo = no });
            }

            var existing = string.IsNullOrEmpty(no)
                ? null
                : await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", no));
            var bank = dto.BankCode is not null ? dto.BankCode.Trim() : (existing is not null ? S(existing, "BankCode") : "");
            var dealer = dto.DealerCode is not null ? dto.DealerCode.Trim() : (existing is not null ? S(existing, "DealerCode") : "");
            if (string.IsNullOrEmpty(bank))
                return Err(400, "ErrHTC.RQ_BankingTransactions_CheckDB_BankCodeInvalid", "Mã ngân hàng (BankCode) không được để trống.");
            if (string.IsNullOrEmpty(dealer))
                return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidValue", "Mã đại lý (DealerCode) không được để trống.");

            if (string.IsNullOrEmpty(no))
                no = $"RQBK{DateTime.Now:yyMMddHHmmssfff}";

            var actor = GetUser(user);
            var now = NowStr();
            await using var txSave = await conn.BeginTransactionAsync();
            try
            {
                if (existing is null)
                {
                    await ExecTxAsync(conn, txSave, @"
                        INSERT INTO Fin_RQ_BankingTransactions
                        (RQ_BankingTransNo, BankCode, MB_BankName, DealerCode, MD_DealerName, BizResNumber,
                         CreatedDate, CreatedBy, Remark, RefBankCode, BankRemark,
                         BkTransStatus, BkTransBankStatus, TrangThaiBS, CancelDate, CancelBy, PushBankDate, PushBankBy,
                         LogLUDateTime, LogLUBy)
                        VALUES (@No, @BankCode, @BankName, @DealerCode, @DealerName, @BizResNumber,
                                @Now, @Actor, @Remark, '', '',
                                'P', 'P', '', '', '', '', '', @Now, @Actor)",
                        ("@No", no), ("@BankCode", bank), ("@BankName", dto.MB_BankName?.Trim() ?? bank),
                        ("@DealerCode", dealer), ("@DealerName", dto.MD_DealerName?.Trim() ?? dealer),
                        ("@BizResNumber", dto.BizResNumber?.Trim() ?? ""), ("@Remark", dto.Remark?.Trim() ?? ""),
                        ("@Now", now), ("@Actor", actor));
                }
                else
                {
                    var st = S(existing, "BkTransStatus");
                    if (st != "P" && st != "A")
                        return Err(400, "ErrHTC.RQ_BankingTransactions_Save_InvalidBkTransStatus",
                            $"Không thể cập nhật đề nghị ở trạng thái '{st}'.");
                    // Anti-wipe partial update
                    await ExecTxAsync(conn, txSave, @"
                        UPDATE Fin_RQ_BankingTransactions SET
                            BankCode = @BankCode, MB_BankName = @BankName, DealerCode = @DealerCode,
                            MD_DealerName = @DealerName, BizResNumber = @BizResNumber, Remark = @Remark,
                            LogLUDateTime = @Now, LogLUBy = @Actor
                        WHERE RQ_BankingTransNo = @No",
                        ("@No", no),
                        ("@BankCode", dto.BankCode is not null ? bank : S(existing, "BankCode")),
                        ("@BankName", dto.MB_BankName is not null ? dto.MB_BankName.Trim() : S(existing, "MB_BankName")),
                        ("@DealerCode", dto.DealerCode is not null ? dealer : S(existing, "DealerCode")),
                        ("@DealerName", dto.MD_DealerName is not null ? dto.MD_DealerName.Trim() : S(existing, "MD_DealerName")),
                        ("@BizResNumber", dto.BizResNumber is not null ? dto.BizResNumber.Trim() : S(existing, "BizResNumber")),
                        ("@Remark", dto.Remark is not null ? dto.Remark.Trim() : S(existing, "Remark")),
                        ("@Now", now), ("@Actor", actor));
                }

                if (dto.AttachFiles is not null)
                {
                    await ExecTxAsync(conn, txSave, "DELETE FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no", ("@no", no));
                    foreach (var f in dto.AttachFiles)
                    {
                        if (string.IsNullOrWhiteSpace(f.BkTransFileName)) continue;
                        await ExecTxAsync(conn, txSave, @"
                            INSERT INTO Fin_RQ_BankingTransAttachFile
                            (RQ_BankingTransNo, BkTransFileType, BkTransFileName, BkTransFilePath, FileSizeKB, LogLUDateTime, LogLUBy)
                            VALUES (@no, @ft, @fn, @fp, @kb, @now, @by)",
                            ("@no", no), ("@ft", f.BkTransFileType?.Trim() ?? "PLHD"),
                            ("@fn", f.BkTransFileName.Trim()), ("@fp", f.BkTransFilePath?.Trim() ?? ""),
                            ("@kb", f.FileSizeKB ?? 0m), ("@now", now), ("@by", actor));
                    }
                }
                await txSave.CommitAsync();
            }
            catch { await txSave.RollbackAsync(); throw; }

            var header = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", no));
            var files = await QueryRowsAsync(conn, "SELECT * FROM Fin_RQ_BankingTransAttachFile WHERE RQ_BankingTransNo = @no ORDER BY Id ASC", new() { ("@no", no) });
            return Results.Ok(new { header, files });
        });

        // RQ_BankingTransactions_PushBank (FrmQL_DeNghiGDNganHang.cs:483-521, BizHTC.VietinBank.cs:15555-15720)
        g.MapPost("/rq-banking-trans/{no}/push-bank", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị '{key}'.");

            var st = S(cur, "BkTransStatus");
            var bst = S(cur, "BkTransBankStatus");
            var bankCode = S(cur, "BankCode").Trim().ToUpperInvariant();
            // Phân nhánh theo ngân hàng (BizHTC.VietinBank.cs:15623-15830):
            // VietinBank chỉ cho đẩy ở (P-P), (A-A3), (A-A4); VIB/VPBank cho (P-P), (A-A1/A2/A3/A4)
            bool canPush = bankCode == "VIETINBANK"
                ? ((st == "P" && bst == "P") || (st == "A" && (bst == "A3" || bst == "A4")))
                : ((st == "P" && bst == "P") || (st == "A" && (bst == "A1" || bst == "A2" || bst == "A3" || bst == "A4")));
            if (!canPush)
                return Err(400, "ErrHTC.RQ_BankingTransactions_CheckDB_StatusInvalid",
                    bankCode == "VIETINBANK"
                        ? $"VietinBank không thể gửi từ trạng thái ('{st}' - '{bst}'). Chỉ hỗ trợ ('P'-'P') hoặc ('A'-'A3/A4')."
                        : $"Không thể gửi ngân hàng từ trạng thái ('{st}' - '{bst}'). Chỉ hỗ trợ ('P'-'P') hoặc ('A'-'A1/A2/A3/A4').");

            var refCode = string.IsNullOrWhiteSpace(S(cur, "RefBankCode"))
                ? $"REF-{S(cur, "BankCode")}-{DateTime.Now:yyMMddHHmmss}"
                : S(cur, "RefBankCode");
            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_RQ_BankingTransactions SET
                    BkTransStatus = 'A', BkTransBankStatus = 'A0', RefBankCode = @ref,
                    PushBankDate = @now, PushBankBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE RQ_BankingTransNo = @no",
                ("@ref", refCode), ("@now", now), ("@by", actor), ("@no", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key)));
        });

        // RQ_BankingTransactions_Cancel (FrmQL_DeNghiGDNganHang.cs:437-481, BizHTC.VietinBank.cs:11571-11644)
        g.MapPost("/rq-banking-trans/{no}/cancel", async (string no, AppDbContext db, ClaimsPrincipal user) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị '{key}'.");

            var st = S(cur, "BkTransStatus");
            var bst = S(cur, "BkTransBankStatus");
            // Luật canonical: chỉ hủy khi BkTransStatus == "A" && BkTransBankStatus in ("A1","A2","A3")
            if (st != "A" || (bst != "A1" && bst != "A2" && bst != "A3"))
                return Err(400, "ErrHTC.RQ_BankingTransactions_CheckDB_StatusNotMatched",
                    "Không thể hủy nếu 2 trạng thái khác 'A' - 'A1'/'A2'/'A3'!");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_RQ_BankingTransactions SET
                    BkTransStatus = 'C', BkTransBankStatus = 'C',
                    CancelDate = @now, CancelBy = @by, LogLUDateTime = @now, LogLUBy = @by
                WHERE RQ_BankingTransNo = @no",
                ("@now", now), ("@by", actor), ("@no", key));

            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key)));
        });

        // Cập nhật trạng thái phản hồi từ ngân hàng (anti-wipe partial update)
        g.MapPatch("/rq-banking-trans/{no}/bank-status", async (string no, AppDbContext db, ClaimsPrincipal user, FinRqBankCallbackDto dto) =>
        {
            await EnsureSchemaAsync(db);
            var key = no.Trim();
            var conn = await OpenConnAsync(db);
            var cur = await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key));
            if (cur is null)
                return Err(404, "ErrHTC.RQ_BankingTransactions_CheckDB_BankingTransNoNotFound", $"Không tìm thấy đề nghị '{key}'.");

            var validBankStatuses = new HashSet<string> { "P", "P1", "A0", "A1", "A2", "A3", "A4", "F", "C", "R" };
            if (dto.BkTransBankStatus is not null && !validBankStatuses.Contains(dto.BkTransBankStatus.Trim()))
                return Err(400, "ErrHTC.RQ_BankingTransactions_CheckDB_StatusInvalid", $"Trạng thái ngân hàng '{dto.BkTransBankStatus}' không hợp lệ.");

            var actor = GetUser(user);
            var now = NowStr();
            await ExecAsync(conn, @"
                UPDATE Fin_RQ_BankingTransactions SET
                    BkTransStatus = @st, BkTransBankStatus = @bst, RefBankCode = @ref,
                    BankRemark = @brm, TrangThaiBS = @ttbs, LogLUDateTime = @now, LogLUBy = @by
                WHERE RQ_BankingTransNo = @no",
                ("@no", key),
                ("@st", dto.BkTransStatus is not null ? dto.BkTransStatus.Trim() : S(cur, "BkTransStatus")),
                ("@bst", dto.BkTransBankStatus is not null ? dto.BkTransBankStatus.Trim() : S(cur, "BkTransBankStatus")),
                ("@ref", dto.RefBankCode is not null ? dto.RefBankCode.Trim() : S(cur, "RefBankCode")),
                ("@brm", dto.BankRemark is not null ? dto.BankRemark.Trim() : S(cur, "BankRemark")),
                ("@ttbs", dto.TrangThaiBS is not null ? dto.TrangThaiBS.Trim() : S(cur, "TrangThaiBS")),
                ("@now", now), ("@by", actor));
            return Results.Ok(await QuerySingleAsync(conn, "SELECT * FROM Fin_RQ_BankingTransactions WHERE RQ_BankingTransNo = @no", ("@no", key)));
        });

        // Wave 2 — 10 màn Tài chính / Bảo lãnh / Ngân hàng / Hóa đơn VAT (cô lập hoàn toàn, 0 dòng sửa trong Program.cs)
        FinanceModuleWave2Endpoints.Map(app, g);

        // Wave 3 — 10 màn Ngân hàng / Hóa đơn / Thanh toán / Bảo lãnh / Kế toán (cô lập hoàn toàn, 0 dòng sửa trong Program.cs)
        app.MapFinanceWave3Endpoints();

        // Wave 4 — 12 màn Bảo lãnh / Thanh toán / Đòi nợ BL / Hóa đơn & Thiết lập (cô lập hoàn toàn, 0 dòng sửa trong Program.cs)
        app.MapFinanceWave4Endpoints();

        // Wave 5 — 14 màn Bảo lãnh / Thế chấp / BBBG / Giao dịch NH / AVN / Hóa đơn / Danh mục NH (cô lập hoàn toàn, 0 dòng sửa trong Program.cs)
        app.MapFinanceWave5Endpoints();

        // Wave 6 — 14 màn Bảo lãnh / Hóa đơn / Danh mục NH-ĐL / Điều khoản TT / Chữ ký số / BankClient (cô lập hoàn toàn, 0 dòng sửa trong Program.cs)
        app.MapFinanceWave6Endpoints();

        // Wave 7 FINAL — 16 màn BankClient / Báo cáo Tài chính / Chiết khấu TT / Giải chấp / Chi phí TC (100% MOD_FINANCE DONE, 0 dòng sửa trong Program.cs)
        app.MapFinanceWave7Endpoints();
    }

    // =========================================================================
    // Helpers: Schema SQLite + Postgres idempotent & ADO.NET safe query helpers
    // =========================================================================
    internal static async Task EnsureSchemaAsync(AppDbContext db)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync();
        try
        {
            if (_schemaReady) return;
            var isPg = db.Database.IsNpgsql();
            var idCol = isPg ? "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY" : "INTEGER PRIMARY KEY AUTOINCREMENT";
            var numCol = isPg ? "NUMERIC(18,2)" : "REAL";
            var pctCol = isPg ? "NUMERIC(18,8)" : "REAL";
            var coordCol = isPg ? "DOUBLE PRECISION" : "REAL";
            var conn = await OpenConnAsync(db);

            var ddls = new[]
            {
                $@"CREATE TABLE IF NOT EXISTS Fin_BankGpsDealer (
                    VIN TEXT PRIMARY KEY,
                    GPSDvNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    StorageCodeCurrent TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    GuaranteeDetailStatus TEXT NOT NULL DEFAULT 'A',
                    DeliveryOrderNo TEXT NOT NULL DEFAULT '',
                    DeliveryEndDate_Dealer TEXT NOT NULL DEFAULT '',
                    DeliveryDate_EndCustomer TEXT NOT NULL DEFAULT '',
                    Latitude {coordCol} NOT NULL DEFAULT 0,
                    Longitude {coordCol} NOT NULL DEFAULT 0,
                    GpsStatus TEXT NOT NULL DEFAULT 'ONLINE',
                    LastSignalTime TEXT NOT NULL DEFAULT '',
                    UserCode TEXT NOT NULL DEFAULT '',
                    VelocaPortalUrl TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_BankGpsTransit (
                    VIN TEXT PRIMARY KEY,
                    GPSDvNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    StorageCodeCurrent TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    DeliveryOrderNo TEXT NOT NULL DEFAULT '',
                    ApprovedDate1 TEXT NOT NULL DEFAULT '',
                    ApprovedDate2 TEXT NOT NULL DEFAULT '',
                    DeliveryOutDate TEXT NOT NULL DEFAULT '',
                    DeliveryExpectedDate TEXT NOT NULL DEFAULT '',
                    DeliveryEndDate_Dealer TEXT NOT NULL DEFAULT '',
                    TransporterName TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    CurrentLat {coordCol} NOT NULL DEFAULT 0,
                    CurrentLng {coordCol} NOT NULL DEFAULT 0,
                    SpeedKmh {numCol} NOT NULL DEFAULT 0,
                    RouteStatus TEXT NOT NULL DEFAULT 'IN_TRANSIT',
                    UserCode TEXT NOT NULL DEFAULT '',
                    VelocaPortalUrl TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_HTCInvoice (
                    HTCInvoiceCode TEXT PRIMARY KEY,
                    HTCInvoiceNo TEXT NOT NULL DEFAULT '',
                    HTCInvoiceDate TEXT NOT NULL DEFAULT '',
                    InvoiceIDCode TEXT NOT NULL DEFAULT '',
                    InvoiceIDType TEXT NOT NULL DEFAULT 'HTC',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CompanyName TEXT NOT NULL DEFAULT '',
                    CompanyAddress TEXT NOT NULL DEFAULT '',
                    TaxCode TEXT NOT NULL DEFAULT '',
                    BuyerName TEXT NOT NULL DEFAULT '',
                    BuyerBankAccount TEXT NOT NULL DEFAULT '',
                    PaymentMethod TEXT NOT NULL DEFAULT 'CK',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    SellerName TEXT NOT NULL DEFAULT '',
                    SellerAddress TEXT NOT NULL DEFAULT '',
                    SellerTaxCode TEXT NOT NULL DEFAULT '',
                    VatHTCStatus TEXT NOT NULL DEFAULT 'P',
                    VAT {numCol} NOT NULL DEFAULT 10,
                    CONGTIEN_HANG {numCol} NOT NULL DEFAULT 0,
                    CONGTIEN_THUEGTGT {numCol} NOT NULL DEFAULT 0,
                    CONGTIEN_TT {numCol} NOT NULL DEFAULT 0,
                    SourceInvoiceCode TEXT NOT NULL DEFAULT 'INVOICEROOT',
                    SourceInvoiceName TEXT NOT NULL DEFAULT '',
                    InvoiceAdjType TEXT NOT NULL DEFAULT '',
                    RefNo TEXT NOT NULL DEFAULT '',
                    OS_HDDT_InvoiceCode TEXT NOT NULL DEFAULT '',
                    InvoicePrintNo TEXT NOT NULL DEFAULT '',
                    Adj_DeleteReason TEXT NOT NULL DEFAULT '',
                    BeforeAdj_DeleteRemark TEXT NOT NULL DEFAULT '',
                    AfterAdj_DeleteRemark TEXT NOT NULL DEFAULT '',
                    FlagInvoice TEXT NOT NULL DEFAULT '1',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_HTCInvoiceDetail (
                    Id {idCol},
                    HTCInvoiceCode TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    BrandName TEXT NOT NULL DEFAULT '',
                    CarType TEXT NOT NULL DEFAULT '',
                    ProductionYear TEXT NOT NULL DEFAULT '',
                    ProductionMonth TEXT NOT NULL DEFAULT '',
                    CustomsClearanceDate TEXT NOT NULL DEFAULT '',
                    InvoiceNoFactory TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    Unit TEXT NOT NULL DEFAULT 'Chiếc',
                    Qty INT NOT NULL DEFAULT 1,
                    DonGia {numCol} NOT NULL DEFAULT 0,
                    HTCUnitPrice {numCol} NOT NULL DEFAULT 0,
                    HTCVAT {numCol} NOT NULL DEFAULT 10,
                    ThanhTien {numCol} NOT NULL DEFAULT 0,
                    HTCStatusDetail TEXT NOT NULL DEFAULT 'P',
                    IsDeviceRow INT NOT NULL DEFAULT 0
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_TCGInvoice (
                    TCGInvoiceCode TEXT PRIMARY KEY,
                    TCGInvoiceNo TEXT NOT NULL DEFAULT '',
                    TCGInvoiceDate TEXT NOT NULL DEFAULT '',
                    InvoiceIDCode TEXT NOT NULL DEFAULT '',
                    InvoiceIDType TEXT NOT NULL DEFAULT 'TCG',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    SellerName TEXT NOT NULL DEFAULT '',
                    SellerAddress TEXT NOT NULL DEFAULT '',
                    SellerTaxCode TEXT NOT NULL DEFAULT '',
                    BuyerName TEXT NOT NULL DEFAULT '',
                    BuyerCompany TEXT NOT NULL DEFAULT '',
                    BuyerAddress TEXT NOT NULL DEFAULT '',
                    BuyerBankAccount TEXT NOT NULL DEFAULT '',
                    BuyerTaxCode TEXT NOT NULL DEFAULT '',
                    PaymentMethod TEXT NOT NULL DEFAULT 'CK',
                    VatTCGStatus TEXT NOT NULL DEFAULT 'P',
                    VAT {numCol} NOT NULL DEFAULT 10,
                    CONGTIEN_HANG {numCol} NOT NULL DEFAULT 0,
                    CONGTIEN_THUEGTGT {numCol} NOT NULL DEFAULT 0,
                    CONGTIEN_TT {numCol} NOT NULL DEFAULT 0,
                    SourceInvoiceCode TEXT NOT NULL DEFAULT 'INVOICEROOT',
                    SourceInvoiceName TEXT NOT NULL DEFAULT '',
                    InvoiceAdjType TEXT NOT NULL DEFAULT '',
                    RefNo TEXT NOT NULL DEFAULT '',
                    OS_HDDT_InvoiceCode TEXT NOT NULL DEFAULT '',
                    Root_TCGInvoiceNo TEXT NOT NULL DEFAULT '',
                    Root_OS_HDDT_InvoiceCode TEXT NOT NULL DEFAULT '',
                    Root_TCGInvoiceDate TEXT NOT NULL DEFAULT '',
                    InvoicePrintNo TEXT NOT NULL DEFAULT '',
                    Adj_DeleteReason TEXT NOT NULL DEFAULT '',
                    BeforeAdj_DeleteRemark TEXT NOT NULL DEFAULT '',
                    AfterAdj_DeleteRemark TEXT NOT NULL DEFAULT '',
                    FlagInvoice TEXT NOT NULL DEFAULT '1',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_TCGInvoiceDetail (
                    Id {idCol},
                    TCGInvoiceCode TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    EngineNo TEXT NOT NULL DEFAULT '',
                    BrandName TEXT NOT NULL DEFAULT '',
                    CarType TEXT NOT NULL DEFAULT '',
                    ProductionYear TEXT NOT NULL DEFAULT '',
                    ProductionMonth TEXT NOT NULL DEFAULT '',
                    CustomsClearanceDate TEXT NOT NULL DEFAULT '',
                    InvoiceNoFactory TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    Unit TEXT NOT NULL DEFAULT 'Chiếc',
                    Qty INT NOT NULL DEFAULT 1,
                    DonGia {numCol} NOT NULL DEFAULT 0,
                    TCGUnitPrice {numCol} NOT NULL DEFAULT 0,
                    TCGVAT {numCol} NOT NULL DEFAULT 10,
                    ThanhTien {numCol} NOT NULL DEFAULT 0,
                    TCGStatusDetail TEXT NOT NULL DEFAULT 'P'
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_ImportLog (
                    Id {idCol},
                    InvoiceKind TEXT NOT NULL DEFAULT '',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    FlagInvoice TEXT NOT NULL DEFAULT '1',
                    RowCount INT NOT NULL DEFAULT 0,
                    InvoiceCount INT NOT NULL DEFAULT 0,
                    CreatedCodes TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_DlrCtr_CancelBankMD (
                    CancelBankMDNo TEXT PRIMARY KEY,
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCodeMD TEXT NOT NULL DEFAULT '',
                    BankNameMD TEXT NOT NULL DEFAULT '',
                    CreateDTime TEXT NOT NULL DEFAULT '',
                    CreateBy TEXT NOT NULL DEFAULT '',
                    LUDTime TEXT NOT NULL DEFAULT '',
                    LUBy TEXT NOT NULL DEFAULT '',
                    ApproveDateTime TEXT NOT NULL DEFAULT '',
                    ApproveBy TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    RejectDTime TEXT NOT NULL DEFAULT '',
                    RejectBy TEXT NOT NULL DEFAULT '',
                    CancelBankMDStatus TEXT NOT NULL DEFAULT 'P',
                    RemarkDlr TEXT NOT NULL DEFAULT '',
                    RemarkBank TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_EBank_MBBankBulk (
                    BulkInfo TEXT PRIMARY KEY,
                    CorpIdEbanking TEXT NOT NULL DEFAULT '',
                    UserNameEbanking TEXT NOT NULL DEFAULT '',
                    SessionId TEXT NOT NULL DEFAULT '',
                    TransferType TEXT NOT NULL DEFAULT 'INHOUSE',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCodeSend TEXT NOT NULL DEFAULT '',
                    BankAccountSend TEXT NOT NULL DEFAULT '',
                    PaymentCount INT NOT NULL DEFAULT 0,
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    PmtBankingStatus TEXT NOT NULL DEFAULT '1',
                    EBankUrl TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_EBank_MBBankBulkItem (
                    Id {idCol},
                    BulkInfo TEXT NOT NULL DEFAULT '',
                    LineId TEXT NOT NULL DEFAULT '',
                    PaymentNo TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCodeSend TEXT NOT NULL DEFAULT '',
                    BankCodeSendParent TEXT NOT NULL DEFAULT 'MB.HO',
                    BankAccountSend TEXT NOT NULL DEFAULT '',
                    BankCodeReceive TEXT NOT NULL DEFAULT '',
                    BankAccountReceive TEXT NOT NULL DEFAULT '',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    PaymentStatus TEXT NOT NULL DEFAULT 'P',
                    PmtBakingStatus TEXT NOT NULL DEFAULT '1'
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_EBank_VietinToken (
                    TokenId TEXT PRIMARY KEY,
                    ClientId TEXT NOT NULL DEFAULT 'nc9',
                    RedirectUri TEXT NOT NULL DEFAULT 'http://127.0.0.1/',
                    AuthUrl TEXT NOT NULL DEFAULT '',
                    AuthCode TEXT NOT NULL DEFAULT '',
                    AccessToken TEXT NOT NULL DEFAULT '',
                    ExpiresIn INT NOT NULL DEFAULT 3600,
                    TokenStatus TEXT NOT NULL DEFAULT 'ACTIVE',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    UserCode TEXT NOT NULL DEFAULT '',
                    RefBankCode TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    ExpiresAt TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RQ_BankingTransactions (
                    RQ_BankingTransNo TEXT PRIMARY KEY,
                    BankCode TEXT NOT NULL DEFAULT '',
                    MB_BankName TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    MD_DealerName TEXT NOT NULL DEFAULT '',
                    BizResNumber TEXT NOT NULL DEFAULT '',
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    RefBankCode TEXT NOT NULL DEFAULT '',
                    BankRemark TEXT NOT NULL DEFAULT '',
                    BkTransStatus TEXT NOT NULL DEFAULT 'P',
                    BkTransBankStatus TEXT NOT NULL DEFAULT 'P',
                    TrangThaiBS TEXT NOT NULL DEFAULT '',
                    CancelDate TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    PushBankDate TEXT NOT NULL DEFAULT '',
                    PushBankBy TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_RQ_BankingTransAttachFile (
                    Id {idCol},
                    RQ_BankingTransNo TEXT NOT NULL DEFAULT '',
                    BkTransFileType TEXT NOT NULL DEFAULT '',
                    BkTransFileName TEXT NOT NULL DEFAULT '',
                    BkTransFilePath TEXT NOT NULL DEFAULT '',
                    FileSizeKB {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                @"CREATE TABLE IF NOT EXISTS Fin_Mst_InvoiceID (
                    InvoiceIDCode TEXT NOT NULL,
                    InvoiceIDType TEXT NOT NULL,
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    FlagActive TEXT NOT NULL DEFAULT '1',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT '',
                    PRIMARY KEY (InvoiceIDCode, InvoiceIDType)
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_CT_DealerContract (
                    DlrCtrNo TEXT PRIMARY KEY,
                    DealerCode TEXT NOT NULL DEFAULT '',
                    CreateDTime TEXT NOT NULL DEFAULT '',
                    CreateBy TEXT NOT NULL DEFAULT '',
                    ContractDate TEXT NOT NULL DEFAULT '',
                    DlrApprDTime TEXT NOT NULL DEFAULT '',
                    DlrApprBy TEXT NOT NULL DEFAULT '',
                    HTCAppr1DTime TEXT NOT NULL DEFAULT '',
                    HTCAppr1By TEXT NOT NULL DEFAULT '',
                    HTCAppr2DTime TEXT NOT NULL DEFAULT '',
                    HTCAppr2By TEXT NOT NULL DEFAULT '',
                    RejectDTime TEXT NOT NULL DEFAULT '',
                    RejectBy TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    CancelBy TEXT NOT NULL DEFAULT '',
                    DlrSignStatus TEXT NOT NULL DEFAULT 'A',
                    HTCSignStatus TEXT NOT NULL DEFAULT 'A2',
                    DlrCtrStatus TEXT NOT NULL DEFAULT 'S',
                    FlagDlrCtrAdjust TEXT NOT NULL DEFAULT '0',
                    BankCodeMD TEXT NOT NULL DEFAULT '',
                    DlrCtrNoParent TEXT NOT NULL DEFAULT '',
                    CancelMinutesNo TEXT NOT NULL DEFAULT '',
                    DCPType TEXT NOT NULL DEFAULT 'BL',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    FilePath TEXT NOT NULL DEFAULT '',
                    FileName TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    IsWarehouse INT NOT NULL DEFAULT 0,
                    LUDTime TEXT NOT NULL DEFAULT '',
                    LUBy TEXT NOT NULL DEFAULT '',
                    DepositPercent {pctCol} NOT NULL DEFAULT 0,
                    GuaranteePercent {pctCol} NOT NULL DEFAULT 0,
                    GuaranteeDays INT NOT NULL DEFAULT 0,
                    pmt_PMTermNo TEXT NOT NULL DEFAULT '',
                    UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_CT_DealerContractDetail (
                    Id {idCol},
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    OSO_SO_Code TEXT NOT NULL DEFAULT '',
                    OSO_SOTYPE TEXT NOT NULL DEFAULT '',
                    OSOD_APPROVEDDATE TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    MCM_ModelName TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    MCS_SpecDescription TEXT NOT NULL DEFAULT '',
                    ColorCode TEXT NOT NULL DEFAULT '',
                    Color_Ext_Name_Vn TEXT NOT NULL DEFAULT '',
                    Color_Int_Name_Vn TEXT NOT NULL DEFAULT '',
                    Color_Ext_Name TEXT NOT NULL DEFAULT '',
                    Color_Int_Name TEXT NOT NULL DEFAULT '',
                    COLOR_INT_EXT_VN TEXT NOT NULL DEFAULT '',
                    COLOR_INT_EXT_EN TEXT NOT NULL DEFAULT '',
                    UnitPrice {numCol} NOT NULL DEFAULT 0,
                    MCS_AssemblyStatus TEXT NOT NULL DEFAULT 'CKD',
                    MCI_NumberOfSeats TEXT NOT NULL DEFAULT '5',
                    OriginNo TEXT NOT NULL DEFAULT '',
                    ProductionYear TEXT NOT NULL DEFAULT '',
                    DlrCtrStatusDtl TEXT NOT NULL DEFAULT 'S',
                    Remark TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_DMS40_CT_DealerContractAttachFile (
                    Id {idCol},
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    FileIndex INT NOT NULL DEFAULT 0,
                    FileName TEXT NOT NULL DEFAULT '',
                    FilePath TEXT NOT NULL DEFAULT '',
                    FileSizeBytes BIGINT NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_Guarantee (
                    GuaranteeNo TEXT PRIMARY KEY,
                    CreatedDate TEXT NOT NULL DEFAULT '',
                    CreatedBy TEXT NOT NULL DEFAULT '',
                    DealerCode TEXT NOT NULL DEFAULT '',
                    BankCode TEXT NOT NULL DEFAULT '',
                    BankName TEXT NOT NULL DEFAULT '',
                    BankGuaranteeNo TEXT NOT NULL DEFAULT '',
                    DateOpen TEXT NOT NULL DEFAULT '',
                    DateExpired TEXT NOT NULL DEFAULT '',
                    DateEnd TEXT NOT NULL DEFAULT '',
                    DateEnd_Discount TEXT NOT NULL DEFAULT '',
                    Term INT NOT NULL DEFAULT 30,
                    TermActual INT NOT NULL DEFAULT 30,
                    TermWarning INT NOT NULL DEFAULT 0,
                    NumberOfGuaranteeExt INT NOT NULL DEFAULT 0,
                    PMGBankCode TEXT NOT NULL DEFAULT '',
                    GuaranteeStatus TEXT NOT NULL DEFAULT 'P',
                    DiscountPmtValue {numCol} NOT NULL DEFAULT 0,
                    DiscountPmtDate TEXT NOT NULL DEFAULT '',
                    TotalAmount {numCol} NOT NULL DEFAULT 0,
                    ApprovedDate TEXT NOT NULL DEFAULT '',
                    ApprovedBy TEXT NOT NULL DEFAULT '',
                    Remark TEXT NOT NULL DEFAULT '',
                    BankCodeMonitor TEXT NOT NULL DEFAULT '',
                    GuaranteeType TEXT NOT NULL DEFAULT 'BL',
                    RemarkReject TEXT NOT NULL DEFAULT '',
                    DateRecieveGrtRoot TEXT NOT NULL DEFAULT '',
                    Fee {numCol} NOT NULL DEFAULT 0,
                    TypeFee TEXT NOT NULL DEFAULT 'PERCENT',
                    NumberOfDaysDeferredPayment INT NOT NULL DEFAULT 0,
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    ActRecordNo TEXT NOT NULL DEFAULT '',
                    FlagUpdateGrtFile TEXT NOT NULL DEFAULT '',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_GuaranteeDetail (
                    Id {idCol},
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    CarID TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    ModelCode TEXT NOT NULL DEFAULT '',
                    ColorCode TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    SO_Code TEXT NOT NULL DEFAULT '',
                    DateStart TEXT NOT NULL DEFAULT '',
                    DateEnd TEXT NOT NULL DEFAULT '',
                    DateWarning TEXT NOT NULL DEFAULT '',
                    DateExpired TEXT NOT NULL DEFAULT '',
                    GrtValue {numCol} NOT NULL DEFAULT 0,
                    GrtValueOrg {numCol} NOT NULL DEFAULT 0,
                    UnitPriceActual {numCol} NOT NULL DEFAULT 0,
                    GrtPercent {pctCol} NOT NULL DEFAULT 0,
                    DiscountValue {numCol} NOT NULL DEFAULT 0,
                    DiscountPercent {pctCol} NOT NULL DEFAULT 0,
                    GrtDetailStatus TEXT NOT NULL DEFAULT 'P',
                    FlagGrtExt TEXT NOT NULL DEFAULT '0',
                    DlrCtrNo TEXT NOT NULL DEFAULT '',
                    FlagDealerContractDMS40 TEXT NOT NULL DEFAULT '0',
                    DealerContractNoUser TEXT NOT NULL DEFAULT '',
                    TransportMinutesNo TEXT NOT NULL DEFAULT '',
                    TransportMinutesDate TEXT NOT NULL DEFAULT '',
                    VHHTCInvoiceDate TEXT NOT NULL DEFAULT '',
                    FlagDtlDiscount TEXT NOT NULL DEFAULT '0',
                    NumberOfDaysDeferredPayment INT NOT NULL DEFAULT 0,
                    RemarkCancel TEXT NOT NULL DEFAULT '',
                    CancelDTime TEXT NOT NULL DEFAULT '',
                    FlagisHTC TEXT NOT NULL DEFAULT '1',
                    PMPDAmount_Sum {numCol} NOT NULL DEFAULT 0,
                    PMPDAmount_SumForGuarantee {numCol} NOT NULL DEFAULT 0,
                    PMPDDiscount_Sum {numCol} NOT NULL DEFAULT 0,
                    PMPDGuaranteeRemain {numCol} NOT NULL DEFAULT 0,
                    PMGDFlagWarning TEXT NOT NULL DEFAULT '0',
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_Pmt_GuaranteeAttachFile (
                    Id {idCol},
                    GuaranteeNo TEXT NOT NULL DEFAULT '',
                    GrtFileName TEXT NOT NULL DEFAULT '',
                    GrtFilePath TEXT NOT NULL DEFAULT '',
                    FileSizeBytes BIGINT NOT NULL DEFAULT 0,
                    LogLUDateTime TEXT NOT NULL DEFAULT '',
                    LogLUBy TEXT NOT NULL DEFAULT ''
                )",
                $@"CREATE TABLE IF NOT EXISTS Fin_VAT_HTCInvoiceDeviceDetail (
                    Id {idCol},
                    HTCInvoiceCode TEXT NOT NULL DEFAULT '',
                    VIN TEXT NOT NULL DEFAULT '',
                    SpecCode TEXT NOT NULL DEFAULT '',
                    SpecDescription TEXT NOT NULL DEFAULT '',
                    ActualSpec TEXT NOT NULL DEFAULT '',
                    ActualSpecDescription TEXT NOT NULL DEFAULT '',
                    DeviceTypeCode TEXT NOT NULL DEFAULT '',
                    DeviceCode TEXT NOT NULL DEFAULT '',
                    DeviceName TEXT NOT NULL DEFAULT '',
                    DeviceTypeName TEXT NOT NULL DEFAULT '',
                    EffectiveDate TEXT NOT NULL DEFAULT '',
                    VAT {numCol} NOT NULL DEFAULT 10,
                    Price {numCol} NOT NULL DEFAULT 0,
                    VATTotal {numCol} NOT NULL DEFAULT 0,
                    PriceVAT {numCol} NOT NULL DEFAULT 0
                )"
            };

            foreach (var ddl in ddls)
                await ExecAsync(conn, ddl);

            // Idempotent ALTER bổ sung đủ cột canonical 2010.HTC cho cả SQLite + Postgres (AUDIT FIX QUEUE W1)
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "BankCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "BankName", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "Root_HTCInvoiceNo", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "Root_OS_HDDT_InvoiceCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "Root_HTCInvoiceDate", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "Root_InvoiceIDCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoice", "FlagChange", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "ModelCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "ActualSpec", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "InvoiceFactorySearch", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "UnitPriceNew", $"{numCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "ChenhLech", $"{numCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "ApprovedDate", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "ApprovedBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "LogLUDateTime", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "LogLUBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "TIENTHUEGTGT", $"{numCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "TCGInvoiceCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDetail", "OS_HDDT_InvoiceCode", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoice", "ProductionYear", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoice", "Root_InvoiceIDCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoice", "FlagChange", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "ActualSpec", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "InvoiceFactorySearch", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "ApprovedDate", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "ApprovedBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "LogLUDateTime", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "LogLUBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_TCGInvoiceDetail", "TIENTHUEGTGT", $"{numCol} NOT NULL DEFAULT 0");

            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "LUDTime", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "LUBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "DepositPercent", $"{pctCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "GuaranteePercent", $"{pctCol} NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "GuaranteeDays", "INT NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "pmt_PMTermNo", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_CT_DealerContract", "UnitPriceActual", $"{numCol} NOT NULL DEFAULT 0");

            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_Guarantee", "TermWarning", "INT NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_Guarantee", "NumberOfGuaranteeExt", "INT NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_Guarantee", "PMGBankCode", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDeviceDetail", "DeviceCode", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDeviceDetail", "DeviceTypeName", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_VAT_HTCInvoiceDeviceDetail", "EffectiveDate", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_DlrCtr_CancelBankMD", "FinishDTime", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_DMS40_DlrCtr_CancelBankMD", "FinishBy", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "ApprovedDate", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "ApprovedBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "FinishDate", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "FinishBy", "TEXT NOT NULL DEFAULT ''");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "FlagPushCreBank", "TEXT NOT NULL DEFAULT '0'");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransactions", "LoanType", "TEXT NOT NULL DEFAULT ''");

            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransAttachFile", "FileIndex", "INT NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransAttachFile", "FlagPush", "TEXT NOT NULL DEFAULT '0'");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransAttachFile", "FlagDlrCtr", "TEXT NOT NULL DEFAULT '0'");
            await EnsureColumnAsync(conn, isPg, "Fin_RQ_BankingTransAttachFile", "FlagDeleted", "TEXT NOT NULL DEFAULT '0'");

            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GuaranteeAttachFile", "FileIndex", "INT NOT NULL DEFAULT 0");
            await EnsureColumnAsync(conn, isPg, "Fin_Pmt_GuaranteeAttachFile", "GrtFileRemark", "TEXT NOT NULL DEFAULT ''");

            await FinanceModuleWave4Endpoints.EnsureWave4SchemaAsync(conn, isPg);

            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    internal static async Task EnsureColumnAsync(DbConnection conn, bool isPg, string table, string column, string colDef)
    {
        if (isPg)
        {
            var exists = await QuerySingleAsync(conn,
                "SELECT 1 AS X FROM information_schema.columns WHERE LOWER(table_name) = LOWER(@t) AND LOWER(column_name) = LOWER(@c)",
                ("@t", table), ("@c", column));
            if (exists is null)
                await ExecAsync(conn, $"ALTER TABLE {table} ADD COLUMN {column} {colDef}");
            return;
        }
        var cols = await QueryRowsAsync(conn, $"PRAGMA table_info({table})", new List<(string, object?)>());
        if (!cols.Any(r => string.Equals(S(r, "name"), column, StringComparison.OrdinalIgnoreCase)))
            await ExecAsync(conn, $"ALTER TABLE {table} ADD COLUMN {column} {colDef}");
    }

    internal static (bool CanDuoiOk, string CanDuoiMsg, bool CanTrenOk, string CanTrenMsg) CheckInvoiceDateBounds(
        List<Dictionary<string, object?>> peers, string noCol, string dateCol, long curInvNum, DateTime curInvDt)
    {
        long? maxLowerNo = null;
        DateTime? maxLowerDt = null;
        long? minUpperNo = null;
        DateTime? minUpperDt = null;

        foreach (var p in peers)
        {
            if (!long.TryParse(S(p, noCol).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var peerNo))
                continue;
            if (!DateTime.TryParse(S(p, dateCol).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var peerDt))
                continue;

            if (peerNo < curInvNum && (!maxLowerNo.HasValue || peerNo > maxLowerNo.Value))
            {
                maxLowerNo = peerNo;
                maxLowerDt = peerDt;
            }
            else if (peerNo > curInvNum && (!minUpperNo.HasValue || peerNo < minUpperNo.Value))
            {
                minUpperNo = peerNo;
                minUpperDt = peerDt;
            }
        }

        if (maxLowerDt.HasValue && curInvDt.Date < maxLowerDt.Value.Date)
            return (false, $"Ngày hóa đơn ({curInvDt:yyyy-MM-dd}) không được nhỏ hơn ngày của số hóa đơn liền trước ({maxLowerNo:D7}: {maxLowerDt:yyyy-MM-dd}).", true, "");
        if (minUpperDt.HasValue && curInvDt.Date > minUpperDt.Value.Date)
            return (true, "", false, $"Ngày hóa đơn ({curInvDt:yyyy-MM-dd}) không được lớn hơn ngày của số hóa đơn liền sau ({minUpperNo:D7}: {minUpperDt:yyyy-MM-dd}).");
        return (true, "", true, "");
    }

    internal static async Task<DbConnection> OpenConnAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();
        return conn;
    }

    internal static async Task<int> ExecAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task<int> ExecTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return await cmd.ExecuteNonQueryAsync();
    }

    internal static string LikePattern(string input)
        => "%" + input.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    private static void RedactVietinRow(Dictionary<string, object?> row)
    {
        if (row.ContainsKey("AccessToken") && !string.IsNullOrEmpty(S(row, "AccessToken")))
            row["AccessToken"] = "***REDACTED***";
        if (row.ContainsKey("AuthCode") && !string.IsNullOrEmpty(S(row, "AuthCode")))
            row["AuthCode"] = "***REDACTED***";
    }

    internal static async Task<List<Dictionary<string, object?>>> QueryRowsAsync(DbConnection conn, string sql, List<(string Name, object? Value)> prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        var list = new List<Dictionary<string, object?>>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rd.FieldCount; i++)
                row[rd.GetName(i)] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    internal static async Task<Dictionary<string, object?>?> QuerySingleAsync(DbConnection conn, string sql, params (string Name, object? Value)[] prms)
    {
        var list = await QueryRowsAsync(conn, sql, prms.ToList());
        return list.Count > 0 ? list[0] : null;
    }

    internal static async Task<List<Dictionary<string, object?>>> QueryRowsTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in prms)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = val ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        var list = new List<Dictionary<string, object?>>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < rd.FieldCount; i++)
                row[rd.GetName(i)] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    internal static async Task<Dictionary<string, object?>?> QuerySingleTxAsync(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] prms)
    {
        var list = await QueryRowsTxAsync(conn, tx, sql, prms);
        return list.Count > 0 ? list[0] : null;
    }

    internal static string S(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";

    internal static decimal D(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null && decimal.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m;

    internal static string GetUser(ClaimsPrincipal user)
        => user.FindFirstValue("sub") ?? user.Identity?.Name ?? "system";

    internal static string NowStr() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    internal static IResult Err(int status, string errorCode, string message)
        => Results.Json(new { errorCode, error = message }, statusCode: status);

    internal static async Task<(string? DealerCode, string? BankCode)> ResolveUserOrgClaimsAsync(DbConnection conn, ClaimsPrincipal user)
    {
        var dc = user.FindFirstValue("dealer_code") ?? user.FindFirstValue("DealerCode");
        var bc = user.FindFirstValue("bank_code") ?? user.FindFirstValue("BankCode");
        dc = string.IsNullOrWhiteSpace(dc) ? null : dc.Trim();
        bc = string.IsNullOrWhiteSpace(bc) ? null : bc.Trim();

        if (dc is null || bc is null)
        {
            var sub = (user.FindFirstValue("sub") ?? user.Identity?.Name ?? "").Trim();
            if (!string.IsNullOrEmpty(sub))
            {
                var isPg = conn.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
                var sql = isPg
                    ? "SELECT \"DealerCode\", \"BankCode\" FROM \"SysUsers\" WHERE UPPER(\"UserCode\") = @u AND \"FlagActive\" = '1' LIMIT 1"
                    : "SELECT DealerCode, BankCode FROM SysUsers WHERE UPPER(UserCode) = @u AND FlagActive = '1' LIMIT 1";
                var u = await QuerySingleAsync(conn, sql, ("@u", sub.ToUpperInvariant()));
                if (u is not null)
                {
                    if (dc is null && !string.IsNullOrWhiteSpace(S(u, "DealerCode"))) dc = S(u, "DealerCode").Trim();
                    if (bc is null && !string.IsNullOrWhiteSpace(S(u, "BankCode"))) bc = S(u, "BankCode").Trim();
                }
            }
        }
        return (dc, bc);
    }

    internal static async Task<string?> ResolveDealerScopeAsync(AppDbContext db, ClaimsPrincipal user, string? requestedDealerCode)
        => await ResolveDealerScopeAsync(await OpenConnAsync(db), user, requestedDealerCode);

    internal static async Task<string?> ResolveBankScopeAsync(AppDbContext db, ClaimsPrincipal user, string? requestedBankCode)
        => await ResolveBankScopeAsync(await OpenConnAsync(db), user, requestedBankCode);

    internal static async Task<IResult?> CheckHTCDirectAsync(AppDbContext db, ClaimsPrincipal user)
        => await CheckHTCDirectAsync(await OpenConnAsync(db), user);

    internal static async Task<IResult?> CheckDealerAccessAsync(AppDbContext db, ClaimsPrincipal user, string recordDealerCode)
        => await CheckDealerAccessAsync(await OpenConnAsync(db), user, recordDealerCode);

    internal static bool IsHtcDirectUser(ClaimsPrincipal user, string? resolvedDealer, string? resolvedBank)
    {
        var flagDirect = user.FindFirstValue("flag_direct") ?? user.FindFirstValue("FlagDirect");
        if (string.Equals(flagDirect?.Trim(), "0", StringComparison.Ordinal)) return false;

        if (!string.IsNullOrWhiteSpace(resolvedDealer) && !string.Equals(resolvedDealer, "HTC", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(resolvedBank) &&
            !string.Equals(resolvedBank, "HTC", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(resolvedBank, "ALL", StringComparison.OrdinalIgnoreCase))
            return false;

        var roles = user.FindAll("role").Concat(user.FindAll(ClaimTypes.Role))
            .Select(c => c.Value.Trim().ToLowerInvariant()).ToList();
        if ((roles.Contains("dealer") || roles.Contains("bank")) && !roles.Contains("admin") && !roles.Contains("htc"))
            return false;

        return true;
    }

    internal static async Task<string?> ResolveDealerScopeAsync(DbConnection conn, ClaimsPrincipal user, string? requestedDealerCode)
    {
        var (dc, bc) = await ResolveUserOrgClaimsAsync(conn, user);
        if (!IsHtcDirectUser(user, dc, bc))
        {
            var roles = user.FindAll("role").Concat(user.FindAll(ClaimTypes.Role))
                .Select(c => c.Value.Trim().ToLowerInvariant()).ToList();
            if (roles.Contains("bank") && !roles.Contains("dealer"))
                return string.IsNullOrWhiteSpace(requestedDealerCode) ? null : requestedDealerCode.Trim();

            return !string.IsNullOrWhiteSpace(dc) ? dc : "__NO_DEALER_CLAIM__";
        }
        return string.IsNullOrWhiteSpace(requestedDealerCode) ? null : requestedDealerCode.Trim();
    }

    internal static async Task<string?> ResolveBankScopeAsync(DbConnection conn, ClaimsPrincipal user, string? requestedBankCode)
    {
        var (_, bc) = await ResolveUserOrgClaimsAsync(conn, user);
        var roles = user.FindAll("role").Concat(user.FindAll(ClaimTypes.Role))
            .Select(c => c.Value.Trim().ToLowerInvariant()).ToList();

        if (roles.Contains("bank") && !roles.Contains("admin") && !roles.Contains("htc"))
            return !string.IsNullOrWhiteSpace(bc) ? bc : "__NO_BANK_CLAIM__";

        if (!string.IsNullOrWhiteSpace(bc) &&
            !string.Equals(bc, "HTC", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(bc, "ALL", StringComparison.OrdinalIgnoreCase))
            return bc;

        return string.IsNullOrWhiteSpace(requestedBankCode) ? null : requestedBankCode.Trim();
    }

    internal static async Task<IResult?> CheckHTCDirectAsync(DbConnection conn, ClaimsPrincipal user)
    {
        var (dc, bc) = await ResolveUserOrgClaimsAsync(conn, user);
        if (!IsHtcDirectUser(user, dc, bc))
        {
            return Err(403, "ErrHTC.CommonAppData_MstDealerInvalidFlagDirect",
                "Chỉ tài khoản trực thuộc HTC (FlagDirect = '1') mới được phép thực hiện thao tác này.");
        }
        return null;
    }

    internal static async Task<IResult?> CheckDealerAccessAsync(DbConnection conn, ClaimsPrincipal user, string recordDealerCode)
    {
        var (dc, bc) = await ResolveUserOrgClaimsAsync(conn, user);
        if (IsHtcDirectUser(user, dc, bc)) return null;
        if (string.IsNullOrWhiteSpace(dc) ||
            !string.Equals(dc, (recordDealerCode ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Err(403, "ErrHTC.CommonAppData_MstDealerCannotAccess",
                $"Tài khoản đại lý không có quyền truy cập dữ liệu của đại lý '{recordDealerCode}'.");
        }
        return null;
    }
}

// =========================================================================
// DTOs cho 10 màn Finance Wave 1
// =========================================================================
public record FinBankGpsDealerDto(
    string? VIN, string? GPSDvNo, string? DealerCode, string? StorageCodeCurrent,
    string? ModelCode, string? SpecDescription, string? BankCode, string? BankCodeMonitor,
    string? GuaranteeNo, string? GuaranteeDetailStatus, string? DeliveryOrderNo,
    string? DeliveryEndDate_Dealer, string? DeliveryDate_EndCustomer,
    decimal? Latitude, decimal? Longitude, string? GpsStatus, string? LastSignalTime);

public record FinBankGpsTransitDto(
    string? VIN, string? GPSDvNo, string? DealerCode, string? StorageCodeCurrent,
    string? ModelCode, string? SpecDescription, string? DeliveryOrderNo,
    string? ApprovedDate1, string? ApprovedDate2, string? DeliveryOutDate,
    string? DeliveryExpectedDate, string? DeliveryEndDate_Dealer, string? TransporterName,
    string? BankCode, string? BankCodeMonitor,
    decimal? CurrentLat, decimal? CurrentLng, decimal? SpeedKmh, string? RouteStatus);

public record FinHtcInvoiceDetailDto(
    string? VIN, string? EngineNo, string? BrandName, string? CarType,
    string? ProductionYear, string? ProductionMonth, string? CustomsClearanceDate,
    string? InvoiceNoFactory, string? SpecCode, decimal? DonGia, decimal? HTCUnitPrice,
    decimal? HTCVAT, int? IsDeviceRow, string? ModelCode = null);

public record FinHtcInvoiceCreateDto(
    string? HTCInvoiceCode, string? HTCInvoiceNo, string? HTCInvoiceDate, string? InvoiceIDCode,
    string? DealerCode, string? CompanyName, string? CompanyAddress, string? TaxCode,
    string? BuyerName, string? BuyerBankAccount, string? PaymentMethod, string? FlagisHTC,
    decimal? VAT, string? SourceInvoiceCode, string? SourceInvoiceName, string? InvoiceAdjType,
    string? RefNo, string? OS_HDDT_InvoiceCode, string? InvoicePrintNo, string? FlagInvoice,
    List<FinHtcInvoiceDetailDto>? Details, List<FinHtcInvoiceDeviceDto>? DeviceDetails = null);

public record FinHtcInvoiceUpdateDto(
    string? HTCInvoiceNo, string? HTCInvoiceDate, string? InvoiceIDCode,
    string? BuyerName, string? BuyerBankAccount, string? PaymentMethod);

public record FinInvoiceApproveDto(string? FlagUnapprove);

public record FinTcgInvoiceDetailDto(
    string? VIN, string? EngineNo, string? BrandName, string? CarType,
    string? ProductionYear, string? ProductionMonth, string? CustomsClearanceDate,
    string? InvoiceNoFactory, string? SpecCode, decimal? DonGia, decimal? TCGUnitPrice, decimal? TCGVAT,
    string? ModelCode = null);

public record FinTcgInvoiceCreateDto(
    string? TCGInvoiceCode, string? TCGInvoiceNo, string? TCGInvoiceDate, string? InvoiceIDCode,
    string? FlagisHTC, string? BuyerName, string? BuyerBankAccount, string? PaymentMethod,
    decimal? VAT, string? SourceInvoiceCode, string? SourceInvoiceName, string? InvoiceAdjType,
    string? RefNo, string? OS_HDDT_InvoiceCode, string? Root_TCGInvoiceNo,
    string? Root_OS_HDDT_InvoiceCode, string? Root_TCGInvoiceDate, string? InvoicePrintNo,
    string? FlagInvoice, string? DealerCode, List<FinTcgInvoiceDetailDto>? Details);

public record FinTcgInvoiceUpdateDto(
    string? TCGInvoiceNo, string? TCGInvoiceDate, string? InvoiceIDCode,
    string? BuyerName, string? BuyerBankAccount,
    string? Adj_DeleteReason, string? BeforeAdj_DeleteRemark, string? AfterAdj_DeleteRemark, string? InvoicePrintNo);

public record FinCancelBankMdSaveDto(
    string? FlagIsDelete, string? CancelBankMDNo, string? DlrCtrNo,
    string? DealerCode, string? BankCodeMD, string? BankNameMD, string? RemarkDlr);

public record FinCancelBankMdActionDto(string? RemarkBank, string? RemarkDlr = null);

public record FinMbBankPaymentLineDto(
    string? PaymentNo, string? DealerCode, string? BankCodeSend, string? BankCodeSendParent,
    string? BankAccountSend, string? BankCodeReceive, string? BankAccountReceive,
    decimal? TotalAmount, string? PaymentStatus);

public record FinMbBankBulkPaymentDto(
    string? CorpIdEbanking, string? UserNameEbanking, string? PasswordEbanking,
    string? SessionId, string? TransferType, string? EBankUrl,
    List<FinMbBankPaymentLineDto>? Payments);

public record FinVietinExchangeDto(
    string? ClientId, string? RedirectUri, string? AuthCode, string? AccessToken,
    int? ExpiresIn, string? DealerCode, string? RefBankCode, string? Remark);

public record FinVietinPatchDto(string? TokenStatus, string? RefBankCode, string? Remark);

public record FinImportHtcRowDto(
    string? VIN, string? DealerCode, string? HTCInvoiceNo, string? HTCInvoiceDate,
    string? ActualSpec, string? OS_HDDT_InvoiceCode, string? SourceInvoiceCode,
    string? InvoiceIDCode, string? RefNo, decimal? DonGia, decimal? VAT);

public record FinImportHtcInvoiceDto(
    string? FlagisHTC, string? FlagInvoice, List<FinImportHtcRowDto>? Rows);

public record FinImportTcgRowDto(
    string? VIN, string? DealerCode, string? TCGInvoiceNo, string? TCGInvoiceDate,
    string? ActualSpec, string? OS_HDDT_InvoiceCode, string? SourceInvoiceCode,
    string? InvoiceIDCode, string? RefNo, decimal? DonGia, decimal? VAT);

public record FinImportTcgInvoiceDto(
    string? FlagisHTC, string? FlagInvoice, List<FinImportTcgRowDto>? Rows);

public record FinRqAttachFileDto(
    string? BkTransFileType, string? BkTransFileName, string? BkTransFilePath, decimal? FileSizeKB);

public record FinRqBankingTransSaveDto(
    string? FlagIsDelete, string? RQ_BankingTransNo, string? BankCode, string? MB_BankName,
    string? DealerCode, string? MD_DealerName, string? BizResNumber, string? Remark,
    List<FinRqAttachFileDto>? AttachFiles);

public record FinRqBankCallbackDto(
    string? BkTransStatus, string? BkTransBankStatus, string? RefBankCode,
    string? BankRemark, string? TrangThaiBS);
