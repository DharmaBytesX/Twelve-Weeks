// Lighting of the live game view: the game's deferred formulas as compute shaders.
cbuffer F:register(b0){
 float4 CR,CU,CF;              // camera axes; w = jx, jy, 0
 float3 EYE; float EV;
 float P00,P11,ZA,ZB;          // view depth = ZB/(z-ZA)
 uint W,H,FRAME,NPROBE;
 float3 SUN; float SUNR; float3 SUND; float IBL;
 float3 SKYM; float SKYH; float SKYR,SKYS,SKYG,CAO;
 float4 SC2,SC3;               // sky material rows 2 and 3
 float3 LO; float CELL; uint3 DIM; uint NLP;
 float4 AOF[32];               // 64 sample offsets (layer*16 + y*4 + x)
 uint NOBJ,ACC,HASSKY,DBG; uint2 VIS[64];
};
Texture2D<uint4> T0:register(t0),T1:register(t1);Texture2D<float4> T4:register(t2),T5:register(t3);Texture2D<float> Z:register(t4);
Texture2D<float2> DFG:register(t5);Texture2D<float4> SKYT:register(t6);StructuredBuffer<float4> OBJ:register(t7);
struct LP_{float3 p;float d[6];float3 u,a;float r[28];};StructuredBuffer<LP_> LPB:register(t8);StructuredBuffer<uint2> GRID:register(t9);StructuredBuffer<uint> LIST:register(t10);
struct PR{float4 i0,i1,i2;float3 inner;uint cube;float4 b0,b1,b2;float4 cap,lo,hi;};StructuredBuffer<PR> PROBE:register(t11);
Texture2D<float4> G9:register(t12);Texture2D<float> ZG:register(t13);
TextureCube<float4> CUBE[]:register(t0,space1);
RWTexture2D<float4> HDR:register(u0),OUTC:register(u1),ACCT:register(u3);RWStructuredBuffer<uint> HIST:register(u2);
SamplerState LC:register(s0),LW:register(s1),LA:register(s2);
float3 rel(float2 px,float z){float2 n=float2((px.x)/W*2-1,1-(px.y)/H*2);float d=ZB/(z-ZA);return d*(CF.xyz+CR.xyz*((n.x-CR.w)/P00)+CU.xyz*((n.y-CU.w)/P11));}
float3 octa(float x,float y){float n=1-abs(x)-abs(y);float a=n>=0?x:(1-abs(y))*(x>=0?1:-1),b=n>=0?y:(1-abs(x))*(y>=0?1:-1);return normalize(float3(a,b,n));}
float ssao(int2 p,float3 Pp,float3 N){
 float acc=0;[unroll]for(int f=0;f<16;f++){uint ix=(p.x+(f&3))&3,iy=(p.y+(f>>2))&3;float t=0;
  [unroll]for(int i=0;i<2;i++){float2 q[2];[unroll]for(int j=0;j<2;j++){uint k=(2*i+j)*16+iy*4+ix;float4 o4=AOF[k>>1];float2 o=(k&1)?o4.zw:o4.xy;float2 s=p+.5+6*o;
    float zz=Z.SampleLevel(LC,s/float2(W,H),0);float3 d=rel(s,zz)-Pp;float l=length(d),n=dot(N,d)/max(l,1e-6);float fall=1-l;q[j]=float2(fall,saturate(n)*fall*(n>0));}
   t+=q[0].x>0?(q[1].x>0?q[0].y+q[1].y:2*q[0].y):(q[1].x>0?2*q[1].y:0);}
  float c=saturate(1-.25*t);acc+=c*c;}
 return acc/16;}
void lpsh(float3 p,float4 ob,out float s[28]){
 int k;for(k=0;k<28;k++)s[k]=0;if(!NLP)return;
 int3 c=int3(floor((p-LO)/CELL));if(any(c<0)||any(c>=int3(DIM)))return;
 uint2 g=GRID[c.x+DIM.x*(c.y+DIM.y*c.z)];uint cnt=min(g.y,32);float3 v=p-ob.xyz;float3 vn=v/max(length(v),1e-6);float os=saturate(ob.w/6);float ws[32];
 for(k=0;k<32;k++)ws[k]=0;
 [loop]for(uint j=0;j<cnt;j++){uint ix=LIST[g.x+j];float3 lp=LPB[ix].p,lu=LPB[ix].u,la=LPB[ix].a;float3 dd=lp-p;float d2=dot(dd,dd);float3 q=lp-ob.xyz;float cc=.5*dot(vn,q/max(length(q),1e-6));
  float w=(cc+.5+(.5-cc)*os)*exp2(-d2/3);float3 rr=v*.25+ob.xyz-lp;float l=length(rr);float3 d=rr/max(l,1e-5);float x=dot(la,d),y=dot(cross(lu,la),d),z=dot(lu,d);
  float dx=x<0?LPB[ix].d[1]:LPB[ix].d[0],dy=y>=0?LPB[ix].d[2]:LPB[ix].d[3],dz=z>=0?LPB[ix].d[4]:LPB[ix].d[5];
  float D=saturate((dx*x*x+dy*y*y+dz*z*z)/max(x*x+y*y+z*z,1e-9)),m=.8*D,f=saturate((-.2+saturate(l/6)-m)/max(D-m,1e-9));
  ws[j]=d2>36?0:w*(D<1?1-f*f*(3-2*f):1);}
 float tw=0;[loop]for(uint e=0;e<cnt;e++){float we=ws[e];if(we>0){uint rank=0;[loop]for(uint h=0;h<cnt;h++)rank+=ws[h]>we;if(rank<10){uint ix=LIST[g.x+e];[unroll]for(k=0;k<28;k++)s[k]+=LPB[ix].r[k]*we;tw+=we;}}}
 tw=max(tw,1e-4);for(k=0;k<28;k++)s[k]/=tw;}
float3 shev(float3 c[9],float3 v){float x=v.x,y=v.y,z=v.z;return c[0]+c[1]*y+c[2]*z+c[3]*x+c[4]*x*y+c[5]*y*z+c[6]*(z*z*.946175-.315392)+c[7]*x*z+c[8]*(x*x-y*y);}
void probe(float3 P,float4 ob,float3 n,float3 c5,bool q,inout float3 t4,inout float3 t5,inout float3 L){
 float s[28];lpsh(P,ob,s);float3 c[9];
 [unroll]for(int k=0;k<3;k++){c[0][k]=s[4*k]*.282095;[unroll]for(int j=0;j<3;j++)c[1+j][k]=s[4*k+1+j]*.666669*.488602;
  c[4][k]=s[12+4*k]*.25*1.09255;c[5][k]=s[13+4*k]*.25*1.09255;c[6][k]=s[14+4*k]*.25;c[7][k]=s[15+4*k]*.25*1.09255;c[8][k]=s[24+k]*.25*.546274;}
 float3 d=float3(s[3]+s[7]+s[11],s[1]+s[5]+s[9],s[2]+s[6]+s[10]);float ln=length(d);d=ln>0?d/max(ln,1e-9):float3(1,0,0);
 float3 dc=max(saturate(1+dot(n,d))*.5,.01)*shev(c,d);float x=n.x,y=n.y,zz=n.z,dx=d.x,dy=d.y,dz=d.z;
 float f=.25+((dz*dz*.743124-.247708)*(zz*zz*.946175-.315392))+(dx*dx-dy*dy)*(x*x-y*y)*.234375+((dx*dz)*(x*zz)+(dx*dy)*(x*y)+(dy*dz)*(y*zz))*1.09255*.858086+(dx*x+dy*y+dz*zz)*1.02333*.488602;
 float3 tot=shev(c,n),hc=dc*f;const float3 l1=float3(.2125,.7154,.0721),l2=float3(.3,.59,.11);
 float3 amb=max(q?(dot(tot,l2)-dot(hc,l2))*tot/max(dot(tot,l1),1e-5):tot-hc,0);
 t4=q?amb*c5.y/max(dot(amb,l1),1e-5):amb*c5.x;t5=max(q?dc*c5.z/max(dot(dc,l1),1e-5):dc*c5.x,0);L=d;}
float3 ibl(float3 P,float3 N,float3 V,float rough,float2 ddx_){
 float3 R=normalize(2*dot(V,N)*N-V);float s=saturate(1-rough);float k=(sqrt(s)+rough)*s;float3 D=N+k*(R-N);float3 o=0,last=0;float rem=1;bool done=false;
 [loop]for(uint i=0;i<NPROBE;i++){if(!(VIS[i>>6][(i>>5)&1]>>(i&31)&1))continue;PR p=PROBE[i];if(any(P<p.lo.xyz)||any(P>p.hi.xyz))continue;float4 P1=float4(P,1);
  float3 a=abs(2*float3(dot(p.i0,P1),dot(p.i1,P1),dot(p.i2,P1)));if(any(a>=1))continue;
  float3 pl=2*float3(dot(p.b0,P1),dot(p.b1,P1),dot(p.b2,P1)),dl=2*float3(dot(p.b0.xyz,D),dot(p.b1.xyz,D),dot(p.b2.xyz,D));dl=dl==0?1e-5:dl;
  float3 t3=(sign(dl)-pl)/dl;float t=min(t3.x,min(t3.y,t3.z));float3 d=P+t*D-p.cap.xyz;
  float3 col=CUBE[NonUniformResourceIndex(p.cube)].SampleLevel(LC,d,rough*7).rgb;
  bool outer=any(a>p.inner);float w=1;if(outer){float3 z=1-max(a-p.inner,0)/(1-p.inner);w=z.x*z.y*z.z;}
  o+=col*w*rem;last=col;rem*=outer?1-w:1;if(!outer){done=true;break;}}
 if(!done)o+=last*rem;return o*IBL;}
float2 dfg(float r,float nv){return DFG.SampleLevel(LC,float2(saturate(r)*31+.5,saturate(nv)*31+.5)/32,0);}
float3 sunl(float3 alb,float metal,float ao,float r,float spec,float3 N,float3 V,float mask){
 if(!any(SUN>0))return 0;float ns=dot(N,SUND);float m=saturate(saturate(2*ao*ao-1+abs(ns))*saturate(mask-.004));float vn=dot(V,N);float3 Rf=2*vn*N-V,L10=SUND*10;float k=dot(Rf,L10);
 float3 c=Rf*k-L10;float q=saturate(SUNR/max(length(c),1e-7));float3 l=normalize(c*q+L10);float w=SUNR*.05,a=max(r,.06);a*=a;float e=a/clamp(a+w,1e-7,1);float3 h=normalize(l+V);
 float nl=saturate(dot(N,l)),nv=max(vn,1e-7),nh=saturate(dot(N,h)),a2=r*r,d=a2/max(nh*nh*(a2*a2-1)+1,1e-7);float3 F0=spec*.000313725;F0+=metal*(alb-F0);float f=pow(1-saturate(dot(h,l)),5);float g=r*.5+.5;g*=g;g*=g;
 float vis=.5/max(sqrt((nl-nl*g)*nl+g)*nv+sqrt((nv-nv*g)*nv+g)*nl,1e-9);float s=d*d*vis*e*e*saturate(ns/max(w,1e-7)*.5+.5)*nl;
 return SUN*m*((saturate(ns)*(1-metal))*alb+s*(f*(1-F0)+F0));}
float3 sky(float3 d){if(!HASSKY)return 0;d.y-=SKYH;d=normalize(d);float u=atan2(d.z,d.x)/6.2831853+SKYR/360,v=2*asin(clamp(d.y,-1,1))/3.14159265;float3 t=SKYT.SampleLevel(LW,float2(u,max(v,0)),0).rgb;
 float den=SC3.y-SC3.x;if(den==0)den=1e-6;float k=pow(1-saturate((d.y-SC3.x)/den),SC2.w);t+=saturate(k)*(SC2.xyz-t);t*=SKYM*SC3.z;float l=dot(t,float3(.3,.59,.11));t+=SKYS*(l-t);return pow(max(t,0),SKYG);}
float3 fix(float3 x){return (isnan(x)|isinf(x))?0:x;}
[numthreads(8,8,1)]void Light(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float z=Z[p];
 if(z>=1){HDR[p]=float4(sky(normalize(rel(p+.5,.9))),1);return;}
 uint4 t0=T0[p],t1=T1[p];float3 alb=pow(float3(t0.x&255,t0.x>>8,t0.y&255)/255.,2.2);
 float3 N=octa(((t0.z&255)|(t0.w&3840))*0.000488401-1,(((t0.w>>4)&1792)|(t0.z>>8))*0.00097704-1),L=octa((t1.z&255)*0.00784314-1,((t1.z>>8)&255)*0.00784314-1);
 float metal=(t1.y&8192)?((t1.y>>8)&31)/31.:0,gao=((t1.w>>2)&63)/63.,rough=(t0.w&255)/255.,spec=t0.y>>8;
 float3 r=rel(p+.5,z),P=r+EYE,V=-normalize(r),t4=fix(T4[p].rgb),t5=fix(T5[p].rgb);
 if(t1.x&32768){int3 ix=int3(round(t4));uint o=min(uint((ix.x<<11)|(ix.y<<5)|ix.z),NOBJ-1);probe(P,OBJ[o],N,t5,(t1.x&16384)!=0,t4,t5,L);}
 float ao=min(gao,ssao(p,r,N));float3 diff=((saturate(dot(N,L))*ao*(1-metal))*t5+((1-metal)*ao)*t4)*alb;
 float3 F0=spec*.000313725;F0+=metal*(alb-F0);float nv=dot(N,V);float2 e=dfg(rough,nv);float occ=min(saturate(ao-1+exp2(log2(max(nv+ao,1e-6))*rough)),((t1.x>>8)&63)/63.);
 float3 Rr=ibl(P,N,V,rough,0);float3 sp=max(0,e.x*F0+e.y)*Rr*occ;float3 c=(diff+sp+sunl(alb,metal,gao,rough,spec,N,V,(t1.y&255)/255.))*(1+(1-ao)*ao*CAO);
 if(DBG==1)c=alb;if(DBG==2)c=diff;if(DBG==3)c=Rr;if(DBG==4)c=ao;HDR[p]=float4(fix(c),1);}
[numthreads(8,8,1)]void Glass(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float4 g=G9[p];g=(isnan(g)|isinf(g))?0:g;if(g.a<=0)return;float3 c=HDR[p].rgb*(1-saturate(g.a))+g.rgb;float z=ZG[p];
 if(z<Z[p]){float3 o=rel(p+.5,z);int2 m=int2(W-1,H-1);
  #define R_(dx,dy) rel(clamp(p+int2(dx,dy),0,m)+.5,ZG[clamp(p+int2(dx,dy),0,m)])
  float3 a=R_(1,0)-o,b=o-R_(-1,0),e=R_(0,1)-o,f=o-R_(0,-1);float3 gx=dot(a,a)<dot(b,b)?a:b,gy=dot(e,e)<dot(f,f)?e:f;float3 n=cross(gx,gy);n/=max(length(n),1e-12);float3 V=-normalize(o);if(dot(n,V)<0)n=-n;
  float2 q=dfg(.1,dot(n,V));c+=max(0,q.x*.04+q.y)*ibl(o+EYE,n,V,.1,0);}
 HDR[p]=float4(fix(c),1);}
[numthreads(8,8,1)]void Hist(uint3 id:SV_DispatchThreadID){uint2 p=id.xy*2;if(p.x>=W||p.y>=H)return;float l=dot(HDR[p].rgb,float3(.3,.59,.11));float q=l>0?clamp(log2(max(l,1e-9)),-16,6):-16;uint o;InterlockedAdd(HIST[min(255,uint((q+16)/22*255.999))],1,o);}
[numthreads(8,8,1)]void Tone(uint3 id:SV_DispatchThreadID){
 uint2 p=id.xy;if(p.x>=W||p.y>=H)return;float3 x=max(HDR[p].rgb*exp2(EV),0);float3 y=(-0.75455*x-0.13182)/((x+0.90909)*x+0.13636)+0.96667;y=saturate(y<0.0031308?y*12.92:1.055*pow(max(y,1e-9),1/2.4)-0.055);
 float3 a=ACC>1?lerp(ACCT[p].rgb,y,1./ACC):y;ACCT[p]=float4(a,1);OUTC[p]=float4(a,1);}
