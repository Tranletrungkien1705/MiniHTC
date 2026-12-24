// Automotive ERP overview laid out as a control room: the plant (scene/assembly.js) is the main screen, the readouts are around it.
import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api, downloadExportFile, fmtDate, fmtMoney, fmtNum, isAuthenticated, startSsoLogin } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { StatusBadge } from '../components/UiKit'
import { VinaWorkflowMap, useVinaPageExport } from '../vinacore-ui'
import { VinaScene } from '../scene/VinaScene.jsx'

const modCounts = { reports: SCREENS_CATALOG.filter((s) => s.mod === 'reports').length }

export default function DashboardPage() {
  const nav = useNavigate()
  const [authed, setAuthed] = useState(null)
  const [data, setData] = useState(null)
  const [failed, setFailed] = useState(false)
  const [activeStepId, setActiveStepId] = useState(() => { try { return sessionStorage.getItem('minihtc_active_step') || 'b1' } catch { return 'b1' } })
  const stats = data || {}
  const exec = stats.executiveMetrics || {}

  const load = useCallback(async () => {
    const ok = await isAuthenticated()
    setAuthed(ok)
    if (!ok) { setData(null); return }
    try { setData(await api.dashboardSummary()); setFailed(false) } catch { setFailed(true) }
  }, [])
  useEffect(() => {
    load()
    const events = ['minihtc:auth-changed', 'minihtc:copilot-confirmed', 'vinacore:refresh']
    events.forEach((e) => window.addEventListener(e, load))
    return () => events.forEach((e) => window.removeEventListener(e, load))
  }, [load])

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
    try { sessionStorage.setItem('minihtc_active_step', step.id) } catch { /* private mode: the step is just not remembered */ }
    if (step.route) nav(step.route)
  }, [nav])

  const line = useMemo(() => {
    if (!data) return []
    const e = data.executiveMetrics || {}
    return [
      { label: 'Đơn đại lý', value: data.salesOrders, wait: e.soPending, to: '/mod/sales?tab=so' },
      { label: 'Bảo lãnh', value: data.bankGrts, wait: e.grtExpiring30Days, note: 'sắp đáo hạn', to: '/mod/finance?tab=grt' },
      { label: 'Ghép số khung', value: data.availVins, to: '/mod/warehouse?tab=mapvin' },
      { label: 'Lệnh xuất xe', value: data.deliveryOrders, wait: e.doPending, to: '/mod/sales?tab=do' },
      { label: 'Xưởng sửa chữa', value: data.repairOrders, wait: e.roActiveCount, note: 'đang sửa', to: '/mod/service?tab=ro' },
      { label: 'Bảo hành', value: data.wclaims, wait: e.wclaimPendingCount, to: '/mod/warranty?tab=claims' },
    ]
  }, [data])
  const items = useMemo(() => line.map((x) => ({ label: x.label, note: `${fmtNum(x.value)}${x.wait ? `, ${fmtNum(x.wait)} ${x.note || 'chờ duyệt'}` : ''}` })), [line])
  const empty = data && !line.some((x) => x.value)

  const todo = [
    { n: exec.soPending, text: 'đơn đại lý chờ duyệt', to: '/mod/sales?tab=so' },
    { n: exec.doPending, text: 'lệnh chờ xuất xe', to: '/mod/sales?tab=do' },
    { n: exec.grtExpiring30Days, text: 'bảo lãnh đáo hạn trong 30 ngày', to: '/mod/finance?tab=grt', due: true },
    { n: exec.wclaimPendingCount, text: 'bảo hành chờ thẩm định', to: '/mod/warranty?tab=claims' },
  ]
  const money = [
    { v: exec.dcTotalAmount, text: 'Hợp đồng đại lý', to: '/mod/sales?tab=dc' },
    { v: exec.dealsRevenue, text: 'Bán lẻ', to: '/mod/sales' },
    { v: exec.grtTotalAmount, text: 'Ngân hàng bảo lãnh', to: '/mod/finance?tab=grt' },
    { v: exec.pmTotalAmount, text: 'Đã thu qua ngân hàng', to: '/mod/finance?tab=pm' },
    { v: exec.roTotalRevenue, text: 'Doanh thu xưởng', to: '/mod/service?tab=ro' },
  ]
  const lists = [
    { title: 'Đơn mới của đại lý', to: '/mod/sales?tab=so', rows: stats.recentOrders?.map((o) => ({ key: o.soCode, main: o.soCode, status: o.status, sub: o.dealerCode, end: fmtDate(o.createdDate || o.createdAt) })) },
    { title: 'Xe đang ở xưởng', to: '/mod/service?tab=ro', rows: stats.recentRos?.map((r) => ({ key: r.rONo || r.roNo, main: r.licensePlate || r.rONo || r.roNo, status: r.status, sub: r.cusName, end: fmtMoney(r.total) })) },
    { title: 'Bảo lãnh vừa mở', to: '/mod/finance?tab=grt', rows: stats.recentGrts?.map((g) => ({ key: g.guaranteeNo, main: g.guaranteeNo, status: g.status, sub: `${g.bankCode || ''} ${g.dealerCode || ''}`.trim(), end: fmtMoney(g.totalAmount) })) },
  ]

  useVinaPageExport({
    title: 'Tổng quan điều hành',
    onExportExcel: () => downloadExportFile('/api/export/overview.xlsx', 'BaoCao_TongHop_VanHanh.xlsx'),
    onExportPdf: () => downloadExportFile('/api/export/overview.pdf', 'BaoCao_TongHop_VanHanh.pdf'),
  }, [])

  return (
    <div className="cr" data-dash="bang-dieu-khien">
      {authed === false && (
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
      {failed && <p className="cr-fail" role="alert">{data ? 'Chưa cập nhật được, đang hiện số liệu cũ.' : 'Không tải được số liệu.'} <button type="button" className="cr-link" onClick={load}>Thử lại</button></p>}

      <section className="cr-room">
        <div className="cr-hero">
          {data
            ? <><h1><strong>{fmtNum(data.tonKhoTotal)}</strong>xe trong kho</h1><p>{fmtNum(data.mapCars - data.tonKhoTotal)} xe đã giao khỏi kho</p></>
            : <h1>{authed === false ? 'Đăng nhập để xem số liệu' : failed ? 'Chưa có số liệu' : 'Đang tải số liệu'}</h1>}
        </div>
        <div className="cr-screen">
          <VinaScene load={() => import('../scene/assembly.js')} data={line} items={items} onPick={(i) => line[i] && nav(line[i].to)} label="Dây chuyền, mỗi trạm là một công đoạn" />
          {empty && <p className="cr-none">Dây chuyền chưa có xe nào</p>}
        </div>
        <ul className="cr-todo" aria-label="Việc cần làm ngay">
          {data ? todo.map((t) => <li key={t.text} className={t.due && t.n > 0 ? 'due' : ''}><Link to={t.to}><span>{t.text}</span><b>{fmtNum(t.n)}</b></Link></li>) : !failed && authed !== false && <li className="cr-wait" role="status" aria-label="Đang tải" />}
        </ul>
        {data && <div className="cr-row">{money.map((m) => <Link key={m.text} to={m.to}><b>{fmtMoney(m.v)}</b>{m.text}</Link>)}</div>}
      </section>

      {data && (
        <div className="cr-lists">
          {lists.map((l) => (
            <section key={l.title}>
              <div className="cr-head"><h2>{l.title}</h2><Link className="cr-link" to={l.to}>Xem tất cả</Link></div>
              {l.rows?.length ? (
                <ul>{l.rows.map((r) => <li key={r.key}><b>{r.main}</b><span><StatusBadge value={r.status} /></span><small>{r.sub || 'Chưa ghi tên'}</small><small>{r.end}</small></li>)}</ul>
              ) : <p className="cr-note">Chưa có mục nào.</p>}
            </section>
          ))}
        </div>
      )}

      <VinaWorkflowMap
        title="Quy trình từ nhập xe đến bảo hành"
        steps={workflowSteps}
        activeStepId={activeStepId}
        onSelectStep={handleSelectWorkflowStep}
        defaultCollapsed
      />
    </div>
  )
}
