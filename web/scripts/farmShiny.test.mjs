import test from 'node:test'
import assert from 'node:assert/strict'
import { appendJobs, compile, farmPreferences, defaultFarmLoop, farmJobLoop, farmJobs, fromJob, groundDraft, playlistForExport, readChecked, readFarmLoop, row, valid } from '../src/workflowPlan.ts'
import { editorGroup, editorRoutes } from '../src/routes.ts'
import { sortedRoutes, restoreOrder, selectRoutes, reorderRoutes } from '../src/map/routeOrder.ts'
import { parseQueue } from '../src/queueMemory.ts'
import { FIGHT_LEASH_M } from '../src/farmShinyRange.ts'
import { readFileSync } from 'node:fs'

const plan = (...rows) => ({ id: 'plan', name: 'test', rows })
const lines = [
  { id: 'a1', name: 'A1', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'a2', name: 'A2', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'b1', name: 'B1', mapId: 'felis', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'x', name: 'preview', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: true, manualStart: false, purpose: 'farm_shiny' },
]
const farm = { lines, loop: { rounds: 3, multi: true, cooldownMin: 10 } }

test('normal party slots survive workflow and queue, without changing S batches or line defaults', () => {
  const party = { pull: 2, entry: 0, main: 1 }
  const loop = readFarmLoop(JSON.stringify({ ...farm.loop, party }))
  const mixed = [{ ...lines[0], purpose: 'farm_mixed', lineParty: { pull: 0, entry: 1 } }, lines[2]]
  const jobs = farmJobs(mixed, loop)
  assert.deepEqual(jobs[0].party, party)
  assert.ok(!('party' in jobs[1]))
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: mixed, loop }).jobs, jobs)
  assert.deepEqual(mixed[0].lineParty, { pull: 0, entry: 1 })
  assert.deepEqual(readFarmLoop('{"party":{"pull":0,"entry":4,"main":0}}').party, { pull: 0 })
  assert.deepEqual(readFarmLoop('{"party":{"pull":"2","entry":2.5,"main":null}}'), defaultFarmLoop)
})

test('playlist preview lists each packed route at first use across maps and batches', () => {
  const mixed = { ...lines[1], purpose: 'farm_mixed', lineParty: { main: 1 } }
  const ground = { ...lines[0], id: 'g', flight: false, purpose: 'patrol' }
  const library = [lines[2], lines[0], ground, mixed, lines[3]]
  const checked = [mixed, lines[2], lines[0], lines[3]]
  const workflow = plan({ ...row('patrol'), route: 'g' }, row('farm_shiny'), row('daily'),
    { ...row('farm'), route: 'g', sharedFarm: true, axis: ['Q'] }, { ...row('farm_shiny'), map: 'felis' })
  const loop = { ...farm.loop, party: { main: 2 }, settings: { scan: true } }
  const exported = playlistForExport(workflow, [], library, checked, loop)
  assert.deepEqual(exported.routes, [ground, mixed, lines[0], lines[2]])
  assert.deepEqual(exported.jobs.filter(j => j.lines).map(j => j.lines), [['a2', 'a1'], ['b1'], ['b1']])
  assert.ok(exported.jobs.every(j => !('party' in j) && !('farmSettings' in j)))
  assert.deepEqual(exported.jobs.find(j => j.plugin === 'farm').axis, ['Q'])
  assert.equal(exported.jobs[1].intervalSec, 600)
  const live = compile(workflow, [], '', library, { lines: checked, loop }).jobs
  assert.deepEqual(live[1].party, { main: 2 })
  assert.deepEqual(live[1].farmSettings, { scan: true })
  assert.throws(() => playlistForExport(workflow, [], lines, checked, loop), /wf.missingRoutes/)
})

test('farm checks keep rows in place and use the patrol list order for each map', () => {
  const rows = sortedRoutes([...lines, { ...lines[0], id: 'a3', name: 'A3', purpose: 'farm_mixed' }])
  const ids = rows.map(r => r.id)
  const jobs = selected => farmJobs(selected.map(id => rows.find(r => r.id === id)), farm.loop).map(job => job.lines)
  let checked = ['b1', 'a3']
  assert.deepEqual(restoreOrder(rows, [], checked), [])
  checked = selectRoutes(rows, checked, ['a1', 'x'], true)
  assert.deepEqual(jobs(checked), [['b1'], ['a1', 'a3']])
  assert.deepEqual(rows.map(r => r.id), ids)
  const moved = reorderRoutes(rows, checked, 'sprout-valley', ['a3', 'a1'])
  assert.deepEqual(jobs(moved.checked), [['b1'], ['a3', 'a1']])
  assert.deepEqual(restoreOrder(rows, [], moved.checked), moved.order)
  const saved = sortedRoutes(rows, moved.order)
  checked = selectRoutes(saved, moved.checked, ['a3'], false)
  checked = selectRoutes(saved, checked, ['a2', 'a3'], true)
  assert.deepEqual(jobs(checked), [['b1'], ['a3', 'a2', 'a1']])
  assert.deepEqual(restoreOrder(rows, moved.order, checked), moved.order)
  assert.deepEqual(jobs(reorderRoutes(saved, checked, 'sprout-valley', ids).checked), [['b1'], ['a1', 'a2', 'a3']])
})

test('the farm batch is the checked lines of its page, one batch per map', () => {
  const jobs = farmJobs(lines, farm.loop)
  assert.deepEqual(jobs.map(job => [job.lines, job.rounds, job.intervalSec]), [[['a1', 'a2'], 3, 600], [['b1'], 3, 600]])
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.routeId === ''))
  assert.deepEqual(farmJobs(lines, farm.loop, 'felis').map(job => job.lines), [['b1']])
  assert.deepEqual(farmJobs([], farm.loop), [])
})

test('zero rounds runs the batch without an end on its own and cannot sit in a workflow step', () => {
  const unbounded = { rounds: 0, multi: false, cooldownMin: 10 }
  assert.deepEqual(farmJobs(lines, unbounded).map(job => job.rounds), [0, 0])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])).jobs,
    [{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])
  assert.throws(() => compile(plan(row('farm_shiny')), [], '', [], { lines, loop: unbounded }), /wf.farmShinyUnbounded/)
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], { lines, loop: unbounded }).jobs
  assert.ok(workflow.every(job => job.rounds === 1))
})

test('the loop comes from the settings of the batch or, when the row says so, from the workflow', () => {
  assert.deepEqual(farmJobLoop(farm.loop, 'task'), { rounds: 3, intervalSec: 600 })
  assert.deepEqual(farmJobLoop({ ...farm.loop, multi: false }, 'task'), { rounds: 3, intervalSec: 0 })
  assert.deepEqual(farmJobLoop(farm.loop, 'workflow'), { rounds: 1, intervalSec: 0 })
})

test('a farm batch row in a workflow uses the settings of its page by default and the workflow when told to', () => {
  const jobs = compile(plan(row('farm_shiny')), [], '', [], farm).jobs
  assert.equal(jobs.length, 2)
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.rounds === 3 && job.intervalSec === 600))
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], farm).jobs
  assert.ok(workflow.every(job => job.rounds === 1 && job.intervalSec === undefined))
  assert.throws(() => compile(plan(row('farm_shiny')), [], '', [], { lines: [], loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  assert.throws(() => compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], { lines: lines.slice(0, 2), loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  // Only the lines of the map the row names are taken.
  assert.deepEqual(compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], farm).jobs.map(job => job.lines), [['b1']])
})

test('the loop source is kept with a saved plan and a plan without it stays valid', () => {
  const saved = { ...row('loop'), body: [{ ...row('farm_shiny'), loopSource: 'workflow' }] }
  assert.ok(valid({ plans: [plan(saved)], selected: 'plan' }))
  assert.ok(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'task' })], selected: 'plan' }))
  assert.equal(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'elsewhere' })], selected: 'plan' }), false)
  assert.equal(fromJob({ plugin: 'farm_shiny', routeId: '', lines: ['a1'], rounds: 2, intervalSec: 600, resume: false, category: 'daily' }).loopSource, 'task')
})

test('the farm batch survives the saved queue', () => {
  const job = farmJobs(lines, farm.loop)[0]
  assert.deepEqual(parseQueue(JSON.stringify([job])).jobs, [job])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, lines: [] }])).jobs, [])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, intervalSec: -1 }])).jobs, [])
})

test('the settings of the batch fall back to their defaults when the stored ones are unusable', () => {
  assert.deepEqual(readFarmLoop(null), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":-1,"multi":"yes","cooldownMin":5000}'), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":4,"multi":true,"cooldownMin":12.5}'), { rounds: 4, multi: true, cooldownMin: 12.5 })
  // Zero rounds is unbounded and survives.
  assert.deepEqual(readFarmLoop('{"rounds":0,"multi":true,"cooldownMin":12}'), { rounds: 0, multi: true, cooldownMin: 12 })
  assert.deepEqual(readChecked('["a","a","b"]'), ['a', 'b'])
  assert.deepEqual(readChecked('{broken'), [])
  assert.deepEqual(readChecked('[1]'), [])
})

test('the station pursuit radius matches the engine', () => {
  const engine = readFileSync(new URL('../../src/Games/AzurPromilia/Farm/FarmMath.cs', import.meta.url), 'utf8')
  const leash = engine.match(/MaxLeashM = (\d+)/)
  assert.ok(leash)
  assert.equal(FIGHT_LEASH_M, Number(leash[1]))
})

test('adding multiple maps to a workflow expands the checked lines exactly once', () => {
  const data = appendJobs({ selected: 'plan', plans: [plan()] }, farmJobs(lines, farm.loop))
  assert.equal(data.plans[0].rows.length, 1)
  assert.deepEqual(compile(data.plans[0], [], '', [], farm).jobs.map(j => j.lines), [['a1', 'a2'], ['b1']])
  const job = farmJobs(lines, farm.loop)[0]
  for (const invalid of [{ rounds: -1 }, { rounds: 1.5 }, { rounds: 1000 }, { lines: ['a1', 'a1'] }])
    assert.deepEqual(parseQueue(JSON.stringify([{ ...job, ...invalid }])).jobs, [])
})

test('editor separates legacy patrol, mixed drafts and native S on the current map', () => {
  const library = [lines[0], lines[2], { ...lines[1], purpose: undefined },
    { ...lines[3], purpose: 'farm_mixed', previewReason: null }]
  assert.deepEqual(editorRoutes(library, lines[0].mapId, 'shiny').map(r => r.id), ['x','a1'])
  assert.deepEqual(editorRoutes(library, lines[0].mapId, 'patrol').map(r => r.id), ['a2'])
  assert.deepEqual(library.map(line => editorGroup(line.purpose)), ['shiny','shiny','patrol','shiny'])
})

test('a legacy ground line with stations opens in the farm editor without changing its workflow purpose', () => {
  const ground = { id: 'g', mapId: 'felis', purpose: 'patrol', farmStations: true }
  const patrol = { ...ground, id: 'p', farmStations: false }
  assert.equal(editorGroup(ground.purpose, ground.farmStations), 'shiny')
  assert.deepEqual(editorRoutes([ground, patrol], 'felis', 'shiny'), [ground])
  assert.deepEqual(editorRoutes([ground, patrol], 'felis', 'patrol'), [patrol])
  assert.equal(ground.purpose, 'patrol')
})

test('shared farm settings apply to mixed batches and linked ground steps, without exporting personal settings', () => {
  const settings = { smart: false, axis: ['E','attack'], delay: 140, rotation: { use_q: false },
    scan: false, deathRetryCount: 0, pauseOnFind: true, shinyAxis: true, minimapScore: 0 }
  const loop = readFarmLoop(JSON.stringify({ ...farm.loop, settings, party: { main: 2 } }))
  const selected = [lines[0], { ...lines[1], purpose: 'farm_mixed', lineParty: { main: 1 } }, lines[2]]
  const jobs = farmJobs(selected, loop)
  assert.deepEqual(jobs[0].farmSettings, settings)
  assert.equal(jobs[0].party, undefined)
  assert.equal(jobs[1].farmSettings, undefined)
  assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
  const ground = fromJob({ plugin: 'farm', routeId: 'g', rounds: 1, resume: false, farmSettings: settings })
  assert.equal(ground.sharedFarm, true)
  assert.equal(ground.farmSettings, undefined)
  const workflow = plan(ground, { ...row('farm'), route: 'g' }, row('farm_shiny'))
  assert.deepEqual(compile(workflow, [], '', [], { lines: selected, loop }).jobs.map(j => j.farmSettings),
    [settings, undefined, settings, undefined])
  assert.deepEqual(readFarmLoop('{"settings":{"axis":[],"smart":true,"delay":-1,"minimapScore":2}}'), defaultFarmLoop)
})

test('find policy follows each map, workflow and queue without changing shared routes', () => {
  const selected = [{ ...lines[0], purpose: 'farm_mixed' }, lines[2]]
  for (const findAction of ['skip', 'pause', 'off']) {
    const loop = farmPreferences(readFarmLoop(JSON.stringify({ settings: { findAction, pauseOnFind: true } })))
    const jobs = farmJobs(selected, loop)
    assert.deepEqual(jobs.map(j => j.farmSettings.findAction), [findAction, findAction])
    assert.deepEqual(jobs[1].farmSettings, { findAction })
    assert.equal('pauseOnFind' in loop.settings, false)
    assert.deepEqual(parseQueue(JSON.stringify(jobs)).jobs, jobs)
    assert.deepEqual(compile(plan(row('farm_shiny')), [], '', [], { lines: selected, loop }).jobs, jobs)
    assert.ok(playlistForExport(plan(row('farm_shiny')), [], selected, selected, loop).jobs.every(j => !j.farmSettings))
  }
  for (const settings of [{ pauseOnFind: true }, { pauseOnFind: false }, { findAction: 'bad' }])
    assert.equal(farmPreferences(readFarmLoop(JSON.stringify({ settings }))).settings.findAction, 'skip')
})

test('ground defaults preserve authored rounds until explicitly overridden', () => {
  const defaults = { ...row('farm'), rounds: 3 }
  const preset = { smart: false, axis: ['R'], delay: 300, rounds: 5, deathRetryCount: 2 }
  assert.equal(groundDraft(defaults, preset).rounds, 5)
  assert.equal(groundDraft({ ...defaults, overrideRounds: true }, preset).rounds, 3)
  assert.equal(groundDraft(defaults, preset).deathRetryCount, 2)
  assert.equal(preset.rounds, 5)
})

test('farm settings migrate slots and reset skill and combat preferences independently', () => {
  const loop = farmPreferences({ ...defaultFarmLoop, party: { pull: 0, entry: 3, main: 2 } })
  assert.equal(loop.settings.rotation.smart_mash_main_char, 2)
  assert.equal(loop.settings.rotation.ranged_pull_char, 0)
  assert.equal(loop.settings.findAction, 'skip')
  loop.settings.findAction = 'pause'
  assert.equal(farmPreferences(readFarmLoop(JSON.stringify(loop))).settings.findAction, 'pause')
  assert.equal(farmPreferences(loop, 'general').settings.findAction, 'skip')
  loop.settings.shinyAxis = true
  loop.settings.scan = true
  const fresh = farmPreferences(loop, 'axis').settings
  assert.equal(fresh.scan, true)
  assert.equal(fresh.findAction, 'pause')
  assert.equal(fresh.shinyAxis, false)
  assert.deepEqual(fresh.rotation, farmPreferences(defaultFarmLoop).settings.rotation)
  assert.deepEqual(fresh.rotation.smart_mash_chars, [1])
  assert.equal(fresh.rotation.smart_mash_main_char, 1)
  assert.equal(fresh.rotation.ranged_pull_char, 1)
  assert.equal(fresh.rotation.ranged_pull_next_char, 1)
  assert.equal(fresh.rotation.smart_mash_main_s, 24)
  assert.equal(fresh.rotation.smart_mash_sub_s, 5)
  assert.equal(fresh.rotation.low_hp_switch, false)
  assert.equal(fresh.rotation.ring_action, 'off')
  const legacy = { ...loop, settings: { ...fresh, rotation: { dodge_ring: true } } }
  const updated = farmPreferences(legacy)
  assert.equal(updated.settings.rotation.ring_action, 'dodge')
  assert.equal('dodge_ring' in updated.settings.rotation, false)
  updated.settings.rotation.ring_action = 'guard'
  const guarded = farmPreferences(readFarmLoop(JSON.stringify(updated)))
  assert.equal(guarded.settings.rotation.ring_action, 'guard')
  assert.equal(farmPreferences(guarded, 'axis').settings.rotation.ring_action, 'off')
  const reset = farmPreferences(loop, 'general')
  assert.equal(reset.settings.rotation.ranged_pull_char, 0)
  assert.equal(reset.settings.shinyAxis, true)
  assert.equal(reset.settings.scan, false)
  assert.equal(reset.settings.rotation.smart_mash_main_char, 2)
  assert.deepEqual(farmPreferences(readFarmLoop(JSON.stringify(reset))).settings.rotation, reset.settings.rotation)
})

test('partial saved profiles fill missing slot defaults and keep explicit disabled switches', () => {
  const saved = { smart: true, delay: 140, rotation: { smart_mash_main_char: 2, ranged_pull_char: 0 } }
  const { rotation } = farmPreferences({ ...defaultFarmLoop, settings: saved }).settings
  assert.deepEqual(rotation.smart_mash_chars, [2])
  assert.equal(rotation.smart_mash_sub_s, 5)
  assert.equal(rotation.ranged_pull_char, 0)
  assert.equal(rotation.ranged_pull_next_char, 1)
})
