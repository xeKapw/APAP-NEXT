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
import { drawLimits, drawPlan, fitPoints, latLng, pin, symbol, routeShape, useGroup, type Layers } from './Drawing'
import { readRoute, savedPreview } from './usePlan'
import { farmStops, sweepPath } from '../routes'

const AMBER = '#d9892b', FOUND = '#9245cf'
/** Asking the map to show every line of the batch: the panel raises it, the drawing answers it. */
export const FIT_FARM_SHINY = 'apap:fit-farm-shiny'

export function FarmShinyDrawing({ map, atlas, layers, records, hovered, activeLine }: {
  map: L.Map; atlas: Atlas; layers: Layers; records: FoundEvents; hovered: string; activeLine: string
}) {
  const { selected: previewId, farmShiny: { routes, checked, hidden } } = useWorkspace()
  const routeId = activeLine || previewId
  const group = useGroup(map)
  const highlight = useGroup(map)
  const hover = routes.find(row => row.id === hovered && row.mapId === atlas.id && !hidden.includes(row.id))
  useEffect(() => {
    if (!hover || !layers.path) return
    let live = true
    const timer = window.setTimeout(async () => {
      try {
        const [data, plan] = await Promise.all([readRoute(hover), savedPreview(hover, atlas.revision)])
        if (live) drawPlan(highlight, data, plan, true, undefined, { sweep: layers.sweep })
      } catch (error) { if (live) report(error) }
    }, 55)
    return () => { live = false; window.clearTimeout(timer); highlight.clearLayers() }
  }, [highlight, hover, layers.path, layers.sweep, atlas.revision])
  const finds = records.events
  const [selected, select] = useState<number>()
  const lines = useMemo(() => shinyLines(routes, layers.otherRoutes ? checked : [], hidden, atlas.id, layers.farmShiny ? finds : [], routeId),
    [routes, checked, layers.otherRoutes, hidden, atlas.id, layers.farmShiny, finds, routeId])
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
        if (line.id !== routeId && !layers.otherRoutes) continue
        let path = cache.current.get(line.id)
        if (!path || path.revision !== line.revision) {
            try { path = await readRoute(line) } catch { continue }
            if (!live) return
            cache.current.set(line.id, path)
        }
        const stops = farmStops(path)
        if (layers.path || layers.sweep) {
          try {
            const plan = await savedPreview(line, atlas.revision)
            if (!live) return
            drawPlan(group, path, plan, false, undefined, {
              mixed: true, sweep: layers.sweep, path: layers.path, tip: t('farmShiny.lineTip', { name: line.name, n: stops.length }),
            })
          } catch (error) {
            // A failed preview must not turn an unknown walk into a passable straight line.
            if (!live) return
            report(error)
          }
        }
        if (layers.features) {
          for (const points of path.fences ?? []) routeShape(group, points, 'fences')
          for (const points of path.roads ?? []) routeShape(group, points, 'roads')
        }
        if (layers.points && line.id === routeId) path.points.forEach((p, i) =>
          pin(group, p, symbol('wp ' + (p.station ? 'station' : p.kind), String(i + 1)),
            t('editor.number', { n: i + 1 }), { interactive: false }, 20))
        for (const stop of stops) {
          const at = latLng(stop)
          if (layers.limits) drawLimits(group, stop)
          if (!layers.points || line.id === routeId) continue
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
  }, [group, lines, layers.path, layers.points, layers.features, layers.limits, layers.sweep, layers.otherRoutes, routeId, atlas.revision])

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
