import { useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { Check, ChevronRight, FileSymlink, FileUp } from 'lucide-react'
import { desktop, request } from './bridge'
import type { ConversionSummary, ConvertedLine, Route } from './model'
import { mapName, message, t } from './text'
import { Dialog, report, useAction } from './ui'
import { useWorkspace } from './workspace'

type Line = ConvertedLine & { file: string; checked: boolean; saved?: Route; failure?: string; choice?: number }

function issue(line: Line) {
  if (line.notes.includes('convert.noStations')) return 'convert.noStations'
  return line.choice === undefined ? line.issue : undefined
}

export default function RouteConverter({ locked }: { locked: boolean }) {
  const { home, refreshRoutes, focusRoute, selectMap, go, setSelected, disabledPlugins, edit } = useWorkspace()
  const { run, busy } = useAction()
  const input = useRef<HTMLInputElement>(null)
  const [lines, update] = useState<Line[]>([])
  const [fallback, setFallback] = useState(home?.atlas.id ?? '')
  const [kind, filter] = useState('')
  const [mapId, filterMap] = useState('')
  const [query, search] = useState('')
  const [summary, setSummary] = useState<ConversionSummary>()
  const [mixed, setMixed] = useState(true)
  const atlases = home?.atlases ?? []
  const visible = lines.filter(l => (!kind || (l.farm ? 'farm' : 'patrol') === kind) && (!mapId || l.mapId === mapId)
    && [l.file, l.name, l.folder, l.saved?.name].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const pending = visible.filter(l => !l.saved)
  const available = pending.filter(l => !!l.route)
  const ready = available.filter(l => !issue(l))
  const checked = lines.filter(l => l.checked)
  const title = t('task.convert')

  function resetFilters() { search(''); filter(''); filterMap('') }
  function check(items: Line[], value: boolean) {
    const rows = new Set(items)
    update(prev => prev.map(l => rows.has(l) ? { ...l, checked: value } : l))
  }
  function finish(started: number, result: ConversionSummary, readFailed = 0) {
    setSummary(result)
    void request('conversionResult', { ...result, readFailed, durationMs: Math.round(performance.now() - started) }).catch(report)
  }
  function preview(files: File[]) {
    if (!files.length) return
    void run(async () => {
      const started = performance.now()
      const next: Line[] = []
      let readFailed = 0
      for (const file of files) {
        try {
          const source = await file.text().catch(() => { readFailed++; throw new Error('storage.io') })
          const result = await request('convertRoutes', { source, mapId: fallback, mixed })
          for (const line of result) {
            const common = { ...line, file: file.name, checked: false }
            if (line.approach) {
              const name = t('convert.approach', { name: line.name.slice(0, 88) })
              next.push({ ...common, name, farm: false, route: { ...line.approach, name },
                notes: line.notes.filter(k => ['convert.manual', 'convert.landing', 'convert.fallback', 'convert.sprint', 'convert.name', 'convert.inferred'].includes(k)) })
              common.issue = 'convert.startHere'
              common.choices = undefined
              common.notes = line.notes.filter(k => k !== 'convert.inferred' && k !== 'convert.manual')
            }
            next.push(common)
          }
        } catch (err) {
          next.push({ name: file.name, folder: '', file: file.name, mapId: '', farm: false,
            notes: [], checked: false, failure: message(err) })
        }
      }
      const failed = next.filter(l => !l.route).length
      finish(started, { action: 'preview', succeeded: next.length - failed, failed, skipped: 0 }, readFailed)
      if (next.length === 1 && next[0].route) next[0].checked = true
      resetFilters()
      update(next)
    })
  }
  function save(items: Line[], skipped = 0) {
    const selected = new Set(items)
    void run(async () => {
      const started = performance.now()
      const counts: ConversionSummary = { action: 'save', succeeded: 0, failed: 0, skipped }
      const result: Line[] = []
      for (const line of lines) {
        if (!selected.has(line)) { result.push(line); continue }
        if (!line.route || line.saved) { counts.skipped++; result.push(line); continue }
        try {
          const start = line.choice === undefined ? undefined : line.choices?.[line.choice]?.start
          const route = start ? { ...line.route, points: [start, ...line.route.points.slice(1)] } : line.route
          const copy = await request('saveRoute', { route, asCopy: true })
          counts.succeeded++
          result.push({ ...line, saved: copy, checked: false, failure: undefined })
        } catch (err) {
          counts.failed++
          result.push({ ...line, failure: message(err) })
        }
      }
      finish(started, counts)
      update(result)
      await refreshRoutes()
    })
  }
  function open(route: Route, farm: boolean) {
    void run(async () => {
      const summary = home?.routes.find(row => row.id === route.id)
      if (!farm && summary && !disabledPlugins.includes('patrol')) return focusRoute(summary)
      await selectMap(route.mapId)
      setSelected(route.id)
      if (route.farmVersion) edit(route.id)
      else if (farm && !disabledPlugins.includes('farm')) go('farm')
      else edit(route.id)
    })
  }
  const picker = <button className="button primary" onClick={() => input.current?.click()}
    disabled={!desktop || busy || locked}><FileUp size={16}/>{t(busy ? 'common.loading' : 'convert.choose')}</button>
  return <section className="panel converter" aria-label={title}>
    <span className="tool-icon"><FileSymlink size={21}/></span>
    <div className="fill"><h2>{title}</h2><p>{t('wf.hint.convert')}</p></div>
    <label><input type="checkbox" checked={mixed} disabled={busy || locked}
      onChange={event => setMixed(event.target.checked)}/>{t('mixed.import')}</label>
    <label>{t('convert.defaultMap')}
      <select value={fallback} disabled={busy || locked} onChange={e => setFallback(e.target.value)}>
        {atlases.map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
      </select>
    </label>
    <input hidden ref={input} type="file" accept=".json,application/json" multiple onChange={e => {
      preview(Array.from(e.currentTarget.files ?? []))
      e.currentTarget.value = ''
    }}/>
    {picker}
    {!!lines.length && createPortal(<div className="conversion">
      <Dialog title={t('convert.preview')} busy={busy} close={() => update([])} footer={<>
        <span className="fill" role="status">{summary?.action === 'save' ? t('convert.saved', summary) : t('convert.summary', {
          total: lines.length, count: checked.length, failed: summary?.failed ?? 0,
        })}</span>
        <button className="button" disabled={busy} onClick={() => update([])}>{t('common.close')}</button>
        <button className="button primary" disabled={busy || locked || !checked.length} onClick={() => save(checked)}>
          {t(busy ? 'common.loading' : 'convert.save', { n: checked.length })}</button>
      </>}>
        <p>{t(mixed ? 'mixed.importHelp' : 'convert.help')}</p>
        <div className="convert-filter">
          <input type="search" className="fill" placeholder={t('convert.search')} aria-label={t('convert.search')}
            value={query} onChange={e => search(e.target.value)} />
          <select aria-label={t('atlas.title')} value={mapId} onChange={e => filterMap(e.target.value)}>
            <option value="">{t('convert.maps')}</option>
            {atlases.map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
          </select>
          <select aria-label={t('convert.types')} value={kind} onChange={e => filter(e.target.value)}>
            <option value="">{t('convert.types')}</option>
            <option value="patrol">{t('task.patrol')}</option><option value="farm">{t('task.farm')}</option>
          </select>
        </div>
        <div className="caption">
          <label className="check"><input type="checkbox" disabled={busy || !available.length}
            checked={!!available.length && available.every(l => l.checked)}
            onChange={e => check(available, e.target.checked)} />{t('convert.select', { n: available.length })}</label>
          <button className="link" disabled={busy || locked || !ready.length} onClick={() => save(ready, pending.length - ready.length)}>{t('convert.batch', { n: ready.length })}</button>
          <button className="link" disabled={busy || !checked.length} onClick={() => check(checked, false)}>{t('convert.clear')}</button>
        </div>
        <div className="convert-list">
          {!visible.length && <button className="link" onClick={resetFilters}>{t('convert.reset')}</button>}
          {visible.map((line, i) => {
            const { route, saved: copy, error, failure } = line
            const stations = route?.points.filter(p => p.station).length ?? 0
            const reason = issue(line)
            const notes = line.notes.filter(k => !['convert.landing', 'convert.inferred', 'convert.noStations'].includes(k)
              && !(k === 'convert.manual' && line.choice !== undefined))
            const landing = line.notes.includes('convert.landing')
            return <div className="convert-line" key={[line.file, line.mapId, line.folder, line.name, i].join()}>
              <div className="h-stack">
                <label className="fill h-stack">
                  {copy ? <Check size={17} /> : <input type="checkbox" aria-label={line.name || line.file}
                    checked={line.checked} disabled={!route || busy} onChange={e => check([line], e.target.checked)}/>}
                  <span className="fill">
                    <b>{copy?.name ?? (line.name || line.file)}</b>
                    <small>{[mapName(line.mapId), line.folder || line.file, route && t('convert.points', { n: route.points.length }),
                      !!stations && t('convert.stations', { n: stations, walls: route?.fences.length ?? 0 })].filter(Boolean).join(' · ')}</small>
                  </span>
                </label>
                <span className={reason || !route ? 'warn-ink' : 'tag'}>{t(!route ? 'convert.unsupported' : reason ? 'convert.repair' : 'convert.ready')}</span>
                {route && <span className="tag">{t(route.farmVersion ? 'mixed.title' : line.farm ? 'task.farm' : 'task.patrol')}</span>}
                {copy && <button className="link h-stack" disabled={busy || locked}
                  onClick={() => open(copy, line.farm)}>{t('convert.open')}<ChevronRight size={14}/></button>}
              </div>
              {(error || failure) && <small className="warn-ink">{failure ?? t(error!)}</small>}
              {landing && <small className="warn-ink">{t('convert.landing')}</small>}
              {route && line.notes.includes('convert.inferred') && <small>{t('convert.inferred')}</small>}
              {reason && <small className="warn-ink">{t(reason)}</small>}
              {!!line.choices?.length && <label className="convert-origin">{t('convert.origin')}
                <select disabled={busy || !!copy} value={line.choice ?? ''} onChange={e => {
                  const choice = e.target.value === '' ? undefined : Number(e.target.value)
                  update(prev => prev.map(l => l === line ? { ...l, choice, failure: undefined } : l))
                }}>
                  <option value="">{t('convert.original')}</option>
                  {line.choices.map((c, j) => <option key={j} value={j}>{t('convert.candidate', {
                    name: c.label, distance: c.distance.toFixed(1), x: c.start.x.toFixed(1), y: c.start.y.toFixed(1),
                  })}</option>)}
                </select>
              </label>}
              {!!notes.length && <details>
                <summary>{t('convert.notes')}</summary>
                {notes.map(k => <small key={k}>{t(k)}</small>)}
              </details>}
            </div>
          })}
        </div>
      </Dialog>
    </div>, document.body)}
  </section>
}
