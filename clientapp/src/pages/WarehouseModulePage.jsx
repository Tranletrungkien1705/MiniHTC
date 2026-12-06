import React, { useEffect, useState } from 'react'
import { api, fmtDate, fmtNum, todayIso } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, PageHeader, PickerField, ScreenListPanel, TabBar, useQueryTab } from '../components/UiKit'

const WH_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'warehouse')

export default function WarehouseModulePage() {
  const [tab, setTab] = useQueryTab('tonkho', ['tonkho', 'mapvin', 'xuatkho', 'screens'])
  const [msg, setMsg] = useState(null)

  // 1. TonKho
  const [tkFilter, setTkFilter] = useState({ tDate: todayIso(), modelCode: '', specCode: '' })
  const [tkData, setTkData] = useState({ items: [], summary: {}, total: 0 })

  // 2. MapVIN
  const [cars, setCars] = useState([])
  const [vins, setVins] = useState([])
  const [selCar, setSelCar] = useState(null)
  const [selVin, setSelVin] = useState(null)
  const [mapQ, setMapQ] = useState({ modelCode: '', specCode: '', q: '' })

  // 3. XuatKho
  const [xkFilter, setXkFilter] = useState({ dealerCode: '', modelCode: '', soCode: '' })
  const [xkData, setXkData] = useState({ items: [], total: 0 })

  const loadTonKho = async () => {
    try { const r = await api.whTonKho({ ...tkFilter, includeDetails: true, page: 1, pageSize: 50 }); setTkData(r || { items: [], summary: {} }) }
    catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadMapData = async () => {
    try {
      const [c, v] = await Promise.all([api.whMapCars(mapQ), api.whAvailVins(mapQ)])
      setCars(c.items); setVins(v.items)
      if (c.items.length > 0) setSelCar(c.items[0])
      if (v.items.length > 0) setSelVin(v.items[0])
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const loadXuatKho = async () => {
    try { const r = await api.whXuatKho({ ...xkFilter, page: 1, pageSize: 50 }); setXkData(r || { items: [] }) }
    catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    if (tab === 'tonkho') loadTonKho()
    else if (tab === 'mapvin') loadMapData()
    else if (tab === 'xuatkho') loadXuatKho()
  }, [tab])

  const executeMap = async () => {
    if (!selCar || !selVin) { setMsg({ ok: false, text: 'Hãy chọn 1 xe (Car_Car) và 1 số khung (VIN) khả dụng.' }); return }
    try {
      await api.whMapVin({ items: [{ carId: selCar.carId, vin: selVin.vin }] })
      setMsg({ ok: true, text: `Đã ghép VIN ${selVin.vin} → CarId ${selCar.carId}` })
      loadMapData()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  return (
    <div>
      <PageHeader
        title="Kho & Nhập khẩu (Warehouse)"
        subtitle="Tồn kho phân tuổi, Ghép VIN thủ công (MapVIN), Báo cáo Xuất nhập kho & 64 màn wh_*.html"
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'tonkho', label: 'Tồn kho phân tuổi' },
          { key: 'mapvin', label: 'MapVIN thủ công', count: cars.length },
          { key: 'xuatkho', label: 'Xuất nhập kho Pivot' },
          { key: 'screens', label: '64 màn Kho & XNK', count: WH_SCREENS.length },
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
                {(tkData.items || []).slice(0, 80).map((r, i) => (
                  <tr key={r.vin || i}>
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
        </div>
      )}

      {tab === 'mapvin' && (
        <>
          <div className="card">
            <div className="toolbar">
              <PickerField label="Lọc Model" type="model" value={mapQ.modelCode} onChange={v => setMapQ({ ...mapQ, modelCode: v })} />
              <PickerField label="Lọc Spec" type="spec" value={mapQ.specCode} onChange={v => setMapQ({ ...mapQ, specCode: v })} />
              <div><label>Từ khóa</label><input value={mapQ.q} onChange={e => setMapQ({ ...mapQ, q: e.target.value })} placeholder="CarId / VIN / SO..." /></div>
              <button type="button" className="btn sm" style={{ marginTop: 18 }} onClick={loadMapData}>Tải danh sách</button>
              <button type="button" className="btn sm success" style={{ marginTop: 18 }} onClick={executeMap}>Ghép VIN đã chọn</button>
            </div>
          </div>

          <div className="split-2">
            <div className="card">
              <h3 className="card-title" style={{ marginBottom: 8 }}>Xe đặt hàng chờ MapVIN ({cars.length})</h3>
              <div className="table-wrap" style={{ maxHeight: 420, overflowY: 'auto' }}>
                <table>
                  <thead><tr><th>CarId</th><th>ĐL</th><th>Model</th><th>Spec</th><th>Màu</th><th>VIN hiện tại</th></tr></thead>
                  <tbody>
                    {cars.map(c => (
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
            </div>

            <div className="card">
              <h3 className="card-title" style={{ marginBottom: 8 }}>VIN khả dụng trong kho ({vins.length})</h3>
              <div className="table-wrap" style={{ maxHeight: 420, overflowY: 'auto' }}>
                <table>
                  <thead><tr><th>VIN</th><th>Model</th><th>Spec</th><th>Màu</th><th>Kho</th></tr></thead>
                  <tbody>
                    {vins.map(v => (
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
                {(xkData.items || []).slice(0, 80).map((r, i) => (
                  <tr key={`${r.doNo || ''}_${r.vin || i}`}>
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
        </div>
      )}

      {tab === 'screens' && <ScreenListPanel screens={WH_SCREENS} title="64 màn hình Kho & Nhập khẩu (wh_*.html)" />}
    </div>
  )
}
