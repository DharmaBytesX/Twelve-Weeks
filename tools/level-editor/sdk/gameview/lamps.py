"""Lamps of a map (point, spot and beam lights of the level paks) -> lamps.bin for the live game view. The formulas are the engine's own."""
import os,math,pickle,struct
MAXN=64; SLOTS=32
def lamp(kind,r):
    f=struct.unpack('<%df'%(len(r)//4),r); fl=struct.unpack_from('<I',r,0x30)[0]
    if fl&0x24200000: return None                                 # 0x20000000: lamps scaled by a light multiplier that is 0 in play (the game shows no light from them); the others are for special surfaces only
    if kind==1 and(len(r)<0xb8 or struct.unpack_from('<I',r,0xa0)[0]&15!=1 or struct.unpack_from('<Q',r,0x58)[0] or min(f[0xb0//4:0xb8//4])<.01): return None  # straight beam without a picture only
    col,pos,d=f[0:3],f[3:6],f[6:9]; R=f[0x34//4]; I=f[0x44//4]; diff,spec=fl>>17&1,fl>>18&1
    if not(diff or spec) or I<1e-5 or R<=0: return None
    t=fl&3; lin,quad,cub=float(t==1),float(t==2),float(t==3); q=1/(1+R*(lin+R*(quad+R*cub)))
    p2,p3=(1/(1-q),-q/(1-q)) if t else (0.,1.)
    A,B=1.,0.                                                     # cone = saturate(dot(to lamp, aim)*B+A)
    if kind==2:
        o,pen=f[0x54//4],f[0x58//4]
        if not 0<o<2*math.pi*.99: return None
        co,ci=math.cos(o/2),math.cos((o*.5 if o==pen else pen)/2)
        if ci-co<1e-6: ci=co+1e-6
        A,B=co/(co-ci),1/(co-ci)
    l=math.sqrt(sum(x*x for x in d)) or 1; d=[x/l for x in d]
    rr=[d[2],0,-d[0]]; m=math.hypot(*rr); rr=[x/m for x in rr] if m>1e-4 else [1.,0,0]; u=[d[1]*rr[2]-d[2]*rr[1],d[2]*rr[0]-d[0]*rr[2],d[0]*rr[1]-d[1]*rr[0]]
    k=1/math.tan(min(f[0x54//4]*1.02,2.9)/2) if kind==2 else 0
    if kind==1:                                                   # beam: A = edge softness, B and k = 1/half size; up from the record
        up=f[0xa4//4:0xb0//4]; rr=[up[1]*d[2]-up[2]*d[1],up[2]*d[0]-up[0]*d[2],up[0]*d[1]-up[1]*d[0]]; m=math.hypot(*rr)
        if m<1e-4: return None
        rr=[x/m for x in rr]; u=[d[1]*rr[2]-d[2]*rr[1],d[2]*rr[0]-d[0]*rr[2],d[0]*rr[1]-d[1]*rr[0]]
        w,h=f[0xb0//4],f[0xb4//4]; k,B=2/w,2/h; A=min(max(f[0x60//4],0),min(w,h)/2)
    return [*pos,R,*[c*I for c in col],float(diff|spec<<1),*d,float(kind),lin,quad,p2,p3,cub,A,B,f[0x3c//4],f[0x40//4],f[0x38//4],min(max(f[0x48//4],0),1),f[0x4c//4],-1.,k,*rr,*u],bool(fl&8)
def write(src,out):
    L=pickle.load(open(src,'rb')) if os.path.exists(src) else []; o=[]; n=0
    for kind,r in L:
        x=lamp(kind,r)
        if x is None or len(o)>=MAXN: continue
        v,sh=x
        if sh and kind and n<SLOTS: v[24]=float(n); n+=1
        o.append(struct.pack('<32f',*v))
    open(out,'wb').write(struct.pack('<2I',len(o),n)+b''.join(o)); print(len(o),'lamps of',len(L),'with shadow',n)
