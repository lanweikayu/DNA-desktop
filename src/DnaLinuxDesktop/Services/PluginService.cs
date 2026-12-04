using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class PluginService
{
    public static PluginService Instance { get; } = new();

    public List<PluginManifest> ListPlugins()
    {
        AppPaths.EnsureDirectories();
        var result = new List<PluginManifest>();
        foreach (var dir in Directory.GetDirectories(AppPaths.PluginsDir).OrderBy(Path.GetFileName))
        {
            try { result.Add(ReadPlugin(dir)); }
            catch (Exception ex) { TerminalLogService.Instance.Warn($"跳过插件 {Path.GetFileName(dir)}: {ex.Message}"); }
        }
        return result;
    }

    private static PluginManifest ReadPlugin(string folder)
    {
        var root = new DirectoryInfo(folder);
        if (root.LinkTarget != null) throw new InvalidDataException("插件目录不能是符号链接");
        var json = new FileInfo(Path.Combine(root.FullName, "plugin.json"));
        if (Directory.Exists(json.FullName) || json.LinkTarget != null) throw new InvalidDataException("插件清单不能是符号链接");
        PluginManifest manifest;
        if (json.Exists)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(json.FullName));
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.TryGetProperty("inline_command", out _))
                throw new InvalidDataException("需要 Python 插件清单，不支持内联命令");
            manifest = doc.RootElement.Deserialize<PluginManifest>() ?? throw new InvalidDataException("插件清单为空");
        }
        else
        {
            var xml = new FileInfo(Path.Combine(root.FullName, "index.xml"));
            if (xml.Exists || xml.LinkTarget != null || Directory.Exists(xml.FullName)) throw new InvalidDataException("不支持 index.xml 插件");
            manifest = new PluginManifest { Entry = "main.py", FormatBadge = "Python", Author = "Local" };
        }
        if (string.IsNullOrWhiteSpace(manifest.Id)) manifest.Id = root.Name;
        if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = root.Name;
        manifest.FolderPath = root.FullName;
        manifest.FolderName = root.Name;
        GetPythonEntry(manifest);
        return manifest;
    }

    private static string GetPythonEntry(PluginManifest plugin)
    {
        var entry = plugin.Entry;
        if (plugin.Interpreter != "python3" || string.IsNullOrEmpty(entry) ||
            Path.IsPathRooted(entry) || !entry.EndsWith(".py", StringComparison.Ordinal) || entry.Split('/').Contains(".."))
            throw new InvalidDataException("插件仅支持目录内的相对 .py 入口及 python3 解释器");
        var path = Path.GetFullPath(plugin.FolderPath);
        if (new DirectoryInfo(path).LinkTarget != null) throw new InvalidDataException("插件目录不能是符号链接");
        foreach (var part in entry.Split('/'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException("插件入口不能经过符号链接");
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"未找到 Python 插件入口: {entry}");
        return path;
    }

    public (bool Success, string Message) InstallPluginFromArchive(string archivePath)
    {
        AppPaths.EnsureDirectories();
        if (!File.Exists(archivePath))
            return (false, $"插件文件不存在: {archivePath}");

        var tempExtract = Path.Combine(Path.GetTempPath(), $"dna_plugin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempExtract);
        try
        {
            ZipFile.ExtractToDirectory(archivePath, tempExtract, overwriteFiles: true);
            // If zip contains a single top-level directory, use that directory as plugin root
            var topDirs = Directory.GetDirectories(tempExtract);
            var topFiles = Directory.GetFiles(tempExtract);
            string sourceDir;
            string pluginFolderName;
            if (topDirs.Length == 1 && topFiles.Length == 0)
            {
                sourceDir = topDirs[0];
                pluginFolderName = Path.GetFileName(sourceDir);
            }
            else
            {
                sourceDir = tempExtract;
                pluginFolderName = Path.GetFileNameWithoutExtension(archivePath);
            }

            return InstallPluginFromFolder(sourceDir, pluginFolderName);
        }
        catch (Exception ex)
        {
            TerminalLogService.Instance.Error($"导入插件压缩包失败: {ex.Message}");
            return (false, $"导入失败: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(tempExtract, true); } catch { }
        }
    }

    public (bool Success, string Message) InstallPluginFromFolder(string sourceFolder, string? customName = null)
    {
        AppPaths.EnsureDirectories();
        if (!Directory.Exists(sourceFolder))
            return (false, $"插件目录不存在: {sourceFolder}");

        var folderName = string.IsNullOrWhiteSpace(customName) ? Path.GetFileName(sourceFolder.TrimEnd('/')) : customName;
        if (folderName is "." or ".." || string.IsNullOrWhiteSpace(folderName) || Path.GetFileName(folderName) != folderName)
            return (false, "插件目录名无效");
        var destDir = Path.GetFullPath(Path.Combine(AppPaths.PluginsDir, folderName));
        var sourceDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceFolder));
        if (destDir == sourceDir || destDir.StartsWith(sourceDir + "/", StringComparison.Ordinal) || sourceDir.StartsWith(destDir + "/", StringComparison.Ordinal))
            return (false, "插件源目录和安装目录不能重叠");
        var stage = Path.Combine(AppPaths.ConfigDir, $".plugin-stage-{Guid.NewGuid():N}");
        var previous = Path.Combine(AppPaths.ConfigDir, $".plugin-backup-{Guid.NewGuid():N}");
        try
        {
            if (new DirectoryInfo(sourceDir).LinkTarget != null) throw new InvalidDataException("插件目录不能是符号链接");
            ReadPlugin(sourceDir);
            CopyDirectoryRecursive(sourceDir, stage);
            ReadPlugin(stage);
            if (Directory.Exists(destDir)) Directory.Move(destDir, previous);
            try { Directory.Move(stage, destDir); }
            catch
            {
                if (Directory.Exists(previous) && !Directory.Exists(destDir)) Directory.Move(previous, destDir);
                throw;
            }
            CleanupInstallDirectory(previous);
            TerminalLogService.Instance.Success($"已安装插件: {folderName} -> {destDir}");
            return (true, $"插件 {folderName} 安装成功");
        }
        catch (Exception ex) { return (false, $"插件安装失败: {ex.Message}"); }
        finally { CleanupInstallDirectory(stage); }
    }

    private static void CleanupInstallDirectory(string path)
    {
        try { if (Directory.Exists(path)) ProjectService.DeleteDirectorySafe(path); }
        catch (IOException ex) { TerminalLogService.Instance.Warn($"未能清除插件安装临时目录 {path}: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { TerminalLogService.Instance.Warn($"未能清除插件安装临时目录 {path}: {ex.Message}"); }
    }

    public int DeletePlugins(IEnumerable<string> folderNames)
    {
        AppPaths.EnsureDirectories();
        int count = 0;
        var rootFull = Path.GetFullPath(AppPaths.PluginsDir).TrimEnd('/') + "/";
        foreach (var name in folderNames.Distinct())
        {
            var target = Path.GetFullPath(Path.Combine(AppPaths.PluginsDir, name));
            if (!target.StartsWith(rootFull, StringComparison.Ordinal))
                continue;
            if (Directory.Exists(target))
            {
                ProjectService.DeleteDirectorySafe(target);
                TerminalLogService.Instance.Success($"已删除插件: {name}");
                count++;
            }
        }
        return count;
    }

    public async Task<int> ExecutePluginAsync(
        PluginManifest plugin,
        string projectName,
        string projectDir,
        Dictionary<string, string> paramValues)
    {
        var log = TerminalLogService.Instance;
        var ct = log.BeginTask();
        log.Info($"========== 运行插件: {plugin.Name} ==========");

        try
        {
            var psi = new ProcessStartInfo
            {
                WorkingDirectory = plugin.FolderPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var existingPath = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
            psi.Environment["PATH"] = $"{AppPaths.ToolsDir}:{existingPath}";
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            psi.Environment["DNA_DIR"] = AppPaths.ProjectsRootDir;
            psi.Environment["DNA_PRO"] = projectDir;
            psi.Environment["DNA_INPUT"] = Path.Combine(projectDir, "input");
            psi.Environment["DNA_DECOMP"] = Path.Combine(projectDir, "decomp");
            psi.Environment["DNA_DRO"] = Path.Combine(projectDir, "decomp");
            psi.Environment["DNA_OUT"] = Path.Combine(projectDir, "out");
            psi.Environment["DNA_PROJECT_NAME"] = projectName;
            psi.Environment["DNA_CONFIG_DIR"] = AppPaths.ConfigDir;
            psi.Environment["DNA_TOOLS_DIR"] = AppPaths.ToolsDir;
            psi.Environment["DNA_ENGINE"] = AppPaths.EngineScriptPath;
            psi.Environment["DNA_PLUGIN_DIR"] = plugin.FolderPath;
            psi.Environment["START_DIR"] = AppPaths.ConfigDir;

            foreach (var kv in paramValues)
                psi.Environment[kv.Key] = kv.Value;

            var entryPath = GetPythonEntry(plugin);
            psi.FileName = "python3";
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(entryPath);
            log.Command($"python3 -u {entryPath}");

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
            {
                log.Error("启动插件进程失败");
                return -1;
            }

            using var reg = ct.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            var tOut = Task.Run(async () =>
            {
                string? l;
                while ((l = await proc.StandardOutput.ReadLineAsync()) != null)
                    log.AppendLine(l);
            });
            var tErr = Task.Run(async () =>
            {
                string? l;
                while ((l = await proc.StandardError.ReadLineAsync()) != null)
                    log.AppendLine(l);
            });

            await Task.WhenAll(tOut, tErr, proc.WaitForExitAsync());

            if (ct.IsCancellationRequested)
            {
                log.Warn($"插件任务已中止: {plugin.Name}");
                return -2;
            }
            if (proc.ExitCode == 0)
                log.Success($"插件执行完成: {plugin.Name}");
            else
                log.Error($"插件执行失败 (退出码 {proc.ExitCode}): {plugin.Name}");
            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            log.Error($"插件运行异常: {ex.Message}");
            return -1;
        }
        finally
        {
            log.EndTask(ct);
        }
    }

    private static void CopyDirectoryRecursive(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var item in new DirectoryInfo(src).EnumerateFileSystemInfos())
        {
            if (item.LinkTarget != null) throw new InvalidDataException($"不能导入符号链接: {item.Name}");
            var target = Path.Combine(dst, item.Name);
            if (item is DirectoryInfo) CopyDirectoryRecursive(item.FullName, target);
            else File.Copy(item.FullName, target);
        }
    }
}
