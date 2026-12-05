#!/usr/bin/env python3
"""
End-to-end verification suite for installed DNA-desktop-linux (/usr/local/DNA).
Set DNA_TEST_INSTALL_PREFIX to an extracted package root to test without installation.
Verifies strict DNA_xx/{input, decomp, out} layout + all formats + GUI smoke test.
"""
import gzip
import http.server
import json
import lzma
import os
from pathlib import Path
import re
import shutil
import signal
import socketserver
import struct
import subprocess
import sys
import tempfile
import threading
import time
import zipfile

INSTALL_PREFIX = os.path.abspath(os.environ.get("DNA_TEST_INSTALL_PREFIX", "/"))
INSTALL_DIR = os.path.join(INSTALL_PREFIX, "usr/local/DNA")
ENGINE_DIR = os.path.join(INSTALL_DIR, "engine")
INSTALLED_CLI = os.path.join(ENGINE_DIR, "dna_cli.py")
INSTALLED_TOOLS = os.path.join(INSTALL_DIR, "tools")
INSTALLED_GUI = os.path.join(INSTALL_DIR, "DNA-desktop-linux")
INSTALLED_LAUNCHER = os.path.join(INSTALL_PREFIX, "usr/local/bin/DNA")
HOME = os.path.expanduser("~")
DNA_ROOT = os.path.join(HOME, "DNA")
DNA_CFG = os.path.join(HOME, ".DNA")


def run_cli(*args):
    env = os.environ.copy()
    env["DNA_TOOLS_DIR"] = INSTALLED_TOOLS
    env["PATH"] = f"{INSTALLED_TOOLS}:{env.get('PATH', '')}"
    p = subprocess.run(["python3", "-u", INSTALLED_CLI, *args], env=env, capture_output=True, text=True)
    if p.returncode != 0:
        print(f"FAIL: dna_cli {' '.join(args)}")
        print("STDOUT:\n" + p.stdout)
        print("STDERR:\n" + p.stderr)
        raise SystemExit(1)
    return p.stdout


def verify_unicode_repack(project, fs):
    project = Path(project)
    config = project / "decomp" / "config"
    config.mkdir(parents=True, exist_ok=True)
    label = f"locale_{fs}"
    tree = project / "decomp" / label
    (tree / "语言 资源" / "简体").mkdir(parents=True)
    samples = {
        "中文.txt": "你好".encode(),
        "新建": b"first word only",
        "新建 文本文档.txt": b"original document",
        "新建 文本文档 (2).txt": b"second document with punctuation",
        "语言 资源/简体/版本 2026 12 0640.txt": bytes(range(256)),
    }
    for name, content in samples.items():
        (tree / name).write_bytes(content)
    link = "中文 链接"
    target = "新建 文本文档 (2).txt"
    (tree / link).symlink_to(target)

    permissions = {}
    contexts = {}
    for i, name in enumerate([*samples, "语言 资源", "语言 资源/简体", link]):
        mode = "0777" if name == link else "0750" if (tree / name).is_dir() else "0640"
        permissions[name] = f"{1001 + i} {2002 + i} {mode}"
        contexts[name] = f"u:object_r:dna_test_{i}_file:s0"
    (config / f"{label}_fs_config").write_text(
        "".join(f"{label}/{name}\t{attrs}\n" for name, attrs in permissions.items()), encoding="utf-8-sig"
    )
    (config / f"{label}_file_contexts").write_text(
        "".join(f"/{label}/{name} {ctx}\n" for name, ctx in contexts.items()), encoding="utf-8-sig"
    )

    run_cli("repack", label, "--project", str(project), "--fs", fs, "--format", "0")
    restored_label = f"restored_{fs}"
    image = project / "input" / f"{restored_label}.img"
    shutil.copyfile(project / "out" / f"{label}.img", image)
    run_cli("extract", image.name, "--project", str(project))
    restored = project / "decomp" / restored_label
    for name, content in samples.items():
        assert (restored / name).read_bytes() == content, (fs, name)
    assert os.readlink(restored / link) == target, (fs, link)

    # Extractors can write literal paths mixed with escaped punctuation. Repacking
    # the extracted tree exercises consumption of those exact permission and label records.
    run_cli("repack", restored_label, "--project", str(project), "--fs", fs, "--format", "0")
    fs_lines = (config / f"{restored_label}_fs_config").read_text(encoding="utf-8").splitlines()
    context_lines = (config / f"{restored_label}_file_contexts").read_bytes().splitlines()
    for name, attrs in permissions.items():
        entry = f"{restored_label}/{name} {attrs}"
        assert any(line == entry or line.startswith(entry + " ") for line in fs_lines), (fs, name, attrs)
        path = f"/{restored_label}/{name}".encode("utf-8")
        expected = contexts[name].encode("ascii")
        assert any(
            value == expected and re.fullmatch(pattern, path)
            for pattern, value in (line.rsplit(None, 1) for line in context_lines if line.strip())
        ), (fs, name, expected)
    print(f"  [OK] {fs}: Chinese names, spaces, numeric components, symlink and Android metadata.")


def main():
    print("=== [1] Verify Installed Package Layout ===")
    assert os.path.isfile(INSTALLED_GUI) and os.access(INSTALLED_GUI, os.X_OK)
    assert os.path.isfile(INSTALLED_LAUNCHER) and os.access(INSTALLED_LAUNCHER, os.X_OK)
    assert os.path.isfile(INSTALLED_CLI)
    for tool in (
        "mke2fs", "e2fsdroid", "resize2fs", "mkfs.erofs", "extract.erofs",
        "mkfs.f2fs", "sload.f2fs", "extract.f2fs", "lpmake", "magiskboot",
        "simg2img", "img2simg", "brotli", "zstd", "cpio", "busybox"
    ):
        tpath = os.path.join(INSTALLED_TOOLS, tool)
        assert os.path.isfile(tpath) and os.access(tpath, os.X_OK), f"Missing tool: {tpath}"
    print(f"  [OK] {INSTALL_DIR}, launcher and 16 x86_64 tools verified.")

    sys.path.insert(0, ENGINE_DIR)
    import update_metadata_pb2 as um

    os.makedirs(DNA_ROOT, exist_ok=True)
    os.makedirs(os.path.join(DNA_CFG, "plugins"), exist_ok=True)
    proj = os.path.join(DNA_ROOT, "DNA_e2e_autotest")
    if os.path.exists(proj):
        shutil.rmtree(proj)
    inp = os.path.join(proj, "input")
    dec = os.path.join(proj, "decomp")
    out_d = os.path.join(proj, "out")
    os.makedirs(inp, exist_ok=True)
    os.makedirs(os.path.join(dec, "sysdemo/bin"), exist_ok=True)
    os.makedirs(out_d, exist_ok=True)

    with open(os.path.join(dec, "sysdemo/build.prop"), "w") as f:
        f.write("ro.build.version.release=15\nro.product.model=DNA-Test\n")
    with open(os.path.join(dec, "sysdemo/bin/app"), "w") as f:
        f.write("#!/bin/sh\necho ok\n")
    os.symlink("build.prop", os.path.join(dec, "sysdemo/prop_link"))

    tmp_http = tempfile.mkdtemp(prefix="dna_http_")
    try:
        print("=== [2] Verify EXT4 / EROFS / F2FS (input -> decomp -> out) + Permissions ===")
        # Verify scan dir finds decomp/sysdemo without "(含权限配置)"
        scan_dirs = json.loads(run_cli("scan", proj, "dir"))
        assert len(scan_dirs) == 1 and scan_dirs[0]["label"] == "sysdemo", f"Unexpected dir scan: {scan_dirs}"

        # EXT4 rw + resize2fs
        out = run_cli("repack", "sysdemo", "--project", proj, "--fs", "ext4", "--out-type", "img", "--read", "1", "--auto-size", "1", "--format", "0", "--compress-ext4", "1")
        assert "mke2fs" in out and "e2fsdroid" in out and "resize2fs" in out
        assert os.path.isfile(os.path.join(out_d, "sysdemo.img"))
        shutil.copy2(os.path.join(out_d, "sysdemo.img"), os.path.join(inp, "p_ext4.img"))
        run_cli("extract", "p_ext4.img", "--project", proj)
        assert os.path.isfile(os.path.join(dec, "p_ext4/build.prop"))
        assert os.path.islink(os.path.join(dec, "p_ext4/prop_link"))
        assert os.path.isfile(os.path.join(dec, "config/p_ext4_fs_config"))
        assert os.path.isfile(os.path.join(dec, "config/p_ext4_file_contexts"))

        # EXT4 ro + sparse
        run_cli("repack", "p_ext4", "--project", proj, "--fs", "ext4", "--out-type", "img", "--read", "0", "--auto-size", "0", "--format", "1")
        assert "sparse/ext" in run_cli("gettype", os.path.join(out_d, "p_ext4.img"))

        # EROFS lz4hc + extract
        run_cli("repack", "sysdemo", "--project", proj, "--fs", "erofs", "--out-type", "img", "--erofs-mode", "lz4hc", "--erofs-level", "8", "--format", "0")
        shutil.copy2(os.path.join(out_d, "sysdemo.img"), os.path.join(inp, "p_erofs.img"))
        run_cli("extract", "p_erofs.img", "--project", proj)
        assert os.path.isfile(os.path.join(dec, "p_erofs/build.prop"))
        assert os.path.isfile(os.path.join(dec, "config/p_erofs_fs_config"))
        assert os.path.isfile(os.path.join(dec, "config/p_erofs_file_contexts"))

        # F2FS compressed + extract
        run_cli("repack", "sysdemo", "--project", proj, "--fs", "f2fs", "--out-type", "img", "--f2fs-compress", "1", "--format", "0")
        shutil.copy2(os.path.join(out_d, "sysdemo.img"), os.path.join(inp, "p_f2fs.img"))
        run_cli("extract", "p_f2fs.img", "--project", proj)
        assert os.path.isfile(os.path.join(dec, "p_f2fs/build.prop"))
        assert os.path.isfile(os.path.join(dec, "config/p_f2fs_fs_config"))
        assert os.path.isfile(os.path.join(dec, "config/p_f2fs_file_contexts"))

        for fs in ("ext4", "erofs", "f2fs"):
            verify_unicode_repack(proj, fs)

        # Clean re-unpack test: user-added files (including read-only dir/file) & stale config lines MUST disappear
        for pname in ("p_ext4", "p_erofs"):
            ro_dir = os.path.join(dec, pname, "user_added_ro_dir")
            os.makedirs(ro_dir, exist_ok=True)
            ro_file = os.path.join(ro_dir, "extra_mod.txt")
            with open(ro_file, "w") as f:
                f.write("should be wiped on re-unpack\n")
            os.chmod(ro_file, 0o444)
            os.chmod(ro_dir, 0o555)
            with open(os.path.join(dec, "config", f"{pname}_fs_config"), "a") as f:
                f.write(f"{pname}/user_added_ro_dir/extra_mod.txt 0 0 0644\n")
            run_cli("extract", f"{pname}.img", "--project", proj)
            assert not os.path.exists(ro_dir), f"Stale user-added dir survived re-unpack in {pname}!"
            assert os.path.isfile(os.path.join(dec, pname, "build.prop")), f"Original file missing after re-unpack in {pname}!"
            cfg_txt = open(os.path.join(dec, "config", f"{pname}_fs_config")).read()
            assert "user_added_ro_dir" not in cfg_txt, f"Stale fs_config entry survived re-unpack in {pname}!"

        # System-as-Root (SAR) system partition ext4 repack (mke2fs -M / + e2fsdroid -a /system)
        sar_dir = os.path.join(dec, "system")
        os.makedirs(os.path.join(sar_dir, "system"), exist_ok=True)
        with open(os.path.join(sar_dir, "system", "build.prop"), "w") as f:
            f.write("ro.system.build.version.release=15\n")
        run_cli("repack", "system", "--project", proj, "--fs", "ext4", "--out-type", "img", "--read", "1", "--auto-size", "1", "--format", "0")
        assert os.path.isfile(os.path.join(out_d, "system.img"))
        shutil.copy2(os.path.join(out_d, "system.img"), os.path.join(inp, "sar_check.img"))
        run_cli("extract", "sar_check.img", "--project", proj)
        assert os.path.isfile(os.path.join(dec, "sar_check", "system", "build.prop"))

        # Batch repack skip-on-error: a failing partition MUST NOT abort remaining selected partitions
        for old_out in ("sysdemo.img", "p_ext4.img"):
            p_old = os.path.join(out_d, old_out)
            if os.path.isfile(p_old):
                os.remove(p_old)
        env_skip = os.environ.copy()
        env_skip["DNA_TOOLS_DIR"] = INSTALLED_TOOLS
        env_skip["PATH"] = f"{INSTALLED_TOOLS}:{env_skip.get('PATH', '')}"
        skip_proc = subprocess.run(
            ["python3", "-u", INSTALLED_CLI, "repack", "sysdemo,nonexistent_bad_part,p_ext4", "--project", proj, "--fs", "ext4", "--out-type", "img"],
            env=env_skip, capture_output=True, text=True
        )
        assert skip_proc.returncode == 1, f"Expected exit code 1 when one partition fails, got {skip_proc.returncode}"
        assert os.path.isfile(os.path.join(out_d, "sysdemo.img")), "First partition missing!"
        assert os.path.isfile(os.path.join(out_d, "p_ext4.img")), "Partition AFTER failed one MUST still be packed!"
        assert "nonexistent_bad_part" in skip_proc.stderr
        # Verify EXT4 spare-percent (default 1% DNA-Android vs 10%), auto-size=0 exact orig retention, & many-tiny-files floor
        spare_dir = os.path.join(dec, "sparecheck")
        os.makedirs(spare_dir, exist_ok=True)
        with open(os.path.join(spare_dir, "blob.bin"), "wb") as f:
            f.write(b"\x5A" * (16 * 1024 * 1024))  # 16 MiB non-zero payload
        run_cli("repack", "sparecheck", "--project", proj, "--fs", "ext4", "--out-type", "img", "--spare-percent", "1")
        sz_1pct = os.path.getsize(os.path.join(out_d, "sparecheck.img"))
        run_cli("repack", "sparecheck", "--project", proj, "--fs", "ext4", "--out-type", "img", "--spare-percent", "10")
        sz_10pct = os.path.getsize(os.path.join(out_d, "sparecheck.img"))
        # 16 MiB at 1% hits the DNA-Android 1 MiB floor -> exact 17.00 MiB; at 10% -> 17.60 MiB
        assert sz_1pct == 17 * 1024 * 1024, f"1% EXT4 image expected exact 17 MiB (16 MiB + 1 MiB floor), got {sz_1pct}"
        assert sz_10pct > 17.5 * 1024 * 1024 and sz_1pct < sz_10pct, f"Expected 1% ({sz_1pct}) < 10% ({sz_10pct})"
        # Verify auto-size=0 retains orig_size instead of bloating
        orig_exact = 17 * 1024 * 1024 + 65536
        with open(os.path.join(dec, "config", "sparecheck_info"), "w") as f:
            f.write(f"{orig_exact}\n")
        run_cli("repack", "sparecheck", "--project", proj, "--fs", "ext4", "--out-type", "img", "--auto-size", "0", "--spare-percent", "10")
        assert os.path.getsize(os.path.join(out_d, "sparecheck.img")) == orig_exact, "auto-size=0 MUST preserve exact orig_size when files fit!"
        # Verify many tiny files (500 x 100B = 50KB bytes -> 2MB on 4KB EXT4 blocks) packs cleanly at 1% without ENOSPC
        tiny_dir = os.path.join(dec, "tinycheck")
        os.makedirs(tiny_dir, exist_ok=True)
        for ti in range(500):
            with open(os.path.join(tiny_dir, f"f_{ti:04d}.conf"), "wb") as f:
                f.write(b"k=v\n" * 25)
        run_cli("repack", "tinycheck", "--project", proj, "--fs", "ext4", "--out-type", "img", "--spare-percent", "1")
        assert os.path.isfile(os.path.join(out_d, "tinycheck.img"))
        print("  [OK] EXT4 / EROFS / F2FS + SAR system + 1%-10% spare + batch skip-on-error + clean re-unpack verified.")

        print("=== [3] Verify BR / DAT Pack -> out & Full Unpack Chain input -> decomp ===")
        run_cli("repack", "sysdemo", "--project", proj, "--fs", "ext4", "--out-type", "br", "--br-level", "2")
        for sfx in (".new.dat.br", ".transfer.list", ".patch.dat"):
            shutil.copy2(os.path.join(out_d, f"sysdemo{sfx}"), os.path.join(inp, f"chain{sfx}"))
        run_cli("extract", "chain.new.dat.br", "--project", proj, "--delete", "1")
        assert os.path.isfile(os.path.join(dec, "chain/build.prop"))
        assert os.path.isfile(os.path.join(dec, "config/chain_fs_config"))
        print("  [OK] BR -> DAT -> IMG -> decomp + permissions verified.")

        print("=== [4] Verify Super Raw & Sparse (VAB / AB / A-only) + 0B Ignore & Naming ===")
        # 4a. VAB Raw & Sparse: ignore 0B _b slots, output clean names (no _a/_b)
        run_cli("lpmake", "p_ext4.img,p_erofs.img", "--project", proj, "--type", "VAB", "--format", "0", "--super-size", "0.2", "--super-group", "qti_dynamic_partitions")
        assert run_cli("gettype", os.path.join(out_d, "super.img")).strip() == "super"
        run_cli("lpmake", "p_ext4.img,p_erofs.img", "--project", proj, "--type", "VAB", "--format", "1", "--super-size", "0.2", "--super-group", "qti_dynamic_partitions")
        assert run_cli("gettype", os.path.join(out_d, "super.img")).strip() == "sparse/super"
        shutil.copy2(os.path.join(out_d, "super.img"), os.path.join(inp, "super.img"))
        parts = json.loads(run_cli("lpunpack-list", os.path.join(inp, "super.img")))
        assert [x["name"] for x in parts] == ["p_ext4", "p_erofs"], f"VAB list should omit 0B & strip _a/_b: {parts}"
        assert all(x["super_type"] == "VAB" and x["size"] > 0 for x in parts)
        os.remove(os.path.join(inp, "p_ext4.img"))
        os.remove(os.path.join(inp, "p_erofs.img"))
        # Verify lpunpack (分解super) with selected + full extract produces clean names and NO 0B _b files
        run_cli("lpunpack", os.path.join(inp, "super.img"), "--project", proj, "--partitions", "p_ext4,p_erofs")
        assert os.path.isfile(os.path.join(inp, "p_ext4.img")) and os.path.getsize(os.path.join(inp, "p_ext4.img")) > 0
        assert os.path.isfile(os.path.join(inp, "p_erofs.img")) and os.path.getsize(os.path.join(inp, "p_erofs.img")) > 0
        for bad in ("p_ext4_a.img", "p_ext4_b.img", "p_erofs_a.img", "p_erofs_b.img"):
            assert not os.path.exists(os.path.join(inp, bad)), f"Unexpected slot-suffixed or 0B file in VAB unpack: {bad}"
        # Also verify extract super.img (分解img auto-detect)
        os.remove(os.path.join(inp, "p_ext4.img"))
        os.remove(os.path.join(inp, "p_erofs.img"))
        run_cli("extract", "super.img", "--project", proj)
        assert os.path.isfile(os.path.join(inp, "p_ext4.img"))
        assert os.path.isfile(os.path.join(inp, "p_erofs.img"))
        for bad in ("p_ext4_a.img", "p_ext4_b.img", "p_erofs_a.img", "p_erofs_b.img"):
            assert not os.path.exists(os.path.join(inp, bad)), f"Unexpected file in VAB extract: {bad}"

        # 4b. VAB active slot B (system_a=0B, system_b>0B) -> must still ignore 0B _a & output system.img
        vab_b_super = os.path.join(tmp_http, "vab_slotb.img")
        sz_e4 = os.path.getsize(os.path.join(inp, "p_ext4.img"))
        subprocess.run([
            os.path.join(INSTALLED_TOOLS, "lpmake"),
            "--metadata-size", "65536", "--super-name", "super",
            "--device", "super:134217728", "--metadata-slots", "3", "--virtual-ab",
            "--group", "qti_dynamic_partitions_a:133169152",
            "--group", "qti_dynamic_partitions_b:133169152",
            "--partition", "system_a:none:0:qti_dynamic_partitions_a",
            "--partition", f"system_b:none:{sz_e4}:qti_dynamic_partitions_b",
            "--image", f"system_b={os.path.join(inp, 'p_ext4.img')}",
            "-F", "--output", vab_b_super,
        ], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        vab_b_parts = json.loads(run_cli("lpunpack-list", vab_b_super))
        assert [x["name"] for x in vab_b_parts] == ["system"], f"VAB slot-B list mismatch: {vab_b_parts}"
        run_cli("lpunpack", vab_b_super, "--project", proj)
        assert os.path.isfile(os.path.join(inp, "system.img")) and not os.path.exists(os.path.join(inp, "system_b.img"))
        os.remove(os.path.join(inp, "system.img"))

        # 4c. True Dual-slot AB (p_ext4_a & p_ext4_b populated, p_erofs_b 0B)
        shutil.copy2(os.path.join(inp, "p_ext4.img"), os.path.join(inp, "p_ext4_b.img"))
        run_cli("lpmake", "p_ext4.img,p_erofs.img", "--project", proj, "--type", "AB", "--format", "0", "--super-size", "0.2", "--super-group", "qti_dynamic_partitions")
        os.remove(os.path.join(inp, "p_ext4_b.img"))
        ab_super = os.path.join(out_d, "super.img")
        ab_parts = json.loads(run_cli("lpunpack-list", ab_super))
        assert [x["name"] for x in ab_parts] == ["p_ext4_a", "p_ext4_b", "p_erofs_a"], f"Dual-AB list mismatch: {ab_parts}"
        assert all(x["super_type"] == "AB" and x["size"] > 0 for x in ab_parts)
        ab_dir = os.path.join(tmp_http, "ab_out")
        os.makedirs(ab_dir, exist_ok=True)
        sys.path.insert(0, ENGINE_DIR)
        import lpunpack as installed_lp
        installed_lp.extract_super_partitions(ab_super, ab_dir, slot_a_only=False)
        assert sorted(os.listdir(ab_dir)) == ["p_erofs_a.img", "p_ext4_a.img", "p_ext4_b.img"]
        ab_a_dir = os.path.join(tmp_http, "ab_aonly_out")
        installed_lp.extract_super_partitions(ab_super, ab_a_dir, slot_a_only=True)
        assert sorted(os.listdir(ab_a_dir)) == ["p_erofs.img", "p_ext4.img"]

        # 4d. A-only super
        run_cli("lpmake", "p_ext4.img,p_erofs.img", "--project", proj, "--type", "A", "--format", "0", "--super-size", "0.2", "--super-group", "qti_dynamic_partitions")
        aonly_parts = json.loads(run_cli("lpunpack-list", os.path.join(out_d, "super.img")))
        assert [x["name"] for x in aonly_parts] == ["p_ext4", "p_erofs"] and aonly_parts[0]["super_type"] == "A-only"

        # 4e. Repack Super reading directly from out/ directory (--source-dir out) -> still outputs out/super.img
        shutil.copy2(os.path.join(inp, "p_ext4.img"), os.path.join(out_d, "from_out_ext4.img"))
        shutil.copy2(os.path.join(inp, "p_erofs.img"), os.path.join(out_d, "from_out_erofs.img"))
        out_scan = json.loads(run_cli("scan", proj, "out_img"))
        out_names = [x["value"] for x in out_scan]
        assert "from_out_ext4.img" in out_names and "from_out_erofs.img" in out_names and "super.img" not in out_names
        run_cli("lpmake", "from_out_ext4.img,from_out_erofs.img", "--project", proj, "--type", "VAB", "--format", "0", "--super-size", "0.2", "--super-group", "qti_dynamic_partitions", "--source-dir", "out")
        out_super_parts = json.loads(run_cli("lpunpack-list", os.path.join(out_d, "super.img")))
        assert [x["name"] for x in out_super_parts] == ["from_out_ext4", "from_out_erofs"]
        print("  [OK] Super VAB (slot A & slot B) / Dual-AB / A-only / --source-dir out unpack, 0B ignore, and naming verified.")

        print("=== [5] Verify Kernel/Boot Image (input -> decomp -> out) ===")
        ram_src = os.path.join(tmp_http, "ram")
        os.makedirs(ram_src, exist_ok=True)
        with open(os.path.join(ram_src, "init"), "w") as f:
            f.write("#!/bin/sh\n")
        cpio_f = os.path.join(tmp_http, "r.cpio")
        subprocess.run(f'cd "{ram_src}" && find . | sed 1d | sed "s|^\\./||" | "{INSTALLED_TOOLS}/cpio" -H newc -R 0:0 -o -F "{cpio_f}"', shell=True, check=True)
        ram_gz = gzip.compress(open(cpio_f, "rb").read())
        kern = b"\x00" * 4096
        pad = lambda b: b + (b"\x00" * ((4096 - len(b) % 4096) % 4096))
        hdr = struct.pack("<8s10I16s512s32s1024s", b"ANDROID!", len(kern), 0x10008000, len(ram_gz), 0x11000000, 0, 0x10f00000, 0x10000100, 4096, 0, 0, b"dna", b"", b"\x00"*32, b"")
        with open(os.path.join(inp, "boot.img"), "wb") as bf:
            bf.write(pad(hdr) + pad(kern) + pad(ram_gz))
        run_cli("extract", "boot.img", "--project", proj)
        assert os.path.isfile(os.path.join(dec, "boot/ramdisk/init"))
        run_cli("repack", "boot", "--project", proj, "--fs", "ext4", "--out-type", "img")
        assert run_cli("gettype", os.path.join(out_d, "boot.img")).strip() == "kernel"
        print("  [OK] Kernel/Boot unpack & repack verified.")

        print("=== [6] Verify Format Conversions (input -> out) ===")
        run_cli("img-simg", "p_erofs.img", "--project", proj)
        assert "sparse" in run_cli("gettype", os.path.join(out_d, "p_erofs.img"))
        shutil.copy2(os.path.join(out_d, "p_erofs.img"), os.path.join(inp, "seg.img.0"))
        shutil.copy2(os.path.join(out_d, "p_erofs.img"), os.path.join(inp, "seg.img.1"))
        run_cli("merge-sparse", "seg.img", "--project", proj, "--delete", "1")
        assert os.path.isfile(os.path.join(out_d, "seg.img"))
        run_cli("img-dat-br", "p_erofs.img", "--project", proj, "--type", "dat")
        assert os.path.isfile(os.path.join(out_d, "p_erofs.new.dat"))
        run_cli("zst-img", "p_erofs.img", "--project", proj, "--level", "3")
        assert os.path.isfile(os.path.join(out_d, "p_erofs.img.zst"))
        # Verify --source-dir out for img-simg (safe in-place sparse->raw), img-dat-br, and zst-img
        run_cli("img-simg", "p_erofs.img", "--project", proj, "--source-dir", "out")
        assert run_cli("gettype", os.path.join(out_d, "p_erofs.img")).strip() == "erofs"
        run_cli("img-dat-br", "from_out_erofs.img", "--project", proj, "--type", "dat", "--source-dir", "out")
        assert os.path.isfile(os.path.join(out_d, "from_out_erofs.new.dat"))
        run_cli("zst-img", "from_out_erofs.img", "--project", proj, "--level", "3", "--source-dir", "out")
        assert os.path.isfile(os.path.join(out_d, "from_out_erofs.img.zst"))

        # Verify scan filters:
        # - logical_in / logical_out (img-dat-br & repack super): excludes kernel (boot.img) and super.img
        # - simg_in / simg_out (img-simg): includes super.img + logical partitions, excludes kernel (boot.img)
        # - Verify super.img raw <-> sparse round-trip is byte-for-byte identical via img-simg!
        log_in = [x["value"] for x in json.loads(run_cli("scan", proj, "logical_in"))]
        assert "boot.img" not in log_in and "super.img" not in log_in and "p_ext4.img" in log_in, f"logical_in filter broken: {log_in}"
        simg_in = [x["value"] for x in json.loads(run_cli("scan", proj, "simg_in"))]
        assert "boot.img" not in simg_in and "super.img" in simg_in and "p_ext4.img" in simg_in, f"simg_in filter broken: {simg_in}"
        super_raw_before = open(os.path.join(out_d, "super.img"), "rb").read()
        run_cli("img-simg", "super.img", "--project", proj, "--source-dir", "out")
        assert run_cli("gettype", os.path.join(out_d, "super.img")).strip() == "sparse/super"
        run_cli("img-simg", "super.img", "--project", proj, "--source-dir", "out")
        assert run_cli("gettype", os.path.join(out_d, "super.img")).strip() == "super"
        assert open(os.path.join(out_d, "super.img"), "rb").read() == super_raw_before, "super.img raw<->sparse round-trip mismatch!"
        print("  [OK] All 4 format conversions (input/out, candidate filters, super raw<->sparse round-trip) verified.")

        print("=== [7] Verify Payload Local ZIP & Cloud HTTP Range Extract (-> input) ===")
        d1 = b"X" * 4096
        d2 = lzma.compress(b"Y" * 4096)
        mf = um.DeltaArchiveManifest(block_size=4096, minor_version=0)
        p1 = mf.partitions.add(partition_name="init_boot")
        p1.new_partition_info.size = len(d1)
        op1 = p1.operations.add(type=um.InstallOperation.REPLACE, data_offset=0, data_length=len(d1))
        op1.dst_extents.add(start_block=0, num_blocks=1)
        p2 = mf.partitions.add(partition_name="vbmeta")
        p2.new_partition_info.size = 4096
        op2 = p2.operations.add(type=um.InstallOperation.REPLACE_XZ, data_offset=len(d1), data_length=len(d2))
        op2.dst_extents.add(start_block=0, num_blocks=1)
        mb = mf.SerializeToString()
        pbytes = b"CrAU" + struct.pack(">QQI", 2, len(mb), 0) + mb + d1 + d2
        zpath = os.path.join(tmp_http, "cloud_ota.zip")
        with zipfile.ZipFile(zpath, "w", compression=zipfile.ZIP_STORED) as zf:
            zf.writestr("payload.bin", pbytes)

        class RangeHandler(http.server.SimpleHTTPRequestHandler):
            def __init__(self, *a, **kw):
                super().__init__(*a, directory=tmp_http, **kw)
            def log_message(self, *a): pass
            def do_GET(self):
                path = self.translate_path(self.path)
                sz = os.path.getsize(path)
                rng = self.headers.get("Range")
                if rng and rng.startswith("bytes="):
                    s, e = rng[6:].split("-")
                    s_i = int(s); e_i = int(e) if e else sz - 1
                    ln = e_i - s_i + 1
                    self.send_response(206)
                    self.send_header("Content-Range", f"bytes {s_i}-{e_i}/{sz}")
                    self.send_header("Content-Length", str(ln))
                    self.send_header("Accept-Ranges", "bytes")
                    self.end_headers()
                    with open(path, "rb") as f:
                        f.seek(s_i); self.wfile.write(f.read(ln))
                else:
                    super().do_GET()

        srv = socketserver.TCPServer(("127.0.0.1", 0), RangeHandler)
        th = threading.Thread(target=srv.serve_forever, daemon=True)
        th.start()
        try:
            url = f"http://127.0.0.1:{srv.server_address[1]}/cloud_ota.zip"
            pl = json.loads(run_cli("payload-list", url))
            assert [x["name"] for x in pl] == ["init_boot", "vbmeta"]
            run_cli("payload-extract", url, "--project", proj, "--partitions", "vbmeta")
            assert open(os.path.join(inp, "vbmeta.img"), "rb").read() == b"Y" * 4096
        finally:
            srv.shutdown()
        print("  [OK] Payload local & cloud Range extraction to input/ verified.")

        print("=== [8] Verify Sample Plugin Execution ===")
        repo_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        sample_py = os.path.join(repo_root, "examples", "rom-info-inspector", "run.py")
        penv = os.environ.copy()
        penv.update({
            "DNA_DIR": DNA_ROOT,
            "DNA_PRO": proj,
            "DNA_INPUT": inp,
            "DNA_DECOMP": dec,
            "DNA_OUT": out_d,
            "DNA_PROJECT_NAME": "DNA_e2e_autotest",
            "DNA_TOOLS_DIR": INSTALLED_TOOLS,
            "DNA_ENGINE": INSTALLED_CLI,
            "SHOW_BUILD_PROP": "1",
        })
        pr = subprocess.run([sys.executable, "-u", sample_py], env=penv, capture_output=True, text=True, check=True)
        assert "ro.product.model=DNA-Test" in pr.stdout
        print("  [OK] Sample plugin executed cleanly.")

        print("=== [9] Verify `DNA` GUI Launch Smoke Test ===")
        # The installed launcher uses absolute system paths. In a staged tree,
        # check its target, then launch that exact binary from the extracted package.
        with open(INSTALLED_LAUNCHER, encoding="utf-8") as launcher:
            assert 'exec /usr/local/DNA/DNA-desktop-linux "$@"' in launcher.read()
        gui = INSTALLED_GUI if INSTALL_PREFIX != "/" else INSTALLED_LAUNCHER
        gui_proc = subprocess.Popen([gui], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        time.sleep(3.0)
        alive = gui_proc.poll() is None
        if alive:
            gui_proc.send_signal(signal.SIGTERM)
            try:
                gui_proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                gui_proc.kill()
            out_g, err_g = gui_proc.communicate()
        else:
            out_g, err_g = gui_proc.communicate()
            print("GUI exited prematurely!", gui_proc.returncode, out_g, err_g)
            raise SystemExit(1)
        assert not err_g.strip(), f"Unexpected GUI stderr: {err_g}"
        print("  [OK] `DNA` launched Avalonia GUI cleanly with zero stderr.")

        print("\n========================================================")
        print("  ALL 9 END-TO-END PACKAGE TESTS PASSED!  ")
        print("========================================================")
    finally:
        shutil.rmtree(tmp_http, ignore_errors=True)
        shutil.rmtree(proj, ignore_errors=True)


if __name__ == "__main__":
    main()
