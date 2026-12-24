"""Constraints for the protected row in original pixel-edge coordinates."""
import numpy as np
from scipy import ndimage as nd


def spill(alpha, p, q):
    """Test both ends and every positive-length interval between pixel grid lines."""
    if not len(p):
        return np.zeros(0,bool)
    h,w=alpha.shape
    v=q-p
    # Clip before enumerating crossings so even a bad input can't allocate
    # a sampling buffer proportional to an arbitrary coordinate.
    def painted(xy):
        x,y=np.floor(xy).astype(np.int64).T
        ok=(x>=0)&(y>=0)&(x<w)&(y<h)
        ok[ok]=alpha[y[ok],x[ok]]>0
        return ok
    bad=~(painted(p)&painted(q))
    good=np.flatnonzero(~bad)
    if not len(good):return bad
    ids=[good,good]
    ts=[np.zeros(len(good)),np.ones(len(good))]
    for j in range(2):
        lo=np.floor(np.minimum(p[good,j],q[good,j])).astype(int)+1
        hi=np.ceil(np.maximum(p[good,j],q[good,j])).astype(int)
        count=np.maximum(hi-lo,0)
        ii=np.repeat(good,count)
        grid=np.repeat(lo-np.cumsum(count)+count,count)+np.arange(len(ii))
        ids.append(ii)
        ts.append((grid-p[ii,j])/v[ii,j])
    ids=np.concatenate(ids)
    ts=np.concatenate(ts)
    order=np.lexsort((ts,ids))
    ids=ids[order];ts=ts[order]
    ok=(ids[1:]==ids[:-1])&(np.diff(ts)>1e-9)
    keys=ids[:-1][ok]
    pos=(ts[:-1][ok]+ts[1:][ok])*.5
    bad[keys[~painted(p[keys]+v[keys]*pos[:,None])]]=True
    return bad


def _value(field,xy):
    return nd.map_coordinates(field,(xy[:,1]-.5,xy[:,0]-.5),order=1,mode='constant',cval=0.)


def smooth_inside(raw,smooth,field,bias):
    """Limit the smoothing displacement locally, not the whole contour."""
    target=min(3.3,max(1.18,bias*.82))
    if np.all(_value(field,smooth)>=target):
        return smooth
    weight=np.ones(len(raw))
    for _ in range(5):
        low=_value(field,raw+(smooth-raw)*weight[:,None])<target
        if not low.any():break
        weight[low]*=.5
        weight=np.minimum(weight,nd.gaussian_filter1d(weight,1.25,mode='wrap'))
    curve=raw+(smooth-raw)*weight[:,None]
    low=_value(field,curve)<1.12
    curve[low]=raw[low]
    return curve


def fit_paint(loop, rgba, pad, ink, peak, contact_offset=1., *, alpha=None):
    """Track the first painted band along inward normals, in source pixels.

    Start on a shallow inset, measure the local half-alpha edge and then
    the first colour transition away from it. Density only controls spacing
    along the band. A flat colour or indecisive gradient uses the alpha edge.
    """
    if len(loop)<8:return loop
    # Large insets need a longer baseline for normals. Projecting with
    # the pixel-scale derivative would amplify every small zigzag.
    smooth=min(15.,max(1.7,1.25*(contact_offset-1.)))
    p=nd.gaussian_filter1d(loop,smooth,axis=0,mode='wrap')
    tangent=np.roll(p,-1,0)-np.roll(p,1,0)
    normal=tangent[:,::-1]*[-1.,1.]
    normal/=np.maximum(np.linalg.norm(normal,axis=1)[:,None],1.e-6)
    flip=_value(ink,loop+normal)<_value(ink,loop-normal)
    normal[flip]*=-1
    # A turning point or filament may have no valid cross-section.
    # Do not project such points onto the opposite side of the shape.
    coherence=np.linalg.norm(nd.gaussian_filter1d(normal,2.5,axis=0,mode='wrap'),axis=1)
    def coords(offset):
        xy=(loop-pad-.5)[:,None,:]+normal[:,None,:]*offset[:,:,None]
        return (xy[:,:,1],xy[:,:,0])
    def samples(plane,uv):
        return nd.map_coordinates(plane,uv,output=np.float32,order=1,mode='grid-constant',cval=0.)
    steps=np.arange(-3.,.51,.5)
    # The contour pass normalizes only alpha. Keep RGB in the source image.
    if alpha is None:alpha=rgba[:,:,3]
    test=samples(alpha,coords(steps[None,:]))
    cutoff=.5*peak
    idx=np.where((test[:,:-1]<cutoff)&(test[:,1:]>=cutoff),np.arange(len(steps)-1),-1).max(1)
    i=np.arange(len(idx))
    a=test[i,idx]
    delta=steps[idx]+.5*np.clip((cutoff-a)/np.maximum(1.,test[i,idx+1]-a),0.,1.)
    ok=(idx>=0)&(delta<=0.)&(coherence>.68)
    delta=np.where(ok,delta,-1.)
    depths=np.arange(.45,7.6,.5)
    uv=coords(delta[:,None]+depths[None,:])
    strength=samples(alpha,uv)
    # Bilinear RGB samples must not use the colour of transparent texels.
    # Interpolate premultiplied pixels only near the outline.
    h,w=alpha.shape
    y,x=uv
    y0,x0=np.floor(y).astype(int),np.floor(x).astype(int)
    rgb=np.zeros((*strength.shape,3),np.float32)
    for yy in (y0,y0+1):
        for xx in (x0,x0+1):
            valid=(xx>=0)&(xx<w)&(yy>=0)&(yy<h)
            weight=((1.-abs(yy-y))*(1.-abs(xx-x)))[valid]
            iy,ix=yy[valid],xx[valid]
            rgb[valid]+=rgba[iy,ix,:3]*(weight*alpha[iy,ix])[:,None]
    rgb/=np.maximum(1.,strength[:,:,None])
    # A true ink edge may start with a translucent light fringe. Compare
    # with the strongest local ink, not just the first anti-aliased sample.
    visible=np.minimum.accumulate(strength,axis=1)>.40*peak
    light=rgb@[.2126,.7152,.0722]
    # Pick the extreme of the edge that contrasts with the first fill.
    local=np.where(visible[:,:7],light[:,:7],light[:,:1])
    reference=np.mean(np.where(visible[:,7:12],light[:,7:12],light[:,:1]),axis=1)
    deviation=np.abs(local-reference[:,None])
    near=deviation[:,:3].max(axis=1)
    prominent=deviation.max(axis=1)
    # A coloured fringe of a few pixels can sit outside the drawn line.
    # Only look behind it when that stroke is clearly more distinct.
    base=np.where((prominent>near*1.20+6.)&(prominent>24.),
                  np.argmax(deviation,axis=1),np.argmax(deviation[:,:3],axis=1))
    dist=np.linalg.norm(rgb-rgb[i,base,None,:],axis=2)/np.sqrt(3.)
    dist=np.where(visible,dist,0.)
    # Locate the first sustained transition from ink to fill. Interpolate
    # its midpoint, then clear the soft inner fringe by about one pixel.
    # A normal pointing at the opposite bank has no usable fill.
    sustained=np.minimum(dist[:,:-1],dist[:,1:])
    steps_in=np.arange(sustained.shape[1])[None,:]>base[:,None]
    sustained=np.where(steps_in,sustained,0.)
    contrast=np.max(sustained[:,:13],axis=1)
    half=np.maximum(10.,.50*contrast)
    crossing=sustained>=half[:,None]
    first=np.maximum(1,np.argmax(crossing,axis=1))
    lo=dist[i,first-1]
    frac=np.clip((half-lo)/np.maximum(.01,dist[i,first]-lo),0.,1.)
    width=depths[first-1]+frac*.5
    confidence=np.clip((contrast-11.)/15.,0.,1.)*crossing.any(1)
    # Limit the inset on narrow turnarounds. A region with no discernible
    # ink keeps the shallow, alpha-based rail rather than tracing a shadow.
    # A broad low-contrast wash along the edge is often a shadow.
    # Suppress that response progressively, retaining clear line art.
    confidence*=1.-np.clip((width-2.8)/1.6,0.,1.)*np.clip((48.-contrast)/22.,0.,1.)
    target=1.05+confidence*(np.clip(width+.95+.22*np.clip(width-2.,0.,1.),1.1,6.3)-1.05)
    target=np.maximum(.76,target+contact_offset-1.)
    target=nd.median_filter(target,size=5,mode='wrap')
    goal=nd.gaussian_filter1d(target,2.65,mode='wrap')
    shift=nd.gaussian_filter1d(np.where(ok,goal+delta,0.),1.15,mode='wrap')
    # Account for the far bank even if it lies just beyond the colour
    # samples. Crossing the centre of a taper would swap the two rails.
    far=samples(alpha,coords(delta[:,None]+np.arange(7.95,17.+max(0.,contact_offset-1.)*2.6,.75)[None,:]))
    extra=np.logical_and.accumulate(far>.40*peak,axis=1).sum(axis=1)
    span=.5*visible.sum(axis=1)+.75*visible[:,-1]*extra
    room=.39*span
    # Limit converging normals on convex tips. On concave corners the
    # normals fan out and can safely carry the rail around the ink.
    fan=np.sum((np.roll(normal,-1,0)-np.roll(normal,1,0))*tangent,axis=1)
    limit=.72*np.sum(tangent*tangent,axis=1)/np.maximum(1.e-5,-fan)
    shift*=np.where(fan>=0,1.,np.clip((coherence-.65)/.30,0.,1.))
    shift=np.minimum(shift,np.maximum(0.,np.minimum(room+delta,limit)))
    shift=nd.gaussian_filter1d(shift,max(1.,smooth*.55),mode='wrap')
    trial=loop+normal*np.clip(shift,-.78,5.5+max(0.,contact_offset-1.))[:,None]
    # Do not fold the curve through itself at an inward normal focus.
    accepted=(_value(ink,trial)>=1.05)&ok
    return np.where(accepted[:,None],trial,loop)


def chord_stations(curve,arc,positions,field,tolerance=.70,*,pitch=8.,alpha=None,
                   aligned=False,balance_hair=False):
    """Bisect along the painted arc only where a straight chord cuts a concavity."""
    # The field measures distance from pixel centres. Requiring 1.0+
    # splits straight one-pixel lines repeatedly around antialiasing.
    # A zero cell has interpolated distance <= .75 even at its corner.
    target=.76
    positions=np.sort(positions)
    # Dense reference samples can wiggle where the detected ink changes
    # width. On sparse hair rails a fixed subpixel error would put several
    # extra vertices on that one bend. Never relax the alpha test below.
    balance=(balance_hair and aligned and field is not None and alpha is not None
             and pitch>20.)
    min_step=4.5 if tolerance<=.7 else 9.
    if balance:
        tolerance=max(tolerance,min(1.65,.035*pitch))
        min_step=max(min_step,min(9.,.22*pitch))
    floor=min(.33*pitch,min_step)
    # Do not measure spacing in curvature-weighted units. The positions
    # and arc passed here are both in source pixels.
    def at(stations):
        return np.column_stack([np.interp(stations,arc,a) for a in curve.T])
    for _ in range(10):
        points=np.column_stack([np.interp(positions,arc,a) for a in curve.T])
        delta=np.roll(points,-1,axis=0)-points
        minima=np.full(len(points),np.inf)
        if field is not None:
            lengths=np.linalg.norm(delta,axis=1)
            n=np.maximum(2,np.ceil(lengths/.48).astype(int))
            segment=np.repeat(np.arange(len(points)),n-1)
            off=np.arange(len(segment))-np.repeat(np.cumsum(n-1)-(n-1),n-1)+1
            uv=off/n[segment]
            values=_value(field,points[segment]+delta[segment]*uv[:,None])
            np.minimum.at(minima,segment,values)
        following=np.r_[positions[1:],arc[-1]+positions[0]]
        # Also constrain inward shortcuts. A chord can stay opaque while
        # leaving the drawn outline for the fill. Compare with the entire
        # fitted arc, including its corners, not just the two endpoints.
        ids=np.searchsorted(positions,arc[:-1],side='right')-1
        ids%=len(points)
        offset=curve[:-1]-points[ids]
        v=delta[ids]
        proj=np.clip((offset*v).sum(1)/np.maximum(1.e-10,(v*v).sum(1)),0.,1.)
        errors=np.linalg.norm(offset-proj[:,None]*v,axis=1)
        worst=np.zeros(len(points))
        np.maximum.at(worst,ids,errors)
        span=following-positions
        bend=(worst>tolerance)&(span>max(2.,1.85*floor))
        split=(minima<target)&(span>max(1.7,1.65*floor))
        if alpha is not None:
            # A genuine transparency gap can require tighter spacing.
            split|=spill(alpha,points,points+delta)&(span>1.1)
        fix=bend|split
        if not fix.any():break
        pivot=.5*(positions+following)
        # Resolve a sharp bend with one corner vertex where possible.
        extreme=(errors==worst[ids])&bend[ids]
        chosen=ids[extreme]
        location=arc[:-1][extreme]
        location+=np.where(location<positions[chosen],arc[-1],0.)
        guard=np.minimum(.45*span[chosen],np.maximum(floor,.28*span[chosen]))
        pivot[chosen]=np.clip(location,positions[chosen]+guard,following[chosen]-guard)
        mid=pivot[fix]%arc[-1]
        positions=np.sort(np.r_[positions,mid])
    points=at(positions)
    # Remove redundant points left beside a forced corner. Test the new
    # chord against both the fitted arc and the *original* transparency.
    for _ in range(5):
        if len(points)<=5:break
        right=np.roll(points,-1,0)
        left=np.roll(points,1,0)
        lengths=np.linalg.norm(right-points,axis=1)
        short=np.minimum(lengths,np.roll(lengths,1))
        span=(np.roll(positions,-1)-np.roll(positions,1))%arc[-1]
        j=np.flatnonzero((short<min(.48*pitch,13.))&(span<1.25*pitch))
        if not len(j):break
        # Maximum deviation at intermediate knots on the original curve.
        start=positions[j-1]
        steps=np.maximum(3,np.ceil(span[j]/.65).astype(int))
        key=np.repeat(np.arange(len(j)),steps)
        t=(np.arange(len(key))-np.repeat(np.cumsum(steps)-steps,steps)+.5)/steps[key]
        origin=left[j]
        delta=right[j]-origin
        vec=at((start[key]+span[j][key]*t)%arc[-1])-origin[key]
        v=delta[key]
        proj=np.clip((vec*v).sum(1)/np.maximum(1e-9,(v*v).sum(1)),0.,1.)
        worst=np.zeros(len(j))
        np.maximum.at(worst,key,np.linalg.norm(vec-v*proj[:,None],axis=1))
        ok=worst<=tolerance*np.where(short[j]<floor,1.24,1.01)
        if alpha is not None:
            ok&=~spill(alpha,origin,right[j])
        if not ok.any():break
        keep=np.ones(len(points),bool)
        for k in j[np.argsort(np.where(ok,worst,np.inf))[:ok.sum()]]:
            if keep[k-1] and keep[(k+1)%len(points)]:
                keep[k]=False
        if keep.sum()<4:break
        positions=positions[keep]
        points=points[keep]
    if aligned and not balance:return points
    # Relax the arc intervals on either side of an extra corner station.
    # A sharp corner stays pinned if either new chord misses the band.
    for _ in range(4):
        ds=np.diff(np.r_[positions,positions[0]+arc[-1]])
        before=np.roll(ds,1)
        diff=ds-before
        move=np.clip(diff*.28,-.18*before,.18*ds)
        if balance:
            # Leave staggered midpoint anchors alone except immediately
            # beside a short interval. Keep the loop seam continuous.
            crowded=np.minimum(ds,before)<np.minimum(.56*pitch,.72*np.maximum(ds,before))
            move[~crowded]=0.
        if np.max(np.abs(move))<.13:break
        proposed=(positions+move)%arc[-1]
        trial=at(proposed)
        order=np.argsort(proposed)
        ids=order[np.searchsorted(proposed[order],arc[:-1],side='right')-1]
        delta=np.roll(trial,-1,0)-trial
        off=curve[:-1]-trial[ids]
        v=delta[ids]
        proj=np.clip((off*v).sum(1)/np.maximum(1.e-10,(v*v).sum(1)),0.,1.)
        worst=np.zeros(len(points))
        np.maximum.at(worst,ids,np.linalg.norm(off-proj[:,None]*v,axis=1))
        blocked=worst>tolerance*1.04
        if alpha is not None:
            blocked|=spill(alpha,trial,np.roll(trial,-1,0))
        free=~(blocked|np.roll(blocked,1))
        if not free.any():break
        pos=np.where(free,proposed,positions)
        pts=at(pos)
        if alpha is not None and spill(alpha,pts,np.roll(pts,-1,0)).any():break
        positions=np.sort(pos)
        points=at(positions)
    return points


def check_rails(mesh,alpha):
    """Validate the real saved mesh, including intersections and mirrored copies."""
    q,t,edges,kinds=mesh
    rim=edges[kinds=='rim']
    if not len(rim):return
    if spill(alpha,q[rim[:,0]],q[rim[:,1]]).any():
        raise ValueError('贴边线穿过透明区域，请调整密度或 Alpha 阈值')
