using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RapLeadAgent.Services;

public sealed class PublicSearchResult
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Snippet { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
}

public sealed class WebsiteSnapshot
{
    public string BaseUrl { get; set; } = string.Empty;
    public bool Reachable { get; set; }
    public string StatusNote { get; set; } = string.Empty;
    public List<string> FetchedUrls { get; set; } = new();
    public List<string> DiscoveredEmails { get; set; } = new();
    public List<string> DiscoveredPhones { get; set; } = new();
    public List<string> DiscoveredLinkedInUrls { get; set; } = new();
    public string CombinedText { get; set; } = string.Empty;
}

public sealed partial class WebResearchService
{
    private static readonly string[] RelevantPathKeywords =
    {
        "about", "service", "capabilit", "project", "portfolio",
        "career", "job", "hiring", "contact", "team", "leadership",
        "detailing", "steel", "structural", "engineering", "fabrication"
    };

    private static readonly string[] DisallowedDomains =
    {
        "linkedin.com", "facebook.com", "instagram.com", "twitter.com", "x.com"
    };

    private readonly HttpClient _http;

    public WebResearchService()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.All
        };

        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "RAPTechnologies-LeadResearchAgent/1.0 (+public-business-research)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
    }

    public async Task<WebsiteSnapshot> InspectOfficialWebsiteAsync(
        string? rawUrl,
        int maxSubpages = 4,
        CancellationToken ct = default)
    {
        var snapshot = new WebsiteSnapshot();

        if (!TryNormalizeWebsiteUri(rawUrl, out var rootUri))
        {
            snapshot.StatusNote = "Invalid or missing website URL.";
            return snapshot;
        }

        snapshot.BaseUrl = rootUri.GetLeftPart(UriPartial.Authority);

        if (IsDisallowedDirectFetchHost(rootUri.Host))
        {
            snapshot.StatusNote = $"Skipped direct fetch for {rootUri.Host} (respecting platform access restrictions).";
            return snapshot;
        }

        var textBuilder = new StringBuilder();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var homePage = await FetchPageAsync(rootUri, ct);
        if (!homePage.Ok)
        {
            snapshot.StatusNote = homePage.StatusNote;
            return snapshot;
        }

        snapshot.Reachable = true;
        visited.Add(homePage.FinalUri.ToString());
        snapshot.FetchedUrls.Add(homePage.FinalUri.ToString());
        AppendPageContent(snapshot, textBuilder, homePage.FinalUri.ToString(), homePage.Html);

        // Discover relevant internal subpages (about, services, careers, contact, projects) in parallel
        var candidateSubpages = ExtractRelevantInternalLinks(homePage.FinalUri, homePage.Html)
            .Where(u => !visited.Contains(u.ToString()))
            .Take(maxSubpages)
            .ToList();

        if (candidateSubpages.Count > 0)
        {
            var subResults = await Task.WhenAll(
                candidateSubpages.Select(subUri => FetchPageAsync(subUri, ct)));

            foreach (var subPage in subResults)
            {
                if (!subPage.Ok) continue;
                if (!visited.Add(subPage.FinalUri.ToString())) continue;

                snapshot.FetchedUrls.Add(subPage.FinalUri.ToString());
                AppendPageContent(snapshot, textBuilder, subPage.FinalUri.ToString(), subPage.Html);
            }
        }

        snapshot.CombinedText = Truncate(textBuilder.ToString(), 18000);
        snapshot.StatusNote = $"Verified {snapshot.FetchedUrls.Count} page(s) on {rootUri.Host}.";
        return snapshot;
    }

    public async Task<List<PublicSearchResult>> SearchPublicWebAsync(
        string query,
        int maxResults = 8,
        string? country = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new List<PublicSearchResult>();
        }

        try
        {
            var kl = MapDuckDuckGoRegion(country);
            var klParam = string.IsNullOrEmpty(kl) ? string.Empty : $"&kl={kl}";
            var ddgUrl = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query.Trim())}{klParam}";
            using var resp = await _http.GetAsync(ddgUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new List<PublicSearchResult>();
            }

            var html = await resp.Content.ReadAsStringAsync(ct);
            if (html.Contains("anomaly-modal", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("bots use DuckDuckGo", StringComparison.OrdinalIgnoreCase))
            {
                return new List<PublicSearchResult>();
            }

            return ParseDuckDuckGoHtml(html, query, maxResults);
        }
        catch
        {
            return new List<PublicSearchResult>();
        }
    }

    public async Task<List<PublicSearchResult>> SearchMultipleQueriesAsync(
        IEnumerable<string> queries,
        int perQuery = 6,
        string? country = null,
        CancellationToken ct = default)
    {
        var all = new List<PublicSearchResult>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in queries.Where(q => !string.IsNullOrWhiteSpace(q)))
        {
            if (ct.IsCancellationRequested) break;
            var batch = await SearchPublicWebAsync(q, perQuery, country, ct);
            foreach (var item in batch)
            {
                if (seenUrls.Add(item.Url))
                {
                    all.Add(item);
                }
            }
            await Task.Delay(550, ct);
        }

        return all;
    }

    private static string MapDuckDuckGoRegion(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return string.Empty;
        return country.Trim().ToLowerInvariant() switch
        {
            "united states" or "usa" or "us" or "america" => "us-en",
            "india" => "in-en",
            "sweden" or "sweeden" => "se-sv",
            "united kingdom" or "uk" or "great britain" => "uk-en",
            "canada" => "ca-en",
            "australia" => "au-en",
            "germany" => "de-de",
            "united arab emirates" or "uae" => "xa-ar",
            "singapore" => "sg-en",
            "france" => "fr-fr",
            "norway" => "no-no",
            "denmark" => "dk-da",
            "finland" => "fi-fi",
            "netherlands" => "nl-nl",
            "saudi arabia" => "sa-ar",
            _ => string.Empty
        };
    }

    public static List<PublicSearchResult> ParseDuckDuckGoHtml(string html, string query, int maxResults = 10)
    {
        var results = new List<PublicSearchResult>();
        if (string.IsNullOrWhiteSpace(html)) return results;

        var links = DdgResultAnchorRegex().Matches(html);
        var snippets = DdgSnippetRegex().Matches(html);

        for (int i = 0; i < links.Count; i++)
        {
            var rawHref = WebUtility.HtmlDecode(links[i].Groups[1].Value).Trim();
            var rawTitle = WebUtility.HtmlDecode(HtmlTagRegex().Replace(links[i].Groups[2].Value, " ")).Trim();
            rawTitle = MultiWhitespaceRegex().Replace(rawTitle, " ");

            var resolvedUrl = UnwrapDuckDuckGoRedirect(rawHref);
            if (string.IsNullOrWhiteSpace(resolvedUrl) ||
                !resolvedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                IsNoiseSearchUrl(resolvedUrl))
            {
                continue;
            }

            var snippet = i < snippets.Count
                ? MultiWhitespaceRegex().Replace(
                    WebUtility.HtmlDecode(HtmlTagRegex().Replace(snippets[i].Groups[1].Value, " ")), " ").Trim()
                : string.Empty;

            results.Add(new PublicSearchResult
            {
                Title = rawTitle,
                Url = resolvedUrl,
                Snippet = snippet,
                Query = query
            });

            if (results.Count >= maxResults) break;
        }

        return results;
    }

    private static string UnwrapDuckDuckGoRedirect(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out var uri) &&
            uri.Host.Contains("duckduckgo.com", StringComparison.OrdinalIgnoreCase))
        {
            var q = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in q)
            {
                if (part.StartsWith("uddg=", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part[5..]);
                }
            }
        }

        return href;
    }

    private static bool IsNoiseSearchUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var linkUri)) return false;
        var host = linkUri.Host.ToLowerInvariant();
        return host.Contains("youtube.com") || host.Contains("youtu.be") ||
               host.Contains("wikipedia.org") || host.Contains("facebook.com") ||
               host.Contains("instagram.com") || host.Contains("twitter.com") ||
               host.Contains("x.com") || host.Contains("pinterest.com") ||
               host.Contains("reddit.com") || host.Contains("duckduckgo.com");
    }

    public static List<PublicSearchResult> ParseBingRssItems(string xml, string query, int maxResults = 10)
    {
        var results = new List<PublicSearchResult>();
        if (string.IsNullOrWhiteSpace(xml)) return results;

        try
        {
            var doc = XDocument.Parse(xml);
            var items = doc.Descendants("item");
            foreach (var item in items)
            {
                var title = WebUtility.HtmlDecode(item.Element("title")?.Value ?? string.Empty).Trim();
                var link = (item.Element("link")?.Value ?? string.Empty).Trim();
                var desc = WebUtility.HtmlDecode(item.Element("description")?.Value ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(link) || !link.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Uri.TryCreate(link, UriKind.Absolute, out var linkUri))
                {
                    var host = linkUri.Host.ToLowerInvariant();
                    if (host.Contains("youtube.com") || host.Contains("youtu.be") ||
                        host.Contains("wikipedia.org") || host.Contains("facebook.com") ||
                        host.Contains("instagram.com") || host.Contains("twitter.com") ||
                        host.Contains("x.com") || host.Contains("pinterest.com") ||
                        host.Contains("reddit.com"))
                    {
                        continue;
                    }
                }

                results.Add(new PublicSearchResult
                {
                    Title = title,
                    Url = link,
                    Snippet = HtmlTagRegex().Replace(desc, " ").Trim(),
                    Query = query
                });

                if (results.Count >= maxResults) break;
            }
        }
        catch
        {
            // Ignore malformed RSS XML
        }

        return results;
    }

    public static bool TryNormalizeWebsiteUri(string? rawUrl, out Uri uri)
    {
        uri = default!;
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            rawUrl.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static string ExtractPlainTextFromHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        var titleMatch = TitleRegex().Match(html);
        var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : string.Empty;

        var stripped = ScriptStyleRegex().Replace(html, " ");
        stripped = HtmlTagRegex().Replace(stripped, " ");
        stripped = WebUtility.HtmlDecode(stripped);
        stripped = MultiWhitespaceRegex().Replace(stripped, " ").Trim();

        return string.IsNullOrWhiteSpace(title)
            ? stripped
            : $"[Page Title: {title}] {stripped}";
    }

    public static List<string> ExtractPublicEmails(string html, string plainText)
    {
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in MailtoRegex().Matches(html))
        {
            AddIfValidEmail(results, m.Groups[1].Value);
        }

        foreach (Match m in EmailRegex().Matches(plainText))
        {
            AddIfValidEmail(results, m.Value);
        }

        return results.Take(10).ToList();
    }

    public static List<string> ExtractUsPhoneNumbers(string html, string plainText) =>
        ExtractPublicPhoneNumbers(html, plainText);

    public static List<string> ExtractPublicPhoneNumbers(string html, string plainText)
    {
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in TelRegex().Matches(html))
        {
            var val = Uri.UnescapeDataString(m.Groups[1].Value).Trim();
            if (val.Count(char.IsDigit) is >= 8 and <= 16)
            {
                results.Add(val);
            }
        }

        foreach (Match m in InternationalPhoneRegex().Matches(plainText))
        {
            var val = m.Value.Trim();
            if (val.Count(char.IsDigit) is >= 9 and <= 15)
            {
                results.Add(val);
            }
        }

        return results.Take(8).ToList();
    }

    private static void AddIfValidEmail(HashSet<string> set, string raw)
    {
        var email = raw.Trim().TrimEnd('.', ',', ';', ')');
        if (string.IsNullOrWhiteSpace(email) || email.Length > 100) return;

        var lower = email.ToLowerInvariant();
        if (lower.EndsWith(".png") || lower.EndsWith(".jpg") || lower.EndsWith(".jpeg") ||
            lower.EndsWith(".svg") || lower.EndsWith(".webp") || lower.EndsWith(".css") ||
            lower.EndsWith(".js") || lower.Contains("example.com") || lower.Contains("sentry.io") ||
            lower.Contains("wixpress.com"))
        {
            return;
        }

        set.Add(email);
    }

    private async Task<(bool Ok, Uri FinalUri, string Html, string StatusNote)> FetchPageAsync(
        Uri uri,
        CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, uri, string.Empty,
                    $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) on {uri.Host}");
            }

            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Contains("text", StringComparison.OrdinalIgnoreCase))
            {
                return (false, uri, string.Empty, $"Unsupported content type: {mediaType}");
            }

            var html = await resp.Content.ReadAsStringAsync(ct);
            if (html.Length > 600_000)
            {
                html = html[..600_000];
            }

            // Detect common CAPTCHA / challenge pages without attempting any bypass
            if (html.Contains("cf-turnstile", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("Just a moment...", StringComparison.OrdinalIgnoreCase) &&
                html.Contains("cloudflare", StringComparison.OrdinalIgnoreCase))
            {
                return (false, uri, string.Empty, $"Access gated by anti-bot challenge on {uri.Host}; skipped.");
            }

            var finalUri = resp.RequestMessage?.RequestUri ?? uri;
            return (true, finalUri, html, "OK");
        }
        catch (Exception ex)
        {
            return (false, uri, string.Empty, $"Failed to fetch {uri.Host}: {ex.Message}");
        }
    }

    private static void AppendPageContent(
        WebsiteSnapshot snapshot,
        StringBuilder textBuilder,
        string url,
        string html)
    {
        var plain = ExtractPlainTextFromHtml(html);

        foreach (var email in ExtractPublicEmails(html, plain))
        {
            if (!snapshot.DiscoveredEmails.Contains(email, StringComparer.OrdinalIgnoreCase))
            {
                snapshot.DiscoveredEmails.Add(email);
            }
        }

        foreach (var phone in ExtractUsPhoneNumbers(html, plain))
        {
            if (!snapshot.DiscoveredPhones.Contains(phone, StringComparer.OrdinalIgnoreCase))
            {
                snapshot.DiscoveredPhones.Add(phone);
            }
        }

        foreach (Match m in LinkedInHrefRegex().Matches(html))
        {
            var li = m.Groups[1].Value.Trim();
            if (!snapshot.DiscoveredLinkedInUrls.Contains(li, StringComparer.OrdinalIgnoreCase))
            {
                snapshot.DiscoveredLinkedInUrls.Add(li);
            }
        }

        textBuilder.AppendLine($"--- SOURCE PAGE: {url} ---");
        textBuilder.AppendLine(Truncate(plain, 4500));
        textBuilder.AppendLine();
    }

    private static List<Uri> ExtractRelevantInternalLinks(Uri baseUri, string html)
    {
        var scored = new List<(Uri Uri, int Priority)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in AnchorHrefRegex().Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            if (string.IsNullOrWhiteSpace(href) ||
                href.StartsWith('#') ||
                href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!Uri.TryCreate(baseUri, href, out var resolved)) continue;
            if (!resolved.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase)) continue;

            // Strip fragment
            var clean = new UriBuilder(resolved) { Fragment = string.Empty }.Uri;
            if (!seen.Add(clean.ToString())) continue;

            var pathLower = clean.AbsolutePath.ToLowerInvariant();
            if (pathLower.EndsWith(".pdf") || pathLower.EndsWith(".png") || pathLower.EndsWith(".jpg"))
            {
                continue;
            }

            int priority = 0;
            for (int i = 0; i < RelevantPathKeywords.Length; i++)
            {
                if (pathLower.Contains(RelevantPathKeywords[i]))
                {
                    priority += 10;
                }
            }

            if (pathLower.Contains("contact")) priority += 8;
            if (pathLower.Contains("about")) priority += 7;
            if (pathLower.Contains("service") || pathLower.Contains("capabilit")) priority += 9;
            if (pathLower.Contains("career") || pathLower.Contains("job")) priority += 8;
            if (pathLower.Contains("team") || pathLower.Contains("leader")) priority += 7;

            if (priority > 0)
            {
                scored.Add((clean, priority));
            }
        }

        return scored
            .OrderByDescending(x => x.Priority)
            .Select(x => x.Uri)
            .ToList();
    }

    private static bool IsDisallowedDirectFetchHost(string host) =>
        DisallowedDomains.Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                                   host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max];

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<(script|style|noscript|svg)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();

    [GeneratedRegex(@"mailto:([a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,})", RegexOptions.IgnoreCase)]
    private static partial Regex MailtoRegex();

    [GeneratedRegex(@"\b[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"tel:([+\d\(\)\-\s\.]{7,25})", RegexOptions.IgnoreCase)]
    private static partial Regex TelRegex();

    [GeneratedRegex(@"(?:\+\d{1,3}[\s.\-]?)?(?:\(\d{2,4}\)|\d{2,4})[\s.\-]\d{3,4}[\s.\-]\d{3,4}(?:[\s.\-]\d{2,4})?")]
    private static partial Regex InternationalPhoneRegex();

    [GeneratedRegex(@"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex AnchorHrefRegex();

    [GeneratedRegex(@"href\s*=\s*[""'](https?://(?:www\.)?linkedin\.com/[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex LinkedInHrefRegex();

    [GeneratedRegex(@"<a[^>]*class=[""'][^""']*result__a[^""']*[""'][^>]*href=[""']([^""']+)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DdgResultAnchorRegex();

    [GeneratedRegex(@"class=[""'][^""']*result__snippet[^""']*[""'][^>]*>(.*?)</(?:a|div|span)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DdgSnippetRegex();
}
