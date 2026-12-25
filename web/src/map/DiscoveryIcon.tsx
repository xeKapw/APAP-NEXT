import { useState } from 'react'
import { CircleHelp, Egg, MapPin, Sparkles, Zap } from 'lucide-react'
export { categories, estimatedDiscovery, markerType, fromFarmShiny, type Category } from './discoveryFilters'
import type { Category } from './discoveryFilters'

export function FarmDiscoveryIcon() {
  return <i className="farm-discovery-icon" aria-hidden="true">
    <DiscoveryIcon kind="special"/><Zap className="farm-bolt" size={13} fill="#ffda21" stroke="#a96000" strokeWidth={1.5}/>
  </i>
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
