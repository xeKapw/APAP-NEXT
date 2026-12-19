import type { RefObject } from 'react'
import type { Marker } from 'leaflet'
import type { Discovery } from '../model'
import type { KiboSite } from '../kibo'

export type MapItem = KiboSite | Discovery
export type PointEvents = {
  hover: (item: MapItem) => void
  leave: (item: MapItem) => void
  open: (item: MapItem, context?: boolean) => void
}

// The custom card is the only tooltip. The accessible label stays on the marker.
export function bindPoint(marker: Marker, item: MapItem, label: string, events: RefObject<PointEvents>) {
  const element = marker.getElement()
  element?.setAttribute('aria-label', label)
  element?.addEventListener('focus', () => events.current.hover(item))
  element?.addEventListener('blur', () => events.current.leave(item))
  marker.on('mouseover', () => events.current.hover(item))
  marker.on('mouseout', () => events.current.leave(item))
  marker.on('click', () => events.current.open(item))
  marker.on('contextmenu', event => {
    event.originalEvent.preventDefault()
    events.current.open(item, true)
  })
}
