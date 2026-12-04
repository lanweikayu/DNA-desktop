using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class ProjectService
{
    public static ProjectService Instance { get; } = new();

    public List<ProjectItem> ListProjects()
    {
        AppPaths.EnsureDirectories();
        var list = new List<ProjectItem>();
        foreach (var dir in Directory.GetDirectories(AppPaths.ProjectsRootDir).OrderBy(Path.GetFileName))
        {
            var name = Path.GetFileName(dir);
            if (!name.StartsWith("DNA_", StringComparison.Ordinal) || new DirectoryInfo(dir).LinkTarget != null)
                continue;
            int count = 0;
            try
            {
                count = Directory.GetFileSystemEntries(dir).Length;
            }
            catch { }
            var di = new DirectoryInfo(dir);
            list.Add(new ProjectItem
            {
                Name = name,
                FullPath = dir,
                EntryCount = count,
                LastModified = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
            });
        }
        return list;
    }

    public (bool Success, string Message, string? FullPath) CreateProject(string rawName)
    {
        AppPaths.EnsureDirectories();
        var trimmed = (rawName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return (false, "工程名称不能为空！", null);

        if (!AppPaths.IsValidName(trimmed) || trimmed.Contains(".."))
            return (false, "工程名称包含非法路径字符！", null);

        // User prompt: 项目将命名为“DNA_'你所输入的名称'”，不允许重名
        var folderName = trimmed.StartsWith("DNA_", StringComparison.Ordinal) ? trimmed : $"DNA_{trimmed}";
        if (folderName == "DNA_")
            return (false, "请输入有效的工程名称！", null);

        var targetPath = Path.Combine(AppPaths.ProjectsRootDir, folderName);
        if (Directory.Exists(targetPath) || File.Exists(targetPath))
            return (false, $"工程「{folderName}」已存在，不允许重名！", null);

        Directory.CreateDirectory(targetPath);
        EnsureProjectLayout(targetPath);
        TerminalLogService.Instance.Success($"已创建工程: {folderName}");
        return (true, $"工程 {folderName} 创建成功", targetPath);
    }

    public static void EnsureProjectLayout(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath)) return;
        Directory.CreateDirectory(Path.Combine(projectPath, "input"));
        Directory.CreateDirectory(Path.Combine(projectPath, "decomp"));
        Directory.CreateDirectory(Path.Combine(projectPath, "out"));
    }

    public int DeleteProjects(IEnumerable<string> projectNames)
    {
        AppPaths.EnsureDirectories();
        int deleted = 0;
        var rootFull = Path.GetFullPath(AppPaths.ProjectsRootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var name in projectNames)
        {
            if (!AppPaths.IsValidName(name) || !name.StartsWith("DNA_", StringComparison.Ordinal))
                continue;
            var target = Path.GetFullPath(Path.Combine(AppPaths.ProjectsRootDir, name));
            if (!target.StartsWith(rootFull, AppPaths.PathComparison))
                continue;
            if (Directory.Exists(target))
            {
                TerminalLogService.Instance.Info($"正在删除工程: {target}");
                DeleteDirectorySafe(target);
                TerminalLogService.Instance.Success($"已删除工程: {name}");
                deleted++;
            }
        }
        return deleted;
    }

    internal static void DeleteDirectorySafe(string dirPath)
    {
        // Delete symlinks without traversing into symlink targets
        var di = new DirectoryInfo(dirPath);
        if (di.LinkTarget != null)
        {
            Directory.Delete(dirPath, false);
            return;
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(dirPath))
        {
            var attr = File.GetAttributes(entry);
            if ((attr & FileAttributes.ReparsePoint) != 0)
            {
                if ((attr & FileAttributes.Directory) != 0)
                    Directory.Delete(entry, false);
                else
                    File.Delete(entry);
            }
            else if (Directory.Exists(entry))
            {
                DeleteDirectorySafe(entry);
            }
            else
            {
                ClearReadOnly(entry);
                File.Delete(entry);
            }
        }
        ClearReadOnly(dirPath);
        Directory.Delete(dirPath, false);
    }

    internal static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }
}
