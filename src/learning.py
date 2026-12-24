"""Read-only, per-category calibration from finished Cubism ArtMeshes.

Compare each original UV mesh with an offline trial on its own source image.
Only aggregate, validated numeric parameters leave the process in a profile.
"""
from collections import Counter, defaultdict
from hashlib import blake2b
import math
from pathlib import Path
from statistics import median
import struct
import uuid
import zlib

import numpy as np
from PIL import Image

import profiles
import weave
from paintmesh import classify, edgelist, orient
from projectio import Project


_FIELDS = {s['key']: s for s in profiles.DEFINITIONS}
# Bound the cost of probing a large reference, including the distance fields
# allocated by the geometry engine. One image and one document at a time.
_MAX_PIXELS = 2_000_000
_PER_BUCKET = 10


def _candidates(project):
    """Image-and-mesh identities, independent of paths and ArtMesh identifiers."""
    groups = defaultdict(list)
    fingerprints = set()
    files = {}
    for item in project.items:
        rec = project._records[item['id']]
        w, h = item['width'], item['height']
        # Bound or locked meshes are valid references. Project._analyse first
        # decodes the original UVs, then applies the much stricter write guards.
        if ('xy' not in rec or item['default'] or not 10 <= len(rec['xy']) <= 32767
                or w*h > _MAX_PIXELS or min(w,h) < 3 or not 16 <= max(w,h) <= 8192):
            continue
        q, t = rec['xy'], rec['faces']
        if not np.isfinite(q).all() or np.max(abs(q)) > 4 * max(w,h):
            continue
        # Skinning often creates multiple narrow strips on the same full image.
        # Do not compare a strip to a trial that covers the whole image.
        if np.max(np.ptp(q, axis=0) / [w,h]) < .45:
            continue
        key = rec['filename']
        if key not in files:
            start, size = project._files[key]
            data = memoryview(project._doc.data)[start:start+size]
            files[key] = blake2b(data, digest_size=16).digest()
        digest = blake2b(files[key], digest_size=16)
        digest.update(np.rint(q * 100).astype('<i8').tobytes())
        digest.update(t.astype('<i4', copy=False).tobytes())
        token = digest.digest()
        if token in fingerprints:
            continue
        fingerprints.add(token)
        bucket = classify(item['path'])
        if max(w,h) >= 5*min(w,h) or any(k in item['name'] for k in ('脸线','眼线','绳','描边')):
            bucket = 'line-candidates'
        groups[bucket].append((w*h, token, item))
    return groups, fingerprints


def _strata(groups):
    # Try a median-sized item per size stratum. If a probe fails, allow one
    # replacement from the same stratum. Actual class comes from weave.build.
    result = []
    for key in sorted(groups):
        group = sorted(groups[key], key=lambda row: row[:2])
        n = min(len(group), _PER_BUCKET)
        for i in range(n):
            segment = group[i*len(group)//n:(i+1)*len(group)//n]
            mid = (len(segment)-1)/2
            indices = sorted(range(len(segment)), key=lambda j: abs(j-mid))[:2]
            result.append([segment[j][2] for j in indices])
    return result


def _features(q, triangles):
    """Measure boundary and interior separately, in source-image space."""
    if (len(q) < 10 or len(triangles) < 6 or len(np.unique(triangles)) != len(q)
            or len(np.unique(q, axis=0)) != len(q)):
        raise ValueError('Incomplete sample or isolated points')
    cross = orient(q, triangles)
    if not (np.all(cross > 1e-6) or np.all(cross < -1e-6)):
        raise ValueError('Flipped or flat faces')
    edges, counts = edgelist(triangles)
    boundary = counts == 1
    if boundary.sum() < 6 or counts.max() > 2:
        raise ValueError('Unknown contour')
    lengths = np.linalg.norm(q[edges[:,1]] - q[edges[:,0]], axis=1)
    if np.min(lengths) < .001:
        raise ValueError('Coincident vertices')
    rim = float(np.median(lengths[boundary]))
    # Exclude the exterior, middle and inner protection lines from the
    # interior statistic, retaining links from the inner rail to the core.
    exterior = np.zeros(len(q), dtype=bool)
    exterior[edges[boundary]] = True
    middle = exterior.copy()
    middle[edges[exterior[edges].any(axis=1)]] = True
    inner = middle.copy()
    inner[edges[middle[edges].any(axis=1)]] = True
    deep = ~middle[edges].any(axis=1) & ~inner[edges].all(axis=1)
    core = float(np.median(lengths[deep])) if deep.sum() >= 10 else None
    return rim, core, float(inner.mean())


def _compare(project, item, profile):
    key = item['id']
    original, triangles = project.original(key)
    rim, core, _ = _features(original, triangles)
    with project.image(key) as image:
        box = image.getchannel('A').getbbox()
        if not box or max(box[2]-box[0],box[3]-box[1]) < 16:
            raise ValueError('Art missing or too small')
        extent = np.subtract(box[2:], box[:2])
        slack = np.maximum(2., .04*extent)
        if (np.any(original.min(axis=0) > box[:2]+slack)
                or np.any(original.max(axis=0) < box[2:]-slack)
                or np.any(np.ptp(original, axis=0) > 2*extent + 40)):
            raise ValueError('Mesh and image sizes differ')
        from meshpolicy import layer_options
        from overview import canvas_size
        import layer_scope
        from meshpolicy import active_image
        rec=project._records[key]
        canvas=canvas_size(project)
        opts=layer_scope.resolve(image,item['path'],rec['affine'],canvas,dict(profile=profile))
        params=opts['profile']['params']
        mask=active_image(layer_scope.artwork(image),params['alphaThreshold'])
        layout=layer_options(mask,rec['affine'],canvas,params['canvasAdapt'],params['sizeContrast'])
        cfg=profiles.for_category(opts['profile'],opts['category'])
        if cfg['outlineOnly']:
            trial,stats=layer_scope.outline(mask,rec,opts,cfg,canvas)
        else:
            trial,stats=weave.build(mask,item['path'],dict(opts,**layout))
    pitch, fill, share = _features(*trial[:2])
    return stats['category'], (
        math.log(rim/pitch),
        math.log(len(trial[0])/len(original)),
        math.log(core/fill) if core and fill else None,
        share,
    )


def _fit(groups, kind, base):
    """Equal project weights, robust layer medians and a damped log-space fit."""
    count = sum(map(len, groups))
    def pooled(column):
        centers = []
        for group in groups:
            values = [row[column] for row in group if row[column] is not None]
            if values:
                centers.append(median(values))
        return median(centers) if centers else None

    rim, fewer, interior, share = map(pooled, range(4))
    # A single project (especially a single layer) should move the starting
    # preset only part of the way toward the observed geometric differences.
    strength = .84 * count/(count+3) * (1-.18/len(groups))
    if kind == 'stroke':
        # A stroke is 1D. Along-curve spacing and station count give two
        # estimates of the same scale. Preserve brush margin and row count.
        updates = {'strokeSpacing': (.5*(rim+fewer), .35)}
    else:
        # x = -.5 log density ratio, y = log edge-spacing ratio,
        # z = -.5 log detail ratio. Rails scale in 1D, fill scales in 2D.
        # Unit changes incur ridge penalties to prefer modest corrections.
        fit_fill = sum(row[2] is not None for g in groups for row in g) >= 2
        design = [[1,1,0], [2-share,share,2*(1-share)]]
        targets = [rim, fewer]
        weights = [1., .4]
        if fit_fill:
            design.append([1,0,1])
            targets.append(interior)
            weights.append(.9)
        a = np.asarray(design, dtype=float)
        if not fit_fill:
            a[:,2] = 0
        w = np.diag(weights)
        x,y,z = np.linalg.solve(a.T@w@a + np.diag([.38,.95,.7]),
                                a.T@w@np.clip(targets, -1.6, 1.6))
        updates = {'density': (-2*x,.60), 'edgeSpacing': (y,.29)}
        if fit_fill:
            updates['detail'] = (-2*z,.36)
    values = {}
    for field, (delta, bound) in updates.items():
        spec = _FIELDS[field]
        raw = base[field]*math.exp(max(-bound, min(bound, strength*delta)))
        step = spec['step']
        if abs(raw-base[field]) < step/2:
            continue
        value = round(max(spec['min'],min(spec['max'],round(raw/step)*step)), 4)
        if value != base[field]:
            values[field] = value
    return values


def learn(job, folder, progress):
    """Produce a v1 profile in memory. The desktop owns the Save As operation."""
    sources = job.get('sources')
    if not isinstance(sources, list) or not sources:
        raise ValueError('Select one or more meshed CMO3 projects.')
    if any(not isinstance(s,str) or not s.strip() or Path(s).suffix.lower() != '.cmo3'
           for s in sources):
        raise ValueError('Select meshed .cmo3 projects.')
    base = profiles.from_job(job)
    profile = profiles.normalize(dict(base, name=job.get('name','My style')))
    progress(0,100,'Checking references')
    seen = set()
    seen_paths = set()
    projects, samples = 0, 0
    per_class = defaultdict(list)
    skipped = Counter()
    for index, source in enumerate(sources):
        def report(fraction, message):
            done = int(98*(index+fraction)/len(sources))
            progress(done,100,f'project {index+1}/{len(sources)}  {message}')
        report(0,'Reading artwork and mesh')
        try:
            path = Path(source).resolve(strict=True)
            if path in seen_paths:
                skipped['Duplicate'] += 1
                continue
            seen_paths.add(path)
            project = Project(path)
        except (OSError, ValueError, RuntimeError, ArithmeticError, IndexError, KeyError,
                TypeError, AttributeError, struct.error, zlib.error):
            skipped['Unreadable'] += 1
            continue
        try:
            buckets, tokens = _candidates(project)
            if not tokens:
                skipped['No usable mesh'] += 1
                continue
            if len(tokens & seen) >= .95*len(tokens):
                skipped['Duplicate or near duplicate'] += 1
                continue
            strata = _strata({k:[r for r in rows if r[1] not in seen]
                               for k,rows in buckets.items()})
            current = defaultdict(list)
            for j, candidates in enumerate(strata):
                report((j+.2)/len(strata), f'Comparing with artwork  {j+1}/{len(strata)}')
                for item in candidates:
                    try:
                        kind, example = _compare(project, item, base)
                    except (ValueError, ArithmeticError, IndexError, RuntimeError,
                            OSError, Image.DecompressionBombError, np.linalg.LinAlgError):
                        continue
                    current[kind].append(example)
                    break
            if not current:
                skipped['No comparable layers'] += 1
                continue
            seen.update(tokens)
            projects += 1
            for kind, group in current.items():
                per_class[kind].append(group)
                samples += len(group)
        finally:
            del project
    reasons = [f'{key} {n}  ' for key,n in skipped.items()]
    if not projects:
        raise ValueError('No samples. Choose hand-meshed CMO3 projects.'
                         'Keep the original art. Quads, tiny and incomplete meshes are skipped.' + '，'.join(reasons))
    details, lines, warnings = [], [], []
    for kind, label in profiles.CATEGORIES.items():
        groups = per_class.get(kind)
        if not groups:
            continue
        n = sum(map(len, groups))
        changes = _fit(groups, kind, profiles.for_category(base, kind))
        if changes:
            profile['overrides'].setdefault(kind, {}).update(changes)
        details.append(dict(category=kind,label=label,projects=len(groups),samples=n,changes=changes))
        values = '、'.join(f"{_FIELDS[k]['label']} {v:g}" for k,v in changes.items())
        lines.append(f'{label} ({n}  layers)  ' + (values or 'Unchanged'))
    if reasons:
        warnings.append('Skipped' + '，'.join(reasons) + '。')
    if projects < 2 or samples < 12:
        warnings.append('Limited samples. For better results, try several hand-meshed characters.')
    if not any(d['changes'] for d in details):
        warnings.append('No meaningful differences detected.')
    # The link is opaque. No file names, image bytes, mesh data or paths are
    # copied into the portable preset. Starting presets are never modified.
    profile['caseLibrary'] = 'learn-v1-' + uuid.uuid4().hex
    profile = profiles.normalize(profile)
    message = f'Processed  {projects}  projects, sampled  {samples}  layers.'
    summary = '\n'.join([message, *lines, *warnings])
    progress(100,100,message)
    return dict(profile=profile, message=message, summary=summary, details=details,
                projects=projects, samples=samples, warnings=warnings)
