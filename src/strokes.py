"""Open bands and closed ink curves. Independently implemented arc sampling.
The staggered middle row follows the idea in AutoPointStandalone/ribbon_rings.
"""
import numpy as np
import inkrail
from scipy import ndimage as nd
from scipy.spatial import cKDTree
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra


def _arc(p):
    return np.r_[0., np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]


def _at(p, s, q):
    return np.column_stack([np.interp(q, s, v) for v in p.T])


def _smooth(p, sigma, loop):
    if loop:
        return nd.gaussian_filter1d(p, sigma, axis=0, mode='wrap')
    j = min(len(p)-1, int(4*sigma+2))
    extended = np.concatenate((2*p[:1]-p[j:0:-1], p, 2*p[-1:]-p[-2:-2-j:-1]))
    return nd.gaussian_filter1d(extended, sigma, axis=0)[j:j+len(p)]


def _unit(v):
    return v / np.maximum(.00001, np.linalg.norm(v,axis=1)[:,None])


def _perp(p, loop):
    tangent = (np.roll(p,-1,axis=0)-np.roll(p,1,axis=0) if loop else np.gradient(p, axis=0))
    return _unit(tangent[:,::-1]*[-1,1])


def _loop(a, fill):
    # Angular samples are a seed only. Final stations are measured in pixels.
    cy,cx = nd.center_of_mass(fill)
    y,x = np.where(a > 0)
    rad = np.hypot(y-cy,x-cx)
    if rad.min()<.22*np.median(rad):
        return
    n = int(np.ceil(8*np.median(rad)))
    bins = np.rint(np.arctan2(y-cy,x-cx)*n/(2*np.pi)).astype(int)%n
    weights = (a[y,x].astype(float)/255)**1.3
    sw = np.bincount(bins,weights,minlength=n)
    r = np.bincount(bins,weights*rad,minlength=n)
    valid = sw>.005
    if valid.mean()<.62:
        return
    r = np.interp(np.arange(n),np.flatnonzero(valid),r[valid]/sw[valid],period=n)
    theta = np.arange(n)*(2*np.pi/n)
    return np.c_[cx+.5+r*np.cos(theta),cy+.5+r*np.sin(theta)]


def _trace(mask, dist):
    y,x = np.nonzero(mask)
    if len(y)>210000 or len(y)<24:
        return
    key = np.full(mask.shape,-1,np.int32)
    key[y,x] = np.arange(len(y))
    starts=[]; ends=[]; length=[]
    for v,u in ((1,0),(0,1),(1,1),(1,-1)):
        ix = key[np.clip(y+v,0,mask.shape[0]-1),np.clip(x+u,0,mask.shape[1]-1)]
        good = (ix>=0)&(y+v<mask.shape[0])&(x+u>=0)&(x+u<mask.shape[1])
        starts.append(np.flatnonzero(good))
        ends.append(ix[good])
        length.append(np.full(good.sum(),np.hypot(v,u)))
    i,j = np.concatenate(starts),np.concatenate(ends)
    graph = coo_matrix((np.concatenate(length),(i,j)),shape=(len(y),len(y))).tocsr()
    def far(k):
        d = dijkstra(graph,indices=k,directed=False)
        d[~np.isfinite(d)] = -1
        return int(np.argmax(d))
    start=far(np.argmax(dist[y,x]));end=far(start)
    # Centre-biased shortest path. Its endpoints are corrected by the cap fit.
    depths=dist[y,x]
    cost=np.concatenate(length)*(1.+3./np.maximum(.5,depths[i]*depths[j]))
    graph=coo_matrix((cost,(i,j)),shape=graph.shape).tocsr()
    _,prev=dijkstra(graph,directed=False,indices=start,return_predecessors=True)
    path=[end]
    while path[-1]!=start:
        path.append(int(prev[path[-1]]))
        if path[-1]<0 or len(path)>len(x):
            return
    if len(path)<10:
        return
    return np.c_[x[path]+.5,y[path]+.5]


def _prepare(alpha, force, smoothing=1.):
    h,w=alpha.shape
    n=np.count_nonzero(alpha)
    if min(w,h)<2 or max(w,h)<20 or n<42 or n>250000:
        return
    mask=alpha>max(1,alpha.max()*.23)
    if not mask.any() or (not force and mask.sum()>.35*w*h and min(w,h)>30):
        return
    lab,nc=nd.label(mask,np.ones((3,3),int))
    if nc>1:
        count=np.bincount(lab.ravel())[1:]
        if count.max()<.95*count.sum():
            return
        mask=lab==(1+count.argmax())
    dist=nd.distance_transform_edt(np.pad(mask,1))[1:-1,1:-1]
    r=float(dist.max())
    if r>max(14,min(w,h)*.06) and not force:
        return
    # Use a padded mask so a closed line on a crop boundary stays closed.
    filled=nd.binary_fill_holes(nd.binary_closing(np.pad(alpha>0,4),iterations=2))[4:-4,4:-4]
    closed=filled.sum()>max(250,3.4*n)
    seed=_loop(alpha,filled) if closed else _trace(mask,dist)
    if seed is None or len(seed)<10:
        return
    if closed:seed=np.vstack([seed,seed[0]])
    s=_arc(seed)
    if s[-1]<max(17,5*r):
        return
    half=n/(2*s[-1])
    scale=np.clip(half*1.2,2.4,10.)*smoothing
    if not force and r>max(4.3,half*2.45):
        return
    path=_at(seed,s,np.linspace(0,s[-1],max(20,int(s[-1]*1.45)),endpoint=not closed))
    p=_smooth(path,scale*1.5,closed)
    y,x=np.nonzero(alpha)
    pix=np.c_[x+.5,y+.5]
    weights=alpha[y,x].astype(float)/255.
    for _ in range(3):
        normal=_perp(p,closed)
        d,idx=cKDTree(p).query(pix)
        if np.percentile(d,99.99)>max(7.,half*2.8):
            return
        projected=np.sum((pix-p[idx])*normal[idx],axis=1)
        def avg(u):
            return nd.gaussian_filter1d(np.bincount(idx,weights*u,minlength=len(p)),scale*1.35,
                                        mode='wrap' if closed else 'nearest')
        offset=avg(projected)/np.maximum(.01,avg(1.))
        p=_smooth(p+normal*offset[:,None],scale*.66,closed)
    if not closed:
        # Discard corner excursions of the end samples. The midpoint of each
        # cap will subsequently extend past the full projected paint envelope.
        trim=min(len(p)//6,max(2,int(round(half*1.1))))
        p=p[trim:-trim]
        # A tapered or bent tip can end beyond the stroke after smoothing.
        # Pull the last station back along the stroke, then remeasure the
        # full painted envelope. The outer cap still covers all tip pixels.
        ix,iy=np.floor(p).astype(int).T
        valid=(ix>=0)&(ix<w)&(iy>=0)&(iy<h)
        valid[valid]=mask[iy[valid],ix[valid]]
        zone=min(len(p)//4,max(4,int(half*4)))
        lo=np.flatnonzero(~valid[:zone])
        hi=np.flatnonzero(~valid[-zone:])
        start=lo[-1]+2 if len(lo) else 0
        end=len(p)-zone+hi[0]-1 if len(hi) else len(p)
        if end-start<8:return
        p=p[start:end]
    normal=_perp(p,closed)
    distance,idx=cKDTree(p).query(pix)
    reach=np.zeros(len(p))
    np.maximum.at(reach,idx,abs(np.sum((pix-p[idx])*normal[idx],axis=1)))
    if distance.max()>max(10,half*2.8):
        return
    if closed:
        p=np.vstack([p,p[0]])
        normal=np.vstack([normal,normal[0]])
        reach=np.r_[reach,reach[0]]
    return p,normal,reach,closed,_arc(p),half,pix


def _double_outline(rgba,p,normal):
    """A filled ribbon with two inked sides needs two separate contacts."""
    h,w=rgba.shape[:2]
    # Estimate both banks independently. Ignore antialias colour in empty
    # texels and do not compare one strand with its disconnected neighbour.
    stride=max(1,len(p)//500)
    p=p[::stride];normal=normal[::stride]
    span=np.arange(-18,19,dtype=float)
    x,y=np.floor(p[:,None,:]+normal[:,None,:]*span[None,:,None]).astype(int).transpose(2,0,1)
    valid=(x>=0)&(x<w)&(y>=0)&(y<h)
    samples=rgba[np.clip(y,0,h-1),np.clip(x,0,w-1)]
    paint=(samples[:,:,3]>=max(1.,.55*rgba[:,:,3].max()))&valid
    mid=len(span)//2
    centre=samples[:,mid-1:mid+2,:3].mean(axis=1)
    profile=[]
    for sign in (-1,1):
        bank=mid+sign*np.arange(mid+1)
        radius=np.logical_and.accumulate(paint[:,bank],axis=1).sum(axis=1)-1
        color=samples[np.arange(len(radius))[:,None],mid+sign*(np.maximum(1,radius)[:,None]-[0,1]),:3]
        profile.append((radius,color.mean(axis=1)))
    (left,l),(right,r)=profile
    # A pair of dark edges alone does not justify separate protection.
    # Both banks and a usable stretch of fill have to fit between them.
    # Count connected fill from the axis, ignoring isolated highlights.
    total=left+right+1
    broad=(left>=5)&(right>=5)&(total>=15)
    edge_delta=np.minimum(np.linalg.norm(centre-l,axis=1),np.linalg.norm(centre-r,axis=1))
    d=np.linalg.norm(samples[:,:,:3]-centre[:,None,:],axis=2)
    fill=paint&(d<=np.maximum(24.,edge_delta*.68)[:,None])
    usable=sum(np.logical_and.accumulate(fill[:,mid+sign*np.arange(mid+1)],axis=1).sum(axis=1)
               for sign in (-1,1))-1
    broad&=usable>=np.maximum(8.,total*.40)
    # Requiring matching contrast against the fill rejects single strokes
    # with a longitudinal gradient, such as a coloured lash or face line.
    distinct=((centre-l)*(centre-r)).mean(axis=1)>23.**2
    # Narrow tapered ends have no room for two independent sides.
    required=max(5,.20*len(p),.30*np.count_nonzero(broad))
    return np.count_nonzero(broad&distinct)>=required


def candidates(alpha, rows, density, force=False, *, rgba=None, smoothing=1., stroke_spacing=1., stroke_margin=0.,
               contact_offset=1., outer_distance=0., inner_distance=0.):
    data=_prepare(alpha,force,smoothing)
    if data is None:
        return
    p,normal,reach,loop,s,half,pix=data
    if not force and rgba is not None and half>=2.8 and _double_outline(rgba,p,normal):
        return
    length=s[-1]
    pitch=(np.clip(10.+half*2.55,8.,22.) if loop else np.clip(5.2+2.18*half,6.,32.))
    pitch/=np.sqrt(density)
    # A thin stroke has one outer perimeter with two banks. For a two-row
    # request both banks share one interior spine; neither can be moved
    # into the ink without clipping the opposite edge.
    pitch*=stroke_spacing*(1.16 if rows==2 else 1.)
    ink=alpha>=max(1.,.3*alpha.max())
    for factor,pad,phase in ((1.,2.9,0.),(1.,3.6,.23),(.88,3.2,.48),(.76,4.1,.25),(.53,3.2,.15),(.34,2.9,.2),(.23,2.9,.1)):
        n=max(12 if loop else 4,round(length/(pitch*factor)))
        if n>3500:return
        if factor<.76 and length/n<max(2.,half):return
        step=length/n
        mode='wrap' if loop else 'nearest'
        window=max(7,round(2.6*step*len(reach)/length))
        width=nd.maximum_filter1d(reach,window,mode=mode)
        width=nd.gaussian_filter1d(width,window*.24,mode=mode)
        # Apply the signed offset to the adaptive width, in source pixels.
        # Narrow strokes share a spine. Both sides use the requested
        # clearance, never less than the width needed to cover the paint.
        if outer_distance>0:
            width=np.maximum(width+.95,outer_distance if rows==3 else width+outer_distance)
        else:
            width=np.maximum(width+pad,.45*step)+stroke_margin
        if loop:
            positions=(np.arange(n)+phase)*step
            mids=(positions+.5*step)%length
        else:
            positions=np.linspace(0,length,n+1)
            mids=(positions[1:]+positions[:-1])/2
        axis=_at(p,s,positions)
        perp=_unit(_at(normal,s,positions))
        gaps=np.interp(positions,s,width)
        disp=gaps[:,None]*perp
        a,b=axis+disp,axis-disp
        if not loop:
            for k,other in [(0,1),(-1,-2)]:
                tang=_unit((perp[[k],::-1]*[1,-1]))[0]
                tang*=np.sign(tang@(axis[k]-axis[other]))
                local=pix[np.linalg.norm(pix-axis[k],axis=1)<max(22,step*1.8)]
                ext=max(0.,np.max((local-axis[k])@tang,initial=0.))
                shift=tang*(ext+max(.65,1.9+stroke_margin))
                a[k]+=shift;b[k]+=shift
        mid=_at(p,s,mids)
        if not loop:
            # Close the outer caps with their own faces; the ends of the
            # actual spine belong on ink, never on the transparent margin.
            mid=np.vstack([axis[0],mid,axis[-1]])
        ix,iy=np.floor(mid).astype(int).T
        ih,iw=alpha.shape
        valid=(ix>=0)&(ix<iw)&(iy>=0)&(iy<ih)
        valid[valid]=ink[iy[valid],ix[valid]]
        if not valid.all():
            iy,ix=np.nonzero(ink)
            dist,idx=cKDTree(np.c_[ix+.5,iy+.5]).query(mid[~valid])
            if np.max(dist)>max(2.,half):continue
            mid[~valid]=np.c_[ix[idx]+.5,iy[idx]+.5]
        nf=len(mid) if loop else len(mid)-1
        bad=inkrail.spill(alpha,mid[:nf],np.roll(mid,-1,axis=0)[:nf])
        if bad.any():continue
        count=len(a);at=np.arange(n);nxt=(at+1)%count
        edges=[np.c_[at,nxt],np.c_[at+count,nxt+count]]
        tags=['outer']*(2*n)
        faces=[]
        q=np.vstack([a,b,mid])
        base=2*count
        center=base+at+(0 if loop else 1)
        for off in (0,count):
            faces.append(np.c_[at+off,nxt+off,center])
            ends=np.arange(count)
            faces.append(np.c_[ends+off,base+(ends-1)%count if loop else base+ends,base+ends if loop else base+ends+1])
        if not loop:
            faces.append(np.array([[0,count,base],[2*count-1,count-1,len(q)-1]]))
            edges.append(np.array([[0,count],[count-1,2*count-1]]))
            tags+=['outer','outer']
        edges.append(np.c_[np.arange(nf)+base,(np.arange(nf)+1)%len(mid)+base])
        tags+=['rim']*nf
        t=np.vstack(faces).astype(np.int32)
        tri=q[t]
        u,v=tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]
        cross=u[:,0]*v[:,1]-u[:,1]*v[:,0]
        if np.min(abs(cross))<.01 or any(np.ptp(np.sign(x))!=0 for x in np.split(cross,np.cumsum([len(f) for f in faces])[:-1])):
            continue
        t[cross<0]=t[cross<0][:,[0,2,1]]
        if not loop:
            # Collapse the two shoulders only where a stroke actually tapers.
            # Keep the ordinary candidate available if coverage fails.
            point=q.copy()
            remap=np.arange(len(q))
            for i,other in ((0,1),(count-1,count-2)):
                run=positions[i]+(1 if i==0 else -1)*min(length*.3,2.5*step)
                if np.interp(positions[i],s,reach)>.78*np.interp(run,s,reach):
                    continue
                direction=axis[i]-axis[other]
                direction/=max(1.e-6,np.linalg.norm(direction))
                point[i]=.5*(a[i]+b[i])+.64*step*direction
                remap[i+count]=i
            if np.any(remap!=np.arange(len(q))):
                kept,ix=np.unique(remap,return_inverse=True)
                tri=ix[t]
                edge=ix[np.vstack(edges)]
                valid=edge[:,0]!=edge[:,1]
                tri=tri[np.all(np.diff(np.sort(tri,axis=1),axis=1)>0,axis=1)]
                yield (point[kept],tri,edge[valid],np.array(tags)[valid]),'细线与绳带'
        yield (q,t,np.vstack(edges),np.array(tags)), ('闭合线稿' if loop else '细线与绳带')
