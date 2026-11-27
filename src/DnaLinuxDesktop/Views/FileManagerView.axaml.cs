using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm != null)
            _boundVm.SelectionSyncRequested -= SyncVmChecksToListBox;

        _boundVm = DataContext as FileManagerViewModel;
        if (_boundVm != null)
            _boundVm.SelectionSyncRequested += SyncVmChecksToListBox;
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
