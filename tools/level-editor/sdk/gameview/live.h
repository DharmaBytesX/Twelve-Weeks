// Everything the editor adds while the game view runs: models drawn with the game's shaders (packs + copies of their pieces),
// and the editor's own marker meshes and lines, drawn over the finished picture with a depth test.
#define NPC 512      /* cut-out pieces of level meshes: the last template slots */
static void upd(ID3D12Resource*r,u64 off,const void*p,u64 n){if(!n)return;u8*m;ID3D12Resource*u=buf(n+16,2,(void**)&m,0);memcpy(m,p,n);ID3D12GraphicsCommandList_CopyBufferRegion(ul,r,off,u,0,n);flush();ID3D12Resource_Release(u);}
static void objup(void){upd(OBR,0,OB,16ull*nd);}
// geometry memory that is still free: grows in steps (the old contents are copied on the card)
static u64 gadd(const void*p,u64 n){u64 at=(gn+255)&~255ull;if(at+n+1024>gcap){u64 c=(at+n+(48u<<20)+65535)&~65535ull;ID3D12Resource*o=GB;GB=buf(c,1,0,0);ID3D12GraphicsCommandList_CopyBufferRegion(ul,GB,0,o,0,at<gcap?at:gcap);flush();ID3D12Resource_Release(o);gcap=c;geoviews();}upd(GB,at,p,n);gn=(at+n+255)&~255ull;return at;}
static void orders(void){nA=nG=nC=0;for(u32 i=0;i<nd;i++){if(i>=nd0&&i<cl0){i=cl0-1;continue;}if(!dr[i].ic)continue;M*m=&mt[dr[i].m];if(m->ps){if(m->gl)ordG[nG++]=i;else ordA[nA++]=i;}if(md[dr[i].m].ps)ordC[nC++]=i;}qsort(ordA,nA,4,cmpA);qsort(ordC,nC,4,cmpC);}
// a model folder (export_map.py, model mode): its pieces become templates nd0+first ..
static int pack(const char*dir,u32*first,u32*count){
 char fn[600];SIZE_T n;sprintf(fn,"%s/draws.bin",dir);u8*db=rd(fn,&n);if(!db||n<8)return 0;u32 k=((u32*)db)[0],m2=((u32*)db)[1];if(n<8+sizeof(DRW)*(u64)k||nd0+ntp+k>cl0-NPC||nm+m2>nmc){logf_("model %s: no room (%u pieces, %u materials)\n",dir,k,m2);free(db);return 0;}
 sprintf(fn,"%s/geo.bin",dir);u8*geo=rd(fn,&n);if(!geo){free(db);return 0;}u64 base=gadd(geo,n);free(geo);
 char*q=_strdup(dir);for(u32 i=0;i<m2;i++){mdir[nm+i]=q;mloc[nm+i]=i;}sprintf(fn,"%s/arr.txt",dir);u32 k0=nm;materials(nm,nm+m2,fn);
 for(u32 i=k0;i<k0+m2;i++){for(int j=0;j<64;j++)if(mt[i].tx[j])loadtex(mt[i].tx[j]);matcb(i);}flush();upuse=0;for(int j=0;j<NAMB;j++)((float*)(cm+5*CBS+256*j))[0]=j?AMB_[j]:1;
 for(u32 i=k0;i<k0+m2;i++){if(mt[i].ok)mt[i].tab=mtable(&mt[i],i,0);if(md[i].ok)md[i].tab=mtable(&md[i],i,1);}nm+=m2;
 u32 f=nd0+ntp;memcpy(dr+f,db+8,(u64)k*sizeof(DRW));free(db);u8*tb=malloc(960ull*k+960);
 for(u32 i=f;i<f+k;i++){dr[i].m+=k0;dr[i].ib+=(u32)base;for(int j=0;j<20;j++){u32*w=(u32*)(dr[i].tab+48*j);if(w[3]&0x7fffff)w[0]+=(u32)(w[1]>>24?base>>2:base>>4);}memcpy(tb+960ull*(i-f),dr[i].tab,960);}
 upd(TB,960ull*f,tb,960ull*k);free(tb);
 struct{const char*f;void*p;u32 st;}L[3]={{"mode.bin",MD_+f,4},{"obj.bin",OB0+f,16},{"shp.bin",shp+f,4}};for(int j=0;j<3;j++){sprintf(fn,"%s/%s",dir,L[j].f);FILE*t=fopen(fn,"rb");if(t){fread(L[j].p,L[j].st,k,t);fclose(t);}}
 for(u32 i=f;i<f+k;i++)OB[i][3]=-1e9f;
 sprintf(fn,"%s/inst.bin",dir);u8*ib=rd(fn,&n);if(ib&&n>=64ull*k)upd(IPB,64ull*f,ib,64ull*k);free(ib);
 sprintf(fn,"%s/sh.bin",dir);float*sd=rd(fn,&n);int use=0;for(u32 i=f;i<f+k;i++){tsh[i]=0;if(shp[i]>=0&&sd&&(u64)(shp[i]+1)*128<=n){tsh[i]=sd+32*shp[i];use=1;}}if(!use)free(sd);
 ntp+=k;*first=f;*count=k;logf_("model %s: %u pieces, %u materials\n",dir,k,m2);return 1;}
// light points around a place (the same blend as lp.py)
static void lightat(const float*ob,float*o){
 float w[512];u32 id[512],n=0;memset(o,0,128);float R_=6;
 if(LPN>1)for(u32 i=0;i+1<LPN;i++){float*p=LPP+43*i,d[3]={p[0]-ob[0],p[1]-ob[1],p[2]-ob[2]};float q=d[0]*d[0]+d[1]*d[1]+d[2]*d[2];if(q>=R_*R_||n>=512)continue;
  float sp=ob[3]/R_;if(sp>1)sp=1;float W_=(.5f+.5f*sp)*exp2f(-q/(R_*R_)*12),L=sqrtf(q);
  if(L>1e-5f){float e[3]={-d[0]/L,-d[1]/L,-d[2]/L},*u=p+9,*a=p+12,b[3]={u[1]*a[2]-u[2]*a[1],u[2]*a[0]-u[0]*a[2],u[0]*a[1]-u[1]*a[0]},x=a[0]*e[0]+a[1]*e[1]+a[2]*e[2],y=b[0]*e[0]+b[1]*e[1]+b[2]*e[2],z=u[0]*e[0]+u[1]*e[1]+u[2]*e[2],*D=p+3;float dd=(D[x<0]*x*x+D[y>=0?2:3]*y*y+D[z>=0?4:5]*z*z)/(x*x+y*y+z*z);if(dd>1)dd=1;float m=.8f*dd,l6=L/6>1?1:L/6,f=(-.2f+l6-m)/(dd-m>1e-9f?dd-m:1e-9f);f=f<0?0:f>1?1:f;if(dd<1)W_*=1-f*f*(3-2*f);}
  u32 j=n++;while(j&&w[j-1]<W_){w[j]=w[j-1];id[j]=id[j-1];j--;}w[j]=W_;id[j]=i;}
 if(n>10)n=10;float t=0;for(u32 j=0;j<n;j++){t+=w[j];for(int c=0;c<28;c++)o[c]+=LPP[43*id[j]+15+c]*w[j];}
 if(t>1e-4f)for(int c=0;c<28;c++)o[c]/=t;else if(LPN)memcpy(o,LPP+43*(LPN-1)+15,112);}
static u8 gzu[GLC];
static void glasslight(u32 i,u32 src){float sh_[32];if(tsh[src])memcpy(sh_,tsh[src],128);else lightat(OB[i],sh_);u8*mp;ID3D12Resource*up=buf(8*256,2,(void**)&mp,0);memset(mp,0,2048);
 for(int k=0;k<8;k++){float*o=(float*)(mp+256*k);if(k==7)o[0]=o[1]=o[2]=o[3]=1;else memcpy(o,sh_+4*k,16);D3D12_TEXTURE_COPY_LOCATION a,t;memset(&a,0,sizeof a);memset(&t,0,sizeof t);a.pResource=up;a.Type=1;a.PlacedFootprint.Offset=256*k;a.PlacedFootprint.Footprint.Format=DXGI_FORMAT_R32G32B32A32_FLOAT;a.PlacedFootprint.Footprint.Width=a.PlacedFootprint.Footprint.Height=a.PlacedFootprint.Footprint.Depth=1;a.PlacedFootprint.Footprint.RowPitch=256;t.pResource=V3[k];
  bar(ul,V3[k],D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COPY_DEST);ID3D12GraphicsCommandList_CopyTextureRegion(ul,&t,0,0,GZ[i],&a,0);bar(ul,V3[k],D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_ALL_SHADER_RESOURCE);}
 flush();ID3D12Resource_Release(up);}
// copy of a model piece (or of a piece of the map): slot, source piece, matrix; source 0xffffffff takes the copy away
static int clone(u32 slot,u32 src,const float*m){u32 i=cl0+slot;if(i>=nd)return 0;int ch=0;
 if(src>=cl0){if(dr[i].ic){dr[i].ic=0;OB[i][3]=-1e9f;if(GZ[i]>=0){gzu[GZ[i]]=0;GZ[i]=-1;}ch=1;}return ch;}
 if(!dr[src].ic)return 0;if(dr[i].ic!=dr[src].ic||tbi[i]!=tbi[src]||dr[i].m!=dr[src].m||dr[i].ib!=dr[src].ib){dr[i].m=dr[src].m;dr[i].ic=dr[src].ic;dr[i].ib=dr[src].ib;memcpy(dr[i].mat,dr[src].mat,192);tbi[i]=tbi[src];MD_[i]=MD_[src];memcpy(OB0[i],OB0[src],16);memcpy(OB[i],OB0[src],16);ch=1;
  if(GZ[i]>=0){gzu[GZ[i]]=0;GZ[i]=-1;}if(mt[dr[i].m].gl)for(int k=ngz;k<gn2;k++)if(!gzu[k]){gzu[k]=1;GZ[i]=k;break;}}
 moved(i,m);if(GZ[i]>=0)glasslight(i,src);return ch;}
// ---- marker meshes and lines of the editor
typedef struct{ID3D12Resource*r;u32 nv,ni;}OVM;static OVM ovm[8192];
typedef struct{u32 mesh,rgba,style,pad;float m[12];}OVI;static OVI*ovi;static u32 nov,nln;static ID3D12Resource*lnr[3];static u8*lnm[3];static u32 lncap[3];static float*lns;
static ID3D12RootSignature*ors;static ID3D12PipelineState*ops[6],*olp[2]; // solid, solid behind, wire, blend, flat...
static void overlay(void){
 D3D12_ROOT_PARAMETER p[2];memset(p,0,sizeof p);p[0].ParameterType=1;p[0].Constants.RegisterSpace=2;p[0].Constants.Num32BitValues=40;p[1].ParameterType=3;p[1].Descriptor.RegisterSpace=2;D3D12_ROOT_SIGNATURE_DESC rs={2,p,0,0,1};ID3DBlob*b=0,*e=0;CK(D3D12SerializeRootSignature(&rs,D3D_ROOT_SIGNATURE_VERSION_1,&b,&e));CK(ID3D12Device_CreateRootSignature(dev,0,ID3D10Blob_GetBufferPointer(b),ID3D10Blob_GetBufferSize(b),&IID_ID3D12RootSignature,(void**)&ors));
 char ef[MAX_PATH+40];GetModuleFileNameA(0,ef,MAX_PATH);char*s=strrchr(ef,'\\');strcpy(s?s+1:ef,"overlay.hlsl");SIZE_T n;char*src=rd(ef,&n);if(!src)die("overlay.hlsl missing",0,0);pD3DCompile comp=(void*)GetProcAddress(LoadLibraryA("d3dcompiler_47.dll"),"D3DCompile");
 const char*en[4]={"MeshVs","MeshPs","LineVs","LinePs"};ID3DBlob*o[4];for(int i=0;i<4;i++){ID3DBlob*er=0;o[i]=0;HRESULT h=comp(src,n,"overlay.hlsl",0,0,en[i],i&1?"ps_5_1":"vs_5_1",1<<15,0,&o[i],&er);if(FAILED(h)){logf_("%s\n",er?(char*)ID3D10Blob_GetBufferPointer(er):"?");die("overlay",i,h);}}
 D3D12_INPUT_ELEMENT_DESC il[2]={{"POSITION",0,DXGI_FORMAT_R32G32B32_FLOAT,0,0,0,0},{"NORMAL",0,DXGI_FORMAT_R32G32B32_FLOAT,0,12,0,0}};
 for(int i=0;i<8;i++){D3D12_GRAPHICS_PIPELINE_STATE_DESC g;memset(&g,0,sizeof g);int ln=i>=6,wire=i&1&&!ln,kind=i>>1;g.pRootSignature=ors;g.VS.pShaderBytecode=ID3D10Blob_GetBufferPointer(o[ln?2:0]);g.VS.BytecodeLength=ID3D10Blob_GetBufferSize(o[ln?2:0]);g.PS.pShaderBytecode=ID3D10Blob_GetBufferPointer(o[ln?3:1]);g.PS.BytecodeLength=ID3D10Blob_GetBufferSize(o[ln?3:1]);g.SampleMask=~0u;
  g.RasterizerState.FillMode=wire?2:3;g.RasterizerState.CullMode=1;g.RasterizerState.DepthClipEnable=1;g.RasterizerState.DepthBias=kind==1||ln?-200:wire?-40:0;g.RasterizerState.SlopeScaledDepthBias=wire?-1:kind==1?-1:0;
  for(int k=0;k<8;k++){D3D12_RENDER_TARGET_BLEND_DESC*q=&g.BlendState.RenderTarget[k];q->SrcBlend=5;q->DestBlend=6;q->BlendOp=1;q->SrcBlendAlpha=2;q->DestBlendAlpha=1;q->BlendOpAlpha=1;q->LogicOp=4;q->RenderTargetWriteMask=7;q->BlendEnable=1;}
  g.DepthStencilState.DepthEnable=kind!=2&&i!=7;g.DepthStencilState.DepthWriteMask=kind==0&&!ln;g.DepthStencilState.DepthFunc=4;g.DSVFormat=DXGI_FORMAT_D32_FLOAT;g.PrimitiveTopologyType=3;g.NumRenderTargets=1;g.RTVFormats[0]=DXGI_FORMAT_R8G8B8A8_UNORM;g.SampleDesc.Count=1;if(!ln){g.InputLayout.NumElements=2;g.InputLayout.pInputElementDescs=il;}
  CK(ID3D12Device_CreateGraphicsPipelineState(dev,&g,&IID_ID3D12PipelineState,(void**)(ln?&olp[i-6]:&ops[i])));}}
static void drawover(ID3D12GraphicsCommandList*cl,double*Q,u32 fx){
 bar(cl,fin,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_RENDER_TARGET);ID3D12GraphicsCommandList_OMSetRenderTargets(cl,1,&finv,0,&dc);ID3D12GraphicsCommandList_SetGraphicsRootSignature(cl,ors);struct{float vp[16],m[12],col[4],res[4];u32 st[4];}K;for(int i=0;i<16;i++)K.vp[i]=(float)Q[i];K.res[0]=W;K.res[1]=H;K.res[2]=F.EYE[0];K.res[3]=F.EYE[2];
 for(int pass=0;pass<3;pass++)for(u32 i=0;i<nov;i++){OVI*o=&ovi[i];u32 a=o->rgba>>24;int k=(o->style&2)?2:(a<250||o->style&4)?1:0;if(k!=pass||o->mesh>=8192||!ovm[o->mesh].r||!a)continue;OVM*v=&ovm[o->mesh];ID3D12GraphicsCommandList_SetPipelineState(cl,ops[2*k+(o->style&1)]);memcpy(K.m,o->m,48);for(int c=0;c<4;c++)K.col[c]=(o->rgba>>(8*c)&255)/255.f;K.st[0]=o->style;ID3D12GraphicsCommandList_SetGraphicsRoot32BitConstants(cl,0,36,&K,0);ID3D12GraphicsCommandList_SetGraphicsRoot32BitConstants(cl,0,1,&K.st,36);
  D3D12_VERTEX_BUFFER_VIEW vb={va(v->r),24*v->nv,24};D3D12_INDEX_BUFFER_VIEW ib={va(v->r)+24ull*v->nv,4*v->ni,DXGI_FORMAT_R32_UINT};ID3D12GraphicsCommandList_IASetVertexBuffers(cl,0,1,&vb);ID3D12GraphicsCommandList_IASetIndexBuffer(cl,&ib);ID3D12GraphicsCommandList_DrawIndexedInstanced(cl,v->ni,1,0,0,0);}
 if(nln){if(lncap[fx]<nln){if(lnr[fx])ID3D12Resource_Release(lnr[fx]);lncap[fx]=nln+256;lnr[fx]=buf(32ull*lncap[fx],2,(void**)&lnm[fx],0);}memcpy(lnm[fx],lns,32ull*nln);ID3D12GraphicsCommandList_SetGraphicsRoot32BitConstants(cl,0,36,&K,0);ID3D12GraphicsCommandList_SetGraphicsRootShaderResourceView(cl,1,va(lnr[fx]));ID3D12GraphicsCommandList_SetPipelineState(cl,olp[0]);ID3D12GraphicsCommandList_DrawInstanced(cl,6,nln,0,0);}
 bar(cl,fin,D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_UNORDERED_ACCESS);}
#include "lit.h"
// ---- messages: {op, bytes, data}; returns bit 0 something changed, bit 1 the real scene changed
// lamps of the editor (same layout as lamps.bin; shadow number >= 0 = wants a shadow picture)
static void livelamps(u32 n,const float*p){nls=nls0;for(u32 i=0;i<n;i++){float*l=LM+32*(nlamp0+i);memcpy(l,p+32*i,128);l[24]=l[24]>=0&&nls<32?(float)nls++:-1;}nlamp=nlamp0+n;F.NLAMP=nlamp;upd(lmr,128ull*nlamp0,LM+32*nlamp0,128ull*n);if(lsat>nls0)lsat=nls0;}
static u32 live(void){
 u8*p=lv->d,*e=p+lv->len;u32 r=0,ord=0;
 while(p+8<=e){u32 op=((u32*)p)[0],n=((u32*)p)[1];u32*q=(u32*)(p+8);if(p+8+n>e)break;p+=8+((n+3)&~3u);r|=1;
  if(op==1){u32 id=q[0];if(id<256){u32 f=0,k=0;int ok=pack((char*)(q+1),&f,&k);lv->pk[id].first=f;lv->pk[id].count=k;MemoryBarrier();lv->pk[id].state=ok?2:3;}}
  else if(op==2){for(u32 i=0;i<q[0];i++){u32*c=q+1+14*i;if(c[1]!=~0u&&c[1]>>31)c[1]=cl0-1-(c[1]&0xffff);ord|=clone(c[0],c[1],(float*)(c+2));}r|=2;}
  else if(op==3){u32 id=q[0];if(id<8192){OVM*v=&ovm[id];if(v->r){ID3D12Resource_Release(v->r);v->r=0;}v->nv=q[1];v->ni=q[2];u64 sz=24ull*v->nv+4ull*v->ni;u8*m;if(sz&&sz+12<=n){v->r=buf(sz,2,(void**)&m,0);memcpy(m,q+3,sz);}}}
  else if(op==4){u32 id=q[0];if(id<8192&&ovm[id].r){ID3D12Resource_Release(ovm[id].r);ovm[id].r=0;}}
  else if(op==5){nov=q[0];ovi=realloc(ovi,64ull*nov+64);memcpy(ovi,q+1,64ull*nov);}
  else if(op==6){nln=q[0];lns=realloc(lns,32ull*nln+32);memcpy(lns,q+1,32ull*nln);}
  else if(op==7){u32 id=q[0],nv=q[1],ni=q[2];float*b=(float*)(q+3);if(id<nd0&&nv&&ni){float*v4=malloc(16ull*nv);for(u32 i=0;i<nv;i++){memcpy(v4+4*i,b+4+3*i,12);v4[4*i+3]=1;}u64 at=gadd(v4,16ull*nv);free(v4);u32*w=(u32*)dr[id].tab;memset(w,0,48);w[0]=(u32)(at>>4);w[3]=nv;upd(TB,960ull*id,w,48);dr[id].ib=(u32)gadd(b+4+3*nv,2ull*ni);dr[id].ic=ni;memcpy(OB0[id],b,16);if(OB[id][3]>-1e8f)memcpy(OB[id],b,16);ord=1;r|=2;}}
  else if(op==8){u32 pid=q[0],s=q[1],ni=q[2],t=cl0-1-pid;if(pid<NPC&&s<nd0){dr[t].ic=0;OB[t][3]=-1e9f;if(ni&&12+2ull*ni<=n){u32 at=(u32)gadd(q+3,2ull*ni);dr[t]=dr[s];dr[t].ib=at;dr[t].ic=ni;tbi[t]=s;MD_[t]=MD_[s];tsh[t]=tsh[s];memcpy(OB0[t],OB0[s],16);}}}
  else if(op==9)litmesh(q[0],q[1],q[2],q+3,n-12);
  else if(op==10){if(12+4ull*q[1]*q[2]<=n)littex(q[0],q[1],q[2],(u8*)(q+3));}
  else if(op==11){if(4+sizeof(LTI)*(u64)q[0]<=n){litset(q[0],q+1);r|=2;}}
  // posed characters: new points, normals, tangents of template pieces (one upload for all of them)
  else if(op==13){u8*m;ID3D12Resource*u=buf(n+16,2,(void**)&m,0);memcpy(m,q,n);u64 a=4;for(u32 i=0;i<q[0]&&a+24<=n;i++){u32*h=(u32*)((u8*)q+a),id=h[0],nv=h[1];a+=24;if(a+48ull*nv>n)break;
   if(id>=nd0&&id<nd0+ntp&&nv){for(int k=0;k<3;k++){u32*w=(u32*)(dr[id].tab+48*(k?4+k:0));if(!w[1]&&(w[3]&0x7fffff)==nv)ID3D12GraphicsCommandList_CopyBufferRegion(ul,GB,16ull*w[0],u,a+16ull*nv*k,16ull*nv);}
    memcpy(OB0[id],h+2,16);for(u32 j=cl0;j<nd;j++)if(dr[j].ic&&tbi[j]==id){memcpy(OB0[j],h+2,16);moved(j,(float*)(imm+192ull*j));}}
   a+=48ull*nv;}flush();ID3D12Resource_Release(u);r|=2;}
  else if(op==12){if(q[0]<=NLL&&4+128ull*q[0]<=n){livelamps(q[0],(float*)(q+1));r|=4;}}}
 if(r&2)objup();if(ord)orders();chk();return r;}
// -shot test: GVPACK = "folder|x,y,z,yaw;..."
static void livetest(void){char*t=getenv("GVPACK");if(!t)return;t=_strdup(t);u32 sl=0;for(char*a=strtok(t,";");a;a=strtok(0,";")){char*b=strchr(a,'|');if(!b)continue;*b++=0;float x=0,y=0,z=0,w=0;sscanf(b,"%f,%f,%f,%f",&x,&y,&z,&w);u32 f,k;if(!pack(a,&f,&k)){logf_("no model %s\n",a);continue;}float c=cosf(w*.01745329f),s=sinf(w*.01745329f);
  for(u32 i=f;i<f+k;i++){float*b0=dr[i].mat,m[12],X[12]={c,0,s,x,0,1,0,y,-s,0,c,z};for(int r=0;r<3;r++)for(int j=0;j<4;j++)m[4*r+j]=X[4*r]*b0[j]+X[4*r+1]*b0[4+j]+X[4*r+2]*b0[8+j]+(j==3?X[4*r+3]:0);clone(sl++,i,m);}}
 char*mf=getenv("GVMSG");if(mf){SIZE_T n;u8*d=rd(mf,&n);if(d){lv=calloc(1,sizeof*lv+n+64);lv->len=(u32)n;memcpy(lv->d,d,n);live();free((void*)lv);lv=0;free(d);}}
 objup();orders();}
