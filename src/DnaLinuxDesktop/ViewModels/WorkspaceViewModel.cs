using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Models;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public enum WorkspaceActionKind
{
    None,
    RunPlugin,
    ExtractBin,
    ExtractBr,
    ExtractDat,
    ExtractImg,
    ExtractSuper,
    RepackBr,
    RepackDat,
    RepackImg,
    RepackSuper,
    ConvertImgSimg,
    ConvertImgDatBr,
    ConvertZstImg,
    MergeSparse
}

public partial class WorkspaceViewModel : ObservableObject
{
    private readonly Action _onBackToHome;
    private CancellationTokenSource? _refreshCts;

    public LocalizationService L => LocalizationService.Instance;
    public TerminalLogService Terminal => TerminalLogService.Instance;
    public FileManagerViewModel FileManager { get; } = new();

    [ObservableProperty] private string _projectName = string.Empty;
    [ObservableProperty] private string _projectPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedAction))]
    [NotifyPropertyChangedFor(nameof(IsRunPlugin))]
    [NotifyPropertyChangedFor(nameof(IsExtractBin))]
    [NotifyPropertyChangedFor(nameof(IsExtractBr))]
    [NotifyPropertyChangedFor(nameof(IsExtractDat))]
    [NotifyPropertyChangedFor(nameof(IsExtractImg))]
    [NotifyPropertyChangedFor(nameof(IsExtractSuper))]
    [NotifyPropertyChangedFor(nameof(IsRepackBr))]
    [NotifyPropertyChangedFor(nameof(IsRepackDat))]
    [NotifyPropertyChangedFor(nameof(IsRepackImg))]
    [NotifyPropertyChangedFor(nameof(IsRepackSuper))]
    [NotifyPropertyChangedFor(nameof(IsConvertImgSimg))]
    [NotifyPropertyChangedFor(nameof(IsConvertImgDatBr))]
    [NotifyPropertyChangedFor(nameof(IsConvertZstImg))]
    [NotifyPropertyChangedFor(nameof(IsMergeSparse))]
    [NotifyPropertyChangedFor(nameof(IsAnyRepackFs))]
    [NotifyPropertyChangedFor(nameof(ShowRepackFormatRawSparse))]
    [NotifyPropertyChangedFor(nameof(ShowRepackBrLevel))]
    [NotifyPropertyChangedFor(nameof(ActionHeaderTitle))]
    private WorkspaceActionKind _selectedAction = WorkspaceActionKind.None;

    public bool HasSelectedAction => SelectedAction != WorkspaceActionKind.None;
    public bool IsRunPlugin => SelectedAction == WorkspaceActionKind.RunPlugin;
    public bool IsExtractBin => SelectedAction == WorkspaceActionKind.ExtractBin;
    public bool IsExtractBr => SelectedAction == WorkspaceActionKind.ExtractBr;
    public bool IsExtractDat => SelectedAction == WorkspaceActionKind.ExtractDat;
    public bool IsExtractImg => SelectedAction == WorkspaceActionKind.ExtractImg;
    public bool IsExtractSuper => SelectedAction == WorkspaceActionKind.ExtractSuper;
    public bool IsRepackBr => SelectedAction == WorkspaceActionKind.RepackBr;
    public bool IsRepackDat => SelectedAction == WorkspaceActionKind.RepackDat;
    public bool IsRepackImg => SelectedAction == WorkspaceActionKind.RepackImg;
    public bool IsRepackSuper => SelectedAction == WorkspaceActionKind.RepackSuper;
    public bool IsConvertImgSimg => SelectedAction == WorkspaceActionKind.ConvertImgSimg;
    public bool IsConvertImgDatBr => SelectedAction == WorkspaceActionKind.ConvertImgDatBr;
    public bool IsConvertZstImg => SelectedAction == WorkspaceActionKind.ConvertZstImg;
    public bool IsMergeSparse => SelectedAction == WorkspaceActionKind.MergeSparse;

    public bool IsAnyRepackFs => SelectedAction is WorkspaceActionKind.RepackImg or WorkspaceActionKind.RepackDat or WorkspaceActionKind.RepackBr;
    public bool ShowRepackFormatRawSparse => SelectedAction == WorkspaceActionKind.RepackImg;
    public bool ShowRepackBrLevel => SelectedAction == WorkspaceActionKind.RepackBr;

    public string ActionHeaderTitle => SelectedAction switch
    {
        WorkspaceActionKind.RunPlugin => L["MenuRunPlugin"],
        WorkspaceActionKind.ExtractBin => L["MenuExtractBin"],
        WorkspaceActionKind.ExtractBr => L["MenuExtractBr"],
        WorkspaceActionKind.ExtractDat => L["MenuExtractDat"],
        WorkspaceActionKind.ExtractImg => L["MenuExtractImg"],
        WorkspaceActionKind.ExtractSuper => L["MenuExtractSuper"],
        WorkspaceActionKind.RepackBr => L["MenuRepackBr"],
        WorkspaceActionKind.RepackDat => L["MenuRepackDat"],
        WorkspaceActionKind.RepackImg => L["MenuRepackImg"],
        WorkspaceActionKind.RepackSuper => L["MenuRepackSuper"],
        WorkspaceActionKind.ConvertImgSimg => L["MenuImgSimg"],
        WorkspaceActionKind.ConvertImgDatBr => L["MenuImgDatBr"],
        WorkspaceActionKind.ConvertZstImg => L["MenuZstImg"],
        WorkspaceActionKind.MergeSparse => L["MenuMergeSparse"],
        _ => string.Empty
    };

    // Shared scanned item list for the active action
    public ObservableCollection<SelectableOption> TargetItems { get; } = new();
    [ObservableProperty] private bool _deleteSourceFiles;
    [ObservableProperty] private bool _autoExtractImgs;
    [ObservableProperty] private string _actionNotice = string.Empty;

    // ===== Run Plugin =====
    public ObservableCollection<PluginManifest> InstalledPlugins { get; } = new();
    public ObservableCollection<PluginParamInput> ActivePluginParams { get; } = new();

    [ObservableProperty]
    private PluginManifest? _selectedPlugin;

    partial void OnSelectedPluginChanged(PluginManifest? value)
    {
        ActivePluginParams.Clear();
        if (value == null) return;
        foreach (var p in value.Parameters)
            ActivePluginParams.Add(new PluginParamInput(p));
    }

    // ===== Extract Bin (Local / Cloud) =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBinCloudMode))]
    private bool _isBinLocalMode = true;

    public bool IsBinCloudMode
    {
        get => !IsBinLocalMode;
        set => IsBinLocalMode = !value;
    }

    [ObservableProperty] private string _binLocalPath = string.Empty;
    [ObservableProperty] private string _binCloudUrl = string.Empty;
    public ObservableCollection<SelectableOption> BinPartitions { get; } = new();

    private void ResetBinPartitions()
    {
        ParseBinSourceCommand.Cancel();
        BinPartitions.Clear();
    }

    partial void OnIsBinLocalModeChanged(bool value) => ResetBinPartitions();
    partial void OnBinCloudUrlChanged(string value) => ResetBinPartitions();
    partial void OnBinLocalPathChanged(string value) => ResetBinPartitions();
    partial void OnSelectedActionChanged(WorkspaceActionKind value)
    {
        if (value != WorkspaceActionKind.ExtractBin) ResetBinPartitions();
    }

    // ===== Extract Super =====
    public ObservableCollection<SelectableOption> SuperFiles { get; } = new();
    [ObservableProperty] private SelectableOption? _selectedSuperFile;
    public ObservableCollection<SelectableOption> SuperPartitions { get; } = new();

    // ===== Repack (IMG / DAT / BR) =====
    public string[] FsTypeOptions { get; } = { "ext4", "erofs", "f2fs" };
    public string[] ErofsModeOptions { get; } = { "lz4hc", "lz4", "lzma" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepackExt4))]
    [NotifyPropertyChangedFor(nameof(IsRepackErofs))]
    [NotifyPropertyChangedFor(nameof(IsRepackF2fs))]
    private string _repackFsType = "ext4";

    public bool IsRepackExt4 => RepackFsType == "ext4";
    public bool IsRepackErofs => RepackFsType == "erofs";
    public bool IsRepackF2fs => RepackFsType == "f2fs";

    [ObservableProperty] private int _repackRwIndex; // 0 = rw (1), 1 = ro (0)
    [ObservableProperty] private int _repackSizeIndex; // 0 = auto (1), 1 = orig (0)
    [ObservableProperty] private int _repackFormatIndex; // 0 = raw (0), 1 = sparse (1)
    [ObservableProperty] private bool _repackCompressExt4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowErofsLevelSlider))]
    private string _repackErofsMode = "lz4hc";

    public bool ShowErofsLevelSlider => RepackErofsMode != "lz4";

    [ObservableProperty] private int _repackErofsLevel = 8;
    [ObservableProperty] private bool _repackF2fsCompress = true;
    [ObservableProperty] private int _repackBrLevel = 3;

    // ===== Repack Super =====
    public string[] SuperSourceDirOptions { get; } = { "input", "out" };
    [ObservableProperty] private string _superSourceDir = "input";
    [ObservableProperty] private string _convertSourceDir = "input";
    public string[] SuperTypeOptions { get; } = { "virtual_ab", "ab", "a_only" };
    [ObservableProperty] private int _superTypeIndex; // 0=VAB, 1=AB, 2=A
    [ObservableProperty] private int _superFormatIndex = 1; // 0=raw, 1=sparse
    [ObservableProperty] private string _superSizeGbText = "8.5";
    [ObservableProperty] private string _superGroupName = "qti_dynamic_partitions";

    partial void OnSuperSourceDirChanged(string value)
    {
        if (SelectedAction == WorkspaceActionKind.RepackSuper)
        {
            _ = RefreshActiveActionListCoreAsync(WorkspaceActionKind.RepackSuper);
        }
    }

    partial void OnConvertSourceDirChanged(string value)
    {
        if (SelectedAction is WorkspaceActionKind.ConvertImgSimg or WorkspaceActionKind.ConvertImgDatBr or WorkspaceActionKind.ConvertZstImg)
        {
            _ = RefreshActiveActionListCoreAsync(SelectedAction);
        }
    }

    // ===== Convert img-dat-br =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConvertBrLevel))]
    private int _convertDatBrIndex; // 0 = DAT, 1 = BR

    public bool ShowConvertBrLevel => ConvertDatBrIndex == 1;
    [ObservableProperty] private int _convertBrLevel = 3;

    // ===== Convert zst-img =====
    [ObservableProperty] private int _zstdLevel = 3;

    public WorkspaceViewModel(Action onBackToHome)
    {
        _onBackToHome = onBackToHome;
        FileManager.FileSystemChanged += () => _ = RefreshActiveActionListAsync();
    }

    public void LoadProject(string projectName, string projectPath)
    {
        _refreshCts?.Cancel();
        ProjectName = projectName;
        ProjectPath = projectPath;
        ProjectService.EnsureProjectLayout(projectPath);
        SelectedAction = WorkspaceActionKind.None;
        TargetItems.Clear();
        SuperFiles.Clear();
        SuperPartitions.Clear();
        ActionNotice = string.Empty;
        ApplyDefaultSettings();
        FileManager.SetActiveProject(projectPath);
    }

    private void ApplyDefaultSettings()
    {
        var s = SettingsService.Instance.Current;
        RepackBrLevel = s.DefaultBrLevel;
        ConvertBrLevel = s.DefaultBrLevel;
        RepackErofsMode = s.DefaultErofsMode;
        RepackErofsLevel = s.DefaultErofsLevel;
        ZstdLevel = s.DefaultZstdLevel;
        SuperGroupName = s.DefaultSuperGroup;
        SuperSizeGbText = s.DefaultSuperSizeGb.ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void BackToHome()
    {
        ResetBinPartitions();
        _onBackToHome();
    }

    [RelayCommand]
    private void SelectMenuAction(string actionName)
    {
        if (!Enum.TryParse<WorkspaceActionKind>(actionName, out var kind))
            return;

        var changed = SelectedAction != kind;
        SelectedAction = kind;
        ActionNotice = string.Empty;
        if (changed)
        {
            DeleteSourceFiles = false;
            AutoExtractImgs = false;
            ApplyDefaultSettings();
            TargetItems.Clear();
            SuperFiles.Clear();
            SuperPartitions.Clear();
        }
        _ = RefreshActiveActionListCoreAsync(kind);
    }

    [RelayCommand]
    public Task RefreshActiveActionListAsync() => RefreshActiveActionListCoreAsync(SelectedAction);

    private async Task RefreshActiveActionListCoreAsync(WorkspaceActionKind expectedAction)
    {
        if (string.IsNullOrEmpty(ProjectPath) || expectedAction == WorkspaceActionKind.None)
            return;

        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        var ct = cts.Token;

        ActionNotice = string.Empty;
        try
        {
            switch (expectedAction)
            {
                case WorkspaceActionKind.RunPlugin:
                    InstalledPlugins.Clear();
                    foreach (var p in PluginService.Instance.ListPlugins())
                        InstalledPlugins.Add(p);
                    SelectedPlugin = InstalledPlugins.FirstOrDefault();
                    break;

                case WorkspaceActionKind.ExtractBr:
                    await LoadScanAsync("br", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ExtractDat:
                    await LoadScanAsync("dat", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ExtractImg:
                    await LoadScanAsync("img", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ConvertImgSimg:
                    await LoadScanAsync(ConvertSourceDir == "out" ? "simg_out" : "simg_in", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ConvertImgDatBr:
                    await LoadScanAsync(ConvertSourceDir == "out" ? "logical_out" : "logical_in", expectedAction, ct);
                    break;
                case WorkspaceActionKind.RepackSuper:
                    await LoadScanAsync(SuperSourceDir == "out" ? "logical_out" : "logical_in", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ExtractSuper:
                    var sfiles = await DnaEngineService.Instance.ScanProjectAsync(ProjectPath, "super");
                    if (ct.IsCancellationRequested || SelectedAction != expectedAction)
                        return;
                    SuperFiles.Clear();
                    SuperPartitions.Clear();
                    foreach (var sf in sfiles)
                        SuperFiles.Add(sf);
                    SelectedSuperFile = SuperFiles.FirstOrDefault(x => x.Value == "super.img") ?? SuperFiles.FirstOrDefault();
                    if (SelectedSuperFile != null)
                        await ParseSelectedSuperCoreAsync(ct);
                    else
                        ActionNotice = "input 目录未发现 super.img";
                    break;
                case WorkspaceActionKind.RepackBr:
                case WorkspaceActionKind.RepackDat:
                case WorkspaceActionKind.RepackImg:
                    await LoadScanAsync("dir", expectedAction, ct);
                    break;
                case WorkspaceActionKind.ConvertZstImg:
                    await LoadScanAsync(ConvertSourceDir == "out" ? "out_zst_img" : "zst_img", expectedAction, ct);
                    break;
                case WorkspaceActionKind.MergeSparse:
                    await LoadScanAsync("split_sparse", expectedAction, ct);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadScanAsync(string kind, WorkspaceActionKind expectedAction, CancellationToken ct)
    {
        var items = await DnaEngineService.Instance.ScanProjectAsync(ProjectPath, kind);
        if (ct.IsCancellationRequested || SelectedAction != expectedAction)
            return;

        TargetItems.Clear();
        foreach (var it in items)
            TargetItems.Add(it);
        if (TargetItems.Count == 0)
            ActionNotice = kind switch
            {
                "dir" => "decomp 目录暂无分区",
                "logical_out" => "out 目录暂无可用逻辑分区镜像",
                "logical_in" => "input 目录暂无可用逻辑分区镜像",
                "out_img" or "out_all_img" or "out_zst_img" or "simg_out" => "out 目录暂无支持转换的镜像",
                "simg_in" => "input 目录暂无支持转换的镜像",
                _ => "input 目录暂无文件"
            };
    }

    [RelayCommand]
    private void SelectAllTargets()
    {
        foreach (var item in TargetItems) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearAllTargets()
    {
        foreach (var item in TargetItems) item.IsSelected = false;
    }

    [RelayCommand]
    private void SelectAllBinPartitions()
    {
        foreach (var item in BinPartitions) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearAllBinPartitions()
    {
        foreach (var item in BinPartitions) item.IsSelected = false;
    }

    [RelayCommand]
    private void SelectAllSuperPartitions()
    {
        foreach (var item in SuperPartitions) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearAllSuperPartitions()
    {
        foreach (var item in SuperPartitions) item.IsSelected = false;
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ParseBinSourceAsync(CancellationToken ct)
    {
        ActionNotice = string.Empty;
        BinPartitions.Clear();
        var src = IsBinLocalMode ? BinLocalPath.Trim() : BinCloudUrl.Trim();
        if (string.IsNullOrWhiteSpace(src))
        {
            ActionNotice = IsBinLocalMode ? "请先选择本地刷机包 (.zip) 或 payload.bin 文件" : "请输入云端刷机包链接 (http/https)";
            return;
        }
        try
        {
            var parts = await DnaEngineService.Instance.ListPayloadPartitionsAsync(src, ct);
            ct.ThrowIfCancellationRequested();
            foreach (var p in parts) BinPartitions.Add(p);
            ActionNotice = parts.Count == 0 ? "解析失败或未找到分区，请查看左侧日志终端排查。" : string.Empty;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Terminal.Info("已取消解析 Payload 分区表。");
        }
        catch (Exception ex)
        {
            Terminal.Error($"解析 Payload 分区表失败：{ex.Message}");
            ActionNotice = "解析失败，请查看左侧日志终端排查。";
        }
    }

    [RelayCommand]
    private Task ParseSelectedSuperAsync() => ParseSelectedSuperCoreAsync(CancellationToken.None);

    private async Task ParseSelectedSuperCoreAsync(CancellationToken ct)
    {
        ActionNotice = string.Empty;
        SuperPartitions.Clear();
        if (SelectedSuperFile == null)
        {
            ActionNotice = "未选择 super 文件";
            return;
        }
        var full = Path.Combine(ProjectPath, "input", SelectedSuperFile.Value);
        var parts = await DnaEngineService.Instance.ListSuperPartitionsAsync(full);
        if (ct.IsCancellationRequested || SelectedAction != WorkspaceActionKind.ExtractSuper)
            return;
        foreach (var p in parts)
            SuperPartitions.Add(p);
    }

    [RelayCommand]
    private async Task ExecuteActiveActionAsync()
    {
        if (Terminal.IsBusy)
        {
            ActionNotice = "当前已有任务正在执行，请等待完成或先点击停止任务。";
            return;
        }
        var project = ProjectPath;
        using var operation = WslgSession.IsActive && !string.IsNullOrEmpty(project) ? ProjectOperation.TryBegin(project) : null;
        if (WslgSession.IsActive && operation == null)
        {
            ActionNotice = L["VerProjectBusy"];
            return;
        }
        ActionNotice = string.Empty;

        switch (SelectedAction)
        {
            case WorkspaceActionKind.RunPlugin:
                await ExecuteRunPluginAsync();
                break;
            case WorkspaceActionKind.ExtractBin:
                if (!await ExecuteExtractBinAsync()) return;
                break;
            case WorkspaceActionKind.ExtractBr:
            case WorkspaceActionKind.ExtractDat:
            case WorkspaceActionKind.ExtractImg:
                await ExecuteExtractFilesAsync();
                break;
            case WorkspaceActionKind.ExtractSuper:
                await ExecuteExtractSuperAsync();
                break;
            case WorkspaceActionKind.RepackImg:
                await ExecuteRepackAsync("img");
                break;
            case WorkspaceActionKind.RepackDat:
                await ExecuteRepackAsync("dat");
                break;
            case WorkspaceActionKind.RepackBr:
                await ExecuteRepackAsync("br");
                break;
            case WorkspaceActionKind.RepackSuper:
                await ExecuteRepackSuperAsync();
                break;
            case WorkspaceActionKind.ConvertImgSimg:
                await ExecuteImgSimgAsync();
                break;
            case WorkspaceActionKind.ConvertImgDatBr:
                await ExecuteImgDatBrAsync();
                break;
            case WorkspaceActionKind.ConvertZstImg:
                await ExecuteZstImgAsync();
                break;
            case WorkspaceActionKind.MergeSparse:
                await ExecuteMergeSparseAsync();
                break;
        }

        if (ProjectPath != project) return;
        FileManager.Refresh();
        await RefreshActiveActionListAsync();
    }

    private async Task ExecuteRunPluginAsync()
    {
        if (SelectedPlugin == null)
        {
            ActionNotice = "请先在主页「插件管理」中导入插件。";
            return;
        }
        var dict = new Dictionary<string, string>();
        foreach (var p in ActivePluginParams)
        {
            var val = p.GetResolvedValue();
            if (p.Definition.Required && string.IsNullOrWhiteSpace(val))
            {
                ActionNotice = $"参数「{p.Definition.Label}」为必填项！";
                return;
            }
            dict[p.Definition.Name] = val;
        }
        await PluginService.Instance.ExecutePluginAsync(SelectedPlugin, ProjectName, ProjectPath, dict);
    }

    private async Task<bool> ExecuteExtractBinAsync()
    {
        var src = IsBinLocalMode ? BinLocalPath.Trim() : BinCloudUrl.Trim();
        if (string.IsNullOrWhiteSpace(src))
        {
            ActionNotice = "请先填写本地文件或云端链接！";
            return false;
        }
        var chosen = BinPartitions.Where(p => p.IsSelected).Select(p => p.Value).ToList();
        if (chosen.Count == 0)
        {
            ActionNotice = BinPartitions.Count == 0 ? "请先解析分区，再勾选要提取的分区。" : "请至少勾选一个分区；要提取全部分区，请点「全选」。";
            return false;
        }
        var args = new List<string>
        {
            "payload-extract", src,
            "--project", ProjectPath,
            "--partitions", string.Join(",", chosen),
            "--auto", AutoExtractImgs ? "1" : "0"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, "分解 payload.bin");
        return true;
    }

    private async Task ExecuteExtractFilesAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0)
        {
            ActionNotice = "请至少勾选一个待分解文件！";
            return;
        }
        var args = new List<string>
        {
            "extract", string.Join(",", chosen),
            "--project", ProjectPath,
            "--delete", DeleteSourceFiles ? "1" : "0"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, ActionHeaderTitle);
    }

    private async Task ExecuteExtractSuperAsync()
    {
        if (SelectedSuperFile == null)
        {
            ActionNotice = "未找到 super.img";
            return;
        }
        var full = Path.Combine(ProjectPath, "input", SelectedSuperFile.Value);
        var chosen = SuperPartitions.Where(p => p.IsSelected).Select(p => p.Value).ToList();
        var args = new List<string>
        {
            "lpunpack", full,
            "--project", ProjectPath,
            "--partitions", string.Join(",", chosen),
            "--delete", DeleteSourceFiles ? "1" : "0",
            "--auto", AutoExtractImgs ? "1" : "0"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, $"分解 Super ({SelectedSuperFile.Value})");
    }

    private async Task ExecuteRepackAsync(string outType)
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0)
        {
            ActionNotice = "请至少勾选一个待打包目录！";
            return;
        }
        var rwVal = RepackRwIndex == 0 ? "1" : "0";
        var autoSizeVal = RepackSizeIndex == 0 ? "1" : "0";
        var fmtVal = (outType == "img" && RepackFormatIndex == 1) ? "1" : "0";
        var args = new List<string>
        {
            "repack", string.Join(",", chosen),
            "--project", ProjectPath,
            "--fs", RepackFsType,
            "--out-type", outType,
            "--read", rwVal,
            "--auto-size", autoSizeVal,
            "--format", fmtVal,
            "--br-level", RepackBrLevel.ToString(),
            "--erofs-mode", RepackErofsMode,
            "--erofs-level", RepackErofsLevel.ToString(),
            "--f2fs-compress", RepackF2fsCompress ? "1" : "0",
            "--compress-ext4", RepackCompressExt4 ? "1" : "0",
            "--spare-percent", Math.Clamp(SettingsService.Instance.Current.Ext4SparePercent, 1, 10).ToString()
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, $"合成 {outType.ToUpperInvariant()} ({RepackFsType})");
    }

    private async Task ExecuteRepackSuperAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0)
        {
            ActionNotice = "请至少勾选一个要合入 super.img 的分区镜像！";
            return;
        }
        if (!double.TryParse(SuperSizeGbText, NumberStyles.Float, CultureInfo.InvariantCulture, out var sizeGb) || sizeGb <= 0)
        {
            ActionNotice = "请输入有效的 super.img 总大小（GB），例如 8.5";
            return;
        }
        var typeCode = SuperTypeIndex switch { 1 => "AB", 2 => "A", _ => "VAB" };
        var args = new List<string>
        {
            "lpmake", string.Join(",", chosen),
            "--project", ProjectPath,
            "--type", typeCode,
            "--format", SuperFormatIndex == 1 ? "1" : "0",
            "--super-size", sizeGb.ToString(CultureInfo.InvariantCulture),
            "--super-group", string.IsNullOrWhiteSpace(SuperGroupName) ? "qti_dynamic_partitions" : SuperGroupName.Trim(),
            "--source-dir", SuperSourceDir == "out" ? "out" : "input"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, $"合成 super.img ({typeCode})");
    }

    private async Task ExecuteImgSimgAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0) { ActionNotice = "请至少勾选一个 IMG 文件！"; return; }
        var args = new List<string>
        {
            "img-simg", string.Join(",", chosen),
            "--project", ProjectPath,
            "--delete", DeleteSourceFiles ? "1" : "0",
            "--source-dir", ConvertSourceDir == "out" ? "out" : "input"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, "img-simg 互转");
    }

    private async Task ExecuteImgDatBrAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0) { ActionNotice = "请至少勾选一个 IMG 文件！"; return; }
        var targetType = ConvertDatBrIndex == 1 ? "br" : "dat";
        var args = new List<string>
        {
            "img-dat-br", string.Join(",", chosen),
            "--project", ProjectPath,
            "--type", targetType,
            "--br-level", ConvertBrLevel.ToString(),
            "--delete", DeleteSourceFiles ? "1" : "0",
            "--source-dir", ConvertSourceDir == "out" ? "out" : "input"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, $"img -> {targetType.ToUpperInvariant()} 转换");
    }

    private async Task ExecuteZstImgAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0) { ActionNotice = "请至少勾选一个 .zst / .img 文件！"; return; }
        var args = new List<string>
        {
            "zst-img", string.Join(",", chosen),
            "--project", ProjectPath,
            "--level", ZstdLevel.ToString(),
            "--delete", DeleteSourceFiles ? "1" : "0",
            "--source-dir", ConvertSourceDir == "out" ? "out" : "input"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, "zst-img 互转");
    }

    private async Task ExecuteMergeSparseAsync()
    {
        var chosen = TargetItems.Where(t => t.IsSelected).Select(t => t.Value).ToList();
        if (chosen.Count == 0) { ActionNotice = "请至少勾选一个分段前缀！"; return; }
        var args = new List<string>
        {
            "merge-sparse", string.Join(",", chosen),
            "--project", ProjectPath,
            "--delete", DeleteSourceFiles ? "1" : "0"
        };
        await DnaEngineService.Instance.RunStreamingAsync(args, "合并 Sparse 分段");
    }
}
