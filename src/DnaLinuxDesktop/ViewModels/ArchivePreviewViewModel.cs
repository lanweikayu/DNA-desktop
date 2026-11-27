using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public partial class ArchivePreviewViewModel : ObservableObject
{
    private readonly Action? _onFileSystemChanged;

    public ArchiveDocument? Document { get; private set; }
    public ObservableCollection<ArchiveEntryItem> VisibleEntries { get; } = new();

    [ObservableProperty] private string _archiveName = string.Empty;
    [ObservableProperty] private string _archivePath = string.Empty;
    [ObservableProperty] private string _formatLabel = string.Empty;
    [ObservableProperty] private string _summaryText = string.Empty;
    [ObservableProperty] private string _currentInternalDir = string.Empty;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private ArchiveEntryItem? _selectedEntry;
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private string _loadError = string.Empty;

    public string WindowTitle => $"{ArchiveName} - 压缩包预览";
    public string InternalPathDisplay => string.IsNullOrEmpty(CurrentInternalDir) ? "/" : "/" + CurrentInternalDir;
    public bool CanGoUp => !string.IsNullOrEmpty(CurrentInternalDir) && string.IsNullOrWhiteSpace(SearchQuery);
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);

    public event Action<ArchiveDocument, string>? OpenEntryAsTextRequested;

    public ArchivePreviewViewModel(string archivePath, Action? onFileSystemChanged = null)
    {
        _onFileSystemChanged = onFileSystemChanged;
        ArchivePath = archivePath;
        ArchiveName = Path.GetFileName(archivePath);
        ReloadArchive();
    }

    public void ReloadArchive()
    {
        LoadError = string.Empty;
        StatusNotice = string.Empty;
        try
        {
            Document = ArchivePreviewService.Instance.LoadArchive(ArchivePath);
            FormatLabel = Document.FormatLabel;
            SummaryText = $"{Document.FileCount} 个文件 · 压缩后 {ArchivePreviewService.FormatBytes(Document.TotalCompressedBytes)} / 原始 {ArchivePreviewService.FormatBytes(Document.TotalUncompressedBytes)}";
            RefreshVisibleEntries();
        }
        catch (Exception ex)
        {
            Document = null;
            LoadError = ex.Message;
            VisibleEntries.Clear();
        }
        OnPropertyChanged(nameof(HasLoadError));
    }

    partial void OnCurrentInternalDirChanged(string value)
    {
        OnPropertyChanged(nameof(InternalPathDisplay));
        OnPropertyChanged(nameof(CanGoUp));
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(CanGoUp));
        RefreshVisibleEntries();
    }

    private void RefreshVisibleEntries()
    {
        VisibleEntries.Clear();
        if (Document == null) return;

        var list = string.IsNullOrWhiteSpace(SearchQuery)
            ? ArchivePreviewService.Instance.GetChildren(Document, CurrentInternalDir)
            : ArchivePreviewService.Instance.SearchEntries(Document, SearchQuery);

        foreach (var item in list)
        {
            item.IsSelected = false;
            VisibleEntries.Add(item);
        }
    }

    [RelayCommand]
    private void GoToRoot()
    {
        SearchQuery = string.Empty;
        CurrentInternalDir = string.Empty;
        RefreshVisibleEntries();
    }

    [RelayCommand]
    private void GoUp()
    {
        if (string.IsNullOrEmpty(CurrentInternalDir)) return;
        var idx = CurrentInternalDir.LastIndexOf('/');
        CurrentInternalDir = idx >= 0 ? CurrentInternalDir[..idx] : string.Empty;
        RefreshVisibleEntries();
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in VisibleEntries) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in VisibleEntries) item.IsSelected = false;
    }

    public void OpenItem(ArchiveEntryItem? item)
    {
        if (item == null || Document == null) return;
        if (item.IsDirectory)
        {
            SearchQuery = string.Empty;
            CurrentInternalDir = item.FullPath;
            RefreshVisibleEntries();
        }
        else
        {
            OpenEntryAsTextRequested?.Invoke(Document, item.FullPath);
        }
    }

    [RelayCommand]
    private void OpenSelectedAsText()
    {
        if (Document == null) return;
        var target = VisibleEntries.FirstOrDefault(e => e.IsSelected && !e.IsDirectory)
            ?? (SelectedEntry is { IsDirectory: false } ? SelectedEntry : null);
        if (target == null)
        {
            StatusNotice = "请先选择一个文件条目";
            return;
        }
        OpenEntryAsTextRequested?.Invoke(Document, target.FullPath);
    }

    [RelayCommand]
    private void ExtractSelected()
    {
        if (Document == null) return;
        var chosen = VisibleEntries.Where(e => e.IsSelected).Select(e => e.FullPath).ToList();
        if (chosen.Count == 0 && SelectedEntry != null)
            chosen.Add(SelectedEntry.FullPath);
        if (chosen.Count == 0)
        {
            StatusNotice = "请先勾选或选中要提取的文件/目录";
            return;
        }

        try
        {
            var parentDir = Path.GetDirectoryName(ArchivePath) ?? FileManagerService.Instance.RootDir;
            int cnt = ArchivePreviewService.Instance.ExtractEntries(Document, chosen, parentDir);
            StatusNotice = $"已提取 {cnt} 个文件到当前目录";
            _onFileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusNotice = $"提取失败: {ex.Message}";
            TerminalLogService.Instance.Error($"[压缩包] 提取失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ExtractAll()
    {
        if (Document == null) return;
        try
        {
            var parentDir = Path.GetDirectoryName(ArchivePath) ?? FileManagerService.Instance.RootDir;
            var stem = Path.GetFileNameWithoutExtension(ArchivePath);
            if (string.IsNullOrWhiteSpace(stem)) stem = ArchiveName;
            var targetDir = Path.Combine(parentDir, $"{stem}_extracted");
            int cnt = ArchivePreviewService.Instance.ExtractEntries(Document, null, targetDir);
            StatusNotice = $"已全部解压 {cnt} 个文件到 {Path.GetFileName(targetDir)}/";
            _onFileSystemChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusNotice = $"全部解压失败: {ex.Message}";
            TerminalLogService.Instance.Error($"[压缩包] 全部解压失败: {ex.Message}");
        }
    }
}
