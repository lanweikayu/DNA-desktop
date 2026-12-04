using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly Action _onBack;

    public LocalizationService L => LocalizationService.Instance;

    public string[] ThemeOptions { get; } = { "Dark", "Light", "System" };
    public string[] LanguageOptions { get; } = { "zh-CN", "en-US" };
    public string[] ErofsModeOptions { get; } = { "lz4hc", "lz4", "lzma" };

    [ObservableProperty] private string _selectedTheme = "Dark";
    [ObservableProperty] private string _selectedLanguage = "zh-CN";
    [ObservableProperty] private double _terminalFontSize = 12;
    [ObservableProperty] private int _defaultBrLevel = 3;
    [ObservableProperty] private string _defaultErofsMode = "lz4hc";
    [ObservableProperty] private int _defaultErofsLevel = 8;
    [ObservableProperty] private int _defaultZstdLevel = 3;
    [ObservableProperty] private string _defaultSuperGroup = "qti_dynamic_partitions";
    [ObservableProperty] private decimal? _defaultSuperSizeGb = 8.5m;
    [ObservableProperty] private int _ext4SparePercent = 1;
    [ObservableProperty] private bool _createTextBackup = true;

    public event Action? ProjectsRootChanged;
    [ObservableProperty] private string _projectBaseError = string.Empty;

    public void SetProjectBase(string parent)
    {
        ProjectBaseError = string.Empty;
        var service = SettingsService.Instance;
        var previous = service.Current.ProjectBaseDirectory;
        var oldRoot = ProjectsRootDir;
        try
        {
            if (!Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException(parent);
            parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
            var root = Path.Combine(parent, "DNA");
            AppPaths.ValidateProjectRoot(root);
            Directory.CreateDirectory(root);
            // Ensure the selected root can actually hold and enumerate projects.
            using (var probe = new FileStream(Path.Combine(root, $".dna-check-{Guid.NewGuid():N}"),
                       FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            _ = Directory.EnumerateDirectories(root).FirstOrDefault();
            service.Current.ProjectBaseDirectory = parent;
            service.Save();
        }
        catch (Exception ex)
        {
            service.Current.ProjectBaseDirectory = previous;
            ProjectBaseError = ex.Message;
            return;
        }
        NotifyRootChange(oldRoot);
    }

    private void NotifyRootChange(string oldRoot)
    {
        if (oldRoot == ProjectsRootDir) return;
        OnPropertyChanged(nameof(ProjectsRootDir));
        ProjectsRootChanged?.Invoke();
    }

    public string ProjectsRootDir => AppPaths.ProjectsRootDir;
    public string ConfigDir => AppPaths.ConfigDir;

    private bool _loading;

    public SettingsViewModel(Action onBack)
    {
        _onBack = onBack;
        LoadFromService();
    }

    public void LoadFromService()
    {
        _loading = true;
        var s = SettingsService.Instance.Current;
        SelectedTheme = s.Theme;
        SelectedLanguage = s.Language;
        TerminalFontSize = s.TerminalFontSize;
        DefaultBrLevel = s.DefaultBrLevel;
        DefaultErofsMode = s.DefaultErofsMode;
        DefaultErofsLevel = s.DefaultErofsLevel;
        DefaultZstdLevel = s.DefaultZstdLevel;
        DefaultSuperGroup = s.DefaultSuperGroup;
        DefaultSuperSizeGb = (decimal)Math.Clamp(s.DefaultSuperSizeGb > 0 ? s.DefaultSuperSizeGb : 8.5, 0.1, 64.0);
        Ext4SparePercent = Math.Clamp(s.Ext4SparePercent, 1, 10);
        CreateTextBackup = s.CreateTextBackup;
        _loading = false;
    }

    private void Persist()
    {
        if (_loading) return;
        var s = SettingsService.Instance.Current;
        s.Theme = SelectedTheme;
        s.Language = SelectedLanguage;
        s.TerminalFontSize = TerminalFontSize;
        s.DefaultBrLevel = DefaultBrLevel;
        s.DefaultErofsMode = DefaultErofsMode;
        s.DefaultErofsLevel = DefaultErofsLevel;
        s.DefaultZstdLevel = DefaultZstdLevel;
        s.DefaultSuperGroup = string.IsNullOrWhiteSpace(DefaultSuperGroup) ? "qti_dynamic_partitions" : DefaultSuperGroup.Trim();
        var sizeGb = DefaultSuperSizeGb is > 0m ? (double)DefaultSuperSizeGb.Value : 8.5;
        s.DefaultSuperSizeGb = Math.Round(Math.Clamp(sizeGb, 0.1, 64.0), 2);
        s.Ext4SparePercent = Math.Clamp(Ext4SparePercent, 1, 10);
        s.CreateTextBackup = CreateTextBackup;
        TerminalLogService.Instance.FontSize = TerminalFontSize;
        SettingsService.Instance.Save();
    }

    partial void OnSelectedThemeChanged(string value) => Persist();
    partial void OnSelectedLanguageChanged(string value) => Persist();
    partial void OnTerminalFontSizeChanged(double value) => Persist();
    partial void OnDefaultBrLevelChanged(int value) => Persist();
    partial void OnDefaultErofsModeChanged(string value) => Persist();
    partial void OnDefaultErofsLevelChanged(int value) => Persist();
    partial void OnDefaultZstdLevelChanged(int value) => Persist();
    partial void OnDefaultSuperGroupChanged(string value) => Persist();
    partial void OnDefaultSuperSizeGbChanged(decimal? value) => Persist();
    partial void OnExt4SparePercentChanged(int value) => Persist();
    partial void OnCreateTextBackupChanged(bool value) => Persist();

    [RelayCommand]
    private void ResetDefaults()
    {
        var oldRoot = ProjectsRootDir;
        SettingsService.Instance.ResetDefaults();
        ProjectBaseError = string.Empty;
        NotifyRootChange(oldRoot);
        LoadFromService();
        TerminalLogService.Instance.FontSize = TerminalFontSize;
        TerminalLogService.Instance.Info("已恢复默认设置");
    }

    [RelayCommand]
    private void GoBack() => _onBack();
}
