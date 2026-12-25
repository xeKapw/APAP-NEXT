import { Clock3 } from 'lucide-react'
import type { Batch, HistoryGroup } from './model'
import { t, elapsed, time, mapName } from './text'
import { summarize } from './batchStatus'

type Props = {
  batch: Batch; selected: boolean; group: HistoryGroup; slot?: number; mapId: string
  choose: (index?: number, mapId?: string) => void
}

export function BatchCard({ batch, selected, slot, mapId, group, choose }: Props) {
  const { entries, status, done, failed, partial } = summarize(batch)
  const maps = [...new Set(batch.jobs.map(j => j.mapId).filter(Boolean))]
  const duration = batch.attempts.reduce((sum, a) => sum + a.run.durationMs, 0)
  const title = t(group === 'farm' ? 'task.farm_shiny' : 'task.' + group)
  const name = entries.length === 1 ? entries[0].job.name || title
    : t('history.batch', { name: title, n: entries.length })
  const first = entries[0]?.last?.run
  const simple = entries.length === 1 && entries[0].attempts.length <= 1 && entries[0].job.rounds === 1
  return <section className={selected ? 'batch-open' : undefined}>
    <button className="record-card" aria-pressed={selected} onClick={() => choose()}>
      <span className="record-title">
        <b className="line fill" title={name}>{name}</b>
        <span className={'tag' + (status === 'task.done' ? ' good' : '')}>{t(status)}</span>
      </span>
      <span className="record-time">
        <time className="fill">{time(batch.time, true)}</time><Clock3 size={13}/>{elapsed(duration)}
      </span>
      <span className="record-facts">
        {maps.map(id => <span key={id}>{mapName(id)}</span>)}
        {batch.legacy && group !== 'other' && <span>{t('history.legacy')}</span>}
        {group === 'other' && first && <span>{t('history.attemptId', { id: first.id })}</span>}
        {group === 'other' && !!first?.completedActions && <span>{t('history.confirmedActions', { n: first.completedActions })}</span>}
        {simple && !!first?.goalCount && <span>{t('history.progress')} {t('unit.range', {
          current: Math.min(first.goalIndex, first.goalCount), total: first.goalCount,
        })}</span>}
        {entries.length > 1 && <span>{t('history.completed', { n: done, all: entries.length })}</span>}
        {!!failed && <span className="batch-alert">{t('history.failedCount', { n: failed })}</span>}
        {!!partial && <span className="batch-alert">{t('history.partialCount', { n: partial })}</span>}
        {group === 'farm' && <span>{t('farm.confirmedCount', { n: batch.attempts.reduce((n, a) => n + (a.run.completedActions ?? 0), 0) })}</span>}
      </span>
      {entries.length > 1 && <span className="batch-meter" aria-hidden="true">
        {entries.map(e => <i key={e.job.index} className={e.bad ? 'bad' : e.status === 'task.done' ? 'good' : ''}/>)}
      </span>}
      {(simple || !selected || group === 'other') && entries.length === 1 && first?.reason && <small>{t(first.reason)}</small>}
    </button>
    {selected && !simple && group !== 'other' && <>
      {entries.length > 1 && <div className="batch-head">
        {maps.length < 2 ? <button aria-pressed={slot == null} onClick={() => choose()}>{t('history.overview')}</button>
          : maps.map(id => <button key={id} aria-pressed={slot == null && mapId === id}
            onClick={() => choose(undefined, id)}>{mapName(id)}</button>)}
      </div>}
      {entries.map(({ job, attempts, last, status, bad }) => {
        const run = last?.run
        const retries = attempts.filter(a => a.retry > 0).length
        return <div className="batch-entry" key={job.index}>
          <button className="batch-line" aria-pressed={slot === job.index} onClick={() => choose(job.index)}>
            <span className="fill">
              <span className="line">{entries.length === 1 ? t('history.progress') : job.name || job.routeId || title}</span>
              <small>{[job.rounds > 1 && t('task.roundInfo', { n: last?.round ?? 0, all: job.rounds }),
                !!run?.goalCount && t('unit.range', { current: Math.min(run.goalCount, run.goalIndex), total: run.goalCount }),
                !!retries && t('history.retryCount', { n: retries }), run && elapsed(run.durationMs)].filter(Boolean).join(' · ')}</small>
              {run?.reason && <small className="batch-alert">{t(run.reason)}</small>}
            </span>
            <span className={bad ? 'batch-alert' : ''}>{t(status)}</span>
          </button>
          {attempts.length > 1 && <details>
            <summary>{t('history.attempts', { n: attempts.length })}</summary>
            {attempts.map(a => <small key={a.run.id}>{t('history.attempt', { round: a.round, n: a.retry + 1 })}
              {' · '}{t(a.run.status)}{' · '}{elapsed(a.run.durationMs)}
              {a.run.goalCount > 0 && ' · ' + t('unit.range', { current: Math.min(a.run.goalIndex, a.run.goalCount), total: a.run.goalCount })}
              {a.run.reason && ' · ' + t(a.run.reason)}</small>)}
          </details>}
        </div>
      })}
    </>}
  </section>
}
