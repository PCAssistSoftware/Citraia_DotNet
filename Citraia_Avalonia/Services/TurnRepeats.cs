using System.Text.Json;

namespace CitraiaAvalonia.Services;

/// <summary>
/// Stops a scheduled job from making the same tool call over and over.
///
/// A model in a real run asked for the same two searches again and again, got the same results each time, and carried
/// on until it had used every tool round without ever writing its report. Nobody is watching a job to say "stop
/// repeating yourself", so a call with exactly the same arguments is run at most twice; a third time it is not run and
/// the model is told it already has that result. A call that failed counts too: one retry is allowed, but a page that
/// refuses every request would otherwise be asked for again and again. Ported from the Python edition
/// (chats/conversation.py).
///
/// Like TurnUsage, one belongs to the code that began the run and everything it awaits, so a chat and a job running
/// together are kept apart. Only the job runner begins one: ordinary chats may repeat a call as often as they like.
/// </summary>
public sealed class TurnRepeats
{
    /// <summary>How often the same call may run in one message.</summary>
    public const int MaxSameCalls = 2;

    /// <summary>A result that has since been shortened may be fetched again, but never more often than this.</summary>
    public const int MaxSameCallsInAll = 5;

    /// <summary>What the model gets back instead of a result when it repeats a call.</summary>
    public const string Refusal =
        "You have already made this exact call and got the same result, so it was not run again. Do not repeat it. " +
        "Use what you already have, or try something different.";

    /// <summary>What the model gets back when it repeats a call that ended in an error.</summary>
    public const string FailedRefusal =
        "You have already made this exact call and it failed, so it was not run again. Do not repeat it. Try something " +
        "different, or carry on without it.";

    /// <summary>What the model gets back when it calls a tool that was switched off for repeating.</summary>
    public const string BlockedRefusal =
        "This tool has been switched off for the rest of this task, because the same calls kept being repeated. It was " +
        "not run. Use what you already have, and carry on with your other tools.";

    private static readonly AsyncLocal<TurnRepeats?> CurrentTurn = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counts = []; // runs whose result the model still has
    private readonly Dictionary<string, int> _runs = [];   // every run, never taken back
    private readonly HashSet<string> _failed = [];        // calls whose latest run ended in an error
    private readonly HashSet<string> _switchedOff = [];
    private readonly SortedSet<string> _everSwitchedOff = [];

    /// <summary>The counter of the run the caller is inside, or null (an ordinary chat), in which case nothing is refused.</summary>
    public static TurnRepeats? Current => CurrentTurn.Value;

    /// <summary>Starts counting for the run the caller is about to make (call it in the method that runs the job).</summary>
    public static TurnRepeats Begin()
    {
        var repeats = new TurnRepeats();
        CurrentTurn.Value = repeats;
        return repeats;
    }

    /// <summary>Starts the count again, as each new message to the model does.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _counts.Clear();
            _runs.Clear();
            _failed.Clear();
            _switchedOff.Clear();
        }
    }

    /// <summary>Which tools are switched off for the message being answered (set by ToolLoopGuardClient).</summary>
    public void SwitchOff(IEnumerable<string> names)
    {
        lock (_gate)
        {
            _switchedOff.Clear();
            foreach (var name in names)
            {
                _switchedOff.Add(name);
                _everSwitchedOff.Add(name);
            }
        }
    }

    public bool IsSwitchedOff(string name)
    {
        lock (_gate) return _switchedOff.Contains(name);
    }

    /// <summary>Every tool that was switched off at any point in the run, so the run can say so.</summary>
    public IReadOnlyList<string> EverSwitchedOff
    {
        get { lock (_gate) return [.. _everSwitchedOff]; }
    }

    /// <summary>
    /// A tool name plus its arguments in a fixed form, so the same call written with another key order or spacing counts
    /// as one. Null when the arguments cannot be written out, in which case that call is never treated as a repeat.
    /// </summary>
    public static string? KeyFor(string name, IEnumerable<KeyValuePair<string, object?>> arguments)
    {
        try
        {
            var ordered = arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value);
            return name + "\n" + JsonSerializer.Serialize(ordered);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>True when the model already has this call's result <see cref="MaxSameCalls"/> times over, or it has run too often.</summary>
    public bool ShouldRefuse(string? key)
    {
        if (key is null) return false;
        lock (_gate) return _counts.GetValueOrDefault(key) >= MaxSameCalls || _runs.GetValueOrDefault(key) >= MaxSameCallsInAll;
    }

    /// <summary>What to say when <see cref="ShouldRefuse"/> turns a call down.</summary>
    public string RefusalFor(string? key)
    {
        lock (_gate) return key is not null && _failed.Contains(key) ? FailedRefusal : Refusal;
    }

    /// <summary>Counts a call that was run, whether it worked or failed.</summary>
    public void Ran(string? key, bool failed = false)
    {
        if (key is null) return;
        lock (_gate)
        {
            _counts[key] = _counts.GetValueOrDefault(key) + 1;
            _runs[key] = _runs.GetValueOrDefault(key) + 1;
            if (failed) _failed.Add(key);
            else _failed.Remove(key);
        }
    }

    /// <summary>A result of this call has been shortened, so that run no longer counts as a repeat.</summary>
    public void Forgive(string key)
    {
        lock (_gate)
        {
            if (_counts.GetValueOrDefault(key) > 0) _counts[key]--;
        }
    }
}
