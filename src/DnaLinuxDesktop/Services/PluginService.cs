using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class PluginService
{
    public static PluginService Instance { get; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public List<PluginManifest> ListPlugins()
    {
        AppPaths.EnsureDirectories();
        var result = new List<PluginManifest>();
        foreach (var dir in Directory.GetDirectories(AppPaths.PluginsDir).OrderBy(Path.GetFileName))
        {
            var folderName = Path.GetFileName(dir);
            var jsonPath = Path.Combine(dir, "plugin.json");
            var xmlPath = Path.Combine(dir, "index.xml");
            try
            {
                if (File.Exists(jsonPath))
                {
                    var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(jsonPath), JsonOpts);
                    if (manifest != null)
                    {
                        if (string.IsNullOrWhiteSpace(manifest.Id)) manifest.Id = folderName;
                        if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = folderName;
                        manifest.FolderPath = dir;
                        manifest.FolderName = folderName;
                        manifest.FormatBadge = "plugin.json";
                        result.Add(manifest);
                        continue;
                    }
                }

                if (File.Exists(xmlPath))
                {
                    var xmlPlugins = ParseKrScriptXml(xmlPath, dir, folderName);
                    result.AddRange(xmlPlugins);
                    continue;
                }

                // Fallback: detect run.sh / main.py
                var fallbackEntry = File.Exists(Path.Combine(dir, "run.sh")) ? "run.sh"
                    : File.Exists(Path.Combine(dir, "main.py")) ? "main.py"
                    : null;
                if (fallbackEntry != null)
                {
                    result.Add(new PluginManifest
                    {
                        Id = folderName,
                        Name = folderName,
                        Version = "1.0.0",
                        Author = "Local",
                        Description = $"脚本插件 ({fallbackEntry})",
                        Entry = fallbackEntry,
                        Interpreter = fallbackEntry.EndsWith(".py") ? "python3" : "bash",
                        FolderPath = dir,
                        FolderName = folderName,
                        FormatBadge = "script"
                    });
                }
            }
            catch (Exception ex)
            {
                TerminalLogService.Instance.Warn($"加载插件 {folderName} 失败: {ex.Message}");
            }
        }
        return result;
    }

    private static List<PluginManifest> ParseKrScriptXml(string xmlPath, string folderPath, string folderName)
    {
        var list = new List<PluginManifest>();
        var rawXml = File.ReadAllText(xmlPath);
        // DNA-Android index.xml may contain one or multiple <action> tags without a root wrapper
        XDocument doc;
        try
        {
            doc = XDocument.Parse(rawXml);
        }
        catch
        {
            doc = XDocument.Parse($"<root>{rawXml}</root>");
        }

        int idx = 0;
        foreach (var act in doc.Descendants("action"))
        {
            idx++;
            var title = act.Element("title")?.Value?.Trim() ?? $"{folderName}_{idx}";
            var desc = act.Element("desc")?.Value?.Trim() ?? act.Element("summary")?.Value?.Trim() ?? "DNA-Android 兼容插件 (index.xml)";
            var setCmd = act.Element("set")?.Value?.Trim() ?? string.Empty;

            var manifest = new PluginManifest
            {
                Id = $"{folderName}_{idx}",
                Name = title,
                Version = "compat",
                Author = "DNA-Android",
                Description = desc,
                Interpreter = "inline",
                InlineCommand = setCmd,
                FolderPath = folderPath,
                FolderName = folderName,
                FormatBadge = "index.xml"
            };

            foreach (var p in act.Elements("param"))
            {
                var pName = p.Attribute("name")?.Value ?? $"PARAM_{manifest.Parameters.Count + 1}";
                var pLabel = p.Attribute("label")?.Value ?? p.Attribute("title")?.Value ?? pName;
                var pTypeAttr = p.Attribute("type")?.Value ?? "";
                var pOptions = p.Elements("option").Select(o => new PluginParamOption
                {
                    Value = o.Attribute("value")?.Value ?? o.Value.Trim(),
                    Label = o.Value.Trim()
                }).ToList();

                string mappedType = pTypeAttr switch
                {
                    "checkbox" or "switch" => "checkbox",
                    "seekbar" => "slider",
                    "file" => "file",
                    _ => pOptions.Count > 0 ? "select" : "text"
                };

                var param = new PluginParameter
                {
                    Name = pName,
                    Label = pLabel,
                    Description = p.Attribute("desc")?.Value ?? "",
                    Type = mappedType,
                    DefaultValue = p.Attribute("value")?.Value ?? "",
                    Required = p.Attribute("required")?.Value == "true",
                    Options = pOptions
                };
                if (double.TryParse(p.Attribute("min")?.Value, out var minV)) param.Min = minV;
                if (double.TryParse(p.Attribute("max")?.Value, out var maxV)) param.Max = maxV;
                manifest.Parameters.Add(param);
            }
            list.Add(manifest);
        }
        return list;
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
        var destDir = Path.Combine(AppPaths.PluginsDir, folderName);
        if (Directory.Exists(destDir))
            ProjectService.DeleteDirectorySafe(destDir);

        CopyDirectoryRecursive(sourceFolder, destDir);
        MakeScriptsExecutable(destDir);
        TerminalLogService.Instance.Success($"已安装插件: {folderName} -> {destDir}");
        return (true, $"插件 {folderName} 安装成功");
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

            if (plugin.Interpreter == "inline" && !string.IsNullOrWhiteSpace(plugin.InlineCommand))
            {
                psi.FileName = "bash";
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(plugin.InlineCommand);
                log.Command($"bash -c \"{plugin.InlineCommand}\"");
            }
            else
            {
                var entryPath = Path.Combine(plugin.FolderPath, plugin.Entry);
                if (!File.Exists(entryPath))
                {
                    log.Error($"插件入口脚本不存在: {entryPath}");
                    return -1;
                }
                psi.FileName = string.IsNullOrWhiteSpace(plugin.Interpreter) ? "bash" : plugin.Interpreter;
                if (psi.FileName == "python3")
                    psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add(entryPath);
                log.Command($"{psi.FileName} {entryPath}");
            }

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
            log.EndTask();
        }
    }

    private static void CopyDirectoryRecursive(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(src))
            CopyDirectoryRecursive(dir, Path.Combine(dst, Path.GetFileName(dir)));
    }

    private static void MakeScriptsExecutable(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith(".sh") || f.EndsWith(".py"))
            {
                try
                {
                    if (OperatingSystem.IsLinux())
                    {
                        File.SetUnixFileMode(f,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                }
                catch { }
            }
        }
    }
}
