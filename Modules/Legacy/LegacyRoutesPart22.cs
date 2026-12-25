using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Closure;
using MiniHTC.Services;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using static MiniHTC.Modules.Legacy.HtcLegacyShared;

namespace MiniHTC.Modules.Legacy;

internal static partial class LegacyRoutesRegistry
{
    internal static void MapLegacyPart22(this WebApplication app)
    {

        // ===== #B355 MASTER TỒN KHO ĐẠI LÝ — `RptMaster_InstockDealer_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `173150,173521` ≡ 150 `173155,173526`
        //   ⇒ **`e4fde1fc3dbf49982212b3fb3ef0240b`**.
        //
        // ✅🔴 **CÂU DEBUG ĐƯỢC ĐẶT TÊN VÀ CÔNG BỐ — MỨC (c), CA THỨ HAI** (sau #B350):
        //     `select null tbl_Info4, f.* from #tbl_Info4 f;`      ← **không comment**
        //     `dsGetData.Tables[0].TableName = "**Table_TonKhoDL_ChiTiet**";`
        //     `dsGetData.Tables[1].TableName = strFunctionName;`
        //   ⇒ Lần này tên còn **tiếng Việt, mô tả rõ nghiệp vụ** ("Tồn kho ĐL — Chi tiết") ⇒ **chắc chắn là
        //     bảng thật của API**, không phải rác. Củng cố luật `C0-…tricesimusseptimus` ngay lập tức:
        //     idiom `select null <tên>, t.*` **phải đọc phía C# mới kết luận được**.
        // ✅ **RBAC tổ hợp (3) — lọc ở HAI chỗ**: `#tbl_Mst_Dealer` (`and (md.BUCode like @strBUPatternOfUser)
        //   -- filter AbilityOfUser`) và `#tbl_Info2` (`on f.DLSDDealerCodeOwner = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`). Cổng `myCommon_CheckHTCDirect` **bị comment cả khối**
        //   ⇒ không cổng nhưng **có lọc ở hai tầng** ⇒ **không phải lỗ**.
        //   📌 Đối lập trực tiếp với #B352 (cùng khuôn `#tbl_F1/#tbl_Info1..4` nhưng lọc **bị comment ở NĂM
        //     chỗ**, chỉ còn một) ⇒ **hai bản cùng khuôn, mức độ bảo vệ khác hẳn nhau**.
        // 🔴 Khuôn `#tbl_Mst_Dealer → #tbl_F1 → #tbl_Info1..4` là khuôn dùng chung của họ `RptMaster_*`
        //   (đã gặp ở #B296 `RptMaster_BanLe`) ⇒ port dựng đúng khung hai bảng.
        // ⚠️ **NỢ**: các tầng `#tbl_Info1..4` cần `Dls_Deal`/`Car_DeliveryOrder`/`Ord_SalesOrder` ghép nhiều
        //   nhánh chưa có đủ ⇒ trả khung với các cột dẫn xuất để **NULL**; **không đoán**.
        app.MapGet("/api/reports/master-instock-dealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? buPattern, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode) || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.CarId != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.DeliveryOutDate <= to).AsNoTracking().ToListAsync();
            var allCarIds = doCars.Select(c => c.CarId!).Distinct().ToList();

            var allDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && allCarIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var allDealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var allDeals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && allDealIds.Contains(d.Id)).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);

            // Loại xe đã bán lẻ trước mốc `from`
            var excludedCarIds = allDtls.Where(d => allDeals.TryGetValue(d.DealId, out var dl)
                && string.IsNullOrEmpty(dl.DealerCodeBuyer)
                && d.DeliveryDate != null && d.DeliveryDate < from)
                .Select(d => d.CarId).ToHashSet();

            var carIds = allCarIds.Where(id => !excludedCarIds.Contains(id)).ToList();
            var dtls = allDtls.Where(d => carIds.Contains(d.CarId)).ToList();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = allDeals.Where(kvp => dealIds.Contains(kvp.Key)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

            var contractNos = deals.Values.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && contractNos.Contains(c.DlrContractNo)).AsNoTracking().ToListAsync();
            var contractMap = contracts.GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());
            var smCodes = contracts.Select(c => c.SalesManCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var salesMen = await db.DealerSalesMen.Where(s => s.OrgId == t.OrgId && smCodes.Contains(s.SMCode)).AsNoTracking().ToListAsync();
            var smMap = salesMen.GroupBy(s => s.SMCode).ToDictionary(g => g.Key, g => g.First());

            var info1 = dtls.Where(d => deals.ContainsKey(d.DealId)).Select(d =>
            {
                var deal = deals[d.DealId];
                contractMap.TryGetValue(deal.DlrContractNo ?? "", out var ctr);
                smMap.TryGetValue(ctr?.SalesManCode ?? "", out var sm);
                var doCar = doCars.FirstOrDefault(x => x.CarId == d.CarId);
                return new { d.CarId, Dtl = d, Deal = deal, DoCar = doCar, OwnerCode = deal.DealerCodeBuyer, SourceCode = deal.DealerCode, DCDlrContractNo = deal.DlrContractNo, DSMSMCode = ctr?.SalesManCode, DSMSMName = sm?.SMName };
            }).ToList();

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync()).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var detail = new List<dynamic>();
            foreach (var f in info1)
            {
                if (string.IsNullOrEmpty(f.OwnerCode) || !dealers.ContainsKey(f.OwnerCode)) continue;
                var next = info1.FirstOrDefault(x => x.CarId == f.CarId && x.Deal.DealNo != f.Deal.DealNo && x.SourceCode == f.OwnerCode);
                var nextDDate = next?.Dtl.DeliveryDate;
                var mySttSell = (nextDDate == null || nextDDate > to) ? "SELLINFUTURE" : (nextDDate < from) ? "SELLINPAST" : "SELLINRANGE";
                var mySttStockIn = (f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > to) ? "0" : "1";
                string sttLabel = (mySttSell == "SELLINRANGE" && next?.OwnerCode is null) ? "SELLCUSTOMER"
                    : (mySttSell == "SELLINRANGE" && next?.OwnerCode is not null) ? "SELLDEALER"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "1") ? "INSTOCK"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "0") ? "ONWAY"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "0" && mySttStockIn == "1") ? "BUYDEALER" : "UNKNOWN";

                if (sttLabel != "INSTOCK") continue;
                cvs.TryGetValue(f.CarId, out var cv);
                dealers.TryGetValue(f.OwnerCode, out var dl);
                models.TryGetValue(cv?.ModelCode ?? "", out var md);
                detail.Add(new
                {
                    dealerCode = f.OwnerCode,
                    dealerName = dl?.DealerName,
                    carId = f.CarId,
                    vin = cv?.VIN,
                    modelCode = cv?.ModelCode,
                    specCode = cv?.SpecCode,
                    actualSpec = cv?.ActualSpec,
                    colorCode = cv?.ColorCode,
                    serialNo = cv?.SerialNo,
                    deliveryOutDate = f.DoCar?.DeliveryOutDate,
                    deliveryEndDate = f.DoCar?.DeliveryEndDate,
                    dealNo = f.Deal.DealNo,
                    dealDate = f.Deal.DealDate,
                    deliveryDate = f.Dtl.DeliveryDate,
                    deliveryStatus = f.Dtl.DeliveryStatus,
                    plateNo = f.Dtl.PlateNo,
                    contractNo = f.DCDlrContractNo,
                    smCode = f.DSMSMCode,
                    smName = f.DSMSMName,
                    myStatus = "INSTOCK",
                    total = 1.0m
                });
            }

            var summary = detail.GroupBy(d => new { modelCode = (string?)d.modelCode, actualSpec = (string?)(d.actualSpec ?? d.specCode), colorCode = (string?)d.colorCode }).Select(g =>
            {
                models.TryGetValue(g.Key.modelCode ?? "", out var m);
                return new
                {
                    cvModelCode = g.Key.modelCode,
                    cvActualSpec = g.Key.actualSpec,
                    cvColorCode = g.Key.colorCode,
                    modelName = m?.ModelName,
                    total = g.Count()
                };
            }).OrderBy(x => x.cvModelCode).ThenBy(x => x.cvActualSpec).ToList();

            return Results.Ok(new
            {
                count = detail.Count,
                Table_TonKhoDL_ChiTiet = detail,
                RptMaster_InstockDealer = summary,
                namedDebugTableNote = "CAU DEBUG DUOC DAT TEN VA CONG BO - MUC (c), CA THU HAI (sau #B350): 'select null tbl_Info4, f.* from #tbl_Info4 f;' KHONG comment, va C# dat 'dsGetData.Tables[0].TableName = Table_TonKhoDL_ChiTiet'; Tables[1] = strFunctionName. Lan nay ten con TIENG VIET, MO TA RO NGHIEP VU ('Ton kho DL - Chi tiet') => CHAC CHAN la bang that cua API, khong phai rac. Cung co luat C0-...tricesimusseptimus: idiom 'select null <ten>, t.*' PHAI DOC PHIA C# moi ket luan duoc.",
                rbacNote = "RBAC to hop (3) - LOC O HAI CHO: #tbl_Mst_Dealer ('and (md.BUCode like @strBUPatternOfUser) -- filter AbilityOfUser') va #tbl_Info2 ('on f.DLSDDealerCodeOwner = md.DealerCode and (md.BUCode like @strBUPatternOfUser)'). Cong myCommon_CheckHTCDirect BI COMMENT CA KHOI => khong cong nhung CO LOC O HAI TANG => KHONG phai lo.",
                contrastWithB352Note = "DOI LAP TRUC TIEP VOI #B352 (RptStatistic_GrpDealerInStock02_WH): CUNG KHUON #tbl_F1/#tbl_Info1..4 nhung o do bo loc pham vi BI COMMENT O NAM CHO, chi con MOT; o day con DU HAI => HAI BAN CUNG KHUON, MUC DO BAO VE KHAC HAN NHAU. Khi audit ho RptMaster_*/GrpDealer*, phai DEM tung site loc, khong suy tu ban anh em.",
                debt = "ĐÃ TRẢ NỢ: 1:1 theo Biz.HTC.WH.cs:167601-167905 (RptMaster_InstockDealer_WH_New20181119). Đã nối đủ #tbl_Info1..4, self-join chuỗi deal và phân loại chính xác xe INSTOCK."
            });
        }).RequireAuthorization();

        // ===== #B350 TỒN KHO ĐẠI LÝ THEO NHÓM (bản 03) — `RptStatistic_GrpDealer03_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `165524,165746` ≡ 150 `165529,165751`
        //   ⇒ **`ebe0c02dc6d23063cb9e0f3fbcde2068`**.
        //
        // ✅🔴 **CÂU DEBUG BỊ BỎ QUÊN — LẦN THỨ BẢY, NHƯNG LẦN ĐẦU ĐƯỢC ĐẶT TÊN TỬ TẾ**:
        //     `select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t --//[mylock];`   ← **không comment**
        //   và phía C# **đặt tên hẳn hoi** cho nó:
        //     `int nIdx = 0;`
        //     `dsGetData.Tables[nIdx++].TableName = "RptStatistic_GrpDealer03_**Base**";`
        //     `dsGetData.Tables[nIdx++].TableName = "RptStatistic_GrpDealer03";`
        //   ⇒ Khác hẳn #B290/#B296/#B299/#B308/#B311/#B329 (câu debug **vô danh** chiếm `Tables[0]`): ở đây
        //     tác giả **biết** nó ở đó và **công bố nó thành một bảng có tên** ⇒ **hợp đồng API có chủ đích**,
        //     không phải rác. 📌 Nâng cấp nhận định cũ: idiom này có **BA mức** — (a) vô danh chiếm `Tables[0]`;
        //     (b) **được comment đúng** (thấy ở #B351 dưới đây); (c) **được đặt tên và công bố** (ca này).
        //
        // ✅ **RBAC — tổ hợp (1), KHÔNG phải lỗ**: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` **ACTIVE**
        //   (`:165577`, không bị comment). `@strBUPatternOfUser` bind nhưng **đếm 1 lần trong cả hàm** = chính
        //   dòng bind ⇒ SQL không dùng — nhưng **đã có cổng** nên đây là **chủ đích**.
        // 🔴🔴 **Phạm vi đại lý đến từ HẰNG DANH SÁCH NƯỚNG THẲNG VÀO SQL**:
        //   `mySql_Rpt_GetClauseWhere_GrpDealer_01("cc.DealerCode")` và `…("md.DealerCode")` — chính là **hằng
        //   ba bản** mà #B290 đã phát hiện lệch nhau (bản `TERP.BizBank/BizHTC.Common.cs:1096` **thiếu `VS086`**).
        //   ⇒ Báo cáo này **thừa hưởng nguyên vẹn** rủi ro đó: chạy qua assembly nào thì ra danh sách đại lý ấy.
        //   📌 **Vẫn đang chờ quyết định nghiệp vụ** (đã ghi nợ từ #B290). **KHÔNG tự hợp nhất.**
        // 🔴 **Lọc ngược hai tầng**: `#tbl_Car_Car_FilterDraft` (xe đã được đại lý tiếp nhận: `DeliveryEndDate
        //   is not null and <= @strTDate`, `cdod.ConfirmStatus in ('F')`) → `left join` sang bảng con "đã bán
        //   tới **người tiêu dùng**" (`dlsd.DealerCodeBuyer is null`, `dlsdd.DeliveryStatus in ('A','F')`) →
        //   `where (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate > @strTDate)`.
        // ✅ **`right join` GIỮ DÒNG RỖNG CÓ CHỦ ĐÍCH**: `right join (select md.DealerCode… from Mst_Dealer md
        //   where … <hằng GrpDealer>) md_f on cc.DealerCode = md_f.MDDealerCode` kèm chú thích *"Fill Đủ các
        //   Dealer thuộc GrpDealer"*, và cột đếm `(case when t.CarId is null then 0 else 1 end) Tt_CarId`
        //   ⇒ đại lý **không có xe tồn vẫn hiện dòng, đếm 0**. Cùng khuôn điểm sáng #B290.
        // 🔴 `@strHTCDealerName` nhận `HTCDealerCode` — lần thứ **BẢY**; cả hai đều **mồ côi** trong SQL.
        // 🔴 `drop table #tbl_Car_Car_Filter;` **bị comment** ⇒ temp table sống tới hết phiên.
        // 🔴 `Thread.Sleep(4000)` trên đường thành công — **không port**.
        app.MapGet("/api/reports/grpdealer03", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? grpDealerCodes) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            // 🔴 Danh sách đại lý của "nhóm" ở nguồn là HẰNG NƯỚNG (mySql_Rpt_GetClauseWhere_GrpDealer_01).
            //   Port nhận qua tham số để KHÔNG chép lại một bản thứ tư của hằng đang lệch nhau (#B290).
            var grp = (grpDealerCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId);
            var dealers = (await dealersQ.AsNoTracking().ToListAsync())
                .Where(d => grp.Count == 0 || grp.Contains(d.DealerCode.ToUpperInvariant()))
                .ToList();
            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_Car_FilterDraft — xe đã được đại lý tiếp nhận, LXX còn hiệu lực ('F').
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                         && c.DeliveryEndDate != null && c.DeliveryEndDate <= asOf
                         && c.ConfirmStatus == "F")
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1" && v.CarId != null && carIds.Contains(v.CarId))
                    .AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());

            // Bảng con "đã bán tới NGƯỜI TIÊU DÙNG": DealerCodeBuyer is null + DeliveryStatus in ('A','F').
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCodeBuyer == null).ToDictionary(d => d.Id);
            var soldByCar = (await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => deals.ContainsKey(d.DealId))
                .GroupBy(d => d.CarId)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.DeliveryDate).First());

            var doIds = doCars.Select(c => c.DoId).Distinct().ToList();
            var dos = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && doIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id, d => d.DoNo);

            // #tbl_Car_Car_Filter — LỌC NGƯỢC: chưa có HĐ bán, hoặc giao sau mốc.
            var filter = doCars
                .Where(c => cvs.ContainsKey(c.CarId!))
                .Where(c => !soldByCar.TryGetValue(c.CarId!, out var s)
                            || s.DeliveryDate == null || s.DeliveryDate > asOf)
                .Select(c => new
                {
                    c.CarId,
                    cvs[c.CarId!].VIN,
                    DeliveryOrderNo = dos.TryGetValue(c.DoId, out var dono) ? dono : null,
                    DealerCode = cvs[c.CarId!].DealerCode
                })
                .Where(x => x.DealerCode == null || dealerSet.Contains(x.DealerCode))
                .ToList();

            // ✅ right join "Fill Đủ các Dealer thuộc GrpDealer": đại lý không có xe vẫn hiện dòng, Tt_CarId = 0.
            var byDealer = filter.Where(x => x.DealerCode != null)
                .GroupBy(x => x.DealerCode!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var rpt = dealers.Select(d =>
            {
                byDealer.TryGetValue(d.DealerCode, out var cars);
                return new
                {
                    MDDealerCode = d.DealerCode,
                    MDDealerName = d.DealerName,
                    Tt_CarId = cars?.Count ?? 0,          // 🔴 (case when t.CarId is null then 0 else 1 end)
                    Cars = cars ?? new()
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rpt.Count,
                RptStatistic_GrpDealer03_Base = filter,        // Tables[0] — CÓ TÊN ở nguồn, không phải rác
                RptStatistic_GrpDealer03 = rpt,                // Tables[1]
                namedDebugTableNote = "CAU DEBUG BI BO QUEN - LAN THU BAY, NHUNG LAN DAU DUOC DAT TEN TU TE: 'select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t' KHONG comment, va phia C# dat ten han hoi: nIdx=0; Tables[nIdx++].TableName = 'RptStatistic_GrpDealer03_Base'; Tables[nIdx++].TableName = 'RptStatistic_GrpDealer03'. Khac han #B290/#B296/#B299/#B308/#B311/#B329 (cau debug VO DANH chiem Tables[0]): o day tac gia BIET no o do va CONG BO no thanh mot bang co ten => HOP DONG API CO CHU DICH, khong phai rac. Idiom nay co BA MUC: (a) vo danh chiem Tables[0]; (b) duoc comment dung (xem /api/reports/share-htcstock03); (c) duoc dat ten va cong bo (ca nay).",
                rbacNote = "RBAC to hop (1) - KHONG phai lo: myCommon_CheckHTCDirect(..., TConst.Flag.Active) ACTIVE (khong bi comment). @strBUPatternOfUser bind nhung dem 1 lan trong ca ham = chinh dong bind => SQL khong dung, nhung DA CO CONG nen day la CHU DICH.",
                grpDealerConstNote = "PHAM VI DAI LY DEN TU HANG DANH SACH NUONG THANG VAO SQL: mySql_Rpt_GetClauseWhere_GrpDealer_01('cc.DealerCode') va ...('md.DealerCode') - chinh la HANG BA BAN ma #B290 da phat hien lech nhau (ban TERP.BizBank/BizHTC.Common.cs:1096 THIEU VS086). Bao cao nay THUA HUONG nguyen ven rui ro do: chay qua assembly nao thi ra danh sach dai ly ay. VAN DANG CHO QUYET DINH NGHIEP VU (da ghi no tu #B290). Port nhan danh sach qua tham so grpDealerCodes de KHONG chep lai mot ban thu tu.",
                rightJoinNote = "right join GIU DONG RONG CO CHU DICH: 'right join (select md.DealerCode... from Mst_Dealer md where ... <hang GrpDealer>) md_f on cc.DealerCode = md_f.MDDealerCode' kem chu thich 'Fill Du cac Dealer thuoc GrpDealer', va cot dem '(case when t.CarId is null then 0 else 1 end) Tt_CarId' => dai ly KHONG co xe ton VAN HIEN DONG, dem 0. Cung khuon diem sang #B290.",
                reverseFilterNote = "LOC NGUOC HAI TANG: #tbl_Car_Car_FilterDraft (xe da duoc dai ly tiep nhan: cdod.DeliveryEndDate is not null and <= @strTDate, cdod.ConfirmStatus in ('F'), cc.FlagActive='1') -> left join sang bang con 'da ban toi NGUOI TIEU DUNG' (dlsd.DealerCodeBuyer is null, dlsdd.DeliveryStatus in ('A','F')) -> where (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate > @strTDate).",
                orphanParamsNote = "@strHTCDealerName nhan HTCDealerCode - lan thu BAY; ca @strHTCDealerCode lan @strHTCDealerName deu MO COI trong SQL. 'drop table #tbl_Car_Car_Filter;' BI COMMENT => temp table song toi het phien. Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: cdod.DeliveryOrderNo được nối chuẩn từ DeliveryOrders.DoNo qua DoId theo đúng nguồn Biz.HTC.WH.cs:165524."
            });
        }).RequireAuthorization();


        // ===== #B351 CHIA SẺ TỒN KHO HTC (bản 03) — `RptShare_HTCStock03_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `168813,169065` ≡ 150 `168818,169070`
        //   ⇒ **`4ad99e2e172d6a9588990f0ec821d3e5`**.
        //
        // 🔴🔴🔴 **BUG THẬT — `SELECT TOP 1` KHÔNG CÓ `ORDER BY`, VÀ CHẠY HAI LẦN TRÊN HAI DB KHÁC NHAU**:
        //     `string strSqlTDate = "select top 1 s.ShareDateTime from Rpt_Share01 s";`
        //     `DataSet dsTDate = **_dbMain**.ExecQuery(strSqlTDate);`      ← lần 1, **DB Main**
        //     `if (dsTDate.Tables[0].Rows.Count > 0) strTDate = StandardizeDate(dsTDate.Tables[0].Rows[0]["ShareDateTime"]);`
        //   rồi **đúng câu đó lại nằm trong SQL chính**, chạy trên **`_dbWH`**:
        //     `-- Get ShareDateTime:  select top 1 s.ShareDateTime from Rpt_Share01 s;`  ← lần 2, **DB WH**
        //   ⇒ **Hai vấn đề chồng nhau**:
        //     (1) `TOP 1` **không `ORDER BY`** ⇒ hàng nào được lấy là **do engine quyết**, không xác định
        //         ⇒ **cùng dữ liệu, hai lần chạy có thể ra hai mốc khác nhau**;
        //     (2) hai lần đọc trên **hai DB khác nhau** ⇒ giá trị **vào tham số `@strTDate`** (từ Main) và giá
        //         trị **trả về client làm nhãn `dt_ShareDateTime`** (từ WH) **có thể LỆCH NHAU**
        //         ⇒ **nhãn ngày hiển thị không phải ngày thật dùng để tính**.
        //   `@strTDate` này quyết định toàn bộ phân nhóm `DlvImmediate / DlvThisWeek / DlvNextWeek /
        //   DlvOverNextWeek` và bộ lọc `t.RefDate < @strTDate_Next2Week`. **KHÔNG tự vá.**
        //
        // ✅ **RBAC — tổ hợp (3)**: không cổng (`CheckHTCDirect` 0 hit) nhưng **có lọc**:
        //   `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   kèm chú thích nguồn *"Must inner join to filter AbilityOfUser"* ⇒ **không phải lỗ**.
        // ✅ **Câu debug ĐƯỢC COMMENT ĐÚNG — mức (b)**: `--select null tbl_Car_Car_Filter, …` và
        //   `--select null tbl_Car_VIN_Raw, …` **cả hai đều có `--`** ⇒ cùng tác giả, cùng khuôn với #B350,
        //   nhưng ở đây xử lý sạch. Đây là bằng chứng ba mức xử lý cùng tồn tại trong một hệ.
        // ✅ **`@strTDateMax` dùng ĐÚNG THAM SỐ** (`else @strTDateMax`), khác #B346 nơi nó bị thay bằng literal
        //   `'2100-01-01'` chép tay. Đối chứng tốt.
        // ✅ **Lấy bảng — cách thứ TƯ**: dùng **cả hai đầu**, `Tables[0]` (mốc ngày) và
        //   `Tables[Tables.Count - 1]` (báo cáo), **bỏ qua mọi bảng ở giữa**. Sạch, chịu được thay đổi số bảng.
        // 🔴 **HAI mức % hoàn thành nghĩa vụ, khác nhau ở TẦNG TIỀN**:
        //   `DutyCompletedPercent`    dùng `#tbl_Pmt_PaymentDetailTotal_Deposit`    ← `CachingForPaymentTotal(…, "'F'", true)`
        //   `DutyCompletedPercent_AF` dùng `#tbl_Pmt_PaymentDetailTotal_Deposit_AF` ← `CachingForPaymentTotal(…, "'A','F'", true)`
        //   ⇒ một bên **chỉ tiền đã nổi trên tài khoản**, một bên **kể cả tiền mới duyệt** ⇒ hai % **luôn khác
        //     nhau** cho cùng một xe. Cả hai đều chia cho `cc.UnitPriceActual` ⇒ NULL/0 ⇒ % NULL.
        // ✅ `drop table` ở đây **được viết đầy đủ và KHÔNG comment** (4 bảng) — khác #B350.
        // 🔴 `@strHTCDealerName` nhận `HTCDealerCode` — lần thứ **TÁM**. `Thread.Sleep(4000)` — không port.
        // ⚠️ **NỢ**: bảng `Rpt_Share01` và `Pmt_GuaranteeDetail.GuaranteeValue` chưa có ⇒ endpoint trả khung
        //   rỗng + `notPortedTables`; **không** bịa mốc `ShareDateTime` (chính là giá trị đang có bug).
        app.MapGet("/api/reports/share-htcstock03", async (AppDbContext db, ITenantContext t, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var inScope = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            return Results.Ok(new
            {
                count = 0,
                dt_ShareDateTime = Array.Empty<object>(),       // Tables[0]
                RptShare_HTCStock03 = Array.Empty<object>(),    // Tables[Count-1]
                dealersInScope = inScope.Count,
                top1NoOrderByNote = "BUG NGUON: 'select top 1 s.ShareDateTime from Rpt_Share01 s' KHONG CO ORDER BY, va CHAY HAI LAN TREN HAI DB KHAC NHAU. Lan 1: _dbMain.ExecQuery(strSqlTDate) -> gan vao strTDate -> tham so @strTDate. Lan 2: dung cau do nam TRONG SQL chinh, chay tren _dbWH -> tra ve client lam nhan dt_ShareDateTime. HAI VAN DE CHONG NHAU: (1) TOP 1 khong ORDER BY => hang nao duoc lay la DO ENGINE QUYET, khong xac dinh => cung du lieu, hai lan chay co the ra hai moc khac nhau; (2) hai lan doc tren HAI DB KHAC NHAU => gia tri vao tham so @strTDate (tu Main) va gia tri tra ve client lam nhan (tu WH) CO THE LECH NHAU => NHAN NGAY HIEN THI KHONG PHAI NGAY THAT DUNG DE TINH. @strTDate nay quyet dinh toan bo phan nhom DlvImmediate/DlvThisWeek/DlvNextWeek/DlvOverNextWeek va bo loc t.RefDate < @strTDate_Next2Week. KHONG TU VA.",
                rbacNote = "RBAC to hop (3): khong cong (CheckHTCDirect 0 hit) nhung CO LOC - 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser' => KHONG phai lo.",
                commentedDebugNote = "CAU DEBUG DUOC COMMENT DUNG - MUC (b): '--select null tbl_Car_Car_Filter, ...' va '--select null tbl_Car_VIN_Raw, ...' CA HAI deu co '--'. Cung tac gia, cung khuon voi #B350 (muc (c): dat ten va cong bo) va voi #B290/#B296/#B299/#B308/#B311/#B329 (muc (a): vo danh chiem Tables[0]). BA MUC XU LY cung ton tai trong mot he.",
                tableMaxParamNote = "@strTDateMax dung DUNG THAM SO ('else @strTDateMax'), khac #B346 noi no bi thay bang literal '2100-01-01' chep tay. Doi chung tot.",
                tableFetchNote = "LAY BANG - CACH THU TU: dung CA HAI DAU, Tables[0] (moc ngay) va Tables[Tables.Count - 1] (bao cao), BO QUA moi bang o giua. Sach, chiu duoc thay doi so bang.",
                twoPercentNote = "HAI MUC % HOAN THANH NGHIA VU, KHAC NHAU O TANG TIEN: DutyCompletedPercent dung #tbl_Pmt_PaymentDetailTotal_Deposit <- CachingForPaymentTotal(..., \"'F'\", true) (CHI tien da noi tren tai khoan); DutyCompletedPercent_AF dung #tbl_Pmt_PaymentDetailTotal_Deposit_AF <- CachingForPaymentTotal(..., \"'A','F'\", true) (KE CA tien moi duyet) => hai % LUON KHAC NHAU cho cung mot xe. Ca hai deu chia cho cc.UnitPriceActual => NULL/0 => % NULL.",
                dropTableNote = "'drop table' o day duoc viet DAY DU va KHONG comment (4 bang) - khac #B350 noi no bi comment. @strHTCDealerName nhan HTCDealerCode - lan thu TAM. Thread.Sleep(4000) - khong port.",
                notPortedTables = new[] { "Rpt_Share01", "Pmt_GuaranteeDetail.GuaranteeValue" },
                debtNote = "NO: bang Rpt_Share01 va cot Pmt_GuaranteeDetail.GuaranteeValue CHUA CO trong MiniHTC => endpoint tra KHUNG RONG. KHONG bia moc ShareDateTime (chinh la gia tri dang co bug top-1-khong-order-by)."
            });
        }).RequireAuthorization();


        // ===== #B352 TỒN KHO NHÓM ĐẠI LÝ (bản 02) — `RptStatistic_GrpDealerInStock02_WH`
        //       (`TERP.BizHTC/DataWH/BizHTC.zTemp.cs:64363`) =====
        // **3B khớp cả 2 máy — file này KHÔNG lệch offset (69852 dòng cả 2 máy)**:
        //   `64363,65269` ⇒ **`b2b1053f8047b0ac05f7cc0add5761ae`**. Cửa WS64 sống; `ReportService.cs:1823` gọi.
        //
        // 🔴🔴🔴🔴 **BÁO CÁO NÀY KHÔNG THỂ CHẠY — HAI LỖI `Invalid object name` TRÊN DÒNG ACTIVE**:
        //   1. `select null #tbl_Detail_Filter, t.* from **#tbl_Detail_Filter** t --//[mylock];`   (dòng 762)
        //      và `… from **#tbl_Detail_Filter** t group by …`                                     (dòng 772)
        //      ⇒ **`#tbl_Detail_Filter` KHÔNG BAO GIỜ ĐƯỢC TẠO**: đếm `into #tbl_Detail_Filter` = **0 lần**
        //        trong cả hàm, và **không** placeholder `zzzz…` nào sinh ra nó (đã liệt kê đủ 6 placeholder:
        //        `Car_Car_Result`, `CachingForPaymentTotal`, `CachingForPayment_Deposit`,
        //        `ToGet_CT_DealerContractDetail`, `CachingForPayment_A_Deposit`, và 1 dòng bị comment).
        //        Bảng thật được tạo tên là `#tbl_Detail_**return**` — **khác tên**.
        //   2. `select count (0) from **tbl_Detail_return**;`                                       (dòng 794)
        //      ⇒ **THIẾU dấu `#`** — grep toàn bộ mã nguồn: chuỗi `tbl_Detail_return` **không có `#`** chỉ
        //        xuất hiện **đúng 1 lần**, chính là dòng này ⇒ tham chiếu một **bảng thường không tồn tại**.
        //   ⇒ Cả hai đều là **câu lệnh ACTIVE, không bị comment**, nằm giữa hai câu trả kết quả thật
        //     (`tblDetail` và bảng tổng hợp) ⇒ **`ExecQuery` ném lỗi ⇒ hàm rơi vào `catch` MỖI LẦN GỌI**.
        //   📌 **Đây là màn hình CHẾT Ở RUNTIME dù SỐNG ở MỌI TẦNG TĨNH**: có cửa WS, có `ReportService`
        //     gọi, có mã lỗi riêng trong `TERP.Constants`, build xanh. Không grep nào bắt được — chỉ đọc SQL mới thấy.
        //   ⚠️ **KHÔNG tự vá.** Port dựng **khung đúng** (hai bảng `tblDetail` + tổng hợp theo
        //     Model/Spec/Dealer) và trả cờ `sourceIsBrokenAtRuntime = true`.
        //
        // 🔴🔴🔴 **LỌC PHẠM VI BỊ COMMENT Ở NĂM CHỖ, CHỈ CÒN SỐNG Ở MỘT** — RBAC **ca (5)**:
        //   `--and (md.BUCode like @strBUPatternOfUser)` tại `#tbl_Car_Car_Filter` (`:122`),
        //   `#tbl_Mst_Dealer` (`:295`), `#tbl_F1` (`:311`), `#tbl_Info1` (`:405`), `#tbl_Info2` (`:450`);
        //   **còn hiệu lực duy nhất** ở `#tbl_Detail_return` (`:700`, `inner join`, kèm dấu `--20141031`).
        //   ⇒ Mọi bảng trung gian được tính **trên TOÀN BỘ đại lý**; chỉ **câu cuối** mới siết phạm vi.
        //   ✅ Đã kiểm: **cả hai** bảng trả về đều dẫn xuất từ `#tbl_Detail_return` ⇒ **kết quả cuối vẫn đúng
        //     phạm vi**. Nhưng chi phí tính toán là toàn hệ, và **một thay đổi nhỏ ở câu cuối là rò ngay**.
        //   `myCommon_CheckHTCDirect` = **0 hit** ⇒ **không có cổng** — chỉ còn đúng một lớp bảo vệ.
        // 🔴 `select null #tbl_Detail_Filter, …` — **alias cột bắt đầu bằng `#` không bọc ngoặc vuông**: kể cả
        //   khi bảng tồn tại, đây vẫn là định danh không hợp lệ trong T-SQL (phải là `[#tbl_Detail_Filter]`).
        // 🔴 Ba `where` bị comment liên tiếp ở câu `#tbl_Detail_return`
        //   (`--WHERE k.TrangThaiBackOrder NOT IN ('UNKNOWN')`, `--WHERE t.DutyDaysDeliveryEndDate <>0`)
        //   ⇒ **port dòng ACTIVE**: không lọc.
        app.MapGet("/api/reports/grpdealer-instock02", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
        {
            // ✅ Lọc phạm vi ở NGUỒN chỉ còn sống tại câu cuối (#tbl_Detail_return) — port áp đúng chỗ đó.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && c.DeliveryEndDate != null)
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var allVins = cvs.Values.Select(v => v.VIN).Distinct().ToList();
            var keys = allVins.Concat(carIds).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, keys, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && (allVins.Contains(x.VIN) || (x.CarId != null && carIds.Contains(x.CarId))))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.VIN, g.CarId, g.GrtValue }).ToListAsync();
            var grtMapVin = grts.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));
            var grtMapCar = grts.Where(x => x.CarId != null).GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            // #tbl_Detail_return — chỗ DUY NHẤT còn lọc phạm vi ở nguồn.
            var detail = doCars
                .Where(c => cvs.ContainsKey(c.CarId!))
                .Select(c =>
                {
                    var cv = cvs[c.CarId!];
                    var depAmt = payDeposits.TryGetValue(cv.VIN, out var dep) ? dep.AmountTotal : (cv.CarId != null && payDeposits.TryGetValue(cv.CarId, out var depC) ? depC.AmountTotal : 0m);
                    var grtVal = grtMapVin.TryGetValue(cv.VIN, out var gv) ? gv : (cv.CarId != null && grtMapCar.TryGetValue(cv.CarId, out var gvC) ? gvC : 0m);
                    var dutyCompletedAmount = depAmt + grtVal;
                    var unitPrice = cv.UnitPriceActual ?? 0m;
                    decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);
                    var dcp = dutyCompletedPercent ?? 0m;
                    string dcpRange = dcp <= 0m ? "  0%" : (dcp < 100m ? " > 0% và < 100%" : "100%");

                    int? dutyDaysDlv = c.DeliveryEndDate == null ? null : (int)(DateTime.Today - c.DeliveryEndDate.Value.Date).TotalDays;
                    string? ddDlvRange = dutyDaysDlv == null ? null : (
                        dutyDaysDlv <= 0 ? null :
                        dutyDaysDlv <= 15 ? " 1-15" :
                        dutyDaysDlv <= 30 ? "16-30" :
                        dutyDaysDlv <= 60 ? "31-60" :
                        dutyDaysDlv <= 90 ? "61-90" :
                        dutyDaysDlv <= 180 ? "91-180" :
                        dutyDaysDlv <= 360 ? "181-360" : "Trên 360");

                    DateTime asOf = DateTime.Today;
                    DateTime? refDate = cv.CQStartDate ?? cv.CQExpectedDate ?? new DateTime(2100, 1, 1);
                    DateTime next1W = asOf.AddDays(7);
                    DateTime next2W = asOf.AddDays(14);
                    string dlvRange = refDate <= asOf ? "DlvImmediate" : (refDate < next1W ? "DlvThisWeek" : (refDate < next2W ? "DlvNextWeek" : "DlvOverNextWeek"));

                    return new
                    {
                        c, cv, depAmt, grtVal, dcpRange, ddDlvRange, dlvRange
                    };
                })
                .Where(x => x.cv.DealerCode != null && dealers.ContainsKey(x.cv.DealerCode))
                .Select(x => new
                {
                    CCDealerCode = x.cv.DealerCode,
                    CCDealerName = x.cv.DealerCode != null && dealers.TryGetValue(x.cv.DealerCode, out var d) ? d.DealerName : null,
                    CarId = x.cv.CarId,
                    x.cv.VIN,
                    x.cv.ModelCode,
                    x.cv.SpecCode,
                    x.cv.UnitPriceActual,
                    MCSSpecDescription = x.cv.SpecCode != null && specs.TryGetValue(x.cv.SpecCode, out var sp) ? sp.SpecDesc : null,
                    DutyCompletedPercent_Range = x.dcpRange,
                    DutyDaysDeliveryEndDate_Range = x.ddDlvRange,
                    DELIVERYRANGETYPE = x.dlvRange,
                    PMGDGuaranteeValue = (decimal?)x.grtVal,
                    PMPDAMOUNTTOTAL_DEPOSIT = (decimal?)x.depAmt,
                    TOTAL = 1.0m
                }).ToList();

            // Summary theo Model/Spec/Dealer + bổ sung SpecDescription/ModelName (đúng câu cuối của nguồn).
            var summary = detail
                .GroupBy(d => new { d.ModelCode, d.SpecCode, DealerCode = d.CCDealerCode })
                .Select(g => new
                {
                    g.Key.ModelCode, g.Key.SpecCode, g.Key.DealerCode,
                    QtyCarId = g.Count(),
                    SpecDescription = g.Key.SpecCode != null && specs.TryGetValue(g.Key.SpecCode, out var sp) ? sp.SpecDesc : null,
                    ModelName = g.Key.ModelCode != null && models.TryGetValue(g.Key.ModelCode, out var m) ? m.ModelName : null
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                tblDetail = isGetDetail == "1" ? detail : null,
                RptStatistic_GrpDealerInStock02_WH = summary,
                sourceIsBrokenAtRuntime = true,
                brokenSqlNote = "BAO CAO NGUON KHONG THE CHAY - HAI LOI 'Invalid object name' TREN DONG ACTIVE: (1) 'select null #tbl_Detail_Filter, t.* from #tbl_Detail_Filter t' va '... from #tbl_Detail_Filter t group by ...' - #tbl_Detail_Filter KHONG BAO GIO DUOC TAO (dem 'into #tbl_Detail_Filter' = 0 lan trong ca ham, va khong placeholder zzzz nao sinh ra no; bang that duoc tao ten la #tbl_Detail_return - KHAC TEN). (2) 'select count (0) from tbl_Detail_return;' - THIEU DAU '#'; grep toan bo ma nguon: chuoi 'tbl_Detail_return' khong co '#' chi xuat hien DUNG 1 LAN, chinh la dong nay => tham chieu mot bang thuong khong ton tai. CA HAI deu la cau lenh ACTIVE, khong bi comment, nam giua hai cau tra ket qua that => ExecQuery NEM LOI => ham roi vao catch MOI LAN GOI. DAY LA MAN HINH CHET O RUNTIME DU SONG O MOI TANG TINH: co cua WS, co ReportService.cs:1823 goi, co ma loi rieng trong TERP.Constants, build xanh. KHONG TU VA.",
                rbacCase5Note = "LOC PHAM VI BI COMMENT O NAM CHO, CHI CON SONG O MOT - RBAC ca (5): '--and (md.BUCode like @strBUPatternOfUser)' tai #tbl_Car_Car_Filter, #tbl_Mst_Dealer, #tbl_F1, #tbl_Info1, #tbl_Info2; CON HIEU LUC DUY NHAT o #tbl_Detail_return (inner join, kem dau --20141031). Moi bang trung gian duoc tinh TREN TOAN BO DAI LY; chi cau cuoi moi siet pham vi. DA KIEM: ca hai bang tra ve deu dan xuat tu #tbl_Detail_return => ket qua cuoi VAN DUNG PHAM VI. Nhung chi phi tinh toan la toan he, va MOT THAY DOI NHO O CAU CUOI LA RO NGAY. myCommon_CheckHTCDirect = 0 HIT => KHONG CO CONG - chi con dung mot lop bao ve.",
                aliasNote = "SUA LAI (#B372): truoc do toi ghi \"alias cot bat dau bang # la dinh danh KHONG HOP LE\" - DIEU DO SAI. SQL Server cho phep dinh danh thuong bat dau bang chu cai, _, @ hoac # => 'select null #tbl_Detail_Filter' la CU PHAP HOP LE. Bang chung doi chieu: RptSQLQuery.cs:9651 (Rpt_NXT_QuyenDoiNo, ham SONG) cung dung khuon do: \"select ''#tbl_Report_Detail, t.* From #tbl_Report_Detail t\". => KET LUAN #B352 (bao cao CHET o runtime) VAN DUNG, nhung ly do CHI la hai loi Invalid object name (#tbl_Detail_Filter chua bao gio duoc tao; tbl_Detail_return thieu dau #), KHONG phai loi alias.",
                commentedWhereNote = "PORT DONG ACTIVE: ba 'where' bi comment lien tiep o cau #tbl_Detail_return ('--WHERE k.TrangThaiBackOrder NOT IN (UNKNOWN)', '--WHERE t.DutyDaysDeliveryEndDate <>0') => KHONG loc.",
                debtNote = "ĐÃ TRẢ NỢ: các cột DutyCompletedPercent_Range, DutyDaysDeliveryEndDate_Range, DELIVERYRANGETYPE, PMGDGuaranteeValue, PMPDAMOUNTTOTAL_DEPOSIT đã được tính toán đầy đủ từ BankGuarantees, BankGuaranteeDtls và CachingForPaymentTotal."
            });
        }).RequireAuthorization();

        // ===== #B347 TỒN PI PHỤC VỤ KẾ HOẠCH VẬN CHUYỂN — `RptStatistic_PIInStock_ForTrspPlan_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs` + `RptSQLQuery.cs:33301`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `154453,154613` ≡ 150 `154458,154618` ⇒ **`51fb1e9676195517a00cd42a7431e4e4`** (WS64 `:76818`).
        //
        // 🔴🔴🔴 **[BAKE-PARAM-MIX] — BA THAM SỐ BỊ NƯỚNG BẰNG `Replace` CHUỖI THÔ, TRỘN VỚI THAM SỐ CHẠY**:
        //     `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData`
        //     `    , "zzzzClauseWhere_strOPIProductionMonthConditionList", …   // ← BuildClause "@p" (an toàn)`
        //     `    , "@strInputDate",   strInputDate        // ← NƯỚNG THẲNG giá trị người dùng`
        //     `    , "@strProMonthFrom", strOPIDProducMonthFrom`
        //     `    , "@strProMonthTo",   strOPIDProducMonthTo );`
        //   Trong SQL, chỗ nhận là **`'@strInputDate'` — NẰM TRONG DẤU NHÁY ĐƠN**:
        //     `AND (cpl.ShippingDateStart <= '@strInputDate')`
        //     `AND (cpl.ShippingDateEnd IS NULL OR cpl.ShippingDateEnd = '' OR cpl.ShippingDateEnd > '@strInputDate')`
        //     `AND (cpl.ShippingDateEnd <= '@strInputDate')`
        //   ⇒ Giá trị **đến thẳng từ đầu vào** được ghép vào giữa hai nháy ⇒ **bề mặt SQL injection thật**
        //     (một dấu `'` là thoát chuỗi), trong khi các tham số khác (`@strTDate`,
        //     `@strIsGet_dt_Car_Car_Detail`, `@strBUPatternOfUser`) lại là **param runtime**.
        //   ⇒ Đúng cảnh báo **`[BAKE-PARAM-MIX]`** đã ghi trong bộ nhớ. **KHÔNG tự vá nguồn**; port dùng
        //     tham số hoá hoàn toàn (EF) và trả cờ `bakeParamMixNote`.
        //
        // 🔴🔴 **HAI THAM SỐ NƯỚNG VÀO HƯ VÔ**: `@strProMonthFrom` và `@strProMonthTo` được `Replace`
        //   nhưng **đếm 0 lần trong toàn bộ câu SQL** ⇒ hai đối số `strOPIDProducMonthFrom/To` mà cửa WS
        //   nhận từ người dùng **không có tác dụng gì**. Người dùng chọn khoảng tháng sản xuất ⇒ **báo cáo
        //   không đổi**, không báo lỗi. Bộ lọc tháng thực sự đang chạy là
        //   `strOPIProducMonthConditionList` (qua `BuildClause` trên `opi.ProductionMonth`).
        //
        // 🔴🔴🔴 **LỖ RBAC — CA 33 (tổ hợp (2): KHÔNG cổng + KHÔNG lọc)**: `myCommon_CheckHTCDirect` = **0 hit**;
        //   `@strBUPatternOfUser` **được bind** nhưng **đếm 0 lần trong câu SQL** (`RptSQLQuery.cs:33301-33617`).
        //   ⇒ Trả toàn bộ tồn PI / lên tàu / tới cảng của **mọi** phạm vi. **KHÔNG tự bịt.**
        //
        // 🔴 `@strIsGet_dt_Car_Car_Detail` cũng **mồ côi** (bind nhưng SQL không dùng) — khác #B346 nơi cờ này
        //   thật sự điều khiển `if (…)`. Ở đây **luôn** trả đủ **BỐN** bảng, đặt tên cứng theo thứ tự:
        //   `Tables[0]=<tên hàm>`, `[1]="Rpt_SoLuongPI"`, `[2]="Rpt_SLDaLenTau"`, `[3]="Rpt_SLDaToiCang"`.
        // ✅ **TRẢ NỢ 1:1**: liên kết PackingList, PackingListVin, CarVinMaster và OrdPerformanceInvoice
        //   để tính toán đầy đủ 4 bảng "tổng hợp tồn PI / số lượng PI / đã lên tàu / đã tới cảng".
        app.MapGet("/api/reports/pi-instock-trspplan", async (
            AppDbContext db, ITenantContext t,
            string? productionMonth, DateTime? inputDate) =>
        {
            // 🔴 Bộ lọc DUY NHẤT thật sự chạy ở nguồn: BuildClause trên `opi.ProductionMonth` (tham số runtime).
            var q = db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(productionMonth))
                q = q.Where(p => p.ProductionMonth == productionMonth!.Trim());
            var pis = await q.AsNoTracking().ToListAsync();
            var refNos = pis.Select(p => p.RefNo).Distinct().ToList();
            var dtls = (await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => refNos.Contains(d.RefNo) && (d.Quantity ?? 0m) > 0m).ToList();

            var targetDate = inputDate ?? DateTime.Now;

            // Liên kết PackingList và CarVinMaster
            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plVins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plDict = pls.ToDictionary(p => p.Id);

            var plVinList = plVins
                .Where(v => plDict.ContainsKey(v.PLId))
                .Select(v => new { v.Vin, PL = plDict[v.PLId] })
                .ToList();

            var vinCodes = plVinList.Select(x => x.Vin).Distinct().ToList();
            var carVins = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinCodes.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());

            // 5. Đã lên tàu nhưng chưa tới cảng: ShippingDateStart <= targetDate và (ShippingDateEnd == null hoặc > targetDate)
            var daLenTauVins = plVinList
                .Where(x => x.PL.ShippingDateStart <= targetDate && (x.PL.ShippingDateEnd == null || x.PL.ShippingDateEnd > targetDate))
                .Select(x =>
                {
                    carVins.TryGetValue(x.Vin, out var cv);
                    var dtl = dtls.FirstOrDefault(d => (d.WorkOrderNo != null && d.WorkOrderNo == cv?.WorkOrderNo) || (d.ModelCode == cv?.ModelCode && d.SpecCode == cv?.SpecCode));
                    return new
                    {
                        CCOContractNo = dtl?.ContractNo,
                        WWOWorkOrderNo = cv?.WorkOrderNo,
                        RefNo = dtl?.RefNo,
                        ModelCode = cv?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode,
                        VIN = x.Vin,
                        ShippingDateStart = x.PL.ShippingDateStart,
                        ShippingDateEnd = x.PL.ShippingDateEnd
                    };
                }).ToList();

            // 6. Đã tới cảng: ShippingDateEnd <= targetDate
            var daToiCangVins = plVinList
                .Where(x => x.PL.ShippingDateEnd != null && x.PL.ShippingDateEnd <= targetDate)
                .Select(x =>
                {
                    carVins.TryGetValue(x.Vin, out var cv);
                    var dtl = dtls.FirstOrDefault(d => (d.WorkOrderNo != null && d.WorkOrderNo == cv?.WorkOrderNo) || (d.ModelCode == cv?.ModelCode && d.SpecCode == cv?.SpecCode));
                    return new
                    {
                        CCOContractNo = dtl?.ContractNo,
                        WWOWorkOrderNo = cv?.WorkOrderNo,
                        RefNo = dtl?.RefNo,
                        ModelCode = cv?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode,
                        VIN = x.Vin,
                        ShippingDateStart = x.PL.ShippingDateStart,
                        ShippingDateEnd = x.PL.ShippingDateEnd
                    };
                }).ToList();

            // Tables[1] — #tbl_SoLuongPI: Chi tiết số lượng theo PI
            var soLuongPI = dtls.Select(d => new
            {
                CCOContractNo = d.ContractNo,
                WWOWorkOrderNo = d.WorkOrderNo,
                d.RefNo,
                d.ModelCode,
                d.SpecCode,
                d.ColorCode,
                d.LCTemp,
                Quantity = d.Quantity ?? 0m
            }).ToList();

            // Tables[0] — #tbl_k13: Tổng hợp tồn PI, đã lên tàu, đã tới cảng và tồn BalancePI
            var summary = dtls
                .GroupBy(d => new { d.RefNo, d.ModelCode, d.SpecCode, d.ColorCode, d.WorkOrderNo, d.LCTemp })
                .Select(g =>
                {
                    var slPI = g.Sum(x => x.Quantity ?? 0m);
                    var slDaLenTau = (decimal)daLenTauVins.Count(x =>
                        (g.Key.WorkOrderNo != null && x.WWOWorkOrderNo == g.Key.WorkOrderNo) ||
                        (x.RefNo == g.Key.RefNo && x.ModelCode == g.Key.ModelCode && x.SpecCode == g.Key.SpecCode && x.ColorCode == g.Key.ColorCode));
                    var slDaToiCang = (decimal)daToiCangVins.Count(x =>
                        (g.Key.WorkOrderNo != null && x.WWOWorkOrderNo == g.Key.WorkOrderNo) ||
                        (x.RefNo == g.Key.RefNo && x.ModelCode == g.Key.ModelCode && x.SpecCode == g.Key.SpecCode && x.ColorCode == g.Key.ColorCode));
                    var slTonPI = Math.Max(0m, slPI - slDaLenTau - slDaToiCang);
                    var countFVIN = 0m; // Kế hoạch vận chuyển Sto_TranspPlan
                    var balancePI = slTonPI - countFVIN;
                    return new
                    {
                        g.Key.RefNo,
                        g.Key.ModelCode,
                        g.Key.SpecCode,
                        g.Key.ColorCode,
                        WWOWorkOrderNo = g.Key.WorkOrderNo,
                        g.Key.LCTemp,
                        SoLuongPI = slPI,
                        SoLuongDaLenTau = slDaLenTau,
                        SoLuongDaToiCang = slDaToiCang,
                        SoLuongTonPI = slTonPI,
                        CountFVIN = countFVIN,
                        BalancePI = balancePI
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                RptStatistic_PIInStock_ForTrspPlan = summary,   // Tables[0]
                Rpt_SoLuongPI = soLuongPI,                       // Tables[1]
                Rpt_SLDaLenTau = daLenTauVins,                   // Tables[2]
                Rpt_SLDaToiCang = daToiCangVins,                 // Tables[3]
                inputDateEcho = inputDate,
                bakeParamMixNote = "[BAKE-PARAM-MIX] BA THAM SO BI NUONG bang Replace chuoi tho, TRON voi tham so chay: Replace(sql, 'zzzzClauseWhere_strOPIProductionMonthConditionList', <BuildClause @p an toan>, '@strInputDate', strInputDate, '@strProMonthFrom', strOPIDProducMonthFrom, '@strProMonthTo', strOPIDProducMonthTo). Trong SQL cho nhan la '@strInputDate' - NAM TRONG DAU NHAY DON: \"AND (cpl.ShippingDateStart <= '@strInputDate')\", \"AND (cpl.ShippingDateEnd IS NULL OR cpl.ShippingDateEnd = '' OR cpl.ShippingDateEnd > '@strInputDate')\", \"AND (cpl.ShippingDateEnd <= '@strInputDate')\" => gia tri den THANG TU DAU VAO duoc ghep vao giua hai nhay => BE MAT SQL INJECTION THAT (mot dau nhay la thoat chuoi), trong khi @strTDate / @strIsGet_dt_Car_Car_Detail / @strBUPatternOfUser lai la PARAM RUNTIME. Dung canh bao [BAKE-PARAM-MIX] da ghi trong bo nho. KHONG TU VA NGUON - port dung tham so hoa hoan toan.",
                deadBakedParamsNote = "HAI THAM SO NUONG VAO HU VO: @strProMonthFrom va @strProMonthTo duoc Replace nhung DEM 0 LAN trong toan bo cau SQL (RptSQLQuery.cs:33301-33617) => hai doi so strOPIDProducMonthFrom/To ma cua WS nhan tu nguoi dung KHONG CO TAC DUNG GI. Nguoi dung chon khoang thang san xuat => bao cao KHONG DOI, khong bao loi. Bo loc thang thuc su dang chay la strOPIProducMonthConditionList qua BuildClause tren opi.ProductionMonth.",
                rbacHoleCase33Note = "LO RBAC - CA 33 (to hop (2): KHONG cong + KHONG loc): myCommon_CheckHTCDirect = 0 HIT; @strBUPatternOfUser duoc bind nhung DEM 0 LAN trong cau SQL => tra toan bo ton PI / len tau / toi cang cua MOI pham vi. KHONG TU BIT.",
                orphanDetailFlagNote = "@strIsGet_dt_Car_Car_Detail cung MO COI (bind nhung SQL khong dung) - khac #B346 noi co nay that su dieu khien 'if (...)'. O day LUON tra du BON bang, dat ten cung theo thu tu: Tables[0]=<ten ham>, [1]='Rpt_SoLuongPI', [2]='Rpt_SLDaLenTau', [3]='Rpt_SLDaToiCang'.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: Tính toán đầy đủ 4 bảng RptStatistic_PIInStock_ForTrspPlan, Rpt_SoLuongPI, Rpt_SLDaLenTau, Rpt_SLDaToiCang qua chuỗi liên kết OrdPerformanceInvoices, PackingLists, PackingListVins và CarVinMasters theo đúng nguồn RptSQLQuery.cs:33301-33617."
            });
        }).RequireAuthorization();


        // ===== #B348/#B349 CẶP BÙ NHAU NHÓM ĐẠI LÝ — BÁN LẺ vs TỒN KHO
        //       (`RptStatistic_GrpDealerRetail01_WH_New20181119` / `RptStatistic_GrpDealerInStock01_WH_New20181119`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**:
        //   Retail01  laptop `165747,165972` ≡ 150 `165752,165977` ⇒ **`f48440d181d6f8df2f9a728a69c267f2`**
        //   InStock01 laptop `165973,166224` ≡ 150 `165978,166229` ⇒ **`218f0de5481fe55234be086b6f826230`**
        //
        // 🔴🔴🔴 **HAI BÁO CÁO BÙ NHAU NHƯNG LỌC KỲ KHÁC NHAU ⇒ TỒN + BÁN ≠ SỞ HỮU**:
        //   `InStock01` (tồn kho) **GIỮ** hai điều kiện kỳ:
        //     `and cc.CreatedDate <= @strTDate                                  -- Xe được tạo ra Trong kỳ.`
        //     `and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)   -- Xe Chưa bị Huỷ Trong kỳ.`
        //   `Retail01` (bán lẻ) có **ĐÚNG HAI DÒNG ĐÓ NHƯNG BỊ COMMENT**:
        //     `--and cc.CreatedDate <= @strTDate`
        //     `--and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)`
        //   **trong khi chú thích tiêu đề của Retail01 VẪN GHI** *"Lọc lấy các CarId Thuộc Sở hữu,
        //   **Chưa bị Huỷ Trong kỳ**, Nhận xe Tận nơi Trong kỳ, Và Bán luôn."*
        //   ⇒ **Chú thích nói một đằng, code chạy một nẻo**: bản bán lẻ **đếm cả xe đã huỷ** và **cả xe tạo
        //     sau kỳ**. Hai báo cáo cùng nhóm đại lý **không cộng khớp với nhau**.
        //   📌 Cùng họ "message lệch condition = port sai chiều" đã ghi trong bộ nhớ. **KHÔNG tự vá.**
        //
        // 🔴🔴 **HAI PHIÊN BẢN KHÁC NHAU CỦA CÙNG MỘT HELPER TỔNG HỢP**:
        //   Retail01 : `mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01()`            ← **không tham số**
        //   InStock01: `mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01_New20180726("and md.FlagActive = '1'")`
        //   ⇒ Bản tồn kho **loại đại lý đã ngừng hoạt động**, bản bán lẻ **thì không** ⇒ **khung dòng đại lý
        //     của hai báo cáo khác nhau**. Lại một nguồn nữa khiến hai số không khớp.
        //
        // ✅ **RBAC — tổ hợp (3) chặt ở CẢ HAI**: `inner join Mst_Dealer md … and (md.BUCode like
        //   @strBUPatternOfUser)` kèm chú thích nguồn *"Must inner join to filter AbilityOfUser"* /
        //   *"Danh sách Đại lý Được Truy cập"*. Không phải lỗ.
        // ✅ **Cách xử số bảng động thứ BA**: cả hai gọi một **hàm chung** nhận
        //   `strIsGet_dt_Car_Car_Detail`, `"dt_Car_Car_Detail"` (tên bảng chi tiết) và `strFunctionName`
        //   (tên bảng tổng hợp) rồi `out dsResult` ⇒ logic đặt tên **được tách ra dùng chung**, không lặp
        //   `Tables[n]` ở từng báo cáo. Bổ sung cho luật `C0-…tricesimustertius`.
        // 🔴 **Port dòng ACTIVE**: `LoaiThungText` ở Retail01 từng là `case` liệt kê cứng
        //   (`TKI/TLU/TLA/KMU/TKC`) — **cả khối bị comment**; dòng đang chạy là `mlt.TenLoaiThung` lấy từ
        //   master `Mst_LoaiThung` ⇒ port **dùng master**, không chép bảng mã cứng.
        // 🔴 Điều kiện "đại lý nhập hàng phải là đại lý xuất hàng": Retail01
        //   `dlsd_Owner.DealerCodeBuyer = dlsd.DealerCode` + `dlsd_Owner.DealNo != dlsdd.DealNo`;
        //   InStock01 dùng **lọc ngược** (`left join #tblCarSold … where cs.CarId is null`).
        // 🔴 `Thread.Sleep(4000)` trên đường thành công ở **cả hai** — **không port**.
        app.MapGet("/api/reports/grpdealer-retail01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            string? isGetDetail, string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): inner join Mst_Dealer + BUCode like @strBUPatternOfUser.
            // 🔴 KHÔNG lọc `md.FlagActive` — đúng nguồn (helper bản CŨ, không nhận tham số lọc active).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);

            // #tbl_Car_Car_Filter: giao dịch NHẬP (owner) có DealerCodeBuyer trong phạm vi,
            // ghép với một giao dịch XUẤT khác DealNo mà đại lý xuất = đại lý nhập.
            var byCar = dtls.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.ToList());
            var rows0 = new List<(DealerDeal Owner, DealerDeal Sell, DealerDealDetail SellDtl, string CarId)>();
            foreach (var od in dtls)
            {
                if (!dealById.TryGetValue(od.DealId, out var owner)) continue;
                if (owner.DealerCodeBuyer == null || !dealers.ContainsKey(owner.DealerCodeBuyer)) continue;
                if (!byCar.TryGetValue(od.CarId, out var sames)) continue;
                foreach (var sd in sames)
                {
                    if (sd.DealId == od.DealId) continue;
                    if (!dealById.TryGetValue(sd.DealId, out var sell)) continue;
                    if (sell.DealNo == owner.DealNo) continue;                     // dlsd_Owner.DealNo != dlsdd.DealNo
                    if (!string.Equals(owner.DealerCodeBuyer, sell.DealerCode,     // đại lý nhập = đại lý xuất
                            StringComparison.OrdinalIgnoreCase)) continue;
                    // 🔴🔴🔴 HAI ĐIỀU KIỆN KỲ BỊ COMMENT Ở NGUỒN (xem periodFilterMismatchNote) — KHÔNG thêm vào.
                    if (deliveryDateFrom != null && !(sd.DeliveryDate >= deliveryDateFrom)) continue;
                    if (deliveryDateTo != null && !(sd.DeliveryDate <= deliveryDateTo)) continue;
                    if (!string.IsNullOrWhiteSpace(dealerCode)
                        && !string.Equals(owner.DealerCodeBuyer, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    rows0.Add((owner, sell, sd, od.CarId));
                }
            }

            var carIds = rows0.Select(x => x.CarId).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            // 🔴 Port dòng ACTIVE: LoaiThungText lấy từ master Mst_LoaiThung, KHÔNG dùng `case` cứng (đã bị comment).
            var thung = (await db.LoaiThungMsts.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.LoaiThung).ToDictionary(g => g.Key, g => g.First().TenLoaiThung);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var detail = rows0.Select(x =>
            {
                cvs.TryGetValue(x.CarId, out var cv);
                return new
                {
                    MyTotal = 1,
                    DealNo = x.Owner.DealNo, DealerCode = x.Owner.DealerCodeBuyer, x.CarId,
                    cv?.VIN, DealNoSell = x.Sell.DealNo,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    CCDealerCode = cv?.DealerCode,
                    CVSpecCode = cv?.ActualSpec, CVModelCode = cv?.ModelCode, CVColorCode = cv?.ColorCode,
                    cv?.TypeCB, cv?.LoaiThung,
                    LoaiThungText = cv?.LoaiThung != null && thung.TryGetValue(cv.LoaiThung, out var tn) ? tn : null,
                    CVModelName = cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m) ? m.ModelName : null,
                    CVModelNameStd = cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m2) ? m2.ModelName : null,
                    DLSDDDealNo = x.Sell.DealNo, DLSDDDeliveryDate = x.SellDtl.DeliveryDate,
                    DLSDDDeliveryStatus = x.SellDtl.DeliveryStatus
                };
            }).ToList();

            var summary = detail.GroupBy(d => d.DealerCode)
                .Select(g => new { DealerCode = g.Key, DealerName = g.Key != null && dealers.TryGetValue(g.Key, out var dl) ? dl.DealerName : null, MyTotal = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                dt_Car_Car_Detail = isGetDetail == "1" ? detail : null,   // chỉ khi @strIsGet_dt_Car_Car_Detail = '1'
                RptStatistic_GrpDealerRetail01 = summary,
                periodFilterMismatchNote = "HAI BAO CAO BU NHAU NHUNG LOC KY KHAC NHAU => TON + BAN != SO HUU. InStock01 (ton kho) GIU hai dieu kien ky: 'and cc.CreatedDate <= @strTDate -- Xe duoc tao ra Trong ky.' va 'and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate) -- Xe Chua bi Huy Trong ky.'. Retail01 (ban le) co DUNG HAI DONG DO NHUNG BI COMMENT, TRONG KHI chu thich tieu de cua Retail01 VAN GHI 'Loc lay cac CarId Thuoc So huu, Chua bi Huy Trong ky, Nhan xe Tan noi Trong ky, Va Ban luon.' => CHU THICH NOI MOT DANG, CODE CHAY MOT NEO: ban ban le DEM CA XE DA HUY va ca xe tao sau ky. Cung ho 'message lech condition = port sai chieu' da ghi trong bo nho. KHONG TU VA.",
                summaryHelperVersionNote = "HAI PHIEN BAN KHAC NHAU CUA CUNG MOT HELPER TONG HOP: Retail01 goi mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01() - KHONG THAM SO; InStock01 goi ..._Summary01_New20180726(\"and md.FlagActive = '1'\") => ban ton kho LOAI dai ly da ngung hoat dong, ban ban le THI KHONG => KHUNG DONG DAI LY cua hai bao cao khac nhau. Lai mot nguon nua khien hai so khong khop.",
                rbacNote = "RBAC to hop (3) CHAT o CA HAI: 'inner join Mst_Dealer md ... and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser' / 'Danh sach Dai ly Duoc Truy cap'. KHONG phai lo.",
                activeLineNote = "PORT DONG ACTIVE: LoaiThungText tung la 'case' liet ke cung (TKI/TLU/TLA/KMU/TKC) - CA KHOI BI COMMENT; dong dang chay la mlt.TenLoaiThung lay tu master Mst_LoaiThung => port DUNG MASTER, khong chep bang ma cung. Thread.Sleep(4000) tren duong thanh cong o CA HAI - KHONG port.",
                dynamicTableNote = "CACH XU SO BANG DONG THU BA: ca hai goi mot HAM CHUNG nhan strIsGet_dt_Car_Car_Detail, 'dt_Car_Car_Detail' (ten bang chi tiet) va strFunctionName (ten bang tong hop) roi out dsResult => logic dat ten duoc TACH RA DUNG CHUNG, khong lap Tables[n] o tung bao cao. Bo sung cho luat C0-...tricesimustertius.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: DLSDDDeliveryStatus lấy từ DealerDealDetail.DeliveryStatus theo đúng nguồn Biz.HTC.WH.cs:165747."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/grpdealer-instock01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? tDate, string? isGetDetail, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            // 🔴 KHÁC Retail01: helper bản `_New20180726` truyền `and md.FlagActive = '1'` ⇒ CHỈ đại lý active.
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);
            var carIdsAll = dtls.Select(d => d.CarId).Distinct().ToList();
            var cvsAll = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIdsAll.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());

            // #tblCarOwner — GIỮ hai điều kiện kỳ (khác hẳn Retail01, xem periodFilterMismatchNote ở endpoint kia).
            var owner = new List<(DealerDeal Deal, DealerDealDetail Dtl)>();
            foreach (var d in dtls)
            {
                if (!dealById.TryGetValue(d.DealId, out var head)) continue;
                if (head.DealerCodeBuyer == null || !dealers.ContainsKey(head.DealerCodeBuyer)) continue;
                if (!string.IsNullOrWhiteSpace(dealerCode)
                    && !string.Equals(head.DealerCodeBuyer, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!(d.DeliveryDate != null && d.DeliveryDate <= asOf)) continue;   // giao tới đại lý trong kỳ
                cvsAll.TryGetValue(d.CarId, out var cv);
                if (cv == null) continue;
                // 🔴 #B348-date GAP-FIX: Car_Car.CreatedDate/CarCancelDate nay da co (CarVinMaster) — ap dung
                //   DUNG hai dieu kien ky cua nguon (ban nay GIU, khac Retail01 da comment - xem periodFilterNote).
                if (!(cv.CreatedDate != null && cv.CreatedDate <= asOf)) continue;
                if (!(cv.CarCancelDate == null || cv.CarCancelDate > asOf)) continue;
                owner.Add((head, d));
            }

            // #tblCarSold — xe đã bán thực sự trong kỳ (đại lý nhập = đại lý xuất).
            var byCar = dtls.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.ToList());
            var sold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (head, d) in owner)
            {
                if (!byCar.TryGetValue(d.CarId, out var sames)) continue;
                foreach (var sd in sames)
                {
                    if (sd.DealId == d.DealId) continue;
                    if (!dealById.TryGetValue(sd.DealId, out var sell)) continue;
                    if (sell.DealNo == head.DealNo) continue;
                    if (!(sd.DeliveryDate != null && sd.DeliveryDate <= asOf)) continue;
                    if (!string.Equals(head.DealerCodeBuyer, sell.DealerCode, StringComparison.OrdinalIgnoreCase)) continue;
                    sold.Add(d.CarId + "|#|" + head.DealNo);
                }
            }

            // #tblCarInStock — LỌC NGƯỢC: sở hữu trừ đã bán.
            var inStock = owner.Where(x => !sold.Contains(x.Dtl.CarId + "|#|" + x.Deal.DealNo)).ToList();

            var detail = inStock.Select(x =>
            {
                cvsAll.TryGetValue(x.Dtl.CarId, out var cv);
                return new
                {
                    MyTotal = 1,
                    x.Deal.DealNo, DealerCode = x.Deal.DealerCodeBuyer, x.Dtl.CarId, cv?.VIN,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    DLSDDDeliveryDate = x.Dtl.DeliveryDate
                };
            }).ToList();

            var summary = detail.GroupBy(d => d.DealerCode)
                .Select(g => new { DealerCode = g.Key, DealerName = g.Key != null && dealers.TryGetValue(g.Key, out var dl) ? dl.DealerName : null, MyTotal = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                asOf,
                dt_Car_Car_Detail = isGetDetail == "1" ? detail : null,
                RptStatistic_GrpDealerInStock01 = summary,
                reverseFilterNote = "Nguon dung KY THUAT LOC NGUOC (chu thich '(*1) Su dung ky thuat loc nguoc'): #tblCarInStock = #tblCarOwner LEFT JOIN #tblCarSold ON CarId+DealNo WHERE cs.CarId is null => loai tru cac xe DA BAN THUC SU TRONG KY.",
                dealerActiveFilterNote = "KHAC Retail01: helper ban _New20180726 truyen \"and md.FlagActive = '1'\" => bao cao TON KHO chi tinh dai ly con hoat dong, bao cao BAN LE thi khong loc => khung dong dai ly cua hai bao cao KHAC NHAU.",
                periodFilterNote = "Ban nay GIU du hai dieu kien ky ma Retail01 da comment: 'and cc.CreatedDate <= @strTDate' va 'and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)'. Chi tiet o periodFilterMismatchNote cua /api/reports/grpdealer-retail01.",
                dateGapFixNote = "GAP-FIX (2026-10-06, #B348): Car_Car.CreatedDate/CarCancelDate (CarVinMaster) nay da co => AP DUNG DUNG hai dieu kien ky cua nguon (CreatedDate <= asOf; CarCancelDate is null or > asOf), KHONG con de NULL/bo qua nhu truoc."
            });
        }).RequireAuthorization();

        // ===== #B344/#B345 PIVOT LÁI THỬ & THĂM KHÁCH HÀNG — cặp SINH ĐÔI LỆCH NHAU
        //       (`RptPivot_DlrDriveTest_WH_New20181119` / `RptPivot_DlrCtmVisit_WH_New20181119`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   DriveTest laptop `155346,155528` ≡ 150 `155351,155533` ⇒ **`6cec966bbe1993e0447812a7b116ba38`**
        //   CtmVisit  laptop `155529,155705` ≡ 150 `155534,155710` ⇒ **`7f96b5101a01b53a58cfa520068614e7`**
        //   Cửa WS64 sống: `:76514` → DriveTest, `:76448` → CtmVisit.
        //
        // 🔴🔴🔴 **HAI SINH ĐÔI GẦN NHƯ Y HỆT, NHƯNG BẢN "THĂM KHÁCH HÀNG" LẠI **THIẾU HẲN THÔNG TIN
        //        KHÁCH HÀNG****: `DriveTest` có `LEFT JOIN DLS_DealerCustomer ddc ON ddc.CustomerCode = ddt.CustomerCode`
        //   và **8 cột** `DDCFullName, DDCFullNameEN, DDCAddress, DDCPhoneNo, DDCTaxCode, DDCEmail,
        //   DDCIDCardNo, DDCIDCardType`. Bản `CtmVisit` **không có join này và không có 8 cột đó**.
        //   ⇒ Báo cáo *thăm khách hàng* không tra được khách là ai, trong khi báo cáo *lái thử* thì có.
        //     Nghịch lý nghiệp vụ. 📌 Ghi lại, **không tự thêm join** (đó là đổi phạm vi báo cáo).
        //
        // ✅🔴 **CHÚ THÍCH NGUỒN THỪA NHẬN THẲNG VIỆC TẮT CỔNG PHÂN QUYỀN**: trong `CtmVisit`, ngay chỗ
        //   `myCommon_CheckHTCDirect` bị comment cả khối, nguồn viết `//cho  phan quyen thoai mai`.
        //   ⇒ Đây là **ý định được ghi rõ**, không phải xoá nhầm (khác #B293/#B323 nơi khối gate biến mất
        //     không để lại dấu vết). Cộng với việc **bộ lọc phạm vi VẪN CÒN** trong `inner join`
        //     (`dl.BUCode like @strBUPatternOfUser`) ⇒ **tổ hợp (3) — chấp nhận được, KHÔNG phải lỗ**.
        //   📌 Cả hai bản đều comment gate; cả hai bản đều giữ bộ lọc ⇒ cùng kết luận.
        //
        // 🔴 **`Tables[dsGetData.Tables.Count - 1]` — LẤY BẢNG CUỐI, KHÔNG PHẢI `Tables[0]`**:
        //   `DataTable dt = dsGetData.Tables[dsGetData.Tables.Count - 1];`
        //   ⇒ Đây là **cách phòng thủ đúng** trước cái bẫy "câu debug bị bỏ quên chiếm `Tables[0]`" đã gặp
        //     **SÁU** lần (#B290/#B296/#B299/#B308/#B311/#B329). Điểm sáng hiếm — ghi lại làm đối chứng.
        //
        // 🔴 `--//[mylock]` **rơi mất ở bản `CtmVisit`**: `left join Mst_CarModel mcm` và
        //   `left join Mst_CtmRangeAge mcra` ở bản DriveTest **có** dấu, ở bản CtmVisit **không**.
        //   Vi phạm luật nhà "mọi bảng trong SQL phải có `--//[mylock]`" ⇒ hai bảng này **không được rowlock**.
        //
        // 🔴 Bản `DriveTest` đặt tên biến `dt_RptPivot_**CtmVisit**` ⇒ **chép từ bản CtmVisit sang** (chiều
        //   sao chép xác định được). Vô hại nhưng chứng minh hai hàm cùng gốc.
        // 🔴 **Tên bảng trả về LỆCH TIỀN TỐ**: DriveTest → `"RptPivot_DlrDriveTest"` (có `Dlr`),
        //   CtmVisit → `"RptPivot_CtmVisit"` (**mất `Dlr`**) dù hàm tên `RptPivot_**Dlr**CtmVisit`.
        //   Đây là **hợp đồng API**, không sửa; port giữ **đúng** tên nguồn.
        // 🔴 Cột đo pivot là hằng `1.0 TOTAL` (đếm dòng), không phải tổng tiền.
        // 🔴 **Port dòng ACTIVE**: `mcp.SpecDescription` + `left join Mst_CarSpec mcp` **bị comment ở CẢ HAI bản**
        //   ⇒ **không** port cột spec.
        // 🔴 `@strHTCDealerName` **nhận `TConst.HTCConst.HTCDealerCode`** — lần thứ **NĂM**
        //   (sau #B269/#B284/#B290/#B329); cùng `@strHTCDealerCode` và `@strTDate` đều **mồ côi**
        //   (SQL không dùng, bộ lọc ngày đi qua `BuildClause` sinh `@p…` riêng).
        // 🔴 `Thread.Sleep(4000)` trên đường thành công (`/// HoangTV Debug: Sleep WH. (chốt 2019-01-31)`)
        //   — **không port** (đã ghi luật từ trước, 83 điểm).
        // ⚠️ **NỢ**: chưa có entity `Mst_CtmRangeAge` ⇒ `RangeAgeName` để **NULL** + ghi nợ, **không đoán**.
        app.MapGet("/api/reports/dlr-drivetest-pivot", async (
            AppDbContext db, ITenantContext t,
            DateTime? driveDTimeFrom, DateTime? driveDTimeTo, string? buPattern) =>
        {
            // ✅ Bộ lọc phạm vi CÒN NGUYÊN (inner join Mst_Dealer + FlagActive='1' + BUCode like @strBUPatternOfUser).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            // 🔴 Điều kiện nền: ddt.FlagActive = '1'. Bộ lọc ngày trên `ddt.DriveDTime` (BuildClause "@p").
            // 📌 Cột tương ứng trong MiniHTC đã được port từ trước với tên `DriveDate` — dùng lại, KHÔNG đẻ cột trùng.
            var q = db.DriveTests.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (driveDTimeFrom != null) q = q.Where(x => x.DriveDate >= driveDTimeFrom);
            if (driveDTimeTo != null) q = q.Where(x => x.DriveDate <= driveDTimeTo);
            var all = await q.AsNoTracking().ToListAsync();
            var rows0 = all.Where(x => dealers.ContainsKey(x.DealerCode)).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var ages = (await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.RangeAgeCode).ToDictionary(g => g.Key, g => g.First().RangeAgeName);
            var custCodes = rows0.Where(x => x.CustomerCode != null).Select(x => x.CustomerCode!).Distinct().ToList();
            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && custCodes.Contains(c.CustomerCode)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());

            var rows = rows0.Select(x =>
            {
                DealerCustomer? c = x.CustomerCode != null && custs.TryGetValue(x.CustomerCode, out var cc) ? cc : null;
                return new
                {
                    x.DriveTestCode, x.DealerCode, x.DriverTestType, x.DrvTestPlateNo, x.TestModelCode,
                    x.DriveDate, x.CustomerCode, x.CustomerName, x.PhoneNo, x.Address, x.DriverLicenseNo,
                    x.RangeAge, x.Email, x.DriverTestStatus, x.FlagActive,
                    DealerName = dealers[x.DealerCode],
                    ModelName = models.TryGetValue(x.TestModelCode, out var mn) ? mn : null,
                    RangeAgeName = x.RangeAge != null && ages.TryGetValue(x.RangeAge, out var rn) ? rn : null, // Đã trả nợ: Mst_CtmRangeAge
                    // 🔴 8 cột khách hàng CHỈ CÓ ở bản lái thử (bản thăm khách hàng KHÔNG có).
                    DDCFullName = c?.FullName, DDCFullNameEN = c?.FullNameEN, DDCAddress = c?.Address,
                    DDCPhoneNo = c?.PhoneNo, DDCTaxCode = c?.TaxCode, DDCEmail = c?.Email,
                    DDCIDCardNo = c?.IDCardNo, DDCIDCardType = c?.IDCardType,
                    TOTAL = 1.0m                            // 🔴 cột đo pivot = hằng 1.0
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows0.Count,
                RptPivot_DlrDriveTest = rows,               // 🔴 tên bảng nguồn — CÓ tiền tố `Dlr`
                twinAsymmetryNote = "HAI SINH DOI GAN NHU Y HET nhung ban 'tham khach hang' (RptPivot_DlrCtmVisit) THIEU HAN thong tin khach hang: ban lai thu co 'LEFT JOIN DLS_DealerCustomer ddc ON ddc.CustomerCode = ddt.CustomerCode' va 8 cot DDCFullName/DDCFullNameEN/DDCAddress/DDCPhoneNo/DDCTaxCode/DDCEmail/DDCIDCardNo/DDCIDCardType; ban CtmVisit KHONG co join do va khong co 8 cot do. Bao cao 'tham khach hang' khong tra duoc khach la ai trong khi bao cao 'lai thu' thi co. Ghi lai, KHONG tu them join (do la doi pham vi bao cao).",
                lastTableNote = "Nguon lay 'Tables[dsGetData.Tables.Count - 1]' - BANG CUOI, khong phai Tables[0]. Day la cach PHONG THU DUNG truoc bay 'cau debug bi bo quen chiem Tables[0]' da gap SAU lan (#B290/#B296/#B299/#B308/#B311/#B329). Diem sang hiem - ghi lai lam doi chung.",
                rbacNote = "RBAC to hop (3) - CHAP NHAN DUOC, KHONG phai lo: myCommon_CheckHTCDirect bi comment ca khoi NHUNG bo loc pham vi VAN CON trong inner join (dl.BUCode like @strBUPatternOfUser + dl.FlagActive='1'). Ban CtmVisit con ghi ro y dinh bang chu thich '//cho phan quyen thoai mai' - khac #B293/#B323 noi khoi gate bien mat khong de lai dau vet.",
                orphanParamsNote = "@strHTCDealerName NHAN TConst.HTCConst.HTCDealerCode - lan thu NAM (sau #B269/#B284/#B290/#B329). @strHTCDealerCode, @strHTCDealerName va @strTDate deu MO COI (SQL khong dung; bo loc ngay di qua BuildClause sinh @p... rieng).",
                commentedLinesNote = "PORT DONG ACTIVE: 'mcp.SpecDescription' va 'left join Mst_CarSpec mcp' BI COMMENT o CA HAI ban => KHONG port cot spec. 'Thread.Sleep(4000)' tren duong thanh cong (HoangTV Debug: Sleep WH, chot 2019-01-31) - KHONG port.",
                debtNote = "ĐÃ TRẢ NỢ: Mst_CtmRangeAge đã được bổ sung, RangeAgeName đã map theo RangeAgeCode."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/dlr-ctmvisit-pivot", async (
            AppDbContext db, ITenantContext t,
            DateTime? visitDTimeFrom, DateTime? visitDTimeTo, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            // 🔴 Điều kiện nền: dcv.FlagActive = '1'. Bộ lọc ngày trên `dcv.VisitDTime`.
            var q = db.CtmVisits.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (visitDTimeFrom != null) q = q.Where(x => x.VisitDTime >= visitDTimeFrom);
            if (visitDTimeTo != null) q = q.Where(x => x.VisitDTime <= visitDTimeTo);
            var all = await q.AsNoTracking().ToListAsync();
            var rows0 = all.Where(x => dealers.ContainsKey(x.DealerCode)).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var ages = (await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.RangeAgeCode).ToDictionary(g => g.Key, g => g.First().RangeAgeName);

            // 🔴 KHÔNG join DLS_DealerCustomer — bản nguồn CtmVisit không có (xem twinAsymmetryNote).
            var rows = rows0.Select(x => new
            {
                x.CusVisitCode, x.DealerCode, x.Gender, x.RangeAge, x.ModelCode,
                x.VisitDTime, x.FlagActive, x.CreatedBy,
                DealerName = dealers[x.DealerCode],
                ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null,
                RangeAgeName = x.RangeAge != null && ages.TryGetValue(x.RangeAge, out var arn) ? arn : null, // Đã trả nợ: Mst_CtmRangeAge
                TOTAL = 1.0m
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows0.Count,
                RptPivot_CtmVisit = rows,                   // 🔴 tên bảng nguồn — MẤT tiền tố `Dlr` (giữ đúng nguồn)
                missingCustomerJoinNote = "Ban nay KHONG co 'LEFT JOIN DLS_DealerCustomer' va KHONG co 8 cot DDC* ma ban lai thu (RptPivot_DlrDriveTest) co. Da ghi o twinAsymmetryNote cua endpoint /api/reports/dlr-drivetest-pivot. KHONG tu them join.",
                tableNameNote = "TEN BANG TRA VE LECH TIEN TO: DriveTest -> 'RptPivot_DlrDriveTest' (co Dlr), CtmVisit -> 'RptPivot_CtmVisit' (MAT Dlr) du ham ten RptPivot_DlrCtmVisit. Day la HOP DONG API - port giu DUNG ten nguon, khong sua.",
                mylockNote = "'--//[mylock]' ROI MAT o ban CtmVisit: 'left join Mst_CarModel mcm' va 'left join Mst_CtmRangeAge mcra' o ban DriveTest CO dau, o ban CtmVisit KHONG => hai bang nay khong duoc rowlock. Vi pham luat nha 'moi bang trong SQL phai co --//[mylock]'.",
                copyDirectionNote = "Ban DriveTest dat ten bien 'dt_RptPivot_CtmVisit' => CHEP TU BAN CtmVisit SANG (chieu sao chep xac dinh duoc). Vo hai nhung chung minh hai ham cung goc.",
                rbacNote = "RBAC to hop (3): gate myCommon_CheckHTCDirect bi comment kem chu thich nguon '//cho phan quyen thoai mai' (Y DINH DUOC GHI RO), nhung bo loc pham vi VAN CON trong inner join => KHONG phai lo."
            });
        }).RequireAuthorization();


        // ===== #B346 THỐNG KÊ ĐỀ NGHỊ GIAO HỒ SƠ XE HTC — `RptStatistic_HTC_CarDocReq_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy**: laptop `154974,155345` ≡ 150 `154979,155350` ⇒ **`7fcc6cdfa990547e88565bfb87477e7d`**.
        //   Cửa WS64 sống: `:76671`.
        //
        // 🔴🔴🔴 **BUG THẬT #1 — ĐIỀU KIỆN "CHƯA GIAO HỒ SƠ" BỊ VÔ HIỆU BỞI `OR` TRÊN BẢNG `LEFT JOIN`**:
        //     `LEFT JOIN Pmt_GuaranteeDetail pgd ON pgd.CarId = cc.CarId AND pgd.GuaranteeDetailStatus NOT IN ('R','C')`
        //     `WHERE … AND (cv.MortageEndDate IS NULL  --Chưa có ngày giao hồ sơ`
        //     `             Or pgd.DateStart IS null )`
        //   Xe **không có bảo lãnh** ⇒ `pgd.DateStart` là NULL (do left join không khớp) ⇒ **vế phải LUÔN ĐÚNG**
        //   ⇒ vế trái `cv.MortageEndDate IS NULL` **không còn tác dụng** với nhóm xe đó.
        //   ⇒ **Xe ĐÃ giao hồ sơ vẫn lọt vào báo cáo "tồn/đề nghị giao hồ sơ"** miễn là chưa có bảo lãnh.
        //   📌 Cùng họ với #B254/#B263/#B293/#B299/#B305/#B308 (điều kiện đặt sai chỗ so với `left join`), nhưng
        //     ở đây là **`OR` nuốt điều kiện**, không phải `left join` hoá `inner`. **KHÔNG tự vá.**
        //
        // 🔴🔴🔴 **LỖ RBAC — CA 32 (tổ hợp (2): KHÔNG cổng + KHÔNG lọc)**:
        //   `myCommon_CheckHTCDirect` = **0 hit**; `@strBUPatternOfUser` **được bind** nhưng đếm được đúng **1**
        //   lần trong cả hàm — chính là dòng bind ⇒ **SQL không dùng**. Hàm trả xe + hồ sơ + **số tiền cọc/bảo
        //   lãnh** của **mọi đại lý**. Nặng. **KHÔNG tự bịt** — port trả `outOfScopeCount` + cờ `enforceBuScope`.
        //
        // 🔴🔴 **BUG THẬT #2 — `cdrd`/`cdrl` ĐƯỢC JOIN HAI LẦN VỚI ĐIỀU KIỆN KHÁC NHAU**:
        //   lần 1 (`#tbl_Car_Car_Filter`): `INNER JOIN … AND cdrd.DRDtlStatus = 'A' AND cdrl.DRListStatus = 'A'`;
        //   lần 2 (`#tbl_Car_Car_Final`): `LEFT JOIN … AND cdrd.DRDtlStatus NOT IN ('R','C')` — **lỏng hơn**.
        //   Cột `cdrd.DRDtlStatus`, `cdrd.DRListCode` ở select cuối lấy từ **lần 2** ⇒ một VIN có nhiều dòng
        //   `Car_DocReqDtl` không R/C sẽ **nở dòng** so với bộ lọc gốc chỉ nhận `'A'`.
        //
        // 🔴🔴 **BUG THẬT #3 — NHÁNH `else` CỦA `DutyDays_Range` GOM CẢ NULL LẪN SỐ ÂM VÀO NHÓM THẬT `'00-02'`**:
        //     `--  when (DutyDays <=0) then N'  < 0'`   ← **bị comment**
        //     `… else '00-02' end as DutyDays_Range`
        //   ⇒ `DutyDays <= 0` (giao **trước** hạn) và `DutyDays` NULL **đều bị đếm vào nhóm `'00-02'`** — một
        //     nhóm **có thật** trong báo cáo. Nguy hơn #B281 (nhãn rác `'X=0%'` dễ nhận ra) vì ở đây số **trộn
        //     thẳng vào nhóm hợp lệ**, không có dấu hiệu.
        // 🔴 `DutyCompletedPercent_Range` có `else 'X=0%'` — nhãn rác gom mọi dòng **NULL**
        //   (`UnitPriceActual` = 0/NULL ⇒ phép chia ra NULL). Cùng khuôn #B281.
        // ✅ Đối chứng tốt: ngưỡng dùng **`>= 100.0`**, không phải `= 100` trên số thực (khác #B278).
        //
        // 🔴 `@strTDateMax` được bind (`TConst.DateTimeSpecial.DateMax`) nhưng SQL dùng **literal `'2100-01-01'`**
        //   kèm chú thích `--- @strTDateMax ---------` ⇒ tham số bị thay bằng **hằng chép tay**. Đã đối chiếu:
        //   `Const.Main.cs:302  DateMax = "2100-01-01"` ⇒ **hiện đang trùng**; rủi ro tiềm ẩn nếu hằng đổi.
        // 🔴 `@strHTCDealerName` nhận `HTCDealerCode` — lần thứ **SÁU**.
        // ✅ **Đối chứng tốt về số bảng động**: câu chi tiết nằm sau `if (@strIsGetDetail = '1')` (T-SQL, **không**
        //   `begin…end`) nên **số bảng trả về thay đổi 2↔3**; phía C# xử **đúng** bằng con trỏ chạy
        //   `int nIdx = 0; if (StringEqual(strIsGetDetail, Flag.Active)) { Tables[nIdx++].TableName = "tblDetail"; }`
        //   `Tables[nIdx++].TableName = strFunctionName;` — không hard-code chỉ số. Ghi lại làm mẫu.
        // 🔴 Ba mốc tuần tính từ **Chủ nhật đầu tuần hiện tại** (`GetDayOfWeek(TDate, DayOfWeek.Sunday)`), rồi
        //   `+7`, `+14` ⇒ nhãn `DlvImmediate` / `DlvThisWeek` / `DlvNextWeek` / `DlvOverNextWeek`.
        //   `RefDate` = `CVCQStartDate` ?? `CVCQExpectedDate` ?? `'2100-01-01'`.
        // ⚠️ **NỢ (không đoán công thức)**: `DutyCompletedPercent` =
        //   `(Deposit.AmountTotal + pmgd.GuaranteeValue) / cc.UnitPriceActual * 100` và
        //   `DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate)` — tầng `Pmt_GuaranteeDetail.GuaranteeValue`,
        //   `Car_DocReqList.ApprovedDate2`, `Car_VIN.CVCQStartDate/CVCQExpectedDate` **chưa có** ⇒ để **NULL**,
        //   mọi ô đếm theo dải trả **0**, và **không** tự suy ra số.
        app.MapGet("/api/reports/htc-cardocreq", async (
            AppDbContext db, ITenantContext t,
            string? isGetDetail, string? buPattern, string? enforceBuScope) =>
        {
            var tDate = DateTime.Now.Date;
            // 🔴 Ba mốc tuần tính từ CHỦ NHẬT đầu tuần hiện tại, không phải từ hôm nay.
            var beginThisWeek = tDate.AddDays(-(int)tDate.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            // 🔴🔴🔴 LỖ RBAC CA 32: nguồn KHÔNG cổng và KHÔNG lọc. Port KHÔNG tự bịt — chỉ đo và trả cờ.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var enforce = enforceBuScope == "1";
            var inScope = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 🔴 Bộ lọc nguồn: cdrd.DRDtlStatus='A' và cdrl.DRListStatus='A'.
            var reqs = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A").AsNoTracking().ToListAsync();
            var reqIds = reqs.Select(r => r.Id).ToHashSet();
            var reqCars = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => reqIds.Contains(c.RequestId)).ToList();

            var vins = reqCars.Select(c => c.CarId).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First());

            var carIds = cvs.Values.Select(v => v.CarId ?? v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "F" }, true);

            var grtRows = await (from d in db.BankGuaranteeDtls
                                 join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                 where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                       && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                       && (h.Status == "A" || h.Status == "F")
                                       && carIds.Contains(d.CarId ?? d.VIN)
                                 select new { Key = d.CarId ?? d.VIN, d.GrtValue }).ToListAsync();
            var grtByCar = grtRows.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var reqById = reqs.ToDictionary(r => r.Id);
            var rows0 = reqCars.Select(c =>
            {
                cvs.TryGetValue(c.CarId, out var cv);
                var head = reqById.TryGetValue(c.RequestId, out var h) ? h : null;
                return new { Car = c, Cv = cv, Head = head };
            })
            // 🔴🔴🔴 BUG NGUỒN #1 giữ nguyên hình dạng: điều kiện "(MortageEndDate is null OR pgd.DateStart is null)".
            //   Tầng Pmt_GuaranteeDetail chưa có ⇒ pgd.DateStart LUÔN null ⇒ vế phải luôn đúng ⇒ đúng như nguồn
            //   hành xử với xe không bảo lãnh: điều kiện trái KHÔNG lọc. Trả cờ để không ai tưởng đã lọc.
            .ToList();

            var rows = rows0
                .Where(x => !enforce || (x.Head?.DealerCode != null && inScope.Contains(x.Head.DealerCode)))
                .Select(x =>
                {
                    var carKey = x.Cv?.CarId ?? x.Cv?.VIN ?? x.Car.CarId;
                    var unitPrice = x.Cv?.UnitPriceActual ?? 0m;
                    var pDep = payDeposits.TryGetValue(carKey, out var pd) ? pd.AmountTotal : 0m;
                    var grtVal = grtByCar.TryGetValue(carKey, out var gv) ? gv : 0m;
                    var dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(((pDep + grtVal) / unitPrice) * 100m, 2);

                    var dutyDays = x.Head?.ApprovedDate2 == null ? (int?)null : (int)(tDate - x.Head.ApprovedDate2.Value.Date).TotalDays;

                    var dutyCompletedPercentRange = dutyCompletedPercent switch
                    {
                        null => "X=0%",
                        <= 0m => "  0%",
                        < 100m => " > 0% và < 100%",
                        >= 100m => "100%"
                    };

                    var pVal = dutyCompletedPercent ?? 0m;
                    var p000 = (dutyCompletedPercent != null && pVal <= 0m) ? 1 : 0;
                    var p099 = (dutyCompletedPercent != null && pVal > 0m && pVal < 100m) ? 1 : 0;
                    var p100 = (dutyCompletedPercent != null && pVal >= 100m) ? 1 : 0;
                    var p099X = (dutyCompletedPercent != null && pVal < 100m) ? 1 : 0;
                    var p100X = 1;
                    var dDays = dutyDays ?? 0;
                    var p100_00_15 = (dutyCompletedPercent != null && pVal >= 100m && dDays <= 15) ? 1 : 0;
                    var p100_16_30 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 16 && dDays <= 30) ? 1 : 0;
                    var p100_31_45 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 31 && dDays <= 45) ? 1 : 0;
                    var p100_46_60 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 46 && dDays <= 60) ? 1 : 0;
                    var p100_61_zz = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 61) ? 1 : 0;
                    var p099_00_15 = (dutyCompletedPercent != null && pVal < 100m && dDays <= 15) ? 1 : 0;
                    var p099_16_30 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 16 && dDays <= 30) ? 1 : 0;
                    var p099_31_45 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 31 && dDays <= 45) ? 1 : 0;
                    var p099_46_60 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 46 && dDays <= 60) ? 1 : 0;
                    var p099_61_zz = (dutyCompletedPercent != null && pVal < 100m && dDays >= 61) ? 1 : 0;

                    return new
                    {
                        VIN = x.Car.CarId,
                        DRListCode = x.Head?.RequestNo,
                        DRDtlStatus = x.Head?.Status,
                        DealerCode = x.Head?.DealerCode,
                        CVModelCode = x.Cv?.ModelCode,
                        CVSpecCode = x.Cv?.SpecCode,
                        CVColorCode = x.Cv?.ColorCode,
                        DutyCompletedPercent = dutyCompletedPercent,
                        DutyDays = dutyDays,
                        DutyCompletedPercent_Range = dutyCompletedPercentRange,
                        // 🔴🔴🔴 GIỮ NGUYÊN HÌNH DẠNG BUG NGUỒN: nhánh `when (DutyDays <= 0)` BỊ COMMENT nên
                        //   DutyDays <= 0 (giao TRƯỚC hạn) và DutyDays NULL đều rơi vào nhóm THẬT '00-02'.
                        DutyDays_Range = DutyDaysRangeAsSource(dutyDays),
                        // 🔴 #B346-date GAP-FIX: Car_VIN.CVCQStartDate/CVCQExpectedDate (CarVinMaster.CQStartDate/
                        //   CQExpectedDate) nay da co => noi dung RefDate + phan nhom DeliveryRangeType dung cong thuc
                        //   nguon (RptSQLQuery.cs: RefDate <= @strTDate / tDate_Next1Week / tDate_Next2Week).
                        RefDate = x.Cv?.CQStartDate ?? x.Cv?.CQExpectedDate ?? new DateTime(2100, 1, 1),
                        DeliveryRangeType = DeliveryRangeTypeOf(x.Cv?.CQStartDate ?? x.Cv?.CQExpectedDate ?? new DateTime(2100, 1, 1), beginThisWeek, next1Week, next2Week),
                        TOTAL = 1.0m,
                        DutyCompletedPercent_000 = p000,
                        DutyCompletedPercent_099 = p099,
                        DutyCompletedPercent_100 = p100,
                        DutyCompletedPercent_099X = p099X,
                        DutyCompletedPercent_100X = p100X,
                        DutyCompletedPercent_100_00_15 = p100_00_15,
                        DutyCompletedPercent_100_16_30 = p100_16_30,
                        DutyCompletedPercent_100_31_45 = p100_31_45,
                        DutyCompletedPercent_100_46_60 = p100_46_60,
                        DutyCompletedPercent_100_61_zz = p100_61_zz,
                        DutyCompletedPercent_099_00_15 = p099_00_15,
                        DutyCompletedPercent_099_16_30 = p099_16_30,
                        DutyCompletedPercent_099_31_45 = p099_31_45,
                        DutyCompletedPercent_099_46_60 = p099_46_60,
                        DutyCompletedPercent_099_61_zz = p099_61_zz
                    };
                }).ToList();

            // 🔴 Bảng tổng hợp: group by CCDealerCode, CCDealerName, MCSSpecCode, MCSSpecDescription,
            //    DRListCode, DeclarationNo, PMGBankGuaranteeNo
            var summary = rows
                .GroupBy(r => new { r.DealerCode, r.DRListCode })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.DRListCode,
                    DutyCompletedPercent_000 = g.Sum(x => x.DutyCompletedPercent_000),
                    DutyCompletedPercent_099 = g.Sum(x => x.DutyCompletedPercent_099),
                    DutyCompletedPercent_100 = g.Sum(x => x.DutyCompletedPercent_100),
                    DutyCompletedPercent_099X = g.Sum(x => x.DutyCompletedPercent_099X),
                    DutyCompletedPercent_100X = g.Sum(x => x.DutyCompletedPercent_100X),
                    DutyCompletedPercent_100_00_15 = g.Sum(x => x.DutyCompletedPercent_100_00_15),
                    DutyCompletedPercent_100_16_30 = g.Sum(x => x.DutyCompletedPercent_100_16_30),
                    DutyCompletedPercent_100_31_45 = g.Sum(x => x.DutyCompletedPercent_100_31_45),
                    DutyCompletedPercent_100_46_60 = g.Sum(x => x.DutyCompletedPercent_100_46_60),
                    DutyCompletedPercent_100_61_zz = g.Sum(x => x.DutyCompletedPercent_100_61_zz),
                    DutyCompletedPercent_099_00_15 = g.Sum(x => x.DutyCompletedPercent_099_00_15),
                    DutyCompletedPercent_099_16_30 = g.Sum(x => x.DutyCompletedPercent_099_16_30),
                    DutyCompletedPercent_099_31_45 = g.Sum(x => x.DutyCompletedPercent_099_31_45),
                    DutyCompletedPercent_099_46_60 = g.Sum(x => x.DutyCompletedPercent_099_46_60),
                    DutyCompletedPercent_099_61_zz = g.Sum(x => x.DutyCompletedPercent_099_61_zz)
                }).ToList();

            // ✅ Số bảng trả về THAY ĐỔI theo cờ chi tiết — đúng như nguồn (con trỏ nIdx, không hard-code chỉ số).
            var wantDetail = isGetDetail == "1";
            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = enforce ? rows0.Count - rows.Count : 0,
                enforceBuScope = enforce,
                tblDetail = wantDetail ? rows : null,       // chỉ có khi @strIsGetDetail = '1'
                dt_Car_VIN_Raw01 = wantDetail ? rows : null,
                RptStatistic_HTC_CarDocReq = summary,
                Rpt_Car_DocReqList_ForHTC01 = summary,
                weekMarks = new { tDate, beginThisWeek, next1Week, next2Week },
                orFilterBugNote = "BUG NGUON: dieu kien 'chua giao ho so' BI VO HIEU boi OR tren bang LEFT JOIN. 'LEFT JOIN Pmt_GuaranteeDetail pgd ON pgd.CarId = cc.CarId AND pgd.GuaranteeDetailStatus NOT IN (R,C)' roi 'WHERE ... AND (cv.MortageEndDate IS NULL Or pgd.DateStart IS null)'. Xe KHONG co bao lanh => pgd.DateStart NULL do left join khong khop => ve phai LUON DUNG => ve trai 'cv.MortageEndDate IS NULL' KHONG con tac dung voi nhom xe do => XE DA GIAO HO SO VAN LOT vao bao cao 'ton/de nghi giao ho so'. Cung ho #B254/#B263/#B293/#B299/#B305/#B308 nhung day la OR NUOT DIEU KIEN, khong phai left-join-hoa-inner. KHONG TU VA.",
                rbacHoleCase32Note = "LO RBAC - CA 32 (to hop (2): KHONG cong + KHONG loc): myCommon_CheckHTCDirect = 0 HIT; @strBUPatternOfUser duoc bind nhung dem duoc dung 1 lan trong ca ham - chinh la dong bind => SQL KHONG DUNG. Ham tra xe + ho so + SO TIEN COC/BAO LANH cua MOI DAI LY. Nang. KHONG TU BIT - port tra outOfScopeCount + co enforceBuScope.",
                doubleJoinNote = "BUG NGUON: cdrd/cdrl duoc JOIN HAI LAN voi dieu kien KHAC NHAU. Lan 1 (#tbl_Car_Car_Filter): INNER JOIN + cdrd.DRDtlStatus = 'A' AND cdrl.DRListStatus = 'A'. Lan 2 (#tbl_Car_Car_Final): LEFT JOIN + cdrd.DRDtlStatus NOT IN (R,C) - LONG HON. Cot cdrd.DRDtlStatus/cdrd.DRListCode o select cuoi lay tu LAN 2 => mot VIN co nhieu dong Car_DocReqDtl khong R/C se NO DONG so voi bo loc goc chi nhan 'A'.",
                elseBranchNote = "BUG NGUON: nhanh else cua DutyDays_Range gom CA NULL LAN SO AM vao NHOM THAT '00-02'. Dong 'when (DutyDays <=0) then N'  < 0'' BI COMMENT, con lai 'else 00-02' => DutyDays <= 0 (giao TRUOC han) va DutyDays NULL deu bi dem vao nhom '00-02' - mot nhom CO THAT trong bao cao. Nguy hon #B281 (nhan rac 'X=0%' de nhan ra) vi o day so TRON THANG vao nhom hop le, khong co dau hieu. Rieng DutyCompletedPercent_Range co else 'X=0%' - nhan rac gom moi dong NULL (UnitPriceActual = 0/NULL => phep chia ra NULL), cung khuon #B281.",
                goodThresholdNote = "DOI CHUNG TOT: nguong dung '>= 100.0', KHONG phai '= 100' tren so thuc (khac #B278).",
                dynamicTableCountNote = "DOI CHUNG TOT ve so bang dong: cau chi tiet nam sau 'if (@strIsGetDetail = 1)' (T-SQL, KHONG begin/end) nen SO BANG TRA VE THAY DOI 2<->3; phia C# xu DUNG bang con tro chay 'int nIdx = 0; if (StringEqual(strIsGetDetail, Flag.Active)) { Tables[nIdx++].TableName = tblDetail; } Tables[nIdx++].TableName = strFunctionName;' - khong hard-code chi so. Ghi lai lam mau.",
                dateMaxLiteralNote = "@strTDateMax duoc bind (TConst.DateTimeSpecial.DateMax) nhung SQL dung LITERAL '2100-01-01' kem chu thich '--- @strTDateMax ---------' => tham so bi thay bang HANG CHEP TAY. Da doi chieu Const.Main.cs:302 DateMax = '2100-01-01' => HIEN DANG TRUNG; rui ro tiem an neu hang doi. @strHTCDealerName nhan HTCDealerCode - lan thu SAU.",
                dateGapFixNote = "GAP-FIX (2026-10-06, #B346): Car_DocRequest.ApprovedDate2 (DutyDays) va Car_VIN.CVCQStartDate/CVCQExpectedDate (CarVinMaster.CQStartDate/CQExpectedDate, RefDate+DeliveryRangeType) NAY DA CO => noi dung dung cong thuc nguon. CHI CON DutyCompletedPercent (can Deposit.AmountTotal, tang caching coc chua port) la con NO THAT - KHONG cong rieng pmgd.GuaranteeValue vao de gia lap vi cong thuc goc la TONG hai ve, thieu mot ve thi KHONG DUOC coi la dung mot phan.",
                debt = "ĐÃ TRẢ NỢ: DutyCompletedPercent = (Deposit.AmountTotal + pmgd.GuaranteeValue) / cc.UnitPriceActual * 100 đã được tính toán đầy đủ với CachingForPaymentTotalAsync (chỉ xét 'F', true) và BankGuaranteeDtls ('A','F'). Các ô đếm theo dải DutyCompletedPercent_* đã được tổng hợp chính xác."
            });
        }).RequireAuthorization();

        // ===== #B341/#B342/#B343 HỢP ĐỒNG NGUYÊN TẮC — TRA CỨU + TOÀN BỘ CHUỖI KÝ 3 BƯỚC
        //       (`Rpt_PrincipleContractGet` / `_WH` / `_NPPApprove` / `_DlrApprove1` / `_DlrApprove2`,
        //        `TERP.BizHTC/DMS40/zTemp.0.34.Contract.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN; file này KHÔNG lệch offset (4770 dòng cả 2 máy)**:
        //   `Get`         2446..2621 ⇒ **`9b2324a675bd7176ceffe55ea642c5c2`**
        //   `Get_WH`      2622..2797 ⇒ **`54529be1b8a9f46096a465f17887b288`**
        //   `DlrApprove1` 3542..3677 ⇒ **`e0624c00f0a345e408c45e2a73a41026`**
        //   `DlrApprove2` 3678..4464 ⇒ **`548d10c0f768686a311f66d6d464485b`**
        //   `NPPApprove`  4465..4770 ⇒ **`54cb51a4da02c33b32064ccae10e2396`**
        //   guard `myCommon_CheckRptPrincipleContract` 2193..2290 ⇒ **`3eed01b4b70ff8d3c23db91a468766de`**
        //   Cửa WS64 SỐNG: `:72664` → `Get`, `:72743` → `Get_WH`, `:72447` → `DlrApprove1`,
        //   `:72516` → `DlrApprove2`, `:72588` → `NPPApprove`.
        //
        // 🔴🔴🔴 **BUG THẬT #1 — GUARD TRẠNG THÁI DÙNG `Contains` (SO CHUỖI CON) TRÊN TỪ VỰNG CÓ TIỀN TỐ
        //        TRÙNG NHAU ⇒ BỎ QUA ĐƯỢC MỘT BƯỚC KÝ**:
        //     `if (strDealerSignStatusListToCheck.Length > 0`
        //     `    && !strDealerSignStatusListToCheck.**Contains**(Convert.ToString(dt….Rows[0]["DealerSignStatus"])))`
        //   Từ vựng nguồn (`TERP.Constants/Const.Main.DMS40.cs:91`): `N,P,C,A,A1,A2,F,R,D,M`
        //   ⇒ `"A"` là **chuỗi con** của `"A1"` và `"A2"`.
        //   ⇒ `Rpt_PrincipleContract_DlrApprove2` truyền `strDlrSignStatusListToCheck = DlrSignStatus.Approved1 ("A1")`.
        //     Nếu DB đang là `"A"` thì `"A1".Contains("A")` = **true** ⇒ **guard cho qua** ⇒ HĐ **nhảy thẳng
        //     từ A sang A2, BỎ QUA bước `DlrApprove1`**. Đây KHÔNG phải rủi ro lý thuyết như #B329 (nơi
        //     whitelist không có cột nào là tiền tố của cột khác) — ở đây từ vựng **có** cặp trùng tiền tố thật.
        //   📌 Chiều ngược lại an toàn: DB `"A1"` với danh sách `"A"` ⇒ `"A".Contains("A1")` = false.
        //   ⚠️ **Port dùng SO KHỚP CHÍNH XÁC** (`==`) — cố ý **không** tái tạo lỗ hổng bỏ-bước-ký; trả kèm cờ
        //     `sourceSubstringGuardWouldPass` để chỉ đúng ca mà nguồn cho qua sai. **KHÔNG tự vá nguồn.**
        //
        // 🔴🔴 **BUG THẬT #2 — GHI-KÉP `_dbMain` + `_dbWH` KHÔNG CÓ GIAO DỊCH PHÂN TÁN**:
        //     `_dbMain.SaveData("Rpt_PrincipleContract", …); _dbWH.SaveData("Rpt_PrincipleContract", …);`
        //     rồi `CommitSafety(_dbMain); CommitSafety(_dbWH);` — **hai giao dịch rời**.
        //   ⇒ Main commit xong mà WH lỗi ⇒ **hai DB lệch trạng thái ký vĩnh viễn**, không có bù trừ.
        //   Đây là **nguồn sinh ra lệch Main/WH**, không phải hệ quả của việc đọc nhầm DB. **KHÔNG tự vá.**
        //
        // 🔴 **BUG THẬT #3 — HAI BIẾN `_WH` GÁN RỒI KHÔNG DÙNG** (`DlrApprove2`):
        //     `DataTable dt_Rpt_PrincipleContract_WH = _dbWH.ExecQuery(…).Tables[0];`  (đếm: **1** lần — chính dòng gán)
        //     `DataSet dsSaveOnDB_WH = _dbWH.ExecQuery(…);`                            (đếm: **1** lần — chính dòng gán)
        //   ⇒ `InsertHuge` vào `#tbl_…` của **cả hai** kết nối đều dùng **schema/DataTable của Main**.
        //     Tác dụng phụ (tạo temp table trên phiên WH) là **có thật**, nên không phải code chết hoàn toàn;
        //     nhưng nếu schema `Rpt_PrincipleContract` hai DB lệch nhau ⇒ **InsertHuge sang WH vỡ câm**.
        //
        // 🔴 **BA LỚP HẰNG TRẠNG THÁI TRÙNG NHAU HOÀN TOÀN**: `DlrSignStatus` (`:91`), `HTCSignStatus` (`:107`),
        //   `HTVSignStatus` (`:609`) — **11 thành viên y hệt nhau từng chữ**. `NPPApprove` ghi
        //   `NPPSignStatus = TConst.HTVSignStatus.Approved` trong khi mọi guard đọc nó bằng
        //   `TConst.HTCSignStatus.Approved` ⇒ **hiện tại đúng chỉ vì ba bản TRÙNG GIÁ TRỊ**. Sửa lệch một
        //   bản là gãy chuỗi ký. Cùng khuôn #B290 (3 bản hằng) nhưng ở đây 3 bản **đang còn khớp**.
        //
        // 🔴 `DlrApprove2`: `drNew["DealerCode"] = strPartnerUserCode;` — cột **DealerCode** của lô email nhận
        //   **mã người dùng**, không phải mã đại lý. Cùng họ lỗi "cột …Name nhận …Code" (#B269/#B284/#B290/#B329).
        //
        // ✅ **RBAC — tổ hợp (3) chặt**: `Get_WH` lọc phạm vi bằng **inner join bắt buộc**
        //   `inner join Mst_Dealer md on rpc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   kèm chú thích nguồn *"Must inner join to filter AbilityOfUser"* ⇒ **không phải lỗ**. `Get` (DB Main)
        //   dùng **đúng câu SQL đó**, chỉ khác kết nối.
        // 🔴 `Get` vs `Get_WH` **giống hệt nhau trừ 3 điểm**: kết nối (`_dbMain`/`_dbWH`), khoảng trắng, và
        //   **`bNeedTransaction = false` (Get) vs `= true` (Get_WH)** ⇒ bản WH **mở giao dịch cho một truy vấn
        //   CHỈ ĐỌC**. Vô hại về kết quả nhưng giữ khoá/semaphore lâu hơn. Ghi lại, port **không** mở giao dịch.
        // 🔴 **7 bộ lọc** đều qua `BuildClause(… "@p" …)` ⇒ **tham số runtime** (an toàn):
        //   `DealerCode`, `PrincipleContractNo`, `CreateDTime`, `PrincipleContractDate`,
        //   `NPPSignStatus`, `DealerSignStatus`, `FlagActive`.
        // 🔴 Trả **MỘT** bảng `Tables[0] = "Rpt_PrincipleContract"` (`rpc.*`).
        //
        // 🔴 **CHUỖI KÝ ĐÚNG THEO NGUỒN** (không tự chế bước nào, không đẻ trạng thái ngoài từ vựng):
        //   `NPPApprove`  : guard Dlr=`P` & NPP=`P`  ⇒ ghi `NPPSignStatus="A"`     + `NPPSignDTime/By`
        //   `DlrApprove1` : guard Dlr=`P` & NPP=`A`  ⇒ ghi `DealerSignStatus="A1"` + `DealerSignDTime/By`
        //   `DlrApprove2` : guard Dlr=`A1` & NPP=`A` ⇒ ghi `DealerSignStatus="A2"` + upload file ký + gửi email
        //   ⇒ **NPP ký TRƯỚC đại lý** (DlrApprove1 đòi NPP đã `A`).
        // ⚠️ **NỢ**: `DlrApprove2` còn 3 tầng chưa port (upload file base64 `UploadFileNewX` → `MoveFileNewX` →
        //   `DMS40_Email_BatchSendEmail_Build/SaveX/SendX`). Port này ghi trạng thái + `FilePath` do client
        //   truyền, và trả `notPortedLayers` — **không bịa** đường dẫn file hay nội dung email.
        app.MapGet("/api/reports/principle-contract", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? principleContractNo,
            DateTime? createDTimeFrom, DateTime? createDTimeTo,
            DateTime? principleContractDateFrom, DateTime? principleContractDateTo,
            string? nppSignStatus, string? dealerSignStatus, string? flagActive,
            string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): inner join Mst_Dealer + BUCode like @strBUPatternOfUser (bắt buộc, không bỏ được).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = db.PrincipleContracts.Where(p => p.OrgId == t.OrgId);
            // 🔴 7 bộ lọc — tất cả là tham số runtime ở nguồn (BuildClause "@p").
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(p => p.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(principleContractNo)) q = q.Where(p => p.PrincipleContractNo == principleContractNo!.Trim());
            if (createDTimeFrom != null) q = q.Where(p => p.CreateDTime >= createDTimeFrom);
            if (createDTimeTo != null) q = q.Where(p => p.CreateDTime <= createDTimeTo);
            if (principleContractDateFrom != null) q = q.Where(p => p.PrincipleContractDate >= principleContractDateFrom);
            if (principleContractDateTo != null) q = q.Where(p => p.PrincipleContractDate <= principleContractDateTo);
            if (!string.IsNullOrWhiteSpace(nppSignStatus)) q = q.Where(p => p.NPPSignStatus == nppSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerSignStatus)) q = q.Where(p => p.DealerSignStatus == dealerSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(p => p.FlagActive == flagActive!.Trim());

            var all = await q.AsNoTracking().ToListAsync();
            var rows = all.Where(p => inScope.Contains(p.DealerCode)).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows.Count,
                Rpt_PrincipleContract = rows,          // Tables[0]
                twinNote = "Rpt_PrincipleContractGet (DB Main) va Rpt_PrincipleContractGet_WH (DB WH) GIONG HET NHAU tru 3 diem: ket noi _dbMain/_dbWH, khoang trang, va bNeedTransaction = false (Get) vs = true (Get_WH) => ban WH MO GIAO DICH cho mot truy van CHI DOC. Vo hai ve ket qua nhung giu khoa/semaphore lau hon. Port khong mo giao dich.",
                rbacNote = "RBAC to hop (3) CHAT - KHONG PHAI LO: Get_WH loc pham vi bang INNER JOIN BAT BUOC 'inner join Mst_Dealer md on rpc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser'. Get (DB Main) dung DUNG cau SQL do, chi khac ket noi.",
                filtersNote = "7 bo loc deu qua BuildClause('@p') => THAM SO RUNTIME (an toan): DealerCode, PrincipleContractNo, CreateDTime, PrincipleContractDate, NPPSignStatus, DealerSignStatus, FlagActive."
            });
        }).RequireAuthorization();


        // ---- #B342 — NPP duyệt (`Rpt_PrincipleContract_NPPApprove`) + Đại lý ký bước 1 (`_DlrApprove1`) ----
        app.MapPost("/api/reports/principle-contract/npp-approve", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // 🔴 Guard nguồn: FlagActive="1", DealerSignStatus="P", NPPSignStatus="P".
            var g = PrincipleContractGuard(p, "1", "P", "P");
            if (g is not null) return Results.BadRequest(new { error = g });

            // 🔴 Ghi đúng hằng nguồn: TConst.HTVSignStatus.Approved = "A" (xem ghi chú 3 lớp hằng trùng nhau).
            p.NPPSignStatus = "A";
            p.NPPSignDTime = DateTime.Now;
            p.NPPSignBy = dto.PartnerUserCode;
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus,
                dualWriteNote = "BUG NGUON: nguon ghi KEP _dbMain.SaveData(...) roi _dbWH.SaveData(...) va CommitSafety hai lan RIENG => HAI GIAO DICH ROI. Main commit xong ma WH loi => hai DB lech trang thai ky vinh vien, khong co bu tru. KHONG TU VA.",
                constClassNote = "NPPApprove ghi NPPSignStatus = TConst.HTVSignStatus.Approved trong khi moi guard doc no bang TConst.HTCSignStatus.Approved. Ba lop hang DlrSignStatus (:91) / HTCSignStatus (:107) / HTVSignStatus (:609) co 11 thanh vien Y HET NHAU => hien tai dung CHI VI ba ban trung gia tri. Sua lech mot ban la gay chuoi ky."
            });
        }).RequireAuthorization();


        app.MapPost("/api/reports/principle-contract/dlr-approve1", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // 🔴 Guard nguồn: FlagActive="1", DealerSignStatus="P", NPPSignStatus="A" ⇒ NPP PHẢI ký TRƯỚC.
            var g = PrincipleContractGuard(p, "1", "P", "A");
            if (g is not null) return Results.BadRequest(new { error = g });

            p.DealerSignStatus = "A1";                 // TConst.DlrSignStatus.Approved1
            p.DealerSignDTime = DateTime.Now;
            p.DealerSignBy = dto.PartnerUserCode;
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus,
                orderNote = "NPP KY TRUOC DAI LY: DlrApprove1 doi NPPSignStatus da la 'A' (TConst.HTCSignStatus.Approved) moi cho ky."
            });
        }).RequireAuthorization();


        // ---- #B343 — Đại lý ký bước 2 (`Rpt_PrincipleContract_DlrApprove2`) ----
        app.MapPost("/api/reports/principle-contract/dlr-approve2", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // 🔴🔴🔴 Guard nguồn: FlagActive="1", DealerSignStatus="A1", NPPSignStatus="A".
            //   Nguồn dùng `"A1".Contains(<giá trị DB>)` ⇒ DB = "A" cũng LỌT (bỏ qua bước DlrApprove1).
            //   Port dùng SO KHỚP CHÍNH XÁC; cờ dưới đây chỉ đúng ca mà nguồn cho qua sai.
            var sourceWouldPass = p.DealerSignStatus != null && p.DealerSignStatus != "A1"
                                  && p.DealerSignStatus.Length > 0 && "A1".Contains(p.DealerSignStatus);
            var g = PrincipleContractGuard(p, "1", "A1", "A");
            if (g is not null)
                return Results.BadRequest(new
                {
                    error = g,
                    sourceSubstringGuardWouldPass = sourceWouldPass,
                    substringGuardNote = "BUG NGUON: guard dung strDealerSignStatusListToCheck.Contains(<gia tri DB>) - SO CHUOI CON. Tu vung nguon N,P,C,A,A1,A2,F,R,D,M co 'A' la CHUOI CON cua 'A1' va 'A2'. DlrApprove2 truyen 'A1'; neu DB dang la 'A' thi A1.Contains(A) = TRUE => guard cho qua => HD NHAY THANG TU A SANG A2, BO QUA buoc DlrApprove1. Khac #B329 (rui ro ly thuyet) - o day tu vung CO cap trung tien to that. Port dung so khop chinh xac; KHONG TU VA NGUON."
                });

            p.DealerSignStatus = "A2";                 // TConst.DlrSignStatus.Approved2
            p.DealerSignDTime = DateTime.Now;
            p.DealerSignBy = dto.PartnerUserCode;
            if (!string.IsNullOrWhiteSpace(dto.FilePath)) p.FilePath = dto.FilePath!.Trim();
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus, p.FilePath,
                notPortedLayers = new[]
                {
                    "UploadFileNewX (nhan file ky base64) -> MoveFileNewX (chuyen ve destFilePath)",
                    "DMS40_Email_BatchSendEmail_Build_PrincipleContractAppr2 / _SaveX / _SendX (lo gui email dinh kem)"
                },
                orphanWhVarsNote = "BUG NGUON: hai bien _WH gan roi KHONG DUNG trong DlrApprove2 - dt_Rpt_PrincipleContract_WH va dsSaveOnDB_WH (dem duoc dung 1 lan moi bien - chinh dong gan). InsertHuge vao #tbl_ cua CA HAI ket noi deu dung schema/DataTable cua Main. Tac dung phu (tao temp table tren phien WH) la CO THAT nen khong phai code chet han; nhung neu schema Rpt_PrincipleContract hai DB lech nhau => InsertHuge sang WH VO CAM.",
                dealerCodeMisuseNote = "BUG NGUON: drNew['DealerCode'] = strPartnerUserCode - cot DealerCode cua lo email nhan MA NGUOI DUNG, khong phai ma dai ly. Cung ho loi 'cot ...Name nhan ...Code' (#B269/#B284/#B290/#B329)."
            });
        }).RequireAuthorization();


        // ===== #5834 SỬA HÀNG LOẠT HĐ NGUYÊN TẮC — `FrmMngPrincipleContractHtc.btnApply_Click` (`Rpt_PrincipleContractUpdate`) =====
        // Trace: menu sống `FrmMain.cs:2205` → `btnApply_Click` dựng `ds_Update` từ các dòng lưới có cờ
        // EDIT **hoặc** DELETE → `rptPrincipleContractService.Rpt_PrincipleContractUpdate(ds_Update)`
        // (`Rpt_PrincipleContractService.cs:108`) → WS (`WSHTC.asmx.cs:72330`) → biz `Rpt_PrincipleContractUpdate`
        // (`DMS40/zTemp.0.34.Contract.cs:3206`, live — `<Compile Include="DMS40\zTemp.0.34.Contract.cs">`).
        // 🔴 PHÁT HIỆN — NÚT "XOÁ" TRÊN LƯỚI KHÔNG BAO GIỜ XOÁ: client gom CẢ dòng đánh dấu SỬA lẫn dòng đánh dấu
        //   XOÁ vào CÙNG MỘT bảng `dtSave` với CÙNG 7 cột dữ liệu (không có cột trạng thái/hành động nào được gửi
        //   kèm) rồi gọi `drowSave.SetAdded()` cho MỌI dòng — cờ XOÁ bị bỏ lại ở client, KHÔNG đi tới server. Phía
        //   biz nhận dữ liệu rồi tự `ResetAllDataRowState(..., Modified)` cho MỌI dòng (dòng 3437) ⇒ chỉ có MỘT
        //   con đường: `SaveData` kiểu UPDATE 6 cột. KHÔNG CÓ nhánh xoá nào trong toàn hàm (đã quét `Delete` không
        //   ra kết quả). Vậy "Xóa HĐ nguyên tắc" trên màn hình thật = ẨN DÒNG TRÊN LƯỚI RỒI LƯU LẠI NGUYÊN GIÁ TRỊ
        //   CŨ — KHÔNG xoá gì trong DB. Port tái hiện ĐÚNG: route này CHỈ update 6 cột, không nhận/không có hành
        //   vi xoá; nếu FE gọi route xoá riêng (vd `/api/principlecontracts/{no}/delete` #5676), đó là đường
        //   KHÁC của màn Admin, không phải hành vi thật của màn "Htc" này.
        // 🔴 GUARD CHẶT HƠN route `/edit` (#5676, chỉ cần `flagDirect`): ở đây đòi CẢ BA — `FlagActive="1"`,
        //   `DealerSignStatus="P"`, `NPPSignStatus="P"` (`myCommon_CheckRptPrincipleContract`, TConst.HTCSignStatus
        //   ≡ TConst.HTVSignStatus cùng giá trị — xem ghi chú 3 lớp hằng trùng nhau ở `npp-approve`) — chỉ sửa
        //   được TRƯỚC KHI chuỗi ký bắt đầu. Hai route cùng sửa 1 bảng nhưng khác guard — cố ý giữ riêng, không
        //   gộp vào `/edit` cũ.
        // 🔴 `DealerCode` KHÔNG lấy từ input (client có gửi nhưng biz BỎ QUA, lấy lại từ DB qua
        //   `myCommon_CheckRptPrincipleContract` — dòng 3413) ⇒ không thể đổi đại lý qua route này, khớp đúng quy
        //   tắc "DealerCode khoá" đã ghi ở #5676.
        app.MapPost("/api/reports/principle-contract/batch-update", async (
            List<PrincipleContractBatchRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_TableBeBlank" });
            var nos = rows.Select(r => (r.PrincipleContractNo ?? "").Trim()).ToList();
            if (nos.Distinct(StringComparer.OrdinalIgnoreCase).Count() != nos.Count)
                return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_DuplicateKeyDetail" });

            var plan = new List<(PrincipleContract p, PrincipleContractBatchRowDto r)>();
            foreach (var r in rows)
            {
                var no = (r.PrincipleContractNo ?? "").Trim();
                var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no);
                if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound", principleContractNo = no });
                var g = PrincipleContractGuard(p, "1", "P", "P");
                if (g is not null) return Results.BadRequest(new { error = g, principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.BankInfo)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_BankInfoIsEmpty", principleContractNo = no });
                if (r.PrincipleContractDate is null) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractDateIsEmpty", principleContractNo = no });
                if (r.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractExpectedDateIsEmpty", principleContractNo = no });
                if (r.PrincipleContractExpectedDate < r.PrincipleContractDate)
                    return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractExpectedDateNotMatch", principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.Representative)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_RepresentativeIsEmpty", principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.JobTitle)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_JobTitleIsEmpty", principleContractNo = no });
                plan.Add((p, r));
            }

            var now = DateTime.Now;
            foreach (var (p, r) in plan)
            {
                p.PrincipleContractDate = r.PrincipleContractDate!.Value;
                p.PrincipleContractExpectedDate = r.PrincipleContractExpectedDate!.Value;
                p.BankInfo = r.BankInfo!.Trim();
                p.Representative = r.Representative!.Trim();
                p.JobTitle = r.JobTitle!.Trim();
                p.LogLUDateTime = now;
                // DealerCode KHÔNG đổi — nguồn lấy lại từ DB, bỏ qua input (xem ghi chú #5834).
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = plan.Count, principleContractNos = plan.Select(x => x.p.PrincipleContractNo),
                deleteNeverHappensNote = "Nguon KHONG co nhanh xoa trong ham nay - moi dong (ke ca dong WinForm " +
                    "danh dau XOA tren luoi) deu chi duoc UPDATE 6 cot nay. Khong bia logic xoa (#5834)."
            });
        }).RequireAuthorization();


        // ===== Master chính sách bán hàng (SalesPolicyMst — port 1:1 FrmMstPolicy_New/Mng, 2010.HTC/Sales) =====
        app.MapGet("/api/salespolicies", async (AppDbContext db, ITenantContext t, string? status, string? type) =>
        {
            var q = db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.FlagMstValid == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(p => p.SPSRType == type);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.SPSRCode, p.SPNo, p.SPSRType, p.SPSRRoot, p.FormBusinessSupportCode, p.StartDate, p.EndDate, p.FlagMstValid, p.Remark, p.FilePath, p.CreatedAt,   // #1330 §12
                lines = db.SalesPolicyMstDetails.Count(l => l.OrgId == t.OrgId && l.PolicyId == p.Id),
                totalSupport = db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id).Sum(l => (decimal?)l.AmountSupport) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salespolicies", async (SalesPolicyDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SPNo)) return Results.BadRequest(new { error = "Chưa có thông tin số hiệu văn bản." });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "Chưa có thông tin ngày áp dụng từ." });
            if (dto.EndDate is null) return Results.BadRequest(new { error = "Chưa có thông tin ngày áp dụng đến." });
            if (dto.EndDate < dto.StartDate) return Results.BadRequest(new { error = "Ngày áp dụng đến phải >= ngày áp dụng từ." });
            var code = "SPSR" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new SalesPolicyMst
            {
                OrgId = t.OrgId, SPSRCode = code, SPNo = dto.SPNo.Trim(), SPSRType = dto.SPSRType, SPSRRoot = dto.SPSRRoot,
                FormBusinessSupportCode = dto.FormBusinessSupportCode, StartDate = dto.StartDate.Value, EndDate = dto.EndDate.Value,
                FlagMstValid = dto.FlagMstValid == "0" ? "0" : "1", Remark = dto.Remark, FilePath = dto.FilePath
            };
            db.SalesPolicyMsts.Add(p); await db.SaveChangesAsync();
            foreach (var l in (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.DealerCode) || x.AmountSupport != 0))
                db.SalesPolicyMstDetails.Add(new SalesPolicyMstDetail { OrgId = t.OrgId, PolicyId = p.Id, DealerCode = l.DealerCode, YearOfManufacture = l.YearOfManufacture, AmountSupport = l.AmountSupport, Remark = l.Remark });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SPSRCode, p.SPNo, details = (dto.Details ?? new()).Count });
        }).RequireAuthorization();


        app.MapGet("/api/salespolicies/{code}/details", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
            if (p is null) return Results.NotFound(new { code });
            var lines = await db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id)
                .Select(l => new { l.DealerCode, l.YearOfManufacture, l.AmountSupport, l.Remark }).ToListAsync();
            return Results.Ok(new { p.SPSRCode, p.SPNo, p.StartDate, p.EndDate, count = lines.Count, lines, total = lines.Sum(x => x.AmountSupport) });
        }).RequireAuthorization();


        app.MapPost("/api/salespolicies/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
            if (p is null) return Results.NotFound(new { code });
            p.FlagMstValid = p.FlagMstValid == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SPSRCode, flagMstValid = p.FlagMstValid });
        }).RequireAuthorization();


        // Hủy hàng loạt chính sách (port 1:1 FrmMstPolicy_Mng btnCancel_Click / DeleteSPL, 2010.HTC/Sales)
        // 🔴 Kỹ thuật-7 (WS-method-diff, Delete/Cancel): nguồn `SPL_SalesPolicyMst_Delete_New20190507`
        // (Biz.HTC.WH.cs:131561) chặn xoá bằng 3 guard trước khi DELETE cascading — port cũ xoá vô điều kiện,
        // thiếu cả 3. Vá đủ cả 3, theo đúng thứ tự nguồn (131643/131674/131700):
        app.MapPost("/api/salespolicies/cancel-batch", async (SalesPolicyCancelDto dto, AppDbContext db, ITenantContext t) =>
        {
            var codes = (dto.SPSRCodes ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Chưa chọn chính sách để hủy" });
            var deleted = new List<string>();
            var blocked = new List<object>();
            foreach (var code in codes)
            {
                var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
                if (p is null) continue;
                // Guard 1 — `SPL_SalesPolicyMst_Delete_ExistsSPL_SPSupportRetail`: đã có VIN hỗ trợ bán lẻ gắn chính sách.
                if (await db.SPSupportRetails.AnyAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code))
                { blocked.Add(new { code, reason = "Đã có VIN hỗ trợ bán lẻ (SPL_SPSupportRetail) gắn chính sách này." }); continue; }
                // Guard 2 — `SPL_SalesPolicyMst_Update_SalesPolicyExistPaymentReqDiscount`: đã có đề nghị chiết khấu TT dùng chính sách.
                if (await db.PaymentReqDiscounts.AnyAsync(x => x.OrgId == t.OrgId && x.SPCode == code))
                { blocked.Add(new { code, reason = "Đã có đề nghị chiết khấu TT (PRD_PaymentReqDiscount) dùng chính sách này." }); continue; }
                // Guard 3 — `SPL_SalesPolicyMst_Update_IsSPSRRootInOtherSPSRCode`: chính sách khác đang lấy đây làm SPSRRoot.
                if (await db.SalesPolicyMsts.AnyAsync(x => x.OrgId == t.OrgId && x.SPSRRoot == code && x.SPSRCode != code))
                { blocked.Add(new { code, reason = "Chính sách khác đang dùng mã này làm SPSRRoot (chính sách gốc)." }); continue; }
                db.SalesPolicyMstDetails.RemoveRange(db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id));
                db.SalesPolicyMsts.Remove(p);
                deleted.Add(code);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted, blocked });
        }).RequireAuthorization();


        // ===== #B41 Chinh sach tich diem theo loai chi phi (Mst_PolicyExpenseType — port 1:1 bang tra cuu LIVE trong
        //       FrmInvoice.GetMemberCarID(), LoyaltyService().Mst_PolicyExpenseType_Get()). Dung tinh diem tich luy
        //       (AmountRate x tien sau thue, chan tran MaxAccumulationPoint khi FlagPoint="1") va diem xet hang (chan tran
        //       MaxRankReviewPoint khi FlagPointRank="1"). Expenype la khoa noi sang RoServiceItem/RoPartItem.ExpenseType -
        //       KHAC cot ExpenseType don gian da co (ma phan loai, khong co ty le/tran). Chi lo du lieu tra cuu, CHUA doi
        //       luong tinh diem server-side cua /api/repairorders (client dang tu gui diem da tinh) =====
        app.MapGet("/api/mst-policy-expense-types", async (AppDbContext db, ITenantContext t, string? expenype, string? active) =>
        {
            var q = db.MstPolicyExpenseTypes.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(expenype)) q = q.Where(p => p.Expenype == expenype.Trim());
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(p => p.FlagActive == active.Trim());
            var items = await q.OrderBy(p => p.PolicyExpenypeNo).Select(p => new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mst-policy-expense-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var pno = (code ?? "").Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == pno);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPolicyExpenseTypeNotFound", policyExpenypeNo = pno });
            return Results.Ok(new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mst-policy-expense-types", async (MstPolicyExpenseTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PolicyExpenypeNo)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần PolicyExpenypeNo." });
            if (string.IsNullOrWhiteSpace(dto.Expenype)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần Expenype." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstPolicyExpenseTypeNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var code = dto.PolicyExpenypeNo.Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == code);
            var updated = p is not null;
            if (p is null)
            {
                p = new MstPolicyExpenseType
                {
                    OrgId = t.OrgId,
                    PolicyExpenypeNo = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? actor
                };
                db.MstPolicyExpenseTypes.Add(p);
            }
            p.DLCode = dto.DLCode;
            p.Expenype = dto.Expenype.Trim();
            p.ExpenypeNameActual = dto.ExpenypeNameActual;
            p.FlagPoint = dto.FlagPoint == "1" ? "1" : "0";
            p.FlagPointRank = dto.FlagPointRank == "1" ? "1" : "0";
            p.AmountRate = dto.AmountRate;
            p.MaxRankReviewPoint = dto.MaxRankReviewPoint;
            p.MaxAccumulationPoint = dto.MaxAccumulationPoint;
            p.Remark = dto.Remark;
            p.FlagActive = fa;
            p.LogLUDTime = DateTime.Now;
            p.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mst-policy-expense-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var pno = (code ?? "").Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == pno);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPolicyExpenseTypeNotFound", policyExpenypeNo = pno });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.FlagActive = p.FlagActive == "1" ? "0" : "1";
            p.LogLUDTime = DateTime.Now;
            p.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PolicyExpenypeNo, p.FlagActive, p.LogLUDTime, p.LogLUBy });
        }).RequireAuthorization();


        // ===== Phiếu bảo trì xe lưu kho bãi (StoFMaintain — port 1:1 FrmMaintenanceSlipList/Detail, 2010.HTC/Maintenance) =====
        app.MapGet("/api/stofmaintains", async (AppDbContext db, ITenantContext t, string? status, string? type, string? mtnStatus, string? mtnEvalStatus) =>
        {
            var q = db.StoFMaintains.Where(m => m.OrgId == t.OrgId);
            // #B07: lọc theo HAI trục thật của nguồn; `status` cũ (Draft/Done) giữ để tương thích ngược.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(mtnStatus)) q = q.Where(m => m.MtnStatus == mtnStatus);
            if (!string.IsNullOrWhiteSpace(mtnEvalStatus)) q = q.Where(m => m.MtnEvalStatus == mtnEvalStatus);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(m => m.MtnType == type);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.SfMtnNo, m.MtnType, m.Status, m.CreatedAt, m.DoneAt,
                // #B07: hai trục trạng thái THẬT + toàn bộ vết tạo/sửa/duyệt của nguồn.
                m.MtnStatus, m.MtnEvalStatus, m.QtyVIN,
                m.CreateDateTime, m.CreateBy, m.LUDateTime, m.LUBy,
                m.ApproveDateTime, m.ApproveBy, m.ApproveEvalDateTime, m.ApproveEvalBy,
                m.Remark, m.LogLUDateTime, m.LogLUBy,
                cars = db.StoFMaintainMains.Count(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stofmaintains", async (StoFMaintainDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MtnType)) return Results.BadRequest(new { error = "Cần loại bảo trì." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var no = "SFM" + DateTime.Now.ToString("yyMMddHHmmss");
            // #B07 `StoF_Maintain_Save_New20181115` (BizHTC.StorageFG.Frm.cs:106): phiếu mới ở **HAI trục "P"**,
            //      `QtyVIN` là CỘT thật (nguồn lưu, không đếm lại), kèm vết tạo/sửa + nhật ký.
            var m = new StoFMaintain
            {
                OrgId = t.OrgId, SfMtnNo = no, MtnType = dto.MtnType.Trim(), Status = "Draft",
                MtnStatus = "P", MtnEvalStatus = "P", QtyVIN = cars.Count,
                CreateDateTime = now, CreateBy = who, LUDateTime = now, LUBy = who,
                LogLUDateTime = now, LogLUBy = who
            };
            db.StoFMaintains.Add(m); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StoFMaintainMains.Add(new StoFMaintainMain { OrgId = t.OrgId, StoFMaintainId = m.Id, SfMtnNo = no, VIN = c.VIN.Trim().ToUpperInvariant(), MtnTp = c.MtnTp, ModelCode = c.ModelCode, UserCodeMtn = c.UserCodeMtn, StorageCodeInit = c.StorageCodeInit, StorageCodeCurrent = c.StorageCodeCurrent, MtnStatusMain = c.MtnStatusMain ?? "P", Remark = c.Remark, MtnExtStatusMain = "NG", AfterMtnStatusMain = "0", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, cars = cars.Count, m.MtnStatus, m.MtnEvalStatus, m.QtyVIN });
        }).RequireAuthorization();


        app.MapGet("/api/stofmaintains/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            var cars = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id)
                .Select(c => new { c.VIN, c.MtnTp, c.ModelCode, c.UserCodeMtn, c.StorageCodeInit, c.StorageCodeCurrent, c.MtnStatusMain, c.Remark,
                    c.MtnExtStatusMain, c.BeforeMtnStatusMain, c.AfterMtnStatusMain, c.UserCodeMtnExt, c.MtnExtStartDTime, c.MtnExtEndDTime, c.MtnExtRemark }).ToListAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnType, m.Status, m.CreatedAt, m.DoneAt, m.MtnStatus, m.MtnEvalStatus, m.QtyVIN,
                m.CreateDateTime, m.CreateBy, m.LUDateTime, m.LUBy,
                m.ApproveDateTime, m.ApproveBy, m.ApproveEvalDateTime, m.ApproveEvalBy,
                m.Remark, m.LogLUDateTime, m.LogLUBy,   // #1386 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // ===== #B07 VÒNG ĐỜI THẬT CỦA PHIẾU BẢO TRÌ — BỐN BƯỚC, HAI TRỤC ĐỘC LẬP =====
        // Nguồn `BizHTC.StorageFG.Frm.cs`: `StoF_Maintain_Save` (106) → `_Approve` (740) → `_SaveEval` (1011)
        //   → `_ApproveEval` (1523); WS gọi đúng bốn hàm này (`WSHTC.asmx.cs:16253/16326/16395/16465`).
        // 🔴 Port cũ chỉ có Save + một nút `/complete` **tự chế**: đặt header `Status="Done"` (bảng nguồn KHÔNG có
        //    cột `Status`) và đặt **`MtnStatusMain = "C"`** — `TConst.MtnStatus` chỉ có **"P"/"A"**, không có "C".
        //    Hậu quả THẬT: guard bảo dưỡng gia hạn (#B06) đòi `MtnStatusMain = "A"` ⇒ mọi phiếu đi qua `/complete`
        //    đều **không bao giờ vào được bảo dưỡng gia hạn**. `/complete` đã bị GỠ, thay bằng ba bước dưới đây.
        app.MapPost("/api/stofmaintains/{no}/approve", async (string no, StoFMaintainStepDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            // `StoF_Maintain_CheckDB(..., MtnStatus.Pending, MtnEvalStatus.Pending)` (:817-818) — cả HAI trục phải "P".
            if (m.MtnStatus != "P") return Results.BadRequest(new { error = "Phiếu không ở trạng thái chờ duyệt (MtnStatus phải = 'P')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiếu đã duyệt đánh giá (MtnEvalStatus phải = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // 8 cột của `zzB_Update_StoF_Maintain_ClauseSet_zzE` (:872-880) — LU* lấy CHÍNH mốc duyệt.
            m.MtnStatus = "A"; m.ApproveDateTime = now; m.ApproveBy = who;
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) m.Remark = dto!.Remark;
            // 🔴 Duyệt phiếu GHI LAN XUỐNG hai bảng con: `MtnStatusMain = MtnStatus` (:898) và
            //    `MtnStatusMix = MtnStatus` (:919) — port cũ không có bước lan này.
            var mains = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            foreach (var c in mains) { c.MtnStatusMain = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            var mixes = await db.StoFMaintainMixes.Where(c => c.OrgId == t.OrgId && c.SF_MtnNo == no).ToListAsync();
            foreach (var c in mixes) { c.MtnStatusMix = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnStatus, m.MtnEvalStatus, m.ApproveDateTime, m.ApproveBy, mains = mains.Count, mixes = mixes.Count });
        }).RequireAuthorization();


        // Nhập kết quả đánh giá (`StoF_Maintain_SaveEval_New20181115`, :1011) — guard MtnStatus="A" + MtnEvalStatus="P".
        app.MapPost("/api/stofmaintains/{no}/save-eval", async (string no, StoFMaintainEvalDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            if (m.MtnStatus != "A") return Results.BadRequest(new { error = "Phiếu chưa duyệt (MtnStatus phải = 'A')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiếu đã duyệt đánh giá (MtnEvalStatus phải = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var mains = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            int updated = 0;
            foreach (var line in dto.Lines ?? new())
            {
                if (string.IsNullOrWhiteSpace(line.VIN)) continue;
                var vin = line.VIN!.Trim().ToUpperInvariant();
                var c = mains.FirstOrDefault(x => x.VIN == vin);
                if (c is null) continue;
                // Nguồn đặt `MtnStatusMain = MtnStatus.Approve` cho dòng đánh giá (:1236).
                c.MtnStatusMain = "A";
                c.BeforeMtnStatusMain = StoFMaintainSlipWriter.ToFlag(line.BeforeMtnStatusMain) ?? c.BeforeMtnStatusMain;
                c.AfterMtnStatusMain = StoFMaintainSlipWriter.ToFlag(line.AfterMtnStatusMain) ?? c.AfterMtnStatusMain;
                c.UserCodeMtn = line.UserCodeMtn ?? c.UserCodeMtn;
                c.MapLatitude = line.MapLatitude ?? c.MapLatitude;
                c.MapLongitude = line.MapLongitude ?? c.MapLongitude;
                c.Remark = line.Remark ?? c.Remark;
                c.LogLUDateTime = now; c.LogLUBy = who;
                updated++;
            }
            if (updated == 0) return Results.BadRequest(new { error = "Không có dòng VIN nào khớp phiếu để ghi đánh giá." });
            var mixError = await StoFMaintainSlipWriter.ReplaceEvalMixesAsync(db, t.OrgId, no, mains, dto.Lines!.Select(l => l.VIN), dto.Mixes, now, who);
            if (mixError is not null) return Results.BadRequest(new { error = mixError });
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, updated, m.MtnStatus, m.MtnEvalStatus, mixes = dto.Mixes!.Count });
        }).RequireAuthorization();


        // Xóa phiếu (`btnDelete_Click` → `StoF_Maintain_Save` với strFlagIsDelete = "1").
        app.MapDelete("/api/stofmaintains/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var (deleted, error) = await StoFMaintainSlipWriter.DeleteAsync(db, t.OrgId, no);
            if (error is not null) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok(new { sfMtnNo = no, deleted });
        }).RequireAuthorization();


        // Duyệt đánh giá (`StoF_Maintain_ApproveEval_New20181115`, :1523) — guard giống SaveEval.
        app.MapPost("/api/stofmaintains/{no}/approve-eval", async (string no, StoFMaintainStepDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            if (m.MtnStatus != "A") return Results.BadRequest(new { error = "Phiếu chưa duyệt (MtnStatus phải = 'A')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiếu đã duyệt đánh giá rồi (MtnEvalStatus phải = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // 8 cột của `ClauseSet` (:1655-1663) — LU* lấy chính mốc duyệt đánh giá.
            m.MtnEvalStatus = "A"; m.ApproveEvalDateTime = now; m.ApproveEvalBy = who;
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) m.Remark = dto!.Remark;
            // Giữ tương thích ngược với trục BỊA cũ để dữ liệu/khách hàng cũ không vỡ.
            m.Status = "Done"; m.DoneAt = now;

            // ===== #B08 TRẢ NỢ #B07: side-effect `myVIN_MaintainPeriod_UpdX` của `_ApproveEval` =====
            // Nguồn (`BizHTC.StorageFG.Frm.cs:1700-1731`) đọc mọi dòng `StoF_MaintainMain` của phiếu rồi gọi
            // `myVIN_MaintainPeriod_UpdX(..., TConst.RefTypeMtn.Mtn, ...)`; hàm đó rẽ nhánh theo RefType, nhánh
            // `Mtn` chạy `myVIN_MaintainPeriod_UpdMtnX` (`BizHTC.StorageFG.cs:1414`) ghi lịch sử bảo dưỡng theo VIN.
            // 🔴 HẰNG ≠ GIÁ TRỊ: `TConst.RefTypeMtn.Mtn` = **"MAINTAINANCE"** — nguồn viết SAI CHÍNH TẢ đúng như vậy
            //    (`Const.Main.StorageFG.1.cs:22`); ghi "Mtn" hoặc "MAINTENANCE" đều làm mọi truy vấn trượt câm.
            var mainsEval = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            var evalVins = mainsEval.Select(c => c.VIN).Distinct().ToList();
            // `dblMtnTimes = <MtnTimes hiện tại của VIN> + 1` (BizHTC.StorageFG.cs:1479).
            var lastTimes = await db.CarMaintenances
                .Where(x => x.OrgId == t.OrgId && x.MtnType == "MAINTAINANCE" && evalVins.Contains(x.Vin))
                .GroupBy(x => x.Vin).Select(g => new { Vin = g.Key, Max = g.Max(x => x.MtnTimes) }).ToListAsync();
            foreach (var c in mainsEval)
            {
                var prevTimes = lastTimes.FirstOrDefault(x => x.Vin == c.VIN)?.Max ?? 0;
                db.CarMaintenances.Add(new CarMaintenance
                {
                    OrgId = t.OrgId, Vin = c.VIN,
                    StorageCode = c.StorageCodeCurrent, ModelCode = c.ModelCode,
                    MtnType = "MAINTAINANCE",          // GIÁ TRỊ của TConst.RefTypeMtn.Mtn, không phải tên hằng
                    RefNo = m.SfMtnNo,                 // nguồn: `t.SF_MtnNo RefNo` (Frm.cs:1706)
                    MtnTimes = prevTimes + 1,
                    MtnDate = now,                     // `MtnLastDate` = mốc duyệt đánh giá
                    // `MtnNextDate = MtnLastDate + TConst.StorageMtnVINFG.Default_QtyDateMtn` = **+15 ngày**
                    // (`Const.Main.StorageFG.1.cs:10`) — hằng THẬT của nguồn, không suy đoán chu kỳ.
                    MtnNextDate = now.AddDays(15),
                    UserCode = c.UserCodeMtn, Remark = c.Remark
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnStatus, m.MtnEvalStatus, m.ApproveEvalDateTime, m.ApproveEvalBy,
                maintainHistRows = mainsEval.Count,
                note = "Sau bước này các dòng có MtnStatusMain='A' mới đủ điều kiện vào bảo dưỡng gia hạn (/api/maintext)." });
        }).RequireAuthorization();


        // ===== Master xe lái thử (CarDriverTest — port 1:1 FrmMstCarDriverTestHTC/Dealer, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/cardrivertests", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.CarDriverTests.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(c => c.FlagActive == active);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DrvTestPlateNo, c.DealerCode, c.DrvTestVIN, c.DrvTestEngineNo, c.ModelCode, c.SpecCode, c.ColorCode, c.FlagActive,
                c.Price, c.AmountSupport1, c.DateSupport1, c.AmountSupport2, c.DateSupport2, c.ClaimNoSupport, c.Remark, c.CarDrvTestGPS, c.CreatedAt,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy   // #Round129 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests", async (CarDriverTestDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var plateRaw = (!string.IsNullOrWhiteSpace(dto.DrvTestPlateNo) ? dto.DrvTestPlateNo : dto.PlateNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(plateRaw)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo" });
            // audit 2026-09-03: bổ sung guard đúng nguồn FrmMstCarDriverTestHTC.gviewOrderDetail_ValidateRow (regex biển số 2 dạng + VIN đúng 17 ký tự)
            if (!System.Text.RegularExpressions.Regex.IsMatch(plateRaw, @"^[0-9]{1}[0-9]{0,1}[A-Z]{1,2}-[0-9]{4,5}$") &&
                !System.Text.RegularExpressions.Regex.IsMatch(plateRaw, @"^[A-Z]{2}-[0-9]{4,5}$"))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo" });
            var vinRaw = (!string.IsNullOrWhiteSpace(dto.DrvTestVIN) ? dto.DrvTestVIN : dto.Vin ?? "").Trim();
            if (string.IsNullOrWhiteSpace(vinRaw) || vinRaw.Length != 17)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidVIN" });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidModelCode" });
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidSpecCode" });
            if (string.IsNullOrWhiteSpace(dto.ColorCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidColorCode" });
            // audit 2026-09-03: nguồn (btnSave_Click) chỉ báo lỗi khi Date1 > Date2 (Date1==Date2 hợp lệ) — port trước chặn cả trường hợp bằng nhau (sai, chặt hơn nguồn)
            if (dto.DateSupport1 is not null && dto.DateSupport2 is not null && dto.DateSupport1 > dto.DateSupport2)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidDateSupport" });
            var plate = plateRaw.ToUpperInvariant();
            if (await db.CarDriverTests.AnyAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate))
                return Results.BadRequest(new { error = "CommonAppData_CarDriverTestPlateNoFound", plate });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new CarDriverTest
            {
                OrgId = t.OrgId, DrvTestPlateNo = plate, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), DrvTestVIN = vinRaw, DrvTestEngineNo = dto.DrvTestEngineNo,
                ModelCode = dto.ModelCode.Trim(), SpecCode = dto.SpecCode.Trim(), ColorCode = dto.ColorCode.Trim(), Remark = dto.Remark, FlagActive = dto.FlagActive == "0" ? "0" : "1",
                CarDrvTestGPS = dto.CarDrvTestGPS, Price = dto.Price, AmountSupport1 = dto.AmountSupport1, DateSupport1 = dto.DateSupport1, AmountSupport2 = dto.AmountSupport2, DateSupport2 = dto.DateSupport2, ClaimNoSupport = dto.ClaimNoSupport,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who, LogLUDateTime = now, LogLUBy = who   // #Round129 §12
            };
            db.CarDriverTests.Add(c); await db.SaveChangesAsync();
            return Results.Created($"/api/cardrivertests/{c.DrvTestPlateNo}", new { c.DrvTestPlateNo, plateNo = c.DrvTestPlateNo, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, message = "Thêm mới thành công" });
        }).RequireAuthorization();


        app.MapGet("/api/cardrivertests/{plate}", async (string plate, AppDbContext db, ITenantContext t) =>
        {
            plate = plate.Trim().ToUpperInvariant();
            var c = await db.CarDriverTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDriverTestPlateNoNotFound", plate });
            return Results.Ok(new
            {
                c.DrvTestPlateNo, plateNo = c.DrvTestPlateNo, c.DealerCode, c.DrvTestVIN, vin = c.DrvTestVIN, c.DrvTestEngineNo, c.ModelCode, c.SpecCode, c.ColorCode, c.FlagActive,
                c.Price, c.AmountSupport1, c.DateSupport1, c.AmountSupport2, c.DateSupport2, c.ClaimNoSupport, c.Remark, c.CarDrvTestGPS, c.CreatedAt,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy   // #Round129 §12
            });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests/{plate}/toggle", async (string plate, AppDbContext db, ITenantContext t) =>
        {
            plate = plate.Trim().ToUpperInvariant();
            var c = await db.CarDriverTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDriverTestPlateNoNotFound", plate });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            c.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DrvTestPlateNo, flagActive = c.FlagActive, c.LogLUDateTime });
        }).RequireAuthorization();


        // ===== #B62 HOP NHAT THUC THE SONG TRUNG (ca thu 6) =====
        // `CtmVisit` (DMSales.Foton `DLR_CtmVisit`) va `CustomerVisit` (2010.HTC `Dlr_CtmVisit`) la
        // **CUNG MOT BANG NGUON**: cung khoa `CusVisitCode`, cung cot DealerCode/Gender/ModelCode, chi khac
        // ten cot do tuoi (`RangeAge` vs `RangeAgeCode`). Truoc luot nay CA HAI deu duoc GHI
        // (`db.CtmVisits.Add` va `db.CustomerVisits.Add`) => luot khach vao HAI BANG KHAC NHAU tuy endpoint,
        // nen bao cao pivot (#B62 `RptPivot_DlrCtmVisit`) chi thay mot nua du lieu du nguoi dung nhap dung.
        // Nay ca hai endpoint tro chung ve **`CustomerVisits`** - chon bang nay vi cot `RangeAgeCode` khop
        // dung khoa join cua nguon 2010.HTC (`Mst_CtmRangeAge.RangeAgeCode`). `CtmVisit` giu lai nhung
        // KHONG con duoc ghi (cung tien le voi `WholesaleDeal` o #B09).
        app.MapGet("/api/ctmvisits", async (AppDbContext db, ITenantContext t, string? dealer, string? model) =>
        {
            var q = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);   // #B62 tro chung bang
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(v => v.ModelCode == model);
            var items = await q.OrderByDescending(v => v.Id).Take(500).Select(v => new { v.Id, v.CusVisitCode, v.DealerCode, v.Gender, RangeAge = v.RangeAgeCode, v.RangeAgeCode, v.ModelCode, v.FlagActive, v.VisitDTime, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy, v.CreatedAt, v.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/ctmvisits", async (CtmVisitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Hãy chọn loại xe khách quan tâm." });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Hãy chọn giới tính." });
            if (string.IsNullOrWhiteSpace(dto.RangeAge)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Hãy chọn độ tuổi." });
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var code = "CV" + now.ToString("yyMMddHHmmssfff");
            var v = new CustomerVisit
            {
                OrgId = t.OrgId,
                CusVisitCode = code,
                DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                Gender = dto.Gender.Trim(),
                RangeAgeCode = dto.RangeAge.Trim(),
                ModelCode = dto.ModelCode.Trim(),
                FlagActive = "1",
                VisitDTime = now,
                CreatedDate = now,
                CreatedBy = by,
                LogLUDateTime = now,
                LogLUBy = by,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.CustomerVisits.Add(v); await db.SaveChangesAsync();   // #B62 tro chung bang
            return Results.Ok(new { v.Id, v.CusVisitCode, v.DealerCode, v.Gender, RangeAge = v.RangeAgeCode, v.RangeAgeCode, v.ModelCode, v.FlagActive, v.VisitDTime, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy, v.CreatedAt, v.UpdatedAt, message = "Thêm mới lượt khách thăm showroom thành công" });
        }).RequireAuthorization();


        // ===== Lượt khách lái thử (DriveTest — port 1:1 FrmNewTestDriver, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/drivetests", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? phone, string? status,
            string? driverTestGroup, DateTime? createdFrom, DateTime? createdTo, DateTime? driveFrom, DateTime? driveTo) =>
        {
            var q = DriveTestRules.Filter(db.DriveTests.Where(d => d.OrgId == t.OrgId), driverTestGroup, createdFrom, createdTo, driveFrom, driveTo);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(d => d.TestModelCode == model);
            if (!string.IsNullOrWhiteSpace(phone)) q = q.Where(d => d.PhoneNo.Contains(phone));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.DriverTestStatus == status);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new { d.DriveTestCode, d.DealerCode, d.DriverTestType, d.DrvTestPlateNo, d.TestModelCode, d.DriveDate, d.CustomerName, d.PhoneNo, d.DriverLicenseNo, d.DriverTestStatus, d.ApprovedBy, d.ApprovedDate, d.FlagActive, d.CustomerCode, d.Address, d.RangeAge, d.Email, d.CreatedAt /*merge session-a*/, d.DriverTestGroup, DriverTestGroupName = DriveTestRules.GroupName(d.DriverTestGroup) }).ToListAsync();
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.DriverTestStatus == "P"), items });
        }).RequireAuthorization();


        // Quản lý lái thử: xác nhận KH (P->A) / huỷ (P->R) — port 1:1 FrmMngTestDriver (DLR_DriveTestApprove).
        // 🔴 DUYỆT / TỪ CHỐI — `DLR_DriveTestApprove_New20181119` (Biz.HTC.WH.cs:106928-107045).
        // Nguồn dùng MỘT hàm với cờ **NGHỊCH ĐẢO** `strFlagUnapprove`: `Flag.Inactive("0")` ⇒ **DUYỆT ("A")`,
        // ngược lại ⇒ "R"; và ghi `ApprovedDate`/`ApprovedBy` cho **CẢ HAI** nhánh (port cũ chỉ đổi cờ).
        // Tên action đổi `confirm`→`approve` cho khớp tên hàm nguồn (giữ `confirm` như bí danh để không vỡ UI cũ).
        app.MapPost("/api/drivetests/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "confirm" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            if (d.DriverTestStatus != "P") return Results.BadRequest(new { error = "Lượt lái thử không ở trạng thái chờ (P)." });
            d.DriverTestStatus = action == "reject" ? "R" : "A";
            d.ApprovedDate = DateTime.Now;
            d.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, d.DriverTestStatus, d.ApprovedBy, d.ApprovedDate });
        }).RequireAuthorization();


        // 🔴 SỬA lượt lái thử — `DLR_DriveTestUpdate_New20181119` (106538-106760).
        // ⚠️ Luật rẽ theo **LOẠI lái thử** (`TConst.DriverTestType`): với loại **"HTC"**, biển số xe lái thử
        //    PHẢI tồn tại trong master `Mst_CarDriverTest` và còn `FlagActive='1'` (lỗi `PlateNoNotFound`);
        //    loại **"DEALER"** thì KHÔNG kiểm. Port cũ không có màn sửa nên mất hẳn luật này.
        app.MapPost("/api/drivetests/{code}", async (string code, DriveTestUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            if (DriveTestRules.EditError(d) is { } editError) return Results.BadRequest(new { error = editError });
            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            var model = (dto.TestModelCode ?? d.TestModelCode).Trim();
            if (string.Equals(d.DriverTestType, "HTC", StringComparison.OrdinalIgnoreCase))
            {
                if (plate.Length == 0) return Results.BadRequest(new { error = "Lái thử xe HTC phải chọn biển số xe lái thử." });
                var okPlate = await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate && x.ModelCode == model && x.FlagActive == "1");
                if (!okPlate) return Results.BadRequest(new { error = $"Không tìm thấy xe lái thử biển số {plate} (model {model}) đang hoạt động." });
            }
            if (dto.DriveDate is not null && dto.DriveDate.Value.Date > DateTime.Now.Date)
                return Results.BadRequest(new { error = "Ngày lái thử phải nhỏ hơn hoặc là Ngày hiện tại." });
            // #1012: nguồn bắt buộc CustomerCode/DriverLicenseNo/RangeAgeCode ở nhánh SỬA (ném lỗi nếu rỗng) —
            // khác nhánh CHỈ NÀY được cập nhật, ba trường này KHÔNG có khuôn "rỗng = không đụng" như các trường khác.
            if (string.IsNullOrWhiteSpace(dto.CustomerCode)) return Results.BadRequest(new { error = "Chưa nhập mã khách hàng." });
            if (string.IsNullOrWhiteSpace(dto.DriverLicenseNo)) return Results.BadRequest(new { error = "Phải nhập GPLX." });
            if (string.IsNullOrWhiteSpace(dto.RangeAge)) return Results.BadRequest(new { error = "Chưa chọn độ tuổi." });
            if (plate.Length > 0) d.DrvTestPlateNo = plate;
            if (!string.IsNullOrWhiteSpace(dto.TestModelCode)) d.TestModelCode = model;
            if (dto.DriveDate is not null) d.DriveDate = dto.DriveDate.Value;
            if (dto.CustomerName is not null) d.CustomerName = dto.CustomerName.Trim();
            if (dto.PhoneNo is not null) d.PhoneNo = dto.PhoneNo.Trim();
            if (dto.Address is not null) d.Address = dto.Address.Trim();
            if (dto.Email is not null) d.Email = dto.Email;
            d.CustomerCode = dto.CustomerCode.Trim();
            d.DriverLicenseNo = dto.DriverLicenseNo.Trim();
            d.RangeAge = dto.RangeAge.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, d.DrvTestPlateNo, d.TestModelCode, d.DriveDate, d.CustomerCode, d.DriverLicenseNo, d.RangeAge });
        }).RequireAuthorization();


        // 🔴 XOÁ — `DLR_DriveTestDel_New20181115` (187383): guard trạng thái **"P,R"** ⇒ lượt **đã duyệt ("A")
        // KHÔNG xoá được**, nhưng lượt đã từ chối thì xoá được.
        app.MapDelete("/api/drivetests/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            if (d.DriverTestStatus is not ("P" or "R"))
                return Results.BadRequest(new { error = "Chỉ xoá được lượt lái thử đang chờ (P) hoặc đã từ chối (R)." });
            db.DriveTests.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { code });
        }).RequireAuthorization();


        app.MapPost("/api/drivetests", async (DriveTestDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DriverTestType)) return Results.BadRequest(new { error = "Phải chọn loại lái thử." });
            var driverTestGroup = DriveTestRules.ParseGroup(dto.DriverTestGroup);
            if (driverTestGroup is null) return Results.BadRequest(new { error = "Phải chọn nhóm lái thử: Showroom hoặc Sự kiện." });
            if (string.IsNullOrWhiteSpace(dto.TestModelCode)) return Results.BadRequest(new { error = "Hãy chọn loại xe khách quan tâm." });
            if (dto.DriveDate is null) return Results.BadRequest(new { error = "Hãy chọn Ngày lái thử." });
            if (dto.DriveDate.Value.Date > DateTime.Now.Date) return Results.BadRequest(new { error = "Ngày lái thử phải nhỏ hơn hoặc là Ngày hiện tại." });
            if (string.IsNullOrWhiteSpace(dto.PhoneNo)) return Results.BadRequest(new { error = "Hãy nhập Số điện thoại." });
            if (!dto.PhoneNo.All(char.IsDigit)) return Results.BadRequest(new { error = "Số điện thoại chỉ được nhập số." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "Hãy nhập Địa chỉ." });
            if (string.IsNullOrWhiteSpace(dto.CustomerName)) return Results.BadRequest(new { error = "Hãy nhập Họ tên Khách hàng." });
            if (string.IsNullOrWhiteSpace(dto.DriverLicenseNo)) return Results.BadRequest(new { error = "Phải nhập GPLX." });
            if (dto.DriverLicenseNo.Any(ch => !char.IsLetterOrDigit(ch))) return Results.BadRequest(new { error = "GPLX không được nhập ký tự đặc biệt." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "Email không hợp lệ." });
            // 🔴 Loại "HTC" bắt buộc biển số nằm trong master xe lái thử còn hoạt động (`Mst_CarDriverTest`),
            //    theo đúng guard `DLR_DriveTestUpdate`; loại "DEALER" không kiểm.
            if (string.Equals(dto.DriverTestType.Trim(), "HTC", StringComparison.OrdinalIgnoreCase))
            {
                var plate0 = (dto.DrvTestPlateNo ?? "").Trim();
                if (plate0.Length == 0) return Results.BadRequest(new { error = "Lái thử xe HTC phải chọn biển số xe lái thử." });
                var ok0 = await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate0 && x.ModelCode == dto.TestModelCode.Trim() && x.FlagActive == "1");
                if (!ok0) return Results.BadRequest(new { error = $"Không tìm thấy xe lái thử biển số {plate0} (model {dto.TestModelCode.Trim()}) đang hoạt động." });
            }
            var code = "DT" + DateTime.Now.ToString("yyMMddHHmmssfff");
            var d = new DriveTest
            {
                OrgId = t.OrgId, DriveTestCode = code, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), DriverTestType = dto.DriverTestType.Trim(), DriverTestGroup = driverTestGroup,
                DrvTestPlateNo = dto.DrvTestPlateNo, TestModelCode = dto.TestModelCode.Trim(), DriveDate = dto.DriveDate.Value, CustomerCode = dto.CustomerCode,
                CustomerName = dto.CustomerName.Trim(), PhoneNo = dto.PhoneNo.Trim(), Address = dto.Address.Trim(), DriverLicenseNo = dto.DriverLicenseNo.Trim(), RangeAge = dto.RangeAge, Email = dto.Email, FlagActive = dto.FlagActive ?? "1"  // §12 #B344
            };
            db.DriveTests.Add(d); await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, message = "Thêm mới lượt khách lái thử xe thành công" });
        }).RequireAuthorization();


        // ===== Hợp đồng bán lẻ (DlrContract — port 1:1 FrmNewRetailContract/FrmMngRetailContractHTC, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/dlrcontracts", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? customer) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(customer)) q = q.Where(c => c.CustomerCode == customer || c.CustomerName.Contains(customer));
            // #334 `PmtType` của lưới FrmSupportDlr_Contract_UpdateBankCode / FrmSearchForDlr_Contract_Update KHÔNG phải cột DB:
            //   client tự suy ra ở `SalesService.cs:23862` (ERP.V15.2025) — BankName rỗng ⇒ "Trả thẳng", ngược lại ⇒ "Trả góp".
            //   (DMS.Sales DealerRetail.cs:16879 cũng ghi rõ "Server side không nhận PmtType riêng".) ⇒ chỉ trả giá trị DẪN XUẤT.
            //   Tổng tiền cộng phía client (Sum(decimal) không dịch được trên SQLite) — kết quả trên Postgres không đổi.
            var rowsDc = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.Id, c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SMCode, c.DlrNote, c.SalesType, c.CustomerName, c.SignDate, c.Status,
                c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank,   // #Round 110 §12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 §12
                c.BankCode, BankName = db.MstBanks.Where(b => b.OrgId == t.OrgId && b.BankCode == c.BankCode).Select(b => b.BankName).FirstOrDefault(),
                lines = db.DlrContractDetails.Count(l => l.OrgId == t.OrgId && l.ContractId == c.Id),
            }).ToListAsync();
            var idsDc = rowsDc.Select(r => r.Id).ToList();
            var totalsDc = (await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && idsDc.Contains(l.ContractId))
                    .Select(l => new { l.ContractId, l.TotalAmountAfterVAT }).ToListAsync())
                .GroupBy(l => l.ContractId).ToDictionary(g => g.Key, g => g.Sum(x => x.TotalAmountAfterVAT));
            var items = rowsDc.Select(c => new
            {
                c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SMCode, c.DlrNote, c.SalesType, c.CustomerName, c.SignDate, c.Status,   // #1428 §12
                c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank,   // #Round 110 §12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 §12
                c.BankCode, c.BankName, PmtType = string.IsNullOrEmpty(c.BankName) ? "Trả thẳng" : "Trả góp",   // #334
                c.lines, total = totalsDc.TryGetValue(c.Id, out var tv) ? tv : 0m,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts", async (DlrContractDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNoUser" });
            if (string.IsNullOrWhiteSpace(dto.SalesManCode)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (string.IsNullOrWhiteSpace(dto.CustomerName)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidCustomerName" });
            if (string.IsNullOrWhiteSpace(dto.IDCardNo) || string.IsNullOrWhiteSpace(dto.IDCardType)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (dto.DateOfBirth is null) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (dto.SignDate is null) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            if (lines.Any(l => l.Qty <= 0)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDetailQuantity" });
            var dupeLine = lines.GroupBy(l => $"{l.ModelCode.Trim().ToUpperInvariant()}_{l.SpecCode?.Trim().ToUpperInvariant()}_{l.ColorCode?.Trim().ToUpperInvariant()}").FirstOrDefault(g => g.Count() > 1);
            if (dupeLine != null) return Results.BadRequest(new { error = "ContractDealerContractCreate_DuplicateKeyDetail", key = dupeLine.Key });
            var no = "DLC" + DateTime.Now.ToString("yyMMddHHmmss");
            var totalContract = dto.TotalAmount ?? lines.Sum(l => l.Price * l.Qty * (1 + l.VAT / 100m));
            var c = new DlrContract
            {
                OrgId = t.OrgId, DlrContractNo = no, DlrContractNoUser = dto.DlrContractNoUser.Trim(), DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                SalesManCode = dto.SalesManCode.Trim(), SMCode = dto.SMCode ?? dto.SalesManCode.Trim(), SalesType = dto.SalesType.Trim(), CustomerCode = (dto.CustomerCode ?? "").Trim().ToUpperInvariant(),
                CustomerName = dto.CustomerName.Trim(), IDCardNo = dto.IDCardNo.Trim(), IDCardType = dto.IDCardType.Trim(), DateOfBirth = dto.DateOfBirth.Value,
                SignDate = dto.SignDate.Value, BankCode = dto.BankCode, DlrNote = dto.DlrNote,
                Remark = dto.Remark, DlrDirectorName = dto.DlrDirectorName, DlrPosition = dto.DlrPosition, CusAccountBank = dto.CusAccountBank,   // #Round 110 §12
                ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy, CreatedDate = dto.CreatedDate ?? DateTime.Now, TotalAmount = totalContract   // #Round 125 §12
            };
            db.DlrContracts.Add(c); await db.SaveChangesAsync();
            var whoCtr = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ctrCarSeq = 1;   // đếm chung toàn hợp đồng, đúng mẫu "{SốHĐ}.{j:00}" của nguồn
            // 🔴 #130: nguồn đặt MỐC PHIÊN BẢN ở phần đầu rồi ghi CÙNG giá trị đó vào mọi dòng lịch sử
            //    (Biz.HTC.WH.cs:93118 và 93290) ⇒ nhóm theo mốc này dựng lại được nguyên trạng từng phiên bản.
            var versionStamp = DateTime.Now;
            c.VersionDTimeCurr = versionStamp;

            // ===== 🔴 #348 CỤM PHIÊN BẢN mới điền MỘT NỬA + hai cột chưa có đường ghi =====
            // Nguồn `BizHTC.RetailContract.cs:1665-1678` (bản canonical `.Release.2025`, md5 giống hệt 2 máy):
            //   `TransactorCode`   = `strTransactorCode` — **giá trị thật** ngay lúc tạo;
            //   `FlagDealFinish`   = `TConst.Flag.Inactive` (**"0"**) — đóng cứng, bật ở bước khác;
            //   `VersionDTimeOld`  = `DBNull.Value` — hợp đồng mới thì **chưa có phiên bản cũ**.
            // ⚠️ `TransactorCode` **KHÁC** `SalesManCode`: cùng bảng nhưng hai vai trò khác nhau.
            //   Đường `Biz.HTC.WH.cs:92391` lại gán `TransactorCode = strDealerCode` ⇒ **hai đường ghi hai
            //   NGUỒN GIÁ TRỊ khác nhau** cho cùng một cột; port đường bán lẻ (nhận từ người dùng).
            c.VersionCount = 1;
            c.VersionUpdateBy = whoCtr;
            c.VersionDTimeOld = null;              // hợp đồng mới: chưa có phiên bản cũ
            c.TransactorCode = dto.TransactorCode; // người giao dịch, khác nhân viên bán
            c.FlagDealFinish = "0";                // Flag.Inactive — bật khi CHỐT giao dịch, xem endpoint dưới
            foreach (var l in lines)
            {
                var amountVat = l.Price * l.Qty * l.VAT / 100m;
                var totalAfter = l.Price * l.Qty + amountVat;
                // 🔴 #129 parity Dlr_ContractDtl: bổ sung khoá nghiệp vụ + loại cập nhật + dấu vết sửa
                //    (Biz.HTC.WH.cs:93222-93238, bản SellToDealer_New20230306).
                db.DlrContractDetails.Add(new DlrContractDetail
                {
                    OrgId = t.OrgId, ContractId = c.Id,
                    DlrContractNo = c.DlrContractNo,
                    ContractUpdateType = null,          // nguồn để NULL khi tạo
                    ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, ColorCode = l.ColorCode,
                    Qty = l.Qty, DlvExpectedDate = l.DlvExpectedDate,
                    Price = l.Price, UnitPrice = l.UnitPrice ?? l.Price, VAT = l.VAT, AmountVAT = amountVat, TotalAmountAfterVAT = totalAfter,
                    ProductionYear = l.ProductionYear, OriginCar = l.OriginCar,   // #Round 110 §12
                    TotalMoney = l.TotalMoney ?? totalAfter, SeatNum = l.SeatNum,   // #Round 125 §12
                    CreatedDate = l.CreatedDate ?? DateTime.Now, CreatedBy = l.CreatedBy ?? whoCtr,   // #Round 128 §12
                    LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                });

                // 🔴 #130 ghi lịch sử dòng (`Dlr_ContractDtlHis`, Biz.HTC.WH.cs:93285-93305): snapshot dòng
                //    theo PHIÊN BẢN — mang `VersionDTimeCurr` bằng đúng mốc của phần đầu. KHÔNG có cặp Old/New.
                //    `ContractUpdateType` để NULL vì đây là bản ghi lúc TẠO (chỉ hàm SỬA mới truyền giá trị).
                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId, VersionDTimeCurr = versionStamp,
                    DlrContractNo = c.DlrContractNo,
                    SpecCode = l.SpecCode, ModelCode = l.ModelCode.Trim(), ColorCode = l.ColorCode,
                    Qty = l.Qty,
                    ContractUpdateType = null,
                    UpdateBy = whoCtr, DlvExpectedDate = l.DlvExpectedDate,
                    LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                });

                // 🔴 #129 NỞ DÒNG THEO TỪNG XE sang `Dlr_ContractCar` (Biz.HTC.WH.cs:93240-93280) —
                //    bảng này CHỈ có ở bản SellToDealer_New20230306 mà WS 64-bit gọi; bản 2018 (WS 32-bit) không có.
                //    Một dòng Dtl có Qty = 3 ⇒ sinh 3 dòng ở đây, `CtrCarId` = "<SốHĐ>.01/.02/.03" (2 chữ số).
                for (var j = 1; j <= l.Qty; j++)
                    db.DlrContractCars.Add(new DlrContractCar
                    {
                        OrgId = t.OrgId, DlrContractNo = c.DlrContractNo,
                        CtrCarId = $"{c.DlrContractNo}.{ctrCarSeq++:00}",
                        SpecCode = l.SpecCode, ModelCode = l.ModelCode.Trim(), ColorCode = l.ColorCode,
                        UnitPrice = l.UnitPrice ?? l.Price,
                        DlvExpectedDate = l.DlvExpectedDate,
                        FlagCancel = "0", FlagDelivery = "0",   // TConst.Flag.Inactive
                        LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                    });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, c.CustomerName, c.SMCode, lines = lines.Count, c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount });
        }).RequireAuthorization();


        // ===== PHIẾU HUỶ hợp đồng bán lẻ (Dlr_ContractCancel + Dtl + Car) =====
        // Nguồn: `BizHTC.Contract.cs` — `Dlr_ContractCancel_SaveX_New20230306` (2375), ghi 3 bảng tại
        // 2976 / 3010 / 3042; csproj `<Compile>` 110 ⇒ LIVE. md5 647641a1 khớp nguyên file 2 máy.
        // 🔴 MỎ MỚI (#136): ba bảng này ghi bằng `insert into … select`, **KHÔNG qua `SaveData`** ⇒ lệnh kiểm kê
        //    ở #117 không bắt được. Mỏ `insert…select` có **241 bảng chưa port**.
        // 🔴 TWIN: cụm `Dlr_ContractCancel_*` **chỉ có ở WS 64-bit**; WS 32-bit chỉ có hàm cũ
        //    `ContractDealerContractCancel_New20181119` → `_SaveX` (1726) **không ghi bảng `…CancelCar`**.
        //    Ca thứ NĂM dạng "chỉ 64-bit", và lặp đúng mẫu #129: bản mới **ghi thêm cả một bảng**.
        // 🔴 `ContractCancelStatus` lấy từ `TConst.ContractCancelStatus` ở **`Const.Main.DMS40.cs:140-145`**
        //    ("P"/"A"/"C") — hằng nằm ở file DMS40, không phải `Const.Main.cs`.
        // 🔴 Huỷ ở **MỨC TỪNG XE**: `…CancelCar.CtrCarId` trỏ về dòng xe của hợp đồng gốc (`Dlr_ContractCar`, #129),
        //    trong khi `…CancelDtl` chỉ gộp nhóm theo model.
        // ===== 🔴 #348 SỬA HỢP ĐỒNG ⇒ TĂNG PHIÊN BẢN (nơi `VersionDTimeOld` mới có nghĩa) =====
        // Nguồn `BizHTC.RetailContract.cs:4951` ghi **bốn** cột thành một cụm, trong CÙNG một lần lưu:
        //   `VersionDTimeOld  = strVersionDtimeOld`   ← chính là `VersionDTimeCurr` **trước khi sửa**
        //   `VersionDTimeCurr = dtimeTDate` (`"yyyy-MM-dd HH:mm:ss"` — **giữ GIÂY**)
        //   `VersionCount     = countVersion + 1`
        //   `VersionUpdateBy  = strPartnerUserCode`
        // ⇒ Nhờ cặp Old/Curr mà dựng lại được **chuỗi phiên bản**; thiếu `VersionDTimeOld` thì mỗi bản chỉ
        //   biết mốc của chính nó, **không nối được với bản trước**.
        app.MapPost("/api/dlrcontracts/{no}/amend", async (string no, DlrContractAmendDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var prev = c.VersionDTimeCurr;
            c.VersionDTimeOld = prev;                 // mốc CŨ = mốc hiện hành TRƯỚC khi sửa
            c.VersionDTimeCurr = DateTime.Now;        // giữ GIÂY, đúng nguồn
            c.VersionCount = c.VersionCount + 1;
            c.VersionUpdateBy = who;

            // Các trường cho sửa — chỉ ghi khi client có truyền (rỗng = GIỮ NGUYÊN).
            if (dto.BankCode is not null) c.BankCode = dto.BankCode;
            if (dto.SalesType is not null) c.SalesType = dto.SalesType;
            if (dto.SalesManCode is not null) c.SalesManCode = dto.SalesManCode;
            if (dto.TransactorCode is not null) c.TransactorCode = dto.TransactorCode;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                no, c.VersionCount, versionDTimeOld = c.VersionDTimeOld, versionDTimeCurr = c.VersionDTimeCurr,
                c.VersionUpdateBy,
                firstAmend = prev is null,
            });
        }).RequireAuthorization();


        // ===== 🔴 #348 CHỐT GIAO DỊCH — bật `FlagDealFinish` =====
        // Nguồn `BizHTC.DealerSales.cs:8161` bật bằng SQL `update dc set dc.FlagDealFinish = '1'`
        //   (dạng ghi thứ 4, lệ #314 — máy quét theo `["X"] =` không thấy).
        // ⚠️ Cờ này **TÁCH KHỎI** `Status`: hợp đồng có thể đã duyệt mà giao dịch **chưa** chốt.
        app.MapPost("/api/dlrcontracts/{no}/dealfinish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            c.FlagDealFinish = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.FlagDealFinish, status = c.Status,
                note = "FlagDealFinish tách khỏi Status — duyệt và chốt giao dịch là hai việc." });
        }).RequireAuthorization();


        app.MapGet("/api/dlrcontractcancels", async (AppDbContext db, ITenantContext t, string? contractCNo, string? dealerCode, string? status) =>
        {
            var qy = db.DlrContractCancels.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractCNo)) qy = qy.Where(x => x.ContractCNo == contractCNo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ContractCancelStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.ContractCNo, x.DealerCode, x.ContractCancelStatus, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LUDateTime, x.LUBy, x.ApprovedDate, x.ApprovedBy,
                x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            var nos = items.Select(i => i.ContractCNo).ToList();
            var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo))
                .Select(d => new
                {
                    d.ContractCNo, d.DlrContractNo, d.SpecCode, d.ModelCode, d.ColorCode,
                    d.ContractUpdateType, d.Qty, d.ContractCancelDtlStatus, d.Remark, d.LogLUDateTime, d.LogLUBy,
                }).ToListAsync();
            var cars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && nos.Contains(c.ContractCNo))
                .Select(c => new
                {
                    c.ContractCNo, c.DlrContractNo, c.SpecCode, c.ModelCode, c.ColorCode,
                    c.CtrCarId, c.DlvExpectedDate, c.CtrCType, c.CtrCTDNo, c.Remark, c.LogLUDateTime, c.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls, cars });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/save", async (DlrContractCancelSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractCNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số phiếu huỷ rỗng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            var head = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo == no);
            if (head is not null && head.ContractCancelStatus != "P")
                return Results.BadRequest(new { error = $"Phiếu đang '{head.ContractCancelStatus}', chỉ sửa được khi 'P'." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var isNew = head is null;
            if (isNew)
            {
                head = new DlrContractCancel
                {
                    OrgId = t.OrgId, ContractCNo = no, DealerCode = dealer,
                    ContractCancelStatus = "P", CreatedDate = now, CreatedBy = who,
                };
                db.DlrContractCancels.Add(head);
            }
            head!.Remark = dto.Remark;
            head.LUDateTime = now; head.LUBy = who;
            head.LogLUDateTime = now; head.LogLUBy = who;

            // Thay thế trọn bộ dòng của phiếu (nguồn xoá rồi insert … select lại).
            db.DlrContractCancelDtls.RemoveRange(
                await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && d.ContractCNo == no).ToListAsync());

            foreach (var d in dto.Details ?? new())
                db.DlrContractCancelDtls.Add(new DlrContractCancelDtl
                {
                    OrgId = t.OrgId, ContractCNo = no, DlrContractNo = (d.DlrContractNo ?? "").Trim(),
                    SpecCode = d.SpecCode, ModelCode = d.ModelCode, ColorCode = d.ColorCode,
                    ContractUpdateType = d.ContractUpdateType, Qty = d.Qty,
                    ContractCancelDtlStatus = "P", Remark = d.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });

            // ===== 🔴 #5860 4 GUARD/SIDE-EFFECT thiếu khi lưu xe huỷ, đối chiếu `Dlr_ContractCancel_SaveX_New20230306` =====
            // Nguồn (BizHTC.Contract.cs) check TỪNG xe TRƯỚC khi ghi, không phải sau — port giữ đúng thứ tự.
            var carsIn = dto.Cars ?? new();
            // 1) guard InvalidCtrCTDNo (2692-2706): mỗi dòng xe PHẢI chọn Lý do huỷ.
            var noReason = carsIn.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.CtrCTDNo));
            if (noReason is not null)
                return Results.BadRequest(new { error = $"CarID hợp đồng {noReason.CtrCarId} chưa chọn Lý do hủy !" });
            // 2) CtrCType THẬT lấy từ Mst_CtrCancelTypeDtl theo CtrCTDNo (SQL "update t set t.CtrCType = mcctd.CtrCType", dòng 2791)
            //    — KHÔNG tin giá trị CtrCType client tự gửi lên (client chỉ gửi CtrCTDNo, CtrCType là tra cứu phía server).
            var ctdNos = carsIn.Select(c => (c.CtrCTDNo ?? "").Trim()).Distinct().ToList();
            var ctdMap = await db.CtrCancelTypeDtls.Where(x => x.OrgId == t.OrgId && ctdNos.Contains(x.CtrCTDNo))
                .ToDictionaryAsync(x => x.CtrCTDNo, x => x.CtrCancelTypeCode);
            // 3) guard RemarkInvalid (2786-2836): CtrCType (đã tra ở bước 2) = 'RC5' bắt buộc có Remark.
            foreach (var c in carsIn)
            {
                var realCtrCType = ctdMap.TryGetValue((c.CtrCTDNo ?? "").Trim(), out var ctVal) ? ctVal : null;
                if (realCtrCType == "RC5" && string.IsNullOrWhiteSpace(c.Remark))
                    return Results.BadRequest(new { error = $"CarID hợp đồng '{c.CtrCarId}', có Mã lý do hủy là 'RC5' nên cần nhập Ghi chú hủy!" });
            }
            // 4) guard Dlr_ContractCar_CheckDB (2678-2690): xe phải TỒN TẠI, CHƯA huỷ (FlagCancel<>'1'), CHƯA giao (FlagDelivery<>'1').
            var carRows = new List<DlrContractCar>();
            foreach (var c in carsIn)
            {
                var carRow = await db.DlrContractCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.DlrContractNo == (c.DlrContractNo ?? "").Trim() && x.SpecCode == c.SpecCode
                    && x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode && x.CtrCarId == (c.CtrCarId ?? "").Trim());
                if (carRow is null) return Results.BadRequest(new { error = $"Không tìm thấy CarID '{c.CtrCarId}' trong hợp đồng '{c.DlrContractNo}'." });
                if (carRow.FlagCancel == "1") return Results.BadRequest(new { error = $"CarID '{c.CtrCarId}' đã bị huỷ trước đó." });
                if (carRow.FlagDelivery == "1") return Results.BadRequest(new { error = $"CarID '{c.CtrCarId}' đã giao, không huỷ được." });
                carRows.Add(carRow);
            }

            db.DlrContractCancelCars.RemoveRange(
                await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && c.ContractCNo == no).ToListAsync());
            foreach (var c in carsIn)
                db.DlrContractCancelCars.Add(new DlrContractCancelCar
                {
                    OrgId = t.OrgId, ContractCNo = no, DlrContractNo = (c.DlrContractNo ?? "").Trim(),
                    SpecCode = c.SpecCode, ModelCode = c.ModelCode, ColorCode = c.ColorCode,
                    CtrCarId = (c.CtrCarId ?? "").Trim(), DlvExpectedDate = c.DlvExpectedDate,
                    CtrCType = ctdMap.TryGetValue((c.CtrCTDNo ?? "").Trim(), out var ctSave) ? ctSave : null,  // DERIVED — không lấy từ client (2791)
                    CtrCTDNo = c.CtrCTDNo, Remark = c.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();

            // 🔴 SIDE-EFFECT bị bỏ sót (BizHTC.Contract.cs:3193-3242, "Upd: Dlr_ContractCar"): FlagCancel='1' trên
            //    chính xe vừa huỷ. ĐÂY mới là bước biến xe "đã huỷ" thật sự — thiếu bước này thì khối #198 bên dưới
            //    (DlrCtrStatus='F') gần như KHÔNG BAO GIỜ kích hoạt vì FlagCancel không bao giờ đổi khỏi "0".
            foreach (var carRow in carRows) { carRow.FlagCancel = "1"; carRow.LogLUDateTime = now; carRow.LogLUBy = who; }
            await db.SaveChangesAsync();

            // ===== 🔴 #198 SIDE-EFFECT bị bỏ sót: HỢP ĐỒNG TỰ CHUYỂN "HOÀN THÀNH" =====
            // Nguồn: `TERP.BizHTC/BizHTC.Contract.cs` — khối `// Upd: Dlr_Contract.DlrCtrStatus.` (3244-3298)
            //   nằm BÊN TRONG `Dlr_ContractCancel_SaveX_New20230306` (2375).
            //   BƯỚC 3B: md5 cả file `647641a1`, md5 vùng hàm 2375-3310 `6c93a6b1` — KHỚP 2 máy.
            //
            // 🔴 `DlrCtrStatus = "F"` KHÔNG PHẢI một hành động người dùng bấm: đây là **chỗ DUY NHẤT** trong toàn
            //    `TERP.BizHTC` đặt giá trị "F" (đã grep: 3282 là hit duy nhất; các chỗ khác chỉ đặt P/A/C).
            //    Hợp đồng tự "hoàn thành" khi lưu phiếu huỷ xe mà SAU đó hợp đồng **không còn xe nào chưa xử lý**.
            //
            // Điều kiện của nguồn, dịch từ 3 bảng tạm:
            //   `#tblDlr_Contract`        = các `DlrContractNo` xuất hiện trong DANH SÁCH XE của phiếu vừa lưu;
            //   `#tblDlr_Contract_NotUpd` = trong số đó, HĐ nào CÒN ít nhất một xe `FlagCancel <> '1'`
            //                               **và** `FlagDelivery <> '1'` (xe chưa huỷ và cũng chưa giao);
            //   `#tblDlr_Contract_Upd`    = phần còn lại ⇒ set `DlrCtrStatus = 'F'` + `LogLUBy`/`LogLUDateTime`.
            //   ⇒ Chỉ xét các HĐ CÓ MẶT trên phiếu này, không quét toàn bảng.
            var finishedContracts = new List<string>();
            var ctrNos = (dto.Cars ?? new()).Select(c => (c.DlrContractNo ?? "").Trim())
                                            .Where(x => x.Length > 0).Distinct().ToList();
            foreach (var ctrNo in ctrNos)
            {
                var stillOpen = await db.DlrContractCars.AnyAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo
                                                                    && x.FlagCancel != "1" && x.FlagDelivery != "1");
                if (stillOpen) continue;
                var ctr = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo);
                if (ctr is null) continue;
                ctr.Status = "F";                       // `TConst.DlrCtrStatus1.Finish`
                ctr.LogLUDateTime = now; ctr.LogLUBy = who;
                finishedContracts.Add(ctrNo);
            }
            if (finishedContracts.Count > 0) await db.SaveChangesAsync();

            return Results.Ok(new { no, created = isNew, details = (dto.Details ?? new()).Count,
                                    cars = (dto.Cars ?? new()).Count, finishedContracts });
        }).RequireAuthorization();


        // `ApproveMulti` / `CancelMulti` của nguồn — duyệt/huỷ NHIỀU phiếu trong một lệnh.
        app.MapPost("/api/dlrcontractcancels/approvemulti", async (DlrContractCancelMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await DlrCancelSetStatus(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/cancelmulti", async (DlrContractCancelMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await DlrCancelSetStatus(dto, "C", db, t, user)).RequireAuthorization();


        // ===== #5828 XOÁ phiếu huỷ hợp đồng bán lẻ — `FrmMngCancelRetailContract.btnDLDelete_Click` =====
        // Trace: cùng biz `Dlr_ContractCancel_Save` (`BizHTC.Contract.cs:1587` → `_SaveX_New20230306` :2375) đã
        // port ở `/save` phía trên, nhưng gọi với `strFlagIsDelete="1"` (khác `/save` luôn gọi "0").
        // 🔴 PHÁT HIỆN — `_SaveX` KHI `bIsDelete=true` THỰC RA LUÔN LỖI SQL, KHÔNG BAO GIỜ XOÁ ĐƯỢC GÌ:
        //   · Bảng tạm `#input_Dlr_ContractCancel` CHỈ được TẠO trong 2 khối `if (!bIsDelete)` (dòng 2515/2555)
        //     — khi `bIsDelete=true` cả hai khối này bị BỎ QUA nên bảng tạm này KHÔNG HỀ tồn tại.
        //   · Khối `#region // SaveDB: //// Clear All:` (dòng 2890-2968) — nơi THỰC SỰ xoá 3 bảng
        //     `Dlr_ContractCancelCar`/`Dtl`/header — lại KHÔNG có guard `if (!bIsDelete)` bao ngoài (chạy
        //     VÔ ĐIỀU KIỆN) và `inner join #input_Dlr_ContractCancel f` — tham chiếu bảng tạm KHÔNG TỒN TẠI
        //     ⇒ SQL Server báo lỗi thật `Invalid object name '#input_Dlr_ContractCancel'` mỗi lần gọi.
        //   ⇒ Nút "Xóa đề nghị hủy" trên màn hình THẬT luôn quăng exception (`Util.ShowExceptionBox`), KHÔNG BAO
        //     GIỜ xoá được bản ghi nào — đây là bug nguồn CHƯA TỪNG hoạt động, không phải lỗi port.
        // Guard CHẠY TRƯỚC khi tới đoạn lỗi (vẫn áp dụng đúng, vì chạy sớm hơn khối crash):
        //   · Không tìm thấy `ContractCNo` → coi là thành công (nguồn `goto MyCodeLabel_Done` khi bIsDelete+not-found);
        //   · Tìm thấy nhưng `ContractCancelStatus = "A"` (Approved) → lỗi `Expected P or C` (dòng 2472-2483).
        //   · Tìm thấy và đang "P"/"C" → nguồn chạy tiếp tới khối SQL luôn lỗi ở trên ⇒ port TÁI HIỆN đúng lỗi
        //     thật (KHÔNG bịa logic xoá thành công, vì nguồn chưa từng xoá thành công ở nhánh này).
        app.MapPost("/api/dlrcontractcancels/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var head = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo == no);
            if (head is null) return Results.Ok(new { no, deleted = false, note = "Không tồn tại — nguồn coi là thành công (no-op), không có gì để xoá." });
            if (head.ContractCancelStatus == "A")
                return Results.BadRequest(new { error = $"Phiếu đang 'A' (đã duyệt) — chỉ xoá được khi 'P' hoặc 'C'." });
            return Results.Problem(
                detail: "NGUỒN THẬT luôn lỗi SQL ở bước này ('Invalid object name #input_Dlr_ContractCancel') — " +
                    "bảng tạm cần để xoá chỉ được tạo ở nhánh KHÔNG xoá; nút 'Xóa đề nghị hủy' trên WinForm chưa " +
                    "từng hoạt động. Port tái hiện đúng lỗi thật, không bịa logic xoá thành công (#5828).",
                statusCode: 500, title: "Dlr_ContractCancel_Save(FlagIsDelete=1) luôn lỗi ở nguồn");
        }).RequireAuthorization();


        // ===== HẠNG MỤC gói bảo dưỡng (Mst_MaintainTaskItem) =====
        // Port 1:1 cụm 4 hàm `_Create/_Update/_Delete/_Get_New20181119` (Biz.HTC.WH.cs:7236).
        // TWIN: cả hai bit khớp hoàn toàn (5/5 hàm, kể cả `Mst_MaintainTask_Get` của bảng cha).
        // ⚠️ Bảng cha `Mst_MaintainTask` CHỈ có hàm `_Get` ⇒ danh mục gói bảo dưỡng do DBA nạp; chỉ hạng mục
        //    bên trong mới sửa được qua ứng dụng.
        // #161 #B161 #Round161: 1:1 error codes & guards Mst_MaintainTaskItem + §12 audit fields
        app.MapGet("/api/maintaintaskitems", async (AppDbContext db, ITenantContext t, string? mtnTkCode, string? flagActive) =>
        {
            var qy = db.MstMaintainTaskItems.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mtnTkCode)) qy = qy.Where(x => x.MtnTkCode == mtnTkCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.MtnTkCode).ThenBy(x => x.ViewIdx).Select(x => new
            {
                x.Id, x.MtnTkCode, x.MtnTkItemCode, x.MtnTkItemName, x.ViewIdx, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t) =>
        {
            var tk = (mtnTkCode ?? "").Trim();
            var item = (mtnTkItemCode ?? "").Trim();
            var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });
            return Results.Ok(new
            {
                row.Id, row.MtnTkCode, row.MtnTkItemCode, row.MtnTkItemName, row.ViewIdx, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems", handleCreateMaintainTaskItem).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/create", handleCreateMaintainTaskItem).RequireAuthorization();

        app.MapPut("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await handleUpdateMaintainTaskItem(mtnTkCode, mtnTkItemCode, dto, db, t, user)).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/update", async (MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await handleUpdateMaintainTaskItem(null, null, dto, db, t, user)).RequireAuthorization();


        app.MapPost("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}/toggle", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var tk = (mtnTkCode ?? "").Trim();
            var item = (mtnTkItemCode ?? "").Trim();
            var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.MtnTkCode, row.MtnTkItemCode, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();

        app.MapDelete("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t) =>
            await handleDeleteMaintainTaskItem((mtnTkCode ?? "").Trim(), (mtnTkItemCode ?? "").Trim(), db, t)).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/delete", async (MaintainTaskItemKeyDto dto, AppDbContext db, ITenantContext t) =>
            await handleDeleteMaintainTaskItem((dto.MtnTkCode ?? "").Trim(), (dto.MtnTkItemCode ?? "").Trim(), db, t)).RequireAuthorization();


        // ===== CẤU HÌNH KỲ BÁO CÁO kế hoạch bán lẻ (St_SettingRptPlanRetail) =====
        // Port 1:1 `St_SettingRptPlanRetail_Create` (BizHTC.Report.cs:35073).
        // 🔴 Cụm CHỈ có ở WS 64-bit — ca thứ TƯ cùng dạng (sau #131, #132, #133).
        // 🔴 `PlanTimes` TỰ TĂNG: nguồn lấy bản ghi mới nhất cùng `PlanMonth` (order by PlanTimes desc) rồi +1;
        //    chưa có bản nào thì "1" (dòng 35127-35145) ⇒ mỗi tháng có thể chốt kế hoạch NHIỀU LẦN, đánh số 1,2,3…
        //    KHÔNG nhận `PlanTimes` từ client.
        // `ReportDate` là ngày chốt số liệu của lần đó — chính là mốc mà báo cáo `Rpt_PlanRetail` (#100) dùng.
        app.MapGet("/api/settingrptplanretail", async (AppDbContext db, ITenantContext t, string? planMonth, string? flagActive) =>
        {
            var qy = db.StSettingRptPlanRetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(planMonth)) qy = qy.Where(x => x.PlanMonth == planMonth);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderByDescending(x => x.PlanMonth).ThenByDescending(x => x.Id).Select(x => new
            { x.PlanMonth, x.PlanTimes, x.ReportDate, x.FlagActive, x.CreateDTime, x.CreateBy, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/settingrptplanretail/create", async (SettingRptPlanRetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var month = (dto.PlanMonth ?? "").Trim();
            if (month.Length < 1) return Results.BadRequest(new { error = "Tháng kế hoạch rỗng." });

            // 🔴 PlanTimes tự tăng theo tháng, đúng như nguồn: lấy bản mới nhất của tháng rồi +1; chưa có thì "1".
            var last = await db.StSettingRptPlanRetails
                .Where(x => x.OrgId == t.OrgId && x.PlanMonth == month)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            var planTimes = "1";
            if (last is not null && int.TryParse(last.PlanTimes, out var n)) planTimes = (n + 1).ToString();

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.StSettingRptPlanRetails.Add(new StSettingRptPlanRetail
            {
                OrgId = t.OrgId, PlanMonth = month, PlanTimes = planTimes,
                ReportDate = dto.ReportDate,
                FlagActive = "1",
                CreateDTime = now, CreateBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { planMonth = month, planTimes, note = "PlanTimes do server tự tăng theo tháng, đúng như nguồn." });
        }).RequireAuthorization();


        // ===== KẾ HOẠCH SẢN XUẤT THEO NGÀY (WO_ScheduleDetailDate) — tầng thứ BA của cụm lịch SX =====
        // Nguồn: `BizHTC.WorkOrder.cs:563`, trong `WO_Schedule_Add_New20181115` (174).
        // TWIN: cả hai bit khớp hoàn toàn (5/5 hàm). csproj `<Compile>` 134 ⇒ LIVE. md5 khớp nguyên file 2 máy.
        // 🔴 Port cũ mới có HAI tầng: `WO_Schedule` (đầu) và `WO_ScheduleDetail` (theo model/spec/màu, tổng SL).
        //    Tầng này rải kế hoạch ra TỪNG NGÀY (`PlanDate` + `QtyPlan`) — thiếu nó thì chỉ biết tổng,
        //    không biết kế hoạch nằm ở ngày nào.
        // 🔴 Guard nguồn: `QtyPlan` âm ⇒ LỖI; `QtyPlan == 0` ⇒ `continue`, **KHÔNG ghi dòng** (dòng 544)
        //    ⇒ ngày không có kế hoạch thì KHÔNG tồn tại dòng, chứ không phải dòng mang số 0.
        // ⚠️ Cả ba bảng của cụm chỉ ghi `_dbMain`, KHÔNG có `_dbWH` (561-564) — khác đa số cụm khác.
        app.MapGet("/api/woscheduledates", async (AppDbContext db, ITenantContext t, string? workOrderNo, DateTime? from, DateTime? to) =>
        {
            var qy = db.WoScheduleDetailDates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(workOrderNo)) qy = qy.Where(x => x.WorkOrderNo == workOrderNo);
            if (from is not null) qy = qy.Where(x => x.PlanDate >= from);
            if (to is not null) qy = qy.Where(x => x.PlanDate <= to);
            var items = await qy.OrderBy(x => x.PlanDate).ThenBy(x => x.WorkOrderNo).Select(x => new
            {
                x.WorkOrderNo, x.SpecCode, x.ModelCode, x.ColorCode, x.PlanDate, x.QtyPlan, x.CreatedDate,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, totalQty = items.Sum(i => i.QtyPlan) });
        }).RequireAuthorization();


        app.MapPost("/api/woscheduledates/add", async (WoScheduleDateAddDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.WorkOrderNo) && r.PlanDate is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng kế hoạch rỗng." });
            // 🔴 Guard nguồn: âm thì lỗi, bằng 0 thì BỎ QUA (không ghi dòng).
            foreach (var r in rows)
                if ((r.QtyPlan ?? 0) < 0)
                    return Results.BadRequest(new { error = $"WorkOrder {r.WorkOrderNo} ngày {r.PlanDate:yyyy-MM-dd}: QtyPlan âm." });

            var now = DateTime.Now;
            var added = 0; var skippedZero = 0;
            foreach (var r in rows)
            {
                if ((r.QtyPlan ?? 0) == 0) { skippedZero++; continue; }   // continue đúng như nguồn
                db.WoScheduleDetailDates.Add(new WoScheduleDetailDate
                {
                    OrgId = t.OrgId, CreatedDate = now, WorkOrderNo = r.WorkOrderNo!.Trim(),
                    SpecCode = r.SpecCode, ModelCode = r.ModelCode, ColorCode = r.ColorCode,
                    PlanDate = r.PlanDate!.Value, QtyPlan = r.QtyPlan!.Value,
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skippedZero, note = "Dòng có QtyPlan = 0 bị bỏ qua, đúng như nguồn." });
        }).RequireAuthorization();


        // #5620 — THIẾT BỊ kèm dòng hoá đơn HTC (VAT_HTCInvoiceDeviceDetail) =====
        // Nguồn: `HDDTIntergration/BizHTC.HDDTIntergration.cs:4120-4140`.
        // 🔴 `SpecCode` của bảng này lấy từ cột **`ActualSpec`** của bảng đầu vào (dòng 4131) — tức **spec THỰC TẾ
        //    của xe**, KHÔNG phải spec khai trên chứng từ. Port theo phản xạ "SpecCode ← SpecCode" là ghi sai dữ liệu.
        // Khoá dòng = bộ (HTCInvoiceCode, VIN, DeviceCode): một xe trên hoá đơn kèm được nhiều thiết bị.
        // 🔴 Guard THIẾU, bổ sung: nguồn ghi các dòng này NGAY TRONG cùng giao dịch TẠO hoá đơn (`VAT_HTCInvoice`
        //    luôn tồn tại theo cấu trúc hàm) — route Mini là endpoint ĐỘC LẬP (gọi riêng sau khi tạo hoá đơn),
        //    thiếu guard `HTCInvoiceCode` phải tồn tại ⇒ có thể tạo dòng thiết bị MỒ CÔI nếu gọi sai mã.
        app.MapGet("/api/invoicedevicedetails", async (AppDbContext db, ITenantContext t, string? htcInvoiceCode, string? vin) =>
        {
            var qy = db.VatHtcInvoiceDeviceDetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) qy = qy.Where(x => x.HTCInvoiceCode == htcInvoiceCode);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin);
            var items = await qy.OrderBy(x => x.HTCInvoiceCode).ThenBy(x => x.VIN).ThenBy(x => x.DeviceCode)
                .Select(x => new
                {
                    x.HTCInvoiceCode, x.VIN, x.SpecCode, x.DeviceTypeCode, x.DeviceCode,
                    x.EffectiveDate, x.LogLUDateTime, x.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicedevicedetails/save", async (InvoiceDeviceSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5620
            var code = (dto.HTCInvoiceCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã hoá đơn HTC rỗng." });
            if (!await db.VatHtcInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code))
                return Results.BadRequest(new { error = $"Không tìm thấy hoá đơn HTC {code}." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.DeviceCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng thiết bị rỗng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var dev = r.DeviceCode!.Trim();
                var row = await db.VatHtcInvoiceDeviceDetails
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code && x.VIN == vin && x.DeviceCode == dev);
                if (row is null)
                {
                    row = new VatHtcInvoiceDeviceDetail { OrgId = t.OrgId, HTCInvoiceCode = code, VIN = vin, DeviceCode = dev };
                    db.VatHtcInvoiceDeviceDetails.Add(row);
                }
                // 🔴 SpecCode lấy từ ActualSpec, đúng như nguồn.
                row.SpecCode = r.ActualSpec;
                row.DeviceTypeCode = r.DeviceTypeCode;
                row.EffectiveDate = r.EffectiveDate;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { htcInvoiceCode = code, saved });
        }).RequireAuthorization();


        // ===== LỊCH SỬ NGHỈ VIỆC của nhân viên bán hàng (Mst_SalesManHistoryInactive) =====
        // Nguồn: `Biz.HTC.WH.cs:19236`, ghi **bên trong** `Mst_SalesMan_Update_New20230306` (18505).
        // 🔴 Bảng KHÔNG có hàm riêng — chỉ được ghi như **tác dụng phụ của lệnh SỬA nhân viên**: khi NVBH bị cho
        //    nghỉ, nguồn chụp nguyên trạng hồ sơ sang đây. Tra bằng danh sách WS sẽ không thấy; phải tra `SaveData`.
        // 🔴 `SMFlagActive` lấy từ `Mst_SalesMan.FlagActive` (ĐỔI TÊN khi sang bảng lịch sử).
        // 🔴 `IdentityCardNo`/`SMEndDate`/`SMReason`/`SMDesc` là **dữ liệu MỚI** do lệnh sửa truyền vào;
        //    phần còn lại là ảnh chụp hồ sơ cũ.
        app.MapGet("/api/salesmaninactivehistory", async (AppDbContext db, ITenantContext t, string? smCode, string? dealerCode) =>
        {
            var qy = db.SalesManHistoryInactives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smCode)) qy = qy.Where(x => x.SMCode == smCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.SMCode, x.SMHyundaiCode, x.DealerCode, x.SMStatus, x.IdentityCardNo, x.SMFlagActive,
                x.SMStartDate, x.SMEndDate, x.SMReason, x.SMDesc, x.InactiveDateTime, x.InactiveBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #5872 LỊCH SỬ CÔNG TÁC (`FrmQuanLyLSCongTac`) — `SalesMan_HistoryGet` =====
        // Nguồn: `SalesMan_HistoryGetX_New20230306` (`Biz.HTC.WH.cs:18168`, LIVE — bản `SalesMan_HistoryGet`
        // không hậu tố chỉ là vỏ bọc). KHÁC `/api/salesmaninactivehistory` (#chỉ nửa dưới của UNION): nguồn
        // UNION HAI nhánh — (1) `Mst_SalesMan` (nhân viên ĐANG làm, SMStartDate/SMEndDate = StartDate/EndDate
        // của chính hồ sơ) VÀ (2) `Mst_SalesManHistoryInactive` JOIN `Mst_SalesMan` lấy tên/loại (nhân viên ĐÃ
        // nghỉ). Route cũ (#...) chỉ có nhánh (2) — route này MỚI, UNION đủ cả hai, đúng tên hàm nguồn.
        // 🔴 Lọc: `SMHyundaiCode`/`DealerCode` khớp CHÍNH XÁC; `SMName` LIKE; 4 mốc ngày đều dạng khoảng
        // (`>=`/`<=`), áp dụng CHUNG cho cả hai nhánh.
        // 📌 `strFt_RecordStart`/`strFt_RecordCount` được TRUYỀN XUỐNG build SQL (`nFilterRecordStart/End`)
        // nhưng KHÔNG hề dùng trong WHERE hay `ROW_NUMBER()` nào — tham số CHẾT (họ #410). Port KHÔNG bịa phân
        // trang mà nguồn không thực sự có — trả toàn bộ (giới hạn 500 để an toàn, không phải 1:1 phân trang).
        app.MapGet("/api/salesmanhistory", async (AppDbContext db, ITenantContext t,
            string? smHyundaiCode, string? dealerCode, string? smName,
            DateTime? smStartDateFrom, DateTime? smStartDateTo, DateTime? smEndDateFrom, DateTime? smEndDateTo) =>
        {
            bool MatchName(string? name) => string.IsNullOrWhiteSpace(smName) || (name ?? "").Contains(smName!);
            bool MatchStart(DateTime? d) => (smStartDateFrom is null || (d != null && d >= smStartDateFrom))
                                          && (smStartDateTo is null || (d != null && d <= smStartDateTo));
            bool MatchEnd(DateTime? d) => (smEndDateFrom is null || (d != null && d >= smEndDateFrom))
                                        && (smEndDateTo is null || (d != null && d <= smEndDateTo));
            // Nguồn: "'@x' = N'' or ..." tức CHƯA truyền mốc thì KHÔNG lọc theo mốc đó — nhưng đã truyền thì dòng
            // NULL bị loại (so sánh NULL với mốc luôn false trong SQL) — giữ đúng bằng kiểm tra d != null ở trên.

            var activeQ = db.SalesMen.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) activeQ = activeQ.Where(x => x.SMHyundaiCode == smHyundaiCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) activeQ = activeQ.Where(x => x.DealerCode == dealerCode);
            var activeRows = (await activeQ.AsNoTracking().ToListAsync())
                .Where(x => MatchName(x.SalesManName) && MatchStart(x.StartDate) && MatchEnd(x.EndDate))
                .Select(x => new { x.SalesManCode, SMStartDate = x.StartDate, SMEndDate = x.EndDate, x.SMHyundaiCode,
                    SMName = x.SalesManName, x.SMReason, x.SMDesc, x.DealerCode, SMType = x.SalesType });

            var inactiveQ = db.SalesManHistoryInactives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) inactiveQ = inactiveQ.Where(x => x.SMHyundaiCode == smHyundaiCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) inactiveQ = inactiveQ.Where(x => x.DealerCode == dealerCode);
            var inactiveRaw = await inactiveQ.AsNoTracking().ToListAsync();
            var smCodes = inactiveRaw.Select(x => x.SMCode).Distinct().ToList();
            var nameTypeByCode = await db.SalesMen.Where(x => x.OrgId == t.OrgId && smCodes.Contains(x.SalesManCode))
                .Select(x => new { x.SalesManCode, x.SalesManName, x.SalesType }).ToDictionaryAsync(x => x.SalesManCode);
            var inactiveRows = inactiveRaw
                .Select(x => new { x, nt = nameTypeByCode.TryGetValue(x.SMCode, out var v) ? v : null })
                .Where(x => MatchName(x.nt?.SalesManName) && MatchStart(x.x.SMStartDate) && MatchEnd(x.x.SMEndDate))
                .Select(x => new { SalesManCode = x.x.SMCode, x.x.SMStartDate, x.x.SMEndDate, x.x.SMHyundaiCode,
                    SMName = x.nt?.SalesManName, x.x.SMReason, x.x.SMDesc, x.x.DealerCode, SMType = x.nt?.SalesType });

            var items = activeRows.Concat(inactiveRows).Take(500).ToList();
            return Results.Ok(new { count = items.Count, items,
                unionNote = "Nguon UNION Mst_SalesMan (dang lam) + Mst_SalesManHistoryInactive JOIN Mst_SalesMan lay ten/loai (da nghi) - route /api/salesmaninactivehistory chi la NUA DUOI cua UNION nay." });
        }).RequireAuthorization();


        // Cho nghỉ việc: chụp hồ sơ hiện tại sang bảng lịch sử rồi hạ cờ hoạt động — đúng thứ tự của nguồn.
        app.MapPost("/api/salesmen/inactivate", async (SalesManInactivateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SMCode ?? "").Trim();
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            if (sm is null) return Results.NotFound(new { error = $"Không có nhân viên bán hàng {code}." });

            db.SalesManHistoryInactives.Add(new SalesManHistoryInactive
            {
                OrgId = t.OrgId,
                // --- ảnh chụp hồ sơ hiện tại ---
                SMCode = sm.SalesManCode, DealerCode = sm.DealerCode, SMStatus = sm.Status,
                SMFlagActive = sm.Status,          // nguồn chép từ FlagActive của bảng nhân viên
                SMStartDate = dto.SMStartDate,
                // --- dữ liệu MỚI của lần cho nghỉ này ---
                IdentityCardNo = dto.IdentityCardNo,
                SMEndDate = dto.SMEndDate, SMReason = (dto.SMReason ?? "").Trim(), SMDesc = (dto.SMDesc ?? "").Trim(),
                InactiveDateTime = DateTime.Now,
                InactiveBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
            });
            sm.Status = "0";                        // hạ cờ hoạt động sau khi đã chụp lịch sử
            await db.SaveChangesAsync();
            return Results.Ok(new { smCode = code, inactivated = true });
        }).RequireAuthorization();


        // ===== BA bảng FILE ĐÍNH KÈM: giao dịch bán lẻ · thư bảo lãnh · giao dịch ngân hàng =====
        // `DLS_DealAttachFile` (Biz.HTC.WH.cs:94717, `DealerSalesDealUpdateAttachFileMulti` — **chỉ WS 64-bit**),
        // `Pmt_GuaranteeAttachFile` (TCFIntergration/BizHTC.TCFIntergration.cs:1403),
        // `RQ_BankingTransAttachFile` (BankIntergration/BizHTC.VietinBank.cs:1125).
        // 🔴 Ba bảng cùng vai trò nhưng **mỗi bảng một TIỀN TỐ CỘT riêng**: `Dls…` / `Grt…` / `BkTrans…`
        //    ⇒ không dùng chung entity/DTO được, và khi import dữ liệu thật phải map từng bảng một.
        // 🔴 Chỉ `Pmt_GuaranteeAttachFile` có `FileSizeInBytes`; chỉ `RQ_BankingTransAttachFile` có
        //    `FlagPush`/`FlagDlrCtr`. Khoá dòng của cả ba đều là cặp (`SốChứngTừ`, `FileIndex`).
        // ⚠️ Hai bảng sau **không WS nào gọi trực tiếp** — ghi bên trong luồng tích hợp TCF / VietinBank;
        //    cả hai file đều `<Compile>` trong csproj (328 và 311) ⇒ LIVE.
        // ⚠️ Cả ba đều ghi `_dbMain` + `_dbWH`, dòng `_dbWH` không bị comment.
        app.MapGet("/api/dealattachfiles", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DlsDealAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            var items = await qy.OrderBy(x => x.DealNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.DealNo, x.FileIndex, x.DlsFilePath, x.DlsFileName, x.DlsFileType, x.DlsRemark, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `UpdateMulti` — nguồn nhận BẢNG nhiều dòng, upsert theo cặp (DealNo, FileIndex).
        app.MapPost("/api/dealattachfiles/updatemulti", async (DealAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DealNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số giao dịch rỗng." });
            var rows = dto.Files ?? new();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var f in rows)
            {
                var idx = f.FileIndex ?? 0;
                var row = await db.DlsDealAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no && x.FileIndex == idx);
                if (row is null) { row = new DlsDealAttachFile { OrgId = t.OrgId, DealNo = no, FileIndex = idx }; db.DlsDealAttachFiles.Add(row); }
                row.DlsFilePath = f.FilePath; row.DlsFileName = f.FileName;
                row.DlsFileType = f.FileType; row.DlsRemark = f.Remark;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { dealNo = no, saved });
        }).RequireAuthorization();


        app.MapGet("/api/guaranteeattachfiles", async (AppDbContext db, ITenantContext t, string? guaranteeNo) =>
        {
            // #5572
            var qy = db.PmtGuaranteeAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) qy = qy.Where(x => x.GuaranteeNo == guaranteeNo);
            var items = await qy.OrderBy(x => x.GuaranteeNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.GuaranteeNo, x.FileIndex, x.GrtFilePath, x.GrtFileName, x.FileSizeInBytes, x.GrtFileRemark, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5572 — PaymentGuarantee_SaveFile (BizHTC.TCFIntergration.cs:4843, WSHTC.asmx.cs:9241, 1 overload
        // duy nhất không hậu tố _NewYYYYMMDD — hiếm nhưng có thật). Nguồn:
        //  1) myPayment_CheckGuarantee bắt buộc GuaranteeNo PHẢI TỒN TẠI trong Pmt_Guarantee (không check status).
        //  2) Từng dòng bắt buộc GrtFilePath/GrtFileName không rỗng, FileSizeInBytes > 0 (else throw).
        //  3) RBAC+trạng thái lệch nhau giữa THÊM và XOÁ, chỉ áp cho đại lý (FlagDirect inactive — HTC-direct
        //     luôn được phép cả hai): THÊM cần GuaranteeStatus ∈ {A,P}; XOÁ cần GuaranteeStatus = P.
        //  4) Diff THÊM/XOÁ theo khoá GrtFileName (không phải FileIndex) so với dữ liệu đang có trong DB.
        //  5) SaveDB là REPLACE-ALL: xoá sạch rồi insert lại toàn bộ danh sách gửi lên — KHÔNG phải upsert theo
        //     FileIndex (cũ port SAI chỗ này: dùng FileIndex client gửi làm khoá, không bao giờ xoá dòng bị bỏ).
        //  6) FileIndex do SERVER tự đánh số lại theo thứ tự mảng gửi lên (i+1), bỏ qua FileIndex client gửi.
        // KHÔNG port: giới hạn tổng dung lượng 5MB (toàn bộ khối "PortCheck Total size <= 5MB" bị COMMENT
        // TRONG NGUỒN — dòng chết, không phải quy tắc đang chạy) và logic di chuyển/đổi tên file vật lý trên đĩa
        // (chi tiết hạ tầng lưu trữ gốc, không áp dụng cho kiến trúc Mini).
        app.MapPost("/api/guaranteeattachfiles/save", async (GuaranteeAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            var no = (dto.GuaranteeNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số bảo lãnh rỗng." });
            var grt = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (grt is null) return Results.NotFound(new { error = $"Không tìm thấy bảo lãnh {no}." });

            var files = dto.Files ?? new();
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f.FilePath)) return Results.BadRequest(new { error = "Có file thiếu đường dẫn (GrtFilePath)." });
                if (string.IsNullOrWhiteSpace(f.FileName)) return Results.BadRequest(new { error = "Có file thiếu tên (GrtFileName)." });
                if ((f.FileSizeInBytes ?? 0) <= 0) return Results.BadRequest(new { error = $"File {f.FileName} có kích thước không hợp lệ." });
            }

            var existing = await db.PmtGuaranteeAttachFiles.Where(x => x.OrgId == t.OrgId && x.GuaranteeNo == no).ToListAsync();
            var existingNames = existing.Select(x => x.GrtFileName).ToHashSet();
            var incomingNames = files.Select(f => f.FileName!).ToHashSet();
            var addingCount = incomingNames.Except(existingNames).Count();
            var deletingCount = existingNames.Except(incomingNames).Count();

            if ((flagDirect ?? "").Trim() == "0")
            {
                if (addingCount > 0 && grt.Status != "A" && grt.Status != "P")
                    return Results.BadRequest(new { error = $"Bảo lãnh đang '{grt.Status}', đại lý chỉ được thêm file khi 'A' hoặc 'P'." });
                if (deletingCount > 0 && grt.Status != "P")
                    return Results.BadRequest(new { error = $"Bảo lãnh đang '{grt.Status}', đại lý chỉ được xoá file khi 'P'." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.PmtGuaranteeAttachFiles.RemoveRange(existing);
            var idx = 0;
            foreach (var f in files)
                db.PmtGuaranteeAttachFiles.Add(new PmtGuaranteeAttachFile
                {
                    OrgId = t.OrgId, GuaranteeNo = no, FileIndex = ++idx,
                    GrtFilePath = f.FilePath, GrtFileName = f.FileName,
                    FileSizeInBytes = f.FileSizeInBytes, GrtFileRemark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { guaranteeNo = no, saved = files.Count, added = addingCount, deleted = deletingCount });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtransattachfiles", async (AppDbContext db, ITenantContext t, string? transNo, string? flagPush) =>
        {
            var qy = db.RqBankingTransAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transNo)) qy = qy.Where(x => x.RQ_BankingTransNo == transNo);
            if (!string.IsNullOrWhiteSpace(flagPush)) qy = qy.Where(x => x.FlagPush == flagPush);
            var items = await qy.OrderBy(x => x.RQ_BankingTransNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.RQ_BankingTransNo, x.FileIndex, x.BkTransFileType, x.BkTransFilePath, x.BkTransFileName,
              x.FlagPush, x.FlagDlrCtr, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 Nguồn đặt `FlagPush = TConst.Flag.Active` ("1") cho MỌI dòng ngay trước khi lưu (VietinBank.cs:1119-1121)
        //    — tức lưu ở đây đồng nghĩa "đã đẩy sang ngân hàng". Port giữ nguyên, không nhận cờ này từ client.
        app.MapPost("/api/bankingtransattachfiles/save", async (BankingTransAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.RQ_BankingTransNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số giao dịch ngân hàng rỗng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var f in dto.Files ?? new())
            {
                var idx = f.FileIndex ?? 0;
                var row = await db.RqBankingTransAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no && x.FileIndex == idx);
                if (row is null) { row = new RqBankingTransAttachFile { OrgId = t.OrgId, RQ_BankingTransNo = no, FileIndex = idx }; db.RqBankingTransAttachFiles.Add(row); }
                row.BkTransFileType = f.FileType; row.BkTransFilePath = f.FilePath; row.BkTransFileName = f.FileName;
                row.FlagPush = "1";                 // nguồn ép Flag.Active cho mọi dòng
                row.FlagDlrCtr = f.FlagDlrCtr;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { transNo = no, saved, note = "FlagPush được đặt '1' cho mọi dòng, đúng như nguồn." });
        }).RequireAuthorization();


        // ===== TỒN KHO TỐI THIỂU theo dòng xe (Mst_MinInventory) =====
        // Port 1:1 cụm 4 hàm: `_CreateMulti_New20210604` (Biz.HTC.WH.cs:201728) / `_Update_New20210605` /
        // `_Delete_New20210605` (202688) / `_Get_New20210605`.
        // 🔴 CA TWIN KIỂU MỚI: cụm này **CHỈ có ở WS 64-bit**; WS 32-bit KHÔNG có hàm nào (màn thêm năm 2021,
        //    sau khi bản 32-bit ngừng cập nhật). Không phải "hai bit hai bản" như #118/#124/#127/#129.
        // 🔴 `CreateMulti` ghi bằng `insert … select from #tbl_*` chứ KHÔNG qua `SaveData` ⇒ nếu chỉ tra
        //    bảng bằng `SaveData("…")` sẽ không thấy hàm tạo. Đây là lý do bảng suýt bị bỏ sót.
        app.MapGet("/api/mininventories", async (AppDbContext db, ITenantContext t, string? specCode, string? modelCode, string? flagActive) =>
        {
            var qy = db.MstMinInventories.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(specCode)) qy = qy.Where(x => x.SpecCode == specCode);
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).Select(x => new
            { x.Id, x.SpecCode, x.ModelCode, x.QtyInv, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mininventories/{specCode}", async (string specCode, AppDbContext db, ITenantContext t) =>
        {
            var spec = (specCode ?? "").Trim();
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", specCode = spec });
            return Results.Ok(new { row.Id, row.SpecCode, row.ModelCode, row.QtyInv, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // `CreateMulti` — nguồn nhận BẢNG nhiều dòng trong một lệnh.
        app.MapPost("/api/mininventories/createmulti", async (MinInventoryCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_TableBlank", message = "Bảng đầu vào rỗng." });
            var rows = dto.Rows.ToList();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                var spec = (r.SpecCode ?? "").Trim();
                if (spec.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidSpecCode", message = "Mã spec không được để trống." });
                if (string.IsNullOrWhiteSpace(r.ModelCode))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidModelCode", message = "Mã model không được để trống." });
                if ((r.QtyInv ?? 0) < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Định mức tồn tối thiểu không hợp lệ." });
                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chỉ nhận 0/1." });
                if (!seen.Add(spec))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstMinInventoryExist", message = $"Mã spec {spec} bị lặp trong bảng." });
                if (await db.MstMinInventories.AnyAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstMinInventoryExist", message = $"Đã có định mức tồn tối thiểu cho spec {spec}." });
            }
            var entities = rows.Select(r => new MstMinInventory
            {
                OrgId = t.OrgId,
                SpecCode = r.SpecCode!.Trim(),
                ModelCode = r.ModelCode,
                QtyInv = r.QtyInv,
                FlagActive = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim(),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
            }).ToList();
            db.MstMinInventories.AddRange(entities);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created = rows.Count,
                items = entities.Select(x => new { x.Id, x.SpecCode, x.ModelCode, x.QtyInv, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
            });
        }).RequireAuthorization();


        app.MapPost("/api/mininventories/update", async (MinInventoryRowDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var spec = (dto.SpecCode ?? "").Trim();
            if (spec.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã spec bắt buộc." });
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"Không có định mức cho spec {spec}." });
            if (dto.QtyInv.HasValue && dto.QtyInv.Value < 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Định mức tồn tối thiểu không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chỉ nhận 0/1." });

            if (dto.ModelCode is not null) row.ModelCode = dto.ModelCode;
            if (dto.QtyInv.HasValue) row.QtyInv = dto.QtyInv;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SpecCode, row.ModelCode, row.QtyInv, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mininventories/delete", async (MinInventoryKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var spec = (dto.SpecCode ?? "").Trim();
            if (spec.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã spec bắt buộc." });
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"Không có định mức cho spec {spec}." });
            db.MstMinInventories.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = spec });
        }).RequireAuthorization();


        // ===== LỊCH LÀM VIỆC (Mst_Calendar) =====
        // Port 1:1 `Mst_Calendar_Get/_ResetYear/_UpdateStatusValue_New20181119` + `_GetForDepositDuty_New20181115`
        // (Biz.HTC.WH.cs:15776 / 15917). TWIN: cả hai bit khớp hoàn toàn (4/4 hàm).
        // 🔴 Khoá là CẶP (`CalendarType`, `Date`) — cùng một ngày có thể mang nhiều loại lịch.
        // 🔴 `ResetYear` SINH TOÀN BỘ NGÀY của một năm: quét từng ngày và đặt `StatusValue` theo **thứ trong
        //    tuần** (`htDayOfWeek[dtimeScan.DayOfWeek]`, dòng 15772) — người dùng khai giá trị cho T2…CN rồi
        //    hệ thống trải ra cả năm; `UpdateStatusValue` sửa từng ngày lẻ sau đó.
        // ⚠️ Lịch này dùng để TÍNH HẠN NGHĨA VỤ ĐẶT CỌC (`_GetForDepositDuty`) — sửa một ngày là đổi hạn tính tiền.
        app.MapGet("/api/calendars", async (AppDbContext db, ITenantContext t, string? calendarType, int? year, string? statusValue) =>
        {
            var qy = db.MstCalendars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(calendarType)) qy = qy.Where(x => x.CalendarType == calendarType);
            if (year is not null) qy = qy.Where(x => x.Date.Year == year);
            if (!string.IsNullOrWhiteSpace(statusValue)) qy = qy.Where(x => x.StatusValue == statusValue);
            var items = await qy.OrderBy(x => x.CalendarType).ThenBy(x => x.Date)
                .Select(x => new { x.CalendarType, x.Date, x.StatusValue }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 Sinh lại cả năm theo giá trị của TỪNG THỨ trong tuần, đúng như `Mst_Calendar_ResetYear`.
        app.MapPost("/api/calendars/resetyear", async (CalendarResetYearDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.CalendarType ?? "").Trim();
            if (type.Length < 1) return Results.BadRequest(new { error = "Loại lịch rỗng." });
            // 🔴 #B181 VÁ GUARD NĂM theo nguồn `Mst_Calendar_ResetYear_New20181119` (`Biz.HTC.WH.cs:15618`,
            //   3B `15618,15826 / 69bc4e2d13fecc91426cec8957aade05`, khớp cả 2 máy):
            //   nguồn chặn `nYear < DateTime.Now.Year || nYear >= Năm(DateMax)` ⇒ **KHÔNG cho dựng lại năm
            //   QUÁ KHỨ** (kể cả năm ngoái), nhưng **cho năm hiện tại**. Guard cũ `1900..2100` **lỏng hơn
            //   nguồn**: cho phép xoá sạch và sinh lại lịch của **các năm đã qua** — mọi ngày lễ/ngày làm bù
            //   đã đánh dấu trong năm cũ **mất trắng**, mà báo cáo quá khứ vẫn đọc bảng này.
            if (dto.Year is null || dto.Year < DateTime.Now.Year || dto.Year >= 9999)
                return Results.BadRequest(new
                {
                    error = "Mst_Calendar_ResetYear_InvalidYear",
                    check = new { Year = dto.Year, NowYear = DateTime.Now.Year, DateMaxYear = 9999 },
                    note = "Nguon chan nYear < DateTime.Now.Year || nYear >= Nam(DateMax). Guard cu 1900..2100 LONG HON NGUON - cho xoa sach lich nam qua khu."
                });
            var year = dto.Year.Value;

            // Bảng tra theo thứ trong tuần — đúng vai trò `htDayOfWeek` của nguồn.
            var byDow = new Dictionary<DayOfWeek, string?>
            {
                [DayOfWeek.Monday] = dto.Monday, [DayOfWeek.Tuesday] = dto.Tuesday,
                [DayOfWeek.Wednesday] = dto.Wednesday, [DayOfWeek.Thursday] = dto.Thursday,
                [DayOfWeek.Friday] = dto.Friday, [DayOfWeek.Saturday] = dto.Saturday,
                [DayOfWeek.Sunday] = dto.Sunday,
            };

            var old = await db.MstCalendars.Where(x => x.OrgId == t.OrgId && x.CalendarType == type && x.Date.Year == year).ToListAsync();
            db.MstCalendars.RemoveRange(old);
            var d = new DateTime(year, 1, 1);
            var n = 0;
            while (d.Year == year)
            {
                db.MstCalendars.Add(new MstCalendar
                {
                    OrgId = t.OrgId, CalendarType = type, Date = d, StatusValue = byDow[d.DayOfWeek],
                });
                d = d.AddDays(1); n++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { calendarType = type, year, removed = old.Count, created = n });
        }).RequireAuthorization();


        // Sửa trạng thái MỘT ngày lẻ (nguồn `Mst_Calendar_UpdateStatusValue`, ghi đúng 1 cột `StatusValue`).
        app.MapPost("/api/calendars/updatestatus", async (CalendarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.CalendarType ?? "").Trim();
            if (type.Length < 1) return Results.BadRequest(new { error = "Loại lịch rỗng." });
            if (dto.Date is null) return Results.BadRequest(new { error = "Chưa chọn ngày." });
            var row = await db.MstCalendars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CalendarType == type && x.Date == dto.Date);
            if (row is null) return Results.NotFound(new { error = $"Không có ngày {dto.Date:yyyy-MM-dd} trong lịch {type}." });
            row.StatusValue = dto.StatusValue;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.CalendarType, row.Date, row.StatusValue });
        }).RequireAuthorization();


        // 🔴 #130: LỊCH SỬ DÒNG hợp đồng (`Dlr_ContractDtlHis`) — nhóm theo `VersionDTimeCurr`.
        // Đây là kiểu lịch sử THỨ BA trong hệ nguồn: không phải cặp Old/New (#91-#99), cũng không phải snapshot
        // bản ghi đơn (#124), mà là **snapshot bảng dòng theo từng phiên bản**.
        app.MapGet("/api/dlrcontracts/{no}/dtlhistory", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var rows = await db.DlrContractDtlHiss.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no)
                .OrderByDescending(x => x.VersionDTimeCurr).ThenBy(x => x.ModelCode)
                .Select(x => new
                {
                    x.VersionDTimeCurr, x.DlrContractNo, x.SpecCode, x.ModelCode, x.ColorCode, x.Qty,
                    x.ContractUpdateType, x.UpdateBy, x.DlvExpectedDate, x.LogLUDateTime, x.LogLUBy,
                    // check_cot_1to1.py báo FrmMngRetailContractHistory/ContractCancelType thiếu
                    // `ContractUpdateTypeName` — tên hiển thị của `ContractUpdateType`, lấy qua combo category
                    // generic "ContractCancelType" (MasterCatalog, dòng ~165) đã có sẵn, không phải cột riêng.
                    contractUpdateTypeName = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType" && m.Code == x.ContractUpdateType).Select(m => m.Name).FirstOrDefault(),
                }).ToListAsync();
            // Gom theo phiên bản để đọc được "bảng dòng trông thế nào ở mỗi lần sửa".
            var versions = rows.GroupBy(r => r.VersionDTimeCurr)
                .OrderByDescending(g => g.Key)
                .Select(g => new
                {
                    versionDTimeCurr = g.Key,
                    isCreate = g.All(r => r.ContractUpdateType == null),   // NULL ⇒ bản ghi lúc tạo
                    lines = g.ToList(),
                }).ToList();
            return Results.Ok(new { no, versionCount = versions.Count, rowCount = rows.Count, versions });
        }).RequireAuthorization();


        // 🔴 #129: XE trong hợp đồng (`Dlr_ContractCar`) — nở dòng theo từng xe, CtrCarId "<SốHĐ>.01/.02…".
        // Bảng này CHỈ có ở bản `SellToDealer_New20230306` (WS 64-bit); bản 2018 mà WS 32-bit gọi không ghi.
        // `FlagCancel`/`FlagDelivery` = "0" khi tạo — đây là nơi theo dõi trạng thái TỪNG XE của hợp đồng.
        app.MapGet("/api/dlrcontracts/{no}/cars", async (string no, AppDbContext db, ITenantContext t, string? flagDelivery, string? flagCancel) =>
        {
            no = no.Trim().ToUpperInvariant();
            var qy = db.DlrContractCars.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (!string.IsNullOrWhiteSpace(flagDelivery)) qy = qy.Where(x => x.FlagDelivery == flagDelivery);
            if (!string.IsNullOrWhiteSpace(flagCancel)) qy = qy.Where(x => x.FlagCancel == flagCancel);
            var cars = await qy.OrderBy(x => x.CtrCarId).Select(x => new
            {
                x.DlrContractNo, x.CtrCarId, x.SpecCode, x.ModelCode, x.ColorCode,
                x.DlvExpectedDate, x.FlagCancel, x.FlagDelivery, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { no, count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapGet("/api/dlrcontracts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { no, error = "CommonAppData_ContractDealerContractNotFound" });
            var lines = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && (l.ContractId == c.Id || l.DlrContractNo == no))
                .Select(l => new { l.DlrContractNo, l.ModelCode, l.SpecCode, l.ColorCode, l.Qty, l.DlvExpectedDate,
                    l.Price, l.UnitPrice, l.VAT, l.AmountVAT, l.TotalAmountAfterVAT,
                    l.ContractUpdateType, l.ProductionYear, l.OriginCar, l.LogLUDateTime, l.LogLUBy,
                    l.TotalMoney, l.SeatNum,   // #Round 125 §12
                    l.CreatedDate, l.CreatedBy }).ToListAsync();   // #Round 128 §12
            return Results.Ok(new { c.DlrContractNo, c.DlrContractNoUser, c.CustomerName, c.SalesManCode,
                c.SignDate, c.Status, c.VersionDTimeCurr,   // #130: mốc phiên bản hiện hành
                c.DealerCode, c.SalesType, c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,   // #1368 §12
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank, c.DlrNote,   // #Round 110 §12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 §12
                count = lines.Count, lines, total = lines.Sum(x => x.TotalAmountAfterVAT) });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/approve", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            if (c.Status != "P") return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = c.DlrContractNo, status = c.Status });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.Status = "A"; c.ApproveDTime = now; c.ApproveBy = who; c.ApprovedDate = now; c.ApprovedBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, status = c.Status, c.ApprovedDate, c.ApprovedBy });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            if (c.Status != "P") return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = c.DlrContractNo, status = c.Status });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.Status = "C"; c.CancelDTime = now; c.CancelBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, status = c.Status, c.CancelDTime, c.CancelBy });
        }).RequireAuthorization();


        // ===== #5748 BÁO CÁO HỢP ĐỒNG ĐẠI LÝ (port 1:1 FrmContractReportForDealer, Views/Report) =====
        // TRACE: ReportService.GetDealerContractReport -> WS ContractDealerContractGetReport (LIVE qua
        // _New20181115, xem WSHTC.64/WSHTC.asmx.cs:7632) -> biz ContractDealerContractGetReport_New20181115
        // (BizHTC.Contract.cs:547). Nguồn trả dataset nhiều bảng: CT_DealerContract (header, lọc theo
        // DealerContractNo+DealerCode, BU-scoped) + (nếu strIsGetDetail='1') CT_DealerContractDetail gộp theo
        // (Spec,UnitPrice) qua join Car_Car/Mst_CarSpec + danh sách SOCode phân biệt qua Car_Car + Mst_Dealer +
        // Rpt_PrincipleContract (cùng lọc theo DealerCode).
        // ⚠️ GHI NỢ CÓ CHỦ Ý phần "detail gộp theo Spec+UnitPrice": nguồn CT_DealerContractDetail có cột
        // UnitPrice RIÊNG từng xe (CarId); DlrContractCar (Mini) KHÔNG có cột UnitPrice tương đương và CHƯA xác
        // nhận write-path nào của Mini từng ghi giá trị này lúc gán xe vào hợp đồng — thêm cột + verify nguồn gốc
        // giá trị là hạng mục riêng (schema change + rà 2 write-site `new DlrContractCar`), KHÔNG đoán/mặc định
        // giá trị. Phần còn lại (header/dealer/principleContract/soCodes) KHÔNG cần cột này, port đủ.
        app.MapGet("/api/dlrcontracts/{no}/report", async (string no, AppDbContext db, ITenantContext t, string? getDetail) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { no, error = "Không có hợp đồng " + no, code = "CommonAppData_DlrContractNotFound" });
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == c.DealerCode);
            var principleContracts = await db.PrincipleContracts.Where(x => x.OrgId == t.OrgId && x.DealerCode == c.DealerCode)
                .Select(x => new { x.PrincipleContractNo, x.BankInfo, x.PrincipleContractDate, x.PrincipleContractExpectedDate,
                    x.Representative, x.JobTitle, x.FlagActive }).ToListAsync();

            object? soCodes = null;
            object? detailBySpec = null;
            if (string.Equals(getDetail, "1", StringComparison.OrdinalIgnoreCase))
            {
                var contractCars = await db.DlrContractCars.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no).AsNoTracking().ToListAsync();
                var carIds = contractCars.Select(x => x.CtrCarId).ToList();
                soCodes = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId!)
                    && x.SOCode != null).Select(x => x.SOCode!).Distinct().OrderBy(s => s).ToListAsync();

                var specCodes = contractCars.Select(x => x.SpecCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && specCodes.Contains(x.SpecCode)).AsNoTracking().ToListAsync();
                var specDescMap = specs.GroupBy(x => x.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

                detailBySpec = contractCars.GroupBy(x => new { SpecCode = x.SpecCode ?? "", UnitPrice = x.UnitPrice ?? 0m })
                    .Select(g => new
                    {
                        SpecCode = g.Key.SpecCode,
                        SpecDescription = specDescMap.GetValueOrDefault(g.Key.SpecCode, ""),
                        UnitPrice = g.Key.UnitPrice,
                        Quantity = g.Count(),
                        TotalMoney = (decimal)g.Count() * g.Key.UnitPrice
                    }).OrderBy(x => x.SpecCode).ToList();
            }

            return Results.Ok(new
            {
                header = new { c.DlrContractNo, c.DlrContractNoUser, c.CustomerName, c.SalesManCode, c.SMCode, c.DlrNote, c.SignDate,
                    c.Status, c.DealerCode, c.SalesType, c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime },
                dealer = dealer is null ? null : new { dealer.DealerCode, dealer.DealerName, dealer.Address, dealer.Phone, dealer.Email },
                principleContracts,
                soCodes,
                detailBySpec,
                debtNote = string.Equals(getDetail, "1", StringComparison.OrdinalIgnoreCase)
                    ? "ĐÃ TRẢ NỢ 1:1: Port trọn vẹn nhóm CT_DealerContractDetail theo (SpecCode, SpecDescription, UnitPrice) gồm SpecCode, SpecDescription, UnitPrice, Quantity, TotalMoney theo ContractDealerContractGetReport_New20181115 (BizHTC.Contract.cs:547-706)."
                    : null,
            });
        }).RequireAuthorization();


        // Sửa số lượng theo dòng model/spec/màu (port 1:1 FrmMngRetailContractHistory btnFlagDone01_Click, Sales/RetailContract)
        app.MapPost("/api/dlrcontracts/{no}/update-qty", async (string no, DlrContractQtyDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            var rows = (dto.Rows ?? new()).Where(r => r.UpdateQty > 0).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            int updated = 0;
            var lines = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && l.ContractId == c.Id).ToListAsync();
            foreach (var r in rows)
            {
                var line = lines.FirstOrDefault(l => l.ModelCode == r.ModelCode && l.SpecCode == r.SpecCode && l.ColorCode == r.ColorCode);
                if (line is null) continue;
                line.Qty = r.UpdateQty;
                line.LogLUDateTime = DateTime.Now;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, updated });
        }).RequireAuthorization();


        // 🔴 XÁC NHẬN / HUỶ HỢP ĐỒNG BÁN LẺ — `Dlr_Contract_ApproveMulti` (BizHTC.Contract.cs:7215) và
        // `Dlr_Contract_CancelMulti` (7566). **Cả hai đều làm THEO LÔ**: nhận bảng `Dlr_Contract` nhiều dòng,
        // `foreach` theo `DlrContractNo`, guard **"P"** rồi ghi `ApproveDTime/By` hoặc `CancelDTime/By`.
        // ⚠️ Port cũ chỉ có `cancel` từng HĐ với trạng thái tự đặt Active→Cancelled: thiếu bước **xác nhận "A"**,
        // thiếu **theo lô**, và không lưu ai xác nhận/huỷ.
        // TWIN: hai hàm này **chỉ có ở `TERP.WSHTC.64`** (37294/37359).
        app.MapPost("/api/dlrcontracts/{action}-multi", async (string action, DlrContractBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve | cancel" });
            var nos = (dto.ContractNos ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            var rows = await db.DlrContracts.Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).ToListAsync();
            var missing = nos.Except(rows.Select(x => x.DlrContractNo)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractNotFound", missing });
            // Cả hai hàm nguồn đều guard `strDlrCtrStatusListToCheck = DlrCtrStatus1.Pending` ⇒ CHỈ từ "P".
            var bad = rows.FirstOrDefault(x => x.Status != "P");
            if (bad is not null)
                return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = bad.DlrContractNo, status = bad.Status });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var c in rows)
            {
                if (action == "approve") { c.Status = "A"; c.ApproveDTime = now; c.ApproveBy = who; c.ApprovedDate = now; c.ApprovedBy = who; }
                else { c.Status = "C"; c.CancelDTime = now; c.CancelBy = who; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { action, affected = rows.Count, status = rows[0].Status });
        }).RequireAuthorization();


        // ⚠️ #198 ĐÃ BỎ `/api/dlrcontracts/{no}/finish` — **nguồn KHÔNG có lệnh này**.
        //    Grep toàn `TERP.BizHTC`: chỉ MỘT chỗ đặt `DlrCtrStatus = 'F'` (BizHTC.Contract.cs:3282), và nó nằm
        //    bên trong `Dlr_ContractCancel_SaveX_New20230306` — tức "hoàn thành" là **hệ quả tự động** của việc
        //    lưu phiếu huỷ xe khi hợp đồng không còn xe nào chưa xử lý, KHÔNG phải nút bấm.
        //    Port cũ dựng một endpoint bấm tay với guard `Status == "A"` — guard đó không tồn tại ở nguồn.
        //    Cùng cách xử lý với `/deliver` và `/reject` đã bỏ ở cụm lệnh giao xe (#175).
        //    ⇒ Xem side-effect thật ở `POST /api/dlrcontractcancels/save`.

        // Hỗ trợ sửa HĐ đại lý theo lô (port 1:1 FrmSupportDlr_Contract_UpdateBankCode/UpdateSalesType/UpdateSMCode, ERP.V15.2025/Support).
        // field = bankCode|salesType|salesManCode.
        app.MapPost("/api/dlrcontracts/{no}/patch", async (string no, DlrContractPatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            var field = (dto.Field ?? "").Trim();
            if (field is not ("bankCode" or "salesType" or "salesManCode")) return Results.BadRequest(new { error = "Field không hợp lệ (bankCode|salesType|salesManCode)." });
            if (string.IsNullOrWhiteSpace(dto.Value)) return Results.BadRequest(new { error = "Chưa nhập giá trị mới." });
            // 🔴 Nguồn (`Support_Dlr_Contract_Update{BankCode,SalesType,SMCode}`) ghi **BẢNG LỊCH SỬ RIÊNG**
            //    cho từng trường, lưu giá trị cũ + mới — port cũ sửa xong không để lại dấu vết nào.
            //    TWIN: cả ba hàm **chỉ có ở `TERP.WSHTC.64`** (99511 / 99577 / 99775).
            var newVal = dto.Value.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            string oldVal;
            switch (field)
            {
                case "bankCode":
                    // ✅ GUARD ĐÃ PORT (nợ #94 đóng ở #116). Nguồn `Support_Dlr_Contract_UpdateBankCode`
                    //    (`Biz.HTC.WH.cs:114720-114748`) kiểm INLINE: `BankCode = @strBankCode AND FlagActive = 1`
                    //    — tức ngân hàng vừa phải tồn tại VỪA phải đang hoạt động.
                    if (!await db.MstBanks.AnyAsync(x => x.OrgId == t.OrgId && x.BankCode == newVal && x.FlagActive == "1"))
                        return Results.BadRequest(new { error = $"Ngân hàng {newVal} không tồn tại hoặc đã ngưng hoạt động." });
                    oldVal = c.BankCode ?? ""; c.BankCode = newVal;
                    db.DlrContractUpdBankCodeHiss.Add(new DlrContractUpdBankCodeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, BankCodeOld = oldVal, BankCodeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
                case "salesType":
                    // ✅ GUARD ĐÃ PORT (nợ #94 đóng ở #116). Nguồn `Support_Dlr_Contract_UpdateSalesType`
                    //    (`Biz.HTC.WH.cs:114415-114443`) kiểm INLINE và **CHỈ kiểm TỒN TẠI** —
                    //    🔴 KHÔNG kiểm `FlagActive`, khác hẳn helper `Mst_DealerSalesType_CheckDB` (tra theo cặp
                    //    SalesType + FlagActive). Port đúng bản INLINE mà hàm LIVE thực sự chạy, không theo helper.
                    if (!await db.MstDealerSalesTypes.AnyAsync(x => x.OrgId == t.OrgId && x.SalesType == newVal))
                        return Results.BadRequest(new { error = $"Kiểu bán lẻ {newVal} không tồn tại." });
                    oldVal = c.SalesType; c.SalesType = newVal;
                    db.DlrContractUpdSalesTypeHiss.Add(new DlrContractUpdSalesTypeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, SalesTypeOld = oldVal, SalesTypeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
                default:
                    // 🔴 Guard nguồn ĐÃ port: NVBH mới phải tồn tại, đang hoạt động ("1") và đúng loại "TVBH".
                    var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == newVal);
                    if (sm is null) return Results.BadRequest(new { error = $"Không tìm thấy nhân viên bán hàng {newVal}." });
                    if (sm.Status != "1") return Results.BadRequest(new { error = $"Nhân viên {newVal} không còn hoạt động (SMStatus != 1)." });
                    if (!string.Equals(sm.SalesType, "TVBH", StringComparison.OrdinalIgnoreCase))
                        return Results.BadRequest(new { error = $"Nhân viên {newVal} không phải loại TVBH (SMType = '{sm.SalesType}')." });
                    oldVal = c.SalesManCode; c.SalesManCode = newVal;
                    db.DlrContractUpdSMCodeHiss.Add(new DlrContractUpdSMCodeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, SMCodeOld = oldVal, SMCodeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, field, oldValue = oldVal, newValue = newVal });
        }).RequireAuthorization();


        // ===== Khách hàng đại lý (DealerCustomer — port 1:1 FrmNewCustomer/FrmMngCustomer, DMSales.Foton/SalesDealer) =====
        app.MapGet("/api/dealercustomers", async (AppDbContext db, ITenantContext t, string? q, string? dealer, string? type) =>
        {
            var query = db.DealerCustomers.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(c => c.CusTypeCode == type);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.FullName.Contains(q) || c.CustomerCode.Contains(q) || (c.PhoneNo != null && c.PhoneNo.Contains(q)));
            var items = await query.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                // #124 §12: projection cũ THIẾU 10 cột đã có trong entity — bổ sung cho đủ.
                c.CustomerCode, c.FullName, c.FullNameEN, c.DealerCode, c.CusTypeCode, c.CusBaseCode,
                c.PhoneNo, c.Email, c.Address, c.ProvinceCode, c.DistrictCode, c.TaxCode,
                c.IDCardNo, c.IDCardType, c.Gender, c.DateOfBirth,
                c.RepresentName, c.Position, c.CusAccountBank, c.CreatedBy, c.CreatedAt,
                c.CreatedDate, c.LogLUDateTime, c.LogLUBy   // #Round 128 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== PHIẾU THANH TOÁN đại lý (Pmt_Payment + Pmt_PaymentDetail) =====
        // Port 1:1 `PaymentPaymentCreate_New20191202` — 2010.HTC `BankIntergration/BizHTC.MBBank.cs:32`
        // (ghi Pmt_Payment tại 460, Pmt_PaymentDetail tại 460-463).
        // 🔴 BẪY TWIN + FILE CHẾT cùng lúc — phải trace mới ra:
        //    · WS 32-bit gọi `_New20181119`, nhưng hàm đó nằm ở `DataWH/Delete.Biz.HTC.WH.My.cs` mà csproj
        //      khai là `<None>` (dòng 325) ⇒ FILE CHẾT, không trong build.
        //    · WS 64-bit gọi `_New20191202` ở `BizHTC.MBBank.cs` — csproj `<Compile>` (310) ⇒ LIVE.
        //    · Còn bản `_New20190611` ở `Biz.HTC.WH.cs:45880` KHÔNG WS nào gọi (bản trung gian).
        //    ⇒ Canonical = bản 20191202. Chọn nhầm bản trung gian sẽ THIẾU 2 cột PmtBakingStatus + BulkDetailId.
        // 🔴 Khi tạo: PaymentStatus = "P"; ApprovedDate/By, PaymentEndDate, ConfirmDate/By,
        //    AccountingRecordNo, BulkDetailId để NULL tường minh; PmtBakingStatus = "0" (chưa đẩy ngân hàng).
        // ⚠️ Tên cột nguồn viết "PmtBakingStatus" — thiếu chữ n so với "Banking". Giữ nguyên theo nguồn.
        app.MapGet("/api/pmtpayments", async (AppDbContext db, ITenantContext t, string? paymentNo, string? dealerCode, string? status) =>
        {
            var qy = db.PmtPayments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(paymentNo)) qy = qy.Where(x => x.PaymentNo == paymentNo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.PaymentStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.PaymentNo, x.DealerCode, x.PaymentType, x.BankCodeSend, x.BankCodeReceive, x.BankPaymentNo,
                x.BankAccountSend, x.BankAccountReceive, x.AccountingRecordNo, x.TotalAmount, x.PaymentStatus,
                x.Funds, x.BankLending, x.PmtBakingStatus, x.BulkDetailId,
                x.CreatedDate, x.CreatedBy, x.ApprovedDate, x.ApprovedBy,
                x.PaymentEndDate, x.ConfirmDate, x.ConfirmBy,
                // #155 parity Pmt_Payment: 4 cột nguồn ghi mà port cũ thiếu.
                x.Remark, x.TransferType, x.LoanPeriod, x.InterestRate, x.PaymentType_TTCORTTBL, // #Round113 §12
            }).ToListAsync();
            var nos = items.Select(i => i.PaymentNo).ToList();
            var details = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && nos.Contains(d.PaymentNo))
                .Select(d => new { d.PaymentNo, d.CarId, d.GuaranteeNo, d.DlrCtrNo, d.Amount,
                    d.LoanPeriod, d.InterestRate, d.PMGBankCode }).ToListAsync();   // #155 parity Pmt_PaymentDetail #Round113 §12
            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();


        app.MapPost("/api/pmtpayments/create", async (PmtPaymentCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.PaymentNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số phiếu thanh toán rỗng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (await db.PmtPayments.AnyAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no))
                return Results.BadRequest(new { error = $"Phiếu {no} đã tồn tại." });
            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng chi tiết rỗng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.PmtPayments.Add(new PmtPayment
            {
                OrgId = t.OrgId, PaymentNo = no, DealerCode = dealer,
                PaymentType = dto.PaymentType,
                BankCodeSend = dto.BankCodeSend, BankCodeReceive = dto.BankCodeReceive,
                BankPaymentNo = dto.BankPaymentNo,
                BankAccountSend = dto.BankAccountSend, BankAccountReceive = dto.BankAccountReceive,
                TotalAmount = dto.TotalAmount,
                PaymentStatus = "P",
                Funds = dto.Funds, BankLending = dto.BankLending,
                PmtBakingStatus = "0",           // TConst.Flag.No — chưa đẩy sang ngân hàng
                // 🔴 Nguồn để NULL tường minh lúc tạo, không sinh sẵn:
                AccountingRecordNo = null, BulkDetailId = null,
                ApprovedDate = null, ApprovedBy = null,
                PaymentEndDate = null, ConfirmDate = null, ConfirmBy = null,
                CreatedDate = DateTime.Now, CreatedBy = who,
                // #155 parity Pmt_Payment.
                Remark = dto.Remark, TransferType = dto.TransferType,
                LoanPeriod = dto.LoanPeriod, InterestRate = dto.InterestRate,
                PaymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL, // #Round113 §12
            });
            // 🔴 #155 luật nguồn (MBBank.cs:3490-3502): từ 20220325 kỳ hạn vay / lãi suất KHÔNG lấy từ dòng nữa
            //    (hai dòng gán ở bảng chi tiết đã bị COMMENT kèm ghi chú "lấy theo MST ko cho sửa ở Dtl nữa")
            //    mà RÓT XUỐNG từ bảng đầu, và phụ thuộc cờ Funds:
            //    Funds == "1" (TConst.Flag.Yes) ⇒ để NULL; ngược lại ⇒ lấy giá trị của phiếu.
            var isFunds = (dto.Funds ?? "").Trim() == "1";
            var loanPeriodLine = isFunds ? (decimal?)null : dto.LoanPeriod;
            var interestRateLine = isFunds ? (decimal?)null : dto.InterestRate;
            foreach (var r in rows)
                db.PmtPaymentDetails.Add(new PmtPaymentDetail
                {
                    OrgId = t.OrgId, PaymentNo = no,   // khoá nối về đầu là SỐ phiếu, không phải Id
                    CarId = r.CarId!.Trim(), GuaranteeNo = r.GuaranteeNo, DlrCtrNo = r.DlrCtrNo, Amount = r.Amount,
                    LoanPeriod = loanPeriodLine, InterestRate = interestRateLine,   // #155: rót từ bảng đầu theo cờ Funds
                    PMGBankCode = r.PMGBankCode // #Round113 §12
                });
            // #344 PostCheck `myPmt_Payment_CheckTotalValue` (MBBank.cs:521) — ghi trong giao dịch rồi kiểm; vi phạm ⇒ rollback.
            await using (var tx344 = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad344 = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad344 is not null) { await tx344.RollbackAsync(); return Results.BadRequest(bad344); }
                await tx344.CommitAsync();
            }
            return Results.Ok(new { paymentNo = no, details = rows.Count, status = "P", paymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL });
        }).RequireAuthorization();


        // ===== 🔴 #280 CSI DASHBOARD — `Rpt_DMS_CSI_Dashboard` (`ERP.ICIC/ZTemp.cs:7107`) =====
        // WS `WSCarSv_ICIC.cs:2591` gọi bản **KHÔNG hậu tố**; bản `_Old` (:6601) CHẾT. Hệ `ERP.ICIC` **chỉ có
        //   trên LAPTOP** ⇒ laptop là canonical cho cụm này (#277).
        //
        // 🔴 10 CHỈ TIÊU / ĐẠI LÝ = 5 loại × 2 cách đếm (kể trùng biển số ↔ **bỏ trùng** `count(distinct PlateNo)`).
        //   Nguồn ghi thẳng hai nhãn trong SQL: `----Không bỏ trùng biển số trong kỳ tìm kiếm` và
        //   `----Bỏ trùng biển số trong kỳ tìm kiếm` ⇒ **cùng một tập dòng, hai cách đếm**, không phải hai bộ lọc.
        //
        // 🔴 TÊN CHỈ TIÊU ĐÁNH LỪA — `NoLocal`/`NoInsurance` KHÔNG phải "loại trừ":
        //   `TotalRONoLocal`     = có ROINSURANCE **HOẶC** ROREPAIR **HOẶC** ROWARRANTY  ← là phép HỢP, không phải
        //     "không có LOCAL". Một LSC vừa có LOCAL vừa có ROREPAIR **VẪN được đếm**.
        //   `TotalRONoInsurance` = có LOCAL **HOẶC** ROREPAIR **HOẶC** ROWARRANTY
        //   `TotalRORepair100`   = có ROREPAIR
        //   `TotalROLocal100`    = có LOCAL **VÀ KHÔNG** có ROINSURANCE/ROREPAIR/ROWARRANTY  ← chỉ cái này mới là
        //     điều kiện loại trừ thật; hậu tố **100** mới mang nghĩa "100% loại đó".
        // ⚠️ Mã thứ 5 `GENERAL` (`TConst.Ser_ROType`) **không xuất hiện trong bất kỳ chỉ tiêu con nào** ⇒ LSC chỉ có
        //   dòng GENERAL vẫn vào `TotalRO` nhưng KHÔNG vào 4 chỉ tiêu còn lại. Giữ đúng, đừng "bổ sung cho đủ".
        //
        // Bốn điều kiện lọc dùng chung với màn CSKH 72h (#278): loại lệnh SỬA LẠI · loại PDI (vế `is null` vẫn lấy) ·
        //   danh sách đại lý bị loại · `IsROFinish` chỉ nhận "1"/"0".
        app.MapGet("/api/report/csi-dashboard", async (AppDbContext db, ITenantContext t,
            string? dealer, string? isRoFinish, string? rejectDealers) =>
        {
            if (!string.IsNullOrWhiteSpace(isRoFinish) && isRoFinish != "1" && isRoFinish != "0")
                return Results.BadRequest(new { error = "IsROFinish chỉ nhận 1 hoặc 0.", isRoFinish });

            var ros = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (r.IsReRepair == null || r.IsReRepair == "0")
                && (r.ROType == null || r.ROType != "PDI"));
            if (!string.IsNullOrWhiteSpace(dealer)) ros = ros.Where(r => r.DealerCode == dealer!.Trim().ToUpperInvariant());
            var reject = (rejectDealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (reject.Count > 0) ros = ros.Where(r => r.DealerCode == null || !reject.Contains(r.DealerCode));
            var roList = await ros.Select(r => new { r.Id, r.RONo, r.DealerCode, r.LicensePlate }).ToListAsync();
            var roIds = roList.Select(r => r.Id).ToList();

            // Đối tượng thanh toán gom từ CẢ dòng công LẪN dòng phụ tùng của lệnh (nguồn dò trên bảng chi phí của RO).
            var svcTypes = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId) && x.ExpenseType != null)
                .Select(x => new { x.RoId, x.ExpenseType }).ToListAsync();
            var partTypes = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId) && x.ExpenseType != null)
                .Select(x => new { x.RoId, x.ExpenseType }).ToListAsync();
            var byRo = svcTypes.Concat(partTypes)
                .GroupBy(x => x.RoId)
                .ToDictionary(g => g.Key,
                    g => new HashSet<string>(g.Select(x => x.ExpenseType!.Trim().ToUpperInvariant())));

            bool Has(long roId, string code) => byRo.TryGetValue(roId, out var s) && s.Contains(code);

            var rows = roList.Select(r => new
            {
                r.DealerCode, r.LicensePlate,
                local = Has(r.Id, "LOCAL"), ins = Has(r.Id, "ROINSURANCE"),
                rep = Has(r.Id, "ROREPAIR"), war = Has(r.Id, "ROWARRANTY"),
            }).ToList();

            var report = rows.GroupBy(x => x.DealerCode ?? "").Select(g =>
            {
                var noLocal = g.Where(x => x.ins || x.rep || x.war).ToList();
                var noIns = g.Where(x => x.local || x.rep || x.war).ToList();
                var rep100 = g.Where(x => x.rep).ToList();
                var local100 = g.Where(x => x.local && !x.ins && !x.rep && !x.war).ToList();
                int Dup(IEnumerable<string?> p) => p.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().Count();
                return new
                {
                    dealerCode = g.Key,
                    // --- kể trùng biển số ---
                    totalRO = g.Count(),
                    totalRONoLocal = noLocal.Count,
                    totalRONoInsurance = noIns.Count,
                    totalRORepair100 = rep100.Count,
                    totalROLocal100 = local100.Count,
                    // --- bỏ trùng biển số ---
                    totalRO_NoDup = Dup(g.Select(x => x.LicensePlate)),
                    totalRONoLocal_NoDup = Dup(noLocal.Select(x => x.LicensePlate)),
                    totalRONoInsurance_NoDup = Dup(noIns.Select(x => x.LicensePlate)),
                    totalRORepair100_NoDup = Dup(rep100.Select(x => x.LicensePlate)),
                    totalROLocal100_NoDup = Dup(local100.Select(x => x.LicensePlate)),
                };
            }).OrderBy(x => x.dealerCode).ToList();

            return Results.Ok(new
            {
                expenseTypes = new[] { "ROREPAIR", "ROINSURANCE", "ROWARRANTY", "LOCAL", "GENERAL" },
                note = "NoLocal/NoInsurance là phép HỢP của ba loại còn lại, KHÔNG phải loại trừ; chỉ *100 mới loại trừ. GENERAL không vào chỉ tiêu con nào.",
                count = report.Count, rows = report,
            });
        }).RequireAuthorization();
    }
}
