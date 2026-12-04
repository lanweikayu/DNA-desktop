using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public partial class TextEditorViewModel : ObservableObject
{
    private const long MaxTextBytes = 10 * 1024 * 1024; // 10 MB guard

    private readonly string? _diskFilePath;
    private readonly ArchiveDocument? _archiveDoc;
    private readonly string? _archiveEntryPath;
    private readonly Action? _onSavedCallback;

    // Store only the changed span, not a full document for every keystroke.
    private sealed record Edit(int Start, string Removed, string Inserted);
    private readonly List<Edit> _history = new();
    private int _position;
    private bool _navigating;
    private string _openedSnapshot = string.Empty;
    private string _savedSnapshot = string.Empty;
    private bool _hasUtf8Bom;
    private bool _useCrLf;
    private bool _savedCrLf, _openedCrLf;
    private bool _suppressDirty;
    private bool _backupCreatedThisSession;
    private List<int> _matchOffsets = new();

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _sourceLocation = string.Empty;
    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isReadOnly;
    [ObservableProperty] private bool _hasBinaryWarning;
    [ObservableProperty] private string _loadError = string.Empty;
    [ObservableProperty] private bool _isFindBarVisible = true;
    [ObservableProperty] private bool _wordWrap = true;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _replaceText = string.Empty;
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private int _currentMatchIndex = -1;
    [ObservableProperty] private string _matchSummary = string.Empty;
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private string _caretInfo = "行 1, 列 1";
    [ObservableProperty] private string _lineEndingDisplay = "LF";
    [ObservableProperty] private string _statsDisplay = "1 行 · 0 字符";
    [ObservableProperty] private bool _isUnsavedConfirmOpen;

    public string WindowTitle => IsDirty ? $"* {DisplayName} - 文本编辑器" : $"{DisplayName} - 文本编辑器";
    public bool CanSave => !IsReadOnly && string.IsNullOrEmpty(LoadError);
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);

    public event Action<int, int>? SelectionRequested;

    public TextEditorViewModel(string diskFilePath, Action? onSaved = null)
    {
        _diskFilePath = diskFilePath;
        _onSavedCallback = onSaved;
        DisplayName = Path.GetFileName(diskFilePath);
        SourceLocation = diskFilePath;
        LoadFromDisk(diskFilePath);
    }

    public TextEditorViewModel(ArchiveDocument archiveDoc, string entryFullPath, Action? onSaved = null)
    {
        _archiveDoc = archiveDoc;
        _archiveEntryPath = entryFullPath;
        _onSavedCallback = onSaved;
        DisplayName = $"{Path.GetFileName(entryFullPath)} ({Path.GetFileName(archiveDoc.ArchivePath)})";
        SourceLocation = $"{Path.GetFileName(archiveDoc.ArchivePath)} :: {entryFullPath}";
        IsReadOnly = !archiveDoc.IsWritable;
        LoadFromArchive(archiveDoc, entryFullPath);
    }

    private void LoadFromDisk(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
            {
                LoadError = $"文件不存在: {path}";
                return;
            }
            if (fi.Length > MaxTextBytes)
            {
                LoadError = $"文件体积较大 ({ArchivePreviewService.FormatBytes(fi.Length)})，超过内置编辑器 10 MB 文本上限";
                return;
            }
            var raw = File.ReadAllBytes(path);
            IsReadOnly = !FileManagerService.CanWriteContents(path);
            DecodeBytes(raw);
        }
        catch (Exception ex)
        {
            LoadError = $"读取文件失败: {ex.Message}";
        }
        OnPropertyChanged(nameof(HasLoadError));
        OnPropertyChanged(nameof(CanSave));
    }

    private void LoadFromArchive(ArchiveDocument doc, string entryPath)
    {
        try
        {
            var raw = ArchivePreviewService.Instance.ReadEntryBytes(doc, entryPath, MaxTextBytes);
            DecodeBytes(raw);
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
        }
        OnPropertyChanged(nameof(HasLoadError));
        OnPropertyChanged(nameof(CanSave));
    }

    private void DecodeBytes(byte[] raw)
    {
        _hasUtf8Bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        int offset = _hasUtf8Bom ? 3 : 0;
        HasBinaryWarning = raw.Skip(offset).Take(8192).Any(b => b == 0);

        var text = Encoding.UTF8.GetString(raw, offset, raw.Length - offset);
        if (HasBinaryWarning)
            text = text.Replace('\0', '\uFFFD');

        _useCrLf = _savedCrLf = _openedCrLf = text.Contains("\r\n", StringComparison.Ordinal);
        LineEndingDisplay = _useCrLf ? "CRLF" : "LF";
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

        _suppressDirty = true;
        _openedSnapshot = _savedSnapshot = normalized;
        Content = normalized;
        IsDirty = false;
        _suppressDirty = false;
        UpdateStats();
        OnPropertyChanged(nameof(WindowTitle));
    }

    partial void OnContentChanged(string? oldValue, string newValue)
    {
        if (!_suppressDirty)
        {
            if (!_navigating)
            {
                oldValue ??= string.Empty;
                int start = 0, oldEnd = oldValue.Length, newEnd = newValue.Length;
                while (start < oldEnd && start < newEnd && oldValue[start] == newValue[start]) start++;
                while (oldEnd > start && newEnd > start && oldValue[oldEnd - 1] == newValue[newEnd - 1])
                { oldEnd--; newEnd--; }
                _history.RemoveRange(_position, _history.Count - _position);
                _history.Add(new Edit(start, oldValue[start..oldEnd], newValue[start..newEnd]));
                _position++;
            }
            IsDirty = newValue != _savedSnapshot || _useCrLf != _savedCrLf;
            RefreshHistoryCommands();
            OnPropertyChanged(nameof(WindowTitle));
        }
        UpdateStats();
        RecomputeMatches(selectCurrent: false);
    }

    partial void OnSearchTextChanged(string value)
    {
        CurrentMatchIndex = -1;
        RecomputeMatches(selectCurrent: true);
    }

    partial void OnMatchCaseChanged(bool value)
    {
        CurrentMatchIndex = -1;
        RecomputeMatches(selectCurrent: true);
    }

    public void UpdateCaretInfo(int caretIndex)
    {
        var txt = Content ?? string.Empty;
        caretIndex = Math.Clamp(caretIndex, 0, txt.Length);
        int line = 1;
        int lastNl = -1;
        for (int i = 0; i < caretIndex; i++)
        {
            if (txt[i] == '\n')
            {
                line++;
                lastNl = i;
            }
        }
        int col = caretIndex - lastNl;
        CaretInfo = $"行 {line}, 列 {col}";
    }

    private void UpdateStats()
    {
        var txt = Content ?? string.Empty;
        int lines = 1;
        for (int i = 0; i < txt.Length; i++)
        {
            if (txt[i] == '\n') lines++;
        }
        StatsDisplay = $"{lines} 行 · {txt.Length} 字符";
    }

    public void RecomputeMatches(bool selectCurrent)
    {
        _matchOffsets.Clear();
        if (string.IsNullOrEmpty(SearchText) || string.IsNullOrEmpty(Content))
        {
            CurrentMatchIndex = -1;
            MatchSummary = string.Empty;
            return;
        }

        var comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int pos = 0;
        while (pos <= Content.Length - SearchText.Length)
        {
            int idx = Content.IndexOf(SearchText, pos, comparison);
            if (idx < 0) break;
            _matchOffsets.Add(idx);
            pos = idx + Math.Max(1, SearchText.Length);
        }

        if (_matchOffsets.Count == 0)
        {
            CurrentMatchIndex = -1;
            MatchSummary = "无匹配";
            return;
        }

        if (selectCurrent)
        {
            CurrentMatchIndex = 0;
            MatchSummary = $"第 1 / {_matchOffsets.Count} 处";
            SelectionRequested?.Invoke(_matchOffsets[0], SearchText.Length);
        }
        else
        {
            if (CurrentMatchIndex >= _matchOffsets.Count)
                CurrentMatchIndex = _matchOffsets.Count - 1;
            MatchSummary = CurrentMatchIndex >= 0
                ? $"第 {CurrentMatchIndex + 1} / {_matchOffsets.Count} 处"
                : $"共 {_matchOffsets.Count} 处";
        }
    }

    [RelayCommand]
    public void ToggleFindBar() => IsFindBarVisible = !IsFindBarVisible;

    [RelayCommand]
    public void ToggleLineEnding()
    {
        if (!CanSave) return;
        _useCrLf = !_useCrLf;
        LineEndingDisplay = _useCrLf ? "CRLF" : "LF";
        IsDirty = Content != _savedSnapshot || _useCrLf != _savedCrLf;
        OnPropertyChanged(nameof(WindowTitle));
        RefreshHistoryCommands();
        StatusNotice = $"换行符已切换为 {LineEndingDisplay}";
    }

    [RelayCommand]
    public void FindNext()
    {
        if (string.IsNullOrEmpty(SearchText))
        {
            StatusNotice = "请先输入查找内容";
            return;
        }
        if (_matchOffsets.Count == 0)
        {
            RecomputeMatches(selectCurrent: true);
            return;
        }
        CurrentMatchIndex = (CurrentMatchIndex + 1) % _matchOffsets.Count;
        MatchSummary = $"第 {CurrentMatchIndex + 1} / {_matchOffsets.Count} 处";
        SelectionRequested?.Invoke(_matchOffsets[CurrentMatchIndex], SearchText.Length);
    }

    [RelayCommand]
    public void FindPrevious()
    {
        if (string.IsNullOrEmpty(SearchText))
        {
            StatusNotice = "请先输入查找内容";
            return;
        }
        if (_matchOffsets.Count == 0)
        {
            RecomputeMatches(selectCurrent: true);
            return;
        }
        CurrentMatchIndex = CurrentMatchIndex <= 0 ? _matchOffsets.Count - 1 : CurrentMatchIndex - 1;
        MatchSummary = $"第 {CurrentMatchIndex + 1} / {_matchOffsets.Count} 处";
        SelectionRequested?.Invoke(_matchOffsets[CurrentMatchIndex], SearchText.Length);
    }

    private bool CanGoBack() => CanSave && _position > 0;
    private bool CanGoForward() => CanSave && _position < _history.Count;
    private bool CanRestoreOpened() => CanSave && (Content != _openedSnapshot || _useCrLf != _openedCrLf);
    private bool CanRestoreSaved() => CanSave && IsDirty;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void HistoryBack() => Navigate(forward: false);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void HistoryForward() => Navigate(forward: true);

    private void Navigate(bool forward)
    {
        if (!(forward ? CanGoForward() : CanGoBack())) return;
        var edit = _history[forward ? _position++ : --_position];
        var remove = forward ? edit.Removed : edit.Inserted;
        var insert = forward ? edit.Inserted : edit.Removed;
        _navigating = true;
        try { Content = Content.Remove(edit.Start, remove.Length).Insert(edit.Start, insert); }
        finally { _navigating = false; }
        SelectionRequested?.Invoke(edit.Start + insert.Length, 0);
    }

    [RelayCommand(CanExecute = nameof(CanRestoreOpened))]
    private void RestoreOpened()
    {
        if (!CanRestoreOpened()) return;
        if (_useCrLf != _openedCrLf) ToggleLineEnding();
        Content = _openedSnapshot;
    }

    [RelayCommand(CanExecute = nameof(CanRestoreSaved))]
    private void RestoreSaved()
    {
        if (!CanRestoreSaved()) return;
        if (_useCrLf != _savedCrLf) ToggleLineEnding();
        Content = _savedSnapshot;
    }

    private void RefreshHistoryCommands()
    {
        HistoryBackCommand.NotifyCanExecuteChanged();
        HistoryForwardCommand.NotifyCanExecuteChanged();
        RestoreOpenedCommand.NotifyCanExecuteChanged();
        RestoreSavedCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsReadOnlyChanged(bool value) => RefreshHistoryCommands();

    [RelayCommand]
    public void ReplaceCurrent()
    {
        if (IsReadOnly)
        {
            StatusNotice = "当前文件为只读模式";
            return;
        }
        if (string.IsNullOrEmpty(SearchText))
        {
            StatusNotice = "请先输入查找内容";
            return;
        }
        if (_matchOffsets.Count == 0)
        {
            RecomputeMatches(selectCurrent: false);
            if (_matchOffsets.Count == 0)
            {
                StatusNotice = "未找到匹配文本";
                return;
            }
        }
        if (CurrentMatchIndex < 0 || CurrentMatchIndex >= _matchOffsets.Count)
            CurrentMatchIndex = 0;

        int start = _matchOffsets[CurrentMatchIndex];
        var repl = ReplaceText ?? string.Empty;
        Content = Content.Remove(start, SearchText.Length).Insert(start, repl);
        StatusNotice = "已替换 1 处";

        RecomputeMatches(selectCurrent: false);
        if (_matchOffsets.Count > 0)
        {
            int nextIdx = _matchOffsets.FindIndex(o => o >= start + repl.Length);
            if (nextIdx < 0) nextIdx = 0;
            CurrentMatchIndex = nextIdx;
            MatchSummary = $"第 {CurrentMatchIndex + 1} / {_matchOffsets.Count} 处";
            SelectionRequested?.Invoke(_matchOffsets[CurrentMatchIndex], SearchText.Length);
        }
    }

    [RelayCommand]
    public void ReplaceAll()
    {
        if (IsReadOnly)
        {
            StatusNotice = "当前文件为只读模式";
            return;
        }
        if (string.IsNullOrEmpty(SearchText))
        {
            StatusNotice = "请先输入查找内容";
            return;
        }

        var comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var repl = ReplaceText ?? string.Empty;
        var sb = new StringBuilder(Content.Length);
        int pos = 0;
        int count = 0;

        while (pos < Content.Length)
        {
            int idx = Content.IndexOf(SearchText, pos, comparison);
            if (idx < 0)
            {
                sb.Append(Content, pos, Content.Length - pos);
                break;
            }
            sb.Append(Content, pos, idx - pos);
            sb.Append(repl);
            pos = idx + SearchText.Length;
            count++;
        }

        if (count == 0)
        {
            StatusNotice = "未找到匹配文本";
            return;
        }

        Content = sb.ToString();
        StatusNotice = $"已全部替换 {count} 处";
    }

    [RelayCommand]
    public void Save() => SaveDocument();

    public bool SaveDocument()
    {
        if (!CanSave)
        {
            StatusNotice = IsReadOnly ? "当前文件为只读模式" : "无法保存";
            return false;
        }

        try
        {
            var normalized = (Content ?? string.Empty).Replace("\r\n", "\n");
            var outputText = _useCrLf ? normalized.Replace("\n", "\r\n") : normalized;
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: _hasUtf8Bom);
            var bytes = utf8.GetBytes(outputText);
            if (_hasUtf8Bom) bytes = [.. utf8.GetPreamble(), .. bytes];

            string? createdBackupName = null;
            if (!string.IsNullOrEmpty(_diskFilePath))
            {
                if (IsDirty
                    && SettingsService.Instance.Current.CreateTextBackup
                    && !_backupCreatedThisSession
                    && File.Exists(_diskFilePath)
                    && !_diskFilePath.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                {
                    var bakPath = _diskFilePath + ".bak";
                    File.Copy(_diskFilePath, bakPath, overwrite: true);
                    _backupCreatedThisSession = true;
                    createdBackupName = Path.GetFileName(bakPath);
                    TerminalLogService.Instance.Info($"[文本编辑] 已生成备份: {bakPath}");
                }

                File.WriteAllBytes(_diskFilePath, bytes);
                TerminalLogService.Instance.Success($"[文本编辑] 已保存: {_diskFilePath}");
            }
            else if (_archiveDoc != null && !string.IsNullOrEmpty(_archiveEntryPath))
            {
                ArchivePreviewService.Instance.SaveEntryBytes(_archiveDoc, _archiveEntryPath, bytes);
            }

            _savedSnapshot = normalized;
            _savedCrLf = _useCrLf;
            IsDirty = false;
            RefreshHistoryCommands();
            OnPropertyChanged(nameof(WindowTitle));
            StatusNotice = createdBackupName != null
                ? $"已保存并生成 {createdBackupName} ({DateTime.Now:HH:mm:ss})"
                : $"已保存 ({DateTime.Now:HH:mm:ss})";
            _onSavedCallback?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            StatusNotice = $"保存失败: {ex.Message}";
            TerminalLogService.Instance.Error($"[文本编辑] 保存失败: {ex.Message}");
            return false;
        }
    }
}
