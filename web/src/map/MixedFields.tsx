import { LiftInput, LiftMode } from './FlightControls'
import { flightTime, mixedDuration } from './flightTime'
import { ArrowUp, X } from 'lucide-react'
import type { FarmAction, FarmStep } from '../model'
import { searchLabel } from '../routes'
import { t } from '../text'
import { IconButton } from '../ui'
import type { Editor } from './useEditor'

const choices = ['ascend', 'descend', 'takeoff', 'dismount', 'land', 'mount'] as const

export function MixedFields({ ed, steps }: { ed: Editor; steps?: FarmStep[] }) {
  const route = ed.route!
  const point = ed.current!
  const list = point.actions ?? []
  function update(actions: FarmAction[], group?: string) {
    ed.patch({ actions: actions.length ? actions : undefined }, group)
  }
  function change(index: number, patch: Partial<FarmAction>, group?: string) {
    update(list.map((item, i) => index === i ? { ...item, ...patch } : item), group)
  }
  return <section className="mixed-fields">
    <div className="mixed-legs">
      {[ed.index, ed.index + 1].map(i => i > 0 && route.points[i] && <label key={i}>
        {t(i === ed.index ? 'mixed.incoming' : 'mixed.outgoing', { from: i, to: i + 1 })}
        <select value={route.points[i].travel} onChange={event => {
          const points = route.points.slice()
          points[i] = { ...points[i], travel: event.target.value === 'air' ? 'air' : 'ground' }
          ed.commit({ ...route, points })
        }}>
          <option value="ground">{t('travel.ground')}</option>
          <option value="air">{t('travel.air')}</option>
        </select>
      </label>)}
    </div>
    <div className="mixed-add">
      <span>{t('mixed.authored')}</span>
      <select value="" aria-label={t('mixed.add')} onChange={e => {
        const kind = e.target.value as FarmAction['kind']
        update([...list, kind === 'ascend' || kind === 'descend' ? { kind, seconds: 1, mode: 'stop' } : { kind }])
      }}>
        <option value="" disabled>{t('mixed.add')}</option>
        {choices.map(k => <option key={k} value={k}>{t('mixed.' + k)}</option>)}
      </select>
    </div>
    {list.map((item, i) => <div key={i} className="mixed-action">
      <span>{t('mixed.' + item.kind)}</span>
      <IconButton icon={ArrowUp} label={t('common.up')} disabled={!i} onClick={() => {
        const reordered = list.slice()
        reordered.splice(i - 1, 0, ...reordered.splice(i, 1))
        update(reordered)
      }}/>
      <IconButton icon={X} label={t('common.delete')} onClick={() => update(list.filter((_, n) => n !== i))}/>
      {item.seconds != null && <>
        <LiftMode mode={item.mode ?? 'stop'} canMove={route.points[ed.index + 1]?.travel === 'air' && i === list.length - 1}
          change={mode => {
            const sign = item.kind === 'descend' ? -1 : 1
            const seconds = item.holdMeters != null ? mixedDuration(item.kind, item.holdMeters, mode) :
              sign * flightTime(sign * item.seconds!, item.mode ?? 'stop', mode, 900)
            change(i, { mode, seconds: Number(seconds.toFixed(8)) })
          }}/>
        <LiftInput seconds={item.seconds} amount={item.holdMeters} mode={item.mode ?? 'stop'} direction={item.kind === 'descend' ? -1 : 1}
          change={(seconds, unit, input) => change(i, { seconds, holdMeters: unit === 'meters' ? input : undefined }, unit + '-' + i)}/>
      </>}
    </div>)}
    {route.points[ed.index + 1]?.travel === 'ground' && list.some(a => a.kind === 'takeoff') &&
      <small className="warn-ink">{t('mixed.hint')}</small>}
    {list.some(a => a.kind === 'mount') && <small className="warn-ink">{t('mixed.mountHelp')}</small>}
    {list.some(a => a.seconds != null) && <small>{t('mixed.smoothHelp')}</small>}
    {!!steps?.length && <div className="mixed-order" aria-label={t('mixed.order')}>
      <b>{t('mixed.order')}</b>
      {steps.map((step, i) => <span key={i} className={step.automatic ? 'inferred' : ''}>
        {step.automatic && t('mixed.auto')}{t(step.kind === 'sweep' && point.station
          ? searchLabel(point.station) : 'mixed.' + step.kind)}
        {step.mode === 'smooth' && ' · ' + t('mixed.smooth')}
        {step.holdMeters != null ? ' ' + step.holdMeters + t('profile.unitMeters') :
          step.seconds != null && ' ' + step.seconds + t('mixed.sec')}
      </span>)}
    </div>}
  </section>
}
