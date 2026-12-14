using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using CitraiaAvalonia.Configuration;
using CitraiaAvalonia.Modules.Exa;

namespace CitraiaAvalonia.Modules.ContextDev;

public class ContextHighlights
{
    [JsonPropertyName("highlights")]
    public List<string?>? Passages { get; set; }
}

public class ContextSearchResultItem
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }
    [JsonPropertyName("url")]
    public string? Url { get; set; }
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    [JsonPropertyName("highlights")]
    public ContextHighlights? Highlights { get; set; }
}

internal class ContextSearchResponse
{
    [JsonPropertyName("results")]
    public List<ContextSearchResultItem>? Results { get; set; }
}

internal class ContextMarkdown
{
    [JsonPropertyName("data")]
    public string? Data { get; set; }
    [JsonPropertyName("message")]
    public string? Message { get; set; }
    [JsonPropertyName("error_code")]
    public string? ErrorCode { get; set; }
}

internal class ContextScrapeResponse
{
    [JsonPropertyName("markdown")]
    public ContextMarkdown? Markdown { get; set; }
}

/// <summary>
/// Talks to Context.dev's web search and web scrape APIs. Search results carry the passages of each page that match
/// the query; a scraped page comes back as Markdown, with its JavaScript already run.
/// </summary>
public class ContextClient
{
    private const string BaseUrl = "https://api.context.dev/v1";
    private const int ResultCount = 5;

    // How much of each page may come back with a search result, as for Exa.
    private const int PassageCharacters = 2000;

    // A page read before may be handed back from the service's cache if it is no older than this. Its own default is
    // three days, too old for listings and schedules.
    private const int MaxAgeMilliseconds = 60 * 60 * 1000;

    // The tool's timeRange in Context.dev's words.
    private static readonly Dictionary<string, string> Freshness = new(StringComparer.OrdinalIgnoreCase)
    {
        ["day"] = "last_24_hours",
        ["week"] = "last_week",
        ["month"] = "last_month",
        ["year"] = "last_year",
    };

    // The service opens the pages while the request waits, so it is given longer than a plain API call.
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(90) };
    private readonly WebSearchSettings _webSearchSettings;

    public ContextClient(AppSettings settings)
    {
        _webSearchSettings = settings.WebSearch;
    }

    public async Task<string> SearchAsync(string query, string? timeRange, CancellationToken cancellationToken)
    {
        var (words, sites) = ExaClient.SplitSites(query);
        var body = new Dictionary<string, object>
        {
            ["query"] = words,
            ["numResults"] = ResultCount,
            ["highlightsOptions"] = new { enabled = true, maxCharacters = PassageCharacters },
        };
        if (sites.Count > 0) body["includeDomains"] = sites.Select(s => s.Split('/')[0]).ToList(); // domains, not paths
        if (timeRange is not null && Freshness.TryGetValue(timeRange, out var freshness)) body["freshness"] = freshness;

        using var response = await SendAsync("/web/search", body, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ContextSearchResponse>(cancellationToken: cancellationToken);
        return result?.Results is { Count: > 0 } results ? Format(results) : $"No results for '{query}'.";
    }

    public async Task<string> ReadPageAsync(string url, CancellationToken cancellationToken)
    {
        var body = new
        {
            url,
            formats = new { markdown = true },
            markdownParams = new { includeLinks = false }, // the direct reader gives no link addresses either
            maxAgeMs = MaxAgeMilliseconds,
        };

        using var response = await SendAsync("/web/scrape", body, cancellationToken);
        var page = (await response.Content.ReadFromJsonAsync<ContextScrapeResponse>(cancellationToken: cancellationToken))?.Markdown;
        if (string.IsNullOrWhiteSpace(page?.Data))
        {
            throw new InvalidOperationException($"Context.dev could not read '{url}': {page?.Message ?? page?.ErrorCode ?? "it returned no text"}");
        }

        return page.Data.Trim();
    }

    private async Task<HttpResponseMessage> SendAsync(string path, object body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_webSearchSettings.ContextApiKey))
        {
            throw new InvalidOperationException("Context.dev needs an API key: add it in Settings > Web search.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _webSearchSettings.ContextApiKey.Trim());

        var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Context.dev returned {(int)response.StatusCode}: {errorBody}");
        }

        return response;
    }

    private static string Format(List<ContextSearchResultItem> results)
    {
        var blocks = results.Select((item, index) =>
        {
            var title = Collapse(item.Title);
            var lines = new List<string> { $"{index + 1}. {(title.Length > 0 ? title : "(no title)")}", $"   {item.Url}" };

            var passages = (item.Highlights?.Passages ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
            if (passages.Count > 0) lines.Add(string.Join("\n...\n", passages));
            else if (Collapse(item.Description) is { Length: > 0 } description) lines.Add($"   {description}"); // the page could not be read in time

            return string.Join("\n", lines);
        });

        return string.Join("\n\n", blocks);
    }

    private static string Collapse(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
