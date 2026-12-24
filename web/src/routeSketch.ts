import type { Atlas, Plan, Point, Route } from './model'

export const plannedColor = '#67d5ff'
export const travelColors = { air: plannedColor, ground: '#62df90' }
export const sketchWidth = 352, sketchHeight = 212

export function sketchBox(route: Route, plan?: Plan) {
  let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity
  function include({ x, y }: Point) {
    minX = Math.min(minX, x)
    minY = Math.min(minY, y)
    maxX = Math.max(maxX, x)
    maxY = Math.max(maxY, y)
  }
  route.points.forEach(include)
  for (const leg of plan?.legs ?? []) leg.path.forEach(include)
  // Map units are metres from the image's top-left. Include detours in the fit.
  const scale = Math.min((sketchWidth - 54) / Math.max(100, maxX - minX),
    (sketchHeight - 54) / Math.max(60, maxY - minY))
  const left = (sketchWidth - (maxX + minX) * scale) / 2
  const top = (sketchHeight - (maxY + minY) * scale) / 2
  function project({ x, y }: Point) {
    return { x: left + x * scale, y: top + y * scale }
  }
  return { left, top, scale, project }
}

export function sketchPosition(rect: Pick<DOMRect, 'top' | 'left' | 'right' | 'bottom'>, width: number,
  height: number, screenWidth: number, screenHeight: number) {
  const pad = 12
  const right = rect.right + pad
  const left = rect.left - width - pad
  const side = right + width <= screenWidth - pad || left >= pad
  const x = right + width <= screenWidth - pad ? right : left >= pad ? left : rect.left
  const y = side ? (rect.top + rect.bottom - height) / 2
    : rect.bottom + pad + height <= screenHeight - pad ? rect.bottom + pad : rect.top - height - pad
  return {
    left: Math.round(Math.max(pad, Math.min(x, screenWidth - width - pad))),
    top: Math.round(Math.max(pad, Math.min(y, screenHeight - height - pad))),
  }
}

export function sketchPath(route: Route, plan?: Plan) {
  if (plan) return plan.legs.map(leg => ({
    points: leg.gap ? [route.points[leg.from], route.points[leg.to]] : leg.path, gap: leg.gap,
  }))
  const points = route.loop ? [...route.points, route.points[0]] : route.points
  return [{ points, gap: true }]
}

export interface Sketch {
  route: Route
  plan?: Plan
  atlas?: Atlas
  image?: HTMLImageElement
}
