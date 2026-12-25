import glob,os,sys,re,numpy as np,random
from PIL import Image,ImageDraw,ImageFont
from concurrent.futures import ProcessPoolExecutor
SINIF="0123456789ABCÇDEFGĞHIİJKLMNOÖPQRSŞTUÜVWXYZ-/+.,:()*'&%"
HARF=[(c,c) for c in SINIF]+[(c,{'ı':'I','i':'İ'}.get(c,c.upper())) for c in "abcçdefgğhıijklmnoöpqrsştuüvwxyz"]+[('×','X')]
N=20
AYRI=('ubuntu','fira-sans','archivo-narrow','cabin','titillium-web','carlito')
def ciftler():
    d={}
    for p in glob.glob('ttf/*.ttf'):
        m=re.match(r'(.*)-latin(-ext)?-(\d+)-(\w+)\.ttf',os.path.basename(p)); d.setdefault((m[1],m[3],m[4]),{})['ext' if m[2] else 'lat']=p
    r=[(k[0]+'-'+k[1]+'-'+k[2],v['lat'],v.get('ext')) for k,v in d.items() if 'lat' in v]
    for p in glob.glob('/usr/share/fonts/**/*.ttf',recursive=True)+glob.glob('/usr/share/fonts/**/*.otf',recursive=True):
        if re.search(r'Mono|Symbol|Emoji|Math|Dingbat|CJK|Noto.*(Arab|Hebr|Thai|Deva)',p): continue
        r.append(('sys-'+os.path.basename(p),p,None))
    return sorted(r)
EXT=set('ĞğİŞş')
def uret(a):
    ad,lat,ext,kac,tohum=a
    rs=random.Random(tohum); X=[];Y=[]
    from fontTools.ttLib import TTFont
    try: kume={p:set(TTFont(p,fontNumber=0).getBestCmap()) for p in (lat,ext) if p}
    except Exception: return None
    for k in range(kac):
        boy=rs.randint(26,110)
        try: F={p:ImageFont.truetype(p,boy) for p in (lat,ext) if p}
        except Exception: return None
        cap=-F[lat].getbbox('H',anchor='ls')[1]
        if cap<10: return None
        for c,s in HARF:
            p=next((q for q in F if ord(c) in kume[q]),None)
            if not p: continue
            sx=rs.uniform(.5,1.45) if rs.random()<.7 else 1
            kal=rs.choice([0,0,0,0,1]) if boy>50 else 0
            im=Image.new('L',(boy*3,boy*3),0);d=ImageDraw.Draw(im)
            d.text((boy+rs.random(),boy*2+rs.random()),c,fill=255,font=F[p],anchor='ls',stroke_width=kal)
            im=im.resize((max(8,int(im.width*sx)),im.height),Image.BILINEAR)
            A=np.asarray(im)>rs.randint(90,165)
            ys,xs=np.where(A)
            if len(ys)<3: continue
            y0,y1,x0,x1=ys.min(),ys.max()+1,xs.min(),xs.max()+1
            X.append(ozellik(A[y0:y1,x0:x1],(x1-x0)/cap,(boy*2-y0)/cap,(boy*2-y1)/cap,rs)); Y.append(SINIF.index(s))
    return (ad,np.array(X,np.float32),np.array(Y)) if X else None
def ozellik(g,w,ust,alt,rs=None):
    # alan ortalamasi: C#'taki Gozle ile ayni
    h,wd=g.shape;I=np.zeros((h+1,wd+1));I[1:,1:]=g.cumsum(0).cumsum(1)
    def at(y,x):
        y0=np.minimum(y.astype(int),h-1);x0=np.minimum(x.astype(int),wd-1);fy=(y-y0)[:,None];fx=(x-x0)[None,:]
        a=I[np.ix_(y0,x0)];b=I[np.ix_(y0+1,x0)];c=I[np.ix_(y0,x0+1)];e=I[np.ix_(y0+1,x0+1)]
        return a*(1-fy)*(1-fx)+b*fy*(1-fx)+c*(1-fy)*fx+e*fy*fx
    ey=np.linspace(0,h,N+1);ex=np.linspace(0,wd,N+1);T=at(ey,ex)
    o=(T[1:,1:]-T[:-1,1:]-T[1:,:-1]+T[:-1,:-1])/((h/N)*(wd/N))
    j=(lambda s:rs.gauss(0,s)) if rs else (lambda s:0)
    return np.concatenate([o.ravel(),[min(w,2),ust+j(.03),alt+j(.03),np.log(max(w/(ust-alt),.05))]])
def ileri(P,X):
    h=np.maximum(X@P[0]+P[1],0);g=np.maximum(h@P[2]+P[3],0);return h,g,g@P[4]+P[5]
def egit(X,Y,tur,gizli=(112,56),t=0):
    r=np.random.default_rng(t);K=len(SINIF);D=X.shape[1];a,b=gizli
    P=[r.normal(0,np.sqrt(2/D),(D,a)),np.zeros(a),r.normal(0,np.sqrt(2/a),(a,b)),np.zeros(b),r.normal(0,np.sqrt(2/b),(b,K)),np.zeros(K)];P=[p.astype(np.float32) for p in P]
    M=[np.zeros_like(p) for p in P];V=[np.zeros_like(p) for p in P];n=0;B=256;T=tur*(len(X)//B)
    for e in range(tur):
        s=r.permutation(len(X))
        for i in range(0,len(X)-B+1,B):
            x=X[s[i:i+B]].copy();y=Y[s[i:i+B]];x[:,:400]+=r.normal(0,.06,(B,400)).astype(np.float32);n+=1
            h,g,z=ileri(P,x);z-=z.max(1,keepdims=True);q=np.exp(z);q/=q.sum(1,keepdims=True);q[np.arange(B),y]-=1;q/=B
            dg=(q@P[4].T)*(g>0);dh=(dg@P[2].T)*(h>0)
            G=[x.T@dh,dh.sum(0),h.T@dg,dg.sum(0),g.T@q,q.sum(0)];lr=.002*(1-n/T)+1e-5
            for k in range(6):
                G[k]=G[k]+1e-5*P[k];M[k]=.9*M[k]+.1*G[k];V[k]=.999*V[k]+.001*G[k]**2
                P[k]-=(lr*(M[k]/(1-.9**n))/(np.sqrt(V[k]/(1-.999**n))+1e-8)).astype(np.float32)
    return P
def hazirla():
    C=ciftler();print(len(C),'yazi tipi')
    with ProcessPoolExecutor(4) as x: V=[v for v in x.map(uret,[(a,l,e,10,i) for i,(a,l,e) in enumerate(C)]) if v]
    np.savez('veri.npz',ad=np.concatenate([[a]*len(Y) for a,_,Y in V]),X=np.concatenate([X for _,X,_ in V]),Y=np.concatenate([Y for _,_,Y in V]))
    print(sum(len(Y) for _,_,Y in V),'ornek')
if __name__=='__main__':
    import struct
    if sys.argv[1]=='veri': hazirla(); sys.exit()
    ayir=sys.argv[1]=='ayir'
    v=np.load('veri.npz');X,Y,ad=v['X'],v['Y'],v['ad']
    son=np.array([a.startswith(AYRI) for a in ad]) if ayir else np.zeros(len(Y),bool)
    P=egit(X[~son],Y[~son],11)
    if ayir:
        q=ileri(P,X[son])[2].argmax(1);y=Y[son];print('gormedigi yazi tiplerinde harf',(q==y).mean(),'rakam',(q==y)[y<10].mean())
        import collections;c=collections.Counter((SINIF[a],SINIF[b]) for a,b in zip(y[q!=y],q[q!=y]));print(c.most_common(14))
    with open(sys.argv[2],'wb') as f:
        for k in (0,2,4):
            W=P[k];s=float(np.abs(W).max()/127);f.write(struct.pack('<iif',W.shape[0],W.shape[1],s));f.write(np.round(W/s).astype(np.int8).tobytes());f.write(P[k+1].astype('<f4').tobytes())
