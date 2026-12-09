using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

public static class AiProviders
{
    /// <summary>Any service that speaks the OpenAI chat-completions format: OpenAI, OpenRouter, Groq, Mistral,
    /// and local ones such as Ollama and LM Studio.</summary>
    public const string OpenAiCompatible = "openai-compatible";
    /// <summary>Anthropic's Messages API.</summary>
    public const string Anthropic = "anthropic";

    public const string AnthropicUrl = "https://api.anthropic.com/v1/messages";
    /// <summary>The Messages API version header (docs: platform.claude.com/docs/en/api/versioning, checked 2026-12).</summary>
    public const string AnthropicVersion = "2026-10-21";
}

/// <summary>The user's own AI service. The app ships with none set up and never uses one the user didn't enter.</summary>
public sealed record AiServiceSettings(string Provider, string Endpoint, string Model, string? ApiKey)
{
    public string Url => Provider == AiProviders.Anthropic
        ? (Endpoint.Length > 0 ? Endpoint : AiProviders.AnthropicUrl)
        : Endpoint.TrimEnd('/').EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? Endpoint.TrimEnd('/') : Endpoint.TrimEnd('/') + "/chat/completions";

    /// <summary>Why it can't be used yet, or null when it's ready.</summary>
    public string? Problem =>
        Model.Length == 0 ? "Enter the model name your service uses."
        : Provider == AiProviders.OpenAiCompatible && Endpoint.Length == 0 ? "Enter your service's address (its base URL, usually ending in /v1)."
        : Provider == AiProviders.Anthropic && string.IsNullOrEmpty(ApiKey) ? "Enter your API key."
        : !Uri.TryCreate(Url, UriKind.Absolute, out var u) || (u.Scheme != "https" && !u.IsLoopback) ? "The address must start with https:// (or be on this PC, e.g. http://localhost:11434/v1)."
        : null;
}

/// <summary>
/// Asks the user's AI service for tags. Only text goes out: each file's path inside the library, its pack name and
/// its type. Never the files themselves, and never the full path on the PC.
/// </summary>
public sealed class SmartTagAi
{
    public const int BatchSize = 80;
    private readonly AiServiceSettings _s;
    private readonly HttpClient _http;

    public SmartTagAi(AiServiceSettings settings, HttpMessageHandler? handler = null)
    {
        _s = settings;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(2);
    }

    public static int Requests(int files) => (files + BatchSize - 1) / BatchSize;

    /// <summary>Tags for each asset. <paramref name="vocabulary"/> is the tags already used, so the service reuses them.</summary>
    public async Task<List<SmartTagSuggestion>> SuggestAsync(IReadOnlyList<AssetRecord> assets, Func<AssetRecord, string> packName,
        IEnumerable<string> vocabulary, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var vocab = vocabulary.Where(t => !t.StartsWith("Author/") && !t.StartsWith("Vendor/")).Distinct(StringComparer.OrdinalIgnoreCase).Take(150).ToList();
        var result = new List<SmartTagSuggestion>();
        for (int i = 0; i < assets.Count; i += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = assets.Skip(i).Take(BatchSize).ToList();
            progress?.Report($"Asking your AI service: {Math.Min(i + BatchSize, assets.Count):N0} of {assets.Count:N0} files");
            var reply = await AskAsync(BuildPrompt(batch, packName, vocab), 4000, ct);
            foreach (var (index, tags) in ParseReply(reply))
                if (index >= 1 && index <= batch.Count)
                    foreach (var t in tags) result.Add(new SmartTagSuggestion(batch[index - 1], t, "your AI service"));
        }
        return result;
    }

    /// <summary>A tiny request to check the address, model and key. Returns null when it worked.</summary>
    public async Task<string?> TestAsync(CancellationToken ct = default)
    {
        if (_s.Problem is { } p) return p;
        try { var r = await AskAsync("Reply with the single word OK.", 10, ct); return r.Length > 0 ? null : "The service answered, but with no text."; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException) { return ex.Message; }
    }

    internal static string BuildPrompt(IReadOnlyList<AssetRecord> batch, Func<AssetRecord, string> packName, IReadOnlyCollection<string> vocab)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You tag files in a game asset library so they're easy to search. Tags are short and use \"Broad/Specific\" form, " +
                      "e.g. Vehicle/Car, Nature/Tree, Prop/Furniture, Character/Animal, Building/Part, Sound/Impact, Effect, UI/Icon.");
        if (vocab.Count > 0) sb.AppendLine("Reuse these existing tags where they fit: " + string.Join(", ", vocab) + ".");
        sb.AppendLine("Give each file 1 to 3 tags for what it is. Only use what its name, folder or pack clearly shows; give [] when unsure. " +
                      "Don't add author, vendor or licence tags.");
        sb.AppendLine("Reply with JSON only, mapping each number to its tags, like {\"1\": [\"Prop/Barrel\"], \"2\": []}.");
        sb.AppendLine();
        for (int i = 0; i < batch.Count; i++)
        {
            var a = batch[i];
            sb.AppendLine($"{i + 1}. pack \"{packName(a)}\" | {a.InnerPath ?? a.Path} | {a.Kind}");
        }
        return sb.ToString();
    }

    /// <summary>Reads {"1": ["Tag", ...], ...} out of the reply, ignoring any text around the JSON and unusable tags.</summary>
    internal static List<(int Index, List<string> Tags)> ParseReply(string reply)
    {
        var list = new List<(int, List<string>)>();
        int start = reply.IndexOf('{'), end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return list;
        JsonNode? root;
        try { root = JsonNode.Parse(reply[start..(end + 1)]); }
        catch (JsonException) { return list; }
        if (root is not JsonObject obj) return list;
        foreach (var (key, value) in obj)
        {
            if (!int.TryParse(key.Trim().TrimEnd('.'), out var n) || value is not JsonArray arr) continue;
            var tags = arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                .Where(s => s != null && s.Length is > 1 and <= 60 && Regex.IsMatch(s, @"^[\p{L}\p{N} &'/\-]+$"))
                .Select(s => Tags.Normalise(s!)).Where(s => s.Length > 0 && !s.StartsWith("Author/") && !s.StartsWith("Vendor/"))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
            if (tags.Count > 0) list.Add((n, tags));
        }
        return list;
    }

    private async Task<string> AskAsync(string prompt, int maxTokens, CancellationToken ct)
    {
        if (_s.Problem is { } p) throw new InvalidOperationException(p);
        using var req = new HttpRequestMessage(HttpMethod.Post, _s.Url);
        JsonObject body;
        if (_s.Provider == AiProviders.Anthropic)
        {
            req.Headers.Add("x-api-key", _s.ApiKey);
            req.Headers.Add("anthropic-version", AiProviders.AnthropicVersion);
            body = new JsonObject
            {
                ["model"] = _s.Model, ["max_tokens"] = maxTokens,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
            };
        }
        else
        {
            if (!string.IsNullOrEmpty(_s.ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _s.ApiKey);
            body = new JsonObject
            {
                ["model"] = _s.Model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
            };
        }
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"The AI service said {(int)res.StatusCode} {res.ReasonPhrase}: {Shorten(ErrorMessage(text) ?? text)}");
        var json = JsonNode.Parse(text);
        string? reply = _s.Provider == AiProviders.Anthropic
            ? string.Concat((json?["content"] as JsonArray ?? new()).Where(b => (string?)b?["type"] == "text").Select(b => (string?)b?["text"]))
            : (string?)json?["choices"]?[0]?["message"]?["content"];
        return reply ?? "";
    }

    private static string? ErrorMessage(string body)
    {
        try { var j = JsonNode.Parse(body); return (string?)j?["error"]?["message"] ?? (string?)j?["error"]; }
        catch { return null; }
    }

    private static string Shorten(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
