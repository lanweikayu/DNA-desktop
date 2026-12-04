namespace DnaLinuxDesktop.Models;

public class AppSettings
{
    // Parent of DNA/, not the project root itself. Missing means the user home.
    public string? ProjectBaseDirectory { get; set; }
    public string Theme { get; set; } = "Dark"; // Dark, Light, System
    public string Language { get; set; } = "zh-CN"; // zh-CN, en-US
    public double TerminalFontSize { get; set; } = 12;
    public int DefaultBrLevel { get; set; } = 3;
    public string DefaultErofsMode { get; set; } = "lz4hc";
    public int DefaultErofsLevel { get; set; } = 8;
    public int DefaultZstdLevel { get; set; } = 3;
    public string DefaultSuperGroup { get; set; } = "qti_dynamic_partitions";
    public double DefaultSuperSizeGb { get; set; } = 8.5;
    public int Ext4SparePercent { get; set; } = 1;
    public bool CreateTextBackup { get; set; } = true;
}
