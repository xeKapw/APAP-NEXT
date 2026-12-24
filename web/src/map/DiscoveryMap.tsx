import { TerrainMap, useRelief } from './TerrainMap'
import type { Relief } from './relief'
import { useEffect, useMemo, useRef, useState } from 'react'
import type L from 'leaflet'
import { LocationIndicator } from './LocationIndicator'
import {
  ChevronDown, Expand, Focus, Layers, LocateFixed, MapPinned,
  MapPinPlus, PanelRightClose, PanelRightOpen, RefreshCw, Search, Trash2,
} from 'lucide-react'
import { useActive, useRunningMap, useSnapshot } from '../bridge'
import type { Atlas, Discovery, Point } from '../model'
import { mapName, pointLabel, t, time } from '../text'
import { Blank, IconButton, notify, Segments, useAction } from '../ui'
import { useWorkspace } from '../workspace'
import { boundsOf, defaults, fitAtlas, fitPoints, latLng, LiveDrawing } from './Drawing'
import { categories, DiscoveryIcon, FarmDiscoveryIcon, fromFarmShiny, markerType, type Category } from './DiscoveryIcon'
import { DiscoveryPins } from './DiscoveryPins'
import { MarkDialog } from './MapCanvas'
import { displayPoint, type KiboSite } from '../kibo'
import { KiboLayers, KiboSites, useKibo } from './KiboCatalog'
import { DiscoveryDetail } from './KiboDetail'
import { PointCard, ReviewButtons, usePointCard } from './PointCard'
import { useAtlasMap } from './useAtlasMap'
import './discovery.css'

const sources = [{ key: 'patrol', title: t('find.patrol') }, { key: 'farm', title: t('find.farm') }] as const
const scopes = [{ key: 'today', title: t('map.today') }, { key: 'all', title: t('history.all') }] as const
const reviews = ['all', 'pending', 'caught', 'falsePositive'] as const
type ReviewFilter = typeof reviews[number]
function status(item: Discovery) { return item.review || 'pending' }
const options = { special: true, egg: true, suspect: true, farmShiny: true, manual: true, image: true, player: true }
const locatorLayers = { ...defaults, coverage: false, prediction: false, measured: false, rejoin: false, target: false }
type CategoryFilter = 'all' | Category
const filterTabs: readonly CategoryFilter[] = ['all', ...categories]

function itemSubtitle(item: Discovery, kind: Category, relief: Relief, allDates: boolean) {
  const parts = [time(item.time, allDates), item.unlocated ? t('find.noFix') : pointLabel(displayPoint(item), relief)]
  if (!item.unlocated && (kind === 'suspect' || item.counts?.key === 'discovery.estimate')) parts.splice(1, 0, t('find.estimate'))
  if (kind === 'manual') {
    const note = item.detail.trim()
    if (note) parts.push(note.slice(0, 55))
  } else if (fromFarmShiny(item)) {
    parts.push(t('kibo.farmSource'))
  } else if (item.counts) {
    const total = item.counts.mini + item.counts.world
    if (total > 0) parts.push(t('find.observations', { n: total }))
  }
  return parts.join(' · ')
}

function PlayerLocator({ map, follow, set }: { map: L.Map; follow: boolean; set: (value: boolean) => void }) {
  const pose = useSnapshot()?.pose
  return <IconButton label={t('map.locate')} icon={LocateFixed} active={follow} disabled={!pose && !follow}
    onClick={() => {
      if (!follow && pose) map.setView(latLng(pose), Math.max(1, map.getZoom()), { animate: false })
      set(!follow)
    }} />
}

function MapView({ atlas, switchTo, source, setSource }: {
  atlas: Atlas; switchTo: (id: string) => void; source: 'patrol' | 'farm'; setSource: (next: 'patrol' | 'farm') => void
}) {
  const { home, discoveryTarget, today, allDates, setAllDates, configure, deleteMark } = useWorkspace()
  const relief = useRelief()
  const active = useActive()
  const liveMap = useRunningMap()
  const deleting = useAction()
  const shownKinds = categories.filter(kind => source !== 'farm' || kind !== 'manual')
  const [layers, setLayers] = useState(options)
  const [category, setCategory] = useState<CategoryFilter>('all')
  const [menu, setMenu] = useState(false)
  const [panel, open] = useState(true)
  const [selected, select] = useState<number>()
  const [details, expand] = useState<number>()
  const [review, setReview] = useState<ReviewFilter>('pending')
  const catalog = useKibo(atlas.id)
  const [marking, mark] = useState(false)
  const [position, setPosition] = useState<Point>()
  const [query, search] = useState('')
  const [target, setTarget] = useState<Point>()
  const rowRefs = useRef(new Map<number, HTMLElement>())
  const { map, box, coords, click, imageError, retry, follow, setFollow } = useAtlasMap(atlas, layers.image)
  const { card, close: closeCard, events } = usePointCard(map, item => choose(item, true), () => {
    setMenu(false)
    setFollow(false)
  })
  const site = card && !('position' in card.item) ? card.item : undefined
  const showPlayer = active && liveMap === atlas.id && layers.player
  const data = allDates ? today.archive : today.marks
  const ready = today.ready && !!data
  const local = useMemo(() => data?.filter(item => item.mapId === atlas.id && !!item.farm === (source === 'farm')) ?? [], [data, atlas.id, source])
  // 后端已经按自然日和目标证据合并。图层仅过滤，不再根据屏幕距离合并相邻目标。
  const visible = useMemo(() => local.filter(item => !item.unlocated && layers[markerType(item)] &&
    (!fromFarmShiny(item) || layers.farmShiny)), [local, layers])
  const byKind = useMemo(() => category === 'all'
    ? local
    : local.filter(item => markerType(item) === category), [local, category])
  const byReview = useMemo(() => review === 'all' ? local : local.filter(item => status(item) === review), [local, review])
  const listed = category === 'all' ? byReview : byReview.filter(item => markerType(item) === category)
  const current = useMemo(() => local.find(item => item.id === selected), [local, selected])

  function center(point: Point) {
    setFollow(false)
    const detailZoom = current?.habitat && point === current.position ? 4 : 2
    map?.setView(latLng(point), Math.max(detailZoom, map.getZoom()), { animate: false })
  }
  function focusItem(item: Discovery) {
    if (!map || item.unlocated) return
    const point = displayPoint(item)
    let nearest = Infinity
    for (const other of visible) {
      if (item.id === other.id) continue
      const neighbor = displayPoint(other)
      const spacing = Math.hypot(point.x - neighbor.x, point.y - neighbor.y)
      if (spacing > 0) nearest = Math.min(nearest, spacing)
    }
    // 保留真实坐标。选中重叠图标时，放大到最近两个标记可以分别点选的级别。
    const zoom = Math.min(map.getMaxZoom(), Math.ceil(Math.log2(42 / nearest) * 4) / 4)
    setFollow(false)
    map.setView(latLng(point), Math.max(2, zoom, map.getZoom()), { animate: false })
  }
  function chooseSite(item: KiboSite) {
    select(undefined)
    mark(false)
    setTarget(undefined)
    center(item)
    events.open(item)
  }
  function locate(point: Point) {
    setTarget(point)
    center(point)
  }
  function choose(item: Discovery, fromMap = false) {
    const kind = markerType(item)
    closeCard()
    select(item.id)
    expand(fromMap ? undefined : item.id)
    if (fromMap && review !== 'all') setReview(status(item))
    open(true)
    setMenu(false)
    mark(false)
    setTarget(undefined)
    if (!layers[kind]) setLayers(prev => ({ ...prev, [kind]: true }))
    if (fromMap && selected === item.id) rowRefs.current.get(item.id)?.scrollIntoView({ block: 'start' })
    if (fromMap && category !== 'all' && category !== kind) setCategory('all')
    focusItem(item)
  }
  function toggleRow(item: Discovery) {
    if (selected === item.id && details === item.id) {
      expand(undefined)
      setTarget(undefined)
    } else {
      choose(item)
    }
  }
  function fit() {
    if (!map) return
    setFollow(false)
    fitAtlas(map, atlas)
  }
  function fitResults() {
    if (!map || !visible.length) return
    setFollow(false)
    fitPoints(map, visible.map(displayPoint))
  }
  function searchPoint() {
    const nums = query.trim().split(/\s*[,，]\s*|\s+/).filter(Boolean).map(Number)
    const point = { x: nums[0], y: nums[1] }
    if ((nums.length !== 2 && nums.length !== 3) || !nums.every(Number.isFinite) || !boundsOf(atlas).contains(latLng(point))) {
      notify(t('find.invalid'))
      return
    }
    setTarget(point)
    closeCard()
    select(undefined)
    setMenu(false)
    center(point)
  }
  function toggle(key: keyof typeof options) {
    closeCard()
    if (current && key === markerType(current)) select(undefined)
    setLayers(prev => ({ ...prev, [key]: !prev[key] }))
  }
  function selectCategory(next: CategoryFilter) {
    setCategory(next)
    if (next !== 'all' && !layers[next]) {
      setLayers(prev => ({ ...prev, [next]: true }))
    }
    if (next !== 'all' && current && markerType(current) !== next) {
      select(undefined)
      setTarget(undefined)
    }
  }
  function switchScope(key: 'today' | 'all') {
    if ((key === 'all') === allDates) return
    setAllDates(key === 'all')
    select(undefined)
    closeCard()
    setTarget(undefined)
  }
  function count(kind: CategoryFilter, rows = local) {
    if (!ready) return '—'
    return kind === 'all' ? rows.length : rows.filter(item => markerType(item) === kind).length
  }
  function removeManual(item: Discovery) {
    void deleting.run(async () => {
      if (await deleteMark(item.id)) {
        notify(t('map.markDeleted'))
        if (selected === item.id) {
          select(undefined)
          setTarget(undefined)
        }
      }
    })
  }
  click.current = point => {
    closeCard()
    setMenu(false)
    if (marking && boundsOf(atlas).contains(latLng(point))) { mark(false); setPosition(point) }
  }
  useEffect(() => {
    if (!map) return
    const item = discoveryTarget.mark
    if (item && item.mapId === atlas.id && !!item.farm === (source === 'farm')) choose(visible.find(m => m.id === item.id) ?? item, true)
    else fit()
  }, [map, discoveryTarget])
  useEffect(() => {
    if (!showPlayer) setFollow(false)
  }, [showPlayer, setFollow])
  useEffect(() => {
    if (!panel || selected == null) return
    const row = rowRefs.current.get(selected)
    if (!row) return
    row.scrollIntoView({ block: 'start', behavior: 'instant' })
    // End-of-list items gain scroll space after the evidence loads.
    const observer = new ResizeObserver(() => {
      if (!row.querySelector('.kibo-evidence')) return
      row.scrollIntoView({ block: 'start', behavior: 'instant' })
      observer.disconnect()
    })
    observer.observe(row)
    return () => observer.disconnect()
  }, [panel, selected, details, category, review, listed.length, discoveryTarget])
  useEffect(() => {
    if (current && review !== 'all' && status(current) !== review) {
      select(undefined)
      setTarget(undefined)
    }
  }, [current, review])
  useEffect(() => { if (menu || marking) closeCard() }, [menu, marking])
  useEffect(() => {
    function close(e: KeyboardEvent) {
      if (e.key !== 'Escape' || position) return
      if (menu) setMenu(false)
      else if (marking) mark(false)
      else if (card) closeCard()
      else if (selected != null || target) { select(undefined); setTarget(undefined) }
      else open(false)
    }
    window.addEventListener('keydown', close)
    return () => window.removeEventListener('keydown', close)
  }, [menu, position, marking, card, selected, target])

  return <div className="discoveries">
    <section className={'canvas findings-map' + (marking ? ' picking' : '')}>
      <div className="map-surface" ref={box} aria-label={t('nav.discover')} />
      {map && <>
        {!marking && <KiboSites map={map} data={catalog} selected={site?.id} events={events}/>}
        <LocationIndicator map={map} target={target} item={current?.unlocated ? undefined : current}/>
        {!marking && <DiscoveryPins map={map} items={visible} selected={selected} events={events} />}
        {card && !menu && !marking && (!site || catalog.visible.includes(site)) &&
          <PointCard key={card.item.id} map={map} card={card} items={visible} close={closeCard} locate={center}/>}
        {showPlayer && <LiveDrawing map={map} layers={locatorLayers} follow={follow} />}
      </>}
      <div className="findings-toolbar">
        <label className="float findings-atlas">
          <MapPinned size={16}/>
          <select aria-label={t('atlas.title')} value={atlas.id} onChange={e => switchTo(e.target.value)}>
            {(home?.atlases ?? [atlas]).map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
          </select>
        </label>
        <form className="float finding-search" onSubmit={e => { e.preventDefault(); searchPoint() }}>
          <input aria-label={t('find.search')} placeholder={t('find.search')} value={query}
            onChange={e => search(e.target.value)} />
          <IconButton icon={Search} label={t('find.locate')} onClick={searchPoint} />
        </form>
        <div className="fill" />
        {source === 'patrol' && <IconButton icon={MapPinPlus} className="float" label={t('map.mark')} active={marking}
          onClick={() => { mark(!marking); setMenu(false) }} />}
        <button className="float layer-toggle" aria-expanded={menu} onClick={() => setMenu(!menu)}>
          <Layers size={16}/>{t('find.layers')}
        </button>
        <IconButton icon={panel ? PanelRightClose : PanelRightOpen} className="float"
          label={t(panel ? 'find.collapse' : 'find.expand')} onClick={() => { open(!panel); setMenu(false) }} />
        {menu && <div className="layer-menu with-kibo float">
          <h3>{t('map.layers')}</h3>
          {([...shownKinds, 'image', 'player'] as const).map(kind =>
            <label key={kind} className="check"><input type="checkbox" checked={layers[kind]} onChange={() => toggle(kind)} />
              {kind === 'image' || kind === 'player' ? t(kind === 'image' ? 'layer.image' : 'map.player') :
                <><DiscoveryIcon kind={kind}/>{t('discovery.' + kind)}</>}</label>)}
          <KiboLayers data={catalog} locate={chooseSite}/>
        </div>}
      </div>
      <div className="findings-filters">
        <Segments label={t('history.scope')} value={allDates ? 'all' : 'today'} items={scopes} onChange={switchScope} />
        <div className="finding-chips float">
          {shownKinds.map(kind => <button type="button" key={kind} className={kind} onClick={() => toggle(kind)}
            aria-label={t('discovery.' + kind)} title={t('discovery.' + kind)} aria-pressed={layers[kind]}>
            <DiscoveryIcon kind={kind}/><span>{t('discovery.' + kind)}</span><b>{count(kind)}</b>
          </button>)}
          <button type="button" className="farmShiny" onClick={() => toggle('farmShiny')} aria-label={t('layer.farmShiny')}
            title={t('layer.farmShiny')} aria-pressed={layers.farmShiny}>
            <FarmDiscoveryIcon/><span>{t('layer.farmShiny')}</span><b>{ready ? local.filter(item => fromFarmShiny(item)).length : '—'}</b>
          </button>
        </div>
        <IconButton icon={RefreshCw} className="float" label={t('common.refresh')} onClick={today.refresh} />
      </div>
      {(!atlas.hasImage || imageError) && <button className="float findings-warning"
        onClick={() => imageError ? retry(n => n + 1) : configure('map')}>
        {t(imageError ? 'map.imageRetry' : 'map.empty')}
      </button>}
      <div className="map-info">
        <span className="map-coords" ref={coords} aria-label={t('map.position')}>{t('common.empty')}</span>
      </div>
      <div className="map-controls float">
        <IconButton icon={Expand} label={t('map.fit')} onClick={fit}/>
        <IconButton icon={Focus} label={t('find.fit')} disabled={!visible.length} onClick={fitResults}/>
        {map && showPlayer && <PlayerLocator map={map} follow={follow} set={setFollow}/>}
      </div>
      {marking ? <div className="edit-hint float">{t('map.markMode')}
        <button className="link" onClick={() => mark(false)}>{t('common.cancel')}</button>
      </div> : (today.error || !ready || !visible.length) && <span className="findings-empty float" role="status">
        {today.error || t(!ready ? 'common.loading' : local.length ? local.every(i => i.unlocated) ? 'find.listOnly' : 'find.hidden' : allDates ? 'history.emptyDiscoveries' : 'history.emptyToday')}
      </span>}
    </section>
    {panel && <aside className="findings-panel">
      <div className="findings-panel-head">
        <div className="caption">
          <Segments label={t('find.list')} items={sources} value={source} onChange={value => {
            if (source === value) return
            closeCard()
            setSource(value)
            setCategory('all')
            select(undefined)
            setTarget(undefined)
            mark(false)
          }}/>
        </div>
        <div className="findings-panel-controls">
          <Segments label={t('history.scope')} value={allDates ? 'all' : 'today'} items={scopes} onChange={switchScope} />
          <Segments label={t('find.reviewStatus')} value={review} onChange={setReview}
            items={reviews.map(key => ({
              key, title: t(key === 'all' ? 'history.all' : 'find.' + key) + ' ' +
                (key === 'all' ? byKind.length : byKind.filter(item => status(item) === key).length),
            }))}/>
          <div className="finding-category-tabs" role="tablist" aria-label={t('find.category')}>
            {filterTabs.filter(tab => source !== 'farm' || tab !== 'manual').map(tab => <button key={tab} type="button" role="tab" aria-selected={category === tab}
              className={tab} onClick={() => selectCategory(tab)}>
              {tab !== 'all' && <DiscoveryIcon kind={tab} />}
              <span>{t(tab === 'all' ? 'history.all' : 'discovery.' + tab)}</span>
              <b>{count(tab, byReview)}</b>
            </button>)}
          </div>
        </div>
      </div>
      <div className="findings-panel-body">
        {!ready ? <small className="findings-panel-status">{t('common.loading')}</small> :
          listed.length ? <div className="finding-list" role="list">
            {listed.map(item => {
              const kind = markerType(item)
              const highlighted = selected === item.id
              const expanded = highlighted && details === item.id
              const title = item.encounter ? t(item.review ? 'find.reviewedAlert' : 'find.alert') : item.habitat?.label ? t(item.kind) + ' · ' + item.habitat.label : t(item.kind)
              return <div key={item.id} role="listitem"
                className={'finding-item' + (highlighted ? ' highlighted' : '') + (expanded ? ' expanded' : '')}
                ref={node => {
                  if (node) rowRefs.current.set(item.id, node)
                  else rowRefs.current.delete(item.id)
                }}>
                <div className="finding-row-bar">
                  <button type="button" className="finding-row" aria-expanded={expanded}
                    onClick={() => toggleRow(item)}>
                    <DiscoveryIcon kind={kind} />
                    <div className="finding-row-text">
                      <strong className="line">{title}</strong>
                      {item.eggThief && <small className="egg-source">{t('find.eggThief')}</small>}
                      <small className="line">{itemSubtitle(item, kind, relief, allDates)}</small>
                    </div>
                    <ChevronDown size={15} className="finding-row-chevron" />
                  </button>
                  {kind === 'manual' && <IconButton icon={Trash2} className="danger finding-row-delete"
                    label={t('map.deleteMark')} disabled={deleting.busy}
                    onClick={e => { e.stopPropagation(); removeManual(item) }} />}
                </div>
                {kind !== 'manual' && <ReviewButtons item={item}/>}
                {expanded && <div className="finding-item-body">
                  <DiscoveryDetail item={item}
                    center={() => { setTarget(undefined); focusItem(item) }}
                    locate={locate}
                    onDeleted={() => { select(undefined); setTarget(undefined) }} />
                </div>}
              </div>
            })}
          </div> :
          <Blank icon={MapPinned}
            title={t(local.length ? 'find.emptyReview' : allDates ? 'history.emptyDiscoveries' : 'history.emptyToday')}
            text={!local.length && allDates ? t('history.emptyDiscoveriesInfo') : undefined} />}
      </div>
    </aside>}
    {position && <MarkDialog position={position} close={() => setPosition(undefined)} mapId={atlas.id} />}
  </div>
}

export default function DiscoveryMap() {
  const { home, discoveryTarget } = useWorkspace()
  const liveMap = useRunningMap()
  const [source, setSource] = useState(discoveryTarget.group ?? 'patrol')
  useEffect(() => { setSource(discoveryTarget.group ?? 'patrol') }, [discoveryTarget])
  const [id, setMap] = useState(() => discoveryTarget.mapId || liveMap || home?.atlas.id)
  useEffect(() => { if (discoveryTarget.mapId) setMap(discoveryTarget.mapId) }, [discoveryTarget])
  const atlas = home?.atlases?.find(a => a.id === id) ?? home?.atlas
  if (!atlas) return <Blank icon={MapPinned} title={t('map.empty')} text={t('map.browserHelp')} />
  return <TerrainMap atlas={atlas}><MapView key={atlas.id + '/' + atlas.revision} atlas={atlas} switchTo={setMap} source={source} setSource={setSource}/></TerrainMap>
}
