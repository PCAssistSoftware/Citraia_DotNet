using CitraiaBlazor.Configuration;

namespace CitraiaBlazor.Services;

/// <summary>Dictation failed; the message says why and is fit to show as it is.</summary>
public class SpeechException(string message) : Exception(message);

/// <summary>The body of a request to /api/speak.</summary>
/// <remarks>
/// The voice, model, speed and pitch are only sent by Try this voice, with the values in the Settings form before they
/// are saved; anything left out comes from the saved settings.
/// </remarks>
public sealed record SpeakRequest(string? Text, string? Voice = null, string? Model = null, double? Speed = null, double? Pitch = null,
    double? Pause = null, double? ParagraphPause = null);

/// <summary>
/// Dictation: the microphone button records in the browser and posts a small WAV file to /api/dictate, which
/// hands it to this service, which asks a speech-to-text model on Lemonade (usually Whisper) for the words. The
/// recording goes no further than your own Lemonade Server.
/// </summary>
public class SpeechService(LemonadeManagementClient client, AppSettings settings)
{
    /// <summary>16 kHz, 16-bit, one channel is 32,000 bytes a second, so a little over twelve minutes.</summary>
    public const int MaxAudioBytes = 25_000_000;

    public const string NoModel =
        "Lemonade has no speech-to-text model downloaded. Download one in Lemonade (Whisper-Small is a good start), then try again.";

    // Used when no model is chosen: Base is quick and good enough for ordinary speech, the larger ones follow.
    private static readonly string[] PreferredModels =
        ["Whisper-Small", "Moonshine-Small-Streaming", "Whisper-Base", "Moonshine-Medium-Streaming", "Whisper-Large-v3-Turbo", "Whisper-Medium", "Whisper-Tiny", "Whisper-Large-v3"];

    public const string NoLiveModel =
        "Lemonade has no model downloaded that can transcribe live. Download one in Lemonade (for example Whisper-Small or Moonshine-Small-Streaming), then try again.";

    // For live dictation: Whisper Small (graphics chip, keeps punctuation), then the quicker Moonshine on the processor.
    private static readonly string[] PreferredLiveModels =
    [
        "Whisper-Small", "Moonshine-Small-Streaming", "Whisper-Base", "Moonshine-Medium-Streaming", "Moonshine-Tiny-Streaming",
        "Whisper-Tiny", "Whisper-Large-v3-Turbo", "Whisper-Medium", "Whisper-Large-v3",
    ];

    /// <summary>The best of these model names to use when none was chosen, or null if there are none.</summary>
    public static string? Preferred(IEnumerable<string> names) => Best(names, PreferredModels);

    /// <summary>The best live-capable model name to use when none was chosen, or null if there are none.</summary>
    public static string? PreferredLive(IEnumerable<string> names) => Best(names, PreferredLiveModels);

    private static string? Best(IEnumerable<string> names, string[] order) =>
        names.OrderBy(n => { var i = Array.IndexOf(order, n); return i < 0 ? 99 : i; }).FirstOrDefault();

    public const int MaxSpeakChars = 2000;

    public const double MinSpeed = 0.5, MaxSpeed = 2.0, MinPitch = -6.0, MaxPitch = 12.0, MaxPause = 3.0;

    // Two lines, so the pause between paragraphs can be heard too.
    public const string SampleText = "Hello, I am Citraia. This is how I sound.\nThis is a second line, so you can hear the pause after a paragraph.";

    /// <summary>
    /// How much faster the browser plays a recording to raise its pitch by this many semitones. Playing faster raises the
    /// pitch and shortens the recording, so the voice is asked to speak that much more slowly first and only the pitch changes.
    /// </summary>
    public static double PlaybackRate(double semitones) => Math.Pow(2.0, Math.Clamp(semitones, MinPitch, MaxPitch) / 12.0);

    /// <summary>The playback rate for the pitch asked for, or the saved pitch when none is asked.</summary>
    public double RateFor(double? pitch) => PlaybackRate(pitch ?? settings.Speech.Pitch);

    /// <summary>Seconds of silence to leave after a piece of speech: more after a paragraph, list item or heading.</summary>
    public double GapFor(bool paragraph, double? pause = null, double? paragraphPause = null)
    {
        var between = pause ?? settings.Speech.Pause;
        var afterParagraph = paragraphPause ?? settings.Speech.ParagraphPause;
        return Math.Clamp(paragraph ? Math.Max(between, afterParagraph) : between, 0.0, MaxPause);
    }

    /// <summary>
    /// The text with the app's name respelled so the voice says it right (it would say "sit-ree-ah"). Done where the
    /// text meets the voice, so every way of speaking (a reply, Try this voice) gets it.
    /// </summary>
    public static string SpokenName(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\bCitraia\b", "Sitray-uh", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public const string NoVoiceModel = "Lemonade has no text-to-speech model downloaded. Download kokoro-v1 in Lemonade, then try again.";

    /// <summary>
    /// The American and British English voices of Kokoro (all tried on a real Lemonade Server). Heart is the default, with
    /// Bella a close second. Kokoro has more voices in other languages; they read English with an accent.
    /// </summary>
    public static readonly (string Id, string Label)[] Voices =
    [
        ("af_heart", "Heart (American, woman)"), ("af_bella", "Bella (American, woman)"), ("af_nicole", "Nicole (American, woman)"),
        ("af_sarah", "Sarah (American, woman)"), ("af_sky", "Sky (American, woman)"), ("af_alloy", "Alloy (American, woman)"),
        ("af_aoede", "Aoede (American, woman)"), ("af_jessica", "Jessica (American, woman)"), ("af_kore", "Kore (American, woman)"),
        ("af_nova", "Nova (American, woman)"), ("af_river", "River (American, woman)"),
        ("am_adam", "Adam (American, man)"), ("am_michael", "Michael (American, man)"), ("am_echo", "Echo (American, man)"),
        ("am_eric", "Eric (American, man)"), ("am_fenrir", "Fenrir (American, man)"), ("am_liam", "Liam (American, man)"),
        ("am_onyx", "Onyx (American, man)"), ("am_puck", "Puck (American, man)"),
        ("bf_emma", "Emma (British, woman)"), ("bf_isabella", "Isabella (British, woman)"), ("bf_alice", "Alice (British, woman)"),
        ("bf_lily", "Lily (British, woman)"),
        ("bm_george", "George (British, man)"), ("bm_lewis", "Lewis (British, man)"), ("bm_daniel", "Daniel (British, man)"),
        ("bm_fable", "Fable (British, man)"),
    ];

    /// <summary>An MP3 recording of the text read aloud with the chosen voice.</summary>
    public async Task<byte[]> SpeakAsync(string text, CancellationToken cancellationToken) => await SpeakAsync(text, null, cancellationToken);

    /// <summary>As above, with the voice, model, speed and pitch in <paramref name="ask"/> in place of the saved ones.</summary>
    public async Task<byte[]> SpeakAsync(string text, SpeakRequest? ask, CancellationToken cancellationToken)
    {
        text = SpokenName(text.Trim());
        if (text.Length == 0) throw new SpeechException("There is nothing to read.");
        if (text.Length > MaxSpeakChars) throw new SpeechException("That is too much to read in one piece.");
        var model = (string.IsNullOrWhiteSpace(ask?.Model) ? settings.Speech.VoiceModelId : ask!.Model!).Trim();
        if (model.Length == 0)
        {
            List<LemonadeModelInfo> models;
            try { models = await client.ListDownloadedModelsAsync(cancellationToken); }
            catch (HttpRequestException ex) { throw new SpeechException($"Could not reach Lemonade: {ex.Message}"); }
            model = Best(models.Where(m => m.IsTts).Select(m => m.Id), ["kokoro-v1"]) ?? throw new SpeechException(NoVoiceModel);
        }
        var voice = string.IsNullOrWhiteSpace(ask?.Voice) ? settings.Speech.Voice : ask!.Voice!;
        var wanted = ask?.Speed ?? settings.Speech.Speed;
        // Made slower by the playback rate, which the browser then plays faster (see PlaybackRate).
        var asked = Math.Clamp(wanted / RateFor(ask?.Pitch), MinSpeed, MaxSpeed);
        return await client.SpeakAsync(text, model, voice.Trim(), asked, cancellationToken);
    }

    /// <summary>The model live dictation uses: the chosen one, or the best live-capable model Lemonade has downloaded.</summary>
    public async Task<string> LiveModelAsync(CancellationToken cancellationToken)
    {
        var chosen = settings.Speech.LiveModelId.Trim();
        if (chosen.Length > 0) return chosen;
        List<LemonadeModelInfo> models;
        try { models = await client.ListDownloadedModelsAsync(cancellationToken); }
        catch (HttpRequestException ex) { throw new SpeechException($"Could not reach Lemonade: {ex.Message}"); }
        return PreferredLive(models.Where(m => m.IsRealtime).Select(m => m.Id)) ?? throw new SpeechException(NoLiveModel);
    }

    /// <summary>
    /// Makes sure Lemonade has the model in memory. Live transcription, unlike an upload, does not load a model by
    /// itself, and the answer to a model that is not there is an error, so the app loads it first (this can take a
    /// while, and goes into the speech slot, so the chat model stays where it is).
    /// </summary>
    public async Task EnsureLoadedAsync(string model, CancellationToken cancellationToken)
    {
        try
        {
            var health = await client.GetHealthAsync(cancellationToken);
            if (health?.AllModelsLoaded.Any(m => m.ModelName == model) == true) return;
            await client.LoadModelAsync(model, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            throw new SpeechException(ex.Message);
        }
    }

    public async Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken)
    {
        if (wav.Length == 0) throw new SpeechException("Nothing was recorded.");
        if (wav.Length > MaxAudioBytes) throw new SpeechException("That recording is too long. Dictate in shorter pieces.");
        var model = settings.Speech.ModelId.Trim();
        if (model.Length == 0)
        {
            List<LemonadeModelInfo> models;
            try { models = await client.ListDownloadedModelsAsync(cancellationToken); }
            catch (HttpRequestException ex) { throw new SpeechException($"Could not reach Lemonade: {ex.Message}"); }
            model = Preferred(models.Where(m => m.IsTranscription).Select(m => m.Id)) ?? throw new SpeechException(NoModel);
        }
        return (await client.TranscribeAsync(wav, model, settings.Speech.Language.Trim(), cancellationToken)).Trim();
    }
}

/// <summary>The sentences shown when the microphone cannot be used, and the rule for adding words to the message box.</summary>
public static class SpeechMessages
{
    public const string Insecure =
        "The browser only allows the microphone on a secure address (https://, or localhost). This page was opened from a plain http:// address on another computer, so the browser blocks it. Either open the app as http://localhost, tunnel the port over SSH, serve it over https, or tell this browser to trust the address (Chrome: chrome://flags/#unsafely-treat-insecure-origin-as-secure, Edge: edge://flags/#unsafely-treat-insecure-origin-as-secure; add this page's address, for example http://server:8080, enable the flag and relaunch). Only do that on your own network.";

    public static string Describe(string? code, string? message = null) => code switch
    {
        "insecure" => Insecure,
        "denied" => "The browser did not allow the microphone. Allow it for this site (the icon beside the address) and try again.",
        "nomic" => "No microphone was found on this computer.",
        "failed" => "The microphone could not be started.",
        "short" => "That was too short to hear anything. Press the microphone, speak, then press it again.",
        "server" => string.IsNullOrWhiteSpace(message) ? "The recording could not be turned into text." : message,
        _ => "Dictation failed.",
    };

    /// <summary>Adds dictated text after what is already in the message box, with one space between when needed.</summary>
    public static string Join(string existing, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return existing;
        if (existing.Length == 0 || char.IsWhiteSpace(existing[^1])) return existing + text;
        return existing + " " + text;
    }
}
