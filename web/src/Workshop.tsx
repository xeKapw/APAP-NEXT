import { useEffect, useState } from 'react'
import {
  ArrowDownToLine, Boxes, Check, Download, FileArchive, FolderInput, Map, RefreshCw,
  RotateCcw, Route, ScanLine, Search, Settings2, Shield, SquareStack, X,
} from 'lucide-react'
import { desktop, request, useActive } from './bridge'
import type { Work, WorkflowResult } from './model'
import { t } from './text'
import { Blank, Caption, Dialog, Fact, IconButton, Loading, notify, report, useAction, type Icon } from './ui'
import { useWorkspace, workflowResult } from './workspace'
import './workshop.css'

const types: Record<string, Icon> = { route: Route, map: Map, visual: ScanLine, playlist: SquareStack, strategy: Shield }
const local = (work: Work) => work.source === 'local'
const installed = (work: Work) => work.installed.length > 0
const typeName = (work: Work) => t('pack.' + work.type, undefined, 'workshop.unknown')

function WorkDetails({ work, busy, change, exportVersion }: {
  work: Work
  busy: boolean
  change: (action: () => Promise<Work[]>) => void
  exportVersion: (version: string) => void
}) {
  const { enqueue } = useWorkspace()
  const readonly = useActive()
  const playlist = useAction()
  const [deactivating, confirm] = useState(false)
  const { id, remoteVersion, active } = work
  const Glyph = types[work.type] ?? Boxes
  const action = t(local(work) ? 'workshop.deactivate' : 'workshop.unsubscribe')
  async function appendPlaylist() {
    const started = performance.now()
    const jobs = await request('playlist', { id })
    let result: WorkflowResult = 'failed'
    try { result = enqueue(jobs) ? 'ok' : 'memoryOnly' }
    finally { workflowResult(started, result, jobs.length, jobs[0].sourcePack) }
  }
  return <>
    <div className="panel stack page-scroll">
      <section className="panel-section stack">
        <div className="h-stack">
          <div className="pack-mark"><Glyph size={22} /></div>
          <div className="fill"><h2 className="line" title={work.title}>{work.title}</h2>
            <small>{typeName(work)}</small></div>
        </div>
        {work.description && <p className="copy">{work.description}</p>}
        {work.type === 'strategy' && <small>{t('workshop.strategyNote')}</small>}
        {active && work.type === 'route' && <small>{t('workshop.copyToLocal')}</small>}
        {active && work.type === 'playlist' && <button className="button primary" disabled={readonly || playlist.busy || busy}
          onClick={() => playlist.run(appendPlaylist)}>
          <SquareStack size={16} />{t('wf.append')}
        </button>}
        {work.available && <button className="button primary" disabled={busy || readonly}
          onClick={() => change(() => request('install', { id }))}>
          <Download size={16} />{t(installed(work) ? 'workshop.update' : 'workshop.install')} {remoteVersion}
        </button>}
        <div className="stat-grid">
          <Fact label={t('workshop.origin')}>{t(local(work) ? 'workshop.local' : 'workshop.catalog')}</Fact>
          <Fact label={t('workshop.author')}>{work.author}</Fact>
          <Fact label={t('workshop.id')}><span className="copy">{id}</span></Fact>
          <Fact label={t('workshop.language')}>{work.locale || t('workshop.general')}</Fact>
          <Fact label={t('workshop.targetMap')}>{work.mapId || t('workshop.general')}</Fact>
          <Fact label={t('workshop.active')}>{active || t('workshop.notActive')}</Fact>
          {remoteVersion && <Fact label={t('workshop.remote')}>{remoteVersion}</Fact>}
        </div>
        {work.hash && <div className="stack compact-stack">
          <small>{t(installed(work) ? 'workshop.installedHash' : 'workshop.remoteHash')}</small>
          <code className="copy hash">{work.hash}</code>
          {installed(work) && work.remoteHash && <>
            <small>{t('workshop.remoteHash')}</small>
            <code className="copy hash">{work.remoteHash}</code>
          </>}
          {work.remoteType && work.remoteType !== work.type && <small>{t('workshop.typeConflict')}</small>}
        </div>}
      </section>
      {installed(work) && <section className="panel-section stack">
        <Caption side={!!active && work.installed.some(v => v !== active && !work.blocked.includes(v)) &&
          <button className="link" disabled={busy || readonly} onClick={() => change(() => request('rollback', { id }))}>
            <RotateCcw size={14} />{t('workshop.rollback')}
          </button>}>
          {t('workshop.versions')}
        </Caption>
        <div className="local-versions">
          {work.installed.map(v => {
            const blocked = work.blocked.includes(v)
            return <div key={v} className="h-stack">
              <span className="fill line">{v}</span>
              {blocked ? <small>{t('workshop.blocked')}</small>
                : active === v ? <span className="tag good"><Check size={13} />{t('workshop.active')}</span>
                  : <button className="button compact" disabled={busy || readonly}
                    onClick={() => change(() => request('activate', { id, version: v }))}>{t('workshop.activate')}</button>}
              <IconButton icon={ArrowDownToLine} label={t('common.export')}
                disabled={blocked || busy} onClick={() => exportVersion(v)} />
            </div>
          })}
        </div>
        {active && <button className="link" disabled={busy || readonly} onClick={() => confirm(true)}>{action}</button>}
      </section>}
    </div>
    {deactivating && <Dialog title={action} close={() => confirm(false)}
      footer={<><button className="button" onClick={() => confirm(false)}>{t('common.cancel')}</button>
        <button className="button primary" disabled={readonly || busy} onClick={() => {
          confirm(false)
          change(() => request('unsubscribe', { id }))
        }}>{action}</button></>}>
      <p>{t('workshop.confirm', { name: work.title })}</p>
    </Dialog>}
  </>
}
export default function Workshop() {
  const { home, configure, refreshLibrary } = useWorkspace()
  const readonly = useActive()
  const [data, setData] = useState<Work[]>()
  const [query, setQuery] = useState('')
  const [category, filter] = useState('')
  const [includeIndex, showIndex] = useState(false)
  const [selected, choose] = useState('')
  const { busy, run } = useAction()
  const configured = !!home?.settings.catalogUrl
  useEffect(() => {
    if (!desktop) return
    let live = true
    request('workshop', { refresh: false }).then(rows => {
      if (live) setData(rows)
    }, err => { if (live) { report(err); setData([]) } })
    return () => { live = false }
  }, [])
  function change(load: () => Promise<Work[] | null>, key = 'workshop.updated') {
    void run(async () => {
      const next = await load()
      if (!next) return
      if (key === 'workshop.imported') {
        const updated = next.find(row => data?.find(old => old.id === row.id)?.active !== row.active)
        if (updated) choose(updated.id)
        setQuery('')
        filter('')
        showIndex(false)
      }
      setData(next)
      await refreshLibrary()
      notify(t(key))
    })
  }
  function openSettings() { configure('general') }
  const matches = (data ?? []).filter(work =>
    (!category || category === work.type) && (includeIndex || installed(work))
    && [work.title, work.author, work.id].some(text => text.toLowerCase().includes(query.trim().toLowerCase())))
  const current = matches.find(work => work.id === selected) ?? matches[0]
  const disabled = busy || !home || !data
  return <div className="page workshop">
    <div className="toolbar">
      <button className="button primary" disabled={disabled || readonly}
        onClick={() => change(() => request('importPack', { folder: false }), 'workshop.imported')}>
        <FileArchive size={16} />{t('workshop.zip')}
      </button>
      <button className="button" disabled={disabled || readonly}
        onClick={() => change(() => request('importPack', { folder: true }), 'workshop.imported')}>
        <FolderInput size={16} />{t('workshop.folder')}
      </button>
      <div className="fill" />
      <button className="button" onClick={openSettings}><Settings2 size={16} />{t('workshop.source')}</button>
      <button className="button" disabled={disabled || !configured || readonly}
        onClick={() => change(() => request('workshop', { refresh: true }), 'workshop.synced')}>
        <RefreshCw size={15} className={busy ? 'spin' : ''} />{t('workshop.sync')}
      </button>
    </div>
    {readonly && <div className="warning" role="status">{t('workshop.running')}</div>}
    <div className="split fill">
      <div className="panel pack-browser">
        <div className="panel-header toolbar">
          <div className="search fill">
            <Search size={16} />
            <input aria-label={t('common.search')} placeholder={t('workshop.search')} value={query}
              onChange={e => setQuery(e.target.value)} />
            {query && <IconButton icon={X} label={t('common.clear')} onClick={() => setQuery('')} />}
          </div>
          <select aria-label={t('workshop.categories')} value={category} onChange={e => filter(e.target.value)}>
            <option value="">{t('workshop.categories')}</option>
            {Object.keys(types).map(type => <option key={type} value={type}>{t('pack.' + type)}</option>)}
          </select>
          {data?.some(work => !installed(work)) && <label className="check"><input type="checkbox" checked={includeIndex}
            onChange={e => showIndex(e.target.checked)} />{t('workshop.includeIndex')}</label>}
        </div>
        <div className="panel-scroll">
          {!data && desktop ? <Loading /> : !data?.length ?
            <Blank icon={Boxes} title={t('workshop.empty')} text={t('workshop.hint')}
              action={!configured && <button className="button" onClick={openSettings}>{t('workshop.openSettings')}</button>} />
            : !includeIndex && !data.some(installed) ? <Blank icon={Boxes} title={t('workshop.empty')} text={t('workshop.noneInstalled')} />
            : !matches.length ? <Blank icon={Search} title={t('workshop.noMatch')} text={t('workshop.noMatchHelp')} />
              : <div className="pack-list">
                {matches.map(work => {
                  const Glyph = types[work.type] ?? Boxes
                  return <button key={work.id} aria-pressed={work.id === current.id} onClick={() => choose(work.id)}>
                    <div className="pack-mark"><Glyph size={19} /></div>
                    <div className="fill">
                      <div className="line">{work.title}</div>
                      <small className="line">{typeName(work)} · {work.author} · {work.version || work.active}</small>
                    </div>
                    {installed(work) && <span className={'tag' + (work.active ? ' good' : '')}>{t(
                      work.available ? 'workshop.upgrade' : work.active ? 'workshop.installed' : 'workshop.notActive',
                    )}</span>}
                  </button>
                })}
              </div>}
        </div>
      </div>
      {current ? <WorkDetails key={current.id} work={current} busy={busy} change={change}
        exportVersion={version => run(async () => {
          const path = await request('exportPack', { id: current.id, version })
          if (path) notify(t('common.exported', { path }))
        })} /> : <div className="panel panel-section stack">
          <Caption>{t('workshop.details')}</Caption><p>{t('workshop.choose')}</p>
          <small>{t('workshop.intro')}</small>
        </div>}
    </div>
  </div>
}
