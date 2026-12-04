"""Store Android link targets on Windows without resolving them on the host."""
import os
import stat

MAGIC = b"!<symlink>\xff\xfe"
MAX_BYTES = 65536


def decode_link(data):
    if not data.startswith(MAGIC) or not data.endswith(b"\0\0"):
        return None
    try:
        target = data[len(MAGIC):-2].decode("utf-16-le")
    except UnicodeDecodeError:
        return None
    return target if target and "\0" not in target else None


def read_link(path):
    if os.path.islink(path):
        target = os.readlink(path)
        return target.removeprefix("\\\\?\\").replace("\\", "/") if os.name == "nt" else target
    if os.name == "nt":
        info = os.lstat(path)
        if stat.S_ISREG(info.st_mode) and len(MAGIC) < info.st_size <= MAX_BYTES:
            with open(path, "rb") as stream:
                if stream.read(len(MAGIC)) == MAGIC:
                    return decode_link(MAGIC + stream.read(MAX_BYTES))
    return None


def mark_system(path):
    import ctypes
    from ctypes import wintypes
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.SetFileAttributesW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD]
    attr = os.lstat(path).st_file_attributes
    if not attr & stat.FILE_ATTRIBUTE_SYSTEM:
        if not api.SetFileAttributesW(os.fspath(path), attr | stat.FILE_ATTRIBUTE_SYSTEM):
            raise ctypes.WinError(ctypes.get_last_error())


def create_link(target, path):
    if os.name != "nt":
        os.symlink(target, path)
        return
    if not target or "\0" in target:
        raise ValueError("Invalid Android symlink target")
    data = MAGIC + target.encode("utf-16-le") + b"\0\0"
    if len(data) > MAX_BYTES:
        raise ValueError("Android symlink target too long")
    with open(path, "xb") as output:
        output.write(data)
    mark_system(path)


def copy_host_link(source, destination):
    """Copy an NTFS junction as a junction without traversing its contents."""
    target = os.readlink(source)
    if os.path.isjunction(source):
        import _winapi
        if target.startswith("\\\\?\\UNC\\"):
            target = "\\\\" + target[8:]
        else:
            target = target.removeprefix("\\\\?\\")
        _winapi.CreateJunction(target, destination)
        return
    try:
        is_directory = bool(os.lstat(source).st_file_attributes & stat.FILE_ATTRIBUTE_DIRECTORY)
        os.symlink(target, destination, target_is_directory=is_directory)
    except OSError as error:
        if error.winerror != 1314:
            raise
        create_link(read_link(source), destination)


if __name__ == "__main__":
    import sys
    if len(sys.argv) != 4 or sys.argv[1] != "copy-host-link" or os.name != "nt":
        sys.exit("Usage: rom_links.py copy-host-link <source> <destination>")
    copy_host_link(sys.argv[2], sys.argv[3])
