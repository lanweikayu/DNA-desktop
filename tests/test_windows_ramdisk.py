"""Round-trip Unix metadata and links through an unprivileged Windows worktree."""
from pathlib import Path
import os
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src/engine"))
import ramdisk_newc
from rom_links import read_link


@unittest.skipUnless(os.name == "nt", "Windows ramdisk representation")
class WindowsRamdisk(unittest.TestCase):
    def test_newc_edit_and_repack(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work) / "解包 测试"
            root.mkdir()
            source, output = Path(work) / "r.cpio", Path(work) / "out.cpio"
            with source.open("wb") as stream:
                for inode, name, mode, count, data in (
                    (1, "init", 0o100750, 1, b"initial"),
                    (2, "sbin", 0o040750, 2, b""),
                    (3, "sbin/link", 0o120777, 1, b"/system/bin/sh"),
                    (4, "sbin/first", 0o100550, 2, b""),
                    (4, "sbin/second", 0o100550, 2, b"linked"),
                    (5, "devnode", 0o020660, 1, b""),
                    (0, "TRAILER!!!", 0, 1, b""),
                ):
                    fields = [inode, mode, 1001, 1002, count, 123, 0, 0, 0, 8, 15, 0, 0]
                    ramdisk_newc.write_entry(stream, name, fields, data)
            metadata = ramdisk_newc.extract(source, root)
            self.assertEqual(read_link(root / "sbin/link"), "/system/bin/sh")
            self.assertTrue(os.path.samefile(root / "sbin/first", root / "sbin/second"))
            (root / "init").write_bytes(b"changed")
            ramdisk_newc.pack(root, metadata, output)
            with output.open("rb") as stream:
                records = {name: (fields, data) for name, fields, data in ramdisk_newc.entries(stream)}
            self.assertEqual(records["init"][0][1:4], [0o100750, 1001, 1002])
            self.assertEqual(records["init"][1], b"changed")
            self.assertEqual(records["sbin/link"][1], b"/system/bin/sh")
            self.assertEqual(records["sbin/first"][0][0], records["sbin/second"][0][0])
            self.assertEqual(records["devnode"][0][1], 0o020660)
            self.assertEqual(records["devnode"][0][9:11], [8, 15])


if __name__ == "__main__":
    unittest.main()
