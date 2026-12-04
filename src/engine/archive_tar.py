"""TAR transport for the desktop archive browser, independent of the host's tar dialect."""
import datetime
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import sys
import tarfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from rom_links import create_link


def member_path(member):
    parts = PurePosixPath(member.name.replace("\\", "/")).parts
    if any(part in ("/", "..") or (os.name == "nt" and os.path.isreserved(part)) for part in parts):
        raise ValueError(f"Unsafe archive path: {member.name}")
    return "/".join(parts)


def inspect(archive):
    entries = []
    for member in archive:
        path = member_path(member)
        if path:
            entries.append(dict(path=path, directory=member.isdir(), link=member.issym() or member.islnk(),
                                size=member.size, modified=datetime.datetime.fromtimestamp(member.mtime).strftime("%Y-%m-%d %H:%M")))
    json.dump(entries, sys.stdout)


def extract(archive, dest, selected):
    count = 0
    for member in archive:
        name = member_path(member)
        if not name or (selected and not any(name == choice or name.startswith(choice + "/") for choice in selected)):
            continue
        output = dest / name
        if not output.resolve().is_relative_to(dest) or output.is_symlink() or output.is_junction():
            raise ValueError(f"Unsafe extraction destination: {output}")
        if member.isdir():
            output.mkdir(parents=True, exist_ok=True)
            continue
        if member.issym():
            # On Windows create an inert ROM link, preserving even Android absolute targets.
            if os.name != "nt":
                tarfile.data_filter(member, str(dest))
            output.parent.mkdir(parents=True, exist_ok=True)
            output.unlink(missing_ok=True)
            create_link(member.linkname, output)
        elif member.isreg() or member.islnk():
            with archive.extractfile(member) as data:
                output.parent.mkdir(parents=True, exist_ok=True)
                with output.open("wb") as writer:
                    shutil.copyfileobj(data, writer, 1024 * 1024)
        else:
            raise ValueError(f"Unsupported TAR entry: {name}")
        count += 1
    print(count)


def main():
    action, filename, *args = sys.argv[1:]
    with tarfile.open(filename, "r:*") as archive:
        if action == "list":
            inspect(archive)
        elif action == "read":
            target, limit = args
            member = next((item for item in archive if member_path(item) == target), None)
            if member is None or not (member.isreg() or member.islnk()):
                raise ValueError(f"Not a readable TAR member: {target}")
            with archive.extractfile(member) as data:
                if data.seek(0, 2) > int(limit):
                    raise ValueError(f"TAR member exceeds preview limit: {target}")
                data.seek(0)
                shutil.copyfileobj(data, sys.stdout.buffer, 65536)
        elif action == "extract":
            extract(archive, Path(args[0]).resolve(strict=True), set(json.load(sys.stdin)))
        else:
            raise ValueError(f"Unknown TAR action: {action}")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, tarfile.TarError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
