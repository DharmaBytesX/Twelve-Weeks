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
 float4 PP[8],FG[12],HB[6],SM[3],EX,GR,GO;uint NLAMP;float3 DIRT;float4 SM2[3];   // picture and fog settings, see gameview.c
};cbuffer KC:register(b1){uint K;};
Texture2D<uint4> T0:register(t0),T1:register(t1);Texture2D<float4> T4:register(t2),T5:register(t3);Texture2D<float> Z:register(t4);
Texture2D<float2> DFG:register(t5);Texture2D<float4> SKYT:register(t6);StructuredBuffer<float4> OBJ:register(t7);
struct LP_{float3 p;float d[6];float3 u,a;float r[28];};StructuredBuffer<LP_> LPB:register(t8);StructuredBuffer<uint2> GRID:register(t9);StructuredBuffer<uint> LIST:register(t10);
struct PR{float4 i0,i1,i2;float3 inner;uint cube;float4 b0,b1,b2;float4 cap,lo,hi;};StructuredBuffer<PR> PROBE:register(t11);
Texture2D<float4> G9:register(t12);Texture2D<float> ZG:register(t13);Texture2D<float> SHM:register(t14);Texture3D<float4> LUT:register(t15);
Texture2D<uint> T2:register(t16);Texture2D<uint4> T6:register(t17);Texture2D<float4> GRAIN:register(t18),DIRTT:register(t22);
struct LAMP{float3 p;float R;float3 c;float fl;float3 d;float kind;float4 at;float cub,ca,cb,na;float nb,size,rmin,spec;float slot,k;float3 rx,ux;};StructuredBuffer<LAMP> LAMPS:register(t19);Texture2D<float> LSHM:register(t20),SHM2:register(t21);
TextureCube<float4> CUBE[]:register(t0,space1);
RWTexture2D<float4> HDR:register(u0),OUTC:register(u1),ACCT:register(u3);RWStructuredBuffer<uint> HIST:register(u2);RWStructuredBuffer<float4> BL:register(u4),FX:register(u5);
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
 int3 c=int3(floor((p-LO)/CELL));if(any(c<0)||any(c>=int3(DIM))){for(k=0;k<28;k++)s[k]=LPB[NLP-1].r[k];return;}
 uint2 g=GRID[c.x+DIM.x*(c.y+DIM.y*c.z)];uint cnt=min(g.y,32);float3 v=p-ob.xyz;float3 vn=v/max(length(v),1e-6);float os=saturate(ob.w/6);float ws[32];
 for(k=0;k<32;k++)ws[k]=0;
 [loop]for(uint j=0;j<cnt;j++){uint ix=LIST[g.x+j];float3 lp=LPB[ix].p,lu=LPB[ix].u,la=LPB[ix].a;float3 dd=lp-p;float d2=dot(dd,dd);float3 q=lp-ob.xyz;float cc=.5*dot(vn,q/max(length(q),1e-6));
  float w=(cc+.5+(.5-cc)*os)*exp2(-d2/3);float3 rr=v*.25+ob.xyz-lp;float l=length(rr);float3 d=rr/max(l,1e-5);float x=dot(la,d),y=dot(cross(lu,la),d),z=dot(lu,d);
  float dx=x<0?LPB[ix].d[1]:LPB[ix].d[0],dy=y>=0?LPB[ix].d[2]:LPB[ix].d[3],dz=z>=0?LPB[ix].d[4]:LPB[ix].d[5];
  float D=saturate((dx*x*x+dy*y*y+dz*z*z)/max(x*x+y*y+z*z,1e-9)),m=HB[4].y*D,f=saturate((HB[4].z+saturate(l/6)-m)/max(D-m,1e-9));
  ws[j]=d2>36?0:w*(D<1?1-f*f*(3-2*f):1);}
 float tw=0;[loop]for(uint e=0;e<cnt;e++){float we=ws[e];if(we>0){uint rank=0;[loop]for(uint h=0;h<cnt;h++)rank+=ws[h]>we;if(rank<10){uint ix=LIST[g.x+e];[unroll]for(k=0;k<28;k++)s[k]+=LPB[ix].r[k]*we;tw+=we;}}}
 if(tw>0){for(k=0;k<28;k++)s[k]/=tw;}else for(k=0;k<28;k++)s[k]=LPB[NLP-1].r[k];}   // no light point near: the map's default light
float3 shev(float3 c[9],float3 v){float x=v.x,y=v.y,z=v.z;return c[0]+c[1]*y+c[2]*z+c[3]*x+c[4]*x*y+c[5]*y*z+c[6]*(z*z*.946175-.315392)+c[7]*x*z+c[8]*(x*x-y*y);}
void probe(float3 P,float4 ob,float3 n,float3 c5,bool q,float trans,inout float3 t4,inout float3 t5,inout float3 L){
 float s[28];lpsh(P,ob,s);float3 c[9];
 [unroll]for(int k=0;k<3;k++){c[0][k]=s[4*k]*.282095;[unroll]for(int j=0;j<3;j++)c[1+j][k]=s[4*k+1+j]*.666669*.488602;
  c[4][k]=s[12+4*k]*.25*1.09255;c[5][k]=s[13+4*k]*.25*1.09255;c[6][k]=s[14+4*k]*.25;c[7][k]=s[15+4*k]*.25*1.09255;c[8][k]=s[24+k]*.25*.546274;}
 // strongest light direction as the surface sees it (only the half of the sky in front of it counts)
 float x=n.x,y=n.y,zz=n.z;float a[9];[unroll]for(int m=0;m<4;m++){a[m]=s[m]+s[4+m]+s[8+m];a[4+m]=s[12+m]+s[16+m]+s[20+m];}a[8]=s[24]+s[25]+s[26];float z2=zz*zz,xy=x*x-y*y;
 float3 d=float3(a[3]*(4.98503-1.66168*z2+1.66168*xy)-2.28824*x*a[6]+5.11665*a[0]*x+3.87298*(.858086*(a[1]*x*y+a[2]*x*zz)+1.02333*(a[7]*zz+a[4]*y+a[8]*x)),
  a[1]*(4.43113-2.23607*(.743124*z2-.247708+.743124*xy))-2.28824*y*a[6]+5.11665*a[0]*y+3.87298*(.858086*(a[3]*x*y+a[2]*y*zz)+1.02333*(a[4]*x+a[5]*zz-a[8]*y)),
  (a[6]*4.47214+5*a[0])*1.02333*zz+a[2]*3.32335*(z2+1)+3.87298*(.858086*(a[3]*x*zz+a[1]*y*zz)+1.02333*(a[5]*y+a[7]*x)));
 float3 dw=float3(a[3],a[1],a[2]);float ln=length(d),lw=length(dw);d=ln>0?d/max(ln,1e-9):float3(1,0,0);dw=lw>0?dw/max(lw,1e-9):float3(1,0,0);
 float3 dc=max(saturate(1+dot(n,dw))*.5,.01)*shev(c,d);float dx=d.x,dy=d.y,dz=d.z;
 float f=.25+((dz*dz*.743124-.247708)*(zz*zz*.946175-.315392))+(dx*dx-dy*dy)*(x*x-y*y)*.234375+((dx*dz)*(x*zz)+(dx*dy)*(x*y)+(dy*dz)*(y*zz))*1.09255*.858086+(dx*x+dy*y+dz*zz)*1.02333*.488602;
 float3 tot=shev(c,n),hc=dc*f;const float3 l1=float3(.2125,.7154,.0721),l2=float3(.3,.59,.11);
 float3 amb=max(q?(dot(tot,l2)-dot(hc,l2))*tot/max(dot(tot,l1),1e-5):tot-hc,0);
 t4=q?amb*c5.y/max(dot(amb,l1),1e-5):amb*c5.x;
 if(trans>0){float3 bk=0;[unroll]for(int u=0;u<3;u++)bk[u]=max(.31831*(s[4*u]*.886227-1.02333*(s[4*u+1]*y+s[4*u+2]*zz+s[4*u+3]*x)+.858086*(s[12+4*u]*x*y+s[13+4*u]*y*zz+s[15+4*u]*x*zz)+s[14+4*u]*(zz*zz*.743124-.247708)+s[24+u]*(x*x-y*y)*.429043),0);t4+=trans*(q?bk*c5.y/max(dot(bk,l1),1e-5):bk*c5.x);}
 t5=max(q?dc*c5.z/max(dot(dc,l1),1e-5):dc*c5.x,0);L=d;}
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
// how a surface kind answers light from L: plain, coated / wet (own normal for the paint under the coat), fuzzy, leaves (light through from behind)
struct MAT{float3 alb,N,Nd,V;float metal,rough,fz,trans;bool sn;};
float3 fuzz(MAT m,float nl,float3 L){float l=dot(m.alb,float3(.3,.59,.11)),nv=saturate(dot(m.Nd,m.V)),e=exp2(m.fz*-.360674*(1.2/(nv+.2))*((1-nv)*m.rough+1)),w=m.rough*.15,k=saturate((w+.15+nl)/(w+1.15)),k2=(k*k-k)*m.rough+k;
 return (((1-k2)*(1-e)+k2)*m.alb+(e*4*(1-k)*saturate(dot(-L,m.V))*k2)*(m.alb*2-l))*k;}
float coat(MAT m,float3 X,float nl){float xn=dot(m.N,X),a=1-saturate(xn),b=1-xn;a*=a;a*=a;float b2=b*b;return (nl*.2+.8+a*a*7)*(saturate(1.05-b2*b2*b)+.05);}
float3 direct(MAT m,float3 L){float n=dot(m.Nd,L),nl=saturate(n);float3 o=m.fz!=1?nl*(1-m.metal)*m.alb:0;if(m.sn)o*=coat(m,L,nl);
 if(m.trans>0){float l=dot(m.alb,float3(.3,.59,.11)),q=dot(m.V,L);q*=q;q*=q;o+=(m.alb-(l-m.alb)*.3)*(saturate(-n)*m.trans*(q*q*m.trans*.25+1));}
 return m.fz>0?lerp(o,fuzz(m,n,L),m.fz):o;}
float3 ambientk(MAT m){float3 o=m.fz!=1?(1-m.metal)*m.alb:0;if(m.sn)o*=coat(m,m.Nd,1);return m.fz>0?lerp(o,fuzz(m,1,m.Nd),m.fz):o;}
float2 dfg(float r,float nv){return DFG.SampleLevel(LC,float2(saturate(r)*31+.5,saturate(nv)*31+.5)/32,0);}
float3 sunl(MAT mt,float3 alb,float metal,float ao,float r,float spec,float3 N,float3 V,float mask){
 if(!any(SUN>0))return 0;float ns=dot(N,SUND);float m=saturate(saturate(2*ao*ao-1+abs(ns))*saturate(mask-.004));float vn=dot(V,N);float3 Rf=2*vn*N-V,L10=SUND*10;float k=dot(Rf,L10);
 float3 c=Rf*k-L10;float q=saturate(SUNR/max(length(c),1e-7));float3 l=normalize(c*q+L10);float w=SUNR*.05,a=max(r,.06);a*=a;float e=a/clamp(a+w,1e-7,1);float3 h=normalize(l+V);
 float nl=saturate(dot(N,l)),nv=max(vn,1e-7),nh=saturate(dot(N,h)),a2=r*r,d=a2/max(nh*nh*(a2*a2-1)+1,1e-7);float3 F0=spec*.000313725;F0+=metal*(alb-F0);float f=pow(1-saturate(dot(h,l)),5);float g=r*.5+.5;g*=g;g*=g;
 float vis=.5/max(sqrt((nl-nl*g)*nl+g)*nv+sqrt((nv-nv*g)*nv+g)*nl,1e-9);float s=d*d*vis*e*e*saturate(ns/max(w,1e-7)*.5+.5)*nl;
 return SUN*m*(direct(mt,SUND)+(1-mt.fz)*s*(f*(1-F0)+F0));}
float lampsh(LAMP l,float3 P,float3 N){   // lamp shadow picture, soft edges
 float3 d=P+N*.02-l.p;float z=max(dot(l.d,d),.1);bool bx=l.kind==1;float2 u=float2(-dot(l.rx,d),dot(l.ux,d))*(bx?float2(l.k,l.cb):l.k/z);if(any(abs(u)>=.99))return 1;
 float zf=l.R+.05,ref=bx?(z-.08)/l.R:zf/(zf-.05)*(1-.05/(z-.03));uint s=uint(l.slot);float2 t=float2(u.x*.5+.5,.5-u.y*.5)*512-.5;int2 b=int2(floor(t));float2 f=t-b;int2 o=int2(s&7,s>>3)*512;float v=0;
 for(int y=-1;y<=2;y++)for(int x=-1;x<=2;x++){float w=(x==-1?1-f.x:x==2?f.x:1)*(y==-1?1-f.y:y==2?f.y:1);v+=w*(LSHM.Load(int3(o+clamp(b+int2(x,y),0,511),0))>=ref);}return v/9;}
float3 lamps(MAT mt,float3 P,float3 N,float3 V,float ao,float r0,float spec){
 float3 o=0;[loop]for(uint i=0;i<NLAMP;i++){LAMP l=LAMPS[i];float3 q=l.p-P;float dp=-dot(q,l.d),d2=dot(q,q),d=max(sqrt(d2),1e-5),ed=1;if(l.kind==1){d=dp;d2=d*d;float2 e=abs(float2(dot(l.rx,q)*l.k,dot(l.ux,q)*l.cb));if(d<=0||any(e>1))continue;if(l.ca>0){float2 w=saturate((1-e)/(float2(l.k,l.cb)*l.ca));ed=w.x*w.y;}}if(d2>l.R*l.R)continue;float3 L=q/d;float dn=l.kind==2?dp:d;
  float at=ed*(l.nb>0?saturate((dn-l.na)/l.nb):dn>l.na)*saturate(l.at.z/((d*l.at.x+1)+(d*l.cub+l.at.y)*d2)+l.at.w);if(l.kind==2)at*=saturate(dot(L,l.d)*l.cb+l.ca);if(at<=0)continue;
  float sh=l.slot>=0?lampsh(l,P,N):(l.kind==1?1:saturate((ao-1)*(l.kind==2?.6:1)+1));if(sh<=0)continue;uint fl=uint(l.fl);float ns=dot(N,L);float3 c=0;
  if(fl&1)c=direct(mt,L);
  if(fl&2){float r=(1-l.rmin)*r0+l.rmin,vn=dot(V,N);float3 Rf=2*vn*N-V,m=Rf*dot(q,Rf)-q;float w=saturate(l.size/max(length(m),1e-7));float3 s=normalize(m*w+q);float g=l.size/max(d*2,1e-7),a=max(r,.06);a*=a;float e=a/max(saturate(a+g),1e-7);
   float3 h=normalize(s+V);float nl=saturate(dot(N,s)),nv=max(vn,1e-7),nh=saturate(dot(N,h)),a2=r*r,D=a2/max(nh*nh*(a2*a2-1)+1,1e-7);float3 F0=spec*.000313725;F0+=mt.metal*(mt.alb-F0);float f=pow(1-saturate(dot(h,s)),5),k=r*.5+.5;k*=k;k*=k;
   float vis=.5/max(sqrt((nl-nl*k)*nl+k)*nv+sqrt((nv-nv*k)*nv+k)*nl,1e-9);c+=(1-mt.fz)*(D*D*vis*e*e*l.spec*saturate(ns/max(g,1e-7)*.5+.5)*nl)*(f*(1-F0)+F0);}
  o+=l.c*(at*sh)*c;}
 return o;}
float3 domedir(float3 d){d=d*max(SC3.w,1);d.y-=SKYH;return normalize(d);}
float3 sky(float3 d){if(!HASSKY)return 0;d=domedir(d);float a=SKYH/6000,k0=-d.y*a;float3 q=d*(sqrt(max(k0*k0-a*a+1,0))-k0)-float3(0,a,0);float u=atan2(q.z,q.x)/6.2831853+SKYR/360,v=2*asin(clamp(q.y,-1,1))/3.14159265;float3 t=SKYT.SampleLevel(LW,float2(u,max(v,0)),0).rgb;
 float den=SC3.y-SC3.x;if(den==0)den=1e-6;float k=pow(1-saturate((d.y-SC3.x)/den),SC2.w);t+=saturate(k)*(SC2.xyz-t);t*=SKYM*SC3.z;float l=dot(t,float3(.3,.59,.11));t+=SKYS*(l-t);return pow(max(t,0),SKYG);}
float sunpcf(Texture2D<float> S,float3 u,float b){float2 t=float2(u.x*.5+.5,.5-u.y*.5)*2048-.5;int2 c=int2(floor(t));float2 f=t-c;float z=u.z-b,v=0;
 for(int y=-1;y<=2;y++)for(int x=-1;x<=2;x++){float w=(x==-1?1-f.x:x==2?f.x:1)*(y==-1?1-f.y:y==2?f.y:1);v+=w*(S.Load(int3(c+int2(x,y),0))>=z);}return v/9;}
// live sun shadow of a surface: the sharp picture near the camera, then the wide one
float sunshadow(float3 r,float3 N){float4 a=float4(r+N*.04,1),b=float4(r+N*.16,1);float3 u=float3(dot(SM2[0],a),dot(SM2[1],a),dot(SM2[2],a)),v=float3(dot(SM[0],b),dot(SM[1],b),dot(SM[2],b));
 if(all(abs(u.xy)<.97))return sunpcf(SHM2,u,.08/400);return all(abs(v.xy)<.99)?sunpcf(SHM,v,.25/400):1;}
float3 fix(float3 x){return (isnan(x)|isinf(x))?0:x;}
static const float3 STUDIOBG=float3(.0185,.0193,.0208);
[numthreads(8,8,1)]void Light(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float z=Z[p];
 if(DBG==14&&(z>=1||dot(rel(p+.5,z),rel(p+.5,z))>90000)){HDR[p]=float4(STUDIOBG,1);return;}
 if(z>=1){HDR[p]=float4(sky(normalize(rel(p+.5,.9))),1);return;}
 uint4 t0=T0[p],t1=T1[p];float3 alb=pow(float3(t0.x&255,t0.x>>8,t0.y&255)/255.,2.2);
 float3 N=octa(((t0.z&255)|(t0.w&3840))*0.000488401-1,(((t0.w>>4)&1792)|(t0.z>>8))*0.00097704-1),L=octa((t1.z&255)*0.00784314-1,((t1.z>>8)&255)*0.00784314-1);
 float metal=(t1.y&8192)?((t1.y>>8)&31)/31.:0,gao=((t1.w>>2)&63)/63.,rough=(t0.w&255)/255.,spec=t0.y>>8;
 float3 r=rel(p+.5,z),P=r+EYE,V=-normalize(r),t4=fix(T4[p].rgb),t5=fix(T5[p].rgb);
 uint t2=T2[p];MAT mt;mt.alb=alb;mt.N=mt.Nd=N;mt.V=V;mt.metal=metal;mt.rough=rough;mt.fz=(t2&8)?(t1.x&255)/255.:0;mt.trans=((t2&4)&&!(t1.y&8192))?((t1.y>>8)&31)/31.:0;mt.sn=(t2&32)!=0;if(mt.sn){uint n2=T6[p].y;mt.Nd=octa((n2&255)*0.00784314-1,(n2>>8)*0.00784314-1);}
 if(t1.x&32768){int3 ix=int3(round(t4));uint o=min(uint((ix.x<<11)|(ix.y<<5)|ix.z),NOBJ-1);probe(P,OBJ[o],N,t5,(t1.x&16384)!=0,(t2&132)==4?mt.trans:0,t4,t5,L);}
 float sunm=(t1.y&255)/255.;if(sunm>.004&&any(SUN>0))sunm*=sunshadow(r,N);
 float3 em=0;if((t2&2)&&!(t2&208)){uint4 t6=T6[p];float sa=(t6.x>>8&255)/255.,hu=(t6.x&255)*.0235294;em=((saturate(float3(abs(hu-3)-1,2-abs(hu-2),2-abs(hu-4)))-1)*sa+1)*f16tof32(t6.z);}
 float ao=min(gao,ssao(p,r,N));float3 diff=ao*(direct(mt,L)*t5+ambientk(mt)*t4);
 float3 F0=spec*.000313725;F0+=metal*(alb-F0);float nv=dot(N,V);float2 e=dfg(rough,nv);float occ=min(saturate(ao-1+exp2(log2(max(nv+ao,1e-6))*rough)),((t1.x>>8)&63)/63.);
 float3 Rr=ibl(P,N,V,rough,0);float3 sp=(1-mt.fz)*max(0,e.x*F0+e.y)*Rr*occ;float3 c=(diff+sp+sunl(mt,alb,metal,gao,rough,spec,N,V,sunm)+lamps(mt,P,N,V,ao,rough,spec))*(1+(1-ao)*ao*CAO)+em;
 if(DBG==1)c=alb;if(DBG==2)c=diff;if(DBG==3)c=Rr;if(DBG==4)c=ao;if(DBG==10)c=(t1.y&255)/255.;if(DBG==11)c=sunshadow(r,N);if(DBG==12)c=em;if(DBG==13)c=rough;
 if(DBG==14){float3 k1=normalize(-CF.xyz*.6+CU.xyz*.75-CR.xyz*.55),k2=normalize(-CF.xyz*.5+CU.xyz*.1+CR.xyz*.9),q=2*dot(V,N)*N-V;float h=N.y*.5+.5,hr=q.y*.5+.5;float env=lerp(.12,.75,hr*hr)+pow(saturate(dot(q,k1)),lerp(24,2,rough))*lerp(2.2,.5,rough);
  c=ao*(ambientk(mt)*lerp(.7,1.5,h)+direct(mt,k1)*2+direct(mt,k2)*.5)+(1-mt.fz)*max(0,e.x*F0+e.y)*env*2*occ+em;}
 HDR[p]=float4(fix(c),1);}
[numthreads(8,8,1)]void Glass(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float4 g=G9[p];g=(isnan(g)|isinf(g))?0:g;if(g.a<=0)return;float3 c=HDR[p].rgb*(1-saturate(g.a))+g.rgb;float z=ZG[p];
 if(z<Z[p]){float3 o=rel(p+.5,z);int2 m=int2(W-1,H-1);
  #define R_(dx,dy) rel(clamp(p+int2(dx,dy),0,m)+.5,ZG[clamp(p+int2(dx,dy),0,m)])
  float3 a=R_(1,0)-o,b=o-R_(-1,0),e=R_(0,1)-o,f=o-R_(0,-1);float3 gx=dot(a,a)<dot(b,b)?a:b,gy=dot(e,e)<dot(f,f)?e:f;float3 n=cross(gx,gy);n/=max(length(n),1e-12);float3 V=-normalize(o);if(dot(n,V)<0)n=-n;
  float2 q=dfg(.1,dot(n,V));c+=max(0,q.x*.04+q.y)*ibl(o+EYE,n,V,.1,0);}
 HDR[p]=float4(fix(c),1);}
[numthreads(8,8,1)]void Hist(uint3 id:SV_DispatchThreadID){uint2 p=id.xy*2;uint ed=min(uint(PP[7].w),min(W,H)/4);if(p.x>=W-ed||p.y>=H-ed||any(p<ed))return;float l=dot(HDR[p].rgb,float3(.3,.59,.11));float q=l>0?clamp(log2(max(l,1e-9)),-16,6):-16;uint o;InterlockedAdd(HIST[min(255,uint((q+16)/22*255.999))],1,o);}
// ---- fog: 100 x 57 x 64 cells along the view, depth of slice i = 2^((i+.5+8)/8)-2
float3 ambient(float3 p){   // light points near p, the map's default light where there are none
 if(!NLP)return EX.yzw;int3 c=int3(floor((p-LO)/CELL));if(any(c<0)||any(c>=int3(DIM)))return EX.yzw;
 uint2 g=GRID[c.x+DIM.x*(c.y+DIM.y*c.z)];uint cnt=min(g.y,32);float3 s=0;float tw=0;
 [loop]for(uint j=0;j<cnt;j++){uint ix=LIST[g.x+j];float3 rr=p-LPB[ix].p;float d2=dot(rr,rr);if(d2>36)continue;float w=exp2(-d2/4.5);if(w<1e-5)continue;s+=w*float3(LPB[ix].r[0],LPB[ix].r[4],LPB[ix].r[8]);tw+=w;}
 return tw>0?max(s/tw,0):EX.yzw;}
float sunvis(float3 r){float4 q=float4(r,1);float3 u=float3(dot(SM[0],q),dot(SM[1],q),dot(SM[2],q));if(any(abs(u.xy)>=.995))return 1;float2 t=float2(u.x*.5+.5,.5-u.y*.5)*2048-.5;int2 b=int2(floor(t));float2 f=t-b;float z=u.z-.4/400;
 float4 v=float4(SHM.Load(int3(b,0))>=z,SHM.Load(int3(b+int2(1,0),0))>=z,SHM.Load(int3(b+int2(0,1),0))>=z,SHM.Load(int3(b+1,0))>=z);return lerp(lerp(v.x,v.y,f.x),lerp(v.z,v.w,f.x),f.y);}
[numthreads(4,4,1)]void Fog(uint3 id:SV_DispatchThreadID){
 if(id.x>=100||id.y>=57)return;float3 j=ACC>1?frac(float3(.5,.5,.5)+ACC*float3(.7548777,.5698403,.6180340)):.5;
 float2 n=float2((id.x+j.x)/50-1,1-(id.y+j.y)/28.5);float3 dv=CF.xyz+CR.xyz*(n.x/P00)+CU.xyz*(n.y/P11);float len=length(dv);float3 vd=dv/len,tr=-SUND;
 float sd=dot(vd,tr),s3=sd*sd*abs(sd),ph=(sd<0?s3*(.75*.7-.125):s3*(.3*.75-.125))+.125;bool sun=any(FG[9].xyz>0);
 float T=1;float3 acc=0;
 [loop]for(uint i=0;i<64;i++){float e=exp2((i+j.z+8)/8),z=e-2;float3 r=dv*z,P=EYE+r;float dist=z*len,h2=length(r.xz);
  float v=1-saturate(max(0,abs(FG[2].y-P.y)-FG[2].w)*FG[2].z),k=1-saturate(max(0,abs(FG[4].y-P.y)-FG[4].w)*FG[4].z);
  float ds=FG[1].y*exp2((FG[1].z-P.y)*FG[1].w)+saturate((FG[1].x-P.y)*.0625)*FG[0].w+v*v*FG[2].x*saturate((h2+16-FG[3].x)*.0625)*saturate((FG[3].y-h2)*.125);
  float sk=k*k*FG[4].x*saturate((FG[5].y-h2)*.0078125)*saturate((16-FG[5].x+h2)*.0625);sk=sk>.001?sk:0;
  float den=min(1,2*saturate(ds+saturate(sk))*saturate((8-FG[5].z+dist)*.25))*FG[0].x;
  float3 L=ambient(P)*(saturate((4-FG[5].w+dist)*.25)*lerp(FG[6].xyz,FG[7].xyz,saturate(sk*50)));
  if(sun){float3 pt=normalize(r-tr*1024);float c=saturate((FG[7].w-dist)*.25)*(FG[11].x>0?saturate(FG[11].x*(P.y-FG[10].w)):1)*saturate((dot(pt,-tr)-FG[10].x)*1024)*saturate((4-FG[6].w+dist)*.25);
   if(FG[10].z>0)c*=pow(max(1e-4,saturate((-FG[10].y+dot(vd,pt))/(1-FG[10].y))),FG[10].z);float nb=saturate((FG[8].w-h2*h2)*.03125*saturate((FG[9].w-P.y)*.25))*(FG[3].w-1)+1;
   if(c>0){float sv=sunvis(r);L+=FG[9].xyz*(ph*c*nb*nb*sv*sv);}}
  float s=max(saturate(FG[0].z/max(T,1e-4)),exp(-.94*saturate(den*FG[0].y)*(e*.693147/8)));
  acc+=L*FG[8].xyz*((1-s)*T);T*=s;FX[id.x+100*(id.y+57*i)]=float4(fix(acc),T);}}
float4 fogat(float2 uv,float z){float3 t=float3(uv*float2(100,57),saturate((8*log2(z+2)-8)/64)*64)-.5;int3 b=int3(floor(t));float3 f=t-b;float4 o=0;
 for(int k=0;k<8;k++){int3 d=int3(k&1,(k>>1)&1,k>>2);int3 q=clamp(b+d,0,int3(99,56,63));float3 w=lerp(1-f,f,float3(d));o+=FX[q.x+100*(q.y+57*q.z)]*(w.x*w.y*w.z);}return o;}
float3 skymap(float3 d){return sky(d);}
[numthreads(8,8,1)]void FogApply(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float z=Z[p];bool far_=z>=1;float3 r=rel(p+.5,far_?.9:z),d=normalize(r);float vz=far_?1e6:ZB/(z-ZA);float3 c=HDR[p].rgb;
 float w1=HB[1].w>0?1-saturate((d.y-HB[0].w)/HB[1].x):0,w2=HB[3].w>0?1-saturate((d.y-HB[2].w)/HB[3].x):0;if(!far_){w1*=saturate((vz-HB[1].y)/HB[1].z);w2*=saturate((vz-HB[3].y)/HB[3].z);}w1*=w1;w2=min(HB[3].w,w2);
 if(w1>.001||w2>.001){float3 t=skymap(d);c=lerp(c,t*HB[0].xyz,w1);c=lerp(c,HB[2].xyz*lerp(1,t,HB[4].x),w2);}
 float4 f=fogat((p+.5)/float2(W,H),vz);if(FG[0].x<.5)f=float4(0,0,0,1);
 if(far_)c=c*lerp(1,f.w,FG[3].z)+f.rgb*FG[3].z;else{float s=saturate((vz-HB[5].z)/HB[5].w);c+=(HB[5].x-c+(HB[5].y-HB[5].x)*c)*s;c=c*f.w+f.rgb;}
 if(DBG==14)c=HDR[p].rgb;if(DBG==6)c=f.rgb;if(DBG==7)c=1-f.w;if(DBG==9)c=sunvis(r);HDR[p]=float4(fix(c),1);}
// ---- bloom: six blurred sizes from 1/4 of the picture down, all in one buffer (second half = scratch)
uint2 bsz(uint k){return max(uint2(W,H)>>(k+2),1);}
uint bof(uint k){uint o=0;for(uint i=0;i<k;i++){uint2 s=bsz(i);o+=s.x*s.y;}return o;}
float4 bld4(uint o,uint2 s,int2 p){uint2 q=clamp(p,0,int2(s)-1);return BL[o+q.x+s.x*q.y];}
float3 bld(uint o,uint2 s,int2 p){return bld4(o,s,p).rgb;}
float4 blin(uint o,uint2 s,float2 t){t-=.5;int2 b=int2(floor(t));float2 f=t-b;return lerp(lerp(bld4(o,s,b),bld4(o,s,b+int2(1,0)),f.x),lerp(bld4(o,s,b+int2(0,1)),bld4(o,s,b+1),f.x),f.y);}
float4 bcub4(uint k,uint o,float2 uv){uint2 s=bsz(k);float2 t=uv*s-.5;float2 b=floor(t),f=t-b,g=1-f;
 float2 w0=g*g*g/6,w1=(4-6*f*f+3*f*f*f)/6,w3=f*f*f/6,w2=1-w0-w1-w3;float4 c=0;
 for(int y=0;y<4;y++){float wy=y==0?w0.y:y==1?w1.y:y==2?w2.y:w3.y;for(int x=0;x<4;x++)c+=bld4(o,s,int2(b)+int2(x,y)-1)*(wy*(x==0?w0.x:x==1?w1.x:x==2?w2.x:w3.x));}return c;}
float3 bcub(uint k,float2 uv){return bcub4(k,bof(k),uv).rgb;}
float3 hdr(int2 p){return HDR[clamp(p,0,int2(W,H)-1)].rgb;}
float4 bsrc(int2 q){float3 c=0;float sk=0;for(int m=0;m<4;m++){int2 p=q*2+int2(m&1,m>>1);c+=hdr(p);sk+=Z[clamp(p,0,int2(W,H)-1)]>=1;}c*=.25;
 float l0=max(exp2(EV)*dot(c,float3(.2125,.7154,.0721)),0),l=min(l0*lerp(1,PP[1].y,sk*.25),PP[0].w),k=max(l-PP[0].z,0);float o=PP[0].y*l;if(k>0)o=max(o,PP[0].x*k);return float4(c*(o/max(l,1e-6)),min(l0,DIRT.y)*DIRT.x);}
float blw(uint k){return k==0?PP[1].z:k==1?PP[1].w:PP[2][k-2];}
[numthreads(8,8,1)]void Bloom(uint3 id:SV_DispatchThreadID){
 uint op=K&255,lv=K>>8;uint2 s=bsz(lv);if(any(id.xy>=s))return;uint o=bof(lv),half_=bof(6);int2 p=id.xy;uint at=p.x+s.x*p.y;float4 c=0;
 if(op==0){if(lv==0){for(int k=0;k<4;k++)c+=bsrc(p*2+int2(k&1,k>>1));c*=.25;}else{uint2 s1=bsz(lv-1);c=blin(bof(lv-1),s1,(p+.5)*s1/float2(s));}BL[o+at]=float4(fix(c.rgb),fix(c.w).x);}
 else if(op<3){uint src=op==1?o:o+half_,dst=op==1?o+half_:o;float2 d=op==1?float2(1,0):float2(0,1),t=p+.5;c=blin(src,s,t)*.227027+(blin(src,s,t+d*1.384615)+blin(src,s,t-d*1.384615))*.316216+(blin(src,s,t+d*3.230769)+blin(src,s,t-d*3.230769))*.070270;BL[dst+at]=c;}
 else{if(lv==4)BL[o+half_+at]=BL[o+at];c.rgb=bcub(lv+1,(p+.5)/float2(s))*((lv==4?blw(5):1)*1.5)+bld(o,s,p)*blw(lv);BL[o+at]=float4(c.rgb,1);}}
[numthreads(8,8,1)]void Tone(uint3 id:SV_DispatchThreadID){
 int2 p=id.xy;if(p.x>=(int)W||p.y>=(int)H)return;float ex=exp2(EV);float3 c=hdr(p);float2 uv=(p+.5)/float2(W,H);
 if(DBG!=8&&DBG!=14){
  float3 q=4*c-hdr(p+int2(1,0))-hdr(p-int2(1,0))-hdr(p+int2(0,1))-hdr(p-int2(0,1));c=max(c+sign(q)*.055*min(abs(q),PP[4].y/ex),0);
  float z=Z[p];if(PP[4].z>0&&z<1){float d=ZB/(z-ZA);if(d>PP[4].z){float e=(d-PP[4].z)/d;e=PP[4].w*e*e;e=saturate(e*e);float3 a=0;for(int k=0;k<9;k++)if(k!=4){float2 t=p+.5+float2(k%3-1,k/3-1)*(1+.75*e)-.5;int2 b=int2(floor(t));float2 f=t-b;a+=lerp(lerp(hdr(b),hdr(b+int2(1,0)),f.x),lerp(hdr(b+int2(0,1)),hdr(b+1),f.x),f.y);}c=lerp(c,a/8,e);}}
  float3 bm=bcub(0,uv)*1.5;
  if(DIRT.x>0){float2 q=.5-uv,r=q*float2(1,.5625);float r2=dot(r,r)*4;float4 g=bcub4(4,bof(6)+bof(4),(r2*r+q)*.25+.5);bm+=g.rgb*(g.w/max(dot(g.rgb,float3(.2125,.7154,.0721)),1e-5))*DIRTT.SampleLevel(LC,(uv-.5)*DIRT.z+.5,0).rgb;}   // light on a dirty lens
  c+=bm*(1-saturate(c/PP[1].x));
  float s=saturate((1-length((uv-.5)*PP[3].xy)*2)*PP[3].z);s=s*s*(3-2*s);c*=lerp(PP[3].w,1,s);
  float l=dot(c,float3(.2125,.7154,.0721)),ds=PP[4].x;if(PP[7].y>0){float k=saturate(1-l/PP[7].y);ds+=k*k*(max(PP[7].z,ds)-ds);}c=lerp(c,l,ds);
  if(PP[5].x>0){float dy=normalize(rel(p+.5,.9)).y;c*=(pow(saturate(1-(dy-PP[5].z)*PP[5].w),PP[5].y)-1)*PP[5].x+1;}}
 float3 x=max(c*ex,0);bool lut_=DBG!=8&&DBG!=14&&(PP[6].x>0||PP[6].y>0),raw_=lut_&&PP[6].w<2;float3 y=raw_?x:(-0.75455*x-0.13182)/((x+0.90909)*x+0.13636)+0.96667;y=y<0.0031308?y*12.92:1.055*pow(max(y,1e-9),1/2.4)-0.055;if(!raw_)y=saturate(y);
 if(lut_){float3 s=y*PP[6].w,u=(raw_?saturate((max(pow(max(s,1e-9),.75)-1,0)+saturate(s))/PP[6].w*.5):y)*.96875+.015625;
  float3 a=PP[6].x>0?LUT.SampleLevel(LC,float3(u.xy,(PP[6].x-1+u.z)/PP[7].x),0).rgb:y,b=PP[6].y>0?LUT.SampleLevel(LC,float3(u.xy,(PP[6].y-1+u.z)/PP[7].x),0).rgb:y;y=lerp(a,b,PP[6].z);}
 float3 a=ACC>1?lerp(ACCT[p].rgb,y,1./ACC):y;ACCT[p]=float4(a,1);
 if(GR.x>0&&DBG==0){float3 n=GRAIN.SampleLevel(LW,frac(uv*GO.xy+GO.zw),0).rgb-.5,v=saturate(a);a=saturate(a+n*(GR.x*.3)*(v*(GR.z-1)+1)*(v*(1-GR.y)+GR.y)*((1-v*4*(1-v))*(1-GR.w)+GR.w)*sqrt(saturate(v*4*(1-v))));}
 OUTC[p]=float4(a,1);}
