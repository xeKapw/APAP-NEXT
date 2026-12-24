import test from 'node:test'
import assert from 'node:assert/strict'
import { departures, setDeparture, currentDeparture } from '../src/map/departures.ts'

const tp = {id:'node', label:'node', x:7, y:8,teleportable:true}

test('boss landings from the map take priority over duplicate route origins and never become regular nodes',()=>{
  const boss = {...tp,kind:'boss',id:'b',landing:{x:27,y:24},landingAltitude:166}
  const items = departures([boss,{...boss,id:'missing',landing:undefined},{...boss,id:'minor',teleportable:false}],
    [{mapId:'felis',mapVersion:'1',bossStart:{x:28,y:24,bossName:'old',teleport:{x:7,y:8}}}], 'felis','1')
  assert.equal(items.length,1)
  const first = setDeparture({farmVersion:1,points:[]},items[0]).points[0]
  assert.deepEqual([first.x,first.y,first.height,first.bossName,first.bossLocale],[27,24,166,'node','zh-CN'])
  assert.deepEqual(first.teleport,{x:7,y:8})
})

test('XYZ launch uses landing height once and leaves later targets unchanged', () => {
  const [entry] = departures([{...tp,landing:{x:10,y:20},landingAltitude:288.9}],[])
  const route = {spatialVersion:1,flight:true,points:[]}
  const first = setDeparture(route,entry).points[0]
  assert.deepEqual(first.vertical,{z:294.6,tolerance:1})
  const custom = {...first,x:10.000001,vertical:{z:320,tolerance:2}}
  const tail = [{kind:'pass',x:30,y:20,vertical:{z:307.04,tolerance:1}},
    {kind:'pass',x:40,y:25,vertical:{aboveGround:20,tolerance:1}}]
  const edited = {...route,points:[custom,...tail]}
  assert.deepEqual(setDeparture(edited,entry).points[0].vertical,custom.vertical)
  const moved = setDeparture(edited,{...entry,pin:{x:99,y:99},landing:{x:90,y:95},landingAltitude:120})
  assert.deepEqual(moved.points[0].vertical,{z:125.7,tolerance:2})
  assert.deepEqual(moved.points.slice(1),tail)
})
const origin = {x:25,y:10,teleport:{x:19,y:9},bossName:'boss',bossLocale:'zh-CN'}
const row = {mapId:'felis',mapVersion:'1',id:'boss-a',bossStart:origin}
const starts = departures([tp,{...tp,teleportable:false}], [row,{...row,mapId:'other'},{...row,mapVersion:'2'}], 'felis','1')

test('normal TP keeps the map pin and starts on the landing surface',()=>{
  const [entry] = departures([{...tp,landing:{x:10,y:20},landingAltitude:105}],[])
  const point = setDeparture({points:[]}, entry).points[0]
  assert.deepEqual(point.teleport,{x:7,y:8})
  assert.deepEqual([point.x,point.y,point.height],[10,20,105])
  const takeoff = setDeparture({flight:true,points:[]}, entry).points[0]
  assert.deepEqual([takeoff.x,takeoff.y,takeoff.height],[10,20,null])
})

test('departure choices are restricted to this map and calibration',()=>{
  assert.equal(starts.length,2)
  assert.equal(departures([], [row],'felis','2').length,0)
  const point = setDeparture({points:[]},starts[1]).points[0]
  assert.deepEqual(point.teleport,origin.teleport)
  assert.deepEqual([point.x,point.y],[25,10])
  assert.equal(currentDeparture(starts, point.teleport).label, 'boss')
})

test('switching start never consumes a station or adds duplicate pins',()=>{
  const station = {x:7,y:8,station:{seconds:30},kind:'stop'}
  const first = setDeparture({points:[station]},starts[1])
  const next = setDeparture(first,starts[0])
  assert.equal(next.points.length,2)
  assert.equal(next.points[0].bossName,null)
  assert.equal(next.points[0].bossLocale,null)
  assert.equal(next.points[1].station.seconds,30)
  assert.equal(setDeparture({points:[{x:7,y:8,kind:'stop'}]}, starts[0]).points.length,1)
})

test('a flight keeps one takeoff and the original vertical command',()=>{
  const route = setDeparture({flight:true,points:[{kind:'takeoff',x:3,y:3,altitudeSeconds:4}]},starts[0])
  assert.deepEqual(route.points.map(p=>[p.kind,p.travel,p.altitudeSeconds]),[['takeoff','ground',4],['pass','air',0]])
})

test('mixed departures keep a stable id without copying the station or its pin', () => {
  const station = {...origin, pointId:'station', kind:'stop', station:{seconds:30}}
  const route = setDeparture({farmVersion:1, points:[station]}, starts[0])
  const next = setDeparture(route, starts[1])
  assert.ok(route.points[0].pointId)
  assert.equal(next.points[0].pointId, route.points[0].pointId)
  assert.equal(next.points[1].pointId, 'station')
  assert.equal(next.points.filter(p => p.teleport).length, 1)
  assert.equal(next.points[1].station.seconds, 30)
})

test('moving an XYZ departure clears only absolute altitude and retains a single takeoff', () => {
  const first = {kind:'takeoff', x:1, y:2, vertical:{z:99,tolerance:2}}
  const route = {spatialVersion:1, flight:true, points:[first]}
  const moved = setDeparture(route, starts[0])
  assert.equal(moved.points.length, 1)
  assert.equal(moved.points[0].vertical, null)
  const relative = {aboveGround:20,tolerance:2}
  const next = setDeparture({...route,points:[{...first,vertical:relative}]}, starts[0])
  assert.deepEqual(next.points[0].vertical, relative)
})
