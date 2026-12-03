"""BC6H / BC7 block compression on the graphics card, and Game view texture files (16-byte head, mips in copy order)."""
import struct,numpy as np,lbgpu as G
SRC='''
RWStructuredBuffer<float> PX:register(u0);RWStructuredBuffer<uint4> OUT:register(u1);cbuffer C:register(b0){uint N,BASE,FMT;};
static const int W4[16]={0,4,9,13,17,21,26,30,34,38,43,47,51,55,60,64};
static uint4 O;static uint at;
void put(uint v,uint n){uint w=at>>5,s=at&31;O[w]|=v<<s;if(s+n>32)O[w+1]|=v>>(32-s);at+=n;}
float3 toc(float3 f){uint3 h=f32tof16(clamp(f,0,65504));return min(float3(h)*64./31.,65535);}
int unq(int x){return x==0?0:x==1023?65535:((x<<16)+32768)>>10;}
int qn(float c){int x=clamp(int(floor(c/64.)),0,1023),b=x;float e=abs(unq(x)-c);for(int d=-1;d<=2;d++){int y=clamp(x+d,0,1023);float q=abs(unq(y)-c);if(q<e){e=q;b=y;}}return b;}
// mode 5: colour (7 bits, 4 steps) and alpha (8 bits, 4 steps) apart
static const int W2[4]={0,21,43,64};
float mode5(float4 c[16],out uint4 R){float3 m=0;float al=255,ah=0;int i,j;for(i=0;i<16;i++){m+=c[i].rgb;al=min(al,c[i].a);ah=max(ah,c[i].a);}m/=16;float3x3 cv=0;for(i=0;i<16;i++){float3 d=c[i].rgb-m;cv+=float3x3(d.x*d,d.y*d,d.z*d);}
 float3 ax=float3(1,1.01,.99);for(i=0;i<12;i++){ax=mul(cv,ax);float l=max(abs(ax.x),max(abs(ax.y),abs(ax.z)));if(l<1e-9){ax=1;break;}ax/=l;}ax=normalize(ax);float lo=1e9,hi=-1e9;for(i=0;i<16;i++){float t=dot(c[i].rgb-m,ax);lo=min(lo,t);hi=max(hi,t);}
 float3 e0=m+lo*ax,e1=m+hi*ax;int3 q0=0,q1=0,b0=0,b1=0;uint ix[16],bx[16];float be=1e30;
 for(int it=0;it<4;it++){q0=clamp(int3(round(clamp(e0,0,255)*127/255.)),0,127);q1=clamp(int3(round(clamp(e1,0,255)*127/255.)),0,127);int3 u0=(q0<<1)|(q0>>6),u1=(q1<<1)|(q1>>6);float er=0;
  for(i=0;i<16;i++){float b=1e30;for(j=0;j<4;j++){float3 v=((64-W2[j])*u0+W2[j]*u1+32)>>6;v-=c[i].rgb;float e=dot(v,v);if(e<b){b=e;ix[i]=j;}}er+=b;}
  if(er<be){be=er;b0=q0;b1=q1;bx=ix;}float aa=0,ab=0,bb=0;float3 xa=0,xb=0;for(i=0;i<16;i++){float b=W2[ix[i]]/64.,a=1-b;aa+=a*a;ab+=a*b;bb+=b*b;xa+=a*c[i].rgb;xb+=b*c[i].rgb;}float dt=aa*bb-ab*ab;if(abs(dt)<1e-6)break;e0=(bb*xa-ab*xb)/dt;e1=(aa*xb-ab*xa)/dt;}
 int a0=int(round(al)),a1=int(round(ah));uint ai[16];float ea=0;for(i=0;i<16;i++){float b=1e30;for(j=0;j<4;j++){float v=((64-W2[j])*a0+W2[j]*a1+32)>>6;v-=c[i].a;v*=v;if(v<b){b=v;ai[i]=j;}}ea+=b;}
 if(bx[0]>=2){int3 t=b0;b0=b1;b1=t;for(i=0;i<16;i++)bx[i]=3-bx[i];}if(ai[0]>=2){int t=a0;a0=a1;a1=t;for(i=0;i<16;i++)ai[i]=3-ai[i];}
 O=0;at=0;put(32,6);put(0,2);for(i=0;i<3;i++){put(b0[i],7);put(b1[i],7);}put(a0,8);put(a1,8);put(bx[0],1);for(i=1;i<16;i++)put(bx[i],2);put(ai[0],1);for(i=1;i<16;i++)put(ai[i],2);R=O;return be+ea;}
[numthreads(64,1,1)]void main(uint3 id:SV_DispatchThreadID){uint k=id.x+BASE;if(k>=N)return;float4 c[16];float4 m=0;int i;
 for(i=0;i<16;i++){uint o=(k*16+i)*4;float4 p=float4(PX[o],PX[o+1],PX[o+2],PX[o+3]);c[i]=FMT==98?saturate(p)*255:float4(toc(p.rgb),0);m+=c[i];}m/=16;
 float4x4 cv=0;for(i=0;i<16;i++){float4 d=c[i]-m;cv+=float4x4(d.x*d,d.y*d,d.z*d,d.w*d);}
 float4 ax=float4(1,1.01,.99,.5);for(i=0;i<12;i++){ax=mul(cv,ax);float l=max(abs(ax.x),max(abs(ax.y),max(abs(ax.z),abs(ax.w))));if(l<1e-9){ax=float4(1,1,1,0);break;}ax/=l;}ax=normalize(ax);
 float lo=1e9,hi=-1e9;for(i=0;i<16;i++){float t=dot(c[i]-m,ax);lo=min(lo,t);hi=max(hi,t);}float4 e0=m+lo*ax,e1=m+hi*ax;
 float mxv=FMT==98?255:65535;uint ix[16];int4 q0,q1;uint p0=0,p1=0;float be=1e30;uint bix[16];int4 bq0=0,bq1=0;uint bp0=0,bp1=0;
 for(int it=0;it<4;it++){e0=clamp(e0,0,mxv);e1=clamp(e1,0,mxv);
  if(FMT==98){ // mode 6: 7 bits + shared low bit
   float4 b0=0,b1=0;float er0=1e9,er1=1e9;for(uint p=0;p<2;p++){int4 q=clamp(int4(round((e0-p)/2)),0,127);float4 d=q*2+p-e0;float e=dot(d,d);if(e<er0){er0=e;q0=q;p0=p;}q=clamp(int4(round((e1-p)/2)),0,127);d=q*2+p-e1;e=dot(d,d);if(e<er1){er1=e;q1=q;p1=p;}}}
  else{q0=int4(qn(e0.x),qn(e0.y),qn(e0.z),0);q1=int4(qn(e1.x),qn(e1.y),qn(e1.z),0);}
  int4 u0=FMT==98?q0*2+int(p0):int4(unq(q0.x),unq(q0.y),unq(q0.z),0),u1=FMT==98?q1*2+int(p1):int4(unq(q1.x),unq(q1.y),unq(q1.z),0);
  float err=0;for(i=0;i<16;i++){float b=1e30;for(int j=0;j<16;j++){float4 v=((64-W4[j])*u0+W4[j]*u1+32)>>6;v-=c[i];float e=dot(v,v);if(e<b){b=e;ix[i]=j;}}err+=b;}
  if(err<be){be=err;bq0=q0;bq1=q1;bp0=p0;bp1=p1;bix=ix;}
  float aa=0,ab=0,bb=0;float4 xa=0,xb=0;for(i=0;i<16;i++){float b=W4[ix[i]]/64.,a=1-b;aa+=a*a;ab+=a*b;bb+=b*b;xa+=a*c[i];xb+=b*c[i];}float dt=aa*bb-ab*ab;if(abs(dt)<1e-6)break;e0=(bb*xa-ab*xb)/dt;e1=(aa*xb-ab*xa)/dt;}
 if(bix[0]>=8){int4 t=bq0;bq0=bq1;bq1=t;uint u=bp0;bp0=bp1;bp1=u;for(i=0;i<16;i++)bix[i]=15-bix[i];}
 O=0;at=0;if(FMT==98){put(64,7);for(i=0;i<4;i++){put(bq0[i],7);put(bq1[i],7);}put(bp0,1);put(bp1,1);}
 else{put(3,5);put(bq0.x,10);put(bq0.y,10);put(bq0.z,10);put(bq1.x,10);put(bq1.y,10);put(bq1.z,10);}
 put(bix[0],3);for(i=1;i<16;i++)put(bix[i],4);uint4 R=O;if(FMT==98){uint4 r5;float e5=mode5(c,r5);if(e5<be)R=r5;}OUT[k]=R;}
'''
_p=None
def encode(im,fmt):
    """picture (h,w,3 or 4) floats (0..1 for 98) -> block bytes, row by row"""
    global _p
    if _p is None: _p=G.shader(SRC)
    h,w=im.shape[:2]; H,W=(h+3)//4*4,(w+3)//4*4
    if (H,W)!=(h,w): im=np.pad(im,((0,H-h),(0,W-w),(0,0)),mode='edge')
    if im.shape[2]==3: im=np.concatenate([im,np.ones((H,W,1),im.dtype)],2)
    b=im.astype('<f4').reshape(H//4,4,W//4,4,4).transpose(0,2,1,3,4).reshape(-1); n=H*W//16; p=G.Buf(np.ascontiguousarray(b)); o=G.Buf(16*n)
    for k in range(0,n,65536): G.run(_p,[p,o],[n,k,fmt],1024)
    r=o.read('<u4').tobytes()[:16*n]; p.drop(); o.drop(); return r
def mips(im,n):
    r=[im]
    while len(r)<n: a=r[-1]; h,w=max(1,a.shape[0]//2),max(1,a.shape[1]//2); r.append(a[:h*2,:w*2].reshape(h,2,w,2,-1).mean((1,3)) if a.shape[0]>1 and a.shape[1]>1 else a[:h,:w])
    return r
def layout(levels):
    """[(h,w)] -> [(offset, pitch, row bytes, rows)] and the size"""
    at=0; r=[]
    for h,w in levels: at=(at+511)&~511; rb=(w+3)//4*16; p=(rb+255)&~255; n=(h+3)//4; r.append((at,p,rb,n)); at+=p*(n-1)+rb
    return r,at
def write(f,im,fmt,n=1):
    m=mips(im.astype(np.float32),n); lay,size=layout([a.shape[:2] for a in m]); out=bytearray(size)
    for a,(at,p,rb,k) in zip(m,lay):
        d=encode(a,fmt)
        for y in range(k): out[at+y*p:at+y*p+rb]=d[y*rb:y*rb+rb]
    open(f,'wb').write(struct.pack('<4I',fmt,n,im.shape[1],im.shape[0])+out)
def blocks(f):
    """top picture of a Game view file -> (fmt, w, h, tight block bytes)"""
    b=open(f,'rb').read(); fmt,n,w,h=struct.unpack_from('<4I',b); rb=(w+3)//4*16; p=(rb+255)&~255; k=(h+3)//4; return fmt,w,h,b''.join(b[16+p*y:16+p*y+rb] for y in range(k))
def patch(src,dst,im,ch):
    """texture file src with the changed texels (mask ch) taken from picture im; blocks without a change keep their bytes"""
    b=bytearray(open(src,'rb').read()); fmt,n,w,h=struct.unpack_from('<4I',b); lay,_=layout([(max(1,h>>k),max(1,w>>k)) for k in range(n)]); fm=98 if fmt in (97,98,99) else 95; a=im; m=ch
    for k in range(n):
        if k: hh,ww=a.shape[0]//2,a.shape[1]//2; a=a[:hh*2,:ww*2].reshape(hh,2,ww,2,-1).mean((1,3)); m=m[:hh*2,:ww*2].reshape(hh,2,ww,2).any((1,3))
        H,W=a.shape[:2]
        if H%4 or W%4: break
        bm=m.reshape(H//4,4,W//4,4).any((1,3)); by,bx=np.where(bm); blk=a.reshape(H//4,4,W//4,4,-1).transpose(0,2,1,3,4)[by,bx]; st=np.ascontiguousarray(blk).transpose(1,0,2,3).reshape(4,-1,blk.shape[-1])
        if not len(bx): break
        e=np.frombuffer(encode(st,fm),np.uint8).reshape(-1,16); at,p,rb,_r=lay[k]; B=np.frombuffer(b,np.uint8).copy() if 0 else None
        o=16+at+by*p+bx*16; v=np.frombuffer(memoryview(b),np.uint8); v=np.array(v); v[(o[:,None]+np.arange(16)).ravel()]=e.ravel(); b=bytearray(v.tobytes())
    open(dst,'wb').write(b)
