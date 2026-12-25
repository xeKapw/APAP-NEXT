import {
  ArrowRight, ChevronRight, CircleCheck, Compass, FileClock, Layers, MapPinned, MoonStar,
  Play, Plus, Rocket, Route, Settings2, Sparkles, SquareArrowOutUpRight, Waypoints,
} from 'lucide-react'
import { useActive, useSnapshot } from './bridge'
import { mapName, t, time, pointLabel } from './text'
import { StateTag, Progress } from './Jobs'
import { useAction, validNumber, type Icon } from './ui'
import { useWorkspace } from './workspace'
import { displayPoint } from './kibo'
import { routesFor } from './routes'
import { DiscoveryIcon, markerType } from './map/DiscoveryIcon'
import Readiness from './Readiness'
import './dashboard.css'

function Metric({ glyph: Glyph, title, value, info, click, tone }: {
  glyph: Icon; title: string; value: string | number; info: string; click: () => void; tone: string
}) {
  return <button className={'metric ' + tone} onClick={click}>
    <span className="metric-top"><i><Glyph size={19}/></i>{title}<ChevronRight size={15}/></span>
    <b>{value}</b><small>{info}</small>
  </button>
}

export default function Dashboard() {
  const { disabledPlugins, home, selected, edit, go, start, starting, configure, setHistory, today, patrol, inspect, switchingMap, focusRoute } = useWorkspace()
  const { busy, run } = useAction()
  const snapshot = useSnapshot()
  const active = useActive()
  const currentMap = active && snapshot?.mapId || home?.atlas.id
  const { checked } = patrol
  const first = checked[0]
  const mapCount = new Set(checked.map(r => r.mapId)).size
  const local = routesFor(home?.routes, 'patrol').filter(r => r.source === 'local')
  const eggs = today.marks.filter(m => m.kind === 'discovery.egg').length
  const specials = today.marks.filter(m => m.kind === 'discovery.special').length
  const suspects = today.marks.filter(m => markerType(m) === 'suspect').length
  const finished = [...today.results.values()].filter(s => s === 'success').length
  const pending = checked.filter(row => today.results.get(row.id) !== 'success')
  const ready = !!home && !busy && !starting && !switchingMap
  const canStart = !disabledPlugins.includes('patrol') && !!first && checked.length <= 256 && validNumber(patrol.rounds, { min: 1, max: 999, step: 1 })
  return <div className="dashboard page-scroll">
    <div className="dashboard-inner">
      <div className="overview-top">
        <section className="overview-hero">
          <div className="overview-info">
            <div className="h-stack"><StateTag snapshot={snapshot} />
              <span className="h-stack"><MapPinned size={15} />{mapName(currentMap)}</span>
            </div>
            {active && snapshot ? <>
              {!snapshot.status.startsWith('nav.returnManual') &&
                <h2>{t(snapshot.status === 'task.' + snapshot.state && snapshot.plugin ? 'task.' + snapshot.plugin : snapshot.status)}</h2>}
            </> : <>
              <h2>{first ? t('home.selection', { n: checked.length }) : t('home.choose')}</h2>
              {first ? <>
                <p className="line" title={first.name}>{t('home.first')} <strong>{mapName(first.mapId)} · {first.name}</strong></p>
                <p>{t('home.batch', { maps: mapCount, rounds: patrol.rounds || 0, pending: pending.length })}
                  {patrol.resume && ' · ' + t('task.resume')}</p>
                {checked.some(route => route.manualStart) && <p className="warn-ink">{t('home.manual')}</p>}
              </> : <p>{t('home.selectHelp')}</p>}
            </>}
          </div>
          <div className="overview-actions">
            <button className="button primary" disabled={!ready}
              onClick={() => active || !canStart ? go('map') : run(() => start(patrol.jobs()))}>
              {active || !canStart ? <Compass size={17}/> : <Play fill="currentColor" size={15}/>}
              {t(disabledPlugins.includes('patrol') ? 'nav.plugins' : active ? 'home.monitor' : canStart ? 'home.start' : 'home.choose')}
            </button>
            <button className="button" onClick={() => edit(selected)}>
              {selected ? <Waypoints size={16} /> : <Plus size={16} />}{t(selected ? 'editor.open' : 'editor.create')}
            </button>
            <button className="link" onClick={() => configure('device')}><Settings2 size={15}/>{t('home.configure')}</button>
          </div>
          {active && snapshot && <Progress data={snapshot} view="home" />}
        </section>
        <Readiness />
      </div>

      <div className="overview-stats">
        <Metric glyph={Sparkles} title={t('home.findings')} value={today.ready ? today.marks.length - suspects : '—'}
          info={t('home.kinds', { specials, eggs, suspects })} tone="garden" click={() => setHistory('discoveries')}/>
        <Metric glyph={Route} title={t('home.local')} value={local.length}
          info={t('home.localMap', { name: mapName(currentMap), n: local.filter(r => r.mapId === currentMap).length })}
          tone="lagoon" click={() => go('editor')}/>
        <Metric glyph={FileClock} title={t('home.records')} value={today.ready ? today.results.size : '—'}
          info={t('home.done', { n: finished })} tone="lilac" click={() => setHistory('history')}/>
        <Metric glyph={Layers} title={t('home.version')} value={home ? 'v' + home.version : '—'}
          info={t('home.build')} tone="amber" click={() => go('diagnostics')}/>
      </div>
      <div className="overview-bottom">
        <section className="overview-box">
          <div className="caption"><h2>{t('home.routes')}</h2>
            <button className="link" onClick={() => go('map')}>{t('home.manage')}<ArrowRight size={14}/></button>
          </div>
          {checked.length ? checked.slice(0, 4).map((row, i) => <button className="overview-row" key={row.id}
            disabled={!ready} onClick={() => active ? go('map') : run(() => focusRoute(row))}>
            <i>{String(i + 1).padStart(2, '0')}</i>
            <span className="line fill">{row.name}</span><small>{mapName(row.mapId)}</small>
            {today.results.get(row.id) === 'success' ? <CircleCheck size={15} /> : <ChevronRight size={14} />}
          </button>) : <button className="overview-empty" onClick={() => go('map')}>
            <Rocket size={23} />{t('home.emptyQueue')}</button>}
          <button className="overview-row feature" onClick={() => go('workflow')}>
            <Layers size={16}/><span className="fill">{t('nav.workflow')}</span><SquareArrowOutUpRight size={14}/>
          </button>
        </section>
        <section className="overview-box">
          <div className="caption"><h2>{t('home.recent')}</h2>
            <button className="link" onClick={() => setHistory('discoveries')}>{t('home.all')}<ArrowRight size={14}/></button>
          </div>
          {today.marks.length ? today.marks.slice(0, 5).map(d => {
            return <button key={d.id} className="overview-row" onClick={() => inspect({ discovery: d })}>
              <DiscoveryIcon kind={markerType(d)}/><span className="line fill">{t(d.kind)} · {mapName(d.mapId)}</span>
              <small title={pointLabel(displayPoint(d))}>{time(d.time)}</small><ChevronRight size={14}/>
            </button>
          }) : <div className="overview-empty"><MoonStar size={22}/>{t('home.noMarks')}</div>}
        </section>
      </div>
    </div>
  </div>
}
