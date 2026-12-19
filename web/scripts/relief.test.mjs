import test from 'node:test'
import assert from 'node:assert/strict'
import { heightAt, projectRelief } from '../src/map/relief.ts'

test('terrain interpolation uses the displayed north-up atlas, with measured height taking precedence', () => {
  const atlas = { id: 'felis', width: 8192, height: 8192, metersPerPixel: 0.25 }
  const data = { mapId: atlas.id, width: 8192, height: 8192, cols: 2, rows: 2,
    decimeters: Buffer.from([0,0,100,0,200,0,44,1]).toString('base64'), teleports: [{x: 8,y: 40,altitude: 9}] }
  const field = projectRelief(atlas, data)
  assert.equal(field.elevation({x: 1024, y: 1024}), 15)
  assert.equal(field.elevation({x: 0, y: 2048}), 20)
  assert.equal(field.elevation({x: 2048, y: 2048}), 30)
  assert.equal(field.elevation({x: -1, y: 4}), undefined)
  assert.equal(heightAt({x: 4,y: 3, height: 0}, field), 0)
  assert.equal(field.teleports[0].x, 2)
  assert.equal(heightAt(field.teleports[0], field), 9)
  assert.equal(projectRelief({...atlas,id:'sprout-valley'}, data), undefined)
})
