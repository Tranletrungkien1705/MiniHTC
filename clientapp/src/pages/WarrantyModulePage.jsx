import React, { useEffect, useState } from 'react'
import { api, fmtDate, fmtMoney } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useQueryTab } from '../components/UiKit'

const WAR_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'warranty')

export default function WarrantyModulePage() {
  const [tab, setTab] = useQueryTab('claims', ['claims', 'reports', 'screens'])
  const [msg, setMsg] = useState(null)

  const [claims, setClaims] = useState([])
  const [cForm, setCForm] = useState({ vin: '', dealerCode: '', errorCode: 'ERR-01', partsCost: 500000, laborCost: 200000 })
  const [reports, setReports] = useState([])

  const loadClaims = async () => { try { setClaims((await api.wclaims({})).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }
  const loadReports = async () => { try { setReports((await api.warrantyReportsHtc({})).items) } catch (e) { setMsg({ ok: false, text: e.message }) } }

  useEffect(() => {
    if (tab === 'claims') loadClaims()
    else if (tab === 'reports') loadReports()
  }, [tab])

  const createClaim = async (e) => {
    e.preventDefault()
    try {
      await api.wclaimCreate({ ...cForm, partsCost: Number(cForm.partsCost) || 0, laborCost: Number(cForm.laborCost) || 0 })
      setMsg({ ok: true, text: 'Đã tạo yêu cầu bảo hành mới.' })
      setCForm({ vin: '', dealerCode: '', errorCode: 'ERR-01', partsCost: 500000, laborCost: 200000 })
      loadClaims()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  return (
    <div>
      <PageHeader
        title="Bảo hành & CSKH (Warranty)"
        subtitle="Yêu cầu bảo hành (Claims), Báo cáo bảo hành HTC & 55 màn war_*.html"
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'claims', label: 'Yêu cầu Bảo hành', count: claims.length },
          { key: 'reports', label: 'Báo cáo Bảo hành HTC', count: reports.length },
          { key: 'screens', label: '55 màn Bảo hành', count: WAR_SCREENS.length },
        ]}
      />

      {tab === 'claims' && (
        <>
          <form className="card" onSubmit={createClaim}>
            <div className="form-grid">
              <PickerField label="Số khung VIN" type="availVin" value={cForm.vin} onChange={v => setCForm({ ...cForm, vin: v })} required />
              <PickerField label="Đại lý" type="dealer" value={cForm.dealerCode} onChange={v => setCForm({ ...cForm, dealerCode: v })} required />
              <div><label>Mã lỗi</label><input value={cForm.errorCode} onChange={e => setCForm({ ...cForm, errorCode: e.target.value })} /></div>
              <div><label>Tiền phụ tùng</label><input type="number" value={cForm.partsCost} onChange={e => setCForm({ ...cForm, partsCost: e.target.value })} /></div>
              <div><label>Tiền công</label><input type="number" value={cForm.laborCost} onChange={e => setCForm({ ...cForm, laborCost: e.target.value })} /></div>
            </div>
            <button type="submit" className="btn">Tạo Yêu cầu Bảo hành</button>
          </form>

          <div className="card">
            <div className="table-wrap">
              <table>
                <thead><tr><th>Số Claim</th><th>VIN</th><th>Đại lý</th><th>Mã lỗi</th><th>Tiền PT</th><th>Tiền công</th><th>Tổng</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {claims.map(c => (
                    <tr key={c.claimNo}>
                      <td className="mono"><b>{c.claimNo}</b></td>
                      <td className="mono">{c.vin}</td>
                      <td>{c.dealerCode || '—'}</td>
                      <td>{c.errorCode || '—'}</td>
                      <td className="right">{fmtMoney(c.partsCost)}</td>
                      <td className="right">{fmtMoney(c.laborCost)}</td>
                      <td className="right"><b>{fmtMoney(c.total)}</b></td>
                      <td><StatusBadge value={c.status} /></td>
                      <td className="row">
                        {c.status === 'Submitted' && (
                          <>
                            <button type="button" className="btn xs success" onClick={async () => { try { await api.wclaimAction(c.claimNo, 'approve'); loadClaims() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Duyệt</button>
                            <button type="button" className="btn xs danger" onClick={async () => { try { await api.wclaimAction(c.claimNo, 'reject'); loadClaims() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Từ chối</button>
                          </>
                        )}
                        {c.status === 'Approved' && <button type="button" className="btn xs" onClick={async () => { try { await api.wclaimAction(c.claimNo, 'pay'); loadClaims() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Quyết toán</button>}
                      </td>
                    </tr>
                  ))}
                  {claims.length === 0 && <tr><td colSpan={9} className="muted center">Chưa có yêu cầu bảo hành.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      {tab === 'reports' && (
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Báo cáo bảo hành HTC ({reports.length})</h3>
            <button type="button" className="btn sm" onClick={loadReports}>Tải lại</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Số BC</th><th>Đại lý</th><th>VIN</th><th>Ngày gửi</th><th>Tổng tiền</th><th>Trạng thái</th></tr></thead>
              <tbody>
                {reports.map((r, i) => (
                  <tr key={r.warrantyReportNo || r.id || i}>
                    <td className="mono"><b>{r.warrantyReportNo || r.claimNo || r.id}</b></td>
                    <td>{r.dealerCode || '—'}</td>
                    <td className="mono">{r.vin || '—'}</td>
                    <td>{fmtDate(r.createdDate || r.reportDate)}</td>
                    <td className="right">{fmtMoney(r.totalAmount || r.total)}</td>
                    <td><StatusBadge value={r.status || r.claimStatus} /></td>
                  </tr>
                ))}
                {reports.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có báo cáo bảo hành HTC.</td></tr>}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={WAR_SCREENS} title="55 màn hình Bảo hành (war_*.html)" />}
    </div>
  )
}
