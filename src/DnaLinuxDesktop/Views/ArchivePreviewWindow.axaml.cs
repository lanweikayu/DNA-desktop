using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

public partial class ArchivePreviewWindow : Window
{
    private ArchivePreviewViewModel? _vm;

    public ArchivePreviewWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PropertyChanged += OnWinPropertyChanged;
        ArchiveListBox.AddHandler(PointerPressedEvent, OnArchiveListPointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnArchiveListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm == null || !e.GetCurrentPoint(ArchiveListBox).Properties.IsRightButtonPressed)
            return;
        if (e.Source is Visual v)
        {
            var container = v.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (container?.DataContext is ArchiveEntryItem item)
                _vm.SelectedEntry = item;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
            _vm.OpenEntryAsTextRequested -= OnOpenEntryAsTextRequested;

        _vm = DataContext as ArchivePreviewViewModel;
        if (_vm != null)
            _vm.OpenEntryAsTextRequested += OnOpenEntryAsTextRequested;
    }

    private async void OnOpenEntryAsTextRequested(ArchiveDocument doc, string entryFullPath)
    {
        ArchiveListBox.ContextMenu?.Close();
        await Task.Delay(35);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!IsVisible) return;
            var entry = ArchivePreviewService.NormalizeArchivePath(entryFullPath);
            SecondaryWindows.OpenEditor(this, doc.ArchivePath, entry,
                () => new TextEditorViewModel(doc, entry, onSaved: () => _vm?.ReloadArchive()));
        });
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm != null)
            _vm.OpenItem(_vm.SelectedEntry);
    }

    private void OnWinPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            bool max = WindowState == WindowState.Maximized;
            if (WindowFrameBorder != null)
                WindowFrameBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            if (ResizeHandlesLayer != null)
                ResizeHandlesLayer.IsVisible = !max;
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control c && IsInsideButton(c)) return;
        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control c && IsInsideButton(c)) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is Control { Tag: string tag } && Enum.TryParse<WindowEdge>(tag, out var edge))
            BeginResizeDrag(edge, e);
    }

    private static bool IsInsideButton(Control? ctrl)
    {
        while (ctrl != null)
        {
            if (ctrl is Button) return true;
            ctrl = ctrl.Parent as Control;
        }
        return false;
    }
}
