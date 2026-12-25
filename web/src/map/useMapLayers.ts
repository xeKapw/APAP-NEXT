import { useState } from 'react'
import { mapLayers, readMapLayers, mapLayerVersion, type Layers, type MapPage } from './mapLayers'

function read(page: MapPage) {
  try { return readMapLayers(page, JSON.parse(localStorage.getItem('apap.layers.1.' + page) || 'null')) }
  catch { return mapLayers(page) }
}

export function useMapLayers(page: MapPage) {
  const [state, update] = useState(() => ({ page, layers: read(page) }))
  if (state.page !== page) update({ page, layers: read(page) })
  function set(next: Layers) {
    const layers = mapLayers(page, next)
    update({ page, layers })
    try { localStorage.setItem('apap.layers.1.' + page, JSON.stringify({ ...layers, mapLayerVersion })) } catch { /* Session only. */ }
  }
  return { page, layers: state.layers, set, reset: () => set(mapLayers(page)) }
}
export type LayerPreferences = ReturnType<typeof useMapLayers>
