// node --experimental-strip-types --test web/scripts/tile-math.test.mjs
import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  atlasOverviewUrl, atlasTileUrl, coverZoom, overviewZoom, TILE_CSS_SIZE, TILE_MAX_ZOOM, TILE_MIN_ZOOM, tileZoomRange,
} from '../src/map/tileMath.ts'

test('cover leaves no gap and crops only the longer dimension after resize', () => {
  const atlas = { width: 8192, height: 4096, metersPerPixel: .256348 }
  for (const [w, h] of [[1337, 500], [450, 881], [1210, 605]]) {
    const px = atlas.metersPerPixel * 2 ** coverZoom(atlas, w, h)
    const margins = [atlas.width * px - w, atlas.height * px - h]
    assert.ok(Math.min(...margins) >= 1 && Math.min(...margins) < 3)
  }
  assert.equal(coverZoom(atlas, 0, 0), TILE_MIN_ZOOM)
})

test('native zoom range spans full-map overview to supersampled native detail', () => {
  const atlas = { width: 8192, height: 8192, metersPerPixel: 0.256348 }
  const { minNativeZoom, maxNativeZoom } = tileZoomRange(atlas)
  assert.equal(minNativeZoom, -4)
  assert.equal(maxNativeZoom, 2)
  assert.ok(TILE_CSS_SIZE / (atlas.metersPerPixel * 2 ** minNativeZoom) >= atlas.width)
  assert.ok(TILE_CSS_SIZE / (atlas.metersPerPixel * 2 ** maxNativeZoom) <= 512)
})

test('zoom range clamps cleanly for extreme atlas sizes and scales', () => {
  const huge = tileZoomRange({ width: 32768, height: 32768, metersPerPixel: 4 })
  assert.ok(huge.minNativeZoom >= TILE_MIN_ZOOM && huge.maxNativeZoom <= TILE_MAX_ZOOM)
  assert.ok(huge.minNativeZoom <= huge.maxNativeZoom)

  const tiny = tileZoomRange({ width: 256, height: 256, metersPerPixel: 0.01 })
  assert.ok(tiny.minNativeZoom >= TILE_MIN_ZOOM && tiny.maxNativeZoom <= TILE_MAX_ZOOM)
  assert.ok(tiny.minNativeZoom <= tiny.maxNativeZoom)
})

test('tile and overview URLs encode map id, revision, and calibration scale', () => {
  const tile = atlasTileUrl({ id: 'sprout-valley', revision: 'abc123', metersPerPixel: 0.25 })
  assert.equal(
    tile,
    'https://atlas.next.invalid/tile?map=sprout-valley&v=abc123-0.25-bleed1&z={z}&x={x}&y={y}',
  )
  const overview = atlasOverviewUrl({ id: 'felis', revision: 'rev9' })
  assert.equal(overview, 'https://atlas.next.invalid/overview.jpg?map=felis&v=rev9')
})

test('overview includes both edges even for narrow and wide viewports', () => {
  const atlas = { width: 8192, height: 6144, metersPerPixel: 0.5 }
  for (const [w, h] of [[390, 790], [1800, 620], [960, 720]]) {
    const px = atlas.metersPerPixel * 2 ** overviewZoom(atlas, w, h)
    assert.ok(atlas.width * px <= w && atlas.height * px <= h)
    assert.ok(overviewZoom(atlas, w, h) < coverZoom(atlas, w, h))
  }
})
