import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import {
  addDaysIso,
  api,
  exportTablePdf,
  exportTableXlsx,
  fmtDate,
  fmtMoney,
  getAuthUser,
  isAuthenticated,
  todayIso,
} from '../api'
import { Flash, PageHeader, PickerField, StatusBadge, TabBar } from '../components/UiKit'
import { Icon, StatusTimeline, WorkflowStepper } from '../components/EnterprisePrimitives'
import { VinaImageLightbox, VinaImageUploader, useVinaPageExport } from '../vinacore-ui'

const RO_FLOW = ['HRO', 'INGA', 'RPRD', 'CEND', 'PAID', 'FNS']
const RO_STEP_NAMES = {
  HRO: 'Đã có RO (HRO)',
  INGA: 'Vào xưởng (INGA)',
  RPRD: 'Sửa xong (RPRD)',
  CEND: 'Kiểm tra cuối (CEND)',
  PAID: 'Thanh toán (PAID)',
  FNS: 'Hoàn tất (FNS)',
}

function daysUntil(dateVal) {
  if (!dateVal) return null
  const d = new Date(dateVal)
  if (Number.isNaN(d.getTime())) return null
  const now = new Date()
  now.setHours(0, 0, 0, 0)
  d.setHours(0, 0, 0, 0)
  return Math.round((d.getTime() - now.getTime()) / 86400000)
}

function makeSpecimenSvg({ title, subtitle, code, lines = [], accent = '#00703c' }) {
  const esc = (s) => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
  const rowsSvg = lines.slice(0, 6).map((l, idx) => (
    `<g transform="translate(36, ${175 + idx * 44})">
      <rect x="0" y="0" width="728" height="34" rx="6" fill="${idx % 2 === 0 ? '#f8fafc' : '#ffffff'}" stroke="#e2e8f0"/>
      <text x="14" y="22" font-family="Segoe UI, Arial, sans-serif" font-size="13" fill="#64748b">${esc(l.k)}</text>
      <text x="712" y="22" text-anchor="end" font-family="Segoe UI, Arial, sans-serif" font-size="13.5" font-weight="700" fill="#0f172a">${esc(l.v)}</text>
    </g>`
  )).join('')
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="800" height="480" viewBox="0 0 800 480">
    <rect width="800" height="480" rx="16" fill="#ffffff" stroke="#cbd5e1" stroke-width="2"/>
    <rect width="800" height="92" rx="16" fill="${accent}"/>
    <rect y="76" width="800" height="16" fill="${accent}"/>
    <text x="36" y="42" font-family="Segoe UI, Arial, sans-serif" font-size="22" font-weight="800" fill="#ffffff">${esc(title)}</text>
    <text x="36" y="68" font-family="Segoe UI, Arial, sans-serif" font-size="13" fill="#e2e8f0">${esc(subtitle)}</text>
    <rect x="570" y="24" width="194" height="42" rx="8" fill="rgba(255,255,255,0.16)" stroke="rgba(255,255,255,0.35)"/>
    <text x="667" y="50" text-anchor="middle" font-family="Consolas, monospace" font-size="14" font-weight="700" fill="#ffffff">${esc(code)}</text>
    <text x="36" y="138" font-family="Segoe UI, Arial, sans-serif" font-size="14" font-weight="700" fill="#0f172a">Bản trích xuất chứng từ &amp; kiểm tra trực quan (MiniHTC ERP)</text>
    <line x1="36" y1="152" x2="764" y2="152" stroke="#e2e8f0" stroke-width="1.5"/>
    ${rowsSvg}
    <text x="36" y="456" font-family="Segoe UI, Arial, sans-serif" font-size="11.5" fill="#94a3b8">Chứng từ điện tử lưu trữ trên hệ thống MiniHTC Enterprise ERP · Nhấn để phóng to toàn màn hình</text>
  </svg>`
  return `data:image/svg+xml;charset=UTF-8,${encodeURIComponent(svg)}`
}

function DetailShell({ backTo, backLabel, title, subtitle, badges, actions, msg, onClearMsg, tabs, activeTab, onTabChange, children }) {
  return (
    <div className="htc-detail-page">
      <div className="card" style={{ marginBottom: 14, padding: '14px 18px' }}>
        <div className="row" style={{ justifyContent: 'space-between', alignItems: 'flex-start', gap: 12, flexWrap: 'wrap' }}>
          <div style={{ minWidth: 0, flex: '1 1 260px', maxWidth: '100%' }}>
            <div className="row" style={{ gap: 8, marginBottom: 6, flexWrap: 'wrap' }}>
              <Link to={backTo} className="btn xs ghost" style={{ textDecoration: 'none', maxWidth: '100%', whiteSpace: 'normal', textAlign: 'left' }}>
                ← {backLabel}
              </Link>
              {badges}
            </div>
            <h1 className="card-title" style={{ fontSize: 20, margin: '2px 0 4px', overflowWrap: 'anywhere' }}>{title}</h1>
            {subtitle && <div className="muted" style={{ fontSize: 13 }}>{subtitle}</div>}
          </div>
          <div className="row" style={{ gap: 8, flexWrap: 'wrap', flex: '0 1 auto', maxWidth: '100%' }}>
            {actions}
            <button type="button" className="btn ghost sm no-print" onClick={() => window.print()}>
              <Icon name="printer" size={14} /> In chứng từ
            </button>
          </div>
        </div>
      </div>

      {msg && <Flash msg={msg} onClose={onClearMsg} />}

      <TabBar active={activeTab} onChange={onTabChange} tabs={tabs} />

      <div>{children}</div>
    </div>
  )
}

function KpiStrip({ items }) {
  return (
    <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(200px, 1fr))', gap: 12, marginBottom: 14 }}>
      {items.map((it, i) => (
        <div key={i} className="card kpi" style={{ marginBottom: 0, padding: '12px 16px' }}>
          <div className="kpi-label muted" style={{ fontSize: 12, marginBottom: 4 }}>{it.label}</div>
          <div className={`kpi-val ${it.mono ? 'mono' : ''}`} style={{ fontSize: 18, fontWeight: 800, color: it.color || 'var(--text)' }}>
            {it.value}
          </div>
          {it.sub && <div className="muted" style={{ fontSize: 11.5, marginTop: 3 }}>{it.sub}</div>}
        </div>
      ))}
    </div>
  )
}

function AttachmentsGalleryTab({ storageKey, defaultDocs = [], ownerType = 'htc-doc', ownerId = '' }) {
  const [uploads, setUploads] = useState(() => {
    try {
      const raw = localStorage.getItem(`minihtc_att_${storageKey}`)
      const parsed = raw ? JSON.parse(raw) : []
      return Array.isArray(parsed) ? parsed : []
    } catch {
      return []
    }
  })
  const [draftPhoto, setDraftPhoto] = useState('')
  const [draftTitle, setDraftTitle] = useState('')
  const [lightbox, setLightbox] = useState(null)

  const persistUploads = (next) => {
    setUploads(next)
    try { localStorage.setItem(`minihtc_att_${storageKey}`, JSON.stringify(next.slice(0, 12))) } catch (err) { console.warn('[VinaCore]', err?.message || err); }
  }

  const allItems = useMemo(() => [...defaultDocs, ...uploads], [defaultDocs, uploads])

  const addUploaded = () => {
    if (!draftPhoto) return
    const item = {
      id: `up-${Date.now()}`,
      title: draftTitle.trim() || `Ảnh đính kèm #${uploads.length + 1}`,
      subtitle: `Tải lên ngày ${fmtDate(new Date().toISOString())}`,
      category: 'Tải lên bổ sung',
      src: draftPhoto,
      removable: true,
    }
    persistUploads([item, ...uploads])
    setDraftPhoto('')
    setDraftTitle('')
  }

  const removeItem = (id) => {
    persistUploads(uploads.filter(x => x.id !== id))
  }

  return (
    <div style={{ display: 'grid', gap: 14 }}>
      <div className="card">
        <div className="section-h">
          <span>Thư viện Chứng từ &amp; Ảnh hiện trường ({allItems.length})</span>
          <span className="muted" style={{ fontSize: 12 }}>Nhấn vào bất kỳ hình ảnh nào để mở chế độ phóng to (Lightbox)</span>
        </div>
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(260px, 1fr))', gap: 14 }}>
          {allItems.map((doc) => (
            <div
              key={doc.id}
              style={{
                border: '1px solid var(--border)',
                borderRadius: 10,
                overflow: 'hidden',
                background: '#fff',
                display: 'flex',
                flexDirection: 'column',
              }}
            >
              <button
                type="button"
                onClick={() => setLightbox(doc)}
                style={{
                  border: 0,
                  padding: 0,
                  background: '#f8fafc',
                  cursor: 'zoom-in',
                  height: 170,
                  width: '100%',
                  overflow: 'hidden',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                }}
                title="Nhấn để phóng to toàn màn hình"
              >
                <img
                  src={doc.src}
                  alt={doc.title}
                  style={{ width: '100%', height: '100%', objectFit: 'cover', display: 'block' }}
                />
              </button>
              <div style={{ padding: '10px 12px', display: 'flex', flexDirection: 'column', gap: 6, flex: 1 }}>
                <div className="row" style={{ justifyContent: 'space-between', alignItems: 'center', gap: 6 }}>
                  <span className="badge info">{doc.category || 'Chứng từ'}</span>
                  <div className="row" style={{ gap: 4 }}>
                    <button type="button" className="btn xs ghost" onClick={() => setLightbox(doc)}>Phóng to</button>
                    {doc.removable && (
                      <button type="button" className="btn xs danger" onClick={() => removeItem(doc.id)}>Xóa</button>
                    )}
                  </div>
                </div>
                <strong style={{ fontSize: 13 }}>{doc.title}</strong>
                {doc.subtitle && <span className="muted" style={{ fontSize: 12 }}>{doc.subtitle}</span>}
              </div>
            </div>
          ))}
        </div>
      </div>

      <div className="card">
        <div className="section-h"><span>Bổ sung Ảnh hiện trường / Bản scan chứng từ</span></div>
        <div className="form-grid" style={{ alignItems: 'end' }}>
          <div>
            <label>Tiêu đề tệp / ảnh đính kèm</label>
            <input
              placeholder="VD: Ảnh bàn giao xe / Bản scan đóng dấu..."
              value={draftTitle}
              onChange={e => setDraftTitle(e.target.value)}
            />
          </div>
          <div>
            <VinaImageUploader
              label="Chọn ảnh chứng từ (PNG/JPG/WEBP)"
              value={draftPhoto}
              onChange={(url) => setDraftPhoto(url)}
              ownerType={ownerType}
              ownerId={ownerId}
              placeholder="Hỗ trợ xem trước phóng to ngay lập tức"
            />
          </div>
          <div>
            <button type="button" className="btn" disabled={!draftPhoto} onClick={addUploaded}>
              + Lưu vào Hồ sơ đính kèm
            </button>
          </div>
        </div>
      </div>

      <VinaImageLightbox
        open={Boolean(lightbox)}
        src={lightbox?.src || ''}
        title={lightbox?.title || 'Xem chi tiết ảnh'}
        subtitle={lightbox?.subtitle || ''}
        fileName={lightbox?.title || 'chung-tu-htc'}
        onClose={() => setLightbox(null)}
      />
    </div>
  )
}

/* ============================================================================
 * 1. SALES FULL-PAGE DETAIL: /mod/sales/:kind/:code  (kind = so | dc | do | deal)
 * ============================================================================ */
export function HtcSalesDetailPage() {
  const { kind = 'so', code: rawCode = '' } = useParams()
  const code = decodeURIComponent(rawCode || '')
  const nav = useNavigate()
  const [tab, setTab] = useState('overview')
  const [loading, setLoading] = useState(true)
  const [msg, setMsg] = useState(null)

  // SO state
  const [soDetail, setSoDetail] = useState(null)
  const [soRejectReason, setSoRejectReason] = useState('')
  const [soApprovePolicy, setSoApprovePolicy] = useState('SP01')
  const [soApproveLines, setSoApproveLines] = useState([])

  // DC state
  const [dcDetail, setDcDetail] = useState(null)

  // DO state
  const [doDetail, setDoDetail] = useState(null)
  const [doRejectReason, setDoRejectReason] = useState('')

  // Deal state
  const [curDeal, setCurDeal] = useState(null)
  const [dealLines, setDealLines] = useState([])

  const loadData = useCallback(async () => {
    setLoading(true)
    try {
      if (!(await isAuthenticated())) { setLoading(false); return }
      if (kind === 'so') {
        const [d, list] = await Promise.all([
          api.salesOrderLines(code),
          api.salesOrders({}).catch(() => ({ items: [] })),
        ])
        const hdr = (list.items || []).find(x => x.soCode === code) || {}
        const merged = { ...hdr, ...d, soCode: d.soCode || code }
        setSoDetail(merged)
        setSoApprovePolicy(merged.sPCode || merged.salesPolicy || 'SP01')
        setSoApproveLines((merged.lines || []).map(l => ({
          modelCode: l.modelCode,
          specCode: l.specCode || '',
          colorCode: l.colorCode || '',
          requestedQuantity: Number(l.requestedQuantity) || 1,
          approvedQuantity: Number(l.approvedQuantity ?? l.requestedQuantity) || 1,
          unitPriceInit: Number(l.unitPriceInit ?? l.unitPrice) >= 1 ? Number(l.unitPriceInit ?? l.unitPrice) : 650000000,
          yearProduction: l.yearProduction || '',
          approvedDate: todayIso(),
        })))
      } else if (kind === 'dc') {
        const [d, list] = await Promise.all([
          api.dealerContractCars(code),
          api.dealerContracts({}).catch(() => ({ items: [] })),
        ])
        const hdr = (list.items || []).find(x => x.dealerContractNo === code) || {}
        setDcDetail({ ...hdr, ...d, dealerContractNo: d.dealerContractNo || code })
      } else if (kind === 'do') {
        const d = await api.deliveryOrderGet(code)
        setDoDetail(d)
      } else if (kind === 'deal') {
        const r = await api.dealsManageGet(code)
        setCurDeal({
          ...(r.deal || {}),
          dealNo: r.deal?.dealNo || code,
          dealNoUser: r.deal?.dealNoUser || '',
          customerCodeBuyer: r.deal?.customerCodeBuyer || '',
          salesType: r.deal?.salesType || 'RETAIL',
          bankCode: r.deal?.bankCode || '',
          salesManCode: r.deal?.salesManCode || '',
        })
        setDealLines((r.details || []).map(x => ({
          carId: x.carId,
          vin: x.vin || x.carId,
          plateNo: x.plateNo || '',
          deliveryDate: x.deliveryDate ? String(x.deliveryDate).slice(0, 10) : '',
          cusInvoiceNo: x.cusInvoiceNo || '',
          priceAFVAT: x.priceAFVAT || 0,
        })))
      }
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được chi tiết chứng từ Bán hàng.' })
    } finally {
      setLoading(false)
    }
  }, [kind, code])

  useEffect(() => {
    setTab('overview')
    loadData()
  }, [loadData])

  const buildExport = useCallback(() => {
    if (kind === 'so' && soDetail) {
      return {
        title: `Chi tiết Đơn đặt hàng ${soDetail.soCode}`,
        subtitle: `Đại lý ${soDetail.dealerCode || '—'} · Trạng thái ${soDetail.status || '—'}`,
        sheetName: 'ChiTiet_SO',
        columns: ['Model', 'Spec', 'Màu', 'Năm SX', 'SL YC', 'SL Duyệt', 'Đơn giá', 'Ghi chú'],
        rows: (soDetail.lines || []).map(l => [
          l.modelCode || '', l.specCode || '', l.colorCode || '', l.yearProduction || '',
          String(l.requestedQuantity ?? 0), String(l.approvedQuantity ?? l.requestedQuantity ?? 0),
          fmtMoney(l.unitPriceInit ?? l.unitPrice), l.remarkDL || '',
        ]),
      }
    }
    if (kind === 'dc' && dcDetail) {
      return {
        title: `Chi tiết Hợp đồng đại lý ${dcDetail.dealerContractNo}`,
        subtitle: `Đại lý ${dcDetail.dealerCode || '—'} · Tổng ${fmtMoney(dcDetail.totalAmount)}`,
        sheetName: 'ChiTiet_DC',
        columns: ['CarId', 'VIN', 'Model', 'Spec', 'Màu', 'Đơn giá'],
        rows: (dcDetail.cars || []).map(c => [c.carId || '', c.vin || '', c.modelCode || '', c.specCode || '', c.colorCode || '', fmtMoney(c.unitPrice)]),
      }
    }
    if (kind === 'do' && doDetail) {
      return {
        title: `Chi tiết Lệnh xuất xe ${doDetail.do?.doNo || code}`,
        subtitle: `Đại lý ${doDetail.do?.dealerCode || '—'} · Trạng thái ${doDetail.do?.status || '—'}`,
        sheetName: 'ChiTiet_DO',
        columns: ['VIN', 'Model', 'Kho', 'Tỉ lệ TT (%)', 'Tỉ lệ BL (%)'],
        rows: (doDetail.cars || []).map(c => [c.vin || '', c.modelCode || '', c.storageCode || '—', String(c.paymentPercent ?? '—'), String(c.grtPercent ?? '—')]),
      }
    }
    return {
      title: `Chi tiết Giao dịch bán lẻ ${curDeal?.dealNo || code}`,
      subtitle: `Đại lý ${curDeal?.dealerCode || '—'} · KH ${curDeal?.customerCodeBuyer || '—'}`,
      sheetName: 'ChiTiet_Deal',
      columns: ['CarId', 'VIN', 'Biển số', 'Ngày giao', 'Số HĐ KH', 'Giá sau VAT'],
      rows: dealLines.map(c => [c.carId || '', c.vin || '', c.plateNo || '', c.deliveryDate || '', c.cusInvoiceNo || '', fmtMoney(c.priceAFVAT)]),
    }
  }, [kind, code, soDetail, dcDetail, doDetail, curDeal, dealLines])

  useVinaPageExport({
    title: `Chi tiết ${kind.toUpperCase()} ${code}`,
    onExportExcel: () => exportTableXlsx(buildExport()),
    onExportPdf: () => exportTablePdf(buildExport()),
  }, [buildExport, kind, code])

  // Actions
  const doSoAct = async (act, body) => {
    try {
      let payload = body
      if (act === 'approve1' && !payload?.lines) {
        if (soApproveLines.some(l => Number(l.unitPriceInit) < 1)) {
          setMsg({ ok: false, text: 'Guardrail C1: Đơn giá khởi tạo từng dòng bắt buộc >= 1 VNĐ.' })
          return
        }
        if (soApproveLines.some(l => Number(l.approvedQuantity) < 0 || Number(l.approvedQuantity) > Number(l.requestedQuantity))) {
          setMsg({ ok: false, text: 'Guardrail C1: Số lượng duyệt không được âm hoặc vượt quá số lượng yêu cầu.' })
          return
        }
        payload = {
          salesPolicy: soApprovePolicy || 'SP01',
          sPCode: soApprovePolicy || 'SP01',
          expectedMonth: todayIso(),
          lines: soApproveLines.map(l => ({
            modelCode: l.modelCode,
            specCode: l.specCode || '',
            colorCode: l.colorCode || '',
            approvedQuantity: Number(l.approvedQuantity) || 0,
            approvedDate: l.approvedDate || todayIso(),
            unitPriceInit: Number(l.unitPriceInit) || 650000000,
          })),
        }
      }
      if (act === 'reject' && !(payload?.reason || '').trim()) {
        setMsg({ ok: false, text: 'Guardrail: Từ chối đơn hàng bắt buộc phải nhập lý do.' })
        return
      }
      await api.salesOrderAction(code, act, payload)
      setMsg({ ok: true, text: `Đã cập nhật đơn đặt hàng ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDcAct = async (act) => {
    try {
      await api.dealerContractAction(code, act, {})
      setMsg({ ok: true, text: `Đã cập nhật Hợp đồng ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDoAct = async (level, body) => {
    try {
      if (level === 1) await api.deliveryOrderApprove1(code, body)
      else await api.deliveryOrderApprove2(code, body)
      setMsg({ ok: true, text: `Đã cập nhật Lệnh xuất xe ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const saveDealEdit = async () => {
    if (!curDeal) return
    try {
      await api.dealsManageSave(curDeal.dealNo, {
        dealNoUser: curDeal.dealNoUser,
        customerCodeBuyer: curDeal.customerCodeBuyer,
        salesType: curDeal.salesType,
        bankCode: curDeal.bankCode,
        salesManCode: curDeal.salesManCode,
      })
      await api.dealsManageSavePlates(curDeal.dealNo, {
        items: dealLines.map(c => ({
          carId: c.carId,
          plateNo: c.plateNo,
          deliveryDate: c.deliveryDate || null,
          cusInvoiceNo: c.cusInvoiceNo || null,
        })),
      })
      setMsg({ ok: true, text: `Đã lưu thay đổi Giao dịch ${curDeal.dealNo} & biển số xe.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  if (loading) {
    return <div className="card" style={{ padding: 28, textAlign: 'center' }}><span className="muted">Đang tải hồ sơ chi tiết {kind.toUpperCase()} {code}...</span></div>
  }

  const backTab = ['so', 'dc', 'do', 'deal'].includes(kind) ? kind : 'so'

  if (kind === 'so' && soDetail) {
    const curUser = getAuthUser()?.name || getAuthUser()?.sub || ''
    const sameMakerChecker = Boolean(curUser && soDetail.createdBy && curUser.toLowerCase() === String(soDetail.createdBy).toLowerCase())
    const missingYear = (soDetail.lines || []).some(l => !l.yearProduction)
    const totalReqQty = (soDetail.lines || []).reduce((s, l) => s + (Number(l.requestedQuantity) || 0), 0)
    const totalAppQty = (soDetail.lines || []).reduce((s, l) => s + (Number(l.approvedQuantity ?? l.requestedQuantity) || 0), 0)
    const totalVal = (soDetail.lines || []).reduce((s, l) => s + (Number(l.approvedQuantity ?? l.requestedQuantity) || 0) * (Number(l.unitPriceInit ?? l.unitPrice) || 0), 0)
    const soTimeline = [
      { stage: 'P', title: 'Đại lý khởi tạo Đơn đặt hàng', actor: soDetail.createdBy || 'Đại lý', time: fmtDate(soDetail.createdDate || soDetail.createdAt), note: `${soDetail.orderType || 'Plan'} · ${soDetail.payType || 'VONDAILY'}`, state: 'done' },
      { stage: 'A1', title: 'Kế hoạch HTC duyệt C1 & Chính sách bán', actor: soDetail.approvedBy1 || undefined, time: fmtDate(soDetail.approved1At || soDetail.approvedDate1), note: soDetail.salesPolicy ? `CS: ${soDetail.salesPolicy}` : undefined, state: soDetail.status === 'P' ? 'active' : (soDetail.approved1At || soDetail.status === 'A1' || soDetail.status === 'A2') ? 'done' : 'pending' },
      { stage: 'A2', title: 'Phân bổ Nguồn cung & Duyệt C2', actor: soDetail.approvedBy2 || undefined, time: fmtDate(soDetail.approved2At || soDetail.approvedDate2), state: soDetail.status === 'A1' ? 'active' : soDetail.status === 'A2' ? 'done' : 'pending' },
    ]
    if (soDetail.status === 'R') soTimeline.push({ stage: 'R', title: 'Từ chối đơn hàng', time: fmtDate(soDetail.rejectedAt), note: soDetail.rejectReason || 'Đã từ chối', state: 'danger' })
    if (soDetail.status === 'C') soTimeline.push({ stage: 'C', title: 'Đơn hàng đã hủy', state: 'warn' })

    const defaultDocs = [
      {
        id: 'so-voucher',
        title: `Phiếu Đơn đặt hàng Đại lý ${soDetail.soCode}`,
        subtitle: `Đại lý ${soDetail.dealerCode || '—'} · ${totalReqQty} xe`,
        category: 'Chứng từ SOR',
        src: makeSpecimenSvg({
          title: 'ĐƠN ĐẶT HÀNG ĐẠI LÝ (SOR)',
          subtitle: `Phân hệ Bán hàng & Phân phối · Đại lý ${soDetail.dealerCode || '—'}`,
          code: soDetail.soCode,
          lines: [
            { k: 'Mã Đại lý', v: soDetail.dealerCode || '—' },
            { k: 'Loại đơn / Thanh toán', v: `${soDetail.orderType || 'Plan'} / ${soDetail.payType || 'VONDAILY'}` },
            { k: 'Chính sách bán hàng', v: soDetail.sPCode || soDetail.salesPolicy || 'SP01' },
            { k: 'Tổng số lượng xe đặt', v: `${totalReqQty} xe (${(soDetail.lines || []).length} dòng)` },
            { k: 'Tổng giá trị tạm tính', v: fmtMoney(totalVal) },
            { k: 'Trạng thái phê duyệt', v: soDetail.status || 'P' },
          ],
        }),
      },
      {
        id: 'so-policy',
        title: 'Bảng áp dụng Chính sách & Hạn mức đặt cọc',
        subtitle: `Hạn cọc: ${fmtDate(soDetail.depositDutyEndDate)} · Hạn BL: ${fmtDate(soDetail.grtEndDate)}`,
        category: 'Chính sách bán',
        src: makeSpecimenSvg({
          title: 'KIỂM SOÁT CHÍNH SÁCH & HẠN MỨC',
          subtitle: 'Guardrail C1/C2 · Tách nhiệm vụ Maker-Checker',
          code: soDetail.sPCode || soDetail.salesPolicy || 'SP01',
          accent: '#0284c7',
          lines: [
            { k: 'Số đơn đặt hàng', v: soDetail.soCode },
            { k: 'Người lập (Maker)', v: soDetail.createdBy || 'Đại lý' },
            { k: 'Người duyệt C1', v: soDetail.approvedBy1 || 'Chờ duyệt' },
            { k: 'Hạn nộp cọc', v: fmtDate(soDetail.depositDutyEndDate) },
            { k: 'Hạn mở Bảo lãnh', v: fmtDate(soDetail.grtEndDate) },
            { k: 'Hạn giao xe dự kiến', v: fmtDate(soDetail.carDueDate) },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo={`/mod/sales?tab=${backTab}`}
        backLabel="Quay lại Danh sách Đơn đặt hàng (SOR)"
        title={`Đơn đặt hàng Đại lý: ${soDetail.soCode}`}
        subtitle={`Đại lý ${soDetail.dealerCode || '—'} · Loại ${soDetail.orderType || 'Plan'} · Thanh toán ${soDetail.payType || 'VONDAILY'}`}
        badges={<><StatusBadge value={soDetail.status} /><span className="badge info">{soDetail.sPCode || soDetail.salesPolicy || 'SP01'}</span></>}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          <>
            {soDetail.status === 'A1' && (
              <>
                <button type="button" className="btn sm success" onClick={() => doSoAct('approve2', {})}>Duyệt C2 (Xác nhận cung)</button>
                <button type="button" className="btn sm warning" onClick={() => doSoAct('approve2?unapprove=true', {})}>Trả về P</button>
              </>
            )}
            {soDetail.status === 'A2' && (
              <button type="button" className="btn sm success" onClick={() => nav('/mod/sales?tab=dc')}>→ Lập Hợp đồng đại lý</button>
            )}
            <button type="button" className="btn sm ghost" onClick={() => exportTableXlsx(buildExport())}>Xuất Excel</button>
          </>
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ & Phê duyệt SO' },
          { key: 'lines', label: '2. Chi tiết dòng xe & Đơn giá', count: (soDetail.lines || []).length },
          { key: 'timeline', label: '3. Tiến trình & Kiểm soát SLA' },
          { key: 'attachments', label: '4. Đính kèm & Ảnh chứng từ', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số dòng đặt hàng', value: (soDetail.lines || []).length, sub: `Loại ${soDetail.orderType || 'Plan'}` },
              { label: 'Tổng SL Yêu cầu / Duyệt', value: `${totalReqQty} / ${totalAppQty} xe`, color: 'var(--brand)' },
              { label: 'Tổng giá trị dự kiến', value: fmtMoney(totalVal), mono: true },
              { label: 'Hạn giao xe / Cọc', value: fmtDate(soDetail.carDueDate || soDetail.createdAt), sub: `Cọc: ${fmtDate(soDetail.depositDutyEndDate)}` },
            ]} />

            <div className="card">
              <WorkflowStepper
                steps={['Tạo đơn (P)', 'Duyệt C1 (A1)', 'Duyệt C2 (A2)']}
                currentIdx={soDetail.status === 'A2' ? 2 : soDetail.status === 'A1' ? 1 : 0}
              />
              <div className={`guard-box ${missingYear ? 'danger' : sameMakerChecker ? '' : 'ok'}`}>
                <b>Kiểm soát Phê duyệt SO (Guardrails):</b>{' '}
                {missingYear ? 'Thiếu Năm sản xuất — hệ thống chặn Duyệt C1. ' : 'Đủ Năm SX & UnitPriceInit >= 1 VNĐ. '}
                {sameMakerChecker && `Cảnh báo Tách nhiệm vụ (Maker = Checker: ${curUser}). `}
                {soDetail.depositDutyEndDate && `Hạn cọc: ${fmtDate(soDetail.depositDutyEndDate)} · Hạn BL: ${fmtDate(soDetail.grtEndDate)} · Hạn giao xe: ${fmtDate(soDetail.carDueDate)}.`}
              </div>

              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số SO</span><span className="v mono">{soDetail.soCode}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{soDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Loại đơn</span><span className="v">{soDetail.orderType || '—'}</span></div>
                <div className="dl-item"><span className="k">Hình thức TT</span><span className="v">{soDetail.payType || '—'}</span></div>
                <div className="dl-item"><span className="k">Chính sách</span><span className="v">{soDetail.sPCode || soDetail.salesPolicy || '—'}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={soDetail.status} /></span></div>
                <div className="dl-item"><span className="k">Ngày tạo</span><span className="v">{fmtDate(soDetail.createdAt || soDetail.createdDate)}</span></div>
                <div className="dl-item"><span className="k">Người tạo</span><span className="v">{soDetail.createdBy || '—'}</span></div>
              </div>

              {soDetail.status === 'P' && (
                <div className="card" style={{ background: '#f8fafc', marginTop: 14, marginBottom: 0 }}>
                  <div className="section-h"><span>Thao tác Phê duyệt Cấp 1 / Từ chối / Hủy đơn</span></div>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <select style={{ width: 180 }} value={soApprovePolicy} onChange={e => setSoApprovePolicy(e.target.value)}>
                      <option value="SP01">CS: SP01 (Chuẩn)</option>
                      <option value="SP02">CS: SP02 (Ưu đãi)</option>
                      <option value="SP-FLEET">CS: SP-FLEET (Lô)</option>
                      <option value="SP-PROMO">CS: SP-PROMO (KM)</option>
                    </select>
                    <button type="button" className="btn sm success" disabled={missingYear} onClick={() => doSoAct('approve1', {})}>
                      Duyệt C1 (Áp dụng {soApprovePolicy})
                    </button>
                    <input
                      style={{ minWidth: 220, flex: 1 }}
                      placeholder="Nhập lý do từ chối (bắt buộc khi Từ chối)..."
                      value={soRejectReason}
                      onChange={e => setSoRejectReason(e.target.value)}
                    />
                    <button type="button" className="btn sm warning" onClick={() => doSoAct('reject', { reason: soRejectReason })}>Từ chối</button>
                    <button type="button" className="btn sm danger" onClick={() => doSoAct('cancel', {})}>Huỷ đơn</button>
                  </div>
                </div>
              )}
            </div>
          </>
        )}

        {tab === 'lines' && (
          <div className="card">
            <div className="section-h">
              <span>Danh sách dòng xe đặt hàng ({(soDetail.lines || []).length} dòng)</span>
              {soDetail.status === 'P' && (
                <button type="button" className="btn sm success" disabled={missingYear} onClick={() => doSoAct('approve1', {})}>
                  Lưu &amp; Duyệt C1 theo bảng dưới
                </button>
              )}
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead>
                  <tr><th>Model</th><th>Spec</th><th>Màu</th><th>Năm SX</th><th>SL YC</th><th>SL Duyệt C1</th><th>Đơn giá khởi tạo</th><th>Thành tiền</th><th>Ghi chú ĐL</th></tr>
                </thead>
                <tbody>
                  {(soDetail.lines || []).map((l, i) => {
                    const qty = soDetail.status === 'P' && soApproveLines[i] ? Number(soApproveLines[i].approvedQuantity) : Number(l.approvedQuantity ?? l.requestedQuantity ?? 0)
                    const price = soDetail.status === 'P' && soApproveLines[i] ? Number(soApproveLines[i].unitPriceInit) : Number(l.unitPriceInit ?? l.unitPrice ?? 0)
                    return (
                      <tr key={i}>
                        <td className="mono"><b>{l.modelCode}</b></td>
                        <td>{l.specCode || '—'}</td>
                        <td>{l.colorCode || '—'}</td>
                        <td>{l.yearProduction || '—'}</td>
                        <td>{l.requestedQuantity}</td>
                        <td>
                          {soDetail.status === 'P' && soApproveLines[i] ? (
                            <input
                              type="number" min="0" max={l.requestedQuantity} style={{ width: 76 }}
                              value={soApproveLines[i].approvedQuantity}
                              onChange={e => {
                                const next = [...soApproveLines]
                                next[i] = { ...next[i], approvedQuantity: e.target.value }
                                setSoApproveLines(next)
                              }}
                            />
                          ) : (l.approvedQuantity ?? l.requestedQuantity)}
                        </td>
                        <td className="right">
                          {soDetail.status === 'P' && soApproveLines[i] ? (
                            <input
                              type="number" min="1" style={{ width: 130 }}
                              value={soApproveLines[i].unitPriceInit}
                              onChange={e => {
                                const next = [...soApproveLines]
                                next[i] = { ...next[i], unitPriceInit: e.target.value }
                                setSoApproveLines(next)
                              }}
                            />
                          ) : fmtMoney(price)}
                        </td>
                        <td className="right"><b>{fmtMoney(qty * price)}</b></td>
                        <td>{l.remarkDL || '—'}</td>
                      </tr>
                    )
                  })}
                  {(soDetail.lines || []).length === 0 && <tr><td colSpan={9} className="muted center">Không có dòng xe.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <div className="section-h"><span>Lịch sử luồng phê duyệt &amp; Mốc SLA</span></div>
            <StatusTimeline events={soTimeline} />
            <div className="dl" style={{ marginTop: 14 }}>
              <div className="dl-item"><span className="k">Hạn nộp cọc (DepositDue)</span><span className="v">{fmtDate(soDetail.depositDutyEndDate)}</span></div>
              <div className="dl-item"><span className="k">Hạn Bảo lãnh (GrtEndDate)</span><span className="v">{fmtDate(soDetail.grtEndDate)}</span></div>
              <div className="dl-item"><span className="k">Hạn giao xe (CarDueDate)</span><span className="v">{fmtDate(soDetail.carDueDate)}</span></div>
              <div className="dl-item"><span className="k">Kiểm tra Maker-Checker</span><span className="v">{sameMakerChecker ? 'Cảnh báo trùng người tạo' : 'Đạt chuẩn tách nhiệm vụ'}</span></div>
            </div>
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`so_${soDetail.soCode}`} defaultDocs={defaultDocs} ownerType="htc-so" ownerId={soDetail.soCode} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'dc' && dcDetail) {
    const cars = dcDetail.cars || []
    const defaultDocs = [
      {
        id: 'dc-contract',
        title: `Bản thể hiện Hợp đồng Đại lý ${dcDetail.dealerContractNo}`,
        subtitle: `Đại lý ${dcDetail.dealerCode || '—'} · ${cars.length} xe · ${fmtMoney(dcDetail.totalAmount)}`,
        category: 'Hợp đồng DC',
        src: makeSpecimenSvg({
          title: 'HỢP ĐỒNG MUA BÁN ĐẠI LÝ (DC)',
          subtitle: `Ngày lập ${fmtDate(dcDetail.contractDate)} · Đại lý ${dcDetail.dealerCode || '—'}`,
          code: dcDetail.dealerContractNo,
          lines: [
            { k: 'Số hợp đồng HTC', v: dcDetail.dealerContractNo },
            { k: 'Số hợp đồng Đại lý', v: dcDetail.dealerContractNoUser || '—' },
            { k: 'Mã Đại lý', v: dcDetail.dealerCode || '—' },
            { k: 'Số lượng xe trong HĐ', v: `${cars.length} xe` },
            { k: 'Tổng giá trị hợp đồng', v: fmtMoney(dcDetail.totalAmount) },
            { k: 'Trạng thái', v: dcDetail.status || 'P' },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/sales?tab=dc"
        backLabel="Quay lại Danh sách Hợp đồng đại lý"
        title={`Hợp đồng Đại lý: ${dcDetail.dealerContractNo}`}
        subtitle={`Đại lý ${dcDetail.dealerCode || '—'} · Ngày hợp đồng ${fmtDate(dcDetail.contractDate)}`}
        badges={<StatusBadge value={dcDetail.status} />}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          <>
            {dcDetail.status === 'P' && (
              <>
                <button type="button" className="btn sm success" onClick={() => doDcAct('approve')}>Duyệt Hợp đồng</button>
                <button type="button" className="btn sm danger" onClick={() => doDcAct('reject')}>Từ chối</button>
              </>
            )}
            {dcDetail.status === 'A' && (
              <>
                <button type="button" className="btn sm success" onClick={() => nav('/mod/sales?tab=do')}>→ Lập Lệnh xuất xe (DO)</button>
                <button type="button" className="btn sm danger" onClick={() => doDcAct('cancel')}>Huỷ Hợp đồng</button>
              </>
            )}
          </>
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Tổng quan Hợp đồng' },
          { key: 'cars', label: '2. Danh sách Xe trong HĐ', count: cars.length },
          { key: 'timeline', label: '3. Tiến trình & Đối soát' },
          { key: 'attachments', label: '4. Bản scan & Chứng từ', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số Hợp đồng', value: dcDetail.dealerContractNo, mono: true },
              { label: 'Đại lý', value: dcDetail.dealerCode || '—' },
              { label: 'Số lượng xe', value: `${cars.length} xe`, color: 'var(--brand)' },
              { label: 'Tổng giá trị HĐ', value: fmtMoney(dcDetail.totalAmount), mono: true },
            ]} />
            <div className="card">
              <WorkflowStepper steps={['Khởi tạo (P)', 'Đã duyệt (A)']} currentIdx={dcDetail.status === 'A' ? 1 : 0} />
              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số hợp đồng</span><span className="v mono">{dcDetail.dealerContractNo}</span></div>
                <div className="dl-item"><span className="k">Số HĐ nội bộ ĐL</span><span className="v mono">{dcDetail.dealerContractNoUser || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{dcDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày hợp đồng</span><span className="v">{fmtDate(dcDetail.contractDate)}</span></div>
                <div className="dl-item"><span className="k">Tổng giá trị</span><span className="v"><b>{fmtMoney(dcDetail.totalAmount)}</b></span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={dcDetail.status} /></span></div>
              </div>
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h"><span>Danh sách xe thuộc Hợp đồng ({cars.length} xe)</span></div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>CarId</th><th>VIN</th><th>Model</th><th>Spec</th><th>Màu</th><th>Đơn giá</th></tr></thead>
                <tbody>
                  {cars.map((x, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{x.carId || '—'}</b></td>
                      <td className="mono">{x.vin || '—'}</td>
                      <td>{x.modelCode || '—'}</td>
                      <td>{x.specCode || '—'}</td>
                      <td>{x.colorCode || '—'}</td>
                      <td className="right">{fmtMoney(x.unitPrice)}</td>
                    </tr>
                  ))}
                  {cars.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có xe gắn vào hợp đồng.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: 'P', title: 'Khởi tạo Hợp đồng Đại lý', time: fmtDate(dcDetail.contractDate), note: `Đại lý ${dcDetail.dealerCode || '—'} · ${cars.length} xe`, state: 'done' },
              { stage: 'A', title: 'Phê duyệt Hợp đồng & Khóa phân bổ xe', state: dcDetail.status === 'A' ? 'done' : dcDetail.status === 'R' ? 'danger' : 'active', note: dcDetail.status === 'A' ? 'Sẵn sàng lập Lệnh xuất xe (DO)' : 'Chờ phê duyệt' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`dc_${dcDetail.dealerContractNo}`} defaultDocs={defaultDocs} ownerType="htc-dc" ownerId={dcDetail.dealerContractNo} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'do' && doDetail) {
    const hdr = doDetail.do || {}
    const cars = doDetail.cars || []
    const defaultDocs = [
      {
        id: 'do-slip',
        title: `Lệnh xuất xe & Vận chuyển ${hdr.doNo || code}`,
        subtitle: `ĐVVC: ${hdr.transportCompanyName || 'Chưa chỉ định'} · ${cars.length} xe`,
        category: 'Lệnh xuất DO',
        src: makeSpecimenSvg({
          title: 'LỆNH XUẤT XE & VẬN CHUYỂN (DO)',
          subtitle: `Đại lý nhận: ${hdr.dealerCode || '—'} · ĐVVC: ${hdr.transportCompanyName || '—'}`,
          code: hdr.doNo || code,
          lines: [
            { k: 'Số Lệnh xuất xe', v: hdr.doNo || code },
            { k: 'Đại lý nhận', v: hdr.dealerCode || '—' },
            { k: 'Đơn vị vận tải', v: hdr.transportCompanyName || '—' },
            { k: 'Số lượng xe xuất', v: `${cars.length} xe` },
            { k: 'Ngày lập lệnh', v: fmtDate(hdr.createdAt) },
            { k: 'Trạng thái duyệt', v: hdr.status || 'P' },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/sales?tab=do"
        backLabel="Quay lại Danh sách Lệnh xuất xe (DO)"
        title={`Lệnh xuất xe (DO): ${hdr.doNo || code}`}
        subtitle={`Đại lý ${hdr.dealerCode || '—'} · ĐVVC ${hdr.transportCompanyName || '—'}`}
        badges={<StatusBadge value={hdr.status} />}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          <>
            {hdr.status === 'A1' && (
              <>
                <button type="button" className="btn sm success" onClick={() => doDoAct(2, { Approve: true })}>Duyệt C2 (Xuất xe)</button>
                <button type="button" className="btn sm warning" onClick={() => doDoAct(2, { Approve: false })}>Bỏ duyệt về Chờ</button>
              </>
            )}
          </>
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ & Duyệt Lệnh DO' },
          { key: 'cars', label: '2. Danh sách VIN xuất kho', count: cars.length },
          { key: 'timeline', label: '3. Tiến trình Phê duyệt & Giao vận' },
          { key: 'attachments', label: '4. Biên bản giao nhận & Ảnh PDI', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số DO', value: hdr.doNo || code, mono: true },
              { label: 'Đại lý nhận', value: hdr.dealerCode || '—' },
              { label: 'Số lượng VIN', value: `${cars.length} xe`, color: 'var(--brand)' },
              { label: 'Đơn vị vận tải', value: hdr.transportCompanyName || 'Chưa gán' },
            ]} />
            <div className="card">
              <WorkflowStepper steps={['Chờ duyệt (P)', 'Duyệt C1 (A1)', 'Duyệt C2 (A2)']} currentIdx={hdr.status === 'A2' ? 2 : hdr.status === 'A1' ? 1 : 0} />
              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số DO</span><span className="v mono">{hdr.doNo || code}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{hdr.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đơn vị vận tải</span><span className="v">{hdr.transportCompanyName || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày tạo</span><span className="v">{fmtDate(hdr.createdAt)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={hdr.status} /></span></div>
              </div>
              {hdr.status === 'P' && (
                <div className="card" style={{ background: '#f8fafc', marginTop: 14, marginBottom: 0 }}>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <button type="button" className="btn sm success" onClick={() => doDoAct(1, { Approve: true })}>Duyệt C1</button>
                    <input
                      style={{ minWidth: 220, flex: 1 }}
                      placeholder="Lý do từ chối lệnh xuất xe..."
                      value={doRejectReason}
                      onChange={e => setDoRejectReason(e.target.value)}
                    />
                    <button type="button" className="btn sm danger" onClick={() => doDoAct(1, { Approve: false, Reason: doRejectReason || 'Từ chối từ chi tiết DO' })}>Từ chối</button>
                  </div>
                </div>
              )}
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h"><span>Danh sách xe trong Lệnh xuất xe ({cars.length} xe)</span></div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Số khung VIN</th><th>Model</th><th>Kho xuất</th><th>Tỉ lệ thanh toán</th><th>Tỉ lệ bảo lãnh</th></tr></thead>
                <tbody>
                  {cars.map((c, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{c.vin}</b></td>
                      <td>{c.modelCode || '—'}</td>
                      <td>{c.storageCode || '—'}</td>
                      <td>{c.paymentPercent ?? '—'}%</td>
                      <td>{c.grtPercent ?? '—'}%</td>
                    </tr>
                  ))}
                  {cars.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có VIN trong lệnh xuất.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: 'P', title: 'Tạo Lệnh xuất xe', time: fmtDate(hdr.createdAt), note: `${cars.length} xe · ĐL ${hdr.dealerCode || '—'}`, state: 'done' },
              { stage: 'A1', title: 'Kiểm tra Thanh toán / Bảo lãnh & Duyệt C1', state: hdr.status === 'P' ? 'active' : 'done' },
              { stage: 'A2', title: 'Xuất kho thực tế & Bàn giao ĐVVC (C2)', state: hdr.status === 'A2' ? 'done' : hdr.status === 'A1' ? 'active' : 'pending' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`do_${hdr.doNo || code}`} defaultDocs={defaultDocs} ownerType="htc-do" ownerId={hdr.doNo || code} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'deal' && curDeal) {
    const totalPrice = dealLines.reduce((s, c) => s + (Number(c.priceAFVAT) || 0), 0)
    const defaultDocs = [
      {
        id: 'deal-handover',
        title: `Hồ sơ Giao dịch Bán lẻ ${curDeal.dealNo}`,
        subtitle: `Khách hàng ${curDeal.customerCodeBuyer || '—'} · ${dealLines.length} xe`,
        category: 'Hồ sơ bán lẻ',
        src: makeSpecimenSvg({
          title: 'BIÊN BẢN GIAO DỊCH BÁN LẺ',
          subtitle: `Đại lý ${curDeal.dealerCode || '—'} · Loại ${curDeal.salesType || 'RETAIL'}`,
          code: curDeal.dealNo,
          lines: [
            { k: 'Số giao dịch', v: curDeal.dealNo },
            { k: 'Số GD nội bộ ĐL', v: curDeal.dealNoUser || '—' },
            { k: 'Mã khách hàng mua', v: curDeal.customerCodeBuyer || '—' },
            { k: 'Ngân hàng hỗ trợ', v: curDeal.bankCode || 'Thanh toán thẳng' },
            { k: 'Số lượng xe', v: `${dealLines.length} xe` },
            { k: 'Tổng giá sau VAT', v: fmtMoney(totalPrice) },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/sales?tab=deal"
        backLabel="Quay lại Danh sách Giao dịch bán lẻ"
        title={`Giao dịch Bán lẻ: ${curDeal.dealNo}`}
        subtitle={`Đại lý ${curDeal.dealerCode || '—'} · Khách hàng ${curDeal.customerCodeBuyer || '—'}`}
        badges={<span className="badge info">{curDeal.salesType || 'RETAIL'}</span>}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={<button type="button" className="btn sm success" onClick={saveDealEdit}>Lưu thay đổi Giao dịch &amp; Biển số</button>}
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Thông tin Giao dịch' },
          { key: 'cars', label: '2. Xe bàn giao, Biển số & HĐ KH', count: dealLines.length },
          { key: 'timeline', label: '3. Tiến trình Bàn giao & PDI' },
          { key: 'attachments', label: '4. Ảnh bàn giao & Hồ sơ đăng ký', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số Giao dịch', value: curDeal.dealNo, mono: true },
              { label: 'Mã khách hàng', value: curDeal.customerCodeBuyer || '—' },
              { label: 'Số xe bàn giao', value: `${dealLines.length} xe`, color: 'var(--brand)' },
              { label: 'Tổng giá sau VAT', value: fmtMoney(totalPrice), mono: true },
            ]} />
            <div className="card">
              <div className="section-h"><span>Cập nhật Hồ sơ Giao dịch bán lẻ</span></div>
              <div className="form-grid">
                <div><label>Số GD nội bộ ĐL</label><input value={curDeal.dealNoUser} onChange={e => setCurDeal({ ...curDeal, dealNoUser: e.target.value })} /></div>
                <div><label>Mã khách hàng mua</label><input value={curDeal.customerCodeBuyer} onChange={e => setCurDeal({ ...curDeal, customerCodeBuyer: e.target.value })} /></div>
                <div>
                  <label>Loại bán</label>
                  <select value={curDeal.salesType} onChange={e => setCurDeal({ ...curDeal, salesType: e.target.value })}>
                    <option value="RETAIL">RETAIL — Bán lẻ</option>
                    <option value="FLEET">FLEET — Bán lô</option>
                  </select>
                </div>
                <PickerField label="Ngân hàng tài trợ" type="bank" value={curDeal.bankCode} onChange={v => setCurDeal({ ...curDeal, bankCode: v })} />
                <div><label>Nhân viên bán hàng</label><input value={curDeal.salesManCode} onChange={e => setCurDeal({ ...curDeal, salesManCode: e.target.value })} /></div>
              </div>
              <button type="button" className="btn" onClick={saveDealEdit}>Lưu thay đổi Giao dịch</button>
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h">
              <span>Danh sách Xe, Biển số &amp; Hóa đơn khách hàng ({dealLines.length} xe)</span>
              <button type="button" className="btn sm success" onClick={saveDealEdit}>Lưu Biển số &amp; Ngày giao</button>
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>CarId</th><th>VIN</th><th>Biển số xe</th><th>Ngày giao xe</th><th>Số HĐ KH</th><th>Giá sau VAT</th></tr></thead>
                <tbody>
                  {dealLines.map((c, idx) => (
                    <tr key={c.carId || idx}>
                      <td className="mono"><b>{c.carId}</b></td>
                      <td className="mono">{c.vin}</td>
                      <td><input value={c.plateNo} onChange={e => { const ls = [...dealLines]; ls[idx].plateNo = e.target.value; setDealLines(ls) }} placeholder="30K-123.45" /></td>
                      <td><input type="date" value={c.deliveryDate} onChange={e => { const ls = [...dealLines]; ls[idx].deliveryDate = e.target.value; setDealLines(ls) }} /></td>
                      <td><input value={c.cusInvoiceNo} onChange={e => { const ls = [...dealLines]; ls[idx].cusInvoiceNo = e.target.value; setDealLines(ls) }} placeholder="HĐ bán lẻ..." /></td>
                      <td className="right">{fmtMoney(c.priceAFVAT)}</td>
                    </tr>
                  ))}
                  {dealLines.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có xe trong giao dịch.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: '1', title: 'Lập Giao dịch bán lẻ', note: `Đại lý ${curDeal.dealerCode || '—'} · KH ${curDeal.customerCodeBuyer || '—'}`, state: 'done' },
              { stage: '2', title: 'Xuất hóa đơn khách hàng & Đăng ký biển số', state: dealLines.some(x => x.plateNo) ? 'done' : 'active', note: dealLines.map(x => x.plateNo).filter(Boolean).join(', ') || 'Chờ cập nhật biển số' },
              { stage: '3', title: 'Kiểm tra PDI & Bàn giao xe khách hàng', state: dealLines.some(x => x.deliveryDate) ? 'done' : 'pending' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`deal_${curDeal.dealNo}`} defaultDocs={defaultDocs} ownerType="htc-deal" ownerId={curDeal.dealNo} />
        )}
      </DetailShell>
    )
  }

  return (
    <div className="card">
      <PageHeader title="Không tìm thấy hồ sơ Bán hàng" subtitle={`Mã ${kind.toUpperCase()} / ${code} không tồn tại hoặc đã bị xóa.`} />
      <Link to={`/mod/sales?tab=${backTab}`} className="btn sm">← Quay lại Phân hệ Bán hàng</Link>
    </div>
  )
}

/* ============================================================================
 * 2. SERVICE RO FULL-PAGE DETAIL: /mod/service/ro/:roNo
 * ============================================================================ */
export function HtcRoDetailPage() {
  const { roNo: rawNo = '' } = useParams()
  const roNo = decodeURIComponent(rawNo || '')
  const [tab, setTab] = useState('overview')
  const [loading, setLoading] = useState(true)
  const [msg, setMsg] = useState(null)
  const [roDetail, setRoDetail] = useState(null)
  const [roRejectNote, setRoRejectNote] = useState('')

  const loadRo = useCallback(async () => {
    setLoading(true)
    try {
      if (!(await isAuthenticated())) { setLoading(false); return }
      const d = await api.repairOrderGet(roNo)
      setRoDetail(d)
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được chi tiết Lệnh sửa chữa.' })
    } finally {
      setLoading(false)
    }
  }, [roNo])

  useEffect(() => {
    setTab('overview')
    loadRo()
  }, [loadRo])

  const buildExport = useCallback(() => {
    const services = roDetail?.services || []
    const parts = roDetail?.parts || []
    return {
      title: `Chi tiết Lệnh sửa chữa ${roNo}`,
      subtitle: `Biển số ${roDetail?.ro?.licensePlate || roDetail?.licensePlate || '—'} · KH ${roDetail?.ro?.cusName || roDetail?.cusName || '—'}`,
      sheetName: 'ChiTiet_RO',
      columns: ['Loại', 'Mã hạng mục', 'Tên hạng mục', 'SL / Loại RO', 'Chi phí', 'Thành tiền'],
      rows: [
        ...services.map(s => ['Công việc', s.serCode || '', s.serName || '', s.rOType || '', s.expenseType || 'ROREPAIR', fmtMoney(s.amount)]),
        ...parts.map(p => ['Phụ tùng', p.partCode || '', p.partName || '', String(p.needQty ?? 1), p.expenseType || 'ROREPAIR', fmtMoney((Number(p.needQty) || 1) * (Number(p.unitPrice) || 0))]),
      ],
    }
  }, [roDetail, roNo])

  useVinaPageExport({
    title: `Lệnh sửa chữa ${roNo}`,
    onExportExcel: () => exportTableXlsx(buildExport()),
    onExportPdf: () => exportTablePdf(buildExport()),
  }, [buildExport, roNo])

  const advRo = async (nextStatus) => {
    try {
      const extra = nextStatus === 'PAID' ? { isCusPaymentAll: '1' } : {}
      await api.repairOrderAdvance(roNo, nextStatus, extra)
      setMsg({ ok: true, text: `Đã chuyển ${roNo} → ${nextStatus}` })
      await loadRo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const createRoFromQuote = async () => {
    try {
      await api.repairOrderCreateRo(roNo)
      setMsg({ ok: true, text: `Đã lập RO chính thức cho ${roNo}` })
      await loadRo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const branchRoStatus = async (toStatus) => {
    try {
      if (toStatus === 'REJ' && !roRejectNote.trim()) {
        setMsg({ ok: false, text: 'Vui lòng nhập lý do hủy lệnh sửa chữa.' })
        return
      }
      await api.repairOrderSetStatus(roNo, toStatus)
      setMsg({ ok: true, text: `Đã cập nhật trạng thái ${roNo} → ${toStatus}` })
      await loadRo()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  if (loading) {
    return <div className="card" style={{ padding: 28, textAlign: 'center' }}><span className="muted">Đang tải chi tiết Lệnh sửa chữa {roNo}...</span></div>
  }

  if (!roDetail) {
    return (
      <div className="card">
        <PageHeader title="Không tìm thấy Lệnh sửa chữa" subtitle={`Số RO ${roNo} không tồn tại.`} />
        <Link to="/mod/service?tab=ro" className="btn sm">← Quay lại Danh sách RO</Link>
      </div>
    )
  }

  const hdr = roDetail.ro || roDetail
  const curNo = hdr.roNo || hdr.rONo || roNo
  const curStatus = hdr.status || ''
  const curIdx = RO_FLOW.indexOf(curStatus)
  const nextStatus = curIdx >= 0 && curIdx < RO_FLOW.length - 1 ? RO_FLOW[curIdx + 1] : null
  const services = roDetail.services || []
  const parts = roDetail.parts || []
  const laborTotal = services.reduce((s, x) => s + (Number(x.amount) || 0), 0)
  const partsTotal = parts.reduce((s, x) => s + (Number(x.needQty) || 1) * (Number(x.unitPrice) || 0), 0)
  const grandTotal = roDetail.total ?? hdr.total ?? (laborTotal + partsTotal)
  const hasWarrantyLine = services.some(s => String(s.expenseType || '').toUpperCase() === 'ROWARRANTY')
  const isPaused = hdr.flagPause === '0'
  const hasLoyaltyCard = Boolean(hdr.cardNo && String(hdr.cardNo).trim())
  const hasReception = Boolean(hdr.receptionFNo && String(hdr.receptionFNo).trim())
  const canReject = !['RPRD', 'PAID', 'FNS', 'REJ'].includes(curStatus)

  const timelineEvents = [
    { stage: 'CRE/HRO', title: 'Tiếp nhận & Lập RO', actor: hdr.roCreateBy || hdr.createdBy || hdr.creator || 'CVDV', time: fmtDate(hdr.roCreateDate || hdr.createdDate || hdr.checkInDate), note: `Cấp KT ${hdr.levelOfInspection || '1'}`, state: 'done' },
    { stage: 'INGA', title: 'Vào xưởng sửa chữa', time: fmtDate(hdr.startDate), note: isPaused ? 'Đang tạm dừng (FlagPause=0)' : undefined, state: curStatus === 'INGA' ? 'active' : hdr.startDate ? 'done' : 'pending' },
    { stage: 'RPRD', title: 'Hoàn thành kỹ thuật', time: fmtDate(hdr.finishedDate), note: hdr.totalActHours ? `${hdr.totalActHours} giờ công thực tế` : undefined, state: curStatus === 'RPRD' ? 'active' : hdr.finishedDate ? 'done' : 'pending' },
    { stage: 'CEND', title: 'Kiểm tra chất lượng cuối (QC)', time: fmtDate(hdr.checkEndDate), state: curStatus === 'CEND' ? 'active' : hdr.checkEndDate ? 'done' : 'pending' },
    { stage: 'PAID', title: 'Thu ngân thanh toán', time: fmtDate(hdr.paidCreatedDate), note: hasLoyaltyCard ? `Thẻ hội viên: ${hdr.cardNo}` : undefined, state: curStatus === 'PAID' ? 'active' : hdr.paidCreatedDate ? 'done' : 'pending' },
    { stage: 'FNS', title: 'Bàn giao xe hoàn tất', time: fmtDate(hdr.actualDeliveryDate), note: hasReception ? `Phiếu tiếp nhận: ${hdr.receptionFNo}` : undefined, state: curStatus === 'FNS' ? 'done' : 'pending' },
  ]
  if (curStatus === 'REJ') {
    timelineEvents.push({ stage: 'REJ', title: 'Lệnh sửa chữa đã hủy', actor: hdr.logLUBy, time: fmtDate(hdr.rejectedAt || hdr.logLUDateTime), note: hdr.rejectNote || 'Đã hủy lệnh', state: 'danger' })
  }

  const defaultDocs = [
    {
      id: 'ro-reception',
      title: `Phiếu Tiếp nhận & Kiểm tra 4 góc xe (${hdr.licensePlate || curNo})`,
      subtitle: `VIN: ${hdr.vin || '—'} · ODO: ${hdr.km || '—'} km`,
      category: 'Ảnh tiếp nhận',
      src: makeSpecimenSvg({
        title: 'PHIẾU TIẾP NHẬN XƯỞNG DỊCH VỤ',
        subtitle: `Biển số ${hdr.licensePlate || '—'} · Cố vấn ${hdr.assistant || 'CVDV'}`,
        code: curNo,
        lines: [
          { k: 'Số Lệnh sửa chữa (RO)', v: curNo },
          { k: 'Biển số / Số khung VIN', v: `${hdr.licensePlate || '—'} / ${hdr.vin || '—'}` },
          { k: 'Khách hàng', v: hdr.cusName || '—' },
          { k: 'Số Km tiếp nhận', v: `${hdr.km || '—'} km` },
          { k: 'Hạng mục công việc / PT', v: `${services.length} công việc · ${parts.length} phụ tùng` },
          { k: 'Tổng dự toán / Quyết toán', v: fmtMoney(grandTotal) },
        ],
      }),
    },
    {
      id: 'ro-qc',
      title: 'Biên bản Nghiệm thu Kỹ thuật & Kiểm tra QC',
      subtitle: `Trạng thái hiện tại: ${curStatus}`,
      category: 'Kiểm tra QC',
      src: makeSpecimenSvg({
        title: 'BIÊN BẢN KIỂM TRA CHẤT LƯỢNG CUỐI (QC)',
        subtitle: `Đại lý ${hdr.dealerCode || '—'} · Bảo dưỡng / Sửa chữa xưởng`,
        code: curStatus || 'HRO',
        accent: '#0369a1',
        lines: [
          { k: 'Tổng tiền công dịch vụ', v: fmtMoney(laborTotal) },
          { k: 'Tổng tiền phụ tùng', v: fmtMoney(partsTotal) },
          { k: 'Hạng mục bảo hành', v: hasWarrantyLine ? 'Có (nộp BH <= 7 ngày)' : 'Không' },
          { k: 'Thẻ hội viên đối trừ', v: hasLoyaltyCard ? hdr.cardNo : 'Không áp dụng' },
          { k: 'Phiếu tiếp nhận gắn kèm', v: hasReception ? hdr.receptionFNo : 'Tiếp nhận trực tiếp' },
          { k: 'Tổng thanh toán', v: fmtMoney(grandTotal) },
        ],
      }),
    },
  ]

  return (
    <DetailShell
      backTo="/mod/service?tab=ro"
      backLabel="Quay lại Danh sách Lệnh sửa chữa (RO)"
      title={`Lệnh sửa chữa Xưởng: ${curNo}`}
      subtitle={`Biển số ${hdr.licensePlate || '—'} · VIN ${hdr.vin || '—'} · Khách hàng ${hdr.cusName || '—'}`}
      badges={<><StatusBadge value={curStatus} />{hasWarrantyLine && <span className="badge warning">Có hạng mục Bảo hành</span>}</>}
      msg={msg}
      onClearMsg={() => setMsg(null)}
      actions={
        <>
          {(curStatus === 'CRE' || curStatus === 'PRT') && (
            <button type="button" className="btn sm success" onClick={createRoFromQuote}>Tạo RO chính thức</button>
          )}
          {nextStatus && (
            <button type="button" className="btn sm success" onClick={() => advRo(nextStatus)}>
              Chuyển → {RO_STEP_NAMES[nextStatus] || nextStatus}
            </button>
          )}
          {canReject && curStatus !== 'W4P' && (
            <button type="button" className="btn sm warning" onClick={() => branchRoStatus('W4P')}>Chờ phụ tùng</button>
          )}
          {canReject && curStatus === 'W4P' && (
            <button type="button" className="btn sm" onClick={() => branchRoStatus('HPA')}>Đã có phụ tùng</button>
          )}
        </>
      }
      activeTab={tab}
      onTabChange={setTab}
      tabs={[
        { key: 'overview', label: '1. Hồ sơ Xe & Điều phối RO' },
        { key: 'work', label: '2. Công việc & Phụ tùng', count: services.length + parts.length },
        { key: 'timeline', label: '3. Tiến trình Xưởng 6 bước' },
        { key: 'attachments', label: '4. Ảnh hiện trường & QC', count: defaultDocs.length },
      ]}
    >
      {tab === 'overview' && (
        <>
          <KpiStrip items={[
            { label: 'Tiền công dịch vụ', value: fmtMoney(laborTotal), sub: `${services.length} hạng mục công việc` },
            { label: 'Tiền phụ tùng / vật tư', value: fmtMoney(partsTotal), sub: `${parts.length} mã phụ tùng` },
            { label: 'Tổng cộng Lệnh RO', value: fmtMoney(grandTotal), color: 'var(--brand)', mono: true },
            { label: 'Số Km / Cấp KT', value: `${hdr.km || '—'} km`, sub: `Cấp kiểm tra ${hdr.levelOfInspection || '1'} · CVDV ${hdr.assistant || '—'}` },
          ]} />
          <div className="card">
            <WorkflowStepper
              steps={['Tiếp nhận (HRO)', 'Vào xưởng (INGA)', 'Sửa xong (RPRD)', 'Kiểm tra (CEND)', 'Thanh toán (PAID)', 'Hoàn tất (FNS)']}
              currentIdx={Math.max(0, curIdx)}
            />
            <div className={`guard-box ${isPaused ? 'danger' : 'ok'}`}>
              <b>Kiểm soát Quy trình Xưởng (RO Guardrails):</b>{' '}
              {isPaused ? 'RO đang TẠM DỪNG (FlagPause=0) — chặn chuyển sang Sửa xong (RPRD). ' : 'Trạng thái xưởng bình thường. '}
              {hasLoyaltyCard && `Có thẻ hội viên ${hdr.cardNo} (cần đối trừ hội viên trước khi PAID). `}
              {hasReception && `Gắn phiếu tiếp nhận ${hdr.receptionFNo} (yêu cầu trạng thái Giao xe 'A' trước khi FNS). `}
              {hasWarrantyLine && 'Có hạng mục ROWARRANTY — lưu ý hạn nộp hồ sơ bảo hành <= 7 ngày sau RPRD. '}
              {!canReject && 'Lệnh đã hoàn thành sửa chữa/thanh toán — khóa chức năng hủy lệnh.'}
            </div>
            <div className="dl" style={{ marginTop: 12 }}>
              <div className="dl-item"><span className="k">Số RO</span><span className="v mono">{curNo}</span></div>
              <div className="dl-item"><span className="k">Biển số</span><span className="v">{hdr.licensePlate || '—'}</span></div>
              <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{hdr.vin || '—'}</span></div>
              <div className="dl-item"><span className="k">Khách hàng</span><span className="v">{hdr.cusName || '—'}</span></div>
              <div className="dl-item"><span className="k">Đại lý</span><span className="v">{hdr.dealerCode || '—'}</span></div>
              <div className="dl-item"><span className="k">Số Km</span><span className="v">{hdr.km || '—'}</span></div>
              <div className="dl-item"><span className="k">Cố vấn DV</span><span className="v">{hdr.assistant || '—'}</span></div>
              <div className="dl-item"><span className="k">Yêu cầu khách hàng</span><span className="v">{hdr.cusRequest || '—'}</span></div>
              <div className="dl-item"><span className="k">Tổng tiền</span><span className="v"><b>{fmtMoney(grandTotal)}</b></span></div>
              <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={curStatus} /></span></div>
            </div>
            {canReject && (
              <div className="card" style={{ background: '#fef2f2', borderColor: '#fecaca', marginTop: 14, marginBottom: 0 }}>
                <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                  <input
                    style={{ minWidth: 240, flex: 1 }}
                    placeholder="Nhập lý do hủy lệnh sửa chữa..."
                    value={roRejectNote}
                    onChange={e => setRoRejectNote(e.target.value)}
                  />
                  <button type="button" className="btn sm danger" onClick={() => branchRoStatus('REJ')}>Xác nhận Hủy lệnh RO</button>
                </div>
              </div>
            )}
          </div>
        </>
      )}

      {tab === 'work' && (
        <div style={{ display: 'grid', gap: 14 }}>
          <div className="card">
            <div className="section-h">
              <span>Hạng mục Công việc Dịch vụ ({services.length})</span>
              <strong>Tổng tiền công: {fmtMoney(laborTotal)}</strong>
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Mã CV</th><th>Tên công việc</th><th>Kỹ thuật viên</th><th>Loại RO</th><th>Chi phí</th><th className="right">Tiền công</th></tr></thead>
                <tbody>
                  {services.map((s, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{s.serCode}</b></td>
                      <td>{s.serName || '—'}</td>
                      <td>{s.engineer || '—'}</td>
                      <td>{s.rOType || '—'}</td>
                      <td><span className={`badge ${String(s.expenseType || '').toUpperCase() === 'ROWARRANTY' ? 'warning' : 'info'}`}>{s.expenseType || 'ROREPAIR'}</span></td>
                      <td className="right"><b>{fmtMoney(s.amount)}</b></td>
                    </tr>
                  ))}
                  {services.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có hạng mục công việc.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <div className="section-h">
              <span>Phụ tùng &amp; Vật tư xuất xưởng ({parts.length})</span>
              <strong>Tổng phụ tùng: {fmtMoney(partsTotal)}</strong>
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Mã PT</th><th>Tên phụ tùng</th><th>ĐVT</th><th>Số lượng</th><th className="right">Đơn giá</th><th className="right">Thành tiền</th></tr></thead>
                <tbody>
                  {parts.map((p, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{p.partCode}</b></td>
                      <td>{p.partName || '—'}</td>
                      <td>{p.unit || 'Cái'}</td>
                      <td>{p.needQty ?? 1}</td>
                      <td className="right">{fmtMoney(p.unitPrice)}</td>
                      <td className="right"><b>{fmtMoney((Number(p.needQty) || 1) * (Number(p.unitPrice) || 0))}</b></td>
                    </tr>
                  ))}
                  {parts.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có phụ tùng xuất kèm.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      {tab === 'timeline' && (
        <div className="card">
          <div className="section-h"><span>Lịch sử Trạng thái Xưởng (6 giai đoạn)</span></div>
          <StatusTimeline events={timelineEvents} />
        </div>
      )}

      {tab === 'attachments' && (
        <AttachmentsGalleryTab storageKey={`ro_${curNo}`} defaultDocs={defaultDocs} ownerType="htc-ro" ownerId={curNo} />
      )}
    </DetailShell>
  )
}

/* ============================================================================
 * 3. WARRANTY FULL-PAGE DETAIL: /mod/warranty/:kind/:code  (kind = claim | report)
 * ============================================================================ */
export function HtcWarrantyDetailPage() {
  const { kind = 'claim', code: rawCode = '' } = useParams()
  const code = decodeURIComponent(rawCode || '')
  const [tab, setTab] = useState('overview')
  const [loading, setLoading] = useState(true)
  const [msg, setMsg] = useState(null)
  const [record, setRecord] = useState(null)

  const loadData = useCallback(async () => {
    setLoading(true)
    try {
      if (!(await isAuthenticated())) { setLoading(false); return }
      if (kind === 'claim') {
        const r = await api.wclaims({})
        const found = (r.items || []).find(x => String(x.claimNo) === code)
        setRecord(found || null)
      } else {
        const r = await api.warrantyReportsHtc({})
        const found = (r.items || []).find(x => [x.rowNo, x.htcrowNo, x.rowid, x.warrantyReportNo, x.claimNo, x.id].some(v => v != null && String(v) === code))
        setRecord(found || null)
      }
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được hồ sơ Bảo hành.' })
    } finally {
      setLoading(false)
    }
  }, [kind, code])

  useEffect(() => {
    setTab('overview')
    loadData()
  }, [loadData])

  const doClaimAct = async (act) => {
    try {
      await api.wclaimAction(code, act)
      setMsg({ ok: true, text: `Đã cập nhật yêu cầu bảo hành ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const buildExport = useCallback(() => {
    const vinVal = record?.frameNo || record?.vin || '—'
    const statusVal = record?.warrantyStatus || record?.status || record?.claimStatus || '—'
    const errVal = record?.errorCode || record?.naturalCode || record?.causeCode || record?.partCodeError || '—'
    return {
      title: kind === 'claim' ? `Yêu cầu Bảo hành ${code}` : `Báo cáo Bảo hành HTC ${code}`,
      subtitle: `VIN ${vinVal} · Đại lý ${record?.dealerCode || '—'}`,
      sheetName: 'ChiTiet_BaoHanh',
      columns: ['Hạng mục', 'Giá trị'],
      rows: [
        ['Mã hồ sơ', code],
        ['Số khung VIN', vinVal],
        ['Đại lý', record?.dealerCode || '—'],
        ['Mã lỗi', errVal],
        ['Tiền phụ tùng', fmtMoney(record?.partsCost)],
        ['Tiền nhân công', fmtMoney(record?.laborCost)],
        ['Tổng chi phí', fmtMoney(record?.total ?? record?.totalAmount)],
        ['Trạng thái', statusVal],
      ],
    }
  }, [kind, code, record])

  useVinaPageExport({
    title: `Chi tiết Bảo hành ${code}`,
    onExportExcel: () => exportTableXlsx(buildExport()),
    onExportPdf: () => exportTablePdf(buildExport()),
  }, [buildExport, code])

  if (loading) {
    return <div className="card" style={{ padding: 28, textAlign: 'center' }}><span className="muted">Đang tải hồ sơ Bảo hành {code}...</span></div>
  }

  if (!record) {
    return (
      <div className="card">
        <PageHeader title="Không tìm thấy hồ sơ Bảo hành" subtitle={`Mã ${code} không có trong danh sách.`} />
        <Link to={`/mod/warranty?tab=${kind === 'report' ? 'reports' : 'claims'}`} className="btn sm">← Quay lại Phân hệ Bảo hành</Link>
      </div>
    )
  }

  const status = record.warrantyStatus || record.status || record.claimStatus || ''
  const vinVal = record.frameNo || record.vin || ''
  const errorCodeVal = record.errorCode || record.naturalCode || record.causeCode || record.partCodeError || ''
  const totalVal = record.total ?? record.totalAmount ?? ((Number(record.partsCost) || 0) + (Number(record.laborCost) || 0))
  const defaultDocs = [
    {
      id: 'war-photo-1',
      title: `Ảnh tem Số khung VIN & Chi tiết lỗi (${errorCodeVal || code})`,
      subtitle: `VIN: ${vinVal || '—'} · Đại lý ${record.dealerCode || '—'}`,
      category: 'Ảnh hiện trạng lỗi',
      src: makeSpecimenSvg({
        title: 'HỒ SƠ THẨM ĐỊNH BẢO HÀNH XE',
        subtitle: `Mã lỗi ${errorCodeVal || '—'} · Đại lý ${record.dealerCode || '—'}`,
        code,
        accent: '#b45309',
        lines: [
          { k: 'Số hồ sơ bảo hành', v: code },
          { k: 'Số khung VIN', v: vinVal || '—' },
          { k: 'Mã lỗi kỹ thuật', v: errorCodeVal || '—' },
          { k: 'Chi phí phụ tùng', v: fmtMoney(record.partsCost) },
          { k: 'Chi phí nhân công', v: fmtMoney(record.laborCost) },
          { k: 'Tổng đề nghị quyết toán', v: fmtMoney(totalVal) },
        ],
      }),
    },
    {
      id: 'war-photo-2',
      title: 'Ảnh phụ tùng thay thế & Tem bảo hành chính hãng',
      subtitle: `Trạng thái thẩm định: ${status || 'Submitted'}`,
      category: 'Ảnh phụ tùng',
      src: makeSpecimenSvg({
        title: 'CHỨNG TỪ PHỤ TÙNG & QUYẾT TOÁN BH',
        subtitle: 'Kiểm định Hãng HTC · Đối chiếu điều kiện bảo hành',
        code: vinVal || code,
        lines: [
          { k: 'Kiểm tra hạn nộp hồ sơ', v: 'Đạt chuẩn (<= 7 ngày sau RPRD)' },
          { k: 'Đối chiếu bảo hành VIN', v: 'Còn hiệu lực bảo hành' },
          { k: 'Trạng thái duyệt', v: status || '—' },
          { k: 'Ngày lập / gửi', v: fmtDate(record.createdDate || record.reportDate) },
          { k: 'Tổng tiền quyết toán', v: fmtMoney(totalVal) },
        ],
      }),
    },
  ]

  return (
    <DetailShell
      backTo={`/mod/warranty?tab=${kind === 'report' ? 'reports' : 'claims'}`}
      backLabel={kind === 'report' ? 'Quay lại Báo cáo Bảo hành HTC' : 'Quay lại Danh sách Yêu cầu Bảo hành'}
      title={kind === 'report' ? `Báo cáo Bảo hành HTC: ${code}` : `Yêu cầu Bảo hành: ${code}`}
      subtitle={`VIN ${vinVal || '—'} · Đại lý ${record.dealerCode || '—'} · Mã lỗi ${errorCodeVal || '—'}`}
      badges={<StatusBadge value={status} />}
      msg={msg}
      onClearMsg={() => setMsg(null)}
      actions={
        kind === 'claim' ? (
          <>
            {status === 'Submitted' && (
              <>
                <button type="button" className="btn sm success" onClick={() => doClaimAct('approve')}>Duyệt yêu cầu</button>
                <button type="button" className="btn sm danger" onClick={() => doClaimAct('reject')}>Từ chối</button>
              </>
            )}
            {status === 'Approved' && (
              <button type="button" className="btn sm success" onClick={() => doClaimAct('pay')}>Quyết toán chi phí</button>
            )}
          </>
        ) : null
      }
      activeTab={tab}
      onTabChange={setTab}
      tabs={[
        { key: 'overview', label: '1. Hồ sơ & Thẩm định' },
        { key: 'costs', label: '2. Chi tiết Chi phí PT & Nhân công' },
        { key: 'timeline', label: '3. Tiến trình Xử lý & SLA' },
        { key: 'attachments', label: '4. Ảnh lỗi & Chứng từ Zoom', count: defaultDocs.length },
      ]}
    >
      {tab === 'overview' && (
        <>
          <KpiStrip items={[
            { label: 'Tiền phụ tùng', value: fmtMoney(record.partsCost) },
            { label: 'Tiền nhân công', value: fmtMoney(record.laborCost) },
            { label: 'Tổng chi phí bảo hành', value: fmtMoney(totalVal), color: 'var(--brand)', mono: true },
            { label: 'Mã lỗi / VIN', value: errorCodeVal || '—', sub: vinVal || '—', mono: true },
          ]} />
          <div className="card">
            <WorkflowStepper
              steps={['Gửi yêu cầu', 'HTC thẩm định & duyệt', 'Quyết toán chi phí']}
              currentIdx={status === 'Paid' ? 2 : status === 'Approved' ? 1 : 0}
            />
            <div className="dl" style={{ marginTop: 12 }}>
              <div className="dl-item"><span className="k">Số hồ sơ</span><span className="v mono">{code}</span></div>
              <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{vinVal || '—'}</span></div>
              <div className="dl-item"><span className="k">Đại lý</span><span className="v">{record.dealerCode || '—'}</span></div>
              <div className="dl-item"><span className="k">Mã lỗi</span><span className="v">{errorCodeVal || '—'}</span></div>
              <div className="dl-item"><span className="k">Ngày gửi</span><span className="v">{fmtDate(record.createdDate || record.reportDate)}</span></div>
              <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={status} /></span></div>
            </div>
          </div>
        </>
      )}

      {tab === 'costs' && (
        <div className="card">
          <div className="section-h"><span>Bảng kê chi phí đề nghị Bảo hành</span></div>
          <div className="table-wrap">
            <table data-no-row-detail="true">
              <thead><tr><th>Hạng mục chi phí</th><th>Căn cứ / Mã lỗi</th><th>Tỉ trọng</th><th className="right">Số tiền đề nghị</th></tr></thead>
              <tbody>
                <tr>
                  <td><b>Phụ tùng bảo hành thay thế</b></td>
                  <td className="mono">{record.errorCode || 'ERR-01'}</td>
                  <td>{totalVal > 0 ? `${Math.round(((Number(record.partsCost) || 0) / totalVal) * 100)}%` : '—'}</td>
                  <td className="right">{fmtMoney(record.partsCost)}</td>
                </tr>
                <tr>
                  <td><b>Nhân công tháo lắp &amp; chẩn đoán</b></td>
                  <td className="mono">{record.vin || '—'}</td>
                  <td>{totalVal > 0 ? `${Math.round(((Number(record.laborCost) || 0) / totalVal) * 100)}%` : '—'}</td>
                  <td className="right">{fmtMoney(record.laborCost)}</td>
                </tr>
                <tr style={{ background: '#f8fafc' }}>
                  <td colSpan={3}><b>Tổng cộng chi phí quyết toán</b></td>
                  <td className="right"><b style={{ color: 'var(--brand)' }}>{fmtMoney(totalVal)}</b></td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'timeline' && (
        <div className="card">
          <StatusTimeline
            events={[
              { stage: 'Submitted', title: 'Đại lý gửi yêu cầu bảo hành', time: fmtDate(record.createdDate || record.reportDate), note: `Mã lỗi: ${record.errorCode || '—'} · VIN: ${record.vin || '—'}`, state: 'done' },
              { stage: status === 'Rejected' ? 'Rejected' : 'Approved', title: status === 'Rejected' ? 'Từ chối bảo hành' : 'HTC thẩm định & phê duyệt', state: status === 'Rejected' ? 'danger' : (status === 'Approved' || status === 'Paid' ? 'done' : 'active') },
              { stage: 'Paid', title: 'Quyết toán chi phí PT & Nhân công', note: fmtMoney(totalVal), state: status === 'Paid' ? 'done' : (status === 'Approved' ? 'active' : 'pending') },
            ]}
          />
        </div>
      )}

      {tab === 'attachments' && (
        <AttachmentsGalleryTab storageKey={`war_${kind}_${code}`} defaultDocs={defaultDocs} ownerType="htc-warranty" ownerId={code} />
      )}
    </DetailShell>
  )
}

/* ============================================================================
 * 4. FINANCE FULL-PAGE DETAIL: /mod/finance/:kind/:code  (kind = pm | grt | mort | vat)
 * ============================================================================ */
export function HtcFinanceDetailPage() {
  const { kind = 'pm', code: rawCode = '' } = useParams()
  const code = decodeURIComponent(rawCode || '')
  const nav = useNavigate()
  const [tab, setTab] = useState('overview')
  const [loading, setLoading] = useState(true)
  const [msg, setMsg] = useState(null)

  const [pmDetail, setPmDetail] = useState(null)
  const [pmAccountingNo, setPmAccountingNo] = useState('')
  const [pmEndDate, setPmEndDate] = useState(todayIso())

  const [grtDetail, setGrtDetail] = useState(null)
  const [grtTermActual, setGrtTermActual] = useState(45)
  const [grtRejectReason, setGrtRejectReason] = useState('')
  const [grtExtendDate, setGrtExtendDate] = useState(addDaysIso(30))

  const [mortDetail, setMortDetail] = useState(null)
  const [relatedMorts, setRelatedMorts] = useState([])

  const [vatDetail, setVatDetail] = useState(null)
  const [vatAssignNo, setVatAssignNo] = useState({ htcInvoiceNo: '', htcInvoiceDate: todayIso() })
  const [vatReason, setVatReason] = useState('')

  const loadData = useCallback(async () => {
    setLoading(true)
    try {
      if (!(await isAuthenticated())) { setLoading(false); return }
      if (kind === 'pm') {
        const [list, d] = await Promise.all([
          api.bankPms({}).catch(() => ({ items: [] })),
          api.bankPmCars(code),
        ])
        const hdr = (list.items || []).find(x => x.paymentNo === code) || { paymentNo: code }
        setPmAccountingNo(hdr.accountingRecordNo || '')
        setPmEndDate(hdr.paymentEndDate ? String(hdr.paymentEndDate).slice(0, 10) : todayIso())
        setPmDetail({ header: hdr, cars: d.cars || d.items || [] })
      } else if (kind === 'grt') {
        const [list, d] = await Promise.all([
          api.bankGrts({}).catch(() => ({ items: [] })),
          api.bankGrtCars(code),
        ])
        const hdr = (list.items || []).find(x => x.guaranteeNo === code) || {}
        const merged = { ...hdr, ...d, guaranteeNo: d.guaranteeNo || hdr.guaranteeNo || code }
        setGrtTermActual(Number(merged.termActual || merged.term || 45))
        setGrtRejectReason('')
        setGrtExtendDate(merged.dateExpired ? String(merged.dateExpired).slice(0, 10) : addDaysIso(30))
        setGrtDetail({ header: merged, cars: d.cars || d.items || [] })
      } else if (kind === 'mort') {
        const list = await api.bankMortages({})
        const items = list.items || []
        const found = items.find(x => x.vin === code) || null
        setMortDetail(found)
        if (found) {
          setRelatedMorts(items.filter(x => x.dealerCode === found.dealerCode || (x.mortageBankCode || x.bankCode) === (found.mortageBankCode || found.bankCode)))
        } else {
          setRelatedMorts(items.slice(0, 20))
        }
      } else if (kind === 'vat') {
        const [list, d] = await Promise.all([
          api.vatInvoices({}).catch(() => ({ items: [] })),
          api.vatInvoiceCars(code),
        ])
        const hdr = (list.items || []).find(x => x.htcInvoiceCode === code) || {}
        const merged = { ...hdr, ...d, htcInvoiceCode: d.htcInvoiceCode || hdr.htcInvoiceCode || code }
        setVatReason('')
        setVatAssignNo({ htcInvoiceNo: merged.htcInvoiceNo || '', htcInvoiceDate: todayIso() })
        setVatDetail({ header: merged, cars: d.cars || [] })
      }
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được chứng từ Tài chính.' })
    } finally {
      setLoading(false)
    }
  }, [kind, code])

  useEffect(() => {
    setTab('overview')
    loadData()
  }, [loadData])

  const buildExport = useCallback(() => {
    if (kind === 'pm' && pmDetail) {
      return {
        title: `Phiếu Thanh toán NH ${code}`,
        subtitle: `Đại lý ${pmDetail.header?.dealerCode || '—'} · Tổng ${fmtMoney(pmDetail.header?.totalAmount)}`,
        sheetName: 'ChiTiet_PM',
        columns: ['CarId / VIN', 'Số HĐ ĐL', 'Số BL', 'Số tiền'],
        rows: (pmDetail.cars || []).map(c => [c.carId || c.vin || '', c.dlrCtrNo || '—', c.guaranteeNo || '—', fmtMoney(c.amount || c.amountCurrent)]),
      }
    }
    if (kind === 'grt' && grtDetail) {
      return {
        title: `Thư Bảo lãnh NH ${code}`,
        subtitle: `Đại lý ${grtDetail.header?.dealerCode || '—'} · NH ${grtDetail.header?.bankCode || '—'}`,
        sheetName: 'ChiTiet_BL',
        columns: ['VIN', 'Giá trị BL', '% BL', 'Hết hạn VIN', 'Trạng thái'],
        rows: (grtDetail.cars || []).map(c => [c.vin || c.vIN || '', fmtMoney(c.grtValue), `${c.grtPercent ?? 0}%`, fmtDate(c.dateExpired), c.guaranteeDetailStatus || 'P']),
      }
    }
    if (kind === 'mort' && mortDetail) {
      return {
        title: `Hồ sơ Thế chấp & Danh sách xe liên quan (${code})`,
        subtitle: `Đại lý ${mortDetail.dealerCode || '—'} · NH ${mortDetail.mortageBankCode || mortDetail.bankCode || '—'}`,
        sheetName: 'ChiTiet_TheChap',
        columns: ['VIN', 'Đại lý', 'Model', 'NH thế chấp', 'Loại BL', 'Trạng thái'],
        rows: relatedMorts.map(m => [m.vin || '', m.dealerCode || '', m.modelCode || '', m.mortageBankCode || m.bankCode || '', m.guaranteeType || '', m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp']),
      }
    }
    return {
      title: `Hóa đơn VAT HTC ${code}`,
      subtitle: `Đại lý ${vatDetail?.header?.dealerCode || '—'} · Số HĐ ${vatDetail?.header?.htcInvoiceNo || 'Chưa gán'}`,
      sheetName: 'ChiTiet_VAT',
      columns: ['VIN', 'Model', 'Spec', 'Số máy', 'Đơn giá HTC', 'Trạng thái'],
      rows: (vatDetail?.cars || []).map(c => [c.vin || c.vIN || '', c.modelCode || '', c.specCode || '', c.engineNo || '', fmtMoney(c.htcUnitPrice), c.htcStatusDetail || 'P']),
    }
  }, [kind, code, pmDetail, grtDetail, mortDetail, relatedMorts, vatDetail])

  useVinaPageExport({
    title: `Tài chính ${kind.toUpperCase()} ${code}`,
    onExportExcel: () => exportTableXlsx(buildExport()),
    onExportPdf: () => exportTablePdf(buildExport()),
  }, [buildExport, kind, code])

  const doPmAct = async (act, body = {}) => {
    try {
      await api.bankPmAction(code, act, body)
      setMsg({ ok: true, text: `Đã cập nhật phiếu thanh toán ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doGrtAct = async (act, custom = {}) => {
    const gh = grtDetail?.header || {}
    try {
      if (act === 'approve') {
        const regTerm = Number(gh.term || 0)
        const actTerm = Number(custom.termActualQ ?? gh.termActual ?? gh.term ?? 45)
        if (regTerm < 3) { setMsg({ ok: false, text: `Guardrail: Kỳ hạn đăng ký phải >= 3 ngày (đang là ${regTerm}).` }); return }
        if (actTerm < 3) { setMsg({ ok: false, text: `Guardrail: Kỳ hạn thực tế phải >= 3 ngày (đang là ${actTerm}).` }); return }
      }
      if (act === 'reject' && custom.requireReason && !String(custom.remark || '').trim()) {
        setMsg({ ok: false, text: 'Vui lòng nhập lý do từ chối Bảo lãnh trước khi xác nhận.' })
        return
      }
      const params = act === 'approve'
        ? { termActualQ: Number(custom.termActualQ ?? gh.termActual ?? gh.term ?? 45) }
        : act === 'reject' && custom.remark ? { remark: String(custom.remark).trim() } : {}
      await api.bankGrtAction(code, act, params)
      setMsg({ ok: true, text: `Đã cập nhật bảo lãnh ${code} (${act}).` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const extendGrtExpiry = async () => {
    const vins = (grtDetail?.cars || []).map(c => c.vin || c.vIN).filter(Boolean)
    if (vins.length === 0) { setMsg({ ok: false, text: 'Bảo lãnh chưa có danh sách VIN để gia hạn.' }); return }
    try {
      await api.bankGrtEditExpiry(code, { lines: vins.map(vin => ({ vin, dateExpired: grtExtendDate })) })
      setMsg({ ok: true, text: `Đã gia hạn ngày hết hạn BL ${code} đến ${fmtDate(grtExtendDate)} (${vins.length} xe).` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const toggleMort = async (vin) => {
    try {
      await api.bankMortageToggle(vin)
      setMsg({ ok: true, text: `Đã đổi trạng thái thế chấp xe ${vin}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doVatAct = async (act, body = null) => {
    try {
      if (act === 'reject' || act === 'unapprove') {
        const reasonText = encodeURIComponent(vatReason.trim() || 'Cập nhật trạng thái hóa đơn')
        await api.vatInvoiceAction(code, `${act}?reason=${reasonText}`, undefined)
      } else {
        await api.vatInvoiceAction(code, act, body)
      }
      setMsg({ ok: true, text: `Đã cập nhật Hóa đơn VAT ${code}.` })
      await loadData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  if (loading) {
    return <div className="card" style={{ padding: 28, textAlign: 'center' }}><span className="muted">Đang tải chứng từ Tài chính {kind.toUpperCase()} {code}...</span></div>
  }

  const backTab = ['pm', 'grt', 'mort', 'vat'].includes(kind) ? kind : 'pm'

  if (kind === 'pm' && pmDetail) {
    const h = pmDetail.header || {}
    const cars = pmDetail.cars || []
    const defaultDocs = [
      {
        id: 'pm-unc',
        title: `Ủy nhiệm chi & Chứng từ Thanh toán ${h.paymentNo || code}`,
        subtitle: `NH nhận: ${h.bankCodeReceive || '—'} · ${fmtMoney(h.totalAmount)}`,
        category: 'Chứng từ NH',
        src: makeSpecimenSvg({
          title: 'PHIẾU THANH TOÁN NGÂN HÀNG (PM)',
          subtitle: `Đại lý ${h.dealerCode || '—'} · NH nhận ${h.bankCodeReceive || '—'}`,
          code: h.paymentNo || code,
          lines: [
            { k: 'Số phiếu thanh toán', v: h.paymentNo || code },
            { k: 'Đại lý thanh toán', v: h.dealerCode || '—' },
            { k: 'Ngân hàng nhận', v: h.bankCodeReceive || '—' },
            { k: 'Số xe thanh toán', v: `${cars.length} xe` },
            { k: 'Tổng số tiền', v: fmtMoney(h.totalAmount) },
            { k: 'Trạng thái', v: h.pmtBakingStatus === '1' ? 'Đã đẩy NH' : (h.paymentStatus || 'P') },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/finance?tab=pm"
        backLabel="Quay lại Thanh toán Ngân hàng"
        title={`Phiếu Thanh toán Ngân hàng: ${h.paymentNo || code}`}
        subtitle={`Đại lý ${h.dealerCode || '—'} · Ngân hàng nhận ${h.bankCodeReceive || '—'}`}
        badges={<><StatusBadge value={h.paymentStatus} />{h.pmtBakingStatus === '1' && <span className="badge info">Đã đẩy NH</span>}</>}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          h.paymentStatus === 'P' ? (
            <>
              <button type="button" className="btn sm success" onClick={() => doPmAct('approve')}>Duyệt phiếu TT</button>
              <button type="button" className="btn sm danger" onClick={() => doPmAct('reject')}>Từ chối</button>
            </>
          ) : null
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ & Xác nhận NH' },
          { key: 'cars', label: '2. Danh sách Xe thanh toán', count: cars.length },
          { key: 'timeline', label: '3. Tiến trình Đối soát NH' },
          { key: 'attachments', label: '4. Ủy nhiệm chi & Sao kê', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số Phiếu TT', value: h.paymentNo || code, mono: true },
              { label: 'Đại lý / NH nhận', value: `${h.dealerCode || '—'} · ${h.bankCodeReceive || '—'}` },
              { label: 'Số xe đối trừ', value: `${cars.length} xe` },
              { label: 'Tổng tiền thanh toán', value: fmtMoney(h.totalAmount), color: 'var(--brand)', mono: true },
            ]} />
            <div className="card">
              <WorkflowStepper
                steps={['Khởi tạo (P)', 'Đã duyệt (A)', 'Đã xác nhận / Đẩy NH']}
                currentIdx={h.pmtBakingStatus === '1' ? 2 : h.paymentStatus === 'A' ? 1 : 0}
              />
              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số phiếu TT</span><span className="v mono">{h.paymentNo || code}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{h.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">NH Nhận</span><span className="v">{h.bankCodeReceive || '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v"><b>{fmtMoney(h.totalAmount)}</b></span></div>
                <div className="dl-item"><span className="k">Ngày tạo</span><span className="v">{fmtDate(h.createdDate || h.createdAt)}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={h.paymentStatus} /></span></div>
              </div>
              {h.paymentStatus === 'A' && h.pmtBakingStatus !== '1' && (
                <div className="card" style={{ background: '#f8fafc', marginTop: 14, marginBottom: 0 }}>
                  <div className="section-h"><span>Xác nhận Chứng từ Kế toán &amp; Đẩy Ngân hàng</span></div>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <input
                      style={{ minWidth: 220 }}
                      placeholder="Số CT kế toán (>= 5 ký tự) *"
                      value={pmAccountingNo}
                      onChange={e => setPmAccountingNo(e.target.value)}
                    />
                    <input type="date" style={{ width: 165 }} value={pmEndDate} onChange={e => setPmEndDate(e.target.value)} />
                    <button
                      type="button"
                      className="btn sm success"
                      onClick={() => {
                        if (pmAccountingNo.trim().length < 5) {
                          setMsg({ ok: false, text: 'Số chứng từ kế toán phải có tối thiểu 5 ký tự.' })
                          return
                        }
                        doPmAct('confirm', { accountingRecordNo: pmAccountingNo.trim(), paymentEndDate: pmEndDate || null })
                      }}
                    >
                      Xác nhận đẩy Ngân hàng
                    </button>
                  </div>
                </div>
              )}
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h"><span>Danh sách xe gắn Phiếu thanh toán ({cars.length} xe)</span></div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>CarId / VIN</th><th>Số HĐ ĐL</th><th>Số Bảo lãnh</th><th className="right">Số tiền thanh toán</th></tr></thead>
                <tbody>
                  {cars.map((c, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{c.carId || c.vin}</b></td>
                      <td className="mono">{c.dlrCtrNo || '—'}</td>
                      <td className="mono">{c.guaranteeNo || '—'}</td>
                      <td className="right"><b>{fmtMoney(c.amount || c.amountCurrent)}</b></td>
                    </tr>
                  ))}
                  {cars.length === 0 && <tr><td colSpan={4} className="muted center">Chưa có danh sách xe.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: 'P', title: 'Khởi tạo Phiếu Thanh toán (P)', time: fmtDate(h.createdDate || h.createdAt), state: 'done' },
              { stage: 'A', title: 'Duyệt Phiếu Thanh toán (A)', state: h.paymentStatus === 'R' ? 'danger' : h.paymentStatus === 'A' ? 'done' : 'active' },
              { stage: 'BANK', title: 'Xác nhận & Đẩy Ngân hàng đối soát', state: h.pmtBakingStatus === '1' ? 'done' : h.paymentStatus === 'A' ? 'active' : 'pending' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`pm_${h.paymentNo || code}`} defaultDocs={defaultDocs} ownerType="htc-pm" ownerId={h.paymentNo || code} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'grt' && grtDetail) {
    const gh = grtDetail.header || {}
    const cars = grtDetail.cars || []
    const isPending = gh.status === 'P'
    const isApproved = gh.status === 'A'
    const isSettled = gh.flagSettled === '1'
    const leftDays = isSettled ? null : daysUntil(gh.dateExpired)
    const derivedWarning = Math.max(0, Number(grtTermActual || 0) - 3)
    const termInvalid = Number(gh.term || 0) < 3 || Number(grtTermActual || 0) < 3

    const defaultDocs = [
      {
        id: 'grt-letter',
        title: `Bản scan Thư Bảo lãnh Ngân hàng ${gh.guaranteeNo || code}`,
        subtitle: `NH ${gh.bankCode || '—'} · Số BL NH ${gh.bankGuaranteeNo || '—'} · Hết hạn ${fmtDate(gh.dateExpired)}`,
        category: 'Thư bảo lãnh',
        src: makeSpecimenSvg({
          title: 'THƯ BẢO LÃNH NGÂN HÀNG (BL / LC)',
          subtitle: `Ngân hàng ${gh.bankCode || '—'} · Đại lý ${gh.dealerCode || '—'}`,
          code: gh.guaranteeNo || code,
          lines: [
            { k: 'Số Bảo lãnh nội bộ / NH', v: `${gh.guaranteeNo || code} / ${gh.bankGuaranteeNo || '—'}` },
            { k: 'Loại bảo lãnh', v: gh.guaranteeType || 'BL' },
            { k: 'Kỳ hạn ĐK / Thực tế', v: `${gh.term || 0} ngày / ${gh.termActual || grtTermActual} ngày` },
            { k: 'Hiệu lực', v: `${fmtDate(gh.dateOpen)} → ${fmtDate(gh.dateExpired)}` },
            { k: 'Số xe bảo lãnh', v: `${cars.length} xe` },
            { k: 'Tổng giá trị bảo lãnh', v: fmtMoney(gh.totalAmount) },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/finance?tab=grt"
        backLabel="Quay lại Bảo lãnh Ngân hàng"
        title={`Thư Bảo lãnh Ngân hàng: ${gh.guaranteeNo || code}`}
        subtitle={`Đại lý ${gh.dealerCode || '—'} · Ngân hàng ${gh.bankCode || '—'} · Loại ${gh.guaranteeType || 'BL'}`}
        badges={
          <>
            <StatusBadge value={gh.status} />
            {isSettled && <span className="badge info">Đã tất toán</span>}
            {leftDays !== null && leftDays <= 30 && (
              <span className={`badge ${leftDays < 0 ? 'danger' : 'warning'}`}>
                {leftDays < 0 ? `Quá hạn ${Math.abs(leftDays)} ngày` : `Còn ${leftDays} ngày`}
              </span>
            )}
          </>
        }
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          isApproved && !isSettled ? (
            <button type="button" className="btn sm success" onClick={() => doGrtAct('settle')}>Tất toán Bảo lãnh</button>
          ) : null
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ & Guardrails BL' },
          { key: 'cars', label: '2. Danh sách VIN & Gia hạn', count: cars.length },
          { key: 'timeline', label: '3. Tiến trình Hiệu lực & Tất toán' },
          { key: 'attachments', label: '4. Bản scan Thư BL & Phụ lục', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Tổng giá trị Bảo lãnh', value: fmtMoney(gh.totalAmount), color: 'var(--brand)', mono: true },
              { label: 'Số xe được bảo lãnh', value: `${cars.length} xe`, sub: `Loại ${gh.guaranteeType || 'BL'}` },
              { label: 'Kỳ hạn ĐK / Thực tế', value: `${gh.term || 0}n / ${gh.termActual ?? grtTermActual}n`, sub: `Cảnh báo trước 3n (${derivedWarning}n)` },
              { label: 'Ngày hết hạn', value: fmtDate(gh.dateExpired), color: leftDays !== null && leftDays < 0 ? 'var(--danger)' : undefined },
            ]} />
            <div className="card">
              <WorkflowStepper
                steps={['Khởi tạo (P)', gh.status === 'R' ? 'Đã từ chối (R)' : 'Đã duyệt (A)', 'Tất toán Bảo lãnh']}
                currentIdx={isSettled ? 2 : (isApproved || gh.status === 'R') ? 1 : 0}
              />
              {isPending && (
                <div className="guard-box" style={{ marginTop: 12 }}>
                  <div className="guard-title">Kiểm soát phê duyệt Bảo lãnh (Guardrails)</div>
                  <div className="form-grid" style={{ marginBottom: 10 }}>
                    <div>
                      <label>Kỳ hạn thực tế (TermActual &gt;= 3) *</label>
                      <input type="number" min="1" value={grtTermActual} onChange={e => setGrtTermActual(Number(e.target.value) || 0)} />
                    </div>
                    <div>
                      <label>Kỳ cảnh báo dẫn xuất</label>
                      <input readOnly value={`${derivedWarning} ngày (TermActual - 3)`} />
                    </div>
                    <div>
                      <label>Lý do từ chối (bắt buộc khi Từ chối)</label>
                      <input placeholder="Nhập lý do từ chối..." value={grtRejectReason} onChange={e => setGrtRejectReason(e.target.value)} />
                    </div>
                  </div>
                  {termInvalid && <div className="badge danger" style={{ marginBottom: 8 }}>Chặn duyệt: Kỳ hạn đăng ký ({gh.term || 0}n) và kỳ hạn thực tế ({grtTermActual}n) bắt buộc &gt;= 3 ngày.</div>}
                  <div className="row" style={{ gap: 8 }}>
                    <button type="button" className="btn sm success" disabled={termInvalid} onClick={() => doGrtAct('approve', { termActualQ: grtTermActual })}>Duyệt Bảo lãnh</button>
                    <button type="button" className="btn sm danger" onClick={() => doGrtAct('reject', { requireReason: true, remark: grtRejectReason })}>Từ chối BL</button>
                  </div>
                </div>
              )}

              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số BL</span><span className="v mono">{gh.guaranteeNo || code}</span></div>
                <div className="dl-item"><span className="k">Số BL Ngân hàng</span><span className="v mono">{gh.bankGuaranteeNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{gh.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngân hàng</span><span className="v">{gh.bankCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày mở</span><span className="v">{fmtDate(gh.dateOpen)}</span></div>
                <div className="dl-item"><span className="k">Ngày hết hạn</span><span className="v">{fmtDate(gh.dateExpired)}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền / Phí</span><span className="v">{fmtMoney(gh.totalAmount)}{gh.fee ? ` · Phí ${fmtMoney(gh.fee)}` : ''}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={gh.status} /></span></div>
              </div>
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h">
              <span>Danh sách VIN trong Thư bảo lãnh ({cars.length} xe)</span>
              {isApproved && !isSettled && (
                <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
                  <input type="date" style={{ width: 155 }} value={grtExtendDate} onChange={e => setGrtExtendDate(e.target.value)} />
                  <button type="button" className="btn xs success" onClick={extendGrtExpiry}>Gia hạn hàng loạt VIN</button>
                </div>
              )}
            </div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Số khung VIN</th><th className="right">Giá trị BL</th><th>% BL</th><th>Ngày hết hạn VIN</th><th>Trạng thái</th></tr></thead>
                <tbody>
                  {cars.map((c, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{c.vin || c.vIN}</b></td>
                      <td className="right">{fmtMoney(c.grtValue)}</td>
                      <td>{c.grtPercent}%</td>
                      <td>{fmtDate(c.dateExpired)}</td>
                      <td><StatusBadge value={c.guaranteeDetailStatus || 'P'} /></td>
                    </tr>
                  ))}
                  {cars.length === 0 && <tr><td colSpan={5} className="muted center">Không có danh sách xe bảo lãnh.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: 'P', title: 'Khởi tạo Thư bảo lãnh (P)', time: fmtDate(gh.createdDate || gh.createdAt), actor: gh.createdBy || 'system', state: 'done' },
              { stage: 'A', title: gh.status === 'R' ? 'Từ chối phê duyệt (R)' : 'Phê duyệt & Kiểm tra Kỳ hạn (A)', state: gh.status === 'R' ? 'danger' : isApproved ? 'done' : 'active', time: fmtDate(gh.approvedAt), note: `Kỳ hạn ĐK ${gh.term || 0}n · Thực tế ${gh.termActual ?? grtTermActual}n` },
              { stage: 'SLA', title: 'Theo dõi Hạn mức & Hiệu lực', state: leftDays !== null && leftDays < 0 ? 'danger' : leftDays !== null && leftDays <= 30 ? 'active' : isApproved ? 'done' : 'pending', note: `${fmtDate(gh.dateOpen)} → ${fmtDate(gh.dateExpired)}` },
              { stage: 'END', title: 'Tất toán / Giải phóng BL', state: isSettled ? 'done' : isApproved ? 'active' : 'pending', time: fmtDate(gh.settledAt || gh.dateEnd) },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`grt_${gh.guaranteeNo || code}`} defaultDocs={defaultDocs} ownerType="htc-grt" ownerId={gh.guaranteeNo || code} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'mort' && mortDetail) {
    const activeMort = mortDetail.flagActive === '1'
    const defaultDocs = [
      {
        id: 'mort-cert',
        title: `Hồ sơ Thế chấp / Giải chấp VIN ${mortDetail.vin}`,
        subtitle: `Ngân hàng ${mortDetail.mortageBankCode || mortDetail.bankCode || '—'} · Đại lý ${mortDetail.dealerCode || '—'}`,
        category: 'Hồ sơ thế chấp',
        src: makeSpecimenSvg({
          title: activeMort ? 'BIÊN BẢN THẾ CHẤP XE NGÂN HÀNG' : 'CÔNG VĂN XÁC NHẬN GIẢI CHẤP XE',
          subtitle: `Số khung VIN: ${mortDetail.vin} · Model: ${mortDetail.modelCode || '—'}`,
          code: mortDetail.vin,
          accent: activeMort ? '#d97706' : '#059669',
          lines: [
            { k: 'Số khung VIN', v: mortDetail.vin },
            { k: 'Mã xe (CarId) / SO', v: `${mortDetail.carId || '—'} / ${mortDetail.soCode || '—'}` },
            { k: 'Đại lý sở hữu', v: mortDetail.dealerCode || '—' },
            { k: 'Ngân hàng nhận thế chấp', v: mortDetail.mortageBankCode || mortDetail.bankCode || '—' },
            { k: 'Loại BL / Phạm vi giao', v: `${mortDetail.guaranteeType || '—'} / ${mortDetail.deliveryRangeType || '—'}` },
            { k: 'Trạng thái hiện tại', v: activeMort ? 'Còn thế chấp' : 'Đã giải chấp' },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/finance?tab=mort"
        backLabel="Quay lại Thế chấp & Giải chấp"
        title={`Hồ sơ Thế chấp xe: ${mortDetail.vin}`}
        subtitle={`Đại lý ${mortDetail.dealerCode || '—'} · Ngân hàng ${mortDetail.mortageBankCode || mortDetail.bankCode || '—'} · Model ${mortDetail.modelCode || '—'}`}
        badges={<span className={`badge ${activeMort ? 'warning' : 'success'}`}>{activeMort ? 'Còn thế chấp' : 'Đã giải chấp'}</span>}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          <button type="button" className={`btn sm ${activeMort ? 'success' : 'warning'}`} onClick={() => toggleMort(mortDetail.vin)}>
            {activeMort ? 'Xác nhận Giải chấp xe' : 'Đánh dấu Thế chấp lại'}
          </button>
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ Thế chấp VIN' },
          { key: 'cars', label: '2. Danh sách Xe thế chấp cùng ĐL/NH', count: relatedMorts.length },
          { key: 'timeline', label: '3. Tiến trình Lưu giữ & Giải chấp' },
          { key: 'attachments', label: '4. Giấy biên nhận & Công văn giải chấp', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Số khung VIN', value: mortDetail.vin, mono: true },
              { label: 'Ngân hàng thế chấp', value: mortDetail.mortageBankCode || mortDetail.bankCode || '—' },
              { label: 'Đại lý / Model', value: `${mortDetail.dealerCode || '—'} · ${mortDetail.modelCode || '—'}` },
              { label: 'Xe cùng lô ĐL/NH', value: `${relatedMorts.length} xe`, color: 'var(--brand)' },
            ]} />
            <div className="card">
              <WorkflowStepper steps={['Đang thế chấp Ngân hàng', 'Đã giải chấp & Trả hồ sơ gốc']} currentIdx={activeMort ? 0 : 1} />
              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{mortDetail.vin}</span></div>
                <div className="dl-item"><span className="k">Mã xe (CarId)</span><span className="v mono">{mortDetail.carId || '—'}</span></div>
                <div className="dl-item"><span className="k">Số đơn SO</span><span className="v mono">{mortDetail.soCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{mortDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Model xe</span><span className="v">{mortDetail.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">NH thế chấp</span><span className="v">{mortDetail.mortageBankCode || mortDetail.bankCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Loại bảo lãnh</span><span className="v">{mortDetail.guaranteeType || '—'}</span></div>
                <div className="dl-item"><span className="k">Phạm vi giao</span><span className="v">{mortDetail.deliveryRangeType || '—'}</span></div>
              </div>
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h"><span>Danh sách Xe thế chấp cùng Đại lý / Ngân hàng ({relatedMorts.length} xe)</span></div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Số khung VIN</th><th>Đại lý</th><th>Model</th><th>Ngân hàng</th><th>Loại BL</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {relatedMorts.map((m) => (
                    <tr key={m.vin} className={m.vin === mortDetail.vin ? 'selected-row' : ''}>
                      <td className="mono"><b>{m.vin}</b></td>
                      <td>{m.dealerCode || '—'}</td>
                      <td>{m.modelCode || '—'}</td>
                      <td>{m.mortageBankCode || m.bankCode || '—'}</td>
                      <td>{m.guaranteeType || '—'}</td>
                      <td><span className={`badge ${m.flagActive === '1' ? 'warning' : 'success'}`}>{m.flagActive === '1' ? 'Còn thế chấp' : 'Đã giải chấp'}</span></td>
                      <td className="row">
                        {m.vin !== mortDetail.vin && (
                          <button type="button" className="btn xs ghost" onClick={() => nav(`/mod/finance/mort/${encodeURIComponent(m.vin)}`)}>Mở hồ sơ</button>
                        )}
                        <button type="button" className="btn xs success" onClick={() => toggleMort(m.vin)}>{m.flagActive === '1' ? 'Giải chấp' : 'Thế chấp lại'}</button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: '1', title: 'Ghi nhận Thế chấp hồ sơ gốc tại Ngân hàng', note: `NH ${mortDetail.mortageBankCode || mortDetail.bankCode || '—'} · Loại ${mortDetail.guaranteeType || 'BL'}`, state: 'done' },
              { stage: '2', title: 'Theo dõi điều kiện giải chấp & thanh toán nợ gốc', state: activeMort ? 'active' : 'done' },
              { stage: '3', title: 'Hoàn tất Giải chấp & Bàn giao giấy tờ gốc', state: activeMort ? 'pending' : 'done' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`mort_${mortDetail.vin}`} defaultDocs={defaultDocs} ownerType="htc-mort" ownerId={mortDetail.vin} />
        )}
      </DetailShell>
    )
  }

  if (kind === 'vat' && vatDetail) {
    const vh = vatDetail.header || {}
    const cars = vatDetail.cars || []
    const vatStatus = vh.vatHTCStatus ?? vh.status ?? 'P'
    const vatTotal = vh.totalValPmt ?? vh.totalValInvoice ?? vh.totalPrice ?? vh.totalAmount
    const defaultDocs = [
      {
        id: 'vat-einv',
        title: `Bản thể hiện Hóa đơn VAT điện tử ${vh.htcInvoiceCode || code}`,
        subtitle: `Ký hiệu ${vh.invoiceIDCode || '—'} · Số HĐ ${vh.htcInvoiceNo || 'Chưa gán'}`,
        category: 'Hóa đơn VAT',
        src: makeSpecimenSvg({
          title: 'HÓA ĐƠN GIÁ TRỊ GIA TĂNG (VAT HTC)',
          subtitle: `Ký hiệu ${vh.invoiceIDCode || '1C24THT'} · Đại lý ${vh.dealerCode || '—'}`,
          code: vh.htcInvoiceNo || vh.htcInvoiceCode || code,
          lines: [
            { k: 'Mã quản lý HĐ VAT', v: vh.htcInvoiceCode || code },
            { k: 'Số hóa đơn chính thức', v: vh.htcInvoiceNo || 'Chưa gán số' },
            { k: 'Ký hiệu mẫu số', v: vh.invoiceIDCode || '—' },
            { k: 'Đơn vị mua hàng (Đại lý)', v: vh.dealerCode || '—' },
            { k: 'Số xe xuất hóa đơn', v: `${cars.length} xe` },
            { k: 'Tổng tiền thanh toán', v: fmtMoney(vatTotal) },
          ],
        }),
      },
    ]

    return (
      <DetailShell
        backTo="/mod/finance?tab=vat"
        backLabel="Quay lại Hóa đơn VAT HTC"
        title={`Hóa đơn VAT HTC: ${vh.htcInvoiceCode || code}`}
        subtitle={`Ký hiệu ${vh.invoiceIDCode || '—'} · Số HĐ ${vh.htcInvoiceNo || 'Chưa gán'} · Đại lý ${vh.dealerCode || '—'}`}
        badges={<StatusBadge value={vatStatus} />}
        msg={msg}
        onClearMsg={() => setMsg(null)}
        actions={
          vatStatus === 'P' ? (
            <button type="button" className="btn sm success" onClick={() => doVatAct('approve')}>Duyệt &amp; Phát hành</button>
          ) : null
        }
        activeTab={tab}
        onTabChange={setTab}
        tabs={[
          { key: 'overview', label: '1. Hồ sơ & Phát hành HĐ VAT' },
          { key: 'cars', label: '2. Danh sách Xe xuất Hóa đơn', count: cars.length },
          { key: 'timeline', label: '3. Tiến trình Cấp số & Phát hành' },
          { key: 'attachments', label: '4. Bản thể hiện HĐ & Chứng từ', count: defaultDocs.length },
        ]}
      >
        {tab === 'overview' && (
          <>
            <KpiStrip items={[
              { label: 'Mã HĐ VAT', value: vh.htcInvoiceCode || code, mono: true },
              { label: 'Số hóa đơn chính thức', value: vh.htcInvoiceNo || 'Chưa gán số', mono: true },
              { label: 'Số lượng xe', value: `${cars.length} xe`, sub: `Ký hiệu ${vh.invoiceIDCode || '—'}` },
              { label: 'Tổng tiền hóa đơn', value: fmtMoney(vatTotal), color: 'var(--brand)', mono: true },
            ]} />
            <div className="card">
              <WorkflowStepper steps={['Chờ duyệt (P)', 'Đã duyệt / Phát hành (F)']} currentIdx={vatStatus === 'F' ? 1 : 0} />
              <div className="dl" style={{ marginTop: 12 }}>
                <div className="dl-item"><span className="k">Mã HĐ VAT</span><span className="v mono">{vh.htcInvoiceCode || code}</span></div>
                <div className="dl-item"><span className="k">Số hóa đơn</span><span className="v mono">{vh.htcInvoiceNo || 'Chưa gán số'}</span></div>
                <div className="dl-item"><span className="k">Ký hiệu HĐ</span><span className="v">{vh.invoiceIDCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý</span><span className="v">{vh.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Tổng tiền</span><span className="v"><b>{fmtMoney(vatTotal)}</b></span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={vatStatus} /></span></div>
              </div>

              {vatStatus === 'P' && (
                <div className="card" style={{ background: '#f8fafc', marginTop: 14, marginBottom: 0 }}>
                  <div className="section-h"><span>Gán số hóa đơn chính thức &amp; Xử lý duyệt</span></div>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap', marginBottom: 10 }}>
                    <input style={{ width: 190 }} placeholder="Số HĐ (>= 7 ký tự số)" value={vatAssignNo.htcInvoiceNo} onChange={e => setVatAssignNo({ ...vatAssignNo, htcInvoiceNo: e.target.value })} />
                    <input type="date" style={{ width: 160 }} value={vatAssignNo.htcInvoiceDate} onChange={e => setVatAssignNo({ ...vatAssignNo, htcInvoiceDate: e.target.value })} />
                    <button
                      type="button"
                      className="btn sm ghost"
                      onClick={() => doVatAct('invoiceno', {
                        htcInvoiceNo: vatAssignNo.htcInvoiceNo,
                        htcInvoiceDate: vatAssignNo.htcInvoiceDate,
                        invoiceIDCode: vh.invoiceIDCode || '1C24THT',
                      })}
                    >
                      Gán số hóa đơn
                    </button>
                  </div>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <input style={{ minWidth: 220, flex: 1 }} placeholder="Lý do từ chối..." value={vatReason} onChange={e => setVatReason(e.target.value)} />
                    <button type="button" className="btn sm danger" onClick={() => doVatAct('reject')}>Từ chối Hóa đơn</button>
                  </div>
                </div>
              )}

              {vatStatus === 'F' && (
                <div className="card" style={{ background: '#fef2f2', borderColor: '#fecaca', marginTop: 14, marginBottom: 0 }}>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <input style={{ minWidth: 220, flex: 1 }} placeholder="Lý do hủy duyệt hóa đơn..." value={vatReason} onChange={e => setVatReason(e.target.value)} />
                    <button type="button" className="btn sm danger" onClick={() => doVatAct('unapprove')}>Hủy duyệt Hóa đơn</button>
                  </div>
                </div>
              )}
            </div>
          </>
        )}

        {tab === 'cars' && (
          <div className="card">
            <div className="section-h"><span>Danh sách xe trên Hóa đơn VAT ({cars.length} xe)</span></div>
            <div className="table-wrap">
              <table data-no-row-detail="true">
                <thead><tr><th>Số khung VIN</th><th>Model</th><th>Spec</th><th>Số máy</th><th className="right">Đơn giá HTC</th><th>Trạng thái</th></tr></thead>
                <tbody>
                  {cars.map((c, i) => (
                    <tr key={i}>
                      <td className="mono"><b>{c.vin || c.vIN}</b></td>
                      <td>{c.modelCode || '—'}</td>
                      <td>{c.specCode || '—'}</td>
                      <td className="mono">{c.engineNo || '—'}</td>
                      <td className="right"><b>{fmtMoney(c.htcUnitPrice)}</b></td>
                      <td><StatusBadge value={c.htcStatusDetail || 'P'} /></td>
                    </tr>
                  ))}
                  {cars.length === 0 && <tr><td colSpan={6} className="muted center">Không có xe chi tiết.</td></tr>}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {tab === 'timeline' && (
          <div className="card">
            <StatusTimeline events={[
              { stage: 'P', title: 'Khởi tạo Hóa đơn VAT (P)', note: `${vh.htcInvoiceCode || code} · ĐL ${vh.dealerCode || '—'}`, state: 'done' },
              { stage: 'NO', title: 'Gán số hóa đơn chính thức', state: vh.htcInvoiceNo ? 'done' : 'active', note: vh.htcInvoiceNo ? `Số HĐ ${vh.htcInvoiceNo}` : 'Chưa gán số HĐ (>= 7 ký tự số)' },
              { stage: 'F', title: 'Duyệt & Phát hành (F)', state: vatStatus === 'F' ? 'done' : vatStatus === 'R' ? 'danger' : 'pending' },
            ]} />
          </div>
        )}

        {tab === 'attachments' && (
          <AttachmentsGalleryTab storageKey={`vat_${vh.htcInvoiceCode || code}`} defaultDocs={defaultDocs} ownerType="htc-vat" ownerId={vh.htcInvoiceCode || code} />
        )}
      </DetailShell>
    )
  }

  return (
    <div className="card">
      <PageHeader title="Không tìm thấy chứng từ Tài chính" subtitle={`Mã ${kind.toUpperCase()} / ${code} không tồn tại.`} />
      <Link to={`/mod/finance?tab=${backTab}`} className="btn sm">← Quay lại Phân hệ Tài chính</Link>
    </div>
  )
}
