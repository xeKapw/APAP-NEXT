import type { Plan, Point, Route, Waypoint } from '../model'

export type Zone = 'inner' | 'outer' | 'sweep' | 'boundary'
export type Region = { index: number; zone: Zone }
export type ZoneEdit = Region & { points: Point[] }
type Step = Region & { edits: ZoneEdit[] }
export type ZoneHistory = { edits: ZoneEdit[]; past: Step[]; future: Step[] }
export const emptyHistory: ZoneHistory = { edits: [], past: [], future: [] }

function matches(a: Region, b: Region) {
  return a.index === b.index && a.zone === b.zone
}
function same(a: Point, b: Point) {
  return a.x === b.x && a.y === b.y
}
export function vertices(route: Route, region: Region, edits: ZoneEdit[] = []) {
  const changed = edits.find(e => matches(e, region))
  if (changed) return changed.points
  if (region.zone === 'boundary') return route.boundary ?? []
  const points = route.points[region.index]?.station?.[region.zone] ?? []
  return region.zone === 'sweep' && points.length > 3 && same(points[0], points.at(-1)!)
    ? points.slice(0, -1) : points
}

// A route boundary has no waypoint owner. Legacy station limits remain local.
export function regionFor(route: Route, zone: Zone, index: number): Region | undefined {
  if (zone === 'boundary') return { zone, index: -1 }
  const station = route.points[index]?.station
  if (!station || zone === 'sweep' && station.search === 'rotate' ||
      zone === 'outer' && !station.outer?.length) return
  return { index, zone }
}

export function editableZones(route: Route, zone: Zone, edits: ZoneEdit[], layer?: number): ZoneEdit[] {
  if (zone === 'boundary') {
    const region = { zone, index: -1 } as const
    return [{ ...region, points: vertices(route, region, edits) }]
  }
  const result: ZoneEdit[] = []
  route.points.forEach((p, i) => {
    if (layer != null && p.layer !== layer) return
    const region = regionFor(route, zone, i)
    if (!region) return
    const points = vertices(route, region, edits)
    if (points.length) result.push({ ...region, points })
  })
  return result
}

export function updateZone(route: Route, history: ZoneHistory, change: ZoneEdit): ZoneHistory {
  const { edits, past } = history
  const original = vertices(route, change)
  const next = edits.filter(e => !matches(e, change))
  if (original.length !== change.points.length || original.some((p, i) => !same(p, change.points[i])))
    next.push(change)
  const { index, zone } = change
  return { edits: next, past: [...past.slice(-59), { index, zone, edits }], future: [] }
}

export function restoreZone(history: ZoneHistory, action: 'past' | 'future') {
  const step = history[action].at(-1)
  if (!step) return
  const { past, future } = history
  const inverse = { ...step, edits: history.edits }
  return { index: step.index, zone: step.zone, history: {
    edits: step.edits,
    past: action === 'past' ? past.slice(0, -1) : [...past, inverse],
    future: action === 'future' ? future.slice(0, -1) : [...future, inverse],
  } }
}

export function incomplete(edit: ZoneEdit) {
  return edit.points.length > 0 && edit.points.length < 3
}

// Keep incomplete sketches outside route serialization. An empty edit removes the polygon only.
export function applyZones(route: Route, edits: ZoneEdit[]): Route {
  if (!edits.length) return route
  const points = route.points.slice()
  const result = { ...route, points }
  for (const edit of edits) {
    const { index, zone } = edit
    if (zone === 'boundary') {
      if (edit.points.length >= 3) result.boundary = edit.points
      else delete result.boundary
      continue
    }
    const point = points[index]
    if (!point?.station) continue
    const station = { ...point.station }
    if (!edit.points.length || incomplete(edit)) delete station[zone]
    else if (zone === 'sweep') {
      station.sweep = route.farmVersion ? edit.points : [...edit.points, edit.points[0]]
      station.closedSweep = !!route.farmVersion
      station.laps = station.laps || 1
    } else station[zone] = edit.points
    points[index] = { ...point, station }
  }
  return result
}

// The first and last planned legs connect the station to the loop. Detours are
// display geometry, never additional combat/search waypoints in the saved route.
export function circuitFill(point: Waypoint, sections?: Plan['legs']): Point[] {
  const ring = point.station?.closedSweep && point.station.sweep
  if (!ring || ring.length < 3) return []
  if (!sections) return ring
  if (sections.length !== ring.length + 2 || sections.some(s => s.gap || s.path.length < 2)) return []
  return sections.slice(1, -1).flatMap(s => s.path.slice(0, -1))
}
