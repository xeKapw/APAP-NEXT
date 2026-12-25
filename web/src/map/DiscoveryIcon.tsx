import { useState } from 'react'
import { CircleHelp, Egg, MapPin, Sparkles, Zap } from 'lucide-react'
import type { Discovery } from '../model'

export const categories = ['special', 'egg', 'suspect', 'manual'] as const
export type Category = typeof categories[number]
export function markerType(mark: Discovery): Category {
  if (mark.kind === 'discovery.suspectSpecial' || mark.kind === 'discovery.suspectEgg') return 'suspect'
  return mark.kind === 'discovery.egg' ? 'egg' : mark.kind === 'discovery.special' ? 'special' : 'manual'
}
export function estimatedDiscovery(item: Discovery) {
  return markerType(item) === 'suspect' || item.counts?.key === 'discovery.estimate' ||
    item.counts?.key === 'discovery.patrolSite'
}
export function FarmDiscoveryIcon() {
  return <i className="farm-discovery-icon" aria-hidden="true">
    <DiscoveryIcon kind="special"/><Zap className="farm-bolt" size={13} fill="#ffda21" stroke="#a96000" strokeWidth={1.5}/>
  </i>
}
export function fromFarmShiny(mark: Discovery) {
  return mark.kind === 'discovery.special' && mark.source.startsWith('farm_shiny:')
}
export function portrait(kind: Category) {
  return 'https://atlas.next.invalid/icons/' + kind + '.webp'
}
export function DiscoveryIcon({ kind }: { kind: Category }) {
  const [failed, fail] = useState<Category>()
  if (kind === 'manual') return <MapPin size={16} />
  if (kind === 'suspect') return <CircleHelp size={16} className="warn-ink" />
  if (kind === failed) return kind === 'egg' ? <Egg size={16} /> : <Sparkles size={16} />
  return <img className="discovery-icon" src={portrait(kind)} alt="" onError={() => fail(kind)} />
}
