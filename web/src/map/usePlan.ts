import { useEffect, useState } from 'react'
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

// 预览只接受执行端规划结果，不在前端连接跨障碍航点。
export function usePlan(route: Route | undefined, revision?: string, row?: Summary) {
  const [result, setResult] = useState<{ route: Route; plan?: Plan; error?: string; revision?: string }>()
  const [attempt, retry] = useState(0)
  useEffect(() => {
    if (!route?.points.length) return
    let live = true
    const timer = setTimeout(() => {
      const preview = row ? savedPreview(row, revision) : request('preview', { route })
      preview.then(plan => {
        if (live) setResult({ route, plan, revision })
      }, err => {
        if (live) setResult({ route, error: message(err), revision })
      })
    }, row ? 0 : 150)
    return () => { live = false; clearTimeout(timer) }
  }, [route, attempt, revision, row])
  const current = route && result?.route === route && result.revision === revision ? result : undefined
  return {
    loading: !current && !!route?.points.length, plan: current?.plan, error: current?.error,
    replan: () => { if (row) plans.delete(row); setResult(undefined); retry(n => n + 1) },
  }
}
export type Preview = ReturnType<typeof usePlan>
