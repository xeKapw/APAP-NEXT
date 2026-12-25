import L from 'leaflet'
import { createPortal } from 'react-dom'
import { PlayerCursor, usePlayer } from './PlayerCursor'
import { corridor, pulseRadius, segments } from './track'
import { FIGHT_LEASH_M } from '../farmShinyRange'
import { followView, type FollowView } from './followView'
import { useRouteRelief } from './TerrainMap'
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import type { Atlas, Plan, Point, Route, TrackPoint, Waypoint } from '../model'
import { useBatchTracks } from '../batchTracks'
import { useSnapshot } from '../bridge'
import { pointLabel, t } from '../text'
import type { Highlight } from '../workspace'
import { plannedColor, travelColors } from '../routeSketch'
import { coverZoom } from './tileMath'
import { departures } from './departures'
import { useWorkspace } from '../workspace'
import { sweepPath } from '../routes'
import { circuitFill, editableZones, incomplete } from './zoneSketch'
import { validWaypoint, type Editor } from './useEditor'

import type { Layers } from './mapLayers'
export type { Layers } from './mapLayers'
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
  const size = map.getSize()
  map.setView(boundsOf(atlas).getCenter(), coverZoom(atlas, size.x, size.y), { animate: false })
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
      ...route.points.flatMap(sweepPath)] as TrackPoint[],
  }))]
  if (!coverage) return fitPoints(map, ...pages.map(page => page.points))
  const bounds = L.latLngBounds([])
  for (const page of pages) for (const p of page.points) {
    const r = (p.pulse ? pulseRadius : corridor) * (map.options.unitsPerMeter ?? 1)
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
function scaleBand(map: L.Map, band: L.Polyline, radius: number) {
  function resize() {
    band.setStyle({ weight: 2 * radius * (map.options.unitsPerMeter ?? 1) * map.options.crs!.scale(map.getZoom()) })
  }
  resize()
  map.on('zoomend', resize)
  return () => { map.off('zoomend', resize) }
}
const paint = {
  ground: { color: travelColors.ground, weight: 3 },
  air: { color: travelColors.air, weight: 3 },
  sweep: { color: '#8648c6', weight: 1.8, dashArray: '3 4', fillOpacity: .065 },
  inner: { color: '#00a69c', weight: 1.5, dashArray: '7 5', fillOpacity: .05 },
  roads: { color: '#b77a14', weight: 2, dashArray: '8 4 2 4' },
  fences: { color: '#be274c', weight: 1.6, dashArray: '4 3', fillOpacity: .1 },
}
export function RouteLegend({ route, shiny }: { route?: Route; shiny: boolean }) {
  const keys = useMemo(() => {
    const found = new Set<string>()
    if (shiny) { found.add('ground'); found.add('air') }
    else if (route?.farmVersion || route?.points.some(p => p.station)) {
      route.points.forEach((p, i) => {
        if (i > 0) found.add(p.travel)
        const s = p.station
        if (s?.sweep?.length && s.laps !== 0 && s.search !== 'rotate') found.add('sweep')
        if (s?.soft || s?.inner?.length) found.add('inner')
      })
    }
    return (['ground', 'air', 'sweep', 'inner'] as const).filter(k => found.has(k))
  }, [route, shiny])
  if (!keys.length) return null
  return <span className="route-legend">{keys.map(k => <b key={k}>
    <svg width="21" height="6" aria-hidden="true"><path d="M1 3H20" stroke={paint[k].color}
      strokeWidth={paint[k].weight} strokeLinecap="round" strokeDasharray={dash(k)}/></svg>
    {t('editor.legend.' + k)}</b>)}</span>
}
type Shape = keyof typeof paint
function dash(key: Shape) {
  const style = paint[key]
  return 'dashArray' in style ? style.dashArray : undefined
}
export function routeShape(group: L.LayerGroup, points: Point[], key: Shape, draft = false) {
  if (points.length < 2) return
  const style = { ...paint[key], pane: draft ? mapPanes.highlight : mapPanes.features, interactive: false }
  if (points.length >= 3 && key !== 'roads') L.polygon(points.map(latLng), {
    ...style, fill: false, color: '#fff', opacity: .5, weight: style.weight + 1.5,
  }).addTo(group)
  if (points.length >= 3 && key !== 'roads') L.polygon(points.map(latLng), style).addTo(group)
  else L.polyline(points.map(latLng), style).addTo(group)
}

export function drawLimits(group: L.LayerGroup, point: Waypoint, skip?: string) {
  if (!point.station || skip === 'inner') return
  const { inner, soft } = point.station
  if (inner?.length) routeShape(group, inner, 'inner')
  else if (soft > 0 && Number.isFinite(soft)) L.circle(latLng(point), {
    ...paint.inner, radius: soft, pane: mapPanes.features, interactive: false,
  }).addTo(group)
}

type PlanStyle = { sweep?: boolean; path?: boolean; mixed?: boolean; tip?: string }
export function planStroke(key: 'air' | 'ground' | 'sweep', highlight: boolean) {
  const base = paint[key]
  return {
    pane: highlight ? mapPanes.highlight : mapPanes.route, interactive: false, dashArray: dash(key),
    weight: base.weight + (highlight ? 1.5 : 0), color: highlight ? '#fff' : base.color,
  }
}

export function drawPlan(group: L.LayerGroup, route: Pick<Route, 'points'|'farmVersion'>, plan: Plan,
  highlight = false, layer?: number, style: PlanStyle = {}) {
  const pane = highlight ? mapPanes.highlight : mapPanes.route
  const paths: Record<'air'|'ground'|'sweep', L.LatLng[][]> = { air: [], ground: [], sweep: [] }
  const planned = new Map<number, Plan['legs']>()
  for (const leg of plan.legs.concat(plan.circuits ?? [])) {
    if (layer != null && leg.layer !== layer) continue
    if (leg.circuit ? style.sweep === false : style.path === false) continue
    if (leg.circuit) {
      const sections = planned.get(leg.from) ?? []
      sections.push(leg)
      planned.set(leg.from, sections)
    }
    if (leg.gap) {
      const a = route.points[leg.from], b = route.points[leg.to]
      if (a && b) line(group, leg.circuit ? leg.path : [a, b], colors.gap, 2.5, '4 8', pane)
    } else if (leg.path.length) paths[leg.circuit ? 'sweep' : leg.travel === 'air' ? 'air' : 'ground'].push(leg.path.map(latLng))
  }
  if (style.sweep !== false) for (const [index, point] of route.points.entries()) {
    if (layer != null && point.layer !== layer) continue
    const sweep = sweepPath(point)
    if (!sweep.length) continue
    const sections = planned.get(index)
    if (!sections) paths.sweep.push(sweep.map(latLng))
    const ring = circuitFill(point, sections)
    if (ring.length >= 3)
      L.polygon(ring.map(latLng), { ...paint.sweep, pane: mapPanes.features, stroke: false, interactive: false }).addTo(group)
  }
  for (const key of ['ground', 'air', 'sweep'] as const) {
    const lines = paths[key]
    if (!lines.length) continue
    const mixed = route.farmVersion || style.mixed
    const stroke = planStroke(key, highlight)
    if (mixed && !highlight) L.polyline(lines, { ...stroke, color: key === 'sweep' ? '#fff' : '#133849',
      opacity: key === 'sweep' ? .52 : .38, weight: stroke.weight + 1.5 }).addTo(group)
    L.polyline(lines, stroke).addTo(group)
    if (style.tip) {
      const tip = document.createElement('span')
      tip.textContent = style.tip
      L.polyline(lines, { weight: 9, opacity: 0 }).bindTooltip(tip, { sticky: true }).addTo(group)
    }
  }
}

export function symbol(className: string, label = '') {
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

function sameXY(a: Point, b: Point) {
  return a.x === b.x && a.y === b.y
}

// 高度只影响提示。保留平面图层，除非点的位置、外观或可见性改变。
function usePlanarPoints(source?: Waypoint[]) {
  const [points, setPoints] = useState(source)
  const unchanged = useMemo(() => source === points || (source && points && source.length === points.length &&
    source.every((p, i) => {
      const q = points[i]
      return p === q || (sameXY(p, q) && p.travel === q.travel && p.layer === q.layer && p.kind === q.kind && p.radius === q.radius &&
        p.station === q.station && p.teleport === q.teleport && validWaypoint(p) === validWaypoint(q))
    })), [source, points])
  if (!unchanged) setPoints(source)
  return points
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
  const relief = useRouteRelief(route)
  const paths = useGroup(map)
  const markers = useGroup(map)
  const feature = useGroup(map)
  const handles = useGroup(map)
  const origins = useGroup(map)
  const { home } = useWorkspace()
  const sketch = ed?.sketch
  const active = ed?.index
  const mixed = !!route?.farmVersion
  const editingZone = !!sketch?.zone && !ed?.busy
  const skipLimit = editingZone && !ed?.paused && sketch?.zone !== 'sweep' ? sketch?.index : undefined
  const highlightPoint = useRef<((index?: number) => void) | undefined>(undefined)
  const visibleLayer = ed?.visibleLayer
  const draftMode = !!ed
  const spatialDraft = draftMode && route?.spatialVersion === 1
  const points = usePlanarPoints(route?.points)
  const roads = route?.roads, fences = route?.fences
  const shiny = route?.purpose === 'farm_shiny'
  const savedPlan = spatialDraft ? undefined : plan
  const canEdit = draftMode && !ed.busy && !sketch
  const pickOrigin = canEdit && ((ed.tool === 'teleport' && active === 0) ||
    (!points?.length && (ed.tool === 'point' || ed.tool === 'pan')))
  const canInsert = (spatialDraft || !!route?.farmVersion) && canEdit && (ed.tool === 'point' || ed.tool === 'insert')
  const edits = useRef(ed)
  const latestPoints = useRef(route?.points)
  useLayoutEffect(() => {
    edits.current = ed
    latestPoints.current = route?.points
  }, [ed, route?.points])

  useEffect(() => {
    if (!pickOrigin) return
    for (const start of departures(relief?.starts ?? [], home?.routes ?? [], route?.mapId, route?.mapVersion)) {
      const label = document.createElement('span')
      label.textContent = t('editor.origin') + ' · ' + start.label
      pin(origins, start.pin, symbol(start.kind === 'boss' ? 'site-symbol boss elite' : 'site-symbol tp'), '',
        { interactive: true, keyboard: true, alt: label.textContent, bubblingMouseEvents: false, zIndexOffset: 2000 }, 18)
        .bindTooltip(label, { direction: 'top', offset: [0, -8] })
        .on('click', () => edits.current?.chooseStart(start))
    }
    return () => { origins.clearLayers() }
  }, [pickOrigin, origins, relief, home?.routes, route?.mapId, route?.mapVersion])

  useEffect(() => {
    if (!points || !layers.path) return
    if (!spatialDraft && savedPlan) drawPlan(paths, { points }, savedPlan, false, visibleLayer, { mixed, sweep: layers.sweep || sketch?.zone === 'sweep' })
    if (!spatialDraft && !canInsert) return () => { paths.clearLayers() }

    const legs: L.LatLng[][] = []
    const limit = boundsOf(atlas)
    let previous: L.LatLng | undefined
    points.forEach((point, i) => {
      if (!validWaypoint(point) || (visibleLayer != null && point.layer !== visibleLayer)) {
        previous = undefined
        return
      }
      const at = latLng(point)
      if (previous) {
        const leg = [previous, at]
        if (spatialDraft) legs.push(leg)
        // routePane 不接收鼠标事件，透明命中线放在默认画布的点标记下方。
        if (canInsert) L.polyline(leg, { weight: 12, opacity: 0, bubblingMouseEvents: false })
          .on('click', e => {
            if (limit.contains(e.latlng)) edits.current?.insertAt(toPoint(e.latlng), i)
          }).addTo(paths).bringToBack()
      }
      previous = at
      if (shiny && i > 0 && point.kind === 'stop') {
        const ring = { pane: mapPanes.features, color: colors.target, weight: 1.5, interactive: false }
        L.circle(at, { ...ring, radius: FIGHT_LEASH_M, fillOpacity: .14 }).addTo(paths)
      }
    })
    if (legs.length) {
      L.polyline(legs, { pane: mapPanes.route, color: colors.path, weight: 3.5, interactive: false }).addTo(paths)
      if (!shiny) {
        const band = L.polyline(legs, { pane: mapPanes.coverage, color: '#00a782', interactive: false,
          noClip: true, smoothFactor: 0, lineCap: 'round' }).addTo(paths)
        const unbind = scaleBand(map, band, corridor)
        return () => { unbind(); paths.clearLayers() }
      }
    }
    return () => { paths.clearLayers() }
  }, [points, shiny, savedPlan, paths, layers.path, layers.sweep, sketch?.zone, visibleLayer, spatialDraft, canInsert, atlas, map, mixed])

  useEffect(() => {
    if (!points || (!layers.points && !draftMode)) return
    const limit = boundsOf(atlas)
    points.forEach((point, i) => {
      if (!validWaypoint(point) || (visibleLayer != null && point.layer !== visibleLayer)) return
      if (layers.limits || editingZone || !mixed && !draftMode) drawLimits(markers, point, i === skipLimit ? sketch?.zone : undefined)
      if (point.teleport) {
        const tp = pin(markers, point.teleport, symbol(point.bossName ? 'site-symbol boss elite' : 'site-symbol tp'), (point.bossName ?? t('map.teleport')) + ' · ' + pointLabel(point.teleport, relief), { draggable: canEdit && (!spatialDraft || i === 0) })
        tp.on('dragend', () => {
          if (limit.contains(tp.getLatLng())) edits.current?.patch({ teleport: toPoint(tp.getLatLng()) }, '', i)
          else tp.setLatLng(latLng(point.teleport!))
        })
      }
    })
    const pins: (L.Layer | undefined)[] = []
    const dense = draftMode && points.length > 180
    let visible = dense ? map.getBounds().pad(.15) : undefined
    const title = (point: Waypoint, i: number) => t('editor.number', { n: i + 1 }) + ' · ' +
      t(point.station ? 'farm.base' : 'kind.' + point.kind) + ' · ' + pointLabel(point, relief)
    let labeled = latestPoints.current ?? points
    const draw = (i: number, selected: boolean) => {
      const point = points[i]
      if (!point || !validWaypoint(point) || (visibleLayer != null && point.layer !== visibleLayer)) return
      if (pins[i]) markers.removeLayer(pins[i])
      if (visible && !selected && !visible.contains(latLng(point))) {
        pins[i] = undefined
        return
      }
      if (!draftMode && !point.station && !selected && i > 0 && i < points.length - 1 && points.length > 180) {
        // 运行页密集点简绘，编辑页保留可见范围内的编号。
        const dot = L.circleMarker(latLng(point), {
          pane: mapPanes.route, radius: 4, color: '#fff', fillColor: travelColors[point.travel], fillOpacity: 1, weight: 1.5, interactive: false,
        }).addTo(markers)
        pins[i] = dot
        return
      }
      const transit = !draftMode && mixed && !point.station && !point.teleport && !selected && point.kind !== 'interact'
      const selectable = canEdit || editingZone && !!point.station
      const marker = pin(markers, point, symbol('wp ' + (point.station ? 'station' : point.kind) +
        (point.station?.mode === 'boss' ? ' boss' : '') + (selected ? ' selected' : transit ? ' transit ' + point.travel : ''), String(i + 1)), title(labeled[i], i),
        { draggable: canEdit, interactive: selectable, keyboard: selectable, bubblingMouseEvents: false,
          zIndexOffset: selected ? 800 : transit ? -200 : 0 }, transit ? 14 : 24)
      pins[i] = marker
      if (selectable) marker.on('click', () => edits.current?.select(i, false))
      if (canEdit) marker.on('dragend', () => {
        if (limit.contains(marker.getLatLng())) edits.current?.patch(toPoint(marker.getLatLng()), '', i)
        else marker.setLatLng(latLng(point))
      })
    }
    let previous: number | undefined, ring: L.Circle | undefined
    const selected = edits.current?.index
    points.forEach((_, i) => { if (i !== selected) draw(i, false) })
    highlightPoint.current = index => {
      const latest = latestPoints.current ?? points
      if (latest !== labeled) {
        latest.forEach((point, i) => {
          const marker = pins[i]
          if (point === labeled[i] || !(marker instanceof L.Marker)) return
          const element = marker.getElement()
          const label = title(point, i)
          if (element && element.title !== label) element.title = label
        })
        labeled = latest
      }
      if (previous === index) return
      if (ring) markers.removeLayer(ring)
      if (previous != null && pins[previous]) draw(previous, false)
      previous = index
      if (index == null || !points[index]) return
      draw(index, true)
      if (pins[index]) ring = L.circle(latLng(points[index]), {
        radius: points[index].radius, color: colors.path, weight: 1.5, dashArray: '4 4', interactive: false, fillOpacity: .1,
      }).addTo(markers)
    }
    highlightPoint.current(selected)
    function refreshVisible() {
      visible = map.getBounds().pad(.15)
      points?.forEach((p, i) => {
        if (previous === i || !validWaypoint(p) || (visibleLayer != null && p.layer !== visibleLayer)) return
        if (!!pins[i] !== visible!.contains(latLng(p))) draw(i, false)
      })
    }
    if (dense) map.on('moveend', refreshVisible)
    return () => {
      if (dense) map.off('moveend', refreshVisible)
      highlightPoint.current = undefined
      markers.clearLayers()
    }
  }, [points, markers, layers.points, layers.limits, shiny, draftMode, map, canEdit, editingZone, atlas, visibleLayer, relief, skipLimit, sketch?.zone, mixed])
  useEffect(() => { highlightPoint.current?.(active) }, [active, route?.points])

  useEffect(() => {
    if (layers.features || sketch && !sketch.zone) {
      for (const [type, shapes] of [['roads', roads], ['fences', fences]] as const) {
        shapes?.forEach((points, i) => {
          if (sketch?.zone || sketch?.type !== type || sketch.index !== i) routeShape(feature, points, type)
        })
      }
    }
    if (sketch) {
      for (const edit of ed?.zoneEdits ?? []) {
        if (!incomplete(edit) || edit.index === sketch.index && edit.zone === sketch.zone ||
          edit.index >= 0 && visibleLayer != null && points?.[edit.index]?.layer !== visibleLayer) continue
        routeShape(feature, edit.points, edit.zone, true)
        for (const p of edit.points) L.circleMarker(latLng(p), { radius: 3, color: paint[edit.zone].color,
          pane: mapPanes.highlight, interactive: false }).addTo(feature)
      }
      // The same planned lines stay visible when handles appear. Never replace
      // a routed bend with a straight edge between its control points.
      if (sketch.zone === 'sweep') {
        points?.forEach((p, i) => {
          if (i !== active && (visibleLayer == null || p.layer === visibleLayer) && p.station?.search !== 'rotate' && p.station?.sweep &&
              (!layers.path || !savedPlan || !sweepPath(p).length))
            routeShape(feature, p.station.sweep, 'sweep')
        })
      }
      const routed = sketch.zone === 'sweep' && layers.path && savedPlan?.circuits?.some(s => s.from === active)
      if (!routed) routeShape(feature, sketch.points, sketch.zone ?? sketch.type, true)
    }
    return () => { feature.clearLayers() }
  }, [feature, layers.features, layers.limits, layers.path, roads, fences, draftMode, sketch, ed?.zoneEdits, active, points, visibleLayer, savedPlan])

  // A preview response must not remove a handle in the middle of a drag.
  useEffect(() => {
    if (!sketch) return
    const regions = sketch.zone && ed?.zoneBase
      ? editableZones(ed.zoneBase, sketch.zone, ed.zoneEdits, visibleLayer) : [sketch]
    const limit = boundsOf(atlas)
    let dragging = false
    function render() {
      if (dragging || !sketch) return
      handles.clearLayers()
      const view = map.getBounds().pad(.1)
      for (const { index: owner, points } of regions) points.forEach((point, i) => {
        if (!view.contains(latLng(point))) return
        const current = owner === sketch.index
        const name = sketch.zone && owner >= 0 ? t('editor.number', { n: owner + 1 }) + ' · ' : ''
        const marker = pin(handles, point, symbol('handle ' + (sketch.zone ?? sketch.type) + (current ? '' : ' other')),
          name + t('unit.ordinal', { n: i + 1 }), { draggable: true, bubblingMouseEvents: false, zIndexOffset: current ? 1400 : 1200 }, 16)
        if (!current) marker.on('click', () => edits.current?.select(owner, false))
        else if (!sketch.zone && i === 0 && points.length >= (ed?.minVertices ?? 3))
          marker.on('click', () => edits.current?.finishSketch())
        marker.on('contextmenu', e => {
          L.DomEvent.stop(e.originalEvent)
          edits.current?.removeVertex(i, owner)
        })
        marker.on('dragstart', () => { dragging = true })
        marker.on('dragend', () => {
          dragging = false
          if (limit.contains(marker.getLatLng())) edits.current?.moveVertex(i, toPoint(marker.getLatLng()), owner)
          else marker.setLatLng(latLng(point))
        })
      })
    }
    render()
    map.on('moveend', render)
    return () => { map.off('moveend', render); handles.clearLayers() }
  }, [map, handles, sketch, ed?.minVertices, ed?.zoneBase, ed?.zoneEdits, visibleLayer, atlas])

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
    const unbind = cover && scaleBand(map, lines.band, corridor)
    return () => { if (unbind) unbind(); group.clearLayers() }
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
        L.circle(pos, { ...options, pane: mapPanes.coverage, radius: pulseRadius * (map.options.unitsPerMeter ?? 1), stroke: false }),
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
    for (const { route, plan } of focus.plans) {
      if (layers.path) drawPlan(group, route, plan)
      if (layers.points) route.points.forEach((point, index) => {
        if (!validWaypoint(point)) return
        const kind = point.station ? 'station' : point.kind
        pin(group, point, symbol('wp ' + kind, String(index + 1)), t('editor.number', { n: index + 1 }), {}, 20)
      })
    }
    const first = focus.track[0]?.points[0], last = focus.track.at(-1)?.points.at(-1)
    if (first && last && layers.measured) {
      if (first !== last) pin(group, first, symbol(focus.plans.length ? 'history-point origin offset' : 'history-point origin', t('history.origin')), t('history.origin'))
      pin(group, last, symbol(focus.plans.length ? 'history-point offset' : 'history-point', t('history.end')), t('history.end'), { zIndexOffset: 1 })
    }
    return () => { group.clearLayers() }
  }, [group, focus, layers.path, layers.points, layers.measured])
  return <>{focus.track.map(({ points }, i) => <MeasuredTrack key={i} map={map} points={points}
    stroke={layers.measured} cover={layers.coverage} color={colors.history}/>)}</>
}

export function RouteTrack({ map, layers, mapId, plugin }: {
  map: L.Map; layers: Layers; mapId: string; plugin: 'patrol' | 'farm' | 'farm_shiny'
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
  const trail = snapshot?.explore?.scan && radius ? snapshot.coverage : undefined
  const group = useGroup(map)
  const lines = useMemo(() => ({
    areas: L.polygon([], { pane: mapPanes.track, interactive: false, stroke: false, fillColor: '#fff',
      fillOpacity: .39, smoothFactor: 0 }).addTo(group),
    prediction: line(group, [], colors.prediction, 3, '5 7', mapPanes.track),
    rejoin: line(group, [], colors.rejoin, 3, '8 5', mapPanes.track),
  }), [group])
  const overlay = useGroup(map)
  const coverage = useMemo(() => L.polyline([], {
    pane: mapPanes.coverage, interactive: false, weight: 0, color: '#00a782', lineCap: 'round',
    lineJoin: 'round', noClip: true, smoothFactor: 0,
  }), [])
  useEffect(() => {
    if (!radius || !trail) return
    const unbind = scaleBand(map, coverage, radius)
    coverage.addTo(map)
    return () => { unbind(); coverage.remove() }
  }, [map, coverage, radius, !!trail])
  useEffect(() => {
    if (trail) coverage.setLatLngs(segments(trail).map(part => part.map(latLng)))
  }, [coverage, trail])
  useEffect(() => {
    const areas = layers.rejoin && snapshot?.state === 'paused' ? snapshot.rejoinAreas : null
    const rows: L.LatLng[][][] = []
    if (areas) for (let i = 1; i < areas.length; i += 2) {
      const a = areas[i - 1], b = areas[i]
      rows.push([[latLng(a), latLng({ x: b.x, y: a.y }), latLng(b), latLng({ x: a.x, y: b.y })]])
    }
    lines.areas.setLatLngs(rows)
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
      pin(overlay, { x: tx, y: ty }, symbol('goal-pin'), t('map.goal'), { zIndexOffset: 1200, interactive: false }, 26)
    }
    return () => { overlay.clearLayers() }
  }, [tx, ty, overlay, layers.target])
  useEffect(() => {
    if (!layers.player || x == null || y == null) { marker.remove(); return }
    const point = latLng({ x, y })
    marker.setLatLng(point)
    if (!map.hasLayer(marker)) marker.addTo(map)
  }, [map, marker, x, y, layers.player])
  useEffect(() => { view.current = undefined }, [map, follow, adaptive, snapshot?.runId])
  useEffect(() => {
    if (!layers.player || !follow || x == null || y == null || timestamp == null) return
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
  }, [map, x, y, timestamp, mode, follow, layers.player, adaptive, snapshot?.runId])
  return <>
    {snapshot?.explore && layers.measured && <MeasuredTrack map={map} points={snapshot.measured}
      stroke cover={false} color={colors.measured}/>}
    {createPortal(<PlayerCursor heading={heading} camera={camera}/>, glyph)}
  </>
}

// Combat points the farm batch cleared lately stay marked until the mobs are due back.
export function CooldownRings({ map, layers, mapId }: { map: L.Map; layers: Layers; mapId: string }) {
  const snapshot = useSnapshot()
  const group = useGroup(map)
  const spots = snapshot?.cleared
  const pins = useMemo(() => new Map<string, { node: HTMLElement; layers: L.LayerGroup; seconds: number; kills?: number; limit?: number }>(), [group])
  useEffect(() => () => { pins.clear(); group.clearLayers() }, [group, pins])
  useEffect(() => {
    const stale = new Set(pins.keys())
    if (layers.cooldown) for (const spot of spots ?? []) {
      const boss = spot.kills != null
      if (spot.mapId !== mapId || (!boss && spot.remainingMs <= 0)) continue
      const key = [mapId, spot.x, spot.y, boss].join('/')
      stale.delete(key)
      const seconds = Math.ceil(spot.remainingMs / 1000)
      let item = pins.get(key)
      if (!item) {
        const node = symbol(boss ? 'cooldown-pin boss-count' : 'cooldown-pin')
        const layers = L.layerGroup().addTo(group)
        if (!boss) L.circle(latLng(spot), { radius: 25, color: colors.target, weight: 1.5, opacity: .7,
          fillColor: colors.target, fillOpacity: .1, interactive: false }).addTo(layers)
        pin(layers, spot, node, t(boss ? 'farm.bossVisit' : 'map.clearedSpot'), { interactive: false, zIndexOffset: 900 })
        item = { node, layers, seconds: -1 }
        pins.set(key, item)
      }
      if (item.seconds === seconds && item.kills === spot.kills && item.limit === spot.limit) continue
      const count = spot.limit ? spot.kills + '/' + spot.limit : String(spot.kills)
      item.node.textContent = [boss && t('farm.mapKills', { count }), seconds > 0 && clock(spot.remainingMs)].filter(Boolean).join(' · ')
      Object.assign(item, { seconds, kills: spot.kills, limit: spot.limit })
    }
    for (const key of stale) {
      group.removeLayer(pins.get(key)!.layers)
      pins.delete(key)
    }
  }, [group, pins, spots, layers.cooldown, mapId])
  return null
}
function clock(ms: number) {
  const seconds = Math.ceil(ms / 1000)
  return seconds < 60 ? seconds + 's' : Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0')
}
