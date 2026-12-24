"""Offline ArtMesh construction for painted layers, in source-image coordinates.

All inputs belong to the current layer. The two protected bands share their
middle ink contour. Independent connected islands and guide paths retain
explicit mesh edges. Separate stroke code handles line-only artwork.
"""
import math
from pathlib import Path
import numpy as np
from scipy import ndimage as nd
from scipy.spatial import cKDTree
from PIL import Image
import triangle
import inkrail


def classify(path, category="auto", span=None):
    if category and category != 'auto':
        return category
    p = str(path).replace("\\", "/").lower()
    tail = p.split('/')[-1]
    if any(k in tail for k in ('脸底','脸皮','脸肤','脸部底色','面皮','顔肌','face skin','faceskin','face_skin','face base','facebase')):
        return 'skin'
    if any(k in p for k in ('耳环','耳饰','珍珠','项链','宝石','金珠','翡翠','绿珠','jewel','gem','bead','pearl')):
        return 'jewel'
    if any(k in p for k in ('瞳','眉','鼻','表情','眼','舌','唇','嘴','睫','腮','酒窝','lash','eye','mouth','lips')):
        return 'face'
    if any(k in p for k in ('长发','长前发','长后发','短发','短后','長髪','ロングヘア','马尾','发尾','前发','后脑','刘海','头发','披发','白发','金发','后发','鬓','侧发','辫','麻花','hair','bang','braid')):
        short=any(k in p for k in ('短发','短后','短前发','短髪','ショート','shorthair','short hair'))
        named=any(k in p for k in ('长发','长前发','长后发','长侧发','長髪','ロングヘア','long hair','longhair','long_hair'))
        # A small tuft inside a long-hair folder stays in the ordinary class.
        # A long front lock can also be named only "side" inside a bangs group.
        if not short and (named if span is None else span>=(.19 if named else .30)):
            return 'longHair'
        return 'hair'
    if any(k in p for k in ('身体','裙','衣','腿','手','臂','裤','披肩','外套','腹','鞋','胸','袖','背','身子','腰饰','围巾','coat','body','skirt','dress','cloth','shirt','sleeve')):
        return 'body'
    if any(k in p for k in ('脸','face','头部')):
        return 'face'
    return 'normal'


def orient(q, t):
    a, b, c = np.asarray(q)[np.asarray(t)].transpose(1,0,2)
    return (b[:,0]-a[:,0])*(c[:,1]-a[:,1]) - (b[:,1]-a[:,1])*(c[:,0]-a[:,0])


def edgelist(t):
    return np.unique(np.sort(np.asarray(t)[:,[0,1,1,2,2,0]].reshape(-1, 2), axis=1),
                     axis=0, return_counts=True)


def raster(xy, T, alpha, *, epsilon=1e-7):
    """Include pixel centres on edges in both adjacent faces, independent of winding."""
    h, w = alpha.shape
    cov = np.zeros((h,w),np.uint8)
    peak = np.zeros(len(T),np.uint8)
    p = np.asarray(xy, dtype=np.float64)[T] - .5
    lo = np.maximum(np.ceil(p.min(1)-1e-6).astype(int), 0)
    hi = np.minimum(np.floor(p.max(1)+1e-6).astype(int)+1, [w,h])
    diff = np.roll(p,-1,1)-p
    diff[orient(xy,T)<0]*=-1
    active = np.flatnonzero(np.all(hi>lo, axis=1))
    if len(active)>=64:
        # Small faces dominate dense meshes. Group similar bounding boxes
        # so that even with padding each batch has at most 65536 samples.
        span = (hi-lo).max(axis=1)
        for side in (8,16,32):
            small = span[active]<=side
            ids = active[small]
            if len(ids)<16:
                continue
            active = active[~small]
            batch = 65536//(side*side)
            offset = np.arange(side)
            for first in range(0,len(ids),batch):
                faces = ids[first:first+batch]
                x = lo[faces,0,None]+offset
                y = lo[faces,1,None]+offset
                mask = (y[:,:,None]<hi[faces,1,None,None]) & (x[:,None,:]<hi[faces,0,None,None])
                for j in range(3):
                    lhs = (y-p[faces,j,1,None])*diff[faces,j,0,None]
                    rhs = (x-p[faces,j,0,None])*diff[faces,j,1,None]-epsilon
                    mask &= lhs[:,:,None]>=rhs[:,None,:]
                # nonzero emits face-major runs. Empty faces retain peak 0,
                # and a shared pixel contributes to every touching face.
                f,r,c = np.nonzero(mask)
                if len(f):
                    yy,xx = y[f,r],x[f,c]
                    cov[yy,xx] = 1
                    starts = np.r_[0,np.flatnonzero(np.diff(f))+1]
                    peak[faces[f[starts]]] = np.maximum.reduceat(alpha[yy,xx],starts)
    for i in active:
        x0, y0 = lo[i]
        x1, y1 = hi[i]
        x = np.arange(x0, x1, dtype=float)
        for start in range(y0,y1, max(32, 524288//(x1-x0))):
            end = min(y1, start+max(32, 524288//(x1-x0)))
            y = np.arange(start, end, dtype=float)[:,None]
            mask = None
            for (px,py), (dx,dy) in zip(p[i],diff[i]):
                inside=(y-py)*dx >= (x-px)*dy-epsilon
                if mask is None:
                    mask = inside
                else:
                    mask &= inside
            cov[start:end,x0:x1] |= mask
            peak[i] = max(peak[i], alpha[start:end,x0:x1][mask].max(initial=0))
    return cov,peak


def _rings(field, level):
    """Closed subpixel isocurves of a padded field using interpolated grid crossings."""
    h, w = field.shape
    pos = field > level
    a = pos[:-1,:-1].astype(np.uint8)
    for v in (pos[:-1,1:],pos[1:,1:],pos[1:,:-1]):
        a <<= 1
        a |= v
    del pos,v
    yy,xx = np.where((a!=0)&(a!=15))
    graph = {}
    # Edge order along each square is top, right, bottom, left.
    lookup = ((),(2,3),(1,2),(1,3),(0,1),(0,3,1,2),(0,2),(0,3),
              (0,3),(0,2),(0,1,2,3),(0,1),(1,3),(1,2),(2,3),())
    for key,kind in zip((2*(yy*w+xx)).tolist(),a[yy,xx].tolist()):
        ids = (key, key+3, key+2*w, key+1)
        e = lookup[kind]
        for j in range(0,len(e),2):
            u,v = ids[e[j]],ids[e[j+1]]
            graph.setdefault(u,[]).append(v)
            graph.setdefault(v,[]).append(u)
    del a,yy,xx
    while graph:
        key = next(iter(graph))
        seq=[]
        while key in graph:
            seq.append(key)
            adj = graph.pop(key)
            key = adj[0] if adj[0] in graph else adj[-1]
        if len(seq)<4:
            continue
        offset,dy = np.divmod(np.asarray(seq),2)
        y,x = np.divmod(offset,w)
        v0 = field[y,x].astype(float)
        v1 = field[y+dy,x+1-dy].astype(float)
        t = (level-v0)/(v1-v0)
        yield np.c_[x+.5+t*(1-dy), y+.5+t*dy]


def _arc(p):
    return np.r_[0., np.linalg.norm(np.diff(p,axis=0),axis=1).cumsum()]


def _interp(s,p,u):
    return np.stack([np.interp(u,s,x) for x in p.T], axis=1)


def _closed(p):
    return np.vstack([p,p[:1]])


def _smooth_loop(p, pitch, smoothing=1., *, ink=None, bias=0.):
    path = _closed(p)
    s = _arc(path)
    if s[-1] < 1:
        return p
    n = int(np.clip(np.ceil(s[-1]/.6),32,120000))
    q = _interp(s,path,s[-1]*np.arange(n)/n)
    smooth = min(s[-1]*.026,np.clip(.15*pitch,.8,4.0)*smoothing)
    curve=nd.gaussian_filter1d(q,max(.6,smooth*n/s[-1]),axis=0,mode='wrap')
    return curve if ink is None else inkrail.smooth_inside(q,curve,ink,bias)


def _bisectors(g, role, offset):
    edges=np.asarray([pair for pair,kind in g.edges.items() if kind==role])
    if len(edges)<3:return None
    a,b=np.asarray(g.points)[edges.T]+offset
    span=np.linalg.norm(b-a,axis=1)
    return cKDTree((a+b)*.5),(b-a)/np.maximum(span,.001)[:,None],span


def _aligned_stations(q,tangent,length,pitch,bases):
    """Intersect the new curve with perpendicular bisectors of the previous row.

    The physical midpoint lives on the actual straight mesh edge. Half a
    sampling interval on a curved or tapered outline can be far from it.
    Keep the fitted curve intact, including the original contact depth.
    """
    tree,unit,width=bases
    # Look up the closest base for each short piece of the fitted path.
    # Reject crossings between unrelated banks or across a sharp return.
    a,b=q[:-1],q[1:]
    _,k=tree.query((a+b)*.5)
    base=unit[k]
    v=b-a
    u=np.sum((tree.data[k]-a)*base,axis=1)
    den=np.sum(v*base,axis=1)
    t=u/np.where(abs(den)>1.e-8,den,1.)
    ok=(t>=0)&(t<1)&(abs(den)>1.e-8)
    cosine=abs(np.sum(tangent*base,axis=1))
    ok&=cosine>.82
    j=np.flatnonzero(ok)
    if len(j)<3:return None
    depth=np.linalg.norm(a[j]+v[j]*t[j,None]-tree.data[k[j]],axis=1)
    span=width[k[j]]
    ok=(depth>.09*span)&(depth<3.5*pitch)&(span>.21*pitch)
    j=j[ok]
    if len(j)<3:return None
    # Arc length is weighted by local curvature, so the minimum separation
    # shrinks around corners. Resolve conflicting anchors before filling gaps.
    x=length[j]+np.diff(length)[j]*t[j]
    limit=.41*pitch
    if np.min(np.diff(np.r_[x,x[0]+length[-1]]))<limit:
        score=depth[ok]+pitch*(1.-cosine[j])
        keep=np.zeros(len(x),bool)
        # Check both neighbours across the seam of a closed loop as well.
        tree=cKDTree((x%length[-1])[:,None],boxsize=length[-1])
        for i in np.argsort(score,kind='stable'):
            if not keep[tree.query_ball_point(tree.data[i],limit)].any():
                keep[i]=True
        x=x[keep]
    if len(x)<3:return None
    step=np.diff(np.r_[x,x[0]+length[-1]])
    n=np.maximum(1,np.rint(step/pitch).astype(int))
    if n.sum()<5:return None
    i=np.repeat(np.arange(len(x)),n)
    f=(np.arange(len(i))-np.repeat(n.cumsum()-n,n))/n[i]
    return np.sort((x[i]+step[i]*f)%length[-1])


def _stations(p, pitch, phase, *, bases=None, ink=None, tolerance=None, alpha=None,
              balance_hair=False):
    """Smooth the sampling rate around bends, keeping a reference phase on straights."""
    q = _closed(p)
    ds = np.linalg.norm(np.diff(q,axis=0),axis=1)
    step = max(.05,ds.mean())
    tq = nd.gaussian_filter1d(p, max(.5,.15*pitch/step), axis=0, mode='wrap')
    d = np.roll(tq,-1,axis=0)-np.roll(tq,1,axis=0)
    d /= np.maximum(np.linalg.norm(d,axis=1)[:,None],1.e-8)
    k = np.linalg.norm(np.roll(d,-1,0)-d,axis=1)/step
    factor = np.clip(np.sqrt(k*pitch/.46),1,2.65)
    rate = nd.gaussian_filter1d(factor,.42*pitch/step,mode='wrap')
    length = np.r_[0., np.cumsum(ds*rate)]
    n = max(5,int(round(length[-1]/pitch)))
    aligned=_aligned_stations(q,d,length,pitch,bases) if bases is not None else None
    positions=(np.arange(n)+phase)*length[-1]/n if aligned is None else aligned
    n=len(positions)
    pts=_interp(length,q,positions)
    # A narrow turnaround can place two consecutive stations almost at
    # the same position. Replace just that pair with its arc midpoint.
    if n>6:
        chord=np.linalg.norm(pts-np.roll(pts,-1,0),axis=1)
        short=np.flatnonzero(chord < .24*min(pitch,np.median(chord)))
        remove=set()
        for j in short:
            k=(j+1)%n
            if j in remove or k in remove:
                continue
            pos=(positions[j]+.5*((positions[k]-positions[j])%length[-1]))%length[-1]
            positions[j]=pos
            pts[j]=_interp(length,q,[pos])[0]
            remove.add(k)
        if remove:
            pts=np.delete(pts,sorted(remove),axis=0)
            positions=np.delete(positions,sorted(remove))
    if ink is not None or tolerance is not None:
        physical=_arc(q)
        return inkrail.chord_stations(q,physical,np.interp(positions,length,physical),
                                      ink,tolerance or .70,pitch=pitch,alpha=alpha,
                                      aligned=aligned is not None,balance_hair=balance_hair)
    return pts


def _thin(mask,iterations=3):
    """Thin only the sparse, already nonmaximum-suppressed colour ridges."""
    image = np.pad(mask,1)
    for _ in range(iterations):
        changes = 0
        for flip in (False,True):
            y,x = np.nonzero(image)
            z = np.stack([image[y+dy,x+dx] for dy,dx in (
                (-1,0),(-1,1),(0,1),(1,1),(1,0),(1,-1),(0,-1),(-1,-1))])
            n = z.sum(0)
            chain = (z & ~np.roll(z,1,axis=0)).sum(0)
            a,b,c,d = z[::2]
            if flip:
                a,b,c,d=c,d,a,b
            drop = (n>=2)&(n<=6)&(chain==1)&~(a&b&c)&~(b&c&d)
            changes += drop.sum()
            image[y[drop],x[drop]]=False
        if not changes:
            break
    return image[1:-1,1:-1]


def chains(mask):
    # Branch pixels belong to adjacent polylines. Treat closed cycles separately.
    yy,xx=np.nonzero(mask);H,W=mask.shape
    if not len(yy):return []
    nodes=set((yy*W+xx).tolist());nbr={}
    for k in nodes:
        y,x=divmod(k,W);out=[]
        for dy,dx in ((-1,0),(1,0),(0,-1),(0,1),(-1,-1),(-1,1),(1,-1),(1,1)):
            j=k+dy*W+dx
            if 0<=x+dx<W and 0<=y+dy<H and j in nodes:
                if dx and dy and (k+dx in nodes or k+dy*W in nodes):continue
                out.append(j)
        nbr[k]=out
    seen=set();res=[]
    for i in sorted(nodes,key=lambda j:len(nbr[j])==2):
        for v in nbr[i]:
            if (i,v) in seen:continue
            path=[i];u=i
            while (u,v) not in seen:
                seen.add((u,v));seen.add((v,u));path.append(v)
                if len(nbr[v])!=2:break
                a,b=nbr[v];u,v=v,(a if a!=u else b)
            if len(path)>2:
                y,x=np.divmod(path,W);res.append(np.c_[x+.5,y+.5])
    return res


def _ridge_contrast(channels, possible, mag, nx, ny, offset):
    # Bound the coordinate arrays on textured layers. Always sample the whole
    # field, including neighbours across the boundary between two row blocks.
    contrast=np.zeros_like(mag)
    rows=max(1,131072//mag.shape[1])
    for top in range(0,len(mag),rows):
        iy,ix=np.nonzero(possible[top:top+rows])
        if not len(iy):continue
        iy+=top
        Y,X=iy.astype(np.float32),ix.astype(np.float32)
        vy,vx=ny[iy,ix],nx[iy,ix]
        def sample(v,d):
            return nd.map_coordinates(v,[Y+d*vy,X+d*vx],order=1,mode='nearest')
        center=mag[iy,ix]
        peak=(center>=sample(mag,1.07))&(center>=sample(mag,-1.07))
        if not peak.any():continue
        Y,X,vy,vx=Y[peak],X[peak],vy[peak],vx[peak]
        contrast[iy[peak],ix[peak]]=np.sqrt(sum((sample(ch,offset)-sample(ch,-offset))**2 for ch in channels))
    return contrast


def _clear_of_boundary(mask, radius):
    # Only the threshold is needed here. For short distances a disk
    # erosion tests the same pixel centres without building a full EDT.
    # All-foreground arrays use SciPy's special virtual background.
    if radius>=4 or mask.all():
        return pixel_distances(mask)>radius
    r=math.floor(radius)
    y,x=np.ogrid[-r:r+1,-r:r+1]
    disk=np.sqrt(x*x+y*y)<=radius
    return nd.binary_erosion(mask,structure=disk,border_value=1)


def color_curves(rgb,alpha,spacing,hair,skin,sensitivity=1.):
    H,W=alpha.shape;factor=min(1.,1100/max(H,W));size=(max(1,round(W*factor)),max(1,round(H*factor)))
    if min(size)<4:return []
    if factor<1:
        rgb=np.asarray(Image.fromarray(rgb).resize(size,Image.Resampling.BILINEAR));alpha=np.asarray(Image.fromarray(alpha).resize(size,Image.Resampling.BILINEAR))
    zoom=np.array([W/size[0],H/size[1]])
    # Colour differences are measured across the local normal. Use all RGB
    # channels so a hue boundary with similar luminance can survive.
    a=alpha.astype(np.float32)/255
    if np.max(a)<.032:return []
    scale=max(.82,min(2.3,.085*spacing*factor))
    sm=nd.gaussian_filter(a,scale)
    weight=np.maximum(sm,.0001)
    channels=[nd.gaussian_filter(ch.astype(np.float32)*a,scale)/weight for ch in rgb.transpose(2,0,1)]
    channels.append(sm*110)
    del weight,sm
    offset=np.clip(spacing*factor*.17,1.35,3.75)
    # A bilinear sample only sees the pixels within ceil(offset). Where
    # every channel is constant over that square, contrast is exactly zero.
    changed=np.zeros(a.shape,bool)
    for ch in channels:
        changed[1:] |= ch[1:]!=ch[:-1]
        changed[:,1:] |= ch[:,1:]!=ch[:,:-1]
    if not changed.any():return []
    possible=nd.maximum_filter(changed,size=2*math.ceil(offset)+1)
    possible &= _clear_of_boundary(a>max(.035,.21*a.max()),max(1.75,.14*spacing*factor))
    if not possible.any():return []
    # Accumulate the structure tensor one channel at a time instead of
    # materializing both gradients of a full H x W x 4 array.
    xx=np.zeros_like(a);yy=np.zeros_like(a);xy=np.zeros_like(a)
    del a,changed
    for ch in channels:
        dy,dx=np.gradient(ch)
        xx+=dx*dx;yy+=dy*dy;xy+=dx*dy
    ang=.5*np.arctan2(2*xy,xx-yy);nx=np.cos(ang);ny=np.sin(ang)
    mag=np.sqrt(np.maximum(0,.5*(xx+yy+np.hypot(xx-yy,2*xy))))
    del xx,yy,xy,dx,dy,ang,ch
    # Test local maxima first, then take the eight colour samples only at
    # those maxima. Keep float32 coordinates for the original subpixel fit.
    contrast=_ridge_contrast(channels,possible,mag,nx,ny,offset)
    del channels,possible
    # Change both hysteresis gates together. Flat areas keep a nonzero
    # rejection threshold even at maximum guide sensitivity.
    loose=contrast>((3.35 if hair else 4.15)/sensitivity)
    strong=(contrast>((5.5 if hair else 7.7)/sensitivity))&loose
    active=nd.binary_propagation(strong,structure=np.ones((3,3),bool),mask=loose)
    if not active.any():return []
    paths=chains(_thin(active));out=[]
    for p in paths:
        length=_arc(p)[-1]/factor
        if length<max(4,spacing*(1.45 if hair else 1.5 if not skin else 1.9)):continue
        ip=p.astype(int);score=np.median(contrast[ip[:,1],ip[:,0]])
        if skin and score<9/sensitivity and length<spacing*4:continue
        # Subpixel peak obtained from samples to either side of the ridge.
        iy,ix=ip[:,1],ip[:,0];up=mag[iy,ix];vx=nx[iy,ix];vy=ny[iy,ix]
        def val(s):return nd.map_coordinates(mag,[iy+s*vy,ix+s*vx],order=1)
        l,r=val(-1),val(1);delta=np.clip(.5*(l-r)/np.minimum(l-2*up+r,-.001),-.5,.5)
        fitted=(p+delta[:,None]*np.c_[vx,vy])*zoom
        if len(fitted)>5:fitted=nd.gaussian_filter1d(fitted,.85,axis=0,mode='nearest')
        out.append((float(length*np.sqrt(score)),fitted))
    out.sort(key=lambda v:-v[0])
    return [p for _,p in out[:600]]


class _Graph:
    def __init__(self):
        self.points=[]
        self.ids={}
        self.edges={}

    def point(self,p):
        key=(round(float(p[0]),4),round(float(p[1]),4))
        if key not in self.ids:
            self.ids[key]=len(self.points)
            self.points.append(key)
        return self.ids[key]

    def line(self, pts, role, close=True):
        ids=[self.point(p) for p in pts]
        for u,v in zip(ids, ids[1:]+(ids[:1] if close else [])):
            if u!=v:
                self.edges.setdefault(tuple(sorted((u,v))),role)


def _tiny(g,a,box,rows):
    """Independently wrap small beads so empty space between them remains open."""
    y,x=box
    w,h=x.stop-x.start,y.stop-y.start
    c=np.array([x.start+.5*w,y.start+.5*h])
    r=np.array([w,h])*.5
    if max(w,h)==1:
        g.line(c+1.2*np.array([[0.,-1.],[.866,.5],[-.866,.5]]),1)
        return
    if min(w,h)<=2:
        g.line(c+(r+.25)*np.array([[1,1],[-1,1],[-1,-1],[1,-1]]),1)
        g.point(c)
        return
    v=np.array([[1,.50],[.50,1],[-.50,1],[-1,.50],[-1,-.50],[-.50,-1],[.50,-1],[1,-.50]])
    # The corner diagonal is moved out just enough to enclose every antialias sample.
    ext=r+.47
    iy,ix=np.where(a)
    d=np.abs(np.c_[ix+.5,iy+.5]-r)+.51
    k=np.clip((d/ext).sum(1).max()-1,.42,.94)
    v[np.abs(v)==.50]=np.copysign(k,v[np.abs(v)==.50])
    g.line(c+ext*v,1)
    # Irregular specks can have a transparent centre or a notch through
    # the old fixed diamond. Keep only a ring the component can support.
    origin=np.array([x.start,y.start])
    if min(w,h)>=5:
        t=np.arange(4)*np.pi*.5
        radial=np.c_[np.cos(t),np.sin(t)]*r
        for fraction in (.62,.45,.33):
            rail=r+radial*fraction
            if not inkrail.spill(a,rail,np.roll(rail,-1,axis=0)).any():
                g.line(rail+origin,2)
                if rows==2 or not a[h//2,w//2]:return
                break
        else:
            reach=nd.distance_transform_edt(np.pad(a,1))[1:-1,1:-1]
            py,px=np.unravel_index(reach.argmax(),a.shape)
            centre=np.array([px+.5,py+.5])
            radius=reach[py,px]-.8
            if radius>=1.:
                rail=centre+np.c_[np.cos(t),np.sin(t)]*radius
                if not inkrail.spill(a,rail,np.roll(rail,-1,axis=0)).any():
                    g.line(rail+origin,2)
                    if rows==2:return
            c=origin+centre
    elif not a[h//2,w//2]:
        j=np.argmin((ix+.5-r[0])**2+(iy+.5-r[1])**2)
        c=origin+[ix[j]+.5,iy[j]+.5]
    g.point(c)


def _add_interior(g, rgba, sd, pad, pitch, gap, kind, detail, rows,
                  sensitivity=1., fill_spacing=1., texture_weight=1., fill_blank=True):
    h,w=rgba.shape[:2]
    skin=kind=='skin'
    hair=kind=='hair'
    alpha=rgba[:,:,3]
    body=kind=='body'
    edge_inset = (gap if rows==3 else 0)+min(1.2,pitch*.1)
    guide_step = pitch*(1.17 if hair else 1.36 if body else 1.04)/math.sqrt(detail)
    if texture_weight>0:
        guide_step/=math.sqrt(texture_weight)
    threshold = edge_inset+.26*pitch
    active=np.asarray(g.points)
    guide_paths = color_curves(rgba[:,:,:3],alpha,guide_step,hair,skin,sensitivity) if detail>0.02 and texture_weight>0. else []
    ref=cKDTree(active)
    guides=[]
    # Measure clearance to segments too. A midpoint beside a long rail
    # can be far from both endpoints but still make a near-zero face.
    if guide_paths and g.edges:
        guided=np.array(list(g.edges))[np.asarray(list(g.edges.values()))!=1]
        if len(guided):
            guides.extend(_band_samples(active,guided,max(.5,.19*pitch)))
    near=cKDTree(guides) if guides else None
    for line in guide_paths:
        ix,iy=np.floor(line).astype(int).T
        ok=sd[np.clip(iy,0,h-1)+pad,np.clip(ix,0,w-1)+pad]>threshold
        lo=np.flatnonzero(ok&~np.r_[False,ok[:-1]])
        hi=1+np.flatnonzero(ok&~np.r_[ok[1:],False])
        for u,v in zip(lo,hi):
            f=line[u:v]
            if len(f)<3:
                continue
            s=_arc(f)
            if s[-1]<.80*guide_step:
                continue
            n=max(1,int(round(s[-1]/guide_step)))
            q=_interp(s,f,np.linspace(0,s[-1],n+1))
            allow=ref.query(q)[0] > min(.43*pitch,.49*guide_step)
            if near is not None:
                allow &= near.query(q)[0] > min(.24*pitch,.27*guide_step)
            # Avoid doubling back along closed loops or branched ridges.
            # Reject returns to any earlier station, including the start
            # of the same colour ridge. A narrow highlight has two sides.
            near_pairs=cKDTree(q).query_pairs(min(.45*pitch,.53*guide_step),output_type='ndarray')
            if len(near_pairs):
                earlier,later=near_pairs.T
                allow[later[allow[earlier]]]=False
            last=None
            for j,pt in enumerate(q):
                if last is not None and np.linalg.norm(pt-last)<.43*guide_step:
                    allow[j]=False
                if allow[j]:
                    last=pt
            starts=np.flatnonzero(allow&~np.r_[False,allow[:-1]])
            ends=1+np.flatnonzero(allow&~np.r_[allow[1:],False])
            changed=False
            for a,b in zip(starts,ends):
                if b-a>=2:
                    line=q[a:b]
                    samples=line[:-1,None]+np.arange(.125,1.,.125)[None,:,None]*np.diff(line,axis=0)[:,None]
                    space=min(.23*pitch,.26*guide_step)
                    clear=ref.query(samples)[0].min(1)>space
                    if near is not None:
                        clear&=near.query(samples)[0].min(1)>.78*space
                    if len(line)>2:
                        d,ix=cKDTree(line).query(samples,k=3)
                        j=np.arange(len(line)-1)[:,None,None]
                        clear&=~np.any((d<space)&(ix!=j)&(ix!=j+1),axis=(1,2))
                    for j in np.flatnonzero(clear):
                        g.line(line[j:j+2],4,False)
                        guides.extend(samples[j])
                        changed=True
            if changed:
                ref=cKDTree(g.points)
                near=cKDTree(guides)
    # Keep all accepted colour ridges, but skip both the skin transition
    # ring and the staggered support lattice in texture-only mode.
    if not fill_blank:
        return
    stride=pitch*(2.5 if body else 1.55 if hair else 1.65)/math.sqrt(detail)
    if skin:
        stride = max(stride, min(w,h)/max(2.,2.6*math.sqrt(detail)))
        # A sparse transition ring carries the dense jaw contour into a
        # mostly empty patch without creating long fans of skinny faces.
        if min(w,h)>11*pitch:
            for line in _rings(sd, edge_inset + 2.65*pitch):
                length=_arc(_closed(line))[-1]
                if length<5*pitch:
                    continue
                n=max(5,int(round(length/(3.3*pitch))))
                loop=_closed(_smooth_loop(line-pad,2*pitch))
                s=_arc(loop)
                pts=_interp(s,loop,s[-1]*(np.arange(n)+.5)/n)
                for p in pts[ref.query(pts)[0]>pitch*1.45]:
                    g.point(p)
            ref=cKDTree(g.points)
    elif not guide_paths:
        stride=max(stride*1.15,min(w,h)*.14/math.sqrt(detail))
    flat=False
    if not skin and not guide_paths:
        # Ignore the coloured outline and antialias fringe. A thin component
        # without a measurable interior still follows the ordinary rules.
        core=sd[pad:pad+h,pad:pad+w]>edge_inset+.5*pitch
        colors=rgba[:,:,:3][core]
        if len(colors)>=32:
            lo,hi=np.percentile(colors[::max(1,len(colors)//8192)],[5,95],axis=0)
            flat=np.max(hi-lo)<=12
            if flat:
                stride=max(stride*1.55,3.15*pitch/math.sqrt(detail))
    # Keep the regular lattice for broad, uninterrupted areas.
    stride *= fill_spacing
    first_support=len(g.points)
    dx,dy=stride, stride*math.sqrt(.75)
    ys=np.arange(.5,h,dy)
    ys += (h-ys[-1]-.5)/2
    # A large stride on plain paint may leave both outside rows too
    # near the rail. Centre complete rows instead of clipping both ends.
    centered=flat and min(w,h)>=8*pitch and dx>.5*min(w,h)
    if centered and len(ys)>1 and ys[0]<edge_inset+1.45*pitch:
        ys=ys[:-1]+dy*.5
    for j,y in enumerate(ys):
        xs=np.arange(.5+(j%2)*dx*.5,w,dx)
        if centered and w<2*dx:
            xs=w/2+np.array([-.42,.42])*dx if w>=1.30*dx else np.array([w/2])
        if len(xs):
            xs=xs[sd[int(y)+pad,xs.astype(int)+pad]>edge_inset+pitch*.43]
            p=np.c_[xs,np.full(len(xs),y)]
            for pt in p[ref.query(p)[0]>min(stride*.63,pitch*(2.5 if skin else 1.35))]:
                g.point(pt)
    # A narrow pocket between guides can fall entirely between lattice
    # stations. A very sparse fill still needs a transition at the border.
    if not skin and (guide_paths or len(g.points)==first_support):
        _fill_gaps(g,alpha,sd,pad,pitch,edge_inset,stride,ref,near,first_support)
    elif not skin and stride>3.4*pitch*fill_spacing:
        # A wide flat area has a much sparser lattice than its boundary.
        # Bridge the jump only where a run of short edges would fan out.
        step=pitch*fill_spacing/max(.25,min(1.,math.sqrt(detail)))
        existing=cKDTree(g.points)
        separation=(1.45 if flat else 1.6)*step
        candidates=[]
        for line in _rings(sd,edge_inset+2.15*step):
            if _arc(_closed(line))[-1]<6*step:continue
            loop=_closed(_smooth_loop(line-pad,step))
            s=_arc(loop)
            pts=_interp(s,loop,np.arange(0.,s[-1]-1.3*step,(2.25 if flat else 2.55)*step))
            for p in pts[existing.query(pts)[0]>separation]:
                x,y=np.floor(p).astype(int)
                if 0<=x<w and 0<=y<h and alpha[y,x] and sd[y+pad,x+pad]>edge_inset+step:
                    candidates.append(p)
        if candidates:
            nearby=cKDTree(candidates)
            available=np.ones(len(candidates),bool)
            for i,p in enumerate(candidates):
                if available[i]:
                    g.point(p)
                    available[nearby.query_ball_point(p,separation)]=False


def _fill_gaps(g,alpha,sd,pad,pitch,inset,stride,ref,near,first_support):
    """Find the widest unserved pockets, keeping the user's fill spacing."""
    h,w=alpha.shape
    # Probe inside painted pixels, bounding the work on large canvases.
    step=max(1,round(min(.19*pitch,.1*stride)),math.ceil(math.sqrt(h*w/262144)))
    sy,sx=np.ogrid[step//2:h:step,step//2:w:step]
    valid=(sd[sy+pad,sx+pad]>inset+.43*pitch)&(alpha[sy,sx]>0)
    y,x=np.nonzero(valid)
    if not len(y):
        return
    p=np.c_[sx[0,x],sy[y,0]]+.5
    # A long protected edge counts even when its endpoints are far away.
    if near is None and g.edges:
        samples=_band_samples(np.asarray(g.points),np.asarray(list(g.edges)),max(.5,.19*pitch))
        near=cKDTree(samples)
    # These are independent exact nearest-distance queries. Limit worker
    # creation to large probe grids and leave small layers single-threaded.
    workers=min(4,1+len(p)//32768)
    clearance=ref.query(p,workers=workers)[0]
    if near is not None:
        clearance=np.minimum(clearance,near.query(p,workers=workers)[0])
    radius=np.zeros(valid.shape)
    radius[y,x]=clearance
    # Sparse body presets use large strides. Do not dismiss a valid
    # pocket just because it only has room for a single support.
    peak=(clearance==nd.maximum_filter(radius,3)[y,x])&(clearance>max(.60*pitch,.135*stride))
    if not peak.any():
        return
    p=p[peak]
    # A gap may fit a single support but not a full row. Keep sufficient
    # separation from both existing lattice points and other new supports.
    separation=.70*stride
    available=np.ones(len(p),bool)
    if len(g.points)>first_support:
        available=cKDTree(g.points[first_support:]).query(p)[0]>separation
    nearby=cKDTree(p)
    for i in np.argsort(-clearance[peak],kind='stable'):
        if available[i]:
            g.point(p[i])
            available[nearby.query_ball_point(p[i],separation)]=False


def _flat_caps(q,pitch,alpha):
    """Close a short flat between converging banks, even beside a second tip."""
    n=len(q)
    if n<6:return q
    h,w=alpha.shape
    keep=np.ones(n,bool)
    used=np.zeros(n,bool)
    d=np.linalg.norm(np.roll(q,-1,axis=0)-q,axis=1)
    for i in np.flatnonzero(d<.56*pitch):
        ids=np.array([i-1,i,i+1,i+2])%n
        if used[ids].any():continue
        left,a,b,right=q[ids]
        mid=.5*(a+b)
        direction=mid-.5*(left+right)
        length=np.linalg.norm(direction)
        if length<max(.34*pitch,1.15*d[i]):continue
        axis=direction/length
        if min((mid-left)@axis,(mid-right)@axis)<.43*length:continue
        side=np.array([-axis[1],axis[0]])
        width=(left-mid)@side
        # An ordinary short edge or a notch fails the convexity/ink tests.
        if width*((a-b)@side)<=0 or abs(width)<.71*d[i]:continue
        if abs((a-b)@axis)>.74*d[i]:continue
        x,y=np.floor(mid-np.linspace(.22,1.15,8)[:,None]*direction).astype(int).T
        ok=(x>=0)&(x<w)&(y>=0)&(y<h)
        if not np.any(alpha[y[ok],x[ok]]):continue
        apex=mid+axis*min(.30*length,.36*pitch)
        # No paint can be lost where the new apex cuts off the two corners.
        x0,y0=np.maximum(0,np.floor(q[ids].min(axis=0)).astype(int))
        x1,y1=np.minimum([w,h],np.ceil(q[ids].max(axis=0)).astype(int))
        if x0>=x1 or y0>=y1:continue
        yy,xx=np.nonzero(alpha[y0:y1,x0:x1])
        if len(xx)==0:continue
        xy=np.c_[xx+x0+.5,yy+y0+.5]
        def inside(p,r):
            v=r-p
            return width*((xy[:,0]-p[0])*v[1]-(xy[:,1]-p[1])*v[0])>=-1.e-6
        before=inside(left,a)&inside(a,b)&inside(b,right)
        if np.any(before&~(inside(left,apex)&inside(apex,right))):continue
        q[i]=apex
        keep[ids[2]]=False
        used[ids]=True
    return q[keep]


def _pointed_caps(q,pitch,alpha):
    """Replace rounded convex turnarounds with a single extended apex."""
    if len(q)<9:return q
    s=_arc(_closed(q))
    radius=min(2.2*pitch,s[-1]*.18)
    if radius<3:return q
    left,right=[_interp(s,_closed(q),(s[:-1]+sign*radius)%s[-1])-q for sign in (-1,1)]
    u,v=[x/np.maximum(1.e-6,np.linalg.norm(x,axis=1)[:,None]) for x in (left,right)]
    score=(u*v).sum(1)
    keep=np.ones(len(q),bool)
    blocked=np.zeros(len(q),bool)
    h,w=alpha.shape
    for i in np.argsort(-score,kind='stable'):
        if score[i]<.32:break
        if blocked[i]:continue
        axis=-(u[i]+v[i])
        axis/=np.linalg.norm(axis)
        # The two flanks must enclose actual paint, not a thin notch.
        x,y=np.floor(q[i]-.75*radius*axis).astype(int)
        if not (0<=x<w and 0<=y<h and alpha[y,x]):continue
        arc=abs(s[:-1]-s[i])
        arc=np.minimum(arc,s[-1]-arc)
        cap=arc<.90*pitch
        if (cap&blocked).any():continue
        # Keep both shoulders. Only merge stations on the flat end.
        drop=cap&(((q-q[i])@axis)>-.50*pitch)
        drop[i]=False
        if keep.sum()-drop.sum()<6:continue
        keep[drop]=False
        blocked|=arc<radius
        q[i]+=(q[drop].mean(0)-q[i])*.5 if drop.any() else 0.
        q[i]+=axis*min(.65*pitch,.46*radius)
    return q[keep]


def _shared_tips(q,pitch,alpha,g):
    """Join staggered, nearly coincident banks along a long tapered end."""
    n=len(q)
    if n<12:return q
    u=np.roll(q,1,0)-q
    v=np.roll(q,-1,0)-q
    angle=np.sum(u*v,axis=1)/np.maximum(1.e-7,np.linalg.norm(u,axis=1)*np.linalg.norm(v,axis=1))
    keep=np.ones(n,bool)
    for j in np.flatnonzero(angle>.60):
        ids=(j+np.arange(-min(12,n//3),min(12,n//3)+1))%n
        half=len(ids)//2
        if not keep[ids].all():continue
        a,b=q[ids[half::-1]],q[ids[half:]]
        sa,sb=_arc(a),_arc(b)
        spacing=min(.70*pitch,25.)
        t=np.arange(0.,min(sa[-1],sb[-1]),spacing)
        if len(t)<3:continue
        left=_interp(sa,a,t)
        right=_interp(sb,b,t)
        # Collapse only a fully painted return. Contacts across a
        # transparent notch must never be joined into a false spine.
        narrow=np.linalg.norm(left-right,axis=1)<min(.33*pitch,13.)
        narrow&=~inkrail.spill(alpha,left,right)
        count=np.logical_and.accumulate(narrow).sum()
        if count<3:continue
        path=(left[:count]+right[:count])*.5
        end=t[count-1]+.38*spacing
        la,lb=np.searchsorted(sa,end),np.searchsorted(sb,end)
        if la>=len(sa) or lb>=len(sb):continue
        trail=np.vstack([path,a[la],b[lb]])
        starts=np.vstack([path[:-1],path[-1],path[-1]])
        if inkrail.spill(alpha,starts,trail[1:]).any():continue
        g.line(path,2,False)
        keep[ids[half-la+1:half+lb]]=False
        keep[j]=True
        q[j]=path[-1]
    return q[keep]


def _band_samples(points,segments,stride):
    links=points[segments]
    n=np.maximum(1,np.ceil(np.linalg.norm(links[:,1]-links[:,0],axis=1)/stride).astype(int))
    i=np.repeat(np.arange(len(n)),n)
    u=((np.arange(len(i))-np.repeat(np.cumsum(n)-n,n)+.5)/n[i])[:,None]
    return links[i,0]*(1-u)+links[i,1]*u


def _join_tapers(q,pitch,alpha,g):
    """Where the two sides of a taper meet, retain a single short spine.

    Only merge a local return, never distant banks across a transparent
    channel. Both adjacent chords and the new tip are checked on the
    full-resolution image before replacing a section of the loop.
    """
    clearance=min(.35*pitch,max(4.2,min(11.,.25*pitch)))
    if len(q)<6:return q
    # Longest turnarounds first, so that a nested pair cannot leave
    # behind two overlapping spines at the same end.
    pairs=cKDTree(q).query_pairs(clearance,output_type='ndarray')
    if not len(pairs):return q
    n=len(q)
    span=pairs[:,1]-pairs[:,0]
    seq=np.argsort(-np.minimum(span,n-span))
    keep=np.ones(n,bool)
    fixed=np.zeros(n,bool)
    for a,b in pairs[seq]:
        if b-a>n//2:a,b=b,a+n
        if b-a>12 or b-a>=n-3 or not keep[a] or not keep[b%n]:continue
        ids=np.arange(a,b+1)%n
        if not keep[ids].all() or fixed[ids].any():continue
        start=q[a];end=q[b%n]
        u=(a-1)%n;v=(b+1)%n
        if not keep[u] or not keep[v]:continue
        if b-a==1 and np.linalg.norm(start-end)>min(2.7,.25*pitch):continue
        base=.5*(start+end)
        line=q[ids]
        dist=np.linalg.norm(line-base,axis=1)
        j=dist.argmax()
        tip=line[j]
        if dist[j]>1.85*pitch:continue
        if dist[j]>clearance:
            d=(tip-base)/dist[j]
            side=(line-base)@np.array([-d[1],d[0]])
            if np.abs(side).max()>.8*clearance:continue
        left=np.array([q[u],q[v],tip])
        if inkrail.spill(alpha,left,np.broadcast_to(base,(3,2))).any():continue
        if dist[j]>.52*min(pitch,19.):
            g.line([base,tip],2,False)
        q[a]=base
        keep[ids[1:]]=False
        fixed[a]=True
    return q[keep]


def _thread_spines(g,alpha,mask,pitch,reach):
    """A multi-branch line drawing cannot use two independent inset loops."""
    step=min(pitch,max(8.,reach*1.42)+.19*pitch)
    # Retain the shared centre of a thin branch, with the existing outside
    # contours forming the other two rows. Split at junctions and gaps.
    paths=chains(_thin(mask,round(reach)+3))
    used=[]
    for path in sorted(paths,key=len,reverse=True):
        if len(path)<.45*step:continue
        closed=np.array_equal(path[0],path[-1])
        smooth=nd.gaussian_filter1d(path,min(1.8,step*.15),axis=0,
                                   mode='wrap' if closed else 'nearest')
        if closed:smooth[-1]=smooth[0]
        arc=_arc(smooth)
        length=arc[-1]
        if length<.68*step:continue
        n=max(4 if closed else 1,int(round(length/step)))
        q=_interp(arc,smooth,np.linspace(0,length,n+1))
        # Skeleton junctions may leave the two endpoints of a loop a
        # pixel apart. Close only a true painted return, not a small gap.
        if n>=4 and not closed and np.linalg.norm(q[0]-q[-1])<.35*step:
            joint=(q[0]+q[-1])*.5
            if not inkrail.spill(alpha,q[[1,-2]],np.array([joint,joint])).any():
                q[0]=q[-1]=joint
        gap=inkrail.spill(alpha,q[:-1],q[1:])
        if gap.any():
            pos=np.linspace(0,length,n+1)
            extra=(pos[:-1]+pos[1:])[gap]*.5
            q=_interp(arc,smooth,np.sort(np.r_[pos,extra]))
            gap=inkrail.spill(alpha,q[:-1],q[1:])
        if used:
            near=cKDTree(used).query(q)[0]<.37*step
            gap|=near[:-1]|near[1:]
        gap|=np.linalg.norm(np.diff(q,axis=0),axis=1)<.27*step
        for i in np.flatnonzero(~gap):
            g.line(q[i:i+2],2,False)
        if not gap.all():
            used.extend(q[np.r_[~gap,False]|np.r_[False,~gap]])


def _merge_close_banks(g,alpha,pitch):
    """Share a spine where paired contact vertices almost coincide.

    Keep junctions and immediate neighbours. Check every replacement
    chord, including the crossing between both banks, on actual ink.
    """
    rim=np.array([pair for pair,role in g.edges.items() if role==2])
    if len(rim)<4:return
    q=np.array(g.points)
    idx,count=np.unique(rim,return_counts=True)
    idx=idx[count==2]
    pairs=idx[cKDTree(q[idx]).query_pairs(min(.30*pitch,3.6),output_type='ndarray')]
    if not len(pairs):return
    adj={}
    for a,b in rim:
        adj.setdefault(a,[]).append(b)
        adj.setdefault(b,[]).append(a)
    merged=set()
    for i,j in pairs:
        if i in merged or j in merged or j in adj[i]:continue
        around=q[adj[i]+adj[j]]
        mid=.5*(q[i]+q[j])
        if np.linalg.norm(q[i]-q[j])>.40*np.min(np.linalg.norm(around-mid,axis=1)):continue
        ends=np.vstack([around,q[[i,j]]])
        if inkrail.spill(alpha,np.broadcast_to(mid,ends.shape),ends).any():continue
        q[i]=q[j]=mid
        merged.update([i,j])
    if merged:
        new=_Graph()
        ids=[new.point(p) for p in q]
        for (a,b),role in g.edges.items():
            if ids[a]!=ids[b]:
                new.edges[tuple(sorted((ids[a],ids[b])))]=role
        g.points,g.ids,g.edges=new.points,new.ids,new.edges


def _fringe_mask(a,lab,objects,step):
    # A detached antialias fleck can pull a single station out of line.
    # Do not throw the pixel away. Give the nearby bank enough clearance
    # over several steps and still test the original image at the end.
    if len(objects)<2 or len(objects)>512:return None
    sizes=np.bincount(lab.ravel())[1:]
    if sizes.max()<240:return None
    small=np.flatnonzero(sizes<=min(.003*sizes.max(),.28*step*step))
    if not len(small):return None
    limit=.25*float(a.max())
    tiny=[i+1 for i in small if max(s.stop-s.start for s in objects[i])<=step
          and a[objects[i]][lab[objects[i]]==i+1].max()<=limit]
    if not tiny:return None
    dust=np.isin(lab,tiny)
    dist=pixel_distances((a==0)|dust)
    near=[v for v in tiny if dist[objects[v-1]][lab[objects[v-1]]==v].max()<=1.28*step]
    if not near or len(near)>64:return None
    return near,dist


def _spread_clearance(field,ext,extra,lab,objects,step,pad):
    if extra is None:return field
    near,dist=extra
    for idx in near:
        ys,xs=objects[idx-1]
        yy,xx=np.nonzero(lab[ys,xs]==idx)
        yy+=ys.start
        xx+=xs.start
        margin=float(dist[yy,xx].max())+max(2.,.13*step)
        x,y=np.mean(xx)+pad,np.mean(yy)+pad
        width=max(3.4*step if margin<.95*step else 1.5*step,float(np.ptp(xx)+np.ptp(yy)))
        x0,y0=max(0,int(x-2*width)),max(0,int(y-2*width))
        x1,y1=min(field.shape[1],int(x+2*width+1)),min(field.shape[0],int(y+2*width+1))
        vy,vx=np.ogrid[y0:y1,x0:x1]
        offset=margin*np.exp(-.5*((vx-x)**2+(vy-y)**2)/width**2)
        block=field[y0:y1,x0:x1]
        np.maximum(block,offset+ext[y0:y1,x0:x1],out=block)
    return field


def _taper_banks(q,pitch,alpha):
    """Give overextended tips a short, graded pair of shoulder edges."""
    if len(q)<8:return q
    d=np.linalg.norm(np.roll(q,-1,0)-q,axis=1)
    typical=np.clip(np.median(d),.55*pitch,pitch*1.1)
    out=[]
    for i,u in enumerate(q):
        prev,nxt=q[i-1],q[(i+1)%len(q)]
        if min(d[i-1],d[i])<1.42*typical:
            out.append(u)
            continue
        axis=u-(prev+nxt)*.5
        length=np.linalg.norm(axis)
        if length<1.25*typical or np.linalg.norm(nxt-prev)>1.45*length:
            out.append(u)
            continue
        axis/=length
        lo=np.maximum(np.floor(np.minimum(np.minimum(prev,nxt),u)-1).astype(int),0)
        hi=np.ceil(np.maximum(np.maximum(prev,nxt),u)+1).astype(int)
        y,x=np.nonzero(alpha[lo[1]:hi[1],lo[0]:hi[0]])
        if not len(x):
            out.append(u)
            continue
        samples=np.c_[x,y]+lo+.5-u
        axial=samples@axis
        across=samples@np.array([-axis[1],axis[0]])
        nearest=np.max(axial[np.abs(across)<.43*typical],initial=-np.inf)
        if not np.isfinite(nearest) or nearest<-.75*length:
            out.append(u)
            continue
        retreat=min(.31*typical,max(0.,-nearest-.235*typical))
        tip=u-retreat*axis
        for right,bank in enumerate((prev,nxt)):
            pt=tip+.45*(bank-tip)
            normal=bank-u
            normal=normal-axis*(normal@axis)
            pt+=.105*normal
            if right:out.append(tip)
            out.append(pt)
    return np.array(out)


def _load_distance_kernel(library=Path(__file__).resolve().with_name('_distance.dll')):
    # The Windows build places the DLL beside this module. A source checkout
    # without the accelerator continues to use the SciPy implementation.
    import ctypes
    if not library.is_file():
        return None
    try:
        fn=ctypes.CDLL(str(library)).distance_squared
    except (OSError,AttributeError):
        return None
    fn.argtypes=[np.ctypeslib.ndpointer(np.bool_,ndim=2,flags='C_CONTIGUOUS'),
                 ctypes.c_int,ctypes.c_int,
                 np.ctypeslib.ndpointer(np.int32,ndim=2,flags='C_CONTIGUOUS'),
                 np.ctypeslib.ndpointer(np.int32,ndim=1,flags='C_CONTIGUOUS')]
    fn.restype=None
    return fn


_distance_kernel=_load_distance_kernel()


def _sqrt_distances(squared,dtype):
    # Reuse the int32 storage for float32. Chunk the conversion to avoid
    # a full float64 temporary when NumPy detects overlapping buffers.
    out=squared.view(np.float32) if dtype==np.float32 else np.empty(squared.shape,dtype)
    for start in range(0,len(squared),128):
        rows=slice(start,start+128)
        np.sqrt(squared[rows],dtype=np.float64,out=out[rows])
    return out


def pixel_distances(mask,dtype=np.float64):
    """Euclidean pixel distances without two dense coordinate grids."""
    h,w=mask.shape
    if h*h+w*w>np.iinfo(np.int32).max:
        return nd.distance_transform_edt(mask).astype(dtype,copy=False)
    if _distance_kernel is not None and h and w and mask.dtype==np.bool_:
        squared=np.empty((h,w),np.int32)
        _distance_kernel(np.ascontiguousarray(mask),h,w,squared,np.empty(4*w,np.int32))
        return _sqrt_distances(squared,dtype)
    y,x=nd.distance_transform_edt(mask,return_distances=False,return_indices=True)
    y-=np.arange(h,dtype=np.int32)[:,None]
    x-=np.arange(w,dtype=np.int32)
    y*=y
    x*=x
    y+=x
    del x
    return _sqrt_distances(y,dtype)


def _distance32(mask):
    return pixel_distances(mask,np.float32)


def _smooth_field(field,sigma,output=None):
    """Same two Gaussian passes as ndimage, parallel over independent lines."""
    if field.size<4*1024*1024:
        return nd.gaussian_filter(field,sigma,output=output)
    from concurrent.futures import ThreadPoolExecutor
    if output is None:
        output=np.empty_like(field)
    with ThreadPoolExecutor(max_workers=4) as pool:
        for axis in (0,1):
            # Never split a line along its filter axis. Keep the float32
            # intermediate and wait for every column before filtering rows.
            chunks=np.array_split(field,4,axis=1-axis)
            targets=np.array_split(output,4,axis=1-axis)
            jobs=[pool.submit(nd.gaussian_filter1d,src,sigma,axis=axis,output=dst)
                  for src,dst in zip(chunks,targets)]
            for job in jobs:
                job.result()
            field=output
    return output


def _contour_graph(rgba, step, rows, kind, detail, *, edge_spacing=1.,
                   edge_gap=1., smoothing=1., sensitivity=1., fill_spacing=1.,
                   texture_weight=1., contact_offset=1., outer_distance=0., inner_distance=0.,
                   fill_blank=True, interior_step=None, back_stride=1.):
    h,w=rgba.shape[:2]
    interior_step=step if interior_step is None else interior_step
    a=rgba[:,:,3]
    g=_Graph()
    support=a>0
    lab,n=nd.label(support,np.ones((3,3),bool))
    objects=nd.find_objects(lab)
    if not objects:
        raise ValueError('图层全部透明')
    if max(max(s.stop-s.start for s in box) for box in objects)<=12:
        for j,box in enumerate(objects):
            _tiny(g,lab[box]==j+1,box,rows)
        return g
    # Fields are measured from the ink edge. The outer clearance includes low-
    # opacity antialias samples which would vanish at the ink threshold.
    gap=max(1.8,.44*step*edge_gap)
    pad=int(math.ceil(max(gap+step*.36,outer_distance)+5))
    fringe=_fringe_mask(a,lab,objects,step)
    silhouette=a
    if fringe is not None:
        silhouette=np.where(np.isin(lab,fringe[0]),0,a)
    # An isolated large component needs neither fringe nor island lookups.
    if len(objects)==1 and np.prod([s.stop-s.start for s in objects[0]])>step**2*3:
        lab=None
    A=np.pad(silhouette,pad)
    # A global cutoff cuts across the middle of fading locks. Compare
    # with nearby paint while keeping the original support for coverage.
    local=nd.maximum_filter(silhouette,size=11)
    peak=float(a.max())
    # Both inputs are bytes. Evaluate the same float64 expression once per
    # pair of alpha values, without two image-sized float64 temporaries.
    levels=np.arange(256,dtype=np.uint8)
    table=np.rint(255.*levels[:,None]/np.maximum(levels,.18*peak)).astype(np.uint8)
    tone=table[silhouette,local]
    del local,silhouette
    relative=np.pad(tone,pad)
    sm=relative.astype(np.float32)
    _smooth_field(sm,np.clip(.056*step,.48,1.4),output=sm)
    core=sm>.45*sm.max()
    # The ink cutoff, blurred core and nontransparent mask often agree on
    # crisp artwork. Reuse a transform only for identical pixel masks.
    solid=relative>=115
    del sm,relative
    ink=_distance32(solid)
    reach=float(ink.max())
    gap=min(gap,max(1.8,.43*reach))
    inside=ink if np.array_equal(solid,core) else _distance32(core)
    del solid
    exterior=_distance32(~core)
    sd=np.subtract(inside,exterior,out=None if inside is ink else inside)
    del inside
    _smooth_field(sd,np.clip(.10*step,.6,3.4),output=sd)
    outside=min(.35*step*edge_gap,max(2.35,.43*reach))
    if reach<=3.1:
        outside=max(outside,min(4.35,.32*step*edge_gap))
    # Manual distances are in the layer's original pixel frame. The
    # outside loop may not pass through a visible alpha fringe.
    if outer_distance>0:
        # An explicit offset is limited on a small feature to keep an
        # isolated outside band from swallowing the opposite bank.
        outer_distance=min(outer_distance,max(reach,1.38*step,6.))
        outside=max(2.,outer_distance)
    safety=min(max(.24*step,2.35),4.) if outer_distance>0 else outside
    # Blur much less than the margin. A blur wider than an isolated
    # stroke can erase its outside loop and force pixel-centre repairs.
    if not np.array_equal(core,A>0):
        del exterior
        exterior=_distance32(A==0)
    core_count=np.count_nonzero(core)
    del core
    _smooth_field(exterior,min(.10*step,.30*safety,3.4),output=exterior)
    ext=np.negative(exterior,out=exterior)
    del exterior
    outer=sd+gap
    outer-=.55
    np.maximum(outer,ext+max(2.35,outside+(.6 if kind=='hair' else 0)),out=outer)
    # Constrain the contact rail using the unblurred working alpha too.
    bias=1.50
    if reach<step*.60:
        np.maximum(sd,ink-.5,out=sd,where=ink>0)
    contact_offset=min(contact_offset,max(1.,.34*reach))
    # Round away unsupported whiskers on the contact path only. The
    # outer path still encloses every source texel. Bound the opening
    # by the available half-width so thin ribbons remain represented.
    pitch=max(2.,step*edge_spacing)
    # Coarsen long straight sections only. Keep the old tip clearance and
    # spine spacing as the two banks meet at the end of a lock.
    tip_pitch=pitch/back_stride
    thread=(reach<=3.1 or (reach<=4.3 and reach<.38*pitch) or (reach<.74*pitch and
            np.count_nonzero(ink>.204*pitch)<.22*np.count_nonzero(ink)))
    radius=min(.235*pitch,.62*reach,2.55 if kind in ('hair','face') else 15.)
    if radius>2.6:
        setback=_distance32(ink<radius)
        _smooth_field(setback,.85,output=setback)
        np.subtract(bias+radius-1.05,setback,out=setback)
    contact=_smooth_field(ink,.56)
    if radius>2.6:
        np.minimum(contact,setback,out=contact)
        del setback
    min_length=max(3,min(step,reach*1.5)*1.35)
    def hole_at_top(line,field):
        top=line[np.argmin(line[:,1])]
        above,below=inkrail._value(field,top+np.array([[0.,-.45],[0.,.45]]))
        return above>below

    def contact_curves():
        # Fit first so explicit outside gaps still use the actual ink depth.
        # Place vertices only after the outside chords have been finalised.
        sigma=min(2.5 if kind in ('hair','face') else 4.8,max(1.25,.17*pitch))*smoothing
        for line in _rings(contact,bias):
            ln=_arc(_closed(line))[-1]
            if ln<min_length or (ln<4.4*pitch and hole_at_top(line,contact)):
                continue
            loop=_smooth_loop(line,min(step,7.5),smoothing,ink=ink,bias=bias)
            loop=inkrail.fit_paint(loop,rgba,pad,ink,255.,contact_offset,alpha=tone)
            fair=nd.gaussian_filter1d(loop,sigma,axis=0,mode='wrap')
            yield inkrail.smooth_inside(loop,fair,ink,bias)

    offsets=[]
    specs=[(1,outer,0.,.5)]
    if thread:
        # Both banks of a thin branching stroke share one spine. Fit the
        # banks to it, since separate inward projections would duplicate it.
        _thread_spines(g,a,tone>62,pitch,reach)
    else:
        fitted=contact_curves()
        specs.append((2,contact,bias,0.))
        if rows==3:
            fitted=list(fitted)
            offsets=[inkrail._value(ink,loop) for loop in fitted]
            specs.append((3,sd,bias+gap,.5))
    if not thread and rows==3 and inner_distance>0:
        gap=min(max(1.,inner_distance),max(1.8,.78*reach))
    outer_pitch=min(pitch,max(8.,2.4*(outside+min(5.,reach))+.13*pitch)) if thread else pitch
    contacts=None
    for role,field,level,phase in specs:
        if role==1 and outer_distance>0:
            depth=np.median(np.concatenate(offsets))-.5 if offsets else 0.
            # Two rows measure from the outside of the line. With three
            # rows an explicit gap is measured from the fitted middle.
            outside=max(safety,outer_distance-depth)
            field=np.maximum(sd+outside+.5,ext+safety)
        if role==1:field=_spread_clearance(field,ext,fringe,lab,objects,step,pad)
        if role==3:_merge_close_banks(g,a,pitch)
        if role==3 and offsets:
            # Preserve room for the support row even when the contact
            # moves inward past a wide ink band at high density.
            clearance=np.percentile(np.concatenate(offsets),85)-bias
            if inner_distance>0:
                level=np.median(np.concatenate(offsets))+gap
            else:
                level+=np.clip(clearance,0.,max(.27*reach,contact_offset-1.))
            rail=[e for e,v in g.edges.items() if v==2]
            if rail:
                contacts=cKDTree(_band_samples(np.asarray(g.points),np.asarray(rail),max(.3,.25*gap)))
        bases=_bisectors(g,2 if thread else role-1,pad if role==2 else 0.)
        for line in fitted if role==2 else _rings(field,level):
            if role!=2:
                ln=_arc(_closed(line))[-1]
                if ln<(2. if role==1 else min_length):
                    continue
                hole=role==1 and ln<12*(outside+2.) and hole_at_top(line,field)
                if hole and ln<1.45*outer_pitch:
                    continue
            if role==2:
                loop=line
                tolerance=.68 if kind in ('hair','face') else np.clip(pitch*.068,.70,2.6)
                if back_stride>1.:
                    tolerance=min(1.5,.68+(back_stride-1.)*min(2.,.046*tip_pitch))
                q=_stations(loop,pitch,phase,bases=bases,ink=ink,tolerance=tolerance,
                            alpha=A,balance_hair=kind=='hair')-pad
                q=_shared_tips(q,tip_pitch,a,g)
                q=_join_tapers(q,tip_pitch,a,g)
            elif role==1 and (outer_pitch>12 or thread):
                # Keep the outer stations far enough around sharp bends to
                # avoid the dense pixel-by-pixel coverage fallback at low density.
                loop=_smooth_loop(line-pad,min(10.,step),smoothing)
                q=_stations(loop,outer_pitch,phase,bases=bases,tolerance=np.clip(.42*outside,1.,3.))
            else:
                loop=_smooth_loop(line-pad,step,smoothing)
                q=_stations(loop,pitch,phase,bases=bases)
            if role==1 and not hole and ln<12*(outside+2.):
                # An isolated speck may only support one face. A fan
                # on the exact pixel centre degenerates after UV rounding.
                x0,y0=np.maximum(0,np.floor(line.min(0)).astype(int))
                x1,y1=np.ceil(line.max(0)).astype(int)
                ys,xs=np.nonzero(A[y0:y1,x0:x1])
                if 1<=len(xs)<=3 and np.ptp(xs)<=1 and np.ptp(ys)<=1:
                    center=np.array([xs.mean()+x0,ys.mean()+y0])+.5-pad
                    radius=max(2.8,min(3.5,outside))
                    q=center+radius*np.array([[0.,-1.],[.866,.5],[-.866,.5]])
            if role==1 and not hole and (kind in ('hair','face') or thread or max(w,h)>4*min(w,h)):
                q=_pointed_caps(q,min(outer_pitch,tip_pitch),a)
                q=_flat_caps(q,min(outer_pitch,tip_pitch),a)
                q=_taper_banks(q,min(outer_pitch,tip_pitch),a)
            if role==3 and contacts is not None and len(q)>=3:
                # Leave room for the fitted rim through a taper. Retain
                # intact runs of the support loop only where they fit.
                span=np.roll(q,-1,0)-q
                count=np.maximum(2,np.ceil(np.linalg.norm(span,axis=1)/max(.3,.25*gap)).astype(int))
                i=np.repeat(np.arange(len(q)),count)
                fraction=(np.arange(len(i))-np.repeat(np.cumsum(count)-count,count))/count[i]
                distance=contacts.query(q[i]+span[i]*fraction[:,None])[0]
                clear=np.ones(len(q),bool)
                clear[i[distance<.48*gap]]=False
                if not clear.all():
                    clear&=np.roll(clear,1)|np.roll(clear,-1)
                    for j in np.flatnonzero(clear):
                        g.line([q[j],q[(j+1)%len(q)]],3,False)
                    continue
            if len(q)>=3:
                g.line(q,role)
    if rows==2 and not thread:_merge_close_banks(g,a,pitch)
    if not g.points:
        raise ValueError('未能提取轮廓')
    # Add true interior supports to micro-islands and detached pigment.
    # A few faint pixels beside a larger component already share its
    # outside loop. Do not put a vertex on each isolated pixel centre.
    del tone,contact,ink,specs,field,outer,ext,A
    adjacent=None
    if len(objects)>1:
        major=np.flatnonzero(np.bincount(lab.ravel())>max(6,.3*step**2))
        major=major[major!=0]
        if len(major):
            adjacent=nd.maximum_filter(np.isin(lab,major),size=max(3,2*int(outside+2)+1))
    supports=None
    for j,box in enumerate(objects,1):
        if fringe is not None and j in fringe[0]:continue
        if np.prod([s.stop-s.start for s in box])>step**2*3:
            continue
        iy,ix=np.where(lab[box]==j)
        if len(ix)<=3 and np.ptp(ix)<=1 and np.ptp(iy)<=1:continue
        if adjacent is not None and len(ix)<max(6,.3*step**2) and adjacent[box][iy,ix].any():
            continue
        k=np.argmax(a[box][iy,ix].astype(float)+.01*sd[iy+box[0].start+pad,ix+box[1].start+pad])
        p=np.array([ix[k]+box[1].start+.5,iy[k]+box[0].start+.5])
        if supports is None:
            existing=np.asarray(g.points)
            if g.edges:
                mids=_band_samples(existing,np.asarray(list(g.edges)),max(.4,.17*step))
                existing=np.vstack((existing,mids))
            supports=cKDTree(existing)
        if supports.query(p)[0]>.2*step and cKDTree(g.points).query(p)[0]>.2*step:
            # Keep isolated supports off the exact texel centre, which
            # otherwise changes sides of a triangle after UV rounding.
            g.point(p+[.015625,.0078125])
    # On diffuse paint the alpha fringe itself can be much wider than
    # the opaque region. Add only sparse supports in that unused expanse.
    if fill_blank and not thread and np.count_nonzero(support)>2.0*core_count:
        stride=2.4*interior_step
        tree=cKDTree(g.points)
        for j,y in enumerate(np.arange(stride*.5,h,stride*.866)):
            xs=np.arange((.25+.5*(j%2))*stride,w,stride)
            xs=xs[support[int(y),xs.astype(int)]]
            xy=np.c_[xs,np.full(len(xs),y)]
            for p in xy[tree.query(xy)[0]>1.3*interior_step]:
                g.point(p)
    del lab,support,adjacent,fringe
    _add_interior(g,rgba,sd,pad,interior_step,gap+max(0.,contact_offset-1.)*(not thread),
                  kind,detail,rows,sensitivity,fill_spacing,texture_weight,fill_blank)
    return g


def _guard_corners(q, t, alpha, boundary, protected=()):
    """Keep the outer half-pixel corners of antialiased outline samples.

    For an exposed edge only, test the adjacent source texels against its
    outward normal. Reject shifts that would invert a neighbouring face.
    """
    if len(q)<15:
        return q
    directed={tuple(sorted((u,v))):(u,v) for u,v in
              t[:,[0,1,1,2,2,0]].reshape(-1,2)}
    delta=np.zeros_like(q)
    h,w=alpha.shape
    for e in boundary:
        u,v=directed[tuple(e)]
        p,r=q[u],q[v]
        x0,y0=np.maximum(0,np.floor(np.minimum(p,r)-1).astype(int))
        x1,y1=np.minimum([w,h],np.ceil(np.maximum(p,r)+1).astype(int))
        if x1<=x0 or y1<=y0:
            continue
        length=np.linalg.norm(r-p)
        if length<2.5 or length>220:
            continue
        tangent=(r-p)/length
        nx,ny=tangent[1],-tangent[0]
        y,x=np.where(alpha[y0:y1,x0:x1]>0)
        x,y=x+x0+.5-p[0],y+y0+.5-p[1]
        run=x*tangent[0]+y*tangent[1]
        normal=x*nx+y*ny
        need=normal+.50*(abs(nx)+abs(ny))+.02
        select=(run>=-.02)&(run<=length+.02)&(normal<=.01)&(need>0)
        if select.any():
            move=need[select].max()*np.array([nx,ny])
            delta[u]+=move
            delta[v]+=move
    if len(protected):
        delta[protected]=0.
    if not np.any(delta):
        return q
    # Moving two opposite banks of a narrow gap outwards can make them
    # overlap even when every individual triangle retains its orientation.
    # Back off only the optional half-pixel extension, keeping all rails.
    from _native_mesh import _validate_intersections
    for factor in (1.,.5,.25):
        q2=q+factor*delta
        if not np.all(orient(q2,t)>.7*orient(q,t)):
            continue
        cov,pk=raster(q2,t,alpha)
        if np.all(pk) and not np.any((alpha>0)&(cov==0)):
            try:
                _validate_intersections(q2.tolist(),t.tolist())
            except ValueError:
                continue
            return q2
    return q


def _support_rim(q,t,alpha,pk,segments,markers):
    """Keep painted edge bands closed before blank-face pruning."""
    if np.all(pk):return q,pk
    outer=np.zeros(len(q),bool)
    rim=np.zeros(len(q),bool)
    outer[segments[markers==1]]=True
    rim[segments[markers==2]]=True
    # Only repair faces inside the actual protection band, never across
    # an empty channel between two outline loops. Leave the outer row fixed.
    mixed=rim & outer
    rim &= ~outer
    o=outer[t].sum(1)
    r=rim[t].sum(1)
    todo=np.flatnonzero((pk==0)&(o+r==3)&(o>0)&(r>0))
    rails={tuple(sorted(edge)) for edge in segments[markers==1]}
    mids={tuple(sorted(edge)) for edge in segments[markers==2]}
    if not len(todo):return q,pk
    h,w=alpha.shape
    q=q.copy()
    adj={}
    for j,(a,b,c) in enumerate(t):
        for k in (a,b,c):adj.setdefault(k,[]).append(j)
    adjacent={}
    for a,b in mids:
        adjacent.setdefault(a,[]).append(b)
        adjacent.setdefault(b,[]).append(a)
    for i in todo:
        tri=t[i]
        if mixed[tri].any():continue
        oc=tri[outer[tri]]
        rc=tri[rim[tri]]
        if len(oc)==2 and tuple(sorted(oc)) not in rails:continue
        if len(rc)==2 and tuple(sorted(rc)) not in mids:continue
        for k in rc:
            if pk[i]>0:break
            if outer[k]:continue
            mid=q[tri[tri!=k]].mean(0)
            ids=adj[k]
            fs=t[ids]
            pts=q[fs[fs!=k]]
            p=q[k].copy()
            radius=min(2.,.46*np.linalg.norm(pts-p,axis=1).min())
            ix,iy=np.floor(p).astype(int)
            if iy < -2 or ix < -2 or ix>w+1 or iy>h+1:continue
            y0,x0=max(0,iy-2),max(0,ix-2)
            yy,xx=np.where(alpha[y0:iy+3,x0:ix+3]>0)
            if not len(xx):continue
            samples=np.c_[xx+x0+.5,yy+y0+.5]
            v=samples-mid
            # Put the middle vertex just past a real painted sample.
            # Check every incident triangle before accepting the offset.
            candidates=samples+.08*v/np.maximum(np.linalg.norm(v,axis=1)[:,None],.1)
            dist=np.linalg.norm(candidates-p,axis=1)
            old=orient(q,fs)
            for j in dist.argsort():
                if dist[j]>radius:break
                q[k]=candidates[j]
                if np.all(orient(q,fs)>.56*old):
                    lo=np.maximum(0,np.floor(q[fs].min((0,1))).astype(int))
                    hi=np.minimum([w,h],np.ceil(q[fs].max((0,1))).astype(int))
                    points,inv=np.unique(fs.reshape(-1),return_inverse=True)
                    _,peaks=raster(q[points]-lo,inv.reshape(-1,3),alpha[lo[1]:hi[1],lo[0]:hi[0]],epsilon=1.e-10)
                    if peaks[ids.index(i)]>0 and np.all(peaks[pk[ids]>0]>0):
                        ends=q[adjacent[k]]
                        if inkrail.spill(alpha,np.broadcast_to(q[k],ends.shape),ends).any():
                            q[k]=p
                            continue
                        pk[ids]=peaks
                        break
                q[k]=p
    return q,pk


def _finish(g, a, pitch=6., *, retry_contour=False):
    tags=np.array(['','outer','rim','inner','guide','axis'])
    # A rectangular safety envelope is discarded after checking paint coverage.
    def solve(convex):
        src=dict(vertices=np.asarray(g.points,dtype=float),
                 segments=np.array(list(g.edges),np.int32).reshape(-1,2),
                 segment_markers=np.asarray(list(g.edges.values()),np.int32).reshape(-1,1))
        data=triangle.triangulate(src,'pcQ' if convex else 'pQ')
        xy=data['vertices']
        t=data.get('triangles')
        if t is None:
            return
        area=orient(xy,t)
        t=t[np.abs(area)>1e-6].copy()
        rev=orient(xy,t)<0
        t[rev]=t[rev][:,[0,2,1]]
        cov,pk=raster(xy,t,a)
        missing=(a>0)&(cov==0)
        if missing.any():
            return missing
        xy,pk=_support_rim(xy,t,a,pk,data['segments'],data['segment_markers'].reshape(-1))
        t=t[pk>0]
        used=np.unique(t)
        remap=np.full(len(xy),-1,int)
        remap[used]=np.arange(len(used))
        t=remap[t].astype(np.int32)
        xy=xy[used]
        ee,deg=edgelist(t)
        existing=set(map(tuple,ee))
        tagged={}
        for e,m in zip(data['segments'],data['segment_markers'].reshape(-1)):
            edge=tuple(sorted(remap[e]))
            if m in (1,2,3,4,5) and edge in existing:
                tagged[edge]=tags[m]
        for e in ee[deg==1]:
            tagged[tuple(e)]='outer'
        protected=[u for e,tag in tagged.items() if tag=='rim' for u in e]
        xy=_guard_corners(xy,t,a,ee[deg==1],protected)
        return xy,t,np.asarray(list(tagged),dtype=np.int32),np.array(list(tagged.values()))
    out=solve(False)
    if isinstance(out,tuple):
        return out
    if retry_contour:
        # A long chord cut across paint. Retrace before using the safety
        # envelope, which can connect a tiny tip to a distant corner.
        return None
    if out is not None:
        yy,xx=np.where(out)
        # Group coverage repairs spatially. Sampling consecutive missing
        # pixels used to leave a dense line beside isolated sharp turns.
        stride=max(2.,pitch*.55)
        cells=np.floor(np.c_[xx,yy]/stride).astype(int)
        ids=np.unique(cells,axis=0,return_index=True)[1]
        for i in ids[::max(1,math.ceil(len(ids)/180))]:
            g.point([xx[i]+.5,yy[i]+.5])
    h,w=a.shape
    for p in [(-2,-2),(w+2,-2),(w+2,h+2),(-2,h+2)]:
        g.point(p)
    out=solve(True)
    if not isinstance(out,tuple):
        raise ValueError('所选参数会漏掉图层像素，已取消')
    return out


def _sound_patch(points,old,patch,tips,dst,alpha):
    # Work in a small window. Reject a fold, a sliver, an empty face or
    # a lost painted pixel locally, without discarding fixes on other bends.
    nodes,ids=np.unique(np.asarray(patch).ravel(),return_inverse=True)
    tri=ids.reshape(-1,3)
    before=np.searchsorted(nodes,old)
    xy=np.asarray([points[j] if j<len(points) else points[tips[0]] for j in nodes],float)
    prev=xy.copy()
    xy[np.searchsorted(nodes,tips)]=dst
    side=np.linalg.norm(xy[tri]-xy[np.roll(tri,1,axis=1)],axis=2)
    area=orient(xy,tri)
    # Twice area divided by the product of the longer sides is sin(min angle).
    if np.any(area<1.e-4) or np.any(area<math.sin(math.radians(10))*np.sort(side,axis=1)[:,1:].prod(1)):return False
    lo=np.maximum(0,np.floor(np.minimum(xy.min(0),prev.min(0))).astype(int))
    hi=np.minimum(alpha.shape[::-1],np.ceil(np.maximum(xy.max(0),prev.max(0))).astype(int))
    if np.any(hi<=lo):return False
    tile=alpha[lo[1]:hi[1],lo[0]:hi[0]]
    cov,peak=raster(xy-lo,tri,tile)
    if not peak.all():return False
    was,_=raster(prev-lo,before,tile)
    return not np.any((was>cov)&(tile>0))


def _pair_outer_bends(mesh,alpha):
    """Split shared outer apices on the final, painted two-row strip.

    Fitting the ink may subdivide an inner chord after sampling the
    outside. Follow the actual triangle neighbours so a nearby curl or a
    second island cannot lend us the wrong station.
    """
    q,t,edges,kinds=mesh
    outer=edges[kinds=='outer']
    rim=edges[kinds=='rim']
    if not len(outer) or not len(rim):return mesh
    boundary=np.zeros(len(q),bool)
    boundary[outer]=True
    inner=np.zeros(len(q),bool)
    inner[rim]=True
    rim_edges={tuple(sorted(x)) for x in rim.tolist()}
    band={}
    for f in np.flatnonzero((boundary[t].sum(1)==1)&(inner[t].sum(1)==2)):
        i,a,b=np.roll(t[f],-np.argmax(boundary[t[f]]))
        if tuple(sorted((a,b))) in rim_edges:
            band[i]=band.get(i,0)+1
    fans={i for i,count in band.items() if count>1}
    if not fans:return mesh
    # Re-centre up to two flanking chords for a smooth transition.
    neighbors={}
    for a,b in outer:
        neighbors.setdefault(a,set()).add(b)
        neighbors.setdefault(b,set()).add(a)
    near=fans.copy()
    for _ in range(2):
        near.update({v for i in near for v in neighbors[i]})
    incident={i:[] for i in near}
    for f in np.flatnonzero(np.isin(t,list(near)).any(1)):
        for j,i in enumerate(t[f]):
            if i in near:incident[i].append((f,t[f,(j+1)%3],t[f,(j+2)%3]))
    points=q.tolist()
    faces=t.tolist()
    lines=edges.tolist()
    cuts={}
    flanks=set()
    for i in sorted(near & band.keys(),key=lambda j:(j not in fans,j)):
        links=incident[i]
        n=band[i]
        if n>4 or len(links)!=n+2 or inner[i]:continue
        # Walk from one outer neighbour, across the rim chords, to the other.
        chain={a:(f,b) for f,a,b in links}
        sides=[a for a in chain if boundary[a]]
        if len(sides)!=1 or len(chain)!=len(links):continue
        left=sides[0]
        ids=[left]
        order=[]
        while ids[-1] in chain and len(order)<len(links):
            f,v=chain[ids[-1]]
            ids.append(v)
            order.append(f)
        right=ids[-1]
        if len(order)!=len(links) or not boundary[right] or left==right:continue
        if neighbors[i]!={left,right}:continue
        p=q[i]
        side=q[[left,right]]-p
        width=np.linalg.norm(side,axis=1)
        a=q[ids[1:-2]]
        v=q[ids[2:-1]]-a
        length=np.linalg.norm(v,axis=1)
        if min(width)<2. or min(length)<2.:continue
        unit=side/width[:,None]
        direction=v/length[:,None]
        dot=direction@unit.T
        if np.any(dot[:,0]>-.58) or np.any(dot[:,1]<.58):continue
        # Meet each perpendicular bisector on its own half of the bend.
        delta=((a+.5*v-p)*direction).sum(1)
        shift=delta/np.abs(dot[np.arange(n),(delta>0).astype(int)])
        if n==1 and (i not in flanks or abs(shift[0])<.055*length[0]):continue
        if n>1:
            gap=.62*np.minimum(length[1:],length[:-1])
            step=np.maximum(gap-np.diff(shift),0.)
            shift+=np.r_[0.,np.cumsum(step)]-.5*step.sum()
        shift=np.clip(shift,-.55*width[0],.55*width[1])
        dst=p+np.abs(shift[:,None])*unit[(shift>0).astype(int)]
        phase=((dst-a)*v).sum(1)/length**2
        if np.any(abs(phase-.5)>.24):continue
        if n>1 and np.any(np.diff(shift)<.68*gap):continue
        # Replace the fan with a continuous zigzag. Keep every inner edge.
        start=len(points)
        tips=[i]+list(range(start,start+n-1))
        # Check just this sector, including any already adjusted neighbours.
        old=[faces[f] for f in order]
        patch=[row.copy() for row in old]
        patch[-1][patch[-1].index(i)]=tips[-1]
        for j in range(1,n):
            patch[j+1]=[tips[j],ids[j+1],ids[j+2]]
            patch.append([tips[j-1],ids[j+1],tips[j]])
        if not _sound_patch(points,old,patch,tips,dst,alpha):continue
        points[i]=dst[0].tolist()
        points.extend(dst[1:].tolist())
        if n>1:
            cuts[i,right]=tips[-1]
            flanks.update((left,right))
            flanks.update(neighbors[left],neighbors[right])
            for f,row in zip(order,patch):faces[f]=row
            faces.extend(patch[len(order):])
            lines.extend(zip(tips,tips[1:]))
    if not cuts:return mesh
    for f in np.flatnonzero(kinds=='outer'):
        a,b=edges[f]
        lines[f]=(cuts.get((a,b),a),cuts.get((b,a),b))
    xy=np.asarray(points)
    tri=np.asarray(faces,np.int32)
    tags=np.concatenate([kinds,np.full(len(lines)-len(edges),'outer')])
    return xy,tri,np.asarray(lines,np.int32),tags


def generate(image, path, rows=3, density=1.0, detail=1.0, category='auto', *,
             edge_spacing=1., edge_gap=1., smoothing=1., sensitivity=1., fill_spacing=1.,
             texture_weight=1., contact_offset=1., outer_distance=0., inner_distance=0.,
             fill_blank=True, edge_density=None, span=None):
    """Build protected rows and a constrained Delaunay interior from one RGBA image."""
    if rows not in (2,3):
        raise ValueError('护边排数应为 2 或 3')
    density=float(np.clip(density,.008,5.5))
    detail=float(np.clip(detail,.01,5.))
    rgba=np.asarray(image if image.mode=='RGBA' else image.convert('RGBA'))
    h,w=rgba.shape[:2]
    kind=classify(path,category,span)
    long_hair=kind=='longHair'
    if long_hair:kind='hair'
    md=min(w,h)
    pitch={'face':np.clip(4.8+.042*md,4.6,14),
           'skin':np.clip(5+.045*md,5,21),
           'hair':np.clip(5.3+.048*md,5.2,20),
           'body':np.clip(9.+.055*md,9,52),
           'jewel':np.clip(5.2+.060*md,4.8,20)}.get(kind,np.clip(6+.048*md,5,30))
    edge_density=density if edge_density is None else float(np.clip(edge_density,.008,5.5))
    step=float(np.clip(pitch/math.sqrt(edge_density),2.25,192.))
    interior_step=pitch/math.sqrt(density)
    back_stride=1.
    if long_hair:
        # Length changes the stride along the hair, never across its outline.
        length=1. if span is None else float(np.clip((span-.19)/.26,0.,1.))
        edge_spacing*=1.25+.35*length
        interior_step*=1.38+.45*length
        name=str(path).lower()
        if any(t in name for t in ('后发','后长发','後髪','後ろ髪','後髮','后髮','back hair','backhair','back_hair','rear hair')):
            back_stride=1.+.47*(.65+.35*length)
            interior_step*=1.+.34*(.65+.35*length)
    interior_step=float(np.clip(interior_step,2.25,192.))
    tip_step=step*edge_spacing
    strides=(back_stride,1.+.85*(back_stride-1.),1.) if back_stride>1. else (1.,)
    for stride in strides:
        graph=_contour_graph(rgba,step,rows,kind,detail,edge_spacing=edge_spacing*stride,
                             interior_step=interior_step,back_stride=stride,
                             edge_gap=edge_gap,smoothing=smoothing,
                             sensitivity=sensitivity,fill_spacing=fill_spacing,fill_blank=fill_blank,
                             texture_weight=texture_weight,contact_offset=contact_offset,
                             outer_distance=outer_distance,inner_distance=inner_distance)
        mesh=_finish(graph,rgba[:,:,3],tip_step,retry_contour=stride>1.)
        if mesh is not None:
            break
    if rows==2:
        mesh=_pair_outer_bends(mesh,rgba[:,:,3])
    # In a taper the two contact rows can meet before the last painted
    # pixels. Extend the shared row only where the rim is unsupported.
    from tip_support import extend
    return extend(mesh,rgba[:,:,3],tip_step)
