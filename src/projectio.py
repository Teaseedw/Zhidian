"""Offline Cubism document adapter. Public coordinates are source-layer pixels.

The bundled _native_* modules come from this workspace's cubism_bridge.
Rigged meshes require an explicit, per-layer opt-in and validated key transfer.
"""
import hashlib
from collections import Counter
import io
from pathlib import Path
import struct
import threading
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image

if __package__:
    from ._native_model import Model
    from ._native_mesh import replace_mesh, mesh_forms, check_extensions
else:
    from _native_model import Model
    from _native_mesh import replace_mesh, mesh_forms, check_extensions


def _fail(test, msg):
    if not test:
        raise ValueError(msg)


def _text(node):
    return (node.text or "").strip() if node is not None else ""


def _attr(node, key):
    return node.get(key, "") if node is not None else ""


def _read(node, n=2, integers=False):
    _fail(node is not None, "Missing mesh data")
    a = np.fromstring(node.text or "", dtype=np.int32 if integers else np.float32, sep=" ")
    _fail(a.size == int(node.get("count", "-1")) and a.size % n == 0, "Invalid mesh length")
    if not integers:
        _fail(np.isfinite(a).all(), "Invalid source positions")
        a = a.astype(float)
    return a.reshape(-1, n)


def _image_table(model):
    return model.files


def _image_sources(doc):
    """Index actual resource references. Names and PSD layer order are not unique."""
    f = doc.field
    by_guid, by_resource = {}, {}
    for image in doc.root.iter("CModelImage"):
        if not len(image):
            continue
        guid = _attr(f(image, "guid"), "uuid")
        manager = f(image, "cachedImageManager")
        raw = f(manager, "rawImage")
        if raw is None or raw.tag == "null":
            raw = f(image, "_filteredImage")
        if raw is None or raw.tag == "null":
            continue
        if guid:
            by_guid[guid] = raw if by_guid.get(guid, raw) is raw else None
        caches = f(manager, "cachedImages")
        if caches is not None:
            for link in caches:
                cache = f(doc.resolve(link), "_cachedImageResource")
                if cache is not None:
                    by_resource.setdefault(cache, set()).add(raw)
    return by_guid, by_resource


def _source_image(doc, sources, base, texture):
    """Texture UVs normalize the full model image, not the padded mip bitmap."""
    f = doc.field
    rendered = f(texture, "srcImageResource")
    by_guid, by_resource = sources
    choices = by_resource.get(rendered, set())
    extensions = f(base, "_extensions")
    if extensions is not None:
        for link in extensions:
            ext = doc.resolve(link)
            if ext.tag != "CTextureInputExtension":
                continue
            active = f(ext, "currentTextureInputData")
            if active is None or active.tag != "CTextureInput_ModelImage":
                continue
            key = _attr(f(active, "_modelImageGuid"), "uuid")
            model_image = by_guid.get(key)
            if model_image is not None:
                _fail(not choices or model_image in choices or model_image is rendered,
                      "Texture mismatch. Original retained.")
                return model_image
    # Older documents may only link via the image cache. Never guess by size.
    _fail(len(choices) <= 1, "Ambiguous texture reference")
    return next(iter(choices), rendered)


def _glue_targets(doc):
    f = doc.field
    return {_attr(f(e, k), "uuid") for e in doc.root.iter("CGlueSource")
            for k in ("targetArtMeshA_guid", "targetArtMeshB_guid")}


def _parts(doc):
    f = doc.field
    result = {}
    for part in doc.root.iter("CPartSource"):
        part_id = _attr(f(part, "guid"), "uuid")
        if not part_id or _attr(f(part, "id"), "idstr") == "__RootPart__":
            continue
        base = f(part, "super")
        name = _text(f(base, "localName")) or _attr(f(part, "id"), "idstr") or "Untitled group"
        result[part_id] = (name, _attr(f(base, "parentGuid"), "uuid"),
                           _text(f(base, "isLocked")) == "true")
    return result


def _part_order(doc):
    # Cubism stores the Parts palette separately from the drawable table.
    # Keep intervening drawables and duplicate folder names in their own slots.
    rank={}
    f=doc.field
    for part in doc.root.iter('CPartSource'):
        children=f(part,'_childGuids')
        if children is None:
            continue
        for pos,child in enumerate(children):
            uid=_attr(doc.resolve(child),'uuid')
            if uid:rank.setdefault(uid,pos)
    return rank


def _glue_pins(doc, guid, edit):
    f=doc.field
    ids=list(map(int,_text(f(edit,'pointUid')).split()))
    lookup={u:index for index,u in enumerate(ids)}
    _fail(len(lookup)==len(ids),"Duplicate glue indices")
    pins=set()
    for glue in doc.root.iter("CGlueSource"):
        for offset,side in enumerate(('targetArtMeshA_guid','targetArtMeshB_guid')):
            if _attr(f(glue,side),'uuid')!=guid:continue
            links=f(glue,'bindVertexUids')
            values=list(map(int,_text(links).split()))
            _fail(len(values)%2==0 and len(values)==int(_attr(links,'count') or -1),"Invalid glue anchors")
            for uid in values[offset::2]:
                _fail(uid in lookup,"Missing glue vertex")
                pins.add(lookup[uid])
    return sorted(pins)


def _is_quad(xy, faces, edit, field):
    if len(xy) != 4 or len(faces) != 2 or edit.get("nextPointUid") != "4":
        return False
    # A default imported quad uses all four original UIDs and five edges.
    if _attr(field(edit, "edge"), "count") != "10" or _text(field(edit, "pointUid")).split() != list("0123"):
        return False
    if len(np.unique(faces)) != 4:
        return False
    # Check the actual rectangle in layer space, independent of vertex order.
    lo, hi = xy.min(0), xy.max(0)
    if np.any(hi - lo < .1):
        return False
    flags = xy > (lo + hi) * .5
    return bool(np.max(np.abs(xy - np.where(flags, hi, lo))) < .01 and
                len(set(map(tuple, flags))) == 4)


def _editor(doc, base):
    f = doc.field
    extensions = [doc.resolve(e) for e in f(base, "_extensions")]
    check_extensions(doc, extensions)
    edits = [f(e, "editableMesh") for e in extensions if e.tag == "CEditableMeshExtension"]
    _fail(len(edits) == 1 and edits[0] is not None, "No editable mesh")
    return edits[0]


def _digest(node):
    return hashlib.sha256(ET.tostring(node, encoding="utf-8")).digest()


class Project:
    def __init__(self, path):
        self.path = Path(path).resolve(strict=True)
        _fail(self.path.suffix.lower() == ".cmo3", "Choose a saved  .cmo3 project")
        self._lock = threading.RLock()
        try:
            self._doc = doc = Model(self.path)
            self._files = _image_table(doc)
        except (ValueError, IndexError, KeyError, ET.ParseError, struct.error) as exc:
            raise ValueError(f"Cannot read  CMO3 projects.{exc}\nKeep the original and open in  Cubism  to check the project.") from exc
        self.items = []
        self._records = {}
        f = doc.field
        parts, glued = _parts(doc), _glue_targets(doc)
        self._sources = _image_sources(doc)
        for guid, mesh in doc.by_guid.items():
            if mesh.tag != "CArtMeshSource":
                continue
            obj = f(mesh, "super")
            base = f(obj, "super")
            identifier = _attr(f(obj, "id"), "idstr")
            if identifier in doc.ambiguous:
                identifier = "guid:" + guid
            name = _text(f(base, "localName")) or identifier
            # The tree must distinguish two groups with the same displayed
            # name and handle names containing a literal slash.
            folder_ids, folder_names = [], []
            parent = _attr(f(base, "parentGuid"), "uuid")
            seen = set()
            locked = _text(f(base, "isLocked")) == "true"
            while parent in parts and parent not in seen:
                seen.add(parent)
                folder_ids.append(parent)
                part_name, parent, part_locked = parts[parent]
                locked = locked or part_locked
                folder_names.append(part_name)
            folder_ids.reverse()
            folder_names.reverse()
            forms = f(mesh, "keyforms")
            item = dict(id=identifier, guid=guid, name=name, path="/".join([*folder_names, name]),
                        folderIds=folder_ids, folderNames=folder_names,
                        points=int(_attr(f(mesh, "positions"), "count") or 0)//2,
                        keys=len(forms) if forms is not None else 0, width=0, height=0,
                        safe=False, reason="", default=False, glued=guid in glued, canUnlock=False)
            entry = dict(guid=guid, mesh=mesh)
            self._records[identifier] = entry
            try:
                self._analyse(entry, item, guid in glued, locked)
                item["safe"] = not item["canUnlock"]
            except (KeyError, TypeError, AttributeError, ValueError, IndexError,
                    OverflowError, np.linalg.LinAlgError) as exc:
                item["reason"] = str(exc) or "Unsupported layer structure"
            entry["reason"] = item["reason"]
            self.items.append(item)
        _fail(self.items, "No recognizable  ArtMesh")
        rank=_part_order(doc)
        fallback={}
        for row in self.items:
            for guid in [*row["folderIds"],row["guid"]]:
                fallback.setdefault(guid,len(fallback))
        self.items.sort(key=lambda row:tuple((rank.get(g,10**9),fallback[g])
                          for g in [*row["folderIds"],row["guid"]]))
        usage = Counter(rec.get("filename") for rec in self._records.values())
        for rec in self._records.values():
            rec["shared"] = usage[rec.get("filename")] > 1

    def _analyse(self, entry, item, glued, locked):
        doc, m = self._doc, entry["mesh"]
        f = doc.field
        drawable = f(m, "super")
        base = f(drawable, "super")
        texture = f(m, "texture")
        res = _source_image(doc, self._sources, base, texture)
        filename = _attr(f(res, "imageFileBuf"), "path")
        _fail(filename in self._files, "No embedded artwork")
        w, h = int(res.get("width")), int(res.get("height"))
        _fail(w > 0 and h > 0, "Invalid dimensions")
        item.update(width=w, height=h)
        entry.update(filename=filename, size=(w, h), imageResource=res,
                     cached=res is not f(texture, "srcImageResource"))
        # An active 1/2 or 1/4 cache includes extra transparent storage.
        # Only its normalized logical UV transform belongs in the mapping.
        # Keep the original texture object and the Cubism cache level intact.
        tr = f(texture, "transformImageResource01toLogical01")
        _fail(tr is not None, "Missing image transform")
        t = np.array([[float(tr.get(f"m{i}{j}")) for j in range(3)] for i in range(2)])
        _fail(np.isfinite(t).all(), "Invalid UV transform")
        matrix, shift = t[:, :2].T / np.array([w, h])[:, None], t[:, 2]
        inverse = np.linalg.inv(matrix)
        uv = _read(f(m, "uvs"))
        xy = (uv - shift) @ inverse
        faces = _read(f(m, "indices"), 3, True)
        _fail(len(xy) >= 3 and len(faces) and faces.min() >= 0 and faces.max() < len(xy),
              "Invalid original mesh")
        entry.update(xy=xy, faces=faces, matrix=matrix, shift=shift)
        _fail(item["keys"] > 0, "Missing keyform")
        reasons = []
        if locked:
            reasons.append("Layer or part locked")
        _fail(_attr(f(m, "textureState"), "v") == "MODEL_IMAGE", "Original model images only")
        target = f(drawable, "targetDeformerGuid")
        _fail(target is not None, "Missing deformer link")
        if _attr(target, "note") != "ROOT":
            _fail(_attr(target, "uuid") in doc.by_guid, "Missing parent deformer")
            reasons.append("Deformer attached")
        if item["keys"] > 1 or len(f(f(base, "keyformGridSource"), "keyformBindings")):
            reasons.append(f"{item['keys']}  keyforms")
        morph = f(f(base, "keyformMorphTargetSet"), "_morphTargets")
        if morph is not None and len(morph):
            reasons.append("Blend shape")
        edit = _editor(doc, base)
        if check_extensions(doc,[doc.resolve(e) for e in f(base,'_extensions')]):
            reasons.append('Path will be rebound')
        if glued:
            entry["gluePins"]=_glue_pins(doc,entry["guid"],edit)
            reasons.insert(0,"Glued. Confirm to preserve anchors.")
        item["default"] = _is_quad(xy, faces, edit, f)
        orig = _read(f(m, "positions"))
        forms = mesh_forms(doc, m)
        if len(forms)>item["keys"]:
            reasons.append(f"Contains  {len(forms)-item['keys']}  extended keyforms")
            item["keys"]=len(forms)
        _fail(len(orig) == len(uv) and np.array_equal(orig, _read(f(edit, "point"))),
              "Mesh and edit vertices differ")
        if not reasons and not np.array_equal(orig, _read(f(forms[0], "positions"))):
            reasons.append("Deformed keyform")
        _fail(len(set(map(tuple, orig))) == len(orig), "Coincident original points")
        # Recover the real texture-to-canvas map, including any rotation/shear.
        # Snap translations only when every original vertex supports them to
        # float32 accuracy, to avoid accumulating tiny drifts on repeat runs.
        tol = max(.0007, float(np.max(np.abs(orig))) * 3e-7, max(w,h)*3e-7)
        offset = np.round((orig - xy).mean(0))
        if np.max(np.abs(xy + offset - orig)) <= tol:
            affine = np.vstack([np.eye(2), offset])
            entry["xy"] = orig - offset
        else:
            pts = np.column_stack((xy, np.ones(len(xy))))
            affine, _, rank, _ = np.linalg.lstsq(pts, orig, rcond=None)
            _fail(rank == 3 and abs(np.linalg.det(affine[:2])) > 1e-8 and
                  np.max(np.abs(pts @ affine - orig)) <= tol, "Nonlinear deformation")
        entry.update(affine=affine, edit=edit, forms=forms)
        if reasons:
            item.update(canUnlock=True, reason=" · ".join(reasons))

    def unlock(self, ids, confirmed=()):
        """Only change the permissions of this in-memory request, never Cubism locks."""
        if not isinstance(ids, list) or any(not isinstance(k, str) or k not in self._records for k in ids):
            raise ValueError("Unlocked layer  ID  invalid")
        chosen = set(ids)
        for row in self.items:
            if row["id"] in chosen and row["canUnlock"] and (not row["glued"] or row["id"] in confirmed):
                row["safe"] = True
                self._records[row["id"]]["reason"] = ""

    def _replacement(self, key, xy, faces):
        entry = self._records[key]
        _fail(not entry["reason"], key + " " + entry["reason"])
        a = entry["affine"]
        p, t = np.asarray(xy, float), np.asarray(faces)
        _fail(p.ndim == 2 and p.shape[1] == 2 and np.isfinite(p).all() and
              t.ndim == 2 and t.shape[1] == 3 and t.dtype.kind in "iu",
              key + " Invalid positions or faces")
        coord = (p @ a[:2] + a[2]).astype(np.float32).astype(float)
        rounded = (coord - a[2]) @ np.linalg.inv(a[:2])
        uv = rounded @ entry["matrix"] + entry["shift"]
        if entry.get("cutout"):
            from paintmesh import raster
            offset, size = self._files[entry["filename"]]
            data = self._doc.data[offset:offset+size]
            if not data.startswith((b"\x89PNG", b"\xff\xd8")):
                data=data.translate(self._doc.table)
            with Image.open(io.BytesIO(data)) as raw:
                alpha=np.asarray(raw.convert("RGBA").getchannel("A"))
            before,_ = raster(entry["xy"],entry["faces"],alpha)
            after,_ = raster(rounded,t,alpha)
            _fail(not np.any((alpha>0) & ((before>0)!=(after>0))),
                  "Shared texture crop must be preserved")
        return dict(id=key, points=coord.tolist(), uvs=uv.tolist(), triangles=t.tolist(),
                    keepGlue="gluePins" in entry)

    def check_transfer(self, key, xy, faces):
        replace_mesh(self._doc, self._replacement(key, xy, faces), dry_run=True)

    def image_with_data(self, id):
        """Decode once, keeping the original file bytes for the local viewer."""
        entry = self._records[id]
        _fail("filename" in entry, entry["reason"])
        offset, n = self._files[entry["filename"]]
        data = self._doc.data[offset:offset+n]
        if not data.startswith((b"\x89PNG\r\n\x1a\n", b"\xff\xd8\xff")):
            data = data.translate(self._doc.table)
        with Image.open(io.BytesIO(data)) as pic:
            _fail(pic.size == entry["size"], "Embedded image size mismatch")
            im = pic.convert("RGBA")
        if entry["shared"] and "xy" in entry:
            # A shared resource can contain several different cut-outs (e.g.
            # a face and just its jaw). Never extend a cut-out onto its siblings.
            from paintmesh import raster
            alpha = np.asarray(im.getchannel("A"))
            cov, _ = raster(entry["xy"], entry["faces"], alpha)
            outside = (cov==0) & (alpha>0)
            # A prior Alpha pass may have ignored only faint pixels. They
            # do not turn this layer into a cropped piece on the next pass.
            cutoff=entry.get('clipThreshold',getattr(self,'clip_threshold',0))
            if np.any(outside & (alpha>cutoff)):
                entry["cutout"] = True
                im.putalpha(Image.fromarray(np.where(outside,0,alpha).astype("uint8")))
                data = b""  # overview must use this layer's masked bitmap
        return im, data

    def image(self, id):
        return self.image_with_data(id)[0]

    def original(self, id):
        entry = self._records[id]
        _fail("xy" in entry, entry["reason"])
        return entry["xy"].copy(), entry["faces"].copy()

    def save(self, dest, changes, *, verify_extra=None):
        """Apply changes to a private snapshot, reopen and verify before publishing."""
        dest = Path(dest).resolve()
        _fail(dest.suffix.lower() == ".cmo3" and dest != self.path and not dest.exists(),
              "Choose a new  .cmo3  path to avoid overwriting")
        _fail(changes, "No writable meshes")
        with self._lock:
            # Compare the on-disk input to the exact snapshot the user previewed.
            with self.path.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").digest()
            _fail(digest == hashlib.sha256(self._doc.data).digest(),
                  "Source changed. Reopen project.")
            self._save(dest, changes, verify_extra)
        return dest

    def _save(self, dest, changes, verify_extra=None):
        doc = self._doc
        expected = {}
        restore = []
        path_restore=[]
        try:
            for key, (xy, faces) in changes.items():
                entry = self._records[key]
                cmd = self._replacement(key, xy, faces)
                mesh, edit, forms = entry["mesh"], entry["edit"], entry["forms"]
                for node in [edit, *edit, doc.field(mesh, "indices"), doc.field(mesh, "positions"),
                             doc.field(mesh, "uvs"), *(doc.field(form, "positions") for form in forms)]:
                    restore.append((node, dict(node.attrib), node.text))
                try:
                    cmd["pathRestore"]=path_restore
                    replace_mesh(doc, cmd)
                except ValueError as exc:
                    raise ValueError(f"{key} Mesh check failed.{exc}") from exc
                expected[entry["guid"]] = (_digest(mesh), _digest(edit), tuple(map(_digest, forms)))
            def path_hash(model,guid):
                f=model.field
                base=f(f(model.by_guid[guid],'super'),'super')
                return tuple(_digest(c) for c in check_extensions(model,[model.resolve(e) for e in f(base,'_extensions')]))
            saved_paths={guid:path_hash(doc,guid) for guid in expected}
            def verify(saved):
                for guid, pair in expected.items():
                    mesh = saved.by_guid[guid]
                    base = saved.field(saved.field(mesh, "super"), "super")
                    edit = _editor(saved, base)
                    _fail(saved_paths[guid]==path_hash(saved,guid), "Deformation path changed on save")
                    forms = mesh_forms(saved, mesh)
                    _fail((_digest(mesh), _digest(edit), tuple(map(_digest, forms))) == pair, "Readback failed")
                _fail(doc.by_guid.keys() == saved.by_guid.keys(), "Object set changed on save")
                if verify_extra is not None:
                    verify_extra(saved)
            doc.publish(dest, verify)
        finally:
            # A failed save or a second pass always starts from the source.
            for node,children,attrs,text in reversed(path_restore):
                node[:]=children
                node.attrib=attrs
                node.text=text
            for node, attrs, text in reversed(restore):
                node.attrib = attrs
                node.text = text
