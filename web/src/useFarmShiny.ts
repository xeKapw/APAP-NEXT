import { useEffect, useMemo, useState } from 'react'
import type { Home, Job } from './model'
import { farmJobs, farmPreferences, farmShinyLoopKey, readFarmLoop, type FarmLoop, type LoopSource } from './workflowPlan'
import { useRouteList } from './map/useRouteList'
import { report } from './ui'

export function useFarmShiny(home?: Home) {
  const list = useRouteList(home, 'farm_shiny')
  const { checked } = list
  const [loop, setLoop] = useState<FarmLoop>(() => farmPreferences(readFarmLoop(localStorage.getItem(farmShinyLoopKey))))
  useEffect(() => {
    try { localStorage.setItem(farmShinyLoopKey, JSON.stringify(loop)) } catch { report(new Error('farm.saveFailed')) }
  }, [loop])
  const order = useMemo(() => farmJobs(checked, loop).flatMap(job => job.lines ?? []), [checked, loop])
  return {
    ...list,
    order,
    loop,
    setLoop,
    jobs(mapId?: string, source: LoopSource = 'task'): Job[] { return farmJobs(checked, loop, mapId, source) },
  }
}

export type FarmShiny = ReturnType<typeof useFarmShiny>
