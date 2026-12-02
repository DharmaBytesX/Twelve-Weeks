"""CS_ComputeVolProbeBuffer: blend of the level's light points at a surface point (evaluated per pixel instead of in a small volume)."""
import numpy as np,pickle
from scipy.spatial import cKDTree
R=6.0; SMOOTH=.8; BIAS=-.2; K=10
_d=None
def load():
    global _d
    if _d is None:
        pos,rec=pickle.load(open(__import__('os').environ.get('MAPDIR','map')+'/lp.pkl','rb')); sc=rec[:,:4].copy().view('<f4')[:,0]/127.; co=rec[:,4:31].astype(np.int8).astype(float)*sc[:,None]
        # 27 values = 9 coefficients x RGB -> shader rows R0-3 G0-3 B0-3 R4-7 G4-7 B4-7 (R8 G8 B8 0)
        c=co.reshape(-1,9,3); row=np.zeros((len(c),28))
        for k in range(3): row[:,4*k:4*k+4]=c[:,0:4,k]; row[:,12+4*k:16+4*k]=c[:,4:8,k]; row[:,24+k]=c[:,8,k]
        dep=rec[:,32:38].astype(float)/170.; y=rec[:,36:40].copy().view('<u4')[:,0]; b=((y>>16)&255).astype(float); uz=(b+.5)/128-1; r=np.sqrt(1-uz*uz); u=np.stack([np.cos(b*2.39996)*r,np.sin(b*2.39996)*r,uz],-1)
        sel=y>>30; e=np.stack([sel==0,sel==1,(sel&2)!=0],-1).astype(float); t=np.cross(u,e); t/=np.maximum(np.linalg.norm(t,axis=1,keepdims=True),1e-9)
        cs=((y>>24)&31)*.031746-1; sn=np.sqrt(np.clip(1-cs*cs,0,1)); a=np.cross(u,t)*sn[:,None]+t*cs[:,None]; _d=(cKDTree(pos),pos,row,dep,u,a,np.cross(u,a))
    return _d
def sh(P,ob,occl=True):
    """P (n,3) surface points, ob (n,4) object centre + radius -> (n,28) blended rows"""
    T,pos,row,dep,u,a,b=load(); out=np.zeros((len(P),28))
    for s in range(0,len(P),40000):
        p=P[s:s+40000]; o=ob[s:s+40000]; dist,ix=T.query(p,k=24,distance_upper_bound=R); ok=ix<len(pos); ix=np.where(ok,ix,0)
        v=p-o[:,:3]; q=pos[ix]-o[:,None,:3]; vn=v/np.maximum(np.linalg.norm(v,axis=1,keepdims=True),1e-9); qn=q/np.maximum(np.linalg.norm(q,axis=2,keepdims=True),1e-9)
        c=.5*(vn[:,None]*qn).sum(2); w=(c+.5+(.5-c)*np.clip(o[:,3:]/R,0,1))*np.exp2(-dist**2/R**2*12)
        if occl:
            rr=(v*.25+o[:,:3])[:,None]-pos[ix]; L=np.linalg.norm(rr,axis=2); d=rr/np.maximum(L,1e-5)[...,None]
            x=(a[ix]*d).sum(2); y=(b[ix]*d).sum(2); z=(u[ix]*d).sum(2); D=dep[ix]; g=lambda k:np.take_along_axis(D,k[...,None],2)[...,0]
            D=np.clip((g(np.where(x<0,1,0))*x*x+g(np.where(y>=0,2,3))*y*y+g(np.where(z>=0,4,5))*z*z)/np.maximum(x*x+y*y+z*z,1e-9),0,1)
            m=SMOOTH*D; f=np.clip((BIAS+np.clip(L/6,0,1)-m)/np.maximum(D-m,1e-9),0,1); w=w*np.where(D<1,1-f*f*(3-2*f),1)
        w=np.where(ok,w,0); kth=-np.sort(-w,axis=1)[:,K-1:K]; w=np.where(w>=kth,w,0)
        out[s:s+40000]=(row[ix]*w[...,None]).sum(1)/np.maximum(w.sum(1,keepdims=True),1e-4)
    return out
