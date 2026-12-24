import { Check, Monitor, Moon, Sun } from 'lucide-react'
import { currentIcon, iconUrl, palettes, type Appearance } from './appearance'
import { desktop, request } from './bridge'
import { t } from './text'
import { notify, Segments, Switch, useAction } from './ui'

export type AppearanceProps = {
  value: Appearance
  change: (next: Appearance) => void
  dark: boolean
  setDark: (dark: boolean) => void
}

const modes = [
  { key: 'light', title: t('appearance.light'), icon: Sun },
  { key: 'dark', title: t('appearance.dark'), icon: Moon },
] as const

export default function AppearancePanel({ value, change, dark, setDark }: AppearanceProps) {
  const { busy, run } = useAction()
  const { palette, icon } = value
  const current = currentIcon(value)
  return <div className="page-scroll fill appearance">
    <section className="panel panel-section">
      <header>
        <div><h2>{t('palette.title')}</h2><small>{t('appearance.autoSave')}</small></div>
        <Segments label={t('appearance.mode')} value={dark ? 'dark' : 'light'} items={modes}
          onChange={mode => setDark(mode === 'dark')} />
      </header>
      <div className="skin-options" role="group" aria-label={t('palette.title')}>
        {palettes.map(key => <button key={key} className={'skin-option skin-' + key}
          aria-pressed={palette === key} onClick={() => change({ palette: key, icon })}>
          <span className="skin-art"><img alt="" src={iconUrl(key)} /></span>
          <span className="skin-name">{t('palette.' + key)}
            <span className="skin-colors" aria-hidden="true"><i /><i /><i /></span>
          </span>
          {key === palette && <span className="skin-check"><Check size={15} strokeWidth={3} /></span>}
        </button>)}
      </div>
    </section>
    <section className="panel panel-section">
      <header>
        <h2>{t('appearance.icon')}</h2>
        <Switch label={t('appearance.follow')} checked={icon == null}
          onChange={follow => change({ palette, icon: follow ? null : current })} />
      </header>
      <div className="icon-options" role="group" aria-label={t('appearance.icon')}>
        {palettes.map(key => <button key={key} aria-pressed={current === key}
          onClick={() => { if (key !== current) change({ palette, icon: key }) }}>
          <img src={iconUrl(key)} width="40" height="40" alt="" />{t('palette.' + key)}
          {key === current && <Check size={16} strokeWidth={2.5} />}
        </button>)}
      </div>
      <div className="shortcut-line">
        <div><strong>{t('appearance.shortcut')}</strong><small>{t('appearance.sync')}</small></div>
        <button className="button" disabled={!desktop || busy} title={desktop ? undefined : t('shell.desktopOnly')}
          onClick={() => run(async () => {
            await request('desktopShortcut')
            notify(t('appearance.created'))
          })}><Monitor size={16} />{t('appearance.create')}</button>
      </div>
    </section>
  </div>
}
