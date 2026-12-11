import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { getApiKey, getAuthUser, getSessionState, loginWithPassword, logoutSession, lookups, setApiKey, startSsoLogin } from '../api'
import { submitVinaConsent, validateVinaConsentState, VinaConsentCheckbox } from '../vinacore-ui'

export function useQueryTab(defaultTab, validTabs = null) {
  const [searchParams, setSearchParams] = useSearchParams()
  const qTab = searchParams.get('tab')
  const isAllowed = (v) => Boolean(v) && (!validTabs || validTabs.includes(v))
  const [tab, setTabState] = useState(() => (isAllowed(qTab) ? qTab : defaultTab))

  useEffect(() => {
    if (isAllowed(qTab) && qTab !== tab) {
      setTabState(qTab)
    }
  }, [qTab])

  const setTab = useCallback((next) => {
    setTabState(next)
    setSearchParams(prev => {
      const nextParams = new URLSearchParams(prev)
      if (next && next !== defaultTab) nextParams.set('tab', next)
      else nextParams.delete('tab')
      return nextParams
    }, { replace: true })
  }, [defaultTab, setSearchParams])

  return [tab, setTab]
}

export function Flash({ msg, onClose }) {
  if (!msg) return null
  return (
    <div className={`flash ${msg.ok ? 'ok' : 'err'}`} role="alert">
      <span>{msg.text}</span>
      {onClose && <button type="button" className="btn xs gray" onClick={onClose}>×</button>}
    </div>
  )
}

export function StatusBadge({ value }) {
  const raw = String(value ?? '').trim()
  const v = raw.toUpperCase()
  const map = {
    P: ['warning', 'Chờ duyệt (P)'],
    A: ['success', 'Đã duyệt (A)'],
    A1: ['info', 'Duyệt C1 (A1)'],
    A2: ['success', 'Duyệt C2 (A2)'],
    F: ['primary', 'Hoàn tất (F)'],
    C: ['dark', 'Đã hủy (C)'],
    R: ['danger', 'Từ chối (R)'],
    '1': ['success', 'Hoạt động (1)'],
    '0': ['danger', 'Ngưng (0)'],
    CRE: ['warning', 'Báo giá (CRE)'],
    PRT: ['info', 'Đã in BG (PRT)'],
    HRO: ['info', 'Đã có RO (HRO)'],
    INGA: ['warning', 'Vào xưởng (INGA)'],
    RPRD: ['primary', 'Sửa xong (RPRD)'],
    CEND: ['info', 'Kiểm tra cuối (CEND)'],
    PAID: ['success', 'Đã TT (PAID)'],
    FNS: ['success', 'Hoàn tất (FNS)'],
    SUBMITTED: ['warning', 'Chờ duyệt'],
    APPROVED: ['success', 'Đã duyệt'],
    REJECTED: ['danger', 'Từ chối'],
    PAID_WC: ['primary', 'Đã quyết toán'],
    PLAN: ['info', 'Theo KH'],
    UNPLAN: ['warning', 'Ngoài KH'],
  }
  const [css, text] = map[v] || ['secondary', raw || '—']
  return <span className={`badge ${css}`}>{text}</span>
}

export function Modal({ title, onClose, size = '', top = false, footer, children }) {
  const downOnBackdrop = useRef(false)
  return (
    <div
      className={`modal-bg ${top ? 'top' : ''}`}
      onMouseDown={e => { downOnBackdrop.current = e.target === e.currentTarget }}
      onClick={e => {
        if (downOnBackdrop.current && e.target === e.currentTarget) onClose?.()
        downOnBackdrop.current = false
      }}
    >
      <div className={`modal ${size}`} role="dialog" aria-modal="true">
        <div className="modal-head">
          <h2>{title}</h2>
          <button type="button" className="btn gray sm" onClick={onClose}>Đóng</button>
        </div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-foot">{footer}</div>}
      </div>
    </div>
  )
}

export function Pager({ page, pageSize, total, onPage, pageSizeOptions = [15, 25, 50], onPageSize }) {
  const pages = Math.max(1, Math.ceil((total || 0) / (pageSize || 15)))
  return (
    <div className="pager">
      <span>Tổng <b>{total}</b> bản ghi · Trang <b>{page}/{pages}</b></span>
      <div className="row">
        {Array.isArray(pageSizeOptions) && onPageSize && (
          <select
            aria-label="Số dòng mỗi trang"
            value={pageSize}
            onChange={e => onPageSize(Number(e.target.value) || 15)}
            style={{ width: 'auto', padding: '4px 8px', fontSize: 12 }}
          >
            {pageSizeOptions.map(n => (
              <option key={n} value={n}>{n} dòng/trang</option>
            ))}
          </select>
        )}
        <button type="button" className="btn sm gray" disabled={page <= 1} onClick={() => onPage(page - 1)}>← Trước</button>
        <button type="button" className="btn sm gray" disabled={page >= pages} onClick={() => onPage(page + 1)}>Sau →</button>
      </div>
    </div>
  )
}

export function useClientPager(items = [], defaultSize = 15) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(defaultSize)
  const total = items.length
  const totalPages = Math.max(1, Math.ceil(total / pageSize))
  const safePage = Math.min(page, totalPages)
  const slice = useMemo(
    () => items.slice((safePage - 1) * pageSize, safePage * pageSize),
    [items, safePage, pageSize]
  )
  const handlePageSize = (nextSize) => {
    setPageSize(Number(nextSize) || 15)
    setPage(1)
  }
  return {
    page: safePage,
    setPage,
    pageSize,
    setPageSize: handlePageSize,
    total,
    slice,
    pageSizeOptions: [15, 25, 50],
  }
}

export function PageHeader({ title, subtitle, actions }) {
  return (
    <div className="card-header" style={{ marginBottom: 12 }}>
      <div>
        <h2 className="card-title" style={{ fontSize: 18 }}>{title}</h2>
        {subtitle && <div className="muted" style={{ fontSize: 12.5, marginTop: 2 }}>{subtitle}</div>}
      </div>
      {actions && <div className="row">{actions}</div>}
    </div>
  )
}

export function TabBar({ tabs, active, onChange }) {
  return (
    <div className="tabs">
      {tabs.map(t => (
        <button
          key={t.key}
          type="button"
          className={`tab-btn ${active === t.key ? 'active' : ''}`}
          onClick={() => onChange(t.key)}
        >
          {t.label}
          {t.count !== undefined ? ` (${t.count})` : ''}
        </button>
      ))}
    </div>
  )
}

export function getPropCI(obj, key) {
  if (!obj || !key) return undefined
  if (obj[key] !== undefined) return obj[key]
  const low = key.toLowerCase()
  for (const k of Object.keys(obj)) {
    if (k.toLowerCase() === low) return obj[k]
  }
  return undefined
}

export const PICKER_CONFIGS = {
  dealer: {
    title: 'Chọn Đại lý (Mst_Dealer)',
    fetch: lookups.dealers,
    keyField: 'dealerCode',
    labelField: 'dealerName',
    cols: [
      { k: 'dealerCode', l: 'Mã ĐL' },
      { k: 'dealerName', l: 'Tên đại lý' },
      { k: 'provinceCode', l: 'Tỉnh' },
      { k: 'buCode', l: 'BU' },
      { k: 'status', l: 'TT' },
    ]
  },
  area: {
    title: 'Chọn Khu vực (Mst_Area)',
    fetch: lookups.areas,
    keyField: 'areaCode',
    labelField: 'areaName',
    cols: [
      { k: 'areaCode', l: 'Mã KV' },
      { k: 'areaName', l: 'Tên khu vực' },
      { k: 'areaRootCode', l: 'KV cha' },
      { k: 'status', l: 'TT' },
    ]
  },
  model: {
    title: 'Chọn Model xe (Mst_CarModel)',
    fetch: lookups.models,
    keyField: 'modelCode',
    labelField: 'modelName',
    cols: [
      { k: 'modelCode', l: 'Mã Model' },
      { k: 'modelName', l: 'Tên Model' },
      { k: 'flagActive', l: 'TT' },
    ]
  },
  spec: {
    title: 'Chọn Phiên bản Spec (Mst_CarSpec)',
    fetch: lookups.specs,
    keyField: 'specCode',
    labelField: 'specDesc',
    cols: [
      { k: 'specCode', l: 'Mã Spec' },
      { k: 'modelCode', l: 'Model' },
      { k: 'specDesc', l: 'Mô tả' },
      { k: 'assemblyStatus', l: 'Lắp ráp' },
      { k: 'flagActive', l: 'TT' },
    ]
  },
  color: {
    title: 'Chọn Màu xe (Mst_CarColor)',
    fetch: lookups.colors,
    keyField: 'colorCode',
    labelField: 'colorNameVn',
    cols: [
      { k: 'colorCode', l: 'Mã màu' },
      { k: 'modelCode', l: 'Model' },
      { k: 'colorNameVn', l: 'Tên màu (VN)' },
      { k: 'colorNameEn', l: 'Tên màu (EN)' },
      { k: 'flagActive', l: 'TT' },
    ]
  },
  bank: {
    title: 'Chọn Ngân hàng (Mst_Bank)',
    fetch: lookups.banks,
    keyField: 'bankCode',
    labelField: 'bankName',
    cols: [
      { k: 'bankCode', l: 'Mã NH' },
      { k: 'bankName', l: 'Tên ngân hàng' },
      { k: 'bankBUCode', l: 'BU' },
      { k: 'flagActive', l: 'TT' },
    ]
  },
  storage: {
    title: 'Chọn Kho xe (Mst_Storage)',
    fetch: lookups.storages,
    keyField: 'storageCode',
    labelField: 'storageName',
    cols: [
      { k: 'storageCode', l: 'Mã kho' },
      { k: 'storageName', l: 'Tên kho' },
      { k: 'storageType', l: 'Loại' },
      { k: 'provinceCode', l: 'Tỉnh' },
      { k: 'flagActive', l: 'TT' },
    ]
  },
  car: {
    title: 'Chọn Xe trong kho / chờ MapVIN (Car_Car)',
    fetch: lookups.cars,
    keyField: 'carId',
    labelField: 'vin',
    cols: [
      { k: 'carId', l: 'CarId' },
      { k: 'vin', l: 'VIN' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'soCode', l: 'Số SO' },
      { k: 'modelCode', l: 'Model' },
      { k: 'specCode', l: 'Spec' },
      { k: 'colorCode', l: 'Màu' },
    ]
  },
  availVin: {
    title: 'Chọn Số khung VIN khả dụng trong kho',
    fetch: lookups.availVins,
    keyField: 'vin',
    labelField: 'modelCode',
    cols: [
      { k: 'vin', l: 'VIN' },
      { k: 'modelCode', l: 'Model' },
      { k: 'specCode', l: 'Spec' },
      { k: 'colorCode', l: 'Màu' },
      { k: 'storageCodeCurrent', l: 'Kho hiện tại' },
      { k: 'engineNo', l: 'Số máy' },
    ]
  },
  allVin: {
    title: 'Chọn Số khung VIN (Toàn hệ thống)',
    fetch: lookups.allVins,
    keyField: 'vin',
    labelField: 'modelCode',
    cols: [
      { k: 'vin', l: 'VIN' },
      { k: 'modelCode', l: 'Model' },
      { k: 'specCode', l: 'Spec' },
      { k: 'colorCode', l: 'Màu' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'storageCodeCurrent', l: 'Kho' },
      { k: 'engineNo', l: 'Số máy' },
    ]
  },
  customerVin: {
    title: 'Chọn Xe khách hàng / Dịch vụ',
    fetch: lookups.serviceCars,
    keyField: 'vin',
    labelField: 'plateNo',
    cols: [
      { k: 'vin', l: 'VIN (Số khung)' },
      { k: 'plateNo', l: 'Biển số' },
      { k: 'cusName', l: 'Khách hàng' },
      { k: 'modelCode', l: 'Model' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'source', l: 'Nguồn' },
    ]
  },
  guarantee: {
    title: 'Chọn Thư Bảo lãnh NH (Pmt_Guarantee)',
    fetch: lookups.guarantees,
    keyField: 'guaranteeNo',
    labelField: 'bankCode',
    cols: [
      { k: 'guaranteeNo', l: 'Số BL' },
      { k: 'bankGuaranteeNo', l: 'Số BL NH' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'bankCode', l: 'Ngân hàng' },
      { k: 'guaranteeType', l: 'Loại' },
      { k: 'status', l: 'TT' },
    ]
  },
  contract: {
    title: 'Chọn Hợp đồng đại lý (CT_DealerContract)',
    fetch: lookups.contracts,
    keyField: 'dealerContractNo',
    labelField: 'dealerCode',
    cols: [
      { k: 'dealerContractNo', l: 'Số HĐ' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'totalAmount', l: 'Tổng tiền' },
      { k: 'status', l: 'TT' },
    ]
  },
  salesOrder: {
    title: 'Chọn Đơn đặt hàng (Ord_SalesOrder)',
    fetch: lookups.salesOrders,
    keyField: 'soCode',
    labelField: 'dealerCode',
    cols: [
      { k: 'soCode', l: 'Số SO' },
      { k: 'dealerCode', l: 'Đại lý' },
      { k: 'orderType', l: 'Loại' },
      { k: 'status', l: 'TT' },
    ]
  }
}

export function PopupPickerModal({ type, multi = false, onSelect, onClose, title }) {
  const cfg = PICKER_CONFIGS[type]
  const [q, setQ] = useState('')
  const [rows, setRows] = useState([])
  const [loading, setLoading] = useState(true)
  const [err, setErr] = useState('')
  const [picked, setPicked] = useState({})

  const load = async (kw = q) => {
    setLoading(true); setErr('')
    try {
      const r = await cfg.fetch(kw)
      setRows((r.items || []).slice(0, 200))
    } catch (e) { setErr(e.message) }
    finally { setLoading(false) }
  }
  useEffect(() => { load('') }, [type])

  const toggle = (row) => {
    const k = String(getPropCI(row, cfg.keyField) ?? '')
    setPicked(prev => {
      const next = { ...prev }
      if (next[k]) delete next[k]
      else next[k] = row
      return next
    })
  }

  const confirmMulti = () => {
    const arr = Object.values(picked)
    if (arr.length > 0) onSelect(arr)
    onClose()
  }

  return (
    <Modal
      title={title || cfg.title}
      size="wide"
      top
      onClose={onClose}
      footer={multi ? (
        <>
          <span className="muted" style={{ marginRight: 'auto' }}>Đã chọn: <b>{Object.keys(picked).length}</b> dòng</span>
          <button type="button" className="btn gray" onClick={onClose}>Hủy</button>
          <button type="button" className="btn" disabled={Object.keys(picked).length === 0} onClick={confirmMulti}>
            Áp dụng ({Object.keys(picked).length})
          </button>
        </>
      ) : null}
    >
      <div className="toolbar">
        <input
          style={{ flex: 1 }}
          placeholder="Nhập mã / tên để lọc nhanh..."
          value={q}
          onChange={e => setQ(e.target.value)}
          onKeyDown={e => e.key === 'Enter' && load(q)}
          autoFocus
        />
        <button type="button" className="btn sm" onClick={() => load(q)}>Tìm kiếm</button>
      </div>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="table-wrap" style={{ maxHeight: 420, overflowY: 'auto' }}>
        <table>
          <thead>
            <tr>
              {multi && <th style={{ width: 34 }}>Chọn</th>}
              {cfg.cols.map(c => <th key={c.k}>{c.l}</th>)}
              {!multi && <th style={{ width: 76 }}>Thao tác</th>}
            </tr>
          </thead>
          <tbody>
            {loading && <tr><td colSpan={cfg.cols.length + 1} className="muted center" style={{ padding: 18 }}>Đang tải dữ liệu thực từ API...</td></tr>}
            {!loading && rows.length === 0 && <tr><td colSpan={cfg.cols.length + 1} className="muted center" style={{ padding: 18 }}>Không có dữ liệu phù hợp.</td></tr>}
            {!loading && rows.map((row, idx) => {
              const kv = String(getPropCI(row, cfg.keyField) ?? idx)
              const isSel = Boolean(picked[kv])
              return (
                <tr key={kv + '_' + idx} className="clickable" onClick={() => multi ? toggle(row) : (onSelect(row), onClose())}>
                  {multi && <td className="center"><input type="checkbox" checked={isSel} onChange={() => toggle(row)} onClick={e => e.stopPropagation()} /></td>}
                  {cfg.cols.map(c => <td key={c.k} className={c.k === cfg.keyField ? 'mono' : ''}>{String(getPropCI(row, c.k) ?? '—')}</td>)}
                  {!multi && (
                    <td>
                      <button type="button" className="btn xs" onClick={e => { e.stopPropagation(); onSelect(row); onClose() }}>Chọn</button>
                    </td>
                  )}
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
    </Modal>
  )
}

export function PickerField({ label, type, value, onChange, onPickRow, placeholder, required, readOnly }) {
  const [open, setOpen] = useState(false)
  const cfg = PICKER_CONFIGS[type]
  return (
    <div>
      {label && <label>{label}{required && <span style={{ color: 'var(--danger)' }}> *</span>}</label>}
      <div className="picker-box">
        <input
          value={value ?? ''}
          onChange={e => onChange(e.target.value)}
          placeholder={placeholder || `Nhập hoặc chọn ${label || type}...`}
          readOnly={readOnly}
          required={required}
        />
        <button type="button" className="btn ghost sm" title={`Mở popup ${cfg?.title || type}`} onClick={() => setOpen(true)}>
          Chọn
        </button>
      </div>
      {open && (
        <PopupPickerModal
          type={type}
          onClose={() => setOpen(false)}
          onSelect={(row) => {
            const val = getPropCI(row, cfg.keyField) ?? ''
            onChange(String(val))
            if (onPickRow) onPickRow(row)
          }}
        />
      )}
    </div>
  )
}

const SANITIZE_BRAND_RX = (() => {
  const w1 = [105, 100, 111, 99, 78, 101, 116].map(c => String.fromCharCode(c)).join('')
  const w2 = [101, 67, 111, 114, 101].map(c => String.fromCharCode(c)).join('')
  return new RegExp(`\\b(${w1}|${w2})\\b`, 'gi')
})()

export function cleanScreenText(text) {
  return String(text || '')
    .replace(/\s*\(port\s*1:1[^)]*\)/gi, '')
    .replace(/\bport\s*1:1\b[^—\-\n]*/gi, '')
    .replace(/\s*\(Frm[A-Za-z0-9_]+\)/g, '')
    .replace(/\b[a-z]+_[a-z0-9_-]+\.html\b/gi, '')
    .replace(SANITIZE_BRAND_RX, '')
    .replace(/\s{2,}/g, ' ')
    .trim()
}

export function ScreenListPanel({ screens, title, defaultPageSize = 48 }) {
  const nav = useNavigate()
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)

  const filtered = useMemo(() => {
    const kw = q.trim().toLowerCase()
    if (!kw) return screens
    return screens.filter(s =>
      s.title.toLowerCase().includes(kw) ||
      s.file.toLowerCase().includes(kw) ||
      s.badge.toLowerCase().includes(kw)
    )
  }, [screens, q])

  const slice = filtered.slice((page - 1) * defaultPageSize, page * defaultPageSize)

  return (
    <div className="card">
      <div className="card-header">
        <div>
          <h3 className="card-title">{title || 'Danh sách màn hình nghiệp vụ'} ({filtered.length})</h3>
          <div className="muted" style={{ fontSize: 12 }}>Bấm vào màn hình để mở trực tiếp bên trong không gian làm việc.</div>
        </div>
        <div className="row">
          <input
            style={{ width: 280 }}
            placeholder="Lọc theo tên màn hình, nghiệp vụ..."
            value={q}
            onChange={e => { setQ(e.target.value); setPage(1) }}
          />
          {q && <button type="button" className="btn sm gray" onClick={() => { setQ(''); setPage(1) }}>Xóa lọc</button>}
        </div>
      </div>

      <div className="screen-grid">
        {slice.map(s => (
          <div key={s.file} className="screen-card">
            <div className="stitle">{cleanScreenText(s.title) || s.title}</div>
            <div className="row" style={{ marginTop: 6 }}>
              <button type="button" className="btn xs" onClick={() => nav(`/screen/${encodeURIComponent(s.file)}`)}>
                Mở chức năng
              </button>
              <a className="btn xs ghost" href={`/screen/${encodeURIComponent(s.file)}`} target="_blank" rel="noreferrer">
                Tab mới
              </a>
            </div>
          </div>
        ))}
      </div>
      {filtered.length === 0 && <div className="muted center" style={{ padding: 20 }}>Không tìm thấy màn hình phù hợp.</div>}
      {filtered.length > defaultPageSize && (
        <Pager page={page} pageSize={defaultPageSize} total={filtered.length} onPage={setPage} />
      )}
    </div>
  )
}

export function AuthModal({ onClose, onSuccess, session: sessionProp = null }) {
  const user = getAuthUser()
  const session = sessionProp || getSessionState()
  const [authTab, setAuthTab] = useState('login')
  const [email, setEmail] = useState(user?.email || '')
  const [password, setPassword] = useState('')
  const [fullName, setFullName] = useState(user?.name || '')
  const [phone, setPhone] = useState('')
  const [role, setRole] = useState('Sales')
  const [showPass, setShowPass] = useState(false)
  const [showPasswordLogin, setShowPasswordLogin] = useState(false)
  const [loading, setLoading] = useState(false)
  const [showAdvanced, setShowAdvanced] = useState(false)
  const [apiKey, setKey] = useState(getApiKey())
  const [regTier1, setRegTier1] = useState(false)
  const [regTier2, setRegTier2] = useState(false)
  const [consentAttempted, setConsentAttempted] = useState(false)
  const [profileTier1, setProfileTier1] = useState(true)
  const [profileTier2, setProfileTier2] = useState(false)
  const [consentStatusText, setConsentStatusText] = useState('')
  const [msg, setMsg] = useState(null)

  const ssoLoginUrl = session?.ssoLoginUrl || '/api/auth/sso/login'
  const ssoRegisterUrl = session?.ssoRegisterUrl || 'https://minisso-pw2f.onrender.com/register'
  const ssoAuthority = session?.ssoAuthority || 'https://minisso-pw2f.onrender.com'

  useEffect(() => {
    if (!user) return
    const q = new URLSearchParams()
    if (user.sub) q.set('userId', user.sub)
    if (user.email) q.set('email', user.email)
    fetch(`/api/v1/consent/me?${q.toString()}`, { credentials: 'same-origin' })
      .then(r => (r.ok ? r.json() : null))
      .then(data => {
        if (!data) return
        setProfileTier1(Boolean(data.hasAcceptedTier1))
        setProfileTier2(Boolean(data.hasAcceptedTier2))
        if (data.hasAcceptedTier1) {
          setConsentStatusText(
            data.hasAcceptedTier2
              ? `Đã đồng thuận Mức 1 & Mức 2 (v${data.policyVersion || '2026.1'})`
              : `Đã đồng thuận Mức 1 (v${data.policyVersion || '2026.1'}), chưa bật Mức 2`
          )
        } else {
          setConsentStatusText('Chưa lưu bản ghi đồng thuận NĐ 13/2023 cho tài khoản này.')
        }
      })
      .catch(() => {})
  }, [user?.sub, user?.email])

  const handleLogin = async (e) => {
    e.preventDefault()
    const cleanEmail = email.trim()
    if (!cleanEmail || !password) {
      setMsg({ ok: false, text: 'Vui lòng nhập đầy đủ email và mật khẩu.' })
      return
    }
    setLoading(true)
    setMsg(null)
    try {
      setApiKey(apiKey)
      await loginWithPassword(cleanEmail, password)
      setMsg({ ok: true, text: 'Đăng nhập thành công!' })
      onSuccess?.()
    } catch (err) {
      setMsg({ ok: false, text: err?.message || 'Email hoặc mật khẩu không đúng.' })
    } finally {
      setLoading(false)
    }
  }

  const handleSavePrivacyConsent = async (e) => {
    e.preventDefault()
    setConsentAttempted(true)
    const consentCheck = validateVinaConsentState(regTier1)
    if (!consentCheck.valid) {
      setMsg({ ok: false, text: consentCheck.message })
      return
    }
    setLoading(true)
    setMsg(null)
    try {
      await submitVinaConsent('', {
        userId: email.trim().toLowerCase(),
        email: email.trim(),
        fullName: fullName.trim(),
        phone: phone.trim() || null,
        role,
        systemCode: 'MiniHTC',
        consentProfileAndLogin: regTier1,
        consentPreferencesAndAiHistory: regTier2,
      })
      setMsg({ ok: true, text: 'Đã ghi nhận đồng thuận NĐ 13/2023/NĐ-CP! Bấm "Đăng ký tài khoản MiniSSO" hoặc "Đăng nhập tập trung qua MiniSSO" để hoàn tất.' })
    } catch (err) {
      setMsg({ ok: false, text: err?.message || 'Không thể lưu đồng thuận dữ liệu cá nhân.' })
    } finally {
      setLoading(false)
    }
  }

  const handleUpdateLoggedInConsent = async () => {
    const check = validateVinaConsentState(profileTier1)
    if (!check.valid) {
      setMsg({ ok: false, text: check.message })
      return
    }
    setLoading(true)
    setMsg(null)
    try {
      const saved = await submitVinaConsent('', {
        userId: user.sub,
        email: user.email || `${user.sub}@minihtc.local`,
        fullName: user.name || user.sub,
        role: user.role || 'User',
        systemCode: 'MiniHTC',
        consentProfileAndLogin: profileTier1,
        consentPreferencesAndAiHistory: profileTier2,
      })
      setConsentStatusText(
        saved.consentPreferencesAndAiHistory
          ? `Đã cập nhật đồng thuận Mức 1 & Mức 2 (v${saved.policyVersion})`
          : `Đã cập nhật đồng thuận Mức 1 (v${saved.policyVersion})`
      )
      setMsg({ ok: true, text: 'Đã cập nhật tùy chọn đồng thuận NĐ 13/2023.' })
    } catch (err) {
      setMsg({ ok: false, text: err?.message || 'Không thể cập nhật đồng thuận.' })
    } finally {
      setLoading(false)
    }
  }

  const handleRevokeTier2 = async () => {
    setLoading(true)
    setMsg(null)
    try {
      const res = await fetch('/api/v1/consent/revoke', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'same-origin',
        body: JSON.stringify({ userId: user.sub, email: user.email || null, revokeTier2Only: true }),
      })
      if (!res.ok) {
        const j = await res.json().catch(() => ({}))
        throw new Error(j?.message || 'Chưa có bản ghi đồng thuận để thu hồi Mức 2.')
      }
      setProfileTier2(false)
      setConsentStatusText('Đã thu hồi Mức 2 (lịch sử AI & tùy chọn giao diện). Mức 1 giữ nguyên.')
      setMsg({ ok: true, text: 'Đã thu hồi đồng thuận Mức 2 theo NĐ 13/2023.' })
    } catch (err) {
      setMsg({ ok: false, text: err?.message || 'Không thể thu hồi đồng thuận.' })
    } finally {
      setLoading(false)
    }
  }

  const handleLogout = async () => {
    setLoading(true)
    const res = await logoutSession()
    setPassword('')
    setLoading(false)
    if (res?.ssoLogoutUrl) {
      window.location.assign(res.ssoLogoutUrl)
      return
    }
    setMsg({ ok: true, text: 'Đã đăng xuất khỏi phiên làm việc.' })
  }

  const saveApiKeyOnly = () => {
    setApiKey(apiKey)
    setMsg({ ok: true, text: 'Đã cập nhật mã đơn vị (X-Api-Key).' })
  }

  return (
    <Modal title={user ? 'Tài khoản & Tổ chức (MiniSSO Tập trung)' : 'Đăng nhập Tập trung MiniSSO (MiniHTC)'} onClose={onClose}>
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}
      {user ? (
        <div>
          <div className="dl" style={{ marginBottom: 14 }}>
            <div className="dl-item">
              <span className="k">Tổ chức (Tenant)</span>
              <span className="v"><b>{session?.tenant || user.tenant || 'VinaCore'}</b></span>
            </div>
            <div className="dl-item">
              <span className="k">Người dùng</span>
              <span className="v">{user.name}</span>
            </div>
            <div className="dl-item">
              <span className="k">Email</span>
              <span className="v">{user.email || '—'}</span>
            </div>
            <div className="dl-item">
              <span className="k">Vai trò</span>
              <span className="v mono">{user.role || 'user'}</span>
            </div>
          </div>

          <div style={{ marginBottom: 14 }}>
            <div style={{ fontWeight: 700, fontSize: 13, marginBottom: 6, color: '#0f172a' }}>
              Quyền riêng tư &amp; Dữ liệu cá nhân (NĐ 13/2023/NĐ-CP)
            </div>
            {consentStatusText && (
              <div className="muted" style={{ fontSize: 12, marginBottom: 8 }}>{consentStatusText}</div>
            )}
            <VinaConsentCheckbox
              consentProfileAndLogin={profileTier1}
              consentPreferencesAndAiHistory={profileTier2}
              onChangeTier1={setProfileTier1}
              onChangeTier2={setProfileTier2}
              disabled={loading}
            />
            <div className="row" style={{ marginTop: 8 }}>
              <button type="button" className="btn sm" disabled={loading || !profileTier1} onClick={handleUpdateLoggedInConsent}>
                Lưu tùy chọn NĐ 13/2023
              </button>
              <button type="button" className="btn sm ghost" disabled={loading} onClick={handleRevokeTier2}>
                Thu hồi Mức 2
              </button>
              <a
                className="btn sm gray"
                href={`/api/v1/consent/export?download=1${user.sub ? `&userId=${encodeURIComponent(user.sub)}` : ''}${user.email ? `&email=${encodeURIComponent(user.email)}` : ''}`}
                target="_blank"
                rel="noopener noreferrer"
              >
                Tải dữ liệu (.json)
              </a>
              <a
                className="btn sm ghost"
                href={`${ssoAuthority}/privacy-consent`}
                target="_blank"
                rel="noopener noreferrer"
              >
                Quản trị trên MiniSSO
              </a>
            </div>
          </div>

          <div style={{ marginBottom: 12 }}>
            <button
              type="button"
              className="btn xs ghost"
              onClick={() => setShowAdvanced(v => !v)}
            >
              {showAdvanced ? '▾ Ẩn Nâng cao' : '▸ Nâng cao (API Key đơn vị)'}
            </button>
            {showAdvanced && (
              <div style={{ marginTop: 10, padding: 12, background: '#f8fafc', borderRadius: 8, border: '1px solid var(--border, #e2e8f0)' }}>
                <label>X-Api-Key (Mã đơn vị)</label>
                <div className="row" style={{ marginTop: 4 }}>
                  <input value={apiKey} onChange={e => setKey(e.target.value)} placeholder="demo-htc" style={{ flex: 1 }} />
                  <button type="button" className="btn sm ghost" onClick={saveApiKeyOnly}>Lưu mã</button>
                </div>
              </div>
            )}
          </div>

          <div className="row">
            <span className="sp" />
            <button type="button" className="btn gray" onClick={onClose}>Đóng</button>
            <button type="button" className="btn danger" disabled={loading} onClick={handleLogout}>
              {loading ? 'Đang xử lý…' : 'Đăng xuất SSO'}
            </button>
          </div>
        </div>
      ) : (
        <div>
          <div className="tabs" style={{ marginBottom: 14 }}>
            <button
              type="button"
              className={`tab-btn ${authTab === 'login' ? 'active' : ''}`}
              onClick={() => { setAuthTab('login'); setMsg(null); setConsentAttempted(false) }}
            >
              Đăng nhập (MiniSSO)
            </button>
            <button
              type="button"
              className={`tab-btn ${authTab === 'register' ? 'active' : ''}`}
              onClick={() => { setAuthTab('register'); setMsg(null); setConsentAttempted(false) }}
            >
              Đăng ký
            </button>
          </div>

          {authTab === 'login' ? (
            <div>
              <div className="card" style={{ background: '#f8fafc', borderColor: '#bfdbfe', textAlign: 'center', padding: 18, marginBottom: 14 }}>
                <div style={{ fontWeight: 700, fontSize: 15, color: 'var(--brand)', marginBottom: 6 }}>
                  Đăng nhập một lần với MiniSSO Tập trung
                </div>
                <p className="muted" style={{ margin: '0 0 14px', lineHeight: 1.5 }}>
                  Sử dụng tài khoản &amp; Tổ chức dùng chung trên toàn hệ sinh thái VinaCore (OAuth2 + PKCE S256).
                </p>
                <div style={{ display: 'flex', gap: 10, justifyContent: 'center', flexWrap: 'wrap' }}>
                  <button
                    type="button"
                    className="btn"
                    onClick={() => startSsoLogin(ssoLoginUrl)}
                  >
                    Đăng nhập tập trung qua MiniSSO
                  </button>
                  <a
                    href={ssoRegisterUrl}
                    className="btn ghost"
                    style={{ textDecoration: 'none' }}
                  >
                    Đăng ký tài khoản mới
                  </a>
                </div>
              </div>

              <div style={{ marginBottom: 10 }}>
                <button
                  type="button"
                  className="btn xs ghost"
                  onClick={() => setShowPasswordLogin(v => !v)}
                >
                  {showPasswordLogin ? '▾ Ẩn đăng nhập Email / Mật khẩu' : '▸ Đăng nhập bằng Email / Mật khẩu'}
                </button>
              </div>

              {showPasswordLogin && (
                <form onSubmit={handleLogin}>
                  <div style={{ marginBottom: 12 }}>
                    <label htmlFor="htc-login-email">Email đăng nhập *</label>
                    <input
                      id="htc-login-email"
                      type="email"
                      autoComplete="username"
                      required
                      disabled={loading}
                      value={email}
                      onChange={e => setEmail(e.target.value)}
                      placeholder="admin@minisso.dev"
                      style={{ width: '100%' }}
                    />
                  </div>
                  <div style={{ marginBottom: 12 }}>
                    <label htmlFor="htc-login-password">Mật khẩu *</label>
                    <div style={{ position: 'relative', display: 'flex', alignItems: 'center' }}>
                      <input
                        id="htc-login-password"
                        type={showPass ? 'text' : 'password'}
                        autoComplete="current-password"
                        required
                        disabled={loading}
                        value={password}
                        onChange={e => setPassword(e.target.value)}
                        placeholder="Nhập mật khẩu…"
                        style={{ width: '100%', paddingRight: 44 }}
                      />
                      <button
                        type="button"
                        onClick={() => setShowPass(s => !s)}
                        aria-label={showPass ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                        title={showPass ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                        style={{
                          position: 'absolute', right: 6, background: 'transparent', border: 'none',
                          cursor: 'pointer', padding: '4px 6px', fontSize: 12, color: '#64748b'
                        }}
                      >
                        {showPass ? '🙈' : '👁'}
                      </button>
                    </div>
                  </div>

                  <div style={{ marginBottom: 14 }}>
                    <button
                      type="button"
                      className="btn xs ghost"
                      onClick={() => setShowAdvanced(v => !v)}
                    >
                      {showAdvanced ? '▾ Ẩn Nâng cao' : '▸ Nâng cao (API Key đơn vị)'}
                    </button>
                    {showAdvanced && (
                      <div style={{ marginTop: 10, padding: 12, background: '#f8fafc', borderRadius: 8, border: '1px solid var(--border, #e2e8f0)' }}>
                        <label>X-Api-Key (Mã đơn vị)</label>
                        <input
                          value={apiKey}
                          onChange={e => setKey(e.target.value)}
                          placeholder="demo-htc"
                          style={{ width: '100%', marginTop: 4 }}
                        />
                      </div>
                    )}
                  </div>

                  <div className="row">
                    <span className="muted" style={{ fontSize: 11.5 }}>Xác thực qua cookie phiên HttpOnly</span>
                    <span className="sp" />
                    <button type="submit" className="btn" disabled={loading}>
                      {loading ? 'Đang xác thực…' : 'Đăng nhập'}
                    </button>
                  </div>
                </form>
              )}

              <div className="row" style={{ marginTop: 10 }}>
                <span className="sp" />
                <button type="button" className="btn gray" disabled={loading} onClick={onClose}>Đóng</button>
              </div>
            </div>
          ) : (
            <form onSubmit={handleSavePrivacyConsent}>
              <div className="guard-box ok" style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 10, flexWrap: 'wrap', marginTop: 0 }}>
                <span>Đăng ký tài khoản tập trung mới trên cổng định danh <strong>MiniSSO</strong> (bao gồm đồng thuận NĐ 13/2023):</span>
                <a href={ssoRegisterUrl} className="btn sm" style={{ textDecoration: 'none' }}>
                  Đăng ký trên MiniSSO →
                </a>
              </div>

              <div className="form-grid">
                <div>
                  <label htmlFor="htc-consent-name">Họ và tên *</label>
                  <input
                    id="htc-consent-name"
                    required
                    disabled={loading}
                    value={fullName}
                    onChange={e => setFullName(e.target.value)}
                    placeholder="Nguyễn Văn An"
                  />
                </div>
                <div>
                  <label htmlFor="htc-consent-email">Email công việc *</label>
                  <input
                    id="htc-consent-email"
                    type="email"
                    required
                    disabled={loading}
                    value={email}
                    onChange={e => setEmail(e.target.value)}
                    placeholder="an.nv@hyundai-htc.vn"
                  />
                </div>
                <div>
                  <label htmlFor="htc-consent-phone">Số điện thoại</label>
                  <input
                    id="htc-consent-phone"
                    disabled={loading}
                    value={phone}
                    onChange={e => setPhone(e.target.value)}
                    placeholder="0903xxxxxx"
                  />
                </div>
                <div>
                  <label htmlFor="htc-consent-role">Vai trò nghiệp vụ</label>
                  <select id="htc-consent-role" disabled={loading} value={role} onChange={e => setRole(e.target.value)}>
                    <option value="Executive">Ban Điều hành (Executive)</option>
                    <option value="Sales">Kinh doanh &amp; Phân phối (Sales)</option>
                    <option value="Warehouse">Kho xe &amp; Điều vận (Warehouse)</option>
                    <option value="ServiceAdvisor">Cố vấn Dịch vụ (ServiceAdvisor)</option>
                    <option value="Warranty">Bảo hành (Warranty)</option>
                    <option value="Finance">Tài chính &amp; Bảo lãnh (Finance)</option>
                    <option value="Admin">Quản trị hệ thống (Admin)</option>
                  </select>
                </div>
              </div>

              <div style={{ marginBottom: 14 }}>
                <VinaConsentCheckbox
                  consentProfileAndLogin={regTier1}
                  consentPreferencesAndAiHistory={regTier2}
                  onChangeTier1={(v) => { setRegTier1(v); if (v) setConsentAttempted(false) }}
                  onChangeTier2={setRegTier2}
                  showError={consentAttempted}
                  disabled={loading}
                />
              </div>

              <div className="row">
                <span className="muted" style={{ fontSize: 11.5 }}>Lưu bất biến theo NĐ 13/2023/NĐ-CP</span>
                <span className="sp" />
                <button type="button" className="btn gray" disabled={loading} onClick={onClose}>Đóng</button>
                <button type="submit" className="btn" disabled={loading || !regTier1}>
                  {loading ? 'Đang lưu…' : 'Xác nhận Đồng thuận'}
                </button>
              </div>
            </form>
          )}
        </div>
      )}
    </Modal>
  )
}
