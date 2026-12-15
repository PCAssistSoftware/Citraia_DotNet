using System.Text.RegularExpressions;

namespace CitraiaAvalonia.Prompts;

/// <summary>One placeholder of a saved prompt: its name, and its default (null means a value must be given).</summary>
public sealed record PromptVariable(string Name, string? Default)
{
    public bool Required => Default is null;
}

/// <summary>
/// Placeholders in a saved prompt: <c>{{name}}</c> (must be filled in) and <c>{{name:default}}</c> (optional). A prompt
/// such as "Summarise {{text}} for {{audience:a busy manager}}" has two variables. The same name used twice is asked
/// for once. The same rules are used by every Citraia edition.
/// </summary>
public static partial class PromptTemplate
{
    [GeneratedRegex(@"\{\{\s*(?<name>[A-Za-z][A-Za-z0-9_-]*)\s*(?::(?<default>[^{}]*))?\}\}")]
    private static partial Regex Placeholder();

    /// <summary>The distinct variables of a prompt, in the order they first appear.</summary>
    public static List<PromptVariable> Variables(string body)
    {
        var found = new List<PromptVariable>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Placeholder().Matches(body))
        {
            var name = match.Groups["name"].Value;
            if (!seen.Add(name)) continue;
            found.Add(new PromptVariable(name, match.Groups["default"].Success ? match.Groups["default"].Value.Trim() : null));
        }
        return found;
    }

    /// <summary>The prompt with every placeholder replaced: the given value, else the default, else nothing.</summary>
    public static string Fill(string body, IReadOnlyDictionary<string, string> values)
    {
        var defaults = Variables(body).ToDictionary(v => v.Name, v => v.Default, StringComparer.Ordinal);
        // One pass, so a value that itself contains {{...}} is never expanded again.
        return Placeholder().Replace(body, match =>
        {
            var name = match.Groups["name"].Value;
            if (values.TryGetValue(name, out var value) && value.Trim().Length > 0) return value.Trim();
            return defaults.GetValueOrDefault(name) ?? "";
        });
    }

    /// <summary>The required variables that have no value yet.</summary>
    public static List<PromptVariable> Missing(string body, IReadOnlyDictionary<string, string> values) =>
        Variables(body).Where(v => v.Required && !(values.TryGetValue(v.Name, out var value) && value.Trim().Length > 0)).ToList();
}
