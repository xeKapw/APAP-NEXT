import test from 'node:test'
import assert from 'node:assert/strict'
import { extendTrack, segments } from '../src/map/track.ts'

test('isolated scan samples retain a footprint without joining distant visits', () => {
  const a = { x: 5, y: 2 }, b = { x: 11, y: 2 }, c = { x: 300, y: 84 }
  assert.deepEqual(segments([]), [])
  assert.deepEqual(segments([a, b, c]), [[a, a, b], [c, c]])
})

test('rolling tail keeps pulse locations and does not duplicate overlapping updates', () => {
  const a = { x: 5, y: 2 }, b = { x: 11, y: 2, pulse: true }, c = { x: 12, y: 2 }
  const old = [a, b]
  assert.equal(extendTrack(old, 2, [a, b], 2), old)
  assert.deepEqual(extendTrack(old, 2, [b, c], 3), [a, b, c])
  assert.deepEqual(extendTrack(old, 2, [c], 1), [c])
})
test('long track compaction keeps a solitary visit and all refresh positions', () => {
  const points = Array.from({ length: 4096 }, (_,i) => ({x:i, y:0, pulse:i === 2}))
  points[12].y = 300
  const joined = extendTrack(points,4096,[{x:4096,y:0}],4097)
  assert.ok(joined.length < points.length)
  assert.ok(joined.includes(points[2]))
  assert.equal(segments(joined).length,3)
})
