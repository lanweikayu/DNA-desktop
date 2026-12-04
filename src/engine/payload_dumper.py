#!/usr/bin/env python3
"""
Android OTA payload.bin / ROM zip extractor (local & cloud HTTP Range streaming).
Combines DNA-Android's dumper algorithm (reverse-engineered via IDA Pro) with
HTTP Range streaming support so cloud OTA URLs can list & extract individual
partitions without downloading the full firmware.
"""
import bz2
import io
import lzma
import os
import re
import struct
import time
import threading
import zipfile
from concurrent.futures import ThreadPoolExecutor, as_completed
from typing import BinaryIO, List, Optional, Tuple

import update_metadata_pb2 as um

PAYLOAD_MAGIC = b"CrAU"


def _decompress_zstd(data: bytes) -> bytes:
    try:
        from compression import zstd as builtin_zstd
    except ImportError:
        pass
    else:
        return builtin_zstd.decompress(data)
    try:
        import zstd
        return zstd.decompress(data)
    except ImportError:
        import subprocess
        from dna_cli import resolve_tool
        proc = subprocess.run([resolve_tool("zstd"), "-d", "-c"], input=data, capture_output=True, check=True,
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        return proc.stdout


def format_size(size: int) -> str:
    if size >= 1073741824:
        return f"{size / 1073741824:.2f} GB"
    if size >= 1048576:
        return f"{size / 1048576:.2f} MB"
    if size >= 1024:
        return f"{size / 1024:.2f} KB"
    return f"{size} B"


class HttpRangeFile(io.RawIOBase):
    """Seekable read-only file backed by HTTP Range requests."""

    def __init__(self, url: str, timeout: float = 30.0):
        import httpx
        self.url = url
        self.client = httpx.Client(follow_redirects=True, timeout=timeout,
                                   headers={"Accept-Encoding": "identity"})
        try:
            # HEAD does not establish Range support. Never buffer a probe body:
            # a CDN ignoring Range can instead return the entire firmware.
            with self.client.stream("GET", url, headers={"Range": "bytes=0-0"}) as r:
                self.size = self._check_range(r, 0, 0)
                self.url = str(r.url)
        except BaseException:
            self.client.close()
            raise
        self._tail = None
        self.pos = 0
        self._lock = threading.Lock()

    @staticmethod
    def _check_range(response, start, end):
        if response.status_code != 206:
            raise ValueError(f"服务器未返回分段数据 (HTTP {response.status_code})")
        match = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+)", response.headers.get("Content-Range", ""), re.I)
        if not match:
            raise ValueError("无效的 HTTP Content-Range")
        first, last, total = map(int, match.groups())
        length = response.headers.get("Content-Length")
        if ((first, last) != (start, end) or total <= end
                or (length is not None and int(length) != end - start + 1)
                or response.headers.get("Content-Encoding", "identity").lower() != "identity"):
            raise ValueError("HTTP 分段响应与请求不匹配")
        return total

    def readable(self) -> bool:
        return True

    def seekable(self) -> bool:
        return True

    def tell(self) -> int:
        return self.pos

    def seek(self, offset: int, whence: int = os.SEEK_SET) -> int:
        if whence == os.SEEK_SET:
            new_pos = offset
        elif whence == os.SEEK_CUR:
            new_pos = self.pos + offset
        elif whence == os.SEEK_END:
            new_pos = self.size + offset
        else:
            raise ValueError(f"Unsupported whence: {whence}")
        if new_pos < 0 or new_pos > self.size:
            raise ValueError(f"Invalid seek position {new_pos} (size {self.size})")
        self.pos = new_pos
        return self.pos

    def readinto(self, b) -> int:
        with self._lock:
            if not len(b) or self.pos >= self.size:
                return 0
            size = min(len(b), self.size - self.pos)
            end = self.pos + size - 1
            # zipfile probes EOCD, ZIP64 and the central directory via nearby
            # backward seeks; on a high-latency link each seek otherwise costs
            # another round trip. Cache only the maximum ZIP comment + EOCD.
            tail_start = max(0, self.size - (65535 + 22))
            if self.size > 65557 and self.pos >= tail_start:
                if self._tail is None:
                    self._tail = bytearray(self.size - tail_start)
                    try:
                        self._fetch(tail_start, self.size - 1, self._tail)
                    except BaseException:
                        self._tail = None
                        raise
                offset = self.pos - tail_start
                b[:size] = self._tail[offset:offset + size]
            else:
                self._fetch(self.pos, end, b)
            self.pos += size
            return size

    def _fetch(self, start, end, dest):
        size = end - start + 1
        headers = {"Range": f"bytes={start}-{end}"}
        n = 0
        with self.client.stream("GET", self.url, headers=headers) as r:
            if self._check_range(r, start, end) != self.size:
                raise ValueError("远程文件大小已改变")
            for chunk in r.iter_raw(65536):
                if n + len(chunk) > size:
                    raise ValueError("HTTP 分段数据过长")
                dest[n:n + len(chunk)] = chunk
                n += len(chunk)
            if n != size:
                raise ValueError("HTTP 分段数据不完整")

    def close(self) -> None:
        self.client.close()
        super().close()


class SubFileSlice(io.RawIOBase):
    """Seekable slice view over a stored (uncompressed) payload.bin inside a ZIP."""

    def __init__(self, base_stream, start_offset: int, length: int):
        self._base = base_stream
        self._start = start_offset
        self._len = length
        self._pos = 0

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
            self._pos = self._len + offset
        self._pos = max(0, min(self._pos, self._len))
        return self._pos

    def readinto(self, b) -> int:
        if self._pos >= self._len:
            return 0
        take = min(len(b), self._len - self._pos)
        self._base.seek(self._start + self._pos, os.SEEK_SET)
        data = self._base.read(take)
        n = len(data)
        b[:n] = data
        self._pos += n
        return n


def _locate_payload_in_zip(stream) -> Tuple[io.BufferedReader, Optional[zipfile.ZipFile]]:
    zf = zipfile.ZipFile(stream)
    target_info = None
    for info in zf.infolist():
        if info.filename == "payload.bin" or info.filename.endswith("/payload.bin"):
            target_info = info
            break
    if target_info is None:
        zf.close()
        raise ValueError("ZIP 包内未找到 payload.bin")
    if target_info.compress_type != zipfile.ZIP_STORED:
        raise ValueError(
            f"ZIP 内的 payload.bin 使用了压缩方式 ({target_info.compress_type})，请先解压后再分解"
        )
    # Locate actual data offset from ZIP local file header
    stream.seek(target_info.header_offset, os.SEEK_SET)
    lhdr = stream.read(30)
    _, _, _, _, _, _, _, _, _, fname_len, extra_len = struct.unpack("<IHHHHHIIIHH", lhdr)
    data_start = target_info.header_offset + 30 + fname_len + extra_len
    return io.BufferedReader(SubFileSlice(stream, data_start, target_info.file_size), buffer_size=1024 * 1024), zf


def open_payload_source(source: str):
    """
    Open a local payload.bin, local OTA .zip, or remote http(s):// OTA .zip / payload.bin.
    Returns (payload_stream, cleanup_callable).
    """
    is_url = source.startswith("http://") or source.startswith("https://")
    cleanups = []
    if is_url:
        raw = HttpRangeFile(source)
        base = io.BufferedReader(raw, buffer_size=262144)
        cleanups.append(base.close)
    else:
        if not os.path.isfile(source):
            raise FileNotFoundError(f"文件不存在: {source}")
        base = open(source, "rb")
        cleanups.append(base.close)

    def cleanup():
        for close in reversed(cleanups):
            close()

    try:
        magic = base.read(4)
        base.seek(0)
        if magic == PAYLOAD_MAGIC:
            return base, cleanup
        if magic[:2] == b"PK":
            payload_stream, zf = _locate_payload_in_zip(base)
            cleanups.extend((zf.close, payload_stream.close))
            return payload_stream, cleanup
        raise ValueError(f"不支持的 payload 来源格式 (magic={magic!r}): {source}")
    except BaseException:
        cleanup()
        raise


def parse_payload_manifest(stream) -> Tuple[um.DeltaArchiveManifest, int]:
    """Parse payload header & protobuf manifest, returning (manifest, data_offset)."""
    stream.seek(0, os.SEEK_SET)
    magic = stream.read(4)
    if magic != PAYLOAD_MAGIC:
        raise ValueError(f"无效的 payload magic: {magic!r}")
    version = struct.unpack(">Q", stream.read(8))[0]
    if version != 2:
        print(f"> 警告: payload 格式版本为 {version} (标准为 2)", flush=True)
    manifest_size = struct.unpack(">Q", stream.read(8))[0]
    sig_size = struct.unpack(">I", stream.read(4))[0]
    manifest_bytes = stream.read(manifest_size)
    if sig_size > 0:
        stream.read(sig_size)
    data_offset = stream.tell()
    manifest = um.DeltaArchiveManifest()
    manifest.ParseFromString(manifest_bytes)
    return manifest, data_offset


def list_payload_partitions(source: str) -> List[dict]:
    stream, cleanup = open_payload_source(source)
    try:
        manifest, _ = parse_payload_manifest(stream)
        items = []
        for part in manifest.partitions:
            size = part.new_partition_info.size
            items.append(
                {
                    "name": part.partition_name,
                    "size": size,
                    "size_str": format_size(size),
                }
            )
        return items
    finally:
        cleanup()


def _decompress_op(op_type: int, data: bytes) -> bytes:
    op_enum = um.InstallOperation
    if op_type == op_enum.REPLACE:
        return data
    if op_type == op_enum.REPLACE_BZ:
        return bz2.decompress(data)
    if op_type == op_enum.REPLACE_XZ:
        return lzma.decompress(data)
    if op_type == op_enum.REPLACE_ZSTD:
        return _decompress_zstd(data)
    raise ValueError(f"不支持的 payload 操作类型: {op_type}")


def extract_payload_partitions(
    source: str,
    out_dir: str,
    partitions: Optional[List[str]] = None,
) -> List[str]:
    """Extract selected (or all) partitions from local/remote payload.bin or OTA zip."""
    os.makedirs(out_dir, exist_ok=True)
    stream, cleanup = open_payload_source(source)
    extracted: List[str] = []
    try:
        manifest, data_offset = parse_payload_manifest(stream)
        block_size = manifest.block_size or 4096
        part_map = {p.partition_name: p for p in manifest.partitions}

        if partitions:
            selected = []
            for name in partitions:
                if name in part_map:
                    selected.append(part_map[name])
                else:
                    print(f"> 警告: 分区 {name} 不在 payload 中，已跳过", flush=True)
        else:
            selected = list(manifest.partitions)

        op_enum = um.InstallOperation
        workers = min(8, os.cpu_count() or 4)

        for part in selected:
            pname = part.partition_name
            out_img = os.path.join(out_dir, f"{pname}.img")
            psize = part.new_partition_info.size
            print(f"> 开始提取：{pname}.img ({format_size(psize)})", flush=True)
            write_lock = threading.Lock()

            with open(out_img, "wb") as out_f:
                if psize > 0:
                    out_f.truncate(psize)

                def process_chunk(op, raw_bytes):
                    if op.type == op_enum.ZERO:
                        for ext in op.dst_extents:
                            zlen = ext.num_blocks * block_size
                            with write_lock:
                                out_f.seek(ext.start_block * block_size)
                                remaining = zlen
                                zero_buf = b"\x00" * min(remaining, 1024 * 1024)
                                while remaining > 0:
                                    w = min(remaining, len(zero_buf))
                                    out_f.write(zero_buf[:w])
                                    remaining -= w
                        return
                    dec = _decompress_op(op.type, raw_bytes)
                    offset = 0
                    with write_lock:
                        for ext in op.dst_extents:
                            elen = ext.num_blocks * block_size
                            out_f.seek(ext.start_block * block_size)
                            out_f.write(dec[offset : offset + elen])
                            offset += elen

                ops = sorted(part.operations, key=lambda o: o.data_offset)
                with ThreadPoolExecutor(max_workers=workers) as pool:
                    futures = []
                    last_log = time.monotonic()
                    for i, op in enumerate(ops, 1):
                        if op.type == op_enum.ZERO:
                            futures.append(pool.submit(process_chunk, op, b""))
                        else:
                            stream.seek(data_offset + op.data_offset, os.SEEK_SET)
                            raw_bytes = stream.read(op.data_length)
                            if len(raw_bytes) != op.data_length:
                                raise ValueError(f"{pname}: 分区操作数据不完整")
                            futures.append(pool.submit(process_chunk, op, raw_bytes))
                        now = time.monotonic()
                        if now - last_log >= 3:
                            print(f"> {pname}: 已读取 {i}/{len(ops)} 个操作", flush=True)
                            last_log = now
                        # Bound memory usage by draining batches
                        if len(futures) >= workers * 4:
                            for fut in as_completed(futures):
                                fut.result()
                            futures.clear()
                    for fut in as_completed(futures):
                        fut.result()

            extracted.append(out_img)
            print(f"> 提取完成：{out_img}", flush=True)

        return extracted
    finally:
        cleanup()
