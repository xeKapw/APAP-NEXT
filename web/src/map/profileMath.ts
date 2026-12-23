import type { FlightBand, Point, Route, VerticalTarget, Waypoint } from '../model'
import type { newWaypoint } from '../routes'

type Sample = Point & { distance: number; ground?: number; flight?: number; layers?: number[] }
export type Profile = { samples: Sample[]; nodes: number[]; unitsPerMeter?: number; bands?: FlightBand[] }

// Apply the planner's selection only after the flight has been projected from its launch datum.
// A very short passage can fall between two samples. Its exact extent is still drawn below.
export function layeredProfile(profile: Profile, bands?: FlightBand[]): Profile {
  if (!bands?.length) return profile
  let i = 0
  const samples = profile.samples.map(s => {
    while (i < bands.length && bands[i].end < s.distance - 1e-7) i++
    for (let j = i; j < bands.length && bands[j].start <= s.distance + 1e-7; j++) {
      const { heights, floor } = bands[j]
      if (s.ground == null || s.ground !== heights.at(-1) && s.distance > 0) continue
      return { ...s, layers: heights, ground: s.distance === 0 ? s.ground : floor }
    }
    return s
  })
  return { ...profile, samples, bands }
}

// Both the planner and the unsaved draft use map units. Convert only for display.
export function routeMeters(distance: number, unitsPerMeter = 1) {
  return distance / unitsPerMeter
}

// Reserve endpoints for every leg. Never present a truncated prefix as a complete route.
export function sampleProfile(points: Waypoint[], elevation: ((p: Point) => number | undefined) | undefined,
  target: (p: Waypoint, ground?: number) => number | undefined, unitsPerMeter = 1, detailed = false): Profile | undefined {
  if (points.length < 2 || points.length > 2049) return
  const cap = Math.min(256, Math.floor(4096 / (points.length - 1)))
  // Keep every vertex. Distribute the remaining graph budget by distance so that a
  // dense group of short legs never exhausts the samples for a long final leg.
  const total = detailed ? points.reduce((sum, p, i) => i ? sum +
    routeMeters(Math.hypot(p.x - points[i - 1].x, p.y - points[i - 1].y), unitsPerMeter) : sum, 0) : 0
  const step = Math.max(1, total / (4097 - points.length))
  const samples: Sample[] = [], nodes: number[] = []
  for (const [i, p] of points.entries()) {
    const prev = samples.at(-1)
    const distance = (prev?.distance ?? 0) + (prev ? routeMeters(Math.hypot(p.x - prev.x, p.y - prev.y), unitsPerMeter) : 0)
    if (!Number.isFinite(distance)) return
    const ground = elevation?.(p)
    const z = p.vertical ? target(p, ground) : undefined
    const flight = Number.isFinite(z) ? z : undefined
    if (prev) {
      const length = distance - prev.distance
      const count = detailed ? Math.ceil(length / step) : Math.min(cap, Math.ceil(length / 5))
      for (let j = 1; j < count; j++) {
        const f = j / count
        const xy = { x: prev.x + f * (p.x - prev.x), y: prev.y + f * (p.y - prev.y) }
        samples.push({ ...xy, distance: prev.distance + f * length, ground: elevation?.(xy),
          flight: prev.flight == null || flight == null ? undefined : prev.flight + f * (flight - prev.flight) })
      }
    }
    nodes[i] = samples.length
    samples.push({ x: p.x, y: p.y, distance, ground, flight })
  }
  return { samples, nodes, unitsPerMeter }
}

export function clearanceAt(s: Sample) {
  return s.flight == null || s.ground == null ? undefined : s.flight - s.ground
}

// A single path for all waypoint dots keeps selection changes independent of route size.
export function profilePlot({ samples, nodes, bands: layers = [] }: Profile) {
  const distance = samples.at(-1)!.distance
  let low = Infinity, high = -Infinity, minimum = Infinity
  const gaps = samples.map((s, i) => {
    low = Math.min(low, s.flight ?? Infinity, s.ground ?? Infinity)
    high = Math.max(high, s.flight ?? -Infinity, s.ground ?? -Infinity)
    // Draw the launch rise, but start measuring flight clearance once the lift is complete.
    const gap = i === 0 && nodes[0] === 1 && (samples[1]?.flight ?? -Infinity) > (s.flight ?? Infinity)
      ? clearanceAt(samples[1]) : clearanceAt(s)
    minimum = Math.min(minimum, gap ?? Infinity)
    return gap
  })
  const xs = samples.map((s, i) => 1000 * (distance ? s.distance / distance : i / (samples.length - 1)))
  for (const b of layers) {
    low = Math.min(low, b.heights[0])
    high = Math.max(high, b.heights.at(-1)!)
  }
  const y = (z: number) => high === low ? 46 : 84 - 76 * (z - low) / (high - low)
  // Draw independent horizontal spans. A change of layer number must never draw a vertical wall.
  const other = distance ? layers.map(b => b.heights.slice(1).map(z =>
    `M${(1000 * b.start / distance).toFixed(3)},${y(z).toFixed(2)}H${(1000 * b.end / distance).toFixed(3)}`).join('')).join('') : ''
  const under = layers.some(b => b.under)
  function line(key: 'flight' | 'ground') {
    return samples.map((s, i) => {
      // Keep the geography fixed when switching between a lower passage and an overflight.
      const z = key === 'ground' ? s.layers?.[0] ?? s.ground : s.flight
      return z == null ? '' : `${samples[i - 1]?.[key] == null ? 'M' : 'L'}${xs[i].toFixed(2)},${y(z).toFixed(2)}`
    }).join('')
  }
  function bands(mark: (gap: number | undefined) => boolean) {
    let path = '', start = -1
    for (let i = 1; i < gaps.length; i++) {
      const active = mark(gaps[i - 1]) || mark(gaps[i])
      if (active && start < 0) start = i - 1
      if (start >= 0 && (!active || i === gaps.length - 1)) {
        path += `M${xs[start]},95H${xs[active ? i : i - 1]}`
        start = -1
      }
    }
    return path
  }
  const dots = nodes.map(n => {
    const z = samples[n].flight
    return z == null ? '' : `M${xs[n].toFixed(2)},${y(z).toFixed(2)}h0`
  })
  function sampleIndex(x: number) {
    // Pick the height after a stationary adjustment when two samples share a column.
    let left = 0, right = xs.length - 1
    while (left < right) {
      const mid = (left + right) >>> 1
      if ((xs[mid] + xs[mid + 1]) / 2 <= x) left = mid + 1
      else right = mid
    }
    return left
  }
  function nearest(x: number, selected = -1) {
    let left = 0, right = nodes.length - 1
    while (left < right) {
      const mid = (left + right) >>> 1
      if (xs[nodes[mid]] < x) left = mid + 1
      else right = mid
    }
    let hit = left && x - xs[nodes[left - 1]] <= xs[nodes[left]] - x ? left - 1 : left
    const column = xs[nodes[hit]]
    if (selected >= 0 && xs[nodes[selected]] === column && xs[nodes[selected + 1]] === column) return selected + 1
    while (hit > 0 && xs[nodes[hit - 1]] === column) hit--
    return hit
  }
  return { distance, minimum, xs, dots, nearest, sampleIndex, other, under, ground: line('ground'), flight: line('flight'), markers: dots.join(''),
    missing: bands(gap => gap == null), risk: (clearance: number) => bands(gap => gap != null && gap < clearance - 1e-5) }
}

function liftedTarget(z: number, clearance: number, tolerance: number): VerticalTarget {
  return z >= -2000 && z <= 5000 ? { z, tolerance } : { aboveGround: clearance, tolerance }
}

export function liftProfile(route: Route, { samples, nodes }: Profile, clearance: number,
  create: typeof newWaypoint) {
  const { points } = route
  const result: Waypoint[] = [], indices: number[] = []
  const heights = nodes.map(n => samples[n].flight)
  const adjusted = points.map((p, i) => {
    const s = samples[nodes[i]], v = p.vertical
    if (!i || p.kind !== 'pass' || p.travel !== 'air' || p.station || !v || s.ground == null || s.flight == null
      || s.flight >= s.ground + clearance) return p
    const z = s.ground + clearance
    heights[i] = z
    return { ...p, vertical: v.z != null ? liftedTarget(z, clearance, v.tolerance) : { ...v, aboveGround: clearance } }
  })

  for (const [i, point] of adjusted.entries()) {
    const a = heights[i - 1], b = heights[i]
    if (i && a != null && b != null && point.vertical) {
      // Upper convex chain: drop bends already cleared by the chord between their neighbours.
      const chain: { sample: Sample; z: number }[] = []
      for (let j = nodes[i - 1]; j <= nodes[i]; j++) {
        const s = samples[j]
        if (s.ground == null) { chain.length = 0; break }
        const z = j === nodes[i - 1] ? a : j === nodes[i] ? b : s.ground + clearance
        while (chain.length >= 2) {
          const u = chain.at(-2)!, v = chain.at(-1)!
          if ((v.z - u.z) * (s.distance - u.sample.distance) >
            (z - u.z) * (v.sample.distance - u.sample.distance) + 1e-7) break
          chain.pop()
        }
        chain.push({ sample: s, z })
      }
      for (const { sample, z } of chain.slice(1, -1)) {
        const pass = create(route, sample, i, point.layer, 'pass')
        result.push({ ...pass, vertical: liftedTarget(z, clearance, pass.vertical!.tolerance) })
      }
    }
    indices.push(result.length)
    result.push(point)
  }
  return { points: result, indices, raised: adjusted.filter((p, i) => p !== points[i]).length,
    inserted: result.length - points.length }
}
