import { useEffect, useMemo, useRef, useState } from 'react'
import L from 'leaflet'
import { Check, X } from 'lucide-react'
import type { FoundEvents } from '../FarmShinyRecords'
import { IconButton, report, useAction } from '../ui'
import { DiscoveryIcon } from './DiscoveryIcon'
import { usePointAnchor } from './PointCard'
import { FIGHT_LEASH_M } from '../farmShinyRange'
import type { Atlas, LineEvent, Route } from '../model'
import { useWorkspace } from '../workspace'
import { discoverySymbol } from './DiscoveryPins'
import { shinyLines } from './shinyLines'
import { t, time } from '../text'
import { drawLimits, drawPlan, fitPoints, latLng, pin, routeShape, useGroup, type Layers } from './Drawing'
import { readRoute, savedPreview } from './usePlan'
import { farmStops, sweepPath } from '../routes'

const AMBER = '#d9892b', FOUND = '#9245cf'
/** Asking the map to show every line of the batch: the panel raises it, the drawing answers it. */
export const FIT_FARM_SHINY = 'apap:fit-farm-shiny'

export function FarmShinyDrawing({ map, atlas, layers, records }: {
  map: L.Map; atlas: Atlas; layers: Layers; records: FoundEvents
}) {
  const { selected: routeId, farmShiny: { routes, checked, hidden } } = useWorkspace()
  const group = useGroup(map)
  const finds = records.events
  const [selected, select] = useState<number>()
  const lines = useMemo(() => shinyLines(routes, checked, hidden, atlas.id, layers.farmShiny ? finds : [], routeId),
    [routes, checked, hidden, atlas.id, layers.farmShiny, finds, routeId])
  const current = selected == null ? undefined : lines.find(row => row.events.some(e => e.id === selected))
  const find = current?.events.find(e => e.id === selected)
  useEffect(() => {
    if (selected == null) return
    const close = () => select(undefined)
    if (!find) { close(); return }
    const escape = (e: KeyboardEvent) => { if (e.key === 'Escape') close() }
    map.on('click', close)
    window.addEventListener('keydown', escape)
    return () => { map.off('click', close); window.removeEventListener('keydown', escape) }
  }, [map, selected, find])
  // A read line is kept until its revision changes.
  const cache = useRef(new Map<string, Route>())

  useEffect(() => {
    let live = true
    group.clearLayers()
    async function render() {
      // One line after another: selecting the whole page must not start dozens of requests at once.
      for (const { line, events } of lines) {
        if (!live) return
        const color = events.length ? FOUND : AMBER
        for (const event of events) {
          if (!event.position) continue
          const title = t('wf.foundOn', { line: line.name, time: time(event.time, true), channel: t(event.note) })
          pin(group, event.position, discoverySymbol('special', true), title,
            { interactive: true, keyboard: true, bubblingMouseEvents: false, zIndexOffset: 920, riseOnHover: true }, 32)
            .on('click', () => select(event.id))
        }
        let path = cache.current.get(line.id)
        if (!path || path.revision !== line.revision) {
            try { path = await readRoute(line) } catch { continue }
            if (!live) return
            cache.current.set(line.id, path)
        }
        const stops = farmStops(path)
        if (layers.path) {
          try {
            const plan = await savedPreview(line, atlas.revision)
            if (!live) return
            drawPlan(group, path, plan, false, undefined, {
              mixed: true, tip: t('farmShiny.lineTip', { name: line.name, n: stops.length }),
            })
          } catch (error) {
            // A failed preview must not turn an unknown walk into a passable straight line.
            if (!live) return
            report(error)
          }
        }
        if (layers.features) {
          if (path.boundary) routeShape(group, path.boundary, 'boundary')
          for (const points of path.fences ?? []) routeShape(group, points, 'fences')
          for (const points of path.roads ?? []) routeShape(group, points, 'roads')
        }
        if (!layers.points) continue
        for (const stop of stops) {
          const at = latLng(stop)
          drawLimits(group, stop)
          if (!stop.station || stop.station.combat === 's' && !stop.station.inner?.length && !stop.station.soft)
            L.circle(at, { radius: FIGHT_LEASH_M, color, weight: 1, dashArray: '2 5',
              fillOpacity: .04, opacity: .65, interactive: false }).addTo(group)
          L.marker(at, { interactive: false, icon: L.divIcon({
            className: 'farm-shiny-stop' + (events.length ? ' found' : ''), iconSize: [9, 9],
          }) }).addTo(group)
        }
      }
    }
    void render()
    return () => { live = false }
  }, [group, lines, layers.path, layers.points, layers.features, atlas.revision])

  useEffect(() => {
    const fit = () => {
      const known = lines.map(({ line }) => cache.current.get(line.id)).filter((path): path is Route => !!path)
      const points = lines.flatMap(({ events }) => events.flatMap(event => event.position ? [event.position] : []))
      fitPoints(map, points, ...known.map(path => [...path.points, ...farmStops(path).flatMap(sweepPath)]))
    }
    window.addEventListener(FIT_FARM_SHINY, fit)
    return () => window.removeEventListener(FIT_FARM_SHINY, fit)
  }, [map, lines])

  return current && find?.position ? <CatchCard key={find.id} map={map} event={find} name={current.line.name}
    close={() => select(undefined)} catchFind={() => records.settle(find.id, 'caught')}/> : null
}

function CatchCard({ map, event, name, close, catchFind }: {
  map: L.Map; event: LineEvent; name: string; close: () => void; catchFind: () => Promise<boolean>
}) {
  const box = usePointAnchor(map, event.position!, true, close)
  const { busy, run } = useAction()
  return <aside ref={box} className="point-card pinned" role="region" aria-label={t('discovery.special')}>
    <section className="point-content">
      <div className="finding-kind">
        <DiscoveryIcon kind="special"/><strong className="fill">{t('discovery.special')}</strong>
        <IconButton icon={X} label={t('common.close')} onClick={close}/>
      </div>
      <strong className="point-name">{name}</strong>
      <small>{time(event.time, true)}</small>
      <button className="button primary" disabled={busy} onClick={() => run(async () => {
        if (await catchFind()) close()
      })}><Check size={16}/>{t('farmShiny.catch')}</button>
    </section>
  </aside>
}
