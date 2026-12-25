import { useEffect, useMemo, useState } from 'react'
import { Eye, EyeOff, FileInput, Focus, FolderInput, History, PencilLine, Play, Plus, RotateCcw, Search, Settings2, Square, Swords, Waypoints, X } from 'lucide-react'
import { desktop, request, useActive, useSnapshot, useTaskActive } from '../bridge'
import { DragHandle } from '../DragHandle'
import type { FoundEvents } from '../FarmShinyRecords'
import { Progress, StateTag } from '../Jobs'
import type { Atlas, Job, Route, Point } from '../model'
import { farmStops, routesFor } from '../routes'
import { mapName, t } from '../text'
import { Blank, Dialog, IconButton, notify, useAction } from '../ui'
import { groundDraft } from '../workflowPlan'
import { emergencyStop, useWorkspace } from '../workspace'
import { FIT_FARM_SHINY } from './FarmShinyDrawing'
import { FarmDetails } from './FarmShinyPanel'
import { FarmSettings, groundKey, readGround } from './FarmSettings'
import { sortedRoutes } from './routeOrder'
import './patrol.css'
import './farmPanel.css'

type Popup = 'axis' | 'general' | 'records' | 'details' | 'logs'
export function FarmPanel({ atlas, route: loaded, records, locate, hover }: { hover: (id: string) => void; locate: (point: Point) => void; atlas?: Atlas; route?: Route; records: FoundEvents }) {
  const { home, page, go, farmShiny, selected, setSelected, requestRouteFocus, edit, start, enqueue, starting,
    switchingMap, selectMap, refreshRoutes } = useWorkspace()
  const { loop, checked, order, hidden, toggle: check } = farmShiny
  const active = useTaskActive()
  const mapLocked = useActive()
  const live = useSnapshot()
  const { busy, run } = useAction()
  const [ground, save] = useState(readGround)
  const [query, search] = useState('')
  const [filter, setFilter] = useState('')
  const [only, showOnly] = useState(false)
  const [popup, open] = useState<Popup>()
  const batch = page === 'farm_shiny'
  const map = atlas?.id
  const locked = busy || active || starting || switchingMap
  const current = live?.plugin === page && live.state !== 'idle' ? live : undefined
  const running = !!current && active
  const lines = batch ? farmShiny.routes : routesFor(home?.routes, 'farm')
  const here = useMemo(() => lines.filter(row => row.mapId === map), [lines, map])
  const custom = useMemo(() => batch && sortedRoutes(here).some((row, i) => row.id !== here[i].id), [batch, here])
  const protect = loop.settings?.findAction !== 'off'
  const held = new Set(records.events.filter(event => !event.state).map(event => event.line))
  const rank = new Map(order.map((id, i) => [id, i + 1]))
  const showing = running ? current.activeLine || current.routeId || selected :
    batch && (hidden.includes(selected) || !here.some(row => row.id === selected)) ? checked.find(row => row.mapId === map && !hidden.includes(row.id))?.id ?? selected : selected
  const summary = here.find(row => row.id === showing)
  const route = summary && loaded?.id === showing ? loaded : undefined
  const match = query.trim().toLowerCase()
  const visible = here.filter(row => (!filter || row.source === filter) &&
    (!only || rank.has(row.id)) && (row.name + row.id).toLowerCase().includes(match))
  const runnable = visible.filter(row => !row.previewOnly).map(row => row.id)
  const remote = checked.filter(row => row.mapId !== map).map(row => row.id)
  const all = !!runnable.length && runnable.every(id => rank.has(id))
  const over = batch && order.length > 256 && farmShiny.jobs().some(job => job.lines!.length > 256)
  const draft = groundDraft(ground, route?.farmOptions)
  const disabled = locked || over || (batch ? !order.length : !route || summary?.previewOnly !== false)
  const stops = route && batch ? farmStops(route) : []
  const info = !route ? '' : !batch ? t('farm.summary', { n: route.points.length, count: route.points.filter(p => p.station).length })
    : route.purpose !== 'farm_shiny' ? t('mixed.info', { points: route.points.length,
      normal: stops.filter(p => p.station?.combat !== 's').length, shiny: stops.filter(p => p.station?.combat === 's').length })
    : t('farmShiny.lineInfo', { stops: stops.length, passes: route.points.slice(1).filter(point => point.kind === 'pass').length })
  function clearSearch() { search(''); setFilter(''); showOnly(false) }
  useEffect(clearSearch, [map, page, active])
  useEffect(() => {
    if (!running || !showing) return
    document.querySelector('.farm-panel [aria-current="true"]')?.scrollIntoView({ block: 'nearest' })
  }, [running, showing])
  useEffect(() => { open(undefined) }, [page, active])
  function close() { open(undefined) }
  async function importLine() {
    const next = await request('importRoute', batch ? { purpose: 'farm_shiny' } : {})
    if (!next) return
    await refreshRoutes(next.id)
    if (next.mapId !== map) await selectMap(next.mapId)
    setSelected(next.id)
    clearSearch()
    notify(t('editor.imported'))
  }
  function jobs(): Job[] {
    return batch ? farmShiny.jobs() : [{ plugin: 'farm', category: 'daily', routeId: selected, rounds: draft.rounds || 1,
      resume: false, deathRetryCount: draft.deathRetryCount, smart: draft.smart, axis: draft.axis, delay: draft.delay,
      cooldown: draft.cooldown, dwell: draft.dwell, soft: draft.soft, collect: draft.collect ?? true,
      fightSeconds: draft.seconds, farmSettings: loop.settings }]
  }
  const importButton = <IconButton icon={FileInput} label={t('editor.import')} disabled={!desktop || locked} onClick={() => run(importLine)} />
  return <aside className="inspector patrol-panel farm-panel">
    <div className="patrol-top">
      <div className="caption"><h2>{t('farm.runTitle')}</h2>
        <div className="actions">
          {batch && <button className="link" disabled={locked || !home} onClick={() => edit('', true)}>
            <Waypoints size={15}/>{t('editor.pickSpawns')}</button>}
          {batch && <IconButton icon={Focus} label={t('farmShiny.showAll')} disabled={!here.length}
            onClick={() => window.dispatchEvent(new Event(FIT_FARM_SHINY))}/>}
          {custom && <IconButton icon={RotateCcw} label={t('patrol.restoreOrder')} disabled={locked}
            onClick={() => map && farmShiny.resetOrder(map)}/>}
          {importButton}
          <IconButton icon={Plus} label={t('editor.create')} disabled={locked || !home} onClick={() => edit('')}/>
          <IconButton icon={PencilLine} label={t('editor.open')} disabled={locked || !summary} onClick={() => edit(showing)}/>
        </div>
      </div>
      {!!home?.atlases.length && <div className="segments patrol-maps" role="group" aria-label={t('atlas.title')}>
        {home.atlases.map(a => <button key={a.id} aria-pressed={a.id === map} disabled={mapLocked || busy || starting || switchingMap}
          onClick={() => run(() => selectMap(a.id))}>{mapName(a.id)}
          <b>{(batch ? checked : lines).filter(row => row.mapId === a.id).length}</b>
        </button>)}
      </div>}
      {running ? <div className="patrol-live">
        <div className="caption"><StateTag snapshot={current}/><span className="line fill">{!current.status.startsWith('nav.returnManual') && t(current.status)}</span>
          <button className="link" onClick={() => open('logs')}>{t('task.events')}</button></div>
        <Progress data={current}/>
      </div> : <div className="patrol-filter">
        <label><Search size={14}/><input value={query} aria-label={t('patrol.search')} placeholder={t('patrol.search')}
          onChange={e => search(e.target.value)}/>
          {query && <IconButton icon={X} label={t('common.clear')} onClick={() => search('')}/>}</label>
        <select value={filter} aria-label={t('patrol.group')} onChange={e => setFilter(e.target.value)}>
          <option value="">{t('patrol.all')}</option>
          {[...new Set(here.map(row => row.source))].map(key => <option value={key} key={key}>{t('task.' + key)}</option>)}
        </select>
      </div>}
      <div className="patrol-selection">
        {batch ? <>
          <label className="check"><input type="checkbox" disabled={locked || !runnable.length} checked={all}
            ref={el => { if (el) el.indeterminate = !all && runnable.some(id => rank.has(id)) }}
            onChange={e => check(runnable, e.currentTarget.checked)}/>{t('common.selectAll')} · {runnable.length}</label>
          <button className="link" aria-pressed={only} onClick={() => showOnly(!only)}>{t(only ? 'patrol.showAll' : 'patrol.onlyChecked')}</button>
          <span className="fill"/>
          <button className="link" onClick={() => open('records')}><History size={14}/>{t('farmShiny.records')}{held.size > 0 && <b>{held.size}</b>}</button>
        </> : <small>{t('farm.groundHint')}</small>}
      </div>
    </div>
    <div data-sort-list className="route-list panel-scroll" aria-label={t('task.route')}>
      {visible.map((line, index) => {
        const chosen = batch ? rank.has(line.id) : line === summary
        const invisible = hidden.includes(line.id)
        function focus() {
          setSelected(line.id)
          if (batch && invisible) farmShiny.visibility(line.id)
        }
        return <div key={line.id} className="route-wrap"
          onPointerEnter={e => { if (!e.buttons && e.pointerType !== 'touch') hover(line.id) }}
          onPointerLeave={() => hover('')} onPointerCancel={() => hover('')}>
          <div data-sort-row={batch ? index : undefined}
            className={'route-card' + (chosen ? ' checked' : '') + (line === summary ? ' current' : '')}>
            <div className="route-check">
              <input type={batch ? 'checkbox' : 'radio'} aria-label={line.name} checked={chosen}
                disabled={locked || batch && line.previewOnly} onChange={e => {
                  if (batch) check([line.id], e.target.checked)
                  else if (e.target.checked) focus()
                }}/>
            </div>
            <div className="route-brief">
              <div className="route-title">
                <button className="line fill" title={line.name} disabled={locked} aria-current={line === summary || undefined}
                  onClick={() => { focus(); requestRouteFocus({ id: line.id }) }}>{line.name}</button>
                {line.previewOnly && <small className="warn-ink" title={t(line.previewReason ?? 'route.previewOnly')}>{t('patrol.preview')}</small>}
                {batch && held.has(line.id) && <button className="link farm-held" onClick={() => open('records')}>{t(protect ? 'farmShiny.held' : 'farmShiny.unprotected')}</button>}
                {batch && <div className="route-tools">
                  <IconButton icon={invisible ? Eye : EyeOff} label={t(invisible ? 'patrol.show' : 'patrol.hide')}
                    onClick={() => farmShiny.visibility(line.id)} disabled={locked}/>
                  <IconButton icon={PencilLine} label={t('nav.editor')} disabled={locked} onClick={() => edit(line.id)}/>
                </div>}
              </div>
              <div className="route-description">
                <span>{t('patrol.points', { n: line.pointCount })}</span><span>· {t('task.' + line.source)}</span>
                {batch && chosen && <b title={t('patrol.orderHelp')}>#{rank.get(line.id)}</b>}
              </div>
            </div>
            {batch && <DragHandle index={index} count={visible.length} label={line.name}
              disabled={locked} onMove={(from, to) => farmShiny.move(visible, from, to)}/>}
          </div>
          {batch && line === summary && route?.points.some(p => p.station) &&
            <details className="farm-station-list"><summary>{t('farm.details')}</summary>
              {route.points.map((p, index) => p.station && <button className="link" key={index}
                onClick={() => { focus(); locate(p) }}>#{index + 1} · {t('farm.mode.' + (p.station.mode ?? 'auto'))}</button>)}
            </details>}
        </div>
      })}
      {!visible.length && <Blank icon={Waypoints} title={t(here.length ? 'patrol.none' : 'task.empty')}
        text={!here.length ? t(batch ? 'farmShiny.noLines' : 'task.emptyHelp') : undefined}
        action={here.length ? <button className="link" onClick={clearSearch}>{t('common.reset')}</button>
          : home && <button className="link" disabled={locked} onClick={() => edit('')}>{t('editor.create')}</button>}/>}
    </div>
    <div className="patrol-footer">
      {route && <div className="farm-preview">
        <div className="line" title={route.name}>{route.name}</div>
        <button className="link" onClick={() => open('details')}>{info}</button>
      </div>}
      {summary?.previewOnly && <small className="warn-ink">{t(summary.previewReason ?? 'route.previewOnly')}</small>}
      {!batch && route && !route.points[0]?.teleport && <small className="warn-ink">{t('convert.startHere')}</small>}
      {over && <small className="danger">{t('farm.batchLimit')}</small>}
      <div className="selection-info">
        {batch && <><span>{t('patrol.checked', { n: order.length })}</span>
          {!!remote.length && <button className="patrol-other" disabled={locked} title={t('patrol.otherMap')}
            onClick={() => check(remote, false)}>{t('patrol.remote', { n: remote.length })}<X size={12}/></button>}
          <button disabled={!order.length || locked} onClick={() => check(order, false)}>{t('patrol.clear')}</button></>}
        {current && !running && <button onClick={() => open('logs')}>{t('farm.lastBatch')}</button>}
        <button className="link" disabled={disabled} onClick={() => { if (enqueue(jobs())) go('workflow') }}>
          <FolderInput size={14}/>{t('farm.queue')}</button>
      </div>
      <div className="farm-summary">
        {t('farm.axisStatus', { mode: t(loop.settings?.smart !== false ? 'farm.smart' : 'farm.manual') })}
        {' · '}{batch && !loop.rounds ? t('farm.infinite') : t('task.roundCount', { n: batch ? loop.rounds : draft.rounds })}
        {batch && loop.multi && ' · ' + t('farm.cooling', { n: loop.cooldownMin })}
      </div>
      <div className="job-buttons h-stack">
        {running ? <button className="button stop fill" onClick={emergencyStop}><Square size={13} fill="currentColor"/>{t('task.stop')}</button>
          : <button className="button primary fill" disabled={disabled || batch && protect && !order.some(id => !held.has(id))}
            onClick={() => run(() => start(jobs()))}><Play size={14} fill="currentColor"/>{t('farm.run')}</button>}
        <button className="button" disabled={locked} onClick={() => open('axis')}><Swords size={14}/>{t('farm.sharedAxis')}</button>
        <button className="button" disabled={locked} onClick={() => open('general')}><Settings2 size={14}/>{t('farm.general')}</button>
      </div>
    </div>
    {(popup === 'axis' || popup === 'general') && <FarmSettings axis={popup === 'axis'} close={close} locked={locked}
      ground={ground} saveGround={value => {
        save(value)
        try { localStorage.setItem(groundKey, JSON.stringify(value)) } catch { notify(t('farm.saveFailed')) }
      }}/>}
    {(popup === 'records' || popup === 'details') && <FarmDetails locate={locate} records={popup === 'records' ? records : undefined}
      route={popup === 'details' ? route : undefined} close={close}/>}
    {popup === 'logs' && current && <Dialog title={t('task.events')} close={close}
      footer={<button className="link" onClick={() => go('diagnostics')}>{t('nav.logs')}</button>}>
      <Progress data={current}/>
      <ol className="log-list copy">{current.logs.slice(-30).reverse().map((line, index) =>
        <li key={line.time + index}><div>{t(line.key)}{line.detail && <small>{line.detail}</small>}</div></li>)}</ol>
    </Dialog>}
  </aside>
}
