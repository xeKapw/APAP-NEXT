import { useEffect, type ReactNode } from 'react'
import type L from 'leaflet'
import { ChevronDown, Expand, Focus, LocateFixed, MapPinned } from 'lucide-react'
import { useActive, useRunningMap, useSnapshot } from '../bridge'
import type { Atlas } from '../model'
import { mapName, t } from '../text'
import { IconButton } from '../ui'
import { boundsOf, latLng } from './Drawing'

export function AtlasSwitcher({ atlas, atlases, open, toggle, change, disabled }: {
  atlas: Atlas; atlases?: Atlas[]; open: boolean; toggle: () => void; change: (id: string) => void; disabled?: boolean
}) {
  const others = atlases?.filter(a => a.id !== atlas.id)
  return <div className="atlas-anchor">
    <button className="atlas-title float" aria-expanded={open} disabled={disabled || !others?.length} onClick={toggle}>
      <MapPinned size={16}/><b>{mapName(atlas.id)}</b><ChevronDown size={14}/>
    </button>
    {open && !disabled && <div className="atlas-pop float">
      {others?.map(a => <button key={a.id} onClick={() => { toggle(); change(a.id) }}>
        <MapPinned size={15}/>{t('atlas.switch', { name: mapName(a.id) })}
      </button>)}
    </div>}
  </div>
}

export function MapControls({ map, atlas, focus, label = 'map.fitRoute', player, follow, setFollow, close, children }: {
  map?: L.Map; atlas?: Atlas; focus?: () => void; label?: string; player?: boolean; follow: boolean
  setFollow: (v: boolean) => void; close?: () => void; children?: ReactNode
}) {
  return <div className="map-controls float">
    <IconButton icon={Expand} label={t('map.fit')} disabled={!map || !atlas}
      onClick={() => {
        if (!map || !atlas) return
        close?.()
        setFollow(false)
        map.setView(boundsOf(atlas).getCenter(), map.getMinZoom(), { animate: false })
        map.fire('overview')
      }}/>
    <IconButton icon={Focus} label={t(label)} disabled={!map || !focus}
      title={t(focus ? label : 'layer.needFocus')} onClick={() => { close?.(); setFollow(false); focus?.() }}/>
    {player !== undefined && <FollowButton map={map} atlas={atlas} player={player} follow={follow}
      setFollow={setFollow} close={close}/>}
    {children}
  </div>
}

function FollowButton({ map, atlas, player, follow, setFollow, close }: {
  map?: L.Map; atlas?: Atlas; player: boolean; follow: boolean
  setFollow: (v: boolean) => void; close?: () => void
}) {
  const active = useActive()
  const liveMap = useRunningMap()
  const snapshot = useSnapshot()
  const canFollow = player && active && liveMap === atlas?.id
  const pose = canFollow && snapshot?.pose
  useEffect(() => { if (!canFollow) setFollow(false) }, [canFollow, setFollow])
  return <IconButton icon={LocateFixed} label={t('map.locate')}
    title={t(!player ? 'layer.needPlayer' : !pose ? 'layer.needPose' : 'map.locate')}
    active={!!pose && follow} disabled={!map || !pose} onClick={() => {
      close?.()
      if (!follow && pose && map) map.setView(latLng(pose), Math.max(1, map.getZoom()), { animate: false })
      setFollow(!follow)
    }}/>
}
