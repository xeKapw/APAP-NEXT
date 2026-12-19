import { useState } from 'react'
import { Play, Square, Waypoints } from 'lucide-react'
import { useSnapshot, useTaskActive } from '../bridge'
import { ImportRoute, Progress } from '../Jobs'
import { emergencyStop, useWorkspace } from '../workspace'
import { mapName, t } from '../text'
import { useAction } from '../ui'
import { row, valid, type Row } from '../workflowPlan'
import { Settings } from '../WorkflowRows'
import type { Route } from '../model'
import './farmPanel.css'

export function FarmPanel({route}: {route?:Route}) {
  const { home, selected, setSelected, edit, start, enqueue, starting, switchingMap, selectMap } = useWorkspace()
  const active = useTaskActive()
  const live = useSnapshot()
  const {busy,run} = useAction()
  const [defaults,set] = useState<Row>(() => {
    try {
      const saved = JSON.parse(localStorage.getItem('apap.options.farm') || 'null')
      if (saved?.kind === 'farm' && valid({plans:[{id:'draft',name:'farm',rows:[saved]}],selected:'draft'})) return saved
    } catch { /* defaults */ }
    return row('farm')
  })
  const [changes, saveChanges] = useState<Record<string, Partial<Row>>>({})
  const preset = route?.id === selected ? route.farmOptions : undefined
  const draft = preset ? { ...defaults, ...preset, axis: preset.axis, ...changes[selected] } : defaults
  const locked = busy || active || starting || switchingMap
  const routes = home?.routes.filter(s=>s.mapId===home.atlas.id) ?? []
  const bases = route?.points.flatMap((p,i)=>p.station ? [{...p.station,i}] : []) ?? []
  const job = {plugin:'farm' as const,category:'daily' as const,routeId:selected,rounds:draft.rounds || 1,resume:false,
    deathRetryCount:draft.deathRetryCount,
    smart:draft.smart,axis:draft.axis,delay:draft.delay,cooldown:draft.cooldown,dwell:draft.dwell,
    soft:draft.soft,hard:draft.hard,collect:draft.collect ?? true,fightSeconds:draft.seconds}
  const invalid = !!draft.hard && (draft.soft ?? 0) >= draft.hard
  const ready = !locked && !invalid && route && route.id===selected && !routes.find(r=>r.id===selected)?.previewOnly
  return <aside className="patrol-panel farm-panel">
    <div className="panel-scroll stack panel-section">
      <div className="caption"><h2>{t('farm.runTitle')}</h2>{!locked && <ImportRoute onImported={setSelected}/>}</div>
      <select disabled={locked} value={home?.atlas.id} aria-label={t('wf.map')} onChange={e=>run(()=>selectMap(e.target.value))}>
        {home?.atlases?.map(a=><option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
      </select>
      <select disabled={locked} value={routes.some(s=>s.id===selected)?selected:''} aria-label={t('task.route')} onChange={e=>setSelected(e.target.value)}>
        <option value="" disabled>{t('farm.chooseLine')}</option>
        {routes.map(s=><option value={s.id} key={s.id}>{s.name}</option>)}
      </select>
      {active && live && <Progress data={live}/>}
      {route && <section className="base-list">
        <b>{t('farm.summary',{ n:route.points.length, count:bases.length })}</b>
        {bases.map(b=><p key={b.i}>
          #{b.i+1} · {t('farm.mode.'+(b.mode ?? 'auto'))} · {b.sweep?.length ? t('farm.circuit',{n:b.laps ?? 1}):''}
          {' '}{t('farm.baseInfo',{sec:b.seconds,soft:b.inner?.length?t('farm.poly'):b.soft,hard:b.outer?.length?t('farm.poly'):b.hard})}
          {b.mode !== 'normal' && <small className="camp-stats">{t('farm.campInfo',{
            n:b.bossCampKills ?? 5, sec:b.bossRespawnS ?? 60, limit:b.bossDailyLimit === 0?t('farm.noLimit'):b.bossDailyLimit ?? 5
          })}</small>}
        </p>)}
        {!bases.length && <p>{t('farm.none')}</p>}
      </section>}
      {preset && <small>{t('convert.preset')}</small>}
      {route && !route.points[0]?.teleport && <small className="warn-ink">{t('convert.startHere')}</small>}
      <label className="switch-field">{t('farm.smart')}<input type="checkbox" role="switch" disabled={locked}
        checked={!!draft.smart} onChange={()=>change({smart:!draft.smart})}/></label>
      <details><summary>{t('farm.more')}</summary>
        <fieldset className="plugin-options" disabled={locked}><Settings key={route?.id} r={draft} patch={change} direct/></fieldset>
      </details>
      {invalid && <p className="warning">{t('farm.zoneError')}</p>}
      <button className="link" disabled={locked} onClick={()=>edit(route?.id ?? '')}><Waypoints size={16}/>{t('farm.make')}</button>
    </div>
    <div className="patrol-footer">
      {active && live?.plugin === 'farm'
        ? <button className="button stop" onClick={emergencyStop}><Square size={13} fill="currentColor"/>{t('task.stop')}</button>
        : <button className="button primary" disabled={!ready} onClick={()=>run(()=>start([job]))}><Play size={15} fill="currentColor"/>{t('farm.run')}</button>}
      <button className="button" disabled={!ready} onClick={()=>enqueue([job])}>{t('farm.queue')}</button>
    </div>
  </aside>
  function change(value:Partial<Row>) {
    if (preset) {
      saveChanges(prev => ({ ...prev, [selected]: { ...prev[selected], ...value } }))
      return
    }
    const next={...draft,...value}
    set(next)
    try {localStorage.setItem('apap.options.farm',JSON.stringify(next))} catch { /* session only */ }
  }
}
