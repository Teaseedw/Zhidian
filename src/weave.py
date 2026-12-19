"""Geometry choices and precision checks shared between preview and write."""
import numpy as np
import profiles
import inkrail
from paintmesh import classify, generate, raster, orient, edgelist
from strokes import candidates

CATEGORIES={**profiles.CATEGORIES,'auto':'自动'}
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
        raise ValueError('布点超出可编辑范围，请调低密度')
    if len(np.unique(q,axis=0))!=len(q) or np.min(orient(q,t)) < 1.e-6:
        raise ValueError('工程精度下有重复点或无效面，请微调密度')
    edges,degree=edgelist(t)
    if degree.max()>2 or len(np.unique(t))!=len(q):
        raise ValueError('出现重叠连边或孤立点')
    cov,peak=raster(q,t,alpha)
    if uv_map is not None:
        # Face edges can fall exactly on pixel centers. Test the serialized
        # float32 UVs independently from the canvas-space vertex positions.
        matrix,shift=uv_map
        uv=(q@matrix+shift).astype(np.float32).astype(float)
        decoded=(uv-shift)@np.linalg.inv(matrix)
        if np.max(np.abs(decoded-q))>.01 or np.min(orient(decoded,t))<=0:
            raise ValueError('贴图坐标精度不足，请检查原图和网格')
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
        raise ValueError(f'有 {lost} 个非透明像素中心未覆盖，{empty} 个空面')
    inkrail.check_rails((q,t,e,k),alpha)
    stats=summary(q,t)
    stats.update(lost=lost,empty=empty,guides=int(np.sum(k=='guide')))
    return (q,t,e,k),stats


def candidate(mesh, alpha, transform):
    from _native_mesh import _validate_intersections
    out, stats = check(mesh, alpha, transform, trim_empty=True)
    q,t=out[:2]
    vertices=q if transform is None else (q@transform[:2]+transform[2]).astype(np.float32)
    try:
        _validate_intersections(vertices.tolist(),t.tolist())
    except ValueError as exc:
        raise ValueError('护边在工程精度下发生交叉或重叠') from exc
    return out,stats


def build(im, path, opts, transform=None):
    category=opts.get('category','auto')
    if not isinstance(category,str) or category not in CATEGORIES:
        raise ValueError("请检查图层类型")
    profile=profiles.from_job(opts)
    rows=profile['params']['rows']
    scale=opts.get('densityScale',1.)
    alpha=np.asarray(im.getchannel('A'))
    if not alpha.any():
        raise ValueError("该图层全透明")
    errors=[]
    if category in ('auto','stroke'):
        # Use stroke overrides only if the geometry really is an ink curve.
        cfg=profiles.for_category(profile,'stroke')
        for m,typ in candidates(alpha,rows,cfg['density']*scale,category=='stroke',
                                rgba=np.asarray(im),
                                smoothing=cfg['smoothing'],stroke_spacing=cfg['strokeSpacing'],
                                stroke_margin=cfg['strokeMargin'],
                                contact_offset=cfg['contactOffset'],outer_distance=cfg['outerDistance'],
                                inner_distance=cfg['innerDistance']):
            try:
                mesh,stats=candidate(m,alpha,transform)
                stats['type']=typ
                stats['category']='stroke'
                return mesh,stats
            except ValueError as exc:
                errors.append(str(exc))
        if category=='stroke':
            raise ValueError('未找到连续且完整覆盖原画的笔画，请尝试自动类型或其他密度')
    kind=classify(path,category)
    cfg=profiles.for_category(profile,kind)
    for adjust in [1.,1.09,.94]:
        try:
            m=generate(im,path,rows,cfg['density']*scale*adjust,cfg['detail'],kind,
                       edge_spacing=cfg['edgeSpacing'],edge_gap=cfg['edgeGap'],
                       smoothing=cfg['smoothing'],
                       sensitivity=cfg['guideSensitivity']*max(.5,cfg['textureWeight']**.45),
                       fill_spacing=cfg['fillSpacing'],fill_blank=cfg['fillBlank'],
                       texture_weight=cfg['textureWeight'],
                       contact_offset=cfg['contactOffset'],outer_distance=cfg['outerDistance'],
                       inner_distance=cfg['innerDistance'])
            mesh,stats=candidate(m,alpha,transform)
            stats['type']=CATEGORIES[kind]
            stats['category']=kind
            stats['adjust']=adjust
            return mesh,stats
        except (ValueError,IndexError,ArithmeticError) as exc:
            errors.append(str(exc))
    raise ValueError(errors[-1] if errors else '未找到覆盖完整的网格')


def refine_cutout(im, source, generated, transform):
    """Retain a shared texture's original clipping edges in every keyform.

    Only insert candidate points strictly inside each old face. A child triangle
    inherits a single affine key transformation, even along a sharp bend.
    """
    from scipy.spatial import Delaunay
    q,t=source
    vertices=list(q)
    result=[]
    points=generated[0]
    for face in t:
        a,b,c=q[face]
        uv=(points-a)@np.linalg.inv(np.array([b-a,c-a]))
        accept=(uv.min(axis=1)>.075)&(uv.sum(axis=1)<.925)
        interior=points[accept]
        if not len(interior):
            result.append(face)
            continue
        n=len(vertices)
        vertices.extend(interior)
        indices=np.r_[face,np.arange(n,len(vertices))]
        local=np.vstack([a,b,c,interior])
        result.extend(indices[Delaunay(local).simplices])
    q,t=np.asarray(vertices),np.asarray(result,dtype=np.int32)
    neg=orient(q,t)<0
    t[neg]=t[neg][:,[0,2,1]]
    edges,count=edgelist(t)
    rim=edges[count==1]
    return candidate((q,t,rim,np.full(len(rim),'outer')),np.asarray(im.getchannel('A')),transform)
