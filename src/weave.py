"""Geometry choices and precision checks shared between preview and write."""
import numpy as np
import profiles
import inkrail
from paintmesh import classify, generate, raster, orient, edgelist
from strokes import candidates, _shoulders

CATEGORIES={**profiles.CATEGORIES,'auto':'Auto'}
def summary(q,t):
    pp=q[t]
    u=pp[:,[1,2,0]]-pp
    v=pp[:,[2,0,1]]-pp
    angle=np.degrees(np.arctan2(np.abs(u[:,:,0]*v[:,:,1]-u[:,:,1]*v[:,:,0]),(u*v).sum(axis=2))).min(axis=1)
    return dict(points=len(q),faces=len(t),thin=int((angle<10.).sum()),
                median=round(float(np.median(angle)),1),minimum=round(float(np.min(angle)),1))


def rounded(xy, affine):
    # Evaluate the same layout after rounding in editor canvas space.
    if affine is None:
        return xy.astype(np.float32).astype(float)
    return ((xy @ affine[:2]+affine[2]).astype(np.float32).astype(float)-affine[2])@np.linalg.inv(affine[:2])


def check(mesh, alpha, transform, *, trim_empty=False, uv_map=None):
    q,t,e,k=mesh
    q=rounded(q,transform)
    if len(q)>32767 or len(q)<3 or len(t)==0 or not np.isfinite(q).all():
        raise ValueError('Too many vertices. Reduce density.')
    if len(np.unique(q,axis=0))!=len(q) or np.min(orient(q,t)) < 1.e-6:
        raise ValueError('Duplicate points or invalid faces. Adjust density.')
    edges,degree=edgelist(t)
    if degree.max()>2 or len(np.unique(t))!=len(q):
        raise ValueError('Overlapping edges or isolated vertices')
    cov,peak=raster(q,t,alpha)
    if uv_map is not None:
        # Face edges can fall exactly on pixel centers. Test the serialized
        # float32 UVs independently from the canvas-space vertex positions.
        matrix,shift=uv_map
        uv=(q@matrix+shift).astype(np.float32).astype(float)
        decoded=(uv-shift)@np.linalg.inv(matrix)
        if np.max(np.abs(decoded-q))>.01 or np.min(orient(decoded,t))<=0:
            raise ValueError('Insufficient UV precision. Check art and mesh.')
        inkrail.check_rails((decoded,t,e,k),alpha)
        tex,ink=raster(decoded,t,alpha,epsilon=1.e-10)
        cov &= tex
        peak=np.minimum(peak,ink)
    lost=int(np.count_nonzero((cov==0)&(alpha>0)))
    empty=int(np.count_nonzero(peak==0))
    if trim_empty and empty and not lost and empty<len(t):
        # The float32 round trip can move a subpixel rim off its last pixel.
        # Trim only automatic candidates, then recompute coverage and edge tags.
        used,inv=np.unique(t[peak>0].reshape(-1),return_inverse=True)
        faces=inv.reshape(-1,3).astype(np.int32)
        remap=np.full(len(q),-1,int)
        remap[used]=np.arange(len(used))
        tags={tuple(sorted(pair)):kind for pair,kind in zip(remap[e],k)}
        edges,counts=edgelist(faces)
        kept={tuple(v):('outer' if n==1 else tags.get(tuple(v),''))
              for v,n in zip(edges,counts) if n==1 or tuple(v) in tags}
        return check((q[used],faces,np.array(list(kept),dtype=np.int32).reshape(-1,2),
                      np.asarray(list(kept.values()))),alpha,transform,uv_map=uv_map)
    if lost or empty:
        raise ValueError(f'Found  {lost}  uncovered pixels, {empty}  empty faces')
    inkrail.check_rails((q,t,e,k),alpha)
    stats=summary(q,t)
    stats.update(lost=lost,empty=empty,guides=int(np.sum(k=='guide')))
    return (q,t,e,k),stats


def candidate(mesh, alpha, transform, *, trim_empty=True):
    from _native_mesh import _validate_intersections
    out, stats = check(mesh, alpha, transform, trim_empty=trim_empty)
    q,t=out[:2]
    vertices=q if transform is None else (q@transform[:2]+transform[2]).astype(np.float32)
    try:
        _validate_intersections(vertices.tolist(),t.tolist())
    except ValueError as exc:
        raise ValueError('Crossed or overlapping edges') from exc
    return out,stats


def build(im, path, opts, transform=None):
    category=opts.get('category','auto')
    if not isinstance(category,str) or category not in CATEGORIES:
        raise ValueError("Check layer type")
    profile=profiles.from_job(opts)
    rows=profile['params']['rows']
    scale=opts.get('densityScale',1.)
    edge_scale=opts.get('edgeScale',scale)
    span=opts.get('paintedSpan')
    alpha=np.asarray(im.getchannel('A'))
    if not alpha.any():
        raise ValueError("Transparent layer")
    errors=[]
    if category in ('auto','stroke'):
        # Use stroke overrides only if the geometry really is an ink curve.
        cfg=profiles.for_category(profile,'stroke')
        for m,typ in candidates(alpha,rows,cfg['density']*scale,category=='stroke',
                                rgba=np.asarray(im),path=path,row_density=cfg['density']*edge_scale,
                                smoothing=cfg['smoothing'],stroke_spacing=cfg['strokeSpacing'],
                                stroke_margin=cfg['strokeMargin'],
                                contact_offset=cfg['contactOffset'],outer_distance=cfg['outerDistance'],
                                inner_distance=cfg['innerDistance']):
            try:
                supported=_shoulders(m,alpha)
                try:
                    mesh,stats=candidate(supported,alpha,transform,trim_empty=False)
                except ValueError:
                    if len(supported[0])==len(m[0]):raise
                    mesh,stats=candidate(m,alpha,transform,trim_empty=False)
                stats['type']=typ
                stats['category']='stroke'
                return mesh,stats
            except ValueError as exc:
                errors.append(str(exc))
        if category=='stroke':
            raise ValueError('No continuous stroke. Try Auto or change density.')
    kind=classify(path,category,span)
    if opts.get('identifyOnly'):return None,dict(category=kind)
    cfg=profiles.for_category(profile,kind)
    for adjust in [1.,1.09,.94]:
        try:
            m=generate(im,path,rows,cfg['density']*scale*adjust,cfg['detail'],kind,
                       edge_density=cfg['density']*edge_scale*adjust,span=span,
                       edge_spacing=cfg['edgeSpacing'],edge_gap=cfg['edgeGap'],
                       smoothing=cfg['smoothing'],
                       sensitivity=cfg['guideSensitivity']*max(.5,cfg['textureWeight']**.45),
                       fill_spacing=cfg['fillSpacing'],fill_blank=cfg['fillBlank'],
                       texture_weight=cfg['textureWeight'],
                       contact_offset=cfg['contactOffset'],outer_distance=cfg['outerDistance'],
                       inner_distance=cfg['innerDistance'])
            mesh,stats=candidate(m,alpha,transform)
            import layer_scope, tip_shape
            mesh,stats=tip_shape.shape(mesh,stats,alpha,kind,cfg,edge_scale*adjust,transform)
            mesh,stats=layer_scope.protect_holes(mesh,stats,alpha,transform)
            stats['type']=CATEGORIES[kind]
            stats['category']=kind
            stats['adjust']=adjust
            return mesh,stats
        except (ValueError,IndexError,ArithmeticError) as exc:
            errors.append(str(exc))
    raise ValueError(errors[-1] if errors else 'Incomplete mesh coverage')


def _clip_inside(points, segments, clearance=0.):
    # Even/odd works for multiple islands, nested holes and either winding.
    x,y=points.T
    inside=np.zeros(len(points),bool)
    near=np.zeros(len(points),bool)
    for (a,b),(c,d) in segments:
        u,v=c-a,d-b
        if v:
            inside^=((y>b)!=(y>d)) & (x < a+(y-b)*(u/v))
        if clearance:
            den=u*u+v*v
            if den==0:raise ValueError('Repeated crop vertex')
            s=np.clip(((x-a)*u+(y-b)*v)/den,0.,1.)
            near|=(x-a-s*u)**2+(y-b-s*v)**2 < clearance**2
    return inside & ~near


def refine_cutout(im, source, generated, transform, pins=()):
    """Rebuild inside a fixed clipping outline, independent of old interior faces."""
    import triangle
    from scipy.spatial import cKDTree
    from _native_mesh import _validate_intersections
    old,faces=source
    if any(type(i)!=int or not 0<=i<len(old) for i in pins) or len(set(pins))!=len(pins):
        raise ValueError('Invalid glue index')
    _validate_intersections(old.tolist(),faces.tolist())
    edges,count=edgelist(faces)
    rim=edges[count==1]
    if not len(rim) or count.max()>2:raise ValueError('Invalid crop boundary')
    # Use a canonical order so repeated applications (including reordered
    # source triangles after a save) feed exactly the same constraints.
    fixed=np.union1d(rim.ravel(),np.asarray(pins,dtype=int))
    fixed=fixed[np.lexsort((old[fixed,1],old[fixed,0]))]
    index=np.full(len(old),-1,int)
    index[fixed]=np.arange(len(fixed))
    boundary=np.unique(np.sort(index[rim],axis=1),axis=0)
    fixed=old[fixed]
    segments=fixed[boundary]
    pitch=np.median(np.linalg.norm(segments[:,1]-segments[:,0],axis=1))
    points=rounded(generated[0],transform)
    points=points[cKDTree(fixed).query(points)[0]>max(.3,.28*pitch)]
    points=points[_clip_inside(points,segments,max(.15,.10*pitch))]
    vertices=np.vstack([fixed,points])
    if len(vertices)>32767:raise ValueError('Too many vertices. Reduce density.')
    data=triangle.triangulate(dict(vertices=vertices,segments=boundary.astype(np.int32)),'pQ')
    if 'triangles' not in data or not np.array_equal(data['vertices'],vertices):
        raise ValueError('Cannot preserve crop')
    t=data['triangles']
    t=t[_clip_inside(vertices[t].mean(axis=1),segments)]
    if not len(t):raise ValueError('No usable faces in crop')
    alpha=np.asarray(im.getchannel('A'))
    mesh,stats=candidate((vertices,t,boundary,np.full(len(boundary),'outer')),alpha,transform)
    q,t=mesh[:2]
    edges,count=edgelist(t)
    if not np.array_equal(q[:len(fixed)],rounded(fixed,transform)) or not np.array_equal(edges[count==1],boundary):
        raise ValueError('Crop or glue changed. Keeping original.')
    return mesh,stats
