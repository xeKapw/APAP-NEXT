import { test } from 'node:test'
import assert from 'node:assert/strict'
import { applyZones, circuitFill, editableZones, emptyHistory, incomplete, regionFor, restoreZone, updateZone, vertices } from '../src/map/zoneSketch.ts'

const center = { x: 3, y: 3 }
const a = { x: 0, y: 0 }, b = { x: 12, y: 0 }, c = { x: 0, y: 12 }
const ring = [a, b, c]
const station = { closedSweep: true, sweep: ring, inner: ring, outer: ring, soft: 20, hard: 30, laps: 2 }
const point = { ...center, station }
const route = { farmVersion: 1, points: [point, point] }
const change = (index, zone, points) => ({ index, zone, points })

test('all eligible vertices stay editable with a transit point selected', () => {
  const line = { ...route, points: [{ layer: 0 }, { ...point, layer: 0 }, { ...point, layer: 1 },
    { layer: 1, station: { ...station, search: 'rotate' } }] }
  assert.equal(regionFor(line, 'sweep', 0), undefined)
  assert.equal(regionFor(line, 'sweep', 3), undefined)
  assert.deepEqual(editableZones(line, 'sweep', []).map(r => r.index), [1, 2])
  assert.deepEqual(editableZones(line, 'inner', [], 1).map(r => r.index), [2, 3])
  const edits = [change(2, 'sweep', [b, c]), change(1, 'inner', [])]
  assert.deepEqual(editableZones(line, 'sweep', edits)[1], edits[0])
  assert.deepEqual(editableZones(line, 'inner', edits).map(r => r.index), [2, 3])
  assert.equal(applyZones(line, edits).points[1].station.sweep, ring)
})

test('one route boundary survives station changes and undo without replacing local or exclusion polygons', () => {
  const line = { ...route, fences: [ring] }
  const edge = change(-1, 'boundary', [a, b, c])
  assert.deepEqual(regionFor(line, 'boundary', 1), regionFor(line, 'boundary', 0))
  const first = updateZone(line, emptyHistory, edge)
  const next = updateZone(line, first, change(1, 'inner', [a, c, b]))
  assert.deepEqual(editableZones(line, 'boundary', next.edits, 1), [edge])
  const result = applyZones(line, next.edits)
  assert.equal(result.boundary, edge.points)
  assert.equal(result.points[1].station.outer, ring)
  assert.equal(result.fences, line.fences)
  assert.equal(applyZones(result, [change(-1, 'boundary', [])]).boundary, undefined)
  assert.deepEqual(restoreZone(next, 'past').history.edits, [edge])
  assert.equal(restoreZone(first, 'past').index, -1)
  assert.equal(regionFor({ points: [{ station: {} }] }, 'outer', 0), undefined)
})

test('editing uses the planned polygon without turning detours or connectors into search points', () => {
  const bend = { x: 3, y: 1 }
  const sections = [[center, a], [a, bend, b], [b, c], [c, a], [a, center]].map(path => ({ path }))
  assert.deepEqual(circuitFill(point, sections), [a, bend, b, c])
  assert.deepEqual(circuitFill(point, sections.slice(1)), [])
  assert.deepEqual(circuitFill(point, sections.map((leg, i) => ({ ...leg, gap: i === 2 }))), [])
  assert.deepEqual(circuitFill({ station: { ...station, closedSweep: false } }, sections), [])
  assert.equal(vertices(route, { index: 1, zone: 'sweep' }), ring)
  const same = updateZone(route, emptyHistory, change(1, 'sweep', ring.slice()))
  assert.equal(applyZones(route, same.edits), route)
})

test('partially drawn zones keep their owner across tool changes, undo and redo', () => {
  const first = change(0, 'inner', [a, b])
  const second = change(1, 'sweep', [])
  const drawing = updateZone(route, updateZone(route, emptyHistory, first), second)
  assert.equal(drawing.edits.find(incomplete), first)
  assert.equal(vertices(route, first, drawing.edits), first.points)
  assert.deepEqual(vertices(route, second, drawing.edits), [])
  const undo = restoreZone(drawing, 'past')
  assert.equal(undo.index, 1)
  assert.equal(undo.zone, 'sweep')
  assert.deepEqual(undo.history.edits, [first])
  const redo = restoreZone(undo.history, 'future')
  assert.deepEqual(redo.history.edits, drawing.edits)
  const complete = updateZone(route, redo.history, change(0, 'inner', [b, c, a]))
  assert.equal(complete.edits.some(incomplete), false)
  const result = applyZones(route, complete.edits)
  assert.deepEqual(result.points[0].station.inner, [b, c, a])
  assert.equal(result.points[0].station.sweep, ring)
  assert.equal(result.points[1].station.sweep, undefined)
  assert.equal(result.points[1].station.inner, ring)
  assert.equal(route.points[1].station.sweep, ring)
})

test('deleting the last vertex clears only that polygon and preserves numeric ranges', () => {
  for (const key of ['inner', 'outer', 'sweep']) {
    const remove = change(1, key, [])
    assert.equal(incomplete(remove), false)
    const result = applyZones(route, [remove])
    const expected = { ...station }
    delete expected[key]
    assert.deepEqual(result.points[1].station, expected)
    assert.equal(result.points[0], point)
  }
})

test('legacy loops retain a single closing point and mixed loops never duplicate it', () => {
  const legacy = { points: [{ station: { sweep: [...ring, a] } }] }
  const region = { index: 0, zone: 'sweep' }
  assert.deepEqual(vertices(legacy, region), ring)
  const edit = change(0, 'sweep', [c, b, a])
  assert.deepEqual(applyZones(legacy, [edit]).points[0].station.sweep, [c, b, a, c])
  const updated = applyZones(route, [edit]).points[0].station
  assert.deepEqual(updated.sweep, [c, b, a])
  assert.equal(updated.laps, 2)
  assert.equal(updated.closedSweep, true)
})
