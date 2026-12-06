/**
 * App.jsx — Khung ứng dụng chính HTC Enterprise ERP (Hyundai Thành Công).
 * Bao gồm Sidebar phân hệ với biểu tượng SVG, Topbar cố định kèm Breadcrumb trực tiếp,
 * và hộp tìm nhanh toàn cục Ctrl+K (Command Palette) tra cứu hơn 1.075 màn hình & báo cáo.
 */
import React, { useEffect, useMemo, useState } from 'react'
import { NavLink, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import { ensureToken, getAuthUser } from './api'
import { SCREENS_CATALOG } from './data/screensCatalog'
import { AuthModal } from './components/UiKit'
import { CommandPalette, Icon } from './components/EnterprisePrimitives'
import DashboardPage from './pages/DashboardPage'
import SalesModulePage from './pages/SalesModulePage'
import WarehouseModulePage from './pages/WarehouseModulePage'
import FinanceModulePage from './pages/FinanceModulePage'
import ServiceModulePage from './pages/ServiceModulePage'
import WarrantyModulePage from './pages/WarrantyModulePage'
import MasterModulePage from './pages/MasterModulePage'
import ReportsHubPage from './pages/ReportsHubPage'
import OperationsPage from './pages/OperationsPage'
import ParityClosurePage from './pages/ParityClosurePage'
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
  closure: SCREENS_CATALOG.filter(s => s.mod === 'closure').length,
}

const SIDEBAR_GROUPS = [
  {
    key: 'g1',
    title: 'Điều hành Hệ thống',
    items: [
      { to: '/', label: 'Bảng điều khiển', icon: 'dashboard', end: true, count: SCREENS_CATALOG.length },
    ]
  },
  {
    key: 'g2',
    title: 'Phân phối & Bán hàng',
    items: [
      { to: '/mod/sales', label: 'Bán hàng (SOR · HĐ · DO)', icon: 'order', count: MOD_COUNTS.sales },
      { to: '/mod/warehouse', label: 'Kho xe & Nhập khẩu (VIN)', icon: 'warehouse', count: MOD_COUNTS.warehouse },
    ]
  },
  {
    key: 'g3',
    title: 'Tài chính & Kế toán',
    items: [
      { to: '/mod/finance', label: 'Thanh toán · Bảo lãnh · VAT', icon: 'finance', count: MOD_COUNTS.finance },
    ]
  },
  {
    key: 'g4',
    title: 'Hậu mãi & Xưởng dịch vụ',
    items: [
      { to: '/mod/service', label: 'Dịch vụ Xưởng & Phụ tùng', icon: 'wrench', count: MOD_COUNTS.service },
      { to: '/mod/warranty', label: 'Bảo hành & Chăm sóc KH', icon: 'shield', count: MOD_COUNTS.warranty },
    ]
  },
  {
    key: 'g5',
    title: 'Dữ liệu & Báo cáo',
    items: [
      { to: '/mod/master', label: 'Danh mục Dữ liệu lõi', icon: 'layers', count: MOD_COUNTS.master },
      { to: '/mod/reports', label: 'Trung tâm Báo cáo Quản trị', icon: 'chart', count: MOD_COUNTS.reports },
    ]
  },
  {
    key: 'g6',
    title: 'Vận hành & Mở rộng 100%',
    items: [
      { to: '/mod/operations', label: 'Vận hành & Nền tảng', icon: 'settings', count: `${MOD_COUNTS.operations}+${MOD_COUNTS.baseline}` },
      { to: '/mod/closure', label: 'Nghiệp vụ Đối chiếu 100%', icon: 'check', count: MOD_COUNTS.closure },
    ]
  },
]

const ROUTE_TITLES = {
  '/': 'Bảng điều khiển Điều hành',
  '/mod/sales': 'Phân hệ Bán hàng & Phân phối',
  '/mod/warehouse': 'Kho xe · MapVIN · Xuất nhập tồn',
  '/mod/finance': 'Tài chính · Bảo lãnh · Thế chấp · VAT',
  '/mod/service': 'Dịch vụ Xưởng & Kho phụ tùng',
  '/mod/warranty': 'Quản lý Bảo hành & CSKH',
  '/mod/master': 'Danh mục Dữ liệu lõi (Master Data)',
  '/mod/reports': 'Trung tâm Báo cáo Quản trị',
  '/mod/operations': 'Vận hành Hệ thống & Phân quyền',
  '/mod/closure': 'Nghiệp vụ Đối chiếu 100% (TCMotor & HTC)',
}

const MOD_GROUP_LABELS = {
  sales: 'Bán hàng',
  warehouse: 'Kho xe',
  finance: 'Tài chính',
  service: 'Dịch vụ',
  warranty: 'Bảo hành',
  master: 'Danh mục',
  reports: 'Báo cáo',
  operations: 'Vận hành',
  baseline: 'Nền tảng',
  closure: 'Đối chiếu 100%',
}

/**
 * Khung giao diện chính gồm Sidebar điều hướng, Topbar, Command Palette (Ctrl+K) và vùng nội dung.
 */
function Shell() {
  const loc = useLocation()
  const nav = useNavigate()
  const [navQuery, setNavQuery] = useState('')
  const [user, setUser] = useState(() => getAuthUser())
  const [showAuth, setShowAuth] = useState(false)
  const [cmdOpen, setCmdOpen] = useState(false)

  useEffect(() => {
    ensureToken(false).then(() => setUser(getAuthUser()))
    const onChange = () => setUser(getAuthUser())
    const onReq = () => setShowAuth(true)
    const onKey = (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault()
        setCmdOpen(o => !o)
      } else if (e.key === 'Escape') {
        setCmdOpen(false)
      }
    }
    window.addEventListener('minihtc:auth-changed', onChange)
    window.addEventListener('minihtc:auth-required', onReq)
    window.addEventListener('keydown', onKey)
    return () => {
      window.removeEventListener('minihtc:auth-changed', onChange)
      window.removeEventListener('minihtc:auth-required', onReq)
      window.removeEventListener('keydown', onKey)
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

  const paletteItems = useMemo(() => {
    const modItems = Object.entries(ROUTE_TITLES).map(([path, label]) => ({
      label,
      group: 'Phân hệ chính',
      path,
      sub: path,
    }))
    const screenItems = SCREENS_CATALOG.map(s => ({
      label: s.title,
      group: MOD_GROUP_LABELS[s.mod] || s.mod,
      path: `/screen/${encodeURIComponent(s.file)}`,
      sub: s.file,
    }))
    return [...modItems, ...screenItems]
  }, [])

  const isScreenView = loc.pathname.startsWith('/screen/')
  const activeScreenFile = isScreenView ? decodeURIComponent(loc.pathname.replace('/screen/', '')) : ''
  const activeScreenMeta = activeScreenFile ? SCREENS_CATALOG.find(s => s.file === activeScreenFile) : null
  const pageTitle = activeScreenMeta?.title || ROUTE_TITLES[loc.pathname] || 'HTC Enterprise ERP'

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="sidebar-brand">
          <div className="brand-mark">HTC</div>
          <div className="brand-info">
            <div className="brand-title">HTC Enterprise ERP</div>
            <div className="brand-sub">Hyundai Thành Công · {SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn</div>
          </div>
        </div>

        <div className="sidebar-search">
          <input
            placeholder={`Tìm trong ${SCREENS_CATALOG.length.toLocaleString('vi-VN')} chức năng...`}
            value={navQuery}
            onChange={e => setNavQuery(e.target.value)}
          />
          <div className="sidebar-search-meta">
            <span>9 Phân hệ Nghiệp vụ</span>
            {navQuery && (
              <button
                type="button"
                onClick={() => setNavQuery('')}
                style={{ background: 'none', border: 'none', color: '#93c5fd', cursor: 'pointer', padding: 0, fontSize: 11 }}
              >
                Xóa lọc
              </button>
            )}
          </div>
        </div>

        <nav className="sidebar-nav">
          {navQuery.trim() ? (
            <div>
              <div className="nav-group-title">
                <span>Kết quả ({matchedScreens.length}{matchedScreens.length === 40 ? '+' : ''})</span>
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
              <div key={g.key} className="nav-group">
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
                    <Icon name={it.icon} size={16} />
                    <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{it.label}</span>
                    {it.count !== undefined && <span className="nav-badge">{it.count}</span>}
                  </NavLink>
                ))}
              </div>
            ))
          )}
        </nav>

        <div className="sidebar-footer">
          <span style={{ color: user ? '#86efac' : '#fde68a', fontWeight: 600 }}>
            {user ? `● ${user.name}` : '○ Chưa đăng nhập'}
          </span>
          <button type="button" onClick={() => setShowAuth(true)}>Phiên làm việc</button>
        </div>
      </aside>

      <div className="main-area">
        <header className="topbar">
          <div className="topbar-left">
            <div className="breadcrumb">
              <span>HTC ERP</span>
              <span>/</span>
              <strong>{pageTitle}</strong>
            </div>
          </div>
          <div className="topbar-right">
            <button type="button" className="cmd-trigger" onClick={() => setCmdOpen(true)}>
              <Icon name="search" size={14} />
              <span>Tìm nhanh chức năng & báo cáo</span>
              <span className="kbd">Ctrl+K</span>
            </button>
            <NavLink to="/mod/sales" className="btn ghost sm">Bán hàng</NavLink>
            <NavLink to="/mod/finance" className="btn ghost sm">Tài chính</NavLink>
            <NavLink to="/mod/service" className="btn ghost sm">Dịch vụ</NavLink>
            <NavLink to="/mod/reports" className="btn sm">Trung tâm Báo cáo</NavLink>
          </div>
        </header>

        <main className={`content ${isScreenView ? 'full-bleed' : ''}`}>
          <Outlet />
        </main>
      </div>

      <CommandPalette
        open={cmdOpen}
        onClose={() => setCmdOpen(false)}
        items={paletteItems}
        onNavigate={p => nav(p)}
      />

      {showAuth && <AuthModal onClose={() => setShowAuth(false)} onSuccess={() => { setUser(getAuthUser()); setShowAuth(false) }} />}
    </div>
  )
}

/**
 * Thành phần gốc định tuyến toàn bộ phân hệ nghiệp vụ HTC Enterprise ERP.
 */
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
        <Route path="/mod/closure" element={<ParityClosurePage />} />
        <Route path="/screen/:fileName" element={<ScreenViewerPage />} />
        <Route path="*" element={<DashboardPage />} />
      </Route>
    </Routes>
  )
}
