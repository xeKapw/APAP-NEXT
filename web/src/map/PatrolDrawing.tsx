import { useEffect, useMemo } from 'react'
import L from 'leaflet'
import { DiscoveryIcon, fromFarmShiny, markerType } from './DiscoveryIcon'
import { Zap } from 'lucide-react'
import { visibleFeature } from '../visibility'
import { DiscoveryPins } from './DiscoveryPins'
import { readRoute, savedPreview } from './usePlan'
import type { PointEvents } from './pointEvents'
import type { Atlas, Route } from '../model'
import { t } from '../text'
import { useWorkspace } from '../workspace'
import { report } from '../ui'
import { drawPlan, useGroup, type Layers } from './Drawing'

export function DiscoveryFilters({ mapId, layers, setLayers }: {
  mapId: string; layers: Layers; setLayers: (next: Layers) => void
}) {
  const { today, showDiscoveries, page } = useWorkspace()
  const marks = today.marks.filter(mark => mark.mapId === mapId && !!mark.farm === (page === 'farm'))
  return <div className="discovery-filters float">
    <button type="button" onClick={() => showDiscoveries(mapId)} title={t('history.discoveries')}>{t('map.today')}</button>
    {(['special', 'egg', 'suspect'] as const).map(kind => {
      return <button className={kind} type="button" key={kind} aria-pressed={layers[kind]}
        title={t('layer.' + kind)} aria-label={t('layer.' + kind)} onClick={() => setLayers({ ...layers, [kind]: !layers[kind] })}>
        <DiscoveryIcon kind={kind} /><span>{t('discovery.' + kind)}</span>
        <b>{today.ready ? marks.filter(mark => markerType(mark) === kind && !fromFarmShiny(mark)).length : '—'}</b>
      </button>
    })}
    {visibleFeature('farm_shiny') && page !== 'farm' && <button className="farmShiny" type="button" aria-pressed={layers.farmShiny}
      title={t('layer.farmShiny')} aria-label={t('layer.farmShiny')} onClick={() => setLayers({ ...layers, farmShiny: !layers.farmShiny })}>
      <Zap size={16} /><span>{t('layer.farmShiny')}</span><span className="short-source">{t('kibo.farmSource')}</span>
      <b>{today.ready ? marks.filter(mark => fromFarmShiny(mark)).length : '—'}</b>
    </button>}
  </div>
}

export function PatrolDrawing({ map, atlas, layers, route, selected, events, hovered }: {
  hovered: string
  map: L.Map; atlas: Atlas; layers: Layers; route?: Route; selected?: number; events: PointEvents
}) {
  const { patrol, today, page } = useWorkspace()
  const checked = useGroup(map)
  const highlight = useGroup(map)
  const items = useMemo(() => today.marks.filter(mark => mark.mapId === atlas.id && !mark.unlocated &&
    !!mark.farm === (page === 'farm') && layers[markerType(mark)] && (!fromFarmShiny(mark) || (visibleFeature('farm_shiny') && layers.farmShiny))),
    [today.marks, atlas.id, layers, page])

  const current = route?.id
  useEffect(() => {
    if (page !== 'map' || !layers.otherRoutes || !layers.path) return
    let live = true
    async function render() {
      // 顺序规划，避免全选时同时发起几十次寻路。
      for (const row of patrol.checked) {
        if (!live) return
        if (row.id === current || row.mapId !== atlas.id || row.mapVersion !== atlas.version ||
            patrol.hidden.includes(row.id)) continue
        try {
          const [data, plan] = await Promise.all([readRoute(row), savedPreview(row, atlas.revision)])
          if (live) drawPlan(checked, data, plan)
        } catch (error) { if (live) report(error) }
      }
    }
    void render()
    return () => { live = false; checked.clearLayers() }
  }, [page, patrol.checked, patrol.hidden, atlas, current, layers.otherRoutes, layers.path, checked])

  const row = patrol.routes.find(item => item.id === hovered && item.mapId === atlas.id && item.mapVersion === atlas.version)
  useEffect(() => {
    if (!row || !layers.path || patrol.hidden.includes(row.id)) return
    let live = true
    const timer = window.setTimeout(async () => {
      try {
        const [data, plan] = await Promise.all([readRoute(row), savedPreview(row, atlas.revision)])
        if (live) drawPlan(highlight, data, plan, true)
      } catch (error) { if (live) report(error) }
    }, 55)
    return () => { live = false; window.clearTimeout(timer); highlight.clearLayers() }
  }, [highlight, row, layers.path, patrol.hidden, atlas.revision])
  return <DiscoveryPins map={map} items={items} events={events} selected={selected} />
}
