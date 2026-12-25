import React, { useEffect, useState } from 'react'
import { rawApiFetch } from '../api'
import { Flash } from './UiKit'

/** Thiết bị của một phiếu nhập GPS, sửa ghi chú khi phiếu chờ duyệt — FrmMngStoF_GPSIn.btnApply_Click (2010.HTC). */
export default function GpsInSlipDevices({ url, onSaved }) {
  const [slip, setSlip] = useState(null)
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState(null)

  useEffect(() => {
    let alive = true
    rawApiFetch(`${url}/devices`)
      .then(d => { if (alive) setSlip(d) })
      .catch(e => { if (alive) setMsg({ ok: false, text: e.message }) })
    return () => { alive = false }
  }, [url])

  const editable = slip?.status === 'P'
  const setDeviceRemark = (no, remark) =>
    setSlip(p => ({ ...p, devices: p.devices.map(d => (d.gpsDvNo === no ? { ...d, remark } : d)) }))

  const save = async () => {
    if (!window.confirm(`Bạn có muốn sửa phiếu nhập kho '${slip.sfgpsInNo}' này?`)) return
    setBusy(true)
    try {
      await rawApiFetch(url, {
        method: 'PUT',
        body: { remark: slip.remark, devices: slip.devices.map(({ gpsDvNo, gpsBoxNo, remark }) => ({ gpsDvNo, gpsBoxNo, remark })) },
      })
      onSaved(`Sửa phiếu nhập kho '${slip.sfgpsInNo}' thành công!`)
    } catch (e) {
      setMsg({ ok: false, text: e.message })
      setBusy(false)
    }
  }

  return (
    <div style={{ marginTop: 12 }}>
      <Flash msg={msg} onClose={() => setMsg(null)} />
      {editable && (
        <label>Ghi chú phiếu
          <input maxLength={400} value={slip.remark || ''} onChange={e => setSlip(p => ({ ...p, remark: e.target.value }))} />
        </label>
      )}
      <div className="table-wrap">
        <table>
          <thead><tr><th>Số thiết bị GPS</th><th>Số hộp</th><th>Trạng thái gắn</th><th>Ghi chú</th></tr></thead>
          <tbody>
            {(slip?.devices || []).map(d => (
              <tr key={d.gpsDvNo}>
                <td className="mono">{d.gpsDvNo}</td><td className="mono">{d.gpsBoxNo || '—'}</td><td>{d.mapStatus}</td>
                <td>{editable
                  ? <input aria-label={`Ghi chú thiết bị ${d.gpsDvNo}`} maxLength={400} value={d.remark || ''} onChange={e => setDeviceRemark(d.gpsDvNo, e.target.value)} />
                  : d.remark || '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {editable && <button type="button" className="btn sm" style={{ marginTop: 8 }} disabled={busy} onClick={save}>Lưu phiếu</button>}
    </div>
  )
}
