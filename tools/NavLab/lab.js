import {paint,profile,raster,colors,flags,key} from './draw.js'
const $=id=>document.getElementById(id), all=sel=>[...document.querySelectorAll(sel)]
const t=await fetch('labels.json').then(r=>r.json())
t.kinds=[t.impassable,t.water,t.ledge,t.walk,t.mainroad]
document.title='APAP NEXT · '+t.title
for(let el of all('[data-t]'))el.textContent=t[el.dataset.t]
for(let el of all('[data-tip]'))el.title=t[el.dataset.tip]
const presets={
  'sprout-valley':{mushroom:[-320,98,-311,116,-302,97],landing:[-302,97,-283,103,-302,97],stack:[-574,534,-573,536,-574,534]},
  felis:{city:[223,826,259,826,241,826],lake:[409,1202,445,1202,427,1208],
    north:[663,1080,663,1116,677,1097],east:[1080,1021,1116,1021,1098,1021]}
}
const s={id:'sprout-valley',k:12,alpha:.57,on:{grid:true,wall:true,tree:true,road:false,structure:true,track:false,anchor:false},tool:'pick',mode:'multi'}
const map=$('mapCanvas'),chart=$('profile')
let frame=0,toastTimer,regionTimer,version=0,revision=0,selection=0,pair=0
const fmt=n=>n==null?'—':n.toFixed(1)+' m'
const metric=(k,v)=>'<div class="metric"><small>'+k+'</small><b>'+v+'</b></div>'
const dist=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z)
const clamp=(x,l,h)=>Math.min(h,Math.max(l,x))
const nextPoint=p=>[(s.meta.width/2+(p.x-s.meta.ox)*s.meta.scale)*s.meta.metersPerPixel,
  (s.meta.height/2-(p.z-s.meta.oz)*s.meta.scale)*s.meta.metersPerPixel]
const parse=(e)=>({x:s.x+(e.offsetX-map.clientWidth/2)/s.k,z:s.z-(e.offsetY-map.clientHeight/2)/s.k})
function render(){
  if(!frame)frame=requestAnimationFrame(()=>{frame=0;paint(s,t);profile(s,t)})
}
async function get(path,opts,binary=false){
  let res=await fetch(s.id+'/'+path,opts)
  if(!res.ok)throw new Error(path)
  return binary?res.arrayBuffer():res.json()
}
function toast(msg){
  clearTimeout(toastTimer);$('toast').textContent=msg;$('toast').hidden=!msg
  toastTimer=setTimeout(()=>$('toast').hidden=true,3600)
}
function status(msg){$('status').textContent=msg;$('status').hidden=!msg}
window.addEventListener('unhandledrejection',e=>{if(e.reason?.name!=='AbortError'){toast(t.fail);status('')}})
function segment(sel,attr,val){
  for(const b of all(sel)) {const active=b.dataset[attr]===val;b.classList.toggle('selected',active);b.setAttribute('aria-pressed',active)}
}
function toggleTool(tool){
  s.tool=tool;segment('[data-tool]','tool',tool)
}
function setMode(mode){
  s.mode=mode;segment('[data-mode]','mode',mode)
  raster(s,t);render()
}
for(let b of all('[data-mode]'))b.onclick=()=>setMode(b.dataset.mode)
for(let b of all('[data-tool]'))b.onclick=()=>toggleTool(b.dataset.tool)
function tab(name){
  document.querySelector('.scroll').scrollTop=0
  segment('[data-tab]','tab',name)
  for(const el of all('[data-tab]'))$(el.dataset.tab).hidden=el.dataset.tab!==name
  if(name==='overlays')void cache()
}
for(let b of all('[data-tab]'))b.onclick=()=>tab(b.dataset.tab)
for(const type of Object.keys(s.on)){
  let el=document.createElement('label');el.className='toggle'
  el.innerHTML=key(t[type],flags[type]||'#8aa2ad')+'<input type="checkbox" id="show-'+type+'">'
  const input=el.querySelector('input');input.checked=s.on[type]
  input.onchange=()=>{s.on[type]=input.checked;render()}
  $('toggles').append(el)
}
$('opacity').oninput=()=>{s.alpha=+$('opacity').value/100;$('percent').textContent=$('opacity').value+'%';render()}
$('opacity').oninput()
$('keys').innerHTML=[key(t.elevation,'#73ebc1'),key(t.relief,'#86caff'),key(t.apnv,'#b6a0f5'),key(t.structure,'#eac186')].join('')

function decode(buf,x,z,w,h){
  const view=new DataView(buf),cells=[]
  let offset=0
  function short(){const value=view.getInt16(offset,true);offset+=2;return value===-32768?null:value/10}
  for(let i=0;i<w*h;i++){
    let state=view.getUint8(offset++),relief=short(),apnv=short(),n=view.getUint8(offset++),layers=[]
    for(let j=0;j<n;j++){
      layers.push({h:short(),kind:view.getUint8(offset++),links:view.getUint32(offset,true)});offset+=4
    }
    cells.push({state,relief,apnv,layers})
  }
  return {x,z,w,h,cells}
}
let previous
function region(){
  if(!s.meta)return
  clearTimeout(regionTimer)
  const id=++revision
  const {width,height,ox,oz,scale}=s.meta
  const sx=width/scale/2,sz=height/scale/2
  const halfW=map.clientWidth/s.k/2,halfH=map.clientHeight/s.k/2
  const x=Math.floor(Math.max(ox-sx,s.x-halfW))-2,z=Math.floor(Math.max(oz-sz,s.z-halfH))-2
  const dw=Math.ceil(Math.min(ox+sx,s.x+halfW))-x+3,dh=Math.ceil(Math.min(oz+sz,s.z+halfH))-z+3
  const step=Math.max(1,Math.ceil(Math.max(dw,dh)/355)),w=Math.ceil(dw/step),h=Math.ceil(dh/step)
  s.far=step>1
  status(s.far?t.scope+' '+step+' m':'')
  const r=s.region
  if(r && r.step===step && x===r.x && z===r.z && w===r.w && h===r.h){render();return}
  regionTimer=setTimeout(async()=>{
    previous?.abort();previous=new AbortController()
    let buf=await get('region?'+new URLSearchParams({x,z,w,h,step}),{signal:previous.signal},true)
    if(id!==revision)return
    s.region={...decode(buf,x,z,w,h),step};raster(s,t);render()
  },65)
  render()
}
function locate(x,z,k=s.k){
  if(!s.meta)return
  const m=s.meta,sx=m.width/2/m.scale,sz=m.height/2/m.scale
  s.k=clamp(k,Math.min(map.clientWidth/(2*sx),map.clientHeight/(2*sz)),42)
  s.x=clamp(x,m.ox-sx,m.ox+sx);s.z=clamp(z,m.oz-sz,m.oz+sz)
  region()
}
function fit(){
  if(!s.a||!s.b)return locate(s.pick.x,s.pick.z,12)
  let a=s.a,b=s.b
  let k=Math.min((map.clientWidth-152)/(Math.abs(a.x-b.x)+21),(map.clientHeight-170)/(Math.abs(a.z-b.z)+16))
  locate((a.x+b.x)/2,(a.z+b.z)/2,clamp(k,2,19))
}
$('fit').onclick=fit
$('zoomIn').onclick=()=>locate(s.x,s.z,s.k*1.45)
$('zoomOut').onclick=()=>locate(s.x,s.z,s.k/1.45)
$('overview').onclick=()=>locate(s.meta.ox,s.meta.oz,0)
$('recenter').onclick=()=>locate(s.pick.x,s.pick.z,Math.max(10,s.k))
$('locate').onsubmit=e=>{
  e.preventDefault()
  let {scale,ox,oz,width,height,metersPerPixel}=s.meta
  let a=+$('px').value/metersPerPixel,b=+$('py').value/metersPerPixel
  if(a<0||a>=width||b<0||b>=height)return toast(t.goError)
  const p={x:ox+(a-width/2)/scale,z:oz+(height/2-b)/scale}
  locate(p.x,p.z,Math.max(s.k,12));void inspect(p)
}
function faces(){
  const levels=s.info.layers||[]
  $('surfaceCount').textContent=s.meta.layered?levels.length+' '+t.floor:t.single
  $('faces').replaceChildren()
  $('directions').hidden=!levels.length
  if(levels.length){
    const current=levels[s.level]
    $('neighbors').innerHTML=[5,1,4,2,-1,0,6,3,7].map(i=>'<span>'+fmt(i===-1?current.height:current.neighbors[i])+'</span>').join('')
  }
  levels.forEach((l,i)=>{
    let count=0
    for(let j=0;j<8;j++)if((l.links>>>(4*j))&15)count++
    const b=document.createElement('button')
    b.className='face'+(s.level===i?' active':'');b.title=t.hintHeight
    b.innerHTML='<i class="dot" style="--swatch:'+(l.height>=s.pivot?'#ffc681':'#73ebc1')+'"></i><strong>'+fmt(l.height)+'</strong>'+
      t.kinds[l.kind]+'<small>'+(count?count+' '+t.connections:t.isolated)+'</small>'
    b.onclick=()=>{
      s.band=l.height;s.level=i;faces();setMode('multi');segment('[data-floor]','floor','')
    }
    $('faces').append(b)
  })
  if(!levels.length)$('faces').innerHTML='<p>'+(s.meta.layered?t.noFloor:t.singleInfo)+'</p>'
  if(s.info.surfaces?.length){
    const p=document.createElement('small');p.textContent=t.source+'  '+s.info.surfaces.map(a=>a.height.toFixed(2)+' m').join(' / ')
    $('faces').append(p)
  }
  if(levels.length){
    const p=document.createElement('small'),v=levels[s.level].estimate
    p.style.display='block';p.textContent=t.sample+'  '+(v==null?t.insufficient:v.toFixed(2)+' m')
    $('faces').append(p)
  }
}
async function inspect(p,tool='pick'){
  const id=++selection
  let data=await get('inspect?'+new URLSearchParams(p))
  if(id!==selection)return
  s.pick=p;s.info=data
  $('px').value=data.x.toFixed(2);$('py').value=data.y.toFixed(2)
  $('metrics').innerHTML=metric(t.five,t.kinds[data.state]||t.missing)+metric(t.relief,fmt(data.ground))+metric(t.apnv,fmt(data.apnv))
  s.level=closest(data.layers,s.band??data.ground)
  const floors=[s.a?.levels,s.b?.levels,data.layers].find(items=>items?.length>=2)
  const pivot=floors?(floors[0].height+floors[1].height)/2:Infinity
  if(pivot!==s.pivot){s.pivot=pivot;raster(s,t)}
  if(s.band!=null&&data.layers?.length&&Math.abs(data.layers[s.level].height-s.band)>12){
    s.band=data.layers[s.level].height
    segment('[data-floor]','floor','')
    raster(s,t)
  }
  faces();anchorList()
  if(tool!=='pick'){setEndpoint(tool);toggleTool(tool==='a'&&!s.b?'b':'pick')}
  render()
}
function closest(levels,h){
  if(!levels?.length||h==null)return 0
  return levels.reduce((k,l,i)=>Math.abs(l.height-h)<Math.abs(levels[k].height-h)?i:k,0)
}
function setEndpoint(name){
  if(!s.info)return
  s[name]={x:Math.round(s.pick.x),z:Math.round(s.pick.z),levels:s.info.layers||[],level:s.level}
  tab('analysis');void route()
}
$('markA').onclick=()=>setEndpoint('a');$('markB').onclick=()=>setEndpoint('b')
$('clear').onclick=()=>{s.a=s.b=null;toggleTool('a');void route()}
function endpoints(){
  $('endpoints').replaceChildren()
  for(const name of ['a','b']){
    const p=s[name],row=document.createElement('div')
    row.className='endpoint'
    row.innerHTML='<b style="--swatch:'+(name==='a'?'#73ebc1':'#ffc681')+'">'+name.toUpperCase()+'</b><span>'+
      (p?nextPoint(p).map(n=>n.toFixed(1)).join(' , '):t.unselected)+'</span>'
    if(p?.levels.length){
      let select=document.createElement('select');select.title=t.focus
      p.levels.forEach((l,i)=>select.add(new Option(fmt(l.height),i)))
      select.value=p.level;select.onchange=()=>{
        p.level=+select.value;s.band=p.levels[p.level].height
        s.level=closest(s.info.layers,s.band);faces();setMode('multi');void route()
      }
      row.append(select)
    }else if(p)row.innerHTML+='<small>'+(s.meta.layered?t.noLevel:t.single)+'</small>'
    $('endpoints').append(row)
  }
  const tabs=$('floorTabs')
  tabs.hidden=!s.meta.layered
  tabs.replaceChildren()
  const count=Math.min(s.a?.levels.length||0,s.b?.levels.length||0)
  for(let i=0;i<=count;i++){
    const button=document.createElement('button')
    button.dataset.floor=i===count?'all':String(i)
    button.textContent=i===count?t.always:t.nth.replace('{n}',String(i+1))
    button.onclick=()=>switchFloor(button.dataset.floor)
    tabs.append(button)
  }
  segment('[data-floor]','floor',s.band==null?'all':s.a?.level===s.b?.level?String(s.a?.level):'')
}
function switchFloor(val){
  if(val==='all')s.band=null
  else{
    for(let p of [s.a,s.b])if(p)p.level=+val
    s.band=s.a?.levels[+val]?.height??s.b?.levels[+val]?.height??s.info.layers?.[+val]?.height
    s.level=closest(s.info.layers,s.band);faces()
  }
  setMode('multi');void route()
}
async function route(){
  let ticket=++pair
  const a=s.a,b=s.b,info=$('pathInfo')
  s.path=s.section=null;s.hover=s.cross=null;s.profileNote=''
  endpoints();render()
  if(!a||!b){info.innerHTML='<p>'+t.waiting+'</p>';return}
  let length=dist(a,b),q=new URLSearchParams({x:a.x,z:a.z,u:b.x,v:b.z,a:a.level,b:b.level})
  info.innerHTML='<p>'+t.busy+'</p>'
  if(length>500||length===0)s.profileNote=t.outside
  else void get('section?'+q).then(section=>{if(ticket===pair){s.section=section;render()}})
  if(!s.meta.layered){info.innerHTML='<p>'+t.noPathData+'</p>';return}
  const result=await get('path?'+q)
  if(ticket!==pair)return
  s.path=result
  info.innerHTML=result.status==='ok'?'<div class="stats">'+metric(t.direct,fmt(length))+metric(result.direct?t.directOK:t.detour,fmt(result.length))+metric(t.expand,result.visited)+'</div>':
     '<p>'+t[result.status]+' · '+t.expand+' '+result.visited+'</p>'
  render()
}
async function preset(){
  const ticket=++version,mode=$('preset').value
  if(mode.startsWith('tp-')){
    const tp=s.meta.teleports[Number(mode.slice(3))]
    s.a=s.b=null;s.band=tp.height;s.pivot=Infinity
    toggleTool('pick');setMode(s.meta.layered?'multi':'five')
    locate(tp.x,tp.z,10)
    await Promise.all([inspect({x:tp.x,z:tp.z}),route()])
    if(version===ticket)toast(tp.label+' · '+t.tagged+' '+fmt(tp.height))
    return
  }
  const [x,z,u,v,m,n]=presets[s.id][mode]
  const [a,b]=await Promise.all([get('inspect?x='+x+'&z='+z),get('inspect?x='+u+'&z='+v)])
  if(ticket!==version)return
  s.a={x,z,levels:a.layers||[],level:0};s.b={x:u,z:v,levels:b.layers||[],level:0}
  s.band=a.layers?.[0]?.height??null;s.pivot=a.layers?.length>1?(s.band+a.layers[1].height)/2:Infinity
  toggleTool('pick');setMode(s.meta.layered?'multi':'five')
  fit()
  await Promise.all([inspect({x:m,z:n}),route()])
}
$('preset').onchange=preset;$('reset').onclick=preset
async function switchMap(){
  const id=s.id=$('map').value
  clearTimeout(cacheTimer);clearTimeout(regionTimer);previous?.abort()
  toast('')
  version++;revision++;selection++;pair++
  s.image=s.region=s.a=s.b=s.pick=s.path=s.info=s.meta=s.track=s.section=s.pin=s.pads=s.cross=null
  $('traceFocus').disabled=true
  document.querySelector('main').inert=true
  $('preset').disabled=$('reset').disabled=$('overview').disabled=true
  status(t.loading);render()
  const meta=await get('meta')
  if(id!==s.id)return
  s.meta=meta
  const img=new Image()
  img.onload=()=>{if(s.meta===meta){s.image=img;render()}}
  img.onerror=()=>toast(t.noMap)
  img.src=id+'/image'
  $('gridSize').textContent=meta.layered?t.gridTitle:t.single
  $('sampling').textContent=t.relief+' · '+t.spacing+' '+meta.spacing+' m'
  $('landing').hidden=!meta.layered
  all('[data-mode="multi"]')[0].disabled=!meta.layered
  $('preset').replaceChildren(...Object.keys(presets[id]).map(k=>new Option(t[k],k)))
  meta.teleports.forEach((tp,i)=>$('preset').add(new Option(tp.label+' · '+fmt(tp.height),'tp-'+i)))
  $('bake').disabled=!meta.layered
  tab('analysis')
  void get('track').then(tr=>{
    if(s.meta!==meta)return
    s.track=tr;$('traceFocus').disabled=!tr.points.length
    $('trackInfo').textContent=tr.points.length?t.trace+' #'+tr.id+' · '+tr.points.length+' pts':t.noTrack;render()
  })
  await preset()
  if(meta===s.meta){
    document.querySelector('main').inert=false
    $('preset').disabled=$('reset').disabled=$('overview').disabled=false
  }
}
$('map').onchange=switchMap
$('traceFocus').onclick=()=>{
  const [x,z]=s.track.points[0]
  s.on.track=$('show-track').checked=true;locate(x,z,7)
}
function anchorList(){
  s.pads=[];s.pin=null
  $('pads').replaceChildren()
  $('near').replaceChildren()
  if(!s.info.anchors.length||s.info.anchors[0].distance>35)$('near').innerHTML='<p>'+t.noAnchor+'</p>'
  for(const a of s.info.anchors){
    let b=document.createElement('button')
    b.disabled=a.distance>35
    b.textContent=fmt(a.distance)+'   ·   Z '+fmt(a.pin[2])+'   ·   '+(b.disabled?t.outOfRange:a.flat?t.flat:t.notVerified)
    b.onclick=()=>{
      s.on.anchor=$('show-anchor').checked=true
      useReference({x:a.pin[0],z:a.pin[1],height:a.pin[2]})
    }
    $('near').append(b)
  }
  for(let key of ['reference','horizontal','range'])$(key).value=''
  $('result').textContent=''
}
function useReference(p){
  const d=dist(p,s.pick)
  $('reference').value=p.height;$('horizontal').value=d.toFixed(2);$('range').value='';$('result').textContent=''
  s.pin=p;locate((p.x+s.pick.x)/2,(p.z+s.pick.z)/2,Math.min(15,(map.clientHeight-160)/Math.max(10,d)))
}
$('findPads').onclick=async()=>{
  const point=s.pick
  if(!point)return
  const pads=await get('pads?'+new URLSearchParams(point))
  if(s.pick!==point)return
  s.pads=pads
  $('pads').innerHTML=pads.length?'':'<p>'+t.noPads+'</p>'
  pads.forEach((p,i)=>{
    const b=document.createElement('button')
    b.textContent='P'+(i+1)+'   ·   '+fmt(dist(p,point))+'   ·   Z '+fmt(p.height)+'   ·   Δ '+fmt(p.spread)
    b.onclick=()=>useReference(p)
    $('pads').append(b)
  })
  if(pads.length)locate(point.x,point.z,Math.max(3,Math.min(map.clientWidth-150,map.clientHeight-170)/75))
  render()
}
$('launch').oninput=()=>$('times').textContent=''
$('launch').onsubmit=async e=>{
  e.preventDefault()
  const {ground,hover}=await get('launch?speed='+$('speed').value+'&seconds='+$('seconds').value)
  const sec=v=>v.toFixed(2)+' s'
  $('times').innerHTML='<div class="stats">'+metric(t.groundLaunch,sec(ground))+metric(t.hover,sec(hover))+metric(t.extra,sec(hover-ground))+'</div>'
}
$('measurement').oninput=()=>$('result').textContent=''
$('measurement').onsubmit=async e=>{
  e.preventDefault()
  const current=s.pick
  const {status,height,low,high}=await get('measure?'+new URLSearchParams({h:$('reference').value,d:$('horizontal').value,
    r:$('range').value,error:$('precision').value,above:$('above').checked}))
  if(current!==s.pick)return
  $('result').innerHTML=status==='ok'?t.player+' '+fmt(height)+'<p>'+t.zRange+' '+fmt(low)+' – '+fmt(high)+'</p>':t[status]
}
let cacheTimer
async function cache(){
  clearTimeout(cacheTimer)
  const id=s.id,res=await get('cache')
  if(s.id!==id||!s.meta)return
  $('cacheInfo').textContent=s.meta.layered?(res.running?res.generated+' / '+res.total:res.count)+' '+t.tile+' · 96 × 96 m':t.singleInfo
  $('bake').disabled=!s.meta.layered||res.running
  $('bake').textContent=res.running?t.baking:res.failed?t.fail:res.total&&res.total===res.generated?t.done:t.bake
  if(res.running)cacheTimer=setTimeout(cache,650)
}
$('bake').onclick=async()=>{
  const res=await fetch(s.id+'/bake',{method:'POST',headers:{'X-NavLab':'local'}})
  if(!res.ok)return toast(t.fail)
  void cache()
}
let drag
map.onpointerdown=e=>{
  if(!s.meta)return
  map.setPointerCapture(e.pointerId)
  drag={x:e.clientX,y:e.clientY,a:s.x,b:s.z,moved:false}
}
map.onpointermove=e=>{
  if(!s.meta)return
  if(drag){
    let dx=e.clientX-drag.x,dy=e.clientY-drag.y
    if(Math.hypot(dx,dy)>3)drag.moved=true
    if(drag.moved){map.style.cursor='grabbing';locate(drag.a-dx/s.k,drag.b+dy/s.k)}
  }
  const p=parse(e),[x,y]=nextPoint(p),r=s.region
  const i=Math.round(p.x)-r?.x,j=Math.round(p.z)-r?.z
  const cell=r?.step===1&&i>=0&&i<r.w&&j>=0&&j<r.h?r.cells[j*r.w+i]:null
  const z=cell?.layers.length?cell.layers.map(a=>a.h.toFixed(1)).join(' / '):cell?.relief??'—'
  $('mouse').textContent='X '+x.toFixed(1)+'   Y '+y.toFixed(1)+'   Z '+z
}
map.onpointerup=e=>{
  if(drag&&!drag.moved){
    let p=parse(e)
    if(s.far)locate(p.x,p.z,8)
    void inspect(p,s.tool)
  }
  drag=null;map.style.cursor=''
}
map.onpointercancel=()=>{drag=null;map.style.cursor=''}
map.onwheel=e=>{
  e.preventDefault()
  if(!s.meta)return
  let p=parse(e),k=clamp(s.k*Math.exp(-e.deltaY*.0016),.05,42)
  locate(p.x+(s.x-p.x)*s.k/k,p.z+(s.z-p.z)*s.k/k,k)
}
chart.onpointermove=e=>{
  if(!s.section)return
  let u=s.hover=clamp((e.offsetX-48)/(chart.clientWidth-73),0,1)
  s.cross={x:s.a.x+(s.b.x-s.a.x)*u,z:s.a.z+(s.b.z-s.a.z)*u}
  render()
}
chart.onpointerleave=()=>{s.cross=s.hover=null;render()}
chart.onclick=()=>{if(s.cross)void inspect(s.cross)}
new ResizeObserver(()=>{if(s.meta&&s.pick)region();render()}).observe(map)
$('mouse').textContent=t.hint
await switchMap()
