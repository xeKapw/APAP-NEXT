import assert from 'node:assert/strict'
import test from 'node:test'
import { followView } from '../src/map/followView.ts'

const sample = (timestamp, x, mode = 'foot') => ({ x, y: 0, timestamp, mode })

test('Walking stays close and brief changes in mount visibility do not change scale', () => {
  const walk = followView(undefined, sample(0, 0))
  const flicker = followView(walk, sample(200, 1, 'mount'))
  assert.equal(flicker.span, walk.span)
  const back = followView(flicker, sample(400, 2))
  const mount = followView(back, sample(500, 3, 'mount'))
  assert.equal(followView(mount, sample(900, 8, 'mount')).span, walk.span)
  const riding = followView(mount, sample(1200, 13, 'mount'))
  assert.ok(riding.span > walk.span)
  assert.ok(followView(undefined, sample(0, 0, 'air')).span > riding.span)
})

test('Sustained speed widens the view while jumps and repeated samples do not', () => {
  const first = followView(undefined, sample(0, 0, 'mount'))
  const jump = followView(first, sample(1000, 950, 'mount'))
  assert.equal(jump.span, first.span)
  let view = jump
  for (let i = 1; i <= 6; i++) view = followView(view, sample(1000 + 1000 * i, 950 + 26 * i, 'mount'))
  assert.ok(view.span > first.span)
  assert.equal(followView(view, sample(7000, 1106, 'mount')).span, view.span)
  assert.equal(followView(view, sample(13000, 1300, 'mount')).span, view.span)
})
