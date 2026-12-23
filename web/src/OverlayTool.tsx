import { useEffect, useRef, useState } from 'react'
import { Radar, RotateCcw, Layers } from 'lucide-react'
import { desktop, receive, request, useSnapshot } from './bridge'
import type { OverlayOptions } from './model'
import { t } from './text'
import { Dialog, useAction } from './ui'
import { KeyCapture } from './Preferences'

const groups = {
  collect: ['chest', 'daily_chest', 'astraxiom', 'wumi', 'viewpoint', 'reading'],
  play: ['challenge', 'kibo_puzzle', 'repair', 'altar_part', 'other_play'],
  creature: ['kibo', 'refresh_egg', 'fixed_egg'],
}
const columns = ['miniLayers', 'largeLayers'] as const

function SpeciesSlots({ draft, set, updated }: { draft: OverlayOptions; set: (o: OverlayOptions) => void; updated: string }) {
  const [names, setNames] = useState<string[]>()
  const [active, select] = useState<number>()
  const [query, search] = useState('')
  const input = useRef<HTMLInputElement>(null)
  useEffect(() => {
    let live = true
    void request('wikiSpecies').then(list => { if (live) setNames(list) }, () => { if (live) setNames([]) })
    return () => { live = false }
  }, [updated])
  useEffect(() => { if (active !== undefined) input.current?.focus() }, [active])
  const slots = draft.speciesSlots ?? Array<string>(8).fill('')
  const term = query.trim().toLowerCase()
  const rank = (s: string) => s.toLowerCase() === term ? 0 : s.toLowerCase().startsWith(term) ? 1 : 2
  const choices = active === undefined ? [] : names?.filter(n => !slots.includes(n) && n.toLowerCase().includes(term))
    .sort((a, b) => rank(a) - rank(b)) ?? []
  function choose(name: string) {
    set({ ...draft, speciesSlots: slots.map((s, i) => i === active ? name : s), showAllSpecies: !name && draft.showAllSpecies })
    select(undefined)
  }
  const hint = !columns.some(k => draft[k]?.includes('kibo')) ? 'layerHint'
    : !draft.showAllSpecies && !slots.some(Boolean) ? 'emptySlots' : 'slotHint'
  return <section className="hud-slots">
    <div className="h-stack"><b className="fill">{t('hud.species')}</b>
      <label className="h-stack"><input type="checkbox" checked={draft.showAllSpecies}
        onChange={e => set({ ...draft, showAllSpecies: e.target.checked })}/>{t('hud.showAll')}</label></div>
    <small role="status">{t('hud.' + hint)}</small>
    <div className="hud-slot-grid">{slots.map((name, i) => <button type="button" className="button" key={i}
      aria-pressed={i === active} onClick={() => { search(''); select(i === active ? undefined : i) }}>
      <span>{i + 1}</span>{name || '+'}</button>)}</div>
    {active !== undefined && <>
      <div className="h-stack"><input ref={input} className="fill" type="search" maxLength={48} aria-label={t('hud.search')}
        placeholder={t('hud.search')} value={query} onChange={e => search(e.target.value)} onKeyDown={e => {
          if (e.nativeEvent.isComposing) return
          if (e.key === 'Enter' && choices.length) { e.preventDefault(); choose(choices[0]) }
          if (e.key === 'Escape') { e.stopPropagation(); select(undefined) }
        }}/>
        {slots[active] && <button className="link" type="button" onClick={() => choose('')}>{t('hud.removeSlot')}</button>}</div>
      <div className="hud-choices" key={term}>{choices.map(n => <button type="button" className="button" key={n} onClick={() => choose(n)}>{n}</button>)}</div>
      {names && !choices.length && <small>{t(names.length ? 'hud.noMatches' : 'hud.noCatalog')}</small>}
    </>}
  </section>
}

function Resources({ options, close }: { options: OverlayOptions; close: () => void }) {
  const wiki = useSnapshot()?.wiki
  const [draft, set] = useState(options)
  const { run, busy } = useAction()
  function boxes(ids: string[], label: string) {
    return columns.map(key => {
      const list = draft[key] ?? []
      const all = ids.every(id => list.includes(id))
      return <input key={key} type="checkbox" checked={all} aria-label={label + ' · ' + t('hud.' + key)}
        ref={el => { if (el) el.indeterminate = !all && ids.some(id => list.includes(id)) }}
        onChange={() => set({ ...draft, [key]: all ? list.filter(id => !ids.includes(id)) : [...new Set([...list, ...ids])] })}/>
    })
  }
  return <div className="hud-resources"><Dialog title={t('hud.resources')} close={close} busy={busy} footer={<>
    <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
    <button className="button primary" disabled={busy || !wiki} onClick={() => void run(async () => {
      receive(await request('mapOverlay', draft)); close()
    })}>{t('common.apply')}</button>
  </>}>
    <div className="h-stack"><div className="fill"><b>{t('hud.extended')}</b>
      <small className="hud-attribution">{t('hud.attribution')}</small>
      <small>{t('hud.source')}</small>
      <small role="status">{wiki ? `${wiki.version} · ${new Date(wiki.updated).toLocaleString()} · ${t('hud.count', { n: wiki.count, done: wiki.done })}` : t('hud.offline')}</small>
    </div><button className="button" disabled={busy} onClick={() => void run(async () => receive(await request('updateWiki')))}>
      {t(busy ? 'hud.loading' : wiki ? 'hud.update' : 'hud.download')}</button></div>
    <small>{t('hud.explain')}</small>
    <fieldset disabled={busy || !wiki}>
      <div className="hud-row hud-head"><b>{t('hud.layer')}</b>{columns.map(k => <span key={k}>{t('hud.' + k)}</span>)}</div>
      {Object.entries(groups).map(([group, ids]) => <section key={group}>
        <div className={'hud-row hud-group ' + group}><b>{t('hud.' + group)}</b>{boxes(ids, t('hud.' + group))}</div>
        {ids.map(id => <div className="hud-row" key={id}><span>{t('hud.layer.' + id)}</span>{boxes([id], t('hud.layer.' + id))}</div>)}
      </section>)}
      {wiki && <SpeciesSlots draft={draft} set={set} updated={wiki.updated}/>}
      <label className="switch-field">{t('hud.hide')}<input type="checkbox" role="switch" checked={draft.hideCollected ?? true}
        onChange={e => set({ ...draft, hideCollected: e.target.checked })}/></label>
      <small>{t('hud.restore')}</small>
    </fieldset>
    <small className="hud-credit">{t('hud.credit')}</small>
  </Dialog></div>
}

export default function OverlayTool() {
  const snapshot = useSnapshot()
  const options = snapshot?.overlayOptions
  const [open, setOpen] = useState(false)
  const { run, busy } = useAction()
  if (!options) return null
  const save = (patch: Partial<OverlayOptions> & { reset?: boolean }) => void run(async () => {
    receive(await request('mapOverlay', { ...options, ...patch }))
  })
  const toggle = (key: 'mini' | 'large' | 'locked' | 'enabled' | 'planned' | 'trail') =>
    <label className="switch-field">{t('hud.' + key)}
      <input role="switch" type="checkbox" checked={options[key]} disabled={!desktop || busy}
        onChange={e => save({ [key]: e.target.checked })}/>
    </label>
  const scale = (key: 'size' | 'range' | 'opacity' | 'icon', steps: number[], unit: string) =>
    <label className="h-stack">{t('hud.' + key)}<span className="fill"/>
      <select value={options[key]} onChange={e => save({ [key]: Number(e.target.value) })}>
        {steps.map(n => <option key={n} value={n}>{n}{unit}</option>)}
      </select>
    </label>
  return <section className="panel tool-card hud-card" aria-label={t('hud.title')}>
    <header className="h-stack"><span className="tool-icon"><Radar size={21}/></span>
      <div className="fill"><h2>{t('hud.title')}</h2>
        <p role="status">{t(options.enabled && snapshot.overlayStatus || 'wf.hint.overlay')}</p></div>
      {toggle('enabled')}
    </header>
    {open && <Resources options={options} close={() => setOpen(false)}/>}
    <div className="hud-panels">
    <fieldset className="plugin-options hud-options" disabled={busy || !desktop}>
      <div className="caption">{toggle('mini')}{toggle('large')}</div>
      <small>{t('hud.pass')}</small>
      <div className="hud-row hud-head"><b>{t('hud.builtin')}</b>{columns.map(k => <span key={k}>{t('hud.' + k)}</span>)}</div>
      {(['special', 'egg'] as const).map(key => {
        const large = key === 'special' ? 'largeSpecial' : 'largeEgg'
        const checked = options[large] ?? options[key]
        return <div key={key} className="hud-row"><span>{t('hud.' + key)}</span>
          <input type="checkbox" aria-label={t('hud.miniLayers') + t('hud.' + key)} checked={options[key]}
            onChange={() => save({ [key]: !options[key], [large]: checked })}/>
          <input type="checkbox" aria-label={t('hud.largeLayers') + t('hud.' + key)} checked={checked}
            onChange={() => save({ [large]: !checked })}/>
        </div>
      })}
      {options.large && scale('icon', [16, 20, 24, 28, 32, 36, 40, 48], ' px')}
    </fieldset>
    {options.mini && <fieldset className="plugin-options hud-options" disabled={busy || !desktop}>
        <label className="h-stack hud-target">{t('hud.nearestTarget')}<span className="fill"/>
          <select value={options.targetMode} onChange={e => save({ targetMode: e.target.value as OverlayOptions['targetMode'] })}>
            {(['special', 'egg', 'both', 'none'] as const).map(mode => <option key={mode} value={mode}>{t('hud.target.' + mode)}</option>)}
          </select>
        </label>
        {scale('size', [160, 240, 280, 320, 360, 400, 480, 560, 640], ' px')}
        {scale('range', [100, 150, 200, 300, 400, 500, 600, 800, 1000, 1200], ' m')}
        {scale('opacity', [30, 50, 65, 75, 85, 90, 95, 100], '%')}
        <div className="caption hud-lines">{toggle('planned')}{toggle('trail')}</div>
        <div className="caption">{toggle('locked')}
          <button className="link h-stack" onClick={() => save({ reset: true })}><RotateCcw size={14}/>{t('hud.reset')}</button>
        </div>
        {!options.locked && <small>{t('hud.drag')}</small>}
    </fieldset>}
    </div>
    <fieldset className="plugin-options hud-options hud-shortcuts" disabled={busy || !desktop}>
      {(['captureKey', 'cycleTargetKey'] as const).map(key => <label className="field" key={key}>
        <span>{t('hud.' + key)}</span>
        <KeyCapture combination value={options[key]} onChange={value => save({ [key]: value })}/>
      </label>)}
      <small>{t('hud.shortcutHelp')}</small>
    </fieldset>
    <button className="button h-stack" disabled={busy || !desktop} onClick={() => setOpen(true)}><Layers size={16}/>{t('hud.resources')}
      <span className="fill"/><small>{snapshot.wiki ? t('hud.selected', { m: options.miniLayers?.length ?? 0, l: options.largeLayers?.length ?? 0 }) : t('hud.download')}</small>
    </button>
  </section>
}
