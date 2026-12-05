#!/usr/bin/env python3
"""
DNA-desktop Unified Core Engine CLI.
Implements all unpacking, repacking, super, payload, and conversion algorithms
reverse-engineered from DNA-Android via IDA Pro.

IMPORTANT: Never redirects subprocess output to /dev/null or null so every tool's
stdout and stderr stream live into the desktop terminal pane for diagnostics.
"""
import argparse
import glob
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import List, Optional, Tuple

# Ensure line-buffered UTF-8 streaming output
try:
    sys.stdout.reconfigure(line_buffering=True, encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(line_buffering=True, encoding="utf-8", errors="replace")
except Exception:
    pass

ENGINE_DIR = os.path.dirname(os.path.abspath(__file__))
if ENGINE_DIR not in sys.path:
    sys.path.insert(0, ENGINE_DIR)

import fspatch as fspatch_mod
import gettype as gettype_mod
import imgextractor
import lpunpack as lpunpack_mod
import payload_dumper
import sdat2img as sdat_mod
from windows_fs_config import permission_args


def get_tools_dir() -> str:
    env_dir = os.environ.get("DNA_TOOLS_DIR")
    if env_dir and os.path.isdir(env_dir):
        return env_dir
    if os.name == "nt":
        source_tools = Path(ENGINE_DIR).parent / "tools-windows"
        if source_tools.is_dir():
            return str(source_tools)
    candidate = os.path.abspath(os.path.join(ENGINE_DIR, "..", "tools"))
    if os.path.isdir(candidate):
        return candidate
    if os.path.isdir("/usr/local/DNA/tools"):
        return "/usr/local/DNA/tools"
    return candidate


def resolve_tool(name: str) -> str:
    tools_dir = get_tools_dir()
    local_bin = os.path.join(tools_dir, name + ".exe" if os.name == "nt" else name)
    if os.path.isfile(local_bin) and os.access(local_bin, os.X_OK):
        return local_bin
    sys_bin = shutil.which(name)
    if sys_bin:
        return sys_bin
    return local_bin


def run_cmd(cmd: List[str], cwd: Optional[str] = None, check: bool = True, *, input_stream=None, output_stream=None) -> int:
    """Execute a subprocess and stream all stdout/stderr live (NEVER > /dev/null)."""
    env = os.environ.copy()
    tools_dir = get_tools_dir()
    env["PATH"] = tools_dir + os.pathsep + env.get("PATH", "")
    if os.name == "nt":
        env["LC_ALL"] = "C.UTF-8"
        # Arguments are already individual filenames. Cygwin's automatic glob
        # processing also corrupts quoted paths that contain UTF-16 surrogate pairs.
        env["CYGWIN"] = (env.get("CYGWIN", "") + " noglob").strip()
        # Cygwin ports consume POSIX-style separators; mount points such as
        # /system and option values such as --image need their original syntax.
        cmd = [cmd[0], *(arg.replace("\\", "/") for arg in cmd[1:])]
    print(f"$ {' '.join(cmd)}", flush=True)
    proc = subprocess.Popen(
        cmd,
        cwd=cwd,
        env=env,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        stdin=input_stream,
        stdout=output_stream if output_stream is not None else subprocess.PIPE,
        stderr=subprocess.PIPE if output_stream is not None else subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
        bufsize=1,
    )
    diagnostics = proc.stderr if output_stream is not None else proc.stdout
    assert diagnostics is not None
    tail_lines: List[str] = []
    with diagnostics:
        for line in diagnostics:
            sys.stdout.write(line)
            sys.stdout.flush()
            if len(tail_lines) >= 40:
                tail_lines.pop(0)
            tail_lines.append(line)
    rc = proc.wait()
    if check and rc != 0:
        detail = "".join(tail_lines[-10:]).strip()
        raise RuntimeError(f"命令执行失败 (退出码 {rc}): {' '.join(cmd)}" + (f"\n{detail}" if detail else ""))
    return rc


def _run_codec(tool, options, source, destination):
    # Open filesystem paths with Python's Unicode API. Some native codecs
    # convert filenames to the Windows ANSI code page before opening them.
    parent = os.path.dirname(os.path.abspath(destination))
    with tempfile.TemporaryDirectory(prefix=".dna-codec-", dir=parent) as work:
        temporary = os.path.join(work, "output")
        with open(source, "rb") as src, open(temporary, "wb") as dst:
            run_cmd([tool, *options, "-c"], input_stream=src, output_stream=dst)
        os.replace(temporary, destination)


def _sparse_to_raw(sources, destination):
    tool = resolve_tool("simg2img")
    if os.name != "nt":
        run_cmd([tool, *sources, destination])
        return
    parent = os.path.dirname(os.path.abspath(destination))
    with tempfile.TemporaryDirectory(prefix=".dna-sparse-", dir=parent) as work:
        inputs = []
        for index, source in enumerate(sources):
            try:
                name = os.path.relpath(source, work)
            except ValueError:  # Different drive
                name = os.path.abspath(source)
            if name.encode("mbcs", "replace").decode("mbcs") != name:
                # This native tool uses ANSI filenames. Keep the large sparse
                # image on disk and give it an ASCII name for this invocation.
                name = f"input-{index}"
                alias = os.path.join(work, name)
                if os.access(source, os.W_OK):
                    try:
                        os.link(source, alias)
                    except OSError:
                        shutil.copyfile(source, alias)
                else:
                    shutil.copyfile(source, alias)
            inputs.append(name)
        run_cmd([tool, *inputs, "output.img"], cwd=work)
        os.replace(os.path.join(work, "output.img"), destination)


def _scan_dir_metrics(path: str) -> Tuple[int, int, int, int, int]:
    """Return (byte_size, blk4k_size, file_count, dir_count, link_count)."""
    byte_size = 0
    blk4k_size = 0
    file_count = 0
    dir_count = 0
    link_count = 0
    for root, dirs, files in os.walk(path):
        dir_count += len(dirs)
        for fname in files:
            fp = os.path.join(root, fname)
            if os.path.islink(fp):
                link_count += 1
            else:
                file_count += 1
                try:
                    sz = os.path.getsize(fp)
                    byte_size += sz
                    blk4k_size += ((sz + 4095) // 4096) * 4096
                except OSError:
                    pass
    return byte_size, blk4k_size, file_count, max(dir_count, 1), link_count


def get_ext4_min_size(path: str, inode_count: int = 0) -> int:
    """Tight EXT4 minimum capacity: 4KB-aligned data blocks + inode table + dirs + group metadata."""
    _byte_sz, blk4k_sz, fc, dc, lc = _scan_dir_metrics(path)
    inodes = max(inode_count, fc + dc + lc + 12, 128)
    groups = max(1, math.ceil(max(blk4k_sz, 4096) / (32768 * 4096)))
    meta = inodes * 256 + dc * 4096 + groups * 65536 + 262144
    return blk4k_sz + meta


def get_dir_size(path: str, spare_percent: int = 1, inode_count: int = 0) -> int:
    """
    DNA-Android get_size algorithm (configurable 1%-10% spare, default 1%, min 1 MiB)
    with a tight EXT4 4KB-block + metadata floor so tiny-file-heavy directories never hit ENOSPC.
    """
    pct = max(1, min(10, int(spare_percent)))
    byte_sz, blk4k_sz, fc, dc, lc = _scan_dir_metrics(path)
    spare = max((byte_sz * pct) // 100, 1048576)
    dna_size = byte_sz + spare
    inodes = max(inode_count, fc + dc + lc + 12, 128)
    groups = max(1, math.ceil(max(blk4k_sz, 4096) / (32768 * 4096)))
    min_ext4 = blk4k_sz + inodes * 256 + dc * 4096 + groups * 65536 + 262144
    return max(dna_size, min_ext4)


def read_info_lines(info_path: str) -> List[str]:
    if not os.path.isfile(info_path):
        return []
    with open(info_path, "r", encoding="utf-8-sig", errors="ignore") as f:
        return [l.strip() for l in f.readlines() if l.strip()]


def _is_logical_fs_display(display_type: str) -> bool:
    """True for logical filesystem partitions (ext / erofs / f2fs, raw or sparse); excludes super / kernel / vbmeta."""
    inner = display_type.split("/", 1)[1] if display_type.startswith("sparse/") else display_type
    return inner in ("ext", "erofs", "f2fs")


def _is_simg_convertible_display(display_type: str) -> bool:
    """True for images supported by img2simg/simg2img (ext / erofs / f2fs / super, raw or sparse); excludes kernel / vbmeta / unknown."""
    if display_type == "sparse":
        return True
    inner = display_type.split("/", 1)[1] if display_type.startswith("sparse/") else display_type
    return inner in ("ext", "erofs", "f2fs", "super")


def _reject_git_path(path: str) -> None:
    # Both spellings matter: a .git worktree pointer may itself be a symlink.
    for candidate in (os.path.abspath(path), os.path.realpath(path)):
        if any(part.casefold() == ".git" for part in Path(candidate).parts):
            raise ValueError(f"受保护的 Git 元数据路径: {path}")


def _check_partition_label(label: str) -> None:
    if (label.casefold() in ("", ".", "..", ".git", "config")
            or os.path.basename(label) != label):
        raise ValueError(f"不可使用保留名称作为分区: {label!r}")


def _check_partition_tree(path: str) -> None:
    """Fail before overwriting output or deleting a nested repository. Never stage a copy."""
    _reject_git_path(path)
    if os.path.islink(path) or (os.name == "nt" and os.path.isjunction(path)):
        raise ValueError(f"分区根目录不能是符号链接: {path}")
    if not os.path.isdir(path):
        return

    def fail(err):
        raise err

    for root, dirs, files in os.walk(path, onerror=fail, followlinks=False):
        for name in dirs + files:
            if name.casefold() == ".git":
                raise ValueError(f"分区含有受保护的 Git 元数据: {os.path.join(root, name)}")
        if os.name == "nt" and any(os.path.isjunction(os.path.join(root, name)) for name in dirs):
            raise ValueError(f"分区含有 Windows 目录联接: {root}")


def get_project_dirs(project_dir: str) -> Tuple[str, str, str, str]:
    """Return (input_dir, decomp_dir, out_dir, config_dir) and ensure they exist."""
    project_dir = os.path.abspath(project_dir)
    input_dir = os.path.join(project_dir, "input")
    decomp_dir = os.path.join(project_dir, "decomp")
    out_dir = os.path.join(project_dir, "out")
    config_dir = os.path.join(decomp_dir, "config")
    for d in (input_dir, decomp_dir, out_dir, config_dir):
        _reject_git_path(d)
        if os.name == "nt" and (os.path.islink(d) or os.path.isjunction(d)):
            raise ValueError(f"工程目录不能是符号链接或目录联接: {d}")
        os.makedirs(d, exist_ok=True)
    return input_dir, decomp_dir, out_dir, config_dir


def _safe_rmtree(path: str) -> None:
    """Remove a directory tree (or file/symlink) cleanly, even if entries are read-only."""
    if not os.path.lexists(path):
        return
    if os.path.islink(path) or not os.path.isdir(path):
        os.unlink(path)
        return

    try:
        os.chmod(path, os.stat(path).st_mode | 0o700)
    except OSError:
        pass
    for root, dirs, files in os.walk(path, topdown=True, followlinks=False):
        try:
            os.chmod(root, os.stat(root).st_mode | 0o700)
        except OSError:
            pass
        for d in dirs:
            dp = os.path.join(root, d)
            if not os.path.islink(dp):
                try:
                    os.chmod(dp, os.stat(dp).st_mode | 0o700)
                except OSError:
                    pass
        for f in files:
            fp = os.path.join(root, f)
            if not os.path.islink(fp):
                try:
                    os.chmod(fp, os.stat(fp).st_mode | 0o600)
                except OSError:
                    pass
    shutil.rmtree(path)


def _clean_previous_decomp(decomp_dir: str, cfg_dir: str, label: str) -> None:
    """Wipe previous unpacked directory and stale permission configs for a full clean re-unpack."""
    _check_partition_label(label)
    target_dir = os.path.join(decomp_dir, label)
    _check_partition_tree(target_dir)
    if os.path.lexists(target_dir):
        print(f"> 清理旧分解目录: {target_dir}", flush=True)
        _safe_rmtree(target_dir)
    for suffix in ("_fs_config", "_file_contexts", "_info", "_fs_options", "_space_size", "_ramdisk.json"):
        cfg_file = os.path.join(cfg_dir, f"{label}{suffix}")
        if os.path.lexists(cfg_file):
            try:
                if not os.path.islink(cfg_file):
                    os.chmod(cfg_file, 0o644)
            except OSError:
                pass
            os.unlink(cfg_file)


def _normalize_extracted_configs(decomp_dir: str, label: str, img_size: int) -> None:
    """Ensure decomp/config/{label}_fs_config, {label}_file_contexts, {label}_info all exist cleanly."""
    cfg_dir = os.path.join(decomp_dir, "config")
    os.makedirs(cfg_dir, exist_ok=True)
    info_file = os.path.join(cfg_dir, f"{label}_info")
    imgextractor.appendf(str(img_size), info_file)
    fs_cfg = os.path.join(cfg_dir, f"{label}_fs_config")
    file_ctx = os.path.join(cfg_dir, f"{label}_file_contexts")
    part_dir = os.path.join(decomp_dir, label)
    if os.path.isdir(part_dir):
        if not os.path.isfile(fs_cfg):
            fspatch_mod.fspatch(part_dir, fs_cfg)
        if not os.path.isfile(file_ctx):
            fspatch_mod.filepatch(part_dir, file_ctx)


def _extract_f2fs_windows(image, decomp, label):
    from rom_links import create_link

    # The MinGW extractor's argv is locale-dependent. Give it ASCII names
    # relative to its Unicode working directory, including when the image lives
    # on a different drive. A hard link avoids copying multi-gigabyte images.
    with tempfile.TemporaryDirectory(prefix=".dna-f2fs-", dir=decomp) as scratch:
        work = Path(scratch)
        try:
            os.link(image, work / "source.img")
        except OSError:
            shutil.copyfile(image, work / "source.img")
        run_cmd([resolve_tool("f2fs_extract"), "-M", "metadata", "source.img", "tree"], cwd=scratch)
        meta = work / "metadata"
        tree = work / "tree"
        for line in (meta / "f2fs_special.txt").read_text(encoding="utf-8").splitlines():
            if not line or line.startswith("#"):
                continue
            name, *attributes = line.split("\t")
            for item in attributes:
                if not item.startswith("symlink:target="):
                    continue
                relative = name.lstrip("/")
                parts = relative.split("/")
                if any(p in ("", ".", "..") or p.casefold() == ".git" or os.path.isreserved(p) for p in parts):
                    raise ValueError(f"Invalid F2FS link name: {name}")
                link = tree.joinpath(*parts)
                if not link.parent.resolve().is_relative_to(tree.resolve()):
                    raise ValueError(f"Invalid F2FS link directory: {name}")
                if os.path.lexists(link):
                    link.unlink()
                create_link(item[len("symlink:target="):], link)
        config = Path(decomp) / "config"
        for source, suffix in (("fs_config.txt", "fs_config"), ("file_contexts.txt", "file_contexts")):
            records = []
            for line in (meta / source).read_text(encoding="utf-8").splitlines():
                if not line.strip() or line.startswith("#"):
                    continue
                # Only rewrite the mount prefix. A space further into the
                # record may be part of a filename, including in older images.
                root_entry = line.startswith(("/ ", "/\t"))
                if suffix == "fs_config":
                    if root_entry:
                        records.append(line)
                    prefix = label
                else:
                    prefix = "/" + label
                records.append(prefix + (line[1:] if root_entry else "/" + line.lstrip("/")))
            imgextractor.appendf("\n".join(records), str(config / f"{label}_{suffix}"))
        tree.rename(Path(decomp) / label)
        fspatch_mod.fspatch(str(Path(decomp) / label), str(config / f"{label}_fs_config"))


def extract_img_file(img_path: str, project_dir: str, delete_src: bool = False) -> None:
    """
    Exact DNA-Android extract_img algorithm adapted to DNA_xx/{input,decomp,out}:
    - Source img resides in DNA_xx/input
    - Unpacked filesystems/kernel & config/ are written into DNA_xx/decomp
    - Super partitions extracted as .img are placed into DNA_xx/input
    """
    input_dir, decomp_dir, _out_dir, cfg_dir = get_project_dirs(project_dir)
    img_path = img_path if os.path.isabs(img_path) else os.path.join(input_dir, img_path)
    img_path = os.path.abspath(img_path)
    if not os.path.isfile(img_path):
        raise FileNotFoundError(f"镜像文件不存在: {img_path}")

    label = os.path.splitext(os.path.basename(img_path))[0]
    _reject_git_path(img_path)
    _check_partition_label(label)
    if os.path.normcase(os.path.basename(os.path.realpath(img_path))) != os.path.normcase(os.path.basename(img_path)):
        raise ValueError(f"镜像符号链接与实际文件名不一致: {img_path}")
    img_type = gettype_mod.gettype(img_path)
    target_dir = os.path.join(decomp_dir, label)
    info_file = os.path.join(cfg_dir, f"{label}_info")

    if img_type == "sparse":
        print(f"> 检测到 Sparse 镜像，开始转换为 Raw: {os.path.basename(img_path)}", flush=True)
        raw_tmp = img_path + ".raw"
        _sparse_to_raw([img_path], raw_tmp)
        shutil.move(raw_tmp, img_path)
        img_type = gettype_mod.gettype(img_path)
        print(f"> 转换完成，识别内部格式: {img_type}", flush=True)

    img_size = os.path.getsize(img_path)

    if img_type == "ext":
        print(f"> 开始分解: {label}.img <ext>", flush=True)
        _clean_previous_decomp(decomp_dir, cfg_dir, label)
        extractor = imgextractor.Extractor()
        extractor.main(img_path, decomp_dir)
        print(f"> 分解完成: {target_dir}", flush=True)

    elif img_type == "erofs":
        print(f"> 开始分解: {label}.img <erofs>", flush=True)
        _clean_previous_decomp(decomp_dir, cfg_dir, label)
        run_cmd([resolve_tool("extract.erofs"), "-i", img_path, "-o", decomp_dir, "-x", "-f"])
        _normalize_extracted_configs(decomp_dir, label, img_size)
        print(f"> 分解完成: {target_dir}", flush=True)

    elif img_type == "f2fs":
        print(f"> 开始分解: {label}.img <f2fs>", flush=True)
        _clean_previous_decomp(decomp_dir, cfg_dir, label)
        if os.name == "nt":
            _extract_f2fs_windows(img_path, decomp_dir, label)
        else:
            run_cmd([resolve_tool("extract.f2fs"), "-o", decomp_dir, img_path])
        _normalize_extracted_configs(decomp_dir, label, img_size)
        file_ctx = os.path.join(cfg_dir, f"{label}_file_contexts")
        if os.path.isdir(target_dir) and os.path.isfile(file_ctx):
            fspatch_mod.filepatch(target_dir, file_ctx, for_f2fs=True)
        print(f"> 分解完成: {target_dir}", flush=True)

    elif img_type == "super":
        print(f"> 正在解析: {label}.img <super>", flush=True)
        lpunpack_mod.extract_super_partitions(img_path, input_dir, partition_names=None, slot_a_only=True)
        print(f"> super 分解完成，分区镜像位于: {input_dir}", flush=True)

    elif img_type == "kernel":
        print(f"> 开始分解: {label}.img <kernel>", flush=True)
        _clean_previous_decomp(decomp_dir, cfg_dir, label)
        os.makedirs(target_dir, exist_ok=True)
        copied_boot = os.path.join(target_dir, f"{label}.img")
        shutil.copy2(img_path, copied_boot)
        run_cmd([resolve_tool("magiskboot"), "unpack", "-h", f"{label}.img"], cwd=target_dir)

        ramdisk_cpio = os.path.join(target_dir, "ramdisk.cpio")
        ramdisk_type = "raw"
        if os.path.isfile(ramdisk_cpio):
            ramdisk_type = gettype_mod.decompres(ramdisk_cpio)
            print(f"> ramdisk 压缩格式: {ramdisk_type}", flush=True)
            if ramdisk_type != "raw":
                decomp_out = f"ramdisk.cpio.{ramdisk_type}"
                run_cmd([resolve_tool("magiskboot"), "decompress", "ramdisk.cpio", decomp_out], cwd=target_dir)
                shutil.move(os.path.join(target_dir, decomp_out), ramdisk_cpio)

            ramdisk_dir = os.path.join(target_dir, "ramdisk")
            os.makedirs(ramdisk_dir, exist_ok=True)
            if os.name == "nt":
                import ramdisk_newc
                metadata = ramdisk_newc.extract(Path(ramdisk_cpio), Path(ramdisk_dir))
                (Path(cfg_dir) / f"{label}_ramdisk.json").write_text(json.dumps(metadata), encoding="utf-8")
            else:
                run_cmd([resolve_tool("cpio"), "-d", "-F", "../ramdisk.cpio", "-i"], cwd=ramdisk_dir)
                backup_dir = os.path.join(ramdisk_dir, ".backup")
                if os.path.isdir(backup_dir):
                    run_cmd(["chmod", "-R", "+rw", backup_dir], check=False)

        imgextractor.appendf(f"kernel\n{ramdisk_type}", info_file)
        print(f"> 分解完成: {target_dir}", flush=True)

    else:
        raise ValueError(f"不支持分解的镜像格式: {os.path.basename(img_path)} <{img_type}>")

    if delete_src and os.path.isfile(img_path):
        print(f"> 删除源文件: {img_path}", flush=True)
        os.remove(img_path)


def command_extract(files: List[str], project_dir: str, delete_src: bool = False) -> Tuple[List[str], List[Tuple[str, str]]]:
    """Exact DNA-Android command_extract: reads from DNA_xx/input, unpacks into DNA_xx/decomp.
    Fault-tolerant for multi-file batches: skips failed files and continues remaining ones.
    """
    input_dir, _decomp_dir, _out_dir, _cfg_dir = get_project_dirs(project_dir)
    succeeded: List[str] = []
    failed: List[Tuple[str, str]] = []
    for raw_name in files:
        fname = raw_name.strip()
        if not fname:
            continue
        try:
            full_path = fname if os.path.isabs(fname) else os.path.join(input_dir, fname)
            sources_to_delete = []
            _reject_git_path(full_path)
            if os.path.normcase(full_path).endswith(".br"):
                print(f"> 开始分解 BR: {os.path.basename(full_path)}", flush=True)
                dat_path = full_path.rsplit(".", 1)[0]
                _run_codec(resolve_tool("brotli"), ["-d"], full_path, dat_path)
                sources_to_delete.append(full_path)
                full_path = dat_path

            if os.path.normcase(full_path).endswith(".dat"):
                base_prefix = full_path.rsplit(".", 2)[0]
                transfer_list = base_prefix + ".transfer.list"
                if not os.path.isfile(transfer_list):
                    raise FileNotFoundError(f"{os.path.basename(transfer_list)} 丢失，无法完成 DAT 分解")
                segments = []
                for segment in glob.iglob(glob.escape(full_path) + ".*"):
                    suffix = segment.rsplit(".", 1)[1]
                    if re.fullmatch(r"[1-9][0-9]*", suffix):
                        segments.append((int(suffix), segment))
                segments.sort()
                for expected, (number, _) in enumerate(segments, 1):
                    if number != expected:
                        raise ValueError(f"缺少 DAT 分段: {os.path.basename(full_path)}.{expected}")
                segment_paths = [path for _, path in segments]
                out_img = base_prefix + ".img"
                print(f"> 开始分解 DAT: {os.path.basename(full_path)} -> {os.path.basename(out_img)}", flush=True)
                sdat_mod.sdat2img(transfer_list, full_path, out_img, segments=segment_paths)
                sources_to_delete.extend([full_path, *segment_paths, transfer_list, base_prefix + ".patch.dat"])
                full_path = out_img

            extract_img_file(full_path, project_dir, delete_src=delete_src)
            if delete_src:
                for source in sources_to_delete:
                    if os.path.isfile(source):
                        os.remove(source)
            succeeded.append(os.path.basename(fname))
        except Exception as exc:
            failed.append((os.path.basename(fname), str(exc)))
            print(f"[ERROR] {os.path.basename(fname)} 分解失败，已跳过继续下一个: {exc}", file=sys.stderr, flush=True)
    return succeeded, failed


def _pack_kernel(source_dir: str, project_dir: str, out_dir: str, label: str, ramdisk_type: str) -> str:
    """Exact DNA-Android kernel/boot repacking algorithm."""
    print(f"> 开始合成：{label}.img <kernel>", flush=True)
    ramdisk_dir = os.path.join(source_dir, "ramdisk")
    if os.path.isdir(ramdisk_dir):
        cpio_bin = resolve_tool("cpio")
        # Exact DNA-Android command: find | sed 1d | cpio -H newc -R 0:0 -o -F ../ramdisk-new.cpio
        cmd = f"find . | sed '1d' | sed 's|^\\./||' | \"{cpio_bin}\" -H newc -R 0:0 -o -F ../ramdisk-new.cpio"
        new_cpio = os.path.join(source_dir, "ramdisk-new.cpio")
        orig_cpio = os.path.join(source_dir, "ramdisk.cpio")
        if os.name == "nt":
            import ramdisk_newc
            saved = Path(project_dir) / "decomp/config" / f"{label}_ramdisk.json"
            metadata = json.loads(saved.read_text(encoding="utf-8-sig")) if saved.is_file() else {}
            if not metadata and os.path.isfile(orig_cpio) and gettype_mod.decompres(orig_cpio) == "raw":
                metadata = ramdisk_newc.read_metadata(Path(orig_cpio))
            ramdisk_newc.pack(Path(ramdisk_dir), metadata, Path(new_cpio))
        else:
            run_cmd(["bash", "-c", cmd], cwd=ramdisk_dir)
        if os.path.isfile(new_cpio):
            if ramdisk_type and ramdisk_type != "raw":
                run_cmd([resolve_tool("magiskboot"), f"compress={ramdisk_type}", "ramdisk-new.cpio"], cwd=source_dir)
                matches = [p for p in glob.glob(os.path.join(source_dir, "ramdisk-new.cpio.*"))]
                if matches:
                    if os.path.isfile(orig_cpio):
                        os.remove(orig_cpio)
                    shutil.move(matches[0], orig_cpio)
                    if os.path.isfile(new_cpio):
                        os.remove(new_cpio)
                else:
                    shutil.move(new_cpio, orig_cpio)
            else:
                shutil.move(new_cpio, orig_cpio)

    run_cmd([resolve_tool("magiskboot"), "repack", f"{label}.img"], cwd=source_dir)
    new_boot = os.path.join(source_dir, "new-boot.img")
    if not os.path.isfile(new_boot):
        raise RuntimeError("magiskboot repack 失败，未生成 new-boot.img")
    out_img = os.path.join(out_dir, f"{label}.img")
    shutil.move(new_boot, out_img)
    print(f"> 打包完成，文件位于：{out_img}", flush=True)
    return out_img


def repack_directory(
    dir_name: str,
    project_dir: str,
    fs_type: str = "ext4",
    out_type: str = "img",
    rw_mode: int = 1,
    auto_size: int = 1,
    sparse_fmt: int = 0,
    br_level: int = 3,
    erofs_mode: str = "lz4hc",
    erofs_level: int = 8,
    f2fs_compress: int = 1,
    compress_ext4: int = 0,
    spare_percent: int = 1,
) -> str:
    """
    Repack a directory inside DNA_xx/decomp into DNA_xx/out (IMG, DAT, or BR).
    """
    spare_percent = max(1, min(10, int(spare_percent)))
    _input_dir, decomp_dir, out_dir, cfg_dir = get_project_dirs(project_dir)
    source_dir = dir_name if os.path.isabs(dir_name) else os.path.join(decomp_dir, dir_name)
    if not os.path.isdir(source_dir):
        raise FileNotFoundError(f"待打包目录不存在: {source_dir}")

    source_dir = os.path.abspath(source_dir)
    if os.path.dirname(source_dir) != os.path.abspath(decomp_dir):
        raise ValueError(f"分区必须是 decomp 的直接子目录: {source_dir}")
    label = os.path.basename(source_dir)
    _check_partition_label(label)
    _check_partition_tree(source_dir)
    out_img = os.path.join(out_dir, f"{label}.img")
    if os.path.isfile(out_img):
        os.remove(out_img)

    info_file = os.path.join(cfg_dir, f"{label}_info")
    info_lines = read_info_lines(info_file)

    # Check if this directory is an unpacked kernel/boot image
    if info_lines and info_lines[0] == "kernel":
        if out_type != "img":
            raise ValueError(f"内核镜像 {label} 仅支持合成为 IMG 格式")
        ramdisk_type = info_lines[1] if len(info_lines) > 1 else "raw"
        return _pack_kernel(source_dir, project_dir, out_dir, label, ramdisk_type)

    fsconfig = os.path.join(cfg_dir, f"{label}_fs_config")
    contexts = os.path.join(cfg_dir, f"{label}_file_contexts")

    # Patch fs_config & file_contexts (creates defaults if missing, preserves existing permissions)
    print(f"> 正在同步权限配置: {label}_fs_config & {label}_file_contexts", flush=True)
    permission_records = {} if os.name == 'nt' else None
    inode_count = fspatch_mod.fspatch(source_dir, fsconfig, records=permission_records) + 12
    inode_count = max(inode_count, 128)
    fspatch_mod.filepatch(source_dir, contexts, for_f2fs=(fs_type == "f2fs"))

    def run_packer(tool, args):
        with permission_args(source_dir, fsconfig, permission_records, fs_type) as options:
            run_cmd([resolve_tool(tool), *options, *args])

    if fs_type == "ext4":
        print(f"> 开始合成：{label}.img <ext4> (预留空间 {spare_percent}%)", flush=True)
        # System-as-root check matching DNA-Android
        if label == "system" and os.path.isfile(os.path.join(source_dir, "system", "build.prop")):
            mount_point = "/"
        else:
            mount_point = f"/{label}"

        orig_size = 0
        if info_lines and info_lines[0].isdigit():
            orig_size = int(info_lines[0])
        min_needed = get_ext4_min_size(source_dir, inode_count=inode_count)
        if auto_size == 1 or orig_size <= 0:
            target_size = get_dir_size(source_dir, spare_percent=spare_percent, inode_count=inode_count)
        elif orig_size < min_needed:
            expanded = get_dir_size(source_dir, spare_percent=spare_percent, inode_count=inode_count)
            print(
                f"> 原镜像大小 ({orig_size / 1048576:.2f} MB) 不足以容纳当前文件，自动扩容至 {expanded / 1048576:.2f} MB",
                flush=True,
            )
            target_size = expanded
        else:
            target_size = orig_size

        block_size = 4096
        blocks = math.ceil(target_size / block_size)
        e2fsdroid_args = [
            "-e",
            "-T",
            "1230768000",
            "-S",
            contexts,
            "-f",
            source_dir,
            "-a",
            f"/{label}",
        ]
        if rw_mode == 0:
            e2fsdroid_args.append("-s")
        e2fsdroid_args.append(out_img)

        max_attempts = 3
        for attempt in range(max_attempts):
            mke2fs_cmd = [
                resolve_tool("mke2fs"),
                "-O",
                "^has_journal,^metadata_csum,extent,huge_file,^flex_bg,^64bit,uninit_bg,dir_nlink,extra_isize",
                "-t",
                "ext4",
                "-b",
                str(block_size),
                "-L",
                label,
                "-I",
                "256",
                "-M",
                mount_point,
                "-N",
                str(inode_count),
                "-m",
                "0",
                "-F",
                out_img,
                str(blocks),
            ]
            try:
                run_cmd(mke2fs_cmd)
                run_packer("e2fsdroid", e2fsdroid_args)
                break
            except Exception as exc:
                if os.path.isfile(out_img):
                    os.remove(out_img)
                err_low = str(exc).lower()
                is_nospace = ("could not allocate block" in err_low) or ("no space left" in err_low)
                if is_nospace and attempt + 1 < max_attempts:
                    bump = max(blocks // 50, 512)  # +2% or +2 MiB
                    blocks += bump
                    print(
                        f"> 空间略紧，自动增加 {bump * block_size / 1048576:.2f} MB 后重试 ({attempt + 2}/{max_attempts})...",
                        flush=True,
                    )
                    continue
                raise

        if compress_ext4 == 1:
            print(f"> 压缩 EXT4 镜像空间: {label}.img", flush=True)
            try:
                run_cmd([resolve_tool("resize2fs"), "-M", out_img])
            except Exception:
                if os.path.isfile(out_img):
                    os.remove(out_img)
                raise

    elif fs_type == "erofs":
        print(f"> 开始合成: {label}.img <erofs>", flush=True)
        z_arg = f"-z{erofs_mode}" if erofs_mode == "lz4" else f"-z{erofs_mode},{erofs_level}"
        mkerofs_args = [
            "-T",
            "1230768000",
            z_arg,
            f"--mount-point=/{label}",
            f"--file-contexts={contexts}",
            out_img,
            source_dir,
        ]
        try:
            run_packer("mkfs.erofs", mkerofs_args)
        except Exception:
            if os.path.isfile(out_img):
                os.remove(out_img)
            raise

    elif fs_type == "f2fs":
        print(f"> 开始合成: {label}.img <f2fs>", flush=True)
        # F2FS requires minimum ~52MB for valid Android layout with project_quota+compression
        f2size = max(get_dir_size(source_dir, spare_percent=spare_percent, inode_count=inode_count) + 18489344, 67108864)
        # Align to 4096
        f2size = math.ceil(f2size / 4096) * 4096
        mkf2fs_cmd = [
            resolve_tool("mkfs.f2fs"),
            "-f",
            "-g",
            "android",
            "-l",
            label,
            "-O",
            "project_quota,extra_attr",
            "-O",
            "compression,extra_attr",
            "-O",
            "ro",
            "-w",
            "4096",
            out_img,
        ]
        sload_args = [
            "-T",
            "1230768000",
            "-s",
            contexts,
            "-f",
            source_dir,
            "-t",
            f"/{label}",
        ]
        if f2fs_compress:
            sload_args.append("-c")
        sload_args.append(out_img)
        try:
            for attempt in range(2):
                with open(out_img, "wb") as image:
                    image.truncate(f2size)
                run_cmd(mkf2fs_cmd)
                try:
                    run_packer("sload.f2fs", sload_args)
                    break
                except RuntimeError as exc:
                    # sload can exhaust free blocks reserved by mkfs in a nearly full image.
                    # Match its allocator diagnostic; host write and permission errors must propagate.
                    if attempt or not re.search(r"\[reserve_new_block:\s*\d+\]\s+Not enough space\b", str(exc)):
                        raise
                    mib = 1024 * 1024
                    growth = min(256, max(32, math.ceil(f2size / (8 * mib)))) * mib
                    f2size += growth
                    print(f"> F2FS 镜像空间不足，增加 {growth // mib} MiB 后重新格式化并打包", flush=True)
        except Exception:
            if os.path.isfile(out_img):
                os.remove(out_img)
            raise
    else:
        raise ValueError(f"不支持的文件系统打包方式: {fs_type}")

    if not os.path.isfile(out_img):
        raise RuntimeError(f"打包失败，未生成镜像文件: {out_img}")

    # Post-processing: raw/sparse IMG, or DAT, or BR
    if out_type == "img":
        if sparse_fmt == 1:
            print(f"> 转换为 Sparse 线刷格式: {label}.img", flush=True)
            s_tmp = out_img + ".s"
            run_cmd([resolve_tool("img2simg"), out_img, s_tmp])
            shutil.move(s_tmp, out_img)
        print(f"> 打包完成，文件位于：{out_img}", flush=True)
        return out_img

    # For DAT or BR: must convert raw img -> sparse first, then img2sdat
    s_tmp = out_img + ".s"
    print(f"> 转换为 Sparse 中间格式: {label}.img", flush=True)
    run_cmd([resolve_tool("img2simg"), out_img, s_tmp])
    os.remove(out_img)

    print(f"> 开始转换: {label}.new.dat", flush=True)
    newdat, transfer_list, patch_dat = sdat_mod.img2sdat(s_tmp, out_dir, label)
    if os.path.isfile(s_tmp):
        os.remove(s_tmp)

    if out_type == "dat":
        print(f"> 打包完成，文件位于：{newdat}", flush=True)
        return newdat

    if out_type == "br":
        newbr = newdat + ".br"
        print(f"> 开始转换: {label}.new.dat.br (压缩等级 {br_level})", flush=True)
        _run_codec(resolve_tool("brotli"), ["-q", str(br_level)], newdat, newbr)
        if os.path.isfile(newdat):
            os.remove(newdat)
        print(f"> 打包完成，文件位于：{newbr}", flush=True)
        return newbr

    raise ValueError(f"不支持的输出类型: {out_type}")


def command_lpmake(
    images: List[str],
    project_dir: str,
    super_type: str,
    sparse_fmt: int,
    super_size_gb: float,
    super_group: str,
    source_dir_name: str = "input",
) -> str:
    """Exact DNA-Android command_lpmake algorithm: reads images from DNA_xx/input or DNA_xx/out, outputs DNA_xx/out/super.img."""
    input_dir, _decomp_dir, out_dir, _cfg_dir = get_project_dirs(project_dir)
    src_dir = out_dir if source_dir_name == "out" else input_dir
    out_super = os.path.join(out_dir, "super.img")

    super_size = int(super_size_gb * 1073741824)
    super_size = (super_size // 4096) * 4096

    cmd = [resolve_tool("lpmake"), "--metadata-size", "65536", "--super-name", "super"]
    if sparse_fmt == 1:
        cmd.append("--sparse")

    group_size = 0
    part_args: List[str] = []
    seen_names = set()

    for raw_item in images:
        fname = raw_item.strip()
        if not fname:
            continue
        img_path = fname if os.path.isabs(fname) else os.path.join(src_dir, fname)
        if not os.path.isfile(img_path):
            raise FileNotFoundError(f"未发现镜像文件: {img_path}")
        itype = gettype_mod.gettype(img_path)
        disp_type = gettype_mod.gettype_display(img_path)
        if not _is_logical_fs_display(disp_type):
            raise ValueError(f"不支持打包进 super.img 的格式: {os.path.basename(img_path)} <{disp_type}>")
        if itype == "sparse":
            print(f"> 转换 Sparse 镜像为 Raw: {os.path.basename(img_path)}", flush=True)
            tmp_raw = img_path + ".raw"
            _sparse_to_raw([img_path], tmp_raw)
            shutil.move(tmp_raw, img_path)

        base_name = os.path.splitext(os.path.basename(img_path))[0]
        if base_name.endswith("_b"):
            continue
        part_name = base_name[:-2] if base_name.endswith("_a") else base_name
        if part_name in seen_names:
            continue
        seen_names.add(part_name)

        size_a = os.path.getsize(img_path)
        if super_type == "AB":
            img_b = os.path.join(src_dir, f"{part_name}_b.img")
            part_args += [
                "--partition",
                f"{part_name}_a:none:{size_a}:{super_group}_a",
                "--image",
                f"{part_name}_a={img_path}",
            ]
            group_size += size_a
            if os.path.isfile(img_b):
                btype = gettype_mod.gettype(img_b)
                if btype == "sparse":
                    tmp_raw_b = img_b + ".raw"
                    _sparse_to_raw([img_b], tmp_raw_b)
                    shutil.move(tmp_raw_b, img_b)
                size_b = os.path.getsize(img_b)
                part_args += [
                    "--partition",
                    f"{part_name}_b:none:{size_b}:{super_group}_b",
                    "--image",
                    f"{part_name}_b={img_b}",
                ]
                group_size += size_b
            else:
                part_args += ["--partition", f"{part_name}_b:none:0:{super_group}_b"]
        elif super_type == "VAB":
            part_args += [
                "--partition",
                f"{part_name}_a:none:{size_a}:{super_group}_a",
                "--image",
                f"{part_name}_a={img_path}",
                "--partition",
                f"{part_name}_b:none:0:{super_group}_b",
            ]
            group_size += size_a
        else:  # A (a_only)
            part_args += [
                "--partition",
                f"{part_name}:none:{size_a}:{super_group}",
                "--image",
                f"{part_name}={img_path}",
            ]
            group_size += size_a

    if not part_args:
        raise ValueError("未选择任何有效的分区镜像")
    # Reserve 1MB for metadata overhead
    if group_size + 1048576 > super_size:
        raise ValueError(
            f"所选镜像总大小 ({lpunpack_mod.format_size(group_size)}) 超过 super.img 总大小 ({super_size_gb} GB)，无法完成打包！"
        )

    cmd += ["--device", f"super:{super_size}"]
    if super_type in ("AB", "VAB"):
        cmd += [
            "--metadata-slots",
            "3",
            "--group",
            f"{super_group}_a:{super_size - 1048576}",
            "--group",
            f"{super_group}_b:{super_size - 1048576}",
        ]
        if super_type == "VAB":
            cmd.append("--virtual-ab")
    else:
        cmd += [
            "--metadata-slots",
            "2",
            "--group",
            f"{super_group}:{super_size - 1048576}",
        ]

    cmd += part_args
    cmd += ["-F", "--output", out_super]
    print(f"> 开始合成：super.img (类型={super_type}, 格式={'sparse' if sparse_fmt else 'raw'}, 大小={super_size_gb}G)", flush=True)
    run_cmd(cmd)
    print(f"> 打包完成，文件位于：{out_super}", flush=True)
    return out_super


def command_img_simg(files: List[str], project_dir: str, delete_src: bool = False, source_dir_name: str = "input") -> None:
    """Exact DNA-Android img_ov_simg.sh logic: reads from input/out, writes to out (safe in-place swap when source==out)."""
    input_dir, _decomp_dir, out_dir, _cfg_dir = get_project_dirs(project_dir)
    src_dir = out_dir if source_dir_name == "out" else input_dir
    for fname in files:
        fname = fname.strip()
        if not fname:
            continue
        src = fname if os.path.isabs(fname) else os.path.join(src_dir, fname)
        bname = os.path.basename(src)
        dst = os.path.join(out_dir, bname)
        in_place = os.path.abspath(src) == os.path.abspath(dst)
        actual_dst = (dst + ".conv.tmp") if in_place else dst
        itype = gettype_mod.gettype(src)
        disp_type = gettype_mod.gettype_display(src)
        if not _is_simg_convertible_display(disp_type):
            print(f"> 不支持转换：{bname} <{disp_type}>", flush=True)
            continue
        if itype in ("ext", "erofs", "f2fs", "super"):
            print(f"> Raw -> Sparse 开始转换：{bname} <{itype}>", flush=True)
            run_cmd([resolve_tool("img2simg"), src, actual_dst])
        elif itype == "sparse":
            print(f"> Sparse -> Raw 开始转换：{bname} <{disp_type}>", flush=True)
            _sparse_to_raw([src], actual_dst)
        else:
            print(f"> 不支持转换：{bname} <{disp_type}>", flush=True)
            continue
        if in_place:
            shutil.move(actual_dst, dst)
        elif delete_src and os.path.isfile(src):
            print(f"> 删除源文件：{bname}", flush=True)
            os.remove(src)
        print(f"> 转换完成：{dst}", flush=True)


def command_img_dat_br(
    files: List[str], project_dir: str, out_type: str, br_level: int = 3, delete_src: bool = False, source_dir_name: str = "input"
) -> None:
    """Exact DNA-Android command_convert logic: reads from input/out, writes to out."""
    input_dir, _decomp_dir, out_dir, _cfg_dir = get_project_dirs(project_dir)
    src_dir = out_dir if source_dir_name == "out" else input_dir
    for fname in files:
        fname = fname.strip()
        if not fname:
            continue
        src = fname if os.path.isabs(fname) else os.path.join(src_dir, fname)
        label = os.path.splitext(os.path.basename(src))[0]
        itype = gettype_mod.gettype(src)
        disp_type = gettype_mod.gettype_display(src)
        if not _is_logical_fs_display(disp_type):
            raise ValueError(f"不支持 img-dat-br 转换（仅支持 ext/erofs/f2fs 逻辑分区）: {os.path.basename(src)} <{disp_type}>")

        sparse_src = src
        temp_sparse = None
        if itype != "sparse":
            temp_sparse = os.path.join(out_dir, f"{label}.img.s")
            print(f"> 转为 Sparse: {os.path.basename(src)}", flush=True)
            run_cmd([resolve_tool("img2simg"), src, temp_sparse])
            sparse_src = temp_sparse

        print(f"> 开始转换: {label}.new.dat", flush=True)
        newdat, _, _ = sdat_mod.img2sdat(sparse_src, out_dir, label)
        if temp_sparse and os.path.isfile(temp_sparse):
            os.remove(temp_sparse)

        if out_type == "br":
            newbr = newdat + ".br"
            print(f"> 开始转换: {label}.new.dat.br (等级 {br_level})", flush=True)
            _run_codec(resolve_tool("brotli"), ["-q", str(br_level)], newdat, newbr)
            if os.path.isfile(newdat):
                os.remove(newdat)
            print(f"> 转换完成：{newbr}", flush=True)
        else:
            print(f"> 转换完成：{newdat}", flush=True)

        if delete_src and os.path.isfile(src):
            print(f"> 删除源文件：{src}", flush=True)
            os.remove(src)


def command_zst_img(files: List[str], project_dir: str, level: int = 3, delete_src: bool = False, source_dir_name: str = "input") -> None:
    """Exact DNA-Android zstd_img.sh logic: reads from input/out, writes to out."""
    input_dir, _decomp_dir, out_dir, _cfg_dir = get_project_dirs(project_dir)
    src_dir = out_dir if source_dir_name == "out" else input_dir
    zstd_bin = resolve_tool("zstd")
    for fname in files:
        fname = fname.strip()
        if not fname:
            continue
        src = fname if os.path.isabs(fname) else os.path.join(src_dir, fname)
        bname = os.path.basename(src)
        if not os.path.isfile(src):
            raise FileNotFoundError(f"文件不存在: {src}")
        if os.path.normcase(bname).endswith((".zst", ".zstd")):
            stem = bname.rsplit(".", 1)[0]
            if not os.path.normcase(stem).endswith(".img"):
                stem += ".img"
            dst = os.path.join(out_dir, stem)
            print(f"> 开始解压 ZSTD: {bname} -> {stem}", flush=True)
            _run_codec(zstd_bin, ["-d"], src, dst)
            print(f"> 解压完成：{dst}", flush=True)
        elif os.path.normcase(bname).endswith(".img"):
            dst = os.path.join(out_dir, f"{bname}.zst")
            print(f"> 开始压缩 ZSTD: {bname} (等级 {level})", flush=True)
            _run_codec(zstd_bin, [f"-{level}", "-T0", f"--stream-size={os.path.getsize(src)}"], src, dst)
            print(f"> 压缩完成：{dst}", flush=True)
        else:
            print(f"> 跳过不支持的文件: {bname}", flush=True)
            continue
        if delete_src and os.path.isfile(src):
            print(f"> 删除源文件: {bname}", flush=True)
            os.remove(src)


def command_merge_sparse(prefixes: List[str], project_dir: str, delete_src: bool = False) -> None:
    """Exact DNA-Android merge_superchunk.sh logic: reads from DNA_xx/input, writes to DNA_xx/out."""
    input_dir, _decomp_dir, out_dir, _cfg_dir = get_project_dirs(project_dir)
    for prefix in prefixes:
        prefix = prefix.strip()
        if not prefix:
            continue
        pat = re.compile(rf"^{re.escape(prefix)}\.(\d+)$")
        matched: List[Tuple[int, str]] = []
        for entry in os.listdir(input_dir):
            full = os.path.join(input_dir, entry)
            if os.path.isfile(full):
                m = pat.match(entry)
                if m:
                    matched.append((int(m.group(1)), full))
        matched.sort(key=lambda x: x[0])
        if not matched:
            raise FileNotFoundError(f"未找到前缀为 {prefix} 的分段文件")
        chunk_files = [p for _, p in matched]
        out_name = prefix if os.path.normcase(prefix).endswith(".img") else f"{prefix}.img"
        dst = os.path.join(out_dir, out_name)
        print(f"> 开始合并 {len(chunk_files)} 个 Sparse 分段到：{dst}", flush=True)
        _sparse_to_raw(chunk_files, dst)
        print(f"> 合并完成：{dst}", flush=True)
        if delete_src:
            for cf in chunk_files:
                if os.path.isfile(cf):
                    os.remove(cf)
            print(f"> 已删除 {len(chunk_files)} 个分段源文件", flush=True)


def command_scan(project_dir: str, kind: str) -> None:
    """Scan DNA_xx/input, DNA_xx/decomp, or DNA_xx/out."""
    input_dir, decomp_dir, out_dir, cfg_dir = get_project_dirs(project_dir)
    items = []

    if kind == "dir":
        for name in sorted(os.listdir(decomp_dir)):
            if name.casefold() in ("config", ".git"):
                continue
            full = os.path.join(decomp_dir, name)
            if os.path.isdir(full) and not os.path.islink(full):
                info_lines = read_info_lines(os.path.join(cfg_dir, f"{name}_info"))
                tag = "kernel" if (info_lines and info_lines[0] == "kernel") else ""
                items.append({"value": name, "label": name, "extra": tag})
    elif kind == "br":
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".br"):
                items.append({"value": name, "label": name})
    elif kind == "dat":
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".new.dat"):
                items.append({"value": name, "label": name})
    elif kind == "img":
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".img"):
                itype = gettype_mod.gettype_display(full)
                items.append({"value": name, "label": f"{name} ({itype})", "extra": itype})
    elif kind in ("logical_in", "logical_out", "out_img"):
        scan_dir = input_dir if kind == "logical_in" else out_dir
        for name in sorted(os.listdir(scan_dir)):
            full = os.path.join(scan_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".img"):
                if os.path.normcase(name) == "super.img":
                    continue
                itype = gettype_mod.gettype_display(full)
                if not _is_logical_fs_display(itype):
                    continue
                items.append({"value": name, "label": f"{name} ({itype})", "extra": itype})
    elif kind in ("simg_in", "simg_out", "out_all_img"):
        scan_dir = input_dir if kind == "simg_in" else out_dir
        for name in sorted(os.listdir(scan_dir)):
            full = os.path.join(scan_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".img"):
                itype = gettype_mod.gettype_display(full)
                if not _is_simg_convertible_display(itype):
                    continue
                items.append({"value": name, "label": f"{name} ({itype})", "extra": itype})
    elif kind == "super":
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith(".img"):
                itype = gettype_mod.gettype_display(full)
                if "super" in itype or os.path.normcase(name) == "super.img":
                    items.append({"value": name, "label": f"{name} ({itype})", "extra": itype})
    elif kind == "zst_img":
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith((".zst", ".zstd", ".img")):
                items.append({"value": name, "label": name})
    elif kind == "out_zst_img":
        for name in sorted(os.listdir(out_dir)):
            full = os.path.join(out_dir, name)
            if os.path.isfile(full) and os.path.normcase(name).endswith((".zst", ".zstd", ".img")):
                items.append({"value": name, "label": name})
    elif kind == "split_sparse":
        groups = {}
        pat = re.compile(r"^(.+)\.(\d+)$")
        for name in sorted(os.listdir(input_dir)):
            full = os.path.join(input_dir, name)
            if os.path.isfile(full):
                m = pat.match(name)
                if m:
                    prefix = m.group(1)
                    groups[prefix] = groups.get(prefix, 0) + 1
        for prefix, cnt in sorted(groups.items()):
            items.append({"value": prefix, "label": f"{prefix} [{cnt}]"})

    print(json.dumps(items, ensure_ascii=False))


def main() -> int:
    parser = argparse.ArgumentParser(prog="dna_cli", description="DNA-desktop Core Engine")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_gt = sub.add_parser("gettype")
    p_gt.add_argument("image")

    p_scan = sub.add_parser("scan")
    p_scan.add_argument("project")
    p_scan.add_argument(
        "kind",
        choices=[
            "dir", "br", "dat", "img",
            "logical_in", "logical_out", "simg_in", "simg_out",
            "out_img", "out_all_img", "super", "zst_img", "out_zst_img", "split_sparse",
        ],
    )

    p_pl = sub.add_parser("payload-list")
    p_pl.add_argument("source")

    p_pe = sub.add_parser("payload-extract")
    p_pe.add_argument("source")
    p_pe.add_argument("--project", required=True)
    p_pe.add_argument("--partitions", default="")
    p_pe.add_argument("--auto", type=int, default=0)

    p_ext = sub.add_parser("extract")
    p_ext.add_argument("files")
    p_ext.add_argument("--project", required=True)
    p_ext.add_argument("--delete", type=int, default=0)

    p_lpl = sub.add_parser("lpunpack-list")
    p_lpl.add_argument("file")

    p_lpu = sub.add_parser("lpunpack")
    p_lpu.add_argument("file")
    p_lpu.add_argument("--project", required=True)
    p_lpu.add_argument("--partitions", default="")
    p_lpu.add_argument("--delete", type=int, default=0)
    p_lpu.add_argument("--auto", type=int, default=0)

    p_rep = sub.add_parser("repack")
    p_rep.add_argument("dirs")
    p_rep.add_argument("--project", required=True)
    p_rep.add_argument("--fs", choices=["ext4", "erofs", "f2fs"], default="ext4")
    p_rep.add_argument("--out-type", choices=["img", "dat", "br"], default="img")
    p_rep.add_argument("--read", type=int, default=1)
    p_rep.add_argument("--auto-size", type=int, default=1)
    p_rep.add_argument("--format", type=int, default=0)
    p_rep.add_argument("--br-level", type=int, default=3)
    p_rep.add_argument("--erofs-mode", choices=["lz4hc", "lz4", "lzma"], default="lz4hc")
    p_rep.add_argument("--erofs-level", type=int, default=8)
    p_rep.add_argument("--f2fs-compress", type=int, default=1)
    p_rep.add_argument("--compress-ext4", type=int, default=0)
    p_rep.add_argument("--spare-percent", type=int, default=1)

    p_lpm = sub.add_parser("lpmake")
    p_lpm.add_argument("images")
    p_lpm.add_argument("--project", required=True)
    p_lpm.add_argument("--type", choices=["A", "AB", "VAB"], default="VAB")
    p_lpm.add_argument("--format", type=int, default=1)
    p_lpm.add_argument("--super-size", type=float, default=8.5)
    p_lpm.add_argument("--super-group", default="qti_dynamic_partitions")
    p_lpm.add_argument("--source-dir", choices=["input", "out"], default="input")

    p_is = sub.add_parser("img-simg")
    p_is.add_argument("files")
    p_is.add_argument("--project", required=True)
    p_is.add_argument("--delete", type=int, default=0)
    p_is.add_argument("--source-dir", choices=["input", "out"], default="input")

    p_idb = sub.add_parser("img-dat-br")
    p_idb.add_argument("files")
    p_idb.add_argument("--project", required=True)
    p_idb.add_argument("--type", choices=["dat", "br"], default="dat")
    p_idb.add_argument("--br-level", type=int, default=3)
    p_idb.add_argument("--delete", type=int, default=0)
    p_idb.add_argument("--source-dir", choices=["input", "out"], default="input")

    p_zst = sub.add_parser("zst-img")
    p_zst.add_argument("files")
    p_zst.add_argument("--project", required=True)
    p_zst.add_argument("--level", type=int, default=3)
    p_zst.add_argument("--delete", type=int, default=0)
    p_zst.add_argument("--source-dir", choices=["input", "out"], default="input")

    p_ms = sub.add_parser("merge-sparse")
    p_ms.add_argument("prefixes")
    p_ms.add_argument("--project", required=True)
    p_ms.add_argument("--delete", type=int, default=0)

    args = parser.parse_args()

    try:
        if args.cmd == "gettype":
            print(gettype_mod.gettype_display(args.image))
        elif args.cmd == "scan":
            command_scan(args.project, args.kind)
        elif args.cmd == "payload-list":
            items = payload_dumper.list_payload_partitions(args.source)
            print(json.dumps(items, ensure_ascii=False))
        elif args.cmd == "payload-extract":
            input_dir, _decomp_dir, _out_dir, _cfg_dir = get_project_dirs(args.project)
            parts = [p.strip() for p in args.partitions.split(",") if p.strip()] or None
            extracted = payload_dumper.extract_payload_partitions(args.source, input_dir, parts)
            if args.auto == 1:
                for img in extracted:
                    extract_img_file(img, args.project, delete_src=False)
        elif args.cmd == "extract":
            files = [f.strip() for f in args.files.split(",") if f.strip()]
            ok_list, fail_list = command_extract(files, args.project, delete_src=(args.delete == 1))
            if len(files) > 1 or fail_list:
                if ok_list:
                    print(f"> 分解成功 ({len(ok_list)}): {', '.join(ok_list)}", flush=True)
                if fail_list:
                    print(
                        f"[ERROR] 分解失败 ({len(fail_list)}): {', '.join(name for name, _ in fail_list)}",
                        file=sys.stderr,
                        flush=True,
                    )
            if fail_list:
                return 1
        elif args.cmd == "lpunpack-list":
            items = lpunpack_mod.list_super_partitions(args.file)
            print(json.dumps(items, ensure_ascii=False))
        elif args.cmd == "lpunpack":
            input_dir, _decomp_dir, _out_dir, _cfg_dir = get_project_dirs(args.project)
            super_src = args.file if os.path.isabs(args.file) else os.path.join(input_dir, args.file)
            parts = [p.strip() for p in args.partitions.split(",") if p.strip()] or None
            extracted = lpunpack_mod.extract_super_partitions(
                super_src, input_dir, partition_names=parts, slot_a_only=False
            )
            if args.delete == 1 and os.path.isfile(super_src):
                print(f"> 删除源文件: {super_src}", flush=True)
                os.remove(super_src)
            if args.auto == 1:
                for img in extracted:
                    extract_img_file(img, args.project, delete_src=False)
        elif args.cmd == "repack":
            dirs = [d.strip() for d in args.dirs.split(",") if d.strip()]
            ok_list: List[str] = []
            fail_list: List[Tuple[str, str]] = []
            for d in dirs:
                try:
                    repack_directory(
                        dir_name=d,
                        project_dir=args.project,
                        fs_type=args.fs,
                        out_type=args.out_type,
                        rw_mode=args.read,
                        auto_size=args.auto_size,
                        sparse_fmt=args.format,
                        br_level=args.br_level,
                        erofs_mode=args.erofs_mode,
                        erofs_level=args.erofs_level,
                        f2fs_compress=args.f2fs_compress,
                        compress_ext4=args.compress_ext4,
                        spare_percent=args.spare_percent,
                    )
                    ok_list.append(d)
                except Exception as exc:
                    fail_list.append((d, str(exc)))
                    print(
                        f"[ERROR] 分区 {d} 打包失败，已跳过继续下一个: {exc}",
                        file=sys.stderr,
                        flush=True,
                    )
            if len(dirs) > 1 or fail_list:
                if ok_list:
                    print(f"> 打包成功 ({len(ok_list)}): {', '.join(ok_list)}", flush=True)
                if fail_list:
                    print(
                        f"[ERROR] 打包失败 ({len(fail_list)}): {', '.join(name for name, _ in fail_list)}",
                        file=sys.stderr,
                        flush=True,
                    )
            if fail_list:
                return 1
        elif args.cmd == "lpmake":
            imgs = [i.strip() for i in args.images.split(",") if i.strip()]
            command_lpmake(
                images=imgs,
                project_dir=args.project,
                super_type=args.type,
                sparse_fmt=args.format,
                super_size_gb=args.super_size,
                super_group=args.super_group,
                source_dir_name=args.source_dir,
            )
        elif args.cmd == "img-simg":
            files = [f.strip() for f in args.files.split(",") if f.strip()]
            command_img_simg(files, args.project, delete_src=(args.delete == 1), source_dir_name=args.source_dir)
        elif args.cmd == "img-dat-br":
            files = [f.strip() for f in args.files.split(",") if f.strip()]
            command_img_dat_br(
                files,
                args.project,
                out_type=args.type,
                br_level=args.br_level,
                delete_src=(args.delete == 1),
                source_dir_name=args.source_dir,
            )
        elif args.cmd == "zst-img":
            files = [f.strip() for f in args.files.split(",") if f.strip()]
            command_zst_img(files, args.project, level=args.level, delete_src=(args.delete == 1), source_dir_name=args.source_dir)
        elif args.cmd == "merge-sparse":
            prefixes = [p.strip() for p in args.prefixes.split(",") if p.strip()]
            command_merge_sparse(prefixes, args.project, delete_src=(args.delete == 1))
        return 0
    except Exception as exc:
        print(f"[ERROR] {exc}", file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
