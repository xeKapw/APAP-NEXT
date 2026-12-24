import { useEffect, useMemo, useState } from 'react'
import { request } from '../bridge'
import type { Plan, Route, Summary } from '../model'
import { message } from '../text'

// Summary 对象随线路库刷新而更换。共享进行中的读取，切换底图或重新规划后不复用旧结果。
const routes = new WeakMap<Summary, Promise<Route>>()
const plans = new WeakMap<Summary, { revision?: string; result: Promise<Plan> }>()
export function readRoute(row: Summary) {
  const saved = routes.get(row)
  if (saved) return saved
  const route = request('route', { id: row.id }).then(data => {
    if (data.mapId !== row.mapId || data.mapVersion !== row.mapVersion || data.revision !== row.revision)
      throw new Error('route.invalid')
    return data
  }).catch(error => {
    routes.delete(row)
    throw error
  })
  routes.set(row, route)
  return route
}

export function savedPreview(row: Summary, revision?: string) {
  const saved = plans.get(row)
  if (saved && saved.revision === revision) return saved.result
  const result: Promise<Plan> = readRoute(row)
    .then(data => request('preview', { route: data, background: true }))
    .catch(error => {
      if (plans.get(row)?.result === result) plans.delete(row)
      throw error
    })
  plans.set(row, { revision, result })
  return result
}

export function usePlan(route: Route | undefined, revision?: string, row?: Summary, zoneBase?: Route) {
  const [result, setResult] = useState<{ route: Route; plan: Plan; revision?: string; base?: Route }>()
  const [failure, setFailure] = useState<{ route: Route; error: string; revision?: string }>()
  const [attempt, retry] = useState(0)
  // 空间草稿只统计画布上的平面直连距离，不生成可执行路段。保存仍由后端校验。
  const points = !row && route?.spatialVersion === 1 ? route.points : undefined
  const local = useMemo<Plan | undefined>(() => {
    if (!points?.length) return
    let distance = 0
    for (let i = 1; i < points.length; i++) {
      const a = points[i - 1], b = points[i]
      distance += Math.hypot(b.x - a.x, b.y - a.y)
    }
    return { distance, legs: [] }
  }, [points])
  useEffect(() => {
    if (points || !route?.points.length) return
    let live = true
    const timer = setTimeout(() => {
      const preview = row ? savedPreview(row, revision) : request('preview', { route })
      preview.then(plan => {
        if (!live) return
        setResult({ route, plan, revision, base: zoneBase })
        setFailure(undefined)
      }, err => {
        if (live) setFailure({ route, error: message(err), revision })
      })
    }, row ? 0 : 150)
    return () => { live = false; clearTimeout(timer) }
  }, [route, attempt, revision, row, points, zoneBase])
  const error = route && failure?.route === route && failure.revision === revision ? failure.error : undefined
  const plan = points ? local : route && result?.route === route && result.revision === revision && !error ? result.plan : undefined
  // During zone edits, keep only unchanged geometry while the next preview is
  // pending or a fence is temporarily invalid. Never reuse distance, gaps in
  // altered circuits or action order in the inspector.
  const drawingPlan = useMemo(() => {
    if (plan || !route || !zoneBase || result?.base !== zoneBase || result.revision !== revision ||
      route.boundary !== result.route.boundary) return plan
    const circuits = result.plan.circuits?.filter(leg =>
      route.points[leg.from].station?.sweep === result.route.points[leg.from].station?.sweep)
    return { legs: result.plan.legs, distance: 0, circuits }
  }, [plan, route, zoneBase, revision, result])
  return {
    loading: !plan && !error && !!route?.points.length, plan, drawingPlan, error,
    replan: () => { if (row) plans.delete(row); setResult(undefined); setFailure(undefined); retry(n => n + 1) },
  }
}
export type Preview = ReturnType<typeof usePlan>
