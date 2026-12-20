"""Source-layer pixel coordinates shared by the mesh editor and the CMO3 writer."""
import math

import numpy as np

import weave
from _native_mesh import _validate_intersections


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


def _unpack(data, size):
    if not isinstance(data, dict) or set(data)-{'alphaThreshold'} != {'width', 'height', 'points', 'triangles'}:
        raise ValueError('手工网格需要原图宽高、点坐标和三角形索引')
    if (type(data['width']) is not int or type(data['height']) is not int or
            (data['width'], data['height']) != size):
        raise ValueError('手工网格的尺寸与当前原图不符，请重新打开该层')
    points, triangles = data['points'], data['triangles']
    if not isinstance(points, list) or not 3 <= len(points) <= 32767:
        raise ValueError('单层网格需要 3 至 32767 个顶点')
    if not isinstance(triangles, list) or not triangles:
        raise ValueError('网格中至少需要一个三角形')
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


def validate(data, image, transform, *, check_crossings=True, glued_source=None):
    """Check submitted faces without silently rebuilding their connectivity."""
    q, t = _unpack(data, image.size)
    # Evaluate using the same float32 canvas positions as the file writer.
    # Two vertices distinguishable in the editor may merge in the project.
    rounded = weave.rounded(q, transform)
    if not np.isfinite(rounded).all() or len(np.unique(rounded, axis=0)) != len(q):
        raise ValueError('按工程精度换算后存在重合点或无效坐标，请拉开顶点')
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
    if glued_source is not None:
        from linked_mesh import check_glued
        mesh,stats=check_glued(q,t,np.asarray(image.getchannel('A')),transform,glued_source)
    else:
        mesh, stats = weave.check((q, t, *tags), np.asarray(image.getchannel('A')), transform)
    stats.update(type='手工网格', category='manual')
    return mesh, stats
