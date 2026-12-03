"""Python side of lbgpu.dll: buffers as numpy arrays, HLSL compute shaders with RayQuery (t0 = the scene, u0.. = buffers, b0 = 32 numbers)."""
import ctypes as C,os,numpy as np,struct,dxc
H=os.path.dirname(os.path.abspath(__file__)); L=C.CDLL(H+'/lbgpu.dll')
L.lb_err.restype=C.c_char_p; L.lb_free_mem.restype=C.c_uint64
for n,a in (('lb_buf',[C.c_uint64]),('lb_write',[C.c_int,C.c_uint64,C.c_void_p,C.c_uint64]),('lb_read',[C.c_int,C.c_uint64,C.c_void_p,C.c_uint64]),('lb_shader',[C.c_char_p,C.c_uint64]),('lb_accel',[C.c_int,C.c_void_p,C.c_uint32]),('lb_run',[C.c_int,C.c_void_p,C.c_uint32,C.c_void_p,C.c_uint32]+[C.c_uint32]*3),('lb_drop',[C.c_int])): getattr(L,n).argtypes=a
def ck(r,w=''):
    if r<0: raise RuntimeError('%s: %s'%(w,L.lb_err().decode()))
    return r
ck(L.lb_init(),'init')
class Buf:
    def __init__(s,a,dtype=None):
        if isinstance(a,(int,np.integer)): s.n=int(a); s.h=ck(L.lb_buf(s.n),'buffer %d MB'%(s.n>>20))
        else:
            a=np.ascontiguousarray(a); s.n=a.nbytes; s.h=ck(L.lb_buf(s.n),'buffer %d MB'%(s.n>>20)); s.write(a)
    def write(s,a,off=0): a=np.ascontiguousarray(a); ck(L.lb_write(s.h,off,a.ctypes.data,a.nbytes),'write')
    def read(s,dtype='<f4',off=0,n=None):
        n=s.n-off if n is None else n; o=np.empty(n,np.uint8); ck(L.lb_read(s.h,off,o.ctypes.data,n),'read'); return o.view(dtype)
    def drop(s):
        if s.h: L.lb_drop(s.h); s.h=0
    __del__=drop
def shader(src,entry='main',defs=(),target='cs_6_5'):
    b=dxc.compile(src,entry,target,tuple('-D%s'%x for x in defs)+('-O3','-HV','2018')); return ck(L.lb_shader(b,len(b)),'pipeline')
def accel(buf,ranges):
    a=np.array(ranges,'<u4').ravel(); return ck(L.lb_accel(buf.h,a.ctypes.data,len(a)//3),'scene')
def run(p,bufs,consts,x,y=1,z=1):
    u=(C.c_int*len(bufs))(*[b.h if b else 0 for b in bufs]); c=b''.join(struct.pack('<f',v) if isinstance(v,(float,np.floating)) else struct.pack('<I',int(v)&0xffffffff) for v in consts); ck(L.lb_run(p,u,len(bufs),c,len(c)//4,x,y,z),'run')
def free_mem(): return L.lb_free_mem()
