using CommunityToolkit.Mvvm.ComponentModel;

namespace CitraiaAvalonia.ViewModels;

/// <summary>
/// One configured MCP server's row in the Settings screen. Ported in spirit
/// from the VB.NET/WPF Citraia app's own McpServerViewModel - a plain
/// two-way CheckBox binding only changes the in-memory IsEnabled property,
/// nothing more, so PersistIsEnabled is set by SettingsViewModel when
/// constructing each row to trigger the real repository write from the
/// property's own change hook, matching the same pattern already used for
/// the module toggles.
/// </summary>
/// <summary>One tool of a connected MCP server, with its on/off switch.</summary>
public partial class McpToolRowViewModel : ObservableObject
{
    public string Name { get; }
    public string Label { get; }
    public string Note { get; }
    public bool CanChange { get; }

    [ObservableProperty]
    private bool _isOn;

    public Action<bool>? PersistIsOn { get; set; }

    public McpToolRowViewModel(string name, string description, bool readOnly, bool hiddenByOwnSearch, bool isOn)
    {
        Name = name;
        Label = name + (readOnly ? " (read-only)" : "");
        var firstLine = description.Split('\n', 2)[0].Trim();
        Note = hiddenByOwnSearch
            ? "Not offered while this app's own web search is on (Settings > Modules)"
            : firstLine.Length > 140 ? firstLine[..140] + "..." : firstLine;
        CanChange = !hiddenByOwnSearch;
        _isOn = isOn && !hiddenByOwnSearch;
    }

    partial void OnIsOnChanged(bool value) => PersistIsOn?.Invoke(value);
}

public partial class McpServerRowViewModel : ObservableObject
{
    public string Id { get; }
    public string Name { get; }
    public string Command { get; }
    public string ArgumentsDisplay { get; }
    public string EnvironmentVariableNamesDisplay { get; }

    [ObservableProperty]
    private bool _isEnabled;

    // Named PersistIsEnabled, not OnIsEnabledChanged - the source generator
    // for [ObservableProperty] IsEnabled already emits its own partial
    // method literally named OnIsEnabledChanged(bool value), which would
    // otherwise collide with a same-named public member on this same class.
    public Action<bool>? PersistIsEnabled { get; set; }

    [ObservableProperty]
    private bool _requireApproval = true;

    [ObservableProperty]
    private bool _skipReadOnly;

    public Action<bool>? PersistRequireApproval { get; set; }
    public Action<bool>? PersistSkipReadOnly { get; set; }

    /// <summary>The tools this server offers (empty until it has connected).</summary>
    public System.Collections.ObjectModel.ObservableCollection<McpToolRowViewModel> Tools { get; } = [];

    public bool HasTools => Tools.Count > 0;
    public string ToolsHeader => $"Choose tools ({Tools.Count(t => t.IsOn)} of {Tools.Count} on)";

    public void RefreshToolsHeader() => OnPropertyChanged(nameof(ToolsHeader));

    public McpServerRowViewModel(string id, string name, string command, string argumentsDisplay, string environmentVariableNamesDisplay, bool isEnabled)
    {
        Id = id;
        Name = name;
        Command = command;
        ArgumentsDisplay = argumentsDisplay;
        EnvironmentVariableNamesDisplay = environmentVariableNamesDisplay;
        _isEnabled = isEnabled;
    }

    partial void OnIsEnabledChanged(bool value) => PersistIsEnabled?.Invoke(value);
    partial void OnRequireApprovalChanged(bool value) => PersistRequireApproval?.Invoke(value);
    partial void OnSkipReadOnlyChanged(bool value) => PersistSkipReadOnly?.Invoke(value);
}
