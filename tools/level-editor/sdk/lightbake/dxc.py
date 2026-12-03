"""HLSL -> signed DXIL with a dxcompiler.dll / dxil.dll pair found on this PC (Unity Hub, LGHUB, browsers ... ship one; must be new enough for ray queries)."""
import ctypes as C,os,glob,struct
_c=None
def _find():
    for d in [os.environ.get('T2R_DXC','')]+[r'C:\Program Files\Unity Hub',r'C:\Program Files\LGHUB']+[os.path.dirname(x) for x in glob.glob(r'C:\Program Files*\*\dxil.dll')]:
        if d and os.path.exists(d+r'\dxcompiler.dll') and os.path.exists(d+r'\dxil.dll'): return d
    for p in (r'C:\Program Files (x86)\Microsoft\Edge\Application',r'C:\Program Files\Google\Chrome\Application'):      # these sign by themselves, no dxil.dll needed
        for x in sorted(glob.glob(p+r'\*\dxcompiler.dll'),key=os.path.getmtime,reverse=True): return os.path.dirname(x)
    raise SystemExit('no dxcompiler.dll + dxil.dll on this PC (set T2R_DXC)')
def guid(s):
    a=s.split('-'); return (C.c_ubyte*16).from_buffer_copy(struct.pack('<IHH',int(a[0],16),int(a[1],16),int(a[2],16))+bytes.fromhex(a[3]+a[4]))
def _m(p,i,res,*at): return C.WINFUNCTYPE(res,C.c_void_p,*at)(C.cast(C.cast(p,C.POINTER(C.c_void_p))[0],C.POINTER(C.c_void_p))[i])
def _init():
    global _c
    if _c: return _c
    d=_find(); os.path.exists(d+r'\dxil.dll') and C.WinDLL(d+r'\dxil.dll'); m=C.WinDLL(d+r'\dxcompiler.dll'); f=m.DxcCreateInstance; f.restype=C.c_long; f.argtypes=[C.c_void_p]*3
    l,c=C.c_void_p(),C.c_void_p()
    assert f(guid('6245d6af-66e0-48fd-80b4-4d271796748c'),guid('e5204dc7-d18c-4c3c-bdfb-851673980fe7'),C.byref(l))==0
    assert f(guid('73e22d93-e6ce-47f3-b5bf-f0664f39c1b0'),guid('8c210bf3-011f-4422-8d70-6f9acb8db617'),C.byref(c))==0
    _c=(l,c); return _c
def _bytes(b):
    return C.string_at(_m(b,3,C.c_void_p)(b),_m(b,4,C.c_size_t)(b))
def compile(src,entry,target,args=()):
    l,c=_init(); s=src.encode(); b=C.c_void_p()
    assert _m(l,6,C.c_long,C.c_char_p,C.c_uint32,C.c_uint32,C.c_void_p)(l,s,len(s),65001,C.byref(b))==0
    a=(C.c_wchar_p*max(1,len(args)))(*args); r=C.c_void_p()
    h=_m(c,3,C.c_long,C.c_void_p,C.c_wchar_p,C.c_wchar_p,C.c_wchar_p,C.c_void_p,C.c_uint32,C.c_void_p,C.c_uint32,C.c_void_p,C.c_void_p)(c,b,'x.hlsl',entry,target,a,len(args),None,0,None,C.byref(r))
    if h: raise RuntimeError('compile %08x'%(h&0xffffffff))
    st=C.c_long(); _m(r,3,C.c_long,C.c_void_p)(r,C.byref(st))
    if st.value:
        e=C.c_void_p(); _m(r,5,C.c_long,C.c_void_p)(r,C.byref(e)); raise RuntimeError(_bytes(e).decode(errors='replace'))
    o=C.c_void_p(); _m(r,4,C.c_long,C.c_void_p)(r,C.byref(o)); return _bytes(o)
if __name__=='__main__':
    x=compile('RWByteAddressBuffer o:register(u0);RaytracingAccelerationStructure T:register(t0);[numthreads(8,1,1)]void main(uint3 i:SV_DispatchThreadID){RayQuery<RAY_FLAG_NONE> q;RayDesc r={float3(0,0,0),0,float3(0,1,0),1};q.TraceRayInline(T,0,255,r);q.Proceed();o.Store(i.x*4,q.CommittedStatus());}','main','cs_6_5'); print(len(x),x[4:20].hex())
