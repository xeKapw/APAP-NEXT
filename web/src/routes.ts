import type { Atlas, Point, Route, RoutePurpose, Summary, Waypoint } from './model'

export type Purpose = Summary['purpose']

// The one place that picks lines for a page or a task. Lines of different purposes are kept apart:
// the patrol page shows patrol lines, a farm task is offered farm lines. An older summary without a
// purpose is a patrol line.
export function routesFor(routes: Summary[] | undefined, purpose: Purpose | 'farm', mapId?: string) {
  const expected = purpose === 'farm' ? 'patrol' : purpose
  return (routes ?? []).filter(row => {
    if (mapId && row.mapId !== mapId) return false
    if (purpose === 'farm_shiny' && row.farmStations) return true
    if (purpose === 'farm_shiny' && row.purpose === 'farm_mixed') return row.previewOnly === false || !!row.previewReason
    return (row.purpose ?? 'patrol') === expected && (purpose !== 'farm' || !row.flight && !row.spatialVersion)
  })
}

export function editorGroup(purpose?: RoutePurpose, farmStations = false): 'shiny' | 'patrol' {
  return farmStations || purpose === 'farm_shiny' || purpose === 'farm_mixed' ? 'shiny' : 'patrol'
}

export function editorRoutes(routes: Summary[] | undefined, map: string | undefined, group: 'shiny' | 'patrol') {
  if (group === 'patrol') return routesFor(routes, 'patrol', map).filter(line => !line.farmStations)
  return [...routesFor(routes, 'farm_mixed', map),
    ...routesFor(routes, 'farm_shiny', map).filter(line => line.purpose !== 'farm_mixed')]
}

// Match FlightSpeed.MaxReferenceSeconds, including the slowest panel and launch compensation.
export const maxReferenceSeconds = Math.floor(0x7fffffff / 1000 * .55) - 1
export const flightDefaults = { aboveGround: 30, radius: 5, tolerance: 4 }

export function farmStops(route: Route) {
  return route.purpose !== 'farm_shiny' ? route.points.filter(point => !!point.station)
    : route.points.slice(1).filter(point => point.kind === 'stop')
}
export function validDefaults(d: Route['defaults']) {
  return !d || (d.aboveGround >= 0 && d.aboveGround <= 5000 && d.radius >= .5 && d.radius <= 60 &&
    Number.isFinite(d.tolerance) && d.tolerance > 0)
}
export function validDraft(route: Route, mapId: string | undefined) {
  return route.mapId === mapId && validDefaults(route.defaults) && !!route.name.trim()
    && route.points.length >= (route.spatialVersion ? 2 : 1)
}
export function insideAtlas(p: Point, atlas: Atlas) {
  return p.x >= 0 && p.y >= 0 && p.x < atlas.width * atlas.metersPerPixel && p.y < atlas.height * atlas.metersPerPixel
}
export function newWaypoint(route: Route, point: Point, index: number, layer: number,
  kind: 'stop' | 'pass' = route.purpose === 'farm_shiny' ? 'stop' : 'pass'): Waypoint {
  if (route.purpose === 'farm_mixed') {
    // A converted spatial S line needs a target on every leg after the launch.
    const spatial = index > 0 && route.points.some(p => p.vertical)
    const segment = route.points[index]
    const { aboveGround, tolerance } = route.defaults ?? flightDefaults
    return { x: point.x, y: point.y, pointId: crypto.randomUUID(), kind: index ? kind : 'stop',
      radius: 3, layer, travel: spatial ? 'air' : segment?.travel ?? 'ground', interaction: '',
      ...(!spatial && index > 0 && segment?.travel === 'ground' && segment.directGround && { directGround: true }),
      ...(spatial && { vertical: { aboveGround, tolerance } }) }
  }
  if (route.spatialVersion && index > 0) {
    const { aboveGround, radius, tolerance } = route.defaults ?? flightDefaults
    return { x: point.x, y: point.y, kind, radius, layer, travel: 'air', interaction: '',
      vertical: route.flightReference ? undefined : { aboveGround, tolerance } }
  }
  return { x: point.x, y: point.y, kind: route.spatialVersion ? 'takeoff' : 'stop',
    radius: 3, layer, travel: 'ground', interaction: '' }
}

// A lift belongs to departure. At a shared stop, landing and the preceding
// descent belong to arrival, even if the following leg also takes off.
export function changeTravel(route: Route, to: number, travel: Waypoint['travel']): Route {
  const points = route.points.slice()
  if (points[to].travel === travel) return route
  points[to] = editWaypoint(points[to], { travel, directGround: undefined })
  if (route.farmVersion && to > 0 && travel === 'ground') {
    for (const index of [to - 1, to]) {
      const p = points[index]
      const actions = p.actions ?? []
      const landing = actions.findIndex(a => a.kind === 'land' || a.kind === 'dismount')
      let split = landing + 1
      if (landing < 0 && route.points[index].travel === 'air' && (p.station || route.points[index + 1]?.travel !== 'air')) {
        while (actions[split]?.kind === 'descend' && actions[split].mode !== 'smooth') split++
      }
      const incoming = p.travel === 'air'
      const outgoing = points[index + 1]?.travel === 'air'
      const keep = actions.filter((action, i) => {
        if (action.kind === 'mount' || action.kind === 'dismount' && index < to && !incoming) return true
        return i < split ? incoming : outgoing
      })
      points[index] = { ...p, actions: keep.length ? keep : undefined }
      if (!incoming)
        Object.assign(points[index], { vertical: undefined, altitude: undefined, calibrateGround: undefined,
          stationaryAltitude: undefined, holdTarget: undefined, holdMeters: undefined, autoHold: undefined,
          altitudeSeconds: undefined, altitudeMode: undefined })
    }
  }
  return { ...route, points }
}

export function editWaypoint(point: Waypoint, values: Partial<Waypoint>): Waypoint {
  const next = { ...point, ...values }
  if (point.autoPass) delete next.autoPass
  const dx = next.x - point.x, dy = next.y - point.y
  if (point.pointId && point.station && next.station && (dx || dy) && Number.isFinite(dx + dy)) {
    const shift = (path?: Point[]) => path?.map(p => ({ ...p, x: p.x + dx, y: p.y + dy }))
    next.station = { ...next.station, inner: shift(next.station.inner),
      sweep: shift(next.station.sweep) }
  }
  return next
}

type Station = NonNullable<Waypoint['station']>

// Apply the S preset only on a deliberate switch. Loading or editing an
// existing S + sweep station must never replace its selected search.
export function changeCombat(site: Station, combat: NonNullable<Station['combat']>): Station {
  if (combat === site.combat) return site
  return { ...site, combat, search: combat === 's' ? 'rotate' : 'sweep' }
}

// FarmStation.HasCircuit also accepts older open NEXT paths through the centre.
export function hasCircuit(site: Station) {
  const ring = site.sweep
  return site.search !== 'rotate' && (site.laps ?? 1) > 0 && !!ring && ring.length >= 2 &&
    ((!site.closedSweep && site.combat !== 's') ||
      ring.some(p => Math.hypot(p.x - ring[0].x, p.y - ring[0].y) > 1e-6))
}

export function searchStep(site: Station) {
  if (site.search === 'rotate') return 'rotate'
  if (site.laps === 0) return 'hold'
  return site.combat === 's' && !hasCircuit(site) ? 'rotate' : 'sweep'
}

export function searchLabel(site: Station) {
  const step = searchStep(site)
  if (step !== 'sweep') return 'mixed.' + step
  if (site.combat === 's') return 'mixed.vertexSearch'
  return hasCircuit(site) ? 'mixed.sweep' : 'mixed.hold'
}

export function searchHint(site: Station) {
  const step = searchStep(site)
  if (site.combat === 's') {
    if (step === 'sweep') return 'mixed.sweepS'
    if (step === 'hold') return 'mixed.holdS'
    return site.search === 'sweep' ? 'mixed.noPathS' : 'mixed.lockFirst'
  }
  if (step === 'rotate') return site.mode === 'boss' ? 'mixed.probeBoss' : 'mixed.turnFirst'
  if (step === 'hold') return 'mixed.holdNormal'
  return hasCircuit(site) ? 'mixed.ringNormal' : 'mixed.noPathNormal'
}

export function sweepPath(point: Waypoint): Point[] {
  const site = point.station
  if (!site?.sweep || !hasCircuit(site)) return []
  return site.closedSweep ? [point, ...site.sweep, site.sweep[0], point] : [point, ...site.sweep, point]
}

export function flightDraft(route: Route, purpose: Exclude<RoutePurpose, 'farm_mixed'>): Route {
  return { ...route, purpose, defaults: { ...flightDefaults }, spatialVersion: 1, flight: true, loop: false, previewOnly: true }
}

export function airStop(point: Waypoint, index: number) {
  return index > 0 && point.travel === 'air' && point.kind === 'stop'
}

export function changePointKind(kind: Waypoint['kind']): Partial<Waypoint> {
  return { kind, station: null, dwellSeconds: undefined, calibrateGround: undefined }
}

export function validVertical(point: Waypoint, index: number, reference?: number | null) {
  if (reference === 900) return !point.vertical && !point.calibrateGround && Math.abs(point.altitudeSeconds ?? 0) <= maxReferenceSeconds &&
    (point.holdMeters == null || !point.holdTarget && Number.isFinite(point.holdMeters))
  if (point.calibrateGround && !airStop(point, index)) return false
  const target = point.vertical
  if (!target) return index === 0
  const { z, aboveGround, tolerance } = target
  return Number.isFinite(tolerance) && tolerance > 0 && (z != null
    ? aboveGround == null && z >= -2000 && z <= 5000
    : aboveGround != null && aboveGround >= 0 && aboveGround <= 5000)
}
