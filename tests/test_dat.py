import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src/engine"))
from dna_cli import command_extract
from sdat2img import BLOCK_SIZE, sdat2img


class DatTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="DNA 解包 ")
        self.addCleanup(directory.cleanup)
        self.project = Path(directory.name)
        self.input = self.project / "input"
        self.input.mkdir()
        self.data = self.input / "part.new.dat"
        self.segment = self.input / "part.new.dat.1"
        self.transfer = self.input / "part.transfer.list"
        self.image = self.input / "part.img"

    def test_split_across_block_and_range_boundaries(self):
        self.transfer.write_text("4\n2\n0\n0\nnew 0\nnew 2,2,3\nnew 2,0,1\nzero 2,3,4\n", encoding="utf-8-sig")
        data = b"A" * BLOCK_SIZE + b"B" * BLOCK_SIZE
        self.data.write_bytes(data[:23])
        self.segment.write_bytes(data[23:])
        sdat2img(self.transfer, self.data, self.image, segments=[self.segment])
        self.assertEqual(self.image.read_bytes(),
                         b"B" * BLOCK_SIZE + bytes(BLOCK_SIZE) + b"A" * BLOCK_SIZE + bytes(BLOCK_SIZE))
        self.assertEqual(self.data.read_bytes(), data[:23])
        self.assertEqual(self.segment.read_bytes(), data[23:])

    def test_bad_input_preserves_segments_and_previous_image(self):
        self.data.write_bytes(b"A")
        self.segment.write_bytes(b"B")
        self.image.write_bytes(b"previous output")
        for command in (None, "new 2,0,1", "new 3,1,2,4", "new 2,1,0", "move 2,0,1"):
            with self.subTest(command=command):
                if command:
                    self.transfer.write_text(f"4\n1\n0\n0\n{command}\n", encoding="utf-8")
                success, failure = command_extract([self.data.name], self.project, delete_src=True)
                self.assertFalse(success)
                self.assertEqual(len(failure), 1)
                self.assertEqual(self.data.read_bytes(), b"A")
                self.assertEqual(self.segment.read_bytes(), b"B")
                self.assertEqual(self.image.read_bytes(), b"previous output")
                self.assertFalse(list(self.input.glob(".dna-dat-*")))

    def test_delete_waits_for_partition_extraction(self):
        self.transfer.write_text("1\n1\nnew 2,0,1\n", encoding="utf-8")
        self.data.write_bytes(b"A")
        self.segment.write_bytes(b"B" * (BLOCK_SIZE - 1))
        success, failure = command_extract([self.data.name], self.project, delete_src=True)
        self.assertFalse(success)
        self.assertEqual(len(failure), 1)
        self.assertEqual(self.image.read_bytes(), self.data.read_bytes() + self.segment.read_bytes())
        self.assertTrue(self.transfer.exists())

    def test_keep_or_delete_split_input_after_successful_extraction(self):
        self.transfer.write_text("1\n1\nnew 2,0,1\n", encoding="utf-8")
        self.data.write_bytes(b"A" * 31)
        self.segment.write_bytes(b"B" * (BLOCK_SIZE - 31))
        patch_file = self.input / "part.patch.dat"
        patch_file.write_bytes(b"")
        data = self.data.read_bytes() + self.segment.read_bytes()

        def unpack(image, project, delete_src=False):
            self.assertEqual(Path(image).read_bytes(), data)
            self.assertEqual(project, self.project)
            if delete_src:
                Path(image).unlink()

        with patch("dna_cli.extract_img_file", side_effect=unpack):
            self.assertEqual(command_extract([self.data.name], self.project), ([self.data.name], []))
            self.assertEqual(self.data.read_bytes(), data[:31])
            self.assertEqual(self.segment.read_bytes(), data[31:])
            self.assertEqual(command_extract([self.data.name], self.project, delete_src=True), ([self.data.name], []))
        self.assertEqual(list(self.input.iterdir()), [])

    def test_missing_middle_segment_leaves_sources_intact(self):
        self.transfer.write_text("1\n1\nnew 2,0,1\n", encoding="utf-8")
        second_segment = self.input / "part.new.dat.2"
        second_segment.write_bytes(b"B" * BLOCK_SIZE)
        self.data.write_bytes(b"C" * BLOCK_SIZE)
        self.image.write_bytes(b"last output")
        success, failure = command_extract([self.data.name], self.project, delete_src=True)
        self.assertFalse(success)
        self.assertEqual(len(failure), 1)
        self.assertEqual(self.image.read_bytes(), b"last output")
        self.assertTrue(self.data.is_file() and second_segment.is_file())
