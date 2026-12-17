/**
 * DashboardPage.jsx — Bảng điều khiển Điều hành HTC Enterprise ERP.
 * Hiển thị KPI tổng hợp từ 7 phân hệ + Chỉ số Điều hành Liên phân hệ (Executive Metrics),
 * Biểu đồ cột quy mô chứng từ, Biểu đồ Donut tỷ trọng trạng thái xử lý và chứng từ mới nhất.
 * Gọi đơn 1 endpoint tổng hợp (/api/dashboard/summary) chỉ sau khi đã xác thực để tránh lỗi 401.
 */
import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, downloadExportFile, fmtDate, fmtMoney, fmtNum, isAuthenticated, startSsoLogin } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, PageHeader, StatusBadge } from '../components/UiKit'
import { EnterpriseBarChart, EnterpriseDonutChart, Icon } from '../components/EnterprisePrimitives'
import { VinaWorkflowMap, useVinaPageExport } from '../vinacore-ui'

const EMPTY_STATS = {
  dealers: 0, areas: 0, storages: 0, banks: 0,
  salesOrders: 0, dealerContracts: 0, deliveryOrders: 0, deals: 0,
  mapCars: 0, availVins: 0, tonKhoTotal: 0,
  bankPms: 0, bankGrts: 0, bankMortages: 0, vatInvoices: 0,
  repairOrders: 0, stockIns: 0,
  wclaims: 0, warrantyReports: 0,
  recentOrders: [], recentRos: [], recentGrts: [],
  statusBreakdown: { approved: 0, pending: 0, inProgress: 0, rejected: 0 },
  executiveMetrics: {
    soPending: 0, soApproved1: 0, soApproved2: 0,
    dcTotalAmount: 0, doPending: 0, doCompleted: 0, dealsRevenue: 0,
    pmTotalAmount: 0, pmApprovedCount: 0,
    grtTotalAmount: 0, grtActiveCount: 0, grtSettledCount: 0, grtExpiring30Days: 0,
    mortActiveCount: 0, mortReleasedCount: 0,
    vatTotalAmount: 0, vatPublishedCount: 0,
    roTotalRevenue: 0, roCompletedCount: 0, roActiveCount: 0,
    wclaimTotalValue: 0, wclaimPendingCount: 0, wclaimApprovedOrPaidCount: 0,
  },
}

/**
 * Trang tổng quan điều hành doanh nghiệp với số liệu trực tiếp từ API tổng hợp.
 */
export default function DashboardPage() {
  const nav = useNavigate()
  const [loading, setLoading] = useState(false)
  const [authed, setAuthed] = useState(false)
  const [err, setErr] = useState('')
  const [stats, setStats] = useState(EMPTY_STATS)
  const [activeStepId, setActiveStepId] = useState(() => {
    try { return sessionStorage.getItem('minihtc_active_step') || 'b1' } catch { return 'b1' }
  })

  const loadAll = useCallback(async () => {
    const ok = await isAuthenticated()
    setAuthed(ok)
    if (!ok) {
      setStats(EMPTY_STATS)
      setLoading(false)
      return
    }
    setLoading(true)
    setErr('')
    try {
      const s = await api.dashboardSummary()
      setStats({
        ...EMPTY_STATS,
        ...s,
        recentOrders: Array.isArray(s?.recentOrders) ? s.recentOrders : [],
        recentRos: Array.isArray(s?.recentRos) ? s.recentRos : [],
        recentGrts: Array.isArray(s?.recentGrts) ? s.recentGrts : [],
        statusBreakdown: s?.statusBreakdown || EMPTY_STATS.statusBreakdown,
        executiveMetrics: { ...EMPTY_STATS.executiveMetrics, ...(s?.executiveMetrics || {}) },
      })
    } catch (e) {
      setErr(e.message || 'Không thể đồng bộ số liệu tổng quan.')
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    loadAll()
    const onAuthChanged = () => { loadAll() }
    window.addEventListener('minihtc:auth-changed', onAuthChanged)
    window.addEventListener('minihtc:copilot-confirmed', onAuthChanged)
    return () => {
      window.removeEventListener('minihtc:auth-changed', onAuthChanged)
      window.removeEventListener('minihtc:copilot-confirmed', onAuthChanged)
    }
  }, [loadAll])

  const modCounts = {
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

  const exec = stats.executiveMetrics || EMPTY_STATS.executiveMetrics

  const workflowSteps = useMemo(() => [
    {
      id: 'b1',
      stepNo: 1,
      phase: 'input',
      title: 'Kế hoạch & Nhập khẩu xe (CKD/CBU)',
      subtitle: `${fmtNum(stats.availVins)} VIN khả dụng · ${fmtNum(stats.tonKhoTotal)} xe tồn kho`,
      role: 'Kế hoạch',
      count: stats.mapCars,
      countLabel: 'VIN',
      route: '/mod/warehouse?tab=tonkho',
    },
    {
      id: 'b2',
      stepNo: 2,
      phase: 'input',
      title: 'Đơn đặt hàng Đại lý (SO)',
      subtitle: `${fmtNum(exec.soPending)} chờ duyệt C1 · ${fmtNum(stats.dealerContracts)} HĐ đại lý`,
      role: 'Bán hàng',
      count: stats.salesOrders,
      countLabel: 'SO',
      pendingCount: exec.soPending,
      status: exec.soPending > 0 ? 'warn' : undefined,
      route: '/mod/sales?tab=so',
      passLabel: 'Bước 3 · Bảo lãnh NH',
      passRoute: '/mod/finance?tab=grt',
      failLabel: 'Từ chối / HĐ Đại lý',
      failRoute: '/mod/sales?tab=dc',
    },
    {
      id: 'b3',
      stepNo: 3,
      phase: 'approve',
      title: 'Bảo lãnh NH & Nghĩa vụ Tài chính',
      subtitle: `${fmtNum(stats.bankPms)} phiếu TT · ${fmtNum(stats.bankMortages)} thế chấp · ${fmtNum(exec.grtExpiring30Days)} BL ≤30N`,
      role: 'Tài chính',
      count: stats.bankGrts,
      countLabel: 'BL',
      pendingCount: exec.grtExpiring30Days,
      status: exec.grtExpiring30Days > 0 ? 'warn' : undefined,
      route: '/mod/finance?tab=grt',
      passLabel: 'Bước 4 · Ghép số VIN',
      passRoute: '/mod/warehouse?tab=mapvin',
      failLabel: 'Xử lý Thế chấp / Thanh toán',
      failRoute: '/mod/finance?tab=mort',
    },
    {
      id: 'b4',
      stepNo: 4,
      phase: 'process',
      title: 'Phân bổ & Ghép số VIN',
      subtitle: `${fmtNum(stats.availVins)} VIN sẵn ghép · ${fmtNum(stats.mapCars)} hồ sơ VIN`,
      role: 'Điều phối',
      count: stats.availVins,
      countLabel: 'VIN',
      route: '/mod/warehouse?tab=mapvin',
    },
    {
      id: 'b5',
      stepNo: 5,
      phase: 'process',
      title: 'Lệnh xuất xe (DO) & Vận chuyển',
      subtitle: `${fmtNum(exec.doPending)} DO chờ xuất · ${fmtNum(exec.doCompleted)} hoàn tất`,
      role: 'Kho vận',
      count: stats.deliveryOrders,
      countLabel: 'DO',
      pendingCount: exec.doPending,
      status: exec.doPending > 0 ? 'warn' : undefined,
      route: '/mod/sales?tab=do',
      passLabel: 'Bước 6 · Xuất VAT',
      passRoute: '/mod/finance?tab=vat',
      failLabel: 'Kiểm tra Kho / Tồn xe',
      failRoute: '/mod/warehouse?tab=tonkho',
    },
    {
      id: 'b6',
      stepNo: 6,
      phase: 'finance',
      title: 'Hóa đơn VAT & Giao xe bán lẻ',
      subtitle: `${fmtNum(exec.vatPublishedCount)} VAT phát hành · ${fmtNum(stats.deals)} Deal bán lẻ`,
      role: 'Kế toán',
      count: stats.vatInvoices,
      countLabel: 'HĐ',
      route: '/mod/finance?tab=vat',
    },
    {
      id: 'b7',
      stepNo: 7,
      phase: 'process',
      title: 'Xưởng Dịch vụ (RO) & Phụ tùng',
      subtitle: `${fmtNum(exec.roActiveCount)} RO đang sửa · ${fmtNum(stats.stockIns)} phiếu nhập PT`,
      role: 'Dịch vụ',
      count: stats.repairOrders,
      countLabel: 'RO',
      pendingCount: exec.roActiveCount,
      status: exec.roActiveCount > 0 ? 'warn' : undefined,
      route: '/mod/service?tab=ro',
    },
    {
      id: 'b8',
      stepNo: 8,
      phase: 'done',
      title: 'Bảo hành, Recall & Báo cáo BI',
      subtitle: `${fmtNum(exec.wclaimPendingCount)} BH chờ duyệt · ${fmtNum(stats.warrantyReports)} BC hãng · ${modCounts.reports} mẫu BI`,
      role: 'Quản lý',
      count: stats.wclaims,
      countLabel: 'BH',
      pendingCount: exec.wclaimPendingCount,
      status: exec.wclaimPendingCount > 0 ? 'warn' : undefined,
      route: '/mod/warranty?tab=claims',
      passLabel: 'Báo cáo BI Hãng',
      passRoute: '/mod/reports',
      failLabel: 'Thẩm định / Sửa chữa RO',
      failRoute: '/mod/service?tab=ro',
    },
  ], [stats, exec, modCounts.reports])

  const handleSelectWorkflowStep = useCallback((step) => {
    if (!step) return
    setActiveStepId(step.id)
    try { sessionStorage.setItem('minihtc_active_step', step.id) } catch (err) { console.warn('[VinaCore]', err?.message || err); }
    if (step.route) nav(step.route)
  }, [nav])

  const barData = [
    { label: 'Đơn SO', value: stats.salesOrders, color: '#002c5f' },
    { label: 'HĐ ĐL', value: stats.dealerContracts, color: '#1d4ed8' },
    { label: 'Lệnh DO', value: stats.deliveryOrders, color: '#0284c7' },
    { label: 'Bán lẻ', value: stats.deals, color: '#0ea5e9' },
    { label: 'Bảo lãnh', value: stats.bankGrts, color: '#059669' },
    { label: 'Phiếu TT', value: stats.bankPms, color: '#10b981' },
    { label: 'Lệnh RO', value: stats.repairOrders, color: '#d97706' },
    { label: 'Bảo hành', value: stats.wclaims, color: '#7c3aed' },
  ]

  const donutSlices = [
    { label: 'Đã duyệt / Hoàn tất', value: stats.statusBreakdown.approved, color: '#059669' },
    { label: 'Chờ phê duyệt', value: stats.statusBreakdown.pending, color: '#d97706' },
    { label: 'Đang xử lý', value: stats.statusBreakdown.inProgress, color: '#2563eb' },
    { label: 'Từ chối / Đã hủy', value: stats.statusBreakdown.rejected, color: '#dc2626' },
  ]

  useVinaPageExport({
    title: 'Bảng điều khiển Điều hành Doanh nghiệp',
    onExportExcel: () => downloadExportFile('/api/export/overview.xlsx', 'BaoCao_TongHop_VanHanh.xlsx'),
    onExportPdf: () => downloadExportFile('/api/export/overview.pdf', 'BaoCao_TongHop_VanHanh.pdf'),
  }, [])

  return (
    <div>
      <PageHeader
        title="Bảng điều khiển Điều hành Doanh nghiệp"
        subtitle={`Số liệu trực tuyến từ 7 phân hệ cốt lõi, Vận hành & Nghiệp vụ đối chiếu (${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình chuẩn hóa)`}
        actions={
          <div className="row">
            <button type="button" className="btn sm ghost" onClick={() => nav('/mod/closure')}>Nghiệp vụ Đối chiếu 100%</button>
            <button type="button" className="btn sm" onClick={loadAll}>{loading ? 'Đang đồng bộ...' : 'Làm mới số liệu'}</button>
          </div>
        }
      />
      {err && <Flash msg={{ ok: false, text: err }} onClose={() => setErr('')} />}

      <VinaWorkflowMap
        title="Quy trình ERP Ô tô Hyundai Đầu – Cuối (B1 → B8)"
        subtitle="Hiểu toàn bộ chuỗi Nhập khẩu → Đặt hàng → Bảo lãnh → MapVIN → Xuất xe → VAT → Xưởng RO → Bảo hành trong 2 giây. Bấm bất kỳ bước nào để mở đúng màn hình."
        steps={workflowSteps}
        activeStepId={activeStepId}
        onSelectStep={handleSelectWorkflowStep}
      />

      {!authed && (
        <div className="guard-box" style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 12, flexWrap: 'wrap' }}>
          <span>Vui lòng đăng nhập tập trung qua MiniSSO để đồng bộ số liệu giao dịch trực tuyến từ cơ sở dữ liệu.</span>
          <div className="row">
            <button
              type="button"
              className="btn sm"
              onClick={() => startSsoLogin()}
            >
              Đăng nhập tập trung qua MiniSSO
            </button>
            <button
              type="button"
              className="btn sm ghost"
              onClick={() => window.dispatchEvent(new CustomEvent('minihtc:auth-required'))}
            >
              Tài khoản nội bộ / API Key
            </button>
            <a
              href="https://minisso-pw2f.onrender.com/register"
              target="_blank"
              rel="noreferrer"
              className="btn sm ghost"
              style={{ textDecoration: 'none' }}
            >
              Đăng ký tài khoản mới
            </a>
          </div>
        </div>
      )}

      {authed && (
        <div className="card" style={{ padding: '14px 18px', marginBottom: 16 }}>
          <div className="section-h" style={{ marginTop: 0 }}>
            <span>Chỉ số Điều hành Liên phân hệ (Executive Cross-Module KPI)</span>
            <div className="row">
              {exec.grtExpiring30Days > 0 && (
                <button type="button" className="badge warning" style={{ cursor: 'pointer' }} onClick={() => nav('/mod/finance?tab=grt')}>
                  {exec.grtExpiring30Days} BL sắp đáo hạn (≤30 ngày)
                </button>
              )}
              {exec.soPending > 0 && (
                <button type="button" className="badge primary" style={{ cursor: 'pointer' }} onClick={() => nav('/mod/sales?tab=so')}>
                  {exec.soPending} SO chờ duyệt C1
                </button>
              )}
              {exec.doPending > 0 && (
                <button type="button" className="badge info" style={{ cursor: 'pointer' }} onClick={() => nav('/mod/sales?tab=do')}>
                  {exec.doPending} DO chờ xuất xe
                </button>
              )}
              {exec.wclaimPendingCount > 0 && (
                <button type="button" className="badge warning" style={{ cursor: 'pointer' }} onClick={() => nav('/mod/warranty?tab=claims')}>
                  {exec.wclaimPendingCount} BH chờ thẩm định
                </button>
              )}
            </div>
          </div>
          <div className="dl" style={{ marginBottom: 0 }}>
            <div className="dl-item">
              <span className="k">Giá trị HĐ ĐL & Bán lẻ</span>
              <span className="v">{fmtMoney(exec.dcTotalAmount)}</span>
              <span className="muted" style={{ fontSize: 11 }}>Bán lẻ: {fmtMoney(exec.dealsRevenue)}</span>
            </div>
            <div className="dl-item">
              <span className="k">Hạn mức Bảo lãnh NH</span>
              <span className="v">{fmtMoney(exec.grtTotalAmount)}</span>
              <span className="muted" style={{ fontSize: 11 }}>{exec.grtActiveCount} hiệu lực · {exec.grtSettledCount} tất toán</span>
            </div>
            <div className="dl-item">
              <span className="k">Thu tiền Cọc & Hóa đơn VAT</span>
              <span className="v">{fmtMoney(exec.pmTotalAmount)}</span>
              <span className="muted" style={{ fontSize: 11 }}>VAT: {fmtMoney(exec.vatTotalAmount)} ({exec.vatPublishedCount} phát hành)</span>
            </div>
            <div className="dl-item">
              <span className="k">Doanh thu Xưởng RO & BH</span>
              <span className="v">{fmtMoney(exec.roTotalRevenue)}</span>
              <span className="muted" style={{ fontSize: 11 }}>{exec.roCompletedCount} RO hoàn tất · BH: {fmtMoney(exec.wclaimTotalValue)}</span>
            </div>
          </div>
        </div>
      )}

      <div className="kpi-grid">
        <div className="kpi" onClick={() => nav('/mod/sales')}>
          <div className="kpi-top">
            <span className="kpi-label">Bán hàng & Phân phối</span>
            <div className="kpi-icon"><Icon name="order" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.salesOrders)} SO · {fmtNum(stats.dealerContracts)} HĐ</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.deliveryOrders)} DO · {fmtNum(stats.deals)} Giao dịch</span>
            <span className="delta-up">{modCounts.sales} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/warehouse')}>
          <div className="kpi-top">
            <span className="kpi-label">Kho xe & Nhập khẩu</span>
            <div className="kpi-icon"><Icon name="warehouse" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.tonKhoTotal)} Tồn · {fmtNum(stats.availVins)} VIN</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.mapCars)} hồ sơ MapVIN</span>
            <span className="delta-up">{modCounts.warehouse} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/finance')}>
          <div className="kpi-top">
            <span className="kpi-label">Tài chính & Bảo lãnh</span>
            <div className="kpi-icon"><Icon name="finance" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.bankPms)} PM · {fmtNum(stats.bankGrts)} BL</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.bankMortages)} Thế chấp ({exec.mortActiveCount} khóa) · {fmtNum(stats.vatInvoices)} VAT</span>
            <span className="delta-up">{modCounts.finance} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/service')}>
          <div className="kpi-top">
            <span className="kpi-label">Dịch vụ Xưởng & PT</span>
            <div className="kpi-icon"><Icon name="wrench" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.repairOrders)} Lệnh RO</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.stockIns)} phiếu nhập PT · {exec.roActiveCount} đang sửa</span>
            <span className="delta-up">{modCounts.service} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/warranty')}>
          <div className="kpi-top">
            <span className="kpi-label">Bảo hành & CSKH</span>
            <div className="kpi-icon"><Icon name="shield" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.wclaims)} Yêu cầu BH</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.warrantyReports)} báo cáo BH hãng</span>
            <span className="delta-up">{modCounts.warranty} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/master')}>
          <div className="kpi-top">
            <span className="kpi-label">Mạng lưới & Dữ liệu lõi</span>
            <div className="kpi-icon"><Icon name="layers" size={16} /></div>
          </div>
          <div className="kpi-val">{fmtNum(stats.dealers)} Đại lý</div>
          <div className="kpi-sub">
            <span>{fmtNum(stats.areas)} KV · {fmtNum(stats.storages)} Kho · {fmtNum(stats.banks)} NH</span>
            <span className="delta-up">{modCounts.master} màn</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/reports')}>
          <div className="kpi-top">
            <span className="kpi-label">Trung tâm Báo cáo</span>
            <div className="kpi-icon"><Icon name="chart" size={16} /></div>
          </div>
          <div className="kpi-val">{modCounts.reports} Bộ báo cáo</div>
          <div className="kpi-sub">
            <span>Tồn kho, Bảo lãnh, Công nợ, DV</span>
            <span className="delta-up">Sẵn sàng</span>
          </div>
        </div>

        <div className="kpi" onClick={() => nav('/mod/closure')}>
          <div className="kpi-top">
            <span className="kpi-label">Vận hành & Đối chiếu</span>
            <div className="kpi-icon"><Icon name="check" size={16} /></div>
          </div>
          <div className="kpi-val">{modCounts.operations + modCounts.baseline + modCounts.closure} Màn</div>
          <div className="kpi-sub">
            <span>Phủ 100% TCMotor & HTC</span>
            <span className="delta-up">100% Đóng</span>
          </div>
        </div>
      </div>

      <div className="charts-grid">
        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Quy mô Chứng từ theo Phân hệ Nghiệp vụ</h3>
              <div className="muted">Tổng hợp số lượng hồ sơ giao dịch đang vận hành trên toàn hệ thống</div>
            </div>
            <div className="row">
              <button type="button" className="btn xs ghost" onClick={() => nav('/mod/sales')}>Duyệt SO →</button>
              <button type="button" className="btn xs ghost" onClick={() => nav('/mod/finance')}>Duyệt Bảo lãnh →</button>
            </div>
          </div>
          <EnterpriseBarChart data={barData} height={225} />
        </div>

        <div className="card">
          <div className="card-header">
            <div>
              <h3 className="card-title">Tỷ trọng Trạng thái Phê duyệt</h3>
              <div className="muted">Theo dõi tiến độ xử lý chứng từ liên phòng ban</div>
            </div>
          </div>
          <EnterpriseDonutChart slices={donutSlices} centerLabel="Chứng từ" />
        </div>
      </div>

      <div className="split-2">
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Đơn đặt hàng đại lý mới nhất (SOR)</h3>
            <button type="button" className="btn xs ghost" onClick={() => nav('/mod/sales')}>Mở Bán hàng →</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr><th>Số SO</th><th>Đại lý</th><th>Loại</th><th>Trạng thái</th><th>Ngày tạo</th></tr>
              </thead>
              <tbody>
                {stats.recentOrders.map(o => (
                  <tr key={o.soCode} className="clickable" onClick={() => nav('/mod/sales?tab=so')}>
                    <td className="mono"><b>{o.soCode}</b></td>
                    <td>{o.dealerCode}</td>
                    <td>{o.orderType}</td>
                    <td><StatusBadge value={o.status} /></td>
                    <td>{fmtDate(o.createdAt || o.createdDate)}</td>
                  </tr>
                ))}
                {stats.recentOrders.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có dữ liệu đơn hàng.</td></tr>}
              </tbody>
            </table>
          </div>
        </div>

        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Lệnh sửa chữa xưởng mới nhất (RO)</h3>
            <button type="button" className="btn xs ghost" onClick={() => nav('/mod/service')}>Mở Dịch vụ →</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr><th>Số RO</th><th>Biển số</th><th>Khách hàng</th><th>Tổng tiền</th><th>Trạng thái</th></tr>
              </thead>
              <tbody>
                {stats.recentRos.map(r => {
                  const roNo = r.roNo || r.rONo || r.RONo
                  return (
                    <tr key={roNo} className="clickable" onClick={() => nav('/mod/service?tab=ro')}>
                      <td className="mono"><b>{roNo}</b></td>
                      <td>{r.licensePlate}</td>
                      <td>{r.cusName || '—'}</td>
                      <td className="right">{fmtMoney(r.total)}</td>
                      <td><StatusBadge value={r.status} /></td>
                    </tr>
                  )
                })}
                {stats.recentRos.length === 0 && <tr><td colSpan={5} className="muted center">Chưa có dữ liệu RO.</td></tr>}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h3 className="card-title">Thư bảo lãnh ngân hàng mới nhất</h3>
          <button type="button" className="btn xs ghost" onClick={() => nav('/mod/finance')}>Mở Tài chính →</button>
        </div>
        <div className="table-wrap">
          <table>
            <thead>
              <tr><th>Số BL</th><th>Số BL NH</th><th>Đại lý</th><th>Ngân hàng</th><th>Loại</th><th>Trạng thái</th></tr>
            </thead>
            <tbody>
              {stats.recentGrts.map(g => (
                <tr key={g.guaranteeNo} className="clickable" onClick={() => nav('/mod/finance?tab=grt')}>
                  <td className="mono"><b>{g.guaranteeNo}</b></td>
                  <td>{g.bankGuaranteeNo || '—'}</td>
                  <td>{g.dealerCode}</td>
                  <td>{g.bankCode}</td>
                  <td>{g.guaranteeType}</td>
                  <td><StatusBadge value={g.status} /></td>
                </tr>
              ))}
              {stats.recentGrts.length === 0 && <tr><td colSpan={6} className="muted center">Chưa có dữ liệu bảo lãnh.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  )
}
