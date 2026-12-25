using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Kết quả tạo giao dịch: <see cref="Deal"/> null là bị chặn, khi đó Status/Code/Message là lý do.</summary>
public sealed record RetailDealResult(int Status, string? Code, string? Message, DealerDeal? Deal = null, int Cars = 0);

/// <summary>
/// Tạo giao dịch bán lẻ của đại lý — port `DealerSalesDealCreateX_New20230306` (2010.HTC `DataWH/Biz.HTC.WH.hkt.cs:4077`)
/// cùng bước đồng bộ HTCV của `DealerSalesDealCreate_New20250620` (`:5583`). Mọi bước nằm trong một transaction.
/// Trạng thái hợp đồng do `RetailContractColorCheck` kiểm trước, vì đó là bước của màn hình.
/// </summary>
public static class RetailDealCreator
{
    private const string Pre = "ErrHTC.DealerSalesDealCreate_";

    private sealed class DealStop(string code, string message, int status = 400) : Exception(message)
    {
        public string Code => code;
        public int Status => status;
    }

    private sealed record Line(DealerDealCarDto Input, CarVinMaster Car, DealerToDealerCar Owned, WarrantyExpires Warranty, DlrContractCar ContractCar)
    {
        public string Vin => Up(Car.VIN);
        public string Spec => ActualSpec(Car);
    }

    public static async Task<RetailDealResult> CreateAsync(AppDbContext db, Guid orgId, string who, DealerDealDto dto, HttpClient http, IConfiguration cfg, DateTime now)
    {
        try
        {
            // Serializable: hai người bấm cùng lúc không bán trùng một xe hay một CarID hợp đồng.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var (deal, cars) = await CreateInTxAsync(db, orgId, who, dto, http, cfg, now);
            await tx.CommitAsync();
            return new(200, null, null, deal, cars);
        }
        catch (DealStop ex)
        {
            db.ChangeTracker.Clear();
            return new(ex.Status, ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "40001" })
        {
            db.ChangeTracker.Clear();
            return new(409, "ErrHTC.DealerSalesDealCreate", "Có người khác đang lập giao dịch cho cùng xe hoặc hợp đồng, vui lòng thử lại.");
        }
    }

    private static async Task<(DealerDeal Deal, int Cars)> CreateInTxAsync(AppDbContext db, Guid orgId, string who, DealerDealDto dto, HttpClient http, IConfiguration cfg, DateTime now)
    {
        var dealerCode = Up(dto.DealerCode);
        var contractNo = Up(dto.DlrContractNo);
        var salesType = Up(dto.SalesType);
        var dealDate = (dto.DealDate ?? now).Date;
        var flagPdi = dto.FlagPDI == "0" ? "0" : "1";

        // ===== Phần đầu (:4141-4316) =====
        if (dealerCode == "") throw new DealStop("ErrHTC.CommonAppData_InvalidDealerCode", "Chưa chọn đại lý.");
        if (Up(dto.DealNoUser) == "") throw new DealStop(Pre + "InvalidDealNoUser", "Chưa nhập số giao dịch nội bộ của đại lý.");
        if (dealDate > now.Date) throw new DealStop(Pre + "InvalidDealDate", "Ngày giao dịch không được sau ngày hôm nay.");
        if (contractNo == "") throw new DealStop(Pre + "InvalidDlrContractNo", "Chưa nhập số hợp đồng bán lẻ.");
        if (salesType == "") throw new DealStop(Pre + "InvalidSalesType", "Phải chọn kiểu bán lẻ.");
        if (flagPdi == "0" && string.IsNullOrWhiteSpace(dto.ReasonNotPDI)) throw new DealStop(Pre + "InvalidReasonNotPDI", "Chưa nhập lý do không PDI.");

        var dealer = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dealerCode)
            ?? throw new DealStop("ErrHTC.CommonAppData_DealerNotFound", $"Đại lý {dealerCode} không tồn tại.");
        if ((dealer.FlagActive ?? dealer.Status) == "0") throw new DealStop("ErrHTC.CommonAppData_DealerInvalidFlagActive", $"Đại lý {dealerCode} đã ngừng hoạt động.");

        var contract = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == contractNo);
        var buyer = Up(dto.CustomerCodeBuyer);
        // Màn cũ điền sẵn người đứng tên = người giao dịch của hợp đồng, người lái = người mua (FrmNewDeal.cs:505-535).
        var holder = FirstNonEmpty(dto.CustomerCodeHolder, contract?.TransactorCode, buyer);
        var driver = FirstNonEmpty(dto.CustomerCodeDriver, buyer);
        foreach (var (role, code) in new[] { ("mua", buyer), ("đứng tên", holder), ("lái", driver) })
        {
            var customer = code == "" ? null : await db.DealerCustomers.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.CustomerCode.ToUpper() == code);
            if (customer is null) throw new DealStop(Pre + "CustomerNotFound", $"Không tìm thấy khách hàng {role} '{code}'.");
            if (Up(customer.DealerCode) != dealerCode) throw new DealStop(Pre + "CustomerBelongToAnotherDealer", $"Khách hàng {role} '{code}' không thuộc đại lý {dealerCode}.");
        }

        var contractLines = await db.DlrContractDetails.AsNoTracking()
            .Where(d => d.OrgId == orgId && d.DlrContractNo != null && d.DlrContractNo.ToUpper() == contractNo).ToListAsync();
        if (contract is null || contractLines.Count == 0)
            throw new DealStop("ErrHTC.CommonAppData_DlrContractDetailNotFound", $"Hợp đồng bán lẻ {contractNo} không tồn tại hoặc chưa có dòng xe.");

        var bankCode = Up(dto.BankCode);
        if (bankCode != "")
        {
            var bank = await db.MstBanks.AsNoTracking().FirstOrDefaultAsync(b => b.OrgId == orgId && b.BankCode.ToUpper() == bankCode)
                ?? throw new DealStop("ErrHTC.CommonAppData_BankNotFound", $"Ngân hàng {bankCode} không tồn tại.");
            if (bank.FlagActive != "1") throw new DealStop("ErrHTC.CommonAppData_BankInvalidFlagActive", $"Ngân hàng {bankCode} đã ngừng hoạt động.");
        }

        // ===== File đính kèm (:4320-4401) và kiểm tệp có thật trên máy chủ (zTemp.cs:5608) =====
        var files = dto.AttachFiles ?? [];
        foreach (var f in files)
        {
            var path = (f.DlsFilePath ?? "").Trim();
            if (path == "") throw new DealStop(Pre + "InvalidDlsFilePath", "File đính kèm thiếu đường dẫn.");
            if (string.IsNullOrWhiteSpace(f.DlsFileName)) throw new DealStop(Pre + "InvalidDlsFileName", "File đính kèm thiếu tên file.");
            if (!await db.UploadedFiles.AnyAsync(u => u.OrgId == orgId && u.FilePath == path))
                throw new DealStop("ErrHTC.Dls_DealAttachFileX_CheckFileExistServer", $"File {f.DlsFileName} chưa được tải lên máy chủ.");
        }

        // ===== Từng xe (:4404-4838) =====
        var input = (dto.Cars ?? []).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
        if (input.Count == 0) throw new DealStop(Pre + "TableDetailBeBlank", "Lưới danh sách xe trống.");
        var lines = new List<Line>();
        foreach (var c in input)
        {
            var line = await CheckCarAsync(db, orgId, dealerCode, contractNo, flagPdi, c, files.Count > 0, lines, now);
            lines.Add(line);
        }

        // ===== Xe phải nằm trong hợp đồng, đúng tới màu, theo quy cách thực tế (:4841-4865) =====
        foreach (var l in lines)
            if (!contractLines.Any(d => GroupKey(d.ModelCode, d.SpecCode, d.ColorCode) == GroupKey(l.Car.ModelCode, l.Spec, l.Car.ColorCode)))
                throw new DealStop(Pre + "InputDetailNotInDlrContract",
                    $"Xe {l.Vin} (model {l.Car.ModelCode}, quy cách {l.Spec}, màu {l.Car.ColorCode}) không có trong hợp đồng {contractNo}.");

        var contractDone = await CheckContractQtyAsync(db, orgId, contractNo, contractLines, lines);

        // ===== Ghi dữ liệu (:4867-5083) =====
        var dealNo = "DL" + now.ToString("yyMMddHHmmss");
        var deal = new DealerDeal
        {
            OrgId = orgId, DealNo = dealNo, DealNoUser = Up(dto.DealNoUser), DealerCode = dealerCode, DealDate = dealDate,
            CustomerCodeBuyer = buyer, CustomerCodeHolder = holder, CustomerCodeDriver = driver,
            DlrContractNo = contract.DlrContractNo, SalesType = salesType, FlagPDI = flagPdi, ReasonNotPDI = dto.ReasonNotPDI,
            BankCode = bankCode == "" ? null : bankCode, BankName = dto.BankName, PmtType = dto.PmtType, FlagInitDeal = "0", CtmCareFlag = "0",
            CreatedBy = who, CreatedDate = dto.CreatedDate ?? now, LogLUDateTime = now, LogLUBy = who,
        };
        db.DealerDeals.Add(deal);
        await db.SaveChangesAsync();   // lấy Id cho dòng con

        for (var i = 0; i < files.Count; i++)
            db.DlsDealAttachFiles.Add(new DlsDealAttachFile
            {
                OrgId = orgId, DealNo = dealNo, FileIndex = i + 1, DlsFilePath = files[i].DlsFilePath!.Trim(), DlsFileName = files[i].DlsFileName!.Trim(),
                DlsFileType = files[i].DlsFileType, DlsRemark = files[i].DlsRemark, LogLUDateTime = now, LogLUBy = who,
            });

        foreach (var l in lines)
        {
            db.DealerDealDetails.Add(new DealerDealDetail
            {
                OrgId = orgId, DealId = deal.Id, CarId = l.Owned.CarId, VIN = l.Vin, CtrCarId = l.ContractCar.CtrCarId, DealNoPrevious = DealerToDealerSale.HandOver(l.Owned), FlagCurrent = "1",
                CusInvoiceNo = Text(l.Input.CusInvoiceNo), CusInvoiceDate = l.Input.CusInvoiceDate?.Date,
                OS_HDDT_InvoiceCode = Text(l.Input.OS_HDDT_InvoiceCode), OS_HDDT_InvoiceLink = Text(l.Input.OS_HDDT_InvoiceLink),
                Price = l.Input.PriceAFVAT, PriceAFVAT = l.Input.PriceAFVAT,
                DeliveryDate = now.Date, DeliveryStatus = "A", ConfirmDate = now.Date, ConfirmBy = who,
                WarrantyExpiresDate = now.AddMonths(l.Warranty.WarrantyMonths).Date, WarrantyKM = l.Warranty.WarrantyKM,
                CreatedDate = l.Input.CreatedDate ?? now, CreatedBy = l.Input.CreatedBy ?? who, LogLUDateTime = l.Input.LogLUDateTime ?? now, LogLUBy = l.Input.LogLUBy ?? who,
            });

            var contents = HtcLegacyShared.BuildHmcPerformContents(dealerCode, now, l.Vin, "001A", salesType, now);
            if (contents.Length != 54)
                throw new DealStop("ErrHTC.CommonAppData_DealerSalesInvalidHMCTransactionLength",
                    $"Không lập được báo cáo HMC cho xe {l.Vin}: mã đại lý tối đa 10 ký tự, số khung đúng 17 ký tự, kiểu bán lẻ tối đa 2 ký tự (đang là '{salesType}').");
            db.HmcReports.Add(new HmcReport
            {
                OrgId = orgId, DealerCode = dealerCode, DealNo = dealNo, CarId = l.Owned.CarId, VIN = l.Vin, DeliveryType = "001A", SalesType = salesType,
                PerformDate = now.Date, CreatedDate = now.Date, CreatedBy = who, PerformContents = contents,
            });

            l.ContractCar.FlagDelivery = "1"; l.ContractCar.LogLUBy = who; l.ContractCar.LogLUDateTime = now;
        }

        // Giao đủ số lượng còn lại của hợp đồng thì hợp đồng hoàn thành (BizHTC.Contract.cs:6845).
        if (contractDone) { contract.FlagDealFinish = "1"; contract.Status = "F"; contract.LogLUBy = who; contract.LogLUDateTime = now; }
        await db.SaveChangesAsync();

        // Xe nhập từ HTCV: nguồn gọi trước khi commit, lỗi thì bỏ cả giao dịch.
        var htcvError = await HtcvRetailDealClient.SendAsync(db, orgId, deal, contract, contractLines, lines.Select(l => (l.Owned.CarId, l.Car)).ToList(), http, cfg, now);
        if (htcvError is { } e) throw new DealStop("ErrHTC.CmSys_WebServicesOutSide", e.Message, e.Status);
        return (deal, lines.Count);
    }

    /// <summary>Trả lại những gì việc tạo đã đổi khi xóa giao dịch bán lẻ (`Biz.HTC.WH.cs:96260-96390`). KHÔNG tự lưu, gọi trước khi xóa dòng.</summary>
    public static async Task RevertAsync(AppDbContext db, Guid orgId, DealerDeal deal, IReadOnlyCollection<DealerDealDetail> details, string who, DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(deal.DealerCodeBuyer)) return;   // bán ngang: DealerToDealerSale.RevertAsync
        foreach (var d in details)
        {
            var keys = new[] { Up(d.CarId), Up(d.VIN) }.Where(k => k != "").ToList();
            foreach (var car in await db.CarVinMasters.Where(c => c.OrgId == orgId && (keys.Contains(c.VIN.ToUpper()) || (c.CarId != null && keys.Contains(c.CarId.ToUpper())))).ToListAsync())
                car.SellStatus = "P";
            if (d.FlagCurrent != "1" || string.IsNullOrEmpty(d.DealNoPrevious)) continue;
            var carId = Up(d.CarId);
            foreach (var x in await (from x in db.DealerDealDetails
                                     join p in db.DealerDeals on x.DealId equals p.Id
                                     where x.OrgId == orgId && p.OrgId == orgId && p.DealNo == d.DealNoPrevious && x.CarId.ToUpper() == carId
                                     select x).ToListAsync())
                x.FlagCurrent = "1";
        }
        db.DlsDealAttachFiles.RemoveRange(await db.DlsDealAttachFiles.Where(f => f.OrgId == orgId && f.DealNo == deal.DealNo).ToListAsync());

        var contractNo = Up(deal.DlrContractNo);
        if (contractNo == "") return;
        var ctrCarIds = details.Where(d => d.CtrCarId != null).Select(d => Up(d.CtrCarId)).ToList();
        foreach (var c in await db.DlrContractCars.Where(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == contractNo && ctrCarIds.Contains(c.CtrCarId.ToUpper())).ToListAsync())
            c.FlagDelivery = "0";
        foreach (var c in await db.DlrContracts.Where(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == contractNo && c.FlagDealFinish == "1").ToListAsync())
        {
            c.FlagDealFinish = "0"; c.Status = "A"; c.LogLUBy = who; c.LogLUDateTime = now;
        }
    }

    private static async Task<Line> CheckCarAsync(AppDbContext db, Guid orgId, string dealerCode, string contractNo, string flagPdi, DealerDealCarDto c, bool hasFiles, List<Line> previous, DateTime now)
    {
        // `myDealerSales_CheckCarOfDealer` (BizHTC.DealerSales.cs:410). Màn hình gửi CarId hoặc VIN đều được.
        var key = Up(c.CarId);
        var car = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == orgId && (x.VIN.ToUpper() == key || (x.CarId != null && x.CarId.ToUpper() == key)))
            ?? throw new DealStop("ErrHTC.CmApp_DealerSales_CarIdNotFound", $"Xe {key} không có trong danh mục xe.");
        var keys = new[] { key, Up(car.CarId), Up(car.VIN) }.Where(k => k != "").Distinct().ToList();
        if (previous.Any(l => l.Car.Id == car.Id)) throw new DealStop(Pre + "DuplicateKeyDetail", $"Xe {key} bị trùng trong danh sách.");

        var past = await (from x in db.DealerDealDetails
                          join d in db.DealerDeals on x.DealId equals d.Id
                          where x.OrgId == orgId && d.OrgId == orgId && (keys.Contains(x.CarId.ToUpper()) || (x.VIN != null && keys.Contains(x.VIN.ToUpper())))
                          select new { Detail = x, Deal = d }).ToListAsync();
        var held = past.Where(p => Up(p.Deal.DealerCodeBuyer) == dealerCode).OrderByDescending(p => p.Deal.DealNo, StringComparer.Ordinal).FirstOrDefault();
        // Như DealerToDealerSale: app chưa sinh đủ giao dịch khởi tạo HTC → đại lý, thiếu thì lấy đại lý ở danh mục xe.
        if (held is null && (past.Any(p => p.Deal.FlagInitDeal == "1") || Up(car.DealerCode) != dealerCode))
            throw new DealStop("ErrHTC.CmApp_DealerSales_CarIdNotFound", $"Xe {key} không thuộc đại lý {dealerCode}.");
        if (car.FlagActive == "0" || await db.CarActiveStatuses.AnyAsync(a => a.OrgId == orgId && keys.Contains(a.CarId.ToUpper()) && a.FlagActive == "0"))
            throw new DealStop("ErrHTC.CmApp_DealerSales_CarInvalidFlagActive", $"Xe {key} đã bị hủy.");
        if (held is null ? past.Count > 0 : held.Detail.FlagCurrent != "1") throw new DealStop("ErrHTC.CmApp_DealerSales_CarInvalidFlagCurrent", $"Xe {key} đã được bán, không còn ở đại lý {dealerCode}.");
        if (!await db.DeliveryOrderCars.AnyAsync(x => x.OrgId == orgId && x.ConfirmStatus == "F" && (keys.Contains(x.Vin.ToUpper()) || (x.CarId != null && keys.Contains(x.CarId.ToUpper())))))
            throw new DealStop("ErrHTC.CmApp_DealerSales_CarInvalidCDODConfirmStatus", $"Đại lý chưa xác nhận nhập kho xe {key}.");

        var model = Up(car.ModelCode);
        var warranty = await db.WarrantyExpiresList.AsNoTracking().Where(w => w.OrgId == orgId && w.FlagActive == "1" && w.ModelCode.ToUpper() == model).OrderBy(w => w.Id).FirstOrDefaultAsync()
            ?? throw new DealStop(Pre + "WarrantyExpiresNotFound", $"Model {model} của xe {key} chưa khai báo hạn bảo hành.");

        await CheckInvoiceAsync(db, orgId, c, key, keys, hasFiles);

        // CarID hợp đồng (:4560-4600). Nguồn viết nhầm Equals thay cho Contains nên không bắt được mã trùng; màn cũ thì có chặn.
        var ctrCarId = Up(c.CtrCarId);
        if (ctrCarId == "") throw new DealStop(Pre + "InvalidCtrCarId", $"Xe {key} chưa chọn CarID hợp đồng.");
        if (previous.Any(l => Up(l.ContractCar.CtrCarId) == ctrCarId)) throw new DealStop(Pre + "DuplicateCtrCarId", $"CarID hợp đồng {ctrCarId} đang được chọn cho nhiều hơn 1 xe.");
        var contractCar = (await db.DlrContractCars.Where(x => x.OrgId == orgId && x.DlrContractNo.ToUpper() == contractNo && x.CtrCarId.ToUpper() == ctrCarId).ToListAsync())
            .FirstOrDefault(x => GroupKey(x.ModelCode, x.SpecCode, x.ColorCode) == GroupKey(car.ModelCode, car.SpecCode, car.ColorCode))
            ?? throw new DealStop("ErrHTC.Dlr_ContractCar_CheckDB_ContractCarNotFound", $"CarID hợp đồng {ctrCarId} không thuộc hợp đồng {contractNo} hoặc khác model, quy cách, màu của xe {key}.");
        if (contractCar.FlagCancel == "1") throw new DealStop("ErrHTC.Dlr_ContractCancel_CheckDB_FlagCancelNotMatched", $"CarID hợp đồng {ctrCarId} đã bị hủy.");
        if (contractCar.FlagDelivery == "1") throw new DealStop("ErrHTC.Dlr_ContractCancel_CheckDB_FlagDeliveryNotMatched", $"CarID hợp đồng {ctrCarId} đã giao xe.");

        if (flagPdi == "1") await CheckPdiAsync(db, orgId, dealerCode, Up(car.VIN), ctrCarId, now);
        if (c.PriceAFVAT <= 0) throw new DealStop(Pre + "InvalidPrice", $"Giá bán của xe {key} phải lớn hơn 0.");
        var owned = new DealerToDealerCar(car, held?.Detail.CarId ?? FirstNonEmpty(car.CarId, car.VIN), held?.Detail, held?.Deal.DealNo, past.Select(p => p.Detail).ToList());
        return new(c, car, owned, warranty, contractCar);
    }

    // Kiểm chứng bán lẻ (:4511-4558): không có file thì không được ghi hóa đơn; có file thì đủ cả 4 ô hoặc trống cả 4 ô.
    private static async Task CheckInvoiceAsync(AppDbContext db, Guid orgId, DealerDealCarDto c, string key, List<string> keys, bool hasFiles)
    {
        if (!hasFiles)
        {
            if (Text(c.CusInvoiceNo) is not null || c.CusInvoiceDate is not null)
                throw new DealStop(Pre + "InputDetailInvalidCusInvoiceNo", $"Xe {key} có số hoặc ngày hóa đơn khách nhưng giao dịch chưa có file đính kèm.");
            return;
        }
        var filled = new[] { Text(c.CusInvoiceNo) is not null, c.CusInvoiceDate is not null, Text(c.OS_HDDT_InvoiceCode) is not null, Text(c.OS_HDDT_InvoiceLink) is not null }.Count(x => x);
        if (filled is not (0 or 4))
            throw new DealStop(Pre + "InputDetailInvalidCusInvoiceNoOrDateOrLinkOrCodeSearch", $"Xe {key} phải nhập đủ số, ngày, mã tra cứu và link tra cứu hóa đơn khách, hoặc để trống cả bốn.");
        if (filled == 0) return;

        var htcInvoice = await db.InvoiceLines.AsNoTracking()
            .Where(i => i.OrgId == orgId && ((i.CarId != null && keys.Contains(i.CarId.ToUpper())) || keys.Contains(i.Vin.ToUpper()))).OrderBy(i => i.Id).FirstOrDefaultAsync();
        if (htcInvoice?.InvoiceDate is not { } invoiceDate)
            throw new DealStop("ErrHTC.CommonAppData_CarInvoiceListDetailNotFound", $"Xe {key} chưa có hóa đơn HTC xuất cho đại lý.");
        if (c.CusInvoiceDate!.Value.Date < invoiceDate.Date)
            throw new DealStop(Pre + "InputDetailInvalidCusInvoiceDate03", $"Ngày hóa đơn khách của xe {key} không được trước ngày hóa đơn HTC ({invoiceDate:dd/MM/yyyy}).");
    }

    // Yêu cầu PDI đã duyệt mới nhất của xe phải đúng CarID hợp đồng, RO đã xong và còn trong hạn DEAL.PDIHOUR (:4602-4762).
    private static async Task CheckPdiAsync(AppDbContext db, Guid orgId, string dealerCode, string vin, string ctrCarId, DateTime now)
    {
        var pdi = await (from f in db.DlrPdiRequestDetails
                         join r in db.DlrPdiRequests on f.DlrPdiReqId equals r.Id
                         where f.OrgId == orgId && r.OrgId == orgId && r.Status == "A" && r.DealerCode.ToUpper() == dealerCode && f.VIN != null && f.VIN.ToUpper() == vin
                         // Nguồn: null đứng cuối khi sắp giảm dần; PostgreSQL thì ngược lại nên phải nêu rõ.
                         orderby r.ApprovedDate == null, r.ApprovedDate descending, r.DlrPdiReqNo descending
                         select new { r.DlrPdiReqNo, f.CtrCarId, f.RONo, f.ROStatus, f.ROFinishedDate }).FirstOrDefaultAsync()
            ?? throw new DealStop(Pre + "InputDetail_InvalidDlrPDIRequest", $"Xe {vin} chưa có yêu cầu PDI được duyệt.");
        if (Up(pdi.CtrCarId) != ctrCarId)
            throw new DealStop(Pre + "InputDetail_DlrPDIReq_CtrCarId_NotLatest", $"Yêu cầu PDI mới nhất {pdi.DlrPdiReqNo} của xe {vin} gắn CarID hợp đồng '{pdi.CtrCarId}', không phải {ctrCarId}.");
        if (string.IsNullOrWhiteSpace(pdi.RONo)) throw new DealStop(Pre + "InputDetail_NotExistRO", $"Yêu cầu PDI {pdi.DlrPdiReqNo} của xe {vin} chưa có lệnh sửa chữa (RO).");
        if (pdi.ROStatus != "FNS") throw new DealStop(Pre + "InputDetail_InvalidROStatus", $"RO {pdi.RONo} của xe {vin} chưa hoàn thành.");

        var param = await db.ParamPdis.Where(p => p.OrgId == orgId && p.ParamCode.ToUpper() == "DEAL.PDIHOUR").Select(p => p.ParamValue).FirstOrDefaultAsync();
        if (!int.TryParse(param, out var hours)) throw new DealStop("ErrHTC.Mst_ParamPDI_ParamCodeNotFound", "Chưa khai báo tham số PDI DEAL.PDIHOUR (số giờ).");
        if (pdi.ROFinishedDate is not { } finished) throw new DealStop(Pre + "InputDetail_InvalidROFinishedDate", $"RO {pdi.RONo} của xe {vin} chưa có ngày hoàn thành.");
        if ((now - finished).TotalHours > hours) throw new DealStop(Pre + "InputDetail_InvalidROFinishedDate", $"RO {pdi.RONo} của xe {vin} đã hoàn thành quá {hours} giờ, phải làm lại PDI.");
    }

    /// <summary>`CheckSumDealQty` (RetailContract.cs:543) và `mycheck_Dlr_Contract_Qty` (Contract.cs:6683): số giao không quá số lượng trừ số hủy đã duyệt. Trả true nếu hợp đồng đã giao đủ.</summary>
    private static async Task<bool> CheckContractQtyAsync(AppDbContext db, Guid orgId, string contractNo, List<DlrContractDetail> contractLines, List<Line> lines)
    {
        var soldKeys = (await (from x in db.DealerDealDetails
                               join d in db.DealerDeals on x.DealId equals d.Id
                               where x.OrgId == orgId && d.OrgId == orgId && d.DlrContractNo != null && d.DlrContractNo.ToUpper() == contractNo
                               select new { x.CarId, x.VIN }).ToListAsync())
            .Select(x => Up(string.IsNullOrWhiteSpace(x.VIN) ? x.CarId : x.VIN)).ToList();
        var soldCars = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && (soldKeys.Contains(c.VIN.ToUpper()) || (c.CarId != null && soldKeys.Contains(c.CarId.ToUpper())))).ToListAsync();
        var delivered = soldKeys.Select(k => soldCars.FirstOrDefault(c => Up(c.VIN) == k || Up(c.CarId) == k)).OfType<CarVinMaster>()
            .Concat(lines.Select(l => l.Car)).GroupBy(c => GroupKey(c.ModelCode, ActualSpec(c), c.ColorCode)).ToDictionary(g => g.Key, g => (decimal)g.Count());
        var cancelled = (await (from d in db.DlrContractCancelDtls
                                join h in db.DlrContractCancels on d.ContractCNo equals h.ContractCNo
                                where d.OrgId == orgId && h.OrgId == orgId && h.ContractCancelStatus == "A" && d.DlrContractNo.ToUpper() == contractNo
                                select new { d.ModelCode, d.SpecCode, d.ColorCode, d.Qty }).ToListAsync())
            .GroupBy(d => GroupKey(d.ModelCode, d.SpecCode, d.ColorCode)).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty ?? 0));

        var done = true;
        foreach (var g in contractLines.GroupBy(d => GroupKey(d.ModelCode, d.SpecCode, d.ColorCode)))
        {
            var (qty, sold, cancel) = (g.Sum(x => (decimal)x.Qty), delivered.GetValueOrDefault(g.Key), cancelled.GetValueOrDefault(g.Key));
            if (sold > qty) throw new DealStop(Pre + "InvalidSumSpecFromRetail", $"Số xe giao ({sold:0}) vượt số lượng ({qty:0}) của dòng {g.Key} trong hợp đồng {contractNo}.");
            if (sold > qty - cancel) throw new DealStop("ErrHTC.Dlr_ContractDetail_Save_ExistDealNotAllowUpdate", $"Số xe giao ({sold:0}) vượt số lượng còn lại sau hủy ({qty - cancel:0}) của dòng {g.Key} trong hợp đồng {contractNo}.");
            if (sold < qty - cancel) done = false;
        }
        return done;
    }

    private static string ActualSpec(CarVinMaster c) => FirstNonEmpty(c.ActualSpec, c.SpecCode);
    private static string GroupKey(string? model, string? spec, string? color) => $"{Up(model)}/{Up(spec)}/{Up(color)}";
    private static string FirstNonEmpty(params string?[] values) => values.Select(Up).FirstOrDefault(v => v != "") ?? "";
    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}
