// Surface colour, glow, holes and metal of every triangle, read with the game's own shaders (for the lightmapper, ../lightbake).
// LB_MAT=<out file> LB_FIRST=<u32 first triangle of draw i, ~0 = leave out> LB_SKIP=<file of texture numbers to leave empty (lightmaps)>  gameview <cache> <tex> -shot x 2048 2048 0 0 0 0 0 1
#define MK 8
#define MT 256
#define MW (MK*MT)
static u64*lbsk;static u32 nlbsk;static int lbskip(u64 h){if(!lbsk){const char*f=getenv("LB_SKIP");SIZE_T n=0;lbsk=f?rd(f,&n):0;nlbsk=n/8;if(!lbsk)lbsk=malloc(8);}for(u32 i=0;i<nlbsk;i++)if(lbsk[i]==h)return 1;return 0;}
static ID3D12DescriptorHeap*lbsmh;
static float lbhalf(u32 h){u32 e=h>>10&31,m=h&1023;if(e==31)return 0;float v=e?ldexpf(1+m/1024.f,(int)e-15):ldexpf(m/1024.f,-14);return h>>15?0:v;}
static void matbake(const char*out,D3D12_GPU_DESCRIPTOR_HANDLE smp,D3D12_GPU_DESCRIPTOR_HANDLE smp0,ID3D12Resource*cbv){
 SIZE_T n;u32*first=rd(getenv("LB_FIRST"),&n);u32 ntri=first[n/4-1];
 // pipelines with the extra stage
 typedef struct{u64 k;void*p;SIZE_T n;}GS;static GS gs[4096];int ngs=0;int*gi=calloc(nm*2,4);memset(gi,255,nm*8);
 {FILE*t=fopen(C("map/gs.txt"),"r");u32 k,d;u64 h;while(t&&fscanf(t,"%u %u %llx",&k,&d,&h)==3){int j;for(j=0;j<ngs;j++)if(gs[j].k==h)break;if(j==ngs){char fn[600];sprintf(fn,"%s/../gs/%016llx.gs",TDIR,h);gs[j].k=h;gs[j].p=rd(fn,&gs[j].n);ngs++;}if(k<nm)gi[2*k+d]=gs[j].p?j:-1;}if(t)fclose(t);}
 typedef struct{int so,g;ID3D12RootSignature*rs;ID3D12PipelineState*p;}Q;static Q qs[8192];int nq=0;ID3D12PipelineState**ps[2];ID3D12RootSignature**rsg=calloc(nm*2,8);
 struct{ID3D12RootSignature*o,*r;}static rc[4096];int nrc=0;
 for(int d=0;d<2;d++){ps[d]=calloc(nm,8);for(u32 k=0;k<nm;k++){M*m=d?&md[k]:&mt[k];if(!m->ok||m->gl||m->psoid<0||gi[2*k+d]<0)continue;int j;for(j=0;j<nq;j++)if(qs[j].so==m->psoid&&qs[j].g==gi[2*k+d])break;
  if(j==nq){// the same root signature with one more number for the stage
   D3D12_GRAPHICS_PIPELINE_STATE_DESC g=PJ[m->psoid].g;g.GS.pShaderBytecode=gs[gi[2*k+d]].p;g.GS.BytecodeLength=gs[gi[2*k+d]].n;g.RasterizerState.CullMode=1;qs[nq].so=m->psoid;qs[nq].g=gi[2*k+d];
   g.pRootSignature=m->rs;HRESULT h=ID3D12Device_CreateGraphicsPipelineState(dev,&g,&IID_ID3D12PipelineState,(void**)&qs[nq].p);if(FAILED(h)){logf_("mat pipeline %u %d %08lx\n",k,d,(unsigned long)h);qs[nq].p=0;}nq++;}
  ps[d][k]=qs[j].p;}}
 logf_("mat: %d pipelines, %u triangles\n",nq,ntri);(void)rc;(void)nrc;(void)rsg;
 ID3D12Resource*r0[4]={rt[0],rt[1],rt[4],ds};u32 bpp[4]={8,8,8,4};u8*mp[4];ID3D12Resource*rb[4];for(int i=0;i<4;i++)rb[i]=buf((u64)MW*bpp[i]*MW,3,(void**)&mp[i],0);
 u32*o=calloc((u64)ntri+1,20);ID3D12CommandAllocator*a;ID3D12GraphicsCommandList*cl;CK(ID3D12Device_CreateCommandAllocator(dev,0,&IID_ID3D12CommandAllocator,(void**)&a));CK(ID3D12Device_CreateCommandList(dev,0,0,a,0,&IID_ID3D12GraphicsCommandList,(void**)&cl));ID3D12GraphicsCommandList_Close(cl);
 u32 d0=0;for(u32 b=0;b<ntri;b+=MT*MT){u32 e=b+MT*MT;
  ID3D12CommandAllocator_Reset(a);ID3D12GraphicsCommandList_Reset(cl,a,0);float z[4]={0};for(int i=0;i<7;i++)ID3D12GraphicsCommandList_ClearRenderTargetView(cl,rv[i],z,0,0);ID3D12GraphicsCommandList_ClearDepthStencilView(cl,dc,1,1,0,0,0);
  D3D12_VIEWPORT vp={0,0,MW,MW,0,1};D3D12_RECT sr={0,0,MW,MW};ID3D12GraphicsCommandList_RSSetViewports(cl,1,&vp);ID3D12GraphicsCommandList_RSSetScissorRects(cl,1,&sr);ID3D12DescriptorHeap*hs[2]={sh,0};hs[1]=lbsmh;ID3D12GraphicsCommandList_SetDescriptorHeaps(cl,2,hs);ID3D12GraphicsCommandList_IASetPrimitiveTopology(cl,4);D3D12_INDEX_BUFFER_VIEW iv={va(GB),(UINT)gn,DXGI_FORMAT_R16_UINT};ID3D12GraphicsCommandList_IASetIndexBuffer(cl,&iv);
  while(d0<nd0&&(first[d0+1]<=b))d0++;
  for(int pass=0;pass<2;pass++){ID3D12GraphicsCommandList_OMSetRenderTargets(cl,pass?7:0,pass?rv:0,0,&dc);
   for(u32 i=d0;i<nd0&&first[i]<e;i++){u32 t0=first[i],t1=first[i+1];if(t1<=b||t1<=t0)continue;u32 k=dr[i].m;M*m=pass?&mt[k]:&md[k];ID3D12PipelineState*p=ps[!pass][k];if(!p)continue;u32 s=t0<b?b-t0:0,c=(t1>e?e:t1)-t0-s;
    ID3D12GraphicsCommandList_SetPipelineState(cl,p);ID3D12GraphicsCommandList_SetGraphicsRootSignature(cl,m->rs);if(m->pS>=0)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pS,pass?smp:smp0);if(m->pG>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pG,va(cbv)+(m->old?4096:0));if(m->pV>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pV,va(cbv)+8192);
    for(int q=0;q<m->n;q++)if(m->r[q].ty!='s'&&m->r[q].hi==0xffffffff)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pb[q],gpu(m->r[q].sp==6003?UB:UB+32));
    if(m->pT>=0)ID3D12GraphicsCommandList_SetGraphicsRootDescriptorTable(cl,m->pT,gpu(m->tab));
    if(m->pTB>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pTB,va(TB)+960ull*tbi[i]);if(m->pIM>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIM,va(IM)+192ull*i);if(m->pIP>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIP,va(IPB)+64ull*tbi[i]);if(m->pIR>=0)ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,m->pIR,va(IRB)+4ull*i);
    if(m->pOB>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pOB,va(CB)+OBO+256ull*i);if(m->pLM>=0)ID3D12GraphicsCommandList_SetGraphicsRootConstantBufferView(cl,m->pLM,va(CB)+(MD_[i]==3?9:MD_[i]==2?11:8)*CBS);
    ID3D12GraphicsCommandList_SetGraphicsRoot32BitConstant(cl,m->pB,t0+s-b,0);
    ID3D12GraphicsCommandList_DrawIndexedInstanced(cl,c*3,1,dr[i].ib/2+3*s,0,0);}}
  for(int i=0;i<4;i++){u32 st=i==3?D3D12_RESOURCE_STATE_DEPTH_WRITE:D3D12_RESOURCE_STATE_RENDER_TARGET;bar(cl,r0[i],st,D3D12_RESOURCE_STATE_COPY_SOURCE);D3D12_TEXTURE_COPY_LOCATION x,y;memset(&x,0,sizeof x);memset(&y,0,sizeof y);x.pResource=r0[i];y.pResource=rb[i];y.Type=1;static const u32 ff[4]={DXGI_FORMAT_R16G16B16A16_UINT,DXGI_FORMAT_R16G16B16A16_UINT,DXGI_FORMAT_R16G16B16A16_FLOAT,DXGI_FORMAT_R32_TYPELESS};D3D12_SUBRESOURCE_FOOTPRINT q={ff[i],MW,MW,1,MW*bpp[i]};y.PlacedFootprint.Footprint=q;ID3D12GraphicsCommandList_CopyTextureRegion(cl,&y,0,0,0,&x,0);bar(cl,r0[i],D3D12_RESOURCE_STATE_COPY_SOURCE,st);}
  CK(ID3D12GraphicsCommandList_Close(cl));ID3D12CommandList*lc=(void*)cl;ID3D12CommandQueue_ExecuteCommandLists(cq,1,&lc);ID3D12CommandQueue_Signal(cq,fe,++fv);waitf(fv);chk();
  static float p22[256];if(!p22[255])for(int i=0;i<256;i++)p22[i]=powf(i/255.f,2.2f);
  for(u32 t=b;t<e&&t<ntri;t++){u32 q=t-b,X=(q%MT)*MK,Y=(q/MT)*MK;float s[3]={0},em[3]={0},me=0,ro=0,tr=0;u32 cnt=0;u64 mk=0;
   for(int y=0;y<MK;y++)for(int x=0;x+y<MK;x++){u64 at=(u64)(Y+y)*MW+X+x;if(((float*)mp[3])[at]>=1)continue;mk|=1ull<<(8*y+x);unsigned short*A=(unsigned short*)mp[0]+4*at,*B=(unsigned short*)mp[1]+4*at,*E=(unsigned short*)mp[2]+4*at;cnt++;
    s[0]+=p22[A[0]&255];s[1]+=p22[A[0]>>8];s[2]+=p22[A[1]&255];ro+=(A[3]&255)/255.f;if(B[1]&8192)me+=((B[1]>>8)&31)/31.f;else tr+=((B[1]>>8)&31)/31.f;if(!(B[0]&32768))for(int c=0;c<3;c++)em[c]+=lbhalf(E[c]);}
   u32*w=o+5*(u64)t;float k=cnt?1.f/cnt:0,al=1;u32 v=0;for(int c=0;c<3;c++){int h=(int)(sqrtf(s[c]*k)*255+.5f);v|=(u32)(h>255?255:h)<<(8*c);}w[0]=v|(u32)(cnt*255/36)<<24;(void)al;
   float mx=0;for(int c=0;c<3;c++){em[c]*=k;if(em[c]>mx)mx=em[c];}if(mx>1e-6f){int ex=(int)floorf(log2f(mx))+1;if(ex<-15)ex=-15;if(ex>16)ex=16;float sc=ldexpf(512,-ex);u32 r=(u32)(em[0]*sc),g=(u32)(em[1]*sc),bb=(u32)(em[2]*sc);if(r>511)r=511;if(g>511)g=511;if(bb>511)bb=511;w[1]=r|g<<9|bb<<18|(u32)(ex+15)<<27;}
   w[2]=(u32)mk;w[3]=(u32)(mk>>32);w[4]=(u32)(me*k*255)|(u32)(ro*k*255)<<8|(u32)(tr*k*255)<<16;}
  if(!(b/(MT*MT)%32))logf_("mat %u / %u\n",b,ntri);}
 FILE*f=fopen(out,"wb");fwrite(o,20,ntri,f);fclose(f);logf_("mat done\n");}
// GV_COPIES=<file>: one line a copy, "<model folder>|12 numbers" (3x4 rows, put on top of the pieces' own places).  For test pictures.
static void copies(const char*f){FILE*t=fopen(f,"r");char l[900];u32 sl=0;while(t&&fgets(l,900,t)){char*q=strchr(l,'|');if(!q)continue;*q++=0;float m[12];for(int i=0;i<12;i++)m[i]=strtof(q,&q);u32 a=0,k=0;if(!pack(l,&a,&k))continue;
 for(u32 i=0;i<k;i++){float*b=(float*)dr[a+i].mat,r[12];for(int y=0;y<3;y++)for(int x=0;x<4;x++)r[4*y+x]=m[4*y]*b[x]+m[4*y+1]*b[4+x]+m[4*y+2]*b[8+x]+(x==3?m[4*y+3]:0);clone(sl++,a+i,r);}}if(t)fclose(t);objup();orders();}
// GV_TEX2/vtx.bin: corner light the bake of a placed object changed: {draw, count, 4 numbers a corner}
static void bakevtx(void){char fn[600];if(!getenv("GV_TEX2"))return;sprintf(fn,"%s/vtx.bin",getenv("GV_TEX2"));SIZE_T n;u8*b=rd(fn,&n),*p=b;if(!b)return;while((SIZE_T)(p-b)+8<=n){u32 i=((u32*)p)[0],c=((u32*)p)[1];p+=8;if((SIZE_T)(p-b)+16ull*c>n)break;
 if(i<nd0){u64 at=gadd(p,16ull*c);u32*w=(u32*)dr[i].tab+12*19;memset(w,0,48);w[0]=(u32)(at>>4);w[3]=c;upd(TB,960ull*i+48*19,w,48);}p+=16ull*c;}free(b);}
