using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DiscordSocialWebhook;

/// <summary>
/// Lists the posts of a profile by running yt-dlp (<c>--flat-playlist</c>), which only reads the
/// post list and never downloads any media. Works for YouTube, TikTok and Instagram.
/// </summary>
public sealed class YtDlpClient(string executable) : IPostSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    // yt-dlp always lists the whole profile, so knownIds is not used here.
    public async Task<List<Post>> ListPostsAsync(Profile profile, ISet<string>? knownIds, CancellationToken ct)
    {
        var posts = new List<Post>();
        var seen = new HashSet<string>();

        foreach (var url in profile.Urls)
        {
            var json = await RunAsync(profile, url, ct);
            foreach (var post in Parse(json, profile))
            {
                if (seen.Add(post.Id))
                    posts.Add(post);
            }
        }

        return posts;
    }

    private async Task<string> RunAsync(Profile profile, string url, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add("--flat-playlist");
        startInfo.ArgumentList.Add("--dump-single-json");
        startInfo.ArgumentList.Add("--no-warnings");
        startInfo.ArgumentList.Add("--extractor-retries");
        startInfo.ArgumentList.Add("3");

        startInfo.ArgumentList.Add(url);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"Could not start '{executable}'. Is yt-dlp installed and on PATH? ({ex.Message})");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Timeout);

        // Read both streams concurrently; the JSON for a big profile can be several MB.
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode == 0)
                return stdout;

            // A channel without e.g. a "streams" tab is not an error for us: it just has no posts there.
            if (stderr.Contains("does not have a", StringComparison.OrdinalIgnoreCase))
                return """{"entries": []}""";

            throw new InvalidOperationException(
                $"yt-dlp failed for {url} (exit code {process.ExitCode}): {LastLines(stderr, 5)}");
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException($"yt-dlp timed out for {url}");
        }
    }

    private static List<Post> Parse(string json, Profile profile)
    {
        using var doc = JsonDocument.Parse(json);
        var posts = new List<Post>();

        if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("yt-dlp output had no 'entries' list.");

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;

            var id = GetString(entry, "id");
            if (string.IsNullOrWhiteSpace(id))
                continue;

            // Scheduled-but-not-started livestreams: skip without remembering the ID,
            // so they are announced once they actually go live.
            if (GetString(entry, "live_status") == "is_upcoming")
                continue;

            var url = GetString(entry, "url") ?? GetString(entry, "webpage_url");
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                url = FallbackUrl(profile, id);

            var title = GetString(entry, "title");
            if (string.IsNullOrWhiteSpace(title))
                title = GetString(entry, "description");
            if (string.IsNullOrWhiteSpace(title))
                title = $"New {profile.Platform} post";

            var thumbnail = GetString(entry, "thumbnail") ?? LastThumbnail(entry);
            if (thumbnail is null && profile.Platform.Equals("YouTube", StringComparison.OrdinalIgnoreCase))
                thumbnail = $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";

            DateTimeOffset? publishedAt = entry.TryGetProperty("timestamp", out var ts)
                                          && ts.ValueKind == JsonValueKind.Number
                                          && ts.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null;

            posts.Add(new Post(id, url, title.Trim(), thumbnail, publishedAt));
        }

        return posts;
    }

    private static string FallbackUrl(Profile profile, string id) => profile.Platform.ToLowerInvariant() switch
    {
        "youtube" => $"https://www.youtube.com/watch?v={id}",
        "instagram" => $"https://www.instagram.com/p/{id}/",
        _ => profile.Urls[0],
    };

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? LastThumbnail(JsonElement entry)
    {
        if (!entry.TryGetProperty("thumbnails", out var thumbs) || thumbs.ValueKind != JsonValueKind.Array)
            return null;

        string? last = null;
        foreach (var thumb in thumbs.EnumerateArray())
            last = GetString(thumb, "url") ?? last;
        return last;
    }

    private static string LastLines(string text, int count)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.TakeLast(count));
    }
}
