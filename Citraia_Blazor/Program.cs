using Microsoft.Extensions.AI;
using CitraiaBlazor.Backup;
using CitraiaBlazor.Components;
using CitraiaBlazor.Configuration;
using CitraiaBlazor.Data;
using CitraiaBlazor.Knowledge;
using CitraiaBlazor.Mcp;
using CitraiaBlazor.Memories;
using CitraiaBlazor.Modules;
using CitraiaBlazor.Modules.Coder;
using CitraiaBlazor.Modules.FileSystem;
using CitraiaBlazor.Modules.ImageGen;
using CitraiaBlazor.Modules.Firecrawl;
using CitraiaBlazor.Modules.ContextDev;
using CitraiaBlazor.Modules.Exa;
using CitraiaBlazor.Modules.Tavily;
using CitraiaBlazor.Modules.WebReader;
using CitraiaBlazor.Modules.WebSearch;
using CitraiaBlazor.Prompts;
using CitraiaBlazor.Scheduler;
using CitraiaBlazor.Services;

// --https and --https-name are this app's own switches. They are taken out of the arguments first, because the command line
// reader would otherwise treat the word after --https as its value (and swallow, for example, a following --urls).
var useHttps = Environment.GetEnvironmentVariable("CITRAIA_HTTPS") is "1" or "true";
var httpsNames = new List<string>();
var remainingArgs = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--https") useHttps = true;
    else if (args[i] == "--https-name" && i + 1 < args.Length) httpsNames.Add(args[++i]);
    else remainingArgs.Add(args[i]);
}

var builder = WebApplication.CreateBuilder(remainingArgs.ToArray());

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Composition root: every service is registered here (AppSettingsStore/
// AppSettings, AppDatabase, the Lemonade clients, the repositories, then each
// module). Uses builder.Services directly - Blazor's WebApplicationBuilder
// exposes the same IServiceCollection as the Avalonia edition's
// Host.CreateApplicationBuilder(), so the registrations match that app's
// composition root (App.axaml.cs).
var settingsStore = new AppSettingsStore();
var settings = settingsStore.LoadFresh();

// Serve over https:// with a certificate the app makes for itself (see SelfSignedCertificate): the microphone only works from
// another computer over https. The addresses already chosen (--urls, ASPNETCORE_URLS, the launch profile) keep their host and
// port and only change from http to https.
if (useHttps)
{
    var (certificate, created, certificateFolder) = SelfSignedCertificate.EnsureCertificate(settings.AppData.ResolvedDataFolder(), httpsNames);
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate));
    var chosen = builder.Configuration["urls"] ?? "http://localhost:5000";
    builder.WebHost.UseUrls(string.Join(';', chosen.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(url => url.Trim().Replace("http://", "https://", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)));
    if (created)
        Console.WriteLine($"Made a certificate for https:// in {certificateFolder}. Each browser shows a \"not secure\" warning the first time "
            + "(nothing vouches for a certificate the app made itself): choose Advanced, then continue to the page. After that the microphone works.");
}
builder.Services.AddSingleton(settingsStore);
builder.Services.AddSingleton(settings);

builder.Services.AddSingleton<AppDatabase>();
builder.Services.AddSingleton<LemonadeChatClientFactory>();
builder.Services.AddSingleton<IChatClient>(sp =>
    sp.GetRequiredService<LemonadeChatClientFactory>().CreateChatClient());
builder.Services.AddSingleton<LemonadeManagementClient>();
builder.Services.AddSingleton<SpeechService>();
builder.Services.AddSingleton<LemonadeLogClient>();
builder.Services.AddSingleton<ChatSessionRepository>();

// Long-term memory (pinned + semantic) and short-term memory
// (compaction). EmbeddingClientFactory/VectorMath are shared infrastructure -
// used by long-term memory and Knowledge Bases.
builder.Services.AddSingleton<EmbeddingClientFactory>();
builder.Services.AddSingleton<MemoryRepository>();
builder.Services.AddSingleton<MemoryService>();
builder.Services.AddSingleton<PromptRepository>();
builder.Services.AddSingleton<SlashCommands>();
builder.Services.AddSingleton<ConversationCompactionService>();

// Web search/reader/file system tools. SearXngClient/WebReaderClient/PathSandbox/
// FileWriteApprovalStore are plain singletons; each module wraps one (or,
// for FileSystemModule, two) of them into a tool set. FileWriteApprovalGate
// is the Blazor replacement for the desktop editions' modal
// FileWriteApprovalDialog - see its own doc comment. Exa, Context.dev, Tavily and Firecrawl
// are registered too, since WebSearchModule/WebReaderModule dispatch to
// them when WebSearchSettings.Engine selects one.
builder.Services.AddSingleton<SearXngClient>();
builder.Services.AddSingleton<SsrfSafeHttpFetcher>();
builder.Services.AddSingleton<WebReaderClient>();
builder.Services.AddSingleton<PathSandbox>();
builder.Services.AddSingleton<FileWriteApprovalStore>();
builder.Services.AddSingleton<FileWriteApprovalGate>();
builder.Services.AddSingleton<ExaClient>();
builder.Services.AddSingleton<ContextClient>();
builder.Services.AddSingleton<TavilyClient>();
builder.Services.AddSingleton<FirecrawlService>();

builder.Services.AddSingleton<IAssistantModule, WebSearchModule>();
builder.Services.AddSingleton<IAssistantModule, WebReaderModule>();
builder.Services.AddSingleton<IAssistantModule, FileSystemModule>();
builder.Services.AddSingleton<IAssistantModule, CitraiaBlazor.Modules.Memory.MemoryModule>();

// RAG (Knowledge Bases) + one-off file analysis.
// KnowledgeModule contributes no tools of its own; it gates the Knowledge
// Bases feature. FileTextExtractor is static, no DI registration needed.
builder.Services.AddSingleton<KnowledgeRepository>();
builder.Services.AddSingleton<PictureReader>();
builder.Services.AddSingleton<KnowledgeIngestionService>();
builder.Services.AddSingleton<KnowledgeService>();
builder.Services.AddSingleton<IAssistantModule, KnowledgeModule>();

// MCP client support. McpServerRepository is a plain singleton;
// McpModule connects to every individually-enabled configured server over
// stdio at startup. ModuleRegistry.ReconcileEnabledModulesAsync
// special-cases "Mcp" to reconnect on every Settings save, so
// adding/enabling a server takes effect live, not after a restart.
builder.Services.AddSingleton<McpServerRepository>();
builder.Services.AddSingleton<IAssistantModule, McpModule>();

// Scheduler. Func<ModuleRegistry>, not ModuleRegistry directly -
// ModuleRegistry's own constructor needs every IAssistantModule (including
// SchedulerModule), SchedulerModule needs ScheduledJobRunner, and
// ScheduledJobRunner needs ModuleRegistry - a genuine cycle the DI container
// refuses to resolve directly. A lazy factory breaks it - the real
// ModuleRegistry only needs to exist by the time GetEnabledTools() is
// actually called (a job firing), not at ScheduledJobRunner's own
// construction.
builder.Services.AddSingleton<Func<ModuleRegistry>>(sp => () => sp.GetRequiredService<ModuleRegistry>());
builder.Services.AddSingleton<SchedulerRepository>();
builder.Services.AddSingleton<SchedulerNotifier>();
builder.Services.AddSingleton<RunningJobTracker>();
builder.Services.AddSingleton<ScheduledJobRunner>();
builder.Services.AddSingleton<SchedulerModule>();
builder.Services.AddSingleton<IAssistantModule>(sp => sp.GetRequiredService<SchedulerModule>());

// Coder module. Reuses the PathSandbox/FileWriteApprovalStore/
// FileWriteApprovalGate singletons (no separate sandbox config) - CodeSyntaxValidator/
// CodeOutlineGenerator are static, no DI registration needed.
builder.Services.AddSingleton<IAssistantModule, CoderModule>();

// Image generation. ImageSizeGate is the Blazor
// replacement for the desktop editions' modal ImageSizeDialog, same
// TaskCompletionSource-backed "ask and wait" shape as FileWriteApprovalGate.
builder.Services.AddSingleton<ImageClientFactory>();
builder.Services.AddSingleton<ImageGenerationService>();
builder.Services.AddSingleton<ImageSizeGate>();
builder.Services.AddSingleton<IAssistantModule, ImageGenModule>();

// Image attachment (vision input). ImageAttachmentService isn't
// an IAssistantModule (no tool to expose) - it's called directly from
// Home.razor's own attach flow, same as FileTextExtractor's static methods
// for document attachment.
builder.Services.AddSingleton<ImageAttachmentService>();

// Auto-backup. AutoBackupModule (periodic whole-data-folder zip,
// pruned to KeepCount) has zero AI tools of its own; it is pure background
// infrastructure, registered as an IAssistantModule so it starts with the
// app and appears in Settings' Modules list.
builder.Services.AddSingleton<IAssistantModule, AutoBackupModule>();

builder.Services.AddSingleton<ToolResultHolder>();
builder.Services.AddSingleton<ModuleRegistry>();

var app = builder.Build();

app.Services.GetRequiredService<AppDatabase>().EnsureCreated();
app.Services.GetRequiredService<PromptRepository>().SeedStartersOnce(); // the first run only: a deleted starter stays deleted

// Fire-and-forget, not awaited - module startup (most notably McpModule's
// stdio handshake with each configured server, which can legitimately take
// 10-90+ seconds, see its own InitializationTimeout comment) used to block
// Kestrel from accepting any connection at all until every module finished,
// so the page itself couldn't even start loading until MCP was done. Kestrel
// now starts immediately below; a chat request that arrives before module
// startup finishes just sees fewer tools until GetEnabledTools() picks up
// whatever's connected so far - the same graceful "partial capability while
// still starting" a user would expect, not a hard dependency.
_ = app.Services.GetRequiredService<ModuleRegistry>().StartEnabledModulesAsync(CancellationToken.None);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();

// Serves generated images to the browser. ImageGenerationService
// saves to a real local path and returns a file:// URI (Home.razor extracts
// the local path back out of the model's own Markdown image link) - but a
// file:// URI isn't loadable by a page served over http://, so the same
// folder is also exposed over HTTP here, under its own dedicated prefix
// (not wwwroot - these are generated user data, not build-time static assets).
var generatedImagesPath = Path.Combine(settings.AppData.ResolvedDataFolder(), "Workspace", "GeneratedImages");
Directory.CreateDirectory(generatedImagesPath);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(generatedImagesPath),
    RequestPath = "/generated-images",
});

// Same reasoning as GeneratedImages above: a chat bubble's
// thumbnail needs an http:// URL, not the file:// path ImageAttachmentService
// deals in internally.
var attachedImagesPath = Path.Combine(settings.AppData.ResolvedDataFolder(), "Workspace", "AttachedImages");
Directory.CreateDirectory(attachedImagesPath);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(attachedImagesPath),
    RequestPath = "/attached-images",
});

// Export a session to Markdown. A plain minimal API endpoint, not
// a Razor page/component - there's no UI here, just a file response, and a
// browser's own native download handling (triggered by a plain <a download>
// link in Home.razor's sidebar) is a better fit for a web app than trying to
// replicate the desktop apps' own native "Save As" dialog. Reads straight
// from the DB (ChatSessionRepository), not the live in-memory _messages a
// particular open circuit holds - any sidebar session can be exported, not
// just whichever one happens to be currently open in that browser tab.
app.MapGet("/export/{sessionId}", (string sessionId, ChatSessionRepository repository) =>
{
    var title = repository.ListSessions().FirstOrDefault(s => s.Id == sessionId)?.Title ?? "Untitled";
    var markdown = ChatMarkdownExporter.BuildMarkdown(title, repository.LoadMessages(sessionId));
    var safeFileName = string.Concat(title.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
    var fileName = (string.IsNullOrEmpty(safeFileName) ? "chat" : safeFileName) + ".md";
    return Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/markdown", fileName);
});

// Settings > Memories > Export memories: every remembered fact as a memory pack (see Memories/MemoryPack.cs).
app.MapGet("/export-memories", (MemoryService memoryService) =>
    Results.File(System.Text.Encoding.UTF8.GetBytes(memoryService.ExportPack()), "application/json",
        $"citraia-memories-{DateTime.Now:yyyy-MM-dd}.json"));

// Settings > Saved prompts: all of them (or one, by name) as a prompt pack (see Prompts/PromptPack.cs).
app.MapGet("/export-prompts", (PromptRepository repository, string? name) =>
{
    var prompts = repository.ListAll();
    if (!string.IsNullOrWhiteSpace(name)) prompts = prompts.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
    var fileName = string.IsNullOrWhiteSpace(name) ? $"citraia-prompts-{DateTime.Now:yyyy-MM-dd}.json" : $"citraia-prompt-{name}.json";
    return Results.File(System.Text.Encoding.UTF8.GetBytes(PromptPack.Write(prompts)), "application/json", fileName);
});

// Dictation: the browser posts a WAV recording, the words come back as {"text": ...} (see Services/SpeechService.cs).
app.MapPost("/api/dictate", async (HttpRequest request, SpeechService speech, AppSettings appSettings, CancellationToken cancellationToken) =>
{
    if (!appSettings.Speech.Enabled) return Results.Json(new { error = "Dictation is switched off (Settings > Speech)." }, statusCode: 409);
    const string tooLong = "That recording is too long. Dictate in shorter pieces.";
    if (request.ContentLength is > SpeechService.MaxAudioBytes) return Results.Json(new { error = tooLong }, statusCode: 413);
    using var buffer = new MemoryStream();
    var chunk = new byte[81920];
    int read;
    while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
    {
        buffer.Write(chunk, 0, read);
        if (buffer.Length > SpeechService.MaxAudioBytes) return Results.Json(new { error = tooLong }, statusCode: 413);
    }
    try { return Results.Json(new { text = await speech.TranscribeAsync(buffer.ToArray(), cancellationToken) }); }
    catch (SpeechException ex) { return Results.Json(new { error = ex.Message }, statusCode: 422); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogError(ex, "Dictation failed");
        return Results.Json(new { error = "Dictation failed (see the log)." }, statusCode: 500);
    }
});

// Reading aloud: the browser posts {"text": ...} (a sentence or two) and gets an MP3 recording back (see Services/SpeechService.cs).
app.MapPost("/api/speak", async (HttpRequest request, SpeechService speech, AppSettings appSettings, CancellationToken cancellationToken) =>
{
    if (!appSettings.Speech.Enabled) return Results.Json(new { error = "Speech is switched off (Settings > Speech)." }, statusCode: 409);
    SpeakRequest? body;
    try { body = await request.ReadFromJsonAsync<SpeakRequest>(cancellationToken); }
    catch (System.Text.Json.JsonException) { body = null; }
    if (body is null) return Results.Json(new { error = "That was not a request to speak." }, statusCode: 400);
    if ((body.Text ?? "").Length > SpeechService.MaxSpeakChars) return Results.Json(new { error = "That is too much to read in one piece." }, statusCode: 413);
    // The recording is made slower by the pitch's playback rate; the browser plays it that much faster (the header says how much).
    body = body with { Voice = Truncate(body.Voice), Model = Truncate(body.Model),
        Speed = body.Speed is double sp ? Math.Clamp(sp, SpeechService.MinSpeed, SpeechService.MaxSpeed) : null,
        Pitch = body.Pitch is double pi ? Math.Clamp(pi, SpeechService.MinPitch, SpeechService.MaxPitch) : null,
        Pause = body.Pause is double pa ? Math.Clamp(pa, 0.0, SpeechService.MaxPause) : null,
        ParagraphPause = body.ParagraphPause is double pp ? Math.Clamp(pp, 0.0, SpeechService.MaxPause) : null };
    try
    {
        var audio = await speech.SpeakAsync(body.Text ?? "", body, cancellationToken);
        request.HttpContext.Response.Headers["X-Voice-Rate"] = speech.RateFor(body.Pitch).ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
        // A piece that ends a paragraph, list item or heading carries a newline at its end: a longer pause follows it.
        var gap = speech.GapFor((body.Text ?? "").EndsWith(SpeechText.ParagraphEnd, StringComparison.Ordinal), body.Pause, body.ParagraphPause);
        request.HttpContext.Response.Headers["X-Voice-Gap"] = gap.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        return Results.File(audio, "audio/mpeg");
    }
    catch (SpeechException ex) { return Results.Json(new { error = ex.Message }, statusCode: 422); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogError(ex, "Reading aloud failed");
        return Results.Json(new { error = "Reading aloud failed (see the log)." }, statusCode: 500);
    }
});

static string? Truncate(string? value) => value is { Length: > 100 } ? value[..100] : value;

// Live dictation: the browser streams the microphone over a WebSocket and the words come back as they are recognised
// (see Services/LiveDictation.cs).
app.UseWebSockets();
app.Map(LiveDictation.Route, async (HttpContext context, SpeechService speech, AppSettings appSettings) =>
{
    if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
    using var browser = await context.WebSockets.AcceptWebSocketAsync();
    async Task Refuse(string message)
    {
        try
        {
            await browser.SendAsync(System.Text.Encoding.UTF8.GetBytes(LiveDictation.Message("error", "message", message)),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            await browser.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or ObjectDisposedException) { }
    }
    if (!LiveDictation.OriginOk(context.Request.Headers.Origin.ToString(), context.Request.Host.ToString()))
    { await Refuse("This page may not open the live connection."); return; }
    if (!appSettings.Speech.Enabled) { await Refuse("Dictation is switched off (Settings > Speech)."); return; }
    System.Net.WebSockets.ClientWebSocket lemonade;
    string model;
    try
    {
        model = await speech.LiveModelAsync(context.RequestAborted);
        await speech.EnsureLoadedAsync(model, context.RequestAborted);
        lemonade = await LiveDictation.OpenAsync(appSettings.Lemonade.BaseUrl, model, appSettings.Lemonade.ApiKey, context.RequestAborted);
    }
    catch (SpeechException ex) { await Refuse(ex.Message); return; }
    catch (OperationCanceledException) { return; }
    using (lemonade)
    {
        try
        {
            await browser.SendAsync(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { type = "ready", model })),
                System.Net.WebSockets.WebSocketMessageType.Text, true, context.RequestAborted);
            await LiveDictation.RunAsync(browser, lemonade, context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Logger.LogError(ex, "Live dictation failed"); // a failed dictation must never take the app down
        }
        try { await browser.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or ObjectDisposedException) { }
    }
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
