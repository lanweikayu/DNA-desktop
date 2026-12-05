"""Preserve Android metadata on the first line of a UTF-8 BOM text file."""
import os
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src/engine"))
from dna_cli import read_info_lines
from fspatch import filepatch, fspatch, scanfile, scanfs


class MetadataEncodingTests(unittest.TestCase):
    def test_permission_fields_in_filename_and_spaces_in_link_target(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            tree = root / "system"
            tree.mkdir()
            names = ["中文", "中文 1 2 0755", "中文 1 2 0755 3"]
            for name in names:
                (tree / name).touch()
            from rom_links import create_link
            create_link("/system/中文 1 2 0755", tree / "中文 链接")
            cfg = root / "fs_config"
            cfg.write_text(
                "system/中文 0 0 0600\n"
                "system/中文 1 2 0755 123 456 0640\n"
                "system/中文 1 2 0755 3 234 567 0644\n"
                "system/中文 链接 1000 1001 0777 /system/中文 1 2 0755\n",
                encoding="utf-8",
            )
            records = {}
            fspatch(str(tree), str(cfg), records=records)
            self.assertEqual(records["system/中文"], ["0", "0", "0600"])
            self.assertEqual(records["system/中文 1 2 0755"], ["123", "456", "0640"])
            self.assertEqual(records["system/中文 1 2 0755 3"], ["234", "567", "0644"])
            self.assertEqual(records["system/中文 链接"], ["1000", "1001", "0777", "/system/中文 1 2 0755"])

    @unittest.skipUnless(os.name == "nt", "Windows libselinux byte patterns")
    def test_escaped_mount_preserves_labels_and_f2fs_wildcard(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            partition = root / "p区"
            partition.mkdir()
            (partition / "文件.txt").touch()
            contexts = root / "contexts"
            old_mount = r"/p\xe5\x8c\xba"
            old_file = old_mount + r"/\xe6\x96\x87\xe4\xbb\xb6\.txt"
            contexts.write_text(
                f"{old_mount} u:object_r:root_file:s0\n"
                f"{old_file} u:object_r:old_file:s0\n"
                "/p区(/.*)? u:object_r:fallback_file:s0\n",
                encoding="utf-8",
            )
            for _ in range(2):
                filepatch(str(partition), str(contexts), for_f2fs=True)
                rules = scanfile(contexts)
                self.assertEqual(rules["/()" + old_mount[1:]], "u:object_r:root_file:s0")
                self.assertEqual(rules["/()" + old_file[1:]], "u:object_r:old_file:s0")
                self.assertEqual(rules["/()" + old_mount[1:] + "(/.*)?"], "u:object_r:fallback_file:s0")
                self.assertTrue(contexts.read_bytes().isascii())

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
