import { useState } from 'react'
import { BattleFields } from '../BattleOptions'
import type { FarmOverrides, Route } from '../model'
import { t } from '../text'
import { Dialog, Field, Numeric, Switch, validNumber } from '../ui'
import { farmPreferences, farmLoopLimits, readFarmSettings, row, valid, type FarmLoop, type Row } from '../workflowPlan'
import { useWorkspace } from '../workspace'
import { Settings } from '../WorkflowRows'

export const groundKey = 'apap.options.farm'
type Ground = Row & { overrideRounds?: boolean }
export function readGround(): Ground {
  try {
    const saved = JSON.parse(localStorage.getItem(groundKey) || 'null')
    if (saved?.kind === 'farm' && valid({ plans: [{ id: 'draft', name: 'farm', rows: [saved] }], selected: 'draft' }))
      return saved as Row
  } catch { /* Use the default settings. */ }
  return row('farm')
}

type Flags = 'scan' | 'shinyAxis' | 'patrolLanding' | 'pauseOnFind' | 'requireWorld'
type Preset = NonNullable<Route['farmOptions']>
type Props = { axis: boolean; ground: Ground; close: () => void; saveGround: (r: Ground) => void; locked: boolean }

export function FarmSettings({ axis, ground, close, saveGround, locked }: Props) {
  const { farmShiny, page } = useWorkspace()
  const [draft, set] = useState<FarmLoop>(farmShiny.loop)
  const [local, change] = useState(ground)
  const [revision, reset] = useState(0)
  const batch = page === 'farm_shiny'
  const settings = draft.settings ?? {}
  const rotation = settings.rotation ?? {}
  const option = (key: string, value: unknown) => patch({ rotation: { ...rotation, [key]: value } })
  const patch = (edit: FarmOverrides) => set(prev => ({ ...prev, settings: { ...prev.settings, ...edit } }))
  const preset: Preset = { smart: settings.smart ?? true, delay: settings.delay ?? 140, axis: settings.axis,
    rotation: settings.rotation, deathRetryCount: 0, rounds: 1 }
  function flag(key: Flags, label: string, hint?: string) {
    return <Switch label={t(label)} help={hint ? t(hint) : undefined} checked={!!settings[key]}
      onChange={value => patch({ [key]: value })}/>
  }
  function slot(key: string, label: string, zero: string) {
    return <Field label={t(label)}><select value={Number(rotation[key] ?? 0)}
      onChange={e => option(key, Number(e.target.value))}>
      <option value={0}>{t(zero)}</option>
      {[1,2,3].map(n => <option key={n} value={n}>{t('farm.slotNumber', { n })}</option>)}
    </select></Field>
  }
  function restore() {
    set(farmPreferences(draft, axis ? 'axis' : 'general'))
    const initial = row('farm')
    change(axis ? { ...local, smart: true, axis: undefined, delay: undefined, cooldown: undefined } :
      { ...initial, smart: local.smart, axis: local.axis, delay: local.delay, cooldown: local.cooldown })
    reset(n => n + 1)
  }
  const invalidZone = !batch && !axis && !!local.hard && (local.soft ?? 0) >= local.hard
  const invalid = invalidZone || !validNumber(draft.rounds, { ...farmLoopLimits.rounds, step: 1 }) ||
    draft.multi && !validNumber(draft.cooldownMin, farmLoopLimits.cooldownMin) ||
    settings.scan && !validNumber(settings.refreshSeconds ?? 15, { min: 0, max: 180 }) ||
    !validNumber(settings.minimapScore ?? 0, { min: 0, max: 1 }) ||
    !validNumber(settings.delay ?? 140, { min: 40, max: 5000, step: 1 })
  function apply() {
    farmShiny.setLoop({ ...draft, settings: readFarmSettings(settings) })
    if (!batch) saveGround(local)
    close()
  }
  return <Dialog title={t(axis ? 'farm.sharedAxis' : 'farm.general')} close={close} footer={<>
    <button className="link" disabled={locked} onClick={restore}>{t('farm.sharedReset')}</button>
    <span className="fill" />
    <button className="button" onClick={close}>{t('common.cancel')}</button>
    <button className="button primary" disabled={locked || invalid} onClick={apply}>{t('common.apply')}</button>
  </>}>
    <fieldset className="farm-settings" key={revision} disabled={locked}>
      {axis ? <>
        {batch && <div className="axis-scope">{flag('shinyAxis', 'farm.shinyAxis', 'farm.shinyAxisHint')}</div>}
        <div className="route-battle normal-battle">
          <BattleFields preset={preset} options={rotation} patch={patch} option={option}>
            <h3>{t('farm.pullOptions')}</h3>
            {slot('ranged_pull_char', 'farm.pullSlot', 'farmShiny.noPull')}
            {slot('ranged_pull_next_char', 'farm.pullNext', 'farmShiny.keep')}
            <small>{t('farm.pullHint')}</small>
            <h3>{t('farm.assist')}</h3>
            {['low_hp_switch','auto_ult_switch','auto_f_break','dodge_ring'].map(key =>
              <Switch key={key} label={t('farm.' + key)} checked={!!rotation[key]} onChange={value => option(key, value)}/>)}
          </BattleFields>
        </div>
      </> : <>
        {batch ? <>
          <h3>{t('farm.batchOnly')}</h3>
          <Field label={t('farmShiny.rounds')} help={t('farmShiny.roundsHint')}>
            <Numeric value={draft.rounds} {...farmLoopLimits.rounds} step={1} onChange={rounds => set({ ...draft, rounds })}/>
          </Field>
          <Switch label={t('farmShiny.multi')} help={t('farmShiny.multiHint')} checked={draft.multi}
            onChange={multi => set({ ...draft, multi })}/>
          {draft.multi && <Field label={t('farmShiny.cooldown')} help={t('farmShiny.cooldownHint')}>
            <Numeric value={draft.cooldownMin} {...farmLoopLimits.cooldownMin} onChange={cooldownMin => set({ ...draft, cooldownMin })}/>
          </Field>}
        </> : <>
          <h3>{t('farm.groundOnly')}</h3>
          <div className="plugin-options"><Settings r={local} patch={edit => change({ ...local, ...edit,
            ...(edit.rounds != null && { overrideRounds: true }) })} direct /></div>
          <Switch label={t('farm.overrideRounds')} checked={!!local.overrideRounds}
            onChange={overrideRounds => change({ ...local, overrideRounds })}/>
          {invalidZone && <small className="danger">{t('farm.zoneError')}</small>}
        </>}
        <h3>{t('farm.walkAndRecover')}</h3>
        <Field label={t('farm.deathRetryCount')}>
          <select value={settings.deathRetryCount ?? 0} onChange={e => patch({ deathRetryCount: Number(e.target.value) })}>
            {[0, 1, 2].map(n => <option key={n} value={n}>{t('farm.deathOption.' + n)}</option>)}
          </select>
        </Field>
        {flag('scan', 'farm.scan_switch_enabled')}
        {settings.scan && <Field label={t('farm.refresh_interval_s')} help={t('farm.scanHint')}>
          <Numeric min={0} max={180} step={.1} value={settings.refreshSeconds ?? 15} onChange={refreshSeconds => patch({ refreshSeconds })}/>
        </Field>}
        {batch && <>
          {flag('patrolLanding', 'farm.patrolLanding', 'farm.patrolLandingHint')}
          <h3>{t('farm.encounter')}</h3>
          {flag('pauseOnFind', 'farm.pauseOnFind', 'farm.pauseOnFindHint')}
          {flag('requireWorld', 'farm.requireWorld', 'farm.requireWorldHint')}
          <Field label={t('farm.minimapScore')} help={t('farm.minimapScoreHint')}>
            <Numeric value={settings.minimapScore ?? 0} min={0} max={1} step={.01} onChange={minimapScore => patch({ minimapScore })}/>
          </Field>
        </>}
      </>}
    </fieldset>
  </Dialog>
}
