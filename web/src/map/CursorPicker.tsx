import { useEffect, useRef, useState } from 'react'
import { ArrowLeft, Check, ChevronRight, RefreshCw, Search, Sparkles } from 'lucide-react'
import { request } from '../bridge'
import type { CursorItem } from '../model'
import { t } from '../text'
import { IconButton } from '../ui'
import { browserIndex, builtins, PreviewCursor, savePlayer, usePlayer, variantLabel } from './PlayerCursor'
import './cursorPicker.css'

function Choice({ item, index, grid, cycle }: {
  item: CursorItem; index: number; grid: boolean; cycle: (index: number) => void
}) {
  const { cursor } = usePlayer()
  const row = useRef<HTMLDivElement>(null)
  const [visible, show] = useState(!grid)
  useEffect(() => {
    if (!grid || !row.current) return
    const observer = new IntersectionObserver(([entry]) => show(entry.isIntersecting), { root: row.current.parentElement })
    observer.observe(row.current)
    return () => observer.disconnect()
  }, [grid])
  const multi = item.variants.length > 1
  const id = item.variants[index] ?? 'morph_' + item.id
  const active = cursor === id
  const variant = variantLabel(item, id)
  const title = t('cursor.name', { name: item.name, no: item.no, variant })
  const builtin = builtins.some(b => b.id === item.id)
  return <div className="cursor-choice" ref={row}>
    <button className="cursor-select" title={title} aria-pressed={active} onClick={() => savePlayer({ cursor: id, item })}>
      <span className="cursor-icon">{visible && <PreviewCursor id={id} item={item}/>}</span>
      <span className="cursor-copy">
        <span className="line">{!grid && index ? t('cursor.withVariant', { name: item.name, variant }) : item.name}</span>
        <small>{grid ? index ? variant : t('cursor.no', { no: item.no })
          : t(builtin ? 'cursor.builtin' : 'cursor.online', { no: item.no })}</small>
      </span>
      {active && <Check size={14} className="cursor-check"/>}
    </button>
    {multi && <button className={'cursor-cycle' + (index === item.variants.length ? ' morph' : index ? ' shiny' : '')}
      title={t('cursor.cycle', { name: item.name, variant })} aria-label={t('cursor.cycle', { name: item.name, variant })}
      onClick={() => {
        const next = (index + 1) % (item.variants.length + 1)
        cycle(next)
        if (active) savePlayer({ cursor: item.variants[next] ?? 'morph_' + item.id, item })
      }}>
      {index === item.variants.length ? t('cursor.fade') : t('cursor.star', { n: index && item.variants.length > 2 ? index : '' })}
    </button>}
  </div>
}

export function CursorPicker() {
  const { cursor, item: equipped } = usePlayer()
  const [more, expand] = useState(false)
  const [query, search] = useState('')
  const [catalog, setCatalog] = useState<CursorItem[]>()
  const [offline, setOffline] = useState(false)
  const [loading, setLoading] = useState(false)
  const [revision, reloadImages] = useState(0)
  const [indices, setIndices] = useState<Record<string, number>>({})
  async function load(refresh: boolean) {
    setLoading(true)
    try {
      const result = browserIndex ? { items: (await browserIndex()).items, offline: true } : await request('cursorCatalog', { refresh })
      setCatalog(result.items)
      setOffline(result.offline)
      if (refresh) reloadImages(n => n + 1)
    } catch { setOffline(true) }
    finally { setLoading(false) }
  }
  const q = query.trim().toLowerCase().replace(/^no\.?\s*|^#/, '')
  const filtered = catalog?.filter(i => i.name.toLowerCase().includes(q) || i.id.includes(q) ||
    i.no.toLowerCase().padStart(3, '0').includes(q))
  function choice(item: CursorItem) {
    const selected = cursor === 'morph_' + item.id ? item.variants.length : item.variants.indexOf(cursor)
    const index = selected >= 0 ? selected : indices[item.id] ?? 0
    return <Choice key={item.id} grid={more} item={item} index={index}
      cycle={next => setIndices(prev => ({ ...prev, [item.id]: next }))} />
  }
  return <section className={'cursor-pop float' + (more ? ' more' : '')} aria-label={t('map.cursor')}>
    {!more ? <>
      <div className="cursor-title"><b>{t('cursor.title')}</b><small>{t('cursor.animation')}</small></div>
      <button className="cursor-select" aria-pressed={!equipped} onClick={() => savePlayer({ cursor: 'default', item: undefined })}>
        <span className="cursor-icon"><PreviewCursor id="default" /></span>
        <span className="cursor-copy">{t('cursor.default')}<small>{t('cursor.classic')}</small></span>
        {!equipped && <Check size={14} className="cursor-check"/>}
      </button>
      {builtins.map(choice)}
      {equipped && !builtins.some(b => b.id === equipped.id) && choice(equipped)}
      <button className="cursor-more" onClick={() => { expand(true); if (!catalog && !loading) void load(false) }}>
        <Sparkles size={15}/><span>{t('cursor.more')}</span><small>{t('cursor.wiki')}</small><ChevronRight size={15}/>
      </button>
    </> : <>
      <div className="cursor-title">
        <IconButton icon={ArrowLeft} label={t('cursor.back')} onClick={() => expand(false)}/>
        <b>{t('cursor.catalog')}</b>
        <small>{catalog?.length ? t('cursor.count', { n: catalog.length }) : ''}</small>
        <IconButton icon={RefreshCw} className={loading ? 'refreshing' : ''} label={t('common.refresh')}
          disabled={loading} onClick={() => void load(true)}/>
      </div>
      <label className="kibo-search"><Search size={15}/>
        <input autoFocus value={query} onChange={e => search(e.target.value)} placeholder={t('cursor.search')} aria-label={t('cursor.search')}/>
      </label>
      {offline && !loading && <small className={catalog?.length ? 'cursor-info' : 'cursor-warning'} role="status">
        {t(catalog?.length ? 'cursor.cached' : 'cursor.failed')}
      </small>}
      {filtered?.length ? <div key={revision + ':' + q} className="cursor-grid">{filtered.map(choice)}</div>
        : loading || !offline ? <p className="cursor-message">{t(loading ? 'cursor.loading' : 'cursor.empty')}</p> : null}
    </>}
    <small className="cursor-credit">{t('cursor.credit')}</small>
  </section>
}
