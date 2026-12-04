#!/usr/bin/env python3
"""Local-only history for an explicitly initialized decomp directory. JSON stdin/stdout."""
import contextlib
import difflib
import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys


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
        self.env = dict(PATH=os.defpath, HOME='/dev/null', XDG_CONFIG_HOME='/dev/null',
                        LC_ALL='C.UTF-8', GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL='/dev/null',
                        GIT_ATTR_NOSYSTEM='1', GIT_ALLOW_PROTOCOL='', GIT_TERMINAL_PROMPT='0',
                        GIT_NO_REPLACE_OBJECTS='1', GIT_LITERAL_PATHSPECS='1', GIT_EDITOR='false')

    def git(self, *args, check=True, data=None):
        cmd = ['git', '--git-dir='+str(self.meta), '--work-tree='+str(self.root),
               '-c', 'core.hooksPath=/dev/null', '-c', 'gc.auto=0', '-c', 'maintenance.auto=false',
               '-c', 'core.attributesFile=/dev/null', '-c', 'core.excludesFile=/dev/null',
               '-c', 'user.name=DNA Local History', '-c', 'user.email=local@dna.invalid',
               '-c', 'commit.gpgSign=false', '-c', 'core.looseCompression=1', *args]
        r = subprocess.run(cmd, input=data or b'', cwd=self.root, env=self.env, capture_output=True)
        if check and r.returncode:
            raise VersionError(text(r.stderr or r.stdout).strip()[:4096] or 'Git operation failed')
        return r.stdout if check else r

    def guard(self):
        require(self.meta.is_dir() and not self.meta.is_symlink(), 'External Git directories are not supported')
        # No linked metadata, worktree pointers, alternates or partial clones.
        for root, dirs, files in os.walk(self.meta):
            for name in dirs + files:
                p = Path(root, name)
                st = p.lstat()
                require(stat.S_ISDIR(st.st_mode) or (stat.S_ISREG(st.st_mode) and st.st_nlink == 1),
                        'External or non-regular Git metadata is not supported')
        require(self.marker.is_file() and self.marker.read_bytes() == b'DNA decomp v1\n',
                'This directory is not a DNA-managed local repository')
        require(not any((self.meta/p).exists() for p in ('commondir','worktrees','modules','objects/info/alternates',
                                                        'objects/info/http-alternates','info/grafts','config.worktree', 'remotes', 'branches/remote')),
                'Linked repositories and external object stores are not supported')
        # Parse without reading includes or using this repository's config as configuration.
        config = subprocess.run(['git','config','--no-includes','--file',str(self.meta/'config'),'-z','--list'],
                                cwd='/', env=self.env, check=True, capture_output=True).stdout
        allowed = {b'core.repositoryformatversion\n0', b'core.filemode\ntrue', b'core.bare\nfalse', b'core.logallrefupdates\ntrue'}
        require(set(config.rstrip(b'\0').split(b'\0')) <= allowed, 'Unsupported repository configuration (local history only)')
        head = (self.meta/'HEAD').read_text().strip()
        require(head.startswith('ref: refs/heads/') or re.fullmatch('[0-9a-f]{40}',head), 'Unsupported HEAD')

    def tree_guard(self):
        for root, dirs, files in os.walk(self.root, followlinks=False, onerror=lambda e: (_ for _ in ()).throw(e)):
            if Path(root) == self.root:
                if '.git' in dirs:
                    dirs.remove('.git')
            require(not any(n.casefold()=='.git' for n in dirs+files), 'Nested Git metadata is not supported')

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
        result = self.git('symbolic-ref','--quiet','--short','HEAD',check=False)
        branch = text(result.stdout).strip() or None
        raw = self.git('status','--porcelain=v1','--no-renames','-z','--untracked-files=all','--ignored=matching')
        changes = [dict(status=text(line[:2]).strip(),path=text(line[3:])) for line in raw.split(b'\0') if line]
        return dict(initialized=True, branch=branch, head=self.rev('HEAD'), dirty=bool(changes), changes=changes,
                    preview=branch is None, return_branch=self.preview_file.read_text() if self.preview_file.exists() else None,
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
            shutil.rmtree(self.meta)
            raise

    def log(self, limit):
        require(type(limit) is int and 1<=limit<=500,'limit must be 1–500')
        raw = self.git('log','--topo-order','--all','HEAD',f'-{limit}','-z','--format=%H%x00%h%x00%aI%x00%P%x00%B')
        rows = raw.rstrip(b'\0').split(b'\0'); result=[]
        for i in range(0,len(rows),5):
            sha,short,date,parents,msg=map(text,rows[i:i+5]);result.append(dict(hash=sha,short_hash=short,date=date,parents=parents.split(),message=msg.rstrip('\n')))
        return result

    def diff(self, args):
        target=self.rev(args.get('target') or 'HEAD')
        if args.get('base'):
            base=self.rev(args['base'])
        else:
            parents=text(self.git('show','-s','--format=%P',target)).split()
            base=parents[0] if parents else text(self.git('hash-object','-w','-t','tree','--stdin')).strip()
        path=args.get('path')
        extra=[] if path is None else [self.path(path)]
        rows=self.git('diff','--raw','--abbrev=40','--no-renames','-z',base,target,'--',*extra).rstrip(b'\0').split(b'\0')
        entries=[]; blobs=set()
        for header,name in zip(rows[::2],rows[1::2]):
            _,_,old,new,status=text(header).split(); old=None if old=='0'*40 else old; new=None if new=='0'*40 else new
            entries.append(dict(path=text(name),status=status,old_blob=old,new_blob=new))
            blobs.update(h for h in [old,new] if h)
        sizes={}
        if blobs:
            batch=self.git('cat-file','--batch-check=%(objectname) %(objectsize)',data=('\n'.join(blobs)+'\n').encode())
            sizes={h:int(n) for h,n in (line.split() for line in text(batch).splitlines())}
        for e in entries:
            e.update(old_size=sizes.get(e['old_blob']),new_size=sizes.get(e['new_blob']))
        patch=''; truncated=False
        if path and entries:
            e=entries[0]; maximum=max(e['old_size'] or 0,e['new_size'] or 0)
            if maximum<=256*1024:
                sides=[self.git('cat-file','blob',e[k]) if e[k] else b'' for k in ('old_blob','new_blob')]
                try:
                    require(not any(b'\0' in b for b in sides),'Binary file')
                    lines=[b.decode().splitlines(True) for b in sides]
                    patch=''.join(difflib.unified_diff(*lines,fromfile='a/'+path,tofile='b/'+path))
                except (UnicodeError, VersionError):
                    patch='Binary file changed'
            else:
                patch='Large file: content preview omitted'; truncated=True
            if len(patch)>65536: patch=patch[:65536];truncated=True
        return dict(files=entries,diff=patch,truncated=truncated)

    def path(self,value):
        require(isinstance(value,str) and value and not Path(value).is_absolute() and
                all(x not in ('','.','..') and x.casefold()!='.git' for x in value.split('/')), 'Invalid relative path')
        return value

    def run(self, action, args):
        require(isinstance(args,dict),'Expected JSON object')
        def message(default):
            msg=args.get('message') or args.get('title') or default
            require(isinstance(msg,str) and msg.strip() and len(msg)<=8192,'A commit message is required')
            reason=args.get('reason',''); require(isinstance(reason,str) and len(reason)<=8192,'Invalid reason')
            return msg.strip()+('\n\n'+reason.strip() if reason.strip() else '')
        # Lock the directory inode, not a worktree file, including initial creation.
        fd=os.open(self.root,os.O_RDONLY | os.O_DIRECTORY)
        with contextlib.ExitStack() as stack:
            stack.callback(os.close,fd);fcntl.flock(fd,fcntl.LOCK_EX)
            if action in ('status','overview') and not os.path.lexists(self.meta): return dict(initialized=False,dirty=False)
            if action=='init': self.init(message('Initial snapshot')); return self.state()
            if action=='delete_history':
                require(args.get('confirm') is True, 'Deleting all version history requires explicit confirmation')
                # Refuse mounted storage (including same-device bind mounts) before walking it.
                # Linux mountinfo encodes special bytes using backslash and three octal digits.
                meta = os.fsencode(self.meta)
                for line in Path('/proc/self/mountinfo').read_bytes().splitlines():
                    mount = re.sub(rb'\\([0-7]{3})', lambda m: bytes([int(m[1], 8)]), line.split()[4])
                    require(mount != meta and not mount.startswith(meta+b'/'), 'Mounted Git metadata is not supported')
                self.guard()
                # Never switch, reset, clean, stage or even refresh the working tree.
                shutil.rmtree(self.meta)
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
            if action=='commit':
                require(not s['preview'],'Return to a branch before committing');self.snapshot(message(None));return self.state()
            require(not s['dirty'],'Uncommitted changes: commit or move them before changing versions')
            self.tree_guard()
            if action=='return':
                require(s['preview'] and s['return_branch'],'No preview to return from')
                name=self.name(s['return_branch']);self.git('switch','--no-guess',name);self.preview_file.unlink()
            else:
                require(not s['preview'],'Return from preview first')
                if action=='preview':
                    rev=self.rev(args.get('revision'));self.preview_file.write_text(s['branch'])
                    try: self.git('switch','--detach',rev)
                    except BaseException: self.preview_file.unlink();raise
                elif action=='rollback':
                    target=self.rev(args.get('revision'));msg=message('Restore '+target[:12]);self.git('read-tree','-m','-u','HEAD',target)
                    self.git('commit','--allow-empty','-m',msg)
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
