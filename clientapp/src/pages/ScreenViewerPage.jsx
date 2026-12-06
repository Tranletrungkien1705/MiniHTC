import React, { useEffect, useState } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { ensureToken } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import ParityClosurePage from './ParityClosurePage'

/**
 * Trình hiển thị màn hình đối chiếu 1:1 bên trong Workspace React (hỗ trợ cả iframe HTML và trang Parity Closure).
 */
export default function ScreenViewerPage() {
  const { fileName } = useParams()
  const nav = useNavigate()
  const decoded = decodeURIComponent(fileName || '')
  const meta = SCREENS_CATALOG.find(s => s.file === decoded)
  const [token, setToken] = useState('')
  const [reloadKey, setReloadKey] = useState(0)

  useEffect(() => {
    ensureToken(false).then(t => setToken(t || ''))
  }, [decoded])

  if (decoded.startsWith('closure_')) {
    return <ParityClosurePage initialScreen={decoded} />
  }

  const srcUrl = decoded ? `/${decoded}${token ? `?token=${encodeURIComponent(token)}` : ''}` : ''

  return (
    <div style={{ display: 'flex', flexDirection: 'column', flex: 1 }}>
      <div className="iframe-bar">
        <div className="row" style={{ flexWrap: 'wrap' }}>
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <div>
            <b>{meta?.title || decoded}</b>
            <span className="muted mono" style={{ marginLeft: 8, fontSize: 12 }}>/{decoded}</span>
            {meta?.badge && <span className="pill" style={{ marginLeft: 8 }}>{meta.badge}</span>}
          </div>
        </div>
        <div className="row">
          <button type="button" className="btn xs ghost" onClick={() => setReloadKey(k => k + 1)}>Tải lại khung</button>
          <a className="btn xs" href={srcUrl} target="_blank" rel="noreferrer">Mở tab độc lập</a>
        </div>
      </div>

      <div className="iframe-wrap">
        {srcUrl && <iframe key={`${decoded}_${reloadKey}_${Boolean(token)}`} src={srcUrl} title={meta?.title || decoded} />}
      </div>
    </div>
  )
}
