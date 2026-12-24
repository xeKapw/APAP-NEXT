import type { Route, Point } from '../model'
import { FarmShinyRecords, type FoundEvents } from '../FarmShinyRecords'
import { FIGHT_LEASH_M } from '../farmShinyRange'
import { t } from '../text'
import { Dialog } from '../ui'
import { useWorkspace } from '../workspace'
import './farmShinyPanel.css'

export function FarmDetails({ records, route, close, locate }: { locate: (point: Point) => void; records?: FoundEvents; route?: Route; close: () => void }) {
  const { farmShiny } = useWorkspace()
  const bases = route?.points.flatMap((p,i)=>p.station ? [{...p.station,i}] : []) ?? []
  return <Dialog title={t(records ? 'farmShiny.records' : 'farm.details')} close={close}
    footer={<button className="button" onClick={close}>{t('common.close')}</button>}>
    {records && <section className="shiny-records stack">
      <small>{t('farmShiny.recordsHint')}</small>
      <FarmShinyRecords records={records} limit={records.events.length} lineName={id => farmShiny.routes.find(row => row.id === id)?.name}/>
      <details><summary>{t('farmShiny.legend')}</summary>
        <small>{t('farmShiny.rangeHint', { leash: FIGHT_LEASH_M })}</small>
      </details>
    </section>}
      {route && <section className="base-list">
        <b>{t('farm.summary',{ n:route.points.length, count:bases.length })}</b>
        {route.boundary?.length ? <p>{t('editor.boundary')} · {t('editor.points', { n: route.boundary.length })}</p> : null}
        {bases.map(b=><p key={b.i}>
          <button className="link" onClick={() => { close(); locate(route.points[b.i]) }}>#{b.i+1}</button> · {t('farm.mode.'+(b.mode ?? 'auto'))} · {b.sweep?.length ? t('farm.circuit',{n:b.laps ?? 1}):''}
          {' '}{t('farm.baseInfo',{sec:b.seconds,soft:b.inner?.length?t('farm.poly'):b.soft})}
          {b.outer?.length || b.hard ? <> · {t('editor.outer')} {b.outer?.length ? t('farm.poly') : t('unit.m', { n:b.hard })}</> : null}
          {b.mode !== 'normal' && <small className="camp-stats">{t('farm.campInfo',{
            n:b.bossCampKills ?? 5, sec:b.bossRespawnS ?? 60, limit:b.bossDailyLimit === 0?t('farm.noLimit'):b.bossDailyLimit ?? 5
          })}</small>}
        </p>)}
        {!bases.length && <p>{t('farm.none')}</p>}
      </section>}
  </Dialog>
}
