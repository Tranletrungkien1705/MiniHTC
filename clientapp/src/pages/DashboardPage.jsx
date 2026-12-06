import React, { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, fmtDate, fmtMoney, fmtNum } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, PageHeader, StatusBadge } from '../components/UiKit'

export default function DashboardPage() {
  const nav = useNavigate()
  const [loading, setLoading] = useState(true)
  const [err, setErr] = useState('')
  const [stats, setStats] = useState({
    dealers: 0, areas: 0, storages: 0, banks: 0,
    salesOrders: 0, dealerContracts: 0, deliveryOrders: 0, deals: 0,
    mapCars: 0, availVins: 0, tonKhoTotal: 0,
    bankPms: 0, bankGrts: 0, bankMortages: 0, vatInvoices: 0,
    repairOrders: 0, stockIns: 0,
    wclaims: 0, warrantyReports: 0,
    recentOrders: [], recentRos: [], recentGrts: []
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
  }

  return (
    <div>
      <PageHeader
        title="Tổng quan Hệ thống MiniHTC"
        subtitle={`Dashboard số liệu thực từ 7 phân hệ nghiệp vụ + Operations (${SCREENS_CATALOG.length} màn hình chuẩn 1:1)`}
        actions={<button type="button" className="btn sm ghost" onClick={loadAll}>{loading ? 'Đang tải...' : 'Làm mới số liệu'}</button>}
      />
      {err && <Flash msg={{ ok: false, text: err }} onClose={() => setErr('')} />}

      <div className="kpi-grid">
        <div className="kpi" onClick={() => nav('/mod/sales')}>
          <span className="l">Bán hàng (Sales)</span>
          <span className="v">{fmtNum(stats.salesOrders)} SO · {fmtNum(stats.dealerContracts)} HĐ</span>
          <span className="s">{fmtNum(stats.deliveryOrders)} DO · {fmtNum(stats.deals)} Deal · {modCounts.sales} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/warehouse')}>
          <span className="l">Kho & Nhập khẩu</span>
          <span className="v">{fmtNum(stats.tonKhoTotal)} Tồn · {fmtNum(stats.availVins)} VIN</span>
          <span className="s">{fmtNum(stats.mapCars)} xe chờ MapVIN · {modCounts.warehouse} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/finance')}>
          <span className="l">Tài chính & Bảo lãnh</span>
          <span className="v">{fmtNum(stats.bankPms)} PM · {fmtNum(stats.bankGrts)} BL</span>
          <span className="s">{fmtNum(stats.bankMortages)} Thế chấp · {fmtNum(stats.vatInvoices)} VAT · {modCounts.finance} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/service')}>
          <span className="l">Dịch vụ Xưởng</span>
          <span className="v">{fmtNum(stats.repairOrders)} Lệnh RO</span>
          <span className="s">{fmtNum(stats.stockIns)} phiếu nhập PT · {modCounts.service} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/warranty')}>
          <span className="l">Bảo hành (Warranty)</span>
          <span className="v">{fmtNum(stats.wclaims)} Claims</span>
          <span className="s">{fmtNum(stats.warrantyReports)} BC Bảo hành HTC · {modCounts.warranty} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/master')}>
          <span className="l">Danh mục Master</span>
          <span className="v">{fmtNum(stats.dealers)} Đại lý</span>
          <span className="s">{fmtNum(stats.areas)} KV · {fmtNum(stats.storages)} Kho · {fmtNum(stats.banks)} NH · {modCounts.master} màn</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/reports')}>
          <span className="l">Trung tâm Báo cáo</span>
          <span className="v">{modCounts.reports} file / 133 BC</span>
          <span className="s">Báo cáo tổng hợp, Tồn kho, Bảo lãnh, Dịch vụ</span>
        </div>
        <div className="kpi" onClick={() => nav('/mod/operations')}>
          <span className="l">Vận hành & Baseline</span>
          <span className="v">{modCounts.operations} + {modCounts.baseline} màn</span>
          <span className="s">Quản trị phân quyền, Job DMS40, 367 màn nền</span>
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
                  <tr key={o.soCode}>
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
                  <tr key={roNo}>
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
                <tr key={g.guaranteeNo}>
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
