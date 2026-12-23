import { useEffect, useState } from 'react'
import { ChevronDown, History, Route } from 'lucide-react'
import { desktop, request, useActive, useRunId } from '../bridge'
import type { HistoryRow, Snapshot } from '../model'
import { elapsed, mapName, t, time } from '../text'
import { useWorkspace } from '../workspace'
import './patrolReport.css'

export function RemainingPatrol({ data }: { data: Snapshot }) {
  const { home } = useWorkspace()
  if (data.plugin !== 'patrol') return null
  const upcoming = data.queue.filter(job => job.plugin === 'patrol')
  const next = upcoming[0] && home?.routes.find(row => row.id === upcoming[0].routeId)
  const future = Math.max(0, data.rounds - data.round) + upcoming.reduce((sum, job) => sum + job.rounds, 0)
  if (!future) return null
  const label = data.round < data.rounds ? t('patrol.sameRoute')
    : next && mapName(next.mapId) + ' · ' + next.name
  return <div className="patrol-upcoming">
    <small>{t('patrol.remaining', { n: future })}</small>
    {label && <small className="line fill" title={label}>{t('patrol.nextRoute', { name: label })}</small>}
  </div>
}

export function PatrolReport() {
  const active = useActive()
  const runId = useRunId()
  const { setHistory, page, japanese } = useWorkspace()
  const [last, setLast] = useState<HistoryRow | null>(null)
  useEffect(() => {
    setLast(null)
    if (!desktop || active || page !== 'map') return
    let live = true
    const read = () => request('lastPatrol').then(row => {
      if (live) setLast(row)
    }, () => { if (live) setLast(null) })
    void read()
    // The decision loop may have just finished while its final journal write is pending.
    const timer = runId ? setTimeout(read, 900) : undefined
    return () => { live = false; clearTimeout(timer) }
  }, [active, runId, page, japanese])
  if (!last || active) return null
  const done = last.status === 'task.done'
  const title = (last.mapId ? mapName(last.mapId) + ' · ' : '') + last.routeName
  const progress = last.goalCount ? t('unit.range', {
    current: Math.min(last.goalCount, last.goalIndex), total: last.goalCount,
  }) : '—'
  const status = t(last.status === 'task.unavailable' ? 'patrol.unfinished' : last.status)
  return <details className="patrol-report" key={last.id}>
    <summary title={title}>
      <History size={14}/><span>{t('patrol.lastRun')}</span>
      <b className={done ? 'report-ok' : 'report-check'}>{status}</b>
      <small className="line fill">{progress} · {elapsed(last.durationMs)}</small>
      <ChevronDown size={14}/>
    </summary>
    <div className="patrol-report-body">
      <strong>{title}</strong>
      <small className="copy">{time(last.time, true)} · #{last.id}</small>
      {last.goalCount > last.goalIndex && !done && <span>{t('patrol.beforePoint', { n: last.goalIndex + 1 })}</span>}
      {last.reason && <span>{t(last.reason)}</span>}
      <div className="h-stack">
        <button className="link" onClick={() => setHistory('history', 'patrol', last.id)}><Route size={14}/>{t('history.showTrack')}</button>
        <button className="link" onClick={() => setHistory('history')}>{t('history.history')}</button>
      </div>
    </div>
  </details>
}
