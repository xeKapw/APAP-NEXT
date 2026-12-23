import { useEffect, useMemo, useRef, useState } from 'react'
import {
  ChevronDown, ChevronRight, CircleHelp, Eye, EyeOff, FolderInput, ListOrdered, PencilLine, Play, Plus, Square,
  RefreshCw, RotateCcw, Search, Waypoints, X,
} from 'lucide-react'
import { desktop, request, useActive, useTaskActive, useRunningPlugin, useRunningRoute, useSnapshot } from '../bridge'
import type { Atlas, PatrolDuration, Summary } from '../model'
import { Frame, ImportRoute, Progress, StateTag } from '../Jobs'
import { elapsed, mapName, t } from '../text'
import { Blank, Field, IconButton, Numeric, Switch, report, useAction, validNumber } from '../ui'
import { emergencyStop, useWorkspace } from '../workspace'
import { PlanInfo } from './EditorPanel'
import { visibleFeature } from '../visibility'
import type { Preview } from './usePlan'
import { DragHandle } from '../DragHandle'
import { sortedRoutes } from './routeOrder'
import { PatrolReport, RemainingPatrol } from './PatrolReport'
import { patrolTotal } from './patrolTime'
import './patrol.css'
import { routesFor } from '../routes'

const limits = { min: 1, max: 999, step: 1 }
const shortId = (id: string) => id.length > 14 ? id.slice(0, 5) + '…' + id.slice(-5) : id
function LiveProgress({ observe }: { observe: boolean }) {
  const data = useSnapshot()
  const { go } = useWorkspace()
  if (!data) return null
  const fix = data.spatial
  const measure = (value?: number | null, unit = 'unit.m') =>
    value == null ? t('common.empty') : t(unit, { n: value.toFixed(1) })
  return <div className="patrol-live">
    <div className="caption"><StateTag snapshot={data} />
      <span className="line fill">{data.status !== 'task.' + data.state && t(data.status)}</span>
      <button className="link" onClick={() => go('diagnostics')}>{t('nav.logs')}<ChevronRight size={14}/></button>
    </div>
    <Progress data={data} />
    {data.rejoinHeight != null && <strong>Z ≈ {measure(data.rejoinHeight)}</strong>}
    {observe && <div className="two height-observation">
        <small>{t('kibo.altitude')} {measure(fix?.groundZ)}</small>
        <small>{t('patrol.estimatedZ')} {measure(fix?.z)}</small>
        <small>{t('patrol.estimatedAgl')} {measure(fix?.heightAboveGround)}</small>
        <small>{t('patrol.deltaZ')} {measure(fix?.deltaZ)}</small>
        <small>{t('patrol.verticalSpeed')} {measure(fix?.verticalSpeed, 'unit.mps')}</small>
        <small>{t('patrol.altitudeMode')} {fix?.altitudeMode ? t('patrol.' + fix.altitudeMode) : t('common.empty')}</small>
      </div>}
    <RemainingPatrol data={data} />
    <details><summary>{t('task.currentFrame')}</summary><Frame snapshot={data} /></details>
  </div>
}
type Hover = (value: string | ((previous: string) => string)) => void
function Card({ row, index, visible, showing, live, flat, hover }: {
  hover: Hover
  row: Summary; index: number; visible: Summary[]; showing: boolean; live: boolean; flat: boolean
}) {
  const { patrol, today, page, enqueue, focusRoute, starting, switchingMap } = useWorkspace()
  const { checked, hidden, visibility, move, toggle } = patrol
  const order = checked.findIndex(r => r.id === row.id)
  const selected = order >= 0
  const invisible = hidden.includes(row.id)
  const state = today.results.get(row.id) || 'pending'
  const title = flat ? row.name : row.name.split(' · ')[0]
  const button = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    if (!showing || page !== 'map') return
    const card = button.current?.closest('.route-card')
    const list = card?.closest('.route-list')
    if (!card || !list) return
    let viewport = ''
    const ensureVisible = () => {
      const row = card.getBoundingClientRect(), box = list.getBoundingClientRect()
      // 勾选整组可能增减底部提示。用户已经滚到别处时，面板变高不应拉回当前预览。
      if (!box.height) return
      const windowSize = window.innerWidth + 'x' + window.innerHeight
      const intersects = row.top < box.bottom && row.bottom > box.top
      if ((viewport !== windowSize || intersects) && (row.top < box.top || row.bottom > box.bottom))
        card.scrollIntoView({ block: 'center' })
      viewport = windowSize
    }
    const size = new ResizeObserver(ensureVisible)
    size.observe(list)
    return () => size.disconnect()
  }, [showing, page])
  useEffect(() => () => hover(id => id === row.id ? '' : id), [hover, row.id])
  return <div data-sort-row={index}
    onPointerEnter={e => { if (e.pointerType !== 'touch' && !e.buttons) hover(row.id) }}
    onPointerLeave={() => hover('')} onPointerCancel={() => hover('')}
    className={'route-card' + (selected ? ' checked' : '') + (showing ? ' current' : '')}>
    <div className="route-check">
      <input type="checkbox" aria-label={row.name} checked={selected}
        disabled={live || row.previewOnly || starting || switchingMap} onChange={e => {
          const enabled = e.currentTarget.checked
          toggle([row.id], enabled)
          if (enabled && !live) void focusRoute(row, false).catch(report)
        }} />
      {selected && <i role="img" title={t('patrol.' + state)} aria-label={t('patrol.' + state)} className={'route-state ' + state} />}
    </div>
    <div className="route-brief">
      <div className="route-title">
        <button ref={button} type="button" data-route-id={row.id} title={row.name} className="line fill"
          aria-current={showing ? 'true' : undefined} disabled={live || switchingMap}
          onClick={() => void focusRoute(row).catch(report)}>{title}</button>
        {(row.previewOnly || row.manualStart) && <small className="warn-ink" title={row.previewOnly ? t(row.previewReason ?? 'route.previewOnly') : undefined}>
          {t(row.previewOnly ? 'patrol.preview' : 'patrol.manual')}
        </small>}
        <div className="route-tools">
          <IconButton icon={FolderInput} label={t('wf.append')} disabled={row.previewOnly || !validNumber(patrol.rounds, limits)}
            onClick={() => enqueue(patrol.jobs([row]))} />
          <IconButton icon={invisible ? Eye : EyeOff} label={t(invisible ? 'patrol.show' : 'patrol.hide')}
            onClick={() => invisible && !selected && !live ? void focusRoute(row).catch(report) : visibility(row.id)} />
        </div>
      </div>
      <div className="route-description">
        <code className="line" title={row.id}>{shortId(row.id)}</code>
        <span>· {t('patrol.points', { n: row.pointCount })}</span>
        {selected && <b title={t('patrol.orderHelp')}>#{order + 1}</b>}
      </div>
    </div>
    <DragHandle label={row.name} index={index} count={visible.length}
      disabled={live || starting || switchingMap} onMove={(from, to) => move(visible, from, to)} />
  </div>
}
function routeGroup(row: Summary) {
  const suffix = row.name.split(' · ').at(1)
  return suffix || t('task.' + row.source)
}

function GroupHeader({ name, rows, selected, folded, disabled, onFold }: {
  name: string; rows: Summary[]; selected: Set<string>; folded: boolean; disabled: boolean; onFold: () => void
}) {
  const { patrol } = useWorkspace()
  const runnable = rows.filter(row => !row.previewOnly).map(row => row.id)
  const count = runnable.filter(id => selected.has(id)).length
  const Chevron = folded ? ChevronRight : ChevronDown
  return <div className="route-group">
    <input type="checkbox" checked={count > 0 && count === runnable.length}
      title={t('patrol.selectGroup', { name })} aria-label={t('patrol.selectGroup', { name })}
      ref={el => { if (el) el.indeterminate = count > 0 && count < runnable.length }}
      disabled={disabled || !runnable.length} onChange={e => patrol.toggle(runnable, e.currentTarget.checked)} />
    <button type="button" aria-expanded={!folded} title={t(folded ? 'patrol.expandGroup' : 'patrol.foldGroup', { name })}
      onClick={onFold}>
      <span className="line">{name}</span><span>{count}/{runnable.length}</span><Chevron size={14}/>
    </button>
  </div>
}

function PatrolTime({ current, pending }: { current?: Summary; pending: Summary[] }) {
  const { home, patrol, today } = useWorkspace()
  const { checked, resume, rounds } = patrol
  const ids = useMemo(() => {
    const selected = new Set(checked.map(row => row.id))
    if (current) selected.add(current.id)
    return [...selected]
  }, [checked, current])
  const [estimates, setEstimates] = useState<Record<string, PatrolDuration>>()
  useEffect(() => {
    setEstimates(undefined)
    if (!desktop || !ids.length || checked.length > 256) return
    let live = true
    const timer = setTimeout(() => {
      void request('patrolEstimates', { ids }).then(result => {
        if (live) setEstimates(result)
      }, error => {
        if (live) report(error)
      })
    }, 120)
    return () => { live = false; clearTimeout(timer) }
  }, [ids, checked.length, home?.settings])
  if (!estimates) return null
  const line = current && estimates[current.id]
  const lines = resume ? pending : checked
  const total = checked.length && (!resume || today.ready) ? patrolTotal(lines, rounds, estimates) : undefined
  if (!line && !total) return null
  return <div className="patrol-time">
    {line && <span title={line.samples ? t('patrol.samples', { n: line.samples }) : t('patrol.roughHelp')}>
      {t(line.samples ? 'patrol.estimatedLine' : 'patrol.roughLine')} {elapsed(line.durationMs)}
    </span>}
    {total && (lines.length ? <strong title={t('patrol.timeHelp', { n: lines.length, rounds, rough: total.rough })}>
      {t(total.rough ? 'patrol.roughTotal' : 'patrol.estimatedTotal')} {elapsed(total.durationMs)}
    </strong> : <strong>{t('patrol.allDone')}</strong>)}
  </div>
}

export function PatrolPanel({ atlas, preview, routeId, hover }: { hover: Hover; atlas?: Atlas; preview: Preview; routeId: string }) {
  const { home, patrol, start, starting, today, selectMap, switchingMap, selected, edit, go, enqueue } = useWorkspace()
  const { checked, toggle, rounds, setRounds, resume, setResume, query, search } = patrol
  const [group, setGroup] = useState('')
  const [checkedOnly, filterChecked] = useState(false)
  const [folded, setFolded] = useState<string[]>([])
  const active = useTaskActive()
  const mapLocked = useActive()
  const liveRoute = useRunningRoute()
  const runningPatrol = useRunningPlugin() === 'patrol'
  const { busy, run } = useAction()
  const map = atlas?.id
  const local = useMemo(() => routesFor(patrol.routes, 'patrol', map), [patrol.routes, map])
  const groups = useMemo(() => {
    const grouped = new Map<string, Summary[]>()
    for (const row of local) {
      const name = routeGroup(row)
      if (!grouped.has(name)) grouped.set(name, [])
      grouped.get(name)!.push(row)
    }
    return grouped
  }, [local])
  const current = local.find(row => row.id === routeId)
  const ids = new Set(checked.map(row => row.id))
  const match = query.trim().toLowerCase()
  const filtered = local.filter(row => (!group || group === routeGroup(row)) &&
    (!checkedOnly || ids.has(row.id)) && (row.name + row.id).toLowerCase().includes(match))
  const grouped = !group && !checkedOnly && !match && !active
  const visible = grouped ? filtered.filter(row => !folded.includes(routeGroup(row))) : filtered
  const runnable = visible.filter(row => !row.previewOnly).map(row => row.id)
  const custom = useMemo(() => sortedRoutes(local).some((row, i) => row.id !== local[i].id), [local])
  const locked = active || starting || switchingMap || busy
  const all = runnable.length > 0 && runnable.every(id => ids.has(id))
  const pending = checked.filter(row => today.results.get(row.id) !== 'success')
  const disabled = !home || active || starting || switchingMap || busy || !checked.length ||
    checked.length > 256 || !validNumber(rounds, limits)
  const remote = checked.filter(row => row.mapId !== map).map(row => row.id)
  const outside = checked.filter(row => row.mapId === map && !runnable.includes(row.id)).map(row => row.id)
  useEffect(() => { setGroup(''); setFolded([]); filterChecked(false); search('') }, [map, search, liveRoute])
  const headers = new Set<string>()
  const indexes = new Map(visible.map((row, i) => [row.id, i]))
  const cards = filtered.map((row, i) => {
    const name = routeGroup(row)
    const collapsed = grouped && folded.includes(name)
    const header = grouped && (collapsed ? !headers.has(name) : !i || routeGroup(filtered[i - 1]) !== name)
    if (collapsed && !header) return null
    if (header) headers.add(name)
    return <div className="route-wrap" key={row.id}>
      {header && <GroupHeader name={name} rows={groups.get(name)!} selected={ids}
        folded={collapsed} disabled={locked}
        onFold={() => setFolded(list => collapsed ? list.filter(g => g !== name) : list.concat(name))} />}
      {!collapsed && <Card hover={hover} row={row} index={indexes.get(row.id)!} visible={visible} flat={!grouped && !group}
        showing={routeId === row.id} live={active} />}
    </div>
  })
  return <aside className="inspector patrol-panel">
    <div className="patrol-top">
      <div className="caption"><h2>{t('task.route')}</h2>
        <div className="actions">
          {custom && <IconButton icon={RotateCcw} label={t('patrol.restoreOrder')} disabled={locked}
            onClick={() => map && patrol.resetOrder(map)} />}
          <ImportRoute compact />
          {visibleFeature('editor') && <>
            <IconButton icon={Plus} label={t('editor.create')} onClick={() => edit('')} />
            <IconButton icon={PencilLine} label={t('editor.open')} disabled={!selected || !!liveRoute || map !== home?.atlas.id}
              onClick={() => edit(selected)} />
          </>}
        </div>
      </div>
      <div className="segments patrol-maps" aria-label={t('atlas.title')}>
        {(home?.atlases || (atlas ? [atlas] : [])).map(a =>
          <button key={a.id} aria-pressed={a.id === map} disabled={mapLocked || busy || starting || switchingMap}
            onClick={() => run(() => selectMap(a.id))}>
            {mapName(a.id)}<b>{checked.filter(row => row.mapId === a.id).length}</b>
          </button>)}
      </div>
      {!active && <PatrolReport/>}
      {active ? <LiveProgress observe={!!home && runningPatrol &&
        home.routes.some(r => r.id === liveRoute && r.spatialVersion === 1)}/> : <div className="patrol-filter">
        <label><Search size={14} /><input value={query} aria-label={t('patrol.search')} placeholder={t('patrol.search')}
          onChange={e => search(e.target.value)} />
          {query && <IconButton icon={X} label={t('common.clear')} onClick={() => search('')}/>}</label>
        <select value={group} aria-label={t('patrol.group')} onChange={e => setGroup(e.target.value)}>
          <option value="">{t('patrol.all')}</option>{[...groups.keys()].map(g => <option key={g}>{g}</option>)}
        </select>
      </div>}
      <div className="patrol-selection">
        <label className="check"><input type="checkbox" disabled={locked || !runnable.length} checked={all}
          ref={el => { if (el) el.indeterminate = !all && runnable.some(id => ids.has(id)) }}
          onChange={e => toggle(runnable, e.currentTarget.checked)}/>
          {t('common.selectAll')} · {runnable.length}
        </label>
        <button type="button" className="link" disabled={active} onClick={() => filterChecked(!checkedOnly)} aria-pressed={checkedOnly}>
          {t(checkedOnly ? 'patrol.showAll' : 'patrol.onlyChecked')}
        </button>
        <span className="fill" />
        <span className="state-info" tabIndex={0} title={t('patrol.legend')} aria-label={t('patrol.legend')}>
          <CircleHelp size={14}/>{t('patrol.today')}
        </span>
        <IconButton icon={RefreshCw} label={t('common.refresh')} onClick={today.refresh} />
      </div>
    </div>
    <div data-sort-list className="route-list panel-scroll" aria-label={t('task.route')}>
      {filtered.length ? cards : <Blank icon={Waypoints} title={t(local.length ? 'patrol.none' : 'task.empty')}
        action={local.length ? <button className="link" onClick={() => { search(''); setGroup(''); filterChecked(false) }}>{t('common.reset')}</button>
          : <ImportRoute/>} />}
    </div>
    <div className="patrol-footer">
      {current && <div className="route-preview">
        <div className="line" title={current.name}>{current.name}</div><PlanInfo preview={preview} units={atlas?.unitsPerMeter} />
      </div>}
      {!active && current?.previewOnly && <small className="warn-ink">{t(current.previewReason ?? 'route.previewOnly')}</small>}
      {!active && (current?.manualStart || checked.some(row => row.manualStart)) &&
        <small className="warn-ink">{t('task.manualStart')}</small>}
      <div className="job-options">
        <Field label={t('task.rounds')}><Numeric value={rounds} {...limits} onChange={setRounds}/></Field>
        <Switch label={t('task.resume')} checked={resume} disabled={!checked.length} onChange={setResume} />
      </div>
      {resume && <small>{t('patrol.resumeHint')}</small>}
      {!active && <PatrolTime current={current?.previewOnly ? undefined : current} pending={pending} />}
      <div className="selection-info">
        <span title={t('patrol.orderHelp')}>{t('patrol.checked', { n: checked.length })}</span>
        {!!remote.length && <button type="button" className="patrol-other" disabled={locked} title={t('patrol.otherMap')}
          onClick={() => toggle(remote, false)}>{t('patrol.remote', { n: remote.length })}<X size={12}/></button>}
        {!!outside.length && <button type="button" className="patrol-other" disabled={locked} title={t('patrol.deselectOther')}
          onClick={() => toggle(outside, false)}>{t('patrol.other', { n: outside.length })}<X size={12}/></button>}
        <button type="button" disabled={!patrol.canClear || locked} onClick={() => { hover(''); patrol.clear() }}>{t('patrol.clear')}</button>
        <button className="link" onClick={() => go('workflow')}><ListOrdered size={14}/>{t('nav.workflow')}</button>
      </div>
      <div className="job-buttons h-stack">
        {runningPatrol
          ? <button className="button stop fill" onClick={emergencyStop}><Square size={13} fill="currentColor"/>{t('task.stop')}</button>
          : <button className="button primary fill" disabled={disabled || (resume && today.ready && !pending.length)} onClick={() => run(() => start(patrol.jobs()))}>
            <Play size={14} fill="currentColor" />{t('patrol.start')}
          </button>}
        <button className="button" title={t('patrol.retryInfo')} disabled={disabled || !today.ready || !pending.length}
          onClick={() => run(() => start(patrol.jobs(pending)))}>{t('common.retry')} {pending.length}</button>
        <button className="button" disabled={!checked.length || starting || !validNumber(rounds, limits)}
          onClick={() => { if (enqueue(patrol.jobs())) go('workflow') }}>{t('wf.append')}</button>
      </div>
    </div>
  </aside>
}
