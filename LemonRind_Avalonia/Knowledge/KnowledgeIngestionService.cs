using Microsoft.Extensions.AI;
using LemonRindAvalonia.Modules.WebReader;
using LemonRindAvalonia.Services;

namespace LemonRindAvalonia.Knowledge;

/// <summary>What checking a folder again found and did.</summary>
public sealed record FolderChanges(int Added, int Changed, int Removed, int Unchanged, int Unreadable)
{
    public string Summary =>
        Added + Changed + Removed == 0
            ? $"No changes ({Unchanged} file{(Unchanged == 1 ? "" : "s")} checked)."
            : $"{Added} new, {Changed} changed, {Removed} removed, {Unchanged} unchanged" + (Unreadable > 0 ? $", {Unreadable} could not be read" : "") + ".";
}

/// <summary>
/// Ingests a source into a Knowledge Base: extract/fetch → chunk → embed →
/// persist. Reuses FileTextExtractor (its uncapped variant - chunking, not
/// truncation, is what handles a large document here) and WebReaderClient
/// rather than building separate extraction code.
///
/// Ported from the VB.NET/WPF LemonRind app's Knowledge\KnowledgeIngestionService.vb.
/// </summary>
public class KnowledgeIngestionService
{
    // Generous compared to WebReaderClient's default 8000 (right for
    // folding one page into a single chat turn) - ingestion chunks the
    // whole page, so there's no reason to cap it that tightly, just a sane
    // outer bound against a truly pathological page.
    private const int IngestionWebTextLimit = 500_000;

    private readonly KnowledgeRepository _repository;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly WebReaderClient _webReaderClient;
    private readonly PictureReader _pictureReader;
    private readonly string _embeddingModel;
    private readonly LemonadeManagementClient _managementClient;
    private readonly IChatClient _chatClient;
    private readonly Configuration.AppSettings _settings;

    /// <summary>The embedding model in use (the one this service's generator was built with) - what a knowledge base is checked against.</summary>
    public string EmbeddingModelName => _embeddingModel;

    public KnowledgeIngestionService(KnowledgeRepository repository, EmbeddingClientFactory embeddingClientFactory, WebReaderClient webReaderClient, PictureReader pictureReader,
        LemonadeManagementClient managementClient, IChatClient chatClient, Configuration.AppSettings settings)
    {
        _pictureReader = pictureReader;
        _repository = repository;
        _embeddingGenerator = embeddingClientFactory.CreateEmbeddingGenerator();
        _embeddingModel = embeddingClientFactory.ModelName;
        _webReaderClient = webReaderClient;
        _managementClient = managementClient;
        _chatClient = chatClient;
        _settings = settings;
    }

    public Task AddFileSourceAsync(string knowledgeBaseId, string filePath, CancellationToken cancellationToken) =>
        PictureReader.IsPicture(filePath)
            ? AddPictureSourceAsync(knowledgeBaseId, filePath, cancellationToken)
            : IngestSingleTextAsync(knowledgeBaseId, "File", filePath, Path.GetFileName(filePath),
                () => Task.FromResult(FileTextExtractor.ExtractTextUncapped(filePath)), cancellationToken, file: filePath);

    /// <summary>A SHA-256 hash of a file's contents: a changed file gets a different one, whatever its date says.</summary>
    public static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
    }

    /// <summary>The readable files of a folder (subfolders included), by their path inside it, e.g. "notes/peas.md".</summary>
    public static SortedDictionary<string, string> FolderFiles(string folderPath) =>
        new(Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories)
            .Where(f => FileTextExtractor.IsSupported(f) || PictureReader.IsPicture(f))
            .ToDictionary(f => Path.GetRelativePath(folderPath, f).Replace('\\', '/'), f => f), StringComparer.Ordinal);

    private async Task AddPictureSourceAsync(string knowledgeBaseId, string filePath, CancellationToken cancellationToken)
    {
        var sourceId = _repository.CreateSource(knowledgeBaseId, "File", filePath, Path.GetFileName(filePath));
        await ReadPictureAsync(knowledgeBaseId, sourceId, Path.GetFileName(filePath), filePath, cancellationToken);
    }

    /// <summary>
    /// Reads a picture source again with the model that is loaded now (its first reading was poor, say). Uses the shrunk
    /// copy kept in the database, so it works even after the original file has gone.
    /// </summary>
    public async Task RereadPictureAsync(string knowledgeBaseId, string sourceId, CancellationToken cancellationToken)
    {
        var source = _repository.ListSources(knowledgeBaseId).FirstOrDefault(s => s.Id == sourceId);
        if (source is null || !PictureReader.IsPicture(source.Reference)) return;

        _repository.BeginRereading(sourceId);
        await ReadPictureAsync(knowledgeBaseId, sourceId, source.DisplayName, null, cancellationToken);
    }

    /// <summary>What the loaded vision model says about a picture inside a folder. Throws PictureModelException if no loaded model can see.</summary>
    private async Task<string> ReadPictureTextAsync(string path, CancellationToken cancellationToken)
    {
        var image = _pictureReader.ShrinkPicture(path);
        var (text, _) = await _pictureReader.DescribeAsync(image, Path.GetFileName(path), cancellationToken);
        return text;
    }

    /// <summary>Describes the picture, keeps the description on the source, then chunks and embeds it like any text.</summary>
    private async Task ReadPictureAsync(string knowledgeBaseId, string sourceId, string displayName, string? path, CancellationToken cancellationToken)
    {
        try
        {
            byte[] image;
            if (path is not null)
            {
                image = _pictureReader.ShrinkPicture(path);
                // kept before reading, so "Read again" works even if this first reading fails (the loaded model cannot
                // see pictures, say, and the person loads one that can)
                _repository.SetPicture(sourceId, null, image);
            }
            else
            {
                image = _repository.GetPictureImage(sourceId)
                    ?? throw new PictureReadException("The picture is no longer kept here to read again. Add it again.");
            }

            var (text, _) = await _pictureReader.DescribeAsync(image, displayName, cancellationToken);
            _repository.SetPicture(sourceId, text, null);

            var chunkCount = await EmbedAndSaveChunksAsync(knowledgeBaseId, sourceId, text, startingChunkIndex: 0, cancellationToken);
            if (chunkCount == 0) _repository.MarkSourceFailed(sourceId, "The description had no text.");
            else _repository.MarkSourceReady(sourceId, chunkCount);
        }
        catch (Exception ex)
        {
            _repository.MarkSourceFailed(sourceId, ex.Message);
        }
    }

    public Task AddWebsiteSourceAsync(string knowledgeBaseId, string url, CancellationToken cancellationToken) =>
        IngestSingleTextAsync(knowledgeBaseId, "Website", url, url,
            async () =>
            {
                var page = await _webReaderClient.ReadAsync(url, cancellationToken, IngestionWebTextLimit);
                return page.Text;
            }, cancellationToken);

    public Task AddTextSourceAsync(string knowledgeBaseId, string text, string displayName, CancellationToken cancellationToken) =>
        IngestSingleTextAsync(knowledgeBaseId, "Text", null, displayName, () => Task.FromResult(text), cancellationToken);

    /// <summary>
    /// A folder is ONE source (not one per file inside it) - a folder shows
    /// as a single entry, and deleting it removes everything ingested from
    /// it in one action. Each file's extraction is isolated in its own try
    /// so one unreadable file doesn't fail the whole folder - only reported
    /// as failed overall if literally nothing could be read from it.
    /// </summary>
    public async Task AddFolderSourceAsync(string knowledgeBaseId, string folderPath, CancellationToken cancellationToken)
    {
        var displayName = new DirectoryInfo(folderPath).Name;
        var sourceId = _repository.CreateSource(knowledgeBaseId, "Folder", folderPath, displayName);

        try
        {
            var files = FolderFiles(folderPath);

            var totalChunkCount = 0;
            var readableFileCount = 0;
            var skippedPictures = 0;
            string? pictureProblem = null; // why the loaded model cannot read pictures right now, once known

            foreach (var (label, filePath) in files)
            {
                var (saved, problem) = await ReadFolderFileAsync(knowledgeBaseId, sourceId, label, filePath, totalChunkCount, pictureProblem, cancellationToken);
                if (problem is not null)
                {
                    pictureProblem = problem; // every other picture would fail the same way
                    skippedPictures++;
                }
                if (saved > 0)
                {
                    totalChunkCount += saved;
                    readableFileCount++;
                }
            }

            if (readableFileCount == 0)
            {
                _repository.MarkSourceFailed(sourceId, pictureProblem ?? (files.Count == 0 ? "No supported files found in this folder." : "None of the files in this folder could be read."));
            }
            else
            {
                var note = skippedPictures > 0 ? $"{skippedPictures} picture{(skippedPictures == 1 ? "" : "s")} not read: {pictureProblem}" : null;
                _repository.MarkSourceReady(sourceId, totalChunkCount, note);
                SummariseLater(knowledgeBaseId, sourceId);
            }
        }
        catch (Exception ex)
        {
            _repository.MarkSourceFailed(sourceId, ex.Message);
        }
    }

    /// <summary>
    /// Reads one file of a folder into chunks and notes its hash. Returns the chunks saved, and why a picture could not
    /// be read (pictureProblem given means pictures are already known to fail, so it is not tried). An unreadable file
    /// is skipped (0 chunks): one bad PDF does not sink the folder. A different embedding model stops everything.
    /// </summary>
    private async Task<(int Saved, string? PictureProblem)> ReadFolderFileAsync(string knowledgeBaseId, string sourceId, string label, string filePath,
        int firstIndex, string? pictureProblem, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            if (PictureReader.IsPicture(filePath))
            {
                if (pictureProblem is not null) return (0, pictureProblem);
                try { text = await ReadPictureTextAsync(filePath, cancellationToken); }
                catch (PictureModelException ex) { return (0, ex.Message); }
            }
            else
            {
                text = FileTextExtractor.ExtractTextUncapped(filePath);
            }
        }
        catch (Exception ex) when (ex is not KnowledgeModelMismatchException)
        {
            return (0, null);
        }

        var saved = await EmbedAndSaveChunksAsync(knowledgeBaseId, sourceId, text, firstIndex, cancellationToken, label);
        if (saved > 0) _repository.RecordDocument(sourceId, label, Fingerprint(filePath));
        return (saved, null);
    }

    private async Task IngestSingleTextAsync(string knowledgeBaseId, string sourceType, string? reference, string displayName, Func<Task<string>> getText,
        CancellationToken cancellationToken, string? file = null)
    {
        var sourceId = _repository.CreateSource(knowledgeBaseId, sourceType, reference, displayName);
        try
        {
            var text = await getText();
            var chunkCount = await EmbedAndSaveChunksAsync(knowledgeBaseId, sourceId, text, startingChunkIndex: 0, cancellationToken);

            if (chunkCount == 0)
            {
                _repository.MarkSourceFailed(sourceId, "Nothing to ingest - the source had no readable text.");
            }
            else
            {
                _repository.MarkSourceReady(sourceId, chunkCount);
                _repository.RecordDocument(sourceId, "", file is null ? "" : Fingerprint(file));
                SummariseLater(knowledgeBaseId, sourceId);
            }
        }
        catch (Exception ex)
        {
            _repository.MarkSourceFailed(sourceId, ex.Message);
        }
    }

    // --- Checking a folder again ------------------------------------------------------------------------------------

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _checking = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _summarising = new();

    /// <summary>Raised (from any thread) when a folder check or a round of summaries starts or ends, so screens can redraw.</summary>
    public event Action? Changed;

    public bool IsChecking(string sourceId) => _checking.ContainsKey(sourceId);
    public bool IsSummarising(string sourceId) => _summarising.ContainsKey(sourceId);

    /// <summary>
    /// Brings a folder source up to date: reads new and changed files, drops deleted ones, keeps the rest. Files are
    /// compared by a hash of their contents; a folder added before hashes were kept has none, so its first check reads
    /// every file again. folderPath overrides where the files are (the browser edition uploads them again, to a new
    /// place). Throws InvalidOperationException, with a message fit to show, if the folder is not there.
    /// </summary>
    public async Task<FolderChanges> CheckFolderAsync(string knowledgeBaseId, string sourceId, string? folderPath = null, CancellationToken cancellationToken = default)
    {
        var source = _repository.GetSource(sourceId);
        if (source is null || source.SourceType != "Folder") throw new InvalidOperationException("That is not a folder source.");
        folderPath ??= source.Reference;
        if (!Directory.Exists(folderPath)) throw new InvalidOperationException($"The folder {folderPath} is no longer there.");

        _checking[sourceId] = 0;
        Changed?.Invoke();
        try
        {
            var files = FolderFiles(folderPath);
            var stored = _repository.ListDocuments(sourceId).ToDictionary(d => d.Label, d => d.Fingerprint, StringComparer.Ordinal);
            int added = 0, changed = 0, unchanged = 0, unreadable = 0;
            string? pictureProblem = null;
            foreach (var (label, filePath) in files)
            {
                if (stored.TryGetValue(label, out var known) && known == Fingerprint(filePath))
                {
                    unchanged++;
                    continue;
                }
                if (stored.ContainsKey(label))
                {
                    changed++;
                    _repository.RemoveDocument(sourceId, label);
                }
                else
                {
                    added++;
                }
                var (saved, problem) = await ReadFolderFileAsync(knowledgeBaseId, sourceId, label, filePath, _repository.NextChunkIndex(sourceId), pictureProblem, cancellationToken);
                pictureProblem = problem ?? pictureProblem;
                if (saved == 0) unreadable++;
            }
            var removed = 0;
            foreach (var label in stored.Keys.Where(label => !files.ContainsKey(label)).ToList())
            {
                _repository.RemoveDocument(sourceId, label);
                removed++;
            }
            _repository.MarkSourceReady(sourceId, _repository.CountChunks(sourceId), pictureProblem is null ? null : $"Some pictures were not read: {pictureProblem}");
            SummariseLater(knowledgeBaseId, sourceId);
            return new FolderChanges(added, changed, removed, unchanged, unreadable);
        }
        finally
        {
            _checking.TryRemove(sourceId, out _);
            Changed?.Invoke();
        }
    }

    // --- Summaries --------------------------------------------------------------------------------------------------
    // Chunks are good at finding the passage that answers a narrow question, but poor at broad ones ("what is in my
    // garden notes?"), because no chunk says what a whole document is about. So after a document is added, a chat model
    // writes a few sentences about it, kept with the document and stored as one more chunk, searched like the rest. Only a
    // chat model that is ALREADY loaded is used, never one loaded for the purpose: Lemonade holds one chat model at a time,
    // and loading another would push out the one the person is chatting with. With none loaded, the summaries wait.

    private const int SummaryMaxWords = 6000;

    private const string SummaryPrompt =
        "You write short summaries of documents for a search index. In 3 to 6 plain sentences, say what the document is, " +
        "its main topics, and the key names, dates, figures and conclusions in it. Write only the summary: no heading, no " +
        "list, no remarks about the task.";

    /// <summary>Writes the missing summaries of a source in the background, if summaries are switched on.</summary>
    private void SummariseLater(string knowledgeBaseId, string sourceId)
    {
        if (!_settings.Knowledge.Summarise) return;
        _ = Task.Run(() => SummariseSourceAsync(knowledgeBaseId, sourceId));
    }

    /// <summary>The documents of a source that still need a summary (pictures never do: their text is a description).</summary>
    public List<string> PendingSummaries(string sourceId)
    {
        var source = _repository.GetSource(sourceId);
        if (source is null || source.Status != "Ready" || source.IsPicture) return [];
        return _repository.ListDocuments(sourceId)
            .Where(d => d.Summary is null && !(d.Label.Length > 0 && PictureReader.IsPicture(d.Label)))
            .Select(d => d.Label).ToList();
    }

    /// <summary>
    /// Writes a summary of each document of a source that has none, with a chat model that is already loaded. Returns how
    /// many were written. If none can be written now (no chat model loaded, say), the source keeps a note saying why,
    /// which the Summarise button clears by trying again.
    /// </summary>
    public async Task<int> SummariseSourceAsync(string knowledgeBaseId, string sourceId, CancellationToken cancellationToken = default)
    {
        if (!_summarising.TryAdd(sourceId, 0)) return 0;
        Changed?.Invoke();
        var written = 0;
        try
        {
            var pending = PendingSummaries(sourceId);
            if (pending.Count == 0) return 0;
            var source = _repository.GetSource(sourceId);
            var model = await LoadedChatModelAsync(cancellationToken);
            if (model is null)
            {
                _repository.SetSummaryNote(sourceId, "Not summarised yet: no chat model is loaded. Load one (pick it in the model list), then press Summarise.");
                return 0;
            }
            foreach (var label in pending)
            {
                var (text, cut) = _repository.DocumentText(sourceId, label, SummaryMaxWords);
                if (string.IsNullOrWhiteSpace(text)) continue;
                var name = label.Length > 0 ? label : source?.DisplayName ?? "document";
                var note = cut ? " (only the first part of a long document is given)" : "";
                var response = await _chatClient.GetResponseAsync(
                    [new ChatMessage(ChatRole.System, SummaryPrompt), new ChatMessage(ChatRole.User, $"Document: {name}{note}\n\n{text}")],
                    new ChatOptions { ModelId = model }, cancellationToken);
                var summary = string.Join(' ', (response.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (summary.Length == 0) continue;
                var searchable = $"Summary of {name}: {summary}";
                var vector = (await _embeddingGenerator.GenerateAsync([searchable], cancellationToken: cancellationToken))[0].Vector.ToArray();
                _repository.SetSummary(knowledgeBaseId, sourceId, label, summary, searchable, vector);
                written++;
            }
            _repository.SetSummaryNote(sourceId, null);
        }
        catch (Exception ex)
        {
            _repository.SetSummaryNote(sourceId, $"Summaries stopped: {ex.Message}");
        }
        finally
        {
            _summarising.TryRemove(sourceId, out _);
            Changed?.Invoke();
        }
        return written;
    }

    /// <summary>A chat model Lemonade has loaded now, or null.</summary>
    private async Task<string?> LoadedChatModelAsync(CancellationToken cancellationToken)
    {
        var health = await _managementClient.GetHealthAsync(cancellationToken);
        if (health is null) return null;
        var chat = (await _managementClient.ListDownloadedModelsAsync(cancellationToken))
            .Where(m => m.Labels.Contains("chat", StringComparer.OrdinalIgnoreCase))
            .Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = health.AllModelsLoaded.Select(m => m.ModelName).ToList();
        if (!string.IsNullOrEmpty(health.ModelLoaded)) loaded.Insert(0, health.ModelLoaded);
        return loaded.FirstOrDefault(chat.Contains);
    }

    /// <summary>Chunks text, embeds every chunk in one batched call (far fewer round-trips than one call per chunk), and saves them. Returns how many chunks were saved.</summary>
    private async Task<int> EmbedAndSaveChunksAsync(string knowledgeBaseId, string sourceId, string text, int startingChunkIndex, CancellationToken cancellationToken, string label = "")
    {
        var chunks = TextChunker.ChunkText(text);
        if (chunks.Count == 0) return 0;

        // Refuse before spending time embedding: mixing models in one knowledge base would ruin its search.
        var kb = _repository.GetKnowledgeBase(knowledgeBaseId);
        if (kb is not null)
        {
            var problem = KnowledgeCompatibility.Check(kb, _embeddingModel);
            if (problem.Length > 0) throw new KnowledgeModelMismatchException(problem);
        }

        var embeddingResults = await _embeddingGenerator.GenerateAsync(chunks, cancellationToken: cancellationToken);
        var dimensions = embeddingResults[0].Vector.Length;

        // A knowledge base that never recorded its model is checked by the size of its vectors instead.
        if (kb is not null)
        {
            var storedSize = kb.EmbeddingDimensions > 0 ? kb.EmbeddingDimensions : _repository.StoredVectorDimensions(knowledgeBaseId);
            if (storedSize > 0 && storedSize != dimensions)
            {
                throw new KnowledgeModelMismatchException(KnowledgeCompatibility.DimensionMessage(kb, storedSize, dimensions));
            }
        }

        for (var i = 0; i < chunks.Count; i++)
        {
            _repository.SaveChunk(knowledgeBaseId, sourceId, startingChunkIndex + i, chunks[i], embeddingResults[i].Vector.ToArray(), label);
        }

        // The first time vectors are stored (or the first since this was recorded), remember which model made them.
        if (kb is not null && string.IsNullOrWhiteSpace(kb.EmbeddingModel))
        {
            _repository.SetEmbeddingModel(knowledgeBaseId, _embeddingModel, dimensions);
        }

        return chunks.Count;
    }

    /// <summary>
    /// Embeds every chunk of a knowledge base again with the current embedding model. Returns how many chunks were
    /// done. The chunk text is stored, so the original documents are not needed. The new vectors are all computed
    /// first and swapped in together, so a failure part way leaves the knowledge base as it was.
    /// </summary>
    public async Task<int> ReembedAsync(string knowledgeBaseId, CancellationToken cancellationToken)
    {
        if (!KnowledgeCompatibility.TryStartReembedding(knowledgeBaseId)) return 0;
        try
        {
            var chunks = _repository.ListChunkContents(knowledgeBaseId);
            if (chunks.Count == 0)
            {
                _repository.SetEmbeddingModel(knowledgeBaseId, _embeddingModel, 0); // nothing stored: just adopt the current model
                return 0;
            }

            const int batchSize = 32;
            var vectors = new List<(string ChunkId, float[] Vector)>(chunks.Count);
            for (var start = 0; start < chunks.Count; start += batchSize)
            {
                var batch = chunks.Skip(start).Take(batchSize).ToList();
                var results = await _embeddingGenerator.GenerateAsync(batch.Select(c => c.Content).ToList(), cancellationToken: cancellationToken);
                for (var i = 0; i < batch.Count; i++) vectors.Add((batch[i].Id, results[i].Vector.ToArray()));
            }

            _repository.ReplaceEmbeddings(knowledgeBaseId, vectors, _embeddingModel);
            return chunks.Count;
        }
        finally
        {
            KnowledgeCompatibility.FinishReembedding(knowledgeBaseId);
        }
    }
}
