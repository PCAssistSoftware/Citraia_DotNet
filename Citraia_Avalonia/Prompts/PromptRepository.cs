using System.Text.RegularExpressions;
using CitraiaAvalonia.Data;
using CitraiaAvalonia.Services;
using Microsoft.Data.Sqlite;

namespace CitraiaAvalonia.Prompts;

/// <summary>One saved prompt: a name (also its slash word), a short description, the text, and whether it is sent at once.</summary>
public sealed class SavedPrompt
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Body { get; set; } = "";
    public bool SendNow { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>A prompt that cannot be saved. The message is fit to show the user.</summary>
public sealed class PromptException(string message) : Exception(message);

/// <summary>
/// Saved prompts (reusable messages, shared by every chat) in SQLite. The name is unique without regard to case, and is
/// what is typed after a slash, so it may not be one of the app's own commands.
/// </summary>
public sealed partial class PromptRepository(AppDatabase database)
{
    private const string StartersFlag = "saved-prompt-starters-added";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,31}$")]
    private static partial Regex NamePattern();

    /// <summary>The name without a leading slash or spaces, or a <see cref="PromptException"/> if it cannot be used.</summary>
    public static string CleanName(string? name)
    {
        var clean = (name ?? "").Trim().TrimStart('/').Trim();
        if (!NamePattern().IsMatch(clean))
            throw new PromptException("A name starts with a letter and uses only letters, numbers, - and _ (up to 32 characters).");
        if (SlashCommands.All.Any(c => string.Equals(c.Name, clean, StringComparison.OrdinalIgnoreCase)))
            throw new PromptException($"/{clean} is one of the app's own commands. Choose another name.");
        return clean;
    }

    private const string Columns = "Id, Name, Description, Body, SendNow, CreatedAt";

    private static SavedPrompt Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Name = reader.GetString(1),
        Description = reader.GetString(2),
        Body = reader.GetString(3),
        SendNow = reader.GetInt32(4) != 0,
        CreatedAt = DateTimeHelpers.ParseUtc(reader.GetString(5)),
    };

    public List<SavedPrompt> ListAll()
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM SavedPrompts ORDER BY Name COLLATE NOCASE;";
        using var reader = command.ExecuteReader();
        var prompts = new List<SavedPrompt>();
        while (reader.Read()) prompts.Add(Read(reader));
        return prompts;
    }

    public SavedPrompt? Find(string name)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM SavedPrompts WHERE Name = @name;";
        command.Parameters.AddWithValue("@name", name.Trim().TrimStart('/'));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public SavedPrompt Add(string name, string body, string description = "", bool sendNow = false, DateTime? createdAt = null)
    {
        var clean = CleanName(name);
        body = body.Trim();
        if (body.Length == 0) throw new PromptException("A prompt needs some text.");
        var id = Guid.NewGuid().ToString();
        try
        {
            using var connection = database.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SavedPrompts (Id, Name, Description, Body, SendNow, CreatedAt)
                VALUES (@id, @name, @description, @body, @sendNow, @createdAt);
                """;
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@name", clean);
            command.Parameters.AddWithValue("@description", description.Trim());
            command.Parameters.AddWithValue("@body", body);
            command.Parameters.AddWithValue("@sendNow", sendNow ? 1 : 0);
            command.Parameters.AddWithValue("@createdAt", (createdAt?.ToUniversalTime() ?? DateTime.UtcNow).ToString("o"));
            command.ExecuteNonQuery();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new PromptException($"A prompt named /{clean} already exists.");
        }
        return new SavedPrompt { Id = id, Name = clean, Description = description.Trim(), Body = body, SendNow = sendNow, CreatedAt = DateTime.UtcNow };
    }

    public void Update(string id, string name, string body, string description = "", bool sendNow = false)
    {
        var clean = CleanName(name);
        body = body.Trim();
        if (body.Length == 0) throw new PromptException("A prompt needs some text.");
        try
        {
            using var connection = database.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE SavedPrompts SET Name = @name, Description = @description, Body = @body, SendNow = @sendNow WHERE Id = @id;";
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@name", clean);
            command.Parameters.AddWithValue("@description", description.Trim());
            command.Parameters.AddWithValue("@body", body);
            command.Parameters.AddWithValue("@sendNow", sendNow ? 1 : 0);
            if (command.ExecuteNonQuery() == 0) throw new PromptException("That prompt no longer exists.");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new PromptException($"A prompt named /{clean} already exists.");
        }
    }

    public void Delete(string id)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM SavedPrompts WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Adds each starter prompt whose name is free (the button that brings back deleted ones). Returns how many.</summary>
    public int AddStarters()
    {
        var added = 0;
        foreach (var starter in StarterPrompts.All)
        {
            if (Find(starter.Name) is not null) continue;
            Add(starter.Name, starter.Body, starter.Description);
            added++;
        }
        return added;
    }

    /// <summary>Puts the starters in the first time only, so a prompt the user deletes stays deleted.</summary>
    public int SeedStartersOnce()
    {
        using (var connection = database.OpenConnection())
        {
            using var check = connection.CreateCommand();
            check.CommandText = "SELECT 1 FROM AppFlags WHERE Name = @name;";
            check.Parameters.AddWithValue("@name", StartersFlag);
            if (check.ExecuteScalar() is not null) return 0;
            using var mark = connection.CreateCommand();
            mark.CommandText = "INSERT INTO AppFlags (Name) VALUES (@name);";
            mark.Parameters.AddWithValue("@name", StartersFlag);
            mark.ExecuteNonQuery();
        }
        return AddStarters();
    }
}
