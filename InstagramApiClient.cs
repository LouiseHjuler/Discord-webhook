using System.Text.Json;

namespace DiscordSocialWebhook;

/// <summary>
/// Lists the posts of an Instagram professional account using the official Instagram API. No scraping.
/// Two kinds of token are supported, chosen by the token's prefix:
/// <list type="bullet">
/// <item><c>IG...</c> token (Instagram Login): <c>graph.instagram.com/me/media</c>.</item>
/// <item><c>EAA...</c> token (Unified Login system-user token, or Facebook Login user/Page token):
/// <c>graph.facebook.com/{instagram-account-id}/media</c>. The account ID is taken from <paramref name="igUserId"/>
/// if given, else found via <c>/me/assigned_instagram_accounts</c> (Unified Login) or the linked Facebook Page
/// (Facebook Login).</item>
/// </list>
/// </summary>
public sealed class InstagramApiClient(HttpClient http, string? accessToken, string? baseUrl, string? igUserId) : IPostSource
{
    private const int MaxPages = 100; // 100 posts per page, so up to 10,000 posts
    private const string MediaFields = "id,caption,media_type,media_url,thumbnail_url,permalink,timestamp";
    private const string MediaFieldsWithoutCaption = "id,media_type,media_url,thumbnail_url,permalink,timestamp";
    private const string AccountFields ="instagram_business_account{id,username}";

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

        // Meta's docs mark "caption" as available for Facebook Login only. If the API rejects it for this token,
        // retry without it (posts then get a generic title) instead of failing completely.
        JsonDocument? firstPage;
        try
        {
            firstPage = await GetJsonAsync(next, ct);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("code 100") && ex.Message.Contains("caption", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"[{profile.Name}] caption field not available for this token, continuing without captions");
            next = Url(root, mediaPath, ("fields", MediaFieldsWithoutCaption), ("limit", "100"));
            firstPage = await GetJsonAsync(next, ct);
        }

        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            using var doc = page == 0 ? firstPage : await GetJsonAsync(next, ct);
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
        var pageCount = -1;

        // 0. Unified Login (system-user token). Per Meta's docs, "me" is the system user, not the Instagram account;
        //    the Instagram accounts shared with the app are listed by /me/assigned_instagram_accounts.
        try
        {
            using var doc = await GetJsonAsync(Url(root, "/me/assigned_instagram_accounts", ("fields", "id,username"), ("limit", "100")), ct);
            if (doc.RootElement.TryGetProperty("data", out var accounts) && accounts.ValueKind == JsonValueKind.Array)
            {
                foreach (var account in accounts.EnumerateArray())
                {
                    if (GetString(account, "id") is { Length: > 0 } accountId)
                        candidates.Add((accountId, GetString(account, "username")));
                }
            }
        }
        catch (InvalidOperationException ex) when (!ex.Message.Contains("code 190"))
        {
            problems.Add(ex.Message);
        }

        // 1. Facebook Login user token: list the Facebook Pages and the Instagram account linked to each.
        if (candidates.Count == 0)
        try
        {
            using var doc = await GetJsonAsync(Url(root, "/me/accounts", ("fields", AccountFields), ("limit", "100")), ct);
            if (doc.RootElement.TryGetProperty("data", out var pages) && pages.ValueKind == JsonValueKind.Array)
            {
                pageCount = pages.GetArrayLength();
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

        // 3. Instagram-scoped token: "me" is the Instagram account itself (only Instagram accounts have a username).
        if (candidates.Count == 0)
        {
            try
            {
                using var doc = await GetJsonAsync(Url(root, "/me", ("fields", "id,username")), ct);
                if (GetString(doc.RootElement, "username") is { Length: > 0 } username)
                {
                    Console.WriteLine($"[{profile.Name}] using Instagram account {username}");
                    return "me";
                }
            }
            catch (InvalidOperationException ex) when (!ex.Message.Contains("code 190"))
            {
                // Expected for Facebook user and Page tokens: they have no "username" field.
            }
        }

        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                "No Instagram account was found for this token. With Unified Login the Instagram professional account must be " +
                "shared with the app (App Dashboard > Add account) and the token needs the instagram_basic permission; with " +
                "Facebook Login the account must be linked to a Facebook Page. " +
                "Alternatively set the IG_USER_ID secret to the account's numeric ID. " +
                $"Diagnostics: {await DiagnoseAsync(root, pageCount, ct)} " + string.Join(" ", problems));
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

    /// <summary>Describes what the token can do, without revealing it: Facebook Pages visible and permissions granted.</summary>
    private async Task<string> DiagnoseAsync(string root, int pageCount, CancellationToken ct)
    {
        var parts = new List<string>
        {
            pageCount >= 0 ? $"Facebook Pages visible to the token: {pageCount}." : "Could not list Facebook Pages."
        };

        try
        {
            using var doc = await GetJsonAsync(Url(root, "/me/permissions"), ct);
            var granted = new List<string>();
            var declined = new List<string>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var name = GetString(item, "permission");
                    if (name is null) continue;
                    (GetString(item, "status") == "granted" ? granted : declined).Add(name);
                }
            }
            parts.Add($"Permissions granted: {(granted.Count > 0 ? string.Join(", ", granted) : "none")}.");
            if (declined.Count > 0)
                parts.Add($"Declined/expired: {string.Join(", ", declined)}.");
        }
        catch (InvalidOperationException ex)
        {
            parts.Add($"Could not read permissions ({ex.Message}).");
        }

        return string.Join(" ", parts);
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
                    10 or 200 => " The token is missing a permission (it needs instagram_basic).",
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
