"""Colour, glow, holes and metal of every triangle of a map -> <cache>/<map>/lb/mat.bin (20 bytes a triangle, see ../gameview/matbake.h)"""
import os,sys,subprocess,numpy as np,time
HERE=os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0,HERE); import lb_scene as L,lb_gs
def run(name,S=None,force=False,exe='gvmat.exe'):
    D=L.CACHE+name; O=D+'/lb/'; os.makedirs(O,exist_ok=True)
    if S is None: S=L.load(name)
    if not force and os.path.exists(O+'mat.bin') and os.path.getsize(O+'mat.bin')==20*len(S.V) and os.path.getmtime(O+'mat.bin')>os.path.getmtime(D+'/map/draws.bin'): return np.fromfile(O+'mat.bin','<u4').reshape(-1,5)
    if not os.path.exists(D+'/map/gs.txt') or os.path.getmtime(D+'/map/gs.txt')<os.path.getmtime(D+'/map/draws.bin'): lb_gs.run(D+'/map')
    S.first.astype('<u4').tofile(O+'first.bin'); h=sorted({int(x,16) for m in S.M for x in m['lm'].values()}); np.array(h,'<u8').tofile(O+'skip.bin')
    e=dict(os.environ,LB_MAT=O+'mat.bin',LB_FIRST=O+'first.bin',LB_SKIP=O+'skip.bin'); g=HERE+'/../gameview/'; x=g+exe
    if not os.path.exists(x): x=g+'gameview.exe'
    r=subprocess.run([x,D,L.CACHE+'wb/tex','-shot',O+'x.raw','2048','2048','0','0','0','0','0','1'],env=e,capture_output=True,text=True,creationflags=0x4000)
    if r.returncode or not os.path.exists(O+'mat.bin'): raise RuntimeError(r.stdout[-1500:])
    print(r.stdout[-300:]); return np.fromfile(O+'mat.bin','<u4').reshape(-1,5)
if __name__=='__main__': run(sys.argv[1],force=True)
