/**
 * DashboardPage.jsx — Bảng điều khiển Điều hành HTC Enterprise ERP.
 * Hiển thị KPI tổng hợp từ 7 phân hệ + Vận hành, Biểu đồ cột quy mô chứng từ (EnterpriseBarChart),
 * Biểu đồ Donut tỷ trọng trạng thái xử lý (EnterpriseDonutChart), và bảng chứng từ giao dịch mới nhất.
 */
import React, { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, downloadExportFile, fmtDate, fmtMoney, fmtNum } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, PageHeader, StatusBadge } from '../components/UiKit'
import { EnterpriseBarChart, EnterpriseDonutChart, Icon } from '../components/EnterprisePrimitives'

/**
 * Trang tổng quan điều hành doanh nghiệp với số liệu trực tiếp từ API.
 */
export default function DashboardPage() {
  const nav = useNavigate()
  const [loading, setLoading] = useState(true)
  const [exportBusy, setExportBusy] = useState('')
  const [err, setErr] = useState('')
  const [stats, setStats] = useState({
    dealers: 0, areas: 0, storages: 0, banks: 0,
    salesOrders: 0, dealerContracts: 0, deliveryOrders: 0, deals: 0,
    mapCars: 0, availVins: 0, tonKhoTotal: 0,
    bankPms: 0, bankGrts: 0, bankMortages: 0, vatInvoices: 0,
    repairOrders: 0, stockIns: 0,
    wclaims: 0, warrantyReports: 0,
    recentOrders: [], recentRos: [], recentGrts: [],
    statusBreakdown: { approved: 0, pending: 0, inProgress: 0, rejected: 0 },
  })

  const loadAll = async () => {
    setLoading(true); setErr('')
    const safe = async (p, fb) => { try { return await p } catch { return fb } }
    try {
      const [
        dlr, area, sto, bnk,
        so, dc, doList, deals,
        mcars, avins, tk,
        pms, grts, mort, vat,
        ros, stin,
        wc, wrpt
      ] = await Promise.all([
        safe(api.dealers({}), { items: [], total: 0 }),
        safe(api.areas({}), { items: [], total: 0 }),
        safe(api.storages({}), { items: [], total: 0 }),
        safe(api.banks({}), { items: [], total: 0 }),
        safe(api.salesOrders({}), { items: [], total: 0 }),
        safe(api.dealerContracts({}), { items: [], total: 0 }),
        safe(api.deliveryOrders({}), { items: [], total: 0 }),
        safe(api.dealsManageSearch({}), { items: [], total: 0 }),
        safe(api.whMapCars({}), { items: [], total: 0 }),
        safe(api.whAvailVins({}), { items: [], total: 0 }),
        safe(api.whTonKho({ page: 1, pageSize: 20 }), { total: 0, summary: {} }),
        safe(api.bankPms({}), { items: [], total: 0 }),
        safe(api.bankGrts({}), { items: [], total: 0 }),
        safe(api.bankMortages({}), { items: [], total: 0 }),
        safe(api.vatInvoices({}), { items: [], total: 0 }),
        safe(api.repairOrders({}), { items: [], total: 0 }),
        safe(api.serStockIns({}), { items: [], total: 0 }),
        safe(api.wclaims({}), { items: [], total: 0 }),
        safe(api.warrantyReportsHtc({}), { items: [], total: 0 }),
      ])

      const allStatuses = [
        ...(so.items || []).map(x => x.status),
        ...(dc.items || []).map(x => x.status),
        ...(doList.items || []).map(x => x.status),
        ...(grts.items || []).map(x => x.status),
        ...(pms.items || []).map(x => x.paymentStatus),
        ...(ros.items || []).map(x => x.status),
        ...(wc.items || []).map(x => x.status),
      ]
      let approved = 0, pending = 0, inProgress = 0, rejected = 0
      for (const s of allStatuses) {
        const u = String(s || '').toUpperCase()
        if (['A', 'A2', 'F', 'FNS', 'PAID', 'APPROVED', 'PAID_WC'].includes(u)) approved++
        else if (['P', 'CRE', 'PRT', 'SUBMITTED'].includes(u)) pending++
        else if (['R', 'C', 'REJ', 'REJECTED'].includes(u)) rejected++
        else inProgress++
      }

      setStats({
        dealers: dlr.total || dlr.items.length,
        areas: area.total || area.items.length,
        storages: sto.total || sto.items.length,
        banks: bnk.total || bnk.items.length,
        salesOrders: so.total || so.items.length,
        dealerContracts: dc.total || dc.items.length,
        deliveryOrders: doList.total || doList.items.length,
        deals: deals.total || deals.items.length,
        mapCars: mcars.total || mcars.items.length,
        availVins: avins.total || avins.items.length,
        tonKhoTotal: tk?.summary?.totalCars ?? tk?.total ?? (tk?.items?.length || 0),
        bankPms: pms.total || pms.items.length,
        bankGrts: grts.total || grts.items.length,
        bankMortages: mort.total || mort.items.length,
        vatInvoices: vat.total || vat.items.length,
        repairOrders: ros.total || ros.items.length,
        stockIns: stin.total || stin.items.length,
        wclaims: wc.total || wc.items.length,
        warrantyReports: wrpt.total || wrpt.items.length,
        recentOrders: (so.items || []).slice(0, 6),
        recentRos: (ros.items || []).slice(0, 6),
        recentGrts: (grts.items || []).slice(0, 6),
        statusBreakdown: { approved, pending, inProgress, rejected },
      })
    } catch (e) {
      setErr(e.message)
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => { loadAll() }, [])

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

  const handleOverviewExport = async (kind) => {
    setExportBusy(kind)
    setErr('')
    try {
      if (kind === 'xlsx') {
        await downloadExportFile('/api/export/overview.xlsx', 'BaoCao_TongHop_VanHanh.xlsx')
      } else {
        await downloadExportFile('/api/export/overview.pdf', 'BaoCao_TongHop_VanHanh.pdf')
      }
    } catch (e) {
      setErr(e.message || 'Không thể kết xuất báo cáo tổng hợp.')
    } finally {
      setExportBusy('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Bảng điều khiển Điều hành Doanh nghiệp"
        subtitle={`Số liệu trực tuyến từ 7 phân hệ cốt lõi, Vận hành & Nghiệp vụ đối chiếu (${SCREENS_CATALOG.length.toLocaleString('vi-VN')} màn hình chuẩn hóa)`}
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleOverviewExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleOverviewExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'Tải PDF'}
            </button>
            <button type="button" className="btn sm ghost" onClick={() => nav('/mod/closure')}>Nghiệp vụ Đối chiếu 100%</button>
            <button type="button" className="btn sm" onClick={loadAll}>{loading ? 'Đang đồng bộ...' : 'Làm mới số liệu'}</button>
          </div>
        }
      />
      {err && <Flash msg={{ ok: false, text: err }} onClose={() => setErr('')} />}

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
            <span>{fmtNum(stats.bankMortages)} Thế chấp · {fmtNum(stats.vatInvoices)} VAT</span>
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
            <span>{fmtNum(stats.stockIns)} phiếu nhập phụ tùng</span>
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
