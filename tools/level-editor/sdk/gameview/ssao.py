"""CS_Ssao_Ssct_Height (static part): 4 samples per pixel out of a 4x4 pattern, averaged over the 16 frames the game blends in time."""
import numpy as np
FADE,SAMPLE,SCALE,EXPO,CORNER=1.,6.,1.,2.,0.   # lighting:ssao-fade-distance-scale / sample-distance-scale / intensity-scale / intensity-exponent / corner-tolerance
def offsets():
    """"ao-sample-offset" of the game: [layer 4][y 4][x 4] xy"""
    s=[1,1,1,1,1];
    s=seed(1); M=0xffffffff
    def rnd():
        c=s[3]*0x7dd4ffc7+s[0]*0x13fb+s[1]*0x6f0+s[2]*0x5d4+s[4]; s[3]=s[2]; s[2]=s[1]; s[1]=s[0]; s[0]=c&M; s[4]=(c>>32)&M; return s[0]
    out=np.zeros((4,4,4,2)); k=1
    for y in range(4):
        for x in range(4):
            for i in range(2):
                sc=1-rnd()/4294967296.+1
                v=int('{:032b}'.format(k)[::-1],2); a=((rnd()>>1)^((v>>1)&0x2aaaaaaa|0)) if 0 else (rnd()^v); u=(a>>8)*5.96046e-08
                b=rnd(); e=k; d=0x80000000
                while e:
                    if e&1: b^=d
                    d^=d>>1; e>>=1
                w=(b>>8)*5.96046e-08; p=np.array([(u-.5)*2*sc,(w-.5)*2*sc]); out[2*i,y,x]=p; out[2*i+1,y,x]=-p; k+=1
    return out
def seed(n):
    """any start state works: the pattern is only a scatter of points"""
    M=0xffffffff; s=[]; v=n
    for i in range(5): v=(v*29943829-1)&M; s.append(v)
    return s
def ssao(z,N,v):
    """z (H,W) device depth, N (H,W,3) world normal, v view constants -> occlusion (H,W), 1 = open"""
    H,W=z.shape; VP=v[101:105].astype(float); IV=np.linalg.inv(VP); Y,X=np.mgrid[0:H,0:W]
    def rel(x,y,zz):
        c=np.stack([(x+.5)/W*2-1,1-(y+.5)/H*2,zz,np.ones(zz.shape)],-1)@IV.T; return c[...,:3]/c[...,3:]
    P=rel(X,Y,z); off=offsets(); acc=np.zeros((H,W))
    for f in range(16):
        ix=(X+(f&3))&3; iy=(Y+(f>>2))&3; t=np.zeros((H,W))
        for i in range(2):
            r=[]
            for j in range(2):
                o=off[2*i+j][iy,ix]; xs=X+SAMPLE*o[...,0]; ys=Y+SAMPLE*o[...,1]
                x0=np.clip(np.floor(xs),0,W-2).astype(int); y0=np.clip(np.floor(ys),0,H-2).astype(int); fx=np.clip(xs-x0,0,1); fy=np.clip(ys-y0,0,1)
                if 1: zz=1/((1/z0(z)[y0,x0]*(1-fx)+1/z0(z)[y0,x0+1]*fx)*(1-fy)+(1/z0(z)[y0+1,x0]*(1-fx)+1/z0(z)[y0+1,x0+1]*fx)*fy) if 0 else (z[y0,x0]*(1-fx)+z[y0,x0+1]*fx)*(1-fy)+(z[y0+1,x0]*(1-fx)+z[y0+1,x0+1]*fx)*fy
                d=rel(xs,ys,zz)-P; l=np.linalg.norm(d,axis=-1); n=(N*d).sum(-1)/np.maximum(l,1e-6)
                fall=(FADE-l)/FADE; r.append((fall,np.clip(n,0,1)*fall*(n>CORNER)))
            (a0,b0),(a1,b1)=r; t+=np.where(a0>0,np.where(a1>0,b0+b1,2*b0),np.where(a1>0,2*b1,0))
        acc+=np.clip(1-.25*t,0,1)**EXPO
    return (acc/16-1)*SCALE+1
def z0(z): return z
