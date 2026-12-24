import test from 'node:test'
import assert from 'node:assert/strict'
import { currentIcon, palettes, readAppearance } from '../src/appearance.ts'

test('fresh, legacy and damaged preferences start on Star with matching icon', () => {
  for (const value of [null, '', 'classic', 'chick', 'null', '{}', '{', '{"palette":"unknown","icon":"classic"}'])
    assert.deepEqual(readAppearance(value), { palette: 'star', icon: null })
})

test('each saved palette can follow the theme or keep a separate icon', () => {
  for (const palette of palettes) {
    for (const icon of [null, ...palettes]) {
      const saved = readAppearance(JSON.stringify({ palette, icon }))
      assert.deepEqual(saved, { palette, icon })
      assert.equal(currentIcon(saved), icon ?? palette)
      assert.equal(currentIcon({ ...saved, palette: 'sakura' }), icon ?? 'sakura')
    }
  }
})

test('invalid icon reverts to the saved palette', () => {
  const saved = readAppearance('{"palette":"sakura","icon":"arbitrary.ico"}')
  assert.deepEqual(saved, { palette: 'sakura', icon: null })
})
