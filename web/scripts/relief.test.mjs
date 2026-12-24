import test from 'node:test'
import assert from 'node:assert/strict'
import { heightAt, localRelief, projectRelief, reliefKey, routeRelief } from '../src/map/relief.ts'
import { gzipSync } from 'node:zlib'

test('boss departures project both coordinates without changing the ordinary TP list',()=>{
  const atlas={id:'test',version:'1',width:300,height:300,metersPerPixel:.25}
  const boss={id:'b',kind:'boss',x:40,y:60,landing:{x:80,y:100},landingAltitude:167}
  const field=projectRelief(atlas,{...atlas,mapId:'test',cols:2,rows:2,
    decimeters:Buffer.alloc(8).toString('base64'),teleports:[],bossStarts:[boss]})
  assert.equal(field.teleports.length,0)
  assert.deepEqual(field.starts[0].landing,{x:20,y:25})
  assert.deepEqual([field.starts[0].x,field.starts[0].y,field.starts[0].landingAltitude],[10,15,167])
})

test('local metre cells preserve a bridge edge and fall back only in holes', async () => {
  const atlas = {id:'felis',version:'1',width:2,height:2,metersPerPixel:.84}
  const gzip = gzipSync(new Int16Array([1051,1389,-32768,0,0,0,0,0,0])).toString('base64')
  const data = {mapId:'felis',width:2,height:2,teleports:[],cols:2,rows:2,
    decimeters:Buffer.from(new Int16Array([1361,1361,1361,1361]).buffer).toString('base64'),
    surface:{cols:3,rows:3,left:9,top:11,scale:1,ox:10,oz:10,mpp:.84,gzip}}
  const field = await localRelief(atlas,data)
  assert.deepEqual([0,.84,1.68].map(x=>field.elevation({x,y:0})),[105.1,138.9,136.1])
  assert.equal(field.elevation({x:0,y:.84}),0)
  assert.equal((await localRelief(atlas,{...data,surface:undefined})).elevation({x:0,y:0}),136.1)
})

test('terrain interpolation uses the displayed north-up atlas, with measured height taking precedence', () => {
  const atlas = { id: 'felis', version: '1', width: 8192, height: 8192, metersPerPixel: 0.25 }
  const data = { mapId: atlas.id, width: 8192, height: 8192, cols: 2, rows: 2,
    decimeters: Buffer.from([0,0,100,0,200,0,44,1]).toString('base64'), teleports: [{x: 8,y: 40,altitude: 9}] }
  const field = projectRelief(atlas, data)
  assert.equal(field.elevation({x: 1024, y: 1024}), 15)
  assert.equal(field.elevation({x: 0, y: 2048}), 20)
  assert.equal(field.elevation({x: 2048, y: 2048}), 30)
  assert.equal(field.elevation({x: -1, y: 4}), undefined)
  assert.equal(heightAt({x: 4,y: 3, height: 0}, field), 0)
  const target = {x: 1024, y: 1024, vertical: {aboveGround: 20, tolerance: 3}}
  assert.equal(heightAt(target, field), 35)
  assert.equal(heightAt(target, undefined), undefined)
  assert.equal(heightAt({...target, vertical: {z: 0, tolerance: 2}}, undefined), 0)
  assert.equal(field.teleports[0].x, 2)
  assert.equal(heightAt(field.teleports[0], field), 9)
  assert.equal(projectRelief({...atlas,id:'sprout-valley'}, data), undefined)
})

test('relief uses v1 by default; a different atlas version retains markers but cannot supply route heights', () => {
  const atlas = { id: 'felis', version: '2', revision: 'a', width: 2, height: 2, metersPerPixel: 1 }
  const data = { mapId: atlas.id, width: 2, height: 2, cols: 2, rows: 2, decimeters: Buffer.alloc(8).toString('base64'),
    teleports: [{ x: 1, y: 1, altitude: 8 }], tiers: { wolf: 'elite' } }
  const route = { mapId: atlas.id, mapVersion: '2' }
  const old = projectRelief(atlas, data)
  assert.equal(old.elevation({ x: 1, y: 1 }), undefined)
  assert.equal(old.teleports[0].z, 8)
  assert.equal(old.tiers.wolf, 'elite')
  assert.equal(routeRelief(route, old), undefined)
  const current = projectRelief(atlas, { ...data, mapVersion: '2' })
  assert.equal(routeRelief(route, current).elevation({ x: 1, y: 1 }), 0)
  assert.equal(routeRelief({ ...route, mapVersion: '1' }, current), undefined)
  assert.equal(routeRelief({ ...route, mapId: 'other' }, current), undefined)
  assert.notEqual(reliefKey(atlas), reliefKey({ ...atlas, version: '1' }))
  assert.notEqual(reliefKey(atlas), reliefKey({ ...atlas, revision: 'b' }))
})
