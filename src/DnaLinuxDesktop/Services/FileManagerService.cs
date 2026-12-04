using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public enum FileConflictAction
{
    Overwrite,
    KeepBoth,
    Skip
}

public class FileManagerService
{
    public static FileManagerService Instance { get; } = new();

    public string RootDir => Path.GetFullPath(AppPaths.ProjectsRootDir);

    public bool IsInsideRoot(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = RootDir.TrimEnd(Path.DirectorySeparatorChar);
        if (full.Equals(root, AppPaths.PathComparison)) return true;
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, AppPaths.PathComparison)) return false;
        // The entry itself may be a link (rename, copy and delete work on the link).
        for (var dir = Directory.GetParent(full); dir != null && !dir.FullName.Equals(root, AppPaths.PathComparison); dir = dir.Parent)
            if (dir.LinkTarget != null) return false;
        return true;
    }

    public string ClampToRoot(string path)
    {
        AppPaths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(path))
            return RootDir;
        var full = Path.GetFullPath(path);
        return IsInsideRoot(full) && Directory.Exists(full) && new DirectoryInfo(full).LinkTarget == null ? full : RootDir;
    }

    public string ResolveFileForOpen(FileEntry entry)
    {
        var path = entry.FullPath;
        var target = entry.IsSymlink ? entry.SymlinkTarget : null;
        for (int depth = 0; depth <= 40; depth++)
        {
            if (!IsInsideRoot(path)) throw new IOException("文件位于工程目录以外");
            if (target == null) return path;
            path = Path.GetFullPath(target, Path.GetDirectoryName(path)!);
            if (!IsInsideRoot(path)) throw new IOException("软链接目标位于工程目录以外");
            target = RomLink.Target(new FileInfo(path));
        }
        throw new IOException("软链接嵌套过深");
    }

    public List<FileEntry> ListEntries(string currentDir)
    {
        var safeDir = ClampToRoot(currentDir);
        var dirs = new List<FileEntry>();
        var files = new List<FileEntry>();

        foreach (var entryPath in Directory.EnumerateFileSystemEntries(safeDir))
        {
            var name = Path.GetFileName(entryPath);
            var fsi = Directory.Exists(entryPath)
                ? (FileSystemInfo)new DirectoryInfo(entryPath)
                : new FileInfo(entryPath);

            var linkTarget = RomLink.Target(fsi);
            bool isSymlink = linkTarget != null;
            bool isDir = !isSymlink && Directory.Exists(entryPath);
            // If symlink points to a directory, treat as symlink entry (don't recurse blindly)
            long sizeBytes = 0;
            if (!isDir && !isSymlink)
            {
                try { sizeBytes = new FileInfo(entryPath).Length; } catch { }
            }

            var item = new FileEntry
            {
                Name = name,
                FullPath = entryPath,
                IsDirectory = isDir,
                IsSymlink = isSymlink,
                SymlinkTarget = linkTarget ?? string.Empty,
                SizeBytes = sizeBytes,
                SizeDisplay = isDir ? "-" : (isSymlink ? "Link" : FormatBytes(sizeBytes)),
                TypeDisplay = isSymlink ? "软链接" : (isDir ? "文件夹" : GetExtensionType(name)),
                ModifiedDisplay = fsi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                IconKind = isSymlink ? FileIconKind.Symlink : (isDir ? FileIconKind.Folder : GetFileIconKind(name))
            };

            if (isDir) dirs.Add(item);
            else files.Add(item);
        }

        return dirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    public (List<FileEntry> Results, bool Truncated) SearchEntries(
        string baseDir,
        string query,
        bool recursive,
        CancellationToken ct = default,
        int maxResults = 2000)
    {
        var safeBase = ClampToRoot(baseDir);
        var trimmed = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return (ListEntries(safeBase), false);

        var results = new List<FileEntry>();
        bool truncated = false;
        bool useWildcard = trimmed.Contains('*') || trimmed.Contains('?');
        System.Text.RegularExpressions.Regex? regex = null;
        if (useWildcard)
        {
            var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(trimmed)
                .Replace("\\*", ".*")
                .Replace("\\?", ".") + "$";
            regex = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        bool IsMatch(string name) => regex != null
            ? regex.IsMatch(name)
            : name.Contains(trimmed, StringComparison.OrdinalIgnoreCase);

        var queue = new Queue<string>();
        queue.Enqueue(safeBase);

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = queue.Dequeue();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch
            {
                continue;
            }

            foreach (var entryPath in entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entryPath);
                FileSystemInfo fsi;
                try
                {
                    fsi = Directory.Exists(entryPath)
                        ? (FileSystemInfo)new DirectoryInfo(entryPath)
                        : new FileInfo(entryPath);
                }
                catch
                {
                    continue;
                }

                var linkTarget = RomLink.Target(fsi);
                bool isSymlink = linkTarget != null;
                bool isDir = !isSymlink && Directory.Exists(entryPath);

                if (IsMatch(name))
                {
                    if (results.Count >= maxResults)
                    {
                        truncated = true;
                        break;
                    }

                    long sizeBytes = 0;
                    if (!isDir && !isSymlink)
                    {
                        try { sizeBytes = new FileInfo(entryPath).Length; } catch { }
                    }

                    var relParent = Path.GetRelativePath(safeBase, dir);
                    if (relParent == ".") relParent = string.Empty;

                    results.Add(new FileEntry
                    {
                        Name = name,
                        FullPath = entryPath,
                        RelativeLocation = relParent,
                        IsDirectory = isDir,
                        IsSymlink = isSymlink,
                        SymlinkTarget = linkTarget ?? string.Empty,
                        SizeBytes = sizeBytes,
                        SizeDisplay = isDir ? "-" : (isSymlink ? "Link" : FormatBytes(sizeBytes)),
                        TypeDisplay = isSymlink ? "软链接" : (isDir ? "文件夹" : GetExtensionType(name)),
                        ModifiedDisplay = fsi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        IconKind = isSymlink ? FileIconKind.Symlink : (isDir ? FileIconKind.Folder : GetFileIconKind(name))
                    });
                }

                if (recursive && isDir)
                {
                    queue.Enqueue(entryPath);
                }
            }

            if (truncated) break;
        }

        var ordered = results
            .OrderByDescending(r => r.IsDirectory)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.RelativeLocation, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (ordered, truncated);
    }

    public string RenameEntry(string sourcePath, string newName)
    {
        var fullSrc = Path.GetFullPath(sourcePath);
        if (!IsInsideRoot(fullSrc) || fullSrc.Equals(RootDir, AppPaths.PathComparison))
            throw new UnauthorizedAccessException("源路径不可重命名");

        var trimmed = (newName ?? string.Empty).Trim();
        if (!AppPaths.IsValidName(trimmed))
            throw new ArgumentException("无效的名称");

        var parentDir = Path.GetDirectoryName(fullSrc) ?? RootDir;
        var dest = Path.Combine(parentDir, trimmed);
        if (!IsInsideRoot(dest))
            throw new UnauthorizedAccessException("目标路径超出总工程目录范围");

        if (fullSrc.Equals(Path.GetFullPath(dest), StringComparison.Ordinal))
            return dest;

        if (!fullSrc.Equals(dest, AppPaths.PathComparison) && EntryExists(dest))
            throw new IOException($"已存在同名文件或目录: {trimmed}");

        if ((File.GetAttributes(fullSrc) & FileAttributes.Directory) != 0)
        {
            Directory.Move(fullSrc, dest);
        }
        else
        {
            File.Move(fullSrc, dest);
        }

        TerminalLogService.Instance.Success($"[文件管理] 已重命名: {Path.GetFileName(fullSrc)} -> {trimmed}");
        return dest;
    }

    public void CreateDirectory(string parentDir, string folderName)
    {
        var safeParent = ClampToRoot(parentDir);
        if (!AppPaths.IsValidName(folderName.Trim()))
            throw new ArgumentException("无效的文件夹名称");
        var dest = Path.Combine(safeParent, folderName.Trim());
        if (!IsInsideRoot(dest))
            throw new UnauthorizedAccessException("路径超出总工程目录范围");
        Directory.CreateDirectory(dest);
        TerminalLogService.Instance.Success($"[文件管理] 已新建文件夹: {dest}");
    }

    public void DeleteEntries(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
            if (!IsInsideRoot(full) || full.Equals(RootDir, AppPaths.PathComparison))
                throw new UnauthorizedAccessException($"拒绝删除受保护路径: {full}");

            var fsi = Directory.Exists(full) ? (FileSystemInfo)new DirectoryInfo(full) : new FileInfo(full);
            if (fsi.LinkTarget != null)
            {
                if ((fsi.Attributes & FileAttributes.Directory) != 0) Directory.Delete(full, false);
                else File.Delete(full);
            }
            else if (Directory.Exists(full))
            {
                ProjectService.DeleteDirectorySafe(full);
            }
            else if (File.Exists(full))
            {
                File.Delete(full);
            }
            TerminalLogService.Instance.Success($"[文件管理] 已删除: {full}");
        }
    }

    public bool EntryExists(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            return true;
        try
        {
            return new FileInfo(path).LinkTarget != null;
        }
        catch
        {
            return false;
        }
    }

    public bool HasPasteConflict(string sourcePath, string targetDir, bool isMove)
    {
        var safeTarget = ClampToRoot(targetDir);
        var fullSrc = Path.GetFullPath(sourcePath);
        var name = Path.GetFileName(fullSrc);
        var dest = Path.GetFullPath(Path.Combine(safeTarget, name));
        if (isMove && fullSrc.Equals(dest, AppPaths.PathComparison))
            return false;
        return EntryExists(dest);
    }

    private static void DeleteExistingTarget(string dest)
    {
        var fsi = Directory.Exists(dest) ? (FileSystemInfo)new DirectoryInfo(dest) : new FileInfo(dest);
        if (fsi.LinkTarget != null)
        {
            if ((fsi.Attributes & FileAttributes.Directory) != 0) Directory.Delete(dest, false);
            else File.Delete(dest);
        }
        else if (Directory.Exists(dest))
        {
            ProjectService.DeleteDirectorySafe(dest);
        }
        else if (File.Exists(dest))
        {
            File.Delete(dest);
        }
    }

    public void CopySingleEntry(string sourcePath, string targetDir, FileConflictAction conflictAction = FileConflictAction.KeepBoth)
    {
        var safeTarget = ClampToRoot(targetDir);
        var fullSrc = Path.GetFullPath(sourcePath);
        if (!IsInsideRoot(fullSrc))
            throw new UnauthorizedAccessException($"源路径不在总工程目录内: {fullSrc}");

        var name = Path.GetFileName(fullSrc);
        var dest = Path.Combine(safeTarget, name);
        var fullDest = Path.GetFullPath(dest);

        if (Directory.Exists(fullSrc) && new DirectoryInfo(fullSrc).LinkTarget == null
            && fullDest.StartsWith(fullSrc + Path.DirectorySeparatorChar, AppPaths.PathComparison))
            throw new InvalidOperationException("不能将文件夹复制到其自身子目录中");

        if (EntryExists(dest))
        {
            switch (conflictAction)
            {
                case FileConflictAction.Skip:
                    TerminalLogService.Instance.Info($"[文件管理] 已跳过同名项: {name}");
                    return;
                case FileConflictAction.KeepBoth:
                    dest = GetNonConflictingPath(dest);
                    break;
                case FileConflictAction.Overwrite:
                    if (fullSrc.Equals(fullDest, AppPaths.PathComparison))
                    {
                        TerminalLogService.Instance.Info($"[文件管理] 源与目标相同，已保留原文件: {name}");
                        return;
                    }
                    DeleteExistingTarget(dest);
                    break;
            }
        }

        CopySingle(fullSrc, dest);
        TerminalLogService.Instance.Success($"[文件管理] 已复制: {fullSrc} -> {dest}");
    }

    public void MoveSingleEntry(string sourcePath, string targetDir, FileConflictAction conflictAction = FileConflictAction.KeepBoth)
    {
        var safeTarget = ClampToRoot(targetDir);
        var fullSrc = Path.GetFullPath(sourcePath);
        if (!IsInsideRoot(fullSrc) || fullSrc.Equals(RootDir, AppPaths.PathComparison))
            throw new UnauthorizedAccessException($"源路径不可移动: {fullSrc}");

        var name = Path.GetFileName(fullSrc);
        var dest = Path.Combine(safeTarget, name);
        var fullDest = Path.GetFullPath(dest);
        if (fullSrc.Equals(fullDest, AppPaths.PathComparison))
            return;

        if (Directory.Exists(fullSrc) && new DirectoryInfo(fullSrc).LinkTarget == null
            && fullDest.StartsWith(fullSrc + Path.DirectorySeparatorChar, AppPaths.PathComparison))
            throw new InvalidOperationException("不能将文件夹移动到其自身子目录中");

        if (EntryExists(dest))
        {
            switch (conflictAction)
            {
                case FileConflictAction.Skip:
                    TerminalLogService.Instance.Info($"[文件管理] 已跳过同名项: {name}");
                    return;
                case FileConflictAction.KeepBoth:
                    dest = GetNonConflictingPath(dest);
                    break;
                case FileConflictAction.Overwrite:
                    DeleteExistingTarget(dest);
                    break;
            }
        }

        if ((File.GetAttributes(fullSrc) & FileAttributes.Directory) != 0)
        {
            Directory.Move(fullSrc, dest);
        }
        else
        {
            File.Move(fullSrc, dest);
        }
        TerminalLogService.Instance.Success($"[文件管理] 已移动: {fullSrc} -> {dest}");
    }

    public void CopyEntries(IEnumerable<string> sourcePaths, string targetDir, FileConflictAction conflictAction = FileConflictAction.KeepBoth)
    {
        foreach (var src in sourcePaths)
            CopySingleEntry(src, targetDir, conflictAction);
    }

    public void MoveEntries(IEnumerable<string> sourcePaths, string targetDir, FileConflictAction conflictAction = FileConflictAction.KeepBoth)
    {
        foreach (var src in sourcePaths)
            MoveSingleEntry(src, targetDir, conflictAction);
    }

    public void CreateSymlink(string currentDir, string linkName, string targetPath)
    {
        var safeDir = ClampToRoot(currentDir);
        if (!AppPaths.IsValidName(linkName.Trim()))
            throw new ArgumentException("软链接名称无效");
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("软链接目标路径不能为空");

        var linkFull = Path.Combine(safeDir, linkName.Trim());
        if (!IsInsideRoot(linkFull))
            throw new UnauthorizedAccessException("软链接路径超出总工程目录");
        if (File.Exists(linkFull) || Directory.Exists(linkFull) || new FileInfo(linkFull).LinkTarget != null)
            throw new IOException($"目标位置已存在同名文件或链接: {linkName}");

        RomLink.Create(linkFull, targetPath.Trim());
        TerminalLogService.Instance.Success($"[文件管理] 已创建软链接: {linkFull} -> {targetPath.Trim()}");
    }

    public void ImportExternalFiles(IEnumerable<string> externalPaths, string targetDir)
    {
        var safeTarget = ClampToRoot(targetDir);
        foreach (var ext in externalPaths)
        {
            if (!File.Exists(ext))
                continue;
            var dest = Path.Combine(safeTarget, Path.GetFileName(ext));
            if (new FileInfo(dest).LinkTarget != null) throw new IOException("不能覆盖软链接");
            File.Copy(ext, dest, overwrite: true);
            TerminalLogService.Instance.Success($"[文件管理] 已导入文件: {ext} -> {dest}");
        }
    }

    private static void CopySingle(string src, string dst)
    {
        var fsi = Directory.Exists(src) ? (FileSystemInfo)new DirectoryInfo(src) : new FileInfo(src);
        if (fsi.LinkTarget != null)
        {
            RomLink.CopyHostLink(fsi, dst);
            return;
        }
        if (Directory.Exists(src))
        {
            Directory.CreateDirectory(dst);
            foreach (var entry in Directory.EnumerateFileSystemEntries(src))
                CopySingle(entry, Path.Combine(dst, Path.GetFileName(entry)));
        }
        else
        {
            File.Copy(src, dst, overwrite: true);
        }
    }

    private static string GetNonConflictingPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path) && new FileInfo(path).LinkTarget == null)
            return path;
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            var cand = Path.Combine(dir, $"{name}_copy{i}{ext}");
            if (!File.Exists(cand) && !Directory.Exists(cand))
                return cand;
        }
        return path + "_" + DateTime.Now.Ticks;
    }

    private static string FormatBytes(long b)
    {
        if (b >= 1073741824L) return $"{b / 1073741824.0:F2} GB";
        if (b >= 1048576L) return $"{b / 1048576.0:F2} MB";
        if (b >= 1024L) return $"{b / 1024.0:F1} KB";
        return $"{b} B";
    }

    private static string GetExtensionType(string name)
    {
        var ext = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        return string.IsNullOrEmpty(ext) ? "文件" : ext;
    }

    private static FileIconKind GetFileIconKind(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.EndsWith(".img")) return FileIconKind.Image;
        if (lower.EndsWith(".br") || lower.EndsWith(".zst") || lower.EndsWith(".zstd") || lower.EndsWith(".zip")
            || lower.EndsWith(".apk") || lower.EndsWith(".jar") || lower.EndsWith(".apex")
            || lower.EndsWith(".tar") || lower.EndsWith(".gz") || lower.EndsWith(".tgz") || lower.EndsWith(".xz"))
            return FileIconKind.Archive;
        if (lower.EndsWith(".dat") || lower.EndsWith(".bin")) return FileIconKind.Binary;
        if (lower.EndsWith(".sh") || lower.EndsWith(".py")) return FileIconKind.Script;
        if (lower.EndsWith("_fs_config") || lower.EndsWith("_file_contexts") || lower.EndsWith(".json")
            || lower.EndsWith(".xml") || lower.EndsWith(".prop") || lower.EndsWith(".conf") || lower.EndsWith(".rc"))
            return FileIconKind.Config;
        return FileIconKind.File;
    }
}
