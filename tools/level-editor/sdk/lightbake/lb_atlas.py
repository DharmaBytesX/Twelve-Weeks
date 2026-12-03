"""Bakes whole lightmap atlases and writes the four layers the game uses.
python lb_atlas.py <map> <out folder> [samples] [atlas,atlas,...]   -> <out>/<hash>.bin textures for the Game view (GV_TEX2=<out>)"""
import os,sys,struct,time,numpy as np; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__)))
import lb_core as C,lb_scene as L,lb_rig as R
from scipy import ndimage
LUM=np.array([.2126,.7152,.0722])
def layers(b,n):
    """light at the texels -> (dir rgb, sun), colour, base, (bent rgb, closed): ND's split: D = mean light direction, E = B + C*N.D, B = about 0.21 C"""
    E=b['E'].astype(float); M=np.einsum('ijk,j->ik',b['M'].astype(float),LUM); l=np.linalg.norm(M,axis=1,keepdims=True); D=np.where(l>1e-6,M/np.maximum(l,1e-9),n); nd=np.clip((D*n).sum(1),0,1)[:,None]; c=E/(nd+.21); bl=np.linalg.norm(b['bent'],axis=1,keepdims=True); bt=np.where(bl>1e-4,b['bent']/np.maximum(bl,1e-9),n)
    return np.c_[D*.5+.5,b['sun']],c,c*.21,np.c_[bt*.5+.5,np.clip(1-b['open'],0,1)]
def fill(H,W,x,y,ok,vals):
    """pictures with every empty pixel taken from the nearest good one"""
    m=np.ones((H,W),bool); m[y[ok],x[ok]]=False; iy,ix=ndimage.distance_transform_edt(m,return_distances=False,return_indices=True); out=[]
    for v in vals: im=np.zeros((H,W,v.shape[1]),np.float32); im[y,x]=v; out.append(im[iy,ix])
    return out
def smooth(T,b,ok,rad=2):
    """joint filter in the atlas: only over texels of the same surface (near in space, same way facing); keeps E and M together"""
    H,W=T['H'],T['W']; x,y=T['x'],T['y']; idx=np.full((H,W),-1,np.int64); idx[y,x]=np.arange(len(x)); X=np.concatenate([b['E'],b['M'].reshape(-1,9)],1).astype(np.float32); Y=np.zeros_like(X); w=np.zeros(len(x),np.float32); s2=np.maximum(T['size'],.01)**2; le=np.log2(X[:,:3].mean(1)+2e-3)
    for dy in range(-rad,rad+1):
        for dx in range(-rad,rad+1):
            yy,xx=y+dy,x+dx; m=(yy>=0)&(yy<H)&(xx>=0)&(xx<W); j=np.full(len(x),-1); j[m]=idx[yy[m],xx[m]]; i=np.where((j>=0)&ok[np.maximum(j,0)])[0]; j=j[i]
            d=T['pos'][i]-T['pos'][j]; q=np.exp(-(d*d).sum(1)/(s2[i]*8))*np.clip((T['n'][i]*T['n'][j]).sum(1),0,1)**8*np.exp(-np.abs(le[i]-le[j])*1.2); Y[i]+=X[j]*q[:,None]; w[i]+=q
    g=w>1e-4; X[g]=Y[g]/w[g][:,None]; return dict(b,E=X[:,:3],M=X[:,3:].reshape(-1,3,3))
def mips(im,n):
    r=[im]
    while len(r)<n: a=r[-1]; h,w=max(1,a.shape[0]//2),max(1,a.shape[1]//2); r.append(a[:h*2,:w*2].reshape(h,2,w,2,-1).mean((1,3)) if a.shape[0]>1 and a.shape[1]>1 else a[:h,:w])
    return r
def write(f,im,fmt,n):
    """game view texture file: 16 byte header, then the mips in copy order"""
    out=bytearray(struct.pack('<4I',fmt,n,im.shape[1],im.shape[0])); base=len(out)
    for a in mips(im,n):
        a=np.concatenate([a,np.ones(a.shape[:2]+(1,),a.dtype)],2) if a.shape[2]==3 else a; d=a.astype('<f2') if fmt==10 else np.clip(a*255+.5,0,255).astype(np.uint8); row=d.reshape(a.shape[0],-1); rb=row.tobytes(); pit=row.shape[1]*row.itemsize; p=(pit+255)&~255
        while (len(out)-base)%512: out+=bytes(1)
        for y in range(a.shape[0]): out+=rb[y*pit:(y+1)*pit]; out+=bytes(p-pit) if y<a.shape[0]-1 else b''
    open(f,'wb').write(out)
def run(S,W,rig,h,out,spp=256):
    T=C.texels(S,h); t=time.time(); n=T['n']; b=R.bake(S,W,rig,[T[k] for k in ('pos','n','du','dv')],spp,aor=1.); ok=b['inv']<.5; b=smooth(T,b,ok); l=layers(b,n); lm=next(m['lm'] for m in S.M if m['lm'].get('LightColor')==h); P=fill(T['H'],T['W'],T['x'],T['y'],ok,l)
    for k,im,f in zip(('LightDir','LightColor','BaseColor','BentNormal'),P,(28,10,10,28)):
        if k in lm: write(out+'/'+lm[k]+'.bin',im,f,struct.unpack_from('<4I',open(L.TEX+lm[k]+'.bin','rb').read(16))[1])
    print(h,len(n),'texels','%.0f s'%(time.time()-t),flush=True); return T,b
if __name__=='__main__':
    name,out=sys.argv[1:3]; spp=int(sys.argv[3]) if len(sys.argv)>3 else 256; os.makedirs(out,exist_ok=True); S=L.load(name); mat=C.matbake.run(name,S); rig=R.load(name); W=R.world(S,mat,str(rig['drop']) if 'drop' in rig else '')
    for h in (sys.argv[4].split(',') if len(sys.argv)>4 else sorted({m['lm'].get('LightColor') for m in S.M if m['lm'].get('LightColor')})): run(S,W,rig,h,out,spp)
