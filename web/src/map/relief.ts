import type { Atlas, Point, Route, VerticalTarget } from '../model'
import type { KiboSite } from '../kibo'

export type ReliefData = {
  surface?: { cols:number; rows:number; left:number; top:number; scale:number; ox:number; oz:number; mpp:number; gzip:string }
  mapId: string; mapVersion?: string | null; width: number; height: number; cols: number; rows: number; decimeters: string
  tiers: Record<string, 'minor' | 'elite' | 'world'>
  teleports: (KiboSite & { landing?: Point; landingAltitude?: number })[]
  bossStarts?: (KiboSite & { landing: Point; landingAltitude: number })[]
}

export function reliefKey(atlas: Atlas) {
  return JSON.stringify([atlas.id, atlas.version, atlas.revision, atlas.width, atlas.height, atlas.metersPerPixel])
}

export async function localRelief(atlas: Atlas, data: ReliefData) {
  const s = data.surface
  if (s && s.mpp === atlas.metersPerPixel) {
    try {
      const raw = atob(s.gzip)
      const bytes = new Uint8Array(raw.length)
      for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i)
      const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream('gzip'))
      const grid = new Int16Array(await new Response(stream).arrayBuffer())
      if (grid.length === s.rows * s.cols) return projectRelief(atlas, data, grid)
    } catch { /* Optional local grid. */ }
  }
  return projectRelief(atlas, data)
}

export function projectRelief(atlas: Atlas, data: ReliefData, local?: Int16Array) {
  if (data.mapId !== atlas.id || atlas.width !== data.width || atlas.height !== data.height) return
  const mpp = atlas.metersPerPixel
  const project = (site: ReliefData['teleports'][number]) => ({ ...site, x: site.x * mpp, y: site.y * mpp, z: site.altitude,
    landing: site.landing && { x: site.landing.x * mpp, y: site.landing.y * mpp } })
  const teleports = data.teleports.map(project)
  const starts = [...teleports, ...(data.bossStarts ?? []).map(project)]
  const markers = { mapId: data.mapId, teleports, starts, tiers: data.tiers, unitsPerMeter: atlas.unitsPerMeter ?? 1 }
  // Bundled v1 grids omit mapVersion. Catalogue markers are independent of the grid.
  if ((data.mapVersion ?? '1') !== atlas.version) return { ...markers, mapVersion: undefined, elevation: () => undefined }
  const raw = atob(data.decimeters)
  const { rows, cols } = data
  if (rows < 2 || cols < 2 || raw.length !== 2 * rows * cols) return
  const grid = new DataView(Uint8Array.from(raw, ch => ch.charCodeAt(0)).buffer)
  const width = atlas.width * mpp, height = atlas.height * mpp
  const surface = data.surface && { ...data.surface, gzip: '' }
  const sample = (i: number, j: number) => grid.getInt16((j * cols + i) * 2, true)
  // Fused grid is north-up. Both axes span the full image, including the final sample.
  function elevation({ x, y }: Point) {
    if (!(x >= 0 && x <= width && y >= 0 && y <= height)) return
    if (local && surface) {
      const {left,top,scale,ox,oz,cols,rows} = surface
      const column = Math.round((x / mpp - atlas.width / 2) / scale + ox) - left
      const line = top - Math.round((atlas.height / 2 - y / mpp) / scale + oz)
      if (column >= 0 && column < cols && line >= 0 && line < rows) {
        const dm = local[line * cols + column]
        if (dm !== -32768) return dm / 10
      }
    }
    const u = x / width * (cols - 1), v = y / height * (rows - 1)
    const i = Math.min(cols - 2, Math.floor(u)), j = Math.min(rows - 2, Math.floor(v))
    const row = (n: number) => sample(i, n) * (1 - (u - i)) + sample(i + 1, n) * (u - i)
    return Math.round(row(j) * (1 - (v - j)) + row(j + 1) * (v - j)) / 10
  }
  return { ...markers, mapVersion: atlas.version, elevation }
}
export type Relief = ReturnType<typeof projectRelief>

export function routeRelief(route: Pick<Route, 'mapId' | 'mapVersion'> | undefined, field: Relief) {
  return route && field && field.mapId === route.mapId && field.mapVersion === route.mapVersion ? field : undefined
}

export function verticalHeight({ vertical: target }: { vertical?: VerticalTarget | null }, ground?: number) {
  if (!target) return
  if (target.z != null) return target.z
  return ground == null ? undefined : ground + target.aboveGround
}

export function heightAt(point: Point & { height?: number | null; altitude?: number | null; vertical?: VerticalTarget | null }, relief: Relief) {
  if (point.vertical) return point.vertical.z ?? verticalHeight(point, relief?.elevation(point))
  return point.z ?? point.altitude ?? point.height ?? relief?.elevation(point)
}
