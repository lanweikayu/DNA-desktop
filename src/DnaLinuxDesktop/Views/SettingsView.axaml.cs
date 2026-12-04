using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

public partial class SettingsView : UserControl
{
    private async void ChooseProjectBase(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } picker) return;
        try
        {
            var selected = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = vm.L["ChooseProjectBase"], AllowMultiple = false
            });
            if (selected.FirstOrDefault() is not { } folder) return;
            using (folder)
            {
                if (folder.TryGetLocalPath() is { } path) vm.SetProjectBase(path);
                else vm.ProjectBaseError = vm.L["LocalFolderRequired"];
            }
        }
        catch (Exception ex) { vm.ProjectBaseError = ex.Message; }
    }

    public SettingsView()
    {
        InitializeComponent();
    }
}
