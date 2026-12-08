using System.Net;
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
    private const int MaxPages = 200; // 50 posts per page, so up to 10,000 posts
    private const int PageSize = 50;
    private const int MaxAttempts = 3;
    private const string MediaFields = "id,caption,media_type,media_product_type,media_url,thumbnail_url,permalink,timestamp";
    private const string MediaFieldsWithoutCaption = "id,media_type,media_product_type,media_url,thumbnail_url,permalink,timestamp";
    private const string AccountFields ="instagram_business_account{id,username}";

    public async Task<List<Post>> ListPostsAsync(Profile profile, ISet<string>? knownIds, CancellationToken ct)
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
        var skippedReels = 0;

        // The token is part of the URL, so a URL must never be logged or put in an error message.
        string? next = Url(root, mediaPath, ("fields", MediaFields), ("limit", PageSize.ToString()));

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
            next = Url(root, mediaPath, ("fields", MediaFieldsWithoutCaption), ("limit", PageSize.ToString()));
            firstPage = await GetJsonAsync(next, ct);
        }

        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            using var doc = page == 0 ? firstPage : await GetJsonAsync(next, ct);
            var rootElement = doc.RootElement;

            var onPage = 0;
            var allKnown = knownIds is not null;
            if (rootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    // Reels are left out completely: never announced, and they don't count for the "page already known" check.
                    if (profile.SkipReels && GetString(item, "media_product_type") == "REELS")
                    {
                        skippedReels++;
                        continue;
                    }

                    var post = ToPost(item);
                    if (post is null)
                        continue;

                    onPage++;
                    if (knownIds is null || !knownIds.Contains(post.Id))
                        allKnown = false;
                    if (seen.Add(post.Id))
                        posts.Add(post);
                }
            }

            // Newest first: once a whole page was seen before, everything after it is older and was seen too.
            // This keeps a normal run at one request instead of paging through the entire history.
            if (allKnown && onPage > 0)
                break;

            next = rootElement.TryGetProperty("paging", out var paging)
                   && paging.TryGetProperty("next", out var nextProp)
                   && nextProp.ValueKind == JsonValueKind.String
                ? nextProp.GetString()
                : null;
        }

        if (skippedReels > 0)
            Console.WriteLine($"[{profile.Name}] skipped {skippedReels} reel(s)");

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

    /// <summary>GET a Graph API URL, retrying transient failures (dropped connections, timeouts, HTTP 5xx and 429).</summary>
    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        var path = new Uri(url).AbsolutePath; // for messages: the query string holds the token

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode)
                    return JsonDocument.Parse(body);

                var status = (int)response.StatusCode;
                if (attempt < MaxAttempts && (status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests))
                {
                    Console.WriteLine($"  Instagram API returned HTTP {status} for {path}, retrying ({attempt}/{MaxAttempts})...");
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                    continue;
                }

                throw new InvalidOperationException(DescribeError(status, body));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                if (attempt >= MaxAttempts)
                    throw new InvalidOperationException($"Network error calling {path} after {attempt} attempts: {Describe(ex)}");

                Console.WriteLine($"  Network error calling {path}: {Describe(ex)}. Retrying ({attempt}/{MaxAttempts})...");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }
    }

    private static string Describe(Exception ex)
    {
        var messages = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException!)
        {
            messages.Add(e.Message);
            if (e.InnerException is null) break;
        }
        return string.Join(" -> ", messages);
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

        return new Post(id, permalink, title, thumbnail, ParseTimestamp(GetString(item, "timestamp")));
    }

    /// <summary>Instagram timestamps look like 2026-12-01T10:00:00+0000 (offset without a colon).</summary>
    private static DateTimeOffset? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (value.Length > 5 && (value[^5] == '+' || value[^5] == '-') && value[^3] != ':')
            value = value[..^2] + ":" + value[^2..];

        return DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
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
