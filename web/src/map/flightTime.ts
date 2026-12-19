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
