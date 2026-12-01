using System.Text.Json;

namespace DiscordSocialWebhook;

/// <summary>
/// Lists the posts of the Instagram account that owns the access token, using the official
/// Instagram API (Instagram Login, permission <c>instagram_business_basic</c>). No scraping, no cookies.
/// </summary>
public sealed class InstagramApiClient(HttpClient http, string? accessToken, string baseUrl) : IPostSource
{
    private const int MaxPages = 100; // 100 posts per page, so up to 10,000 posts
    private const string Fields = "id,caption,media_type,media_url,thumbnail_url,permalink,timestamp";

    public async Task<List<Post>> ListPostsAsync(Profile profile, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("IG_ACCESS_TOKEN is not set.");

        var posts = new List<Post>();
        var seen = new HashSet<string>();

        // The token is part of the URL, so this URL must never be logged or put in an error message.
        string? next = $"{baseUrl.TrimEnd('/')}/me/media?fields={Fields}&limit=100&access_token={Uri.EscapeDataString(accessToken)}";

        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            using var response = await http.GetAsync(next, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(DescribeError((int)response.StatusCode, body));

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var post = ToPost(item);
                    if (post is not null && seen.Add(post.Id))
                        posts.Add(post);
                }
            }

            next = root.TryGetProperty("paging", out var paging)
                   && paging.TryGetProperty("next", out var nextProp)
                   && nextProp.ValueKind == JsonValueKind.String
                ? nextProp.GetString()
                : null;
        }

        return posts; // the API returns newest first
    }

    private static Post? ToPost(JsonElement item)
    {
        var id = GetString(item, "id");
        var permalink = GetString(item, "permalink");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(permalink))
            return null;

        var caption = GetString(item, "caption");
        var title = string.IsNullOrWhiteSpace(caption) ? "New Instagram post" : caption.Trim();
        var thumbnail = GetString(item, "thumbnail_url") ?? GetString(item, "media_url");

        return new Post(id, permalink, title, thumbnail);
    }

    private static string DescribeError(int status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                var message = GetString(error, "message") ?? "unknown error";
                var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                var hint = code == 190
                    ? " The access token is invalid or expired: generate a new one and update the IG_ACCESS_TOKEN secret."
                    : "";
                return $"Instagram API error (HTTP {status}, code {code}): {message}{hint}";
            }
        }
        catch (JsonException) { /* not JSON */ }

        return $"Instagram API returned HTTP {status}.";
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
