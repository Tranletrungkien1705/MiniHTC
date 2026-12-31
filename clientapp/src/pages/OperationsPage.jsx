import React, { useCallback } from 'react'
import { exportTablePdf, exportTableXlsx } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText, PageHeader, ScreenListPanel, TabBar, useQueryTab } from '../components/UiKit'
import { useVinaPageExport } from '../vinacore-ui'
import './htc-operations-presentation.css'

const OPS_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'operations' || s.mod === 'system')
const BASELINE_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'baseline')

export default function OperationsPage() {
  const [tab, setTab] = useQueryTab('ops', ['ops', 'baseline'])

  const buildExportPayload = useCallback(() => {
    const list = tab === 'ops' ? OPS_SCREENS : BASELINE_SCREENS
    const title = tab === 'ops'
      ? 'Danh mục Chức năng Vận hành & Phân quyền'
      : 'Danh mục Chức năng Nền tảng'
    return {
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
  }, [tab])

  useVinaPageExport({
    title: tab === 'ops' ? 'Danh mục Chức năng Vận hành & Phân quyền' : 'Danh mục Chức năng Nền tảng',
    onExportExcel: () => exportTableXlsx(buildExportPayload()),
    onExportPdf: () => exportTablePdf(buildExportPayload()),
  }, [buildExportPayload, tab])

  return (
    <div className="htc-ops-presentation">
      <PageHeader
        title="Vận hành, Phân quyền & Màn hình Nền tảng"
        subtitle={`Tổng hợp ${OPS_SCREENS.length + BASELINE_SCREENS.length} chức năng vận hành hệ thống và màn hình nền tảng`}
      />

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
