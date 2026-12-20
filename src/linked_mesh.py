"""Geometry shared by the file worker and live selection. All points use source pixels."""
import re
import numpy as np
from scipy.ndimage import distance_transform_edt, binary_erosion
from scipy.spatial import cKDTree
import triangle
import meshpolicy
import symmetry
import weave


def _leaf(path):
    return path.rsplit('/',1)[-1].strip().lower()


def is_skin(path):
    leaf=_leaf(path)
    return bool(re.search(r'脸底|脸皮|脸肤|脸部底色|面皮|顔肌|face[ _-]?(?:skin|base)',leaf)
                and not re.search(r'遮罩|蒙版|阴影|高光|线稿|mask|shadow',leaf))


def _outline(path):
    leaf=_leaf(path)
    return (bool(re.search(r'脸线|脸部轮廓|脸轮廓|顔線|face[ _-]?(?:line|outline)',leaf))
            and not re.search(r'遮罩|蒙版|阴影|mask|shadow',leaf))


def _map(points,src,dst):
    canvas=(points@src[:2]+src[2]).astype(np.float32).astype(float)
    return (canvas-dst[2])@np.linalg.inv(dst[:2])


def _locate(project,lookup,k,alpha):
    # A matching folder name alone is insufficient. Check the actual stroke
    # against the painted silhouette in canvas space, excluding other outfits.
    parent=lookup[k].get('folderIds')
    group=lookup[k]['path'].rpartition('/')[0]
    dst=project._records[k]['affine']
    opaque=alpha>0
    if not opaque.any():return
    h,w=alpha.shape
    border=None
    hits=[]
    for id_,layer in lookup.items():
        if not _outline(layer['path']):continue
        if parent is not None:
            if layer.get('folderIds')!=parent:continue
        elif group!=layer['path'].rpartition('/')[0]:continue
        rec=project._records[id_]
        if 'affine' not in rec:continue
        try:im=project.image(id_)
        except (ValueError,KeyError,OSError):continue
        a=np.asarray(im.getchannel('A'))
        y,x=np.nonzero(a>max(0,int(a.max())//5))
        if len(x)<12 or len(x)>.38*opaque.sum():continue
        xy=_map(np.column_stack((x+.5,y+.5))[::max(1,len(x)//4000)],rec['affine'],dst)
        if border is None:
            border=distance_transform_edt(~(opaque & ~binary_erosion(opaque)))
        ij=np.clip(xy.astype(int),[0,0],[w-1,h-1])
        d=border[ij[:,1],ij[:,0]]+np.linalg.norm(ij+.5-xy,axis=1)
        tolerance=max(4,min(w,h)*.025)
        if np.quantile(d,.9)<=tolerance:
            hits.append((float(np.mean(d)),id_,im))
    if hits:
        hits.sort(key=lambda x:x[0])
        if len(hits)==1 or hits[1][0]-hits[0][0]>.5:return hits[0][1:]


def _rescue_rim(q,t,alpha):
    # An outline vertex may be outside the fill by a fraction of a pixel.
    # Turn the diagonal across an adjacent painted face before pruning, so
    # both new faces contain paint and the original contact vertex survives.
    _,peak=weave.raster(q,t,alpha)
    missing=set(range(len(q)))-set(t[peak>0].ravel())
    if not missing:return
    for vertex in sorted(missing):
        for a in np.flatnonzero((t==vertex).any(axis=1)):
            j,k=t[a][t[a]!=vertex]
            neighbors=np.flatnonzero((t==j).any(axis=1)&(t==k).any(axis=1)&(peak>0))
            if len(neighbors)!=1:continue
            b=neighbors[0]
            opposite=next(v for v in t[b] if v not in (j,k))
            repl=np.array([[vertex,j,opposite],[vertex,opposite,k]],np.int32)
            areas=weave.orient(q,repl)
            if np.all(areas<0):repl=repl[:,[0,2,1]]
            elif not np.all(areas>0):continue
            if np.min(np.abs(areas))<1.e-5:continue
            _,paint=weave.raster(q,repl,alpha)
            if np.all(paint>0):
                t[[a,b]]=repl
                peak[[a,b]]=paint
                break


def _triangulate(points,edges,alpha,rec,*,cut=False,rescue=False):
    data=dict(vertices=np.ascontiguousarray(points,float))
    if edges is not None and len(edges):data['segments']=np.ascontiguousarray(edges,np.int32)
    result=triangle.triangulate(data,'pQ' if cut else ('pcQ' if 'segments' in data else 'Q'))
    if 'triangles' not in result:raise ValueError('未生成有效连接')
    q,t=result['vertices'],result['triangles']
    if len(q)!=len(points):raise ValueError('边界存在交叉')
    if rescue:_rescue_rim(q,t,alpha)
    rim,degree=weave.edgelist(t)
    rim=rim[degree==1]
    return weave.check((q,t,rim,np.full(len(rim),'outer')),alpha,rec['affine'],
                       trim_empty=True,uv_map=symmetry._uv(rec))


def _skin(project,lookup,plan,k,im,opts,canvas):
    alpha=np.asarray(im.getchannel('A'))
    match=_locate(project,lookup,k,alpha)
    if match is None:return
    ref,image=match
    line=project._records[ref]
    rec=project._records[k]
    mesh=getattr(project,'linked_meshes',{}).get(ref)
    if mesh is None and len(line.get('xy',()))>4:
        mesh=project.original(ref)
    if mesh is None:
        cfg=opts['profile']['params']
        image=meshpolicy.active_image(image,opts.get('alphaThreshold',0))
        scale=meshpolicy.canvas_factor(image,line['affine'],canvas,cfg['canvasAdapt'],cfg['sizeContrast'])
        mesh,_=symmetry.generate(project,lookup,plan,ref,image,dict(opts,category='auto',densityScale=scale))
    q,t=mesh[:2]
    q=_map(q,line['affine'],rec['affine'])
    x,y,u,v=im.getchannel('A').getbbox()
    span=min(u-x,v-y)
    if np.any(np.ptp(q,axis=0)<np.array([u-x,v-y])*.85):return
    # A sparse central cross leaves the paired contour untouched.
    support=[]
    if opts['profile']['params']['fillBlank']:
        tree=cKDTree(q)
        depth=distance_transform_edt(np.pad(alpha>0,1))[1:-1,1:-1]
        for dx,dy in ((0,0),(0,-.23),(0,.23),(-.225,0),(.225,0)):
            pt=np.array([(x+u)/2+(u-x)*dx,(y+v)/2+(v-y)*dy])
            if depth[int(pt[1]),int(pt[0])]>.11*span and tree.query(pt)[0]>.08*span:
                support.append(pt)
    pts=np.vstack([q,np.asarray(support).reshape(-1,2)])
    edges,degree=weave.edgelist(t)
    # An existing hand-edited outline can contain diagonals across the face.
    # Copy its vertices and boundary, but reconnect the interior around our supports.
    for links in (edges[degree==1],edges,None):
        try:
            out,stats=_triangulate(pts,links,alpha,rec,rescue=True)
            if len(out[0])!=len(pts):continue
            stats.update(category='skin',type='脸皮 · 沿用脸线',outlineId=ref,
                         sharedPoints=int(np.sum(cKDTree(out[0]).query(q)[0]<.001)))
            return out,stats
        except ValueError:
            continue


def check_glued(q,t,alpha,affine,source):
    """Allow only the identical, pre-existing transparent faces of a bound layer."""
    q=weave.rounded(q,affine)
    if len(q)>32767 or np.min(weave.orient(q,t))<1.e-6 or len(np.unique(t))!=len(q):
        raise ValueError('胶水网格存在无效三角形')
    edges,degree=weave.edgelist(t)
    if degree.max()>2:raise ValueError('胶水网格存在重叠边')
    cov,peak=weave.raster(q,t,alpha)
    if np.any((cov==0)&(alpha>0)):raise ValueError('胶水网格未覆盖所有可见像素')
    if np.any(peak==0):
        old,faces=source
        old=weave.rounded(old,affine)
        def key(face):return tuple(sorted(map(tuple,face)))
        original={key(face) for face in old[faces]}
        if any(key(face) not in original for face in q[t[peak==0]]):
            raise ValueError('胶水网格出现新的空面')
    rim=edges[degree==1]
    stats=weave.summary(q,t)
    stats.update(lost=0,empty=int(np.sum(peak==0)),guides=0)
    return (q,t,rim,np.full(len(rim),'outer')),stats


def _subdivide(old,t,extra,alpha,rec):
    # Both halves of a fully glued stroke can have every UID bound, including
    # transparent tip faces. Insert points without changing their old transforms.
    vertices=list(old)
    faces=[]
    for face in t:
        if weave.orient(old,face[None,:])[0]<0:face=face[[0,2,1]]
        a,b,c=old[face]
        st=(extra-a)@np.linalg.inv(np.array([b-a,c-a]))
        ix=np.flatnonzero((st.min(axis=1)>.08)&(st.sum(axis=1)<.92))
        if len(ix):
            # Use at most one candidate per original triangle, closest to its centre.
            step=np.linalg.norm(extra[ix]-(a+b+c)/3,axis=1)
            for pt in extra[ix[np.argsort(step)]]:
                x,y,z=face
                n=len(vertices)
                children=np.array([[x,y,n],[y,z,n],[z,x,n]],np.int32)
                local=np.vstack([a,b,c,pt])
                _,peak=weave.raster(local,np.array([[0,1,3],[1,2,3],[2,0,3]]),alpha)
                if np.all(peak>0):
                    vertices.append(pt)
                    faces.extend(children)
                    break
            else:faces.append(face)
        else:faces.append(face)
    return check_glued(np.array(vertices),np.array(faces,np.int32),alpha,rec['affine'],(old,t))


def _glue(project,k,im,base,stats):
    rec=project._records[k]
    old,t=project.original(k)
    pins=rec['gluePins']
    if any(type(j)!=int or not 0<=j<len(old) for j in pins) or len(set(pins))!=len(pins):
        raise ValueError('胶水顶点编号无效')
    keep=old[pins]
    alpha=np.asarray(im.getchannel('A'))
    # Fully glued layers keep their rim. Re-triangulate the original points
    # and new candidates together. Do not replace a UID by a nearby vertex.
    rim,count=weave.edgelist(t)
    boundary=rim[count==1]
    full=len(pins)==len(old) or rec.get('cutout')
    fixed=old if full else keep
    tree=cKDTree(fixed)
    spacing=np.median(tree.query(fixed,k=2)[0][:,1]) if len(fixed)>1 else 2.
    extra=base[0][tree.query(base[0])[0]>max(.3,spacing*.28)]
    if full:
        # Retain the clipped outline, including the portions shared by siblings.
        interior=np.zeros(len(extra),bool)
        for a,b,c in old[t]:
            st=(extra-a)@np.linalg.inv(np.array([b-a,c-a]))
            interior|=(st.min(axis=1)>.04)&(st.sum(axis=1)<.96)
        extra=extra[interior]
    points=np.vstack([fixed,extra])
    for edges in ((boundary,None) if full else (None,)):
        try:
            out,quality=_triangulate(points,edges,alpha,rec,cut=edges is not None)
            if np.max(cKDTree(out[0]).query(keep)[0])>.001:continue
            stats.update(quality,gluePoints=len(pins))
            stats['type']+=' · 保留胶水连接点'
            return out,stats
        except ValueError:
            continue
    out,quality=_subdivide(old,t,extra,alpha,rec)
    if len(out[0])==len(old):
        raise ValueError('胶水已占用全部可布位置，请提高密度或在编辑器中调整连接点')
    stats.update(quality,gluePoints=len(pins))
    stats['type']+=' · 保留胶水连接点'
    return out,stats


def generate(project,lookup,plan,k,im,opts,canvas):
    rec=project._records[k]
    if (is_skin(lookup[k]['path']) and opts.get('category','auto') in ('auto','skin')
        and not rec.get('cutout') and opts['profile']['params']['symmetryMode'] in (0,4)):
        paired=_skin(project,lookup,plan,k,im,opts,canvas)
        if paired is not None and not rec.get('gluePins'):return paired
    mesh,stats=symmetry.generate(project,lookup,plan,k,im,opts)
    if rec.get('gluePins'):return _glue(project,k,im,mesh,stats)
    return mesh,stats
