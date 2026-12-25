import React, { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, PageHeader, Pager, PickerField, PopupPickerModal, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { useVinaPageExport } from '../vinacore-ui'

const SALES_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'sales')

export default function SalesModulePage() {
  const nav = useNavigate()
  const [tab, setTab] = useQueryTab('so', ['so', 'dc', 'do', 'deal', 'screens'])
  const [msg, setMsg] = useState(null)

  // 1. Sales Orders
  const [soList, setSoList] = useState([])
  const [soFilter, setSoFilter] = useState({ status: '', type: '', dealer: '' })
  const [soForm, setSoForm] = useState({
    dealerCode: '', orderType: 'Plan', payType: 'VONDAILY',
    lines: [{ modelCode: '', specCode: '', colorCode: '', contractType: 'NORMAL', yearProduction: String(new Date().getFullYear()), requestedQuantity: 1, requestedDate: todayIso(), unitPrice: 650000000, remarkDL: '' }]
  })
  const [soPickLine, setSoPickLine] = useState(null)

  // 2. Dealer Contracts
  const [dcList, setDcList] = useState([])
  const [dcFilter, setDcFilter] = useState({ status: '', dealer: '' })
  const [dcForm, setDcForm] = useState({
    dealerContractNo: '', dealerContractNoUser: '', dealerCode: '', contractDate: todayIso(),
    cars: [{ carId: '', unitPrice: 650000000 }]
  })

  // 3. Delivery Orders
  const [doList, setDoList] = useState([])
  const [doFilter, setDoFilter] = useState({ status: '', dealer: '' })
  const [doForm, setDoForm] = useState({ dealerCode: '', deliveryAddress: '', transportCompanyName: '', transportCompanyPhoneNo: '', transportCompanyFaxNo: '', cars: [{ vin: '', modelCode: '' }] })

  // 4. Giao dịch bán lẻ
  const [deals, setDeals] = useState([])
  const [dealFilter, setDealFilter] = useState({ dealerCode: '', dealNo: '', customerName: '' })
  const [newDeal, setNewDeal] = useState({
    dealerCode: '', dealNoUser: '', customerCodeBuyer: 'KH001', salesType: '', flagPDI: '1', reasonNotPDI: '',
    cars: [{ carId: '', cusInvoiceNo: '', cusInvoiceDate: todayIso(), osHddtInvoiceCode: '', osHddtInvoiceLink: '', priceAFVAT: 680000000 }]
  })
  const [dealSalesTypes, setDealSalesTypes] = useState([])
  const [dealFiles, setDealFiles] = useState([])
  const [dealContractNo, setDealContractNo] = useState('')
  const [dealContract, setDealContract] = useState(null)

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
  const loadDealSalesTypes = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.dealSalesTypes(); setDealSalesTypes(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const setDealCar = (patch) => setNewDeal(p => ({ ...p, cars: [{ ...p.cars[0], ...patch }] }))
  const addDealFiles = async (e) => {
    const input = e.target
    try {
      for (const file of Array.from(input.files)) {
        const dataUrl = await new Promise((resolve, reject) => {
          const reader = new FileReader()
          reader.onload = () => resolve(reader.result)
          reader.onerror = () => reject(new Error(`Không đọc được file ${file.name}`))
          reader.readAsDataURL(file)
        })
        const up = await api.dealFileUpload(file.name, dataUrl.split(',')[1])
        setDealFiles(p => [...p, { dlsFilePath: up.filePath, dlsFileName: file.name }])
      }
    } catch (err) { setMsg({ ok: false, text: err.message }) }
    input.value = ''
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'so') loadSo()
      else if (tab === 'dc') loadDc()
      else if (tab === 'do') loadDo()
      else if (tab === 'deal') { loadDeals(); loadDealSalesTypes() }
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

  const openSoDetail = (rowOrCode) => {
    const code = typeof rowOrCode === 'string' ? rowOrCode : rowOrCode?.soCode
    if (code) nav(`/mod/sales/so/${encodeURIComponent(code)}`)
  }

  const doSoAct = async (code, act, body) => {
    try {
      let payload = body
      if (act === 'approve1' && !payload?.lines) {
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
      await api.salesOrderAction(code, act, payload)
      setMsg({ ok: true, text: `Đã cập nhật đơn đặt hàng ${code}` })
      await loadSo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const openDcDetail = (rowOrNo) => {
    const no = typeof rowOrNo === 'string' ? rowOrNo : rowOrNo?.dealerContractNo
    if (no) nav(`/mod/sales/dc/${encodeURIComponent(no)}`)
  }

  const doDcAct = async (no, act) => {
    try {
      await api.dealerContractAction(no, act, {})
      setMsg({ ok: true, text: `Đã cập nhật Hợp đồng ${no}` })
      await loadDc()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openDoDetail = (doNo) => {
    if (doNo) nav(`/mod/sales/do/${encodeURIComponent(doNo)}`)
  }

  const doDoAct = async (no, level, body = { Approve: true }) => {
    try {
      if (level === 1) await api.deliveryOrderApprove1(no, body)
      else await api.deliveryOrderApprove2(no, body)
      setMsg({ ok: true, text: `Đã cập nhật Lệnh xuất xe ${no}` })
      await loadDo()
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
      const r = await api.deliveryOrderCreate({ ...doForm, cars })
      setMsg({ ok: true, text: `Đã tạo Lệnh xuất xe ${r.doNo} (${r.cars} xe)` })
      setDoForm(p => ({ ...p, cars: [{ vin: '', modelCode: '' }] }))
      loadDo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const openDealDetail = (dealNo) => {
    if (dealNo) nav(`/mod/sales/deal/${encodeURIComponent(dealNo)}`)
  }

  const createNewDeal = async (e) => {
    e.preventDefault()
    try {
      const cars = newDeal.cars.filter(c => c.carId.trim()).map(c => ({
        carId: c.carId.trim(), priceAFVAT: Number(c.priceAFVAT) || 0,
        // Chỉ được ghi hóa đơn khách khi giao dịch có file đính kèm.
        ...(dealFiles.length > 0 ? {
          cusInvoiceNo: c.cusInvoiceNo || null, cusInvoiceDate: (c.cusInvoiceNo && c.cusInvoiceDate) || null,
          oS_HDDT_InvoiceCode: c.osHddtInvoiceCode || null, oS_HDDT_InvoiceLink: c.osHddtInvoiceLink || null
        } : {})
      }))
      if (dealContract) cars.forEach(c => { c.ctrCarId = dealContract.ctrCarId })
      const body = {
        dealerCode: newDeal.dealerCode, dealNoUser: newDeal.dealNoUser || null,
        customerCodeBuyer: newDeal.customerCodeBuyer, salesType: newDeal.salesType,
        ...(dealContract ? { dlrContractNo: dealContract.no, customerCodeDriver: newDeal.customerCodeBuyer, customerCodeHolder: newDeal.customerCodeBuyer } : {}),
        flagPDI: newDeal.flagPDI, reasonNotPDI: newDeal.flagPDI === '0' ? newDeal.reasonNotPDI : null, cars, attachFiles: dealFiles
      }
      const r = await api.dealerDealCreate(body).catch(err => {
        if (!err.data?.isWarning) throw err
        return window.confirm(`${err.message} Bạn vẫn muốn lưu?`) ? api.dealerDealCreate({ ...body, confirmColorMismatch: true }) : null
      })
      if (!r) return
      setMsg({ ok: true, text: `Đã tạo Giao dịch bán lẻ ${r.dealNo} (${r.cars} xe)` })
      clearDealContract()
      setDealFiles([])
      loadDeals()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const clearDealContract = () => { setDealContract(null); setDealContractNo('') }

  // Lập giao dịch từ hợp đồng bán lẻ đã duyệt: lấy khách hàng, số HĐ và các dòng xe còn lại.
  const loadDealContract = async () => {
    const no = dealContractNo.trim().toUpperCase()
    if (!no) return
    try {
      const r = await api.retailContractsApproved(no)
      const contract = r.items.find(x => x.dlrContractNo.toUpperCase() === no)
      const cars = r.cars.filter(x => x.dlrContractNo.toUpperCase() === no)
      if (!contract || cars.length === 0) {
        setDealContract(null)
        setMsg({ ok: false, text: `Hợp đồng ${no} không có, chưa duyệt hoặc đã giao hết xe.` })
        return
      }
      setDealContract({ no, cars, ctrCarId: cars[0].ctrCarId })
      setNewDeal(p => ({ ...p, dealerCode: contract.dealerCode, dealNoUser: contract.dlrContractNoUser || '', customerCodeBuyer: contract.customerCode }))
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const buildSalesExportPayload = useCallback(() => {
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
  }, [tab, soList, dcList, doList, deals])

  useVinaPageExport({
    title: tab === 'so' ? 'Đơn đặt hàng Đại lý (SOR)' : tab === 'dc' ? 'Hợp đồng đại lý (DC)' : tab === 'do' ? 'Lệnh xuất xe (DO)' : tab === 'deal' ? 'Giao dịch bán lẻ' : 'Danh mục Màn hình Bán hàng',
    onExportExcel: () => exportTableXlsx(buildSalesExportPayload()),
    onExportPdf: () => exportTablePdf(buildSalesExportPayload()),
  }, [buildSalesExportPayload, tab])

  return (
    <div>
      <PageHeader
        title="Bán hàng & Phân phối Đại lý"
        subtitle="Quản lý Đơn đặt hàng (SOR), Hợp đồng đại lý (DC), Lệnh xuất xe (DO) và Giao dịch bán lẻ"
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
              <table data-no-row-detail="true">
                <thead><tr><th>Số SO</th><th>Đại lý</th><th>Loại</th><th>Hình thức TT</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {soPager.slice.map(o => (
                    <tr key={o.soCode} data-no-row-detail="true" className="clickable" onClick={() => openSoDetail(o)}>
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
              <table data-no-row-detail="true">
                <thead><tr><th>Số HĐ</th><th>Đại lý</th><th>Ngày HĐ</th><th>Số xe</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {dcPager.slice.map(c => (
                    <tr key={c.dealerContractNo} data-no-row-detail="true" className="clickable" onClick={() => openDcDetail(c)}>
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
              <PickerField label="Đại lý nhận" type="dealer" value={doForm.dealerCode} onChange={v => setDoForm({ ...doForm, dealerCode: v })} onPickRow={r => setDoForm(p => ({ ...p, deliveryAddress: r.dealerAddress01 || '' }))} required />
              <div><label>Địa chỉ giao hàng</label><input value={doForm.deliveryAddress} onChange={e => setDoForm({ ...doForm, deliveryAddress: e.target.value })} /></div>
              <div><label>Hãng vận tải</label><input value={doForm.transportCompanyName} onChange={e => setDoForm({ ...doForm, transportCompanyName: e.target.value })} /></div>
              <div><label>Điện thoại hãng vận tải</label><input value={doForm.transportCompanyPhoneNo} onChange={e => setDoForm({ ...doForm, transportCompanyPhoneNo: e.target.value })} /></div>
              <div><label>Số fax hãng vận tải</label><input value={doForm.transportCompanyFaxNo} onChange={e => setDoForm({ ...doForm, transportCompanyFaxNo: e.target.value })} /></div>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>Mã xe / VIN *</th><th>Model</th><th></th></tr></thead>
                <tbody>
                  {doForm.cars.map((c, idx) => (
                    <tr key={idx}>
                      <td><PickerField type="car" value={c.vin} onChange={v => { const cs = [...doForm.cars]; cs[idx].vin = v; setDoForm({ ...doForm, cars: cs }) }} onPickRow={r => { const cs = [...doForm.cars]; cs[idx].modelCode = r.modelCode || ''; setDoForm({ ...doForm, cars: cs }) }} /></td>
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
              <table data-no-row-detail="true">
                <thead><tr><th>Số DO</th><th>Đại lý</th><th>ĐVVC</th><th>Số xe</th><th>Trạng thái</th><th>Ngày tạo</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {doPager.slice.map(o => (
                    <tr key={o.doNo} data-no-row-detail="true" className="clickable" onClick={() => openDoDetail(o.doNo)}>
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
        </>
      )}

      {tab === 'deal' && (
        <>
          <form className="card" onSubmit={createNewDeal}>
            <div className="section-h"><span>Tạo Giao dịch bán lẻ mới</span></div>
            <div className="form-grid">
              <div><label>Hợp đồng bán lẻ</label>
                <div className="picker-box">
                  <input value={dealContractNo} onChange={e => { setDealContractNo(e.target.value); setDealContract(null) }} placeholder="Số hợp đồng đã duyệt" />
                  <button type="button" className="btn ghost sm" onClick={loadDealContract}>Lấy từ HĐ</button>
                </div>
              </div>
              {dealContract && (
                <div><label>Xe trong hợp đồng</label>
                  <select value={dealContract.ctrCarId} onChange={e => setDealContract({ ...dealContract, ctrCarId: e.target.value })}>
                    {dealContract.cars.map(c => <option key={c.ctrCarId} value={c.ctrCarId}>{`${c.ctrCarId} — ${c.modelCode} / ${c.specCode || '—'} / ${c.colorPairVn || c.colorCode || '—'}`}</option>)}
                  </select>
                </div>
              )}
              <PickerField label="Đại lý" type="dealer" value={newDeal.dealerCode} onChange={v => setNewDeal({ ...newDeal, dealerCode: v })} required />
              <div><label>Số GD nội bộ ĐL *</label><input value={newDeal.dealNoUser} onChange={e => setNewDeal({ ...newDeal, dealNoUser: e.target.value })} required /></div>
              <div><label>Mã KH mua *</label><input value={newDeal.customerCodeBuyer} onChange={e => setNewDeal({ ...newDeal, customerCodeBuyer: e.target.value })} required /></div>
              <div><label>Loại bán *</label><select value={newDeal.salesType} onChange={e => setNewDeal({ ...newDeal, salesType: e.target.value })} required><option value="">Chọn loại bán</option>{dealSalesTypes.map(s => <option key={s.salesType} value={s.salesType}>{`${s.salesType} — ${s.salesTypeNameVN || s.salesTypeName || ''}`}</option>)}</select></div>
              <PickerField label="CarId / VIN" type="car" value={newDeal.cars[0].carId} onChange={v => setNewDeal({ ...newDeal, cars: [{ ...newDeal.cars[0], carId: v }] })} required />
              <div><label>Giá bán sau VAT</label><input type="number" value={newDeal.cars[0].priceAFVAT} onChange={e => setNewDeal({ ...newDeal, cars: [{ ...newDeal.cars[0], priceAFVAT: e.target.value }] })} /></div>
              <div><label>PDI</label><select value={newDeal.flagPDI} onChange={e => setNewDeal({ ...newDeal, flagPDI: e.target.value })}><option value="1">Đã PDI</option><option value="0">Không PDI</option></select></div>
              {newDeal.flagPDI === '0' && <div><label>Lý do không PDI *</label><input value={newDeal.reasonNotPDI} onChange={e => setNewDeal({ ...newDeal, reasonNotPDI: e.target.value })} required /></div>}
              <div><label>File đính kèm</label><input type="file" multiple onChange={addDealFiles} />
                {dealFiles.map(f => <div key={f.dlsFilePath}>{f.dlsFileName} <button type="button" className="btn xs ghost" onClick={() => setDealFiles(p => p.filter(x => x !== f))}>Bỏ</button></div>)}
              </div>
              {dealFiles.length > 0 && (
                <>
                  <div><label>Số hóa đơn khách</label><input value={newDeal.cars[0].cusInvoiceNo} onChange={e => setDealCar({ cusInvoiceNo: e.target.value })} /></div>
                  <div><label>Ngày hóa đơn khách</label><input type="date" value={newDeal.cars[0].cusInvoiceDate} onChange={e => setDealCar({ cusInvoiceDate: e.target.value })} /></div>
                  <div><label>Mã tra cứu hóa đơn</label><input value={newDeal.cars[0].osHddtInvoiceCode} onChange={e => setDealCar({ osHddtInvoiceCode: e.target.value })} /></div>
                  <div><label>Link tra cứu hóa đơn</label><input value={newDeal.cars[0].osHddtInvoiceLink} onChange={e => setDealCar({ osHddtInvoiceLink: e.target.value })} /></div>
                </>
              )}
            </div>
            <button type="submit" className="btn">Tạo Giao dịch bán lẻ</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Số GD..." value={dealFilter.dealNo} onChange={e => setDealFilter({ ...dealFilter, dealNo: e.target.value })} style={{ width: 140 }} />
              <input placeholder="Mã ĐL..." value={dealFilter.dealerCode} onChange={e => setDealFilter({ ...dealFilter, dealerCode: e.target.value })} style={{ width: 130 }} />
              <input placeholder="Khách hàng..." value={dealFilter.customerName} onChange={e => setDealFilter({ ...dealFilter, customerName: e.target.value })} style={{ flex: 1 }} />
              <button type="button" className="btn sm" onClick={loadDeals}>Tìm kiếm</button>
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Số GD</th><th>ĐL</th><th>Khách hàng</th><th>Số xe</th><th>Tổng tiền</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {dealsPager.slice.map(d => (
                    <tr key={d.dealNo} data-no-row-detail="true" className="clickable" onClick={() => openDealDetail(d.dealNo)}>
                      <td className="mono"><b>{d.dealNo}</b></td>
                      <td>{d.dealerCode}</td>
                      <td>{d.buyerName || '—'}</td>
                      <td>{d.carCount}</td>
                      <td className="right">{fmtMoney(d.totalPrice)}</td>
                      <td onClick={e => e.stopPropagation()}><button type="button" className="btn xs ghost" onClick={() => openDealDetail(d.dealNo)}>Chi tiết</button></td>
                    </tr>
                  ))}
                  {deals.length === 0 && <tr><td colSpan={6} className="muted center">Không có giao dịch bán lẻ.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={dealsPager.page} pageSize={dealsPager.pageSize} total={dealsPager.total} pageSizeOptions={dealsPager.pageSizeOptions} onPageSize={dealsPager.setPageSize} onPage={dealsPager.setPage} />
          </div>
        </>
      )}

      {tab === 'screens' && <ScreenListPanel screens={SALES_SCREENS} title="Danh mục màn hình Bán hàng & Phân phối" />}
    </div>
  )
}
