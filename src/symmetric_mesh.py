"""Reflect a constrained half-mesh, including edge tags and face incidence."""
import numpy as np
import triangle
from scipy.spatial import cKDTree

import weave
from paintmesh import edgelist, orient, raster
from _native_mesh import _validate_intersections


def _half(mesh, axis, center, side, gap, fill_blank):
    q,t,links,roles=mesh
    edges,count=edgelist(t)
    tags={tuple(sorted(pair)):str(tag) for pair,tag in zip(links,roles)}
    for edge in edges[count==1]:
        tags.setdefault(tuple(edge),'outer')
    distance=(q[:,axis]-center)*side
    scale=cKDTree(q).query(q,2)[0][:,1]
    on=np.abs(distance)<1.e-6
    # The original rails can cross at very different angles. Merge a point
    # that almost meets the axis with its own crossing, never with another rail.
    crossings=[]
    for a,b in edges:
        if distance[a]*distance[b]>=0 or on[a] or on[b]:
            continue
        kind=tags.get((a,b))
        # Only split protected rails and guides when blank fill is off.
        # The second cut of a double mirror also splits the first boundary,
        # retaining the shared centre required by the four quadrants.
        if kind is None and not fill_blank:
            continue
        if distance[a]<0:
            a,b=b,a
        u=distance[a]/(distance[a]-distance[b])
        y=q[a,1-axis]+u*(q[b,1-axis]-q[a,1-axis])
        crossings.append((kind is None,abs(distance[a]),a,b,y,kind))

    points=[]
    constraints={}
    axis_nodes={}
    def node(y):
        key=round(float(y),6)
        if key not in axis_nodes:
            axis_nodes[key]=len(points)
            points.append((center,y) if axis==0 else (y,center))
        return axis_nodes[key]
    mapping={}
    for a in np.flatnonzero(on):
        mapping[a]=node(q[a,1-axis])
    for free,d,a,b,y,kind in sorted(crossings):
        if not free and d<gap*scale[a] and a not in mapping:
            mapping[a]=node(y)
    constrained={i for pair in tags for i in pair}
    for a in np.flatnonzero((distance>0)&~on):
        if a not in mapping and a not in constrained and distance[a]<gap*scale[a]:
            mapping[a]=node(q[a,1-axis])
        if a not in mapping:
            mapping[a]=len(points)
            points.append(tuple(q[a]))
    for free,d,a,b,y,kind in sorted(crossings):
        if free:
            # Sparse interiors need a few axis supports; avoid inserting
            # a separate support at every triangle/axis intersection.
            if a in mapping and points[mapping[a]][axis]==center:
                continue
            if abs(y-q[a,1-axis])<.38*scale[a] and d<.38*scale[a]:
                continue
            if any(abs(old-y)<.72*min(scale[a],scale[b]) for old in axis_nodes):
                continue
            node(y)
        else:
            i,j=mapping[a],node(y)
            if i!=j:
                constraints[tuple(sorted((i,j)))]=kind
    for (a,b),kind in tags.items():
        if a in mapping and b in mapping and mapping[a]!=mapping[b]:
            constraints[tuple(sorted((mapping[a],mapping[b])))]=kind
    if len(points)<3:
        raise ValueError('Insufficient symmetry points')
    args=dict(vertices=np.asarray(points,dtype=float))
    if constraints:
        args['segments']=np.array(list(constraints),dtype=np.int32)
    data=triangle.triangulate(args,'pcQ' if constraints else 'cQ')
    if 'triangles' not in data:
        raise ValueError('Cannot split region')
    points=data['vertices']
    faces=data['triangles']
    face_area=orient(points,faces)
    faces=faces[face_area>1.e-6]
    if not len(faces):
        raise ValueError('No complete symmetric faces')
    return points,faces,constraints


def _reflect(half,axis,center):
    left,faces,tags=half
    snap=np.abs(left[:,axis]-center)<=1.e-6
    left[snap,axis]=center
    off=np.flatnonzero(~snap)
    pair=np.arange(len(left))
    pair[off]=len(left)+np.arange(len(off))
    right=left[off].copy()
    right[:,axis]=2*center-right[:,axis]
    q=np.vstack([left,right])
    t=np.vstack([faces,pair[faces[:,[0,2,1]]]])
    for (a,b),tag in list(tags.items()):
        tags[tuple(sorted((pair[a],pair[b])))]=tag
    return q,t,tags


def _join_axis(q,t,links,axis,center):
    """Undo a split through the middle of a rail on the mirror plane.

    A split is needed to build a half-mesh. After reflection two matching
    half triangles can share a single base across the axis. Only merge a
    straight pair with the same role, no other guides and no side branches.
    """
    on=np.abs(q[:,axis]-center)<1.e-6
    rings={}
    for (a,b),role in links.items():
        if on[a]:rings.setdefault(a,[]).append((b,role))
        if on[b]:rings.setdefault(b,[]).append((a,role))
    drop=np.zeros(len(t),bool)
    added=[]
    links=links.copy()
    for i,edges in rings.items():
        if len(edges)!=2:continue
        (a,role),(b,second)=edges
        if role not in ('outer','rim','inner') or role!=second or on[a] or on[b]:continue
        span=abs(q[a,axis]-q[b,axis])
        if span<1.e-6 or abs(q[a,axis]+q[b,axis]-2*center)>1.e-5:continue
        if abs(q[i,1-axis]-q[a,1-axis])>min(.65,.06*span):continue
        mask=(t==i).any(axis=1)
        if drop[mask].any():continue
        fan=t[mask]
        if len(fan)!=(2 if role=='outer' else 4):continue
        tips=np.unique(fan[on[fan] & (fan!=i)])
        if len(tips)*2!=len(fan) or len(np.unique(fan))!=len(tips)+3:continue
        height=q[tips,1-axis]-q[a,1-axis]
        if np.min(abs(height))<.24*span or (len(tips)==2 and height.prod()>=0):continue
        faces=np.array([(a,b,k) for k in tips],dtype=np.int32)
        neg=orient(q,faces)<0
        faces[neg]=faces[neg][:,[1,0,2]]
        drop|=mask
        added.extend(faces)
        for j in (a,b):del links[tuple(sorted((i,j)))]
        links[tuple(sorted((a,b)))]=role
    if not added:return q,t,links
    faces=np.vstack([t[~drop],added])
    used,inv=np.unique(faces.ravel(),return_inverse=True)
    remap=np.full(len(q),-1,dtype=np.int32)
    remap[used]=np.arange(len(used))
    links={(remap[a],remap[b]):role for (a,b),role in links.items()}
    return q[used],inv.reshape(-1,3).astype(np.int32),links


def _mirror(half,alpha,transform,axis,center,uv_map,other=None):
    q,t,tags=_reflect(half,axis,center)
    copies=2
    if other is not None:
        q,t,tags=_reflect((q,t,tags),1-axis,other)
        copies=4
    # Keep twins together. A one-sided trim could make the points look
    # mirrored yet silently leave a different edge or a hole on one side.
    rounded=weave.rounded(q,transform)
    _,ink=raster(rounded,t,alpha)
    if uv_map is not None:
        matrix,shift=uv_map
        uv=(rounded@matrix+shift).astype(np.float32).astype(float)
        decoded=(uv-shift)@np.linalg.inv(matrix)
        _,tex=raster(decoded,t,alpha,epsilon=1.e-10)
        ink=np.minimum(ink,tex)
    keep=np.all(ink.reshape(copies,-1)>0,axis=0)
    if not keep.any():
        raise ValueError('No visible symmetric faces')
    used,inv=np.unique(t[np.tile(keep,copies)].reshape(-1),return_inverse=True)
    q=q[used]
    t=inv.reshape(-1,3).astype(np.int32)
    links={}
    edges,counts=edgelist(t)
    for edge,degree in zip(edges,counts):
        tag=tags.get(tuple(used[edge]))
        if tag or degree==1:
            links[tuple(edge)]=tag or 'outer'
    def validate(q,t,links):
        mesh=(q,t,np.asarray(list(links),dtype=np.int32).reshape(-1,2),np.asarray(list(links.values())))
        actual,stats=weave.check(mesh,alpha,transform,uv_map=uv_map)
        _validate_intersections(actual[0].tolist(),t.tolist())
        return mesh,stats
    joined=_join_axis(q,t,links,axis,center)
    if other is not None:
        joined=_join_axis(*joined,1-axis,other)
    if len(joined[0])<len(q):
        try:
            return validate(*joined)
        except ValueError:
            # Keep the original split when a straight chord cuts into paint.
            pass
    return validate(q,t,links)


def symmetric(mesh,im,transform,axis,center,*,uv_map=None,fill_blank=True):
    """Use x for left-right, y for top-bottom. Center is in image-edge pixels."""
    if axis not in ('x','y') or not np.isfinite(center):
        raise ValueError('Invalid axis')
    axis=int(axis=='y')
    alpha=np.asarray(im.getchannel('A'))
    best=None
    for gap in (.34,.52,.21,0.):
        for side in (1,-1):
            try:
                half=_half(mesh,axis,center,side,gap,fill_blank)
                result=_mirror(half,alpha,transform,axis,center,uv_map)
            except (ArithmeticError,ValueError,RuntimeError,IndexError):
                continue
            stats=result[1]
            score=(stats['minimum']<5,stats['thin']/stats['faces'],-stats['minimum'],-stats['median'])
            if best is None or score<best[0]:
                best=(score,result)
        if best is not None and best[1][1]["minimum"]>=10:
            break
    if best is not None:
        return best[1]
    raise ValueError('Cannot preserve coverage with symmetry')


def symmetric_both(mesh, im, transform, center_x, center_y, *, uv_map=None, fill_blank=True):
    """Make all four quadrants from a single triangulation."""
    if not np.isfinite([center_x,center_y]).all():
        raise ValueError('Invalid center')
    alpha=np.asarray(im.getchannel('A'))
    best=None
    for gap in (.34,.52,.21,0.):
        for sx in (1,-1):
            try:
                q,t,tags=_half(mesh,0,center_x,sx,gap,fill_blank)
            except (ArithmeticError,ValueError,RuntimeError,IndexError):
                continue
            half=(q,t,np.asarray(list(tags),dtype=np.int32).reshape(-1,2),np.asarray(list(tags.values())))
            for sy in (1,-1):
                try:
                    quarter=_half(half,1,center_y,sy,gap,fill_blank)
                    result=_mirror(quarter,alpha,transform,1,center_y,uv_map,other=center_x)
                except (ArithmeticError,ValueError,RuntimeError,IndexError):
                    continue
                stats=result[1]
                score=(stats['minimum']<5,stats['thin']/stats['faces'],-stats['minimum'],-stats['median'])
                if best is None or score<best[0]:
                    best=(score,result)
        if best is not None and best[1][1]["minimum"]>=10:
            break
    if best is not None:
        return best[1]
    raise ValueError('Cannot preserve both axes')
