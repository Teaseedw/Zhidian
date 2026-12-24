"""Classify unfiltered artwork once, before applying the category's Alpha cutoff."""
import meshpolicy
import profiles
import weave
import linked_mesh
import numpy as np
import re
from PIL import Image
from scipy import ndimage as ndi
from scipy.spatial import cKDTree
from paintmesh import _rings, classify


def artwork(image):
    """Ignore only detached near-invisible specks in the working mask."""
    alpha = np.asarray(image.getchannel('A'))
    faint = (alpha > 0) & (alpha <= 2)
    if not faint.any() or not (alpha > 2).any():
        return image
    # Label the entire nonzero support. An antialiased edge attached to
    # paint, even by a single diagonal pixel, must never be stripped.
    labels, count = ndi.label(alpha > 0, np.ones((3, 3), bool))
    if count == 1:
        return image
    small = np.bincount(labels.ravel()) <= 8
    small[0] = False
    small[labels[alpha > 2]] = False
    if not small.any():
        return image
    mask = alpha.copy()
    mask[small[labels]] = 0
    result = image.copy()
    result.putalpha(Image.fromarray(mask))
    return result


def _simplify_ring(points, tolerance):
    # Split the closed contour into two arcs, then keep the bends that
    # exceed the allowed distance from a chord.
    far = np.argmax(np.sum((points - points[0])**2, axis=1))
    pts = np.vstack([points, points[0]])
    keep = {0, far}
    pending = [(0, far), (far, len(points))]
    while pending:
        i, j = pending.pop()
        if j <= i + 1:
            continue
        chord = pts[j] - pts[i]
        offset = pts[i+1:j] - pts[i]
        along = np.clip(offset @ chord / max(chord @ chord, 1.e-12), 0., 1.)
        error = np.linalg.norm(offset - along[:, None]*chord, axis=1)
        peak = error.argmax()
        if error[peak] > tolerance:
            k = i + 1 + peak
            keep.add(k)
            pending.extend(((i, k), (k, j)))
    return pts[sorted(keep)]


def protect_holes(mesh, stats, alpha, affine):
    """Constrain significant enclosed transparent regions before symmetry or glue."""
    import triangle
    empty = alpha == 0
    if not empty.any():
        return mesh, stats
    regions, _ = ndi.label(empty, np.ones((3, 3), bool))
    enclosed = np.bincount(regions.ravel()) >= 48
    enclosed[0] = False
    enclosed[regions[[0, -1], :]] = False
    enclosed[regions[:, [0, -1]]] = False
    if not enclosed.any():
        return mesh, stats
    rings = []
    for label, (ys, xs) in enumerate(ndi.find_objects(regions), 1):
        if not enclosed[label] or min(ys.stop-ys.start, xs.stop-xs.start) < 7:
            continue
        dist = ndi.distance_transform_edt(np.pad(regions[ys,xs] == label, 1))
        radius = dist.max()
        if radius < 4:
            continue
        # Leave a narrow margin on the transparent side of the edge.
        inset = min(2., max(1.2, .08 * radius))
        for line in _rings(dist, inset):
            ring = _simplify_ring(line, min(1., inset*.67))
            if len(ring) >= 4:
                rings.append(ring + [xs.start-1, ys.start-1])
    if not rings:
        return mesh, stats
    q, faces, tags, kinds = mesh
    # Leave the rest of the mesh intact. Release only edges near the
    # new rim, including long diagonals that cross the opening.
    edges, _ = weave.edgelist(faces)
    keep = np.ones(len(edges), bool)
    retained = np.ones(len(q), bool)
    if sum(map(len, rings)) > 32767:
        return mesh, stats
    ends = q[edges]
    edge_lo, edge_hi = ends.min(axis=1), ends.max(axis=1)
    for ring in rings:
        lo, hi = ring.min(axis=0)-1., ring.max(axis=0)+1.
        keep &= np.any((edge_hi < lo) | (edge_lo > hi), axis=1)
        # Remove interior vertices and near-duplicates of the new rim.
        near = np.flatnonzero(retained & np.all((q >= lo) & (q <= hi),axis=1))
        if near.size:
            retained[near] &= ~weave._clip_inside(q[near], np.stack((ring, np.roll(ring, -1, axis=0)), axis=1))
            retained[near] &= cKDTree(ring).query(q[near])[0] > 1.
    remap = np.cumsum(retained)-1
    keep &= retained[edges].all(axis=1)
    constraints = [remap[edges[keep]]]
    offset = int(retained.sum())
    for ring in rings:
        ids = np.arange(offset, offset+len(ring))
        constraints.append(np.column_stack((ids, np.roll(ids, -1))))
        offset += len(ring)
    if offset > 32767:
        return mesh, stats
    points = np.vstack([q[retained], *rings])
    data = triangle.triangulate(dict(vertices=points,segments=np.vstack(constraints).astype(np.int32)), 'pQ')
    if 'triangles' not in data or len(data['vertices']) != len(points):
        return mesh, stats
    t = data['triangles']
    _, peak = weave.raster(points,t,alpha)
    t = t[peak>0]
    used, inv = np.unique(t.ravel(), return_inverse=True)
    t = inv.reshape(-1,3).astype(np.int32)
    if not len(t):
        return mesh, stats
    tagged = {tuple(sorted(remap[e])): kind for e,kind in zip(tags,kinds) if retained[e].all()}
    pairs, degree = weave.edgelist(t)
    labels = ['outer' if n == 1 else tagged.get(tuple(used[e]), '') for e,n in zip(pairs,degree)]
    labels = np.asarray(labels)
    try:
        result, metrics = weave.candidate((points[used],t,pairs[labels!=''],labels[labels!='']),alpha,affine)
    except ValueError:
        return mesh, stats
    return result, dict(stats, **metrics)


def refine(image, source, generated, affine, pins):
    """Trimming a transparent triangle can delete a fixed rim edge or pin."""
    try:
        return weave.refine_cutout(image, source, generated, affine, pins)
    except ValueError as error:
        if 'Crop or glue changed' not in str(error):
            raise
        old, faces = source
        # Insert ordinary candidates into the old triangles. The existing
        # glued mesh validator permits only pre-existing transparent faces.
        mesh, stats = linked_mesh._subdivide(old, faces, generated[0],
                                            np.asarray(image.getchannel('A')), dict(affine=affine))
        if len(mesh[0]) == len(old):
            raise
        return mesh, stats


def force_split(image, source, affine):
    """Explicit failed-layer recovery. Keep every original edge and vertex."""
    from _native_mesh import _validate_intersections
    old, faces = source
    _validate_intersections(old.tolist(), faces.tolist())
    area = weave.orient(old, faces)
    if np.all(area < 0):
        faces = faces[:, [0, 2, 1]]
        area = -area
    if np.any(area < 1.e-6):
        raise ValueError('Cannot force mesh on flipped or degenerate faces')
    alpha = np.asarray(image.getchannel('A'))
    covered, peak = weave.raster(old, faces, alpha)
    if np.any((covered == 0) & (alpha > 0)):
        raise ValueError('The original mesh does not cover all visible pixels')
    # Prefer large painted faces. Avoid repeated densification of tiny faces.
    candidates = np.flatnonzero((peak > 0) & (area >= 6.))
    limit = min(512, 32767 - len(old))
    if not len(candidates) or limit <= 0:
        raise ValueError('No visible triangles can be split safely. Original mesh retained.')
    ids = candidates[np.argsort(-area[candidates], kind='stable')[:limit]]
    chosen = faces[ids]
    points = np.vstack([old, old[chosen].mean(axis=1)])
    new = np.arange(len(old), len(points), dtype=np.int32)
    children = [np.column_stack((chosen[:, i], chosen[:, (i+1)%3], new)) for i in range(3)]
    triangles = np.vstack([np.delete(faces, ids, axis=0), *children])
    if np.min(weave.orient(weave.rounded(points, affine), triangles)) < 1.e-6:
        raise ValueError('Insufficient precision to subdivide the original mesh')
    return points, triangles, chosen

def identify(image, path, affine, canvas):
    leaf = str(path).replace('\\', '/').split('/')[-1]
    # Name takes precedence over stroke geometry, including very long lashes.
    lash = r'睫毛?|まつ[げ毛]|マツゲ|속눈썹|(?<![a-z])(?:(?:upper|lower|top|bottom|left|right)[ _-]?)?(?:eye[ _-]?)?lash(?:es)?(?![a-z])'
    parent = str(path).replace('\\', '/').split('/')[-2:-1]
    if re.search(lash, leaf, re.I) or (parent and re.fullmatch(
            r'[\s_.\d左右上下LR-]*(?:'+lash+r')[\s_.\d左右上下LR-]*', parent[0], re.I)):
        return 'eyelash'
    if re.search(r'蝴蝶[结結]|[丝絲][带帶]|[发髮][结結]|リボン|\b(?:bowknot|bow|ribbon)\b', leaf, re.I):
        return 'jewel'
    if linked_mesh.is_skin(path):
        return 'skin'
    image = artwork(image)
    layout = meshpolicy.layer_options(image, affine, canvas, 0)
    if classify(leaf, 'auto', layout.get('paintedSpan')) != 'normal':
        path = leaf
    # Use fixed settings so density/Alpha edits cannot switch their own scope.
    _, stats = weave.build(image, path, dict(identifyOnly=True, rows=2, density=.5, **layout), affine)
    return stats['category']

def resolve(image, path, affine, canvas, options):
    code = options.get('category', 'auto')
    if code == 'auto':
        code = identify(image, path, affine, canvas)
    profile = options['profile']
    local = profiles.for_category(profile, code)
    params = dict(profile['params'], rows=local['rows'], alphaThreshold=local['alphaThreshold'])
    return dict(options, profile=dict(profile, params=params), category=code)


def outline(image, rec, options, cfg, canvas, *, fixed_edge=False):
    """Trace the outside silhouette, optionally with one inset guard row."""
    import triangle
    if rec.get('gluePins'):
        raise ValueError('Turn off Outline only to preserve glue anchors')
    alpha = np.asarray(image.getchannel('A'))
    if not alpha.any():
        raise ValueError('Transparent layer')
    silhouette = ndi.binary_fill_holes(alpha != 0)
    # The size correction must not change when a hole opens inside the same rim.
    shape = Image.new('LA', image.size)
    shape.putalpha(Image.fromarray(silhouette.astype(np.uint8)))
    scale = meshpolicy.layer_options(shape, rec['affine'], canvas, cfg['canvasAdapt'], cfg['sizeContrast'])
    density = cfg['density'] * scale['edgeScale']
    pitch = np.clip((5 + .04*min(alpha.shape)) * cfg['edgeSpacing'] /
                    np.sqrt(max(.008, density)), 2.5, 160.)
    # Fill holes only for tracing. Validate coverage against the original mask.
    margin = min(12., cfg['outerDistance'] or np.clip(pitch*.13, .9, 3.))
    pad = int(np.ceil(margin))+2
    dist = ndi.distance_transform_edt(np.pad(~silhouette, pad, constant_values=True))
    last = None
    for radius in (max(.65, margin), .65):
        # Closing a narrow channel during dilation may create another hole.
        outside = ~ndi.binary_fill_holes(dist < radius)
        field = np.where(outside, dist, np.minimum(dist, radius*.95))
        vertices, faces = [], []
        offset = 0
        for line in _rings(field, radius):
            ring = _simplify_ring(line-pad, radius*.72)
            if len(ring) < 3:
                ring = line-pad
            delta = np.roll(ring, -1, axis=0) - ring
            counts = np.maximum(1, np.rint(np.linalg.norm(delta, axis=1)/pitch).astype(int))
            if offset + counts.sum() > 32767:
                raise ValueError('Too many outline vertices. Lower the density.')
            q = np.vstack([a + d * (np.arange(n)[:, None]/n)
                           for a, d, n in zip(ring, delta, counts)])
            ids = np.arange(len(q), dtype=np.int32)
            edges = np.column_stack([ids, np.roll(ids, -1)])
            data = triangle.triangulate(dict(vertices=q, segments=edges), 'pQ')
            if 'triangles' not in data or len(data['vertices']) != len(q):
                break
            vertices.append(q)
            faces.append(data['triangles'].astype(np.int32) + offset)
            offset += len(q)
        else:
            if not vertices:
                continue
            q, t = np.vstack(vertices), np.vstack(faces)
            edges, degree = weave.edgelist(t)
            rim = edges[degree == 1]
            try:
                mesh, stats = weave.candidate((q, t, rim, np.full(len(rim), 'outer')),
                                              alpha, rec['affine'])
                kind = options['category']
                if cfg['outlineOnly']==2:
                    import tip_shape
                    mesh,stats = tip_shape.double_guard(mesh,alpha,silhouette,rec['affine'],kind,
                                                      cfg,pitch,scale['edgeScale'],fixed_edge=fixed_edge)
                if 'matrix' in rec and 'shift' in rec:
                    mesh, stats = weave.check(mesh, alpha, rec['affine'],
                                              uv_map=(rec['matrix'], rec['shift']))
                edges, degree = weave.edgelist(mesh[1])
                if cfg['outlineOnly']==1 and len(np.unique(edges[degree == 1])) != len(mesh[0]):
                    raise ValueError('Unexpected interior vertices in outline mode')
                suffix = ' · Double row' if cfg['outlineOnly']==2 else ''
                stats.update(category=kind, type=profiles.CATEGORIES[kind]+' · Outline only'+suffix)
                return mesh, stats
            except ValueError as exc:
                last = exc
    raise ValueError(f'Outline only failed. {last or "intersecting contours"}')


def generate(project, lookup, plan, key, image, options, canvas, pending_pairs=None):
    """Retry just this layer without mirroring. Both attempts use the normal validators."""
    profile = options['profile']
    mode = profile['params']['symmetryMode']
    cfg = profiles.for_category(profile, options['category'])
    if cfg['outlineOnly']:
        # Mirroring, skin matching and glue refinement can all add interior points.
        rec = project._records[key]
        result, stats = outline(image, rec, options, cfg, canvas)
        if rec.get('cutout') and cfg['outlineOnly']==2:
            # If extending the apex reveals another layer, leave the validated
            # outside rim in place. Both callers recheck the final cutout.
            try:
                if hasattr(project, 'check_cutout'):
                    uv = (result[0] @ rec['matrix'] + rec['shift']).astype(np.float32)
                    project.check_cutout(key, result[0], uv, result[1])
                else:
                    project.check_transfer(key, *result[:2])
            except ValueError:
                result, stats = outline(image, rec, options, cfg, canvas, fixed_edge=True)
        if mode in (1, 2, 3):
            stats.update(symmetryFallback=True)
        return result, stats
    try:
        return linked_mesh.generate(project, lookup, plan, key, image, options, canvas, pending_pairs)
    except (ValueError, ArithmeticError) as original:
        if mode == 4 or (mode == 0 and key not in plan and not options.get('alphaThreshold')):
            raise
        plain = dict(profile, params=dict(profile['params'], symmetryMode=4))
        try:
            mesh, stats = linked_mesh.generate(project, lookup, {}, key, image,
                                               dict(options, profile=plain), canvas)
        except (ValueError, ArithmeticError) as retry:
            raise ValueError(f'{original}. Regular meshing also failed validation. {retry}') from retry
        stats.update(symmetryFallback=True, type=stats['type']+' · Regular mesh fallback')
        return mesh, stats
