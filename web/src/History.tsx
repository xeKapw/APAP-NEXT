import { useEffect, useState } from 'react'
import { BookMarked, ChevronLeft, ChevronRight, Route } from 'lucide-react'
import { desktop, request, useRetentionRevision } from './bridge'
import type { Batch, PageResult, SavedPlan } from './model'
import { t, message } from './text'
import { readRoute, savedPreview } from './map/usePlan'
import { readTrack } from './batchTracks'
import { BatchCard } from './BatchCard'
import { Blank, IconButton, Loading, Segments } from './ui'
import { useWorkspace } from './workspace'
import './history.css'

const size = 20
const groups = [
  { key: 'patrol', title: t('history.patrol') },
  { key: 'farm', title: t('history.farm') },
  { key: 'other', title: t('history.other') },
] as const

type Selection = { map?: string; slot?: number }
export default function History({ review, setReview }: { review: Selection; setReview: (next: Selection) => void }) {
  const { historyTarget, setHistory, highlight, setHighlight, home } = useWorkspace()
  const { group, id } = historyTarget
  const [page, setPage] = useState(1)
  const [plugin, setPlugin] = useState('other')
  const [version, reload] = useState(0)
  const retentionRevision = useRetentionRevision()
  const [error, setError] = useState('')
  const [warning, setWarning] = useState('')
  const [previewVersion, retryPreview] = useState(0)
  const [data, setData] = useState<PageResult<Batch>>()
  const [selected, select] = useState(id)
  const { slot, map } = review
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / size))
  const refresh = () => reload(value => value + 1)
  function choose(batch: Batch, index?: number, mapId?: string) {
    select(batch.id)
    setReview({ slot: index, map: mapId })
  }
  useEffect(() => {
    if (!desktop) return
    let live = true
    setData(undefined)
    setHighlight(undefined)
    setError('')
    setWarning('')
    const query = group === 'other' ? request('history', { page, size, plugin }).then(result => ({
      total: result.total, items: result.items.map(run => ({
        id: run.id, time: run.time, closed: 1, legacy: true,
        jobs: [{ index: 0, name: t(run.routeName, undefined, 'task.' + run.plugin), routeId: '', mapId: run.mapId ?? '', rounds: 1 }],
        attempts: [{ index: 0, round: 1, retry: 0, run }],
      })),
    })) : request('batches', { page, size, plugin: group, combined: group === 'farm' })
    query.then(result => {
      if (!live) return
      const lastPage = Math.max(1, Math.ceil(result.total / size))
      if (page > lastPage) { setPage(lastPage); return }
      setData(result)
      select(prev => result.items.find(row => row.id === prev || row.attempts.some(a => a.run.id === prev))?.id ?? result.items[0]?.id)
      setReview({})
    }, err => { if (live) setError(message(err)) })
    return () => { live = false }
  }, [page, group, plugin, version, retentionRevision, setHighlight, setReview])

  const batch = data?.items.find(item => item.id === selected)
  const mapId = map || batch?.jobs.find(j => j.index === slot)?.mapId || batch?.jobs.find(j => j.mapId)?.mapId || ''
  useEffect(() => {
    if (!batch) return
    const controller = new AbortController()
    const { signal } = controller
    const jobs = batch.jobs.filter(j => {
      const region = j.mapId || batch.attempts.find(a => a.index === j.index && a.run.mapId)?.run.mapId ||
        home?.routes.find(r => r.id === j.routeId)?.mapId || home?.atlas.id
      return (slot == null || j.index === slot) && (!mapId || region === mapId)
    })
    const row = { mapId, routeId: jobs[0]?.routeId, emptyMap: !jobs.length }
    setWarning('')
    setHighlight({ row, track: [], plans: [], loaded: false })
    async function load() {
      const plans: SavedPlan[] = []
      const track = []
      let issue = ''
      for (const job of jobs) {
        if (signal.aborted) return
        if (!job.routeId) continue
        try {
          if (batch!.legacy) {
            const ref = home?.routes.find(r => r.id === job.routeId && (!mapId || r.mapId === mapId))
            if (ref) plans.push({ route: await readRoute(ref), plan: await savedPreview(ref) })
          } else {
            const snapshot = await request('batchPlan', { id: batch!.id, slot: job.index })
            const local = snapshot?.plans.filter(p => !mapId || p.route.mapId === mapId) ?? []
            plans.push(...local)
            if (!snapshot || snapshot.missing || local.length !== snapshot.plans.length) issue = t('history.planMissing')
          }
        } catch { issue = t('history.planMissing') }
      }
      for (const { run, index } of batch!.attempts) {
        if (signal.aborted) return
        if (!jobs.some(j => j.index === index) || (run.mapId && mapId && run.mapId !== mapId)) continue
        try {
          const segment = await readTrack(run.id, signal)
          if (segment.points.length) track.push(segment)
        } catch (err) { issue = message(err) }
      }
      if (signal.aborted) return
      setHighlight({ row, track, plans, loaded: true })
      setWarning(issue)
    }
    void load()
    return () => controller.abort()
  }, [batch, slot, mapId, home?.atlas.id, home?.routes, setHighlight, previewVersion])

  const track = highlight?.track
  return <aside className="inspector records">
    <div className="record-toolbar">
      <Segments items={groups} label={t('history.sections')} value={group}
        onChange={next => { if (next !== group) setHistory('history', next) }}/>
    </div>
    {group === 'other' && <div className="record-toolbar">
      <select className="fill" aria-label={t('history.sections')} value={plugin} onChange={e => { setPlugin(e.target.value); setPage(1) }}>
        <option value="other">{t('history.allTools')}</option>
        {home?.plugins.filter(p => !['patrol', 'farm', 'farm_shiny'].includes(p.id)).map(p => <option key={p.id} value={p.id}>{t(p.nameKey)}</option>)}
      </select>
    </div>}
    {error && <div className="problem">{error}<button className="link" onClick={refresh}>{t('common.retry')}</button></div>}
    {!data && desktop && !error ? <Loading/> : !data?.items.length
      ? !error && <Blank icon={BookMarked} title={t('history.emptyHistory')} text={t('history.emptyHistoryInfo')}/>
      : <div className="panel-scroll record-list" key={page}>
        {data.items.map(item => <BatchCard key={item.id} batch={item} group={group} selected={batch === item}
          slot={slot} mapId={mapId} choose={(index, atlas) => choose(item, index, atlas)}/>)}
      </div>}
    {warning && <div className="record-samples record-warning" role="status">
      <span className="fill">{warning}</span>
      <button className="link" onClick={() => retryPreview(n => n + 1)}>{t('common.retry')}</button>
    </div>}
    {(!!track?.length || !!highlight?.plans.length) && <div className="record-samples">
      <Route size={15}/><span className="fill">{track?.length ? t('history.samples', { n: track.reduce((n, part) => n + part.points.length, 0) }) : t('history.noTrack')}</span>
      {!!highlight?.plans.length && <span className="record-blue">{t(batch?.legacy ? 'history.reference' : 'layer.path')}</span>}
    </div>}
    {data && data.total > 0 && <footer className="panel-footer h-stack">
      <small className="fill">{t('history.total', { n: data.total })}</small>
      <IconButton icon={ChevronLeft} label={t('history.last')} disabled={page <= 1} onClick={() => setPage(page - 1)} />
      <span>{t('history.page', { page, end: pages })}</span>
      <IconButton icon={ChevronRight} label={t('history.next')} disabled={page >= pages} onClick={() => setPage(page + 1)} />
    </footer>}
  </aside>
}
