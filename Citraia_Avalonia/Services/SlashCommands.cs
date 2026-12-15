using System.Globalization;
using System.Text;
using CitraiaAvalonia.Configuration;
using CitraiaAvalonia.Memories;
using CitraiaAvalonia.Modules;
using CitraiaAvalonia.Prompts;

namespace CitraiaAvalonia.Services;

/// <summary>One slash command: its name, how it is typed, and a line saying what it does.</summary>
public sealed record SlashCommand(string Name, string Usage, string Summary)
{
    /// <summary>Whether the command takes something after its name (so choosing it leaves a space to type into).</summary>
    public bool TakesArgument => Usage.Contains('<');
}

/// <summary>What the chat page lends the commands: the model in use, switching it, and starting a new chat.</summary>
public interface ISlashCommandHost
{
    string CurrentModel { get; }
    bool IsBusy { get; }

    /// <summary>Switches the chat model as the picker would. Returns a line to show, e.g. "Switched to X."</summary>
    Task<string> SwitchModelAsync(string model);

    void NewChat();
}

/// <summary>
/// Slash commands typed in the message box (/help, /status and so on). A message that starts with "/" is a command
/// for the app itself: it is answered at once, shown as a note in the chat, and never sent to the model or saved, so
/// it costs no tokens and works with no model loaded. A message that really starts with a slash is sent by beginning
/// it with "//" (the first one is dropped). The same commands and wording are used by every Citraia edition.
/// </summary>
public sealed class SlashCommands(LemonadeManagementClient managementClient, ModuleRegistry moduleRegistry,
    MemoryService memoryService, AppSettings settings, PromptRepository promptRepository)
{
    public static readonly IReadOnlyList<SlashCommand> All =
    [
        new("help", "/help", "List these commands"),
        new("status", "/status", "Lemonade, the chosen model and how busy the server is"),
        new("models", "/models", "The models on the server, by type"),
        new("model", "/model <name>", "Switch the chat model (part of the name is enough)"),
        new("tools", "/tools", "The switched-on modules and the tools they give the assistant"),
        new("memories", "/memories", "What the assistant remembers about you, numbered"),
        new("remember", "/remember <fact>", "Remember a fact straight away"),
        new("forget", "/forget <number>", "Forget one memory (its number from /memories)"),
        new("new", "/new", "Start a new chat"),
    ];

    /// <summary>("model", "qwen") for "/model qwen"; null for an ordinary message, "//..." included.</summary>
    public static (string Name, string Argument)? Parse(string text)
    {
        text = text.Trim();
        if (!text.StartsWith('/') || text.StartsWith("//")) return null;
        var space = text.IndexOf(' ');
        return space < 0
            ? (text[1..].ToLowerInvariant(), "")
            : (text[1..space].ToLowerInvariant(), text[(space + 1)..].Trim());
    }

    /// <summary>The command meant: an exact name, or the only one starting with what was typed ("/sta" is /status).</summary>
    public static SlashCommand? Resolve(string name)
    {
        var exact = All.FirstOrDefault(c => c.Name == name);
        if (exact is not null || name.Length == 0) return exact;
        var matches = All.Where(c => c.Name.StartsWith(name, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// The commands to offer while text is being typed: after a "/" and before any space. The app's own commands come
    /// first, then the saved prompts.
    /// </summary>
    public static List<SlashCommand> Suggestions(string? text, IEnumerable<SavedPrompt>? prompts = null)
    {
        if (text is null || !text.StartsWith('/') || text.StartsWith("//") || text.Contains(' ')) return [];
        var typed = text[1..].ToLowerInvariant();
        var found = All.Where(c => c.Name.StartsWith(typed, StringComparison.Ordinal)).ToList();
        if (prompts is not null)
            found.AddRange(prompts.Where(p => p.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(PromptCommand));
        return found;
    }

    /// <summary>The variable that what is typed after "/name" fills: the first one that must be given, else the first.</summary>
    public static PromptVariable? TypedVariable(SavedPrompt prompt)
    {
        var needs = PromptTemplate.Variables(prompt.Body);
        return needs.FirstOrDefault(v => v.Required) ?? needs.FirstOrDefault();
    }

    /// <summary>A saved prompt shown like a command in the suggestions: "/summarise &lt;text&gt;" and its description.</summary>
    public static SlashCommand PromptCommand(SavedPrompt prompt)
    {
        var target = TypedVariable(prompt);
        var firstLine = prompt.Body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return new SlashCommand(prompt.Name.ToLowerInvariant(),
            "/" + prompt.Name + (target is null ? "" : $" <{target.Name}>"),
            prompt.Description.Length > 0 ? prompt.Description : firstLine);
    }

    /// <summary>
    /// The saved prompt a typed name means, or null (the app's own commands always win). An exact name is enough. A
    /// start of a name works only when nothing else, command or prompt, starts the same way.
    /// </summary>
    public static SavedPrompt? ResolvePrompt(string name, IReadOnlyList<SavedPrompt> prompts)
    {
        if (name.Length == 0 || All.Any(c => c.Name == name)) return null;
        var exact = prompts.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        if (All.Any(c => c.Name.StartsWith(name, StringComparison.Ordinal))) return null;
        var named = prompts.Where(p => p.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    /// <summary>What was typed after "/name" fills the prompt's first required variable (the first one if none is required).</summary>
    public static Dictionary<string, string> PromptValues(SavedPrompt prompt, string rest)
    {
        var target = TypedVariable(prompt);
        return target is not null && rest.Length > 0 ? new Dictionary<string, string> { [target.Name] = rest } : [];
    }

    /// <summary>The message to send for text typed as "//..." (a message that really begins with a slash).</summary>
    public static string Unescape(string text) => text.TrimStart().StartsWith("//") ? text.TrimStart()[1..] : text;

    /// <summary>Answers a command. Returns Markdown to show, or null when the command shows its own result.</summary>
    public async Task<string?> RunAsync(string name, string rest, ISlashCommandHost host)
    {
        var command = Resolve(name);
        if (command is null) return $"There is no command `/{name}`. Type `/help` to see them all.";
        return command.Name switch
        {
            "help" => Help(),
            "status" => await StatusAsync(host),
            "models" => await ModelsAsync(host),
            "model" => await ModelAsync(rest, host),
            "tools" => Tools(),
            "memories" => Memories(),
            "remember" => await RememberAsync(rest),
            "forget" => Forget(rest),
            "new" => NewChat(host),
            _ => null,
        };
    }

    private string Help()
    {
        var text = new StringBuilder("Commands are answered by the app straight away and are not sent to the assistant.\n\n");
        foreach (var command in All) text.Append($"- `{command.Usage}`: {command.Summary}\n");
        var saved = promptRepository.ListAll();
        if (saved.Count > 0)
        {
            text.Append("\nYour saved prompts put their text in the message box (Settings > Saved prompts):\n\n");
            foreach (var command in saved.Select(PromptCommand)) text.Append($"- `{command.Usage}`: {command.Summary}\n");
        }
        text.Append("\nTo send a message that starts with a slash, begin it with `//`.");
        return text.ToString();
    }

    private static string Percent(double? value) => value is null ? "n/a" : $"{value.Value.ToString("0", CultureInfo.InvariantCulture)}%";

    private async Task<string> StatusAsync(ISlashCommandHost host)
    {
        var baseUrl = settings.Lemonade.BaseUrl;
        LemonadeHealthInfo? health;
        try
        {
            health = await managementClient.GetHealthAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            return $"**Lemonade:** cannot be reached at {baseUrl} ({ex.Message}).";
        }
        var loaded = health?.AllModelsLoaded.Select(m => m.ModelName).ToList() ?? [];
        var model = host.CurrentModel;
        var lines = new List<string>
        {
            $"**Lemonade:** {(string.Equals(health?.Status, "ok", StringComparison.OrdinalIgnoreCase) ? "healthy" : health?.Status ?? "no answer")}, at {baseUrl}",
            $"**Chat model:** {(string.IsNullOrEmpty(model) ? "none chosen" : model)}" +
                (string.IsNullOrEmpty(model) ? "" : loaded.Contains(model, StringComparer.OrdinalIgnoreCase) ? " (loaded)" : " (not loaded)"),
            $"**Loaded now:** {(loaded.Count == 0 ? "nothing" : string.Join(", ", loaded))}",
        };
        try
        {
            if (await managementClient.GetSystemStatsAsync(CancellationToken.None) is { } stats)
            {
                var load = $"processor {Percent(stats.CpuPercent)}, graphics {Percent(stats.GpuPercent)}";
                if (stats.PrimaryGpu is { MemoryUsedGb: { } used, MemoryTotalGb: { } total } && total > 0)
                    load += $", graphics memory {used.ToString("0.0", CultureInfo.InvariantCulture)} of {total.ToString("0", CultureInfo.InvariantCulture)} GB";
                if (stats.MemoryGb is { } memory)
                    load += $", main memory in use {memory.ToString("0.0", CultureInfo.InvariantCulture)} GB";
                lines.Add($"**Server load:** {load}");
            }
        }
        catch
        {
            // Older Lemonade versions do not report it.
        }
        if (MemoryOn)
        {
            var remembered = memoryService.ListAllFacts();
            lines.Add($"**Memories:** {remembered.Count} ({remembered.Count(m => m.IsPinned)} pinned)");
        }
        lines.Add($"**Modules:** {moduleRegistry.AllModules.Count(m => m.IsEnabled)} of {moduleRegistry.AllModules.Count} switched on");
        return string.Join("\n\n", lines);
    }

    private static string Kind(IEnumerable<string> labels)
    {
        var set = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
        if (set.Contains("embeddings") || set.Contains("embedding")) return "Embedding";
        if (set.Contains("image")) return "Pictures";
        if (set.Contains("chat") || set.Contains("llm")) return "Chat";
        return "Other";
    }

    private async Task<string> ModelsAsync(ISlashCommandHost host)
    {
        List<LemonadeModelInfo> models;
        HashSet<string> loaded;
        try
        {
            models = await managementClient.ListDownloadedModelsAsync(CancellationToken.None);
            var health = await managementClient.GetHealthAsync(CancellationToken.None);
            loaded = new HashSet<string>(health?.AllModelsLoaded.Select(m => m.ModelName) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            return $"Cannot list the models: {ex.Message}";
        }
        var sections = new List<string>();
        foreach (var kind in new[] { "Chat", "Pictures", "Embedding", "Other" })
        {
            var names = models.Where(m => Kind(m.Labels) == kind).Select(m => m.Id).Order(StringComparer.Ordinal).ToList();
            if (names.Count == 0) continue;
            var rows = names.Select(name =>
            {
                var marks = new List<string>();
                if (string.Equals(name, host.CurrentModel, StringComparison.OrdinalIgnoreCase)) marks.Add("chosen");
                if (loaded.Contains(name)) marks.Add("loaded");
                return $"- {name}" + (marks.Count > 0 ? $" ({string.Join(", ", marks)})" : "");
            });
            sections.Add($"**{kind}**\n\n" + string.Join("\n", rows));
        }
        return sections.Count > 0 ? string.Join("\n\n", sections) : "No models are downloaded on this Lemonade.";
    }

    private async Task<string> ModelAsync(string rest, ISlashCommandHost host)
    {
        if (rest.Length == 0)
            return $"The chat model is {(string.IsNullOrEmpty(host.CurrentModel) ? "not chosen yet" : host.CurrentModel)}. Use `/model <name>` to switch.";
        if (host.IsBusy) return "Wait for the current reply to finish first.";
        List<string> chat;
        try
        {
            chat = (await managementClient.ListDownloadedModelsAsync(CancellationToken.None))
                .Where(m => Kind(m.Labels) == "Chat").Select(m => m.Id).ToList();
        }
        catch (Exception ex)
        {
            return $"Cannot list the models: {ex.Message}";
        }
        var exact = chat.Where(n => string.Equals(n, rest, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = exact.Count > 0 ? exact : chat.Where(n => n.Contains(rest, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return $"No chat model matches '{rest}'. Type `/models` to see them.";
        if (matches.Count > 1)
            return $"'{rest}' matches several chat models; be more precise:\n\n" + string.Join("\n", matches.Select(m => $"- {m}"));
        return await host.SwitchModelAsync(matches[0]);
    }

    private string Tools()
    {
        var lines = new List<string>();
        foreach (var module in moduleRegistry.AllModules.Where(m => m.IsEnabled))
        {
            List<string> tools;
            try { tools = module.GetTools().Select(t => t.Name).ToList(); }
            catch { tools = []; } // a module that cannot list its tools right now (an MCP server that is down)
            lines.Add($"- **{module.Name}**" + (tools.Count > 0 ? ": " + string.Join(", ", tools.Select(t => $"`{t}`")) : " (no tools of its own)"));
        }
        var text = lines.Count > 0 ? string.Join("\n", lines) : "No modules are switched on.";
        var off = moduleRegistry.AllModules.Where(m => !m.IsEnabled).Select(m => m.Name).ToList();
        if (off.Count > 0) text += $"\n\nSwitched off: {string.Join(", ", off)} (Settings > Modules).";
        return text;
    }

    private bool MemoryOn => moduleRegistry.AllModules.Any(m => m.ConfigKey == "Memory" && m.IsEnabled);
    private const string MemoryOff = "The Memory module is switched off (Settings > Modules).";

    // Pinned first, then newest first: the numbers /forget takes are the ones /memories shows.
    private List<MemoryItem> NumberedMemories() =>
        memoryService.ListAllFacts().OrderByDescending(m => m.IsPinned).ThenByDescending(m => m.CreatedAt).ToList();

    private string Memories()
    {
        if (!MemoryOn) return MemoryOff;
        var remembered = NumberedMemories();
        if (remembered.Count == 0) return "Nothing is remembered yet.";
        var rows = remembered.Select((m, i) => $"{i + 1}. {m.Content}" + (m.IsPinned ? " (pinned)" : ""));
        return string.Join("\n", rows) + "\n\n`/forget <number>` forgets one; Settings > Memories edits them.";
    }

    private async Task<string> RememberAsync(string rest)
    {
        if (!MemoryOn) return MemoryOff;
        if (rest.Length == 0) return "Say what to remember, e.g. `/remember I prefer metric units`.";
        try
        {
            return await memoryService.SaveFactAsync(rest, pinned: false, CancellationToken.None)
                ? "Remembered."
                : "Something very similar is already remembered.";
        }
        catch (Exception ex)
        {
            return $"Could not remember that (is the embedding model available?): {ex.Message}";
        }
    }

    private string Forget(string rest)
    {
        if (!MemoryOn) return MemoryOff;
        var remembered = NumberedMemories();
        if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > remembered.Count)
            return "Give the number of a memory from `/memories`, e.g. `/forget 2`.";
        var chosen = remembered[number - 1];
        memoryService.DeleteFact(chosen.Id);
        return $"Forgot: {chosen.Content}";
    }

    private static string? NewChat(ISlashCommandHost host)
    {
        host.NewChat();
        return null;
    }
}
