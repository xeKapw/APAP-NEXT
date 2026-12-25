import type { Snapshot } from './model'
import { readQueue } from './queueMemory'
import { t } from './text'
import { fromJob, upgradeMinigameRows, valid, type Library, type RecordLine } from './workflowPlan'

const key = 'workflow.v1'
const historyKey = key + '.history'
function loadPlans(): Library | undefined {
  const raw = localStorage.getItem(key)
  if (!raw) return
  const parsed = JSON.parse(raw) as Library
  // V5 移除了“宝箱开锁”；旧方案先升级再校验，避免整库被判损坏。
  const data: Library = { ...parsed,
    plans: parsed.plans.map(plan => ({ ...plan, rows: upgradeMinigameRows(plan.rows) })) }
  if (!valid(data)) throw new Error('queue.damaged')
  return data
}
export function savePlans(data: Library) {
  localStorage.setItem(key, JSON.stringify({ ...data, importedQueue: true }))
}
export function initialPlans() {
  const plan = { id: crypto.randomUUID(), name: t('wf.mine'), rows: [] }
  const fallback: Library = { plans: [plan], selected: plan.id }
  let stored: (Library & { importedQueue?: boolean }) | undefined
  try { stored = loadPlans() }
  catch { return { data: fallback, issue: 'queue.readError' } }
  if (stored?.importedQueue) return { data: stored, issue: '' }
  const { jobs, issue } = readQueue()
  if (!jobs.length) return { data: stored ?? fallback, issue }
  const imported = { id: crypto.randomUUID(), name: t('wf.imported'), rows: jobs.map(fromJob) }
  const data = { plans: [...(stored?.plans ?? []), imported], selected: stored?.selected ?? imported.id }
  return { data, issue: issue || (jobs.some(j => j.loop) ? 'wf.singleOnly' : '') }
}
export function history(): RecordLine[] {
  try {
    const items = JSON.parse(localStorage.getItem(historyKey) || '[]')
    if (Array.isArray(items)) return items.filter(i => i && typeof i.name === 'string' && typeof i.started === 'string')
  } catch { /* Keep the current session usable if the previous history was unreadable. */ }
  return []
}
let recorded = ''
let retired = ''
export let historyError = false
export function recordEnd(snapshot: Snapshot) {
  const { workflow, state, status, stoppedFlow } = snapshot
  if (stoppedFlow && retired !== stoppedFlow.id) {
    retired = stoppedFlow.id
    saveEnd(stoppedFlow, 'stopped', 'task.stopped')
  }
  if (!workflow || state === 'running' || state === 'paused') return
  const revision = workflow.id + ':' + (workflow.report?.recent?.[0]?.attemptId ?? 0)
  if (revision === recorded) return
  recorded = revision
  saveEnd(workflow, state, status)
}
function saveEnd(workflow: NonNullable<Snapshot['workflow']>, state: Snapshot['state'], status: string) {
  const items = history().filter(item => item.id !== workflow.id)
  try {
    localStorage.setItem(historyKey, JSON.stringify([{ ...workflow, report: workflow.report && { ...workflow.report, recent: undefined }, state, status }, ...items.slice(0, 99)]))
    historyError = false
  } catch { historyError = true }
}
