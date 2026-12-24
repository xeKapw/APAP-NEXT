import type { Summary } from '../model'

export function clearSelection(routes: Summary[], checked: string[], hidden: string[], previewId: string) {
  const selected = new Set([...checked, previewId])
  const spatial = routes.filter(row => row.spatialVersion && selected.has(row.id)).map(row => row.id)
  return { checked: [], hidden: [...new Set([...hidden, ...spatial])] }
}

export function sortedRoutes(rows: Summary[], order: string[] = []) {
  const priority = new Map(order.map((id, index) => [id, index]))
  // The original built-in patrol set has no suffix and comes before named sets.
  const group = (r: Summary) => r.name.split(' · ')[1] || (r.source === 'builtin' ? '' : r.source)
  return rows.slice().sort((a, b) =>
    (priority.get(a.id) ?? Infinity) - (priority.get(b.id) ?? Infinity) ||
    group(a).localeCompare(group(b), 'zh-CN') || a.name.localeCompare(b.name, 'zh-CN', { numeric: true }))
}

// 只替换指定路线所占的位置。另一张地图、折叠组和搜索未命中的路线仍留在原处。
export function replaceSlots<T extends string>(order: T[], reordered: T[]) {
  const slots = new Set(reordered)
  let index = 0
  return order.map(id => slots.has(id) ? reordered[index++] : id)
}

// 旧版按点击次序执行，可能与显示次序不一致。保留已选路线的执行顺序与跨图穿插。
export function restoreOrder(rows: Summary[], saved: string[], checked: string[]) {
  const routes = sortedRoutes(rows, saved)
  const byId = new Map(routes.map(row => [row.id, row]))
  let order = routes.map(row => row.id)
  for (const map of new Set(rows.map(row => row.mapId))) {
    order = replaceSlots(order, checked.filter(id => byId.get(id)?.mapId === map))
  }
  return order.every((id, i) => id === routes[i].id) ? saved : order
}

export function selectRoutes(routes: Summary[], checked: string[], ids: string[], add: boolean) {
  const targets = new Set(ids)
  if (!add) return checked.filter(id => !targets.has(id))
  const indexes = new Map(routes.map((row, i) => [row.id, i]))
  const selected = new Set(checked)
  const next = checked.slice()
  // 保留其他地图的相对次序，新地图首次勾选时追加，后续按当前列表插到同图的相邻项旁。
  routes.forEach((row, index) => {
    if (!targets.has(row.id) || row.previewOnly || selected.has(row.id)) return
    let at = next.length
    for (let i = 0; i < next.length; i++) {
      const j = indexes.get(next[i])
      if (j === undefined || routes[j].mapId !== row.mapId) continue
      if (j > index) { at = i; break }
      at = i + 1
    }
    next.splice(at, 0, row.id)
  })
  return next
}

export function reorderRoutes(routes: Summary[], checked: string[], map: string, desired: string[]) {
  const local = new Set(routes.filter(row => row.mapId === map).map(row => row.id))
  const order = replaceSlots(routes.map(row => row.id), desired.filter(id => local.has(id)))
  const selected = new Set(checked)
  return { order, checked: replaceSlots(checked, order.filter(id => local.has(id) && selected.has(id))) }
}
