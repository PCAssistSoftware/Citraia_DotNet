using CitraiaAvalonia.Data;
using CitraiaAvalonia.Services;

namespace CitraiaAvalonia.Knowledge;

public class KnowledgeBaseSummary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }

    /// <summary>The embedding model that built this knowledge base's vectors ("" if not recorded - built before it was kept).</summary>
    public string EmbeddingModel { get; set; } = "";

    /// <summary>How many numbers each stored vector has (0 if not recorded).</summary>
    public int EmbeddingDimensions { get; set; }
}

/// <summary>One ingested source within a Knowledge Base - a file, folder, website, or pasted text.</summary>
public class KnowledgeSource
{
    public string Id { get; set; } = "";
    public string KnowledgeBaseId { get; set; } = "";
    public string SourceType { get; set; } = "";
    public string Reference { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Status { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
    public int ChunkCount { get; set; }
    public DateTime AddedAt { get; set; }

    /// <summary>What a vision model wrote about a picture source; empty for any other source.</summary>
    public string PictureText { get; set; } = "";

    /// <summary>A file source that is a picture (read by a vision model rather than as text).</summary>
    public bool IsPicture => SourceType == "File" && Services.PictureReader.IsPicture(Reference);

    public bool HasPictureText => PictureText.Length > 0;

    /// <summary>A note on a source that is ready but had something left out (pictures the loaded model could not read).</summary>
    public bool HasNote => Status != "Failed" && ErrorMessage.Length > 0;

    /// <summary>Whether "Read again" is offered: a picture that is not being read right now.</summary>
    public bool CanReadAgain => IsPicture && Status != "Ingesting";

    /// <summary>Why some summaries are missing (no chat model loaded, say); empty when none are.</summary>
    public string SummaryNote { get; set; } = "";

    // Screen state for a source row, filled in by the desktop edition's knowledge card (the browser edition works these
    // out as it draws the row).
    public bool CanCheckFolder { get; set; }
    public bool CanSummarise { get; set; }
    public string SummariesButtonText { get; set; } = "";
    public bool HasSummaries => SummariesButtonText.Length > 0;
    public string SummaryStatus { get; set; } = "";
    public bool HasSummaryStatus => SummaryStatus.Length > 0;
}

/// <summary>One document of a source: a file of a folder (Label is its path inside it), or the source itself (Label "").</summary>
public class KnowledgeDocument
{
    public string Label { get; set; } = "";

    /// <summary>A SHA-256 hash of the file, to notice changes when a folder is checked again ("" = not known).</summary>
    public string Fingerprint { get; set; } = "";

    /// <summary>The summary a chat model wrote of it, or null.</summary>
    public string? Summary { get; set; }
}

/// <summary>
/// Data access for RAG knowledge bases. Same brute-force cosine-similarity
/// approach as MemoryRepository, scoped per knowledge base rather than
/// global.
///
/// Ported from the VB.NET/WPF Citraia app's Knowledge\KnowledgeRepository.vb.
/// </summary>
public class KnowledgeRepository(AppDatabase database)
{
    public string CreateKnowledgeBase(string name, string description)
    {
        var id = Guid.NewGuid().ToString();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO KnowledgeBases (Id, Name, Description, CreatedAt)
            VALUES (@id, @name, @description, @createdAt);
            """;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@description", string.IsNullOrWhiteSpace(description) ? DBNull.Value : description);
        command.Parameters.AddWithValue("@createdAt", DateTime.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>Deletes a knowledge base and everything in it (sources and chunks) - wrapped in a transaction, same pattern as ChatSessionRepository.DeleteSession.</summary>
    public void DeleteKnowledgeBase(string id)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM KnowledgeDocuments WHERE SourceId IN (SELECT Id FROM KnowledgeSources WHERE KnowledgeBaseId = @id);";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }
        foreach (var tableName in new[] { "KnowledgeChunks", "KnowledgeSources" })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {tableName} WHERE KnowledgeBaseId = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM KnowledgeBases WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public List<KnowledgeBaseSummary> ListKnowledgeBases()
    {
        var results = new List<KnowledgeBaseSummary>();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Description, CreatedAt, EmbeddingModel, EmbeddingDimensions FROM KnowledgeBases ORDER BY CreatedAt ASC;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new KnowledgeBaseSummary
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Description = reader.IsDBNull(2) ? "" : reader.GetString(2),
                CreatedAt = DateTimeHelpers.ParseUtc(reader.GetString(3)),
                EmbeddingModel = reader.IsDBNull(4) ? "" : reader.GetString(4),
                EmbeddingDimensions = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
            });
        }
        return results;
    }

    public KnowledgeBaseSummary? GetKnowledgeBase(string id) => ListKnowledgeBases().FirstOrDefault(kb => kb.Id == id);

    /// <summary>Records which embedding model built a knowledge base's vectors, and how many numbers each has.</summary>
    public void SetEmbeddingModel(string knowledgeBaseId, string model, int dimensions)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE KnowledgeBases SET EmbeddingModel = @model, EmbeddingDimensions = @dimensions WHERE Id = @id;";
        command.Parameters.AddWithValue("@model", string.IsNullOrWhiteSpace(model) ? DBNull.Value : model);
        command.Parameters.AddWithValue("@dimensions", dimensions > 0 ? dimensions : DBNull.Value);
        command.Parameters.AddWithValue("@id", knowledgeBaseId);
        command.ExecuteNonQuery();
    }

    /// <summary>How many numbers each stored vector has, read from the first stored chunk (0 if there are no chunks) - the way to compare a knowledge base that never recorded its model.</summary>
    public int StoredVectorDimensions(string knowledgeBaseId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT length(Embedding) FROM KnowledgeChunks WHERE KnowledgeBaseId = @kbId LIMIT 1;";
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        var bytes = command.ExecuteScalar();
        return bytes is long length ? (int)(length / sizeof(float)) : 0;
    }

    /// <summary>Every chunk's id and text, in order - the text is what gets embedded again when a knowledge base is re-embedded, so the original documents are not needed.</summary>
    public List<(string Id, string Content)> ListChunkContents(string knowledgeBaseId)
    {
        var results = new List<(string, string)>();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Content FROM KnowledgeChunks WHERE KnowledgeBaseId = @kbId ORDER BY SourceId, ChunkIndex;";
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add((reader.GetString(0), reader.GetString(1)));
        return results;
    }

    /// <summary>
    /// Swaps in new vectors for chunks and records the model that made them, all in one transaction: a failure part way
    /// leaves the knowledge base exactly as it was, never half old vectors and half new.
    /// </summary>
    public void ReplaceEmbeddings(string knowledgeBaseId, IReadOnlyList<(string ChunkId, float[] Vector)> vectors, string model)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        foreach (var (chunkId, vector) in vectors)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE KnowledgeChunks SET Embedding = @embedding WHERE Id = @id;";
            command.Parameters.AddWithValue("@embedding", VectorMath.ToBytes(vector));
            command.Parameters.AddWithValue("@id", chunkId);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE KnowledgeBases SET EmbeddingModel = @model, EmbeddingDimensions = @dimensions WHERE Id = @id;";
            command.Parameters.AddWithValue("@model", string.IsNullOrWhiteSpace(model) ? DBNull.Value : model);
            command.Parameters.AddWithValue("@dimensions", vectors.Count > 0 ? vectors[0].Vector.Length : DBNull.Value);
            command.Parameters.AddWithValue("@id", knowledgeBaseId);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Creates a source row up front (Status="Ingesting") so it shows in the UI immediately, before extraction/embedding finishes - see KnowledgeIngestionService.</summary>
    public string CreateSource(string knowledgeBaseId, string sourceType, string? reference, string displayName)
    {
        var id = Guid.NewGuid().ToString();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO KnowledgeSources (Id, KnowledgeBaseId, SourceType, Reference, DisplayName, Status, ErrorMessage, ChunkCount, AddedAt)
            VALUES (@id, @kbId, @sourceType, @reference, @displayName, 'Ingesting', NULL, 0, @addedAt);
            """;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        command.Parameters.AddWithValue("@sourceType", sourceType);
        command.Parameters.AddWithValue("@reference", (object?)reference ?? DBNull.Value);
        command.Parameters.AddWithValue("@displayName", displayName);
        command.Parameters.AddWithValue("@addedAt", DateTime.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>Keeps what a vision model wrote about a picture and/or a shrunk copy of the picture on its source. Null leaves that part as it is.</summary>
    public void SetPicture(string sourceId, string? text, byte[]? image)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE KnowledgeSources
            SET PictureText = CASE WHEN @hasText = 1 THEN @text ELSE PictureText END,
                PictureImage = CASE WHEN @hasImage = 1 THEN @image ELSE PictureImage END
            WHERE Id = @id;
            """;
        command.Parameters.AddWithValue("@hasText", text is null ? 0 : 1);
        command.Parameters.AddWithValue("@text", (object?)text ?? DBNull.Value);
        command.Parameters.AddWithValue("@hasImage", image is null ? 0 : 1);
        command.Parameters.AddWithValue("@image", (object?)image ?? DBNull.Value);
        command.Parameters.AddWithValue("@id", sourceId);
        command.ExecuteNonQuery();
    }

    /// <summary>The shrunk copy of a picture source, or null.</summary>
    public byte[]? GetPictureImage(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT PictureImage FROM KnowledgeSources WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", sourceId);
        return command.ExecuteScalar() is byte[] bytes ? bytes : null;
    }

    /// <summary>Puts a source back into the Ingesting state and throws away its chunks, ready to be read again.</summary>
    public void BeginRereading(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM KnowledgeChunks WHERE SourceId = @id;";
            command.Parameters.AddWithValue("@id", sourceId);
            command.ExecuteNonQuery();
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE KnowledgeSources SET Status = 'Ingesting', ErrorMessage = NULL, ChunkCount = 0 WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", sourceId);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>The source is searchable. A note (kept in ErrorMessage) says if something in it was left out.</summary>
    public void MarkSourceReady(string sourceId, int chunkCount, string? note = null)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE KnowledgeSources SET Status = 'Ready', ChunkCount = @chunkCount, ErrorMessage = @note WHERE Id = @id;";
        command.Parameters.AddWithValue("@chunkCount", chunkCount);
        command.Parameters.AddWithValue("@note", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("@id", sourceId);
        command.ExecuteNonQuery();
    }

    public void MarkSourceFailed(string sourceId, string errorMessage)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE KnowledgeSources SET Status = 'Failed', ErrorMessage = @error WHERE Id = @id;";
        command.Parameters.AddWithValue("@error", errorMessage);
        command.Parameters.AddWithValue("@id", sourceId);
        command.ExecuteNonQuery();
    }

    public List<KnowledgeSource> ListSources(string knowledgeBaseId)
    {
        var results = new List<KnowledgeSource>();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, KnowledgeBaseId, SourceType, Reference, DisplayName, Status, ErrorMessage, ChunkCount, AddedAt, PictureText, SummaryNote
            FROM KnowledgeSources WHERE KnowledgeBaseId = @kbId ORDER BY AddedAt ASC;
            """;
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new KnowledgeSource
            {
                Id = reader.GetString(0),
                KnowledgeBaseId = reader.GetString(1),
                SourceType = reader.GetString(2),
                Reference = reader.IsDBNull(3) ? "" : reader.GetString(3),
                DisplayName = reader.GetString(4),
                Status = reader.GetString(5),
                ErrorMessage = reader.IsDBNull(6) ? "" : reader.GetString(6),
                ChunkCount = reader.GetInt32(7),
                AddedAt = DateTimeHelpers.ParseUtc(reader.GetString(8)),
                PictureText = reader.IsDBNull(9) ? "" : reader.GetString(9),
                SummaryNote = reader.IsDBNull(10) ? "" : reader.GetString(10),
            });
        }
        return results;
    }

    /// <summary>One source by id, or null.</summary>
    public KnowledgeSource? GetSource(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT KnowledgeBaseId FROM KnowledgeSources WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", sourceId);
        return command.ExecuteScalar() is string kbId ? ListSources(kbId).FirstOrDefault(s => s.Id == sourceId) : null;
    }

    // --- Documents: what checking a folder compares, and their summaries --------------------------------------------

    /// <summary>Notes a document of a source and the hash of its file. A changed hash drops its old summary.</summary>
    public void RecordDocument(string sourceId, string label, string fingerprint)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO KnowledgeDocuments (SourceId, Label, Fingerprint) VALUES (@sourceId, @label, @fingerprint)
            ON CONFLICT(SourceId, Label) DO UPDATE SET Fingerprint = excluded.Fingerprint,
                Summary = CASE WHEN KnowledgeDocuments.Fingerprint = excluded.Fingerprint THEN KnowledgeDocuments.Summary END;
            """;
        command.Parameters.AddWithValue("@sourceId", sourceId);
        command.Parameters.AddWithValue("@label", label);
        command.Parameters.AddWithValue("@fingerprint", fingerprint);
        command.ExecuteNonQuery();
    }

    /// <summary>Every document of a source. Sources from before documents were recorded are worked out from their chunks.</summary>
    public List<KnowledgeDocument> ListDocuments(string sourceId)
    {
        var known = new SortedDictionary<string, KnowledgeDocument>(StringComparer.Ordinal);
        using var connection = database.OpenConnection();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Label, Fingerprint, Summary FROM KnowledgeDocuments WHERE SourceId = @id;";
            command.Parameters.AddWithValue("@id", sourceId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                known[reader.GetString(0)] = new KnowledgeDocument
                {
                    Label = reader.GetString(0),
                    Fingerprint = reader.GetString(1),
                    Summary = reader.IsDBNull(2) ? null : reader.GetString(2),
                };
            }
        }
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT DISTINCT Label FROM KnowledgeChunks WHERE SourceId = @id AND ChunkIndex >= 0;";
            command.Parameters.AddWithValue("@id", sourceId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var label = reader.GetString(0);
                if (!known.ContainsKey(label)) known[label] = new KnowledgeDocument { Label = label };
            }
        }
        return [.. known.Values];
    }

    /// <summary>A document's text put back together from its chunks, at most maxWords words, and whether it was cut short.</summary>
    public (string Text, bool Cut) DocumentText(string sourceId, string label, int maxWords)
    {
        var words = new List<string>();
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Content FROM KnowledgeChunks WHERE SourceId = @id AND Label = @label AND ChunkIndex >= 0 ORDER BY ChunkIndex;";
        command.Parameters.AddWithValue("@id", sourceId);
        command.Parameters.AddWithValue("@label", label);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            words.AddRange(reader.GetString(0).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (words.Count > maxWords) return (string.Join(' ', words.Take(maxWords)), true);
        }
        return (string.Join(' ', words), false);
    }

    /// <summary>Keeps a document's summary, and stores searchable (the summary with its document's name) as its chunk (ChunkIndex -1).</summary>
    public void SetSummary(string knowledgeBaseId, string sourceId, string label, string summary, string searchable, float[] embedding)
    {
        using (var connection = database.OpenConnection())
        {
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM KnowledgeChunks WHERE SourceId = @id AND Label = @label AND ChunkIndex = -1;";
                command.Parameters.AddWithValue("@id", sourceId);
                command.Parameters.AddWithValue("@label", label);
                command.ExecuteNonQuery();
            }
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO KnowledgeDocuments (SourceId, Label, Summary) VALUES (@id, @label, @summary)
                    ON CONFLICT(SourceId, Label) DO UPDATE SET Summary = excluded.Summary;
                    """;
                command.Parameters.AddWithValue("@id", sourceId);
                command.Parameters.AddWithValue("@label", label);
                command.Parameters.AddWithValue("@summary", summary);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        SaveChunk(knowledgeBaseId, sourceId, -1, searchable, embedding, label);
    }

    public void SetSummaryNote(string sourceId, string? note)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE KnowledgeSources SET SummaryNote = @note WHERE Id = @id;";
        command.Parameters.AddWithValue("@note", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("@id", sourceId);
        command.ExecuteNonQuery();
    }

    /// <summary>Forgets one document of a source: its chunks, its summary and its record.</summary>
    public void RemoveDocument(string sourceId, string label)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var table in new[] { "KnowledgeChunks", "KnowledgeDocuments" })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {table} WHERE SourceId = @id AND Label = @label;";
            command.Parameters.AddWithValue("@id", sourceId);
            command.Parameters.AddWithValue("@label", label);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public int NextChunkIndex(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(ChunkIndex), -1) + 1 FROM KnowledgeChunks WHERE SourceId = @id;";
        command.Parameters.AddWithValue("@id", sourceId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>How many chunks of its documents a source has (summaries not counted).</summary>
    public int CountChunks(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM KnowledgeChunks WHERE SourceId = @id AND ChunkIndex >= 0;";
        command.Parameters.AddWithValue("@id", sourceId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>Deletes a source and its chunks - wrapped in a transaction so a failure can't leave chunks orphaned from a half-deleted source.</summary>
    public void DeleteSource(string sourceId)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        foreach (var table in new[] { "KnowledgeChunks", "KnowledgeDocuments" })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {table} WHERE SourceId = @id;";
            command.Parameters.AddWithValue("@id", sourceId);
            command.ExecuteNonQuery();
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM KnowledgeSources WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", sourceId);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Stores one chunk. label says which file of a folder it came from ("" for any other source).</summary>
    public void SaveChunk(string knowledgeBaseId, string sourceId, int chunkIndex, string content, float[] embedding, string label = "")
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO KnowledgeChunks (Id, KnowledgeBaseId, SourceId, ChunkIndex, Content, Embedding, CreatedAt, Label)
            VALUES (@id, @kbId, @sourceId, @chunkIndex, @content, @embedding, @createdAt, @label);
            """;
        command.Parameters.AddWithValue("@label", label);
        command.Parameters.AddWithValue("@id", Guid.NewGuid().ToString());
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        command.Parameters.AddWithValue("@sourceId", sourceId);
        command.Parameters.AddWithValue("@chunkIndex", chunkIndex);
        command.Parameters.AddWithValue("@content", content);
        command.Parameters.AddWithValue("@embedding", VectorMath.ToBytes(embedding));
        command.Parameters.AddWithValue("@createdAt", DateTime.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
    }

    /// <summary>Every chunk in one knowledge base ranked by cosine similarity to queryEmbedding, highest first - callers decide how many to use and what similarity counts as "relevant enough" (see KnowledgeService).</summary>
    public List<(string Content, double Similarity)> SearchSimilar(string knowledgeBaseId, float[] queryEmbedding)
    {
        var results = new List<(string, double)>();

        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Content, Embedding FROM KnowledgeChunks WHERE KnowledgeBaseId = @kbId;";
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var content = reader.GetString(0);
            var embeddingBytes = (byte[])reader[1];
            // A chunk whose vector has a different size was made by a different embedding model: comparing it would
            // be meaningless (or read past the end), so it is left out.
            if (embeddingBytes.Length != queryEmbedding.Length * sizeof(float)) continue;
            var similarity = VectorMath.CosineSimilarity(queryEmbedding, VectorMath.FromBytes(embeddingBytes));
            results.Add((content, similarity));
        }

        return results.OrderByDescending(r => r.Item2).ToList();
    }

    /// <summary>Like SearchSimilar, but each passage also carries the name of the source it came from (for a job that quotes its reference documents).</summary>
    public List<(string Content, string Source, double Similarity)> SearchSimilarWithSource(string knowledgeBaseId, float[] queryEmbedding)
    {
        var results = new List<(string, string, double)>();

        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT c.Content, c.Embedding, s.DisplayName FROM KnowledgeChunks c " +
            "JOIN KnowledgeSources s ON s.Id = c.SourceId WHERE c.KnowledgeBaseId = @kbId;";
        command.Parameters.AddWithValue("@kbId", knowledgeBaseId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var embeddingBytes = (byte[])reader[1];
            if (embeddingBytes.Length != queryEmbedding.Length * sizeof(float)) continue; // another embedding model's vector
            var similarity = VectorMath.CosineSimilarity(queryEmbedding, VectorMath.FromBytes(embeddingBytes));
            results.Add((reader.GetString(0), reader.GetString(2), similarity));
        }

        return results.OrderByDescending(r => r.Item3).ToList();
    }
}
