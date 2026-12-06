import React, { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Modal, PageHeader, Pager, useQueryTab } from '../components/UiKit'

const RPT_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'reports')

const GROUPS = [
  { key: 'all', label: 'Tất cả Báo cáo' },
  { key: 'sales', label: 'Bán hàng & Quota & Hợp đồng', test: f => /sale|order|contract|deal|quota|retail|market|customer|loyalty/i.test(f) },
  { key: 'warehouse', label: 'Kho & Vận tải & MapVIN', test: f => /stock|inv|mapvin|car|transp|delivery|import|pdi|vin/i.test(f) },
  { key: 'finance', label: 'Tài chính, Bảo lãnh & Hóa đơn', test: f => /guarantee|bank|payment|mortgage|vat|invoice|debit|loan|revenue/i.test(f) },
  { key: 'service', label: 'Dịch vụ, Phụ tùng & Bảo hành', test: f => /service|ro|part|repair|warranty|maintain|csi|claim/i.test(f) },
]

export default function ReportsHubPage() {
  const nav = useNavigate()
  const [group, setGroup] = useQueryTab('all', ['all', 'sales', 'warehouse', 'finance', 'service'])
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [reportPreview, setReportPreview] = useState(null)
  const pageSize = 48

  const filtered = useMemo(() => {
    const grp = GROUPS.find(g => g.key === group)
    const kw = q.trim().toLowerCase()
    return RPT_SCREENS.filter(s => {
      if (grp?.test && !grp.test(s.file + ' ' + s.title)) return false
      if (kw && !(s.title.toLowerCase().includes(kw) || s.file.toLowerCase().includes(kw) || s.badge.toLowerCase().includes(kw))) return false
      return true
    })
  }, [group, q])

  const slice = filtered.slice((page - 1) * pageSize, page * pageSize)

  return (
    <div>
      <PageHeader
        title="Trung tâm Báo cáo Quản trị"
        subtitle="Tổng hợp hệ thống báo cáo điều hành Bán hàng, Kho xe, Tài chính - Bảo lãnh và Dịch vụ - Bảo hành"
      />

      <div className="tabs">
        {GROUPS.map(g => (
          <button
            key={g.key}
            type="button"
            className={`tab-btn ${group === g.key ? 'active' : ''}`}
            onClick={() => { setGroup(g.key); setPage(1) }}
          >
            {g.label}
          </button>
        ))}
      </div>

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
        {filtered.length > pageSize && <Pager page={page} pageSize={pageSize} total={filtered.length} onPage={setPage} />}
      </div>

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
