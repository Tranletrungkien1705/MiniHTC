import React, { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, downloadExportFile, exportTablePdf, exportTableXlsx, fmtDate, fmtMoney, isAuthenticated } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { useVinaPageExport } from '../vinacore-ui'

const WAR_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'warranty')

export default function WarrantyModulePage() {
  const nav = useNavigate()
  const [tab, setTab] = useQueryTab('claims', ['claims', 'regdate', 'reports', 'screens'])
  const [msg, setMsg] = useState(null)

  const [claims, setClaims] = useState([])
  const [cForm, setCForm] = useState({ vin: '', dealerCode: '', errorCode: 'ERR-01', partsCost: 500000, laborCost: 200000 })
  const [reports, setReports] = useState([])

  // FrmHTCSearchWarrantyRegistrationDate + FrmUpdateGrtDate
  const [regFilter, setRegFilter] = useState({ vin: '', plateNo: '', dealerCode: '', fromDate: '', toDate: '' })
  const [regRows, setRegRows] = useState([])
  const [regTotal, setRegTotal] = useState(0)
  const [regPage, setRegPage] = useState(1)
  const [regPageSize, setRegPageSize] = useState(15)
  const [regLoading, setRegLoading] = useState(false)
  const [regEdit, setRegEdit] = useState(null)
  const [regSaving, setRegSaving] = useState(false)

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
  const loadRegDates = async (overrideFilter = regFilter, p = regPage, ps = regPageSize) => {
    if (!(await isAuthenticated())) return []
    setRegLoading(true)
    try {
      const r = await api.warrantyRegDateSearch({ ...overrideFilter, page: p, pageSize: ps })
      setRegRows(Array.isArray(r?.items) ? r.items : [])
      setRegTotal(r?.total ?? (Array.isArray(r?.items) ? r.items.length : 0))
      return r?.items || []
    } catch (e) {
      setMsg({ ok: false, text: e.message })
      return []
    } finally {
      setRegLoading(false)
    }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'claims') loadClaims()
      else if (tab === 'reports') loadReports()
      else if (tab === 'regdate') loadRegDates(regFilter, regPage, regPageSize)
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab, regPage, regPageSize])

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

  const doClaimAct = async (claimNo, act) => {
    try {
      await api.wclaimAction(claimNo, act)
      setMsg({ ok: true, text: `Đã cập nhật yêu cầu bảo hành ${claimNo}` })
      await loadClaims()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const handleSearchRegDate = (e) => {
    e.preventDefault()
    setRegPage(1)
    loadRegDates(regFilter, 1, regPageSize)
  }

  const handleSaveRegDate = async () => {
    if (!regEdit) return
    setRegSaving(true)
    try {
      const res = await api.warrantyRegDateUpdate({
        vin: regEdit.vin || regEdit.frameNo,
        plateNo: regEdit.plateNo,
        dealerCode: regEdit.dealerCode,
        warrantyRegistrationDate: regEdit.warrantyRegistrationDate,
        dateBuyCar: regEdit.dateBuyCar,
        reason: regEdit.reason || 'Cập nhật ngày ĐK bảo hành'
      })
      setMsg({ ok: true, text: `Đã cập nhật Ngày ĐK Bảo hành xe ${res.vin} → ${res.warrantyRegistrationDate}` })
      setRegEdit(null)
      loadRegDates(regFilter, regPage, regPageSize)
    } catch (err) {
      setMsg({ ok: false, text: err.message })
    } finally {
      setRegSaving(false)
    }
  }

  const handleExportRegDateXlsx = async () => {
    try {
      const url = api.warrantyRegDateExportUrl(regFilter)
      await downloadExportFile(url, 'TraCuu_NgayDangKyBaoHanh.xlsx')
      setMsg({ ok: true, text: 'Đã xuất tệp Excel (.xlsx) danh sách Ngày đăng ký Bảo hành.' })
    } catch (err) {
      setMsg({ ok: false, text: err.message })
    }
  }

  const buildWarrantyExportPayload = useCallback(() => {
    if (tab === 'regdate') {
      return {
        title: 'Tra cứu & Cập nhật Ngày đăng ký Bảo hành',
        subtitle: `Tổng số ${regTotal} xe theo điều kiện lọc`,
        sheetName: 'NgayDKBaoHanh',
        columns: ['Đại lý', 'Tên Đại lý', 'Biển số', 'Thương hiệu', 'Model', 'Số khung (VIN)', 'Số máy', 'Năm SX', 'Mã màu', 'Ngày ĐK BH', 'Ngày mua xe', 'Cập nhật'],
        rows: regRows.map(r => [
          r.dealerCode || '',
          r.dealerName || r.dealer_Name || '',
          r.plateNo || '',
          r.tradeMarkCode || 'Hyundai',
          r.modelName || r.modelCode || '',
          r.vin || r.frameNo || '',
          r.engineNo || '',
          r.productYear != null ? String(r.productYear) : '',
          r.colorCode || '',
          r.warrantyRegistrationDate || '—',
          r.dateBuyCar || '',
          r.logLUDateTime || '',
        ]),
        landscape: true,
      }
    }
    if (tab === 'claims') {
      return {
        title: 'Danh sách Yêu cầu Bảo hành Xe',
        subtitle: `Tổng số ${claims.length} yêu cầu bảo hành`,
        sheetName: 'YeuCauBaoHanh',
        columns: ['Số Claim', 'VIN', 'Đại lý', 'Mã lỗi', 'Tiền PT', 'Tiền công', 'Tổng cộng', 'Trạng thái'],
        rows: claims.map(c => [c.claimNo || '', c.vin || '', c.dealerCode || '—', c.errorCode || '—', fmtMoney(c.partsCost), fmtMoney(c.laborCost), fmtMoney(c.total), c.status || '']),
      }
    }
    if (tab === 'reports') {
      return {
        title: 'Báo cáo Bảo hành Hãng HTC',
        subtitle: `Tổng số ${reports.length} báo cáo bảo hành`,
        sheetName: 'BaoCaoBaoHanh',
        columns: ['Số BC', 'Đại lý', 'VIN', 'Ngày gửi', 'Tổng tiền', 'Trạng thái'],
        rows: reports.map(r => [String(r.rowNo || r.htcrowNo || r.rowid || r.warrantyReportNo || r.claimNo || r.id || ''), r.dealerCode || '—', r.frameNo || r.vin || '—', fmtDate(r.createdDate || r.reportDate), fmtMoney(r.totalAmount ?? r.total), r.warrantyStatus || r.status || r.claimStatus || '']),
      }
    }
    return {
      title: 'Danh mục Màn hình Bảo hành & CSKH',
      subtitle: `Tổng số ${WAR_SCREENS.length} màn hình`,
      sheetName: 'ManHinhBaoHanh',
      columns: ['STT', 'Tên màn hình', 'Mã chức năng'],
      rows: WAR_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
    }
  }, [tab, claims, reports, regRows, regTotal])

  useVinaPageExport({
    title: tab === 'regdate'
      ? 'Tra cứu & Cập nhật Ngày đăng ký Bảo hành'
      : tab === 'claims'
        ? 'Yêu cầu Bảo hành Xe'
        : tab === 'reports'
          ? 'Báo cáo Bảo hành Hãng HTC'
          : 'Danh mục Màn hình Bảo hành',
    onExportExcel: () => (tab === 'regdate' ? handleExportRegDateXlsx() : exportTableXlsx(buildWarrantyExportPayload())),
    onExportPdf: () => exportTablePdf(buildWarrantyExportPayload()),
  }, [buildWarrantyExportPayload, tab, regFilter])

  return (
    <div>
      <PageHeader
        title="Bảo hành & Chăm sóc Khách hàng"
        subtitle="Quản lý yêu cầu bảo hành xe, tra cứu & cập nhật ngày đăng ký bảo hành và báo cáo bảo hành hãng"
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'claims', label: 'Yêu cầu Bảo hành', count: claims.length },
          { key: 'regdate', label: 'Tra cứu & Cập nhật Ngày ĐK BH', count: regTotal },
          { key: 'reports', label: 'Báo cáo Bảo hành HTC', count: reports.length },
          { key: 'screens', label: 'Danh mục màn Bảo hành', count: WAR_SCREENS.length },
        ]}
      />

      {tab === 'regdate' && (
        <>
          <form className="card" onSubmit={handleSearchRegDate}>
            <div className="card-header" style={{ paddingBottom: 8, marginBottom: 10 }}>
              <div>
                <h3 className="card-title">Tra cứu &amp; Cập nhật Ngày đăng ký Bảo hành</h3>
                <div className="muted">Tra cứu theo VIN / Biển số / Đại lý / Khoảng ngày đăng ký · Cập nhật ngày ĐK Bảo hành &amp; xuất Excel/PDF</div>
              </div>
              <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
                <button type="button" className="btn sm" onClick={handleExportRegDateXlsx}>Xuất Excel (.xlsx)</button>
                <button type="button" className="btn sm ghost" onClick={() => exportTablePdf(buildWarrantyExportPayload())}>In / Tải PDF</button>
              </div>
            </div>
            <div className="form-grid">
              <div><label>Số khung (VIN)</label><input placeholder="VD: RLUTESTVIN..." value={regFilter.vin} onChange={e => setRegFilter({ ...regFilter, vin: e.target.value })} /></div>
              <div><label>Biển số xe</label><input placeholder="VD: 30K-512.10" value={regFilter.plateNo} onChange={e => setRegFilter({ ...regFilter, plateNo: e.target.value })} /></div>
              <PickerField label="Mã Đại lý" type="dealer" value={regFilter.dealerCode} onChange={v => setRegFilter({ ...regFilter, dealerCode: v })} />
              <div><label>Từ ngày ĐK BH</label><input type="date" value={regFilter.fromDate} onChange={e => setRegFilter({ ...regFilter, fromDate: e.target.value })} /></div>
              <div><label>Đến ngày ĐK BH</label><input type="date" value={regFilter.toDate} onChange={e => setRegFilter({ ...regFilter, toDate: e.target.value })} /></div>
            </div>
            <div className="row" style={{ gap: 8 }}>
              <button type="submit" className="btn" disabled={regLoading}>{regLoading ? 'Đang tra cứu...' : 'Tra cứu'}</button>
              <button
                type="button"
                className="btn ghost"
                onClick={() => {
                  const empty = { vin: '', plateNo: '', dealerCode: '', fromDate: '', toDate: '' }
                  setRegFilter(empty)
                  setRegPage(1)
                  loadRegDates(empty, 1, regPageSize)
                }}
              >Xóa lọc</button>
            </div>
          </form>

          <div className="card">
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Đại lý</th>
                    <th>Tên Đại lý</th>
                    <th>Biển số</th>
                    <th>Thương hiệu</th>
                    <th>Model</th>
                    <th>Số khung (VIN)</th>
                    <th>Số máy</th>
                    <th>Năm SX</th>
                    <th>Mã màu</th>
                    <th>Ngày ĐK Bảo hành</th>
                    <th>Ngày mua xe</th>
                    <th>Cập nhật</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {regRows.map((r, idx) => (
                    <tr key={r.vin || r.frameNo || idx}>
                      <td className="mono"><b>{r.dealerCode || '—'}</b></td>
                      <td>{r.dealerName || r.dealer_Name || '—'}</td>
                      <td className="mono">{r.plateNo || '—'}</td>
                      <td>{r.tradeMarkCode || 'Hyundai'}</td>
                      <td>{r.modelName || r.modelCode || '—'}</td>
                      <td className="mono"><b>{r.vin || r.frameNo}</b></td>
                      <td className="mono">{r.engineNo || '—'}</td>
                      <td className="center">{r.productYear || '—'}</td>
                      <td>{r.colorCode || '—'}</td>
                      <td><span className="badge primary">{r.warrantyRegistrationDate || 'Chưa ĐK'}</span></td>
                      <td>{r.dateBuyCar || '—'}</td>
                      <td className="muted" style={{ fontSize: 12 }}>{r.logLUDateTime || '—'}</td>
                      <td>
                        <button
                          type="button"
                          className="btn xs"
                          onClick={() => setRegEdit({
                            vin: r.vin || r.frameNo,
                            plateNo: r.plateNo || '',
                            dealerCode: r.dealerCode || '',
                            warrantyRegistrationDate: r.warrantyRegistrationDate || new Date().toISOString().slice(0, 10),
                            dateBuyCar: r.dateBuyCar || '',
                            reason: ''
                          })}
                        >Cập nhật ngày ĐK</button>
                      </td>
                    </tr>
                  ))}
                  {!regLoading && regRows.length === 0 && (
                    <tr><td colSpan={13} className="muted center">Không tìm thấy xe phù hợp điều kiện tra cứu.</td></tr>
                  )}
                </tbody>
              </table>
            </div>
            <Pager
              page={regPage}
              pageSize={regPageSize}
              total={regTotal}
              pageSizeOptions={[15, 25, 50]}
              onPageSize={ps => { setRegPageSize(ps); setRegPage(1) }}
              onPage={setRegPage}
            />
          </div>

          {regEdit && (
            <Modal
              title={`Cập nhật Ngày Đăng ký Bảo hành — ${regEdit.vin}`}
              onClose={() => setRegEdit(null)}
              footer={
                <>
                  <button type="button" className="btn ghost sm" onClick={() => setRegEdit(null)}>Hủy</button>
                  <button type="button" className="btn sm" onClick={handleSaveRegDate} disabled={regSaving}>
                    {regSaving ? 'Đang lưu...' : 'Lưu Ngày ĐK Bảo hành'}
                  </button>
                </>
              }
            >
              <div className="form-grid">
                <div><label>Số khung (VIN)</label><input value={regEdit.vin} disabled /></div>
                <div><label>Biển số xe</label><input value={regEdit.plateNo} disabled /></div>
                <div><label>Mã Đại lý</label><input value={regEdit.dealerCode} onChange={e => setRegEdit({ ...regEdit, dealerCode: e.target.value })} /></div>
                <div><label>Ngày ĐK Bảo hành mới *</label><input type="date" value={regEdit.warrantyRegistrationDate} onChange={e => setRegEdit({ ...regEdit, warrantyRegistrationDate: e.target.value })} required /></div>
                <div><label>Ngày mua xe</label><input type="date" value={regEdit.dateBuyCar} onChange={e => setRegEdit({ ...regEdit, dateBuyCar: e.target.value })} /></div>
                <div><label>Lý do điều chỉnh</label><input placeholder="VD: Điều chỉnh theo hóa đơn VAT" value={regEdit.reason} onChange={e => setRegEdit({ ...regEdit, reason: e.target.value })} /></div>
              </div>
            </Modal>
          )}
        </>
      )}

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
              <table data-no-row-detail="true">
                <thead><tr><th>Số Claim</th><th>VIN</th><th>Đại lý</th><th>Mã lỗi</th><th>Tiền PT</th><th>Tiền công</th><th>Tổng</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {claimsPager.slice.map(c => (
                    <tr key={c.claimNo} data-no-row-detail="true" className="clickable" onClick={() => nav(`/mod/warranty/claim/${encodeURIComponent(c.claimNo)}`)}>
                      <td className="mono"><b>{c.claimNo}</b></td>
                      <td className="mono">{c.vin}</td>
                      <td>{c.dealerCode || '—'}</td>
                      <td>{c.errorCode || '—'}</td>
                      <td className="right">{fmtMoney(c.partsCost)}</td>
                      <td className="right">{fmtMoney(c.laborCost)}</td>
                      <td className="right"><b>{fmtMoney(c.total)}</b></td>
                      <td><StatusBadge value={c.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => nav(`/mod/warranty/claim/${encodeURIComponent(c.claimNo)}`)}>Chi tiết</button>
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
        </>
      )}

      {tab === 'reports' && (
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Báo cáo bảo hành HTC ({reports.length})</h3>
            <button type="button" className="btn sm" onClick={loadReports}>Tải lại</button>
          </div>
          <div className="table-wrap">
            <table data-no-row-detail="true">
              <thead><tr><th>Số BC</th><th>Đại lý</th><th>VIN</th><th>Ngày gửi</th><th>Tổng tiền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
              <tbody>
                {reportsPager.slice.map((r, i) => {
                  const repCode = String(r.rowNo || r.htcrowNo || r.rowid || r.warrantyReportNo || r.claimNo || r.id || '')
                  return (
                    <tr key={repCode || i} data-no-row-detail="true" className="clickable" onClick={() => nav(`/mod/warranty/report/${encodeURIComponent(repCode)}`)}>
                      <td className="mono"><b>{repCode}</b></td>
                      <td>{r.dealerCode || '—'}</td>
                      <td className="mono">{r.frameNo || r.vin || '—'}</td>
                      <td>{fmtDate(r.createdDate || r.reportDate)}</td>
                      <td className="right">{fmtMoney(r.totalAmount ?? r.total)}</td>
                      <td><StatusBadge value={r.warrantyStatus || r.status || r.claimStatus} /></td>
                      <td onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => nav(`/mod/warranty/report/${encodeURIComponent(repCode)}`)}>Chi tiết</button>
                      </td>
                    </tr>
                  )
                })}
                {reports.length === 0 && <tr><td colSpan={7} className="muted center">Chưa có báo cáo bảo hành HTC.</td></tr>}
              </tbody>
            </table>
          </div>
          <Pager page={reportsPager.page} pageSize={reportsPager.pageSize} total={reportsPager.total} pageSizeOptions={reportsPager.pageSizeOptions} onPageSize={reportsPager.setPageSize} onPage={reportsPager.setPage} />
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={WAR_SCREENS} title="Danh mục màn hình Bảo hành" />}
    </div>
  )
}
