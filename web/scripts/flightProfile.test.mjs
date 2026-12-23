import test from 'node:test'
import assert from 'node:assert/strict'
import { flightDraft, newWaypoint, validVertical } from '../src/routes.ts'
import { verticalHeight } from '../src/map/relief.ts'
import { clearanceAt, layeredProfile, liftProfile, profilePlot, sampleProfile } from '../src/map/profileMath.ts'

function routeWith(...targets) {
  const route = flightDraft({}, 'farm_shiny')
  route.points = targets.map((vertical, i) => ({ ...newWaypoint(route, { x: i * 20, y: 0 }, i, 2), vertical }))
  return route
}
const profile = (route, elevation) => sampleProfile(route.points, elevation, verticalHeight)

test('upper surfaces remain visible without becoming a false low-flight warning below an island', () => {
  const route = routeWith({ z: 130, tolerance: 1 }, { z: 130, tolerance: 1 })
  const raw = profile(route, ({ x }) => x === 10 ? 286 : 100)
  const bands = [{ start: 9, end: 11, heights: [100, 215, 286], floor: 100, under: true }]
  const next = layeredProfile(raw, bands)
  const plot = profilePlot(next)
  assert.equal(plot.minimum, 30)
  assert.equal(plot.risk(30), '')
  assert.equal(plot.under, true)
  assert.equal(plot.other.match(/M/g).length, 2)
  assert.ok(!plot.other.includes('L'))
  assert.deepEqual(next.samples[2].layers, [100, 215, 286])
  assert.equal(raw.samples[2].ground, 286)
  const over = profilePlot(layeredProfile(raw, [{ ...bands[0], floor: 286, under: false }]))
  assert.equal(over.minimum, -156)
  assert.equal(over.ground, plot.ground)
  assert.equal(over.other, plot.other)
  assert.equal(layeredProfile(raw, []), raw)
})

test('layer bands use distance, preserve measured launch height and draw even between coarse samples', () => {
  const route = routeWith({ z: 132, tolerance: 1 }, { z: 132, tolerance: 1 })
  const raw = profile(route, ({ x }) => x === 0 ? 102 : 100)
  const view = layeredProfile(raw, [
    { start: 0, end: 1, heights: [101, 188], floor: 101, under: true },
    { start: 6, end: 6.1, heights: [100, 190], floor: 100, under: true },
  ])
  assert.equal(view.samples[0].ground, 102)
  assert.equal(profilePlot(view).minimum, 30)
  assert.equal(profilePlot(view).other.match(/M/g).length, 2)
  assert.deepEqual(view.nodes, raw.nodes)
})

test('no takeoff target: neither terrain nor legacy height supplies flight altitude', () => {
  const route = routeWith(null, { z: 25, tolerance: 2 })
  route.points[0].height = 12
  const view = profile(route, () => 30)
  assert.ok(view.samples.slice(0, -1).every(s => clearanceAt(s) === undefined))
  assert.equal(clearanceAt(view.samples.at(-1)), -5)
  assert.deepEqual(liftProfile(route, view, 10, newWaypoint).points, route.points)
})

test('ridge between combat stops inserts only a pass, preserving original targets and selection', () => {
  const route = routeWith(null, { z: 20, tolerance: 1 }, { aboveGround: 20, tolerance: 2 })
  const terrain = ({ x }) => Math.max(0, 40 - 4 * Math.abs(x - 30))
  const view = profile(route, terrain)
  assert.equal(Math.min(...view.samples.slice(view.nodes[1]).map(clearanceAt)), -20)
  const edit = liftProfile(route, view, 10, newWaypoint)
  assert.equal(edit.inserted, 1)
  route.points.forEach((p, i) => assert.equal(edit.points[edit.indices[i]], p))
  const pass = edit.points[2]
  assert.deepEqual([pass.x, pass.kind, pass.travel, pass.layer, pass.vertical.z], [30, 'pass', 'air', 2, 50])
  assert.ok(edit.points.every(validVertical))
  const next = { ...route, points: edit.points }
  assert.equal(liftProfile(next, profile(next, terrain), 10, newWaypoint).inserted, 0)
})

test('raises pass targets in their original units without mutating the undo snapshot', () => {
  const route = routeWith(null, { z: -3, tolerance: 1 }, { aboveGround: 2, tolerance: 4 })
  route.points[1].kind = route.points[2].kind = 'pass'
  const before = structuredClone(route)
  const edit = liftProfile(route, profile(route, () => -5), 8, newWaypoint)
  assert.equal(edit.raised, 2)
  assert.deepEqual(edit.points.slice(1).map(p => p.vertical), [{ z: 3, tolerance: 1 }, { aboveGround: 8, tolerance: 4 }])
  assert.deepEqual(route, before)
})

test('missing terrain breaks planning while absolute flight samples remain available', () => {
  const route = routeWith({ z: 20, tolerance: 1 }, { z: 20, tolerance: 2 })
  const view = profile(route, ({ x }) => x === 10 ? undefined : 40)
  assert.equal(view.samples[2].flight, 20)
  assert.equal(clearanceAt(view.samples[2]), undefined)
  const plot = profilePlot(view)
  assert.equal(plot.minimum, -20)
  assert.equal(plot.ground.match(/M/g).length, 2)
  assert.equal(plot.missing, 'M250,95H750')
  assert.equal(plot.risk(10), 'M0,95H1000')
  assert.equal(liftProfile(route, view, 10, newWaypoint).inserted, 0)
  route.points[1].vertical = { aboveGround: 5, tolerance: 2 }
  assert.equal(profile(route).samples.at(-1).flight, undefined)
})

test('raised and inserted passes switch to relative clearance when absolute z would exceed the limit', () => {
  const route = routeWith({ z: 5000, tolerance: 1 }, { z: 4900, tolerance: 2 })
  route.points[1].kind = 'pass'
  const ground = ({ x }) => x === 10 ? 1500 : 1100
  const edit = liftProfile(route, profile(route, ground), 4000, newWaypoint)
  assert.equal(edit.raised, 1)
  assert.equal(edit.inserted, 1)
  assert.deepEqual(edit.points[1].vertical, { aboveGround: 4000, tolerance: route.defaults.tolerance })
  assert.deepEqual(edit.points[2].vertical, { aboveGround: 4000, tolerance: 2 })
  assert.ok(edit.points.every(validVertical))
  assert.equal(route.points[1].vertical.z, 4900)
})

test('long legs share the sample budget and retain all endpoints including vertical legs', () => {
  const route = routeWith(...Array(101).fill({ z: 10, tolerance: 2 }))
  route.points.forEach((p, i) => { p.x = Math.max(0, i - 1) * 1e6 })
  const view = profile(route, () => 0)
  assert.ok(view.samples.length <= 4097)
  assert.deepEqual(view.nodes.map(n => view.samples[n].x), route.points.map(p => p.x))
  assert.equal(view.samples.at(-1).distance, 99e6)
  const plot = profilePlot(view)
  assert.equal(plot.nearest(0), 0)
  assert.equal(plot.nearest(0, 0), 1)
  assert.equal(plot.nearest(0, 1), 0)
  assert.equal(plot.nearest(510), 51)
  assert.equal(plot.nearest(1000), 100)
})
