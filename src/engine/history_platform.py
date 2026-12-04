"""Host filesystem primitives used by local version history."""
import contextlib
import os
from pathlib import Path
import re
import shutil
import stat


@contextlib.contextmanager
def project_lock(root):
    if os.name == "nt":
        import _winapi as win
        import hashlib
        key = hashlib.sha256(os.fsencode(os.path.normcase(root))).hexdigest()
        handle = win.CreateMutexW(0, False, "Global\\DNA-History-" + key)
        try:
            result = win.WaitForSingleObject(handle, win.INFINITE)
            if result not in (win.WAIT_OBJECT_0, win.WAIT_ABANDONED_0):
                raise OSError("Could not lock the project")
            try:
                yield
            finally:
                win.ReleaseMutex(handle)
        finally:
            win.CloseHandle(handle)
    else:
        import fcntl
        fd = os.open(root, os.O_RDONLY | os.O_DIRECTORY)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX)
            yield
        finally:
            os.close(fd)


def has_mounts(path):
    if os.name == "nt":
        # Directory mount points and junctions are checked during guard/tree_guard.
        return False
    root = os.fsencode(path)
    for line in Path('/proc/self/mountinfo').read_bytes().splitlines():
        mount = re.sub(rb'\\([0-7]{3})', lambda m: bytes([int(m[1], 8)]), line.split()[4])
        if mount == root or mount.startswith(root + b'/'):
            return True
    return False


def is_reparse(st):
    return bool(getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def remove_metadata(path):
    if os.name != "nt":
        shutil.rmtree(path)
        return
    def retry(function, filename, error):
        if not isinstance(error, PermissionError):
            raise error
        os.chmod(filename, stat.S_IWRITE)
        function(filename)
    shutil.rmtree(path, onexc=retry)


def windows_work_file(root, parts, limit, read):
    import _winapi as win
    import msvcrt
    # Open each component with OPEN_REPARSE_POINT, and without SHARE_DELETE.
    # Keeping parents open prevents renaming one into an external junction.
    path = root
    with contextlib.ExitStack() as stack:
        try:
            for index, part in enumerate(["", *parts]):
                path = path / part
                final = index == len(parts)
                access = 0x80000000 if final and read else 0
                handle = win.CreateFile(str(path), access, 3, 0, win.OPEN_EXISTING, 0x02200000, 0)
                fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
                stack.callback(os.close, fd)
                info = path.lstat()
                if is_reparse(info):
                    if final and stat.S_ISLNK(info.st_mode):
                        data = os.fsencode(os.readlink(path).removeprefix("\\\\?\\"))
                        return len(data), data if read else None
                    return None, None
                if not final and not stat.S_ISDIR(info.st_mode):
                    return None, None
            if not stat.S_ISREG(info.st_mode):
                return None, None
            if not read or info.st_size > limit:
                return info.st_size, None
            with os.fdopen(fd, "rb", closefd=False) as stream:
                data = stream.read(limit + 1)
            return len(data), data
        except (FileNotFoundError, NotADirectoryError):
            return None, None
