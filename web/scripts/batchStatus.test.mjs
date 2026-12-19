import test from 'node:test'
import assert from 'node:assert/strict'
import { summarize } from '../src/batchStatus.ts'

const jobs = [{ index: 0, rounds: 2 }, { index: 1, rounds: 1 }, { index: 2, rounds: 1 }]
const attempt = (index, round, status, retry = 0) => ({ index, round, retry, run: { status } })

test('a recovered attempt remains inspectable but only the final outcome counts', () => {
  const result = summarize({ jobs, closed: 1, attempts: [
    attempt(0, 1, 'task.failed'), attempt(0, 1, 'task.done', 1), attempt(0, 2, 'task.done'),
    attempt(1, 1, 'task.unavailable'),
  ] })
  assert.equal(result.done, 1)
  assert.equal(result.failed, 1)
  assert.equal(result.entries[0].attempts.length, 3)
  assert.equal(result.entries[2].status, 'history.unstarted')
  assert.equal(result.status, 'task.partial')
})

test('stopping between rounds and interrupted queues cannot be reported as successful', () => {
  const batch = { jobs, closed: 1, attempts: [attempt(0, 1, 'task.done')] }
  assert.equal(summarize(batch).status, 'task.stopped')
  assert.equal(summarize({ ...batch, closed: 2 }).status, 'task.interrupted')
  assert.equal(summarize({ ...batch, closed: 0 }).status, 'task.running')
})
