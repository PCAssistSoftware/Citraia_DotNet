using CitraiaBlazor.Configuration;

namespace CitraiaBlazor.Services;

/// <summary>Dictation failed; the message says why and is fit to show as it is.</summary>
public class SpeechException(string message) : Exception(message);

/// <summary>The body of a request to /api/speak.</summary>
public sealed record SpeakRequest(string? Text);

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

    public const string NoVoiceModel = "Lemonade has no text-to-speech model downloaded. Download kokoro-v1 in Lemonade, then try again.";

    /// <summary>The voices offered in Settings (the ones tried on a real Lemonade Server), British first.</summary>
    public static readonly (string Id, string Label)[] Voices =
    [
        ("bf_emma", "Emma (British, woman)"), ("bf_isabella", "Isabella (British, woman)"), ("bf_alice", "Alice (British, woman)"),
        ("bm_george", "George (British, man)"), ("bm_lewis", "Lewis (British, man)"), ("bm_daniel", "Daniel (British, man)"),
        ("af_heart", "Heart (American, woman)"), ("af_bella", "Bella (American, woman)"), ("af_nicole", "Nicole (American, woman)"),
        ("af_sarah", "Sarah (American, woman)"), ("af_sky", "Sky (American, woman)"),
        ("am_adam", "Adam (American, man)"), ("am_michael", "Michael (American, man)"),
    ];

    /// <summary>An MP3 recording of the text read aloud with the chosen voice.</summary>
    public async Task<byte[]> SpeakAsync(string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        if (text.Length == 0) throw new SpeechException("There is nothing to read.");
        if (text.Length > MaxSpeakChars) throw new SpeechException("That is too much to read in one piece.");
        var model = settings.Speech.VoiceModelId.Trim();
        if (model.Length == 0)
        {
            List<LemonadeModelInfo> models;
            try { models = await client.ListDownloadedModelsAsync(cancellationToken); }
            catch (HttpRequestException ex) { throw new SpeechException($"Could not reach Lemonade: {ex.Message}"); }
            model = Best(models.Where(m => m.IsTts).Select(m => m.Id), ["kokoro-v1"]) ?? throw new SpeechException(NoVoiceModel);
        }
        return await client.SpeakAsync(text, model, settings.Speech.Voice.Trim(), Math.Clamp(settings.Speech.Speed, 0.5, 2.0), cancellationToken);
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
