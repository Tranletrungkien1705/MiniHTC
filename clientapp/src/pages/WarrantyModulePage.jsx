import React, { useEffect, useState } from 'react'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { Icon, StatusTimeline, WorkflowStepper } from '../components/EnterprisePrimitives'

const WAR_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'warranty')

export default function WarrantyModulePage() {
  const [tab, setTab] = useQueryTab('claims', ['claims', 'reports', 'screens'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')

  const [claims, setClaims] = useState([])
  const [claimDetail, setClaimDetail] = useState(null)
  const [cForm, setCForm] = useState({ vin: '', dealerCode: '', errorCode: 'ERR-01', partsCost: 500000, laborCost: 200000 })
  const [reports, setReports] = useState([])
  const [reportDetail, setReportDetail] = useState(null)

  const loadClaims = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.wclaims({}); setClaims(r.items); return r.items }
    catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }
  const loadReports = async () => {
    if (!(await isAuthenticated())) return []
    try { const r = await api.warrantyReportsHtc({}); setReports(r.items); return r.items }
    catch (e) { setMsg({ ok: false, text: e.message }); return [] }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'claims') loadClaims()
      else if (tab === 'reports') loadReports()
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab])

  const claimsPager = useClientPager(claims, 15)
  const reportsPager = useClientPager(reports, 15)

  const createClaim = async (e) => {
    e.preventDefault()
    try {
      await api.wclaimCreate({ ...cForm, partsCost: Number(cForm.partsCost) || 0, laborCost: Number(cForm.laborCost) || 0 })
      setMsg({ ok: true, text: 'Đã tạo yêu cầu bảo hành mới.' })
      setCForm({ vin: '', dealerCode: '', errorCode: 'ERR-01', partsCost: 500000, laborCost: 200000 })
      loadClaims()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doClaimAct = async (claimNo, act, refreshDetail = false) => {
    try {
      await api.wclaimAction(claimNo, act)
      setMsg({ ok: true, text: `Đã cập nhật yêu cầu bảo hành ${claimNo}` })
      const items = await loadClaims()
      if (refreshDetail) {
        const fresh = items.find(x => x.claimNo === claimNo)
        if (fresh) setClaimDetail(fresh)
      }
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setMsg(null)
    try {
      let payload
      if (tab === 'claims') {
        payload = {
          title: 'Danh sách Yêu cầu Bảo hành Xe',
          subtitle: `Tổng số ${claims.length} yêu cầu bảo hành`,
          sheetName: 'YeuCauBaoHanh',
          columns: ['Số Claim', 'VIN', 'Đại lý', 'Mã lỗi', 'Tiền PT', 'Tiền công', 'Tổng cộng', 'Trạng thái'],
          rows: claims.map(c => [c.claimNo || '', c.vin || '', c.dealerCode || '—', c.errorCode || '—', fmtMoney(c.partsCost), fmtMoney(c.laborCost), fmtMoney(c.total), c.status || '']),
        }
      } else if (tab === 'reports') {
        payload = {
          title: 'Báo cáo Bảo hành Hãng HTC',
          subtitle: `Tổng số ${reports.length} báo cáo bảo hành`,
          sheetName: 'BaoCaoBaoHanh',
          columns: ['Số BC', 'Đại lý', 'VIN', 'Ngày gửi', 'Tổng tiền', 'Trạng thái'],
          rows: reports.map(r => [String(r.warrantyReportNo || r.claimNo || r.id || ''), r.dealerCode || '—', r.vin || '—', fmtDate(r.createdDate || r.reportDate), fmtMoney(r.totalAmount || r.total), r.status || r.claimStatus || '']),
        }
      } else {
        payload = {
          title: 'Danh mục Màn hình Bảo hành & CSKH',
          subtitle: `Tổng số ${WAR_SCREENS.length} màn hình`,
          sheetName: 'ManHinhBaoHanh',
          columns: ['STT', 'Tên màn hình', 'Mã chức năng'],
          rows: WAR_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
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
        title="Bảo hành & Chăm sóc Khách hàng"
        subtitle="Quản lý yêu cầu bảo hành xe, thẩm định chi phí phụ tùng / nhân công và báo cáo bảo hành hãng"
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
          { key: 'claims', label: 'Yêu cầu Bảo hành', count: claims.length },
          { key: 'reports', label: 'Báo cáo Bảo hành HTC', count: reports.length },
          { key: 'screens', label: 'Danh mục màn Bảo hành', count: WAR_SCREENS.length },
        ]}
      />

      {tab === 'claims' && (
        <>
          <form className="card" onSubmit={createClaim}>
            <div className="form-grid">
              <PickerField
                label="Số khung VIN"
                type="customerVin"
                value={cForm.vin}
                onChange={v => setCForm({ ...cForm, vin: v })}
                onPickRow={r => setCForm(p => ({ ...p, vin: r.vin || p.vin, dealerCode: p.dealerCode || r.dealerCode || '' }))}
                required
              />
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
                  {claimsPager.slice.map(c => (
                    <tr key={c.claimNo} className="clickable" onClick={() => setClaimDetail(c)}>
                      <td className="mono"><b>{c.claimNo}</b></td>
                      <td className="mono">{c.vin}</td>
                      <td>{c.dealerCode || '—'}</td>
                      <td>{c.errorCode || '—'}</td>
                      <td className="right">{fmtMoney(c.partsCost)}</td>
                      <td className="right">{fmtMoney(c.laborCost)}</td>
                      <td className="right"><b>{fmtMoney(c.total)}</b></td>
                      <td><StatusBadge value={c.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => setClaimDetail(c)}>Chi tiết</button>
                        {c.status === 'Submitted' && (
                          <>
                            <button type="button" className="btn xs success" onClick={() => doClaimAct(c.claimNo, 'approve')}>Duyệt</button>
                            <button type="button" className="btn xs danger" onClick={() => doClaimAct(c.claimNo, 'reject')}>Từ chối</button>
                          </>
                        )}
                        {c.status === 'Approved' && <button type="button" className="btn xs" onClick={() => doClaimAct(c.claimNo, 'pay')}>Quyết toán</button>}
                      </td>
                    </tr>
                  ))}
                  {claims.length === 0 && <tr><td colSpan={9} className="muted center">Chưa có yêu cầu bảo hành.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={claimsPager.page} pageSize={claimsPager.pageSize} total={claimsPager.total} pageSizeOptions={claimsPager.pageSizeOptions} onPageSize={claimsPager.setPageSize} onPage={claimsPager.setPage} />
          </div>

          {claimDetail && (
            <Modal
              title={`Chi tiết Yêu cầu Bảo hành: ${claimDetail.claimNo}`}
              size="wide"
              onClose={() => setClaimDetail(null)}
              footer={
                <>
                  {claimDetail.status === 'Submitted' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doClaimAct(claimDetail.claimNo, 'approve', true)}>Duyệt yêu cầu</button>
                      <button type="button" className="btn sm danger" onClick={() => doClaimAct(claimDetail.claimNo, 'reject', true)}>Từ chối</button>
                    </div>
                  )}
                  {claimDetail.status === 'Approved' && (
                    <div className="row" style={{ marginRight: 'auto' }}>
                      <button type="button" className="btn sm success" onClick={() => doClaimAct(claimDetail.claimNo, 'pay', true)}>Quyết toán chi phí</button>
                    </div>
                  )}
                  <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}><Icon name="printer" size={14} /> In phiếu BH</button>
                  <button type="button" className="btn sm" onClick={() => setClaimDetail(null)}>Đóng</button>
                </>
              }
            >
              <WorkflowStepper
                steps={['Gửi yêu cầu', 'Đã duyệt', 'Đã quyết toán']}
                currentIdx={claimDetail.status === 'Paid' ? 2 : claimDetail.status === 'Approved' ? 1 : 0}
              />
              <StatusTimeline
                events={[
                  { stage: 'Submitted', title: 'Đại lý gửi yêu cầu bảo hành', note: `Mã lỗi: ${claimDetail.errorCode || '—'} · VIN: ${claimDetail.vin}`, state: 'done' },
                  { stage: claimDetail.status === 'Rejected' ? 'Rejected' : 'Approved', title: claimDetail.status === 'Rejected' ? 'Từ chối bảo hành' : 'HTC thẩm định & phê duyệt', state: claimDetail.status === 'Rejected' ? 'danger' : (claimDetail.status === 'Approved' || claimDetail.status === 'Paid' ? 'done' : 'active') },
                  { stage: 'Paid', title: 'Quyết toán chi phí PT & Nhân công', note: fmtMoney(claimDetail.total), state: claimDetail.status === 'Paid' ? 'done' : (claimDetail.status === 'Approved' ? 'active' : 'pending') },
                ]}
              />
              <div className="dl">
                <div className="dl-item"><span className="k">Số Claim</span><span className="v mono">{claimDetail.claimNo}</span></div>
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{claimDetail.vin}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{claimDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Mã lỗi</span><span className="v">{claimDetail.errorCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Tiền phụ tùng</span><span className="v">{fmtMoney(claimDetail.partsCost)}</span></div>
                <div className="dl-item"><span className="k">Tiền nhân công</span><span className="v">{fmtMoney(claimDetail.laborCost)}</span></div>
                <div className="dl-item"><span className="k">Tổng chi phí</span><span className="v"><b>{fmtMoney(claimDetail.total)}</b></span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={claimDetail.status} /></span></div>
              </div>
            </Modal>
          )}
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
                {reportsPager.slice.map((r, i) => (
                  <tr key={r.warrantyReportNo || r.id || i} className="clickable" onClick={() => setReportDetail(r)}>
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
          <Pager page={reportsPager.page} pageSize={reportsPager.pageSize} total={reportsPager.total} pageSizeOptions={reportsPager.pageSizeOptions} onPageSize={reportsPager.setPageSize} onPage={reportsPager.setPage} />
          {reportDetail && (
            <Modal
              title={`Chi tiết Báo cáo Bảo hành: ${reportDetail.warrantyReportNo || reportDetail.claimNo || ''}`}
              onClose={() => setReportDetail(null)}
              footer={<button type="button" className="btn sm" onClick={() => setReportDetail(null)}>Đóng</button>}
            >
              <div className="dl">
                <div className="dl-item"><span className="k">Số báo cáo</span><span className="v mono">{reportDetail.warrantyReportNo || reportDetail.claimNo || reportDetail.id || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{reportDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{reportDetail.vin || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày gửi</span><span className="v">{fmtDate(reportDetail.createdDate || reportDetail.reportDate)}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v">{fmtMoney(reportDetail.totalAmount || reportDetail.total)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={reportDetail.status || reportDetail.claimStatus} /></span></div>
              </div>
            </Modal>
          )}
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={WAR_SCREENS} title="Danh mục màn hình Bảo hành" />}
    </div>
  )
}
