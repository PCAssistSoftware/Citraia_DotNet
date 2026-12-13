using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace CitraiaAvalonia.Modules;

/// <summary>A {{file:...}} argument that cannot be filled in; the message goes back to the model.</summary>
public sealed class FileReferenceException(string message) : Exception(message);

/// <summary>What was filled in for the call that is running, so a permission question can show the short arguments.</summary>
public sealed record FilledArguments(IReadOnlyDictionary<string, object?> AsAsked, IReadOnlyList<string> Notes);

/// <summary>
/// {{file:name}}: hands a saved file to a tool without the model typing it out again.
///
/// A model that has written a long report to a file and now has to email it would
/// otherwise generate the whole report a second time, as an argument of the email
/// tool. That costs as much time as writing it did, fills the context window with
/// a second copy, and the second copy can differ from the first. Instead the model
/// gives {{file:report.html}} as the argument, and the text of the file is put
/// there just before the tool runs.
///
/// The arguments are copied before anything is filled in: the original dictionary
/// is the one kept in the conversation, which must go on holding the short
/// reference.
///
/// The reference has to be the whole value of an argument. One buried in a longer
/// text would reach the tool as written, so when it names a real file the call is
/// refused instead.
/// </summary>
public static partial class FileReferences
{
    private static readonly AsyncLocal<FilledArguments?> FilledNow = new();

    /// <summary>Set while a tool with filled-in arguments is running; null otherwise.</summary>
    public static FilledArguments? Current
    {
        get => FilledNow.Value;
        set => FilledNow.Value = value;
    }

    [GeneratedRegex(@"\{\{\s*file\s*:\s*([^{}\r\n]+?)\s*\}\}")]
    private static partial Regex Reference();

    /// <summary>
    /// The arguments with every whole-value reference replaced by the file's text. The same object comes back,
    /// and filled is null, when there was nothing to replace.
    /// </summary>
    public static AIFunctionArguments Expand(AIFunctionArguments arguments, Func<string, string> read, out FilledArguments? filled)
    {
        var notes = new List<string>();
        var changed = new Dictionary<string, object?>();

        string Fill(string text)
        {
            var trimmed = text.Trim();
            var first = Reference().Match(trimmed);
            if (first.Success && first.Index == 0 && first.Length == trimmed.Length)
            {
                var path = first.Groups[1].Value;
                var content = Read(path, read);
                notes.Add($"{{{{file:{path}}}}} will be replaced with the whole of that file ({content.Length:N0} characters).");
                return content;
            }
            foreach (Match part in Reference().Matches(text))
            {
                try { Read(part.Groups[1].Value, read); }
                catch (FileReferenceException) { continue; } // not a file: ordinary text that looks like a reference
                throw new FileReferenceException($"{part.Value} only works as the whole value of an argument, with no other text around it.");
            }
            return text;
        }

        foreach (var (name, value) in arguments)
        {
            var replacement = Walk(value, Fill);
            if (!ReferenceEquals(replacement, value)) changed[name] = replacement;
        }

        if (changed.Count == 0)
        {
            filled = null;
            return arguments;
        }

        var copy = arguments.ToDictionary(a => a.Key, a => a.Value);
        filled = new FilledArguments(arguments.ToDictionary(a => a.Key, a => a.Value), notes);
        foreach (var (name, value) in changed) copy[name] = value;
        return new AIFunctionArguments(copy) { Services = arguments.Services, Context = arguments.Context };
    }

    private static string Read(string path, Func<string, string> read)
    {
        try { return read(path); }
        catch (FileReferenceException) { throw; }
        catch (Exception ex) { throw new FileReferenceException(ex.Message); }
    }

    /// <summary>The value with its strings passed through fill; the very same object if none of them changed.</summary>
    private static object? Walk(object? value, Func<string, string> fill)
    {
        switch (value)
        {
            case string text:
                var filled = fill(text);
                return filled == text ? value : filled;
            case JsonElement { ValueKind: JsonValueKind.String } element:
                var original = element.GetString()!;
                var replaced = fill(original);
                return replaced == original ? value : JsonSerializer.SerializeToElement(replaced);
            case JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Array } element:
                var node = JsonNode.Parse(element.GetRawText())!;
                return WalkNode(node, fill) ? JsonSerializer.SerializeToElement(node) : value;
            default:
                return value;
        }
    }

    private static bool WalkNode(JsonNode node, Func<string, string> fill)
    {
        var changed = false;
        if (node is JsonObject map)
        {
            foreach (var key in map.Select(p => p.Key).ToList())
            {
                if (map[key] is JsonValue item && item.TryGetValue<string>(out var text))
                {
                    var filled = fill(text);
                    if (filled != text) { map[key] = filled; changed = true; }
                }
                else if (map[key] is { } child) changed |= WalkNode(child, fill);
            }
        }
        else if (node is JsonArray list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is JsonValue item && item.TryGetValue<string>(out var text))
                {
                    var filled = fill(text);
                    if (filled != text) { list[i] = filled; changed = true; }
                }
                else if (list[i] is { } child) changed |= WalkNode(child, fill);
            }
        }
        return changed;
    }
}
