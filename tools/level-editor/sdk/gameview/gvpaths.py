"""Where things are.  Set T2R_REPO (tools checkout with maps-edit and re/), T2R_GVCACHE (cache folder) and T2R_GAMEDIR to move them."""
import os,sys
HERE=os.path.dirname(os.path.abspath(__file__)).replace(chr(92),'/')+'/'
EDITOR=os.path.dirname(os.path.dirname(HERE.rstrip('/')))+'/'
def first(*a):
    for x in a:
        if x and os.path.exists(x): return x.replace(chr(92),'/').rstrip('/')+'/'
    return (a[-1] or '').rstrip('/')+'/'
REPO=first(os.environ.get('T2R_REPO'),os.path.abspath(EDITOR+'../../..'))
CACHE=os.environ.get('T2R_GVCACHE',EDITOR+'gvcache').replace(chr(92),'/').rstrip('/')+'/'; os.makedirs(CACHE+'wb',exist_ok=True)
T_MAPS=REPO+'tools/maps'
PREFAB=first(os.environ.get('T2R_PREFABTOOLS'),HERE+'lib',T_MAPS)
GAME=first(os.environ.get('T2R_GAMEDIR'),'')
T=REPO+'tools/'
sys.path[:0]=[HERE,PREFAB,EDITOR+'sdk',T+'models',T+'maps',T]
os.chdir(CACHE)
