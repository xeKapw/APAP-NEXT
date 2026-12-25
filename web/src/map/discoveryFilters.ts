import type { Discovery } from '../model'
import type { Layers } from './mapLayers'

export const categories = ['special', 'egg', 'suspect', 'manual'] as const
export type Category = typeof categories[number]
export function markerType(mark: Discovery): Category {
  if (mark.kind === 'discovery.suspectSpecial' || mark.kind === 'discovery.suspectEgg') return 'suspect'
  return mark.kind === 'discovery.egg' ? 'egg' : mark.kind === 'discovery.special' ? 'special' : 'manual'
}
export function isFarm(mark: Discovery) {
  return !!mark.farm || mark.source.startsWith('farm_shiny:')
}
export function fromFarmShiny(mark: Discovery) {
  return mark.kind === 'discovery.special' && isFarm(mark)
}
export function discoveryLayer(mark: Discovery) {
  return fromFarmShiny(mark) ? 'farmShiny' : markerType(mark)
}

export function clearKeys(listed: Discovery[], manual: boolean) {
  return listed.filter(item => (item.kind === 'discovery.manual') === manual)
    .map(item => ({ id: item.id, stamp: Date.parse(item.time) }))
}

export function filterDiscoveries(data: Discovery[], mapId: string, source: 'patrol' | 'farm', layers: Layers,
  review: 'all' | 'pending' | 'caught' | 'falsePositive', category: Category | 'all', reveal?: number) {
  const local = data.filter(item => item.mapId === mapId && isFarm(item) === (source === 'farm'))
  const shown = local.filter(item => layers[discoveryLayer(item)] || item.id === reveal)
  const match = (item: Discovery) => category === 'all' || markerType(item) === category
  const byKind = shown.filter(match)
  const byReview = shown.filter(item => review === 'all' || (item.review || 'pending') === review)
  const listed = byReview.filter(match)
  return { local, byKind, byReview, listed, visible: listed.filter(item => !item.unlocated) }
}
