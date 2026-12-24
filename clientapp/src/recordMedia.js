// Pictures and files of a record (a car model, a card, a customer's car). They live on the server; this module keeps a copy so pages can read them while drawing.
import { useEffect, useState } from 'react'
import { apiFetch } from './api'

const cache = {}; const timers = {}; const NONE = { imageUrl: '', mediaUrls: '' }
const oldKey = (kind, key) => `minihtc_${kind}_media_${key}`
const tell = () => window.dispatchEvent(new Event('record-media'))
const id = (key) => String(key ?? '').trim().toUpperCase()

export const getMedia = (kind, key) => cache[kind]?.[id(key)] || NONE

export function saveMedia(kind, key, media) {
  const k = id(key); if (!kind || !k) return
  const next = { imageUrl: media?.imageUrl || '', mediaUrls: media?.mediaUrls || '' }
  cache[kind] = { ...cache[kind], [k]: next }; tell()
  clearTimeout(timers[kind + k]) // typing a link should not send one request per letter
  timers[kind + k] = setTimeout(() => apiFetch(`/api/record-media/${encodeURIComponent(kind)}/${encodeURIComponent(k)}`, { method: 'PUT', body: next }).catch((e) => window.alert(`Chưa lưu được ảnh: ${e.message}`)), 600)
}

/** Loads the pictures of one kind and redraws the page when they change. Pictures kept in this browser by older versions are sent to the server once. */
export function useRecordMedia(kind) {
  const [, draw] = useState(0)
  useEffect(() => {
    const on = () => draw((n) => n + 1); window.addEventListener('record-media', on)
    if (kind) apiFetch(`/api/record-media/${encodeURIComponent(kind)}`).then((r) => {
      cache[kind] = Object.fromEntries((r?.items || []).map((x) => [id(x.key), x]))
      try {
        const prefix = oldKey(kind, '')
        for (const name of Object.keys(localStorage).filter((n) => n.startsWith(prefix))) {
          const key = name.slice(prefix.length); const raw = localStorage.getItem(name) || ''
          if (raw && !cache[kind][id(key)]) saveMedia(kind, key, raw.startsWith('{') ? JSON.parse(raw) : { mediaUrls: raw })
          localStorage.removeItem(name)
        }
      } catch { /* old copies that cannot be read stay where they are */ }
      tell()
    }).catch(() => { /* the page still works, it shows the drawn picture */ })
    return () => window.removeEventListener('record-media', on)
  }, [kind])
}

/** A chosen file as something that can be stored: photos are shrunk to 1000 px, videos and PDF go to the media vault. */
export async function readMedia(file) {
  if (file.type.startsWith('image/') && file.type !== 'image/svg+xml') {
    const bmp = await createImageBitmap(file); const k = Math.min(1, 1000 / Math.max(bmp.width, bmp.height))
    const c = document.createElement('canvas'); c.width = Math.round(bmp.width * k); c.height = Math.round(bmp.height * k)
    const g = c.getContext('2d'); g.fillStyle = '#ffffff'; g.fillRect(0, 0, c.width, c.height); g.drawImage(bmp, 0, 0, c.width, c.height)
    return c.toDataURL('image/webp', 0.82)
  }
  const body = new FormData(); body.append('file', file)
  const res = await fetch('/api/v1/vina-media/upload', { method: 'POST', body, credentials: 'same-origin' })
  const r = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(r.message || 'Không tải được tệp lên')
  return r.url
}

/** For <input type="file">: gives the stored address of the chosen file, or says why it failed. */
export const pickMedia = (done) => async (ev) => {
  const file = ev.target.files?.[0]; ev.target.value = ''; if (!file) return
  try { done(await readMedia(file)) } catch (e) { window.alert(e.message) }
}
