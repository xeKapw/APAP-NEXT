import { useEffect, useMemo, useState } from 'react'
import type { Home, Job, Summary } from './model'
import { farmJobs, farmPreferences, farmShinyLoopKey, farmShinyRoutesKey, readChecked, readFarmLoop, type FarmLoop, type LoopSource } from './workflowPlan'
import { replaceSlots } from './map/routeOrder'
import { report } from './ui'
import { routesFor } from './routes'

// The page of the farm batch keeps its own state. Checked lines and the loop live in the browser beside the patrol page's,
// under keys of their own, so neither page changes the other.
const farmShinyHiddenKey = 'farmShiny.hidden.v1'

export function useFarmShiny(home?: Home) {
  const [ids, setIds] = useState(() => readChecked(localStorage.getItem(farmShinyRoutesKey)))
  const [loop, setLoop] = useState<FarmLoop>(() => farmPreferences(readFarmLoop(localStorage.getItem(farmShinyLoopKey))))
  const [hidden, setHidden] = useState<string[]>(() => readChecked(localStorage.getItem(farmShinyHiddenKey)))
  useEffect(() => {
    try { localStorage.setItem(farmShinyRoutesKey, JSON.stringify(ids)) } catch { /* Keep the in-memory choice. */ }
  }, [ids])
  useEffect(() => {
    try { localStorage.setItem(farmShinyLoopKey, JSON.stringify(loop)) } catch { report(new Error('farm.saveFailed')) }
  }, [loop])
  useEffect(() => {
    try { localStorage.setItem(farmShinyHiddenKey, JSON.stringify(hidden)) } catch { /* Keep the in-memory choice. */ }
  }, [hidden])
  const routes = useMemo(() => routesFor(home?.routes, 'farm_shiny'), [home?.routes])
  const byId = useMemo(() => new Map(routes.map(item => [item.id, item])), [routes])
  // A checked line that is missing for now stays checked in memory and comes back when it returns.
  const checked = useMemo(() => ids.map(id => byId.get(id)).filter((item): item is Summary => !!item && !item.previewOnly), [ids, byId])
  const order = useMemo(() => farmJobs(checked, loop).flatMap(job => job.lines ?? []), [checked, loop])
  return {
    routes,
    checked,
    order,
    loop,
    setLoop,
    // Lines hidden on the map keep their place in the batch.
    hidden,
    visibility(id: string) { setHidden(list => list.includes(id) ? list.filter(v => v !== id) : list.concat(id)) },
    move(visible: Summary[], from: number, to: number) {
      const sorted = visible.map(row => row.id)
      sorted.splice(to, 0, ...sorted.splice(from, 1))
      setIds(list => replaceSlots(list, sorted))
    },
    check(ids: string[], on: boolean) {
      setIds(list => on ? [...new Set([...list, ...ids])] : list.filter(id => !ids.includes(id)))
    },
    jobs(mapId?: string, source: LoopSource = 'task'): Job[] { return farmJobs(checked, loop, mapId, source) },
  }
}

export type FarmShiny = ReturnType<typeof useFarmShiny>
