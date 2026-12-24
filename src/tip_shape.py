"""Wave-only taper geometry. All candidate meshes still pass the editor precision checks."""
import numpy as np
from scipy import ndimage as nd
import triangle

import weave
from paintmesh import _arc, _closed, _interp, edgelist


def _faces(points, edges):
    # No Steiner points: an extra vertex at the cap would split the apex.
    if len(points) > 32767 or len(np.unique(points, axis=0)) != len(points):
        raise ValueError('Outline points overlap or exceed the limit')
    data = triangle.triangulate(dict(vertices=points, segments=np.asarray(edges, np.int32)), 'pQ')
    faces = data.get('triangles')
    if faces is None or len(data['vertices']) != len(points) or len(np.unique(faces)) != len(points):
        raise ValueError('Cannot connect tip')
    return faces.astype(np.int32)


def _spine(mid, span, width, spacing, inset=1.):
    """Paired interior rails share a node at a taper, then join the single outer tip."""
    nodes = []
    links = []
    prev = []
    for centre, axis, size in zip(mid, span, width):
        # Split only with room for two well-separated points. Smooth the
        # spacing as the strand widens, keeping both rows inside the paint.
        sep = min(.55*size, max(0., size-.76*spacing-2*(inset-1.)))
        ids = [len(nodes)]
        if sep >= .44*spacing:
            ids.append(len(nodes)+1)
            nodes.extend((centre-.5*sep*axis, centre+.5*sep*axis))
        else:
            nodes.append(centre)
        if prev:
            links.extend(zip(prev, ids) if len(prev)==len(ids)
                         else ((a,b) for a in prev for b in ids))
        prev = ids
    return np.asarray(nodes), links


def _lash(alpha, cfg, scale, affine):
    """Use contiguous cross-sections only for a single, unbranched short stroke."""
    y,x = np.nonzero(alpha)
    if not 12 <= len(x) <= 12500 or max(np.ptp(x), np.ptp(y)) > 225:
        return
    if nd.label(alpha, np.ones((3,3),bool))[1] != 1 or np.count_nonzero(nd.binary_fill_holes(alpha) & (alpha==0))>2:
        return
    pts = np.column_stack((x,y)) + .5
    centre = pts.mean(0)
    axis = np.linalg.eigh(np.cov(pts.T))[1][:,1]
    basis = np.array([axis, [-axis[1], axis[0]]])
    u,v = ((pts-centre) @ basis.T).T
    length = np.ptp(u)
    if length < 7 or length < 1.52*np.ptp(v):
        return
    pitch = np.clip((5+.045*min(np.ptp(x)+1,np.ptp(y)+1))*cfg['edgeSpacing'] /
                    np.sqrt(max(.008,cfg['density']*scale)), 2.6, length/2.3)
    bins = max(4, int(length/1.7))
    pos = np.clip(((u-u.min())*(bins/length)).astype(int),0,bins-1)
    lo = np.full(bins,np.inf)
    hi = np.full(bins,-np.inf)
    np.minimum.at(lo,pos,v)
    np.maximum.at(hi,pos,v)
    if not np.isfinite(lo).all() or np.max(hi-lo)>4.2*pitch:
        return
    # A fork or a separate highlight should use the ordinary texture mesh.
    order = np.lexsort((v,pos))
    if np.any((np.diff(pos[order])==0) & (np.diff(v[order])>2.7)):
        return
    stations = u.min() + (np.arange(bins)+.5)*(length/bins)
    sigma = max(.6, pitch*bins/length*.28*cfg['smoothing'])
    lower,upper = (nd.gaussian_filter1d(a,sigma,mode='nearest') for a in (lo,hi))
    width = upper-lower+1
    mid = .5*(upper+lower)
    # Leave enough space for the two supporting edges to meet beyond the last pixel.
    reach = np.clip(.43*pitch+.29*width[[0,-1]],1.6,.17*length)
    ends = np.array([u.min()-reach[0],u.max()+reach[1]])
    tips = np.array([v[u<u.min()+1.3].mean(), v[u>u.max()-1.3].mean()])
    tips = .6*tips+.4*np.array([2*mid[0]-mid[1],2*mid[-1]-mid[-2]])
    n = max(3, int(round(length/pitch))+1)
    shoulder = min(.12*length,.32*pitch)
    side = np.linspace(u.min()+shoulder,u.max()-shoulder,n)
    # Alternate boundary and interior stations so the short triangles stay regular.
    count = max(2,int(round((n-1)*np.sqrt(cfg['detail']/.5))))
    inner = np.linspace(0.,1.,2*count+1)[1::2]*length + u.min()
    cy = np.interp(inner,stations,mid)
    widths = np.interp(inner,stations,width)
    widths[[0,-1]] = 0.
    points,links = _spine(np.c_[inner,cy],np.tile([0.,1.],(count,1)),widths,
                           pitch*np.sqrt(.5/cfg['detail']),cfg['contactOffset'])
    cap = np.c_[ends,tips]
    # Expand the adjacent boundary stations by the minimum needed to cover
    # every painted pixel centre, even at a foil-thin antialiased tip.
    banks = []
    for sign,bound in ((-1,lower),(1,upper)):
        ys = sign*np.interp(side,stations,bound) + max(1.15,cfg['outerDistance'])
        for _ in range(2):
            error = sign*v + .38 - np.interp(u,side,ys)
            idx = np.clip(np.searchsorted(side,u)-1,0,n-2)
            pad = np.zeros(n)
            np.maximum.at(pad,idx,error)
            np.maximum.at(pad,idx+1,error)
            ys += pad
        banks.append(np.c_[side,sign*ys])
    outer = np.vstack([cap[0],banks[0],cap[1],banks[1][::-1]])
    # Only shorten a side if its last triangle contains no pixel centre.
    # Keep both apices and both centre spokes throughout the repair.
    caps = [0,n+1]
    for attempt in range(3):
        total = len(outer)
        ids = np.arange(total)
        edges = np.c_[ids,np.roll(ids,-1)]
        tracks = [(total+a,total+b) for a,b in links]
        tracks.extend(((0,total),(caps[1],total+len(points)-1)))
        q = np.vstack([outer,points]) @ basis + centre
        t = _faces(q, np.vstack([edges,tracks]))
        for tip in caps:
            _fit_tip(q,t,alpha,tip,[(tip-1)%total,tip+1],pitch)
        _,peaks = weave.raster(q,t,alpha)
        if peaks.all():
            return weave.candidate((q,t,edges,np.full(total,'outer')),alpha,affine,trim_empty=False)
        drop = set(t[peaks==0].ravel()) & {(tip+d)%total for tip in caps for d in (-1,1)}
        if not drop or len(outer)-len(drop)<6:
            return
        caps[1] -= sum(i<caps[1] for i in drop)
        outer = np.delete(outer,sorted(drop),axis=0)

def _loops(t):
    edges,degree = edgelist(t)
    neighbors = {}
    for u,v in edges[degree==1]:
        neighbors.setdefault(u, []).append(v)
        neighbors.setdefault(v, []).append(u)
    if any(len(a)!=2 for a in neighbors.values()):
        return
    while neighbors:
        start = next(iter(neighbors))
        i,loop = start,[]
        while i in neighbors:
            loop.append(i)
            a,b = neighbors.pop(i)
            i = a if a in neighbors else b
        yield np.array(loop)


def _tips(q,t,pitch):
    # Evaluate the opening angle on both sides of a convex turn. Comparing
    # two arc lengths distinguishes a tapered end from a rounded cap.
    for loop in _loops(t):
        path = _closed(q[loop])
        s = _arc(path)
        step = min(pitch, s[-1]/11)
        if len(loop)<10 or step<2:
            continue
        def banks(radius):
            return [_interp(s,path,(s[:-1]+sign*radius)%s[-1]) for sign in (-1,1)]
        a,b = banks(2.5*step)
        c,d = banks(1.25*step)
        near = np.linalg.norm(c-d,axis=1)
        far = np.linalg.norm(a-b,axis=1)
        xy = q[loop]
        cross = (a[:,0]-xy[:,0])*(b[:,1]-xy[:,1])-(a[:,1]-xy[:,1])*(b[:,0]-xy[:,0])
        area = np.sum(path[:-1,0]*path[1:,1]-path[1:,0]*path[:-1,1])
        possible = (cross*area<0) & (far<2.96*step) & (near<1.84*step) & (near<.86*far)
        for i in np.argsort(near+.45*far):
            if not possible[i]:
                continue
            length = min(4.6*step,s[-1]*.24)
            yield loop,i,step,length
            distance = np.abs(s[:-1]-s[i])
            possible[np.minimum(distance,s[-1]-distance)<2*length] = False



def _fit_tip(q,faces,alpha,tip_id,shoulders,step):
    """Fit the two flanks around uncovered pixel centres, keeping a single apex."""
    from paintmesh import raster
    a,b = q[shoulders]
    tip = q[tip_id]
    # Restrict the coverage test to the immediate neighbourhood of the cap.
    lo = np.maximum(0,np.floor(np.minimum(np.minimum(a,b),tip)-.7*step).astype(int))
    hi = np.minimum(alpha.shape[::-1],np.ceil(np.maximum(np.maximum(a,b),tip)+.7*step).astype(int))
    crop = alpha[lo[1]:hi[1],lo[0]:hi[0]]
    if not crop.size:
        return
    tri = q[faces]
    mask = ((tri.max(1)>=lo)&(tri.min(1)<=hi)).all(axis=1)
    coverage,_ = raster(q-lo,faces[mask],crop)
    y,x = np.where((crop>0)&(coverage==0))
    if not len(x):
        return
    p = np.c_[x,y]+lo+.5
    # Express each missed sample in a frame along and normal to the base.
    size = np.linalg.norm(b-a)
    u = (b-a)/size
    v = np.array([-u[1],u[0]])
    if (tip-a)@v < 0:
        v = -v
    x,y = (p-a)@u, (p-a)@v
    if min(y)<=0:
        return
    # Retain samples already covered by the old fan as well: moving the
    # apex to one side can uncover paint on the other side.
    iy,ix = np.nonzero(crop)
    rel = np.c_[ix,iy]+lo+.5-a
    along,high = rel@u,rel@v
    level = (tip-a)@v
    if level<=1.e-5:
        return
    weight = high/level
    side = along-weight*((tip-a)@u)
    keep = (high>0)&(side>=0)&(side<=size*(1-weight))
    x = np.r_[x,along[keep]]
    y = np.r_[y,high[keep]]
    # Both side rays must enclose every missed pixel. A little clearance
    # avoids losing coverage again when canvas and UVs are rounded.
    left = min((x-.08)/(y+.08))
    right = max((x-size+.08)/(y+.08))
    if left<=right:
        return
    height = max((tip-a)@v, size/(left-right),max(y)+.25)
    pos = np.clip((tip-a)@u,size+right*height,left*height)
    fitted = a+pos*u+height*v
    if np.linalg.norm(fitted-tip)<1.1*step:
        q[tip_id] = fitted

def _cap(mesh,alpha,loop,i,step,length,affine,inset):
    q,t,tags,kinds = mesh
    arc = _closed(q[loop])
    s = _arc(arc)
    along = (s[:-1]-s[i]+s[-1]/2)%s[-1]-s[-1]/2
    apex = q[loop[i]]
    station = np.linspace(.72*step,length,int(round(length/step))+1)
    a,b = [_interp(s,arc,(s[i]+sign*station)%s[-1]) for sign in (-1,1)]
    mid = (a+b)*.5
    direction = mid[1]-apex
    direction /= max(1.e-8,np.linalg.norm(direction))
    if np.any(np.diff(mid[:3],axis=0)@direction <= 0):
        return
    # A short, nearly perpendicular segment across the end is a flat cap.
    # Collapse both shoulders onto one centred apex, never onto two near-coincident nodes.
    ahead = (q[loop]-apex)@direction
    flat = (np.abs(along)<1.1*step) & (ahead<.44*step)
    removed = set(loop[flat])
    # Sample across the local strand, starting from its medial path. The
    # contiguous run avoids borrowing paint from an adjacent spike.
    span = b-a
    widths = np.linalg.norm(span,axis=1)
    if np.min(widths)<.01:
        return
    normal = span/widths[:,None]
    slices = []
    for pos,axis,size in zip(mid,normal,widths):
        n = max(3,int(np.ceil(size)))
        uv = pos+np.linspace(-size*.5,size*.5,2*n+1)[:,None]*axis
        paint = nd.map_coordinates(alpha,[uv[:,1]-.5,uv[:,0]-.5],order=0,mode='constant')>0
        if not paint.any():
            if not slices:
                continue
            break
        occupied = np.flatnonzero(paint)
        left = right = occupied[np.argmin(abs(occupied-n))]
        while left>0 and paint[left-1]:left-=1
        while right<2*n and paint[right+1]:right+=1
        slices.append(((uv[left]+uv[right])/2,axis,np.linalg.norm(uv[right]-uv[left])+1))
        if size>3.5*step:
            break
    if len(slices)<3 or slices[0][2]>1.15*step:
        return
    center = np.array([row[0] for row in slices])
    axis = np.array([row[1] for row in slices])
    width = np.array([row[2] for row in slices])
    if np.max(width)<width[0]*1.15 or np.max(np.linalg.norm(np.diff(center,axis=0),axis=1))>1.8*step:
        return
    center[1:-1] = .14*center[:-2]+.72*center[1:-1]+.14*center[2:]
    # Aim at the last painted section, not the centre of an old, flat cap.
    tangent = center[0]-center[1]
    tangent /= max(1.e-8,np.linalg.norm(tangent))
    if tangent@direction > -.28:
        return
    front = max((q[loop[flat]]-center[0])@tangent)
    if front > 1.6*step:
        return
    tip = center[0] + tangent*np.clip(front+.10*step,.58*step,1.28*step)
    # Retain the surrounding triangulation, including texture constraints
    # outside the taper. Only the incident triangles are replaced.
    marked = np.zeros(len(q),bool)
    for c,w in zip(center[:-1],width):
        marked |= np.sum((q-c)**2,axis=1)<(.52*w+.37*step)**2
    marked |= np.sum((q-tip)**2,axis=1)<(.93*step)**2
    boundary,degree = edgelist(t)
    marked[boundary[degree==1]]=False
    marked[list(removed)]=True
    cut = marked[t].any(axis=1)
    if not cut.any() or cut.all():
        return
    seam,degree = edgelist(t[cut])
    seam = seam[(degree==1) & ~marked[seam].any(axis=1)]
    vertices,counts = np.unique(seam,return_counts=True)
    ends = vertices[counts==1]
    if len(ends)!=2 or counts.max()>2 or not np.all(np.isin(ends,loop)):
        return
    if np.any((q[ends]-tip)@direction<.17*step):
        return
    # At the tip the inner tracks share a single link. In the wider part
    # fan out again, stopping short of the fixed seam.
    width[0] = 0.
    points,links = _spine(center[:-1],axis[:-1],width[:-1],step,inset)
    gap = np.linalg.norm(points[:,None]-q[vertices],axis=2)
    clearance = np.where(np.isin(vertices,loop),min(1.25,.14*step),.35*step)
    ids = np.where((gap<clearance).any(axis=1))[0]
    points = points[:ids[0]] if len(ids) else points
    if len(points)<2 or np.linalg.norm(points[0]-tip)<.32*step:
        return
    m = len(vertices)
    join = np.vstack([q[vertices],tip,points])
    links = [(m+1+a,m+1+b) for a,b in links if max(a,b)<len(points)]
    edges = np.vstack([np.searchsorted(vertices,seam),
                       [[m,v] for v in np.searchsorted(vertices,ends)], [[m,m+1]],links])
    local = _faces(join,edges)
    if len(local)!=m-1+2*len(points):
        return
    index = np.r_[vertices,len(q)+np.arange(1+len(points))]
    combined = np.vstack([t[~cut],index[local]])
    used,remap = np.unique(combined.ravel(),return_inverse=True)
    faces = remap.reshape(-1,3).astype(np.int32)
    xy = np.vstack([q,tip,points])[used]
    apex_id = np.searchsorted(used,len(q))
    _fit_tip(xy,faces,alpha,apex_id,np.searchsorted(used,ends),step)
    lookup = {tuple(sorted(pair)):kind for pair,kind in zip(tags,kinds)}
    final,degree = edgelist(faces)
    labels = np.array(['outer' if n==1 else lookup.get(tuple(used[pair]),'')
                       for pair,n in zip(final,degree)])
    selected = labels!=''
    candidate,stats = weave.candidate((xy,faces,final[selected],labels[selected]),alpha,affine)
    # Reject a trim that broke the common fan or split the original seam.
    if len(candidate[0])!=len(xy) or not np.array_equal(candidate[1],faces):
        return
    incident = faces[(faces==apex_id).any(axis=1)]
    if len(incident)<2:
        return
    return candidate,stats


def hair(mesh,stats,alpha,affine,pitch,inset=1.):
    seen = []
    for loop,i,step,length in list(_tips(*mesh[:2],pitch)):
        tip = mesh[0][loop[i]]
        seen.append((tip,step,length))
    for tip,step,length in seen:
        for loop in _loops(mesh[1]):
            loc = np.where((mesh[0][loop]==tip).all(axis=1))[0]
            if not len(loc):
                continue
            try:
                ans = _cap(mesh,alpha,loop,loc[0],step,length,affine,inset)
                if ans is not None:
                    mesh,stats = ans
            except (ValueError,ArithmeticError):
                pass
            break
    return mesh,stats

def _spacing(q,t):
    edges,degree = edgelist(t)
    rim = edges[degree==1]
    return max(2.5, float(np.median(np.linalg.norm(q[rim[:,0]]-q[rim[:,1]],axis=1))))


def shape(mesh,stats,alpha,kind,cfg,scale,affine):
    """Keep the validated ordinary mesh when a tip cannot be isolated safely."""
    if kind=='eyelash':
        try:
            result = _lash(alpha,cfg,scale,affine)
            if result is not None:
                return result
        except (ValueError,ArithmeticError):
            pass
    if kind in ('hair','longHair','eyelash'):
        return hair(mesh,stats,alpha,affine,_spacing(*mesh[:2]),cfg['contactOffset'])
    return mesh,stats


def double_guard(mesh,alpha,silhouette,affine,kind,cfg,pitch,scale,*,fixed_edge=False):
    """Trace one inset of the solid silhouette. Never sample texture or the interior."""
    from paintmesh import _rings
    if not fixed_edge and kind=='eyelash':
        try:
            result = _lash(alpha,dict(cfg,detail=.5,smoothing=1),scale,affine)
            if result is not None:
                return result
        except (ValueError,ArithmeticError):
            pass
    q,t,e,k = mesh
    distance = nd.distance_transform_edt(np.pad(silhouette,1))
    inset = min(.75*distance.max(), .65+cfg['contactOffset'])
    rows = []
    for line in _rings(distance,inset):
        ring = _closed(line-1)
        arc = _arc(ring)
        n = max(1,int(round(arc[-1]/pitch)))
        if n<3:
            samples = ring[:-1].mean(axis=0,keepdims=True)
        else:
            samples = _interp(arc,ring,(np.arange(n)+.5)*(arc[-1]/n))
            samples = nd.gaussian_filter1d(samples,.42,axis=0,mode='wrap')
        rows.append(samples)
    if not rows:
        raise ValueError('Outline too narrow for two rows')
    points = np.vstack(rows)
    from scipy.spatial import cKDTree
    # Opposite sides of an inset merge on very thin strands.
    nearby = cKDTree(points).query_pairs(min(.25*pitch,1.5))
    skip = set()
    for i,j in sorted(nearby):
        if i not in skip:
            skip.add(j)
    keep = np.ones(len(points),bool)
    keep[list(skip)] = False
    inside = nd.map_coordinates(distance,[points[:,1]+.5,points[:,0]+.5],order=1)
    rail = points[keep & (inside>.15)]
    if not len(rail):
        raise ValueError('No usable inner row')
    both = np.vstack([q,rail])
    faces = _faces(both,e)
    candidate,stats = weave.candidate((both,faces,e,k),alpha,affine)
    if not fixed_edge and kind in ('hair','longHair','eyelash'):
        candidate,stats = hair(candidate,stats,alpha,affine,pitch,cfg['contactOffset'])
    edges,degree = edgelist(candidate[1])
    if len(np.unique(edges[degree==1]))==len(candidate[0]):
        raise ValueError('No inner row formed. Try Single row.')
    return candidate,stats
