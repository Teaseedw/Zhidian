"""Source-layer pixel coordinates shared by the mesh editor and the CMO3 writer."""
import math

import numpy as np

import weave
from _native_mesh import _area, _validate_intersections


def pack(mesh, size, threshold=0):
    points, triangles = mesh[:2]
    result=dict(width=size[0], height=size[1], points=points.tolist(), triangles=triangles.tolist())
    if threshold:result['alphaThreshold']=threshold
    return result


def original(source):
    """Normalize native winding for editing, leaving the document untouched.

    Existing quads can have an empty triangle. The editor must still be able
    to open them for repair. All submitted edits go through validate().
    """
    q, t = source
    area = weave.orient(q, t)
    if np.all(area < 0):
        t = t[:, [0, 2, 1]]
    elif not np.all(area > 0):
        raise ValueError('原网格有翻面或退化面，请先生成自动网格')
    stats = weave.summary(q, t)
    stats.update(type='原始网格', category='original')
    return (q, t), stats


def restored(data, source, image, can_reset):
    """Only an exact source copy or a complete, unbound texture rectangle.
    An imported quad may legitimately have a fully transparent triangle.
    """
    size=image.size
    payload=dict(data)
    intent=payload.pop('restore')
    if payload.pop('alphaThreshold',0)!=0 or 'segments' in payload or 'removedSegments' in payload:
        raise ValueError('恢复网格不能附加过滤或重新连线')
    q,t=_unpack(payload,size)
    if intent=='source':
        if not np.array_equal(q,source[0]) or not np.array_equal(t,source[1]):
            raise ValueError('源网格已变化，请重新打开工程')
    elif intent=='quad' and can_reset:
        w,h=size
        if (not np.array_equal(q,[[w+1,-1],[-1,-1],[w+1,h+1],[-1,h+1]]) or
                not np.array_equal(t,[[0,2,3],[0,3,1]])):
            raise ValueError('默认四点与当前原图不匹配')
    else:
        raise ValueError('受保护、胶水或共享裁切图层不能重置为四点')
    stats=weave.summary(q,t)
    alpha=np.asarray(image.getchannel('A'))
    covered,peak=weave.raster(q,t,alpha)
    stats.update(empty=int(np.count_nonzero(peak==0)),lost=int(np.count_nonzero((covered==0)&(alpha>0))),guides=0)
    stats.update(type='保留源网格' if intent=='source' else '默认四点', category='manual')
    return (q,t),stats


def _unpack(data, size):
    if not isinstance(data, dict) or set(data)-{'alphaThreshold', 'segments', 'removedSegments'} != {'width', 'height', 'points', 'triangles'}:
        raise ValueError('手工网格需要原图宽高、点坐标和三角形索引')
    if (type(data['width']) is not int or type(data['height']) is not int or
            (data['width'], data['height']) != size):
        raise ValueError('手工网格的尺寸与当前原图不符，请重新打开该层')
    points, triangles = data['points'], data['triangles']
    if not isinstance(points, list) or not 3 <= len(points) <= 32767:
        raise ValueError('单层网格需要 3 至 32767 个顶点')
    if not isinstance(triangles, list) or (not triangles and 'segments' not in data):
        raise ValueError('网格中至少需要一个三角形')
    if 'removedSegments' in data and 'segments' not in data:
        raise ValueError('删边记录只适用于手动连线')
    if triangles and 'segments' in data:
        raise ValueError('请单独提交手动连线或三角面')
    # Outside guard rows intentionally have coordinates beyond the image.
    # Only reject values that cannot be represented by the rasterizer.
    bound = np.iinfo(np.int32).max - 1
    for i, p in enumerate(points):
        if (not isinstance(p, list) or len(p) != 2 or
                any(type(x) not in (int, float) or abs(x) > bound or not math.isfinite(x) for x in p)):
            raise ValueError(f'第 {i+1} 个顶点坐标无效')
    for i, t in enumerate(triangles):
        if (not isinstance(t, list) or len(t) != 3 or
                any(type(v) is not int or not 0 <= v < len(points) for v in t)):
            raise ValueError(f'第 {i+1} 个三角形的顶点索引无效')
    return np.asarray(points, dtype=float), np.asarray(triangles, dtype=np.int32)


def _check_segments(points, lines):
    """Check the drawing before passing any constraints to Triangle."""
    if not isinstance(lines, list) or not lines:
        raise ValueError('网格未闭合，请先连接顶点')
    degree = [0]*len(points)
    unique = set()
    boxes = []
    for edge in lines:
        if (not isinstance(edge, list) or len(edge) != 2 or
                any(type(i) is not int or not 0 <= i < len(points) for i in edge)):
            raise ValueError('手动连线的顶点索引无效')
        i, j = sorted(edge)
        if i == j or (i, j) in unique:
            raise ValueError('不能连接同一个点或重复连线')
        unique.add((i, j))
        degree[i] += 1
        degree[j] += 1
        (x, y), (u, v) = points[i], points[j]
        boxes.append((min(x,u), max(x,u), min(y,v), max(y,v), i, j))
    if min(degree) < 2:
        raise ValueError('网格未闭合，每个顶点至少要连接两个不同的点')

    def touches(i, a, b, box):
        if i in (box[4], box[5]):
            return False
        x, y = points[i]
        return (box[0] <= x <= box[1] and box[2] <= y <= box[3]
                and _area(a, b, points[i]) == 0)

    # Every vertex now has an incident edge, so testing overlapping edge
    # boxes also catches vertices on an unsplit line and collinear overlaps.
    active = []
    for box in sorted(boxes):
        left, _, low, high, i, j = box
        active = [old for old in active if old[1] >= left]
        a, b = points[i], points[j]
        for old in active:
            if high < old[2] or low > old[3]:
                continue
            k, l = old[4:]
            c, d = points[k], points[l]
            if ((_area(a,b,c)*_area(a,b,d) < 0 and _area(c,d,a)*_area(c,d,b) < 0)
                    or touches(k,a,b,box) or touches(l,a,b,box)
                    or touches(i,c,d,old) or touches(j,c,d,old)):
                raise ValueError('存在连线交叉、重叠或穿过其他顶点')
        active.append(box)
    return unique


def _avoid_removed(points, faces, removed, required):
    """Flip an auto-generated diagonal if it would undo an explicit erasure."""
    if not isinstance(removed, list):
        raise ValueError('删边记录无效')
    forbidden = set()
    for edge in removed:
        if (not isinstance(edge, list) or len(edge) != 2 or edge[0] == edge[1] or
                any(type(i) is not int or not 0 <= i < len(points) for i in edge)):
            raise ValueError('删除的边索引无效')
        forbidden.add(tuple(sorted(edge)))
    if forbidden & required:
        raise ValueError('同一条边不能同时连接和删除')
    if not forbidden:
        return

    # A neighbouring flip may make a previously concave pair convex.
    while True:
        pairs = {}
        for i, face in enumerate(faces):
            for k in range(3):
                a, b = face[k-1], face[k]
                edge = (min(a,b), max(a,b))
                if edge in forbidden:
                    pairs.setdefault(edge, []).append(i)
        if not pairs:
            return
        changed = set()
        for (a,b), ids in pairs.items():
            if len(ids) != 2 or changed.intersection(ids):
                continue
            i, j = ids
            u, v = (next(x for x in faces[k] if x != a and x != b) for k in ids)
            if (min(u,v), max(u,v)) in forbidden:
                continue
            if _area(points[u],points[v],points[a]) < 0:
                u,v = v,u
            other = np.array([[u,v,a],[v,u,b]], dtype=np.int32)
            if np.all(weave.orient(points,other) >= 1.e-6):
                faces[[i,j]] = other
                changed.update(ids)
        if not changed:
            raise ValueError('自动补面需要使用已删除的边，请手动补一条替代连线或调整顶点')


def _manual_faces(faces, neighbors, required, peaks):
    """Preserve drawn polygons on transparent pixels without filling existing holes."""
    keep = peaks > 0
    if keep.all():
        return faces
    if not keep.any():
        raise ValueError('闭合区域未覆盖原图，生成的三角面都是空面')

    # A hole already has its entire outline represented by surrounding faces.
    # An external support needs at least one edge that would otherwise disappear.
    missing = required.difference(map(tuple, weave.edgelist(faces[keep])[0]))
    if not missing:
        return faces[keep]

    def opposite(face, corner):
        a, b = face[corner-1], face[corner-2]
        return (min(a,b), max(a,b))

    # Follow only auto-generated diagonals within the drawn polygon. This also
    # keeps central triangles that have no user-drawn edge of their own.
    pending = []
    for i in np.flatnonzero(~keep):
        if any(opposite(faces[i], j) in missing for j in range(3)):
            keep[i] = True
            pending.append(i)
    while pending:
        i = pending.pop()
        for j, other in enumerate(neighbors[i]):
            if other >= 0 and not keep[other] and opposite(faces[i], j) not in required:
                keep[other] = True
                pending.append(other)
    return faces[keep]


def _triangulate(points, lines, image, removed):
    """Only fill enclosed regions. Preserve every explicit edge and vertex."""
    import triangle
    required = _check_segments(points.tolist(), lines)
    result = triangle.triangulate(dict(vertices=points, segments=np.asarray(lines, np.int32)), 'pnQ')
    if 'triangles' not in result or not np.array_equal(result['vertices'], points):
        raise ValueError('连线无法形成有效的封闭区域，请检查网格')
    faces = result['triangles']
    _, peaks = weave.raster(points, faces, np.asarray(image.getchannel('A')))
    faces = _manual_faces(faces, result['neighbors'], required, peaks)
    _avoid_removed(points, faces, removed, required)
    edges, _ = weave.edgelist(faces)
    if not required.issubset(map(tuple, edges)):
        raise ValueError('有连线未闭合，请补线让每条边都参与围成面')
    return faces


def validate(data, image, transform, *, check_crossings=True, glued_source=None):
    """Validate exact faces, or triangulate a manually drawn graph once."""
    q, t = _unpack(data, image.size)
    # Evaluate using the same float32 canvas positions as the file writer.
    # Two vertices distinguishable in the editor may merge in the project.
    rounded = weave.rounded(q, transform)
    if not np.isfinite(rounded).all() or len(np.unique(rounded, axis=0)) != len(q):
        raise ValueError('按工程精度换算后存在重合点或无效坐标，请拉开顶点')
    if 'segments' in data:
        t = _triangulate(rounded, data['segments'], image, data.get('removedSegments', []))
    if len(np.unique(t)) != len(q):
        raise ValueError('存在未与三角形连接的孤立点，请删除或连入网格')
    invalid = np.flatnonzero((weave.orient(q, t) <= 0) | (weave.orient(rounded, t) < 1e-6))
    if len(invalid):
        raise ValueError(f'第 {invalid[0]+1} 个三角形已翻面或面积过小，请调整顶点')
    directed = t[:, [0, 1, 1, 2, 2, 0]].reshape(-1, 2)
    if len(np.unique(directed, axis=0)) != len(directed):
        raise ValueError('有重复三角形或连边两侧的三角形重叠')
    if check_crossings:
        try:
            # Also detects a triangle contained in another one or a T-junction.
            _validate_intersections(rounded.tolist(), t.tolist())
        except ValueError as exc:
            raise ValueError('存在连边交叉、三角形重叠或顶点落在未切开的边上') from exc
    # Hand edits do not retain the generator's source edge roles.
    tags = (np.empty((0, 2), dtype=np.int32), np.empty(0, dtype='U1'))
    alpha = np.asarray(image.getchannel('A'))
    if glued_source is not None:
        from linked_mesh import check_glued
        mesh, stats = check_glued(q, t, alpha, transform, glued_source)
    else:
        mesh, stats = weave.check((q, t, *tags), alpha, transform)
    stats.update(type='手工网格', category='manual')
    return mesh, stats

def validate_carried(data,image,transform,original,**kwargs):
    """Accept transparent faces from an exact, reproducible split only."""
    try:
        return validate(data,image,transform,**kwargs)
    except ValueError:
        if original is None or data.get('alphaThreshold',0):raise
        import layer_scope
        q,t=_unpack(data,image.size)
        points,triangles,_=layer_scope.force_split(image,original(),transform)
        if not np.array_equal(q,points) or not np.array_equal(t,triangles):raise
        stats=weave.summary(q,t)
        _,peak=weave.raster(q,t,np.asarray(image.getchannel('A')))
        stats.update(lost=0,empty=int((peak==0).sum()),guides=0)
        return (q,t),stats
