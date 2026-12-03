"""Finds the lights ND baked a map with (sky, sun glow, lights that are only there for the bake) from ND's own lightmaps.
python lb_rig.py <map> [x y z of the place to read light settings] -> <cache>/<map>/lb/rig.npz"""
import os,sys,re,time,numpy as np; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__)))
import lb_core as C,lb_scene as L,lb_sky,lbgpu as G
from scipy.optimize import nnls
NAZ,NEL=24,8; NS=NAZ*NEL; NB=NS+6; fall_='''float fall(float3 l,float r,float rng,float3 ax,float co){float f=1;if(rng>0){float q=r/rng;q*=q;f=saturate(1-q*q);f*=f;}if(co>-1.5)f*=smoothstep(co,co+.15,-dot(l,ax));return f;}
'''; TMIN=.08; RAD=(.01,.05,.12,.25); SW,SH=1024,512; R0=.1; ROB=.3
HEAD='''
float fall(float3 l,float r,float rng,float3 ax,float co){float f=1;if(rng>0){float q=r/rng;q*=q;f=saturate(1-q*q);f*=f;}if(co>-1.5)f*=smoothstep(co,co+.15,-dot(l,ax));return f;}
RWStructuredBuffer<float> TX:register(u3);RWStructuredBuffer<float> OUT:register(u4);RWStructuredBuffer<float> LP:register(u5);RWStructuredBuffer<uint> TWO:register(u6);RWStructuredBuffer<float> SKY:register(u7);
cbuffer Cb:register(b0){uint N,SPP,BOUNCE,SEED,BASE,NL;float EPS,JIT,R0,SX,SY,SZ;};
float3 sky(float3 d){uint x=min(1023,uint((atan2(d.z,d.x)/6.2831853+.5)*1024)),y=min(511,uint((d.y*.5+.5)*512));uint o=(y*1024+x)*3;return float3(SKY[o],SKY[o+1],SKY[o+2]);}
bool back(uint t,float3 d){return !TWO[t]&&dot(cross(v3(t,1)-v3(t,0),v3(t,2)-v3(t,0)),d)>0;}
#define TEXEL float3 p0=float3(TX[12*i],TX[12*i+1],TX[12*i+2]),n0=float3(TX[12*i+3],TX[12*i+4],TX[12*i+5]),du=float3(TX[12*i+6],TX[12*i+7],TX[12*i+8]),dv=float3(TX[12*i+9],TX[12*i+10],TX[12*i+11]);uint s=i*9781u+SEED*6271u+1;pcg(s);
#define START float3 n=n0,w=1,o=p0+n*EPS+du*((rnd(s)-.5)*JIT)+dv*((rnd(s)-.5)*JIT);float3 d=cosdir(n,float2((q+rnd(s))/SPP,rnd(s)));HIT h;bool hit=trace(o+d*TMIN,d,20000,h);h.d+=TMIN;
#define NEXT float3 g=gnorm(h.t,d);w*=alb3(MB[h.t].x);o=o+d*h.d+g*.002;n=g;d=cosdir(n,float2(rnd(s),rnd(s)));hit=trace(o,d,20000,h);
'''
SRC_SKY=C.TRACE+HEAD+'''
uint bin(float3 d){if(d.y<0)return 192;uint e=min(7,uint(d.y*8)),a=min(23,uint((atan2(d.z,d.x)/6.2831853+.5)*24));return e*24+a;}
groupshared float acc[600];
[numthreads(1,1,1)]void main(uint3 id:SV_DispatchThreadID){uint i=id.x+BASE;if(i>=N)return;TEXEL float3 sd=normalize(float3(SX,SY,SZ)),sa,sb;onb(sd,sa,sb);for(uint j=0;j<594;j++)acc[j]=0;float bk=0,cnt=0;static const float rad[4]={.01,.05,.12,.25};
 for(uint q=0;q<SPP;q++){START if(hit&&back(h.t,d)){bk++;continue;}cnt++;
  for(uint b=0;;b++){uint k=(q+b)&3;float r=sqrt(rnd(s))*rad[k],f=rnd(s)*6.2831853;float3 l=normalize(sd+sa*(r*cos(f))+sb*(r*sin(f)));float c=dot(n,l);if(c>0&&!blocked(o,l,20000)){uint z=b?591:579+k*3;float3 c4=w*(b?c:c*4);acc[z]+=c4.x;acc[z+1]+=c4.y;acc[z+2]+=c4.z;}   // direct sun in four widths, bounced sun apart (a sun that is drawn live is only baked as its bounce)
   if(!hit){uint k2=bin(d)*3;float3 c2=w*sky(d);acc[k2]+=c2.x;acc[k2+1]+=c2.y;acc[k2+2]+=c2.z;break;}if(b>=BOUNCE)break;NEXT}}
 for(uint j=0;j<594;j++)OUT[i*596+j]=acc[j]/max(1,cnt);OUT[i*596+595]=bk/SPP;}
'''
AXES=np.array([[x,y,z] for x in (-1,0,1) for y in (-1,0,1) for z in (-1,0,1) if abs(x)+abs(y)+abs(z) in (1,3)],float); AXES/=np.linalg.norm(AXES,axis=1,keepdims=True); RNG=(0.,24.,8.); NV=len(RNG)*(1+len(AXES)); COUT=.5
def variant(k): r=RNG[k//(1+len(AXES))]; j=k%(1+len(AXES)); return np.r_[r,AXES[j-1],COUT] if j else np.r_[r,0,0,0,-2.]
SRC_CAND=C.TRACE+'''
'''+fall_+'''
RWStructuredBuffer<float> TX:register(u3);RWStructuredBuffer<float> LP:register(u4);RWStructuredBuffer<float> OUT:register(u5);cbuffer Cb:register(b0){uint N,BASE,NC;float R0;};
static const float RN[3]={0,24,8};static const float3 AX[%d]={%s};groupshared float4 ac[%d];
[numthreads(1,1,1)]void main(uint3 id:SV_DispatchThreadID){uint c=id.x+BASE;if(c>=NC)return;float3 l=float3(LP[3*c],LP[3*c+1],LP[3*c+2]);for(uint v=0;v<%d;v++)ac[v]=0;
 for(uint i=0;i<N;i++){float3 p=float3(TX[10*i],TX[10*i+1],TX[10*i+2]),n=float3(TX[10*i+3],TX[10*i+4],TX[10*i+5]);float3 d=l-p;float q=dot(d,d);if(q>6400)continue;float k=sqrt(q);d/=k;float s=dot(n,d);if(s<=0)continue;float a=s/(q+R0);if(a*TX[10*i+9]<1e-4)continue;if(blocked(p+n*.02,d,k-.05))continue;float w=TX[10*i+9];a*=w;float3 e=float3(TX[10*i+6],TX[10*i+7],TX[10*i+8]);
  for(uint r=0;r<3;r++){float f=fall(d,k,RN[r],0,-2);if(f<=0)continue;f*=a;ac[r*%d]+=float4(f*e,f*f);for(uint j=0;j<%d;j++){float cs=-dot(d,AX[j]);if(cs>%g){float g=f*smoothstep(%g,%g+.15,cs);ac[r*%d+1+j]+=float4(g*e,g*g);}}}}
 uint best=0;float bs=-1;for(uint v2=0;v2<%d;v2++){float3 m=max(ac[v2].xyz,0);float sc=dot(m,m)/max(ac[v2].w,1e-9);if(sc>bs){bs=sc;best=v2;}}OUT[2*c]=bs;OUT[2*c+1]=best;}
'''%(len(AXES),','.join('float3(%.4f,%.4f,%.4f)'%tuple(x) for x in AXES),NV,NV,1+len(AXES),len(AXES),COUT,COUT,COUT,1+len(AXES),NV)
SRC_COL=C.TRACE+HEAD+'''
groupshared float acc[800];
[numthreads(1,1,1)]void main(uint3 id:SV_DispatchThreadID){uint i=id.x+BASE;if(i>=N)return;TEXEL for(uint j=0;j<NL*3;j++)acc[j]=0;float cnt=0;
 for(uint q=0;q<SPP;q++){START if(hit&&back(h.t,d))continue;cnt++;
  for(uint b=0;;b++){uint k=b==0?q%NL:min(NL-1,uint(rnd(s)*NL));float3 l=float3(LP[8*k],LP[8*k+1],LP[8*k+2])-o;float qq=dot(l,l),r=sqrt(qq);l/=r;float c=dot(n,l)*fall(l,r,LP[8*k+3],float3(LP[8*k+4],LP[8*k+5],LP[8*k+6]),LP[8*k+7]);if(c>0&&!blocked(o,l,r-.05)){float a=c/(qq+R0)*NL;acc[3*k]+=w.x*a;acc[3*k+1]+=w.y*a;acc[3*k+2]+=w.z*a;}if(!hit||b>=BOUNCE)break;NEXT}}
 for(uint j=0;j<NL*3;j++)OUT[i*NL*3+j]=acc[j]/max(1,cnt);}
'''
SRC_BAKE=C.TRACE+HEAD+'''
RWStructuredBuffer<float> SUN:register(u8);   // 4 widths x rgb, bounced rgb
float3 lights(float3 o,float3 n,inout uint s,out float3 dir){float W=0,pw=0;float3 pl=0;float3 pc=0;dir=n;
 for(uint k=0;k<NL;k++){float3 l=float3(LP[11*k],LP[11*k+1],LP[11*k+2])-o;float q=dot(l,l),rr=sqrt(q);float c=dot(n,l)/rr;if(c<=0)continue;c*=fall(l/rr,rr,LP[11*k+3],float3(LP[11*k+4],LP[11*k+5],LP[11*k+6]),LP[11*k+7]);float3 col=float3(LP[11*k+8],LP[11*k+9],LP[11*k+10])*(c/(q+R0));float m=max(col.x,max(col.y,col.z));if(m<=0)continue;W+=m;if(rnd(s)*W<=m){pl=l;pc=col;pw=m;}}
 if(W<=0)return 0;float r=length(pl);dir=pl/r;return blocked(o,dir,r-.05)?0:pc*(W/pw);}
float3 sunl(float3 o,float3 n,inout uint s,out float3 dir,bool bounced){float3 sd=normalize(float3(SX,SY,SZ)),sa,sb;onb(sd,sa,sb);static const float rad[4]={.01,.05,.12,.25};uint k=min(3,uint(rnd(s)*4));float3 c3=bounced?float3(SUN[12],SUN[13],SUN[14]):float3(SUN[3*k],SUN[3*k+1],SUN[3*k+2])*4;dir=sd;if(!any(c3>0))return 0;float r=sqrt(rnd(s))*rad[k],f=rnd(s)*6.2831853;dir=normalize(sd+sa*(r*cos(f))+sb*(r*sin(f)));float c=dot(n,dir);return c<=0||blocked(o,dir,20000)?0:c3*c;}
[numthreads(1,1,1)]void main(uint3 id:SV_DispatchThreadID){uint i=id.x+BASE;if(i>=N)return;TEXEL float bk=0,cnt=0,open_=0;float3 E=0,bent=0;float3 M0=0,M1=0,M2=0;
 for(uint q=0;q<SPP;q++){START if(hit&&back(h.t,d)){bk++;continue;}cnt++;float3 f=d,rest=0;float3 ld;float3 c=lights(o,n,s,ld);E+=c;ld/=max(CW,dot(ld,n));M0+=c.x*ld;M1+=c.y*ld;M2+=c.z*ld;c=sunl(o,n,s,ld,false);E+=c;ld/=max(CW,dot(ld,n));M0+=c.x*ld;M1+=c.y*ld;M2+=c.z*ld;f/=max(CW,dot(f,n));if(!hit||h.d>AOR){bent+=d;open_++;}
  for(uint b=0;;b++){if(b>0)rest+=w*(lights(o,n,s,ld)+sunl(o,n,s,ld,true));if(!hit){rest+=w*sky(d);break;}rest+=w*glow3(MB[h.t].y);if(b>=BOUNCE)break;NEXT}
  {float m=max(rest.x,max(rest.y,rest.z));if(m>FIRE)rest*=FIRE/m;}E+=rest;M0+=rest.x*f;M1+=rest.y*f;M2+=rest.z*f;}
 float k=1/max(1,cnt);uint z=i*18;OUT[z]=E.x*k;OUT[z+1]=E.y*k;OUT[z+2]=E.z*k;OUT[z+3]=M0.x*k;OUT[z+4]=M0.y*k;OUT[z+5]=M0.z*k;OUT[z+6]=M1.x*k;OUT[z+7]=M1.y*k;OUT[z+8]=M1.z*k;OUT[z+9]=M2.x*k;OUT[z+10]=M2.y*k;OUT[z+11]=M2.z*k;OUT[z+12]=bent.x*k;OUT[z+13]=bent.y*k;OUT[z+14]=bent.z*k;OUT[z+15]=open_*k;OUT[z+16]=bk/SPP;
 float3 sd=normalize(float3(SX,SY,SZ));float v=0;uint m=SPP/4+1;for(uint j=0;j<m;j++){float3 o=p0+n0*EPS+du*((rnd(s)-.5)*JIT)+dv*((rnd(s)-.5)*JIT),sa,sb;onb(sd,sa,sb);float r=sqrt(rnd(s))*.01,f=rnd(s)*6.2831853;if(!blocked(o,normalize(sd+sa*(r*cos(f))+sb*(r*sin(f))),20000))v++;}OUT[z+17]=v/m;}
'''
_p={}
def sh(n,s,d=()):
    if n not in _p: _p[n]=G.shader(s,defs=tuple(d)+('TMIN=%g'%TMIN,))
    return _p[n]
def two(S,W): c=np.array([1 if m['cull'] else 0 for m in S.M],'<u4'); r=c[S.dr['m'][S.tdraw[W.order]]]; return np.r_[r,W.two if getattr(W,'two',None) is not None else np.ones(W.n-len(r),'<u4')].astype('<u4') if W.n>len(r) else r
def bufs(S,W):
    if not hasattr(W,'tw'): W.tw=G.Buf(two(S,W))
    return W.tw
def tex_dirs():
    x=(np.arange(SW)+.5)/SW-.5; y=(np.arange(SH)+.5)/SH*2-1; r=np.sqrt(1-y*y)[:,None]; return np.stack([r*np.cos(x*2*np.pi),np.broadcast_to(y[:,None],(SH,SW)),r*np.sin(x*2*np.pi)],-1)
def skytex(sk): d=tex_dirs(); return (sk(d)*(d[...,1:2]>-.05)).astype('<f4')
def bins(d): 
    e=np.minimum(7,(np.maximum(d[...,1],0)*8).astype(int)); a=np.minimum(23,((np.arctan2(d[...,2],d[...,0])/6.2831853+.5)*24).astype(int)); return np.where(d[...,1]<0,NS,e*24+a)
def _run(p,bufl,M,cost,consts,tail):
    """in pieces of about 60 ms, so that the editor and the desktop keep drawing (a long piece makes Windows reset the card).  Never much
    smaller than a fixed size: the time of a piece also holds the waiting for other programs, smaller pieces would then only be slower"""
    lo=int(np.clip(1.2e8/cost,32,32768)); hi=4*lo; st=lo; q=0
    while q<M:
        t=time.time(); G.run(p,bufl,consts(q)+tail,st); d=time.time()-t; q+=st; st=int(np.clip(st*np.clip(.06/max(d,1e-4),.5,2),lo,hi))
def sky_columns(S,W,sky,sund,T,spp=256,bounce=4,eps=.01,jit=2.):
    M=len(T[0]); tb=G.Buf(np.concatenate(T,1).astype('<f4')); o=G.Buf(M*596*4); sb=G.Buf(sky); p=sh('s',SRC_SKY)
    _run(p,[W.vb,W.mb,W.gb,tb,o,None,bufs(S,W),sb],M,spp*(bounce+1)*2*30,lambda q:[M,spp,bounce,1,q,0],[float(eps),float(jit),float(R0)]+[float(v) for v in sund]); r=o.read().reshape(M,596); return r[:,:594].reshape(M,198,3).copy(),r[:,595].copy()
def light_columns(S,W,lp,T,spp=256,bounce=3,eps=.01,jit=2.):
    M=len(T[0]); out=[np.zeros((M,0,3),np.float32)]
    for k0 in range(0,len(lp),256):
        l=lp[k0:k0+256]; nl=len(l); tb=G.Buf(np.concatenate(T,1).astype('<f4')); o=G.Buf(M*nl*12); lb=G.Buf(l.astype('<f4')); sp=max(spp,nl*4)
        _run(sh('l',SRC_COL),[W.vb,W.mb,W.gb,tb,o,lb,bufs(S,W)],M,sp*(bounce+1)*2*30,lambda q:[M,sp,bounce,1,q,nl],[float(eps),float(jit),float(R0),0.,1.,0.]); out.append(o.read().reshape(M,nl,3).copy())
    return np.concatenate(out,1)
def scan(W,pos,n,res,w,cand):
    N=len(pos); tb=G.Buf(np.c_[pos,n,res*w[:,None],w].astype('<f4')); lb=G.Buf(cand.astype('<f4')); o=G.Buf(8*len(cand)); st=max(16,int(1.2e7//N))
    for b in range(0,len(cand),st): G.run(sh('c',SRC_CAND),[W.vb,W.mb,W.gb,tb,lb,o],[N,b,len(cand),float(R0)],st)
    return o.read().reshape(-1,2).copy()
def nn(A,b,RR):
    G_=A.T@A+RR; G_+=np.eye(len(G_))*np.trace(G_)/len(G_)*1e-9; U=np.linalg.cholesky(G_).T; return nnls(U,np.linalg.solve(U.T,A.T@b),maxiter=20000)[0]
def solve(B,LC,e,lam=.02,floor=.002,it=8):
    X=[]; n=B.shape[1]; m=LC.shape[1]; rows=[]
    for el in range(8):
        for az in range(24):
            k=el*24+az
            for q in (el*24+(az+1)%24,(el+1)*24+az if el<7 else k):
                if q!=k: v=np.zeros(n+m); v[k]=1; v[q]=-1; rows.append(v)
    R=np.array(rows)*np.sqrt(lam*len(e)*.01); RR=R.T@R
    for c in range(3):
        A=np.c_[B[:,:,c],LC[:,:,c]].astype(float); p=e[:,c].copy()
        for _ in range(it):
            P_,e_=np.maximum(p,0)+floor,e[:,c]+floor; r=np.log(P_/e_); w=np.where(np.abs(r)<1e-3,1/e_,r/np.where(np.abs(P_-e_)<1e-9,1,P_-e_)); w/=np.sqrt(1+(r/ROB)**2); x=nn(A*w[:,None],e[:,c]*w,RR); p=A@x
        X.append(x)
    return np.array(X).T
def report(t,pr,e,f=.002):
    r=np.log2((pr.mean(1)+f)/(e.mean(1)+f)); print('%-24s median %.3f p75 %.3f p90 %.3f bias %+.3f half %.3f'%(t,*np.percentile(np.abs(r),[50,75,90]),np.median(r),(np.abs(r)<.5).mean()),flush=True); return r
def bake(S,W,rig,T,spp=256,bounce=4,eps=.01,jit=2.,aor=3.,seed=1,cw=.15):
    """-> dict E (n,3), M (n,3 colours,3), bent (n,3), open (n), inv (n, part of the rays that start inside something), sun (n)"""
    M=len(T[0]); out=[]; lb=G.Buf(np.c_[rig['LPOS'],rig['LCOL']].astype('<f4') if len(rig['LPOS']) else np.zeros((1,11),'<f4')); sb=G.Buf(rig['sky'].astype('<f4')); su=G.Buf(np.r_[rig['sun'].reshape(4,3),np.reshape(rig['sunb'] if 'sunb' in rig else rig['sun'].reshape(4,3).sum(0),(1,3))].astype('<f4')); p=sh('b%g,%g'%(aor,cw),SRC_BAKE,('AOR=%g'%aor,'CW=%g'%cw,'FIRE=6')); nl=len(rig['LPOS'])
    for k in range(0,M,2000000):
        t=[x[k:k+2000000] for x in T]; m=len(t[0]); tb=G.Buf(np.concatenate(t,1).astype('<f4')); o=G.Buf(m*72)
        _run(p,[W.vb,W.mb,W.gb,tb,o,lb,bufs(S,W),sb,su],m,spp*((bounce+1)*3+1)*15,lambda q:[m,spp,bounce,seed,q,nl],[float(eps),float(jit),float(R0)]+[float(v) for v in rig['sund']]); out.append(o.read().reshape(m,18).copy()); tb.drop(); o.drop()
    r=np.concatenate(out); q=~np.isfinite(r).all(1); r[q]=0; r[q,16]=1   # a texel that went wrong counts as buried: filled from its neighbours
    return dict(nan=int(q.sum()),E=r[:,:3],M=r[:,3:12].reshape(-1,3,3),bent=r[:,12:15],open=r[:,15],inv=r[:,16],sun=r[:,17])
def sample_texels(S,per=12000,seed=0,atlases=None,minE=.002,box=None):
    H=sorted({m['lm'].get('LightColor') for m in S.M if m['lm'].get('LightColor')}) if atlases is None else atlases; P=[];rng=np.random.default_rng(seed)
    for h in H:
        T=C.texels(S,h)
        if T is None: continue
        nd=C.nd(S,h); E,D,a=C.irr(nd,T['x'],T['y'],T['n']); ok=T['inside']&(E.mean(1)>minE)&(T['size']<1.5)
        if box is not None: ok&=((T['pos']>=box[0])&(T['pos']<=box[1])).all(1)
        ok=np.where(ok)[0]
        if len(ok)<200: continue
        # even over space: at most a few texels a half-metre cell
        c=np.floor(T['pos'][ok]*2).astype(np.int64); k=(c*[73856093,19349663,83492791]).sum(1); _,iv,ct=np.unique(k,return_inverse=True,return_counts=True); p=1/np.sqrt(ct[iv]); s=rng.choice(ok,min(per,len(ok)),False,p/p.sum()); P.append([T[q][s] for q in ('pos','n','du','dv')]+[E[s],np.full(len(s),len(P)),D[s],a[s],nd['LightColor'][T['y'][s],T['x'][s]],nd['BaseColor'][T['y'][s],T['x'][s]],nd['BentNormal'][T['y'][s],T['x'][s]] if nd['BentNormal'] is not None else np.zeros((len(s),4)),T['draw'][s]])
        print(h,'texels',len(T['x']),'used',len(s))
    return [np.concatenate([p[k] for p in P]) for k in range(len(P[0]))]
PLANTS=(('everything',''),('no grass','grass|fern|weed|clover|dandel'),('no small plants','grass|fern|weed|clover|dandel|groundcover|flower|dais'),('no bushes','grass|fern|weed|clover|dandel|groundcover|flower|dais|bush|shrub'))   # what a bake may have left out; differs from map to map
def left_out(S,rx): return list(np.where(S.place[:,0]==0xffffffff)[0])+([i for i,n in enumerate(S.names) if re.search(rx,n[0].lower())] if rx else [])
def world(S,mat,rx='',**k): return C.World(S,mat,drop=left_out(S,rx)+list(k.pop('drop',[])),**k)
def find(name,place,per=9000,rounds=10,each=16,atlases=None,box=None,out=None,S=None,tick=lambda f,t:None):
    S=S or L.load(name); mat=C.matbake.run(name,S); Q=sample_texels(S,per,atlases=atlases,box=box); T=Q[:4]; e=Q[4]; sk=lb_sky.Sky(name,place); sd=-sk.sund/max(np.linalg.norm(sk.sund),1e-6) if np.linalg.norm(sk.sund)>.1 else np.array([0,1,0.]); tex=skytex(sk)
    pick=np.random.default_rng(2).permutation(len(e))[:6000]; best=None
    for t_,rx in PLANTS:
        if rx and best and len(left_out(S,rx))==best[2]: continue
        tick(.1+.1*[p[1] for p in PLANTS].index(rx),'finding the lights: '+('what the original left out' if rx else 'sky')); W=world(S,mat,rx); q=[x[pick] for x in T]; B,bk=sky_columns(S,W,tex,sd,q,spp=96,bounce=3); g=bk<.35; X=solve(B[g],np.zeros((g.sum(),0,3),np.float32),e[pick][g],it=6); s=float(np.abs(report(t_,np.einsum('ijk,jk->ik',B[g],X),e[pick][g])).mean())
        if best is None or s<best[0]*.98: best=(s,rx,len(left_out(S,rx)))
        del W
    rx=best[1]; W=world(S,mat,rx)
    B,bk=sky_columns(S,W,tex,sd,T); g=bk<.35; T=[x[g] for x in T]; e=e[g]; B=B[g]; pos,n=T[0],T[1]; cell=np.floor(pos/1.5).astype(int); tr=((cell*[73856093,19349663,83492791]).sum(1)%4)!=0; v=~tr; LP=np.zeros((0,8)); LC=np.zeros((len(pos),0,3),np.float32); X=solve(B[tr],LC[tr],e[tr],it=5); pr=np.einsum('ijk,jk->ik',B,X); report('sky + sun',pr[v],e[v]); rng=np.random.default_rng(1); t=time.time()
    lo,hi=np.percentile(pos,.5,0)-[12,2,12],np.percentile(pos,99.5,0)+[12,8,12]; st=np.array([2,1.5,2])*max(1,(np.prod((hi-lo)/[2,1.5,2])/250000)**(1/3.)); cand=np.stack(np.meshgrid(*[np.arange(lo[k],hi[k],st[k]) for k in range(3)],indexing='ij'),-1).reshape(-1,3)
    for rd in range(rounds):
        tick(.5+.5*rd/rounds,'finding the lights: %d so far'%len(LP)); cd=cand+rng.uniform(-.5,.5,cand.shape)*st; res=e-pr; w=1/(np.sqrt(np.maximum(pr,0)*e).mean(1)*.5+e.mean(1)*.5+.006); q=scan(W,pos[tr],n[tr],res[tr],w[tr],cd); sc=q[:,0]; new=[]
        for i in np.argsort(-sc):
            if len(new)>=each or sc[i]<=0: break
            if all(np.linalg.norm(cd[i]-x[:3])>4 for x in new): new.append(np.r_[cd[i],variant(int(q[i,1]))])
        if not new: break
        LP=np.r_[LP,new]; LC=np.concatenate([LC,light_columns(S,W,np.array(new),T)],1); X=solve(B[tr],LC[tr],e[tr],it=8); keep=X[NB:].max(1)>1e-4; LP,LC=LP[keep],LC[:,keep]; X=np.r_[X[:NB],X[NB:][keep]]; pr=np.einsum('ijk,jk->ik',B,X[:NB])+np.einsum('ijk,jk->ik',LC,X[NB:]); r=report('%d lights, %.0f s'%(len(LP),time.time()-t),pr[v],e[v])
    X=solve(B,LC,e,it=15); d=tex_dirs(); k=bins(d); sky=tex*X[k].astype(np.float32); rig=dict(sky=sky,sund=sd,sun=X[NS+1:NS+5],sunb=X[NS+5],LPOS=LP,LCOL=X[NB:],X=X,place=np.array(place),drop=np.array(rx),holdout=np.abs(r) if len(LP) else np.zeros(1)); f=out or L.CACHE+name+'/lb/rig.npz'; np.savez(f,**rig); print('rig ->',f); return rig
def load(name): return dict(np.load(L.CACHE+name+'/lb/rig.npz'))
if __name__=='__main__': find(sys.argv[1],tuple(float(x) for x in sys.argv[2:5]),atlases=sys.argv[5].split(',') if len(sys.argv)>5 else None)
