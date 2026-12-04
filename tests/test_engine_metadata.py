"""Preserve Android metadata on the first line of a UTF-8 BOM text file."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src/engine"))
from dna_cli import read_info_lines
from fspatch import filepatch, fspatch, scanfile, scanfs


class MetadataEncodingTests(unittest.TestCase):
    def test_first_permission_and_selinux_records_survive_rebuild(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            partition = root / "system"
            partition.mkdir()
            (partition / "record").write_bytes(b"1")
            permissions = root / "system_fs_config"
            contexts = root / "system_file_contexts"
            permissions.write_text("system/record\t123  456 0710 capabilities=0x1\n", encoding="utf-8-sig")
            contexts.write_text("/system/record u:object_r:custom_test_file:s0\n", encoding="utf-8-sig")

            fspatch(str(partition), str(permissions))
            filepatch(str(partition), str(contexts))
            self.assertEqual(scanfs(permissions)["system/record"], ["123", "456", "0710", "capabilities=0x1"])
            self.assertEqual(scanfile(contexts)["/system/record"], "u:object_r:custom_test_file:s0")

    def test_image_info_with_or_without_bom(self):
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "boot_info"
            for encoding in ("utf-8", "utf-8-sig"):
                with self.subTest(encoding=encoding):
                    path.write_text("kernel\ngzip\n", encoding=encoding)
                    self.assertEqual(read_info_lines(path), ["kernel", "gzip"])
