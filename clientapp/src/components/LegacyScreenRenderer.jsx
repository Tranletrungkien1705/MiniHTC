import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, Navigate, useNavigate } from 'react-router-dom'
import { exportTablePdf, exportTableXlsx, fmtDate, isAuthenticated, rawApiFetch } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import legacyRedirects from '../data/legacyRedirects.json'
import legacyActionLabels from '../data/legacyActionLabels.json'
import { cleanScreenText, Flash, Modal, Pager, StatusBadge, getPropCI, useClientPager } from './UiKit'
import TranspReqCarRemover from './TranspReqCarRemover'
import GpsInSlipDevices from './GpsInSlipDevices'
import GpsOutSlipDevices from './GpsOutSlipDevices'
import { useVinaPageExport, useVinaPageExportContext } from '../vinacore-ui'

let schemasCache = null
let schemasPromise = null

async function loadLegacySchemas() {
  if (schemasCache) return schemasCache
  if (!schemasPromise) {
    schemasPromise = fetch('/legacy-schemas.json', { credentials: 'same-origin' })
      .then(r => (r.ok ? r.json() : {}))
      .then(obj => {
        schemasCache = obj && typeof obj === 'object' ? obj : {}
        return schemasCache
      })
      .catch(() => ({}))
  }
  return schemasPromise
}

function normalizeRowsFromPayload(data, preferParity = false) {
  if (!data) return []
  if (Array.isArray(data)) {
    return preferParity
      ? data.map(r => (r && r.data && typeof r.data === 'object' ? { ...r.data, _parityId: r.id } : r))
      : data
  }
  const arr = data.items || data.Items || data.data || data.Data || data.rows || data.cars || data.lines || data.list || data.details || data.result
  if (Array.isArray(arr)) {
    return preferParity
      ? arr.map(r => (r && r.data && typeof r.data === 'object' ? { ...r.data, _parityId: r.id } : r))
      : arr
  }
  if (typeof data === 'object') {
    const entries = Object.entries(data).filter(([, v]) => v === null || typeof v !== 'object')
    if (entries.length > 0) {
      return entries.map(([k, v]) => ({ Hạng_mục: k, Giá_trị: v ?? '—' }))
    }
  }
  return []
}

function formatCellValue(colLabel, key, val) {
  if (val === null || val === undefined || val === '') return <span className="muted">—</span>
  if (typeof val === 'object') return <span className="mono">{JSON.stringify(val)}</span>
  const k = String(key || colLabel || '').toLowerCase()
  const s = String(val)
  if (k.includes('flagactive') || k === 'tt' || k.includes('status') || k.includes('trạng thái')) {
    if (s.length <= 16) return <StatusBadge value={s} />
  }
  if (typeof val === 'number' || (/^-?\d+(\.\d+)?$/.test(s) && /(amount|price|cost|total|fee|money|tiền|giá|chi phí|sl|qty)/i.test(k))) {
    const num = Number(val)
    if (!Number.isNaN(num)) return <span className="mono">{num.toLocaleString('vi-VN')}</span>
  }
  if (/(date|time|ngày)/i.test(k) && /^\d{4}-\d{2}-\d{2}/.test(s)) {
    return fmtDate(s)
  }
  if (/(code|no|vin|id|mã|số )/i.test(k) && s.length <= 36) {
    return <span className="mono">{s}</span>
  }
  return s
}

function buildResolvedColumns(schema, rows) {
  const schemaCols = schema?.tables?.[0]?.columns || []
  const sample = rows[0] || null
  const rowKeys = sample ? Object.keys(sample).filter(k => k !== '_parityId' && k !== 'orgId' && k !== 'OrgId') : []

  if (schemaCols.length > 0 && rowKeys.length > 0) {
    // Check if at least one schemaCol resolves to a rowKey; if none resolve (e.g. generic vs live mismatch), merge intelligently
    const usedKeys = new Set()
    const resolved = schemaCols.map(c => {
      if (c.key === '__index__') return { label: c.label, key: '__index__', isNum: true }
      let matchedKey = ''
      if (c.key && getPropCI(sample, c.key) !== undefined) {
        matchedKey = Object.keys(sample).find(k => k.toLowerCase() === c.key.toLowerCase()) || c.key
      }
      if (!matchedKey && c.key) {
        // fuzzy match without underscores
        const normC = c.key.toLowerCase().replace(/[^a-z0-9]/g, '')
        matchedKey = rowKeys.find(rk => rk.toLowerCase().replace(/[^a-z0-9]/g, '') === normC) || ''
      }
      if (matchedKey) usedKeys.add(matchedKey)
      return { label: c.label, key: matchedKey || c.key, isNum: c.isNum }
    })

    const hasAnyMatch = resolved.some(c => c.key && c.key !== '__index__' && getPropCI(sample, c.key) !== undefined)
    if (hasAnyMatch) {
      // Fill unassigned columns positionally only if needed, otherwise return resolved
      const unused = rowKeys.filter(k => !usedKeys.has(k) && k !== 'id' && k !== 'Id')
      let uIdx = 0
      return resolved.map(c => {
        if (c.key && (c.key === '__index__' || getPropCI(sample, c.key) !== undefined)) return c
        if (uIdx < unused.length) {
          const fallbackK = unused[uIdx++]
          return { ...c, key: fallbackK }
        }
        return c
      })
    }
  }

  if (rowKeys.length > 0) {
    return rowKeys.slice(0, 14).map(k => ({
      label: k,
      key: k,
      isNum: typeof sample[k] === 'number',
    }))
  }

  if (schemaCols.length > 0) {
    return schemaCols
  }

  return [
    { label: 'Mã', key: 'code', isNum: false },
    { label: 'Tên / Mô tả', key: 'name', isNum: false },
    { label: 'Trạng thái', key: 'status', isNum: false },
  ]
}

function getActionLabel(kind) {
  return legacyActionLabels[kind] || 'Thực hiện'
}

// Hành động hủy, từ chối, xóa, bỏ duyệt: phải hỏi lại trước khi gọi.
function isDestructive(kind) {
  return /(^|-)(cancel|reject|delete|unapprove1?|undo)(-|$)/.test(kind)
}

// Địa chỉ kết thúc bằng "/" đã mất mã dòng khi chuyển từ HTML cũ: bấm chỉ có lỗi nên không hiện nút.
function hasRowTarget(url) {
  return Boolean(url) && !url.endsWith('/')
}

function resolveRowUrl(template, row, schema) {
  const values = []
  const url = template.replace(/\{(\w+)\}/g, (_, name) => {
    const v = name === 'id' ? resolveRowIdentifier(row, schema) : getPropCI(row, name)
    if (v === undefined || v === null || String(v).trim() === '') {
      throw new Error(`Dòng này thiếu giá trị "${name}" nên chưa thực hiện thao tác.`)
    }
    values.push(String(v))
    return encodeURIComponent(String(v))
  })
  return { url, values }
}

function describeRow(row, schema, values) {
  const text = values.join(' / ') || resolveRowIdentifier(row, schema)
  if (!/^\d+$/.test(text)) return text
  // Khóa số nội bộ không nói lên chứng từ nào: kèm số chứng từ đầu tiên của dòng.
  const docKey = Object.keys(row).find(k => /(no|code)$/i.test(k) && row[k])
  return docKey ? `${row[docKey]} (#${text})` : text
}

function resolveRowIdentifier(row, schema) {
  if (!row) return ''
  if (row._parityId !== undefined) return String(row._parityId)
  if (schema?.idField) {
    const v = getPropCI(row, schema.idField)
    if (v !== undefined && v !== null && v !== '') return String(v)
  }
  const candidates = ['id', 'Id', 'code', 'Code', 'soCode', 'doNo', 'roNo', 'rONo', 'RONo', 'guaranteeNo', 'paymentNo', 'htcInvoiceCode', 'dealerCode', 'vin', 'VIN', 'appNo', 'claimNo', 'dealNo', 'dealerContractNo']
  for (const k of candidates) {
    const v = getPropCI(row, k)
    if (v !== undefined && v !== null && v !== '') return String(v)
  }
  const firstKey = Object.keys(row).find(k => typeof row[k] === 'string' || typeof row[k] === 'number')
  return firstKey ? String(row[firstKey]) : ''
}

function toSpaHref(href) {
  const h = String(href || '').trim()
  if (!h || h === '/') return '/'
  if (/^https?:\/\//i.test(h)) return h
  const clean = h.replace(/^\//, '')
  if (clean.endsWith('.html')) return `/screen/${encodeURIComponent(clean)}`
  return h
}

function KanbanLegacyView({ schema, title }) {
  const nav = useNavigate()
  const [board, setBoard] = useState({ total: 0, columns: [] })
  const [loading, setLoading] = useState(true)
  const [err, setErr] = useState('')

  const loadBoard = useCallback(async () => {
    const ok = await isAuthenticated()
    if (!ok) { setLoading(false); return }
    setLoading(true); setErr('')
    try {
      const d = await rawApiFetch('/api/repairorders/board')
      setBoard({ total: d?.total ?? 0, columns: Array.isArray(d?.columns) ? d.columns : [] })
    } catch (e) {
      setErr(e.message || 'Không tải được bảng tiến độ xưởng.')
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    loadBoard()
    const onAuth = () => loadBoard()
    window.addEventListener('minihtc:auth-changed', onAuth)
    return () => window.removeEventListener('minihtc:auth-changed', onAuth)
  }, [loadBoard])

  const STAGE_NAMES = { HRO: 'Mới tạo', INGA: 'Đang sửa', RPRD: 'Sửa xong', CEND: 'Kiểm tra cuối', PAID: 'Đã TT', FNS: 'Đã giao xe' }

  const buildKanbanPayload = useCallback(() => {
    const rows = []
    for (const col of board.columns) {
      for (const r of (col.items || [])) {
        rows.push([STAGE_NAMES[col.status] || col.status, r.rONo || r.roNo || '', r.licensePlate || '', r.cusName || '—', fmtDate(r.planedDeliveryDate)])
      }
    }
    return {
      title,
      subtitle: `Tổng số ${board.total} lệnh sửa chữa trên bảng Kanban`,
      sheetName: 'TienDoXuong',
      columns: ['Trạng thái', 'Số RO', 'Biển số', 'Khách hàng', 'Dự kiến giao'],
      rows: rows.length > 0 ? rows : [['—', '—', '—', '—', '—']],
    }
  }, [board, title])

  useVinaPageExport({
    title,
    onExportExcel: () => exportTableXlsx(buildKanbanPayload()),
    onExportPdf: () => exportTablePdf(buildKanbanPayload()),
  }, [buildKanbanPayload, title])

  return (
    <div>
      <div className="screen-bar">
        <div className="row">
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
          <span className="pill ok">Tổng RO: {board.total}</span>
        </div>
        <div className="row">
          <button type="button" className="btn xs" onClick={loadBoard}>{loading ? 'Đang tải...' : 'Làm mới'}</button>
        </div>
      </div>
      {err && <Flash msg={{ ok: false, text: err }} onClose={() => setErr('')} />}
      <div className="kanban-board">
        {(board.columns || []).map(c => (
          <div key={c.status} className="kanban-col">
            <div className="kanban-col-head">
              <span>{STAGE_NAMES[c.status] || c.status}</span>
              <span className="pill">{c.count ?? (c.items || []).length}</span>
            </div>
            {(c.items || []).map((r, idx) => (
              <div key={(r.rONo || r.roNo || '') + idx} className="kanban-card">
                <div className="row" style={{ justifyContent: 'space-between' }}>
                  <b>{r.licensePlate || '—'}</b>
                  {r.cusWaiting && <span className="badge warning">Khách chờ</span>}
                </div>
                <div className="mono muted" style={{ fontSize: 11 }}>{r.rONo || r.roNo}</div>
                {r.cusName && <div style={{ marginTop: 2 }}>{r.cusName}</div>}
                {r.planedDeliveryDate && <div className="muted" style={{ fontSize: 11 }}>Giao: {fmtDate(r.planedDeliveryDate)}</div>}
              </div>
            ))}
            {(c.items || []).length === 0 && <div className="muted center" style={{ padding: 12 }}>—</div>}
          </div>
        ))}
      </div>
    </div>
  )
}

/**
 * Trình kết xuất 100% React SPA cho toàn bộ 952 màn hình legacy HTML trước đây.
 * Kết nối trực tiếp API backend thực tế khi có và tự động dự phòng qua /api/parity/{code}.
 */
export default function LegacyScreenRenderer({ fileName }) {
  const nav = useNavigate()
  const redirectTarget = legacyRedirects[fileName]
  const catalogMeta = useMemo(
    () => SCREENS_CATALOG.find(s => s.file.toLowerCase() === String(fileName || '').toLowerCase()),
    [fileName]
  )

  const [schema, setSchema] = useState(null)
  const [schemaReady, setSchemaReady] = useState(false)
  const [filterVals, setFilterVals] = useState({})
  const [searchQ, setSearchQ] = useState('')
  const [rows, setRows] = useState([])
  const [loading, setLoading] = useState(false)
  const [usingParity, setUsingParity] = useState(false)
  const [msg, setMsg] = useState(null)
  const [infoNotice, setInfoNotice] = useState('')
  const [detailRow, setDetailRow] = useState(null)
  const [createModal, setCreateModal] = useState(null)
  const [saving, setSaving] = useState(false)
  const [actionBusy, setActionBusy] = useState('')

  useEffect(() => {
    if (redirectTarget) return
    let alive = true
    setSchemaReady(false)
    setRows([])
    setMsg(null)
    setInfoNotice('')
    setUsingParity(false)
    setSearchQ('')
    setDetailRow(null)
    setCreateModal(null)
    loadLegacySchemas().then(all => {
      if (!alive) return
      const s = all?.[fileName] || {
        file: fileName,
        kind: 'crud',
        title: cleanScreenText(catalogMeta?.title || fileName) || fileName,
        parityCode: String(fileName || '').replace(/\.html$/i, '').toLowerCase(),
      }
      const initFilters = {}
      for (const f of (s.filters || [])) {
        initFilters[f.param || f.id] = f.defaultValue ?? ''
      }
      setFilterVals(initFilters)
      setSchema(s)
      setSchemaReady(true)
    })
    return () => { alive = false }
  }, [fileName, redirectTarget, catalogMeta?.title])

  const loadParityFallback = useCallback(async (sObj) => {
    const code = sObj?.parityCode || String(fileName || '').replace(/\.html$/i, '').toLowerCase()
    const d = await rawApiFetch(`/api/parity/${encodeURIComponent(code)}?page=1&pageSize=100`)
    setUsingParity(true)
    setRows(normalizeRowsFromPayload(d, true))
  }, [fileName])

  const loadData = useCallback(async (activeSchema = schema, activeFilters = filterVals) => {
    if (!activeSchema) return
    if (['redirect', 'info', 'menu', 'kanban'].includes(activeSchema.kind)) return

    setLoading(true)
    setInfoNotice('')
    try {
      if (!activeSchema.listEndpoint) {
        if (activeSchema.kind === 'auth_form') {
          setLoading(false)
          return
        }
        await loadParityFallback(activeSchema)
        return
      }

      const authed = await isAuthenticated()
      if (!authed) {
        setInfoNotice('Vui lòng đăng nhập tài khoản hệ thống để nạp dữ liệu trực tuyến từ cơ sở dữ liệu.')
        setLoading(false)
        return
      }

      const sp = new URLSearchParams()
      for (const f of (activeSchema.filters || [])) {
        const key = f.param || f.id
        const val = activeFilters[key]
        if (val !== undefined && val !== null && String(val).trim() !== '') {
          sp.set(key, String(val).trim())
        }
      }
      const qsStr = sp.toString()
      const url = activeSchema.listEndpoint + (qsStr ? (activeSchema.listEndpoint.includes('?') ? '&' : '?') + qsStr : '')

      try {
        const d = await rawApiFetch(url)
        const list = normalizeRowsFromPayload(d, false)
        setUsingParity(false)
        setRows(list)
      } catch (err) {
        if (err?.status === 400) {
          setRows([])
          setInfoNotice(err.message || 'Nhập đầy đủ điều kiện tra cứu và nhấn Tìm kiếm.')
        } else if (err?.status === 404 || err?.status === 405) {
          await loadParityFallback(activeSchema)
        } else {
          setMsg({ ok: false, text: err.message || 'Không tải được dữ liệu.' })
        }
      }
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Lỗi tải dữ liệu màn hình.' })
    } finally {
      setLoading(false)
    }
  }, [schema, filterVals, loadParityFallback])

  useEffect(() => {
    if (!schemaReady || !schema) return
    loadData(schema, filterVals)
    const onAuth = () => loadData(schema, filterVals)
    window.addEventListener('minihtc:auth-changed', onAuth)
    return () => window.removeEventListener('minihtc:auth-changed', onAuth)
  }, [schemaReady, schema])

  const columns = useMemo(() => buildResolvedColumns(schema, rows), [schema, rows])

  const filteredRows = useMemo(() => {
    const kw = searchQ.trim().toLowerCase()
    if (!kw) return rows
    return rows.filter(r =>
      Object.values(r || {}).some(v => v !== null && v !== undefined && String(v).toLowerCase().includes(kw))
    )
  }, [rows, searchQ])

  const pager = useClientPager(filteredRows, 15)
  const { setExportConfig } = useVinaPageExportContext()
  const title = cleanScreenText(schema?.title || catalogMeta?.title || fileName) || 'Màn hình nghiệp vụ'

  const buildLegacyExportPayload = useCallback(() => {
    if (schema?.kind === 'info' || schema?.kind === 'menu') {
      const links = schema.links || []
      return {
        title,
        subtitle: `Tổng số ${links.length} chức năng liên kết`,
        sheetName: (schema.parityCode || 'ScreenLinks').slice(0, 30),
        columns: ['STT', 'Tên chức năng', 'Đường dẫn'],
        rows: links.length > 0
          ? links.map((lk, idx) => [String(idx + 1), cleanScreenText(lk.label) || lk.href || '—', toSpaHref(lk.href)])
          : [['—', title, '—']],
      }
    }
    if (schema?.kind === 'auth_form') {
      const fieldsDef = schema.fields || []
      return {
        title,
        subtitle: 'Biểu mẫu nhập liệu hệ thống',
        sheetName: (schema.parityCode || 'BieuMau').slice(0, 30),
        columns: ['Trường thông tin', 'Giá trị'],
        rows: fieldsDef.length > 0
          ? fieldsDef.map(f => {
              const k = f.field || f.id
              const val = f.type === 'password' ? '••••••' : (filterVals[k] ?? '—')
              return [f.label || k, String(val || '—')]
            })
          : [['Màn hình', title]],
      }
    }
    const exportCols = columns.filter(c => c.key !== '__index__')
    const colHeaders = exportCols.length > 0 ? exportCols.map(c => c.label) : ['Hạng mục', 'Giá trị']
    const exportRows = filteredRows.map(r =>
      exportCols.length > 0
        ? exportCols.map(c => {
            const v = getPropCI(r, c.key)
            return v === null || v === undefined ? '' : String(v)
          })
        : [resolveRowIdentifier(r, schema) || '—', JSON.stringify(r)]
    )
    return {
      title,
      subtitle: `Tổng số ${filteredRows.length} bản ghi`,
      sheetName: (schema?.parityCode || 'Screen').slice(0, 30),
      columns: colHeaders,
      rows: exportRows.length > 0 ? exportRows : [colHeaders.map(() => '—')],
      landscape: colHeaders.length > 6,
    }
  }, [schema, title, columns, filteredRows, filterVals])

  useEffect(() => {
    if (redirectTarget || !schemaReady || !schema || schema.kind === 'kanban') {
      return undefined
    }
    setExportConfig({
      title,
      onExportExcel: () => exportTableXlsx(buildLegacyExportPayload()),
      onExportPdf: () => exportTablePdf(buildLegacyExportPayload()),
    })
    return () => setExportConfig(null)
  }, [redirectTarget, schemaReady, schema, title, buildLegacyExportPayload, setExportConfig])

  if (redirectTarget) {
    return <Navigate to={`/screen/${encodeURIComponent(redirectTarget)}`} replace />
  }

  if (!schemaReady || !schema) {
    return (
      <div className="card">
        <div className="muted center" style={{ padding: 28 }}>Đang nạp cấu hình màn hình {fileName}...</div>
      </div>
    )
  }

  if (schema.kind === 'kanban') {
    return (
      <>
        {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}
        <KanbanLegacyView schema={schema} title={title} />
      </>
    )
  }

  if (schema.kind === 'info') {
    return (
      <div>
        <div className="screen-bar">
          <div className="row">
            <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
            <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
          </div>
        </div>
        <div className="card">
          <h3 className="card-title" style={{ marginBottom: 8 }}>{title}</h3>
          <p className="muted">Chức năng này đã được tổ chức thành các màn hình nghiệp vụ trực tiếp trong hệ thống:</p>
          <div className="row" style={{ marginTop: 10, flexWrap: 'wrap' }}>
            {(schema.links || []).map((lk, idx) => (
              <Link key={idx} className="btn sm ghost" to={toSpaHref(lk.href)}>
                {lk.label || lk.href}
              </Link>
            ))}
          </div>
        </div>
      </div>
    )
  }

  if (schema.kind === 'menu') {
    return (
      <div>
        <div className="screen-bar">
          <div className="row">
            <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
            <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
          </div>
        </div>
        <div className="screen-grid">
          {(schema.links || []).map((lk, idx) => {
            const href = toSpaHref(lk.href)
            const isExt = /^https?:\/\//i.test(href)
            return (
              <div key={idx} className="screen-card">
                <div className="stitle">{cleanScreenText(lk.label) || lk.href}</div>
                <div className="row" style={{ marginTop: 6 }}>
                  {isExt ? (
                    <a className="btn xs ghost" href={href} target="_blank" rel="noreferrer">Mở liên kết</a>
                  ) : (
                    <button type="button" className="btn xs" onClick={() => nav(href)}>Mở chức năng</button>
                  )}
                </div>
              </div>
            )
          })}
        </div>
      </div>
    )
  }

  const openCreateModal = (editRow = null) => {
    const formFields = (schema.fields && schema.fields.length > 0 && !usingParity)
      ? schema.fields
      : columns.filter(c => c.key && c.key !== '__index__').map(c => ({
          id: c.key,
          field: c.key,
          label: c.label,
          type: /(date|ngày)/i.test(c.label) ? 'date' : c.isNum ? 'number' : 'text',
          defaultValue: '',
        }))

    const values = {}
    for (const f of formFields) {
      const k = f.field || f.id
      if (editRow) {
        const v = getPropCI(editRow, k)
        values[k] = v === null || v === undefined ? '' : String(v)
      } else {
        values[k] = f.defaultValue ?? (f.options?.[0]?.value ?? '')
      }
    }
    setCreateModal({
      mode: editRow ? 'edit' : 'create',
      id: editRow ? resolveRowIdentifier(editRow, schema) : null,
      fields: formFields,
      values,
    })
  }

  const submitCreateOrAuth = async (e, overrideVals = null, overrideFields = null) => {
    if (e) e.preventDefault()
    const vals = overrideVals || createModal?.values || {}
    const fieldsDef = overrideFields || createModal?.fields || []
    setSaving(true)
    setMsg(null)
    try {
      const body = {}
      for (const f of fieldsDef) {
        const k = f.field || f.id
        const raw = vals[k]
        body[k] = f.type === 'number' && raw !== '' ? Number(raw) : raw
      }

      if (usingParity || !schema.createEndpoint) {
        const code = schema.parityCode || String(fileName || '').replace(/\.html$/i, '').toLowerCase()
        const isEdit = createModal?.mode === 'edit' && createModal?.id
        const url = isEdit
          ? `/api/parity/${encodeURIComponent(code)}/${encodeURIComponent(createModal.id)}`
          : `/api/parity/${encodeURIComponent(code)}`
        await rawApiFetch(url, { method: isEdit ? 'PUT' : 'POST', body: { data: body } })
      } else if (createModal?.mode === 'edit' && schema.updateEndpoint) {
        const url = schema.updateEndpoint.url.replace('{id}', encodeURIComponent(createModal.id || ''))
        await rawApiFetch(url, { method: schema.updateEndpoint.method || 'PUT', body })
      } else {
        await rawApiFetch(schema.createEndpoint.url, { method: schema.createEndpoint.method || 'POST', body })
      }

      setMsg({ ok: true, text: 'Đã lưu dữ liệu thành công.' })
      setCreateModal(null)
      await loadData(schema, filterVals)
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể lưu dữ liệu.' })
    } finally {
      setSaving(false)
    }
  }

  const runRowAction = async (row, act) => {
    setMsg(null)
    try {
      const parityDelete = usingParity && act.kind === 'delete'
      const { url, values } = resolveRowUrl(
        parityDelete ? `/api/parity/${encodeURIComponent(schema.parityCode)}/{id}` : act.url, row, schema)
      const doc = describeRow(row, schema, values)
      if (isDestructive(act.kind) && !window.confirm(`Bạn chắc chắn muốn "${getActionLabel(act.kind)}" chứng từ ${doc}?`)) return
      setActionBusy(`${act.kind}:${doc}`)
      const method = parityDelete ? 'DELETE' : act.method || 'POST'
      await rawApiFetch(url, { method, body: method === 'DELETE' ? undefined : {} })
      setMsg({ ok: true, text: `Đã thực hiện "${getActionLabel(act.kind)}" cho ${doc}.` })
      setDetailRow(null)
      await loadData(schema, filterVals)
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể thực hiện thao tác.' })
    } finally {
      setActionBusy('')
    }
  }

  if (schema.kind === 'auth_form') {
    const fieldsDef = schema.fields || []
    return (
      <div>
        <div className="screen-bar">
          <div className="row">
            <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
            <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
          </div>
        </div>
        {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}
        <form
          className="card"
          style={{ maxWidth: 640 }}
          onSubmit={e => submitCreateOrAuth(e, filterVals, fieldsDef)}
        >
          <h3 className="card-title" style={{ marginBottom: 10 }}>{title}</h3>
          {schema.subtitle && <p className="muted" style={{ marginBottom: 12 }}>{schema.subtitle}</p>}
          <div className="form-grid">
            {fieldsDef.map(f => {
              const k = f.field || f.id
              return (
                <div key={k}>
                  <label>{f.label}</label>
                  <input
                    type={f.type === 'password' ? 'password' : 'text'}
                    placeholder={f.placeholder || ''}
                    value={filterVals[k] ?? ''}
                    onChange={e => setFilterVals(p => ({ ...p, [k]: e.target.value }))}
                  />
                </div>
              )
            })}
          </div>
          <button type="submit" className="btn sm" disabled={saving}>
            {saving ? 'Đang xử lý...' : 'Xác nhận thực hiện'}
          </button>
        </form>
      </div>
    )
  }

  return (
    <div>
      <div className="screen-bar">
        <div className="row" style={{ flexWrap: 'wrap' }}>
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <div>
            <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
            {schema.subtitle && <div className="muted" style={{ fontSize: 11.8 }}>{schema.subtitle}</div>}
          </div>
        </div>
        <div className="row">
          {(schema.createEndpoint || usingParity || schema.kind === 'crud') && (
            <button type="button" className="btn xs" onClick={() => openCreateModal(null)}>+ Thêm mới</button>
          )}
          <button type="button" className="btn xs gray" onClick={() => loadData(schema, filterVals)}>
            {loading ? 'Đang tải...' : 'Làm mới'}
          </button>
        </div>
      </div>

      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}
      {infoNotice && (
        <div className="guard-box">
          <span>{infoNotice}</span>
        </div>
      )}

      {schema.tabs && schema.tabs.length > 0 && (
        <div className="row" style={{ marginBottom: 10 }}>
          {schema.tabs.map((t, i) => <span key={i} className="pill">{t}</span>)}
        </div>
      )}

      {(schema.filters && schema.filters.length > 0) && (
        <div className="filter-bar">
          {schema.filters.map((f, idx) => {
            const key = f.param || f.id || `flt_${idx}`
            if (f.type === 'select' && Array.isArray(f.options)) {
              return (
                <div key={key} className="f-item">
                  <label>{f.label}</label>
                  <select value={filterVals[key] ?? ''} onChange={e => setFilterVals(p => ({ ...p, [key]: e.target.value }))}>
                    {f.options.map((opt, oi) => (
                      <option key={oi} value={opt.value}>{opt.label}</option>
                    ))}
                  </select>
                </div>
              )
            }
            if (f.type === 'checkbox') {
              return (
                <div key={key} className="f-item" style={{ flex: '0 0 auto', minWidth: 120 }}>
                  <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6, marginTop: 18 }}>
                    <input
                      type="checkbox"
                      checked={Boolean(filterVals[key])}
                      onChange={e => setFilterVals(p => ({ ...p, [key]: e.target.checked ? 'true' : '' }))}
                    />
                    {f.label}
                  </label>
                </div>
              )
            }
            return (
              <div key={key} className="f-item">
                <label>{f.label}</label>
                <input
                  type={f.type === 'date' ? 'date' : f.type === 'number' ? 'number' : 'text'}
                  placeholder={f.placeholder || ''}
                  value={filterVals[key] ?? ''}
                  onChange={e => setFilterVals(p => ({ ...p, [key]: e.target.value }))}
                  onKeyDown={e => e.key === 'Enter' && loadData(schema, filterVals)}
                />
              </div>
            )
          })}
          <button type="button" className="btn sm" onClick={() => loadData(schema, filterVals)}>Tìm kiếm</button>
        </div>
      )}

      <div className="card">
        <div className="toolbar">
          <input
            style={{ width: 280 }}
            placeholder="Lọc nhanh trên bảng kết quả..."
            value={searchQ}
            onChange={e => { setSearchQ(e.target.value); pager.setPage(1) }}
          />
          <span className="pill">Tổng: {filteredRows.length.toLocaleString('vi-VN')} dòng</span>
          {usingParity && <span className="pill">Lưu trữ đồng bộ Parity</span>}
        </div>

        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                {columns.map((c, idx) => (
                  <th key={idx} className={c.isNum ? 'right' : ''}>{c.label}</th>
                ))}
                <th style={{ width: 110, textAlign: 'right' }}>Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {loading && rows.length === 0 && (
                <tr><td colSpan={columns.length + 1} className="muted center" style={{ padding: 24 }}>Đang tải dữ liệu...</td></tr>
              )}
              {!loading && pager.slice.length === 0 && (
                <tr><td colSpan={columns.length + 1} className="muted center" style={{ padding: 24 }}>Chưa có dữ liệu hiển thị.</td></tr>
              )}
              {pager.slice.map((row, rIdx) => (
                <tr key={rIdx} className="clickable" onClick={() => setDetailRow(row)}>
                  {columns.map((c, cIdx) => {
                    if (c.key === '__index__') {
                      return <td key={cIdx} className="mono right">{(pager.page - 1) * pager.pageSize + rIdx + 1}</td>
                    }
                    const val = c.key ? getPropCI(row, c.key) : undefined
                    return (
                      <td key={cIdx} className={c.isNum ? 'right' : ''}>
                        {formatCellValue(c.label, c.key, val)}
                      </td>
                    )
                  })}
                  <td style={{ textAlign: 'right', whiteSpace: 'nowrap' }} onClick={e => e.stopPropagation()}>
                    <button type="button" className="btn xs ghost" onClick={() => setDetailRow(row)}>Chi tiết</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <Pager
          page={pager.page}
          pageSize={pager.pageSize}
          total={pager.total}
          pageSizeOptions={pager.pageSizeOptions}
          onPageSize={pager.setPageSize}
          onPage={pager.setPage}
        />
      </div>

      {detailRow && (
        <Modal
          title={`Chi tiết bản ghi — ${title}`}
          size="wide"
          onClose={() => setDetailRow(null)}
          footer={
            <>
              <div className="row" style={{ marginRight: 'auto', flexWrap: 'wrap' }}>
                {(usingParity || schema.updateEndpoint) && (
                  <button type="button" className="btn sm ghost" onClick={() => { const r = detailRow; setDetailRow(null); openCreateModal(r) }}>
                    Cập nhật
                  </button>
                )}
                {(schema.actions || []).filter(act => hasRowTarget(act.url)).map((act, idx) => (
                  <button
                    key={idx}
                    type="button"
                    className={`btn sm ${isDestructive(act.kind) ? 'danger' : act.kind === 'approve' || act.kind === 'settle' ? 'success' : 'ghost'}`}
                    disabled={Boolean(actionBusy)}
                    onClick={() => runRowAction(detailRow, act)}
                  >
                    {getActionLabel(act.kind)}
                  </button>
                ))}
                {(usingParity || hasRowTarget(schema.deleteEndpoint)) && (
                  <button
                    type="button"
                    className="btn sm danger"
                    disabled={Boolean(actionBusy)}
                    onClick={() => runRowAction(detailRow, { kind: 'delete', method: 'DELETE', url: schema.deleteEndpoint || '' })}
                  >
                    Xóa
                  </button>
                )}
              </div>
              <button type="button" className="btn sm" onClick={() => setDetailRow(null)}>Đóng</button>
            </>
          }
        >
          <div className="dl">
            {Object.entries(detailRow)
              .filter(([k]) => k !== '_parityId' && k !== 'orgId' && k !== 'OrgId')
              .slice(0, 32)
              .map(([k, v]) => (
                <div key={k} className="dl-item">
                  <span className="k">{k}</span>
                  <span className="v">{formatCellValue(k, k, v)}</span>
                </div>
              ))}
          </div>
          {schema.carRemoveEndpoint && !usingParity && (
            <TranspReqCarRemover
              url={schema.carRemoveEndpoint.replace('{id}', encodeURIComponent(resolveRowIdentifier(detailRow, schema)))}
              onRemoved={async text => { setMsg({ ok: true, text }); setDetailRow(null); await loadData(schema, filterVals) }}
            />
          )}
          {schema.gpsInSlipEndpoint && !usingParity && (
            <GpsInSlipDevices
              url={schema.gpsInSlipEndpoint.replace('{id}', encodeURIComponent(resolveRowIdentifier(detailRow, schema)))}
              onSaved={async text => { setMsg({ ok: true, text }); setDetailRow(null); await loadData(schema, filterVals) }}
            />
          )}
          {schema.gpsOutSlipEndpoint && !usingParity && (
            <GpsOutSlipDevices
              url={schema.gpsOutSlipEndpoint.replace('{id}', encodeURIComponent(resolveRowIdentifier(detailRow, schema)))}
              onSaved={async text => { setMsg({ ok: true, text }); setDetailRow(null); await loadData(schema, filterVals) }}
            />
          )}
        </Modal>
      )}

      {createModal && (
        <Modal
          title={createModal.mode === 'edit' ? `Cập nhật — ${title}` : `Thêm mới — ${title}`}
          size="wide"
          onClose={() => setCreateModal(null)}
          footer={
            <>
              <button type="button" className="btn gray sm" onClick={() => setCreateModal(null)}>Hủy</button>
              <button type="submit" form="legacy-crud-form" className="btn sm" disabled={saving}>
                {saving ? 'Đang lưu...' : 'Lưu thông tin'}
              </button>
            </>
          }
        >
          <form id="legacy-crud-form" onSubmit={e => submitCreateOrAuth(e)}>
            <div className="form-grid">
              {createModal.fields.map((f, idx) => {
                const k = f.field || f.id || `fld_${idx}`
                if (f.type === 'select' && Array.isArray(f.options)) {
                  return (
                    <div key={k}>
                      <label>{f.label}</label>
                      <select
                        value={createModal.values[k] ?? ''}
                        onChange={e => setCreateModal(p => ({ ...p, values: { ...p.values, [k]: e.target.value } }))}
                      >
                        {f.options.map((opt, oi) => <option key={oi} value={opt.value}>{opt.label}</option>)}
                      </select>
                    </div>
                  )
                }
                // input một dòng sẽ xóa mất ký tự xuống dòng của nội dung dài
                if (f.type === 'textarea') {
                  return (
                    <div key={k}>
                      <label>{f.label}</label>
                      <textarea
                        rows={4}
                        placeholder={f.placeholder || ''}
                        value={createModal.values[k] ?? ''}
                        onChange={e => setCreateModal(p => ({ ...p, values: { ...p.values, [k]: e.target.value } }))}
                      />
                    </div>
                  )
                }
                return (
                  <div key={k}>
                    <label>{f.label}</label>
                    <input
                      type={f.type === 'number' ? 'number' : f.type === 'date' ? 'date' : f.type === 'password' ? 'password' : 'text'}
                      placeholder={f.placeholder || ''}
                      value={createModal.values[k] ?? ''}
                      onChange={e => setCreateModal(p => ({ ...p, values: { ...p.values, [k]: e.target.value } }))}
                    />
                  </div>
                )
              })}
            </div>
          </form>
        </Modal>
      )}
    </div>
  )
}
