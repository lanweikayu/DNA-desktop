using System.Collections.ObjectModel;
using System.ComponentModel;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeBreadcrumb))]
    [NotifyPropertyChangedFor(nameof(CanGoUp))]
    private string _currentPath = AppPaths.ProjectsRootDir;

    [ObservableProperty]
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

    // Inline popups
    [ObservableProperty] private bool _isSymlinkDialogOpen;
    [ObservableProperty] private string _symlinkLinkName = string.Empty;
    [ObservableProperty] private string _symlinkTargetPath = string.Empty;

    [ObservableProperty] private bool _isNewFolderDialogOpen;
    [ObservableProperty] private string _newFolderName = string.Empty;

    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool CanGoUp => !Path.GetFullPath(CurrentPath).TrimEnd('/')
        .Equals(FileManagerService.Instance.RootDir.TrimEnd('/'), StringComparison.Ordinal);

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
        CurrentPath = FileManagerService.Instance.ClampToRoot(path);
        Refresh();
    }

    [RelayCommand]
    public void Refresh()
    {
        StatusMessage = string.Empty;
        try
        {
            foreach (var old in Entries)
                old.PropertyChanged -= OnEntryPropertyChanged;

            var list = FileManagerService.Instance.ListEntries(CurrentPath);
            Entries.Clear();
            foreach (var item in list)
            {
                item.PropertyChanged += OnEntryPropertyChanged;
                Entries.Add(item);
            }
            UpdateSelectionStats();
            OnPropertyChanged(nameof(SelectionSummary));
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"读取目录失败: {ex.Message}");
        }
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileEntry.IsSelected))
        {
            UpdateSelectionStats();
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
            NavigateTo(entry.FullPath);
    }

    public List<FileEntry> GetTargetedEntries()
    {
        var checkedItems = Entries.Where(e => e.IsSelected).ToList();
        if (checkedItems.Count > 0) return checkedItems;
        if (SelectedEntry != null) return new List<FileEntry> { SelectedEntry };
        return new List<FileEntry>();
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
        try
        {
            if (_clipboardIsCut)
            {
                FileManagerService.Instance.MoveEntries(_clipboardPaths, CurrentPath);
                _clipboardPaths.Clear();
                HasClipboard = false;
                ClipboardBanner = string.Empty;
            }
            else
            {
                FileManagerService.Instance.CopyEntries(_clipboardPaths, CurrentPath);
            }
            Refresh();
            FileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            TerminalLogService.Instance.Error($"粘贴失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ClearClipboard()
    {
        _clipboardPaths.Clear();
        HasClipboard = false;
        ClipboardBanner = string.Empty;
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
