import { useWorkspace } from './workspace'
import { useState } from 'react'
import { CheckCheck, ChevronDown, ChevronsDown, GitBranch, GripHorizontal, Mic, Plus, Route, Search, Sprout, Egg } from 'lucide-react'
import { t } from './text'
import { icons } from './WorkflowRows'
import { utilityKinds, type Kind, type Row } from './workflowPlan'

const upcoming = { egg: Egg, check: CheckCheck, record: Mic, follow: Route, gather: Sprout,
  breakLoop: GitBranch, nextLoop: GitBranch }
type Item = Kind | keyof typeof upcoming
const groups: { key: string; items: Item[] }[] = [
  { key: 'explore', items: ['patrol', 'farm', 'farm_shiny', 'egg'] },
  { key: 'routes', items: ['check', 'record', 'follow'] },
  { key: 'control', items: ['loop', 'wait', 'condition', 'breakLoop', 'nextLoop'] },
  { key: 'finish', items: ['gather', 'shutdown'] },
  { key: 'home', items: [...utilityKinds] },
]
const available = (item: Item): item is Kind => Object.hasOwn(icons, item)

export function WorkflowPicker({ depth, rows, inside, add, pick }: {
  depth: number; rows: Row[]; inside: string; add: (kind: Kind) => void; pick: (target?: string) => void
}) {
  const { disabledPlugins, home } = useWorkspace()
  const [query, search] = useState('')
  const [closed, fold] = useState<string[]>([])
  const [height, resize] = useState(48)
  function adjust(n: number) { resize(Math.max(24, Math.min(76, Math.round(n)))) }
  const filter = query.trim().toLowerCase()
  const visible = groups.map(({ key, items }) => {
    const title = t('wf.group.' + key)
    return { key, title, items: items.filter(item => !disabledPlugins.includes(item) && [title, t('task.' + item), item].some(v => v.toLowerCase().includes(filter))) }
  }).filter(group => group.items.length)
  function tile(item: Item) {
    const title = t('task.' + item)
    if (!available(item)) {
      const Icon = upcoming[item]
      return <button key={item} disabled title={t('wf.pendingTask')}><Icon /><span>{title}</span><small>{t('wf.soon')}</small></button>
    }
    const Icon = icons[item]
    const count = rows.filter(row => row.kind === item).length
    return <button key={item} title={t('wf.hint.' + item)} onClick={() => add(item)}
      disabled={(item === 'condition' && depth >= 8) || (item === 'loop' && !!inside) || (item === 'shutdown' && (!!inside || count > 0 || home?.sessionChild))}>
      <Plus /><Icon /><span>{title}</span>{count > 0 && <small aria-label={t('wf.added', { n: count })}>{count}</small>}
    </button>
  }
  return <section id="workflow-picker" className="wf-picker" aria-label={t('wf.library')} style={{ flexBasis: height + '%' }}>
    <div className="wf-resize" role="separator" tabIndex={0} aria-label={t('wf.resize')}
      aria-valuemin={24} aria-valuemax={76} aria-valuenow={height}
      onKeyDown={e => {
        if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return
        e.preventDefault()
        adjust(height + (e.key === 'ArrowUp' ? 5 : -5))
      }}
      onPointerDown={e => e.currentTarget.setPointerCapture(e.pointerId)}
      onPointerMove={e => {
        if (!e.currentTarget.hasPointerCapture(e.pointerId)) return
        const panel = e.currentTarget.parentElement!
        adjust(100 * (panel.getBoundingClientRect().bottom - e.clientY + 7) / panel.parentElement!.clientHeight)
      }}><GripHorizontal /></div>
    <header>
      {inside && <button className="wf-target" title={t('wf.toEnd')} onClick={() => pick('')}>{depth > 0 && (inside.startsWith('else:') ? 'Else · ' : 'If · ')}{t('wf.exitLoop')}</button>}
      <label><Search /><input autoFocus type="search" placeholder={t('wf.search')} aria-label={t('wf.search')}
        value={query} onChange={e => { search(e.target.value); fold([]) }} /></label>
      <button title={t('wf.hide')} onClick={() => pick()}><ChevronsDown /></button>
    </header>
    <div className="wf-catalog">
      {!visible.length && <small>{t('wf.noResults')}</small>}
      {visible.map(({ key, title, items }) => {
        const hidden = closed.includes(key)
        return <section key={key}>
          <button className="wf-group" aria-expanded={!hidden}
            onClick={() => fold(hidden ? closed.filter(k => k !== key) : [...closed, key])}>
            <ChevronDown />{title}<small>({items.length})</small>
          </button>
          {!hidden && <div className="wf-grid">{items.map(tile)}</div>}
        </section>
      })}
    </div>
  </section>
}
