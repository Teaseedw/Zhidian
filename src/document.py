"""Read CMO3 clipping metadata and verify that it survives a mesh edit."""
from pathlib import Path
from projectio import Project, _attr, _text


def _raw_masks(doc):
    f=doc.field
    masks={}
    for guid,obj in doc.by_guid.items():
        if obj.tag!='CArtMeshSource':continue
        base=f(obj,'super')
        links=f(base,'clipGuidList')
        sources=tuple(_attr(doc.resolve(v),'uuid') for v in links) if links is not None else ()
        masks[guid]=(sources,_text(f(base,'invertClippingMask'))=='true')
    return masks


def load_masks(project):
    current=_raw_masks(project._doc)
    guids={row['guid']:row['id'] for row in project.items}
    for row in project.items:
        sources,invert=current[row['guid']]
        row.update(clips=[guids.get(g,'guid:'+g) for g in sources],inverted=invert)
    return sum(bool(r['clips']) for r in project.items)


def describe_masks(project):
    paths={r['id']:r['path'] for r in project.items}
    return [dict(id=r['id'],target=r['path'],sources=[paths.get(k,k) for k in r['clips']],
                 inverted=r['inverted']) for r in project.items if r['clips']]


def open_document(job,folder,progress):
    source=Path(job['source'])
    if source.suffix.lower()!='.cmo3' or not source.is_file() or source.resolve().suffix.lower()!='.cmo3':
        raise ValueError('Open a saved .cmo3 project')
    progress(0,1,'Reading layers and masks')
    p=Project(source)
    session=Path(job.get('session') or folder).resolve()
    session.mkdir(exist_ok=True,parents=True)
    return p,p.path,session,dict(masks=load_masks(p),warnings=[])


def export_project(project,dest,changes):
    expected=_raw_masks(project._doc)
    def verify(saved):
        if _raw_masks(saved)!=expected:raise ValueError('Mask verification failed. Output not written.')
    project.save(dest,changes,verify_extra=verify)


class PreviewCache:
    """One parsed source, local to a single interactive preview process."""
    def __init__(self):
        self.key = self.document = self.plan = None

    def open(self, job, folder, progress):
        from copy import copy
        import json
        source = Path(job['source']).resolve()
        session = Path(job.get('session') or folder).resolve()
        stat = source.stat()
        key = source, session, json.dumps(job.get("clipEdits"),sort_keys=True), stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns
        if key != self.key:
            self.key = self.document = self.plan = None
            document = open_document(job, folder, progress)
            # Very large sources already occupy substantial memory during
            # geometry generation. Keep only the interpreter warm for these.
            if stat.st_size > 256 * 1024**2:
                return document
            self.document = document
            self.key = key
        base, path, session, info = self.document
        # The model and geometry arrays are read-only in a preview. Unlock,
        # shared texture cutouts and linked meshes belong to this job only.
        project = copy(base)
        project.items = [row.copy() for row in base.items]
        project._records = {key: rec.copy() for key, rec in base._records.items()}
        return project, path, session, info
