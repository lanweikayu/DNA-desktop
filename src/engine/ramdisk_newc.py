"""Android newc ramdisks. Preserve Unix ownership, mode and device numbers on NTFS."""
import os
from pathlib import Path, PurePosixPath
import stat

from rom_links import create_link, read_link


def entries(stream):
    while True:
        header = stream.read(110)
        if len(header) != 110 or header[:6] not in (b"070701", b"070702"):
            raise ValueError("Invalid newc header")
        fields = [int(header[i:i + 8], 16) for i in range(6, 110, 8)]
        name_size = fields[11]
        if not 0 < name_size <= 65536:
            raise ValueError("Invalid newc filename size")
        name = stream.read(name_size)
        if len(name) != name_size or not name.endswith(b"\0"):
            raise ValueError("Truncated newc filename")
        name = name[:-1].decode("utf-8")
        stream.seek(-(110 + name_size) % 4, 1)
        if name == "TRAILER!!!":
            return
        data = stream.read(fields[6])
        if len(data) != fields[6]:
            raise ValueError("Truncated ramdisk")
        stream.seek(-len(data) % 4, 1)
        parts = PurePosixPath(name).parts
        if not parts:
            continue
        if any(p in ("/", "..") or p.casefold() == ".git" or "\\" in p or
               (os.name == "nt" and os.path.isreserved(p)) for p in parts):
            raise ValueError(f"Unsupported ramdisk path: {name}")
        yield "/".join(parts), fields, data


def read_metadata(archive):
    with archive.open("rb") as stream:
        return {name: fields for name, fields, _ in entries(stream)}


def extract(archive, root):
    metadata = {}
    hardlinks = {}
    with archive.open("rb") as stream:
        for name, fields, data in entries(stream):
            path = root / name
            path.parent.mkdir(exist_ok=True, parents=True)
            mode = fields[1]
            if stat.S_ISDIR(mode):
                path.mkdir(exist_ok=True)
            elif stat.S_ISLNK(mode):
                create_link(data.decode("utf-8"), path)
            else:
                with path.open("xb") as output:
                    output.write(data)
                if stat.S_ISREG(mode) and fields[4] > 1:
                    hardlinks.setdefault((fields[7], fields[8], fields[0]), []).append(path)
            metadata[name] = fields
    for paths in hardlinks.values():
        source = next((p for p in paths if p.stat().st_size), paths[0])
        for link in paths:
            if link != source:
                link.unlink()
                os.link(source, link)
    return metadata


def write_entry(stream, name, fields, data):
    filename = name.encode("utf-8") + b"\0"
    fields[6], fields[11], fields[12] = len(data), len(filename), 0
    header = b"070701" + b"".join(f"{value & 0xffffffff:08x}".encode("ascii") for value in fields)
    stream.write(header + filename + bytes(-(len(header) + len(filename)) % 4))
    stream.write(data)
    stream.write(bytes(-len(data) % 4))


def pack(root, metadata, archive):
    # New and edited files take their data from the editable tree. Reuse Android
    # permissions from the source archive, including device nodes and init scripts.
    paths = sorted(root.rglob("*"), key=lambda p: p.relative_to(root).as_posix())
    last_inode = max((row[0] for row in metadata.values()), default=0)
    hardlinks = {}
    for path in paths:
        st = path.lstat()
        if stat.S_ISREG(st.st_mode) and st.st_nlink > 1:
            hardlinks.setdefault((st.st_dev, st.st_ino), []).append(path)
    hardlink_inodes = {}
    with archive.open("wb") as stream:
        for path in paths:
            name = path.relative_to(root).as_posix()
            st = path.lstat()
            target = read_link(path)
            fields = list(metadata.get(name, [0, 0, 0, 0, 1, int(st.st_mtime), 0, 0, 0, 0, 0, 0, 0]))
            old_type = stat.S_IFMT(fields[1])
            if target is not None:
                kind, default_mode, data = stat.S_IFLNK, 0o777, target.encode("utf-8")
            elif path.is_dir():
                kind, default_mode, data = stat.S_IFDIR, 0o755, b""
            elif old_type in (stat.S_IFCHR, stat.S_IFBLK, stat.S_IFIFO, stat.S_IFSOCK):
                kind, default_mode, data = old_type, 0o600, b""
            else:
                kind = stat.S_IFREG
                default_mode = 0o755 if name == "init" or "bin" in path.relative_to(root).parts[:-1] else 0o644
                data = path.read_bytes()
            fields[1] = kind | (stat.S_IMODE(fields[1]) if kind == old_type else default_mode)
            # Recompute hard links using NTFS identities so replacing one member
            # with a new file does not silently relink it to the original group.
            group = hardlinks.get((st.st_dev, st.st_ino)) if kind == stat.S_IFREG else None
            if group:
                first_name = group[0].relative_to(root).as_posix()
                if path == group[0]:
                    last_inode += 1
                    group_inode = last_inode
                    hardlink_inodes[first_name] = group_inode
                fields[0], fields[4] = hardlink_inodes[first_name], len(group)
                if path != group[-1]:
                    data = b""
            else:
                last_inode += 1
                fields[0], fields[4] = last_inode, 2 if kind == stat.S_IFDIR else 1
            write_entry(stream, name, fields, data)
        write_entry(stream, "TRAILER!!!", [0] * 13, b"")
        stream.write(bytes(-stream.tell() % 512))
