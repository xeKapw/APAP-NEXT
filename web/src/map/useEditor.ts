import { compileHolds } from './flightPlan'
import { useAtlasRelief } from './TerrainMap'
import { routeRelief } from './relief'
import { useEffect, useMemo, useState } from 'react'
import { setDeparture, type Departure } from './departures'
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
      && validNumber(s.hard, { min: 0, max: 500, step: 1 }) && (!s.hard || s.soft < s.hard)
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
type Sketch = { zone?: 'inner'|'outer'|'sweep'; type: Shape; index: number; points: Point[] }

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
  const [sketch, setSketch] = useState<Sketch>()
  const [tool, setTool] = useState<Tool>('point')
  const [pointKind, setPointKind] = useState<'pass' | 'stop'>()
  const [section, setSection] = useState<Section>('list')
  const [onlyCurrentLayer, filterLayer] = useState(false)
  const [selection, selectAgain] = useState(0)
  const [focus, setFocus] = useState<{ point: Point }>()
  const [conflict, setConflict] = useState(false)
  const [askDelete, confirmDelete] = useState(false)
  const [switchTo, confirmSwitch] = useState<{ id: string; shiny: boolean }>()
  const [initialized, setInitialized] = useState(false)
  const { busy, run } = useAction()
  const raw = draft?.now.route
  const terrain = useAtlasRelief(editing && raw?.flightReference ? home?.atlas : undefined)
  const route = useMemo(() => raw && compileHolds(raw, routeRelief(raw, terrain)), [raw, terrain])
  const index = draft?.now.index ?? -1
  const current = route?.points[index]
  const invalidPoint = route?.points.findIndex((point, i) => !validWaypoint(point) ||
    (home && !insideAtlas(point, home.atlas)) ||
    ((route.spatialVersion === 1 || route.farmVersion && point.vertical) && !validVertical(point, i, route.flightReference))) ?? -1
  const nextKind = pointKind ?? (route?.purpose === 'farm_shiny' ? 'stop' : 'pass')
  const saved = home?.routes.find(row => row.id === route?.id)
  const changed = draft?.base !== raw || !!sketch
  const inUse = useRouteInUse(route?.id)
  const copyOnly = conflict || inUse || (!!route?.id && saved?.source !== 'local')
  const minVertices = sketch?.type === 'fences' || sketch?.zone === 'sweep' ? 3 : 2

  useEffect(() => setDraftChanged(changed), [changed, setDraftChanged])
  useEffect(() => { if (inUse || !editing) confirmDelete(false) }, [inUse, editing])
  function reset(route: Route) {
    setDraft(init(route))
    setPointKind(undefined)
    setConflict(false)
    filterLayer(false)
    setSection('list')
    setSketch(undefined)
    setTool(route.points.length ? 'pan' : 'point')
    setFocus(undefined)
    setInitialized(true)
  }
  async function open(id: string, shiny = false) {
    if (!home) return
    confirmSwitch(undefined)
    if (!id) return reset(blank(home.atlas, shiny))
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
  function selectRoute(id: string, shiny = group === 'shiny') {
    if (changed) confirmSwitch({ id, shiny })
    else void run(() => open(id, shiny))
  }
  useEffect(() => {
    if (!editing || !home || busy) return
    if (editRequest) {
      clearEdit()
      if (!editRequest.id || editRequest.id !== route?.id) selectRoute(editRequest.id, !!editRequest.shiny)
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
  function undo() {
    if (sketch) {
      setSketch({ ...sketch, points: sketch.points.slice(0, -1) })
      return
    }
    if (!draft?.past.length) return
    setDraft({ ...draft, past: draft.past.slice(0, -1), now: draft.past.at(-1)!,
      future: [draft.now, ...draft.future], group: undefined })
    setTool('pan')
  }
  function redo() {
    if (sketch || !draft?.future.length) return
    setDraft({ ...draft, future: draft.future.slice(1), now: draft.future[0],
      past: [...draft.past, draft.now], group: undefined })
    setTool('pan')
  }
  function switchTool(next: Tool, shapeIndex = -1) {
    if (!route) return
    if (next === 'roads' || next === 'fences') {
      setSketch({ type: next, index: shapeIndex, points: route[next][shapeIndex] || [] })
      setSection('features')
    } else {
      setSketch(undefined)
      if (next !== 'pan') setSection('list')
    }
    setTool(next)
  }
  function drawZone(zone:'inner'|'outer'|'sweep') {
    if (!current?.station) return
    const type = zone === 'sweep' ? 'roads' : 'fences'
    const points = current.station[zone] ?? []
    const repeated = zone === 'sweep' && points.length > 3 &&
      points[0].x === points.at(-1)?.x && points[0].y === points.at(-1)?.y
    setSketch({zone,type,index:-1,points:repeated ? points.slice(0,-1) : points})
    setTool(type)
  }
  function suggestCircuit() {
    if (!route || !current?.station || busy || sketch) return
    void run(async () => {
      const points = await request('suggestCircuit', {route,index})
      if (!points.length) throw new Error('editor.noRing')
      setSketch({zone:'sweep',type:'roads',index:-1,points})
      setTool('roads')
      setSection('list')
      setFocus({point:current})
    })
  }
  function finishSketch() {
    if (!route || !sketch || sketch.points.length < minVertices) return
    const { type, index, points } = sketch
    if (sketch.zone && current?.station) {
      patch({ station: { ...current.station, [sketch.zone]: sketch.zone === 'sweep' && !route.farmVersion ? [...points, points[0]] : points,
        ...(sketch.zone === 'sweep' ? { closedSweep: !!route.farmVersion, laps: current.station.laps || 1 } : {}) } })
      switchTool('pan')
      return
    }
    const shapes = route[type]
    commit({ ...route, [type]: at(shapes, index < 0 ? shapes.length : index, points) })
    switchTool('pan')
  }
  function removeShape(type: Shape, index: number) {
    if (route) commit({ ...route, [type]: route[type].filter((_, i) => i !== index) })
  }
  function select(index: number, move = true) {
    if (!draft || !route?.points[index] || sketch) return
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
      point.station = { seconds: 30, soft: 0, hard: 0, search: 'sweep', combat: 'normal', closedSweep: true }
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
      setSketch({ ...sketch, points: sketch.points.concat(p) })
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
  function removeVertex(i: number) {
    if (sketch) setSketch({ ...sketch, points: sketch.points.filter((_, index) => index !== i) })
  }
  function moveVertex(index: number, point: Point) {
    if (sketch) setSketch({ ...sketch, points: at(sketch.points, index, point) })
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
  function save(asCopy: boolean) {
    if (!route || !canSave) return
    void run(async () => {
      const result = await request('saveRoute', { route, asCopy: asCopy || copyOnly }).catch(preserveDraft)
      reset(result)
      await refreshRoutes(result.id)
      notify(t('editor.saved', { name: result.name }))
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
    group, selectRoute, switchTo, confirmSwitch, discard: () => switchTo && run(() => open(switchTo.id, switchTo.shiny)),
    askDelete, confirmDelete, deleteRoute, exportRoute, canSave, save, section, setSection,
    drawZone, suggestCircuit, switchTool, tool, sketch, minVertices, removeVertex, moveVertex, removeShape, finishSketch,
    undo, redo, canUndo: sketch ? !!sketch.points.length : !!draft?.past.length, canRedo: !sketch && !!draft?.future.length,
    focus, selection, commit, chooseStart, select, patch, shift, place, removePoint, insertAt, nextKind, setPointKind,
  }
}
export type Editor = ReturnType<typeof useEditor>
