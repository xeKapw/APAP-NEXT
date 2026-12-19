import type { Attempt, Batch } from './model'

export function summarize(batch: Batch) {
  const byJob = new Map<number, Attempt[]>()
  for (const attempt of batch.attempts) {
    const list = byJob.get(attempt.index) ?? []
    list.push(attempt)
    byJob.set(attempt.index, list)
  }
  const entries = batch.jobs.map(job => {
    const attempts = byJob.get(job.index) ?? []
    const last = attempts.at(-1)
    let status = last?.run.status ?? 'history.unstarted'
    if (status === 'task.done' && last && last.round < job.rounds)
      status = !batch.closed ? 'task.running' : batch.closed === 2 ? 'task.interrupted' : 'task.stopped'
    if (status === 'task.done' && attempts.some(a => a.run.status === 'task.partial')) status = 'task.partial'
    const failed = status === 'task.failed' || status === 'task.unavailable'
    return { job, attempts, last, status, failed, bad: failed || status === 'task.partial' }
  })
  const done = entries.filter(e => e.status === 'task.done').length
  const failed = entries.filter(e => e.failed).length
  const partial = entries.filter(e => e.status === 'task.partial').length
  const status = !batch.closed ? 'task.running' : batch.closed === 2 ? 'task.interrupted'
    : entries.length === 1 ? entries[0].status : done === entries.length ? 'task.done'
    : failed === entries.length ? 'task.failed' : entries.some(e => e.status === 'task.stopped') ? 'task.stopped'
    : failed || partial ? 'task.partial' : 'task.stopped'
  return { entries, status, done, failed, partial }
}
