import { useEffect, useMemo, useRef, useState } from 'react'
import { clearSelection, reorderRoutes, restoreOrder, selectRoutes, sortedRoutes } from './routeOrder'
import { routesFor } from '../routes'
import { desktop, request, useActive, useDiscoveryRevision, useRetentionRevision, useRunId } from '../bridge'
import type { Discovery, Home, Job, PageResult, Summary } from '../model'
import { report } from '../ui'
import { message } from '../text'
import { scanStart } from './patrolTime'

// 数据库按时间倒序返回。当日记录多于一页时继续读取，跨页期间新增项不能重复出现。
async function readPages<T extends Discovery>(read: (page: number) => Promise<PageResult<T>>, day: number, alive: () => boolean) {
  const items = new Map<number, T>()
  for (let page = 1; alive(); page++) {
    const chunk = await read(page)
    for (const item of chunk.items) {
      if (Date.parse(item.time) >= day) items.set(item.id, item)
    }
    if (!chunk.items.length || page * 100 >= chunk.total || Date.parse(chunk.items.at(-1)!.time) < day) break
  }
  return [...items.values()]
}

export type Result = 'pending' | 'success' | 'failure'
export function useToday(visible: boolean, markRevision: number, allDates: boolean, japanese: boolean) {
  const active = useActive()
  const retentionRevision = useRetentionRevision()
  const discoveryRevision = useDiscoveryRevision()
  const runId = useRunId()
  const [records, setRecords] = useState<{ japanese: boolean; day: number; results: Map<string, Result>; marks: Discovery[]; archive?: Discovery[] }>({
    japanese, day: scanStart(), results: new Map(), marks: [],
  })
  const [ready, setReady] = useState(false)
  const [error, setError] = useState('')
  const [version, refresh] = useState(0)
  useEffect(() => {
    if (!desktop || !visible) return
    let timer: ReturnType<typeof setTimeout>
    let live = true, first = true
    const alive = () => live
    async function update() {
      const day = scanStart()
      setRecords(old => old.day === day ? old : { ...old, day, marks: [] })
      try {
        const [results, marks] = await Promise.all([
          request('patrolResults'),
          readPages(page => request('discoveries', { page, size: 100 }), allDates ? 0 : day, alive),
        ])
        if (!live) return
        const cutoff = scanStart()
        setRecords({
          japanese, day: cutoff,
          results: new Map<string, Result>(Object.entries(results).map(([id, ok]) => [id, ok ? 'success' : 'failure'])),
          marks: allDates || cutoff !== day ? marks.filter(mark => Date.parse(mark.time) >= cutoff) : marks,
          archive: allDates ? marks : undefined,
        })
        setError('')
        setReady(true)
      } catch (error) {
        if (!live) return
        if (first) report(error)
        setError(message(error))
        setReady(false)
      }
      // 结束状态有时会先于最后一笔数据库写入，短间隔补读一次。
      const discoveryReset = day + 86400000
      const now = new Date()
      const routeReset = now.setHours(now.getHours() < 4 ? 4 : 28, 0, 0, 0)
      timer = setTimeout(update, Math.min(Math.min(discoveryReset, routeReset) - Date.now() + 50, active ? 4000 : first && runId ? 750 : 60000))
      first = false
    }
    void update()
    return () => { live = false; clearTimeout(timer) }
  }, [active, visible, runId, markRevision, retentionRevision, discoveryRevision, version, allDates, japanese])
  const current = records.japanese === japanese
  return { ...records, results: current ? records.results : new Map<string, Result>(),
    ready: current && ready, error, refresh: () => refresh(n => n + 1) }
}

const storage = 'patrol.routes.v1'
type RoutePrefs = { checked: string[]; hidden: string[]; order: string[] }
const patrolLines = (home?: Home) => routesFor(home?.routes, 'patrol')
function initial(home?: Home): RoutePrefs {
  try {
    const prefs = JSON.parse(localStorage.getItem(storage) || 'null')
    const ids = (a: unknown) => Array.isArray(a) && a.every(v => typeof v === 'string')
    if (prefs && ids(prefs.checked) && ids(prefs.hidden) && ids(prefs.order)) {
      const checked = [...new Set<string>(prefs.checked)]
      const order = [...new Set<string>(prefs.order)]
      return { checked, hidden: prefs.hidden, order: restoreOrder(patrolLines(home), order, checked) }
    }
  } catch { /* 无有效本地偏好时按路线库排序。 */ }
  const preferred = patrolLines(home).find(row => row.id === home?.preferredRoute && !row.previewOnly)
  return { checked: preferred ? [preferred.id] : [], hidden: [], order: [] }
}
export function usePatrol(home?: Home) {
  const [prefs, set] = useState(() => initial(home))
  const [loaded, loadedFor] = useState(home?.dataRoot)
  useEffect(() => {
    if (home && loaded !== home.dataRoot) {
      set(initial(home))
      loadedFor(home.dataRoot)
    }
  }, [home, loaded])
  const [previewId, preview] = useState('')
  const [rounds, setRounds] = useState(1)
  const [resume, setResume] = useState(false)
  const [query, search] = useState('')
  const saveFailed = useRef(false)
  useEffect(() => {
    if (!loaded || loaded !== home?.dataRoot) return
    try {
      localStorage.setItem(storage, JSON.stringify(prefs))
      saveFailed.current = false
    } catch {
      if (!saveFailed.current) report(new Error('patrol.prefsFailed'))
      saveFailed.current = true
    }
  }, [prefs, loaded, home?.dataRoot])
  // The patrol page knows patrol lines only. Checked, ordered and searched lists all start from here.
  const routes = useMemo(() => sortedRoutes(patrolLines(home), prefs.order), [home?.routes, prefs.order])
  const byId = useMemo(() => new Map(routes.map(item => [item.id, item])), [routes])
  const checked = useMemo(() => prefs.checked.map(id => byId.get(id))
    .filter((r): r is Summary => !!r && !r.previewOnly), [prefs.checked, byId])
  function jobs(selection = checked): Job[] {
    return selection.map(route => ({ routeId: route.id, plugin: 'patrol', rounds, resume, category: 'daily' }))
  }
  function clear() {
    set(p => ({ ...p, ...clearSelection(routes, p.checked, p.hidden, previewId) }))
    preview('')
  }
  function toggle(ids: string[], add: boolean) {
    preview('')
    set(p => ({ ...p, checked: selectRoutes(routes, p.checked, ids, add),
      hidden: add ? p.hidden.filter(id => !ids.includes(id)) : p.hidden }))
  }
  function visibility(id: string) {
    set(p => ({ ...p, hidden: p.hidden.includes(id) ? p.hidden.filter(v => v !== id) : p.hidden.concat(id) }))
  }
  function move(visible: Summary[], from: number, to: number) {
    const ids = visible.map(row => row.id)
    const [moved] = ids.splice(from, 1)
    ids.splice(to, 0, moved)
    set(p => ({ ...p, ...reorderRoutes(routes, p.checked, visible[from].mapId, ids) }))
  }
  function resetOrder(map: string) {
    const ids = sortedRoutes(routesFor(routes, 'patrol', map)).map(row => row.id)
    set(p => ({ ...p, ...reorderRoutes(routes, p.checked, map, ids) }))
  }
  return { routes, checked, previewId, preview, jobs, toggle, clear, canClear: !!prefs.checked.length || !!previewId,
    hidden: prefs.hidden, visibility, move, resetOrder, rounds, setRounds, resume, setResume, query, search }
}
export type Patrol = ReturnType<typeof usePatrol>
export type Today = ReturnType<typeof useToday>
