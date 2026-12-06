import React, { useState } from 'react'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { PageHeader, ScreenListPanel, TabBar, useQueryTab } from '../components/UiKit'

const OPS_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'operations')
const BASELINE_SCREENS = SCREENS_CATALOG.filter(s => s.mod === 'baseline')

export default function OperationsPage() {
  const [tab, setTab] = useQueryTab('ops', ['ops', 'baseline'])

  return (
    <div>
      <PageHeader
        title="Vận hành, Phân quyền & Màn hình Baseline (Operations)"
        subtitle={`74 màn Operations (ops_*.html) + 367 màn Baseline nền tảng = ${OPS_SCREENS.length + BASELINE_SCREENS.length} màn hình`}
      />

      <TabBar
        active={tab}
        onChange={setTab}
        tabs={[
          { key: 'ops', label: '74 màn Operations (ops_*.html)', count: OPS_SCREENS.length },
          { key: 'baseline', label: '367 màn Baseline nền tảng', count: BASELINE_SCREENS.length },
        ]}
      />

      {tab === 'ops' && <ScreenListPanel screens={OPS_SCREENS} title="74 màn hình Vận hành & Tiện ích (ops_*.html)" />}
      {tab === 'baseline' && <ScreenListPanel screens={BASELINE_SCREENS} title="367 màn hình Baseline (*.html)" />}
    </div>
  )
}
