using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Modules.Sales;

/// <summary>In PLHĐ và lấy tệp cần ký số của `FrmMngDMS40_CT_DealerContractHtc`.</summary>
public static class DealerContractAppendixEndpoints
{
    public static void MapDealerContractAppendixEndpoints(this WebApplication app)
    {
        // `btnPrint_Click` (:2048): in ở mọi trạng thái, mẫu theo DCPType.
        app.MapGet("/api/sales/dms40-dealer-contracts/{no}/plhd.pdf", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode);
            if (denied != null) return denied;

            var (pdf, error) = await DealerContractAppendix.CreateAsync(db, t.OrgId, c);
            return pdf == null
                ? Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Print", message = error })
                : Results.File(pdf, "application/pdf", Dms40DealerContractPdf.FileName(c.DlrCtrNo));
        }).RequireAuthorization();

        // Tệp HTC phải ký trước khi gọi htc-approve2: HĐ điều chỉnh thì sinh mới, HĐ thường thì là tệp đại lý đã ký.
        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/htc-sign-file", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            if (c.DlrSignStatus != (c.FlagDlrCtrAdjust == "1" ? "P" : "A") || c.HTCSignStatus != "A1" || c.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCSign", message = $"Hợp đồng '{c.DlrCtrNo}' không hợp lệ!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var (file, error) = await DealerContractSigner.PrepareAsync(db, t.OrgId, c, who);
            if (file == null)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCSign", message = error });
            await db.SaveChangesAsync();
            return Results.File(file.Content!, "application/pdf", file.FileName);
        }).RequireAuthorization();
    }
}
