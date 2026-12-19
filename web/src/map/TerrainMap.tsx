import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { desktop, request } from '../bridge'
import type { Atlas } from '../model'
import { projectRelief, type Relief, type ReliefData } from './relief'

declare module '../model' {
  interface Commands {
    relief: [{ mapId: string }, ReliefData | null]
  }
}

const Terrain = createContext<Relief>(undefined)
const cache = new Map<string, Promise<Relief>>()
export const useRelief = () => useContext(Terrain)

export function TerrainMap({ atlas, children }: { atlas?: Atlas; children: ReactNode }) {
  const key = atlas && [atlas.id, atlas.width, atlas.height, atlas.metersPerPixel].join('/')
  const [entry, set] = useState<{ key: string; field: Relief }>()
  useEffect(() => {
    if (!desktop || !atlas || !key) return
    let alive = true
    let loading = cache.get(key)
    if (!loading) {
      loading = request('relief', { mapId: atlas.id }).then(data => data ? projectRelief(atlas, data) : undefined)
      if (cache.size >= 2) cache.delete(cache.keys().next().value!)
      cache.set(key, loading)
    }
    loading.then(field => { if (alive) set({ key, field }) }, () => cache.delete(key))
    return () => { alive = false }
  }, [key])
  return <Terrain.Provider value={entry && entry.key === key ? entry.field : undefined}>{children}</Terrain.Provider>
}
