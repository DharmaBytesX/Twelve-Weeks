"""Triangles of a Game view map (gvcache/<map>/map) in world space, with lightmap coordinates, corner normals and material numbers."""
import os,struct,re,json,numpy as np
HERE=os.path.dirname(os.path.abspath(__file__)).replace(chr(92),'/')
CACHE=os.environ.get('T2R_GVCACHE',HERE+'/../../gvcache').rstrip('/')+'/'
TEX=CACHE+'wb/tex/'
class Scene: pass
class Geo:
    def __init__(s,f):
        s.b=np.fromfile(f,np.uint8); k=len(s.b)&~15; s.b=s.b[:k]; s.w=s.b.view('<u4'); s.f=s.b.view('<f4'); s.i=s.b.view('<u2'); s.c={}
    def stream(s,q):
        """one 48-byte stream description -> (vcount, n) float64"""
        if q in s.c: return s.c[q]
        w0,w1,w2,w3=struct.unpack_from('<4I',q); sc=np.frombuffer(q,'<f4',4,16); of=np.frombuffer(q,'<f4',4,32); n=w3&0x7fffff
        if not n: return None
        if w1>>24==4 and struct.unpack_from('<I',q,24)[0]==42: 
            w=s.w[w0:w0+n]; p=np.stack([(w>>(10*i))&1023 for i in range(3)],1)/1023.*2-1; f=1/((p*p).sum(1)+1); x,y,z=(p*2*f[:,None]).T; qq=2*f-1
            r=np.stack([2*x*z-2*y*qq,2*y*z+2*x*qq,1-2*x*x-2*y*y],1).astype(np.float32)
        elif not w3>>31: r=s.f[w0*4:w0*4+4*n].reshape(n,4).astype(np.float32)
        else:
            st=w1>>24; bits=[(w2>>(8*k))&255 for k in range(4)]; bp=(np.uint64(w0)<<np.uint64(5))+np.uint64((w3>>23)&31)+np.arange(n,dtype=np.uint64)*np.uint64(st); o=[]
            for k in range(3):
                if not bits[k]: o.append(np.full(n,of[k],np.float64)); continue
                dw=(bp>>np.uint64(5)).astype(np.int64); v=s.w[dw].astype(np.uint64)|(s.w[dw+1].astype(np.uint64)<<np.uint64(32)); v=(v>>(bp&np.uint64(31)))&np.uint64((1<<bits[k])-1); o.append(v.astype(np.float64)*sc[k]+of[k]); bp=bp+np.uint64(bits[k])
            r=np.stack(o,1).astype(np.float32)
        s.c[q]=r; return r
def materials(D,nm):
    M=[]
    for k in range(nm):
        m=dict(name='',lm={},tex=[],glass=0,cull=0,cut=os.path.exists(D+'%d.dtxt'%k))
        for l in open(D+'%d.txt'%k):
            t=l.split()
            if not t: continue
            if t[0]=='X':
                h=int(t[2],16); nm_=t[3] if len(t)>3 else ''; m['tex'].append((nm_,h))
                if nm_.startswith('g_tLm'): m['lm'][nm_[5:]]=t[2]
            elif t[0]=='N': m['name']=l[2:].strip()
            elif t[0]=='G': m['glass']=1
            elif t[0]=='C': m['cull']=1
        M.append(m)
    return M
def load(name,ingame=True):
    D=CACHE+name+'/map/'; b=open(D+'draws.bin','rb').read(); nd,nm=struct.unpack_from('<II',b); dt=np.dtype([('m','<u4'),('ic','<u4'),('ib','<u4'),('tab','V960'),('mat','<f4',48)]); dr=np.frombuffer(b,dt,nd,8)
    mode=np.fromfile(D+'mode.bin','<u4'); place=np.fromfile(D+'place.bin','<u4').reshape(-1,3); M=materials(D,nm); G=Geo(D+'geo.bin'); levels=open(D+'levels.txt').read().split()
    S=Scene(); S.D=D; S.name=name; S.M=M; S.dr=dr; S.mode=mode; S.place=place; S.levels=levels; S.G=G; S.names=json.load(open(D+'names.json'))
    first=np.zeros(nd+1,np.int64); V=[]; S.keep=np.zeros(nd,bool); first_=0
    for i in range(nd):
        first[i]=first_; d=dr[i]; m=M[d['m']]; tab=d['tab'].tobytes()
        if m['glass'] or not d['ic'] or (place[i,0]==0xffffffff and not ingame): continue
        P=G.stream(tab[:48])
        if P is None: continue
        ix=G.i[d['ib']//2:d['ib']//2+d['ic']].astype(np.int64)
        if ix.size and ix.max()>=len(P): continue
        A=d['mat'][:16].reshape(4,4); W=P[:,:3]@A[:3,:3].T+A[:3,3]; t=W[ix].reshape(-1,3,3).astype(np.float32); V.append(t); first_+=len(t); S.keep[i]=True
    first[nd]=first_; S.V=np.concatenate(V); S.first=first; n=len(S.V); S.tdraw=np.repeat(np.arange(nd,dtype=np.uint32),np.diff(first)); return S
def corners(S,i):
    """draw i -> per-corner (position, normal, lightmap uv or None, vertex index) in world space"""
    d=S.dr[i]; tab=d['tab'].tobytes(); G=S.G; P=G.stream(tab[:48]); N=G.stream(tab[240:288]); U=G.stream(tab[144:192]); ix=G.i[d['ib']//2:d['ib']//2+d['ic']].astype(np.int64)
    A=d['mat'][:16].reshape(4,4); B=d['mat'][16:32].reshape(4,4); W=P[:,:3]@A[:3,:3].T+A[:3,3]
    if N is not None: n=N[:,:3]@B[:3,:3].T; n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-9)
    else: n=None
    return W,n,U,ix
def atlas(h):
    import imagecodecs
    b=open(TEX+h+'.bin','rb').read(); f,m,w,hh=struct.unpack_from('<4I',b); d=b[16:]; pit=((w+3)//4)*16; p256=(pit+255)&~255; rows=(hh+3)//4
    raw=b''.join(d[p256*r:p256*r+pit] for r in range(rows)) if p256!=pit else d[:pit*rows]
    return imagecodecs.bcn_decode(raw,6,shape=(hh,w,3)).astype(np.float32) if f in (94,95,96) else imagecodecs.bcn_decode(raw,7,shape=(hh,w,4))
