import React from 'react'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { PageHeader, ScreenListPanel, TabBar, useQueryTab } from '../components/UiKit'

const OPS_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'operations')
const BASELINE_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'baseline')

export default function OperationsPage() {
  const [tab, setTab] = useQueryTab('ops', ['ops', 'baseline'])

  return (
    <div>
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
