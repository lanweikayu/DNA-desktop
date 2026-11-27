using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class FileManagerService
{
    public static FileManagerService Instance { get; } = new();

    public string RootDir => Path.GetFullPath(AppPaths.ProjectsRootDir);

    public bool IsInsideRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var root = RootDir.TrimEnd(Path.DirectorySeparatorChar);
        return full.Equals(root, StringComparison.Ordinal) ||
               full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public string ClampToRoot(string path)
    {
        AppPaths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(path))
            return RootDir;
        var full = Path.GetFullPath(path);
        return IsInsideRoot(full) && Directory.Exists(full) ? full : RootDir;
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

            bool isSymlink = fsi.LinkTarget != null;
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
                SymlinkTarget = fsi.LinkTarget ?? string.Empty,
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

    public void CreateDirectory(string parentDir, string folderName)
    {
        var safeParent = ClampToRoot(parentDir);
        if (string.IsNullOrWhiteSpace(folderName) || folderName.Contains('/') || folderName.Contains(".."))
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
            var full = Path.GetFullPath(p);
            if (!IsInsideRoot(full) || full.Equals(RootDir, StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"拒绝删除受保护路径: {full}");

            var fsi = Directory.Exists(full) ? (FileSystemInfo)new DirectoryInfo(full) : new FileInfo(full);
            if (fsi.LinkTarget != null)
            {
                if (Directory.Exists(full)) Directory.Delete(full, false);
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

    public void CopyEntries(IEnumerable<string> sourcePaths, string targetDir)
    {
        var safeTarget = ClampToRoot(targetDir);
        foreach (var src in sourcePaths)
        {
            var fullSrc = Path.GetFullPath(src);
            if (!IsInsideRoot(fullSrc))
                throw new UnauthorizedAccessException($"源路径不在总工程目录内: {fullSrc}");

            var name = Path.GetFileName(fullSrc);
            var dest = GetNonConflictingPath(Path.Combine(safeTarget, name));
            CopySingle(fullSrc, dest);
            TerminalLogService.Instance.Success($"[文件管理] 已复制: {fullSrc} -> {dest}");
        }
    }

    public void MoveEntries(IEnumerable<string> sourcePaths, string targetDir)
    {
        var safeTarget = ClampToRoot(targetDir);
        foreach (var src in sourcePaths)
        {
            var fullSrc = Path.GetFullPath(src);
            if (!IsInsideRoot(fullSrc) || fullSrc.Equals(RootDir, StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"源路径不可移动: {fullSrc}");

            var name = Path.GetFileName(fullSrc);
            var dest = Path.Combine(safeTarget, name);
            if (fullSrc.Equals(Path.GetFullPath(dest), StringComparison.Ordinal))
                continue;
            if (File.Exists(dest) || Directory.Exists(dest))
                dest = GetNonConflictingPath(dest);

            var fsi = Directory.Exists(fullSrc) ? (FileSystemInfo)new DirectoryInfo(fullSrc) : new FileInfo(fullSrc);
            if (fsi.LinkTarget != null)
            {
                File.CreateSymbolicLink(dest, fsi.LinkTarget);
                if (Directory.Exists(fullSrc)) Directory.Delete(fullSrc, false);
                else File.Delete(fullSrc);
            }
            else if (Directory.Exists(fullSrc))
            {
                if (Path.GetFullPath(dest).StartsWith(fullSrc + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException("不能将文件夹移动到其自身子目录中");
                Directory.Move(fullSrc, dest);
            }
            else
            {
                File.Move(fullSrc, dest);
            }
            TerminalLogService.Instance.Success($"[文件管理] 已移动: {fullSrc} -> {dest}");
        }
    }

    public void CreateSymlink(string currentDir, string linkName, string targetPath)
    {
        var safeDir = ClampToRoot(currentDir);
        if (string.IsNullOrWhiteSpace(linkName) || linkName.Contains('/') || linkName.Contains(".."))
            throw new ArgumentException("软链接名称无效");
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("软链接目标路径不能为空");

        var linkFull = Path.Combine(safeDir, linkName.Trim());
        if (!IsInsideRoot(linkFull))
            throw new UnauthorizedAccessException("软链接路径超出总工程目录");
        if (File.Exists(linkFull) || Directory.Exists(linkFull) || new FileInfo(linkFull).LinkTarget != null)
            throw new IOException($"目标位置已存在同名文件或链接: {linkName}");

        File.CreateSymbolicLink(linkFull, targetPath.Trim());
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
            File.Copy(ext, dest, overwrite: true);
            TerminalLogService.Instance.Success($"[文件管理] 已导入文件: {ext} -> {dest}");
        }
    }

    private static void CopySingle(string src, string dst)
    {
        var fsi = Directory.Exists(src) ? (FileSystemInfo)new DirectoryInfo(src) : new FileInfo(src);
        if (fsi.LinkTarget != null)
        {
            File.CreateSymbolicLink(dst, fsi.LinkTarget);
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
        if (lower.EndsWith(".br") || lower.EndsWith(".zst") || lower.EndsWith(".zstd") || lower.EndsWith(".zip")) return FileIconKind.Archive;
        if (lower.EndsWith(".dat") || lower.EndsWith(".bin")) return FileIconKind.Binary;
        if (lower.EndsWith(".sh") || lower.EndsWith(".py")) return FileIconKind.Script;
        if (lower.EndsWith("_fs_config") || lower.EndsWith("_file_contexts") || lower.EndsWith(".json") || lower.EndsWith(".xml")) return FileIconKind.Config;
        return FileIconKind.File;
    }
}
