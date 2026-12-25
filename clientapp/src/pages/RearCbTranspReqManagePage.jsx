import React, { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { downloadExportFile, fmtDate, isAuthenticated, qs, rawApiFetch } from '../api'
import { Flash, Modal, Pager, StatusBadge, useClientPager } from '../components/UiKit'

const BASE = '/api/wh/rearcb-transpreqs'
const EMPTY = { transpReqNo: '', transporterCode: '', status: '', vin: '', stoRearCBNo: '', dateFrom: '', dateTo: '' }
const TEXT_FILTERS = [
  ['transpReqNo', 'Số YCVT', 'text'],
  ['vin', 'VIN', 'text'],
  ['stoRearCBNo', 'Số lệnh chuyển kho', 'text'],
  ['dateFrom', 'Từ ngày', 'date'],
  ['dateTo', 'Đến ngày', 'date'],
]

/** Quản lý YCVT đóng thùng — FrmMngRearCBTranspReq (2010.HTC): tìm, xem xe, xóa xe đã chọn, in yêu cầu. */
export default function RearCbTranspReqManagePage() {
  const nav = useNavigate()
  const [filter, setFilter] = useState(EMPTY)
  const [transporters, setTransporters] = useState([])
  const [items, setItems] = useState([])
  const [detail, setDetail] = useState(null)
  const [picked, setPicked] = useState([])
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState(null)
  const pager = useClientPager(items, 15)

  const run = async (fn) => {
    setBusy(true)
    try { await fn() } catch (e) { setMsg({ ok: false, text: e.message }) } finally { setBusy(false) }
  }

  const load = useCallback(async (f) => {
    const r = await rawApiFetch(BASE + qs(f))
    setItems(r?.items || [])
  }, [])

  useEffect(() => {
    const init = () => run(async () => {
      if (!(await isAuthenticated())) return
      const l = await rawApiFetch(`${BASE}/lookups`)
      setTransporters(l?.transporters || [])
      await load(EMPTY)
    })
    init()
    window.addEventListener('minihtc:auth-changed', init)
    return () => window.removeEventListener('minihtc:auth-changed', init)
  }, [load])

  const open = async (no) => {
    const d = await rawApiFetch(`${BASE}/${encodeURIComponent(no)}`)
    setPicked([])
    setDetail(d)
  }

  const remove = () => {
    if (!window.confirm(`Bạn chắc chắn muốn xóa ${picked.length} xe khỏi YCVT đóng thùng ${detail.transpReqNo}?`)) return
    run(async () => {
      const no = detail.transpReqNo
      const query = picked.map(v => `vin=${encodeURIComponent(v)}`).join('&')
      const r = await rawApiFetch(`${BASE}/${encodeURIComponent(no)}?${query}`, { method: 'DELETE' })
      setMsg({ ok: true, text: r.requestDeleted ? `Đã xóa YCVT ${no} vì không còn xe.` : `Đã xóa ${r.deletedCars} xe khỏi YCVT ${no}.` })
      if (r.requestDeleted) setDetail(null)
      else await open(no)
      await load(filter)
    })
  }

  const print = () => run(() => downloadExportFile(
    `${BASE}/${encodeURIComponent(detail.transpReqNo)}/print.pdf`, `YCVT_DongThung_${detail.transpReqNo}.pdf`))

  const set = (k) => (e) => setFilter(p => ({ ...p, [k]: e.target.value }))
  const cars = detail?.cars || []

  return (
    <div>
      <div className="screen-bar">
        <div className="row">
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <b style={{ fontSize: 15, color: 'var(--brand)' }}>Quản lý YCVT đóng thùng</b>
        </div>
      </div>
      {!detail && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <form className="filter-bar" onSubmit={e => { e.preventDefault(); run(() => load(filter)) }}>
        {TEXT_FILTERS.map(([k, label, type]) => (
          <div key={k} className="f-item">
            <label htmlFor={`rcb-${k}`}>{label}</label>
            <input id={`rcb-${k}`} type={type} value={filter[k]} onChange={set(k)} />
          </div>
        ))}
        <div className="f-item">
          <label htmlFor="rcb-transporter">Đơn vị vận tải</label>
          <select id="rcb-transporter" value={filter.transporterCode} onChange={set('transporterCode')}>
            <option value="">Tất cả</option>
            {transporters.map(x => <option key={x.transporterCode} value={x.transporterCode}>{x.transporterName || x.transporterCode}</option>)}
          </select>
        </div>
        <div className="f-item">
          <label htmlFor="rcb-status">Trạng thái</label>
          <select id="rcb-status" value={filter.status} onChange={set('status')}>
            <option value="">Tất cả</option>
            <option value="A">Phê duyệt</option>
            <option value="R">Từ chối</option>
            <option value="P">Đang xử lý</option>
          </select>
        </div>
        <button type="submit" className="btn sm" disabled={busy}>Tìm kiếm</button>
      </form>

      <div className="card">
        <div className="table-wrap">
          <table>
            <thead><tr><th>Số YCVT</th><th>Đơn vị vận tải</th><th className="right">Số xe</th><th>Ngày tạo</th><th>Ngày xác nhận</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
            <tbody>
              {pager.slice.length === 0 && <tr><td colSpan={7} className="muted center" style={{ padding: 24 }}>{busy ? 'Đang tải dữ liệu...' : 'Không tìm thấy dữ liệu.'}</td></tr>}
              {pager.slice.map(r => (
                <tr key={r.transpReqNo}>
                  <td className="mono">{r.transpReqNo}</td>
                  <td>{transporters.find(x => x.transporterCode === r.transporterCode)?.transporterName || r.transporterCode}</td>
                  <td className="right">{r.cars}</td>
                  <td>{fmtDate(r.createdDate)}</td>
                  <td>{fmtDate(r.approvedDate)}</td>
                  <td><StatusBadge value={r.transpReqStatus} /></td>
                  <td><button type="button" className="btn xs ghost" disabled={busy} onClick={() => run(() => open(r.transpReqNo))}>Chi tiết</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <Pager page={pager.page} pageSize={pager.pageSize} total={pager.total} pageSizeOptions={pager.pageSizeOptions} onPageSize={pager.setPageSize} onPage={pager.setPage} />
      </div>

      {detail && (
        <Modal
          title={`YCVT đóng thùng ${detail.transpReqNo}`}
          size="wide"
          onClose={() => setDetail(null)}
          footer={
            <>
              <button type="button" className="btn sm danger" disabled={busy || picked.length === 0} onClick={remove}>Xóa xe đã chọn ({picked.length})</button>
              <button type="button" className="btn sm ghost" disabled={busy || cars.length === 0} onClick={print}>In YCVT</button>
              <button type="button" className="btn sm" onClick={() => setDetail(null)}>Đóng</button>
            </>
          }
        >
          <Flash msg={msg} onClose={() => setMsg(null)} />
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th><input type="checkbox" aria-label="Chọn tất cả xe" checked={cars.length > 0 && picked.length === cars.length} onChange={e => setPicked(e.target.checked ? cars.map(c => c.vin) : [])} /></th>
                  <th>VIN</th><th>TT đóng thùng</th><th>Đặc tả</th><th>Đặc tả xe</th><th>Mô tả xe thực tế</th><th>Số serial</th><th>Số máy</th><th>Mã màu</th>
                  <th>Ngày vận tải</th><th>Ngày nhận xe dự kiến</th><th>Số lệnh chuyển kho</th><th>Kho xuất</th><th>Kho đến</th><th>Trạng thái chi tiết</th>
                </tr>
              </thead>
              <tbody>
                {cars.map(c => (
                  <tr key={c.vin}>
                    <td><input type="checkbox" aria-label={`Chọn xe ${c.vin}`} checked={picked.includes(c.vin)} onChange={e => setPicked(p => (e.target.checked ? [...p, c.vin] : p.filter(v => v !== c.vin)))} /></td>
                    <td className="mono">{c.vin}</td><td>{c.typeCB || '—'}</td><td>{c.specCode || '—'}</td><td>{c.specDesc || '—'}</td><td>{c.actualSpecDesc || '—'}</td>
                    <td className="mono">{c.serialNo || '—'}</td><td className="mono">{c.engineNo || '—'}</td><td>{c.colorCode || '—'}</td>
                    <td>{fmtDate(c.expectedStartDate)}</td><td>{fmtDate(c.expectedEndDate)}</td><td className="mono">{c.stoRearCBNo || '—'}</td>
                    <td>{c.storageCodeFrom || '—'}</td><td>{c.storageCodeTo || '—'}</td><td><StatusBadge value={c.transpReqDtlStatus} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Modal>
      )}
    </div>
  )
}
