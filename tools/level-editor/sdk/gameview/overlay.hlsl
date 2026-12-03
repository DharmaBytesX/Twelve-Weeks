// editor markers and lines over the finished game picture
cbuffer K:register(b0,space2){row_major float4x4 VP;row_major float3x4 M;float4 COL;float4 RES;uint4 ST;};
struct V{float4 p:SV_Position;float3 n:N;};
V MeshVs(float3 p:POSITION,float3 n:NORMAL){V o;float3 w=mul(M,float4(p,1));o.p=mul(VP,float4(w,1));o.n=mul((float3x3)M,n);return o;}
float4 MeshPs(V i,bool f:SV_IsFrontFace):SV_Target{float3 n=normalize(i.n+1e-6);float l=(ST.x&8)?1:.62+.38*abs(dot(n,normalize(float3(.35,.8,.48))));return float4(COL.rgb*l,COL.a);}
// imported models and Project materials: the surface pictures of the level, in the game's packing
cbuffer L:register(b0,space2){row_major float4x4 LVP;row_major float3x4 LM;float4 LCOL;float3 LEYE;uint LOB;float4 LPRM;float4 LZ;};Texture2D<float> LZT:register(t2,space2);
Texture2D<float4> LTX:register(t1,space2);SamplerState LSM:register(s0,space2);
struct LV{float4 p:SV_Position;float3 n:N;float2 uv:U;float3 r:R;};
LV LitVs(float3 p:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD){LV o;float3 w=mul(LM,float4(p,1))-LEYE;o.p=mul(LVP,float4(w,1));o.n=mul((float3x3)LM,n);o.uv=uv;o.r=w;return o;}
struct LO{uint4 a:SV_Target0;uint4 b:SV_Target1;uint c:SV_Target2;float2 d:SV_Target3;float4 e:SV_Target4;float4 f:SV_Target5;uint4 g:SV_Target6;};
LO LitPs(LV i){LO o;float4 c=LCOL;if(LPRM.z>0)c*=LTX.Sample(LSM,i.uv);clip(c.a-LPRM.w);if(LZ.z>0){float a=LZ.y/(i.p.z-LZ.x),b=LZ.y/(LZT.Load(int3(i.p.xy,0))-LZ.x);clip(.02+.003*a-abs(a-b));}
 float3 gn=cross(ddx(i.r),ddy(i.r)),n=normalize(i.n+1e-6);if(dot(gn,i.r)>0)gn=-gn;if(dot(n,gn)<0)n=-n;
 n/=abs(n.x)+abs(n.y)+abs(n.z);float2 q=n.z>=0?n.xy:(1-abs(n.yx))*(n.xy>=0?1:-1);uint u=(uint)((q.x*.5+.5)*4095+.5),v=(uint)((q.y*.5+.5)*2047+.5);uint3 k=(uint3)(saturate(c.rgb)*255+.5);
 o.a=uint4(k.x|k.y<<8,k.z|0x8000,(u&255)|(v&255)<<8,(u&0xf00)|(v>>8&7)<<12|(uint)(LPRM.x*255+.5));o.b=uint4(0xbf00,LPRM.y>0?0x6000|(uint)(LPRM.y*31+.5)<<8:0x4000,0,252);o.c=0;o.d=0;o.e=float4(LOB>>11,LOB>>5&63,LOB&31,0);o.f=float4(1,0,0,0);o.g=0;return o;}
struct LN{float3 a;float3 b;uint c;float w;};StructuredBuffer<LN> LNS:register(t0,space2);
struct O{float4 p:SV_Position;float4 c:C;noperspective float d:D;nointerpolation float h:H;};
O LineVs(uint v:SV_VertexID,uint i:SV_InstanceID){O o;LN l=LNS[i];float4 A=mul(VP,float4(l.a,1)),B=mul(VP,float4(l.b,1));float e=.02;
 if(A.w<e&&B.w<e){o.p=float4(2,2,2,1);o.c=0;o.d=0;o.h=1;return o;}if(A.w<e)A=lerp(A,B,(e-A.w)/(B.w-A.w));else if(B.w<e)B=lerp(B,A,(e-B.w)/(A.w-B.w));
 float2 s=(B.xy/B.w-A.xy/A.w)*RES.xy*.5;float len=max(length(s),1e-4);float2 d=s/len,n=float2(-d.y,d.x);float h=max(l.w*RES.y*.5,.7)+.8;uint k=v==3?2:v==4?1:v==5?3:v;float4 q=(k&1)?B:A;float sg=(k&2)?1:-1;q.xy+=(n*sg*h)/(RES.xy*.5)*q.w;o.p=q;o.d=sg*h;o.h=h;o.c=float4(l.c&255,l.c>>8&255,l.c>>16&255,l.c>>24)/255;return o;}
float4 LinePs(O i):SV_Target{return float4(i.c.rgb,i.c.a*saturate(i.h-abs(i.d)));}
