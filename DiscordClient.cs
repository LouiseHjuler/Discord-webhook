using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiscordSocialWebhook;

/// <summary>Posts a message with an embed to a Discord webhook.</summary>
public sealed class DiscordClient(HttpClient http, string webhookUrl)
{
    private const int MaxAttempts = 5;

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public async Task SendAsync(Profile profile, Post post, CancellationToken ct)
    {
        var payload = new
        {
            // Never let a post title ping @everyone or roles.
            allowed_mentions = new { parse = Array.Empty<string>() },
            embeds = new[]
            {
                new
                {
                    author = new { name = $"{profile.Platform} · {profile.Label}" },
                    title = Truncate(post.Title, 256),
                    url = post.Url,
                    color = ColorFor(profile.Platform),
                    image = post.Thumbnail is null ? null : new { url = post.Thumbnail },
                },
            },
        };

        var json = JsonSerializer.Serialize(payload, Options);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // StringContent sends a Content-Length header (no chunked encoding), which every server accepts.
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(webhookUrl, content, ct);

            if (response.IsSuccessStatusCode)
                return;

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                var wait = await RetryAfterAsync(response, ct);
                Console.WriteLine($"  Discord rate limit hit, waiting {wait.TotalSeconds:0.0}s...");
                await Task.Delay(wait, ct);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Discord webhook returned {(int)response.StatusCode} {response.StatusCode}: {Truncate(body, 300)}");
        }
    }

    private static async Task<TimeSpan> RetryAfterAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (json.TryGetProperty("retry_after", out var value) && value.TryGetDouble(out var seconds))
                return TimeSpan.FromSeconds(Math.Clamp(seconds, 0.5, 60) + 0.25);
        }
        catch (JsonException) { /* fall through to header */ }

        var header = response.Headers.RetryAfter?.Delta;
        return header ?? TimeSpan.FromSeconds(2);
    }

    private static int ColorFor(string platform) => platform.ToLowerInvariant() switch
    {
        "youtube" => 0xFF0000,
        "instagram" => 0xE1306C,
        "tiktok" => 0x25F4EE,
        _ => 0x5865F2,
    };

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}
