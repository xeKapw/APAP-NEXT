import { useRelief } from './TerrainMap'
import { useEffect, useMemo, useRef, useState } from 'react'
import { fromFarmShiny, markerType } from './DiscoveryIcon'
import { DiscoveryPins } from './DiscoveryPins'
import { PointCard, usePointCard } from './PointCard'
import { useAtlasMap } from './useAtlasMap'
import 'leaflet/dist/leaflet.css'
import {
  ChevronDown, Crosshair, Expand, Focus, ImagePlus, Layers, LocateFixed,
  MapPinPlus, MapPinned, PanelRightClose, PanelRightOpen, Settings2,
} from 'lucide-react'
import { request, useActive, useRunId, useRunningMap, useRunningPlugin, useSnapshot } from '../bridge'
import type { FoundEvents } from '../FarmShinyRecords'
import type { Atlas, Point, Route } from '../model'
import type { KiboSite } from '../kibo'
import { KiboLayers, KiboSites, useKibo, type CatalogState } from './KiboCatalog'
import { mapName, pointLabel, t } from '../text'
import { Dialog, Field, IconButton, notify, useAction } from '../ui'
import { useWorkspace } from '../workspace'
import { boundsOf, colors, CooldownRings, defaults, Drawing, fitAtlas, fitPoints, fitTrack, latLng, LiveDrawing, RouteTrack,
  RouteLegend, type Layers as LayerState } from './Drawing'
import { EditHint, EditTools } from './EditorPanel'
import { SpawnSites } from './SpawnPicker'
import type { Editor } from './useEditor'
import type { Preview } from './usePlan'
import { DiscoveryFilters, PatrolDrawing } from './PatrolDrawing'
import { FarmShinyDrawing, FIT_FARM_SHINY } from './FarmShinyDrawing'
import { ExploreControls, ExploreStatus } from './ExploreControls'
import './canvas.css'

export function MarkDialog({ position, close, mapId }: { position: Point; close: () => void; mapId: string }) {
  const relief = useRelief()
  const [detail, setDetail] = useState('')
  const { run, busy } = useAction()
  const { inspect } = useWorkspace()
  function save() {
    void run(async () => {
      const discovery = await request('mark', { position, detail: detail.trim(), mapId })
      close()
      inspect({ discovery })
      notify(t('map.markSaved'))
    })
  }
  return <Dialog title={t('map.markTitle')} close={close} busy={busy} footer={<>
    <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
    <button className="button primary" disabled={busy} onClick={save}>{t('map.markSave')}</button>
  </>}>
    <p className="copy">{t('map.markInfo')} · {pointLabel(position, relief)}</p>
    <Field label={t('map.markName')}><textarea maxLength={512} value={detail} placeholder={t('map.markPlaceholder')}
      onChange={e => setDetail(e.target.value)} /></Field>
  </Dialog>
}

function LayerMenu({ shiny, layers, set, editing, catalog, choose, picking }: {
  shiny: boolean; layers: LayerState; set: (next: LayerState) => void; editing: boolean
  picking: boolean; catalog: CatalogState; choose: (site: KiboSite) => void
}) {
  return <div className={'layer-menu float' + (picking || shiny ? '' : ' with-kibo')}>
    {!picking && !shiny && <KiboLayers data={catalog} locate={choose}/>}
    <h3>{t('map.layers')}</h3>
    {(Object.keys(layers) as (keyof LayerState)[]).filter(key =>
      shiny ? ['image', 'path', 'points', 'features', 'farmShiny', 'cooldown', 'measured', 'coverage', 'prediction', 'rejoin', 'target'].includes(key) :
      !editing || !['history', 'features', 'points', 'otherRoutes', 'special', 'egg', 'suspect', 'farmShiny', 'manual', 'coverage', 'measured'].includes(key)).map(key =>
        <label key={key} className="check" title={key === 'coverage' ? t('layer.coverageHint') : undefined}>
          <input type="checkbox" checked={layers[key]} onChange={e => set({ ...layers, [key]: e.target.checked })} />
          <span className="fill">{t('layer.' + key)}{key === 'coverage' && <small className="coverage-legend">{t('map.rangeLegend')}</small>}</span>
          {key in colors && <i style={{ background: colors[key as keyof typeof colors] }} />}
        </label>)}
  </div>
}

function MeasuredMark({ mark }: { mark: (point: Point) => void }) {
  const snapshot = useSnapshot()
  const measured = snapshot?.state === 'running' ? snapshot.pose : undefined
  return <IconButton className="float" icon={Crosshair} label={t('map.measuredMark')} disabled={!measured}
    onClick={() => measured && mark(measured)} />
}

type CanvasProps = {
  station?: Point
  reviewing: boolean
  reviewMap: (id: string) => void
  hovered: string
  atlas?: Atlas
  visible: boolean
  ed?: Editor
  route?: Route
  records: FoundEvents
  preview: Preview
  panelOpen?: boolean
  onTogglePanel?: () => void
}
export function MapCanvas({ station, records, atlas, visible, reviewing, reviewMap, hovered, ed, route, preview, panelOpen = true, onTogglePanel }: CanvasProps) {
  const { showMapDialog, edit, configure, highlight, selectMap, home, inspect, today, page } = useWorkspace()
  const liveMap = useRunningMap()
  const atHome = home?.atlas.id === atlas?.id
  const liveVisible = !liveMap || liveMap === atlas?.id
  const switching = useAction()
  const otherMap = atlas?.id === 'felis' ? 'sprout-valley' : 'felis'
  const [menu, setMenu] = useState<'atlas' | 'layers' | 'cursor' | 'explore' | 'overlay'>()
  const shiny = page === 'farm_shiny'
  const sharedLayers = useState(defaults)
  const shinyLayers = useState(defaults)
  const [layers, setLayers] = shiny ? shinyLayers : sharedLayers
  const [marking, mark] = useState(false)
  const [position, setPosition] = useState<Point>()
  const [show, setShow] = useState(!document.hidden)
  const [opened, setOpened] = useState(visible)
  useEffect(() => { if (visible) setOpened(true) }, [visible])
  const { map, box, click, coords, imageError, retry, follow, setFollow } = useAtlasMap(atlas, (opened || visible) && (reviewing || layers.image))
  const focus = reviewing && (!highlight?.row.mapId || highlight.row.mapId === atlas?.id) ? highlight : undefined
  const active = visible && show
  const taskActive = useActive()
  const plugin = useRunningPlugin()
  const runId = useRunId()
  const editing = !!ed
  const autoFocus = !editing && !reviewing && visible && liveVisible &&
    (shiny ? plugin === 'farm_shiny' : plugin === 'patrol' || plugin === 'farm')
  const liveCatalog = useKibo(!shiny && active && !editing && !reviewing ? atlas?.id : undefined)
  const catalog = ed?.catalog ?? liveCatalog
  const drawing = !!ed && (ed.tool !== 'pan' || !!ed.sketch || !!ed.picker)
  const { card, close, events } = usePointCard(map, discovery => inspect({ discovery }), () => {
    setMenu(undefined)
    setFollow(false)
  })
  const site = card && !('position' in card.item) ? card.item : undefined
  const discovery = card && 'position' in card.item ? card.item : undefined
  // Open line events already own a catch card. Render the remaining daily discoveries once.
  const shinyMarks = useMemo(() => {
    if (!shiny || !layers.farmShiny) return []
    const pending = new Set(records.events.filter(e => !e.state && e.position).map(e => e.scope + ':' + e.line + ':' + e.id))
    return today.marks.filter(m => m.mapId === atlas?.id && !m.unlocated && fromFarmShiny(m) && !pending.has(m.source))
  }, [shiny, layers.farmShiny, records.events, today.marks, atlas?.id])
  function locate(point: Point) {
    if (!map) return
    setFollow(false)
    map.setView(latLng(point), Math.max(map.getZoom(), 2), { animate: false })
  }
  useEffect(() => { if (station) locate(station) }, [station])
  function view(item: KiboSite) {
    mark(false)
    locate(item)
    if (drawing) setMenu(undefined)
    else events.open(item)
  }
  const hasImage = atlas?.hasImage && !imageError
  const empty = !hasImage && !editing && !route?.points.length && !marking

  click.current = point => {
    setMenu(undefined)
    close()
    if (reviewing || !atlas || !boundsOf(atlas).contains(latLng(point))) return
    if (ed) { if (!ed.busy && !ed.picker) ed.place(point) }
    else if (marking) { mark(false); setPosition(point) }
  }
  useEffect(() => {
    const sync = () => setShow(!document.hidden)
    document.addEventListener('visibilitychange', sync)
    return () => document.removeEventListener('visibilitychange', sync)
  }, [])
  useEffect(() => { if (!taskActive) setFollow(false) }, [taskActive])
  useEffect(() => {
    mark(false)
    setPosition(undefined)
    close()
    setMenu(undefined)
    setFollow(false)
  }, [editing, visible, reviewing, page])
  useEffect(() => {
    if (autoFocus) setFollow(true)
  }, [autoFocus, runId, page, setFollow])
  useEffect(() => {
    if (!shiny) return
    const stop = () => setFollow(false)
    window.addEventListener(FIT_FARM_SHINY, stop)
    return () => window.removeEventListener(FIT_FARM_SHINY, stop)
  }, [shiny, setFollow])
  useEffect(() => { if (drawing || marking || menu || !active) close() }, [drawing, marking, menu, active])
  const reviewCoverage = reviewing && layers.coverage
  const viewport = useRef<{ map: typeof map; mode: string; focus: typeof focus; manual: boolean } | undefined>(undefined)
  useEffect(() => {
    if (!active || !map) return
    map.invalidateSize({ animate: false })
    const mode = reviewing ? 'review' : editing ? 'edit' : 'live'
    if (viewport.current?.map !== map || viewport.current.mode !== mode || viewport.current.focus !== focus)
      viewport.current = { map, mode, focus, manual: false }
    const current = viewport.current
    if (follow) current.manual = true
    if (current.manual || (focus && !focus.loaded)) return
    // 自动预览跟随窗口大小，暂时隐藏页面也保留手动视角。
    const stopFit = () => { current.manual = true; map.off('resize', fit) }
    const fit = () => {
      map.off('movestart', stopFit)
      if (focus && (focus.track.length || focus.plans.length)) fitTrack(map, focus, reviewCoverage)
      else if (atlas) fitAtlas(map, atlas)
      map.on('movestart', stopFit)
    }
    fit()
    map.on('resize', fit)
    return () => { map.off('resize', fit); map.off('movestart', stopFit) }
  }, [active, map, focus, editing, reviewing, atlas, reviewCoverage, follow])
  useEffect(() => {
    if (!ed?.focus || !map) return
    setFollow(false)
    if (ed.focus.fit) fitPoints(map, ed.focus.fit)
    else if (ed.focus.zoom) locate(ed.focus.point)
    else map.panTo(latLng(ed.focus.point), { animate: false })
  }, [map, ed?.focus])
  useEffect(() => {
    if (!active) return
    function keyboard(event: KeyboardEvent) {
      if (event.key === 'Escape' && event.target instanceof HTMLElement && event.target.closest('.cursor-pop, .overlay-pop')) {
        setMenu(undefined)
        return
      }
      if (event.target instanceof HTMLElement && event.target.closest('input, select, textarea, [role=dialog]')) return
      if (event.key === 'Escape') {
        if (ed?.picker) return ed.picker.cancel()
        setMenu(undefined)
        close()
        mark(false)
        if (!ed?.sketch) ed?.switchTool('pan')
      }
      if (ed?.picker) return
      if (event.key === 'Delete' && !event.repeat && ed && !ed.busy && !ed.sketch && !document.querySelector('[role=dialog], dialog[open]')) {
        ed.removePoint()
      }
      if (event.ctrlKey && ed && !ed.busy) {
        const key = event.key.toLowerCase()
        if (key === 'z' || key === 'y') {
          event.preventDefault()
          if (event.shiftKey || key === 'y') ed.redo()
          else ed.undo()
        }
      }
    }
    window.addEventListener('keydown', keyboard)
    return () => window.removeEventListener('keydown', keyboard)
  }, [ed, active])
  if (reviewing) {
    const track = focus?.track
    const hasTrack = !!track?.length || !!focus?.plans.length
    return <div className="canvas review-map">
      <div ref={box} className="map-surface" aria-label={t('history.track')} />
      {map && atlas && active && hasTrack && <Drawing map={map} atlas={atlas} focus={focus} layers={{ ...layers, history: true }}/>}
      {atlas && <div className="atlas-controls">
        <div className="atlas-anchor">
          <button className="atlas-title float" aria-expanded={menu === 'atlas'}
            onClick={() => setMenu(menu === 'atlas' ? undefined : 'atlas')}>
            <MapPinned size={16}/><b>{mapName(atlas.id)}</b><ChevronDown size={14}/>
          </button>
          {menu === 'atlas' && <div className="atlas-pop float">
            {home?.atlases.filter(a => a.id !== atlas.id).map(a => <button key={a.id}
              onClick={() => { setMenu(undefined); reviewMap(a.id) }}>
              <MapPinned size={15}/>{t('atlas.switch', { name: mapName(a.id) })}
            </button>)}
          </div>}
        </div>
        {!hasImage && <button className="grid-badge float" onClick={() => imageError ? retry(n => n + 1) : configure('map')}>
          {t(imageError ? 'map.imageRetry' : 'map.empty')}
        </button>}
      </div>}
      {hasTrack && <div className="map-top-right">
        <button className="float layer-toggle" aria-pressed={layers.coverage}
          title={t('layer.coverageHint')} onClick={() => setLayers({ ...layers, coverage: !layers.coverage })}>
          <Layers size={16}/>{t('layer.coverage')}
        </button>
      </div>}
      {focus && !hasTrack && <span className="review-notice float" role="status">
        {t(!focus.loaded ? 'common.loading' : focus.row.emptyMap ? 'history.emptyMap' : 'history.noTrack')}
      </span>}
      <div className="map-controls float">
        <IconButton icon={Expand} label={t('map.fit')} disabled={!map} onClick={() => { if (atlas && map) fitAtlas(map, atlas) }}/>
        <IconButton icon={Focus} label={t('history.fit')} disabled={!map || !hasTrack}
          onClick={() => { if (map && focus) fitTrack(map, focus, layers.coverage) }}/>
      </div>
      <div className="map-info"><span className="map-coords" ref={coords}>{t('common.empty')}</span></div>
    </div>
  }
  const cursor = marking || (ed && ed.tool !== 'pan')
  return <>
    <div className={'canvas' + (cursor ? ' picking' : '')}>
      <div ref={box} className="map-surface" aria-label={t('map.title')} />
      {map && atlas && active && <>
        {shiny ? <>
          <FarmShinyDrawing map={map} atlas={atlas} layers={layers} records={records}/>
          <DiscoveryPins map={map} items={shinyMarks} events={events} selected={discovery?.id}/>
          {card && discovery && !menu && shinyMarks.some(m => m.id === discovery.id) &&
            <PointCard key={discovery.id} map={map} card={card} items={shinyMarks} close={close} locate={locate}/>}
        </> : <>
        {ed?.picker ? <SpawnSites map={map} picker={ed.picker}/> :
          <Drawing map={map} atlas={atlas} route={route} plan={preview.drawingPlan} ed={ed} layers={layers} />}
        {!ed?.picker && !marking && <KiboSites passive={drawing} map={map} data={catalog} events={events} selected={site?.id}/>}
        {!ed && <PatrolDrawing hovered={hovered} map={map} atlas={atlas} layers={layers} route={route} selected={discovery?.id} events={events}/>}
        {!drawing && !marking && card && !menu && (!site || catalog.visible.includes(site)) &&
          (!discovery || layers[fromFarmShiny(discovery) ? 'farmShiny' : markerType(discovery)]) &&
          <PointCard key={card.item.id} map={map} card={card} items={today.marks.filter(m => !m.unlocated && !!m.farm === (page === 'farm'))} close={close} locate={locate}/>}
        </>}
        {!ed && liveVisible && <RouteTrack map={map} layers={layers} mapId={atlas.id} plugin={shiny ? 'farm_shiny' : page === 'farm' ? 'farm' : 'patrol'}/>}
        {taskActive && liveVisible && (!shiny || plugin === 'farm_shiny') && <LiveDrawing map={map} layers={layers} follow={follow} adaptive={autoFocus} />}
      </>}
      <div className="atlas-toolbar">
      <div className="atlas-controls">
        <div className="atlas-anchor">
          <button className="atlas-title float" aria-expanded={menu === 'atlas'}
            onClick={() => setMenu(menu === 'atlas' ? undefined : 'atlas')}>
            <MapPinned size={16} /><b>{t(atlas?.id === 'felis' ? 'atlas.felis' : 'atlas.sprout-valley')}</b><ChevronDown size={14} />
          </button>
          {menu === 'atlas' && <div className="atlas-pop float">
            {atlas && <small>{t('map.version', { version: atlas.version })}</small>}
            {atlas && <button disabled={taskActive || switching.busy} onClick={() =>
              switching.run(async () => { await selectMap(otherMap); setMenu(undefined) })}>
              <MapPinned size={15} />{t('atlas.switch', { name: t('atlas.' + otherMap) })}
            </button>}
            <button disabled={!atlas || !atHome || taskActive} onClick={() => {
              setMenu(undefined)
              if (atlas?.hasImage) showMapDialog('import')
              else configure('atlas')
            }}>
              <ImagePlus size={15} />{t(atlas?.hasImage ? 'atlas.replace' : 'atlas.import')}
            </button>
            <button onClick={() => { setMenu(undefined); configure('map') }}>
              <Settings2 size={15} />{t('map.imageSettings')}
            </button>
          </div>}
        </div>
        {atlas && !hasImage && !empty && <button className="float grid-badge" onClick={() => {
          if (imageError) retry(n => n + 1)
          else configure('atlas')
        }}><ImagePlus size={14} />{t(imageError ? 'map.imageRetry' : 'map.import')}</button>}
        {atlas && !ed && (shiny || !empty) && <DiscoveryFilters mapId={atlas.id} layers={layers} setLayers={setLayers} />}
      </div>
      <div className="map-top-right">
        {!ed && !shiny && taskActive && liveVisible && <MeasuredMark mark={setPosition}/>}
        {map && atlas && !ed && (shiny || page === 'farm') && <CooldownRings map={map} layers={layers} mapId={atlas.id} />}
        {!ed && !shiny && <IconButton className="float" icon={MapPinPlus} label={t('map.mark')} disabled={!map}
          active={marking} onClick={() => { setFollow(false); mark(!marking); setMenu(undefined) }} />}
        <button className="float layer-toggle" aria-expanded={menu === 'layers'}
          onClick={() => setMenu(menu === 'layers' ? undefined : 'layers')}>
          <Layers size={16} />{t('find.layers')}
        </button>
        {route?.points.length ? <IconButton className="float" icon={Focus} label={t('map.fitRoute')} disabled={!map}
          onClick={() => { if (map) { setFollow(false); fitPoints(map, route.points); setMenu(undefined) } }} /> : null}
        {onTogglePanel && <IconButton className="float" icon={panelOpen ? PanelRightClose : PanelRightOpen}
          label={t(panelOpen ? 'map.collapsePanel' : 'map.expandPanel')}
          onClick={() => { onTogglePanel(); setMenu(undefined) }} />}
        {menu === 'layers' && <LayerMenu shiny={shiny} layers={layers} set={setLayers} editing={editing} picking={!!ed?.picker} catalog={catalog} choose={view} />}
      </div>
      </div>
      {empty && <div className="atlas-empty">
        <span className="atlas-emblem"><MapPinned size={32} /></span>
        <h2>{t(imageError ? 'map.imageError' : 'map.empty')}</h2>
        <p>{t(atlas ? 'map.emptyHelp' : 'map.browserHelp')}</p>
        {atlas && <div className="h-stack">
          <button className="button primary" disabled={!atHome || taskActive} onClick={() => showMapDialog('download')}>{t('atlas.download')}</button>
          <button className="button" disabled={!atHome || taskActive} onClick={() => showMapDialog('import')}>
            <ImagePlus size={16} />{t('map.import')}
          </button>
          {imageError ? <button className="button" onClick={() => retry(n => n + 1)}>{t('map.imageRetry')}</button>
            : <button className="button" onClick={() => edit('')}>{t('map.toEditor')}</button>}
        </div>}
      </div>}
      <div className="map-controls float">
        <IconButton icon={Expand} label={t('map.fit')} disabled={!map}
          onClick={() => { if (atlas && map) { setFollow(false); fitAtlas(map, atlas); setMenu(undefined) } }} />
        {liveVisible && <IconButton icon={LocateFixed} label={t('map.locate')} active={follow}
          onClick={() => { setFollow(!follow); setMenu(undefined) }} />}
        {!shiny && <ExploreControls menu={menu} change={setMenu} atlas={atHome ? atlas : undefined}
          follow={() => setFollow(true)} />}
      </div>
      {ed && !ed.picker && <><EditTools ed={ed} /><EditHint ed={ed} /></>}
      {marking && <div className="edit-hint float">{t('map.markMode')}
        <button className="link" onClick={() => mark(false)}>{t('common.cancel')}</button>
      </div>}
      {atlas && <div className="map-info">
        {!shiny && active && liveVisible && <ExploreStatus />}
        <span className="map-coords" ref={coords} aria-label={t('map.position')}>{t('common.empty')}</span>
        {!ed?.picker && layers.path && <RouteLegend route={route} shiny={shiny}/>}
      </div>}
    </div>
    {position && atlas && <MarkDialog mapId={atlas.id} position={position} close={() => setPosition(undefined)} />}
  </>
}
