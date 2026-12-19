import type { Job, Snapshot, Summary } from './model'

export const kinds = ['farm', 'patrol', 'loop', 'condition', 'wait', 'daily', 'mail', 'harvest', 'smelt', 'mill', 'hatch', 'shutdown'] as const
export type Kind = typeof kinds[number]
export type Rule = { source: string; field: string; op: string; value: string; otherwise?: boolean; or?: boolean }
export type ModuleLog = { summary: string; warnings: string[]; plugin: string; category: string; stepId: string; status: string; durationMs: number
  routeId: string; round: number; repeat: number; jobRound: number; retry: number; startedAt: string; outputs: Record<string, unknown> }
export type Report = { succeeded: number; failed: number; retries: number; excluded: number; cancelled: number
  recent?: ModuleLog[] }
export const utilityKinds = ['harvest', 'smelt', 'mill', 'hatch', 'daily', 'mail'] as const satisfies readonly Kind[]
export type Row = {
  orders?: Job['orders']
  bindings?: Record<string, Rule>; rules?: Rule[]; alternate?: Row[]
  binding?: Rule; target?: string; when?: Rule
  smart?: boolean; soft?: number; hard?: number; collect?: boolean; farmRoutes?: string[]; axis?: string[]; delay?: number; cooldown?: number; dwell?: number
  deathRetryCount?: number
  id: string; kind: Kind; enabled: boolean; repeats: number; gap: number; skip: boolean
  seconds: number; map?: string; route: string; rounds: number; confirm: boolean; resume: boolean; body: Row[]
  recipes: number[]; high: boolean; quantity: number; rescan: boolean; autoVisit?: boolean
}
export type Plan = { id: string; name: string; rows: Row[] }
export type Library = { plans: Plan[]; selected: string }
type Branch = { id: string; else: boolean; rules: Rule[] }
type Step = Pick<Row, 'bindings' | 'rules' | 'binding' | 'when' | 'target' | 'id' | 'repeats' | 'gap' | 'skip' | 'seconds' | 'confirm'> & { count: number; path?: Branch[] }
export type Schedule = { plan: string; name: string; clock: string; shutdown: number; groups: { rounds: number; gap: number; steps: Step[] }[] }
export type FlowProgress = {
  id: string; plan: string; name: string; started: string; step: string; round: number; repeat: number
  finished?: string; report?: Report; done: number; total: number; skipped: number; left: number; phase: string
}
export type RecordLine = Pick<Snapshot, 'state' | 'status'> & FlowProgress
export function row(kind: Kind): Row {
  return { id: crypto.randomUUID(), kind, ...(kind === 'farm' ? {smart:true, collect:false} : {}), enabled: kind !== 'shutdown', repeats: kind === 'loop' ? 2 : 1,
    gap: 0, skip: false, seconds: kind === 'shutdown' ? 30 : kind === 'farm' ? 90 : 10, route: '', rounds: kind === 'farm' || utilityKinds.some(k => k === kind) ? 1 : 0, confirm: false,
    ...(kind === 'smelt' && { orders: Array.from({length: 12}, () => ({ recipe: -1, quantity: 0 })) }),
    resume: false, body: [], recipes: [1, 2, 3, 4, 5, 6], high: false, quantity: 0, rescan: false }
}
export function copy(r: Row): Row {
  return copyRows([r])[0]
}
export function flatten(rows: Row[], enabledOnly = false): Row[] {
  return rows.flatMap(r => enabledOnly && !r.enabled ? [] :
    [r, ...flatten(r.body, enabledOnly), ...flatten(r.alternate ?? [], enabledOnly)])
}
export function copyRows(rows: Row[]) {
  const ids = new Map(flatten(rows).map(r => [r.id, crypto.randomUUID()]))
  const remap = (rule: Rule) => ({ ...rule, source: ids.get(rule.source) ?? rule.source })
  function clone(r: Row): Row {
    return { ...r, id: ids.get(r.id)!, body: r.body.map(clone), enabled: r.enabled && r.kind !== 'shutdown',
      ...(r.orders && { orders: r.orders.map(order => ({ ...order })) }),
      ...(r.alternate && { alternate: r.alternate.map(clone) }),
      ...(r.rules && { rules: r.rules.map(remap) }),
      ...(r.bindings && { bindings: Object.fromEntries(Object.entries(r.bindings).map(([k,v]) => [k,remap(v)])) }),
      ...(r.when && { when: remap(r.when) }), ...(r.binding && { binding: remap(r.binding) }) }
  }
  return rows.map(clone)
}
function ruleShape(r: Row) {
  if (r.rules !== undefined && (!Array.isArray(r.rules) || !r.rules.length || r.rules.length > 32 || r.rules[0]?.or || r.when)) return false
  if (r.bindings !== undefined && (!r.bindings || typeof r.bindings !== 'object' || Array.isArray(r.bindings) || r.binding ||
      Object.values(r.bindings).some(v => v?.op !== 'bind'))) return false
  if (r.kind === 'condition' && (r.when || r.binding || r.bindings)) return false
  return (!r.binding || typeof r.target === 'string' && r.binding.op === 'bind') &&
    [r.binding, r.when, ...r.rules ?? [], ...Object.values(r.bindings ?? {})].every(x => x === undefined || !!x && !['loop','shutdown'].includes(r.kind) &&
      [x.source,x.field,x.op,x.value].every(s => typeof s === 'string') && (x.or === undefined || typeof x.or === 'boolean') && (x.otherwise === undefined || typeof x.otherwise === 'boolean'))
}
export function valid(data: Library): boolean {
  const ids = new Set<string>()
  function unique(id: string) {
    if (!id || typeof id !== 'string' || ids.has(id)) return false
    ids.add(id)
    return true
  }
  function range(n: number, min: number, max: number) {
    return Number.isInteger(n) && n >= min && n <= max
  }
  function rows(list: Row[], depth: number, root = false): boolean {
    return Array.isArray(list) && list.every((r, i) => r && unique(r.id) && ruleShape(r) && kinds.includes(r.kind) &&
      (r.kind === 'smelt' ? Array.isArray(r.orders) && r.orders.length === 12 && r.orders.every((o, index) =>
        o && range(o.recipe, -1, index < 8 ? 3 : 6) && range(o.quantity, 0, 500)) : r.orders === undefined) &&
      (r.kind !== 'farm' || (
        (r.smart === undefined || typeof r.smart === 'boolean') && (r.collect === undefined || typeof r.collect === 'boolean') &&
        range(r.soft ?? 0,0,500) && range(r.hard ?? 0,0,500) && range(r.deathRetryCount ?? 0,0,2) &&
        (r.axis === undefined || Array.isArray(r.axis) && r.axis.length > 0 && r.axis.length <= 32 &&
          r.axis.every(k => ['attack','E','Q','R','1','2','3','4'].includes(k))) &&
        (r.farmRoutes === undefined || Array.isArray(r.farmRoutes) && r.farmRoutes.length <= 256 &&
          new Set(r.farmRoutes).size === r.farmRoutes.length && r.farmRoutes.every(id => typeof id === 'string' && id.trim())) &&
        range(r.delay ?? 300,180,5000) && range(r.cooldown ?? 5,0,180) && range(r.dwell ?? 0,0,600))) &&
      (r.autoVisit === undefined || (r.kind === 'hatch' && typeof r.autoVisit === 'boolean')) &&
      [r.enabled, r.skip, r.confirm, r.resume, r.high, r.rescan].every(v => typeof v === 'boolean') &&
      (r.map === undefined || typeof r.map === 'string') && typeof r.route === 'string' && range(r.repeats, 1, r.kind === 'loop' ? 999 : 99) &&
      range(r.gap, 0, 3600) && range(r.rounds, 0, 999) && range(r.quantity, 0, 99) &&
      Array.isArray(r.recipes) && r.recipes.length > 0 && r.recipes.every(n => range(n, 0, 6)) &&
      new Set(r.recipes).size === r.recipes.length && range(r.seconds, 1, r.kind === 'farm' ? 600 : 86400) &&
      (r.kind !== 'shutdown' || (root && i === list.length - 1 && range(r.seconds, 15, 300))) &&
      (r.kind === 'condition' ? depth < 8 && rows(r.body, depth+1) && rows(r.alternate ?? [], depth+1)
        : r.alternate === undefined && (r.kind === 'loop' ? root && rows(r.body, 0) : Array.isArray(r.body) && !r.body.length)))
  }
  return Array.isArray(data?.plans) && data.plans.every(p => p && unique(p.id) && typeof p.name === 'string' && p.name.trim() && rows(p.rows, 0, true))
    && data.plans.some(p => p.id === data.selected)
}
export function branchDepth(list: Row[], target: string, depth = 0): number {
  for (const r of list) {
    const next = depth + Number(r.kind === 'condition')
    if (r.id === target || 'else:'+r.id === target) return next
    const found = branchDepth(r.body,target,next) || branchDepth(r.alternate ?? [],target,next)
    if (found) return found
  }
  return 0
}
export function insert(list: Row[], item: Row, target = ''): Row[] {
  if (target) return list.map(s => {
    if (['shutdown','loop'].includes(item.kind)) return s
    if (s.id === target && ['loop','condition'].includes(s.kind)) return { ...s, body: [...s.body,item] }
    if (s.kind === 'condition' && target === 'else:'+s.id) return { ...s, alternate: [...s.alternate ?? [],item] }
    return { ...s, body: insert(s.body,item,target), ...(s.alternate && { alternate: insert(s.alternate,item,target) }) }
  })
  if (list.at(-1)?.kind !== 'shutdown') return [...list, item]
  return item.kind === 'shutdown' ? list : [...list.slice(0, -1), item, ...list.slice(-1)]
}
export function runnable(r: Row): boolean {
  return r.enabled && (!['loop','condition'].includes(r.kind) || r.body.some(runnable) || !!r.alternate?.some(runnable))
}
export function compile(plan: Plan, patrol: Job[], clock: string, routes: Summary[] = []) {
  const available = new Set<string>()
  const jobs: Job[] = []
  const workflow: Schedule = { plan: plan.id, name: plan.name, clock, shutdown: 0, groups: [] }
  function step(r: Row, path: Branch[]): Step {
    if ([r.binding,r.when,...r.rules ?? [],...Object.values(r.bindings ?? {})].some(rule => rule && !available.has(rule.source))) throw new Error('wf.invalidVariable')
    if (r.kind !== 'wait') available.add(r.id)
    const first = jobs.length
    const base: Job = { plugin: 'rewards', routeId: '', category: 'daily', rounds: r.rounds || 1, resume: false }
    switch (r.kind) {
      case 'farm': {
        if (r.hard && (r.soft ?? 0) >= r.hard) throw new Error('farm.zoneError')
        const selected = r.farmRoutes?.length ? r.farmRoutes : r.route ? [r.route] : patrol.map(job => job.routeId)
        if (!selected.length) throw new Error('wf.noRoute')
        jobs.push(...selected.map(routeId => ({ ...base, plugin: 'farm' as const, routeId, fightSeconds: r.seconds,
          deathRetryCount:r.deathRetryCount,
          smart:r.smart, soft:r.soft, hard:r.hard, collect:r.collect ?? (r.smart === undefined), axis: r.axis, delay: r.delay, cooldown: r.cooldown, dwell: r.dwell })))
        break
      }
      case 'patrol': {
        const list: Job[] = r.route ? [{ ...base, plugin: 'patrol', routeId: r.route, resume: r.resume }]
          : patrol.filter(j => !r.map || routes.some(s => s.id === j.routeId && s.mapId === r.map))
        if (!list.length) throw new Error('wf.noRoute')
        jobs.push(...list.map(j => ({ ...j, rounds: r.rounds || j.rounds })))
        break
      }
      case 'mail': case 'daily': jobs.push({ ...base, category: r.kind }); break
      case 'mill': jobs.push({ ...base, plugin: 'mill', recipe: r.recipes[0], recipes: r.recipes,
        quantity: r.quantity, preferHighQuality: r.high }); break
      case 'smelt': jobs.push({ ...base, plugin: 'smelt', orders: r.orders }); break
      case 'harvest': jobs.push({ ...base, plugin: 'harvest' }); break
      case 'hatch': jobs.push({ ...base, plugin: 'hatch', rescan: r.rescan, ...(r.autoVisit && { autoVisit: true }) }); break
      case 'wait': break
      default: throw new Error('error.job')
    }
    return { ...(path.length && { path }), ...(r.bindings && { bindings: r.bindings }), ...(r.rules && { rules: r.rules }),
      ...(r.binding && { binding: r.binding, target: r.target }), ...(r.when && { when: r.when }), id: r.id, count: jobs.length - first, repeats: r.repeats, gap: r.gap, skip: r.skip,
      confirm: r.kind === 'patrol' && r.confirm, seconds: r.kind === 'wait' ? r.seconds : 0 }
  }
  function emit(list: Row[], path: Branch[] = []): Step[] {
    return list.filter(runnable).flatMap(r => {
      if (r.kind !== 'condition') return [step(r,path)]
      if (!r.rules?.length || r.rules.some(rule => !available.has(rule.source))) throw new Error('wf.invalidVariable')
      const branch = { id: r.id, rules: r.rules }
      const before = new Set(available)
      const yes = emit(r.body,[...path,{ ...branch, else: false }])
      const added = [...available].filter(id => !before.has(id))
      for (const id of added) available.delete(id)
      const no = emit(r.alternate ?? [],[...path,{ ...branch, else: true }])
      for (const id of added) available.add(id)
      return [...yes,...no]
    })
  }
  for (const r of plan.rows.filter(runnable)) {
    if (r.kind === 'shutdown') { workflow.shutdown = r.seconds; continue }
    const loop = r.kind === 'loop'
    const steps = emit(loop ? r.body : [r])
    workflow.groups.push({ rounds: loop ? r.repeats : 1, gap: loop ? r.gap : 0, steps })
  }
  if (!workflow.groups.length) throw new Error(workflow.shutdown ? 'wf.powerOnly' : 'wf.noTasks')
  return { jobs, workflow }
}

export function fromJob(job: Job): Row {
  const kind = job.plugin === 'rewards' ? job.category : job.plugin
  const item = row(kind)
  return { ...item, enabled: !job.loop, seconds: job.fightSeconds ?? item.seconds,
    ...(job.orders && { orders: job.orders }),
    deathRetryCount:job.deathRetryCount,
    smart:job.smart, soft:job.soft, hard:job.hard, collect:job.collect, axis: job.axis, delay: job.delay, cooldown: job.cooldown, dwell: job.dwell, route: job.routeId || '', rounds: job.rounds, resume: job.resume,
    recipes: job.recipes ?? (job.recipe == null ? item.recipes : [job.recipe]),
    high: !!job.preferHighQuality, quantity: job.quantity ?? 0, rescan: !!job.rescan, ...(job.autoVisit && { autoVisit: true }) }
}

export function appendJobs(data: Library, jobs: Job[]): Library {
  return { ...data, plans: data.plans.map(plan => plan.id !== data.selected ? plan : {
    ...plan, rows: jobs.reduce((rows, job) => insert(rows, fromJob(job)), plan.rows)
  }) }
}

export type WorkflowFile = { format: 'apap-next.workflow'; version: 1 | 2 | 3; plan: Plan; clock: string }
export const maxWorkflowBytes = 2 * 1024 * 1024
export function workflowFile(plan: Plan, clock: string): WorkflowFile {
  return { format: 'apap-next.workflow', version: flatten(plan.rows).some(r => r.kind === 'condition' || r.rules || r.bindings) ? 3 : flatten(plan.rows).some(r => r.binding || r.when) ? 2 : 1, plan, clock }
}

export function readWorkflow(text: string, plans: Plan[]) {
  let file: WorkflowFile
  try { file = JSON.parse(text) }
  catch { throw new Error('wf.badFile') }
  if (file?.format !== 'apap-next.workflow' || ![1,2,3].includes(file.version) ||
      typeof file.clock !== 'string' || (file.clock && !/^([01]\d|2[0-3]):[0-5]\d$/.test(file.clock)) ||
      !file.plan || !valid({ plans: [file.plan], selected: file.plan.id })) throw new Error('wf.badFile')
  const source = file.plan
  const fields = new Set([...Object.keys(row('wait')), 'autoVisit', 'orders', 'map', 'smart', 'soft', 'hard', 'collect', 'farmRoutes', 'axis', 'delay', 'cooldown', 'dwell', 'deathRetryCount', 'when', 'binding', 'target', 'alternate', 'bindings', 'rules'])
  const all = flatten(source.rows)
  if (all.some(r => Object.keys(r).some(key => !fields.has(key)))) throw new Error('wf.badFile')
  if (workflowFile(source, file.clock).version !== file.version) throw new Error('wf.badFile')
  const base = source.name.trim()
  let name = base
  for (let i = 2; plans.some(p => p.name === name); i++) name = base + ' (' + i + ')'
  return {
    plan: { id: crypto.randomUUID(), name, rows: copyRows(source.rows) },
    clock: file.clock,
    disarmed: source.rows.some(r => r.kind === 'shutdown' && r.enabled),
  }
}
