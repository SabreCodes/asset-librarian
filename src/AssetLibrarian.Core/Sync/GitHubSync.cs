using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AssetLibrarian.Core.Sync;

public sealed record SyncResult(bool Changed, int Uploaded, int Total, string? CommitUrl);

/// <summary>The token's account (null when it didn't work), the problem in plain English, and its expiry state.</summary>
public sealed record TokenStatus(string? Login, string? Problem, TokenHealth Health, DateTimeOffset? Expires);

/// <summary>
/// Pushes the catalogue files to one branch of a GitHub repo with the REST "Git data" API, so no git install is
/// needed. Only changed files are uploaded. The branch only ever holds the catalogue (CSV/Markdown), no assets.
/// Needs a fine-grained token with "Contents: Read and write" on that one repo.
/// </summary>
public sealed class GitHubSync
{
    private readonly HttpClient _http;
    private readonly string _owner, _repo, _branch;

    public GitHubSync(string owner, string repo, string branch, string token, HttpMessageHandler? handler = null)
    {
        _owner = owner; _repo = repo; _branch = branch;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AssetLibrarian", "0.1"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.Timeout = TimeSpan.FromMinutes(5);
    }

    private string R(string path) => $"repos/{_owner}/{_repo}/{path}";

    /// <summary>The GitHub account the token belongs to, or null with the problem when GitHub rejects it.</summary>
    public async Task<(string? Login, string? Problem)> WhoAmIAsync(CancellationToken ct = default)
    {
        var t = await CheckTokenAsync(ct);
        return (t.Login, t.Problem);
    }

    /// <summary>
    /// Asks GitHub who the token belongs to and reads its expiry date from the reply (see <see cref="TokenExpiry"/>).
    /// Throws only when GitHub can't be reached.
    /// </summary>
    public async Task<TokenStatus> CheckTokenAsync(CancellationToken ct = default)
    {
        var resp = await _http.GetAsync("user", ct);
        if (resp.IsSuccessStatusCode)
        {
            var login = (await resp.Content.ReadFromJsonAsync<JsonObject>(ct))?["login"]?.GetValue<string>();
            var expires = TokenExpiry.FromResponse(resp);
            return new TokenStatus(login, null, expires != null ? TokenHealth.Expires : TokenHealth.NoExpiry, expires);
        }
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            return new TokenStatus(null, "GitHub rejected the token (expired, revoked or mistyped).", TokenHealth.Rejected, null);
        return new TokenStatus(null, $"GitHub said {(int)resp.StatusCode} {resp.ReasonPhrase}.", TokenHealth.Unknown, null);
    }

    /// <summary>Checks the token can see the repo. Returns null when OK, else a plain-English problem.</summary>
    public async Task<string?> CheckAsync(CancellationToken ct = default)
    {
        var resp = await _http.GetAsync($"repos/{_owner}/{_repo}", ct);
        if (resp.IsSuccessStatusCode)
        {
            var repo = await resp.Content.ReadFromJsonAsync<JsonObject>(ct);
            var push = repo?["permissions"]?["push"]?.GetValue<bool>();
            return push == false ? "The token can read the repo but can't write to it. Give it Contents: Read and write." : null;
        }
        return resp.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => "GitHub rejected the token (expired, revoked or mistyped).",
            System.Net.HttpStatusCode.NotFound => $"Can't see {_owner}/{_repo}. Check the name, and that the token has access to that repo.",
            _ => $"GitHub said {(int)resp.StatusCode} {resp.ReasonPhrase}.",
        };
    }

    /// <summary>
    /// Makes the branch hold <paramref name="files"/>. With <paramref name="folders"/> (e.g. "libraries/Main/"), only those
    /// folders (and the files given) are replaced and everything else on the branch is kept, so several libraries and projects can share one
    /// branch. A new branch starts with no history of its own (it never carries the repo's main code).
    /// </summary>
    public async Task<SyncResult> PushAsync(Dictionary<string, string> files, string message, IProgress<string>? progress = null, CancellationToken ct = default, IReadOnlyCollection<string>? folders = null)
    {
        try { return await PushCoreAsync(files, message, progress, ct, folders); }
        catch (EmptyRepoException)
        {
            // A brand-new repo with no commits can't take Git data yet: give it a first README, then try again.
            await SeedEmptyRepoAsync(ct);
            return await PushCoreAsync(files, message, progress, ct, folders);
        }
    }

    private sealed class EmptyRepoException : Exception { }

    private async Task SeedEmptyRepoAsync(CancellationToken ct)
    {
        var text = "# Asset catalogue\n\nWritten by Asset Librarian. The catalogue is on the `" + _branch + "` branch.\n";
        var resp = await _http.PutAsync(R("contents/README.md"), JsonContent.Create(new JsonObject
        {
            ["message"] = "Start the asset catalogue repo",
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
        }), ct);
        await EnsureOk(resp, ct);
    }

    /// <summary>Creates a private repo in your account for the catalogue. Returns null when done, else the problem.</summary>
    public async Task<string?> CreateRepoAsync(CancellationToken ct = default)
    {
        var resp = await _http.PostAsync("user/repos", JsonContent.Create(new JsonObject
        {
            ["name"] = _repo, ["private"] = true, ["auto_init"] = true,
            ["description"] = "Asset catalogue written by Asset Librarian (lists of assets, never the files)",
        }), ct);
        if (resp.IsSuccessStatusCode) return null;
        return resp.StatusCode switch
        {
            System.Net.HttpStatusCode.UnprocessableEntity => $"GitHub says {_repo} can't be made: it probably exists already. If it's yours, just use it.",
            System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound =>
                "Your token isn't allowed to create repositories. Make the repo on github.com instead (+ > New repository > Private), then add it to the token.",
            System.Net.HttpStatusCode.Unauthorized => "GitHub rejected the token (expired, revoked or mistyped).",
            _ => $"GitHub said {(int)resp.StatusCode} {resp.ReasonPhrase}.",
        };
    }

    private async Task<SyncResult> PushCoreAsync(Dictionary<string, string> files, string message, IProgress<string>? progress, CancellationToken ct, IReadOnlyCollection<string>? folders)
    {
        // Current state of the branch.
        string? parent = null;
        var existing = new Dictionary<string, string>();
        var refResp = await _http.GetAsync(R($"git/ref/heads/{_branch}"), ct);
        if (refResp.IsSuccessStatusCode)
        {
            var refJson = await refResp.Content.ReadFromJsonAsync<JsonObject>(ct);
            parent = refJson!["object"]!["sha"]!.GetValue<string>();
            var commit = await GetJson(R($"git/commits/{parent}"), ct);
            var treeSha = commit["tree"]!["sha"]!.GetValue<string>();
            var tree = await GetJson(R($"git/trees/{treeSha}?recursive=1"), ct);
            foreach (var e in tree["tree"]!.AsArray())
                if (e!["type"]!.GetValue<string>() == "blob") existing[e["path"]!.GetValue<string>()] = e["sha"]!.GetValue<string>();
        }
        else if (refResp.StatusCode == System.Net.HttpStatusCode.Conflict)
            throw new EmptyRepoException(); // "Git Repository is empty"
        else if (refResp.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            throw new HttpRequestException($"Couldn't read branch {_branch}: {(int)refResp.StatusCode} {await refResp.Content.ReadAsStringAsync(ct)}", null, refResp.StatusCode);
        }

        // Outside the folder: kept as it is (other libraries and projects on the same branch).
        var treeEntries = new JsonArray();
        bool Mine(string path) => folders == null || folders.Any(f => path.StartsWith(f, StringComparison.Ordinal)) || files.ContainsKey(path);
        foreach (var (path, sha0) in existing.Where(e => !Mine(e.Key)))
            treeEntries.Add(new JsonObject { ["path"] = path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = sha0 });
        var mine = existing.Where(e => Mine(e.Key)).ToDictionary(e => e.Key, e => e.Value);

        // Upload changed files only.
        int uploaded = 0, i = 0;
        bool changed = mine.Count != files.Count || mine.Keys.Except(files.Keys).Any();
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes(content);
            var sha = GitBlobSha(bytes);
            if (!existing.TryGetValue(path, out var oldSha) || oldSha != sha)
            {
                progress?.Report($"Uploading {path} ({++i})");
                var blob = await PostJson(R("git/blobs"), new JsonObject { ["content"] = Convert.ToBase64String(bytes), ["encoding"] = "base64" }, ct);
                sha = blob["sha"]!.GetValue<string>();
                uploaded++;
                changed = true;
            }
            treeEntries.Add(new JsonObject { ["path"] = path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = sha });
        }
        if (!changed) return new SyncResult(false, 0, files.Count, null);

        progress?.Report("Creating commit");
        var newTree = await PostJson(R("git/trees"), new JsonObject { ["tree"] = treeEntries }, ct);
        var commitBody = new JsonObject
        {
            ["message"] = message,
            ["tree"] = newTree["sha"]!.GetValue<string>(),
            ["parents"] = parent == null ? new JsonArray() : new JsonArray(parent),
        };
        var newCommit = await PostJson(R("git/commits"), commitBody, ct);
        var newSha = newCommit["sha"]!.GetValue<string>();

        if (parent == null)
            await PostJson(R("git/refs"), new JsonObject { ["ref"] = $"refs/heads/{_branch}", ["sha"] = newSha }, ct);
        else
        {
            var resp = await _http.PatchAsync(R($"git/refs/heads/{_branch}"), JsonContent.Create(new JsonObject { ["sha"] = newSha, ["force"] = false }), ct);
            await EnsureOk(resp, ct);
        }
        return new SyncResult(true, uploaded, files.Count, $"https://github.com/{_owner}/{_repo}/tree/{_branch}");
    }

    /// <summary>Git's blob id: SHA-1 of "blob &lt;size&gt;\0" + content. Lets us skip unchanged files without downloading them.</summary>
    public static string GitBlobSha(byte[] content)
    {
        var header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha.AppendData(header);
        sha.AppendData(content);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private async Task<JsonObject> GetJson(string url, CancellationToken ct)
    {
        var resp = await _http.GetAsync(url, ct);
        await EnsureOk(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
    }

    private async Task<JsonObject> PostJson(string url, JsonObject body, CancellationToken ct)
    {
        var resp = await _http.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        await EnsureOk(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
    }

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.Conflict && body.Contains("empty", StringComparison.OrdinalIgnoreCase))
            throw new EmptyRepoException(); // PushAsync gives the repo a first README and tries again
        // The status code goes with it so callers can tell an expired token (401) from other problems.
        throw new HttpRequestException($"GitHub: {(int)resp.StatusCode} {resp.ReasonPhrase}: {body}", null, resp.StatusCode);
    }
}
