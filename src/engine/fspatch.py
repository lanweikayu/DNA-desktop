#!/usr/bin/env python3
"""
Android fs_config and file_contexts auto-patcher before repacking.
Reverse-engineered from DNA-Android (fspatch module) via IDA Pro.
"""
import os
import re
from typing import Dict, List
from rom_links import mark_system, read_link

ESCAPE_SYMBOLS = r"\^$.|?*+(){}[]"
_FS_FIELDS = re.compile(r"([0-9]+)[ \t]+([0-9]+)[ \t]+([0-7]{1,6})(?:[ \t]+(.*))?")


def parse_fs_record(line, known_paths=None):
    """Split a canned record at uid/gid/mode. Paths and link targets may contain spaces."""
    line = line.rstrip("\r\n")
    fallback = None
    for separator in re.finditer(r"[ \t]+(?=[0-9])", line):
        fields = _FS_FIELDS.fullmatch(line, separator.end())
        if not fields:
            continue
        name = line[:separator.start()]
        uid, gid, mode, extra = fields.groups()
        record = name, [uid, gid, mode, *([extra] if extra else [])]
        # Older sidecars have no quoting. A filename may itself contain three
        # numbers, so use the actual partition entries to disambiguate it.
        if known_paths is not None and (name.rstrip("/") or "/") not in known_paths:
            continue
        if not extra or extra.startswith("capabilities="):
            return record
        if fallback is None or known_paths is not None:
            fallback = record
    return fallback


def scanfs(file_path: str, known_paths=None) -> Dict[str, List[str]]:
    fsconfig: Dict[str, List[str]] = {}
    if not os.path.isfile(file_path):
        return fsconfig
    with open(file_path, "r", encoding="utf-8-sig", errors="ignore") as fsfile:
        for line in fsfile:
            record = parse_fs_record(line, known_paths)
            if record:
                filepath, values = record
                fsconfig[filepath] = values
    return fsconfig


def scanfsdir(folder: str) -> List[str]:
    name = os.path.basename(os.path.abspath(folder))
    allfile = ["/", name, f"{name}/lost+found"]
    for root, dirs, files in os.walk(folder):
        for d in dirs:
            rel = os.path.join(root, d).replace(folder, name, 1).replace("\\", "/")
            allfile.append(rel)
        for f in files:
            rel = os.path.join(root, f).replace(folder, name, 1).replace("\\", "/")
            allfile.append(rel)
    return allfile


def fspatch(dirpath: str, fsconfig_path: str, *, records=None) -> int:
    """
    Synchronize fs_config with actual files in dirpath.
    Returns total entry count.
    """
    dirpath = os.path.abspath(dirpath)
    allfiles = scanfsdir(dirpath)
    origfs = scanfs(fsconfig_path, set(allfiles))
    newfs: Dict[str, List[str]] = {} if records is None else records
    parent_dir = os.path.dirname(dirpath)

    for entry in allfiles:
        full_path = os.path.join(parent_dir, entry)
        target = read_link(full_path) if entry != "/" and os.path.lexists(full_path) else None
        if target is not None:
            values = origfs.get(entry, ["0", "0", "0777"])
            extra = values[3].split(" ", 1)[0] if len(values) > 3 else ""
            capabilities = extra + " " if extra.startswith("capabilities=") else ""
            newfs[entry] = [*values[:3], capabilities + target]
            if os.name == "nt" and not os.path.islink(full_path):
                # Git checkout and file copies may omit the Cygwin SYSTEM attribute.
                mark_system(full_path)
            continue
        if entry in origfs:
            newfs[entry] = origfs[entry]
        elif (entry + "/") in origfs:
            newfs[entry] = origfs[entry + "/"]
        elif entry == "/":
            newfs[entry] = ["0", "0", "0755"]
        else:
            if os.path.isdir(full_path) or entry.endswith("/lost+found"):
                newfs[entry] = ["0", "0", "0755"]
            elif entry.find("bin") != -1 or entry.find("xbin") != -1:
                newfs[entry] = ["0", "2000", "0755"]
            else:
                newfs[entry] = ["0", "0", "0644"]

    os.makedirs(os.path.dirname(os.path.abspath(fsconfig_path)), exist_ok=True)
    with open(fsconfig_path, "w", encoding="utf-8", newline="\n") as f:
        for k in sorted(newfs.keys()):
            v = newfs[k]
            if len(v) < 4:
                f.write(f"{k} {v[0]} {v[1]} {v[2]}\n")
            else:
                f.write(f"{k} {v[0]} {v[1]} {v[2]} {v[3]}\n")
    return len(newfs)


def scanfile(file_path: str) -> Dict[str, str]:
    context: Dict[str, str] = {}
    if not os.path.isfile(file_path):
        return context
    with open(file_path, "r", encoding="utf-8-sig", errors="ignore") as fh:
        for line in fh.readlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            # Extractors can write the literal path, including spaces. The
            # SELinux context is the final field, optionally followed by a comment.
            parts = re.split(r"[ \t]+(?=\S+:\S+:\S+|<<none>>)", line, maxsplit=1)
            if len(parts) == 2:
                context[parts[0]] = parts[1].split()[0]
    return context


def _escape_context_path(p: str) -> str:
    res = p
    for ch in ESCAPE_SYMBOLS:
        res = res.replace(ch, "\\" + ch)
    return res


def scanfiledir(folder: str) -> List[str]:
    name = os.path.basename(os.path.abspath(folder))
    allfile = [
        "/",
        f"/{name}",
        f"/{name}/",
        f"/{name}/lost+found",
    ]
    for root, dirs, files in os.walk(folder):
        for d in dirs:
            rel = "/" + os.path.join(root, d).replace(folder, name, 1).replace("\\", "/")
            allfile.append(rel)
        for f in files:
            rel = "/" + os.path.join(root, f).replace(folder, name, 1).replace("\\", "/")
            allfile.append(rel)
    return allfile


def filepatch(dirpath: str, contexts_path: str, for_f2fs: bool = False) -> int:
    """
    Synchronize file_contexts with actual files in dirpath.
    Matches DNA-Android fspatch.filepatch with extra regex safety for e2fsdroid/mkfs.erofs/sload.f2fs.
    """
    dirpath = os.path.abspath(dirpath)
    name = os.path.basename(dirpath)
    origctx = scanfile(contexts_path)
    # extract.erofs writes a mix of literal and escaped punctuation, e.g.
    # "文本文档 (2)\.txt". Windows filenames cannot contain a literal backslash.
    if os.name == "nt":
        for pattern, value in list(origctx.items()):
            if "\\" in pattern:
                literal = re.sub(r"\\([" + re.escape(ESCAPE_SYMBOLS) + "])", r"\1", pattern)
                origctx.setdefault(literal, value)
    default_ctx = (
        "u:object_r:vendor_file:s0"
        if name in ("vendor", "odm", "vendor_dlkm", "odm_dlkm")
        else "u:object_r:system_file:s0"
    )
    def context_rule(raw_path: str, suffix: str = ""):
        escaped = _escape_context_path(raw_path)
        encoded = escaped
        if os.name == "nt":
            # Windows libselinux matches ASCII PCRE against UTF-8 pathname bytes.
            encoded = "".join(chr(b) if 33 <= b <= 126 else f"\\x{b:02x}"
                              for b in escaped.encode("utf-8"))
        pattern = encoded
        if os.name == "nt" and "\\" in encoded.split("/", 2)[1]:
            # libselinux indexes a plain first component as literal bytes before
            # running PCRE. An empty group keeps escaped mount points out of that index.
            pattern = "/()" + encoded[1:]
        label = next((origctx[key + suffix] for key in (pattern, encoded, escaped, raw_path)
                      if key + suffix in origctx), None)
        return pattern + suffix, label

    mount = f"/{name}"
    _, mount_ctx = context_rule(mount)
    root_ctx = mount_ctx or origctx.get("/") or default_ctx

    new_contexts: Dict[str, str] = {}
    for raw_path in scanfiledir(dirpath):
        pattern, selinux = context_rule(raw_path)
        if not selinux:
            selinux = root_ctx if raw_path in ("/", f"/{name}", f"/{name}/", f"/{name}/lost+found") else default_ctx
        new_contexts[pattern] = selinux

    if for_f2fs:
        # sload.f2fs looks up wildcard /<name>(/.*)? for root & mountpoint fallback
        pattern, selinux = context_rule(mount, "(/.*)?")
        new_contexts[pattern] = selinux or root_ctx

    os.makedirs(os.path.dirname(os.path.abspath(contexts_path)), exist_ok=True)
    with open(contexts_path, "w", encoding="utf-8", newline="\n") as f:
        for k in sorted(new_contexts.keys()):
            f.write(f"{k} {new_contexts[k]}\n")
    return len(new_contexts)
