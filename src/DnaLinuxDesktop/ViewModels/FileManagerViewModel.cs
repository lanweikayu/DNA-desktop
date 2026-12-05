using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Models;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public partial class FileManagerViewModel : ObservableObject
{
    public LocalizationService L => LocalizationService.Instance;

    public ObservableCollection<FileEntry> Entries { get; } = new();

    private string _activeProjectPath = AppPaths.ProjectsRootDir;
    private List<string> _clipboardPaths = new();
    private bool _clipboardIsCut;
    private bool _suppressMasterCheckbox;
    private CancellationTokenSource? _searchCts;
    private string _renameTargetPath = string.Empty;
    private readonly Queue<string> _pendingPasteQueue = new();
    private bool _pendingPasteIsCut;
    private string _pendingPasteTargetDir = string.Empty;
    private FileConflictAction? _pasteApplyToAllAction;
    private string? _currentConflictSourcePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeBreadcrumb))]
    [NotifyPropertyChangedFor(nameof(CanGoUp))]
    private string _currentPath = AppPaths.ProjectsRootDir;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenSelectedAsFile))]
    [NotifyPropertyChangedFor(nameof(CanOpenSelectedDirectory))]
    [NotifyPropertyChangedFor(nameof(HasSingleTarget))]
    private FileEntry? _selectedEntry;

    [ObservableProperty]
    private bool _isAllSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionSummary))]
    private int _selectedCount;

    [ObservableProperty]
    private string _clipboardBanner = string.Empty;

    [ObservableProperty]
    private bool _hasClipboard;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // Search state
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _searchRecursive = true;
    [ObservableProperty] private bool _isSearchActive;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _searchSummary = string.Empty;

    // Inline popups
    [ObservableProperty] private bool _isSymlinkDialogOpen;
    [ObservableProperty] private string _symlinkLinkName = string.Empty;
    [ObservableProperty] private string _symlinkTargetPath = string.Empty;

    [ObservableProperty] private bool _isNewFolderDialogOpen;
    [ObservableProperty] private string _newFolderName = string.Empty;

    [ObservableProperty] private bool _isRenameDialogOpen;
    [ObservableProperty] private string _renameNewName = string.Empty;

    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    [ObservableProperty] private bool _isConflictDialogOpen;
    [ObservableProperty] private string _conflictMessage = string.Empty;
    [ObservableProperty] private bool _conflictApplyToAll;

    public bool CanGoUp => !Path.GetFullPath(CurrentPath).TrimEnd('/')
        .Equals(FileManagerService.Instance.RootDir.TrimEnd('/'), StringComparison.Ordinal);

    public bool CanOpenSelectedAsFile => GetPrimaryEntry() is { IsDirectory: false };
    public bool CanOpenSelectedDirectory => GetPrimaryEntry() is { IsDirectory: true };
    public bool HasSingleTarget => GetPrimaryEntry() != null;

    public string SelectionSummary => SelectedCount > 0
        ? $"已选 {SelectedCount} / 共 {Entries.Count} 项"
        : $"共 {Entries.Count} 项";

    public string RelativeBreadcrumb
    {
        get
        {
            var root = FileManagerService.Instance.RootDir.TrimEnd('/');
            var cur = Path.GetFullPath(CurrentPath).TrimEnd('/');
            if (cur.Equals(root, StringComparison.Ordinal))
                return "/DNA";
            if (cur.StartsWith(root + "/", StringComparison.Ordinal))
                return "/DNA/" + cur[(root.Length + 1)..];
            return "/DNA";
        }
    }

    public event Action? FileSystemChanged;
    public event Action? SelectionSyncRequested;
    public event Action<string>? OpenFileAsTextRequested;
    public event Action<string>? OpenFileAsArchiveRequested;

    partial void OnIsAllSelectedChanged(bool value)
    {
        if (_suppressMasterCheckbox) return;
        foreach (var e in Entries)
            e.IsSelected = value;
        UpdateSelectionStats();
        SelectionSyncRequested?.Invoke();
    }

    public void SetActiveProject(string projectPath)
    {
        _activeProjectPath = FileManagerService.Instance.ClampToRoot(projectPath);
        NavigateTo(_activeProjectPath);
    }

    public void NavigateTo(string path)
    {
        CancelOngoingSearch();
        IsSearchActive = false;
        SearchSummary = string.Empty;
        SearchQuery = string.Empty;
        CurrentPath = FileManagerService.Instance.ClampToRoot(path);
        Refresh();
    }

    private void CancelOngoingSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        IsSearching = false;
    }

    private void PopulateEntries(IEnumerable<FileEntry> list)
    {
        foreach (var old in Entries)
            old.PropertyChanged -= OnEntryPropertyChanged;

        Entries.Clear();
        foreach (var item in list)
        {
            item.PropertyChanged += OnEntryPropertyChanged;
            Entries.Add(item);
        }
        UpdateSelectionStats();
        OnPropertyChanged(nameof(SelectionSummary));
        NotifyTargetFlagsChanged();
    }

    private void NotifyTargetFlagsChanged()
    {
        OnPropertyChanged(nameof(CanOpenSelectedAsFile));
        OnPropertyChanged(nameof(CanOpenSelectedDirectory));
        OnPropertyChanged(nameof(HasSingleTarget));
    }

    [RelayCommand]
    public void Refresh()
    {
        StatusMessage = string.Empty;
        if (IsSearchActive && !string.IsNullOrWhiteSpace(SearchQuery))
        {
            _ = ExecuteSearchAsync();
            return;
        }
        try
        {
            var list = FileManagerService.Instance.ListEntries(CurrentPath);
            PopulateEntries(list);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"读取目录失败: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExecuteSearchAsync()
    {
        StatusMessage = string.Empty;
        var q = (SearchQuery ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q))
        {
            ClearSearch();
            return;
        }

        CancelOngoingSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;

        IsSearchActive = true;
        IsSearching = true;
        SearchSummary = $"正在搜索 \"{q}\"...";

        var baseDir = CurrentPath;
        var recursive = SearchRecursive;

        try
        {
            var (results, truncated) = await Task.Run(
                () => FileManagerService.Instance.SearchEntries(baseDir, q, recursive, ct),
                ct);

            if (ct.IsCancellationRequested) return;

            PopulateEntries(results);
            SearchSummary = truncated
                ? $"搜索 \"{q}\"：显示前 {results.Count} 项（结果已截断）"
                : $"搜索 \"{q}\"：找到 {results.Count} 项";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"搜索失败: {ex.Message}");
        }
        finally
        {
            if (_searchCts == cts)
                IsSearching = false;
        }
    }

    [RelayCommand]
    public void ClearSearch()
    {
        CancelOngoingSearch();
        SearchQuery = string.Empty;
        IsSearchActive = false;
        SearchSummary = string.Empty;
        Refresh();
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileEntry.IsSelected))
        {
            UpdateSelectionStats();
            NotifyTargetFlagsChanged();
        }
    }

    public void UpdateSelectionStats()
    {
        int cnt = Entries.Count(e => e.IsSelected);
        SelectedCount = cnt;
        _suppressMasterCheckbox = true;
        IsAllSelected = Entries.Count > 0 && cnt == Entries.Count;
        _suppressMasterCheckbox = false;
        OnPropertyChanged(nameof(SelectionSummary));
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var e in Entries) e.IsSelected = true;
        UpdateSelectionStats();
        SelectionSyncRequested?.Invoke();
    }

    [RelayCommand]
    private void InvertSelection()
    {
        foreach (var e in Entries) e.IsSelected = !e.IsSelected;
        UpdateSelectionStats();
        SelectionSyncRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var e in Entries) e.IsSelected = false;
        UpdateSelectionStats();
        SelectionSyncRequested?.Invoke();
    }

    [RelayCommand]
    private void GoToRoot() => NavigateTo(FileManagerService.Instance.RootDir);

    [RelayCommand]
    private void GoToProject() => NavigateTo(_activeProjectPath);

    [RelayCommand]
    private void GoUp()
    {
        if (!CanGoUp) return;
        var parent = Directory.GetParent(CurrentPath)?.FullName ?? FileManagerService.Instance.RootDir;
        NavigateTo(parent);
    }

    public void OpenEntry(FileEntry? entry)
    {
        if (entry == null) return;
        if (entry.IsDirectory)
        {
            NavigateTo(entry.FullPath);
            return;
        }

        // A leading dot alone marks a hidden filename, not an extension.
        var name = Path.GetFileName(entry.FullPath);
        var extension = name.LastIndexOf('.') > 0 ? Path.GetExtension(name) : string.Empty;
        switch (extension.ToLowerInvariant())
        {
            case "": case ".json": case ".prop": case ".txt": case ".xml": case ".cil":
                OpenFileAsTextRequested?.Invoke(entry.FullPath);
                break;
            case ".zip": case ".apk": case ".jar":
                OpenFileAsArchiveRequested?.Invoke(entry.FullPath);
                break;
        }
    }

    public FileEntry? GetPrimaryEntry()
    {
        if (SelectedEntry != null) return SelectedEntry;
        return Entries.FirstOrDefault(e => e.IsSelected);
    }

    public List<FileEntry> GetTargetedEntries()
    {
        var checkedItems = Entries.Where(e => e.IsSelected).ToList();
        if (checkedItems.Count > 0) return checkedItems;
        if (SelectedEntry != null) return new List<FileEntry> { SelectedEntry };
        return new List<FileEntry>();
    }

    [RelayCommand]
    private void OpenSelectedDirectory()
    {
        var target = GetPrimaryEntry();
        if (target is { IsDirectory: true })
            NavigateTo(target.FullPath);
    }

    [RelayCommand]
    private void LocateSelectedParent()
    {
        var target = GetPrimaryEntry();
        if (target == null) return;
        var parent = Path.GetDirectoryName(target.FullPath);
        if (!string.IsNullOrEmpty(parent))
            NavigateTo(parent);
    }

    [RelayCommand]
    private void OpenSelectedAsText()
    {
        StatusMessage = string.Empty;
        var target = GetPrimaryEntry();
        if (target == null)
        {
            StatusMessage = "请先选择一个文件";
            return;
        }
        if (target.IsDirectory)
        {
            StatusMessage = "不能以文本方式打开文件夹";
            return;
        }
        OpenFileAsTextRequested?.Invoke(target.FullPath);
    }

    [RelayCommand]
    private void OpenSelectedAsArchive()
    {
        StatusMessage = string.Empty;
        var target = GetPrimaryEntry();
        if (target == null)
        {
            StatusMessage = "请先选择一个文件";
            return;
        }
        if (target.IsDirectory)
        {
            StatusMessage = "不能以压缩包方式打开文件夹";
            return;
        }
        OpenFileAsArchiveRequested?.Invoke(target.FullPath);
    }

    internal string ActiveProjectPath => _activeProjectPath;

    public void NotifyExternalModification(string? project = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (project != null && project != _activeProjectPath) return;
            Refresh();
            FileSystemChanged?.Invoke();
        });
    }

    [RelayCommand]
    private void CopySelected()
    {
        var targets = GetTargetedEntries();
        if (targets.Count == 0)
        {
            StatusMessage = "请先选择条目";
            return;
        }
        _clipboardPaths = targets.Select(t => t.FullPath).ToList();
        _clipboardIsCut = false;
        HasClipboard = true;
        ClipboardBanner = $"复制 {_clipboardPaths.Count} 项";
    }

    [RelayCommand]
    private void MoveSelected()
    {
        var targets = GetTargetedEntries();
        if (targets.Count == 0)
        {
            StatusMessage = "请先选择条目";
            return;
        }
        _clipboardPaths = targets.Select(t => t.FullPath).ToList();
        _clipboardIsCut = true;
        HasClipboard = true;
        ClipboardBanner = $"移动 {_clipboardPaths.Count} 项";
    }

    [RelayCommand]
    private void PasteClipboard()
    {
        if (_clipboardPaths.Count == 0) return;
        StatusMessage = string.Empty;

        _pendingPasteQueue.Clear();
        foreach (var p in _clipboardPaths)
            _pendingPasteQueue.Enqueue(p);
        _pendingPasteIsCut = _clipboardIsCut;
        _pendingPasteTargetDir = CurrentPath;
        _pasteApplyToAllAction = null;
        _currentConflictSourcePath = null;
        ConflictApplyToAll = false;

        ProcessNextPendingPaste();
    }

    private void ProcessNextPendingPaste()
    {
        try
        {
            while (_pendingPasteQueue.Count > 0)
            {
                var src = _pendingPasteQueue.Peek();
                if (FileManagerService.Instance.HasPasteConflict(src, _pendingPasteTargetDir, _pendingPasteIsCut))
                {
                    if (_pasteApplyToAllAction.HasValue)
                    {
                        _pendingPasteQueue.Dequeue();
                        ExecuteSinglePaste(src, _pasteApplyToAllAction.Value);
                        continue;
                    }

                    _currentConflictSourcePath = _pendingPasteQueue.Dequeue();
                    var itemName = Path.GetFileName(_currentConflictSourcePath);
                    var actionWord = _pendingPasteIsCut ? "移动" : "复制";
                    ConflictMessage = $"目标目录中已存在同名项「{itemName}」，{actionWord}时要如何处理？";
                    ConflictApplyToAll = false;
                    IsConflictDialogOpen = true;
                    return;
                }

                _pendingPasteQueue.Dequeue();
                ExecuteSinglePaste(src, FileConflictAction.Overwrite);
            }

            FinishPendingPaste(completed: true);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"粘贴失败: {ex.Message}");
            FinishPendingPaste(completed: false);
        }
    }

    private void ExecuteSinglePaste(string src, FileConflictAction action)
    {
        if (_pendingPasteIsCut)
            FileManagerService.Instance.MoveSingleEntry(src, _pendingPasteTargetDir, action);
        else
            FileManagerService.Instance.CopySingleEntry(src, _pendingPasteTargetDir, action);
    }

    private void FinishPendingPaste(bool completed)
    {
        IsConflictDialogOpen = false;
        _currentConflictSourcePath = null;
        _pendingPasteQueue.Clear();
        _pasteApplyToAllAction = null;
        if (completed && _pendingPasteIsCut)
        {
            _clipboardPaths.Clear();
            HasClipboard = false;
            ClipboardBanner = string.Empty;
        }
        Refresh();
        FileSystemChanged?.Invoke();
    }

    private void ResolveConflict(FileConflictAction action)
    {
        IsConflictDialogOpen = false;
        if (ConflictApplyToAll)
            _pasteApplyToAllAction = action;

        var src = _currentConflictSourcePath;
        _currentConflictSourcePath = null;
        try
        {
            if (!string.IsNullOrEmpty(src))
                ExecuteSinglePaste(src, action);
            ProcessNextPendingPaste();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"粘贴失败: {ex.Message}");
            FinishPendingPaste(completed: false);
        }
    }

    [RelayCommand]
    private void ResolveConflictOverwrite() => ResolveConflict(FileConflictAction.Overwrite);

    [RelayCommand]
    private void ResolveConflictKeepBoth() => ResolveConflict(FileConflictAction.KeepBoth);

    [RelayCommand]
    private void ResolveConflictSkip() => ResolveConflict(FileConflictAction.Skip);

    [RelayCommand]
    private void CancelPendingPaste() => FinishPendingPaste(completed: false);

    [RelayCommand]
    private void ClearClipboard()
    {
        _clipboardPaths.Clear();
        HasClipboard = false;
        ClipboardBanner = string.Empty;
    }

    [RelayCommand]
    private void OpenRenameDialog()
    {
        StatusMessage = string.Empty;
        var target = GetPrimaryEntry();
        if (target == null)
        {
            StatusMessage = "请先选择要重命名的文件或文件夹";
            return;
        }
        _renameTargetPath = target.FullPath;
        RenameNewName = target.Name;
        IsRenameDialogOpen = true;
    }

    [RelayCommand]
    private void CancelRenameDialog() => IsRenameDialogOpen = false;

    [RelayCommand]
    private void ConfirmRename()
    {
        if (string.IsNullOrEmpty(_renameTargetPath))
        {
            IsRenameDialogOpen = false;
            return;
        }
        try
        {
            FileManagerService.Instance.RenameEntry(_renameTargetPath, RenameNewName);
            IsRenameDialogOpen = false;
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"重命名失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void PromptDelete()
    {
        var targets = GetTargetedEntries();
        if (targets.Count == 0)
        {
            StatusMessage = "请先选择条目";
            return;
        }
        DeleteConfirmText = targets.Count == 1
            ? $"确认删除 {targets[0].Name}？"
            : $"确认删除选中的 {targets.Count} 项？";
        IsDeleteConfirmOpen = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirmOpen = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        IsDeleteConfirmOpen = false;
        var targets = GetTargetedEntries();
        if (targets.Count == 0) return;
        try
        {
            FileManagerService.Instance.DeleteEntries(targets.Select(t => t.FullPath));
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"删除失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenSymlinkDialog()
    {
        StatusMessage = string.Empty;
        SymlinkLinkName = string.Empty;
        SymlinkTargetPath = GetTargetedEntries().FirstOrDefault()?.Name ?? string.Empty;
        IsSymlinkDialogOpen = true;
    }

    [RelayCommand]
    private void CancelSymlinkDialog() => IsSymlinkDialogOpen = false;

    [RelayCommand]
    private void ConfirmCreateSymlink()
    {
        try
        {
            FileManagerService.Instance.CreateSymlink(CurrentPath, SymlinkLinkName, SymlinkTargetPath);
            IsSymlinkDialogOpen = false;
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"创建软链接失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenNewFolderDialog()
    {
        StatusMessage = string.Empty;
        NewFolderName = string.Empty;
        IsNewFolderDialogOpen = true;
    }

    [RelayCommand]
    private void CancelNewFolderDialog() => IsNewFolderDialogOpen = false;

    [RelayCommand]
    private void ConfirmNewFolder()
    {
        try
        {
            FileManagerService.Instance.CreateDirectory(CurrentPath, NewFolderName);
            IsNewFolderDialogOpen = false;
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"创建目录失败: {ex.Message}");
        }
    }

    public void ImportFiles(IEnumerable<string> externalPaths)
    {
        try
        {
            FileManagerService.Instance.ImportExternalFiles(externalPaths, CurrentPath);
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"导入失败: {ex.Message}");
        }
    }
}
