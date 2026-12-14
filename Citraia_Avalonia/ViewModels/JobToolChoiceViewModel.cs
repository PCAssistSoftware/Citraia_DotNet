using CommunityToolkit.Mvvm.ComponentModel;

namespace CitraiaAvalonia.ViewModels;

/// <summary>One tick box in a scheduled job's list of tools: a module or an MCP server.</summary>
public partial class JobToolChoiceViewModel(string key, string label, bool isOn) : ObservableObject
{
    public string Key { get; } = key;

    public string Label { get; } = label;

    [ObservableProperty]
    private bool _isOn = isOn;

    public Action? Changed { get; set; }

    partial void OnIsOnChanged(bool value) => Changed?.Invoke();
}
