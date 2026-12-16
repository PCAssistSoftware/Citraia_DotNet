namespace CitraiaBlazor.Configuration;

/// <summary>
/// Strongly-typed view of appsettings.json's "Lemonade" section. Kept
/// separate from AppDataSettings/etc below so each config section can be
/// bound and passed around independently, e.g. only the Lemonade settings
/// get handed to the chat client factory.
///
/// Ported from the VB.NET/WPF Citraia app's Configuration\AppSettings.vb -
/// brought over in full now (all stages' fields), not stripped down to a
/// Stage-1-only subset, since this is a small, self-contained, non-UI file:
/// splitting it into artificial per-stage slices would mean re-editing it
/// repeatedly for no real benefit. Fields belonging to features not ported
/// yet (WebSearch, Persona, Backup, ...) simply sit unused until their own
/// stage's C# code exists.
/// </summary>
public class LemonadeSettings
{
    public string BaseUrl { get; set; } = "http://localhost:13305/v1/";
    public string ChatModel { get; set; } = "";
    public string EmbeddingModel { get; set; } = "";

    /// <summary>
    /// Optional - Lemonade doesn't currently enforce an API key (any
    /// non-empty string works), but its docs recommend providing one
    /// anyway. Every client that talks to Lemonade falls back to the
    /// harmless "lemonade" placeholder string when this is blank.
    /// </summary>
    public string ApiKey { get; set; } = "";
}

public class ImageGenSettings
{
    public string ModelId { get; set; } = "";
    public int DefaultWidth { get; set; } = 512;
    public int DefaultHeight { get; set; } = 512;
    public int Steps { get; set; } = 4;
    public double CfgScale { get; set; } = 1.0;
    public int Seed { get; set; } = -1;
}

public class SpeechSettings
{
    /// <summary>Show the microphone button beside the message box.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The speech-to-text model; empty = a Whisper model Lemonade has downloaded.</summary>
    public string ModelId { get; set; } = "";

    /// <summary>Whisper's short language code ("en"); empty lets the model decide.</summary>
    public string Language { get; set; } = "";

    /// <summary>Show the words while you speak (live dictation) instead of all at once after you stop.</summary>
    public bool Live { get; set; }

    /// <summary>The model for live dictation; empty = the best live-capable model Lemonade has downloaded.</summary>
    public string LiveModelId { get; set; } = "";

    /// <summary>Read each reply aloud as it arrives. Off: every answer still has a speaker button.</summary>
    public bool ReadAloud { get; set; }

    /// <summary>The text-to-speech model; empty = kokoro-v1, or the first one Lemonade has downloaded.</summary>
    public string VoiceModelId { get; set; } = "";

    /// <summary>The voice (one of SpeechService.Voices).</summary>
    public string Voice { get; set; } = "af_heart";

    /// <summary>How fast it speaks, 0.5 to 2.</summary>
    public double Speed { get; set; } = 1.0;

    /// <summary>Higher or lower than the voice as it is, in semitones (-6 to 12; 12 is an octave), at the same speed.</summary>
    public double Pitch { get; set; }

    /// <summary>Seconds of silence added between pieces of speech, 0 to 3.</summary>
    public double Pause { get; set; }

    /// <summary>Seconds of silence after a paragraph, list item or heading, 0 to 3.</summary>
    public double ParagraphPause { get; set; } = 0.3;
}

public class AppDataSettings
{
    /// <summary>
    /// Relative by default ("data") so the app is portable - copy the whole
    /// publish folder anywhere and its database/memories move with it.
    /// </summary>
    public string DataFolder { get; set; } = "data";

    /// <summary>
    /// DataFolder as stored may be relative (resolved against the app's own
    /// folder, AppContext.BaseDirectory - not the process's current working
    /// directory) or an absolute/%ENVVAR%-style path, returned as-is (after
    /// expansion).
    /// </summary>
    public string ResolvedDataFolder()
    {
        var expanded = Environment.ExpandEnvironmentVariables(DataFolder);
        return Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(AppContext.BaseDirectory, expanded);
    }
}

public class WebSearchSettings
{
    public string SearXngBaseUrl { get; set; } = "http://localhost:8888/";
    private string _engine = "SearXNG";

    // Jina is no longer offered: a settings file that still names it changes to the default.
    public string Engine { get => _engine; set => _engine = value == "Jina" ? "SearXNG" : value; }

    public string ExaApiKey { get; set; } = "";
    public string ContextApiKey { get; set; } = "";
    public string TavilyApiKey { get; set; } = "";
    public string FirecrawlApiKey { get; set; } = "";
}

public class BackupSettings
{
    public int IntervalDays { get; set; } = 7;
    public string BackupFolder { get; set; } = "data_backups";
    public int KeepCount { get; set; } = 5;

    public string ResolvedBackupFolder()
    {
        var expanded = Environment.ExpandEnvironmentVariables(BackupFolder);
        return Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(AppContext.BaseDirectory, expanded);
    }
}

public class FileSystemSettings
{
    public List<string> AllowedRoots { get; set; } = [];
}

public class MemorySettings
{
    public int CompactionTriggerPercent { get; set; } = 75;
}

public class AssistantSettings
{
    public string SystemPrompt { get; set; } = "You are a helpful local AI assistant running on the user's own machine.";

    /// <summary>The most the model may write in one chat reply, counting its thinking too (a scheduled job has its own limit).</summary>
    public int MaxReplyTokens { get; set; } = 65536;
}

public class PersonaSettings
{
    public string Identity { get; set; } = "";
    public string AboutUser { get; set; } = "";
    public string Tone { get; set; } = "Default";
    public string Verbosity { get; set; } = "Default";
    public string EmojiUsage { get; set; } = "Default";
    public string Vocabulary { get; set; } = "Default";

    // Formatting and habits the assistant is asked to avoid. Off adds nothing to the prompt.
    public bool NoMarkdown { get; set; }
    public bool NoHeaders { get; set; }
    public bool NoTables { get; set; }
    public bool NoLists { get; set; }
    public bool NoFlattery { get; set; }
    public bool NoEmDashes { get; set; }
    public bool NoContrastPhrasing { get; set; }
    public string CustomInstructions { get; set; } = "";
}

public class ModuleSettings
{
    public Dictionary<string, bool> Enabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The longest piece of a tool result sent to the model in one go (characters).
    /// A longer result is held and read on piece by piece with the read_more tool.
    /// About four characters make a token, so 40,000 is roughly 10,000 tokens.
    /// </summary>
    public int MaxToolOutputChars { get; set; } = 40000;
}

/// <summary>
/// Limits for one scheduled run, editable in Settings > Scheduler (saved at
/// once, applied from the next run). They used to be constants inside the
/// scheduler classes, so changing one meant rebuilding the app.
/// </summary>
public class SchedulerSettings
{
    /// <summary>The whole run, including every tool call, is stopped after this long.</summary>
    public int JobTimeoutSeconds { get; set; } = 1800;

    /// <summary>How many tool-call rounds (model round trips) one run may use.</summary>
    public int MaxToolRounds { get; set; } = 100;

    /// <summary>
    /// The most one reply may write, counting a model's thinking as well. A
    /// model that thinks at length and then writes a long report needs room
    /// for both, or the report is cut off part way.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 65536;

    /// <summary>
    /// When a reply is cut off at that limit, the run asks the model to carry
    /// on from where it stopped, up to this many times (0 = never).
    /// </summary>
    public int MaxContinuations { get; set; } = 2;

    /// <summary>
    /// A run that outgrows the model's context window always has the results of its older tool rounds cut down to
    /// their first few hundred characters in what is sent to the model (the saved chat keeps them whole). This also
    /// does it earlier, once the conversation is this big (an estimate, in tokens), for a server that is slow to read a
    /// very long conversation again. 0 = only when the window is full; a value under 20,000 counts as 20,000. The name
    /// differs from an earlier setting on purpose, so that its old default of 80,000 no longer applies.
    /// </summary>
    public int ShortenOverTokens { get; set; }
}

public class UiSettings
{
    public bool ThinkingPanelOpenByDefault { get; set; } = false;

    // The animated cat that shows what the assistant is doing (Settings > Interface).
    public bool AvatarEnabled { get; set; } = true;
    // A lemon (citron, zest, peel, rind, lemotron, lemi) or a cat (genie, jess, sid). The name AvatarCat is kept
    // from when there were only cats, so saved settings files keep loading.
    public string AvatarCat { get; set; } = "citron";
    public string AvatarStyle { get; set; } = "solid";     // solid (wireframe while asleep) or wire
    public string AvatarPosition { get; set; } = "left";   // top of the chat list (left) or of the stats panel (right)
}

/// <summary>Knowledge bases (Settings > Knowledge Bases).</summary>
public class KnowledgeSettings
{
    /// <summary>After a document is added, a chat model that is already loaded writes a short summary of it in the background.</summary>
    public bool Summarise { get; set; } = true;
}

/// <summary>
/// Root settings object, read/written whole by AppSettingsStore. Registered
/// as a singleton in DI so any service can ask for exactly the section it
/// needs.
/// </summary>
public class AppSettings
{
    public LemonadeSettings Lemonade { get; set; } = new();
    public AppDataSettings AppData { get; set; } = new();
    public WebSearchSettings WebSearch { get; set; } = new();
    public FileSystemSettings FileSystem { get; set; } = new();
    public MemorySettings Memory { get; set; } = new();
    public ModuleSettings Modules { get; set; } = new();
    public ImageGenSettings ImageGen { get; set; } = new();
    public SpeechSettings Speech { get; set; } = new();
    public AssistantSettings Assistant { get; set; } = new();
    public PersonaSettings Persona { get; set; } = new();
    public BackupSettings Backup { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public SchedulerSettings Scheduler { get; set; } = new();
    public KnowledgeSettings Knowledge { get; set; } = new();

    /// <summary>
    /// Copies every field's value from this into target's SAME nested
    /// objects (target.Lemonade.BaseUrl = ..., never target.Lemonade = ...)
    /// - a wholesale reassignment would detach target's own property from
    /// whatever a service captured a reference to at construction time.
    /// Used by the Settings screen's live reload.
    /// </summary>
    public void CopyInto(AppSettings target)
    {
        target.Lemonade.BaseUrl = Lemonade.BaseUrl;
        target.Lemonade.ChatModel = Lemonade.ChatModel;
        target.Lemonade.EmbeddingModel = Lemonade.EmbeddingModel;
        target.Lemonade.ApiKey = Lemonade.ApiKey;

        target.AppData.DataFolder = AppData.DataFolder;

        target.WebSearch.SearXngBaseUrl = WebSearch.SearXngBaseUrl;
        target.WebSearch.Engine = WebSearch.Engine;
        target.WebSearch.ExaApiKey = WebSearch.ExaApiKey;
        target.WebSearch.ContextApiKey = WebSearch.ContextApiKey;
        target.WebSearch.TavilyApiKey = WebSearch.TavilyApiKey;
        target.WebSearch.FirecrawlApiKey = WebSearch.FirecrawlApiKey;

        target.FileSystem.AllowedRoots = [.. FileSystem.AllowedRoots];

        target.Memory.CompactionTriggerPercent = Memory.CompactionTriggerPercent;

        target.Modules.Enabled = new Dictionary<string, bool>(Modules.Enabled, StringComparer.OrdinalIgnoreCase);
        target.Modules.MaxToolOutputChars = Modules.MaxToolOutputChars;

        target.ImageGen.ModelId = ImageGen.ModelId;
        target.ImageGen.DefaultWidth = ImageGen.DefaultWidth;
        target.ImageGen.DefaultHeight = ImageGen.DefaultHeight;
        target.ImageGen.Steps = ImageGen.Steps;
        target.ImageGen.CfgScale = ImageGen.CfgScale;
        target.ImageGen.Seed = ImageGen.Seed;

        target.Speech.Enabled = Speech.Enabled;
        target.Speech.ModelId = Speech.ModelId;
        target.Speech.Language = Speech.Language;
        target.Speech.Live = Speech.Live;
        target.Speech.LiveModelId = Speech.LiveModelId;
        target.Speech.ReadAloud = Speech.ReadAloud;
        target.Speech.VoiceModelId = Speech.VoiceModelId;
        target.Speech.Voice = Speech.Voice;
        target.Speech.Speed = Speech.Speed;
        target.Speech.Pitch = Speech.Pitch;
        target.Speech.Pause = Speech.Pause;
        target.Speech.ParagraphPause = Speech.ParagraphPause;

        target.Assistant.SystemPrompt = Assistant.SystemPrompt;
        target.Assistant.MaxReplyTokens = Assistant.MaxReplyTokens;

        target.Persona.Identity = Persona.Identity;
        target.Persona.AboutUser = Persona.AboutUser;
        target.Persona.Tone = Persona.Tone;
        target.Persona.Verbosity = Persona.Verbosity;
        target.Persona.EmojiUsage = Persona.EmojiUsage;
        target.Persona.Vocabulary = Persona.Vocabulary;
        target.Persona.NoMarkdown = Persona.NoMarkdown;
        target.Persona.NoHeaders = Persona.NoHeaders;
        target.Persona.NoTables = Persona.NoTables;
        target.Persona.NoLists = Persona.NoLists;
        target.Persona.NoFlattery = Persona.NoFlattery;
        target.Persona.NoEmDashes = Persona.NoEmDashes;
        target.Persona.NoContrastPhrasing = Persona.NoContrastPhrasing;
        target.Persona.CustomInstructions = Persona.CustomInstructions;

        target.Backup.IntervalDays = Backup.IntervalDays;
        target.Backup.BackupFolder = Backup.BackupFolder;
        target.Backup.KeepCount = Backup.KeepCount;

        target.Ui.ThinkingPanelOpenByDefault = Ui.ThinkingPanelOpenByDefault;
        target.Ui.AvatarEnabled = Ui.AvatarEnabled;
        target.Ui.AvatarCat = Ui.AvatarCat;
        target.Ui.AvatarStyle = Ui.AvatarStyle;
        target.Ui.AvatarPosition = Ui.AvatarPosition;
        target.Knowledge.Summarise = Knowledge.Summarise;

        target.Scheduler.JobTimeoutSeconds = Scheduler.JobTimeoutSeconds;
        target.Scheduler.MaxToolRounds = Scheduler.MaxToolRounds;
        target.Scheduler.MaxOutputTokens = Scheduler.MaxOutputTokens;
        target.Scheduler.MaxContinuations = Scheduler.MaxContinuations;
        target.Scheduler.ShortenOverTokens = Scheduler.ShortenOverTokens;
    }
}
