using System.Globalization;

namespace AssetLibrarian.Core.Sync;

/// <summary>What GitHub said about the saved token the last time it was used.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<TokenHealth>))]
public enum TokenHealth
{
    /// <summary>Not checked yet, or GitHub couldn't be reached.</summary>
    Unknown,
    /// <summary>The token works and GitHub sent no expiry date (it never expires, or GitHub didn't say).</summary>
    NoExpiry,
    /// <summary>The token works and GitHub sent its expiry date.</summary>
    Expires,
    /// <summary>GitHub answered 401: the token has expired, was revoked, or is mistyped.</summary>
    Rejected,
}

/// <summary>
/// Reads the token expiry date GitHub sends back. GitHub's changelog (2021-07-26, "Expiration options for personal
/// access tokens") says API responses for a personal access token with an expiry carry a
/// <c>GitHub-Authentication-Token-Expiration</c> header. GitHub doesn't document its format: classic tokens have been
/// seen sending "2026-12-01 10:00:00 UTC" and fine-grained ones "2026-12-01 10:00:00 +0100", so both are read.
/// No header means no expiry (or not a personal access token). The token itself never passes through here.
/// </summary>
public static class TokenExpiry
{
    public const string Header = "GitHub-Authentication-Token-Expiration";

    /// <summary>Warn this many days ahead.</summary>
    public const int WarnDays = 7;

    private static readonly string[] Formats =
    {
        "yyyy-MM-dd HH:mm:ss 'UTC'", "yyyy-MM-dd HH:mm:ss zzz", "yyyy-MM-dd HH:mm:ss zz", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    };

    /// <summary>Parses the header's value, or null when it isn't a date this app recognises.</summary>
    public static DateTimeOffset? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        // "+0100" (no colon) isn't a .NET offset format: make it "+01:00".
        if (v.Length >= 5 && (v[^5] == '+' || v[^5] == '-') && v[^4..].All(char.IsDigit)) v = v[..^2] + ":" + v[^2..];
        return DateTimeOffset.TryParseExact(v, Formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
    }

    /// <summary>
    /// The expiry date in a response, or null if there isn't one. A date at or before the response's own time on a
    /// request that worked can't be right (fine-grained tokens were reported in 2025 to send the current time instead of
    /// the expiry, google/go-github#3708), so that is ignored rather than raising a false "expired" alarm.
    /// </summary>
    public static DateTimeOffset? FromResponse(HttpResponseMessage resp, DateTimeOffset? now = null)
    {
        if (!resp.Headers.TryGetValues(Header, out var values)) return null;
        var expires = Parse(values.FirstOrDefault());
        if (expires == null) return null;
        var at = resp.Headers.Date ?? now ?? DateTimeOffset.UtcNow;
        if (resp.IsSuccessStatusCode && expires <= at.AddMinutes(2)) return null;
        return expires;
    }

    /// <summary>Days left, rounded down; negative once it has expired.</summary>
    public static int DaysLeft(DateTimeOffset expires, DateTimeOffset now) => (int)Math.Floor((expires - now).TotalDays);

    /// <summary>True when the stored state means the user should be told now (expired, rejected, or due within <see cref="WarnDays"/>).</summary>
    public static bool NeedsAttention(TokenHealth health, DateTimeOffset? expires, DateTimeOffset now) =>
        health == TokenHealth.Rejected || (expires is { } e && e - now <= TimeSpan.FromDays(WarnDays));

    public static bool HasExpired(TokenHealth health, DateTimeOffset? expires, DateTimeOffset now) =>
        health == TokenHealth.Rejected || (expires is { } e && e <= now);

    /// <summary>One plain-English line for Settings.</summary>
    public static string Describe(TokenHealth health, DateTimeOffset? expires, DateTimeOffset now)
    {
        if (health == TokenHealth.Rejected)
            return "GitHub rejected this token: it has expired or was revoked. Make a new one and paste it above.";
        if (expires is { } e)
        {
            var when = e.ToLocalTime().ToString("d MMM yyyy, h:mm tt", CultureInfo.CurrentCulture);
            if (e <= now) return $"Expired on {when}. Make a new token and paste it above.";
            var days = DaysLeft(e, now);
            var left = days switch { 0 => "less than a day left", 1 => "1 day left", _ => $"{days} days left" };
            return days < WarnDays ? $"Expires {when} ({left}). Make a new token soon." : $"Expires {when} ({left}).";
        }
        return health switch
        {
            TokenHealth.NoExpiry => "The token works and GitHub gave no expiry date, so it doesn't expire.",
            _ => "Expiry not checked yet. Click Test to check it.",
        };
    }
}
