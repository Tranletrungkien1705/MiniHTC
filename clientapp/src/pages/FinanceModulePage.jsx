import React, { useEffect, useState } from 'react'
import { addDaysIso, api, fmtDate, fmtMoney, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, Modal, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useQueryTab } from '../components/UiKit'
import { Icon, WorkflowStepper } from '../components/EnterprisePrimitives'

const FIN_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'finance')

export default function FinanceModulePage() {
  const [tab, setTab] = useQueryTab('pm', ['pm', 'grt', 'mort', 'vat', 'screens'])
  const [msg, setMsg] = useState(null)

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

  const loadPms = async () => { try { setPms((await api.bankPms(pmFilter)).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }
  const loadGrts = async () => { try { setGrts((await api.bankGrts(grtFilter)).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }
  const loadMorts = async () => { try { setMorts((await api.bankMortages(mortFilter)).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }
  const loadVats = async () => { try { setVats((await api.vatInvoices(vatFilter)).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }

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

  return (
    <div>
      <PageHeader
        title="Tài chính & Bảo lãnh Ngân hàng (Finance)"
        subtitle="Phiếu thanh toán (BankPM), Bảo lãnh NH (BankGrt), Thế chấp/Giải chấp, Hóa đơn VAT HTC & 86 màn fin_*.html"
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
          { key: 'screens', label: '86 màn Tài chính', count: FIN_SCREENS.length },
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
                    <tr key={p.paymentNo}>
                      <td className="mono"><b>{p.paymentNo}</b></td>
                      <td>{p.dealerCode}</td>
                      <td>{p.bankCodeReceive || '—'}</td>
                      <td className="right">{fmtMoney(p.totalAmount)}</td>
                      <td><StatusBadge value={p.paymentStatus} /></td>
                      <td>{fmtDate(p.createdDate)}</td>
                      <td className="row">
                        <button type="button" className="btn xs ghost" onClick={async () => { try { const d = await api.bankPmCars(p.paymentNo); setPmDetail({ header: p, cars: d.cars || d.items || [] }) } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Chi tiết</button>
                        {p.paymentStatus === 'P' && <button type="button" className="btn xs success" onClick={async () => { try { await api.bankPmAction(p.paymentNo, 'approve', {}); loadPms() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Duyệt</button>}
                        {p.paymentStatus === 'A' && <button type="button" className="btn xs" onClick={async () => { try { await api.bankPmAction(p.paymentNo, 'confirm', {}); loadPms() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Xác nhận</button>}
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
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{pmDetail.header?.dealerCode}</span></div>
                <div className="dl-item"><span className="k">NH Nhận</span><span className="v">{pmDetail.header?.bankCodeReceive || '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(pmDetail.header?.totalAmount)}</span></div>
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
                      <td><PickerField type="availVin" value={c.vin} onChange={v => { const cs = [...grtForm.cars]; cs[idx].vin = v; setGrtForm({ ...grtForm, cars: cs }) }} /></td>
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
                    <tr key={g.guaranteeNo}>
                      <td className="mono"><b>{g.guaranteeNo}</b></td>
                      <td>{g.bankGuaranteeNo || '—'}</td>
                      <td>{g.dealerCode}</td>
                      <td>{g.bankCode}</td>
                      <td>{g.guaranteeType}</td>
                      <td className="right">{fmtMoney(g.totalAmount)}</td>
                      <td><StatusBadge value={g.status} /></td>
                      <td className="row">
                        <button type="button" className="btn xs ghost" onClick={async () => { try { const d = await api.bankGrtCars(g.guaranteeNo); setGrtDetail({ header: g, cars: d.cars || d.items || [] }) } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Chi tiết</button>
                        {g.status === 'P' && <button type="button" className="btn xs success" onClick={async () => { try { await api.bankGrtAction(g.guaranteeNo, 'approve', { termActualQ: g.term || 45 }); setMsg({ ok: true, text: `Đã duyệt ${g.guaranteeNo}` }); loadGrts() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Duyệt</button>}
                        {g.status === 'P' && <button type="button" className="btn xs danger" onClick={async () => { try { await api.bankGrtAction(g.guaranteeNo, 'reject'); loadGrts() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Từ chối</button>}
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
                <div className="dl-item"><span className="k">Số BL NH</span><span className="v">{grtDetail.header?.bankGuaranteeNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{grtDetail.header?.dealerCode}</span></div>
                <div className="dl-item"><span className="k">Ngân hàng</span><span className="v">{grtDetail.header?.bankCode}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(grtDetail.header?.totalAmount)}</span></div>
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
              <PickerField label="Số khung VIN" type="availVin" value={mortForm.vin} onChange={v => setMortForm({ ...mortForm, vin: v })} onPickRow={r => setMortForm(p => ({ ...p, vin: r.vin || '', modelCode: r.modelCode || p.modelCode }))} required />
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
                    <tr key={m.vin}>
                      <td className="mono"><b>{m.vin}</b></td>
                      <td>{m.dealerCode}</td>
                      <td>{m.modelCode || '—'}</td>
                      <td>{m.mortageBankCode || m.bankCode || '—'}</td>
                      <td><span className={`badge ${m.flagActive === '1' ? 'warning' : 'success'}`}>{m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp'}</span></td>
                      <td><button type="button" className="btn xs ghost" onClick={async () => { try { await api.bankMortageToggle(m.vin); setMsg({ ok: true, text: `Đã đổi trạng thái ${m.vin}` }); loadMorts() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Giải chấp / Đổi TT</button></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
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
                      <td><PickerField type="availVin" value={c.vin} onChange={v => { const cs = [...vatForm.cars]; cs[idx].vin = v; setVatForm({ ...vatForm, cars: cs }) }} onPickRow={r => { const cs = [...vatForm.cars]; cs[idx].vin = r.vin || ''; cs[idx].modelCode = r.modelCode || ''; cs[idx].engineNo = r.engineNo || ''; setVatForm({ ...vatForm, cars: cs }) }} /></td>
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
                    <tr key={v.htcInvoiceCode}>
                      <td className="mono"><b>{v.htcInvoiceCode}</b></td>
                      <td>{v.dealerCode}</td>
                      <td>{v.invoiceIDCode}</td>
                      <td className="right">{fmtMoney(v.totalAmount)}</td>
                      <td><StatusBadge value={v.status} /></td>
                      <td className="row">
                        {v.status === 'P' && <button type="button" className="btn xs success" onClick={async () => { try { await api.vatInvoiceAction(v.htcInvoiceCode, 'approve'); loadVats() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Duyệt</button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      {tab === 'screens' && <ScreenListPanel screens={FIN_SCREENS} title="86 màn hình Tài chính & Bảo lãnh (fin_*.html)" />}
    </div>
  )
}
