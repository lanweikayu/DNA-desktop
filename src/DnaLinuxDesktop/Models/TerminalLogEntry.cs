using Avalonia.Media;

namespace DnaLinuxDesktop.Models;

public enum TerminalLogLevel
{
    Output,
    Command,
    Info,
    Success,
    Warn,
    Error
}

public sealed class TerminalLogEntry
{
    private static readonly IBrush OutputBrush = new SolidColorBrush(Color.Parse("#E2E8F0"));
    private static readonly IBrush CommandBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#93C5FD"));
    private static readonly IBrush SuccessBrush = new SolidColorBrush(Color.Parse("#4ADE80"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#F87171"));

    public string Text { get; }
    public TerminalLogLevel Level { get; }

    public bool IsSuccess => Level == TerminalLogLevel.Success;
    public bool IsError => Level == TerminalLogLevel.Error;
    public bool IsWarn => Level == TerminalLogLevel.Warn;
    public bool IsCommand => Level == TerminalLogLevel.Command;
    public bool IsInfo => Level == TerminalLogLevel.Info;

    public IBrush Foreground => Level switch
    {
        TerminalLogLevel.Success => SuccessBrush,
        TerminalLogLevel.Error => ErrorBrush,
        TerminalLogLevel.Warn => WarnBrush,
        TerminalLogLevel.Command => CommandBrush,
        TerminalLogLevel.Info => InfoBrush,
        _ => OutputBrush
    };

    public FontWeight FontWeight => Level is TerminalLogLevel.Success or TerminalLogLevel.Error
        ? FontWeight.SemiBold
        : FontWeight.Normal;

    public TerminalLogEntry(string text, TerminalLogLevel level)
    {
        Text = text;
        Level = level;
    }
}
