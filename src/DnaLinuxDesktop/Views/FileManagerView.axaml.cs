using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnaLinuxDesktop.Models;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

public partial class FileManagerView : UserControl
{
    private bool _syncingSelection;
    private FileManagerViewModel? _boundVm;

    public FileManagerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        FileListBox.AddHandler(PointerPressedEvent, OnFileListPointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm != null)
        {
            _boundVm.SelectionSyncRequested -= SyncVmChecksToListBox;
            _boundVm.OpenFileAsTextRequested -= OnOpenFileAsTextRequested;
            _boundVm.OpenFileAsArchiveRequested -= OnOpenFileAsArchiveRequested;
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
        }

        _boundVm = DataContext as FileManagerViewModel;
        if (_boundVm != null)
        {
            _boundVm.SelectionSyncRequested += SyncVmChecksToListBox;
            _boundVm.OpenFileAsTextRequested += OnOpenFileAsTextRequested;
            _boundVm.OpenFileAsArchiveRequested += OnOpenFileAsArchiveRequested;
            _boundVm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileManagerViewModel.IsRenameDialogOpen) && _boundVm?.IsRenameDialogOpen == true)
        {
            RenameTextBox?.Focus();
            RenameTextBox?.SelectAll();
        }
    }

    internal static void ShowCenteredDetached(Window win, Window? referenceWindow)
    {
        if (referenceWindow != null && referenceWindow.Bounds.Width > 0 && referenceWindow.Bounds.Height > 0)
        {
            var scale = referenceWindow.RenderScaling;
            int rw = (int)Math.Round(referenceWindow.Bounds.Width * scale);
            int rh = (int)Math.Round(referenceWindow.Bounds.Height * scale);
            int ww = (int)Math.Round(win.Width * scale);
            int wh = (int)Math.Round(win.Height * scale);
            int x = referenceWindow.Position.X + Math.Max(0, (rw - ww) / 2);
            int y = referenceWindow.Position.Y + Math.Max(0, (rh - wh) / 2);
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Position = new PixelPoint(x, y);
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        // Open as an independent top-level window (no WM_TRANSIENT_FOR) after ContextMenu
        // teardown completes, preventing WSLg/X11 focus-steal hide-and-reappear flicker.
        win.Show();
        win.Activate();
    }

    private async void OnOpenFileAsTextRequested(string filePath)
    {
        var fileManager = _boundVm;
        var project = fileManager?.ActiveProjectPath;
        FileListBox.ContextMenu?.Close();
        await Task.Delay(35);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner == null) return;
            SecondaryWindows.OpenEditor(owner, filePath, null,
                () => new TextEditorViewModel(filePath, onSaved: () => fileManager?.NotifyExternalModification(project)));
        });
    }

    private async void OnOpenFileAsArchiveRequested(string filePath)
    {
        var fileManager = _boundVm;
        var project = fileManager?.ActiveProjectPath;
        FileListBox.ContextMenu?.Close();
        await Task.Delay(35);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner == null) return;
            var vm = new ArchivePreviewViewModel(filePath, onFileSystemChanged: () => fileManager?.NotifyExternalModification(project));
            var win = new ArchivePreviewWindow { DataContext = vm };
            ShowCenteredDetached(win, owner);
        });
    }

    private void OnFileListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_boundVm == null) return;
        if (!e.GetCurrentPoint(FileListBox).Properties.IsRightButtonPressed)
            return;

        if (e.Source is Visual v)
        {
            var itemContainer = v.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (itemContainer?.DataContext is FileEntry fe)
            {
                _boundVm.SelectedEntry = fe;
                if (!fe.IsSelected)
                {
                    foreach (var entry in _boundVm.Entries)
                        entry.IsSelected = ReferenceEquals(entry, fe);
                    _boundVm.UpdateSelectionStats();
                    SyncVmChecksToListBox();
                }
            }
        }
    }

    private void SyncVmChecksToListBox()
    {
        if (_syncingSelection || _boundVm == null || FileListBox.SelectedItems == null) return;
        _syncingSelection = true;
        try
        {
            FileListBox.SelectedItems.Clear();
            foreach (var entry in _boundVm.Entries)
            {
                if (entry.IsSelected)
                    FileListBox.SelectedItems.Add(entry);
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void OnFileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _boundVm == null) return;
        _syncingSelection = true;
        try
        {
            foreach (var item in e.RemovedItems)
            {
                if (item is FileEntry fe) fe.IsSelected = false;
            }
            foreach (var item in e.AddedItems)
            {
                if (item is FileEntry fe) fe.IsSelected = true;
            }
            _boundVm.UpdateSelectionStats();
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void OnRowCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        SyncVmChecksToListBox();
        _boundVm?.UpdateSelectionStats();
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is FileManagerViewModel vm)
        {
            vm.OpenEntry(vm.SelectedEntry);
        }
    }

    private void OnFileListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boundVm == null) return;
        if (e.Key == Key.F2 && _boundVm.HasSingleTarget)
        {
            _boundVm.OpenRenameDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boundVm == null) return;
        if (e.Key == Key.Enter)
        {
            _boundVm.ExecuteSearchCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _boundVm.IsSearchActive)
        {
            _boundVm.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRenameBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boundVm == null) return;
        if (e.Key == Key.Enter)
        {
            _boundVm.ConfirmRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _boundVm.CancelRenameDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void OnImportFilesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FileManagerViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择导入文件",
            AllowMultiple = true
        });

        if (files.Count > 0)
        {
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToList();
            if (paths.Count > 0)
                vm.ImportFiles(paths);
        }
    }
}
