export type Point = { x: number; y: number; z?: number | null }
export type TrackPoint = Point & { pulse?: boolean }
export type PointKind = 'stop' | 'pass' | 'interact' | 'takeoff' | 'land'
export type Waypoint = Point & {
  station?: {
    seconds:number; soft:number; hard:number; mode?:string; inner?:Point[]; outer?:Point[]; sweep?:Point[]; laps?:number
    bossCampKills?:number; bossRespawnS?:number; bossDailyLimit?:number
  } | null
  kind: PointKind
  radius: number
  layer: number
  travel: 'ground' | 'air'
  interaction: string
  teleport?: Point | null
  bossName?: string | null
  bossLocale?: string | null
  height?: number | null
  altitudeSeconds?: number
  altitudeMode?: 'stop' | 'smooth'
}
export type Route = {
  id: string
  baseHash?: string
  name: string
  mapId: string
  mapVersion: string
  revision: number
  points: Waypoint[]
  fences: Point[][]
  roads: Point[][]
  loop: boolean
  flight?: boolean
  previewOnly?: boolean
  farmOptions?: { smart: boolean; axis?: string[]; delay: number; deathRetryCount: number; rounds: number }
}
export type ConvertedLine = {
  name: string; mapId: string; folder: string; farm: boolean; notes: string[]
  route?: Route; approach?: Route; error?: string
}
export type Summary = Pick<Route, 'id' | 'name' | 'mapId' | 'mapVersion' | 'revision'> & {
  source: 'local' | 'builtin' | 'workshop'
  pointCount: number
  flight: boolean
  previewOnly: boolean
  manualStart: boolean
}
export type Atlas = {
  id: string
  version: string
  revision: string
  width: number
  height: number
  metersPerPixel: number
  hasImage: boolean
}
export type Plan = {
  legs: { from: number; to: number; path: Point[]; gap: boolean; layer: number; travel: string }[]
  distance: number
}
export type Channel = 'sendInput' | 'postMessage'
export type DeviceOptions = {
  windowId: number
  processName: string
  capture: 'auto' | 'wgc' | 'dxgi' | 'gdi' | 'printWindow'
  input: Record<'keyboard' | 'click' | 'drag' | 'scroll' | 'turn', Channel>
  stopKey: string
}
export type OcrEngine = 'windows' | 'hybrid' | 'onnx'
export type Settings = {
  device: DeviceOptions
  gameLocale: string
  uiLocale: string
  ocrEngine: OcrEngine
  bindings: Record<string, string>
  developer: boolean
  autoRestart: boolean
  gameExe: string
  catalogUrl: string
  turnPixelsPerDegree: number
  miniPixelsPerMeter: number
  moveMetersPerSecond: number
  showPreview: boolean
  autoElevate: boolean
  excludeFirstCore: boolean
  gamePriority: 'original' | 'idle' | 'belowNormal' | 'normal' | 'aboveNormal' | 'high'
  routeRetries: number
  reviewMeters: number
  switchParty: boolean
  switchSeconds: number
  partyKeys: string
}
export type Job = {
  smart?: boolean; soft?: number; hard?: number; collect?: boolean; fightSeconds?: number; axis?: string[]; delay?: number; cooldown?: number; dwell?: number
  deathRetryCount?: number
  plugin: 'farm' | 'patrol' | 'rewards' | 'mill' | 'hatch' | 'harvest' | 'smelt'
  orders?: { recipe: number; quantity: number }[]
  recipe?: number
  recipes?: number[]
  preferHighQuality?: boolean
  loop?: boolean
  rescan?: boolean
  autoVisit?: boolean
  intervalSec?: number
  quantity?: number
  routeId: string
  rounds: number
  resume: boolean
  category: 'daily' | 'mail'
}
export type Plugin = { outputs?: { key: string; type: string }[]; id: string; nameKey: string; version: string }
export type ExploreOptions = { locate: boolean; scan: boolean; rotate: boolean }
export type OverlayOptions = {
  miniLayers?: string[]; largeLayers?: string[]; speciesSlots?: string[]; showAllSpecies: boolean; hideCollected?: boolean
  planned: boolean; trail: boolean; largeSpecial?: boolean; largeEgg?: boolean; trackedLayers?: string[]
  enabled: boolean; mini: boolean; large: boolean; locked: boolean; special: boolean; egg: boolean
  size: number; range: number; opacity: number; icon: number
}
export type Snapshot = {
  overlayOptions?: OverlayOptions
  wiki?: { version: string; updated: string; count: number; done: number }
  overlayStatus?: string
  screenshot?: { sequence: number; file?: string; error?: string }
  screenshotKeyReady?: boolean
  learnedTurn?: number
  flightSpeed?: number | null
  explore?: ExploreOptions
  coverage?: Point[]
  workflow?: import('./workflowPlan').FlowProgress | null
  hatchVisit?: string | null
  nests?: { number: number; seconds: number[]; ends?: string | null; visit: string }[]
  mapId?: string
  runId: number
  state: 'idle' | 'running' | 'paused' | 'stopped' | 'done' | 'failed'
  plugin: string
  routeId: string
  routeName: string
  goalIndex: number
  goalCount: number
  completedActions?: number
  remainingSeconds?: number
  round: number
  rounds: number
  queue: Job[]
  status: string
  page: string
  overlay: string
  frameAgeMs: number
  device: {
    windowId: number
    capture: string
    state: string
    width: number
    height: number
    foreground: boolean
    hotkeyReady: boolean
    fps: number
    inputErrors: number
    heldCount: number
  }
  pose?: Point | null
  poseMs: number
  mounted: boolean
  flying: boolean
  headingDeg?: number | null
  cameraDeg?: number | null
  confidence: number
  measured: TrackPoint[]
  measuredCount: number
  prediction: Point[]
  rejoin: Point[]
  target?: Point | null
  logs: { time: string; key: string; detail: string }[]
  preview?: string | null
}
export type Cycles = Record<string, 'reward.received' | 'reward.none'>
export type Home = {
  cycles: Cycles
  settings: Settings
  atlas: Atlas
  atlases: Atlas[]
  preferredRoute?: string
  routes: Summary[]
  plugins: Plugin[]
  snapshot: Snapshot
  version: string
  dataRoot: string
}
export type WindowItem = {
  windowId: number
  title: string
  processName: string
  width: number
  height: number
}
export type HistoryGroup = 'patrol' | 'farm' | 'other'
export type PlannedJob = { index: number; name: string; routeId: string; mapId: string; rounds: number }
export type Attempt = { index: number; round: number; retry: number; run: HistoryRow }
export type Batch = { id: number; time: string; closed: number; legacy: boolean; jobs: PlannedJob[]; attempts: Attempt[] }
export type SavedPlan = { route: Route; plan: Plan }
export type HistoryRow = {
  completedActions?: number
  reason?: string
  id: number
  routeId?: string
  mapId?: string
  time: string
  plugin: string
  routeName: string
  status: string
  goalIndex: number
  goalCount: number
  durationMs: number
}
export type HabitatMatch = {
  habitat?: (Point & { id: string; label: string; distance: number }) | null
  association?: 'matched' | 'ambiguous' | 'occupied' | 'far' | 'unavailable' | 'unverified' | 'boss' | null
}
export type ReviewState = '' | 'falsePositive' | 'caught'
export type Discovery = HabitatMatch & {
  farm?: boolean
  encounter?: boolean
  unlocated?: boolean
  review?: ReviewState
  id: number
  time: string
  kind: string
  position: Point
  mapId: string
  source: string
  detail: string
  counts?: { key: string; mini: number; world: number; reviewed: boolean }
}
export type Work = {
  id: string
  version: string
  title: string
  author: string
  type: string
  locale: string
  mapId: string
  hash: string
  source: string
  installed: string[]
  active: string
  blocked: string[]
  available: boolean
  remoteVersion: string
  remoteHash: string
  remoteType: string
  description: string
}
type PageQuery = { page: number; size: number }
export type PageResult<T> = { total: number; items: T[] }
export type TrackPage = { points: TrackPoint[]; before?: number | null }
type Calibration = Pick<Atlas, 'version' | 'metersPerPixel'>
type ById = { id: string }
type Version = ById & { version: string }

export type CursorItem = { id: string; no: string; name: string; variants: string[] }
export interface Commands {
  cursorCatalog: [{ refresh: boolean }, { items: CursorItem[]; offline: boolean }]
  init: [void, Home]
  cycles: [void, Cycles]
  windows: [void, WindowItem[]]
  settings: [{ settings: Settings }, Settings]
  chooseExe: [void, string | null]
  chooseMap: [Calibration, Atlas | null]
  downloadMap: [{ id: string; source: string }, boolean]
  mapProgress: [void, { phase: string; count: number } | null]
  cancelMap: [void, boolean]
  selectMap: [ById, Pick<Home, 'atlas' | 'atlases' | 'routes' | 'preferredRoute'>]
  calibrate: [Calibration, Atlas]
  routes: [void, Summary[]]
  route: [ById, Route]
  saveRoute: [{ route: Route; asCopy: boolean }, Route]
  deleteRoute: [ById & { baseHash?: string }, boolean]
  preview: [{ route: Route; background?: boolean }, Plan]
  convertRoutes: [{ source: string; mapId: string }, ConvertedLine[]]
  importRoute: [void, Route | null]
  exportRoute: [ById, string | null]
  exportWorkflow: [import('./workflowPlan').WorkflowFile, string | null]
  exportPlaylist: [{ jobs: Job[] }, string | null]
  start: [{ jobs: Job[]; workflow?: import('./workflowPlan').Schedule }, Snapshot]
  explore: [{ mapId: string; mode: ExploreOptions }, Snapshot]
  mapOverlay: [OverlayOptions & { reset?: boolean }, Snapshot]
  updateWiki: [void, Snapshot]
  wikiSpecies: [void, string[]]
  pause: [void, Snapshot]
  resume: [void, Snapshot]
  stop: [void, Snapshot]
  ping: [void, Snapshot]
  flowLogs: [{ id: string; page: number }, import('./workflowPlan').ModuleLog[]]
  batches: [PageQuery & { plugin: HistoryGroup }, PageResult<Batch>]
  batchPlan: [{ id: number; slot: number }, SavedPlan | null]
  history: [PageQuery & { plugin?: HistoryGroup }, PageResult<HistoryRow>]
  resetTurn: [void, Snapshot]
  lastPatrol: [void, HistoryRow | null]
  discoveries: [PageQuery, PageResult<Discovery>]
  track: [{ id: number; before?: number; through?: number }, TrackPage]
  mark: [{ position: Point; detail: string; mapId: string }, Discovery]
  reviewDiscovery: [{ id: number; mapId: string; state: ReviewState }, boolean]
  deleteMark: [{ id: number }, boolean]
  workshop: [{ refresh: boolean }, Work[]]
  playlist: [ById, Job[]]
  install: [ById, Work[]]
  activate: [Version, Work[]]
  unsubscribe: [ById, Work[]]
  rollback: [ById, Work[]]
  importPack: [{ folder: boolean }, Work[] | null]
  exportPack: [Version, string | null]
  diagnostics: [{ images: number }, string | null]
  openData: [void, boolean]
  watchPreview: [{ visible: boolean }, boolean]
  screenshot: [void, boolean]
  copyScreenshot: [void, boolean]
  openScreenshots: [void, boolean]
}
