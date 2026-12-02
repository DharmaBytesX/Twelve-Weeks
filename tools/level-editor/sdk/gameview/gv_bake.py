"""Whole map -> cache folder for the live game view:  python gv_bake.py <map folder name or geometry dir> <cache dir>
Everything is read from the map's own paks and the game archives.  Prints 'P <percent> <text>' lines."""
import sys,os,glob,subprocess,struct,pickle,hashlib,numpy as np
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import gvpaths as GP
m,C=sys.argv[1:3]; C=C if os.path.isabs(C) else os.path.join(GP.CACHE,C); G=(m if os.path.isabs(m) else GP.REPO+'maps-edit/%s/geometry/'%m).replace('\\','/').rstrip('/')+'/'
C=C.replace('\\','/').rstrip('/'); MD=C+'/map'; os.makedirs(MD,exist_ok=True)
VER='gv2'
def say(p,t): print('P %d %s'%(p,t),flush=True)
key=hashlib.md5((VER+repr([(os.path.basename(f),os.path.getsize(f),int(os.path.getmtime(f))) for f in sorted(glob.glob(G+'*.pak'))])).encode()).hexdigest()
def done(n): return os.path.exists(C+'/'+n+'.key') and open(C+'/'+n+'.key').read()==key
def mark(n): open(C+'/'+n+'.key','w').write(key)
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
hs={h for _,h in out}; need={h for h in hs if h not in inpak and not os.path.exists('wb/cube/%016x.bin'%h)}
for h,(f,w,hh,data) in (texdict.find(need) if need else {}).items(): open('wb/cube/%016x.bin'%h,'wb').write(data)
SZ={540672:(256,7),150528:(128,7),55296:(64,7),30720:(32,6),18432:(16,5),52224:(64,6)}
cubes={}; cb=bytearray()
for h in hs:
    f='wb/cube/%016x.bin'%h
    if os.path.exists(f):
        d=open(f,'rb').read(); s=SZ.get(len(d))
        if not s: print('cube size',len(d)); continue
        r=(d,)+s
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
r=sky.find(G); f=C+'/sky.bin'
if r:
    c,h,P=r; im=sky.image(h,P); a=np.ones(im.shape[:2]+(4,),np.float16); a[...,:3]=np.clip(im,0,65000)
    open(f,'wb').write(struct.pack('<2I',im.shape[1],im.shape[0])+c[:4].astype('<f4').tobytes()+a.astype('<f2').tobytes())
elif os.path.exists(f): os.remove(f)
KEYS=['lighting:sun-light:rgbi-r','lighting:sun-light:rgbi-g','lighting:sun-light:rgbi-b','lighting:sun-light:rgbi-i','lighting:sun-light:dir-x','lighting:sun-light:dir-y','lighting:sun-light:dir-z','lighting:sun-light:radius','lighting:ibl-scale','lighting:ibl-scale-background','lighting:enable-colorized-ao',
 'sky:height','sky:rotation','sky:multiply-r','sky:multiply-g','sky:multiply-b','sky:intensity','sky:sky-color-saturation','sky:gamma','tonemap:tonemap-set-point','tonemap:tonemap-light-range-min','tonemap:tonemap-light-range-max','tonemap:tonemap-histogram-sample-position','tonemap:final-exposure-bias']
nm=rs.names(); H={rs.Q.fnv(k):k for k in KEYS}; regs=bytearray(); nr=0
for lv,g,s in sorted([x for x in rs.trees(G) if x[1]['unsupported'] is None],key=lambda x:x[1]['prio']):
    md=rs.modules().get(rs.Q.fnv(s.strip('*'))) or rs.modules().get(rs.Q.fnv(s))
    if not md: continue
    val=[0.]*24; mask=0
    for k,v,sid in md[1]:
        if k in H:
            fl,kind=struct.unpack('<fi',v); j=KEYS.index(H[k]); val[j]=float(kind) if fl==0 and kind else fl; mask|=1<<j
    if not mask: continue
    if g['shape']==2: geo=struct.pack('<I4f',0,*struct.unpack_from('<3f',g['point'],0),struct.unpack_from('<f',g['point'],32)[0])
    else:
        geo=struct.pack('<I',len(g['vols']))
        for v in g['vols']:
            pl=rs.planes(v); geo+=struct.pack('<I',len(pl))+b''.join(struct.pack('<4f',*a,b) for a,b in pl)
    regs+=struct.pack('<I24f',mask,*val)+geo; nr+=1
open(C+'/rset.bin','wb').write(struct.pack('<24fI',*[float(nm[k][1]) if nm[k][0]!='S' else 0. for k in KEYS],nr)+regs)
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
    L=np.concatenate(lists)
    rec=np.concatenate([pos,dep,u,a,row],1).astype('<f4'); print(len(pos),'points, grid',dim,'list',len(L))
    open(C+'/lp.bin','wb').write(struct.pack('<I3I3ffI',len(pos),*[int(x) for x in dim],*lo,CELL,len(L))+rec.tobytes()+tab.tobytes()+L.tobytes())
mark('all'); say(100,'ready')
