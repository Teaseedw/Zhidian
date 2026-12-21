"""Continue a contact row down a painted tip that only has outside vertices."""
import numpy as np
from scipy import ndimage as nd
from scipy.spatial import cKDTree
import triangle
import inkrail
from paintmesh import _arc, _interp, _thin, chains, edgelist, orient, raster


def _tip_paths(alpha,centres,pitch):
    # Limit thinning to the vicinity of bare triangles. Do not skeletonize
    # a whole body layer or draw a second centreline in an already meshed lock.
    h,w=alpha.shape
    cell=max(6,int(np.ceil(1.35*pitch)))
    occupied=np.zeros(((h-1)//cell+1,(w-1)//cell+1),bool)
    x,y=np.clip(centres,[0,0],[w-1,h-1]).astype(int).T//cell
    occupied[y,x]=True
    lab,_=nd.label(nd.maximum_filter(occupied,3),np.ones((3,3),bool))
    seen=cKDTree(centres)
    for sy,sx in nd.find_objects(lab):
        x0,y0=cell*sx.start,cell*sy.start
        x1,y1=min(w,cell*sx.stop),min(h,cell*sy.stop)
        a=alpha[y0:y1,x0:x1]
        if not a.any():continue
        core=(a>.34*nd.maximum_filter(a,11)) & (a>.045*a.max())
        sk=_thin(core,min(18,max(4,int(.8*pitch))))
        # Broad interior plateaus are not branches. Avoid enumerating them.
        sk&=~nd.binary_erosion(sk)
        degree=nd.convolve(sk.astype(np.uint8),np.ones((3,3),np.uint8),mode='constant')
        for path in chains(sk):
            for branch in (path,path[::-1]):
                start=branch[0]
                if degree[int(start[1]),int(start[0])]!=2:continue
                if ((x0 and start[0]<2) or (y0 and start[1]<2) or
                    (x1<w and start[0]>a.shape[1]-2) or (y1<h and start[1]>a.shape[0]-2)):continue
                if seen.query(start+[x0,y0])[0]>.95*pitch:continue
                yield branch+[x0,y0]


def _stations(path,interior,pitch,alpha):
    length=_arc(path)
    if length[-1]<.7*pitch:return
    # Measure distances on the bend, not the straight chord back to the stem.
    smooth=nd.gaussian_filter1d(path,min(2.,pitch*.14),axis=0,mode='nearest')
    smooth[0]=path[0]
    distance,roots=interior.query(smooth)
    if distance[0]<.70*pitch:return
    near=np.flatnonzero(distance<.57*pitch)
    if not len(near):return
    stop=near[0]
    root=roots[stop]
    for j in range(stop,min(len(path),stop+int(pitch))):
        if roots[j]!=root or distance[j]>distance[stop]:break
        stop=j
    end=interior.data[root]
    trail=np.vstack((smooth[:stop+1],end))
    arc=_arc(trail)
    if arc[-1]<.74*pitch:return
    n=max(1,int(round(arc[-1]/(.68*pitch))))
    # Faint ends need both sides of the last fan to contain paint. Pull the
    # endpoint a small distance along the stroke if the very last texel fails.
    for back in (.35,min(1.6,pitch*.15),min(3.2,pitch*.26)):
        for count in (n,n+1):
            q=_interp(arc,trail,np.linspace(back,arc[-1],count+1))
            if np.min(np.linalg.norm(np.diff(q,axis=0),axis=1))<.32*pitch:continue
            if interior.query(q[:-1])[0].min()<.32*pitch:continue
            if inkrail.spill(alpha,q[:-1],q[1:]).any():continue
            yield q[:-1],root


def _insert(mesh,points,root,alpha,pitch):
    q,t,tagged,kinds=mesh
    # Replace a small patch only. Its perimeter, the other tips, and every
    # existing constrained edge are fixed. No candidate may split a guide.
    close=cKDTree(points).query(q)[0]
    if np.min(close)<max(1.,pitch*.20):return
    patch=(close[t]<1.38*pitch).any(axis=1)
    if not patch.any():return
    ids,inv=np.unique(t[patch].ravel(),return_inverse=True)
    local=inv.reshape(-1,3).astype(np.int32)
    if root not in ids:return
    edges,counts=edgelist(local)
    locks={tuple(sorted(pair)) for pair in tagged}
    frozen=np.asarray([edge for edge,c in zip(edges,counts)
                       if c==1 or tuple(ids[edge]) in locks],np.int32)
    chain=np.r_[np.arange(len(ids),len(ids)+len(points)),np.searchsorted(ids,root)]
    segments=np.vstack([frozen,np.c_[chain[:-1],chain[1:]]]).astype(np.int32)
    pts=np.vstack([q[ids],points])
    result=triangle.triangulate(dict(vertices=pts,segments=segments),'pQ')
    if 'triangles' not in result or len(result['vertices'])!=len(pts):return
    new=result['triangles']
    if len(new)!=len(local)+2*len(points):return
    area=orient(pts,new)
    if np.min(area)<1.e-5 or not np.isclose(area.sum(),orient(q,t[patch]).sum()):return
    added=new[(new>=len(ids)).any(axis=1)]
    if len(added)==0:return
    a,b,c=pts[added].transpose(1,0,2)
    lengths=np.stack([np.linalg.norm(x-y,axis=1) for x,y in ((a,b),(a,c),(b,c))])
    if np.min(orient(pts,added)/np.prod(np.sort(lengths,axis=0)[1:],axis=0))<.11:return
    low=np.maximum(0,np.floor(pts.min(0)-1)).astype(int)
    x,y=np.ceil(pts.max(0)+1).astype(int)
    _,ink=raster(pts-low,new,alpha[low[1]:y,low[0]:x])
    if not ink.all():return
    mapping=np.r_[ids,np.arange(len(q),len(q)+len(points))]
    links=mapping[chain]
    return (np.vstack([q,points]),np.vstack([t[~patch],mapping[new]]).astype(np.int32),
            np.vstack([tagged,np.sort(np.c_[links[:-1],links[1:]],axis=1)]).astype(np.int32),
            np.hstack([kinds,np.full(len(points),'rim')]))


def _brace_ends(mesh,alpha,pitch):
    # A short lash can finish before its skeleton contains a full step.
    # Connect the paint inside the last cap to both the spine and the apex.
    q,t,edges,kinds=mesh
    outer=np.zeros(len(q),bool)
    outer[edges[kinds=='outer']]=True
    freq=np.bincount(t.ravel(),minlength=len(q))
    tips=t[outer[t].all(axis=1)&(freq[t]==1).any(axis=1)]
    if not len(tips):return mesh
    for face in tips:
        pin=face[freq[face]==1]
        if len(pin)!=1:continue
        apex=pin[0]
        q,t=mesh[:2]
        if np.sum(t==apex)!=1:continue
        a,b=face[face!=apex]
        mate=t[(t==a).any(axis=1)&(t==b).any(axis=1)&~(t==apex).any(axis=1)]
        if len(mate)!=1:continue
        root=next(v for v in mate[0] if v!=a and v!=b)
        if root>=len(outer) or outer[root]:continue
        axis=q[apex]-q[root]
        length=np.linalg.norm(axis)
        if length<.85*pitch or length>2.6*pitch:continue
        axis/=length
        low=np.maximum(np.floor(q[[a,b,root,apex]].min(0)).astype(int),0)
        x,y=np.ceil(q[[a,b,root,apex]].max(0)).astype(int)
        if x<=low[0] or y<=low[1]:continue
        crop=alpha[low[1]:y,low[0]:x]
        iy,ix=np.nonzero(crop)
        xy=np.c_[ix,iy]+low+.5
        run=(xy-q[root])@axis
        across=(xy-q[root])@[-axis[1],axis[0]]
        possible=(run>.31*length)&(run<.73*length)&(np.abs(across)<.25*length)
        if not possible.any():continue
        # Prefer the centre of painted ink, with room for two terminal faces.
        weights=crop[iy,ix]*possible
        for fraction in (.50,.57,.43):
            density=weights*np.exp(-.5*((run/length-fraction)/.075)**2)
            pt=np.average(xy,axis=0,weights=density)
            if inkrail.spill(alpha,pt[None],q[[root]]).any():continue
            trial=_insert(mesh,pt[None],root,alpha,pitch)
            if trial is None:continue
            tri=trial[1]
            if not ((tri==apex).any(axis=1)&(tri==len(q)).any(axis=1)).any():continue
            mesh=trial
            break
    return mesh


def extend(mesh,alpha,pitch):
    q,t,edges,kinds=mesh
    rim=edges[kinds=='outer']
    outside=np.isin(np.arange(len(q)),rim)
    if outside.all() or not len(rim):return mesh
    bare=t[outside[t].all(axis=1)]
    flank=rim[np.isin(rim,bare).any(axis=1)] if len(bare) else rim
    if not len(flank):return mesh
    spacing=float(np.median(np.linalg.norm(q[flank[:,0]]-q[flank[:,1]],axis=1)))
    spacing=float(np.clip(spacing,3.,max(4.,pitch)))
    ids=np.flatnonzero(~outside)
    interior=cKDTree(q[ids])
    # A short taper can also end in just one long fan from the final
    # contact vertex. Include open sectors with no nearby contact points.
    mid=q[rim].mean(axis=1)
    wide=interior.query(mid)[0]>.93*spacing
    centres=np.vstack((q[bare].mean(axis=1),mid[wide]))
    if not len(centres):return mesh
    for path in _tip_paths(alpha,centres,spacing):
        for points,root in _stations(path,interior,spacing,alpha):
            updated=_insert(mesh,points,ids[root],alpha,spacing)
            if updated is not None:
                mesh=updated
                break
    return _brace_ends(mesh,alpha,spacing)
