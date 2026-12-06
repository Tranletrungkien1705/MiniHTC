import React, { useEffect, useMemo, useState } from 'react'
import { NavLink, Outlet, Route, Routes, useLocation } from 'react-router-dom'
import { ensureToken, getAuthUser } from './api'
import { SCREENS_CATALOG } from './data/screensCatalog'
import { AuthModal } from './components/UiKit'
import DashboardPage from './pages/DashboardPage'
import SalesModulePage from './pages/SalesModulePage'
import WarehouseModulePage from './pages/WarehouseModulePage'
import FinanceModulePage from './pages/FinanceModulePage'
import ServiceModulePage from './pages/ServiceModulePage'
import WarrantyModulePage from './pages/WarrantyModulePage'
import MasterModulePage from './pages/MasterModulePage'
import ReportsHubPage from './pages/ReportsHubPage'
import OperationsPage from './pages/OperationsPage'
import ScreenViewerPage from './pages/ScreenViewerPage'

const MOD_COUNTS = {
  sales: SCREENS_CATALOG.filter(s => s.mod === 'sales').length,
  warehouse: SCREENS_CATALOG.filter(s => s.mod === 'warehouse').length,
  finance: SCREENS_CATALOG.filter(s => s.mod === 'finance').length,
  service: SCREENS_CATALOG.filter(s => s.mod === 'service').length,
  warranty: SCREENS_CATALOG.filter(s => s.mod === 'warranty').length,
  master: SCREENS_CATALOG.filter(s => s.mod === 'master').length,
  reports: SCREENS_CATALOG.filter(s => s.mod === 'reports').length,
  operations: SCREENS_CATALOG.filter(s => s.mod === 'operations').length,
  baseline: SCREENS_CATALOG.filter(s => s.mod === 'baseline').length,
}

const SIDEBAR_GROUPS = [
  {
    key: 'g1',
    title: '1. Tổng quan Hệ thống',
    items: [
      { to: '/', label: 'Tổng quan MiniHTC', end: true, count: SCREENS_CATALOG.length },
    ]
  },
  {
    key: 'g2',
    title: '2. Bán hàng (Sales)',
    items: [
      { to: '/mod/sales', label: 'Phân hệ Bán hàng (SOR · DC · DO · Deal)', count: MOD_COUNTS.sales },
    ]
  },
  {
    key: 'g3',
    title: '3. Kho & Nhập khẩu',
    items: [
      { to: '/mod/warehouse', label: 'Kho xe · MapVIN · Xuất nhập tồn', count: MOD_COUNTS.warehouse },
    ]
  },
  {
    key: 'g4',
    title: '4. Tài chính & Bảo lãnh',
    items: [
      { to: '/mod/finance', label: 'Thanh toán · Bảo lãnh · Thế chấp · VAT', count: MOD_COUNTS.finance },
    ]
  },
  {
    key: 'g5',
    title: '5. Dịch vụ Xưởng',
    items: [
      { to: '/mod/service', label: 'Lệnh sửa chữa RO · Kho phụ tùng', count: MOD_COUNTS.service },
    ]
  },
  {
    key: 'g6',
    title: '6. Bảo hành (Warranty)',
    items: [
      { to: '/mod/warranty', label: 'Yêu cầu & Báo cáo Bảo hành', count: MOD_COUNTS.warranty },
    ]
  },
  {
    key: 'g7',
    title: '7. Danh mục Master',
    items: [
      { to: '/mod/master', label: 'Đại lý · Model · Spec · Màu · NH · Kho', count: MOD_COUNTS.master },
    ]
  },
  {
    key: 'g8',
    title: '8. Trung tâm Báo cáo',
    items: [
      { to: '/mod/reports', label: 'Báo cáo quản trị (107 file / 133 BC)', count: MOD_COUNTS.reports },
    ]
  },
  {
    key: 'g9',
    title: '9. Vận hành & Tiện ích',
    items: [
      { to: '/mod/operations', label: 'Operations & Baseline nền tảng', count: `${MOD_COUNTS.operations}+${MOD_COUNTS.baseline}` },
    ]
  },
]

function Shell() {
  const loc = useLocation()
  const [navQuery, setNavQuery] = useState('')
  const [user, setUser] = useState(() => getAuthUser())
  const [showAuth, setShowAuth] = useState(false)

  useEffect(() => {
    ensureToken(false).then(() => setUser(getAuthUser()))
    const onChange = () => setUser(getAuthUser())
    const onReq = () => setShowAuth(true)
    window.addEventListener('minihtc:auth-changed', onChange)
    window.addEventListener('minihtc:auth-required', onReq)
    return () => {
      window.removeEventListener('minihtc:auth-changed', onChange)
      window.removeEventListener('minihtc:auth-required', onReq)
    }
  }, [])

  const matchedScreens = useMemo(() => {
    const q = navQuery.trim().toLowerCase()
    if (!q) return []
    return SCREENS_CATALOG.filter(s =>
      s.title.toLowerCase().includes(q) ||
      s.file.toLowerCase().includes(q) ||
      s.badge.toLowerCase().includes(q)
    ).slice(0, 40)
  }, [navQuery])

  const isScreenView = loc.pathname.startsWith('/screen/')

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="sidebar-brand">
          <h1>MiniHTC</h1>
          <span>React SPA · {SCREENS_CATALOG.length}</span>
        </div>

        <div className="sidebar-search">
          <input
            placeholder={`Tìm nhanh trong ${SCREENS_CATALOG.length} màn hình...`}
            value={navQuery}
            onChange={e => setNavQuery(e.target.value)}
          />
          <div className="sidebar-search-meta">
            <span>7 Modules + Ops + Baseline</span>
            {navQuery && <button type="button" onClick={() => setNavQuery('')} style={{ background: 'none', border: 'none', color: '#93c5fd', cursor: 'pointer', padding: 0, fontSize: 11 }}>Xóa</button>}
          </div>
        </div>

        <nav className="sidebar-nav">
          {navQuery.trim() ? (
            <div>
              <div className="nav-group-title">
                <span>Kết quả tìm ({matchedScreens.length}{matchedScreens.length === 40 ? '+' : ''})</span>
              </div>
              {matchedScreens.map(s => (
                <NavLink
                  key={s.file}
                  to={`/screen/${encodeURIComponent(s.file)}`}
                  className={({ isActive }) => `nav-sub-item ${isActive ? 'active' : ''}`}
                >
                  <span>{s.title}</span>
                  <small>{s.file}</small>
                </NavLink>
              ))}
              {matchedScreens.length === 0 && (
                <div style={{ padding: '12px 10px', fontSize: 12, color: '#94a3b8' }}>Không tìm thấy màn hình khớp "{navQuery}".</div>
              )}
            </div>
          ) : (
            SIDEBAR_GROUPS.map(g => (
              <div key={g.key}>
                <div className="nav-group-title">
                  <span>{g.title}</span>
                </div>
                {g.items.map(it => (
                  <NavLink
                    key={it.to}
                    to={it.to}
                    end={it.end}
                    className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
                  >
                    <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{it.label}</span>
                    {it.count !== undefined && <span className="cnt">{it.count}</span>}
                  </NavLink>
                ))}
              </div>
            ))
          )}
        </nav>

        <div className="sidebar-footer">
          <span style={{ color: user ? '#86efac' : '#fde68a' }}>
            {user ? `● ${user.name}` : '○ Chưa đăng nhập'}
          </span>
          <button type="button" onClick={() => setShowAuth(true)}>Token / SSO</button>
        </div>
      </aside>

      <div className="main-col">
        <header className="topbar">
          <div className="topbar-title">
            <span>Hệ thống Phân phối & Đại lý Hyundai MiniHTC</span>
            <span className="pill">{loc.pathname}</span>
          </div>
          <div className="topbar-actions">
            <NavLink to="/mod/sales" className="btn ghost sm">Bán hàng</NavLink>
            <NavLink to="/mod/finance" className="btn ghost sm">Tài chính</NavLink>
            <NavLink to="/mod/service" className="btn ghost sm">Dịch vụ</NavLink>
            <NavLink to="/mod/master" className="btn ghost sm">Master</NavLink>
            <NavLink to="/mod/reports" className="btn sm">107 Báo cáo</NavLink>
          </div>
        </header>

        <main className={`content ${isScreenView ? 'full-bleed' : ''}`}>
          <Outlet />
        </main>
      </div>

      {showAuth && <AuthModal onClose={() => setShowAuth(false)} onSuccess={() => { setUser(getAuthUser()); setShowAuth(false) }} />}
    </div>
  )
}

export default function App() {
  return (
    <Routes>
      <Route element={<Shell />}>
        <Route path="/" element={<DashboardPage />} />
        <Route path="/mod/sales" element={<SalesModulePage />} />
        <Route path="/mod/warehouse" element={<WarehouseModulePage />} />
        <Route path="/mod/finance" element={<FinanceModulePage />} />
        <Route path="/mod/service" element={<ServiceModulePage />} />
        <Route path="/mod/warranty" element={<WarrantyModulePage />} />
        <Route path="/mod/master" element={<MasterModulePage />} />
        <Route path="/mod/reports" element={<ReportsHubPage />} />
        <Route path="/mod/operations" element={<OperationsPage />} />
        <Route path="/screen/:fileName" element={<ScreenViewerPage />} />
        <Route path="*" element={<DashboardPage />} />
      </Route>
    </Routes>
  )
}
