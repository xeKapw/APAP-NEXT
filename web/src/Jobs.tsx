import { useRelief } from './map/TerrainMap'
import { Activity, ChevronRight, FileInput, Scan } from 'lucide-react'
import { desktop, request, useSnapshot } from './bridge'
import type { Snapshot } from './model'
import { elapsed, pointLabel, t, time } from './text'
import { Caption, Fact, IconButton, Loading, notify, useAction } from './ui'
import { useWorkspace } from './workspace'
import './jobs.css'

export function ImportRoute({ compact = false, onImported }: { compact?: boolean; onImported?: (id: string) => void }) {
  const { refreshRoutes } = useWorkspace()
  const { busy, run } = useAction()
  const click = () => run(async () => {
    const next = await request('importRoute', {})
    if (!next) return
    await refreshRoutes(next.id)
    if (next.purpose === 'farm_shiny' || next.purpose === 'farm_mixed') return notify(t('plugins.unavailable'))
    onImported?.(next.id)
    notify(t('editor.imported'))
  })
  if (compact) return <IconButton icon={FileInput} label={t('editor.import')} onClick={click} disabled={!desktop || busy} />
  return <button className="button" disabled={!desktop || busy} onClick={click}><FileInput size={15} />{t('editor.import')}</button>
}

function NestTimes({ data }: { data?: Snapshot }) {
  const local = (date: string) => new Date(date).toLocaleString(undefined, { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' })
  return <>{data?.nests?.map(p => <small key={p.number}>{t('home.nestTime', {
    n: p.number, total: p.ends ? elapsed(p.seconds.reduce((a, b) => a + b, 0) * 1000) : t('home.unknownTime'),
    ends: p.ends ? local(p.ends) : t('home.unknownTime'), visit: local(p.visit),
  })}<br />{t('home.slotTimes', { slots: p.seconds.map(s => s > 0 ? elapsed(s * 1000) : t('home.unknownTime')).join(' / ') || '—' })}</small>)}</>
}

export function StateTag({ snapshot }: { snapshot?: Snapshot }) {
  if (!snapshot) return <span className="tag">{t('shell.preview')}</span>
  const state = snapshot.state
  if (state === 'done' && snapshot.status === 'task.partial') {
    return <span className="tag warning"><i className="dot paused" />{t(snapshot.status)}</span>
  }
  return <span className={'tag' + (state === 'running' || state === 'done' ? ' good' : '')}>
    <i className={'dot ' + state} />{t('task.' + state)}
  </span>
}

export function Progress({ data, preview = false }: { data: Snapshot; preview?: boolean }) {
  const relief = useRelief()
  const current = Math.min(data.goalIndex, data.goalCount)
  const route = preview && (data.plugin === 'patrol' || data.plugin === 'farm') ? data.routeId : undefined
  return <div className="run-progress" data-preview-route={route} tabIndex={route ? 0 : undefined}>
    <div className="caption">
      <b className="line">{data.routeName || t('task.' + data.plugin)}</b>
      {data.rounds > 0 && <small>{t('task.roundInfo', { n: data.round, all: data.rounds })}</small>}
      {data.rounds === 0 && data.round > 0 && <small>{t('task.roundInfo', { n: data.round, all: '∞' })}</small>}
    </div>
    {data.plugin === 'mill' && <small>{t('home.count', { n: data.completedActions ?? 0 })} · {t(data.status)}</small>}
    {data.plugin === 'mill' && data.millProgress && <small>
      {data.millProgress.recipe != null && t('recipe.' + data.millProgress.recipe) + ' · '}
      {t('home.millProgress', { n: data.millProgress.completed, all: data.millProgress.total, slots: data.millProgress.occupied })}
    </small>}
    {data.plugin === 'farm' && <small>{t('farm.count', { n:data.completedActions ?? 0 })} · {t(data.status)}
      {data.status === 'farm.respawn' && !!data.remainingSeconds && t('farm.remaining', {sec:data.remainingSeconds})}
    </small>}
    {data.plugin === 'farm_shiny' && <small>{t(data.status)}</small>}
    {data.plugin === 'hatch' && <div className="stack"><small>{t(data.status)}</small><NestTimes data={data} /></div>}
    {data.goalCount > 0 && <div className="h-stack">
      <progress aria-label={t('task.progress')} className="fill" value={current} max={data.goalCount} />
      <span>{t('unit.range', { current, total: data.goalCount })}</span>
    </div>}
    {!!data.target && <small>{t('task.pointNumber', { n: current + 1 })} · {pointLabel(data.target, relief)}</small>}
  </div>
}
export function Frame({ snapshot }: { snapshot?: Snapshot }) {
  const { home } = useWorkspace()
  const source = snapshot?.preview?.startsWith('data:image/jpeg;base64,') ? snapshot.preview : ''
  const enabled = home?.settings.showPreview !== false
  return <div className={'frame' + (enabled && source ? ' loaded' : '')}>
    {enabled && source ? <>
      <img src={source} alt={t('task.currentFrame')} />
      {snapshot && snapshot.frameAgeMs >= 0 &&
        <span>{t('task.age', { duration: elapsed(snapshot.frameAgeMs) })}</span>}
    </> : <><Scan size={20} /><span>{t(enabled ? 'task.noFrame' : 'task.frameOff')}</span></>}
  </div>
}
export function RuntimePanel() {
  const relief = useRelief()
  const data = useSnapshot()
  const { go } = useWorkspace()
  return <section className="panel-section stack">
    <Caption side={<StateTag snapshot={data} />}>{t('task.live')}</Caption>
    {data && data.plugin && <Progress data={data} />}
    <div className="stat-grid">
      <Fact label={t('task.status')}>{data && t(data.status)}</Fact>
      <Fact label={t('task.screen')}>{data && t(data.page)}</Fact>
      {data?.overlay && <Fact label={t('task.overlay')}>{t(data.overlay)}</Fact>}
      <Fact label={t('task.pose')}>{pointLabel(data?.pose, relief)}</Fact>
    </div>
    <div className="stack compact-stack">
      <span className="label">{t('task.currentFrame')}</span>
      <Frame snapshot={data} />
    </div>
    <button className="link" onClick={() => go('diagnostics')}>
      <Activity size={15} />{t('nav.diagnostics')}<ChevronRight size={14} />
    </button>
  </section>
}
export function Logs() {
  const data = useSnapshot()
  const logs = data?.logs ?? []
  if (desktop && !data) return <Loading />
  return <div className="panel log-panel stack">
    <div className="panel-header"><Caption side={<small>{t('unit.count', { n: logs.length })}</small>}>
      {t('task.events')}</Caption></div>
    <div className="panel-scroll">
      {logs.length ? <ol className="log-list copy">
        {logs.slice().reverse().map((line, index) =>
          <li key={line.time + (logs.length - index)}><time>{time(line.time)}</time>
            <div>{t(line.key)}{line.detail && <small>{line.detail}</small>}</div>
          </li>)}
      </ol> : <div className="muted-row">{t('task.noEvents')}</div>}
    </div>
  </div>
}
