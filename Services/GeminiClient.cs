using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RapLeadAgent.Services;

public sealed class GroundedSearchResponse
{
    public string Text { get; set; } = string.Empty;
    public List<string> WebSearchQueries { get; set; } = new();
    public List<GroundedSource> Sources { get; set; } = new();
}

public sealed class GroundedSource
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public sealed class GeminiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly HttpClient _http;
    private readonly HttpClient _redirectHttp;

    public GeminiClient()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(120)
        };

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false
        };
        _redirectHttp = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(6)
        };
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(
        string apiKey,
        string model,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (false, "Gemini API key is empty.");
        }

        var trimmedKey = apiKey.Trim();
        var sanitizedModel = string.IsNullOrWhiteSpace(model) ? "gemini-3.5-flash-lite" : model.Trim();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(18));

        List<GeminiModelOption> availableModels;
        try
        {
            availableModels = await ListAvailableModelsAsync(trimmedKey, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return (false, "Connection to generativelanguage.googleapis.com timed out after 18s. Check internet/firewall/proxy access.");
        }
        catch (Exception ex)
        {
            return (false, $"API key check failed: {ex.Message}");
        }

        var suggested = availableModels
            .Where(m => m.Id.Contains("flash", StringComparison.OrdinalIgnoreCase) ||
                        m.Id.Contains("pro", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Id)
            .Take(8)
            .ToList();
        var suggestedText = suggested.Count > 0 ? string.Join(", ", suggested) : "none returned";

        if (availableModels.Count > 0 &&
            !availableModels.Any(m => m.Id.Equals(sanitizedModel, StringComparison.OrdinalIgnoreCase)) &&
            !sanitizedModel.EndsWith("-latest", StringComparison.OrdinalIgnoreCase))
        {
            return (false,
                $"API key is valid ({availableModels.Count} models enabled), but '{sanitizedModel}' is not available on this key/tier. Try clicking 'Load Live Models' or select one of: {suggestedText}");
        }

        try
        {
            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = "Reply with OK" } }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.0,
                    maxOutputTokens = 256
                }
            };

            using var doc = await PostGenerateContentAsync(
                trimmedKey, sanitizedModel, payload, timeoutCts.Token, maxAttempts: 1);
            var text = ExtractText(doc.RootElement);
            return string.IsNullOrWhiteSpace(text)
                ? (true, $"Connected to {sanitizedModel} (API key valid; {availableModels.Count} models available).")
                : (true, $"Connected to {sanitizedModel}! Response: {text.Trim()}");
        }
        catch (OperationCanceledException)
        {
            return (false, $"API key is valid, but '{sanitizedModel}' timed out after 18s. Try 'gemini-2.5-flash' or click 'Load Live Models'.");
        }
        catch (Exception ex)
        {
            return (false,
                $"API key is valid ({availableModels.Count} models enabled), but '{sanitizedModel}' failed: {ex.Message}. Available models include: {suggestedText}");
        }
    }

    public async Task<List<GeminiModelOption>> ListAvailableModelsAsync(
        string apiKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new List<GeminiModelOption>();
        }

        var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(apiKey.Trim())}";
        using var resp = await _http.GetAsync(endpoint, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Failed to list models ({(int)resp.StatusCode}): {Truncate(body, 400)}");
        }

        using var doc = JsonDocument.Parse(body);
        var models = new List<GeminiModelOption>();
        if (!doc.RootElement.TryGetProperty("models", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return models;
        }

        foreach (var item in arr.EnumerateArray())
        {
            var rawName = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var id = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? rawName[7..] : rawName;
            if (!id.Contains("gemini", StringComparison.OrdinalIgnoreCase)) continue;

            var supportsGenerate = false;
            if (item.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in methods.EnumerateArray())
                {
                    if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                    {
                        supportsGenerate = true;
                        break;
                    }
                }
            }

            if (!supportsGenerate) continue;

            var displayName = item.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? id : id;
            var description = item.TryGetProperty("description", out var desc) ? desc.GetString() ?? string.Empty : string.Empty;
            models.Add(new GeminiModelOption(id, displayName, description));
        }

        return models;
    }

    public async Task<GroundedSearchResponse> ResearchWithGoogleSearchAsync(
        string apiKey,
        string model,
        string systemInstruction,
        string prompt,
        double temperature = 0.1,
        CancellationToken ct = default)
    {
        var payload = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = systemInstruction } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = prompt } }
                }
            },
            tools = new object[]
            {
                new { google_search = new { } }
            },
            generationConfig = new
            {
                temperature
            }
        };

        using var doc = await PostGenerateContentAsync(apiKey, model, payload, ct);
        var result = new GroundedSearchResponse
        {
            Text = ExtractText(doc.RootElement)
        };

        if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var first = candidates[0];
            if (first.TryGetProperty("groundingMetadata", out var gm))
            {
                if (gm.TryGetProperty("webSearchQueries", out var queries) &&
                    queries.ValueKind == JsonValueKind.Array)
                {
                    foreach (var q in queries.EnumerateArray())
                    {
                        var qText = q.GetString();
                        if (!string.IsNullOrWhiteSpace(qText))
                        {
                            result.WebSearchQueries.Add(qText);
                        }
                    }
                }

                if (gm.TryGetProperty("groundingChunks", out var chunks) &&
                    chunks.ValueKind == JsonValueKind.Array)
                {
                    var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var chunk in chunks.EnumerateArray())
                    {
                        if (!chunk.TryGetProperty("web", out var web)) continue;
                        var uri = web.TryGetProperty("uri", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                        var title = web.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                        if (string.IsNullOrWhiteSpace(uri)) continue;

                        var resolved = await ResolveRedirectUrlAsync(uri, ct);
                        if (seenUrls.Add(resolved))
                        {
                            result.Sources.Add(new GroundedSource
                            {
                                Title = title,
                                Url = resolved
                            });
                        }
                    }
                }
            }
        }

        return result;
    }

    public async Task<T> ExtractStructuredJsonAsync<T>(
        string apiKey,
        string model,
        string systemInstruction,
        string prompt,
        double temperature = 0.0,
        CancellationToken ct = default)
    {
        var payload = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = systemInstruction } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                temperature,
                responseMimeType = "application/json"
            }
        };

        using var doc = await PostGenerateContentAsync(apiKey, model, payload, ct);
        var rawText = ExtractText(doc.RootElement);
        return DeserializeFlexibleJson<T>(rawText);
    }

    public static T DeserializeFlexibleJson<T>(string rawText)
    {
        var cleaned = CleanJsonFence(rawText);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            throw new InvalidOperationException("Gemini returned an empty JSON response.");
        }

        using var jsonDoc = JsonDocument.Parse(cleaned);
        var root = jsonDoc.RootElement;

        // Some Lite models wrap a single object response in a 1-element JSON array: [{...}]
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
        {
            var first = root[0];
            if (first.ValueKind == JsonValueKind.Object)
            {
                // If target DTO has a "candidates" property and Gemini returned a bare array of candidates
                if (typeof(T).GetProperty("Candidates") is not null)
                {
                    var wrapped = $"{{\"candidates\": {root.GetRawText()}}}";
                    var wrappedParsed = JsonSerializer.Deserialize<T>(wrapped, JsonOptions);
                    if (wrappedParsed is not null) return wrappedParsed;
                }

                var unwrappedParsed = JsonSerializer.Deserialize<T>(first.GetRawText(), JsonOptions);
                if (unwrappedParsed is not null) return unwrappedParsed;
            }
        }

        var parsed = JsonSerializer.Deserialize<T>(cleaned, JsonOptions);
        if (parsed is null)
        {
            throw new InvalidOperationException("Gemini returned null when parsing structured JSON.");
        }

        return parsed;
    }

    public async Task<string> GenerateTextAsync(
        string apiKey,
        string model,
        string systemInstruction,
        string prompt,
        double temperature = 0.2,
        CancellationToken ct = default)
    {
        var payload = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = systemInstruction } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                temperature
            }
        };

        using var doc = await PostGenerateContentAsync(apiKey, model, payload, ct);
        return ExtractText(doc.RootElement);
    }

    private async Task<JsonDocument> PostGenerateContentAsync(
        string apiKey,
        string model,
        object payload,
        CancellationToken ct,
        int maxAttempts = 3)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "Gemini API key is not configured. Add it in Settings or .env (GEMINI_API_KEY).");
        }

        var sanitizedModel = string.IsNullOrWhiteSpace(model) ? "gemini-3.5-flash-lite" : model.Trim();
        var endpoint =
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(sanitizedModel)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
        var jsonBody = JsonSerializer.Serialize(payload, JsonOptions);

        maxAttempts = Math.Max(1, maxAttempts);
        Exception? lastException = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                };

                using var resp = await _http.SendAsync(req, ct);
                var respBody = await resp.Content.ReadAsStringAsync(ct);

                if (resp.IsSuccessStatusCode)
                {
                    return JsonDocument.Parse(respBody);
                }

                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var isZeroQuota = respBody.Contains("limit: 0", StringComparison.OrdinalIgnoreCase) ||
                                      respBody.Contains("billing", StringComparison.OrdinalIgnoreCase) &&
                                      !respBody.Contains("retryDelay", StringComparison.OrdinalIgnoreCase);

                    if (isZeroQuota || attempt >= maxAttempts)
                    {
                        throw new GeminiQuotaException(
                            $"Gemini API quota/rate limit (429): {Truncate(respBody, 600)}",
                            isZeroQuota);
                    }

                    var waitSeconds = ExtractRetryDelaySeconds(respBody) ?? Math.Pow(2, attempt + 1);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 2, 25)), ct);
                    continue;
                }

                if ((int)resp.StatusCode >= 500 && attempt < maxAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
                    continue;
                }

                if (resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    throw new GeminiQuotaException(
                        $"Gemini API forbidden (403): {Truncate(respBody, 600)}",
                        isZeroQuota: true);
                }

                throw new InvalidOperationException(
                    $"Gemini API error ({(int)resp.StatusCode} {resp.ReasonPhrase}): {Truncate(respBody, 600)}");
            }
            catch (GeminiQuotaException)
            {
                throw;
            }
            catch (HttpRequestException ex) when (attempt < maxAttempts)
            {
                lastException = ex;
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested && attempt < maxAttempts)
            {
                lastException = ex;
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }
        }

        throw lastException ?? new InvalidOperationException("Gemini API request failed.");
    }

    private static double? ExtractRetryDelaySeconds(string respBody)
    {
        var idx = respBody.IndexOf("\"retryDelay\"", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var colon = respBody.IndexOf(':', idx);
        if (colon < 0) return null;
        var slice = respBody[(colon + 1)..Math.Min(respBody.Length, colon + 25)];
        var digits = new string(slice.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ' ' || c == '"').ToArray())
            .Trim(' ', '"');
        return double.TryParse(digits, out var secs) ? secs : null;
    }

    private async Task<string> ResolveRedirectUrlAsync(string url, CancellationToken ct)
    {
        if (!url.Contains("grounding-api-redirect", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await _redirectHttp.SendAsync(req, ct);
            if (resp.Headers.Location is not null)
            {
                return resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location.ToString()
                    : new Uri(new Uri(url), resp.Headers.Location).ToString();
            }
        }
        catch
        {
            // Keep original URL if redirect lookup fails or is blocked
        }

        return url;
    }

    private static string ExtractText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var first = candidates[0];
        if (first.TryGetProperty("content", out var content) &&
            content.TryGetProperty("parts", out var parts) &&
            parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var t))
                {
                    var piece = t.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        sb.Append(piece);
                    }
                }
            }
        }

        return sb.ToString();
    }

    public static string CleanJsonFence(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[7..];
        }
        else if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            trimmed = trimmed[3..];
        }

        if (trimmed.EndsWith("```", StringComparison.Ordinal))
        {
            trimmed = trimmed[..^3];
        }

        trimmed = trimmed.Trim();

        // Extract outermost JSON object or array if surrounding prose exists
        var firstObj = trimmed.IndexOf('{');
        var firstArr = trimmed.IndexOf('[');
        int start = -1;
        char closeChar = '}';

        if (firstObj >= 0 && (firstArr < 0 || firstObj < firstArr))
        {
            start = firstObj;
            closeChar = '}';
        }
        else if (firstArr >= 0)
        {
            start = firstArr;
            closeChar = ']';
        }

        if (start >= 0)
        {
            var end = trimmed.LastIndexOf(closeChar);
            if (end > start)
            {
                return trimmed[start..(end + 1)];
            }
        }

        return trimmed;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";
}

public sealed record GeminiModelOption(string Id, string DisplayName, string Description);

public sealed class GeminiQuotaException : InvalidOperationException
{
    public bool IsZeroQuota { get; }

    public GeminiQuotaException(string message, bool isZeroQuota = false)
        : base(message)
    {
        IsZeroQuota = isZeroQuota;
    }
}
