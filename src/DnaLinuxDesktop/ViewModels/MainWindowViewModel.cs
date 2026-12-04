using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.ViewModels;

public enum ActivePage
{
    Home,
    Settings,
    Workspace
}

public partial class MainWindowViewModel : ObservableObject
{
    public LocalizationService L => LocalizationService.Instance;
    public TerminalLogService Terminal => TerminalLogService.Instance;

    public HomeViewModel HomeVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public WorkspaceViewModel WorkspaceVm { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomePage))]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage))]
    [NotifyPropertyChangedFor(nameof(IsWorkspacePage))]
    [NotifyPropertyChangedFor(nameof(CurrentPageViewModel))]
    private ActivePage _currentPage = ActivePage.Home;

    public bool IsHomePage => CurrentPage == ActivePage.Home;
    public bool IsSettingsPage => CurrentPage == ActivePage.Settings;
    public bool IsWorkspacePage => CurrentPage == ActivePage.Workspace;

    public ObservableObject CurrentPageViewModel => CurrentPage switch
    {
        ActivePage.Settings => SettingsVm,
        ActivePage.Workspace => WorkspaceVm,
        _ => HomeVm
    };

    public MainWindowViewModel()
    {
        // App loads settings before constructing the window.
        Terminal.FontSize = SettingsService.Instance.Current.TerminalFontSize;

        HomeVm = new HomeViewModel(
            onEnterProject: EnterProject,
            onOpenSettings: () => CurrentPage = ActivePage.Settings);

        SettingsVm = new SettingsViewModel(
            onBack: () => CurrentPage = ActivePage.Home);

        WorkspaceVm = CreateWorkspace();
        SettingsVm.ProjectsRootChanged += () =>
        {
            // Drop any editors, file clipboard, and selections tied to the previous tree.
            WorkspaceVm = CreateWorkspace();
            OnPropertyChanged(nameof(WorkspaceVm));
            HomeVm.ProjectsRootChanged();
        };

        Terminal.Info($"{AppPaths.ProductName} 就绪");
    }

    private WorkspaceViewModel CreateWorkspace() => new(() =>
    {
        CurrentPage = ActivePage.Home;
        HomeVm.ResetToMainMenu();
    });

    private void EnterProject(string projectName, string projectPath)
    {
        Terminal.Info($"打开工程: {projectName}");
        WorkspaceVm.LoadProject(projectName, projectPath);
        CurrentPage = ActivePage.Workspace;
    }

    [RelayCommand]
    private void ClearTerminal() => Terminal.Clear();

    [RelayCommand]
    private void StopRunningTask() => Terminal.CancelTask();
}
