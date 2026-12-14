namespace CitraiaAvalonia.Services;

/// <summary>
/// What the scheduled job now running changes about the tools: what it leaves out, and its own search service. Like
/// TurnUsage, it belongs to the code that began the run and everything that awaits, tool calls included, so a chat
/// going on at the same time sees the app's own settings.
/// </summary>
public static class JobToolChoices
{
    /// <summary>In front of a server's id, to leave one MCP server out rather than the whole module.</summary>
    public const string McpPrefix = "mcp:";

    private sealed record Choices(HashSet<string> Off, string SearchEngine);

    private static readonly AsyncLocal<Choices?> Current = new();

    /// <summary>Applies a job's choices until the returned object is disposed.</summary>
    public static IDisposable Begin(IEnumerable<string> off, string searchEngine)
    {
        var before = Current.Value;
        Current.Value = new Choices(new HashSet<string>(off), searchEngine);
        return new Restore(before);
    }

    public static bool IsOff(string key) => Current.Value?.Off.Contains(key) == true;

    /// <summary>The running job's own search service, or null to use the one in Settings.</summary>
    public static string? SearchEngine => string.IsNullOrEmpty(Current.Value?.SearchEngine) ? null : Current.Value.SearchEngine;

    private sealed class Restore(Choices? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
