import type { Row } from './workflowPlan'
import { t } from './text'
import { useWorkspace } from './workspace'
import './farm.css'

export function FarmOptions({ r, patch, direct }: { direct?: boolean; r: Row; patch: (v: Partial<Row>) => void }) {
  const { patrol } = useWorkspace()
  const routes = r.farmRoutes ?? (r.route ? [r.route] : [])
  const axis = r.axis ?? ['attack']
  const title = (key: string) => key === 'attack' ? t('farm.basic') : key
  const replace = (ids: string[]) => patch({ farmRoutes: ids, route: ids[0] ?? '' })
  function field(key: 'soft' | 'hard' | 'dwell' | 'delay' | 'cooldown', initial: number, min: number, max: number) {
    return <label>{t('farm.' + key)}<input type="number" min={min} max={max}
      defaultValue={r[key] ?? initial} onBlur={event => {
        const value = Math.max(min, Math.min(max, Math.trunc(Number(event.target.value))))
        event.target.value = String(value)
        patch({ [key]: value })
      }} /></label>
  }
  return <div className="farm-options">
    {!direct && <><label><input role="switch" type="checkbox" checked={!!r.smart} onChange={() => patch({smart:!r.smart})}/>{t('farm.smart')}</label>
    {r.smart && <small>{t('farm.simple')}</small>}
    <b>{t('farm.plan')}</b>
    <select aria-label={t('farm.plan')} value="" onChange={e => replace([...routes, e.target.value])}>
      <option value="" disabled>{t(routes.length ? 'farm.append' : 'farm.selection')}</option>
      {patrol.routes.filter(s => !s.previewOnly && !routes.includes(s.id)).map(s =>
        <option key={s.id} value={s.id}>{s.name}</option>)}
    </select>
    {routes.map((id,i) => <div className="h-stack" key={id}>
      <span className="line fill">{i+1}. {patrol.routes.find(s => s.id === id)?.name ?? t('queue.missing')}</span>
      <button type="button" disabled={!i} aria-label={t('farm.up')} onClick={() => {
        const ids = routes.slice()
        ids.splice(i,1)
        ids.splice(i-1,0,id)
        replace(ids)
      }}>↑</button>
      <button type="button" aria-label={t('farm.remove')} onClick={() => replace(routes.filter(v => v !== id))}>×</button>
    </div>)}
    </>}
    {field('dwell',0,0,600)}
    <small>{t('farm.dwellHelp')}</small>
    <label>{t('farm.deathRetryCount')}
      <select value={r.deathRetryCount ?? 0} onChange={e=>patch({deathRetryCount:Number(e.target.value)})}>
        {[0,1,2].map(n=><option key={n} value={n}>{t('farm.deathOption.'+n)}</option>)}
      </select>
    </label>
    {!!r.deathRetryCount && <small>{t('farm.deathHelp')}</small>}
    <details><summary>{t('farm.zone')}</summary>
      <p>{t('farm.zoneHelp')}</p>
      {field('soft',0,0,500)}{field('hard',0,0,500)}
      <label><input type="checkbox" checked={r.collect ?? (r.smart === undefined)} onChange={() => patch({collect:!r.collect})}/>{t('farm.collect')}</label>
      <small>{t('farm.pickup')}</small>
    </details>
    {!r.smart && <><b>{t('farm.axis')}</b>
    <div className="farm-strip">{axis.map((key,i) => <button type="button" key={i} disabled={axis.length === 1}
      title={t('farm.remove')} onClick={() => patch({ axis: axis.filter((_,n) => n !== i) })}>{i+1} · {title(key)} ×</button>)}</div>
    <div className="farm-strip">{['attack','E','Q','R','1','2','3','4'].map(key =>
      <button type="button" key={key} disabled={axis.length >= 32} onClick={() => patch({ axis: [...axis,key] })}>+ {title(key)}</button>)}</div>
    <small>{t('farm.axisHelp')}</small>
    {field('delay',300,180,5000)}
    {field('cooldown',5,0,180)}
    <button type="button" onClick={() => patch({ axis: ['attack'] })}>{t('farm.reset')}</button></>}
  </div>
}
