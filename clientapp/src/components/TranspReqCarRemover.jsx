import React, { useEffect, useState } from 'react'
import { rawApiFetch } from '../api'
import { Flash, StatusBadge } from './UiKit'

/** Danh sách xe của một YCVT, chọn xe để xóa — FrmMngRetrieveTransReq.btnDelete_Click (2010.HTC). */
export default function TranspReqCarRemover({ url, onRemoved }) {
  const [cars, setCars] = useState([])
  const [picked, setPicked] = useState([])
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState(null)

  useEffect(() => {
    let alive = true
    rawApiFetch(`${url}/cars`)
      .then(d => { if (alive) setCars(d?.cars || []) })
      .catch(e => { if (alive) setMsg({ ok: false, text: e.message }) })
    return () => { alive = false }
  }, [url])

  const remove = async () => {
    if (!window.confirm(`Bạn chắc chắn muốn xóa ${picked.length} xe khỏi yêu cầu vận chuyển?`)) return
    setBusy(true)
    try {
      const r = await rawApiFetch(`${url}?${picked.map(v => `vin=${encodeURIComponent(v)}`).join('&')}`, { method: 'DELETE' })
      onRemoved(r.requestDeleted ? `Đã xóa yêu cầu ${r.transpReqNo} vì không còn xe.` : `Đã xóa ${r.deletedCars} xe khỏi yêu cầu ${r.transpReqNo}.`)
    } catch (e) {
      setMsg({ ok: false, text: e.message })
      setBusy(false)
    }
  }

  return (
    <div style={{ marginTop: 12 }}>
      <Flash msg={msg} onClose={() => setMsg(null)} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>Chọn</th><th>VIN</th><th>Kho</th><th>Số lệnh</th><th>Trạng thái</th></tr></thead>
          <tbody>
            {cars.map(c => (
              <tr key={c.vin}>
                <td><input type="checkbox" aria-label={`Chọn xe ${c.vin}`} checked={picked.includes(c.vin)} onChange={e => setPicked(p => (e.target.checked ? [...p, c.vin] : p.filter(v => v !== c.vin)))} /></td>
                <td className="mono">{c.vin}</td><td>{c.storageCode || '—'}</td><td className="mono">{c.refOrdNo || c.doNo || '—'}</td><td><StatusBadge value={c.transpReqDtlStatus || c.transportReqDtlStatus} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <button type="button" className="btn sm danger" style={{ marginTop: 8 }} disabled={busy || picked.length === 0} onClick={remove}>Xóa xe đã chọn ({picked.length})</button>
    </div>
  )
}
