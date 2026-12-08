import React, { useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { downloadExportFile, exportTablePdf, exportTableXlsx, getApiKey } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, useQueryTab } from '../components/UiKit'

const RPT_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'reports')

const GROUPS = [
  { key: 'all', label: 'Tất cả Báo cáo' },
  { key: 'sales', label: 'Bán hàng & Quota & Hợp đồng', test: f => /sale|order|contract|deal|quota|retail|market|customer|loyalty/i.test(f) },
  { key: 'warehouse', label: 'Kho & Vận tải & MapVIN', test: f => /stock|inv|mapvin|car|transp|delivery|import|pdi|vin/i.test(f) },
  { key: 'finance', label: 'Tài chính, Bảo lãnh & Hóa đơn', test: f => /guarantee|bank|payment|mortgage|vat|invoice|debit|loan|revenue/i.test(f) },
  { key: 'service', label: 'Dịch vụ, Phụ tùng & Bảo hành', test: f => /service|ro|part|repair|warranty|maintain|csi|claim/i.test(f) },
  { key: 'rpt284', label: 'Kho 284 Mẫu In PDF (Crystal .rpt → PdfSharpCore)' },
  { key: 'xls315', label: 'Kho 315 Mẫu Excel & PDF (.xls → .xlsx/.pdf)' },
]

export default function ReportsHubPage() {
  const nav = useNavigate()
  const [group, setGroup] = useQueryTab('all', ['all', 'sales', 'warehouse', 'finance', 'service', 'rpt284', 'xls315'])
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)
  const [reportPreview, setReportPreview] = useState(null)
  const [exportBusy, setExportBusy] = useState('')
  const [exportMsg, setExportMsg] = useState(null)

  // Kho 284 mẫu Crystal Report (.rpt -> PdfSharpCore & ClosedXML)
  const [rptItems, setRptItems] = useState([])
  const [rptMeta, setRptMeta] = useState({ total: 284, modules: [], moduleCounts: {}, projectCounts: {} })
  const [rptLoading, setRptLoading] = useState(false)
  const [rptQ, setRptQ] = useState('')
  const [rptModule, setRptModule] = useState('')
  const [rptProject, setRptProject] = useState('')
  const [rptPage, setRptPage] = useState(1)
  const [rptPageSize, setRptPageSize] = useState(15)
  const [rptBusyKey, setRptBusyKey] = useState('')

  // Kho 315 mẫu Excel (.xls/.xlsx -> ClosedXML & PdfSharpCore)
  const [xlsItems, setXlsItems] = useState([])
  const [xlsMeta, setXlsMeta] = useState({ total: 315, modules: [], moduleCounts: {}, projectCounts: {} })
  const [xlsLoading, setXlsLoading] = useState(false)
  const [xlsQ, setXlsQ] = useState('')
  const [xlsModule, setXlsModule] = useState('')
  const [xlsProject, setXlsProject] = useState('')
  const [xlsPage, setXlsPage] = useState(1)
  const [xlsPageSize, setXlsPageSize] = useState(15)
  const [xlsBusyKey, setXlsBusyKey] = useState('')

  useEffect(() => {
    let alive = true
    setRptLoading(true)
    setXlsLoading(true)
    fetch('/api/export/rpt-templates', {
      credentials: 'same-origin',
      headers: { 'X-Api-Key': getApiKey() },
    })
      .then(r => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))))
      .then(d => {
        if (!alive) return
        setRptItems(Array.isArray(d?.items) ? d.items : [])
        setRptMeta({
          total: d?.total ?? 284,
          modules: Array.isArray(d?.modules) ? d.modules : [],
          moduleCounts: d?.moduleCounts || {},
          projectCounts: d?.projectCounts || {},
        })
      })
      .catch(() => {})
      .finally(() => { if (alive) setRptLoading(false) })

    fetch('/api/v1/legacy-xls/catalog', {
      credentials: 'same-origin',
      headers: { 'X-Api-Key': getApiKey() },
    })
      .then(r => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))))
      .then(d => {
        if (!alive) return
        setXlsItems(Array.isArray(d?.items) ? d.items : [])
        setXlsMeta({
          total: d?.total ?? 315,
          modules: Array.isArray(d?.modules) ? d.modules : [],
          moduleCounts: d?.moduleCounts || {},
          projectCounts: d?.projectCounts || {},
        })
      })
      .catch(() => {})
      .finally(() => { if (alive) setXlsLoading(false) })
    return () => { alive = false }
  }, [])

  const filtered = useMemo(() => {
    if (group === 'rpt284' || group === 'xls315') return []
    const grp = GROUPS.find(g => g.key === group)
    const kw = q.trim().toLowerCase()
    return RPT_SCREENS.filter(s => {
      if (grp?.test && !grp.test(s.file + ' ' + s.title)) return false
      if (kw && !(s.title.toLowerCase().includes(kw) || s.file.toLowerCase().includes(kw) || s.badge.toLowerCase().includes(kw))) return false
      return true
    })
  }, [group, q])

  const slice = filtered.slice((page - 1) * pageSize, page * pageSize)

  const rptFiltered = useMemo(() => {
    const kw = rptQ.trim().toLowerCase()
    return rptItems.filter(item => {
      if (rptModule && item.module !== rptModule) return false
      if (rptProject && item.project !== rptProject) return false
      if (kw) {
        const hay = `${item.code} ${item.fileName} ${item.title} ${item.module} ${item.project}`.toLowerCase()
        if (!hay.includes(kw)) return false
      }
      return true
    })
  }, [rptItems, rptQ, rptModule, rptProject])

  const rptSlice = rptFiltered.slice((rptPage - 1) * rptPageSize, rptPage * rptPageSize)

  const xlsFiltered = useMemo(() => {
    const kw = xlsQ.trim().toLowerCase()
    return xlsItems.filter(item => {
      if (xlsModule && item.module !== xlsModule) return false
      if (xlsProject && !(item.project || '').includes(xlsProject)) return false
      if (kw) {
        const hay = `${item.code} ${item.fileName} ${item.title} ${item.sourceForm || ''} ${item.module} ${item.project}`.toLowerCase()
        if (!hay.includes(kw)) return false
      }
      return true
    })
  }, [xlsItems, xlsQ, xlsModule, xlsProject])

  const xlsSlice = xlsFiltered.slice((xlsPage - 1) * xlsPageSize, xlsPage * xlsPageSize)

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setExportMsg(null)
    try {
      if (group === 'xls315') {
        const payload = {
          title: 'Danh mục 315 Mẫu Xuất Excel & PDF (.xls → ClosedXML / PdfSharpCore)',
          subtitle: `Đang lọc ${xlsFiltered.length} / ${xlsMeta.total} mẫu Excel kế thừa`,
          sheetName: 'Kho315MauExcel',
          columns: ['STT', 'Mã Code', 'Tệp mẫu (.xls/.xlsx)', 'Tiêu đề nghiệp vụ', 'Phân hệ', 'Form nguồn', 'Dự án'],
          rows: xlsFiltered.map((it, idx) => [
            String(idx + 1),
            it.code,
            it.fileName,
            it.title,
            it.module,
            it.sourceForm || '—',
            it.project,
          ]),
          landscape: true,
        }
        if (kind === 'xlsx') await exportTableXlsx(payload)
        else await exportTablePdf(payload)
        setExportMsg({ ok: true, text: `Đã xuất danh mục 315 mẫu Excel (${xlsFiltered.length} dòng).` })
      } else if (group === 'rpt284') {
        const payload = {
          title: 'Danh mục 284 Mẫu In Crystal Report (.rpt → PdfSharpCore)',
          subtitle: `Đang lọc ${rptFiltered.length} / ${rptMeta.total} mẫu in`,
          sheetName: 'Kho284MauIn',
          columns: ['STT', 'Mã mẫu (.rpt)', 'Tên mẫu báo cáo', 'Phân hệ', 'Nguồn'],
          rows: rptFiltered.map((it, idx) => [
            String(idx + 1),
            it.fileName,
            it.title,
            it.module,
            it.project,
          ]),
        }
        if (kind === 'xlsx') await exportTableXlsx(payload)
        else await exportTablePdf(payload)
        setExportMsg({ ok: true, text: `Đã xuất danh mục mẫu in (${rptFiltered.length} dòng).` })
      } else {
        const grpLabel = GROUPS.find(g => g.key === group)?.label || 'Tất cả Báo cáo'
        const payload = {
          title: `Danh mục Báo cáo Quản trị — ${grpLabel}`,
          subtitle: `Tổng số ${filtered.length} báo cáo đang hiển thị`,
          sheetName: 'DanhMucBaoCao',
          columns: ['STT', 'Tên báo cáo', 'Nhóm nghiệp vụ', 'Mã màn hình'],
          rows: filtered.map((s, idx) => [
            String(idx + 1),
            cleanScreenText(s.title) || s.title,
            GROUPS.find(g => g.test && g.test(s.file + ' ' + s.title))?.label || 'Báo cáo Quản trị',
            s.file,
          ]),
        }
        if (kind === 'xlsx') await exportTableXlsx(payload)
        else await exportTablePdf(payload)
        setExportMsg({ ok: true, text: `Đã xuất danh mục báo cáo (${filtered.length} dòng).` })
      }
    } catch (e) {
      setExportMsg({ ok: false, text: e.message || 'Không thể kết xuất tệp.' })
    } finally {
      setExportBusy('')
    }
  }

  const handleDownloadRpt = async (item, ext) => {
    const busyId = `${item.id}:${ext}`
    setRptBusyKey(busyId)
    setExportMsg(null)
    try {
      const qsProj = `?project=${encodeURIComponent(item.project)}`
      const url = `/api/export/rpt/${encodeURIComponent(item.code)}.${ext}${qsProj}`
      await downloadExportFile(url, `${item.code}.${ext}`)
      setExportMsg({ ok: true, text: `Đã tạo ${ext.toUpperCase()} cho mẫu "${item.fileName}" (${item.project}) với dữ liệu trực tiếp từ DB.` })
    } catch (e) {
      setExportMsg({ ok: false, text: e.message || `Không thể xuất ${ext.toUpperCase()} cho mẫu ${item.code}.` })
    } finally {
      setRptBusyKey('')
    }
  }

  const handleDownloadXls = async (item, ext) => {
    const busyId = `${item.id}:${ext}`
    setXlsBusyKey(busyId)
    setExportMsg(null)
    try {
      const qsProj = `?project=${encodeURIComponent(item.project)}`
      const url = `/api/v1/legacy-xls/${encodeURIComponent(item.code)}.${ext}${qsProj}`
      await downloadExportFile(url, `${item.code}.${ext}`)
      setExportMsg({ ok: true, text: `Đã kết xuất ${ext.toUpperCase()} thật cho mẫu "${item.fileName}" (${item.project}) từ dữ liệu DB.` })
    } catch (e) {
      setExportMsg({ ok: false, text: e.message || `Không thể xuất ${ext.toUpperCase()} cho mẫu ${item.code}.` })
    } finally {
      setXlsBusyKey('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Trung tâm Báo cáo Quản trị"
        subtitle="Tổng hợp hệ thống báo cáo điều hành Bán hàng, Kho xe, Tài chính - Bảo lãnh, Dịch vụ - Bảo hành & Kho 284 mẫu in PDF"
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
      {exportMsg && <Flash msg={exportMsg} onClose={() => setExportMsg(null)} />}

      <div className="tabs">
        {GROUPS.map(g => (
          <button
            key={g.key}
            type="button"
            className={`tab-btn ${group === g.key ? 'active' : ''}`}
            onClick={() => { setGroup(g.key); setPage(1); setRptPage(1); setXlsPage(1) }}
          >
            {g.label}
            {g.key === 'rpt284' && (
              <span className="badge primary" style={{ marginLeft: 6 }}>
                {rptItems.length || rptMeta.total}
              </span>
            )}
            {g.key === 'xls315' && (
              <span className="badge success" style={{ marginLeft: 6 }}>
                {xlsItems.length || xlsMeta.total}
              </span>
            )}
          </button>
        ))}
      </div>

      {group === 'xls315' ? (
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Kho 315 Mẫu Xuất Excel &amp; PDF (.xls/.xlsx → ClosedXML &amp; PdfSharpCore)</h3>
              <div className="muted">
                Đăng ký đầy đủ 315 biểu mẫu Excel từ <b>2010.HTC</b> &amp; <b>2021.1.TCMotor</b>, kết xuất trực tiếp định dạng <b>.xlsx</b> &amp; <b>.pdf</b> Unicode tiếng Việt từ dữ liệu DB thật
              </div>
            </div>
            <div className="row">
              <span className="pill ok">2010.HTC: {xlsMeta.projectCounts?.['2010.HTC'] ?? 0}</span>
              <span className="pill info">2021.1.TCMotor: {xlsMeta.projectCounts?.['2021.1.TCMotor'] ?? 0}</span>
            </div>
          </div>

          <div className="toolbar">
            <input
              style={{ flex: 1, minWidth: 240 }}
              placeholder="Tìm theo mã code, tên file .xls/.xlsx, form nguồn hoặc tiêu đề..."
              value={xlsQ}
              onChange={e => { setXlsQ(e.target.value); setXlsPage(1) }}
            />
            <select
              style={{ width: 220 }}
              value={xlsModule}
              onChange={e => { setXlsModule(e.target.value); setXlsPage(1) }}
            >
              <option value="">Tất cả phân hệ ({xlsItems.length || 315})</option>
              {(xlsMeta.modules || []).map(m => (
                <option key={m} value={m}>
                  {m} ({xlsMeta.moduleCounts?.[m] ?? 0})
                </option>
              ))}
            </select>
            <select
              style={{ width: 190 }}
              value={xlsProject}
              onChange={e => { setXlsProject(e.target.value); setXlsPage(1) }}
            >
              <option value="">Tất cả dự án (315)</option>
              <option value="2010.HTC">2010.HTC</option>
              <option value="2021.1.TCMotor">2021.1.TCMotor</option>
            </select>
            <span className="pill">Hiển thị {xlsFiltered.length} / {xlsItems.length || xlsMeta.total} mẫu</span>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th style={{ width: 52 }}>STT</th>
                  <th>File mẫu nguồn</th>
                  <th>Tên biểu mẫu nghiệp vụ</th>
                  <th>Phân hệ</th>
                  <th>Form nguồn</th>
                  <th>Dự án</th>
                  <th style={{ width: 230 }}>Tải Excel / PDF</th>
                </tr>
              </thead>
              <tbody>
                {xlsSlice.map((item, idx) => {
                  const pdfBusy = xlsBusyKey === `${item.id}:pdf`
                  const xlsxBusy = xlsBusyKey === `${item.id}:xlsx`
                  return (
                    <tr key={`${item.id}-${item.code}`}>
                      <td className="mono">{(xlsPage - 1) * xlsPageSize + idx + 1}</td>
                      <td className="mono"><b>{item.fileName}</b><div className="muted" style={{ fontSize: 11 }}>{item.code}</div></td>
                      <td>{item.title}</td>
                      <td><span className="badge secondary">{item.module}</span></td>
                      <td className="mono" style={{ fontSize: 12 }}>{item.sourceForm || '—'}</td>
                      <td>
                        <span className={`badge ${item.project === '2010.HTC' ? 'primary' : 'info'}`}>
                          {item.project}
                        </span>
                      </td>
                      <td className="row">
                        <button
                          type="button"
                          className="btn xs success"
                          disabled={Boolean(xlsBusyKey)}
                          onClick={() => handleDownloadXls(item, 'xlsx')}
                        >
                          {xlsxBusy ? 'Đang xuất...' : 'Xuất Excel (.xlsx)'}
                        </button>
                        <button
                          type="button"
                          className="btn xs ghost"
                          disabled={Boolean(xlsBusyKey)}
                          onClick={() => handleDownloadXls(item, 'pdf')}
                        >
                          {pdfBusy ? 'Đang tạo...' : 'In / Tải PDF'}
                        </button>
                      </td>
                    </tr>
                  )
                })}
                {!xlsLoading && xlsFiltered.length === 0 && (
                  <tr><td colSpan={7} className="muted center">Không có mẫu Excel nào phù hợp bộ lọc.</td></tr>
                )}
                {xlsLoading && xlsItems.length === 0 && (
                  <tr><td colSpan={7} className="muted center">Đang tải danh mục 315 mẫu Excel...</td></tr>
                )}
              </tbody>
            </table>
          </div>

          <Pager page={xlsPage} pageSize={xlsPageSize} pageSizeOptions={[15, 25, 50]} onPageSize={n => { setXlsPageSize(n); setXlsPage(1) }} total={xlsFiltered.length} onPage={setXlsPage} />
        </div>
      ) : group === 'rpt284' ? (
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Kho 284 Mẫu In PDF (Crystal .rpt → PdfSharpCore & ClosedXML)</h3>
              <div className="muted">
                Chuyển đổi đầy đủ 92 mẫu từ <b>2010.HTC</b> và 192 mẫu từ <b>2021.1.TCMotor</b> sang PDF khổ A4 tiếng Việt &amp; Excel (.xlsx) lấy dữ liệu trực tiếp từ cơ sở dữ liệu
              </div>
            </div>
            <div className="row">
              <span className="pill ok">2010.HTC: {rptMeta.projectCounts?.['2010.HTC'] ?? 92}</span>
              <span className="pill info">2021.1.TCMotor: {rptMeta.projectCounts?.['2021.1.TCMotor'] ?? 192}</span>
            </div>
          </div>

          <div className="toolbar">
            <input
              style={{ flex: 1, minWidth: 240 }}
              placeholder="Tìm theo mã mẫu (.rpt), tên biểu mẫu hoặc phân hệ..."
              value={rptQ}
              onChange={e => { setRptQ(e.target.value); setRptPage(1) }}
            />
            <select
              style={{ width: 220 }}
              value={rptModule}
              onChange={e => { setRptModule(e.target.value); setRptPage(1) }}
            >
              <option value="">Tất cả phân hệ ({rptItems.length || 284})</option>
              {(rptMeta.modules || []).map(m => (
                <option key={m} value={m}>
                  {m} ({rptMeta.moduleCounts?.[m] ?? 0})
                </option>
              ))}
            </select>
            <select
              style={{ width: 190 }}
              value={rptProject}
              onChange={e => { setRptProject(e.target.value); setRptPage(1) }}
            >
              <option value="">Tất cả nguồn (284)</option>
              <option value="2010.HTC">2010.HTC (92)</option>
              <option value="2021.1.TCMotor">2021.1.TCMotor (192)</option>
            </select>
            <span className="pill">Hiển thị {rptFiltered.length} / {rptItems.length || rptMeta.total} mẫu</span>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th style={{ width: 52 }}>STT</th>
                  <th>Mã mẫu (.rpt)</th>
                  <th>Tên mẫu in / Báo cáo nghiệp vụ</th>
                  <th>Phân hệ</th>
                  <th>Nguồn</th>
                  <th style={{ width: 230 }}>Thao tác In / Xuất</th>
                </tr>
              </thead>
              <tbody>
                {rptSlice.map((item, idx) => {
                  const pdfBusy = rptBusyKey === `${item.id}:pdf`
                  const xlsxBusy = rptBusyKey === `${item.id}:xlsx`
                  return (
                    <tr key={`${item.id}-${item.project}-${item.code}`}>
                      <td className="mono">{(rptPage - 1) * rptPageSize + idx + 1}</td>
                      <td className="mono"><b>{item.fileName}</b></td>
                      <td>{item.title}</td>
                      <td><span className="badge secondary">{item.module}</span></td>
                      <td>
                        <span className={`badge ${item.project === '2010.HTC' ? 'primary' : 'info'}`}>
                          {item.project}
                        </span>
                      </td>
                      <td className="row">
                        <button
                          type="button"
                          className="btn xs ghost"
                          disabled={Boolean(rptBusyKey)}
                          onClick={() => handleDownloadRpt(item, 'pdf')}
                        >
                          {pdfBusy ? 'Đang tạo...' : 'In / Tải PDF'}
                        </button>
                        <button
                          type="button"
                          className="btn xs success"
                          disabled={Boolean(rptBusyKey)}
                          onClick={() => handleDownloadRpt(item, 'xlsx')}
                        >
                          {xlsxBusy ? 'Đang xuất...' : 'Xuất Excel (.xlsx)'}
                        </button>
                      </td>
                    </tr>
                  )
                })}
                {!rptLoading && rptFiltered.length === 0 && (
                  <tr><td colSpan={6} className="muted center">Không có mẫu in nào phù hợp bộ lọc.</td></tr>
                )}
                {rptLoading && rptItems.length === 0 && (
                  <tr><td colSpan={6} className="muted center">Đang tải danh mục 284 mẫu in...</td></tr>
                )}
              </tbody>
            </table>
          </div>

          <Pager page={rptPage} pageSize={rptPageSize} pageSizeOptions={[15, 25, 50]} onPageSize={n => { setRptPageSize(n); setRptPage(1) }} total={rptFiltered.length} onPage={setRptPage} />
        </div>
      ) : (
        <div className="card">
          <div className="toolbar">
            <input
              style={{ width: 320 }}
              placeholder="Tìm báo cáo theo tên hoặc phân hệ..."
              value={q}
              onChange={e => { setQ(e.target.value); setPage(1) }}
            />
            <span className="pill">Hiển thị {filtered.length} / {RPT_SCREENS.length} báo cáo</span>
          </div>

          <div className="screen-grid">
            {slice.map(s => {
              const cleanTitle = cleanScreenText(s.title) || s.title
              const grpLabel = GROUPS.find(g => g.test && g.test(s.file + ' ' + s.title))?.label || 'Báo cáo Quản trị'
              return (
                <div key={s.file} className="screen-card" style={{ cursor: 'pointer' }} onClick={() => setReportPreview({ ...s, cleanTitle, grpLabel })}>
                  <div className="stitle">{cleanTitle}</div>
                  <div className="sbadge">{grpLabel}</div>
                  <div className="row" style={{ marginTop: 6 }} onClick={e => e.stopPropagation()}>
                    <button type="button" className="btn xs" onClick={() => nav(`/screen/${encodeURIComponent(s.file)}`)}>
                      Chạy Báo cáo
                    </button>
                    <button type="button" className="btn xs ghost" onClick={() => setReportPreview({ ...s, cleanTitle, grpLabel })}>
                      Thông tin
                    </button>
                  </div>
                </div>
              )
            })}
          </div>
          {filtered.length === 0 && <div className="muted center" style={{ padding: 20 }}>Không có báo cáo phù hợp.</div>}
          <Pager page={page} pageSize={pageSize} pageSizeOptions={[15, 25, 50]} onPageSize={n => { setPageSize(n); setPage(1) }} total={filtered.length} onPage={setPage} />
        </div>
      )}

      {reportPreview && (
        <Modal
          title={reportPreview.cleanTitle}
          onClose={() => setReportPreview(null)}
          footer={
            <>
              <button type="button" className="btn sm" onClick={() => { const f = reportPreview.file; setReportPreview(null); nav(`/screen/${encodeURIComponent(f)}`) }}>
                Chạy Báo cáo trong Workspace
              </button>
              <button type="button" className="btn sm gray" onClick={() => setReportPreview(null)}>Đóng</button>
            </>
          }
        >
          <div className="dl">
            <div className="dl-item"><span className="k">Tên báo cáo</span><span className="v">{reportPreview.cleanTitle}</span></div>
            <div className="dl-item"><span className="k">Nhóm nghiệp vụ</span><span className="v">{reportPreview.grpLabel}</span></div>
            <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><span className="badge success">Sẵn sàng chạy trực tuyến</span></span></div>
          </div>
        </Modal>
      )}
    </div>
  )
}
