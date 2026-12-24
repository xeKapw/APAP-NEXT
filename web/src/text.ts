import { heightAt, type Relief } from './map/relief'
import labels from './zh-CN.json'
import engine from './engine-zh.json'
import type { Discovery, Point } from './model'

const words: Record<string, string> = { ...labels, ...engine }
export const locale = 'zh-CN'
export function windowsDetail(detail: string) {
  const parts = detail.split(' · ')
  const edition = 'session.edition.' + parts[1]
  if (Object.hasOwn(words, edition)) parts[1] = words[edition]
  return parts.join(' · ')
}
export function t(key: string, params?: Record<string, string | number>, fallback = 'common.unknown') {
  const text = Object.hasOwn(words, key) ? words[key] : words[fallback]
  return params ? text.replace(/\{(\w+)\}/g, (_, name: string) => String(params[name] ?? '')) : text
}
export function discoveryDetail({ detail, counts, encounter, unlocated, source }: Discovery) {
  if (encounter) {
    const goal = Number(detail.split('|')[1])
    return (Number.isInteger(goal) && goal >= 0 ? t('task.pointNumber', { n: goal + 1 }) + ' · ' : '') +
      t(unlocated ? 'find.encounterUnknown' : 'find.encounterPose')
  }
  // A mark of the farm batch says where it came from and on which channel the kibo was seen.
  if (source.startsWith('farm_shiny:')) return t('kibo.farmSource') + ' · ' + t(detail)
  if (!counts) return detail
  if (unlocated && counts.key === 'discovery.estimate') return t('find.confirmedNoFix')
  const text = t(counts.key, { mini: counts.mini, world: counts.world })
  return counts.reviewed ? t('discovery.reviewed', { text }) : text
}
export function message(reason: unknown) {
  return t(reason instanceof Error ? reason.message : '', undefined, 'shell.commandFailed')
}
export function mapName(id?: string) {
  return id ? t('atlas.' + id) : t('common.empty')
}
export function pointXY(point: Point) {
  return t('unit.point', { x: point.x.toFixed(1), y: point.y.toFixed(1) })
}
export function pointLabel(point?: Point | null, relief?: Relief) {
  if (!point) return t('common.empty')
  const xy = pointXY(point)
  const z = heightAt(point, relief)
  return z == null ? xy : xy + ' ' + t('unit.m', { n: z.toFixed(1) })
}
export function metric(meters: number) {
  return meters < 1000 ? t('unit.m', { n: meters.toFixed(1) }) : t('unit.km', { n: (meters / 1000).toFixed(2) })
}
export function elapsed(ms: number) {
  if (ms < 0) return t('common.empty')
  if (ms < 1000) return t('unit.ms', { n: Math.round(ms) })
  if (ms < 60000) return t('unit.sec', { n: Math.round(ms / 100) / 10 })
  const total = Math.floor(ms / 1000)
  return t('unit.duration', { min: Math.floor(total / 60), sec: total % 60 })
}
const clock = new Intl.DateTimeFormat(locale, { timeStyle: 'medium', hour12: false })
const stamp = new Intl.DateTimeFormat(locale, { dateStyle: 'short', timeStyle: 'medium', hour12: false })
export function time(value: string, date = false) {
  const at = new Date(value)
  return Number.isFinite(+at) ? (date ? stamp : clock).format(at) : value
}
