using System.Text;
using System.Text.RegularExpressions;

namespace CitraiaAvalonia.Services;

/// <summary>
/// What is kept, and what the model is told, when a reply is interrupted by a new message: the half-written answer
/// stays in the chat (marked), and the new message carries a note that it arrived while the model was still working.
/// </summary>
public static class TurnInterrupt
{
    public const string Mark = "[Interrupted]";
    public const string EmptyMark = "[Interrupted before an answer was written]";
    private const int ResultLimit = 2000;
    private const int AllResultsLimit = 8000;

    /// <summary>The half-written answer as it is kept: closed off if it stopped inside a code block, and marked.</summary>
    public static string KeptText(string partial)
    {
        partial = partial.Trim();
        if (partial.Length == 0) return EmptyMark;
        if (Regex.Matches(partial, "```").Count % 2 == 1) partial += "\n```";
        return $"{partial}\n\n{Mark}";
    }

    /// <summary>
    /// Put in front of the new message (for the model only). Tool results are not carried from one message to the next,
    /// so the tools that had already run are listed with what they returned, to save running them again.
    /// </summary>
    public static string Note(IEnumerable<(string Call, string? Result)> toolsRun)
    {
        var list = new StringBuilder();
        foreach (var (call, result) in toolsRun)
        {
            var text = result is null ? "(did not finish)" : result.Length > ResultLimit ? result[..ResultLimit] + " ..." : result;
            if (list.Length + text.Length > AllResultsLimit) text = "(result left out to save space)";
            list.Append("\n- ").Append(call.Length > 300 ? call[..300] + " ..." : call).Append(": ").Append(text);
        }
        return list.Length == 0
            ? TurnSteering.Prefix
            : $"Before you were interrupted you had already run these tools. Use what they returned rather than running them again:{list}\n\n{TurnSteering.Prefix}";
    }
}
