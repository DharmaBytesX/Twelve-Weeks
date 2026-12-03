"""Bakes an object cut out of another map at its place in this map: its own light pictures and corner light, and what it does to the light around it.
python lb_prefab.py <map> <job.json> [samples]
 job: {"add":[{"id":"a1","pack":"t2r-pf-house-f","m":[12 numbers, rows of the 3x4 pivot-space matrix]}], "hide":[draw numbers of the map]}
 -> <cache>/<map>/bake/<id>/      model folder for the Game view (like models/<pack>, with this place's light)
    <cache>/<map>/bake/host/      changed light pictures of the map (<hash>.bin)
    <cache>/<map>/bake/<id>.npz , host.npz   the same numbers for the map build (lb_paks.py)"""
import os,sys,json,struct,time,shutil,hashlib,re,numpy as np; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__)))
import lb_core as C,lb_scene as L,lb_rig as R,lb_atlas as A,lb_bc as BC
from scipy.spatial import cKDTree
from scipy import ndimage
PLANT=re.compile('plant|grass|tree|bush|ivy|shrub|conifer|moss|foliage|leaf|fern|veg'); LUM=np.array([.2125,.7154,.0721]); NEAR=1.5
def pack_scene(pack):
    """a model folder read like a map, with the colours of its triangles"""
    D=L.CACHE+'lbpack/'+pack; src=L.CACHE+'models/'+pack
    if not os.path.isdir(D+'/map'):
        os.makedirs(D,exist_ok=True); import _winapi; _winapi.CreateJunction(os.path.abspath(src),os.path.abspath(D+'/map'))
    host=next(d for d in sorted(os.listdir(L.CACHE)) if os.path.exists(L.CACHE+d+'/probes.bin') and d!='lbpack')
    for f in os.listdir(L.CACHE+host):
        if f.endswith(('.bin','.dat')) and f!='sky.bin' and not os.path.exists(D+'/'+f): shutil.copy(L.CACHE+host+'/'+f,D+'/'+f)
    S=L.load('lbpack/'+pack); return S,C.matbake.run('lbpack/'+pack,S)
def mat34(m): return np.array(m,float).reshape(3,4)
def xf(M,P): return P@M[:,:3].T+M[:,3]
def xn(M,N): q=N@np.linalg.inv(M[:,:3]); return q/np.maximum(np.linalg.norm(q,axis=1,keepdims=True),1e-9)
def solid(S,mat,M,rx=''):
    """triangles and colour words of an asset at its place (the same clean-up as World)"""
    ok=((mat[:,0]>>24)>0)&np.isfinite(S.V).reshape(len(S.V),9).all(1)
    if rx: ok&=~np.array([bool(re.search(rx,n[0].lower())) for n in S.names])[S.tdraw]
    t=S.V[ok].astype(float); m=mat[ok][:,:4].copy(); met=1-(mat[ok][:,4]&255)/255.
    a=np.stack([((m[:,0]>>(8*k))&255)/255. for k in range(3)],1)**2*met[:,None]; m[:,0]=(m[:,0]&0xff000000)|sum((np.round(np.sqrt(a[:,k])*255).astype('<u4')<<(8*k)) for k in range(3))
    two=np.array([1 if x['cull'] else 0 for x in S.M],'<u4')[S.dr['m'][S.tdraw[ok]]]
    return xf(M,t.reshape(-1,3)).reshape(-1,3,3),m,two
def newhash(*k): return hashlib.sha1('|'.join(str(x) for x in k).encode()).hexdigest()[:16]
def split(E,M,n):
    m=np.einsum('ijk,j->ik',M.astype(float),LUM); D=m/np.maximum(np.linalg.norm(m,axis=1,keepdims=True),1e-9); nd=np.clip((D*n).sum(1),0,1); return E/(nd+.21)[:,None],D
STRUCT=re.compile('roof|wall|wood|brick|plaster|siding|slate|asphalt|concrete|sidewalk|road|ground|floor|stone|cobble|cinder|fence|shingle|carpet|insulation|rubble|board|trim'); SHINY=re.compile('plant|tree|bush|ivy|shrub|foliage|fern|glass|metal|steel|ceramic|marble|window|tile-|tiles-|plastic|chrome|light|lamp')
def rough(S,mat,only=None):
    """median roughness of each material (area weighted) and its area; metal left out"""
    a=np.linalg.norm(np.cross(S.V[:,1]-S.V[:,0],S.V[:,2]-S.V[:,0]),axis=1)/2; w=((mat[:,0]>>24)>0)&((mat[:,4]&255)<60)&np.isfinite(a)&(a>0)
    if only is not None: w&=only
    i=np.where(w)[0]; m=S.dr['m'][S.tdraw[i]]; r=((mat[i,4]>>8)&255)/255.; o={}
    for k in np.unique(m): j=np.where(m==k)[0]; j=j[np.argsort(r[j])]; c=np.cumsum(a[i[j]]); o[int(k)]=(float(r[j[np.searchsorted(c,c[-1]/2)]]),float(c[-1]))
    return o
def matname(D,k):
    for l in open(D+'/%d.txt'%k,encoding='latin1'):
        if l.startswith('N '): return l[2:].split(':')[0].lower().replace('background','')
    return ''
def mid(v):
    v=sorted(v); c=np.cumsum([x[1] for x in v]); return v[int(np.searchsorted(c,c[-1]/2))][0] if v else 0
def dry(S,smat,As,mat,box,dst,log):
    """an object made for rain (walls and roofs shiny as water) in a dry place: its building surfaces get as dull as the ones around it.  'D n' in a material file = n*.1 rougher"""
    c=S.V.mean(1); near=((c>box[0]-60)&(c<box[1]+60)).all(1); host=mid([v for k,v in rough(S,smat,near).items() if STRUCT.search(matname(S.D,k)) and not SHINY.search(matname(S.D,k))])
    R_={k:v for k,v in rough(As,mat).items() if STRUCT.search(matname(dst,k)) and not SHINY.search(matname(dst,k))}; own=mid(list(R_.values()))
    log('roughness: the object %.2f, the place %.2f'%(own,host)); host=min(host,.7)
    if not R_ or own>.38 or host<own+.2: return
    for k,(r,a) in R_.items():
        n=int(np.clip(round((host-r)*10),0,6))
        if n>=2 and r<.4: open(dst+'/%d.txt'%k,'a',newline='\n').write('D %d\n'%n)
def bake_asset(S,W,rig,job,As,mat,out,spp,log):
    """As, mat: the asset; W: the scene with it in.  Writes the model folder and the numbers"""
    M=mat34(job['m']); pack=job['pack']; src=L.CACHE+'models/'+pack; dst=out+job['id']; shutil.rmtree(dst,ignore_errors=True); shutil.copytree(src,dst); res={}; swap={}
    # light pictures
    for h in sorted({m['lm'].get('LightColor') for m in As.M if m['lm'].get('LightColor')}):
        T=C.texels(As,h)
        if T is None: continue
        T['pos']=xf(M,T['pos']).astype('<f4'); T['n']=xn(M,T['n']).astype('<f4'); T['du']=(T['du']@M[:,:3].T).astype('<f4'); T['dv']=(T['dv']@M[:,:3].T).astype('<f4')
        b=R.bake(S,W,rig,[T[k] for k in ('pos','n','du','dv')],spp,aor=1.); ok=b['inv']<.5
        if not ok.any(): continue
        b=A.smooth(T,b,ok); l=A.layers(b,T['n']); lm=next(m['lm'] for m in As.M if m['lm'].get('LightColor')==h); P=A.fill(T['H'],T['W'],T['x'],T['y'],ok,l)
        for k,im,f in zip(('LightDir','LightColor','BaseColor','BentNormal'),P,(98,95,95,98)):
            if k in lm: nh=newhash(out,job['id'],lm[k]); swap[lm[k]]=nh; BC.write(L.TEX+nh+'.bin',im,f); res['tex_'+lm[k]]=np.frombuffer(bytes.fromhex(nh),np.uint8)
        log('%s: light picture %s, %d of %d texels'%(job['id'],h,ok.sum(),len(ok)))
    for k in range(len(As.M)):
        f=dst+'/%d.txt'%k; t=open(f).read(); u=t
        for a,b_ in swap.items(): u=u.replace(a,b_)
        if u!=t: open(f,'w',newline='\n').write(u)
    f=dst+'/arr.txt'
    if os.path.exists(f):
        t=open(f).read(); u=t
        for a,b_ in swap.items(): u=u.replace(a,b_)
        open(f,'w',newline='\n').write(u)
    # corner light
    P=[];N=[];VI=[];PL=[]; dr=As.dr.copy(); ii=[i for i in np.where(As.keep&(As.mode==3))[0]]
    for i in ii:
        w,n,u,ix=L.corners(As,i)
        if n is None: continue
        P.append(xf(M,w)); N.append(xn(M,n)); VI.append((i,len(w))); PL.append(np.full(len(w),bool(PLANT.search(As.names[i][0].lower())) ))
    if P:
        P,N,PL=[np.concatenate(x) for x in (P,N,PL)]; P=np.nan_to_num(P); N=np.nan_to_num(N); z=np.zeros_like(P); b=R.bake(S,W,rig,[P,N,z,z],max(spp,192),aor=1.); E,Mo,inv,sun=b['E'].copy(),b['M'].copy(),b['inv'],b['sun'].copy()
        if PL.any():   # leaves take the light of their brighter side
            q=R.bake(S,W,rig,[P[PL],-N[PL],z[PL],z[PL]],128,aor=1.); s=q['E'].sum(1)>E[PL].sum(1); j=np.where(PL)[0][s]; E[j]=q['E'][s]; Mo[j]=q['M'][s]; sun[PL]=np.maximum(sun[PL],q['sun']); inv=inv.copy(); inv[PL]=np.minimum(inv[PL],q['inv'])
        c,D=split(E,Mo,N); cl=c@LUM; bad=inv>.5
        k0=0
        for i,nv in VI:       # corners inside something: the mean of the good corners of the same piece
            s=slice(k0,k0+nv); g=~bad[s]
            if g.any() and not g.all():
                t=cKDTree(P[s][g]); d,j=t.query(P[s][~g],min(4,g.sum())); j=j.reshape(len(j) if np.ndim(j)>0 else 1,-1); x=cl[s]; y=sun[s]; gi=np.where(g)[0]; x[~g]=x[gi[j]].mean(1); y[~g]=y[gi[j]].mean(1); cl[s]=x; sun[s]=y
            k0+=nv
        v=np.zeros((len(cl),4),'<f4'); v[:,0]=cl*.21; v[:,1]=cl; v[:,2]=sun; geo=bytearray(open(dst+'/geo.bin','rb').read()); geo+=bytes(-len(geo)%16); base=len(geo)//16; geo+=v.tobytes()+bytes(16); open(dst+'/geo.bin','wb').write(geo)
        raw=bytearray(open(dst+'/draws.bin','rb').read()); k0=0
        for i,nv in VI: struct.pack_into('<12I',raw,8+1164*i+12+48*19,base+k0,0,0,nv,*(0,)*8); k0+=nv
        open(dst+'/draws.bin','wb').write(raw); res['vtx']=v[:,:3]; res['vtx_draw']=np.array(VI); log('%s: %d corner points'%(job['id'],len(v)))
    np.savez(out+job['id']+'.npz',**res); open(dst+'/ok','a').close(); return dst
def host(S,mat,rig,W0,W1,boxes,out,spp,log,clear=True):
    """what the change does to the map's own light: ours with it / ours without it, times ND's own texels"""
    lo=np.min([b[0] for b in boxes],0); hi=np.max([b[1] for b in boxes],0); res={}; os.makedirs(out+'host',exist_ok=True)
    for f in os.listdir(out+'host') if clear else (): os.remove(out+'host/'+f)
    for h in sorted({m['lm'].get('LightColor') for m in S.M if m['lm'].get('LightColor')}):
        T=C.texels(S,h)
        if T is None: continue
        near=np.zeros(len(T['x']),bool); log('light on the ground around it')
        for a,b in boxes: r=np.clip(np.linalg.norm(b-a)*NEAR,4,40); d=np.maximum(np.maximum(a-T['pos'],T['pos']-b),0); near|=np.linalg.norm(d,axis=1)<r
        i=np.where(near)[0]
        if not len(i): continue
        # cheap look first: which texels change at all
        t=[T[k][i] for k in ('pos','n','du','dv')]; q=[R.bake(S,w,rig,t,32,aor=1.,bounce=1) for w in (W0,W1)]; df=np.abs(q[1]['E']-q[0]['E']).max(1)>.01*q[0]['E'].max(1)+1e-5; df|=np.abs(q[1]['sun']-q[0]['sun'])>.02; df|=np.abs(q[1]['open']-q[0]['open'])>.02
        if df.sum()<16: continue
        m=np.zeros((T['H'],T['W']),bool); m[T['y'][i[df]],T['x'][i[df]]]=True; m=ndimage.binary_dilation(ndimage.binary_opening(m,iterations=1)|(ndimage.uniform_filter(m.astype(np.float32),5)>.3),iterations=3); i=i[m[T['y'][i],T['x'][i]]]
        if len(i)<16: continue
        t=[T[k][i] for k in ('pos','n','du','dv')]; b0=R.bake(S,W0,rig,t,spp,aor=1.); b1=R.bake(S,W1,rig,t,spp,aor=1.); s={k:T[k][i] for k in ('x','y','pos','n','size')}; s.update(W=T['W'],H=T['H']); ok=(b0['inv']<.5)&(b1['inv']<.5); was=b0['inv']>=.5
        b0=A.smooth(s,b0,ok); b1=A.smooth(s,b1,ok); nd=C.nd(S,h); x,y=s['x'],s['y']; f=.0005; g=np.clip((b1['E']+f)/(b0['E']+f),0,8); lm=next(m['lm'] for m in S.M if m['lm'].get('LightColor')==h)
        E0,_,_=C.irr(nd,x,y,s['n']); l1=A.layers(b1,s['n']); dark=was|((E0.mean(1)<.15*b0['E'].mean(1))&(g.mean(1)>1.5))     # was buried: ours alone
        dark&=b1['inv']<.5
        w=np.clip(np.abs(np.log2(np.maximum(g.mean(1),1e-3)))/.1,0,1)[:,None]; g=1+(g-1)*w
        D0=nd['LightDir'][y,x].astype(float)/255; m0,m1=[np.einsum('ijk,j->ik',b['M'].astype(float),LUM) for b in (b0,b1)]; k=lambda v:v/np.maximum(np.linalg.norm(v,axis=1,keepdims=True),1e-9); D=k(D0[:,:3]*2-1)+(k(m1)-k(m0))*w; D=k(D)
        sn=np.clip(D0[:,3]*np.where(b0['sun']>.02,b1['sun']/np.maximum(b0['sun'],.02),1),0,1); sn=np.where((b0['sun']<.02)&(b1['sun']>.1),b1['sun'],sn)
        new={'LightDir':np.c_[D*.5+.5,sn],'LightColor':nd['LightColor'][y,x]*g,'BaseColor':nd['BaseColor'][y,x]*g}
        if nd.get('BentNormal') is not None: bn=nd['BentNormal'][y,x].astype(float)/255; v=k(k(bn[:,:3]*2-1)+(k(b1['bent'])-k(b0['bent']))); new['BentNormal']=np.c_[v*.5+.5,np.clip(1-(1-bn[:,3])*np.clip((b1['open']+.02)/(b0['open']+.02),0,4),0,1)]
        for j,c in enumerate(('LightDir','LightColor','BaseColor','BentNormal')):
            if c in new: new[c][dark]=l1[j][dark]
        for c,v in new.items():
            if c not in lm: continue
            v=v.astype(np.float32); v[~(ok|dark)]=nd[c][y,x][~(ok|dark)]/(255. if c in ('LightDir','BentNormal') else 1); im=nd[c].astype(np.float32)/(255. if c in ('LightDir','BentNormal') else 1); im[y,x]=v; ch=np.zeros((T['H'],T['W']),bool); ch[y,x]=True; q=out+'host/'+lm[c]+'.bin'; BC.patch(q if os.path.exists(q) else L.TEX+lm[c]+'.bin',q,im,ch)
        res['idx_'+h]=np.stack([x,y],1); log('around: %s, %d texels change%s'%(h,len(i),', %d bad'%(b0['nan']+b1['nan']) if b0['nan']+b1['nan'] else ''))
    np.savez(out+'host.npz',**res)
def host_vtx(S,W0,W1,rig,boxes,out,spp,log,clear=True):
    """the same for pieces lit per corner point (grass, props): vtx.bin = draw, count, 4 numbers a point"""
    P=[];N=[];V=[];PL=[];k=0
    for i in np.where(S.keep&(S.mode==3)&(S.place[:,0]!=0xffffffff))[0]:
        t=S.V[S.first[i]:S.first[i+1]].reshape(-1,3)
        if not len(t): continue
        lo,hi=t.min(0),t.max(0)
        if not any(np.linalg.norm(np.maximum(np.maximum(a-hi,lo-b),0))<np.clip(np.linalg.norm(b-a)*.7,4,25) for a,b in boxes): continue
        w,n,u,ix=L.corners(S,i); a=S.G.stream(S.dr[i]['tab'].tobytes()[19*48:20*48])
        if n is None or a is None or len(a)<len(w) or not len(w): continue
        P.append(w); N.append(n); V.append((i,len(w),a[:len(w),:3])); PL.append(np.full(len(w),bool(PLANT.search(S.names[i][0].lower()))))
    f=open(out+'host/vtx.bin','wb' if clear else 'ab'); cnt=0
    if P:
        P,N,PL=[np.concatenate(x) for x in (P,N,PL)]; P=np.nan_to_num(P).astype(np.float32); N=np.nan_to_num(N).astype(np.float32); z=np.zeros_like(P); r=[]
        for q,w in ((0,W0),(1,W1)):
            b=R.bake(S,w,rig,[P,N,z,z],spp,aor=1.); e=b['E']@LUM
            if PL.any(): c=R.bake(S,w,rig,[P[PL],-N[PL],z[PL],z[PL]],spp,aor=1.); e[PL]+=c['E']@LUM
            r.append((e,b['sun'],b['inv']))
        (e0,s0,i0),(e1,s1,i1)=r; g=np.where((i0<.5)&(i1<.5),np.clip((e1+5e-4)/(e0+5e-4),0,4),1); sg=np.where(s0>.02,np.clip(s1/np.maximum(s0,.02),0,1),1); k=0
        for i,n,a in V:
            q=g[k:k+n]; sq=sg[k:k+n]; k+=n
            if (np.abs(np.log2(np.maximum(q,1e-3)))>.05).mean()<.02 and (sq<.95).mean()<.02: continue
            v=np.zeros((n,4),'<f4'); v[:,:2]=a[:,:2]*q[:,None]; v[:,2]=a[:,2]*sq; f.write(struct.pack('<2I',i,n)+v.tobytes()); cnt+=1
    f.close(); log('around: %d pieces lit per corner point change'%cnt)
def run(name,jf,spp=256,log=lambda t:print(t,flush=True),rig=None,S=None,clear=True):
    t0=time.time(); J=jf if isinstance(jf,dict) else json.load(open(jf)); out=L.CACHE+name+'/bake/'; os.makedirs(out,exist_ok=True); S=S or L.load(name); mat=C.matbake.run(name,S); rig=rig or R.load(name); rx=str(rig['drop']) if 'drop' in rig else ''; sp=R.left_out(S,rx); hide=list(J.get('hide',[])); add=[]; two=[]; As={}; boxes=[]
    for j in J['add']:
        if j['pack'] not in As: As[j['pack']]=pack_scene(j['pack'])
        t,m,tw=solid(*As[j['pack']],mat34(j['m']),rx); add.append((t,m)); two.append(tw); boxes.append((t.reshape(-1,3).min(0),t.reshape(-1,3).max(0)))
    for i in hide:
        v=S.V[S.first[i]:S.first[i+1]].reshape(-1,3)
        if len(v): boxes.append((v.min(0),v.max(0)))
    W0=C.World(S,mat,drop=sp); W1=C.World(S,mat,drop=sp+hide,add=add); W1.two=np.concatenate(two) if two else None; keep=dict(dst=[]); log('scene ready, %.0f s'%(time.time()-t0))
    for j,bx in zip(J['add'],boxes): keep['dst'].append(bake_asset(S,W1,rig,j,*As[j['pack']],out,spp,log)); dry(S,mat,*As[j['pack']],bx,keep['dst'][-1]+'/',log); log('%s done, %.0f s'%(j['id'],time.time()-t0))
    if J.get('around',True): (host(S,mat,rig,W0,W1,boxes,out,spp,log,clear),host_vtx(S,W0,W1,rig,boxes,out,128,log,clear))
    json.dump(J,open(out+'job.json','w'),indent=1); log('done, %.0f s'%(time.time()-t0)); return out
if __name__=='__main__': run(sys.argv[1],sys.argv[2],int(sys.argv[3]) if len(sys.argv)>3 else 256)
