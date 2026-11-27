#!/usr/bin/env python3
"""
Android fs_config and file_contexts auto-patcher before repacking.
Reverse-engineered from DNA-Android (fspatch module) via IDA Pro.
"""
import os
from typing import Dict, List, Tuple

ESCAPE_SYMBOLS = r"\^$.|?*+(){}[]"


def scanfs(file_path: str) -> Dict[str, List[str]]:
    fsconfig: Dict[str, List[str]] = {}
    if not os.path.isfile(file_path):
        return fsconfig
    with open(file_path, "r", encoding="utf-8", errors="ignore") as fsfile:
        for line in fsfile.readlines():
            line = line.strip()
            if not line:
                continue
            parts = line.split(" ")
            if len(parts) < 4:
                continue
            filepath = parts[0]
            uid, gid, mode = parts[1], parts[2], parts[3]
            if len(parts) > 4:
                extra = " ".join(parts[4:])
                fsconfig[filepath] = [uid, gid, mode, extra]
            else:
                fsconfig[filepath] = [uid, gid, mode]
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


def fspatch(dirpath: str, fsconfig_path: str) -> int:
    """
    Synchronize fs_config with actual files in dirpath.
    Returns total entry count.
    """
    dirpath = os.path.abspath(dirpath)
    origfs = scanfs(fsconfig_path)
    allfiles = scanfsdir(dirpath)
    newfs: Dict[str, List[str]] = {}
    parent_dir = os.path.dirname(dirpath)

    for entry in allfiles:
        if entry in origfs:
            newfs[entry] = origfs[entry]
        elif (entry + "/") in origfs:
            newfs[entry] = origfs[entry + "/"]
        elif entry == "/":
            newfs[entry] = ["0", "0", "0755"]
        else:
            full_path = os.path.join(parent_dir, entry)
            if os.path.isdir(full_path) or entry.endswith("/lost+found"):
                newfs[entry] = ["0", "0", "0755"]
            elif os.path.islink(full_path):
                target = os.readlink(full_path)
                newfs[entry] = ["0", "0", "0777", target]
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
    with open(file_path, "r", encoding="utf-8", errors="ignore") as fh:
        for line in fh.readlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split()
            if len(parts) >= 2:
                context[parts[0]] = parts[1]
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
    default_ctx = (
        "u:object_r:vendor_file:s0"
        if name in ("vendor", "odm", "vendor_dlkm", "odm_dlkm")
        else "u:object_r:system_file:s0"
    )
    # Pick root context from existing file_contexts if available
    root_ctx = origctx.get(f"/{name}", origctx.get("/", default_ctx)) or default_ctx

    new_contexts: Dict[str, str] = {}
    for raw_path in scanfiledir(dirpath):
        escaped = _escape_context_path(raw_path)
        selinux = origctx.get(escaped) or origctx.get(raw_path)
        if not selinux:
            selinux = root_ctx if raw_path in ("/", f"/{name}", f"/{name}/", f"/{name}/lost+found") else default_ctx
        new_contexts[escaped] = selinux

    if for_f2fs:
        # sload.f2fs looks up wildcard /<name>(/.*)? for root & mountpoint fallback
        new_contexts[f"/{name}(/.*)?"] = root_ctx

    os.makedirs(os.path.dirname(os.path.abspath(contexts_path)), exist_ok=True)
    with open(contexts_path, "w", encoding="utf-8", newline="\n") as f:
        for k in sorted(new_contexts.keys()):
            f.write(f"{k} {new_contexts[k]}\n")
    return len(new_contexts)
