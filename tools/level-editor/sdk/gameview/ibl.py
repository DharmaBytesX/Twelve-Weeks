"""Cs_SpecularIbl + specular tail of CS_DeferredLighting-8x8-basic, in numpy."""
import numpy as np,pickle,os,sys,struct
import gvpaths as GP; import ndpak
G=os.environ.get('GEO',GP.REPO+'maps-edit/gas-station/geometry/')
import imagecodecs
_pk={}; SCALE=0
def raw(lv,h):
    f='wb/cube/%016x.bin'%h
    if os.path.exists(f):
        d=open(f,'rb').read(); n=len(d); w={540672:(256,7),150528:(128,7),55296:(64,7),30720:(32,6),18432:(16,5),52224:(64,6)}[n]; return d,w[0],w[1]
    if lv not in _pk:
        p=ndpak.Pak(G+lv if os.path.exists(G+lv) else GP.CACHE+'lightpaks/'+lv); _pk[lv]=(p,{t['hash']:t for t in ndpak.textures(p)})
    p,T=_pk[lv]; t=T.get(h)
    if not t: return None
    return bytes(p.d[t['data']:t['data']+t['size']]),t['w'],t['mips']
def mipsof(d,w,n):
    """faces x mips, D3D12 copy layout (rows padded to 256 B, mips to 512 B)"""
    fs=len(d)//6; F=[]
    for f in range(6):
        o=f*fs; m=[]
        for k in range(n):
            nb=max(1,((w>>k)+3)>>2); pit=(nb*16+255)&~255; o=(o+511)&~511
            b=np.frombuffer(d[o:o+pit*nb],np.uint8)
            if b.size<pit*(nb-1)+nb*16: break
            s=max(nb,4); pad=bytearray(s*s*16)
            for r in range(nb): pad[r*s*16:r*s*16+nb*16]=b[r*pit:r*pit+nb*16].tobytes()
            im=imagecodecs.bcn_decode(bytes(pad),6,shape=(4*s,4*s,3)).astype(np.float32)[:max(1,w>>k),:max(1,w>>k)]
            m.append(im); o+=pit*nb
        F.append(m)
    return F
_c={}
def cube(lv,h):
    if h not in _c:
        r=raw(lv,h); _c[h]=mipsof(*r) if r else None
    return _c[h]
def bil(im,u,v):
    n=im.shape[0]; x=np.clip(u*n-.5,0,n-1); y=np.clip(v*n-.5,0,n-1); x0=np.floor(x).astype(int); y0=np.floor(y).astype(int); x1=np.minimum(x0+1,n-1); y1=np.minimum(y0+1,n-1); fx=(x-x0)[:,None]; fy=(y-y0)[:,None]
    return (im[y0,x0]*(1-fx)+im[y0,x1]*fx)*(1-fy)+(im[y1,x0]*(1-fx)+im[y1,x1]*fx)*fy
def sample(F,d,lod):
    x,y,z=d.T; ax,ay,az=abs(x),abs(y),abs(z); out=np.zeros((len(x),3)); nm=len(F[0]); lod=np.clip(lod,0,nm-1)
    X=(ax>=ay)&(ax>=az); Y=~X&(ay>=az)
    face=np.where(X,np.where(x>0,0,1),np.where(Y,np.where(y>0,2,3),np.where(z>0,4,5)))
    ma=np.maximum(np.where(X,ax,np.where(Y,ay,az)),1e-9)
    sc=np.where(X,np.where(x>0,-z,z),np.where(Y,x,np.where(z>0,x,-x))); tc=np.where(Y,np.where(y>0,z,-z),-y)
    u=(sc/ma+1)/2; v=(tc/ma+1)/2; l0=np.floor(lod).astype(int); fr=(lod-l0)[:,None]
    for f in range(6):
        for k in range(nm):
            for w,q in (((1-fr),l0==k),(fr,np.minimum(l0+1,nm-1)==k)):
                s=(face==f)&q
                if s.any(): out[s]+=w[s]*bil(F[f][k],u[s],v[s])
    return out
def dfg():
    """split-sum GGX table [N.V][roughness] -> (scale, bias)"""
    f='wb/dfg.npy'
    if os.path.exists(f): return np.load(f)
    N=32; S=1024; out=np.zeros((N,N,2)); i=np.arange(S); xi=i/S; b=i.astype(np.uint64)
    b=((b>>1)&0x55555555)|((b&0x55555555)<<1); b=((b>>2)&0x33333333)|((b&0x33333333)<<2); b=((b>>4)&0x0f0f0f0f)|((b&0x0f0f0f0f)<<4); b=((b>>8)&0x00ff00ff)|((b&0x00ff00ff)<<8); b=(b>>16)|((b&0xffff)<<16); y=b/2**32
    for r in range(N):
        rough=max(r/(N-1),.02); a=rough*rough
        ct=np.sqrt((1-y)/(1+(a*a-1)*y)); st=np.sqrt(1-ct*ct); hx=st*np.cos(2*np.pi*xi); hz=ct
        for v in range(N):
            nv=max(v/(N-1),1e-3); vx=np.sqrt(1-nv*nv); vh=vx*hx+nv*hz; lz=2*vh*hz-nv; ok=lz>0
            vh=np.maximum(vh[ok],1e-6); l=lz[ok]; h=hz[ok]
            g=0.5/(l*np.sqrt((nv-nv*a*a)*nv+a*a)+nv*np.sqrt((l-l*a*a)*l+a*a)); w=4*g*l*vh/h; fc=(1-vh)**5
            out[v,r]=((1-fc)*w).sum()/S,(fc*w).sum()/S
    np.save(f,out); return out
def ibl(P,N,V,rough):
    """P,N,V (n,3) world -> reflection colour of every point"""
    R=2*(V*N).sum(-1,keepdims=True)*N-V; R/=np.linalg.norm(R,axis=-1,keepdims=True)
    s=np.clip(1-rough,0,1); k=((np.sqrt(s)+rough)*s)[:,None]; D=N+k*(R-N)
    out=np.zeros_like(P); rem=np.ones(len(P)); last=np.zeros_like(P); done=np.zeros(len(P),bool)
    pr=sorted(pickle.load(open(os.environ.get('SC','wb')+'/probes.pkl','rb')),key=lambda x:(-x[2][53],np.prod(x[2][44:47]))); used=[]
    for nm,k_,r,h in pr:
        M=r[24:36].reshape(3,4).astype(float)
        try: I=np.linalg.inv(M[:,:3])
        except Exception: continue
        loc=2*((P-M[:,3])@I.T); a=abs(loc); ins=(a<1).all(1)&~done
        if not ins.any(): continue
        half=np.linalg.norm(M[:,:3],axis=0)/2; inner=np.clip(1-r[52]/half,0,.999); q=np.nonzero(ins)[0]
        F=cube(nm,h[1])
        if F is None: print('no cube',nm,k_); continue
        B=r[4:16].reshape(3,4).astype(float); BI=np.linalg.inv(B[:,:3])
        sc_=max(1.0,float(r[53])) if SCALE else 1.0; pl=2*((P[q]-B[:,3])@BI.T)/sc_; dl=2*(D[q]@BI.T)/sc_; dl=np.where(dl==0,1e-5,dl)
        t=((np.sign(dl)-pl)/dl).min(1); d=P[q]+t[:,None]*D[q]-r[:3]
        col=sample(F,d,rough[q]*7)
        outer=(a[q]>inner).any(1); w=np.where(outer,np.prod(1-np.maximum(a[q]-inner,0)/(1-inner),axis=1),1.0)
        out[q]+=col*(w*rem[q])[:,None]; last[q]=col; rem[q]*=np.where(outer,1-w,1); done[q]|=~outer; used.append((nm,k_,len(q)))
    nd=~done; out[nd]+=last[nd]*rem[nd][:,None]
    return out,used
