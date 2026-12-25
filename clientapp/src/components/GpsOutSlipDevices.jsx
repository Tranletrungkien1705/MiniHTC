import React, { useEffect, useState } from 'react'
import { rawApiFetch } from '../api'
import { Flash } from './UiKit'

/** Thiết bị của một phiếu xuất GPS: xóa dòng, nạp tệp máy quét, lưu khi phiếu chờ duyệt — FrmMngStoF_GPSOut (2010.HTC). */
export default function GpsOutSlipDevices({ url, onSaved }) {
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
  const lines = () => slip.devices.map(({ gpsDvNo, gpsBoxNo, remark }) => ({ gpsDvNo, gpsBoxNo, remark }))
  const setDevices = change => setSlip(p => ({ ...p, devices: change(p.devices) }))

  const run = async work => {
    setBusy(true)
    setMsg(null)
    try {
      await work()
    } catch (e) {
      setMsg({ ok: false, text: e.message })
    }
    setBusy(false)
  }

  const scan = e => {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (file) run(async () => {
      const { devices } = await rawApiFetch(`${url}/scan`, { method: 'POST', body: { text: await file.text(), devices: lines() } })
      setDevices(() => devices)
    })
  }

  const save = () => {
    if (!window.confirm(`Bạn có muốn sửa phiếu xuất kho '${slip.sfgpsOutNo}' này?`)) return
    run(async () => {
      await rawApiFetch(url, { method: 'PUT', body: { userCodeReceived: slip.userCodeReceived, remark: slip.remark, devices: lines() } })
      onSaved(`Sửa phiếu xuất kho '${slip.sfgpsOutNo}' thành công!`)
    })
  }

  return (
    <div style={{ marginTop: 12 }}>
      <Flash msg={msg} onClose={() => setMsg(null)} />
      {editable && (
        <>
          <label>Người nhận
            <input value={slip.userCodeReceived || ''} onChange={e => setSlip(p => ({ ...p, userCodeReceived: e.target.value }))} />
          </label>
          <label>Ghi chú phiếu
            <input maxLength={400} value={slip.remark || ''} onChange={e => setSlip(p => ({ ...p, remark: e.target.value }))} />
          </label>
          <label>Tệp máy quét (.txt)
            <input type="file" accept=".txt" disabled={busy} onChange={scan} />
          </label>
        </>
      )}
      <div className="table-wrap">
        <table>
          <thead><tr><th>Số thiết bị GPS</th><th>Số hộp</th><th>Ghi chú</th>{editable && <th />}</tr></thead>
          <tbody>
            {(slip?.devices || []).map(d => (
              <tr key={d.gpsDvNo}>
                <td className="mono">{d.gpsDvNo}</td><td className="mono">{d.gpsBoxNo || '—'}</td>
                <td>{editable
                  ? <input aria-label={`Ghi chú thiết bị ${d.gpsDvNo}`} maxLength={400} value={d.remark || ''} disabled={busy}
                      onChange={e => setDevices(ds => ds.map(x => (x.gpsDvNo === d.gpsDvNo ? { ...x, remark: e.target.value } : x)))} />
                  : d.remark || '—'}</td>
                {editable && (
                  <td><button type="button" className="btn xs danger" aria-label={`Xóa thiết bị ${d.gpsDvNo}`} disabled={busy}
                    onClick={() => setDevices(ds => ds.filter(x => x.gpsDvNo !== d.gpsDvNo))}>Xóa</button></td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {editable && <button type="button" className="btn sm" style={{ marginTop: 8 }} disabled={busy} onClick={save}>Lưu phiếu</button>}
    </div>
  )
}
