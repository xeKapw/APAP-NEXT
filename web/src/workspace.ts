import { createContext, useContext, useEffect, useRef, useState } from 'react'
import { desktop, receive, request } from './bridge'
import type { Atlas, Discovery, HistoryGroup, HistoryRow, Home, Job, ReviewState, Settings, Summary, TrackPage, SavedPlan } from './model'
import { message, t } from './text'
import { notify, report } from './ui'
import { usePatrol, useToday } from './map/usePatrol'
import { initialPlans, savePlans } from './workflowMemory'
import { appendJobs, type Library } from './workflowPlan'

export type Page = 'farm' | 'dailyChests' | 'tools' | 'plugins' | 'home' | 'map' | 'editor' | 'workflow' | 'history' | 'workshop' | 'settings' | 'diagnostics'
export type Preferences = 'device' | 'keys' | 'map' | 'general'
export type HistoryTab = 'history' | 'discoveries'
export type Highlight = { row: Pick<HistoryRow, "mapId" | "routeId"> & { emptyMap?: boolean }; track: TrackPage[]; plans: SavedPlan[]; loaded: boolean }
type DiscoveryTarget = { group?: 'patrol' | 'farm'; mapId?: string; mark?: Discovery }

function preferred(routes: Home['routes'], mapId: string, ...ids: (string | undefined)[]) {
  const local = routes.filter(row => row.mapId === mapId)
  return ids.find(id => local.some(row => row.id === id)) ?? local[0]?.id ?? ''
}

export function useWorkspaceState() {
  const [page, setPage] = useState<Page>('home')
  const [home, setHome] = useState<Home>()
  const [failure, setFailure] = useState('')
  const [attempt, retry] = useState(0)
  const [tab, setTab] = useState<Preferences>('device')
  const [settingsEdits, setSettingsEdits] = useState<Partial<Settings>>()
  const [savingSettings, setSavingSettings] = useState(false)
  const [historyTab, setHistoryTab] = useState<HistoryTab>('history')
  const [discoveryTarget, setDiscoveryTarget] = useState<DiscoveryTarget>({})
  const [allDates, setAllDates] = useState(false)
  const [selected, setSelected] = useState('')
  const [starting, setStarting] = useState(false)
  const [historyTarget, setHistoryTarget] = useState<{ group: HistoryGroup; id?: number }>({ group: 'patrol' })
  const [highlight, setHighlight] = useState<Highlight>()
  const [editRequest, setEditRequest] = useState<{ id: string }>()
  const [mapDialog, showMapDialog] = useState<'import' | 'calibrate' | 'download'>()
  const [draftChanged, setDraftChanged] = useState(false)
  const switchBusy = useRef(false)
  const [switchingMap, setSwitchingMap] = useState(false)
  const [markRevision, refreshMarks] = useState(0)
  const previous = useRef(new Map<string, string>())
  const patrol = usePatrol(home)
  const today = useToday(!!home && (page === 'home' || page === 'map' || page === 'farm' || (page === 'history' && historyTab === 'discoveries')), markRevision,
    page === 'history' && historyTab === 'discoveries' && allDates)

  useEffect(() => {
    if (!desktop) return
    let live = true
    setFailure('')
    request('init').then(data => {
      if (!live) return
      receive(data.snapshot)
      setHome(data)
      setSelected(preferred(data.routes, data.atlas.id, data.snapshot.routeId, data.preferredRoute))
    }, err => { if (live) setFailure(message(err)) })
    return () => { live = false }
  }, [attempt])

  const scrollToAtlas = useRef(false)
  const configure = (view: Preferences | 'atlas') => {
    scrollToAtlas.current = view === 'atlas'
    setTab(view === 'atlas' ? 'map' : view)
    go('settings')
  }
  function showDiscoveries(mapId?: string, mark?: Discovery) {
    setDiscoveryTarget({ mapId, mark, group: (mark ? mark.farm : page === 'farm') ? 'farm' : 'patrol' })
    setAllDates(!!mark && Date.parse(mark.time) < new Date().setHours(0, 0, 0, 0))
    setHistoryTab('discoveries')
    setHighlight(undefined)
    go('history')
  }
  function inspect({ discovery }: { discovery: Discovery }) {
    refreshMarks(n => n + 1)
    showDiscoveries(discovery.mapId, discovery)
  }
  const edit = (id: string) => { setEditRequest({ id }); go('editor') }
  async function refreshRoutes(routeId?: string) {
    const routes = await request('routes')
    setHome(prev => prev && { ...prev, routes })
    if (home) setSelected(id => preferred(routes, home.atlas.id, routeId, id, home.preferredRoute))
  }
  async function refreshLibrary() {
    // 工坊更新可能同时更换底图与路线。保留设置草稿，不重放旧的运行快照。
    const { atlas, atlases, routes, preferredRoute } = await request('init')
    setHome(prev => prev && { ...prev, atlas, atlases, routes, preferredRoute })
    setSelected(id => preferred(routes, atlas.id, id, preferredRoute))
  }
  async function selectMap(id: string) {
    if (!home || switchBusy.current) return
    if (home.atlas.id === id) return
    if (draftChanged) throw new Error('atlas.unsaved')
    switchBusy.current = true
    setSwitchingMap(true)
    try {
      const next = await request('selectMap', { id })
      previous.current.set(home.atlas.id, selected)
      setHome(prev => prev && { ...prev, ...next })
      setSelected(preferred(next.routes, next.atlas.id, previous.current.get(id), next.preferredRoute))
      setEditRequest(undefined)
    } finally {
      setSwitchingMap(false)
      switchBusy.current = false
    }
  }
  async function focusRoute(row: Summary, reveal = true) {
    if (switchBusy.current || !home) return
    if (home.atlas.id !== row.mapId) await selectMap(row.mapId)
    setSelected(row.id)
    patrol.preview(row.id)
    if (reveal && patrol.hidden.includes(row.id)) patrol.visibility(row.id)
    go('map')
  }
  function setAtlas(atlas: Atlas) {
    setHome(prev => prev && { ...prev, atlas, atlases: [...(prev.atlases ?? []).filter(item => item.id !== atlas.id), atlas] })
  }
  async function saveSettings(settings: Settings, commitDraft = false) {
    setSavingSettings(true)
    try {
      const updated = await request('settings', { settings })
      setHome(prev => prev && { ...prev, settings: updated })
      if (commitDraft) setSettingsEdits(current => current === settingsEdits ? undefined : current)
    } finally { setSavingSettings(false) }
  }
  // Save synchronously on edits only. Async workshop imports append to the latest plan.
  const [pluginFocus, setPluginFocus] = useState('')
  const [disabledPlugins, setDisabled] = useState<string[]>(() => {
    try { return (localStorage.getItem('apap.disabledPlugins') || '').split(',').filter(Boolean) }
    catch { return [] }
  })
  function go(next: Page) {
    if (next !== 'history') setHighlight(undefined)
    setPage(disabledPlugins.includes(next === 'map' ? 'patrol' : next) ? 'plugins' : next)
  }
  function togglePlugin(kind: string) {
    const next = disabledPlugins.includes(kind) ? disabledPlugins.filter(k => k !== kind) : [...disabledPlugins, kind]
    setDisabled(next)
    try { localStorage.setItem('apap.disabledPlugins', next.join(',')) } catch { /* Session only */ }
  }
  const [workflowLibrary, saveLibrary] = useState(initialPlans)
  const latestLibrary = useRef(workflowLibrary)
  function storePlans(data: Library) {
    let issue = latestLibrary.current.issue
    if (issue !== 'queue.readError') {
      try { savePlans(data); issue = '' }
      catch { issue = 'queue.writeError' }
    }
    latestLibrary.current = { data, issue }
    saveLibrary(latestLibrary.current)
    return issue
  }
  function enqueue(jobs: Job[]) {
    if (!jobs.length) return false
    const next = appendJobs(latestLibrary.current.data, jobs)
    const issue = storePlans(next)
    if (issue) report(new Error(issue))
    else notify(t(jobs.some(j => j.loop) ? 'wf.singleOnly' : 'wf.appended', { n: jobs.length }))
    return true
  }
  async function start(jobs: Job[], workflow?: import('./workflowPlan').Schedule) {
    if (jobs.some(job => disabledPlugins.includes(job.plugin === 'rewards' ? job.category : job.plugin))) {
      go('plugins')
      return
    }
    if (starting) return
    setStarting(true)
    try {
      receive(await request('start', { jobs, workflow }))
      if (!workflow) go(jobs[0]?.plugin === 'farm' ? 'farm' : 'map')
    } finally {
      setStarting(false)
    }
  }
  function setHistory(tab: HistoryTab, group?: HistoryGroup, id?: number) {
    if (page === 'history' && historyTab === tab && !group) return
    if (tab === 'discoveries') return showDiscoveries()
    setHistoryTarget({ group: group ?? (page === 'farm' ? 'farm' : 'patrol'), id })
    setHighlight(undefined)
    setHistoryTab(tab)
    go('history')
  }
  async function reviewDiscovery(item: Discovery, state: ReviewState) {
    if (!await request('reviewDiscovery', { id: item.id, mapId: item.mapId, state }))
      throw new Error('find.reviewFailed')
    refreshMarks(n => n + 1)
  }
  async function deleteMark(id: number): Promise<boolean> {
    const removed = await request('deleteMark', { id })
    if (removed) refreshMarks(n => n + 1)
    return removed
  }
  return {
    page, go, tab, setTab, configure, scrollToAtlas, historyTab, setHistory, home, patrol, today, failure, retry: () => retry(n => n + 1),
    settingsEdits, setSettingsEdits, savingSettings, saveSettings,
    discoveryTarget, showDiscoveries, allDates, setAllDates,
    selected, setSelected, focusRoute, refreshRoutes, refreshLibrary, setAtlas, selectMap, switchingMap, disabledPlugins, togglePlugin, pluginFocus, setPluginFocus, workflowLibrary, storePlans, enqueue, start, starting, markRevision, deleteMark, reviewDiscovery,
    historyTarget, highlight, setHighlight, inspect, editRequest, edit,
    clearEdit: () => setEditRequest(undefined), mapDialog, showMapDialog, draftChanged, setDraftChanged,
  }
}
export const Workspace = createContext<ReturnType<typeof useWorkspaceState> | null>(null)
export function useWorkspace() {
  const workspace = useContext(Workspace)
  if (!workspace) throw new Error('shell.viewFailed')
  return workspace
}
export function emergencyStop() {
  void request('stop').then(receive, report)
}
