"""the map's own sky picture (sky-layered.fx, colour pass, clouds not moving)"""
import sys,os,struct,numpy as np,imagecodecs
import gvpaths as GP
def find(G):
    """-> (constants 64 floats, texture hash, pak) of the map's sky material"""
    from prefab_level import ndpak
    import layer_blend as LB, lightpaks
    src=open(LB.__file__).read().replace('if "physical-blend" not in fx:','if False:').replace('out.append((name, slots, vs, ps))','out.append((name, slots, vs, ps, m, pa, pk.U(e + 8)))'); ns={}; exec(compile(src.split('def disasm')[0],'lb','exec'),ns)
    for P in sorted(lightpaks.get(G),key=lambda f:'sky' not in os.path.basename(f)):
        p=ndpak.Pak(P); pk=LB.Pak(P)
        ge=[i for i in p.items if i[1]=='GEOMETRY_1']
        if not ge: continue
        for m in ns['materials'](pk):
            if 'g_tNdFetchColorHdr01Map' not in m[1] or 'sky' not in m[0]: continue
            j=m[1].index('g_tNdFetchColorHdr01Map'); q=pk.P(pk.P(m[4]+0x20)+0x30*j+0x18); h=struct.unpack_from('<Q',p.d,q+8)[0]
            o=p.ptr(ge[0][3]+0x88)+4*struct.unpack_from('<I',p.d,m[4]+0x124)[0]
            c=np.frombuffer(p.d[o:o+256],'<f4').reshape(-1,4).copy(); c[3,3]=radius(p); return c,h,P      # row 3 w (seam threshold, not used) carries the dome's radius
    return None
def radius(p):
    """metres from the dome's centre to its side (the sky height setting is in metres)"""
    from prefab_level import le
    r=[max(abs(it.lo[0]),abs(it.hi[0]))*np.linalg.norm(it.M[0][:3]) for it in le.find_instances(p,variant=True)]
    return max(r) if r else 1225.
def image(h,P):
    import ndpak,texdict
    f=GP.CACHE+'wb/skytex/%016x.npy'%h; os.makedirs(os.path.dirname(f),exist_ok=True)
    if os.path.exists(f): return np.load(f)
    r=texdict.find({h}).get(h)
    if r: fmt,w,hh,data=r
    else:
        t={t['hash']:t for t in ndpak.textures(ndpak.Pak(P))}[h]; fmt,w,hh=t['fmt'],t['w'],t['h']; data=bytes(ndpak.Pak(P).d[t['data']:t['data']+t['size']])
    print('sky texture',w,hh,fmt,len(data)); n=((w+3)//4)*((hh+3)//4)*16
    im=imagecodecs.bcn_decode(data[:n],6,shape=(hh,w,3)).astype(np.float32); np.save(f,im); return im
def colour(G,S,d):
    """d (n,3) unit view directions -> sky colour, linear"""
    r=find(G)
    if r is None: print('no sky material'); return np.zeros_like(d)
    c,h,P=r; im=image(h,P); H,W=im.shape[:2]
    d=d*c[3,3]; d[:,1]-=S['sky:height']; d/=np.linalg.norm(d,axis=1,keepdims=True)
    u=np.arctan2(d[:,2],d[:,0])/(2*np.pi)+S['sky:rotation']/360.; v=2*np.arcsin(np.clip(d[:,1],-1,1))/np.pi
    x=(u*W-.5)%W; y=np.clip(v*H-.5,0,H-1); x0=np.floor(x).astype(int)%W; y0=np.floor(y).astype(int); x1=(x0+1)%W; y1=np.minimum(y0+1,H-1); fx=(x-np.floor(x))[:,None]; fy=(y-y0)[:,None]
    t=(im[y0,x0]*(1-fx)+im[y0,x1]*fx)*(1-fy)+(im[y1,x0]*(1-fx)+im[y1,x1]*fx)*fy
    k=(1-np.clip((d[:,1]-c[3,0])/((c[3,1]-c[3,0]) or 1e-6),0,1))**c[2,3]; t=t+np.clip(k,0,1)[:,None]*(c[2,:3]-t)
    mul=(np.array([S['sky:multiply-'+q] for q in 'rgb'])*S['sky:intensity'])**2.2; t=t*mul*c[3,2]; l=(t*(.3,.59,.11)).sum(1,keepdims=True); t=t+S['sky:sky-color-saturation']*(l-t)
    return np.maximum(t,0)**S['sky:gamma']
if __name__=='__main__':
    import rs; m=sys.argv[1]; G=GP.REPO+'maps-edit/%s/geometry/'%m; S,_=rs.at(G,[float(x) for x in sys.argv[2:5]]); r=find(G); print(r[2] if r else None); print(np.round(r[0][:6],3) if r else '')
    from PIL import Image; a=(np.arange(512)/512-.5)*2*np.pi; e=(1-np.arange(256)/255.*1.15)*np.pi/2; A,E_=np.meshgrid(a,e); d=np.stack([np.cos(E_)*np.cos(A),np.sin(E_),np.cos(E_)*np.sin(A)],-1).reshape(-1,3); q=colour(G,S,d).reshape(256,512,3); print(q.min(),q.max(),q.mean((0,1))); Image.fromarray((np.clip(q/2,0,1)**(1/2.2)*255).astype(np.uint8)).save('sky-test.png')
