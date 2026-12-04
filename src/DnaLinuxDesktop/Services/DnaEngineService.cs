using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class DnaEngineService
{
    public static DnaEngineService Instance { get; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private ProcessStartInfo BuildPsi(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "python3",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(AppPaths.EngineScriptPath);
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["DNA_TOOLS_DIR"] = AppPaths.ToolsDir;
        var existingPath = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        psi.Environment["PATH"] = $"{AppPaths.ToolsDir}:{existingPath}";
        return psi;
    }

    public async Task<int> RunStreamingAsync(IReadOnlyList<string> args, string taskTitle)
    {
        var log = TerminalLogService.Instance;
        var ct = log.BeginTask();
        log.Info($"========== {taskTitle} ==========");
        log.Command($"python3 -u {AppPaths.EngineScriptPath} {string.Join(" ", args.Select(QuoteForLog))}");

        try
        {
            var psi = BuildPsi(args);
            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start())
            {
                log.Error("无法启动核心引擎进程 python3");
                return -1;
            }

            using var reg = ct.Register(() =>
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
            });

            var stdoutTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
                {
                    log.AppendLine(line);
                }
            }, CancellationToken.None);

            var stderrTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync()) != null)
                {
                    log.AppendLine(line);
                }
            }, CancellationToken.None);

            await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync(CancellationToken.None));

            if (ct.IsCancellationRequested)
            {
                log.Warn($"任务已由用户中止: {taskTitle}");
                return -2;
            }

            if (proc.ExitCode == 0)
                log.Success($"任务完成: {taskTitle}");
            else
                log.Error($"任务失败 (退出码 {proc.ExitCode}): {taskTitle}");

            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            log.Error($"执行异常: {ex.Message}");
            return -1;
        }
        finally
        {
            log.EndTask(ct);
        }
    }

    public async Task<(int ExitCode, string Stdout, string Stderr)> RunCaptureAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var psi = BuildPsi(args);
        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            return (-1, string.Empty, "Failed to start python3");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await Task.WhenAll(proc.WaitForExitAsync(), outTask, errTask);
            throw;
        }
        return (proc.ExitCode, await outTask, await errTask);
    }

    public async Task<List<SelectableOption>> ScanProjectAsync(string projectDir, string kind)
    {
        var (rc, stdout, stderr) = await RunCaptureAsync(new[] { "scan", projectDir, kind });
        if (rc != 0)
        {
            if (!string.IsNullOrWhiteSpace(stderr))
                TerminalLogService.Instance.Error($"扫描目录失败 ({kind}): {stderr.Trim()}");
            return new List<SelectableOption>();
        }
        try
        {
            var items = JsonSerializer.Deserialize<List<EngineScanItem>>(stdout, JsonOpts) ?? new();
            return items.Select(i => new SelectableOption
            {
                Value = i.Value,
                Label = i.Label,
                Extra = i.Extra
            }).ToList();
        }
        catch (Exception ex)
        {
            TerminalLogService.Instance.Error($"解析扫描结果失败: {ex.Message}");
            return new List<SelectableOption>();
        }
    }

    public async Task<List<SelectableOption>> ListSuperPartitionsAsync(string superPath)
    {
        TerminalLogService.Instance.Info($"正在解析 Super 分区表: {superPath}");
        var (rc, stdout, stderr) = await RunCaptureAsync(new[] { "lpunpack-list", superPath });
        if (rc != 0)
        {
            TerminalLogService.Instance.Error($"解析 Super 失败: {stderr.Trim()}");
            return new List<SelectableOption>();
        }
        try
        {
            var parts = JsonSerializer.Deserialize<List<PartitionScanItem>>(stdout, JsonOpts) ?? new();
            var superType = parts.FirstOrDefault()?.Super_Type;
            var typeTag = string.IsNullOrEmpty(superType) ? "" : $" [{superType}]";
            TerminalLogService.Instance.Success($"解析成功{typeTag}，共发现 {parts.Count} 个有效分区");
            return parts.Select(p => new SelectableOption
            {
                Value = p.Name,
                Label = $"{p.Name} ({p.Size_Str})" + (string.IsNullOrEmpty(p.Group) ? "" : $" [{p.Group}]"),
                Extra = p.Size_Str
            }).ToList();
        }
        catch (Exception ex)
        {
            TerminalLogService.Instance.Error($"解析分区列表异常: {ex.Message}");
            return new List<SelectableOption>();
        }
    }

    public async Task<List<SelectableOption>> ListPayloadPartitionsAsync(string source, CancellationToken ct = default)
    {
        TerminalLogService.Instance.Info($"正在解析 Payload 分区表: {source}");
        var (rc, stdout, stderr) = await RunCaptureAsync(new[] { "payload-list", source }, ct);
        if (rc != 0)
        {
            TerminalLogService.Instance.Error($"解析 Payload 失败: {stderr.Trim()}");
            return new List<SelectableOption>();
        }
        try
        {
            var parts = JsonSerializer.Deserialize<List<PartitionScanItem>>(stdout, JsonOpts) ?? new();
            TerminalLogService.Instance.Success($"解析成功，共发现 {parts.Count} 个 Payload 分区");
            return parts.Select(p => new SelectableOption
            {
                Value = p.Name,
                Label = $"{p.Name} ({p.Size_Str})",
                Extra = p.Size_Str
            }).ToList();
        }
        catch (Exception ex)
        {
            TerminalLogService.Instance.Error($"解析 Payload 列表异常: {ex.Message}");
            return new List<SelectableOption>();
        }
    }

    private static string QuoteForLog(string s) =>
        s.Contains(' ') || s.Contains('"') ? $"\"{s.Replace("\"", "\\\"")}\"" : s;
}
