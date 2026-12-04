"""MCP version adapter: scoped transport, argument validation, non-mutating queries."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src' / 'mcp'))
import dna_mcp_server as mcp


class Versions(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.tree = self.root / 'DNA/DNA_sample/decomp'
        self.tree.mkdir(parents=True)
        patcher = patch.multiple(mcp, DNA_ROOT=str(self.root / 'DNA'), CONFIG_DIR=str(self.root / 'config'),
                                 PLUGINS_DIR=str(self.root / 'config/plugins'))
        patcher.start()
        self.addCleanup(patcher.stop)

    def call(self, action, **kwargs):
        return mcp.tool_decomp_versions(dict(project='sample', action=action, **kwargs))

    def test_transport(self):
        with patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 0, '{"ok":true}', '')) as run:
            self.assertEqual(self.call('commit', message='测试 *', reason='two words'), {'ok': True})
            argv, = run.call_args.args
            self.assertEqual(argv[2:], [str(self.tree), 'commit'])
            self.assertEqual(json.loads(run.call_args.kwargs['input']), {'message': '测试 *', 'reason': 'two words'})
            self.assertFalse(run.call_args.kwargs.get('shell'))
            self.call('status')
            self.assertFalse((self.tree / '.git').exists())

    def test_invalid_fields_and_escape(self):
        for act, fields in [('rollback', {'revision':'HEAD'}), ('rollback', {'revision':'HEAD','confirm':False}), ('push', {}), ('merge', {}), ('return_head', {}), ('return_head', {'confirm': False}), ('return_head', {'confirm': 'true'}), ('log', {'limit': True}), ('status', {'name': 'x'}),
                            ('diff', {'working': 'false'}), ('diff', {'working': True, 'target': 'HEAD'}),
                            ('diff', {'path': '/etc/hosts'}), ('diff', {'path': '../out/a'}),
                            ('resolve', {'path': '.git/config', 'choice': 'working'}),
                            ('resolve', {'path': 'a', 'choice': 'other'})]:
            with self.subTest(act=act, fields=fields), self.assertRaises(ValueError):
                self.call(act, **fields)
        self.tree.rmdir()
        if os.name == 'nt':
            import _winapi
            _winapi.CreateJunction(str(self.root), str(self.tree))
        else:
            self.tree.symlink_to(self.root, target_is_directory=True)
        with self.assertRaises((PermissionError, ValueError)):
            self.call('status')

    def test_counts_and_errors(self):
        for item in ['config', '.git', 'system']:
            (self.tree / item).mkdir()
        self.assertEqual(mcp.tool_list_projects({})['projects'][0]['decomp_count'], 1)
        with patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 1, '{"ok":false,"error":"merge conflict"}', '')):
            with self.assertRaisesRegex(RuntimeError, 'merge conflict'):
                self.call('merge', branch='test')


if __name__ == '__main__':
    unittest.main()
