// editor markers and lines over the finished game picture
cbuffer K:register(b0,space2){row_major float4x4 VP;row_major float3x4 M;float4 COL;float4 RES;uint4 ST;};
struct V{float4 p:SV_Position;float3 n:N;};
V MeshVs(float3 p:POSITION,float3 n:NORMAL){V o;float3 w=mul(M,float4(p,1));o.p=mul(VP,float4(w,1));o.n=mul((float3x3)M,n);return o;}
float4 MeshPs(V i,bool f:SV_IsFrontFace):SV_Target{float3 n=normalize(i.n+1e-6);float l=(ST.x&8)?1:.62+.38*abs(dot(n,normalize(float3(.35,.8,.48))));return float4(COL.rgb*l,COL.a);}
// imported models and Project materials: the surface pictures of the level, in the game's packing
cbuffer L:register(b0,space2){row_major float4x4 LVP;float3 LEYE;uint LAT;float4 LZ;};Texture2D<float> LZT:register(t2,space2);   // LZ: depth terms, paint, number of the light centre
struct LI{uint mesh,rgba,style;float cut;int t[5];uint uvset;float occ,ns;float3 em;float p0;float xf[30];float2 p1;float4 m0,m1,m2,b;};StructuredBuffer<LI> LIS:register(t3,space2);
Texture2D<float4> LTX[]:register(t0,space5);SamplerState LSM:register(s0,space2);
struct LV{float4 p:SV_Position;float3 n:N;float4 uv:U;float3 r:R;};
LV LitVs(float3 p:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0,float2 uw:TEXCOORD1){LV o;LI q=LIS[LAT];float4 p4=float4(p,1);float3 w=float3(dot(q.m0,p4),dot(q.m1,p4),dot(q.m2,p4))-LEYE;o.p=mul(LVP,float4(w,1));
 float3x3 M=float3x3(q.m0.xyz,q.m1.xyz,q.m2.xyz);o.n=float3(dot(cross(M[1],M[2]),n),dot(cross(M[2],M[0]),n),dot(cross(M[0],M[1]),n));if(dot(M[0],cross(M[1],M[2]))<0)o.n=-o.n;o.uv=float4(uv,uw);o.r=w;return o;}
float2 luv(LI q,uint k,float4 uv){float2 a=(q.uvset>>k&1)?uv.zw:uv.xy;uint o=6*k;return float2(q.xf[o]*a.x+q.xf[o+1]*a.y+q.xf[o+2],q.xf[o+3]*a.x+q.xf[o+4]*a.y+q.xf[o+5]);}
float4 lpic(LI q,uint k,float4 uv){return q.t[k]>=0?LTX[q.t[k]].Sample(LSM,luv(q,k,uv)):1;}
float4 lbase(LI q,float4 uv){float4 c=float4(q.rgba&255,q.rgba>>8&255,q.rgba>>16&255,q.rgba>>24)/255*lpic(q,0,uv);clip(c.a-q.cut);return c;}
void LitZ(LV i){lbase(LIS[LAT],i.uv);}
struct LO{uint4 a:SV_Target0;uint4 b:SV_Target1;uint c:SV_Target2;float2 d:SV_Target3;float4 e:SV_Target4;float4 f:SV_Target5;uint4 g:SV_Target6;};
LO LitPs(LV i){LO o;LI q=LIS[LAT];float4 c=lbase(q,i.uv);if(LZ.z>0){float a=LZ.y/(i.p.z-LZ.x),b=LZ.y/(LZT.Load(int3(i.p.xy,0))-LZ.x);clip(.02+.003*a-abs(a-b));}
 float3 dx=ddx(i.r),dy=ddy(i.r),gn=cross(dx,dy),n=normalize(i.n+1e-9);if(dot(gn,i.r)>0)gn=-gn;bool back=dot(n,gn)<0;if(back)n=-n;
 if(q.t[1]>=0){float2 uv=luv(q,1,i.uv),ux=ddx(uv),uy=ddy(uv);float3 a=cross(dy,n),b=cross(n,dx),T=a*ux.x+b*uy.x,B=-(a*ux.y+b*uy.y);float l=max(dot(T,T),dot(B,B));
  if(l>0){float3 t=LTX[q.t[1]].Sample(LSM,uv).rgb*2-1;t.xy*=q.ns;float s=dot(cross(dx,dy),n)<0?-1:1;n=normalize((T*t.x+B*t.y)*(s*rsqrt(l))+n*max(t.z,.05));}}
 float4 mr=lpic(q,2,i.uv);float rough=saturate((q.style>>8&255)/255.*mr.g),metal=saturate((q.style>>16&255)/255.*mr.b),ao=q.t[4]>=0?saturate(1+q.occ*(lpic(q,4,i.uv).r-1)):1;float3 em=q.em;if(any(em>0))em*=pow(max(lpic(q,3,i.uv).rgb,0),2.2);
 n/=abs(n.x)+abs(n.y)+abs(n.z);float2 e=n.z>=0?n.xy:(1-abs(n.yx))*(n.xy>=0?1:-1);uint u=(uint)((e.x*.5+.5)*4095+.5),v=(uint)((e.y*.5+.5)*2047+.5);uint3 k=(uint3)(saturate(c.rgb)*255+.5);uint ob=asuint(LZ.w);
 o.a=uint4(k.x|k.y<<8,k.z|0x8000,(u&255)|(v&255)<<8,(u&0xf00)|(v>>8&7)<<12|(uint)(rough*255+.5));o.b=uint4(0xbf00,(metal>0?0x6000|(uint)(metal*31+.5)<<8:0x4000)|255,0,(uint)(ao*63+.5)<<2);o.c=0;o.d=0;o.e=float4(ob>>11,ob>>5&63,ob&31,0);o.f=float4(1,0,0,0);o.g=0;
 float mx=max(em.r,max(em.g,em.b)),mn=min(em.r,min(em.g,em.b));if(mx>0){float h=mx==mn?0:mx==em.r?(em.g-em.b)/(mx-mn):mx==em.g?2+(em.b-em.r)/(mx-mn):4+(em.r-em.g)/(mx-mn);if(h<0)h+=6;o.c=2;o.g=uint4((uint)(h/6*255+.5)|(uint)((1-mn/mx)*255+.5)<<8,0,f32tof16(mx),0);}return o;}
struct LN{float3 a;float3 b;uint c;float w;};StructuredBuffer<LN> LNS:register(t0,space2);
struct O{float4 p:SV_Position;float4 c:C;noperspective float d:D;nointerpolation float h:H;};
O LineVs(uint v:SV_VertexID,uint i:SV_InstanceID){O o;LN l=LNS[i];float4 A=mul(VP,float4(l.a,1)),B=mul(VP,float4(l.b,1));float e=.02;
 if(A.w<e&&B.w<e){o.p=float4(2,2,2,1);o.c=0;o.d=0;o.h=1;return o;}if(A.w<e)A=lerp(A,B,(e-A.w)/(B.w-A.w));else if(B.w<e)B=lerp(B,A,(e-B.w)/(A.w-B.w));
 float2 s=(B.xy/B.w-A.xy/A.w)*RES.xy*.5;float len=max(length(s),1e-4);float2 d=s/len,n=float2(-d.y,d.x);float h=max(l.w*RES.y*.5,.7)+.8;uint k=v==3?2:v==4?1:v==5?3:v;float4 q=(k&1)?B:A;float sg=(k&2)?1:-1;q.xy+=(n*sg*h)/(RES.xy*.5)*q.w;o.p=q;o.d=sg*h;o.h=h;o.c=float4(l.c&255,l.c>>8&255,l.c>>16&255,l.c>>24)/255;return o;}
float4 LinePs(O i):SV_Target{return float4(i.c.rgb,i.c.a*saturate(i.h-abs(i.d)));}
