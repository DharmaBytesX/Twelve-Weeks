"""Whole map -> cache folder for the live game view:  python gv_bake.py <map folder name or geometry dir> <cache dir>
Everything is read from the map's own paks and the game archives.  Prints 'P <percent> <text>' lines."""
import sys,os,glob,subprocess,struct,pickle,hashlib,numpy as np
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import gvpaths as GP
m,C=sys.argv[1:3]; C=C if os.path.isabs(C) else os.path.join(GP.CACHE,C); G=(m if os.path.isabs(m) else GP.REPO+'maps-edit/%s/geometry/'%m).replace('\\','/').rstrip('/')+'/'
C=C.replace('\\','/').rstrip('/'); MD=C+'/map'; os.makedirs(MD,exist_ok=True)
VER='gv18'; MAPVER='gv18'      # MAPVER: the slow export; VER: everything after it
def say(p,t): print('P %d %s'%(p,t),flush=True)
key=hashlib.md5((MAPVER+repr([(os.path.basename(f),os.path.getsize(f),int(os.path.getmtime(f))) for f in sorted(glob.glob(G+'*.pak'))])).encode()).hexdigest()
def full(n): return key+(VER if n=='all' else '')
def done(n): return os.path.exists(C+'/'+n+'.key') and open(C+'/'+n+'.key').read()==full(n)
def mark(n): open(C+'/'+n+'.key','w').write(full(n))
if done('all') and '-f' not in sys.argv: say(100,'ready'); sys.exit()
env=dict(os.environ,GEO=G,SC=C,MAPDIR=MD,LM='1',REAL='1',NOCULL='1',PYTHONIOENCODING='utf-8')
for f in 'vg':
    open(C+'/%s.bin'%f,'wb').write(open(GP.HERE+'%s.bin'%f,'rb').read())
if not done('map'):
    n=len(glob.glob(G+'*.pak')); k=0; say(2,'reading the map'); lg=open(C+'/export.log','w',encoding='utf-8')
    q=subprocess.Popen([sys.executable,'-u',GP.HERE+'export_map.py','9999','all'],env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True,encoding='utf-8',errors='replace',creationflags=0x4000|0x08000000)
    for l in q.stdout:
        lg.write(l); lg.flush()
        if l.rstrip().endswith(' draws'): k+=1; say(2+48*k//max(n,1),l.split()[0])
    if q.wait(): say(-1,'map export failed, see export.log'); sys.exit(1)
    mark('map')
say(60,'reflection pictures')
import ndpak,texdict,lightpaks
out=[]; inpak={}
for fn in sorted(glob.glob(G+'*.pak'))+lightpaks.get(G):
    p=ndpak.Pak(fn); want=set()
    for i in p.items:
        if i[1]!='SPECULAR_CUBEMAPSET': continue
        a=p.ptr(i[3]+0x30)
        for k in range(p.u32(i[3]+0x38)):
            b=p.d[a+256*k:a+256*k+256]; h=struct.unpack_from('<2Q',b,0xe8)[1]; out.append((np.frombuffer(b,'<f4').copy(),h)); want.add(h)
    for t in ndpak.textures(p) if want else ():
        if t['hash'] in want: inpak[t['hash']]=(bytes(p.d[t['data']:t['data']+t['size']]),t['w'],t['mips'])
hs={h for _,h in out}; os.makedirs('wb/cube',exist_ok=True); need={h for h in hs if not os.path.exists('wb/cube/%016x.bin'%h)}      # the pak holds a small copy; the texture dictionary holds the full one
import sky; sky.dicts()
for h,(f,w,hh,data) in (texdict.find(need) if need else {}).items(): open('wb/cube/%016x.bin'%h,'wb').write(data)
SZ={540672:(256,7),150528:(128,7),55296:(64,7),30720:(32,6),18432:(16,5),52224:(64,6)}
cubes={}; cb=bytearray()
for h in hs:
    f='wb/cube/%016x.bin'%h
    if os.path.exists(f):
        d=open(f,'rb').read(); s=SZ.get(len(d))
        if not s: print('cube size',len(d))
        r=(d,)+s if s else inpak.get(h)
        if not r: continue
    elif h in inpak: r=inpak[h]
    else: print('no cube %016x'%h); continue
    d,w,nm=r; fs=len(d)//6; ok=0; o=0          # whole mips that are really there
    for k in range(nm):
        nb=max(1,((w>>k)+3)>>2); pit=(nb*16+255)&~255; o=(o+511)&~511
        if o+pit*(nb-1)+nb*16>fs: break
        o+=pit*nb; ok+=1
    if not ok: continue
    while len(cb)&255: cb.append(0)
    cubes[h]=(len(cubes),w,ok,len(cb),fs); cb+=d
rec=bytearray(); n=0
for r,h in sorted(out,key=lambda x:(-x[0][53],np.prod(x[0][44:47]))):
    if h not in cubes: continue
    M=r[24:36].reshape(3,4).astype(float); B=r[4:16].reshape(3,4).astype(float)
    try: I=np.linalg.inv(M[:,:3]); BI=np.linalg.inv(B[:,:3])
    except Exception: continue
    half=np.linalg.norm(M[:,:3],axis=0)/2; inner=np.clip(1-r[52]/half,0,.999); cor=np.array([[x,y,z] for x in(-.5,.5) for y in(-.5,.5) for z in(-.5,.5)])@M[:,:3].T+M[:,3]
    rec+=struct.pack('<12f',*np.concatenate([I,-(I@M[:,3:])],1).ravel())+struct.pack('<3fI',*inner,cubes[h][0])+struct.pack('<12f',*np.concatenate([BI,-(BI@B[:,3:])],1).ravel())+struct.pack('<4f',*r[:3],0)+struct.pack('<8f',*cor.min(0),0,*cor.max(0),0); n+=1
open(C+'/probes.bin','wb').write(struct.pack('<I',n)+rec)
open(C+'/cubes.bin','wb').write(struct.pack('<I',len(cubes))+b''.join(struct.pack('<4I',w,ok,off,fs) for _,w,ok,off,fs in sorted(cubes.values()))); open(C+'/cubes.dat','wb').write(cb)
say(82,'sky and map settings')
import sky,rs,ibl
f=C+'/sky.bin'
try: r=sky.find2(G)
except Exception as e: print('sky',repr(e)[:200]); r=None
if r:      # the whole sky as the game's own sky program paints it, at the settings in the middle of the map
    z=pickle.load(open(MD+'/lp.pkl','rb')); q=z[0] if z is not None and len(z[0]) else np.fromfile(MD+'/obj.bin','<f4').reshape(-1,4)[:,:3]; q=q[np.abs(q).sum(1)>1e-3]
    pt=q[np.argmin(((q-np.median(q,0))**2).sum(1))] if len(q) else np.zeros(3); S_,_=rs.at(G,[float(x) for x in pt]); im=sky.full(r,S_); a=np.ones(im.shape[:2]+(4,),np.float16); a[...,:3]=np.clip(im,0,65000); print('sky',im.shape,'mean',im.mean((0,1)),'at',pt)
    open(f,'wb').write(struct.pack('<2I',im.shape[1],im.shape[0])+np.float32([[0,0,0,0],[0,0,0,0],[0,0,0,1],[-10,-9,1,r[5]]]).tobytes()+a.astype('<f2').tobytes())
elif os.path.exists(f): os.remove(f)
KEYS=['lighting:sun-light:rgbi-r','lighting:sun-light:rgbi-g','lighting:sun-light:rgbi-b','lighting:sun-light:rgbi-i','lighting:sun-light:dir-x','lighting:sun-light:dir-y','lighting:sun-light:dir-z','lighting:sun-light:radius','lighting:ibl-scale','lighting:ibl-scale-background','lighting:enable-colorized-ao',
 'sky:height','sky:rotation','sky:multiply-r','sky:multiply-g','sky:multiply-b','sky:intensity','sky:sky-color-saturation','sky:gamma','tonemap:tonemap-set-point','tonemap:tonemap-light-range-min','tonemap:tonemap-light-range-max','tonemap:tonemap-histogram-sample-position','tonemap:final-exposure-bias',
 *['post:'+k for k in ('bloom-intensity bloom-threshold bloom-max-clamp bloom-screen-blend-threshold non-bloom-intensity bloom-sky-scale blend-bloom-layer1 blend-bloom-layer2 blend-bloom-layer3 blend-bloom-layer4 blend-bloom-layer5 blend-bloom-layer6 vignette-density vignette-scale vignette-softness vignette-vertical-scale saturation sharpen-threshold enable-background-blur bblur-focus-distance bblur-f-stop graduated-filter-density graduated-filter-falloff graduated-filter-offset').split()],
 'lut:lut-enable','lut:lut-pre-tonemap','post:desaturate-darks-threshold','post:desaturate-darks-amount',
 *['new-volumetrics:'+k for k in ('enable fog-overall-density-multiplier fog-max-accum initial-density-enabled fog-initial-density fog-initial-density-limit-height height-fog-enabled fog-height-fog-contribution height-start height-falloff layer-fog-0:enabled layer-fog-0:fog-contribution layer-fog-0:fog-start layer-fog-0:fog-addl-thickness layer-fog-0:fog-falloff layer-fog-0:fog-follow-camera layer-fog-0:fog-horizontal-start-dist layer-fog-0:fog-horizontal-end-dist sky-fog-enabled sky-fog-contribution sky-fog-start sky-fog-addl-thickness sky-fog-falloff sky-fog-follow-camera sky-fog-horizontal-start-dist sky-fog-horizontal-end-dist sky-fog-ambient-light-contribution fog-ambient-light-enabled fog-ambient-light-contribution ambient-light:fog-ambient-light-tint-r ambient-light:fog-ambient-light-tint-g ambient-light:fog-ambient-light-tint-b fog-overall-tint-r fog-overall-tint-g fog-overall-tint-b fog-start-distance separate-ambient-start-dist fog-ambient-start-distance separate-sun-light-start-dist fog-sun-light-start-distance fog-sun-light-enabled fog-sun-light-contribution sun-light:enable-sun-near-brightness sun-light:fog-sun-near-brightness sun-light:fog-sun-near-brightness-dist sun-light:fog-sun-near-brightness-vertical-dist sun-light:fog-sun-light-tint-r sun-light:fog-sun-light-tint-g sun-light:fog-sun-light-tint-b sun-light:enable-sun-angle-clamp sun-light:sun-angle-clamp-start sun-light:sun-angle-clamp-power sun-light:enable-sun-cone-angle sun-light:sun-cone-angle sun-light:enable-sun-height-gradation sun-light:sun-height-gradation-height sun-light:sun-height-gradation-range sun-light:sun-height-gradation-camera-relative fog-opacity-factor-over-sky sun-light:enable-sun-end-dist sun-light:sun-end-dist').split()],
 *['fog:'+k for k in ('horizon-blend-height horizon-blend-hardness horizon-blend-color-r horizon-blend-color-g horizon-blend-color-b horizon-blend-color-i horizon-blend-tightness horizon-blend-tightness-range horizon-blend-2-height horizon-blend-2-hardness horizon-blend-2-color-r horizon-blend-2-color-g horizon-blend-2-color-b horizon-blend-2-color-i horizon-blend-2-tightness horizon-blend-2-tightness-range horizon-blend-2-intensity horizon-blend-2-sky-factor contrast-min contrast-max contrast-start contrast-end').split()],
 'new-volumetrics:sun-light:enable-fog-sun-intensity-override','new-volumetrics:sun-light:fog-sun-intensity-override','tonemap:tonemap-histogram-edge-size',
 'lighting:probe-occlusion-smoothness','lighting:probe-occlusion-depth-bias','post:film-grain-darks','post:film-grain-mids','post:film-grain-brights','(colour table)','post:film-grain-intensity','post:lens-dirt-intensity','post:lens-dirt-max-clamp',
 *['wind:'+k for k in 'joint-wind-direction-x joint-wind-direction-z joint-wind-gust-coverage joint-wind-gust-intensity joint-wind-turbulence joint-wind-speed joint-wind-flutter-intensity joint-wind-flutter-speed cloth-wind-intensity-multiplier wind-intensity-multiplier'.split()]]
NK=160; assert len(KEYS)<=NK; LUTK=rs.Q.fnv('lut:lut-texture-params:lut-texture-file')      # key 143 = colour table number (0 = none)
import io; from PIL import Image
import editor_geometry as EG; lutname={}; ar=EG.open_files(os.path.join(EG.MAIN,'core.psarc'))
import json
order={('lut0/'+x).lower():i for i,x in enumerate(json.loads(EG.extract(*ar,'lut0/files.json').decode('utf-8-sig'))['files'])}
for n in sorted((x for x in ar[1] if str(x).startswith('lut0/')),key=lambda x:order.get(str(x).lower(),1<<30)):      # some tables share a name (a test copy in levels/): the first in the game's own list is the real one
    b=str(n)
    if b.endswith((".png",".dds")):
        for t in (os.path.basename(b),os.path.splitext(os.path.basename(b))[0]): lutname.setdefault(rs.Q.fnv(t),n)
luts=[]; lutid={}
def lut(sid):
    h=struct.unpack('<Q',sid)[0]
    if h not in lutid:
        lutid[h]=0
        if h in lutname:
            b=EG.extract(*ar,lutname[h])
            if b[1:4]==b'PNG':
                im=np.array(Image.open(io.BytesIO(b)).convert('RGBA')); b=im.reshape(32,32,32,4).transpose(1,0,2,3).tobytes() if im.shape==(32,1024,4) else b''
            if len(b)==131072: luts.append(b); lutid[h]=len(luts)
        if not lutid[h]: print('no colour table %016x'%h)
    return float(lutid[h])
nm=rs.names(); nm.setdefault('post:film-grain-intensity',('F',.55)); nm['(colour table)']=('F',0.); H={rs.Q.fnv(k):k for k in KEYS}; regs=bytearray(); nr=0
for lv,g,s in sorted([x for x in rs.trees(G) if x[1]['unsupported'] is None],key=lambda x:x[1]['prio']):
    md=rs.modules().get(rs.Q.fnv(s.strip('*'))) or rs.modules().get(rs.Q.fnv(s))
    if not md: continue
    val=[0.]*NK; mask=0
    for k,v,sid in md[1]:
        if k in H:
            fl,kind=struct.unpack('<fi',v); j=KEYS.index(H[k]); val[j]=fl if kind==-1 else float(kind); mask|=1<<j
        elif k==LUTK: val[143]=lut(sid); mask|=1<<143
    if not mask: continue
    if g['shape']==2: geo=struct.pack('<I4f',0,*struct.unpack_from('<3f',g['point'],0),struct.unpack_from('<f',g['point'],32)[0])
    else:
        geo=struct.pack('<I',len(g['vols']))
        for v in g['vols']:
            pl=rs.planes(v); geo+=struct.pack('<I',len(pl))+b''.join(struct.pack('<4f',*a,b) for a,b in pl)
    regs+=struct.pack('<5I%df'%NK,*[mask>>32*i&0xffffffff for i in range(5)],*val)+geo; nr+=1
# wet switch of the surface shaders (frame constants row 68): off by default, on for maps with real rain (a rain region with ground ripples) and where it was measured in the running game
wet='gas-station' in m.replace(os.sep,'/').split('/')
for lv,g,s in rs.trees(G):
    md=rs.modules().get(rs.Q.fnv(s.strip('*'))) or rs.modules().get(rs.Q.fnv(s))
    if md:
        kv={k:struct.unpack('<fi',v)[1] for k,v,_ in md[1]}
        if kv.get(rs.Q.fnv('rain:rain-active'))==1 and kv.get(rs.Q.fnv('rain:rain-ripples-num'),0)>0: wet=True
gb=bytearray(open(C+'/g.bin','rb').read()); gb[68*16:69*16]=struct.pack('<4f',0,0,float(wet),0); open(C+'/g.bin','wb').write(gb); print('wet' if wet else 'dry')
open(C+'/rset.bin','wb').write(struct.pack('<%dfI'%NK,*([float(nm[k][1]) if nm[k][0]!='S' else 0. for k in KEYS]+[0.]*(NK-len(KEYS))),nr)+regs)
open(C+'/luts.bin','wb').write(struct.pack('<I',len(luts))+b''.join(luts)); print(len(luts),'colour tables',nr,'regions')
try:      # film grain picture (24-bit tga, bottom row first)
    n=[x for x in ar[1] if x.endswith('film-grain-1.tga')][0]; b=EG.extract(*ar,n); w,h=struct.unpack_from('<2H',b,12); q=np.frombuffer(b[18+b[0]:18+b[0]+w*h*3],np.uint8).reshape(h,w,3)[::1 if b[17]&32 else -1,:,::-1]
    open(C+'/grain.bin','wb').write(struct.pack('<2I',w,h)+np.dstack([q,np.full((h,w),255,np.uint8)]).tobytes())
except Exception as e: print('no film grain',repr(e)[:80])
try: b=EG.extract(*ar,'post1/lens-dirt.dds'); assert b[84:88]==b'DXT1'; h,w=struct.unpack_from('<2I',b,12); open(C+'/dirt.bin','wb').write(struct.pack('<2I',w,h)+b[128:128+w*h//2])      # dirt on the camera lens
except Exception as e: print('no lens dirt',repr(e)[:80])
import lamps; lamps.write(MD+'/lamps.pkl',C+'/lamps.bin')
import ssao; open(C+'/lut.bin','wb').write(ibl.dfg().astype('<f4').tobytes()+ssao.offsets().astype('<f4').tobytes())
say(88,'light points')
os.environ['MAPDIR']=MD; import lp; from scipy.spatial import cKDTree
z=pickle.load(open(MD+'/lp.pkl','rb'))
if z is None: open(C+'/lp.bin','wb').write(struct.pack('<I',0))
else:
    _,pos,row,dep,u,a,b=lp.load(); ok=np.abs(pos).sum(1)>1e-3; pos,row,dep,u,a=pos[ok],row[ok],dep[ok],u[ok],a[ok]; CELL=1.5; KC=32
    lo=pos.min(0)-6; dim=np.ceil((pos.max(0)+6-lo)/CELL).astype(int); T=cKDTree(pos); tab=np.zeros((int(np.prod(dim)),2),'<u4'); lists=[]; base=0
    for y in range(dim[1]):
        X,Z=np.meshgrid(np.arange(dim[0]),np.arange(dim[2]),indexing='ij'); ctr=np.stack([X.ravel(),np.full(X.size,y),Z.ravel()],1)*CELL+lo+CELL/2
        ds,ix=T.query(ctr,k=KC,distance_upper_bound=6+CELL*.87); cnt=(ix<len(pos)).sum(1); id_=X.ravel()+dim[0]*(y+dim[1]*Z.ravel()); st=base+np.concatenate([[0],np.cumsum(cnt)[:-1]]); tab[id_,0]=st; tab[id_,1]=cnt; lists.append(ix[ix<len(pos)].astype('<u4')); base+=int(cnt.sum())
    L=np.concatenate(lists); df=lp.default(G); print('default light',df)
    if df is None: df=np.zeros(28); df[[0,4,8]]=row[:,[0,4,8]].mean(0)
    rec=np.concatenate([np.concatenate([pos,dep,u,a,row],1),np.concatenate([np.zeros(15),df])[None]]).astype('<f4')   # last one = the default light; print(len(pos),'points, grid',dim,'list',len(L))
    open(C+'/lp.bin','wb').write(struct.pack('<I3I3ffI',len(pos)+1,*[int(x) for x in dim],*lo,CELL,len(L))+rec.tobytes()+tab.tobytes()+L.tobytes())
mark('all'); say(100,'ready')
