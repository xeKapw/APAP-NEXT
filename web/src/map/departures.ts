import { takeoff } from './flightTime.ts'
import type { Point, Route, Summary, Waypoint } from '../model'

export type Departure = { id:string; label:string; kind:'tp'|'boss'; pin:Point; landing:Point; landingAltitude?:number; locale?:string|null }

export function departures(nodes: (Point & { id:string; kind?:string; label:string; teleportable:boolean; landing?:Point; landingAltitude?:number })[], rows: Summary[], map?: string, version?: string) {
  const items: Departure[] = nodes.filter(n => n.teleportable && (n.kind !== 'boss' || n.landing)).map(({id,kind,label,x,y,landing,landingAltitude}) =>
    ({id,label,kind:kind === 'boss' ? 'boss' : 'tp',pin:{x,y},landing:landing ?? {x,y},landingAltitude,
      ...(kind === 'boss' && {locale:'zh-CN'})}))
  for (const row of rows) {
    const p = row.bossStart
    if (row.mapId !== map || (version && row.mapVersion !== version) || !p?.teleport || !p.bossName || currentDeparture(items, p.teleport)) continue
    items.push({id:row.id, label:p.bossName, kind:'boss', pin:p.teleport, landing:{x:p.x,y:p.y}, locale:p.bossLocale})
  }
  return items
}

export function currentDeparture(items: Departure[], pin?: Point|null) {
  return pin && items.find(item => Math.hypot(item.pin.x-pin.x, item.pin.y-pin.y) < 1)
}

export function setDeparture(route: Route, start: Departure): Route {
  const [first, ...rest] = route.points
  const replace = !!first && ((route.spatialVersion && first.kind === 'takeoff') || !!first.teleport || Math.hypot(first.x-start.landing.x,first.y-start.landing.y)<1) && !first.station && first.kind !== 'interact'

  const origin: Waypoint = {
    ...(replace ? first : route.farmVersion ? {pointId:crypto.randomUUID()} : {}), kind: route.flight ? 'takeoff' : 'stop',
    radius: replace ? first.radius : route.flight ? 16 : 3, layer: first?.layer ?? 0,
    travel:'ground', ...start.landing, height:route.flight ? null : start.landingAltitude ?? null, teleport:start.pin,
    bossName:start.kind === 'boss' ? start.label : null, bossLocale:start.locale ?? null, interaction:start.label,
  }
  if (!route.flightReference && route.spatialVersion && route.flight && origin.vertical?.aboveGround == null) {
    const samePad = replace && (currentDeparture([start], first.teleport) ||
      Math.hypot(first.x-origin.x, first.y-origin.y) < .01)
    if (!samePad || origin.vertical?.z == null) {
      const floor = start.landingAltitude
      origin.vertical = start.kind === 'tp' && floor != null && Number.isFinite(floor)
        ? { z: Math.round((floor + takeoff) * 100) / 100, tolerance: origin.vertical?.tolerance ?? 1 }
        : null
    }
  }
  if (!replace && first?.kind === 'takeoff') {
    origin.altitudeMode = first.altitudeMode
    origin.altitudeSeconds = first.altitudeSeconds
    origin.holdTarget = first.holdTarget
    origin.holdMeters = first.holdMeters
    origin.autoHold = first.autoHold
    rest.unshift({...first,teleport:null,bossName:null,bossLocale:null,kind:'pass',travel:'air',
      altitudeSeconds:0,holdTarget:undefined,holdMeters:undefined,autoHold:undefined})
  } else if (!replace && first) rest.unshift({...first,teleport:null,bossName:null,bossLocale:null})
  return {...route,points:[origin,...rest]}
}
