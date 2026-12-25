const TOKEN_KEY = 'minihtc_token'
const APIKEY_KEY = 'minihtc_apikey'
const DEFAULT_API_KEY = 'demo-htc'
export const DEFAULT_SESSION_META = {
  authenticated: false,
  name: null,
  email: null,
  tenant: null,
  roles: [],
  ssoAuthority: 'https://minisso-pw2f.onrender.com',
  ssoLoginUrl: '/api/auth/sso/login',
  ssoRegisterUrl: 'https://minisso-pw2f.onrender.com/register',
  ssoPortalUrl: 'https://minisso-pw2f.onrender.com/portal',
}
let cachedSession = null

export function getSessionState() {
  return cachedSession ? { ...DEFAULT_SESSION_META, ...cachedSession } : { ...DEFAULT_SESSION_META }
}

export function startSsoLogin(ssoLoginUrl = null) {
  const base = ssoLoginUrl || cachedSession?.ssoLoginUrl || '/api/auth/sso/login'
  const returnTo = `${window.location.pathname}${window.location.search}${window.location.hash}`
  window.location.assign(`${base}?returnTo=${encodeURIComponent(returnTo)}`)
}

function decodeJwtPayload(tok) {
  try {
    const parts = String(tok || '').split('.')
    if (parts.length !== 3) return null
    const b64 = parts[1].replace(/-/g, '+').replace(/_/g, '/')
    const json = decodeURIComponent(atob(b64).split('').map(c => '%' + ('00' + c.charCodeAt(0).toString(16)).slice(-2)).join(''))
    return JSON.parse(json)
  } catch {
    return null
  }
}

export function isTokenValid(tok) {
  const p = decodeJwtPayload(tok)
  if (!p) return false
  if (p.exp && p.exp * 1000 <= Date.now() + 15000) return false
  return true
}

export function getStoredToken() {
  try {
    const qp = new URLSearchParams(window.location.search).get('token')
    if (qp && isTokenValid(qp)) {
      localStorage.setItem(TOKEN_KEY, qp)
      return qp
    }
    const cached = localStorage.getItem(TOKEN_KEY)
    if (cached && isTokenValid(cached)) return cached
  } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  return ''
}

export function getApiKey() {
  try { return localStorage.getItem(APIKEY_KEY) || DEFAULT_API_KEY } catch { return DEFAULT_API_KEY }
}

export function setApiKey(v) {
  try { localStorage.setItem(APIKEY_KEY, (v || DEFAULT_API_KEY).trim()) } catch (err) { console.warn('[VinaCore]', err?.message || err); }
}

export function setManualToken(tok) {
  const clean = String(tok || '').trim()
  if (clean) localStorage.setItem(TOKEN_KEY, clean)
  else localStorage.removeItem(TOKEN_KEY)
  window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
}

export function clearToken() {
  cachedSession = null
  localStorage.removeItem(TOKEN_KEY)
  window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
}

export async function fetchSession() {
  try {
    const r = await fetch('/api/auth/session', { credentials: 'same-origin' })
    if (r.ok) {
      const s = { ...DEFAULT_SESSION_META, ...(await r.json()) }
      cachedSession = s
      window.dispatchEvent(new CustomEvent('minihtc:session-updated', { detail: s }))
      return s
    }
  } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  cachedSession = { ...DEFAULT_SESSION_META }
  return cachedSession
}

export async function loginWithPassword(email, password) {
  const r = await fetch('/api/auth/login', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email, password })
  })
  const j = await r.json().catch(() => null)
  if (!r.ok) {
    throw new Error(j?.error || 'Email hoặc mật khẩu không đúng.')
  }
  const sess = await fetchSession()
  if (!sess?.authenticated) {
    throw new Error('Không khởi tạo được phiên đăng nhập.')
  }
  window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
  return sess
}

export async function logoutSession() {
  let data = { ok: true, ssoLogoutUrl: null }
  try {
    const res = await fetch('/api/auth/logout', { method: 'POST', credentials: 'same-origin' })
    const parsed = await res.json().catch(() => null)
    if (parsed && typeof parsed === 'object') data = parsed
  } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  cachedSession = { ...DEFAULT_SESSION_META, ssoAuthority: cachedSession?.ssoAuthority || DEFAULT_SESSION_META.ssoAuthority, ssoLoginUrl: cachedSession?.ssoLoginUrl || DEFAULT_SESSION_META.ssoLoginUrl, ssoRegisterUrl: cachedSession?.ssoRegisterUrl || DEFAULT_SESSION_META.ssoRegisterUrl, ssoPortalUrl: cachedSession?.ssoPortalUrl || DEFAULT_SESSION_META.ssoPortalUrl }
  localStorage.removeItem(TOKEN_KEY)
  window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
  return data
}

export function getAuthUser() {
  if (cachedSession?.authenticated) {
    return {
      sub: cachedSession.email || cachedSession.name || 'user',
      name: cachedSession.name || cachedSession.email || 'Người dùng',
      email: cachedSession.email || '',
      tenant: cachedSession.tenant || 'VinaCore',
      role: Array.isArray(cachedSession.roles) ? cachedSession.roles.join(', ') : (cachedSession.roles || 'user'),
      iss: 'MiniSSO',
      exp: null,
    }
  }
  const tok = getStoredToken()
  const p = decodeJwtPayload(tok)
  if (!p) return null
  return {
    sub: p.sub || 'user',
    name: p.name || p.sub || 'Người dùng',
    email: p.email || '',
    tenant: p.tenant || 'VinaCore',
    role: Array.isArray(p.role) ? p.role.join(', ') : (p.role || 'user'),
    iss: p.iss || '',
    exp: p.exp ? new Date(p.exp * 1000) : null,
  }
}

let inflightTokenPromise = null

export async function ensureToken(forceRefresh = false, { promptOnMissing = false } = {}) {
  if (!forceRefresh) {
    if (cachedSession?.authenticated) return '__cookie__'
    const existing = getStoredToken()
    if (existing) return existing
  }
  if (inflightTokenPromise && !forceRefresh) return inflightTokenPromise

  inflightTokenPromise = (async () => {
    const sess = await fetchSession()
    if (sess?.authenticated) {
      window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
      return '__cookie__'
    }

    if (promptOnMissing) {
      window.dispatchEvent(new CustomEvent('minihtc:auth-required'))
    }
    return ''
  })()

  try {
    return await inflightTokenPromise
  } finally {
    inflightTokenPromise = null
  }
}

export function qs(params = {}) {
  const sp = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && String(v).trim() !== '') {
      sp.set(k, String(v).trim())
    }
  }
  const s = sp.toString()
  return s ? `?${s}` : ''
}

export async function isAuthenticated() {
  const tok = await ensureToken(false)
  return Boolean(tok)
}

// API thường trả mã kỹ thuật ở `error` và câu tiếng Việt ở `message`: người dùng phải thấy câu, không phải mã.
function apiError(data, status) {
  const isCode = v => /^[\w.-]+$/.test(v) && /[A-Z_]/.test(v)
  const texts = [data?.error, data?.message, data?.title, data].filter(v => typeof v === 'string' && v.trim())
  const text = texts.find(v => !isCode(v))
  const code = data?.code || data?.errorCode
  const err = new Error(text ? (code ? `[${code}] ${text}` : text)
    : code || texts[0] ? `Không thực hiện được (mã lỗi ${code || texts[0]}).` : `Lỗi HTTP ${status}`)
  err.status = status
  err.data = data
  return err
}

export async function rawApiFetch(path, opts = {}) {
  const tok = getStoredToken()
  const useBearer = tok && tok !== '__cookie__'
  const hasBody = opts.body !== undefined
  const headers = {
    'X-Api-Key': getApiKey(),
    ...(hasBody ? { 'Content-Type': 'application/json' } : {}),
    ...(useBearer ? { Authorization: `Bearer ${tok}` } : {}),
    ...(opts.headers || {}),
  }
  const res = await fetch(path, {
    credentials: 'same-origin',
    ...opts,
    headers,
    body: hasBody && typeof opts.body !== 'string' ? JSON.stringify(opts.body) : opts.body,
  })
  const text = await res.text()
  let data = null
  try { data = text ? JSON.parse(text) : null } catch { data = text }
  if (!res.ok) {
    throw apiError(data, res.status)
  }
  return data
}

export async function apiFetch(path, opts = {}) {
  let token = await ensureToken(false)
  const doReq = async (tok) => {
    const useBearer = tok && tok !== '__cookie__'
    const headers = {
      'X-Api-Key': getApiKey(),
      ...(opts.body !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...(useBearer ? { Authorization: `Bearer ${tok}` } : {}),
      ...(opts.headers || {}),
    }
    return fetch(path, {
      credentials: 'same-origin',
      ...opts,
      headers,
      body: opts.body !== undefined && typeof opts.body !== 'string' ? JSON.stringify(opts.body) : opts.body,
    })
  }

  let res = await doReq(token)
  if (res.status === 401) {
    cachedSession = null
    token = await ensureToken(true)
    if (token) res = await doReq(token)
  }

  if (res.status === 401) {
    cachedSession = null
    localStorage.removeItem(TOKEN_KEY)
    window.dispatchEvent(new CustomEvent('minihtc:auth-changed'))
    window.dispatchEvent(new CustomEvent('minihtc:auth-required'))
    throw new Error('Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại.')
  }

  const text = await res.text()
  let data = null
  try { data = text ? JSON.parse(text) : null } catch { data = text }
  if (!res.ok) {
    throw apiError(data, res.status)
  }
  return data
}

export function extractList(data) {
  if (!data) return { items: [], total: 0, count: 0 }
  if (Array.isArray(data)) return { items: data, total: data.length, count: data.length }
  const items = data.items || data.Items || data.data || data.Data || data.rows || data.cars || data.list || []
  const total = data.total ?? data.Total ?? data.totalCount ?? data.count ?? items.length
  return { items: Array.isArray(items) ? items : [], total, count: items.length, raw: data }
}

export function fmtMoney(n) {
  if (n === null || n === undefined || n === '') return '—'
  const v = Number(n)
  return Number.isNaN(v) ? String(n) : v.toLocaleString('vi-VN') + ' đ'
}

export function fmtNum(n) {
  if (n === null || n === undefined || n === '') return '—'
  const v = Number(n)
  return Number.isNaN(v) ? String(n) : v.toLocaleString('vi-VN')
}

export function fmtDate(s) {
  if (!s) return '—'
  const d = new Date(s)
  return Number.isNaN(d.getTime()) ? String(s) : d.toLocaleDateString('vi-VN')
}

export function todayIso() {
  return new Date().toISOString().slice(0, 10)
}

export function addDaysIso(days) {
  const d = new Date()
  d.setDate(d.getDate() + days)
  return d.toISOString().slice(0, 10)
}

export function filterLocal(list, q, fields) {
  const kw = (q || '').trim().toLowerCase()
  if (!kw) return list
  return list.filter(row => fields.some(f => String(row?.[f] ?? '').toLowerCase().includes(kw)))
}

// Lookups dùng chung cho Popup Pickers across 7 modules MiniHTC
export const lookups = {
  dealers: (q = '') => apiFetch('/api/dealers' + qs({ q })).then(extractList),
  areas: (q = '') => apiFetch('/api/areas' + qs({ q })).then(extractList),
  models: async (q = '') => {
    try {
      const r = await apiFetch('/api/mst/car-models' + qs({ q, pageSize: 200 })).then(extractList)
      if (r.items.length > 0) return r
    } catch (err) { console.warn('[VinaCore]', err?.message || err); }
    const fb = await apiFetch('/api/master/Model' + qs({ q })).then(extractList)
    return { ...fb, items: fb.items.map(x => ({ modelCode: x.code, modelName: x.name, flagActive: x.status })) }
  },
  specs: (q = '') => apiFetch('/api/carspecs' + qs({ q })).then(extractList),
  colors: async (q = '') => {
    try {
      const r = await apiFetch('/api/mst/car-colors' + qs({ q, pageSize: 200 })).then(extractList)
      if (r.items.length > 0) return r
    } catch (err) { console.warn('[VinaCore]', err?.message || err); }
    const fb = await apiFetch('/api/master/Color' + qs({ q })).then(extractList)
    return { ...fb, items: fb.items.map(x => ({ colorCode: x.code, colorNameVn: x.name, flagActive: x.status })) }
  },
  banks: (q = '') => apiFetch('/api/mstbanks').then(extractList).then(r => ({ ...r, items: filterLocal(r.items, q, ['bankCode', 'bankName', 'bankBUCode']) })),
  storages: (q = '') => apiFetch('/api/storages' + qs({ q })).then(extractList),
  cars: (q = '') => apiFetch('/api/wh/vin-map/cars' + qs({ q })).then(extractList),
  availVins: (q = '') => apiFetch('/api/wh/vin-map/avail-vins' + qs({ q })).then(extractList),
  allVins: async (q = '') => {
    const res = await apiFetch('/api/vins/search' + qs({ vin: q, recordCount: 200 })).then(extractList)
    const mapped = (res.items || []).map(x => ({
      vin: x.cvVIN || x.vin || '',
      modelCode: x.cvModelCode || x.modelCode || '',
      specCode: x.cvSpecCode || x.specCode || '',
      colorCode: x.cvColorCode || x.colorCode || '',
      dealerCode: x.ccDealerCode || x.dealerCode || '',
      storageCodeCurrent: x.cvStorageCodeCurrent || x.storageCodeCurrent || '',
      engineNo: x.cvEngineNo || x.engineNo || '',
      flagMapVIN: x.ccFlagMapVIN || '',
    })).filter(x => x.vin)
    return { ...res, items: filterLocal(mapped, q, ['vin', 'modelCode', 'specCode', 'dealerCode', 'engineNo']) }
  },
  serviceCars: async (q = '') => {
    const [sc, av] = await Promise.all([
      apiFetch('/api/servicecars' + qs({ q })).then(extractList).catch(() => ({ items: [] })),
      apiFetch('/api/vins/search' + qs({ vin: q, recordCount: 150 })).then(extractList).catch(() => ({ items: [] })),
    ])
    const seen = new Set()
    const merged = []
    for (const x of (sc.items || [])) {
      const vin = x.frameNo || x.vin || ''
      if (!vin || seen.has(vin)) continue
      seen.add(vin)
      merged.push({
        vin,
        plateNo: x.plateNo || '',
        cusName: x.cusName || '',
        cusMobile: x.cusMobile || '',
        modelCode: x.modelCode || '',
        colorCode: x.colorCode || '',
        dealerCode: x.dealerCode || '',
        engineNo: x.engineNo || '',
        currentKm: x.currentKm ?? '',
        source: 'Xe khách hàng',
      })
    }
    for (const x of (av.items || [])) {
      const vin = x.cvVIN || x.vin || ''
      if (!vin || seen.has(vin)) continue
      seen.add(vin)
      merged.push({
        vin,
        plateNo: '',
        cusName: '',
        cusMobile: '',
        modelCode: x.cvModelCode || x.modelCode || '',
        colorCode: x.cvColorCode || x.colorCode || '',
        dealerCode: x.ccDealerCode || x.dealerCode || '',
        engineNo: x.cvEngineNo || x.engineNo || '',
        currentKm: '',
        source: 'Toàn hệ thống',
      })
    }
    const filtered = filterLocal(merged, q, ['vin', 'plateNo', 'cusName', 'modelCode', 'dealerCode', 'engineNo'])
    return { items: filtered, total: filtered.length, count: filtered.length }
  },
  guarantees: (q = '') => apiFetch('/api/bankgrts' + qs({ grtNo: q })).then(extractList),
  contracts: (q = '') => apiFetch('/api/dealercontracts' + qs({ dealer: q })).then(extractList),
  salesOrders: (q = '') => apiFetch('/api/salesorders' + qs({ dealer: q })).then(extractList),
}

export const api = {
  whoami: () => apiFetch('/api/whoami'),
  dashboardSummary: () => apiFetch('/api/dashboard/summary'),

  // Master
  dealers: (f) => apiFetch('/api/dealers' + qs(f)).then(extractList),
  dealerSave: (b) => apiFetch('/api/dealers', { method: 'POST', body: b }),
  dealerDelete: (code) => apiFetch(`/api/dealers/${encodeURIComponent(code)}`, { method: 'DELETE' }),

  areas: (f) => apiFetch('/api/areas' + qs(f)).then(extractList),
  areaSave: (b) => apiFetch('/api/areas', { method: 'POST', body: b }),
  areaDelete: (code) => apiFetch(`/api/areas/${encodeURIComponent(code)}`, { method: 'DELETE' }),

  storages: (f) => apiFetch('/api/storages' + qs(f)).then(extractList),
  storageSave: (b) => apiFetch('/api/storages', { method: 'POST', body: b }),

  banks: (f) => apiFetch('/api/mstbanks' + qs(f)).then(extractList),
  bankSave: (b) => apiFetch('/api/mstbanks', { method: 'POST', body: b }),

  carModels: (f) => apiFetch('/api/mst/car-models' + qs(f)).then(extractList),
  carModelSave: (b) => apiFetch('/api/mst/car-models/save', { method: 'POST', body: b }),
  carSpecs: (f) => apiFetch('/api/carspecs' + qs(f)).then(extractList),
  carSpecSave: (b) => apiFetch('/api/carspecs', { method: 'POST', body: b }),
  carColors: (f) => apiFetch('/api/mst/car-colors' + qs(f)).then(extractList),
  carColorSave: (b) => apiFetch('/api/mst/car-colors/save', { method: 'POST', body: b }),

  masterCategories: () => apiFetch('/api/master-categories').then(extractList),
  masterList: (cat, f) => apiFetch(`/api/master/${encodeURIComponent(cat)}` + qs(f)).then(extractList),
  masterSave: (cat, b) => apiFetch(`/api/master/${encodeURIComponent(cat)}`, { method: 'POST', body: b }),
  masterDelete: (cat, code) => apiFetch(`/api/master/${encodeURIComponent(cat)}/${encodeURIComponent(code)}`, { method: 'DELETE' }),

  // Sales
  salesOrders: (f) => apiFetch('/api/salesorders' + qs(f)).then(extractList),
  salesOrderCreate: (b) => apiFetch('/api/salesorders', { method: 'POST', body: b }),
  salesOrderLines: (code) => apiFetch(`/api/salesorders/${encodeURIComponent(code)}/lines`),
  salesOrderAction: (code, act, b) => apiFetch(`/api/salesorders/${encodeURIComponent(code)}/${act}`, { method: 'POST', body: b }),

  dealerContracts: (f) => apiFetch('/api/dealercontracts' + qs(f)).then(extractList),
  dealerContractCreate: (b) => apiFetch('/api/dealercontracts', { method: 'POST', body: b }),
  dealerContractCars: (no) => apiFetch(`/api/dealercontracts/${encodeURIComponent(no)}/cars`),
  dealerContractAction: (no, act, b) => apiFetch(`/api/dealercontracts/${encodeURIComponent(no)}/${act}`, { method: 'POST', body: b }),

  deliveryOrders: (f) => apiFetch('/api/ops/approve-do' + qs(f)).then(extractList),
  deliveryOrderGet: (no) => apiFetch(`/api/ops/approve-do/${encodeURIComponent(no)}`),
  deliveryOrderCreate: (b) => apiFetch('/api/deliveryorders', { method: 'POST', body: b }),
  deliveryOrderProcess: (no, b) => apiFetch(`/api/ops/approve-do/${encodeURIComponent(no)}/process`, { method: 'POST', body: b }),
  deliveryOrderApprove1: (no, b = { Approve: true }) => apiFetch(`/api/deliveryorders/${encodeURIComponent(no)}/approve1`, { method: 'POST', body: b }),
  deliveryOrderApprove2: (no, b = { Approve: true }) => apiFetch(`/api/deliveryorders/${encodeURIComponent(no)}/approve2`, { method: 'POST', body: b }),

  dealsManageSearch: (f) => apiFetch('/api/sales/dealer-deals-manage/search' + qs(f)).then(extractList),
  dealsManageGet: (no) => apiFetch(`/api/sales/dealer-deals-manage/${encodeURIComponent(no)}`),
  dealsManageSave: (no, b) => apiFetch(`/api/sales/dealer-deals-manage/${encodeURIComponent(no)}`, { method: 'PUT', body: b }),
  dealsManageSavePlates: (no, b) => apiFetch(`/api/sales/dealer-deals-manage/${encodeURIComponent(no)}/plate-no`, { method: 'POST', body: b }),
  dealerDeals: (f) => apiFetch('/api/dealerdeals' + qs(f)).then(extractList),
  dealerDealCreate: (b) => apiFetch('/api/dealerdeals', { method: 'POST', body: b }),
  dealSalesTypes: () => apiFetch('/api/mstdealersalestypes' + qs({ flagActive: '1' })).then(extractList),
  dealFileUpload: (fileName, uploadFileAsBase64String) => apiFetch('/api/uploads/tab', { method: 'POST', body: { fileName, uploadFileAsBase64String } }),
  retailContractsApproved: (dlrContractNo) => apiFetch('/api/sales/retail-contracts/search' + qs({ dlrContractNo, status: 'A' })),

  // Warehouse
  whTonKho: (f) => apiFetch('/api/wh/reports/tonkho' + qs(f)),
  whXuatKho: (f) => apiFetch('/api/wh/reports/xuat-kho' + qs(f)),
  whMapCars: (f) => apiFetch('/api/wh/vin-map/cars' + qs(f)).then(extractList),
  whAvailVins: (f) => apiFetch('/api/wh/vin-map/avail-vins' + qs(f)).then(extractList),
  whMapVin: (b) => apiFetch('/api/wh/vin-map/map', { method: 'POST', body: b }),
  whUnmapVin: (b) => apiFetch('/api/wh/vin-unmap/unmap', { method: 'POST', body: b }),

  // Finance
  bankPms: (f) => apiFetch('/api/bankpms' + qs(f)).then(extractList),
  bankPmCreate: (b) => apiFetch('/api/bankpms', { method: 'POST', body: b }),
  bankPmCars: (no) => apiFetch(`/api/bankpms/${encodeURIComponent(no)}/cars`),
  bankPmAction: (no, act, b) => apiFetch(`/api/bankpms/${encodeURIComponent(no)}/${act}`, { method: 'POST', body: b }),

  bankGrts: (f) => apiFetch('/api/bankgrts' + qs(f)).then(extractList),
  bankGrtCreate: (b) => apiFetch('/api/bankgrts', { method: 'POST', body: b }),
  bankGrtCars: (no) => apiFetch(`/api/bankgrts/${encodeURIComponent(no)}/cars`),
  bankGrtAction: (no, act, params = {}) => apiFetch(`/api/bankgrts/${encodeURIComponent(no)}/${act}` + qs(params), { method: 'POST' }),
  bankGrtEditExpiry: (no, b) => apiFetch(`/api/bankgrts/${encodeURIComponent(no)}/edit-expiry`, { method: 'POST', body: b }),

  bankMortages: (f) => apiFetch('/api/bankmortages' + qs(f)).then(extractList),
  bankMortageSave: (b) => apiFetch('/api/bankmortages', { method: 'POST', body: b }),
  bankMortageToggle: (vin) => apiFetch(`/api/bankmortages/${encodeURIComponent(vin)}/toggle`, { method: 'POST' }),

  vatInvoices: (f) => apiFetch('/api/vatinvoices' + qs(f)).then(extractList),
  vatInvoiceCreate: (b) => apiFetch('/api/vatinvoices', { method: 'POST', body: b }),
  vatInvoiceCars: (code) => apiFetch(`/api/vatinvoices/${encodeURIComponent(code)}/cars`),
  vatInvoiceAction: (code, act, b) => apiFetch(`/api/vatinvoices/${encodeURIComponent(code)}/${act}`, { method: 'POST', body: b }),

  // Service
  repairOrders: (f) => apiFetch('/api/repairorders' + qs(f)).then(extractList),
  repairOrderCreate: (b) => apiFetch('/api/repairorders', { method: 'POST', body: b }),
  repairOrderGet: (no) => apiFetch(`/api/repairorders/${encodeURIComponent(no)}`),
  repairOrderAdvance: (no, toStatus, extra = {}) => {
    const now = new Date()
    const sd = new Date(now.getTime() - now.getTimezoneOffset() * 60000).toISOString().slice(0, 16)
    return apiFetch(`/api/repairorders/${encodeURIComponent(no)}/advance`, { method: 'POST', body: { toStatus, statusDate: sd, ...extra } })
  },
  repairOrderCreateRo: (no) => apiFetch(`/api/repairorders/${encodeURIComponent(no)}/create-ro`, { method: 'POST' }),
  repairOrderSetStatus: (no, toStatus) => apiFetch(`/api/repairorders/${encodeURIComponent(no)}/setstatus`, { method: 'POST', body: { toStatus } }),
  repairOrderDelete: (no) => apiFetch(`/api/repairorders/${encodeURIComponent(no)}`, { method: 'DELETE' }),
  serStockIns: (f) => apiFetch('/api/mod-service/inventory-acc/stock-in' + qs(f)).then(extractList),
  serOrderParts: (f) => apiFetch('/api/mod-service/order-parts' + qs(f)).then(extractList),

  // Warranty
  wclaims: (f) => apiFetch('/api/wclaims' + qs(f)).then(extractList),
  wclaimCreate: (b) => apiFetch('/api/wclaims', { method: 'POST', body: b }),
  wclaimAction: (no, act) => apiFetch(`/api/wclaims/${encodeURIComponent(no)}/${act}`, { method: 'POST' }),
  warrantyReportsHtc: (f) => apiFetch('/api/mod-service/warranty-reports-htc' + qs(f)).then(extractList),
  warrantyRegDateSearch: (f) => apiFetch('/api/v1/warranty/registration-date-search' + qs(f)),
  warrantyRegDateUpdate: (b) => apiFetch('/api/v1/warranty/registration-date-update', { method: 'POST', body: b }),
  warrantyRegDateExportUrl: (f) => '/api/v1/warranty/registration-date-export.xlsx' + qs(f),

  // Closure 100% (2021.1.TCMotor & 2010.HTC)
  closureStatementPms: (f) => apiFetch('/api/closure/statement-payment-a' + qs(f)).then(extractList),
  closureStatementPmSave: (b) => apiFetch('/api/closure/statement-payment-a', { method: 'POST', body: b }),
  closureStatementPmDelete: (ids) => apiFetch('/api/closure/statement-payment-a/delete', { method: 'POST', body: { ids } }),
  closurePendingVat: (f) => apiFetch('/api/closure/pending-vat' + qs(f)).then(extractList),
  closurePendingVatRelease: (b) => apiFetch('/api/closure/pending-vat/release', { method: 'POST', body: b }),
  closureMortgageReleases: (f) => apiFetch('/api/closure/mortgage-releases' + qs(f)).then(extractList),
  closureMortgageReleaseCreate: (b) => apiFetch('/api/closure/mortgage-releases', { method: 'POST', body: b }),
  closureMortgageReleaseDecide: (no, b) => apiFetch(`/api/closure/mortgage-releases/${encodeURIComponent(no)}/decide`, { method: 'POST', body: b }),
  closureOrderPolicyCars: (f) => apiFetch('/api/closure/order-policy/cars' + qs(f)),
  closureOrderPolicyUpdate: (b) => apiFetch('/api/closure/order-policy/update', { method: 'POST', body: b }),
  closurePrincipleDealer: (f) => apiFetch('/api/closure/principle-contracts-dealer' + qs(f)).then(extractList),
  closurePrincipleDealerSign: (no, b) => apiFetch(`/api/closure/principle-contracts-dealer/${encodeURIComponent(no)}/sign`, { method: 'POST', body: b }),
  closureForecastOrders: (f) => apiFetch('/api/closure/forecast-orders' + qs(f)).then(extractList),
  closureForecastOrderSave: (b) => apiFetch('/api/closure/forecast-orders', { method: 'POST', body: b }),
  closurePaymentAddCar: (cat, b) => apiFetch(`/api/closure/payment-add-car/${encodeURIComponent(cat)}`, { method: 'POST', body: b }),
  closureEmailTemplates: (f) => apiFetch('/api/closure/email-templates' + qs(f)).then(extractList),
  closureEmailTemplateSave: (b) => apiFetch('/api/closure/email-templates', { method: 'POST', body: b }),
  closureRepresentatives: (f) => apiFetch('/api/closure/representatives' + qs(f)).then(extractList),
  closureRptTtcck: (f) => apiFetch('/api/closure/reports/data-ttcck' + qs(f)),
  closureRptPivotNpp: (f) => apiFetch('/api/closure/reports/pivot-tonkho-npp' + qs(f)),
  closureRptPmSummary: (f) => apiFetch('/api/closure/reports/pm-summary' + qs(f)),
  closureRptShareDelivery: (f) => apiFetch('/api/closure/reports/share-info-delivery-plan' + qs(f)),
  closureRptXuatHoSo: (f) => apiFetch('/api/closure/reports/xuat-ho-so' + qs(f)),
  closureServicePrint: (f) => apiFetch('/api/closure/reports/service-print' + qs(f)),
}

function parseExportFilename(disposition, fallbackName) {
  if (!disposition) return fallbackName
  const utfMatch = /filename\*=UTF-8''([^;\n]+)/i.exec(disposition)
  if (utfMatch?.[1]) {
    try { return decodeURIComponent(utfMatch[1].trim()) } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  }
  const plainMatch = /filename="?([^";\n]+)"?/i.exec(disposition)
  if (plainMatch?.[1]) return plainMatch[1].trim()
  return fallbackName
}

function triggerBlobDownload(blob, fileName) {
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = fileName
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1500)
}

export async function downloadExportFile(url, fallbackName, opts = {}) {
  const tok = getStoredToken()
  const useBearer = tok && tok !== '__cookie__'
  const hasBody = opts.body !== undefined
  const headers = {
    'X-Api-Key': getApiKey(),
    ...(hasBody ? { 'Content-Type': 'application/json' } : {}),
    ...(useBearer ? { Authorization: `Bearer ${tok}` } : {}),
    ...(opts.headers || {}),
  }
  const res = await fetch(url, {
    method: opts.method || (hasBody ? 'POST' : 'GET'),
    credentials: 'same-origin',
    headers,
    body: hasBody ? (typeof opts.body === 'string' ? opts.body : JSON.stringify(opts.body)) : undefined,
  })
  if (!res.ok) {
    const text = await res.text().catch(() => '')
    let msg = `Không thể kết xuất tệp (HTTP ${res.status})`
    try {
      const parsed = text ? JSON.parse(text) : null
      if (parsed?.error || parsed?.message) msg = parsed.error || parsed.message
    } catch {
      if (text) msg = text
    }
    throw new Error(msg)
  }
  const blob = await res.blob()
  const fileName = parseExportFilename(res.headers.get('content-disposition'), fallbackName)
  triggerBlobDownload(blob, fileName)
  return fileName
}

function toExportSlug(input, fallback = 'BaoCao') {
  const ascii = String(input || '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/[^a-zA-Z0-9]+/g, '_')
    .replace(/^_+|_+$/g, '')
  return ascii ? ascii.slice(0, 60) : fallback
}

export async function exportTableXlsx(payload) {
  const slug = toExportSlug(payload?.title, 'BaoCao')
  return downloadExportFile('/api/v1/export/table.xlsx', `${slug}.xlsx`, { method: 'POST', body: payload })
}

export async function exportTablePdf(payload) {
  const slug = toExportSlug(payload?.title, 'BaoCao')
  return downloadExportFile('/api/v1/export/table.pdf', `${slug}.pdf`, { method: 'POST', body: payload })
}

function readCellText(cell) {
  if (!cell) return ''
  const clone = cell.cloneNode(true)
  clone.querySelectorAll('button, .btn, script, style').forEach(el => el.remove())
  const txt = (clone.textContent || '').replace(/\s+/g, ' ').trim()
  if (txt) return txt
  const field = cell.querySelector('select, input:not([type="hidden"]), textarea')
  if (field) {
    if (field.tagName === 'SELECT') {
      const opt = field.options?.[field.selectedIndex]
      return (opt?.text || field.value || '').trim()
    }
    return String(field.value || '').trim()
  }
  return ''
}

export function extractTableFromDocument(doc, fallbackTitle = '') {
  if (!doc) return null
  const win = doc.defaultView
  const isVisible = (el) => {
    if (!el) return false
    try {
      const st = win ? win.getComputedStyle(el) : null
      if (st && (st.display === 'none' || st.visibility === 'hidden')) return false
    } catch (err) { console.warn('[VinaCore]', err?.message || err); }
    return true
  }

  const tables = Array.from(doc.querySelectorAll('table')).filter(isVisible)
  let best = null
  let bestScore = -1

  for (const tbl of tables) {
    const theadRows = Array.from(tbl.querySelectorAll('thead tr'))
    const allRows = Array.from(tbl.querySelectorAll('tr')).filter(isVisible)
    const headerRow = theadRows.length > 0
      ? theadRows[theadRows.length - 1]
      : allRows.find(r => r.querySelectorAll('th').length > 0) || allRows[0]
    if (!headerRow) continue

    const rawHeaders = Array.from(headerRow.children).map(c => (c.textContent || '').replace(/\s+/g, ' ').trim())
    if (rawHeaders.length === 0) continue

    const bodyRows = tbl.tBodies?.length
      ? Array.from(tbl.tBodies).flatMap(tb => Array.from(tb.rows)).filter(r => r !== headerRow && isVisible(r))
      : allRows.filter(r => r !== headerRow)

    const parsedRows = []
    for (const tr of bodyRows) {
      const cells = Array.from(tr.children)
      if (cells.length === 1 && (cells[0].colSpan || 1) >= Math.max(2, rawHeaders.length)) {
        const msg = (cells[0].textContent || '').trim().toLowerCase()
        if (!msg || /không có|chưa có|no data|empty/.test(msg)) continue
      }
      const vals = rawHeaders.map((_, idx) => readCellText(cells[idx]))
      if (vals.some(v => v !== '')) parsedRows.push(vals)
    }

    const keepIdx = rawHeaders
      .map((h, idx) => ({ h, idx }))
      .filter(({ h, idx }) => {
        if (/^(thao tác|hành động|xử lý|action|actions)$/i.test(h)) return false
        if (!h && parsedRows.every(r => !r[idx])) return false
        return true
      })
      .map(x => x.idx)

    if (keepIdx.length === 0) continue
    const columns = keepIdx.map((idx, pos) => rawHeaders[idx] || `Cột ${pos + 1}`)
    const rows = parsedRows.map(r => keepIdx.map(idx => r[idx] || ''))
    const score = (rows.length > 0 ? 1000 : 0) + rows.length * 10 + columns.length
    if (score > bestScore) {
      bestScore = score
      best = { columns, rows }
    }
  }

  const h1 = doc.querySelector('h1, h2, .card-title')
  const docTitle = (h1?.textContent || doc.title || fallbackTitle || '').replace(/\s+/g, ' ').trim()

  if (best && (best.rows.length > 0 || best.columns.length > 0)) {
    return {
      title: docTitle || fallbackTitle || 'Báo cáo dữ liệu',
      columns: best.columns.slice(0, 50),
      rows: best.rows.slice(0, 10000),
    }
  }

  // Fallback: trích xuất KPI cards hoặc danh sách cặp nhãn-giá trị
  const kvRows = []
  doc.querySelectorAll('.kpi').forEach(k => {
    const lbl = (k.querySelector('.kpi-label, .l')?.textContent || '').replace(/\s+/g, ' ').trim()
    const val = (k.querySelector('.kpi-val, .v')?.textContent || '').replace(/\s+/g, ' ').trim()
    if (lbl || val) kvRows.push([lbl || 'Chỉ tiêu', val || '—'])
  })
  doc.querySelectorAll('.dl-item').forEach(d => {
    const k = (d.querySelector('.k')?.textContent || '').replace(/\s+/g, ' ').trim()
    const v = (d.querySelector('.v')?.textContent || '').replace(/\s+/g, ' ').trim()
    if (k || v) kvRows.push([k || 'Mục', v || '—'])
  })
  if (kvRows.length > 0) {
    return {
      title: docTitle || fallbackTitle || 'Thông tin màn hình',
      columns: ['Hạng mục', 'Giá trị'],
      rows: kvRows.slice(0, 10000),
    }
  }

  return null
}
