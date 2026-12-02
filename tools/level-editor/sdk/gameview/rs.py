"""A map's own light settings at a point, from the game files only:  python rs.py <map> x y z
settings = engine defaults, then every render-settings region that contains the point, lowest priority first."""
import sys,os,json,glob,struct,numpy as np
import gvpaths as GP; T=GP.T; sys.path[:0]=[T+'part1',T+'features',T+'maps',T+'models',T]
import types; Q=types.ModuleType('p1_rsenv'); Q.__file__=T+'part1/p1_rsenv.py'; exec(compile(open(Q.__file__,encoding='utf-8').read().replace('assert q(R + 8) == fnv(name), name','pass').replace('assert hdr & 0xFFFF == 1 and q(c + 8) == 0 and q(c + 24) == 0, name','''if not (hdr & 0xFFFF == 1 and q(c + 8) == 0 and q(c + 24) == 0): unsupported = "volume kind"; break'''),Q.__file__,'exec'),Q.__dict__)
D=GP.CACHE
def names():
    """name -> (kind, engine default)"""
    o={}
    for l in open(GP.HERE+'settings-defaults.txt',encoding='utf-8',errors='replace'):
        p=l.split()
        if len(p)>=5 and p[0] in 'FIBS' and p[3]=='p1def': o[p[1]]=(p[0],p[4])
    return o
_mod=None
def modules():
    global _mod
    if _mod is None:
        _mod={}
        for f in sorted(glob.glob(GP.REPO+'re/gamebin/dc1/render-settings/*.bin')):
            try:
                for s,r in Q.DcRs(open(f,'rb').read()).syms.items(): _mod.setdefault(s,(os.path.basename(f),r))
            except Exception: pass
    return _mod
def trees(G):
    import editor_geometry as EG
    f=G.rstrip('/')+'/_levels.json'; idx=EG.index(); op={}; out=[]; os.makedirs(D+'ingame',exist_ok=True)
    for l in json.load(open(f))['levels']:
        n=l['level']+'-ingame'
        if n not in idx: continue
        a,path,size=idx[n]; o=D+'ingame/'+n+'.pak'
        if not(os.path.exists(o) and os.path.getsize(o)==size):
            if a not in op: op[a]=EG.open_files(os.path.join(EG.MAIN,a))
            open(o,'wb').write(EG.extract(*op[a],path))
        try:
            for t,_ in Q.read_pak_regions(open(o,'rb').read()):
                for r in t:
                    s=Q.region_rs(r)
                    if s: out.append((n,r,s))
        except Exception as e: print('!',n,repr(e)[:100])
    return out
def planes(v):
    """outward planes (n, d) of one convex volume; a face = world->face rotation, offset and a quad in face space"""
    out=[]; pts=[]
    for f in v:
        M=np.array([struct.unpack_from('<3f',f,16*j) for j in range(3)]); t=np.array(struct.unpack_from('<3f',f,48)); q=struct.unpack_from('<8f',f,80)
        w=[M@(np.array([q[2*i],q[2*i+1],0.])-t) for i in range(4)]; pts+=w; n=M[:,2]; out.append((n,float(n@w[0])))
    c=np.mean(pts,0); return [(n,d) if n@c<=d else (-n,-d) for n,d in out]
def inside(r,P):
    if r['shape']==2:
        x,y,z=struct.unpack_from('<3f',r['point'],0); return np.linalg.norm(np.array(P)-(x,y,z))<struct.unpack_from('<f',r['point'],32)[0]
    return any(all(np.dot(P,n)<=d for n,d in planes(v)) for v in r['vols'])
def at(G,P,verbose=False):
    nm=names(); H={Q.fnv(k):k for k in nm}; o={k:(float(v) if a!='S' else v) for k,(a,v) in nm.items() if a=='F'}; src={}
    hit=sorted([x for x in trees(G) if x[1]['unsupported'] is None and inside(x[1],P)],key=lambda x:x[1]['prio'])
    for lv,r,s in hit:
        m=modules().get(Q.fnv(s.strip('*')) ) or modules().get(Q.fnv(s))
        if verbose: print(' region',lv,r['name'],'prio',r['prio'],s,m and (m[0],len(m[1])),[(hex(k),t,v) for k,t,v in r['tags'] if t!='str' ][:4])
        if not m: continue
        for k,v,sid in m[1]:
            if k in H:
                f,kind=struct.unpack('<fi',v); o[H[k]]=float(kind) if f==0 and kind else f; src[H[k]]=s
    return o,src
if __name__=='__main__':
    m=sys.argv[1]; G=m if os.path.isdir(m) else GP.REPO+'maps-edit/%s/geometry/'%m
    o,src=at(G,[float(x) for x in sys.argv[2:5]],True); print(len(o),'settings,',len(src),'set by the map')
    for k in src:
        if any(s in k for s in ('sun-light','tonemap','ibl-scale','sky:','lut','bloom','vignette')): print('  ',k,round(o[k],4) if isinstance(o[k],float) else o[k],src[k])
