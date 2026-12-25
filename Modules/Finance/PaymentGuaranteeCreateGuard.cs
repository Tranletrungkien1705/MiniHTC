using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

public sealed record GuaranteeCreateError(string Code, string Message);

/// <summary>Một dòng xe xin bảo lãnh; <paramref name="CarId"/> nhận mã xe hoặc số VIN.</summary>
public sealed record GuaranteeCreateCar(string CarId, decimal GrtValue, int? DeferredDays);

/// <summary>
/// Kiểm trước khi tạo bảo lãnh, port `PaymentGuaranteeCreate_New20230306` (2010.HTC TCFIntergration/BizHTC.TCFIntergration.cs:97-1230).
/// Nguồn ghi rồi kiểm lại trong giao dịch; ở đây kiểm trước khi ghi nên cộng thẳng giá trị xin bảo lãnh vào vế trái.
/// Tiền, bảo lãnh, ngân hàng lấy ở bộ bảng Fin_*; xe, đơn hàng, đề nghị giấy tờ lấy ở bảng chung của app theo tổ chức;
/// hợp đồng DMS40 có ở cả hai bộ bảng, trùng số thì lấy bản Fin_*.
/// </summary>
public static class PaymentGuaranteeCreateGuard
{
    private const string Fn = "ErrHTC.PaymentGuaranteeCreate_";
    private const string BankDealerFn = "ErrHTC.Mst_BankDealer_CheckDB_";

    private sealed record Car(string Id, string Vin, string? DealerCode, string? FlagActive, string? PaymentStatus, decimal? Price,
        string? SoCode, string? Model, string? Spec, string? Color, string? FlagDms40, string? FlagisHTC)
    {
        /// <summary>Xe chưa có VIN thì dùng mã xe, để câu lọc không khớp nhầm dòng có VIN trống.</summary>
        public string VinOrId => Vin == "" ? Id : Vin;
    }

    private sealed record Contract(string CarKey, string No, string Status, string DetailStatus, string BankCodeMD, string DcpType);

    /// <summary>Không lỗi thì trả đơn giá thực tế của từng xe theo đúng mã đã gửi lên.</summary>
    public static async Task<(GuaranteeCreateError? Error, Dictionary<string, decimal> Prices)> CheckAsync(
        AppDbContext db, DbConnection conn, Guid orgId, string dealerCode, string bankCode, string guaranteeType,
        IReadOnlyList<GuaranteeCreateCar> lines)
    {
        var prices = new Dictionary<string, decimal>();
        (GuaranteeCreateError?, Dictionary<string, decimal>) Fail(string code, string message) => (new(code, message), prices);

        if (await CheckBankDealerAsync(conn, dealerCode, bankCode) is { } bankError) return (bankError, prices);

        var ids = lines.Select(l => Key(l.CarId)).Distinct().ToList();
        var masters = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && ((c.CarId != null && ids.Contains(c.CarId.ToUpper())) || ids.Contains(c.VIN.ToUpper())))
            .OrderBy(c => c.Id)
            .Select(c => new
            {
                c.CarId, c.VIN, c.DealerCode, c.FlagActive, c.PaymentStatus, c.UnitPriceActual, c.SOCode,
                c.ModelCode, c.RootSpec, c.SpecCode, c.ColorCode, c.FlagDealerContractDMS40, c.FlagisHTC
            }).ToListAsync();

        var cars = new List<(Car Car, GuaranteeCreateCar Line)>();
        foreach (var line in lines)
        {
            var id = Key(line.CarId);
            var m = masters.FirstOrDefault(c => Key(c.CarId) == id) ?? masters.FirstOrDefault(c => Key(c.VIN) == id);
            if (m is null) return Fail("ErrHTC.CommonAppData_CarCarIdNotFound", $"Không tìm thấy xe '{id}'.");

            var car = new Car(Key(m.CarId) == "" ? Key(m.VIN) : Key(m.CarId), Key(m.VIN), m.DealerCode, m.FlagActive, m.PaymentStatus,
                m.UnitPriceActual, m.SOCode, m.ModelCode, Key(m.RootSpec) == "" ? m.SpecCode : m.RootSpec, m.ColorCode,
                m.FlagDealerContractDMS40, m.FlagisHTC);
            if (cars.Any(x => x.Car.Id == car.Id)) return Fail(Fn + "DuplicateKeyDetail", $"Xe '{car.Id}' bị trùng trong cùng bảo lãnh.");
            // Cột trạng thái để trống ở xe nhập trên app nghĩa là giá trị ban đầu của nguồn ("1", "P").
            if (Or(car.FlagActive, "1") != "1") return Fail("ErrHTC.CommonAppData_CarInvalidFlagActive", $"Xe '{car.Id}' đã ngừng hoạt động.");
            if (Or(car.PaymentStatus, "P") != "P")
                return Fail("ErrHTC.CommonAppData_CarInvalidPaymentStatus", $"Trạng thái thanh toán của xe '{car.Id}' là '{car.PaymentStatus}', phải là 'P'.");
            if (Key(car.DealerCode) != Key(dealerCode))
                return Fail("ErrHTC.CommonAppData_CarDealerAccessDeny", $"Xe '{car.Id}' không thuộc đại lý '{dealerCode}'.");
            if (car.Price is not { } price) return Fail(Fn + "OverUnitPriceActual", $"Xe '{car.Id}' chưa có đơn giá thực tế.");
            if (line.GrtValue > price)
                return Fail(Fn + "OverUnitPriceActual", $"Giá trị bảo lãnh ({line.GrtValue:n0}) của xe '{car.Id}' vượt quá giá thực tế ({price:n0}).");
            if (line.DeferredDays < 0 || (line.DeferredDays is null && guaranteeType != "BL"))
                return Fail(Fn + "InvalidNumberOfDaysDeferredPayment", $"Số ngày trả chậm LC của xe '{car.Id}' phải được nhập và không âm.");
            cars.Add((car, line));
            prices[line.CarId] = price;
        }

        if (await CheckDocReqAsync(db, orgId, cars.Select(x => x.Car).ToList()) is { } docError) return (docError, prices);
        foreach (var (car, line) in cars)
            if (await CheckMoneyAsync(conn, car, line.GrtValue) is { } moneyError) return (moneyError, prices);
        if (await CheckPaymentTermAsync(db, orgId, cars.Select(x => x.Car).ToList()) is { } termError) return (termError, prices);
        if (await CheckContractAsync(db, conn, orgId, bankCode, guaranteeType, cars.Select(x => x.Car).ToList()) is { } ctrError) return (ctrError, prices);
        if (cars.Select(x => Key(x.Car.FlagisHTC)).Where(f => f != "").Distinct().Count() > 1)
            return Fail(Fn + "LegalInvalid", "Danh sách xe không cùng pháp nhân.");
        return (null, prices);
    }

    private static async Task<GuaranteeCreateError?> CheckBankDealerAsync(DbConnection conn, string dealerCode, string bankCode)
    {
        var row = await FinanceModuleEndpoints.QuerySingleAsync(conn,
            "SELECT FlagActive, FlagBankGrt FROM Fin_Mst_BankDealer WHERE UPPER(DealerCode) = @dl AND UPPER(BankCode) = @bk LIMIT 1",
            ("@dl", Key(dealerCode)), ("@bk", Key(bankCode)));
        if (row is null) return new(BankDealerFn + "BankDealerNotFound", $"Chưa thiết lập ngân hàng '{bankCode}' cho đại lý '{dealerCode}'.");
        if (S(row, "FlagActive") != "1")
            return new(BankDealerFn + "FlagActiveNotMatch", $"Thiết lập ngân hàng '{bankCode}' cho đại lý '{dealerCode}' đang ngừng hoạt động.");
        return S(row, "FlagBankGrt") == "1" ? null
            : new(BankDealerFn + "FlagBankGrtNotMatch", $"Ngân hàng '{bankCode}' chưa được cấp quyền bảo lãnh cho đại lý '{dealerCode}'.");
    }

    /// <summary>Xe đã có VIN và đã nằm trong đề nghị giấy tờ còn hiệu lực thì không được tạo bảo lãnh (:488-545).</summary>
    private static async Task<GuaranteeCreateError?> CheckDocReqAsync(AppDbContext db, Guid orgId, List<Car> cars)
    {
        var holding = new List<string> { "P", "A1", "A2", "F" };
        cars = cars.Where(c => c.Vin != "").ToList();
        var vins = cars.Select(c => c.Vin).ToList();
        var keys = Keys(cars);
        // Đề nghị TCG nằm ở bảng riêng trong nguồn (Car_DocReqTCGList) nên không tính.
        var held = await (from d in db.DocReqCars
                          join h in db.DocReqs on d.DocReqId equals h.Id
                          where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG" && vins.Contains(d.Vin.ToUpper())
                              && holding.Contains(h.Status) && holding.Contains(d.DRDtlStatus)
                          select new { d.Vin, d.CarId, No = h.DocReqNo }).ToListAsync();
        // Bộ bảng đề nghị giấy tờ thứ hai của app chỉ có một cột chứa VIN hoặc mã xe.
        var held2 = await (from d in db.CarDocRequestCars
                           join h in db.CarDocRequests on d.RequestId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId && h.TypeCRR != "DEALERTCG" && keys.Contains(d.CarId.ToUpper())
                               && holding.Contains(h.Status) && holding.Contains(d.DRDtlStatus ?? h.Status)
                           select new { d.CarId, No = h.RequestNo }).ToListAsync();
        foreach (var car in cars)
        {
            var no = held.FirstOrDefault(d => Key(d.Vin) == car.Vin && (Key(d.CarId) == "" || Key(d.CarId) == car.Id || Key(d.CarId) == car.Vin))?.No
                ?? held2.FirstOrDefault(d => Matches(car, d.CarId))?.No;
            if (no is not null)
                return new(Fn + "ExistCarDocReqFromDealer", $"Xe '{car.Id}' đã có đề nghị giấy tờ '{no}', không được tạo bảo lãnh.");
        }
        return null;
    }

    /// <summary>
    /// Xe không thuộc bảo lãnh khác, và mọi thanh toán còn hiệu lực + giá trị bảo lãnh không vượt đơn giá (:640-725).
    /// Luật cộng cọc của `myPmt_Guarantee_CheckTotalValue` chỉ là phần con của hai điều kiện này nên không kiểm riêng.
    /// </summary>
    private static async Task<GuaranteeCreateError?> CheckMoneyAsync(DbConnection conn, Car car, decimal grtValue)
    {
        var other = await FinanceModuleEndpoints.QuerySingleAsync(conn, @"
            SELECT GuaranteeNo FROM Fin_Pmt_GuaranteeDetail
            WHERE (UPPER(CarID) IN (@c, @v) OR UPPER(VIN) = @v) AND GrtDetailStatus IN ('P','A','A1','A2','F') LIMIT 1",
            ("@c", car.Id), ("@v", car.VinOrId));
        if (other is not null)
            return new(Fn + "CarIdBelongToAnotherGuarantee", $"Mã xe '{car.Id}' đang thuộc bảo lãnh '{S(other, "GuaranteeNo")}'.");

        var paidRow = await FinanceModuleEndpoints.QuerySingleAsync(conn, @"
            SELECT COALESCE(SUM(d.Amount), 0) AS Total FROM Fin_Pmt_PaymentDetail d
            INNER JOIN Fin_Pmt_Payment p ON p.PaymentNo = d.PaymentNo
            WHERE (UPPER(d.CarId) IN (@c, @v) OR UPPER(d.VIN) = @v) AND p.PaymentStatus IN ('P','A','A1','A2','F')",
            ("@c", car.Id), ("@v", car.VinOrId));
        var paid = paidRow is null ? 0m : FinanceModuleEndpoints.D(paidRow, "Total");
        var over = paid + grtValue - car.Price!.Value;
        return over > 0.001m
            ? new(Fn + "OverDuty", $"Xe '{car.Id}': đã thanh toán {paid:n0} + bảo lãnh {grtValue:n0} vượt giá thực tế {car.Price:n0} là {over:n0}.")
            : null;
    }

    /// <summary>Các xe phải cùng một điều khoản thanh toán, tra theo ngày duyệt dòng đơn hàng (:727-776).</summary>
    private static async Task<GuaranteeCreateError?> CheckPaymentTermAsync(AppDbContext db, Guid orgId, List<Car> cars)
    {
        var keys = Keys(cars);
        var soCodes = cars.Select(c => Key(c.SoCode)).Where(x => x != "").Distinct().ToList();
        var soLines = await (from l in db.SalesOrderLines
                             join o in db.SalesOrders on l.SalesOrderId equals o.Id
                             where l.OrgId == orgId && o.OrgId == orgId
                                 && ((l.CarId != null && keys.Contains(l.CarId.ToUpper())) || soCodes.Contains(o.SoCode.ToUpper()))
                             select new { l.CarId, o.SoCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate }).ToListAsync();
        var terms = await db.PaymentTerms.AsNoTracking().Where(t => t.OrgId == orgId && t.FlagActive == "1").ToListAsync();
        // App khai điều khoản theo model, nên lọc thêm model như lúc lập hợp đồng đại lý.
        var termModels = await db.PaymentTermDetails.AsNoTracking().Where(d => d.OrgId == orgId)
            .Select(d => new { d.PMTermNo, d.ModelCode }).ToListAsync();

        var found = new HashSet<string>();
        foreach (var car in cars)
        {
            var own = soLines.Where(l => Matches(car, l.CarId)).ToList();
            if (own.Count == 0)
                own = soLines.Where(l => Key(l.CarId) == "" && Key(l.SoCode) == Key(car.SoCode) && Key(l.ModelCode) == Key(car.Model)
                    && Key(l.SpecCode) == Key(car.Spec) && Key(l.ColorCode) == Key(car.Color)).ToList();
            var mine = own.SelectMany(l => terms.Where(t => t.EffectiveDateFrom <= l.ApprovedDate && t.EffectiveDateTo >= l.ApprovedDate))
                .Where(t =>
                {
                    var models = termModels.Where(d => Key(d.PMTermNo) == Key(t.PMTermNo)).Select(d => Key(d.ModelCode)).Append(Key(t.ModelCode))
                        .Where(x => x != "").ToList();
                    return models.Count == 0 || models.Contains(Key(car.Model));
                })
                .Select(t => Key(t.PMTermNo)).ToList();
            // Xe không tra ra điều khoản vẫn là một giá trị (NULL) trong câu distinct của nguồn.
            if (mine.Count == 0) found.Add(""); else found.UnionWith(mine);
        }
        return found.Count > 1
            ? new(Fn + "GuaranteeDetailDuplicatePMTerm", "Danh sách xe không cùng Chính sách gia hạn thời gian BL (điều khoản thanh toán).")
            : null;
    }

    /// <summary>Hợp đồng đã ký/duyệt, ngân hàng giám sát, biên bản hủy ngân hàng, loại bảo lãnh (:795-1185).</summary>
    private static async Task<GuaranteeCreateError?> CheckContractAsync(
        AppDbContext db, DbConnection conn, Guid orgId, string bankCode, string guaranteeType, List<Car> cars)
    {
        var keys = Keys(cars);
        var contracts = new List<Contract>();
        foreach (var car in cars)
            contracts.AddRange((await FinanceModuleEndpoints.QueryRowsAsync(conn, @"
                SELECT c.DlrCtrNo, c.DlrCtrStatus, c.BankCodeMD, c.DCPType, d.DlrCtrStatusDtl
                FROM Fin_DMS40_CT_DealerContractDetail d
                INNER JOIN Fin_DMS40_CT_DealerContract c ON c.DlrCtrNo = d.DlrCtrNo
                WHERE UPPER(d.CarID) IN (@c, @v)", new List<(string, object?)> { ("@c", car.Id), ("@v", car.VinOrId) }))
                .Select(r => new Contract(car.Id, Key(S(r, "DlrCtrNo")), Key(S(r, "DlrCtrStatus")), Key(S(r, "DlrCtrStatusDtl")),
                    Key(S(r, "BankCodeMD")), Key(S(r, "DCPType")))));
        var finNos = contracts.Select(c => c.No).ToHashSet();
        contracts.AddRange((await (from d in db.DmsDealerContractDtls
                                   join c in db.DmsDealerContracts on d.DlrCtrNo equals c.DlrCtrNo
                                   where d.OrgId == orgId && c.OrgId == orgId && keys.Contains(d.CarId.ToUpper())
                                   select new { d.CarId, c.DlrCtrNo, c.DlrCtrStatus, d.DlrCtrStatusDtl, c.BankCodeMD, c.DCPType }).ToListAsync())
            .Where(c => !finNos.Contains(Key(c.DlrCtrNo)))
            .Select(c => new Contract(Key(c.CarId), Key(c.DlrCtrNo), Key(c.DlrCtrStatus), Key(c.DlrCtrStatusDtl), Key(c.BankCodeMD), Key(c.DCPType))));
        var normals = await (from d in db.DealerContractDetails
                             from c in db.DealerContracts
                             where d.OrgId == orgId && c.OrgId == orgId && keys.Contains(d.CarId.ToUpper())
                                 && (c.Id == d.DealerContractId || c.DealerContractNo == d.DealerContractNo)
                             select new { d.CarId, c.DealerContractNo, c.Status }).ToListAsync();

        var hasNormalCar = false;
        foreach (var car in cars)
        {
            var dms = contracts.Where(c => Matches(car, c.CarKey) && c.DetailStatus is not ("R" or "C"))
                .OrderByDescending(c => c.No, StringComparer.Ordinal).FirstOrDefault();
            var normal = normals.Where(c => Matches(car, c.CarId)).OrderByDescending(c => Key(c.DealerContractNo), StringComparer.Ordinal).FirstOrDefault();
            if (dms is null && normal is null) return new(Fn + "DlrCtrNoInvalid", $"Xe '{car.Id}' chưa có phụ lục hợp đồng.");

            var isDms = dms is not null || Key(car.FlagDms40) == "1";
            var (no, status) = dms is null ? (Key(normal!.DealerContractNo), Key(normal.Status)) : (dms.No, dms.Status);
            if (status != (isDms ? "S" : "A"))
                return new(Fn + "DlrCtrStatusInvalid", $"Hợp đồng '{no}' của xe '{car.Id}' đang ở trạng thái '{status}', "
                    + (isDms ? "hợp đồng điện tử phải đã ký ('S')." : "hợp đồng thường phải đã duyệt ('A')."));
            hasNormalCar |= !isDms;
        }

        var signed = contracts.Where(c => c.Status == "S").DistinctBy(c => c.No).ToList();
        if (signed.FirstOrDefault(c => c.BankCodeMD == "") is { } noBank)
            return new(Fn + "DlrCtrNoOrBankCodeMDInvalid", $"Hợp đồng '{noBank.No}' chưa có ngân hàng giám sát (BankCodeMD).");

        var signedNos = signed.Select(c => c.No).ToList();
        var cancels = (await db.DmsCancelBankMDs.AsNoTracking()
                .Where(x => x.OrgId == orgId && x.FlagIsDelete != "1" && signedNos.Contains(x.DlrCtrNo.ToUpper()))
                .Select(x => new { x.DlrCtrNo, x.CancelBankMDNo, x.CancelBankMDStatus }).ToListAsync())
            .Select(x => (Ctr: Key(x.DlrCtrNo), No: Key(x.CancelBankMDNo), Status: Key(x.CancelBankMDStatus))).ToList();
        foreach (var no in signedNos)
        {
            cancels.AddRange((await FinanceModuleEndpoints.QueryRowsAsync(conn,
                "SELECT CancelBankMDNo, CancelBankMDStatus FROM Fin_DMS40_DlrCtr_CancelBankMD WHERE UPPER(DlrCtrNo) = @no",
                new List<(string, object?)> { ("@no", no) }))
                .Select(r => (no, Key(S(r, "CancelBankMDNo")), Key(S(r, "CancelBankMDStatus")))));
            // Chưa có biên bản hủy, hoặc biên bản cuối cùng đã đóng (R, C, F).
            var last = cancels.Where(x => x.Ctr == no).OrderByDescending(x => x.No, StringComparer.Ordinal).FirstOrDefault();
            if (last.No is not null && last.Status is not ("R" or "C" or "F"))
                return new(Fn + "CancelBankMDStatusInvalid",
                    $"Hợp đồng '{no}' có biên bản hủy ngân hàng '{last.No}' đang xử lý (trạng thái '{last.Status}').");
        }

        if (signed.FirstOrDefault(c => c.BankCodeMD != Key(bankCode)) is { } otherBank)
            return new(Fn + "BankCodeInvalid", $"Ngân hàng bảo lãnh '{bankCode}' khác ngân hàng '{otherBank.BankCodeMD}' trong hợp đồng '{otherBank.No}'.");
        if (signed.FirstOrDefault(c => !MatchesDcpType(guaranteeType, c.DcpType)) is { } otherType)
            return new(Fn + "GuaranteeTypeNotMatchDCPType",
                $"Loại bảo lãnh '{guaranteeType}' khác phương thức thanh toán '{otherType.DcpType}' trong hợp đồng '{otherType.No}'.");
        return hasNormalCar && guaranteeType != "BL"
            ? new(Fn + "GuaranteeTypeInvalid", "Xe thuộc hợp đồng thường chỉ được chọn loại bảo lãnh BL.")
            : null;
    }

    /// <summary>Hai ký tự đầu HOẶC cuối của loại bảo lãnh trùng hai ký tự cuối của phương thức; phương thức trống thì bỏ qua như NULL trong SQL.</summary>
    public static bool MatchesDcpType(string guaranteeType, string dcpType)
    {
        if (dcpType == "") return true;
        var tail = dcpType.Length <= 2 ? dcpType : dcpType[^2..];
        return guaranteeType.StartsWith(tail, StringComparison.OrdinalIgnoreCase) || guaranteeType.EndsWith(tail, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Keys(List<Car> cars) => cars.SelectMany(c => new[] { c.Id, c.VinOrId }).Distinct().ToList();
    private static bool Matches(Car car, string? key) => Key(key) is { Length: > 0 } k && (k == car.Id || k == car.Vin);
    private static string Key(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private static string Or(string? value, string fallback) => Key(value) is { Length: > 0 } k ? k : fallback;
    private static string S(Dictionary<string, object?> row, string key) => FinanceModuleEndpoints.S(row, key);
}
