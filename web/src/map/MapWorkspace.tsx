import { useFoundEvents } from '../FarmShinyRecords'
import { TerrainMap } from './TerrainMap'
import History from '../History'
import { FarmPanel } from './FarmPanel'
import { useEffect, useState } from 'react'
import { useRunningMap, useRunningRoute } from '../bridge'
import type { Atlas, Route, Summary, Point } from '../model'
import { PatrolPanel } from './PatrolPanel'
import { report, ViewBoundary } from '../ui'
import { useWorkspace } from '../workspace'
import { EditorDialog, EditorPanel } from './EditorPanel'
import { routesFor } from '../routes'
import { MapCanvas } from './MapCanvas'
import { useEditor } from './useEditor'
import { readRoute, usePlan } from './usePlan'
import './workspace.css'

export default function MapWorkspace({ visible }: { visible: boolean }) {
  const { home, page, historyTab, historyTarget, selected, highlight, patrol } = useWorkspace()
  const shiny = page === 'farm_shiny'
  const records = useFoundEvents(visible && shiny)
  const running = useRunningRoute()
  const liveMap = useRunningMap()
  const [view, setView] = useState<{ row: Summary; route: Route }>()
  const [station, locateStation] = useState<Point>()
  const [hovered, hover] = useState('')
  const [panelOpen, setPanelOpen] = useState(true)
  const editing = page === 'editor'
  const ed = useEditor(editing)
  const reviewing = page === 'history' && historyTab === 'history'
  const [review, setReview] = useState<{ map?: string; slot?: number }>({})
  const focus = reviewing ? highlight?.row : undefined
  const requested = reviewing
    ? review.map || focus?.mapId || home?.routes.find(row => row.id === focus?.routeId)?.mapId
    : !editing ? liveMap || home?.routes.find(row => row.id === running)?.mapId : undefined
  const [retained, retain] = useState<Atlas>()
  const target = home?.atlases?.find(a => a.id === requested) ?? home?.atlas
  // 隐藏工作区或等待记录列表时，不抢先换回当前任务的底图。
  const atlas = !visible || (reviewing && !focus && !review.map) ? retained ?? target : target
  useEffect(() => { if (visible && atlas) retain(atlas) }, [visible, atlas])
  const routeId = reviewing ? '' : running || selected
  const candidates = shiny || (!running && (page === 'farm' || page === 'map'))
    ? routesFor(home?.routes, shiny ? 'farm_shiny' : page === 'farm' ? 'farm' : 'patrol', atlas?.id) : home?.routes
  const summary = candidates?.find(row => row.id === routeId && row.mapId === atlas?.id)
  const route = editing ? ed.route : summary && view?.row === summary ? view.route : undefined
  const preview = usePlan(shiny || editing && ed.invalidPoint >= 0 ? undefined : route, atlas?.revision,
    editing ? undefined : summary, editing ? ed.zoneBase : undefined)
  const hidden = page === 'map' && (patrol.hidden.includes(routeId) ||
    (!running && patrol.previewId !== routeId && !patrol.checked.some(row => row.id === routeId)))

  useEffect(() => {
    if (!summary || editing || !visible) return
    let live = true
    readRoute(summary).then(data => {
      if (live) setView({ row: summary, route: data })
    }, err => { if (live) { setView(undefined); report(err) } })
    return () => { live = false }
  }, [summary, editing, visible])

  return <TerrainMap atlas={atlas}><div className={'map-workspace' + (editing ? '' : ' patrol-view') + (reviewing || panelOpen ? '' : ' panel-collapsed')}>
    <ViewBoundary>
      <MapCanvas station={station} key={atlas?.id + '/' + atlas?.revision} atlas={atlas} visible={visible} reviewing={reviewing}
        reviewMap={id => setReview({ map: id })} ed={editing ? ed : undefined}
        route={hidden || shiny ? undefined : route} preview={preview} records={records}
        hovered={page === 'map' && panelOpen ? hovered : ''}
        panelOpen={panelOpen} onTogglePanel={() => setPanelOpen(open => !open)} />
    </ViewBoundary>
    {reviewing ? <History key={historyTarget.group} review={review} setReview={setReview} /> : editing ? <>
      <EditorPanel ed={ed} preview={preview} />
      <EditorDialog ed={ed} />
    </> : page === 'farm' || shiny ? <FarmPanel locate={p => locateStation({ x: p.x, y: p.y })} records={records} atlas={atlas} route={route}/> : <PatrolPanel hover={hover} atlas={atlas} preview={preview} routeId={summary?.id ?? ''} />}
  </div></TerrainMap>
}
