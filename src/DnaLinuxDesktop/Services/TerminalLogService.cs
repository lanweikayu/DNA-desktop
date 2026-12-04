using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public partial class TerminalLogService : ObservableObject
{
    public static TerminalLogService Instance { get; } = new();

    private const int MaxVisibleLines = 5_000;
    private const int MaxCopyChars = 500_000;
    private const int FlushBatchLimit = 500;

    private readonly object _stateLock = new();
    private readonly StringBuilder _copyBuffer = new();
    private readonly ConcurrentQueue<TerminalLogEntry> _pendingLines = new();
    private int _flushScheduled;
    private CancellationTokenSource? _activeCts;

    public ObservableCollection<TerminalLogEntry> LogLines { get; } = new();

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _fontSize = 12;

    [ObservableProperty]
    private bool _autoScroll = true;

    public event Action? LinesFlushed;

    public void AppendLine(string line, bool withTimestamp = false, TerminalLogLevel? explicitLevel = null)
    {
        if (line == null) return;
        string formatted = withTimestamp
            ? $"[{DateTime.Now:HH:mm:ss}] {line}"
            : line;

        var level = explicitLevel ?? ClassifyLine(line);

        lock (_stateLock)
        {
            _copyBuffer.AppendLine(formatted);
            if (_copyBuffer.Length > MaxCopyChars)
            {
                _copyBuffer.Remove(0, _copyBuffer.Length - (MaxCopyChars * 3 / 4));
            }
        }

        _pendingLines.Enqueue(new TerminalLogEntry(formatted, level));
        ScheduleFlush();
    }

    public static TerminalLogLevel ClassifyLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return TerminalLogLevel.Output;

        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("$ ", StringComparison.Ordinal))
            return TerminalLogLevel.Command;

        // Failure / Error detection (checked first so "分解失败" is always red)
        if (trimmed.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("失败", StringComparison.Ordinal)
            || trimmed.Contains("错误:", StringComparison.Ordinal)
            || trimmed.Contains("错误：", StringComparison.Ordinal)
            || trimmed.Contains("Error:", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("ERROR:", StringComparison.Ordinal)
            || trimmed.Contains("Failed", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("FATAL", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Traceback (most recent", StringComparison.Ordinal)
            || trimmed.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("不支持", StringComparison.Ordinal)
            || trimmed.Contains("丢失", StringComparison.Ordinal)
            || trimmed.Contains("无法完成", StringComparison.Ordinal))
        {
            return TerminalLogLevel.Error;
        }

        // Warning detection
        if (trimmed.Contains("[WARN]", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Warning:", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("警告:", StringComparison.Ordinal)
            || trimmed.Contains("警告：", StringComparison.Ordinal))
        {
            return TerminalLogLevel.Warn;
        }

        // Success detection (green)
        if (trimmed.Contains("[OK]", StringComparison.Ordinal)
            || trimmed.Contains("完成", StringComparison.Ordinal)
            || trimmed.Contains("成功", StringComparison.Ordinal)
            || trimmed.Contains("Build completed", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("format successful", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Created filesystem", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Done.", StringComparison.Ordinal))
        {
            return TerminalLogLevel.Success;
        }

        if (trimmed.StartsWith("[INFO]", StringComparison.Ordinal) || trimmed.StartsWith("====", StringComparison.Ordinal))
            return TerminalLogLevel.Info;

        return TerminalLogLevel.Output;
    }

    private void ScheduleFlush()
    {
        if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(60).ConfigureAwait(false);
            Dispatcher.UIThread.Post(FlushPendingOnUiThread, DispatcherPriority.Background);
        });
    }

    private void FlushPendingOnUiThread()
    {
        int processed = 0;
        while (processed < FlushBatchLimit && _pendingLines.TryDequeue(out var entry))
        {
            LogLines.Add(entry);
            processed++;
        }

        if (LogLines.Count > MaxVisibleLines)
        {
            int removeCount = LogLines.Count - MaxVisibleLines;
            for (int i = 0; i < removeCount; i++)
                LogLines.RemoveAt(0);
        }

        Interlocked.Exchange(ref _flushScheduled, 0);

        if (processed > 0)
            LinesFlushed?.Invoke();

        if (!_pendingLines.IsEmpty)
            ScheduleFlush();
    }

    public string GetFullLogText()
    {
        lock (_stateLock)
        {
            return _copyBuffer.ToString();
        }
    }

    public void Info(string msg) => AppendLine($"[INFO] {msg}", withTimestamp: true, explicitLevel: TerminalLogLevel.Info);
    public void Command(string cmd) => AppendLine($"$ {cmd}", withTimestamp: true, explicitLevel: TerminalLogLevel.Command);
    public void Success(string msg) => AppendLine($"[OK] {msg}", withTimestamp: true, explicitLevel: TerminalLogLevel.Success);
    public void Warn(string msg) => AppendLine($"[WARN] {msg}", withTimestamp: true, explicitLevel: TerminalLogLevel.Warn);
    public void Error(string msg) => AppendLine($"[ERROR] {msg}", withTimestamp: true, explicitLevel: TerminalLogLevel.Error);

    public void Clear()
    {
        while (_pendingLines.TryDequeue(out _)) { }
        lock (_stateLock)
        {
            _copyBuffer.Clear();
        }
        Dispatcher.UIThread.Post(() => LogLines.Clear());
    }

    public CancellationToken BeginTask()
    {
        lock (_stateLock)
        {
            _activeCts?.Cancel();
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            Dispatcher.UIThread.Post(() => IsBusy = true);
            return _activeCts.Token;
        }
    }

    public void EndTask(CancellationToken task)
    {
        lock (_stateLock)
        {
            if (_activeCts == null || _activeCts.Token != task) return;
            _activeCts?.Dispose();
            _activeCts = null;
            Dispatcher.UIThread.Post(() => IsBusy = false);
        }
    }

    public void CancelTask()
    {
        lock (_stateLock)
        {
            if (_activeCts != null && !_activeCts.IsCancellationRequested)
            {
                Warn("正在中止任务...");
                _activeCts.Cancel();
            }
        }
    }
}
