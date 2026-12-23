import { createPortal } from 'react-dom'
import { HoldFields, holdLabel } from './FlightControls'
import { flightFloor } from './flightPlan'
import { FlightProfile } from './FlightProfile'
import { routeMeters } from './profileMath'
import { currentDeparture, departures } from './departures'
import { useRouteRelief } from './TerrainMap'
import { verticalHeight } from './relief'
import { useEffect, useRef, useState } from 'react'
import {
  AlertCircle, ArrowDown, ArrowUp, Copy, CornerDownRight, Crosshair, Download,
  Layers, MapPin, MousePointer2, PenLine, Pentagon, Plus, Redo2, RefreshCw, Route,
  ChartSpline, Settings2, Flag, Save, Signpost, Spline, Trash2, Undo2, X,
} from 'lucide-react'
import { ImportRoute } from '../Jobs'
import type { PointKind, Waypoint } from '../model'
import { metric, pointLabel, t } from '../text'
import { Blank, Dialog, Field, IconButton, Numeric, Segments, Switch, type Icon } from '../ui'
import { visibleFeature } from '../visibility'
import { useWorkspace } from '../workspace'
import { campLimits, validWaypoint, waypointLimits, type Editor, type Shape, type Tool } from './useEditor'
import type { Preview } from './usePlan'
import { MixedFields } from './MixedFields'
import { FIGHT_LEASH_M } from '../farmShinyRange'
import { airStop, changeCombat, changePointKind, flightDefaults, flightDraft, hasCircuit, insideAtlas, editorRoutes, searchHint, searchLabel, validDefaults, validVertical } from '../routes'

const tools: [Tool, Icon][] = [
  ['pan', MousePointer2], ['point', MapPin], ['station', Flag], ['insert', CornerDownRight], ['teleport', Signpost],
  ['roads', Spline], ['fences', Pentagon],
]
const tabs = [
  { key: 'list', title: t('editor.list'), icon: Route },
  { key: 'features', title: t('editor.features'), icon: Layers },
] as const

export function EditTools({ ed }: { ed: Editor }) {
  if (!ed.route) return null
  return <div className="edit-tools float" role="toolbar" aria-label={t('editor.mapTools')}>
    {tools.filter(([key]) => (key !== 'station' || ed.route?.farmVersion) && (!ed.route?.spatialVersion || (key !== 'roads' && key !== 'fences' &&
      (key !== 'teleport' || ed.index === 0)))).map(([tool, icon]) =>
      <ToolButton key={tool} icon={icon} label={t('editor.' + tool)}
        disabled={ed.busy || !!ed.sketch || (['teleport', 'insert'].includes(tool) && !ed.current)
          || (tool === 'teleport' && !!ed.route?.farmVersion && ed.index !== 0)}
        active={ed.tool === tool} onClick={() => ed.switchTool(tool)} />)}
    {ed.group === 'shiny' && ed.current?.station && <>
      <ToolButton icon={Pentagon} label={t('editor.inner')} disabled={ed.busy || !!ed.sketch} onClick={() => ed.drawZone('inner')}/>
      {ed.current.station.search !== 'rotate' && <ToolButton icon={Spline} label={t('editor.sweep')}
        disabled={ed.busy || !!ed.sketch} onClick={() => ed.drawZone('sweep')}/>}
    </>}
    <span className="divider" />
    <ToolButton icon={Undo2} label={t('editor.undo')} disabled={!ed.canUndo || ed.busy} onClick={ed.undo} />
    <ToolButton icon={Redo2} label={t('editor.redo')} disabled={!ed.canRedo || ed.busy} onClick={ed.redo} />
  </div>
}
function ToolButton({ icon, label, ...props }: React.ComponentProps<typeof IconButton>) {
  return <span className="edit-tool">
    <IconButton {...props} icon={icon} label={label} title={undefined}/>
    <span aria-hidden="true" className="tool-bubble">{label}</span>
  </span>
}

export function EditHint({ ed }: { ed: Editor }) {
  if (ed.sketch) return <div className="edit-hint float">
    <span>{t(ed.sketch.zone ? 'editor.vertexHelp' : ed.sketch.type === 'fences' ? 'map.drawFence' : 'map.drawRoad')}</span>
    <small>{t('map.featureCount', { n: ed.sketch.points.length })}</small>
    <button className="button compact" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
    <button className="button primary compact" disabled={ed.sketch.points.length < ed.minVertices}
      title={t(ed.minVertices === 3 ? 'map.minFence' : 'map.minRoad')} onClick={ed.finishSketch}>{t('map.finish')}</button>
  </div>
  if (ed.tool === 'pan' || !ed.route) return null
  const text = ed.tool === 'station' ? 'editor.placeStation' : ed.tool === 'point' ? 'map.clickAdd' : ed.tool === 'insert' ? 'map.clickInsert' : 'map.clickTp'
  return <div className="edit-hint float">
    <span>{t(text)}</span>
    <button className="link" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
  </div>
}
export function PlanInfo({ preview, units }: { preview: Preview; units?: number }) {
  const { plan, error, loading, replan } = preview
  const gaps = plan?.legs.concat(plan.circuits ?? []).filter(leg => leg.gap) || []
  if (error) return <div className="warning h-stack"><span className="fill">{error}</span>
    <IconButton label={t('editor.replan')} onClick={replan} icon={RefreshCw} /></div>
  if (loading) return <small>{t('editor.previewing')}</small>
  if (!plan) return null
  return <div className="preview-info">
    <span>{t('editor.plan')} · {metric(routeMeters(plan.distance, units))}</span>
    {gaps.length > 0 && <div className="route-gaps">
      <strong>{t('editor.gap', { n: gaps.length })}</strong>
      {gaps.map((leg, i) => <div key={i}>{leg.circuit ? t('editor.gapCircuit', { n: leg.from + 1 }) : t('editor.gapBetween', { from: leg.from + 1, to: leg.to + 1 })}</div>)}
    </div>}
  </div>
}

function StationFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const station = wp.station
  const route = ed.route!
  const mixed = route.farmVersion === 1
  const shiny = mixed && station?.combat === 's'
  const boss = station?.mode === 'boss'
  const circuit = station && hasCircuit(station)
  const timedRing = mixed && route.farmOrigin === 'v92-farm' && !shiny && !boss && station?.closedSweep && circuit
  const secondsLabel = timedRing ? 'mixed.visitSeconds' : shiny ? 'mixed.searchSeconds' : 'editor.secondsLabel'
  function patch(change: Partial<NonNullable<Waypoint['station']>>, group?: string) {
    if (station) ed.patch({ station: { ...station, ...change } }, group)
  }
  function campField(k: keyof typeof campLimits | 'laps') {
    const value = station?.[k] ?? (k === 'laps' ? 1 : k === 'bossRespawnS' ? 60 : 5)
    const limits = k === 'laps' ? { min: mixed ? 0 : 1, max: 20, step: 1 } : campLimits[k]
    return <Field key={k} label={t('farm.' + k)}>
      <input type="number" key={value} {...limits} required defaultValue={value} onBlur={e => {
        const input = e.currentTarget
        if (!input.value || !input.validity.valid) input.value = String(value)
        else if (input.valueAsNumber !== value) patch({ [k]: input.valueAsNumber }, 'station-' + k)
      }}/>
      <small className="camp-error" role="alert">
        {t(limits.step === 1 ? 'common.integerRange' : 'common.numberRange', limits)}
      </small>
    </Field>
  }
  return <section className={'station-controls' + (station ? ' configured' : '')}>
    <div className="station-mode station-main">
      <label className="station-toggle" title={t(station ? 'farm.unset' : 'farm.set')}>
        <input type="checkbox" checked={!!station} onChange={e => ed.patch(e.target.checked
          ? { kind: 'stop', station: { seconds: 30, soft: 0, hard: 0,
              ...(mixed ? { search: 'sweep', combat: 'normal', closedSweep: true } : {}) } } : { station: null })}/>
        {t(station ? 'farm.base' : 'farm.set')}
      </label>
      {mixed && station && <Segments label={t('mixed.combat')} value={station.combat ?? 'normal'}
        onChange={combat => ed.patch({ station: changeCombat(station, combat) })}
        items={(['normal', 's'] as const).map(key => ({ key, title: t('mixed.' + key) }))}/>}
    </div>
    {station && <>
      <div className="station-mode"><small>{t('farm.mode')}</small>
        <Segments label={t('farm.mode')} value={station.mode ?? 'auto'}
          items={['auto', 'boss', 'normal'].map(key => ({ key, title: t('farm.mode.' + key) }))}
          onChange={mode => patch({ mode })}/>
      </div>
      {mixed && <div className="station-mode"><small>{t('mixed.search')}</small>
        <Segments label={t('mixed.search')} value={station.search ?? 'sweep'} onChange={search => patch({ search })}
          items={[{ key: 'sweep', title: t(shiny ? 'mixed.vertexSearch' : 'mixed.sweep') },
            { key: 'rotate', title: t('mixed.rotate') }] as const}/>
      </div>}
      {mixed && <small className="station-policy">{t(searchHint(station))}</small>}
      <div className="station-values">
        {(['seconds', 'soft', 'hard'] as const).map(k => <Field key={k} label={t(k === 'seconds' ? secondsLabel : 'editor.' + k)}>
          <Numeric min={k === 'seconds' && !mixed ? 1 : 0} max={k === 'seconds' ? 600 : 500} step={1}
            value={station[k]} onChange={value => patch({ [k]: value }, 'station-' + k)}/>
        </Field>)}
        {(!!station.sweep?.length || station.laps === 0) && station.search !== 'rotate' && campField('laps')}
      </div>
      {timedRing && <small>{t('mixed.visitHelp', { sec: Math.max(45, station.seconds) })}</small>}
      {station.hard > 0 && station.soft >= station.hard && <small className="danger">{t('farm.zoneError')}</small>}
      <div className="station-values">
        {(['inner', 'outer', 'sweep'] as const).map(k => k === 'sweep' && station.search === 'rotate' ? null :
          <div className="station-zone" key={k}>
          <button type="button" title={t('farm.' + k)} onClick={() => ed.drawZone(k)}>
            {k === 'sweep' ? <Spline size={14}/> : <Pentagon size={14}/>}
            {t('editor.' + k)} <b>{station[k]?.length || '+'}</b>
          </button>
          {!!station[k]?.length && <IconButton icon={X} label={t('farm.remove') + t('editor.' + k)}
            onClick={() => patch({ [k]: undefined })}/>}
        </div>)}
      </div>
      {station.search !== 'rotate' && <>
        {(station.inner?.length || station.soft > 0) && <button type="button" className="link"
          onClick={ed.suggestCircuit} disabled={ed.invalidPoint >= 0 || ed.busy}>{t('editor.autoRing')}</button>}
        {!!station.sweep?.length && !station.closedSweep && (station.sweep[0].x !== station.sweep.at(-1)?.x || station.sweep[0].y !== station.sweep.at(-1)?.y) && <small>{t('editor.legacySweep')}</small>}
      </>}
      <div className="station-notes">
        {shiny && boss && <div className="station-daily">
          {campField('bossDailyLimit')}<small>{t('mixed.bossS')}</small>
        </div>}
        {!shiny && station.mode !== 'normal' && <div className="station-camp">
          <small>{t('farm.camp')}</small>
          <div className="station-values">
            {campField('bossCampKills')}{campField('bossDailyLimit')}{campField('bossRespawnS')}
          </div>
        </div>}
        <div className="station-help">
          {station.mode !== 'normal' && <small>{t(shiny ? 'mixed.modeHelpS' : 'farm.modeHelp')}</small>}
          {mixed && <small>{t(shiny ? 'mixed.searchHelp' : 'mixed.normalHelp', { m: FIGHT_LEASH_M })}</small>}
          <small>{t(station.search === 'rotate' ? 'mixed.fenceHelp' : 'farm.drawHelp')}</small>
          {!shiny && station.mode !== 'normal' && <small>{t('farm.campHelp')}</small>}
        </div>
      </div>
    </>}
  </section>
}

function StartPicker({ ed }: { ed: Editor }) {
  const { home } = useWorkspace()
  const route = ed.route!
  const relief = useRouteRelief(route)
  const starts = departures(relief?.teleports ?? [], home?.routes ?? [], route.mapId, route.mapVersion)
  const first = route.points[0]
  const selected = currentDeparture(starts, first?.teleport)
  return <Field label={t('editor.origin')}>
    <select value={selected?.id ?? (first?.teleport ? 'existing' : '')} onChange={e => {
      const start = starts.find(item => item.id === e.target.value)
      if (start) ed.chooseStart(start)
      else if (!e.target.value) ed.patch({ teleport: null, bossName: null, bossLocale: null }, '', 0)
    }}>
      <option value="">{t('editor.noOrigin')}</option>
      {first?.teleport && !selected && <option value="existing" disabled>{t('editor.existingPin')}</option>}
      {(['tp','boss'] as const).map(kind => <optgroup key={kind} label={t('kibo.' + kind)}>
        {starts.filter(item => item.kind === kind).map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
      </optgroup>)}
    </select>
  </Field>
}

function AddPoints({ ed }: { ed: Editor }) {
  const { home } = useWorkspace()
  const relief = useRouteRelief(ed.route)
  const [x, setX] = useState('')
  const [y, setY] = useState('')
  const route = ed.route!
  const p = { x: Number(x), y: Number(y) }
  const ready = !!x && !!y && home && insideAtlas(p, home.atlas)
  const ground = ready ? relief?.elevation(p) : undefined
  const d = route.defaults ?? flightDefaults
  const update = (key: keyof typeof d, value: number) =>
    ed.commit({ ...route, defaults: { ...d, [key]: value } }, ed.index, 'defaults.' + key)
  return <fieldset disabled={!!ed.sketch} className="stack add-points">
    {route.spatialVersion && <>
      <Field label={t('editor.nextPoint')}>
        <select value={ed.nextKind} onChange={e => {
          ed.setPointKind(e.target.value === 'pass' ? 'pass' : 'stop')
          if (ed.tool !== 'insert') ed.switchTool('point')
        }}>
          <option value="pass">{t('kind.pass')}</option>
          <option value="stop">{t(route.purpose === 'farm_shiny' ? 'editor.combat' : 'editor.pausePoint')}</option>
        </select>
      </Field>
      <div>
        {!route.flightReference && <small className={validDefaults(d) ? undefined : 'danger'}>{t('editor.defaults', { height: d.aboveGround, radius: d.radius, tolerance: d.tolerance })}</small>}
        <div className="point-position">
          <Field label={t(route.flightReference ? 'profile.height' : 'editor.relative')}><Numeric value={d.aboveGround} min={0} max={5000} onChange={v => update('aboveGround', v)}/></Field>
          <Field label={t('editor.radius')}><Numeric value={d.radius} {...waypointLimits.radius} onChange={v => update('radius', v)}/></Field>
          {!route.flightReference && <Field label={t('editor.tolerance')}><Numeric value={d.tolerance} min={Number.MIN_VALUE} onChange={v => update('tolerance', v)}/></Field>}
        </div>
      </div>
    </>}
    <div>
      <h3>{t('editor.exact')}</h3>
      <div className="point-position">
        <Field label={t('editor.x')}><input type="number" step="any" value={x} onChange={e => setX(e.target.value)}/></Field>
        <Field label={t('editor.y')}><input type="number" step="any" value={y} onChange={e => setY(e.target.value)}/></Field>
        <Field label={t('map.groundZ')}><input readOnly value={ground?.toFixed(1) ?? '—'}/></Field>
      </div>
      {x && y && !ready && <small className="danger">{t('map.outside')}</small>}
      <div className="actions">
        <button className="button compact" disabled={!ready} onClick={() => ed.insertAt(p, route.points.length, ed.nextKind, true)}>{t('editor.append')}</button>
        <button className="button compact" disabled={!ready || !ed.current} onClick={() => ed.insertAt(p, ed.index + 1, ed.nextKind, true)}>{t('editor.after')}</button>
      </div>
    </div>
  </fieldset>
}

function VerticalFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const ground = useRouteRelief(ed.route)?.elevation(wp)
  const [manual, setManual] = useState('')
  const target = wp.vertical
  const relative = target?.aboveGround != null
  const tolerance = target?.tolerance ?? 3
  const z = verticalHeight(wp, ground)
  const agl = ground != null && z != null ? z - ground : undefined
  const converted = relative ? z : agl
  const minimum = relative ? -2000 : 0
  const convertible = converted != null && converted >= minimum && converted <= 5000
  function changeReference(value: number) {
    setManual('')
    ed.patch({ vertical: relative ? { z: value, tolerance } : { aboveGround: value, tolerance } })
  }
  return <div className="point-flight">
    <Field label={t('editor.reference')}>
      <select value={relative ? 'aboveGround' : 'z'} disabled={!convertible}
        onChange={() => { if (convertible) changeReference(converted) }}>
        <option value="z">{t('editor.absolute')}</option>
        <option value="aboveGround">{t('editor.relative')}</option>
      </select>
    </Field>
    <Field label={t('editor.targetZ')}>
      <Numeric value={target?.aboveGround ?? target?.z ?? NaN} min={relative ? 0 : -2000} max={5000}
        onChange={v => ed.patch({ vertical: relative ? { aboveGround: v, tolerance } : { z: v, tolerance } }, 'vertical')}/>
    </Field>
    <Field label={t('editor.tolerance')}>
      <Numeric value={tolerance} min={Number.MIN_VALUE} onChange={v => ed.patch({ vertical: relative
        ? { aboveGround: target?.aboveGround ?? NaN, tolerance: v } : { z: target?.z ?? NaN, tolerance: v } }, 'tolerance')}/>
    </Field>
    <small>{t('editor.heights', { z: z != null && Number.isFinite(z) ? z.toFixed(1) : '—', agl: agl != null && Number.isFinite(agl) ? agl.toFixed(1) : '—' })}</small>
    {!convertible && <div className="manual-height">
      <div>{t('editor.manualHeight')}</div>
      <Field label={t(relative ? 'editor.absolute' : 'editor.relative')}>
        <input type="number" step="any" min={minimum} max={5000} value={manual} onChange={e => setManual(e.target.value)}/>
      </Field>
      <button type="button" className="button compact" disabled={!manual || !(Number(manual) >= minimum && Number(manual) <= 5000)}
        onClick={() => changeReference(Number(manual))}>{t('common.apply')}</button>
    </div>}
  </div>
}

function PointFields({ ed, wp, preview }: { ed: Editor; wp: Waypoint; preview: Preview }) {
  const relief = useRouteRelief(ed.route)
  const { patch } = ed
  const xyz = ed.route?.spatialVersion === 1
  const timed = ed.route?.flightReference === 900
  const mixed = ed.route?.farmVersion === 1
  const shiny = ed.route?.purpose === 'farm_shiny'
  const heightSource = t(wp.height != null ? 'editor.estimatedHeight' : relief ? 'map.groundZ' : 'editor.unknownHeight')
  const canCamp = ed.group === 'shiny' && (mixed || wp.travel === 'ground') && (wp.kind === 'stop' || wp.kind === 'pass')
  return <fieldset disabled={!!ed.sketch} className="waypoint-body" aria-label={t('editor.details')}>
    <div className="point-position">
      <Field label={t('editor.x')}><Numeric value={wp.x} onChange={x => patch({ x }, 'x')}/></Field>
      <Field label={t('editor.y')}><Numeric value={wp.y} onChange={y => patch({ y }, 'y')}/></Field>
      {xyz && <Field label={t('map.groundZ')}><input readOnly value={(timed && !ed.index ? flightFloor(wp, relief) : relief?.elevation(wp))?.toFixed(1) ?? '—'}/></Field>}
      {!xyz && <Field label={t('editor.z', { source: heightSource })}>
        <input type="number" step="any" value={wp.height ?? ''} placeholder={relief?.elevation(wp)?.toFixed(1) ?? t('editor.unknownHeight')}
          onChange={e => patch({ height: Number.isFinite(e.target.valueAsNumber) ? e.target.valueAsNumber : null }, 'height')}/>
      </Field>}
    </div>
    <div className="point-travel">
      <Field label={t('editor.kind')}>
        <select value={wp.kind} disabled={mixed && !!wp.station} onChange={e => patch(changePointKind(e.target.value as PointKind))}>
          {(mixed ? ['stop', 'pass', 'interact'] : xyz ? ed.index === 0 ? ['takeoff'] : ['stop', 'pass'] : ['stop', 'pass', 'interact', 'takeoff', 'land']).map(kind =>
            <option key={kind} value={kind}>{t(xyz && !shiny && kind === 'stop' ? 'editor.pausePoint' : shiny && kind === 'stop' ? 'editor.combat' : 'kind.' + kind)}</option>)}
        </select>
      </Field>
      <Field label={t('editor.radius')}>
        <Numeric value={wp.radius} {...waypointLimits.radius} onChange={radius => patch({ radius }, 'radius')}/>
      </Field>
      {!xyz && <>{!mixed && <Field label={t('editor.travel')}>
        <select value={wp.travel} onChange={e => patch({ station: null, travel: e.target.value as Waypoint['travel'] })}>
          <option value="ground">{t('travel.ground')}</option>
          <option value="air">{t('travel.air')}</option>
        </select>
      </Field>}
      <Field label={t('editor.layer')}><Numeric value={wp.layer} {...waypointLimits.layer}
        onChange={layer => patch({ layer }, 'layer')}/></Field></>}
      {xyz && !shiny && airStop(wp, ed.index) && <Field label={t('editor.dwell')}><Numeric value={wp.dwellSeconds ?? 0} min={0} max={600}
        onChange={dwellSeconds => patch({ dwellSeconds }, 'dwell')}/></Field>}
    </div>
    {wp.kind === 'interact' && <Field label={t('editor.interaction')} help={t('editor.interactionHint')}>
      <input value={wp.interaction} onChange={e => patch({ interaction: e.target.value }, 'interaction')}/>
    </Field>}
    {xyz && !timed && ed.index === 0 && <Switch label={t('editor.climbTarget')} checked={!!wp.vertical}
      onChange={enabled => {
        const { aboveGround, tolerance } = ed.route?.defaults ?? flightDefaults
        patch({ vertical: enabled ? { aboveGround, tolerance } : null })
      }}/>}
    {timed ? <HoldFields key={ed.index} ed={ed} wp={wp}/> : mixed ? <><MixedFields key={ed.index} ed={ed} steps={preview.plan?.steps?.[ed.index]}/>
      {wp.vertical && <VerticalFields ed={ed} wp={wp}/>}</> : xyz ? (ed.index > 0 || wp.vertical) && <VerticalFields ed={ed} wp={wp}/>
      : (wp.travel === 'air' || wp.kind === 'takeoff' || wp.kind === 'land') && <small>{t('editor.airHelp')}</small>}
    {xyz && !timed && !shiny && ed.index > 0 && <Switch label={t('editor.stationaryAltitude')} checked={!!wp.stationaryAltitude}
      onChange={enabled => patch({ stationaryAltitude: enabled || undefined })}/>}
    {xyz && !timed && airStop(wp, ed.index) && <>
      <Switch label={t('editor.calibrateGround')} checked={!!wp.calibrateGround}
        onChange={enabled => patch({ calibrateGround: enabled || undefined })}/>
      {wp.calibrateGround && <small>{t('editor.calibrateGroundHint')}</small>}
    </>}
    {canCamp && <StationFields ed={ed} wp={wp}/>}
    {(!xyz && !mixed || !ed.index) && <div className="point-transfer">
      <span className="line fill copy" title={wp.teleport ? pointLabel(wp.teleport, relief) : t('editor.tpHint')}>
        {wp.teleport ? (wp.bossName || t('editor.teleportLabel')) + ' · ' + pointLabel(wp.teleport, relief) : t('editor.teleportLabel')}
      </span>
      <button type="button" className="link" title={t('editor.tpHint')} onClick={() => ed.switchTool('teleport')}>
        <Signpost size={14}/>{t('editor.setTp')}
      </button>
      {wp.teleport && <IconButton icon={Trash2} label={t('editor.removeTp')} onClick={() => patch({ teleport: null, bossName: null })}/>}
    </div>}
  </fieldset>
}
function WaypointList({ ed, revealTick, preview }: { ed: Editor; revealTick: number; preview: Preview }) {
  const relief = useRouteRelief(ed.route)
  const route = ed.route!
  const [expandedIndex, setExpandedIndex] = useState<number | null>(null)
  const initial = useRef({ index: ed.index, focus: ed.focus, revealTick, selected: ed.selection })
  const itemRefs = useRef<(HTMLLIElement | null)[]>([])
  useEffect(() => {
    const prev = initial.current
    if (prev.index !== ed.index || prev.focus !== ed.focus || prev.revealTick !== revealTick || prev.selected !== ed.selection)
      setExpandedIndex(ed.index >= 0 ? ed.index : null)
    initial.current = { index: ed.index, focus: ed.focus, revealTick, selected: ed.selection }
  }, [ed.index, ed.focus, revealTick, ed.selection])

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
  const fixedStart = !!(route.spatialVersion || route.farmVersion)
  return <ul className="waypoint-list" aria-label={t('editor.pointPicker')}>
    {route.points.map((wp, i) => {
      const active = ed.index === i
      const expanded = active && expandedIndex === i
      const valid = validWaypoint(wp) && (!route.spatialVersion || validVertical(wp, i, route.flightReference))
      const coords = Number.isFinite(wp.x) && Number.isFinite(wp.y) ? pointLabel(wp, relief) : t('common.empty')
      return <li
        key={wp.pointId ?? i}
        ref={el => { itemRefs.current[i] = el }}
        className={'waypoint-item' + (active ? ' active' : '') + (expanded ? ' expanded' : '') + (valid ? '' : ' invalid')}
      >
        <div className="waypoint-row">
          <button type="button" className="waypoint-head" aria-expanded={expanded} disabled={!!ed.sketch}
            title={[t(expanded ? 'editor.collapsePoint' : 'editor.expandPoint'), wp.interaction, coords].filter(Boolean).join(' · ')}
            onClick={() => toggle(i)}>
            <span className="waypoint-index">{i + 1}</span>
            <span className="waypoint-kind line">{route.farmVersion && wp.interaction ? wp.interaction :
              ed.group === 'shiny' && wp.station ? t('farm.base') : wp.interaction || t(route.purpose === 'farm_shiny' && wp.kind === 'stop' ? 'editor.combat' : 'kind.' + wp.kind)}</span>
            <span className="waypoint-coords line">{coords}</span>
            {wp.teleport && <Signpost size={14} className="waypoint-tp" aria-label={t('map.teleport')}/>}
            {!valid && <AlertCircle size={15} className="danger" aria-label={t('editor.invalidPoint', { n: i + 1 })}/>}
            <span className={'waypoint-mode ' + wp.travel}>
              {route.flightReference && (wp.holdTarget || wp.altitudeSeconds) ? holdLabel(wp) :
                route.farmVersion && wp.station ? [t(searchLabel(wp.station)), t('mixed.' + wp.station.combat)].join(' · ') :
                route.farmVersion && wp.actions?.length ? wp.actions.map(a => t('mixed.' + a.kind) +
                  (a.seconds != null ? ' ' + a.seconds + t('mixed.sec') : '')).join(' · ') :
                wp.calibrateGround ? t('editor.calibrateGround') : ed.group === 'shiny' && wp.station ? t('farm.mode.' + (wp.station.mode ?? 'auto'))
                : wp.interaction && (wp.kind === 'takeoff' || wp.kind === 'land' || wp.kind === 'interact')
                  ? t('kind.' + wp.kind) : t('travel.' + wp.travel)}
            </span>
          </button>
          {expanded && <div className="actions">
            <IconButton icon={Crosshair} label={t('editor.selection')} disabled={!!ed.sketch} onClick={() => ed.select(i)}/>
            <IconButton icon={ArrowUp} label={t('common.up')} disabled={!i || (fixedStart && i === 1) || !!ed.sketch} onClick={() => ed.shift(i - 1)}/>
            <IconButton icon={ArrowDown} label={t('common.down')} disabled={i === last || (fixedStart && !i) || !!ed.sketch} onClick={() => ed.shift(i + 1)}/>
            <IconButton icon={Trash2} label={t('common.delete')} className="danger" disabled={!!ed.sketch || (fixedStart && !i && last > 0)} onClick={ed.removePoint}/>
          </div>}
        </div>
        {expanded && <PointFields key={route.points.length} ed={ed} wp={wp} preview={preview}/>}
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
  const [popup, show] = useState<'setup' | 'points' | 'profile'>()
  const close = () => show(undefined)
  const [revealTick, setRevealTick] = useState(0)
  const { route, current, busy, saved, copyOnly, inUse, conflict, changed, canSave } = ed
  const isLocal = saved?.source === 'local'
  const shiny = ed.group === 'shiny'
  const issue = preview.plan?.heightIssue
  const species = route?.farmOptions?.rotation?.target_species ?? route?.v92Profile?.target_species
  const targets = Array.isArray(species)
    ? [...new Set(species.filter((v): v is string => typeof v === 'string').map(v => v.trim()).filter(Boolean))] : []
  const library = editorRoutes(home?.routes, home?.atlas.id, ed.group)
  return <aside className="inspector editor">
    {(visibleFeature('farm_shiny') || shiny) && <fieldset className="editor-groups" disabled={busy || !home}>
      <Segments<'shiny' | 'patrol'> label={t('editor.routeType')} value={ed.group}
        items={[{ key: 'patrol', title: t('editor.patrolLines') }, { key: 'shiny', title: t('editor.shinyLines') }]}
        onChange={group => {
          if (group === ed.group) return
          const rows = editorRoutes(home?.routes, home?.atlas.id, group)
          const next = rows.find(row => !row.flight || row.spatialVersion || row.purpose === 'farm_mixed')
          ed.selectRoute(next?.id ?? '', group === 'shiny')
        }} />
    </fieldset>}
    <div className="editor-head">
      <label htmlFor="editor-route">{t('editor.routes')}</label>
      <select id="editor-route" disabled={busy || !home} value={saved?.id || ''} aria-label={t('editor.choose')}
        onChange={e => ed.selectRoute(e.target.value)}>
        <option value="" disabled>{t('editor.new')}</option>
        {library.map(summary => <option key={summary.id} value={summary.id}>
          {summary.name} · {t('task.' + summary.source)}
        </option>)}
      </select>
      <div className="actions">
        <ImportRoute compact onImported={edit}/>
        <IconButton icon={Plus} label={t('editor.create')} disabled={busy || !home} onClick={() => ed.selectRoute('')}/>
      </div>
    </div>
    {route && home ? <>
      {shiny && issue != null && <button className="link warn-ink" disabled={busy || !!ed.sketch}
        onClick={() => { ed.setSection('list'); ed.select(issue); setRevealTick(n => n + 1) }}>
        {t('mixed.heightIssue', { n: issue + 1 })}
      </button>}
      <fieldset className="editor-actions" disabled={busy || !!ed.sketch}>
        <button onClick={() => show('setup')}><Settings2 size={15}/>{t('editor.setup')}</button>
        <button onClick={() => show('points')}><Crosshair size={15}/>{t('editor.addOptions')}</button>
        {route.spatialVersion && <button disabled={route.points.length < 2} onClick={() => show('profile')}>
          <ChartSpline size={15}/>{t('profile.title')}</button>}
      </fieldset>
      <div className="caption editor-summary">
        <small>{t('editor.pointCount', { n: route.points.length })}</small>
        <PlanInfo preview={preview} units={home.atlas.unitsPerMeter}/>
      </div>
      {popup && createPortal(<div className={'editor editor-popup ' + popup}>
        <Dialog title={t(popup === 'profile' ? 'profile.title' : popup === 'points' ? 'editor.addOptions' : 'editor.setup')}
          close={close} footer={<button className="button primary" onClick={close}>{t('common.close')}</button>}>
          {popup === 'profile' ? <FlightProfile ed={ed} close={close}/> : popup === 'points' ? <AddPoints ed={ed}/> : <>
            <div className="editor-name">
              <Field label={t('editor.name')}>
                <input maxLength={100} value={route.name} onChange={e => ed.commit({ ...route, name: e.target.value }, ed.index, 'name')}/>
              </Field>
            </div>
            {!shiny && !route.id && !route.points.length && <Field label={t('editor.routeType')}>
              <select value={route.spatialVersion ? 'air' : 'ground'} onChange={e => {
                ed.setPointKind(undefined)
                ed.switchTool('point')
                ed.commit(e.target.value === 'air' ? { ...flightDraft(route, 'patrol'), flightReference: 900 } :
                  { ...route, flight: false, flightReference: null, spatialVersion: null, defaults: undefined, previewOnly: false })
              }}>
                <option value="ground">{t('editor.groundRoute')}</option>
                <option value="air">{t('editor.xyzPatrol')}</option>
              </select>
            </Field>}
            <StartPicker ed={ed}/>
            {route.loop && <button className="link" onClick={() => ed.commit({ ...route, loop: false })}>{t('editor.openLoop')}</button>}
            {route.farmVersion && <small>{t('farm.editSettingsHint')}</small>}
            {route.farmVersion && targets.length > 0 && <small>{t('farm.species', { names: targets.join('、') })}</small>}
            {route.farmVersion && <small className="mixed-notice">{t(!changed && saved?.previewReason || 'mixed.runHelp')}</small>}
            {route.spatialVersion && <small>{t(route.flightReference ? 'profile.guide' : 'editor.xyzPreview')} {t(route.purpose === 'farm_shiny' ? 'editor.shinyGuide' : 'editor.patrolGuide')}</small>}
            {current && route.points.some(p => p.layer !== current.layer) &&
              <Switch label={t('editor.filterLayer', { n: current.layer })}
                checked={ed.visibleLayer != null} onChange={ed.filterLayer} />}
            {home.atlas.version !== route.mapVersion && <div className="warning stack compact-stack">
              <span>{t('map.outsideVersion')}</span>
              <button className="link" title={t('map.syncHint')}
                onClick={() => ed.commit({ ...route, mapVersion: home.atlas.version })}>{t('map.restore')}</button>
            </div>}
          </>}
        </Dialog>
      </div>, document.body)}
      <div className="panel-scroll">
        <fieldset disabled={busy}>
          <section className="panel-section stack">
            {!route.spatialVersion && <Segments items={tabs} value={ed.section} label={t('editor.section')}
              onChange={next => { if (!ed.sketch) ed.setSection(next) }} />}
            {!route.spatialVersion && ed.section === 'features' ? <Shapes ed={ed} /> : route.points.length > 0 ?
              <WaypointList key={route.id} ed={ed} revealTick={revealTick} preview={preview} /> :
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
