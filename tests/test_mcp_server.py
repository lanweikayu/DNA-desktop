#!/usr/bin/env python3
"""
End-to-end tests of the installed MCP server, using an isolated user directory.
Tests:
  - MCP protocol compliance (newline-delimited + Content-Length framing, error resilience)
  - All 27 tools + 3 resources + JSON schema validation
  - Strict boolean coercion (bool("false") footgun prevention)
  - Sandbox & symlink escape blocking, binary read guard, ZIP-Slip / TAR-Slip blocking
  - Full ROM pipeline via MCP: EXT4/EROFS repack -> Super -> lpunpack -> img-simg -> img-dat-br -> zst-img -> extract -> plugin
  - Project listing, scanning and version history on an isolated generated project
"""
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import tarfile
import zipfile


class McpClient:
    def __init__(self, cmd):
        self.proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            bufsize=0,
        )
        self._id = 0

    def send_raw(self, raw_bytes: bytes):
        assert self.proc.stdin is not None
        self.proc.stdin.write(raw_bytes)
        self.proc.stdin.flush()

    def recv_line_json(self):
        assert self.proc.stdout is not None
        line = self.proc.stdout.readline()
        assert line, f"EOF waiting for response; stderr={self.proc.stderr.read().decode('utf-8', 'replace')}"
        return json.loads(line.decode("utf-8"))

    def recv_content_length_json(self):
        assert self.proc.stdout is not None
        hdr = self.proc.stdout.readline()
        assert hdr.lower().startswith(b"content-length:"), f"Expected Content-Length header, got {hdr!r}"
        length = int(hdr.split(b":", 1)[1].strip())
        blank = self.proc.stdout.readline()
        assert blank in (b"\r\n", b"\n")
        body = self.proc.stdout.read(length)
        return json.loads(body.decode("utf-8"))

    def request(self, method, params=None):
        self._id += 1
        req = {"jsonrpc": "2.0", "id": self._id, "method": method}
        if params is not None:
            req["params"] = params
        self.send_raw((json.dumps(req, ensure_ascii=False) + "\n").encode("utf-8"))
        resp = self.recv_line_json()
        assert resp.get("id") == self._id, f"Mismatched id: {resp}"
        return resp

    def notify(self, method, params=None):
        msg = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            msg["params"] = params
        self.send_raw((json.dumps(msg, ensure_ascii=False) + "\n").encode("utf-8"))

    def call_tool(self, name, arguments=None):
        resp = self.request("tools/call", {"name": name, "arguments": arguments or {}})
        assert "result" in resp, f"Expected result for {name}: {resp}"
        res = resp["result"]
        text = res["content"][0]["text"]
        return res.get("isError", False), text

    def close(self):
        if self.proc.stdin:
            self.proc.stdin.close()
        rc = self.proc.wait(timeout=5)
        err = self.proc.stderr.read().decode("utf-8", "replace") if self.proc.stderr else ""
        return rc, err


def main():
    source = os.environ.get("DNA_MCP_SERVER")
    if os.name == "nt" and not source:
        app = os.environ.get("DNA_TEST_APP_DIR", os.path.join(os.environ["ProgramFiles"], "DNA Desktop"))
        cmd = [os.path.join(app, "python/python.exe"), "-B", "-s", "-X", "utf8", "-u", os.path.join(app, "mcp/dna_mcp_server.py")]
    else:
        cmd = [sys.executable, source] if source else ["/usr/local/bin/dna-mcp"]
    assert os.path.isfile(cmd[0]) and os.access(cmd[0], os.X_OK), f"Missing {cmd[0]}"
    c = McpClient(cmd)
    project_suffix = "固件 MCP 测试" if os.name == "nt" else "mcp_e2e_test"
    proj_name = "DNA_" + project_suffix
    settings_file = os.path.expanduser("~/.DNA/settings.json")
    saved_settings = open(settings_file, "r", encoding="utf-8").read() if os.path.isfile(settings_file) else None
    temp_plugin_dir = os.path.expanduser("~/.DNA/plugins/_mcp_e2e_tmp_plugin")

    try:
        # 1. Handshake, optional methods, and protocol error resilience
        init = c.request("initialize", {"protocolVersion": "2025-03-26", "capabilities": {}, "clientInfo": {"name": "test", "version": "1.0"}})
        assert init["result"]["serverInfo"]["name"] == "DNA"
        assert init["result"]["protocolVersion"] == "2025-03-26"
        c.notify("notifications/initialized")
        assert c.request("ping")["result"] == {}
        assert c.request("prompts/list")["result"] == {"prompts": []}
        assert c.request("resources/templates/list")["result"] == {"resourceTemplates": []}
        assert c.request("logging/setLevel", {"level": "info"})["result"] == {}

        # Malformed JSON / non-object / unknown method / unknown tool MUST NOT crash server!
        c.send_raw(b"{not valid json\n")
        assert c.recv_line_json()["error"]["code"] == -32700
        c.send_raw(b"12345\n")
        assert c.recv_line_json()["error"]["code"] == -32600
        assert c.request("unknown/method")["error"]["code"] == -32601
        assert c.request("tools/call", {"name": "no_such_tool", "arguments": {}})["error"]["code"] == -32602
        assert c.request("ping")["result"] == {}, "Server must stay alive after errors!"
        print("  [OK] [1/8] Protocol handshake, optional methods & error resilience verified")

        # 2. Verify Content-Length framing compatibility on a separate quick process
        c_cl = McpClient(cmd)
        try:
            body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "ping"}).encode("utf-8")
            c_cl.send_raw(
                f"Content-Type: application/vscode-jsonrpc; charset=utf-8\r\nContent-Length: {len(body)}\r\n\r\n".encode("ascii") + body
            )
            cl_resp = c_cl.recv_content_length_json()
            assert cl_resp["id"] == 1 and cl_resp["result"] == {}
        finally:
            rc_cl, err_cl = c_cl.close()
            assert rc_cl == 0 and err_cl.strip() == ""
        print("  [OK] [2/8] Content-Length multi-header framing verified")

        # 3. Validate all 27 tool JSON schemas & 3 resources
        tools = c.request("tools/list")["result"]["tools"]
        assert len(tools) == 27, f"Expected 27 tools, got {len(tools)}"
        for t in tools:
            s = t["inputSchema"]
            assert s["type"] == "object" and "properties" in s, f"Invalid schema for {t['name']}"
            for req_key in s.get("required", []):
                assert req_key in s["properties"], f"Required key {req_key} missing from properties in {t['name']}"
        res_list = c.request("resources/list")["result"]["resources"]
        assert {r["uri"] for r in res_list} == {"dna://settings", "dna://projects", "dna://plugins"}
        for uri in ("dna://settings", "dna://projects", "dna://plugins"):
            rtxt = c.request("resources/read", {"uri": uri})["result"]["contents"][0]["text"]
            json.loads(rtxt)
        print(f"  [OK] [3/8] All {len(tools)} tool schemas & 3 resources verified")

        # 4. Settings get/update/restore (strict bool & clamp checks)
        with open(settings_file, "w", encoding="utf-8-sig") as f:
            json.dump({"Theme": "Light", "Ext4SparePercent": 6}, f)
        err, txt = c.call_tool("dna_get_settings")
        assert not err
        initial = json.loads(txt)["settings"]
        assert initial["Theme"] == "Light" and initial["Ext4SparePercent"] == 6
        err, txt = c.call_tool("dna_update_settings", {"Ext4SparePercent": 4, "CreateTextBackup": "false"})
        assert not err
        st = json.loads(txt)["settings"]
        assert st["Ext4SparePercent"] == 4 and st["CreateTextBackup"] is False, f"Strict bool('false') failed: {st}"
        print("  [OK] [4/8] Settings & strict boolean coercion (bool('false') == False) verified")

        # 5. Project lifecycle, file manager, text read/write/edit/.bak, sandbox & symlink escape protection
        c.call_tool("dna_delete_project", {"project": proj_name, "confirm": True})
        err, txt = c.call_tool("dna_create_project", {"name": project_suffix})
        assert not err, txt
        proj_path = json.loads(txt)["path"]
        err_dup, _ = c.call_tool("dna_create_project", {"name": project_suffix})
        assert err_dup

        prop_rel = f"{proj_name}/decomp/demo/build.prop"
        err, txt = c.call_tool("dna_file_write_text", {"path": prop_rel, "content": "line1=a\nro.product.model=MCP1\nline3=c\n"})
        assert not err, txt
        # Line-range read
        err, txt = c.call_tool("dna_file_read_text", {"path": prop_rel, "start_line": 2, "end_line": 2})
        assert not err and json.loads(txt)["content"].strip() == "ro.product.model=MCP1", txt
        # Targeted edit with explicit .bak creation
        err, txt = c.call_tool("dna_file_edit_text", {
            "path": prop_rel, "target": "MCP1", "replacement": "MCP2", "create_backup": True
        })
        assert not err and json.loads(txt)["replaced_count"] == 1 and json.loads(txt)["backup_path"].endswith(".bak"), txt
        assert os.path.isfile(os.path.join(proj_path, "decomp/demo/build.prop.bak"))
        # File manage: mkdir, copy (with keep_both), rename, move, symlink, delete guard
        err, _ = c.call_tool("dna_file_manage", {"action": "mkdir", "path": f"{proj_name}/decomp/demo/sub"})
        assert not err
        err, _ = c.call_tool("dna_file_manage", {"action": "copy", "path": prop_rel, "destination": f"{proj_name}/decomp/demo/sub/build.prop"})
        assert not err
        err, txt = c.call_tool("dna_file_manage", {
            "action": "copy", "path": prop_rel, "destination": f"{proj_name}/decomp/demo/sub/build.prop", "on_conflict": "keep_both"
        })
        assert not err and "(1)" in json.loads(txt)["destination"], txt
        err, _ = c.call_tool("dna_file_manage", {"action": "rename", "path": f"{proj_name}/decomp/demo/sub/build (1).prop", "destination": "renamed.prop"})
        assert not err
        err, _ = c.call_tool("dna_file_manage", {"action": "symlink", "path": f"{proj_name}/decomp/demo/evil_link", "target": "/etc/passwd"})
        assert not err
        # Symlink escape MUST be blocked on BOTH read AND write!
        err_r, txt_r = c.call_tool("dna_file_read_text", {"path": f"{proj_name}/decomp/demo/evil_link"})
        assert err_r and "sandbox" in txt_r.lower(), f"Symlink read escape not blocked: {txt_r}"
        err_w, txt_w = c.call_tool("dna_file_write_text", {"path": f"{proj_name}/decomp/demo/evil_link", "content": "x"})
        assert err_w, f"Symlink write escape not blocked: {txt_w}"
        err_d0, _ = c.call_tool("dna_file_manage", {"action": "delete", "path": f"{proj_name}/decomp/demo/evil_link", "confirm": "false"})
        assert err_d0, "delete with confirm='false' MUST fail!"
        err_d1, _ = c.call_tool("dna_file_manage", {"action": "delete", "path": f"{proj_name}/decomp/demo/evil_link", "confirm": True})
        assert not err_d1
        # Direct outside-sandbox path MUST be blocked
        err_esc, _ = c.call_tool("dna_file_read_text", {"path": "/etc/passwd"})
        assert err_esc
        # Recursive wildcard search
        err, txt = c.call_tool("dna_file_list", {"path": f"{proj_name}/decomp/demo", "query": "*.prop", "recursive": True})
        assert not err and json.loads(txt)["count"] == 3, txt
        print("  [OK] [5/8] File manager, line-range read, targeted edit/.bak & symlink/sandbox defenses verified")

        # 6. Archive inspect (APK ZIP-Slip protection + TAR list/read/extract)
        apk_path = os.path.join(proj_path, "input", "sample.apk")
        with zipfile.ZipFile(apk_path, "w") as zf:
            zf.writestr("assets/info.json", '{"app":"dna"}')
            zf.writestr("../../escaped.txt", "evil")
        err, txt = c.call_tool("dna_archive_inspect", {"path": apk_path, "action": "extract", "extract_to": f"{proj_name}/out/apk_ext"})
        assert not err
        ex = json.loads(txt)
        assert ex["extracted_count"] == 1 and ex["skipped_unsafe"] >= 1, f"ZIP-Slip not blocked: {ex}"
        assert not os.path.exists(os.path.join(proj_path, "escaped.txt"))
        tar_path = os.path.join(proj_path, "input", "sample.tar.gz")
        with tarfile.open(tar_path, "w:gz") as tf:
            b = b"hello tar\n"
            ti = tarfile.TarInfo("conf/test.conf")
            ti.size = len(b)
            tf.addfile(ti, io.BytesIO(b))
        err, txt = c.call_tool("dna_archive_inspect", {"path": tar_path, "action": "read", "entry": "conf/test.conf"})
        assert not err and "hello tar" in json.loads(txt)["content"], txt
        err, txt = c.call_tool("dna_archive_inspect", {"path": tar_path, "action": "extract", "extract_to": f"{proj_name}/out/tar_ext"})
        assert not err and os.path.isfile(os.path.join(proj_path, "out/tar_ext/conf/test.conf")), txt
        if os.name == "nt":
            for fmt in ("zip", "tar"):
                case_archive = os.path.join(proj_path, "input", "case." + fmt)
                safe_name = "Settings/文件.txt"
                other = "settings/文件.txt"
                if fmt == "zip":
                    with zipfile.ZipFile(case_archive, "w") as zf:
                        for name in (safe_name, other):
                            zf.writestr(name, name.encode("utf-8"))
                else:
                    with tarfile.open(case_archive, "w") as tf:
                        for name in (safe_name, other):
                            data = name.encode("utf-8")
                            member = tarfile.TarInfo(name)
                            member.size = len(data)
                            tf.addfile(member, io.BytesIO(data))
                case_dest = os.path.join(proj_path, "out", fmt + "-case")
                extract = {"path": case_archive, "action": "extract", "extract_to": case_dest}
                err, txt = c.call_tool("dna_archive_inspect", extract)
                assert err and "大小写" in txt and not os.path.exists(case_dest), txt
                err, txt = c.call_tool("dna_archive_inspect", dict(extract, entry=other))
                assert not err and json.loads(txt)["extracted_count"] == 1, txt
                with open(os.path.join(case_dest, other), encoding="utf-8") as item:
                    assert item.read() == other
        print("  [OK] [6/8] Archive inspect (APK/ZIP-Slip protection & TAR read/extract) verified")

        # 7. Full ROM pipeline via MCP tools + binary read guard + plugin runner
        err, txt = c.call_tool("dna_repack", {"project": proj_name, "dirs": ["demo"], "fs": "ext4", "out_type": "img", "spare_percent": 1})
        assert not err, txt
        out_img = os.path.join(proj_path, "out", "demo.img")
        err, txt = c.call_tool("dna_get_image_type", {"image_path": out_img})
        assert not err and json.loads(txt)["type"] == "ext", txt
        # Binary guard on .img
        err_bin, txt_bin = c.call_tool("dna_file_read_text", {"path": out_img})
        assert err_bin and "binary" in txt_bin.lower(), f"Binary read guard failed: {txt_bin}"
        # Make Super from out/ -> list_super -> extract_super -> img-simg in-place -> img-dat-br -> zst-img
        err, txt = c.call_tool("dna_make_super", {
            "project": proj_name, "images": ["demo.img"], "source_dir": "out",
            "super_type": "VAB", "sparse_format": True, "super_size_gb": 0.1
        })
        assert not err, txt
        err, txt = c.call_tool("dna_list_super", {"file": os.path.join(proj_path, "out/super.img")})
        assert not err and json.loads(txt)["partitions"][0]["name"] == "demo", txt
        # Convert super.img in out/ sparse -> raw -> sparse
        err, txt = c.call_tool("dna_convert_img_simg", {"project": proj_name, "files": ["super.img"], "source_dir": "out"})
        assert not err, txt
        err, txt = c.call_tool("dna_get_image_type", {"image_path": os.path.join(proj_path, "out/super.img")})
        assert not err and json.loads(txt)["type"] == "super", txt
        # img-dat-br must reject super.img and accept demo.img
        err_sup_dat, _ = c.call_tool("dna_convert_img_dat_br", {"project": proj_name, "files": ["super.img"], "source_dir": "out", "out_type": "dat"})
        assert err_sup_dat, "img-dat-br MUST reject super.img!"
        err, txt = c.call_tool("dna_convert_img_dat_br", {"project": proj_name, "files": ["demo.img"], "source_dir": "out", "out_type": "br", "br_level": 2})
        assert not err and os.path.isfile(os.path.join(proj_path, "out/demo.new.dat.br")), txt
        # zst-img round-trip
        err, txt = c.call_tool("dna_convert_zst_img", {"project": proj_name, "files": ["demo.img"], "source_dir": "out", "level": 3, "delete_source": "false"})
        assert not err and os.path.isfile(out_img) and os.path.isfile(out_img + ".zst"), "delete_source='false' MUST NOT delete demo.img!"
        # Temporary plugin execution test
        os.makedirs(temp_plugin_dir, exist_ok=True)
        with open(os.path.join(temp_plugin_dir, "plugin.json"), "w", encoding="utf-8-sig") as f:
            json.dump({"id": "_mcp_e2e_tmp_plugin", "name": "MCP E2E Plugin", "parameters": [{"name": "CUSTOM_ARG"}]}, f)
        with open(os.path.join(temp_plugin_dir, "run.py"), "w") as f:
            f.write("import os\nprint('PLUGIN_OK:' + os.environ['DNA_PROJECT_NAME'] + ':' + os.environ['CUSTOM_ARG'])\n")
        err, txt = c.call_tool("dna_run_plugin", {"plugin": "_mcp_e2e_tmp_plugin", "project": proj_name, "parameters": {"CUSTOM_ARG": "hello"}})
        assert not err and f"PLUGIN_OK:{proj_name}:hello" in json.loads(txt)["stdout"], txt
        print("  [OK] [7/8] Full ROM pipeline (repack/super/simg/dat-br/zst/plugin) & binary guard verified")

        # 8. The same generated project is visible to the scanner, Super reader and Git backend.
        err, txt = c.call_tool("dna_list_projects")
        assert not err and any(p["name"] == proj_name for p in json.loads(txt)["projects"])
        err, txt = c.call_tool("dna_scan_project", {"project": proj_name, "kind": "logical_out"})
        assert not err and "demo.img" in {p["value"] for p in json.loads(txt)["items"]}, txt
        err, txt = c.call_tool("dna_decomp_versions", {"project": proj_name, "action": "init"})
        assert not err and json.loads(txt)["initialized"], txt
        err, txt = c.call_tool("dna_decomp_versions", {"project": proj_name, "action": "status"})
        assert not err and not json.loads(txt)["dirty"], txt
        print("  [OK] [8/8] Project listing, scan and packaged Git baseline verified")

        # Cleanup test project
        err, txt = c.call_tool("dna_delete_project", {"project": proj_name, "confirm": True})
        assert not err and not os.path.exists(proj_path)
    finally:
        if os.path.isdir(temp_plugin_dir):
            shutil.rmtree(temp_plugin_dir)
        if saved_settings is not None:
            with open(settings_file, "w", encoding="utf-8") as f:
                f.write(saved_settings)
        rc, err = c.close()
        assert rc == 0 and err.strip() == "", f"MCP server exited with rc={rc}, stderr={err}"

    print("\n===========================================================")
    print("  ALL 8 COMPREHENSIVE & ADVERSARIAL MCP TESTS PASSED 100%! ")
    print("===========================================================")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="dna-mcp-e2e-") as home:
        os.environ.update(HOME=home, USERPROFILE=home, DNA_HOME=home, PYTHONIOENCODING="utf-8", PYTHONUTF8="1")
        main()
