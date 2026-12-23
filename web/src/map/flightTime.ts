export const takeoff = 5.7

type Mode = 'stop' | 'smooth'

function motion(mode: Mode, up: boolean) {
  if (mode === 'smooth') return up ? { rate: 6.21, dead: .28 } : { rate: 6.06, dead: .19 }
  return up ? { rate: 8.74, dead: .34 } : { rate: 8.72, dead: .36 }
}

// A route always stores signed 900-speed durations. Never rewrite it when telemetry changes.
export function flightTime(seconds: number, from: Mode, to: Mode, speed: number, inverse = false) {
  if (!Number.isFinite(seconds) || seconds === 0) return seconds
  const a = motion(from, seconds > 0), b = motion(to, seconds > 0)
  const scale = Math.max(.55, Math.min(1.85, speed / 900))
  const height = (Math.abs(seconds) - a.dead) * a.rate * (inverse ? scale : 1)
  if (height <= 0) return seconds
  return Math.sign(seconds) * (height / b.rate / (inverse ? 1 : scale) + b.dead)
}

// Fixed-mount calibration applies to distance commands only. Timed inputs retain the reference curve.
export function distanceTime(delta: number, mode: Mode, speed: number, measured?: number | null) {
  return measured ? delta / measured : flightTime(duration(delta, mode), mode, mode, speed)
}

export function meters(seconds: number, mode: Mode) {
  const { rate, dead } = motion(mode, seconds >= 0)
  return Math.sign(seconds) * Math.max(0, Math.abs(seconds) - dead) * rate
}

export function duration(delta: number, mode: Mode) {
  const { rate, dead } = motion(mode, delta >= 0)
  return Math.sign(delta) * (Math.abs(delta) / rate + dead)
}

// Mixed actions store positive magnitudes. Choose the signed curve before removing the sign.
export function mixedDuration(kind: string, amount: number, mode: Mode) {
  const sign = kind === 'descend' ? -1 : 1
  return Number((sign * duration(sign * amount, mode)).toFixed(8))
}

// Approximate horizontal component during diagonal flight at the shared reference speed.
export function movingDelta(seconds: number, distance: number) {
  return meters(Math.sign(seconds) * Math.min(Math.abs(seconds), distance / (9 / Math.SQRT2)), 'smooth')
}
