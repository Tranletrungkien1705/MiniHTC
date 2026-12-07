import React, { useEffect, useState } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { ensureToken, getStoredToken } from '../api'
import { SCREENS_CATALOG } from '../data/screensCatalog'
import { cleanScreenText } from '../components/UiKit'
import ParityClosurePage from './ParityClosurePage'

/**
 * Trình hiển thị màn hình nghiệp vụ bên trong không gian làm việc.
 */
export default function ScreenViewerPage() {
  const { fileName } = useParams()
  const nav = useNavigate()
  const decoded = decodeURIComponent(fileName || '')
  const meta = SCREENS_CATALOG.find(s => s.file === decoded)
  const [token, setToken] = useState(() => getStoredToken())
  const [reloadKey, setReloadKey] = useState(0)

  useEffect(() => {
    let alive = true
    const syncAuth = () => {
      ensureToken(false).then(t => {
        if (!alive) return
        setToken(t || '')
        setReloadKey(k => k + 1)
      })
    }
    ensureToken(false).then(t => { if (alive) setToken(t || '') })
    window.addEventListener('minihtc:auth-changed', syncAuth)
    return () => {
      alive = false
      window.removeEventListener('minihtc:auth-changed', syncAuth)
    }
  }, [decoded])

  if (decoded.startsWith('closure_')) {
    return <ParityClosurePage initialScreen={decoded} />
  }

  const cleanTitle = cleanScreenText(meta?.title || decoded) || 'Màn hình nghiệp vụ'
  const validToken = token && token !== '__cookie__' ? token : ''
  const srcUrl = decoded ? `/${decoded}${validToken ? `?token=${encodeURIComponent(validToken)}` : ''}` : ''

  const handleFrameLoad = (e) => {
    try {
      const doc = e.currentTarget.contentDocument
      if (!doc) return

      // Xóa bỏ nhãn dev nội bộ (port 1:1 / tên class WinForms) khỏi header nhúng
      const h1List = doc.querySelectorAll('h1, h2, .muted, .sub, p')
      h1List.forEach(el => {
        if (!el.textContent) return
        if (/port\s*1:1/i.test(el.textContent)) {
          el.querySelectorAll('span.muted, span').forEach(sp => {
            if (/port\s*1:1/i.test(sp.textContent || '')) sp.remove()
          })
          if (/port\s*1:1/i.test(el.textContent)) {
            el.textContent = el.textContent
              .replace(/\s*\(port\s*1:1[^)]*\)/gi, '')
              .replace(/port\s*1:1[^—\-\n]*/gi, '')
              .trim()
          }
        }
      })

      // Chuẩn hóa giao diện khung nhúng đồng bộ với không gian làm việc
      if (!doc.getElementById('minihtc-workspace-style')) {
        const style = doc.createElement('style')
        style.id = 'minihtc-workspace-style'
        style.textContent = `
          :root { color-scheme: light !important; }
          body {
            background: #f8fafc !important;
            color: #0f172a !important;
            font-family: 'Be Vietnam Pro', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif !important;
            max-width: 1400px !important;
            margin: 14px auto !important;
            padding: 0 16px 24px !important;
          }
          h1 { font-size: 18px !important; font-weight: 700 !important; color: #002c5f !important; margin-bottom: 10px !important; }
          .card { background: #ffffff !important; border: 1px solid #e5e7eb !important; border-radius: 12px !important; box-shadow: 0 1px 2px rgba(15,23,42,0.04) !important; }
          table { background: #ffffff !important; border-collapse: collapse !important; }
          th { background: #f8fafc !important; color: #334155 !important; font-weight: 700 !important; border-bottom: 1px solid #e5e7eb !important; opacity: 1 !important; }
          td { border-bottom: 1px solid #f1f5f9 !important; }
          input, select { background: #ffffff !important; color: #0f172a !important; border: 1px solid #cbd5e1 !important; border-radius: 7px !important; }
          button.primary { background: #002c5f !important; border-color: #002c5f !important; color: #ffffff !important; }
        `
        doc.head?.appendChild(style)
      }
    } catch {
      // Bỏ qua nếu iframe chưa sẵn sàng
    }
  }

  return (
    <div style={{ display: 'flex', flexDirection: 'column', flex: 1 }}>
      <div className="iframe-bar">
        <div className="row" style={{ flexWrap: 'wrap' }}>
          <button type="button" className="btn xs gray" onClick={() => nav(-1)}>← Quay lại</button>
          <div>
            <b>{cleanTitle}</b>
          </div>
        </div>
        <div className="row">
          <button type="button" className="btn xs ghost" onClick={() => setReloadKey(k => k + 1)}>Tải lại</button>
          <a className="btn xs" href={srcUrl} target="_blank" rel="noreferrer">Mở tab mới</a>
        </div>
      </div>

      <div className="iframe-wrap">
        {srcUrl && (
          <iframe
            key={`${decoded}_${reloadKey}_${Boolean(token)}`}
            src={srcUrl}
            title={cleanTitle}
            onLoad={handleFrameLoad}
          />
        )}
      </div>
    </div>
  )
}
