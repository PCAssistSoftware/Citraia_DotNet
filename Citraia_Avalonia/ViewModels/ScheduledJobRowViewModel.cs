using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CitraiaAvalonia.ViewModels;

/// <summary>
/// One scheduled job's row in the Settings screen - Name/CronExpressionText/
/// Prompt/ModelId are editable, TwoWay-bound directly in the row's own
/// TextBoxes (the "Save" button in the row commits them). Ported in spirit
/// from the VB.NET/WPF Citraia app's own ScheduledJobViewModel.
/// </summary>
public partial class ScheduledJobRowViewModel : ObservableObject
{
    public string Id { get; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _cronExpressionText;
    [ObservableProperty] private string _prompt;
    [ObservableProperty] private string _modelId;
    [ObservableProperty] private string _lastRunDisplay;
    [ObservableProperty] private string _nextRunDisplay;

    /// <summary>"Running now, started 12/12/2026 16:44" while this job is running, otherwise empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private string _runningDisplay = "";

    public bool IsRunning => !string.IsNullOrEmpty(RunningDisplay);

    [ObservableProperty]
    private bool _isEnabled;

    // Named PersistIsEnabled, not OnIsEnabledChanged - same source-generator
    // naming collision reasoning as McpServerRowViewModel's own comment.
    public Action<bool>? PersistIsEnabled { get; set; }

    /// <summary>Let tools that normally ask permission (MCP servers) run in this job without asking; otherwise they are refused.</summary>
    [ObservableProperty]
    private bool _allowUnattendedTools;

    public Action<bool>? PersistAllowUnattendedTools { get; set; }

    /// <summary>The modules and MCP servers this job may use, one tick box each.</summary>
    public ObservableCollection<JobToolChoiceViewModel> ToolChoices { get; } = [];

    /// <summary>"As set in Settings (...)" first, then each search service.</summary>
    public List<string> SearchEngineChoices { get; set; } = [];

    /// <summary>Whether this job can search or read pages, so the service choice means something.</summary>
    public bool HasSearch { get; set; }

    [ObservableProperty]
    private string _selectedSearchEngine = "";

    /// <summary>"None" first, then each knowledge base the job could draw on.</summary>
    public List<JobKnowledgeChoice> KnowledgeChoices { get; set; } = [];

    /// <summary>Whether there is any knowledge base to choose (the module is on and one exists, or the job already names one).</summary>
    public bool HasKnowledge { get; set; }

    [ObservableProperty]
    private JobKnowledgeChoice? _selectedKnowledgeBase;

    public Action? PersistToolChoices { get; set; }

    partial void OnSelectedKnowledgeBaseChanged(JobKnowledgeChoice? value) => PersistToolChoices?.Invoke();

    partial void OnSelectedSearchEngineChanged(string value) => PersistToolChoices?.Invoke();

    public ScheduledJobRowViewModel(string id, string name, string cronExpressionText, string prompt, string modelId, string lastRunDisplay, string nextRunDisplay, bool isEnabled)
    {
        Id = id;
        _name = name;
        _cronExpressionText = cronExpressionText;
        _prompt = prompt;
        _modelId = modelId;
        _lastRunDisplay = lastRunDisplay;
        _nextRunDisplay = nextRunDisplay;
        _isEnabled = isEnabled;
    }

    partial void OnIsEnabledChanged(bool value) => PersistIsEnabled?.Invoke(value);
    partial void OnAllowUnattendedToolsChanged(bool value) => PersistAllowUnattendedTools?.Invoke(value);
}
