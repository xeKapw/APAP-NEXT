import { useEffect, useRef, useState } from 'react'
import { ImagePlus } from 'lucide-react'
import { request, useActive } from '../bridge'
import { mapName, t } from '../text'
import { Dialog, Field, notify, Numeric, useAction, validNumber } from '../ui'
import { useWorkspace } from '../workspace'

const ratioLimits = { min: 0.001, max: 100 }

export default function AtlasDialog() {
  const { home, mapDialog, showMapDialog, setAtlas } = useWorkspace()
  const [version, setVersion] = useState(home?.atlas.version || '')
  const [meters, setMeters] = useState(home?.atlas.metersPerPixel ?? 0)
  const { busy, run } = useAction()
  const active = useActive()
  const close = () => showMapDialog(undefined)
  const choosing = mapDialog === 'import'
  function apply() {
    return run(async () => {
      const atlas = await request(choosing ? 'chooseMap' : 'calibrate', {
        version: version.trim(), metersPerPixel: meters,
      })
      if (!atlas) return
      setAtlas(atlas)
      close()
      notify(t('atlas.done'))
    })
  }
  if (mapDialog === 'download') return <DownloadDialog close={close} />
  return <Dialog title={t(choosing ? 'atlas.import' : 'atlas.calibrate')} close={close} busy={busy} footer={<>
    <button className="button" onClick={close} disabled={busy}>{t('common.cancel')}</button>
    <button className="button primary" onClick={apply} disabled={!home || busy || active || !version.trim() || !validNumber(meters, ratioLimits)}>
      {choosing && <ImagePlus size={16} />}{t(choosing ? 'atlas.pick' : 'common.apply')}
    </button>
  </>}>
    {active && <div className="warning">{t('settings.running')}</div>}
    {choosing && <p>{t('atlas.about')}</p>}
    <div className="two">
      <Field label={t('atlas.version')}><input maxLength={64} value={version} onChange={e => setVersion(e.target.value)} /></Field>
      <Field label={t('atlas.ratio')}><Numeric value={meters} {...ratioLimits} onChange={setMeters} /></Field>
    </div>
    <p>{t('atlas.hint')}</p>
    {home?.atlas.hasImage && <small>{t('atlas.before')}</small>}
  </Dialog>
}

function DownloadDialog({ close }: { close: () => void }) {
  const { home, refreshLibrary } = useWorkspace()
  const maps = home?.atlases ?? []
  const [selected, select] = useState(() => maps.filter(a => !a.hasImage).map(a => a.id))
  const [source, setSource] = useState('auto')
  const [current, setCurrent] = useState('')
  const [progress, update] = useState<{ phase: string; count: number } | null>(null)
  const stopped = useRef(false)
  const { busy, run } = useAction()
  const active = useActive()
  useEffect(() => {
    if (!current) return
    let live = true
    const timer = setInterval(() => {
      request('mapProgress').then(value => { if (live) update(value) }, () => {})
    }, 400)
    return () => { live = false; clearInterval(timer) }
  }, [current])
  function start() {
    return run(async () => {
      stopped.current = false
      try {
        for (const id of selected) {
          if (stopped.current) return
          setCurrent(id)
          update(null)
          if (!await request('downloadMap', { id, source })) return
          await refreshLibrary()
          select(prev => prev.filter(item => item !== id))
        }
        close()
        notify(t('atlas.done'))
      } finally { setCurrent('') }
    })
  }
  return <Dialog title={t('atlas.download')} close={close} busy={busy} footer={busy
    ? <button className="button" onClick={() => { stopped.current = true; void request('cancelMap') }}>{t('atlas.pause')}</button>
    : <>
      <button className="button" onClick={close}>{t('common.close')}</button>
      <button className="button primary" disabled={active || !selected.length} onClick={start}>{t('atlas.fetch')}</button>
    </>}>
    {active && <div className="warning">{t('settings.running')}</div>}
    {maps.map(a => <label key={a.id} className="h-stack">
      <input type="checkbox" disabled={busy} checked={selected.includes(a.id)} onChange={e =>
        select(e.target.checked ? [...selected, a.id] : selected.filter(id => id !== a.id))} />
      {mapName(a.id)} <span className="tag">{t(a.hasImage ? 'atlas.loaded' : 'atlas.empty')}</span>
    </label>)}
    <Field label={t('atlas.source')}><select disabled={busy} value={source} onChange={e => setSource(e.target.value)}>
      <option value="auto">{t('atlas.auto')}</option><option value="github">{t('atlas.github')}</option>
    </select></Field>
    <small>{t('atlas.defaults')}</small>
    {maps.some(a => a.hasImage && selected.includes(a.id)) && <div className="warning">{t('atlas.overwrite')}</div>}
    {current && <div className="stack" role="status">
      {mapName(current)} {progress && t(progress.phase, { count: progress.count })}
      <progress max={1024} value={progress?.phase === 'atlas.tiles' ? progress.count : undefined} />
    </div>}
    <p>{t('atlas.resume')}</p>
  </Dialog>
}
