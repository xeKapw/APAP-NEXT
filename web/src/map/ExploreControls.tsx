import { useRelief } from './TerrainMap'
import { Bot, X } from 'lucide-react'
import { desktop, receive, request, useSnapshot, useTaskActive } from '../bridge'
import type { Atlas, ExploreOptions } from '../model'
import { pointLabel, t } from '../text'
import { IconButton, Segments, Switch, useAction } from '../ui'
import { useWorkspace } from '../workspace'
import { CursorPicker } from './CursorPicker'
import { PreviewCursor, savePlayer, usePlayer, type Range } from './PlayerCursor'
import './explore.css'

const idle: ExploreOptions = { locate: false, scan: false, rotate: false }
const ranges = (['off', '60', '90'] as const).map(key =>
  ({ key, title: key === 'off' ? t('explore.off') : t('unit.m', { n: key }) }))

export function ExploreStatus() {
  const relief = useRelief()
  const data = useSnapshot()
  if (!data?.explore) return null
  const { scan, rotate } = data.explore
  const waiting = rotate && !data.device.foreground
  const label = data.status !== 'task.explore' ? data.status
    : data.pose ? scan ? 'explore.scanning' : 'explore.located' : 'explore.rotating'
  return <span className="explore-status">
    {t(label)}{data.pose && ' · ' + pointLabel(data.pose, relief)}
    {waiting && data.pose && ' · ' + t('explore.background')}
  </span>
}

export function ExploreControls({ menu, change, atlas, reveal }: {
  menu?: string; change: (key?: 'cursor' | 'explore') => void; atlas?: Atlas; reveal: () => void
}) {
  const { home, starting, switchingMap, resources } = useWorkspace()
  const { cursor, item, range } = usePlayer()
  const task = useTaskActive()
  const data = useSnapshot()
  const mode = data?.explore ?? idle
  const action = useAction()
  const locked = task || starting || switchingMap || action.busy || !desktop || !atlas
  const settings = home?.settings
  function toggle(key: keyof ExploreOptions, enabled: boolean) {
    if (!atlas || locked) return
    void action.run(async () => {
      const next = await request('explore', { mapId: atlas.id, mode: { ...mode, [key]: enabled } }).catch(resources.handleStartError)
      if (!next) return
      receive(next)
      if (enabled && key !== 'rotate' && next.explore) reveal()
    })
  }
  const assistant = [t('explore.title'), t('explore.locate'), t('explore.scan'), t('explore.rotate')].join(' · ')
  const reason = !desktop ? 'shell.desktopOnly' : task ? 'explore.busy' : !atlas ? 'explore.switchMap'
    : !atlas.hasImage ? 'explore.map' : undefined
  return <>
    <span className="map-divider"/>
    <IconButton icon={Bot} label={t('explore.title')} title={assistant} active={mode.locate || mode.scan || mode.rotate}
      aria-expanded={menu === 'explore'} onClick={() => change(menu === 'explore' ? undefined : 'explore')}/>
    <button className="icon-button cursor-toggle" aria-expanded={menu === 'cursor'}
      aria-label={t('map.cursor')} title={[t('map.cursor'), item?.name].filter(Boolean).join(' · ')}
      onClick={() => change(menu === 'cursor' ? undefined : 'cursor')}>
      <PreviewCursor id={cursor} item={item}/>
    </button>
    {menu === 'cursor' && <CursorPicker/>}
    {menu === 'explore' && <section className="explore-pop float" aria-label={t('explore.title')}>
      <div className="caption"><h3>{t('explore.title')}</h3>
        <IconButton icon={X} label={t('common.close')} onClick={() => change()} />
      </div>
      <Switch label={t('explore.locate')} help={t(mode.scan ? 'explore.scanLocation' : 'explore.locateHelp')}
        checked={mode.locate || mode.scan} disabled={locked || !atlas?.hasImage || mode.scan} onChange={v => toggle('locate', v)} />
      <Switch label={t('explore.scan')} help={t('explore.scanHelp')} checked={mode.scan}
        disabled={locked || !atlas?.hasImage} onChange={v => toggle('scan', v)} />
      <Switch label={t('explore.rotate')} checked={mode.rotate} disabled={locked}
        help={settings ? t('explore.rotateHelp', { s: settings.switchSeconds, keys: settings.partyKeys }) : t('explore.rotatePreview')}
        onChange={v => toggle('rotate', v)} />
      <div className="explore-range"><small>{t('explore.coverage')}</small>
        <Segments<Range> items={ranges} value={range} label={t('explore.coverage')} onChange={range => savePlayer({ range })}/>
      </div>
      <small className="explore-note">{reason ? t(reason) : t('explore.hint', { key: settings?.device.stopKey ?? '' })}</small>
    </section>}
  </>
}
