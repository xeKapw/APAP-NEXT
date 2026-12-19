import test from 'node:test'
import assert from 'node:assert/strict'
import { flightTime } from '../src/map/flightTime.ts'

test('900 reference survives entering local seconds for slow, fast and capped mounts', () => {
  for (const t of [-5, -0.42, -0.1, 0, 0.15, 0.38, 4.5])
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
