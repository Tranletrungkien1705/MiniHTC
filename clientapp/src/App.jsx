/**
 * App.jsx — Khung ứng dụng 2 tầng cho MiniHTC Enterprise ERP.
 * - Tầng 1: Topbar thương hiệu Hyundai Deep Navy (#002c5f) gồm 6 phân hệ chính, Ctrl+K và liên kết Portal.
 * - Tầng 2: Sidebar trái nền sáng (#ffffff) thu gọn được, chỉ hiển thị nhóm & màn hình của phân hệ đang chọn.
 */
import React, { useEffect, useMemo, useState } from 'react'
import { Link, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import { ensureToken, fetchSession, getAuthUser, getStoredToken } from './api'
import { SCREENS_CATALOG } from './data/screensCatalog'
import { TOP_MODULES, resolveActiveTopModule } from './data/navigationConfig'
import { AuthModal, cleanScreenText } from './components/UiKit'
import { CommandPalette, Icon } from './components/EnterprisePrimitives'
import './vinacore-ui/styles/vinacore-responsive.css'
import { VinaCopilotDrawer } from './vinacore-ui'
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

const DEFAULT_ROUTE_TABS = {
  '/mod/sales': 'so',
  '/mod/warehouse': 'tonkho',
  '/mod/finance': 'pm',
  '/mod/service': 'ro',
  '/mod/warranty': 'claims',
  '/mod/master': 'dealers',
  '/mod/reports': 'all',
  '/mod/operations': 'ops',
  '/mod/closure': 'finance',
}

const MOD_GROUP_LABELS = {
  sales: 'Bán hàng',
  warehouse: 'Kho xe',
  finance: 'Tài chính',
  service: 'Dịch vụ',
  warranty: 'Bảo hành',
  master: 'Danh mục',
  reports: 'Báo cáo',
  system: 'Hệ thống',
  operations: 'Vận hành',
  baseline: 'Nền tảng',
  closure: 'Đối chiếu 100%',
}

function isLinkActive(to, pathname, search) {
  const [targetPath, targetQuery] = to.split('?')
  if (targetPath === '/') return pathname === '/'
  if (pathname !== targetPath) return false
  if (!targetQuery) return true
  const curTab = new URLSearchParams(search).get('tab') || DEFAULT_ROUTE_TABS[pathname] || ''
  const targetTab = new URLSearchParams(targetQuery).get('tab') || ''
  return curTab === targetTab
}

function buildInitialOpenGroups() {
  const map = {}
  for (const mod of TOP_MODULES) {
    for (const g of mod.groups) map[g.id] = g.defaultOpen !== false
  }
  return map
}

function Shell() {
  const loc = useLocation()
  const nav = useNavigate()
  const [navQuery, setNavQuery] = useState('')
  const [collapsed, setCollapsed] = useState(false)
  const [mobileNavOpen, setMobileNavOpen] = useState(false)
  const [openGroups, setOpenGroups] = useState(buildInitialOpenGroups)
  const [user, setUser] = useState(() => getAuthUser())
  const [showAuth, setShowAuth] = useState(false)
  const [cmdOpen, setCmdOpen] = useState(false)

  useEffect(() => {
    setMobileNavOpen(false)
  }, [loc.pathname, loc.search])

  useEffect(() => {
    fetchSession().then((s) => {
      if (s?.authenticated) setUser(getAuthUser())
      else ensureToken(false).then(() => setUser(getAuthUser()))
    })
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

  const isScreenView = loc.pathname.startsWith('/screen/') || /\.html$/i.test(loc.pathname)
  const activeScreenFile = loc.pathname.startsWith('/screen/')
    ? decodeURIComponent(loc.pathname.replace('/screen/', ''))
    : (/\.html$/i.test(loc.pathname) ? decodeURIComponent(loc.pathname.replace(/^\/+/, '')) : '')
  const activeScreenMeta = activeScreenFile ? SCREENS_CATALOG.find(s => s.file === activeScreenFile) : null
  const activeModule = useMemo(
    () => resolveActiveTopModule(loc.pathname, activeScreenMeta?.mod),
    [loc.pathname, activeScreenMeta?.mod]
  )
  const pageTitle = cleanScreenText(activeScreenMeta?.title) || ROUTE_TITLES[loc.pathname] || 'MiniHTC Enterprise ERP'

  const moduleScreens = useMemo(() => {
    const allowed = new Set(activeModule.catalogMods || [])
    return SCREENS_CATALOG.filter(s => allowed.has(s.mod))
  }, [activeModule])

  const filteredMenuGroups = useMemo(() => {
    const q = navQuery.trim().toLowerCase()
    if (!q) return activeModule.groups
    return activeModule.groups
      .map(g => ({
        ...g,
        items: g.items.filter(it => it.label.toLowerCase().includes(q) || it.to.toLowerCase().includes(q)),
      }))
      .filter(g => g.items.length > 0)
  }, [activeModule, navQuery])

  const matchedModuleScreens = useMemo(() => {
    const q = navQuery.trim().toLowerCase()
    if (!q) return []
    return moduleScreens
      .filter(s =>
        s.title.toLowerCase().includes(q) ||
        s.file.toLowerCase().includes(q) ||
        s.badge.toLowerCase().includes(q)
      )
      .slice(0, 30)
  }, [moduleScreens, navQuery])

  const paletteItems = useMemo(() => {
    const modItems = Object.entries(ROUTE_TITLES).map(([path, label]) => ({
      label,
      group: 'Phân hệ chính',
      path,
      sub: path,
    }))
    const screenItems = SCREENS_CATALOG.map(s => ({
      label: cleanScreenText(s.title) || s.title,
      group: MOD_GROUP_LABELS[s.mod] || s.mod,
      path: `/screen/${encodeURIComponent(s.file)}`,
      sub: MOD_GROUP_LABELS[s.mod] || s.mod,
    }))
    return [...modItems, ...screenItems]
  }, [])

  const toggleGroup = (id) => {
    setOpenGroups(prev => ({ ...prev, [id]: !prev[id] }))
  }

  const handleSelectTopModule = (mod) => {
    setNavQuery('')
    setMobileNavOpen(false)
    nav(mod.defaultRoute)
  }

  return (
    <div className="htc-shell">
      <header className="htc-topbar">
        <button
          type="button"
          className="htc-hamburger"
          onClick={() => setMobileNavOpen(o => !o)}
          aria-label="Mở menu"
          aria-expanded={mobileNavOpen}
        >
          ☰
        </button>

        <Link to="/" className="htc-brand" onClick={() => { setNavQuery(''); setMobileNavOpen(false) }}>
          <div className="htc-brand-mark">HTC</div>
          <div>
            <div className="htc-brand-name">MiniHTC</div>
            <div className="htc-brand-sub">Enterprise ERP</div>
          </div>
        </Link>

        <nav className="htc-top-tabs" aria-label="Phân hệ chính">
          {TOP_MODULES.map(mod => (
            <button
              key={mod.id}
              type="button"
              className={`htc-top-tab ${activeModule.id === mod.id ? 'active' : ''}`}
              onClick={() => handleSelectTopModule(mod)}
            >
              <Icon name={mod.icon} size={15} />
              <span>{mod.label}</span>
            </button>
          ))}
        </nav>

        <div className="htc-top-right">
          <button
            type="button"
            className="htc-top-btn"
            onClick={() => setCmdOpen(true)}
            title="Tìm nhanh toàn bộ màn hình (Ctrl+K)"
          >
            <Icon name="search" size={14} />
            <span>Tìm nhanh</span>
            <span className="htc-kbd">Ctrl+K</span>
          </button>

          <button
            type="button"
            className="htc-top-btn"
            onClick={() => setShowAuth(true)}
            title="Phiên xác thực JWT"
          >
            <span className={`htc-user-dot ${user ? 'on' : 'off'}`} />
            <span>{user ? user.name : 'Đăng nhập'}</span>
          </button>

          <a
            className="htc-top-btn"
            href="https://minisso.onrender.com/portal"
            target="_blank"
            rel="noreferrer"
            title="Mở Cổng dịch vụ Khách hàng"
          >
            <span>Portal</span>
            <Icon name="external" size={13} />
          </a>
        </div>
      </header>

      <div className="htc-body">
        {mobileNavOpen && (
          <div
            className="mobile-nav-backdrop"
            onClick={() => setMobileNavOpen(false)}
            aria-hidden="true"
          />
        )}
        <aside className={`htc-sidebar ${collapsed ? 'collapsed' : ''} ${mobileNavOpen ? 'mobile-open' : ''}`}>
          <div className="htc-sidebar-head">
            <span className="htc-sidebar-title" title={activeModule.sidebarTitle}>
              {activeModule.sidebarTitle}
            </span>
            <button
              type="button"
              className="htc-collapse-btn"
              onClick={() => setCollapsed(c => !c)}
              title={collapsed ? 'Mở rộng thanh bên' : 'Thu gọn thanh bên'}
              aria-label="Thu gọn thanh điều hướng"
            >
              <Icon name="panelLeft" size={15} />
            </button>
          </div>

          <div className="htc-sidebar-search">
            <div className="htc-search-wrap">
              <input
                value={navQuery}
                onChange={e => setNavQuery(e.target.value)}
                placeholder={`Lọc nhanh trong ${activeModule.label}...`}
                aria-label="Lọc màn hình trong phân hệ"
              />
              {navQuery && (
                <button
                  type="button"
                  className="htc-search-clear"
                  onClick={() => setNavQuery('')}
                  title="Xóa lọc"
                >
                  ×
                </button>
              )}
            </div>
            <div className="htc-search-meta">
              <span>{moduleScreens.length} màn phân hệ</span>
              <button
                type="button"
                onClick={() => setCmdOpen(true)}
                style={{ background: 'none', border: 'none', color: 'var(--brand)', cursor: 'pointer', padding: 0, fontSize: 11, fontWeight: 600 }}
              >
                Tìm {SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn →
              </button>
            </div>
          </div>

          <nav className="htc-subnav" aria-label="Điều hướng phân hệ">
            {filteredMenuGroups.map(group => {
              const isOpen = navQuery.trim() ? true : (openGroups[group.id] !== false)
              return (
                <div key={group.id} className="htc-acc-group">
                  <button
                    type="button"
                    className="htc-acc-head"
                    onClick={() => toggleGroup(group.id)}
                    aria-expanded={isOpen}
                  >
                    <span>{group.title}</span>
                    <Icon name={isOpen ? 'chevronDown' : 'chevronRight'} size={13} />
                  </button>
                  {(isOpen || collapsed) && (
                    <div className="htc-acc-body">
                      {group.items.map(it => {
                        const active = isLinkActive(it.to, loc.pathname, loc.search)
                        return (
                          <Link
                            key={it.to}
                            to={it.to}
                            title={it.label}
                            className={`htc-sublink ${active ? 'active' : ''}`}
                            onClick={() => setMobileNavOpen(false)}
                          >
                            <Icon name={it.icon} size={15} />
                            <span className="htc-sublink-text">{it.label}</span>
                            {it.badge !== undefined && <span className="htc-subbadge">{it.badge}</span>}
                          </Link>
                        )
                      })}
                    </div>
                  )}
                </div>
              )
            })}

            {!collapsed && navQuery.trim() && (
              <div className="htc-acc-group" style={{ marginTop: 8 }}>
                <div className="htc-acc-head" style={{ cursor: 'default' }}>
                  <span>Màn hình khớp ({matchedModuleScreens.length}{matchedModuleScreens.length === 30 ? '+' : ''})</span>
                </div>
                <div className="htc-acc-body">
                  {matchedModuleScreens.map(s => {
                    const target = `/screen/${encodeURIComponent(s.file)}`
                    const active = loc.pathname === target
                    return (
                      <Link
                        key={s.file}
                        to={target}
                        className={`htc-screen-hit ${active ? 'active' : ''}`}
                        onClick={() => setMobileNavOpen(false)}
                      >
                        <span>{cleanScreenText(s.title) || s.title}</span>
                        <small>{MOD_GROUP_LABELS[s.mod] || s.mod}</small>
                      </Link>
                    )
                  })}
                  {matchedModuleScreens.length === 0 && filteredMenuGroups.length === 0 && (
                    <div className="muted" style={{ padding: '10px 8px', fontSize: 12 }}>
                      Không có mục khớp "{navQuery}". Nhấn <button type="button" onClick={() => setCmdOpen(true)} style={{ background: 'none', border: 'none', color: 'var(--brand)', fontWeight: 700, cursor: 'pointer', padding: 0 }}>Ctrl+K</button> để tìm toàn bộ {SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn.
                    </div>
                  )}
                </div>
              </div>
            )}
          </nav>

          <div className="htc-sidebar-foot">
            <span>{SCREENS_CATALOG.length.toLocaleString('vi-VN')} chức năng</span>
            <button
              type="button"
              className="btn xs ghost"
              onClick={() => setCmdOpen(true)}
            >
              Ctrl+K
            </button>
          </div>
        </aside>

        <div className="htc-main">
          <div className="htc-subbar">
            <div className="breadcrumb">
              <span>MiniHTC</span>
              <span>/</span>
              <span>{activeModule.label}</span>
              <span>/</span>
              <strong>{pageTitle}</strong>
            </div>
            <div className="row">
              <span className="pill">{activeModule.label}</span>
            </div>
          </div>

          <main className={`content-body ${isScreenView ? 'full-bleed' : ''}`}>
            <Outlet />
          </main>
        </div>
      </div>

      <CommandPalette
        open={cmdOpen}
        onClose={() => setCmdOpen(false)}
        items={paletteItems}
        onNavigate={p => nav(p)}
      />

      {showAuth && <AuthModal onClose={() => setShowAuth(false)} onSuccess={() => { setUser(getAuthUser()); setShowAuth(false) }} />}

      <VinaCopilotDrawer
        key={user?.sub || user?.role || 'guest'}
        botName="HtcErpCopilot"
        roleLabel={user?.role || 'Guest'}
        authToken={getStoredToken() || null}
        welcomeMessage={
          user
            ? `Xin chào ${user.name} (Vai trò: ${user.role}). Tôi có thể tổng hợp KPI điều hành, tra 493 mã lỗi, tìm ${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình & 315 mẫu Excel/PDF, xem danh sách chờ duyệt hoặc phê duyệt SO / Bảo lãnh.`
            : `Xin chào! Tôi là HtcErpCopilot. Bạn có thể tra 493 mã lỗi và tìm ${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình & 315 mẫu Excel/PDF ngay, hoặc đăng nhập để xem KPI điều hành và phê duyệt SO / Bảo lãnh.`
        }
        suggestedPrompts={[
          'Tổng hợp chỉ số KPI điều hành SO, tồn kho VIN, bảo lãnh, RO',
          'Tra mã lỗi DMSSer_ROWarrantyReport_Approve_Check_InvalidPartPrice',
          'Tìm màn hình hoặc mẫu Excel bảo lãnh',
          'Danh sách đơn SO và bảo lãnh đang chờ duyệt',
          'Duyệt đơn SO-2601-005',
        ]}
        onActionConfirmed={() => {
          window.dispatchEvent(new CustomEvent('minihtc:copilot-confirmed'))
        }}
      />
    </div>
  )
}

function LegacyHtmlCatchAll() {
  const loc = useLocation()
  const clean = loc.pathname.replace(/^\/+/, '')
  if (/\.html$/i.test(clean) && clean.toLowerCase() !== 'index.html') {
    return <Navigate to={`/screen/${encodeURIComponent(clean)}`} replace />
  }
  return <DashboardPage />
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
        <Route path="/screen/*" element={<ScreenViewerPage />} />
        <Route path="*" element={<LegacyHtmlCatchAll />} />
      </Route>
    </Routes>
  )
}
