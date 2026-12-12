using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CitraiaAvalonia.Services;

/// <summary>What one trimming did: how many tool results it shortened, and the estimated size before and after.</summary>
public sealed record TrimReport(int Results, int TokensBefore, int TokensAfter);

/// <summary>
/// Shortening old tool results so a long unattended run does not make the model read an ever-growing conversation.
///
/// A scheduled job that searches and reads many pages sends the whole conversation back to the model on every round,
/// including every page it has read so far. After a while that is hundreds of thousands of tokens, and a server that
/// has to read them again (its saved copy of the earlier part can be lost) takes minutes before it writes a word.
/// Ported from the Python edition (chats/trimming.py), where a real run reached 230,000 tokens.
///
/// Once the conversation passes a size limit, the results of tool calls from earlier rounds are cut down to their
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
/// Sits between the tool-calling loop and the model, so it sees every request the loop makes. Once the messages about
/// to be sent are bigger than the limit it shortens the older tool results (see <see cref="HistoryTrimmer"/>).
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
    private int _trimmedUpTo; // results before this message index are always sent shortened

    public TrimmingChatClient(IChatClient inner, int limitTokens, Action<TrimReport>? onTrimmed = null, ILogger? logger = null)
        : base(inner)
    {
        _limitTokens = HistoryTrimmer.NormaliseLimit(limitTokens);
        _onTrimmed = onTrimmed;
        _logger = logger;
    }

    private IEnumerable<ChatMessage> Prepare(IEnumerable<ChatMessage> messages)
    {
        if (_limitTokens == 0) return messages;

        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var view = HistoryTrimmer.Shorten(list, _trimmedUpTo, out var alreadyShortened);
        var before = HistoryTrimmer.EstimateTokens(view);
        if (before <= _limitTokens) return view;

        var cutoff = HistoryTrimmer.CutoffFor(list, _limitTokens / 2);
        if (cutoff <= _trimmedUpTo) return view;

        var shortened = HistoryTrimmer.Shorten(list, cutoff, out var nowShortened);
        _trimmedUpTo = cutoff;
        var count = nowShortened - alreadyShortened; // the results this batch added to the ones already shortened
        if (count <= 0) return view;

        var report = new TrimReport(count, before, HistoryTrimmer.EstimateTokens(shortened));
        _logger?.LogInformation(
            "The conversation had grown to about {Before:N0} tokens, so {Results} older tool results were shortened (now about {After:N0} tokens)",
            report.TokensBefore, report.Results, report.TokensAfter);
        _onTrimmed?.Invoke(report);
        return shortened;
    }

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Prepare(messages), options, cancellationToken);

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(Prepare(messages), options, cancellationToken))
        {
            yield return update;
        }
    }
}
