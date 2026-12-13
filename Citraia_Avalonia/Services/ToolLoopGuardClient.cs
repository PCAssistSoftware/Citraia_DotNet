using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using CitraiaAvalonia.Modules;

namespace CitraiaAvalonia.Services;

/// <summary>What the guard did, for the caller (a scheduled run) to say so in its chat.</summary>
public enum ToolLoopEvent
{
    /// <summary>The model kept repeating the same calls, so its tools were switched off and it was asked to write its answer.</summary>
    RepeatsSwitchedOffTools,

    /// <summary>The model asked for tools again even though they were switched off, so it never wrote an answer.</summary>
    KeptCallingTools,
}

/// <summary>
/// Sits next to the model, below the tool-calling loop, and keeps that loop from running a model round after round
/// without ever getting an answer. Two cases are handled, both ported from the Python edition:
///
/// - After three rounds in a row of nothing but refused repeats (see <see cref="TurnRepeats"/>), the tool being
///   repeated is switched off and the others stay, so a job can still save or send its report. The model is told so.
/// - On the last request the loop allows, or if there is nothing else to work with, or the model goes on asking for
///   what was switched off, no tools are offered. Taking them away is not enough on its own, because a model in a
///   loop simply asks for them again, so the model is also told why they are gone and to write its answer from what
///   it has found.
/// - If it asks for tools anyway, those calls are dropped from the reply so the loop ends there, rather than the
///   run carrying on to its limit.
///
/// Only what is sent is changed: the messages the loop and the saved chat hold are never touched.
/// </summary>
public sealed class ToolLoopGuardClient : DelegatingChatClient
{
    /// <summary>After this many rounds in a row in which every call was a refused repeat, something is switched off.</summary>
    public const int MaxRepeatRounds = 3;

    private const string WrapUp = " Write your final answer now, using what you have already found. If something could not be found, say so in the answer.";

    public const string LastRoundNotice = "[Notice] You have used all the tool steps allowed for this message, so no tools are available now." + WrapUp;

    public const string RepeatNotice = "[Notice] You keep making the same tool calls and getting the same results, so tools have been switched off." + WrapUp;

    /// <summary>What the model is told when the tool it kept repeating is taken away (the others stay).</summary>
    public static string BlockedNotice(IEnumerable<string> names)
    {
        var listed = string.Join(", ", names);
        return $"[Notice] You keep making the same {listed} calls and getting the same results, so {listed} has been " +
            "switched off for the rest of this task. Your other tools still work: carry on with them and finish what you " +
            "were asked to do (for example saving or sending your report) using what you have already found. If " +
            "something could not be found, say so.";
    }

    private readonly int _maxToolRounds;
    private readonly Action<ToolLoopEvent>? _onEvent;
    private readonly ILogger? _logger;

    public ToolLoopGuardClient(IChatClient inner, int maxToolRounds, Action<ToolLoopEvent>? onEvent = null, ILogger? logger = null)
        : base(inner)
    {
        _maxToolRounds = maxToolRounds;
        _onEvent = onEvent;
        _logger = logger;
    }

    private static bool IsToolRound(ChatMessage message) =>
        message.Role == ChatRole.Assistant && message.Contents.OfType<FunctionCallContent>().Any();

    private static string ResultText(object? result) => result switch
    {
        null => "",
        string text => text,
        JsonElement element => element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : element.GetRawText(),
        _ => result.ToString() ?? "",
    };

    /// <summary>True for a message of tool results in which every result is the refusal of a repeated call.</summary>
    private static bool IsAllRefusals(ChatMessage message)
    {
        var results = message.Contents.OfType<FunctionResultContent>().ToList();
        return message.Role == ChatRole.Tool && results.Count > 0 && results.All(r =>
            ResultText(r.Result) is var text &&
            (text.StartsWith(TurnRepeats.Refusal, StringComparison.Ordinal) ||
             text.StartsWith(TurnRepeats.FailedRefusal, StringComparison.Ordinal) ||
             text.StartsWith(TurnRepeats.BlockedRefusal, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Where the message being answered has got to: the rounds of tool calls run, whether every tool must now go,
    /// which ones are switched off, and after which message each of those was decided.
    /// </summary>
    public sealed record LoopState(int Rounds, bool AllOff, IReadOnlySet<string> SwitchedOff, IReadOnlyList<(int After, string Notice)> Notices);

    /// <summary>
    /// Works the state out from the messages alone, walking forward from the last user message, so every request
    /// reaches the same answer about the rounds before it.
    /// </summary>
    public static LoopState Inspect(IReadOnlyList<ChatMessage> messages, IReadOnlyCollection<string> offered)
    {
        var start = 0;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role == ChatRole.User)
            {
                start = i + 1;
                break;
            }
        }

        var rounds = 0;
        var streak = 0; // rounds in a row in which every call was refused
        var allOff = false;
        var names = new Dictionary<string, string>(); // call id to tool name
        var repeated = new SortedSet<string>(StringComparer.Ordinal);
        var switchedOff = new HashSet<string>();
        var notices = new List<(int, string)>();
        for (var i = start; i < messages.Count; i++)
        {
            var message = messages[i];
            if (IsToolRound(message))
            {
                rounds++;
                foreach (var call in message.Contents.OfType<FunctionCallContent>()) names[call.CallId] = call.Name;
            }
            if (message.Role != ChatRole.Tool) continue;

            if (!IsAllRefusals(message))
            {
                streak = 0;
                repeated.Clear();
                continue;
            }
            streak++;
            foreach (var result in message.Contents.OfType<FunctionResultContent>())
            {
                if (names.TryGetValue(result.CallId, out var name)) repeated.Add(name);
            }
            if (allOff || streak < MaxRepeatRounds) continue;

            // Take away only what is being repeated, if that leaves something to work with.
            var newly = repeated.Where(n => offered.Contains(n) && !switchedOff.Contains(n)).ToList();
            var left = offered.Any(n => n != ToolResultHolder.ReadMoreName && !switchedOff.Contains(n) && !newly.Contains(n));
            if (newly.Count > 0 && left)
            {
                switchedOff.UnionWith(newly);
                notices.Add((i, BlockedNotice(newly)));
                streak = 0;
                repeated.Clear();
            }
            else
            {
                allOff = true;
            }
        }
        return new LoopState(rounds, allOff, switchedOff, notices);
    }

    private (IEnumerable<ChatMessage> Messages, ChatOptions? Options, bool Withheld) Prepare(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var offered = options?.Tools?.Select(t => t.Name).ToList() ?? [];
        var state = Inspect(list, offered);
        TurnRepeats.Current?.SwitchOff(state.SwitchedOff);

        // A notice goes back in the same place on every later request, so what came before it never changes.
        IReadOnlyList<ChatMessage> sent = list;
        if (state.Notices.Count > 0)
        {
            var withNotices = list.ToList();
            for (var n = state.Notices.Count - 1; n >= 0; n--)
            {
                withNotices.Insert(state.Notices[n].After + 1, new ChatMessage(ChatRole.User, state.Notices[n].Notice));
            }
            sent = withNotices;
        }

        // The loop makes one request after its last round of tools; that one gets no tools.
        var lastRound = _maxToolRounds > 0 && state.Rounds > 0 && state.Rounds >= _maxToolRounds;
        if (!state.AllOff && !lastRound)
        {
            if (state.SwitchedOff.Count == 0 || options is null) return (sent, options, false);
            var fewer = options.Clone();
            fewer.Tools = [.. options.Tools!.Where(t => !state.SwitchedOff.Contains(t.Name))];
            _logger?.LogInformation("The model kept repeating the same calls, so these tools are switched off: {Tools}", string.Join(", ", state.SwitchedOff));
            return (sent, fewer, false);
        }

        if (state.AllOff)
        {
            _logger?.LogInformation("The model kept repeating the same tool calls, so its tools were switched off for the rest of this message");
            _onEvent?.Invoke(ToolLoopEvent.RepeatsSwitchedOffTools);
        }
        var withheldOptions = options?.Clone();
        if (withheldOptions is not null)
        {
            withheldOptions.Tools = null;
            withheldOptions.ToolMode = null;
        }
        return ([.. sent, new ChatMessage(ChatRole.User, state.AllOff ? RepeatNotice : LastRoundNotice)], withheldOptions, true);
    }

    /// <summary>Takes the tool calls out of a reply to a request that had no tools, noting that the model asked anyway.</summary>
    private bool DropCalls(IList<AIContent> contents)
    {
        var dropped = false;
        for (var i = contents.Count - 1; i >= 0; i--)
        {
            if (contents[i] is FunctionCallContent)
            {
                contents.RemoveAt(i);
                dropped = true;
            }
        }
        return dropped;
    }

    private void NoteKeptCalling()
    {
        _logger?.LogInformation("The model asked for tools again although they were switched off, so it never wrote an answer");
        _onEvent?.Invoke(ToolLoopEvent.KeptCallingTools);
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (sent, sentOptions, withheld) = Prepare(messages, options);
        var response = await base.GetResponseAsync(sent, sentOptions, cancellationToken);
        if (withheld && response.Messages.Count > 0)
        {
            var dropped = false;
            foreach (var message in response.Messages) dropped |= DropCalls(message.Contents);
            if (dropped) NoteKeptCalling();
        }
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (sent, sentOptions, withheld) = Prepare(messages, options);
        var dropped = false;
        await foreach (var update in base.GetStreamingResponseAsync(sent, sentOptions, cancellationToken))
        {
            if (withheld) dropped |= DropCalls(update.Contents);
            yield return update;
        }
        if (dropped) NoteKeptCalling();
    }
}
