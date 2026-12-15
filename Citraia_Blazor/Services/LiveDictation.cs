using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace CitraiaBlazor.Services;

/// <summary>Something Lemonade recognised while the person was still speaking.</summary>
public abstract record Heard;

/// <summary>Everything said since the last pause, so far. The next draft replaces this one.</summary>
public sealed record Draft(string Text) : Heard;

/// <summary>A sentence Lemonade has finished.</summary>
public sealed record Sentence(string Text) : Heard;

/// <summary>Lemonade heard speech begin.</summary>
public sealed record Started : Heard;

public sealed record ServerError(string Message) : Heard;

/// <summary>
/// Live dictation: the words appear while the person is still speaking. The browser streams the microphone to this
/// app over a WebSocket (<see cref="Route"/>) as raw 16 kHz, 16-bit audio, and <see cref="RunAsync"/> passes it on to
/// Lemonade's live transcription and passes the words back as small JSON messages:
/// <c>ready</c>, <c>partial</c> (a draft, replaced by the next), <c>final</c> (a finished sentence), <c>error</c> (the
/// stream is over) and <c>done</c> (the last sentence has arrived after stop). The browser talks to this app and not
/// to Lemonade, so the Lemonade key stays on the server.
/// </summary>
public static class LiveDictation
{
    public const string Route = "/api/dictate/live";

    /// <summary>16 kHz, 16-bit, one channel is 32,000 bytes a second; ten minutes is the longest the button allows.</summary>
    public const int MaxLiveBytes = 600 * 32_000;

    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QuietStopWait = TimeSpan.FromMilliseconds(500);

    /// <summary>ws://host:port/v1/realtime?model=... for a Lemonade whose API is at <paramref name="baseUrl"/> (wss if that is https).</summary>
    public static string RealtimeUrl(string baseUrl, string model, string apiKey = "")
    {
        var uri = new Uri(baseUrl);
        var scheme = uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        var url = $"{scheme}://{uri.Host}{port}/v1/realtime?model={Uri.EscapeDataString(model)}";
        return string.IsNullOrEmpty(apiKey) ? url : url + "&api_key=" + Uri.EscapeDataString(apiKey);
    }

    /// <summary>The text on one line: Lemonade puts a line break between the pieces it recognised.</summary>
    public static string Tidy(string? words) =>
        string.Join(' ', (words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>What a message from Lemonade means, or null for the many kinds this app has no use for.</summary>
    public static Heard? ParseEvent(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var kind = Text(root, "type");
            switch (kind)
            {
                case "conversation.item.input_audio_transcription.delta":
                    var draft = Tidy(Text(root, "delta") ?? Text(root, "transcript") ?? Text(root, "text"));
                    return draft.Length == 0 ? null : new Draft(draft);
                case "conversation.item.input_audio_transcription.completed":
                    return new Sentence(Tidy(Text(root, "transcript") ?? Text(root, "text")));
                case "input_audio_buffer.speech_started":
                    return new Started();
                case "error":
                    string? message = null;
                    if (root.TryGetProperty("error", out var error))
                        message = error.ValueKind == JsonValueKind.Object ? Text(error, "message") : error.ToString();
                    message ??= Text(root, "message");
                    return new ServerError(string.IsNullOrWhiteSpace(message) ? "Lemonade reported an error." : message);
                default:
                    return null;
            }
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The message for the browser about something Lemonade recognised, or null if there is nothing to show.</summary>
    public static string? LiveMessage(Heard heard) => heard switch
    {
        Draft d => Message("partial", "text", d.Text),
        Sentence s when s.Text.Trim().Length > 0 => Message("final", "text", s.Text.Trim()),
        ServerError e => Message("error", "message", e.Message),
        _ => null,
    };

    public static string Message(string type, string? field = null, string? value = null) =>
        field is null
            ? JsonSerializer.Serialize(new Dictionary<string, string> { ["type"] = type })
            : JsonSerializer.Serialize(new Dictionary<string, string> { ["type"] = type, [field] = value ?? "" });

    /// <summary>A page on another site must not be able to open this stream: the origin must be ours.</summary>
    public static bool OriginOk(string? origin, string? host)
    {
        if (string.IsNullOrEmpty(origin)) return true; // not a browser page (a script): nothing to forge
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Authority, host ?? "", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opens the stream to Lemonade and names the model it should use.</summary>
    public static async Task<ClientWebSocket> OpenAsync(string baseUrl, string model, string apiKey, CancellationToken cancellationToken)
    {
        var lemonade = new ClientWebSocket();
        try
        {
            if (!string.IsNullOrWhiteSpace(apiKey)) lemonade.Options.SetRequestHeader("Authorization", "Bearer " + apiKey);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connect.CancelAfter(TimeSpan.FromSeconds(15));
            await lemonade.ConnectAsync(new Uri(RealtimeUrl(baseUrl, model, apiKey)), connect.Token);
            var update = JsonSerializer.Serialize(new { type = "session.update", session = new { model } });
            await lemonade.SendAsync(Encoding.UTF8.GetBytes(update), WebSocketMessageType.Text, true, cancellationToken);
            return lemonade;
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            lemonade.Dispose();
            if (cancellationToken.IsCancellationRequested) throw;
            throw new SpeechException($"Could not start live transcription with '{model}': {ex.GetType().Name}: {ex.Message}");
        }
    }

    private sealed class State
    {
        public volatile bool Stopping;
        public volatile bool Speaking; // a sentence has been started and not finished, so a stop has something to wait for
    }

    /// <summary>Passes audio from the browser to Lemonade and its words back, until the browser says stop or either side ends.</summary>
    public static async Task RunAsync(WebSocket browser, WebSocket lemonade, CancellationToken cancellationToken)
    {
        var state = new State();
        var lastSentence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendLock = new SemaphoreSlim(1, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        async Task ToBrowser(string json)
        {
            await sendLock.WaitAsync(cts.Token);
            try { await browser.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, cts.Token); }
            finally { sendLock.Release(); }
        }

        async Task Words()
        {
            try
            {
                while (lemonade.State == WebSocketState.Open)
                {
                    var message = await ReceiveAsync(lemonade, cts.Token);
                    if (message is null) break;
                    if (message.Value.Type != WebSocketMessageType.Text) continue;
                    var heard = ParseEvent(Encoding.UTF8.GetString(message.Value.Data));
                    if (heard is null) continue;
                    if (heard is Started or Draft) state.Speaking = true;
                    else if (heard is Sentence) state.Speaking = false;
                    // A stop with nothing left to finish can make the server complain; that is not news.
                    if (state.Stopping && heard is ServerError) continue;
                    if (LiveMessage(heard) is { } json) await ToBrowser(json);
                    if (state.Stopping && heard is Sentence) lastSentence.TrySetResult();
                }
            }
            finally { lastSentence.TrySetResult(); } // nothing more is coming, so a stop need not wait any longer
        }

        async Task Audio()
        {
            long received = 0;
            while (browser.State == WebSocketState.Open)
            {
                var message = await ReceiveAsync(browser, cts.Token);
                if (message is null) return;
                if (message.Value.Type == WebSocketMessageType.Binary)
                {
                    received += message.Value.Data.Length;
                    if (received > MaxLiveBytes)
                    {
                        await ToBrowser(Message("error", "message", "That recording is too long. Dictate in shorter pieces."));
                        return;
                    }
                    var append = JsonSerializer.Serialize(new { type = "input_audio_buffer.append", audio = Convert.ToBase64String(message.Value.Data) });
                    await lemonade.SendAsync(Encoding.UTF8.GetBytes(append), WebSocketMessageType.Text, true, cts.Token);
                }
                else if (Encoding.UTF8.GetString(message.Value.Data) == "stop")
                {
                    state.Stopping = true;
                    await lemonade.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"input_audio_buffer.commit\"}"), WebSocketMessageType.Text, true, cts.Token);
                    // Mid-sentence, wait for Lemonade to finish it. Otherwise it has already finished everything (a pause
                    // ended the last sentence before the stop), and only a moment's grace is needed.
                    await Task.WhenAny(lastSentence.Task, Task.Delay(state.Speaking ? StopWait : QuietStopWait, cts.Token));
                    await ToBrowser(Message("done"));
                    return;
                }
            }
        }

        var heardTask = Words();
        var sentTask = Audio();
        var first = await Task.WhenAny(heardTask, sentTask);
        if (first == heardTask && state.Stopping && !sentTask.IsCompleted)
            await Task.WhenAny(sentTask, Task.Delay(TimeSpan.FromSeconds(2))); // the stop is finishing: let it say "done"
        var lemonadeEndedOnItsOwn = heardTask.IsCompleted && !state.Stopping;
        cts.Cancel();
        try { await Task.WhenAll(heardTask, sentTask); }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException) { }
        if (lemonadeEndedOnItsOwn)
        {
            // Tell the page, or it would wait for words that are never coming.
            try { await browser.SendAsync(Encoding.UTF8.GetBytes(Message("error", "message", "Lemonade ended the live transcription.")), WebSocketMessageType.Text, true, CancellationToken.None); }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>One whole message (messages can arrive in pieces), or null when the other side closed.</summary>
    private static async Task<(WebSocketMessageType Type, byte[] Data)?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var whole = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) return (result.MessageType, whole.ToArray());
        }
    }
}
