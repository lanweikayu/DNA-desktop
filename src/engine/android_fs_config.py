"""Pass Android permissions to image tools for paths containing whitespace."""

import stat
import struct
import tempfile
from collections import defaultdict
from contextlib import contextmanager
from pathlib import Path


# AOSP's fs_path_config_from_file followed by a NUL-terminated UTF-8 pattern.
_HEADER = struct.Struct('<HHHHQ')


def _permissions(path, fields):
    try:
        uid, gid, mode = int(fields[0]), int(fields[1]), int(fields[2], 8)
        extra = fields[3].split(maxsplit=1)[0] if len(fields) > 3 and fields[3].strip() else ''
        caps = int(extra.partition('=')[2], 0) if extra.startswith('capabilities=') else 0
        if not (0 <= uid <= 0xffff and 0 <= gid <= 0xffff and 0 <= mode <= 0xffff and 0 <= caps < 1 << 64):
            raise ValueError('field out of range')
    except ValueError as exc:
        raise ValueError(f'无法写入 Android 二进制权限配置（UID/GID 上限为 65535）：{path} {fields}') from exc
    return mode, uid, gid, caps


# These tools use fnmatch(FNM_NOESCAPE). Match metacharacters literally.
_GLOB_LITERALS = str.maketrans({'[': '[[]', '*': '[*]', '?': '[?]'})


def _record(path, permissions, *, subtree=False):
    pattern = path.lstrip('/').translate(_GLOB_LITERALS)
    if subtree:
        pattern += '/*'
    pattern = pattern.encode('utf-8')
    size = (_HEADER.size + len(pattern) + 1 + 7) & ~7
    if size > 0xffff:
        raise ValueError(f'路径超过 Android 二进制权限配置的长度限制：{path}')
    return _HEADER.pack(size, *permissions) + pattern.ljust(size - _HEADER.size, b'\0')


def _write_configs(product, source, records):
    etc = Path(product, 'system', 'etc')
    etc.mkdir(parents=True)
    directories = {}
    files_by_permissions = defaultdict(list)
    for path, fields in records.items():
        if path in ('/', source.name):
            directory = True
        else:
            try:
                # A symlink to a directory is still a file rule to Android.
                directory = stat.S_ISDIR((source.parent / path).lstat().st_mode)
            except FileNotFoundError:
                if path != f'{source.name}/lost+found':
                    raise
                directory = True  # Created in the EXT4 image by mke2fs.
        permissions = _permissions(path, fields)
        if directory:
            directories[path] = permissions
        else:
            files_by_permissions[permissions].append(path)

    # The native reader re-opens and scans these rules for every inode. Keep
    # a partition-wide default after all exact exceptions for large ROMs.
    with (etc / 'fs_config_files').open('wb') as files:
        if files_by_permissions:
            common = max(files_by_permissions, key=lambda perm: len(files_by_permissions[perm]))
            for permissions, paths in files_by_permissions.items():
                if permissions != common:
                    files.writelines(_record(path, permissions) for path in paths)
            files.write(_record(source.name, common, subtree=True))
    # AOSP uses the first matching directory prefix; children precede parents.
    with (etc / 'fs_config_dirs').open('wb') as dirs:
        for path in sorted(directories, key=lambda name: len(name.lstrip('/')), reverse=True):
            parent = path.rpartition('/')[0]
            if directories[path] != directories.get(parent):
                dirs.write(_record(path, directories[path]))


@contextmanager
def permission_args(source, fsconfig, records, fs_type):
    if any(any(ch.isspace() for ch in path) for path in records):
        # canned_fs_config tokenizes on ASCII spaces. The same packers also
        # accept AOSP's length-prefixed product configuration for literal paths.
        with tempfile.TemporaryDirectory(prefix='.dna-fsconfig-', dir=Path(fsconfig).parent) as product:
            _write_configs(product, Path(source), records)
            yield [f'--product-out={product}'] if fs_type == 'erofs' else ['-p', product]
    else:
        yield [f'--fs-config-file={fsconfig}'] if fs_type == 'erofs' else ['-C', fsconfig]
