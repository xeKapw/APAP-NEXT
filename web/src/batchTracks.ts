import { useEffect, useState } from 'react'
import { desktop, request } from './bridge'
import type { TrackPoint } from './model'

type Segment = { id: number; points: TrackPoint[] }
export async function readTrack(id: number, signal: AbortSignal): Promise<Segment> {
  const chunks: TrackPoint[][] = []
  let before: number | undefined
  do {
    signal.throwIfAborted()
    const part = await request('track', { id, before })
    chunks.push(part.points)
    before = part.before ?? undefined
  } while (before != null)
  return { id, points: chunks.reverse().flat() }
}

// Only immutable, completed runs are reused. Live samples arrive over the snapshot channel.
export function useBatchTracks(plugin: 'patrol' | 'farm' | 'farm_shiny', mapId: string, live: number, last?: number) {
  const [saved, save] = useState<{ plugin: string; mapId: string; batch: number; tracks: Segment[] }>()
  useEffect(() => {
    if (!desktop) return
    const controller = new AbortController()
    const { signal } = controller
    let timer: ReturnType<typeof setTimeout>
    async function load(retries = 3) {
      const batch = (await request('batches', { page: 1, size: 1, plugin })).items[0]
      if (signal.aborted || !batch) return
      if (live && !batch.attempts.some(a => a.run.id === live)) {
        if (batch.id !== saved?.batch) save(undefined)
        if (retries) timer = setTimeout(() => { void load(retries - 1).catch(() => {}) }, 450)
        return
      }
      if (!live && last && batch.attempts.some(a => a.run.id === last && a.run.status === 'task.running') && retries) {
        timer = setTimeout(() => { void load(retries - 1).catch(() => {}) }, 450)
        return
      }
      if (saved && saved.batch !== batch.id) save(undefined)
      const prior = new Map(saved?.batch === batch.id && saved.mapId === mapId && saved.plugin === plugin
        ? saved.tracks.map(item => [item.id, item]) : [])
      const tracks: Segment[] = []
      for (const { run } of batch.attempts) {
        if (run.id === live || run.mapId !== mapId || run.status === 'task.running') continue
        const segment = prior.get(run.id) ?? await readTrack(run.id, signal)
        if (segment.points.length) tracks.push(segment)
      }
      if (!signal.aborted) save({ plugin, mapId, batch: batch.id, tracks })
    }
    // The journal commits on a different thread. Let the closing sample reach SQLite.
    timer = setTimeout(() => { void load().catch(() => {}) }, 180)
    return () => { controller.abort(); clearTimeout(timer) }
  }, [plugin, mapId, live, last])
  return saved?.plugin === plugin && saved.mapId === mapId ? saved.tracks : []
}
