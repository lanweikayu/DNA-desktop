#!/usr/bin/env python3
"""Real, unmounted EXT4 roundtrip with repository metadata outside the partition."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

SRC = Path(__file__).resolve().parents[1] / 'src'


class Ext4VersionIsolation(unittest.TestCase):
    def test_roundtrip(self):
        with tempfile.TemporaryDirectory(prefix='dna-ext4-version-') as tmp:
            home = Path(tmp)
            project = home / 'DNA' / 'fixture'
            decomp = project / 'decomp'
            img = project / 'input' / 'vendor.img'
            img.parent.mkdir(parents=True)
            seed = home / 'seed'
            seed.mkdir()
            (seed / 'sample').write_text('original')
            env = dict(HOME=tmp, PATH='/usr/sbin:/usr/bin:/sbin:/bin', LC_ALL='C.UTF-8',
                       GIT_CONFIG_NOSYSTEM='1', DNA_TOOLS_DIR=str(SRC / 'tools'),
                       PYTHONDONTWRITEBYTECODE='1')
            if os.name == 'nt':
                tool_dir = Path(os.environ.get('DNA_TOOLS_DIR', SRC / 'tools-windows'))
                env.update(os.environ, HOME=tmp, USERPROFILE=tmp, PYTHONUTF8='1', LC_ALL='C.UTF-8',
                           PATH=str(tool_dir) + os.pathsep + os.environ['PATH'], DNA_TOOLS_DIR=str(tool_dir))

            def run(*args, success=True):
                p = subprocess.run(args, cwd=home, env=env, stdout=subprocess.PIPE,
                                   stderr=subprocess.STDOUT, encoding='utf-8', errors='replace', timeout=60)
                self.assertEqual(p.returncode == 0, success, p.stdout)
                return p.stdout

            def cli(*args, **kwargs):
                return run(sys.executable, SRC / 'engine/dna_cli.py', *args, '--project', project, **kwargs)

            def extract(**kwargs):
                return cli('extract', img.name, **kwargs)

            def pack(**kwargs):
                return cli('repack', 'vendor', '--fs', 'ext4', '--format', '0', **kwargs)

            mke2fs = tool_dir / 'mke2fs.exe' if os.name == 'nt' else 'mke2fs'
            run(mke2fs, '-q', '-F', '-t', 'ext4', '-b', '4096', '-d', seed.as_posix(), img.as_posix(), '2048')
            extract()
            partition = decomp / 'vendor'
            self.assertEqual((partition / 'sample').read_text(), 'original')
            self.assertFalse(list(project.rglob('.git')))
            pack()
            self.assertFalse(list(project.rglob('.git')))

            # An explicitly created, unborn repository must stay unborn and byte-identical.
            run('git', '-C', decomp, 'init', '-q')
            run('git', '-C', decomp, 'add', 'vendor/sample')
            repo = decomp / '.git'

            def snapshot():
                return {f.relative_to(repo): f.read_bytes() for f in repo.rglob('*') if f.is_file()}

            before = snapshot()
            (partition / 'sample').write_text('modified')
            pack()
            self.assertEqual(snapshot(), before)
            out = project / 'out' / img.name
            dump = home / 'dump'
            dump.mkdir()
            if os.name == 'nt':
                # Inspect with the bundled Python reader; debugfs is not distributed on Windows.
                sys.path.insert(0, str(SRC / 'engine'))
                from imgextractor import Extractor
                Extractor().main(str(out), str(dump))
                dump = dump / 'vendor'
            else:
                run('debugfs', '-R', f'rdump / {dump}', out)
            self.assertEqual((dump / 'sample').read_text(), 'modified')
            self.assertFalse(any(f.name.casefold() == '.git' for f in dump.rglob('*')))
            extract()
            self.assertEqual((partition / 'sample').read_text(), 'original')
            self.assertEqual(snapshot(), before)

            # A repository inside a partition is never packed or deleted during extraction.
            marker = partition / '.git'
            marker.write_text('gitdir: ../external-repository\n')
            saved = home / 'saved.img'
            shutil.copyfile(out, saved)
            self.assertIn('.git', pack(success=False))
            self.assertEqual(out.read_bytes(), saved.read_bytes())
            self.assertIn('.git', extract(success=False))
            self.assertEqual(marker.read_text(), 'gitdir: ../external-repository\n')
            self.assertEqual(snapshot(), before)


if __name__ == '__main__':
    unittest.main()
