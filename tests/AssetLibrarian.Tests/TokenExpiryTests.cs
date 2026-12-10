using System.Net;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.Tests;

public class TokenExpiryTests
{
    /// <summary>Answers every request with one fixed reply, and remembers what was asked.</summary>
    private sealed class OneReply(HttpStatusCode code, string? expiryHeader, DateTimeOffset? date = null) : HttpMessageHandler
    {
        public readonly List<string> Paths = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Paths.Add(req.RequestUri!.AbsolutePath);
            var resp = new HttpResponseMessage(code) { Content = new StringContent(code == HttpStatusCode.OK ? "{\"login\":\"me\"}" : "{\"message\":\"Bad credentials\"}") };
            if (expiryHeader != null) resp.Headers.TryAddWithoutValidation(TokenExpiry.Header, expiryHeader);
            resp.Headers.Date = date ?? DateTimeOffset.UtcNow;
            return Task.FromResult(resp);
        }
    }

    [Theory]
    [InlineData("2026-12-01 10:00:00 UTC", "2026-12-01T10:00:00+00:00")]   // classic tokens
    [InlineData("2026-12-01 10:00:00 +0100", "2026-12-01T09:00:00+00:00")] // fine-grained tokens
    [InlineData("2026-12-01 10:00:00 -0800", "2026-12-01T18:00:00+00:00")]
    [InlineData("2026-12-01 10:00:00 +01:00", "2026-12-01T09:00:00+00:00")]
    [InlineData("2026-12-01T10:00:00Z", "2026-12-01T10:00:00+00:00")]
    public void Reads_both_header_formats(string header, string expectedUtc)
    {
        var d = TokenExpiry.Parse(header);
        Assert.NotNull(d);
        Assert.Equal(DateTimeOffset.Parse(expectedUtc), d!.Value.ToUniversalTime());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    public void Unreadable_header_gives_no_date(string? header) => Assert.Null(TokenExpiry.Parse(header));

    [Fact]
    public async Task Working_token_with_expiry_reports_the_date()
    {
        var status = await new GitHubSync("", "", "b", "t", new OneReply(HttpStatusCode.OK, "2099-03-04 05:06:07 UTC")).CheckTokenAsync();
        Assert.Equal("me", status.Login);
        Assert.Null(status.Problem);
        Assert.Equal(TokenHealth.Expires, status.Health);
        Assert.Equal(new DateTimeOffset(2099, 3, 4, 5, 6, 7, TimeSpan.Zero), status.Expires);
    }

    [Fact]
    public async Task Working_token_without_header_never_expires()
    {
        var status = await new GitHubSync("", "", "b", "t", new OneReply(HttpStatusCode.OK, null)).CheckTokenAsync();
        Assert.Equal(TokenHealth.NoExpiry, status.Health);
        Assert.Null(status.Expires);
    }

    [Fact]
    public async Task Header_saying_now_on_a_working_token_is_ignored()
    {
        // Reported for fine-grained tokens in 2025 (google/go-github#3708): the header held the request time.
        var now = new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero);
        var reply = new OneReply(HttpStatusCode.OK, now.ToString("yyyy-MM-dd HH:mm:ss") + " +0000", now);
        var status = await new GitHubSync("", "", "b", "t", reply).CheckTokenAsync();
        Assert.Equal(TokenHealth.NoExpiry, status.Health);
        Assert.Null(status.Expires);
    }

    [Fact]
    public async Task Rejected_token_is_reported_as_rejected()
    {
        var status = await new GitHubSync("", "", "b", "t", new OneReply(HttpStatusCode.Unauthorized, null)).CheckTokenAsync();
        Assert.Equal(TokenHealth.Rejected, status.Health);
        Assert.Null(status.Login);
        Assert.Contains("expired", status.Problem);
    }

    [Fact]
    public async Task Upload_with_rejected_token_throws_with_401_status()
    {
        var sync = new GitHubSync("me", "cat", "catalogue", "t", new OneReply(HttpStatusCode.Unauthorized, null));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => sync.PushAsync(new() { ["a.md"] = "x" }, "m"));
        Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
    }

    [Fact]
    public void Warns_a_week_ahead_and_when_expired_or_rejected()
    {
        var now = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        Assert.False(TokenExpiry.NeedsAttention(TokenHealth.Expires, now.AddDays(30), now));
        Assert.True(TokenExpiry.NeedsAttention(TokenHealth.Expires, now.AddDays(6), now));
        Assert.True(TokenExpiry.NeedsAttention(TokenHealth.Expires, now.AddDays(-1), now));
        Assert.True(TokenExpiry.NeedsAttention(TokenHealth.Rejected, null, now));
        Assert.False(TokenExpiry.NeedsAttention(TokenHealth.NoExpiry, null, now));
        Assert.False(TokenExpiry.NeedsAttention(TokenHealth.Unknown, null, now));
        Assert.True(TokenExpiry.HasExpired(TokenHealth.Expires, now.AddMinutes(-1), now));
        Assert.False(TokenExpiry.HasExpired(TokenHealth.Expires, now.AddDays(3), now));
    }

    [Fact]
    public void Describe_says_days_left_and_expired()
    {
        var now = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        Assert.Contains("30 days left", TokenExpiry.Describe(TokenHealth.Expires, now.AddDays(30).AddHours(1), now));
        Assert.Contains("soon", TokenExpiry.Describe(TokenHealth.Expires, now.AddDays(3).AddHours(1), now));
        Assert.StartsWith("Expired", TokenExpiry.Describe(TokenHealth.Expires, now.AddDays(-2), now));
        Assert.Contains("rejected", TokenExpiry.Describe(TokenHealth.Rejected, null, now));
        Assert.Contains("doesn't expire", TokenExpiry.Describe(TokenHealth.NoExpiry, null, now));
        Assert.Contains("not checked", TokenExpiry.Describe(TokenHealth.Unknown, null, now));
    }

    [Fact]
    public void New_token_forgets_the_old_tokens_expiry_and_offline_keeps_it()
    {
        var s = new AppSettings();
        s.SetToken("old");
        var date = DateTimeOffset.UtcNow.AddDays(3);
        s.RecordTokenStatus(TokenHealth.Expires, date);
        s.GitHubTokenWarnedOn = "2026-12-10";
        s.RecordTokenStatus(TokenHealth.Unknown, null); // offline: nothing changes
        Assert.Equal(TokenHealth.Expires, s.GitHubTokenHealth);
        Assert.Equal(date, s.GitHubTokenExpires);
        s.RecordTokenStatus(TokenHealth.Rejected, null); // keeps the date it ran out
        Assert.Equal(TokenHealth.Rejected, s.GitHubTokenHealth);
        Assert.Equal(date, s.GitHubTokenExpires);

        s.SetToken("new");
        Assert.Equal(TokenHealth.Unknown, s.GitHubTokenHealth);
        Assert.Null(s.GitHubTokenExpires);
        Assert.Null(s.GitHubTokenWarnedOn);
    }

    [Fact]
    public void Settings_file_keeps_the_expiry_but_never_the_plain_token()
    {
        var file = Path.Combine(Path.GetTempPath(), "al-token-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new AppSettings();
            s.SetToken("github_pat_SECRET123");
            s.RecordTokenStatus(TokenHealth.Expires, new DateTimeOffset(2099, 1, 2, 3, 4, 5, TimeSpan.Zero));
            s.Save(file);
            var json = File.ReadAllText(file);
            Assert.DoesNotContain("github_pat_SECRET123", json);
            Assert.Contains("\"Expires\"", json); // health is stored as readable text
            var back = AppSettings.Load(file);
            Assert.Equal(TokenHealth.Expires, back.GitHubTokenHealth);
            Assert.Equal(new DateTimeOffset(2099, 1, 2, 3, 4, 5, TimeSpan.Zero), back.GitHubTokenExpires);
        }
        finally { File.Delete(file); }
    }
}
