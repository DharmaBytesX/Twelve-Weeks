// editor markers and lines over the finished game picture
cbuffer K:register(b0,space2){row_major float4x4 VP;row_major float3x4 M;float4 COL;float4 RES;uint4 ST;};
struct V{float4 p:SV_Position;float3 n:N;};
V MeshVs(float3 p:POSITION,float3 n:NORMAL){V o;float3 w=mul(M,float4(p,1));o.p=mul(VP,float4(w,1));o.n=mul((float3x3)M,n);return o;}
float4 MeshPs(V i,bool f:SV_IsFrontFace):SV_Target{float3 n=normalize(i.n+1e-6);float l=(ST.x&8)?1:.62+.38*abs(dot(n,normalize(float3(.35,.8,.48))));return float4(COL.rgb*l,COL.a);}
struct LN{float3 a;float3 b;uint c;float w;};StructuredBuffer<LN> LNS:register(t0,space2);
struct O{float4 p:SV_Position;float4 c:C;noperspective float d:D;nointerpolation float h:H;};
O LineVs(uint v:SV_VertexID,uint i:SV_InstanceID){O o;LN l=LNS[i];float4 A=mul(VP,float4(l.a,1)),B=mul(VP,float4(l.b,1));float e=.02;
 if(A.w<e&&B.w<e){o.p=float4(2,2,2,1);o.c=0;o.d=0;o.h=1;return o;}if(A.w<e)A=lerp(A,B,(e-A.w)/(B.w-A.w));else if(B.w<e)B=lerp(B,A,(e-B.w)/(A.w-B.w));
 float2 s=(B.xy/B.w-A.xy/A.w)*RES.xy*.5;float len=max(length(s),1e-4);float2 d=s/len,n=float2(-d.y,d.x);float h=max(l.w*RES.y*.5,.7)+.8;uint k=v==3?2:v==4?1:v==5?3:v;float4 q=(k&1)?B:A;float sg=(k&2)?1:-1;q.xy+=(n*sg*h)/(RES.xy*.5)*q.w;o.p=q;o.d=sg*h;o.h=h;o.c=float4(l.c&255,l.c>>8&255,l.c>>16&255,l.c>>24)/255;return o;}
float4 LinePs(O i):SV_Target{return float4(i.c.rgb,i.c.a*saturate(i.h-abs(i.d)));}
