// node --experimental-strip-types --test web/scripts/queue-memory.test.mjs
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { availableJobs, maxJobs, parseQueue } from '../src/queueMemory.ts'

const a = { plugin: 'patrol', routeId: 'first', rounds: 4, resume: true, category: 'daily' }
const b = { plugin: 'patrol', routeId: 'second', rounds: 999, resume: false, category: 'mail' }
const mail = { plugin: 'rewards', routeId: '', rounds: 1, resume: false, category: 'mail' }
const daily = { ...mail, category: 'daily' }
const first = { id: 'first', mapId: 'map-a', previewOnly: false }
const second = { id: 'second', mapId: 'map-b', previewOnly: false }

test('home jobs keep maximum batches and remain available without maps', () => {
  const mill = { ...daily, plugin: 'mill', recipe: 6, quantity: 0, rounds: 3 }
  const hatch = { ...daily, plugin: 'hatch' }
  const rows = [mill, a, hatch, { ...mill, quantity: -1 }, { ...mill, recipe: 7 }, { ...mill, quantity: 2.5 }]
  const restored = parseQueue(JSON.stringify(rows))
  assert.equal(restored.issue, 'queue.damaged')
  assert.deepEqual(availableJobs(restored.jobs, []), [mill, hatch])
})

test('hatch visits survive reload and reject conflicting rounds', () => {
  const job = { ...daily, plugin: 'hatch', loop: true, rescan: true }
  assert.deepEqual(parseQueue(JSON.stringify([job, { ...job, rounds: 2 }, { ...job, loop: 'yes' }])),
    { jobs: [job], issue: 'queue.damaged' })
})

test('mill rotation survives reload and rejects invalid selections or timers independently', () => {
  const mill = { ...daily, plugin: 'mill', recipe: 1, recipes: [1, 3, 5], quantity: 0, preferHighQuality: true, loop: true, intervalSec: 0 }
  const timed = { ...mill, intervalSec: 120 }
  const invalid = [{ recipes: [] }, { recipes: [1, 1] }, { recipes: [7] }, { intervalSec: 0.5 }, { intervalSec: -1 },
    { preferHighQuality: 'false' }, { rounds: 2 }].map(change => ({ ...mill, ...change }))
  assert.deepEqual(parseQueue(JSON.stringify([mill, ...invalid, timed])), { jobs: [mill, timed], issue: 'queue.damaged' })
})

test('empty and malformed plans have different outcomes', () => {
  for (const raw of [null, '[]']) assert.deepEqual(parseQueue(raw), { jobs: [], issue: '' })
  for (const raw of ['{', 'null', '{}']) assert.deepEqual(parseQueue(raw), { jobs: [], issue: 'queue.damaged' })
})

test('ground farm queues preserve combat, boundaries and shared settings without leaking to patrol', () => {
  const job = { ...a, plugin: 'farm', resume: false, fightSeconds: 120, smart: false, axis: ['E', 'wait:0.5', 'attack'],
    delay: 220, cooldown: 0, dwell: 22, soft: 8, collect: false, deathRetryCount: 1,
    farmSettings: { smart: true, delay: 140, rotation: { smart_mash_chars: [1] }, scan: false, shinyAxis: true } }
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, ...a }, { ...job, hard: 3 }])), { jobs: [a, job], issue: '' })
  const invalid = [{ soft: 501 }, { fightSeconds: 601 }, { axis: ['invalid'] }, { delay: 140 }, { resume: true }]
  assert.deepEqual(parseQueue(JSON.stringify([job, ...invalid.map(change => ({ ...job, ...change }))])),
    { jobs: [job], issue: 'queue.damaged' })
})

test('preserves cross-map order, repeats, rounds, resume and reward type', () => {
  const plan = [b, mail, a, daily, a]
  const restored = parseQueue(JSON.stringify(plan))
  assert.deepEqual(restored, { jobs: plan, issue: '' })
  const launch = availableJobs(restored.jobs, [first, second])
  assert.deepEqual(launch, plan)
  launch.shift()
  assert.deepEqual(restored.jobs, plan)
})

test('missing and preview-only routes are retained until the route is available', () => {
  const restored = [a, mail, b, a]
  assert.deepEqual(availableJobs(restored, [second]), [mail, b])
  assert.deepEqual(availableJobs(restored, [{ ...second, previewOnly: true }]), [mail])
  assert.deepEqual(availableJobs(restored, [first, second]), [a, mail, b, a])
})

test('invalid rows do not erase valid tasks', () => {
  const raw = JSON.stringify([a, null, {}, { ...a, rounds: 0 }, { ...b, rounds: 1000 },
    { ...b, rounds: 1.2 }, { ...a, resume: 'yes' }, { ...a, plugin: 'unknown' },
    { ...a, routeId: '' }, { ...mail, category: 'unknown' }, mail])
  assert.deepEqual(parseQueue(raw), { jobs: [a, mail], issue: 'queue.damaged' })
})

test('empty reward categories normalize without truncating oversized plans', () => {
  const raw = JSON.stringify(Array(maxJobs + 1).fill({ ...a, category: '' }))
  assert.deepEqual(parseQueue(raw).jobs, Array(maxJobs + 1).fill(a))
})

test('daily-chests preserves selected segment routeId and map category across queue reload', () => {
  const seg = { plugin: 'daily-chests', routeId: 'sprout-valley-seg-02', rounds: 1, resume: true, category: 'sprout-valley' }
  const full = { plugin: 'daily-chests', routeId: '', rounds: 1, resume: false, category: 'felis' }
  const bad = { ...seg, loop: true }
  assert.deepEqual(parseQueue(JSON.stringify([seg, full, bad])), { jobs: [seg, full], issue: 'queue.damaged' })
})
