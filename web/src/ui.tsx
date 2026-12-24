import {
  Component, useEffect, useId, useRef, useState, useSyncExternalStore,
  type ButtonHTMLAttributes, type ReactNode,
} from 'react'
import { AlertCircle, CheckCircle2, LoaderCircle, X, type LucideIcon } from 'lucide-react'
import { message, t } from './text'

export type Icon = LucideIcon
type ActionProps = ButtonHTMLAttributes<HTMLButtonElement> & { icon: Icon; label: string; active?: boolean }
export function IconButton({ icon: Glyph, label, active, className = '', ...props }: ActionProps) {
  return <button type="button" className={'icon-button ' + className}
    aria-label={label} title={label} aria-pressed={active} {...props}><Glyph size={17} /></button>
}
export function Segments<T extends string>({ items, value, onChange, label }: {
  items: readonly { key: T; title: string; icon?: Icon; disabled?: boolean }[]
  value: T
  onChange: (choice: T) => void
  label: string
}) {
  return <div className="segments" role="group" aria-label={label}>
    {items.map(({ key, title, icon: Glyph, disabled }) =>
      <button type="button" key={key} disabled={disabled} aria-pressed={value === key} onClick={() => onChange(key)}>
        {Glyph && <Glyph size={16} />}{title}
      </button>)}
  </div>
}
export function Field({ label, help, children, className = '' }: {
  label: string; help?: string; children: ReactNode; className?: string
}) {
  return <label className={'field ' + className}><span>{label}</span>
    {children}{help && <small>{help}</small>}
  </label>
}
export function Switch({ label, help, checked, onChange, disabled }: {
  label: string; help?: string; checked: boolean; onChange: (value: boolean) => void; disabled?: boolean
}) {
  return <label className="switch-field">
    <span>{label}{help && <small>{help}</small>}</span>
    <input type="checkbox" role="switch" checked={checked} disabled={disabled}
      onChange={e => onChange(e.target.checked)} />
  </label>
}
type Limits = { min?: number; max?: number; step?: number }
export function validNumber(value: number, { min, max, step }: Limits) {
  return Number.isFinite(value) && (min == null || value >= min) && (max == null || value <= max)
    && (step !== 1 || Number.isInteger(value))
}
type NumberProps = Limits & { value: number; onChange: (n: number) => void }
export function Numeric({ value, onChange, ...limits }: NumberProps) {
  const input = useRef<HTMLInputElement>(null)
  const id = useId()
  const valid = validNumber(value, limits)
  const display = Number.isFinite(value) ? String(Number(value.toFixed(6))) : ''
  useEffect(() => {
    if (input.current && !Object.is(input.current.valueAsNumber, value)) input.current.value = display
  }, [value, display])
  const { min, max, step } = limits
  return <>
    <input ref={input} type="number" step="any" required defaultValue={display} {...limits}
      aria-invalid={!valid} aria-describedby={valid ? undefined : id}
      onChange={e => onChange(e.currentTarget.valueAsNumber)} />
    {!valid && <small id={id} role="alert" className="field-error">
      {min != null && max != null
        ? t(step === 1 ? 'common.integerRange' : 'common.numberRange', { min, max }) : t('common.numeric')}
    </small>}
  </>
}
export function Caption({ children, side }: { children: ReactNode; side?: ReactNode }) {
  return <div className="caption"><h2>{children}</h2>{side}</div>
}
export function Fact({ label, children }: { label: string; children: ReactNode }) {
  return <div className="fact"><span>{label}</span><strong>{children ?? t('common.empty')}</strong></div>
}
export function Blank({ icon: Glyph, title, text, action }: {
  icon: Icon; title: string; text?: string; action?: ReactNode
}) {
  return <div className="blank">
    <div className="blank-mark"><Glyph size={25} /></div>
    <h3>{title}</h3>{text && <p>{text}</p>}{action}
  </div>
}

type Notice = { text: string; error: boolean }
const notices = new Set<() => void>()
let current: Notice | undefined
function showNotice(next?: Notice) {
  current = next
  for (const listener of notices) listener()
}
function subscribe(listener: () => void) {
  notices.add(listener)
  return () => { notices.delete(listener) }
}
export function notify(text: string) { showNotice({ text, error: false }) }
export function report(error: unknown) { showNotice({ text: message(error), error: true }) }
export function Notices() {
  const notice = useSyncExternalStore(subscribe, () => current)
  useEffect(() => {
    if (!notice) return
    const timer = setTimeout(() => showNotice(), notice.error ? 7000 : 4300)
    return () => clearTimeout(timer)
  }, [notice])
  if (!notice) return null
  return <div className={'notice' + (notice.error ? ' error' : '')} role={notice.error ? 'alert' : 'status'}>
    {notice.error ? <AlertCircle size={17} /> : <CheckCircle2 size={17} />}
    <span>{notice.text}</span>
    <IconButton icon={X} label={t('common.close')} onClick={() => showNotice()} />
  </div>
}

export function useAction() {
  const [busy, setBusy] = useState(false)
  async function run(action: () => Promise<unknown>) {
    if (busy) return
    setBusy(true)
    try { await action() }
    catch (err) { report(err) }
    finally { setBusy(false) }
  }
  return { busy, run }
}
export function Loading() {
  return <div className="loading" role="status"><LoaderCircle className="spin" size={18} />{t('common.loading')}</div>
}
export function Dialog({ title, close, children, footer, busy = false, focusBody = false, className = '' }: {
  title: string; close: () => void; children: ReactNode; footer: ReactNode; busy?: boolean; focusBody?: boolean; className?: string
}) {
  const id = useId()
  const dialog = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const before = document.activeElement
    const focusable = dialog.current?.querySelector<HTMLElement>(focusBody ? '.dialog-body' : 'input:not(:disabled), textarea, select')
    ;(focusable ?? dialog.current)?.focus()
    return () => { if (before instanceof HTMLElement && before.isConnected) before.focus() }
  }, [])
  return <div className="shade" onMouseDown={e => {
    if (e.currentTarget === e.target && !busy) close()
  }}>
    <div role="dialog" aria-modal={focusBody || undefined} aria-labelledby={id} className={className ? 'dialog ' + className : 'dialog'} tabIndex={-1} ref={dialog}
      onKeyDown={e => {
        if (e.key === 'Escape' && !busy) close()
        if (!focusBody || e.key !== 'Tab') return
        const controls = Array.from(e.currentTarget.querySelectorAll<HTMLElement>('button,input,select,textarea,a[href],[tabindex]'))
          .filter(el => el.tabIndex >= 0 && !el.matches(':disabled') && el.getClientRects().length)
        const current = controls.indexOf(document.activeElement as HTMLElement)
        if (current < 0 || current === (e.shiftKey ? 0 : controls.length - 1)) {
          e.preventDefault()
          ;(controls.at(e.shiftKey ? -1 : 0) ?? e.currentTarget).focus()
        }
      }}>
      <header><h2 id={id}>{title}</h2><IconButton icon={X} label={t('common.close')} disabled={busy} onClick={close} /></header>
      <div className="dialog-body" tabIndex={focusBody ? -1 : undefined}>{children}</div>
      <footer>{footer}</footer>
    </div>
  </div>
}

export class ViewBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  override state = { failed: false }
  static getDerivedStateFromError() { return { failed: true } }
  override render() {
    if (!this.state.failed) return this.props.children
    return <Blank icon={AlertCircle} title={t('shell.viewFailed')} text={t('shell.viewFailedHelp')}
      action={<button className="button" onClick={() => location.reload()}>{t('shell.reload')}</button>} />
  }
}
