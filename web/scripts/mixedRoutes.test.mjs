import test from 'node:test'
import assert from 'node:assert/strict'
import { changeTravel, changeCombat, editWaypoint, hasCircuit, newWaypoint, routesFor, searchHint, searchLabel, searchStep, sweepPath, farmStops } from '../src/routes.ts'

test('switching a generated flight to ground cleans both ends in one immutable edit', () => {
  const station = { combat: 'normal', sweep: [{ x: 5, y: 1 }] }
  const start = { travel: 'ground', teleport: { x: 1, y: 2 }, actions: [{ kind: 'takeoff' }, { kind: 'ascend', mode: 'smooth' }] }
  const end = { travel: 'air', actions: [{ kind: 'descend', mode: 'stop' }, { kind: 'land' }], height: 13, station }
  const route = { farmVersion: 1, points: [start, end] }
  const result = changeTravel(route, 1, 'ground')
  assert.equal(result.points[0].actions, undefined)
  assert.equal(result.points[0].teleport, start.teleport)
  assert.equal(result.points[1].actions, undefined)
  assert.equal(result.points[1].station, station)
  assert.equal(result.points[1].height, 13)
  assert.equal(route.points[1].travel, 'air')
  assert.equal(start.actions.length, 2)
})

test('adjacent flight arrivals and departures survive a ground segment between stations', () => {
  const down = { kind: 'descend', mode: 'stop' }, up = { kind: 'ascend', mode: 'smooth' }
  const point = { station: {}, travel: 'air', actions: [down, up] }
  const route = { farmVersion: 1, points: [{ travel: 'ground' }, point, point, point] }
  const next = changeTravel(route, 2, 'ground')
  assert.deepEqual(next.points[1].actions, [down])
  assert.deepEqual(next.points[2].actions, [up])
  assert.equal(next.points[3], point)
  const flight = changeTravel({ ...next, points: [point, { travel: 'ground', directGround: true }] }, 1, 'air')
  assert.equal(flight.points[1].directGround, undefined)
})

test('switching a middle leg preserves the next moving descent and explicit adjacent landings', () => {
  const down = { kind: 'descend', mode: 'stop' }, moving = { kind: 'descend', mode: 'smooth' }
  const land = { kind: 'land' }, takeoff = { kind: 'takeoff' }
  const first = { travel: 'air', actions: [down, land, takeoff, moving] }
  const second = { travel: 'air', kind: 'pass', actions: [moving] }
  const route = { farmVersion: 1, points: [{ travel: 'ground' }, first, second, { travel: 'air' }] }
  const next = changeTravel(route, 2, 'ground')
  assert.deepEqual(next.points[1].actions, [down, land])
  assert.deepEqual(next.points[2].actions, [moving])
  assert.deepEqual(changeTravel(route, 1, 'ground').points[1].actions, [takeoff, moving])
  assert.equal(changeTravel(route, 3, 'ground').points[2].actions, undefined)
})

test('only the split direct segment passes its mode to an inserted waypoint', () => {
  const end = { travel: 'ground', directGround: true, station: {} }
  const route = { purpose: 'farm_mixed', points: [{ travel: 'ground' }, end, { travel: 'ground' }] }
  const mid = newWaypoint(route, { x: 2, y: 3 }, 1, 0)
  assert.equal(mid.directGround, true)
  assert.equal(mid.station, undefined)
  assert.equal(end.directGround, true)
  assert.equal(newWaypoint(route, { x: 3, y: 4 }, 2, 0).directGround, undefined)
  assert.equal(newWaypoint(route, { x: 3, y: 4 }, 3, 0).directGround, undefined)
})

test('selecting S defaults to rotation and leaves all station data available for an explicit sweep', () => {
  const path = [{ x: 4, y: 3 }, { x: 5, y: 2 }]
  const initial = { seconds: 35, soft: 20, inner: path, sweep: path, laps: 2, closedSweep: true,
    search: 'sweep', combat: 'normal', bossCampKills: 3, bossDailyLimit: 6, bossRespawnS: 55 }
  const s = changeCombat(initial, 's')
  assert.equal(searchStep(s), 'rotate')
  assert.deepEqual(sweepPath({ station: s }), [])
  assert.deepEqual(changeCombat(s, 'normal'), initial)
  const custom = { ...s, search: 'sweep' }
  assert.equal(changeCombat(custom, 's'), custom)
  assert.equal(searchStep(custom), 'sweep')
  assert.equal(sweepPath({ station: custom }).length, 5)
  assert.equal(initial.combat, 'normal')
})

test('legacy S drafts without a usable path rotate unless zero laps explicitly disable the turn', () => {
  for (const sweep of [undefined, [], [{ x: 1, y: 2 }, { x: 1, y: 2 }]]) {
    const station = { combat: 's', search: 'sweep', sweep }
    assert.equal(searchStep(station), 'rotate')
    assert.deepEqual(sweepPath({ station }), [])
    assert.equal(searchStep({ ...station, laps: 0 }), 'hold')
    assert.equal(searchStep({ ...station, laps: 0, search: 'rotate' }), 'rotate')
    assert.equal(searchStep({ ...station, combat: 'normal' }), 'sweep')
  }
})

test('station captions and drawn circuits describe effective search, including degenerate closed paths', () => {
  const a = { x: 10, y: 5 }, b = { x: 10, y: 6 }
  const normal = { search: 'sweep', combat: 'normal', closedSweep: true, sweep: [a, a] }
  assert.equal(hasCircuit(normal), false)
  assert.deepEqual(sweepPath({ station: normal }), [])
  assert.equal(searchLabel(normal), 'mixed.hold')
  assert.equal(searchLabel({ ...normal, combat: 's' }), 'mixed.rotate')
  assert.equal(searchLabel({ ...normal, combat: 's', laps: 0 }), 'mixed.hold')
  assert.equal(searchLabel({ ...normal, sweep: [a, b] }), 'mixed.sweep')
  assert.equal(searchLabel({ ...normal, sweep: [a, b], combat: 's' }), 'mixed.vertexSearch')
  assert.equal(hasCircuit({ ...normal, closedSweep: false }), true)
})

test('search help distinguishes a missing path, explicit zero laps and each combat style', () => {
  const normal = { search: 'sweep', combat: 'normal', closedSweep: true }
  const s = { ...normal, combat: 's' }
  const sweep = [{ x: 0, y: 1 }, { x: 1, y: 2 }]
  assert.equal(searchHint(normal), 'mixed.noPathNormal')
  assert.equal(searchHint(s), 'mixed.noPathS')
  assert.equal(searchHint({ ...normal, sweep }), 'mixed.ringNormal')
  assert.equal(searchHint({ ...s, sweep }), 'mixed.sweepS')
  assert.equal(searchHint({ ...s, sweep, laps: 0 }), 'mixed.holdS')
  assert.equal(searchHint({ ...normal, sweep, laps: 0 }), 'mixed.holdNormal')
  assert.equal(searchHint({ ...s, search: 'rotate' }), 'mixed.lockFirst')
  assert.equal(searchHint({ ...normal, search: 'rotate', mode: 'boss' }), 'mixed.probeBoss')
})

test('draft stays in the editor and never enters patrol, farm or S selections', () => {
  const line = { id: 'single', purpose: 'farm_mixed', previewOnly: true, mapId: 'felis' }
  for (const key of ['farm', 'patrol', 'farm_shiny']) assert.deepEqual(routesFor([line], key), [])
  assert.deepEqual(routesFor([line], 'farm_mixed', 'felis'), [line])
})

test('inserting into a flight preserves the two halves and never copies a station', () => {
  const route = { purpose: 'farm_mixed', points: [{ travel: 'ground' }, { travel: 'air', station: {} }] }
  const mid = newWaypoint(route, { x: 5, y: 7 }, 1, 0)
  assert.equal(mid.travel, 'air')
  assert.equal(mid.station, undefined)
  assert.ok(mid.pointId)
  assert.notEqual(newWaypoint(route, { x: 5, y: 7 }, 1, 0).pointId, mid.pointId)
  assert.equal(newWaypoint(route, { x: 1, y: 1 }, 2, 0).travel, 'ground')
})

test('mixed lines are offered by the batch without leaking into patrol or old farm', () => {
  const runnable = { id: 'mix', purpose: 'farm_mixed', previewOnly: false, mapId: 'felis' }
  const pending = { ...runnable, id: 'later', previewOnly: true, previewReason: 'route.mixedHeight' }
  const lines = [runnable, pending]
  assert.deepEqual(routesFor(lines, 'farm_shiny', 'felis'), lines)
  assert.deepEqual(routesFor(lines, 'farm_shiny', 'sprout-valley'), [])
  for (const key of ['farm', 'patrol']) assert.deepEqual(routesFor(lines, key), [])
})

test('converted spatial S lines keep editable targets when inserting or appending flight points', () => {
  const route = { purpose: 'farm_mixed', defaults: { aboveGround: 18, tolerance: 2 },
    points: [{ travel: 'ground' }, { travel: 'air', vertical: { z: 311, tolerance: 3 }, station: { combat: 's' } }] }
  for (const i of [1, 2]) {
    const added = newWaypoint(route, { x: 24, y: 7 }, i, 0)
    assert.equal(added.travel, 'air')
    assert.deepEqual(added.vertical, { aboveGround: 18, tolerance: 2 })
    assert.equal(added.station, undefined)
  }
  assert.equal(route.points[1].vertical.z, 311)
})

test('mixed routes count stations, including the start, and exclude takeoff and walk-out stops', () => {
  const a = { kind: 'stop', station: { combat: 'normal' } }
  const b = { kind: 'stop', station: { combat: 's' } }
  const launch = { kind: 'stop', actions: [{ kind: 'takeoff' }] }
  assert.deepEqual(farmStops({ purpose: 'farm_mixed', points: [a, launch, b, { kind: 'stop' }] }), [a, b])
  assert.deepEqual(farmStops({ purpose: 'farm_shiny', points: [launch, { kind: 'pass' }, { kind: 'land' }, b] }), [b])
})

test('moving a camp translates its local geometry and preserves undo, disabled rings and independent combat', () => {
  const path = [{ x: 4, y: 3 }, { x: 5, y: 2 }, { x: 1, y: 1 }]
  const a = { x: 2, y: 2, pointId: 'a', travel: 'air', station: {
    inner: path, sweep: path, closedSweep: true, search: 'sweep', combat: 's', laps: 1,
  } }
  const b = editWaypoint(a, { x: 12, y: 7 })
  for (const key of ['inner', 'sweep']) {
    assert.deepEqual(b.station[key][0], { x: 14, y: 8 })
    assert.deepEqual(a.station[key][0], { x: 4, y: 3 })
  }
  assert.deepEqual(sweepPath(a), [a, ...path, path[0], a])
  for (const disabled of [{ search: 'rotate' }, { laps: 0 }]) {
    const c = editWaypoint(b, { station: { ...b.station, ...disabled } })
    assert.equal(c.station.combat, 's')
    assert.equal(c.station.sweep, b.station.sweep)
    assert.deepEqual(sweepPath(c), [])
  }
})
