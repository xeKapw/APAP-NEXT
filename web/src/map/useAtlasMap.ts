import { desktop, request } from '../bridge'
import { useRelief } from './TerrainMap'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import L from 'leaflet'
import type { Atlas, Point } from '../model'
import { pointLabel, t } from '../text'
import { boundsOf, coverageOpacity, fitAtlas, mapPanes, toPoint } from './Drawing'
import { atlasTileUrl, overviewZoom, TILE_CSS_SIZE, TILE_MAX_ZOOM, TILE_MIN_ZOOM, tileZoomRange } from './tileMath'

declare module 'leaflet' {
  interface MapOptions { unitsPerMeter?: number }
}

function setupPanes(map: L.Map) {
  const specs: Array<[string, string]> = [
    [mapPanes.coverage, '405'],
    [mapPanes.features, '410'],
    [mapPanes.route, '420'],
    [mapPanes.highlight, '425'],
    [mapPanes.track, '450'],
  ]
  for (const [name, zIndex] of specs) {
    const pane = map.createPane(name)
    pane.style.zIndex = zIndex
    if (name === mapPanes.coverage) pane.style.opacity = String(coverageOpacity)
    pane.style.pointerEvents = 'none'
  }
}

// 巡航、线路和发现都使用同一套世界坐标换算与底图比例。
const restored = new WeakSet<L.Map>()
export function hasSavedView(map: L.Map) { return restored.has(map) }

export function useAtlasMap(atlas: Atlas | undefined, imageVisible: boolean, page?: string) {
  const [map, setMap] = useState<L.Map>()
  const [imageError, setImageError] = useState(false)
  const [attempt, retry] = useState(0)
  const [follow, setFollow] = useState(false)
  const width = atlas?.width, height = atlas?.height, ratio = atlas?.metersPerPixel
  const box = useRef<HTMLDivElement>(null)
  const relief = useRelief()
  const terrain = useRef(relief)
  terrain.current = relief
  const coords = useRef<HTMLSpanElement>(null)
  const click = useRef<(point: Point) => void>(() => {})
  useLayoutEffect(() => {
    if (!box.current || !atlas || !width || !height || !ratio) return
    const bounds = boundsOf(atlas)
    const node = box.current
    const minimum = () => overviewZoom(atlas, node.clientWidth, node.clientHeight)
    const m = L.map(node, {
      unitsPerMeter: atlas.unitsPerMeter ?? 1, crs: L.CRS.Simple, minZoom: minimum(), maxZoom: TILE_MAX_ZOOM, zoomSnap: 0, zoomDelta: .5,
      wheelPxPerZoomLevel: 90, wheelDebounceTime: 25,
      maxBounds: bounds, maxBoundsViscosity: 1, preferCanvas: true,
      zoomControl: false, attributionControl: false, doubleClickZoom: false, trackResize: false,
    })
    setupPanes(m)
    fitAtlas(m, atlas)
    const stopFollowing = () => setFollow(false)
    m.on('dragstart boxzoomstart', stopFollowing)
    node.addEventListener('wheel', stopFollowing, { passive: true })
    m.on('click', e => click.current(toPoint(e.latlng)))
    if (coords.current) coords.current.title = t('map.xyz')
    let timer = 0, sample = 0
    const invalidate = () => {
      window.clearTimeout(timer)
      sample++
    }
    m.on('movestart mouseout', invalidate)
    m.on('mousemove', e => {
      invalidate()
      const field = coords.current
      if (!field) return
      const point = toPoint(e.latlng)
      const inside = bounds.contains(e.latlng)
      const base = inside ? terrain.current?.elevation(point) : undefined
      const xy = pointLabel(point)
      field.textContent = !inside ? t('map.outside') : base == null ? xy :
        xy + ' · ' + t('map.groundZ') + ' ' + t('unit.m', { n: base.toFixed(1) })
      if (!desktop || !inside) return
      const current = sample
      timer = window.setTimeout(async () => {
        try {
          const heights = await request('walkHeights', { mapId: atlas.id, x: point.x, y: point.y })
          if (sample !== current || field !== coords.current || !heights.length) return
          field.textContent = xy + ' · ' + t('map.walkHeights') + ' ' +
            heights.map(z => t('unit.m', { n: z.toFixed(1) })).join(' / ')
        } catch { /* Keep the bundled relief when local navigation data is unavailable. */ }
      }, 140)
    })
    // 让网格间距对应一个整刻度，拖动后网格原点仍对齐底图左上角。
    const canvas = m.getContainer().parentElement!
    function alignGrid() {
      const { x, y } = m.latLngToContainerPoint([0, 0])
      canvas.style.backgroundPosition = x + 'px ' + y + 'px, ' + x + 'px ' + y + 'px, center'
    }
    function rescale() {
      const zoom = m.getZoom() - m.getMinZoom()
      node.dataset.density = zoom < 1 ? 'far' : zoom >= 3 ? 'near' : 'normal'
      const pixels = m.options.crs!.scale(m.getZoom()) * (m.options.unitsPerMeter ?? 1)
      const factor = 10 ** Math.floor(Math.log10(76 / pixels))
      const meters = [1, 2, 5, 10].map(k => k * factor)
        .reduce((a, b) => Math.abs(76 - pixels * a) < Math.abs(76 - pixels * b) ? a : b)
      const spacing = meters * pixels + 'px'
      canvas.style.setProperty('--spacing', spacing)
      alignGrid()
    }
    m.on('zoomend', rescale)
    m.on('move', alignGrid)
    rescale()
    L.rectangle(bounds, { color: '#789888', weight: 1, opacity: .45, fill: false, interactive: false }).addTo(m)
    m.on('resize', () => {
      if (!node.clientWidth || !node.clientHeight) return
      const atMinimum = m.getZoom() <= m.getMinZoom()
      const zoom = minimum()
      // 先更新下限，再一次性恢复视角，避免 setMinZoom 触发额外的缩放动画。
      m.options.minZoom = zoom
      m.setView(m.getCenter(), atMinimum ? zoom : Math.max(m.getZoom(), zoom), { animate: false })
    })
    const size = new ResizeObserver(() => {
      if (node.clientWidth && node.clientHeight) m.invalidateSize({ animate: false })
    })
    // 收放侧栏时暂用较宽的地图尺寸，外层负责裁剪，让 Leaflet 只在端点重排。
    const shell = node.closest<HTMLElement>('.shell')
    function railTransition(event: TransitionEvent) {
      if (!shell || event.target !== shell || event.propertyName !== 'grid-template-columns') return
      if (event.type !== 'transitionrun') {
        node.style.removeProperty('width')
        node.style.removeProperty('left')
        node.style.removeProperty('translate')
        return
      }
      if (!canvas.clientWidth) return
      const style = getComputedStyle(shell)
      const extra = parseFloat(style.gridTemplateColumns) - parseFloat(style.getPropertyValue('--rail-small'))
      node.style.width = Math.ceil(canvas.clientWidth + extra) + 'px'
      node.style.left = '50%'
      node.style.translate = '-50% 0'
    }
    const transitions = ['transitionrun', 'transitionend', 'transitioncancel'] as const
    for (const event of transitions) shell?.addEventListener(event, railTransition)
    size.observe(node)
    setMap(m)
    return () => {
      for (const event of transitions) shell?.removeEventListener(event, railTransition)
      node.removeEventListener('wheel', stopFollowing)
      invalidate()
      size.disconnect()
      m.remove()
      setMap(undefined)
    }
  }, [atlas?.id, atlas?.unitsPerMeter, width, height, ratio])

  // Only explicit navigation is remembered. Following a task or inspecting a search result is temporary.
  useLayoutEffect(() => {
    if (!map || !atlas || !page || !map.getContainer().isConnected) return
    const key = ['apap.view.1', page, atlas.id, atlas.version].join('.')
    const bounds = boundsOf(atlas)
    map.invalidateSize({ animate: false })
    restored.delete(map)
    try {
      const view = JSON.parse(localStorage.getItem(key) || 'null')
      if (Array.isArray(view) && view.length === 3 && view.every(Number.isFinite) && bounds.contains([view[0], view[1]])) {
        map.setView([view[0], view[1]], view[2], { animate: false })
        restored.add(map)
      }
    } catch { /* Use the initial view. */ }
    if (!restored.has(map)) fitAtlas(map, atlas)
    const remember = () => {
      const { lat, lng } = map.getCenter()
      try { localStorage.setItem(key, JSON.stringify([lat, lng, map.getZoom()])) } catch { /* Session only. */ }
    }
    let wheelUntil = 0
    const wheel = () => { wheelUntil = performance.now() + 450 }
    const end = () => { if (performance.now() < wheelUntil) remember(); wheelUntil = 0 }
    const full = () => { restored.add(map); remember() }
    map.getContainer().addEventListener('wheel', wheel, { passive: true })
    map.on('dragend', remember).on('zoomend', end).on('overview', full)
    return () => {
      map.getContainer().removeEventListener('wheel', wheel)
      map.off('dragend', remember).off('zoomend', end).off('overview', full)
    }
  }, [map, page, atlas?.id, atlas?.version])

  const atlasId = atlas?.id, atlasRev = atlas?.revision, atlasHasImage = atlas?.hasImage
  useEffect(() => {
    if (!map || !atlas || !atlasHasImage || !imageVisible) return
    setImageError(false)
    const { minNativeZoom, maxNativeZoom } = tileZoomRange(atlas)
    const tiles = L.tileLayer(atlasTileUrl(atlas), {
      tileSize: TILE_CSS_SIZE,
      bounds: boundsOf(atlas),
      noWrap: true,
      minNativeZoom,
      maxNativeZoom,
      minZoom: TILE_MIN_ZOOM,
      maxZoom: TILE_MAX_ZOOM,
      keepBuffer: 4,
      updateWhenZooming: false,
      updateWhenIdle: false,
      zIndex: 0,
    })
    // 每侧多取一个源像素，分数缩放时覆盖相邻瓦片间的舍入缝。
    const overlap = ({ tile }: L.TileEvent) => {
      tile.style.width = tile.style.height = (TILE_CSS_SIZE + 1) + 'px'
      tile.style.margin = '-0.5px'
    }
    tiles.on('tileloadstart', overlap)
    let ok = 0, bad = 0
    const onLoading = () => { ok = 0; bad = 0 }
    const onTileLoad = () => { ok++ }
    const onTileError = () => { bad++ }
    const onLoad = () => {
      if (ok === 0 && bad > 0) setImageError(true)
      else if (ok > 0) setImageError(false)
    }
    tiles.on('loading', onLoading).on('tileload', onTileLoad).on('tileerror', onTileError).on('load', onLoad).addTo(map)
    return () => {
      tiles.off('loading', onLoading).off('tileload', onTileLoad).off('tileerror', onTileError).off('load', onLoad)
      tiles.off('tileloadstart', overlap)
      tiles.remove()
    }
  }, [map, atlasId, atlasRev, atlasHasImage, width, height, ratio, imageVisible, attempt])

  return { map, box, click, coords, imageError, retry, follow, setFollow }
}
