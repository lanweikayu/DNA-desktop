#!/usr/bin/env python3
"""
Image & compression type detector for DNA-desktop-linux.
Reverse-engineered from DNA-Android (gettype module) via IDA Pro.
"""
import os
import struct
from typing import Optional

SPARSE_MAGIC = b"\x3a\xff\x26\xed"      # 0xED26FF3A at offset 0
EROFS_MAGIC = b"\xe2\xe1\xf5\xe0"       # 0xE0F5E1E2 at offset 1024
EXT_MAGIC = b"\x53\xef"                 # 0xEF53 at offset 1080
F2FS_MAGIC = b"\x10\x20\xf5\xf2"        # 0xF2F52010 at offset 1024
BOOT_MAGICS = (b"ANDROID!", b"VNDRBOOT")
AVB_MAGIC = b"AVB0"

LP_METADATA_GEOMETRY_MAGIC = 0x616C4467  # 1634485351
LP_METADATA_HEADER_MAGIC = 0x414C5030    # 1095520304


def check_sparse_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            f.seek(0)
            return f.read(4) == SPARSE_MAGIC
    except OSError:
        return False


def check_erofs_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            f.seek(1024)
            return f.read(4) == EROFS_MAGIC
    except OSError:
        return False


def check_ext_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            f.seek(1080)
            return f.read(2) == EXT_MAGIC
    except OSError:
        return False


def check_f2fs_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            f.seek(1024)
            return f.read(4) == F2FS_MAGIC
    except OSError:
        return False


def check_boot_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            buf = f.read(32)
            return buf[:8] in BOOT_MAGICS
    except OSError:
        return False


def check_avb_info(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            buf = f.read(32)
            return buf[:4] == AVB_MAGIC
    except OSError:
        return False


def check_super_info(path: str) -> bool:
    try:
        import lpunpack
        with open(path, "rb") as f:
            metadata = lpunpack.read_metadata(f, 0)
            if metadata is not None:
                return (
                    metadata.geometry.magic == LP_METADATA_GEOMETRY_MAGIC
                    and metadata.header.magic == LP_METADATA_HEADER_MAGIC
                )
    except Exception:
        return False
    return False


def _detect_raw_bytes(header_4k: bytes, header_8k: Optional[bytes] = None) -> str:
    if len(header_4k) >= 1082 and header_4k[1080:1082] == EXT_MAGIC:
        return "ext"
    if len(header_4k) >= 1028 and header_4k[1024:1028] == EROFS_MAGIC:
        return "erofs"
    if len(header_4k) >= 1028 and header_4k[1024:1028] == F2FS_MAGIC:
        return "f2fs"
    if len(header_4k) >= 8 and header_4k[:8] in BOOT_MAGICS:
        return "kernel"
    if len(header_4k) >= 4 and header_4k[:4] == AVB_MAGIC:
        return "vbmeta"
    if header_8k and len(header_8k) >= 4100:
        magic = struct.unpack_from("<I", header_8k, 4096)[0]
        if magic == LP_METADATA_GEOMETRY_MAGIC:
            return "super"
    return "unknow"


def peek_sparse_inner_type(path: str) -> str:
    """Peek first 8KB of logical content inside an Android sparse image without unpacking it."""
    try:
        import lpunpack
        with open(path, "rb") as raw_f:
            sf = lpunpack.SparseReader(raw_f)
            sf.seek(0)
            buf = sf.read(8192)
            t = _detect_raw_bytes(buf[:4096], buf)
            if t == "super":
                return "super"
            if t != "unknow":
                return t
            sf.seek(0)
            if lpunpack.read_metadata(sf, 0) is not None:
                return "super"
    except Exception:
        pass
    return "unknow"


def gettype(path: str) -> str:
    """Return image type matching DNA-Android's gettype priority order."""
    if not os.path.isfile(path):
        return "unknow"
    if check_sparse_info(path):
        return "sparse"
    if check_ext_info(path):
        return "ext"
    if check_erofs_info(path):
        return "erofs"
    if check_super_info(path):
        return "super"
    if check_f2fs_info(path):
        return "f2fs"
    if check_boot_info(path):
        return "kernel"
    if check_avb_info(path):
        return "vbmeta"
    return "unknow"


def gettype_display(path: str) -> str:
    """Return user-friendly image type (e.g. 'sparse/super', 'ext', 'erofs', 'f2fs', 'kernel')."""
    t = gettype(path)
    if t == "sparse":
        inner = peek_sparse_inner_type(path)
        if inner != "unknow":
            return f"sparse/{inner}"
    return t


def decompres(filename: str) -> str:
    """Detect ramdisk compression format (reverse-engineered from DNA-Android gettype.decompres)."""
    try:
        with open(filename, "rb") as f:
            f.seek(0)
            start = f.read(6)
    except OSError:
        return "raw"
    if start.startswith(b"\x1f\x8b"):
        return "gzip"
    if start.startswith(b"\x02!L\x18"):
        return "lz4_legacy"
    if start.startswith(b"\x03!L\x18") or start.startswith(b'\x04"M\x18'):
        return "lz4"
    if start.startswith(b"\x89LZO"):
        return "lzop"
    if start.startswith(b"BZh"):
        return "bzip2"
    if start.startswith((b"]\x00\x00\x80", b"\xfd7zXZ")):
        return "xz"
    if start.startswith(b"]\x00\x00"):
        return "lzma"
    return "raw"
