import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { exportTablePdf, exportTableXlsx, rawApiFetch } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, Pager, StatusBadge, getPropCI } from './UiKit'

let parityMetaCache = null
let parityMetaPromise = null

async function loadParityMetaMap() {
  if (parityMetaCache) return parityMetaCache
  if (!parityMetaPromise) {
    parityMetaPromise = fetch('/parity/parity-meta.json', { credentials: 'same-origin' })
      .then(r => (r.ok ? r.json() : []))
      .then(arr => {
        const map = new Map()
        for (const item of Array.isArray(arr) ? arr : []) {
          if (item?.screenCode) map.set(String(item.screenCode).toLowerCase(), item)
          if (item?.exactStem) map.set(String(item.exactStem).toLowerCase(), item)
        }
        parityMetaCache = map
        return map
      })
      .catch(() => new Map())
  }
  return parityMetaPromise
}

function guessFieldType(col) {
  const c = String(col || '').toLowerCase()
  if (c === 'flagactive' || c.startsWith('flag')) return 'flag'
  if (/(qty|quantity|amount|price|cost|fee|rate|total|km|hour|percent|year|day|number|count|rank)/i.test(c)) return 'number'
  if (/(date|dtime|datetime)$/i.test(c)) return 'date'
  return 'text'
}

function formatParityValue(col, val) {
  if (val === null || val === undefined || val === '') {
    return <span className="muted">—</span>
  }
  const c = String(col || '').toLowerCase()
  const s = String(val)
  if (c === 'flagactive' || c.startsWith('flag')) {
    return <StatusBadge value={s === '1' || s === 'true' ? '1' : '0'} />
  }
  if (c.includes('status')) {
    return <StatusBadge value={s} />
  }
  if (typeof val === 'number' || (/^\d+(\.\d+)?$/.test(s) && /(amount|price|cost|total|fee)/i.test(c))) {
    const n = Number(val)
    if (!Number.isNaN(n)) return <span className="mono">{n.toLocaleString('vi-VN')}</span>
  }
  if (c.endsWith('code') || c.endsWith('no') || c === 'vin' || c.endsWith('id')) {
    return <span className="mono">{s}</span>
  }
  return s
}

/**
 * Trình kết xuất 100% React SPA cho toàn bộ 649 màn hình Parity 1:1 (thay thế hoàn toàn parity/*.html).
 * Đọc metadata từ /parity/parity-meta.json và thao tác CRUD trực tiếp qua /api/parity/{screenCode}.
 */
export default function ParityScreenRenderer({ fileName }) {
  const nav = useNavigate()
  const screenCode = useMemo(
    () => String(fileName || '').replace(/^parity\//i, '').replace(/\.html$/i, '').toLowerCase(),
    [fileName]
  )
  const catalogMeta = useMemo(
    () => SCREENS_CATALOG.find(s => s.file.toLowerCase() === String(fileName || '').toLowerCase()),
    [fileName]
  )

  const [meta, setMeta] = useState(null)
  const [columns, setColumns] = useState(['Code', 'Name', 'Status', 'CreatedDate', 'FlagActive', 'Remark'])
  const [items, setItems] = useState([])
  const [total, setTotal] = useState(0)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [q, setQ] = useState('')
  const [searchInput, setSearchInput] = useState('')
  const [loading, setLoading] = useState(true)
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')
  const [formModal, setFormModal] = useState(null) // { mode: 'create'|'edit', id?: number, values: {} }
  const [saving, setSaving] = useState(false)
  const [delTarget, setDelTarget] = useState(null)

  useEffect(() => {
    let alive = true
    setPage(1)
    setQ('')
    setSearchInput('')
    setMsg(null)
    loadParityMetaMap().then(map => {
      if (!alive) return
      const found = map.get(screenCode) || null
      setMeta(found)
      if (Array.isArray(found?.columns) && found.columns.length > 0) {
        setColumns(found.columns)
      }
    })
    return () => { alive = false }
  }, [screenCode])

  const loadData = useCallback(async (targetPage = page, targetSize = pageSize, targetQ = q) => {
    if (!screenCode) return
    setLoading(true)
    try {
      const sp = new URLSearchParams({
        q: targetQ,
        page: String(targetPage),
        pageSize: String(targetSize),
      })
      const d = await rawApiFetch(`/api/parity/${encodeURIComponent(screenCode)}?${sp.toString()}`)
      if (Array.isArray(d?.columns) && d.columns.length > 0) {
        setColumns(d.columns)
      }
      setItems(Array.isArray(d?.items) ? d.items : [])
      setTotal(d?.total ?? 0)
      setPage(d?.page ?? targetPage)
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không thể tải dữ liệu màn hình.' })
    } finally {
      setLoading(false)
    }
  }, [screenCode, page, pageSize, q])

  useEffect(() => {
    loadData(page, pageSize, q)
  }, [screenCode, page, pageSize, q, loadData])

  const title = cleanScreenText(meta?.title || catalogMeta?.title || screenCode) || 'Màn hình dữ liệu'
  const tableName = meta?.tableName || 'ParityRecord'
  const moduleLabel = meta?.moduleLabel || 'Nghiệp vụ'

  const openCreate = () => {
    const values = {}
    for (const c of columns) {
      values[c] = guessFieldType(c) === 'flag' ? '1' : ''
    }
    setFormModal({ mode: 'create', id: null, values })
  }

  const openEdit = (row) => {
    const values = {}
    for (const c of columns) {
      const v = getPropCI(row?.data, c)
      values[c] = v === null || v === undefined ? '' : String(v)
    }
    setFormModal({ mode: 'edit', id: row.id, values })
  }

  const submitForm = async (e) => {
    e.preventDefault()
    if (!formModal) return
    setSaving(true)
    setMsg(null)
    try {
      const isEdit = formModal.mode === 'edit' && formModal.id !== null
      const url = isEdit
        ? `/api/parity/${encodeURIComponent(screenCode)}/${formModal.id}`
        : `/api/parity/${encodeURIComponent(screenCode)}`
      const saved = await rawApiFetch(url, {
        method: isEdit ? 'PUT' : 'POST',
        body: { data: formModal.values },
      })
      setFormModal(null)
      setMsg({ ok: true, text: isEdit ? `Đã cập nhật bản ghi #${saved.id}` : `Đã thêm mới bản ghi #${saved.id}` })
      await loadData(page, pageSize, q)
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể lưu bản ghi.' })
    } finally {
      setSaving(false)
    }
  }

  const confirmDelete = async () => {
    if (!delTarget) return
    try {
      await rawApiFetch(`/api/parity/${encodeURIComponent(screenCode)}/${delTarget.id}`, { method: 'DELETE' })
      setMsg({ ok: true, text: `Đã xóa bản ghi #${delTarget.id}` })
      setDelTarget(null)
      await loadData(page, pageSize, q)
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể xóa bản ghi.' })
    }
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setMsg(null)
    try {
      let exportItems = items
      if (total > items.length) {
        const sp = new URLSearchParams({ q, page: '1', pageSize: '200' })
        const allRes = await rawApiFetch(`/api/parity/${encodeURIComponent(screenCode)}?${sp.toString()}`)
        if (Array.isArray(allRes?.items) && allRes.items.length > 0) {
          exportItems = allRes.items
        }
      }
      const exportCols = columns.slice(0, 50)
      const rows = exportItems.map(item =>
        exportCols.map(c => {
          const v = getPropCI(item?.data, c)
          return v === null || v === undefined ? '' : String(v)
        })
      )
      const payload = {
        title,
        subtitle: `Bảng dữ liệu: ${tableName} — Tổng ${total} bản ghi`,
        sheetName: screenCode,
        columns: exportCols,
        rows: rows.length > 0 ? rows : [exportCols.map(() => '—')],
        landscape: exportCols.length > 6,
      }
      if (kind === 'xlsx') await exportTableXlsx(payload)
      else await exportTablePdf(payload)
      setMsg({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'} cho "${title}".` })
    } catch (err) {
      setMsg({ ok: false, text: err.message || 'Không thể xuất tệp.' })
    } finally {
      setExportBusy('')
    }
  }

  return (
    <div>
      <div className="screen-bar">
        <div className="row" style={{ flexWrap: 'wrap' }}>
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <div>
            <b style={{ fontSize: 15, color: 'var(--brand)' }}>{title}</b>
            <div className="row" style={{ marginTop: 3, gap: 6 }}>
              <span className="badge primary">{moduleLabel}</span>
              <span className="pill">Bảng: {tableName}</span>
              <span className="pill">{columns.length} cột nghiệp vụ</span>
            </div>
          </div>
        </div>
        <div className="row">
          <button type="button" className="btn xs" onClick={openCreate}>+ Thêm mới</button>
          <button type="button" className="btn xs success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
            {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
          </button>
          <button type="button" className="btn xs ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
            {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'In / Tải PDF'}
          </button>
          <button type="button" className="btn xs gray" onClick={() => loadData(page, pageSize, q)}>Làm mới</button>
        </div>
      </div>

      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <div className="kpi-grid">
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Tổng bản ghi</span></div>
          <div className="kpi-val">{total.toLocaleString('vi-VN')}</div>
          <div className="kpi-sub"><span>Lưu trữ bền vững trong DB</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Đang hiển thị</span></div>
          <div className="kpi-val">{items.length}</div>
          <div className="kpi-sub"><span>Trang {page} / {Math.max(1, Math.ceil(total / pageSize))}</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Bảng dữ liệu</span></div>
          <div className="kpi-val" style={{ fontSize: 15 }}>{tableName}</div>
          <div className="kpi-sub"><span>{moduleLabel}</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Số cột chuẩn</span></div>
          <div className="kpi-val">{columns.length}</div>
          <div className="kpi-sub"><span>Đầy đủ trường nghiệp vụ</span></div>
        </div>
      </div>

      <div className="card">
        <div className="toolbar">
          <input
            style={{ width: 280 }}
            placeholder="Tìm kiếm trên mọi cột..."
            value={searchInput}
            onChange={e => setSearchInput(e.target.value)}
            onKeyDown={e => {
              if (e.key === 'Enter') {
                setPage(1)
                setQ(searchInput)
              }
            }}
          />
          <button type="button" className="btn sm" onClick={() => { setPage(1); setQ(searchInput) }}>Tìm kiếm</button>
          {q && (
            <button type="button" className="btn sm gray" onClick={() => { setSearchInput(''); setQ(''); setPage(1) }}>
              Xóa lọc
            </button>
          )}
        </div>

        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th style={{ width: 54 }}>ID</th>
                {columns.map(c => <th key={c}>{c}</th>)}
                <th style={{ width: 120, textAlign: 'right' }}>Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {loading && items.length === 0 && (
                <tr><td colSpan={columns.length + 2} className="muted center" style={{ padding: 24 }}>Đang tải dữ liệu...</td></tr>
              )}
              {!loading && items.length === 0 && (
                <tr><td colSpan={columns.length + 2} className="muted center" style={{ padding: 24 }}>Không có bản ghi nào phù hợp.</td></tr>
              )}
              {items.map(row => (
                <tr key={row.id} className="clickable" onClick={() => openEdit(row)}>
                  <td className="mono muted">#{row.id}</td>
                  {columns.map(c => (
                    <td key={c} title={String(getPropCI(row.data, c) ?? '')}>
                      {formatParityValue(c, getPropCI(row.data, c))}
                    </td>
                  ))}
                  <td style={{ textAlign: 'right', whiteSpace: 'nowrap' }} onClick={e => e.stopPropagation()}>
                    <button type="button" className="btn xs ghost" onClick={() => openEdit(row)}>Sửa</button>{' '}
                    <button type="button" className="btn xs danger" onClick={() => setDelTarget(row)}>Xóa</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <Pager
          page={page}
          pageSize={pageSize}
          total={total}
          pageSizeOptions={[15, 25, 50]}
          onPageSize={(next) => { setPageSize(next); setPage(1) }}
          onPage={setPage}
        />
      </div>

      {formModal && (
        <Modal
          title={formModal.mode === 'edit' ? `Cập nhật bản ghi #${formModal.id} — ${tableName}` : `Thêm mới bản ghi — ${tableName}`}
          size="wide"
          onClose={() => setFormModal(null)}
          footer={
            <>
              <button type="button" className="btn gray sm" onClick={() => setFormModal(null)}>Hủy</button>
              <button type="submit" form="parity-crud-form" className="btn sm" disabled={saving}>
                {saving ? 'Đang lưu...' : 'Lưu bản ghi'}
              </button>
            </>
          }
        >
          <form id="parity-crud-form" onSubmit={submitForm}>
            <div className="form-grid">
              {columns.map(c => {
                const typ = guessFieldType(c)
                const val = formModal.values[c] ?? ''
                if (typ === 'flag') {
                  return (
                    <div key={c}>
                      <label>{c}</label>
                      <select
                        value={String(val)}
                        onChange={e => setFormModal(prev => ({ ...prev, values: { ...prev.values, [c]: e.target.value } }))}
                      >
                        <option value="1">1 — Hiệu lực</option>
                        <option value="0">0 — Ngưng</option>
                      </select>
                    </div>
                  )
                }
                return (
                  <div key={c}>
                    <label>{c}</label>
                    <input
                      type={typ === 'number' ? 'number' : typ === 'date' ? 'date' : 'text'}
                      step={typ === 'number' ? 'any' : undefined}
                      value={val}
                      onChange={e => setFormModal(prev => ({ ...prev, values: { ...prev.values, [c]: e.target.value } }))}
                    />
                  </div>
                )
              })}
            </div>
          </form>
        </Modal>
      )}

      {delTarget && (
        <Modal
          title={`Xác nhận xóa bản ghi #${delTarget.id}`}
          onClose={() => setDelTarget(null)}
          footer={
            <>
              <button type="button" className="btn gray sm" onClick={() => setDelTarget(null)}>Hủy</button>
              <button type="button" className="btn danger sm" onClick={confirmDelete}>Xóa bản ghi</button>
            </>
          }
        >
          <p>Bạn có chắc chắn muốn xóa bản ghi <b className="mono">#{delTarget.id}</b> khỏi bảng <b>{tableName}</b>?</p>
        </Modal>
      )}
    </div>
  )
}
