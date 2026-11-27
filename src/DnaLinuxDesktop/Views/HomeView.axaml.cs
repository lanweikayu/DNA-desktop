using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }

    private void OnSelectProjectDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is HomeViewModel vm && vm.SelectedProject != null)
        {
            vm.ConfirmSelectProjectCommand.Execute(null);
        }
    }

    private async void OnAddPluginArchiveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HomeViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择插件压缩包 (.zip / .zip2)",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("DNA Plugin Archive") { Patterns = new[] { "*.zip", "*.zip2" } },
                FilePickerFileTypes.All
            }
        });

        if (files.Count > 0)
        {
            var localPath = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath))
                vm.InstallPluginArchive(localPath);
        }
    }

    private async void OnAddPluginFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HomeViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null) return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择插件文件夹",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            var localPath = folders[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath))
                vm.InstallPluginFolder(localPath);
        }
    }
}
