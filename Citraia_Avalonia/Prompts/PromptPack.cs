using System.Text.Json;
using System.Text.Json.Serialization;

namespace CitraiaAvalonia.Prompts;

/// <summary>
/// A prompt pack: saved prompts as a small JSON file, for keeping a copy or moving them to another copy of the app.
/// The same format is read and written by every Citraia edition:
/// <c>{"format": "citraia-prompt-pack", "version": 1, "exported": "...", "prompts": [{"name", "description", "text", "send_now"}]}</c>
/// </summary>
public sealed class PromptPack
{
    public const string FormatName = "citraia-prompt-pack";
    public const int CurrentVersion = 1;
    public const int MaxPrompts = 2_000;

    [JsonPropertyName("format")] public string Format { get; set; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; set; } = CurrentVersion;
    [JsonPropertyName("exported")] public DateTime Exported { get; set; } = DateTime.UtcNow;
    [JsonPropertyName("prompts")] public List<JsonElement> Prompts { get; set; } = [];

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static string Write(IEnumerable<SavedPrompt> prompts)
    {
        var pack = new PromptPack
        {
            Prompts = prompts
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => JsonSerializer.SerializeToElement(new PromptPackEntry
                {
                    Name = p.Name, Description = p.Description, Text = p.Body, SendNow = p.SendNow,
                }))
                .ToList(),
        };
        return JsonSerializer.Serialize(pack, WriteOptions);
    }

    /// <summary>Reads a pack, or throws <see cref="FormatException"/> with a message fit to show the user.</summary>
    public static List<PromptPackEntry> Read(string json)
    {
        PromptPack? pack;
        try
        {
            pack = JsonSerializer.Deserialize<PromptPack>(json);
        }
        catch (JsonException)
        {
            throw new FormatException("That file is not a prompt pack (it is not valid JSON).");
        }
        if (pack is null || pack.Format != FormatName)
            throw new FormatException("That file is not a Citraia prompt pack.");
        if (pack.Version > CurrentVersion)
            throw new FormatException("That prompt pack was made by a newer version of Citraia.");
        if (pack.Prompts.Count > MaxPrompts)
            throw new FormatException($"That prompt pack holds more than {MaxPrompts:N0} prompts.");
        // Anything in the list that is not an object is ignored, and a field of the wrong type counts as empty.
        return pack.Prompts
            .Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => new PromptPackEntry
            {
                Name = Text(item, "name"),
                Description = Text(item, "description"),
                Text = Text(item, "text"),
                SendNow = item.TryGetProperty("send_now", out var send) && send.ValueKind == JsonValueKind.True,
            })
            .ToList();
    }

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>Adds the pack's prompts. A name that is already used (or cannot be used) is skipped, never overwritten.</summary>
    public static PromptPackImportResult Import(PromptRepository repository, string json)
    {
        int added = 0, duplicates = 0, invalid = 0;
        foreach (var entry in Read(json))
        {
            if (repository.Find(entry.Name) is not null)
            {
                duplicates++;
                continue;
            }
            try
            {
                repository.Add(entry.Name, entry.Text, entry.Description, entry.SendNow);
                added++;
            }
            catch (PromptException)
            {
                invalid++;
            }
        }
        return new PromptPackImportResult(added, duplicates, invalid);
    }
}

public sealed class PromptPackEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("send_now")] public bool SendNow { get; set; }
}

/// <summary>What an import did: prompts added, ones skipped because the name is used, and ones that could not be used.</summary>
public sealed record PromptPackImportResult(int Added, int Duplicates, int Invalid)
{
    public string Summary =>
        $"Imported {Added} {(Added == 1 ? "prompt" : "prompts")}" +
        (Duplicates > 0 ? $", skipped {Duplicates} whose name is already used" : "") +
        (Invalid > 0 ? $", ignored {Invalid} that could not be used" : "") + ".";
}
