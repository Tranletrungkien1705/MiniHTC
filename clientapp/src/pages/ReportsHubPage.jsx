import React, { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { PageHeader, Pager, useQueryTab } from '../components/UiKit'

const RPT_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'reports')

const GROUPS = [
  { key: 'all', label: 'Tất cả (107 file / 133 BC)' },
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
        title="Trung tâm Báo cáo (Reports Hub)"
        subtitle="Định tuyến 107 file báo cáo rpt_*.html (phủ 133 báo cáo quản trị từ 2010.HTC & TCMotor)"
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
            placeholder="Tìm báo cáo theo tên, mã FrmRpt_*, tên file..."
            value={q}
            onChange={e => { setQ(e.target.value); setPage(1) }}
          />
          <span className="pill">Hiển thị {filtered.length} / {RPT_SCREENS.length} file báo cáo</span>
        </div>

        <div className="screen-grid">
          {slice.map(s => (
            <div key={s.file} className="screen-card">
              <div className="stitle">{s.title}</div>
              <div className="sfile">{s.file}</div>
              <div className="sbadge">{s.badge}</div>
              <div className="row" style={{ marginTop: 4 }}>
                <button type="button" className="btn xs" onClick={() => nav(`/screen/${encodeURIComponent(s.file)}`)}>
                  Chạy Báo cáo
                </button>
                <a className="btn xs ghost" href={`/${s.file}`} target="_blank" rel="noreferrer">Tab mới</a>
              </div>
            </div>
          ))}
        </div>
        {filtered.length === 0 && <div className="muted center" style={{ padding: 20 }}>Không có báo cáo phù hợp.</div>}
        {filtered.length > pageSize && <Pager page={page} pageSize={pageSize} total={filtered.length} onPage={setPage} />}
      </div>
    </div>
  )
}
