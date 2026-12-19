import type { Job, Summary } from './model'

// The desktop host gives each local data directory its own persistent WebView2 profile.
const key = 'task.queue.v1'
export const maxJobs = 256
type QueueMemory = { jobs: Job[]; issue: string }

function parseJob(value: unknown): Job | undefined {
  if (!value || typeof value !== 'object') return
  const { plugin, routeId, rounds, resume, category, recipe, quantity, recipes, preferHighQuality, loop, intervalSec } = value as Record<string, unknown>
  if (typeof rounds !== 'number' || !Number.isInteger(rounds) || rounds < 1 || rounds > 999 ||
      typeof resume !== 'boolean') return
  if (plugin === 'patrol' && typeof routeId === 'string' && routeId.trim()) {
    // A workshop patrol can carry an empty reward category.
    return { plugin, routeId, rounds, resume, category: category === 'mail' ? 'mail' : 'daily' }
  }
  if (plugin === 'rewards' && !routeId && (category === 'daily' || category === 'mail')) {
    return { plugin, routeId: '', rounds, resume, category }
  }
  if (routeId || resume) return
  if (plugin === 'smelt' && !loop) {
    const { orders } = value as Job
    if (Array.isArray(orders) && orders.length === 12 && orders.every((o, i) => o && Number.isInteger(o.recipe) &&
        o.recipe >= -1 && o.recipe < (i < 8 ? 4 : 7) && Number.isInteger(o.quantity) && o.quantity >= 0 && o.quantity <= 500))
      return { plugin, routeId: '', rounds, resume, category: 'daily', orders }
  }
  if (plugin === 'harvest' && !loop) return { plugin, routeId: '', rounds, resume, category: 'daily' }
  if (plugin === 'hatch') {
    const { rescan, autoVisit } = value as Record<string, unknown>
    if (autoVisit !== undefined && (typeof autoVisit !== 'boolean' || (autoVisit && loop))) return
    if ((loop != null && typeof loop !== 'boolean') || (loop && rounds !== 1) ||
        (rescan != null && typeof rescan !== 'boolean')) return
    return { plugin, routeId: '', rounds, resume, category: 'daily', ...(loop ? { loop } : {}), ...(rescan ? { rescan } : {}), ...(autoVisit ? { autoVisit: true } : {}) }
  }
  if (plugin === 'mill' && typeof recipe === 'number' && Number.isInteger(recipe) && recipe >= 0 && recipe < 7 &&
    typeof quantity === 'number' && Number.isInteger(quantity) && quantity >= 0 && quantity <= 99) {
    const base: Job = { plugin, routeId: '', rounds, resume, category: 'daily', recipe, quantity }
    if (recipes == null && !loop && !preferHighQuality && !intervalSec) return base
    if (!Array.isArray(recipes) || !recipes.length || recipes.length > 7 || new Set(recipes).size !== recipes.length ||
        recipes.some(i => !Number.isInteger(i) || i < 0 || i > 6) || typeof preferHighQuality !== 'boolean' ||
        typeof loop !== 'boolean' || (loop && rounds !== 1) || typeof intervalSec !== 'number' ||
        !Number.isInteger(intervalSec) || intervalSec < 0 || intervalSec > 86400) return
    return { ...base, recipes, preferHighQuality, loop, intervalSec }
  }
}

export function readQueue(): QueueMemory {
  try { return parseQueue(localStorage.getItem(key)) }
  catch { return { jobs: [], issue: 'queue.readError' } }
}

export function parseQueue(raw: string | null): QueueMemory {
  if (raw == null) return { jobs: [], issue: '' }
  try {
    const rows: unknown = JSON.parse(raw)
    if (Array.isArray(rows)) {
      const jobs = rows.map(parseJob).filter((job): job is Job => !!job)
      return { jobs, issue: rows.length === jobs.length ? '' : 'queue.damaged' }
    }
  } catch { /* A failed read must not replace the saved plan with an empty list. */ }
  return { jobs: [], issue: 'queue.damaged' }
}

// Do not mutate the plan when a map pack is offline, a route goes missing or a run starts.
export function availableJobs(jobs: Job[], routes: Summary[]) {
  const available = new Set(routes.filter(route => !route.previewOnly).map(route => route.id))
  return jobs.filter(job => job.plugin !== 'patrol' || available.has(job.routeId))
}
