import { compileHolds } from './flightPlan'
import { applyZones, emptyHistory, incomplete, regionFor, restoreZone, updateZone, vertices, type Zone, type Region } from './zoneSketch'
import { useAtlasRelief } from './TerrainMap'
import { routeRelief } from './relief'
import { useEffect, useMemo, useState } from 'react'
import { useKibo } from './KiboCatalog'
import type { KiboSite } from '../kibo'
import { departures, setDeparture, type Departure } from './departures'
import { request, useRouteInUse } from '../bridge'
import type { Atlas, Point, Route, Waypoint } from '../model'
import { t } from '../text'
import { notify, useAction, validNumber } from '../ui'
import { useWorkspace } from '../workspace'
import { maxReferenceSeconds, editorGroup, editWaypoint, insideAtlas, newWaypoint, validDefaults, validVertical, validDraft } from '../routes'

export const waypointLimits = {
  radius: { min: 0.5, max: 60 },
  layer: { min: -128, max: 128, step: 1 },
}
export const campLimits = {
  bossCampKills: {min:1, max:20, step:1},
  bossDailyLimit: {min:0, max:50, step:1},
  bossRespawnS: {min:5, max:600, step:0.1},
}
export function validWaypoint(point: Waypoint) {
  const s = point.station
  return Number.isFinite(point.x) && Number.isFinite(point.y)
    && (!point.actions || point.actions.every(a => a.kind !== 'ascend' && a.kind !== 'descend'
      || validNumber(a.seconds ?? NaN, { min: 0.001, max: maxReferenceSeconds }) &&
        (a.holdMeters == null || validNumber(a.holdMeters, { min: 0.001 }))))
    && validNumber(point.radius, waypointLimits.radius) && validNumber(point.layer, waypointLimits.layer)
    && validNumber(point.dwellSeconds ?? 0, { min: 0, max: 600 })
    && (!s || (validNumber(s.seconds, { min: s.combat ? 0 : 1, max: 600, step: 1 })
      && validNumber(s.soft, { min: 0, max: 500, step: 1 })
      && validNumber(s.bossCampKills ?? 5, campLimits.bossCampKills)
      && validNumber(s.bossDailyLimit ?? 5, campLimits.bossDailyLimit)
      && validNumber(s.bossRespawnS ?? 60, campLimits.bossRespawnS)))
}

type Snapshot = { route: Route; index: number }
type Draft = {
  base: Route
  now: Snapshot
  past: Snapshot[]
  future: Snapshot[]
  group?: string
}
export type Shape = 'fences' | 'roads'
export type Tool = 'pan' | 'point' | 'insert' | 'teleport' | 'station' | Shape
export type Section = 'list' | 'features'
type Sketch = { zone?: Zone; type: Shape; index: number; points: Point[] }

function blank(atlas: Atlas, shiny = false): Route {
  return {
    ...(shiny && { purpose: 'farm_mixed' as const, farmVersion: 1, previewOnly: true }),
    id: '', name: t(shiny ? 'editor.defaultFarm' : 'editor.default'), points: [], roads: [], fences: [], loop: false,
    mapVersion: atlas.version, mapId: atlas.id, revision: 0,
  }
}
function init(route: Route): Draft {
  return { base: route, now: { route, index: route.points.length ? 0 : -1 }, past: [], future: [] }
}
function at<T>(items: T[], index: number, replacement: T): T[] {
  const next = items.slice()
  next[index] = replacement
  return next
}

export function useEditor(editing: boolean) {
  const { home, refreshRoutes, editRequest, selected, clearEdit, setDraftChanged, selectMap } = useWorkspace()
  const [draft, setDraft] = useState<Draft>()
  const [drawing, setDrawing] = useState<Sketch>()
  const [history, setHistory] = useState(emptyHistory)
  const [tool, setTool] = useState<Tool>('point')
  const [pointKind, setPointKind] = useState<'pass' | 'stop'>()
  const [section, setSection] = useState<Section>('list')
  const [onlyCurrentLayer, filterLayer] = useState(false)
  const [selection, selectAgain] = useState(0)
  const [focus, setFocus] = useState<{ point: Point; fit?: Point[]; zoom?: boolean }>()
  const [picks, setPicks] = useState<KiboSite[]>()
  const [filter, setFilter] = useState('')
  const [nearest, setNearest] = useState(true)
  const [merge, setMerge] = useState(true)
  const [travel, setTravel] = useState<'auto'|'ground'|'air'>('auto')
  const [patrol, setPatrol] = useState(true)
  const [start, setStart] = useState('')
  const field = useAtlasRelief(editing ? home?.atlas : undefined)
  const catalog = useKibo(editing ? home?.atlas.id : undefined, field)
  const starts = useMemo(() => departures(field?.mapVersion ? field.starts.filter(n => n.landing) : [], []), [field])
  const spawns = useMemo(() => {
    const query = filter.trim().toLowerCase()
    return catalog.sites.filter(s => (s.kind === 'special' || s.kind === 'boss') &&
      (!query || s.label.toLowerCase().includes(query) || s.category.toLowerCase().includes(query)
      || s.species.some(item => item.name.toLowerCase().includes(query) || item.id.toLowerCase().includes(query)
        || item.number != null && String(item.number).padStart(3, '0').includes(query))))
  }, [catalog.sites, filter])
  const [conflict, setConflict] = useState(false)
  const [askDelete, confirmDelete] = useState(false)
  const [switchTo, confirmSwitch] = useState<{ id: string; shiny: boolean; pick?: boolean }>()
  const [initialized, setInitialized] = useState(false)
  const { busy, run } = useAction()
  const raw = draft?.now.route
  const terrain = useAtlasRelief(editing && raw?.flightReference ? home?.atlas : undefined)
  const base = useMemo(() => raw && compileHolds(raw, routeRelief(raw, terrain)), [raw, terrain])
  const route = useMemo(() => base && applyZones(base, history.edits), [base, history.edits])
  const index = draft?.now.index ?? -1
  const current = route?.points[index]
  const zone = drawing?.zone
  const region = useMemo(() => zone && base && regionFor(base, zone, index), [zone, base, index])
  const paused = !!zone && !region
  const sketch = useMemo(() => zone && drawing && base
    ? { ...drawing, index: region?.index ?? index, points: region ? vertices(base, region, history.edits) : [] }
    : drawing, [zone, drawing, base, index, region, history.edits])
  const unfinished = history.edits.find(incomplete)
  const deleting = history.edits.some(e => e.index === region?.index && e.zone === zone && !e.points.length)
  const invalidPoint = route?.points.findIndex((point, i) => !validWaypoint(point) ||
    (home && !insideAtlas(point, home.atlas)) ||
    ((route.spatialVersion === 1 || route.farmVersion && point.vertical) && !validVertical(point, i, route.flightReference))) ?? -1
  const nextKind = pointKind ?? (route?.purpose === 'farm_shiny' ? 'stop' : 'pass')
  const saved = home?.routes.find(row => row.id === route?.id)
  const changed = draft?.base !== raw || !!sketch
  const inUse = useRouteInUse(route?.id)
  const copyOnly = conflict || inUse || (!!route?.id && saved?.source !== 'local')
  const minVertices = sketch?.type === 'fences' || sketch?.zone === 'sweep' ? 3 : 2

  useEffect(() => setDraftChanged(changed || !!picks?.length || busy), [changed, picks, busy, setDraftChanged])
  useEffect(() => { if (inUse || !editing) confirmDelete(false) }, [inUse, editing])
  function reset(route: Route) {
    setPicks(undefined)
    setDraft(init(route))
    setPointKind(undefined)
    setConflict(false)
    filterLayer(false)
    setSection('list')
    setDrawing(undefined)
    setHistory(emptyHistory)
    setTool(route.points.length ? 'pan' : 'point')
    setFocus(route.points.length ? { point: route.points[0], fit: route.points } : undefined)
    setInitialized(true)
  }
  async function open(id: string, shiny = false, pick = false) {
    if (!home) return
    confirmSwitch(undefined)
    if (!id) {
      reset(blank(home.atlas, shiny))
      if (pick) startPicking()
      return
    }
    const target = home.routes.find(row => row.id === id)
    if (target && target.mapId !== home.atlas.id) return selectMap(target.mapId, id)
    const next = await request('route', { id })
    if (next.flight && !next.spatialVersion && !next.farmVersion) {
      if (!draft) reset(blank(home.atlas))
      throw new Error(target?.previewReason ?? 'route.previewOnly')
    }
    if (next.mapId !== home.atlas.id) throw new Error('atlas.invalid')
    reset(next)
  }
  const group = editorGroup(route?.purpose, saved?.farmStations)
  function selectRoute(id: string, shiny = group === 'shiny', pick = false) {
    if (changed || picks?.length) confirmSwitch({ id, shiny, pick })
    else void run(() => open(id, shiny, pick))
  }
  useEffect(() => {
    if (!editing || !home || busy) return
    if (editRequest) {
      clearEdit()
      if (editRequest.pick && picks) return
      if (!editRequest.id || editRequest.id !== route?.id) selectRoute(editRequest.id, !!editRequest.shiny, editRequest.pick)
    } else if (!initialized) {
      setInitialized(true)
      void run(() => open(selected))
    }
  }, [editing, editRequest, home, busy, initialized])

  function commit(next: Route, nextIndex = index, group?: string) {
    if (!draft) return
    setDraft({
      base: draft.base,
      past: group && group === draft.group ? draft.past : [...draft.past.slice(-59), draft.now],
      now: { route: next, index: nextIndex }, group, future: [],
    })
  }
  function startPicking() {
    setPicks([])
    setFilter('')
    setStart('')
    setTool('pan')
  }
  function toggleSpawn(site: KiboSite) {
    if (!busy) setPicks(prev => prev && (prev.some(p => p.id === site.id)
      ? prev.filter(p => p.id !== site.id) : [...prev, site]))
  }
  function generate() {
    if (!picks?.length || busy || !route || !home) return
    void run(async () => {
      const next = await request('planSpawns', { mapId: home.atlas.id, ids: picks.map(p => p.id), nearest, merge,
        fences: route.fences, roads: route.roads, travel, patrol, start })
      if (next.mapId !== home.atlas.id || next.mapVersion !== home.atlas.version) throw new Error('route.version')
      const count = next.points.filter(p => p.station).length
      const name = !route.id && route.name !== t('editor.defaultFarm') ? route.name :
        t('editor.spawnName', { name: next.name, n: count }).slice(0, 100)
      const first = next.points.findIndex(p => p.station)
      if (first < 0) throw new Error('editor.pickInvalid')
      commit({ ...next, name }, first)
      filterLayer(false)
      setPicks(undefined)
      setSection('list')
      setFocus({ point: next.points[first], fit: next.points.flatMap(p => [p, ...p.station?.sweep ?? []]) })
      const adjusted = next.points.filter(p => {
        if (!p.station) return false
        const original = picks[Number(p.pointId?.slice(1)) - 2]
        return original && Math.hypot(p.x - original.x, p.y - original.y) > .01
      }).length
      const flights = next.points.filter((p, i) => p.travel === 'air' &&
        (next.points[i - 1]?.travel !== 'air' || next.points[i - 1]?.station)).length
      const rings = next.points.filter(p => p.station?.sweep?.length).length
      notify(t('editor.pickedDraft', { picked: picks.length, n: count, flights, rings }) + (adjusted ? t('editor.pickedAdjusted', { adjusted }) : ''))
    })
  }
  function undo() {
    if (zone) return restoreRegion('past')
    if (sketch) {
      setDrawing({ ...sketch, points: sketch.points.slice(0, -1) })
      return
    }
    if (!draft?.past.length) return
    setDraft({ ...draft, past: draft.past.slice(0, -1), now: draft.past.at(-1)!,
      future: [draft.now, ...draft.future], group: undefined })
    setTool('pan')
  }
  function redo() {
    if (zone) return restoreRegion('future')
    if (sketch || !draft?.future.length) return
    setDraft({ ...draft, future: draft.future.slice(1), now: draft.future[0],
      past: [...draft.past, draft.now], group: undefined })
    setTool('pan')
  }
  function switchTool(next: Tool, shapeIndex = -1) {
    if (!route) return
    if (next === 'roads' || next === 'fences') {
      setDrawing({ type: next, index: shapeIndex, points: route[next][shapeIndex] || [] })
      setSection('features')
    } else {
      setDrawing(undefined)
      setHistory(emptyHistory)
      if (next !== 'pan') setSection('list')
    }
    setTool(next)
  }
  function drawZone(zone: Zone, owner = index) {
    const type = zone === 'sweep' ? 'roads' : 'fences'
    setDrawing({ zone, type, index: owner, points: [] })
    setTool(type)
    setSection('list')
  }
  function visitRegion(region: Region) {
    drawZone(region.zone, region.index)
    if (region.index >= 0) select(region.index)
  }
  function restoreRegion(action: 'past' | 'future') {
    const restored = restoreZone(history, action)
    if (!restored) return
    setHistory(restored.history)
    if (restored.index !== index || restored.zone !== zone) visitRegion(restored)
  }
  function updateVertices(change: (points: Point[]) => Point[], owner = index) {
    if (!sketch || !base) return
    if (zone) {
      const target = regionFor(base, zone, owner)
      if (!target) return
      const points = change(vertices(base, target, history.edits))
      if (points.length > (zone === 'sweep' && !base.farmVersion ? 127 : 128)) return notify(t('editor.zoneLimit'))
      setHistory(updateZone(base, history, { ...target, points }))
      if (target.index >= 0 && target.index !== index) select(target.index, false)
    } else setDrawing({ ...sketch, points: change(sketch.points) })
  }
  function suggestCircuit() {
    if (!route || !current?.station || busy || sketch) return
    void run(async () => {
      const points = await request('suggestCircuit', {route,index})
      if (!points.length) throw new Error('editor.noRing')
      drawZone('sweep')
      setHistory(updateZone(route, emptyHistory, { index, zone: 'sweep', points }))
      setFocus({point:current})
    })
  }
  function finishSketch() {
    if (!route || !sketch) return
    if (zone) {
      if (unfinished) return visitRegion(unfinished)
      if (history.edits.length) commit(route)
      switchTool('pan')
      return
    }
    if (sketch.points.length < minVertices) return
    const { type, index, points } = sketch
    const shapes = route[type]
    commit({ ...route, [type]: at(shapes, index < 0 ? shapes.length : index, points) })
    switchTool('pan')
  }
  function removeShape(type: Shape, index: number) {
    if (route) commit({ ...route, [type]: route[type].filter((_, i) => i !== index) })
  }
  function select(index: number, move = true) {
    if (!draft || !route?.points[index] || sketch && !zone) return
    setSection('list')
    selectAgain(n => n + 1)
    setDraft({ ...draft, now: { route: draft.now.route, index }, group: undefined })
    if (move && validWaypoint(route.points[index])) setFocus({ point: route.points[index] })
    if (tool === 'teleport') setTool('pan')
  }
  function patch(values: Partial<Waypoint>, group?: string, atIndex = index) {
    if (!route?.points[atIndex]) return
    if (values.teleport && (route.spatialVersion || route.farmVersion) && atIndex !== 0) return
    const point = editWaypoint(route.points[atIndex], values)
    commit({ ...route, points: at(route.points, atIndex, point) },
      atIndex, group ? atIndex + ':' + group : undefined)
  }
  function removePoint() {
    if (!route || !current || ((route.spatialVersion || route.farmVersion) && !index && route.points.length > 1)) return
    const points = route.points.filter((_, i) => i !== index)
    commit({ ...route, points }, Math.min(index, points.length - 1))
    setTool(points.length ? 'pan' : 'point')
  }
  function shift(to: number) {
    if (!route?.points[to] || !current || ((route.spatialVersion || route.farmVersion) && (!to || !index))) return
    const points = route.points.slice()
    points.splice(index, 1)
    points.splice(to, 0, current.autoPass ? { ...current, autoPass: undefined } : current)
    commit({ ...route, points }, to)
  }
  function insertAt(p: Point, target: number, kind: 'pass' | 'stop' = 'pass', focus = false) {
    if (!route || !home || busy || sketch || target < 0 || target > route.points.length ||
        ((route.spatialVersion || route.farmVersion) && target === 0 && route.points.length > 0)) return
    if (!insideAtlas(p, home.atlas)) return notify(t('map.outside'))
    if (!validDefaults(route.defaults)) return notify(t('route.verticalTarget'))
    if (route.points.length >= 4096) return notify(t('route.pointCount'))
    const points = route.points.slice()
    const layer = route.spatialVersion ? points[0]?.layer : current?.layer
    const point = newWaypoint(route, p, target, layer ?? 0, kind)
    if (tool === 'station' && route.farmVersion && !focus) {
      point.kind = 'stop'
      point.station = { seconds: 30, soft: 0, search: 'sweep', combat: 'normal', closedSweep: true }
    }
    points.splice(target, 0, point)
    commit({ ...route, points }, target)
    if (tool === 'teleport') setTool('pan')
    setSection('list')
    if (focus) setFocus({ point: p })
  }
  function place(p: Point) {
    if (!route) return
    if (sketch) {
      updateVertices(points => points.concat(p))
    } else if (tool === 'teleport') {
      patch({ teleport: p, bossName: null, bossLocale: null })
      setTool('pan')
    } else if (tool === 'point' || tool === 'insert' || tool === 'station') {
      insertAt(p, tool === 'insert' ? index + 1 : route.points.length, nextKind)
    }
  }
  function chooseStart(start: Departure) {
    if (!route || sketch || busy) return
    const next = setDeparture(route, start)
    commit(next, 0)
    selectAgain(n => n + 1)
    setFocus({ point: next.points[0] })
    setSection('list')
    setTool('pan')
  }
  function removeVertex(i: number, owner?: number) {
    updateVertices(points => points.filter((_, index) => index !== i), owner)
  }
  function moveVertex(index: number, point: Point, owner?: number) {
    updateVertices(points => at(points, index, point), owner)
  }
  async function preserveDraft(error: unknown): Promise<never> {
    if (error instanceof Error && ['route.revision', 'route.missing'].includes(error.message)) {
      confirmDelete(false)
      setConflict(true)
      await refreshRoutes()
    }
    throw error
  }
  const canSave = !busy && !sketch && invalidPoint < 0 && !!route && validDraft(route, home?.atlas.id)
  function save(asCopy: boolean, afterSave?: (id: string) => void) {
    if (!route || !canSave) return
    void run(async () => {
      const result = await request('saveRoute', { route, asCopy: asCopy || copyOnly }).catch(preserveDraft)
      reset(result)
      await refreshRoutes(result.id)
      notify(t('editor.saved', { name: result.name }))
      afterSave?.(result.id)
    })
  }
  function deleteRoute() {
    if (!saved || copyOnly || !home) return
    void run(async () => {
      await request('deleteRoute', { id: saved.id, baseHash: route?.baseHash }).catch(preserveDraft)
      confirmDelete(false)
      reset(blank(home.atlas, group === 'shiny'))
      await refreshRoutes()
      notify(t('editor.deleted'))
    })
  }
  function exportRoute() {
    if (saved) void run(async () => {
      const path = await request('exportRoute', { id: saved.id })
      if (path) notify(t('common.exported', { path }))
    })
  }

  return {
    route, index, current, saved, busy, copyOnly, inUse, conflict, changed, invalidPoint,
    savedHold: raw?.points[index]?.altitudeSeconds,
    filterLayer, visibleLayer: onlyCurrentLayer && invalidPoint < 0 ? current?.layer : undefined,
    group, selectRoute, switchTo, confirmSwitch, discard: () => switchTo && run(() => open(switchTo.id, switchTo.shiny, switchTo.pick)),
    catalog, startPicking, picker: picks && { picks, spawns, filter, setFilter, nearest, setNearest, toggleSpawn, generate,
      travel, setTravel, patrol, setPatrol, merge, setMerge, starts, start, setStart,
      clear: () => setPicks([]), cancel: () => { if (!busy) setPicks(undefined) },
      locate: (point: Point) => setFocus({ point, zoom: true }), ready: catalog.ready, failure: catalog.failure, retry: catalog.retry },
    askDelete, confirmDelete, deleteRoute, exportRoute, canSave, save, section, setSection,
    drawZone, suggestCircuit, switchTool, tool, sketch, minVertices, removeVertex, moveVertex, removeShape, finishSketch,
    zoneBase: base, zoneEdits: history.edits, paused, deleting, unfinished, visitRegion,
    undo, redo, canUndo: zone ? !!history.past.length : sketch ? !!sketch.points.length : !!draft?.past.length,
    canRedo: zone ? !!history.future.length : !sketch && !!draft?.future.length,
    focus, selection, commit, chooseStart, select, patch, shift, place, removePoint, insertAt, nextKind, setPointKind,
  }
}
export type Editor = ReturnType<typeof useEditor>
