// node --experimental-strip-types --test scripts/route-order.test.mjs
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { sortedRoutes, restoreOrder, selectRoutes, reorderRoutes } from '../src/map/routeOrder.ts'

const ids = ['a1', 'b1', 'a2', 'b2', 'a3', 'a4', 'a5']
test('original patrol group precedes numbered Low20 lines unless reordered', () => {
  const lines = ['谷地 11 · 默认路线2', '001', '谷地 02 · 默认路线2'].map((name, i) =>
    ({ id: String(i), name, source: 'builtin' }))
  assert.deepEqual(sortedRoutes(lines).map(r => r.id), ['1', '2', '0'])
  assert.deepEqual(sortedRoutes(lines, ['0', '1']).map(r => r.id), ['0', '1', '2'])
})

const rows = ids.map((id, i) => ({
  id, name: i + ' · ' + (i < 3 ? 'A' : 'B'), mapId: id[0], previewOnly: id === 'a5', source: 'local',
}))

test('checking routes out of list order follows the list, preserving map priority', () => {
  const checked = ['b2', 'a3']
  const next = selectRoutes(rows, checked, ['b1', 'a1', 'a4', 'a2', 'a3', 'a5'], true)
  assert.deepEqual(next, ['b1', 'b2', 'a1', 'a2', 'a3', 'a4'])
  assert.deepEqual(selectRoutes(rows, next, ['b2', 'a3'], false), ['b1', 'a1', 'a2', 'a4'])
  assert.deepEqual(checked, ['b2', 'a3'])
})

test('a filtered move preserves hidden slots and updates actual execution order', () => {
  const checked = ['b2', 'a1', 'a2', 'a3']
  const result = reorderRoutes(rows, checked, 'a', ['a3', 'a4', 'a1'])
  assert.deepEqual(result.order, ['a3', 'b1', 'a2', 'b2', 'a4', 'a1', 'a5'])
  assert.deepEqual(result.checked, ['b2', 'a3', 'a2', 'a1'])
  const displayed = sortedRoutes(rows, result.order)
  assert.deepEqual(selectRoutes(displayed, result.checked, ['a4'], true), ['b2', 'a3', 'a2', 'a4', 'a1'])
  assert.deepEqual(restoreOrder(rows, result.order, result.checked), result.order)
  assert.deepEqual(reorderRoutes(displayed, result.checked, 'a', ids.filter(id => id.startsWith('a'))), { order: ids, checked })
})

test('legacy selection order survives migration, including interleaved maps and missing routes', () => {
  const checked = ['a4', 'b2', 'missing', 'a1', 'b1']
  const restored = restoreOrder(rows, ids, checked)
  assert.deepEqual(restored, ['a4', 'b2', 'a2', 'b1', 'a3', 'a1', 'a5'])
  assert.deepEqual(restoreOrder(rows, restored, checked), restored)
  const moved = reorderRoutes(sortedRoutes(rows, restored), checked, 'a', ['a1', 'a4'])
  assert.deepEqual(moved.checked, ['a1', 'b2', 'missing', 'a4', 'b1'])
  assert.deepEqual(moved.order, ['a1', 'b2', 'a2', 'b1', 'a3', 'a4', 'a5'])
})

test('new routes are appended to a saved custom list without replacing its order', () => {
  const custom = ['b2', 'a4', 'a3', 'a2', 'a1']
  const checked = ['a4', 'a1']
  assert.deepEqual(restoreOrder(rows, custom, checked), custom)
  assert.deepEqual(sortedRoutes(rows, custom).map(row => row.id), [...custom, 'b1', 'a5'])
  assert.deepEqual(restoreOrder(rows, [], []), [])
})
