import React, { useEffect, useState } from 'react'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { Icon, StatusTimeline, WorkflowStepper } from '../components/EnterprisePrimitives'

const SER_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'service')
const RO_FLOW = ['HRO', 'INGA', 'RPRD', 'CEND', 'PAID', 'FNS']
const RO_STEP_NAMES = {
  HRO: 'Đã có RO (HRO)',
  INGA: 'Vào xưởng (INGA)',
  RPRD: 'Sửa xong (RPRD)',
  CEND: 'Kiểm tra cuối (CEND)',
  PAID: 'Thanh toán (PAID)',
  FNS: 'Hoàn tất (FNS)',
}

export default function ServiceModulePage() {
  const [tab, setTab] = useQueryTab('ro', ['ro', 'parts', 'screens'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')

  // 1. Repair Orders
  const [ros, setRos] = useState([])
  const [roFilter, setRoFilter] = useState({ status: '', plate: '' })
  const [roForm, setRoForm] = useState({
    dealerCode: '', licensePlate: '', vin: '', cusName: '', km: '15000',
    assistant: 'CVDV01', levelOfInspection: '1', cusRequest: 'Bảo dưỡng định kỳ', cusWaiting: true,
    services: [{ serCode: 'BD15K', serName: 'Bảo dưỡng 15.000 km', cause: 'Định kỳ', engineer: 'KTV01', expenseType: 'ROREPAIR', rOType: 'BDD', amount: 450000 }],
    parts: [{ partCode: 'OIL-5W30', partName: 'Dầu động cơ 5W30', unit: 'Lít', needQty: 4, unitPrice: 180000, expenseType: 'ROREPAIR' }]
  })
  const [roDetail, setRoDetail] = useState(null)
  const [roRejectNote, setRoRejectNote] = useState('')

  // 2. Parts Stock-In & Order Parts
  const [stockIns, setStockIns] = useState([])
  const [orderParts, setOrderParts] = useState([])
  const [ptQ, setPtQ] = useState('')
  const [partDocDetail, setPartDocDetail] = useState(null)

  const loadRos = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.repairOrders(roFilter); setRos(r.items); return r.items }
    catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }
  const loadParts = async () => {
    if (!(await isAuthenticated())) return
    try {
      const [si, op] = await Promise.all([api.serStockIns({ stockInNo: ptQ }), api.serOrderParts({})])
      setStockIns(si.items); setOrderParts(op.items)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const openRoDetail = async (roNo) => {
    try {
      setRoRejectNote('')
      setRoDetail(await api.repairOrderGet(roNo))
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'ro') loadRos()
      else if (tab === 'parts') loadParts()
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab])

  const roPager = useClientPager(ros, 15)
  const stockInPager = useClientPager(stockIns, 15)
  const orderPartsPager = useClientPager(orderParts, 15)

  const createRo = async (e) => {
    e.preventDefault()
    try {
      const services = roForm.services.filter(s => s.serCode.trim()).map(s => ({ ...s, amount: Number(s.amount) || 0 }))
      const parts = roForm.parts.filter(p => p.partCode.trim()).map(p => ({ ...p, needQty: Number(p.needQty) || 1, unitPrice: Number(p.unitPrice) || 0 }))
      const r = await api.repairOrderCreate({ ...roForm, services, parts })
      const roNo = r.roNo || r.rONo || r.RONo || ''
      setMsg({ ok: true, text: `Đã tạo Lệnh sửa chữa ${roNo}` })
      setRoForm(p => ({ ...p, licensePlate: '', cusName: '' }))
      loadRos()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const advRo = async (no, nextStatus, refreshDetail = false) => {
    try {
      const extra = nextStatus === 'PAID' ? { isCusPaymentAll: '1' } : {}
      await api.repairOrderAdvance(no, nextStatus, extra)
      setMsg({ ok: true, text: `Đã chuyển ${no} → ${nextStatus}` })
      await loadRos()
      if (refreshDetail) await openRoDetail(no)
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createRoFromQuote = async (no, refreshDetail = false) => {
    try {
      await api.repairOrderCreateRo(no)
      setMsg({ ok: true, text: `Đã lập RO chính thức cho ${no}` })
      await loadRos()
      if (refreshDetail) await openRoDetail(no)
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const branchRoStatus = async (no, toStatus, refreshDetail = false) => {
    try {
      if (toStatus === 'REJ' && !roRejectNote.trim()) {
        setMsg({ ok: false, text: 'Vui lòng nhập lý do hủy lệnh sửa chữa.' })
        return
      }
      await api.repairOrderSetStatus(no, toStatus)
      setMsg({ ok: true, text: `Đã cập nhật trạng thái ${no} → ${toStatus}` })
      await loadRos()
      if (refreshDetail) await openRoDetail(no)
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setMsg(null)
    try {
      let payload
      if (tab === 'ro') {
        payload = {
          title: 'Danh sách Lệnh sửa chữa Xưởng (RO)',
          subtitle: `Tổng số ${ros.length} lệnh sửa chữa`,
          sheetName: 'LenhSuaChua_RO',
          columns: ['Số RO', 'Biển số', 'Khách hàng', 'Số CV', 'Số PT', 'Tổng tiền', 'Trạng thái'],
          rows: ros.map(r => [r.roNo || r.rONo || r.RONo || '', r.licensePlate || '', r.cusName || '—', String(r.services ?? 0), String(r.parts ?? 0), fmtMoney(r.total), r.status || '']),
        }
      } else if (tab === 'parts') {
        payload = {
          title: 'Phiếu nhập kho & Đơn đặt hàng Phụ tùng',
          subtitle: `${stockIns.length} phiếu nhập kho · ${orderParts.length} đơn đặt phụ tùng`,
          sheetName: 'KhoPhuTung',
          columns: ['Số phiếu nhập', 'Đại lý', 'Nhà cung cấp', 'Ngày nhập', 'Tổng tiền'],
          rows: stockIns.map(x => [x.stockInNo || '—', x.dealerCode || '—', x.supplierCode || '—', fmtDate(x.stockInDate || x.createdDate), fmtMoney(x.totalAmount || x.amount)]),
        }
      } else {
        payload = {
          title: 'Danh mục Màn hình Dịch vụ Xưởng',
          subtitle: `Tổng số ${SER_SCREENS.length} màn hình`,
          sheetName: 'ManHinhDichVu',
          columns: ['STT', 'Tên màn hình', 'Mã chức năng'],
          rows: SER_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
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

  return (
    <div>
      <PageHeader
        title="Dịch vụ Xưởng & Phụ tùng"
        subtitle="Tiếp nhận xe, quản lý Lệnh sửa chữa (RO), Công việc, Phụ tùng và Kho phụ tùng xưởng"
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'In / Tải PDF'}
            </button>
          </div>
        }
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'ro', label: 'Lệnh sửa chữa (RO)', count: ros.length },
          { key: 'parts', label: 'Kho phụ tùng & Đặt hàng PT', count: stockIns.length },
          { key: 'screens', label: 'Danh mục màn Dịch vụ', count: SER_SCREENS.length },
        ]}
      />

      {tab === 'ro' && (
        <>
          <form className="card" onSubmit={createRo}>
            <div className="section-h"><span>Tiếp nhận & Tạo Lệnh sửa chữa mới</span></div>
            <div className="form-grid">
              <PickerField label="Đại lý" type="dealer" value={roForm.dealerCode} onChange={v => setRoForm({ ...roForm, dealerCode: v })} required />
              <div><label>Biển số xe *</label><input value={roForm.licensePlate} onChange={e => setRoForm({ ...roForm, licensePlate: e.target.value })} placeholder="30A-12345" required /></div>
              <PickerField
                label="Số khung VIN"
                type="customerVin"
                value={roForm.vin}
                onChange={v => setRoForm({ ...roForm, vin: v })}
                onPickRow={r => setRoForm(p => ({
                  ...p,
                  vin: r.vin || p.vin,
                  licensePlate: r.plateNo || p.licensePlate,
                  cusName: r.cusName || p.cusName,
                  dealerCode: r.dealerCode || p.dealerCode,
                  km: r.currentKm !== '' && r.currentKm !== undefined ? String(r.currentKm) : p.km,
                }))}
              />
              <div><label>Tên khách hàng</label><input value={roForm.cusName} onChange={e => setRoForm({ ...roForm, cusName: e.target.value })} placeholder="Nguyễn Văn A" /></div>
              <div><label>Số Km</label><input value={roForm.km} onChange={e => setRoForm({ ...roForm, km: e.target.value })} /></div>
              <div><label>Cố vấn DV *</label><input value={roForm.assistant} onChange={e => setRoForm({ ...roForm, assistant: e.target.value })} required /></div>
              <div><label>Cấp kiểm tra *</label><select value={roForm.levelOfInspection} onChange={e => setRoForm({ ...roForm, levelOfInspection: e.target.value })}><option value="1">Cấp 1</option><option value="2">Cấp 2</option><option value="3">Cấp 3</option></select></div>
              <div><label>Yêu cầu KH</label><input value={roForm.cusRequest} onChange={e => setRoForm({ ...roForm, cusRequest: e.target.value })} /></div>
            </div>

            <div className="section-h">
              <span>Công việc dịch vụ</span>
              <button type="button" className="btn xs ghost" onClick={() => setRoForm(p => ({ ...p, services: [...p.services, { serCode: '', serName: '', cause: '', engineer: 'KTV01', expenseType: 'ROREPAIR', rOType: 'SCC', amount: 0 }] }))}>+ Thêm công việc</button>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>Mã CV *</th><th>Tên công việc</th><th>KTV</th><th>Loại RO</th><th>Chi phí</th><th>Tiền công</th><th></th></tr></thead>
                <tbody>
                  {roForm.services.map((s, idx) => (
                    <tr key={idx}>
                      <td><input value={s.serCode} onChange={e => { const ls = [...roForm.services]; ls[idx].serCode = e.target.value; setRoForm({ ...roForm, services: ls }) }} style={{ width: 90 }} required /></td>
                      <td><input value={s.serName} onChange={e => { const ls = [...roForm.services]; ls[idx].serName = e.target.value; setRoForm({ ...roForm, services: ls }) }} /></td>
                      <td><input value={s.engineer} onChange={e => { const ls = [...roForm.services]; ls[idx].engineer = e.target.value; setRoForm({ ...roForm, services: ls }) }} style={{ width: 80 }} /></td>
                      <td><select value={s.rOType} onChange={e => { const ls = [...roForm.services]; ls[idx].rOType = e.target.value; setRoForm({ ...roForm, services: ls }) }}><option value="BDD">BDD</option><option value="SCC">SCC</option><option value="SCD">SCD</option><option value="PDI">PDI</option></select></td>
                      <td><select value={s.expenseType} onChange={e => { const ls = [...roForm.services]; ls[idx].expenseType = e.target.value; setRoForm({ ...roForm, services: ls }) }}><option value="ROREPAIR">Khách trả</option><option value="ROWARRANTY">Bảo hành</option><option value="ROINSURANCE">Bảo hiểm</option><option value="LOCAL">Nội bộ</option></select></td>
                      <td><input type="number" value={s.amount} onChange={e => { const ls = [...roForm.services]; ls[idx].amount = e.target.value; setRoForm({ ...roForm, services: ls }) }} style={{ width: 100 }} /></td>
                      <td>{roForm.services.length > 1 && <button type="button" className="btn xs danger" onClick={() => setRoForm(p => ({ ...p, services: p.services.filter((_, i) => i !== idx) }))}>×</button>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="section-h">
              <span>Phụ tùng / Vật tư</span>
              <button type="button" className="btn xs ghost" onClick={() => setRoForm(p => ({ ...p, parts: [...p.parts, { partCode: '', partName: '', unit: 'Cái', needQty: 1, unitPrice: 0, expenseType: 'ROREPAIR' }] }))}>+ Thêm phụ tùng</button>
            </div>
            <div className="table-wrap" style={{ marginBottom: 10 }}>
              <table>
                <thead><tr><th>Mã PT</th><th>Tên phụ tùng</th><th>ĐVT</th><th>SL</th><th>Đơn giá</th><th></th></tr></thead>
                <tbody>
                  {roForm.parts.map((pt, idx) => (
                    <tr key={idx}>
                      <td><input value={pt.partCode} onChange={e => { const ls = [...roForm.parts]; ls[idx].partCode = e.target.value; setRoForm({ ...roForm, parts: ls }) }} style={{ width: 110 }} /></td>
                      <td><input value={pt.partName} onChange={e => { const ls = [...roForm.parts]; ls[idx].partName = e.target.value; setRoForm({ ...roForm, parts: ls }) }} /></td>
                      <td><input value={pt.unit} onChange={e => { const ls = [...roForm.parts]; ls[idx].unit = e.target.value; setRoForm({ ...roForm, parts: ls }) }} style={{ width: 65 }} /></td>
                      <td><input type="number" min="1" value={pt.needQty} onChange={e => { const ls = [...roForm.parts]; ls[idx].needQty = e.target.value; setRoForm({ ...roForm, parts: ls }) }} style={{ width: 65 }} /></td>
                      <td><input type="number" value={pt.unitPrice} onChange={e => { const ls = [...roForm.parts]; ls[idx].unitPrice = e.target.value; setRoForm({ ...roForm, parts: ls }) }} style={{ width: 105 }} /></td>
                      <td><button type="button" className="btn xs danger" onClick={() => setRoForm(p => ({ ...p, parts: p.parts.filter((_, i) => i !== idx) }))}>×</button></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <button type="submit" className="btn">Tạo Lệnh sửa chữa (RO)</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input placeholder="Biển số..." value={roFilter.plate} onChange={e => setRoFilter({ ...roFilter, plate: e.target.value })} />
              <select value={roFilter.status} onChange={e => setRoFilter({ ...roFilter, status: e.target.value })}>
                <option value="">Tất cả TT</option>
                {RO_FLOW.map(s => <option key={s} value={s}>{s}</option>)}
              </select>
              <button type="button" className="btn sm" onClick={loadRos}>Tìm RO</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số RO</th><th>Biển số</th><th>Khách hàng</th><th>CV / PT</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {roPager.slice.map(r => {
                    const roNo = r.roNo || r.rONo || r.RONo
                    const idx = RO_FLOW.indexOf(r.status)
                    const next = idx >= 0 && idx < RO_FLOW.length - 1 ? RO_FLOW[idx + 1] : null
                    return (
                      <tr key={roNo} className="clickable" onClick={() => openRoDetail(roNo)}>
                        <td className="mono"><b>{roNo}</b></td>
                        <td>{r.licensePlate}</td>
                        <td>{r.cusName || '—'}</td>
                        <td>{r.services} CV / {r.parts} PT</td>
                        <td className="right">{fmtMoney(r.total)}</td>
                        <td><StatusBadge value={r.status} /></td>
                        <td className="row" onClick={e => e.stopPropagation()}>
                          <button type="button" className="btn xs ghost" onClick={() => openRoDetail(roNo)}>Chi tiết</button>
                          {(r.status === 'CRE' || r.status === 'PRT') && <button type="button" className="btn xs success" onClick={() => createRoFromQuote(roNo)}>Tạo RO</button>}
                          {next && <button type="button" className="btn xs" onClick={() => advRo(roNo, next)}>→ {next}</button>}
                        </td>
                      </tr>
                    )
                  })}
                  {ros.length === 0 && <tr><td colSpan={7} className="muted center">Không có dữ liệu lệnh sửa chữa.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={roPager.page} pageSize={roPager.pageSize} total={roPager.total} pageSizeOptions={roPager.pageSizeOptions} onPageSize={roPager.setPageSize} onPage={roPager.setPage} />
          </div>

          {roDetail && (() => {
            const curNo = roDetail.ro?.roNo || roDetail.ro?.rONo || roDetail.roNo || roDetail.rONo || ''
            const curStatus = roDetail.ro?.status ?? roDetail.status ?? ''
            const curIdx = RO_FLOW.indexOf(curStatus)
            const nextStatus = curIdx >= 0 && curIdx < RO_FLOW.length - 1 ? RO_FLOW[curIdx + 1] : null
            const hdr = roDetail.ro || roDetail
            const hasWarrantyLine = (roDetail.services || []).some(s => String(s.expenseType || '').toUpperCase() === 'ROWARRANTY')
            const isPaused = hdr.flagPause === '0'
            const hasLoyaltyCard = Boolean(hdr.cardNo && String(hdr.cardNo).trim())
            const hasReception = Boolean(hdr.receptionFNo && String(hdr.receptionFNo).trim())
            const canReject = !['RPRD', 'PAID', 'FNS', 'REJ'].includes(curStatus)

            const timelineEvents = [
              { stage: 'CRE/HRO', title: 'Tiếp nhận & Lập RO', actor: hdr.roCreateBy || hdr.createdBy || hdr.creator || 'CVDV', time: fmtDate(hdr.roCreateDate || hdr.createdDate || hdr.checkInDate), note: `Cấp KT ${hdr.levelOfInspection || '1'}`, state: 'done' },
              { stage: 'INGA', title: 'Vào xưởng sửa chữa', time: fmtDate(hdr.startDate), note: isPaused ? 'Đang tạm dừng (FlagPause=0)' : undefined, state: curStatus === 'INGA' ? 'active' : hdr.startDate ? 'done' : 'pending' },
              { stage: 'RPRD', title: 'Hoàn thành kỹ thuật', time: fmtDate(hdr.finishedDate), note: hdr.totalActHours ? `${hdr.totalActHours} giờ công thực tế` : undefined, state: curStatus === 'RPRD' ? 'active' : hdr.finishedDate ? 'done' : 'pending' },
              { stage: 'CEND', title: 'Kiểm tra chất lượng cuối (QC)', time: fmtDate(hdr.checkEndDate), state: curStatus === 'CEND' ? 'active' : hdr.checkEndDate ? 'done' : 'pending' },
              { stage: 'PAID', title: 'Thu ngân thanh toán', time: fmtDate(hdr.paidCreatedDate), note: hasLoyaltyCard ? `Thẻ hội viên: ${hdr.cardNo}` : undefined, state: curStatus === 'PAID' ? 'active' : hdr.paidCreatedDate ? 'done' : 'pending' },
              { stage: 'FNS', title: 'Bàn giao xe hoàn tất', time: fmtDate(hdr.actualDeliveryDate), note: hasReception ? `Phiếu tiếp nhận: ${hdr.receptionFNo}` : undefined, state: curStatus === 'FNS' ? 'done' : 'pending' },
            ]
            if (curStatus === 'REJ') {
              timelineEvents.push({ stage: 'REJ', title: 'Lệnh sửa chữa đã hủy', actor: hdr.logLUBy, time: fmtDate(hdr.rejectedAt || hdr.logLUDateTime), note: hdr.rejectNote || 'Đã hủy lệnh', state: 'danger' })
            }

            return (
              <Modal
                title={`Chi tiết Lệnh sửa chữa: ${curNo}`}
                size="wide"
                onClose={() => setRoDetail(null)}
                footer={
                  <>
                    <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                      {(curStatus === 'CRE' || curStatus === 'PRT') && (
                        <button type="button" className="btn sm success" onClick={() => createRoFromQuote(curNo, true)}>
                          Tạo RO chính thức
                        </button>
                      )}
                      {nextStatus && (
                        <button type="button" className="btn sm success" onClick={() => advRo(curNo, nextStatus, true)}>
                          Chuyển → {RO_STEP_NAMES[nextStatus] || nextStatus}
                        </button>
                      )}
                      {canReject && (
                        <>
                          {curStatus !== 'W4P' && (
                            <button type="button" className="btn sm warning" onClick={() => branchRoStatus(curNo, 'W4P', true)}>Chờ phụ tùng</button>
                          )}
                          {curStatus === 'W4P' && (
                            <button type="button" className="btn sm" onClick={() => branchRoStatus(curNo, 'HPA', true)}>Đã có phụ tùng</button>
                          )}
                          <input
                            style={{ width: 155 }}
                            placeholder="Lý do hủy lệnh..."
                            value={roRejectNote}
                            onChange={e => setRoRejectNote(e.target.value)}
                          />
                          <button type="button" className="btn sm danger" onClick={() => branchRoStatus(curNo, 'REJ', true)}>Hủy lệnh</button>
                        </>
                      )}
                    </div>
                    <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In Lệnh RO</button>
                    <button type="button" className="btn sm" onClick={() => setRoDetail(null)}>Đóng</button>
                  </>
                }
              >
                <WorkflowStepper
                  steps={['Tiếp nhận (HRO)', 'Vào xưởng (INGA)', 'Sửa xong (RPRD)', 'Kiểm tra (CEND)', 'Thanh toán (PAID)', 'Hoàn tất (FNS)']}
                  currentIdx={Math.max(0, RO_FLOW.indexOf(curStatus))}
                />
                <div className={`guard-box ${isPaused ? 'danger' : 'ok'}`}>
                  <b>Kiểm soát Quy trình Xưởng (RO Guardrails):</b>{' '}
                  {isPaused ? 'RO đang TẠM DỪNG (FlagPause=0) — chặn chuyển sang Sửa xong (RPRD). ' : 'Trạng thái xưởng bình thường. '}
                  {hasLoyaltyCard && `Có thẻ hội viên ${hdr.cardNo} (cần đối trừ hội viên trước khi PAID). `}
                  {hasReception && `Gắn phiếu tiếp nhận ${hdr.receptionFNo} (yêu cầu trạng thái Giao xe 'A' trước khi FNS). `}
                  {hasWarrantyLine && 'Có hạng mục ROWARRANTY — lưu ý hạn nộp hồ sơ bảo hành ≤ 7 ngày sau RPRD. '}
                  {!canReject && 'Lệnh đã hoàn thành sửa chữa/thanh toán — khóa chức năng hủy lệnh.'}
                </div>
                <StatusTimeline events={timelineEvents} />
                <div className="dl">
                  <div className="dl-item"><span className="k">Số RO</span><span className="v mono">{curNo}</span></div>
                  <div className="dl-item"><span className="k">Biển số</span><span className="v">{hdr.licensePlate || '—'}</span></div>
                  <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{hdr.vin || '—'}</span></div>
                  <div className="dl-item"><span className="k">Khách hàng</span><span className="v">{hdr.cusName || '—'}</span></div>
                  <div className="dl-item"><span className="k">Đại lý</span><span className="v">{hdr.dealerCode || '—'}</span></div>
                  <div className="dl-item"><span className="k">Số Km</span><span className="v">{hdr.km || '—'}</span></div>
                  <div className="dl-item"><span className="k">Cố vấn DV</span><span className="v">{hdr.assistant || '—'}</span></div>
                  <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(roDetail.total ?? hdr.total)}</span></div>
                  <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={curStatus} /></span></div>
                </div>
                <h4 style={{ margin: '0 0 6px' }}>Công việc</h4>
                <div className="table-wrap" style={{ marginBottom: 12 }}>
                  <table>
                    <thead><tr><th>Mã CV</th><th>Tên CV</th><th>Loại</th><th>Chi phí</th><th>Tiền công</th></tr></thead>
                    <tbody>{(roDetail.services || []).map((s, i) => <tr key={i}><td className="mono">{s.serCode}</td><td>{s.serName}</td><td>{s.rOType}</td><td>{s.expenseType || 'ROREPAIR'}</td><td className="right">{fmtMoney(s.amount)}</td></tr>)}</tbody>
                  </table>
                </div>
                <h4 style={{ margin: '0 0 6px' }}>Phụ tùng</h4>
                <div className="table-wrap">
                  <table>
                    <thead><tr><th>Mã PT</th><th>Tên PT</th><th>SL</th><th>Đơn giá</th></tr></thead>
                    <tbody>{(roDetail.parts || []).map((p, i) => <tr key={i}><td className="mono">{p.partCode}</td><td>{p.partName}</td><td>{p.needQty}</td><td className="right">{fmtMoney(p.unitPrice)}</td></tr>)}</tbody>
                  </table>
                </div>
              </Modal>
            )
          })()}
        </>
      )}

      {tab === 'parts' && (
        <div className="split-2">
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Kế toán nhập kho phụ tùng ({stockIns.length})</h3>
              <div className="row">
                <input placeholder="Số phiếu nhập..." value={ptQ} onChange={e => setPtQ(e.target.value)} style={{ width: 150 }} />
                <button type="button" className="btn xs" onClick={loadParts}>Tìm</button>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số phiếu nhập</th><th>Đại lý</th><th>NCC</th><th>Ngày</th><th>Tổng tiền</th></tr></thead>
                <tbody>
                  {stockInPager.slice.map((x, i) => (
                    <tr key={x.stockInNo || i} className="clickable" onClick={() => setPartDocDetail({ kind: 'stockin', data: x })}>
                      <td className="mono"><b>{x.stockInNo || '—'}</b></td>
                      <td>{x.dealerCode || '—'}</td>
                      <td>{x.supplierCode || '—'}</td>
                      <td>{fmtDate(x.stockInDate || x.createdDate)}</td>
                      <td className="right">{fmtMoney(x.totalAmount || x.amount)}</td>
                    </tr>
                  ))}
                  {stockIns.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có phiếu nhập kho PT.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={stockInPager.page} pageSize={stockInPager.pageSize} total={stockInPager.total} pageSizeOptions={stockInPager.pageSizeOptions} onPageSize={stockInPager.setPageSize} onPage={stockInPager.setPage} />
          </div>

          <div className="card">
            <div className="card-header"><h3 className="card-title">Đơn đặt hàng phụ tùng ({orderParts.length})</h3></div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số đơn PT</th><th>Đại lý</th><th>Ngày đặt</th><th>Trạng thái</th></tr></thead>
                <tbody>
                  {orderPartsPager.slice.map((x, i) => (
                    <tr key={x.orderPartNo || i} className="clickable" onClick={() => setPartDocDetail({ kind: 'orderpart', data: x })}>
                      <td className="mono"><b>{x.orderPartNo || '—'}</b></td>
                      <td>{x.dealerCode || '—'}</td>
                      <td>{fmtDate(x.createdDate)}</td>
                      <td><StatusBadge value={x.status || x.orderPartStatus} /></td>
                    </tr>
                  ))}
                  {orderParts.length === 0 && <tr><td colSpan={4} className="muted center">Chưa có đơn đặt hàng PT.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={orderPartsPager.page} pageSize={orderPartsPager.pageSize} total={orderPartsPager.total} pageSizeOptions={orderPartsPager.pageSizeOptions} onPageSize={orderPartsPager.setPageSize} onPage={orderPartsPager.setPage} />
          </div>
          {partDocDetail && (
            <Modal
              title={partDocDetail.kind === 'stockin' ? `Chi tiết Phiếu nhập kho PT: ${partDocDetail.data.stockInNo || ''}` : `Chi tiết Đơn đặt phụ tùng: ${partDocDetail.data.orderPartNo || ''}`}
              onClose={() => setPartDocDetail(null)}
              footer={<button type="button" className="btn sm" onClick={() => setPartDocDetail(null)}>Đóng</button>}
            >
              <div className="dl">
                {partDocDetail.kind === 'stockin' ? (
                  <>
                    <div className="dl-item"><span className="k">Số phiếu nhập</span><span className="v mono">{partDocDetail.data.stockInNo || '—'}</span></div>
                    <div className="dl-item"><span className="k">Đại lý</span><span className="v">{partDocDetail.data.dealerCode || '—'}</span></div>
                    <div className="dl-item"><span className="k">Nhà cung cấp</span><span className="v">{partDocDetail.data.supplierCode || '—'}</span></div>
                    <div className="dl-item"><span className="k">Ngày nhập</span><span className="v">{fmtDate(partDocDetail.data.stockInDate || partDocDetail.data.createdDate)}</span></div>
                    <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(partDocDetail.data.totalAmount || partDocDetail.data.amount)}</span></div>
                  </>
                ) : (
                  <>
                    <div className="dl-item"><span className="k">Số đơn đặt PT</span><span className="v mono">{partDocDetail.data.orderPartNo || '—'}</span></div>
                    <div className="dl-item"><span className="k">Đại lý</span><span className="v">{partDocDetail.data.dealerCode || '—'}</span></div>
                    <div className="dl-item"><span className="k">Ngày đặt</span><span className="v">{fmtDate(partDocDetail.data.createdDate)}</span></div>
                    <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={partDocDetail.data.status || partDocDetail.data.orderPartStatus} /></span></div>
                  </>
                )}
              </div>
            </Modal>
          )}
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={SER_SCREENS} title="Danh mục màn hình Dịch vụ Xưởng" />}
    </div>
  )
}
