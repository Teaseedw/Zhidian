"""The beta worker handles existing projects and preserves their clipping."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch
import xml.etree.ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
import document
import mesh


class BetaTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(dir=Path.cwd())
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.source = self.folder / "layer.psd"
        self.source.write_bytes(b"8BPS")

    def test_unsupported_project_paths(self):
        with patch.object(document, "Project") as reader:
            for action in ("scan", "save", "prepare", "preview", "edit", "validate"):
                with self.subTest(action=action), self.assertRaisesRegex(ValueError, "cmo3"):
                    mesh.run(dict(action=action, source=str(self.source),
                                  dest=str(self.folder / "output.cmo3")), self.folder)
            reader.assert_not_called()
        self.assertEqual(list(self.folder.iterdir()), [self.source])

    def test_wrong_content_with_project_extension(self):
        fake = self.source.with_suffix(".CMO3")
        fake.write_bytes(self.source.read_bytes())
        with self.assertRaisesRegex(ValueError, "CMO3"):
            mesh.run(dict(action="scan", source=str(fake)), self.folder)

    def test_mixed_learning_inputs(self):
        with self.assertRaisesRegex(ValueError, "cmo3"):
            mesh.run(dict(action="learn", sources=["valid.cmo3", str(self.source)]), self.folder)

    def test_retired_actions(self):
        for action in ("masks", "runtime"):
            with self.subTest(action=action), self.assertRaisesRegex(ValueError, "Unsupported"):
                mesh.run(dict(action=action), self.folder)
        with self.assertRaisesRegex(ValueError, "clips"):
            mesh.run(dict(action="save", clipEdits={"layer":[]}), self.folder)

    def test_clipping_is_read_only_and_verified(self):
        doc = Mock()
        doc.by_guid = {
            "a": ET.fromstring("<CArtMeshSource><super><clipGuidList><id uuid='b'/></clipGuidList>"
                               "<invertClippingMask>true</invertClippingMask></super></CArtMeshSource>"),
            "b": ET.fromstring("<CArtMeshSource><super/></CArtMeshSource>"),
        }
        doc.field = lambda e, k: e.find(k)
        doc.resolve = lambda node: node
        project = Mock(_doc=doc, items=[dict(guid="a", id="A", path="top"),
                                       dict(guid="b", id="B", path="base")])
        self.assertEqual(document.load_masks(project), 1)
        self.assertEqual(document.describe_masks(project), [
            dict(id="A", target="top", sources=["base"], inverted=True)])
        document.export_project(project, self.folder / "mesh.cmo3", {"A":object()})
        verify = project.save.call_args.kwargs["verify_extra"]
        verify(doc)
        doc.by_guid["a"].find("super/clipGuidList").clear()
        with self.assertRaisesRegex(ValueError, "Mask"):
            verify(doc)


if __name__ == "__main__":
    unittest.main()
