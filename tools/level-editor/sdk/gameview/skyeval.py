"""runs the game's own sky colour program (DXIL text, straight code) over a whole sky picture: every layer of any sky, clouds standing still"""
import re,os,struct,subprocess,numpy as np
import gvpaths as GP
from concurrent.futures import ThreadPoolExecutor
def program(pk,pa,n):
    """disassembly of the colour pass, or None"""
    for k in range(n):
        a=pa+0xb8*k
        try: b=pk.shader_blob(pk.Q(a+0x58),pk.U(a+0x54))
        except Exception: continue
        if not b: continue
        f=GP.CACHE+'wb/skytex/pass-%d'%os.getpid(); os.makedirs(os.path.dirname(f),exist_ok=True); open(f+'.ps','wb').write(b)
        subprocess.run([GP.HERE+'dis.exe',GP.GAME+'dxcompiler.dll',f+'.ps',f+'.ll'],capture_output=True)
        try: t=open(f+'.ll',encoding='latin1').read()
        except OSError: return None
        os.remove(f+'.ps'); os.remove(f+'.ll')
        if re.search(r'define void @MainPsStandard',t): return t
    return None
F32=np.float32
def num(s):
    if s in('undef','true','false'): return {'undef':F32(0),'true':np.bool_(True),'false':np.bool_(False)}[s]
    if s.startswith('0x'): return F32(struct.unpack('>d',bytes.fromhex(s[2:].rjust(16,'0')))[0])
    return F32(float(s))
def sat(x): return np.clip(np.nan_to_num(x,nan=0.,posinf=1.,neginf=0.),0,1)
UN={6:np.abs,7:sat,12:np.cos,13:np.sin,14:np.tan,15:np.arccos,16:lambda x:np.arcsin(np.clip(x,-1,1)),17:np.arctan,21:np.exp2,22:lambda x:x-np.floor(x),23:np.log2,24:np.sqrt,25:lambda x:1/np.sqrt(x),83:lambda x:x*0,84:lambda x:x*0}
BI={35:np.fmax,36:np.fmin}
def bil(im,u,v):
    """picture (h,w,c) float32, wrapped across, clamped up and down unless square"""
    h,w=im.shape[:2]; x=np.asarray(u,F32)*w-F32(.5); y=np.asarray(v,F32)*h-F32(.5); x,y=np.broadcast_arrays(np.nan_to_num(x),np.nan_to_num(y)); x0=np.floor(x); y0=np.floor(y); fx=(x-x0)[...,None]; fy=(y-y0)[...,None]; x0=x0.astype(np.int64); y0=y0.astype(np.int64)
    cy=(lambda q:q%h) if w==h else (lambda q:np.clip(q,0,h-1)); a,b,c,d=(im[cy(y0+j),(x0+i)%w] for j in (0,1) for i in (0,1))
    return (a*(1-fx)+b*fx)*(1-fy)+(c*(1-fx)+d*fx)*fy
def compile_(t):
    """list of steps"""
    cb={}; tx={}
    for n,nm,sp,reg in re.findall(r'!\{i32 (\d+), %"?([\w.]+)"?\* undef, !"", i32 (\d+), i32 (\d+), i32 1, i32 \d+, null\}',t):
        if 'Sampler' not in nm: cb[int(n)]=nm.split('.')[-1]
    for n,sp,reg in re.findall(r'!\{i32 (\d+), %"class\.Texture2D[^"]*"\* undef, !"", i32 (\d+), i32 (\d+),',t): tx[int(n)]=(int(sp),int(reg))
    out=[]; body=t[t.index('define void @MainPsStandard'):]; body=body[:body.index('\n}')]
    for l in body.split('\n')[1:]:
        l=re.sub(r'(, !dx\.precise.*|\s*;.*)$','',l).strip()
        if l: out.append(l)
    return out,cb,tx
def run(steps,cb,tx,CB,TX,IN,seen=None):
    V={}; H={}; O={}
    def g(s): return V[s] if s in V else num(s)
    for l in steps:
        m=re.match(r'(%\d+) = (.*)',l); r,e=(m.group(1),m.group(2)) if m else (None,l)
        c=re.match(r'call [^@]*@dx\.op\.([\w.]+)\((.*)\)$',e) or re.match(r'call [^@]*@dx\.op\.([\w.]+)\((.*?)\)',e)
        if c:
            op=c.group(1).split('.')[0]; a=[x.strip().split(' ')[-1] for x in c.group(2).split(',')]
            if op=='createHandle': H[r]=(int(a[1]),int(a[2]))
            elif op=='loadInput': V[r]=IN.get((int(a[1]),int(a[3])),F32(0))
            elif op=='cbufferLoadLegacy':
                nm=cb[H[a[1]][1]]; row=int(a[2]); V[r]=CB(nm,row)
                if seen is not None: seen.add((nm,row))
            elif op in('sample','sampleBias','sampleLevel'): V[r]=TX(tx[H[a[1]][1]],g(a[3]),g(a[4]))
            elif op=='unary': V[r]=UN[int(a[0])](g(a[1]))
            elif op=='binary': V[r]=BI[int(a[0])](g(a[1]),g(a[2]))
            elif op=='tertiary': V[r]=g(a[1])*g(a[2])+g(a[3])
            elif op in('dot2','dot3','dot4'): n=int(op[3]); V[r]=sum(g(a[1+i])*g(a[1+n+i]) for i in range(n))
            elif op=='storeOutput': O[(int(a[1]),int(a[3]))]=g(a[4])
            else: raise ValueError(op)
            continue
        if e.startswith('ret') : break
        m=re.match(r'extractvalue %[^ ]+ (%\d+), (\d)',e)
        if m: V[r]=V[m.group(1)][int(m.group(2))]; continue
        m=re.match(r'(fadd|fsub|fmul|fdiv)(?: fast)? float (\S+), (\S+)',e)
        if m: x,y=g(m.group(2)),g(m.group(3)); V[r]={'fadd':np.add,'fsub':np.subtract,'fmul':np.multiply,'fdiv':np.divide}[m.group(1)](x,y); continue
        m=re.match(r'fcmp(?: fast)? (\w+) float (\S+), (\S+)',e)
        if m: x,y=g(m.group(2)),g(m.group(3)); V[r]={'lt':np.less,'gt':np.greater,'ge':np.greater_equal,'le':np.less_equal,'eq':np.equal,'ne':np.not_equal}[m.group(1)[1:]](x,y); continue
        m=re.match(r'(and|or|xor) i1 (\S+), (\S+)',e)
        if m: V[r]={'and':np.logical_and,'or':np.logical_or,'xor':np.logical_xor}[m.group(1)](g(m.group(2)),g(m.group(3))); continue
        m=re.match(r'select i1 (\S+), float (\S+), float (\S+)',e)
        if m: V[r]=np.where(g(m.group(1)),g(m.group(2)),g(m.group(3))).astype(F32); continue
        raise ValueError(l)
    return O
def picture(t,material,tex,S,size,seen=None):
    """t = program text, material = the sky's constants (rows of 4), tex(register) -> picture or None, S = settings -> (h,w,3) before the map's own tint, saturation and gamma"""
    steps,cb,tx=compile_(t); W,Hh=size; rot=S['sky:rotation']/360; hgt=S['sky:height']; a=hgt/6000; az,el=np.radians(S['sky:sun-longitude']),np.radians(S['sky:sun-altitude'])
    L=np.array([S['lighting:sun-light:dir-'+q] for q in 'xyz']); L=L/max(np.linalg.norm(L),1e-6); M=material.astype(F32)
    GL={151:(1,1,1,0),152:(1,rot,hgt,az),153:(el,0,0,0)}
    def CB(nm,row):
        if 'global' in nm: q=GL.get(row,(0,0,0,0))
        elif 'material' in nm: q=M[row] if row<len(M) else (0,0,0,0)
        else: q=(L[0],L[1],L[2],0) if row==1 else (0,0,0,0)
        return tuple(F32(x) for x in q)
    pics={}
    def TX(k,u,v):
        if k not in pics: pics[k]=tex(k[1]) if k[0]==5 else None
        im=pics[k]
        if im is None: return (F32(.5),)*4
        q=bil(im,u,v); return tuple(q[...,i] if i<q.shape[-1] else F32(1) for i in range(4))
    sun=(np.cos(az)*np.cos(el),np.sin(el),np.sin(az)*np.cos(el)); IN0={(2,i):F32(sun[i]) for i in range(3)}
    def part(y):
        ph=2*np.pi*((np.arange(W)+.5)/W-rot); e=((np.arange(*y)+.5)/Hh)*np.pi/2; P,E_=np.meshgrid(ph,e); q=np.stack([np.cos(E_)*np.cos(P),np.sin(E_)+a,np.cos(E_)*np.sin(P)]); q/=np.linalg.norm(q,axis=0)
        q=q*6000; q[1]+=hgt; IN=dict(IN0); IN.update({(1,i):q[i].astype(F32) for i in range(3)})
        with np.errstate(all='ignore'): O=run(steps,cb,tx,CB,TX,IN,seen)
        return np.stack([np.broadcast_to(np.maximum(np.nan_to_num(O[(0,i)]),0),P.shape) for i in range(3)],-1).astype(F32)
    part((0,1)); st=max(4,65536//W); ys=[(y,min(y+st,Hh)) for y in range(0,Hh,st)]
    with ThreadPoolExecutor(4) as ex: return np.concatenate(list(ex.map(part,ys)),0)
