#!/usr/bin/env python3
"""Local-only history for an explicitly initialized decomp directory. JSON stdin/stdout."""
import contextlib
import difflib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
# CPython's Windows embeddable distribution isolates sys.path from argv[0].
sys.path.insert(0, str(Path(__file__).resolve().parent))
from history_platform import has_mounts, is_reparse, project_lock, remove_metadata, windows_work_file
from rom_links import decode_link


class VersionError(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise VersionError(message)


def text(data):
    return data.decode('utf-8', 'replace')


class History:
    def __init__(self, root):
        self.root = Path(root).absolute()
        require(self.root.name == 'decomp' and self.root.is_dir() and self.root.resolve() == self.root,
                'Expected a real decomp directory, not a symbolic link')
        self.meta = self.root / '.git'
        self.marker = self.meta / 'dna-version-format'
        self.preview_file = self.meta / 'dna-return-branch'
        bundled_git = Path(__file__).resolve().parents[1] / 'git/cmd/git.exe'
        self.executable = str(bundled_git) if os.name == 'nt' and bundled_git.is_file() else shutil.which('git')
        self.env = dict(PATH=os.defpath, HOME='/dev/null', XDG_CONFIG_HOME='/dev/null',
                        LC_ALL='C.UTF-8', GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL='/dev/null',
                        GIT_ATTR_NOSYSTEM='1', GIT_ALLOW_PROTOCOL='', GIT_TERMINAL_PROMPT='0',
                        GIT_NO_REPLACE_OBJECTS='1', GIT_LITERAL_PATHSPECS='1', GIT_EDITOR='false')
        if os.name == 'nt':
            for name in ('SystemRoot', 'TEMP', 'TMP', 'ComSpec'):
                if name in os.environ:
                    self.env[name] = os.environ[name]
            self.env['PATH'] = os.pathsep.join([str(Path(self.executable).parent) if self.executable else '',
                                                str(Path(os.environ['SystemRoot']) / 'System32')])

    def git(self, *args, check=True, data=None):
        require(self.executable, 'Git was not found')
        cmd = [self.executable, '--git-dir='+str(self.meta), '--work-tree='+str(self.root),
               '-c', 'core.hooksPath=/dev/null', '-c', 'gc.auto=0', '-c', 'maintenance.auto=false',
               '-c', 'core.attributesFile=/dev/null', '-c', 'core.excludesFile=/dev/null',
               '-c', 'user.name=DNA Local History', '-c', 'user.email=local@dna.invalid',
               '-c', 'commit.gpgSign=false', '-c', 'core.looseCompression=1',
               '-c', 'core.autocrlf=false', '-c', 'core.longpaths=true', *args]
        r = subprocess.run(cmd, input=data or b'', cwd=self.root, env=self.env, capture_output=True,
                           creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        if check and r.returncode:
            raise VersionError(text(r.stderr or r.stdout).strip()[:4096] or 'Git operation failed')
        return r.stdout if check else r

    def guard(self):
        require(self.meta.is_dir() and not self.meta.is_symlink() and not is_reparse(self.meta.lstat()),
                'External Git directories are not supported')
        # No linked metadata, worktree pointers, alternates or partial clones.
        for root, dirs, files in os.walk(self.meta):
            for name in dirs + files:
                p = Path(root, name)
                st = p.lstat()
                require(not is_reparse(st) and (stat.S_ISDIR(st.st_mode) or (stat.S_ISREG(st.st_mode) and st.st_nlink == 1)),
                        'External or non-regular Git metadata is not supported')
        require(self.marker.is_file() and self.marker.read_bytes() == b'DNA decomp v1\n',
                'This directory is not a DNA-managed local repository')
        require(not any((self.meta/p).exists() for p in ('commondir','worktrees','modules','objects/info/alternates',
                                                        'objects/info/http-alternates','info/grafts','config.worktree', 'remotes', 'branches/remote')),
                'Linked repositories and external object stores are not supported')
        # Parse without reading includes or using this repository's config as configuration.
        config = subprocess.run([self.executable,'config','--no-includes','--file',str(self.meta/'config'),'-z','--list'],
                                cwd=self.root.anchor, env=self.env, check=True, capture_output=True,
                                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0)).stdout
        allowed = {b'core.repositoryformatversion\n0', b'core.filemode\ntrue', b'core.bare\nfalse', b'core.logallrefupdates\ntrue'}
        if os.name == 'nt':
            allowed.update([b'core.filemode\nfalse', b'core.ignorecase\ntrue', b'core.symlinks\nfalse'])
        require(set(config.rstrip(b'\0').split(b'\0')) <= allowed, 'Unsupported repository configuration (local history only)')
        head = (self.meta/'HEAD').read_text(encoding='utf-8').strip()
        require(head.startswith('ref: refs/heads/') or re.fullmatch('[0-9a-f]{40}',head), 'Unsupported HEAD')

    def tree_guard(self):
        for root, dirs, files in os.walk(self.root, followlinks=False, onerror=lambda e: (_ for _ in ()).throw(e)):
            if Path(root) == self.root:
                if '.git' in dirs:
                    dirs.remove('.git')
            require(not any(n.casefold()=='.git' for n in dirs+files), 'Nested Git metadata is not supported')
            if os.name == 'nt':
                for name in dirs:
                    entry = (Path(root) / name).lstat()
                    require(not is_reparse(entry) or stat.S_ISLNK(entry.st_mode), 'Mounted project content is not supported')

    def name(self, value):
        require(isinstance(value,str) and value and not value.startswith('-') and value != 'HEAD' and len(value)<=200,
                'Invalid branch name')
        self.git('check-ref-format','refs/heads/'+value)
        return value

    def rev(self, value):
        require(isinstance(value,str), 'Missing revision')
        if value == 'HEAD' or re.fullmatch(r'[0-9a-fA-F]{4,40}',value):
            ref = value
        else:
            name = self.name(value)
            ref = 'refs/heads/'+name
            if self.git('show-ref','--verify','--quiet',ref,check=False).returncode:
                ref = 'refs/tags/'+name
        return text(self.git('rev-parse','--verify',ref+'^{commit}')).strip()

    def state(self):
        result = self.git('symbolic-ref','--quiet','HEAD',check=False)
        # --short can report heads/main when a tag is also named main.
        branch = text(result.stdout).strip()[len('refs/heads/'):] or None
        origin = original_tip = None
        if self.preview_file.exists():
            record = self.preview_file.read_text(encoding='utf-8').splitlines()
            if len(record) == 2:
                origin, original_tip = record
                require(branch == origin and re.fullmatch('[0-9a-f]{40}', original_tip),
                        'Temporary rollback record does not match the current branch')
                require(not self.git('merge-base','--is-ancestor',original_tip,'HEAD',check=False).returncode,
                        'Temporary rollback origin is no longer an ancestor')
            elif branch is None:
                require(len(record) == 1, 'Invalid legacy preview record')
                origin = record[0]
        raw = self.git('status','--porcelain=v1','--no-renames','-z','--untracked-files=all','--ignored=matching')
        changes = [dict(status=text(line[:2]).strip(),path=text(line[3:])) for line in raw.split(b'\0') if line]
        return dict(initialized=True, branch=branch, head=self.rev('HEAD'), dirty=bool(changes), changes=changes,
                    preview=branch is None or original_tip is not None, return_branch=origin, preview_branch=origin,
                    return_revision=original_tip,
                    merging=(self.meta/'MERGE_HEAD').exists())

    def snapshot(self, msg, empty=False):
        self.tree_guard()
        self.git('add','--force','--all','--','.')
        self.git('commit',*(['--allow-empty'] if empty else []),'-m',msg)

    def init(self, msg):
        require(not os.path.lexists(self.meta),'Repository already exists')
        self.tree_guard()
        self.meta.mkdir(mode=0o700)
        try:
            self.git('init','--template=','--initial-branch=main')
            self.marker.write_bytes(b'DNA decomp v1\n')
            # Local snapshots must not transform bytes based on ROM .gitattributes.
            (self.meta/'info').mkdir(exist_ok=True)
            (self.meta/'info/attributes').write_text('* -text -ident -filter -working-tree-encoding -crlf !eol\n')
            self.snapshot(msg,True)
        except BaseException:
            remove_metadata(self.meta)
            raise

    def log(self, limit):
        require(type(limit) is int and 1<=limit<=500,'limit must be 1–500')
        raw = self.git('log','--topo-order','--all','HEAD',f'-{limit}','-z','--format=%H%x00%h%x00%aI%x00%P%x00%B')
        rows = raw.rstrip(b'\0').split(b'\0'); result=[]
        for i in range(0,len(rows),5):
            sha,short,date,parents,msg=map(text,rows[i:i+5]);result.append(dict(hash=sha,short_hash=short,date=date,parents=parents.split(),message=msg.rstrip('\n')))
        return result

    PREVIEW_LIMIT = 1024 * 1024
    PATCH_LIMIT = 65536

    def work_file(self, path, read=False):
        """Inspect the file itself, never following a ROM symlink (including ancestors)."""
        parts = self.path(path).split('/')
        if os.name == 'nt':
            return windows_work_file(self.root, parts, self.PREVIEW_LIMIT, read)
        directory = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
        with contextlib.ExitStack() as stack:
            def opened(name, flags, parent=None):
                fd = os.open(name, flags, dir_fd=parent)
                stack.callback(os.close, fd)
                return fd
            fd = opened(self.root, directory)
            try:
                for part in parts[:-1]:
                    fd = opened(part, directory, fd)
                name = parts[-1]
                st = os.stat(name, dir_fd=fd, follow_symlinks=False)
                if stat.S_ISLNK(st.st_mode):
                    data = os.fsencode(os.readlink(name, dir_fd=fd))
                    return len(data), data if read else None
                if not stat.S_ISREG(st.st_mode):
                    return None, None
                if not read or st.st_size > self.PREVIEW_LIMIT:
                    return st.st_size, None
                file_fd = opened(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, fd)
                require(stat.S_ISREG(os.fstat(file_fd).st_mode), 'File changed during preview')
                with os.fdopen(file_fd, 'rb', closefd=False) as stream:
                    data = stream.read(self.PREVIEW_LIMIT + 1)
                return len(data), data
            except (FileNotFoundError, NotADirectoryError):
                return None, None

    @staticmethod
    def preview_lines(data):
        if os.name == 'nt':
            link = decode_link(data)
            if link is not None:
                return [link]
        # Android XML may be UTF-16; a NUL byte alone is not a binary test for BOM text.
        encoding = ('utf-32' if data.startswith((b'\xff\xfe\0\0', b'\0\0\xfe\xff')) else
                    'utf-16' if data.startswith((b'\xff\xfe', b'\xfe\xff')) else 'utf-8')
        value = data.decode(encoding)
        if any(ord(ch) < 32 and ch not in '\t\n\r\f' for ch in value):
            raise ValueError('Binary data')
        return value.splitlines(keepends=True)

    def diff(self, args):
        working = args.get('working', False)
        require(type(working) is bool, 'working must be a boolean')
        require(not working or not args.get('target'), 'Working comparison cannot specify a target revision')
        target = None if working else self.rev(args.get('target') or 'HEAD')
        if args.get('base') or working:
            base = self.rev(args.get('base') or 'HEAD')
        else:
            parents = text(self.git('show', '-s', '--format=%P', target)).split()
            base = parents[0] if parents else text(self.git('hash-object', '-t', 'tree', '--stdin')).strip()
        path = args.get('path')
        extra = [] if path is None else [self.path(path)]
        rows = self.git('diff', '--raw', '--abbrev=40', '--no-renames', '-z', base,
                        *([target] if target else []), '--', *extra).rstrip(b'\0').split(b'\0')
        files = {}
        blobs = set()
        for header, name in zip(rows[::2], rows[1::2]):
            _, _, old, new, status = text(header).split()
            old = None if old == '0'*40 else old
            new = None if new == '0'*40 else new
            files[text(name)] = dict(path=text(name), status=status, old_blob=old, new_blob=new)
            blobs.update(h for h in (old, new) if h)
        if working:
            # Snapshot uses git add --force, so list ignored files too (no exclude rules).
            for name in self.git('ls-files', '--others', '-z', '--', *extra).split(b'\0'):
                if name:
                    key = text(name)
                    if key in files:
                        files[key]['status'] = 'M' if files[key]['old_blob'] else 'A'
                    else:
                        files[key] = dict(path=key, status='A', old_blob=None, new_blob=None)
        sizes = {}
        if blobs:
            batch = self.git('cat-file', '--batch-check=%(objectname) %(objectsize)',
                             data=('\n'.join(blobs)+'\n').encode())
            sizes = {h:int(n) for h,n in (line.split() for line in text(batch).splitlines())}
        live = None
        for e in files.values():
            e.update(old_size=sizes.get(e['old_blob']), new_size=sizes.get(e['new_blob']))
            if working:
                e['new_size'], data = self.work_file(e['path'], read=path == e['path'])
                if path == e['path']:
                    live = data
        patch, kind, truncated = '', 'none', False
        if path in files:
            e = files[path]
            if max(e['old_size'] or 0, e['new_size'] or 0) > self.PREVIEW_LIMIT:
                kind, patch, truncated = 'large', 'Large file: content preview omitted', True
            else:
                def blob(h):
                    return self.git('cat-file', 'blob', h) if h else b''
                before = blob(e['old_blob'])
                after = (live or b'') if working else blob(e['new_blob'])
                try:
                    lines = self.preview_lines(before), self.preview_lines(after)
                except ValueError:
                    kind, patch = 'binary', 'Binary file changed'
                else:
                    src = '/dev/null' if e['old_size'] is None else 'a/'+path
                    dst = '/dev/null' if e['new_size'] is None else 'b/'+path
                    kind = 'text'
                    for line in difflib.unified_diff(*lines, fromfile=src, tofile=dst):
                        if not line.endswith('\n'):
                            line += '\n\\ No newline at end of file\n'
                        patch += line
                        if len(patch) > self.PATCH_LIMIT:
                            patch, truncated = patch[:self.PATCH_LIMIT], True
                            break
                    if not patch:
                        kind = 'metadata'
                        patch = ('Empty file added' if e['old_size'] is None else
                                 'Empty file removed' if e['new_size'] is None else
                                 'File metadata or encoding changed; no line changes')
        return dict(files=[files[p] for p in sorted(files)], diff=patch, kind=kind, truncated=truncated)

    def path(self,value):
        require(isinstance(value,str) and value and not Path(value).is_absolute() and
                all(x not in ('','.','..') and x.casefold()!='.git' for x in value.split('/')), 'Invalid relative path')
        if os.name == 'nt':
            require(not Path(value).drive and '\\' not in value and
                    not any(os.path.isreserved(p) for p in value.split('/')), 'Invalid relative path')
        return value

    def save_origin(self, branch, revision):
        # Atomic replacement prevents a partial record after a process restart.
        with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=self.meta, delete=False) as tmp:
            tmp.write(branch+'\n'+revision+'\n')
        os.replace(tmp.name, self.preview_file)

    def restore_commit(self, revision, message):
        self.git('read-tree','-m','-u','HEAD',revision)
        self.git('commit','--allow-empty','-m',message)

    def return_head(self, state):
        name = self.name(state['branch'] or state['return_branch'])
        ref = 'refs/heads/'+name
        tip = text(self.git('show-ref','--verify','--hash',ref)).strip()
        target = state['return_revision'] or tip
        require(not any((self.meta/p).exists() for p in ('index.lock','HEAD.lock')), 'Repository is busy')
        # Refuse bind mounts too: Git must never delete files on another tree.
        require(not has_mounts(self.root), 'Mounted project content is not supported')
        self.tree_guard()
        self.git('read-tree','--reset','-n','-u',target)
        # Restore tracked files before deleting unrelated untracked files. Git's
        # reset-style checkout also handles untracked objects blocking target paths.
        if state['return_revision']:
            self.git('read-tree','--reset','-u',target)
        else:
            self.git('switch','--discard-changes','--no-guess','--',name)
        # Like status and snapshot, count ignored files too. Give clean literal
        # file paths so unrelated empty ROM directories are not removed by -d.
        pending = self.git('ls-files','--others','-z').split(b'\0')
        batch = []; size = 0
        for path in pending:
            if not path: continue
            batch.append(os.fsdecode(path)); size += len(path) + 8
            if size >= (8000 if os.name == 'nt' else 65536):
                self.git('clean','-fx','--',*batch); batch = []; size = 0
        if batch: self.git('clean','-fx','--',*batch)
        if state['return_revision']:
            self.git('commit','--allow-empty','-m','Return to '+target[:12])
        if state['preview']: self.preview_file.unlink()
        return self.state()

    def run(self, action, args):
        require(isinstance(args,dict),'Expected JSON object')
        def message(default):
            msg=args.get('message') or args.get('title') or default
            require(isinstance(msg,str) and msg.strip() and len(msg)<=8192,'A commit message is required')
            reason=args.get('reason',''); require(isinstance(reason,str) and len(reason)<=8192,'Invalid reason')
            return msg.strip()+('\n\n'+reason.strip() if reason.strip() else '')
        with project_lock(self.root):
            if action in ('status','overview') and not os.path.lexists(self.meta): return dict(initialized=False,dirty=False)
            if action=='init': self.init(message('Initial snapshot')); return self.state()
            if action=='delete_history':
                require(args.get('confirm') is True, 'Deleting all version history requires explicit confirmation')
                # Refuse mounted storage (including same-device bind mounts) before walking it.
                # Linux mountinfo encodes special bytes using backslash and three octal digits.
                require(not has_mounts(self.meta), 'Mounted Git metadata is not supported')
                self.guard()
                # Never switch, reset, clean, stage or even refresh the working tree.
                remove_metadata(self.meta)
                return dict(initialized=False, dirty=False)
            self.guard(); s=self.state()
            if action=='status': return s
            if action in ('branches','overview'):
                lines=text(self.git('for-each-ref','--format=%(refname:strip=2)%09%(objectname)','refs/heads')).splitlines()
                refs = dict(branches=[dict(name=n,hash=h,current=n==s['branch']) for n,h in (line.split('\t') for line in lines)])
                if action=='overview': return dict(**s, **refs, commits=self.log(100))
                return refs
            if action=='tags':
                lines=text(self.git('for-each-ref','--format=%(refname:strip=2)%09%(objectname)','refs/tags')).splitlines()
                return dict(tags=[dict(name=n,hash=h) for n,h in (line.split('\t') for line in lines)])
            if action=='tag':
                self.git('tag',self.name(args.get('name')),self.rev(args.get('revision') or 'HEAD')); return self.state()
            if action=='log': return dict(commits=self.log(args.get('limit',100)))
            if action=='diff': return self.diff(args)
            if action=='merge_abort':
                require(s['merging'],'No merge in progress'); self.git('merge','--abort');return self.state()
            if action=='merge_continue':
                require(s['merging'],'No merge in progress'); self.tree_guard()
                require(not self.git('ls-files','-u'), 'Unresolved conflicts; resolve and stage the files first')
                self.git('commit','-m',message('Merge resolved changes'));return self.state()
            if action=='resolve':
                require(s['merging'],'No merge in progress');p=self.path(args.get('path'))
                stages=self.git('ls-files','-u','-z','--',p)
                require(stages,'Not a conflicting path')
                choice=args.get('choice','working');require(choice in ('ours','theirs','working'),'Unknown resolution choice')
                if choice!='working':
                    stage=b'2' if choice=='ours' else b'3'
                    if stage in [r.split(b'\t',1)[0].split()[-1] for r in stages.split(b'\0') if r]:
                        self.git('checkout','--'+choice,'--',p)
                    else:
                        self.git('rm','--',p);return self.state()
                self.git('add','-A','--',p);return self.state()
            require(not s['merging'],'Finish or abort the current merge first')
            if action=='return_head':
                require(args.get('confirm') is True,'Returning to HEAD requires explicit confirmation')
                require(s['branch'] or s['return_branch'],'No recorded preview branch to return to')
                return self.return_head(s)
            if action=='commit':
                require(not s['preview'],'Return to a branch before committing');self.snapshot(message(None));return self.state()
            require(not s['dirty'],'Uncommitted changes: commit or move them before changing versions')
            self.tree_guard()
            if action=='return':
                require(s['preview'] and s['return_branch'],'No recorded preview branch to return to')
                if s['return_revision']:
                    self.restore_commit(s['return_revision'],message('Return to '+s['return_revision'][:12]))
                else:  # Old detached preview: the origin branch never moved.
                    self.git('switch','--no-guess','--',self.name(s['return_branch']))
                self.preview_file.unlink()
            elif action=='preview':
                rev=self.rev(args.get('revision')); msg=message('Temporary rollback to '+rev[:12])
                if not s['branch']:
                    # Upgrade an old detached preview before appending the first commit.
                    require(s['return_branch'],'No recorded preview branch to return to')
                    self.git('switch','--no-guess','--',self.name(s['return_branch']))
                    s=self.state()
                if not s['return_revision']: self.save_origin(s['branch'],s['head'])
                self.restore_commit(rev,msg)
            else:
                require(not s['preview'],'Return from preview first')
                if action=='rollback':
                    require(args.get('confirm') is True,'Permanent rollback requires explicit confirmation')
                    target=self.rev(args.get('revision'))
                    require(not self.git('merge-base','--is-ancestor',target,s['head'],check=False).returncode,
                            'Permanent rollback target must be an ancestor of the current branch')
                    self.git('reset','--keep',target)
                elif action=='branch': self.git('branch',self.name(args.get('name')))
                elif action=='switch': self.git('switch','--no-guess',self.name(args.get('branch')))
                elif action=='merge':
                    name=self.name(args.get('branch'));self.git('merge','--no-ff','--no-edit','-m',message('Merge '+name),'refs/heads/'+name)
                else: raise VersionError('Unknown operation: '+action)
            return self.state()


if __name__ == '__main__':
    try:
        require(len(sys.argv)==3,'Usage: decomp_versions.py DECOMP ACTION')
        body=sys.stdin.buffer.read(65537); require(len(body)<=65536,'Request too large')
        result=History(sys.argv[1]).run(sys.argv[2],json.loads(body or b'{}'))
        print(json.dumps(dict(ok=True,**result),ensure_ascii=True))
    except (ValueError,OSError,subprocess.SubprocessError) as exc:
        print(json.dumps(dict(ok=False,error=str(exc)),ensure_ascii=True)); sys.exit(1)
