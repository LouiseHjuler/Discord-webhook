namespace DiscordSocialWebhook;

/// <summary>A social media profile to watch. Loaded from profiles.json.</summary>
/// <param name="Name">Unique slug; also the state file name (state/&lt;Name&gt;.json).</param>
/// <param name="Platform">YouTube, Instagram or TikTok.</param>
/// <param name="Label">Human readable profile name shown in Discord.</param>
/// <param name="Urls">One or more URLs yt-dlp can list (e.g. a YouTube channel's /videos and /streams tabs).</param>
/// <param name="Source">Where posts come from: "yt-dlp" (default) or "instagram-api" (official API, own account).</param>
/// <param name="SkipReels">Instagram API only: ignore Reels and announce only feed posts (photos and carousels).</param>
public sealed record Profile(string Name, string Platform, string Label, string[] Urls, string? Source = null, bool SkipReels = false);

/// <summary>Something that can list the posts of a profile, newest first.</summary>
public interface IPostSource
{
    /// <param name="knownIds">
    /// IDs already seen. A source that pages through results may stop once a whole page is already known,
    /// because everything older was seen before. Null means "return everything" (first run).
    /// </param>
    Task<List<Post>> ListPostsAsync(Profile profile, ISet<string>? knownIds, CancellationToken ct);
}

/// <summary>A single post (video, reel, tiktok...) found on a profile.</summary>
/// <param name="PublishedAt">When it was published, if the source says (Instagram and TikTok do; YouTube lists do not).</param>
public sealed record Post(string Id, string Url, string Title, string? Thumbnail, DateTimeOffset? PublishedAt = null);

/// <summary>The "notebook page" for one profile: which post IDs we have already seen.</summary>
public sealed class ProfileState
{
    /// <summary>False until the first successful run has seeded <see cref="Ids"/>.</summary>
    public bool Initialized { get; set; }

    public List<string> Ids { get; set; } = new();
}
