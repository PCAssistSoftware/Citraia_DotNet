using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using ColorTextBlock.Avalonia;

namespace CitraiaAvalonia.Controls;

/// <summary>
/// Marks the words a chat search found inside a message bubble that is already on screen. A bubble's text is drawn by
/// the Markdown library as a tree of its own text controls (CTextBlock holding CRun pieces), so this walks the tree and
/// splits each run of text at the typed words, giving the matched pieces the "MatchBg" background (the same colour the
/// sidebar uses). Only the beginnings of words are marked, like the search itself ("hik" in "hiking"). The marks last
/// as long as the bubble does.
/// </summary>
public static class SearchMarker
{
    [ThreadStatic] private static bool _darkText;

    // What a piece keeps from the run it was cut from (only what was set on that run, so the rest is still inherited).
    private static readonly string[] CopiedLook =
    [
        "Foreground", "FontFamily", "FontSize", "FontStyle", "FontWeight", "FontStretch",
        "IsUnderline", "IsStrikethrough", "TextVerticalAlignment",
    ];

    /// <param name="wordStartOnly">True (the default) marks only where a word begins, like the chat search; false marks anywhere, like find in this chat.</param>
    public static void Mark(Control bubble, IEnumerable<string> words, bool wordStartOnly = true)
    {
        var escaped = words.Where(w => w.Length > 0).Select(Regex.Escape).ToList();
        if (escaped.Count == 0) return;
        var pattern = new Regex((wordStartOnly ? @"(?<![\p{L}\p{N}])" : "") + "(?:" + string.Join("|", escaped) + ")", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!bubble.TryFindResource("MatchBg", bubble.ActualThemeVariant, out var found) || found is not IBrush brush) return;

        // The light theme's highlight is pale, so a marked word gets dark text even inside a white-on-blue bubble.
        _darkText = bubble.ActualThemeVariant != Avalonia.Styling.ThemeVariant.Dark;
        foreach (var block in bubble.GetVisualDescendants().OfType<CTextBlock>().ToList())
            MarkInlines(block.Content, pattern, brush);
    }

    private static void MarkInlines(IList<CInline> inlines, Regex pattern, IBrush brush)
    {
        for (var i = 0; i < inlines.Count; i++)
        {
            switch (inlines[i])
            {
                case CSpan span:
                    if (span.Content is IList<CInline> inner) MarkInlines(inner, pattern, brush); // bold, italic, links and so on
                    break;
                case CRun run when run.GetType() == typeof(CRun) && !string.IsNullOrEmpty(run.Text) && pattern.IsMatch(run.Text):
                    var pieces = Split(run, pattern, brush);
                    inlines.RemoveAt(i);
                    for (var k = 0; k < pieces.Count; k++) inlines.Insert(i + k, pieces[k]);
                    i += pieces.Count - 1;
                    break;
            }
        }
    }

    /// <summary>The run's text in pieces, each match as its own run with the highlight background and the look of the original.</summary>
    private static List<CRun> Split(CRun original, Regex pattern, IBrush brush)
    {
        var text = original.Text!;
        var pieces = new List<CRun>();
        var at = 0;
        foreach (Match match in pattern.Matches(text))
        {
            if (match.Index > at) pieces.Add(Piece(original, text[at..match.Index], null));
            pieces.Add(Piece(original, match.Value, brush));
            at = match.Index + match.Length;
        }
        if (at < text.Length) pieces.Add(Piece(original, text[at..], null));
        return pieces;
    }

    private static readonly IBrush DarkText = new SolidColorBrush(Color.Parse("#1B1F27"));

    private static CRun Piece(CRun from, string text, IBrush? background)
    {
        var run = new CRun { Text = text };
        foreach (var property in AvaloniaPropertyRegistry.Instance.GetRegistered(typeof(CRun)))
        {
            if (Array.IndexOf(CopiedLook, property.Name) >= 0 && from.IsSet(property))
                run.SetValue(property, from.GetValue(property));
        }
        if (background is not null)
        {
            run.Background = background;
            if (_darkText) run.Foreground = DarkText;
        }
        else if (from.IsSet(CRun.BackgroundProperty)) run.Background = from.Background;
        return run;
    }
}
