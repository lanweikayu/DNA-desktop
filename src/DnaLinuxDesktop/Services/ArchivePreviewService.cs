using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public enum ArchiveFormatKind
{
    Zip,
    Tar
}

public partial class ArchiveEntryItem : ObservableObject
{
    public string FullPath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ParentDir { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long UncompressedSize { get; set; }
    public long CompressedSize { get; set; }
    public string SizeDisplay { get; set; } = string.Empty;
    public string CompressedSizeDisplay { get; set; } = string.Empty;
    public string MethodDisplay { get; set; } = string.Empty;
    public string ModifiedDisplay { get; set; } = string.Empty;
    public FileIconKind IconKind { get; set; } = FileIconKind.File;

    [ObservableProperty]
    private bool _isSelected;

    public StreamGeometry IconData => new FileEntry { IconKind = IconKind }.IconData;
    public IBrush IconBrush => new FileEntry { IconKind = IconKind }.IconBrush;
}

public sealed class ArchiveDocument
{
    public string ArchivePath { get; init; } = string.Empty;
    public ArchiveFormatKind Format { get; init; }
    public string FormatLabel { get; init; } = string.Empty;
    public bool IsWritable => Format == ArchiveFormatKind.Zip && FileManagerService.CanWriteContents(ArchivePath);
    public List<ArchiveEntryItem> AllEntries { get; init; } = new();
    public int FileCount { get; init; }
    public long TotalUncompressedBytes { get; init; }
    public long TotalCompressedBytes { get; init; }
}

public class ArchivePreviewService
{
    public static ArchivePreviewService Instance { get; } = new();

    public ArchiveDocument LoadArchive(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("文件不存在", filePath);

        // 1. Try ZIP-based archives regardless of extension (.apk, .jar, .zip, .apex, custom suffix...)
        if (TryLoadZip(filePath, out var zipDoc))
            return zipDoc!;

        // 2. Fallback to TAR-based archives (.tar, .tar.gz, .tgz, .tar.xz, .tar.zst, .tar.bz2...)
        if (TryLoadTar(filePath, out var tarDoc))
            return tarDoc!;

        throw new InvalidDataException("无法作为压缩包解析：该文件不是受支持的 ZIP / APK / JAR / TAR 格式");
    }

    private static bool TryLoadZip(string filePath, out ArchiveDocument? doc)
    {
        doc = null;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var entries = new List<ArchiveEntryItem>();
            int fileCount = 0;
            long totalRaw = 0;
            long totalComp = 0;

            foreach (var e in zip.Entries)
            {
                var norm = NormalizeArchivePath(e.FullName);
                if (string.IsNullOrEmpty(norm)) continue;
                bool isDir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                var slashIdx = norm.LastIndexOf('/');
                var parent = slashIdx >= 0 ? norm[..slashIdx] : string.Empty;
                var name = slashIdx >= 0 ? norm[(slashIdx + 1)..] : norm;

                if (isDir)
                {
                    entries.Add(new ArchiveEntryItem
                    {
                        FullPath = norm,
                        Name = name,
                        ParentDir = parent,
                        IsDirectory = true,
                        SizeDisplay = "-",
                        CompressedSizeDisplay = "-",
                        MethodDisplay = "目录",
                        ModifiedDisplay = e.LastWriteTime.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        IconKind = FileIconKind.Folder
                    });
                }
                else
                {
                    fileCount++;
                    totalRaw += e.Length;
                    totalComp += e.CompressedLength;
                    string ratio = e.Length > 0
                        ? (e.CompressedLength == e.Length ? "Stored" : $"Deflated {Math.Max(0, 100 - (int)(e.CompressedLength * 100.0 / e.Length))}%")
                        : "Stored";
                    entries.Add(new ArchiveEntryItem
                    {
                        FullPath = norm,
                        Name = name,
                        ParentDir = parent,
                        IsDirectory = false,
                        UncompressedSize = e.Length,
                        CompressedSize = e.CompressedLength,
                        SizeDisplay = FormatBytes(e.Length),
                        CompressedSizeDisplay = FormatBytes(e.CompressedLength),
                        MethodDisplay = ratio,
                        ModifiedDisplay = e.LastWriteTime.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        IconKind = ClassifyIcon(name)
                    });
                }
            }

            doc = new ArchiveDocument
            {
                ArchivePath = filePath,
                Format = ArchiveFormatKind.Zip,
                FormatLabel = DetectZipSubLabel(filePath, entries),
                AllEntries = entries,
                FileCount = fileCount,
                TotalUncompressedBytes = totalRaw,
                TotalCompressedBytes = totalComp
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string DetectZipSubLabel(string filePath, List<ArchiveEntryItem> entries)
    {
        if (entries.Any(e => e.FullPath.Equals("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase)))
            return "APK (ZIP)";
        if (entries.Any(e => e.FullPath.Equals("META-INF/MANIFEST.MF", StringComparison.OrdinalIgnoreCase)
                             || e.FullPath.Equals("classes.dex", StringComparison.OrdinalIgnoreCase)))
            return "JAR / DEX (ZIP)";
        if (entries.Any(e => e.FullPath.Equals("apex_manifest.pb", StringComparison.OrdinalIgnoreCase)
                             || e.FullPath.Equals("apex_manifest.json", StringComparison.OrdinalIgnoreCase)))
            return "APEX (ZIP)";
        return "ZIP";
    }

    private static bool TryLoadTar(string filePath, out ArchiveDocument? doc)
    {
        doc = null;
        try
        {
            var stdout = RunTar("list", filePath);
            var result = JsonSerializer.Deserialize<List<TarMember>>(stdout,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            var entries = new List<ArchiveEntryItem>();
            int fileCount = 0;
            long totalRaw = 0;
            foreach (var member in result)
            {
                var norm = member.Path;
                var isDir = member.Directory;
                var size = member.Size;
                var slashIdx = norm.LastIndexOf('/');
                var parent = slashIdx >= 0 ? norm[..slashIdx] : string.Empty;
                var name = slashIdx >= 0 ? norm[(slashIdx + 1)..] : norm;

                if (!isDir)
                {
                    fileCount++;
                    totalRaw += size;
                }

                entries.Add(new ArchiveEntryItem
                {
                    FullPath = norm,
                    Name = name,
                    ParentDir = parent,
                    IsDirectory = isDir,
                    UncompressedSize = size,
                    CompressedSize = size,
                    SizeDisplay = isDir ? "-" : FormatBytes(size),
                    CompressedSizeDisplay = "-",
                    MethodDisplay = isDir ? "目录" : "TAR",
                    ModifiedDisplay = member.Modified,
                    IconKind = isDir ? FileIconKind.Folder : (member.Link ? FileIconKind.Symlink : ClassifyIcon(name))
                });
            }

            doc = new ArchiveDocument
            {
                ArchivePath = filePath,
                Format = ArchiveFormatKind.Tar,
                FormatLabel = "TAR",
                AllEntries = entries,
                FileCount = fileCount,
                TotalUncompressedBytes = totalRaw,
                TotalCompressedBytes = new FileInfo(filePath).Length
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    public List<ArchiveEntryItem> GetChildren(ArchiveDocument doc, string currentDir)
    {
        var normDir = NormalizeArchivePath(currentDir);
        var prefix = string.IsNullOrEmpty(normDir) ? string.Empty : normDir + "/";

        var childDirs = new Dictionary<string, ArchiveEntryItem>(StringComparer.Ordinal);
        var childFiles = new List<ArchiveEntryItem>();

        foreach (var e in doc.AllEntries)
        {
            if (!string.IsNullOrEmpty(prefix))
            {
                if (!e.FullPath.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
            }

            var remainder = string.IsNullOrEmpty(prefix) ? e.FullPath : e.FullPath[prefix.Length..];
            if (string.IsNullOrEmpty(remainder)) continue;

            var slashIdx = remainder.IndexOf('/');
            if (slashIdx >= 0)
            {
                var subDirName = remainder[..slashIdx];
                var subDirFull = string.IsNullOrEmpty(prefix) ? subDirName : prefix + subDirName;
                if (!childDirs.ContainsKey(subDirFull))
                {
                    childDirs[subDirFull] = new ArchiveEntryItem
                    {
                        FullPath = subDirFull,
                        Name = subDirName,
                        ParentDir = normDir,
                        IsDirectory = true,
                        SizeDisplay = "-",
                        CompressedSizeDisplay = "-",
                        MethodDisplay = "目录",
                        ModifiedDisplay = e.ModifiedDisplay,
                        IconKind = FileIconKind.Folder
                    };
                }
            }
            else if (e.IsDirectory)
            {
                childDirs[e.FullPath] = e;
            }
            else
            {
                childFiles.Add(e);
            }
        }

        return childDirs.Values
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(childFiles.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    public List<ArchiveEntryItem> SearchEntries(ArchiveDocument doc, string query)
    {
        var q = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q))
            return GetChildren(doc, string.Empty);

        return doc.AllEntries
            .Where(e => !e.IsDirectory && (e.FullPath.Contains(q, StringComparison.OrdinalIgnoreCase)
                                           || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.FullPath, StringComparer.OrdinalIgnoreCase)
            .Take(2000)
            .ToList();
    }

    public byte[] ReadEntryBytes(ArchiveDocument doc, string entryFullPath, long maxBytes = 10 * 1024 * 1024)
    {
        var normTarget = NormalizeArchivePath(entryFullPath);
        if (doc.Format == ArchiveFormatKind.Zip)
        {
            using var fs = new FileStream(doc.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => NormalizeArchivePath(e.FullName) == normTarget)
                ?? throw new FileNotFoundException($"压缩包内未找到条目: {normTarget}");
            if (entry.Length > maxBytes)
                throw new InvalidOperationException($"条目大小 ({FormatBytes(entry.Length)}) 超过文本预览上限 ({FormatBytes(maxBytes)})");
            using var ms = new MemoryStream();
            using var stream = entry.Open();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        else
        {
            return RunTar("read", doc.ArchivePath, args: [normTarget, maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
    }

    public void SaveEntryBytes(ArchiveDocument doc, string entryFullPath, byte[] newBytes)
    {
        if (doc.Format != ArchiveFormatKind.Zip)
            throw new NotSupportedException("仅 ZIP / APK / JAR 归档支持直接回写保存");

        var normTarget = NormalizeArchivePath(entryFullPath);
        using (var fs = new FileStream(doc.ArchivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
        {
            var existing = zip.Entries.FirstOrDefault(e => NormalizeArchivePath(e.FullName) == normTarget);
            var compression = CompressionLevel.Optimal;
            string entryName = existing?.FullName ?? normTarget;
            if (existing != null)
            {
                // Preserve STORED if original was uncompressed (important for Android resources/aligned files)
                if (existing.Length > 0 && existing.CompressedLength == existing.Length)
                    compression = CompressionLevel.NoCompression;
                existing.Delete();
            }

            var created = zip.CreateEntry(entryName, compression);
            using var outStream = created.Open();
            outStream.Write(newBytes, 0, newBytes.Length);
        }

        TerminalLogService.Instance.Success($"[压缩包] 已保存修改到 {Path.GetFileName(doc.ArchivePath)} :: {normTarget}");
    }

    public int ExtractEntries(ArchiveDocument doc, IReadOnlyCollection<string>? selectedPaths, string destinationDir)
    {
        var safeDest = FileManagerService.Instance.ClampToRoot(destinationDir);
        Directory.CreateDirectory(safeDest);
        var fullDestRoot = Path.GetFullPath(safeDest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (doc.Format == ArchiveFormatKind.Zip)
        {
            var normalizedSelections = selectedPaths?
                .Select(NormalizeArchivePath)
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            int count = 0;
            using var fs = new FileStream(doc.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entries = zip.Entries.Select(entry => (Entry: entry, Name: NormalizeArchivePath(entry.FullName)))
                .Where(item => item.Name.Length > 0 && (normalizedSelections is not { Count: > 0 } ||
                    normalizedSelections.Any(sel => item.Name == sel || item.Name.StartsWith(sel + "/", StringComparison.Ordinal))))
                .ToList();
            if (OperatingSystem.IsWindows())
            {
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in entries)
                {
                    string path = "";
                    foreach (var part in item.Name.Split('/'))
                    {
                        path = path.Length == 0 ? part : path + "/" + part;
                        if (names.TryGetValue(path, out var existing) && existing != path)
                            throw new IOException($"Windows 无法同时解压仅大小写不同的名称：{existing} / {path}。请分别选择条目并解压到不同目录。");
                        names[path] = path;
                    }
                }
            }
            foreach (var (entry, norm) in entries)
            {
                var targetPath = Path.GetFullPath(Path.Combine(safeDest, norm));
                if (norm.Split('/').Any(part => !AppPaths.IsValidName(part)) ||
                    !targetPath.StartsWith(fullDestRoot, AppPaths.PathComparison) ||
                    !FileManagerService.Instance.IsInsideRoot(targetPath) || new FileInfo(targetPath).LinkTarget != null)
                    continue; // Zip-slip protection

                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(targetPath);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    entry.ExtractToFile(targetPath, overwrite: true);
                    count++;
                }
            }

            TerminalLogService.Instance.Success($"[压缩包] 已提取 {count} 个文件到: {safeDest}");
            return count;
        }
        else
        {
            var result = RunTar("extract", doc.ArchivePath, selectedPaths ?? [], safeDest);
            var count = int.Parse(Encoding.UTF8.GetString(result), System.Globalization.CultureInfo.InvariantCulture);
            TerminalLogService.Instance.Success($"[压缩包] 已提取 TAR 内容到: {safeDest}");
            return count;
        }
    }

    private sealed record TarMember(string Path, bool Directory, bool Link, long Size, string Modified);

    private static byte[] RunTar(string action, string archive, IReadOnlyCollection<string>? selected = null, params string[] args)
    {
        var info = AppPaths.PythonProcess(AppPaths.FindEngineScript("archive_tar.py"));
        info.RedirectStandardInput = selected != null;
        if (selected != null) info.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var arg in new[] { action, archive }.Concat(args)) info.ArgumentList.Add(arg);
        using var proc = Process.Start(info) ?? throw new IOException("无法启动 TAR 读取器");
        var errors = proc.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        var read = proc.StandardOutput.BaseStream.CopyToAsync(output);
        if (selected != null)
        {
            proc.StandardInput.Write(JsonSerializer.Serialize(selected.Select(NormalizeArchivePath)));
            proc.StandardInput.Close();
        }
        proc.WaitForExit();
        Task.WhenAll(read, errors).GetAwaiter().GetResult();
        if (proc.ExitCode != 0) throw new InvalidDataException(errors.Result.Trim());
        return output.ToArray();
    }

    public static string NormalizeArchivePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        p = p.Trim('/');
        return p;
    }

    public static string FormatBytes(long b)
    {
        if (b >= 1073741824L) return $"{b / 1073741824.0:F2} GB";
        if (b >= 1048576L) return $"{b / 1048576.0:F2} MB";
        if (b >= 1024L) return $"{b / 1024.0:F1} KB";
        return $"{b} B";
    }

    private static FileIconKind ClassifyIcon(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.EndsWith(".img")) return FileIconKind.Image;
        if (lower.EndsWith(".zip") || lower.EndsWith(".apk") || lower.EndsWith(".jar")
            || lower.EndsWith(".br") || lower.EndsWith(".zst") || lower.EndsWith(".gz"))
            return FileIconKind.Archive;
        if (lower.EndsWith(".sh") || lower.EndsWith(".py") || lower.EndsWith(".smali"))
            return FileIconKind.Script;
        if (lower.EndsWith(".xml") || lower.EndsWith(".json") || lower.EndsWith(".prop")
            || lower.EndsWith(".conf") || lower.EndsWith(".rc") || lower.EndsWith(".mf"))
            return FileIconKind.Config;
        return FileIconKind.File;
    }
}
