#define COBJMACROS
#include <windows.h>
#include <stdio.h>
typedef struct B B; typedef struct {HRESULT(*QI)(B*,REFIID,void**);ULONG(*AR)(B*);ULONG(*R)(B*);void*(*P)(B*);SIZE_T(*S)(B*);}BV; struct B{BV*v;};
typedef struct U U; typedef struct {HRESULT(*QI)(U*,REFIID,void**);ULONG(*AR)(U*);ULONG(*R)(U*);HRESULT(*SetI)(U*,void*);HRESULT(*CreateBlobFromBlob)(U*,void*,UINT,UINT,void**);HRESULT(*CreateBlobFromFile)(U*,LPCWSTR,UINT*,void**);}UV; struct U{UV*v;};
typedef struct C C; typedef struct {HRESULT(*QI)(C*,REFIID,void**);ULONG(*AR)(C*);ULONG(*R)(C*);void*Compile;void*Pre;HRESULT(*Dis)(C*,void*,B**);}CV; struct C{CV*v;};
static const GUID CLSID_C={0x73e22d93,0xe6ce,0x47f3,{0xb5,0xbf,0xf0,0x66,0x4f,0x39,0xc1,0xb0}},IID_C={0x8c210bf3,0x011f,0x4422,{0x8d,0x70,0x6f,0x9a,0xcb,0x8d,0xb6,0x17}},CLSID_L={0x6245d6af,0x66e0,0x48fd,{0x80,0xb4,0x4d,0x27,0x17,0x96,0x74,0x8c}},IID_L={0xe5204dc7,0xd18c,0x4c3c,{0xbd,0xfb,0x85,0x16,0x73,0x98,0x0f,0xe7}};
int wmain(int n,wchar_t**a){HMODULE m=LoadLibraryW(a[1]);if(!m){printf("no dll %lu\n",GetLastError());return 1;}HRESULT(*cr)(REFCLSID,REFIID,void**)=(void*)GetProcAddress(m,"DxcCreateInstance");U*l=0;C*c=0;cr(&CLSID_L,&IID_L,(void**)&l);HRESULT h=cr(&CLSID_C,&IID_C,(void**)&c);if(!l||!c){printf("create %08lx\n",h);return 1;}
 for(int i=2;i+1<n;i+=2){void*b=0;l->v->CreateBlobFromFile(l,a[i],0,&b);B*o=0;h=c->v->Dis(c,b,&o);if(FAILED(h)){printf("dis %08lx\n",h);return 1;}FILE*f=_wfopen(a[i+1],L"wb");fwrite(o->v->P(o),1,o->v->S(o),f);fclose(f);}
 return 0;}
