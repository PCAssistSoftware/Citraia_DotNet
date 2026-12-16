namespace CitraiaAvalonia.ViewModels;

/// <summary>
/// Find in this chat: where a typed text occurs in the open chat's messages. Each occurrence is one entry, in reading
/// order, so the find bar can say "3 of 12" and step through them. The search ignores upper/lower case and matches
/// anywhere in a word (like a browser's find), in the message text only (not the thinking panel or the tool lists).
/// A reply still streaming in is left out, because its text is changing.
/// </summary>
public static class ChatFind
{
    public const int MaxMatches = 5000;

    public static List<(ChatMessageViewModel Bubble, int Occurrence)> FindAll(IEnumerable<ChatMessageViewModel> messages, string query)
    {
        var found = new List<(ChatMessageViewModel, int)>();
        if (string.IsNullOrEmpty(query)) return found;

        foreach (var bubble in messages)
        {
            if (bubble.IsStreaming || string.IsNullOrEmpty(bubble.Text)) continue;
            var occurrence = 0;
            for (var at = bubble.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0 && found.Count < MaxMatches;
                 at = bubble.Text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
            {
                found.Add((bubble, occurrence++));
            }
            if (found.Count >= MaxMatches) break;
        }
        return found;
    }
}
