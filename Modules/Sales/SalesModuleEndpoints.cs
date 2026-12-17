global using MiniHTC.Modules.Sales;

using System.Data;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleEndpoints
{
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static readonly HashSet<string> EnsuredConnections = new(StringComparer.Ordinal);

    public static WebApplication MapSalesModuleEndpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmBCSupportDealerSales — Báo cáo hỗ trợ sửa giao dịch bán lẻ
        //    (DLS_Deal_Upd, Dls_DealDetail_Upd, Dls_DealAttachFile_Upd, DLS_DealerCustomer_Upd)
        // =========================================================================
        app.MapGet("/api/sales/bc-support-dealer-sales", async (
            AppDbContext db, ITenantContext t,
            int? supportType, DateTime? dateFrom, DateTime? dateTo,
            string? dealNo, string? customerCode, bool? dataWH) =>
        {
            var st = supportType ?? 0;
            if (st < 0 || st > 7)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SupportDealHistory", message = "Loại hỗ trợ phải từ 0 đến 7." });

            await EnsureSalesTablesAsync(db);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var dFrom = dateFrom?.Date;
            var dTo = dateTo?.Date.AddDays(1).AddTicks(-1);
            var dealFilter = string.IsNullOrWhiteSpace(dealNo) ? null : dealNo.Trim().ToUpperInvariant();
            var ctmFilter = string.IsNullOrWhiteSpace(customerCode) ? null : customerCode.Trim().ToUpperInvariant();

            var rows = new List<Dictionary<string, object?>>();

            if (st == 7)
            {
                // Sửa thông tin khách hàng: đọc SalesDealerCustomerUpds + DealerCustomerUpdLogs
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = $@"SELECT {Q(pg, "CustomerCode")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")},
                        {Q(pg, "FullName")},{Q(pg, "FullNameOLD")},{Q(pg, "FullNameEN")},{Q(pg, "FullNameENOLD")},
                        {Q(pg, "Address")},{Q(pg, "AddressOLD")},{Q(pg, "Gender")},{Q(pg, "GenderOLD")},
                        {Q(pg, "PhoneNo")},{Q(pg, "PhoneNoOLD")},{Q(pg, "TaxCode")},{Q(pg, "TaxCodeOLD")},
                        {Q(pg, "ProvinceCode")},{Q(pg, "ProvinceCodeOLD")},{Q(pg, "CustomerBaseCode")},{Q(pg, "CustomerBaseCodeOLD")},
                        {Q(pg, "DateOfBirth")},{Q(pg, "DateOfBirthOLD")},{Q(pg, "Email")},{Q(pg, "EmailOLD")},
                        {Q(pg, "IDCardType")},{Q(pg, "IDCardTypeOLD")},{Q(pg, "IDCardNo")},{Q(pg, "IDCardNoOLD")},
                        {Q(pg, "DistrictCode")},{Q(pg, "DistrictCodeOLD")},{Q(pg, "RepresentName")},{Q(pg, "RepresentNameOLD")},
                        {Q(pg, "Position")},{Q(pg, "PositionOLD")},{Q(pg, "CusAccountBank")},{Q(pg, "CusAccountBankOLD")}
                        FROM {Q(pg, "SalesDealerCustomerUpds")} WHERE {Q(pg, "OrgId")} = @org ORDER BY {Q(pg, "Id")} DESC";
                    AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                    using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        var cc = rdr.GetString(0);
                        var dt = ParseDt(rdr.GetValue(1));
                        if (dFrom != null && dt < dFrom) continue;
                        if (dTo != null && dt > dTo) continue;
                        if (ctmFilter != null && !cc.ToUpperInvariant().Contains(ctmFilter)) continue;
                        string? S(int i) => rdr.IsDBNull(i) ? null : rdr.GetString(i);
                        rows.Add(new Dictionary<string, object?>
                        {
                            ["CustomerCode"] = cc,
                            ["UpdDTime"] = dt,
                            ["UpdBy"] = S(2) ?? "",
                            ["FullName"] = S(3), ["FullNameOLD"] = S(4),
                            ["FullNameEN"] = S(5), ["FullNameENOLD"] = S(6),
                            ["Address"] = S(7), ["AddressOLD"] = S(8),
                            ["Gender"] = S(9), ["GenderOLD"] = S(10),
                            ["PhoneNo"] = S(11), ["PhoneNoOLD"] = S(12),
                            ["TaxCode"] = S(13), ["TaxCodeOLD"] = S(14),
                            ["ProvinceCode"] = S(15), ["ProvinceCodeOLD"] = S(16),
                            ["CustomerBaseCode"] = S(17), ["CustomerBaseCodeOLD"] = S(18),
                            ["DateOfBirth"] = S(19), ["DateOfBirthOLD"] = S(20),
                            ["Email"] = S(21), ["EmailOLD"] = S(22),
                            ["IDCardType"] = S(23), ["IDCardTypeOLD"] = S(24),
                            ["IDCardNo"] = S(25), ["IDCardNoOLD"] = S(26),
                            ["DistrictCode"] = S(27), ["DistrictCodeOLD"] = S(28),
                            ["RepresentName"] = S(29), ["RepresentNameOLD"] = S(30),
                            ["Position"] = S(31), ["PositionOLD"] = S(32),
                            ["CusAccountBank"] = S(33), ["CusAccountBankOLD"] = S(34)
                        });
                    }
                }

                var logs = await db.DealerCustomerUpdLogs
                    .Where(x => x.OrgId == t.OrgId)
                    .OrderBy(x => x.LoggedAt).ThenBy(x => x.Id)
                    .Take(500)
                    .AsNoTracking().ToListAsync();
                var prevByCust = new Dictionary<string, DealerCustomerUpdLog>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in logs)
                {
                    prevByCust.TryGetValue(l.CustomerCode, out var prev);
                    prevByCust[l.CustomerCode] = l;
                    if (dFrom != null && l.LoggedAt < dFrom) continue;
                    if (dTo != null && l.LoggedAt > dTo) continue;
                    if (ctmFilter != null && !l.CustomerCode.ToUpperInvariant().Contains(ctmFilter)) continue;
                    rows.Add(new Dictionary<string, object?>
                    {
                        ["CustomerCode"] = l.CustomerCode,
                        ["UpdDTime"] = l.LoggedAt,
                        ["UpdBy"] = l.LoggedBy ?? "",
                        ["FullName"] = l.FullName,
                        ["FullNameOLD"] = prev?.FullName,
                        ["FullNameEN"] = l.FullNameEN,
                        ["FullNameENOLD"] = prev?.FullNameEN,
                        ["Address"] = l.Address,
                        ["AddressOLD"] = prev?.Address,
                        ["Gender"] = l.Gender,
                        ["GenderOLD"] = prev?.Gender,
                        ["PhoneNo"] = l.PhoneNo,
                        ["PhoneNoOLD"] = prev?.PhoneNo,
                        ["TaxCode"] = l.TaxCode,
                        ["TaxCodeOLD"] = prev?.TaxCode,
                        ["ProvinceCode"] = l.ProvinceCode,
                        ["ProvinceCodeOLD"] = prev?.ProvinceCode,
                        ["CustomerBaseCode"] = l.CusBaseCode,
                        ["CustomerBaseCodeOLD"] = prev?.CusBaseCode,
                        ["DateOfBirth"] = l.DateOfBirth?.ToString("yyyy-MM-dd"),
                        ["DateOfBirthOLD"] = prev?.DateOfBirth?.ToString("yyyy-MM-dd"),
                        ["Email"] = l.Email,
                        ["EmailOLD"] = prev?.Email,
                        ["IDCardType"] = l.IDCardType,
                        ["IDCardTypeOLD"] = prev?.IDCardType,
                        ["IDCardNo"] = l.IDCardNo,
                        ["IDCardNoOLD"] = prev?.IDCardNo,
                        ["DistrictCode"] = l.DistrictCode,
                        ["DistrictCodeOLD"] = prev?.DistrictCode,
                        ["RepresentName"] = l.RepresentName,
                        ["RepresentNameOLD"] = prev?.RepresentName,
                        ["Position"] = l.Position,
                        ["PositionOLD"] = prev?.Position,
                        ["CusAccountBank"] = l.CusAccountBank,
                        ["CusAccountBankOLD"] = prev?.CusAccountBank
                    });
                }
                rows = rows.OrderByDescending(r => r["UpdDTime"] is DateTime d ? d : DateTime.MinValue).ToList();
            }
            else if (st == 3 || st == 5)
            {
                // Đổi ngày giao dịch (3) / Đổi biển số xe (5) -> SalesDealDetailUpds
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT \"DealNo\",\"CarId\",\"DealDate\",\"DealDateOLD\",\"PlateNo\",\"PlateNoOLD\",\"UpdDTime\",\"UpdBy\" FROM \"SalesDealDetailUpds\" WHERE \"OrgId\" = @org ORDER BY \"Id\" DESC";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var dNo = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                    var updDt = ParseDt(rdr.GetValue(6));
                    var ddNew = rdr.IsDBNull(2) ? null : rdr.GetValue(2)?.ToString();
                    var ddOld = rdr.IsDBNull(3) ? null : rdr.GetValue(3)?.ToString();
                    var plNew = rdr.IsDBNull(4) ? null : rdr.GetValue(4)?.ToString();
                    var plOld = rdr.IsDBNull(5) ? null : rdr.GetValue(5)?.ToString();
                    if (st == 3 && ddOld == null && ddNew == null) continue;
                    if (st == 5 && plOld == null && plNew == null) continue;
                    if (dFrom != null && updDt < dFrom) continue;
                    if (dTo != null && updDt > dTo) continue;
                    if (dealFilter != null && !dNo.ToUpperInvariant().Contains(dealFilter)) continue;
                    rows.Add(new Dictionary<string, object?>
                    {
                        ["DealNo"] = dNo,
                        ["CarId"] = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                        ["DealDate"] = ddNew,
                        ["DealDateOLD"] = ddOld,
                        ["PlateNo"] = plNew,
                        ["PlateNoOLD"] = plOld,
                        ["UpdDTime"] = updDt,
                        ["UpdBy"] = rdr.IsDBNull(7) ? "" : rdr.GetString(7)
                    });
                }
            }
            else if (st == 4)
            {
                // Đổi sổ bảo hành -> SalesDealAttachFileUpds
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT \"DealNo\",\"DlsFileName\",\"DlsFileNameOLD\",\"UpdDTime\",\"UpdBy\" FROM \"SalesDealAttachFileUpds\" WHERE \"OrgId\" = @org ORDER BY \"Id\" DESC";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var dNo = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                    var updDt = ParseDt(rdr.GetValue(3));
                    if (dFrom != null && updDt < dFrom) continue;
                    if (dTo != null && updDt > dTo) continue;
                    if (dealFilter != null && !dNo.ToUpperInvariant().Contains(dealFilter)) continue;
                    rows.Add(new Dictionary<string, object?>
                    {
                        ["DealNo"] = dNo,
                        ["DlsFileName"] = rdr.IsDBNull(1) ? null : rdr.GetString(1),
                        ["DlsFileNameOLD"] = rdr.IsDBNull(2) ? null : rdr.GetString(2),
                        ["UpdDTime"] = updDt,
                        ["UpdBy"] = rdr.IsDBNull(4) ? "" : rdr.GetString(4)
                    });
                }
            }
            else
            {
                // Loại 0, 1, 2, 6 -> SalesDealUpds
                var table = Q(pg, "SalesDealUpds");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"SELECT {Q(pg, "DealNo")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")},
                    {Q(pg, "CtmCareFlag")},{Q(pg, "CtmCareFlagOLD")},
                    {Q(pg, "CustomerCodeBuyer")},{Q(pg, "BuyerName")},{Q(pg, "CustomerCodeHolder")},{Q(pg, "HolderName")},{Q(pg, "CustomerCodeDriver")},{Q(pg, "DriverName")},
                    {Q(pg, "CustomerCodeBuyerOLD")},{Q(pg, "BuyerNameOLD")},{Q(pg, "CustomerCodeHolderOLD")},{Q(pg, "HolderNameOLD")},{Q(pg, "CustomerCodeDriverOLD")},{Q(pg, "DriverNameOLD")},
                    {Q(pg, "SalesType")},{Q(pg, "SalesTypeOLD")},{Q(pg, "FlagDel")}
                    FROM {table} WHERE {Q(pg, "OrgId")} = @org ORDER BY {Q(pg, "Id")} DESC";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var dNo = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                    var updDt = ParseDt(rdr.GetValue(1));
                    string? S(int idx) => rdr.IsDBNull(idx) ? null : rdr.GetValue(idx)?.ToString();
                    var ctmCareOld = S(4);
                    var buyOld = S(11); var holdOld = S(13); var drvOld = S(15);
                    var salesOld = S(18); var flagDel = S(19);
                    if (st == 0 && ctmCareOld == null) continue;
                    if (st == 1 && buyOld == null && holdOld == null && drvOld == null) continue;
                    if (st == 2 && salesOld == null) continue;
                    if (st == 6 && flagDel != "1") continue;
                    if (dFrom != null && updDt < dFrom) continue;
                    if (dTo != null && updDt > dTo) continue;
                    if (dealFilter != null && !dNo.ToUpperInvariant().Contains(dealFilter)) continue;
                    rows.Add(new Dictionary<string, object?>
                    {
                        ["DealNo"] = dNo,
                        ["UpdDTime"] = updDt,
                        ["UpdBy"] = S(2) ?? "",
                        ["CtmCareFlag"] = S(3), ["CtmCareFlagOLD"] = ctmCareOld,
                        ["CustomerCodeBuyer"] = S(5), ["BuyerName"] = S(6),
                        ["CustomerCodeHolder"] = S(7), ["HolderName"] = S(8),
                        ["CustomerCodeDriver"] = S(9), ["DriverName"] = S(10),
                        ["CustomerCodeBuyerOLD"] = buyOld, ["BuyerNameOLD"] = S(12),
                        ["CustomerCodeHolderOLD"] = holdOld, ["HolderNameOLD"] = S(14),
                        ["CustomerCodeDriverOLD"] = drvOld, ["DriverNameOLD"] = S(16),
                        ["SalesType"] = S(17), ["SalesTypeOLD"] = salesOld,
                        ["FlagDel"] = flagDel
                    });
                }
            }

            return Results.Ok(new
            {
                supportType = st,
                dataWH = dataWH ?? false,
                count = rows.Count,
                items = rows
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/bc-support-dealer-sales/log", async (
            SalesSupportLogDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.SupportType < 0 || dto.SupportType > 7)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_SupportDealHistory", message = "SupportType log phải từ 0 đến 7." });
            if (dto.SupportType == 7)
            {
                if (string.IsNullOrWhiteSpace(dto.CustomerCode))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Cần CustomerCode." });
            }
            else if (string.IsNullOrWhiteSpace(dto.DealNo))
                return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Cần DealNo." });

            await EnsureSalesTablesAsync(db);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var dealNo = (dto.DealNo ?? "").Trim().ToUpperInvariant();

            if (dto.SupportType == 7)
            {
                var custCode = dto.CustomerCode!.Trim().ToUpperInvariant();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealerCustomerUpds")}
                    ({Q(pg, "OrgId")},{Q(pg, "CustomerCode")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")},
                     {Q(pg, "FullName")},{Q(pg, "FullNameOLD")},{Q(pg, "FullNameEN")},{Q(pg, "FullNameENOLD")},
                     {Q(pg, "Address")},{Q(pg, "AddressOLD")},{Q(pg, "Gender")},{Q(pg, "GenderOLD")},
                     {Q(pg, "PhoneNo")},{Q(pg, "PhoneNoOLD")},{Q(pg, "TaxCode")},{Q(pg, "TaxCodeOLD")},
                     {Q(pg, "ProvinceCode")},{Q(pg, "ProvinceCodeOLD")},{Q(pg, "CustomerBaseCode")},{Q(pg, "CustomerBaseCodeOLD")},
                     {Q(pg, "DateOfBirth")},{Q(pg, "DateOfBirthOLD")},{Q(pg, "Email")},{Q(pg, "EmailOLD")},
                     {Q(pg, "IDCardType")},{Q(pg, "IDCardTypeOLD")},{Q(pg, "IDCardNo")},{Q(pg, "IDCardNoOLD")},
                     {Q(pg, "DistrictCode")},{Q(pg, "DistrictCodeOLD")},{Q(pg, "RepresentName")},{Q(pg, "RepresentNameOLD")},
                     {Q(pg, "Position")},{Q(pg, "PositionOLD")},{Q(pg, "CusAccountBank")},{Q(pg, "CusAccountBankOLD")})
                    VALUES (@org,@cc,@dt,@by,@fn,@fnOld,@fne,@fneOld,@addr,@addrOld,@g,@gOld,@ph,@phOld,@tx,@txOld,@pr,@prOld,@cb,@cbOld,@dob,@dobOld,@em,@emOld,@idt,@idtOld,@idn,@idnOld,@di,@diOld,@rep,@repOld,@pos,@posOld,@bk,@bkOld)";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@cc", custCode);
                AddParam(cmd, "@dt", pg ? now : now.ToString("O"));
                AddParam(cmd, "@by", who);
                AddParam(cmd, "@fn", (object?)dto.FullName ?? DBNull.Value);
                AddParam(cmd, "@fnOld", (object?)dto.FullNameOLD ?? DBNull.Value);
                AddParam(cmd, "@fne", (object?)dto.FullNameEN ?? DBNull.Value);
                AddParam(cmd, "@fneOld", (object?)dto.FullNameENOLD ?? DBNull.Value);
                AddParam(cmd, "@addr", (object?)dto.Address ?? DBNull.Value);
                AddParam(cmd, "@addrOld", (object?)dto.AddressOLD ?? DBNull.Value);
                AddParam(cmd, "@g", (object?)dto.Gender ?? DBNull.Value);
                AddParam(cmd, "@gOld", (object?)dto.GenderOLD ?? DBNull.Value);
                AddParam(cmd, "@ph", (object?)dto.PhoneNo ?? DBNull.Value);
                AddParam(cmd, "@phOld", (object?)dto.PhoneNoOLD ?? DBNull.Value);
                AddParam(cmd, "@tx", (object?)dto.TaxCode ?? DBNull.Value);
                AddParam(cmd, "@txOld", (object?)dto.TaxCodeOLD ?? DBNull.Value);
                AddParam(cmd, "@pr", (object?)dto.ProvinceCode ?? DBNull.Value);
                AddParam(cmd, "@prOld", (object?)dto.ProvinceCodeOLD ?? DBNull.Value);
                AddParam(cmd, "@cb", (object?)dto.CustomerBaseCode ?? DBNull.Value);
                AddParam(cmd, "@cbOld", (object?)dto.CustomerBaseCodeOLD ?? DBNull.Value);
                AddParam(cmd, "@dob", (object?)dto.DateOfBirth ?? DBNull.Value);
                AddParam(cmd, "@dobOld", (object?)dto.DateOfBirthOLD ?? DBNull.Value);
                AddParam(cmd, "@em", (object?)dto.Email ?? DBNull.Value);
                AddParam(cmd, "@emOld", (object?)dto.EmailOLD ?? DBNull.Value);
                AddParam(cmd, "@idt", (object?)dto.IDCardType ?? DBNull.Value);
                AddParam(cmd, "@idtOld", (object?)dto.IDCardTypeOLD ?? DBNull.Value);
                AddParam(cmd, "@idn", (object?)dto.IDCardNo ?? DBNull.Value);
                AddParam(cmd, "@idnOld", (object?)dto.IDCardNoOLD ?? DBNull.Value);
                AddParam(cmd, "@di", (object?)dto.DistrictCode ?? DBNull.Value);
                AddParam(cmd, "@diOld", (object?)dto.DistrictCodeOLD ?? DBNull.Value);
                AddParam(cmd, "@rep", (object?)dto.RepresentName ?? DBNull.Value);
                AddParam(cmd, "@repOld", (object?)dto.RepresentNameOLD ?? DBNull.Value);
                AddParam(cmd, "@pos", (object?)dto.Position ?? DBNull.Value);
                AddParam(cmd, "@posOld", (object?)dto.PositionOLD ?? DBNull.Value);
                AddParam(cmd, "@bk", (object?)dto.CusAccountBank ?? DBNull.Value);
                AddParam(cmd, "@bkOld", (object?)dto.CusAccountBankOLD ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
                return Results.Ok(new { logged = true, customerCode = custCode, supportType = dto.SupportType, updDTime = now, updBy = who });
            }

            if (dto.SupportType == 3 || dto.SupportType == 5)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealDetailUpds")} ({Q(pg, "OrgId")},{Q(pg, "DealNo")},{Q(pg, "CarId")},{Q(pg, "DealDate")},{Q(pg, "DealDateOLD")},{Q(pg, "PlateNo")},{Q(pg, "PlateNoOLD")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")})
                    VALUES (@org,@deal,@car,@dd,@ddOld,@pl,@plOld,@dt,@by)";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@deal", dealNo);
                AddParam(cmd, "@car", dto.CarId ?? "");
                AddParam(cmd, "@dd", (object?)dto.DealDate ?? DBNull.Value);
                AddParam(cmd, "@ddOld", (object?)dto.DealDateOLD ?? DBNull.Value);
                AddParam(cmd, "@pl", (object?)dto.PlateNo ?? DBNull.Value);
                AddParam(cmd, "@plOld", (object?)dto.PlateNoOLD ?? DBNull.Value);
                AddParam(cmd, "@dt", pg ? now : now.ToString("O"));
                AddParam(cmd, "@by", who);
                await cmd.ExecuteNonQueryAsync();
            }
            else if (dto.SupportType == 4)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealAttachFileUpds")} ({Q(pg, "OrgId")},{Q(pg, "DealNo")},{Q(pg, "DlsFileName")},{Q(pg, "DlsFileNameOLD")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")})
                    VALUES (@org,@deal,@fn,@fnOld,@dt,@by)";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@deal", dealNo);
                AddParam(cmd, "@fn", (object?)dto.DlsFileName ?? DBNull.Value);
                AddParam(cmd, "@fnOld", (object?)dto.DlsFileNameOLD ?? DBNull.Value);
                AddParam(cmd, "@dt", pg ? now : now.ToString("O"));
                AddParam(cmd, "@by", who);
                await cmd.ExecuteNonQueryAsync();
            }
            else
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"INSERT INTO {Q(pg, "SalesDealUpds")}
                    ({Q(pg, "OrgId")},{Q(pg, "DealNo")},{Q(pg, "UpdDTime")},{Q(pg, "UpdBy")},
                     {Q(pg, "CtmCareFlag")},{Q(pg, "CtmCareFlagOLD")},
                     {Q(pg, "CustomerCodeBuyer")},{Q(pg, "BuyerName")},{Q(pg, "CustomerCodeHolder")},{Q(pg, "HolderName")},{Q(pg, "CustomerCodeDriver")},{Q(pg, "DriverName")},
                     {Q(pg, "CustomerCodeBuyerOLD")},{Q(pg, "BuyerNameOLD")},{Q(pg, "CustomerCodeHolderOLD")},{Q(pg, "HolderNameOLD")},{Q(pg, "CustomerCodeDriverOLD")},{Q(pg, "DriverNameOLD")},
                     {Q(pg, "SalesType")},{Q(pg, "SalesTypeOLD")},{Q(pg, "FlagDel")})
                    VALUES (@org,@deal,@dt,@by,@ccf,@ccfOld,@cb,@bn,@ch,@hn,@cd,@dn,@cbOld,@bnOld,@chOld,@hnOld,@cdOld,@dnOld,@st,@stOld,@fdel)";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                AddParam(cmd, "@deal", dealNo);
                AddParam(cmd, "@dt", pg ? now : now.ToString("O"));
                AddParam(cmd, "@by", who);
                AddParam(cmd, "@ccf", (object?)dto.CtmCareFlag ?? DBNull.Value);
                AddParam(cmd, "@ccfOld", (object?)dto.CtmCareFlagOLD ?? DBNull.Value);
                AddParam(cmd, "@cb", (object?)dto.CustomerCodeBuyer ?? DBNull.Value);
                AddParam(cmd, "@bn", (object?)dto.BuyerName ?? DBNull.Value);
                AddParam(cmd, "@ch", (object?)dto.CustomerCodeHolder ?? DBNull.Value);
                AddParam(cmd, "@hn", (object?)dto.HolderName ?? DBNull.Value);
                AddParam(cmd, "@cd", (object?)dto.CustomerCodeDriver ?? DBNull.Value);
                AddParam(cmd, "@dn", (object?)dto.DriverName ?? DBNull.Value);
                AddParam(cmd, "@cbOld", (object?)dto.CustomerCodeBuyerOLD ?? DBNull.Value);
                AddParam(cmd, "@bnOld", (object?)dto.BuyerNameOLD ?? DBNull.Value);
                AddParam(cmd, "@chOld", (object?)dto.CustomerCodeHolderOLD ?? DBNull.Value);
                AddParam(cmd, "@hnOld", (object?)dto.HolderNameOLD ?? DBNull.Value);
                AddParam(cmd, "@cdOld", (object?)dto.CustomerCodeDriverOLD ?? DBNull.Value);
                AddParam(cmd, "@dnOld", (object?)dto.DriverNameOLD ?? DBNull.Value);
                AddParam(cmd, "@st", (object?)dto.SalesType ?? DBNull.Value);
                AddParam(cmd, "@stOld", (object?)dto.SalesTypeOLD ?? DBNull.Value);
                AddParam(cmd, "@fdel", dto.SupportType == 6 ? "1" : (object?)dto.FlagDel ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }

            return Results.Ok(new { logged = true, dealNo, supportType = dto.SupportType, updDTime = now, updBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmBusinessStatusByDealer — Tình hình kinh doanh theo Đại lý
        //    (RptSales_Period_01_New20181115)
        // =========================================================================
        app.MapGet("/api/sales/reports/business-status-by-dealer", async (
            AppDbContext db, ITenantContext t,
            string? type, int? year, int? quarter, int? month,
            DateTime? fromDate, DateTime? toDate, string? buPattern, bool? dataWH) =>
        {
            DateTime dFrom, dTo;
            var mode = (type ?? "year").Trim().ToLowerInvariant();
            if (fromDate != null && toDate != null)
            {
                dFrom = fromDate.Value.Date;
                dTo = toDate.Value.Date.AddDays(1).AddTicks(-1);
            }
            else
            {
                var y = year ?? DateTime.Now.Year;
                if (y < 2000 || y > 2100)
                    return Results.BadRequest(new { error = "ErrHTC.RptSales_Period_01", message = "Năm không hợp lệ." });
                if (mode == "quarter")
                {
                    var q = quarter ?? 1;
                    if (q < 1 || q > 4)
                        return Results.BadRequest(new { error = "ErrHTC.RptSales_Period_01", message = "Quý phải từ 1 đến 4." });
                    var m1 = (q - 1) * 3 + 1;
                    var m2 = m1 + 2;
                    dFrom = new DateTime(y, m1, 1);
                    dTo = new DateTime(y, m2, DateTime.DaysInMonth(y, m2), 23, 59, 59);
                }
                else if (mode == "month")
                {
                    var m = month ?? DateTime.Now.Month;
                    if (m < 1 || m > 12)
                        return Results.BadRequest(new { error = "ErrHTC.RptSales_Period_01", message = "Tháng phải từ 1 đến 12." });
                    dFrom = new DateTime(y, m, 1);
                    dTo = new DateTime(y, m, DateTime.DaysInMonth(y, m), 23, 59, 59);
                }
                else
                {
                    dFrom = new DateTime(y, 1, 1);
                    dTo = new DateTime(y, 12, 31, 23, 59, 59);
                }
            }
            if (dFrom > dTo)
                return Results.BadRequest(new { error = "ErrHTC.RptSales_Period_01", message = "Từ ngày phải <= Đến ngày." });

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var scopeDealers = dealers.Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scopeSet = scopeDealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.AreaCode }).ToListAsync();
            var provAreaMap = provinces.GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync();
            var areaRootMap = areas.GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? g.First().AreaCode, StringComparer.OrdinalIgnoreCase);

            string AreaOfDealer(string? prov)
            {
                if (string.IsNullOrWhiteSpace(prov)) return "";
                if (!provAreaMap.TryGetValue(prov, out var ac) || string.IsNullOrWhiteSpace(ac)) return "";
                return areaRootMap.TryGetValue(ac, out var root) && !string.IsNullOrWhiteSpace(root) ? root : ac;
            }

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => c.DealerCode != null && scopeSet.Contains(c.DealerCode)).ToList();

            List<CarVinMaster> ExistAt(DateTime at) => cars
                .Where(c => (c.CreatedDate ?? c.LogLUDateTime) <= at
                            && (c.CarCancelDate == null || c.CarCancelDate > at)).ToList();
            var fromCars = ExistAt(dFrom);
            var toCars = ExistAt(dTo);

            // Bán lẻ tới người tiêu dùng (DealerCodeBuyer is null/empty)
            var soldLines = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                   join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                        on f.DealId equals d.Id
                                   select new { f.CarId, d.DealDate, f.DeliveryDate, d.DealerCode }).ToListAsync();
            HashSet<string> SoldBy(DateTime at) => soldLines.Where(x => (x.DeliveryDate ?? x.DealDate) <= at).Select(x => x.CarId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            string CarKey(CarVinMaster c) => string.IsNullOrWhiteSpace(c.CarId) ? c.VIN : c.CarId;
            var cdod = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { Key = string.IsNullOrWhiteSpace(x.CarId) ? x.Vin : x.CarId, x.Vin, x.ConfirmStatus, x.DeliveryOutDate, x.DeliveryEndDate }).ToListAsync();

            List<string> DealerInStock(List<CarVinMaster> pool, DateTime at)
            {
                var sold = SoldBy(at);
                var received = cdod.Where(x => x.ConfirmStatus == "F" && x.DeliveryEndDate != null && x.DeliveryEndDate <= at)
                    .Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return pool.Where(c => { var k = CarKey(c); return received.Contains(k) && !sold.Contains(k); }).Select(CarKey).ToList();
            }
            List<string> BackOrder(List<CarVinMaster> pool, DateTime at)
            {
                var outed = cdod.Where(x => (x.ConfirmStatus == "A" || x.ConfirmStatus == "F") && x.DeliveryOutDate != null && x.DeliveryOutDate <= at)
                    .Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return pool.Where(c => !outed.Contains(CarKey(c))).Select(CarKey).ToList();
            }

            var stockFromSet = DealerInStock(fromCars, dFrom).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stockToSet = DealerInStock(toCars, dTo).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var boFromSet = BackOrder(fromCars, dFrom).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var boToSet = BackOrder(toCars, dTo).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var soldInPeriod = soldLines.Where(x => (x.DeliveryDate ?? x.DealDate) >= dFrom && (x.DeliveryDate ?? x.DealDate) <= dTo).ToList();
            var cancelled = cars.Where(c => c.FlagActive == "0" && c.CarCancelDate >= dFrom && c.CarCancelDate <= dTo).ToList();
            var receivedInPeriod = cdod.Where(x => x.ConfirmStatus == "F" && x.DeliveryEndDate >= dFrom && x.DeliveryEndDate <= dTo).ToList();

            var orderAll = await (from o in db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.CreatedAt >= dFrom && x.CreatedAt <= dTo)
                                  join l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId) on o.Id equals l.SalesOrderId
                                  select new { o.DealerCode, o.Status, l.ModelCode, l.SpecCode, l.RequestedQuantity, l.ApprovedQuantity }).ToListAsync();
            orderAll = orderAll.Where(o => scopeSet.Contains(o.DealerCode)).ToList();

            var carDealerMap = cars.GroupBy(CarKey, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DealerCode ?? "", StringComparer.OrdinalIgnoreCase);

            var items = scopeDealers.Select(d =>
            {
                var inFrom = stockFromSet.Count(k => carDealerMap.TryGetValue(k, out var dc) && dc.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var inTo = stockToSet.Count(k => carDealerMap.TryGetValue(k, out var dc) && dc.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var bFrom = boFromSet.Count(k => carDealerMap.TryGetValue(k, out var dc) && dc.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var bTo = boToSet.Count(k => carDealerMap.TryGetValue(k, out var dc) && dc.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var ordReq = orderAll.Where(o => o.DealerCode.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase) && o.Status == "A2").Sum(o => o.RequestedQuantity);
                var ordAppr = orderAll.Where(o => o.DealerCode.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase) && o.Status == "A2").Sum(o => o.ApprovedQuantity ?? o.RequestedQuantity);
                var dlv = receivedInPeriod.Count(r => carDealerMap.TryGetValue(r.Key, out var dc) && dc.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var sold = soldInPeriod.Count(s => s.DealerCode.Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var canc = cancelled.Count(c => (c.DealerCode ?? "").Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase));

                return new
                {
                    MPVAREACODE = AreaOfDealer(d.ProvinceCode),
                    MDDEALERCODE = d.DealerCode,
                    MDDEALERNAME = d.DealerName,
                    Z_CAR_DEALERINSTOCK_FROM = inFrom,
                    Z_CAR_BO_FROM = bFrom,
                    Z_CAR_ORDER_REQUEST = ordReq,
                    Z_CAR_ORDER_APPROVE = ordAppr,
                    Z_CAR_RECEIVED = dlv,
                    Z_CAR_SOLD = sold,
                    Z_CAR_CANCEL = canc,
                    Z_CAR_DEALERINSTOCK_TO = inTo,
                    Z_CAR_BO_TO = bTo
                };
            })
            .Where(x => x.Z_CAR_DEALERINSTOCK_FROM + x.Z_CAR_BO_FROM + x.Z_CAR_ORDER_REQUEST + x.Z_CAR_ORDER_APPROVE + x.Z_CAR_RECEIVED + x.Z_CAR_SOLD + x.Z_CAR_CANCEL + x.Z_CAR_DEALERINSTOCK_TO + x.Z_CAR_BO_TO > 0)
            .OrderBy(x => x.MPVAREACODE).ThenBy(x => x.MDDEALERCODE)
            .ToList();

            var detailRows = soldInPeriod.Select(s => new { Type = "SOLD", s.DealerCode, CarId = s.CarId, Date = s.DeliveryDate ?? s.DealDate })
                .Concat(receivedInPeriod.Select(r => new { Type = "RECEIVED", DealerCode = carDealerMap.TryGetValue(r.Key, out var dc) ? dc : "", CarId = r.Key, Date = r.DeliveryEndDate ?? dFrom }))
                .ToList();

            return Results.Ok(new
            {
                fromDate = dFrom,
                toDate = dTo,
                dataWH = dataWH ?? false,
                count = items.Count,
                items,
                detail1 = orderAll,
                detail2 = detailRows
            });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmCarDeliOutButNotDutyByDealer — Xe đã xuất kho nhưng chưa HTNVGX theo ĐL
        //    (RptCarDeliveryOut_ButNotDutyComplete_New20181115)
        // =========================================================================
        app.MapGet("/api/sales/reports/car-deli-out-not-duty-by-dealer", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateFrom, DateTime? dateTo, string? buPattern) =>
        {
            if (dateFrom != null && dateTo != null && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "ErrHTC.RptStatistic_HTCStock03", message = "Từ ngày phải <= Đến ngày." });

            var asOf = (dateTo ?? DateTime.Now).Date;
            var dFrom = dateFrom?.Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var dealerMap = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);

            var cdod = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf.AddDays(1).AddTicks(-1))
                .Select(x => new { Key = string.IsNullOrWhiteSpace(x.CarId) ? x.Vin : x.CarId, x.CarId, x.Vin, x.DeliveryOutDate })
                .ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var carByCarId = cars.GroupBy(c => string.IsNullOrWhiteSpace(c.CarId) ? c.VIN : c.CarId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars.GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = cdod
                .Select(x =>
                {
                    CarVinMaster? car = null;
                    if (!string.IsNullOrWhiteSpace(x.CarId)) carByCarId.TryGetValue(x.CarId, out car);
                    if (car == null) carByVin.TryGetValue(x.Vin, out car);
                    return new { Cdod = x, Car = car };
                })
                .Where(z => z.Car != null && z.Car.DealerCode != null && dealerMap.ContainsKey(z.Car.DealerCode))
                .Select(z => new { z.Cdod, Car = z.Car! })
                .ToList();
            if (dFrom != null)
                rows = rows.Where(z => z.Car.CreatedDate != null && z.Car.CreatedDate >= dFrom.Value).ToList();
            if (dateTo != null)
                rows = rows.Where(z => z.Car.CreatedDate != null && z.Car.CreatedDate <= asOf.AddDays(1).AddTicks(-1)).ToList();

            var carIds = rows.Select(x => x.Cdod.Key).Distinct().ToList();
            var deposits = await ComputePaymentTotalsAsync(db, t.OrgId, carIds, new[] { "F" }, depositOnly: true);
            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && x.CarId != null && carIds.Contains(x.CarId))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grts.GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);

            var detail = rows.Select(z =>
            {
                var days = (int)(asOf - z.Cdod.DeliveryOutDate!.Value.Date).TotalDays;
                var depAmt = deposits.TryGetValue(z.Cdod.Key, out var dep) ? dep : 0m;
                var grtVal = grtMap.TryGetValue(z.Cdod.Key, out var gv) ? gv : 0m;
                var unitPrice = z.Car.UnitPriceActual ?? 0m;
                decimal? dutyPct = unitPrice == 0m ? null : Math.Round((depAmt + grtVal) * 100m / unitPrice, 1);

                return new
                {
                    DealerCode = z.Car.DealerCode!,
                    DealerName = dealerMap[z.Car.DealerCode!],
                    CarId = z.Cdod.Key,
                    VIN = z.Car.VIN,
                    z.Car.ModelCode,
                    z.Car.SpecCode,
                    z.Car.ColorCode,
                    DeliveryOutDate = z.Cdod.DeliveryOutDate,
                    DaysOut = days,
                    DutyCompletedPercent = dutyPct,
                    UnitPriceActual = unitPrice,
                    PaymentDeposit = depAmt,
                    GuaranteeValue = grtVal,
                    B1_15 = days >= 1 && days <= 15 ? 1 : 0,
                    B16_30 = days >= 16 && days <= 30 ? 1 : 0,
                    B31_60 = days >= 31 && days <= 60 ? 1 : 0,
                    B61_180 = days >= 61 && days <= 180 ? 1 : 0,
                    B181_360 = days >= 181 && days <= 360 ? 1 : 0,
                    B361 = days >= 361 ? 1 : 0,
                    Uncategorized = days == 0 ? 1 : 0
                };
            }).Where(x => (x.DutyCompletedPercent ?? 0m) < 100m).ToList();

            var items = detail.GroupBy(x => x.DealerCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    DEALERCODE = g.Key,
                    DEALERNAME = g.First().DealerName,
                    SUM1_15 = g.Sum(x => x.B1_15),
                    SUM16_30 = g.Sum(x => x.B16_30),
                    SUM31_60 = g.Sum(x => x.B31_60),
                    SUM61_180 = g.Sum(x => x.B61_180),
                    SUM181_360 = g.Sum(x => x.B181_360),
                    SUM361 = g.Sum(x => x.B361),
                    UNCATEGORIZED = g.Sum(x => x.Uncategorized),
                    TOTALCAR = g.Sum(x => x.B1_15 + x.B16_30 + x.B31_60 + x.B61_180 + x.B181_360 + x.B361)
                }).OrderBy(x => x.DEALERCODE).ToList();

            return Results.Ok(new
            {
                reportDate = DateTime.Now,
                dateFrom = dFrom,
                dateTo = asOf,
                count = items.Count,
                items,
                detail
            });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmChartRetailContract — Biểu đồ diễn biến hợp đồng bán lẻ (Rpt_DlrContractGet)
        // =========================================================================
        app.MapGet("/api/sales/reports/chart-retail-contract", async (
            AppDbContext db, ITenantContext t,
            string? reportType, DateTime? dateFrom, int? count, int? baseYear,
            string? areaCode, string? dealerCode, bool? dataWH) =>
        {
            if (dateFrom == null)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputCreateDate", message = "Ngày từ bắt buộc nhập." });
            var cnt = count ?? 0;
            if (cnt <= 0)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet", message = "Phải nhập số lượng tuần/tháng." });

            var rType = (reportType ?? "week").Trim().ToLowerInvariant();
            if (rType == "week" && cnt > 15)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet", message = "Chỉ được xem tối đa 15 tuần." });
            if (rType == "month" && cnt > 24)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet", message = "Chỉ được xem tối đa 24 tháng." });

            var bYear = baseYear ?? dateFrom.Value.Year;
            if (bYear > dateFrom.Value.Year)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputBeginDate", message = "Năm gốc phải <= năm thống kê." });

            var dateBegin = new DateTime(bYear, 1, 1);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.AreaCode }).ToListAsync();
            var provArea = provinces.GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);

            var filteredDealers = dealers
                .Where(d => d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                .Where(d => string.IsNullOrWhiteSpace(dealerCode) || d.DealerCode.Equals(dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(d => string.IsNullOrWhiteSpace(areaCode) || (provArea.TryGetValue(d.ProvinceCode ?? "", out var ac) && ac.Equals(areaCode.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var ctrs = await db.DlrContracts
                .Where(c => c.OrgId == t.OrgId && c.DealerCodeBuyer == null && (c.Status == "A" || c.Status == "F") && c.CreatedAt >= dateBegin)
                .AsNoTracking().ToListAsync();
            ctrs = ctrs.Where(c => filteredDealers.Contains(c.DealerCode)).ToList();
            var ctrNos = ctrs.Select(c => c.DlrContractNo).Distinct().ToList();

            var dtlQtyMap = (await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DlrContractNo!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty), StringComparer.OrdinalIgnoreCase);

            var deals = await db.DealerDeals.Where(dd => dd.OrgId == t.OrgId && dd.DlrContractNo != null && ctrNos.Contains(dd.DlrContractNo) && dd.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();
            var dealDtls = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && dealIds.Contains(dd.DealId) && dd.DeliveryStatus == "A").AsNoTracking().ToListAsync();
            var dealCtrMap = deals.ToDictionary(d => d.Id, d => d.DlrContractNo!);

            var cancels = await db.DlrContractCancels.Where(c => c.OrgId == t.OrgId && c.ContractCancelStatus == "A").AsNoTracking().ToListAsync();
            var cancelSet = cancels.Select(c => c.ContractCNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cancelDtls = (await db.DlrContractCancelDtls.Where(cd => cd.OrgId == t.OrgId && cancelSet.Contains(cd.ContractCNo)).AsNoTracking().ToListAsync())
                .Where(cd => ctrNos.Contains(cd.DlrContractNo, StringComparer.OrdinalIgnoreCase)).ToList();

            var series = new List<object>();
            var cursor = dateFrom.Value.Date;
            var now = DateTime.Now;

            for (int i = 0; i < cnt; i++)
            {
                var pFrom = cursor;
                var pTo = rType == "month" ? cursor.AddMonths(1) : cursor.AddDays(7);
                if ((pTo - now).TotalSeconds > 1) break;
                cursor = pTo;

                var dauKy = ctrs.Where(c => c.CreatedAt < pFrom).Sum(c => dtlQtyMap.TryGetValue(c.DlrContractNo, out var q) ? q : 0);
                var phatSinh = ctrs.Where(c => c.CreatedAt >= pFrom && c.CreatedAt < pTo).Sum(c => dtlQtyMap.TryGetValue(c.DlrContractNo, out var q) ? q : 0);
                var giaoTruoc = dealDtls.Count(dd => dd.DeliveryDate != null && dd.DeliveryDate < pFrom && dealCtrMap.ContainsKey(dd.DealId));
                var giaoTrongKy = dealDtls.Count(dd => dd.DeliveryDate != null && dd.DeliveryDate >= pFrom && dd.DeliveryDate < pTo && dealCtrMap.ContainsKey(dd.DealId));
                var huyTruoc = (int)cancelDtls.Where(cd => cd.LogLUDateTime < pFrom).Sum(cd => cd.Qty ?? 0m);
                var huyTrongKy = (int)cancelDtls.Where(cd => cd.LogLUDateTime >= pFrom && cd.LogLUDateTime < pTo).Sum(cd => cd.Qty ?? 0m);

                var tonDau = Math.Max(0, dauKy - giaoTruoc - huyTruoc);
                var tonCuoi = Math.Max(0, tonDau + phatSinh - giaoTrongKy - huyTrongKy);

                series.Add(new
                {
                    period = rType == "month" ? pFrom.ToString("yyyy-MM") : pFrom.ToString("yy-MM-dd"),
                    from = pFrom,
                    to = pTo,
                    tonDauChuaGiao = tonDau,
                    phatSinhTrongKy = phatSinh,
                    giaoXeTrongKy = giaoTrongKy,
                    soLuongHuy = huyTrongKy,
                    tonCuoiChuaGiao = tonCuoi
                });
            }

            var areaList = await db.Areas.Where(a => a.OrgId == t.OrgId).OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();
            var dealerList = dealers.Where(d => d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                .OrderBy(d => d.DealerCode).Select(d => new { d.DealerCode, d.DealerName }).ToList();

            return Results.Ok(new
            {
                reportType = rType,
                dateBegin,
                dataWH = dataWH ?? false,
                count = series.Count,
                series,
                areas = areaList,
                dealers = dealerList
            });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmContractCancelType — Quản lý Loại hủy hợp đồng bán lẻ (Mst_ContractUpdateType)
        // =========================================================================
        app.MapGet("/api/sales/contract-cancel-types", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            await EnsureSalesTablesAsync(db);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var list = new List<Dictionary<string, object?>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT \"ContractUpdateType\",\"ContractUpdateTypeName\",\"LogLUDateTime\",\"LogLUBy\" FROM \"MstContractUpdateTypes\" WHERE \"OrgId\" = @org ORDER BY \"ContractUpdateType\"";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["contractUpdateType"] = rdr.GetString(0),
                        ["contractUpdateTypeName"] = rdr.GetString(1),
                        ["logLUDateTime"] = rdr.IsDBNull(2) ? null : ParseDt(rdr.GetValue(2)),
                        ["logLUBy"] = rdr.IsDBNull(3) ? null : rdr.GetString(3)
                    });
                }
            }

            // Kết hợp dữ liệu có sẵn trong Masters(Category='ContractCancelType') nếu chưa đồng bộ sang bảng riêng
            var existingCodes = list.Select(x => (x["contractUpdateType"]?.ToString() ?? "").ToUpperInvariant()).ToHashSet();
            var masterItems = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType").AsNoTracking().ToListAsync();
            foreach (var m in masterItems)
            {
                if (!existingCodes.Contains(m.Code.ToUpperInvariant()))
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["contractUpdateType"] = m.Code,
                        ["contractUpdateTypeName"] = m.Name,
                        ["logLUDateTime"] = m.CreatedAt,
                        ["logLUBy"] = "master-sync"
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                list = list.Where(x => (x["contractUpdateType"]?.ToString() ?? "").ToUpperInvariant().Contains(k)
                                    || (x["contractUpdateTypeName"]?.ToString() ?? "").ToUpperInvariant().Contains(k)).ToList();
            }

            return Results.Ok(new { count = list.Count, items = list.OrderBy(x => x["contractUpdateType"]?.ToString()).ToList() });
        }).RequireAuthorization();

        app.MapPost("/api/sales/contract-cancel-types", async (
            ContractCancelTypeBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            await EnsureSalesTablesAsync(db);
            var rows = dto.Items ?? new List<ContractCancelTypeItemDto>();
            if (rows.Count == 0 && !string.IsNullOrWhiteSpace(dto.ContractUpdateType))
                rows.Add(new ContractCancelTypeItemDto(dto.ContractUpdateType, dto.ContractUpdateTypeName, dto.Action ?? "SAVE"));
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Danh sách lưu rỗng." });

            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.ContractUpdateType))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Mã loại hủy không được rỗng." });
                if (!string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(r.ContractUpdateTypeName))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Tên loại hủy không được rỗng." });
            }

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int saved = 0, deleted = 0;

            foreach (var r in rows)
            {
                var code = r.ContractUpdateType!.Trim().ToUpperInvariant();
                var action = (r.Action ?? "SAVE").Trim().ToUpperInvariant();
                if (action == "DELETE")
                {
                    using var cmdDel = conn.CreateCommand();
                    cmdDel.CommandText = "DELETE FROM \"MstContractUpdateTypes\" WHERE \"OrgId\" = @org AND \"ContractUpdateType\" = @code";
                    AddParam(cmdDel, "@org", pg ? t.OrgId : t.OrgId.ToString());
                    AddParam(cmdDel, "@code", code);
                    deleted += await cmdDel.ExecuteNonQueryAsync();
                    var mOld = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType" && m.Code == code);
                    if (mOld != null) { db.Masters.Remove(mOld); }
                }
                else
                {
                    var name = r.ContractUpdateTypeName!.Trim();
                    using var cmdChk = conn.CreateCommand();
                    cmdChk.CommandText = "SELECT COUNT(1) FROM \"MstContractUpdateTypes\" WHERE \"OrgId\" = @org AND \"ContractUpdateType\" = @code";
                    AddParam(cmdChk, "@org", pg ? t.OrgId : t.OrgId.ToString());
                    AddParam(cmdChk, "@code", code);
                    var exists = Convert.ToInt32(await cmdChk.ExecuteScalarAsync()) > 0;
                    if (exists)
                    {
                        using var cmdUpd = conn.CreateCommand();
                        cmdUpd.CommandText = "UPDATE \"MstContractUpdateTypes\" SET \"ContractUpdateTypeName\"=@name,\"LogLUDateTime\"=@dt,\"LogLUBy\"=@by WHERE \"OrgId\"=@org AND \"ContractUpdateType\"=@code";
                        AddParam(cmdUpd, "@name", name);
                        AddParam(cmdUpd, "@dt", pg ? now : now.ToString("O"));
                        AddParam(cmdUpd, "@by", who);
                        AddParam(cmdUpd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                        AddParam(cmdUpd, "@code", code);
                        await cmdUpd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        using var cmdIns = conn.CreateCommand();
                        cmdIns.CommandText = "INSERT INTO \"MstContractUpdateTypes\" (\"OrgId\",\"ContractUpdateType\",\"ContractUpdateTypeName\",\"LogLUDateTime\",\"LogLUBy\") VALUES (@org,@code,@name,@dt,@by)";
                        AddParam(cmdIns, "@org", pg ? t.OrgId : t.OrgId.ToString());
                        AddParam(cmdIns, "@code", code);
                        AddParam(cmdIns, "@name", name);
                        AddParam(cmdIns, "@dt", pg ? now : now.ToString("O"));
                        AddParam(cmdIns, "@by", who);
                        await cmdIns.ExecuteNonQueryAsync();
                    }
                    var mItem = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType" && m.Code == code);
                    if (mItem == null)
                        db.Masters.Add(new MasterItem { OrgId = t.OrgId, Category = "ContractCancelType", Code = code, Name = name, Status = "1" });
                    else
                    {
                        mItem.Name = name;
                        mItem.Status = "1";
                    }
                    saved++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { saved, deleted });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/contract-cancel-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            await EnsureSalesTablesAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            using var cmdDel = conn.CreateCommand();
            cmdDel.CommandText = "DELETE FROM \"MstContractUpdateTypes\" WHERE \"OrgId\" = @org AND \"ContractUpdateType\" = @code";
            AddParam(cmdDel, "@org", pg ? t.OrgId : t.OrgId.ToString());
            AddParam(cmdDel, "@code", key);
            var n = await cmdDel.ExecuteNonQueryAsync();

            var mOld = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType" && m.Code == key);
            if (mOld != null) { db.Masters.Remove(mOld); await db.SaveChangesAsync(); n++; }

            if (n == 0)
                return Results.NotFound(new { error = "MSG_FIND_NOT_FOUND", code = key });
            return Results.Ok(new { deleted = key });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmContractrReportForDealer — Báo cáo Hợp đồng đại lý
        //    (CT_DealerContract / DMS40_CT_DealerContract / Rpt_PrincipleContract)
        // =========================================================================
        app.MapGet("/api/sales/contract-report-for-dealer/list", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var ct = await db.DealerContracts.Where(c => c.OrgId == t.OrgId)
                .OrderByDescending(c => c.Id).Take(100)
                .Select(c => new { contractNo = c.DealerContractNo, dealerCode = c.DealerCode, contractDate = c.ContractDate, status = c.Status, source = "CT" })
                .ToListAsync();
            var dms = await db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId)
                .OrderByDescending(c => c.Id).Take(100)
                .Select(c => new { contractNo = c.DlrCtrNo, dealerCode = c.DealerCode, contractDate = c.ContractDate, status = c.DlrCtrStatus, source = "DMS40" })
                .ToListAsync();
            var all = dms.Concat(ct);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                all = all.Where(x => x.contractNo.ToUpperInvariant().Contains(k) || x.dealerCode.ToUpperInvariant().Contains(k));
            }
            var items = all.ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/contract-report-for-dealer", async (
            AppDbContext db, ITenantContext t, string? contractNo, string? source) =>
        {
            if (string.IsNullOrWhiteSpace(contractNo))
                return Results.BadRequest(new { error = "ErrHTC.ContractDealerContractGetReport", message = "Cần nhập Số hợp đồng." });

            var no = contractNo.Trim().ToUpperInvariant();
            var src = (source ?? "auto").Trim().ToUpperInvariant();

            string dealerCode = "";
            DateTime? contractDate = null;
            string? pmTermNo = null;
            string? dcpType = null;
            var rawLines = new List<(string CarId, decimal UnitPrice, string? OriginNo, string? ProdYear)>();

            var dms = (src == "AUTO" || src == "DMS40")
                ? await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == no)
                : null;
            if (dms != null)
            {
                dealerCode = dms.DealerCode;
                contractDate = dms.ContractDate;
                pmTermNo = dms.PMTermNo;
                dcpType = dms.DCPType;
                var dtl = await db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == dms.DlrCtrNo).AsNoTracking().ToListAsync();
                foreach (var l in dtl)
                    rawLines.Add((l.CarId, l.UnitPrice, l.OriginNo, l.ProductionYear > 0 ? l.ProductionYear.ToString("0") : null));
            }
            else
            {
                var ct = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo.ToUpper() == no);
                if (ct == null)
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_ContractDealerContractNotFound", message = $"Không tìm thấy hợp đồng '{no}'." });
                dealerCode = ct.DealerCode;
                contractDate = ct.ContractDate;
                var dtl = await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && x.DealerContractNo == ct.DealerContractNo).AsNoTracking().ToListAsync();
                foreach (var l in dtl)
                    rawLines.Add((l.CarId, l.UnitPrice, null, null));
            }

            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            var principle = await db.PrincipleContracts
                .Where(p => p.OrgId == t.OrgId && p.DealerCode == dealerCode && p.FlagActive == "1")
                .OrderByDescending(p => p.PrincipleContractDate).FirstOrDefaultAsync();

            var carIds = rawLines.Select(x => x.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.VIN) || (c.CarId != null && carIds.Contains(c.CarId)))).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var firstCar = cars.FirstOrDefault();
            var so = !string.IsNullOrWhiteSpace(firstCar?.SOCode)
                ? await db.SalesOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.SoCode == firstCar!.SOCode)
                : null;

            var carMap = cars.GroupBy(c => c.CarId ?? c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var c in cars) carMap.TryAdd(c.VIN, c);

            var groupedCars = rawLines.Select((l, i) =>
            {
                carMap.TryGetValue(l.CarId, out var c);
                CarSpec? sp = null;
                if (!string.IsNullOrWhiteSpace(c?.SpecCode)) specMap.TryGetValue(c.SpecCode!, out sp);
                var col = colors.FirstOrDefault(x => x.ModelCode == c?.ModelCode && x.ColorCode == c?.ColorCode);
                var colorDesc = col != null ? $"{col.ColorExtNameVN ?? col.ColorExtName}/{col.ColorIntNameVN ?? col.ColorIntName}" : (c?.ColorCode ?? "");
                return new
                {
                    SpecCode = c?.SpecCode ?? "",
                    SpecDesc = sp?.SpecDesc ?? "",
                    ColorCode = c?.ColorCode ?? "",
                    ColorDesc = colorDesc,
                    SeatNum = sp?.NumberOfSeats,
                    NewRate = "100%",
                    ProductionYear = l.ProdYear ?? c?.VINYear ?? c?.ProductionYearActual ?? "",
                    Source = l.OriginNo ?? sp?.OriginNo ?? (sp?.AssemblyStatus == "CKD" ? "Việt Nam" : "Nhập khẩu"),
                    UnitPrice = l.UnitPrice
                };
            })
            .GroupBy(x => new { x.SpecCode, x.SpecDesc, x.ColorCode, x.ColorDesc, x.SeatNum, x.NewRate, x.ProductionYear, x.Source, x.UnitPrice })
            .Select((g, idx) => new
            {
                STT = idx + 1,
                g.Key.SpecCode,
                g.Key.SpecDesc,
                g.Key.ColorCode,
                g.Key.ColorDesc,
                g.Key.SeatNum,
                g.Key.NewRate,
                g.Key.ProductionYear,
                g.Key.Source,
                Quantity = g.Count(),
                Price = g.Key.UnitPrice,
                Money = g.Count() * g.Key.UnitPrice
            }).ToList();

            var totalMoney = groupedCars.Sum(x => x.Money);

            var paymentSchedule = new List<object>();
            if (dms != null && (dms.DepositPercent ?? 0m) > 0m)
            {
                paymentSchedule.Add(new { Dot = 1, Amount = Math.Round(totalMoney * dms.DepositPercent!.Value / 100m, 0), Days = dms.DepositDutyEndDays ?? 0, Note = $"Đặt cọc {dms.DepositPercent}%" });
                var remPct = Math.Max(0m, 100m - dms.DepositPercent.Value);
                if (remPct > 0m)
                    paymentSchedule.Add(new { Dot = 2, Amount = Math.Round(totalMoney * remPct / 100m, 0), Days = dms.GuaranteeEndDays ?? dms.GuaranteeDays ?? 0, Note = $"Còn lại {remPct}%" });
            }
            else
            {
                paymentSchedule.Add(new { Dot = 1, Amount = totalMoney, Days = 0, Note = "Thanh toán toàn bộ" });
            }

            return Results.Ok(new
            {
                contractInfo = new
                {
                    contractType = dcpType ?? (dms != null ? "DMS40" : "CT_DealerContract"),
                    contractNo = dms?.DlrCtrNo ?? no,
                    contractDate,
                    contractFrameNo = principle?.PrincipleContractNo ?? "",
                    contractFrameDate = principle?.PrincipleContractDate
                },
                dealerInfo = new
                {
                    dealerCode,
                    company = dealer?.CompanyName ?? dealer?.DealerName ?? "",
                    taxCode = dealer?.TaxCode ?? "",
                    phoneNo = dealer?.Phone ?? dealer?.DealerPhoneNo ?? "",
                    fax = dealer?.Fax ?? dealer?.DealerFaxNo ?? "",
                    bankInfo = principle?.BankInfo ?? "",
                    pic = principle?.Representative ?? dealer?.CtrNoSigner ?? dealer?.Signer ?? "",
                    title = principle?.JobTitle ?? dealer?.CtrNoSignerPosition ?? dealer?.SignerPosition ?? "",
                    soCode = so?.SoCode ?? firstCar?.SOCode ?? "",
                    soApprovedDate = so?.ApprovedDate ?? so?.Approved2At ?? so?.Approved1At
                },
                carInfo = groupedCars,
                totalMoney,
                paymentInfo = paymentSchedule
            });
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmDealerMngCar — Quản lý danh sách xe đại lý (RptCarCarGetSummary01_New20181115)
        // =========================================================================
        app.MapGet("/api/sales/dealer-mng-cars", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateFrom, DateTime? dateTo, string? dealerCode,
            string? vin, string? modelCode, string? specCode, string? flagActive,
            string? buPattern, bool? dataWH, int? recordStart, int? recordCount) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var take = Math.Clamp(recordCount ?? 200, 1, 1000);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers.Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var qy = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.VIN.ToUpper().Contains(v));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.ModelCode != null && c.ModelCode.ToUpper().Contains(mc));
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.SpecCode != null && c.SpecCode.ToUpper().Contains(sc));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                qy = qy.Where(c => c.FlagActive == fa);
            }
            if (dateFrom != null) qy = qy.Where(c => c.CreatedDate >= dateFrom.Value.Date);
            if (dateTo != null) qy = qy.Where(c => c.CreatedDate < dateTo.Value.Date.AddDays(1));

            var cars = (await qy.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync())
                .Where(c => c.DealerCode != null && scope.Contains(c.DealerCode))
                .ToList();
            var totalCount = cars.Count;
            var pageCars = cars.Skip(start).Take(take).ToList();

            var carKeys = pageCars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var vinList = pageCars.Select(c => c.VIN).Distinct().ToList();
            var soCodes = pageCars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var plNos = pageCars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var declNos = pageCars.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tkhqs = (await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && declNos.Contains(k.DeclarationNo)).AsNoTracking().ToListAsync())
                .GroupBy(k => k.DeclarationNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && (carKeys.Contains(d.CarId) || (d.VIN != null && vinList.Contains(d.VIN))) && d.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);
            var buyerCodes = deals.Values.Select(d => d.CustomerCodeBuyer).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && buyerCodes.Contains(c.CustomerCode)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().FullName, StringComparer.OrdinalIgnoreCase);

            var grts = (await db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId && g.CarId != null && carKeys.Contains(g.CarId) && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F")).AsNoTracking().ToListAsync())
                .GroupBy(g => g.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);
            var payTotals = await ComputePaymentTotalsAsync(db, t.OrgId, carKeys, new[] { "A", "F" }, depositOnly: false);

            var items = pageCars.Select((c, idx) =>
            {
                var key = c.CarId ?? c.VIN;
                specs.TryGetValue(c.SpecCode ?? "", out var sp);
                models.TryGetValue(c.ModelCode ?? "", out var modName);
                var col = colors.FirstOrDefault(x => x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode);
                pls.TryGetValue(c.PackingListNo ?? "", out var pl);
                tkhqs.TryGetValue(c.DeclarationNo ?? "", out var tkhq);
                var dd = dealDtls.FirstOrDefault(x => string.Equals(x.CarId, key, StringComparison.OrdinalIgnoreCase) || string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase));
                DealerDeal? dl = dd != null && deals.TryGetValue(dd.DealId, out var dObj) ? dObj : null;
                var buyerName = dl != null && cusMap.TryGetValue(dl.CustomerCodeBuyer, out var bn) ? bn : "";
                var grtAmt = grts.TryGetValue(key, out var gv) ? gv : 0m;
                var pmAmt = payTotals.TryGetValue(key, out var pt) ? pt : 0m;
                var price = c.UnitPriceActual ?? 0m;
                var pmPct = price > 0m ? Math.Round(pmAmt * 100m / price, 1) : 0m;

                return new
                {
                    Index = start + idx + 1,
                    CarId = key,
                    CVCODate = c.CODate,
                    ColorCode = c.ColorCode,
                    COLOR_EN = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : "",
                    COLOR_VN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    CVCQEndDate = c.CQEndDate,
                    DLSDCustomerCodeBuyer = dl?.CustomerCodeBuyer ?? "",
                    DLSDCBUYERFULLNAME = buyerName,
                    DLSDSalesType = dl?.SalesType ?? "",
                    DLSDDDeliveryDate = dd?.DeliveryDate,
                    DLSDDealNo = dl?.DealNo ?? "",
                    DLSDDealNoUser = dl?.DealNoUser ?? "",
                    PMPDAMOUNT_SUMFORGUARANTEE = grtAmt,
                    DlrCtrNo = c.DlrCtrNo ?? "",
                    ModelCode = c.ModelCode ?? "",
                    ModelName = modName ?? "",
                    OCNCode = sp?.OCNCode ?? "",
                    CTDOpenDate = tkhq?.OpenDate,
                    PMPDAMOUNT_SUM = pmAmt,
                    PMPDPAYMENTTOTALPERCENT = pmPct,
                    UnitPriceActual = price,
                    CTPLShippingDateEnd = pl?.ShippingDateEnd,
                    CTPLShippingDateStart = pl?.ShippingDateStart,
                    OSOSOCode = c.SOCode ?? "",
                    SpecCode = c.SpecCode ?? "",
                    SpecDesc = sp?.SpecDesc ?? "",
                    CVStoreDate = c.StoreDate,
                    VIN = c.VIN,
                    DLSDDPlateNo = dd?.PlateNo ?? "",
                    FlagActive = c.FlagActive ?? "1",
                    DealerCode = c.DealerCode ?? ""
                };
            }).ToList();

            return Results.Ok(new { totalCount, count = items.Count, dataWH = dataWH ?? false, items });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmDealerMngDlvMinutes — Quản lý Biên bản giao nhận xe (Đại lý)
        //    (Sto_DlvMinutes -> TranspDlvConfirms + TranspDlvConfirmCars + DlvMinutesCheckItems)
        // =========================================================================
        app.MapGet("/api/sales/dealer-dlv-minutes", async (
            AppDbContext db, ITenantContext t,
            string? dlvMnNo, string? fStorageCode, string? tStorageCode,
            string? vin, string? modelCode, string? tDlvMnStatus,
            string? transporterCode, DateTime? createdDateFrom, DateTime? createdDateTo, bool? dataWH) =>
        {
            var qy = db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlvMnNo))
            {
                var no = dlvMnNo.Trim().ToUpperInvariant();
                qy = qy.Where(m => m.DlvMinutesNo.ToUpper().Contains(no));
            }
            if (!string.IsNullOrWhiteSpace(fStorageCode))
            {
                var fs = fStorageCode.Trim().ToUpperInvariant();
                qy = qy.Where(m => m.FStorageCode != null && m.FStorageCode.ToUpper().Contains(fs));
            }
            if (!string.IsNullOrWhiteSpace(tStorageCode))
            {
                var ts = tStorageCode.Trim().ToUpperInvariant();
                qy = qy.Where(m => m.TStorageCode != null && m.TStorageCode.ToUpper().Contains(ts));
            }
            if (!string.IsNullOrWhiteSpace(tDlvMnStatus))
            {
                var st = tDlvMnStatus.Trim().ToUpperInvariant();
                qy = qy.Where(m => m.TDlvMnStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var tr = transporterCode.Trim().ToUpperInvariant();
                qy = qy.Where(m => m.TransporterCode.ToUpper() == tr);
            }
            if (createdDateFrom != null) qy = qy.Where(m => m.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo != null) qy = qy.Where(m => m.CreatedAt < createdDateTo.Value.Date.AddDays(1));

            var headers = await qy.OrderByDescending(m => m.Id).Take(300).AsNoTracking().ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var checks = ids.Count == 0
                ? new List<DlvMinutesCheckItem>()
                : await db.DlvMinutesCheckItems.AsNoTracking().Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).ToListAsync();
            var vinList = cars.Select(c => c.VIN).Distinct().ToList();
            var carVins = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinList.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var transporterMap = (await db.Transporters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);

            var vinFilter = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var modelFilter = string.IsNullOrWhiteSpace(modelCode) ? null : modelCode.Trim().ToUpperInvariant();

            string? TStat(List<DlvMinutesCheckItem> list, string grp, string code) =>
                list.FirstOrDefault(x => string.Equals(x.ItemGroup, grp, StringComparison.OrdinalIgnoreCase) && string.Equals(x.ItemCode, code, StringComparison.OrdinalIgnoreCase))?.TStatus ?? "OK";

            var items = headers.Select(m =>
            {
                var mCars = cars.Where(c => c.TranspDlvConfirmId == m.Id).Select(c =>
                {
                    carVins.TryGetValue(c.VIN, out var cv);
                    return new
                    {
                        c.VIN,
                        CarId = cv?.CarId ?? c.VIN,
                        ModelCode = string.IsNullOrWhiteSpace(c.ModelCode) ? (cv?.ModelCode ?? "") : c.ModelCode,
                        SpecCode = cv?.SpecCode ?? "",
                        ActualSpec = cv?.ActualSpec ?? "",
                        ColorCode = cv?.ColorCode ?? "",
                        EngineNo = cv?.EngineNo ?? "",
                        SerialNo = cv?.SerialNo ?? "",
                        c.FProvinceCode, c.TProvinceCode, c.FDistrictCode, c.TDistrictCode,
                        c.DriverCode, c.DlvStartDate, c.DlvEndDate
                    };
                }).ToList();
                var mChecks = checks.Where(x => x.TranspDlvConfirmId == m.Id).ToList();
                return new { Header = m, Cars = mCars, Checks = mChecks };
            })
            .Where(x => vinFilter == null || x.Cars.Any(c => c.VIN.ToUpperInvariant().Contains(vinFilter)))
            .Where(x => modelFilter == null || x.Cars.Any(c => c.ModelCode.ToUpperInvariant().Contains(modelFilter)))
            .Select(x =>
            {
                var firstCar = x.Cars.FirstOrDefault();
                return new
                {
                    x.Header.DlvMinutesNo,
                    DlvMnNo = x.Header.DlvMinutesNo,
                    x.Header.TransporterCode,
                    TransporterName = transporterMap.TryGetValue(x.Header.TransporterCode, out var tn) ? tn : "",
                    x.Header.DealerCode,
                    x.Header.TranspReqNo,
                    x.Header.TranspReqType,
                    x.Header.FDlvMnStatus,
                    x.Header.TDlvMnStatus,
                    x.Header.FApprovedDate,
                    x.Header.TApprovedDate,
                    x.Header.DlvStartDate,
                    x.Header.DlvEndDate,
                    x.Header.FStorageCode,
                    x.Header.TStorageCode,
                    FProvinceCode = firstCar?.FProvinceCode ?? x.Header.FProvinceCode,
                    TProvinceCode = firstCar?.TProvinceCode ?? x.Header.TProvinceCode,
                    FDistrictCode = firstCar?.FDistrictCode ?? x.Header.FDistrictCode,
                    TDistrictCode = firstCar?.TDistrictCode ?? x.Header.TDistrictCode,
                    x.Header.TPlateNo,
                    x.Header.TDriverId,
                    x.Header.TDriverName,
                    x.Header.FRemark,
                    x.Header.TRemark,
                    x.Header.FGPSDvStatus,
                    x.Header.TGPSDvStatus,
                    x.Header.CreatedAt,
                    CreatedDate = x.Header.CreatedAt,
                    VIN = firstCar?.VIN ?? "",
                    CarId = firstCar?.CarId ?? "",
                    ModelCode = firstCar?.ModelCode ?? "",
                    SpecCode = firstCar?.SpecCode ?? "",
                    ActualSpec = firstCar?.ActualSpec ?? "",
                    ColorCode = firstCar?.ColorCode ?? "",
                    EngineNo = firstCar?.EngineNo ?? "",
                    TStatus_DA_CDGuaranty = TStat(x.Checks, "DA", "CDGuaranty"),
                    TStatus_DA_GuarantyBooklet = TStat(x.Checks, "DA", "GuarantyBooklet"),
                    TStatus_DA_OriginalCertificate = TStat(x.Checks, "DA", "OriginalCertificate"),
                    TStatus_DA_OriginalInvoice = TStat(x.Checks, "DA", "OriginalInvoice"),
                    TStatus_DA_StampedInvoice = TStat(x.Checks, "DA", "StampedInvoice"),
                    TStatus_DA_UserManual = TStat(x.Checks, "DA", "UserManual"),
                    TStatus_IS_AirCondition = TStat(x.Checks, "IS", "AirCondition"),
                    TStatus_IS_CigarLighter = TStat(x.Checks, "IS", "CigarLighter"),
                    TStatus_IS_FloorPanel = TStat(x.Checks, "IS", "FloorPanel"),
                    TStatus_IS_InstrumentPanel = TStat(x.Checks, "IS", "InstrumentPanel"),
                    TStatus_IS_Mirror = TStat(x.Checks, "IS", "Mirror"),
                    TStatus_IS_RadioCD = TStat(x.Checks, "IS", "RadioCD"),
                    TStatus_IS_RoofLamps = TStat(x.Checks, "IS", "RoofLamps"),
                    TStatus_IS_RoofMat = TStat(x.Checks, "IS", "RoofMat"),
                    TStatus_IS_Seats = TStat(x.Checks, "IS", "Seats"),
                    TStatus_IS_Sunvisor = TStat(x.Checks, "IS", "Sunvisor"),
                    TStatus_IS_Switchs = TStat(x.Checks, "IS", "Switchs"),
                    TStatus_IS_TrimPanel = TStat(x.Checks, "IS", "TrimPanel"),
                    TStatus_OS_Antenna = TStat(x.Checks, "OS", "Antenna"),
                    TStatus_OS_Chassis = TStat(x.Checks, "OS", "Chassis"),
                    TStatus_OS_Glass = TStat(x.Checks, "OS", "Glass"),
                    TStatus_OS_LightSystem = TStat(x.Checks, "OS", "LightSystem"),
                    TStatus_OS_Logo = TStat(x.Checks, "OS", "Logo"),
                    TStatus_OS_Mirrors = TStat(x.Checks, "OS", "Mirrors"),
                    TStatus_OS_Moulding = TStat(x.Checks, "OS", "Moulding"),
                    TStatus_OS_Paint = TStat(x.Checks, "OS", "Paint"),
                    TStatus_OS_Wipers = TStat(x.Checks, "OS", "Wipers"),
                    TStatus_SP_KeyEnvelope = TStat(x.Checks, "SP", "KeyEnvelope"),
                    TStatus_SP_SpareWheel = TStat(x.Checks, "SP", "SpareWheel"),
                    TStatus_SP_ToolBag = TStat(x.Checks, "SP", "ToolBag"),
                    TStatus_SP_WheelCover = TStat(x.Checks, "SP", "WheelCover"),
                    vinSummary = string.Join(", ", x.Cars.Select(c => c.VIN)),
                    cars = x.Cars
                };
            }).ToList();

            return Results.Ok(new { dataWH = dataWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dealer-dlv-minutes/{no}/confirm", async (
            string no, DealerDlvConfirmDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Results.NotFound(new { error = "ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound", message = "Không tìm thấy biên bản giao nhận." });
            if (m.FDlvMnStatus != "A")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Confirm_InvalidStatus", message = "Biên bản chưa được đầu gửi duyệt (FDlvMnStatus != A)." });
            if (m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Confirm_InvalidStatus", message = "Biên bản giao nhận đã được xác nhận." });

            // Guard từ FrmDealerMngDlvMinutes.cs:464 — Điều chuyển nội bộ / Lệnh thu hồi thì đại lý không có quyền xác nhận
            var callerDealer = (dto.CurrentDealerCode ?? "").Trim().ToUpperInvariant();
            if ((m.TranspReqType == "STORAGEREARRANGE" || m.TranspReqType == "CARRETRIEVE")
                && !string.IsNullOrEmpty(callerDealer) && callerDealer != "HTC")
            {
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Approve_DealerDataAccessDeny", message = $"Tài khoản đại lý không có quyền xác nhận BBGN có mã số: {m.DlvMinutesNo}" });
            }

            if (string.IsNullOrWhiteSpace(dto.TPlateNo) || string.IsNullOrWhiteSpace(dto.TDriverId) || string.IsNullOrWhiteSpace(dto.TDriverName))
                return Results.BadRequest(new { error = "ErrHTC.Sto_Dlv_Confirm_InvalidTTVanTai", message = "Cần đủ Biển số xe, CMND/CCCD và Họ tên lái xe nơi nhận." });

            var dlvEnd = dto.DlvEndDate ?? DateTime.Now;
            if (dlvEnd.Date > DateTime.Today)
                return Results.BadRequest(new { error = "ErrHTC.CarDeliveryOrderDetailConfirm_InvalidDeliveryEndDate", message = "Ngày nhận xe phải <= ngày hiện tại." });
            if (m.DlvStartDate != null && dlvEnd.Date < m.DlvStartDate.Value.Date)
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Confirm_InvalidDateEnd", message = "Ngày nhận xe phải >= Ngày xuất kho." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            m.TDlvMnStatus = "A";
            m.TApprovedDate = now;
            m.TApprovedBy = who;
            m.TPlateNo = dto.TPlateNo.Trim();
            m.TDriverId = dto.TDriverId.Trim();
            m.TDriverName = dto.TDriverName.Trim();
            m.DlvEndDate = dlvEnd;
            m.TRemark = dto.TRemark ?? m.TRemark;
            m.TGPSDvStatus = dto.TGPSDvStatus ?? m.TGPSDvStatus ?? "1";
            m.DlvEndDateTime = now;
            m.DlvEndBy = who;

            var dlvCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).ToListAsync();
            foreach (var c in dlvCars) c.DlvEndDate = dlvEnd;

            // Cascade DeliveryOrderCars & CarVinMasters.DeliveryStatus = "F"
            var vinKeys = dlvCars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (vinKeys.Count > 0)
            {
                long? refDoId = null;
                if (!string.IsNullOrWhiteSpace(m.RefOrdNo))
                    refDoId = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId && o.DoNo == m.RefOrdNo).Select(o => (long?)o.Id).FirstOrDefaultAsync();
                var doCars = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && vinKeys.Contains(d.Vin) && (refDoId == null || d.DoId == refDoId.Value)).ToListAsync();
                foreach (var dc in doCars)
                {
                    dc.ConfirmStatus = "F";
                    dc.DeliveryEndDate = dlvEnd;
                    dc.ConfirmDate = now;
                    dc.ConfirmBy = who;
                    dc.LogLUDateTime = now;
                    dc.LogLUBy = who;
                }
                var vinCars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinKeys.Contains(v.VIN)).ToListAsync();
                foreach (var vc in vinCars)
                {
                    vc.DeliveryStatus = "F";
                    vc.LogLUDateTime = now;
                    vc.LogLUBy = who;
                }
            }

            // Lưu TStatus checklist nơi nhận
            if (dto.Checklist != null && dto.Checklist.Count > 0)
            {
                var existingChecks = await db.DlvMinutesCheckItems.Where(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id).ToListAsync();
                foreach (var chk in dto.Checklist)
                {
                    if (string.IsNullOrWhiteSpace(chk.ItemCode)) continue;
                    var grp = (chk.ItemGroup ?? "").Trim().ToUpperInvariant();
                    var code = chk.ItemCode.Trim();
                    var row = existingChecks.FirstOrDefault(x => string.Equals(x.ItemGroup, grp, StringComparison.OrdinalIgnoreCase) && string.Equals(x.ItemCode, code, StringComparison.OrdinalIgnoreCase));
                    if (row != null) row.TStatus = chk.TStatus;
                    else db.DlvMinutesCheckItems.Add(new DlvMinutesCheckItem { OrgId = t.OrgId, TranspDlvConfirmId = m.Id, ItemGroup = grp, ItemCode = code, TStatus = chk.TStatus });
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new { m.DlvMinutesNo, m.FDlvMnStatus, m.TDlvMnStatus, m.DlvEndDate, m.TPlateNo, m.TDriverId, m.TDriverName, m.TApprovedDate, m.TApprovedBy });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dealer-dlv-minutes/{no}/print-data", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Results.NotFound(new { error = "ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound" });
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).AsNoTracking().ToListAsync();
            var checklist = await db.DlvMinutesCheckItems.Where(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id)
                .Select(x => new { x.ItemGroup, x.ItemCode, x.FStatus, x.TStatus }).ToListAsync();
            return Results.Ok(new { header = m, cars, checklist });
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmDealerSearchCarCDR — Tìm kiếm xe tạo Đề nghị giấy tờ / CDR
        //    (CarCarGet_ForCDRByDealer)
        // =========================================================================
        app.MapGet("/api/sales/dealer-search-car-cdr", async (HttpRequest req, AppDbContext db, ITenantContext t) =>
        {
            var q = req.Query;
            string Val(string k) => q.TryGetValue(k, out var v) ? v.ToString().Trim() : "";

            var carId = Val("1");
            var vin = Val("2");
            var modelCode = Val("3");
            var specCode = Val("4");
            var dealer = Val("7");
            var soNo = Val("8");
            var dateCreateFromStr = Val("9");
            var dateCreateToStr = Val("10");
            var colorCode = Val("11");
            var storage = Val("12");
            var contractNo = Val("15");
            var lcNo = Val("16");
            var plNo = Val("17");
            var mappedVin = Val("18");
            var cancelStatus = Val("19");
            var pmPctFromStr = Val("20");
            var pmPctToStr = Val("21");
            var grtStatus = Val("221");
            var dealerDealStatus = Val("241");
            var dealerDealNoUser = Val("26");
            var dealerInHtcStorage = Val("29");
            var dealerDocStatus = Val("30");
            var dealerContractNo = Val("32");
            var dealerContractStatus = Val("33");
            var statusMortageEnd = Val("257");

            var anyEntered = new[] { carId, vin, modelCode, specCode, dealer, soNo, dateCreateFromStr, dateCreateToStr,
                colorCode, storage, contractNo, lcNo, plNo, mappedVin, cancelStatus, pmPctFromStr, pmPctToStr,
                grtStatus, dealerDealStatus, dealerDealNoUser, dealerInHtcStorage, dealerDocStatus,
                dealerContractNo, dealerContractStatus, statusMortageEnd }.Any(x => !string.IsNullOrWhiteSpace(x));
            if (!anyEntered)
                return Results.BadRequest(new { error = "MESS_NO_SEARCH_CONDITION", message = "Chưa nhập điều kiện tìm kiếm!" });

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId)) cars = cars.Where(c => (c.CarId ?? c.VIN).Contains(carId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(vin)) cars = cars.Where(c => c.VIN.Contains(vin, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) cars = cars.Where(c => (c.ModelCode ?? "").Contains(modelCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) cars = cars.Where(c => (c.SpecCode ?? "").Contains(specCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(dealer)) cars = cars.Where(c => (c.DealerCode ?? "").Equals(dealer, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(soNo)) cars = cars.Where(c => (c.SOCode ?? "").Contains(soNo, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(colorCode)) cars = cars.Where(c => (c.ColorCode ?? "").Contains(colorCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(storage)) cars = cars.Where(c => (c.StorageCodeCurrent ?? "").Contains(storage, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(plNo)) cars = cars.Where(c => (c.PackingListNo ?? "").Contains(plNo, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mappedVin == "1") cars = cars.Where(c => !string.IsNullOrWhiteSpace(c.MappedVin)).ToList();
            else if (mappedVin == "0") cars = cars.Where(c => string.IsNullOrWhiteSpace(c.MappedVin)).ToList();
            if (!string.IsNullOrWhiteSpace(cancelStatus)) cars = cars.Where(c => (c.FlagActive ?? "1") == cancelStatus).ToList();
            if (dealerInHtcStorage == "1") cars = cars.Where(c => !string.IsNullOrWhiteSpace(c.StorageCodeCurrent)).ToList();
            else if (dealerInHtcStorage == "0") cars = cars.Where(c => string.IsNullOrWhiteSpace(c.StorageCodeCurrent)).ToList();
            if (dealerDocStatus == "1") cars = cars.Where(c => c.DocumentsStatus == "A" || c.FlagDocReq == "1").ToList();
            if (!string.IsNullOrWhiteSpace(statusMortageEnd)) cars = cars.Where(c => string.Equals(c.StatusMortageEnd, statusMortageEnd, StringComparison.OrdinalIgnoreCase)).ToList();
            if (DateTime.TryParse(dateCreateFromStr, out var dcf)) cars = cars.Where(c => c.CreatedDate >= dcf.Date).ToList();
            if (DateTime.TryParse(dateCreateToStr, out var dct)) cars = cars.Where(c => c.CreatedDate < dct.Date.AddDays(1)).ToList();

            var carKeys = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var vinList = cars.Select(c => c.VIN).Distinct().ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var ctLcs = (await db.CtLcs.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ContractNo, StringComparer.OrdinalIgnoreCase);
            var sos = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(o => o.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dods = (await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && vinList.Contains(d.Vin)).AsNoTracking().ToListAsync())
                .GroupBy(d => d.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var payTotals = await ComputePaymentTotalsAsync(db, t.OrgId, carKeys, new[] { "A", "F" }, depositOnly: false);
            var payDepositsA = await ComputePaymentTotalsAsync(db, t.OrgId, carKeys, new[] { "A", "F" }, depositOnly: true);
            var payDepositsF = await ComputePaymentTotalsAsync(db, t.OrgId, carKeys, new[] { "F" }, depositOnly: true);
            var grtRows = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.CarId != null && carKeys.Contains(x.CarId) && x.GuaranteeDetailStatus != "R" && x.GuaranteeDetailStatus != "C")
                                 join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId) on d.GuaranteeId equals h.Id
                                 select new { d.CarId, d.GrtValue, d.DateStart, d.DateEnd, h.BankGuaranteeNo, h.DateOpen }).ToListAsync();
            var grtMap = grtRows.GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && carKeys.Contains(d.CarId) && d.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);

            if (!string.IsNullOrWhiteSpace(contractNo))
                cars = cars.Where(c => c.PackingListNo != null && pls.TryGetValue(c.PackingListNo, out var pl) && ctLcs.TryGetValue(pl.LcNo, out var cn) && cn.Contains(contractNo, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(lcNo))
                cars = cars.Where(c => c.PackingListNo != null && pls.TryGetValue(c.PackingListNo, out var pl) && pl.LcNo.Contains(lcNo, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerContractNo))
                cars = cars.Where(c => (c.DlrCtrNo ?? "").Contains(dealerContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
            if (dealerContractStatus == "1") cars = cars.Where(c => !string.IsNullOrWhiteSpace(c.DlrCtrNo)).ToList();
            else if (dealerContractStatus == "0") cars = cars.Where(c => string.IsNullOrWhiteSpace(c.DlrCtrNo)).ToList();
            if (grtStatus == "1") cars = cars.Where(c => grtMap.ContainsKey(c.CarId ?? c.VIN)).ToList();
            if (dealerDealStatus == "1") cars = cars.Where(c => dealDtls.Any(d => d.CarId.Equals(c.CarId ?? c.VIN, StringComparison.OrdinalIgnoreCase))).ToList();
            if (!string.IsNullOrWhiteSpace(dealerDealNoUser))
            {
                var matchingDealIds = deals.Values.Where(d => (d.DealNoUser ?? "").Contains(dealerDealNoUser, StringComparison.OrdinalIgnoreCase)).Select(d => d.Id).ToHashSet();
                var matchingCars = dealDtls.Where(d => matchingDealIds.Contains(d.DealId)).Select(d => d.CarId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cars = cars.Where(c => matchingCars.Contains(c.CarId ?? c.VIN)).ToList();
            }

            var result = cars.Take(500).Select((c, idx) =>
            {
                var key = c.CarId ?? c.VIN;
                specs.TryGetValue(c.SpecCode ?? "", out var sp);
                models.TryGetValue(c.ModelCode ?? "", out var modName);
                var col = colors.FirstOrDefault(x => x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode);
                pls.TryGetValue(c.PackingListNo ?? "", out var pl);
                sos.TryGetValue(c.SOCode ?? "", out var so);
                dods.TryGetValue(c.VIN, out var dod);
                grtMap.TryGetValue(key, out var grt);

                var price = (double)(c.UnitPriceActual ?? 0m);
                var priceInit = (double)(c.UnitPriceInit ?? c.UnitPriceActual ?? 0m);
                var pmTotal = (double)(payTotals.TryGetValue(key, out var pt) ? pt : 0m);
                var pmDepA = (double)(payDepositsA.TryGetValue(key, out var pda) ? pda : 0m);
                var pmDepF = (double)(payDepositsF.TryGetValue(key, out var pdf) ? pdf : 0m);
                var pmGrt = pmTotal - pmDepA;
                var grtVal = (double)(grt?.GrtValue ?? 0m);
                var grtLeft = grtVal - pmGrt;
                var pctPm = price > 0 ? Math.Round(pmTotal * 100.0 / price, 1) : 0.0;
                var pctGrt = price > 0 ? Math.Round(grtVal * 100.0 / price, 1) : 0.0;
                var pctDep = price > 0 ? Math.Round(pmDepA * 100.0 / price, 1) : 0.0;
                var dutyPct = price > 0 ? Math.Round((pmDepF + grtVal) * 100.0 / price, 1) : 0.0;
                var dutyPctAF = price > 0 ? Math.Round((pmDepA + grtVal) * 100.0 / price, 1) : 0.0;

                return new
                {
                    Index = idx + 1,
                    CarId = key,
                    DealerCode = c.DealerCode ?? "",
                    c.DlrCtrNo,
                    OSOSOCode = c.SOCode ?? "",
                    OSODApprovedDate = so?.ApprovedDate,
                    OSODDepositDutyEndDate = c.DepositDutyEndDate ?? so?.DepositDutyEndDate,
                    ModelCode = c.ModelCode ?? "",
                    ModelName = modName ?? "",
                    SpecCode = c.SpecCode ?? "",
                    SpecDesc = sp?.SpecDesc ?? "",
                    VIN = c.VIN,
                    ColorCode = c.ColorCode ?? "",
                    ColorExtCode = col?.ColorExtCode ?? "",
                    ColorExtNameVN = col?.ColorExtNameVN ?? "",
                    ColorIntCode = col?.ColorIntCode ?? "",
                    ColorIntNameVN = col?.ColorIntNameVN ?? "",
                    CVStorageCodeCurrent = c.StorageCodeCurrent ?? "",
                    UnitPriceInit = priceInit,
                    UnitPriceActual = price,
                    PMPDAMOUNTTOTAL = pmTotal,
                    PMPDAMOUNTTOTAL_DEPOSIT = pmDepA,
                    PMPDAMOUNTTOTAL_GUARANTEE = pmGrt,
                    PAYMENT_PERCENT = pctPm,
                    PMGDGUARANTEEVALUE = grtVal,
                    GRT_PAYMENT_LEFT = grtLeft,
                    GRT_PERCENT = pctGrt,
                    PAYMENT_DEPOSIT_PERCENT = pctDep,
                    DutyCompletePercent = dutyPct,
                    DutyCompletePercent_AF = dutyPctAF,
                    PMGBankGuaranteeNo = grt?.BankGuaranteeNo ?? "",
                    PMGDateOpen = grt?.DateOpen,
                    PMGDDateStart = grt?.DateStart,
                    PMGDDateEnd = grt?.DateEnd,
                    CDODDeliveryOutDate = dod?.DeliveryOutDate,
                    CTPLShippingDateStart = pl?.ShippingDateStart,
                    CTPLShippingDateEnd = pl?.ShippingDateEnd,
                    CVStoreDate = c.StoreDate,
                    CVCQStartDate = c.CQStartDate,
                    CVCQEndDate = c.CQEndDate,
                    CVCODate = c.CODate,
                    CVDocumentsStatus = c.DocumentsStatus ?? "",
                    MortageEndDate = c.MortageEndDate,
                    CarCancelRemark = c.CarCancelRemark ?? ""
                };
            }).ToList();

            if (double.TryParse(pmPctFromStr, out var pmF))
                result = result.Where(r => r.PAYMENT_PERCENT >= pmF).ToList();
            if (double.TryParse(pmPctToStr, out var pmT))
                result = result.Where(r => r.PAYMENT_PERCENT <= pmT).ToList();

            return Results.Ok(new { count = result.Count, items = result });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmDealerType — Quản lý Loại đại lý (Mst_DealerType)
        // =========================================================================
        app.MapGet("/api/sales/dealer-types", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            await EnsureSalesTablesAsync(db);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var list = new List<Dictionary<string, object?>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT \"DealerType\",\"DealerTypeName\",\"LogLUDateTime\",\"LogLUBy\" FROM \"MstDealerTypes\" WHERE \"OrgId\" = @org ORDER BY \"DealerType\"";
                AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["dealerType"] = rdr.GetString(0),
                        ["dealerTypeName"] = rdr.GetString(1),
                        ["logLUDateTime"] = rdr.IsDBNull(2) ? null : ParseDt(rdr.GetValue(2)),
                        ["logLUBy"] = rdr.IsDBNull(3) ? null : rdr.GetString(3)
                    });
                }
            }

            var existingCodes = list.Select(x => (x["dealerType"]?.ToString() ?? "").ToUpperInvariant()).ToHashSet();
            var masterItems = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "DealerType").AsNoTracking().ToListAsync();
            foreach (var m in masterItems)
            {
                if (!existingCodes.Contains(m.Code.ToUpperInvariant()))
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["dealerType"] = m.Code,
                        ["dealerTypeName"] = m.Name,
                        ["logLUDateTime"] = m.CreatedAt,
                        ["logLUBy"] = "master-sync"
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                list = list.Where(x => (x["dealerType"]?.ToString() ?? "").ToUpperInvariant().Contains(k)
                                    || (x["dealerTypeName"]?.ToString() ?? "").ToUpperInvariant().Contains(k)).ToList();
            }

            return Results.Ok(new { count = list.Count, items = list.OrderBy(x => x["dealerType"]?.ToString()).ToList() });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dealer-types", async (
            DealerTypeBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            await EnsureSalesTablesAsync(db);
            var rows = dto.Items ?? new List<DealerTypeItemDto>();
            if (rows.Count == 0 && !string.IsNullOrWhiteSpace(dto.DealerType))
                rows.Add(new DealerTypeItemDto(dto.DealerType, dto.DealerTypeName, dto.Action ?? "SAVE"));
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Danh sách lưu rỗng." });

            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.DealerType))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Mã loại đại lý không được rỗng." });
                if (!string.Equals(r.Action, "DELETE", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(r.DealerTypeName))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Tên loại đại lý không được rỗng." });
            }

            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int saved = 0, deleted = 0;

            foreach (var r in rows)
            {
                var code = r.DealerType!.Trim().ToUpperInvariant();
                var action = (r.Action ?? "SAVE").Trim().ToUpperInvariant();
                if (action == "DELETE")
                {
                    using var cmdDel = conn.CreateCommand();
                    cmdDel.CommandText = "DELETE FROM \"MstDealerTypes\" WHERE \"OrgId\" = @org AND \"DealerType\" = @code";
                    AddParam(cmdDel, "@org", pg ? t.OrgId : t.OrgId.ToString());
                    AddParam(cmdDel, "@code", code);
                    deleted += await cmdDel.ExecuteNonQueryAsync();
                    var mOld = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DealerType" && m.Code == code);
                    if (mOld != null) db.Masters.Remove(mOld);
                }
                else
                {
                    var name = r.DealerTypeName!.Trim();
                    using var cmdChk = conn.CreateCommand();
                    cmdChk.CommandText = "SELECT COUNT(1) FROM \"MstDealerTypes\" WHERE \"OrgId\" = @org AND \"DealerType\" = @code";
                    AddParam(cmdChk, "@org", pg ? t.OrgId : t.OrgId.ToString());
                    AddParam(cmdChk, "@code", code);
                    var exists = Convert.ToInt32(await cmdChk.ExecuteScalarAsync()) > 0;
                    if (exists)
                    {
                        using var cmdUpd = conn.CreateCommand();
                        cmdUpd.CommandText = "UPDATE \"MstDealerTypes\" SET \"DealerTypeName\"=@name,\"LogLUDateTime\"=@dt,\"LogLUBy\"=@by WHERE \"OrgId\"=@org AND \"DealerType\"=@code";
                        AddParam(cmdUpd, "@name", name);
                        AddParam(cmdUpd, "@dt", pg ? now : now.ToString("O"));
                        AddParam(cmdUpd, "@by", who);
                        AddParam(cmdUpd, "@org", pg ? t.OrgId : t.OrgId.ToString());
                        AddParam(cmdUpd, "@code", code);
                        await cmdUpd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        using var cmdIns = conn.CreateCommand();
                        cmdIns.CommandText = "INSERT INTO \"MstDealerTypes\" (\"OrgId\",\"DealerType\",\"DealerTypeName\",\"LogLUDateTime\",\"LogLUBy\") VALUES (@org,@code,@name,@dt,@by)";
                        AddParam(cmdIns, "@org", pg ? t.OrgId : t.OrgId.ToString());
                        AddParam(cmdIns, "@code", code);
                        AddParam(cmdIns, "@name", name);
                        AddParam(cmdIns, "@dt", pg ? now : now.ToString("O"));
                        AddParam(cmdIns, "@by", who);
                        await cmdIns.ExecuteNonQueryAsync();
                    }
                    var mItem = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DealerType" && m.Code == code);
                    if (mItem == null)
                        db.Masters.Add(new MasterItem { OrgId = t.OrgId, Category = "DealerType", Code = code, Name = name, Status = "1" });
                    else
                    {
                        mItem.Name = name;
                        mItem.Status = "1";
                    }
                    saved++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { saved, deleted });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/dealer-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            await EnsureSalesTablesAsync(db);
            var key = code.Trim().ToUpperInvariant();
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            using var cmdDel = conn.CreateCommand();
            cmdDel.CommandText = "DELETE FROM \"MstDealerTypes\" WHERE \"OrgId\" = @org AND \"DealerType\" = @code";
            AddParam(cmdDel, "@org", pg ? t.OrgId : t.OrgId.ToString());
            AddParam(cmdDel, "@code", key);
            var n = await cmdDel.ExecuteNonQueryAsync();

            var mOld = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DealerType" && m.Code == key);
            if (mOld != null) { db.Masters.Remove(mOld); await db.SaveChangesAsync(); n++; }

            if (n == 0)
                return Results.NotFound(new { error = "MSG_FIND_NOT_FOUND", code = key });
            return Results.Ok(new { deleted = key });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmDeliveredCarByDealer — Báo cáo Giao xe theo Đại lý (RptSales_Delivery_01_New20190308)
        // =========================================================================
        app.MapGet("/api/sales/reports/delivered-car-by-dealer", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDate, string? buPattern, bool? dataWH) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var asOfEnd = asOf.AddDays(1).AddTicks(-1);
            var monthN = new DateTime(asOf.Year, asOf.Month, 1);
            var monthN1 = monthN.AddMonths(-1);
            var monthN2 = monthN.AddMonths(-2);
            var yearStart = new DateTime(asOf.Year, 1, 1);

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.BUCode }).ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToList();

            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.AreaCode }).ToListAsync();
            var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync();
            var areaMap = areas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? g.First().AreaCode, StringComparer.OrdinalIgnoreCase);

            string AreaOf(string? prov)
            {
                if (string.IsNullOrWhiteSpace(prov)) return "";
                if (!provMap.TryGetValue(prov, out var ac) || string.IsNullOrWhiteSpace(ac)) return "";
                return areaMap.TryGetValue(ac, out var r) && !string.IsNullOrWhiteSpace(r) ? r : ac;
            }

            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && (c.CreatedDate == null || c.CreatedDate <= asOfEnd)
                && (c.CarCancelDate == null || c.CarCancelDate > asOfEnd)).AsNoTracking().ToListAsync())
                .Where(c => c.DealerCode != null && dealerSet.Contains(c.DealerCode))
                .ToList();

            var dods = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")).AsNoTracking().ToListAsync();
            var soldCarIds = (await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                     join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")) on f.DealId equals d.Id
                                     where (f.DeliveryDate ?? d.DealDate) <= asOfEnd
                                     select f.CarId).AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var outInMonth = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate >= monthN && d.DeliveryOutDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outInYear = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate >= yearStart && d.DeliveryOutDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var activeOuted = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dealerReceived = dods.Where(d => d.ConfirmStatus == "F" && d.DeliveryEndDate != null && d.DeliveryEndDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // BO Free N / N-1 / N-2 từ các đơn hàng đã duyệt còn thiếu xe chưa map VIN
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.Status == "A2").AsNoTracking().ToListAsync();
            var orderLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mappedPerSo = cars.Where(c => !string.IsNullOrWhiteSpace(c.SOCode))
                .GroupBy(c => c.SOCode!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            int UnmappedBoForDealer(string dCode, DateTime monthStart)
            {
                var nextM = monthStart.AddMonths(1);
                var sos = orders.Where(o => o.DealerCode.Equals(dCode, StringComparison.OrdinalIgnoreCase)
                    && (o.OrderMonth ?? o.CreatedAt) >= monthStart && (o.OrderMonth ?? o.CreatedAt) < nextM).ToList();
                int bo = 0;
                foreach (var o in sos)
                {
                    var req = orderLines.Where(l => l.SalesOrderId == o.Id).Sum(l => l.ApprovedQuantity ?? l.RequestedQuantity);
                    var mapped = mappedPerSo.TryGetValue(o.SoCode, out var mc) ? mc : 0;
                    if (req > mapped) bo += (req - mapped);
                }
                return bo;
            }

            var detailList = new List<object>();
            var items = dealers.Select(d =>
            {
                var dCars = cars.Where(c => (c.DealerCode ?? "").Equals(d.DealerCode, StringComparison.OrdinalIgnoreCase)).ToList();
                var mtd = dCars.Count(c => outInMonth.Contains(c.CarId ?? c.VIN));
                var ytd = dCars.Count(c => outInYear.Contains(c.CarId ?? c.VIN));
                var dlrStock = dCars.Count(c => dealerReceived.Contains(c.CarId ?? c.VIN) && !soldCarIds.Contains(c.CarId ?? c.VIN));
                var boMapVin = dCars.Count(c => !string.IsNullOrWhiteSpace(c.VIN) && !activeOuted.Contains(c.CarId ?? c.VIN));
                var boFreeN2 = UnmappedBoForDealer(d.DealerCode, monthN2);
                var boFreeN1 = UnmappedBoForDealer(d.DealerCode, monthN1);
                var boFreeN = UnmappedBoForDealer(d.DealerCode, monthN);
                var boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN;
                var stockAndBo = dlrStock + boTotal;
                var dpDlvAndMapped = mtd + boMapVin;
                var dpYtdAndBo = ytd + boTotal;

                foreach (var c in dCars)
                {
                    var k = c.CarId ?? c.VIN;
                    detailList.Add(new
                    {
                        CCDealerCode = d.DealerCode,
                        DealerName = d.DealerName,
                        MPVAREACODE = AreaOf(d.ProvinceCode),
                        c.VIN, c.ModelCode, c.SpecCode, c.ColorCode,
                        InMonth = outInMonth.Contains(k) ? 1 : 0,
                        InYear = outInYear.Contains(k) ? 1 : 0,
                        InStock = (dealerReceived.Contains(k) && !soldCarIds.Contains(k)) ? 1 : 0,
                        BoMapVin = !activeOuted.Contains(k) ? 1 : 0
                    });
                }

                return new
                {
                    CCDEALERCODE = d.DealerCode,
                    DEALERNAME = d.DealerName,
                    MPVAREACODE = AreaOf(d.ProvinceCode),
                    Z_CAR_DLV_INMONTH = mtd,
                    Z_CAR_DLV_INYEAR = ytd,
                    Z_CAR_DEALERINSTOCK = dlrStock,
                    Z_CAR_BO_MAPVIN = boMapVin,
                    Z_CAR_BO_FREEN2 = boFreeN2,
                    Z_CAR_BO_FREEN1 = boFreeN1,
                    Z_CAR_BO_FREEN = boFreeN,
                    Z_CAR_BO = boTotal,
                    Z_CAR_DLSINSTOCKANDBO = stockAndBo,
                    FIELD_DP_DELIVERED_AND_MAPPED = dpDlvAndMapped,
                    FIELD_DP_YTD_AND_BO = dpYtdAndBo
                };
            })
            .Where(x => x.Z_CAR_DLV_INYEAR + x.Z_CAR_DEALERINSTOCK + x.Z_CAR_BO > 0)
            .OrderBy(x => x.MPVAREACODE).ThenBy(x => x.CCDEALERCODE).ToList();

            return Results.Ok(new { asOfDate = asOf, dataWH = dataWH ?? false, count = items.Count, items, detail = detailList });
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmDMS40_CT_DealerContract — Hợp đồng điện tử Đại lý DMS40
        //     (DMS40_CT_DealerContract + DMS40_CT_DealerContractDetail)
        // =========================================================================
        app.MapGet("/api/sales/dms40-dealer-contracts/payment-types", async (AppDbContext db, ITenantContext t, string? flagTCG) =>
        {
            var pts = await db.PaymentTermMsts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.DCPType).AsNoTracking().ToListAsync();
            if (flagTCG != "1")
                pts = pts.Where(p => !string.Equals(p.DCPType, "TCG.BL", StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(new { count = pts.Count, items = pts.Select(p => new { p.DCPType, p.DCPTypeName, p.PaymentDueDays, p.GuaranteeDueDays }) });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-dealer-contracts/search-cars", async (
            AppDbContext db, ITenantContext t, string? dcpType, string? dealerCode, string? soCode, string? vin) =>
        {
            var dcp = (dcpType ?? "").Trim().ToUpperInvariant();
            string assemblyFilter = dcp switch
            {
                "CBU.BL" or "CBU.LC" or "CBU" => "CBU",
                "CKD.BL" or "CKD.LC" or "CKD" => "CKD",
                _ => ""
            };

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1")).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                cars = cars.Where(c => string.Equals(c.DealerCode, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(soCode))
                cars = cars.Where(c => (c.SOCode ?? "").Contains(soCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(vin))
                cars = cars.Where(c => c.VIN.Contains(vin.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.CarId != null).AsNoTracking().ToListAsync();
            var sos = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(o => o.Id);
            var cancelledContracts = (await db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId && x.DlrCtrStatus == "C").Select(x => x.DlrCtrNo).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var items = cars
                .Where(c => string.IsNullOrWhiteSpace(c.DlrCtrNo) || (c.FlagDealerContractDMS40 == "1" && cancelledContracts.Contains(c.DlrCtrNo!)))
                .Select(c =>
                {
                    var key = c.CarId ?? c.VIN;
                    specs.TryGetValue(c.SpecCode ?? "", out var sp);
                    models.TryGetValue(c.ModelCode ?? "", out var modName);
                    var col = colors.FirstOrDefault(x => x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode);
                    var sl = soLines.FirstOrDefault(l => string.Equals(l.CarId, key, StringComparison.OrdinalIgnoreCase) || string.Equals(l.CarId, c.VIN, StringComparison.OrdinalIgnoreCase));
                    SalesOrder? so = sl != null && sos.TryGetValue(sl.SalesOrderId, out var o) ? o : null;

                    return new
                    {
                        SOCode = so?.SoCode ?? c.SOCode ?? "",
                        OSOSOTYPE = so?.OrderType ?? "",
                        OSODAPPROVEDDATE = sl?.ApprovedDate ?? so?.ApprovedDate,
                        CarID = key,
                        VIN = c.VIN,
                        DealerCode = c.DealerCode ?? "",
                        MODEL_CODE = c.ModelCode ?? "",
                        MODEL_NAME = modName ?? "",
                        Spec_Code = c.SpecCode ?? "",
                        Spec_Desc = sp?.SpecDesc ?? "",
                        Color_Code = c.ColorCode ?? "",
                        COLOR_INT_EXT_VN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : (c.ColorCode ?? ""),
                        COLOR_INT_EXT_EN = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : (c.ColorCode ?? ""),
                        UnitPriceActual = c.UnitPriceActual ?? sl?.UnitPriceInit ?? sl?.UnitPrice ?? 0m,
                        Assembly_Status = sp?.AssemblyStatus ?? "CKD",
                        NumberOfSeats = sp?.NumberOfSeats ?? 5,
                        OriginNo = sp?.AssemblyStatus == "CBU" ? (sp.OriginNo ?? "Indonesia") : "Việt Nam",
                        ProductionYear = c.VINYear ?? c.ProductionYearActual ?? DateTime.Now.Year.ToString()
                    };
                })
                .Where(x => string.IsNullOrEmpty(assemblyFilter) || string.Equals(x.Assembly_Status, assemblyFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-dealer-contracts", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? status, string? q) =>
        {
            var qy = db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.DlrCtrStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                qy = qy.Where(c => c.DlrCtrNo.ToUpper().Contains(k) || c.DealerCode.ToUpper().Contains(k));
            }
            var list = await qy.OrderByDescending(c => c.Id).Take(200).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = list.Count, items = list });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-dealer-contracts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            var lines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).AsNoTracking().ToListAsync();
            var carIds = lines.Select(l => l.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (carIds.Contains(v.VIN) || (v.CarId != null && carIds.Contains(v.CarId)))).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.CarId != null && carIds.Contains(l.CarId)).AsNoTracking().ToListAsync();
            var sos = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(o => o.Id);

            var enrichedLines = lines.Select((l, idx) =>
            {
                var car = cars.FirstOrDefault(v => string.Equals(v.CarId ?? v.VIN, l.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(v.VIN, l.CarId, StringComparison.OrdinalIgnoreCase));
                CarSpec? sp = car?.SpecCode != null && specs.TryGetValue(car.SpecCode, out var s) ? s : null;
                var modName = car?.ModelCode != null && models.TryGetValue(car.ModelCode, out var mn) ? mn : "";
                var col = car != null ? colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == car.ColorCode) : null;
                var sl = soLines.FirstOrDefault(x => string.Equals(x.CarId, l.CarId, StringComparison.OrdinalIgnoreCase));
                SalesOrder? so = sl != null && sos.TryGetValue(sl.SalesOrderId, out var o) ? o : null;

                return new
                {
                    Index = idx + 1,
                    SOCode = so?.SoCode ?? car?.SOCode ?? "",
                    OSOSOTYPE = so?.OrderType ?? "",
                    OSODAPPROVEDDATE = l.ApprovedDate ?? sl?.ApprovedDate,
                    CarID = l.CarId,
                    MODEL_CODE = car?.ModelCode ?? "",
                    MODEL_NAME = modName,
                    Spec_Code = car?.SpecCode ?? "",
                    Spec_Desc = sp?.SpecDesc ?? "",
                    Color_Code = car?.ColorCode ?? "",
                    COLOR_INT_EXT_VN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : (car?.ColorCode ?? ""),
                    COLOR_INT_EXT_EN = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : (car?.ColorCode ?? ""),
                    l.UnitPrice,
                    Assembly_Status = sp?.AssemblyStatus ?? "",
                    NumberOfSeats = sp?.NumberOfSeats,
                    l.OriginNo,
                    ProductionYear = l.ProductionYear,
                    l.Remark,
                    l.DlrCtrStatusDtl
                };
            }).ToList();

            return Results.Ok(new { header = c, lines = enrichedLines });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/save", async (
            SalesDms40ContractSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.DlrCtrNo) ? "DLC40" + now.ToString("yyMMddHHmmss") : dto.DlrCtrNo.Trim().ToUpperInvariant();
            var existing = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == no);

            if (existing != null && (existing.DlrSignStatus != "P" || existing.DlrCtrStatus != "NS"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_InvalidDlrSignStatus", message = "Hợp đồng đã ký/duyệt, không thể sửa hoặc xóa." });

            if (dto.FlagIsDelete == "1")
            {
                if (existing == null) return Results.Ok(new { dlrCtrNo = no, deleted = 0 });
                var dead = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == existing.DlrCtrNo).ToListAsync();
                db.DmsDealerContractDtls.RemoveRange(dead);
                db.DmsDealerContracts.Remove(existing);
                await db.SaveChangesAsync();
                return Results.Ok(new { dlrCtrNo = no, deleted = 1 });
            }

            var dcp = (dto.DCPType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(dcp))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_InvalidPaymentType", message = "Chưa chọn phương thức thanh toán!" });
            var dcpRow = await db.PaymentTermMsts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.DCPType == dcp);
            if (dcpRow == null || dcpRow.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_InvalidPaymentType", message = $"Phương thức thanh toán '{dcp}' không tồn tại hoặc ngừng hiệu lực." });

            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(dealerCode))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = "Cần mã đại lý." });
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            if (dealer == null)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Đại lý '{dealerCode}' không tồn tại." });
            if (dealer.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerInvalidFlagActive", message = $"Đại lý '{dealerCode}' đã ngừng hoạt động." });

            var linesIn = dto.Lines ?? new List<SalesDms40ContractLineDto>();
            if (linesIn.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_DMS40_CT_DealerContractDetailTblNotFound", message = "Lưới danh sách xe trống!" });

            var built = new List<DmsDealerContractDtl>();
            string? pmTermNo = null;
            PaymentTerm? pmTerm = null;
            string? firstSoType = null;
            DateTime? maxApprovedDate = null;
            var seenCarIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var l in linesIn)
            {
                if (string.IsNullOrWhiteSpace(l.CarId))
                    return Results.BadRequest(new { error = "MSG_WARNING_EMPTY_VALUE", message = "Dòng xe thiếu CarId." });
                if (string.IsNullOrWhiteSpace(l.OriginNo))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_InvalidValue", message = "Chưa nhập xuất xứ!" });
                if ((l.Remark ?? "").Length > 400)
                    return Results.BadRequest(new { error = "MSG_WARNING_REMARK", message = "Ghi chú không được vượt quá 400 ký tự." });
                var prodYear = l.ProductionYear ?? now.Year;
                if (prodYear <= 0)
                    return Results.BadRequest(new { error = "MSG_WARNING_NOT_NUMERIC", message = "Năm sản xuất > 0." });

                var carId = l.CarId.Trim().ToUpperInvariant();
                if (!seenCarIds.Add(carId))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_DMS40_CT_DealerContractDetailTblInvalid", message = $"Trùng mã xe '{carId}' trong hợp đồng." });

                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && (v.VIN == carId || v.CarId == carId));
                if (car == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarCarIdNotFound", message = $"Xe '{carId}' không tồn tại." });
                if (!string.IsNullOrWhiteSpace(car.DealerCode) && !string.Equals(car.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarDealerAccessDeny", message = $"Xe '{carId}' thuộc đại lý '{car.DealerCode}', không phải '{dealerCode}'." });

                // Guard xe đã thuộc hợp đồng khác chưa hủy
                var otherDtl = await (from d in db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId && x.CarId.ToUpper() == carId && x.DlrCtrNo.ToUpper() != no)
                                      join h in db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId && x.DlrCtrStatus != "C") on d.DlrCtrNo equals h.DlrCtrNo
                                      select d.DlrCtrNo).FirstOrDefaultAsync();
                if (otherDtl != null)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_ExistDlrCtrNo", message = $"Xe '{carId}' đã thuộc hợp đồng '{otherDtl}'." });
                if (!string.IsNullOrWhiteSpace(car.DlrCtrNo) && !string.Equals(car.DlrCtrNo, no, StringComparison.OrdinalIgnoreCase))
                {
                    var carCtr = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == car.DlrCtrNo.ToUpper());
                    if (carCtr == null || carCtr.DlrCtrStatus != "C")
                        return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_ExistDlrCtrNo", message = $"Xe '{carId}' đã gắn vào hợp đồng '{car.DlrCtrNo}'." });
                }

                var soLine = await db.SalesOrderLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.CarId == carId || x.CarId == car.VIN || (car.CarId != null && x.CarId == car.CarId)));
                if (soLine == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_OrdSOCodeNotFound", message = $"Xe '{carId}' chưa có dòng đơn bán (Ord_SalesOrderDetail)." });

                var so = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == soLine.SalesOrderId);
                var soType = so?.OrderType ?? "";
                if (firstSoType == null) firstSoType = soType;
                else if (!string.Equals(firstSoType, soType, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_InvalidOneSOType", message = $"Các xe trong hợp đồng phải cùng loại đơn hàng ('{firstSoType}' vs '{soType}')." });

                if (soLine.ApprovedDate != null && (maxApprovedDate == null || soLine.ApprovedDate.Value > maxApprovedDate.Value))
                    maxApprovedDate = soLine.ApprovedDate.Value;

                var eff = soLine.ApprovedDate ?? now;
                var dtlTermNos = await db.PaymentTermDetails.Where(d => d.OrgId == t.OrgId && d.ModelCode == car.ModelCode).Select(d => d.PMTermNo).Distinct().ToListAsync();
                var terms = await db.PaymentTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                    && x.EffectiveDateFrom <= eff && x.EffectiveDateTo >= eff
                    && (x.ModelCode == car.ModelCode || dtlTermNos.Contains(x.PMTermNo))).ToListAsync();
                if (terms.Count != 1)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_InvalidPaymentTerm", message = $"Xe '{carId}' (model '{car.ModelCode}') phải khớp đúng 1 điều khoản thanh toán hiệu lực (tìm thấy {terms.Count})." });

                if (pmTermNo == null) { pmTermNo = terms[0].PMTermNo; pmTerm = terms[0]; }
                else if (pmTermNo != terms[0].PMTermNo)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_Input_PaymentTermNotMatch", message = $"Xe '{carId}' có điều khoản thanh toán '{terms[0].PMTermNo}' khác '{pmTermNo}'." });

                built.Add(new DmsDealerContractDtl
                {
                    OrgId = t.OrgId,
                    DlrCtrNo = no,
                    CarId = carId,
                    OriginNo = l.OriginNo.Trim(),
                    ProductionYear = prodYear,
                    UnitPrice = l.UnitPrice ?? car.UnitPriceActual ?? 0m,
                    ApprovedDate = soLine.ApprovedDate,
                    DlrCtrStatusDtl = "NS",
                    FlagDepositPmt = pmTerm?.FlagDepositPmt ?? "0",
                    Remark = (l.Remark ?? "").Trim(),
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            var c = existing ?? new DmsDealerContract { OrgId = t.OrgId, DlrCtrNo = no };
            c.DealerCode = dealerCode;
            c.DCPType = dcp;
            c.ContractDate = maxApprovedDate?.Date ?? now.Date;
            c.TotalAmount = built.Sum(x => x.UnitPrice);
            c.FlagDlrCtrAdjust = existing?.FlagDlrCtrAdjust ?? "0";
            c.DlrSignStatus = "P";
            c.HTCSignStatus = "P";
            c.DlrCtrStatus = "NS";
            c.Remark = dto.Remark != null ? dto.Remark.Trim() : (existing?.Remark ?? "");
            c.CreateDTime ??= now;
            c.CreateBy ??= who;
            c.LUDTime = now;
            c.LUBy = who;
            c.PMTermNo = pmTermNo ?? existing?.PMTermNo;
            c.DepositPercent = pmTerm?.DepositPercent ?? existing?.DepositPercent;
            c.GuaranteePercent = pmTerm?.GuaranteePercent ?? existing?.GuaranteePercent;
            c.GuaranteeDays = pmTerm?.GuaranteeDays ?? existing?.GuaranteeDays;
            c.DepositDutyEndDays = pmTerm?.DepositDutyEndDays ?? existing?.DepositDutyEndDays;
            c.GuaranteeEndDays = pmTerm?.GuaranteeEndDays ?? existing?.GuaranteeEndDays;
            c.LogLUDateTime = now;
            c.LogLUBy = who;
            if (existing == null) db.DmsDealerContracts.Add(c);

            var oldLines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
            if (oldLines.Count > 0) db.DmsDealerContractDtls.RemoveRange(oldLines);
            db.DmsDealerContractDtls.AddRange(built);
            await db.SaveChangesAsync();

            return Results.Ok(new { dlrCtrNo = c.DlrCtrNo, c.DealerCode, c.DCPType, c.ContractDate, c.TotalAmount, c.DlrCtrStatus, lines = built.Count });
        }).RequireAuthorization();

        app.MapSalesModuleWave2Endpoints();
        app.MapSalesModuleWave3Endpoints();
        app.MapSalesModuleWave4Endpoints();
        app.MapSalesModuleWave5Endpoints();
        app.MapSalesModuleWave6Endpoints();
        app.MapSalesModuleWave7Endpoints();

        return app;
    }

    private static async Task<Dictionary<string, decimal>> ComputePaymentTotalsAsync(
        AppDbContext db, Guid orgId, List<string> carIds, string[] statuses, bool depositOnly)
    {
        if (carIds.Count == 0) return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var set = carIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var q = from d in db.PmtPaymentDetails.Where(x => x.OrgId == orgId && x.CarId != null)
                join h in db.PmtPayments.Where(x => x.OrgId == orgId && statuses.Contains(x.PaymentStatus))
                    on d.PaymentNo equals h.PaymentNo
                select new { d.CarId, d.GuaranteeNo, Amount = d.AmountTotal ?? d.Amount ?? 0m };
        var rows = await q.AsNoTracking().ToListAsync();
        return rows
            .Where(r => r.CarId != null && set.Contains(r.CarId))
            .Where(r => !depositOnly || string.IsNullOrWhiteSpace(r.GuaranteeNo))
            .GroupBy(r => r.CarId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount), StringComparer.OrdinalIgnoreCase);
    }

    private static string Q(bool isPg, string ident) => isPg ? $"\"{ident}\"" : $"\"{ident}\"";

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    private static DateTime ParseDt(object? val)
    {
        if (val is DateTime dt) return dt;
        if (val != null && DateTime.TryParse(val.ToString(), out var parsed)) return parsed;
        return DateTime.MinValue;
    }

    private static async Task EnsureSalesTablesAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        var key = conn.ConnectionString ?? "";
        if (EnsuredConnections.Contains(key)) return;

        await SchemaLock.WaitAsync();
        try
        {
            if (EnsuredConnections.Contains(key)) return;
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var ddl = pg
                ? new[]
                {
                    "CREATE TABLE IF NOT EXISTS public.\"MstDealerTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealerType\" text NOT NULL DEFAULT '', \"DealerTypeName\" text NOT NULL DEFAULT '', \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"MstContractUpdateTypes\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"ContractUpdateType\" text NOT NULL DEFAULT '', \"ContractUpdateTypeName\" text NOT NULL DEFAULT '', \"LogLUDateTime\" timestamp NULL, \"LogLUBy\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealNo\" text NOT NULL DEFAULT '', \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL, \"CtmCareFlag\" text NULL, \"CtmCareFlagOLD\" text NULL, \"CustomerCodeBuyer\" text NULL, \"BuyerName\" text NULL, \"CustomerCodeHolder\" text NULL, \"HolderName\" text NULL, \"CustomerCodeDriver\" text NULL, \"DriverName\" text NULL, \"CustomerCodeBuyerOLD\" text NULL, \"BuyerNameOLD\" text NULL, \"CustomerCodeHolderOLD\" text NULL, \"HolderNameOLD\" text NULL, \"CustomerCodeDriverOLD\" text NULL, \"DriverNameOLD\" text NULL, \"SalesType\" text NULL, \"SalesTypeOLD\" text NULL, \"FlagDel\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealDetailUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealNo\" text NOT NULL DEFAULT '', \"CarId\" text NOT NULL DEFAULT '', \"DealDate\" text NULL, \"DealDateOLD\" text NULL, \"PlateNo\" text NULL, \"PlateNoOLD\" text NULL, \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealAttachFileUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"DealNo\" text NOT NULL DEFAULT '', \"DlsFileName\" text NULL, \"DlsFileNameOLD\" text NULL, \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL)",
                    "CREATE TABLE IF NOT EXISTS public.\"SalesDealerCustomerUpds\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CustomerCode\" text NOT NULL DEFAULT '', \"UpdDTime\" timestamp NOT NULL DEFAULT now(), \"UpdBy\" text NULL, \"FullName\" text NULL, \"FullNameOLD\" text NULL, \"FullNameEN\" text NULL, \"FullNameENOLD\" text NULL, \"Address\" text NULL, \"AddressOLD\" text NULL, \"Gender\" text NULL, \"GenderOLD\" text NULL, \"PhoneNo\" text NULL, \"PhoneNoOLD\" text NULL, \"TaxCode\" text NULL, \"TaxCodeOLD\" text NULL, \"ProvinceCode\" text NULL, \"ProvinceCodeOLD\" text NULL, \"CustomerBaseCode\" text NULL, \"CustomerBaseCodeOLD\" text NULL, \"DateOfBirth\" text NULL, \"DateOfBirthOLD\" text NULL, \"Email\" text NULL, \"EmailOLD\" text NULL, \"IDCardType\" text NULL, \"IDCardTypeOLD\" text NULL, \"IDCardNo\" text NULL, \"IDCardNoOLD\" text NULL, \"DistrictCode\" text NULL, \"DistrictCodeOLD\" text NULL, \"RepresentName\" text NULL, \"RepresentNameOLD\" text NULL, \"Position\" text NULL, \"PositionOLD\" text NULL, \"CusAccountBank\" text NULL, \"CusAccountBankOLD\" text NULL)"
                }
                : new[]
                {
                    "CREATE TABLE IF NOT EXISTS \"MstDealerTypes\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealerType\" TEXT NOT NULL DEFAULT '', \"DealerTypeName\" TEXT NOT NULL DEFAULT '', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"MstContractUpdateTypes\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"ContractUpdateType\" TEXT NOT NULL DEFAULT '', \"ContractUpdateTypeName\" TEXT NOT NULL DEFAULT '', \"LogLUDateTime\" TEXT NULL, \"LogLUBy\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealNo\" TEXT NOT NULL DEFAULT '', \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL, \"CtmCareFlag\" TEXT NULL, \"CtmCareFlagOLD\" TEXT NULL, \"CustomerCodeBuyer\" TEXT NULL, \"BuyerName\" TEXT NULL, \"CustomerCodeHolder\" TEXT NULL, \"HolderName\" TEXT NULL, \"CustomerCodeDriver\" TEXT NULL, \"DriverName\" TEXT NULL, \"CustomerCodeBuyerOLD\" TEXT NULL, \"BuyerNameOLD\" TEXT NULL, \"CustomerCodeHolderOLD\" TEXT NULL, \"HolderNameOLD\" TEXT NULL, \"CustomerCodeDriverOLD\" TEXT NULL, \"DriverNameOLD\" TEXT NULL, \"SalesType\" TEXT NULL, \"SalesTypeOLD\" TEXT NULL, \"FlagDel\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealDetailUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealNo\" TEXT NOT NULL DEFAULT '', \"CarId\" TEXT NOT NULL DEFAULT '', \"DealDate\" TEXT NULL, \"DealDateOLD\" TEXT NULL, \"PlateNo\" TEXT NULL, \"PlateNoOLD\" TEXT NULL, \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealAttachFileUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"DealNo\" TEXT NOT NULL DEFAULT '', \"DlsFileName\" TEXT NULL, \"DlsFileNameOLD\" TEXT NULL, \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL)",
                    "CREATE TABLE IF NOT EXISTS \"SalesDealerCustomerUpds\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CustomerCode\" TEXT NOT NULL DEFAULT '', \"UpdDTime\" TEXT NOT NULL, \"UpdBy\" TEXT NULL, \"FullName\" TEXT NULL, \"FullNameOLD\" TEXT NULL, \"FullNameEN\" TEXT NULL, \"FullNameENOLD\" TEXT NULL, \"Address\" TEXT NULL, \"AddressOLD\" TEXT NULL, \"Gender\" TEXT NULL, \"GenderOLD\" TEXT NULL, \"PhoneNo\" TEXT NULL, \"PhoneNoOLD\" TEXT NULL, \"TaxCode\" TEXT NULL, \"TaxCodeOLD\" TEXT NULL, \"ProvinceCode\" TEXT NULL, \"ProvinceCodeOLD\" TEXT NULL, \"CustomerBaseCode\" TEXT NULL, \"CustomerBaseCodeOLD\" TEXT NULL, \"DateOfBirth\" TEXT NULL, \"DateOfBirthOLD\" TEXT NULL, \"Email\" TEXT NULL, \"EmailOLD\" TEXT NULL, \"IDCardType\" TEXT NULL, \"IDCardTypeOLD\" TEXT NULL, \"IDCardNo\" TEXT NULL, \"IDCardNoOLD\" TEXT NULL, \"DistrictCode\" TEXT NULL, \"DistrictCodeOLD\" TEXT NULL, \"RepresentName\" TEXT NULL, \"RepresentNameOLD\" TEXT NULL, \"Position\" TEXT NULL, \"PositionOLD\" TEXT NULL, \"CusAccountBank\" TEXT NULL, \"CusAccountBankOLD\" TEXT NULL)"
                };

            foreach (var sql in ddl)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync();
            }

            EnsuredConnections.Add(key);
        }
        finally
        {
            SchemaLock.Release();
        }
    }
}

public record SalesSupportLogDto(
    int SupportType, string? DealNo, string? CarId = null,
    string? CtmCareFlag = null, string? CtmCareFlagOLD = null,
    string? CustomerCodeBuyer = null, string? BuyerName = null,
    string? CustomerCodeHolder = null, string? HolderName = null,
    string? CustomerCodeDriver = null, string? DriverName = null,
    string? CustomerCodeBuyerOLD = null, string? BuyerNameOLD = null,
    string? CustomerCodeHolderOLD = null, string? HolderNameOLD = null,
    string? CustomerCodeDriverOLD = null, string? DriverNameOLD = null,
    string? SalesType = null, string? SalesTypeOLD = null,
    string? DealDate = null, string? DealDateOLD = null,
    string? DlsFileName = null, string? DlsFileNameOLD = null,
    string? PlateNo = null, string? PlateNoOLD = null,
    string? FlagDel = null,
    string? CustomerCode = null,
    string? FullName = null, string? FullNameOLD = null,
    string? FullNameEN = null, string? FullNameENOLD = null,
    string? Address = null, string? AddressOLD = null,
    string? Gender = null, string? GenderOLD = null,
    string? PhoneNo = null, string? PhoneNoOLD = null,
    string? TaxCode = null, string? TaxCodeOLD = null,
    string? ProvinceCode = null, string? ProvinceCodeOLD = null,
    string? CustomerBaseCode = null, string? CustomerBaseCodeOLD = null,
    string? DateOfBirth = null, string? DateOfBirthOLD = null,
    string? Email = null, string? EmailOLD = null,
    string? IDCardType = null, string? IDCardTypeOLD = null,
    string? IDCardNo = null, string? IDCardNoOLD = null,
    string? DistrictCode = null, string? DistrictCodeOLD = null,
    string? RepresentName = null, string? RepresentNameOLD = null,
    string? Position = null, string? PositionOLD = null,
    string? CusAccountBank = null, string? CusAccountBankOLD = null);

public record ContractCancelTypeItemDto(string? ContractUpdateType, string? ContractUpdateTypeName, string? Action = "SAVE");
public record ContractCancelTypeBatchDto(string? ContractUpdateType = null, string? ContractUpdateTypeName = null, string? Action = null, List<ContractCancelTypeItemDto>? Items = null);

public record DealerTypeItemDto(string? DealerType, string? DealerTypeName, string? Action = "SAVE");
public record DealerTypeBatchDto(string? DealerType = null, string? DealerTypeName = null, string? Action = null, List<DealerTypeItemDto>? Items = null);

public record DealerDlvCheckItemDto(string? ItemGroup, string? ItemCode, string? TStatus);
public record DealerDlvConfirmDto(string? TPlateNo, string? TDriverId, string? TDriverName, DateTime? DlvEndDate, string? TRemark, string? TGPSDvStatus, string? CurrentDealerCode = null, List<DealerDlvCheckItemDto>? Checklist = null);

public record SalesDms40ContractLineDto(string? CarId, string? OriginNo, double? ProductionYear, decimal? UnitPrice, string? Remark);
public record SalesDms40ContractSaveDto(string? FlagIsDelete, string? DlrCtrNo, string? DealerCode, string? DCPType, string? Remark, List<SalesDms40ContractLineDto>? Lines);
