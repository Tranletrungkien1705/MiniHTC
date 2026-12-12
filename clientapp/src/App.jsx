/**
 * App.jsx — Khung ứng dụng VinaCore UI/UX Pro Max (1-Sidebar + Topbar Hub) cho MiniHTC Enterprise ERP.
 * - Topbar trắng cố định: Menu di động/thu gọn sidebar, VinaAppSwitcherButton, thương hiệu, breadcrumb ngữ cảnh, VinaNotifBell, VinaLanguageSwitcher, Ctrl+K và MiniSSO.
 * - Sidebar trái đơn nền sáng (#ffffff) mặc định thu gọn nhóm điều hướng + Mobile Slide-Over Drawer.
 */
import React, { useEffect, useMemo, useState } from 'react'
import { Link, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import {
  DEFAULT_SESSION_META,
  fetchSession,
  getAuthUser,
  getSessionState,
  getStoredToken,
  logoutSession,
  startSsoLogin,
} from './api'
import { SCREENS_CATALOG } from './data/screensCatalog'
import { PARITY_650_COUNT, PROCESS_SIDEBAR_TIERS, resolveActiveTopModule } from './data/navigationConfig'
import { AuthModal, Flash, cleanScreenText } from './components/UiKit'
import { CommandPalette, Icon } from './components/EnterprisePrimitives'
import './vinacore-ui/styles/vinacore-responsive.css'
import {
  VinaAppSwitcherButton,
  VinaNotifBell,
  VinaRowDetailHost,
  VinaLanguageSwitcher,
  VinaCopilotDrawer,
  VinaPageExportProvider,
  useVinaPageExportContext,
} from './vinacore-ui'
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
import {
  HtcFinanceDetailPage,
  HtcRoDetailPage,
  HtcSalesDetailPage,
  HtcWarrantyDetailPage,
} from './pages/HtcDetailPages'

const ROUTE_TITLES = {
  '/': 'Bảng điều khiển Điều hành',
  '/mod/sales': 'Phân hệ Bán hàng & Phân phối',
  '/mod/warehouse': 'Kho xe · Gắn số khung · Xuất nhập tồn',
  '/mod/finance': 'Tài chính · Bảo lãnh · Thế chấp · VAT',
  '/mod/service': 'Dịch vụ Xưởng & Kho phụ tùng',
  '/mod/warranty': 'Quản lý Bảo hành & CSKH',
  '/mod/master': 'Danh mục Dữ liệu lõi (Master Data)',
  '/mod/reports': 'Trung tâm Báo cáo Quản trị',
  '/mod/operations': 'Vận hành Hệ thống & Phân quyền',
  '/mod/closure': 'Đối chiếu dữ liệu hệ thống cũ',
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

function Shell() {
  const loc = useLocation()
  const nav = useNavigate()
  const { exportConfig } = useVinaPageExportContext()
  const [navQuery, setNavQuery] = useState('')
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false)
  const [sessionChecked, setSessionChecked] = useState(false)
  const [mobileNavOpen, setMobileNavOpen] = useState(false)
  const [openGroups, setOpenGroups] = useState({})
  const [session, setSession] = useState(() => getSessionState())
  const [user, setUser] = useState(() => getAuthUser())
  const [showAuth, setShowAuth] = useState(false)
  const [cmdOpen, setCmdOpen] = useState(false)
  const [ssoError, setSsoError] = useState(() => new URLSearchParams(window.location.search).get('sso_error') || '')
  const [exportBusy, setExportBusy] = useState('')
  const [shellFlash, setShellFlash] = useState(null)

  useEffect(() => {
    setMobileNavOpen(false)
    setShellFlash(null)
  }, [loc.pathname, loc.search])

  useEffect(() => {
    const winParams = new URLSearchParams(window.location.search)
    const winErr = winParams.get('sso_error')
    const hashParams = new URLSearchParams(loc.search)
    const hashErr = hashParams.get('sso_error')
    const errVal = winErr || hashErr
    if (errVal) {
      setSsoError(errVal)
      if (winErr) {
        winParams.delete('sso_error')
        const qsStr = winParams.toString()
        const cleanUrl = `${window.location.pathname}${qsStr ? '?' + qsStr : ''}${window.location.hash}`
        window.history.replaceState({}, '', cleanUrl)
      }
      if (hashErr) {
        hashParams.delete('sso_error')
        const qsStr = hashParams.toString()
        nav(`${loc.pathname}${qsStr ? '?' + qsStr : ''}`, { replace: true })
      }
    }
  }, [loc.pathname, loc.search, nav])

  useEffect(() => {
    let alive = true
    fetchSession().then((s) => {
      if (!alive) return
      setSession(s || { ...DEFAULT_SESSION_META })
      setUser(getAuthUser())
      setSessionChecked(true)
    }).catch(() => {
      if (!alive) return
      setSession({ ...DEFAULT_SESSION_META })
      setSessionChecked(true)
    })
    const onAuthChange = () => {
      setSession(getSessionState())
      setUser(getAuthUser())
    }
    const onSessionUpdated = (e) => {
      setSession(e?.detail || getSessionState())
      setUser(getAuthUser())
    }
    const onReq = () => {
      setSession(getSessionState())
      setUser(getAuthUser())
    }
    const onKey = (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault()
        setCmdOpen(o => !o)
      } else if (e.key === 'Escape') {
        setCmdOpen(false)
        setMobileNavOpen(false)
      }
    }
    window.addEventListener('minihtc:auth-changed', onAuthChange)
    window.addEventListener('minihtc:session-updated', onSessionUpdated)
    window.addEventListener('minihtc:auth-required', onReq)
    window.addEventListener('keydown', onKey)
    return () => {
      alive = false
      window.removeEventListener('minihtc:auth-changed', onAuthChange)
      window.removeEventListener('minihtc:session-updated', onSessionUpdated)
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
  const pageTitle = cleanScreenText(activeScreenMeta?.title)
    || ROUTE_TITLES[loc.pathname]
    || (loc.pathname.startsWith('/mod/sales/') ? 'Chi tiết Chứng từ Bán hàng'
      : loc.pathname.startsWith('/mod/service/ro/') ? 'Chi tiết Lệnh sửa chữa (RO)'
      : loc.pathname.startsWith('/mod/warranty/') ? 'Chi tiết Hồ sơ Bảo hành'
      : loc.pathname.startsWith('/mod/finance/') ? 'Chi tiết Chứng từ Tài chính'
      : 'MiniHTC Enterprise ERP')

  const filteredMenuGroups = useMemo(() => {
    const q = navQuery.trim().toLowerCase()
    if (!q) return PROCESS_SIDEBAR_TIERS
    return PROCESS_SIDEBAR_TIERS
      .map(g => ({
        ...g,
        items: g.items.filter(it => it.label.toLowerCase().includes(q) || it.to.toLowerCase().includes(q)),
      }))
      .filter(g => g.items.length > 0)
  }, [navQuery])

  const matchedModuleScreens = useMemo(() => {
    const q = navQuery.trim().toLowerCase()
    if (!q) return []
    return SCREENS_CATALOG
      .filter(s =>
        s.title.toLowerCase().includes(q) ||
        s.file.toLowerCase().includes(q) ||
        (s.table || '').toLowerCase().includes(q) ||
        s.badge.toLowerCase().includes(q)
      )
      .slice(0, 30)
  }, [navQuery])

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

  const activeExportTitle = exportConfig?.title || pageTitle
  const isAuthed = Boolean(session?.authenticated || user)
  const tenantPrefix = (session?.tenant || user?.tenant) ? `[${session?.tenant || user?.tenant}] ` : ''
  const displayName = user?.name || session?.name || session?.email || 'Tài khoản'

  const handleTopExport = async (kind) => {
    if (exportBusy) return
    setExportBusy(kind)
    setShellFlash(null)
    try {
      const handler = kind === 'xlsx' ? exportConfig?.onExportExcel : exportConfig?.onExportPdf
      if (handler) {
        await handler()
        setShellFlash({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'} cho "${activeExportTitle}".` })
      }
    } catch (e) {
      setShellFlash({ ok: false, text: e?.message || 'Không thể kết xuất tệp từ màn hình hiện tại.' })
    } finally {
      setExportBusy('')
    }
  }

  const handleSsoLogout = async () => {
    try {
      const res = await logoutSession()
      setSession(getSessionState())
      setUser(null)
      if (res?.ssoLogoutUrl) {
        window.location.assign(res.ssoLogoutUrl)
        return
      }
      setShellFlash({ ok: true, text: 'Đã đăng xuất khỏi phiên MiniSSO.' })
    } catch (e) {
      setShellFlash({ ok: false, text: e?.message || 'Không thể đăng xuất.' })
    }
  }

  const ssoLoginTarget = () =>
    `${session?.ssoLoginUrl || '/api/auth/sso/login'}?returnTo=${encodeURIComponent(window.location.pathname + window.location.search + window.location.hash)}`

  const ssoRetrying = Boolean(
    ssoError &&
      (() => {
        try {
          return sessionStorage.getItem('vc_sso_retried') !== '1'
        } catch {
          return false
        }
      })()
  )

  useEffect(() => {
    if (isAuthed) {
      try { sessionStorage.removeItem('vc_sso_retried') } catch {}
      return
    }
    if (!sessionChecked) return
    if (!ssoError) {
      window.location.assign(ssoLoginTarget())
      return
    }
    try {
      if (sessionStorage.getItem('vc_sso_retried') !== '1') {
        const t = setTimeout(() => {
          try { sessionStorage.setItem('vc_sso_retried', '1') } catch {}
          window.location.assign(ssoLoginTarget())
        }, 1200)
        return () => clearTimeout(t)
      }
    } catch {}
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sessionChecked, isAuthed, ssoError])

  const EXPORT_ROUTES = ['/mod/sales', '/mod/warehouse', '/mod/finance', '/mod/service', '/mod/warranty', '/mod/master', '/mod/reports']
  const isExportRoute = isScreenView || EXPORT_ROUTES.some(r => loc.pathname === r || loc.pathname.startsWith(r + '/'))
  const canExportExcel = isExportRoute && typeof exportConfig?.onExportExcel === 'function'
  const canExportPdf = isExportRoute && typeof exportConfig?.onExportPdf === 'function'
  const showPageExport = canExportExcel || canExportPdf

  if (!sessionChecked || (!isAuthed && (!ssoError || ssoRetrying))) {
    return (
      <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', color: '#e2e8f0', fontSize: 15, padding: 24, textAlign: 'center' }}>
        Đang đồng bộ phiên đăng nhập tập trung MiniSSO...
      </div>
    )
  }

  if (!isAuthed) {
    return (
      <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', padding: 24 }}>
        <div className="card" style={{ maxWidth: 420, width: '100%', textAlign: 'center', marginBottom: 0 }}>
          <h2 className="card-title" style={{ marginBottom: 8 }}>MiniHTC Enterprise ERP</h2>
          <div className="flash err" style={{ justifyContent: 'center' }}>Lỗi đăng nhập MiniSSO: {ssoError}</div>
          <button type="button" className="btn" onClick={() => startSsoLogin(session?.ssoLoginUrl)}>
            Đăng nhập qua MiniSSO
          </button>
        </div>
      </div>
    )
  }

  return (
    <div className="htc-shell">
      <VinaRowDetailHost />
      <header className="htc-topbar">
        <div className="htc-topbar-left">
          <button
            type="button"
            className="htc-hamburger"
            onClick={() => setMobileNavOpen(o => !o)}
            aria-label="Mở menu điều hướng"
            aria-expanded={mobileNavOpen}
          >
            <Icon name="menu" size={18} />
          </button>
          <button
            type="button"
            className="htc-collapse-top"
            onClick={() => setSidebarCollapsed(c => !c)}
            aria-label={sidebarCollapsed ? 'Mở rộng thanh bên' : 'Thu gọn thanh bên'}
            title={sidebarCollapsed ? 'Mở rộng thanh bên' : 'Thu gọn thanh bên'}
          >
            <Icon name={sidebarCollapsed ? 'panelLeftOpen' : 'panelLeftClose'} size={18} />
          </button>

          <VinaAppSwitcherButton />

          <Link to="/" className="htc-brand" onClick={() => { setNavQuery(''); setMobileNavOpen(false) }}>
            <div className="htc-brand-mark">HTC</div>
            <div>
              <div className="htc-brand-name">MiniHTC</div>
              <div className="htc-brand-sub">Enterprise ERP</div>
            </div>
          </Link>
        </div>

        <div className="htc-top-context" aria-label="Vị trí màn hình hiện tại">
          <span className="htc-top-crumb-group">{activeModule.label}</span>
          <span className="htc-top-crumb-sep">/</span>
          <strong className="htc-top-crumb-page" title={pageTitle}>{pageTitle}</strong>
        </div>

        <div className="htc-top-right">
          <button
            type="button"
            className="htc-top-btn"
            onClick={() => setCmdOpen(true)}
            title="Tìm nhanh toàn bộ màn hình (Ctrl+K)"
          >
            <Icon name="search" size={14} />
            <span className="htc-top-hide-sm">Tìm nhanh</span>
            <span className="htc-kbd">Ctrl+K</span>
          </button>

          <VinaNotifBell />
          <VinaLanguageSwitcher />

          <button
            type="button"
            className={`htc-top-btn htc-user-btn ${isAuthed ? '' : 'primary-sso'}`}
            onClick={() => (isAuthed ? setShowAuth(true) : startSsoLogin(session?.ssoLoginUrl))}
            title={isAuthed ? 'Thông tin tài khoản & Tổ chức' : 'Đăng nhập tập trung '}
          >
            <span className={`htc-user-dot ${isAuthed ? 'on' : 'off'}`} />
            <span className="htc-user-label">{isAuthed ? `${tenantPrefix}${displayName}` : 'Đăng nhập MiniSSO'}</span>
          </button>

          {isAuthed && (
            <button
              type="button"
              className="htc-top-btn"
              onClick={handleSsoLogout}
              title="Đăng xuất khỏi phiên MiniSSO"
            >
              <Icon name="logout" size={15} />
              <span className="htc-top-hide-sm">Đăng xuất</span>
            </button>
          )}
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
        <aside className={`htc-sidebar ${sidebarCollapsed ? 'collapsed' : ''} ${mobileNavOpen ? 'mobile-open' : ''}`}>
          <div className="htc-sidebar-head">
            <span className="htc-sidebar-title" title="4 Tầng Quy trình ERP">
              4 Tầng Quy trình ERP
            </span>
            <button
              type="button"
              className="htc-collapse-btn"
              onClick={() => setSidebarCollapsed(c => !c)}
              title={sidebarCollapsed ? 'Mở rộng thanh bên' : 'Thu gọn thanh bên'}
              aria-label="Thu gọn thanh điều hướng"
            >
              <Icon name="panelLeftClose" size={15} />
            </button>
            <button
              type="button"
              className="htc-sidebar-close"
              onClick={() => setMobileNavOpen(false)}
              aria-label="Đóng menu"
            >
              <Icon name="x" size={16} />
            </button>
          </div>

          <div className="htc-sidebar-search">
            <div className="htc-search-wrap">
              <input
                value={navQuery}
                onChange={e => setNavQuery(e.target.value)}
                placeholder="Lọc nhanh B1→B8, 650 màn..."
                aria-label="Lọc nhanh quy trình và màn hình"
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
              <span>{PARITY_650_COUNT} màn đối chiếu</span>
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
              const isOpen = navQuery.trim() ? true : !!openGroups[group.id]
              return (
                <div key={group.id} className="htc-acc-group">
                  <button
                    type="button"
                    className="htc-acc-head"
                    onClick={() => toggleGroup(group.id)}
                    aria-expanded={isOpen}
                  >
                    <span className="htc-acc-label">{group.title}</span>
                    <span className="htc-acc-chev" aria-hidden="true">
                      <Icon name={isOpen ? 'chevronDown' : 'chevronRight'} size={15} />
                    </span>
                  </button>
                  {isOpen && (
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

            {navQuery.trim() && (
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
            <a
              href={session?.ssoPortalUrl || 'https://minisso-pw2f.onrender.com/portal'}
              target="_blank"
              rel="noreferrer"
              style={{ color: 'var(--brand)', fontWeight: 700, textDecoration: 'none' }}
            >
              ← Cổng VinaCore
            </a>
            <span>{SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn</span>
          </div>
        </aside>

        <div className="htc-main">
          <main className={`content-body ${isScreenView ? 'full-bleed' : ''}`}>
            {ssoError && (
              <div className="flash err">
                <span>Lỗi đăng nhập MiniSSO: {ssoError}</span>
                <div className="row">
                  <button type="button" className="btn xs" onClick={() => startSsoLogin(session?.ssoLoginUrl)}>
                    Thử đăng nhập lại qua MiniSSO
                  </button>
                  <button type="button" className="btn xs gray" onClick={() => setSsoError('')}>
                    Đóng
                  </button>
                </div>
              </div>
            )}
            {showPageExport && (
              <div className="htc-subbar page-export-bar">
                <div className="breadcrumb"><strong>{activeExportTitle}</strong></div>
                <div className="row">
                  {canExportExcel && (
                    <button
                      type="button"
                      className="btn sm success"
                      disabled={Boolean(exportBusy)}
                      onClick={() => handleTopExport('xlsx')}
                      title={`Xuất Excel (.xlsx) · ${activeExportTitle}`}
                    >
                      <Icon name="file" size={14} />
                      <span>{exportBusy === 'xlsx' ? 'Đang xuất...' : 'Xuất Excel (.xlsx)'}</span>
                    </button>
                  )}
                  {canExportPdf && (
                    <button
                      type="button"
                      className="btn sm ghost"
                      disabled={Boolean(exportBusy)}
                      onClick={() => handleTopExport('pdf')}
                      title={`In / Tải PDF · ${activeExportTitle}`}
                    >
                      <Icon name="printer" size={14} />
                      <span>{exportBusy === 'pdf' ? 'Đang tạo...' : 'In / Tải PDF'}</span>
                    </button>
                  )}
                </div>
              </div>
            )}
            {shellFlash && <Flash msg={shellFlash} onClose={() => setShellFlash(null)} />}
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

      {showAuth && (
        <AuthModal
          session={session}
          onClose={() => setShowAuth(false)}
          onSuccess={() => {
            setSession(getSessionState())
            setUser(getAuthUser())
            setShowAuth(false)
          }}
        />
      )}

      <VinaCopilotDrawer
        key={`${session?.tenant || 'default'}-${user?.sub || user?.role || 'guest'}`}
        botName="HtcErpCopilot"
        roleLabel={user?.role || 'Guest'}
        authToken={getStoredToken() || null}
        ssoLoginUrl={session?.ssoLoginUrl || '/api/auth/sso/login'}
        welcomeMessage={
          user
            ? `Xin chào ${user.name} (Vai trò: ${user.role}). Tôi có thể tổng hợp KPI điều hành, tra 493 mã lỗi, tìm ${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình & 315 mẫu Excel/PDF, xem danh sách chờ duyệt hoặc phê duyệt SO / Bảo lãnh.`
            : `Xin chào! Tôi là HtcErpCopilot. Bạn có thể tra 493 mã lỗi và tìm ${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình & 315 mẫu Excel/PDF ngay, hoặc đăng nhập MiniSSO để xem KPI điều hành và phê duyệt SO / Bảo lãnh.`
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
    <VinaPageExportProvider>
      <Routes>
        <Route element={<Shell />}>
          <Route path="/" element={<DashboardPage />} />
          <Route path="/mod/sales" element={<SalesModulePage />} />
          <Route path="/mod/sales/:kind/:code" element={<HtcSalesDetailPage />} />
          <Route path="/mod/warehouse" element={<WarehouseModulePage />} />
          <Route path="/mod/finance" element={<FinanceModulePage />} />
          <Route path="/mod/finance/:kind/:code" element={<HtcFinanceDetailPage />} />
          <Route path="/mod/service" element={<ServiceModulePage />} />
          <Route path="/mod/service/ro/:roNo" element={<HtcRoDetailPage />} />
          <Route path="/mod/warranty" element={<WarrantyModulePage />} />
          <Route path="/mod/warranty/:kind/:code" element={<HtcWarrantyDetailPage />} />
          <Route path="/mod/master" element={<MasterModulePage />} />
          <Route path="/mod/reports" element={<ReportsHubPage />} />
          <Route path="/mod/operations" element={<OperationsPage />} />
          <Route path="/mod/closure" element={<ParityClosurePage />} />
          <Route path="/screen/*" element={<ScreenViewerPage />} />
          <Route path="*" element={<LegacyHtmlCatchAll />} />
        </Route>
      </Routes>
    </VinaPageExportProvider>
  )
}
