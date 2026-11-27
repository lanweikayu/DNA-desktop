using CommunityToolkit.Mvvm.ComponentModel;

namespace DnaLinuxDesktop.Models;

public partial class ProjectItem : ObservableObject
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public int EntryCount { get; set; }
    public string LastModified { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _isSelected;
}
