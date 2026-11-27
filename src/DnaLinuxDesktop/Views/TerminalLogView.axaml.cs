using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.Views;

public partial class TerminalLogView : UserControl
{
    private ScrollViewer? _cachedScrollViewer;

    public TerminalLogView()
    {
        InitializeComponent();
        TerminalLogService.Instance.LinesFlushed += OnLinesFlushed;
        AttachedToVisualTree += (_, _) => _cachedScrollViewer = null;
    }

    private ScrollViewer? GetScrollViewer()
    {
        _cachedScrollViewer ??= LogListBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        return _cachedScrollViewer;
    }

    private void OnLinesFlushed()
    {
        if (!TerminalLogService.Instance.AutoScroll)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            var count = TerminalLogService.Instance.LogLines.Count;
            if (count <= 0) return;

            LogListBox.ScrollIntoView(count - 1);
            Dispatcher.UIThread.Post(() =>
            {
                if (!TerminalLogService.Instance.AutoScroll) return;
                var sv = GetScrollViewer();
                sv?.ScrollToEnd();
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    private async void OnCopyLogClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard != null)
        {
            await topLevel.Clipboard.SetTextAsync(TerminalLogService.Instance.GetFullLogText());
            TerminalLogService.Instance.Info("日志已复制到剪贴板");
        }
    }
}
