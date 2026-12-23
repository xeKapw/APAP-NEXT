import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { ChevronDown, CircleCheck, Monitor } from 'lucide-react'
import { receive, request, useActive, useSnapshot } from './bridge'
import type { SessionCheck } from './model'
import { t, windowsDetail } from './text'
import { Dialog, notify, report } from './ui'
import { useWorkspace } from './workspace'

function CheckStatus({ ok, experimental, systemOnly, blocked }: { ok: boolean; experimental?: boolean; systemOnly?: boolean; blocked?: boolean }) {
  if (blocked) return <span className="resource-requirement system-blocked">{t('session.unavailable')}</span>
  return ok && !experimental ? <span className="resource-pass"><CircleCheck size={14} />{t(systemOnly ? 'session.supported' : 'ready.pass')}</span> :
    <span className="resource-requirement">{t(ok ? 'session.experimental' : 'session.missing')}</span>
}

function CheckItems({ check, compact = false }: { check: SessionCheck; compact?: boolean }) {
  return <>
    {check.items.map(({ key, ok, detail, experimental, reason }) => <div key={key} className="resource-line" data-issue={!ok}>
      {!compact && <Monitor size={15} />}
      <span className="resource-name" title={detail || t('session.item.' + key)}>
        {compact && (key === 'system' || key === 'runtime') ? t('ready.' + key + 'Short') : t('session.item.' + key)}
        {detail && <small>{key === 'system' ? windowsDetail(detail) : detail}</small>}
        {!ok && reason && <small className="resource-reason">{t(reason, undefined, 'session.system.unknown')}</small>}
      </span>
      <CheckStatus ok={ok} experimental={experimental} blocked={!ok && key === 'system'} />
    </div>)}
    {check.error && <p className="warning">{t(check.error, undefined, 'session.failed')}</p>}
  </>
}

function useSessionCheck(enabled: boolean) {
  const [check, setCheck] = useState<SessionCheck | null>()
  useEffect(() => {
    if (!enabled) return
    let live = true
    setCheck(undefined)
    void request('sessionCheck').then(result => { if (live) setCheck(result) }, () => { if (live) setCheck(null) })
    return () => { live = false }
  }, [enabled])
  return { check, setCheck }
}

export function SessionResources() {
  const { home, resources } = useWorkspace()
  const check = resources.session
  const system = check?.items.find(item => item.key === 'system')
  const label = t(home?.sessionChild ? 'session.check' : 'session.optional')
  const failed = home?.sessionChild ? check?.items.some(item => !item.ok) || !!check?.error : !system?.ok
  return check ? <details className="resource-group" open={failed} data-issue={failed || system?.experimental}>
    <summary>
      <span className="resource-line"><Monitor size={15} />{label}<ChevronDown size={13} />
        <CheckStatus ok={!failed} experimental={system?.experimental} systemOnly={!home?.sessionChild} blocked={system?.ok === false} />
      </span>
      {system?.detail && <small>{windowsDetail(system.detail)}
        {failed && system.ok && system.experimental && <span className="warn-ink"> · {t('session.experimental')}</span>}
      </small>}
    </summary>
    <CheckItems check={check} compact />
  </details> : <div className="resource-line">
    <Monitor size={15} />{label}<small>{t(check === null ? 'ready.error' : 'ready.check')}</small>
  </div>
}

export function SessionSwitch() {
  const { home, resources, configure, starting, savingSettings, switchingMap } = useWorkspace()
  const [check, setCheck] = useState<SessionCheck>()
  const [busy, setBusy] = useState(false)
  const close = () => setCheck(undefined)
  const missingClient = check?.items.some(item => item.key === 'client' && !item.ok)
  async function start(command: 'sessionCheck' | 'sessionRepair') {
    setBusy(true)
    try {
      if (!home?.sessionChild) {
        const result = await request(command)
        resources.updateSession(result)
        if (!result.ready) { setCheck(result); return }
        close()
      }
      await request('sessionSwitch')
    } catch (error) { report(error) }
    finally { setBusy(false) }
  }
  return <>
    <button className="button primary session-switch" disabled={!home || busy || starting || savingSettings || switchingMap}
      onClick={() => void start('sessionCheck')}>
      {t(home?.sessionChild ? 'session.disconnect' : 'session.connect')}
    </button>
    {check && <Dialog title={t('session.check')} busy={busy} close={close} footer={<>
      <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button" disabled={busy} onClick={() => void start('sessionCheck')}>{t('ready.recheck')}</button>
      <button className="button primary" disabled={busy || !check.canRepair}
        onClick={() => void start('sessionRepair')}>{t('session.repair')}</button>
    </>}>
      <div><CheckItems check={check} /></div>
      {check.items.some(i => !i.ok && i.key === 'runtime') && <p>{t('session.runtimeHint')}</p>}
      {missingClient && <p>{t('session.clientHint')} <button className="link" disabled={busy}
        onClick={() => { close(); configure('device') }}>{t('settings.device')}</button></p>}
      {check.canRepair && <p>{t('session.repairHint')}</p>}
    </Dialog>}
  </>
}

export function SessionRestore() {
  const { home, resources, starting } = useWorkspace()
  const active = useActive()
  const { check, setCheck } = useSessionCheck(!!home && !home.sessionChild)
  const [confirm, setConfirm] = useState(false)
  const [busy, setBusy] = useState(false)
  const close = () => setConfirm(false)
  async function restore() {
    setBusy(true)
    try {
      const result = await request('sessionRestore')
      resources.updateSession(result)
      setCheck(result)
      if (result.error) report(new Error(result.error))
      else notify(t('session.restored'))
      close()
    } catch (error) { report(error) }
    finally { setBusy(false) }
  }
  return <section className="panel panel-section stack">
    <strong>{t('session.check')}</strong>
    <div className="h-stack">
      <button className="button" disabled={!check?.canRestore || active || starting || busy}
        onClick={() => setConfirm(true)}>{t('session.restore')}</button>
      <small>{t(home?.sessionChild ? 'session.restoreLocal' : check === null ? 'ready.error' : !check ? 'ready.check' :
        check.canRestore ? 'session.restoreHint' : 'session.noBackup')}</small>
    </div>
    {confirm && <Dialog title={t('session.restore')} busy={busy} close={close} footer={<>
      <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button primary" disabled={busy || active || starting} onClick={() => void restore()}>{t('session.restore')}</button>
    </>}><p>{t('session.restoreConfirm')}</p></Dialog>}
  </section>
}

function viewBounds(element: HTMLDivElement) {
  const { x, y, width, height } = element.getBoundingClientRect()
  const px = (value: number) => Math.round(value * window.devicePixelRatio)
  return { x: px(x), y: px(y), width: px(width), height: px(height) }
}

export function SessionWindow() {
  const { sessionLogin, starting } = useWorkspace()
  const snapshot = useSnapshot()
  const slot = useRef<HTMLDivElement>(null)
  const [scale, setScale] = useState(100)
  const bounds = useRef<ReturnType<typeof viewBounds> | undefined>(undefined)
  const [interactive, setInteractive] = useState(false)
  const [busy, setBusy] = useState(false)
  const login = useRef(sessionLogin && snapshot?.state === 'idle' && !snapshot.hatchVisit && !starting)

  useLayoutEffect(() => {
    function hide() {
      bounds.current = undefined
      void request('sessionView', { x: 0, y: 0, width: 0, height: 0, interactive: false }).catch(report)
    }
    window.addEventListener('pagehide', hide)
    if (login.current) {
      login.current = false
      void act('take')
    }
    return () => {
      window.removeEventListener('pagehide', hide)
      hide()
    }
  }, [])

  useLayoutEffect(() => {
    if (busy) return
    const element = slot.current!
    let frame = 0
    function update() {
      cancelAnimationFrame(frame)
      frame = requestAnimationFrame(() => {
        const next = viewBounds(element)
        const old = bounds.current
        if (old && old.x === next.x && old.y === next.y && old.width === next.width && old.height === next.height) return
        bounds.current = next
        const visible = next.width > 0 && next.height > 0
        if (!visible) setInteractive(false)
        void request('sessionView', { ...next, interactive: visible && interactive }).catch(error => {
          if (bounds.current !== next) return
          bounds.current = undefined
          setInteractive(false)
          report(error)
        })
      })
    }
    const observer = new ResizeObserver(update)
    observer.observe(element)
    observer.observe(element.parentElement!)
    window.addEventListener('resize', update)
    window.addEventListener('scroll', update, true)
    return () => {
      cancelAnimationFrame(frame)
      observer.disconnect()
      window.removeEventListener('resize', update)
      window.removeEventListener('scroll', update, true)
    }
  }, [interactive, busy])

  async function act(action: 'take' | 'release' | 'resume' | 'launch') {
    setBusy(true)
    try {
      if (action === 'launch') await request('sessionLaunch')
      else {
        const next = viewBounds(slot.current!)
        await request('sessionView', { ...next, interactive: action === 'take' })
        bounds.current = next
        setInteractive(action === 'take' && next.width > 0 && next.height > 0)
        if (action === 'resume' && slot.current) receive(await request('resume'))
      }
    } catch (error) {
      if (action !== 'launch') {
        bounds.current = undefined
        setInteractive(false)
      }
      report(error)
    } finally { setBusy(false) }
  }
  return <section className="session-window">
    <div className="session-actions">
      <span className="tag good">{t(interactive ? 'session.control' : 'session.readOnly')}</span>
      <button className="button primary" disabled={busy || starting || interactive || !!snapshot?.hatchVisit} onClick={() => void act('take')}>{t('session.preview')}</button>
      <button className="button" disabled={busy || !interactive} onClick={() => void act('release')}>{t('session.hide')}</button>
      <button className="button" disabled={busy || snapshot?.state !== 'paused'} onClick={() => void act('resume')}>{t('session.resume')}</button>
      <button className="button" disabled={busy || starting || !snapshot || snapshot.state === 'running' || snapshot.state === 'paused' || !!snapshot.hatchVisit} onClick={() => void act('launch')}>{t('session.launch')}</button>
    </div>
    <div className="session-stage"><div ref={slot} className="session-slot"
      style={{ width: `min(${scale}cqw, ${scale}cqh * 16 / 9)` }} /></div>
    <div className="session-scale"><label htmlFor="preview-scale">{t('session.scale')}</label>
      <input id="preview-scale" type="range" min={50} max={100} step={1} value={scale} disabled={busy}
        onChange={event => setScale(event.currentTarget.valueAsNumber)} />
      <output>{scale}%</output>
      <button type="button" className="button" disabled={busy || scale === 100}
        onClick={() => setScale(100)}>{t('session.fit')}</button>
    </div>
    <small>{t('session.active')}</small>
  </section>
}
