"""One-button bake for the editor: every object cut out of another map gets this map's light at its place.
python lb_bake.py <map> <job.json> [samples]     job as in lb_prefab.py (add: id, pack, m)
 Objects that stand near each other are baked together.  The lights near a group are found once and kept (<cache>/<map>/lb/rig-<n>.npz).
 Lines "P <percent> <text>" tell the editor how far it is."""
import os,sys,json,glob,time,subprocess,numpy as np; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__)))
import lb_core as C,lb_scene as L,lb_rig as R,lb_prefab as P,lb_sky
NEAR=110.; ROOM=40.
def say(p,t): print('P %d %s'%(p,t),flush=True)
def box(j):
    S,mat=P.pack_scene(j['pack']); M=P.mat34(j['m']); ok=(mat[:,0]>>24)>0; v=P.xf(M,S.V[ok].reshape(-1,3).astype(float)); v=v[np.isfinite(v).all(1)]; return v.min(0),v.max(0)
def groups(B):
    g=[]
    for i in np.argsort([b[0][0] for b in B]):
        lo,hi=B[i]
        for q in g:
            a,b=np.minimum(q['lo'],lo),np.maximum(q['hi'],hi)
            if np.linalg.norm((b-a)[[0,2]])<NEAR: q['lo'],q['hi']=a,b; q['i'].append(int(i)); break
        else: g.append(dict(lo=lo,hi=hi,i=[int(i)]))
    return g
def near_atlases(S,lo,hi,most=10):
    """light pictures with the most surface around the place"""
    n={}
    for i in np.where(S.keep)[0]:
        h=S.M[S.dr['m'][i]]['lm'].get('LightColor')
        if not h: continue
        t=S.V[S.first[i]:S.first[i+1]].astype(float); c=t.mean(1); q=((c>=lo)&(c<=hi)).all(1)
        if q.any(): t=t[q]; n[h]=n.get(h,0)+np.linalg.norm(np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0]),axis=1).sum()/2
    return [h for h,a in sorted(n.items(),key=lambda x:-x[1])[:most] if a>20]
def rig_for(name,S,lo,hi,tick):
    """the lights around a place: kept ones if they were found close by, else found now from ND's own light pictures"""
    D=L.CACHE+name+'/lb/'; os.makedirs(D,exist_ok=True); dm=os.path.getmtime(L.CACHE+name+'/map/draws.bin')
    for f in sorted(glob.glob(D+'rig-*.npz')):
        r=dict(np.load(f))
        if 'lo' in r and os.path.getmtime(f)>dm and (lo>=r['lo']+[15,5,15]).all() and (hi<=r['hi']-[15,5,15]).all(): return f,r
    a,b=lo-[ROOM,15,ROOM],hi+[ROOM,25,ROOM]; at=near_atlases(S,a,b)
    if not at: raise RuntimeError('no baked light around the object: move it to a place with light in the level')
    f=D+'rig-%d.npz'%len(glob.glob(D+'rig-*.npz')); r=R.find(name,tuple((lo+hi)/2),atlases=at,box=(a,b),out=f,S=S,tick=tick); r.update(lo=a,hi=b); np.savez(f,**r); return f,r
def run(name,jf,spp=192):
    J=json.load(open(jf)); add=J['add']; out=L.CACHE+name+'/bake/'; os.makedirs(out,exist_ok=True); say(1,'reading the map')
    S=L.load(name); C.matbake.run(name,S); say(6,'reading the objects'); B=[box(j) for j in add]; G=groups(B); first=True
    for k,g in enumerate(G):
        p=lambda x: int(8+92*(k+x)/len(G)); say(p(0),'finding the lights of this place'); f,r=rig_for(name,S,g['lo'],g['hi'],lambda x,t:say(p(.6*x),t)); h=float(np.median(r['holdout'])); say(p(.6),'baking (lights match the original to %.2f stops)'%h); step=[0]
        def log(t): step[0]+=1; say(p(.6+.39*(1-.93**step[0])),t)
        P.run(name,dict(add=[add[i] for i in g['i']],hide=J.get('hide',[]) if first else []),spp,rig=r,S=S,clear=first,log=log); first=False
    keep={j['id'] for j in add}
    for d in os.listdir(out):
        if os.path.isdir(out+d) and d!='host' and d not in keep:
            import shutil; shutil.rmtree(out+d,ignore_errors=True)
        elif d.endswith('.npz') and d!='host.npz' and d[:-4] not in keep: os.remove(out+d)
    json.dump(J,open(out+'job.json','w'),indent=1); say(100,'done')
if __name__=='__main__':
    if os.environ.get('LB_CHILD'): run(sys.argv[1],sys.argv[2],int(sys.argv[3]) if len(sys.argv)>3 else 192)
    else:   # the graphics card can be reset under us by another program: try again (the lights found so far are kept)
        for k in range(4):
            p=subprocess.Popen([sys.executable,'-u']+sys.argv,env=dict(os.environ,LB_CHILD='1'),stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True,encoding='utf-8'); import threading; err=[]; th=threading.Thread(target=lambda:err.append(p.stderr.read())); th.start()
            for l in p.stdout: print(l,end='',flush=True)
            p.wait(); th.join()
            if p.returncode==0: break
            if not any(x in err[0] for x in ('887a00','out of memory')) or k==3: sys.stderr.write(err[0]); sys.exit(1)
            say(1,'the graphics card was reset, trying again'); time.sleep(5)
