"""Isolated Python plugin discovery, execution and registration compatibility tests."""
from contextlib import closing
import json
import sqlite3
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src' / 'mcp'))
import dna_mcp_server as mcp
import install_to_ccswitch as installer


class PluginTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.plugins = root / '.DNA' / 'plugins'
        self.plugins.mkdir(parents=True)
        env = patch.multiple(mcp, DNA_ROOT=str(root / 'DNA'), CONFIG_DIR=str(self.plugins.parent),
                             PLUGINS_DIR=str(self.plugins), SETTINGS_FILE=str(self.plugins.parent / "settings.json"))
        env.start()
        self.addCleanup(env.stop)
        (root / 'DNA' / 'DNA_sample').mkdir(parents=True)

    def make_plugin(self, name, meta, entry='run.py'):
        folder = self.plugins / name
        folder.mkdir()
        if meta is not None:
            (folder / 'plugin.json').write_text(json.dumps(meta))
        script = folder / entry
        script.parent.mkdir(parents=True, exist_ok=True)
        script.write_text("import os\nprint(os.environ['DNA_PROJECT_NAME'], os.environ.get('CHOICE', ''))\n")
        return folder

    def test_default_and_custom_entries(self):
        self.make_plugin('declared', {'parameters': [{'name': 'CHOICE', 'default': 'default'}]})
        self.make_plugin('custom', {'entry': 'nested/task name.py', 'interpreter': 'python3'}, 'nested/task name.py')
        self.make_plugin('simple', None, 'main.py')
        for name in ['declared', 'custom', 'simple']:
            args = {'plugin': name, 'project': 'sample'}
            self.assertIn('DNA_sample', mcp.tool_run_plugin(args)['stdout'])
        args = {'plugin': 'declared', 'project': 'sample'}
        self.assertIn('default', mcp.tool_run_plugin(args)['stdout'])
        args['parameters'] = {'CHOICE': 'a b; $HOME'}
        self.assertIn('a b; $HOME', mcp.tool_run_plugin(args)['stdout'])
        with self.assertRaisesRegex(ValueError, 'Undeclared'):
            mcp.tool_run_plugin(dict(args, parameters={'PATH': 'no'}))

    def test_settings_and_manifest_accept_both_utf8_encodings(self):
        plugin = self.make_plugin("declared", {})
        for encoding in ("utf-8", "utf-8-sig"):
            with self.subTest(encoding=encoding):
                Path(mcp.SETTINGS_FILE).write_text('{"Theme": "Light"}', encoding=encoding)
                (plugin / "plugin.json").write_text('{"name": "本地插件"}', encoding=encoding)
                self.assertEqual(mcp.load_settings()["Theme"], "Light")
                self.assertEqual([p["name"] for p in mcp.tool_list_plugins({})["plugins"]], ["本地插件"])

    def test_gui_project_names(self):
        name = "中文 工程"
        project = mcp.tool_create_project({"name": name})
        self.assertEqual(mcp.resolve_project(name), ("DNA_" + name, project["path"]))
        self.assertTrue((Path(project["path"]) / "decomp/config").is_dir())
        with self.assertRaises(FileExistsError):
            mcp.tool_create_project({"name": name})
        for invalid in ("DNA_", "a/b", "a\\\\b", "a..b", "a\\x00b"):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                mcp.tool_create_project({"name": invalid})

    def test_unsupported_plugins_are_not_listed_or_run(self):
        for name, meta in [('shell', {'entry': 'run.sh'}), ('interp', {'interpreter': 'sh'}),
                           ('inline', {'inline_command': 'not allowed'}), ('escape', {'entry': '../foo.py'}),
                           ('absolute', {'entry': '/not/relative.py'}), ('missing', {'entry': 'missing.py'})]:
            self.make_plugin(name, meta, 'main.py')
        self.make_plugin('xml', None, 'main.py').joinpath('index.xml').write_text('<action/>')
        linked = self.make_plugin('link', {})
        (linked / 'run.py').rename(linked / 'other.py')
        mcp.create_link('other.py', linked / 'run.py')
        self.assertEqual([], mcp.tool_list_plugins({})['plugins'])
        for folder in self.plugins.iterdir():
            with self.assertRaises(FileNotFoundError):
                mcp.tool_run_plugin({'plugin': folder.name, 'project': 'sample'})

    def test_registration_keys(self):
        for old in [False, True]:
            db = self.plugins.parent / f'测试 # {old}.db'
            with closing(sqlite3.connect(db)) as con:
                description_column = ", description TEXT" if old else ""
                con.execute(f'CREATE TABLE mcp_servers (id TEXT PRIMARY KEY, name TEXT, server_config TEXT{description_column})')
                if old:
                    con.execute('INSERT INTO mcp_servers(id) VALUES (?)', (installer.LEGACY_IDS[0],))
                con.commit()
            installer.install_to_ccswitch(str(db), '/test/dna-mcp', [])
            with closing(sqlite3.connect(db)) as con:
                self.assertEqual(con.execute('SELECT id, name FROM mcp_servers').fetchall(),
                                 [(installer.DEFAULT_ID, installer.DEFAULT_NAME)])


if __name__ == '__main__':
    unittest.main()
