"""Open bands and closed ink curves. Independently implemented arc sampling.
The staggered middle row follows the idea in AutoPointStandalone/ribbon_rings.
"""
import numpy as np
import inkrail
from paintmesh import pixel_distances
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


def _prepare(alpha, force, smoothing=1., short=False):
    h,w=alpha.shape
    n=np.count_nonzero(alpha)
    if min(w,h)<2 or max(w,h)<(14 if short else 20) or n<42 or n>250000:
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
    del lab
    dist=pixel_distances(np.pad(mask,1))[1:-1,1:-1]
    r=float(dist.max())
    if r>max(14,min(w,h)*.06) and not force:
        return
    # Use a padded mask so a closed line on a crop boundary stays closed.
    filled=nd.binary_fill_holes(nd.binary_closing(np.pad(alpha>0,4),iterations=2))[4:-4,4:-4]
    closed=filled.sum()>max(250,3.4*n)
    seed=_loop(alpha,filled) if closed else _trace(mask,dist)
    del filled,dist
    if seed is None or len(seed)<10:
        return
    if closed:seed=np.vstack([seed,seed[0]])
    s=_arc(seed)
    if s[-1]<(max(11,3*r) if short else max(17,5*r)):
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


def _tip(axis,perp,gaps,i,j,pix,step,margin):
    """Fit a single apex from the two penultimate bank vertices."""
    normal=perp[j]
    tangent=normal[::-1]*[1,-1]
    if tangent@(axis[i]-axis[j])<0:tangent=-tangent
    delta=pix-axis[j]
    local=delta[np.sum(delta*delta,axis=1)<max(22.,3*step,3*gaps[j])**2]
    if not len(local):return
    x,y=local@tangent,local@normal
    front=x>1.e-5
    if not front.any():return
    x,y=x[front],y[front]
    g=gaps[j]
    # The two supporting lines of the paint envelope bound the possible
    # apex positions. Their intersection gives the shortest valid cap.
    left=np.min((g-y)/x)
    right=np.min((g+y)/x)
    if left+right<=0:return
    length=max(2*g/(left+right)+.25,x.max()+max(1.,1.9+margin,.38*step))
    if length>x.max()+max(4.,1.25*step,1.5*g):return
    target=(axis[i]-axis[j])@normal*length/max(.1,(axis[i]-axis[j])@tangent)
    offset=np.clip(target,g-left*length+.01,-g+right*length-.01)
    return axis[j]+length*tangent+offset*normal


def _pointed(q,t,edges,tags,count,tips):
    # Replace each end pair and its terminal spine vertex with one apex.
    # Its connection to the last interior sample is a spoke, not an ink rail.
    point=q.copy()
    remap=np.arange(len(q))
    e=np.vstack(edges)
    kinds=np.asarray(tags)
    keep=np.ones(len(e),bool)
    for i,tip in tips:
        end=2*count if i==0 else len(q)-1
        point[i]=tip
        remap[[i+count,end]]=i
        keep&=~np.any(e==end,axis=1)
    kept,ix=np.unique(remap,return_inverse=True)
    tri=ix[t]
    edge=ix[e]
    keep&=edge[:,0]!=edge[:,1]
    tri=tri[np.all(np.diff(np.sort(tri,axis=1),axis=1)>0,axis=1)]
    return point[kept],tri,edge[keep],kinds[keep]


def _ribbon(a,b,mid,loop,tips=()):
    n=len(a) if loop else len(a)-1
    nf=len(mid) if loop else len(mid)-1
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
    # The terminal bank pair and its cap centre become a single vertex.
    # Test orientation only for the faces that survive that contraction.
    kept=np.ones(len(t),bool)
    for j,tip in tips:
        end=base if j==0 else len(q)-1
        kept&=np.isin(t,[j,j+count,end]).sum(axis=1)<2
    if np.min(abs(cross[kept]))<.01:return
    offset=0
    for group in faces:
        part=slice(offset,offset+len(group))
        signs=np.sign(cross[part][kept[part]])
        if len(signs) and np.ptp(signs)!=0:return
        offset+=len(group)
    t[cross<0]=t[cross<0][:,[0,2,1]]
    return q,t,edges,tags


def _pace_ends(a,b,tips,p,s,width,step,alpha,blend,pix):
    """Shrink both triangle length and bank width toward a single apex."""
    n=len(a)-1
    if n<4:return
    def end_point(i,tip):
        # Follow the curvature into the last visible pixels. Keep the apex
        # just past the paint so the last inside vertex remains staggered.
        run=p if i==0 else p[::-1]
        look=min(len(p)//3,max(2,round(step*len(p)/s[-1])))
        t=run[0]-run[look]
        t/=max(1.e-8,np.linalg.norm(t))
        point=run[0]
        rel=pix-point
        front=rel[np.sum(rel*rel,axis=1)<max(22.,2.5*step)**2]@t
        if len(front)==0:return tip
        extra=max(1.75,min(.32*step,8.))
        reach=front.max()+extra
        if reach<=0 or reach>1.5*step:return tip
        bend=run[0]-2*run[look]+run[2*look]
        bend-=t*(bend@t)
        return point+reach*t+bend*min(1.15,.10*step/max(1.e-5,np.linalg.norm(bend)))
    tips=[(i,end_point(i,tip)) for i,tip in tips]
    ends={i:tip for i,tip in tips}
    # The traced path stops short of the last pigment. Measure the full
    # distance including both tips before assigning a single station.
    track=p
    if 0 in ends:track=np.vstack((ends[0],track))
    if n in ends:track=np.vstack((track,ends[n]))
    arc=_arc(track)
    origin=arc[1] if 0 in ends else 0.
    # Ease spacing into the main stroke, without tiny extra subdivisions.
    # Use the existing count even when the traced path was trimmed.
    idx=np.arange(n)
    dist=np.minimum(idx if 0 in ends else n,n-1-idx if n in ends else n)
    span=min(4.,.33*n)
    u=np.minimum(1.,dist/span)
    weights=.61+.39*np.sin(.5*np.pi*u)
    pos=np.r_[0.,np.cumsum(weights)]
    pos*=arc[-1]/pos[-1]
    center=_at(track,arc,pos)
    perp=_perp(center,False)
    gap=np.interp(pos-origin,s,width)
    # Leave enough width to cover the actual brush at the last shoulders.
    # The envelope narrows only where paint tapers.
    for i in ends:
        ix=np.abs(np.arange(n+1)-i)
        progress=np.minimum(1.,ix/min(4.,max(2.,span)))
        scale=1.-(1.-progress)**blend
        gap*=scale
    delta=perp*gap[:,None]
    left,right=center+delta,center-delta
    for i,apex in ends.items():
        j=1 if i==0 else n-1
        chord=center[j]-apex
        basis=np.array([chord,perp[j]])
        if abs(np.linalg.det(basis))<1.e-5:return
        rel=pix-apex
        u,v=(rel[(rel*rel).sum(axis=1)<(2.*step)**2]@np.linalg.inv(basis)).T
        mask=(u>1.e-5)&(u<=1.)
        if not mask.any():continue
        # Widen only the side whose supporting line would clip pigment.
        # Widening both sides creates a bump on the opposite bank.
        projected=v[mask]/u[mask]
        for sign,bank in ((1.,left),(-1.,right)):
            need=np.max(sign*projected)+.15-gap[j]
            if need>.28*step:return
            if need>0:bank[j]+=sign*need*perp[j]
    for i in (0,n):
        if i not in ends:left[i],right[i]=a[i],b[i]
    mid=_at(track,arc,.5*(pos[1:]+pos[:-1]))
    ix,iy=np.floor(mid).astype(int).T
    h,w=alpha.shape
    ok=(ix>=0)&(iy>=0)&(ix<w)&(iy<h)
    ok[ok]=alpha[iy[ok],ix[ok]]>=max(1.,.12*alpha.max())
    if not ok.all():
        y,x=np.nonzero(alpha>=max(1.,.14*alpha.max()))
        painted=cKDTree(np.c_[x+.5,y+.5])
        distance,near=painted.query(mid[~ok])
        if distance.max()>.4*step:return
        mid[~ok]=painted.data[near]
    mid=np.vstack((p[0],mid,p[-1]))
    result=_ribbon(left,right,mid,False,tips)
    if result is None:return
    return _pointed(*result,len(a),tips)


def _shoulders(mesh,alpha):
    """Split overly narrow paired end triangles, keeping a spoke to the apex."""
    from paintmesh import raster,orient
    q,t,e,k=mesh
    outer=e[k=='outer']
    # A tapered tip is incident to two faces sharing a single interior point.
    counts=np.bincount(t.ravel(),minlength=len(q))
    for tip in np.intersect1d(outer,np.where(counts==2)[0]):
        ids=np.flatnonzero((t==tip).any(axis=1))
        if len(ids)!=2:continue
        pair=t[ids]
        mid=np.setdiff1d(np.intersect1d(*pair),[tip])
        if len(mid)!=1 or mid[0] in outer:continue
        m=mid[0]
        banks=np.setdiff1d(pair,[tip,m])
        if len(banks)!=2 or not np.isin(banks,outer).all():continue
        chord=q[banks].mean(0)-q[tip]
        length=np.linalg.norm(chord)
        width=np.linalg.norm(q[banks[0]]-q[banks[1]])*.5
        if length<5. or width>.60*length:continue
        direction=chord/length
        normal=np.array([-direction[1],direction[0]])
        signs=np.sign((q[banks]-q[tip])@normal)
        if signs.prod()!=-1:continue
        pos=(q[m]-q[tip])@direction/length
        if not .08<pos<.9:continue
        slots=np.flatnonzero((e==tip).any(axis=1)&(k=='outer'))
        if len(slots)!=2:continue
        for fraction in (.40,.32,.48):
            radius=max(.6*width,.215*length,abs((q[m]-q[tip])@normal)+.13*length)
            points=q[tip]+fraction*chord+signs[:,None]*normal*radius
            expanded=np.vstack((q,points))
            tri=[]
            links=[]
            for index,bank in enumerate(banks,len(q)):
                tri.extend([[tip,index,m],[index,bank,m]])
                links.extend([[tip,index],[index,bank]])
            tri=np.asarray(tri,np.int32)
            area=orient(expanded,tri)
            if abs(area).min()<.05:continue
            tri[area<0]=tri[area<0][:,[0,2,1]]
            # Reject folds and caps which would lose a face during alpha cleanup.
            if abs(orient(expanded,tri).sum()-sum(abs(orient(expanded,np.array([[tip,len(q),banks[0]],[tip,banks[0],m],[tip,m,banks[1]],[tip,banks[1],len(q)+1]])))))>1.e-4:continue
            if not raster(expanded,tri,alpha)[1].all():continue
            q=expanded
            t=np.vstack((np.delete(t,ids,axis=0),tri))
            e=np.vstack((np.delete(e,slots,axis=0),links)).astype(np.int32)
            k=np.concatenate((np.delete(k,slots),['outer']*4))
            break
    return q,t,e,k


def candidates(alpha, rows, density, force=False, *, rgba=None, smoothing=1., stroke_spacing=1., stroke_margin=0.,
               contact_offset=1., outer_distance=0., inner_distance=0., row_density=None, path=""):
    data=_prepare(alpha,force,smoothing)
    fine=force or any(k in str(path).lower() for k in ('睫毛','眉毛','发丝','髮絲','細線','细线','まつげ','まつ毛','lash'))
    short=data is None and fine
    if short and max(alpha.shape)<=128:
        data=_prepare(alpha,force,smoothing,short=True)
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
    compact=fine and not loop and length<6*half and max(alpha.shape)<=64
    for factor,pad,phase in ((1.,2.9,0.),(1.,3.6,.23),(.88,3.2,.48),(.76,4.1,.25),(.53,3.2,.15),(.34,2.9,.2),(.23,2.9,.1)):
        least=12 if loop else (2 if short else 3 if compact else 4)
        n=max(least,round(length/(pitch*factor)))
        if n>3500:return
        if factor<.76 and length/n<max(2.,half):return
        step=length/n
        row_step=step
        if row_density is not None and row_density!=density:
            row_pitch=pitch*np.sqrt(density/row_density)
            row_step=length/max(least,round(length/(row_pitch*factor)))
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
            width=np.maximum(width+(pad*.55 if compact else pad),.45*row_step)+stroke_margin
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
        count=len(a)
        data=_ribbon(a,b,mid,loop)
        if data is None:continue
        q,t,edges,tags=data
        if not loop:
            tips=[]
            for i,j in ((0,1),(count-1,count-2)):
                d=abs(s-positions[i])
                end_width=np.max(reach[d<=.35*step])
                body_width=np.max(reach[d<=min((.75 if compact else .5)*length,3*step)])
                if end_width>.88*body_width or body_width<.5:continue
                tip=_tip(axis,perp,gaps,i,j,pix,step,stroke_margin)
                if tip is not None:tips.append((i,tip))
            if tips:
                deferred=[]
                for blend in (2.,2.35,2.85,3.4):
                    paced=_pace_ends(a,b,tips,p,s,width,step,alpha,blend,pix)
                    if paced is None:continue
                    points,faces2=paced[:2]
                    terminal=np.isin(faces2,[idx for idx,_ in tips]).any(axis=1)
                    tri=points[faces2[terminal]]
                    sides=np.sort(np.linalg.norm(np.roll(tri,-1,axis=1)-tri,axis=2),axis=1)
                    x,y=(tri[:,1:]-tri[:,:1]).transpose(1,0,2)
                    cross=x[:,0]*y[:,1]-x[:,1]*y[:,0]
                    if np.any(cross<.174*sides[:,1]*sides[:,2]):
                        deferred.append(paced)
                        continue
                    yield paced,'细线与绳带'
                for paced in deferred:yield paced,'细线与绳带'
                yield _pointed(q,t,edges,tags,count,tips),'细线与绳带'
                if len(tips)==2:
                    for tip in tips:
                        yield _pointed(q,t,edges,tags,count,[tip]),'细线与绳带'
        if short:continue
        yield (q,t,np.vstack(edges),np.array(tags)), ('闭合线稿' if loop else '细线与绳带')
