export const colors=['#e28279','#61a9f1','#edb862','#68d5ad','#baf5c4']
export const flags={grid:'#9ebfc6',wall:'#ff786a',tree:'#e5ab76',road:'#8bcafa',anchor:'#f9db75',track:'#f991cb',structure:'#eac186'}
const mint='#73ebc1',gold='#ffc681',blue='#86caff'
const surface=(level,s)=>s.band==null || Math.abs(level.h-s.band)<=12
export const key=(label,color)=>'<span class="key"><i style="--swatch:'+color+'"></i>'+label+'</span>'
const m=n=>n==null?'—':n.toFixed(1)+' m'
function prepare(c){
  let {width:w,height:h}=c.getBoundingClientRect(),ratio=Math.min(window.devicePixelRatio,2)
  const cw=Math.round(w*ratio),ch=Math.round(h*ratio)
  if(c.width!==cw || c.height!==ch){c.width=cw;c.height=ch}
  const g=c.getContext('2d')
  g.setTransform(ratio,0,0,ratio,0,0);g.clearRect(0,0,w,h)
  g.font='12px "Segoe UI", "Microsoft YaHei UI"';g.lineCap='round';g.lineJoin='round'
  return {w,h,g}
}
function line(g,x,y,u,v,color,width=1){
  g.beginPath();g.moveTo(x,y);g.lineTo(u,v);g.strokeStyle=color;g.lineWidth=width;g.stroke()
}
function circle(g,x,y,r,fill,stroke,width=1.5){
  g.beginPath();g.arc(x,y,r,0,Math.PI*2)
  if(fill){g.fillStyle=fill;g.fill()}
  if(stroke){g.strokeStyle=stroke;g.lineWidth=width;g.stroke()}
}
function shade(h,lo,hi){
  const t=Math.max(0,Math.min(1,(h-lo)/Math.max(1,hi-lo)))
  const ramp=[[26,58,86],[45,133,151],[115,199,156],[235,206,127],[238,136,109]]
  const i=Math.min(3,Math.floor(4*t))
  return 'rgb('+ramp[i].map((v,k)=>Math.round(v+(ramp[i+1][k]-v)*(4*t-i))).join(',')+')'
}
export function raster(s,t){
  const r=s.region
  if(!r)return
  let low=Infinity,high=-Infinity
  if(['apnv','relief'].includes(s.mode)){
    for(const p of r.cells)if(p[s.mode]!=null){low=Math.min(p[s.mode],low);high=Math.max(p[s.mode],high)}
  }
  const canvas=document.createElement('canvas');canvas.width=r.w;canvas.height=r.h
  const g=canvas.getContext('2d')
  for(let i=0;i<r.cells.length;i++){
    let p=r.cells[i],color
    if(s.mode==='multi'){
      let levels=p.layers.filter(l=>surface(l,s))
      if(!levels.length)color=p.layers.length?'#a95a53':'#15212b'
      else if(s.band==null && levels.length>1)color='#b6a0f5'
      else {
        let a=levels.reduce((p,q)=>Math.abs(p.h-s.band)<=Math.abs(q.h-s.band)?p:q)
        color=a.kind>=3 && a.links===0?'#dc8263':a.kind===3 && s.band!=null && s.band>=s.pivot?'#f1b977':colors[a.kind]
      }
    }else if(s.mode==='five')color=colors[p.state]
    else if(p[s.mode]!=null)color=shade(p[s.mode],low,high)
    if(color){g.fillStyle=color;g.fillRect(i%r.w,r.h-1-Math.floor(i/r.w),1,1)}
  }
  r.image=canvas
  const legends=s.mode==='multi'?[key(t.walk,s.band!=null&&s.band>=s.pivot?gold:mint),key(t.mainroad,colors[4]),
    s.band==null?key(t.multi,'#b6a0f5'):key(t.above,'#cb7469'),key(t.isolated,'#dc8263'),key(t.noFloor,'#526071')]:
    s.mode==='five'?t.kinds.map((name,i)=>key(name,colors[i])):
    Number.isFinite(low)?[key(m(low),'#467ab3'),key(m((low+high)/2),mint),key(m(high),'#ee886d')]:[key(t.missing,'#67797f')]
  if(s.mode==='multi'&&s.band!=null)legends.push('<span class="key">'+s.band.toFixed(1)+' ± 12 m</span>')
  document.getElementById('legend').innerHTML=legends.join('')
}
export function paint(s,t){
  const {w,h,g}=prepare(document.getElementById('mapCanvas'))
  if(!s.meta)return
  const k=s.k,meta=s.meta,X=x=>w/2+(x-s.x)*k,Y=z=>h/2-(z-s.z)*k
  if(s.image){
    g.globalAlpha=.84
    g.drawImage(s.image,X(meta.ox-meta.width/2/meta.scale),Y(meta.oz+meta.height/2/meta.scale),meta.width/meta.scale*k,meta.height/meta.scale*k)
  }
  g.globalAlpha=1
  const r=s.region
  if(r?.image){
    g.imageSmoothingEnabled=false;g.globalAlpha=s.alpha
    g.drawImage(r.image,X(r.x-r.step/2),Y(r.z+(r.h-.5)*r.step),r.w*k*r.step,r.h*k*r.step)
    g.globalAlpha=1
  }
  if(s.on.grid && k>=5){
    for(let i=Math.floor(s.x-w/(2*k));i<=s.x+w/(2*k);i++)line(g,X(i+.5),0,X(i+.5),h,'#142e343b',.7)
    for(let i=Math.floor(s.z-h/(2*k));i<=s.z+h/(2*k);i++)line(g,0,Y(i+.5),w,Y(i+.5),'#142e343b',.7)
  }
  for(const type of ['road','wall'])if(s.on[type])for(const [x,z,u,v] of meta[type+'s'])line(g,X(x),Y(z),X(u),Y(v),flags[type],2)
  if(s.on.tree)for(const [x,z,r,lo,hi] of meta.trees){
    if(Math.abs(x-s.x)>w/2/k+r||Math.abs(z-s.z)>h/2/k+r||s.mode==='multi'&&s.band!=null&&(lo>s.band+12||hi<s.band-12))continue
    circle(g,X(x),Y(z),Math.max(1,r*k),'#dc895371','#f6bd87',1)
  }
  if(s.on.anchor)for(const [x,z] of meta.anchors)circle(g,X(x),Y(z),4,flags.anchor,'#594528')
  if(s.pin&&s.pick){
    g.setLineDash([3,5]);line(g,X(s.pin.x),Y(s.pin.z),X(s.pick.x),Y(s.pick.z),gold,2);g.setLineDash([])
    circle(g,X(s.pin.x),Y(s.pin.z),12,null,gold,2)
  }
  s.pads?.forEach((p,i)=>{
    circle(g,X(p.x),Y(p.z),Math.max(12,k*2),'#193834ca',mint)
    g.textAlign='center';g.fillStyle=mint;g.fillText('P'+(i+1),X(p.x),Y(p.z)+4)
  })
  if(s.on.track && s.track?.points.length){
    let prev=null
    for(const [x,z] of s.track.points){
      if(prev && Math.hypot(x-prev[0],z-prev[1])<60)line(g,X(x),Y(z),X(prev[0]),Y(prev[1]),flags.track,2)
      else circle(g,X(x),Y(z),4,flags.track)
      prev=[x,z]
    }
  }
  if(s.a&&s.b){
    g.setLineDash([6,6]);line(g,X(s.a.x),Y(s.a.z),X(s.b.x),Y(s.b.z),'#fff',1.7);g.setLineDash([])
  }
  if(s.path?.path.length){
    const path=s.path.direct?[s.path.path[0],s.path.path.at(-1)]:s.path.path
    g.beginPath()
    for(const [x,z] of path)g.lineTo(X(x),Y(z))
    g.strokeStyle='#10333fd9';g.lineWidth=6;g.stroke()
    g.strokeStyle='#87dbff';g.lineWidth=3.5;g.stroke()
    if(k>10)for(const [x,z] of path)circle(g,X(x),Y(z),2.4,'#d2f4ff')
  }
  for(const [p,c,label] of [[s.a,mint,'A'],[s.b,gold,'B']])if(p){
    let x=X(p.x),y=Y(p.z)
    circle(g,x,y,14,c,'#14292e',2)
    g.fillStyle='#102127';g.font='bold 14px Segoe UI';g.textAlign='center';g.fillText(label,x,y+5)
  }
  const p=s.cross||s.pick
  if(p){
    const x=X(p.x),y=Y(p.z)
    circle(g,x,y,7,'#11242c88','white',2)
    for(let d of [-1,1]){line(g,x+d*9,y,x+d*15,y,'white',1.6);line(g,x,y+d*9,x,y+d*15,'white',1.6)}
  }
  g.font='600 11px Segoe UI';g.textAlign='center';g.fillStyle='white'
  let n=[.5,1,2,5,10,20,50,100,200,500].find(a=>a*k>=41)||500
  let x=w-66-n*k/2,y=h-26
  g.shadowColor='black';g.shadowBlur=4
  line(g,x-n*k/2,y,x+n*k/2,y,'white',2)
  g.fillText(n+' m',x,y-6);g.shadowBlur=0
}
export function profile(s,t){
  const {w,h,g}=prepare(document.getElementById('profile'))
  let section=s.section
  if(!section){g.fillStyle='#9aafb4';g.fillText(s.profileNote||t.nopath,8,h/2);return}
  const pts=section.samples,len=pts.at(-1).d
  const all=pts.flatMap(p=>[p.ground,p.apnv,...(p.levels||[])]).filter(Number.isFinite)
  if(!all.length||!len)return
  const hi=Math.ceil((Math.max(...all)+2)/5)*5,lo=Math.floor((Math.min(...all)-2)/5)*5
  const X=d=>48+d/len*(w-73),Y=z=>10+(hi-z)/(hi-lo)*(h-32)
  g.font='11px Consolas';g.textAlign='right'
  for(let i=0;i<=4;i++){
    let v=lo+(hi-lo)*i/4
    g.fillStyle='#95a8ad';g.fillText(v.toFixed(0)+'m',41,Y(v)+4)
    line(g,48,Y(v),w-22,Y(v),'#324145')
  }
  g.textAlign='center'
  for(let i=0;i<=4;i++){g.fillStyle='#9db3b8';g.fillText((len*i/4).toFixed(1)+'m',X(len*i/4),h-4)}
  g.save();g.beginPath();g.rect(47,0,w-68,h-18);g.clip()
  if(s.on.structure)for(const [x,y,u,v] of section.cut)line(g,X(x),Y(y),X(u),Y(v),'#eac186ab',1.6)
  for(const field of ['apnv','ground']){
    g.setLineDash(field==='ground'?[4,4]:[])
    for(let i=1;i<pts.length;i++){
      let a=pts[i-1],b=pts[i]
      if(a[field]!=null&&b[field]!=null)line(g,X(a.d),Y(a[field]),X(b.d),Y(b[field]),field==='apnv'?'#b6a0f5aa':blue,1.6)
    }
  }
  g.setLineDash([])
  pts.forEach((p,i)=>{
    for(let v of p.levels||[]){
      const last=pts[i-1]
      const near=last?.levels?.find(y=>Math.abs(y-v)<2.5)
      const c=v>=s.pivot?gold:mint
      if(near!=null)line(g,X(last.d),Y(near),X(p.d),Y(v),c,2.4)
      if(pts.length<90)circle(g,X(p.d),Y(v),2.6,c)
    }
  })
  if(s.hover!=null){
    const p=pts[Math.round((pts.length-1)*s.hover)]
    const x=X(p.d)
    line(g,x,0,x,h-19,'#eee')
    let label=(p.levels||[]).map(m).join('  /  ')||m(p.ground)
    const l=g.measureText(label).width+16,tx=Math.min(w-24-l/2,Math.max(48+l/2,x))
    g.fillStyle='#0e181b';g.fillRect(tx-l/2,0,l,21)
    g.fillStyle='#fff';g.fillText(label,tx,14)
  }
  g.restore()
}
