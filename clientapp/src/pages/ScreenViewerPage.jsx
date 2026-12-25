import React from 'react'
import { useParams } from 'react-router-dom'
import ParityClosurePage from './ParityClosurePage'
import RearCbTranspReqManagePage from './RearCbTranspReqManagePage'
import ParityScreenRenderer from '../components/ParityScreenRenderer'
import LegacyScreenRenderer from '../components/LegacyScreenRenderer'

/**
 * Bộ định tuyến màn hình nghiệp vụ 100% Pure React SPA (không dùng iframe/HTML tĩnh).
 * - closure_*       -> ParityClosurePage
 * - parity/*.html   -> ParityScreenRenderer (/parity/parity-meta.json + /api/parity/{code})
 * - legacy *.html   -> LegacyScreenRenderer (/legacy-schemas.json + API thực tế / parity fallback)
 */
export default function ScreenViewerPage({ forcedFile = '' }) {
  const params = useParams()
  const raw = forcedFile || params['*'] || params.fileName || ''
  const decoded = decodeURIComponent(raw).replace(/^\/+/, '')

  if (decoded.startsWith('closure_')) {
    return <ParityClosurePage initialScreen={decoded} />
  }

  if (decoded.startsWith('parity/')) {
    return <ParityScreenRenderer fileName={decoded} />
  }

  if (decoded === 'wh_mng_rearcb_transpreq.html') {
    return <RearCbTranspReqManagePage />
  }

  return <LegacyScreenRenderer fileName={decoded} />
}
