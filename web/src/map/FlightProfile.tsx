import { useEffect, useMemo, useState } from 'react'
import { request } from '../bridge'
import type { Commands } from '../model'
import { flightFloor, manualHold, timedProfile } from './flightPlan'
import { flightDefaults, newWaypoint, validDefaults } from '../routes'
import { Switch } from '../ui'
import { message, metric, t } from '../text'
import { useRouteRelief } from './TerrainMap'
import { verticalHeight } from './relief'
import { clearanceAt, layeredProfile, liftProfile, profilePlot, sampleProfile } from './profileMath'
import type { Editor } from './useEditor'
import './flightProfile.css'

type Query = Commands['planFlight'][0] | Commands['flightLayers'][0]
function useFlightPlan(query?: Query) {
  const [answer, setAnswer] = useState<{ query: Query; plan?: Commands['planFlight'][1]
    bands?: Commands['flightLayers'][1]; error?: string }>()
  useEffect(() => {
    if (!query) return
    let live = true
    const timer = setTimeout(() => {
      const result = 'clearance' in query
        ? request('planFlight', query).then(plan => ({ query, plan }))
        : request('flightLayers', query).then(bands => ({ query, bands }))
      result.then(value => { if (live) setAnswer(value) },
        err => { if (live) setAnswer({ query, error: message(err) }) })
    }, 130)
    return () => { live = false; clearTimeout(timer) }
  }, [query])
  // Only the current draft, height and preserve flag may enable Apply.
  return query && answer?.query === query ? answer : undefined
}

export function FlightProfile({ ed, close }: { ed: Editor; close: () => void }) {
  const [input, setInput] = useState(String(ed.route?.defaults?.aboveGround ?? flightDefaults.aboveGround))
  const [preserve, setPreserve] = useState(true)
  const [flyOver, setFlyOver] = useState(false)
  const [hover, setHover] = useState<number>()
  const [preview, setPreview] = useState(() => !!ed.route?.flightReference && ed.route.points.every(p => !p.altitudeSeconds && !manualHold(p)))
  const patrol = ed.route?.purpose === 'patrol'
  const route = ed.route
  const relief = useRouteRelief(route)
  const points = route?.spatialVersion === 1 && route.flight ? route.points : undefined
  const manual = !!route?.flightReference && points?.some(manualHold)
  // A legacy vertical route will become a timed route on generation. Preview it
  // against the same landing layer that compileHolds will use after saving.
  const timedOrigin = !!route?.flightReference || patrol && preview
  const elevation = useMemo(() => points && timedOrigin
    ? (p: { x: number; y: number }) => p === points[0] ? flightFloor(points[0], relief) : relief?.elevation(p)
    : relief?.elevation, [points, relief, timedOrigin])
  const base = useMemo(() => points && sampleProfile(points, elevation, verticalHeight, relief?.unitsPerMeter, timedOrigin),
    [points, elevation, relief?.unitsPerMeter, timedOrigin])

  const clearance = input === '' ? NaN : Number(input)
  const valid = clearance >= 0 && clearance <= 5000
  const query = useMemo(() => {
    if (!patrol || !route || !base || !relief || ed.invalidPoint >= 0) return
    if (!preview) return { route }
    if (valid) return { route, clearance, preserve, flyOver }
  }, [preview, patrol, route, base, valid, relief, ed.invalidPoint, clearance, preserve, flyOver])
  const answer = useFlightPlan(query)
  const active = answer?.plan
  const showing = !preview || !patrol || !!active
  const profile = useMemo(() => {
    if (!points || !base) return
    if (active) {
      const planned = active.route.points
      const next = sampleProfile(planned, p => p === planned[0] ? flightFloor(planned[0], relief) : relief?.elevation(p),
        verticalHeight, relief?.unitsPerMeter, true)
      if (!next) return
      const projected = layeredProfile(timedProfile(planned, next), active.bands)
      return { ...projected, nodes: active.indices.map(i => projected.nodes[i]) }
    }
    if (!showing) return { ...base, samples: base.samples.map(s => ({ ...s, flight: undefined })) }
    return layeredProfile(route?.flightReference ? timedProfile(points, base) : base, answer?.bands)
  }, [base, points, active, showing, relief, route?.flightReference, answer?.bands])
  const plot = useMemo(() => profile && profilePlot(profile), [profile])
  const risk = useMemo(() => valid && plot?.risk(clearance), [plot, valid, clearance])
  const edit = useMemo(() => !patrol && route && profile && valid && relief && ed.invalidPoint < 0 && validDefaults(route.defaults)
    ? liftProfile(route, profile, clearance, newWaypoint) : undefined, [patrol, route, profile, valid, relief, ed.invalidPoint, clearance])
  if (!route || !points || points.length < 2) return null
  if (!profile || !plot) return <small>{t('profile.limit')}</small>

  const { nodes } = profile
  const { distance, minimum, missing, xs } = plot
  const locked = !!ed.sketch || ed.busy
  const current = nodes[ed.index]
  const sample = hover == null ? undefined : profile.samples[hover]
  const gap = sample && clearanceAt(sample)
  const upper = sample?.layers?.slice(1).find(h => h > (sample.flight ?? Infinity))
  const top = sample?.layers?.at(-1)
  const value = (height?: number) => height == null ? t('common.empty') : metric(height)
  return <div className="flight-profile">
    {patrol && <div>
      <button className="button compact" aria-pressed={!preview} onClick={() => setPreview(false)}>{t('profile.original')}</button>
      <button className="button compact" aria-pressed={preview} onClick={() => setPreview(true)}>{t('profile.plan')}</button>
      <label>{t('profile.height')} <input type="number" min={0} max={5000} step="any" value={input}
        aria-invalid={!valid} onChange={e => { setInput(e.target.value); setPreview(true) }}/></label>
      {manual && <Switch label={t('profile.preserve')} checked={preserve}
        onChange={v => { setPreserve(v); setPreview(true) }}/>}
      {(flyOver || plot.other) && <Switch label={t('profile.flyOver')} checked={flyOver}
        onChange={v => { setFlyOver(v); setPreview(true) }}/>}
    </div>}
    <div><strong>{metric(distance)}</strong>
      {minimum !== Infinity && <span>{t('profile.minimum', { value: metric(minimum) })}</span>}
      <span className="fp-ground">{t(plot.other ? 'profile.baseLayer' : 'profile.ground')}</span>
      {plot.other && <span className="fp-other">{t('profile.other')}</span>}
      {showing && <span className="fp-flight">{t('profile.flight')}</span>}
      {risk && <span className="fp-risk">{t('profile.risk')}</span>}
      {showing && missing && <span className="fp-missing">{t('profile.missing')}</span>}</div>
    <button type="button" disabled={locked} aria-label={t('profile.locate')}
      onPointerLeave={() => setHover(undefined)} onPointerMove={e => {
        const box = e.currentTarget.getBoundingClientRect()
        setHover(plot.sampleIndex(1000 * (e.clientX - box.left) / box.width))
      }}
      onClick={e => {
        const box = e.currentTarget.getBoundingClientRect()
        ed.select(plot.nearest(e.detail ? 1000 * (e.clientX - box.left) / box.width : xs[current] ?? 0, ed.index))
        close()
      }}>
      <svg viewBox="0 0 1000 100" preserveAspectRatio="none" aria-hidden="true">
        <path className="fp-ground" d={plot.ground} />
        {plot.other && <path className="fp-other" d={plot.other} />}
        <path className="fp-flight" d={plot.flight} />
        <path className="fp-flight fp-dots" d={plot.markers} />
        {showing && <path className="fp-missing" d={missing} />}
        {risk && <path className="fp-risk" d={risk} />}
        {current != null && <path className="fp-current" d={`M${xs[current]},0V90`} />}
        {plot.dots[ed.index] && <path className="fp-selected" d={plot.dots[ed.index]} />}
        {sample && hover != null && <path className="fp-probe" d={`M${xs[hover]},0V90`} />}
      </svg>
      {sample && hover != null && <span className="fp-reading" aria-hidden="true"
        style={xs[hover] > 500 ? { left: 6 } : { right: 6 }}>
        {t('profile.reading', { distance: metric(sample.distance), ground: value(sample.ground),
          flight: value(sample.flight), gap: value(gap) })}
        {sample.layers && '\n' + t('profile.surfaces', { values: sample.layers.map(value).join(' / ') })}
        {upper != null && sample.flight != null && '\n' + t('profile.upper', { value: metric(upper - sample.flight) })}
        {top != null && sample.flight != null && sample.flight >= top && '\n' +
          t('profile.over', { value: metric(sample.flight - top) })}
      </span>}
    </button>
    <small>{t('profile.locate')}{plot.under ? ' · ' + t('profile.under') : risk && ' · ' + t('profile.layers')}
      {active && ' · ' + t(manual && preserve ? 'profile.kept' : 'profile.replace')}</small>
    {patrol ? <div className="fp-actions">
      <small>{active ? t('profile.summary', { moving: active.moving, stops: active.stops,
        added: active.route.points.filter(p => p.autoPass).length }) : !preview ? t('profile.guide') :
          query && !answer ? t('profile.planning') : answer?.error ?? t('profile.unavailable')}</small>
      <button type="button" className="button compact" disabled={locked || !active}
        onClick={() => {
          if (!active) return
          ed.commit(active.route, active.indices[ed.index])
          close()
        }}>{t('profile.generate')}</button>
    </div> : <div className="fp-actions"><label>{t('profile.clearance')} <input type="number" min={0} max={5000} step="any" value={input}
      aria-invalid={!valid} onChange={e => setInput(e.target.value)} /></label>
      <button type="button" className="button compact" disabled={locked || !edit || !(edit.raised || edit.inserted) || edit.points.length > 2049}
        onClick={() => edit && ed.commit({ ...route, points: edit.points }, edit.indices[ed.index])}>
        {t('profile.apply', { raised: edit?.raised ?? 0, inserted: edit?.inserted ?? 0 })}</button>
      {!points[0].vertical && <small>{t('profile.takeoff')}</small>}
      {edit && edit.points.length > 2049 && <small>{t('profile.limit')}</small>}
    </div>}
  </div>
}
