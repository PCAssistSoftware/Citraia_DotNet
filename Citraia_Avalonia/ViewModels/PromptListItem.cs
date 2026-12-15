using CitraiaAvalonia.Prompts;

namespace CitraiaAvalonia.ViewModels;

/// <summary>
/// One saved prompt as a list row: in the picker beside the message box and in Settings > Saved prompts. Holds the
/// prompt itself, so a command can be given the row and still reach the stored prompt.
/// </summary>
public sealed class PromptListItem(SavedPrompt prompt)
{
    public SavedPrompt Prompt { get; } = prompt;

    /// <summary>"/summarise": what is typed to use it.</summary>
    public string Title => "/" + Prompt.Name;

    /// <summary>The description, or the start of the text when there is none.</summary>
    public string Summary => Prompt.Description.Length > 0 ? Prompt.Description : Prompt.Body.ReplaceLineEndings(" ");

    /// <summary>The placeholders the text asks for, e.g. "topic, audience" (empty when it has none).</summary>
    public string VariablesText => string.Join(", ", PromptTemplate.Variables(Prompt.Body).Select(v => v.Name));

    public bool HasVariables => VariablesText.Length > 0;
    public bool SendsAtOnce => Prompt.SendNow;
}
