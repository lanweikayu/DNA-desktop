using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DnaLinuxDesktop.Models;

public class PluginParamOption
{
    [JsonPropertyName("value")]
    public string Value { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    public override string ToString() => string.IsNullOrEmpty(Label) ? Value : Label;
}

public class PluginParameter
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "text"; // text, checkbox, select, number, slider, file

    [JsonPropertyName("default")]
    public string DefaultValue { get; set; } = string.Empty;

    [JsonPropertyName("required")]
    public bool Required { get; set; }

    [JsonPropertyName("min")]
    public double Min { get; set; } = 0;

    [JsonPropertyName("max")]
    public double Max { get; set; } = 100;

    [JsonPropertyName("options")]
    public List<PluginParamOption> Options { get; set; } = new();
}

public class PluginManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("author")]
    public string Author { get; set; } = "Unknown";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("entry")]
    public string Entry { get; set; } = "run.sh";

    [JsonPropertyName("interpreter")]
    public string Interpreter { get; set; } = "bash"; // bash, python3, sh, inline

    [JsonPropertyName("inline_command")]
    public string? InlineCommand { get; set; }

    [JsonPropertyName("parameters")]
    public List<PluginParameter> Parameters { get; set; } = new();

    [JsonIgnore]
    public string FolderPath { get; set; } = string.Empty;

    [JsonIgnore]
    public string FolderName { get; set; } = string.Empty;

    [JsonIgnore]
    public string FormatBadge { get; set; } = "plugin.json";

    public override string ToString() => $"{Name} (v{Version})";
}

public partial class PluginListItem : ObservableObject
{
    public PluginManifest Manifest { get; set; } = new();

    [ObservableProperty]
    private bool _isSelected;
}

public partial class PluginParamInput : ObservableObject
{
    public PluginParameter Definition { get; }
    public ObservableCollection<PluginParamOption> Options { get; } = new();

    [ObservableProperty]
    private string _textValue = string.Empty;

    [ObservableProperty]
    private bool _boolValue;

    [ObservableProperty]
    private double _numberValue;

    [ObservableProperty]
    private PluginParamOption? _selectedOption;

    public bool IsText => Definition.Type is "text" or "file" or "number";
    public bool IsCheckbox => Definition.Type == "checkbox";
    public bool IsSelect => Definition.Type == "select";
    public bool IsSlider => Definition.Type == "slider";

    public PluginParamInput(PluginParameter def)
    {
        Definition = def;
        _textValue = def.DefaultValue ?? string.Empty;
        _boolValue = def.DefaultValue is "1" or "true" or "True";
        if (double.TryParse(def.DefaultValue, out var num))
            _numberValue = num;
        else
            _numberValue = def.Min;

        foreach (var opt in def.Options)
            Options.Add(opt);

        if (Options.Count > 0)
        {
            _selectedOption = Options.FirstOrDefault(o => o.Value == def.DefaultValue) ?? Options[0];
        }
    }

    public string GetResolvedValue()
    {
        return Definition.Type switch
        {
            "checkbox" => BoolValue ? "1" : "0",
            "select" => SelectedOption?.Value ?? string.Empty,
            "slider" => ((int)Math.Round(NumberValue)).ToString(),
            _ => TextValue ?? string.Empty
        };
    }
}
