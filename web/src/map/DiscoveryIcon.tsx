import { useState } from 'react'
import { CircleHelp, Egg, MapPin, Sparkles } from 'lucide-react'
import type { Discovery } from '../model'

export const categories = ['special', 'egg', 'suspect', 'manual'] as const
export type Category = typeof categories[number]
export function markerType(mark: Discovery): Category {
  if (mark.kind === 'discovery.suspectSpecial' || mark.kind === 'discovery.suspectEgg') return 'suspect'
  return mark.kind === 'discovery.egg' ? 'egg' : mark.kind === 'discovery.special' ? 'special' : 'manual'
}
// A special kibo found by the farm batch carries its line in its source. It belongs to the special
// layer and to the layer of the batch, so either one can hide it.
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
