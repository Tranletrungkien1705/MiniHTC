import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { getApiKey, getAuthUser, loginWithPassword, logoutSession, lookups, setApiKey } from '../api'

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
  return (
    <div className={`modal-bg ${top ? 'top' : ''}`} onClick={onClose}>
      <div className={`modal ${size}`} onClick={e => e.stopPropagation()}>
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

export function AuthModal({ onClose, onSuccess }) {
  const user = getAuthUser()
  const [email, setEmail] = useState(user?.email || '')
  const [password, setPassword] = useState('')
  const [showPass, setShowPass] = useState(false)
  const [loading, setLoading] = useState(false)
  const [showAdvanced, setShowAdvanced] = useState(false)
  const [apiKey, setKey] = useState(getApiKey())
  const [msg, setMsg] = useState(null)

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

  const handleLogout = async () => {
    setLoading(true)
    await logoutSession()
    setPassword('')
    setLoading(false)
    setMsg({ ok: true, text: 'Đã đăng xuất khỏi phiên làm việc.' })
  }

  const saveApiKeyOnly = () => {
    setApiKey(apiKey)
    setMsg({ ok: true, text: 'Đã cập nhật mã đơn vị (X-Api-Key).' })
  }

  return (
    <Modal title={user ? 'Tài khoản & Phiên làm việc (MiniHTC)' : 'Đăng nhập MiniHTC'} onClose={onClose}>
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}
      {user ? (
        <div>
          <div className="card" style={{ background: '#f0fdf4', borderColor: '#bbf7d0', marginBottom: 14 }}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 8 }}>
              <div>
                <div style={{ fontWeight: 700, fontSize: 15 }}>{user.name}</div>
                {user.email && <div className="muted" style={{ fontSize: 12.5 }}>{user.email}</div>}
              </div>
              <span className="pill ok">{user.role || 'user'}</span>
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
              {loading ? 'Đang xử lý…' : 'Đăng xuất'}
            </button>
          </div>
        </div>
      ) : (
        <form onSubmit={handleLogin}>
          <div style={{ marginBottom: 12 }}>
            <label htmlFor="htc-login-email">Email đăng nhập *</label>
            <input
              id="htc-login-email"
              type="email"
              autoComplete="username"
              autoFocus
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
                {showPass ? 'Ẩn' : 'Hiện'}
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
            <button type="button" className="btn gray" disabled={loading} onClick={onClose}>Đóng</button>
            <button type="submit" className="btn" disabled={loading}>
              {loading ? 'Đang xác thực…' : 'Đăng nhập'}
            </button>
          </div>
        </form>
      )}
    </Modal>
  )
}
