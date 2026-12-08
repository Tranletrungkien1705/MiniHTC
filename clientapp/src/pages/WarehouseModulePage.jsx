import React, { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, exportTablePdf, exportTableXlsx, fmtDate, fmtNum, isAuthenticated, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, Modal, PageHeader, Pager, PickerField, ScreenListPanel, TabBar, useClientPager, useQueryTab } from '../components/UiKit'

const WH_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'warehouse')

export default function WarehouseModulePage() {
  const nav = useNavigate()
  const [tab, setTab] = useQueryTab('tonkho', ['tonkho', 'mapvin', 'xuatkho', 'screens'])
  const [msg, setMsg] = useState(null)
  const [exportBusy, setExportBusy] = useState('')

  // 1. TonKho
  const [tkFilter, setTkFilter] = useState({ tDate: todayIso(), modelCode: '', specCode: '' })
  const [tkData, setTkData] = useState({ items: [], summary: {}, total: 0 })
  const [tkDetail, setTkDetail] = useState(null)

  // 2. MapVIN
  const [cars, setCars] = useState([])
  const [vins, setVins] = useState([])
  const [selCar, setSelCar] = useState(null)
  const [selVin, setSelVin] = useState(null)
  const [mapQ, setMapQ] = useState({ modelCode: '', specCode: '', q: '' })

  // 3. XuatKho
  const [xkFilter, setXkFilter] = useState({ dealerCode: '', modelCode: '', soCode: '' })
  const [xkData, setXkData] = useState({ items: [], total: 0 })
  const [xkDetail, setXkDetail] = useState(null)

  const loadTonKho = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.whTonKho({ ...tkFilter, includeDetails: true, page: 1, pageSize: 200 }); setTkData(r || { items: [], summary: {} }) }
    catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadMapData = async () => {
    if (!(await isAuthenticated())) return
    try {
      const [c, v] = await Promise.all([api.whMapCars(mapQ), api.whAvailVins(mapQ)])
      setCars(c.items); setVins(v.items)
      setSelCar(c.items[0] || null)
      setSelVin(v.items[0] || null)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadXuatKho = async () => {
    if (!(await isAuthenticated())) return
    try { const r = await api.whXuatKho({ ...xkFilter, page: 1, pageSize: 200 }); setXkData(r || { items: [] }) }
    catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    const run = () => {
      if (tab === 'tonkho') loadTonKho()
      else if (tab === 'mapvin') loadMapData()
      else if (tab === 'xuatkho') loadXuatKho()
    }
    run()
    window.addEventListener('minihtc:auth-changed', run)
    return () => window.removeEventListener('minihtc:auth-changed', run)
  }, [tab])

  const tkPager = useClientPager(tkData.items || [], 15)
  const carsPager = useClientPager(cars, 15)
  const vinsPager = useClientPager(vins, 15)
  const xkPager = useClientPager(xkData.items || [], 15)

  const executeMap = async () => {
    if (!selCar || !selVin) { setMsg({ ok: false, text: 'Hãy chọn 1 xe đặt hàng và 1 số khung (VIN) khả dụng.' }); return }
    try {
      await api.whMapVin({ items: [{ carId: selCar.carId, vin: selVin.vin }] })
      setMsg({ ok: true, text: `Đã ghép VIN ${selVin.vin} → ${selCar.carId}` })
      loadMapData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const executeUnmap = async () => {
    if (!selCar?.vin) { setMsg({ ok: false, text: 'Xe đang chọn chưa được ghép VIN.' }); return }
    try {
      await api.whUnmapVin({ items: [{ carId: selCar.carId, vin: selCar.vin }] })
      setMsg({ ok: true, text: `Đã hủy ghép VIN ${selCar.vin} khỏi ${selCar.carId}` })
      loadMapData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setMsg(null)
    try {
      let payload
      if (tab === 'tonkho') {
        const items = tkData.items || []
        payload = {
          title: 'Báo cáo Tồn kho Xe phân tuổi',
          subtitle: `Tính đến ${tkFilter.tDate} — Tổng ${items.length} xe`,
          sheetName: 'TonKhoPhanTuoi',
          columns: ['VIN', 'Model', 'Spec', 'Màu', 'Kho', 'Ngày nhập', 'Tuổi tồn (ngày)'],
          rows: items.map(r => [r.vin || r.carId || '—', r.modelCode || '—', r.specCode || '—', r.colorCode || '—', r.storageCode || r.storageCodeCurrent || '—', fmtDate(r.inputDate || r.stockInDate), String(r.ageDays ?? r.tonKhoDays ?? '—')]),
        }
      } else if (tab === 'mapvin') {
        payload = {
          title: 'Danh sách Xe đặt hàng & VIN khả dụng MapVIN',
          subtitle: `${cars.length} xe đặt hàng · ${vins.length} VIN khả dụng`,
          sheetName: 'MapVIN',
          columns: ['Mã xe', 'Đại lý', 'Model', 'Spec', 'Màu', 'VIN hiện tại'],
          rows: cars.map(c => [c.carId || '', c.dealerCode || '', c.modelCode || '', c.specCode || '', c.colorCode || '', c.vin || '—']),
        }
      } else if (tab === 'xuatkho') {
        const items = xkData.items || []
        payload = {
          title: 'Báo cáo Xuất nhập kho Xe Pivot',
          subtitle: `Tổng ${items.length} bản ghi xuất kho`,
          sheetName: 'XuatKhoXe',
          columns: ['Số DO', 'VIN', 'Đại lý', 'Model', 'Spec', 'Ngày xuất'],
          rows: items.map(r => [r.doNo || r.deliveryOrderNo || '—', r.vin || r.carId || '—', r.dealerCode || '—', r.modelCode || '—', r.specCode || '—', fmtDate(r.dlvOutDate || r.approvedDate2)]),
        }
      } else {
        payload = {
          title: 'Danh mục Màn hình Kho xe & Nhập khẩu',
          subtitle: `Tổng số ${WH_SCREENS.length} màn hình`,
          sheetName: 'ManHinhKhoXe',
          columns: ['STT', 'Tên màn hình', 'Mã chức năng'],
          rows: WH_SCREENS.map((s, i) => [String(i + 1), cleanScreenText(s.title) || s.title, s.file]),
        }
      }
      if (kind === 'xlsx') await exportTableXlsx(payload)
      else await exportTablePdf(payload)
      setMsg({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'}: ${payload.title}.` })
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không thể kết xuất dữ liệu.' })
    } finally {
      setExportBusy('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Kho xe & Nhập khẩu"
        subtitle="Tồn kho phân tuổi, Ghép VIN thủ công (MapVIN) và Theo dõi Xuất nhập kho"
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'In / Tải PDF'}
            </button>
          </div>
        }
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'tonkho', label: 'Tồn kho phân tuổi', count: (tkData.items || []).length },
          { key: 'mapvin', label: 'MapVIN thủ công', count: cars.length },
          { key: 'xuatkho', label: 'Xuất nhập kho Pivot', count: (xkData.items || []).length },
          { key: 'screens', label: 'Danh mục màn Kho & XNK', count: WH_SCREENS.length },
        ]}
      />

      {tab === 'tonkho' && (
        <div className="card">
          <div className="filter-bar">
            <div className="f-item"><label>Tính đến ngày</label><input type="date" value={tkFilter.tDate} onChange={e => setTkFilter({ ...tkFilter, tDate: e.target.value })} /></div>
            <div className="f-item"><PickerField label="Model" type="model" value={tkFilter.modelCode} onChange={v => setTkFilter({ ...tkFilter, modelCode: v })} /></div>
            <div className="f-item"><PickerField label="Spec" type="spec" value={tkFilter.specCode} onChange={v => setTkFilter({ ...tkFilter, specCode: v })} /></div>
            <button type="button" className="btn sm" onClick={loadTonKho}>Xem tồn kho</button>
          </div>
          <div className="toolbar">
            <span className="pill">Tổng dòng: {fmtNum(tkData.total ?? (tkData.items?.length || 0))}</span>
            {tkData.summary?.totalCars !== undefined && <span className="pill ok">Tổng xe tồn: {fmtNum(tkData.summary.totalCars)}</span>}
          </div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>VIN</th><th>Model</th><th>Spec</th><th>Màu</th><th>Kho</th><th>Ngày nhập</th><th>Tuổi tồn</th></tr></thead>
              <tbody>
                {tkPager.slice.map((r, i) => (
                  <tr key={r.vin || i} className="clickable" onClick={() => setTkDetail(r)}>
                    <td className="mono"><b>{r.vin || r.carId || '—'}</b></td>
                    <td>{r.modelCode || '—'}</td>
                    <td>{r.specCode || '—'}</td>
                    <td>{r.colorCode || '—'}</td>
                    <td>{r.storageCode || r.storageCodeCurrent || '—'}</td>
                    <td>{fmtDate(r.inputDate || r.stockInDate)}</td>
                    <td>{r.ageDays ?? r.tonKhoDays ?? '—'}</td>
                  </tr>
                ))}
                {(tkData.items || []).length === 0 && <tr><td colSpan={7} className="muted center">Không có dữ liệu tồn kho.</td></tr>}
              </tbody>
            </table>
          </div>
          <Pager page={tkPager.page} pageSize={tkPager.pageSize} total={tkPager.total} pageSizeOptions={tkPager.pageSizeOptions} onPageSize={tkPager.setPageSize} onPage={tkPager.setPage} />

          {tkDetail && (
            <Modal
              title={`Chi tiết Xe tồn kho: ${tkDetail.vin || tkDetail.carId || ''}`}
              onClose={() => setTkDetail(null)}
              footer={
                <>
                  <button
                    type="button"
                    className="btn sm ghost"
                    style={{ marginRight: 'auto' }}
                    onClick={() => {
                      setMapQ(p => ({ ...p, q: tkDetail.vin || '' }))
                      setTkDetail(null)
                      setTab('mapvin')
                    }}
                  >
                    → Mở ghép MapVIN
                  </button>
                  <button type="button" className="btn sm" onClick={() => setTkDetail(null)}>Đóng</button>
                </>
              }
            >
              <div className="dl">
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{tkDetail.vin || '—'}</span></div>
                <div className="dl-item"><span className="k">Mã xe</span><span className="v mono">{tkDetail.carId || '—'}</span></div>
                <div className="dl-item"><span className="k">Model</span><span className="v">{tkDetail.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Phiên bản Spec</span><span className="v">{tkDetail.specCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Mã màu</span><span className="v">{tkDetail.colorCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Kho hiện tại</span><span className="v">{tkDetail.storageCode || tkDetail.storageCodeCurrent || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày nhập kho</span><span className="v">{fmtDate(tkDetail.inputDate || tkDetail.stockInDate)}</span></div>
                <div className="dl-item"><span className="k">Tuổi tồn (ngày)</span><span className="v">{tkDetail.ageDays ?? tkDetail.tonKhoDays ?? '—'}</span></div>
              </div>
            </Modal>
          )}
        </div>
      )}

      {tab === 'mapvin' && (
        <>
          <div className="card">
            <div className="toolbar">
              <PickerField label="Lọc Model" type="model" value={mapQ.modelCode} onChange={v => setMapQ({ ...mapQ, modelCode: v })} />
              <PickerField label="Lọc Spec" type="spec" value={mapQ.specCode} onChange={v => setMapQ({ ...mapQ, specCode: v })} />
              <div><label>Từ khóa</label><input value={mapQ.q} onChange={e => setMapQ({ ...mapQ, q: e.target.value })} placeholder="Mã xe / VIN / Số SO..." /></div>
              <button type="button" className="btn sm" style={{ marginTop: 18 }} onClick={loadMapData}>Tải danh sách</button>
              <button type="button" className="btn sm success" style={{ marginTop: 18 }} onClick={executeMap}>Ghép VIN đã chọn</button>
              {selCar?.vin && (
                <button type="button" className="btn sm danger" style={{ marginTop: 18 }} onClick={executeUnmap}>Hủy ghép VIN</button>
              )}
            </div>
          </div>

          <div className="split-2">
            <div className="card">
              <h3 className="card-title" style={{ marginBottom: 8 }}>Xe đặt hàng chờ MapVIN ({cars.length})</h3>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Mã xe</th><th>ĐL</th><th>Model</th><th>Spec</th><th>Màu</th><th>VIN hiện tại</th></tr></thead>
                  <tbody>
                    {carsPager.slice.map(c => (
                      <tr key={c.carId} className={`clickable ${selCar?.carId === c.carId ? 'selected-row' : ''}`} onClick={() => setSelCar(c)}>
                        <td className="mono"><b>{c.carId}</b></td>
                        <td>{c.dealerCode}</td>
                        <td>{c.modelCode}</td>
                        <td>{c.specCode}</td>
                        <td>{c.colorCode}</td>
                        <td className="mono">{c.vin || '—'}</td>
                      </tr>
                    ))}
                    {cars.length === 0 && <tr><td colSpan={6} className="muted center">Không có xe chờ MapVIN.</td></tr>}
                  </tbody>
                </table>
              </div>
              <Pager page={carsPager.page} pageSize={carsPager.pageSize} total={carsPager.total} pageSizeOptions={carsPager.pageSizeOptions} onPageSize={carsPager.setPageSize} onPage={carsPager.setPage} />
            </div>

            <div className="card">
              <h3 className="card-title" style={{ marginBottom: 8 }}>VIN khả dụng trong kho ({vins.length})</h3>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>VIN</th><th>Model</th><th>Spec</th><th>Màu</th><th>Kho</th></tr></thead>
                  <tbody>
                    {vinsPager.slice.map(v => (
                      <tr key={v.vin} className={`clickable ${selVin?.vin === v.vin ? 'selected-row' : ''}`} onClick={() => setSelVin(v)}>
                        <td className="mono"><b>{v.vin}</b></td>
                        <td>{v.modelCode}</td>
                        <td>{v.specCode}</td>
                        <td>{v.colorCode}</td>
                        <td>{v.storageCodeCurrent || '—'}</td>
                      </tr>
                    ))}
                    {vins.length === 0 && <tr><td colSpan={5} className="muted center">Không có VIN khả dụng.</td></tr>}
                  </tbody>
                </table>
              </div>
              <Pager page={vinsPager.page} pageSize={vinsPager.pageSize} total={vinsPager.total} pageSizeOptions={vinsPager.pageSizeOptions} onPageSize={vinsPager.setPageSize} onPage={vinsPager.setPage} />
            </div>
          </div>
        </>
      )}

      {tab === 'xuatkho' && (
        <div className="card">
          <div className="filter-bar">
            <div className="f-item"><PickerField label="Đại lý" type="dealer" value={xkFilter.dealerCode} onChange={v => setXkFilter({ ...xkFilter, dealerCode: v })} /></div>
            <div className="f-item"><PickerField label="Model" type="model" value={xkFilter.modelCode} onChange={v => setXkFilter({ ...xkFilter, modelCode: v })} /></div>
            <div className="f-item"><label>Số SO</label><input value={xkFilter.soCode} onChange={e => setXkFilter({ ...xkFilter, soCode: e.target.value })} /></div>
            <button type="button" className="btn sm" onClick={loadXuatKho}>Tra cứu Xuất kho</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Số DO</th><th>VIN</th><th>Đại lý</th><th>Model</th><th>Spec</th><th>Ngày xuất</th></tr></thead>
              <tbody>
                {xkPager.slice.map((r, i) => (
                  <tr key={`${r.doNo || ''}_${r.vin || i}`} className="clickable" onClick={() => setXkDetail(r)}>
                    <td className="mono"><b>{r.doNo || r.deliveryOrderNo || '—'}</b></td>
                    <td className="mono">{r.vin || r.carId || '—'}</td>
                    <td>{r.dealerCode || '—'}</td>
                    <td>{r.modelCode || '—'}</td>
                    <td>{r.specCode || '—'}</td>
                    <td>{fmtDate(r.dlvOutDate || r.approvedDate2)}</td>
                  </tr>
                ))}
                {(xkData.items || []).length === 0 && <tr><td colSpan={6} className="muted center">Không có dữ liệu xuất kho.</td></tr>}
              </tbody>
            </table>
          </div>
          <Pager page={xkPager.page} pageSize={xkPager.pageSize} total={xkPager.total} pageSizeOptions={xkPager.pageSizeOptions} onPageSize={xkPager.setPageSize} onPage={xkPager.setPage} />
          {xkDetail && (
            <Modal
              title={`Chi tiết Xuất kho: ${xkDetail.doNo || xkDetail.deliveryOrderNo || xkDetail.vin || ''}`}
              onClose={() => setXkDetail(null)}
              footer={
                <>
                  <button type="button" className="btn sm ghost" style={{ marginRight: 'auto' }} onClick={() => { setXkDetail(null); nav('/mod/sales?tab=do') }}>
                    → Xem Lệnh xuất xe (DO)
                  </button>
                  <button type="button" className="btn sm" onClick={() => setXkDetail(null)}>Đóng</button>
                </>
              }
            >
              <div className="dl">
                <div className="dl-item"><span className="k">Số lệnh xuất DO</span><span className="v mono">{xkDetail.doNo || xkDetail.deliveryOrderNo || '—'}</span></div>
                <div className="dl-item"><span className="k">Số khung VIN</span><span className="v mono">{xkDetail.vin || xkDetail.carId || '—'}</span></div>
                <div className="dl-item"><span className="k">Đại lý nhận</span><span className="v">{xkDetail.dealerCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Model</span><span className="v">{xkDetail.modelCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Phiên bản Spec</span><span className="v">{xkDetail.specCode || '—'}</span></div>
                <div className="dl-item"><span className="k">Ngày xuất kho</span><span className="v">{fmtDate(xkDetail.dlvOutDate || xkDetail.approvedDate2)}</span></div>
              </div>
            </Modal>
          )}
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={WH_SCREENS} title="Danh mục màn hình Kho & Nhập khẩu" />}
    </div>
  )
}
