import test from 'node:test'
import assert from 'node:assert/strict'
import { compileHolds, flightFloor, holdOffset, manualHold, timedProfile } from '../src/map/flightPlan.ts'
import { editWaypoint } from '../src/routes.ts'
import { profilePlot, routeMeters, sampleProfile } from '../src/map/profileMath.ts'
import { duration, meters, flightTime } from '../src/map/flightTime.ts'

test('clearance uses the landing layer, then the destination of each timed action', () => {
  const terrain = { elevation: p => p.x === 0 ? 201 : 180,
    teleports: [{ x: 2, y: 0, landing: { x: 0, y: 0 }, landingAltitude: 165 }] }
  const points = [
    { x: 0, y: 0, teleport: { x: 2, y: 0 }, altitudeMode: 'smooth', altitudeSeconds: duration(20, 'smooth') },
    { x: 50, y: 0, altitudeMode: 'stop', altitudeSeconds: duration(-4, 'stop') },
    { x: 70, y: 0, altitudeMode: 'stop' },
  ]
  assert.equal(flightFloor(points[0], terrain), 165)
  assert.equal(flightFloor({ ...points[0], x: 3 }, terrain), 180)
  assert.equal(holdOffset(points, 0), undefined)
  for (const [i, expected] of [-9.3, 10.7, 6.7].entries()) {
    const offset = holdOffset(points, i, terrain)
    assert.ok(Math.abs(offset - expected) < 1e-8)
    const mode = points[i].altitudeMode
    assert.ok(Math.abs(offset + meters(duration(5 - offset, mode), mode) - 5) < 1e-8)
  }
  points[0].altitudeMode = 'stop'
  assert.ok(Math.abs(holdOffset(points, 0, terrain) - 5.7) < 1e-8)
})

test('timed holds and fixed heights share a route without changing action modes', () => {
  const terrain = { elevation: p => p.x + 100, teleports: [] }
  const route = { flightReference: 900, points: [
    { x: 0, altitudeSeconds: 1 },
    { x: 1, altitudeMode: 'smooth', holdTarget: { aboveGround: 20, tolerance: 1 } },
    { x: 10, altitudeMode: 'stop', holdTarget: { z: 125, tolerance: 1 } },
    { x: 12, altitudeSeconds: -2 },
  ] }
  const first = compileHolds(route, terrain)
  route.points[0] = { ...route.points[0], altitudeSeconds: 4 }
  const second = compileHolds(route, terrain)
  assert.ok(first.points[1].altitudeSeconds > 0 && second.points[1].altitudeSeconds < 0)
  for (const plan of [first, second]) {
    const [a,b,c,d] = plan.points
    const h = 105.7 + meters(a.altitudeSeconds, 'stop') + meters(b.altitudeSeconds, b.altitudeMode)
    assert.ok(Math.abs(h - 130) < 1e-6)
    assert.ok(Math.abs(h + meters(c.altitudeSeconds, c.altitudeMode) - 125) < 1e-6)
    assert.equal(d.altitudeSeconds, -2)
  }
  assert.ok(Number.isNaN(compileHolds(route).points[1].altitudeSeconds))
  route.points[1].altitudeMode = 'stop'
  const here = compileHolds(route, terrain).points[1]
  assert.ok(Math.abs(105.7 + meters(4, 'stop') + meters(here.altitudeSeconds, 'stop') - 121) < 1e-6)
})

test('authored 900 patrol holds round trip through meters and cached speeds', () => {
  for (const mode of ['stop', 'smooth']) for (const delta of [1, -3, 18, -21]) {
    const s = duration(delta, mode)
    assert.ok(Math.abs(meters(s, mode) - delta) < 1e-9)
    for (const speed of [500, 800, 900, 1200, 2000]) {
      const local = flightTime(s, mode, mode, speed)
      assert.ok(Math.abs(flightTime(local, mode, mode, speed, true) - s) < 1e-9)
    }
  }
  assert.equal(meters(1.34, 'stop'), 12.06)
})

test('Felis profiles use scene metres for time and preserve XY and arrival radii in map units', () => {
  assert.equal(routeMeters(84, .84), 100)
  assert.equal(routeMeters(84), 84)
  const points = [{ x: 0, y: 0, radius: 3 }, { x: 84, y: 0, radius: 4.2 }]
  const sample = p => sampleProfile(p, q => q.x < 42 ? 30 : 0, () => undefined, .84)
  const base = sample(points)
  assert.equal(base.samples.at(-1).distance, 100)
  assert.equal(base.samples.at(-1).x, 84)
  assert.equal(points[1].radius, 4.2)
})

test('the launch rise is drawn but clearance starts after takeoff', () => {
  const points = [{ x: 0, y: 0, altitudeSeconds: duration(14.3, 'stop') }, { x: 200, y: 0 }]
  const plot = elevation => timedProfile(points, sampleProfile(points, elevation, () => undefined, 1, true))
  const flat = plot(() => 100)
  assert.equal(flat.samples[1].distance, 0)
  assert.equal(flat.samples[0].flight, 105.7)
  const graph = profilePlot(flat)
  assert.equal(graph.sampleIndex(0), 1)
  assert.equal(flat.samples[graph.sampleIndex(750)].distance, 150)
  assert.equal(graph.sampleIndex(1000), flat.samples.length - 1)
  assert.equal(graph.minimum, 20)
  assert.equal(profilePlot(flat).risk(20), '')
  assert.ok(profilePlot(plot(p => p.x === 187 ? 103 : 100)).risk(20))
  assert.ok(profilePlot(plot(p => p.x === 90 ? undefined : 100)).missing)
})

test('saved automatic passes project a moving climb and descent without changing their targets', () => {
  const elevation = () => 100
  const route = { flightReference: 900, points: [
    { x: 0, y: 0, holdTarget: { aboveGround: 20, tolerance: .01 }, autoHold: true },
    { x: 6, y: 0, holdTarget: { z: 160, tolerance: .01 }, autoHold: true, autoPass: true, altitudeMode: 'smooth' },
    { x: 140, y: 0, holdTarget: { aboveGround: 20, tolerance: .01 }, autoHold: true, autoPass: true, altitudeMode: 'smooth' },
    { x: 200, y: 0 },
  ] }
  const saved = compileHolds(route, { elevation, teleports: [] })
  assert.deepEqual(compileHolds(JSON.parse(JSON.stringify(saved)), { elevation, teleports: [] }), saved)
  const view = timedProfile(saved.points, sampleProfile(saved.points, elevation, () => undefined, 1, true))
  const at = x => view.samples.find(p => p.distance === x).flight
  assert.ok(at(24) > 120 && at(24) < 160)
  assert.ok(Math.abs(at(70) - 160) < 1e-6)
  assert.ok(at(167) > 120 && at(167) < 160)
  assert.ok(Math.abs(at(200) - 120) < 1e-6)
  assert.equal(profilePlot(view).risk(20), '')
})

test('editing an automatic pass preserves the point and distinguishes explicit zero from an empty hold', () => {
  const p = { x: 6, y: 0, autoPass: true, autoHold: true, altitudeSeconds: 1 }
  assert.equal(manualHold(p), false)
  assert.equal(manualHold({}), false)
  assert.equal(manualHold({ holdMeters: 0 }), true)
  assert.equal(manualHold({ altitudeSeconds: .05 }), true)
  assert.equal(manualHold({ holdTarget: { z: 120 } }), true)
  assert.equal(editWaypoint(p, { x: 9 }).autoPass, undefined)
  assert.equal(p.autoPass, true)
})

test('dense early nodes leave enough samples for the full long final leg', () => {
  const points = Array.from({ length: 2048 }, (_, x) => ({ x: x / 10, y: 0 }))
  points.push({ x: 8200, y: 0 })
  const view = sampleProfile(points, p => p.x / 10, () => undefined, 1, true)
  assert.ok(view.samples.length <= 4097)
  assert.ok(view.nodes.at(-1) - view.nodes.at(-2) > 1600)
  assert.equal(view.samples.at(-1).ground, 820)
  assert.equal(view.nodes.length, points.length)
})

test('relative holds need no ground, targets within tolerance do not add a pulse', () => {
  const route = { flightReference: 900, points: [{ holdMeters: -2.5 }, { holdTarget: { z: 104, tolerance: 1 } }] }
  const blank = compileHolds(route)
  assert.ok(Math.abs(meters(blank.points[0].altitudeSeconds, 'stop') + 2.5) < 1e-6)
  assert.ok(Number.isNaN(blank.points[1].altitudeSeconds))
  const terrain = { elevation: () => 100, teleports: [] }
  assert.equal(compileHolds(route, terrain).points[1].altitudeSeconds, 0)
  route.points[1].altitudeMode = 'smooth'
  assert.ok(Number.isNaN(compileHolds(route, terrain).points[1].altitudeSeconds))
})
