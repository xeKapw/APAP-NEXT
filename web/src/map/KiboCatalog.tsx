import { useRelief } from './TerrainMap'
import { heightAt } from './relief'
import { useEffect, useMemo, useRef, useState } from 'react'
import type { Map as LeafletMap } from 'leaflet'
import { Crosshair, Search } from 'lucide-react'
import { desktop, request } from '../bridge'
import { localImage, type KiboCatalog, type KiboSite, type KiboSpecies } from '../kibo'
import { message, pointLabel, t } from '../text'
import { IconButton } from '../ui'
import { pin, useGroup } from './Drawing'
import { bindPoint, type PointEvents } from './pointEvents'
import './kibo.css'

export function Portrait({ item }: { item: KiboSpecies }) {
  const url = localImage(item.portrait)
  const [bad, setBad] = useState<string>()
  return <span className="kibo-portrait">{url && url !== bad
    ? <img src={url} alt={item.name} loading="lazy" onError={() => setBad(url)}/>
    : item.name?.slice(0, 1) || '?'}</span>
}

const kinds = ['special', 'egg', 'boss', 'tp'] as const
const none: KiboSite[] = []

export function useKibo(mapId?: string, field?: ReturnType<typeof useRelief>) {
  const terrain = useRelief()
  const relief = field ?? terrain
  const [catalog, setCatalog] = useState<KiboCatalog>()
  const [failure, setFailure] = useState('')
  const [version, setVersion] = useState(0)
  const [layers, setLayers] = useState({ special: true, egg: true, boss: true, tp: true })
  const [selected, setSelected] = useState<string[]>([])
  const [only, isolate] = useState(false)
  useEffect(() => {
    if (!desktop || !mapId) return
    let live = true
    setFailure('')
    request('kiboCatalog', { mapId }).then(data => {
      if (live && data.mapId === mapId) setCatalog(data)
    }, reason => { if (live) setFailure(message(reason)) })
    return () => { live = false }
  }, [mapId, version])

  const sites = useMemo(() => {
    const base = catalog?.mapId === mapId ? catalog?.sites ?? none : none
    if (!relief || !mapId) return base
    return [...base.map(site => ({ ...site, z: heightAt(site, relief), tier: relief.tiers[site.id] })), ...relief.teleports]
  }, [catalog, mapId, relief])
  const species = useMemo(() => {
    const byId = new Map<string, KiboSpecies>()
    for (const site of sites) for (const item of site.species) byId.set(item.id, item)
    return [...byId.values()].sort((a, b) => (a.number ?? Infinity) - (b.number ?? Infinity)
      || a.name.localeCompare(b.name, 'zh-CN'))
  }, [sites])
  const chosen = useMemo(() => new Set(selected), [selected])
  const visible = useMemo(() => sites.filter(site => layers[site.kind] &&
    (!only || !chosen.size || site.species.some(item => chosen.has(item.id)))), [sites, layers, chosen, only])
  function toggle(kind: KiboSite['kind']) { setLayers(prev => ({ ...prev, [kind]: !prev[kind] })) }
  function pick(ids: string[], on: boolean) {
    setSelected(prev => on ? [...new Set([...prev, ...ids])] : prev.filter(id => !ids.includes(id)))
    if (on) setLayers(prev => ({ ...prev, special: true }))
  }
  return { sites, species, chosen, visible, only, isolate, layers, toggle, pick, failure,
    ready: !!catalog && catalog.mapId === mapId, retry: () => setVersion(n => n + 1) }
}
export type CatalogState = ReturnType<typeof useKibo>

export function KiboLayers({ data, locate }: { data: CatalogState; locate: (site: KiboSite) => void }) {
  const [search, setSearch] = useState('')
  const { sites, species, chosen, only, isolate, layers, toggle, pick } = data
  const query = search.trim().toLowerCase()
  const matches = species.filter(s =>
    [s.name, s.number?.toString().padStart(3, '0'), s.id].some(key => key?.toLowerCase().includes(query)))
  const all = matches.length > 0 && matches.every(item => chosen.has(item.id))
  function find(item: KiboSpecies) {
    const site = sites.find(s => s.species.some(other => other.id === item.id))
    if (!site) return
    if (!layers[site.kind]) toggle(site.kind)
    pick([item.id], true)
    locate(site)
  }
  return <div className="kibo-layers">
    <h3>{t('kibo.catalog')}</h3>
    {data.failure ? <button className="link" onClick={data.retry}>{data.failure} · {t('common.retry')}</button>
      : !sites.length ? <small>{t(data.ready ? 'kibo.noSites' : 'common.loading')}</small> : <>
        {kinds.map(kind => <label key={kind} className="check">
          <input type="checkbox" checked={layers[kind]} onChange={() => toggle(kind)} />
          <i className={'site-symbol ' + kind}/><span className="fill">{t('kibo.' + kind)}</span>
          <small>{sites.filter(s => s.kind === kind).length}</small>
        </label>)}
        {layers.boss && <div className="boss-key">{(['world', 'elite', 'minor'] as const).map(tier =>
          <span key={tier}><i className={'site-symbol boss ' + tier}/>{t(tier === 'world' ? 'kibo.worldBoss' : 'kibo.' + tier)}</span>)}</div>}
        <details>
          <summary>{t('kibo.filter')}<small>{t('kibo.activeSearch', { n: chosen.size })}</small></summary>
          <small>{t('kibo.showIcons')}</small>
          <label className="kibo-search"><Search size={15}/>
            <input value={search} placeholder={t('kibo.search')} aria-label={t('kibo.search')}
              onChange={e => setSearch(e.target.value)}/>
          </label>
          <div className="caption">
            <label className="check"><input type="checkbox" checked={only} onChange={e => isolate(e.target.checked)}/>
              {t('kibo.only')}</label>
            <button className="link" disabled={!matches.length} onClick={() => pick(matches.map(s => s.id), !all)}>
              {t(all ? 'common.clear' : 'common.selectAll')}</button>
          </div>
          <div className="kibo-choices">{matches.length ? matches.map(item =>
            <div className="kibo-choice" key={item.id}>
              <label className="check fill">
                <input type="checkbox" checked={chosen.has(item.id)} onChange={e => pick([item.id], e.target.checked)}/>
                <Portrait item={item}/><span className="line">{item.name}</span>
                {item.number != null && <small>#{item.number}</small>}
              </label>
              <IconButton icon={Crosshair} label={t('kibo.pick') + ' · ' + item.name} onClick={() => find(item)}/>
            </div>) : <small>{t('kibo.noSpecies')}</small>}</div>
          {!!chosen.size && <button className="link" onClick={() => pick([...chosen], false)}>{t('kibo.clear')}</button>}
        </details>
      </>}
  </div>
}

export function siteClass(site: KiboSite) {
  return 'site-symbol ' + site.kind + (site.tier ? ' ' + site.tier : '')
}

export function siteGlyph(site: KiboSite, chosen?: Set<string>) {
  const species = site.species.find(item => chosen?.has(item.id))
  const node = document.createElement('i')
  node.className = siteClass(site)
  if (species) {
    node.classList.add('with-portrait')
    node.textContent = species.name.slice(0, 1)
    const url = localImage(species.portrait)
    if (url) {
      const img = document.createElement('img')
      img.alt = species.name
      img.onload = () => node.replaceChildren(img)
      img.src = url
    }
  }
  return node
}

export function KiboSites({ map, data, events, selected, passive = false }: {
  map: LeafletMap; data: CatalogState; events: PointEvents; selected?: string; passive?: boolean
}) {
  const group = useGroup(map)
  const action = useRef(events)
  action.current = events
  const nodes = useRef(new Map<string, HTMLElement>())
  useEffect(() => {
    for (const site of data.visible) {
      const node = siteGlyph(site, data.chosen)
      const names = [...new Set(site.species.map(s => s.name))]
      const label = [site.category, names.length ? names.join('、') : site.label, pointLabel(site)].filter(Boolean).join(' · ')
      const marker = pin(group, site, node, '', {
        zIndexOffset: site.kind === 'tp' ? -800 : site.kind === 'boss' ? -950 : -1200, interactive: !passive, keyboard: false, bubblingMouseEvents: false, riseOnHover: !passive,
      }, node.classList.contains('with-portrait') ? 26 : site.kind === 'tp' ? 16 : site.kind === 'boss' ? site.tier === 'minor' ? 12 : 15 : 10)
      nodes.current.set(site.id, node)
      if (!passive) bindPoint(marker, site, label, action)
    }
    return () => { nodes.current.clear(); group.clearLayers() }
  }, [group, data.visible, data.chosen, passive])
  useEffect(() => {
    const node = selected ? nodes.current.get(selected) : undefined
    node?.classList.add('picked-site')
    return () => node?.classList.remove('picked-site')
  }, [data.visible, selected, passive])
  return null
}
