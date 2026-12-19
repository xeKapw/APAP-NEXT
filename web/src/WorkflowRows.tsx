import { FarmOptions } from './FarmOptions'
import { GitBranch, Swords, ArrowDown, ArrowUp, ChevronDown, Hourglass, Compass, Copy, Egg, Factory, Gift, Mail, Power, Repeat2, Sprout, Trash2 } from 'lucide-react'
import { Variables } from './Variables'
import { DragHandle } from './DragHandle'
import { mapName, t } from './text'
import { useWorkspace } from './workspace'
import { copy, insert, utilityKinds, type Row } from './workflowPlan'

export const icons = { condition: GitBranch, farm: Swords, patrol: Compass, loop: Repeat2, wait: Hourglass, daily: Gift, mail: Mail, harvest: Sprout, smelt: Factory, mill: Factory, hatch: Egg, shutdown: Power }
type Props = {
  list: Row[]; set: (list: Row[]) => void; open: string[]; toggle: (id: string) => void
  locked: boolean; current?: string; pick: (id: string) => void; out?: (item: Row, position?: number, nest?: number) => void
}
export function Settings({ r, patch, direct, compact }: { direct?: boolean; compact?: boolean; r: Row; patch: (edit: Partial<Row>) => void }) {
  const { patrol, go, home, configure } = useWorkspace()
  const loop = r.kind === 'loop'
  function number(field: 'repeats' | 'seconds' | 'gap' | 'rounds' | 'quantity', min: number, max: number, key = 'wf.' + field) {
    return <label>{t(key)}<input type="number" min={min} max={max} defaultValue={r[field] || min}
      onBlur={e => {
        const value = Math.min(max, Math.max(min, Math.trunc(Number(e.target.value))))
        e.target.value = String(value)
        if (r[field] !== value) patch({ [field]: value })
      }} /></label>
  }
  function check(field: 'skip' | 'confirm' | 'resume' | 'high' | 'rescan' | 'autoVisit', key: string) {
    return <label><input type="checkbox" checked={!!r[field]} onChange={() => patch({ [field]: !r[field] })} />{t(key)}</label>
  }
  if (r.kind === 'shutdown') return <>{number('seconds', 15, 300, 'wf.powerDelay')}<small>{t('wf.powerHint')}</small></>
  const schedule = <>
    {!direct && number('repeats', 1, loop ? 999 : 99, loop ? 'wf.loopRounds' : 'wf.repeats')}
    {!direct && number('gap', 0, 3600, loop ? 'wf.loopGap' : 'wf.gap')}
    {!loop && check('skip', 'wf.skip')}
  </>
  return <>
    {r.kind === 'patrol' && <>
      <select aria-label={t('wf.map')} value={r.map || ''} onChange={e => patch({ map: e.target.value, route: '' })}>
        <option value="">{t('wf.anyMap')}</option>
        {home?.atlases.map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
      </select>
      <select aria-label={t('task.route')} value={r.route} onChange={e => patch({ route: e.target.value })}>
        <option value="">{t('wf.fromMap')}</option>
        {r.route && !patrol.routes.some(s => s.id === r.route && !s.previewOnly) && <option disabled value={r.route}>{t('queue.missing')}</option>}
        {patrol.routes.filter(s => !s.previewOnly && (!r.map || r.map === s.mapId)).map(s => <option key={s.id} value={s.id}>{mapName(s.mapId)} · {s.name}</option>)}
      </select>
      <button onClick={() => go('map')}>{t('wf.configure')}</button>
      <button onClick={() => configure('map')}>{t('wf.settings')}</button>{number('rounds', 0, 999)}
      {r.route && check('resume', 'task.resume')}{check('confirm', 'wf.confirmPatrol')}
      {!r.route && <small className="wf-hint">{t('wf.patrolHint')} {t(r.skip ? 'wf.skipRange' : 'wf.stopRange',
        { n: patrol.checked.filter(s => !r.map || r.map === s.mapId).length })}</small>}
    </>}
    {r.kind === 'farm' && <>
      <FarmOptions direct={direct} r={r} patch={patch} />
      {number('seconds', 1, 600, 'farm.limit')}{number('rounds', 1, 999, 'task.rounds')}
      <small>{t('farm.help')}</small>
    </>}
    {r.kind === 'smelt' && r.orders && <div className="smelt-plans">
      {['smelt.first', 'smelt.second', 'smelt.shop'].map((key, unit) => {
        const group = r.orders!.slice(unit * 4, unit * 4 + 4)
        return <details key={key}>
          <summary>{t(key)} · {group.filter(o => o.recipe >= 0).length}/4</summary>
          {group.map(({ recipe, quantity }, i) => {
            const name = `${t(key)} ${i + 1}`
            function update(product: number, amount: number) {
              patch({ orders: r.orders!.map((o, j) => j === unit * 4 + i ? { recipe: product, quantity: amount } : o) })
            }
            return <div key={i} className="smelt-order">
              <span>{i + 1}</span>
              <select aria-label={name} value={recipe} onChange={e => update(Number(e.target.value), quantity)}>
                <option value={-1}>{t('smelt.skip')}</option>
                {Array.from({ length: unit === 2 ? 7 : 4 }, (_, n) => <option key={n} value={n}>{t('smelt.product.' + n)}</option>)}
              </select>
              <input type="number" min={0} max={500} disabled={recipe < 0} defaultValue={quantity} aria-label={name + ' ' + t('smelt.quantity')}
                  onBlur={e => {
                    const n = Math.min(500, Math.max(0, Math.trunc(Number(e.target.value))))
                    e.target.value = String(n)
                    if (quantity !== n) update(recipe, n)
                  }} />
            </div>
          })}
        </details>
      })}
      <small>{t('smelt.help')}</small>
    </div>}
    {r.kind === 'hatch' && <>{check('rescan', 'home.rescanOnce')}{check('autoVisit', 'home.autoVisit')}
      {r.autoVisit && <small>{t('home.autoVisitHint')}</small>}</>}
    {r.kind === 'mill' && <>
      <div className="wf-recipes">{[0, 1, 2, 3, 4, 5, 6].map(n => {
        const has = r.recipes.includes(n)
        return <label key={n}><input type="checkbox" checked={has} disabled={has && r.recipes.length === 1}
          onChange={() => patch({ recipes: has ? r.recipes.filter(v => v !== n) : [...r.recipes, n] })} />
          {has && (r.recipes.indexOf(n) + 1) + '. '}{t('recipe.' + n)}</label>
      })}</div>
      {number('quantity', 0, 99, 'home.quantity')}{check('high', 'home.high')}
    </>}
    {utilityKinds.some(kind => kind === r.kind) && number('rounds', 1, 999, 'task.rounds')}
    {r.kind === 'wait' && number('seconds', 1, 86400)}
    {compact ? <details>
      <summary>{r.repeats === 1 && !r.gap && !r.skip ? t('tools.advanced') :
        [t('wf.times', { n: r.repeats }), r.gap ? t('wf.interval', { n: r.gap }) : '', r.skip ? t('wf.skip') : ''].filter(Boolean).join(' · ')}</summary>
      {schedule}
    </details> : schedule}
  </>
}
export function WorkflowRows(props: Props) {
  const { list, set, open, toggle, locked, current, pick, out } = props
  const { home, patrol } = useWorkspace()
  const count = list.filter(s => s.kind !== 'shutdown').length
  function move(from: number, to: number) {
    const next = list.slice()
    next.splice(to, 0, ...next.splice(from, 1))
    set(next)
  }
  function summary(r: Row) {
    const route = patrol.routes.find(s => s.id === r.route)
    const routes = patrol.checked.filter(s => !r.map || r.map === s.mapId)
    const maps = [...new Set(routes.map(s => mapName(s.mapId)))].join('、') || mapName(r.map || home?.atlas.id)
    const detail = r.kind === 'loop' ? t('wf.children', { n: r.body.filter(s => s.enabled).length, total: r.body.length, rounds: r.repeats })
      : r.kind === 'wait' || r.kind === 'shutdown' ? t('wf.duration', { n: r.seconds })
      : r.kind === 'patrol' ? [r.route ? route?.name || t('queue.missing') : t('wf.fromMap'), r.route ? mapName(route?.mapId) : maps,
        !r.route && t('wf.routes', { n: routes.length }), t('task.roundCount', { n: r.rounds || (r.route ? 1 : patrol.rounds) }),
        r.confirm && t('wf.confirmPatrol')].filter(Boolean).join(' · ')
      : r.kind === 'mill' ? r.recipes.map(n => t('recipe.' + n)).join('、') + ' × ' + (r.quantity || t('home.max'))
      : r.kind === 'smelt' ? t('smelt.summary', { n: r.orders?.filter(o => o.recipe >= 0).length ?? 0 })
      : r.kind === 'hatch' ? [r.rescan && t('home.rescanOnce'), r.autoVisit && t('home.autoVisit')].filter(Boolean).join(' · ') : ''
    return [detail, r.kind !== 'patrol' && r.rounds > 1 && t('task.roundCount', { n: r.rounds }), r.kind !== 'loop' && r.repeats > 1 && t('wf.times', { n: r.repeats }),
      r.gap > 0 && t('wf.interval', { n: r.gap }), r.skip && t('wf.skip')].filter(Boolean).join(' · ')
  }
  return <div data-sort-list="" className="wf-list">{list.map((r, i) => {
    const Glyph = icons[r.kind]
    const branch = r.kind === 'condition', loop = r.kind === 'loop', power = r.kind === 'shutdown', shown = open.includes(r.id)
    const title = t('task.' + r.kind)
    const text = summary(r)
    function patch(changes: Partial<Row>) { set(list.map(s => s === r ? { ...s, ...changes } : s)) }
    return <article key={r.id} data-preview-route={r.route || undefined} data-sort-row={power ? undefined : i} id={'wf-' + r.id}
      className={'wf-row' + (loop || branch ? ' wf-loop' : '') + (current === r.id ? ' wf-current' : '')}>
      <div className="wf-line">
        {power ? <span className="wf-pin" title={t('wf.fixed')} /> :
          <DragHandle index={i} count={count} label={title} disabled={locked} onMove={move}
            onExit={out && ((position, nest) => out(r, position, nest))}
            onNest={loop || out ? undefined : target => set(insert(list.filter(s => s !== r), r, list[target].id))} />}
        <input type="checkbox" checked={r.enabled} disabled={locked} aria-label={t('wf.enable', { n: i + 1 })} onChange={() => patch({ enabled: !r.enabled })} />
        <button className="wf-summary" aria-expanded={shown} style={{ opacity: r.enabled ? 1 : .5 }} onClick={() => toggle(r.id)}>
          <Glyph /><b>{title}</b><small title={text}>{text}</small><ChevronDown />
        </button>
      </div>
      {shown && <fieldset disabled={locked}>
        {!branch && <Settings r={r} patch={patch} />}
        {!loop && !power && <Variables r={r} patch={patch} />}
        <div className="wf-actions">
          {out ? <button onClick={() => out(r)}>{t('wf.out')}</button>
            : !loop && !power && list.some(s => s.kind === 'loop') && <select value="" aria-label={t('wf.in')}
              onChange={e => set(insert(list.filter(s => s !== r), r, e.target.value))}>
              <option disabled value="">{t('wf.in')}</option>
              {list.map((s, j) => s.kind === 'loop' && <option key={s.id} value={s.id}>{j + 1} · {summary(s)}</option>)}
            </select>}
          {!power && <>
            <button disabled={!i} title={t('wf.previous')} onClick={() => move(i, i - 1)}><ArrowUp /></button>
            <button disabled={i === count - 1} title={t('wf.next')} onClick={() => move(i, i + 1)}><ArrowDown /></button>
            <button title={t('wf.duplicate')} onClick={() => set([...list.slice(0, i + 1), copy(r), ...list.slice(i + 1)])}><Copy /></button>
          </>}
          <button title={t(loop ? 'wf.dissolve' : 'common.delete')} onClick={() => set(list.flatMap(s => s === r ? branch ? [] : r.body : [s]))}>
            <Trash2 />{loop && t('wf.dissolve')}</button>
        </div>
      </fieldset>}
      {branch && (['body','alternate'] as const).map(side => <div key={side} className="wf-body">
        <b>{t(side === 'body' ? 'var.then' : 'var.other')}</b>
        <WorkflowRows {...props} list={r[side] ?? []} set={items => patch({ [side]: items })}
          out={item => {
            const next = list.map(s => s === r ? { ...s, [side]: r[side]?.filter(c => c !== item) } : s)
            next.splice(i+1,0,item)
            set(next)
          }} />
        <button disabled={locked} onClick={() => pick(side === 'body' ? r.id : 'else:'+r.id)}>↳ {t('var.addStep')}</button>
      </div>)}
      {loop && <div data-sort-inside="" className="wf-body"><WorkflowRows {...props} list={r.body} set={body => patch({ body })}
        out={(item, position = i + 1, nest = -1) => {
          const next = list.map(s => s === r ? { ...r, body: r.body.filter(c => c !== item) } : s)
          if (nest >= 0) set(insert(next, item, next[nest].id))
          else {
            next.splice(position, 0, item)
            set(next)
          }
        }} />
        <button disabled={locked} onClick={() => pick(r.id)}>↳ {t('wf.inside')}</button></div>}
    </article>
  })}</div>
}
