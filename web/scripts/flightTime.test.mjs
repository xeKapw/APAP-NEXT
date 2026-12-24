import test from 'node:test'
import assert from 'node:assert/strict'
import { distanceTime, duration, meters, flightTime, mixedDuration } from '../src/map/flightTime.ts'

test('farm meter actions round-trip through both signed curves and fixed 800 speeds', () => {
  for (const sign of [-1, 1]) for (const mode of ['stop', 'smooth']) {
    const amount = mode === 'stop' ? 8 : 1.06 * 8 / Math.SQRT2
    const seconds = mixedDuration(sign > 0 ? 'ascend' : 'descend', amount, mode)
    assert.ok(seconds > 0 && Math.abs(meters(sign * seconds, mode) - sign * amount) < 1e-6)
    assert.ok(Math.abs(sign * distanceTime(sign * amount, mode, 800) - 1) < 1e-9)
    assert.ok(Math.abs(meters(distanceTime(sign * amount, mode, 754), mode) * 754 / 900 - sign * amount) < 1e-9)
  }
  assert.ok(Math.abs(meters(-1, 'stop') + 9) < 1e-9)
})

test('900 reference survives entering local seconds for slow, fast and capped mounts', () => {
  for (const t of [-75, 45, -5, -0.42, -0.1, 0, 0.15, 0.38, 4.5])
    for (const mode of ['smooth', 'stop'])
      for (const speed of [350, 720, 900, 1035, 2200]) {
        const local = flightTime(t, mode, mode, speed)
        assert.ok(Math.abs(flightTime(local, mode, mode, speed, true) - t) < 1e-9)
      }
})

test('switching between moving and stationary flight preserves height and direction', () => {
  for (const t of [4.5, -3.4]) {
    const stop = flightTime(t, 'smooth', 'stop', 900)
    assert.equal(Math.sign(stop), Math.sign(t))
    assert.ok(Math.abs(stop) < Math.abs(t))
    assert.ok(Math.abs(flightTime(stop, 'stop', 'smooth', 900) - t) < 1e-9)
  }
})

test('meters retain direction when changing modes and share SW7 timing', () => {
  for (const mode of ['stop', 'smooth']) for (const m of [0, 8, -8, .02, -14.7]) {
    const other = mode === 'stop' ? 'smooth' : 'stop'
    const ref = duration(m, mode)
    const next = flightTime(ref, mode, other, 900)
    assert.ok(Math.abs(meters(next, other) - m) < 1e-9)
    assert.ok(Math.abs(meters(distanceTime(m, mode, 800), mode) * 800 / 900 - m) < 1e-9)
  }
  assert.ok(Math.abs(flightTime(-.05, 'stop', 'stop', 750) + .054) < 1e-9)
})
