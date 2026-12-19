"""Offline CAFF round trips with synthetic XML, a resource and a single ZIP entry."""
import base64
import io
from pathlib import Path
import struct
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zipfile
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from _native_model import Model
from projectio import _image_table


XML = (b'<?xml version="1.0" encoding="UTF-8"?>\r\n<root><main><CModelSource>'
       b'<set xs.n="drawableSourceSet"><list xs.n="_sources"/></set>'
       b'<set xs.n="deformerSourceSet"><list xs.n="_sources"/></set>'
       b'</CModelSource></main></root>')
# One orange RGBA pixel.
IMAGE = base64.b64decode(b"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAA"
                         b"DUlEQVR4nGP4X8X8HwAGdAJ80p31CAAAAABJRU5ErkJggg==")
KEY = 0x13572463
XOR = bytes(i ^ (KEY & 255) for i in range(256))
EXTRA = struct.pack("<HH", 0xC001, 3) + b"abc"


class _Streaming(io.BytesIO):
    def seek(self, *args):
        raise io.UnsupportedOperation("streaming ZIP")


def make_zip(descriptor=True, decorated=True):
    stream = _Streaming() if descriptor else io.BytesIO()
    with zipfile.ZipFile(stream, "w") as archive:
        info = zipfile.ZipInfo("contents")
        if decorated:
            info.extra, info.comment, archive.comment = EXTRA, b"entry", b"archive"
        archive.writestr(info, XML, compress_type=zipfile.ZIP_DEFLATED)
        local_end = archive.start_dir
    return stream.getvalue(), local_end


def caff(record, size, image_last=False):
    def entry(name, tag, pos, length, flags):
        fields = bytes([len(name)]) + name + bytes([len(tag)]) + tag
        return fields.translate(XOR) + struct.pack(">IIIH8x", 0, pos ^ KEY, length ^ KEY, flags)

    header = struct.pack(">4s3x4s3xI8xH26xI", b"CAFF", b"----", KEY, 0x7F7F, 2 ^ KEY)
    items = [(b"image.png", b"", IMAGE, len(IMAGE), 0x10),
             (b"main.xml", b"main_xml", record, size, 0x21)]
    if image_last:
        items.reverse()
    pos = len(header) + sum(24 + len(name) + len(tag) for name, tag, *_ in items)
    for name, tag, data, length, flags in items:
        header += entry(name, tag, pos, length, flags)
        pos += len(data)
    return header + b"".join(item[2] for item in items).translate(XOR) + b"bc"


class ContainerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(dir=Path.cwd())
        self.addCleanup(tmp.cleanup)
        self.source = Path(tmp.name) / "原稿.cmo3"

    def round_trip(self, layout, descriptor, image_last=False):
        record, local_end = make_zip(descriptor, layout != "legacy")
        if layout == "legacy":
            record = record[:local_end]
        source = caff(record, len(record) if layout == "inside" else local_end, image_last)
        self.source.write_bytes(source)
        model = Model(self.source)
        value = " ".join(map(str, range(500)))
        ET.SubElement(model.root, "note").text = value
        output = self.source.with_name(f"{layout}-{descriptor}.cmo3")
        model.publish(output, lambda saved: self.assertEqual(saved.root.findtext("note"), value))
        self.assertEqual(self.source.read_bytes(), source)
        saved = Model(output)
        self.assertNotEqual(model.length, saved.length)
        original_pos, _ = _image_table(model)["image.png"]
        shift = len(saved.data) - len(source) if image_last else 0
        pos = original_pos + shift
        self.assertEqual(_image_table(saved), {"image.png": (pos, len(IMAGE))})
        self.assertEqual(saved.data[pos:pos+len(IMAGE)], IMAGE.translate(XOR))
        self.assertEqual(saved.data[-2:], b"bc")
        data = saved.data[saved.start:pos if image_last else -2].translate(XOR)
        if layout == "legacy":
            self.assertEqual(saved.length, len(data))
            packed = data[38:-16]
            raw = zlib.decompress(packed, -15)
            self.assertEqual(data[-16:], struct.pack("<4sIII", b"PK\x07\x08", zlib.crc32(raw), len(packed), len(raw)))
        else:
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                info = archive.getinfo("contents")
                self.assertEqual((info.extra, info.comment, archive.comment), (EXTRA, b"entry", b"archive"))
                self.assertEqual(bool(info.flag_bits & 8), descriptor)
                self.assertEqual(saved.length, len(data) if layout == "inside" else archive.start_dir)
                raw = archive.read(info)
                fields = struct.pack("<III", info.CRC, info.compress_size, info.file_size)
                if descriptor:
                    self.assertEqual(data[archive.start_dir-16:archive.start_dir], b"PK\x07\x08" + fields)
                else:
                    self.assertEqual(data[14:26], fields)
        self.assertEqual(ET.fromstring(raw).findtext("note"), value)

    def test_legacy_descriptor(self):
        self.round_trip("legacy", True)

    def test_seekable_zip_ends_at_eof(self):
        # Reproduce the supplied 5.2.03 layout without shipping the artwork.
        record, _ = make_zip(descriptor=False, decorated=False)
        self.source.write_bytes(caff(record, len(record))[:-2])
        model = Model(self.source)
        ET.SubElement(model.root, "note").text = "edited"
        output = self.source.with_name("full.cmo3")
        model.publish(output, lambda saved: self.assertEqual(saved.root.findtext("note"), "edited"))
        saved = Model(output)
        self.assertEqual(saved.start + saved.length, len(saved.data))
        data = saved.data[saved.start:].translate(XOR)
        self.assertEqual(data[6:8], b"\x00\x00")
        self.assertEqual(data[-22:-18], b"PK\x05\x06")
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            self.assertEqual(ET.fromstring(archive.read("contents")).findtext("note"), "edited")

    def test_complete_zip(self):
        for layout in ("inside", "outside"):
            for descriptor in (True, False):
                with self.subTest(layout=layout, descriptor=descriptor):
                    self.round_trip(layout, descriptor)

    def test_resource_after_model_moves_with_zip(self):
        self.round_trip("inside", True, image_last=True)
        self.round_trip("outside", True, image_last=True)

    def test_corruption(self):
        record, end = make_zip()
        for label, offset in (("descriptor CRC", end-12), ("central CRC", end+16),
                              ("local extra", 38+3), ("central extra", end+54+3),
                              ("central offset", record.index(b"PK\x05\x06")+16)):
            with self.subTest(corruption=label):
                damaged = bytearray(record)
                damaged[offset] ^= 1
                self.source.write_bytes(caff(damaged, len(damaged)))
                with self.assertRaises(ValueError):
                    Model(self.source)

    def test_damaged_external_directory_is_not_legacy(self):
        record, end = make_zip()
        self.source.write_bytes(caff(record[:end] + b"X" + record[end+1:], end))
        with self.assertRaises(ValueError):
            Model(self.source)

    def test_plain_directory_with_xor_record(self):
        record, end = make_zip()
        self.source.write_bytes(caff(record[:end] + record[end:].translate(XOR), end))
        model = Model(self.source)
        ET.SubElement(model.root, "note").text = "保存"
        output = self.source.with_name("plain.cmo3")
        model.publish(output, lambda saved: self.assertEqual(saved.root.findtext("note"), "保存"))
        saved = Model(output)
        pos = saved.start + saved.length
        data = saved.data[saved.start:pos].translate(XOR) + saved.data[pos:-2]
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            self.assertEqual(ET.fromstring(archive.read("contents")).findtext("note"), "保存")

    def test_refuse_overwrite(self):
        record, end = make_zip(decorated=False)
        data = caff(record[:end], end)
        self.source.write_bytes(data)
        model = Model(self.source)
        with self.assertRaises(ValueError):
            model.publish(self.source, lambda _: None)
        self.assertEqual(self.source.read_bytes(), data)

    def test_verification_failure_is_not_published(self):
        def reject(saved):
            raise ValueError("verification failed")

        record, _ = make_zip()
        self.source.write_bytes(caff(record, len(record)))
        with self.assertRaisesRegex(ValueError, "verification failed"):
            Model(self.source).publish(self.source.with_name("copy.cmo3"), reject)
        self.assertEqual(list(self.source.parent.iterdir()), [self.source])


if __name__ == "__main__":
    unittest.main()
