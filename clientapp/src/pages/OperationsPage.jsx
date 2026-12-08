import React, { useState } from 'react'
import { exportTablePdf, exportTableXlsx } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, Flash, PageHeader, ScreenListPanel, TabBar, useQueryTab } from '../components/UiKit'

const OPS_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'operations' || s.mod === 'system')
const BASELINE_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'baseline')

export default function OperationsPage() {
  const [tab, setTab] = useQueryTab('ops', ['ops', 'baseline'])
  const [exportBusy, setExportBusy] = useState('')
  const [exportMsg, setExportMsg] = useState(null)

  const handleExport = async (kind) => {
    setExportBusy(kind)
    setExportMsg(null)
    try {
      const list = tab === 'ops' ? OPS_SCREENS : BASELINE_SCREENS
      const title = tab === 'ops'
        ? 'Danh mục Chức năng Vận hành & Phân quyền'
        : 'Danh mục Chức năng Nền tảng'
      const payload = {
        title,
        subtitle: `Tổng số ${list.length} chức năng`,
        sheetName: tab === 'ops' ? 'VanHanhPhanQuyen' : 'ManHinhNenTang',
        columns: ['STT', 'Tên chức năng', 'Phân nhóm', 'Mã tệp'],
        rows: list.map((s, idx) => [
          String(idx + 1),
          cleanScreenText(s.title) || s.title,
          cleanScreenText(s.badge) || (tab === 'ops' ? 'Vận hành' : 'Nền tảng'),
          s.file,
        ]),
      }
      if (kind === 'xlsx') await exportTableXlsx(payload)
      else await exportTablePdf(payload)
      setExportMsg({ ok: true, text: `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'} (${list.length} chức năng).` })
    } catch (e) {
      setExportMsg({ ok: false, text: e.message || 'Không thể kết xuất tệp.' })
    } finally {
      setExportBusy('')
    }
  }

  return (
    <div>
      <PageHeader
        title="Vận hành, Phân quyền & Màn hình Nền tảng"
        subtitle={`Tổng hợp ${OPS_SCREENS.length + BASELINE_SCREENS.length} chức năng vận hành hệ thống và màn hình nền tảng`}
        actions={
          <div className="row">
            <button type="button" className="btn sm success" disabled={Boolean(exportBusy)} onClick={() => handleExport('xlsx')}>
              {exportBusy === 'xlsx' ? 'Đang xuất Excel...' : 'Xuất Excel (.xlsx)'}
            </button>
            <button type="button" className="btn sm ghost" disabled={Boolean(exportBusy)} onClick={() => handleExport('pdf')}>
              {exportBusy === 'pdf' ? 'Đang tạo PDF...' : 'Tải PDF'}
            </button>
          </div>
        }
      />
      {exportMsg && <Flash msg={exportMsg} onClose={() => setExportMsg(null)} />}

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'ops', label: 'Vận hành & Phân quyền', count: OPS_SCREENS.length },
          { key: 'baseline', label: 'Màn hình Nền tảng', count: BASELINE_SCREENS.length },
        ]}
      />

      {tab === 'ops' && <ScreenListPanel screens={OPS_SCREENS} title="Danh mục chức năng Vận hành & Tiện ích" />}
      {tab === 'baseline' && <ScreenListPanel screens={BASELINE_SCREENS} title="Danh mục chức năng Nền tảng" />}
    </div>
  )
}
