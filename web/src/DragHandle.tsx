import { useEffect, useRef, type KeyboardEvent, type PointerEvent } from 'react'
import { GripVertical } from 'lucide-react'
import { t } from './text'
import './drag.css'

type Props = {
  index: number
  count: number
  label: string
  disabled?: boolean
  onExit?: (position: number, nest: number) => void
  onNest?: (to: number) => void
  onMove: (from: number, to: number) => void
}

function scrollBox(list: HTMLElement) {
  for (let el: HTMLElement | null = list; el; el = el.parentElement) {
    if (el.scrollHeight > el.clientHeight && /auto|scroll/.test(getComputedStyle(el).overflowY)) return el
  }
}

const gripSelector = '[data-sort-grip]'
const listSelector = '[data-sort-list]'

// 同一列表内的 data-sort-row 按可见顺序编号。拖动只预览插入位置，松手时提交一次。
export function DragHandle({ index, count, label, disabled, onMove, onNest, onExit }: Props) {
  const cancel = useRef<() => void>(undefined)
  const latest = useRef(onMove)
  latest.current = onMove
  const locked = disabled || (count < 2 && !onExit)
  useEffect(() => () => cancel.current?.(), [index, count, label, locked])

  function commit(list: HTMLElement, to: number) {
    if (to === index || to < 0 || to >= count || !list.isConnected) return
    latest.current(index, to)
    requestAnimationFrame(() => {
      const row = list.querySelector<HTMLElement>('[data-sort-row="' + to + '"]')
      row?.querySelector<HTMLElement>(gripSelector)?.focus({ preventScroll: true })
      row?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
    })
  }
  function keyboard(event: KeyboardEvent<HTMLButtonElement>) {
    const list = event.currentTarget.closest<HTMLElement>(listSelector)
    if (!list || locked || cancel.current) return
    const moves: Record<string, number> = { ArrowUp: index - 1, ArrowDown: index + 1, Home: 0, End: count - 1 }
    if (!Object.hasOwn(moves, event.key)) return
    event.preventDefault()
    event.stopPropagation()
    commit(list, moves[event.key])
  }

  function begin(event: PointerEvent<HTMLButtonElement>) {
    if (locked || event.button !== 0 || !event.isPrimary || cancel.current) return
    const button = event.currentTarget
    const list = button.closest<HTMLElement>(listSelector)
    if (!list) return
    const rows = [...list.querySelectorAll<HTMLElement>('[data-sort-row]')]
      .filter(row => row.closest(listSelector) === list)
    if (rows.length !== count || rows.some((row, i) => Number(row.dataset.sortRow) !== i)) return
    event.preventDefault()
    event.stopPropagation()
    const { pointerId, clientY: start, clientX: startX } = event
    const body = onExit ? list.closest<HTMLElement>('[data-sort-inside]') : null
    const outer = body?.closest<HTMLElement>(listSelector)
    const parents = outer ? [...outer.querySelectorAll<HTMLElement>(':scope > [data-sort-row]')] : []
    let outside = -1, other = -1
    let marker: HTMLElement | undefined
    const scroller = scrollBox(list)
    const hint = document.createElement('span')
    hint.className = 'sort-hint'
    hint.setAttribute('aria-hidden', 'true')
    let y = start, x = startX, to = index, frame = 0, nest = -1
    button.focus({ preventScroll: true })
    // 真实指针捕获后可在边缘滚动，主窗口失焦或按 Esc 时取消。
    if (event.isTrusted) button.setPointerCapture(pointerId)

    function loopAt(candidates: HTMLElement[]) {
      return candidates.findIndex(row => {
        const box = row.querySelector<HTMLElement>(':scope > [data-sort-inside]')?.getBoundingClientRect()
        return box && x >= box.left && x <= box.right && y >= box.top && y <= box.bottom
      })
    }
    function preview() {
      if (marker) {
        delete marker.dataset.sortDrop
        delete marker.dataset.sortNest
        marker = undefined
      }
      const bounds = body?.getBoundingClientRect()
      if (bounds && parents.length && (x < bounds.left || x > bounds.right || y < bounds.top || y > bounds.bottom)) {
        delete rows[to].dataset.sortDrop
        to = index
        outside = parents.filter(row => {
          const box = row.getBoundingClientRect()
          return y >= box.top + box.height / 2
        }).length
        other = loopAt(parents)
        if (other >= 0) {
          marker = parents[other]
          marker.dataset.sortNest = 'true'
        } else {
          marker = parents[outside] ?? parents[parents.length - 1]
          marker.dataset.sortDrop = parents[outside] ? 'before' : 'after'
        }
        hint.textContent = t(other >= 0 ? 'wf.in' : 'wf.out') + ' · ' + label
        hint.style.top = Math.max(4, y - 38) + 'px'
        return
      }
      outside = -1
      let target = 0
      for (const row of rows) {
        if (row === rows[index]) continue
        const box = row.getBoundingClientRect()
        if (y >= box.top + box.height / 2) target++
      }
      const inside = onNest ? loopAt(rows) : -1
      if (nest !== inside) {
        if (nest >= 0) delete rows[nest].dataset.sortNest
        nest = inside
        if (nest >= 0) rows[nest].dataset.sortNest = 'true'
      }
      if (nest >= 0) target = index
      if (to !== target) {
        delete rows[to].dataset.sortDrop
        to = target
        if (to !== index) rows[to].dataset.sortDrop = to < index ? 'before' : 'after'
      }
      hint.textContent = (nest >= 0 ? t('wf.in') : t('sort.position', { n: to + 1, total: count })) + ' · ' + label
      hint.style.top = Math.min(window.innerHeight - 38, Math.max(4, y - 38)) + 'px'
    }
    function scroll() {
      if (!scroller) return
      const rect = scroller.getBoundingClientRect()
      const edge = Math.min(48, rect.height * .24)
      const delta = Math.min(y - rect.top - edge, 0) + Math.max(y - rect.bottom + edge, 0)
      if (delta) {
        const before = scroller.scrollTop
        scroller.scrollTop += Math.sign(delta) * Math.min(16, Math.ceil(Math.abs(delta) / 3))
        if (scroller.scrollTop !== before) preview()
      }
      frame = requestAnimationFrame(scroll)
    }
    function move(e: globalThis.PointerEvent) {
      if (pointerId !== e.pointerId) return
      x = e.clientX
      y = e.clientY
      if (!hint.isConnected) {
        if (Math.abs(y - start) < 4 && (!onExit || Math.abs(x - startX) < 4)) return
        rows[index].dataset.sortSource = 'true'
        const box = rows[index].getBoundingClientRect()
        hint.style.left = Math.max(4, box.left) + 'px'
        hint.style.maxWidth = Math.min(box.width, window.innerWidth - box.left - 4) + 'px'
        document.body.append(hint)
        if (scroller) frame = requestAnimationFrame(scroll)
      }
      preview()
    }
    function release(e: globalThis.PointerEvent) {
      if (e.pointerId !== pointerId) return
      const moved = hint.isConnected
      if (moved) move(e)
      reset()
      if (moved && list && rows.every((row, i) => row.isConnected && Number(row.dataset.sortRow) === i)) {
        if (outside >= 0 && onExit) onExit(outside, other)
        else if (nest >= 0 && onNest) onNest(nest)
        else commit(list, to)
      }
    }
    function escape(e: globalThis.KeyboardEvent) {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); reset() }
    }
    function reset() {
      cancel.current = undefined
      cancelAnimationFrame(frame)
      hint.remove()
      if (marker) {
        delete marker.dataset.sortDrop
        delete marker.dataset.sortNest
      }
      if (nest >= 0) delete rows[nest].dataset.sortNest
      delete rows[index].dataset.sortSource
      delete rows[to].dataset.sortDrop
      window.removeEventListener('pointermove', move, true)
      window.removeEventListener('pointerup', release, true)
      window.removeEventListener('pointercancel', reset, true)
      window.removeEventListener('blur', reset)
      window.removeEventListener('keydown', escape, true)
      button.removeEventListener('lostpointercapture', reset)
      if (button.hasPointerCapture(pointerId)) button.releasePointerCapture(pointerId)
    }
    cancel.current = reset
    window.addEventListener('pointermove', move, true)
    window.addEventListener('pointerup', release, true)
    window.addEventListener('pointercancel', reset, true)
    window.addEventListener('blur', reset)
    window.addEventListener('keydown', escape, true)
    button.addEventListener('lostpointercapture', reset)
  }
  return <button type="button" className="drag-handle" data-sort-grip disabled={locked}
    aria-label={t('sort.grip', { name: label })} title={t('sort.hint')} aria-description={t('sort.hint')}
    onPointerDown={begin} onKeyDown={keyboard} onClick={e => e.stopPropagation()}>
    <GripVertical size={16} aria-hidden />
  </button>
}
