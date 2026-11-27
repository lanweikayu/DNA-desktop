using CommunityToolkit.Mvvm.ComponentModel;

namespace DnaLinuxDesktop.Models;

public partial class SelectableOption : ObservableObject
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Extra { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    public override string ToString() => string.IsNullOrEmpty(Label) ? Value : Label;
}

public class EngineScanItem
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Extra { get; set; } = string.Empty;
}

public class PartitionScanItem
{
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Size_Str { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Super_Type { get; set; } = string.Empty;
}
