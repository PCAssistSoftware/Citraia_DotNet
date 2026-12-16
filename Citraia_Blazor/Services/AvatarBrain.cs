using System.Diagnostics;
using System.Text;

namespace CitraiaBlazor.Services;

/// <summary>
/// Decides what the assistant's avatar (wwwroot/avatar/holo-lemon.html or holo-cat.html, shown in an iframe) should be doing, and sends the
/// page a message whenever that changes:
/// listening while you type; thinking from sending a message until the first words arrive, and while a tool runs;
/// speaking while the reply arrives (the text is passed on so the mouth follows it); idle otherwise; asleep when no
/// chat model is loaded or nothing has happened for a while. A reply that finishes makes it happy for a moment, one
/// that fails makes it annoyed. Only calls <c>send</c>, so it has no idea about the screen.
/// </summary>
public sealed class AvatarBrain(Action<object> send, Func<double>? clock = null, IdleSince? idle = null)
{
    public const double SleepAfterSeconds = 300;   // nothing happening for this long: the cat goes to sleep
    public const double ListenSeconds = 4;         // after the last key press, back to idle
    public const double DictationTailSeconds = 1;  // after the microphone goes off, it listens a moment longer
    public const double MoodSeconds = 6;           // how long a happy or annoyed look lasts
    public const double TalkAfterSeconds = 2.5;    // the mouth keeps going this long after the reply arrived
    // A reply that is read aloud ends when the voice does. If the page never says so (a browser that dropped the message),
    // the avatar stops waiting after this long.
    public const double VoiceWaitSeconds = 60;
    public const int TextSpeed = 45;               // characters per second the mouth follows

    // CITRAIA_AVATAR_SLEEP_SECONDS shortens the delay for one run (a test hook, like the app's other CITRAIA_ ones).
    private static readonly double SleepAfter =
        double.TryParse(Environment.GetEnvironmentVariable("CITRAIA_AVATAR_SLEEP_SECONDS"), out var seconds) && seconds > 0
            ? seconds : SleepAfterSeconds;

    // Wall-clock seconds, so time the computer spent asleep counts as quiet time.
    private static double WallClock() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    private readonly Func<double> _clock = clock ?? WallClock;
    // When anything last happened. The real app shares one for every page, so a page that reloads (the connection
    // dropped overnight, say) knows how long the app has really been quiet instead of starting awake again.
    private readonly IdleSince _idle = idle ?? (clock is null ? IdleSince.App : new IdleSince());
    private readonly StringBuilder _text = new();  // reply text not yet passed to the page
    private double _listeningUntil;
    private double _moodUntil;
    private double _stopTalkAt;
    private double _voiceDeadline;

    /// <summary>The reply is being read aloud: the voice, not the text, moves the mouth.</summary>
    public bool Voiced { get; set; }
    /// <summary>Sound is coming out (from the first sound to the last).</summary>
    public bool AudioPlaying { get; private set; }

    public string State { get; private set; } = "idle";
    public string Mood { get; private set; } = "neutral";
    public bool Busy { get; private set; }
    /// <summary>A scheduled job is running (its work is not a reply on this screen).</summary>
    public bool JobActive { get; private set; }
    public bool ModelReady { get; private set; } = true;
    /// <summary>The microphone is on: the avatar listens for as long as it stays on.</summary>
    public bool Dictating { get; private set; }

    /// <summary>
    /// Whether the microphone's loudness should move the avatar: only while it listens, not while it works or speaks
    /// (it would fight the mouth).
    /// </summary>
    public bool LevelsWanted => Dictating && ModelReady && !Busy && !JobActive && !Voiced && !AudioPlaying && State == "listening";

    /// <summary>
    /// The avatars offered in Settings, lemons first (Citron is the default), then the cats. Lemons are drawn by
    /// holo-lemon.html and cats by holo-cat.html; both pages take the same messages. (The cat page also has a
    /// "classic" cat, left out on purpose.)
    /// </summary>
    public static readonly (string Name, string Title)[] Figures =
    [
        ("citron", "Citron"), ("zest", "Agent Zest"), ("peel", "Mr Peel"), ("rind", "Inspector Rind"),
        ("lemotron", "Lemotron"), ("lemi", "Lemi"), ("genie", "Genie (cat)"), ("jess", "Jess (cat)"), ("sid", "Sid (cat)"),
    ];

    public const string DefaultFigure = "citron";

    /// <summary>The looks offered in Settings: solid fades to a wireframe while asleep, wire is a wireframe all the time.</summary>
    public static readonly (string Name, string Title)[] Styles =
    [
        ("solid", "Solid (turns to a wireframe while asleep)"), ("wire", "Wireframe"),
    ];

    /// <summary>A saved avatar name, or the default when it is not one of ours.</summary>
    public static string KnownFigure(string? name) => Figures.Any(f => f.Name == name) ? name! : DefaultFigure;

    public static string TitleOf(string? name) => Figures.First(f => f.Name == KnownFigure(name)).Title;

    public static string NameOf(string? title) => Figures.FirstOrDefault(f => f.Title == title).Name ?? DefaultFigure;

    private static string PageFile(string name) => name is "genie" or "jess" or "sid" ? "holo-cat.html" : "holo-lemon.html";

    /// <summary>Solid is the pages' own default, so only the wireframe look is asked for. Zoom 1.1 draws the figure a
    /// little larger in its box; with no caption, the ring (and a lemon's arms and legs) still fit.</summary>
    private static string Query(string name, string style) =>
        $"?debug=0&label=0&zoom=1.1&cat={Uri.EscapeDataString(KnownFigure(name))}&cps={TextSpeed}" + (style == "wire" ? "&style=wire" : "");

    /// <summary>The page address for one avatar, in the solid or wireframe look.</summary>
    public static string PageUrl(string name, string style = "solid") => $"avatar/{PageFile(KnownFigure(name))}{Query(name, style)}";

    public void Typing()
    {
        Touch();
        if (Busy || !ModelReady) return;
        _listeningUntil = _clock() + ListenSeconds;
        SetState("listening");
    }

    /// <summary>The microphone was switched on.</summary>
    public void DictationStarted()
    {
        Dictating = true;
        Typing();
    }

    /// <summary>The microphone was switched off: listening ends a moment later, as it does after typing.</summary>
    public void DictationEnded()
    {
        Dictating = false;
        Touch();
        _listeningUntil = _clock() + DictationTailSeconds;
    }

    public void TurnStarted()
    {
        Busy = true;
        Touch();
        _text.Clear();
        _stopTalkAt = 0;
        send(new { type = "textStop" });
        SetMood("neutral");
        SetState("thinking");
    }

    /// <summary>A piece of the reply text arrived.</summary>
    public void OnText(string piece)
    {
        if (string.IsNullOrEmpty(piece)) return;
        if (Voiced) return;   // the voice moves the mouth; the avatar speaks when the first sound plays
        _text.Append(piece);   // passed on in batches by Tick
        State = "speaking";    // the page switches itself when the first text arrives
    }

    /// <summary>Reasoning arrived, or a tool is about to run.</summary>
    public void OnThinking()
    {
        if (Voiced && AudioPlaying) return; // still speaking what came before: keep the mouth going
        Flush();
        if (State == "speaking") send(new { type = "textStop" });
        SetState("thinking");
    }

    public void TurnFinished(bool ok)
    {
        Busy = false;
        Touch();
        Flush();
        if (ok && Voiced)
        {
            // The words are still being spoken: the voice ending, not a timer, stops the mouth.
            _voiceDeadline = _clock() + VoiceWaitSeconds;
            SetMood("happy");
        }
        else if (ok)
        {
            send(new { type = "textEnd" });
            _stopTalkAt = _clock() + TalkAfterSeconds;
            SetMood("happy");
        }
        else
        {
            Voiced = false;
            send(new { type = "textStop" });
            SetState("idle");
            SetMood("annoyed");
        }
        _moodUntil = _clock() + MoodSeconds;
    }

    public void TurnStopped()
    {
        Busy = false;
        Voiced = false;
        Touch();
        _text.Clear();
        send(new { type = "textStop" });
        SetState("idle");
    }

    /// <summary>Sound has begun to play: the avatar speaks (the page sends the loudness, which moves the mouth).</summary>
    public void VoiceStarted()
    {
        AudioPlaying = true;
        Touch();
        SetState("speaking");
    }

    /// <summary>The reading is over (finished, stopped or failed).</summary>
    public void VoiceEnded()
    {
        AudioPlaying = false;
        Voiced = false;
        _voiceDeadline = 0;
        Touch();
        if (Busy) { if (State == "speaking") SetState("thinking"); }
        else if (JobActive) SetState("thinking");
        else if (State is "speaking" or "thinking") SetState("idle");
    }

    /// <summary>
    /// A scheduled job is running (or has just ended). Called every fraction of a second by the screen. The work of a
    /// job never passes through this screen's own replies, so without this the avatar slept through it: it saw no key
    /// presses and no reply, and a job loads its model only when it starts. While a job runs the avatar is awake and
    /// thinking, and the job counts as activity so it does not doze off in the middle of one. When the job ends it
    /// goes back to idle and the quiet time starts again.
    /// </summary>
    public void JobRunning(bool running)
    {
        if (running)
        {
            Touch();
            if (!JobActive)
            {
                JobActive = true;
                if (!Busy && State is "sleep" or "idle" or "listening") SetState("thinking");
            }
        }
        else if (JobActive)
        {
            JobActive = false;
            Touch();
            if (!Busy && State == "thinking") SetState("idle");
        }
    }

    /// <summary>Whether a chat model is loaded: with none, the cat sleeps.</summary>
    public void SetModelReady(bool ready)
    {
        ModelReady = ready;
        if (Busy || JobActive) return; // sending a message (or starting a job) loads the model; the work decides the state
        if (!ready) SetState("sleep");
        else if (State == "sleep" && !Sleepy()) SetState("idle");
    }

    /// <summary>Called a few times a second: pass on new text, and end listening, moods, talking and wakefulness.</summary>
    public void Tick()
    {
        Flush();
        var now = _clock();
        if (_voiceDeadline > 0 && now >= _voiceDeadline && !AudioPlaying) VoiceEnded(); // the page never said the reading ended
        if (_stopTalkAt > 0 && now >= _stopTalkAt)
        {
            _stopTalkAt = 0;
            send(new { type = "textStop" });
            SetState("idle");
        }
        if (Dictating)
        {
            // Still dictating (live dictation carries on while a reply is written): back to listening when free.
            _listeningUntil = now + ListenSeconds;
            if (State == "idle" && ModelReady && !(Busy || JobActive || Voiced || AudioPlaying)) SetState("listening");
        }
        else if (State == "listening" && now >= _listeningUntil) SetState("idle");
        if (Mood != "neutral" && now >= _moodUntil) SetMood("neutral");
        if (JobActive && !Busy && State == "idle") SetState("thinking"); // back from listening or a mood while the job goes on
        if (!Busy && !JobActive && State == "idle" && (!ModelReady || Sleepy())) SetState("sleep");
    }

    public void Flush()
    {
        if (_text.Length == 0) return;
        send(new { type = "text", value = _text.ToString() });
        _text.Clear();
    }

    /// <summary>Tell a freshly loaded page the current state and mood.</summary>
    public void Resend()
    {
        send(new { type = "state", value = State });
        send(new { type = "mood", value = Mood });
    }

    private void Touch() => _idle.At = _clock();

    private bool Sleepy()
    {
        _idle.At ??= _clock();  // a brand-new app: its quiet time starts now
        return _clock() - _idle.At.Value >= SleepAfter;
    }

    private void SetState(string state)
    {
        if (state == State) return;
        State = state;
        send(new { type = "state", value = state });
    }

    private void SetMood(string mood)
    {
        if (mood == Mood) return;
        Mood = mood;
        send(new { type = "mood", value = mood });
    }
}

/// <summary>When anything last happened (a key, a reply), shared by every page of the running app.</summary>
public sealed class IdleSince
{
    public static readonly IdleSince App = new();
    public double? At { get; set; }
}
