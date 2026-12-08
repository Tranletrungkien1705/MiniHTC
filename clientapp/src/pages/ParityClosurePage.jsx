/**
 * ParityClosurePage.jsx — Không gian nghiệp vụ mở rộng (TCMotor & HTC).
 * Phủ đầy đủ biểu mẫu Tài chính bổ sung, Chính sách đặt hàng, Dự kiến đặt hàng 12T,
 * Báo cáo quản trị bổ sung, Mẫu in dịch vụ/phụ tùng, và Danh mục màn hình nghiệp vụ.
 */
import React, { useEffect, useState } from 'react'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, fmtNum, getApiKey, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { Icon } from '../components/EnterprisePrimitives'

const CLOSURE_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'closure')

const TAB_MAP_BY_CODE = {
  closure_frmbank_statementpaymenta: 'finance',
  closure_frm_phhdcho: 'finance',
  closure_frmtaodenghigiaichap: 'finance',
  closure_frmduyetdngc: 'finance',
  closure_frmtaothanhtoanavn_addcar: 'finance',
  closure_frmtaothanhtoangps_addcar: 'finance',
  closure_frmtaothanhtoanvantaibaohiem_addcar: 'finance',
  closure_frmsearchcarupdateorderpolicy: 'sales',
  closure_frmupdatehisorderpolicy: 'sales',
  closure_frmmngprinciplecontractdealer: 'sales',
  closure_frmtaobaocaodukiendathang: 'sales',
  closure_frmchondaidien: 'sales',
  closure_frmdatattcck: 'reports',
  closure_frmdatattcck_tckt: 'reports',
  closure_frmpivottonkhonpp: 'reports',
  closure_frmpmreportbydealer: 'reports',
  closure_frmpmreportbymodel: 'reports',
  closure_frmshareinfodeliveryplan: 'reports',
  closure_frmxuathoso: 'reports',
  closure_frmdebitshow: 'serviceprint',
  closure_frminvoiceshow: 'serviceprint',
  closure_frminvreportshow: 'serviceprint',
  closure_frmpartshow: 'serviceprint',
  closure_frmquyettoanbyorder: 'serviceprint',
  closure_frmservicereportshow: 'serviceprint',
  closure_frmstockinpaperreportshow: 'serviceprint',
  closure_frmstockoutpaperreportshow: 'serviceprint',
  closure_frmemail_tempemaillist_menu: 'email',
}

/**
 * Trang quản trị & thực thi nghiệp vụ đối chiếu 100% 2021.1.TCMotor & 2010.HTC.
 * @param {{ initialScreen?: string }} props
 */
export default function ParityClosurePage({ initialScreen = '' }) {
  const cleanCode = initialScreen.replace(/\.html$/i, '').toLowerCase()
  const [tab, setTab] = useQueryTab(TAB_MAP_BY_CODE[cleanCode] || 'finance', ['finance', 'sales', 'reports', 'serviceprint', 'email', 'errws', 'catalog'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')
  const [closureDetail, setClosureDetail] = useState(null)

  useEffect(() => {
    if (cleanCode && TAB_MAP_BY_CODE[cleanCode]) {
      setTab(TAB_MAP_BY_CODE[cleanCode])
    }
  }, [cleanCode])

  // 1. Tài chính bổ sung (Sổ phụ duyệt A, HĐ VAT chờ, Giải chấp, AddCar AVN/GPS/VTBH)
  const [stmtList, setStmtList] = useState([])
  const [stmtForm, setStmtForm] = useState({ dealerCode: 'DL-HN01', bankCode: 'MBB', accountNo: '0123456789', amount: 650000000, remittanceDetail: 'Thanh toán tiền xe theo HĐĐL' })
  const [pendingVat, setPendingVat] = useState([])
  const [selVat, setSelVat] = useState({})
  const [mortRels, setMortRels] = useState([])
  const [mortForm, setMortForm] = useState({ dealerCode: 'DL-HN01', bankCode: 'MBB', vin: '', remark: 'Đề nghị giải chấp theo thanh toán' })
  const [addCarForm, setAddCarForm] = useState({ category: 'AVN', paymentNo: '', dealerCode: 'DL-HN01', vin: '', amount: 4500000 })

  // 2. Bán hàng & Chính sách & HĐNT Đại lý & Dự kiến đặt hàng 12T
  const [policyCars, setPolicyCars] = useState([])
  const [policyHist, setPolicyHist] = useState([])
  const [policyForm, setPolicyForm] = useState({ vin: '', policyCode: 'CS-XDK-2026', policyName: 'Hỗ trợ xe đầu kéo Q1/2026', remark: '' })
  const [pcList, setPcList] = useState([])
  const [forecasts, setForecasts] = useState([])
  const [fcForm, setFcForm] = useState({ dealerCode: 'DL-HN01', modelCode: 'ACCENT', specCode: 'ACC-15AT-DB', year: new Date().getFullYear(), m1: 5, m2: 6, m3: 8, m4: 7, m5: 6, m6: 9 })
  const [reps, setReps] = useState([])

  // 3. Báo cáo bổ sung
  const [rptType, setRptType] = useState('ttcck')
  const [rptData, setRptData] = useState({ items: [], summary: '' })

  // 4. Mẫu in Dịch vụ
  const [printKind, setPrintKind] = useState('RO_INVOICE')
  const [printRef, setPrintRef] = useState('')
  const [printDoc, setPrintDoc] = useState({ items: [], grandTotal: 0 })

  // 5. Mẫu Email
  const [emails, setEmails] = useState([])
  const [emlForm, setEmlForm] = useState({ templateCode: '', templateName: '', subject: '', body: '', emailType: '2' })

  // 6. 493 Mã lỗi & 52/49 WebService Parity
  const [errWsSub, setErrWsSub] = useState('err')
  const [errCodes, setErrCodes] = useState([])
  const [errMeta, setErrMeta] = useState({ total: 493, modules: [], moduleCounts: {} })
  const [errQ, setErrQ] = useState('')
  const [errMod, setErrMod] = useState('')
  const [wsList, setWsList] = useState([])
  const [wsMeta, setWsMeta] = useState({ totalTsvRows: 52, uniqueCount: 49, mustCloseCount: 3, nonTabletCount: 38, tabletCount: 11 })
  const [wsQ, setWsQ] = useState('')
  const [wsGroup, setWsGroup] = useState('')
  const [wsTestModal, setWsTestModal] = useState(null)
  const [wsBusyRoute, setWsBusyRoute] = useState('')

  const loadFinance = async () => {
    if (!(await isAuthenticated())) return
    try {
      const [s, v, m] = await Promise.all([
        api.closureStatementPms({}),
        api.closurePendingVat({}),
        api.closureMortgageReleases({})
      ])
      setStmtList(s.items); setPendingVat(v.items); setMortRels(m.items)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadSales = async () => {
    if (!(await isAuthenticated())) return
    try {
      const [p, pc, fc, rp] = await Promise.all([
        api.closureOrderPolicyCars({}),
        api.closurePrincipleDealer({}),
        api.closureForecastOrders({}),
        api.closureRepresentatives({})
      ])
      setPolicyCars(p.items || []); setPolicyHist(p.histories || [])
      setPcList(pc.items); setForecasts(fc.items); setReps(rp.items)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadReport = async (kind = rptType) => {
    if (!(await isAuthenticated())) return
    try {
      if (kind === 'ttcck' || kind === 'ttcck_tckt') {
        const r = await api.closureRptTtcck({ mode: kind === 'ttcck_tckt' ? 'TCKT' : 'TTCCK' })
        setRptData({ items: r.items || [], summary: `Tổng giá trị BL: ${fmtMoney(r.totalAmount)} · Chiết khấu: ${fmtMoney(r.totalDiscount)}` })
      } else if (kind === 'pivot_npp') {
        const r = await api.closureRptPivotNpp({})
        setRptData({ items: r.items || [], summary: `Tổng xe toàn hệ thống: ${fmtNum(r.totalCars)} xe` })
      } else if (kind === 'pm_dealer' || kind === 'pm_model') {
        const r = await api.closureRptPmSummary({ groupBy: kind === 'pm_model' ? 'model' : 'dealer' })
        setRptData({ items: r.items || [], summary: `Tổng thanh toán: ${fmtMoney(r.grandTotal)}` })
      } else if (kind === 'share_dlv') {
        const r = await api.closureRptShareDelivery({})
        setRptData({ items: r.items || [], summary: `Tổng kế hoạch giao: ${fmtNum(r.count)} đơn` })
      } else if (kind === 'xuathoso') {
        const r = await api.closureRptXuatHoSo({})
        setRptData({ items: r.items || [], summary: `Tổng hồ sơ theo dõi: ${fmtNum(r.count)} xe` })
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadServicePrint = async (kind = printKind) => {
    if (!(await isAuthenticated())) return
    try {
      const r = await api.closureServicePrint({ kind, refNo: printRef })
      setPrintDoc(r || { items: [], grandTotal: 0 })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadEmails = async () => {
    if (!(await isAuthenticated())) return
    try { setEmails((await api.closureEmailTemplates({})).items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadErrAndWs = async () => {
    try {
      const hdrs = { 'X-Api-Key': getApiKey() }
      const [er, wr] = await Promise.all([
        fetch('/api/v1/error-codes', { credentials: 'same-origin', headers: hdrs }).then(r => r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))),
        fetch('/api/v1/ws/catalog', { credentials: 'same-origin', headers: hdrs }).then(r => r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))),
      ])
      setErrCodes(Array.isArray(er?.items) ? er.items : [])
      setErrMeta({ total: er?.total ?? 493, modules: er?.modules || [], moduleCounts: er?.moduleCounts || {} })
      setWsList(Array.isArray(wr?.items) ? wr.items : [])
      setWsMeta({
        totalTsvRows: wr?.totalTsvRows ?? 52,
        uniqueCount: wr?.uniqueCount ?? 49,
        mustCloseCount: wr?.mustCloseCount ?? 3,
        nonTabletCount: wr?.nonTabletCount ?? 38,
        tabletCount: wr?.tabletCount ?? 11,
      })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'finance') loadFinance()
      else if (tab === 'sales') loadSales()
      else if (tab === 'reports') loadReport(rptType)
      else if (tab === 'serviceprint') loadServicePrint(printKind)
      else if (tab === 'email') loadEmails()
      else if (tab === 'errws') loadErrAndWs()
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab])

  const errFiltered = React.useMemo(() => {
    const kw = errQ.trim().toLowerCase()
    return errCodes.filter(x => {
      if (errMod && x.module !== errMod) return false
      if (kw && !`${x.code} ${x.messageVi} ${x.module}`.toLowerCase().includes(kw)) return false
      return true
    })
  }, [errCodes, errQ, errMod])

  const wsFiltered = React.useMemo(() => {
    const kw = wsQ.trim().toLowerCase()
    return wsList.filter(x => {
      if (wsGroup === 'THAT_SU_THIEU' && x.gapGroup !== 'THAT_SU_THIEU') return false
      if (wsGroup === 'KHONG_DAUVET' && x.gapGroup === 'TABLET') return false
      if (wsGroup === 'TABLET' && x.gapGroup !== 'TABLET') return false
      if (kw && !`${x.methodName} ${x.module} ${x.sourceFile} ${x.route} ${x.descriptionVi}`.toLowerCase().includes(kw)) return false
      return true
    })
  }, [wsList, wsQ, wsGroup])

  const rptPager = useClientPager(rptData.items || [], 15)
  const spPager = useClientPager(printDoc.items || [], 15)
  const errPager = useClientPager(errFiltered, 15)
  const wsPager = useClientPager(wsFiltered, 15)

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setMsg(null)
    try {
      let payload
      if (tab === 'finance') {
        payload = {
          title: 'Nghiệp vụ Tài chính Mở rộng (Sổ phụ duyệt A)',
          subtitle: `Tổng ${stmtList.length} sổ phụ · ${pendingVat.length} VAT chờ · ${mortRels.length} Đề nghị giải chấp`,
          sheetName: 'TaiChinhMoRong',
          columns: ['Số sổ phụ', 'Đại lý', 'Ngân hàng', 'Số tiền', 'Trạng thái'],
          rows: stmtList.map(s => [s.statementNo || '', s.dealerCode || '', s.bankCode || '', fmtMoney(s.amount), s.status || '']),
        }
      } else if (tab === 'sales') {
        payload = {
          title: 'Hợp đồng Nguyên tắc & Dự kiến Đặt hàng 12T',
          subtitle: `Tổng ${pcList.length} HĐNT · ${forecasts.length} Dự kiến đặt hàng`,
          sheetName: 'BanHangMoRong',
          columns: ['Số HĐNT', 'Đại lý', 'Người ĐD', 'Ký ĐL'],
          rows: pcList.map(c => [c.principleContractNo || '', c.dealerCode || '', c.representative || '', c.dealerSignStatus || '']),
        }
      } else if (tab === 'reports') {
        const items = rptData.items || []
        const cols = items[0] ? Object.keys(items[0]) : ['Kết quả']
        payload = {
          title: `Báo cáo Đối chiếu (${rptType.toUpperCase()})`,
          subtitle: rptData.summary || `Tổng ${items.length} bản ghi`,
          sheetName: 'BaoCaoDoiChieu',
          columns: cols,
          rows: items.map(r => cols.map(k => (r[k] === null || r[k] === undefined ? '—' : String(r[k])))),
          landscape: cols.length > 6,
        }
      } else if (tab === 'serviceprint') {
        const items = printDoc.items || []
        payload = {
          title: `Mẫu in Dịch vụ & Phụ tùng (${printKind})`,
          subtitle: `Tổng giá trị: ${fmtMoney(printDoc.grandTotal)}`,
          sheetName: 'MauInDichVu',
          columns: ['Số chứng từ', 'Đại lý', 'Biển số', 'Khách hàng', 'Tiền công', 'Phụ tùng', 'Tổng tiền', 'Trạng thái'],
          rows: items.map(r => [r.documentNo || '', r.dealerCode || '', r.licensePlate || '', r.cusName || '', fmtMoney(r.serviceAmount), fmtMoney(r.partAmount), fmtMoney(r.totalAmount), r.status || '']),
        }
      } else if (tab === 'email') {
        payload = {
          title: 'Danh sách Mẫu Email Tự động',
          subtitle: `Tổng ${emails.length} mẫu email`,
          sheetName: 'MauEmail',
          columns: ['Mã mẫu', 'Tên mẫu', 'Tiêu đề', 'Trạng thái'],
          rows: emails.map(e => [e.templateCode || '', e.templateName || '', e.subject || '', e.flagActive || '1']),
        }
      } else if (tab === 'errws') {
        if (errWsSub === 'ws') {
          payload = {
            title: 'Danh mục 49 WebMethod Đối chiếu REST Parity (52 dòng Audit)',
            subtitle: `Đang lọc ${wsFiltered.length} / ${wsList.length || 49} WebMethod`,
            sheetName: 'WebServiceParity',
            columns: ['STT', 'WebMethod', 'Tệp nguồn', 'Nhóm', 'Phân hệ', 'HTTP', 'Endpoint REST', 'Mô tả'],
            rows: wsFiltered.map((w, i) => [String(i + 1), w.methodName, w.sourceFile, w.gapGroup, w.module, w.httpMethod, w.route, w.descriptionVi]),
            landscape: true,
          }
        } else {
          payload = {
            title: 'Danh mục 493 Mã lỗi Nghiệp vụ Chuẩn hóa',
            subtitle: `Đang lọc ${errFiltered.length} / ${errMeta.total} mã lỗi`,
            sheetName: 'DanhMuc493MaLoi',
            columns: ['STT', 'Mã lỗi', 'Phân hệ', 'Thông báo tiếng Việt', 'HTTP', 'Tham chiếu nguồn'],
            rows: errFiltered.map((e, i) => [String(i + 1), e.code, e.module, e.messageVi, String(e.suggestedHttpStatus), String(e.sourceRefCount)]),
            landscape: true,
          }
        }
      } else {
        payload = {
          title: 'Danh mục Màn hình Đối chiếu 100%',
          subtitle: `Tổng ${CLOSURE_SCREENS.length} màn hình`,
          sheetName: 'ManHinhDoiChieu',
          columns: ['STT', 'Tên màn hình', 'Mã chức năng'],
          rows: CLOSURE_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
        }
      }
      if (kind === 'xlsx') await exportTableXlsx(payload)
      else await exportTablePdf(payload)
      setMsg({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'}: ${payload.title}.` })
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không thể kết xuất dữ liệu.' })
    } finally {
      setExportBusy('')
    }
  }

  const saveStmt = async (e) => {
    e.preventDefault()
    try {
      const r = await api.closureStatementPmSave({ ...stmtForm, amount: Number(stmtForm.amount) || 0, transactionDate: todayIso() })
      setMsg({ ok: true, text: `Đã lưu Sổ phụ duyệt A ${r.statementNo}` })
      loadFinance()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const releaseVat = async () => {
    const codes = Object.keys(selVat).filter(k => selVat[k])
    if (codes.length === 0) { setMsg({ ok: false, text: 'Hãy chọn ít nhất 1 hóa đơn VAT chờ để phát hành.' }); return }
    try {
      const r = await api.closurePendingVatRelease({ htcInvoiceCodes: codes, releaseDate: todayIso() })
      setMsg({ ok: true, text: `Đã phát hành ${r.released} hóa đơn VAT chờ.` })
      setSelVat({})
      loadFinance()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createMortRelease = async (e) => {
    e.preventDefault()
    try {
      const r = await api.closureMortgageReleaseCreate({
        dealerCode: mortForm.dealerCode, bankCode: mortForm.bankCode,
        vins: mortForm.vin ? [mortForm.vin] : [], remark: mortForm.remark
      })
      setMsg({ ok: true, text: `Đã tạo Đề nghị giải chấp ${r.proposalNo}` })
      setMortForm(p => ({ ...p, vin: '' }))
      loadFinance()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const addCarSpecial = async (e) => {
    e.preventDefault()
    try {
      const r = await api.closurePaymentAddCar(addCarForm.category, {
        paymentNo: addCarForm.paymentNo || null,
        dealerCode: addCarForm.dealerCode,
        vin: addCarForm.vin,
        amount: Number(addCarForm.amount) || 0
      })
      setMsg({ ok: true, text: `Đã thêm VIN ${r.vin} vào phiếu ${r.paymentNo} (${r.category})` })
      setAddCarForm(p => ({ ...p, vin: '' }))
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const applyOrderPolicy = async (e) => {
    e.preventDefault()
    try {
      const r = await api.closureOrderPolicyUpdate({
        vins: policyForm.vin ? [policyForm.vin] : [],
        policyCode: policyForm.policyCode,
        policyName: policyForm.policyName,
        remark: policyForm.remark,
        effectiveDate: todayIso()
      })
      setMsg({ ok: true, text: `Đã cập nhật chính sách ${r.policyCode} cho ${r.updated} xe.` })
      loadSales()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveForecast = async (e) => {
    e.preventDefault()
    try {
      const monthlyQuantities = [fcForm.m1, fcForm.m2, fcForm.m3, fcForm.m4, fcForm.m5, fcForm.m6, 0, 0, 0, 0, 0, 0].map(Number)
      const r = await api.closureForecastOrderSave({
        dealerCode: fcForm.dealerCode, modelCode: fcForm.modelCode, specCode: fcForm.specCode,
        year: Number(fcForm.year), monthlyQuantities
      })
      setMsg({ ok: true, text: `Đã lưu Dự kiến đặt hàng ${r.forecastNo} (Tổng ${r.totalQty} xe)` })
      loadSales()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveEmail = async (e) => {
    e.preventDefault()
    try {
      const r = await api.closureEmailTemplateSave(emlForm)
      setMsg({ ok: true, text: `Đã lưu mẫu email ${r.templateCode}` })
      setEmlForm({ templateCode: '', templateName: '', subject: '', body: '', emailType: '2' })
      loadEmails()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const testWsEndpoint = async (item) => {
    if (item.httpMethod !== 'GET') {
      setWsTestModal({
        title: `${item.methodName} (${item.httpMethod})`,
        route: item.route,
        status: 'Endpoint POST sẵn sàng',
        payloadText: JSON.stringify({
          endpoint: item.route,
          method: item.httpMethod,
          sourceFile: item.sourceFile,
          description: item.descriptionVi,
          note: 'Endpoint POST cập nhật dữ liệu thật xuống DB khi gửi JSON body hợp lệ.'
        }, null, 2),
      })
      return
    }
    setWsBusyRoute(item.route)
    try {
      const res = await fetch(item.route, {
        credentials: 'same-origin',
        headers: { 'X-Api-Key': getApiKey() },
      })
      const json = await res.json().catch(() => null)
      setWsTestModal({
        title: `${item.methodName} (HTTP ${res.status})`,
        route: item.route,
        status: res.ok ? `Thành công (${json?.count ?? json?.items?.length ?? 0} bản ghi)` : `Lỗi HTTP ${res.status}`,
        payloadText: JSON.stringify(json, null, 2),
      })
    } catch (e) {
      setMsg({ ok: false, text: e.message })
    } finally {
      setWsBusyRoute('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Nghiệp vụ Mở rộng & Đối chiếu (TCMotor & HTC)"
        subtitle="Không gian làm việc cho các biểu mẫu tài chính nâng cao, chính sách đặt hàng, báo cáo quản trị và chứng từ in"
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'In / Tải PDF'}
            </button>
            <button type="button" className="btn sm ghost no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In chứng từ</button>
          </div>
        }
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'finance', label: 'Tài chính · Giải chấp · HĐ Chờ' },
          { key: 'sales', label: 'Chính sách · HĐNT ĐL · Dự kiến ĐH' },
          { key: 'reports', label: 'Báo cáo TTCCK · NPP · Hồ sơ' },
          { key: 'serviceprint', label: 'Mẫu in Dịch vụ & Phụ tùng' },
          { key: 'email', label: 'Mẫu Email Tự động', count: emails.length },
          { key: 'errws', label: 'Mã lỗi & WebService Parity', count: errMeta.total },
          { key: 'catalog', label: 'Danh mục Màn hình Đối chiếu', count: CLOSURE_SCREENS.length },
        ]}
      />

      {tab === 'finance' && (
        <>
          <div className="split-2">
            <form className="card" onSubmit={saveStmt}>
              <div className="card-header"><h3 className="card-title">Sổ phụ duyệt A</h3></div>
              <div className="form-grid">
                <PickerField label="Đại lý" type="dealer" value={stmtForm.dealerCode} onChange={v => setStmtForm({ ...stmtForm, dealerCode: v })} required />
                <PickerField label="Ngân hàng" type="bank" value={stmtForm.bankCode} onChange={v => setStmtForm({ ...stmtForm, bankCode: v })} required />
                <div><label>Số tài khoản</label><input value={stmtForm.accountNo} onChange={e => setStmtForm({ ...stmtForm, accountNo: e.target.value })} /></div>
                <div><label>Số tiền (VNĐ)</label><input type="number" value={stmtForm.amount} onChange={e => setStmtForm({ ...stmtForm, amount: e.target.value })} /></div>
              </div>
              <div style={{ marginBottom: 10 }}><label>Chi tiết chuyển tiền</label><input value={stmtForm.remittanceDetail} onChange={e => setStmtForm({ ...stmtForm, remittanceDetail: e.target.value })} /></div>
              <button type="submit" className="btn sm">Ghi nhận Sổ phụ duyệt A</button>
              <div className="table-wrap" style={{ marginTop: 12 }}>
                <table>
                  <thead><tr><th>Số sổ phụ</th><th>Đại lý</th><th>NH</th><th>Số tiền</th><th>TT</th></tr></thead>
                  <tbody>
                    {stmtList.map(s => (
                      <tr key={s.id} className="clickable" onClick={() => setClosureDetail({ title: `Sổ phụ: ${s.statementNo}`, pairs: [['Số sổ phụ', s.statementNo], ['Đại lý', s.dealerCode], ['Ngân hàng', s.bankCode], ['Số tài khoản', s.accountNo], ['Số tiền', fmtMoney(s.amount)], ['Nội dung', s.remittanceDetail], ['Trạng thái', s.status]] })}>
                        <td className="mono"><b>{s.statementNo}</b></td><td>{s.dealerCode}</td><td>{s.bankCode}</td><td className="right">{fmtMoney(s.amount)}</td><td><StatusBadge value={s.status} /></td>
                      </tr>
                    ))}
                    {stmtList.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có bản ghi sổ phụ.</td></tr>}
                  </tbody>
                </table>
              </div>
            </form>

            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Phát hành Hóa đơn VAT chờ</h3>
                <button type="button" className="btn sm success" onClick={releaseVat}>Phát hành đã chọn</button>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Chọn</th><th>Mã HĐ VAT</th><th>Đại lý</th><th>Ký hiệu</th><th>Trạng thái</th></tr></thead>
                  <tbody>
                    {pendingVat.map(v => (
                      <tr key={v.htcInvoiceCode}>
                        <td><input type="checkbox" checked={Boolean(selVat[v.htcInvoiceCode])} onChange={e => setSelVat({ ...selVat, [v.htcInvoiceCode]: e.target.checked })} /></td>
                        <td className="mono"><b>{v.htcInvoiceCode}</b></td>
                        <td>{v.dealerCode}</td>
                        <td>{v.invoiceIDCode}</td>
                        <td><StatusBadge value={v.status} /></td>
                      </tr>
                    ))}
                    {pendingVat.length === 0 && <tr><td colSpan={5} className="muted center">Không có hóa đơn VAT chờ phát hành.</td></tr>}
                  </tbody>
                </table>
              </div>
            </div>
          </div>

          <div className="split-2">
            <form className="card" onSubmit={createMortRelease}>
              <div className="card-header"><h3 className="card-title">Đề nghị & Duyệt Giải chấp (DNGC)</h3></div>
              <div className="form-grid">
                <PickerField label="Đại lý" type="dealer" value={mortForm.dealerCode} onChange={v => setMortForm({ ...mortForm, dealerCode: v })} required />
                <PickerField label="Ngân hàng" type="bank" value={mortForm.bankCode} onChange={v => setMortForm({ ...mortForm, bankCode: v })} required />
                <PickerField label="Số khung VIN" type="allVin" value={mortForm.vin} onChange={v => setMortForm({ ...mortForm, vin: v })} required />
                <div><label>Ghi chú</label><input value={mortForm.remark} onChange={e => setMortForm({ ...mortForm, remark: e.target.value })} /></div>
              </div>
              <button type="submit" className="btn sm">Tạo Đề nghị giải chấp</button>
              <div className="table-wrap" style={{ marginTop: 12 }}>
                <table>
                  <thead><tr><th>Số ĐNGC</th><th>Đại lý</th><th>NH</th><th>Số xe</th><th>TT</th><th>Thao tác</th></tr></thead>
                  <tbody>
                    {mortRels.map(r => (
                      <tr key={r.proposalNo} className="clickable" onClick={() => setClosureDetail({ title: `Đề nghị giải chấp: ${r.proposalNo}`, pairs: [['Số ĐNGC', r.proposalNo], ['Đại lý', r.dealerCode], ['Ngân hàng', r.bankCode], ['Số xe', r.vinCount], ['Trạng thái', r.status]] })}>
                        <td className="mono"><b>{r.proposalNo}</b></td><td>{r.dealerCode}</td><td>{r.bankCode}</td><td>{r.vinCount}</td><td><StatusBadge value={r.status} /></td>
                        <td className="row" onClick={e => e.stopPropagation()}>
                          {r.status === 'P' && (
                            <>
                              <button type="button" className="btn xs success" onClick={async () => { await api.closureMortgageReleaseDecide(r.proposalNo, { approve: true }); loadFinance() }}>Duyệt</button>
                              <button type="button" className="btn xs danger" onClick={async () => { await api.closureMortgageReleaseDecide(r.proposalNo, { approve: false }); loadFinance() }}>Từ chối</button>
                            </>
                          )}
                        </td>
                      </tr>
                    ))}
                    {mortRels.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có đề nghị giải chấp.</td></tr>}
                  </tbody>
                </table>
              </div>
            </form>

            <form className="card" onSubmit={addCarSpecial}>
              <div className="card-header"><h3 className="card-title">Thêm xe vào Thanh toán AVN / GPS / Vận tải & BH</h3></div>
              <div className="form-grid">
                <div>
                  <label>Loại chứng từ</label>
                  <select value={addCarForm.category} onChange={e => setAddCarForm({ ...addCarForm, category: e.target.value })}>
                    <option value="AVN">Thanh toán màn hình AVN</option>
                    <option value="GPS">Thanh toán thiết bị GPS</option>
                    <option value="TRANSPORT_INS">Thanh toán Vận tải & Bảo hiểm</option>
                  </select>
                </div>
                <div><label>Số phiếu (tùy chọn)</label><input value={addCarForm.paymentNo} onChange={e => setAddCarForm({ ...addCarForm, paymentNo: e.target.value })} placeholder="Tự sinh theo ngày" /></div>
                <PickerField label="Số khung VIN *" type="allVin" value={addCarForm.vin} onChange={v => setAddCarForm({ ...addCarForm, vin: v })} required />
                <div><label>Số tiền (VNĐ)</label><input type="number" value={addCarForm.amount} onChange={e => setAddCarForm({ ...addCarForm, amount: e.target.value })} /></div>
              </div>
              <button type="submit" className="btn sm">Thêm xe vào chứng từ</button>
            </form>
          </div>
        </>
      )}

      {tab === 'sales' && (
        <>
          <div className="split-2">
            <form className="card" onSubmit={applyOrderPolicy}>
              <div className="card-header"><h3 className="card-title">Cập nhật Chính sách đặt hàng xe đầu kéo</h3></div>
              <div className="form-grid">
                <PickerField label="Số khung VIN *" type="allVin" value={policyForm.vin} onChange={v => setPolicyForm({ ...policyForm, vin: v })} required />
                <div><label>Mã chính sách *</label><input value={policyForm.policyCode} onChange={e => setPolicyForm({ ...policyForm, policyCode: e.target.value })} required /></div>
                <div><label>Tên chính sách</label><input value={policyForm.policyName} onChange={e => setPolicyForm({ ...policyForm, policyName: e.target.value })} /></div>
                <div><label>Ghi chú</label><input value={policyForm.remark} onChange={e => setPolicyForm({ ...policyForm, remark: e.target.value })} /></div>
              </div>
              <button type="submit" className="btn sm">Cập nhật Chính sách</button>
              <div className="table-wrap" style={{ marginTop: 12 }}>
                <table>
                  <thead><tr><th>VIN</th><th>Mã CS</th><th>Tên chính sách</th><th>Người sửa</th></tr></thead>
                  <tbody>
                    {policyHist.map(h => (
                      <tr key={h.id}><td className="mono">{h.vin}</td><td><b>{h.policyCode}</b></td><td>{h.policyName}</td><td>{h.updatedBy}</td></tr>
                    ))}
                    {policyHist.length === 0 && <tr><td colSpan={4} className="muted center">Chưa có lịch sử cập nhật.</td></tr>}
                  </tbody>
                </table>
              </div>
            </form>

            <div className="card">
              <div className="card-header"><h3 className="card-title">HĐ Nguyên tắc Đại lý</h3></div>
              <div className="table-wrap" style={{ marginBottom: 14 }}>
                <table>
                  <thead><tr><th>Số HĐNT</th><th>Đại lý</th><th>Người ĐD</th><th>Ký ĐL</th><th>Thao tác</th></tr></thead>
                  <tbody>
                    {pcList.map(c => (
                      <tr key={c.principleContractNo} className="clickable" onClick={() => setClosureDetail({ title: `Hợp đồng nguyên tắc: ${c.principleContractNo}`, pairs: [['Số HĐNT', c.principleContractNo], ['Đại lý', c.dealerCode], ['Người đại diện', c.representative], ['Trạng thái ký', c.dealerSignStatus]] })}>
                        <td className="mono"><b>{c.principleContractNo}</b></td><td>{c.dealerCode}</td><td>{c.representative}</td>
                        <td><StatusBadge value={c.dealerSignStatus} /></td>
                        <td onClick={e => e.stopPropagation()}>
                          {c.dealerSignStatus !== 'A2' && (
                            <button type="button" className="btn xs success" onClick={async () => { await api.closurePrincipleDealerSign(c.principleContractNo, { partnerUserCode: 'dealer_admin' }); loadSales() }}>Ký xác nhận</button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="section-h"><span>Người đại diện ký hợp đồng</span></div>
              <div className="table-wrap" style={{ maxHeight: 190, overflowY: 'auto' }}>
                <table>
                  <thead><tr><th>Mã ĐL</th><th>Đại lý</th><th>Người đại diện</th><th>Chức vụ</th></tr></thead>
                  <tbody>
                    {reps.map(r => (
                      <tr key={r.dealerCode}><td className="mono">{r.dealerCode}</td><td>{r.dealerName}</td><td><b>{r.representative}</b></td><td>{r.position}</td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          </div>

          <form className="card" onSubmit={saveForecast}>
            <div className="card-header"><h3 className="card-title">Dự kiến đặt hàng 12 tháng</h3></div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={fcForm.dealerCode} onChange={v => setFcForm({ ...fcForm, dealerCode: v })} required />
              <PickerField label="Model xe" type="model" value={fcForm.modelCode} onChange={v => setFcForm({ ...fcForm, modelCode: v })} required />
              <div><label>Năm KH</label><input type="number" value={fcForm.year} onChange={e => setFcForm({ ...fcForm, year: e.target.value })} /></div>
              <div><label>Tháng 1..3</label><div className="row"><input type="number" value={fcForm.m1} onChange={e => setFcForm({ ...fcForm, m1: e.target.value })} /><input type="number" value={fcForm.m2} onChange={e => setFcForm({ ...fcForm, m2: e.target.value })} /><input type="number" value={fcForm.m3} onChange={e => setFcForm({ ...fcForm, m3: e.target.value })} /></div></div>
            </div>
            <button type="submit" className="btn sm">Lưu Dự kiến Đặt hàng</button>
            <div className="table-wrap" style={{ marginTop: 12 }}>
              <table>
                <thead><tr><th>Số BC</th><th>Đại lý</th><th>Model</th><th>Năm</th><th>T1</th><th>T2</th><th>T3</th><th>Tổng SL</th></tr></thead>
                <tbody>
                  {forecasts.map(f => (
                    <tr key={f.id}><td className="mono"><b>{f.forecastNo}</b></td><td>{f.dealerCode}</td><td>{f.modelCode}</td><td>{f.planYear}</td><td>{f.m1}</td><td>{f.m2}</td><td>{f.m3}</td><td><b>{f.totalQty}</b></td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          </form>
        </>
      )}

      {tab === 'reports' && (
        <div className="card">
          <div className="toolbar">
            <select style={{ maxWidth: 360 }} value={rptType} onChange={e => { setRptType(e.target.value); loadReport(e.target.value) }}>
              <option value="ttcck">Báo cáo Data TT chậm chiết khấu</option>
              <option value="ttcck_tckt">Báo cáo Data TT chậm CK — Tài chính Kế toán</option>
              <option value="pivot_npp">Pivot lịch sử tồn kho Nhà phân phối</option>
              <option value="pm_dealer">Báo cáo thanh toán theo Đại lý</option>
              <option value="pm_model">Báo cáo thanh toán theo Model</option>
              <option value="share_dlv">Chia sẻ kế hoạch giao xe</option>
              <option value="xuathoso">Báo cáo xuất hồ sơ xe</option>
            </select>
            <button type="button" className="btn sm" onClick={() => loadReport(rptType)}>Chạy báo cáo</button>
            {rptData.summary && <span className="pill ok">{rptData.summary}</span>}
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  {rptData.items[0] ? Object.keys(rptData.items[0]).map(k => <th key={k}>{k}</th>) : <th>Kết quả</th>}
                </tr>
              </thead>
              <tbody>
                {rptPager.slice.map((row, idx) => (
                  <tr key={idx}>
                    {Object.values(row).map((v, j) => <td key={j}>{v === null || v === undefined ? '—' : String(v)}</td>)}
                  </tr>
                ))}
                {rptData.items.length === 0 && <tr><td className="muted center">Không có dữ liệu báo cáo.</td></tr>}
              </tbody>
            </table>
          </div>
          <Pager page={rptPager.page} pageSize={rptPager.pageSize} total={rptPager.total} pageSizeOptions={rptPager.pageSizeOptions} onPageSize={rptPager.setPageSize} onPage={rptPager.setPage} />
        </div>
      )}

      {tab === 'serviceprint' && (
        <div className="card">
          <div className="toolbar">
            <select style={{ maxWidth: 360 }} value={printKind} onChange={e => { setPrintKind(e.target.value); loadServicePrint(e.target.value) }}>
              <option value="RO_INVOICE">Hóa đơn thanh toán RO</option>
              <option value="DEBIT_SHOW">Phiếu công nợ dịch vụ</option>
              <option value="QUYET_TOAN">Quyết toán theo đơn hàng</option>
              <option value="SERVICE_RPT">Tổng hợp báo cáo dịch vụ</option>
              <option value="INV_RPT">Báo cáo xuất kho dịch vụ</option>
              <option value="PART_SHOW">Bảng kê phụ tùng</option>
              <option value="STOCK_IN_PAPER">Phiếu nhập kho giấy</option>
              <option value="STOCK_OUT_PAPER">Phiếu xuất kho giấy</option>
            </select>
            <input style={{ maxWidth: 220 }} placeholder="Số RO / Biển số..." value={printRef} onChange={e => setPrintRef(e.target.value)} />
            <button type="button" className="btn sm" onClick={() => loadServicePrint(printKind)}>Tải mẫu in</button>
            <span className="pill">Tổng giá trị: <b>{fmtMoney(printDoc.grandTotal)}</b></span>
          </div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Số chứng từ</th><th>Đại lý</th><th>Biển số</th><th>Khách hàng</th><th>Tiền công</th><th>Phụ tùng</th><th>Tổng tiền</th><th>Trạng thái</th></tr></thead>
              <tbody>
                {spPager.slice.map((r, i) => (
                  <tr key={i}>
                    <td className="mono"><b>{r.documentNo}</b></td><td>{r.dealerCode}</td><td>{r.licensePlate}</td><td>{r.cusName}</td>
                    <td className="right">{fmtMoney(r.serviceAmount)}</td><td className="right">{fmtMoney(r.partAmount)}</td>
                    <td className="right"><b>{fmtMoney(r.totalAmount)}</b></td><td><StatusBadge value={r.status} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pager page={spPager.page} pageSize={spPager.pageSize} total={spPager.total} pageSizeOptions={spPager.pageSizeOptions} onPageSize={spPager.setPageSize} onPage={spPager.setPage} />
        </div>
      )}

      {tab === 'email' && (
        <div className="split-2">
          <form className="card" onSubmit={saveEmail}>
            <div className="card-header"><h3 className="card-title">Quản lý Mẫu Email Tự động</h3></div>
            <div className="form-grid">
              <div><label>Mã mẫu</label><input value={emlForm.templateCode} onChange={e => setEmlForm({ ...emlForm, templateCode: e.target.value })} placeholder="Tự sinh nếu để trống" /></div>
              <div><label>Tên mẫu *</label><input value={emlForm.templateName} onChange={e => setEmlForm({ ...emlForm, templateName: e.target.value })} required /></div>
            </div>
            <div style={{ marginBottom: 10 }}><label>Tiêu đề *</label><input value={emlForm.subject} onChange={e => setEmlForm({ ...emlForm, subject: e.target.value })} required /></div>
            <div style={{ marginBottom: 10 }}><label>Nội dung</label><textarea rows={4} value={emlForm.body} onChange={e => setEmlForm({ ...emlForm, body: e.target.value })} /></div>
            <button type="submit" className="btn sm">Lưu Mẫu Email</button>
          </form>
          <div className="card">
            <div className="card-header"><h3 className="card-title">Danh sách Mẫu Email ({emails.length})</h3></div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã mẫu</th><th>Tên mẫu</th><th>Tiêu đề</th><th>Trạng thái</th></tr></thead>
                <tbody>
                  {emails.map(e => (
                    <tr key={e.id}><td className="mono"><b>{e.templateCode}</b></td><td>{e.templateName}</td><td>{e.subject}</td><td><StatusBadge value={e.flagActive} /></td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      {tab === 'errws' && (
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Tra cứu 493 Mã lỗi Nghiệp vụ &amp; 49/52 WebService Parity</h3>
              <div className="muted">
                Đối chiếu đầy đủ <b>{errMeta.total} mã lỗi</b> và <b>{wsMeta.uniqueCount} WebMethod</b> duy nhất (phủ <b>{wsMeta.totalTsvRows} dòng Audit</b> từ WSCarSv, WSCarSvTab &amp; WSHTC)
              </div>
            </div>
            <div className="row">
              <button type="button" className={`btn sm ${errWsSub === 'err' ? '' : 'ghost'}`} onClick={() => setErrWsSub('err')}>
                493 Mã lỗi ({errFiltered.length})
              </button>
              <button type="button" className={`btn sm ${errWsSub === 'ws' ? '' : 'ghost'}`} onClick={() => setErrWsSub('ws')}>
                52/49 WebServices ({wsFiltered.length})
              </button>
            </div>
          </div>

          {errWsSub === 'err' ? (
            <>
              <div className="toolbar">
                <input
                  style={{ flex: 1, minWidth: 240 }}
                  placeholder="Tìm theo mã lỗi, nội dung thông báo hoặc phân hệ..."
                  value={errQ}
                  onChange={e => { setErrQ(e.target.value); errPager.setPage(1) }}
                />
                <select style={{ width: 240 }} value={errMod} onChange={e => { setErrMod(e.target.value); errPager.setPage(1) }}>
                  <option value="">Tất cả phân hệ ({errMeta.total})</option>
                  {(errMeta.modules || []).map(m => (
                    <option key={m} value={m}>{m} ({errMeta.moduleCounts?.[m] ?? 0})</option>
                  ))}
                </select>
                <span className="pill">Hiển thị {errFiltered.length} / {errMeta.total} mã</span>
              </div>
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th style={{ width: 52 }}>STT</th>
                      <th>Mã lỗi hệ thống</th>
                      <th>Phân hệ</th>
                      <th>Thông báo tiếng Việt</th>
                      <th style={{ width: 70 }}>HTTP</th>
                      <th style={{ width: 90 }}>Tham chiếu</th>
                    </tr>
                  </thead>
                  <tbody>
                    {errPager.slice.map((item, idx) => (
                      <tr key={item.id}>
                        <td className="mono">{(errPager.page - 1) * errPager.pageSize + idx + 1}</td>
                        <td className="mono"><b>{item.code}</b></td>
                        <td><span className="badge secondary">{item.module}</span></td>
                        <td>{item.messageVi}</td>
                        <td className="mono center"><span className="badge info">{item.suggestedHttpStatus}</span></td>
                        <td className="mono right">{item.sourceRefCount}</td>
                      </tr>
                    ))}
                    {errFiltered.length === 0 && <tr><td colSpan={6} className="muted center">Không tìm thấy mã lỗi phù hợp.</td></tr>}
                  </tbody>
                </table>
              </div>
              <Pager page={errPager.page} pageSize={errPager.pageSize} total={errPager.total} pageSizeOptions={[15, 25, 50]} onPageSize={n => { errPager.setPageSize(n); errPager.setPage(1) }} onPage={errPager.setPage} />
            </>
          ) : (
            <>
              <div className="toolbar">
                <input
                  style={{ flex: 1, minWidth: 240 }}
                  placeholder="Tìm theo tên WebMethod, tệp nguồn, route API hoặc mô tả..."
                  value={wsQ}
                  onChange={e => { setWsQ(e.target.value); wsPager.setPage(1) }}
                />
                <select style={{ width: 250 }} value={wsGroup} onChange={e => { setWsGroup(e.target.value); wsPager.setPage(1) }}>
                  <option value="">Tất cả nhóm Audit (49 / 52 dòng)</option>
                  <option value="THAT_SU_THIEU">3 hàm thực sự thiếu (THAT_SU_THIEU)</option>
                  <option value="KHONG_DAUVET">38 hàm WSCarSv/WSHTC (KHONG_DAUVET)</option>
                  <option value="TABLET">11 hàm Tablet (WSCarSvTab)</option>
                </select>
                <span className="pill">Hiển thị {wsFiltered.length} / {wsList.length || 49} WebMethod</span>
              </div>
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th style={{ width: 52 }}>STT</th>
                      <th>WebMethod</th>
                      <th>Nhóm</th>
                      <th>Phân hệ</th>
                      <th>REST Endpoint</th>
                      <th>Mô tả nghiệp vụ</th>
                      <th style={{ width: 130 }}>Kiểm thử</th>
                    </tr>
                  </thead>
                  <tbody>
                    {wsPager.slice.map((item, idx) => (
                      <tr key={item.id}>
                        <td className="mono">{(wsPager.page - 1) * wsPager.pageSize + idx + 1}</td>
                        <td className="mono"><b>{item.methodName}</b><div className="muted" style={{ fontSize: 11 }}>{item.sourceFile}</div></td>
                        <td><span className={`badge ${item.gapGroup === 'THAT_SU_THIEU' ? 'danger' : item.gapGroup === 'TABLET' ? 'info' : 'primary'}`}>{item.gapGroup}</span></td>
                        <td><span className="badge secondary">{item.module}</span></td>
                        <td className="mono" style={{ fontSize: 12 }}><b>{item.httpMethod}</b> {item.route}</td>
                        <td>{item.descriptionVi}</td>
                        <td>
                          <button
                            type="button"
                            className={`btn xs ${item.httpMethod === 'GET' ? '' : 'ghost'}`}
                            disabled={wsBusyRoute === item.route}
                            onClick={() => testWsEndpoint(item)}
                          >
                            {wsBusyRoute === item.route ? 'Đang gọi...' : (item.httpMethod === 'GET' ? 'Chạy thử API' : 'Xem Endpoint')}
                          </button>
                        </td>
                      </tr>
                    ))}
                    {wsFiltered.length === 0 && <tr><td colSpan={7} className="muted center">Không có WebMethod phù hợp.</td></tr>}
                  </tbody>
                </table>
              </div>
              <Pager page={wsPager.page} pageSize={wsPager.pageSize} total={wsPager.total} pageSizeOptions={[15, 25, 50]} onPageSize={n => { wsPager.setPageSize(n); wsPager.setPage(1) }} onPage={wsPager.setPage} />
            </>
          )}
        </div>
      )}

      {tab === 'catalog' && (
        <ScreenListPanel screens={CLOSURE_SCREENS} title="Danh mục Màn hình Nghiệp vụ Mở rộng" />
      )}

      {wsTestModal && (
        <Modal
          title={wsTestModal.title}
          onClose={() => setWsTestModal(null)}
          footer={<button type="button" className="btn sm" onClick={() => setWsTestModal(null)}>Đóng</button>}
        >
          <div style={{ marginBottom: 8 }}>
            <span className="badge info" style={{ marginRight: 8 }}>{wsTestModal.route}</span>
            <span className="pill ok">{wsTestModal.status}</span>
          </div>
          <pre style={{ maxHeight: 360, overflow: 'auto', fontSize: 12, background: '#0f172a', color: '#e2e8f0', padding: 12, borderRadius: 8 }}>
            {wsTestModal.payloadText}
          </pre>
        </Modal>
      )}

      {closureDetail && (
        <Modal
          title={closureDetail.title}
          onClose={() => setClosureDetail(null)}
          footer={<button type="button" className="btn sm" onClick={() => setClosureDetail(null)}>Đóng</button>}
        >
          <div className="dl">
            {(closureDetail.pairs || []).map(([k, v], i) => (
              <div key={i} className="dl-item"><span className="k">{k}</span><span className="v">{v ?? '—'}</span></div>
            ))}
          </div>
        </Modal>
      )}
    </div>
  )
}
