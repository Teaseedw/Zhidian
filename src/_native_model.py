"""Native Cubism modeling document and verified, non-overwriting save."""

import os
from pathlib import Path
import re
import tempfile
import xml.etree.ElementTree as ET

if __package__:
    from ._caff import Caff
else:
    from _caff import Caff


class Model(Caff):
    def __init__(self, path):
        super().__init__(path)
        raw = self.read_main()
        start = re.search(rb"<root\b", raw)
        if start is None:
            raise ValueError("Missing XML root")
        self.prefix = raw[:start.start()]
        self.root = ET.fromstring(raw)
        self.reindex()

    def reindex(self):
        self.refs = {e.get("xs.id"): e for e in self.root.iter() if "xs.id" in e.attrib}
        self.objects = {}
        self.by_guid = {}
        self.ambiguous = set()
        main = self.root.find("./main/CModelSource")
        members = []
        for collection in ("drawableSourceSet", "deformerSourceSet"):
            sources = self.field(self.field(main, collection), "_sources")
            if sources is None:
                raise ValueError("Missing active modeling document")
            members.extend(sources)
        for member in members:
            obj = self.resolve(member)
            if obj.tag not in ("CArtMeshSource", "CWarpDeformerSource", "CRotationDeformerSource"):
                continue
            parent = self.field(obj, "super")
            object_id = self.field(parent, "id")
            if object_id is not None and object_id.get("idstr"):
                name = object_id.get("idstr")
                if name in self.objects:
                    self.ambiguous.add(name)
                self.objects[name] = obj
                guid = self.field(parent, "guid").get("uuid")
                if guid in self.by_guid:
                    raise ValueError(f"Duplicate object GUID: {guid}")
                self.by_guid[guid] = obj

    def resolve(self, node):
        if node is not None and "xs.ref" in node.attrib:
            return self.refs[node.get("xs.ref")]
        return node

    def field(self, node, name):
        if node is None:
            return None
        return self.resolve(next((c for c in node if c.get("xs.n") == name), None))

    def object(self, object_id):
        if isinstance(object_id, str) and object_id.startswith("guid:"):
            return self.by_guid[object_id[5:]]
        if object_id in self.ambiguous:
            raise ValueError(f"Multiple objects use {object_id}. Use guid:<uuid> from inspect.")
        if object_id not in self.objects:
            raise ValueError(f"Unknown ArtMesh or deformer ID: {object_id}")
        return self.objects[object_id]

    def require_imports(self, classes):
        for name in classes:
            directive = f"<?import {name}?>".encode("ascii")
            if directive not in self.prefix:
                self.prefix += directive + b"\r\n"

    def write(self, stream):
        raw = self.prefix + ET.tostring(self.root, encoding="utf-8") + b"\r\n"
        self.write_main(stream, raw)

    def publish(self, destination, verify):
        destination = Path(destination)
        if destination.suffix.lower() != ".cmo3" or destination.exists():
            raise ValueError("Output must be a new .cmo3 file")
        with tempfile.NamedTemporaryFile(dir=destination.parent, suffix=".cmo3", delete=False) as stream:
            temp = Path(stream.name)
        try:
            with temp.open("wb") as stream:
                self.write(stream)
                stream.flush()
                os.fsync(stream.fileno())
            saved = Model(temp)
            verify(saved)
            del saved
            if os.name == "nt":
                os.rename(temp, destination)  # Fails if another writer won the race.
            else:
                os.link(temp, destination)
        finally:
            temp.unlink(missing_ok=True)
