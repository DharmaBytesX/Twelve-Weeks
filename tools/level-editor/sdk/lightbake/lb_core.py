"""Scene on the graphics card, lightmap texels, light gathering.  Game view data in, light out."""
import os,sys,struct,numpy as np,time
HERE=os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0,HERE)
import lb_scene as L,lbgpu as G,matbake
FULL=28                                                    # covered cells of a solid triangle
TRACE='''
RaytracingAccelerationStructure SC:register(t0);
RWStructuredBuffer<float> VB:register(u0);      // 9 numbers a triangle
RWStructuredBuffer<uint4> MB:register(u1);      // colour+cover, glow, holes
RWStructuredBuffer<uint> GBASE:register(u2);    // first triangle of every piece of the scene
uint pcg(inout uint s){s=s*747796405u+2891336453u;uint w=((s>>((s>>28)+4))^s)*277803737u;return (w>>22)^w;}
float rnd(inout uint s){return (pcg(s)>>8)*(1./16777216);}
float3 v3(uint t,uint k){uint o=t*9+k*3;return float3(VB[o],VB[o+1],VB[o+2]);}
float3 alb3(uint a){float3 c=float3(a&255,(a>>8)&255,(a>>16)&255)/255.;return c*c;}
float3 glow3(uint e){return e?float3(e&511,(e>>9)&511,(e>>18)&511)*exp2(int(e>>27)-15-9):0;}
bool hole(uint t,float2 b){uint4 m=MB[t];if((m.x>>24)==198)return false;int x=min(7,int(b.y*8)),y=min(7,int(b.x*8));if(x+y>6){if(b.y>b.x)x=max(0,6-y);else y=max(0,6-x);if(x+y>6)x=6-y;}uint i=y*8+x;return !(((i<32?m.z>>i:m.w>>(i-32)))&1);}
void onb(float3 n,out float3 a,out float3 b){float s=n.z>=0?1:-1,k=-1/(s+n.z),c=n.x*n.y*k;a=float3(1+s*n.x*n.x*k,s*c,-s*n.x);b=float3(c,s+n.y*n.y*k,-n.y);}
float3 cosdir(float3 n,float2 u){float r=sqrt(u.x),p=6.2831853*u.y;float3 a,b;onb(n,a,b);return normalize(a*(r*cos(p))+b*(r*sin(p))+n*sqrt(max(0,1-u.x)));}
struct HIT{uint t;float d;float2 b;};
bool trace(float3 o,float3 d,float tmax,out HIT h){RayQuery<RAY_FLAG_NONE> q;RayDesc r={o,0,d,tmax};q.TraceRayInline(SC,0,255,r);
 while(q.Proceed()){if(q.CandidateType()==CANDIDATE_NON_OPAQUE_TRIANGLE){uint t=GBASE[q.CandidateGeometryIndex()]+q.CandidatePrimitiveIndex();if(!hole(t,q.CandidateTriangleBarycentrics()))q.CommitNonOpaqueTriangleHit();}}
 h.t=0;h.d=tmax;h.b=0;if(q.CommittedStatus()!=COMMITTED_TRIANGLE_HIT)return false;h.t=GBASE[q.CommittedGeometryIndex()]+q.CommittedPrimitiveIndex();h.d=q.CommittedRayT();h.b=q.CommittedTriangleBarycentrics();return true;}
bool blocked(float3 o,float3 d,float tmax){RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;RayDesc r={o,0,d,tmax};q.TraceRayInline(SC,0,255,r);
 while(q.Proceed()){if(q.CandidateType()==CANDIDATE_NON_OPAQUE_TRIANGLE){uint t=GBASE[q.CandidateGeometryIndex()]+q.CandidatePrimitiveIndex();if(!hole(t,q.CandidateTriangleBarycentrics()))q.CommitNonOpaqueTriangleHit();}}
 return q.CommittedStatus()==COMMITTED_TRIANGLE_HIT;}
float3 gnorm(uint t,float3 d){float3 a=v3(t,0),n=cross(v3(t,1)-a,v3(t,2)-a);float l=max(abs(n.x),max(abs(n.y),abs(n.z)));if(!(l>1e-18))return -d;n=normalize(n/l);return dot(n,d)>0?-n:n;}
'''
class World:
    """the map's triangles on the card.  drop: draw numbers to leave out, add: list of (triangles (n,3,3), colour words (n,4))"""
    def __init__(s,S,mat,drop=None,add=None,albf=None):
        s.S=S; n=len(S.V); ok=np.ones(n,bool)
        if drop is not None and len(drop): k=np.zeros(len(S.dr),bool); k[drop]=True; ok&=~k[S.tdraw]
        big=np.abs(S.V).reshape(n,9).max(1)>20000; ok&=~big&np.isfinite(S.V).reshape(n,9).all(1)
        cov=mat[:,0]>>24; ok&=cov>0
        solid=cov==FULL*255//36; w=np.where(ok&solid)[0]; c=np.where(ok&~solid)[0]; od=np.concatenate([w,c]); s.order=od
        V=S.V[od].astype('<f4'); met=1-(mat[:,4]&255)/255.; m=mat[od][:,:4].copy()
        a=np.stack([((m[:,0]>>(8*k))&255)/255. for k in range(3)],1)**2*met[od][:,None]; a=np.clip(albf(a),0,1) if albf else a; m[:,0]=(m[:,0]&0xff000000)|sum((np.round(np.sqrt(a[:,k])*255).astype('<u4')<<(8*k)) for k in range(3)); s.rg=[(0,len(w),1),(len(w),len(c),0)]
        for (t,q) in add or ():
            V=np.concatenate([V,t.astype('<f4')]); m=np.concatenate([m,q.astype('<u4')]); s.rg.append((s.rg[-1][0]+s.rg[-1][1],len(t),0))
        s.rg=[x for x in s.rg if x[1]]
        # pieces of at most 4 million triangles
        rg=[]
        for a_,n_,o_ in s.rg:
            for k in range(0,n_,4000000): rg.append((a_+k,min(4000000,n_-k),o_))
        s.n=len(V); s.vb=G.Buf(V); s.mb=G.Buf(m); s.gb=G.Buf(np.array([x[0] for x in rg],'<u4')); t=time.time(); s.mbytes=G.accel(s.vb,rg); print('scene: %d triangles, %d with holes, %d MB, %.1f s'%(s.n,len(c),s.mbytes,time.time()-t))
RASTER='''
RWStructuredBuffer<float2> UV:register(u0);RWStructuredBuffer<uint> KEY:register(u1);cbuffer C:register(b0){uint W,H,N,B;};
float edge(float2 a,float2 b,float2 p){return (b.x-a.x)*(p.y-a.y)-(b.y-a.y)*(p.x-a.x);}
float dseg(float2 a,float2 b,float2 p){float2 e=b-a;float l=dot(e,e);return length(p-a-e*(l>0?saturate(dot(p-a,e)/l):0));}
[numthreads(64,1,1)]void main(uint3 id:SV_DispatchThreadID){uint t=id.x+B;if(t>=N)return;float2 s=float2(W,H),a=UV[3*t]*s,b=UV[3*t+1]*s,c=UV[3*t+2]*s;if(any(isnan(a+b+c)))return;float2 lo=floor(min(a,min(b,c))-.71),hi=ceil(max(a,max(b,c))+.71);lo=max(lo,0);hi=min(hi,s);if(any(hi-lo>4096))return;float A=edge(a,b,c);
 for(float y=lo.y;y<hi.y;y++)for(float x=lo.x;x<hi.x;x++){float2 p=float2(x,y)+.5;float d=0;float e0=edge(a,b,p),e1=edge(b,c,p),e2=edge(c,a,p);bool in_=A>0?(e0>=0&&e1>=0&&e2>=0):(e0<=0&&e1<=0&&e2<=0);if(!in_||A==0){d=min(dseg(a,b,p),min(dseg(b,c,p),dseg(c,a,p)));if(d>.71)continue;}
  uint k=(uint(min(255,ceil(d*200)))<<24)|t;uint o;InterlockedMin(KEY[uint(y)*W+uint(x)],k,o);}}
'''
_rs=None
def texels(S,h,draws=None):
    """texels of one atlas (its LightColor texture): dict with x,y, position, normal, draw, inside (texel centre inside its triangle)"""
    global _rs
    ds=[i for i in np.where(S.keep&(S.mode==1))[0] if S.M[S.dr[i]['m']]['lm'].get('LightColor')==h] if draws is None else draws
    b=open(L.TEX+h+'.bin','rb').read(16); _,_,W,H=struct.unpack('<4I',b); U=[];P=[];N=[];T=[]
    for i in ds:
        w,n,u,ix=L.corners(S,i)
        if u is None or n is None or ix.max()>=len(u): continue
        k=len(ix)//3*3; ix=ix[:k]; U.append(u[ix,:2]); P.append(w[ix]); N.append(n[ix]); T.append(np.full(k//3,i,'<u4'))
    if not U: return None
    U=np.concatenate(U).astype('<f4'); P=np.concatenate(P).astype('<f4'); N=np.nan_to_num(np.concatenate(N)).astype('<f4'); T=np.concatenate(T); nt=len(T)
    if _rs is None: _rs=G.shader(RASTER,target='cs_6_0')
    ub=G.Buf(U); kb=G.Buf(np.full(W*H,0xffffffff,'<u4'))
    for B in range(0,nt,65536*4): G.run(_rs,[ub,kb],[W,H,nt,B],4096)
    K=kb.read('<u4').reshape(H,W); ub.drop(); kb.drop(); y,x=np.where(K!=0xffffffff); k=K[y,x]; t=(k&0xffffff).astype(np.int64)
    a,b,c=[U[3*t+j].astype(float)*[W,H] for j in range(3)]; p=np.stack([x,y],1)+.5
    v0,v1,v2=b-a,c-a,p-a; D=v0[:,0]*v1[:,1]-v1[:,0]*v0[:,1]; D=np.where(np.abs(D)<1e-12,1e-12,D); l1=(v2[:,0]*v1[:,1]-v1[:,0]*v2[:,1])/D; l2=(v0[:,0]*v2[:,1]-v2[:,0]*v0[:,1])/D
    l=np.stack([1-l1-l2,l1,l2],1); l=np.clip(l,0,1); l/=l.sum(1,keepdims=True)
    pos=sum(P[3*t+j]*l[:,j:j+1] for j in range(3)); nn=sum(N[3*t+j]*l[:,j:j+1] for j in range(3)); nn/=np.maximum(np.linalg.norm(nn,axis=1,keepdims=True),1e-9)
    g=np.cross(P[3*t+1]-P[3*t],P[3*t+2]-P[3*t]); g/=np.maximum(np.linalg.norm(g,axis=1,keepdims=True),1e-20); g*=np.sign((g*nn).sum(1,keepdims=True)+1e-9)
    ta=np.linalg.norm(np.cross(P[3*t+1]-P[3*t],P[3*t+2]-P[3*t]),axis=1)/np.maximum(np.abs(D),1e-9)            # square metres a texel
    # metres one texel to the right / down
    e1,e2=P[3*t+1]-P[3*t],P[3*t+2]-P[3*t]; du=(e1*v1[:,1:2]-e2*v0[:,1:2])/D[:,None]; dv=(-e1*v1[:,0:1]+e2*v0[:,0:1])/D[:,None]
    lim=lambda q:q*np.minimum(1,4*np.sqrt(ta)[:,None]/np.maximum(np.linalg.norm(q,axis=1,keepdims=True),1e-9)); du,dv=lim(du),lim(dv)
    return dict(du=du.astype('<f4'),dv=dv.astype('<f4'),W=W,H=H,x=x,y=y,pos=pos.astype('<f4'),n=nn.astype('<f4'),g=g.astype('<f4'),draw=T[t],inside=(k>>24)==0,size=np.sqrt(ta))
def nd(S,h):
    """ND's own four layers of the atlas"""
    lm=next(m['lm'] for m in S.M if m['lm'].get('LightColor')==h); r={}
    for k in ('LightDir','LightColor','BaseColor','BentNormal'): r[k]=L.atlas(lm[k]) if k in lm else None
    return r
def irr(ndl,x,y,N):
    d=ndl['LightDir'][y,x].astype(float)/255; D=d[:,:3]*2-1; return ndl['BaseColor'][y,x]+ndl['LightColor'][y,x]*np.clip((D*N).sum(1),0,None)[:,None],D,d[:,3]
