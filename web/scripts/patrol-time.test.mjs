import assert from 'node:assert/strict'
import { test } from 'node:test'
import { patrolTotal, scanStart } from '../src/map/patrolTime.ts'

test('discovery pins survive midnight and expire exactly at Beijing 04:00', () => {
  const reset = Date.parse('2026-12-24T04:00:00+08:00')
  const pins = ['2026-12-23T23:55:00+08:00', '2026-12-23T19:59:59.999Z', '2026-12-24T05:00:00+09:00'].map(Date.parse)
  assert.equal(scanStart(reset - 1), scanStart(pins[0]))
  assert.deepEqual(pins.filter(t => t >= scanStart(reset)), [reset])
})

const selected = [{ id: 'valley' }, { id: 'city' }]
const estimates = { valley: { durationMs: 10000, samples: 2 }, city: { durationMs: 20000, samples: 0 } }

test('includes every map and round, and distinguishes approximate totals', () => {
  assert.deepEqual(patrolTotal(selected, 3, estimates), { durationMs: 90000, rough: 1 })
  assert.deepEqual(patrolTotal(selected.slice(0, 1), 2, estimates), { durationMs: 20000, rough: 0 })
  assert.deepEqual(patrolTotal([], 1, estimates), { durationMs: 0, rough: 0 })
})

test('never presents a partial total as the full duration', () => {
  assert.equal(patrolTotal(selected, 2, { valley: estimates.valley }), undefined)
  assert.equal(patrolTotal(selected, 1, { ...estimates, city: { durationMs: 0, samples: 0 } }), undefined)
  for (const rounds of [0, 1.5, 1000]) assert.equal(patrolTotal(selected, rounds, estimates), undefined)
  assert.equal(patrolTotal(Array(257).fill(selected[0]), 1, estimates), undefined)
})
