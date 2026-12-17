import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, exportTablePdf, exportTableXlsx, isAuthenticated } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, StatusBadge, TabBar, useClientPager, useQueryTab } from '../components/UiKit'
import { useVinaPageExport } from '../vinacore-ui'

function splitMediaList(raw = '') {
  const s = String(raw || '').trim()
  if (!s) return []
  return s.split(/(?:\r?\n|;\s*(?=https?:|data:|\/)|,\s*(?=https?:|data:|\/))/i).map(x => x.trim()).filter(Boolean)
}

function isVideoMediaSrc(src = '') {
  const s = String(src || '').trim()
  return /^data:video\//i.test(s) || /\.(mp4|webm|mov|m4v)(\?|$)/i.test(s)
}

function isPdfMediaSrc(src = '') {
  const s = String(src || '').trim()
  return /^data:application\/pdf/i.test(s) || /\.pdf(\?|$)/i.test(s)
}

function buildHtcModelSvgDataUrl(code = '', name = '') {
  const c = String(code || 'HTC').slice(0, 12).replace(/[<>&"']/g, '')
  const n = String(name || 'Model Hyundai').slice(0, 22).replace(/[<>&"']/g, '')
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 160 96"><defs><linearGradient id="h" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="#002c5f"/><stop offset="100%" stop-color="#1d4ed8"/></linearGradient></defs><rect width="160" height="96" rx="10" fill="url(#h)"/><path d="M26 66 C30 56 42 50 56 48 L74 36 C84 31 100 30 116 33 L134 40 C141 44 146 53 148 64 L26 66 Z" fill="#93c5fd" fill-opacity="0.88"/><circle cx="54" cy="68" r="10" fill="#0f172a" stroke="#e2e8f0" stroke-width="2"/><circle cx="122" cy="68" r="10" fill="#0f172a" stroke="#e2e8f0" stroke-width="2"/><text x="12" y="22" font-family="Segoe UI,Arial,sans-serif" font-size="11.5" font-weight="800" fill="#ffffff">${c}</text><text x="12" y="88" font-family="Segoe UI,Arial,sans-serif" font-size="9" font-weight="600" fill="#dbeafe">${n}</text></svg>`
  return `data:image/svg+xml;utf8,${encodeURIComponent(svg)}`
}

function getHtcModelMedia(modelCode) {
  if (!modelCode) return { imageUrl: '', mediaUrls: '' }
  try {
    const raw = localStorage.getItem(`minihtc_model_media_${String(modelCode).toUpperCase()}`)
    if (raw) return JSON.parse(raw)
  } catch (err) {
    console.warn('[MasterModulePage] Không đọc được media model từ localStorage:', err)
  }
  return { imageUrl: '', mediaUrls: '' }
}

function saveHtcModelMedia(modelCode, media) {
  if (!modelCode) return
  try {
    localStorage.setItem(`minihtc_model_media_${String(modelCode).toUpperCase()}`, JSON.stringify(media || {}))
  } catch (err) {
    console.warn('[MasterModulePage] Không lưu được media model vào localStorage:', err)
  }
}

const MST_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'master')
const PARITY_650_SCREENS = SCREENS_CATALOG.filter(s => String(s.file || '').startsWith('parity/'))

const PARITY_MOD_FILTERS = [
  { id: 'all', label: 'Tất cả' },
  { id: 'master', label: 'Master' },
  { id: 'reports', label: 'Báo cáo' },
  { id: 'service', label: 'Dịch vụ' },
  { id: 'sales', label: 'Bán hàng' },
  { id: 'finance', label: 'Tài chính' },
  { id: 'system', label: 'Hệ thống' },
  { id: 'warehouse', label: 'Kho xe' },
  { id: 'warranty', label: 'Bảo hành' },
]

const MASTER_CATS = [
  { id: 'all', label: 'Tất cả' },
  { id: 'geo', label: 'Địa bàn & Đại lý', re: /(province|district|area|zone|dealer|dlr|network|deliverylocation)/i },
  { id: 'vehicle', label: 'Xe · Model · Spec · Màu', re: /(car|model|spec|color|vin|avn|gps|cabin|plate|opt)/i },
  { id: 'finance', label: 'Ngân hàng · Giá · Phí', re: /(bank|price|fee|cost|rate|tax|quota|payment|term|disburs)/i },
  { id: 'storage', label: 'Kho · Vận tải · Cảng', re: /(storage|port|transp|holiday|calendar|amplitude|threshold|mapvin)/i },
  { id: 'service', label: 'Dịch vụ · Phụ tùng · Bảo hành', re: /(ser_|part|maintain|warranty|complain|reception|cavity|campaign|insur)/i },
  { id: 'sys', label: 'Hệ thống · Nhân sự · Cấu hình', re: /(sys|user|staff|dept|department|position|qualif|param|config|setting|doc|file|age|marriage)/i },
]

export default function MasterModulePage() {
  const nav = useNavigate()
  const [tab, setTab] = useQueryTab('dealers', ['dealers', 'areas', 'storages', 'banks', 'vehicles', 'generic', 'all_masters', 'parity650', 'screens'])
  const [mstCat, setMstCat] = useState('all')
  const [mstQ, setMstQ] = useState('')
  const [mstPage, setMstPage] = useState(1)
  const [mstPageSize, setMstPageSize] = useState(15)
  const [parityMod, setParityMod] = useState('all')
  const [parityQ, setParityQ] = useState('')
  const [parityPage, setParityPage] = useState(1)
  const [parityPageSize, setParityPageSize] = useState(15)
  const [msg, setMsg] = useState(null)
  const [masterDetail, setMasterDetail] = useState(null)
  const [mediaTick, setMediaTick] = useState(0)
  const [tabCounts, setTabCounts] = useState({ dealers: 0, areas: 0, storages: 0, banks: 0 })

  // 1. Dealers
  const [dealers, setDealers] = useState([])
  const [dlQ, setDlQ] = useState('')
  const [dlForm, setDlForm] = useState({
    dealerCode: '', dealerName: '', provinceCode: 'HN', buCode: 'HTC', buPattern: 'HTC',
    dealerType: '3S', address: '', phone: '', email: '', taxCode: '', status: '1', flagActive: '1'
  })

  // 2. Areas
  const [areas, setAreas] = useState([])
  const [arQ, setArQ] = useState('')
  const [arForm, setArForm] = useState({ areaCode: '', areaName: '', areaRootCode: '', status: '1' })

  // 3. Storages
  const [storages, setStorages] = useState([])
  const [stQ, setStQ] = useState('')
  const [stForm, setStForm] = useState({ storageCode: '', storageName: '', storageType: 'BT', provinceCode: 'HN', storageAddress: '', flagActive: '1' })

  // 4. Banks
  const [banks, setBanks] = useState([])
  const [bkForm, setBkForm] = useState({
    BankCode: '', BankName: '', BankCodeParent: '', BankBUCode: 'HTC', BankBUPattern: 'HTC',
    PhoneNo: '', Address: '', FlagActive: '1', FlagPaymentBank: '1', FlagMortageBank: '1', FlagMonitorBank: '1'
  })

  // 5. Model / Spec / Color
  const [models, setModels] = useState([])
  const [specs, setSpecs] = useState([])
  const [colors, setColors] = useState([])
  const [mdForm, setMdForm] = useState({ modelCode: '', modelName: '', modelProductionCode: '', flagActive: '1' })

  // 6. Generic 40+ Master Categories
  const [cats, setCats] = useState([])
  const [selCat, setSelCat] = useState('Color')
  const [catRows, setCatRows] = useState([])
  const [catForm, setCatForm] = useState({ code: '', name: '', parentCode: '', status: '1' })

  const loadSummaryCounts = async () => {
    if (!(await isAuthenticated())) return
    try {
      const s = await api.dashboardSummary()
      setTabCounts({
        dealers: s?.dealers ?? 0,
        areas: s?.areas ?? 0,
        storages: s?.storages ?? 0,
        banks: s?.banks ?? 0,
      })
    } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  }

  const loadDealers = async (q = dlQ) => {
    if (!(await isAuthenticated())) return
    try { const r = await api.dealers({ q }); setDealers(r.items); setTabCounts(p => ({ ...p, dealers: r.items.length })) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadAreas = async (q = arQ) => {
    if (!(await isAuthenticated())) return
    try { const r = await api.areas({ q }); setAreas(r.items); setTabCounts(p => ({ ...p, areas: r.items.length })) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadStorages = async (q = stQ) => {
    if (!(await isAuthenticated())) return
    try { const r = await api.storages({ q }); setStorages(r.items); setTabCounts(p => ({ ...p, storages: r.items.length })) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadBanks = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.banks({}); setBanks(r.items); setTabCounts(p => ({ ...p, banks: r.items.length })) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadVehicleCatalogs = async () => {
    if (!(await isAuthenticated())) return
    try {
      const [m, s, c] = await Promise.all([api.carModels({ pageSize: 200 }), api.carSpecs({}), api.carColors({ pageSize: 200 })])
      setModels(m.items); setSpecs(s.items); setColors(c.items)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadCats = async () => {
    if (!(await isAuthenticated())) return
    try {
      const r = await api.masterCategories()
      setCats(r.items)
      if (r.items.length > 0 && !selCat) setSelCat(r.items[0].cat)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadCatRows = async (cat = selCat) => {
    if (!cat || !(await isAuthenticated())) return
    try { const r = await api.masterList(cat, {}); setCatRows(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const refreshActiveTab = () => {
    loadSummaryCounts()
    if (tab === 'dealers') loadDealers()
    else if (tab === 'areas') loadAreas()
    else if (tab === 'storages') loadStorages()
    else if (tab === 'banks') loadBanks()
    else if (tab === 'vehicles') loadVehicleCatalogs()
    else if (tab === 'generic') { loadCats(); loadCatRows() }
  }

  useEffect(() => {
    refreshActiveTab()
    const onAuth = () => refreshActiveTab()
    window.addEventListener('minihtc:auth-changed', onAuth)
    return () => window.removeEventListener('minihtc:auth-changed', onAuth)
  }, [tab])

  useEffect(() => { if (tab === 'generic') loadCatRows(selCat) }, [selCat])

  const saveDealer = async (e) => {
    e.preventDefault()
    try {
      const res = await api.dealerSave(dlForm)
      setMsg({ ok: true, text: `Đã lưu đại lý ${res.dealerCode} — ${res.dealerName}` })
      setDlForm({ dealerCode: '', dealerName: '', provinceCode: 'HN', buCode: 'HTC', buPattern: 'HTC', dealerType: '3S', address: '', phone: '', email: '', taxCode: '', status: '1', flagActive: '1' })
      loadDealers()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const delDealer = async (code) => {
    try { await api.dealerDelete(code); setMsg({ ok: true, text: `Đã xóa đại lý ${code}` }); setMasterDetail(null); loadDealers() }
    catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveArea = async (e) => {
    e.preventDefault()
    try {
      await api.areaSave({ ...arForm, areaRootCode: arForm.areaRootCode || null })
      setMsg({ ok: true, text: `Đã lưu khu vực ${arForm.areaCode}` })
      setArForm({ areaCode: '', areaName: '', areaRootCode: '', status: '1' })
      loadAreas()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveStorage = async (e) => {
    e.preventDefault()
    try {
      await api.storageSave(stForm)
      setMsg({ ok: true, text: `Đã lưu kho ${stForm.storageCode}` })
      setStForm({ storageCode: '', storageName: '', storageType: 'BT', provinceCode: 'HN', storageAddress: '', flagActive: '1' })
      loadStorages()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveBank = async (e) => {
    e.preventDefault()
    try {
      const res = await api.bankSave(bkForm)
      setMsg({ ok: true, text: `Đã lưu ngân hàng ${res.bankCode || bkForm.BankCode}` })
      setBkForm({ BankCode: '', BankName: '', BankCodeParent: '', BankBUCode: 'HTC', BankBUPattern: 'HTC', PhoneNo: '', Address: '', FlagActive: '1', FlagPaymentBank: '1', FlagMortageBank: '1', FlagMonitorBank: '1' })
      loadBanks()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveModel = async (e) => {
    e.preventDefault()
    try {
      const exists = models.some(m => m.modelCode === mdForm.modelCode.trim().toUpperCase())
      await api.carModelSave({ rows: [{ action: exists ? 'UPDATE' : 'ADD', ...mdForm }] })
      setMsg({ ok: true, text: `Đã lưu Model ${mdForm.modelCode}` })
      setMdForm({ modelCode: '', modelName: '', modelProductionCode: '', flagActive: '1' })
      loadVehicleCatalogs()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const saveCatItem = async (e) => {
    e.preventDefault()
    try {
      await api.masterSave(selCat, catForm)
      setMsg({ ok: true, text: `Đã lưu [${selCat}] ${catForm.code}` })
      setCatForm({ code: '', name: '', parentCode: '', status: '1' })
      loadCatRows()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const filteredMasterScreens = useMemo(() => {
    const cat = MASTER_CATS.find(c => c.id === mstCat)
    const kw = mstQ.trim().toLowerCase()
    return MST_SCREENS.filter(s => {
      if (cat && cat.re) {
        const hay = `${s.title} ${s.file} ${s.table || ''} ${s.badge || ''}`
        if (!cat.re.test(hay)) return false
      }
      if (!kw) return true
      return (
        s.title.toLowerCase().includes(kw) ||
        s.file.toLowerCase().includes(kw) ||
        (s.table || '').toLowerCase().includes(kw) ||
        (s.badge || '').toLowerCase().includes(kw)
      )
    })
  }, [mstCat, mstQ])

  const filteredParity650 = useMemo(() => {
    const kw = parityQ.trim().toLowerCase()
    return PARITY_650_SCREENS.filter(s => {
      if (parityMod !== 'all' && s.mod !== parityMod) return false
      if (!kw) return true
      return (
        s.title.toLowerCase().includes(kw) ||
        s.file.toLowerCase().includes(kw) ||
        (s.table || '').toLowerCase().includes(kw) ||
        (s.badge || '').toLowerCase().includes(kw)
      )
    })
  }, [parityMod, parityQ])

  const dealersPager = useClientPager(dealers, 15)
  const areasPager = useClientPager(areas, 15)
  const storagesPager = useClientPager(storages, 15)
  const banksPager = useClientPager(banks, 15)
  const modelsPager = useClientPager(models, 15)
  const specsPager = useClientPager(specs, 15)
  const colorsPager = useClientPager(colors, 15)
  const catPager = useClientPager(catRows, 15)

  const masterSlice = filteredMasterScreens.slice((mstPage - 1) * mstPageSize, mstPage * mstPageSize)
  const paritySlice = filteredParity650.slice((parityPage - 1) * parityPageSize, parityPage * parityPageSize)

  const buildMasterExportPayload = useCallback(() => {
    if (tab === 'dealers') {
      return {
        title: 'Danh mục Đại lý',
        subtitle: `Tổng số ${dealers.length} đại lý`,
        sheetName: 'DaiLy',
        columns: ['Mã ĐL', 'Tên đại lý', 'Tỉnh', 'BU', 'Điện thoại', 'Email', 'MST', 'Trạng thái'],
        rows: dealers.map(d => [d.dealerCode || '', d.dealerName || '', d.provinceCode || '', d.buCode || '', d.phone || d.dealerPhoneNo || '—', d.email || '—', d.taxCode || '—', d.status || d.flagActive || '1']),
      }
    }
    if (tab === 'areas') {
      return {
        title: 'Danh mục Khu vực',
        subtitle: `Tổng số ${areas.length} khu vực`,
        sheetName: 'KhuVuc',
        columns: ['Mã KV', 'Tên khu vực', 'KV cha', 'Cấp', 'Trạng thái'],
        rows: areas.map(a => [a.areaCode || '', a.areaName || '', a.areaRootCode || '—', String(a.level ?? ''), a.status || '1']),
      }
    }
    if (tab === 'storages') {
      return {
        title: 'Danh mục Kho xe',
        subtitle: `Tổng số ${storages.length} kho xe`,
        sheetName: 'KhoXe',
        columns: ['Mã kho', 'Tên kho', 'Loại kho', 'Tỉnh', 'Địa chỉ', 'Trạng thái'],
        rows: storages.map(s => [s.storageCode || '', s.storageName || '', s.storageType || '', s.provinceCode || '—', s.storageAddress || '—', s.flagActive || '1']),
      }
    }
    if (tab === 'banks') {
      return {
        title: 'Danh mục Ngân hàng',
        subtitle: `Tổng số ${banks.length} ngân hàng`,
        sheetName: 'NganHang',
        columns: ['Mã NH', 'Tên ngân hàng', 'NH cha', 'BU', 'Thanh toán', 'Thế chấp', 'Giám sát', 'Trạng thái'],
        rows: banks.map(b => [b.bankCode || '', b.bankName || '', b.bankCodeParent || '—', b.bankBUCode || '—', b.flagPaymentBank || '', b.flagMortageBank || '', b.flagMonitorBank || '', b.flagActive || '1']),
      }
    }
    if (tab === 'vehicles') {
      const combined = [
        ...models.map(m => ['Model', m.modelCode || '', m.modelProductionCode || '—', m.modelName || '—', m.flagActive || '1']),
        ...specs.map(s => ['Spec', s.specCode || '', s.modelCode || '—', s.specDesc || '—', s.assemblyStatus || '—']),
        ...colors.map(c => ['Màu', c.colorCode || '', c.modelCode || '—', c.colorName || c.colorVNName || '—', c.flagActive || '1']),
      ]
      return {
        title: 'Danh mục Model · Phiên bản Spec · Màu xe',
        subtitle: `${models.length} Model · ${specs.length} Spec · ${colors.length} Màu`,
        sheetName: 'ModelSpecMau',
        columns: ['Nhóm', 'Mã', 'Model / Tham chiếu', 'Tên / Mô tả', 'Trạng thái / Lắp ráp'],
        rows: combined,
      }
    }
    if (tab === 'generic') {
      return {
        title: `Danh mục Hệ thống: ${selCat}`,
        subtitle: `Tổng số ${catRows.length} mục`,
        sheetName: `DM_${selCat}`,
        columns: ['Mã', 'Tên hiển thị', 'Mã cha', 'Trạng thái'],
        rows: catRows.map(r => [r.code || '', r.name || '', r.parentCode || '—', r.status || '1']),
      }
    }
    if (tab === 'parity650') {
      return {
        title: `Danh mục ${PARITY_650_SCREENS.length} Màn hình Đối chiếu 1:1`,
        subtitle: `Đang lọc ${filteredParity650.length} / ${PARITY_650_SCREENS.length} màn hình đối chiếu schema`,
        sheetName: 'ManHinhDoiChieu650',
        columns: ['STT', 'Phân hệ', 'Tên màn hình', 'Bảng dữ liệu', 'Số cột', 'Đường dẫn'],
        rows: filteredParity650.map((s, idx) => [
          String(idx + 1),
          s.mod || 'master',
          cleanScreenText(s.title) || s.title,
          s.table || 'ParitySchema',
          String(s.cols || '—'),
          s.file,
        ]),
      }
    }
    return {
      title: `Danh mục ${MST_SCREENS.length} Bảng Master Data 1:1`,
      subtitle: `Tổng ${filteredMasterScreens.length} bảng / màn hình Master`,
      sheetName: 'DanhMucMaster',
      columns: ['STT', 'Tên danh mục', 'Bảng dữ liệu', 'Số cột', 'Đường dẫn'],
      rows: filteredMasterScreens.map((s, idx) => [
        String(idx + 1),
        cleanScreenText(s.title) || s.title,
        s.table || 'MasterData',
        String(s.cols || '—'),
        s.file,
      ]),
    }
  }, [tab, dealers, areas, storages, banks, models, specs, colors, selCat, catRows, filteredParity650, filteredMasterScreens])

  useVinaPageExport({
    title:
      tab === 'dealers' ? 'Danh mục Đại lý' :
      tab === 'areas' ? 'Danh mục Khu vực' :
      tab === 'storages' ? 'Danh mục Kho xe' :
      tab === 'banks' ? 'Danh mục Ngân hàng' :
      tab === 'vehicles' ? 'Danh mục Model · Spec · Màu xe' :
      tab === 'generic' ? `Danh mục Hệ thống: ${selCat}` :
      tab === 'parity650' ? `${PARITY_650_SCREENS.length} Màn hình Đối chiếu 1:1` :
      `Danh mục ${MST_SCREENS.length} Bảng Master 1:1`,
    onExportExcel: () => exportTableXlsx(buildMasterExportPayload()),
    onExportPdf: () => exportTablePdf(buildMasterExportPayload()),
  }, [buildMasterExportPayload, tab, selCat])

  return (
    <div>
      <PageHeader
        title="Danh mục Dữ liệu lõi (Master Data)"
        subtitle={`Quản trị Đại lý, Khu vực, Kho xe, Ngân hàng, Model / Spec / Màu và ${MST_SCREENS.length} bảng Master 1:1`}
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'dealers', label: 'Đại lý', count: dealers.length || tabCounts.dealers },
          { key: 'areas', label: 'Khu vực', count: areas.length || tabCounts.areas },
          { key: 'storages', label: 'Kho xe', count: storages.length || tabCounts.storages },
          { key: 'banks', label: 'Ngân hàng', count: banks.length || tabCounts.banks },
          { key: 'vehicles', label: 'Model · Spec · Màu' },
          { key: 'generic', label: 'Danh mục chung (40+)' },
          { key: 'all_masters', label: `Tất cả Danh mục Master (${MST_SCREENS.length} bảng 1:1)`, count: MST_SCREENS.length },
          { key: 'parity650', label: `${PARITY_650_SCREENS.length} màn hình đối chiếu`, count: PARITY_650_SCREENS.length },
          { key: 'screens', label: 'Danh mục màn Master', count: MST_SCREENS.length },
        ]}
      />

      {tab === 'dealers' && (
        <>
          <form className="card" onSubmit={saveDealer}>
            <div className="section-h"><span>Thêm / Cập nhật Đại lý</span></div>
            <div className="form-grid">
              <div><label>Mã ĐL *</label><input value={dlForm.dealerCode} onChange={e => setDlForm({ ...dlForm, dealerCode: e.target.value })} placeholder="VD: DL001" required /></div>
              <div><label>Tên đại lý *</label><input value={dlForm.dealerName} onChange={e => setDlForm({ ...dlForm, dealerName: e.target.value })} placeholder="Hyundai ..." required /></div>
              <div><label>Mã Tỉnh *</label><input value={dlForm.provinceCode} onChange={e => setDlForm({ ...dlForm, provinceCode: e.target.value })} required /></div>
              <div><label>BUCode *</label><input value={dlForm.buCode} onChange={e => setDlForm({ ...dlForm, buCode: e.target.value })} required /></div>
              <div><label>BuPattern *</label><input value={dlForm.buPattern} onChange={e => setDlForm({ ...dlForm, buPattern: e.target.value })} required /></div>
              <div><label>Điện thoại</label><input value={dlForm.phone} onChange={e => setDlForm({ ...dlForm, phone: e.target.value })} /></div>
              <div><label>Email</label><input value={dlForm.email} onChange={e => setDlForm({ ...dlForm, email: e.target.value })} /></div>
              <div><label>MST</label><input value={dlForm.taxCode} onChange={e => setDlForm({ ...dlForm, taxCode: e.target.value })} /></div>
              <div><label>Địa chỉ</label><input value={dlForm.address} onChange={e => setDlForm({ ...dlForm, address: e.target.value })} /></div>
              <div><label>Trạng thái</label><select value={dlForm.status} onChange={e => setDlForm({ ...dlForm, status: e.target.value, flagActive: e.target.value })}><option value="1">Hoạt động (1)</option><option value="0">Ngưng (0)</option></select></div>
            </div>
            <button type="submit" className="btn">Lưu Đại lý</button>
          </form>

          <div className="card">
            <div className="toolbar">
              <input style={{ width: 260 }} placeholder="Tìm mã / tên đại lý..." value={dlQ} onChange={e => setDlQ(e.target.value)} onKeyDown={e => e.key === 'Enter' && loadDealers()} />
              <button type="button" className="btn sm" onClick={() => loadDealers()}>Tìm kiếm</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã ĐL</th><th>Tên đại lý</th><th>Tỉnh</th><th>BU</th><th>SĐT</th><th>Email</th><th>TT</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {dealersPager.slice.map(d => (
                    <tr key={d.dealerCode} className="clickable" onClick={() => setMasterDetail({ kind: 'dealer', title: `Chi tiết Đại lý: ${d.dealerCode}`, data: d })}>
                      <td className="mono"><b>{d.dealerCode}</b></td>
                      <td>{d.dealerName}</td>
                      <td>{d.provinceCode}</td>
                      <td>{d.buCode}</td>
                      <td>{d.phone || d.dealerPhoneNo || '—'}</td>
                      <td>{d.email || '—'}</td>
                      <td><StatusBadge value={d.status || d.flagActive} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => setDlForm({
                          dealerCode: d.dealerCode, dealerName: d.dealerName || '', provinceCode: d.provinceCode || 'HN',
                          buCode: d.buCode || 'HTC', buPattern: d.buPattern || 'HTC', dealerType: d.dealerType || '3S',
                          address: d.address || '', phone: d.phone || '', email: d.email || '', taxCode: d.taxCode || '',
                          status: d.status || '1', flagActive: d.flagActive || '1'
                        })}>Sửa</button>
                        <button type="button" className="btn xs danger" onClick={() => setMasterDetail({ kind: 'dealer', title: `Chi tiết Đại lý: ${d.dealerCode}`, data: d })}>Chi tiết</button>
                      </td>
                    </tr>
                  ))}
                  {dealers.length === 0 && <tr><td colSpan={8} className="muted center">Không có dữ liệu đại lý.</td></tr>}
                </tbody>
              </table>
            </div>
            <Pager page={dealersPager.page} pageSize={dealersPager.pageSize} total={dealersPager.total} pageSizeOptions={dealersPager.pageSizeOptions} onPageSize={dealersPager.setPageSize} onPage={dealersPager.setPage} />
          </div>
        </>
      )}

      {tab === 'areas' && (
        <>
          <form className="card" onSubmit={saveArea}>
            <div className="form-grid">
              <div><label>Mã Khu vực *</label><input value={arForm.areaCode} onChange={e => setArForm({ ...arForm, areaCode: e.target.value })} required /></div>
              <div><label>Tên Khu vực *</label><input value={arForm.areaName} onChange={e => setArForm({ ...arForm, areaName: e.target.value })} required /></div>
              <PickerField label="Khu vực cha" type="area" value={arForm.areaRootCode} onChange={v => setArForm({ ...arForm, areaRootCode: v })} />
              <div><label>Trạng thái</label><select value={arForm.status} onChange={e => setArForm({ ...arForm, status: e.target.value })}><option value="1">Hiệu lực (1)</option><option value="0">Ngưng (0)</option></select></div>
            </div>
            <button type="submit" className="btn">Lưu Khu vực</button>
          </form>
          <div className="card">
            <div className="toolbar">
              <input placeholder="Tìm khu vực..." value={arQ} onChange={e => setArQ(e.target.value)} />
              <button type="button" className="btn sm" onClick={() => loadAreas()}>Lọc</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã KV</th><th>Tên khu vực</th><th>KV cha</th><th>Cấp</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {areasPager.slice.map(a => (
                    <tr key={a.areaCode} className="clickable" onClick={() => setMasterDetail({ kind: 'area', title: `Chi tiết Khu vực: ${a.areaCode}`, data: a })}>
                      <td className="mono"><b>{a.areaCode}</b></td>
                      <td>{a.areaName}</td>
                      <td>{a.areaRootCode || '—'}</td>
                      <td>{a.level}</td>
                      <td><StatusBadge value={a.status} /></td>
                      <td className="row" onClick={e => e.stopPropagation()}>
                        <button type="button" className="btn xs ghost" onClick={() => setArForm({ areaCode: a.areaCode, areaName: a.areaName, areaRootCode: a.areaRootCode || '', status: a.status || '1' })}>Sửa</button>
                        <button type="button" className="btn xs danger" onClick={async () => { try { await api.areaDelete(a.areaCode); loadAreas() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Xóa</button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={areasPager.page} pageSize={areasPager.pageSize} total={areasPager.total} pageSizeOptions={areasPager.pageSizeOptions} onPageSize={areasPager.setPageSize} onPage={areasPager.setPage} />
          </div>
        </>
      )}

      {tab === 'storages' && (
        <>
          <form className="card" onSubmit={saveStorage}>
            <div className="form-grid">
              <div><label>Mã Kho *</label><input value={stForm.storageCode} onChange={e => setStForm({ ...stForm, storageCode: e.target.value })} required /></div>
              <div><label>Tên Kho *</label><input value={stForm.storageName} onChange={e => setStForm({ ...stForm, storageName: e.target.value })} required /></div>
              <div><label>Loại kho</label><select value={stForm.storageType} onChange={e => setStForm({ ...stForm, storageType: e.target.value })}><option value="BT">BT — Bãi tập kết</option><option value="DT">DT — Đóng thùng</option></select></div>
              <div><label>Mã Tỉnh</label><input value={stForm.provinceCode} onChange={e => setStForm({ ...stForm, provinceCode: e.target.value })} /></div>
              <div><label>Địa chỉ</label><input value={stForm.storageAddress} onChange={e => setStForm({ ...stForm, storageAddress: e.target.value })} /></div>
              <div><label>Trạng thái</label><select value={stForm.flagActive} onChange={e => setStForm({ ...stForm, flagActive: e.target.value })}><option value="1">Hoạt động</option><option value="0">Ngưng</option></select></div>
            </div>
            <button type="submit" className="btn">Lưu Kho xe</button>
          </form>
          <div className="card">
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã kho</th><th>Tên kho</th><th>Loại</th><th>Tỉnh</th><th>Địa chỉ</th><th>TT</th></tr></thead>
                <tbody>
                  {storagesPager.slice.map(s => (
                    <tr key={s.storageCode} className="clickable" onClick={() => setMasterDetail({ kind: 'storage', title: `Chi tiết Kho xe: ${s.storageCode}`, data: s })}>
                      <td className="mono"><b>{s.storageCode}</b></td>
                      <td>{s.storageName}</td>
                      <td>{s.storageType}</td>
                      <td>{s.provinceCode || '—'}</td>
                      <td>{s.storageAddress || '—'}</td>
                      <td><StatusBadge value={s.flagActive} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={storagesPager.page} pageSize={storagesPager.pageSize} total={storagesPager.total} pageSizeOptions={storagesPager.pageSizeOptions} onPageSize={storagesPager.setPageSize} onPage={storagesPager.setPage} />
          </div>
        </>
      )}

      {tab === 'banks' && (
        <>
          <form className="card" onSubmit={saveBank}>
            <div className="form-grid">
              <div><label>Mã Ngân hàng *</label><input value={bkForm.BankCode} onChange={e => setBkForm({ ...bkForm, BankCode: e.target.value })} required /></div>
              <div><label>Tên Ngân hàng *</label><input value={bkForm.BankName} onChange={e => setBkForm({ ...bkForm, BankName: e.target.value })} required /></div>
              <div><label>NH Cha</label><input value={bkForm.BankCodeParent} onChange={e => setBkForm({ ...bkForm, BankCodeParent: e.target.value })} /></div>
              <div><label>BUCode</label><input value={bkForm.BankBUCode} onChange={e => setBkForm({ ...bkForm, BankBUCode: e.target.value })} /></div>
              <div><label>Điện thoại</label><input value={bkForm.PhoneNo} onChange={e => setBkForm({ ...bkForm, PhoneNo: e.target.value })} /></div>
              <div><label>Địa chỉ</label><input value={bkForm.Address} onChange={e => setBkForm({ ...bkForm, Address: e.target.value })} /></div>
            </div>
            <button type="submit" className="btn">Lưu Ngân hàng</button>
          </form>
          <div className="card">
            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã NH</th><th>Tên ngân hàng</th><th>NH cha</th><th>BU</th><th>Thanh toán</th><th>Thế chấp</th><th>Giám sát</th><th>TT</th></tr></thead>
                <tbody>
                  {banksPager.slice.map(b => (
                    <tr key={b.bankCode} className="clickable" onClick={() => setMasterDetail({ kind: 'bank', title: `Chi tiết Ngân hàng: ${b.bankCode}`, data: b })}>
                      <td className="mono"><b>{b.bankCode}</b></td>
                      <td>{b.bankName}</td>
                      <td>{b.bankCodeParent || '—'}</td>
                      <td>{b.bankBUCode || '—'}</td>
                      <td>{b.flagPaymentBank}</td>
                      <td>{b.flagMortageBank}</td>
                      <td>{b.flagMonitorBank}</td>
                      <td><StatusBadge value={b.flagActive} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={banksPager.page} pageSize={banksPager.pageSize} total={banksPager.total} pageSizeOptions={banksPager.pageSizeOptions} onPageSize={banksPager.setPageSize} onPage={banksPager.setPage} />
          </div>
        </>
      )}

      {tab === 'vehicles' && (
        <div className="split-2">
          <div className="card">
            <h3 className="card-title" style={{ marginBottom: 10 }}>Model xe ({models.length})</h3>
            <form onSubmit={saveModel} className="toolbar">
              <input placeholder="Mã Model" value={mdForm.modelCode} onChange={e => setMdForm({ ...mdForm, modelCode: e.target.value })} style={{ width: 110 }} required />
              <input placeholder="Tên Model" value={mdForm.modelName} onChange={e => setMdForm({ ...mdForm, modelName: e.target.value })} style={{ flex: 1 }} required />
              <button type="submit" className="btn sm">Lưu Model</button>
            </form>
            <div className="table-wrap" data-media-tick={mediaTick}>
              <table>
                <thead><tr><th>Ảnh</th><th>Mã</th><th>Tên Model</th><th>TT</th></tr></thead>
                <tbody>
                  {modelsPager.slice.map(m => {
                    const mMedia = getHtcModelMedia(m.modelCode)
                    const thumb = splitMediaList(mMedia.imageUrl)[0] || buildHtcModelSvgDataUrl(m.modelCode, m.modelName)
                    return (
                      <tr key={m.modelCode} className="clickable" onClick={() => setMasterDetail({ kind: 'model', title: `Chi tiết Model: ${m.modelCode}`, data: m })}>
                        <td>
                          <img
                            src={thumb}
                            alt={m.modelName || m.modelCode}
                            style={{ width: 54, height: 34, objectFit: 'cover', borderRadius: 6, border: '1px solid var(--border)', display: 'block', background: '#002c5f' }}
                            onError={e => {
                              const fb = buildHtcModelSvgDataUrl(m.modelCode, m.modelName)
                              if (e.currentTarget.src !== fb) e.currentTarget.src = fb
                            }}
                          />
                        </td>
                        <td className="mono"><b>{m.modelCode}</b></td>
                        <td>{m.modelName}</td>
                        <td><StatusBadge value={m.flagActive} /></td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
            <Pager page={modelsPager.page} pageSize={modelsPager.pageSize} total={modelsPager.total} pageSizeOptions={modelsPager.pageSizeOptions} onPageSize={modelsPager.setPageSize} onPage={modelsPager.setPage} />
          </div>

          <div className="card">
            <h3 className="card-title" style={{ marginBottom: 10 }}>Phiên bản Spec ({specs.length}) & Màu ({colors.length})</h3>
            <div className="table-wrap" style={{ marginBottom: 8 }}>
              <table>
                <thead><tr><th>SpecCode</th><th>Model</th><th>Mô tả</th><th>Lắp ráp</th></tr></thead>
                <tbody>
                  {specsPager.slice.map(s => (
                    <tr key={s.specCode} className="clickable" onClick={() => setMasterDetail({ kind: 'spec', title: `Chi tiết Spec: ${s.specCode}`, data: s })}>
                      <td className="mono"><b>{s.specCode}</b></td>
                      <td>{s.modelCode}</td>
                      <td>{s.specDesc || '—'}</td>
                      <td>{s.assemblyStatus || '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={specsPager.page} pageSize={specsPager.pageSize} total={specsPager.total} pageSizeOptions={specsPager.pageSizeOptions} onPageSize={specsPager.setPageSize} onPage={specsPager.setPage} />
            <div className="table-wrap" style={{ marginTop: 12 }}>
              <table>
                <thead><tr><th>Mã màu</th><th>Model</th><th>Tên màu (VN)</th><th>Tên màu (EN)</th></tr></thead>
                <tbody>
                  {colorsPager.slice.map((c, idx) => (
                    <tr key={`${c.modelCode}_${c.colorCode}_${idx}`} className="clickable" onClick={() => setMasterDetail({ kind: 'color', title: `Chi tiết Màu: ${c.colorCode}`, data: c })}>
                      <td className="mono"><b>{c.colorCode}</b></td>
                      <td>{c.modelCode || '—'}</td>
                      <td>{c.colorNameVn || c.colorExtNameVN || '—'}</td>
                      <td>{c.colorNameEn || c.colorExtNameEN || '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={colorsPager.page} pageSize={colorsPager.pageSize} total={colorsPager.total} pageSizeOptions={colorsPager.pageSizeOptions} onPageSize={colorsPager.setPageSize} onPage={colorsPager.setPage} />
          </div>
        </div>
      )}

      {tab === 'generic' && (
        <div className="card">
          <div className="toolbar">
            <label style={{ margin: 0 }}>Danh mục:</label>
            <select value={selCat} onChange={e => setSelCat(e.target.value)} style={{ minWidth: 320 }}>
              {cats.length === 0 && <option value="">-- Đang tải / Chưa có danh mục --</option>}
              {cats.map(c => <option key={c.cat} value={c.cat}>{c.cat} — {c.label}</option>)}
            </select>
          </div>
          <form onSubmit={saveCatItem} className="toolbar">
            <input placeholder="Mã *" value={catForm.code} onChange={e => setCatForm({ ...catForm, code: e.target.value })} required />
            <input placeholder="Tên hiển thị *" value={catForm.name} onChange={e => setCatForm({ ...catForm, name: e.target.value })} style={{ minWidth: 240 }} required />
            <input placeholder="Mã cha (nếu có)" value={catForm.parentCode} onChange={e => setCatForm({ ...catForm, parentCode: e.target.value })} />
            <button type="submit" className="btn sm">Lưu mục</button>
          </form>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Mã</th><th>Tên</th><th>Mã cha</th><th>TT</th><th>Thao tác</th></tr></thead>
              <tbody>
                {catPager.slice.map(r => (
                  <tr key={r.code} className="clickable" onClick={() => setMasterDetail({ kind: 'cat', title: `Chi tiết Danh mục: ${r.code}`, data: r })}>
                    <td className="mono"><b>{r.code}</b></td>
                    <td>{r.name}</td>
                    <td>{r.parentCode || '—'}</td>
                    <td><StatusBadge value={r.status} /></td>
                    <td onClick={e => e.stopPropagation()}><button type="button" className="btn xs danger" onClick={async () => { try { await api.masterDelete(selCat, r.code); loadCatRows() } catch (e) { setMsg({ ok: false, text: e.message }) } }}>Xóa</button></td>
                  </tr>
                ))}
                {catRows.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có dữ liệu trong danh mục này.</td></tr>}
              </tbody>
            </table>
          </div>
          <Pager page={catPager.page} pageSize={catPager.pageSize} total={catPager.total} pageSizeOptions={catPager.pageSizeOptions} onPageSize={catPager.setPageSize} onPage={catPager.setPage} />
        </div>
      )}

      {tab === 'all_masters' && (
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Tất cả Danh mục Master 1:1 ({filteredMasterScreens.length} / {MST_SCREENS.length} bảng)</h3>
              <div className="muted" style={{ fontSize: 12 }}>Mở từng bảng Master với đầy đủ cột nghiệp vụ, CRUD lưu DB thực tế và kết xuất Excel / PDF trên thanh công cụ.</div>
            </div>
          </div>

          <div className="toolbar" style={{ flexWrap: 'wrap', gap: 8 }}>
            <input
              style={{ width: 320 }}
              placeholder="Tìm tên bảng Master, mã chức năng, tiêu đề..."
              value={mstQ}
              onChange={e => { setMstQ(e.target.value); setMstPage(1) }}
            />
            <div className="row" style={{ flexWrap: 'wrap', gap: 6 }}>
              {MASTER_CATS.map(c => (
                <button
                  key={c.id}
                  type="button"
                  className={`btn xs ${mstCat === c.id ? '' : 'ghost'}`}
                  onClick={() => { setMstCat(c.id); setMstPage(1) }}
                >
                  {c.label}
                </button>
              ))}
            </div>
          </div>

          <div className="screen-grid">
            {masterSlice.map(s => (
              <div key={s.file} className="screen-card">
                <div className="stitle">{cleanScreenText(s.title) || s.title}</div>
                <div className="row" style={{ marginTop: 4, gap: 6, flexWrap: 'wrap' }}>
                  {s.table && <span className="pill">{s.table}</span>}
                  {s.cols && <span className="muted" style={{ fontSize: 11 }}>{s.cols} cột</span>}
                </div>
                <div className="row" style={{ marginTop: 8 }}>
                  <button type="button" className="btn xs" onClick={() => nav(`/screen/${encodeURIComponent(s.file)}`)}>
                    Mở bảng 1:1
                  </button>
                  <a className="btn xs ghost" href={`/screen/${encodeURIComponent(s.file)}`} target="_blank" rel="noreferrer">
                    Tab mới
                  </a>
                </div>
              </div>
            ))}
          </div>
          {filteredMasterScreens.length === 0 && <div className="muted center" style={{ padding: 20 }}>Không tìm thấy bảng Master phù hợp.</div>}
          <Pager
            page={mstPage}
            pageSize={mstPageSize}
            total={filteredMasterScreens.length}
            pageSizeOptions={[15, 25, 50]}
            onPageSize={(sz) => { setMstPageSize(sz); setMstPage(1) }}
            onPage={setMstPage}
          />
        </div>
      )}

      {tab === 'parity650' && (
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Danh mục {PARITY_650_SCREENS.length} Màn hình Đối chiếu 1:1 ({filteredParity650.length} / {PARITY_650_SCREENS.length})</h3>
              <div className="muted" style={{ fontSize: 12 }}>Toàn bộ 650 màn hình đối chiếu schema 1:1 với đầy đủ cột nghiệp vụ, CRUD trực tiếp và xuất Excel / PDF trên thanh công cụ.</div>
            </div>
          </div>

          <div className="toolbar" style={{ flexWrap: 'wrap', gap: 8 }}>
            <input
              style={{ width: 320 }}
              placeholder="Tìm tên màn hình đối chiếu, tên bảng, phân hệ..."
              value={parityQ}
              onChange={e => { setParityQ(e.target.value); setParityPage(1) }}
            />
            <div className="row" style={{ flexWrap: 'wrap', gap: 6 }}>
              {PARITY_MOD_FILTERS.map(f => {
                const cnt = f.id === 'all'
                  ? PARITY_650_SCREENS.length
                  : PARITY_650_SCREENS.filter(s => s.mod === f.id).length
                return (
                  <button
                    key={f.id}
                    type="button"
                    className={`btn xs ${parityMod === f.id ? '' : 'ghost'}`}
                    onClick={() => { setParityMod(f.id); setParityPage(1) }}
                  >
                    {f.label} ({cnt})
                  </button>
                )
              })}
            </div>
          </div>

          <div className="screen-grid">
            {paritySlice.map(s => (
              <div key={s.file} className="screen-card">
                <div className="stitle">{cleanScreenText(s.title) || s.title}</div>
                <div className="row" style={{ marginTop: 4, gap: 6, flexWrap: 'wrap' }}>
                  <span className="pill">{s.mod}</span>
                  {s.table && <span className="pill ok">{s.table}</span>}
                  {s.cols && <span className="muted" style={{ fontSize: 11 }}>{s.cols} cột</span>}
                </div>
                <div className="sfile">{s.file}</div>
                <div className="row" style={{ marginTop: 8 }}>
                  <button type="button" className="btn xs" onClick={() => nav(`/screen/${encodeURIComponent(s.file)}`)}>
                    Mở màn 1:1
                  </button>
                  <a className="btn xs ghost" href={`/screen/${encodeURIComponent(s.file)}`} target="_blank" rel="noreferrer">
                    Tab mới
                  </a>
                </div>
              </div>
            ))}
          </div>
          {filteredParity650.length === 0 && <div className="muted center" style={{ padding: 20 }}>Không tìm thấy màn hình đối chiếu phù hợp.</div>}
          <Pager
            page={parityPage}
            pageSize={parityPageSize}
            total={filteredParity650.length}
            pageSizeOptions={[15, 25, 50]}
            onPageSize={(sz) => { setParityPageSize(sz); setParityPage(1) }}
            onPage={setParityPage}
          />
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={MST_SCREENS} title="Danh mục màn hình Master Data" />}

      {masterDetail && (
        <Modal
          title={masterDetail.title}
          onClose={() => setMasterDetail(null)}
          footer={
            <>
              {masterDetail.kind === 'dealer' && (
                <div className="row" style={{ marginRight: 'auto' }}>
                  <button
                    type="button"
                    className="btn sm ghost"
                    onClick={() => {
                      const d = masterDetail.data
                      setDlForm({
                        dealerCode: d.dealerCode, dealerName: d.dealerName || '', provinceCode: d.provinceCode || 'HN',
                        buCode: d.buCode || 'HTC', buPattern: d.buPattern || 'HTC', dealerType: d.dealerType || '3S',
                        address: d.address || '', phone: d.phone || '', email: d.email || '', taxCode: d.taxCode || '',
                        status: d.status || '1', flagActive: d.flagActive || '1'
                      })
                      setMasterDetail(null)
                    }}
                  >
                    Nạp lên form để sửa
                  </button>
                  <button type="button" className="btn sm danger" onClick={() => delDealer(masterDetail.data.dealerCode)}>Xóa đại lý</button>
                </div>
              )}
              <button type="button" className="btn sm" onClick={() => setMasterDetail(null)}>Đóng</button>
            </>
          }
        >
          <div className="dl">
            {masterDetail.kind === 'dealer' && (
              <>
                <div className="dl-item"><span className="k">Mã đại lý</span><span className="v mono">{masterDetail.data.dealerCode}</span></div>
                <div className="dl-item"><span className="k">Tên đại lý</span><span className="v">{masterDetail.data.dealerName}</span></div>
                <div className="dl-item"><span className="k">Tỉnh / Thành</span><span className="v">{masterDetail.data.provinceCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đơn vị (BU)</span><span className="v">{masterDetail.data.buCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Điện thoại</span><span className="v">{masterDetail.data.phone || masterDetail.data.dealerPhoneNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Email</span><span className="v">{masterDetail.data.email || '—'}</span></div>
                <div className="dl-item"><span className="k">Mã số thuế</span><span className="v">{masterDetail.data.taxCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Địa chỉ</span><span className="v">{masterDetail.data.address || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.status || masterDetail.data.flagActive} /></span></div>
              </>
            )}
            {masterDetail.kind === 'area' && (
              <>
                <div className="dl-item"><span className="k">Mã khu vực</span><span className="v mono">{masterDetail.data.areaCode}</span></div>
                <div className="dl-item"><span className="k">Tên khu vực</span><span className="v">{masterDetail.data.areaName}</span></div>
                <div className="dl-item"><span className="k">Khu vực cha</span><span className="v">{masterDetail.data.areaRootCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Cấp</span><span className="v">{masterDetail.data.level ?? '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.status} /></span></div>
              </>
            )}
            {masterDetail.kind === 'storage' && (
              <>
                <div className="dl-item"><span className="k">Mã kho</span><span className="v mono">{masterDetail.data.storageCode}</span></div>
                <div className="dl-item"><span className="k">Tên kho</span><span className="v">{masterDetail.data.storageName}</span></div>
                <div className="dl-item"><span className="k">Loại kho</span><span className="v">{masterDetail.data.storageType || '—'}</span></div>
                <div className="dl-item"><span className="k">Tỉnh</span><span className="v">{masterDetail.data.provinceCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Địa chỉ</span><span className="v">{masterDetail.data.storageAddress || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.flagActive} /></span></div>
              </>
            )}
            {masterDetail.kind === 'bank' && (
              <>
                <div className="dl-item"><span className="k">Mã ngân hàng</span><span className="v mono">{masterDetail.data.bankCode}</span></div>
                <div className="dl-item"><span className="k">Tên ngân hàng</span><span className="v">{masterDetail.data.bankName}</span></div>
                <div className="dl-item"><span className="k">Ngân hàng cha</span><span className="v">{masterDetail.data.bankCodeParent || '—'}</span></div>
                <div className="dl-item"><span className="k">BU</span><span className="v">{masterDetail.data.bankBUCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.flagActive} /></span></div>
              </>
            )}
            {masterDetail.kind === 'model' && (() => {
              const mMedia = getHtcModelMedia(masterDetail.data.modelCode)
              const primaryImg = splitMediaList(mMedia.imageUrl)[0] || buildHtcModelSvgDataUrl(masterDetail.data.modelCode, masterDetail.data.modelName)
              const mediaList = splitMediaList(mMedia.mediaUrls)
              return (
                <>
                  <div className="dl-item" style={{ gridColumn: '1 / -1' }}>
                    <div style={{ display: 'flex', gap: 12, alignItems: 'center', marginBottom: 8 }}>
                      <img
                        src={primaryImg}
                        alt={masterDetail.data.modelName || masterDetail.data.modelCode}
                        style={{ width: 96, height: 58, objectFit: 'cover', borderRadius: 8, border: '1px solid var(--border)', background: '#002c5f', flexShrink: 0 }}
                        onError={e => {
                          const fb = buildHtcModelSvgDataUrl(masterDetail.data.modelCode, masterDetail.data.modelName)
                          if (e.currentTarget.src !== fb) e.currentTarget.src = fb
                        }}
                      />
                      <div style={{ flex: 1, minWidth: 0 }}>
                        <div style={{ fontWeight: 700 }}>{masterDetail.data.modelName}</div>
                        <div className="muted mono" style={{ fontSize: 12 }}>{masterDetail.data.modelCode}</div>
                      </div>
                    </div>
                    <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center', marginBottom: 6 }}>
                      <input
                        style={{ flex: 1, minWidth: 190 }}
                        value={mMedia.imageUrl}
                        onChange={e => {
                          saveHtcModelMedia(masterDetail.data.modelCode, { ...mMedia, imageUrl: e.target.value })
                          setMediaTick(t => t + 1)
                        }}
                        placeholder="URL ảnh Model xe (https://, data:image/...)"
                      />
                      <label className="btn ghost xs" style={{ margin: 0, cursor: 'pointer' }}>
                        + Chọn ảnh
                        <input
                          type="file"
                          accept="image/*"
                          style={{ display: 'none' }}
                          onChange={ev => {
                            const file = ev.target.files?.[0]; ev.target.value = ''; if (!file) return
                            const rd = new FileReader()
                            rd.onload = () => {
                              saveHtcModelMedia(masterDetail.data.modelCode, { ...mMedia, imageUrl: String(rd.result || '') })
                              setMediaTick(t => t + 1)
                            }
                            rd.readAsDataURL(file)
                          }}
                        />
                      </label>
                    </div>
                    <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
                      <input
                        style={{ flex: 1, minWidth: 190 }}
                        value={mMedia.mediaUrls}
                        onChange={e => {
                          saveHtcModelMedia(masterDetail.data.modelCode, { ...mMedia, mediaUrls: e.target.value })
                          setMediaTick(t => t + 1)
                        }}
                        placeholder="URL Video MP4/WebM hoặc Brochure PDF (ngăn cách ; hoặc xuống dòng)"
                      />
                      <label className="btn ghost xs" style={{ margin: 0, cursor: 'pointer' }}>
                        + Chọn Video / PDF
                        <input
                          type="file"
                          accept="video/mp4,video/webm,.pdf,application/pdf,image/*"
                          style={{ display: 'none' }}
                          onChange={ev => {
                            const file = ev.target.files?.[0]; ev.target.value = ''; if (!file) return
                            const rd = new FileReader()
                            rd.onload = () => {
                              const v = String(rd.result || '')
                              saveHtcModelMedia(masterDetail.data.modelCode, { ...mMedia, mediaUrls: mMedia.mediaUrls ? `${mMedia.mediaUrls}\n${v}` : v })
                              setMediaTick(t => t + 1)
                            }
                            rd.readAsDataURL(file)
                          }}
                        />
                      </label>
                    </div>
                    {mediaList.length > 0 && (
                      <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 8 }}>
                        {mediaList.map((src, i) =>
                          isVideoMediaSrc(src) ? (
                            <video key={i} src={src} controls preload="metadata" style={{ width: '100%', maxHeight: 200, borderRadius: 8, background: '#0f172a' }} />
                          ) : isPdfMediaSrc(src) ? (
                            <a key={i} href={src} target="_blank" rel="noreferrer" className="btn ghost xs">Tài liệu PDF #{i + 1} ↗</a>
                          ) : (
                            <img key={i} src={src} alt={`Ảnh Model ${i + 1}`} style={{ width: 96, height: 64, objectFit: 'cover', borderRadius: 8, border: '1px solid var(--border)' }} />
                          )
                        )}
                      </div>
                    )}
                  </div>
                  <div className="dl-item"><span className="k">Mã Model</span><span className="v mono">{masterDetail.data.modelCode}</span></div>
                  <div className="dl-item"><span className="k">Tên Model</span><span className="v">{masterDetail.data.modelName}</span></div>
                  <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.flagActive} /></span></div>
                </>
              )
            })()}
            {masterDetail.kind === 'spec' && (
              <>
                <div className="dl-item"><span className="k">Mã Spec</span><span className="v mono">{masterDetail.data.specCode}</span></div>
                <div className="dl-item"><span className="k">Model</span><span className="v">{masterDetail.data.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Mô tả</span><span className="v">{masterDetail.data.specDesc || '—'}</span></div>
                <div className="dl-item"><span className="k">Lắp ráp</span><span className="v">{masterDetail.data.assemblyStatus || '—'}</span></div>
              </>
            )}
            {masterDetail.kind === 'color' && (
              <>
                <div className="dl-item"><span className="k">Mã màu</span><span className="v mono">{masterDetail.data.colorCode}</span></div>
                <div className="dl-item"><span className="k">Model</span><span className="v">{masterDetail.data.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Tên màu (VN)</span><span className="v">{masterDetail.data.colorNameVn || masterDetail.data.colorExtNameVN || '—'}</span></div>
                <div className="dl-item"><span className="k">Tên màu (EN)</span><span className="v">{masterDetail.data.colorNameEn || masterDetail.data.colorExtNameEN || '—'}</span></div>
              </>
            )}
            {masterDetail.kind === 'cat' && (
              <>
                <div className="dl-item"><span className="k">Mã mục</span><span className="v mono">{masterDetail.data.code}</span></div>
                <div className="dl-item"><span className="k">Tên hiển thị</span><span className="v">{masterDetail.data.name}</span></div>
                <div className="dl-item"><span className="k">Mã cha</span><span className="v">{masterDetail.data.parentCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.status} /></span></div>
              </>
            )}
          </div>
        </Modal>
      )}
    </div>
  )
}
