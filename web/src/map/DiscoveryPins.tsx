import { useRelief } from './TerrainMap'
import { useEffect, useRef } from 'react'
import { fromFarmShiny, markerType, portrait, type Category } from './DiscoveryIcon'
import type { Map as LeafletMap } from 'leaflet'
import type { Discovery } from '../model'
import { displayPoint } from '../kibo'
import { pointLabel, t, time } from '../text'
import { pin, symbol, useGroup } from './Drawing'
import { bindPoint, type PointEvents } from './pointEvents'

// 标记、图层开关和详情都读取用户本地的图标。无素材时保留形状和可访问名称。
export function discoverySymbol(kind: Category, batch = false) {
  const node = document.createElement('i')
  node.className = 'discovery-pin ' + kind
  if (kind !== 'manual' && kind !== 'suspect') {
    const image = document.createElement('img')
    image.alt = t('discovery.' + kind)
    image.addEventListener('load', () => node.classList.add('illustrated'), { once: true })
    image.addEventListener('error', () => image.remove(), { once: true })
    image.src = portrait(kind)
    node.append(image)
  }
  if (batch) {
    // A small bolt in the corner tells a find of the farm batch from a patrol find at a glance.
    const bolt = document.createElement('b')
    bolt.className = 'pin-bolt'
    bolt.title = t('kibo.farmSource')
    bolt.textContent = '⚡'
    node.append(bolt)
  }
  return node
}

export function DiscoveryPins({ map, items, selected, events, passive }: {
  map: LeafletMap; items: Discovery[]; selected?: number; events: PointEvents; passive?: boolean
}) {
  const relief = useRelief()
  const group = useGroup(map)
  const toggle = useRef(new Map<number, (focus: boolean) => void>())
  const latest = useRef(events)
  latest.current = events
  useEffect(() => {
    for (const item of items) {
      const kind = markerType(item)
      const taken = item.review === 'caught' && (kind === 'egg' || item.kind === 'discovery.suspectEgg')
      const node = taken ? symbol('taken-egg') : discoverySymbol(kind, fromFarmShiny(item))
      const estimated = kind === 'suspect' || item.counts?.key === 'discovery.estimate'
      if (estimated) node.classList.add('estimated')
      if (!taken && item.review) node.classList.add(item.review)
      const order = kind === 'special' ? 920 : 900
      const point = displayPoint(item)
      const destination = estimated ? ' · ' + t('find.estimate') : point !== item.position ? ' · ' + t('kibo.destination') : ''
      const title = t(item.kind) + destination + ' · ' + pointLabel(point, relief) + ' · ' + time(item.time, true)
      const marker = pin(group, point, node, '', {
        zIndexOffset: order,
        interactive: !passive, keyboard: !passive, bubblingMouseEvents: false, riseOnHover: !passive,
      }, taken ? 26 : kind === 'special' ? 32 : kind === 'egg' ? 26 : 20)
      toggle.current.set(item.id, focus => {
        marker.setZIndexOffset(focus ? 2400 : order)
        node.classList.toggle('focused', focus)
      })
      if (!passive) bindPoint(marker, item, title, latest)
    }
    return () => {
      toggle.current.clear()
      group.clearLayers()
    }
  }, [items, group, relief, passive])
  useEffect(() => {
    if (selected == null) return
    const update = toggle.current.get(selected)
    update?.(true)
    return () => update?.(false)
  }, [items, selected, group, relief, passive])
  return null
}
