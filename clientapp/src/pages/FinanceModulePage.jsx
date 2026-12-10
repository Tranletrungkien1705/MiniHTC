import React, { useCallback, useEffect, useState } from 'react'
import { addDaysIso, api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, Pager, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { Icon, StatusTimeline, WorkflowStepper } from '../components/EnterprisePrimitives'
import { useVinaPageExport } from '../vinacore-ui'

const FIN_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'finance')

function daysUntil(dateVal) {
  if (!dateVal) return null
  const d = new Date(dateVal)
  if (Number.isNaN(d.getTime())) return null
  const now = new Date()
  now.setHours(0, 0, 0, 0)
  d.setHours(0, 0, 0, 0)
  return Math.round((d.getTime() - now.getTime()) / 86400000)
}

export default function FinanceModulePage() {
  const [tab, setTab] = useQueryTab('pm', ['pm', 'grt', 'mort', 'vat', 'screens'])
  const [msg, setMsg] = useState(null)

  // 1. BankPM
  const [pms, setPms] = useState([])
  const [pmDetail, setPmDetail] = useState(null)
  const [pmAccountingNo, setPmAccountingNo] = useState('')
  const [pmEndDate, setPmEndDate] = useState('')
  const [pmFilter, setPmFilter] = useState({ dealer: '', pmNo: '', status: '' })
  const [pmForm, setPmForm] = useState({
    dealerCode: '', bankPaymentNo: '', bankCodeSend: '', bankCodeReceive: '', funds: 'VONDAILY',
    cars: [{ vin: '', modelCode: '', dlrCtrNo: '', unitPriceActual: 650000000, amountCurrent: 650000000, percentCurrent: 100, guaranteeNo: '' }]
  })

  // 2. BankGrt
  const [grts, setGrts] = useState([])
  const [grtDetail, setGrtDetail] = useState(null)
  const [grtTermActual, setGrtTermActual] = useState(45)
  const [grtRejectReason, setGrtRejectReason] = useState('')
  const [grtExtendDate, setGrtExtendDate] = useState(addDaysIso(30))
  const [grtFilter, setGrtFilter] = useState({ dealer: '', bank: '', grtNo: '', status: '' })
  const [grtForm, setGrtForm] = useState({
    dealerCode: '', bankCode: '', bankGuaranteeNo: '', guaranteeType: 'BL', term: 45,
    dateOpen: todayIso(), dateExpired: addDaysIso(45),
    cars: [{ vin: '', grtValue: 500000000, grtPercent: 80, discountValue: 0, discountPercent: 0 }]
  })

  // 3. BankMortage
  const [morts, setMorts] = useState([])
  const [mortDetail, setMortDetail] = useState(null)
  const [mortFilter, setMortFilter] = useState({ dealer: '', bank: '', vin: '' })
  const [mortForm, setMortForm] = useState({
    vin: '', carId: '', soCode: '', dealerCode: '', modelCode: '',
    mortageBankCode: '', bankCode: '', guaranteeType: 'BL', deliveryRangeType: 'DlvImmediate'
  })

  // 4. VAT Invoices
  const [vats, setVats] = useState([])
  const [vatDetail, setVatDetail] = useState(null)
  const [vatAssignNo, setVatAssignNo] = useState({ htcInvoiceNo: '', htcInvoiceDate: todayIso() })
  const [vatReason, setVatReason] = useState('')
  const [vatFilter, setVatFilter] = useState({ dealer: '', status: '' })
  const [vatForm, setVatForm] = useState({
    dealerCode: '', invoiceIDCode: '1C24THT', vat: 10, bankCode: '', sourceInvoiceCode: 'INVOICEROOT',
    cars: [{ vin: '', modelCode: '', engineNo: '', brandName: 'HYUNDAI', invoiceNoFactory: '', htcUnitPrice: 650000000 }]
  })

  const pmPager = useClientPager(pms, 15)
  const grtPager = useClientPager(grts, 15)
  const mortPager = useClientPager(morts, 15)
  const vatPager = useClientPager(vats, 15)

  const loadPms = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.bankPms(pmFilter); setPms(r.items); pmPager.setPage(1); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }
  const loadGrts = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.bankGrts(grtFilter); setGrts(r.items); grtPager.setPage(1); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }
  const loadMorts = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.bankMortages(mortFilter); setMorts(r.items); mortPager.setPage(1); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }
  const loadVats = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.vatInvoices(vatFilter); setVats(r.items); vatPager.setPage(1); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }

  const openPmDetail = async (p) => {
    try {
      const d = await api.bankPmCars(p.paymentNo)
      setPmAccountingNo(p.accountingRecordNo || '')
      setPmEndDate(p.paymentEndDate ? String(p.paymentEndDate).slice(0, 10) : todayIso())
      setPmDetail({ header: p, cars: d.cars || d.items || [] })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doPmAct = async (paymentNo, act, refreshDetail = false, body = {}) => {
    try {
      await api.bankPmAction(paymentNo, act, body)
      setMsg({ ok: true, text: `Đã cập nhật phiếu thanh toán ${paymentNo}` })
      const items = await loadPms()
      if (refreshDetail) {
        const fresh = items.find(x => x.paymentNo === paymentNo)
        if (fresh) await openPmDetail(fresh)
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openGrtDetail = async (g) => {
    try {
      const d = await api.bankGrtCars(g.guaranteeNo)
      const merged = { ...g, ...d }
      setGrtTermActual(Number(merged.termActual || merged.term || 45))
      setGrtRejectReason('')
      setGrtExtendDate(merged.dateExpired ? String(merged.dateExpired).slice(0, 10) : addDaysIso(30))
      setGrtDetail({ header: merged, cars: d.cars || d.items || [] })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doGrtAct = async (g, act, refreshDetail = false, custom = {}) => {
    try {
      if (act === 'approve') {
        const regTerm = Number(g.term || 0)
        const actTerm = Number(custom.termActualQ ?? g.termActual ?? g.term ?? 45)
        if (regTerm < 3) {
          setMsg({ ok: false, text: `Guardrail: Kỳ hạn đăng ký phải >= 3 ngày (đang là ${regTerm}).` })
          return
        }
        if (actTerm < 3) {
          setMsg({ ok: false, text: `Guardrail: Kỳ hạn thực tế (TermActual) phải >= 3 ngày (đang là ${actTerm}).` })
          return
        }
      }
      if (act === 'reject' && custom.requireReason && !String(custom.remark || '').trim()) {
        setMsg({ ok: false, text: 'Vui lòng nhập lý do từ chối Bảo lãnh trước khi xác nhận.' })
        return
      }
      const params = act === 'approve'
        ? { termActualQ: Number(custom.termActualQ ?? g.termActual ?? g.term ?? 45) }
        : act === 'reject' && custom.remark
          ? { remark: String(custom.remark).trim() }
          : {}
      await api.bankGrtAction(g.guaranteeNo, act, params)
      setMsg({ ok: true, text: `Đã cập nhật bảo lãnh ${g.guaranteeNo} (${act})` })
      const items = await loadGrts()
      if (refreshDetail) {
        const fresh = items.find(x => x.guaranteeNo === g.guaranteeNo)
        if (fresh) await openGrtDetail(fresh)
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const extendGrtExpiry = async () => {
    if (!grtDetail?.header?.guaranteeNo || !grtExtendDate) return
    const vins = (grtDetail.cars || []).map(c => c.vin || c.vIN).filter(Boolean)
    if (vins.length === 0) {
      setMsg({ ok: false, text: 'Bảo lãnh chưa có danh sách VIN để gia hạn.' })
      return
    }
    try {
      await api.bankGrtEditExpiry(grtDetail.header.guaranteeNo, {
        lines: vins.map(vin => ({ vin, dateExpired: grtExtendDate }))
      })
      setMsg({ ok: true, text: `Đã gia hạn ngày hết hạn BL ${grtDetail.header.guaranteeNo} đến ${fmtDate(grtExtendDate)} (${vins.length} xe).` })
      await loadGrts()
      await openGrtDetail(grtDetail.header)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const toggleMort = async (vin, refreshDetail = false) => {
    try {
      await api.bankMortageToggle(vin)
      setMsg({ ok: true, text: `Đã đổi trạng thái thế chấp xe ${vin}` })
      const items = await loadMorts()
      if (refreshDetail) {
        const fresh = items.find(x => x.vin === vin)
        if (fresh) setMortDetail(fresh)
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openVatDetail = async (v) => {
    try {
      const d = await api.vatInvoiceCars(v.htcInvoiceCode)
      setVatReason('')
      setVatAssignNo({ htcInvoiceNo: v.htcInvoiceNo || d.htcInvoiceNo || '', htcInvoiceDate: todayIso() })
      setVatDetail({ header: { ...v, ...d }, cars: d.cars || [] })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doVatAct = async (code, act, body = null, refreshDetail = false) => {
    try {
      if (act === 'reject' || act === 'unapprove') {
        const reasonText = encodeURIComponent(vatReason.trim() || 'Cập nhật trạng thái hóa đơn')
        await api.vatInvoiceAction(code, `${act}?reason=${reasonText}`, undefined)
      } else {
        await api.vatInvoiceAction(code, act, body)
      }
      setMsg({ ok: true, text: `Đã cập nhật Hóa đơn VAT ${code}` })
      const items = await loadVats()
      if (refreshDetail) {
        const fresh = items.find(x => x.htcInvoiceCode === code)
        if (fresh) await openVatDetail(fresh)
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    const loadCurrent = () => {
      if (tab === 'pm') loadPms()
      else if (tab === 'grt') loadGrts()
      else if (tab === 'mort') loadMorts()
      else if (tab === 'vat') loadVats()
    }
    loadCurrent()
    window.addEventListener('minihtc:auth-changed', loadCurrent)
    return () => window.removeEventListener('minihtc:auth-changed', loadCurrent)
  }, [tab])

  const createPm = async (e) => {
    e.preventDefault()
    try {
      const cars = pmForm.cars.filter(c => c.vin.trim()).map(c => ({
        ...c, unitPriceActual: Number(c.unitPriceActual) || 0, amountCurrent: Number(c.amountCurrent) || 0, percentCurrent: Number(c.percentCurrent) || 0
      }))
      const r = await api.bankPmCreate({ ...pmForm, cars })
      setMsg({ ok: true, text: `Đã tạo phiếu thanh toán ${r.paymentNo || r.bankPaymentNo}` })
      loadPms()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createGrt = async (e) => {
    e.preventDefault()
    try {
      const cars = grtForm.cars.filter(c => c.vin.trim()).map(c => ({
        vin: c.vin.trim(), grtValue: Number(c.grtValue) || 0, grtPercent: Number(c.grtPercent) || 0,
        discountValue: Number(c.discountValue) || 0, discountPercent: Number(c.discountPercent) || 0
      }))
      const r = await api.bankGrtCreate({ ...grtForm, term: Number(grtForm.term) || 0, cars })
      setMsg({ ok: true, text: `Đã tạo Bảo lãnh ${r.guaranteeNo} (${r.cars} xe)` })
      loadGrts()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveMort = async (e) => {
    e.preventDefault()
    try {
      const r = await api.bankMortageSave(mortForm)
      setMsg({ ok: true, text: `Đã lưu thế chấp xe ${r.vin}` })
      loadMorts()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createVat = async (e) => {
    e.preventDefault()
    try {
      const cars = vatForm.cars.filter(c => c.vin.trim()).map(c => ({ ...c, htcUnitPrice: Number(c.htcUnitPrice) || 0 }))
      const r = await api.vatInvoiceCreate({ ...vatForm, vat: Number(vatForm.vat) || 10, invoiceIDType: 'HTC', cars })
      setMsg({ ok: true, text: `Đã tạo Hóa đơn VAT ${r.htcInvoiceCode}` })
      loadVats()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const buildFinanceExportPayload = useCallback(() => {
    if (tab === 'pm') {
      return {
        title: 'Danh sách Phiếu Thanh toán Ngân hàng (BankPM)',
        subtitle: `Tổng số ${pms.length} phiếu thanh toán`,
        sheetName: 'ThanhToanNH',
        columns: ['Số PM', 'Đại lý', 'NH nhận', 'Tổng tiền', 'Trạng thái', 'Ngày tạo'],
        rows: pms.map(p => [p.paymentNo || '', p.dealerCode || '', p.bankCodeReceive || '—', fmtMoney(p.totalAmount), p.paymentStatus || '', fmtDate(p.createdDate || p.createdAt)]),
      }
    }
    if (tab === 'grt') {
      return {
        title: 'Danh sách Thư Bảo lãnh Ngân hàng (BankGrt)',
        subtitle: `Tổng số ${grts.length} thư bảo lãnh`,
        sheetName: 'BaoLanhNH',
        columns: ['Số BL', 'Số BL NH', 'Đại lý', 'Ngân hàng', 'Loại', 'Tổng tiền', 'Trạng thái'],
        rows: grts.map(g => [g.guaranteeNo || '', g.bankGuaranteeNo || '—', g.dealerCode || '', g.bankCode || '', g.guaranteeType || '', fmtMoney(g.totalAmount), g.status || '']),
      }
    }
    if (tab === 'mort') {
      return {
        title: 'Danh sách Xe Thế chấp & Giải chấp Ngân hàng',
        subtitle: `Tổng số ${morts.length} hồ sơ`,
        sheetName: 'TheChapXe',
        columns: ['VIN', 'Đại lý', 'Model', 'NH thế chấp', 'Trạng thái'],
        rows: morts.map(m => [m.vin || '', m.dealerCode || '', m.modelCode || '—', m.mortageBankCode || m.bankCode || '—', m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp']),
      }
    }
    if (tab === 'vat') {
      return {
        title: 'Danh sách Hóa đơn VAT HTC',
        subtitle: `Tổng số ${vats.length} hóa đơn`,
        sheetName: 'HoaDonVAT',
        columns: ['Mã HĐ VAT', 'Đại lý', 'Ký hiệu', 'Tổng tiền', 'Trạng thái'],
        rows: vats.map(v => [v.htcInvoiceCode || '', v.dealerCode || '', v.invoiceIDCode || '', fmtMoney(v.totalAmount), v.status || '']),
      }
    }
    return {
      title: 'Danh mục Màn hình Tài chính & Bảo lãnh',
      subtitle: `Tổng số ${FIN_SCREENS.length} màn hình`,
      sheetName: 'ManHinhTaiChinh',
      columns: ['STT', 'Tên màn hình', 'Mã tệp'],
      rows: FIN_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
    }
  }, [tab, pms, grts, morts, vats])

  useVinaPageExport({
    title: tab === 'pm' ? 'Thanh toán Ngân hàng (BankPM)' : tab === 'grt' ? 'Bảo lãnh Ngân hàng (BankGrt)' : tab === 'mort' ? 'Thế chấp & Giải chấp Xe' : tab === 'vat' ? 'Hóa đơn VAT HTC' : 'Danh mục Màn hình Tài chính',
    onExportExcel: () => exportTableXlsx(buildFinanceExportPayload()),
    onExportPdf: () => exportTablePdf(buildFinanceExportPayload()),
  }, [buildFinanceExportPayload, tab])

  return (
    <div>
      <PageHeader
        title="Tài chính & Bảo lãnh Ngân hàng"
        subtitle="Phiếu thanh toán, Bảo lãnh ngân hàng, Thế chấp / Giải chấp và Hóa đơn VAT"
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'pm', label: 'Thanh toán NH (BankPM)', count: pms.length },
          { key: 'grt', label: 'Bảo lãnh NH (BankGrt)', count: grts.length },
          { key: 'mort', label: 'Thế chấp & Giải chấp', count: morts.length },
          { key: 'vat', label: 'Hóa đơn VAT HTC', count: vats.length },
          { key: 'screens', label: 'Danh mục màn Tài chính', count: FIN_SCREENS.length },
        ]}
      />

      {tab === 'pm' && (
        <>
          <form className="card" onSubmit={createPm}>
            <div className="section-h">
              <span>Lập Phiếu thanh toán Ngân hàng (Pmt_Payment)</span>
              <button type="button" className="btn xs ghost" onClick={() => setPmForm(p => ({ ...p, cars: [...p.cars, { vin: '', modelCode: '', dlrCtrNo: '', unitPriceActual: 650000000, amountCurrent: 650000000, percentCurrent: 100, guaranteeNo: '' }] }))}>+ Thêm VIN</button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={pmForm.dealerCode} onChange={v => setPmForm({ ...pmForm, dealerCode: v })} required />
              <div><label>Số PM ngân hàng</label><input value={pmForm.bankPaymentNo} onChange={e => setPmForm({ ...pmForm, bankPaymentNo: e.target.value })} /></div>
              <PickerField label="NH gửi" type="bank" value={pmForm.bankCodeSend} onChange={v => setPmForm({ ...pmForm, bankCodeSend: v })} />
              <PickerField label="NH nhận" type="bank" value={pmForm.bankCodeReceive} onChange={v => setPmForm({ ...pmForm, bankCodeReceive: v })} required />
              <div><label>Nguồn tiền</label><select value={pmForm.funds} onChange={e => setPmForm({ ...pmForm, funds: e.target.value })}><option value="VONDAILY">Vốn đại lý</option><option value="VAYNH">Vay ngân hàng</option></select></div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>VIN *</th><th>Số HĐ ĐL (DlrCtrNo) *</th><th>Model</th><th>Số tiền TT</th><th>Số BL</th><th></th></tr></thead>
                <tbody>
                  {pmForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="car" value={c.vin} onChange={v => { const cs = [...pmForm.cars]; cs[idx].vin = v; setPmForm({ ...pmForm, cars: cs }) }} onPickRow={r => { const cs = [...pmForm.cars]; cs[idx].vin = r.vin || r.carId || ''; cs[idx].modelCode = r.modelCode || ''; setPmForm({ ...pmForm, cars: cs }) }} /></td>
                      <td><PickerField type="contract" value={c.dlrCtrNo} onChange={v => { const cs = [...pmForm.cars]; cs[idx].dlrCtrNo = v; setPmForm({ ...pmForm, cars: cs }) }} /></td>
                      <td><input value={c.modelCode} onChange={e => { const cs = [...pmForm.cars]; cs[idx].modelCode = e.target.value; setPmForm({ ...pmForm, cars: cs }) }} style={{ width: 90 }} /></td>
                      <td><input type="number" value={c.amountCurrent} onChange={e => { const cs = [...pmForm.cars]; cs[idx].amountCurrent = e.target.value; setPmForm({ ...pmForm, cars: cs }) }} style={{ width: 120 }} /></td>
                      <td><PickerField type="guarantee" value={c.guaranteeNo} onChange={v => { const cs = [...pmForm.cars]; cs[idx].guaranteeNo = v; setPmForm({ ...pmForm, cars: cs }) }} /></td>
                      <td>{pmForm.cars.length > 1 && <button type="button" className="btn xs danger" onClick={() => setPmForm(p => ({ ...p, cars: p.cars.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Phiếu thanh toán</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Đại lý..." value={pmFilter.dealer} onChange={e => setPmFilter({ ...pmFilter, dealer: e.target.value })} />
              <input placeholder="Số PM..." value={pmFilter.pmNo} onChange={e => setPmFilter({ ...pmFilter, pmNo: e.target.value })} />
              <button type="button" className="btn sm" onClick={loadPms}>Tìm PM</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số PM</th><th>Đại lý</th><th>NH nhận</th><th>Tổng tiền</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {pmPager.slice.map(p => (
                    <tr key={p.paymentNo} className="clickable" onClick={() => openPmDetail(p)}>
                      <td className="mono"><b>{p.paymentNo}</b></td>
                      <td>{p.dealerCode}</td>
                      <td>{p.bankCodeReceive || '—'}</td>
                      <td className="right">{fmtMoney(p.totalAmount)}</td>
                      <td><StatusBadge value={p.paymentStatus} /></td>
                      <td>{fmtDate(p.createdDate)}</td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openPmDetail(p)}>Chi tiết</button>
                        {p.paymentStatus === 'P' && <button type="button" className="btn xs success" onClick={() => doPmAct(p.paymentNo, 'approve')}>Duyệt</button>}
                        {p.paymentStatus === 'A' && p.pmtBakingStatus !== '1' && <button type="button" className="btn xs" onClick={() => openPmDetail(p)}>Xác nhận</button>}
                      </td>
                    </tr>
                  ))}
                  {pmPager.slice.length === 0 && <tr><td colSpan={7} className="muted center">Không có phiếu thanh toán phù hợp.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={pmPager.page} pageSize={pmPager.pageSize} total={pmPager.total} onPage={pmPager.setPage} onPageSize={pmPager.setPageSize} />
          </div>

          {pmDetail && (
            <Modal
              title={`Chi tiết Phiếu thanh toán: ${pmDetail.header?.paymentNo}`}
              size="wide"
              onClose={() => setPmDetail(null)}
              footer={
                <>
                  {pmDetail.header?.paymentStatus === 'P' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doPmAct(pmDetail.header.paymentNo, 'approve', true)}>Duyệt phiếu TT</button>
                      <button type="button" className="btn sm danger" onClick={() => doPmAct(pmDetail.header.paymentNo, 'reject', true)}>Từ chối</button>
                    </div>
                  )}
                  {pmDetail.header?.paymentStatus === 'A' && pmDetail.header?.pmtBakingStatus !== '1' && (
                    <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap', gap: 6 }}>
                      <input
                        type="text"
                        placeholder="Số CT kế toán (>=5 ký tự) *"
                        value={pmAccountingNo}
                        onChange={e => setPmAccountingNo(e.target.value)}
                        style={{ width: 190 }}
                      />
                      <input
                        type="date"
                        value={pmEndDate}
                        onChange={e => setPmEndDate(e.target.value)}
                        style={{ width: 145 }}
                      />
                      <button
                        type="button"
                        className="btn sm success"
                        onClick={() => {
                          if (pmAccountingNo.trim().length < 5) {
                            setMsg({ ok: false, text: 'Số chứng từ kế toán phải có tối thiểu 5 ký tự.' })
                            return
                          }
                          doPmAct(pmDetail.header.paymentNo, 'confirm', true, {
                            accountingRecordNo: pmAccountingNo.trim(),
                            paymentEndDate: pmEndDate || null
                          })
                        }}
                      >
                        Xác nhận đẩy Ngân hàng
                      </button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Phiếu TT</button>
                  <button type="button" className="btn sm" onClick={() => setPmDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Khởi tạo (P)', 'Đã duyệt (A)', 'Đã xác nhận / Đẩy NH']}
                currentIdx={pmDetail.header?.pmtBakingStatus === '1' ? 2 : pmDetail.header?.paymentStatus === 'A' ? 1 : 0}
              />
              <StatusTimeline
                events={[
                  { label: 'Khởi tạo Phiếu TT (P)', state: 'done', detail: fmtDate(pmDetail.header?.createdDate || pmDetail.header?.createdAt) },
                  { label: 'Duyệt Phiếu TT (A)', state: pmDetail.header?.paymentStatus === 'R' ? 'err' : pmDetail.header?.paymentStatus === 'A' ? 'done' : 'active', detail: pmDetail.header?.paymentStatus === 'A' ? 'Đã phê duyệt' : pmDetail.header?.paymentStatus === 'R' ? 'Đã từ chối' : 'Chờ duyệt' },
                  { label: 'Đẩy / Xác nhận Ngân hàng', state: pmDetail.header?.pmtBakingStatus === '1' ? 'done' : pmDetail.header?.paymentStatus === 'A' ? 'active' : 'wait', detail: pmDetail.header?.pmtBakingStatus === '1' ? 'Hoàn tất đối soát NH' : 'Chờ xác nhận' },
                ]}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Số phiếu TT</span><span className="v mono">{pmDetail.header?.paymentNo}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{pmDetail.header?.dealerCode}</span></div>
                <div className="dl-item"><span className="k">NH Nhận</span><span className="v">{pmDetail.header?.bankCodeReceive || '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(pmDetail.header?.totalAmount)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={pmDetail.header?.paymentStatus} /></span></div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>CarId / VIN</th><th>Số HĐ ĐL</th><th>Số BL</th><th>Số tiền</th></tr></thead>
                  <tbody>
                    {(pmDetail.cars || []).map((c, i) => (
                      <tr key={i}><td className="mono">{c.carId || c.vin}</td><td>{c.dlrCtrNo || '—'}</td><td>{c.guaranteeNo || '—'}</td><td className="right">{fmtMoney(c.amount || c.amountCurrent)}</td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Modal>
          )}
        </>
      )}

      {tab === 'grt' && (
        <>
          <form className="card" onSubmit={createGrt}>
            <div className="section-h">
              <span>Đăng ký Thư bảo lãnh Ngân hàng (Pmt_Guarantee)</span>
              <button type="button" className="btn xs ghost" onClick={() => setGrtForm(p => ({ ...p, cars: [...p.cars, { vin: '', grtValue: 500000000, grtPercent: 80, discountValue: 0, discountPercent: 0 }] }))}>+ Thêm VIN</button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={grtForm.dealerCode} onChange={v => setGrtForm({ ...grtForm, dealerCode: v })} required />
              <PickerField label="Ngân hàng BL" type="bank" value={grtForm.bankCode} onChange={v => setGrtForm({ ...grtForm, bankCode: v })} required />
              <div><label>Số BL của NH</label><input value={grtForm.bankGuaranteeNo} onChange={e => setGrtForm({ ...grtForm, bankGuaranteeNo: e.target.value })} placeholder="BL-NH-..." /></div>
              <div>
                <label>Loại bảo lãnh *</label>
                <select value={grtForm.guaranteeType} onChange={e => setGrtForm({ ...grtForm, guaranteeType: e.target.value })}>
                  <option value="BL">BL — Bảo lãnh</option>
                  <option value="LCTC">LCTC — LC trả chậm</option>
                  <option value="LCUP">LCUP — LC Upas</option>
                  <option value="EPLC">EPLC — EPLC</option>
                </select>
              </div>
              <div><label>Kỳ hạn (ngày)</label><input type="number" min="1" value={grtForm.term} onChange={e => setGrtForm({ ...grtForm, term: e.target.value })} /></div>
              <div><label>Ngày mở</label><input type="date" value={grtForm.dateOpen} onChange={e => setGrtForm({ ...grtForm, dateOpen: e.target.value })} /></div>
              <div><label>Ngày hết hạn</label><input type="date" value={grtForm.dateExpired} onChange={e => setGrtForm({ ...grtForm, dateExpired: e.target.value })} /></div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>VIN *</th><th>Giá trị BL</th><th>% BL</th><th>Chiết khấu</th><th></th></tr></thead>
                <tbody>
                  {grtForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="allVin" value={c.vin} onChange={v => { const cs = [...grtForm.cars]; cs[idx].vin = v; setGrtForm({ ...grtForm, cars: cs }) }} onPickRow={r => { const cs = [...grtForm.cars]; cs[idx].vin = r.vin || ''; setGrtForm(p => ({ ...p, dealerCode: p.dealerCode || r.dealerCode || '', cars: cs })) }} /></td>
                      <td><input type="number" value={c.grtValue} onChange={e => { const cs = [...grtForm.cars]; cs[idx].grtValue = e.target.value; setGrtForm({ ...grtForm, cars: cs }) }} /></td>
                      <td><input type="number" value={c.grtPercent} onChange={e => { const cs = [...grtForm.cars]; cs[idx].grtPercent = e.target.value; setGrtForm({ ...grtForm, cars: cs }) }} style={{ width: 70 }} /></td>
                      <td><input type="number" value={c.discountValue} onChange={e => { const cs = [...grtForm.cars]; cs[idx].discountValue = e.target.value; setGrtForm({ ...grtForm, cars: cs }) }} /></td>
                      <td>{grtForm.cars.length > 1 && <button type="button" className="btn xs danger" onClick={() => setGrtForm(p => ({ ...p, cars: p.cars.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Thư bảo lãnh</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Đại lý..." value={grtFilter.dealer} onChange={e => setGrtFilter({ ...grtFilter, dealer: e.target.value })} />
              <input placeholder="Số BL..." value={grtFilter.grtNo} onChange={e => setGrtFilter({ ...grtFilter, grtNo: e.target.value })} />
              <button type="button" className="btn sm" onClick={loadGrts}>Tìm Bảo lãnh</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số BL</th><th>Số BL NH</th><th>Đại lý</th><th>Ngân hàng</th><th>Loại</th><th>Hết hạn</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {grtPager.slice.map(g => {
                    const leftDays = g.flagSettled === '1' ? null : daysUntil(g.dateExpired)
                    const expiring = leftDays !== null && leftDays <= 30
                    return (
                      <tr key={g.guaranteeNo} className="clickable" onClick={() => openGrtDetail(g)}>
                        <td className="mono"><b>{g.guaranteeNo}</b></td>
                        <td>{g.bankGuaranteeNo || '—'}</td>
                        <td>{g.dealerCode}</td>
                        <td>{g.bankCode}</td>
                        <td>{g.guaranteeType}</td>
                        <td>
                          <span>{fmtDate(g.dateExpired)}</span>
                          {expiring && <span className={`badge ${leftDays < 0 ? 'danger' : 'warning'}`} style={{ marginLeft: 4 }}>{leftDays < 0 ? `Quá hạn ${Math.abs(leftDays)}n` : `Còn ${leftDays}n`}</span>}
                        </td>
                        <td className="right">{fmtMoney(g.totalAmount)}</td>
                        <td>
                          <StatusBadge value={g.status} />
                          {g.flagSettled === '1' && <span className="badge info" style={{ marginLeft: 4 }}>Đã tất toán</span>}
                        </td>
                        <td className="row" onClick={e => e.stopPropagation()}>
                          <button type="button" className="btn xs ghost" onClick={() => openGrtDetail(g)}>Chi tiết</button>
                          {g.status === 'P' && <button type="button" className="btn xs success" onClick={() => doGrtAct(g, 'approve')}>Duyệt</button>}
                          {g.status === 'P' && <button type="button" className="btn xs danger" onClick={() => openGrtDetail(g)}>Từ chối</button>}
                        </td>
                      </tr>
                    )
                  })}
                  {grtPager.slice.length === 0 && <tr><td colSpan={9} className="muted center">Không có thư bảo lãnh phù hợp.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={grtPager.page} pageSize={grtPager.pageSize} total={grtPager.total} onPage={grtPager.setPage} onPageSize={grtPager.setPageSize} />
          </div>

          {grtDetail && (() => {
            const gh = grtDetail.header || {}
            const isPending = gh.status === 'P'
            const isApproved = gh.status === 'A'
            const isSettled = gh.flagSettled === '1'
            const leftDays = isSettled ? null : daysUntil(gh.dateExpired)
            const derivedWarning = Math.max(0, Number(grtTermActual || 0) - 3)
            const termInvalid = Number(gh.term || 0) < 3 || Number(grtTermActual || 0) < 3
            return (
              <Modal
                title={`Chi tiết Thư bảo lãnh: ${gh.guaranteeNo}`}
                size="wide"
                onClose={() => setGrtDetail(null)}
                footer={
                  <>
                    {isPending && (
                      <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                        <button type="button" className="btn sm success" disabled={termInvalid} onClick={() => doGrtAct(gh, 'approve', true, { termActualQ: grtTermActual })}>Duyệt Bảo lãnh</button>
                        <button type="button" className="btn sm danger" onClick={() => doGrtAct(gh, 'reject', true, { requireReason: true, remark: grtRejectReason })}>Từ chối BL</button>
                      </div>
                    )}
                    {isApproved && !isSettled && (
                      <div className="row" style={{ marginRight: 'auto' }}>
                        <button type="button" className="btn sm success" onClick={() => doGrtAct(gh, 'settle', true)}>Tất toán Bảo lãnh</button>
                      </div>
                    )}
                    <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Thư Bảo lãnh</button>
                    <button type="button" className="btn sm" onClick={() => setGrtDetail(null)}>Đóng</button>
                  </>
                }
              >
                <WorkflowStepper
                  steps={['Khởi tạo (P)', gh.status === 'R' ? 'Đã từ chối (R)' : 'Đã duyệt (A)', 'Tất toán Bảo lãnh']}
                  currentIdx={isSettled ? 2 : (isApproved || gh.status === 'R') ? 1 : 0}
                />
                <StatusTimeline
                  events={[
                    { label: 'Khởi tạo Thư bảo lãnh (P)', state: 'done', detail: `${fmtDate(gh.createdDate || gh.createdAt)} · ${gh.createdBy || 'system'}` },
                    {
                      label: gh.status === 'R' ? 'Từ chối phê duyệt (R)' : 'Phê duyệt & Kiểm tra Kỳ hạn (A)',
                      state: gh.status === 'R' ? 'err' : isApproved ? 'done' : 'active',
                      detail: isApproved
                        ? `${fmtDate(gh.approvedAt)}${gh.approvedBy ? ` · ${gh.approvedBy}` : ''} · Thực tế ${gh.termActual ?? gh.term}n (Cảnh báo ${gh.termWarning ?? Math.max(0, (gh.termActual ?? gh.term ?? 0) - 3)}n)`
                        : gh.status === 'R'
                          ? `${gh.approvedBy || ''} ${gh.remarkReject ? `· ${gh.remarkReject}` : ''}`
                          : `Kỳ hạn ĐK ${gh.term || 0}n >= 3n · Cảnh báo trước 3n`
                    },
                    {
                      label: 'Theo dõi Hạn mức & Hiệu lực',
                      state: leftDays !== null && leftDays < 0 ? 'err' : leftDays !== null && leftDays <= 30 ? 'active' : isApproved ? 'done' : 'wait',
                      detail: `Mở ${fmtDate(gh.dateOpen)} → Hết hạn ${fmtDate(gh.dateExpired)}${leftDays !== null ? (leftDays < 0 ? ` · QUÁ HẠN ${Math.abs(leftDays)} ngày` : ` · Còn ${leftDays} ngày`) : ''}`
                    },
                    {
                      label: 'Tất toán / Giải phóng BL',
                      state: isSettled ? 'done' : gh.status === 'R' ? 'err' : isApproved ? 'active' : 'wait',
                      detail: isSettled ? `Đã tất toán (${fmtDate(gh.settledAt || gh.dateEnd)})` : `Tổng ${(grtDetail.cars || []).length} xe · ${fmtMoney(gh.totalAmount)}`
                    },
                  ]}
                />

                {isPending && (
                  <div className="guard-box">
                    <div className="guard-title">Kiểm soát phê duyệt Bảo lãnh (Guardrails)</div>
                    <div className="form-grid" style={{ gridTemplateColumns: 'repeat(auto-fit,minmax(175px,1fr))', marginBottom: 8 }}>
                      <div>
                        <label>Kỳ hạn thực tế (TermActual &gt;= 3) *</label>
                        <input type="number" min="1" value={grtTermActual} onChange={e => setGrtTermActual(Number(e.target.value) || 0)} />
                      </div>
                      <div>
                        <label>Kỳ cảnh báo dẫn xuất (TermWarning)</label>
                        <input readOnly value={`${derivedWarning} ngày (TermActual - 3)`} />
                      </div>
                      <div>
                        <label>Lý do từ chối (khi bấm Từ chối)</label>
                        <input placeholder="Nhập lý do từ chối..." value={grtRejectReason} onChange={e => setGrtRejectReason(e.target.value)} />
                      </div>
                    </div>
                    {termInvalid && <div className="badge danger">Chặn duyệt: Cả kỳ hạn đăng ký ({gh.term || 0}n) và kỳ hạn thực tế ({grtTermActual}n) bắt buộc &gt;= 3 ngày.</div>}
                  </div>
                )}

                {isApproved && !isSettled && (
                  <div className="guard-box">
                    <div className="guard-title">
                      Checklist Hiệu lực &amp; Tất toán ({(grtDetail.cars || []).length} xe · {fmtMoney(gh.totalAmount)})
                    </div>
                    {leftDays !== null && leftDays <= 30 && (
                      <div className="badge warning" style={{ marginBottom: 8 }}>
                        {leftDays < 0 ? `Cảnh báo SLA: Thư bảo lãnh đã quá hạn ${Math.abs(leftDays)} ngày!` : `Cảnh báo SLA 30 ngày: Thư bảo lãnh sắp hết hạn (còn ${leftDays} ngày).`}
                      </div>
                    )}
                    <div className="row" style={{ flexWrap: 'wrap' }}>
                      <span className="muted" style={{ fontSize: 12 }}>Gia hạn ngày hết hạn theo lô VIN:</span>
                      <input type="date" style={{ width: 155 }} value={grtExtendDate} onChange={e => setGrtExtendDate(e.target.value)} />
                      <button type="button" className="btn xs ghost" onClick={extendGrtExpiry}>Cập nhật ngày hết hạn</button>
                    </div>
                  </div>
                )}

                <div className="dl">
                  <div className="dl-item"><span className="k">Số BL</span><span className="v mono">{gh.guaranteeNo}</span></div>
                  <div className="dl-item"><span className="k">Số BL NH</span><span className="v">{gh.bankGuaranteeNo || '—'}</span></div>
                  <div className="dl-item"><span className="k">Đại lý</span><span className="v">{gh.dealerCode}</span></div>
                  <div className="dl-item"><span className="k">Ngân hàng</span><span className="v">{gh.bankCode}</span></div>
                  <div className="dl-item"><span className="k">Kỳ hạn / Thực tế</span><span className="v">{gh.term ? `${gh.term}n` : '—'} / {gh.termActual ? `${gh.termActual}n` : '—'}</span></div>
                  <div className="dl-item"><span className="k">Ngày hết hạn</span><span className="v">{fmtDate(gh.dateExpired)}</span></div>
                  <div className="dl-item"><span className="k">Tổng tiền / Phí</span><span className="v">{fmtMoney(gh.totalAmount)}{gh.fee ? ` · Phí ${fmtMoney(gh.fee)}` : ''}</span></div>
                  <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={gh.status} /></span></div>
                </div>
                <div className="table-wrap">
                  <table>
                    <thead><tr><th>VIN</th><th>Giá trị BL</th><th>% BL</th><th>Hết hạn VIN</th><th>Trạng thái</th></tr></thead>
                    <tbody>
                      {(grtDetail.cars || []).map((c, i) => (
                        <tr key={i}>
                          <td className="mono">{c.vin || c.vIN}</td>
                          <td className="right">{fmtMoney(c.grtValue)}</td>
                          <td>{c.grtPercent}%</td>
                          <td>{fmtDate(c.dateExpired)}</td>
                          <td><StatusBadge value={c.guaranteeDetailStatus || 'P'} /></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </Modal>
            )
          })()}
        </>
      )}

      {tab === 'mort' && (
        <>
          <form className="card" onSubmit={saveMort}>
            <div className="section-h"><span>Đăng ký Xe thế chấp tại Ngân hàng</span></div>
            <div className="form-grid">
              <PickerField label="Số khung VIN" type="allVin" value={mortForm.vin} onChange={v => setMortForm({ ...mortForm, vin: v })} onPickRow={r => setMortForm(p => ({ ...p, vin: r.vin || '', modelCode: r.modelCode || p.modelCode, dealerCode: r.dealerCode || p.dealerCode }))} required />
              <PickerField label="Đại lý" type="dealer" value={mortForm.dealerCode} onChange={v => setMortForm({ ...mortForm, dealerCode: v })} required />
              <PickerField label="Model" type="model" value={mortForm.modelCode} onChange={v => setMortForm({ ...mortForm, modelCode: v })} />
              <PickerField label="Ngân hàng thế chấp" type="bank" value={mortForm.mortageBankCode} onChange={v => setMortForm({ ...mortForm, mortageBankCode: v, bankCode: v })} required />
              <div><label>Loại bảo lãnh</label><select value={mortForm.guaranteeType} onChange={e => setMortForm({ ...mortForm, guaranteeType: e.target.value })}><option value="BL">BL — Bảo lãnh</option><option value="LCTC">LCTC — LC trả chậm</option><option value="LCUP">LCUP — LC Upas</option><option value="EPLC">EPLC — EPLC</option></select></div>
              <div><label>Phạm vi giao</label><select value={mortForm.deliveryRangeType} onChange={e => setMortForm({ ...mortForm, deliveryRangeType: e.target.value })}><option value="DlvImmediate">Giao ngay</option><option value="DlvThisWeek">Trong tuần</option><option value="DlvNextWeek">Tuần tới</option></select></div>
            </div>
            <button type="submit" className="btn">Lưu Thế chấp</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="VIN..." value={mortFilter.vin} onChange={e => setMortFilter({ ...mortFilter, vin: e.target.value })} />
              <input placeholder="Đại lý..." value={mortFilter.dealer} onChange={e => setMortFilter({ ...mortFilter, dealer: e.target.value })} />
              <button type="button" className="btn sm" onClick={loadMorts}>Lọc Thế chấp</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>VIN</th><th>Đại lý</th><th>Model</th><th>NH thế chấp</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {mortPager.slice.map(m => (
                    <tr key={m.vin} className="clickable" onClick={() => setMortDetail(m)}>
                      <td className="mono"><b>{m.vin}</b></td>
                      <td>{m.dealerCode}</td>
                      <td>{m.modelCode || '—'}</td>
                      <td>{m.mortageBankCode || m.bankCode || '—'}</td>
                      <td><span className={`badge ${m.flagActive === '1' ? 'warning' : 'success'}`}>{m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp'}</span></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => setMortDetail(m)}>Chi tiết</button>
                        <button type="button" className="btn xs success" onClick={() => toggleMort(m.vin)}>{m.flagActive === '1' ? 'Giải chấp' : 'Thế chấp lại'}</button>
                      </td>
                    </tr>
                  ))}
                  {mortPager.slice.length === 0 && <tr><td colSpan={6} className="muted center">Không có hồ sơ thế chấp.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={mortPager.page} pageSize={mortPager.pageSize} total={mortPager.total} onPage={mortPager.setPage} onPageSize={mortPager.setPageSize} />
          </div>

          {mortDetail && (
            <Modal
              title={`Hồ sơ Thế chấp xe: ${mortDetail.vin}`}
              size="wide"
              onClose={() => setMortDetail(null)}
              footer={
                <>
                  <button type="button" className={`btn sm ${mortDetail.flagActive === '1' ? 'success' : 'warning'}`} style={{ marginRight: 'auto' }} onClick={() => toggleMort(mortDetail.vin, true)}>
                    {mortDetail.flagActive === '1' ? 'Xác nhận Giải chấp xe' : 'Đánh dấu Thế chấp lại'}
                  </button>
                  <button type="button" className="btn sm" onClick={() => setMortDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Đang thế chấp NH', 'Đã giải chấp']}
                currentIdx={mortDetail.flagActive === '1' ? 0 : 1}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{mortDetail.vin}</span></div>
                <div className="dl-item"><span className="k">Mã xe (CarId)</span><span className="v mono">{mortDetail.carId || '—'}</span></div>
                <div className="dl-item"><span className="k">Số đơn SO</span><span className="v mono">{mortDetail.soCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{mortDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Model xe</span><span className="v">{mortDetail.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">NH thế chấp</span><span className="v">{mortDetail.mortageBankCode || mortDetail.bankCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Loại bảo lãnh</span><span className="v">{mortDetail.guaranteeType || '—'}</span></div>
                <div className="dl-item"><span className="k">Phạm vi giao</span><span className="v">{mortDetail.deliveryRangeType || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><span className={`badge ${mortDetail.flagActive === '1' ? 'warning' : 'success'}`}>{mortDetail.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp'}</span></span></div>
              </div>
            </Modal>
          )}
        </>
      )}

      {tab === 'vat' && (
        <>
          <form className="card" onSubmit={createVat}>
            <div className="section-h">
              <span>Lập Hóa đơn VAT HTC</span>
              <button type="button" className="btn xs ghost" onClick={() => setVatForm(p => ({ ...p, cars: [...p.cars, { vin: '', modelCode: '', engineNo: '', brandName: 'HYUNDAI', invoiceNoFactory: '', htcUnitPrice: 650000000 }] }))}>+ Thêm xe</button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={vatForm.dealerCode} onChange={v => setVatForm({ ...vatForm, dealerCode: v })} required />
              <div><label>Ký hiệu HĐ *</label><input value={vatForm.invoiceIDCode} onChange={e => setVatForm({ ...vatForm, invoiceIDCode: e.target.value })} required /></div>
              <PickerField label="Ngân hàng" type="bank" value={vatForm.bankCode} onChange={v => setVatForm({ ...vatForm, bankCode: v })} />
              <div><label>VAT (%)</label><input type="number" value={vatForm.vat} onChange={e => setVatForm({ ...vatForm, vat: e.target.value })} /></div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>VIN *</th><th>Model</th><th>Số máy</th><th>Đơn giá HTC</th><th></th></tr></thead>
                <tbody>
                  {vatForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="allVin" value={c.vin} onChange={v => { const cs = [...vatForm.cars]; cs[idx].vin = v; setVatForm({ ...vatForm, cars: cs }) }} onPickRow={r => { const cs = [...vatForm.cars]; cs[idx].vin = r.vin || ''; cs[idx].modelCode = r.modelCode || ''; cs[idx].engineNo = r.engineNo || ''; setVatForm(p => ({ ...p, dealerCode: p.dealerCode || r.dealerCode || '', cars: cs })) }} /></td>
                      <td><input value={c.modelCode} onChange={e => { const cs = [...vatForm.cars]; cs[idx].modelCode = e.target.value; setVatForm({ ...vatForm, cars: cs }) }} style={{ width: 90 }} /></td>
                      <td><input value={c.engineNo} onChange={e => { const cs = [...vatForm.cars]; cs[idx].engineNo = e.target.value; setVatForm({ ...vatForm, cars: cs }) }} style={{ width: 110 }} /></td>
                      <td><input type="number" value={c.htcUnitPrice} onChange={e => { const cs = [...vatForm.cars]; cs[idx].htcUnitPrice = e.target.value; setVatForm({ ...vatForm, cars: cs }) }} style={{ width: 120 }} /></td>
                      <td>{vatForm.cars.length > 1 && <button type="button" className="btn xs danger" onClick={() => setVatForm(p => ({ ...p, cars: p.cars.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Hóa đơn VAT</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Đại lý..." value={vatFilter.dealer} onChange={e => setVatFilter({ ...vatFilter, dealer: e.target.value })} />
              <button type="button" className="btn sm" onClick={loadVats}>Tìm HĐ VAT</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã HĐ VAT</th><th>Đại lý</th><th>Ký hiệu</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {vatPager.slice.map(v => (
                    <tr key={v.htcInvoiceCode} className="clickable" onClick={() => openVatDetail(v)}>
                      <td className="mono"><b>{v.htcInvoiceCode}</b></td>
                      <td>{v.dealerCode}</td>
                      <td>{v.invoiceIDCode}</td>
                      <td className="right">{fmtMoney(v.totalAmount)}</td>
                      <td><StatusBadge value={v.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openVatDetail(v)}>Chi tiết</button>
                        {v.status === 'P' && <button type="button" className="btn xs success" onClick={() => doVatAct(v.htcInvoiceCode, 'approve')}>Duyệt</button>}
                      </td>
                    </tr>
                  ))}
                  {vatPager.slice.length === 0 && <tr><td colSpan={6} className="muted center">Không có hóa đơn VAT phù hợp.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={vatPager.page} pageSize={vatPager.pageSize} total={vatPager.total} onPage={vatPager.setPage} onPageSize={vatPager.setPageSize} />
          </div>

          {vatDetail && (
            <Modal
              title={`Chi tiết Hóa đơn VAT: ${vatDetail.header?.htcInvoiceCode}`}
              size="wide"
              onClose={() => setVatDetail(null)}
              footer={
                <>
                  {(vatDetail.header?.status === 'P' || vatDetail.header?.vatHTCStatus === 'P') && (
                    <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                      <button type="button" className="btn sm success" onClick={() => doVatAct(vatDetail.header.htcInvoiceCode, 'approve', null, true)}>Duyệt & Phát hành</button>
                      <input
                        style={{ width: 170 }}
                        placeholder="Lý do từ chối..."
                        value={vatReason}
                        onChange={e => setVatReason(e.target.value)}
                      />
                      <button type="button" className="btn sm danger" onClick={() => doVatAct(vatDetail.header.htcInvoiceCode, 'reject', null, true)}>Từ chối</button>
                    </div>
                  )}
                  {(vatDetail.header?.status === 'F' || vatDetail.header?.vatHTCStatus === 'F') && (
                    <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                      <input
                        style={{ width: 170 }}
                        placeholder="Lý do hủy duyệt..."
                        value={vatReason}
                        onChange={e => setVatReason(e.target.value)}
                      />
                      <button type="button" className="btn sm danger" onClick={() => doVatAct(vatDetail.header.htcInvoiceCode, 'unapprove', null, true)}>Hủy duyệt</button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Hóa đơn</button>
                  <button type="button" className="btn sm" onClick={() => setVatDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Chờ duyệt (P)', 'Đã duyệt / Phát hành (F)']}
                currentIdx={(vatDetail.header?.status === 'F' || vatDetail.header?.vatHTCStatus === 'F') ? 1 : 0}
              />
              <StatusTimeline
                events={[
                  { label: 'Khởi tạo Hóa đơn VAT (P)', state: 'done', detail: `${vatDetail.header?.htcInvoiceCode} · ĐL ${vatDetail.header?.dealerCode}` },
                  { label: 'Gán số hóa đơn chính thức', state: vatDetail.header?.htcInvoiceNo ? 'done' : 'active', detail: vatDetail.header?.htcInvoiceNo ? `Số HĐ ${vatDetail.header.htcInvoiceNo}` : 'Chưa gán số HĐ (>= 7 ký tự số)' },
                  { label: 'Duyệt & Phát hành (F)', state: (vatDetail.header?.status === 'F' || vatDetail.header?.vatHTCStatus === 'F') ? 'done' : vatDetail.header?.status === 'R' ? 'err' : 'wait', detail: (vatDetail.header?.status === 'F' || vatDetail.header?.vatHTCStatus === 'F') ? 'Đã phát hành' : 'Chờ duyệt' },
                ]}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Mã HĐ VAT</span><span className="v mono">{vatDetail.header?.htcInvoiceCode}</span></div>
                <div className="dl-item"><span className="k">Số hóa đơn</span><span className="v mono">{vatDetail.header?.htcInvoiceNo || 'Chưa gán số'}</span></div>
                <div className="dl-item"><span className="k">Ký hiệu HĐ</span><span className="v">{vatDetail.header?.invoiceIDCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{vatDetail.header?.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(vatDetail.header?.totalAmount)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={vatDetail.header?.status || vatDetail.header?.vatHTCStatus} /></span></div>
              </div>
              {(vatDetail.header?.status === 'P' || vatDetail.header?.vatHTCStatus === 'P') && (
                <div className="card" style={{ background: '#f8fafc', padding: 12, marginBottom: 12 }}>
                  <div className="row" style={{ flexWrap: 'wrap' }}>
                    <input
                      style={{ width: 160 }}
                      placeholder="Số HĐ (>=7 số)"
                      value={vatAssignNo.htcInvoiceNo}
                      onChange={e => setVatAssignNo({ ...vatAssignNo, htcInvoiceNo: e.target.value })}
                    />
                    <input
                      type="date"
                      style={{ width: 155 }}
                      value={vatAssignNo.htcInvoiceDate}
                      onChange={e => setVatAssignNo({ ...vatAssignNo, htcInvoiceDate: e.target.value })}
                    />
                    <button
                      type="button"
                      className="btn sm ghost"
                      onClick={() => doVatAct(vatDetail.header.htcInvoiceCode, 'invoiceno', {
                        htcInvoiceNo: vatAssignNo.htcInvoiceNo,
                        htcInvoiceDate: vatAssignNo.htcInvoiceDate,
                        invoiceIDCode: vatDetail.header?.invoiceIDCode || '1C24THT'
                      }, true)}
                    >
                      Gán số hóa đơn
                    </button>
                  </div>
                </div>
              )}
              <div className="table-wrap">
                <table>
                  <thead><tr><th>VIN</th><th>Model</th><th>Spec</th><th>Số máy</th><th>Đơn giá HTC</th><th>Trạng thái</th></tr></thead>
                  <tbody>
                    {(vatDetail.cars || []).map((c, i) => (
                      <tr key={i}>
                        <td className="mono">{c.vin || c.vIN}</td>
                        <td>{c.modelCode || '—'}</td>
                        <td>{c.specCode || '—'}</td>
                        <td className="mono">{c.engineNo || '—'}</td>
                        <td className="right">{fmtMoney(c.htcUnitPrice)}</td>
                        <td><StatusBadge value={c.htcStatusDetail || 'P'} /></td>
                      </tr>
                    ))}
                    {(vatDetail.cars || []).length === 0 && <tr><td colSpan={6} className="muted center">Không có xe chi tiết.</td></tr>}
                  </tbody>
                </table>
              </div>
            </Modal>
          )}
        </>
      )}

      {tab === 'screens' && <ScreenListPanel screens={FIN_SCREENS} title="Danh mục màn hình Tài chính & Bảo lãnh" />}
    </div>
  )
}
