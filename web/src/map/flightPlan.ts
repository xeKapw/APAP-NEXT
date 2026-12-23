import type { Point, Route, Waypoint } from '../model'
import type { Profile } from './profileMath'
import { duration, meters, movingDelta, takeoff } from './flightTime.ts'

type Terrain = {
  elevation: (p: Point) => number | undefined
  teleports: (Point & { landing?: Point; landingAltitude?: number })[]
}

export function flightFloor(p: Waypoint, terrain?: Terrain) {
  const pin = p.teleport
  if (pin && !p.bossName) {
    const node = terrain?.teleports.find(n => Math.hypot(pin.x - n.x, pin.y - n.y) < 1 &&
      n.landing && Math.hypot(p.x - n.landing.x, p.y - n.landing.y) < 2)
    if (node?.landingAltitude != null) return node.landingAltitude
  }
  return terrain?.elevation(p)
}

// Absolute altitude depends on the launch datum. Only clearance needs the destination surface too.
export function holdStart(points: Waypoint[], index: number, terrain?: Terrain) {
  const origin = flightFloor(points[0], terrain)
  if (origin == null) return
  let level = origin + takeoff
  for (const p of points.slice(0, index))
    level += p.holdMeters ?? meters(p.altitudeSeconds ?? 0, p.altitudeMode ?? 'stop')
  return Number.isFinite(level) ? level : undefined
}

export function holdOffset(points: Waypoint[], index: number, terrain?: Terrain, level = holdStart(points, index, terrain)) {
  const target = points[index].altitudeMode === 'smooth' && points[index + 1] ? index + 1 : index
  const floor = target ? terrain?.elevation(points[target]) : flightFloor(points[0], terrain)
  if (level != null && floor != null) return level - floor
}

function targetSeconds(p: Waypoint, level: number, floor?: number) {
  const mode = p.altitudeMode ?? 'stop'
  if (p.holdMeters != null) return rounded(duration(p.holdMeters, mode))
  const target = p.holdTarget
  if (!target) return p.altitudeSeconds ?? 0
  const { z, aboveGround, tolerance } = target
  const value = z ?? aboveGround ?? NaN
  if ((z == null) === (aboveGround == null) || !Number.isFinite(tolerance) || tolerance <= 0 ||
    !(value >= (z == null ? 0 : -2000) && value <= 5000)) return NaN
  const delta = (z ?? ((floor ?? NaN) + value)) - level
  return Math.abs(delta) <= tolerance ? 0 : rounded(duration(delta, mode))
}

// Resolve fixed heights once per edit. Plain timed actions keep their original seconds.
export function compileHolds(route: Route, terrain?: Terrain): Route {
  if (!route.flightReference || !route.points.some(p => p.holdTarget || p.holdMeters != null)) return route
  const origin = flightFloor(route.points[0], terrain)
  let level = origin == null ? NaN : origin + takeoff
  const points = route.points.map((p, i, all) => {
    const mode = p.altitudeMode ?? 'stop'
    const j = mode === 'smooth' ? i + 1 : i
    const floor = !j ? origin : p.holdTarget && all[j] ? terrain?.elevation(all[j]) : undefined
    const seconds = p.holdTarget && !all[j] ? NaN : targetSeconds(p, level, floor)
    level += p.holdMeters ?? meters(seconds, mode)
    return p.holdTarget || p.holdMeters != null ? { ...p, altitudeSeconds: seconds } : p
  })
  return { ...route, points }
}

const rounded = (s: number) => Number(s.toFixed(8))

// Old non-zero holds have no authoring metadata. Treat them as manual until explicitly replaced.
export function manualHold(p: Waypoint) {
  return !p.autoHold && (p.holdMeters != null || !!p.holdTarget || !!p.altitudeSeconds)
}

export function timedProfile(points: Waypoint[], base: Profile): Profile {
  const samples: Profile['samples'] = [], nodes: number[] = []
  const origin = base.samples[0].ground
  let level = origin == null ? undefined : origin + takeoff
  for (const [i, point] of points.entries()) {
    const a = base.nodes[i], b = base.nodes[i + 1]
    const start = base.samples[a]
    const seconds = point.altitudeSeconds ?? 0
    const moving = point.altitudeMode === 'smooth' && b != null
    if (seconds && !moving && level != null) {
      samples.push({ ...start, flight: level })
      level += point.holdMeters ?? meters(seconds, point.altitudeMode ?? 'stop')
    }
    nodes.push(samples.length)
    samples.push({ ...start, flight: level })
    if (b == null) break
    for (let j = a + 1; j < b; j++) {
      const s = base.samples[j]
      samples.push({ ...s, flight: level == null ? undefined :
        level + (moving ? movingDelta(seconds, s.distance - start.distance) : 0) })
    }
    if (moving && level != null) level += point.holdMeters ?? meters(seconds, 'smooth')
  }
  return { samples, nodes, unitsPerMeter: base.unitsPerMeter }
}
