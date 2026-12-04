#!/usr/bin/env python3
"""
sdat2img and img2sdat converters.
Reverse-engineered from DNA-Android (dna.sdat2img & blockimgdiff.img2sdat) via IDA Pro.
"""
import os
import sys
from typing import List, Tuple

import blockimgdiff
import sparse_img


def _parse_rangeset(src: str) -> List[Tuple[int, int]]:
    src_set = src.split(",")
    num_set = [int(item) for item in src_set]
    if len(num_set) != num_set[0] + 1:
        raise ValueError(f"Error on parsing following data to rangeset:\n{src}")
    return [(num_set[i], num_set[i + 1]) for i in range(1, len(num_set), 2)]


def sdat2img(transfer_list_file: str, new_data_file: str, output_image_file: str) -> str:
    """Convert Android *.new.dat + *.transfer.list into raw *.img."""
    BLOCK_SIZE = 4096
    commands = []
    max_file_size = 0

    with open(transfer_list_file, "r", encoding="utf-8") as tl:
        version = int(tl.readline().strip())
        _new_blocks = int(tl.readline().strip())
        if version >= 2:
            tl.readline()  # stash entries
            tl.readline()  # max stash blocks

        for line in tl:
            parts = line.strip().split(" ")
            if not parts or not parts[0]:
                continue
            cmd = parts[0]
            if cmd in ("erase", "new", "zero"):
                if len(parts) >= 2:
                    rset = _parse_rangeset(parts[1])
                    commands.append((cmd, rset))
                    for _, end in rset:
                        if end * BLOCK_SIZE > max_file_size:
                            max_file_size = end * BLOCK_SIZE
            elif not cmd[0].isdigit():
                print(f'Command "{cmd}" is not valid.', file=sys.stderr, flush=True)

    with open(output_image_file, "wb") as output_img, open(new_data_file, "rb") as new_dat:
        for cmd, ranges in commands:
            if cmd == "new":
                for begin, end in ranges:
                    block_count = end - begin
                    output_img.seek(begin * BLOCK_SIZE)
                    while block_count > 0:
                        chunk_blocks = min(block_count, 256)
                        data = new_dat.read(chunk_blocks * BLOCK_SIZE)
                        if not data:
                            break
                        output_img.write(data)
                        block_count -= chunk_blocks
            elif cmd in ("erase", "zero"):
                # Ensure file extends to max size if trailing zero/erase
                continue
        if max_file_size > 0:
            output_img.seek(0, os.SEEK_END)
            if output_img.tell() < max_file_size:
                output_img.truncate(max_file_size)

    return output_image_file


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
