import React, { useEffect, useState } from 'react'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, getAuthUser, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, PopupPickerModal, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { Icon, StatusTimeline, WorkflowStepper } from '../components/EnterprisePrimitives'

const SALES_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'sales')

export default function SalesModulePage() {
  const [tab, setTab] = useQueryTab('so', ['so', 'dc', 'do', 'deal', 'screens'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')

  // 1. Sales Orders
  const [soList, setSoList] = useState([])
  const [soFilter, setSoFilter] = useState({ status: '', type: '', dealer: '' })
  const [soForm, setSoForm] = useState({
    dealerCode: '', orderType: 'Plan', payType: 'VONDAILY',
    lines: [{ modelCode: '', specCode: '', colorCode: '', contractType: 'NORMAL', yearProduction: String(new Date().getFullYear()), requestedQuantity: 1, requestedDate: todayIso(), unitPrice: 650000000, remarkDL: '' }]
  })
  const [soDetail, setSoDetail] = useState(null)
  const [soRejectReason, setSoRejectReason] = useState('')
  const [soApprovePolicy, setSoApprovePolicy] = useState('SP01')
  const [soApproveLines, setSoApproveLines] = useState([])
  const [soPickLine, setSoPickLine] = useState(null)

  // 2. Dealer Contracts
  const [dcList, setDcList] = useState([])
  const [dcFilter, setDcFilter] = useState({ status: '', dealer: '' })
  const [dcForm, setDcForm] = useState({
    dealerContractNo: '', dealerContractNoUser: '', dealerCode: '', contractDate: todayIso(),
    cars: [{ carId: '', unitPrice: 650000000 }]
  })
  const [dcDetail, setDcDetail] = useState(null)

  // 3. Delivery Orders
  const [doList, setDoList] = useState([])
  const [doFilter, setDoFilter] = useState({ status: '', dealer: '' })
  const [doDetail, setDoDetail] = useState(null)
  const [doRejectReason, setDoRejectReason] = useState('')
  const [doForm, setDoForm] = useState({ dealerCode: '', cars: [{ vin: '', modelCode: '' }] })

  // 4. Giao dịch bán lẻ
  const [deals, setDeals] = useState([])
  const [dealFilter, setDealFilter] = useState({ dealerCode: '', dealNo: '', customerName: '' })
  const [curDeal, setCurDeal] = useState(null)
  const [dealLines, setDealLines] = useState([])
  const [newDeal, setNewDeal] = useState({
    dealerCode: '', dealNoUser: '', customerCodeBuyer: 'KH001', salesType: 'RETAIL', flagPDI: '1',
    cars: [{ carId: '', cusInvoiceNo: '', cusInvoiceDate: todayIso(), priceAFVAT: 680000000 }]
  })

  const loadSo = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.salesOrders(soFilter); setSoList(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadDc = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.dealerContracts(dcFilter); setDcList(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadDo = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.deliveryOrders(doFilter); setDoList(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadDeals = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.dealsManageSearch(dealFilter); setDeals(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'so') loadSo()
      else if (tab === 'dc') loadDc()
      else if (tab === 'do') loadDo()
      else if (tab === 'deal') loadDeals()
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab])

  const soPager = useClientPager(soList, 15)
  const dcPager = useClientPager(dcList, 15)
  const doPager = useClientPager(doList, 15)
  const dealsPager = useClientPager(deals, 15)

  const createSo = async (e) => {
    e.preventDefault()
    try {
      const lines = soForm.lines.filter(l => l.modelCode.trim()).map(l => ({
        ...l,
        requestedQuantity: Number(l.requestedQuantity) || 1,
        unitPrice: Number(l.unitPrice) || 0,
        requestedDate: l.requestedDate || null
      }))
      const r = await api.salesOrderCreate({ dealerCode: soForm.dealerCode, orderType: soForm.orderType, payType: soForm.payType || null, lines })
      setMsg({ ok: true, text: `Đã tạo đơn đặt hàng ${r.soCode} (${r.lines} dòng)` })
      setSoForm(p => ({ ...p, lines: [{ modelCode: '', specCode: '', colorCode: '', contractType: 'NORMAL', yearProduction: String(new Date().getFullYear()), requestedQuantity: 1, requestedDate: todayIso(), unitPrice: 650000000, remarkDL: '' }] }))
      loadSo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const openSoDetail = async (rowOrCode) => {
    const code = typeof rowOrCode === 'string' ? rowOrCode : rowOrCode.soCode
    const rowHeader = typeof rowOrCode === 'object' ? rowOrCode : null
    try {
      const d = await api.salesOrderLines(code)
      setSoRejectReason('')
      setSoApprovePolicy(d.sPCode || d.salesPolicy || 'SP01')
      setSoApproveLines((d.lines || []).map(l => ({
        modelCode: l.modelCode,
        specCode: l.specCode || '',
        colorCode: l.colorCode || '',
        requestedQuantity: Number(l.requestedQuantity) || 1,
        approvedQuantity: Number(l.approvedQuantity ?? l.requestedQuantity) || 1,
        unitPriceInit: Number(l.unitPriceInit ?? l.unitPrice) >= 1 ? Number(l.unitPriceInit ?? l.unitPrice) : 650000000,
        yearProduction: l.yearProduction || '',
        approvedDate: todayIso(),
      })))
      setSoDetail({ ...(rowHeader || {}), ...d })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doSoAct = async (code, act, body, refreshDetail = false) => {
    try {
      let payload = body
      if (act === 'approve1' && !payload?.lines) {
        const useModalLines = refreshDetail && soApproveLines.length > 0 && soDetail?.soCode === code
        if (useModalLines) {
          if (soApproveLines.some(l => Number(l.unitPriceInit) < 1)) {
            setMsg({ ok: false, text: 'Guardrail C1: Đơn giá khởi tạo (UnitPriceInit) từng dòng bắt buộc ≥ 1 VNĐ.' })
            return
          }
          if (soApproveLines.some(l => Number(l.approvedQuantity) < 0 || Number(l.approvedQuantity) > Number(l.requestedQuantity))) {
            setMsg({ ok: false, text: 'Guardrail C1: Số lượng duyệt không được âm hoặc vượt quá số lượng yêu cầu.' })
            return
          }
          payload = {
            salesPolicy: soApprovePolicy || 'SP01',
            sPCode: soApprovePolicy || 'SP01',
            expectedMonth: todayIso(),
            lines: soApproveLines.map(l => ({
              modelCode: l.modelCode,
              specCode: l.specCode || '',
              colorCode: l.colorCode || '',
              approvedQuantity: Number(l.approvedQuantity) || 0,
              approvedDate: l.approvedDate || todayIso(),
              unitPriceInit: Number(l.unitPriceInit) || 650000000,
            }))
          }
        } else {
          const d = await api.salesOrderLines(code)
          payload = {
            salesPolicy: d.salesPolicy || 'SP01',
            sPCode: d.sPCode || 'SP01',
            expectedMonth: todayIso(),
            lines: (d.lines || []).map(l => ({
              modelCode: l.modelCode,
              specCode: l.specCode || '',
              colorCode: l.colorCode || '',
              approvedQuantity: Number(l.requestedQuantity) || 1,
              approvedDate: todayIso(),
              unitPriceInit: Number(l.unitPrice) >= 1 ? Number(l.unitPrice) : 650000000,
            }))
          }
        }
      }
      if (act === 'reject' && !(payload?.reason || '').trim()) {
        setMsg({ ok: false, text: 'Guardrail: Từ chối đơn hàng bắt buộc phải nhập lý do (RejectReason).' })
        return
      }
      await api.salesOrderAction(code, act, payload)
      setMsg({ ok: true, text: `Đã cập nhật đơn đặt hàng ${code}` })
      await loadSo()
      if (refreshDetail) await openSoDetail(code)
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const openDcDetail = async (rowOrNo) => {
    const no = typeof rowOrNo === 'string' ? rowOrNo : rowOrNo.dealerContractNo
    const rowHeader = typeof rowOrNo === 'object' ? rowOrNo : null
    try {
      const d = await api.dealerContractCars(no)
      setDcDetail({ ...(rowHeader || {}), ...d, dealerContractNo: d.dealerContractNo || no })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDcAct = async (no, act, refreshDetail = false) => {
    try {
      await api.dealerContractAction(no, act, {})
      setMsg({ ok: true, text: `Đã cập nhật Hợp đồng ${no}` })
      await loadDc()
      if (refreshDetail) await openDcDetail(no)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openDoDetail = async (doNo) => {
    try {
      setDoRejectReason('')
      setDoDetail(await api.deliveryOrderGet(doNo))
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDoAct = async (no, level, body = { Approve: true }, refreshDetail = false) => {
    try {
      if (level === 1) await api.deliveryOrderApprove1(no, body)
      else await api.deliveryOrderApprove2(no, body)
      setMsg({ ok: true, text: `Đã cập nhật Lệnh xuất xe ${no}` })
      await loadDo()
      if (refreshDetail) await openDoDetail(no)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const createDc = async (e) => {
    e.preventDefault()
    try {
      const cars = dcForm.cars.filter(c => c.carId.trim()).map(c => ({ carId: c.carId.trim(), unitPrice: Number(c.unitPrice) || 0 }))
      const r = await api.dealerContractCreate({
        dealerContractNo: dcForm.dealerContractNo || null,
        dealerContractNoUser: dcForm.dealerContractNoUser || null,
        dealerCode: dcForm.dealerCode,
        contractDate: dcForm.contractDate || null,
        cars
      })
      setMsg({ ok: true, text: `Đã tạo Hợp đồng đại lý ${r.dealerContractNo} (${r.cars} xe)` })
      setDcForm({ dealerContractNo: '', dealerContractNoUser: '', dealerCode: dcForm.dealerCode, contractDate: todayIso(), cars: [{ carId: '', unitPrice: 650000000 }] })
      loadDc()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createDo = async (e) => {
    e.preventDefault()
    try {
      const cars = doForm.cars.filter(c => c.vin.trim()).map(c => ({ vin: c.vin.trim(), modelCode: c.modelCode || null }))
      const r = await api.deliveryOrderCreate({ dealerCode: doForm.dealerCode, cars })
      setMsg({ ok: true, text: `Đã tạo Lệnh xuất xe ${r.doNo} (${r.cars} xe)` })
      setDoForm(p => ({ ...p, cars: [{ vin: '', modelCode: '' }] }))
      loadDo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const openDealDetail = async (dealNo) => {
    try {
      const r = await api.dealsManageGet(dealNo)
      setCurDeal({
        ...r.deal,
        dealNoUser: r.deal.dealNoUser || '',
        customerCodeBuyer: r.deal.customerCodeBuyer || '',
        salesType: r.deal.salesType || 'RETAIL',
        bankCode: r.deal.bankCode || '',
        salesManCode: r.deal.salesManCode || '',
      })
      setDealLines((r.details || []).map(x => ({
        carId: x.carId, vin: x.vin || x.carId, plateNo: x.plateNo || '',
        deliveryDate: x.deliveryDate ? String(x.deliveryDate).slice(0, 10) : '',
        cusInvoiceNo: x.cusInvoiceNo || '', priceAFVAT: x.priceAFVAT || 0
      })))
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveDealEdit = async () => {
    if (!curDeal) return
    try {
      await api.dealsManageSave(curDeal.dealNo, {
        dealNoUser: curDeal.dealNoUser, customerCodeBuyer: curDeal.customerCodeBuyer,
        salesType: curDeal.salesType, bankCode: curDeal.bankCode, salesManCode: curDeal.salesManCode
      })
      await api.dealsManageSavePlates(curDeal.dealNo, {
        items: dealLines.map(c => ({ carId: c.carId, plateNo: c.plateNo, deliveryDate: c.deliveryDate || null, cusInvoiceNo: c.cusInvoiceNo || null }))
      })
      setMsg({ ok: true, text: `Đã cập nhật Giao dịch ${curDeal.dealNo}` })
      loadDeals()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createNewDeal = async (e) => {
    e.preventDefault()
    try {
      const cars = newDeal.cars.filter(c => c.carId.trim()).map(c => ({
        carId: c.carId.trim(), cusInvoiceNo: c.cusInvoiceNo || null,
        cusInvoiceDate: c.cusInvoiceDate || null, priceAFVAT: Number(c.priceAFVAT) || 0
      }))
      const r = await api.dealerDealCreate({
        dealerCode: newDeal.dealerCode, dealNoUser: newDeal.dealNoUser || null,
        customerCodeBuyer: newDeal.customerCodeBuyer, salesType: newDeal.salesType,
        flagPDI: newDeal.flagPDI, cars
      })
      setMsg({ ok: true, text: `Đã tạo Giao dịch bán lẻ ${r.dealNo} (${r.cars} xe)` })
      loadDeals()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const buildSalesExportPayload = () => {
    if (tab === 'so') {
      return {
        title: 'Danh sách Đơn đặt hàng Đại lý (SOR)',
        subtitle: `Tổng số ${soList.length} đơn đặt hàng`,
        sheetName: 'DonDatHang_SO',
        columns: ['Số SO', 'Đại lý', 'Loại đơn', 'Hình thức TT', 'Trạng thái', 'Ngày tạo'],
        rows: soList.map(o => [o.soCode || '', o.dealerCode || '', o.orderType || '', o.payType || '—', o.status || '', fmtDate(o.createdAt || o.createdDate)]),
      }
    }
    if (tab === 'dc') {
      return {
        title: 'Danh sách Hợp đồng Đại lý (DC)',
        subtitle: `Tổng số ${dcList.length} hợp đồng`,
        sheetName: 'HopDongDaiLy',
        columns: ['Số HĐ', 'Đại lý', 'Ngày HĐ', 'Số xe', 'Tổng tiền', 'Trạng thái'],
        rows: dcList.map(c => [c.dealerContractNo || '', c.dealerCode || '', fmtDate(c.contractDate), String(c.cars ?? 0), fmtMoney(c.totalAmount), c.status || '']),
      }
    }
    if (tab === 'do') {
      return {
        title: 'Danh sách Lệnh xuất xe (DO)',
        subtitle: `Tổng số ${doList.length} lệnh xuất xe`,
        sheetName: 'LenhXuatXe_DO',
        columns: ['Số DO', 'Đại lý', 'Đơn vị vận tải', 'Số xe', 'Trạng thái', 'Ngày tạo'],
        rows: doList.map(o => [o.doNo || '', `${o.dealerCode || ''}${o.dealerName ? ' — ' + o.dealerName : ''}`, o.transportCompanyName || '—', String(o.cars ?? 0), o.status || '', fmtDate(o.createdAt)]),
      }
    }
    if (tab === 'deal') {
      return {
        title: 'Danh sách Giao dịch Bán lẻ',
        subtitle: `Tổng số ${deals.length} giao dịch`,
        sheetName: 'GiaoDichBanLe',
        columns: ['Số giao dịch', 'Đại lý', 'Khách hàng', 'Số xe', 'Tổng tiền'],
        rows: deals.map(d => [d.dealNo || '', d.dealerCode || '', d.buyerName || '—', String(d.carCount ?? 0), fmtMoney(d.totalPrice)]),
      }
    }
    return {
      title: 'Danh mục Màn hình Bán hàng & Phân phối',
      subtitle: `Tổng số ${SALES_SCREENS.length} màn hình`,
      sheetName: 'ManHinhBanHang',
      columns: ['STT', 'Tên màn hình', 'Mã tệp'],
      rows: SALES_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
    }
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    try {
      const payload = buildSalesExportPayload()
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
        title="Bán hàng & Phân phối Đại lý"
        subtitle="Quản lý Đơn đặt hàng (SOR), Hợp đồng đại lý (DC), Lệnh xuất xe (DO) và Giao dịch bán lẻ"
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
          { key: 'so', label: 'Đơn đặt hàng (SOR)', count: soList.length },
          { key: 'dc', label: 'Hợp đồng đại lý (DC)', count: dcList.length },
          { key: 'do', label: 'Lệnh xuất xe (DO)', count: doList.length },
          { key: 'deal', label: 'Giao dịch bán lẻ', count: deals.length },
          { key: 'screens', label: 'Danh mục màn Bán hàng', count: SALES_SCREENS.length },
        ]}
      />

      {tab === 'so' && (
        <>
          <form className="card" onSubmit={createSo}>
            <div className="section-h">
              <span>Tạo Đơn đặt hàng đa dòng (SOR)</span>
              <button type="button" className="btn xs ghost" onClick={() => setSoForm(p => ({ ...p, lines: [...p.lines, { modelCode: '', specCode: '', colorCode: '', contractType: 'NORMAL', yearProduction: String(new Date().getFullYear()), requestedQuantity: 1, requestedDate: todayIso(), unitPrice: 650000000, remarkDL: '' }] }))}>
                + Thêm dòng xe
              </button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={soForm.dealerCode} onChange={v => setSoForm({ ...soForm, dealerCode: v })} required />
              <div>
                <label>Loại đơn hàng</label>
                <select value={soForm.orderType} onChange={e => setSoForm({ ...soForm, orderType: e.target.value })}>
                  <option value="Plan">Plan — Theo kế hoạch</option>
                  <option value="UnPlan">UnPlan — Ngoài kế hoạch</option>
                </select>
              </div>
              <div>
                <label>Hình thức TT</label>
                <select value={soForm.payType} onChange={e => setSoForm({ ...soForm, payType: e.target.value })}>
                  <option value="VONDAILY">VONDAILY — Vốn đại lý</option>
                  <option value="BAOLANH">BAOLANH — Bảo lãnh</option>
                  <option value="LC">LC — Thư tín dụng</option>
                </select>
              </div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>Model *</th><th>Spec</th><th>Màu</th><th>Số lượng *</th><th>Ngày yêu cầu</th><th>Đơn giá</th><th>Ghi chú ĐL</th><th></th></tr></thead>
                <tbody>
                  {soForm.lines.map((l, idx) => (
                    <tr key={idx}>
                      <td>
                        <div className="picker-box">
                          <input value={l.modelCode} onChange={e => { const ls = [...soForm.lines]; ls[idx].modelCode = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 95 }} placeholder="Model" required />
                          <button type="button" className="btn xs ghost" onClick={() => setSoPickLine({ idx, field: 'model' })}>…</button>
                        </div>
                      </td>
                      <td>
                        <div className="picker-box">
                          <input value={l.specCode} onChange={e => { const ls = [...soForm.lines]; ls[idx].specCode = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 95 }} placeholder="Spec" />
                          <button type="button" className="btn xs ghost" onClick={() => setSoPickLine({ idx, field: 'spec' })}>…</button>
                        </div>
                      </td>
                      <td>
                        <div className="picker-box">
                          <input value={l.colorCode} onChange={e => { const ls = [...soForm.lines]; ls[idx].colorCode = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 80 }} placeholder="Màu" />
                          <button type="button" className="btn xs ghost" onClick={() => setSoPickLine({ idx, field: 'color' })}>…</button>
                        </div>
                      </td>
                      <td><input type="number" min="1" value={l.requestedQuantity} onChange={e => { const ls = [...soForm.lines]; ls[idx].requestedQuantity = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 65 }} /></td>
                      <td><input type="date" value={l.requestedDate} onChange={e => { const ls = [...soForm.lines]; ls[idx].requestedDate = e.target.value; setSoForm({ ...soForm, lines: ls }) }} /></td>
                      <td><input type="number" value={l.unitPrice} onChange={e => { const ls = [...soForm.lines]; ls[idx].unitPrice = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 115 }} /></td>
                      <td><input value={l.remarkDL} onChange={e => { const ls = [...soForm.lines]; ls[idx].remarkDL = e.target.value; setSoForm({ ...soForm, lines: ls }) }} style={{ width: 120 }} /></td>
                      <td>{soForm.lines.length > 1 && <button type="button" className="btn xs danger" onClick={() => setSoForm(p => ({ ...p, lines: p.lines.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Đơn đặt hàng (SOR)</button>
          </form>

          {soPickLine && (
            <PopupPickerModal
              type={soPickLine.field}
              onClose={() => setSoPickLine(null)}
              onSelect={(row) => {
                const ls = [...soForm.lines]
                if (soPickLine.field === 'model') ls[soPickLine.idx].modelCode = row.modelCode || ''
                if (soPickLine.field === 'spec') {
                  ls[soPickLine.idx].specCode = row.specCode || ''
                  if (row.modelCode && !ls[soPickLine.idx].modelCode) ls[soPickLine.idx].modelCode = row.modelCode
                }
                if (soPickLine.field === 'color') ls[soPickLine.idx].colorCode = row.colorCode || ''
                setSoForm({ ...soForm, lines: ls })
              }}
            />
          )}

          <div className="card">
            <div className="toolbar">
              <input placeholder="Mã đại lý..." value={soFilter.dealer} onChange={e => setSoFilter({ ...soFilter, dealer: e.target.value })} />
              <select value={soFilter.status} onChange={e => setSoFilter({ ...soFilter, status: e.target.value })}>
                <option value="">Tất cả trạng thái</option><option value="P">P — Chờ duyệt</option><option value="A1">A1 — Duyệt C1</option><option value="A2">A2 — Duyệt C2</option><option value="R">R — Từ chối</option><option value="C">C — Huỷ</option>
              </select>
              <button type="button" className="btn sm" onClick={loadSo}>Tìm SO</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số SO</th><th>Đại lý</th><th>Loại</th><th>Hình thức TT</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {soPager.slice.map(o => (
                    <tr key={o.soCode} className="clickable" onClick={() => openSoDetail(o)}>
                      <td className="mono"><b>{o.soCode}</b></td>
                      <td>{o.dealerCode}</td>
                      <td>{o.orderType}</td>
                      <td>{o.payType || '—'}</td>
                      <td><StatusBadge value={o.status} /></td>
                      <td>{fmtDate(o.createdAt || o.createdDate)}</td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openSoDetail(o)}>Chi tiết</button>
                        {o.status === 'P' && <button type="button" className="btn xs success" onClick={() => doSoAct(o.soCode, 'approve1', {})}>Duyệt C1</button>}
                        {o.status === 'A1' && <button type="button" className="btn xs" onClick={() => doSoAct(o.soCode, 'approve2', {})}>Duyệt C2</button>}
                        {o.status === 'P' && <button type="button" className="btn xs danger" onClick={() => doSoAct(o.soCode, 'cancel', {})}>Huỷ</button>}
                      </td>
                    </tr>
                  ))}
                  {soList.length === 0 && <tr><td colSpan={7} className="muted center">Không có đơn đặt hàng.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={soPager.page} pageSize={soPager.pageSize} total={soPager.total} pageSizeOptions={soPager.pageSizeOptions} onPageSize={soPager.setPageSize} onPage={soPager.setPage} />
          </div>

          {soDetail && (() => {
            const curUser = getAuthUser()?.name || getAuthUser()?.sub || ''
            const sameMakerChecker = Boolean(curUser && soDetail.createdBy && curUser.toLowerCase() === String(soDetail.createdBy).toLowerCase())
            const missingYear = (soDetail.lines || []).some(l => !l.yearProduction)
            const soTimeline = [
              { stage: 'P', title: 'Đại lý khởi tạo Đơn đặt hàng', actor: soDetail.createdBy || 'Đại lý', time: fmtDate(soDetail.createdDate || soDetail.createdAt), note: `${soDetail.orderType || 'Plan'} · ${soDetail.payType || 'VONDAILY'}`, state: 'done' },
              { stage: 'A1', title: 'Kế hoạch HTC duyệt C1 & Chính sách bán', actor: soDetail.approvedBy1 || undefined, time: fmtDate(soDetail.approved1At || soDetail.approvedDate1), note: soDetail.salesPolicy ? `CS: ${soDetail.salesPolicy}` : undefined, state: soDetail.status === 'P' ? 'active' : (soDetail.approved1At || soDetail.status === 'A1' || soDetail.status === 'A2') ? 'done' : 'pending' },
              { stage: 'A2', title: 'Phân bổ Nguồn cung & Duyệt C2', actor: soDetail.approvedBy2 || undefined, time: fmtDate(soDetail.approved2At || soDetail.approvedDate2), state: soDetail.status === 'A1' ? 'active' : soDetail.status === 'A2' ? 'done' : 'pending' },
            ]
            if (soDetail.status === 'R') {
              soTimeline.push({ stage: 'R', title: 'Từ chối đơn hàng', time: fmtDate(soDetail.rejectedAt), note: soDetail.rejectReason || 'Đã từ chối', state: 'danger' })
            } else if (soDetail.status === 'C') {
              soTimeline.push({ stage: 'C', title: 'Đơn hàng đã hủy', state: 'warn' })
            }
            return (
              <Modal
                title={`Chi tiết Đơn đặt hàng: ${soDetail.soCode}`}
                size="wide"
                onClose={() => setSoDetail(null)}
                footer={
                  <>
                    {soDetail.status === 'P' && (
                      <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                        <select style={{ width: 145 }} value={soApprovePolicy} onChange={e => setSoApprovePolicy(e.target.value)}>
                          <option value="SP01">CS: SP01 (Chuẩn)</option>
                          <option value="SP02">CS: SP02 (Ưu đãi)</option>
                          <option value="SP-FLEET">CS: SP-FLEET (Lô)</option>
                          <option value="SP-PROMO">CS: SP-PROMO (KM)</option>
                        </select>
                        <button type="button" className="btn sm success" disabled={missingYear} onClick={() => doSoAct(soDetail.soCode, 'approve1', {}, true)}>Duyệt C1</button>
                        <input
                          style={{ width: 170 }}
                          placeholder="Lý do từ chối *..."
                          value={soRejectReason}
                          onChange={e => setSoRejectReason(e.target.value)}
                        />
                        <button type="button" className="btn sm warning" onClick={() => doSoAct(soDetail.soCode, 'reject', { reason: soRejectReason }, true)}>Từ chối</button>
                        <button type="button" className="btn sm danger" onClick={() => doSoAct(soDetail.soCode, 'cancel', {}, true)}>Huỷ đơn</button>
                      </div>
                    )}
                    {soDetail.status === 'A1' && (
                      <div className="row" style={{ marginRight: 'auto' }}>
                        <button type="button" className="btn sm success" onClick={() => doSoAct(soDetail.soCode, 'approve2', {}, true)}>Duyệt C2 (Xác nhận cung)</button>
                        <button type="button" className="btn sm warning" onClick={() => doSoAct(`${soDetail.soCode}/approve2?unapprove=true`, '', {}, true)}>Trả về P (Bỏ duyệt C1)</button>
                      </div>
                    )}
                    {soDetail.status === 'A2' && (
                      <div className="row" style={{ marginRight: 'auto' }}>
                        <button
                          type="button"
                          className="btn sm success"
                          onClick={() => {
                            setDcForm(p => ({ ...p, dealerCode: soDetail.dealerCode || p.dealerCode }))
                            setSoDetail(null)
                            setTab('dc')
                          }}
                        >
                          → Lập Hợp đồng đại lý
                        </button>
                      </div>
                    )}
                    <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In đơn hàng</button>
                    <button type="button" className="btn sm" onClick={() => setSoDetail(null)}>Đóng</button>
                  </>
                }
              >
                <WorkflowStepper
                  steps={['Tạo đơn (P)', 'Duyệt C1 (A1)', 'Duyệt C2 (A2)']}
                  currentIdx={soDetail.status === 'A2' ? 2 : soDetail.status === 'A1' ? 1 : 0}
                />
                <div className={`guard-box ${missingYear ? 'danger' : sameMakerChecker ? '' : 'ok'}`}>
                  <b>Kiểm soát Phê duyệt SO (Guardrails):</b>{' '}
                  {missingYear ? 'Thiếu Năm sản xuất (YearProduction) — hệ thống chặn Duyệt C1. ' : 'Đủ Năm SX & UnitPriceInit ≥ 1 VNĐ. '}
                  {sameMakerChecker && `Cảnh báo Tách nhiệm vụ (Maker = Checker: ${curUser}). `}
                  {soDetail.depositDutyEndDate && `Hạn cọc: ${fmtDate(soDetail.depositDutyEndDate)} · Hạn BL: ${fmtDate(soDetail.grtEndDate)} · Hạn giao xe: ${fmtDate(soDetail.carDueDate)}.`}
                </div>
                <StatusTimeline events={soTimeline} />
                <div className="dl">
                  <div className="dl-item"><span className="k">Số SO</span><span className="v mono">{soDetail.soCode}</span></div>
                  <div className="dl-item"><span className="k">Đại lý</span><span className="v">{soDetail.dealerCode || '—'}</span></div>
                  <div className="dl-item"><span className="k">Loại đơn</span><span className="v">{soDetail.orderType || '—'}</span></div>
                  <div className="dl-item"><span className="k">Chính sách</span><span className="v">{soDetail.sPCode || soDetail.salesPolicy || '—'}</span></div>
                  <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={soDetail.status} /></span></div>
                  <div className="dl-item"><span className="k">Ngày tạo</span><span className="v">{fmtDate(soDetail.createdAt || soDetail.createdDate)}</span></div>
                </div>
                <div className="table-wrap">
                  <table>
                    <thead><tr><th>Model</th><th>Spec</th><th>Màu</th><th>SL YC</th><th>SL Duyệt C1</th><th>Đơn giá khởi tạo</th><th>Ghi chú</th></tr></thead>
                    <tbody>
                      {(soDetail.lines || []).map((l, i) => (
                        <tr key={i}>
                          <td>{l.modelCode}</td><td>{l.specCode}</td><td>{l.colorCode}</td><td>{l.requestedQuantity}</td>
                          <td>
                            {soDetail.status === 'P' && soApproveLines[i] ? (
                              <input
                                type="number"
                                min="0"
                                max={l.requestedQuantity}
                                style={{ width: 70 }}
                                value={soApproveLines[i].approvedQuantity}
                                onChange={e => {
                                  const next = [...soApproveLines]
                                  next[i] = { ...next[i], approvedQuantity: e.target.value }
                                  setSoApproveLines(next)
                                }}
                              />
                            ) : (l.approvedQuantity ?? l.requestedQuantity)}
                          </td>
                          <td className="right">
                            {soDetail.status === 'P' && soApproveLines[i] ? (
                              <input
                                type="number"
                                min="1"
                                style={{ width: 120 }}
                                value={soApproveLines[i].unitPriceInit}
                                onChange={e => {
                                  const next = [...soApproveLines]
                                  next[i] = { ...next[i], unitPriceInit: e.target.value }
                                  setSoApproveLines(next)
                                }}
                              />
                            ) : fmtMoney(l.unitPriceInit ?? l.unitPrice)}
                          </td>
                          <td>{l.remarkDL || '—'}</td>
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

      {tab === 'dc' && (
        <>
          <form className="card" onSubmit={createDc}>
            <div className="section-h">
              <span>Tạo Hợp đồng Đại lý</span>
              <button type="button" className="btn xs ghost" onClick={() => setDcForm(p => ({ ...p, cars: [...p.cars, { carId: '', unitPrice: 650000000 }] }))}>+ Thêm xe</button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={dcForm.dealerCode} onChange={v => setDcForm({ ...dcForm, dealerCode: v })} required />
              <div><label>Số HĐ (tự sinh nếu trống)</label><input value={dcForm.dealerContractNo} onChange={e => setDcForm({ ...dcForm, dealerContractNo: e.target.value })} placeholder="Tự sinh DC..." /></div>
              <div><label>Số HĐ ĐL</label><input value={dcForm.dealerContractNoUser} onChange={e => setDcForm({ ...dcForm, dealerContractNoUser: e.target.value })} /></div>
              <div><label>Ngày HĐ</label><input type="date" value={dcForm.contractDate} onChange={e => setDcForm({ ...dcForm, contractDate: e.target.value })} /></div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>CarId / VIN *</th><th>Đơn giá</th><th></th></tr></thead>
                <tbody>
                  {dcForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="car" value={c.carId} onChange={v => { const cs = [...dcForm.cars]; cs[idx].carId = v; setDcForm({ ...dcForm, cars: cs }) }} /></td>
                      <td><input type="number" value={c.unitPrice} onChange={e => { const cs = [...dcForm.cars]; cs[idx].unitPrice = e.target.value; setDcForm({ ...dcForm, cars: cs }) }} /></td>
                      <td>{dcForm.cars.length > 1 && <button type="button" className="btn xs danger" onClick={() => setDcForm(p => ({ ...p, cars: p.cars.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Hợp đồng đại lý</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Mã ĐL..." value={dcFilter.dealer} onChange={e => setDcFilter({ ...dcFilter, dealer: e.target.value })} />
              <select value={dcFilter.status} onChange={e => setDcFilter({ ...dcFilter, status: e.target.value })}>
                <option value="">Tất cả TT</option><option value="P">P — Chờ duyệt</option><option value="A">A — Đã duyệt</option><option value="R">R — Từ chối</option><option value="C">C — Huỷ</option>
              </select>
              <button type="button" className="btn sm" onClick={loadDc}>Tìm HĐ</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số HĐ</th><th>Đại lý</th><th>Ngày HĐ</th><th>Số xe</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {dcPager.slice.map(c => (
                    <tr key={c.dealerContractNo} className="clickable" onClick={() => openDcDetail(c)}>
                      <td className="mono"><b>{c.dealerContractNo}</b></td>
                      <td>{c.dealerCode}</td>
                      <td>{fmtDate(c.contractDate)}</td>
                      <td>{c.cars}</td>
                      <td className="right">{fmtMoney(c.totalAmount)}</td>
                      <td><StatusBadge value={c.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openDcDetail(c)}>Chi tiết</button>
                        {c.status === 'P' && <button type="button" className="btn xs success" onClick={() => doDcAct(c.dealerContractNo, 'approve')}>Duyệt</button>}
                        {c.status === 'A' && <button type="button" className="btn xs danger" onClick={() => doDcAct(c.dealerContractNo, 'cancel')}>Huỷ</button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={dcPager.page} pageSize={dcPager.pageSize} total={dcPager.total} pageSizeOptions={dcPager.pageSizeOptions} onPageSize={dcPager.setPageSize} onPage={dcPager.setPage} />
          </div>

          {dcDetail && (
            <Modal
              title={`Chi tiết Hợp đồng đại lý: ${dcDetail.dealerContractNo || ''}`}
              size="wide"
              onClose={() => setDcDetail(null)}
              footer={
                <>
                  {dcDetail.status === 'P' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doDcAct(dcDetail.dealerContractNo, 'approve', true)}>Duyệt Hợp đồng</button>
                      <button type="button" className="btn sm danger" onClick={() => doDcAct(dcDetail.dealerContractNo, 'reject', true)}>Từ chối</button>
                    </div>
                  )}
                  {dcDetail.status === 'A' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button
                        type="button"
                        className="btn sm success"
                        onClick={() => {
                          const mappedCars = (dcDetail.cars || []).filter(x => x.vin || x.carId).map(x => ({ vin: x.vin || x.carId || '', modelCode: x.modelCode || '' }))
                          setDoForm({
                            dealerCode: dcDetail.dealerCode || '',
                            cars: mappedCars.length > 0 ? mappedCars : [{ vin: '', modelCode: '' }]
                          })
                          setDcDetail(null)
                          setTab('do')
                        }}
                      >
                        → Lập Lệnh xuất xe (DO)
                      </button>
                      <button type="button" className="btn sm danger" onClick={() => doDcAct(dcDetail.dealerContractNo, 'cancel', true)}>Huỷ Hợp đồng</button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Hợp đồng</button>
                  <button type="button" className="btn sm" onClick={() => setDcDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper steps={['Khởi tạo (P)', 'Đã duyệt (A)']} currentIdx={dcDetail.status === 'A' ? 1 : 0} />
              <div className="dl">
                <div className="dl-item"><span className="k">Số hợp đồng</span><span className="v mono">{dcDetail.dealerContractNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{dcDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày hợp đồng</span><span className="v">{fmtDate(dcDetail.contractDate)}</span></div>
                <div className="dl-item"><span className="k">Tổng giá trị</span><span className="v">{fmtMoney(dcDetail.totalAmount)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={dcDetail.status} /></span></div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>CarId</th><th>Model</th><th>Spec</th><th>Màu</th><th>Đơn giá</th></tr></thead>
                  <tbody>
                    {(dcDetail.cars || []).map((x, i) => (
                      <tr key={i}><td className="mono">{x.carId}</td><td>{x.modelCode}</td><td>{x.specCode}</td><td>{x.colorCode}</td><td className="right">{fmtMoney(x.unitPrice)}</td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Modal>
          )}
        </>
      )}

      {tab === 'do' && (
        <>
          <form className="card" onSubmit={createDo}>
            <div className="section-h">
              <span>Tạo Lệnh xuất xe (DO)</span>
              <button type="button" className="btn xs ghost" onClick={() => setDoForm(p => ({ ...p, cars: [...p.cars, { vin: '', modelCode: '' }] }))}>+ Thêm VIN</button>
            </div>
            <div className="form-grid">
              <PickerField label="Đại lý nhận" type="dealer" value={doForm.dealerCode} onChange={v => setDoForm({ ...doForm, dealerCode: v })} required />
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>VIN *</th><th>Model</th><th></th></tr></thead>
                <tbody>
                  {doForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="availVin" value={c.vin} onChange={v => { const cs = [...doForm.cars]; cs[idx].vin = v; setDoForm({ ...doForm, cars: cs }) }} onPickRow={r => { const cs = [...doForm.cars]; cs[idx].modelCode = r.modelCode || ''; setDoForm({ ...doForm, cars: cs }) }} /></td>
                      <td><input value={c.modelCode} onChange={e => { const cs = [...doForm.cars]; cs[idx].modelCode = e.target.value; setDoForm({ ...doForm, cars: cs }) }} /></td>
                      <td>{doForm.cars.length > 1 && <button type="button" className="btn xs danger" onClick={() => setDoForm(p => ({ ...p, cars: p.cars.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Lệnh xuất xe</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Đại lý..." value={doFilter.dealer} onChange={e => setDoFilter({ ...doFilter, dealer: e.target.value })} />
              <select value={doFilter.status} onChange={e => setDoFilter({ ...doFilter, status: e.target.value })}>
                <option value="">Tất cả TT</option><option value="P">P — Chờ duyệt</option><option value="A1">A1 — Duyệt C1</option><option value="A2">A2 — Duyệt C2</option>
              </select>
              <button type="button" className="btn sm" onClick={loadDo}>Tìm DO</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số DO</th><th>Đại lý</th><th>ĐVVC</th><th>Số xe</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {doPager.slice.map(o => (
                    <tr key={o.doNo} className="clickable" onClick={() => openDoDetail(o.doNo)}>
                      <td className="mono"><b>{o.doNo}</b></td>
                      <td>{o.dealerCode} {o.dealerName ? `— ${o.dealerName}` : ''}</td>
                      <td>{o.transportCompanyName || '—'}</td>
                      <td>{o.cars}</td>
                      <td><StatusBadge value={o.status} /></td>
                      <td>{fmtDate(o.createdAt)}</td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => openDoDetail(o.doNo)}>Chi tiết</button>
                        {o.status === 'P' && <button type="button" className="btn xs success" onClick={() => doDoAct(o.doNo, 1, { Approve: true })}>Duyệt C1</button>}
                        {o.status === 'A1' && <button type="button" className="btn xs" onClick={() => doDoAct(o.doNo, 2, { Approve: true })}>Duyệt C2</button>}
                      </td>
                    </tr>
                  ))}
                  {doList.length === 0 && <tr><td colSpan={7} className="muted center">Không có lệnh xuất xe.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={doPager.page} pageSize={doPager.pageSize} total={doPager.total} pageSizeOptions={doPager.pageSizeOptions} onPageSize={doPager.setPageSize} onPage={doPager.setPage} />
          </div>

          {doDetail && (
            <Modal
              title={`Chi tiết Lệnh xuất xe: ${doDetail.do?.doNo || ''}`}
              size="wide"
              onClose={() => setDoDetail(null)}
              footer={
                <>
                  {doDetail.do?.status === 'P' && (
                    <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                      <button type="button" className="btn sm success" onClick={() => doDoAct(doDetail.do.doNo, 1, { Approve: true }, true)}>Duyệt C1</button>
                      <input
                        style={{ width: 170 }}
                        placeholder="Lý do từ chối..."
                        value={doRejectReason}
                        onChange={e => setDoRejectReason(e.target.value)}
                      />
                      <button type="button" className="btn sm danger" onClick={() => doDoAct(doDetail.do.doNo, 1, { Approve: false, Reason: doRejectReason || 'Từ chối từ chi tiết' }, true)}>Từ chối</button>
                    </div>
                  )}
                  {doDetail.do?.status === 'A1' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doDoAct(doDetail.do.doNo, 2, { Approve: true }, true)}>Duyệt C2 (Xuất xe)</button>
                      <button type="button" className="btn sm warning" onClick={() => doDoAct(doDetail.do.doNo, 2, { Approve: false }, true)}>Bỏ duyệt về Chờ</button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Lệnh xuất xe</button>
                  <button type="button" className="btn sm" onClick={() => setDoDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Chờ duyệt (P)', 'Duyệt C1 (A1)', 'Duyệt C2 (A2)']}
                currentIdx={doDetail.do?.status === 'A2' ? 2 : doDetail.do?.status === 'A1' ? 1 : 0}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Số DO</span><span className="v mono">{doDetail.do?.doNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{doDetail.do?.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đơn vị vận tải</span><span className="v">{doDetail.do?.transportCompanyName || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={doDetail.do?.status} /></span></div>
                <div className="dl-item"><span className="k">Ngày tạo</span><span className="v">{fmtDate(doDetail.do?.createdAt)}</span></div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>VIN</th><th>Model</th><th>Kho</th><th>Tỉ lệ TT</th><th>Tỉ lệ BL</th></tr></thead>
                  <tbody>
                    {(doDetail.cars || []).map((c, i) => (
                      <tr key={i}><td className="mono">{c.vin}</td><td>{c.modelCode}</td><td>{c.storageCode || '—'}</td><td>{c.paymentPercent ?? '—'}%</td><td>{c.grtPercent ?? '—'}%</td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Modal>
          )}
        </>
      )}

      {tab === 'deal' && (
        <>
          <form className="card" onSubmit={createNewDeal}>
            <div className="section-h"><span>Tạo Giao dịch bán lẻ mới</span></div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={newDeal.dealerCode} onChange={v => setNewDeal({ ...newDeal, dealerCode: v })} required />
              <div><label>Số GD nội bộ ĐL</label><input value={newDeal.dealNoUser} onChange={e => setNewDeal({ ...newDeal, dealNoUser: e.target.value })} /></div>
              <div><label>Mã KH mua *</label><input value={newDeal.customerCodeBuyer} onChange={e => setNewDeal({ ...newDeal, customerCodeBuyer: e.target.value })} required /></div>
              <div><label>Loại bán</label><select value={newDeal.salesType} onChange={e => setNewDeal({ ...newDeal, salesType: e.target.value })}><option value="RETAIL">RETAIL — Bán lẻ</option><option value="FLEET">FLEET — Lô</option></select></div>
              <PickerField label="CarId / VIN" type="car" value={newDeal.cars[0].carId} onChange={v => setNewDeal({ ...newDeal, cars: [{ ...newDeal.cars[0], carId: v }] })} required />
              <div><label>Giá bán sau VAT</label><input type="number" value={newDeal.cars[0].priceAFVAT} onChange={e => setNewDeal({ ...newDeal, cars: [{ ...newDeal.cars[0], priceAFVAT: e.target.value }] })} /></div>
            </div>
            <button type="submit" className="btn">Tạo Giao dịch bán lẻ</button>
          </form>

          <div className="split-2">
            <div className="card">
              <div className="toolbar">
                <input placeholder="Số GD..." value={dealFilter.dealNo} onChange={e => setDealFilter({ ...dealFilter, dealNo: e.target.value })} style={{ width: 120 }} />
                <input placeholder="Mã ĐL..." value={dealFilter.dealerCode} onChange={e => setDealFilter({ ...dealFilter, dealerCode: e.target.value })} style={{ width: 110 }} />
                <input placeholder="Khách hàng..." value={dealFilter.customerName} onChange={e => setDealFilter({ ...dealFilter, customerName: e.target.value })} style={{ flex: 1 }} />
                <button type="button" className="btn sm" onClick={loadDeals}>Tìm kiếm</button>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Số GD</th><th>ĐL</th><th>Khách hàng</th><th>Số xe</th><th>Tổng tiền</th><th></th></tr></thead>
                  <tbody>
                    {dealsPager.slice.map(d => (
                      <tr key={d.dealNo} className={`clickable ${curDeal?.dealNo === d.dealNo ? 'selected-row' : ''}`} onClick={() => openDealDetail(d.dealNo)}>
                        <td className="mono"><b>{d.dealNo}</b></td>
                        <td>{d.dealerCode}</td>
                        <td>{d.buyerName || '—'}</td>
                        <td>{d.carCount}</td>
                        <td className="right">{fmtMoney(d.totalPrice)}</td>
                        <td onClick={e => e.stopPropagation()}><button type="button" className="btn xs ghost" onClick={() => openDealDetail(d.dealNo)}>Chi tiết</button></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <Pager page={dealsPager.page} pageSize={dealsPager.pageSize} total={dealsPager.total} pageSizeOptions={dealsPager.pageSizeOptions} onPageSize={dealsPager.setPageSize} onPage={dealsPager.setPage} />
            </div>

            <div className="card">
              <h3 className="card-title" style={{ marginBottom: 10 }}>{curDeal ? `Chi tiết Giao dịch: ${curDeal.dealNo}` : 'Chọn 1 giao dịch bên trái để sửa'}</h3>
              {curDeal && (
                <>
                  <div className="form-grid">
                    <div><label>Số GD ĐL</label><input value={curDeal.dealNoUser} onChange={e => setCurDeal({ ...curDeal, dealNoUser: e.target.value })} /></div>
                    <div><label>Mã KH mua</label><input value={curDeal.customerCodeBuyer} onChange={e => setCurDeal({ ...curDeal, customerCodeBuyer: e.target.value })} /></div>
                    <div><label>Loại bán</label><input value={curDeal.salesType} onChange={e => setCurDeal({ ...curDeal, salesType: e.target.value })} /></div>
                    <PickerField label="Ngân hàng" type="bank" value={curDeal.bankCode} onChange={v => setCurDeal({ ...curDeal, bankCode: v })} />
                  </div>
                  <div className="table-wrap" style={{ marginBottom: 10 }}>
                    <table>
                      <thead><tr><th>CarId</th><th>Biển số</th><th>Ngày giao</th><th>Số HĐ KH</th></tr></thead>
                      <tbody>
                        {dealLines.map((c, idx) => (
                          <tr key={c.carId}>
                            <td className="mono">{c.carId}</td>
                            <td><input value={c.plateNo} onChange={e => { const ls = [...dealLines]; ls[idx].plateNo = e.target.value; setDealLines(ls) }} style={{ width: 95 }} /></td>
                            <td><input type="date" value={c.deliveryDate} onChange={e => { const ls = [...dealLines]; ls[idx].deliveryDate = e.target.value; setDealLines(ls) }} /></td>
                            <td><input value={c.cusInvoiceNo} onChange={e => { const ls = [...dealLines]; ls[idx].cusInvoiceNo = e.target.value; setDealLines(ls) }} style={{ width: 95 }} /></td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                  <button type="button" className="btn" onClick={saveDealEdit}>Lưu thay đổi Giao dịch & Biển số</button>
                </>
              )}
            </div>
          </div>
        </>
      )}

      {tab === 'screens' && <ScreenListPanel screens={SALES_SCREENS} title="Danh mục màn hình Bán hàng & Phân phối" />}
    </div>
  )
}
