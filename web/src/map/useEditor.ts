import { useEffect, useState } from 'react'
import { request, useRouteInUse } from '../bridge'
import type { Atlas, Point, Route, Waypoint } from '../model'
import { t } from '../text'
import { notify, useAction, validNumber } from '../ui'
import { useWorkspace } from '../workspace'

export const waypointLimits = {
  radius: { min: 0.5, max: 60 },
  layer: { min: -128, max: 128, step: 1 },
  altitudeSeconds: { min: -30, max: 30 },
}
export const campLimits = {
  bossCampKills: {min:1, max:20, step:1},
  bossDailyLimit: {min:0, max:50, step:1},
  bossRespawnS: {min:5, max:600, step:0.1},
}
export function validWaypoint(point: Waypoint) {
  const s = point.station
  return Number.isFinite(point.x) && Number.isFinite(point.y)
    && validNumber(point.radius, waypointLimits.radius) && validNumber(point.layer, waypointLimits.layer)
    && validNumber(point.altitudeSeconds ?? 0, waypointLimits.altitudeSeconds)
    && (!s || (validNumber(s.bossCampKills ?? 5, campLimits.bossCampKills)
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
export type Tool = 'pan' | 'point' | 'insert' | 'teleport' | Shape
export type Section = 'list' | 'features'
type Sketch = { zone?: 'inner'|'outer'|'sweep'; type: Shape; index: number; points: Point[] }

function blank(atlas: Atlas): Route {
  return {
    id: '', name: t('editor.default'), points: [], roads: [], fences: [], loop: false,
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
  const { home, refreshRoutes, editRequest, selected, clearEdit, setDraftChanged } = useWorkspace()
  const [draft, setDraft] = useState<Draft>()
  const [sketch, setSketch] = useState<Sketch>()
  const [tool, setTool] = useState<Tool>('point')
  const [section, setSection] = useState<Section>('list')
  const [onlyCurrentLayer, filterLayer] = useState(false)
  const [focus, setFocus] = useState<{ point: Point }>()
  const [conflict, setConflict] = useState(false)
  const [askDelete, confirmDelete] = useState(false)
  const [switchTo, confirmSwitch] = useState<string>()
  const [initialized, setInitialized] = useState(false)
  const { busy, run } = useAction()
  const route = draft?.now.route
  const index = draft?.now.index ?? -1
  const current = route?.points[index]
  const invalidPoint = route?.points.findIndex(point => !validWaypoint(point)) ?? -1
  const saved = home?.routes.find(row => row.id === route?.id)
  const changed = draft?.base !== route || !!sketch
  const inUse = useRouteInUse(route?.id)
  const copyOnly = conflict || inUse || (!!route?.id && saved?.source !== 'local')
  const minVertices = sketch?.type === 'fences' ? 3 : 2

  useEffect(() => setDraftChanged(changed), [changed, setDraftChanged])
  useEffect(() => { if (inUse || !editing) confirmDelete(false) }, [inUse, editing])
  function reset(route: Route) {
    setDraft(init(route))
    setConflict(false)
    filterLayer(false)
    setSection('list')
    setSketch(undefined)
    setTool(route.points.length ? 'pan' : 'point')
    setFocus(undefined)
    setInitialized(true)
  }
  async function open(id: string) {
    if (!home) return
    confirmSwitch(undefined)
    if (id) reset(await request('route', { id }))
    else reset(blank(home.atlas))
  }
  function selectRoute(id: string) {
    if (changed) confirmSwitch(id)
    else void run(() => open(id))
  }
  useEffect(() => {
    if (!editing || !home || busy) return
    if (editRequest) {
      clearEdit()
      if (!editRequest.id || editRequest.id !== route?.id) selectRoute(editRequest.id)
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
    setSketch({zone,type,index:-1,points:current.station[zone] ?? []})
    setTool(type)
  }
  function finishSketch() {
    if (!route || !sketch || sketch.points.length < minVertices) return
    const { type, index, points } = sketch
    if (sketch.zone && current?.station) {
      patch({station:{...current.station,[sketch.zone]:points}})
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
    setDraft({ ...draft, now: { route, index }, group: undefined })
    if (move && validWaypoint(route.points[index])) setFocus({ point: route.points[index] })
    if (tool === 'teleport') setTool('pan')
  }
  function patch(values: Partial<Waypoint>, group?: string, atIndex = index) {
    if (!route?.points[atIndex]) return
    const point = { ...route.points[atIndex], ...values }
    commit({ ...route, points: at(route.points, atIndex, point) },
      atIndex, group ? atIndex + ':' + group : undefined)
  }
  function removePoint() {
    if (!route || !current) return
    const points = route.points.filter((_, i) => i !== index)
    commit({ ...route, points }, Math.min(index, points.length - 1))
    setTool(points.length ? 'pan' : 'point')
  }
  function shift(to: number) {
    if (!route?.points[to] || !current) return
    const points = route.points.slice()
    points.splice(index, 1)
    points.splice(to, 0, current)
    commit({ ...route, points }, to)
  }
  function place(p: Point) {
    if (!route) return
    if (sketch) {
      setSketch({ ...sketch, points: sketch.points.concat(p) })
    } else if (tool === 'teleport') {
      patch({ teleport: p, bossName: null })
      setTool('pan')
    } else if (tool === 'point' || tool === 'insert') {
      const points = route.points.slice()
      const target = tool === 'insert' ? index + 1 : points.length
      points.splice(target, 0, {
        ...p, kind: 'stop', radius: 3, layer: current?.layer ?? 0, travel: route.flight ? 'air' : 'ground', interaction: '',
      })
      commit({ ...route, points }, target)
      setSection('list')
    }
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
  function save(asCopy: boolean) {
    if (!route || sketch || invalidPoint >= 0) return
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
      reset(blank(home.atlas))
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
    filterLayer, visibleLayer: onlyCurrentLayer && invalidPoint < 0 ? current?.layer : undefined,
    selectRoute, switchTo, confirmSwitch, discard: () => switchTo !== undefined && run(() => open(switchTo)),
    askDelete, confirmDelete, deleteRoute, exportRoute, save, section, setSection,
    drawZone, switchTool, tool, sketch, minVertices, moveVertex, removeShape, finishSketch,
    undo, redo, canUndo: sketch ? !!sketch.points.length : !!draft?.past.length, canRedo: !sketch && !!draft?.future.length,
    focus, commit, select, patch, shift, place, removePoint,
  }
}
export type Editor = ReturnType<typeof useEditor>
