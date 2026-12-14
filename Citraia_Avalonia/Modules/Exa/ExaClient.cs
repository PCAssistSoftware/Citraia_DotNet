using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CitraiaAvalonia.Configuration;

namespace CitraiaAvalonia.Modules.Exa;

public class ExaSearchResultItem
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }
    [JsonPropertyName("url")]
    public string? Url { get; set; }
    [JsonPropertyName("publishedDate")]
    public string? PublishedDate { get; set; }
    [JsonPropertyName("highlights")]
    public List<string?>? Highlights { get; set; }
}

internal class ExaSearchResponse
{
    [JsonPropertyName("results")]
    public List<ExaSearchResultItem>? Results { get; set; }
}

/// <summary>
/// Talks to Exa's Search API. Each result comes back with the page's published date and the passages of it that
/// match the query. Exa is used for searching only: pages are read directly, as with SearXNG.
/// </summary>
public partial class ExaClient
{
    private const string SearchUrl = "https://api.exa.ai/search";
    private const int ResultCount = 5;

    // How much of each page Exa may send back with a result. Enough to show a date in its context without one
    // search filling a small model's memory.
    private const int PassageCharacters = 2000;

    private readonly HttpClient _httpClient = new();
    private readonly WebSearchSettings _webSearchSettings;

    public ExaClient(AppSettings settings)
    {
        _webSearchSettings = settings.WebSearch;
    }

    public async Task<string> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_webSearchSettings.ExaApiKey))
        {
            throw new InvalidOperationException("Exa needs an API key: add it in Settings > Web search.");
        }

        var (words, sites) = SplitSites(query);
        var body = new Dictionary<string, object>
        {
            ["query"] = words,
            ["numResults"] = ResultCount,
            ["contents"] = new { highlights = new { maxCharacters = PassageCharacters } },
        };
        if (sites.Count > 0) body["includeDomains"] = sites;

        using var request = new HttpRequestMessage(HttpMethod.Post, SearchUrl) { Content = JsonContent.Create(body) };
        request.Headers.Add("x-api-key", _webSearchSettings.ExaApiKey.Trim());

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Exa returned {(int)response.StatusCode}: {errorBody}");
        }

        var result = await response.Content.ReadFromJsonAsync<ExaSearchResponse>(cancellationToken: cancellationToken);
        return result?.Results is { Count: > 0 } results ? Format(results) : $"No results for '{query}'.";
    }

    // "site:example.com" written into a query. Exa and Context.dev do not read it as an operator: they take the sites
    // as a list of their own, so they are moved there and the tool works the same way whichever service answers.
    [GeneratedRegex(@"(?<!\S)site:(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex SiteOperator();

    internal static (string Words, List<string> Sites) SplitSites(string query)
    {
        var sites = SiteOperator().Matches(query)
            .Select(m => Regex.Replace(m.Groups[1].Value, "^https?://", "", RegexOptions.IgnoreCase).TrimEnd('/'))
            .ToList();
        var words = string.Join(' ', SiteOperator().Replace(query, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // a query that was nothing but "site:..." still needs words to search for
        return (words.Length > 0 ? words : query, sites);
    }

    private static string Format(List<ExaSearchResultItem> results)
    {
        var blocks = results.Select((item, index) =>
        {
            var title = string.Join(' ', (item.Title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var lines = new List<string> { $"{index + 1}. {(title.Length > 0 ? title : "(no title)")}", $"   {item.Url}" };
            if (item.PublishedDate is { Length: >= 10 } published) lines.Add($"   Published: {published[..10]}");

            // Line breaks inside a passage are kept: listings and schedules are read line by line.
            var passages = (item.Highlights ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
            if (passages.Count > 0) lines.Add(string.Join("\n...\n", passages));
            return string.Join("\n", lines);
        });

        return string.Join("\n\n", blocks);
    }
}
