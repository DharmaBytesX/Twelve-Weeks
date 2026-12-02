"""every level of a map that holds no geometry (reflection pictures, sky, render settings): unpacked from the game archives, read only"""
import sys,os,json; import gvpaths as GP
import editor_geometry as EG
D=GP.CACHE+'lightpaks/'
def get(G):
    f=G.rstrip('/')+'/_levels.json'
    if not os.path.exists(f): return []
    idx=EG.index(); os.makedirs(D,exist_ok=True); out=[]; op={}
    for l in json.load(open(f))['levels']:
        n=l['level']
        if l['in'] or n not in idx or 'audio' in n: continue
        a,path,size=idx[n]; o=D+n+'.pak'
        if not(os.path.exists(o) and os.path.getsize(o)==size):
            if a not in op: op[a]=EG.open_files(os.path.join(EG.MAIN,a))
            b=EG.extract(*op[a],path); open(o,'wb').write(b)
        out.append(o)
    return out
if __name__=='__main__':
    import ndpak
    for m in sys.argv[1:]:
        for p in get(GP.REPO+'maps-edit/%s/geometry/'%m):
            q=ndpak.Pak(p); n=[q.u32(i[3]+0x38) for i in q.items if i[1]=='SPECULAR_CUBEMAPSET']; print(m,os.path.basename(p),os.path.getsize(p),n,sorted({i[1] for i in q.items})[:14])
