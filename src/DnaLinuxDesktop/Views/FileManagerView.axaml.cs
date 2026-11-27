using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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

    private void OnOpenFileAsTextRequested(string filePath)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var vm = new TextEditorViewModel(filePath, onSaved: () => _boundVm?.NotifyExternalModification());
        var win = new TextEditorWindow { DataContext = vm };
        if (owner != null) win.Show(owner);
        else win.Show();
    }

    private void OnOpenFileAsArchiveRequested(string filePath)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var vm = new ArchivePreviewViewModel(filePath, onFileSystemChanged: () => _boundVm?.NotifyExternalModification());
        var win = new ArchivePreviewWindow { DataContext = vm };
        if (owner != null) win.Show(owner);
        else win.Show();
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
