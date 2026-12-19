type Fix = { x: number; y: number; timestamp: number; mode: 'foot' | 'mount' | 'air' }
export type FollowView = { anchor: Fix; span: number; speed: number; candidate?: Fix }

// 画布短边覆盖的米数。步行保留附近路口，骑乘时给前方留出更长的观察距离。
const baseline = { foot: 220, mount: 370, air: 460 }

export function followView(previous: FollowView | undefined, fix: Fix): FollowView {
  const base = baseline[fix.mode]
  if (!previous) return { anchor: fix, span: base, speed: 0 }
  const { anchor, candidate } = previous
  if (anchor.mode !== fix.mode) {
    // 切人和遮挡可能短暂丢失坐骑图标，持续一小段时间再切换尺度。
    if (candidate?.mode !== fix.mode) return { ...previous, candidate: fix }
    if (fix.timestamp - candidate.timestamp < 600) return previous
    return { anchor: fix, span: base, speed: 0 }
  }
  const elapsed = (fix.timestamp - anchor.timestamp) / 1000
  if (elapsed >= 0 && elapsed < .85) return candidate ? { ...previous, candidate: undefined } : previous
  const measured = Math.hypot(fix.x - anchor.x, fix.y - anchor.y) / elapsed
  // 传送或重定位时只平移，不用跨断点位移估算速度。
  if (elapsed <= 0 || elapsed > 3 || measured > 60)
    return { anchor: fix, span: previous.span, speed: 0 }
  const speed = previous.speed * .5 + measured * .5
  const target = Math.min(fix.mode === 'foot' ? 300 : 760, Math.max(base, speed * 26))
  const span = Math.abs(target - previous.span) > previous.span * .18 ? Math.round(target / 20) * 20 : previous.span
  return { anchor: fix, span, speed }
}
