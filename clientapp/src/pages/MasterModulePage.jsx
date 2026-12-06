import React, { useEffect, useState } from 'react'
import { api } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { Flash, Modal, PageHeader, PickerField, ScreenListPanel, StatusBadge, TabBar, useQueryTab } from '../components/UiKit'

const MST_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'master')

export default function MasterModulePage() {
  const [tab, setTab] = useQueryTab('dealers', ['dealers', 'areas', 'storages', 'banks', 'vehicles', 'generic', 'screens'])
  const [msg, setMsg] = useState(null)
  const [masterDetail, setMasterDetail] = useState(null)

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

  const loadDealers = async (q = dlQ) => {
    try { const r = await api.dealers({ q }); setDealers(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadAreas = async (q = arQ) => {
    try { const r = await api.areas({ q }); setAreas(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadStorages = async (q = stQ) => {
    try { const r = await api.storages({ q }); setStorages(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadBanks = async () => {
    try { const r = await api.banks({}); setBanks(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadVehicleCatalogs = async () => {
    try {
      const [m, s, c] = await Promise.all([api.carModels({ pageSize: 100 }), api.carSpecs({}), api.carColors({ pageSize: 100 })])
      setModels(m.items); setSpecs(s.items); setColors(c.items)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadCats = async () => {
    try {
      const r = await api.masterCategories()
      setCats(r.items)
      if (r.items.length > 0 && !selCat) setSelCat(r.items[0].cat)
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }
  const loadCatRows = async (cat = selCat) => {
    if (!cat) return
    try { const r = await api.masterList(cat, {}); setCatRows(r.items) } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  useEffect(() => {
    if (tab === 'dealers') loadDealers()
    else if (tab === 'areas') loadAreas()
    else if (tab === 'storages') loadStorages()
    else if (tab === 'banks') loadBanks()
    else if (tab === 'vehicles') loadVehicleCatalogs()
    else if (tab === 'generic') { loadCats(); loadCatRows() }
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

  return (
    <div>
      <PageHeader
        title="Danh mục Dữ liệu lõi (Master Data)"
        subtitle="Quản trị Đại lý, Khu vực, Kho xe, Ngân hàng, Model / Spec / Màu và các danh mục dùng chung"
      />
      {msg && <Flash msg={msg} onClose={() => setMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'dealers', label: 'Đại lý', count: dealers.length },
          { key: 'areas', label: 'Khu vực', count: areas.length },
          { key: 'storages', label: 'Kho xe', count: storages.length },
          { key: 'banks', label: 'Ngân hàng', count: banks.length },
          { key: 'vehicles', label: 'Model · Spec · Màu' },
          { key: 'generic', label: 'Danh mục chung (40+)' },
          { key: 'screens', label: 'Danh mục màn Master', count: MST_SCREENS.length },
        ]}
      />

      {tab === 'dealers' && (
        <>
          <form className="card" onSubmit={saveDealer}>
            <div className="section-h"><span>Thêm / Cập nhật Đại lý (Mst_Dealer)</span></div>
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
                  {dealers.map(d => (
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
                  {areas.map(a => (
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
                  {storages.map(s => (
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
                  {banks.map(b => (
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
            <div className="table-wrap" style={{ maxHeight: 380, overflowY: 'auto' }}>
              <table>
                <thead><tr><th>Mã</th><th>Tên Model</th><th>TT</th></tr></thead>
                <tbody>
                  {models.map(m => (
                    <tr key={m.modelCode} className="clickable" onClick={() => setMasterDetail({ kind: 'model', title: `Chi tiết Model: ${m.modelCode}`, data: m })}>
                      <td className="mono"><b>{m.modelCode}</b></td>
                      <td>{m.modelName}</td>
                      <td><StatusBadge value={m.flagActive} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <h3 className="card-title" style={{ marginBottom: 10 }}>Phiên bản Spec ({specs.length}) & Màu ({colors.length})</h3>
            <div className="table-wrap" style={{ maxHeight: 200, overflowY: 'auto', marginBottom: 12 }}>
              <table>
                <thead><tr><th>SpecCode</th><th>Model</th><th>Mô tả</th><th>Lắp ráp</th></tr></thead>
                <tbody>
                  {specs.slice(0, 60).map(s => (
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
            <div className="table-wrap" style={{ maxHeight: 200, overflowY: 'auto' }}>
              <table>
                <thead><tr><th>Mã màu</th><th>Model</th><th>Tên màu (VN)</th><th>Tên màu (EN)</th></tr></thead>
                <tbody>
                  {colors.slice(0, 60).map((c, idx) => (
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
          </div>
        </div>
      )}

      {tab === 'generic' && (
        <div className="card">
          <div className="toolbar">
            <label style={{ margin: 0 }}>Danh mục:</label>
            <select value={selCat} onChange={e => setSelCat(e.target.value)} style={{ minWidth: 320 }}>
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
                {catRows.map(r => (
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
            {masterDetail.kind === 'model' && (
              <>
                <div className="dl-item"><span className="k">Mã Model</span><span className="v mono">{masterDetail.data.modelCode}</span></div>
                <div className="dl-item"><span className="k">Tên Model</span><span className="v">{masterDetail.data.modelName}</span></div>
                <div className="dl-item"><span className="k">Trạng thái</span><span className="v"><StatusBadge value={masterDetail.data.flagActive} /></span></div>
              </>
            )}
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
