"""The sky of a map the way the game view (and the game) draws it, and the light settings at a place."""
import numpy as np,struct,os
import lb_scene as L
import re
NK=int(re.search(r'[^A-Z]NK *= *([0-9]+)',open(L.HERE+'/../gameview/gv_bake.py',encoding='utf-8').read()).group(1))
def settings(name,P):
    b=open(L.CACHE+name+'/rset.bin','rb').read(); o=np.frombuffer(b,'<f4',NK).copy(); n=struct.unpack_from('<I',b,4*NK)[0]; at=4*NK+4
    for i in range(n):
        mask=np.frombuffer(b,'<u4',5,at); v=np.frombuffer(b,'<f4',NK,at+20); at+=20+4*NK; nv=struct.unpack_from('<I',b,at)[0]; at+=4
        if not nv: s=np.frombuffer(b,'<f4',4,at); at+=16; inn=((np.array(P)-s[:3])**2).sum()<s[3]**2
        else:
            inn=False
            for k in range(nv):
                c=struct.unpack_from('<I',b,at)[0]; at+=4; pl=np.frombuffer(b,'<f4',4*c,at).reshape(-1,4); at+=16*c; inn|=bool((pl[:,:3]@np.array(P)<=pl[:,3]).all())
        if inn:
            for k in range(NK):
                if mask[k>>5]>>(k&31)&1: o[k]=v[k]
    return o
class Sky:
    def __init__(s,name,P):
        S=settings(name,P); b=open(L.CACHE+name+'/sky.bin','rb').read(); s.w,s.h=struct.unpack_from('<II',b); c=np.frombuffer(b,'<f4',16,8); s.SC2,s.SC3=c[8:12],c[12:16]; s.t=np.frombuffer(b,'<f2',s.w*s.h*4,8+64).reshape(s.h,s.w,4)[...,:3].astype(np.float32)
        s.m=np.maximum(S[13:16]*S[16],0)**2.2; s.H,s.R,s.S=S[11],S[12],S[17]; s.G=S[18] if S[18]>0 else 1.; s.sun=S[:3]; s.sunk=S[3]; s.sund=S[4:7]; s.set=S
    def __call__(s,d):
        d=d*max(s.SC3[3],1); d=d-np.array([0,s.H,0]); d/=np.linalg.norm(d,axis=-1,keepdims=True); a=s.H/6000; k0=-d[...,1]*a; q=d*(np.sqrt(np.maximum(k0*k0-a*a+1,0))-k0)[...,None]-np.array([0,a,0])
        u=np.arctan2(q[...,2],q[...,0])/6.2831853+s.R/360; v=np.maximum(2*np.arcsin(np.clip(q[...,1],-1,1))/np.pi,0); x=(u%1*s.w).astype(int)%s.w; y=np.clip((v*s.h).astype(int),0,s.h-1); t=s.t[y,x]
        den=s.SC3[1]-s.SC3[0]; den=den or 1e-6; k=(1-np.clip((d[...,1]-s.SC3[0])/den,0,1))**s.SC2[3]; t=t+np.clip(k,0,1)[...,None]*(s.SC2[:3]-t); t=t*(s.m*s.SC3[2]); l=(t*[.3,.59,.11]).sum(-1,keepdims=True); t=t+s.S*(l-t); return np.maximum(t,0)**s.G
