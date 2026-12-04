#!/usr/bin/env python3
"""
DNA-desktop MCP Server (Model Context Protocol over stdio, JSON-RPC 2.0).
Zero external dependencies — runs with system Python 3 standard library only.

Features:
- Supports standard newline-delimited JSON-RPC AND optional Content-Length framing
- Never crashes on malformed/invalid requests (returns proper JSON-RPC error codes)
- Strict type coercion (no Python bool("false") == True footguns)
- Strict ~/DNA path sandbox + symlink escape protection + ZIP/TAR-Slip protection
- Atomic text writes with optional .bak backup matching ~/.DNA/settings.json
- 27 ROM & project tools + 3 live resources
"""
from __future__ import annotations

import fnmatch
import json
import ntpath
import os
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import zipfile
from datetime import datetime
from typing import Any, Callable, Dict, List, Optional, Tuple

SERVER_NAME = "DNA"
SERVER_VERSION = "1.0.0"
SUPPORTED_PROTOCOLS = ("2025-03-26", "2024-11-05", "2024-10-07")

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
APP_DIR = os.path.dirname(SCRIPT_DIR)
sys.path.insert(0, os.path.join(APP_DIR, "engine"))
from rom_links import copy_host_link, create_link, read_link

_home = os.environ.get("DNA_HOME", "")
HOME_DIR = os.path.abspath(_home) if os.path.isabs(_home) else os.path.expanduser("~")
DNA_ROOT = os.path.abspath(os.path.join(HOME_DIR, "DNA"))
CONFIG_DIR = os.path.abspath(os.path.join(HOME_DIR, ".DNA"))
SETTINGS_FILE = os.path.join(CONFIG_DIR, "settings.json")
PLUGINS_DIR = os.path.join(CONFIG_DIR, "plugins")

DEFAULT_SETTINGS: Dict[str, Any] = {
    "Theme": "Dark",
    "Language": "zh-CN",
    "TerminalFontSize": 12.0,
    "DefaultBrLevel": 3,
    "DefaultErofsMode": "lz4hc",
    "DefaultErofsLevel": 8,
    "DefaultZstdLevel": 3,
    "DefaultSuperGroup": "qti_dynamic_partitions",
    "DefaultSuperSizeGb": 8.5,
    "Ext4SparePercent": 1,
    "CreateTextBackup": True,
}

MAX_OUTPUT_CHARS = 32000
_USE_CONTENT_LENGTH_OUT = False


# =============================================================================
# Strict Type Coercion & Validation Helpers
# =============================================================================

def _as_bool(val: Any, default: bool = False, field: str = "boolean") -> bool:
    if val is None:
        return default
    if isinstance(val, bool):
        return val
    if isinstance(val, (int, float)) and val in (0, 1):
        return bool(val)
    if isinstance(val, str):
        low = val.strip().lower()
        if low in ("true", "1", "yes", "on"):
            return True
        if low in ("false", "0", "no", "off"):
            return False
    raise ValueError(f"Invalid boolean value for '{field}': {val!r}")


def _as_int(val: Any, default: int, min_val: Optional[int] = None, max_val: Optional[int] = None, field: str = "integer") -> int:
    if val is None:
        out = default
    elif isinstance(val, bool):
        raise ValueError(f"Expected integer for '{field}', got boolean")
    else:
        try:
            out = int(val)
        except (TypeError, ValueError) as exc:
            raise ValueError(f"Invalid integer for '{field}': {val!r}") from exc
    if min_val is not None:
        out = max(min_val, out)
    if max_val is not None:
        out = min(max_val, out)
    return out


def _as_float(val: Any, default: float, min_val: Optional[float] = None, max_val: Optional[float] = None, field: str = "number") -> float:
    if val is None:
        out = default
    elif isinstance(val, bool):
        raise ValueError(f"Expected number for '{field}', got boolean")
    else:
        try:
            out = float(val)
        except (TypeError, ValueError) as exc:
            raise ValueError(f"Invalid number for '{field}': {val!r}") from exc
    if min_val is not None:
        out = max(min_val, out)
    if max_val is not None:
        out = min(max_val, out)
    return out


def _as_str_list(val: Any, field: str = "items") -> List[str]:
    if val is None:
        return []
    if isinstance(val, str):
        return [x.strip() for x in val.split(",") if x.strip()]
    if isinstance(val, list):
        out: List[str] = []
        for x in val:
            s = str(x).strip()
            if s:
                out.append(s)
        return out
    raise ValueError(f"Expected list of strings for '{field}'")


def _raise_val(msg: str) -> Any:
    raise ValueError(msg)


# =============================================================================
# Environment, Settings & Sandbox Helpers
# =============================================================================

def _within(root: str, path: str) -> bool:
    try:
        return os.path.normcase(os.path.commonpath([root, path])) == os.path.normcase(root)
    except ValueError:  # Different drive or share.
        return False


def _is_junction(path: str) -> bool:
    return os.name == "nt" and os.path.isjunction(path)


def _link(path: str) -> bool:
    return os.path.lexists(path) and (_is_junction(path) or read_link(path) is not None)


def _invalid_relative(path: str) -> bool:
    parts = path.replace("\\", "/").split("/")
    return (bool(ntpath.splitdrive(path)[0]) or path.startswith(("/", "\\"))
            or ".." in parts or (os.name == "nt" and any(os.path.isreserved(p) for p in parts if p not in ("", "."))))


def _refresh_project_root() -> None:
    """Pin the GUI-selected workspace for one synchronous MCP request."""
    global DNA_ROOT
    base = HOME_DIR
    try:
        with open(SETTINGS_FILE, encoding="utf-8-sig") as f:
            selected = json.load(f).get("ProjectBaseDirectory")
        if selected:
            if not isinstance(selected, str) or not os.path.isabs(selected):
                raise ValueError("Invalid configured project base directory")
            base = selected
    except FileNotFoundError:
        pass
    root = os.path.abspath(os.path.join(base, "DNA"))
    if _link(root) or _within(os.path.realpath(CONFIG_DIR), os.path.realpath(root)):
        raise ValueError("Unsafe configured project directory")
    DNA_ROOT = root


def _ensure_dirs() -> None:
    os.makedirs(DNA_ROOT, exist_ok=True)
    os.makedirs(CONFIG_DIR, exist_ok=True)
    os.makedirs(PLUGINS_DIR, exist_ok=True)


def resolve_engine() -> str:
    candidates = [
        os.environ.get("DNA_ENGINE", ""),
        os.path.abspath(os.path.join(SCRIPT_DIR, "..", "engine", "dna_cli.py")),
    ]
    for c in candidates:
        if c and os.path.isfile(c):
            return c
    raise FileNotFoundError("Cannot locate DNA core engine (dna_cli.py)")


def resolve_tools_dir() -> str:
    candidates = [
        os.environ.get("DNA_TOOLS_DIR", ""),
        os.path.join(APP_DIR, "tools-windows") if os.name == "nt" else "",
        os.path.abspath(os.path.join(SCRIPT_DIR, "..", "tools")),
    ]
    for c in candidates:
        if c and os.path.isdir(c) and (os.name != "nt" or os.path.isfile(os.path.join(c, "lpmake.exe"))):
            return c
    return os.path.join(APP_DIR, "tools-windows" if os.name == "nt" else "tools")


def load_settings() -> Dict[str, Any]:
    _ensure_dirs()
    merged = dict(DEFAULT_SETTINGS)
    if os.path.isfile(SETTINGS_FILE):
        try:
            with open(SETTINGS_FILE, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                merged.update(data)
        except Exception:
            pass
    merged["Ext4SparePercent"] = _as_int(merged.get("Ext4SparePercent"), 1, 1, 10, "Ext4SparePercent")
    return merged


def save_settings(settings: Dict[str, Any]) -> Dict[str, Any]:
    _ensure_dirs()
    settings["Ext4SparePercent"] = _as_int(settings.get("Ext4SparePercent"), 1, 1, 10, "Ext4SparePercent")
    tmp = f"{SETTINGS_FILE}.{os.getpid()}.tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(settings, f, ensure_ascii=False, indent=2)
    os.replace(tmp, SETTINGS_FILE)
    return settings


def _is_inside_dna(target_path: str, follow_final_symlink: bool = True) -> bool:
    root_abs = os.path.abspath(DNA_ROOT)
    root_real = os.path.realpath(DNA_ROOT)
    abs_target = os.path.abspath(target_path)
    try:
        if not _within(root_abs, abs_target):
            return False
        if follow_final_symlink:
            real_target = os.path.realpath(abs_target)
            return _within(root_real, real_target)
        parent_real = os.path.realpath(os.path.dirname(abs_target))
        return _within(root_real, parent_real)
    except ValueError:
        return False


def resolve_dna_path(path_arg: str, follow_final_symlink: bool = True) -> str:
    _ensure_dirs()
    raw = (path_arg or "").strip()
    if not raw or raw in (".", "~", "~/DNA", "~/DNA/"):
        return DNA_ROOT
    if raw.startswith("~/"):
        raw = os.path.expanduser(raw)
    if os.name == "nt":
        drive, tail = ntpath.splitdrive(raw)
        if ((drive and not os.path.isabs(raw)) or drive.startswith(("\\\\.\\", "\\\\?\\")) or
                any(os.path.isreserved(p) for p in tail.replace("\\", "/").split("/") if p not in ("", ".", ".."))):
            raise ValueError(f"Invalid Windows path: {raw}")
    if not os.path.isabs(raw):
        raw = os.path.join(DNA_ROOT, raw)
    abs_p = os.path.abspath(raw)
    if not _is_inside_dna(abs_p, follow_final_symlink=follow_final_symlink):
        raise PermissionError(f"Path escapes ~/DNA sandbox: {path_arg}")
    if os.name == "nt" and follow_final_symlink and os.path.lexists(abs_p) and not _is_junction(abs_p):
        visited = set()
        while os.path.lexists(abs_p) and not os.path.islink(abs_p):
            target = read_link(abs_p)
            if target is None:
                break
            if abs_p in visited:
                raise ValueError("Circular Android link")
            visited.add(abs_p)
            abs_p = os.path.abspath(os.path.join(os.path.dirname(abs_p), target))
            if not _is_inside_dna(abs_p):
                raise PermissionError(f"Link target escapes ~/DNA sandbox: {path_arg}")
    return abs_p


def resolve_project(project: str) -> Tuple[str, str]:
    """Return (project_name, project_abs_path) for an existing ~/DNA/DNA_* project."""
    _ensure_dirs()
    raw = (project or "").strip().rstrip("/")
    if not raw:
        raise ValueError("project is required")
    if os.path.isabs(raw) or raw.startswith("~/"):
        p = resolve_dna_path(raw)
        name = os.path.basename(p)
        if os.path.normcase(os.path.dirname(p)) != os.path.normcase(DNA_ROOT) or not name.startswith("DNA_"):
            raise ValueError(f"Project must be a direct DNA_* folder inside ~/DNA: {project}")
    else:
        name = raw if raw.startswith("DNA_") else f"DNA_{raw}"
        if "/" in name or "\\" in name or ".." in name:
            raise ValueError(f"Invalid project name: {project}")
        p = resolve_dna_path(os.path.join(DNA_ROOT, name))
    if not os.path.isdir(p):
        raise FileNotFoundError(f"Project not found: {p}")
    return name, p


def run_dna_cli(args: List[str], timeout_sec: int = 1800) -> Tuple[int, str, str, str]:
    engine = resolve_engine()
    tools_dir = resolve_tools_dir()
    env = os.environ.copy()
    env["DNA_TOOLS_DIR"] = tools_dir
    env["PATH"] = tools_dir + os.pathsep + env.get('PATH', '')
    env["PYTHONUTF8"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"
    env["PYTHONUNBUFFERED"] = "1"
    cmd = [sys.executable, "-u", engine] + args
    proc = subprocess.run(
        cmd,
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout_sec,
    )
    return proc.returncode, proc.stdout, proc.stderr, " ".join(cmd)


def _truncate(text: str, limit: int = MAX_OUTPUT_CHARS) -> str:
    if len(text) <= limit:
        return text
    half = limit // 2
    return text[:half] + f"\n... [truncated {len(text) - limit} chars] ...\n" + text[-half:]


def _format_cli_result(rc: int, stdout: str, stderr: str, cmd_str: str) -> Dict[str, Any]:
    return {
        "exit_code": rc,
        "command": cmd_str,
        "stdout": _truncate(stdout.strip()),
        "stderr": _truncate(stderr.strip()),
    }


def _safe_rmtree(path: str) -> None:
    if not os.path.lexists(path):
        return
    if _is_junction(path):
        os.rmdir(path)
        return
    if os.path.islink(path) or not os.path.isdir(path):
        if os.name == "nt" and not os.path.islink(path):
            os.chmod(path, stat.S_IWRITE)
        os.unlink(path)
        return
    for root, dirs, files in os.walk(path):
        dirs[:] = [d for d in dirs if not _link(os.path.join(root, d))]
        try:
            os.chmod(root, 0o755)
        except OSError:
            pass
        for d in dirs:
            dp = os.path.join(root, d)
            if not os.path.islink(dp):
                try:
                    os.chmod(dp, 0o755)
                except OSError:
                    pass
        for fn in files:
            fp = os.path.join(root, fn)
            if not _link(fp):
                try:
                    os.chmod(fp, 0o644)
                except OSError:
                    pass
    shutil.rmtree(path)


def _atomic_write_text(fp: str, content: str, create_backup: bool) -> Optional[str]:
    if _link(fp):
        raise PermissionError(f"Refusing to overwrite symlink directly: {fp}")
    if os.path.isdir(fp):
        raise IsADirectoryError(f"Target path is a directory: {fp}")
    os.makedirs(os.path.dirname(fp), exist_ok=True)
    backup_path = None
    if create_backup and os.path.isfile(fp):
        backup_path = fp + ".bak"
        if _link(backup_path):
            raise PermissionError(f"Refusing to overwrite a linked backup: {backup_path}")
        shutil.copy2(fp, backup_path)
    tmp = f"{fp}.{os.getpid()}.dna_mcp.tmp"
    try:
        with open(tmp, "w", encoding="utf-8", newline="") as f:
            f.write(content)
        if os.path.isfile(fp):
            try:
                shutil.copymode(fp, tmp)
            except OSError:
                pass
        os.replace(tmp, fp)
    finally:
        if os.path.exists(tmp):
            try:
                os.remove(tmp)
            except OSError:
                pass
    return backup_path


def _unique_keep_both_path(dst: str) -> str:
    parent = os.path.dirname(dst)
    name = os.path.basename(dst)
    if os.path.isdir(dst) or "." not in name or name.startswith("."):
        stem, ext = name, ""
    else:
        stem, ext = os.path.splitext(name)
    idx = 1
    while True:
        cand = os.path.join(parent, f"{stem} ({idx}){ext}")
        if not os.path.lexists(cand):
            return cand
        idx += 1


# =============================================================================
# Tool Implementations (27 Tools)
# =============================================================================

def tool_list_projects(_args: Dict[str, Any]) -> Any:
    _ensure_dirs()
    projects = []
    for name in sorted(os.listdir(DNA_ROOT)):
        if not name.startswith("DNA_"):
            continue
        full = os.path.join(DNA_ROOT, name)
        if not os.path.isdir(full) or _link(full):
            continue

        def _count(sub: str, skip_config: bool = False) -> int:
            d = os.path.join(full, sub)
            if not os.path.isdir(d):
                return 0
            entries = os.listdir(d)
            if skip_config:
                entries = [e for e in entries if e not in ("config", ".git")]
            return len(entries)

        st = os.stat(full)
        projects.append({
            "name": name,
            "path": full,
            "input_count": _count("input"),
            "decomp_count": _count("decomp", skip_config=True),
            "out_count": _count("out"),
            "modified": datetime.fromtimestamp(st.st_mtime).strftime("%Y-%m-%d %H:%M:%S"),
        })
    return {"projects_root": DNA_ROOT, "count": len(projects), "projects": projects}


def tool_create_project(args: Dict[str, Any]) -> Any:
    _ensure_dirs()
    raw = str(args.get("name", "")).strip()
    if not raw:
        raise ValueError("Project name cannot be empty")
    if not re.match(r"^[A-Za-z0-9._-]+$", raw):
        raise ValueError("Project name may only contain letters, digits, '.', '_', '-'")
    proj_name = raw if raw.startswith("DNA_") else f"DNA_{raw}"
    proj_path = resolve_dna_path(os.path.join(DNA_ROOT, proj_name))
    if os.path.lexists(proj_path):
        raise FileExistsError(f"Project already exists (duplicates not allowed): {proj_name}")
    os.makedirs(os.path.join(proj_path, "input"), exist_ok=True)
    os.makedirs(os.path.join(proj_path, "decomp", "config"), exist_ok=True)
    os.makedirs(os.path.join(proj_path, "out"), exist_ok=True)
    return {"created": True, "name": proj_name, "path": proj_path}


def tool_delete_project(args: Dict[str, Any]) -> Any:
    if _as_bool(args.get("confirm"), False, "confirm") is not True:
        raise ValueError("Refusing to delete project without confirm=true")
    name, proj_path = resolve_project(str(args.get("project", "")))
    if proj_path == DNA_ROOT:
        raise PermissionError("Cannot delete ~/DNA root")
    _safe_rmtree(proj_path)
    return {"deleted": True, "name": name, "path": proj_path}


def tool_scan_project(args: Dict[str, Any]) -> Any:
    name, proj_path = resolve_project(str(args.get("project", "")))
    kind = str(args.get("kind", "img")).strip()
    valid_kinds = {
        "dir", "br", "dat", "img",
        "logical_in", "logical_out", "simg_in", "simg_out",
        "super", "zst_img", "out_zst_img", "split_sparse",
    }
    if kind not in valid_kinds:
        raise ValueError(f"Unsupported scan kind '{kind}'. Valid: {sorted(valid_kinds)}")
    rc, out, err, _ = run_dna_cli(["scan", proj_path, kind], timeout_sec=120)
    if rc != 0:
        raise RuntimeError(f"scan failed (rc={rc}): {err or out}")
    items = json.loads(out.strip() or "[]")
    return {"project": name, "kind": kind, "count": len(items), "items": items}


def tool_get_settings(_args: Dict[str, Any]) -> Any:
    return {"settings_file": SETTINGS_FILE, "settings": load_settings()}


def tool_update_settings(args: Dict[str, Any]) -> Any:
    current = load_settings()
    allowed: Dict[str, Callable[[Any], Any]] = {
        "Theme": lambda v: str(v) if str(v) in ("Dark", "Light", "System") else _raise_val("Theme must be Dark/Light/System"),
        "Language": lambda v: str(v) if str(v) in ("zh-CN", "en-US") else _raise_val("Language must be zh-CN/en-US"),
        "TerminalFontSize": lambda v: _as_float(v, 12.0, 10.0, 20.0, "TerminalFontSize"),
        "DefaultBrLevel": lambda v: _as_int(v, 3, 1, 7, "DefaultBrLevel"),
        "DefaultErofsMode": lambda v: str(v) if str(v) in ("lz4hc", "lz4", "lzma") else _raise_val("Invalid DefaultErofsMode"),
        "DefaultErofsLevel": lambda v: _as_int(v, 8, 0, 9, "DefaultErofsLevel"),
        "DefaultZstdLevel": lambda v: _as_int(v, 3, 0, 19, "DefaultZstdLevel"),
        "DefaultSuperGroup": lambda v: str(v).strip() or "qti_dynamic_partitions",
        "DefaultSuperSizeGb": lambda v: round(_as_float(v, 8.5, 0.1, 64.0, "DefaultSuperSizeGb"), 2),
        "Ext4SparePercent": lambda v: _as_int(v, 1, 1, 10, "Ext4SparePercent"),
        "CreateTextBackup": lambda v: _as_bool(v, True, "CreateTextBackup"),
    }
    updated_keys = []
    for k, validator in allowed.items():
        if k in args and args[k] is not None:
            current[k] = validator(args[k])
            updated_keys.append(k)
    saved = save_settings(current)
    return {"updated_keys": updated_keys, "settings": saved}


def tool_get_image_type(args: Dict[str, Any]) -> Any:
    raw = str(args.get("image_path", "")).strip()
    if not raw:
        raise ValueError("image_path is required")
    img_path = os.path.expanduser(raw)
    if not os.path.isabs(img_path):
        cand = os.path.join(DNA_ROOT, img_path)
        if os.path.isfile(cand):
            img_path = cand
    if not os.path.isfile(img_path):
        raise FileNotFoundError(f"Image file not found: {img_path}")
    rc, out, err, _ = run_dna_cli(["gettype", img_path], timeout_sec=60)
    if rc != 0:
        raise RuntimeError(f"gettype failed: {err or out}")
    return {
        "image_path": os.path.abspath(img_path),
        "type": out.strip(),
        "size_bytes": os.path.getsize(img_path),
    }


def tool_list_payload(args: Dict[str, Any]) -> Any:
    source = str(args.get("source", "")).strip()
    if not source:
        raise ValueError("source (local path or HTTP/HTTPS URL) is required")
    if not source.startswith(("http://", "https://")):
        source = os.path.expanduser(source)
        if not os.path.isfile(source):
            raise FileNotFoundError(f"Local payload source not found: {source}")
    rc, out, err, _ = run_dna_cli(["payload-list", source], timeout_sec=120)
    if rc != 0:
        raise RuntimeError(f"payload-list failed: {err or out}")
    parts = json.loads(out.strip() or "[]")
    return {"source": source, "count": len(parts), "partitions": parts}


def tool_extract_payload(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    source = str(args.get("source", "")).strip()
    if not source:
        raise ValueError("source is required")
    if not source.startswith(("http://", "https://")):
        source = os.path.expanduser(source)
        if not os.path.isfile(source):
            raise FileNotFoundError(f"Local payload source not found: {source}")
    partitions = _as_str_list(args.get("partitions"), "partitions")
    auto_unpack = 1 if _as_bool(args.get("auto_unpack"), False, "auto_unpack") else 0
    cli = ["payload-extract", source, "--project", proj_path, "--auto", str(auto_unpack)]
    if partitions:
        cli += ["--partitions", ",".join(partitions)]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_list_super(args: Dict[str, Any]) -> Any:
    file_arg = str(args.get("file", "super.img")).strip() or "super.img"
    project = args.get("project")
    expanded = os.path.expanduser(file_arg)
    if project and not os.path.isabs(expanded):
        _, proj_path = resolve_project(str(project))
        file_path = os.path.join(proj_path, "input", expanded)
    else:
        file_path = expanded
    if not os.path.isfile(file_path):
        raise FileNotFoundError(f"super image not found: {file_path}")
    rc, out, err, _ = run_dna_cli(["lpunpack-list", file_path], timeout_sec=120)
    if rc != 0:
        raise RuntimeError(f"lpunpack-list failed: {err or out}")
    parts = json.loads(out.strip() or "[]")
    return {"file": os.path.abspath(file_path), "count": len(parts), "partitions": parts}


def tool_extract_super(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    file_arg = os.path.expanduser(str(args.get("file", "super.img")).strip() or "super.img")
    partitions = _as_str_list(args.get("partitions"), "partitions")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    auto_unpack = 1 if _as_bool(args.get("auto_unpack"), False, "auto_unpack") else 0
    cli = [
        "lpunpack", file_arg,
        "--project", proj_path,
        "--delete", str(delete_src),
        "--auto", str(auto_unpack),
    ]
    if partitions:
        cli += ["--partitions", ",".join(partitions)]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_extract_image(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    files = [os.path.expanduser(f) for f in _as_str_list(args.get("files"), "files")]
    if not files:
        raise ValueError("files list must not be empty")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    cli = ["extract", ",".join(files), "--project", proj_path, "--delete", str(delete_src)]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_repack(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    dirs = _as_str_list(args.get("dirs"), "dirs")
    if not dirs:
        raise ValueError("dirs list (unpacked partition names in decomp/) must not be empty")
    s = load_settings()
    fs_type = str(args.get("fs", "ext4")).strip().lower()
    if fs_type not in ("ext4", "erofs", "f2fs"):
        raise ValueError("fs must be one of: ext4, erofs, f2fs")
    out_type = str(args.get("out_type", "img")).strip().lower()
    if out_type not in ("img", "dat", "br"):
        raise ValueError("out_type must be one of: img, dat, br")
    rw_mode = 1 if _as_bool(args.get("read_write"), True, "read_write") else 0
    auto_size = 1 if _as_bool(args.get("auto_size"), True, "auto_size") else 0
    sparse_fmt = 1 if (out_type == "img" and _as_bool(args.get("sparse_format"), False, "sparse_format")) else 0
    br_level = _as_int(args.get("br_level"), int(s["DefaultBrLevel"]), 1, 7, "br_level")
    erofs_mode = str(args.get("erofs_mode", s["DefaultErofsMode"])).strip().lower()
    if erofs_mode not in ("lz4hc", "lz4", "lzma"):
        raise ValueError("erofs_mode must be one of: lz4hc, lz4, lzma")
    erofs_level = _as_int(args.get("erofs_level"), int(s["DefaultErofsLevel"]), 0, 9, "erofs_level")
    f2fs_compress = 1 if _as_bool(args.get("f2fs_compress"), True, "f2fs_compress") else 0
    compress_ext4 = 1 if _as_bool(args.get("compress_ext4"), False, "compress_ext4") else 0
    spare_percent = _as_int(args.get("spare_percent"), int(s["Ext4SparePercent"]), 1, 10, "spare_percent")
    cli = [
        "repack", ",".join(dirs),
        "--project", proj_path,
        "--fs", fs_type,
        "--out-type", out_type,
        "--read", str(rw_mode),
        "--auto-size", str(auto_size),
        "--format", str(sparse_fmt),
        "--br-level", str(br_level),
        "--erofs-mode", erofs_mode,
        "--erofs-level", str(erofs_level),
        "--f2fs-compress", str(f2fs_compress),
        "--compress-ext4", str(compress_ext4),
        "--spare-percent", str(spare_percent),
    ]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_make_super(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    images = _as_str_list(args.get("images"), "images")
    if not images:
        raise ValueError("images list must not be empty")
    s = load_settings()
    super_type = str(args.get("super_type", "VAB")).strip().upper()
    if super_type not in ("VAB", "AB", "A"):
        raise ValueError("super_type must be VAB, AB, or A")
    sparse_fmt = 1 if _as_bool(args.get("sparse_format"), True, "sparse_format") else 0
    super_size = _as_float(args.get("super_size_gb"), float(s["DefaultSuperSizeGb"]), 0.05, 128.0, "super_size_gb")
    super_group = str(args.get("super_group", s["DefaultSuperGroup"])).strip() or "qti_dynamic_partitions"
    source_dir = str(args.get("source_dir", "input")).strip().lower()
    if source_dir not in ("input", "out"):
        raise ValueError("source_dir must be 'input' or 'out'")
    cli = [
        "lpmake", ",".join(images),
        "--project", proj_path,
        "--type", super_type,
        "--format", str(sparse_fmt),
        "--super-size", str(super_size),
        "--super-group", super_group,
        "--source-dir", source_dir,
    ]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_convert_img_simg(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    files = _as_str_list(args.get("files"), "files")
    if not files:
        raise ValueError("files list must not be empty")
    source_dir = str(args.get("source_dir", "input")).strip().lower()
    if source_dir not in ("input", "out"):
        raise ValueError("source_dir must be 'input' or 'out'")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    cli = [
        "img-simg", ",".join(files),
        "--project", proj_path,
        "--delete", str(delete_src),
        "--source-dir", source_dir,
    ]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_convert_img_dat_br(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    files = _as_str_list(args.get("files"), "files")
    if not files:
        raise ValueError("files list must not be empty")
    s = load_settings()
    out_type = str(args.get("out_type", "dat")).strip().lower()
    if out_type not in ("dat", "br"):
        raise ValueError("out_type must be 'dat' or 'br'")
    br_level = _as_int(args.get("br_level"), int(s["DefaultBrLevel"]), 1, 7, "br_level")
    source_dir = str(args.get("source_dir", "input")).strip().lower()
    if source_dir not in ("input", "out"):
        raise ValueError("source_dir must be 'input' or 'out'")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    cli = [
        "img-dat-br", ",".join(files),
        "--project", proj_path,
        "--type", out_type,
        "--br-level", str(br_level),
        "--delete", str(delete_src),
        "--source-dir", source_dir,
    ]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_convert_zst_img(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    files = _as_str_list(args.get("files"), "files")
    if not files:
        raise ValueError("files list must not be empty")
    s = load_settings()
    level = _as_int(args.get("level"), int(s["DefaultZstdLevel"]), 0, 19, "level")
    source_dir = str(args.get("source_dir", "input")).strip().lower()
    if source_dir not in ("input", "out"):
        raise ValueError("source_dir must be 'input' or 'out'")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    cli = [
        "zst-img", ",".join(files),
        "--project", proj_path,
        "--level", str(level),
        "--delete", str(delete_src),
        "--source-dir", source_dir,
    ]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_merge_sparse(args: Dict[str, Any]) -> Any:
    _name, proj_path = resolve_project(str(args.get("project", "")))
    prefixes = _as_str_list(args.get("prefixes"), "prefixes")
    if not prefixes:
        raise ValueError("prefixes list must not be empty")
    delete_src = 1 if _as_bool(args.get("delete_source"), False, "delete_source") else 0
    cli = ["merge-sparse", ",".join(prefixes), "--project", proj_path, "--delete", str(delete_src)]
    rc, out, err, cmd_str = run_dna_cli(cli, timeout_sec=3600)
    res = _format_cli_result(rc, out, err, cmd_str)
    if rc != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


def tool_file_list(args: Dict[str, Any]) -> Any:
    target = resolve_dna_path(str(args.get("path", "")))
    if not os.path.isdir(target):
        raise NotADirectoryError(f"Directory not found inside ~/DNA: {target}")
    query = str(args.get("query", "")).strip()
    recursive = _as_bool(args.get("recursive"), False, "recursive")
    limit = _as_int(args.get("limit"), 200, 1, 500, "limit")

    def _matches(fname: str) -> bool:
        if not query:
            return True
        if any(ch in query for ch in ("*", "?", "[")):
            return fnmatch.fnmatch(fname.lower(), query.lower())
        return query.lower() in fname.lower()

    results = []
    truncated = False
    if recursive:
        for root, dirs, files in os.walk(target, followlinks=False):
            entries = sorted(dirs) + sorted(files)
            dirs[:] = [d for d in dirs if not _link(os.path.join(root, d))]
            for name in entries:
                if not _matches(name):
                    continue
                fp = os.path.join(root, name)
                is_link = _link(fp)
                is_dir = os.path.isdir(fp) and not is_link
                size = 0
                if not is_dir and not is_link:
                    try:
                        size = os.path.getsize(fp)
                    except OSError:
                        pass
                results.append({
                    "name": name,
                    "rel_path": os.path.relpath(fp, target),
                    "path": fp,
                    "kind": "symlink" if is_link else ("dir" if is_dir else "file"),
                    "size_bytes": size,
                    "link_target": (os.readlink(fp) if _is_junction(fp) else read_link(fp)) if is_link else None,
                })
                if len(results) >= limit:
                    truncated = True
                    break
            if truncated:
                break
    else:
        for name in sorted(os.listdir(target)):
            if not _matches(name):
                continue
            fp = os.path.join(target, name)
            is_link = _link(fp)
            is_dir = os.path.isdir(fp) and not is_link
            size = 0
            if not is_dir and not is_link:
                try:
                    size = os.path.getsize(fp)
                except OSError:
                    pass
            results.append({
                "name": name,
                "path": fp,
                "kind": "symlink" if is_link else ("dir" if is_dir else "file"),
                "size_bytes": size,
                "link_target": (os.readlink(fp) if _is_junction(fp) else read_link(fp)) if is_link else None,
            })
            if len(results) >= limit:
                truncated = True
                break
    return {"directory": target, "count": len(results), "truncated": truncated, "entries": results}


def tool_file_read_text(args: Dict[str, Any]) -> Any:
    fp = resolve_dna_path(str(args.get("path", "")))
    if not os.path.isfile(fp):
        raise FileNotFoundError(f"File not found inside ~/DNA: {fp}")
    max_bytes = _as_int(args.get("max_bytes"), 512 * 1024, 1024, 2 * 1024 * 1024, "max_bytes")
    size = os.path.getsize(fp)
    with open(fp, "rb") as f:
        raw = f.read(max_bytes)
    if b"\x00" in raw[:4096]:
        raise ValueError(
            f"File appears to be binary (contains NUL bytes): {fp} ({size} bytes). "
            "Use dna_get_image_type or dna_archive_inspect instead."
        )
    text = raw.decode("utf-8", errors="replace")
    lines = text.splitlines(keepends=True)
    total_lines = len(lines)
    start_line = args.get("start_line")
    end_line = args.get("end_line")
    if start_line is not None or end_line is not None:
        s_idx = _as_int(start_line, 1, 1, max(total_lines, 1), "start_line") - 1
        e_idx = _as_int(end_line, total_lines, 1, max(total_lines, 1), "end_line")
        content = "".join(lines[s_idx:e_idx])
    else:
        content = text
    return {
        "path": fp,
        "size_bytes": size,
        "total_lines": total_lines,
        "truncated": size > max_bytes,
        "content": content,
    }


def tool_file_write_text(args: Dict[str, Any]) -> Any:
    fp = resolve_dna_path(str(args.get("path", "")), follow_final_symlink=False)
    if fp == DNA_ROOT:
        raise ValueError("Cannot write to ~/DNA root directory")
    content = args.get("content")
    if content is None:
        raise ValueError("content is required")
    s = load_settings()
    create_bak = _as_bool(args.get("create_backup"), bool(s.get("CreateTextBackup", True)), "create_backup")
    backup_path = _atomic_write_text(fp, str(content), create_bak)
    return {
        "written": True,
        "path": fp,
        "bytes": os.path.getsize(fp),
        "backup_path": backup_path,
    }


def tool_file_edit_text(args: Dict[str, Any]) -> Any:
    fp = resolve_dna_path(str(args.get("path", "")), follow_final_symlink=False)
    if _link(fp):
        raise PermissionError(f"Refusing to edit symlink directly: {fp}")
    if not os.path.isfile(fp):
        raise FileNotFoundError(f"File not found inside ~/DNA: {fp}")
    target = args.get("target")
    replacement = args.get("replacement")
    if target is None or str(target) == "":
        raise ValueError("target string must be non-empty")
    if replacement is None:
        raise ValueError("replacement string is required (use empty string '' to delete)")
    target_str = str(target)
    repl_str = str(replacement)
    replace_all = _as_bool(args.get("replace_all"), False, "replace_all")

    with open(fp, "rb") as f:
        raw = f.read()
    if b"\x00" in raw[:4096]:
        raise ValueError(f"Refusing to edit binary file: {fp}")
    text = raw.decode("utf-8", errors="replace")
    occurrences = text.count(target_str)
    if occurrences == 0:
        raise ValueError(f"target text not found in {fp}")
    if replace_all:
        new_text = text.replace(target_str, repl_str)
        replaced = occurrences
    else:
        new_text = text.replace(target_str, repl_str, 1)
        replaced = 1

    s = load_settings()
    create_bak = _as_bool(args.get("create_backup"), bool(s.get("CreateTextBackup", True)), "create_backup")
    backup_path = _atomic_write_text(fp, new_text, create_bak)
    return {
        "edited": True,
        "path": fp,
        "occurrences_found": occurrences,
        "replaced_count": replaced,
        "backup_path": backup_path,
    }


def _copy_entry(src: str, dst: str) -> None:
    if os.name == "nt" and (_is_junction(src) or os.path.islink(src)):
        copy_host_link(src, dst)
    elif _link(src):
        create_link(read_link(src), dst)
    elif os.path.isdir(src):
        os.mkdir(dst)
        for item in os.listdir(src):
            _copy_entry(os.path.join(src, item), os.path.join(dst, item))
        shutil.copystat(src, dst)
    else:
        shutil.copy2(src, dst)


def tool_file_manage(args: Dict[str, Any]) -> Any:
    action = str(args.get("action", "")).strip().lower()
    if action not in ("mkdir", "rename", "copy", "move", "symlink", "delete"):
        raise ValueError("action must be one of: mkdir, rename, copy, move, symlink, delete")

    src = resolve_dna_path(str(args.get("path", "")), follow_final_symlink=False)
    if action == "mkdir":
        if src == DNA_ROOT:
            return {"created": True, "path": src}
        os.makedirs(src, exist_ok=True)
        return {"created": True, "path": src}

    if action == "delete":
        if _as_bool(args.get("confirm"), False, "confirm") is not True:
            raise ValueError("Refusing to delete without confirm=true")
        if src == DNA_ROOT:
            raise PermissionError("Cannot delete ~/DNA root")
        if not os.path.lexists(src):
            raise FileNotFoundError(f"Path not found: {src}")
        _safe_rmtree(src)
        return {"deleted": True, "path": src}

    if action == "symlink":
        link_target = str(args.get("target", "")).strip()
        if not link_target:
            raise ValueError("target (symlink target path) is required for action='symlink'")
        if src == DNA_ROOT:
            raise PermissionError("Cannot create symlink at ~/DNA root")
        if os.path.lexists(src):
            raise FileExistsError(f"Link path already exists: {src}")
        os.makedirs(os.path.dirname(src), exist_ok=True)
        create_link(link_target, src)
        return {"created_symlink": True, "path": src, "target": link_target}

    if not os.path.lexists(src):
        raise FileNotFoundError(f"Source path not found: {src}")
    if src == DNA_ROOT:
        raise PermissionError("Cannot move/copy/rename ~/DNA root")

    dst_raw = str(args.get("destination", "")).strip()
    if not dst_raw:
        raise ValueError("destination is required for rename/copy/move")
    if action == "rename" and "/" not in dst_raw and "\\" not in dst_raw:
        dst = resolve_dna_path(os.path.join(os.path.dirname(src), dst_raw), follow_final_symlink=False)
    else:
        dst = resolve_dna_path(dst_raw, follow_final_symlink=False)

    conflict = str(args.get("on_conflict", "error")).strip().lower()
    if conflict not in ("error", "overwrite", "keep_both", "skip"):
        raise ValueError("on_conflict must be one of: error, overwrite, keep_both, skip")

    same_path = os.path.normcase(src) == os.path.normcase(dst)
    if same_path and action == "copy":
        raise ValueError("Source and destination are the same")
    if not same_path and _within(dst, src):
        raise ValueError("Destination contains the source")
    if not same_path and not _link(src) and os.path.isdir(src) and _within(os.path.realpath(src), os.path.realpath(dst)):
        raise ValueError("Destination is inside the source directory")
    if os.path.lexists(dst) and not same_path:
        if conflict == "skip":
            return {"skipped": True, "source": src, "destination": dst}
        if conflict == "error":
            raise FileExistsError(f"Destination already exists: {dst}")
        if conflict == "keep_both":
            dst = _unique_keep_both_path(dst)
        elif conflict == "overwrite":
            _safe_rmtree(dst)

    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if action in ("rename", "move"):
        if same_path or _is_junction(src):
            os.rename(src, dst)
        else:
            shutil.move(src, dst)
        return {"action": action, "source": src, "destination": dst}

    # copy
    _copy_entry(src, dst)
    return {"action": "copy", "source": src, "destination": dst}


def tool_archive_inspect(args: Dict[str, Any]) -> Any:
    fp = resolve_dna_path(str(args.get("path", "")))
    if not os.path.isfile(fp):
        raise FileNotFoundError(f"Archive not found inside ~/DNA: {fp}")
    action = str(args.get("action", "list")).strip().lower()
    query = str(args.get("query", "")).strip().lower()
    entry_name = str(args.get("entry", "")).strip()
    extract_to = args.get("extract_to")

    if zipfile.is_zipfile(fp):
        with zipfile.ZipFile(fp, "r") as zf:
            if action == "list":
                items = []
                for info in zf.infolist():
                    if query and query not in info.filename.lower():
                        continue
                    items.append({
                        "name": info.filename,
                        "size": info.file_size,
                        "compressed_size": info.compress_size,
                        "is_dir": info.is_dir(),
                    })
                    if len(items) >= 500:
                        break
                return {"archive": fp, "format": "zip", "count": len(items), "entries": items}
            if action == "read":
                if not entry_name:
                    raise ValueError("entry is required for action='read'")
                data = zf.read(entry_name)
                if b"\x00" in data[:4096]:
                    raise ValueError(f"Archive entry appears to be binary: {entry_name} ({len(data)} bytes)")
                return {
                    "archive": fp,
                    "entry": entry_name,
                    "size_bytes": len(data),
                    "content": data[:512 * 1024].decode("utf-8", errors="replace"),
                }
            if action == "extract":
                dest = resolve_dna_path(str(extract_to or os.path.dirname(fp)))
                os.makedirs(dest, exist_ok=True)
                infos = [zf.getinfo(entry_name)] if entry_name else zf.infolist()
                extracted = []
                skipped_unsafe = 0
                dest_real = os.path.realpath(dest)
                for info in infos:
                    # Block symlink entries in ZIP archives
                    mode = info.external_attr >> 16
                    if stat.S_ISLNK(mode):
                        skipped_unsafe += 1
                        continue
                    norm = os.path.normpath(info.filename).lstrip("/\\")
                    if not norm or norm == "." or norm.startswith("..") or _invalid_relative(info.filename):
                        skipped_unsafe += 1
                        continue
                    out_p = os.path.abspath(os.path.join(dest_real, norm))
                    try:
                        if not _within(dest_real, os.path.realpath(out_p)) or not _is_inside_dna(out_p, follow_final_symlink=False):
                            skipped_unsafe += 1
                            continue
                    except ValueError:
                        skipped_unsafe += 1
                        continue
                    if info.is_dir():
                        os.makedirs(out_p, exist_ok=True)
                    else:
                        if _link(out_p):
                            skipped_unsafe += 1
                            continue
                        os.makedirs(os.path.dirname(out_p), exist_ok=True)
                        with zf.open(info, "r") as src_f, open(out_p, "wb") as dst_f:
                            shutil.copyfileobj(src_f, dst_f)
                        extracted.append(out_p)
                return {
                    "archive": fp,
                    "extract_to": dest,
                    "extracted_count": len(extracted),
                    "skipped_unsafe": skipped_unsafe,
                }
            raise ValueError("action must be one of: list, read, extract")

    if tarfile.is_tarfile(fp):
        with tarfile.open(fp, "r:*") as tf:
            if action == "list":
                items = []
                for m in tf.getmembers():
                    if query and query not in m.name.lower():
                        continue
                    items.append({"name": m.name, "size": m.size, "is_dir": m.isdir()})
                    if len(items) >= 500:
                        break
                return {"archive": fp, "format": "tar", "count": len(items), "entries": items}
            if action == "read":
                if not entry_name:
                    raise ValueError("entry is required for action='read'")
                fobj = tf.extractfile(entry_name)
                if fobj is None:
                    raise FileNotFoundError(f"Entry not readable: {entry_name}")
                data = fobj.read(512 * 1024)
                if b"\x00" in data[:4096]:
                    raise ValueError(f"Archive entry appears to be binary: {entry_name}")
                return {"archive": fp, "entry": entry_name, "size_bytes": len(data), "content": data.decode("utf-8", errors="replace")}
            if action == "extract":
                dest = resolve_dna_path(str(extract_to or os.path.dirname(fp)))
                os.makedirs(dest, exist_ok=True)
                dest_real = os.path.realpath(dest)
                members = [tf.getmember(entry_name)] if entry_name else tf.getmembers()
                extracted = []
                skipped_unsafe = 0
                for m in members:
                    if not (m.isfile() or m.isdir()):
                        skipped_unsafe += 1
                        continue
                    norm = os.path.normpath(m.name).lstrip("/\\")
                    if not norm or norm == "." or norm.startswith("..") or _invalid_relative(m.name):
                        skipped_unsafe += 1
                        continue
                    out_p = os.path.abspath(os.path.join(dest_real, norm))
                    try:
                        if not _within(dest_real, os.path.realpath(out_p)) or not _is_inside_dna(out_p, follow_final_symlink=False):
                            skipped_unsafe += 1
                            continue
                    except ValueError:
                        skipped_unsafe += 1
                        continue
                    if m.isdir():
                        os.makedirs(out_p, exist_ok=True)
                    else:
                        fobj = tf.extractfile(m)
                        if fobj is None or _link(out_p):
                            skipped_unsafe += 1
                            continue
                        os.makedirs(os.path.dirname(out_p), exist_ok=True)
                        with open(out_p, "wb") as dst_f:
                            shutil.copyfileobj(fobj, dst_f)
                        extracted.append(out_p)
                return {
                    "archive": fp,
                    "format": "tar",
                    "extract_to": dest,
                    "extracted_count": len(extracted),
                    "skipped_unsafe": skipped_unsafe,
                }
            raise ValueError("action must be one of: list, read, extract")

    raise ValueError(f"Unrecognized archive format (not ZIP/APK/JAR/APEX/TAR): {fp}")


def _plugin_entry(pdir: str, entry: str) -> str:
    if (not isinstance(entry, str) or not entry.endswith(".py") or _invalid_relative(entry) or _link(pdir)):
        raise ValueError("Expected a relative Python entry inside the plugin directory")
    script = pdir
    for part in entry.replace("\\", "/").split("/"):
        script = os.path.join(script, part)
        if _link(script):
            raise ValueError("Plugin entry must not traverse symlinks")
    if not os.path.isfile(script):
        raise ValueError("Plugin entry is not a regular file")
    return script


def _discover_plugins() -> List[Dict[str, Any]]:
    _ensure_dirs()
    plugins: List[Dict[str, Any]] = []
    for folder in sorted(os.listdir(PLUGINS_DIR)):
        pdir = os.path.join(PLUGINS_DIR, folder)
        if not os.path.isdir(pdir) or _link(pdir):
            continue
        pjson = os.path.join(pdir, "plugin.json")
        try:
            if os.path.lexists(pjson):
                if _link(pjson) or not os.path.isfile(pjson):
                    continue
                with open(pjson, encoding="utf-8") as f:
                    meta = json.load(f)
                if (not isinstance(meta, dict) or "inline_command" in meta
                        or meta.get("interpreter", "python3") != "python3"):
                    continue
                entry, fmt = meta.get("entry", "run.py"), "plugin.json"
            elif not os.path.lexists(os.path.join(pdir, "index.xml")):
                meta, entry, fmt = {}, "main.py", "script"
            else:
                continue
            _plugin_entry(pdir, entry)
            params = meta.get("parameters", [])
            if not isinstance(params, list) or not all(isinstance(p, dict) for p in params):
                continue
            plugins.append({
                "id": meta.get("id") or folder, "folder": folder, "dir": pdir,
                "name": meta.get("name") or folder, "version": meta.get("version", "1.0.0"),
                "description": meta.get("description", ""), "format": fmt,
                "entry": entry, "interpreter": "python3", "parameters": params,
            })
        except (OSError, ValueError):
            continue
    return plugins


def tool_list_plugins(_args: Dict[str, Any]) -> Any:
    plugins = _discover_plugins()
    return {"plugins_dir": PLUGINS_DIR, "count": len(plugins), "plugins": plugins}


def tool_run_plugin(args: Dict[str, Any]) -> Any:
    plugin_ref = str(args.get("plugin", "")).strip()
    if not plugin_ref:
        raise ValueError("plugin (id or folder name) is required")
    proj_name, proj_path = resolve_project(str(args.get("project", "")))
    plugins = _discover_plugins()
    match = next((p for p in plugins if p["id"] == plugin_ref or p["folder"] == plugin_ref or p["name"] == plugin_ref), None)
    if match is None:
        raise FileNotFoundError(f"Plugin not found: {plugin_ref}")

    tools_dir = resolve_tools_dir()
    engine = resolve_engine()
    env = os.environ.copy()
    env.update({
        "DNA_DIR": DNA_ROOT,
        "DNA_PRO": proj_path,
        "DNA_INPUT": os.path.join(proj_path, "input"),
        "DNA_DECOMP": os.path.join(proj_path, "decomp"),
        "DNA_DRO": os.path.join(proj_path, "decomp"),
        "DNA_OUT": os.path.join(proj_path, "out"),
        "DNA_PROJECT_NAME": proj_name,
        "DNA_CONFIG_DIR": CONFIG_DIR,
        "DNA_TOOLS_DIR": tools_dir,
        "DNA_ENGINE": engine,
        "DNA_PLUGIN_DIR": match["dir"],
        "START_DIR": CONFIG_DIR,
        "PATH": tools_dir + os.pathsep + env.get('PATH', ''),
        "PYTHONUNBUFFERED": "1",
        "PYTHONUTF8": "1",
        "PYTHONIOENCODING": "utf-8",
    })
    for pm in match.get("parameters", []):
        pname = pm.get("name")
        if pname and "default" in pm and pm["default"] is not None:
            env[str(pname)] = str(pm["default"])
    user_params = args.get("parameters", {})
    if not isinstance(user_params, dict):
        raise ValueError("Plugin parameter overrides must be an object")
    declared = [pm.get("name") for pm in match["parameters"]]
    for key, value in user_params.items():
        if key not in declared:
            raise ValueError(f"Undeclared plugin parameter: {key}")
        env[key] = str(value)

    cmd = [sys.executable, "-u", _plugin_entry(match["dir"], match["entry"])]

    proc = subprocess.run(
        cmd,
        cwd=match["dir"],
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=1800,
    )
    res = _format_cli_result(proc.returncode, proc.stdout, proc.stderr, " ".join(cmd))
    if proc.returncode != 0:
        raise RuntimeError(json.dumps(res, ensure_ascii=False))
    return res


# =============================================================================
# Tool Registry & JSON Schemas (27 Tools)
# =============================================================================

# Required and optional fields for the local-only engine API. No free-form Git argv.
_VERSION_ACTIONS = {
    "delete_history": (("confirm",), ()), "status": ((), ()), "init": ((), ("message",)),
    "commit": (("message",), ("reason",)), "log": ((), ("limit",)),
    "branches": ((), ()), "branch": (("name",), ()), "switch": (("branch",), ()),
    "preview": (("revision",), ()), "return": ((), ()), "return_head": (("confirm",), ()),
    "rollback": (("revision", "confirm"), ()), "diff": ((), ("base", "target", "path", "working")),
    "merge": (("branch",), ("message",)), "merge_abort": ((), ()),
    "merge_continue": ((), ("message",)), "resolve": (("path", "choice"), ()),
    "tags": ((), ()), "tag": (("name",), ("revision",)),
}
_VERSION_FIELDS = {
    "working": {"type": "boolean", "description": "Compare pending working files against base (defaults to HEAD); omit target."},
    "confirm": {"type": "boolean", "const": True, "description": "Explicit confirmation for the selected destructive action: rollback truncates the current branch to an ancestor; delete_history removes history; return_head discards pending files and edits."},
    "message": {"type": "string", "description": "Commit or merge message."},
    "reason": {"type": "string", "description": "Optional reason for the commit."},
    "limit": {"type": "integer", "minimum": 1, "description": "Maximum history entries."},
    "name": {"type": "string", "description": "New local branch or tag name."},
    "branch": {"type": "string", "description": "Existing local branch."},
    "revision": {"type": "string", "description": "Local revision to select."},
    "base": {"type": "string", "description": "Optional base revision for diff."},
    "target": {"type": "string", "description": "Optional target revision for diff."},
    "path": {"type": "string", "description": "File path relative to decomp/."},
    "choice": {"type": "string", "enum": ["ours", "theirs", "working"]},
}


def tool_decomp_versions(args: Dict[str, Any]) -> Any:
    action = args.get("action")
    if not isinstance(action, str) or action not in _VERSION_ACTIONS:
        raise ValueError("Unsupported local version action")
    required, optional = _VERSION_ACTIONS[action]
    options = {k: v for k, v in args.items() if k not in ("action", "project")}
    if set(required) - options.keys() or options.keys() - set(required + optional):
        raise ValueError(f"Invalid fields for {action}: required={required}, optional={optional}")
    for key, value in options.items():
        if key == "confirm":
            if value is not True:
                raise ValueError(f"{action} requires confirm=true")
        elif key == "working":
            if type(value) is not bool or (value and "target" in options):
                raise ValueError("working must be boolean and working=true cannot include target")
        elif key == "limit":
            if type(value) is not int or value < 1:
                raise ValueError("limit must be a positive integer")
        elif not isinstance(value, str) or not value.strip() or "\x00" in value:
            raise ValueError(f"{key} must be a nonempty string")
        if key == "choice" and value not in _VERSION_FIELDS[key]["enum"]:
            raise ValueError("Unknown conflict resolution choice")
        if key == "path" and (_invalid_relative(value) or ".git" in value.replace("\\", "/").lower().split("/")):
            raise ValueError("Expected an ordinary project-relative file path")
    project = args.get("project")
    if not isinstance(project, str):
        raise ValueError("project must be a string")
    _, directory = resolve_project(project)
    tree = resolve_dna_path(os.path.join(directory, "decomp"))
    if _link(directory) or _link(tree) or not os.path.isdir(tree):
        raise ValueError("Expected a local decomp directory in the selected project")
    # Use the engine shipped with *this* MCP installation, never a script from the project.
    engine = os.path.abspath(os.path.join(SCRIPT_DIR, "..", "engine", "decomp_versions.py"))
    proc = subprocess.run([sys.executable, engine, tree, action], input=json.dumps(options),
                          capture_output=True, text=True, encoding="utf-8", env=dict(os.environ, PYTHONIOENCODING="utf-8", PYTHONUTF8="1"), timeout=1800)
    try:
        result = json.loads(proc.stdout)
    except ValueError:
        raise RuntimeError(_truncate(proc.stderr) or "Version engine returned no JSON") from None
    if not isinstance(result, dict) or proc.returncode != 0 or result.get("ok") is not True:
        raise RuntimeError(result.get("error", "Version action failed") if isinstance(result, dict) else "Invalid engine result")
    return result


TOOL_SPECS: List[Tuple[Dict[str, Any], Callable[[Dict[str, Any]], Any]]] = [
    ({"name": "dna_decomp_versions",
      "description": "Local-only decomp history. Explicit init opts in; status never initializes. "
                     "preview adds a commit with the selected snapshot; return restores the original snapshot. Confirmed rollback moves the current branch to the selected ancestor. Confirmed return_head discards pending changes. diff shows file changes. No remote commands.",
      "inputSchema": {"type": "object", "properties": {
          "project": {"type": "string"}, "action": {"type": "string", "enum": list(_VERSION_ACTIONS)},
          **_VERSION_FIELDS}, "required": ["project", "action"], "additionalProperties": False,
          "oneOf": [{"properties": {"action": {"const": action}, "project": {},
                                    **{field: {} for field in required + optional}},
                     "required": list(required), "additionalProperties": False}
                    for action, (required, optional) in _VERSION_ACTIONS.items()]}}, tool_decomp_versions),
    (
        {
            "name": "dna_list_projects",
            "description": "List all DNA-desktop projects under the configured projects root (DNA_* folders) with input/decomp/out item counts.",
            "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
        },
        tool_list_projects,
    ),
    (
        {
            "name": "dna_create_project",
            "description": "Create a new DNA-desktop project under the configured projects root/DNA_<name> with input/, decomp/config/, and out/ subdirectories.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "name": {"type": "string", "description": "Project name (DNA_ prefix added automatically if omitted)."},
                },
                "required": ["name"],
                "additionalProperties": False,
            },
        },
        tool_create_project,
    ),
    (
        {
            "name": "dna_delete_project",
            "description": "Delete a DNA_* project directory inside the configured projects root. Requires confirm=true.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Project name (e.g. DNA_test or test)."},
                    "working": {"type": "boolean", "description": "Compare pending working files against base (defaults to HEAD); omit target."},
    "confirm": {"type": "boolean", "description": "Must be true to confirm deletion."},
                },
                "required": ["project", "confirm"],
                "additionalProperties": False,
            },
        },
        tool_delete_project,
    ),
    (
        {
            "name": "dna_scan_project",
            "description": "Scan a project's input/decomp/out directory for candidate partitions or images.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Project name (e.g. DNA_1)."},
                    "kind": {
                        "type": "string",
                        "enum": [
                            "dir", "br", "dat", "img",
                            "logical_in", "logical_out", "simg_in", "simg_out",
                            "super", "zst_img", "out_zst_img", "split_sparse",
                        ],
                        "description": "Scan category: dir (decomp/), img (input/), logical_in/logical_out (ext/erofs/f2fs for img-dat-br & super), simg_in/simg_out (ext/erofs/f2fs/super for img-simg), super, br, dat, zst_img, out_zst_img, split_sparse.",
                    },
                },
                "required": ["project", "kind"],
                "additionalProperties": False,
            },
        },
        tool_scan_project,
    ),
    (
        {
            "name": "dna_get_settings",
            "description": "Read DNA-desktop settings from ~/.DNA/settings.json (including Ext4SparePercent 1%-10%, compression defaults, Super defaults, CreateTextBackup).",
            "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
        },
        tool_get_settings,
    ),
    (
        {
            "name": "dna_update_settings",
            "description": "Update one or more settings in ~/.DNA/settings.json.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "Theme": {"type": "string", "enum": ["Dark", "Light", "System"]},
                    "Language": {"type": "string", "enum": ["zh-CN", "en-US"]},
                    "TerminalFontSize": {"type": "number", "minimum": 10, "maximum": 20},
                    "DefaultBrLevel": {"type": "integer", "minimum": 1, "maximum": 7},
                    "DefaultErofsMode": {"type": "string", "enum": ["lz4hc", "lz4", "lzma"]},
                    "DefaultErofsLevel": {"type": "integer", "minimum": 0, "maximum": 9},
                    "DefaultZstdLevel": {"type": "integer", "minimum": 0, "maximum": 19},
                    "DefaultSuperGroup": {"type": "string"},
                    "DefaultSuperSizeGb": {"type": "number", "minimum": 0.1, "maximum": 64},
                    "Ext4SparePercent": {"type": "integer", "minimum": 1, "maximum": 10, "description": "EXT4/F2FS spare space percentage (1-10, default 1 matching DNA-Android)."},
                    "CreateTextBackup": {"type": "boolean"},
                },
                "additionalProperties": False,
            },
        },
        tool_update_settings,
    ),
    (
        {
            "name": "dna_get_image_type",
            "description": "Detect Android ROM image type by magic header (ext, erofs, f2fs, super, sparse/super, sparse/ext, kernel, vbmeta, unknow).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "image_path": {"type": "string", "description": "Path to the .img file."},
                },
                "required": ["image_path"],
                "additionalProperties": False,
            },
        },
        tool_get_image_type,
    ),
    (
        {
            "name": "dna_list_payload",
            "description": "List partitions inside a local payload.bin / OTA .zip or a remote HTTP/HTTPS Range URL.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "source": {"type": "string", "description": "Local path to payload.bin/.zip or HTTP(S) URL supporting Range."},
                },
                "required": ["source"],
                "additionalProperties": False,
            },
        },
        tool_list_payload,
    ),
    (
        {
            "name": "dna_extract_payload",
            "description": "Extract partitions from a local or cloud payload.bin / OTA .zip into DNA_xx/input/.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Target project name (e.g. DNA_1)."},
                    "source": {"type": "string", "description": "Local path or HTTP(S) URL."},
                    "partitions": {"type": "array", "items": {"type": "string"}, "description": "Optional subset of partition names; empty extracts all."},
                    "auto_unpack": {"type": "boolean", "description": "Automatically unpack extracted .img files into decomp/."},
                },
                "required": ["project", "source"],
                "additionalProperties": False,
            },
        },
        tool_extract_payload,
    ),
    (
        {
            "name": "dna_list_super",
            "description": "List logical partitions and slot layout (VAB/AB/A-only) inside a raw or sparse super.img (ignoring 0B idle slots).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "file": {"type": "string", "description": "Absolute path to super.img or filename inside project's input/ (default: super.img)."},
                    "project": {"type": "string", "description": "Optional project name when file is relative to input/."},
                },
                "required": ["file"],
                "additionalProperties": False,
            },
        },
        tool_list_super,
    ),
    (
        {
            "name": "dna_extract_super",
            "description": "Extract logical partitions from raw or sparse super.img into DNA_xx/input/ (auto-strips _a/_b on VAB and skips 0B slots).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Target project name."},
                    "file": {"type": "string", "description": "Filename in input/ or absolute path (default: super.img)."},
                    "partitions": {"type": "array", "items": {"type": "string"}, "description": "Optional partition subset; empty extracts all active partitions."},
                    "delete_source": {"type": "boolean", "description": "Delete source super.img after extraction."},
                    "auto_unpack": {"type": "boolean", "description": "Automatically unpack extracted .img files into decomp/."},
                },
                "required": ["project"],
                "additionalProperties": False,
            },
        },
        tool_extract_super,
    ),
    (
        {
            "name": "dna_extract_image",
            "description": "Unpack one or more .img / .new.dat.br / .new.dat / super.img / boot.img files from DNA_xx/input/ into DNA_xx/decomp/ with full fs_config and file_contexts export.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Project name."},
                    "files": {"type": "array", "items": {"type": "string"}, "description": "Filenames inside input/ (or absolute paths)."},
                    "delete_source": {"type": "boolean", "description": "Delete source files after successful unpack."},
                },
                "required": ["project", "files"],
                "additionalProperties": False,
            },
        },
        tool_extract_image,
    ),
    (
        {
            "name": "dna_repack",
            "description": "Repack unpacked partition directories in DNA_xx/decomp/ into DNA_xx/out/ (IMG, DAT, or BR) as EXT4, EROFS, F2FS, or Kernel/Boot.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Project name."},
                    "dirs": {"type": "array", "items": {"type": "string"}, "description": "Partition directory names in decomp/ (e.g. ['system', 'vendor'])."},
                    "fs": {"type": "string", "enum": ["ext4", "erofs", "f2fs"], "description": "Target filesystem (ignored for kernel/boot dirs). Default: ext4."},
                    "out_type": {"type": "string", "enum": ["img", "dat", "br"], "description": "Output format. Default: img."},
                    "read_write": {"type": "boolean", "description": "EXT4 read-write (true=rw, false=ro shared_blocks). Default: true."},
                    "auto_size": {"type": "boolean", "description": "EXT4 size mode (true=auto with spare_percent, false=keep original img size). Default: true."},
                    "sparse_format": {"type": "boolean", "description": "Output Android sparse format when out_type=img. Default: false."},
                    "compress_ext4": {"type": "boolean", "description": "Run resize2fs -M to minimize EXT4 size. Default: false."},
                    "spare_percent": {"type": "integer", "minimum": 1, "maximum": 10, "description": "EXT4/F2FS spare space percentage (1-10; defaults to settings.json Ext4SparePercent, default 1%)."},
                    "erofs_mode": {"type": "string", "enum": ["lz4hc", "lz4", "lzma"]},
                    "erofs_level": {"type": "integer", "minimum": 0, "maximum": 9},
                    "f2fs_compress": {"type": "boolean", "description": "Enable F2FS compression (-c). Default: true."},
                    "br_level": {"type": "integer", "minimum": 1, "maximum": 7},
                },
                "required": ["project", "dirs"],
                "additionalProperties": False,
            },
        },
        tool_repack,
    ),
    (
        {
            "name": "dna_make_super",
            "description": "Merge logical partition images (ext/erofs/f2fs) from input/ or out/ into DNA_xx/out/super.img.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string", "description": "Project name."},
                    "images": {"type": "array", "items": {"type": "string"}, "description": "Logical partition .img filenames in source_dir."},
                    "source_dir": {"type": "string", "enum": ["input", "out"], "description": "Directory to read partition images from. Default: input."},
                    "super_type": {"type": "string", "enum": ["VAB", "AB", "A"], "description": "Super layout type. Default: VAB."},
                    "sparse_format": {"type": "boolean", "description": "Output sparse super.img (--sparse). Default: true."},
                    "super_size_gb": {"type": "number", "description": "Super partition total size in GiB (defaults to settings.json DefaultSuperSizeGb)."},
                    "super_group": {"type": "string", "description": "Dynamic partition group name (defaults to settings.json DefaultSuperGroup)."},
                },
                "required": ["project", "images"],
                "additionalProperties": False,
            },
        },
        tool_make_super,
    ),
    (
        {
            "name": "dna_convert_img_simg",
            "description": "Convert between raw and Android sparse images (supports ext/erofs/f2fs/super; rejects kernel/vbmeta). Safe in-place swap when source_dir='out'.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string"},
                    "files": {"type": "array", "items": {"type": "string"}},
                    "source_dir": {"type": "string", "enum": ["input", "out"]},
                    "delete_source": {"type": "boolean"},
                },
                "required": ["project", "files"],
                "additionalProperties": False,
            },
        },
        tool_convert_img_simg,
    ),
    (
        {
            "name": "dna_convert_img_dat_br",
            "description": "Convert logical partition images (ext/erofs/f2fs only) from input/ or out/ into .new.dat or .new.dat.br in out/.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string"},
                    "files": {"type": "array", "items": {"type": "string"}},
                    "out_type": {"type": "string", "enum": ["dat", "br"]},
                    "br_level": {"type": "integer", "minimum": 1, "maximum": 7},
                    "source_dir": {"type": "string", "enum": ["input", "out"]},
                    "delete_source": {"type": "boolean"},
                },
                "required": ["project", "files"],
                "additionalProperties": False,
            },
        },
        tool_convert_img_dat_br,
    ),
    (
        {
            "name": "dna_convert_zst_img",
            "description": "Compress .img to .img.zst or decompress .zst/.zstd to .img from input/ or out/ into out/.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string"},
                    "files": {"type": "array", "items": {"type": "string"}},
                    "level": {"type": "integer", "minimum": 0, "maximum": 19},
                    "source_dir": {"type": "string", "enum": ["input", "out"]},
                    "delete_source": {"type": "boolean"},
                },
                "required": ["project", "files"],
                "additionalProperties": False,
            },
        },
        tool_convert_zst_img,
    ),
    (
        {
            "name": "dna_merge_sparse",
            "description": "Merge split Android sparse chunk files (prefix.0, prefix.1, ...) from input/ into out/<prefix>.img.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "project": {"type": "string"},
                    "prefixes": {"type": "array", "items": {"type": "string"}},
                    "delete_source": {"type": "boolean"},
                },
                "required": ["project", "prefixes"],
                "additionalProperties": False,
            },
        },
        tool_merge_sparse,
    ),
    (
        {
            "name": "dna_file_list",
            "description": "List or recursively search files/folders strictly inside the the configured projects root sandbox (supports wildcards like '*.prop').",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Path relative to the configured projects root or absolute path inside the configured projects root (default: the configured projects root)."},
                    "query": {"type": "string", "description": "Optional filename substring or wildcard (e.g. '*.prop')."},
                    "recursive": {"type": "boolean", "description": "Search subdirectories recursively."},
                    "limit": {"type": "integer", "minimum": 1, "maximum": 500},
                },
                "additionalProperties": False,
            },
        },
        tool_file_list,
    ),
    (
        {
            "name": "dna_file_read_text",
            "description": "Read a text file (.prop, .conf, .xml, .json, .rc, etc.) inside the configured projects root, with binary guard and optional 1-based line range.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Path relative to the configured projects root or absolute path inside the configured projects root."},
                    "start_line": {"type": "integer", "minimum": 1, "description": "Optional 1-based start line."},
                    "end_line": {"type": "integer", "minimum": 1, "description": "Optional 1-based inclusive end line."},
                    "max_bytes": {"type": "integer", "minimum": 1024, "maximum": 2097152},
                },
                "required": ["path"],
                "additionalProperties": False,
            },
        },
        tool_file_read_text,
    ),
    (
        {
            "name": "dna_file_write_text",
            "description": "Atomically write/overwrite a full text file inside the configured projects root; refuses symlinks and respects CreateTextBackup (.bak).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Path relative to the configured projects root or absolute path inside the configured projects root."},
                    "content": {"type": "string", "description": "Full UTF-8 text content to write."},
                    "create_backup": {"type": "boolean", "description": "Override settings.json CreateTextBackup (.bak) behavior."},
                },
                "required": ["path", "content"],
                "additionalProperties": False,
            },
        },
        tool_file_write_text,
    ),
    (
        {
            "name": "dna_file_edit_text",
            "description": "Perform targeted exact find-and-replace inside a text file in the configured projects root atomically (safer than full overwrite for large .prop/.xml/.rc files; creates .bak when enabled).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "File path inside the configured projects root."},
                    "target": {"type": "string", "description": "Exact existing substring to replace."},
                    "replacement": {"type": "string", "description": "Replacement text (empty string to delete)."},
                    "replace_all": {"type": "boolean", "description": "Replace all occurrences instead of first only. Default: false."},
                    "create_backup": {"type": "boolean", "description": "Override settings.json CreateTextBackup (.bak) behavior."},
                },
                "required": ["path", "target", "replacement"],
                "additionalProperties": False,
            },
        },
        tool_file_edit_text,
    ),
    (
        {
            "name": "dna_file_manage",
            "description": "Sandboxed file operations inside the configured projects root: mkdir, rename, copy, move, symlink, or delete (delete requires confirm=true).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "action": {"type": "string", "enum": ["mkdir", "rename", "copy", "move", "symlink", "delete"]},
                    "path": {"type": "string", "description": "Source path (or target path for mkdir/delete/symlink) inside the configured projects root."},
                    "destination": {"type": "string", "description": "Destination path or new name inside the configured projects root (for rename/copy/move)."},
                    "target": {"type": "string", "description": "Symlink target string (for action='symlink')."},
                    "on_conflict": {"type": "string", "enum": ["error", "overwrite", "keep_both", "skip"], "description": "Conflict policy for rename/copy/move. Default: error."},
                    "working": {"type": "boolean", "description": "Compare pending working files against base (defaults to HEAD); omit target."},
    "confirm": {"type": "boolean", "description": "Required true for action='delete'."},
                },
                "required": ["action", "path"],
                "additionalProperties": False,
            },
        },
        tool_file_manage,
    ),
    (
        {
            "name": "dna_archive_inspect",
            "description": "Inspect, read text entries from, or safely extract any ZIP/APK/JAR/APEX/TAR archive inside the configured projects root regardless of file suffix (with ZIP/TAR-Slip & symlink protection).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "path": {"type": "string", "description": "Archive path inside the configured projects root."},
                    "action": {"type": "string", "enum": ["list", "read", "extract"], "description": "Default: list."},
                    "query": {"type": "string", "description": "Optional filter substring when action='list'."},
                    "entry": {"type": "string", "description": "Archive member path when action='read' or single-entry 'extract'."},
                    "extract_to": {"type": "string", "description": "Destination directory inside the configured projects root when action='extract'."},
                },
                "required": ["path"],
                "additionalProperties": False,
            },
        },
        tool_archive_inspect,
    ),
    (
        {
            "name": "dna_list_plugins",
            "description": "List installed DNA-desktop plugins in ~/.DNA/plugins (Python entries only).",
            "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
        },
        tool_list_plugins,
    ),
    (
        {
            "name": "dna_run_plugin",
            "description": "Execute a trusted installed DNA-desktop Python plugin against a target project with optional parameter overrides.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "plugin": {"type": "string", "description": "Plugin id, folder name, or display name."},
                    "project": {"type": "string", "description": "Target project name (e.g. DNA_1)."},
                    "parameters": {
                        "type": "object",
                        "properties": {},
                        "additionalProperties": {"type": "string"},
                        "description": "Overrides for declared manifest parameters, passed as environment variables.",
                    },
                },
                "required": ["plugin", "project"],
                "additionalProperties": False,
            },
        },
        tool_run_plugin,
    ),
]

TOOL_HANDLERS: Dict[str, Callable[[Dict[str, Any]], Any]] = {
    spec["name"]: fn for spec, fn in TOOL_SPECS
}

RESOURCES = [
    {
        "uri": "dna://settings",
        "name": "DNA-desktop Settings",
        "description": "Current ~/.DNA/settings.json configuration.",
        "mimeType": "application/json",
    },
    {
        "uri": "dna://projects",
        "name": "DNA Projects List",
        "description": "All DNA_* project folders currently under the configured projects root.",
        "mimeType": "application/json",
    },
    {
        "uri": "dna://plugins",
        "name": "Installed DNA Plugins",
        "description": "All plugins installed under ~/.DNA/plugins.",
        "mimeType": "application/json",
    },
]


# =============================================================================
# JSON-RPC 2.0 Stdio Transport
# =============================================================================

def _read_message() -> Optional[Any]:
    global _USE_CONTENT_LENGTH_OUT
    stdin = sys.stdin.buffer
    while True:
        line = stdin.readline()
        if not line:
            return None
        stripped = line.strip()
        if not stripped:
            continue
        # Detect LSP/HTTP-style header framing (Content-Length / Content-Type)
        if not stripped.startswith((b"{", b"[")) and b":" in stripped:
            headers: Dict[str, str] = {}
            cur_line = stripped
            while cur_line:
                if b":" in cur_line:
                    k, v = cur_line.split(b":", 1)
                    headers[k.decode("ascii", errors="ignore").strip().lower()] = v.decode("ascii", errors="ignore").strip()
                nxt = stdin.readline()
                if not nxt or nxt in (b"\r\n", b"\n"):
                    break
                cur_line = nxt.strip()
            if "content-length" not in headers:
                raise json.JSONDecodeError("Missing Content-Length header", "", 0)
            length = int(headers["content-length"])
            body = stdin.read(length)
            if len(body) < length:
                return None
            _USE_CONTENT_LENGTH_OUT = True
            return json.loads(body.decode("utf-8"))
        _USE_CONTENT_LENGTH_OUT = False
        return json.loads(stripped.decode("utf-8"))


def _write_message(msg: Dict[str, Any]) -> None:
    body = json.dumps(msg, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if _USE_CONTENT_LENGTH_OUT:
        header = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii")
        sys.stdout.buffer.write(header + body)
    else:
        sys.stdout.buffer.write(body + b"\n")
    sys.stdout.buffer.flush()


def _send_result(req_id: Any, result: Any) -> None:
    _write_message({"jsonrpc": "2.0", "id": req_id, "result": result})


def _send_error(req_id: Any, code: int, message: str, data: Any = None) -> None:
    err: Dict[str, Any] = {"code": code, "message": message}
    if data is not None:
        err["data"] = data
    _write_message({"jsonrpc": "2.0", "id": req_id, "error": err})


def handle_request(req: Any) -> None:
    if not isinstance(req, dict):
        _send_error(None, -32600, "Invalid Request: expected JSON object")
        return

    method = req.get("method")
    req_id = req.get("id")
    params = req.get("params")

    # Notifications have no id -> never send a response
    if req_id is None:
        return

    if not isinstance(method, str) or not method:
        _send_error(req_id, -32600, "Invalid Request: missing method")
        return

    if params is None:
        params = {}
    elif not isinstance(params, dict):
        _send_error(req_id, -32602, "Invalid params: expected JSON object")
        return

    if method == "initialize":
        client_ver = params.get("protocolVersion")
        negotiated = client_ver if client_ver in SUPPORTED_PROTOCOLS else SUPPORTED_PROTOCOLS[0]
        _send_result(req_id, {
            "protocolVersion": negotiated,
            "capabilities": {
                "tools": {"listChanged": False},
                "resources": {"subscribe": False, "listChanged": False},
            },
            "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
            "instructions": (
                "DNA-desktop MCP server for Android ROM image unpacking, repacking, "
                "Super/Payload/BR/DAT/ZSTD conversion, sandboxed the configured projects root file & prop editing, "
                "archive inspection, and plugin execution. All project operations live under the configured workspace (DNA_* projects) "
                "(input/, decomp/, out/)."
            ),
        })
        return

    if method == "ping":
        _send_result(req_id, {})
        return

    if method == "prompts/list":
        _send_result(req_id, {"prompts": []})
        return

    if method == "resources/templates/list":
        _send_result(req_id, {"resourceTemplates": []})
        return

    if method == "logging/setLevel":
        _send_result(req_id, {})
        return

    if method == "tools/list":
        _send_result(req_id, {"tools": [spec for spec, _ in TOOL_SPECS]})
        return

    if method == "tools/call":
        name = params.get("name")
        arguments = params.get("arguments")
        if arguments is None:
            arguments = {}
        if not isinstance(arguments, dict):
            _send_error(req_id, -32602, "Invalid params: 'arguments' must be an object")
            return
        if name not in TOOL_HANDLERS:
            _send_error(req_id, -32602, f"Unknown tool: {name}")
            return
        try:
            _refresh_project_root()
            res = TOOL_HANDLERS[name](arguments)
            text = json.dumps(res, ensure_ascii=False, indent=2) if not isinstance(res, str) else res
            _send_result(req_id, {
                "content": [{"type": "text", "text": text}],
                "isError": False,
            })
        except Exception as exc:
            _send_result(req_id, {
                "content": [{"type": "text", "text": f"Error: {exc}"}],
                "isError": True,
            })
        return

    if method == "resources/list":
        _send_result(req_id, {"resources": RESOURCES})
        return

    if method == "resources/read":
        uri = params.get("uri")
        try:
            _refresh_project_root()
            if uri == "dna://settings":
                data = tool_get_settings({})
            elif uri == "dna://projects":
                data = tool_list_projects({})
            elif uri == "dna://plugins":
                data = tool_list_plugins({})
            else:
                _send_error(req_id, -32602, f"Unknown resource URI: {uri}")
                return
            _send_result(req_id, {
                "contents": [{
                    "uri": uri,
                    "mimeType": "application/json",
                    "text": json.dumps(data, ensure_ascii=False, indent=2),
                }]
            })
        except Exception as exc:
            _send_error(req_id, -32603, str(exc))
        return

    _send_error(req_id, -32601, f"Method not found: {method}")


def main() -> int:
    while True:
        try:
            msg = _read_message()
            if msg is None:
                return 0
            handle_request(msg)
        except json.JSONDecodeError as exc:
            _send_error(None, -32700, f"Parse error: {exc}")
        except KeyboardInterrupt:
            return 0
        except BrokenPipeError:
            return 0
        except Exception as exc:
            sys.stderr.write(f"[dna-mcp] request handling error: {exc}\n")
            sys.stderr.flush()
            try:
                _send_error(None, -32603, f"Internal error: {exc}")
            except BrokenPipeError:
                return 0


if __name__ == "__main__":
    sys.exit(main())
