import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import { readRoute, savedPreview } from './map/usePlan'
import { routeMeters } from './map/profileMath'
import { atlasOverviewUrl } from './map/tileMath'
import type { Atlas, Point, Summary } from './model'
import { plannedColor, sketchBox, sketchHeight, sketchPath, sketchPosition, sketchWidth, travelColors, type Sketch } from './routeSketch'
import { mapName, metric, t } from './text'
import { useWorkspace } from './workspace'
import './routePreview.css'

function draw(canvas: HTMLCanvasElement, { route, plan, atlas, image }: Sketch) {
  const ctx = canvas.getContext('2d')
  if (!ctx) return
  ctx.setTransform(canvas.width / sketchWidth, 0, 0, canvas.height / sketchHeight, 0, 0)
  ctx.clearRect(0, 0, sketchWidth, sketchHeight)
  const { left, top, scale, project } = sketchBox(route, plan)
  if (image && atlas) {
    const px = scale * atlas.metersPerPixel
    ctx.drawImage(image, left, top, atlas.width * px, atlas.height * px)
  }
  ctx.lineCap = ctx.lineJoin = 'round'
  for (const [index, { points, gap }] of sketchPath(route, plan).entries()) {
    ctx.beginPath()
    for (const p of points) {
      const { x, y } = project(p)
      ctx.lineTo(x, y)
    }
    ctx.setLineDash(gap ? [4, 7] : [])
    ctx.lineWidth = 3.4
    ctx.strokeStyle = gap ? '#c5561d' : plan?.legs[index].travel === 'ground' ? travelColors.ground : travelColors.air
    ctx.stroke()
  }
  ctx.setLineDash([])
  const dot = ({ x, y }: Point, fill: string, label = '') => {
    const radius = label ? 9.5 : 2.8
    ctx.beginPath()
    ctx.roundRect(x - radius - (label.length > 1 ? 6 : 0), y - radius,
      radius * 2 + (label.length > 1 ? 12 : 0), radius * 2, radius)
    ctx.fillStyle = fill
    ctx.fill()
    ctx.strokeStyle = label ? '#fff' : plannedColor
    ctx.lineWidth = label ? 2 : 1.7
    ctx.stroke()
    if (label) {
      ctx.fillStyle = '#fff'
      ctx.font = '600 12px "Microsoft YaHei UI", sans-serif'
      ctx.textAlign = 'center'
      ctx.textBaseline = 'middle'
      ctx.fillText(label, x, y + .5)
    }
  }
  const points = route.points.map(project)
  for (const point of points) dot(point, '#fff')
  const start = points[0], end = points.at(-1)!
  if (route.loop || Math.hypot(start.x - end.x, start.y - end.y) < 23) dot(start, '#126a50', t('hover.both'))
  else {
    dot(start, '#126a50', t('hover.start'))
    dot(end, '#b7374b', t('hover.finish'))
  }
}

// Use the downsampled map overview for route hover cards. Keep decoded images only while the queue is open.
function atlasImage(atlas: Atlas, cache: Map<string, Promise<HTMLImageElement | undefined>>) {
  const url = atlasOverviewUrl(atlas)
  let promise = cache.get(url)
  if (!promise) {
    const image = new Image()
    image.decoding = 'async'
    image.src = url
    promise = image.decode().then(() => image, () => { cache.delete(url); return undefined })
    cache.set(url, promise)
    if (cache.size > 2) cache.delete(cache.keys().next().value!)
  }
  return promise
}

type Hover = { anchor: HTMLElement; row: Summary; sketch?: Sketch; failed?: boolean }
function Card({ anchor, row, sketch, failed }: Hover) {
  const panel = useRef<HTMLDivElement>(null)
  const canvas = useRef<HTMLCanvasElement>(null)
  useLayoutEffect(() => {
    const node = panel.current!
    const pos = sketchPosition(anchor.getBoundingClientRect(), node.offsetWidth, node.offsetHeight,
      window.innerWidth, window.innerHeight)
    node.style.left = pos.left + 'px'
    // Keep the pause and stop controls visible when hovering the running route.
    const header = anchor.closest('.page-body')?.getBoundingClientRect().top ?? 0
    node.style.top = Math.max(pos.top, Math.min(header + 10, window.innerHeight - node.offsetHeight - 12)) + 'px'
    if (canvas.current && sketch) draw(canvas.current, sketch)
  }, [anchor, sketch])
  const warning = !sketch ? '' : !sketch.plan ? 'hover.unplanned'
    : sketch.plan.legs.some(leg => leg.gap) ? 'hover.gap' : ''
  return createPortal(<div className="queue-route-preview" ref={panel} role="tooltip" data-map={row.mapId}>
    <div className="caption">
      <b className="line fill">{row.name}</b>
      <span className="tag">{mapName(row.mapId)}</span>
    </div>
    <div className="queue-route-preview-map">
      {sketch ? <>
        <canvas ref={canvas} width={sketchWidth * 2} height={sketchHeight * 2} aria-label={row.name} />
        {!sketch.image && <span className="tag">{t('hover.noMap')}</span>}
      </> : <small>{t(failed ? 'hover.failed' : 'hover.loading')}</small>}
    </div>
    <div className="caption">
      <small>{t(row.flight ? 'hover.sky' : 'hover.ground')} · {t('task.pointTotal', { n: row.pointCount })}
        {sketch?.route.loop && ' · ' + t('hover.loop')}</small>
      {warning ? <small>{t(warning)}</small> : sketch?.plan && <b>{metric(routeMeters(sketch.plan.distance, sketch.atlas?.unitsPerMeter))}</b>}
    </div>
  </div>, document.body)
}

export function RoutePreview({ root }: { root: RefObject<HTMLElement | null> }) {
  const { home } = useWorkspace()
  const [hover, show] = useState<Hover>()
  useEffect(() => {
    const container = root.current
    if (!container || !home) return
    const routes = new Map(home.routes.map(row => [row.id, row]))
    const atlases = home.atlases ?? [home.atlas]
    const cache = new Map<string, Sketch>()
    const images = new Map<string, Promise<HTMLImageElement | undefined>>()
    let active: HTMLElement | undefined
    let currentId = ''
    let timer = 0, version = 0
    function close() {
      window.clearTimeout(timer)
      active = undefined
      version++
      show(undefined)
    }
    function find(target: EventTarget | null) {
      if (!(target instanceof Element) || target.closest('button')) return
      return target.closest<HTMLElement>('[data-preview-route]') ?? undefined
    }
    function enter(event: FocusEvent | PointerEvent) {
      if ('buttons' in event && (event.buttons || event.pointerType === 'touch')) return close()
      const anchor = find(event.target)
      if (active === anchor) return
      close()
      const row = routes.get(anchor?.dataset.previewRoute ?? '')
      if (!anchor || !row) return
      active = anchor
      currentId = row.id
      const token = version
      timer = window.setTimeout(async () => {
        const saved = cache.get(row.id)
        show({ anchor, row, sketch: saved })
        if (saved) return
        const atlas = atlases.find(item => item.id === row.mapId && item.version === row.mapVersion)
        const image = atlas?.hasImage ? atlasImage(atlas, images) : undefined
        try {
          const route = await readRoute(row)
          if (version !== token) return
          if (!route.points.length) throw new Error('route.invalid')
          const plan = await savedPreview(row, atlas?.revision).catch(() => undefined)
          const sketch = { route, plan, atlas, image: await image }
          if (version !== token) return
          if (sketch.image && plan) {
            cache.set(row.id, sketch)
            if (cache.size > 24) cache.delete(cache.keys().next().value!)
          }
          show({ anchor, row, sketch })
        } catch {
          if (version === token) show({ anchor, row, failed: true })
        }
      }, 190)
    }
    const changed = new MutationObserver(() => {
      if (active && (!active.isConnected || active.dataset.previewRoute !== currentId)) close()
    })
    changed.observe(container, { subtree: true, childList: true, attributeFilter: ['data-preview-route'] })
    function leave(event: FocusEvent | PointerEvent) {
      if (active && find(event.relatedTarget) !== active) close()
    }
    function escape(event: KeyboardEvent) { if (event.key === 'Escape') close() }
    const controller = new AbortController()
    const { signal } = controller
    container.addEventListener('pointerover', enter, { signal })
    container.addEventListener('pointerout', leave, { signal })
    container.addEventListener('focusin', enter, { signal })
    container.addEventListener('focusout', leave, { signal })
    container.addEventListener('pointerdown', close, { signal })
    window.addEventListener('scroll', close, { capture: true, signal })
    window.addEventListener('blur', close, { signal })
    window.addEventListener('resize', close, { signal })
    window.addEventListener('keydown', escape, { signal })
    return () => { close(); changed.disconnect(); controller.abort() }
  }, [root, home])
  return hover && <Card {...hover} />
}
