// Live game view: draws a baked map (gv_bake.py) with the game's own shaders and the game's lighting formulas.
// gameview.exe <cache dir> <tex dir> -link <shared memory name>          child window of the editor viewport
// gameview.exe <cache dir> <tex dir> -shot out.raw W H ex ey ez lx ly lz [fov EV]   one picture
#define WIDL_C_INLINE_WRAPPERS
#define COBJMACROS
#define INITGUID
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <d3dcompiler.h>
#include <stdio.h>
#include <math.h>
#include <process.h>
typedef unsigned char u8; typedef unsigned u32; typedef unsigned long long u64;
#define MAXR 128
#define CBS 65536ull
#define GLC 2048
typedef struct{ // shared with the editor
 u32 magic,seq,quit,visible; float eye[3],fwd[3],fov,ev; u64 parent; u32 epid,flags;   // flags: bit 0 fixed EV, bits 8-11 debug picture
 u32 state,pct; float ms; u32 drawn,total; u32 hwnd; char msg[160];                     // written by this program
 u32 nmove,moveseq; struct{u32 id;float m[12];}mv[4096]; }LINK;
typedef struct{u32 seq,ack,len,npack;struct{u32 first,count,state;}pk[256];u8 pad[4096-16-256*12];u8 d[1];}LIVE; // editor -> game view: models, copies, marker meshes, lines
static LIVE*lv;static u32 booted;
static LINK*lk;static char CDIR[400],TDIR[400],LOGF[500];
static void logf_(const char*f,...){va_list a;va_start(a,f);FILE*h=fopen(LOGF,"a");if(h){vfprintf(h,f,a);fclose(h);}va_end(a);va_start(a,f);vprintf(f,a);va_end(a);}
static void state(u32 s,u32 pct,const char*m){if(booted&&s==1)return;if(lk){lk->state=s;lk->pct=pct;strncpy(lk->msg,m,159);}}
static void die(const char*w,int line,HRESULT h){char b[200];sprintf(b,"%s line %d %08lx",w,line,(unsigned long)h);logf_("FAIL %s\n",b);state(9,0,b);ExitProcess(1);}
#define CK(x) do{HRESULT _h=(x);if(FAILED(_h))die("gpu",__LINE__,_h);}while(0)
static void*rd(const char*f,SIZE_T*n){SIZE_T k;if(!n)n=&k;FILE*h=fopen(f,"rb");if(!h){*n=0;return 0;}_fseeki64(h,0,2);*n=_ftelli64(h);_fseeki64(h,0,0);void*p=malloc(*n+16);fread(p,1,*n,h);fclose(h);memset((u8*)p+*n,0,16);return p;}
static char*C(const char*f){static char b[8][500];static int i;char*q=b[i++&7];sprintf(q,"%s/%s",CDIR,f);return q;}
static ID3D12Device*dev;static ID3D12CommandQueue*cq;static ID3D12Fence*fe;static u64 fv;static HANDLE fev;
static ID3D12GraphicsCommandList*ul;static ID3D12CommandAllocator*ua;
static void chk(void){HRESULT r=ID3D12Device_GetDeviceRemovedReason(dev);if(FAILED(r))die("device removed",0,r);}
static void waitf(u64 v){if(ID3D12Fence_GetCompletedValue(fe)<v){ID3D12Fence_SetEventOnCompletion(fe,v,fev);WaitForSingleObject(fev,5000);chk();}}
static void flush(void){CK(ID3D12GraphicsCommandList_Close(ul));ID3D12CommandList*l=(void*)ul;ID3D12CommandQueue_ExecuteCommandLists(cq,1,&l);ID3D12CommandQueue_Signal(cq,fe,++fv);waitf(fv);ID3D12CommandAllocator_Reset(ua);ID3D12GraphicsCommandList_Reset(ul,ua,0);}
static ID3D12Resource*buf(u64 n,int type,void**map,u32 flags){D3D12_HEAP_PROPERTIES hp={type};D3D12_RESOURCE_DESC d;memset(&d,0,sizeof d);d.Dimension=1;d.Width=n?n:256;d.Height=1;d.DepthOrArraySize=1;d.MipLevels=1;d.SampleDesc.Count=1;d.Layout=1;d.Flags=flags;
 ID3D12Resource*r;CK(ID3D12Device_CreateCommittedResource(dev,&hp,0,&d,type==2?D3D12_RESOURCE_STATE_GENERIC_READ:type==3?D3D12_RESOURCE_STATE_COPY_DEST:0,0,&IID_ID3D12Resource,(void**)&r));if(map){D3D12_RANGE q={0,0};CK(ID3D12Resource_Map(r,0,type==2?&q:0,map));}return r;}
static void bar(ID3D12GraphicsCommandList*cl,ID3D12Resource*r,u32 a,u32 b){D3D12_RESOURCE_BARRIER x;memset(&x,0,sizeof x);x.Transition.pResource=r;x.Transition.Subresource=~0u;x.Transition.StateBefore=a;x.Transition.StateAfter=b;ID3D12GraphicsCommandList_ResourceBarrier(cl,1,&x);}
static void uavb(ID3D12GraphicsCommandList*cl){D3D12_RESOURCE_BARRIER x;memset(&x,0,sizeof x);x.Type=2;ID3D12GraphicsCommandList_ResourceBarrier(cl,1,&x);}
static ID3D12Resource*gbuf(const void*p,u64 n){ // default heap copy
 ID3D12Resource*r=buf(n+256,1,0,0);u64 done=0;u8*m;u64 cap=n<(32u<<20)?n+16:32u<<20;ID3D12Resource*u=buf(cap,2,(void**)&m,0);while(done<n){u64 k=n-done<cap?n-done:cap;memcpy(m,(u8*)p+done,k);ID3D12GraphicsCommandList_CopyBufferRegion(ul,r,done,u,0,k);flush();done+=k;}ID3D12Resource_Release(u);return r;}
static u64 va(ID3D12Resource*r){return ID3D12Resource_GetGPUVirtualAddress(r);}
static ID3D12Resource*tex(u32 f,u32 w,u32 h,u32 layers,u32 m,u32 fl,u32 st,u32 clrf){D3D12_HEAP_PROPERTIES hp={1};D3D12_RESOURCE_DESC d;memset(&d,0,sizeof d);d.Dimension=3;d.Width=w;d.Height=h;d.DepthOrArraySize=layers;d.MipLevels=m;d.Format=f;d.SampleDesc.Count=1;d.Flags=fl;
 D3D12_CLEAR_VALUE cv;memset(&cv,0,sizeof cv);cv.Format=clrf?clrf:f;if(fl&2)cv.DepthStencil.Depth=1;ID3D12Resource*r;HRESULT e=ID3D12Device_CreateCommittedResource(dev,&hp,0,&d,st,(fl&3)?&cv:0,&IID_ID3D12Resource,(void**)&r);if(FAILED(e)){logf_("tex fmt %u %ux%u m%u fl %x\n",f,w,h,m,fl);die("texture",__LINE__,e);}return r;}
// ---- textures
static struct{u64 h;ID3D12Resource*r;u32 f,m;}TX[16384];static int nt;static int THASH[65536];static u32 mipskip;
static ID3D12Resource*UPB;static u8*upm;static u64 upcap,upuse;
static int findtex(u64 h){u32 k=(u32)(h^(h>>32))*2654435761u>>16;while(THASH[k]){if(TX[THASH[k]-1].h==h)return THASH[k]-1;k=(k+1)&65535;}return -1;}
static int loadtex(u64 h){int i=findtex(h);if(i>=0)return TX[i].r?i:-1;if(nt>=16384)return -1;u32 k=(u32)(h^(h>>32))*2654435761u>>16;while(THASH[k])k=(k+1)&65535;i=nt++;THASH[k]=i+1;TX[i].h=h;TX[i].r=0;
 char fn[500];sprintf(fn,"%s/%016llx.bin",TDIR,h);SIZE_T n;u8*b=rd(fn,&n);if(!b||n<16){free(b);return -1;}u32*q=(u32*)b;u32 f=q[0],m=q[1],w=q[2],hh=q[3];if(m>15||!m||!w||!hh){free(b);return -1;}
 u32 s=mipskip;while(s&&(s>=m||((w>>s)&3)||((hh>>s)&3)||(w>>s)<64||(hh>>s)<64))s--;
 D3D12_RESOURCE_DESC d;memset(&d,0,sizeof d);d.Dimension=3;d.Width=w;d.Height=hh;d.DepthOrArraySize=1;d.MipLevels=m;d.Format=f;d.SampleDesc.Count=1;
 D3D12_PLACED_SUBRESOURCE_FOOTPRINT fp[16];UINT rows[16];UINT64 rs[16],tot;ID3D12Device_GetCopyableFootprints(dev,&d,0,m,0,fp,rows,rs,&tot);if(tot==~0ull){free(b);return -1;}
 ID3D12Resource*r=tex(f,w>>s,hh>>s,1,m-s,0,D3D12_RESOURCE_STATE_COPY_DEST,0);u64 base=fp[s].Offset,need=tot-base;
 if(upuse+need+512>upcap){flush();upuse=0;if(need+512>upcap){if(UPB)ID3D12Resource_Release(UPB);upcap=need+512>(64u<<20)?need+512:64u<<20;UPB=buf(upcap,2,(void**)&upm,0);}}
 u64 have=n-16>base?n-16-base:0;if(have>need)have=need;memset(upm+upuse,0,need);memcpy(upm+upuse,b+16+base,have);
 for(u32 j=s;j<m;j++){D3D12_TEXTURE_COPY_LOCATION a,t;memset(&a,0,sizeof a);memset(&t,0,sizeof t);a.pResource=UPB;a.Type=1;a.PlacedFootprint=fp[j];a.PlacedFootprint.Offset=upuse+fp[j].Offset-base;t.pResource=r;t.SubresourceIndex=j-s;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&t,0,0,0,&a,0);}
 bar(ul,r,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);upuse=(upuse+need+511)&~511ull;free(b);TX[i].r=r;TX[i].f=f;TX[i].m=m-s;return i;}
// ---- materials
typedef struct{char st,ty;u32 sp,lo,hi,kk,kd,lg;}R;
typedef struct{R r[MAXR];int n;ID3D12RootSignature*rs;ID3D12PipelineState*ps;u64 tx[64];u32 cull,ok,amb;int mr,gl,ir,pIP,pS,pT,pTB,pIM,pIR,pG,pV,pOB,pLM,pGM,pGZ,pGL;u8 pb[MAXR];u32 tab;int psoid,spid;ID3D12PipelineState*sps;u8 arr[64];}M;
#define NAMB 64
static float AMB_[NAMB]={1}; /* brightness of single objects, slot 0 = normal */
static M*mt,*md;static u32 nmc;static char**mdir;static u32*mloc;static char*MF(u32 k,const char*e){static char b[4][600];static int i;char*q=b[i++&3];sprintf(q,"%s/%u.%s",mdir[k],mloc[k],e);return q;}
typedef struct{u32 m,ic,ib;u8 tab[960];float mat[48];}DRW;static DRW*dr;static u32 nd,nm;
static const u32 RF[8]={DXGI_FORMAT_R16G16B16A16_UINT,DXGI_FORMAT_R16G16B16A16_UINT,DXGI_FORMAT_R16_UINT,DXGI_FORMAT_R16G16_FLOAT,DXGI_FORMAT_R16G16B16A16_FLOAT,DXGI_FORMAT_R16G16B16A16_FLOAT,DXGI_FORMAT_R16G16B16A16_UINT};
static u64 hsh(const void*p,SIZE_T n,u64 h){const u8*b=p;for(SIZE_T i=0;i<n;i++)h=(h^b[i])*0x100000001b3ull;return h;}
static struct{u64 h;ID3D12RootSignature*r;}RS[4096];static int nrs;
static struct PJ{u64 h;D3D12_GRAPHICS_PIPELINE_STATE_DESC g;ID3D12PipelineState*p;}*PJ;static int npj;static volatile LONG pji,pjd;
static unsigned __stdcall psow(void*x){(void)x;SetThreadPriority(GetCurrentThread(),THREAD_PRIORITY_BELOW_NORMAL);for(;;){LONG i=InterlockedIncrement(&pji)-1;if(i>=npj)return 0;HRESULT h=ID3D12Device_CreateGraphicsPipelineState(dev,&PJ[i].g,&IID_ID3D12PipelineState,(void**)&PJ[i].p);if(FAILED(h))logf_("pso %ld %08lx\n",i,(unsigned long)h);LONG d=InterlockedIncrement(&pjd);if(!(d&15))state(1,40+d*40/npj,"building shaders");}}
static struct{u64 h;void*p;SIZE_T n;}BL[8192];static int nbl;
static void*blob(const char*f,SIZE_T*n,u64*h){void*p=rd(f,n);if(!p)return 0;*h=hsh(p,*n,0xcbf29ce484222325ull);for(int i=0;i<nbl;i++)if(BL[i].h==*h&&BL[i].n==*n){free(p);return BL[i].p;}if(nbl<8192){BL[nbl].h=*h;BL[nbl].n=*n;BL[nbl++].p=p;}return p;}
static void materials(u32 k0,u32 k1,const char*arrf){int npj0=npj;
 if(!mt){mt=calloc(nmc,sizeof(M));md=calloc(nmc,sizeof(M));PJ=calloc(nmc*3+1,sizeof*PJ);}
 for(u32 k=k0*2;k<k1*2;k++){int dp=k&1;u32 kk=k>>1;M*m=dp?&md[kk]:&mt[kk];char ln[512];SIZE_T vn,pn;u64 vh=0,ph=0;m->psoid=-1;m->ir=-1;
  FILE*t=fopen(MF(kk,dp?"dtxt":"txt"),"r");if(!t)continue;void*vs=blob(MF(kk,dp?"dvs":"vs"),&vn,&vh);void*ps=blob(MF(kk,dp?"dps":"ps"),&pn,&ph);if(!vs||!ps){fclose(t);continue;}
  if(dp){m->cull=mt[kk].cull;memcpy(m->tx,mt[kk].tx,sizeof m->tx);}
  while(fgets(ln,512,t)){R q;int a,b_;u64 h;q.kd=2;if(sscanf(ln,"R %c %c %u %u %u %u %u",&q.st,&q.ty,&q.sp,&q.lo,&q.hi,&q.kk,&q.kd)>=6){int dup=0;for(int i=0;i<m->n;i++)if(m->r[i].ty==q.ty&&m->r[i].sp==q.sp&&m->r[i].lo==q.lo)dup=1;q.lg=q.lo;if(!dup&&m->n<MAXR)m->r[m->n++]=q;}
   else if(sscanf(ln,"S %d %d",&a,&b_)==2){for(int i=0;i<m->n;i++)if(m->r[i].ty=='b'&&m->r[i].sp==3&&m->r[i].lo==(u32)a)m->r[i].lg=100+b_;}
   else if(sscanf(ln,"X %d %llx",&a,&h)==2){if(a<64)m->tx[a]=h;}else if(ln[0]=='I')m->ir=atoi(ln+1);else if(ln[0]=='A'){float v=(float)atof(ln+1);u32 k=1;while(k<NAMB&&AMB_[k]!=0&&AMB_[k]!=v)k++;if(k<NAMB){AMB_[k]=v;m->amb=k;}}else if(ln[0]=='G')m->gl=1;else if(ln[0]=='C')m->cull=1;}
  fclose(t);for(int i=0;i<m->n;i++)if(m->r[i].lg>=100&&m->r[i].lg<108){static const u8 LV_[8]={0,0,2,3,4,5,6,1},GL_[8]={0,0,4,5,6,7,2,3};m->r[i].lg=(m->gl?GL_:LV_)[m->r[i].lg-100];} /* the order of the per-object inputs of level pieces, whatever slot the shader has them in */
  {int h0=0,h1=0;for(int i=0;i<m->n;i++)if(m->r[i].st=='V'&&m->r[i].ty=='t'&&m->r[i].sp==3){if(m->r[i].lo==0)h0=1;if(m->r[i].lo==1)h1=1;}m->mr=h1&&!h0;}
  // root signature: sampler table, material table, then everything that changes per draw or per frame as root views
  static D3D12_DESCRIPTOR_RANGE rr[MAXR*2];D3D12_ROOT_PARAMETER rp[64];memset(rp,0,sizeof rp);int np=0,nr=0,off=0;m->pIP=m->pS=m->pT=m->pTB=m->pIM=m->pIR=m->pG=m->pV=m->pOB=m->pLM=m->pGM=m->pGZ=m->pGL=-1;
  u8 root[MAXR]={0};
  for(int i=0;i<m->n;i++){R*q=&m->r[i];if(q->hi!=q->lo)continue;int*w=0,ty=0;
   if(q->ty=='t'&&q->kk==5&&q->sp==6000){w=&m->pTB;ty=3;}else if(q->ty=='t'&&q->kk==5&&q->sp==3&&q->lo==(u32)m->mr){w=&m->pIM;ty=3;}else if(q->ty=='t'&&q->kk==5&&q->sp==3&&q->lo==0&&m->mr==1){w=&m->pIR;ty=3;}else if(q->ty=='t'&&q->kk==5&&q->sp==3&&(int)q->lo==m->ir){w=&m->pIP;ty=3;}
   else if(q->ty=='t'&&q->kk==5&&m->gl&&q->sp==4&&q->lo==9){w=&m->pGZ;ty=3;}
   else if(q->ty=='b'&&q->sp==2&&q->lo==0){w=&m->pG;ty=2;}else if(q->ty=='b'&&q->sp==2&&q->lo==3){w=&m->pV;ty=2;}else if(q->ty=='b'&&q->sp==0&&q->lo==1){w=&m->pOB;ty=2;}
   else if(q->ty=='b'&&q->sp==3&&q->lg==5){w=&m->pLM;ty=2;}else if(q->ty=='b'&&m->gl&&q->sp==3&&q->lg==0){w=&m->pGM;ty=2;}else if(q->ty=='b'&&m->gl&&q->sp==3&&q->lg==7){w=&m->pGL;ty=2;}
   if(w){root[i]=1;*w=np;rp[np].ParameterType=ty;rp[np].Descriptor.ShaderRegister=q->lo;rp[np].Descriptor.RegisterSpace=q->sp;np++;}}
  for(int pass=0;pass<3;pass++)for(int i=0,st=nr,first=1;i<=m->n;i++){
   if(i<m->n){R*q=&m->r[i];int smp=q->ty=='s',bl=!smp&&q->hi==0xffffffff;if(root[i]||(pass==0)!=smp||(pass==2)!=bl)continue;
    D3D12_DESCRIPTOR_RANGE*x=&rr[nr++];x->RangeType=smp?3:q->ty=='b'?2:q->ty=='t'?0:1;x->NumDescriptors=q->hi==0xffffffff?UINT_MAX:q->hi-q->lo+1;x->BaseShaderRegister=q->lo;x->RegisterSpace=q->sp;x->OffsetInDescriptorsFromTableStart=pass==1?off:0;if(pass==1)off+=x->NumDescriptors;
    if(pass==2){rp[np].DescriptorTable.NumDescriptorRanges=1;rp[np].DescriptorTable.pDescriptorRanges=x;m->pb[i]=np++;}}
   else if(pass<2&&nr>st&&first){rp[np].DescriptorTable.NumDescriptorRanges=nr-st;rp[np].DescriptorTable.pDescriptorRanges=rr+st;if(pass)m->pT=np;else m->pS=np;np++;first=0;}}
  D3D12_ROOT_SIGNATURE_DESC rs={np,rp,0,0,0};ID3DBlob*bl=0,*er=0;HRESULT h=D3D12SerializeRootSignature(&rs,D3D_ROOT_SIGNATURE_VERSION_1,&bl,&er);if(FAILED(h)){logf_("rs %s\n",er?(char*)ID3D10Blob_GetBufferPointer(er):"");continue;}
  u64 rh=hsh(ID3D10Blob_GetBufferPointer(bl),ID3D10Blob_GetBufferSize(bl),1);for(int i=0;i<nrs;i++)if(RS[i].h==rh)m->rs=RS[i].r;if(!m->rs){CK(ID3D12Device_CreateRootSignature(dev,0,ID3D10Blob_GetBufferPointer(bl),ID3D10Blob_GetBufferSize(bl),&IID_ID3D12RootSignature,(void**)&m->rs));if(nrs<4096){RS[nrs].h=rh;RS[nrs++].r=m->rs;}}ID3D10Blob_Release(bl);
  D3D12_GRAPHICS_PIPELINE_STATE_DESC g;memset(&g,0,sizeof g);if(m->gl){g.NumRenderTargets=2;g.RTVFormats[0]=g.RTVFormats[1]=DXGI_FORMAT_R16G16B16A16_FLOAT;}else if(!dp){g.NumRenderTargets=7;for(int i=0;i<7;i++)g.RTVFormats[i]=RF[i];}
  g.pRootSignature=m->rs;g.VS.pShaderBytecode=vs;g.VS.BytecodeLength=vn;g.PS.pShaderBytecode=ps;g.PS.BytecodeLength=pn;g.SampleMask=~0u;g.RasterizerState.FillMode=3;g.RasterizerState.CullMode=m->cull?1:3;g.RasterizerState.FrontCounterClockwise=1;g.RasterizerState.DepthClipEnable=1;
  for(int i=0;i<8;i++){D3D12_RENDER_TARGET_BLEND_DESC*q=&g.BlendState.RenderTarget[i];q->SrcBlend=2;q->DestBlend=1;q->BlendOp=1;q->SrcBlendAlpha=2;q->DestBlendAlpha=1;q->BlendOpAlpha=1;q->LogicOp=4;q->RenderTargetWriteMask=15;if(m->gl&&i<2){q->BlendEnable=1;q->DestBlend=6;q->DestBlendAlpha=6;}}
  g.DepthStencilState.DepthEnable=1;g.DepthStencilState.DepthWriteMask=1;int cut=0;if(!dp){FILE*q=fopen(MF(kk,"dtxt"),"r");cut=q!=0;if(q)fclose(q);}g.DepthStencilState.DepthFunc=dp?2:cut?3:2;g.DSVFormat=DXGI_FORMAT_D32_FLOAT;g.PrimitiveTopologyType=3;g.SampleDesc.Count=1;
  u64 kh=vh^(ph*31)^(rh*131)^(m->cull*7+cut*11+dp*13+m->gl*17+1)*0x9e3779b97f4a7c15ull;int j;for(j=0;j<npj;j++)if(PJ[j].h==kh)break;if(j==npj){PJ[j].h=kh;PJ[j].g=g;npj++;}m->psoid=j;m->ok=1;
  m->spid=-1;if(!dp&&!m->gl&&!cut){g.NumRenderTargets=0;memset(g.RTVFormats,0,sizeof g.RTVFormats);g.PS.pShaderBytecode=0;g.PS.BytecodeLength=0;g.RasterizerState.CullMode=1;g.DepthStencilState.DepthFunc=2;u64 k2=vh^(rh*131)^0x51ab9c3d7ull;for(j=0;j<npj;j++)if(PJ[j].h==k2)break;if(j==npj){PJ[j].h=k2;PJ[j].g=g;npj++;}m->spid=j;}}
 {FILE*t=fopen(arrf,"r");int a,b;if(t){while(fscanf(t,"%d %d",&a,&b)==2)if((u32)a<k1-k0&&(u32)b<64)mt[k0+a].arr[b]=1;fclose(t);}}
 if(!booted)logf_("%u materials, %d pipelines, %d root signatures\n",k1,npj,nrs);pji=pjd=npj0;HANDLE th[4];for(int i=0;i<4;i++)th[i]=(HANDLE)_beginthreadex(0,0,psow,0,0,0);WaitForMultipleObjects(4,th,1,INFINITE);
 for(u32 k=k0;k<k1;k++){if(mt[k].psoid>=0)mt[k].ps=PJ[mt[k].psoid].p;if(mt[k].psoid>=0&&mt[k].spid>=0)mt[k].sps=PJ[mt[k].spid].p;if(md[k].psoid>=0)md[k].ps=PJ[md[k].psoid].p;}}
// ---- map settings
#define NK 148
static float SDEF[NK];typedef struct{u32 mask[5];float v[NK];u32 nvol;float sph[4];struct{u32 n;float(*p)[4];}*vol;}REG;static REG*reg;static u32 nreg;
static void rset(void){u8*b=rd(C("rset.bin"),0);if(!b)return;memcpy(SDEF,b,4*NK);nreg=*(u32*)(b+4*NK);b+=4*NK+4;reg=calloc(nreg+1,sizeof*reg);for(u32 i=0;i<nreg;i++){REG*r=&reg[i];memcpy(r->mask,b,20+4*NK);b+=20+4*NK;r->nvol=*(u32*)b;b+=4;if(!r->nvol){memcpy(r->sph,b,16);b+=16;}else{r->vol=calloc(r->nvol,16);for(u32 k=0;k<r->nvol;k++){r->vol[k].n=*(u32*)b;b+=4;r->vol[k].p=(void*)b;b+=16*r->vol[k].n;}}}}
static void sat(const float*P,float*o){memcpy(o,SDEF,4*NK);for(u32 i=0;i<nreg;i++){REG*r=&reg[i];int in=0;if(!r->nvol){float d=0;for(int k=0;k<3;k++)d+=(P[k]-r->sph[k])*(P[k]-r->sph[k]);in=d<r->sph[3]*r->sph[3];}
 else for(u32 k=0;k<r->nvol&&!in;k++){in=1;for(u32 j=0;j<r->vol[k].n&&in;j++){float*p=r->vol[k].p[j];if(P[0]*p[0]+P[1]*p[1]+P[2]*p[2]>p[3])in=0;}}if(in)for(int k=0;k<NK;k++)if(r->mask[k>>5]>>(k&31)&1)o[k]=r->v[k];}}
typedef struct{float CR[4],CU[4],CF[4],EYE[3],EV,P00,P11,ZA,ZB;u32 W,H,FRAME,NPROBE;float SUN[3],SUNR,SUND[3],IBL,SKYM[3],SKYH,SKYR,SKYS,SKYG,CAO,SC2[4],SC3[4],LO[3],CELL;u32 DIM[3],NLP;float AOF[128];u32 NOBJ,ACC,HASSKY,DBG;u32 VIS[256];float PP[8][4],FG[12][4],HB[6][4],SM[3][4],EX[4],GR[4],GO[4];u32 NLAMP,pad_[3];}FCB;
static FCB F;static int hasgr;
// ---- window
static HWND wnd,parent;static u32 W=1280,H=720;
static LRESULT CALLBACK wp(HWND h,UINT m,WPARAM a,LPARAM b){if(m==WM_NCHITTEST)return HTTRANSPARENT;if(m==WM_DESTROY){PostQuitMessage(0);return 0;}if(m==WM_ERASEBKGND)return 1;if(m==WM_MOUSEACTIVATE)return MA_NOACTIVATE;return DefWindowProcA(h,m,a,b);}
static HANDLE wev;
static unsigned __stdcall wth(void*x){(void)x;WNDCLASSA c;memset(&c,0,sizeof c);c.lpfnWndProc=wp;c.hInstance=GetModuleHandleA(0);c.lpszClassName="TwelveWeeksGameView";RegisterClassA(&c);RECT r;GetClientRect(parent,&r);
 wnd=CreateWindowExA(WS_EX_NOPARENTNOTIFY|WS_EX_TRANSPARENT,"TwelveWeeksGameView","",WS_CHILD|WS_DISABLED|WS_CLIPSIBLINGS,0,0,r.right,r.bottom,parent,0,c.hInstance,0);SetEvent(wev);MSG m;while(wnd&&GetMessageA(&m,0,0,0)>0){TranslateMessage(&m);DispatchMessageA(&m);}wnd=0;if(lk)lk->quit=1;return 0;}
// ---- main
#define FBS 40960ull
static ID3D12DescriptorHeap*sh;static D3D12_CPU_DESCRIPTOR_HANDLE sc;static D3D12_GPU_DESCRIPTOR_HANDLE sg;static u32 is_;
static D3D12_CPU_DESCRIPTOR_HANDLE cpu(u32 i){D3D12_CPU_DESCRIPTOR_HANDLE c={sc.ptr+(u64)i*is_};return c;}static D3D12_GPU_DESCRIPTOR_HANDLE gpu(u32 i){D3D12_GPU_DESCRIPTOR_HANDLE c={sg.ptr+(u64)i*is_};return c;}
static void srvbuf(u32 i,ID3D12Resource*r,u32 n,u32 stride){D3D12_SHADER_RESOURCE_VIEW_DESC s;memset(&s,0,sizeof s);s.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;s.ViewDimension=D3D12_SRV_DIMENSION_BUFFER;s.Buffer.NumElements=n?n:1;s.Buffer.StructureByteStride=stride;ID3D12Device_CreateShaderResourceView(dev,r,&s,cpu(i));}
static void srvtex(u32 i,ID3D12Resource*r,u32 f){D3D12_SHADER_RESOURCE_VIEW_DESC s;memset(&s,0,sizeof s);s.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;s.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE2D;s.Format=f;s.Texture2D.MipLevels=1;ID3D12Device_CreateShaderResourceView(dev,r,&s,cpu(i));}
static void uav(u32 i,ID3D12Resource*r,u32 f,u32 n){D3D12_UNORDERED_ACCESS_VIEW_DESC s;memset(&s,0,sizeof s);s.Format=f;if(n){s.ViewDimension=1;s.Buffer.NumElements=n;s.Buffer.StructureByteStride=4;}else s.ViewDimension=D3D12_UAV_DIMENSION_TEXTURE2D;ID3D12Device_CreateUnorderedAccessView(dev,r,0,&s,cpu(i));}
static void uavs(u32 i,ID3D12Resource*r,u32 n,u32 st){D3D12_UNORDERED_ACCESS_VIEW_DESC s;memset(&s,0,sizeof s);s.ViewDimension=1;s.Buffer.NumElements=n;s.Buffer.StructureByteStride=st;ID3D12Device_CreateUnorderedAccessView(dev,r,0,&s,cpu(i));}
static u32 bpx(void){u32 n=0;for(int k=0;k<6;k++){u32 w=W>>(k+2),h=H>>(k+2);if(!w)w=1;if(!h)h=1;n+=w*h;}return n*2;}
#define SHS 2048
#define SHR 90.f
#define LSZ 512      /* lamp shadow pictures: 8 x 4 of this size in one texture */
#define CT 0        /* compute table: 16 srv + 4 uav, cubes after */
#define CUBE0 64
static ID3D12Resource*rt[7],*ds,*grt[2],*zc,*zg,*hdr,*fin,*accr,*blo;static D3D12_CPU_DESCRIPTOR_HANDLE rv[7],grv[2],dc,finv;static ID3D12DescriptorHeap*rh,*dh;
static void targets(void){ID3D12Resource**a[]={&rt[0],&rt[1],&rt[2],&rt[3],&rt[4],&rt[5],&rt[6],&ds,&grt[0],&grt[1],&zc,&zg,&hdr,&fin,&accr,&blo};for(int i=0;i<16;i++)if(*a[i]){ID3D12Resource_Release(*a[i]);*a[i]=0;}
 D3D12_CPU_DESCRIPTOR_HANDLE rc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(rh);u32 ir=ID3D12Device_GetDescriptorHandleIncrementSize(dev,2);
 for(int i=0;i<7;i++){rt[i]=tex(RF[i],W,H,1,1,1,D3D12_RESOURCE_STATE_RENDER_TARGET,0);rv[i].ptr=rc.ptr+i*ir;ID3D12Device_CreateRenderTargetView(dev,rt[i],0,rv[i]);}
 for(int i=0;i<2;i++){grt[i]=tex(DXGI_FORMAT_R16G16B16A16_FLOAT,W,H,1,1,1,D3D12_RESOURCE_STATE_RENDER_TARGET,0);grv[i].ptr=rc.ptr+(7+i)*ir;ID3D12Device_CreateRenderTargetView(dev,grt[i],0,grv[i]);}
 ds=tex(DXGI_FORMAT_R32_TYPELESS,W,H,1,1,2,D3D12_RESOURCE_STATE_DEPTH_WRITE,DXGI_FORMAT_D32_FLOAT);dc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(dh);D3D12_DEPTH_STENCIL_VIEW_DESC dv;memset(&dv,0,sizeof dv);dv.Format=DXGI_FORMAT_D32_FLOAT;dv.ViewDimension=D3D12_DSV_DIMENSION_TEXTURE2D;ID3D12Device_CreateDepthStencilView(dev,ds,&dv,dc);
 zc=tex(DXGI_FORMAT_R32_TYPELESS,W,H,1,1,0,D3D12_RESOURCE_STATE_COPY_DEST,0);zg=tex(DXGI_FORMAT_R32_TYPELESS,W,H,1,1,0,D3D12_RESOURCE_STATE_COPY_DEST,0);
 hdr=tex(DXGI_FORMAT_R16G16B16A16_FLOAT,W,H,1,1,4,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,0);accr=tex(DXGI_FORMAT_R16G16B16A16_FLOAT,W,H,1,1,4,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,0);fin=tex(DXGI_FORMAT_R8G8B8A8_UNORM,W,H,1,1,5,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,0);
 srvtex(CT+0,rt[0],RF[0]);srvtex(CT+1,rt[1],RF[1]);srvtex(CT+2,rt[4],RF[4]);srvtex(CT+3,rt[5],RF[5]);srvtex(CT+4,zc,DXGI_FORMAT_R32_FLOAT);srvtex(CT+12,grt[0],DXGI_FORMAT_R16G16B16A16_FLOAT);srvtex(CT+13,zg,DXGI_FORMAT_R32_FLOAT);srvtex(CT+24,rt[2],RF[2]);srvtex(CT+25,rt[6],RF[6]);
 uav(CT+16,hdr,DXGI_FORMAT_R16G16B16A16_FLOAT,0);uav(CT+17,fin,DXGI_FORMAT_R8G8B8A8_UNORM,0);uav(CT+19,accr,DXGI_FORMAT_R16G16B16A16_FLOAT,0);
 finv.ptr=rc.ptr+9*ir;ID3D12Device_CreateRenderTargetView(dev,fin,0,finv);
 {u32 k=bpx();blo=buf(k*16ull,1,0,4);uavs(CT+20,blo,k,16);}}
static u32 NH,hpn;static u32 UB;static ID3D12Resource*GB,*CB,*TB,*IM,*IRB,*GI,*ZB,*V3[8];static u64 gn;static u8*imm,*gim;static float*irm;
static u32*MD_;static int*SI,*GZ;static float(*OB)[4];
#define NTP 12000     /* pieces of loaded models */
#define NCL 8192      /* live copies of them */
static u32 nd0,cl0,ntp,npacks,*tbi;static u64 gcap,OBO;static u8*cm;static int*shp,gn2,ngz;static float**tsh;static ID3D12Resource*OBR;static u32 LPN;static float*LPP;
static void matcb(u32 k){FILE*t=fopen(MF(k,"cb"),"rb");if(t){fread(cm+16*CBS+1024ull*k,1,1024,t);fclose(t);}}
static void geoviews(void){for(u32 i=0;i<32;i++){D3D12_SHADER_RESOURCE_VIEW_DESC sd;memset(&sd,0,sizeof sd);sd.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;sd.ViewDimension=D3D12_SRV_DIMENSION_BUFFER;sd.Format=DXGI_FORMAT_R32_TYPELESS;sd.Buffer.Flags=1;sd.Buffer.NumElements=(UINT)(gcap/4);ID3D12Device_CreateShaderResourceView(dev,GB,&sd,cpu(UB+i));sd.Format=DXGI_FORMAT_R32G32B32A32_FLOAT;sd.Buffer.NumElements=(UINT)(gcap/16);sd.Buffer.Flags=0;ID3D12Device_CreateShaderResourceView(dev,GB,&sd,cpu(UB+32+i));}}
static u32 mtable(M*m,u32 mi,int dp){ // material descriptor table
 u32 start=hpn;for(int k=0;k<m->n;k++){R*q=&m->r[k];if(q->ty=='s'||q->hi==0xffffffff)continue;int root=0;
  if(q->hi==q->lo){if(q->ty=='t'&&q->kk==5&&(q->sp==6000||(q->sp==3&&(q->lo==(u32)m->mr||(int)q->lo==m->ir||(q->lo==0&&m->mr==1)))||(m->gl&&q->sp==4&&q->lo==9)))root=1;if(q->ty=='b'&&((q->sp==2&&(q->lo==0||q->lo==3))||(q->sp==0&&q->lo==1)||(q->sp==3&&q->lg==5)||(m->gl&&q->sp==3&&(q->lg==0||q->lg==7))))root=1;}if(root)continue;
  for(u32 reg_=q->lo;reg_<=q->hi;reg_++){u32 at=hpn++;if(hpn>=UB)die("descriptor heap full",__LINE__,0);
   if(q->ty=='b'){D3D12_CONSTANT_BUFFER_VIEW_DESC cd;cd.SizeInBytes=65536;u64 o=3*CBS;if(q->sp==6001)o=2*CBS;if(q->sp==2&&reg_==2)o=16*CBS+1024ull*mi;u32 lg=q->hi==q->lo?q->lg:reg_;if(q->sp==3&&!m->gl){if(lg==2)o=5*CBS+256*m->amb;if(lg==3)o=10*CBS;if(lg==4)o=12*CBS;}if(q->sp==3&&m->gl){if(lg==4)o=5*CBS+256*m->amb;if(lg==7)o=8*CBS;}
    if(q->sp==2&&reg_==2)cd.SizeInBytes=1024;cd.BufferLocation=va(CB)+o;ID3D12Device_CreateConstantBufferView(dev,&cd,cpu(at));}
   else if(q->ty=='u')uav(at,0,DXGI_FORMAT_R32_UINT,0);
   else{D3D12_SHADER_RESOURCE_VIEW_DESC sd;memset(&sd,0,sizeof sd);sd.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;ID3D12Resource*res=0;
    if(q->kk==5||q->kk==4){sd.ViewDimension=D3D12_SRV_DIMENSION_BUFFER;sd.Buffer.NumElements=1;res=CB;if(q->kk==4){sd.Format=DXGI_FORMAT_R32_TYPELESS;sd.Buffer.Flags=1;sd.Buffer.FirstElement=3*CBS/4;sd.Buffer.NumElements=1024;}
     else if(q->sp==3&&reg_==(u32)m->mr){res=IM;sd.Buffer.StructureByteStride=192;}
     else if(m->gl&&q->sp==4&&reg_==10){sd.Buffer.FirstElement=3*CBS/16+16;sd.Buffer.StructureByteStride=16;}else if(q->sp==3&&reg_==0){sd.Buffer.FirstElement=12*CBS/4+8;sd.Buffer.StructureByteStride=4;}else{sd.Buffer.FirstElement=3*CBS/12+16;sd.Buffer.StructureByteStride=12;}}
    else{int ti=-1;if(q->sp==5&&reg_<64&&m->tx[reg_])ti=findtex(m->tx[reg_]);if(q->sp==4&&reg_==110)ti=findtex(0xffffffff00000110ull);if(m->gl&&q->sp==4&&reg_==78)ti=findtex(0xffffffff00000078ull);if(ti>=0&&!TX[ti].r)ti=-1;
     if(ti>=0){res=TX[ti].r;sd.Format=TX[ti].f;if(!dp&&q->sp==5&&reg_<64&&m->arr[reg_]){sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE2DARRAY;sd.Texture2DArray.MipLevels=TX[ti].m;sd.Texture2DArray.ArraySize=1;}else{sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE2D;sd.Texture2D.MipLevels=TX[ti].m;}}
     else{sd.Format=DXGI_FORMAT_R8G8B8A8_UNORM;if(q->kd==7){sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE2DARRAY;sd.Texture2DArray.MipLevels=1;sd.Texture2DArray.ArraySize=1;}else if(q->kd==4){sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE3D;sd.Texture3D.MipLevels=1;if(m->gl&&q->sp==4&&reg_>=86&&reg_<=93){res=V3[reg_-86];sd.Format=DXGI_FORMAT_R32G32B32A32_FLOAT;}}else if(q->kd==5){sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURECUBE;sd.TextureCube.MipLevels=1;}else if(q->kd==9){sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURECUBEARRAY;sd.TextureCubeArray.MipLevels=1;sd.TextureCubeArray.NumCubes=1;}else{sd.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE2D;sd.Texture2D.MipLevels=1;}}}
    ID3D12Device_CreateShaderResourceView(dev,res,&sd,cpu(at));}}}
 return start;}
#define NCS 7
static ID3D12PipelineState*cps[NCS];static ID3D12RootSignature*crs;
static void compute(void){char ef[MAX_PATH+40];GetModuleFileNameA(0,ef,MAX_PATH);char*s=strrchr(ef,'\\');strcpy(s?s+1:ef,"gameview.hlsl");SIZE_T n;char*src=rd(ef,&n);if(!src)die("gameview.hlsl missing",0,0);HMODULE dc_=LoadLibraryA("d3dcompiler_47.dll");pD3DCompile comp=(void*)GetProcAddress(dc_,"D3DCompile");
 D3D12_DESCRIPTOR_RANGE r[4]={{0,16,0,0,0},{1,6,0,0,16},{0,8,16,0,24},{0,UINT_MAX,0,1,0}};D3D12_ROOT_PARAMETER p[4];memset(p,0,sizeof p);p[0].ParameterType=2;p[1].DescriptorTable.NumDescriptorRanges=3;p[1].DescriptorTable.pDescriptorRanges=r;p[2].DescriptorTable.NumDescriptorRanges=1;p[2].DescriptorTable.pDescriptorRanges=r+3;p[3].ParameterType=1;p[3].Constants.ShaderRegister=1;p[3].Constants.Num32BitValues=1;
 D3D12_STATIC_SAMPLER_DESC ss[3];memset(ss,0,sizeof ss);for(int i=0;i<3;i++){ss[i].Filter=D3D12_FILTER_MIN_MAG_MIP_LINEAR;ss[i].AddressU=i?1:3;ss[i].AddressV=i==2?1:3;ss[i].AddressW=3;ss[i].MaxLOD=1000;ss[i].ShaderRegister=i;ss[i].ComparisonFunc=1;}
 D3D12_ROOT_SIGNATURE_DESC rs={4,p,3,ss,0};ID3DBlob*b=0,*e=0;CK(D3D12SerializeRootSignature(&rs,D3D_ROOT_SIGNATURE_VERSION_1,&b,&e));CK(ID3D12Device_CreateRootSignature(dev,0,ID3D10Blob_GetBufferPointer(b),ID3D10Blob_GetBufferSize(b),&IID_ID3D12RootSignature,(void**)&crs));
 const char*en[NCS]={"Light","Glass","Hist","Tone","Fog","FogApply","Bloom"};for(int i=0;i<NCS;i++){ID3DBlob*o=0,*er=0;HRESULT h=comp(src,n,"gameview.hlsl",0,0,en[i],"cs_5_1",(1<<15)|(1<<20)|(1<<13),0,&o,&er);if(FAILED(h)){logf_("%s\n",er?(char*)ID3D10Blob_GetBufferPointer(er):"?");die("hlsl",i,h);}
  D3D12_COMPUTE_PIPELINE_STATE_DESC g;memset(&g,0,sizeof g);g.pRootSignature=crs;g.CS.pShaderBytecode=ID3D10Blob_GetBufferPointer(o);g.CS.BytecodeLength=ID3D10Blob_GetBufferSize(o);CK(ID3D12Device_CreateComputePipelineState(dev,&g,&IID_ID3D12PipelineState,(void**)&cps[i]));}}
static u32*ordA,*ordG,*ordC,nA,nG,nC;static int cmpA(const void*a,const void*b){u32 x=*(u32*)a,y=*(u32*)b;M*p=&mt[dr[x].m],*q=&mt[dr[y].m];if(p->psoid!=q->psoid)return p->psoid-q->psoid;if(dr[x].m!=dr[y].m)return dr[x].m<dr[y].m?-1:1;return x<y?-1:1;}
static int cmpC(const void*a,const void*b){u32 x=*(u32*)a,y=*(u32*)b;M*p=&md[dr[x].m],*q=&md[dr[y].m];if(p->psoid!=q->psoid)return p->psoid-q->psoid;if(dr[x].m!=dr[y].m)return dr[x].m<dr[y].m?-1:1;return x<y?-1:1;}
static float*gd;static int cmpD(const void*a,const void*b){float x=gd[*(u32*)a],y=gd[*(u32*)b];return x>y?-1:x<y;}
static void mul(double*o,const double*a,const double*b){double t[16];for(int i=0;i<4;i++)for(int j=0;j<4;j++){t[4*i+j]=0;for(int k=0;k<4;k++)t[4*i+j]+=a[4*i+k]*b[4*k+j];}memcpy(o,t,128);}
static void put4(float*v,int row,const double*m,int tr){for(int i=0;i<4;i++)for(int j=0;j<4;j++)v[4*(row+i)+j]=(float)(tr?m[4*j+i]:m[4*i+j]);}
// object moved in the editor: new matrix (3 rows), all zero = hidden / deleted; bounds follow, baked light stays
static float(*OB0)[4];
static int inv3(const float*m,float*o){double a=m[0],b=m[1],c=m[2],d=m[4],e=m[5],f=m[6],g=m[8],h=m[9],i=m[10],D=a*(e*i-f*h)-b*(d*i-f*g)+c*(d*h-e*g);if(fabs(D)<1e-12)return 0;D=1/D;double r[9]={(e*i-f*h)*D,(c*h-b*i)*D,(b*f-c*e)*D,(f*g-d*i)*D,(a*i-c*g)*D,(c*d-a*f)*D,(d*h-e*g)*D,(b*g-a*h)*D,(a*e-b*d)*D};for(int k=0;k<9;k++)o[k]=(float)r[k];return 1;}
/* the game gives every object a number 0..1 made from its position: colors of containers and so on */
static ID3D12Resource*IPB;
static float irnd(const float*m){u32 x,y,z;memcpy(&x,m+3,4);memcpy(&y,m+7,4);memcpy(&z,m+11,4);float v=(float)(int)(x^y^z)/10000.f;return v-floorf(v);}
static void moved(u32 id,const float*m){if(id>=nd||(id>=nd0&&id<cl0))return;irm[id]=irnd(m);float q=0;for(int k=0;k<12;k++)q+=fabsf(m[k]);float R[9],B[9];if(q<1e-9f||!inv3(m,R)||!inv3(dr[id].mat,B)){OB[id][3]=-1e9f;return;}
 float M[16]={0},N[16]={0};memcpy(M,m,48);M[15]=N[15]=1;for(int r=0;r<3;r++)for(int c=0;c<3;c++)N[4*r+c]=R[3*c+r];
 for(int k=0;k<2;k++){u8*o=k?gim+256ull*id:imm+192ull*id;memcpy(o,M,64);memcpy(o+64,N,64);memcpy(o+128,M,64);}
 float*b=dr[id].mat,*o=OB0[id],d[3]={o[0]-b[3],o[1]-b[7],o[2]-b[11]},l[3];for(int r=0;r<3;r++)l[r]=B[3*r]*d[0]+B[3*r+1]*d[1]+B[3*r+2]*d[2];
 float s0=0,s1=0;for(int r=0;r<3;r++){OB[id][r]=m[4*r]*l[0]+m[4*r+1]*l[1]+m[4*r+2]*l[2]+m[4*r+3];for(int c=0;c<3;c++){s0+=b[4*r+c]*b[4*r+c];s1+=m[4*r+c]*m[4*r+c];}}OB[id][3]=o[3]*sqrtf(s1/(s0>0?s0:1));}
#include "live.h"
static float halton(int i,int b){float f=1,r=0;while(i){f/=b;r+=f*(i%b);i/=b;}return r;}
static float g0T[4096],v0T[4096];
static LONG WINAPI veh(EXCEPTION_POINTERS*e){if(e->ExceptionRecord->ExceptionCode==0xc0000005)logf_("AV at base+%llx addr %llx\n",(u64)e->ExceptionRecord->ExceptionAddress-(u64)GetModuleHandleA(0),(u64)e->ExceptionRecord->ExceptionInformation[1]);HMODULE hm=0;GetModuleHandleExA(6,(void*)e->ExceptionRecord->ExceptionAddress,&hm);char mn[300]="";GetModuleFileNameA(hm,mn,300);logf_(" module %s ",mn);return 0;}
int main(int ac,char**av){
 AddVectoredExceptionHandler(1,veh);
 SetErrorMode(0x8003);SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);if(ac<4){puts("gameview <cache> <tex> -link name | -shot out W H ex ey ez lx ly lz [fov EV]");return 1;}
 strcpy(CDIR,av[1]);strcpy(TDIR,av[2]);sprintf(LOGF,"%s/gameview.log",CDIR);{FILE*h=fopen(LOGF,"w");if(h)fclose(h);}setvbuf(stdout,0,_IONBF,0);
 int shot=!strcmp(av[3],"-shot");LINK own;memset(&own,0,sizeof own);HANDLE ep=0;
 if(shot){W=atoi(av[5]);H=atoi(av[6]);lk=&own;for(int i=0;i<3;i++){own.eye[i]=atof(av[7+i]);own.fwd[i]=atof(av[10+i])-own.eye[i];}own.fov=ac>13?atof(av[13]):0;if(ac>14){own.flags=1;own.ev=atof(av[14]);}own.visible=1;if(getenv("GVDBG"))own.flags|=atoi(getenv("GVDBG"))<<8;}
 else{HANDLE mp=OpenFileMappingA(FILE_MAP_ALL_ACCESS,0,av[4]);if(!mp)return 2;lk=MapViewOfFile(mp,FILE_MAP_ALL_ACCESS,0,0,0);if(!lk)return 2;{char b[300];sprintf(b,"%s-m",av[4]);HANDLE m2=OpenFileMappingA(FILE_MAP_ALL_ACCESS,0,b);if(m2)lv=MapViewOfFile(m2,FILE_MAP_ALL_ACCESS,0,0,0);}parent=(HWND)(size_t)lk->parent;ep=OpenProcess(SYNCHRONIZE,0,lk->epid);}
 state(1,1,"starting");LARGE_INTEGER qf,q0;QueryPerformanceFrequency(&qf);QueryPerformanceCounter(&q0);
 #define T() ({LARGE_INTEGER q;QueryPerformanceCounter(&q);(double)(q.QuadPart-q0.QuadPart)/qf.QuadPart;})
 ID3D12Debug*dbg=0;if(getenv("DBG")&&SUCCEEDED(D3D12GetDebugInterface(&IID_ID3D12Debug,(void**)&dbg)))ID3D12Debug_EnableDebugLayer(dbg);
 IDXGIFactory4*f=0;CK(CreateDXGIFactory1(&IID_IDXGIFactory4,(void**)&f));IDXGIAdapter1*ad=0;IDXGIFactory4_EnumAdapters1(f,0,&ad);CK(D3D12CreateDevice((IUnknown*)ad,D3D_FEATURE_LEVEL_12_0,&IID_ID3D12Device,(void**)&dev));
 D3D12_COMMAND_QUEUE_DESC qd={0};CK(ID3D12Device_CreateCommandQueue(dev,&qd,&IID_ID3D12CommandQueue,(void**)&cq));CK(ID3D12Device_CreateCommandAllocator(dev,0,&IID_ID3D12CommandAllocator,(void**)&ua));CK(ID3D12Device_CreateCommandList(dev,0,0,ua,0,&IID_ID3D12GraphicsCommandList,(void**)&ul));CK(ID3D12Device_CreateFence(dev,0,0,&IID_ID3D12Fence,(void**)&fe));fev=CreateEventA(0,0,0,0);
 SIZE_T n;u8*db=rd(C("map/draws.bin"),&n);if(!db)die("no baked map",0,0);nd=((u32*)db)[0];nm=((u32*)db)[1];{u32 k=nd;nd0=nd;nd=nd0+NTP+NCL;if(nd>65535)nd=65535;cl0=nd-NCL;dr=calloc(nd+1,sizeof(DRW));memcpy(dr,db+8,(u64)k*sizeof(DRW));free(db);nmc=nm+2048;mdir=calloc(nmc,sizeof*mdir);mloc=calloc(nmc,4);char*q=_strdup(C("map"));for(u32 i=0;i<nm;i++){mdir[i]=q;mloc[i]=i;}tbi=calloc(nd+1,4);for(u32 i=0;i<nd;i++)tbi[i]=i;}
 state(1,5,"reading geometry");u8*geo=rd(C("map/geo.bin"),&n);gn=n&~255ull;gcap=gn+(24u<<20);{u64 hv=gn;u8*g=geo;GB=gbuf(g,hv);ID3D12Resource*o=GB;GB=buf(gcap,1,0,0);ID3D12GraphicsCommandList_CopyBufferRegion(ul,GB,0,o,0,hv);flush();ID3D12Resource_Release(o);}free(geo);
 MD_=calloc(nd+1,4);SI=calloc(nd+1,4);GZ=calloc(nd+1,4);OB=calloc(nd+1,16);{FILE*t=fopen(C("map/mode.bin"),"rb");if(t){fread(MD_,4,nd0,t);fclose(t);}t=fopen(C("map/obj.bin"),"rb");if(t){fread(OB,16,nd0,t);fclose(t);}}OB0=calloc(nd+1,16);memcpy(OB0,OB,16ull*nd);shp=calloc(nd+1,4);memset(shp,255,4*nd);tsh=calloc(nd+1,sizeof*tsh);for(u32 i=0;i<nd;i++)GZ[i]=-1;for(u32 i=nd0;i<nd;i++)OB[i][3]=-1e9f;{FILE*t=fopen(C("map/shp.bin"),"rb");if(t){fread(shp,4,nd0,t);fclose(t);}}
 state(1,10,"reading materials");logf_("%.1f s geometry\n",T());materials(0,nm,C("map/arr.txt"));logf_("%.1f s shaders\n",T());
 // texture memory: keep to what the card has free
 {u64 tot=0;u32 miss=0;for(u32 k=0;k<nm;k++)for(int i=0;i<64;i++)if(mt[k].tx[i]&&findtex(mt[k].tx[i])<0){u32 q=(u32)(mt[k].tx[i]^(mt[k].tx[i]>>32))*2654435761u>>16;while(THASH[q])q=(q+1)&65535;TX[nt].h=mt[k].tx[i];THASH[q]=++nt;char fn[500];sprintf(fn,"%s/%016llx.bin",TDIR,mt[k].tx[i]);WIN32_FILE_ATTRIBUTE_DATA fa;if(GetFileAttributesExA(fn,0,&fa))tot+=((u64)fa.nFileSizeHigh<<32)+fa.nFileSizeLow;else miss++;}
  nt=0;memset(THASH,0,sizeof THASH);memset(TX,0,sizeof TX);IDXGIAdapter3*a3=0;DXGI_QUERY_VIDEO_MEMORY_INFO vi={0};if(SUCCEEDED(IDXGIAdapter1_QueryInterface(ad,&IID_IDXGIAdapter3,(void**)&a3)))IDXGIAdapter3_QueryVideoMemoryInfo(a3,0,0,&vi);u64 fr=vi.Budget>vi.CurrentUsage?vi.Budget-vi.CurrentUsage:0;fr=fr/2;if(vi.Budget){u64 t=tot;while(t>fr&&mipskip<3){t=t*10/35;mipskip++;}}if(miss)logf_("WARNING: %u textures of this map are not in the texture folder, those surfaces draw dark (open the map once in the editor, it reads them from the game)\n",miss);logf_("textures %llu MB, budget %llu MB, top mips left out %u\n",tot>>20,vi.Budget>>20,mipskip);}
 {u32 c=0;for(u32 k=0;k<nm;k++){for(int i=0;i<64;i++)if(mt[k].tx[i])loadtex(mt[k].tx[i]);if(!(k&15))state(1,80+k*15/nm,"textures"),c++;}loadtex(0xffffffff00000110ull);loadtex(0xffffffff00000078ull);flush();upuse=0;}
 logf_("%.1f s: %u draws %d textures\n",T(),nd,nt);
 // constants
 u64 cbn=CBS*16+1024ull*(nmc+64)+256ull*(nd+256)+65536;CB=buf(cbn,2,(void**)&cm,0);memset(cm,0,cbn);for(u32 k=0;k<nm;k++)matcb(k);
 OBO=(16*CBS+1024ull*(nmc+64)+255)&~255ull;for(u32 i=0;i<nd;i++)*(u32*)(cm+OBO+256ull*i)=i;
 u32*bt=(u32*)(cm+2*CBS);bt[0]=bt[1]=bt[2]=bt[3]=1;for(int k=0;k<NAMB;k++)((float*)(cm+5*CBS+256*k))[0]=k?AMB_[k]:1;((float*)(cm+8*CBS))[4]=1;((float*)(cm+9*CBS))[4]=((float*)(cm+9*CBS))[5]=3;((float*)(cm+11*CBS))[4]=2;for(int i=0;i<4;i++)((float*)(cm+12*CBS))[i]=1;
 {FILE*t=fopen(C("g.bin"),"rb");if(t){fread(g0T,1,2928,t);fclose(t);}t=fopen(C("v.bin"),"rb");if(t){fread(v0T,1,2864,t);fclose(t);}((u32*)v0T)[178*4+1]|=16;v0T[131*4+3]=0;}
 {u8*t=malloc((u64)nd*960+960);memset(t,0,(u64)nd*960);for(u32 i=0;i<nd0;i++)memcpy(t+960ull*i,dr[i].tab,960);TB=gbuf(t,(u64)nd*960);free(t);}IM=buf((u64)nd*192+192,2,(void**)&imm,0);{SIZE_T in;u8*ib=rd(C("map/inst.bin"),&in);u8*t=calloc(nd+1,64);if(ib&&in>=64ull*nd0)memcpy(t,ib,64ull*nd0);IPB=gbuf(t,(u64)nd*64+64);free(t);}IRB=buf((u64)nd*4+64,2,(void**)&irm,0);for(u32 i=0;i<nd;i++)irm[i]=irnd(dr[i].mat);GI=buf((u64)nd*256+256,2,(void**)&gim,0);for(u32 i=0;i<nd0;i++){memcpy(imm+192ull*i,dr[i].mat,192);memcpy(gim+256ull*i,dr[i].mat,192);}
 for(u32 i=0;i<nd0;i++)GZ[i]=mt[dr[i].m].gl?gn2++:-1;ngz=gn2;gn2+=600;if(gn2>GLC)gn2=GLC;if(ngz>gn2)ngz=gn2;u8*zm;ZB=buf((u64)gn2*64+256,2,(void**)&zm,0);memset(zm,0,gn2*64+256);
 {SIZE_T shn;float*shd=rd(C("map/sh.bin"),&shn);D3D12_HEAP_PROPERTIES hp={1};D3D12_RESOURCE_DESC d;memset(&d,0,sizeof d);d.Dimension=4;d.Width=1;d.Height=1;d.DepthOrArraySize=gn2;d.MipLevels=1;d.Format=DXGI_FORMAT_R32G32B32A32_FLOAT;d.SampleDesc.Count=1;
  for(int k=0;k<8;k++){CK(ID3D12Device_CreateCommittedResource(dev,&hp,0,&d,D3D12_RESOURCE_STATE_COPY_DEST,0,&IID_ID3D12Resource,(void**)&V3[k]));u8*mp;ID3D12Resource*up=buf((u64)gn2*256,2,(void**)&mp,0);memset(mp,0,gn2*256);
   for(int i=0;i<gn2;i++)((float*)(zm+64*i))[14]=(i+.5f)/gn2;for(u32 i=0;i<nd0;i++)if(GZ[i]>=0&&GZ[i]<gn2){float*o=(float*)(mp+256*GZ[i]);if(k==7)o[0]=o[1]=o[2]=o[3]=1;else if(shp[i]>=0&&shd&&(u64)(shp[i]+1)*128<=shn)memcpy(o,shd+32*shp[i]+4*k,16);}
   D3D12_TEXTURE_COPY_LOCATION a,t;memset(&a,0,sizeof a);memset(&t,0,sizeof t);a.pResource=up;a.Type=1;a.PlacedFootprint.Footprint.Format=d.Format;a.PlacedFootprint.Footprint.Width=1;a.PlacedFootprint.Footprint.Height=1;a.PlacedFootprint.Footprint.Depth=gn2;a.PlacedFootprint.Footprint.RowPitch=256;t.pResource=V3[k];ID3D12GraphicsCommandList_CopyTextureRegion(ul,&t,0,0,0,&a,0);bar(ul,V3[k],D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();ID3D12Resource_Release(up);}free(shd);}
 // descriptor heaps
 NH=1000000;D3D12_DESCRIPTOR_HEAP_DESC hd={0,NH,1,0};CK(ID3D12Device_CreateDescriptorHeap(dev,&hd,&IID_ID3D12DescriptorHeap,(void**)&sh));hd.Type=1;hd.NumDescriptors=16;ID3D12DescriptorHeap*smh;CK(ID3D12Device_CreateDescriptorHeap(dev,&hd,&IID_ID3D12DescriptorHeap,(void**)&smh));hd.Flags=0;hd.Type=2;CK(ID3D12Device_CreateDescriptorHeap(dev,&hd,&IID_ID3D12DescriptorHeap,(void**)&rh));hd.Type=3;CK(ID3D12Device_CreateDescriptorHeap(dev,&hd,&IID_ID3D12DescriptorHeap,(void**)&dh));
 sc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(sh);sg=ID3D12DescriptorHeap_GetGPUDescriptorHandleForHeapStart(sh);is_=ID3D12Device_GetDescriptorHandleIncrementSize(dev,0);u32 im=ID3D12Device_GetDescriptorHandleIncrementSize(dev,1);D3D12_GPU_DESCRIPTOR_HANDLE smg=ID3D12DescriptorHeap_GetGPUDescriptorHandleForHeapStart(smh);D3D12_CPU_DESCRIPTOR_HANDLE smc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(smh);
 for(int i=0;i<16;i++){D3D12_SAMPLER_DESC sd;memset(&sd,0,sizeof sd);sd.Filter=D3D12_FILTER_ANISOTROPIC;sd.MaxAnisotropy=8;sd.AddressU=sd.AddressV=sd.AddressW=1;sd.ComparisonFunc=1;sd.MaxLOD=1000;D3D12_CPU_DESCRIPTOR_HANDLE q={smc.ptr+i*im};ID3D12Device_CreateSampler(dev,&sd,q);}
 UB=NH-64;geoviews();
 // lighting data
 compute();rset();{float*l=rd(C("lut.bin"),&n);ID3D12Resource*t=tex(DXGI_FORMAT_R32G32_FLOAT,32,32,1,1,0,D3D12_RESOURCE_STATE_COPY_DEST,0);u8*mp;ID3D12Resource*up=buf(256*32+512,2,(void**)&mp,0);for(int i=0;i<32;i++)memcpy(mp+256*i,l+64*i,256);D3D12_TEXTURE_COPY_LOCATION a,b;memset(&a,0,sizeof a);memset(&b,0,sizeof b);a.pResource=up;a.Type=1;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_R32G32_FLOAT,32,32,1,256};a.PlacedFootprint.Footprint=q;b.pResource=t;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b,0,0,0,&a,0);bar(ul,t,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();srvtex(CT+5,t,DXGI_FORMAT_R32G32_FLOAT);memcpy(F.AOF,l+2048,512);}
 {u32*s=rd(C("grain.bin"),&n);if(s&&n>=8&&n>=8+4ull*s[0]*s[1]){u32 w=s[0],h=s[1],pt=(w*4+255)&~255;ID3D12Resource*t=tex(DXGI_FORMAT_R8G8B8A8_UNORM,w,h,1,1,0,D3D12_RESOURCE_STATE_COPY_DEST,0);u8*mp;ID3D12Resource*up=buf((u64)pt*h,2,(void**)&mp,0);for(u32 y=0;y<h;y++)memcpy(mp+(u64)pt*y,(u8*)(s+2)+(u64)w*4*y,w*4);D3D12_TEXTURE_COPY_LOCATION a,b;memset(&a,0,sizeof a);memset(&b,0,sizeof b);a.pResource=up;a.Type=1;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_R8G8B8A8_UNORM,w,h,1,pt};a.PlacedFootprint.Footprint=q;b.pResource=t;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b,0,0,0,&a,0);bar(ul,t,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();ID3D12Resource_Release(up);srvtex(CT+26,t,DXGI_FORMAT_R8G8B8A8_UNORM);hasgr=1;}else srvtex(CT+26,0,DXGI_FORMAT_R8G8B8A8_UNORM);free(s);}
 {u32*s=rd(C("sky.bin"),&n);if(s){u32 w=s[0],h=s[1];float*c=(float*)(s+2);memcpy(F.SC2,c+8,16);memcpy(F.SC3,c+12,16);ID3D12Resource*t=tex(DXGI_FORMAT_R16G16B16A16_FLOAT,w,h,1,1,0,D3D12_RESOURCE_STATE_COPY_DEST,0);u32 pt=(w*8+255)&~255;u8*mp;ID3D12Resource*up=buf((u64)pt*h,2,(void**)&mp,0);for(u32 y=0;y<h;y++)memcpy(mp+(u64)pt*y,(u8*)(c+16)+(u64)w*8*y,w*8);D3D12_TEXTURE_COPY_LOCATION a,b;memset(&a,0,sizeof a);memset(&b,0,sizeof b);a.pResource=up;a.Type=1;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_R16G16B16A16_FLOAT,w,h,1,pt};a.PlacedFootprint.Footprint=q;b.pResource=t;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b,0,0,0,&a,0);bar(ul,t,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();ID3D12Resource_Release(up);srvtex(CT+6,t,DXGI_FORMAT_R16G16B16A16_FLOAT);F.HASSKY=1;free(s);}else srvtex(CT+6,0,DXGI_FORMAT_R16G16B16A16_FLOAT);}
 {u8*l=rd(C("luts.bin"),&n);u32 k=l&&n>=4?*(u32*)l:0;if(k>64)k=64;if(k&&n>=4+131072ull*k){D3D12_HEAP_PROPERTIES hp={1};D3D12_RESOURCE_DESC d;memset(&d,0,sizeof d);d.Dimension=4;d.Width=d.Height=32;d.DepthOrArraySize=32*k;d.MipLevels=1;d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;ID3D12Resource*t;CK(ID3D12Device_CreateCommittedResource(dev,&hp,0,&d,D3D12_RESOURCE_STATE_COPY_DEST,0,&IID_ID3D12Resource,(void**)&t));u8*mp;ID3D12Resource*up=buf(256ull*32*32*k,2,(void**)&mp,0);for(u32 i=0;i<32*32*k;i++)memcpy(mp+256ull*i,l+4+128ull*i,128);
  D3D12_TEXTURE_COPY_LOCATION a,b;memset(&a,0,sizeof a);memset(&b,0,sizeof b);a.pResource=up;a.Type=1;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_R8G8B8A8_UNORM,32,32,32*k,256};a.PlacedFootprint.Footprint=q;b.pResource=t;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b,0,0,0,&a,0);bar(ul,t,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();ID3D12Resource_Release(up);D3D12_SHADER_RESOURCE_VIEW_DESC s;memset(&s,0,sizeof s);s.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;s.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE3D;s.Format=DXGI_FORMAT_R8G8B8A8_UNORM;s.Texture3D.MipLevels=1;ID3D12Device_CreateShaderResourceView(dev,t,&s,cpu(CT+15));F.EX[0]=k;}
  else{D3D12_SHADER_RESOURCE_VIEW_DESC s;memset(&s,0,sizeof s);s.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;s.ViewDimension=D3D12_SRV_DIMENSION_TEXTURE3D;s.Format=DXGI_FORMAT_R8G8B8A8_UNORM;s.Texture3D.MipLevels=1;ID3D12Device_CreateShaderResourceView(dev,0,&s,cpu(CT+15));}free(l);}
 ID3D12Resource*fro=buf(100*57*64*16,1,0,4);uavs(CT+21,fro,100*57*64,16);
 ID3D12Resource*sds=tex(DXGI_FORMAT_R32_TYPELESS,SHS,SHS,1,1,2,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,DXGI_FORMAT_D32_FLOAT);srvtex(CT+14,sds,DXGI_FORMAT_R32_FLOAT);D3D12_CPU_DESCRIPTOR_HANDLE sdc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(dh);sdc.ptr+=ID3D12Device_GetDescriptorHandleIncrementSize(dev,3);{D3D12_DEPTH_STENCIL_VIEW_DESC dv;memset(&dv,0,sizeof dv);dv.Format=DXGI_FORMAT_D32_FLOAT;dv.ViewDimension=D3D12_DSV_DIMENSION_TEXTURE2D;ID3D12Device_CreateDepthStencilView(dev,sds,&dv,sdc);}
 u32 nlamp=0,nls=0,lsat=0;float*LM=0;{u32*b=rd(C("lamps.bin"),&n);if(b&&n>=8&&n>=8+128ull*b[0]){nlamp=b[0];nls=b[1];LM=(float*)(b+2);}srvbuf(CT+27,nlamp?gbuf(LM,128ull*nlamp):0,nlamp?nlamp:1,128);F.NLAMP=nlamp;}
 ID3D12Resource*lsd=nls?tex(DXGI_FORMAT_R32_TYPELESS,LSZ*8,LSZ*4,1,1,2,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,DXGI_FORMAT_D32_FLOAT):0;srvtex(CT+28,lsd,DXGI_FORMAT_R32_FLOAT);D3D12_CPU_DESCRIPTOR_HANDLE lsc=ID3D12DescriptorHeap_GetCPUDescriptorHandleForHeapStart(dh);lsc.ptr+=2*ID3D12Device_GetDescriptorHandleIncrementSize(dev,3);if(lsd){D3D12_DEPTH_STENCIL_VIEW_DESC dv;memset(&dv,0,sizeof dv);dv.Format=DXGI_FORMAT_D32_FLOAT;dv.ViewDimension=D3D12_DSV_DIMENSION_TEXTURE2D;ID3D12Device_CreateDepthStencilView(dev,lsd,&dv,lsc);}
 {OBR=gbuf(OB,16ull*nd);srvbuf(CT+7,OBR,nd,16);F.NOBJ=nd;}
 {u8*l=rd(C("lp.bin"),&n);u32 k=l?*(u32*)l:0;F.NLP=k;if(k){LPN=k;LPP=malloc(172ull*k);memcpy(LPP,l+36,172ull*k);}if(k){memcpy(F.DIM,l+4,12);memcpy(F.LO,l+16,16);for(int j=0;j<3;j++)F.EX[1+j]=((float*)(l+36+172ull*(k-1)))[15+4*j];u32 nl=*(u32*)(l+32),cells=F.DIM[0]*F.DIM[1]*F.DIM[2];u8*p=l+36;srvbuf(CT+8,gbuf(p,172ull*k),k,172);p+=172ull*k;srvbuf(CT+9,gbuf(p,8ull*cells),cells,8);p+=8ull*cells;srvbuf(CT+10,gbuf(p,4ull*nl),nl,4);}else{srvbuf(CT+8,0,1,172);srvbuf(CT+9,0,1,8);srvbuf(CT+10,0,1,4);}free(l);}
 hpn=CUBE0;float*PB=0;u32 ncube=0;{u32*b=rd(C("probes.bin"),&n);F.NPROBE=b?b[0]:0;if(F.NPROBE>8192)F.NPROBE=8192;if(F.NPROBE){PB=malloc(160ull*F.NPROBE);memcpy(PB,b+1,160ull*0);}
  if(F.NPROBE){u32 st=(n-4)/b[0];if(st!=160)die("probe record",st,0);memcpy(PB,b+1,160ull*F.NPROBE);srvbuf(CT+11,gbuf(b+1,160ull*F.NPROBE),F.NPROBE,160);}else srvbuf(CT+11,0,1,160);
  u32*ci=rd(C("cubes.bin"),&n);u8*cd=rd(C("cubes.dat"),&n);ncube=ci?ci[0]:0;for(u32 i=0;i<ncube;i++){u32 w=ci[1+4*i],nmp=ci[2+4*i],off=ci[3+4*i],fs=ci[4+4*i];ID3D12Resource*t=tex(DXGI_FORMAT_BC6H_UF16,w,w,6,nmp,0,D3D12_RESOURCE_STATE_COPY_DEST,0);u8*mp;ID3D12Resource*up=buf((u64)(fs+65536)*6,2,(void**)&mp,0);u64 at=0;
   for(int fc=0;fc<6;fc++){u64 o=0;for(u32 k=0;k<nmp;k++){u32 px=w>>k;if(!px)px=1;u32 nb=(px+3)>>2,pt=(nb*16+255)&~255;o=(o+511)&~511ull;at=(at+511)&~511ull;u64 cnt=(u64)pt*(nb-1)+nb*16;if(off+(u64)fc*fs+o+cnt<=n)memcpy(mp+at,cd+off+(u64)fc*fs+o,cnt);
     D3D12_TEXTURE_COPY_LOCATION a,b2;memset(&a,0,sizeof a);memset(&b2,0,sizeof b2);a.pResource=up;a.Type=1;a.PlacedFootprint.Offset=at;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_BC6H_UF16,nb*4,nb*4,1,pt};a.PlacedFootprint.Footprint=q;b2.pResource=t;b2.SubresourceIndex=fc*nmp+k;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b2,0,0,0,&a,0);at+=(u64)pt*nb;o+=(u64)pt*nb;}}
   bar(ul,t,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);flush();ID3D12Resource_Release(up);D3D12_SHADER_RESOURCE_VIEW_DESC s;memset(&s,0,sizeof s);s.Shader4ComponentMapping=D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;s.ViewDimension=D3D12_SRV_DIMENSION_TEXTURECUBE;s.Format=DXGI_FORMAT_BC6H_UF16;s.TextureCube.MipLevels=nmp;ID3D12Device_CreateShaderResourceView(dev,t,&s,cpu(hpn++));}free(cd);}
 hpn=(hpn+63)&~63u;for(u32 k=0;k<nm;k++){if(mt[k].ok)mt[k].tab=mtable(&mt[k],k,0);if(md[k].ok)md[k].tab=mtable(&md[k],k,1);}logf_("%.1f s: %u descriptors, %u probes %u cubes %u light points %u regions\n",T(),hpn,F.NPROBE,ncube,F.NLP,nreg);
 ordA=malloc(4*nd+4);ordG=malloc(4*nd+4);ordC=malloc(4*nd+4);gd=malloc(4*nd+4);orders();overlay();
 // frames
 ID3D12Resource*HB=buf(1024,1,0,4),*HZ,*HR[3];void*hz;HZ=buf(1024,2,&hz,0);memset(hz,0,1024);u32*hm[3];for(int i=0;i<3;i++)HR[i]=buf(1024,3,(void**)&hm[i],0);uav(CT+18,HB,0,256);
 ID3D12CommandAllocator*ca[3];ID3D12GraphicsCommandList*cl;for(int i=0;i<3;i++)CK(ID3D12Device_CreateCommandAllocator(dev,0,&IID_ID3D12CommandAllocator,(void**)&ca[i]));CK(ID3D12Device_CreateCommandList(dev,0,0,ca[0],0,&IID_ID3D12GraphicsCommandList,(void**)&cl));ID3D12GraphicsCommandList_Close(cl);
 u8*fm;ID3D12Resource*FB=buf(3*FBS,2,(void**)&fm,0);u64 ffv[3]={0};u32 fi=0;
 IDXGISwapChain3*sw=0;ID3D12Resource*bb[3]={0};
 if(!shot){wev=CreateEventA(0,0,0,0);_beginthreadex(0,0,wth,0,0,0);WaitForSingleObject(wev,5000);if(!wnd)die("window",__LINE__,0);lk->hwnd=(u32)(size_t)wnd;RECT r;GetClientRect(parent,&r);W=r.right>16?r.right:16;H=r.bottom>16?r.bottom:16;
  DXGI_SWAP_CHAIN_DESC1 sd;memset(&sd,0,sizeof sd);sd.Width=W;sd.Height=H;sd.Format=DXGI_FORMAT_R8G8B8A8_UNORM;sd.SampleDesc.Count=1;sd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;sd.BufferCount=3;sd.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;IDXGISwapChain1*s1;CK(IDXGIFactory4_CreateSwapChainForHwnd(f,(IUnknown*)cq,wnd,&sd,0,0,&s1));CK(IDXGISwapChain1_QueryInterface(s1,&IID_IDXGISwapChain3,(void**)&sw));IDXGIFactory4_MakeWindowAssociation(f,wnd,1|2|4);for(int i=0;i<3;i++)CK(IDXGISwapChain3_GetBuffer(sw,i,&IID_ID3D12Resource,(void**)&bb[i]));}
 targets();livetest();state(2,100,"ready");booted=1;float ev=0,S[NK];int evset=0,acc=0,shown=0;u32 frame=0,mseq=0;float pe[3]={1e9},pf[3],pfo=0;double last=T(),idle=0;float la=-1,lb=0,lt=1,scen[4]={1e9f,0,0,0},ssun[3]={0};int sdirty=1;sat(lk->eye,S);
 for(;;){
  if(!shot){if(lk->quit||!wnd||(ep&&WaitForSingleObject(ep,0)==0)){break;}{HWND np=(HWND)(size_t)lk->parent;if(np)parent=np;if(!IsWindow(parent)){Sleep(30);continue;}}
   if(!lk->visible){if(shown){ShowWindowAsync(wnd,SW_HIDE);shown=0;}Sleep(30);continue;}if(!shown){SetWindowPos(wnd,HWND_TOP,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_SHOWWINDOW|SWP_ASYNCWINDOWPOS);shown=1;acc=0;}
   RECT r;GetClientRect(parent,&r);u32 w=r.right>16?r.right:16,h=r.bottom>16?r.bottom:16;if(w!=W||h!=H){for(int i=0;i<3;i++)waitf(ffv[i]);waitf(fv);W=w;H=h;SetWindowPos(wnd,HWND_TOP,0,0,W,H,SWP_NOACTIVATE|SWP_ASYNCWINDOWPOS);for(int i=0;i<3;i++)ID3D12Resource_Release(bb[i]);CK(IDXGISwapChain3_ResizeBuffers(sw,3,W,H,0,0));for(int i=0;i<3;i++)CK(IDXGISwapChain3_GetBuffer(sw,i,&IID_ID3D12Resource,(void**)&bb[i]));targets();acc=0;}}
  float eye[3],fw[3],fov=lk->fov;memcpy(eye,lk->eye,12);memcpy(fw,lk->fwd,12);float l=sqrtf(fw[0]*fw[0]+fw[1]*fw[1]+fw[2]*fw[2]);if(!(l>1e-6f)){fw[0]=0;fw[1]=0;fw[2]=1;l=1;}for(int i=0;i<3;i++)fw[i]/=l;if(fabsf(fw[1])>.9999f){fw[0]+=.005f;}
  if(memcmp(pe,eye,12)||memcmp(pf,fw,12)||pfo!=fov)acc=0;memcpy(pe,eye,12);memcpy(pf,fw,12);pfo=fov;
  if(lk->moveseq!=mseq){mseq=lk->moveseq;for(int i=0;i<3;i++)waitf(ffv[i]);u32 k=lk->nmove;if(k>4096)k=4096;sdirty=1;lsat=0;for(u32 j=0;j<k;j++)moved(lk->mv[j].id,lk->mv[j].m);objup();acc=0;}
  if(lv&&lv->seq!=lv->ack){for(int i=0;i<3;i++)waitf(ffv[i]);waitf(fv);u32 r=live();lv->ack=lv->seq;if(r&2){sdirty=1;lsat=0;acc=0;}if(r)idle=0;}
  double now=T();float dt=(float)(now-last);last=now;if(dt>.2f)dt=.2f;
  if(acc>=32&&!shot&&idle>1.0){Sleep(15);lk->ms=0;idle+=dt;if(idle>3)idle=3;continue;}if(acc<32)idle=0;else idle+=dt;
  {float St[NK];sat(eye,St);if(St[48]<.5f)St[143]=0;if(la<0)la=lb=St[143],lt=1;if(St[143]!=lb){if(lt>.5f)la=lb;lb=St[143];lt=0;}lt=shot||lt>.995f?1:lt+(1-lt)*(1-expf(-dt*4));if(lt<1&&acc>1)acc=1;float k=shot?1:1-expf(-dt*4);for(int i=0;i<NK-1;i++){float d=St[i]-S[i];if(fabsf(d)>1e-4f*(1+fabsf(St[i]))&&!shot){acc=acc>1?1:acc;}S[i]+=d*k;if(fabsf(St[i]-S[i])<1e-4f*(1+fabsf(St[i])))S[i]=St[i];}}
  // camera
  double fd[3]={fw[0],fw[1],fw[2]},rr[3]={fd[2],0,-fd[0]},rl=sqrt(rr[0]*rr[0]+rr[2]*rr[2]);rr[0]/=rl;rr[2]/=rl;double up[3]={fd[1]*rr[2]-fd[2]*rr[1],fd[2]*rr[0]-fd[0]*rr[2],fd[0]*rr[1]-fd[1]*rr[0]};
  double P11=fov>1?1/tan(fov*.5*3.14159265358979/180):v0T[94*4+1],P00=-P11*H/W,P22=v0T[95*4+2],P23=v0T[95*4+3];float jx=0,jy=0;if(acc>0){jx=(halton(acc&1023,2)-.5f)*2/W;jy=(halton(acc&1023,3)-.5f)*2/H;}
  double V[16]={rr[0],rr[1],rr[2],-(rr[0]*eye[0]+rr[2]*eye[2]),up[0],up[1],up[2],-(up[0]*eye[0]+up[1]*eye[1]+up[2]*eye[2]),fd[0],fd[1],fd[2],-(fd[0]*eye[0]+fd[1]*eye[1]+fd[2]*eye[2]),0,0,0,1},VR[16],P[16]={P00,0,jx,0,0,P11,jy,0,0,0,P22,P23,0,0,1,0},WM[16],RM[16],IR[16],PI[16]={1/P00,0,0,-jx/P00,0,1/P11,0,-jy/P11,0,0,0,1,0,0,1/P23,-P22/P23},VT[16],IV[16];
  memcpy(VR,V,128);VR[3]=VR[7]=VR[11]=0;mul(WM,P,V);mul(RM,P,VR);for(int i=0;i<4;i++)for(int j=0;j<4;j++)VT[4*i+j]=VR[4*j+i];mul(IR,VT,PI);memcpy(IV,VT,128);IV[3]=eye[0];IV[7]=eye[1];IV[11]=eye[2];
  u32 fx=fi;fi=(fi+1)%3;waitf(ffv[fx]);u8*fb=fm+fx*FBS;u64 fva=va(FB)+fx*FBS;float*g=(float*)fb,*v=(float*)(fb+8192);
  if(ffv[fx]){u32*h=hm[fx];u64 tot=0;for(int i=0;i<256;i++)tot+=h[i];if(tot){u64 tg=(u64)((tot-1)*S[22]/100),a=0;int b=0;for(;b<256;b++){a+=h[b];if(a>tg)break;}float q=-16+22*(b+.5f)/256;float e=S[19]-(q+6);if(e<S[20])e=S[20];if(e>S[21])e=S[21];e+=S[23];if(!evset||shot)ev=e;else{float d=e-ev;ev+=d*(1-expf(-dt*3));if(fabsf(d)>.03f&&acc>4)acc=4;}evset=1;}}
  if(lk->flags&1)ev=lk->ev;
  memcpy(g,g0T,2928);memcpy(v,v0T,2864);for(int i=60;i<62;i++)memcpy(g+4*i,eye,12);g[56]=W;g[57]=H;g[58]=1.f/W;g[59]=1.f/H;
  put4(v,0,V,0);put4(v,97,V,0);put4(v,4,WM,0);put4(v,8,WM,0);put4(v,101,RM,0);put4(v,109,RM,0);put4(v,105,IR,1);put4(v,113,WM,1);memcpy(v+48,eye,12);for(int j=0;j<4;j++){v[88*4+j]=v[89*4+j]=(float)WM[12+j];}for(int i=0;i<12;i++)v[175*4+i]=(float)IV[i];v[93*4]=(float)P00;v[94*4+1]=(float)P11;v[91*4]=1.f/W;v[91*4+1]=1.f/H;v[91*4+2]=-1.f/W;v[91*4+3]=1.f/H;
  // lighting constants
  for(int i=0;i<3;i++){F.CR[i]=rr[i];F.CU[i]=up[i];F.CF[i]=fd[i];F.EYE[i]=eye[i];}F.CR[3]=jx;F.CU[3]=jy;F.EV=ev;F.P00=P00;F.P11=P11;F.ZA=P22;F.ZB=P23;F.W=W;F.H=H;F.FRAME=frame;F.ACC=acc+1;F.DBG=lk->flags>>8&15;
  {float in=S[3]>0?S[3]:0,sl=sqrtf(S[4]*S[4]+S[5]*S[5]+S[6]*S[6]);for(int i=0;i<3;i++){F.SUN[i]=powf((S[i]>0?S[i]:0)*in,2.2f);F.SUND[i]=sl>.5f?-S[4+i]/sl:0;F.SKYM[i]=powf(S[13+i]*S[16]>0?S[13+i]*S[16]:0,2.2f);}if(sl<.5f)F.SUN[0]=F.SUN[1]=F.SUN[2]=0;F.SUNR=S[7]!=0?S[7]:.2f;F.IBL=S[8]*S[9];F.SKYH=S[11];F.SKYR=S[12];F.SKYS=S[17];F.SKYG=S[18]>0?S[18]:1;F.CAO=S[10]!=0;}
  // picture and fog settings (order of KEYS in gv_bake.py)
  {float(*P)[4]=F.PP,(*G)[4]=F.FG,(*B)[4]=F.HB;
   P[0][0]=S[24]*.22f;P[0][1]=S[28]*.22f;P[0][2]=S[25];P[0][3]=S[26];P[1][0]=S[27]>1?S[27]:1;P[1][1]=S[29];for(int i=0;i<6;i++)P[1+(i+2)/4][(i+2)&3]=S[30+i];
   {float zz=(S[37]-.5f)/(S[38]!=0?S[38]:1);P[3][0]=zz;P[3][1]=zz*H/W*S[39];P[3][2]=1/(1.5f-S[37]);P[3][3]=powf(1-S[36]>0?1-S[36]:0,2.2f);}
   P[4][0]=S[40];P[4][1]=S[41];P[4][2]=S[42]>.5f&&S[43]>.1f?S[43]:0;P[4][3]=73143*.0049f/((S[44]>.1f?S[44]:8)*(S[43]>.2f?S[43]-.07f:45));
   P[5][0]=S[45];P[5][1]=.2f+8*S[46];P[5][2]=S[47];P[5][3]=1/(1-S[47]>.01f?1-S[47]:.01f);P[6][0]=la;P[6][1]=lb;P[6][2]=lt;P[6][3]=S[49]>.01f?1/S[49]:1;P[7][0]=F.EX[0];P[7][1]=S[50];P[7][2]=S[51];P[7][3]=S[137];F.GR[0]=hasgr?S[144]:0;F.GR[1]=S[140];F.GR[2]=S[142];F.GR[3]=S[141];F.GO[0]=W/256.f;F.GO[1]=H/256.f;F.GO[2]=frame*.61803399f;F.GO[2]-=floorf(F.GO[2]);F.GO[3]=frame*.75487767f;F.GO[3]-=floorf(F.GO[3]);
   int on=S[52]>.5f;G[0][0]=on;G[0][1]=S[53]*.5f;G[0][2]=1-S[54];G[0][3]=S[55]>.5f?S[56]*.1f:0;G[1][0]=S[57];G[1][1]=S[58]>.5f?S[59]*.01f:0;G[1][2]=S[60];{float hf=S[61]*S[61]+.0005f;G[1][3]=S[61]<0?-hf:hf;if(G[1][3]>16)G[1][3]=16;if(G[1][3]<-16)G[1][3]=-16;}
   G[2][0]=S[62]>.5f?S[63]*.1f:0;G[2][1]=S[64]+S[67]*eye[1];G[2][2]=1/(S[66]>.01f?S[66]:.01f);G[2][3]=S[65];G[3][0]=S[68];G[3][1]=S[69];G[3][2]=S[110];G[3][3]=S[94]>.5f?S[95]:1;
   G[4][0]=S[70]>.5f?S[71]*.1f:0;G[4][1]=S[72]+S[75]*eye[1];G[4][2]=1/(S[74]>.01f?S[74]:.01f);G[4][3]=S[73];G[5][0]=S[76];G[5][1]=S[77];G[5][2]=S[87];G[5][3]=S[88]>.5f?S[89]:S[87];
   for(int i=0;i<3;i++){float a=S[79]>.5f?S[81+i]:0;G[6][i]=a*S[80];G[7][i]=a*S[78];G[8][i]=S[84+i];float sn=S[135]>.5f?powf((S[i]>0?S[i]:0)*(S[136]>0?S[136]:0),2.2f):F.SUN[i];G[9][i]=S[92]>.5f?sn*S[93]*S[98+i]:0;}
   G[6][3]=S[90]>.5f?S[91]:S[87];G[7][3]=S[111]>.5f?S[112]:1e9f;{float q=G[5][3]<G[6][3]?G[5][3]:G[6][3];G[5][2]=S[87]<q?S[87]:q;}G[8][3]=S[96]*S[96];G[9][3]=S[97];G[10][0]=S[104]>.5f?cosf(S[105]*.0174532925f):-2;G[10][1]=S[101]>.5f?S[102]:-1;G[10][2]=S[101]>.5f?S[103]:0;G[10][3]=S[107]+(S[109]>.5f?eye[1]:0);G[11][0]=S[106]>.5f?1/(S[108]>.01f?S[108]:.01f):0;
   for(int k=0;k<2;k++){float*q=S+113+8*k;for(int i=0;i<3;i++)B[2*k][i]=q[2+i]*q[5];B[2*k][3]=q[0];B[2*k+1][0]=q[1];B[2*k+1][1]=q[6]>0?q[6]:1e5f;B[2*k+1][2]=q[7]>1?q[7]:1;B[2*k+1][3]=q[1]!=0;}B[3][3]=S[122]!=0?S[129]:0;B[4][0]=S[130];B[4][1]=1-S[138];B[4][1]=B[4][1]<0?0:B[4][1]>1?1:B[4][1];B[4][2]=S[139]<-1?-1:S[139]>1?1:S[139];
   B[5][0]=S[131];B[5][1]=S[132];B[5][2]=S[133];B[5][3]=S[134]-S[133]>.01f?S[134]-S[133]:.01f;}
  int ldraw=0;float LC_[4];
  // sun shadow map for the fog: a square of 2*SHR metres around the camera, drawn again when the camera or the sun moved
  int sdraw=0;if(F.FG[0][0]>0&&(F.FG[9][0]>0||F.FG[9][1]>0||F.FG[9][2]>0)){float c2[3];for(int i=0;i<3;i++)c2[i]=eye[i]+fw[i]*SHR*.5f;float q=0,qs=0;for(int i=0;i<3;i++){q+=(c2[i]-scen[i])*(c2[i]-scen[i]);qs+=fabsf(F.SUND[i]-ssun[i]);}if(q>100||qs>1e-3f||sdirty){sdraw=1;sdirty=0;memcpy(scen,c2,12);memcpy(ssun,F.SUND,12);}}
  {double f3[3]={-ssun[0],-ssun[1],-ssun[2]},r3[3]={f3[2],0,-f3[0]},q=sqrt(r3[0]*r3[0]+r3[2]*r3[2]);if(q<1e-4){r3[0]=1;r3[2]=0;q=1;}r3[0]/=q;r3[2]/=q;double u3[3]={f3[1]*r3[2]-f3[2]*r3[1],f3[2]*r3[0]-f3[0]*r3[2],f3[0]*r3[1]-f3[1]*r3[0]},se[3];for(int i=0;i<3;i++)se[i]=scen[i]-f3[i]*200;
   double A[16]={r3[0],r3[1],r3[2],0,u3[0],u3[1],u3[2],0,f3[0],f3[1],f3[2],0,0,0,0,1},AR[16],Q[16]={-1/SHR,0,0,0,0,1/SHR,0,0,0,0,1/400.,0,0,0,0,1},AW[16],AQ[16];memcpy(AR,A,128);for(int r=0;r<3;r++)A[4*r+3]=-(A[4*r]*se[0]+A[4*r+1]*se[1]+A[4*r+2]*se[2]);mul(AW,Q,A);mul(AQ,Q,AR);
   for(int r=0;r<3;r++){for(int j=0;j<3;j++)F.SM[r][j]=(float)AW[4*r+j];F.SM[r][3]=(float)(AW[4*r]*eye[0]+AW[4*r+1]*eye[1]+AW[4*r+2]*eye[2]+AW[4*r+3]);}
   if(sdraw){float*g2=(float*)(fb+24576),*v2=(float*)(fb+32768),e2[3]={(float)se[0],(float)se[1],(float)se[2]};memcpy(g2,g,8192);memcpy(v2,v,8192);for(int i=60;i<62;i++)memcpy(g2+4*i,e2,12);put4(v2,0,A,0);put4(v2,97,A,0);put4(v2,4,AW,0);put4(v2,8,AW,0);put4(v2,101,AQ,0);put4(v2,109,AQ,0);put4(v2,113,AW,1);memcpy(v2+48,e2,12);for(int j=0;j<4;j++)v2[88*4+j]=v2[89*4+j]=(float)AW[12+j];for(int r=0;r<3;r++){v2[175*4+4*r]=(float)r3[r];v2[175*4+4*r+1]=(float)u3[r];v2[175*4+4*r+2]=(float)f3[r];v2[175*4+4*r+3]=e2[r];}}
   float*lam=0;if(!sdraw&&lsat<nls)for(u32 q=0;q<nlamp;q++)if(LM[32*q+24]==(float)lsat)lam=LM+32*q;
   if(lam){ldraw=1;memcpy(LC_,lam,16);for(int j=0;j<3;j++){r3[j]=lam[26+j];u3[j]=lam[29+j];f3[j]=lam[8+j];se[j]=lam[j];}double zn=.05,zf=lam[3]+.05,k=lam[25],Q2[16]={-k,0,0,0,0,k,0,0,0,0,zf/(zf-zn),-zn*zf/(zf-zn),0,0,1,0};if(lam[11]==1){Q2[5]=lam[18];Q2[10]=1/(zf-zn);Q2[11]=-zn/(zf-zn);Q2[14]=0;Q2[15]=1;LC_[3]+=1/lam[25]+1/lam[18];}for(int j=0;j<3;j++){A[j]=r3[j];A[4+j]=u3[j];A[8+j]=f3[j];}A[3]=A[7]=A[11]=0;memcpy(AR,A,128);for(int r=0;r<3;r++)A[4*r+3]=-(A[4*r]*se[0]+A[4*r+1]*se[1]+A[4*r+2]*se[2]);mul(AW,Q2,A);mul(AQ,Q2,AR);float*g2=(float*)(fb+24576),*v2=(float*)(fb+32768),e2[3]={(float)se[0],(float)se[1],(float)se[2]};memcpy(g2,g,8192);memcpy(v2,v,8192);for(int i=60;i<62;i++)memcpy(g2+4*i,e2,12);put4(v2,0,A,0);put4(v2,97,A,0);put4(v2,4,AW,0);put4(v2,8,AW,0);put4(v2,101,AQ,0);put4(v2,109,AQ,0);put4(v2,113,AW,1);memcpy(v2+48,e2,12);for(int j=0;j<4;j++)v2[88*4+j]=v2[89*4+j]=(float)AW[12+j];for(int r=0;r<3;r++){v2[175*4+4*r]=(float)r3[r];v2[175*4+4*r+1]=(float)u3[r];v2[175*4+4*r+2]=(float)f3[r];v2[175*4+4*r+3]=e2[r];}}}
  float pl[5][4];for(int k=0;k<5;k++)for(int j=0;j<4;j++)pl[k][j]=(float)(k==4?WM[12+j]:WM[12+j]+(k&1?-1:1)*WM[4*(k>>1)+j]);for(int k=0;k<5;k++){float q=sqrtf(pl[k][0]*pl[k][0]+pl[k][1]*pl[k][1]+pl[k][2]*pl[k][2]);for(int j=0;j<4;j++)pl[k][j]/=q;}
  #define VIS(o) ({int _v=1;for(int _k=0;_k<5;_k++)if(pl[_k][0]*(o)[0]+pl[_k][1]*(o)[1]+pl[_k][2]*(o)[2]+pl[_k][3]<-(o)[3]){_v=0;break;}if(_v){float _a=(o)[0]-eye[0],_b=(o)[1]-eye[1],_c=(o)[2]-eye[2];float _d=sqrtf(_a*_a+_b*_b+_c*_c);if(_d>(o)[3]&&(o)[3]*P11*H*.5f<_d*0.75f)_v=0;}_v;})
  memset(F.VIS,0,sizeof F.VIS);for(u32 i=0;i<F.NPROBE;i++){float*q=PB+40*i+32;float o[4]={(q[0]+q[4])/2,(q[1]+q[5])/2,(q[2]+q[6])/2,0};o[3]=sqrtf((q[4]-q[0])*(q[4]-q[0])+(q[5]-q[1])*(q[5]-q[1])+(q[6]-q[2])*(q[6]-q[2]))/2;int in=1;for(int k=0;k<5;k++)if(pl[k][0]*o[0]+pl[k][1]*o[1]+pl[k][2]*o[2]+pl[k][3]<-o[3])in=0;if(in){u32 wd=i>>5;F.VIS[(wd>>1)*4+(wd&1)]|=1u<<(i&31);}}
  memcpy(fb+16384,&F,sizeof F);
  // draw
  ID3D12CommandAllocator_Reset(ca[fx]);ID3D12GraphicsCommandList_Reset(cl,ca[fx],0);float z[4]={0};for(int i=0;i<7;i++)ID3D12GraphicsCommandList_ClearRenderTargetView(cl,rv[i],z,0,0);for(int i=0;i<2;i++)ID3D12GraphicsCommandList_ClearRenderTargetView(cl,grv[i],z,0,0);ID3D12GraphicsCommandList_ClearDepthStencilView(cl,dc,1,1,0,0,0);
  D3D12_VIEWPORT vpp={0,0,W,H,0,1};D3D12_RECT sr={0,0,W,H};ID3D12GraphicsCommandList_RSSetViewports(cl,1,&vpp);ID3D12GraphicsCommandList_RSSetScissorRects(cl,1,&sr);ID3D12DescriptorHeap*hs[2]={sh,smh};ID3D12GraphicsCommandList_SetDescriptorHeaps(cl,2,hs);ID3D12GraphicsCommandList_IASetPrimitiveTopology(cl,4);D3D12_INDEX_BUFFER_VIEW iv={va(GB),(UINT)gn,DXGI_FORMAT_R16_UINT};ID3D12GraphicsCommandList_IASetIndexBuffer(cl,&iv);
  for(u32 i=0;i<nG;i++){float*o=OB[ordG[i]];gd[ordG[i]]=(o[0]-eye[0])*fw[0]+(o[1]-eye[1])*fw[1]+(o[2]-eye[2])*fw[2];}qsort(ordG,nG,4,cmpD);
  u32 drawn=0;if(sdraw){bar(cl,sds,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_DEPTH_WRITE);ID3D12GraphicsCommandList_ClearDepthStencilView(cl,sdc,1,1,0,0,0);D3D12_VIEWPORT v3={0,0,SHS,SHS,0,1};D3D12_RECT r3={0,0,SHS,SHS};ID3D12GraphicsCommandList_RSSetViewports(cl,1,&v3);ID3D12GraphicsCommandList_RSSetScissorRects(cl,1,&r3);ID3D12GraphicsCommandList_OMSetRenderTargets(cl,0,0,0,&sdc);}
  if(ldraw){bar(cl,lsd,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_DEPTH_WRITE);D3D12_RECT r3={LSZ*(lsat&7),LSZ*(lsat>>3),LSZ*(lsat&7)+LSZ,LSZ*(lsat>>3)+LSZ};D3D12_VIEWPORT v3={r3.left,r3.top,LSZ,LSZ,0,1};ID3D12GraphicsCommandList_ClearDepthStencilView(cl,lsc,1,1,0,1,&r3);ID3D12GraphicsCommandList_RSSetViewports(cl,1,&v3);ID3D12GraphicsCommandList_RSSetScissorRects(cl,1,&r3);ID3D12GraphicsCommandList_OMSetRenderTargets(cl,0,0,0,&lsc);}
  for(int pass=sdraw||ldraw?-1:0;pass<3;pass++){if(pass==0&&(sdraw||ldraw)){bar(cl,sdraw?sds:lsd,D3D12_RESOURCE_STATE_DEPTH_WRITE,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);ID3D12GraphicsCommandList_RSSetViewports(cl,1,&vpp);ID3D12GraphicsCommandList_RSSetScissorRects(cl,1,&sr);}u64 vva=pass<0?fva+24576:fva;u32*od=pass==0?ordC:pass==2?ordG:ordA,cnt=pass==0?nC:pass==2?nG:nA;ID3D12RootSignature*lrs=0;ID3D12PipelineState*lps=0;M*lm=0;
   if(pass==2){if(nlt){litdraw(cl,RM,eye);ID3D12GraphicsCommandList_IASetIndexBuffer(cl,&iv);}bar(cl,ds,D3D12_RESOURCE_STATE_DEPTH_WRITE,D3D12_RESOURCE_STATE_COPY_SOURCE);ID3D12GraphicsCommandList_CopyResource(cl,zc,ds);bar(cl,ds,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_DEPTH_WRITE);}
   if(pass>=0)ID3D12GraphicsCommandList_OMSetRenderTargets(cl,pass==2?2:pass?7:0,pass==2?grv:pass?rv:0,0,&dc);
   for(u32 x=0;x<cnt;x++){u32 i=od[x];M*m=pass>0||(pass<0&&mt[dr[i].m].sps)?&mt[dr[i].m]:&md[dr[i].m];ID3D12PipelineState*ps_=pass<0&&m->sps?m->sps:m->ps;if(!ps_)continue;
    if(pass<0&&ldraw){float*o=OB[i],a=o[0]-LC_[0],b=o[1]-LC_[1],e=o[2]-LC_[2],q=LC_[3]+o[3];if(o[3]<.02f||a*a+b*b+e*e>q*q)continue;}else if(pass<0){float*o=OB[i],d[3]={o[0]-eye[0],o[1]-eye[1],o[2]-eye[2]},a=F.SM[0][0]*d[0]+F.SM[0][1]*d[1]+F.SM[0][2]*d[2]+F.SM[0][3],b=F.SM[1][0]*d[0]+F.SM[1][1]*d[1]+F.SM[1][2]*d[2]+F.SM[1][3],e=1+o[3]/SHR;if(o[3]<.15f||fabsf(a)>e||fabsf(b)>e)continue;}else if(!VIS(OB[i]))continue;
    if(ps_!=lps){ID3D12GraphicsCommandList_SetPipelineState(cl,ps_);lps=ps_;}
    int nr=m->rs!=lrs;if(nr){ID3D12GraphicsCommandList_SetGraphicsRootSignature(cl,m->rs);lrs=m->rs;lm=0;if(m->pS>=0)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pS,smg);if(m->pG>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pG,vva);if(m->pV>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pV,vva+8192);
     for(int k=0;k<m->n;k++)if(m->r[k].ty!='s'&&m->r[k].hi==0xffffffff)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pb[k],gpu(m->r[k].sp==6003?UB:UB+32));}
    if(m!=lm){lm=m;if(m->pT>=0)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pT,gpu(m->tab));}
    if(m->pTB>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pTB,va(TB)+960ull*tbi[i]);if(m->pIM>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIM,va(IM)+192ull*i);if(m->pIP>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIP,va(IPB)+64ull*tbi[i]);if(m->pIR>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIR,va(IRB)+4ull*i);
    if(m->pOB>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pOB,va(CB)+OBO+256ull*i);if(m->pLM>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pLM,m->gl?va(CB)+OBO+256ull*i:va(CB)+(MD_[i]==3?9:MD_[i]==2?11:8)*CBS);
    if(m->pGL>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pGL,va(CB)+(MD_[i]==1?8:11)*CBS);if(m->pGM>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pGM,va(GI)+256ull*i);if(m->pGZ>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pGZ,va(ZB)+64ull*(GZ[i]<0||GZ[i]>=gn2?0:GZ[i]));
    ID3D12GraphicsCommandList_DrawIndexedInstanced(cl,dr[i].ic,1,dr[i].ib/2,0,0);drawn+=pass>=0;}}
  // light
  u32 SR=D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,RT=D3D12_RESOURCE_STATE_RENDER_TARGET;bar(cl,ds,D3D12_RESOURCE_STATE_DEPTH_WRITE,D3D12_RESOURCE_STATE_COPY_SOURCE);ID3D12GraphicsCommandList_CopyResource(cl,zg,ds);bar(cl,ds,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_DEPTH_WRITE);bar(cl,zc,D3D12_RESOURCE_STATE_COPY_DEST,SR);bar(cl,zg,D3D12_RESOURCE_STATE_COPY_DEST,SR);ID3D12Resource*rs_[7]={rt[0],rt[1],rt[4],rt[5],grt[0],rt[2],rt[6]};for(int i=0;i<7;i++)bar(cl,rs_[i],RT,SR);
  bar(cl,HB,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_DEST);ID3D12GraphicsCommandList_CopyBufferRegion(cl,HB,0,HZ,0,1024);bar(cl,HB,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
  ID3D12GraphicsCommandList_SetComputeRootSignature(cl,crs);ID3D12GraphicsCommandList_SetComputeRootConstantBufferView(cl,0,fva+16384);ID3D12GraphicsCommandList_SetComputeRootDescriptorTable(cl,1,gpu(CT));ID3D12GraphicsCommandList_SetComputeRootDescriptorTable(cl,2,gpu(CUBE0));
  {static const u8 od[]={0,4,5,1,2,6,3};for(int q=0;q<NCS;q++){int i=od[q];if((i==4||i==5)&&F.DBG==5)continue;ID3D12GraphicsCommandList_SetPipelineState(cl,cps[i]);
    if(i==4){ID3D12GraphicsCommandList_Dispatch(cl,25,15,1);uavb(cl);}
    else if(i==6){for(int st=0;st<23;st++){int op,lv;if(st<6){op=0;lv=st;}else if(st<18){op=1+(st&1);lv=(st-6)>>1;}else{op=3;lv=22-st;}u32 k=op|lv<<8,w=W>>(lv+2),h=H>>(lv+2);ID3D12GraphicsCommandList_SetComputeRoot32BitConstant(cl,3,k,0);ID3D12GraphicsCommandList_Dispatch(cl,(w>1?w+7:8)/8,(h>1?h+7:8)/8,1);uavb(cl);}}
    else{u32 k=i==2?16:8;ID3D12GraphicsCommandList_Dispatch(cl,(W+k-1)/k,(H+k-1)/k,1);uavb(cl);}}}
  bar(cl,HB,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_SOURCE);ID3D12GraphicsCommandList_CopyBufferRegion(cl,HR[fx],0,HB,0,1024);bar(cl,HB,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COMMON);
  if(nov||nln){double PJ_[16]={P00,0,0,0,0,P11,0,0,0,0,P22,P23,0,0,1,0},Q[16];mul(Q,PJ_,V);drawover(cl,Q,fx);}
  for(int i=0;i<7;i++)bar(cl,rs_[i],SR,RT);bar(cl,zc,SR,D3D12_RESOURCE_STATE_COPY_DEST);bar(cl,zg,SR,D3D12_RESOURCE_STATE_COPY_DEST);
  if(sw){u32 bi=IDXGISwapChain3_GetCurrentBackBufferIndex(sw);bar(cl,fin,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_SOURCE);bar(cl,bb[bi],0,D3D12_RESOURCE_STATE_COPY_DEST);ID3D12GraphicsCommandList_CopyResource(cl,bb[bi],fin);bar(cl,bb[bi],D3D12_RESOURCE_STATE_COPY_DEST,0);bar(cl,fin,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_UNORDERED_ACCESS);}
  CK(ID3D12GraphicsCommandList_Close(cl));ID3D12CommandList*lc=(void*)cl;double c0=T();ID3D12CommandQueue_ExecuteCommandLists(cq,1,&lc);if(sw)CK(IDXGISwapChain3_Present(sw,1,0));ID3D12CommandQueue_Signal(cq,fe,ffv[fx]=++fv);
  if(shot){waitf(fv);chk();if(frame>=40||frame<3)logf_("frame %u: cpu %.1f ms, gpu %.1f ms, drawn %u, EV %.2f\n",frame,(c0-now)*1000,(T()-c0)*1000,drawn,ev);}
  lk->ms=lk->ms*.9f+dt*100;lk->drawn=drawn;lk->total=nd0;lk->ev=lk->flags&1?lk->ev:ev;if(ldraw){lsat++;acc=0;}if(!(shot&&ldraw))frame++;if(acc<1000&&!ldraw)acc++;
  if(shot&&frame==6)acc=0;
  if(shot&&frame==44){u8*mp;u32 pt=(W*4+255)&~255;ID3D12Resource*rb=buf((u64)pt*H,3,(void**)&mp,0);bar(ul,fin,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_SOURCE);D3D12_TEXTURE_COPY_LOCATION a,b;memset(&a,0,sizeof a);memset(&b,0,sizeof b);a.pResource=fin;b.pResource=rb;b.Type=1;D3D12_SUBRESOURCE_FOOTPRINT q={DXGI_FORMAT_R8G8B8A8_UNORM,W,H,1,pt};b.PlacedFootprint.Footprint=q;ID3D12GraphicsCommandList_CopyTextureRegion(ul,&b,0,0,0,&a,0);flush();FILE*o=fopen(av[4],"wb");for(u32 y=0;y<H;y++)fwrite(mp+(u64)pt*y,1,W*4,o);fclose(o);logf_("%.1f s done\n",T());return 0;}
 }
 waitf(fv);if(wnd)PostMessageA(wnd,WM_CLOSE,0,0);state(3,0,"closed");return 0;}
