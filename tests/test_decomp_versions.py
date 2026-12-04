"""Local history integration tests: no network, test repositories are temporary."""
from pathlib import Path
import os
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src/engine'))
from decomp_versions import History, VersionError
from rom_links import create_link


class LocalHistory(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory();self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)/'decomp';self.root.mkdir();self.h=History(self.root)
        self.f=self.root/'sample.txt';self.f.write_text('original\n')

    def act(self,action,**args):
        return self.h.run(action,args)

    def test_opt_in_snapshot_rollback_and_diff(self):
        self.assertFalse(self.act('status')['initialized']);self.assertFalse((self.root/'.git').exists())
        initial=self.act('init')['head'];self.act('tag',name='baseline');self.assertEqual(self.act('tags')['tags'][0]['hash'],initial)
        self.f.write_text('revision\n'); apk=self.root/'pkg.apk';apk.write_bytes(b'PK\0\xff')
        with self.assertRaises(VersionError): self.act('preview',revision=initial)
        edited=self.act('commit',message='revision',reason='because')['head']
        self.assertIn('+revision',self.act('diff',path=self.f.name)['diff']);self.assertIn('Binary',self.act('diff',path=apk.name)['diff'])
        self.assertTrue(self.act('preview',revision='baseline')['preview']); self.assertFalse(apk.exists())
        self.assertNotEqual(self.act('return')['head'],edited);self.assertTrue(apk.exists())
        restored=self.act('rollback',revision=initial,confirm=True)['head'];self.assertEqual(restored,initial)
        self.assertEqual([r['hash'] for r in self.act('log')['commits']],[initial]);self.assertEqual(self.f.read_text(),'original\n')

    def test_delete_requires_confirmation_and_managed_repository(self):
        self.act('init'); meta=self.root/'.git'; head=(meta/'HEAD').read_bytes()
        for args in ({}, {'confirm':False}, {'confirm':1}, {'confirm':'true'}):
            with self.assertRaises(VersionError): self.act('delete_history',**args)
            self.assertEqual((meta/'HEAD').read_bytes(),head)
        self.h.marker.unlink()
        with self.assertRaises(VersionError): self.act('delete_history',confirm=True)
        self.assertEqual((meta/'HEAD').read_bytes(),head)
        other=self.root.parent/'external-repo'; meta.rename(other)
        if os.name == 'nt':
            import _winapi
            _winapi.CreateJunction(str(other), str(meta))
        else:
            meta.symlink_to(other)
        with self.assertRaises(VersionError): self.act('delete_history',confirm=True)
        self.assertEqual(meta.resolve(), other); self.assertEqual((other/'HEAD').read_bytes(),head)

    def check_delete_preserves_tree(self, preview, dirty):
        self.f.chmod(0o755); initial=self.act('init')['head']
        self.f.write_text('latest'); later=self.root/'later'; later.write_bytes(b'new')
        self.act('commit',message='next'); self.act('tag',name='latest')
        if preview: self.act('preview',revision=initial)
        if dirty: self.f.write_bytes(b'changed\0\xff'); (self.root/'untracked').write_text('keep')
        (self.root/'empty').mkdir(); outside=self.root.parent/'untouched'; outside.write_text('external')
        create_link(str(outside), self.root/'linked')
        def snapshot():
            result={}
            for p in self.root.iterdir():
                if p.name=='.git': continue
                st=p.lstat(); data=os.readlink(p) if p.is_symlink() else None if p.is_dir() else p.read_bytes()
                result[p.name]=(st.st_mode,st.st_ino,st.st_mtime_ns,data)
            return result
        before=snapshot(); self.assertFalse(self.act('delete_history',confirm=True)['initialized'])
        self.assertFalse(os.path.lexists(self.root/'.git')); self.assertEqual(before,snapshot())
        self.assertEqual(outside.read_text(),'external');self.assertFalse(self.act('overview')['initialized'])
        self.assertTrue(self.act('init')['initialized']); self.assertEqual(len(self.act('log')['commits']),1)

    def test_delete_current_history(self): self.check_delete_preserves_tree(False,False)
    def test_delete_dirty_history(self): self.check_delete_preserves_tree(False,True)
    def test_delete_preview_history(self): self.check_delete_preserves_tree(True,False)

    def test_conflict_abort_and_resolve(self):
        self.act('init');self.act('branch',name='feature');self.act('switch',branch='feature');self.f.write_text('their\n')
        theirs=self.act('commit',message='their edit')['head'];self.act('switch',branch='main');self.f.write_text('ours\n')
        ours=self.act('commit',message='our edit')['head']
        for abort in (True,False):
            with self.assertRaises(VersionError): self.act('merge',branch='feature')
            self.assertTrue(self.act('status')['merging'])
            with self.assertRaises(VersionError): self.act('merge_continue')
            if abort: self.assertEqual(self.act('merge_abort')['head'],ours)
            else:
                self.act('resolve',path='sample.txt',choice='theirs');self.act('merge_continue')
                self.assertEqual(self.f.read_text(),'their\n');self.assertEqual(self.act('log')['commits'][0]['parents'],[ours,theirs])

    def test_reject_nested_external_and_untrusted_metadata(self):
        nested=self.root/'system/.git';nested.mkdir(parents=True)
        with self.assertRaises(VersionError): self.act('init')
        nested.rmdir();self.act('init');cfg=self.root/'.git/config';original=cfg.read_text()
        cfg.write_text(original+'\n[include]\n path = /dev/null\n')
        with self.assertRaises(VersionError): self.act('status')
        cfg.write_text(original); (self.root/'.git/objects/info').mkdir(exist_ok=True);(self.root/'.git/objects/info/alternates').write_text('/external')
        with self.assertRaises(VersionError): self.act('status')

    def test_ignored_files_and_hooks(self):
        (self.root/'.gitignore').write_text('*.apk\n'); self.act('init');hook=self.root/'.git/hooks/pre-commit';hook.parent.mkdir(exist_ok=True)
        hook.write_text('#!/bin/sh\nexit 1\n');hook.chmod(0o755)
        (self.root/'one.apk').write_text('included');self.assertTrue(self.act('status')['dirty']);self.act('commit',message='include ignored files')
        self.assertFalse(self.act('status')['dirty'])


if __name__=='__main__': unittest.main()
