import { useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { CircleHelp } from 'lucide-react'

export function EditorHelp({ label, children, toolbar = false }: {
  label: string; children: ReactNode; toolbar?: boolean
}) {
  const id = useId()
  const anchor = useRef<HTMLButtonElement>(null)
  const panel = useRef<HTMLDivElement>(null)
  const [open, setOpen] = useState(false)
  useLayoutEffect(() => {
    if (!open) return
    function position() {
      const el = panel.current
      if (!el || !anchor.current) return
      const box = anchor.current.getBoundingClientRect()
      const x = toolbar ? box.right - el.offsetWidth : box.left - el.offsetWidth - 10
      const y = toolbar ? box.top - el.offsetHeight - 12 : box.top - el.offsetHeight / 2
      el.style.left = Math.max(8, Math.min(x, innerWidth - el.offsetWidth - 8)) + 'px'
      el.style.top = Math.max(8, Math.min(y, innerHeight - el.offsetHeight - 8)) + 'px'
    }
    function escape(e: KeyboardEvent) { if (e.key === 'Escape') setOpen(false) }
    position()
    window.addEventListener('scroll', position, true)
    window.addEventListener('resize', position)
    window.addEventListener('keydown', escape)
    return () => {
      window.removeEventListener('scroll', position, true)
      window.removeEventListener('resize', position)
      window.removeEventListener('keydown', escape)
    }
  }, [open, toolbar, children])
  return <>
    <button type="button" ref={anchor} className={toolbar ? 'icon-button editor-help' : 'editor-help'}
      aria-label={label} aria-describedby={open ? id : undefined}
      onMouseEnter={() => setOpen(true)} onMouseLeave={() => setOpen(false)}
      onFocus={() => setOpen(true)} onBlur={() => setOpen(false)} onClick={() => setOpen(true)}>
      <CircleHelp size={toolbar ? 17 : 15}/>
    </button>
    {open && createPortal(<div ref={panel} role="tooltip" id={id} className={'editor-tip' + (toolbar ? ' tool-guide' : '')}>
      <strong>{label}</strong>
      {children}
    </div>, document.body)}
  </>
}
