import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { desktop, request } from '../bridge'
import type { Atlas, Route } from '../model'
import { localRelief, reliefKey, routeRelief, type Relief, type ReliefData } from './relief'

declare module '../model' {
  interface Commands {
    walkHeights: [{ mapId: string; x: number; y: number }, number[]]
    relief: [{ mapId: string }, ReliefData | null]
  }
}

const Terrain = createContext<Relief>(undefined)
const cache = new Map<string, Promise<Relief>>()
export const useRelief = () => useContext(Terrain)
export const useRouteRelief = (route?: Pick<Route, 'mapId' | 'mapVersion'>) => routeRelief(route, useRelief())

export function TerrainMap({ atlas, children }: { atlas?: Atlas; children: ReactNode }) {
  const field = useAtlasRelief(atlas)
  return <Terrain.Provider value={field}>{children}</Terrain.Provider>
}

export function useAtlasRelief(atlas?: Atlas) {
  const key = atlas && reliefKey(atlas)
  const [entry, set] = useState<{ key: string; field: Relief }>()
  useEffect(() => {
    if (!desktop || !atlas || !key) return
    let alive = true
    let loading = cache.get(key)
    if (!loading) {
      loading = request('relief', { mapId: atlas.id }).then(data => data ? localRelief(atlas, data) : undefined)
        .catch(() => undefined)
      if (cache.size >= 2) cache.delete(cache.keys().next().value!)
      cache.set(key, loading)
    }
    loading.then(field => {
      if (!field && cache.get(key) === loading) cache.delete(key)
      if (alive) set({ key, field })
    })
    return () => { alive = false }
  }, [key])
  return entry && entry.key === key ? entry.field : undefined
}
