using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Models;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public enum HomeModalKind
{
    None,
    SelectProject,
    NewProject,
    DeleteProject,
    PluginManager
}

public partial class HomeViewModel : ObservableObject
{
    private readonly Action<string, string> _onEnterProject;
    private readonly Action _onOpenSettings;

    public LocalizationService L => LocalizationService.Instance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMainCardsVisible))]
    [NotifyPropertyChangedFor(nameof(IsSelectModalOpen))]
    [NotifyPropertyChangedFor(nameof(IsNewModalOpen))]
    [NotifyPropertyChangedFor(nameof(IsDeleteModalOpen))]
    [NotifyPropertyChangedFor(nameof(IsPluginModalOpen))]
    private HomeModalKind _activeModal = HomeModalKind.None;

    public bool IsMainCardsVisible => ActiveModal == HomeModalKind.None;
    public bool IsSelectModalOpen => ActiveModal == HomeModalKind.SelectProject;
    public bool IsNewModalOpen => ActiveModal == HomeModalKind.NewProject;
    public bool IsDeleteModalOpen => ActiveModal == HomeModalKind.DeleteProject;
    public bool IsPluginModalOpen => ActiveModal == HomeModalKind.PluginManager;

    // Projects
    public ObservableCollection<ProjectItem> Projects { get; } = new();

    [ObservableProperty]
    private ProjectItem? _selectedProject;

    [ObservableProperty]
    private bool _hasProjects;

    // New Project
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewProjectPreview))]
    private string _newProjectInput = string.Empty;

    [ObservableProperty]
    private string _modalError = string.Empty;

    public string NewProjectPreview
    {
        get
        {
            var t = (NewProjectInput ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(t)) return "DNA_<name>";
            return t.StartsWith("DNA_", StringComparison.Ordinal) ? t : $"DNA_{t}";
        }
    }

    // Plugins
    public ObservableCollection<PluginListItem> Plugins { get; } = new();

    [ObservableProperty]
    private bool _hasPlugins;

    public string ProjectsRootDisplay => AppPaths.ProjectsRootDir;
    public string ConfigRootDisplay => AppPaths.ConfigDir;

    public HomeViewModel(Action<string, string> onEnterProject, Action onOpenSettings)
    {
        _onEnterProject = onEnterProject;
        _onOpenSettings = onOpenSettings;
    }

    public void ProjectsRootChanged()
    {
        ResetToMainMenu();
        OnPropertyChanged(nameof(ProjectsRootDisplay));
        RefreshProjects();
    }

    public void ResetToMainMenu()
    {
        ModalError = string.Empty;
        ActiveModal = HomeModalKind.None;
    }

    [RelayCommand]
    private void OpenSettings() => _onOpenSettings();

    [RelayCommand]
    private void OpenSelectProject()
    {
        ModalError = string.Empty;
        RefreshProjects();
        ActiveModal = HomeModalKind.SelectProject;
    }

    [RelayCommand]
    private void OpenNewProject()
    {
        ModalError = string.Empty;
        NewProjectInput = string.Empty;
        ActiveModal = HomeModalKind.NewProject;
    }

    [RelayCommand]
    private void OpenDeleteProject()
    {
        ModalError = string.Empty;
        RefreshProjects();
        ActiveModal = HomeModalKind.DeleteProject;
    }

    [RelayCommand]
    private void OpenPluginManager()
    {
        ModalError = string.Empty;
        RefreshPlugins();
        ActiveModal = HomeModalKind.PluginManager;
    }

    [RelayCommand]
    private void CloseModal() => ResetToMainMenu();

    [RelayCommand]
    public void RefreshProjects()
    {
        Projects.Clear();
        foreach (var p in ProjectService.Instance.ListProjects())
            Projects.Add(p);
        HasProjects = Projects.Count > 0;
        SelectedProject = Projects.FirstOrDefault();
    }

    [RelayCommand]
    private void ConfirmSelectProject()
    {
        if (SelectedProject == null)
        {
            ModalError = "请先选择一个 DNA_* 工程！";
            return;
        }
        var name = SelectedProject.Name;
        var path = SelectedProject.FullPath;
        ResetToMainMenu();
        _onEnterProject(name, path);
    }

    [RelayCommand]
    private void ConfirmCreateProject()
    {
        ModalError = string.Empty;
        var (ok, msg, _) = ProjectService.Instance.CreateProject(NewProjectInput);
        if (!ok)
        {
            ModalError = msg;
            TerminalLogService.Instance.Warn(msg);
            return;
        }
        // Prompt requirement: 弹窗关闭结束新建后回到主页四选项居中界面
        ResetToMainMenu();
    }

    [RelayCommand]
    private void ConfirmDeleteProjects()
    {
        ModalError = string.Empty;
        var chosen = Projects.Where(p => p.IsSelected).Select(p => p.Name).ToList();
        if (chosen.Count == 0)
        {
            ModalError = "请至少勾选一个要删除的工程！";
            return;
        }
        ProjectService.Instance.DeleteProjects(chosen);
        // Prompt requirement: 弹窗关闭结束删除后回到主页四选项居中界面
        ResetToMainMenu();
    }

    [RelayCommand]
    public void RefreshPlugins()
    {
        Plugins.Clear();
        foreach (var m in PluginService.Instance.ListPlugins())
            Plugins.Add(new PluginListItem { Manifest = m });
        HasPlugins = Plugins.Count > 0;
    }

    public void InstallPluginArchive(string archivePath)
    {
        ModalError = string.Empty;
        var (ok, msg) = PluginService.Instance.InstallPluginFromArchive(archivePath);
        if (!ok)
            ModalError = msg;
        RefreshPlugins();
    }

    public void InstallPluginFolder(string folderPath)
    {
        ModalError = string.Empty;
        var (ok, msg) = PluginService.Instance.InstallPluginFromFolder(folderPath);
        if (!ok)
            ModalError = msg;
        RefreshPlugins();
    }

    [RelayCommand]
    private void DeleteSelectedPlugins()
    {
        ModalError = string.Empty;
        var folders = Plugins.Where(p => p.IsSelected).Select(p => p.Manifest.FolderName).ToList();
        if (folders.Count == 0)
        {
            ModalError = "请勾选要删除的插件！";
            return;
        }
        PluginService.Instance.DeletePlugins(folders);
        RefreshPlugins();
    }
}
