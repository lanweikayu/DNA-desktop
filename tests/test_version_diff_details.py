"""Line-level working and historical previews against real temporary repositories."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src/engine'))
from decomp_versions import History, VersionError
from rom_links import create_link


class DiffDetails(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / 'decomp'
        self.root.mkdir()
        self.history = History(self.root)

    def diff(self, **args):
        return self.history.run('diff', args)

    def test_edit_root_working_and_historical(self):
        files = {'build.prop': ('ro.test=old', 'ro.test=new'), '日志.txt': ('旧文本', '新文本'),
                 'x.json': ('{"key":1}', '{"key":2}'), 'readme.md': ('# Old', '# New'),
                 'config.xml': ('<old/>', '<new/>')}
        for name, (old, _) in files.items():
            (self.root/name).write_text(old, encoding='utf-8')
        initial = self.history.run('init', {})['head']
        for name, (old, new) in files.items():
            self.assertIn('+'+old+'\n', self.diff(path=name, target=initial)['diff'])
            (self.root/name).write_text(new, encoding='utf-8')
            patch = self.diff(path=name, working=True)['diff']
            self.assertIn('-'+old+'\n', patch)
            self.assertIn('+'+new+'\n', patch)
        edited = self.history.run('commit', {'message':'edit'})['head']
        for name, (old, new) in files.items():
            patch = self.diff(path=name, base=initial, target=edited)
            self.assertEqual(patch['kind'], 'text')
            self.assertIn('-'+old+'\n', patch['diff'])
            self.assertIn('+'+new+'\n', patch['diff'])
        self.assertEqual(self.diff(working=True)['files'], [])

    def test_added_deleted_binary_large_and_utf16(self):
        (self.root/'.gitignore').write_text('*.xml\n')
        (self.root/'deleted.txt').write_text('remove\n')
        self.history.run('init', {})
        (self.root/'deleted.txt').unlink()
        (self.root/'data.xml').write_text('<新增/>', encoding='utf-16')
        (self.root/'binary.apk').write_bytes(b'PK\x00\xff')
        (self.root/'large.bin').write_bytes(b'x'*(History.PREVIEW_LIMIT+1))
        before = self.history.git('ls-files','--stage')
        self.assertEqual({x['path'] for x in self.diff(working=True)['files']},
                         {'data.xml','deleted.txt','binary.apk','large.bin'})
        self.assertIn('-remove', self.diff(working=True,path='deleted.txt')['diff'])
        self.assertIn('+<新增/>', self.diff(working=True,path='data.xml')['diff'])
        self.assertEqual(self.diff(working=True,path='binary.apk')['kind'], 'binary')
        self.assertEqual(self.diff(working=True,path='large.bin')['kind'], 'large')
        self.assertEqual(self.history.git('ls-files','--stage'), before)
        with self.assertRaises(VersionError):
            self.diff(path='../outside',working=True)

    def test_external_link_not_dereferenced(self):
        (self.root/'nested').mkdir()
        (self.root/'nested/x').write_text('tracked\n')
        self.history.run('init', {})
        outside = self.root.parent/'outside'
        outside.mkdir()
        (outside/'x').write_text('private\n')
        (self.root/'nested/x').unlink()
        (self.root/'nested').rmdir()
        create_link(str(outside), self.root/'nested')
        patch = self.diff(working=True,path='nested')['diff']
        self.assertIn(str(outside), patch)
        self.assertNotIn('private', self.diff(working=True,path='nested/x')['diff'])
        if sys.platform == 'win32':
            import _winapi
            (self.root/'nested').unlink()
            _winapi.CreateJunction(str(outside), str(self.root/'nested'))
            self.assertEqual(self.history.work_file('nested/x', True), (None, None))


if __name__ == '__main__':
    unittest.main()
