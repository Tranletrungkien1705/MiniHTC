import React, { useEffect, useState } from 'react'
import { addDaysIso, api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useQueryTab } from '../components/UiKit'
import { Icon, WorkflowStepper } from '../components/EnterprisePrimitives'

const FIN_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'finance')

export default function FinanceModulePage() {
  const [tab, setTab] = useQueryTab('pm', ['pm', 'grt', 'mort', 'vat', 'screens'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')

  // 1. BankPM
  const [pms, setPms] = useState([])
  const [pmDetail, setPmDetail] = useState(null)
  const [pmFilter, setPmFilter] = useState({ dealer: '', pmNo: '', status: '' })
  const [pmForm, setPmForm] = useState({
    dealerCode: '', bankPaymentNo: '', bankCodeSend: '', bankCodeReceive: '', funds: 'VONDAILY',
    cars: [{ vin: '', modelCode: '', dlrCtrNo: '', unitPriceActual: 650000000, amountCurrent: 650000000, percentCurrent: 100, guaranteeNo: '' }]
  })

  // 2. BankGrt
  const [grts, setGrts] = useState([])
  const [grtDetail, setGrtDetail] = useState(null)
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

  const loadPms = async () => { try { const r = await api.bankPms(pmFilter); setPms(r.items); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] } }
  const loadGrts = async () => { try { const r = await api.bankGrts(grtFilter); setGrts(r.items); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] } }
  const loadMorts = async () => { try { const r = await api.bankMortages(mortFilter); setMorts(r.items); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] } }
  const loadVats = async () => { try { const r = await api.vatInvoices(vatFilter); setVats(r.items); return r.items } catch (e) { setMsg({ ok: false, text: e.message }); return [] } }

  const openPmDetail = async (p) => {
    try {
      const d = await api.bankPmCars(p.paymentNo)
      setPmDetail({ header: p, cars: d.cars || d.items || [] })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doPmAct = async (paymentNo, act, refreshDetail = false) => {
    try {
      await api.bankPmAction(paymentNo, act, {})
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
      setGrtDetail({ header: g, cars: d.cars || d.items || [] })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doGrtAct = async (g, act, refreshDetail = false) => {
    try {
      const params = act === 'approve' ? { termActualQ: g.term || 45 } : {}
      await api.bankGrtAction(g.guaranteeNo, act, params)
      setMsg({ ok: true, text: `Đã cập nhật bảo lãnh ${g.guaranteeNo}` })
      const items = await loadGrts()
      if (refreshDetail) {
        const fresh = items.find(x => x.guaranteeNo === g.guaranteeNo)
        if (fresh) await openGrtDetail(fresh)
      }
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
    if (tab === 'pm') loadPms()
    else if (tab === 'grt') loadGrts()
    else if (tab === 'mort') loadMorts()
    else if (tab === 'vat') loadVats()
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

  const buildFinanceExportPayload = () => {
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
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    try {
      const payload = buildFinanceExportPayload()
      if (kind === 'xlsx') await exportTableXlsx(payload)
      else await exportTablePdf(payload)
      setMsg({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'}: ${payload.title}.` })
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể kết xuất dữ liệu.' })
    } finally {
      setExportBusy('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Tài chính & Bảo lãnh Ngân hàng"
        subtitle="Phiếu thanh toán, Bảo lãnh ngân hàng, Thế chấp / Giải chấp và Hóa đơn VAT"
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'Tải PDF'}
            </button>
          </div>
        }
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
                  {pms.map(p => (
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
                        {p.paymentStatus === 'A' && p.pmtBakingStatus !== '1' && <button type="button" className="btn xs" onClick={() => doPmAct(p.paymentNo, 'confirm')}>Xác nhận</button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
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
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doPmAct(pmDetail.header.paymentNo, 'confirm', true)}>Xác nhận đẩy Ngân hàng</button>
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
                <thead><tr><th>Số BL</th><th>Số BL NH</th><th>Đại lý</th><th>Ngân hàng</th><th>Loại</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {grts.map(g => (
                    <tr key={g.guaranteeNo} className="clickable" onClick={() => openGrtDetail(g)}>
                      <td className="mono"><b>{g.guaranteeNo}</b></td>
                      <td>{g.bankGuaranteeNo || '—'}</td>
                      <td>{g.dealerCode}</td>
                      <td>{g.bankCode}</td>
                      <td>{g.guaranteeType}</td>
                      <td className="right">{fmtMoney(g.totalAmount)}</td>
                      <td><StatusBadge value={g.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openGrtDetail(g)}>Chi tiết</button>
                        {g.status === 'P' && <button type="button" className="btn xs success" onClick={() => doGrtAct(g, 'approve')}>Duyệt</button>}
                        {g.status === 'P' && <button type="button" className="btn xs danger" onClick={() => doGrtAct(g, 'reject')}>Từ chối</button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>

          {grtDetail && (
            <Modal
              title={`Chi tiết Thư bảo lãnh: ${grtDetail.header?.guaranteeNo}`}
              size="wide"
              onClose={() => setGrtDetail(null)}
              footer={
                <>
                  {grtDetail.header?.status === 'P' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doGrtAct(grtDetail.header, 'approve', true)}>Duyệt Bảo lãnh</button>
                      <button type="button" className="btn sm danger" onClick={() => doGrtAct(grtDetail.header, 'reject', true)}>Từ chối</button>
                    </div>
                  )}
                  {grtDetail.header?.status === 'A' && grtDetail.header?.flagSettled !== '1' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doGrtAct(grtDetail.header, 'settle', true)}>Tất toán Bảo lãnh</button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Thư Bảo lãnh</button>
                  <button type="button" className="btn sm" onClick={() => setGrtDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Khởi tạo (P)', 'Đã duyệt (A)', 'Tất toán']}
                currentIdx={grtDetail.header?.flagSettled === '1' ? 2 : grtDetail.header?.status === 'A' ? 1 : 0}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Số BL</span><span className="v mono">{grtDetail.header?.guaranteeNo}</span></div>
                <div className="dl-item"><span className="k">Số BL NH</span><span className="v">{grtDetail.header?.bankGuaranteeNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{grtDetail.header?.dealerCode}</span></div>
                <div className="dl-item"><span className="k">Ngân hàng</span><span className="v">{grtDetail.header?.bankCode}</span></div>
                <div className="dl-item"><span className="k">Kỳ hạn</span><span className="v">{grtDetail.header?.term ? `${grtDetail.header.term} ngày` : '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(grtDetail.header?.totalAmount)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={grtDetail.header?.status} /></span></div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>VIN</th><th>Giá trị BL</th><th>% BL</th><th>Trạng thái</th></tr></thead>
                  <tbody>
                    {(grtDetail.cars || []).map((c, i) => (
                      <tr key={i}><td className="mono">{c.vin || c.vIN}</td><td className="right">{fmtMoney(c.grtValue)}</td><td>{c.grtPercent}%</td><td><StatusBadge value={c.guaranteeDetailStatus || 'P'} /></td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Modal>
          )}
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
                  {morts.map(m => (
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
                </tbody>
              </table>
            </div>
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
                  {vats.map(v => (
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
                </tbody>
              </table>
            </div>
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
