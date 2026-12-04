#!/usr/bin/env python3
"""
Pure-Python EXT4 image extractor with Android permission & SELinux metadata export.
Reverse-engineered from DNA-Android (imgextractor module) via IDA Pro.
Exports:
  - <output_dir>/<partition_name>/...
  - <output_dir>/config/<partition_name>_fs_config
  - <output_dir>/config/<partition_name>_file_contexts
  - <output_dir>/config/<partition_name>_info
"""
import os
import re
import struct
from typing import List

import ext4
from rom_links import create_link

ESCAPE_CHARS = r"\^$.|?*+(){}[]"


def appendf(msg: str, log_file: str) -> None:
    os.makedirs(os.path.dirname(log_file), exist_ok=True)
    with open(log_file, "w", encoding="utf-8", newline="\n") as f:
        f.write(msg)
        if msg and not msg.endswith("\n"):
            f.write("\n")


def _escape_regex_path(path: str) -> str:
    res = path
    for ch in ESCAPE_CHARS:
        res = res.replace(ch, "\\" + ch)
    return res


def _mode_str_to_octal(mode_str: str) -> str:
    """Exact DNA-Android Extractor.__getperm logic."""
    if len(mode_str) < 10:
        return "0755"
    perm = mode_str[1:10]
    oor, ow, ox, gr, gw, gx, wr, ww, wx = list(perm)
    o = g = w = s = 0
    if oor == "r":
        o += 4
    if ow == "w":
        o += 2
    if ox == "x":
        o += 1
    elif ox == "S":
        s += 4
    elif ox == "s":
        s += 4
        o += 1
    if gr == "r":
        g += 4
    if gw == "w":
        g += 2
    if gx == "x":
        g += 1
    elif gx == "S":
        s += 2
    elif gx == "s":
        s += 2
        g += 1
    if wr == "r":
        w += 4
    if ww == "w":
        w += 2
    if wx == "x":
        w += 1
    elif wx == "T":
        s += 1
    elif wx == "t":
        s += 1
        w += 1
    return f"{s}{o}{g}{w}"


class Extractor:
    def __init__(self) -> None:
        self.FileName = ""
        self.OUTPUT_IMAGE_FILE = ""
        self.EXTRACT_DIR = ""
        self.context: List[str] = []
        self.fsconfig: List[str] = []

    def main(self, target: str, output_dir: str) -> None:
        self.OUTPUT_IMAGE_FILE = os.path.realpath(target)
        self.EXTRACT_DIR = os.path.realpath(output_dir)
        base = os.path.basename(self.OUTPUT_IMAGE_FILE)
        self.FileName = os.path.splitext(base)[0]
        self.context = []
        self.fsconfig = []
        self._ext4extractor()

    def _ext4extractor(self) -> None:
        config_dir = os.path.join(self.EXTRACT_DIR, "config")
        os.makedirs(config_dir, exist_ok=True)
        part_name = self.FileName
        extract_root = os.path.join(self.EXTRACT_DIR, part_name)
        os.makedirs(extract_root, exist_ok=True)

        fs_config_file = os.path.join(config_dir, f"{part_name}_fs_config")
        contexts_file = os.path.join(config_dir, f"{part_name}_file_contexts")
        info_file = os.path.join(config_dir, f"{part_name}_info")

        extracted_count = 0

        def scan_dir(root_inode, root_path: str = "") -> None:
            nonlocal extracted_count
            for entry_name, entry_inode_idx, entry_type in root_inode.open_dir():
                if entry_name in (".", "..") or entry_name.endswith(" (2)"):
                    continue
                if (os.path.basename(entry_name) != entry_name or
                        (os.name == "nt" and os.path.isreserved(entry_name))):
                    raise ValueError(f"文件系统无法表示镜像内的名称: {entry_name!r}")
                extracted_count += 1
                if extracted_count % 500 == 0:
                    print(f"> 已提取 {extracted_count} 项...", flush=True)
                entry_inode = root_inode.volume.get_inode(entry_inode_idx, entry_type)
                entry_inode_path = f"{root_path}/{entry_name}"
                mode = _mode_str_to_octal(entry_inode.mode_str)
                uid = entry_inode.inode.i_uid
                gid = entry_inode.inode.i_gid
                con = ""
                cap = ""
                for xname, xval in entry_inode.xattrs():
                    if xname == "security.selinux":
                        con = xval.decode("utf-8", errors="ignore").rstrip("\x00")
                    elif xname == "security.capability":
                        try:
                            if len(xval) >= 20:
                                raw_cap = struct.unpack("<5I", xval[:20])
                                if raw_cap[1] > 65535:
                                    cap_hex = f"{raw_cap[3]:04x}{raw_cap[1]:04x}"
                                else:
                                    cap_hex = f"{raw_cap[3]:04x}{raw_cap[2]:04x}{raw_cap[1]:04x}"
                                cap = f" capabilities=0x{cap_hex.lstrip('0') or '0'}"
                        except Exception:
                            cap = ""

                rel_fs_path = f"{part_name}{entry_inode_path}"
                escaped_ctx_path = _escape_regex_path(f"/{part_name}{entry_inode_path}")
                if os.name == "nt" and os.path.lexists(os.path.join(extract_root, entry_inode_path.lstrip("/"))):
                    raise ValueError(f"文件系统中的名称发生冲突: {entry_inode_path}")

                if entry_inode.is_dir:
                    dir_target = os.path.join(extract_root, entry_inode_path.lstrip("/"))
                    os.makedirs(dir_target, exist_ok=True)
                    self.fsconfig.append(f"{rel_fs_path} {uid} {gid} {mode}{cap}")
                    if con:
                        self.context.append(f"{escaped_ctx_path} {con}")
                    scan_dir(entry_inode, entry_inode_path)
                elif entry_inode.is_file:
                    file_target = os.path.join(extract_root, entry_inode_path.lstrip("/"))
                    os.makedirs(os.path.dirname(file_target), exist_ok=True)
                    raw_data = entry_inode.open_read().read()
                    with open(file_target, "wb") as out_f:
                        out_f.write(raw_data)
                    self.fsconfig.append(f"{rel_fs_path} {uid} {gid} {mode}{cap}")
                    if con:
                        self.context.append(f"{escaped_ctx_path} {con}")
                elif entry_inode.is_symlink:
                    link_target_str = entry_inode.open_read().read().decode("utf-8", errors="ignore")
                    link_path = os.path.join(extract_root, entry_inode_path.lstrip("/"))
                    os.makedirs(os.path.dirname(link_path), exist_ok=True)
                    if os.path.lexists(link_path):
                        os.remove(link_path)
                    create_link(link_target_str, link_path)
                    self.fsconfig.append(f"{rel_fs_path} {uid} {gid} {mode}{cap} {link_target_str}")
                    if con:
                        self.context.append(f"{escaped_ctx_path} {con}")

        root_selinux = ""
        with open(self.OUTPUT_IMAGE_FILE, "rb") as img_f:
            vol = ext4.Volume(img_f)
            root = vol.root
            for xname, xval in root.xattrs():
                if xname == "security.selinux":
                    root_selinux = xval.decode("utf-8", errors="ignore").rstrip("\x00")
            scan_dir(root)

        self.fsconfig.sort()
        if "vendor" in part_name or "odm" in part_name:
            self.fsconfig.insert(0, "/ 0 2000 0755")
            self.fsconfig.insert(1, f"{part_name} 0 2000 0755")
        else:
            self.fsconfig.insert(0, "/ 0 0 0755")
            self.fsconfig.insert(1, f"{part_name} 0 0 0755")
        if not any(line.startswith(f"{part_name}/lost+found ") for line in self.fsconfig):
            self.fsconfig.append(f"{part_name}/lost+found 0 0 0755")
        appendf("\n".join(self.fsconfig), fs_config_file)

        self.context.sort()
        default_ctx = (
            root_selinux
            or ("u:object_r:vendor_file:s0" if part_name in ("vendor", "odm") else "u:object_r:system_file:s0")
        )
        # Match DNA-Android root context insertion logic
        found_root_ctx = default_ctx
        for c in self.context:
            if re.search(rf"/{re.escape(part_name)}/lost\.\.found", c) or re.search(
                rf"/{re.escape(part_name)}/lost\\\+found ", c
            ):
                parts = c.split(" ")
                if len(parts) >= 2 and parts[1]:
                    found_root_ctx = parts[1]
                    break
            if c.startswith(f"/{part_name}/system/build\\.prop "):
                parts = c.split(" ")
                if len(parts) >= 2 and parts[1]:
                    found_root_ctx = parts[1]

        header_ctx = [
            f"/ {found_root_ctx}",
            f"/{part_name} {found_root_ctx}",
            f"/{part_name}/ {found_root_ctx}",
            f"/{part_name}/lost\\+found {found_root_ctx}",
        ]
        existing_keys = {line.split(" ", 1)[0] for line in self.context}
        prepend = [h for h in header_ctx if h.split(" ", 1)[0] not in existing_keys]
        self.context = prepend + self.context
        appendf("\n".join(self.context), contexts_file)

        img_size = os.path.getsize(self.OUTPUT_IMAGE_FILE)
        appendf(str(img_size), info_file)
        print(
            f"> EXT4分解完成: {part_name} (fs_config: {len(self.fsconfig)} 条, file_contexts: {len(self.context)} 条, 原始大小: {img_size} bytes)",
            flush=True,
        )
