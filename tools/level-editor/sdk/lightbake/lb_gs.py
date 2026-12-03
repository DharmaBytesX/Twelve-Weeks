"""Geometry shader stage that puts every triangle of a draw into its own square of the target picture; one per vertex shader output layout.
python lb_gs.py <map dir>  ->  <cache>/wb/gs/<key>.gs and <map dir>/gs.txt (material, depth material: key)"""
import os,sys,struct,hashlib,glob,re
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import dxc
K=8; TILES=256                                             # pixels per square, squares per row
def parts(b):
    n=struct.unpack_from('<I',b,28)[0]; r={}
    for o in struct.unpack_from('<%dI'%n,b,32): r[b[o:o+4]]=b[o+8:o+8+struct.unpack_from('<I',b,o+4)[0]]
    return r
def osg(q):
    n,_=struct.unpack_from('<II',q); r=[]
    for i in range(n):
        st,no,si,sv,ct,reg=struct.unpack_from('<6I',q,8+32*i); mk=q[8+32*i+24]; r.append((q[no:q.index(b'\0',no)].decode(),si,sv,ct,reg,mk,struct.unpack_from('<I',q,8+32*i+28)[0]))
    return r
def psv_out(q):
    s=struct.unpack_from('<I',q)[0]; ni,no=q[4+28],q[4+29]; o=4+s; n=struct.unpack_from('<I',q,o)[0]; o+=4
    if n: st=struct.unpack_from('<I',q,o)[0]; o+=4+n*st
    k=struct.unpack_from('<I',q,o)[0]; ST=q[o+4:o+4+k]; o+=4+k; k=struct.unpack_from('<I',q,o)[0]; IX=struct.unpack_from('<%dI'%k,q,o+4); o+=4+4*k
    if not ni+no: return []
    es=struct.unpack_from('<I',q,o)[0]; o+=4; r=[]
    for i in range(ni,ni+no):
        a,b,rows,sr,cs,kind,ct,im,dyn,_=struct.unpack_from('<IIBBBBBBBB',q,o+es*i); r.append((ST[a:ST.index(b'\0',a)].decode(),IX[b],rows,sr,cs&15,(cs>>4)&3,kind,ct,im))
    return r
TY={1:'uint',2:'int',3:'float',4:'uint16_t',5:'int16_t',6:'half'}; IM={0:'',1:'nointerpolation ',2:'',3:'centroid ',4:'noperspective ',5:'noperspective centroid ',6:'sample ',7:'noperspective sample '}
SVN={3:'SV_Position',4:'SV_ClipDistance',6:'SV_ClipDistance'}
def source(vs,ps):
    P=parts(vs); O=psv_out(P[b'PSV0']); G=osg(P[b'OSG1']); I=osg(parts(ps)[b'ISG1']); L=[]; C=[]; pos=None
    nm={(g[0],g[1]):g for g in G}
    # sv kinds: names in PSV are empty for system values
    sv=[g for g in G if g[2]]
    for k,(n,si,rows,sr,cols,sc,kind,ct,im) in enumerate(O):
        if kind==3: L.append('float4 f%d:SV_Position;'%k); pos=k; continue
        if kind: raise Exception('system value %d'%kind)
        L.append('%s%s%s f%d%s:%s%d;'%(IM[im],TY[ct],cols if cols>1 else '',k,'[%d]'%rows if rows>1 else '',n,si)); C.append(k)
    pid=any(g[0]=='SV_PrimitiveID' for g in I)
    body='\n'.join(L)
    src='''cbuffer T:register(b0,space900){uint BASE;};
struct A{%s};
struct B{%s%s};
[maxvertexcount(3)]void main(triangle A i[3],uint id:SV_PrimitiveID,inout TriangleStream<B> s){
 uint p=id+BASE;float2 t=float2(p%%%d,p/%d);float2 q[3]={t,t+float2(0,1),t+float2(1,0)};
 for(uint k=0;k<3;k++){B o;%s o.f%d=float4(q[k].x*%.9g-1,1-q[k].y*%.9g,.5,1);%ss.Append(o);}s.RestartStrip();}'''%(body,body,'uint pid:SV_PrimitiveID;' if pid else '',TILES,TILES,''.join('o.f%d=i[k].f%d;'%(k,k) for k in C),pos,2./TILES,2./TILES,'o.pid=id;' if pid else '')
    return src
def same(a,b): return [(g[0],g[1],g[4],g[5]) for g in a]==[(g[0],g[1],g[4],g[5]) for g in b]
def run(D):
    out=os.path.join(__import__('lb_scene').CACHE,'wb','gs'); os.makedirs(out,exist_ok=True); L=[]; bad=0; done={}
    for f in sorted(glob.glob(os.path.join(D,'*.vs'))+glob.glob(os.path.join(D,'*.dvs'))):
        dp=f.endswith('.dvs'); k=int(re.match(r'\d+',os.path.basename(f)).group()); vs=open(f,'rb').read(); ps=open(f[:-2]+'ps','rb').read()
        P=parts(vs); key=hashlib.md5(P[b'OSG1']+bytes([any(g[0]=='SV_PrimitiveID' for g in osg(parts(ps)[b'ISG1']))])+P[b'PSV0'][-400:]).hexdigest()[:16]
        if key not in done:
            done[key]=''; fn=os.path.join(out,key+'.gs')
            if not os.path.exists(fn):
                try:
                    src=source(vs,ps); b=dxc.compile(src,'main','gs_6_0',('-O1',)); gi=osg(parts(b)[b'ISG1']); go=osg(parts(b)[b'OSG1']); vo=osg(P[b'OSG1'])
                    vis=[g for g in gi if g[0]!='SV_PrimitiveID']
                    if not same(vis,vo): raise Exception('layout differs %s\n%s'%([(g[0],g[1],g[4],g[5]) for g in vis],[(g[0],g[1],g[4],g[5]) for g in vo]))
                    open(fn,'wb').write(b)
                except Exception as e: done[key]=None; print('!',os.path.basename(f),str(e)[:600])
        if done[key] is None: bad+=1; continue
        L.append('%d %d %s'%(k,dp,key))
    open(os.path.join(D,'gs.txt'),'w').write('\n'.join(L)+'\n'); print(len(L),'stages',len(done),'layouts',bad,'without')
if __name__=='__main__': run(sys.argv[1])
