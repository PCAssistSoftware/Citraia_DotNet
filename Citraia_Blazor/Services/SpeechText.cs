using System.Text.RegularExpressions;

namespace CitraiaBlazor.Services;

/// <summary>
/// Reading answers aloud: turns Markdown into plain sentences worth saying (no code blocks, tables, link addresses or
/// asterisks) and cuts them into pieces of a sensible size for the speaker. <see cref="SpeechStream"/> does it on a
/// reply that is still arriving, so the first sentence can be spoken while the model is still writing the rest.
/// </summary>
public static class SpeechText
{
    // A piece is not sent to the speaker until it has this many characters (a whole reply of one-word sentences would
    // otherwise be a hundred requests), except the first, which is spoken as soon as it makes a sentence so the voice
    // starts quickly.
    public const int FirstMinChars = 25;
    public const int MinChars = 70;

    // A longer sentence is cut at a comma or a space so no single request is long.
    public const int MaxChars = 320;

    private static readonly Regex Abbreviations = new(@"\b(?:e\.g|i\.e|dr|mr|mrs|ms|vs|st|prof)\.$", RegexOptions.IgnoreCase);
    private static readonly Regex SentenceEnd = new(@"(?<=[.!?…])\s+");
    private static readonly Regex Emoji = new(@"(?:[\uD83C-\uD83E][\uDC00-\uDFFF]|[☀-➿⌀-⏿⬀-⯿️‍])");
    private static readonly Regex NumberedItem = new(@"^\s*\d+[.)]$");

    /// <summary>Plain sentences from Markdown: one line per paragraph, list item or heading, each ending in a full stop.</summary>
    public static string Clean(string text)
    {
        // A fenced code block (and one that has not been closed yet): not worth hearing.
        text = Regex.Replace(text, "```.*?(?:```|\\z)", "\n", RegexOptions.Singleline);
        text = Regex.Replace(text, @"<[^>\n]+>", "");                    // HTML tags
        text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)", "");         // a picture: nothing to say
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");      // a link: say its words, not its address
        text = Regex.Replace(text, @"https?://\S+", "");                 // a bare web address
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (Regex.IsMatch(line, @"^[|\-:+\s]+$") || line.StartsWith('|')) continue;   // a table row, or the line under its header
            if (Regex.IsMatch(line.Replace(" ", ""), @"^([-*_])\1{2,}$")) continue;         // a horizontal rule
            line = Regex.Replace(line, @"^#{1,6}\s*", "");                                   // heading marks
            line = Regex.Replace(line, @"^>+\s*", "");                                       // quote marks
            line = Regex.Replace(line, @"^(?:[-*+•]|\d+[.)])\s+", "");                  // list markers
            line = Regex.Replace(line, @"(\*\*|__)(.+?)\1", "$2");                           // bold
            line = Regex.Replace(line, @"(?<![\w*])[*_](?=\S)(.+?)(?<=\S)[*_](?![\w*])", "$1"); // italic
            line = Regex.Replace(line, @"~~(.+?)~~", "$1");                                  // strike-through
            line = line.Replace("`", "");                                                    // inline code: say the words
            line = Emoji.Replace(line, "");
            line = Regex.Replace(line, @"\s+", " ").Trim(' ', '*', '_', '#', '>');
            if (!Regex.IsMatch(line, @"\w")) continue;
            if (".!?…:;,".IndexOf(line[^1]) < 0) line += ".";                           // a pause after a heading or list item
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    /// <summary>The sentences of already-clean text, keeping "e.g." and "Dr." with what follows.</summary>
    private static List<string> Sentences(string clean)
    {
        var found = new List<string>();
        foreach (var line in clean.Split('\n'))
        {
            var inLine = new List<string>();
            foreach (var raw in SentenceEnd.Split(line))
            {
                var piece = raw.Trim();
                if (piece.Length == 0) continue;
                if (inLine.Count > 0 && Abbreviations.IsMatch(inLine[^1])) inLine[^1] += " " + piece; // "e.g." or "Dr." does not end a sentence
                else inLine.Add(piece);
            }
            found.AddRange(inLine);
        }
        return found;
    }

    /// <summary>Pieces of at most <see cref="MaxChars"/>, cut at a comma or semicolon where possible, else at a space.</summary>
    private static List<string> CutLong(string sentence)
    {
        var pieces = new List<string>();
        var rest = sentence;
        while (rest.Length > MaxChars)
        {
            var window = rest[..MaxChars];
            var cut = Math.Max(Math.Max(window.LastIndexOf(", ", StringComparison.Ordinal), window.LastIndexOf("; ", StringComparison.Ordinal)),
                window.LastIndexOf(" - ", StringComparison.Ordinal));
            if (cut < MaxChars / 3) cut = window.LastIndexOf(' ');
            if (cut <= 0) cut = MaxChars;
            var take = Math.Min(cut + 1, rest.Length);
            pieces.Add(rest[..take].Trim());
            rest = rest[take..].Trim();
        }
        if (rest.Length > 0) pieces.Add(rest);
        return pieces;
    }

    /// <summary>All the pieces to speak for a finished piece of text.</summary>
    public static List<string> Pieces(string text)
    {
        var stream = new SpeechStream();
        var pieces = stream.Feed(text);
        pieces.AddRange(stream.Finish());
        return pieces;
    }

    internal static List<string> SentencesOf(string raw) => Sentences(Clean(raw));

    internal static List<string> Cut(string sentences) => CutLong(sentences);

    internal static bool EndsAbbreviation(string before) => Abbreviations.IsMatch(before) || NumberedItem.IsMatch(before);
}

/// <summary>
/// Turns a reply that arrives in pieces into the pieces of text to speak, as soon as each is ready. <see cref="Feed"/>
/// takes each new bit of the reply and returns the pieces that are now complete (often none); <see cref="Finish"/> returns
/// whatever is left once the reply is over. Nothing inside a code block that is still open is released.
/// </summary>
public sealed class SpeechStream
{
    private static readonly Regex Boundary = new(@"[.!?…]\s|\n");

    private string _buffer = "";                  // raw Markdown not yet released
    private readonly List<string> _waiting = [];  // clean sentences waiting to make a piece long enough
    private bool _first = true;

    public List<string> Feed(string text)
    {
        _buffer += text;
        var cut = SafeCut();
        if (cut > 0)
        {
            var head = _buffer[..cut];
            _buffer = _buffer[cut..];
            _waiting.AddRange(SpeechText.SentencesOf(head));
        }
        return Release(final: false);
    }

    public List<string> Finish()
    {
        _waiting.AddRange(SpeechText.SentencesOf(_buffer));
        _buffer = "";
        return Release(final: true);
    }

    private List<string> Release(bool final)
    {
        var pieces = new List<string>();
        while (_waiting.Count > 0)
        {
            var wanted = _first ? SpeechText.FirstMinChars : SpeechText.MinChars;
            var taken = 0;
            var size = 0;
            foreach (var sentence in _waiting)
            {
                taken++;
                size += sentence.Length + 1;
                if (size >= wanted) break;
            }
            if (size < wanted && !final) break;
            var joined = string.Join(" ", _waiting.Take(taken));
            _waiting.RemoveRange(0, taken);
            pieces.AddRange(SpeechText.Cut(joined));
            _first = false;
        }
        return pieces;
    }

    /// <summary>Where in the buffer the text so far can be released: after a sentence or a line, never inside a code block.</summary>
    private int SafeCut()
    {
        var best = 0;
        foreach (Match match in Boundary.Matches(_buffer))
        {
            if (CountFences(match.Index) % 2 == 1) continue; // inside a code block (open, or its closing line not yet seen)
            if (match.Value != "\n")
            {
                var lineStart = match.Index == 0 ? 0 : _buffer.LastIndexOf('\n', match.Index - 1) + 1;
                if (_buffer[lineStart..].TrimStart().StartsWith('|')) continue; // inside a table row: wait for the end of the line
                var before = _buffer.Substring(lineStart, match.Index + 1 - lineStart);
                if (SpeechText.EndsAbbreviation(before)) continue; // "e.g." or the "1." of a numbered list does not end a sentence
            }
            best = match.Index + match.Length;
        }
        return best;
    }

    private int CountFences(int end)
    {
        var count = 0;
        var at = 0;
        while (at + 3 <= end)
        {
            var found = _buffer.IndexOf("```", at, StringComparison.Ordinal);
            if (found < 0 || found + 3 > end) break;
            count++;
            at = found + 3;
        }
        return count;
    }
}
