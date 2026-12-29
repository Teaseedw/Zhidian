"""Replace ArtMesh geometry in native Cubism source coordinates."""
import math
import struct
from collections import Counter


def _float32(value):
    if isinstance(value, bool) or not isinstance(value, (float, int)):
        raise ValueError("mesh coordinates must be numbers")
    try:
        value = struct.unpack("f", struct.pack("f", value))[0]
    except (OverflowError, struct.error) as exc:
        raise ValueError("mesh coordinates exceed float32 range") from exc
    if not math.isfinite(value):
        raise ValueError("mesh coordinates must be finite float32 values")
    return value


def _rows(values, width, convert, label):
    if not isinstance(values, (list, tuple)) or not values:
        raise ValueError(f"{label} must be a nonempty array")
    rows = []
    for row in values:
        if not isinstance(row, (list, tuple)) or len(row) != width:
            raise ValueError(f"{label} requires rows of length {width}")
        rows.append(tuple(convert(x) for x in row))
    return rows


def _index(value):
    if type(value) is not int:
        raise ValueError("triangle indices must be integers")
    return value


def _array(node, width, convert):
    if node is None:
        raise ValueError("missing native mesh array")
    values = [convert(x) for x in (node.text or "").split()]
    if len(values) % width or len(values) != int(node.get("count", -1)):
        raise ValueError("invalid native mesh array count")
    return [tuple(values[i:i + width]) for i in range(0, len(values), width)]


def _area(a, b, c):
    return (b[0]-a[0])*(c[1]-a[1]) - (b[1]-a[1])*(c[0]-a[0])


def _winding(points, triangles, name):
    signs = set()
    for a, b, c in triangles:
        if min(a, b, c) < 0 or max(a, b, c) >= len(points):
            raise ValueError(f"{name} has an out-of-range triangle index")
        area = _area(points[a], points[b], points[c])
        if area == 0:
            raise ValueError(f"{name} has a degenerate triangle")
        signs.add(area > 0)
    if len(signs) != 1:
        raise ValueError(f"{name} has inconsistent triangle winding")
    return signs.pop()


def _barycentric(p, a, b, c):
    total = _area(a, b, c)
    u, v = _area(p, b, c)/total, _area(a, p, c)/total
    return u, v, 1-u-v


def _validate_intersections(points, triangles):
    """A valid planar mesh can meet only on a shared vertex or shared edge."""
    import numpy as np

    xy = np.asarray(points, dtype=np.float64)

    def sides(edges, vertices):
        # [pair, edge ending at j, vertex k], with the same subtraction
        # order as _area. Reuse each value for both containment and crossing.
        start = np.roll(edges, 1, axis=1)
        dx, dy = (edges-start).transpose(2, 0, 1)
        x, y = vertices.transpose(2, 0, 1)
        return (dx[:,:,None]*(y[:,None,:]-start[:,:,1,None])
                - dy[:,:,None]*(x[:,None,:]-start[:,:,0,None]))

    def contains(area, shared):
        inside = (area>=0).all(axis=1) | (area<=0).all(axis=1)
        return (inside & ~shared).any(axis=1)

    def straddles(area):
        return area*np.roll(area, 1, axis=2)<0

    def check(pairs):
        first, second = np.asarray(pairs).transpose(1, 0, 2)
        a, b = xy[first], xy[second]
        ab, ba = sides(a, b), sides(b, a)
        shared = first[:,:,None]==second[:,None,:]
        overlap = contains(ab, shared.any(axis=1)) | contains(ba, shared.any(axis=2))
        crossing = (straddles(ab) & straddles(ba).transpose(0, 2, 1)).any(axis=(1,2))
        invalid = overlap | crossing
        if invalid.any():
            # Report the first failing pair in the original sweep order.
            if overlap[invalid.argmax()]:
                raise ValueError("mesh contains overlapping faces or a vertex on an unsplit edge")
            raise ValueError("mesh triangles have crossing edges")

    boxes = []
    for tri in triangles:
        xs, ys = zip(*(points[i] for i in tri))
        boxes.append((min(xs), max(xs), min(ys), max(ys), tri))
    active = []
    pairs = []
    for xmin, xmax, ymin, ymax, tri in sorted(boxes):
        active = [previous for previous in active if previous[1] >= xmin]
        for _, _, low, high, other in active:
            if high < ymin or low > ymax:
                continue
            pairs.append((tri, other))
            if len(pairs)==2048:
                check(pairs)
                pairs.clear()
        active.append((xmin, xmax, ymin, ymax, tri))
    if pairs:
        check(pairs)


def _interpolate(values, indices, weights):
    return tuple(_float32(sum(weight*values[index][axis] for index, weight in zip(indices, weights)))
                 for axis in range(2))


def _affine_uvs(old, uv, triangles, new, new_triangles):
    if len(old) != len(uv):
        raise ValueError("source UV count differs from source vertex count")
    lookup = dict(zip(old, uv))
    if len(old) == len(new) and len(triangles) == len(new_triangles):
        # Within a non-affine UV map, switching a diagonal changes texture
        # interpolation even if the quad keeps exactly the same four corners.
        old_faces = {tuple(sorted(old[i] for i in face)) for face in triangles}
        new_faces = {tuple(sorted(new[i] for i in face)) for face in new_triangles}
        if old_faces == new_faces:
            return [lookup[p] for p in new]
    tri = max(triangles, key=lambda t: abs(_area(*(old[i] for i in t))))
    anchors = [old[i] for i in tri]
    def project(p):
        return _interpolate(uv, tri, _barycentric(p, *anchors))
    for p, actual in zip(old, uv):
        if any(abs(a-b) > 5e-6 for a, b in zip(project(p), actual)):
            raise ValueError("source texture UVs are not affine; provide one explicit UV per point")
    return [lookup[p] if p in lookup else project(p) for p in new]


def _source_weights(old, triangles, new):
    """Reuse one piecewise-linear map for all keys, including the new rim.

    A rim vertex just outside the old outline follows the nearest boundary
    segment. Blend its interpolated value with a local affine fit so that
    concave corners do not pull adjacent rim points in opposite directions.
    """
    import numpy as np
    xy=np.asarray(old,float)
    faces=np.asarray(triangles,int)
    vertices=xy[faces]
    origin=vertices[:,0]
    inverse=np.linalg.inv(vertices[:,1:]-origin[:,None,:])
    uses=Counter(tuple(sorted((a,b))) for t in triangles for a,b in zip(t,t[1:]+t[:1]))
    boundary=[(a,b,j) for j,t in enumerate(triangles) for a,b in zip(t,t[1:]+t[:1])
              if uses[tuple(sorted((a,b)))]==1]
    if not boundary:
        raise ValueError("原网格没有独立边界，无法迁移关键形")
    start,end,adj=np.asarray(boundary).T
    delta=xy[end]-xy[start]
    length2=(delta*delta).sum(axis=1)
    result=[]
    pts=np.asarray(new,float)
    block=max(1,min(128,160000//len(faces)))
    for first in range(0,len(new),block):
        batch=pts[first:first+block]
        uv=np.einsum('bti,tij->btj',batch[:,None]-origin,inverse)
        score=np.minimum(uv.min(axis=2),1-uv.sum(axis=2))
        chosen=score.argmax(axis=1)
        outside=score.max(axis=1)<-1e-8
        if outside.any():
            offset=batch[outside,None]-xy[start]
            t=np.clip(np.einsum('bei,ei->be',offset,delta)/length2,0,1)
            dist=((offset-t[:,:,None]*delta)**2).sum(axis=2)
            nearest=dist.argmin(axis=1)
        other=0
        for i,j in enumerate(chosen):
            if not outside[i]:
                u,v=uv[i,j].tolist()
                result.append((triangles[j],(1-u-v,u,v)))
                continue
            edge=nearest[other]
            fraction=t[other,edge]
            offset2=dist[other,edge]
            other+=1
            a,b=int(start[edge]),int(end[edge])
            relative=xy-batch[i]
            squared=(relative*relative).sum(axis=1)
            ids=np.argpartition(squared,min(11,len(xy)-1))[:12]
            ids=np.unique(np.r_[ids,a,b,faces[adj[edge]]])
            scale=max(1.e-12,float(np.median(squared[ids])))
            # Reproduce every affine map, even if a layer changes coordinate
            # system at its parent warp. Near the edge match it continuously.
            X=np.column_stack((relative[ids],np.ones(len(ids))))
            w=1/(squared[ids]+.015*scale)
            fit=np.linalg.pinv(X*w[:,None])*w
            local=fit[2]
            blend=min(1.,np.sqrt(offset2/length2[edge])*4)
            anchor=np.zeros(len(ids))
            anchor[ids==a]=1-fraction
            anchor[ids==b]=fraction
            projection=(1-fraction)*relative[a]+fraction*relative[b]
            slope=(-projection)@fit[:2]
            weights=blend*local+(1-blend)*(anchor+slope)
            result.append((ids.tolist(),weights.tolist()))
    return result


def _check_morph_links(model, base, forms):
    f=model.field
    morph=f(f(base, "keyformMorphTargetSet"), "_morphTargets")
    if morph is None or not len(morph):
        return
    def guid(node):
        return node.get("uuid") if node is not None else None
    ids={guid(f(f(f(k,"super"),"super"),"guid")) for k in forms}
    if None in ids or len(ids)!=len(forms) or any(
            guid(f(model.resolve(m),"keyformGuid")) not in ids for m in morph):
        raise ValueError("混合形状引用了未知关键形，无法安全重布")


def mesh_forms(model, mesh):
    """Include extra interpolation keys stored outside the normal grid."""
    f=model.field
    base=f(f(mesh,'super'),'super')
    result=[model.resolve(node) for node in f(mesh,'keyforms')]
    seen=set(result)
    for node in f(base,'_extensions'):
        ext=model.resolve(node)
        if ext.tag!='CExtendedInterpolationExtension':
            continue
        for name in ('normalExtendedKeyforms','morphTargetExtendedKeyforms'):
            group=f(ext,name)
            if group is None or int(group.get('count','-1'))!=len(group):
                raise ValueError("扩展关键形列表不完整")
            for ref in group:
                form=model.resolve(ref)
                if form.tag!='CArtMeshForm' or f(form,'positions') is None:
                    raise ValueError("无法识别扩展关键形")
                if form not in seen:
                    seen.add(form)
                    result.append(form)
    return result


def path_controllers(model,extensions):
    """Find both the path owner and additional meshes following that path."""
    f=model.field
    found=[]
    for e in extensions:
        if e.tag=='CTopologyObserverExtension':
            watchers=f(e,'observers')
            if watchers is None or str(len(watchers))!=watchers.get('count'):
                raise ValueError('变形路径观察列表不完整')
            nodes=map(model.resolve,watchers)
        elif e.tag=='CControllerExtension':
            nodes=[e]
        else:
            continue
        for c in nodes:
            if c.tag!='CControllerExtension':
                raise ValueError('存在尚不支持的顶点绑定，保留原网格')
            if c not in found:found.append(c)
    return found


def _rebind(model,mesh,controllers,old,old_ids,new,tris,uids,forms):
    """Stage changes on detached target lists. Other participants retain their exact refs."""
    import numpy as np
    from copy import deepcopy
    from scipy.spatial import cKDTree
    f=model.field
    changes=[]
    shared=set()
    def require(ok):
        if not ok:raise ValueError('变形路径的绑定数据不完整或类型不支持，已保留原网格')
    def vector(node):
        return np.array([float(f(node,k).text) for k in 'xy'])
    def stamp(node,value):
        require(node is not None and not node.get('xs.id'))
        changes.append((node,format(value,'.9g') if isinstance(value,float) else str(value)))
    for c in controllers:
        curves=f(c,'controlCurves')
        require(curves is not None and len(curves)==1)
        curve=model.resolve(curves[0])
        require(f(curve,'isOpen').text=='true')
        targets=f(c,'targetPoints')
        require(targets is not None and len(targets)==int(targets.get('count')))
        selected=[]
        samples={}
        indices=set()
        for y in targets:
            ref=f(y,'_point')
            if ref is None or f(ref,'_artMeshSource') is not mesh:continue
            require(ref.tag=='MeshPointRef' and not any(n.get('xs.id') for n in y.iter()))
            k=int(f(ref,'_index').text)
            require(k not in indices and 0<=k<len(old_ids) and old_ids[k][0]==int(f(ref,'pointUid').text))
            key=f(ref,'keyForm')
            pos=f(ref,'positions')
            require(key in forms and f(key,'positions') is pos)
            shared.add(pos)
            indices.add(k)
            selected.append(y)
            effects=f(y,'effects')
            require(len(effects)<=1)
            if len(effects):
                point=f(effects[0],'effectorPt')
                require(f(point,'curveId') is f(curve,'curveId'))
                samples[float(f(point,'totalT').text)]=vector(f(point,'_posOnLocal'))
        require(len(selected)==len(old) and samples)
        controls=[model.resolve(n) for n in f(curve,'_curvePoints')]
        require(len(controls)>=2)
        owner=f(f(c,'super'),'_owner')
        for number,cp in enumerate(controls):
            samples[float(number)]=vector(f(cp,'posOnLocalOfDefaultKeyform'))
            if owner is not mesh:continue
            # Preserve the rest position exactly, including anchors outside the mesh.
            pit=f(cp,'pointInTriangle')
            idx=[int(f(pit,'ptIndex'+j).text) for j in '123']
            require(min(idx)>=0 and max(idx)<len(old))
            weights=[float(f(pit,'weight'+j).text) for j in '123']
            pt=np.array(weights)@np.asarray(old)[idx]
            def score(face):
                w=_barycentric(pt,*[new[k] for k in face])
                return (max(0.,-min(w)),sum((pt[0]-new[k][0])**2+(pt[1]-new[k][1])**2 for k in face))
            face=min(tris,key=score)
            bary=_barycentric(pt,*[new[k] for k in face])
            require(np.isfinite(bary).all() and max(map(abs,bary))<1e5)
            for j,k,wt in zip('123',face,bary):
                stamp(f(pit,'ptIndex'+j),k)
                stamp(f(pit,'weight'+j),float(wt))
        # Interpolate the saved curve samples in the controller's own coordinates.
        # Preserve the original influence profile and inactive zones.
        ts=np.array(sorted(samples))
        path=np.array([samples[u] for u in ts])
        require(np.isfinite(path).all() and np.isfinite(ts).all())
        delta=np.diff(path,axis=0)
        denom=np.maximum((delta*delta).sum(1),1e-12)
        lookup={int(f(f(y,'_point'),'_index').text):y for y in selected}
        nearest=cKDTree(old).query(new)[1]
        replacement=[]
        for k,(pt,near) in enumerate(zip(new,nearest)):
            y=deepcopy(lookup[near])
            ref=f(y,'_point')
            f(ref,'pointUid').text=str(uids[k][0])
            f(ref,'_index').text=str(k)
            effects=f(y,'effects')
            if len(effects):
                hit=f(effects[0],'effectorPt')
                u=np.clip(((pt-path[:-1])*delta).sum(1)/denom,0.,1.)
                foot=path[:-1]+u[:,None]*delta
                dist=np.linalg.norm(foot-pt,axis=1)
                m=int(dist.argmin())
                f(hit,'totalT').text=format(ts[m]+u[m]*(ts[m+1]-ts[m]),'.9g')
                f(hit,'distance').text=format(dist[m],'.9g')
                for axis,val in zip('xy',foot[m]):
                    f(f(hit,'_posOnLocal'),axis).text=format(val,'.9g')
            replacement.append(y)
        first=list(targets).index(selected[0])
        skip=set(selected)
        changes.append((targets,list(targets)[:first]+replacement+[y for y in list(targets)[first:] if y not in skip]))
    return changes,shared


def check_extensions(model, extensions):
    for ext in extensions:
        if ext.tag not in {'CEditableMeshExtension','CTextureInputExtension','CMeshGeneratorExtension',
                           'CExtendedInterpolationExtension','CTopologyObserverExtension','CControllerExtension'}:
            raise ValueError("存在尚不支持的顶点绑定，保留原网格")
    return path_controllers(model,extensions)


def replace_mesh(model, cmd, *, dry_run=False):
    """Replace a mesh and transfer ordinary keyforms through its original triangles."""
    mesh = model.object(cmd["id"])
    if mesh is None or mesh.tag != "CArtMeshSource":
        raise ValueError(f"{cmd['id']} is not an ArtMesh")
    field = model.field
    drawable = field(mesh, "super")
    base = field(drawable, "super")
    extensions = [model.resolve(e) for e in field(base, "_extensions")]
    controls=check_extensions(model, extensions)
    guid = field(drawable, "guid").get("uuid")
    bound = set()
    for glue in model.root.iter("CGlueSource"):
        for offset,name in enumerate(("targetArtMeshA_guid", "targetArtMeshB_guid")):
            target = field(glue, name)
            if target is not None and target.get("uuid") == guid:
                if cmd.get("keepGlue") is not True:
                    raise ValueError("此层有胶水，需先确认解除保护")
                pairs_uid = _array(field(glue, "bindVertexUids"), 2, int)
                bound.update(pair[offset] for pair in pairs_uid)
    edits = [field(e, "editableMesh") for e in extensions if e.tag == "CEditableMeshExtension"]
    if len(edits) != 1 or edits[0] is None:
        raise ValueError("ArtMesh must have one editable mesh extension")
    edit = edits[0]
    def pairs(owner, name):
        return _array(field(owner, name), 2, lambda x: _float32(float(x)))
    old = pairs(mesh, "positions")
    if old != pairs(edit, "point") or len(set(old)) != len(old):
        raise ValueError("source has ambiguous editing coordinates or coincident vertices")
    old_tris = _array(field(mesh, "indices"), 3, int)
    source_winding = _winding(old, old_tris, "source mesh")
    new = _rows(cmd.get("points"), 2, _float32, "points")
    tris = _rows(cmd.get("triangles"), 3, _index, "triangles")
    if len(new) > 32768 or len(set(new)) != len(new):
        raise ValueError("editable points must be distinct and fit native signed-short edge indices")
    if _winding(new, tris, "replacement mesh") != source_winding:
        tris = [(a, c, b) for a, b, c in tris]
    if len({tuple(sorted(t)) for t in tris}) != len(tris):
        raise ValueError("replacement mesh contains duplicate triangles")
    if set(i for t in tris for i in t) != set(range(len(new))):
        raise ValueError("replacement mesh contains unused vertices")
    edge_uses = Counter((a,b) for x,y,z in tris for a,b in ((x,y),(y,z),(z,x)))
    if max(edge_uses.values()) > 1:
        raise ValueError("replacement triangles overlap along an edge or are non-manifold")
    _validate_intersections(new, tris)
    edges = sorted({tuple(sorted(e)) for e in edge_uses})
    if "uvs" in cmd:
        uv = _rows(cmd["uvs"], 2, _float32, "uvs")
        if len(uv) != len(new):
            raise ValueError("supply exactly one UV per replacement point")
    else:
        uv = _affine_uvs(old, pairs(mesh, "uvs"), old_tris, new, tris)

    old_ids = _array(field(edit, "pointUid"), 1, int)
    if len(old_ids) != len(old):
        raise ValueError("source editor UID count differs from source vertex count")
    held = {}
    if bound:
        by_point = {point:index for index,point in enumerate(new)}
        old_uv = pairs(mesh, "uvs")
        for index,(uid,) in enumerate(old_ids):
            if uid not in bound:continue
            if old[index] not in by_point:
                raise ValueError("胶水连接点已移动或删除，请保留原连接点")
            dest=by_point[old[index]]
            held[dest]=index
            uv[dest]=old_uv[index]
        if len(held)!=len(bound):
            raise ValueError("胶水引用的原顶点不存在")

    # Collect all mutations before committing. Every unchanged keyform attribute,
    # binding, form GUID, drawable setting and texture link stays on its original node.
    writes = []
    shared=set()
    def stage(owner, name, rows):
        target = field(owner, name)
        if target is None or target.get("xs.id") is not None and target not in shared:
            raise ValueError(f"absent or shared native array: {name}")
        flat = [x for row in rows for x in row]
        value = " ".join(format(x, ".9g") if isinstance(x, float) else str(x) for x in flat)
        writes.append((target, str(len(flat)), value))
    forms = mesh_forms(model, mesh)
    if not forms:
        raise ValueError("ArtMesh has no keyform")
    _check_morph_links(model, base, forms)
    weights = None
    poses=[]
    for form in forms:
        original = pairs(form, "positions")
        if len(original) != len(old):
            raise ValueError("keyform vertex count differs from source")
        if original == old:
            moved = new
        elif new == old and tris == old_tris:
            moved = original
        else:
            if weights is None:
                _validate_intersections(old, old_tris)
                weights = _source_weights(old, old_tris, new)
            moved = [_interpolate(original, indices, w) for indices, w in weights]
            # A source pose can already contain a fold. Do not reject a clean
            # replacement simply because one original triangle was inverted.
            import numpy as np
            def directions(vertices, faces):
                a,b,c=np.asarray(vertices)[np.asarray(faces)].transpose(1,0,2)
                u,v=b-a,c-a
                return np.sign(u[:,0]*v[:,1]-u[:,1]*v[:,0])
            before,after=directions(original,old_tris),directions(moved,tris)
            if (before[0] and np.all(before==before[0]) and np.any(after!=before[0])) or (
                    before.any() and not after.any()):
                raise ValueError("迁移后关键形翻面或退化，请调整密度或手动修点")
        if held:
            moved=list(moved)
            for j,index in held.items():moved[j]=original[index]
        poses.append((form,moved))
    known = dict(zip(old, old_ids))
    next_uid = max(int(edit.get("nextPointUid")), max(i for i, in old_ids) + 1)
    uids = []
    for p in new:
        if p in known:
            uids.append(known[p])
        else:
            uids.append((next_uid,))
            next_uid += 1
    if cmd.get("resetQuad"):
        if bound or controls or len(new)!=4 or len(tris)!=2 or len(forms)!=1:
            raise ValueError("带绑定的网格不能重置为默认四点")
        uids=[(i,) for i in range(4)]
        next_uid=4
    updates=[]
    if controls:
        try:
            updates,shared=_rebind(model,mesh,controls,old,old_ids,new,tris,uids,forms)
        except (KeyError,AttributeError,TypeError,IndexError,ArithmeticError) as e:
            raise ValueError("变形路径数据不完整，已保留原网格") from e
    for form,moved in poses:stage(form,"positions",moved)
    stage(mesh, "positions", new)
    stage(mesh, "indices", tris)
    stage(mesh, "uvs", uv)
    stage(edit, "point", new)
    stage(edit, "pointUid", uids)
    stage(edit, "pointPriority", [(10,)] * len(new))
    stage(edit, "edge", edges)
    stage(edit, "edgePriority", [(30,)] * len(edges))
    if dry_run:
        return
    for node,value in updates:
        if 'pathRestore' in cmd:cmd['pathRestore'].append((node,list(node),dict(node.attrib),node.text))
        if isinstance(value,list):
            node[:]=value
            node.set('count',str(len(value)))
        else:node.text=value
    for target, count, value in writes:
        target.set("count", count)
        target.text = value
    edit.set("nextPointUid", str(next_uid))
    edit.set("useDelaunayTriangulation", "false")
    return {"id": cmd["id"], "vertices": len(new), "triangles": len(tris), "keyforms": len(forms)}
