import L from 'leaflet'
import { createPortal } from 'react-dom'
import { PlayerCursor, usePlayer } from './PlayerCursor'
import { corridor, pulseRadius, segments } from './track'
import { followView, type FollowView } from './followView'
import { useRelief } from './TerrainMap'
import { useEffect, useLayoutEffect, useMemo, useRef } from 'react'
import type { Atlas, Plan, Point, Route, TrackPoint } from '../model'
import { useBatchTracks } from '../batchTracks'
import { useSnapshot } from '../bridge'
import { pointLabel, t } from '../text'
import type { Highlight } from '../workspace'
import { plannedColor } from '../routeSketch'
import { validWaypoint, type Editor } from './useEditor'

export const defaults = {
  image: true, path: true, features: true, points: true,
  egg: true, special: true, manual: true, otherRoutes: true,
  measured: true, coverage: true, prediction: true, rejoin: true, target: true, history: true,
}
export type Layers = typeof defaults
export const mapPanes = {
  coverage: 'coveragePane',
  features: 'featuresPane',
  route: 'routePane',
  highlight: 'highlightPane',
  track: 'trackPane',
} as const

export const coverageOpacity = .36
export const colors = {
  path: plannedColor, gap: '#d65835', roads: '#aa8158', fences: '#d35945',
  coverage: `rgba(212,80,82,${coverageOpacity})`, measured: '#d45052', prediction: '#c18508', rejoin: '#af62dc', target: '#de8121', history: '#d45052',
}
// 地图坐标以米表示，左上角为原点。Leaflet Simple CRS 的纬度方向相反。
export const latLng = ({ x, y }: Point) => L.latLng(-y, x)
export const toPoint = (p: L.LatLng): Point => ({ x: +p.lng.toFixed(2), y: +(-p.lat).toFixed(2) })
export const boundsOf = (a: Atlas) => L.latLngBounds([0, 0], [-a.height * a.metersPerPixel, a.width * a.metersPerPixel])
export function fitAtlas(map: L.Map, atlas: Atlas) {
  map.setView(boundsOf(atlas).getCenter(), map.getMinZoom(), { animate: false })
}
export function fitPoints(map: L.Map, ...batches: Point[][]) {
  const bounds = L.latLngBounds([])
  for (const points of batches) for (const point of points) {
    if (Number.isFinite(point.x) && Number.isFinite(point.y)) bounds.extend(latLng(point))
  }
  // 上方的图层筛选、右侧缩放按钮与底部编辑栏都占用画布空间。
  if (bounds.isValid()) map.fitBounds(bounds, {
    paddingTopLeft: [42, 116], paddingBottomRight: [82, 118], maxZoom: 3, animate: false,
  })
}

export function fitTrack(map: L.Map, focus: Highlight, coverage: boolean) {
  const pages = [...focus.track, ...focus.plans.map(({ route, plan }) => ({
    points: [...route.points, ...plan.legs.flatMap(leg => leg.path),
      ...route.points.flatMap(point => point.station?.sweep ?? [])] as TrackPoint[],
  }))]
  if (!coverage) return fitPoints(map, ...pages.map(page => page.points))
  const bounds = L.latLngBounds([])
  for (const page of pages) for (const p of page.points) {
    const r = p.pulse ? pulseRadius : corridor
    bounds.extend([-p.y - r, p.x - r])
    bounds.extend([-p.y + r, p.x + r])
  }
  if (bounds.isValid()) map.fitBounds(bounds, {
    paddingTopLeft: [22, 70], paddingBottomRight: [42, 52], maxZoom: 3, animate: false,
  })
}

export function useGroup(map: L.Map) {
  const group = useMemo(() => L.layerGroup(), [map])
  useEffect(() => {
    group.addTo(map)
    return () => { group.clearLayers(); group.remove() }
  }, [group, map])
  return group
}
function line(group: L.LayerGroup, points: Point[], color: string, weight: number, dashArray?: string, pane?: string) {
  return L.polyline(points.map(latLng), {
    color, weight, dashArray, pane, interactive: false, lineCap: 'round', lineJoin: 'round',
  }).addTo(group)
}
export function drawPlan(group: L.LayerGroup, route: Route, plan: Plan, highlight = false, layer?: number) {
  const paths: L.LatLng[][] = []
  const pane = highlight ? mapPanes.highlight : mapPanes.route
  for (const leg of plan.legs) {
    if (layer != null && leg.layer !== layer) continue
    if (leg.gap) {
      // 断路没有可行路径，保留告警，避免误画成可通行的实线。
      const a = route.points[leg.from], b = route.points[leg.to]
      if (a && b) line(group, [a, b], colors.gap, 3, '4 8', pane)
    } else if (leg.path.length) paths.push(leg.path.map(latLng))
  }
  for (const point of route.points) {
    if (layer != null && point.layer !== layer) continue
    if (point.station?.sweep?.length) paths.push([point, ...point.station.sweep, point].map(latLng))
  }
  if (paths.length) L.polyline(paths, {
    pane, color: highlight ? '#fff' : colors.path, weight: highlight ? 4.5 : 3.5, interactive: false,
  }).addTo(group)
}
function symbol(className: string, label = '') {
  const node = document.createElement('i')
  node.className = className
  node.textContent = label
  return node
}
export function pin(group: L.LayerGroup, point: Point, glyph: HTMLElement, title: string, options: L.MarkerOptions = {}, diameter = 24) {
  const icon = L.divIcon({
    className: 'map-symbol', html: glyph, iconSize: [diameter, diameter], iconAnchor: [diameter / 2, diameter / 2],
  })
  const interactive = !!options.draggable
  return L.marker(latLng(point), { icon, title, keyboard: interactive, interactive, ...options }).addTo(group)
}

type Props = {
  map: L.Map
  layers: Layers
  atlas: Atlas
  route?: Route
  plan?: Plan
  ed?: Editor
  focus?: Highlight
}
export function Drawing({ map, layers, atlas, route, plan, ed, focus }: Props) {
  const relief = useRelief()
  const paths = useGroup(map)
  const markers = useGroup(map)
  const feature = useGroup(map)
  const sketch = ed?.sketch
  const active = ed?.index
  const visibleLayer = ed?.visibleLayer
  const draftMode = !!ed
  const locked = ed?.busy
  const edits = useRef(ed)
  useLayoutEffect(() => { edits.current = ed }, [ed])

  useEffect(() => {
    if (route && layers.path && plan) drawPlan(paths, route, plan, false, visibleLayer)
    return () => { paths.clearLayers() }
  }, [route, plan, paths, layers.path, visibleLayer])

  useEffect(() => {
    if (!route || (!layers.points && !draftMode)) return
    const canEdit = draftMode && !locked && !sketch
    const limit = boundsOf(atlas)
    route.points.forEach((point, i) => {
      if (!validWaypoint(point) || (visibleLayer != null && point.layer !== visibleLayer)) return
      const selected = active === i
      if (point.station) {
        for (const key of ['soft','hard'] as const) {
          const polygon = point.station[key==='soft'?'inner':'outer']
          if (polygon?.length) {
            L.polygon(polygon.map(latLng),{color:key==='soft'?'#049e87':'#ee803d',weight:2,interactive:false,fillOpacity:.06}).addTo(markers)
            continue
          }
          const radius = point.station[key]
          if (radius > 0 && Number.isFinite(radius)) L.circle(latLng(point), {
            radius, weight:2, color:key==='soft'?'#049e87':'#ee803d', dashArray:key==='soft'?'5 4':undefined,
            interactive:false,fillOpacity:.06,
          }).addTo(markers)
        }
      }
      if (selected) L.circle(latLng(point), {
        radius: point.radius, color: colors.path, weight: 1.5, dashArray: '4 4', interactive: false, fillOpacity: .1,
      }).addTo(markers)
      if (point.teleport) {
        const tp = pin(markers, point.teleport, symbol('site-symbol tp'), t('map.teleport') + ' · ' + pointLabel(point.teleport, relief), { draggable: canEdit })
        tp.on('dragend', () => {
          if (limit.contains(tp.getLatLng())) edits.current?.patch({ teleport: toPoint(tp.getLatLng()) }, '', i)
          else tp.setLatLng(latLng(point.teleport!))
        })
      }
      if (!point.station && !selected && i > 0 && i < route.points.length - 1 && route.points.length > 180) {
        // 密集点保留 Canvas 命中区。点选后才创建可拖动的 DOM 标记。
        const dot = L.circleMarker(latLng(point), {
          pane: mapPanes.route, radius: 4, color: '#fff', fillColor: colors.path, fillOpacity: 1, weight: 1.5, interactive: canEdit, bubblingMouseEvents: false,
        }).addTo(markers)
        if (canEdit) dot.on('click', () => edits.current?.select(i, false))
        return
      }
      const label = t('editor.number', { n: i + 1 }) + ' · ' + t(point.station?'farm.base':'kind.' + point.kind) + ' · ' + pointLabel(point, relief)
      const marker = pin(markers, point, symbol('wp ' + (point.station ? 'station' : point.kind) + (selected ? ' selected' : ''), String(i + 1)), label,
        { draggable: canEdit, zIndexOffset: selected ? 800 : 0 })
      if (canEdit) marker.on('click', () => edits.current?.select(i, false)).on('dragend', () => {
        if (limit.contains(marker.getLatLng())) edits.current?.patch(toPoint(marker.getLatLng()), '', i)
        else marker.setLatLng(latLng(point))
      })
    })
    return () => { markers.clearLayers() }
  }, [route, active, markers, layers.points, draftMode, locked, sketch, atlas, edits, visibleLayer, relief])

  useEffect(() => {
    function draw(points: Point[], fence: boolean) {
      if (fence && points.length >= 3) {
        L.polygon(points.map(latLng), {
          pane: mapPanes.features, color: colors.fences, weight: 2, dashArray: '6 4', fillOpacity: .17, interactive: false,
        }).addTo(feature)
      } else line(feature, points, fence ? colors.fences : colors.roads, 3, '6 5', mapPanes.features)
    }
    if (route && (layers.features || draftMode)) {
      for (const type of ['roads', 'fences'] as const) {
        route[type].forEach((points, i) => {
          if (sketch?.type !== type || sketch.index !== i) draw(points, type === 'fences')
        })
      }
    }
    if (sketch) {
      draw(sketch.points, sketch.type === 'fences')
      sketch.points.forEach((point, i) => {
        const marker = pin(feature, point, symbol('handle ' + sketch.type), t('unit.ordinal', { n: i + 1 }),
          { draggable: true, zIndexOffset: 1000 })
        marker.on('dragend', () => {
          if (boundsOf(atlas).contains(marker.getLatLng())) edits.current?.moveVertex(i, toPoint(marker.getLatLng()))
          else marker.setLatLng(latLng(point))
        })
      })
    }
    return () => { feature.clearLayers() }
  }, [feature, layers.features, route, draftMode, sketch, atlas, edits])

  return focus ? <HistoryTrack map={map} focus={focus} layers={layers}/> : null
}

// One canvas per pane. Its opacity applies after drawing the opaque union of all footprints.
function MeasuredTrack({ map, points, stroke, cover, color }: {
  map: L.Map; points: TrackPoint[]; stroke: boolean; cover: boolean; color: string
}) {
  const group = useGroup(map)
  const lines = useMemo(() => ({
    band: L.polyline([], { pane: mapPanes.coverage, color, interactive: false, noClip: true,
      smoothFactor: 0, lineCap: 'round', lineJoin: 'round' }),
    path: L.polyline([], { pane: mapPanes.track, interactive: false, color, weight: 3.5 }),
  }), [map, color])
  useEffect(() => {
    if (stroke) group.addLayer(lines.path)
    if (cover) group.addLayer(lines.band)
    function scale() {
      lines.band.setStyle({ weight: 2 * corridor * map.options.crs!.scale(map.getZoom()) })
    }
    if (cover) { scale(); map.on('zoomend', scale) }
    return () => { map.off('zoomend', scale); group.clearLayers() }
  }, [map, group, lines, cover, stroke])
  useEffect(() => {
    const parts = segments(points).map(part => part.map(latLng))
    if (stroke) lines.path.setLatLngs(parts)
    if (cover) lines.band.setLatLngs(parts)
  }, [points, stroke, cover, lines])
  const marks = useGroup(map)
  const displayed = useRef(new Map<TrackPoint, L.LayerGroup>())
  useEffect(() => {
    const shown = displayed.current
    return () => { shown.clear() }
  }, [marks])
  useEffect(() => {
    const shown = displayed.current
    const pulses = new Set(cover ? points.filter(p => p.pulse) : [])
    for (const [point, layer] of shown) {
      if (pulses.has(point)) continue
      marks.removeLayer(layer)
      shown.delete(point)
    }
    const options = { fillColor: color, fillOpacity: 1, interactive: false }
    for (const point of pulses) {
      if (shown.has(point)) continue
      const pos = latLng(point)
      const pair = L.layerGroup([
        L.circle(pos, { ...options, pane: mapPanes.coverage, radius: pulseRadius, stroke: false }),
        L.circleMarker(pos, { ...options, pane: mapPanes.track, radius: 2.8, stroke: false }),
      ]).addTo(marks)
      shown.set(point, pair)
    }
  }, [marks, cover, color, points])
  return null
}

function HistoryTrack({ map, focus, layers }: { map: L.Map; focus: Highlight; layers: Layers }) {
  const group = useGroup(map)
  useEffect(() => {
    for (const { route, plan } of focus.plans) drawPlan(group, route, plan)
    const first = focus.track[0]?.points[0], last = focus.track.at(-1)?.points.at(-1)
    if (first && last && layers.history) {
      if (first !== last) pin(group, first, symbol('history-point origin', t('history.origin')), t('history.origin'))
      pin(group, last, symbol('history-point', t('history.end')), t('history.end'), { zIndexOffset: 1 })
    }
    return () => { group.clearLayers() }
  }, [group, focus, layers.history])
  return <>{focus.track.map(({ points }, i) => <MeasuredTrack key={i} map={map} points={points}
    stroke={layers.history} cover={layers.coverage} color={colors.history}/>)}</>
}

export function RouteTrack({ map, layers, mapId, plugin }: {
  map: L.Map; layers: Layers; mapId: string; plugin: 'patrol' | 'farm'
}) {
  const data = useSnapshot()
  const current = data?.plugin === plugin && !data.explore ? data : undefined
  const live = current && (current.state === 'running' || current.state === 'paused') ? current.runId : 0
  const tracks = useBatchTracks(plugin, mapId, live, current?.runId)
  return <>
    {tracks.map(({ id, points }) => <MeasuredTrack key={id} map={map} points={points}
      stroke={layers.measured} cover={layers.coverage} color={colors.measured}/>)}
    {!!live && current?.mapId === mapId && !!current.measured?.length &&
      <MeasuredTrack key={live} map={map} points={current.measured} stroke={layers.measured}
        cover={layers.coverage} color={colors.measured}/>}
  </>
}

export function LiveDrawing({ map, layers, follow, adaptive = false }: {
  map: L.Map; layers: Layers; follow: boolean; adaptive?: boolean
}) {
  const snapshot = useSnapshot()
  const { range } = usePlayer()
  const radius = range === 'off' ? 0 : Number(range)
  const trail = snapshot?.explore?.scan && layers.coverage && radius ? snapshot.coverage : undefined
  const group = useGroup(map)
  const lines = useMemo(() => ({
    prediction: line(group, [], colors.prediction, 3, '5 7', mapPanes.track),
    rejoin: line(group, [], colors.rejoin, 3, '8 5', mapPanes.track),
  }), [group])
  const overlay = useGroup(map)
  const coverage = useMemo(() => L.polyline([], {
    interactive: false, weight: 0, color: '#00a782', opacity: coverageOpacity, lineCap: 'round',
    lineJoin: 'round', noClip: true, smoothFactor: 0,
  }), [])
  useEffect(() => {
    if (!radius || !trail) return
    function resize() {
      coverage.setStyle({ weight: 2 * radius * map.options.crs!.scale(map.getZoom()) })
    }
    resize()
    coverage.addTo(map)
    map.on('zoomend', resize)
    return () => { map.off('zoomend', resize); coverage.remove() }
  }, [map, coverage, radius, !!trail])
  useEffect(() => {
    if (trail) coverage.setLatLngs(segments(trail).map(part => part.map(latLng)))
  }, [coverage, trail])
  useEffect(() => {
    const tracks = ['prediction', 'rejoin'] as const
    for (const name of tracks) {
      const points = layers[name] && snapshot ? snapshot[name] : []
      lines[name].setLatLngs(points.map(latLng))
    }
  }, [snapshot, layers, lines])
  const view = useRef<FollowView | undefined>(undefined)
  const timestamp = snapshot?.poseMs
  const mode = snapshot?.flying ? 'air' : snapshot?.mounted ? 'mount' : 'foot'
  const x = snapshot?.pose?.x, y = snapshot?.pose?.y
  const heading = snapshot?.headingDeg, camera = snapshot?.cameraDeg
  const tx = snapshot?.target?.x, ty = snapshot?.target?.y
  const glyph = useMemo(() => symbol('player-anchor'), [])
  const marker = useMemo(() => L.marker([0, 0], {
    icon: L.divIcon({ html: glyph, className: 'map-symbol', iconSize: [44, 44], iconAnchor: [22, 22] }),
    keyboard: false, interactive: false, title: t('map.player'), zIndexOffset: 1400,
  }), [glyph])
  useEffect(() => () => { marker.remove() }, [map, marker])
  useEffect(() => {
    if (layers.target && tx != null && ty != null) {
      pin(overlay, { x: tx, y: ty }, symbol('goal-pin'), t('map.goal'), { zIndexOffset: 1200, interactive: false })
    }
    return () => { overlay.clearLayers() }
  }, [tx, ty, overlay, layers.target])
  useEffect(() => {
    if (x == null || y == null) { marker.remove(); return }
    const point = latLng({ x, y })
    marker.setLatLng(point)
    if (!map.hasLayer(marker)) marker.addTo(map)
  }, [map, marker, x, y])
  useEffect(() => { view.current = undefined }, [map, follow, adaptive, snapshot?.runId])
  useEffect(() => {
    if (!follow || x == null || y == null || timestamp == null) return
    const point = latLng({ x, y })
    if (!adaptive) {
      map.panTo(point, { animate: false })
      return
    }
    const next = followView(view.current, { x, y, timestamp, mode })
    view.current = next
    function center() {
      const size = map.getSize()
      const zoom = Math.log2(Math.min(size.x, size.y) / next.span)
      const bounded = Math.max(map.getMinZoom(), Math.min(map.getMaxZoom(), zoom))
      if (map.getZoom() === bounded) map.panTo(point, { animate: false })
      else map.setView(point, bounded, { animate: false })
    }
    center()
    map.on('resize', center)
    return () => { map.off('resize', center) }
  }, [map, x, y, timestamp, mode, follow, adaptive, snapshot?.runId])
  return <>
    {snapshot?.explore && layers.measured && <MeasuredTrack map={map} points={snapshot.measured}
      stroke cover={false} color={colors.measured}/>}
    {createPortal(<PlayerCursor heading={heading} camera={camera}/>, glyph)}
  </>
}
