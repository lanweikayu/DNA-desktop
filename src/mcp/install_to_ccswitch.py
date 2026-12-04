#!/usr/bin/env python3
"""
Register the DNA MCP server into CC Switch (~/.cc-switch/cc-switch.db).
Safely backs up cc-switch.db before updating and verifies SQLite integrity.
"""
import argparse
import datetime
import json
import os
from pathlib import Path
import sqlite3
import sys

DEFAULT_DB = os.path.expanduser("~/.cc-switch/cc-switch.db")
APP_DIR = Path(__file__).resolve().parents[1]
DEFAULT_COMMAND = str(APP_DIR / "python" / "python.exe") if os.name == "nt" else "/usr/local/bin/dna-mcp"
DEFAULT_ID = "DNA"
LEGACY_IDS = ("dna-linux-desktop", "dna-desktop-linux")
DEFAULT_NAME = "DNA"
PRODUCT_NAME = "DNA-desktop-windows" if os.name == "nt" else "DNA-desktop-linux"
DEFAULT_DESC = (
    "Android ROM unpack, repack, Super/Payload/BR/DAT/ZSTD conversion, "
    f"sandboxed project file & archive tools, and plugin runner for {PRODUCT_NAME}"
)
DEFAULT_HOMEPAGE = "https://github.com/lanweikayu/DNA-desktop"
DEFAULT_DOCS = DEFAULT_HOMEPAGE + ("/blob/windows/" if os.name == "nt" else "/blob/linux/") + "docs/MCP_GUIDE.md"
DEFAULT_TAGS = ["android", "rom", "dna-desktop", "unpack", "repack"]


def install_to_ccswitch(
    db_path: str,
    command: str,
    enabled_apps: list[str],
    server_id: str = DEFAULT_ID,
) -> None:
    if not os.path.isfile(db_path):
        raise FileNotFoundError(f"CC Switch database not found: {db_path}")

    # Create WAL-safe online SQLite backup before writing
    backup_dir = os.path.join(os.path.dirname(db_path), "backups")
    os.makedirs(backup_dir, exist_ok=True)
    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S_%f")
    backup_path = os.path.join(backup_dir, f"cc-switch.db.before-dna-mcp-{ts}.bak")
    src_con = sqlite3.connect(Path(db_path).resolve().as_uri() + "?mode=ro", uri=True, timeout=15.0)
    dst_con = sqlite3.connect(backup_path)
    try:
        src_con.backup(dst_con)
    finally:
        dst_con.close()
        src_con.close()
    print(f"[OK] Backed up CC Switch DB (WAL-safe) -> {backup_path}")

    server_config = {
        "type": "stdio",
        "command": command,
        "args": (["-B", "-s", "-X", "utf8", "-u", str(APP_DIR / "mcp" / "dna_mcp_server.py")]
                 if os.name == "nt" and command == DEFAULT_COMMAND else []),
    }

    con = sqlite3.connect(db_path, timeout=15.0)
    try:
        cur = con.cursor()
        # Inspect existing columns dynamically to stay forward/backward compatible with CC Switch versions
        cols = [row[1] for row in cur.execute("PRAGMA table_info(mcp_servers)").fetchall()]
        if not cols:
            raise RuntimeError("Table 'mcp_servers' not found in CC Switch database")

        # Rename a single legacy entry without merging distinct registrations.
        if server_id == DEFAULT_ID:
            cur.execute("BEGIN IMMEDIATE")
            ids = [r[0] for r in cur.execute("SELECT id FROM mcp_servers WHERE id IN (?, ?, ?)",
                                              (DEFAULT_ID, *LEGACY_IDS))]
            if len(ids) > 1:
                raise RuntimeError(f"Conflicting MCP registrations: {ids}; resolve before installing")
            if ids and ids[0] != DEFAULT_ID:
                cur.execute("UPDATE mcp_servers SET id=? WHERE id=?", (DEFAULT_ID, ids[0]))

        enabled_cols = [c for c in cols if c.startswith("enabled_")]
        values = {
            "id": server_id,
            "name": DEFAULT_NAME,
            "server_config": json.dumps(server_config, ensure_ascii=False),
            "description": DEFAULT_DESC,
            "homepage": DEFAULT_HOMEPAGE,
            "docs": DEFAULT_DOCS,
            "tags": json.dumps(DEFAULT_TAGS, ensure_ascii=False),
        }
        app_set = {a.strip().lower() for a in enabled_apps if a.strip()}
        for ec in enabled_cols:
            short = ec[len("enabled_"):].lower()
            values[ec] = 1 if short in app_set else 0

        insert_cols = [c for c in cols if c in values]
        placeholders = ", ".join(["?"] * len(insert_cols))
        col_sql = ", ".join(f'"{c}"' for c in insert_cols)
        update_sql = ", ".join(f'"{c}"=excluded."{c}"' for c in insert_cols if c != "id")

        sql = (
            f"INSERT INTO mcp_servers ({col_sql}) VALUES ({placeholders}) "
            f"ON CONFLICT(id) DO UPDATE SET {update_sql}"
        )
        cur.execute(sql, [values[c] for c in insert_cols])
        con.commit()

        integrity = cur.execute("PRAGMA integrity_check").fetchone()[0]
        if integrity != "ok":
            raise RuntimeError(f"SQLite integrity check failed: {integrity}")

        row = cur.execute(
            "SELECT id, name, server_config FROM mcp_servers WHERE id=?",
            (server_id,),
        ).fetchone()
        print(f"[OK] Installed MCP '{row[0]}' ({row[1]}) into {db_path}")
        print(f"     server_config: {row[2]}")
        print(f"     enabled apps : {', '.join(sorted(app_set)) or '(none)'}")
    finally:
        con.close()


def main() -> int:
    parser = argparse.ArgumentParser(description=f"Install {PRODUCT_NAME} MCP into CC Switch")
    parser.add_argument("--db", default=DEFAULT_DB, help="Path to cc-switch.db")
    parser.add_argument("--command", default=DEFAULT_COMMAND, help="Path to dna-mcp executable")
    parser.add_argument(
        "--apps",
        default="codex,agy,opencode,dsh",
        help="Comma-separated CC Switch app keys to enable (e.g. codex,claude,gemini,agy,opencode,dsh)",
    )
    args = parser.parse_args()
    apps = [a.strip() for a in args.apps.split(",") if a.strip()]
    install_to_ccswitch(args.db, args.command, apps)
    return 0


if __name__ == "__main__":
    sys.exit(main())
