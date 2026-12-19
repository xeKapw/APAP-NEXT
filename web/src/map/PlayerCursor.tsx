import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { desktop, useSnapshot } from '../bridge'
import type { CursorItem } from '../model'
import { t } from '../text'
import './playerCursor.css'

export const builtins: CursorItem[] = [
  { id: '500185', no: '171', name: t('cursor.500185'), variants: ['500185', 'ys500185', 'ys2500185', 'ys3500185'] },
  { id: '500360', no: '175', name: t('cursor.500360'), variants: ['500360', 'ys500360'] },
]
export type Range = 'off' | '60' | '90'
type Preferences = { cursor: string; item?: CursorItem; range: Range }

const key = 'map.player.v1'
const listeners = new Set<() => void>()
function load(): Preferences {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? '{}')
    const id = saved?.cursor
    const custom = saved?.item as CursorItem | undefined
    const item = builtins.find(b => b.variants.includes(id) || 'morph_' + b.id === id)
      ?? (custom && /^[0-9]{6}$/.test(custom.id) && typeof custom.name === 'string' && typeof custom.no === 'string'
        && Array.isArray(custom.variants) && custom.variants[0] === custom.id
        && custom.variants.every(v => typeof v === 'string' && /^(ys[0-9]{0,2})?[0-9]{6}$/.test(v) && v.endsWith(custom.id))
        && (custom.variants.includes(id) || id === 'morph_' + custom.id) ? custom : undefined)
    return { item, cursor: item ? id : 'default', range: saved?.range === 'off' || saved?.range === '90' ? saved.range : '60' }
  } catch { return { cursor: 'default', range: '60' } }
}
let preferences = load()
function subscribe(fn: () => void) {
  listeners.add(fn)
  return () => { listeners.delete(fn) }
}
export function usePlayer() {
  return useSyncExternalStore(subscribe, () => preferences)
}
export function savePlayer(patch: Partial<Preferences>) {
  preferences = { ...preferences, ...patch }
  try { localStorage.setItem(key, JSON.stringify(preferences)) } catch { /* Keep the session selection. */ }
  for (const notify of listeners) notify()
}

export function variantLabel(item: CursorItem, id: string) {
  if (id === item.id) return t('cursor.original')
  if (id.startsWith('morph_')) return t('cursor.morph')
  return t('cursor.shiny', { n: item.variants.length > 2 ? item.variants.indexOf(id) : '' })
}

// The browser preview has no WebView resource handler.
export const browserIndex = desktop ? undefined : () => import('../../../content/games/azur-promilia/kibo/v1/cursors.json')
  .then(({ default: index }) => index)

function spriteUrl(id: string, urls?: Record<string, string>) {
  if (!desktop) return urls?.[id]
  const path = builtins.some(b => b.id === id) ? '/icons/cursor-' : '/cursors/'
  return 'https://atlas.next.invalid' + path + id + '.png'
}

// Use the decoded strips only. A missing color must not introduce a blank interval.
function Sprite({ id, item, flip, fallback }: {
  id: string; item: CursorItem; flip?: boolean; fallback: React.ReactNode
}) {
  const wrap = useRef<HTMLSpanElement>(null)
  const [loaded, setLoaded] = useState<string[]>([])
  const [failed, setFailed] = useState<string[]>([])
  const [urls, setUrls] = useState<Record<string, string>>()
  useEffect(() => {
    if (browserIndex) void browserIndex().then(index => setUrls(index.urls), () => setUrls({}))
  }, [])
  const ids = id.startsWith('morph_') ? item.variants : [id]
  const broken = failed.length === ids.length
  useEffect(() => {
    const images = Array.from(wrap.current?.querySelectorAll<HTMLCanvasElement>('canvas[data-ready]') ?? [])
    const n = images.length
    if (n < 2) return
    const effects = images.map((image, i) => image.animate([
      { opacity: 1, offset: 0 }, { opacity: 1, offset: .65 / n }, { opacity: 0, offset: 1 / n },
      { opacity: 0, offset: 1 - .35 / n }, { opacity: 1, offset: 1 },
    ], { duration: n * 2400, delay: (i - n) * 2400, iterations: Infinity }))
    return () => effects.forEach(effect => effect.cancel())
  }, [loaded])
  if (broken) return <span className="cursor-unavailable" title={t('cursor.unavailable')}>{fallback}</span>
  return <span className="cursor-frame" ref={wrap} style={{ transform: flip && loaded.length ? 'scaleX(-1)' : undefined }}>
    {!loaded.length && fallback}
    {ids.map(variant => <span className="cursor-strip" key={variant}>
      <canvas data-ready={loaded.includes(variant) || undefined} aria-hidden="true" />
      <img hidden src={spriteUrl(variant, urls)} alt="" draggable={false}
      referrerPolicy="no-referrer"
      decoding="async"
      onLoad={event => {
        const image = event.currentTarget
        const canvas = image.previousElementSibling as HTMLCanvasElement
        const size = image.naturalHeight
        const frames = image.naturalWidth / size
        // Transparent gutters isolate neighbouring frames before the strip is mirrored and outlined.
        const pad = Math.ceil(size / 8)
        const stride = size + 2 * pad
        const ctx = canvas.getContext('2d')
        if (!ctx || !Number.isInteger(frames) || frames < 1) {
          setFailed(prev => [...prev, variant])
          return
        }
        canvas.width = frames * stride
        canvas.height = size
        for (let i = 0; i < frames; i++)
          ctx.drawImage(image, i * size, 0, size, size, i * stride + pad, 0, size, size)
        canvas.style.left = -100 * pad / size + '%'
        canvas.style.animationTimingFunction = 'steps(' + frames + ')'
        setLoaded(prev => prev.includes(variant) ? prev : [...prev, variant])
      }}
      onError={() => setFailed(prev => [...prev, variant])} />
    </span>)}
  </span>
}

function Arrow({ angle = 0 }: { angle?: number }) {
  return <svg className="measured-heading" aria-hidden="true" viewBox="0 0 24 24" style={{ transform: 'rotate(' + angle + 'deg)' }}>
    <path d="M11.25 2.9 Q12 .9 12.75 2.9 L20.1 20.5 Q20.7 22.1 19.1 21.3 L12.8 17.6 Q12 17.1 11.2 17.6 L4.9 21.3 Q3.3 22.1 3.9 20.5 Z"
      fill="#f59e0b" stroke="#0b1018" strokeWidth="2" strokeLinejoin="round" />
  </svg>
}

export function PreviewCursor({ id, item }: { id: string; item?: CursorItem }) {
  const arrow = <Arrow />
  return item ? <Sprite key={id} id={id} item={item} fallback={arrow} /> : arrow
}

function SurpriseMark({ kind, small = false }: { kind: 'special' | 'egg'; small?: boolean }) {
  // Draw each slant on its own pixel grid so the outline and dot stay crisp at rest.
  return <svg className={'cursor-bang ' + kind + (small ? ' small' : '')} focusable="false"
    viewBox={small ? '0 0 11 15' : '0 0 10 19'} shapeRendering="crispEdges">
    <path className="bang-outline" d={small
      ? 'M7 0h2v1h1v1h1v3h-1v1H9v1H8v1H7v1H6v1H3V9H2V7h1V6h1V4h1V3h1V1h1Z M1 11h2v1h1v2H3v1H1v-1H0v-2h1Z'
      : 'M5 0h4v1h1v3H9v2H8v2H7v2H6v2H5v1H1v-3h1V7h1V4h1V1h1Z M1 14h3v1h1v3H4v1H1v-1H0v-3h1Z'} />
    <path d={small
      ? 'M7 1h1v1h1v1h1v1H9v1H8v1H7v1H6v1H5v1H4V8H3V7h1V6h1V4h1V3h1Z M1 12h2v2H1Z'
      : 'M5 1h4v2H8v2H7v2H6v2H5v2H4v1H2V10h1V7h1V4h1Z M2 15h1v1h1v1H3v1H2v-1H1v-1h1Z'} />
  </svg>
}

function DiscoveryPop() {
  const snapshot = useSnapshot()
  const entries = snapshot?.logs
  const scope = String(snapshot?.runId ?? '') + '/' + snapshot?.mapId
  const seen = useRef({ scope, since: Date.now(), keys: new Set<string>() })
  const [alert, show] = useState<{ id: string; special: boolean; egg: boolean }>()
  useEffect(() => {
    if (seen.current.scope !== scope) {
      seen.current = { scope, since: Date.now(), keys: new Set() }
      show(undefined)
    }
    if (!entries || snapshot?.state !== 'running') return
    const current = seen.current
    const fresh = entries.filter(entry => {
      if (entry.key !== 'discovery.special' && entry.key !== 'discovery.egg') return false
      const at = Date.parse(entry.time)
      const key = entry.time + entry.key + entry.detail
      if (at < current.since || Date.now() - at > 3000 || current.keys.has(key)) return false
      current.keys.add(key)
      return true
    })
    if (fresh.length) show({ id: fresh.map(e => e.time + e.key).join('/'),
      special: fresh.some(e => e.key === 'discovery.special'), egg: fresh.some(e => e.key === 'discovery.egg') })
  }, [scope, entries, snapshot?.state])
  useEffect(() => {
    if (!alert) return
    const timer = window.setTimeout(() => show(undefined), 1550)
    return () => window.clearTimeout(timer)
  }, [alert])
  if (!alert) return null
  const big = alert.special ? 'special' : 'egg'
  const small = alert.egg ? 'egg' : 'special'
  return <span key={alert.id} className="cursor-pop" aria-hidden="true">
    <SurpriseMark kind={big} />
    <SurpriseMark kind={small} small />
  </span>
}

export function PlayerCursor({ heading, camera }: { heading?: number | null; camera?: number | null }) {
  const { cursor, item } = usePlayer()
  const angle = ((heading ?? 0) % 360 + 360) % 360
  const arrow = <i className={'measured-pin' + (heading == null ? ' stationary' : '')}>
    {heading != null && <Arrow angle={angle} />}
  </i>
  return <i className="map-player" title={item?.name ?? t('cursor.default')}>
    {camera != null && <i className="measured-fov" style={{ transform: 'rotate(' + camera + 'deg)' }} />}
    {item ? <i className="animated-player">
      <Sprite key={cursor} id={cursor} item={item} flip={angle > 0 && angle < 180} fallback={arrow}/>
      {heading != null && <i className="cursor-bearing" style={{ transform: 'rotate(' + angle + 'deg)' }} />}
    </i> : arrow}
    <DiscoveryPop />
  </i>
}
