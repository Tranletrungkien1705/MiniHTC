import React, { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { addDaysIso, api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Pager, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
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
  const nav = useNavigate()
  const [tab, setTab] = useQueryTab('pm', ['pm', 'grt', 'mort', 'vat', 'screens'])
  const [msg, setMsg] = useState(null)

  // 1. BankPM
  const [pms, setPms] = useState([])
  const [pmFilter, setPmFilter] = useState({ dealer: '', pmNo: '', status: '' })
  const [pmForm, setPmForm] = useState({
    dealerCode: '', bankPaymentNo: '', bankCodeSend: '', bankCodeReceive: '', funds: 'VONDAILY',
    cars: [{ vin: '', modelCode: '', dlrCtrNo: '', unitPriceActual: 650000000, amountCurrent: 650000000, percentCurrent: 100, guaranteeNo: '' }]
  })

  // 2. BankGrt
  const [grts, setGrts] = useState([])
  const [grtFilter, setGrtFilter] = useState({ dealer: '', bank: '', grtNo: '', status: '' })
  const [grtForm, setGrtForm] = useState({
    dealerCode: '', bankCode: '', bankGuaranteeNo: '', guaranteeType: 'BL', term: 45,
    dateOpen: todayIso(), dateExpired: addDaysIso(45),
    cars: [{ vin: '', grtValue: 500000000, grtPercent: 80, discountValue: 0, discountPercent: 0 }]
  })

  // 3. BankMortage
  const [morts, setMorts] = useState([])
  const [mortFilter, setMortFilter] = useState({ dealer: '', bank: '', vin: '' })
  const [mortForm, setMortForm] = useState({
    vin: '', carId: '', soCode: '', dealerCode: '', modelCode: '',
    mortageBankCode: '', bankCode: '', guaranteeType: 'BL', deliveryRangeType: 'DlvImmediate'
  })

  // 4. VAT Invoices
  const [vats, setVats] = useState([])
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

  const openPmDetail = (p) => {
    if (p?.paymentNo) nav(`/mod/finance/pm/${encodeURIComponent(p.paymentNo)}`)
  }

  const doPmAct = async (paymentNo, act, body = {}) => {
    try {
      await api.bankPmAction(paymentNo, act, body)
      setMsg({ ok: true, text: `Đã cập nhật phiếu thanh toán ${paymentNo}` })
      await loadPms()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openGrtDetail = (g) => {
    if (g?.guaranteeNo) nav(`/mod/finance/grt/${encodeURIComponent(g.guaranteeNo)}`)
  }

  const doGrtAct = async (g, act, custom = {}) => {
    try {
      if (act === 'approve') {
        const regTerm = Number(g.term || 0)
        const actTerm = Number(custom.termActualQ ?? g.termActual ?? g.term ?? 45)
        if (regTerm < 3) {
          setMsg({ ok: false, text: `Guardrail: Kỳ hạn đăng ký phải >= 3 ngày (đang là ${regTerm}).` })
          return
        }
        if (actTerm < 3) {
          setMsg({ ok: false, text: `Guardrail: Kỳ hạn thực tế phải >= 3 ngày (đang là ${actTerm}).` })
          return
        }
      }
      const params = act === 'approve' ? { termActualQ: Number(custom.termActualQ ?? g.termActual ?? g.term ?? 45) } : {}
      await api.bankGrtAction(g.guaranteeNo, act, params)
      setMsg({ ok: true, text: `Đã cập nhật bảo lãnh ${g.guaranteeNo} (${act})` })
      await loadGrts()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openMortDetail = (m) => {
    if (m?.vin) nav(`/mod/finance/mort/${encodeURIComponent(m.vin)}`)
  }

  const toggleMort = async (vin) => {
    try {
      await api.bankMortageToggle(vin)
      setMsg({ ok: true, text: `Đã đổi trạng thái thế chấp xe ${vin}` })
      await loadMorts()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openVatDetail = (v) => {
    if (v?.htcInvoiceCode) nav(`/mod/finance/vat/${encodeURIComponent(v.htcInvoiceCode)}`)
  }

  const doVatAct = async (code, act, body = null) => {
    try {
      await api.vatInvoiceAction(code, act, body)
      setMsg({ ok: true, text: `Đã cập nhật Hóa đơn VAT ${code}` })
      await loadVats()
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
      const r = await api.vatInvoiceCreate({ ...vatForm, vat: vatForm.vat === '' ? 10 : Number(vatForm.vat), invoiceIDType: 'HTC', cars })
      setMsg({ ok: true, text: `Đã tạo Hóa đơn VAT ${r.htcInvoiceCode}` })
      loadVats()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const buildFinanceExportPayload = useCallback(() => {
    if (tab === 'pm') {
      return {
        title: 'Danh sách Phiếu Thanh toán Ngân hàng',
        subtitle: `Tổng số ${pms.length} phiếu thanh toán`,
        sheetName: 'ThanhToanNH',
        columns: ['Số PM', 'Đại lý', 'NH nhận', 'Tổng tiền', 'Trạng thái', 'Ngày tạo'],
        rows: pms.map(p => [p.paymentNo || '', p.dealerCode || '', p.bankCodeReceive || '—', fmtMoney(p.totalAmount), p.paymentStatus || '', fmtDate(p.createdDate || p.createdAt)]),
      }
    }
    if (tab === 'grt') {
      return {
        title: 'Danh sách Thư Bảo lãnh Ngân hàng',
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
        rows: vats.map(v => [v.htcInvoiceCode || '', v.dealerCode || '', v.invoiceIDCode || '', fmtMoney(v.totalValPmt ?? v.totalValInvoice ?? v.totalPrice ?? v.totalAmount), v.vatHTCStatus ?? v.status ?? '']),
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
    title: tab === 'pm' ? 'Thanh toán Ngân hàng' : tab === 'grt' ? 'Bảo lãnh Ngân hàng' : tab === 'mort' ? 'Thế chấp & Giải chấp Xe' : tab === 'vat' ? 'Hóa đơn VAT HTC' : 'Danh mục Màn hình Tài chính',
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
          { key: 'pm', label: 'Thanh toán NH', count: pms.length },
          { key: 'grt', label: 'Bảo lãnh NH', count: grts.length },
          { key: 'mort', label: 'Thế chấp & Giải chấp', count: morts.length },
          { key: 'vat', label: 'Hóa đơn VAT HTC', count: vats.length },
          { key: 'screens', label: 'Danh mục màn Tài chính', count: FIN_SCREENS.length },
        ]}
      />

      {tab === 'pm' && (
        <>
          <form className="card" onSubmit={createPm}>
            <div className="section-h">
              <span>Lập Phiếu thanh toán Ngân hàng</span>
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
                <thead><tr><th>VIN *</th><th>Số HĐ ĐL *</th><th>Model</th><th>Số tiền TT</th><th>Số BL</th><th></th></tr></thead>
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
              <table data-no-row-detail="true">
                <thead><tr><th>Số PM</th><th>Đại lý</th><th>NH nhận</th><th>Tổng tiền</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {pmPager.slice.map(p => (
                    <tr key={p.paymentNo} data-no-row-detail="true" className="clickable" onClick={() => openPmDetail(p)}>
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
        </>
      )}

      {tab === 'grt' && (
        <>
          <form className="card" onSubmit={createGrt}>
            <div className="section-h">
              <span>Đăng ký Thư bảo lãnh Ngân hàng</span>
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
              <table data-no-row-detail="true">
                <thead><tr><th>Số BL</th><th>Số BL NH</th><th>Đại lý</th><th>Ngân hàng</th><th>Loại</th><th>Hết hạn</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {grtPager.slice.map(g => {
                    const leftDays = g.flagSettled === '1' ? null : daysUntil(g.dateExpired)
                    const expiring = leftDays !== null && leftDays <= 30
                    return (
                      <tr key={g.guaranteeNo} data-no-row-detail="true" className="clickable" onClick={() => openGrtDetail(g)}>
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
              <table data-no-row-detail="true">
                <thead><tr><th>VIN</th><th>Đại lý</th><th>Model</th><th>NH thế chấp</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {mortPager.slice.map(m => (
                    <tr key={m.vin} data-no-row-detail="true" className="clickable" onClick={() => openMortDetail(m)}>
                      <td className="mono"><b>{m.vin}</b></td>
                      <td>{m.dealerCode}</td>
                      <td>{m.modelCode || '—'}</td>
                      <td>{m.mortageBankCode || m.bankCode || '—'}</td>
                      <td><span className={`badge ${m.flagActive === '1' ? 'warning' : 'success'}`}>{m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp'}</span></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openMortDetail(m)}>Chi tiết</button>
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
              <table data-no-row-detail="true">
                <thead><tr><th>Mã HĐ VAT</th><th>Đại lý</th><th>Ký hiệu</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {vatPager.slice.map(v => {
                    const vatTotal = v.totalValPmt ?? v.totalValInvoice ?? v.totalPrice ?? v.totalAmount
                    const vatStatus = v.vatHTCStatus ?? v.status
                    return (
                    <tr key={v.htcInvoiceCode} data-no-row-detail="true" className="clickable" onClick={() => openVatDetail(v)}>
                      <td className="mono"><b>{v.htcInvoiceCode}</b></td>
                      <td>{v.dealerCode}</td>
                      <td>{v.invoiceIDCode}</td>
                      <td className="right">{fmtMoney(vatTotal)}</td>
                      <td><StatusBadge value={vatStatus} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openVatDetail(v)}>Chi tiết</button>
                        {vatStatus === 'P' && <button type="button" className="btn xs success" onClick={() => doVatAct(v.htcInvoiceCode, 'approve')}>Duyệt</button>}
                      </td>
                    </tr>
                    )
                  })}
                  {vatPager.slice.length === 0 && <tr><td colSpan={6} className="muted center">Không có hóa đơn VAT phù hợp.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={vatPager.page} pageSize={vatPager.pageSize} total={vatPager.total} onPage={vatPager.setPage} onPageSize={vatPager.setPageSize} />
          </div>
        </>
      )}

      {tab === 'screens' && <ScreenListPanel screens={FIN_SCREENS} title="Danh mục màn hình Tài chính & Bảo lãnh" />}
    </div>
  )
}
