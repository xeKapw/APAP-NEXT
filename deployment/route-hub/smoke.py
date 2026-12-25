"""Run only against a disposable instance through the loopback SSH forward."""
import io, json, secrets, hashlib, zipfile, requests
base='http://[::1]:19091'
def client():
    s=requests.Session()
    s.trust_env=False
    s.headers['X-APAP-Next']='1'
    return s

def call(s,path,method='GET',code=200,**kw):
    r=s.request(method,base+'/api/'+path,timeout=15,**kw)
    assert r.status_code==code,(path,r.status_code,r.text[:150])
    if code==200:
        return r.json()

a,u,g=client(),client(),client()
assert call(g,'next/health')['ok']
assert not call(g,'next/resources')['items']
assert g.get(base+'/').ok and g.get(base+'/next/').ok
assert g.get(base+'/api/config').ok
for s,name in [(a,'admin'),(u,'writer')]:
    data=dict(username=name,password=secrets.token_hex(14))
    call(s,'auth/register','POST',json=data)
    call(s,'auth/logout','POST',json={})
    call(s,'auth/login','POST',json=data)
    assert call(s,'next/resources')['user']['admin']==(s==a)
print('auth + v92 OK')
call(g,'next/resources','POST',401,json={'title':'x'})
call(u,'next/resources?manage=true',code=403)
call(a,'admin/diagnostics')
call(u,'admin/diagnostics',code=403)
line=dict(name='南岸巡航',mapId='sprout-valley',mapVersion='1',purpose='patrol',farmOptions={'test':1},points=[dict(x=x,y=y,v92Options={'test':1}) for x,y in [(800,860),(815,830),(856,807),(930,800),(962,820)]])
data=dict(title='山谷与城邦',description='测试用双地图线路',routes=[line,dict(line,mapId='felis',name='城邦南门')])
root='next/resources'
rid=call(u,root,'POST',json=data)['id']
path=root+'/'+rid
call(u,path,'PUT',json=data)
call(u,root,'POST',422,json=dict(data,routes=[dict(line,points=[dict(x=-5,y=3)])]))
assert u.post(base+'/api/'+root,json=data,headers={'X-APAP-Next':'0'}).status_code==403
assert call(g,root)['items'][0]['kind']=='folder'
assert 'Options' not in str(call(g,path+'/download'))
for flag in ('like','favorite'):
    call(u,path+'/flags/'+flag+'?active=true','PUT',json={})
call(u,path+'/flags/featured?active=true','PUT',403,json={})
call(a,path+'/flags/featured?active=true','PUT',json={})
call(u,path+'/comments','POST',json=dict(body='试运行'))
item=call(u,root)['items'][0]
assert all(item[k]==1 for k in ['liked','likes','saved','featured','comments','downloads'])
cid=call(a,'next/comments')[0]['id']
call(a,'next/comments/'+cid,'DELETE')
for hidden in ['true','false']:
    call(a,path+'/flags/hidden?active='+hidden,'PUT',json={})
    if hidden=='true':
        call(g,path+'/download',code=404)
        assert not call(g,root)['items']
print('folder, privacy, comment, flags, permissions OK')
for i,name in enumerate(['暮色山麓','微风峡谷','雾林边缘']):
    call(u,root,'POST',json=dict(title=name,routes=[dict(line,name=name,mapId='felis' if i==1 else 'sprout-valley')]))
buf=io.BytesIO()
with zipfile.ZipFile(buf,'w') as z:
    z.writestr('strategy.json',b'{}')
    z.writestr('manifest.json',json.dumps(dict(id='demo',title='测试策略',author='test',version='1.0',minHost='0.1',type='strategy',game='azur-promilia',files={'strategy.json':hashlib.sha256(b'{}').hexdigest()})))
files={'file':('demo.zip',buf.getvalue())}
call(u,'next/packs','POST',403,files=files)
call(a,'next/packs','POST',422,files={'file':('invalid.zip',b'bad')})
pid=call(a,'next/packs','POST',files=files)['id']
assert g.get(base+'/api/next/resources/'+pid+'/download').content==buf.getvalue()
assert g.get(base+'/api/next/resources/'+pid+'/download?inline=true').content==buf.getvalue()
print('ZIP OK')
