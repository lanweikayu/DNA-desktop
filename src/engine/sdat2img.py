#!/usr/bin/env python3
"""
sdat2img and img2sdat converters.
Reverse-engineered from DNA-Android (dna.sdat2img & blockimgdiff.img2sdat) via IDA Pro.
"""
import os
import tempfile
from typing import List, Tuple

import blockimgdiff
import sparse_img

BLOCK_SIZE = 4096


def _parse_rangeset(src: str) -> List[Tuple[int, int]]:
    src_set = src.split(",")
    num_set = [int(item) for item in src_set]
    if not num_set or num_set[0] % 2 or len(num_set) != num_set[0] + 1:
        raise ValueError(f"Error on parsing following data to rangeset:\n{src}")
    ranges = [(num_set[i], num_set[i + 1]) for i in range(1, len(num_set), 2)]
    if any(begin < 0 or end <= begin for begin, end in ranges):
        raise ValueError("Invalid DAT block range")
    return ranges


def sdat2img(transfer_list_file: str, new_data_file: str, output_image_file: str, *, segments=()) -> str:
    """Convert Android *.new.dat + *.transfer.list into raw *.img."""
    new_ranges = []
    size_blocks = 0
    with open(transfer_list_file, "r", encoding="utf-8-sig") as tl:
        version = int(tl.readline().strip())
        _new_blocks = int(tl.readline().strip())
        if version >= 2:
            tl.readline()  # stash entries
            tl.readline()  # max stash blocks

        for line in tl:
            parts = line.split()
            if not parts:
                continue
            cmd = parts[0]
            if cmd not in ("erase", "new", "zero") or len(parts) != 2:
                raise ValueError(f"Unsupported DAT transfer: {line.strip()}")
            ranges = _parse_rangeset(parts[1])
            for _, end in ranges:
                size_blocks = max(size_blocks, end)
            if cmd == "new":
                new_ranges.extend(ranges)

    destination_dir = os.path.dirname(os.path.abspath(output_image_file))
    with tempfile.TemporaryDirectory(prefix=".dna-dat-", dir=destination_dir) as work:
        temporary = os.path.join(work, "image")
        with open(temporary, "wb") as output:
            _copy_dat_ranges([new_data_file, *segments], new_ranges, output)
            output.truncate(size_blocks * BLOCK_SIZE)
        os.replace(temporary, output_image_file)
    return output_image_file


def _copy_dat_ranges(sources, new_ranges, output):
    """Stream numbered segments directly into the image, including splits within a block."""
    ranges = iter(new_ranges)
    remaining = 0
    for source in sources:
        with open(source, "rb") as stream:
            while True:
                if remaining == 0:
                    extent = next(ranges, None)
                    if extent is None:
                        return
                    begin, end = extent
                    output.seek(begin * BLOCK_SIZE)
                    remaining = (end - begin) * BLOCK_SIZE
                chunk = stream.read(min(remaining, 1024 * 1024))
                if not chunk:
                    break
                output.write(chunk)
                remaining -= len(chunk)
    if remaining or next(ranges, None) is not None:
        raise ValueError("Truncated DAT data")


def img2sdat(input_sparse_img: str, out_dir: str, prefix: str, version: int = 4) -> Tuple[str, str, str]:
    """
    Convert an Android sparse image into:
      <out_dir>/<prefix>.new.dat
      <out_dir>/<prefix>.transfer.list
      <out_dir>/<prefix>.patch.dat
    """
    os.makedirs(out_dir, exist_ok=True)
    tgt = sparse_img.SparseImage(input_sparse_img)
    out_prefix = os.path.join(out_dir, prefix)
    try:
        b = blockimgdiff.BlockImageDiff(tgt, None, version)
        b.Compute(out_prefix)
    finally:
        # Windows cannot replace or remove a sparse intermediate while open.
        tgt.simg_f.close()
    return (
        f"{out_prefix}.new.dat",
        f"{out_prefix}.transfer.list",
        f"{out_prefix}.patch.dat",
    )
