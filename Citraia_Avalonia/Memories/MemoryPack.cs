using System.Text.Json;
using System.Text.Json.Serialization;

namespace CitraiaAvalonia.Memories;

/// <summary>
/// A memory pack: the remembered facts as a small JSON file, for keeping a copy or moving them to another copy of
/// the app. Only the text, whether each fact is pinned and when it was first remembered are kept. The embeddings are
/// left out because they only make sense to the model that made them, so an import works them out again with the
/// embedding model set at the time. The same format is read and written by every Citraia edition.
/// </summary>
public sealed class MemoryPack
{
    public const string FormatName = "citraia-memory-pack";
    /// <summary>Packs exported before the app was renamed (from Lemon Rind) carry this name, and are read the same way.</summary>
    public const string OldFormatName = "lemon-rind-memory-pack";
    public const int CurrentVersion = 1;
    public const int MaxMemories = 10_000;

    [JsonPropertyName("format")] public string Format { get; set; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; set; } = CurrentVersion;
    [JsonPropertyName("exported")] public DateTime Exported { get; set; } = DateTime.UtcNow;
    [JsonPropertyName("memories")] public List<MemoryPackEntry> Memories { get; set; } = [];

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static string Write(IEnumerable<MemoryItem> items)
    {
        var pack = new MemoryPack
        {
            Memories = items
                .OrderBy(m => m.CreatedAt)
                .Select(m => new MemoryPackEntry { Text = m.Content, Pinned = m.IsPinned, Created = m.CreatedAt.ToUniversalTime() })
                .ToList(),
        };
        return JsonSerializer.Serialize(pack, WriteOptions);
    }

    /// <summary>Reads a pack, or throws <see cref="FormatException"/> with a message fit to show the user.</summary>
    public static MemoryPack Read(string json)
    {
        MemoryPack? pack;
        try
        {
            pack = JsonSerializer.Deserialize<MemoryPack>(json);
        }
        catch (JsonException)
        {
            throw new FormatException("That file is not a memory pack (it is not valid JSON).");
        }
        if (pack is null || (pack.Format != FormatName && pack.Format != OldFormatName))
            throw new FormatException("That file is not a Citraia memory pack.");
        if (pack.Version > CurrentVersion)
            throw new FormatException("That memory pack was made by a newer version of Citraia.");
        if (pack.Memories.Count > MaxMemories)
            throw new FormatException($"That memory pack holds more than {MaxMemories:N0} memories.");
        return pack;
    }
}

public sealed class MemoryPackEntry
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("pinned")] public bool Pinned { get; set; }
    [JsonPropertyName("created")] public DateTime? Created { get; set; }
}

/// <summary>What an import did: new memories added, ones skipped because an almost identical one is already stored, and empty entries ignored.</summary>
public sealed record MemoryPackImportResult(int Added, int Duplicates, int Empty)
{
    public string Summary =>
        $"Imported {Added} {(Added == 1 ? "memory" : "memories")}" +
        (Duplicates > 0 ? $", skipped {Duplicates} already remembered" : "") +
        (Empty > 0 ? $", ignored {Empty} empty" : "") + ".";
}
