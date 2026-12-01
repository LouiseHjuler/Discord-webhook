using System.Text.Json;

namespace DiscordSocialWebhook;

/// <summary>
/// Lists the posts of an Instagram professional account using the official Instagram API. No scraping.
/// Two kinds of token are supported, chosen by the token's prefix:
/// <list type="bullet">
/// <item><c>IG...</c> token (Instagram Login): <c>graph.instagram.com/me/media</c>.</item>
/// <item><c>EAA...</c> token (Facebook Login / Unified Login): <c>graph.facebook.com</c>. The Instagram account
/// is found through the linked Facebook Page (or taken from <paramref name="igUserId"/> if given).</item>
/// </list>
/// </summary>
public sealed class InstagramApiClient(HttpClient http, string? accessToken, string? baseUrl, string? igUserId) : IPostSource
{
    private const int MaxPages = 100; // 100 posts per page, so up to 10,000 posts
    private const string MediaFields = "id,caption,media_type,media_url,thumbnail_url,permalink,timestamp";
    private const string AccountFields = "instagram_business_account{id,username}";

    public async Task<List<Post>> ListPostsAsync(Profile profile, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("IG_ACCESS_TOKEN is not set.");

        var facebookToken = accessToken.StartsWith("EAA", StringComparison.Ordinal);
        var root = (!string.IsNullOrWhiteSpace(baseUrl)
            ? baseUrl
            : facebookToken ? "https://graph.facebook.com/v24.0" : "https://graph.instagram.com").TrimEnd('/');

        var mediaPath = "/me/media";
        if (facebookToken)
        {
            var id = !string.IsNullOrWhiteSpace(igUserId) ? igUserId : await ResolveUserIdAsync(root, profile, ct);
            mediaPath = $"/{Uri.EscapeDataString(id)}/media";
        }

        var posts = new List<Post>();
        var seen = new HashSet<string>();

        // The token is part of the URL, so a URL must never be logged or put in an error message.
        string? next = Url(root, mediaPath, ("fields", MediaFields), ("limit", "100"));

        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            using var doc = await GetJsonAsync(next, ct);
            var rootElement = doc.RootElement;

            if (rootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var post = ToPost(item);
                    if (post is not null && seen.Add(post.Id))
                        posts.Add(post);
                }
            }

            next = rootElement.TryGetProperty("paging", out var paging)
                   && paging.TryGetProperty("next", out var nextProp)
                   && nextProp.ValueKind == JsonValueKind.String
                ? nextProp.GetString()
                : null;
        }

        return posts; // the API returns newest first
    }

    /// <summary>Finds the Instagram account ID behind a Facebook token (user token or Page token).</summary>
    private async Task<string> ResolveUserIdAsync(string root, Profile profile, CancellationToken ct)
    {
        var candidates = new List<(string Id, string? Username)>();
        var problems = new List<string>();

        // 1. User token: list the Facebook Pages and the Instagram account linked to each.
        try
        {
            using var doc = await GetJsonAsync(Url(root, "/me/accounts", ("fields", AccountFields), ("limit", "100")), ct);
            if (doc.RootElement.TryGetProperty("data", out var pages) && pages.ValueKind == JsonValueKind.Array)
            {
                foreach (var page in pages.EnumerateArray())
                    AddCandidate(page, candidates);
            }
        }
        catch (InvalidOperationException ex) when (!ex.Message.Contains("code 190"))
        {
            problems.Add(ex.Message);
        }

        // 2. Page token: "me" is the Page itself.
        if (candidates.Count == 0)
        {
            try
            {
                using var doc = await GetJsonAsync(Url(root, "/me", ("fields", AccountFields)), ct);
                AddCandidate(doc.RootElement, candidates);
            }
            catch (InvalidOperationException ex) when (!ex.Message.Contains("code 190"))
            {
                problems.Add(ex.Message);
            }
        }

        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                "No Instagram account is linked to this token. The Instagram account must be a Professional account " +
                "linked to a Facebook Page, and the token needs the pages_show_list and instagram_basic permissions. " +
                "Alternatively set the IG_USER_ID secret. " + string.Join(" ", problems));
        }

        (string Id, string? Username) chosen;
        if (candidates.Count == 1)
        {
            chosen = candidates[0];
        }
        else
        {
            var match = candidates.Where(c => string.Equals(c.Username, profile.Label, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count != 1)
            {
                throw new InvalidOperationException(
                    $"The token can see several Instagram accounts ({string.Join(", ", candidates.Select(c => c.Username ?? c.Id))}) " +
                    $"and none matches '{profile.Label}'. Set the IG_USER_ID secret to pick one.");
            }
            chosen = match[0];
        }

        Console.WriteLine($"[{profile.Name}] using Instagram account {chosen.Username ?? chosen.Id}");
        return chosen.Id;
    }

    private static void AddCandidate(JsonElement node, List<(string Id, string? Username)> candidates)
    {
        if (node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty("instagram_business_account", out var ig)
            && ig.ValueKind == JsonValueKind.Object
            && GetString(ig, "id") is { Length: > 0 } id)
        {
            candidates.Add((id, GetString(ig, "username")));
        }
    }

    private string Url(string root, string path, params (string Key, string Value)[] query)
    {
        var parts = query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}")
            .Append($"access_token={Uri.EscapeDataString(accessToken!)}");
        return $"{root}{path}?{string.Join("&", parts)}";
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(DescribeError((int)response.StatusCode, body));

        return JsonDocument.Parse(body);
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
                var hint = code switch
                {
                    190 => " The access token is invalid or expired: generate a new one and update the IG_ACCESS_TOKEN secret.",
                    10 or 200 => " The token is missing a permission (it needs instagram_basic and pages_show_list).",
                    _ => "",
                };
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
