using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using DnaLinuxDesktop.Models;

namespace DnaLinuxDesktop.Services;

public class SettingsService
{
    public static SettingsService Instance { get; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        AppPaths.EnsureDirectories();
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                    Current = loaded;
            }
            else
            {
                Save();
            }
        }
        catch
        {
            Current = new AppSettings();
        }
        Current.Ext4SparePercent = Math.Clamp(Current.Ext4SparePercent, 1, 10);
        Apply();
    }

    public void Save()
    {
        AppPaths.EnsureDirectories();
        var json = JsonSerializer.Serialize(Current, JsonOpts);
        File.WriteAllText(AppPaths.SettingsFile, json);
        Apply();
    }

    public void ResetDefaults()
    {
        Current = new AppSettings();
        Save();
    }

    public void Apply()
    {
        LocalizationService.Instance.SetLanguage(Current.Language);
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = Current.Theme switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
    }
}
