"""Cubism CAFF directory and its single-member main.xml ZIP stream.

Some writers close only the local ZIP entry. Others finish the archive, and
may count the central directory separately from the CAFF payload length.
Keep the original framing and patch only lengths, checksums and offsets.
"""
from pathlib import Path
import struct
import zlib


_LOCAL = struct.Struct("<4s5H3I2H")
_CENTRAL = struct.Struct("<4s6H3I5H2I")
_END = struct.Struct("<4s4H2IH")
_SIZES = struct.Struct("<III")
_MAX_DIRECTORY = _CENTRAL.size + 8 + 3 * 65535 + _END.size
_MAX_XML = 512 * 1024 * 1024


def _check(ok, message):
    if not ok:
        raise ValueError(message)


def _check_extra(extra):
    pos = 0
    while pos < len(extra):
        _check(pos + 4 <= len(extra), "main.xml ZIP extra field incomplete")
        field, length = struct.unpack_from("<HH", extra, pos)
        pos += 4 + length
        _check(pos <= len(extra), "main.xml ZIP extra field out of bounds")
        _check(field != 1, "Unsupported ZIP64 format main.xml")


def _inflate(payload):
    decoder = zlib.decompressobj(-15)
    try:
        xml = decoder.decompress(payload, _MAX_XML + 1)
    except zlib.error as exc:
        raise ValueError("main.xml corrupt compressed data") from exc
    _check(len(xml) <= _MAX_XML, "main.xml decompressed size exceeds 512 MiB")
    _check(decoder.eof, "main.xml truncated compressed data")
    return xml, len(payload) - len(decoder.unused_data)


class Caff:
    def __init__(self, path):
        self.path = Path(path)
        self.data = b = self.path.read_bytes()
        _check(b[:4] == b"CAFF" and len(b) >= 58, "Missing CMO3 header")
        self.key = key = int.from_bytes(b[14:18], "big")
        self.table = bytes(i ^ (key & 255) for i in range(256))
        count = int.from_bytes(b[54:58], "big") ^ key
        _check(0 < count <= (len(b) - 58) // 24, "CMO3 invalid entry count")
        cursor = 58
        files = {}
        offsets = {}
        for _ in range(count):
            _check(cursor < len(b), "CMO3 incomplete directory")
            name_end = cursor + 1 + (b[cursor] ^ (key & 255))
            _check(name_end < len(b), "CMO3 truncated filename")
            name = b[cursor+1:name_end].translate(self.table).decode("utf8")
            # The alias (usually main_xml or empty) also has a length byte.
            meta = name_end + 1 + (b[name_end] ^ (key & 255))
            cursor = meta + 22
            _check(cursor <= len(b) and name not in files, "CMO3 incomplete directory or duplicate entry")
            offsets[name] = meta + 4
            files[name] = tuple(n ^ key for n in struct.unpack_from(">II", b, meta + 4))

        self.index_end = cursor
        for pos, length in sorted(files.values()):
            _check(cursor <= pos <= pos + length <= len(b), "CMO3 overlapping or invalid resources")
            cursor = pos + length
        _check("main.xml" in files, "CMO3 Missing main.xml")
        self.start, self.length = files.pop("main.xml")
        self.size_at = offsets.pop("main.xml") + 4
        self.files = files
        self.following = [(offsets[name], pos) for name, (pos, _) in files.items()
                          if pos >= self.start + self.length]
        self.limit = min((pos for _, pos in self.following), default=len(b))

    def read_main(self):
        stop = self.start + self.length
        record = self.data[self.start:stop].translate(self.table)
        _check(len(record) >= _LOCAL.size, "main.xml incomplete header")
        sig, _, flags, method, _, _, crc, packed, size, n, extra = _LOCAL.unpack_from(record)
        header_end = _LOCAL.size + n + extra
        _check(sig == b"PK\x03\x04" and header_end <= len(record)
               and record[_LOCAL.size:_LOCAL.size+n] == b"contents", "Unknown main.xml header")
        _check(not flags & 1 and method in (0, 8), "Unsupported main.xml compression method")
        _check_extra(record[_LOCAL.size+n:header_end])
        self.header = record[:header_end]
        self.method = method
        self.local_sizes = (crc, packed, size)
        payload = memoryview(record)[header_end:]
        if method == 8:
            xml, consumed = _inflate(payload)
        else:
            _check(0 < packed <= len(payload) and packed <= _MAX_XML, "main.xml invalid length")
            xml, consumed = bytes(payload[:packed]), packed
        sizes = (zlib.crc32(xml), consumed, len(xml))
        self.packed_size = consumed
        end = header_end + consumed
        self.descriptor = b""
        if flags & 8:
            _check(all(a == 0 or a == b for a, b in zip(self.local_sizes, sizes)),
                   "main.xml header mismatch")
            values = _SIZES.pack(*sizes)
            for descriptor in (b"PK\x07\x08" + values, values):
                if record.startswith(descriptor, end):
                    self.descriptor = descriptor
                    end += len(descriptor)
                    break
            _check(self.descriptor, "main.xml invalid descriptor")
        else:
            _check(self.local_sizes == sizes, "main.xml length or CRC check failed")

        # Never search compressed bytes for PK signatures. The end of the
        # deflate stream and the validated descriptor determine this boundary.
        self.directory = b""
        self.dir_table = self.table
        self.suffix = stop
        if end < len(record):
            tail = record[end:]
            self._directory(tail, end, flags, sizes)
            _check(len(self.directory) == len(tail), "main.xml directory length mismatch")
        else:
            trailer = self.data[stop:min(self.limit, stop + _MAX_DIRECTORY)]
            if trailer.startswith(b"PK\x01\x02"):
                tail = trailer
                self.dir_table = None
            else:
                tail = trailer.translate(self.table)
            if tail.startswith(b"PK\x01\x02"):
                self._directory(tail, end, flags, sizes)
                self.suffix += len(self.directory)
            else:
                # A damaged central signature must not turn a full ZIP into a
                # legacy record with a stale directory silently copied on save.
                _check(self.descriptor and all(not t.startswith(b"PK") and b"PK\x05\x06" not in t
                                                for t in (trailer, tail)), "main.xml ZIP incomplete directory")
        return xml

    def _directory(self, tail, end, flags, sizes):
        invalid = "main.xml ZIP invalid central directory"
        _check(len(tail) >= _CENTRAL.size, invalid)
        sig, _, _, bits, method, _, _, crc, packed, raw, n, x, c, disk, _, _, offset = _CENTRAL.unpack_from(tail)
        at = _CENTRAL.size + n + x + c
        _check(sig == b"PK\x01\x02" and bits == flags and method == self.method
               and (crc, packed, raw) == sizes and disk == 0 and offset in (0, self.start)
               and tail[_CENTRAL.size:_CENTRAL.size+n] == b"contents" and at + _END.size <= len(tail), invalid)
        _check_extra(tail[_CENTRAL.size+n:_CENTRAL.size+n+x])
        sig, disk, first, here, total, length, location, comment = _END.unpack_from(tail, at)
        finish = at + _END.size + comment
        _check(sig == b"PK\x05\x06" and disk == first == 0 and here == total == 1
               and length == at and location == offset + end and finish <= len(tail), invalid)
        self.directory = tail[:finish]
        self.dir_offset = location
        self.eocd_at = at

    def write_main(self, stream, xml):
        _check(len(xml) <= _MAX_XML, "Saved main.xml exceeds 512 MiB")
        if self.method == 8:
            encoder = zlib.compressobj(5, zlib.DEFLATED, -15)
            packed = encoder.compress(xml) + encoder.flush()
        else:
            packed = xml
        sizes = (zlib.crc32(xml), len(packed), len(xml))
        delta = len(packed) - self.packed_size
        header = bytearray(self.header)
        if self.descriptor:
            local = tuple(new if old else 0 for old, new in zip(self.local_sizes, sizes))
        else:
            local = sizes
        _SIZES.pack_into(header, 14, *local)
        index = bytearray(self.data[:self.index_end])
        for at, old in [(self.size_at, self.length), *self.following]:
            _check(0 <= old + delta <= 0xffffffff, "Saved project exceeds CMO3 index range")
            struct.pack_into(">I", index, at, (old + delta) ^ self.key)
        stream.write(index)
        stream.write(memoryview(self.data)[self.index_end:self.start])
        stream.write(header.translate(self.table))
        stream.write(packed.translate(self.table))
        if self.descriptor:
            stream.write((self.descriptor[:-12] + _SIZES.pack(*sizes)).translate(self.table))
        if self.directory:
            directory = bytearray(self.directory)
            _SIZES.pack_into(directory, 16, *sizes)
            struct.pack_into("<I", directory, self.eocd_at + 16, self.dir_offset + delta)
            stream.write(directory.translate(self.dir_table))
        stream.write(memoryview(self.data)[self.suffix:])
