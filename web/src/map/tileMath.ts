export const TILE_MIN_ZOOM = -8
export const TILE_MAX_ZOOM = 6
export const TILE_CSS_SIZE = 256

export type TileAtlas = {
  id: string
  revision: string
  width: number
  height: number
  metersPerPixel: number
}

// CRS.Simple 每米对应 2^zoom 个像素，四边多留一个像素抵消投影取整。
export function coverZoom(atlas: Pick<TileAtlas, 'width' | 'height' | 'metersPerPixel'>, width: number, height: number) {
  if (!width || !height) return TILE_MIN_ZOOM
  const ratio = Math.max((width + 2) / atlas.width, (height + 2) / atlas.height)
  return Math.min(TILE_MAX_ZOOM, Math.max(TILE_MIN_ZOOM, Math.log2(ratio / atlas.metersPerPixel)))
}

export function overviewZoom(atlas: Pick<TileAtlas, 'width' | 'height' | 'metersPerPixel'>, width: number, height: number) {
  if (width <= 2 || height <= 2) return TILE_MIN_ZOOM
  const ratio = Math.min((width - 2) / atlas.width, (height - 2) / atlas.height)
  return Math.min(TILE_MAX_ZOOM, Math.max(TILE_MIN_ZOOM, Math.log2(ratio / atlas.metersPerPixel)))
}

export function tileZoomRange(atlas: Pick<TileAtlas, 'width' | 'height' | 'metersPerPixel'>) {
  const worldSpan = Math.max(1, Math.max(atlas.width, atlas.height) * atlas.metersPerPixel)
  const minNativeZoom = Math.max(TILE_MIN_ZOOM, Math.min(TILE_MAX_ZOOM, Math.floor(Math.log2(TILE_CSS_SIZE / worldSpan))))
  const nativeDetailZoom = Math.ceil(Math.log2(1 / (atlas.metersPerPixel * 2))) + 1
  const maxNativeZoom = Math.max(minNativeZoom, Math.min(TILE_MAX_ZOOM, nativeDetailZoom))
  return { minNativeZoom, maxNativeZoom }
}

export function atlasTileUrl(atlas: Pick<TileAtlas, 'id' | 'revision' | 'metersPerPixel'>) {
  const version = `${atlas.revision}-${atlas.metersPerPixel}-bleed1`
  return 'https://atlas.next.invalid/tile?map=' + encodeURIComponent(atlas.id) +
    '&v=' + encodeURIComponent(version) + '&z={z}&x={x}&y={y}'
}

export function atlasOverviewUrl(atlas: Pick<TileAtlas, 'id' | 'revision'>) {
  return 'https://atlas.next.invalid/overview.jpg?map=' + encodeURIComponent(atlas.id) +
    '&v=' + encodeURIComponent(atlas.revision)
}
