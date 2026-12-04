"""Preview/return integration tests use only miniature disposable repositories."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src/engine'))
from decomp_versions import History, VersionError
from rom_links import create_link


class Navigation(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / 'decomp'
        self.root.mkdir()
        self.file = self.root / 'file'
        self.file.write_text('one')
        (self.root / '.gitignore').write_text('*.cache\n')
        self.first = self.act('init')['head']
        self.act('branch', name='release/test')
        self.act('switch', branch='release/test')
        self.file.write_text('two')
        self.second = self.act('commit', message='two')['head']
        self.file.write_text('three')
        self.tip = self.act('commit', message='three')['head']

    def act(self, action, **args):
        return History(self.root).run(action, args)

    def test_preview_hops(self):
        previous = self.tip
        h = History(self.root)
        for revision in (self.first, self.second, self.first):
            state = self.act('preview', revision=revision)
            self.assertEqual(state['branch'], 'release/test')
            self.assertEqual(self.act('overview')['return_revision'], self.tip)
            self.assertEqual(h.git('rev-parse','HEAD^').decode().strip(), previous)
            self.assertEqual(h.git('rev-parse','HEAD^{tree}'),h.git('rev-parse',revision+'^{tree}'))
            previous = state['head']
        self.assertFalse(self.act('return')['preview'])
        self.assertEqual(h.git('rev-parse','HEAD^').decode().strip(), previous)
        self.assertEqual(h.git('rev-parse','HEAD^{tree}'),h.git('rev-parse',self.tip+'^{tree}'))

    def test_permanent_truncates_only_active_branch(self):
        self.act('branch', name='saved')
        self.act('tag', name='before')
        for confirm in (False, None, 1, 'true'):
            with self.assertRaises(VersionError): self.act('rollback', revision=self.first, confirm=confirm)
        self.file.write_text('local')
        with self.assertRaises(VersionError): self.act('rollback', revision=self.first, confirm=True)
        self.assertEqual(self.file.read_text(), 'local')
        self.file.write_text('three')
        self.assertEqual(self.act('rollback', revision=self.second, confirm=True)['head'], self.second)
        self.assertEqual(self.file.read_text(), 'two')
        with self.assertRaises(VersionError): self.act('rollback', revision=self.tip, confirm=True)
        h=History(self.root)
        self.assertEqual(h.rev('saved'),self.tip); self.assertEqual(h.rev('before'),self.tip)
        self.assertIn(self.tip,h.git('reflog','--format=%H','release/test').decode().splitlines())

    def test_legacy_preview_can_return_or_upgrade(self):
        h=History(self.root)
        for upgrade in (False,True):
            h.preview_file.write_text('release/test')
            h.git('switch','--detach',self.first)
            if upgrade:
                self.assertEqual(self.act('preview',revision=self.second)['return_revision'],self.tip)
            self.assertEqual(self.act('return')['branch'],'release/test')
            self.assertEqual(self.file.read_text(),'three')

    def test_confirmed_dirty_preview_and_attached(self):
        for preview in (True, False):
            if preview:
                self.act('preview', revision=self.first)
            self.file.write_text('staged')
            History(self.root).git('add', '--', 'file')
            self.file.write_text('unstaged')
            external = self.root.parent / 'outside'
            external.write_text('do not touch')
            link = self.root / 'link'
            create_link(str(external), link)
            ignored = self.root / 'keep.cache'
            ignored.write_text('keep')
            for args in ({}, {'confirm': 1}, {'confirm': 'true'}):
                with self.assertRaises(VersionError): self.act('return_head', **args)
            with self.assertRaises(VersionError): self.act('return')
            state = self.act('return_head', confirm=True)
            self.assertEqual(state['branch'], 'release/test')
            self.assertFalse(state['preview'])
            h = History(self.root)
            self.assertEqual(h.git('rev-parse','HEAD^{tree}'),h.git('rev-parse',self.tip+'^{tree}'))
            self.assertEqual(self.file.read_text(), 'three')
            self.assertFalse(link.exists() or link.is_symlink())
            self.assertEqual(external.read_text(), 'do not touch')
            self.assertFalse(ignored.exists())
            self.assertFalse(self.act('status')['dirty'])

    def test_preflight_before_deleting(self):
        obstruction = self.root / 'keep.cache'
        obstruction.write_text('tracked at tip')
        self.act('commit', message='tracked ignored')
        self.act('preview', revision=self.first)
        obstruction.write_text('my local ignored data')
        pending = self.root / 'pending'
        pending.touch()
        (self.root / 'nested/.git').mkdir(parents=True)
        with self.assertRaises(VersionError): self.act('return_head', confirm=True)
        self.assertTrue(pending.exists())
        self.assertEqual(obstruction.read_text(), 'my local ignored data')
        (self.root / 'nested/.git').rmdir()
        self.assertFalse(self.act('return_head', confirm=True)['dirty'])
        self.assertEqual(obstruction.read_text(), 'tracked at tip')
        self.assertTrue((self.root / 'nested').is_dir())
