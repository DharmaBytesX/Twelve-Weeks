"""gas station levels -> map/ (same files as export.py makes for one prefab).  python export_map.py [radius m] [levels]"""
import sys,os,re,itertools,struct,glob,collections,json,pickle; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import gvpaths as GP
from prefab_level import le, ndpak
import layer_blend as LB, numpy as np
G=os.environ.get('GEO',GP.REPO+'maps-edit/gas-station/geometry/')
OUT=os.environ.get('MAPDIR',GP.CACHE+'map').rstrip('/')+'/'; SC=os.environ.get('SC','wb')+'/'; MODEL=sys.argv[2] if len(sys.argv)>3 and sys.argv[1]=='models' else None; MOUT=sys.argv[3].rstrip('/')+'/' if MODEL else None; MVER='m4'; R=9999 if MODEL else float(sys.argv[1]) if len(sys.argv)>1 else 60
LV=[] if MODEL else (sorted(os.path.basename(x)[:-4] for x in glob.glob(G+'*.pak')) if sys.argv[2]=='all' else sys.argv[2].split(',')) if len(sys.argv)>2 else ['t2r-wat-capitol-hill-int-gas-station','t2r-wat-capitol-hill-main-gas-station']
v_=np.fromfile(SC+'v.bin' if os.path.exists(SC+'v.bin') else GP.HERE+'v.bin','<f4').reshape(-1,4); VP=v_[101:105].astype(float); EYE=v_[12,:3].astype(float)
def visible(lo,hi):
    if os.environ.get("NOCULL"): return True
    c=np.array([[x,y,z,1] for x in (lo[0],hi[0]) for y in (lo[1],hi[1]) for z in (lo[2],hi[2])]); c[:,:3]-=EYE; q=c@VP.T
    if np.linalg.norm(np.maximum(0,np.maximum(lo-EYE,EYE-hi)))>R: return False
    for s in (q[:,3]+q[:,0],q[:,3]-q[:,0],q[:,3]+q[:,1],q[:,3]-q[:,1],q[:,3]):
        if (s<0).all(): return False
    return True
src=open(LB.__file__).read().replace('if "physical-blend" not in fx:','if False:').replace('out.append((name, slots, vs, ps))','out.append((name, slots, vs, ps, m, pa, pk.U(e + 8)))')
ns={}; exec(compile(src.split('def disasm')[0],'lb','exec'),ns)
def part(b,name):
    n=struct.unpack_from('<I',b,28)[0]
    for o in struct.unpack_from('<%dI'%n,b,32):
        if b[o:o+4]==name: return b[o+8:o+8+struct.unpack_from('<I',b,o+4)[0]]
def res(b):
    q=part(b,b'PSV0'); sz=struct.unpack_from('<I',q,0)[0]; o=4+sz; n=struct.unpack_from('<I',q,o)[0]; o+=4
    bs=struct.unpack_from('<I',q,o)[0]; o+=4
    return [struct.unpack_from('<4I',q,o+bs*i) for i in range(n)]
def res6(b):
    q=part(b,b'PSV0'); sz=struct.unpack_from('<I',q,0)[0]; o=4+sz; n=struct.unpack_from('<I',q,o)[0]; o+=4; bs=struct.unpack_from('<I',q,o)[0]; o+=4
    return [struct.unpack_from('<5I',q,o+bs*i) if bs>=20 else struct.unpack_from('<4I',q,o+bs*i)+(2,) for i in range(n)]
def sig(b,nm):
    q=part(b,nm); n,off=struct.unpack_from('<2I',q,0); out=[]
    for i in range(n):
        st,no,si,sv,ct,rg,mk,mp=struct.unpack_from('<6IBxxxI',q,8+32*i)
        out.append((q[no:q.index(b'\0',no)].decode(),si,sv,ct,rg,mk))
    return out
T={1:'s',2:'b',3:'t',4:'t',5:'t',6:'u',7:'u',8:'u',9:'u'}
bufs=bytearray(); bufpos={}; draws=[]; modes=[]; mats={}; hashes={}; skipped=collections.Counter(); pakof={}; kinds=collections.Counter()
import hashlib,subprocess
PID_='-%d'%os.getpid()      # two map readings at once share this cache
os.makedirs('wb/vs42',exist_ok=True)
def packed_ok(vs):
    """does this vertex shader unpack the packed frame (scale.z == 42) itself?  (grass and other wind plants do not)"""
    f='wb/vs42/'+hashlib.md5(vs).hexdigest()
    if not os.path.exists(f):
        open(f+PID_+'.vs','wb').write(vs); subprocess.run([GP.HERE+'dis.exe',GP.GAME+'dxcompiler.dll',f+PID_+'.vs',f+PID_+'.ll'],capture_output=True)
        t=open(f+PID_+'.ll',encoding='latin1').read(); open(f,'w').write('1' if re.search(r'icmp eq i32 %\d+, 42$',t,re.M) else '0'); os.remove(f+PID_+'.vs'); os.remove(f+PID_+'.ll')
    return open(f).read()=='1'
def unpack_frame(key,b,vc):
    """packed frame -> normal + tangent as plain float4 arrays, the way the vertex shaders do it"""
    if key not in bufpos:
        w=np.frombuffer(b,'<u4',vc); p=np.stack([(w>>(10*i))&1023 for i in range(3)],1)/1023.*2-1; f=1/((p*p).sum(1)+1); x,y,z=(p*2*f[:,None]).T; q=2*f-1; sg=np.where(w&0x40000000,-1.,1.)
        nrm=np.stack([2*x*z-2*y*q,2*y*z+2*x*q,1-2*x*x-2*y*y,0*x],1); tan=np.stack([(1-2*y*y-2*z*z)*sg,(2*x*y-2*z*q)*sg,(2*x*z+2*y*q)*sg,np.where(w>>31,-1.,1.)],1)
        r=[]
        for a_ in (nrm,tan): r.append(struct.pack('<4I8f',put(a_.astype('<f4').tobytes())>>4,0,0,vc,*[0]*8))
        bufpos[key]=r
    return bufpos[key]
os.makedirs('wb/inst42',exist_ok=True)
def inst_struct(b):
    """(register, parts) of the buffer with the per-object settings (tint colours, picture shifts) that a shader reads, or None"""
    f='wb/inst42/'+hashlib.md5(b).hexdigest()
    if not os.path.exists(f):
        open(f+PID_+'.s','wb').write(b); subprocess.run([GP.HERE+'dis.exe',GP.GAME+'dxcompiler.dll',f+PID_+'.s',f+PID_+'.ll'],capture_output=True); t=open(f+PID_+'.ll',encoding='latin1').read(); os.remove(f+PID_+'.s'); os.remove(f+PID_+'.ll')
        a=re.search(r'%struct\.instance_optionalInstanceParameters_instanced = type \{ (.*?) \}',t); r=re.search(r'instance_optionalInstanceParameters_instanced>"\* undef, !"", i32 3, i32 (\d+)',t)
        open(f,'w').write(r.group(1)+' '+''.join({'float':'1','<2 x float>':'2','<3 x float>':'3','<4 x float>':'4'}.get(x,'i') for x in re.split(r', (?=[<i f]|half|double)',a.group(1))) if a and r else '')
    t=open(f).read().split(); return (int(t[0]),t[1]) if len(t)==2 else None
def inst_data(code,vs,ov):
    """one object's settings packed the way the shader reads them; numbers 0-3 = picture shifts, 8-11 = tint colours (none = white), 7 = single value, 21 = wind strength (none = 1), 23 = plane"""
    o=b''; n=collections.Counter()
    for c in code:
        k=n[c]; n[c]+=1
        if c=='i': o+=bytes(4)
        else:
            q=ov.get({'1':21 if vs else 7,'2':k,'3':8+k,'4':23}[c],(1.,)*4 if c=='3' or (c=='1' and vs) else (0.,)*4); o+=struct.pack('<%df'%int(c),*q[:int(c)])
    return (o+bytes(64))[:64]
CBKIND={'g_instance_lightenv':2,'g_instance_lightprobe':3,'g_lightenv_general':4,'g_subinstance_general':5,'g_instance_closestProbeConstants':6,'g_instance_general':7}
os.makedirs('wb/cbn',exist_ok=True)
def cbnames(b):
    """slot -> kind of the per-object constant buffers a shader reads (their order differs between level pieces and spawned objects)"""
    f='wb/cbn/'+hashlib.md5(b).hexdigest()
    if not os.path.exists(f):
        open(f+PID_+'.s','wb').write(b); subprocess.run([GP.HERE+'dis.exe',GP.GAME+'dxcompiler.dll',f+PID_+'.s',f+PID_+'.ll'],capture_output=True); t=open(f+PID_+'.ll',encoding='latin1').read(); os.remove(f+PID_+'.s'); os.remove(f+PID_+'.ll')
        open(f,'w').write(' '.join('%s:%d'%(l_,CBKIND[n]) for n,l_ in re.findall(r'%"?(?:hostlayout\.)?(\w+)"?\* undef, !"", i32 3, i32 (\d+), i32 1',t) if n in CBKIND))
    return dict(x.split(':') for x in open(f).read().split())
def oldlayout(b):
    """some levels (the No Return houses) carry shaders whose shared frame numbers are two rows shorter"""
    f='wb/cbn/'+hashlib.md5(b).hexdigest()+'.o'
    if not os.path.exists(f):
        open(f+PID_+'.s','wb').write(b); subprocess.run([GP.HERE+'dis.exe',GP.GAME+'dxcompiler.dll',f+PID_+'.s',f+PID_+'.ll'],capture_output=True); t=open(f+PID_+'.ll',encoding='latin1').read(); os.remove(f+PID_+'.s'); os.remove(f+PID_+'.ll')
        open(f,'w').write('1' if re.search(r'undef, !"", i32 2, i32 0, i32 1, i32 2900,',t) else '0')
    return open(f).read()=='1'
icode={}; insts=[]; SKN={}; SKQ={}
SEMSLOT={0:0,1:1,0x0C:2,5:3,0x0B:4,2:5,4:7,6:8}
def put(b):
    while len(bufs)&15: bufs.append(0)
    o=len(bufs); bufs.extend(b); bufs.extend(b'\0'*16); return o
def quant(at,bits,vc,scale,off):
    return struct.pack('<4I4f4f',at>>2,sum(bits)<<24,bits[0]|bits[1]<<8|bits[2]<<16,0x80000000|((at&3)*8<<23)|vc,*scale,*off)
def raw2q(key,b,vc,typ,bits):
    """plain (not bit-packed) stream -> our own bit-packed copy"""
    if key in bufpos: return bufpos[key]
    if bits in ((16,16,0,0),(16,16,16,16)):
        n=2 if bits[2]==0 else 4; a=np.frombuffer(b,'<f2',vc*n).reshape(vc,n).astype(float)
    elif bits==(11,11,10,0):
        w=np.frombuffer(b,'<u4',vc)
        def f(x,mb):
            e=(x>>mb).astype(int); m=(x&((1<<mb)-1)).astype(float)/(1<<mb); return np.where(e==0,m*2.0**-14,(1+m)*2.0**(e-15.0))
        a=np.stack([f(w&2047,6),f((w>>11)&2047,6),f(w>>22,5)],-1)
    elif bits==(8,8,8,8) and (typ&63) in (4,6):
        at=put(b[:vc*4]); r=struct.pack('<4I4f4f',at>>2,32<<24,8|8<<8|8<<16,0x80000000|vc,1/255,1/255,1/255,0,0,0,0,0); bufpos[key]=r; return r
    elif bits==(8,8,0,0) and (typ&63)==19:   # baked open direction and width, plain bytes
        at=put(b[:vc*2]); r=struct.pack('<4I4f4f',at>>2,16<<24,8|8<<8,0x80000000|vc,1/255,1/255,0,0,0,0,0,0); bufpos[key]=r; return r
    elif bits==(8,8,8,8) and typ==2: a=np.frombuffer(b,np.int8,vc*4).reshape(vc,4).astype(float)/127   # normal in signed bytes
    elif bits[0]==32 and len(b)>=4*vc*sum(x==32 for x in bits):
        n=sum(x==32 for x in bits); a=np.frombuffer(b,'<f4',vc*n).reshape(vc,n).astype(float)
    else: return None
    if a.shape[1]==2:
        a=np.nan_to_num(a); lo=a.min(0); sc=(a.max(0)-lo)/65535; q=np.round((a-lo)/np.where(sc>0,sc,1)).astype(np.uint32)
        at=put((q[:,0]|q[:,1]<<16).astype('<u4').tobytes()); r=struct.pack('<4I4f4f',at>>2,32<<24,16|16<<8,0x80000000|vc,*sc,0,0,*lo,0,0); bufpos[key]=r; return r
    a=np.nan_to_num(a)[:,:3]; a=np.concatenate([a,np.zeros((vc,3-a.shape[1]))],1); lo=a.min(0); sc=(a.max(0)-lo)/1023; q=np.round((a-lo)/np.where(sc>0,sc,1)).astype(np.uint32)
    at=put((q[:,0]|q[:,1]<<10|q[:,2]<<20).astype('<u4').tobytes()); r=struct.pack('<4I4f4f',at>>2,32<<24,10|10<<8|10<<16,0x80000000|vc,*sc,0,*lo,0); bufpos[key]=r; return r
def skinned(d,p,s,mats):
    """a placed object made of loose pieces: every vertex names its piece(s), the object carries one 3x4 matrix per piece.
    submesh 'skin' record: +0x10 per vertex {count, byte offset}, +0x18 u32 = weight (22 bits) | piece << 22. -> (positions, packed frames) or None"""
    sk=s['skin']; pos=[t for t in s['streams'] if t['type']&63==0]
    if not pos or (sk+0x10) not in p.fix or (sk+0x18) not in p.fix: return None
    st=pos[0]; n=st['vcount']; b=st['bits']; ta,wa=p.ptr(sk+0x10),p.ptr(sk+0x18)
    if struct.unpack_from('<I',d,sk+4)[0]!=n or ta+8*n>len(d): return None
    V=np.zeros((n,3))
    if st['type']&64:
        tot=sum(b); bt=np.unpackbits(np.frombuffer(d,np.uint8,(tot*n+7)//8,st['buf']),bitorder='little'); o=0
        for k in range(3):
            if b[k]: V[:,k]=(bt[np.arange(n)[:,None]*tot+o+np.arange(b[k])]*(1<<np.arange(b[k],dtype=np.int64))).sum(1)*st['scale'][k]
            V[:,k]+=st['off'][k]; o+=b[k]
    elif list(b[:3])==[32,32,32]: V=np.frombuffer(d,'<f4',n*sum(x==32 for x in b),st['buf']).reshape(n,-1)[:,:3].astype(float)
    else: return None
    tab=np.frombuffer(d,'<u4',2*n,ta).reshape(-1,2); A=np.zeros((n,3,4)); T=np.zeros(n)
    for r in range(int(tab[:,0].max())):
        on=tab[:,0]>r; at=tab[on,1].astype(np.int64)+4*r
        if len(at) and (wa+int(at.max())+4>len(d) or (at&3).any()): return None
        w=np.frombuffer(d,'<u4',int(at.max())//4+1,wa)[at//4]; j=(w>>22).astype(int)
        if mats+48*(int(j.max())+1)>len(d): return None
        f=(w&0x3fffff)/0x3fffff; A[on]+=np.frombuffer(d,'<f4',12*(int(j.max())+1),mats).reshape(-1,3,4)[j]*f[:,None,None]; T[on]+=f
    A/=np.maximum(T,1e-6)[:,None,None]; A[T==0]=np.eye(4)[:3]
    W=np.einsum('nij,nj->ni',A,np.c_[V,np.ones(n)])
    if not np.isfinite(W).all(): return None
    fr=None; q=[t for t in s['streams'] if t['type']==130]
    if q:
        w=np.frombuffer(d,'<u4',n,q[0]['buf']); e=np.stack([(w>>(10*i))&1023 for i in range(3)],1)/1023.*2-1; f=1/((e*e).sum(1)+1); c=np.c_[e*2*f[:,None],1-2*f]
        u_,_,v_=np.linalg.svd(A[:,:,:3]); R=u_@v_; R[np.linalg.det(R)<0]*=-1
        K=np.zeros((n,4,4)); m=R                                   # rotation -> quaternion, largest eigenvector
        K[:,0,0]=m[:,0,0]-m[:,1,1]-m[:,2,2]; K[:,1,1]=m[:,1,1]-m[:,0,0]-m[:,2,2]; K[:,2,2]=m[:,2,2]-m[:,0,0]-m[:,1,1]; K[:,3,3]=m[:,0,0]+m[:,1,1]+m[:,2,2]
        K[:,0,1]=K[:,1,0]=m[:,0,1]+m[:,1,0]; K[:,0,2]=K[:,2,0]=m[:,0,2]+m[:,2,0]; K[:,1,2]=K[:,2,1]=m[:,1,2]+m[:,2,1]
        K[:,0,3]=K[:,3,0]=m[:,2,1]-m[:,1,2]; K[:,1,3]=K[:,3,1]=m[:,0,2]-m[:,2,0]; K[:,2,3]=K[:,3,2]=m[:,1,0]-m[:,0,1]
        r_=np.linalg.eigh(K)[1][:,:,3]; v1,w1,v2,w2=r_[:,:3],r_[:,3:],c[:,:3],c[:,3:]
        o_=np.c_[w1*v2+w2*v1+np.cross(v1,v2),w1*w2-(v1*v2).sum(1)[:,None]]; o_[:,3]*=-1; o_*=np.where(o_[:,3:]<0,-1.,1.)
        e2=np.clip(np.round((o_[:,:3]/(1+o_[:,3:])+1)*511.5),0,1023).astype(np.uint32); fr=((w&0xC0000000)|e2[:,0]|e2[:,1]<<10|e2[:,2]<<20).astype('<u4').tobytes()
    return W,fr
def q16(W):
    """positions as 16 bits per axis"""
    lo=W.min(0); sc=(W.max(0)-lo)/65535; q=np.round((W-lo)/np.where(sc>0,sc,1)).astype('<u2'); return struct.pack('<4I4f4f',put(q.tobytes())>>2,48<<24,16|16<<8|16<<16,0x80000000|len(W),*sc,0,*lo,1)
for f_ in [] if MODEL else glob.glob(OUT+'*.d*'):
    if f_.endswith(('.dvs','.dps','.dtxt')): os.remove(f_)
ncut=0; nmat=0; arrs=[]; shs=[]; PLC=[]; shix=[]; shps=[]; objs=[]; LP=[]
def fnv(x):
    h=0xcbf29ce484222325
    for c in x.encode(): h=((h^c)*0x100000001b3)&0xFFFFFFFFFFFFFFFF
    return h
IDX={}; ARC={}
for ln in open(GP.EDITOR+'resources/material-paks.tsv',encoding='utf8'):
    c_=ln.rstrip(chr(10)).split(chr(9)); IDX[int(c_[0],16)]=c_[1].split(',')
    if len(c_)>4:
        for x_,a_,q_ in zip(c_[1].split(','),c_[3].split(','),c_[4].split(',')): ARC[x_]=(a_,q_)
_ar={}
def local(x):
    '''a level pak by name: from the repo, else read once out of the game archives into the cache folder'''
    if os.path.exists(SRC+x): return SRC+x
    f=GP.CACHE+'paks/'+x
    if not os.path.exists(f) and x in ARC and ARC[x][0]:
        import editor_geometry as EG
        a_,q_=ARC[x]
        try:
            if a_ not in _ar: _ar[a_]=EG.open_files(os.path.join(EG.MAIN,a_))
            b_=EG.extract(*_ar[a_],q_); os.makedirs(GP.CACHE+'paks',exist_ok=True); open(f+'.part','wb').write(b_); os.replace(f+'.part',f); print('   read',x,'from',a_)
        except Exception as e: print('   cannot read',x,e); ARC[x]=('','')
    return f
SRC=GP.REPO+'re/maps/level-edit-cache/src/'
_lp={}
def loadpak(P):
    if P not in _lp:
        p=ndpak.Pak(P); pk=LB.Pak(P); M={m[4]:m for m in ns['materials'](pk)}; ids={}
        for o,m in M.items(): ids.setdefault(fnv(m[0].split(',')[0]),m)
        for t in ndpak.textures(p): pakof.setdefault(t['hash'],(P,t['data'],t['size'],t['fmt'],t['mips'],t['w'],t['h']))
        _lp[P]=(p,pk,M,p.ptr([i for i in p.items if i[1]=='GEOMETRY_1'][0][3]+0x88),ids)
    return _lp[P]
ALL=sorted(glob.glob(G+'*.pak')); resolved=collections.Counter(); remapped=collections.Counter(); unres=collections.Counter()
def realmat(li,P,off):
    '''material offset of a submesh -> (pak, pk, m, pool); a rainbow placeholder is looked up by its id'''
    p,pk,M,pool,ids=loadpak(P); return p,pk,M.get(off),pool
_rid={}
def byid(h):
    if h in _rid: return _rid[h]
    r=None
    for P in itertools.chain([G+l+'.pak' for l in LV],ALL,map(local,IDX.get(h,[]))):
        if not os.path.exists(P): continue
        p,pk,M,pool,ids=loadpak(P)
        if h in ids: r=(p,pk,ids[h],pool); break
    _rid[h]=r; return r
def material(key,m,mp_,mk_,mpool_,own_p=None,LMH={}):
    """writes shaders, textures and settings of one material -> its number (None: not drawn)"""
    global nmat,ncut
    md_=mp_.d; MU=lambda o,x=md_:struct.unpack_from('<I',x,o)[0]
    if key not in mats:
        tg=[(e[1],e[3],e[5]) for e in sig(m[3],b'OSG1') if e[0]=='SV_Target']; ff=any(e[0]=='SV_IsFrontFace' for e in sig(m[3],b'ISG1'))
        gl_=len([t for t in tg if t[0]<2 and t[1]==1])<2
        if gl_ and not (mk_.U(m[5]+0xb4) in (0xc02,0x402) and len(tg)<=2 and os.environ.get('GLASS','1')=='1'): mats[key]=None; kinds[(m[0][:40],tuple(tg),hex(mk_.U(m[5]+0xb4)))]+=1
        else:
            mi=nmat; nmat+=1; mats[key]=mi
            open(OUT+'%d.vs'%mi,'wb').write(m[2]); open(OUT+'%d.ps'%mi,'wb').write(m[3]); L=[]; i_=inst_struct(m[3]); v_i=inst_struct(m[2]); i_=i_ or v_i; icode[mi]=(i_[1],bool(v_i)) if i_ and i_[1].strip('i') else None
            if oldlayout(m[2]): L.append('O')
            if icode[mi]: L.append('I %d'%i_[0])
            if gl_: L.append('G')
            for st,b in (('V',m[2]),('P',m[3])):
                for t,sp,lo,hi,kd2 in res6(b): L.append(f'R {st} {T[t]} {sp} {lo} {hi} {t} {kd2}')
            for r_,k_ in {**cbnames(m[2]),**cbnames(m[3])}.items(): L.append('S %s %s'%(r_,k_))
            for t in tg: L.append('T %d %d %d'%t)
            if not mk_.U(m[5]+0xb0)>>24: L.append('C')      # pass state +0xb3: 0 = two-sided, 1 = back faces culled
            if mk_.U(m[5]+0xa8)!=3: L.append('B %x'%mk_.U(m[5]+0xa8))
            for k_ in range(1,0 if gl_ else m[6]):                          # depth-only pass that cuts holes (leaves, fences)
                b_=m[5]+0xb8*k_; dv,dp=mk_.shader_blob(mk_.Q(b_+0x18),mk_.U(b_+0x14)),mk_.shader_blob(mk_.Q(b_+0x58),mk_.U(b_+0x54))
                if dv and dp and mk_.U(b_+0xa0)==0xfffffff0 and (mk_.U(b_+0xb4)&0x800) and not mk_.U(m[5]+0xb4)&0x800:      # no colour written, holes cut (+0xb4 bit 11); the name in the shader is bit-packed and cannot be searched
                    open(OUT+'%d.dvs'%mi,'wb').write(dv); open(OUT+'%d.dps'%mi,'wb').write(dp); D_=['O'] if oldlayout(dv) else []; d_i=inst_struct(dv) or inst_struct(dp)
                    if d_i and icode[mi] and d_i[1]==icode[mi][0]: D_.append('I %d'%d_i[0])   # the same object settings as in the colour pass, or wind moves the two passes apart
                    for st,b in (('V',dv),('P',dp)):
                        for t,sp,lo,hi in res(b): D_.append(f'R {st} {T[t]} {sp} {lo} {hi} {t}')
                    open(OUT+'%d.dtxt'%mi,'w').write('\n'.join(D_)+'\n'); ncut+=1; break
            q_=part(m[3],b'PSV0'); o2=4+struct.unpack_from('<I',q_,0)[0]; n2,bs2=struct.unpack_from('<2I',q_,o2)
            for i in range(n2):
                t_,sp_,lo_,hi_,kd_,fl_=struct.unpack_from('<6I',q_,o2+8+bs2*i)
                if t_==3 and sp_==5 and kd_==7: arrs.append((mi,lo_))
            mm=m[4]; tl=mk_.P(mm+0x20)
            for j in range(MU(mm+0x114) if tl else 0):
                q=mk_.P(tl+0x30*j+0x18); h=struct.unpack_from('<Q',md_,q+8)[0] if q else 0
                if own_p is not None and mp_ is not own_p and m[1][j] in LMH: h=LMH[m[1][j]]
                hashes[h]=mk_.cs(mk_.P(tl+0x30*j+8)) if mk_.P(tl+0x30*j+8) else ''; L.append('X %d %016x %s'%(j,h,m[1][j]))
            o_=mpool_+4*MU(mm+0x124); open(OUT+'%d.cb'%mi,'wb').write(md_[o_:o_+1024]); L.append('N '+m[0]); open(OUT+'%d.txt'%mi,'w').write('\n'.join(L)+'\n')
    return mats[key]
def place(key,d,off,size):
    k=(key,off,size)
    if k not in bufpos: bufpos[k]=put(d[off&~3:off+size+16])
    return bufpos[k]+(off&3)
def slotdesc(key,d,st_buf,vc,typ,bits,scale,off,size):
    if typ&64: return quant(place(key,d,st_buf,size),bits,vc,scale,off)
    if typ==130: return struct.pack('<4I2fIf4f',place(key,d,st_buf,size)>>2,4<<24,0,vc,0,0,42,0,0,0,0,0)
    return raw2q((key,'r',st_buf),d[st_buf:st_buf+size],vc,typ,tuple(bits))
KEEP=None
if os.environ.get('PREFAB'): q_=json.load(open(os.environ['PREFAB'])); KEEP=({int(x,16) for x in q_['kept']},q_['box'])
LAMPS=[]
for li,lv in enumerate(LV):
    P=G+lv+'.pak'; p=ndpak.Pak(P); d=p.d; pk=LB.Pak(P)
    U=lambda o:struct.unpack_from('<I',d,o)[0]
    GEOM=any(i[1]=='GEOMETRY_1' for i in p.items); LMH={}         # a level without models can still have lamps and light points
    if GEOM: p,pk,MAT,pool,_=loadpak(P); d=p.d
    for m_ in MAT.values() if GEOM else ():
        tl_=pk.P(m_[4]+0x20)
        for j,nm_ in enumerate(m_[1]):
            if nm_.startswith('g_tLm') and tl_:
                q_=pk.P(tl_+0x30*j+0x18)
                if q_: LMH.setdefault(nm_,struct.unpack_from('<Q',d,q_+8)[0])
    if GEOM:
        subof={s['offset']:i for i,s in enumerate(p.submeshes)}
        gb_=[b for t,b,pi in pk.items if t=='GEOMETRY_1'][0]; nm_,mt_=pk.U(gb_+0x18),pk.P(gb_+0x48)
    n0=len(draws)
    # lamps of the level: LIGHT_TABLE_1 +0x30 = counts at +0x10 (points), +0x18 (spots), +0x20 (boxes); records at +0x28 / +0x38 / +0x48
    for t_ in (i for i in p.items if i[1]=='LIGHT_TABLE_1'):
        a_=t_[3]+0x30
        for kd_,nc_,rp_,st_ in ((0,0x10,0x28,0x54),(2,0x18,0x38,0x64),(1,0x20,0x48,0xc0)):
            nl_=U(a_+nc_)
            if not 0<nl_<2000 or a_+rp_ not in p.fix or p.ptr(a_+rp_)+st_*nl_>len(d): continue
            for i_ in range(nl_): LAMPS.append((kd_,bytes(d[p.ptr(a_+rp_)+st_*i_:p.ptr(a_+rp_)+st_*(i_+1)])))
    # light points of the level: LIGHT_TABLE_1 +0x88 -> header, +0x24 count, +0x40 positions, +0x48 40-byte compressed records
    lt=[i for i in p.items if i[1]=='LIGHT_TABLE_1']
    for k_ in range(0,0x100,8) if lt else ():
        lt_=lt[0][3]
        o_=lt_+k_
        if o_ not in p.fix: continue
        h2=p.ptr(o_)
        if (h2+0x40) not in p.fix or (h2+0x48) not in p.fix: continue
        n_=U(h2+0x24); q1,q2=p.ptr(h2+0x40),p.ptr(h2+0x48)
        if 0<n_<200000 and q2+40*n_<=len(d) and q1+16*n_<=len(d):
            pos=np.frombuffer(d,'<f4',4*n_,q1).reshape(-1,4); rec=np.frombuffer(d,np.uint8,40*n_,q2).reshape(-1,40)
            if np.allclose(pos[:,3],1): LP.append((pos[:,:3].copy(),rec.copy())); print('   light points',n_,hex(k_))
    if not GEOM: continue
    for it0 in le.find_instances(p,variant=True):
      if it0.M[3][1]<-500: continue
      h_=it0.pak_off+0x80; ni=U(h_+0x48); ia=p.ptr(h_+0x10) if (h_+0x10) in p.fix else 0; sp_=p.ptr(h_+0x38) if (h_+0x38) in p.fix else 0
      shi=-1
      if sp_: shi=len(shs); shs.append(d[sp_+0x90:sp_+0x110])
      if not ia or ni>4096: ni=1; ia=0
      for ii in range(ni):
        it=type('I',(),{})(); it.pak_off=it0.pak_off; it.proto=it0.proto
        ov={}; r_i=ia+128*ii
        if ia and (r_i+112) in p.fix and 0<U(r_i+124)<=64:
            for k in range(U(r_i+124)): q_i=p.ptr(r_i+112)+32*k; ov[U(q_i)]=struct.unpack_from('<4f',d,q_i+16)
        it.M=(np.frombuffer(d,'<f4',16,ia+128*ii).reshape(4,4).astype(float)@it0.M) if ia else it0.M
        bo=ia+128*ii+64 if ia else 0; blo=np.frombuffer(d,'<f4',3,bo) if ia else it0.lo; bhi=np.frombuffer(d,'<f4',3,bo+16) if ia else it0.hi
        cor_=np.array([[x,y,z,1] for x in (blo[0],bhi[0]) for y in (blo[1],bhi[1]) for z in (blo[2],bhi[2])])@it.M
        if not visible(cor_[:,:3].min(0),cor_[:,:3].max(0)): continue
        # material list of the placed object: +0xC0 -> {u64 material id, u64 index in this pak's material table}, +0xD8 count
        rt_=p.ptr(it0.pak_off+0xC0) if (it0.pak_off+0xC0) in p.fix else 0; rn_=U(it0.pak_off+0xD8) if rt_ else 0
        own={}
        if 0<rn_<256 and rt_+16*rn_<=len(d):
            for j in range(rn_):
                q1_,q2_=struct.unpack_from('<2Q',d,rt_+16*j)
                if q2_<nm_: own[q1_]=mt_+0x130*q2_
        o=it.pak_off; cnt=U(o+0xD4); arr=p.ptr(o+0x98) if (o+0x98) in p.fix else 0
        if not arr or cnt>4096: skipped['no items']+=1; continue
        for k in range(cnt):
            a=arr+0x70*k; si=subof.get(p.ptr(a+0x40) if (a+0x40) in p.fix else 0)
            if si is None: skipped['no submesh']+=1; continue
            if U(a+0x5c)&2: skipped['shadow only']+=1; continue
            if U(a+0x60)!=0xffffffff and (U(a+0x60)>>16)&255: skipped['lower lod']+=1; continue
            s=p.submeshes[si]; m=MAT.get(s['material'])
            if not m: skipped['no shader']+=1; continue
            mp_,mk_,mpool_=p,pk,pool; mkey=s['material']
            mid=struct.unpack_from('<Q',d,s['offset']+0xB0)[0]
            if mid in own and own[mid] in MAT: mkey=own[mid]; m=MAT[mkey]; remapped['rainbow' if s['material']!=mkey and 'utilities/rainbow' in MAT[s['material']][0] else ('same' if s['material']==mkey else 'other')]+=1
            if 'utilities/rainbow' in m[0]:
                r_=byid(mid)
                if r_: mp_,mk_,m,mpool_=r_; mkey=('x',mid); resolved[m[0].split(':')[0]]+=1
                else: unres['%016x'%mid]+=1; continue
            elo=np.array(struct.unpack_from('<3f',d,a)); ehi=np.array(struct.unpack_from('<3f',d,a+16)); cor=np.array([[x,y,z,1] for x in (elo[0],ehi[0]) for y in (elo[1],ehi[1]) for z in (elo[2],ehi[2])])@it.M
            if ni==1 and (elo<=ehi).all() and not visible(cor[:,:3].min(0),cor[:,:3].max(0)): continue
            key=(li,mkey)
            mi=material(key,m,mp_,mk_,mpool_,p,LMH)
            if mi is None: skipped['not g-buffer']+=1; continue
            tab=bytearray(960); sk_=None
            if s['skin'] and (o+0xa0) in p.fix:
                k_=(li,s['offset'],p.ptr(o+0xa0))
                if k_ not in SKN: SKN[k_]=skinned(d,p,s,k_[2])
                sk_=SKN[k_]; skipped['pieces placed' if sk_ else 'pieces not readable']+=1
            for st in s['streams']:
                if sk_ and st['type']&63==0:
                    if k_ not in SKQ: SKQ[k_]=q16(sk_[0])
                    tab[0:48]=SKQ[k_]; continue
                if sk_ and st['type']==130 and sk_[1]:
                    if packed_ok(m[2]):
                        fk_=('fr',)+k_
                        if fk_ not in bufpos: bufpos[fk_]=put(sk_[1])
                        tab[48*5:48*6]=struct.pack('<4I2fIf4f',bufpos[fk_]>>2,4<<24,0,st['vcount'],0,0,42,0,0,0,0,0)
                    else: q1,q2=unpack_frame(('sf',)+k_,sk_[1],st['vcount']); tab[48*5:48*6]=q1; tab[48*6:48*7]=q2
                    continue
                if st['type']==130 and not packed_ok(m[2]):
                    q1,q2=unpack_frame((li,'f',st['buf']),d[st['buf']:st['buf']+4*st['vcount']],st['vcount']); tab[48*5:48*6]=q1; tab[48*6:48*7]=q2; continue
                sl=SEMSLOT.get(st['type']&63)
                if sl is None: skipped['sem %d'%(st['type']&63)]+=1; continue
                q=slotdesc(li,d,st['buf'],st['vcount'],st['type'],st['bits'],st['scale'],st['off'],st['size'])
                if q is None: skipped['stream type %d %s'%(st['type'],st['bits'])]+=1; continue
                tab[48*sl:48*sl+48]=q
            lb=p.ptr(a+0x50) if (a+0x50) in p.fix else 0; mode=0
            for j in range(min(U(a+0x58),4) if lb else 0):
                b=lb+64*j; typ=d[b+20]; bits=list(d[b+24:b+28]); vc=U(b+8); size=U(b+16); buf=p.ptr(b) if b in p.fix else 0
                sl={5:3,19:16,25:19,4:7,6:8,0x0C:2}.get(typ&63)
                if sl is None or not buf or (not sum(bits) and sl not in (2,7,8)): continue
                q=slotdesc(li,d,buf,vc,typ,bits,struct.unpack_from('<4f',d,b+32),struct.unpack_from('<4f',d,b+48),size)
                if q and ii:
                    vper=s['streams'][0]['vcount']
                    if vc<vper*(ii+1): skipped['light per instance']+=1; continue
                    w_=list(struct.unpack_from('<4I',q)); bp=(w_[0]<<5)+((w_[3]>>23)&31)+ii*vper*(w_[1]>>24); w_[0]=bp>>5; w_[3]=(w_[3]&~(31<<23))|((bp&31)<<23); q=struct.pack('<4I',*w_)+q[16:]
                if q: tab[48*sl:48*sl+48]=q; mode=1 if sl==3 else 3 if sl==19 else mode
            M=it.M.T
            try: N=np.linalg.inv(M[:3,:3]).T
            except Exception: continue
            N4=np.eye(4); N4[:3,:3]=N; ib=place(li,d,s['index'],s['icount']*2)
            modes.append(mode if mode else 2); insts.append(inst_data(*icode[mi],ov) if icode.get(mi) else bytes(64)); PLC.append((li,it.pak_off,ii)); shix.append(len(shix)); shps.append(shi); wc_=cor[:,:3] if ni==1 and (elo<=ehi).all() else cor_[:,:3]; objs.append(list((wc_.min(0)+wc_.max(0))/2)+[np.linalg.norm(wc_.max(0)-wc_.min(0))/2]); draws.append((mi,s['icount'],ib,bytes(tab),M.astype('<f4').tobytes()+N4.astype('<f4').tobytes()+M.astype('<f4').tobytes(),(it.proto or '')[-60:],s['name'][-40:],lv))
    print(lv,len(draws)-n0,'draws')
def ingame(lv):
    """the level's pak with the spawned objects, out of the game archives"""
    import editor_geometry as EG
    f=GP.CACHE+'ingame/'+lv+'-ingame.pak'; x=EG.index().get(lv+'-ingame')
    if not x: return None
    if not(os.path.exists(f) and os.path.getsize(f)==x[2]):
        os.makedirs(GP.CACHE+'ingame',exist_ok=True); b_=EG.extract(*EG.open_files(os.path.join(EG.MAIN,x[0])),x[1]); open(f,'wb').write(b_)
    return f
def actor(n):
    """the model pak of a spawned object, out of the game archives"""
    import editor_geometry as EG
    f=GP.CACHE+'actor/'+n+'.pak'; x=EG.index().get(n)
    if not x or not x[1].startswith('actor97/'): return None
    if not(os.path.exists(f) and os.path.getsize(f)==x[2]):
        os.makedirs(GP.CACHE+'actor',exist_ok=True); b_=EG.extract(*EG.open_files(os.path.join(EG.MAIN,x[0])),x[1]); open(f,'wb').write(b_)
    return f
def spawners(p):
    """spawned objects of a level: +0 name, +8 fnv64 of it, +0x48 model name, +0x40 kind, +0x50 flags, +0x58 settings, +0x60 parent (its record start, the object is placed in its frame, without its scale), +0x88 properties, +0x90 count; position at -0x30, quaternion at -0x20, scale at -0x10"""
    d=p.d; cs=lambda a:bytes(d[a:a+80]).split(b'\0')[0].decode('latin1'); S_={}
    def quat(q):
        x,y,z,w=q/np.linalg.norm(q); return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
    def frame(o,k=0):
        M=np.eye(4); M[:3,:3]=quat(np.array(struct.unpack_from('<4f',d,o-0x20),float)); M[:3,3]=struct.unpack_from('<3f',d,o-0x30)
        if (o+0x60) in p.fix and k<8 and p.ptr(o+0x60)+0x30 in S_: M=frame(p.ptr(o+0x60)+0x30,k+1)@M
        return M
    for o in sorted(p.fix):
        if o>0x40 and (o+0x48) in p.fix and (o+0x58) in p.fix and struct.unpack_from('<f',d,o-0x24)[0]==1:
            n_,t_=cs(p.ptr(o)),cs(p.ptr(o+0x48))
            if n_ and t_ and struct.unpack_from('<Q',d,o+8)[0]==fnv(n_): S_[o]=n_,t_
    for o,(n_,t_) in S_.items():
        pr={}; ov={}; amb=1.
        if (o+0x88) in p.fix:
            t=p.ptr(o+0x88)
            for k in range(struct.unpack_from('<I',d,o+0x90)[0]):
                if t+16*k+8 not in p.fix: continue
                h=struct.unpack_from('<Q',d,t+16*k)[0]; v=p.ptr(t+16*k+8); ty_,n=struct.unpack_from('<2H',d,v); pr[h]=struct.unpack_from('<I',d,v+0x10)[0]
                if ty_==4 and h==AMBIENT: amb=struct.unpack_from('<f',d,v+0x10)[0]
                if ty_==9 and n==16 and (v+8) in p.fix: ov[0 if h in SHIFT else 8]=struct.unpack_from('<4f',d,p.ptr(v+8))
        M=frame(o)
        if not pr.get(USEP): ov={}
        if pr.get(START_OPEN):                                        # an open door: 90 degrees about its hinge, the side is a setting
            a=-1 if pr.get(POSZ) else 1; M=M@np.array([[0,0,a,0],[0,1,0,0],[-a,0,0,0],[0,0,0,1.]])
        yield n_,t_,bool(struct.unpack_from('<I',d,o+0x50)[0]&0x400 or struct.unpack_from('<Q',d,o+0x40)[0]==DOORS),ov,amb,M,np.array(struct.unpack_from('<3f',d,o-0x10),float)
START_OPEN=fnv('start-open'); POSZ=fnv('opens-pos-z'); AMBIENT=fnv('ambient-scale'); USEP=fnv('use-shader-instance-params'); SHIFT={0x5ceee0b734caa152,0x5ceedfb734ca9f9f}; DOORS=0x357e3049b8b9173d
def whole(p,part=None):
    """parts of an object's model drawn while it is whole and near: GEOMETRY_1 +0x60 -> its +0x3c detail levels, +0x30 name ("....lod1" = a coarser one), +0x84 count and +0x40 list of parts"""
    b=[i for i in p.items if i[1]=='GEOMETRY_1'][0][3]; t=p.ptr(b+0x60); S=set(); A_=set()
    for k in range(p.u32(b+0x3c)):
        r=p.ptr(t+8*k); n=bytes(p.d[p.ptr(r+0x30):p.ptr(r+0x30)+300]).split(bytes(1))[0] if (r+0x30) in p.fix else b''
        if not re.search(rb'[.]lod[1-9]$',n): q=[p.ptr(p.ptr(r+0x40)+16*j) for j in range(p.u32(r+0x84))]; S.update(q); A_.update(q if part and n.decode('latin1').replace('pmCollection0.','')==part else ())
    S=A_ or S
    L=[s for s in p.submeshes if s['offset'] in S]; u=any('|unbroken' in s['name'] for s in L)
    return [s for s in L if not(u and re.search(r'[|]piece_',s['name']))]

def save():
    with open(OUT+'draws.bin','wb') as f:
        f.write(struct.pack('<II',len(draws),nmat))
        for dr in draws: f.write(struct.pack('<III',*dr[:3])+dr[3]+dr[4])
    open(OUT+'geo.bin','wb').write(bytes(bufs)+b'\0'*256)
    open(OUT+'hashes.txt','w').write('\n'.join('%016x %s'%x for x in hashes.items()))
    open(OUT+'mode.bin','wb').write(struct.pack('<%dI'%len(modes),*modes)); json.dump([dr[5:]+(dr[0],m) for dr,m in zip(draws,modes)],open(OUT+'names.json','w'))
    pickle.dump({h:pakof[h] for h in hashes if h in pakof},open(OUT+'pakof.pkl','wb'))
    print(len(draws),'draws',nmat,'mats',len(hashes),'tex',len(bufs)>>20,'MB','modes',collections.Counter(modes)); print(skipped); print(kinds); print('resolved',resolved); print('unresolved',unres); print('own list',remapped)

    open(OUT+'arr.txt','w').write(chr(10).join('%d %d'%x for x in arrs)+chr(10))

    if LP:                                                            # glass of spawned objects: the light where the object stands, out of the light points
        import lp
        os.environ['MAPDIR']=OUT.rstrip('/'); pickle.dump((np.concatenate([x[0] for x in LP]),np.concatenate([x[1] for x in LP])),open(OUT+'lp.pkl','wb')); I_=[i for i,x in enumerate(draws) if i>=n0 and shps[i]<0 and 'G' in open(OUT+'%d.txt'%x[0]).read().split(chr(10))]
        if I_:
            O_=np.array([objs[i] for i in I_]); R_=lp.sh(O_[:,:3],O_); df_=lp.default(G)
            for i,r in zip(I_,R_):
                if not r.any() and df_ is not None: r=df_
                shps[i]=len(shs); shs.append(np.concatenate([r,np.zeros(4)]).astype('<f4').tobytes())
            print('glass of objects',len(I_))
    open(OUT+'sh.bin','wb').write(b''.join(shs)); open(OUT+'shi.bin','wb').write(struct.pack('<%di'%len(shix),*shix)); open(OUT+'shp.bin','wb').write(struct.pack('<%di'%len(shps),*shps)); print(len(shs),'probes')

    open(OUT+'obj.bin','wb').write(np.array(objs,'<f4').tobytes()); pickle.dump((np.concatenate([x[0] for x in LP]),np.concatenate([x[1] for x in LP])) if LP else None,open(OUT+'lp.pkl','wb'))

    print(ncut,'cut-out materials')

    open(OUT+'inst.bin','wb').write(b''.join(insts)); print('materials with object settings',sum(1 for x in icode.values() if x))
    open(OUT+'place.bin','wb').write(b''.join(struct.pack('<3I',*x) for x in PLC)); open(OUT+'levels.txt','w').write(chr(10).join(LV)+chr(10))
    pickle.dump(LAMPS,open(OUT+'lamps.pkl','wb')); print(len(LAMPS),'lamps')
def objpieces(t_,apk,F_,sc_,ov_,amb_,lv,part=None):
    """the drawn pieces of one spawned object"""
    P,p,pk,MAT,pool,_=apk; d=p.d; Rm=F_[:3,:3]; M=np.eye(4); M[:3,:3]=Rm*sc_; M[:3,3]=F_[:3,3]; N4=np.eye(4); N4[:3,:3]=np.linalg.inv(M[:3,:3]).T
    for s in whole(p,part):
        m=MAT.get(s['material'])
        if not m: skipped['object no shader']+=1; continue
        mp_,mk_,mpool_=p,pk,pool; mkey=s['material']
        if 'utilities/rainbow' in m[0]:
            mid=struct.unpack_from('<Q',d,s['offset']+0xB0)[0]; r_=byid(mid)
            if not r_: skipped['object no material']+=1; continue
            mp_,mk_,m,mpool_=r_; mkey=('x',mid)
        if 'fg-inside-face-glass' in m[0]: continue               # the faces between the pieces, only there once the glass breaks
        n1_=nmat; mi=material((P,mkey,amb_),m,mp_,mk_,mpool_)
        if mi is None: skipped['object glass']+=1; continue
        if nmat>n1_ and amb_!=1: open(OUT+'%d.txt'%mi,'a').write('A %g%s'%(amb_,chr(10)))
        tab=bytearray(960); lo_=hi_=None
        for st in s['streams']:
            if st['type']==130 and not packed_ok(m[2]):
                q1,q2=unpack_frame((P,'f',st['buf']),d[st['buf']:st['buf']+4*st['vcount']],st['vcount']); tab[48*5:48*6]=q1; tab[48*6:48*7]=q2; continue
            if st['type']&63==0:                              # movable objects get plain float positions
                k_=(P,'p',st['buf']); n_v=st['vcount']
                if k_ not in bufpos:
                    V=np.frombuffer(bytes(d[st['buf']:st['buf']+8*n_v]),'<f2').reshape(n_v,4)[:,:3].astype(float) if tuple(st['bits'])==(16,16,16,16) else np.asarray(p.positions(s))[:,:3].astype(float); bufpos[k_]=(struct.pack('<4I8f',put(np.c_[V,np.ones(len(V))].astype('<f4').tobytes())>>4,0,0,n_v,*[0]*8),V.min(0),V.max(0))
                tab[0:48],lo_,hi_=bufpos[k_]; continue
            sl=SEMSLOT.get(st['type']&63)
            if sl is None: skipped['sem %d'%(st['type']&63)]+=1; continue
            q=slotdesc(P,d,st['buf'],st['vcount'],st['type'],st['bits'],st['scale'],st['off'],st['size'])
            if q is None: skipped['stream type %d %s'%(st['type'],st['bits'])]+=1; continue
            tab[48*sl:48*sl+48]=q
        if lo_ is None: lo_,hi_=np.array([-1.5,-.5,-1.5]),np.array([1.5,3,1.5])
        c_=np.array([[a_,b_,e_,1] for a_ in (lo_[0],hi_[0]) for b_ in (lo_[1],hi_[1]) for e_ in (lo_[2],hi_[2])])@M.T; c_=c_[:,:3]
        modes.append(2); insts.append(inst_data(*icode[mi],ov_) if icode.get(mi) else bytes(64)); PLC.append((0xffffffff,0,0)); shix.append(len(shix)); shps.append(-1)
        objs.append(list((c_.min(0)+c_.max(0))/2)+[np.linalg.norm(c_.max(0)-c_.min(0))/2])
        draws.append((mi,s['icount'],place(P,d,s['index'],s['icount']*2),bytes(tab),M.astype('<f4').tobytes()+N4.astype('<f4').tobytes()+M.astype('<f4').tobytes(),t_[-60:],s['name'][-40:],lv))

if MODEL:                                                         # single models for the live view: every one gets its own folder
    def fresh():
        global nmat,ncut
        nmat=ncut=0
        for x in (bufs,bufpos,draws,modes,mats,hashes,skipped,kinds,icode,insts,SKN,SKQ,arrs,shs,PLC,shix,shps,objs): x.clear()
    for r in json.load(open(MODEL,encoding='utf-8')):
        fresh(); OUT=MOUT+r['name'].lower()+'/'; os.makedirs(OUT,exist_ok=True); n0=0
        try:
            for q in r['parts']:
                P=q['pak'] if os.path.isabs(q['pak']) else actor(os.path.splitext(os.path.basename(q['pak']))[0])
                if not P or not os.path.exists(P): print('! no model',q['pak']); continue
                objpieces(q['art'],(P,)+tuple(loadpak(P)),np.eye(4),np.ones(3),{},1.,'',q['art'])
            save(); open(OUT+'ok','w').write(MVER)
        except Exception as e: print('!',r['name'],repr(e)); open(OUT+'bad','w').write(MVER+' '+repr(e))
        print('M',r['name'],len(draws),flush=True)
    sys.exit()
HID=re.compile(r'^(script-icon|light-skel|trap-mine-.*|invisible-.*|t2r-invis-.*|=.*)$'); n0=len(draws); nd_=0; seen_=set(); APK={}
for lv in LV:                                                     # objects the game spawns when the level loads (flag 0x400, and all doors; the rest comes later, by a script); doors also block the lamps behind them
    try: f_=ingame(lv)
    except Exception as e: print('no spawned objects',lv,e); continue
    if not f_: continue
    for n_,t_,fl_,ov_,amb_,F_,sc_ in spawners(ndpak.Pak(f_)):
        pos_=F_[:3,3]
        if not fl_ or HID.match(t_) or pos_[1]<-500: continue
        k_=(t_,)+tuple(np.round(pos_,2))
        if k_ in seen_: continue
        seen_.add(k_)
        try:
            if t_ not in APK: P=actor(t_); APK[t_]=P and (P,)+tuple(loadpak(P))
            if not APK[t_]: skipped['object without model']+=1; print('! no model',t_); continue
        except Exception as e: skipped['object not readable']+=1; print('!',t_,repr(e)[:80]); continue
        objpieces(t_,APK[t_],F_,sc_,ov_,amb_,lv); nd_+=1
print('objects',nd_,len(draws)-n0,'pieces')
if KEEP:                                                          # level prefab: only its own pieces
    K_=[i for i,x in enumerate(draws) if PLC[i][1] in KEEP[0] and all(KEEP[1][k]-.3<=objs[i][k]<=KEEP[1][k+3]+.3 for k in range(3)) and objs[i][3]<max(KEEP[1][k+3]-KEEP[1][k] for k in range(3))]
    for x in (draws,modes,insts,PLC,shix,shps,objs): x[:]=[x[i] for i in K_]
save()
if KEEP: open(OUT+'ok','w').write(MVER); print('M',LV[0],len(draws))
