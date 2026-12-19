import type { Atlas, Point } from '../model'
import type { KiboSite } from '../kibo'

export type ReliefData = {
  mapId: string; width: number; height: number; cols: number; rows: number; decimeters: string
  tiers: Record<string, 'minor' | 'elite' | 'world'>
  teleports: KiboSite[]
}

export function projectRelief(atlas: Atlas, data: ReliefData) {
  if (data.mapId !== atlas.id || atlas.width !== data.width || atlas.height !== data.height) return
  const raw = atob(data.decimeters)
  const { rows, cols } = data
  if (rows < 2 || cols < 2 || raw.length !== 2 * rows * cols) return
  const grid = new DataView(Uint8Array.from(raw, ch => ch.charCodeAt(0)).buffer)
  const mpp = atlas.metersPerPixel
  const width = atlas.width * mpp, height = atlas.height * mpp
  const sample = (i: number, j: number) => grid.getInt16((j * cols + i) * 2, true)
  // Fused grid is north-up. Both axes span the full image, including the final sample.
  function elevation({ x, y }: Point) {
    if (!(x >= 0 && x <= width && y >= 0 && y <= height)) return
    const u = x / width * (cols - 1), v = y / height * (rows - 1)
    const i = Math.min(cols - 2, Math.floor(u)), j = Math.min(rows - 2, Math.floor(v))
    const row = (n: number) => sample(i, n) * (1 - (u - i)) + sample(i + 1, n) * (u - i)
    return Math.round(row(j) * (1 - (v - j)) + row(j + 1) * (v - j)) / 10
  }
  const teleports = data.teleports.map(site => ({ ...site, x: site.x * mpp, y: site.y * mpp, z: site.altitude }))
  return { elevation, teleports, tiers: data.tiers }
}
export type Relief = ReturnType<typeof projectRelief>

export function heightAt(point: Point & { height?: number | null; altitude?: number | null }, relief: Relief) {
  return point.z ?? point.altitude ?? point.height ?? relief?.elevation(point)
}
