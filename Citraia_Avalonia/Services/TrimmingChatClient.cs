using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CitraiaAvalonia.Services;

/// <summary>What one trimming did: how many tool results it shortened, and the estimated size before and after.</summary>
public sealed record TrimReport(int Results, int TokensBefore, int TokensAfter);

/// <summary>
/// Shortening old tool results when a long unattended run has grown too big.
///
/// A scheduled job that searches and reads many pages sends the whole conversation back to the model on every round,
/// including every page it has read so far. After a while that is hundreds of thousands of tokens, and a server that
/// has to read them again (its saved copy of the earlier part can be lost) takes minutes before it writes a word.
/// Ported from the Python edition (chats/trimming.py), where a real run reached 230,000 tokens.
///
/// It is not free (the server reads the conversation again after a cut, and the model loses what was cut), so by
/// default it happens only when the server refuses a request as too long for the model's context window; a size limit
/// can also be set. Then the results of tool calls from earlier rounds are cut down to their
/// first few hundred characters, in one go, and well past the limit (down to about half of it, keeping fewer whole
/// rounds if that is what it takes) so the next cut is many rounds away: every cut makes the server read the
/// conversation again. The newest rounds are kept whole, and so are the model's own words, so
/// whatever it wrote down as it went carries on. Only what is *sent* is shorter: the messages the caller holds (and
/// so the saved chat) keep every result in full, because nothing here changes a message in place.
/// </summary>
public static class HistoryTrimmer
{
    /// <summary>A rough rule for mixed web text and JSON; only used to compare with the limit.</summary>
    public const double CharsPerToken = 3.5;

    /// <summary>A smaller limit would shorten results every round, which costs more than it saves.</summary>
    public const int MinLimitTokens = 20_000;

    /// <summary>The results of this many of the newest tool rounds are always kept whole.</summary>
    public const int KeepRounds = 3;

    /// <summary>How much of a shortened result is kept.</summary>
    public const int KeepChars = 600;

    /// <summary>A result shorter than this is not worth shortening.</summary>
    public const int MinTrimChars = 1_500;

    public const string Mark = "[... older tool result shortened";

    /// <summary>0 means never; a value under the minimum is raised to it.</summary>
    public static int NormaliseLimit(int tokens) => tokens <= 0 ? 0 : Math.Max(tokens, MinLimitTokens);

    public static int EstimateTokens(IEnumerable<ChatMessage> messages) =>
        (int)Math.Round(messages.Sum(MessageChars) / CharsPerToken);

    private static string ResultText(object? result) => result switch
    {
        null => "",
        string text => text,
        JsonElement element => element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : element.GetRawText(),
        _ => result.ToString() ?? "",
    };

    /// <summary>How many characters of text one message carries (pictures are not counted).</summary>
    public static int MessageChars(ChatMessage message)
    {
        var size = 0;
        foreach (var content in message.Contents)
        {
            switch (content)
            {
                case TextContent text:
                    size += text.Text?.Length ?? 0;
                    break;
                case FunctionCallContent call:
                    size += call.Name.Length;
                    if (call.Arguments is not null)
                    {
                        size += JsonSerializer.Serialize(call.Arguments).Length;
                    }
                    break;
                case FunctionResultContent result:
                    size += ResultText(result.Result).Length;
                    break;
            }
        }
        return size;
    }

    private static bool IsToolRound(ChatMessage message) =>
        message.Role == ChatRole.Assistant && message.Contents.OfType<FunctionCallContent>().Any();

    /// <summary>
    /// The index from which the messages count as recent: that of the assistant message that started the
    /// <paramref name="keepRounds"/>th newest round of tool calls. 0 while there are not more rounds than that.
    /// </summary>
    public static int CutoffIndex(IReadOnlyList<ChatMessage> messages, int keepRounds = KeepRounds)
    {
        var rounds = new List<int>();
        for (var i = 0; i < messages.Count; i++)
        {
            if (IsToolRound(messages[i])) rounds.Add(i);
        }
        var keep = Math.Max(1, keepRounds);
        return rounds.Count <= keep ? 0 : rounds[^keep];
    }

    /// <summary>
    /// The cutoff to use once the limit is passed: the usual one, or an earlier one (one round fewer kept whole each
    /// time, never fewer than the newest round) while the shortened conversation is still bigger than
    /// <paramref name="targetTokens"/>. 0 while there are too few rounds to cut anything.
    /// </summary>
    public static int CutoffFor(IReadOnlyList<ChatMessage> messages, int targetTokens, int keepRounds = KeepRounds)
    {
        var cutoff = 0;
        for (var keep = Math.Max(1, keepRounds); keep >= 1; keep--)
        {
            var candidate = CutoffIndex(messages, keep);
            if (candidate == 0) continue; // too few rounds at this setting; a smaller one may work
            cutoff = candidate;
            if (EstimateTokens(Shorten(messages, cutoff, out _)) <= targetTokens) break;
        }
        return cutoff;
    }

    /// <summary>
    /// The calls (as <see cref="TurnRepeats"/> knows them) whose results are shortened when the cutoff moves from
    /// <paramref name="from"/> to <paramref name="upTo"/>.
    /// </summary>
    public static IEnumerable<string> ShortenedCalls(IReadOnlyList<ChatMessage> messages, int from, int upTo)
    {
        var made = new Dictionary<string, string>(); // call id to the call's key, the latest round winning
        for (var i = 0; i < upTo && i < messages.Count; i++)
        {
            foreach (var content in messages[i].Contents)
            {
                if (content is FunctionCallContent call)
                {
                    var key = TurnRepeats.KeyFor(call.Name, call.Arguments ?? new Dictionary<string, object?>());
                    if (key is not null) made[call.CallId] = key;
                }
                else if (i >= from && messages[i].Role == ChatRole.Tool && content is FunctionResultContent result
                    && ResultText(result.Result).Length >= MinTrimChars && made.TryGetValue(result.CallId, out var answered))
                {
                    yield return answered;
                }
            }
        }
    }

    /// <summary>
    /// A copy of the messages in which every long tool result before <paramref name="upTo"/> is shortened. The
    /// messages given are never changed; a message with nothing to shorten is passed on as it is.
    /// </summary>
    public static List<ChatMessage> Shorten(IReadOnlyList<ChatMessage> messages, int upTo, out int shortened)
    {
        shortened = 0;
        var view = new List<ChatMessage>(messages.Count);
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (i >= upTo || message.Role != ChatRole.Tool || !message.Contents.OfType<FunctionResultContent>().Any())
            {
                view.Add(message);
                continue;
            }

            var changed = false;
            var contents = new List<AIContent>(message.Contents.Count);
            foreach (var content in message.Contents)
            {
                if (content is FunctionResultContent result)
                {
                    var text = ResultText(result.Result);
                    if (text.Length >= MinTrimChars)
                    {
                        var leftOut = text.Length - KeepChars;
                        contents.Add(new FunctionResultContent(result.CallId,
                            $"{text[..KeepChars]}\n\n{Mark} to keep the conversation small: {leftOut:N0} more characters left out. If you need them, run the tool again.]"));
                        shortened++;
                        changed = true;
                        continue;
                    }
                }
                contents.Add(content);
            }

            view.Add(changed
                ? new ChatMessage(message.Role, contents)
                {
                    AuthorName = message.AuthorName,
                    MessageId = message.MessageId,
                    CreatedAt = message.CreatedAt,
                    AdditionalProperties = message.AdditionalProperties,
                }
                : message);
        }
        return view;
    }
}

/// <summary>
/// Sits between the tool-calling loop and the model, so it sees every request the loop makes. When the server refuses
/// a request as too long (and, if a limit is set, once the messages about to be sent are bigger than it) it shortens
/// the older tool results (see <see cref="HistoryTrimmer"/>) and carries on.
///
/// It does this in one batch and then remembers how far it went: results before that point are always sent shortened,
/// and the point only moves on when the conversation has grown past the limit again. Shortening one more result every
/// round instead would change an old message every round, which makes the server read everything after it again.
/// </summary>
public sealed class TrimmingChatClient : DelegatingChatClient
{
    private readonly int _limitTokens;
    private readonly Action<TrimReport>? _onTrimmed;
    private readonly ILogger? _logger;
    private readonly bool _shortenWhenFull;
    private int _trimmedUpTo; // results before this message index are always sent shortened

    public TrimmingChatClient(IChatClient inner, int limitTokens, Action<TrimReport>? onTrimmed = null, ILogger? logger = null,
        bool shortenWhenFull = false)
        : base(inner)
    {
        _shortenWhenFull = shortenWhenFull;
        _limitTokens = HistoryTrimmer.NormaliseLimit(limitTokens);
        _onTrimmed = onTrimmed;
        _logger = logger;
    }

    private IReadOnlyList<ChatMessage> Prepare(IReadOnlyList<ChatMessage> messages)
    {
        if (_limitTokens == 0 && _trimmedUpTo == 0) return messages;

        var view = HistoryTrimmer.Shorten(messages, _trimmedUpTo, out _);
        if (_limitTokens == 0 || HistoryTrimmer.EstimateTokens(view) <= _limitTokens) return view;

        return ShortenMore(messages, _limitTokens / 2) ?? view;
    }

    /// <summary>Moves the cutoff on so about <paramref name="targetTokens"/> are sent. Null when there is nothing more to shorten.</summary>
    private List<ChatMessage>? ShortenMore(IReadOnlyList<ChatMessage> messages, int targetTokens)
    {
        var from = _trimmedUpTo;
        var cutoff = HistoryTrimmer.CutoffFor(messages, targetTokens);
        if (cutoff <= from) return null;

        var before = HistoryTrimmer.EstimateTokens(HistoryTrimmer.Shorten(messages, from, out var alreadyShortened));
        var shortened = HistoryTrimmer.Shorten(messages, cutoff, out var nowShortened);
        _trimmedUpTo = cutoff;
        var count = nowShortened - alreadyShortened; // the results this batch added to the ones already shortened
        if (count <= 0) return null;

        // The model no longer holds these results, so asking for one of them again is not a repeat.
        foreach (var call in HistoryTrimmer.ShortenedCalls(messages, from, cutoff)) TurnRepeats.Current?.Forgive(call);

        var report = new TrimReport(count, before, HistoryTrimmer.EstimateTokens(shortened));
        _logger?.LogInformation(
            "The conversation had grown to about {Before:N0} tokens, so {Results} older tool results were shortened (now about {After:N0} tokens)",
            report.TokensBefore, report.Results, report.TokensAfter);
        _onTrimmed?.Invoke(report);
        return shortened;
    }

    /// <summary>What to send instead after the server refused a request as too long, or null to let the error through.</summary>
    private List<ChatMessage>? AfterRefusal(Exception error, IReadOnlyList<ChatMessage> messages)
    {
        if (!_shortenWhenFull || !ContextOverflow.IsOverflow(error)) return null;
        var sent = HistoryTrimmer.EstimateTokens(HistoryTrimmer.Shorten(messages, _trimmedUpTo, out _));
        return ShortenMore(messages, sent / 2);
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var sent = Prepare(list);
        while (true)
        {
            try
            {
                return await base.GetResponseAsync(sent, options, cancellationToken);
            }
            catch (Exception error)
            {
                var fewer = AfterRefusal(error, list); // each time shortens something new, so this ends
                if (fewer is null) throw;
                sent = fewer;
            }
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var sent = Prepare(list);
        var again = true;
        while (again)
        {
            again = false;
            var started = false; // a reply that has begun to arrive cannot be asked for again
            await using var updates = base.GetStreamingResponseAsync(sent, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync()) break;
                }
                catch (Exception error) when (!started)
                {
                    var fewer = AfterRefusal(error, list);
                    if (fewer is null) throw;
                    sent = fewer;
                    again = true;
                    break;
                }
                started = true;
                yield return updates.Current;
            }
        }
    }
}
