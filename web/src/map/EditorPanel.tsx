import { useRelief } from './TerrainMap'
import { useSnapshot } from '../bridge'
import { flightTime } from './flightTime'
import { useEffect, useRef, useState } from 'react'
import {
  AlertCircle, ArrowDown, ArrowUp, ChevronDown, Copy, CornerDownRight, Crosshair, Download,
  Layers, MapPin, MousePointer2, PenLine, Pentagon, Plus, Redo2, RefreshCw, Route,
  Save, Signpost, Spline, Trash2, Undo2, X,
} from 'lucide-react'
import { ImportRoute } from '../Jobs'
import type { PointKind, Waypoint } from '../model'
import { metric, pointLabel, t } from '../text'
import { Blank, Dialog, Field, IconButton, Numeric, Segments, Switch, type Icon } from '../ui'
import { useWorkspace } from '../workspace'
import { campLimits, validWaypoint, waypointLimits, type Editor, type Shape, type Tool } from './useEditor'
import type { Preview } from './usePlan'

const tools: [Tool, Icon][] = [
  ['pan', MousePointer2], ['point', MapPin], ['insert', CornerDownRight], ['teleport', Signpost],
  ['roads', Spline], ['fences', Pentagon],
]
const tabs = [
  { key: 'list', title: t('editor.list'), icon: Route },
  { key: 'features', title: t('editor.features'), icon: Layers },
] as const

export function EditTools({ ed }: { ed: Editor }) {
  if (!ed.route) return null
  return <div className="edit-tools float" role="toolbar" aria-label={t('editor.mapTools')}>
    {tools.map(([tool, icon]) =>
      <IconButton key={tool} icon={icon} label={t('editor.' + tool)}
        disabled={ed.busy || !!ed.sketch || (['teleport', 'insert'].includes(tool) && !ed.current)}
        active={ed.tool === tool} onClick={() => ed.switchTool(tool)} />)}
    <span className="divider" />
    <IconButton icon={Undo2} label={t('editor.undo')} disabled={!ed.canUndo || ed.busy} onClick={ed.undo} />
    <IconButton icon={Redo2} label={t('editor.redo')} disabled={!ed.canRedo || ed.busy} onClick={ed.redo} />
  </div>
}
export function EditHint({ ed }: { ed: Editor }) {
  if (ed.sketch) return <div className="edit-hint float">
    <span>{t(ed.sketch.type === 'fences' ? 'map.drawFence' : 'map.drawRoad')}</span>
    <small>{t('map.featureCount', { n: ed.sketch.points.length })}</small>
    <button className="button compact" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
    <button className="button primary compact" disabled={ed.sketch.points.length < ed.minVertices}
      title={t(ed.sketch.type === 'fences' ? 'map.minFence' : 'map.minRoad')} onClick={ed.finishSketch}>{t('map.finish')}</button>
  </div>
  if (ed.tool === 'pan' || !ed.route) return null
  const text = ed.tool === 'point' ? 'map.clickAdd' : ed.tool === 'insert' ? 'map.clickInsert' : 'map.clickTp'
  return <div className="edit-hint float">
    <span>{t(text)}</span>
    <button className="link" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
  </div>
}
export function PlanInfo({ preview }: { preview: Preview }) {
  const { plan, error, loading, replan } = preview
  const gaps = plan?.legs.filter(leg => leg.gap) || []
  if (error) return <div className="warning h-stack"><span className="fill">{error}</span>
    <IconButton label={t('editor.replan')} onClick={replan} icon={RefreshCw} /></div>
  if (loading) return <small>{t('editor.previewing')}</small>
  if (!plan) return null
  return <div className="preview-info">
    <span>{t('editor.plan')} · {metric(plan.distance)}</span>
    {gaps.length > 0 && <details>
      <summary>{t('editor.gap', { n: gaps.length })}</summary>
      {gaps.map((leg, i) => <div key={i}>{t('editor.gapBetween', { from: leg.from + 1, to: leg.to + 1 })}</div>)}
    </details>}
  </div>
}

function StationFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const station = wp.station
  function patch(change: Partial<NonNullable<Waypoint['station']>>, group?: string) {
    if (station) ed.patch({ station: { ...station, ...change } }, group)
  }
  return <section className={'station-controls' + (station ? ' configured' : '')}>
    <div className="station-mode">
      <label className="station-toggle" title={t(station ? 'farm.unset' : 'farm.set')}>
        <input type="checkbox" checked={!!station} onChange={e => ed.patch(e.target.checked
          ? { kind: 'stop', station: { seconds: 30, soft: 12, hard: 24 } } : { station: null })}/>
        {t(station ? 'farm.base' : 'farm.set')}
      </label>
      {station && <Segments label={t('farm.mode')} value={station.mode ?? 'auto'}
        items={['auto', 'boss', 'normal'].map(key => ({ key, title: t('farm.mode.' + key) }))}
        onChange={mode => patch({ mode })}/>}
    </div>
    {station && <>
      <div className="station-values">
        {(['seconds', 'soft', 'hard'] as const).map(k => <Field key={k} label={t(k === 'seconds' ? 'editor.secondsLabel' : 'editor.' + k)}>
          <Numeric min={k === 'seconds' ? 1 : 0} max={k === 'seconds' ? 600 : 500} step={1}
            value={station[k]} onChange={value => patch({ [k]: value }, 'station-' + k)}/>
        </Field>)}
        {!!station.sweep?.length && <Field label={t('farm.laps')}>
          <Numeric min={1} max={20} step={1} value={station.laps ?? 1} onChange={laps => patch({ laps }, 'station-laps')}/>
        </Field>}
      </div>
      {station.hard > 0 && station.soft >= station.hard && <small className="danger">{t('farm.zoneError')}</small>}
      <div className="station-values">
        {(['inner', 'outer', 'sweep'] as const).map(k => <div className="station-zone" key={k}>
          <button type="button" title={t('farm.' + k)} onClick={() => ed.drawZone(k)}>
            {k === 'sweep' ? <Spline size={14}/> : <Pentagon size={14}/>}
            {t('editor.' + k)} <b>{station[k]?.length || '+'}</b>
          </button>
          {!!station[k]?.length && <IconButton icon={X} label={t('farm.remove') + t('editor.' + k)}
            onClick={() => patch({ [k]: undefined })}/>}
        </div>)}
      </div>
      <div className="station-notes">
        {(station.mode !== 'normal' || !validWaypoint(wp)) && <details className="station-camp"
          open={station.mode === 'boss' || !validWaypoint(wp) || undefined}>
          <summary>{t('farm.camp')}</summary>
          <div className="station-values">
            {(['bossCampKills', 'bossDailyLimit', 'bossRespawnS'] as const).map(k =>
              <Field key={k} label={t('farm.' + k)}>
                <Numeric {...campLimits[k]} value={station[k] ?? (k === 'bossRespawnS' ? 60 : 5)}
                  onChange={value => patch({ [k]: value }, 'station-' + k)}/>
              </Field>)}
          </div>
        </details>}
        <details className="station-help">
          <summary>{t('editor.stationHelp')}</summary>
          <small>{t('farm.modeHelp')}</small>
          <small>{t('farm.drawHelp')}</small>
          {station.mode !== 'normal' && <small>{t('farm.campHelp')}</small>}
        </details>
      </div>
    </>}
  </section>
}

function FlightFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const measured = useSnapshot()?.flightSpeed
  const [editing, setEditing] = useState<number>()
  const speed = editing ?? measured ?? 900
  const mode = wp.altitudeMode ?? 'stop'
  const seconds = wp.altitudeSeconds ?? 0
  const local = flightTime(seconds, mode, mode, speed)
  const limit = (v: number) => Math.max(-30, Math.min(30, v))
  const round = (v: number) => Number(v.toFixed(3))
  return <div className="point-flight" title={t('editor.direction')}>
    <Field label={t('editor.baseline')}>
      <Numeric value={seconds} {...waypointLimits.altitudeSeconds}
        onChange={altitudeSeconds => ed.patch({ altitudeSeconds }, 'altitudeSeconds')}/>
    </Field>
    <div onFocus={() => setEditing(speed)} onBlur={() => setEditing(undefined)}>
      <Field label={measured ? t('editor.localSeconds', { n: Math.round(speed) }) : t('editor.unmeasured')}>
        {measured ? <Numeric value={round(limit(local))}
          min={round(limit(flightTime(-30, mode, mode, speed)))} max={round(limit(flightTime(30, mode, mode, speed)))}
          onChange={v => ed.patch({ altitudeSeconds: round(flightTime(v, mode, mode, speed, true)) }, 'altitudeSeconds')}/>
          : <input readOnly value="—"/>}
      </Field>
    </div>
    <Field label={t('editor.altitudeMode')}>
      <select value={mode} onChange={e => {
        const next = e.target.value as 'smooth' | 'stop'
        ed.patch({ altitudeMode: next, altitudeSeconds: round(flightTime(seconds, mode, next, 900)) })
      }}>
        <option value="stop">{t('editor.stopAltitude')}</option>
        <option value="smooth">{t('editor.smoothAltitude')}</option>
      </select>
    </Field>
    <small>{t('editor.direction')}{Math.abs(local) > 30 && t('editor.holdLimit')}</small>
  </div>
}

function PointFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const relief = useRelief()
  const { patch } = ed
  const heightSource = t(wp.height != null ? 'editor.estimatedHeight' : relief ? 'map.groundZ' : 'editor.unknownHeight')
  const canCamp = wp.travel === 'ground' && (wp.kind === 'stop' || wp.kind === 'pass')
  return <fieldset disabled={!!ed.sketch} className="waypoint-body" aria-label={t('editor.details')}>
    <div className="point-position">
      <Field label={t('editor.x')}><Numeric value={wp.x} onChange={x => patch({ x }, 'x')}/></Field>
      <Field label={t('editor.y')}><Numeric value={wp.y} onChange={y => patch({ y }, 'y')}/></Field>
      <Field label={t('editor.z', { source: heightSource })}>
        <input type="number" step="any" value={wp.height ?? ''} placeholder={relief?.elevation(wp)?.toFixed(1) ?? t('editor.unknownHeight')}
          onChange={e => patch({ height: Number.isFinite(e.target.valueAsNumber) ? e.target.valueAsNumber : null }, 'height')}/>
      </Field>
    </div>
    <div className="point-travel">
      <Field label={t('editor.kind')}>
        <select value={wp.kind} onChange={e => patch({ station: null, kind: e.target.value as PointKind })}>
          {['stop', 'pass', 'interact', 'takeoff', 'land'].map(kind =>
            <option key={kind} value={kind}>{t('kind.' + kind)}</option>)}
        </select>
      </Field>
      <Field label={t('editor.radius')}><Numeric value={wp.radius} {...waypointLimits.radius}
        onChange={radius => patch({ radius }, 'radius')}/></Field>
      <Field label={t('editor.travel')}>
        <select value={wp.travel} onChange={e => patch({ station: null, travel: e.target.value as Waypoint['travel'] })}>
          <option value="ground">{t('travel.ground')}</option>
          <option value="air">{t('travel.air')}</option>
        </select>
      </Field>
      <Field label={t('editor.layer')}><Numeric value={wp.layer} {...waypointLimits.layer}
        onChange={layer => patch({ layer }, 'layer')}/></Field>
    </div>
    {wp.kind === 'interact' && <Field label={t('editor.interaction')} help={t('editor.interactionHint')}>
      <input value={wp.interaction} onChange={e => patch({ interaction: e.target.value }, 'interaction')}/>
    </Field>}
    {ed.route?.flight ? <FlightFields ed={ed} wp={wp}/>
      : (wp.travel === 'air' || wp.kind === 'takeoff' || wp.kind === 'land') && <small>{t('editor.airHelp')}</small>}
    {canCamp && <StationFields ed={ed} wp={wp}/>}
    <div className="point-transfer">
      <span className="line fill copy" title={wp.teleport ? pointLabel(wp.teleport, relief) : t('editor.tpHint')}>
        {wp.teleport ? (wp.bossName || t('editor.teleportLabel')) + ' · ' + pointLabel(wp.teleport, relief) : t('editor.teleportLabel')}
      </span>
      <button type="button" className="link" title={t('editor.tpHint')} onClick={() => ed.switchTool('teleport')}>
        <Signpost size={14}/>{t('editor.setTp')}
      </button>
      {wp.teleport && <IconButton icon={Trash2} label={t('editor.removeTp')} onClick={() => patch({ teleport: null, bossName: null })}/>}
    </div>
  </fieldset>
}
function WaypointList({ ed, revealTick }: { ed: Editor; revealTick: number }) {
  const relief = useRelief()
  const route = ed.route!
  const [expandedIndex, setExpandedIndex] = useState<number | null>(() => ed.index >= 0 ? ed.index : null)
  const itemRefs = useRef<(HTMLLIElement | null)[]>([])
  useEffect(() => {
    setExpandedIndex(ed.index >= 0 ? ed.index : null)
  }, [ed.index, ed.focus, revealTick])

  // Only the open row can resize when station options or validation messages appear.
  useEffect(() => {
    if (expandedIndex == null || expandedIndex !== ed.index) return
    const item = itemRefs.current[expandedIndex]
    const panel = item?.closest('.panel-scroll')
    if (!item || !panel) return
    const observer = new ResizeObserver(() => {
      const room = panel.clientHeight - item.offsetHeight
      if (!panel.clientHeight) return
      const top = item.getBoundingClientRect().top - panel.getBoundingClientRect().top
      if (room < 0 && top <= 0 && top >= room) return
      const margin = Math.min(40, Math.max(0, room / 2))
      if (top < margin) panel.scrollTop += top - margin
      else if (top > room - margin) panel.scrollTop += top - Math.max(margin, room - margin)
    })
    observer.observe(item)
    return () => observer.disconnect()
  }, [expandedIndex, ed.index, ed.focus, revealTick])

  function toggle(i: number) {
    if (expandedIndex === i && ed.index === i) {
      setExpandedIndex(null)
      return
    }
    setExpandedIndex(i)
    ed.select(i)
  }

  const last = route.points.length - 1
  return <ul className="waypoint-list" aria-label={t('editor.pointPicker')}>
    {route.points.map((wp, i) => {
      const active = ed.index === i
      const expanded = active && expandedIndex === i
      const valid = validWaypoint(wp)
      const coords = Number.isFinite(wp.x) && Number.isFinite(wp.y) ? pointLabel(wp, relief) : t('common.empty')
      return <li
        key={i}
        ref={el => { itemRefs.current[i] = el }}
        className={'waypoint-item' + (active ? ' active' : '') + (expanded ? ' expanded' : '') + (valid ? '' : ' invalid')}
      >
        <div className="waypoint-row">
          <button type="button" className="waypoint-head" aria-expanded={expanded} disabled={!!ed.sketch}
            title={[t(expanded ? 'editor.collapsePoint' : 'editor.expandPoint'), wp.interaction, coords].filter(Boolean).join(' · ')}
            onClick={() => toggle(i)}>
            <span className="waypoint-index">{i + 1}</span>
            <span className="waypoint-kind line">{wp.station ? t('farm.base') : wp.interaction || t('kind.' + wp.kind)}</span>
            <span className="waypoint-coords line">{coords}</span>
            {wp.teleport && <Signpost size={14} className="waypoint-tp" aria-label={t('map.teleport')}/>}
            {!valid && <AlertCircle size={15} className="danger" aria-label={t('editor.invalidPoint', { n: i + 1 })}/>}
            <span className={'waypoint-mode ' + wp.travel}>
              {wp.station ? t('farm.mode.' + (wp.station.mode ?? 'auto'))
                : wp.interaction && (wp.kind === 'takeoff' || wp.kind === 'land' || wp.kind === 'interact')
                  ? t('kind.' + wp.kind) : t('travel.' + wp.travel)}
            </span>
            <ChevronDown size={14} className="waypoint-chevron" aria-hidden="true"/>
          </button>
          {expanded && <div className="actions">
            <IconButton icon={Crosshair} label={t('editor.selection')} disabled={!!ed.sketch} onClick={() => ed.select(i)}/>
            <IconButton icon={ArrowUp} label={t('common.up')} disabled={!i || !!ed.sketch} onClick={() => ed.shift(i - 1)}/>
            <IconButton icon={ArrowDown} label={t('common.down')} disabled={i === last || !!ed.sketch} onClick={() => ed.shift(i + 1)}/>
            <IconButton icon={Trash2} label={t('common.delete')} className="danger" disabled={!!ed.sketch} onClick={ed.removePoint}/>
          </div>}
        </div>
        {expanded && <PointFields key={route.points.length} ed={ed} wp={wp}/>}
      </li>
    })}
  </ul>
}
function Shapes({ ed }: { ed: Editor }) {
  const route = ed.route!
  const options: [Shape, Icon][] = [['roads', Spline], ['fences', Pentagon]]
  return <div className="shapes stack">
    <div className="two">
      {options.map(([type, Glyph]) => <button className="button compact" key={type} disabled={!!ed.sketch}
        onClick={() => ed.switchTool(type)}><Glyph size={15} />{t('editor.' + type)}</button>)}
    </div>
    {options.map(([type, Glyph]) => !!route[type].length && <ul key={type}>
      {route[type].map((shape, index) => <li key={index}>
        <Glyph size={17} />
        <span>{t(type === 'fences' ? 'editor.fence' : 'editor.road', { n: index + 1 })}</span>
        <small className="fill">{t('editor.points', { n: shape.length })}</small>
        <IconButton icon={PenLine} label={t('common.edit')} disabled={!!ed.sketch} onClick={() => ed.switchTool(type, index)} />
        <IconButton icon={Trash2} label={t('common.delete')} disabled={!!ed.sketch} onClick={() => ed.removeShape(type, index)} />
      </li>)}
    </ul>)}
    {!route.fences.length && !route.roads.length && <Blank icon={Layers}
      title={t('editor.emptyShape')} text={t('editor.emptyShapeInfo')} />}
  </div>
}

export function EditorPanel({ ed, preview }: { ed: Editor; preview: Preview }) {
  const { home, go, edit } = useWorkspace()
  const [revealTick, setRevealTick] = useState(0)
  const { route, current, busy, saved, copyOnly, inUse, conflict, changed } = ed
  const isLocal = saved?.source === 'local'
  const canSave = !busy && !ed.sketch && ed.invalidPoint < 0 && route && route.name.trim() && route.points.length > 0
  return <aside className="inspector editor">
    <div className="editor-head">
      <label htmlFor="editor-route">{t('editor.routes')}</label>
      <select id="editor-route" disabled={busy || !home} value={saved?.id || ''} aria-label={t('editor.choose')}
        onChange={e => ed.selectRoute(e.target.value)}>
        <option value="" disabled>{t('editor.new')}</option>
        {home?.routes.filter(summary => summary.mapId === home.atlas.id).map(summary => <option key={summary.id} value={summary.id}>
          {summary.name} · {t('task.' + summary.source)}
        </option>)}
      </select>
      <div className="actions">
        <ImportRoute compact onImported={edit}/>
        <IconButton icon={Plus} label={t('editor.create')} disabled={busy || !home} onClick={() => ed.selectRoute('')}/>
      </div>
    </div>
    {route && home ? <>
      <div className="panel-scroll">
        <fieldset disabled={busy}>
          <section className="panel-section stack">
            <div className="editor-name">
              <Field label={t('editor.name')}>
                <input maxLength={100} value={route.name} onChange={e => ed.commit({ ...route, name: e.target.value }, ed.index, 'name')}/>
              </Field>
              <Switch label={t('editor.closed')} checked={route.loop} onChange={loop => ed.commit({ ...route, loop })}/>
            </div>
            <div className="caption editor-summary">
              <small>{t('editor.pointCount', { n: route.points.length })} · {t('map.version', { version: route.mapVersion })}</small>
              <PlanInfo preview={preview}/>
            </div>
            {current && route.points.some(p => p.layer !== current.layer) &&
              <Switch label={t('editor.filterLayer', { n: current.layer })}
                checked={ed.visibleLayer != null} onChange={ed.filterLayer} />}
            {home.atlas.version !== route.mapVersion && <div className="warning stack compact-stack">
              <span>{t('map.outsideVersion')}</span>
              <button className="link" title={t('map.syncHint')}
                onClick={() => ed.commit({ ...route, mapVersion: home.atlas.version })}>{t('map.restore')}</button>
            </div>}
          </section>
          <section className="panel-section stack">
            <Segments items={tabs} value={ed.section} label={t('editor.section')}
              onChange={next => { if (!ed.sketch) ed.setSection(next) }} />
            {ed.section === 'features' ? <Shapes ed={ed} /> : route.points.length > 0 ?
              <WaypointList key={route.id} ed={ed} revealTick={revealTick} /> :
              <Blank icon={MapPin} title={t('editor.empty')} text={t('editor.emptyInfo')} />}
          </section>
        </fieldset>
      </div>
      <div className="panel-footer stack compact-stack">
        {ed.invalidPoint >= 0 && <button className="link danger" disabled={!!ed.sketch}
          onClick={() => { ed.select(ed.invalidPoint); setRevealTick(n => n + 1) }}>{t('editor.invalidPoint', { n: ed.invalidPoint + 1 })}</button>}
        {copyOnly && <small>{t(conflict ? 'editor.conflict' : inUse && isLocal ? 'route.running' : 'editor.copyNote')}</small>}
        <div className="h-stack">
          {isLocal && <IconButton icon={Trash2} label={t('editor.delete')} className="danger"
            disabled={busy || copyOnly} onClick={() => ed.confirmDelete(true)} />}
          {saved && <IconButton icon={Download} label={t(changed ? 'editor.exportSaved' : 'editor.export')}
            disabled={busy || conflict} onClick={ed.exportRoute} />}
          {isLocal && !copyOnly && <IconButton icon={Copy} label={t('editor.copy')} disabled={!canSave} onClick={() => ed.save(true)} />}
          <button className="button primary fill" disabled={!canSave || (isLocal && !copyOnly && !changed)}
            onClick={() => ed.save(false)}>
            {copyOnly ? <Copy size={16} /> : <Save size={16} />}{t(copyOnly ? 'editor.copy' : 'editor.save')}
          </button>
        </div>
      </div>
    </> : <Blank icon={Route} title={t(home ? 'editor.choose' : 'shell.desktopOnly')}
      action={<button className="link" onClick={() => go('map')}>{t('editor.close')}</button>} />}
  </aside>
}

export function EditorDialog({ ed }: { ed: Editor }) {
  if (!ed.askDelete && ed.switchTo === undefined) return null
  const close = () => { ed.confirmDelete(false); ed.confirmSwitch(undefined) }
  return <Dialog title={t(ed.askDelete ? 'editor.delete' : 'editor.askDiscard')} close={close} busy={ed.busy}
    footer={<>
      <button className="button" disabled={ed.busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button danger" disabled={ed.busy} onClick={ed.askDelete ? ed.deleteRoute : ed.discard}>
        {t(ed.askDelete ? 'common.delete' : 'editor.discard')}
      </button>
    </>}>
    <p>{t(ed.askDelete ? 'editor.deleteHelp' : 'editor.discardHelp', { name: ed.saved?.name ?? '' })}</p>
  </Dialog>
}
