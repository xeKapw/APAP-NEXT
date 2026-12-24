import type { PatrolDuration } from '../model'

// Beijing 04:00 is 20:00 UTC on the preceding calendar day.
export function scanStart(now = Date.now()) {
  const shift = 4 * 3600000
  return Math.floor((now + shift) / 86400000) * 86400000 - shift
}

export function patrolTotal(lines: { id: string }[], rounds: number, estimates: Record<string, PatrolDuration>) {
  if (!Number.isInteger(rounds) || rounds < 1 || rounds > 999 || lines.length > 256) return
  let durationMs = 0, rough = 0
  for (const line of lines) {
    const estimate = estimates[line.id]
    if (!estimate || !Number.isFinite(estimate.durationMs) || estimate.durationMs <= 0) return
    durationMs += estimate.durationMs * rounds
    if (!estimate.samples) rough++
  }
  return { durationMs, rough }
}
