import { useEffect } from 'react'
import L from 'leaflet'
import { DiscoveryIcon, FarmDiscoveryIcon, fromFarmShiny, markerType } from './DiscoveryIcon'
import { readRoute, savedPreview } from './usePlan'
import type { Atlas, Route } from '../model'
import { t } from '../text'
import { useWorkspace } from '../workspace'
import { report } from '../ui'
import { drawPlan, useGroup, type Layers } from './Drawing'

export function DiscoveryFilters({ mapId, layers, setLayers }: {
  mapId: string; layers: Layers; setLayers: (next: Layers) => void
}) {
  const { today, showDiscoveries, page } = useWorkspace()
  const marks = today.marks.filter(mark => mark.mapId === mapId)
  return <div className="discovery-filters float">
    <button type="button" onClick={() => showDiscoveries(mapId)} title={t('history.discoveries')}>{t('map.today')}</button>
    {page === 'map' && (['special', 'egg', 'suspect'] as const).map(kind => {
      return <button className={kind} type="button" key={kind} aria-pressed={layers[kind]}
        title={t('layer.' + kind)} aria-label={t('layer.' + kind)} onClick={() => setLayers({ ...layers, [kind]: !layers[kind] })}>
        <DiscoveryIcon kind={kind} /><span>{t('discovery.' + kind)}</span>
        <b>{today.ready ? marks.filter(mark => markerType(mark) === kind && !fromFarmShiny(mark)).length : '—'}</b>
      </button>
    })}
    <button className="farmShiny" type="button" aria-pressed={layers.farmShiny}
      title={t('layer.farmShiny')} aria-label={t('layer.farmShiny')} onClick={() => setLayers({ ...layers, farmShiny: !layers.farmShiny })}>
      <FarmDiscoveryIcon/>
      <span>{t(page !== 'map' ? 'discovery.special' : 'layer.farmShiny')}</span>
      <span className="short-source">{t('kibo.farmSource')}</span>
      <b>{today.ready ? marks.filter(mark => fromFarmShiny(mark)).length : '—'}</b>
    </button>
  </div>
}

export function PatrolDrawing({ map, atlas, layers, route, farmEdit, hovered }: {
  hovered: string
  map: L.Map; atlas: Atlas; layers: Layers; route?: Route; farmEdit?: boolean
}) {
  const { patrol, farmShiny, page } = useWorkspace()
  const batch = farmEdit ? farmShiny : patrol
  const checked = useGroup(map)
  const highlight = useGroup(map)
  const current = route?.id
  useEffect(() => {
    if (page !== 'map' && page !== 'editor' || !layers.otherRoutes || !layers.path) return
    let live = true
    async function render() {
      // 顺序规划，避免全选时同时发起几十次寻路。
      for (const row of batch.checked) {
        if (!live) return
        if (row.id === current || row.mapId !== atlas.id || row.mapVersion !== atlas.version ||
            batch.hidden.includes(row.id)) continue
        try {
          const [data, plan] = await Promise.all([readRoute(row), savedPreview(row, atlas.revision)])
          if (live) drawPlan(checked, data, plan, false, undefined, { sweep: layers.sweep })
        } catch (error) { if (live) report(error) }
      }
    }
    void render()
    return () => { live = false; checked.clearLayers() }
  }, [page, batch.checked, batch.hidden, atlas, current, layers.otherRoutes, layers.path, layers.sweep, checked])

  const row = patrol.routes.find(item => item.id === hovered && item.mapId === atlas.id && item.mapVersion === atlas.version)
  useEffect(() => {
    if (!row || !layers.path || batch.hidden.includes(row.id)) return
    let live = true
    const timer = window.setTimeout(async () => {
      try {
        const [data, plan] = await Promise.all([readRoute(row), savedPreview(row, atlas.revision)])
        if (live) drawPlan(highlight, data, plan, true)
      } catch (error) { if (live) report(error) }
    }, 55)
    return () => { live = false; window.clearTimeout(timer); highlight.clearLayers() }
  }, [highlight, row, layers.path, batch.hidden, atlas.revision])
  return null
}
