"""Read a CMO3 and check an edit plus two consecutive exports to new paths.

Example: python tests/probe_manual.py input.cmo3 new-output-directory ArtMesh130 ArtMesh235 ArtMesh510
Pick three editable, textured layers. The first needs a solid triangle suitable
for subdivision. The source is never a destination.
"""
from pathlib import Path
import hashlib
import json
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import mesh
import manual
import numpy as np
from paintmesh import orient
from projectio import Project


def main(src, out, one, two, three):
    src = Path(src).resolve(strict=True)
    out = Path(out).resolve()
    out.mkdir(parents=True, exist_ok=False)
    def source_digest():
        with src.open('rb') as stream:
            return hashlib.file_digest(stream, 'sha256').digest()
    initial_hash = source_digest()
    profile = json.loads((Path(mesh.__file__).resolve().parents[1] /
                          'profiles' / 'chazi.json').read_text(encoding='utf-8'))
    def run(action, ids, **options):
        job = dict(action=action, source=str(src), ids=ids, profile=profile, **options)
        # Validate the wire representation as well as Python's in-memory data.
        reply = mesh.run(json.loads(json.dumps(job)), out)
        return json.loads(json.dumps(reply, allow_nan=False))

    original = run('edit', [one], editOriginal=True)
    auto = run('edit', [one])
    data = auto['mesh']
    p = Project(src)
    assert original['mesh']==manual.pack(manual.original(p.original(one))[0], p.image(one).size)
    image = p.image(one)
    q = np.asarray(data['points'])
    t = np.asarray(data['triangles'])
    for face in np.argsort(-orient(q, t)):
        tri = t[face]
        new_triangles = [[int(tri[i-1]), int(tri[i]),len(q)] for i in range(3)]
        changed = dict(data, points=data['points']+[q[tri].mean(axis=0).tolist()],
                       triangles=np.delete(t,face,axis=0).tolist()+new_triangles)
        try:
            manual.validate(changed,image,p._records[one]['affine'])
            break
        except ValueError:
            pass
    else:
        raise RuntimeError('No suitable triangle for insertion')
    checked = run('validate',[one],manualMeshes={one:changed})
    assert checked['stats']['points']==len(q)+1 and checked['stats']['scope']=='manual'
    verified = checked['mesh']
    view = run('preview',[one],manualMeshes={one:verified})
    assert view['mesh']==verified and Path(view['preview']).is_file()

    failed = out/'must-not-exist.cmo3'
    invalid = dict(verified, triangles=verified['triangles']+[[0,1,-1]])
    try:
        run('save',[two,one],manualMeshes={one:invalid},dest=str(failed))
        raise AssertionError('Invalid edit silently skipped')
    except ValueError as exc:
        assert one in str(exc) and not failed.exists(), exc
    budget = profile['params']['limit']
    profile['params']['limit'] = 5
    try:
        run('save',[one],manualMeshes={one:verified},dest=str(failed))
        raise AssertionError('Manual edit bypassed budget')
    except ValueError as exc:
        assert 'limit' in str(exc) and not failed.exists(), exc
    profile['params']['limit'] = budget

    first = run('save',[one,two],manualMeshes={one:verified},
                remember=True,dest=str(out/'first.cmo3'))
    assert [r['scope'] for r in first['records']]==['manual','global']
    assert first['completedMeshes'][one]==verified
    saved = first['completedMeshes']
    profile['params']['density'] = 0.72
    second = run('save',[one,two,three],manualMeshes=saved,preservedIds=[one,two],
                 layerSettings={three:{'profile':profile,'category':'auto'}},
                 remember=True,dest=str(out/'second.cmo3'))
    assert [r['scope'] for r in second['records']]==['preserved','preserved','single']
    assert all(r['status']=='saved' for r in second['records'])
    assert all(second['completedMeshes'][k]==v for k,v in saved.items())
    for result in (first, second):
        doc = Project(Path(result['dest']))
        for key,data in result['completedMeshes'].items():
            reopened,_ = manual.original(doc.original(key))
            assert manual.pack(reopened,doc.image(key).size)==data
        print(result['message'])
    assert source_digest()==initial_hash
    print('Edited vertices', len(q), '->', len(verified['points']),
          'Preserved', len(saved), 'Net output', len(second['completedMeshes']))


if __name__=='__main__':
    main(*sys.argv[1:])
