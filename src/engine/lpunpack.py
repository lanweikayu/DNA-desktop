#!/usr/bin/env python3
"""
Android Logical Partition (super.img / liblp) parser and unpacker.
Reverse-engineered from DNA-Android (lpunpack module) via IDA Pro,
enhanced with transparent Android Sparse image reading.
"""
import ctypes
import io
import os
import struct
from bisect import bisect_right
from pathlib import Path
from typing import BinaryIO, List, Optional, Tuple

SPARSE_HEADER_MAGIC = 0xED26FF3A
SPARSE_HEADER_SIZE = 28
SPARSE_CHUNK_HEADER_SIZE = 12
CHUNK_TYPE_RAW = 0xCAC1
CHUNK_TYPE_FILL = 0xCAC2
CHUNK_TYPE_DONT_CARE = 0xCAC3
CHUNK_TYPE_CRC32 = 0xCAC4

LP_PARTITION_RESERVED_BYTES = 4096
LP_METADATA_GEOMETRY_MAGIC = 0x616C4467
LP_METADATA_GEOMETRY_SIZE = 4096
LP_METADATA_HEADER_MAGIC = 0x414C5030
LP_METADATA_MAJOR_VERSION = 10
LP_METADATA_MINOR_VERSION_MAX = 2
LP_METADATA_VERSION_FOR_EXPANDED_HEADER = 2
LP_METADATA_VERSION_FOR_UPDATED_ATTR = 1
LP_SECTOR_SIZE = 512

LP_TARGET_TYPE_LINEAR = 0
LP_TARGET_TYPE_ZERO = 1

LP_PARTITION_ATTR_READONLY = 1 << 0
LP_PARTITION_ATTR_SLOT_SUFFIXED = 1 << 1
LP_PARTITION_ATTR_UPDATED = 1 << 2
LP_PARTITION_ATTR_DISABLED = 1 << 3
LP_PARTITION_ATTRIBUTE_MASK_V0 = LP_PARTITION_ATTR_READONLY | LP_PARTITION_ATTR_SLOT_SUFFIXED
LP_PARTITION_ATTRIBUTE_MASK_V1 = (
    LP_PARTITION_ATTRIBUTE_MASK_V0 | LP_PARTITION_ATTR_UPDATED | LP_PARTITION_ATTR_DISABLED
)

LP_HEADER_FLAG_VIRTUAL_AB_DEVICE = 0x1


class LpMetadataGeometry(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("magic", ctypes.c_uint32),
        ("struct_size", ctypes.c_uint32),
        ("checksum", ctypes.c_uint8 * 32),
        ("metadata_max_size", ctypes.c_uint32),
        ("metadata_slot_count", ctypes.c_uint32),
        ("logical_block_size", ctypes.c_uint32),
    ]


class LpMetadataTableDescriptor(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("offset", ctypes.c_uint32),
        ("num_entries", ctypes.c_uint32),
        ("entry_size", ctypes.c_uint32),
    ]


class LpMetadataHeaderV1_0(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("magic", ctypes.c_uint32),
        ("major_version", ctypes.c_uint16),
        ("minor_version", ctypes.c_uint16),
        ("header_size", ctypes.c_uint32),
        ("header_checksum", ctypes.c_uint8 * 32),
        ("tables_size", ctypes.c_uint32),
        ("tables_checksum", ctypes.c_uint8 * 32),
        ("partitions", LpMetadataTableDescriptor),
        ("extents", LpMetadataTableDescriptor),
        ("groups", LpMetadataTableDescriptor),
        ("block_devices", LpMetadataTableDescriptor),
    ]


class LpMetadataHeader(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("magic", ctypes.c_uint32),
        ("major_version", ctypes.c_uint16),
        ("minor_version", ctypes.c_uint16),
        ("header_size", ctypes.c_uint32),
        ("header_checksum", ctypes.c_uint8 * 32),
        ("tables_size", ctypes.c_uint32),
        ("tables_checksum", ctypes.c_uint8 * 32),
        ("partitions", LpMetadataTableDescriptor),
        ("extents", LpMetadataTableDescriptor),
        ("groups", LpMetadataTableDescriptor),
        ("block_devices", LpMetadataTableDescriptor),
        ("flags", ctypes.c_uint32),
        ("reserved", ctypes.c_uint8 * 124),
    ]


class LpMetadataPartition(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("name", ctypes.c_char * 36),
        ("attributes", ctypes.c_uint32),
        ("first_extent_index", ctypes.c_uint32),
        ("num_extents", ctypes.c_uint32),
        ("group_index", ctypes.c_uint32),
    ]


class LpMetadataExtent(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("num_sectors", ctypes.c_uint64),
        ("target_type", ctypes.c_uint32),
        ("target_data", ctypes.c_uint64),
        ("target_source", ctypes.c_uint32),
    ]


class LpMetadataPartitionGroup(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("name", ctypes.c_char * 36),
        ("flags", ctypes.c_uint32),
        ("maximum_size", ctypes.c_uint64),
    ]


class LpMetadataBlockDevice(ctypes.LittleEndianStructure):
    _pack_ = 1
    _fields_ = [
        ("first_logical_sector", ctypes.c_uint64),
        ("alignment", ctypes.c_uint32),
        ("alignment_offset", ctypes.c_uint32),
        ("size", ctypes.c_uint64),
        ("partition_name", ctypes.c_char * 36),
        ("flags", ctypes.c_uint32),
    ]


class LpMetadata:
    def __init__(self, geometry, header, partitions, extents, groups, block_devices):
        self.geometry = geometry
        self.header = header
        self.partitions = partitions
        self.extents = extents
        self.groups = groups
        self.block_devices = block_devices


class SparseReader(io.RawIOBase):
    """Read-only seekable file view over an Android sparse image."""

    def __init__(self, raw_fd: BinaryIO):
        self._fd = raw_fd
        self._fd.seek(0)
        hdr = self._fd.read(SPARSE_HEADER_SIZE)
        if len(hdr) < SPARSE_HEADER_SIZE:
            raise ValueError("Not a sparse image (header too short)")
        magic, major, minor, file_hdr_sz, chunk_hdr_sz, blk_sz, total_blks, total_chunks, _ = struct.unpack(
            "<IHHHHIIII", hdr
        )
        if magic != SPARSE_HEADER_MAGIC or major != 1:
            raise ValueError("Invalid Android sparse magic")
        if file_hdr_sz > SPARSE_HEADER_SIZE:
            self._fd.seek(file_hdr_sz - SPARSE_HEADER_SIZE, os.SEEK_CUR)
        self.block_size = blk_sz
        self.total_size = total_blks * blk_sz
        self._pos = 0
        self._starts: List[int] = []
        # Each chunk entry: (logical_start, logical_end, ctype, file_offset_or_fill_bytes)
        self._chunks: List[Tuple[int, int, int, object]] = []
        cur_logical = 0
        for _ in range(total_chunks):
            chdr = self._fd.read(SPARSE_CHUNK_HEADER_SIZE)
            if len(chdr) < SPARSE_CHUNK_HEADER_SIZE:
                break
            ctype, _, chunk_blks, total_sz = struct.unpack("<HHII", chdr)
            if chunk_hdr_sz > SPARSE_CHUNK_HEADER_SIZE:
                self._fd.seek(chunk_hdr_sz - SPARSE_CHUNK_HEADER_SIZE, os.SEEK_CUR)
            data_sz = total_sz - chunk_hdr_sz
            byte_len = chunk_blks * blk_sz
            if ctype == CHUNK_TYPE_RAW:
                foff = self._fd.tell()
                self._starts.append(cur_logical)
                self._chunks.append((cur_logical, cur_logical + byte_len, ctype, foff))
                self._fd.seek(data_sz, os.SEEK_CUR)
                cur_logical += byte_len
            elif ctype == CHUNK_TYPE_FILL:
                fill_val = self._fd.read(4)
                if data_sz > 4:
                    self._fd.seek(data_sz - 4, os.SEEK_CUR)
                self._starts.append(cur_logical)
                self._chunks.append((cur_logical, cur_logical + byte_len, ctype, fill_val))
                cur_logical += byte_len
            elif ctype == CHUNK_TYPE_DONT_CARE:
                if data_sz > 0:
                    self._fd.seek(data_sz, os.SEEK_CUR)
                self._starts.append(cur_logical)
                self._chunks.append((cur_logical, cur_logical + byte_len, ctype, None))
                cur_logical += byte_len
            elif ctype == CHUNK_TYPE_CRC32:
                if data_sz > 0:
                    self._fd.seek(data_sz, os.SEEK_CUR)
            else:
                raise ValueError(f"Unknown sparse chunk type {ctype:#x}")

    def readable(self) -> bool:
        return True

    def seekable(self) -> bool:
        return True

    def tell(self) -> int:
        return self._pos

    def seek(self, offset: int, whence: int = os.SEEK_SET) -> int:
        if whence == os.SEEK_SET:
            self._pos = offset
        elif whence == os.SEEK_CUR:
            self._pos += offset
        elif whence == os.SEEK_END:
            self._pos = self.total_size + offset
        else:
            raise ValueError(f"Unsupported whence {whence}")
        self._pos = max(0, min(self._pos, self.total_size))
        return self._pos

    def read(self, size: int = -1) -> bytes:
        if size is None or size < 0:
            size = self.total_size - self._pos
        size = min(size, self.total_size - self._pos)
        if size <= 0:
            return b""
        out = bytearray()
        remaining = size
        while remaining > 0 and self._pos < self.total_size:
            idx = bisect_right(self._starts, self._pos) - 1
            if idx < 0:
                break
            cstart, cend, ctype, param = self._chunks[idx]
            offset_in_chunk = self._pos - cstart
            take = min(remaining, cend - self._pos)
            if ctype == CHUNK_TYPE_RAW:
                self._fd.seek(int(param) + offset_in_chunk)
                out.extend(self._fd.read(take))
            elif ctype == CHUNK_TYPE_FILL:
                fill_bytes = bytes(param)
                # Align fill pattern to offset_in_chunk % 4
                rot = offset_in_chunk % 4
                pat = fill_bytes[rot:] + fill_bytes[:rot]
                reps = (take + 3) // 4
                out.extend((pat * reps)[:take])
            else:
                out.extend(b"\x00" * take)
            self._pos += take
            remaining -= take
        return bytes(out)


def open_super_stream(path: str):
    """Open super image; transparently wrap with SparseReader if Android sparse."""
    raw_f = open(path, "rb")
    magic = raw_f.read(4)
    raw_f.seek(0)
    if magic == b"\x3a\xff\x26\xed":
        return SparseReader(raw_f), raw_f
    return raw_f, raw_f


def parse_geometry(buf: bytes) -> Optional[LpMetadataGeometry]:
    if len(buf) < ctypes.sizeof(LpMetadataGeometry):
        return None
    geom = LpMetadataGeometry.from_buffer_copy(buf)
    if geom.magic != LP_METADATA_GEOMETRY_MAGIC:
        return None
    if geom.struct_size > ctypes.sizeof(LpMetadataGeometry):
        return None
    if geom.metadata_slot_count == 0:
        return None
    if geom.metadata_max_size % LP_SECTOR_SIZE != 0:
        return None
    return geom


def read_primary_geometry(fd) -> Optional[LpMetadataGeometry]:
    fd.seek(LP_PARTITION_RESERVED_BYTES, os.SEEK_SET)
    return parse_geometry(fd.read(LP_METADATA_GEOMETRY_SIZE))


def read_backup_geometry(fd) -> Optional[LpMetadataGeometry]:
    fd.seek(LP_PARTITION_RESERVED_BYTES + LP_METADATA_GEOMETRY_SIZE, os.SEEK_SET)
    return parse_geometry(fd.read(LP_METADATA_GEOMETRY_SIZE))


def read_logical_partition_geometry(fd) -> Optional[LpMetadataGeometry]:
    geom = read_primary_geometry(fd)
    if geom is not None:
        return geom
    return read_backup_geometry(fd)


def get_primary_metadata_offset(geometry: LpMetadataGeometry, slot_number: int) -> int:
    start = LP_PARTITION_RESERVED_BYTES + LP_METADATA_GEOMETRY_SIZE * 2
    return start + geometry.metadata_max_size * slot_number


def get_backup_metadata_offset(geometry: LpMetadataGeometry, slot_number: int) -> int:
    start = (
        LP_PARTITION_RESERVED_BYTES
        + LP_METADATA_GEOMETRY_SIZE * 2
        + geometry.metadata_max_size * geometry.metadata_slot_count
    )
    return start + geometry.metadata_max_size * slot_number


def read_metadata_header(fd) -> Optional[LpMetadataHeader]:
    v10_sz = ctypes.sizeof(LpMetadataHeaderV1_0)
    raw = fd.read(v10_sz)
    if len(raw) < v10_sz:
        return None
    v10 = LpMetadataHeaderV1_0.from_buffer_copy(raw)
    if v10.magic != LP_METADATA_HEADER_MAGIC:
        return None
    if v10.major_version != LP_METADATA_MAJOR_VERSION or v10.minor_version > LP_METADATA_MINOR_VERSION_MAX:
        return None
    full_sz = ctypes.sizeof(LpMetadataHeader)
    if v10.minor_version >= LP_METADATA_VERSION_FOR_EXPANDED_HEADER:
        extra = fd.read(full_sz - v10_sz)
        hdr = LpMetadataHeader.from_buffer_copy(raw + extra)
    else:
        hdr = LpMetadataHeader.from_buffer_copy(raw + b"\x00" * (full_sz - v10_sz))
    return hdr


def parse_metadata(geometry: LpMetadataGeometry, fd) -> Optional[LpMetadata]:
    header = read_metadata_header(fd)
    if header is None:
        return None
    if header.partitions.entry_size != ctypes.sizeof(LpMetadataPartition):
        return None
    if header.extents.entry_size != ctypes.sizeof(LpMetadataExtent):
        return None
    if header.groups.entry_size != ctypes.sizeof(LpMetadataPartitionGroup):
        return None
    if header.block_devices.entry_size != ctypes.sizeof(LpMetadataBlockDevice):
        return None
    if header.header_size + header.tables_size > geometry.metadata_max_size:
        return None

    tables = fd.read(header.tables_size)
    if len(tables) < header.tables_size:
        return None

    partitions = []
    off = header.partitions.offset
    for _ in range(header.partitions.num_entries):
        p = LpMetadataPartition.from_buffer_copy(tables[off : off + header.partitions.entry_size])
        partitions.append(p)
        off += header.partitions.entry_size

    extents = []
    off = header.extents.offset
    for _ in range(header.extents.num_entries):
        e = LpMetadataExtent.from_buffer_copy(tables[off : off + header.extents.entry_size])
        extents.append(e)
        off += header.extents.entry_size

    groups = []
    off = header.groups.offset
    for _ in range(header.groups.num_entries):
        g = LpMetadataPartitionGroup.from_buffer_copy(tables[off : off + header.groups.entry_size])
        groups.append(g)
        off += header.groups.entry_size

    block_devices = []
    off = header.block_devices.offset
    for _ in range(header.block_devices.num_entries):
        b = LpMetadataBlockDevice.from_buffer_copy(tables[off : off + header.block_devices.entry_size])
        block_devices.append(b)
        off += header.block_devices.entry_size

    return LpMetadata(geometry, header, partitions, extents, groups, block_devices)


def read_metadata(fd, slot_number: int = 0) -> Optional[LpMetadata]:
    geometry = read_logical_partition_geometry(fd)
    if geometry is None:
        return None
    if slot_number >= geometry.metadata_slot_count:
        return None
    for offset in (
        get_primary_metadata_offset(geometry, slot_number),
        get_backup_metadata_offset(geometry, slot_number),
    ):
        try:
            fd.seek(offset, os.SEEK_SET)
            md = parse_metadata(geometry, fd)
            if md is not None:
                return md
        except Exception:
            continue
    return None


def format_size(size: int) -> str:
    if size < 1024:
        return f"{size} B"
    val = float(size)
    for unit in ("KB", "MB", "GB", "TB"):
        val /= 1024.0
        if val < 1024.0 or unit == "TB":
            return f"{val:.2f} {unit}"
    return f"{size} B"


def _partition_sectors(md: LpMetadata, p: LpMetadataPartition) -> int:
    total = 0
    for i in range(p.num_extents):
        total += md.extents[p.first_extent_index + i].num_sectors
    return total


def read_active_metadata(fd) -> Optional[LpMetadata]:
    """Read slot 0 metadata, falling back to other slots if slot 0 has no populated partitions."""
    geometry = read_logical_partition_geometry(fd)
    if geometry is None:
        return None
    fallback: Optional[LpMetadata] = None
    for slot in range(geometry.metadata_slot_count):
        md = read_metadata(fd, slot)
        if md is None:
            continue
        if fallback is None:
            fallback = md
        if any(_partition_sectors(md, p) > 0 for p in md.partitions):
            return md
    return fallback


def _strip_slot_suffix(name: str) -> str:
    if name.endswith("_a") or name.endswith("_b"):
        return name[:-2]
    return name


def _resolve_super_partitions(md: LpMetadata, slot_a_only: bool = False) -> Tuple[str, List[dict], int]:
    """
    Classify super layout (VAB / AB / A-only), ignore all 0 B empty partitions,
    and determine clean output names following DNA-Android conventions:
      - VAB: ignore 0 B empty slots; strip _a/_b suffix -> system.img (no _a/_b).
      - AB (single populated slot, e.g. *_a populated & *_b 0 B): ignore 0 B slots; strip _a/_b -> system.img.
      - AB (dual populated slots, both *_a and *_b > 0 B):
          * 分解super (slot_a_only=False): ignore 0 B slots; keep *_a.img & *_b.img to avoid collision.
          * 分解img (slot_a_only=True): extract slot A only and strip _a -> system.img.
      - A-only: ignore 0 B slots; keep original names -> system.img.
    """
    raw_entries: List[dict] = []
    for p in md.partitions:
        raw_name = p.name.decode("ascii", errors="ignore").rstrip("\x00")
        if not raw_name:
            continue
        sectors = _partition_sectors(md, p)
        size_bytes = sectors * LP_SECTOR_SIZE
        group_name = ""
        if p.group_index < len(md.groups):
            group_name = md.groups[p.group_index].name.decode("ascii", errors="ignore").rstrip("\x00")
        raw_entries.append(
            {
                "partition": p,
                "raw_name": raw_name,
                "sectors": sectors,
                "size": size_bytes,
                "group": group_name,
            }
        )

    skipped_empty = sum(1 for e in raw_entries if e["size"] == 0)
    non_empty = [e for e in raw_entries if e["size"] > 0]

    is_vab = bool(md.header.flags & LP_HEADER_FLAG_VIRTUAL_AB_DEVICE)
    has_slot_suffixes = any(e["raw_name"].endswith(("_a", "_b")) for e in raw_entries)
    nonempty_a_bases = {e["raw_name"][:-2] for e in non_empty if e["raw_name"].endswith("_a")}
    nonempty_b_bases = {e["raw_name"][:-2] for e in non_empty if e["raw_name"].endswith("_b")}
    dual_slot_bases = nonempty_a_bases & nonempty_b_bases

    if is_vab:
        super_type = "VAB"
    elif has_slot_suffixes:
        super_type = "AB"
    else:
        super_type = "A-only"

    resolved: List[dict] = []
    for entry in non_empty:
        raw_name = entry["raw_name"]
        if super_type == "VAB":
            if raw_name.endswith(("_a", "_b")):
                base = raw_name[:-2]
                if base in dual_slot_bases:
                    if slot_a_only:
                        if raw_name.endswith("_b"):
                            continue
                        out_name = base
                    else:
                        out_name = raw_name
                else:
                    out_name = base
            else:
                out_name = raw_name
        elif super_type == "AB":
            if slot_a_only:
                if raw_name.endswith("_b") and raw_name[:-2] in nonempty_a_bases:
                    continue
                out_name = _strip_slot_suffix(raw_name)
            elif dual_slot_bases:
                out_name = raw_name
            else:
                out_name = _strip_slot_suffix(raw_name)
        else:  # A-only
            out_name = raw_name

        item = dict(entry)
        item["out_name"] = out_name
        resolved.append(item)

    return super_type, resolved, skipped_empty


def list_super_partitions(super_path: str) -> List[dict]:
    """List non-empty partitions inside a raw or sparse super.img (ignoring 0 B idle slots)."""
    stream, raw_f = open_super_stream(super_path)
    try:
        md = read_active_metadata(stream)
        if md is None:
            raise ValueError(f"无法读取 super 元数据: {super_path}")
        super_type, resolved, _skipped = _resolve_super_partitions(md, slot_a_only=False)
        results = []
        for item in resolved:
            results.append(
                {
                    "name": item["out_name"],
                    "raw_name": item["raw_name"],
                    "size": item["size"],
                    "size_str": format_size(item["size"]),
                    "group": item["group"],
                    "super_type": super_type,
                }
            )
        return results
    finally:
        raw_f.close()


def extract_super_partitions(
    super_path: str,
    out_dir: str,
    partition_names: Optional[List[str]] = None,
    slot_a_only: bool = False,
) -> List[str]:
    """
    Extract non-empty partitions from raw or sparse super.img into out_dir.
    Always ignores 0 B idle partitions and names outputs appropriately for VAB / AB / A-only.
    """
    os.makedirs(out_dir, exist_ok=True)
    stream, raw_f = open_super_stream(super_path)
    extracted_paths: List[str] = []
    try:
        md = read_active_metadata(stream)
        if md is None:
            raise ValueError(f"无法读取 super 元数据: {super_path}")

        super_type, resolved, skipped_empty = _resolve_super_partitions(md, slot_a_only=slot_a_only)
        print(
            f"> Super 分区布局: {super_type} (有效分区 {len(resolved)} 个，忽略 0B 空闲分区 {skipped_empty} 个)",
            flush=True,
        )

        target_set = set(partition_names) if partition_names else None
        chunk_io_size = max(md.geometry.logical_block_size, 1024 * 1024)

        for item in resolved:
            p = item["partition"]
            raw_name = item["raw_name"]
            out_name = item["out_name"]
            size_bytes = item["size"]

            if target_set is not None:
                if (
                    out_name not in target_set
                    and raw_name not in target_set
                    and _strip_slot_suffix(raw_name) not in target_set
                ):
                    continue

            out_path = os.path.join(out_dir, f"{out_name}.img")
            if raw_name == out_name:
                print(f"> 开始提取：{out_name}.img ({format_size(size_bytes)})", flush=True)
            else:
                print(f"> 开始提取：{raw_name} -> {out_name}.img ({format_size(size_bytes)})", flush=True)

            with open(out_path, "wb") as out_fd:
                for i in range(p.num_extents):
                    ext = md.extents[p.first_extent_index + i]
                    remaining = ext.num_sectors * LP_SECTOR_SIZE
                    if ext.target_type == LP_TARGET_TYPE_LINEAR:
                        super_offset = ext.target_data * LP_SECTOR_SIZE
                        stream.seek(super_offset, os.SEEK_SET)
                        while remaining > 0:
                            to_read = min(remaining, chunk_io_size)
                            buf = stream.read(to_read)
                            if not buf:
                                break
                            out_fd.write(buf)
                            remaining -= len(buf)
                    elif ext.target_type == LP_TARGET_TYPE_ZERO:
                        zero_chunk = b"\x00" * min(chunk_io_size, 1024 * 1024)
                        while remaining > 0:
                            to_write = min(remaining, len(zero_chunk))
                            out_fd.write(zero_chunk[:to_write])
                            remaining -= to_write

            extracted_paths.append(out_path)
            print(f"> 提取完成：{out_path}", flush=True)

        return extracted_paths
    finally:
        raw_f.close()
