import { useState } from 'react'
import { useSnapshot } from '../bridge'
import type { Waypoint } from '../model'
import { maxReferenceSeconds } from '../routes'
import { t } from '../text'
import { Field, Numeric, Segments } from '../ui'
import { holdStart, holdOffset } from './flightPlan'
import { distanceTime, duration, flightTime, meters } from './flightTime'
import { useRouteRelief } from './TerrainMap'
import type { Editor } from './useEditor'

type Mode = 'stop' | 'smooth'
type Unit = 'meters' | 'reference' | 'local'
const rounded = (n: number) => Number(n.toFixed(8))

export function holdLabel(p: Waypoint) {
  const target = p.holdTarget
  if (target) return t(target.z != null ? 'profile.zLabel' : 'profile.groundLabel',
    { n: Number((target.z ?? target.aboveGround!).toFixed(2)) })
  const s = p.altitudeSeconds ?? 0
  const dist = p.holdMeters ?? meters(s, p.altitudeMode ?? 'stop')
  return t(dist ? 'profile.mLabel' : 'profile.sLabel', { n: Number((dist || s).toFixed(3)) })
}

export function LiftMode({ mode, canMove, change }: {
  mode: Mode; canMove: boolean; change: (mode: Mode) => void
}) {
  return <div className="lift-mode">
    <span>{t('editor.altitudeMode')}</span>
    <Segments<Mode> label={t('editor.altitudeMode')} value={mode}
      items={[{ key: 'stop', title: t('mixed.stop') }, { key: 'smooth', title: t('mixed.smooth'), disabled: !canMove }]}
      onChange={next => { if (next !== mode) change(next) }}/>
  </div>
}

// A unit change is presentation only. Signed seconds stay in the shared 900-speed format.
export function LiftInput({ seconds, mode, direction, amount, change }: {
  seconds: number; mode: Mode; direction?: 1 | -1; amount?: number | null
  change: (seconds: number, unit: Unit, input: number) => void
}) {
  const snapshot = useSnapshot()
  const panel = snapshot?.flightSpeed
  const sign = direction ?? 1
  const speed = panel ?? 900
  const distance = (s: number) => sign * meters(sign * s, mode)
  const local = (s: number, inverse = false) => sign * flightTime(sign * s, mode, mode, speed, inverse)
  const measured = mode === 'smooth' ? snapshot?.flightMovingRate : snapshot?.flightStopRate
  const estimate = amount != null ? sign * distanceTime(sign * amount, mode, speed, measured) : local(seconds)
  const tiny = seconds !== 0 && distance(seconds) === 0
  const [selected, select] = useState<Unit>(amount == null && seconds !== 0 ? 'reference' : 'meters')
  const unit = selected === 'local' && (!panel || panel === 900) ? 'reference' : selected
  const convert = (s: number) => unit === 'meters' ? sign * meters(sign * s, mode) : unit === 'reference' ? s : local(s)
  const value = unit === 'meters' ? amount ?? distance(seconds) : unit === 'local' ? estimate : seconds
  const label = t(unit === 'meters' ? 'profile.meters' : unit === 'reference' ? 'profile.base' : 'editor.localSeconds',
    { n: Math.round(speed) })
  return <div className="lift-entry">
    <Field label={label}>
      <Numeric key={unit} min={direction ? .001 : convert(-maxReferenceSeconds)} max={convert(maxReferenceSeconds)} value={value}
        onChange={v => change(rounded(unit === 'meters' ? sign * duration(sign * v, mode)
          : unit === 'local' ? local(v, true) : v), unit, v)}/>
    </Field>
    <Segments<Unit> label={t('profile.unit')} value={unit} onChange={select}
      items={[{ key: 'meters', title: t('profile.unitMeters') }, { key: 'reference', title: t('mixed.sec') },
        ...(panel && panel !== 900 ? [{ key: 'local' as const, title: t('profile.local') }] : [])]}/>
    {tiny && <small>{t('profile.tap', { s: seconds })}</small>}
    {Math.abs(seconds) > maxReferenceSeconds && <small className="warn-ink">{t('profile.limitHold')}</small>}
  </div>
}

export function HoldFields({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const snapshot = useSnapshot()
  const speed = snapshot?.flightSpeed ?? 900
  const seconds = wp.altitudeSeconds ?? 0
  const mode = wp.altitudeMode ?? 'stop'
  const last = ed.index === ed.route!.points.length - 1
  const terrain = useRouteRelief(ed.route)
  const start = holdStart(ed.route!.points, ed.index, terrain)
  const offset = holdOffset(ed.route!.points, ed.index, terrain, start)
  const measured = mode === 'smooth' ? snapshot?.flightMovingRate : snapshot?.flightStopRate
  function patch(values: Partial<Waypoint>, group?: string) {
    ed.patch({ ...values, autoHold: undefined }, group)
  }
  const pin = wp.holdTarget
  const control = !pin ? 'time' : pin.z != null ? 'z' : 'clearance'
  const distance = wp.holdMeters ?? meters(seconds, mode)
  const estimate = distanceTime(distance, mode, speed, measured)
  const clearance = offset == null ? NaN : offset + distance
  const target = mode === 'smooth' && !last ? ed.index + 1 : ed.index
  const z = (start ?? NaN) + distance
  const fallback = ed.savedHold != null && Number.isFinite(ed.savedHold) ? ed.savedHold : 0
  function choose(key: 'time' | 'z' | 'clearance') {
    if (key === control) return
    if (key === 'time') {
      patch({ holdTarget: undefined, altitudeSeconds: Number.isFinite(seconds) ? seconds : fallback })
      return
    }
    const value = Number((key === 'z' ? z : clearance).toFixed(6))
    const tolerance = pin?.tolerance ?? 1
    patch({ holdMeters: undefined, holdTarget: key === 'z' ? { z: value, tolerance } : { aboveGround: Math.max(0, value), tolerance } })
  }
  return <>
    <Segments<'time' | 'clearance' | 'z'> label={t('profile.control')} value={control} onChange={choose}
      items={[{ key: 'clearance', title: t('profile.byGround'), disabled: !Number.isFinite(clearance) && control !== 'clearance' },
        { key: 'z', title: t('profile.byZ'), disabled: !Number.isFinite(z) && control !== 'z' },
        { key: 'time', title: t('profile.manual') }]}/>
    <LiftMode mode={mode} canMove={!last} change={next => {
      if (pin || wp.holdMeters != null) patch({ altitudeMode: next })
      else patch({ altitudeMode: next, altitudeSeconds: rounded(flightTime(seconds, mode, next, 900)) })
    }}/>
    {pin ? <>
      <Field label={t(control === 'z' ? 'profile.targetZ' : target === ed.index ? 'profile.hereClearance' : 'profile.nextClearance')}>
        <Numeric key={control} min={control === 'z' ? -2000 : 0} max={5000} value={pin.z ?? pin.aboveGround!}
          onChange={v => patch({ holdTarget: control === 'z' ? { z: v, tolerance: pin.tolerance } : { aboveGround: v, tolerance: pin.tolerance } }, control)}/>
      </Field>
      {Math.abs(seconds) > maxReferenceSeconds && <small className="warn-ink">{t('profile.limitHold')}</small>}
      {Number.isFinite(seconds) && Math.abs(seconds) <= maxReferenceSeconds
        ? <small>{t('profile.compiled', { m: distance.toFixed(2), local: estimate.toFixed(2) })}</small>
        : <small role="alert" className="danger">{t('profile.unresolved')}</small>}
    </> : <>
      <LiftInput seconds={seconds} amount={wp.holdMeters} mode={mode} change={(v, unit, input) =>
        patch({ altitudeSeconds: v, holdMeters: unit === 'meters' || v === 0 ? input : undefined }, 'hold-' + unit)}/>
      {Number.isFinite(clearance) ? <small>{t('profile.predicted', { z: z.toFixed(1), h: clearance.toFixed(1) })}</small>
        : <small>{t('profile.noFloor')}</small>}
      <small>{t('profile.signed')}</small>
    </>}
    {clearance < -1e-6 && <small>{t('profile.belowSurface')}</small>}
  </>
}
