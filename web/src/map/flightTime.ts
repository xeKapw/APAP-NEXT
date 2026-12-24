import calibration from '../../../src/Games/AzurPromilia/flightCalibration.json' with { type: 'json' }

export const takeoff = calibration.groundRise
type Mode = 'stop' | 'smooth'

function rate(mode: Mode) {
  return 900 / calibration.panelPerMeterPerSecond / (mode === 'smooth' ? Math.SQRT2 : 1)
}

export function flightTime(seconds: number, from: Mode, to: Mode, speed: number, inverse = false) {
  if (!Number.isFinite(seconds) || seconds === 0) return seconds
  if (from !== to) return duration(meters(seconds, from), to)
  const offset = from === 'smooth'
    ? seconds > 0 ? calibration.movingUpOffset : calibration.movingDownOffset
    : seconds > 0 ? calibration.stopUpOffset : calibration.stopDownOffset
  if (Math.abs(seconds) <= offset) return seconds
  const scale = Math.max(.55, Math.min(1.85, speed / 900))
  return Math.sign(seconds) * (offset + (Math.abs(seconds) - offset) * (inverse ? scale : 1 / scale))
}

export function distanceTime(delta: number, mode: Mode, speed: number) {
  return duration(delta * 900 / speed, mode)
}

export function meters(seconds: number, mode: Mode) {
  const bonus = mode === 'smooth' ? calibration.movingBonusSeconds : 0
  return (seconds + bonus * Math.sign(seconds) * Math.min(1, Math.abs(seconds))) * rate(mode)
}

export function duration(delta: number, mode: Mode) {
  const t = Math.abs(delta) / rate(mode)
  const bonus = mode === 'smooth' ? calibration.movingBonusSeconds : 0
  return Math.sign(delta) * (t <= 1 + bonus ? t / (1 + bonus) : t - bonus)
}

// Mixed actions store positive magnitudes. Choose the signed curve before removing the sign.
export function mixedDuration(kind: string, amount: number, mode: Mode) {
  const sign = kind === 'descend' ? -1 : 1
  return Number((sign * duration(sign * amount, mode)).toFixed(8))
}

// Approximate horizontal component during diagonal flight at the shared reference speed.
export function movingDelta(seconds: number, distance: number) {
  return meters(Math.sign(seconds) * Math.min(Math.abs(seconds), distance / rate('smooth')), 'smooth')
}
