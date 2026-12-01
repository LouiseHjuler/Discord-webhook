using System.Text.Json;
using DiscordSocialWebhook;

// Usage: dotnet run [-- --dry-run]
//   --dry-run   fetch and log what WOULD be posted, but post nothing and write no state.
//
// Environment:
//   DISCORD_WEBHOOK_URL   required unless --dry-run
//   IG_ACCESS_TOKEN       Instagram API access token (IG... or EAA... type; for profiles with source "instagram-api")
//   IG_USER_ID            optional Instagram account ID, only used with EAA tokens to skip auto-discovery
//   MAX_POSTS_PER_RUN     optional, default 10 (per profile)
//   MAX_POST_AGE_DAYS     optional, default 3; unseen posts older than this are recorded silently (0 = off)
//   STATE_DIR             optional, default "state"
//   PROFILES_FILE         optional, default "profiles.json"
//   YT_DLP_PATH           optional, default "yt-dlp"
//   INSTAGRAM_API_BASE    optional, default "https://graph.instagram.com" (override only for testing)

var dryRun = args.Contains("--dry-run");
var webhookUrl = Environment.GetEnvironmentVariable("DISCORD_WEBHOOK_URL");
var stateDir = Environment.GetEnvironmentVariable("STATE_DIR") is { Length: > 0 } s ? s : "state";
var ytDlpPath = Environment.GetEnvironmentVariable("YT_DLP_PATH") is { Length: > 0 } y ? y : "yt-dlp";
var maxPosts = int.TryParse(Environment.GetEnvironmentVariable("MAX_POSTS_PER_RUN"), out var m) && m > 0 ? m : 10;
// Unseen posts older than this are recorded but not announced. 0 turns the limit off.
var maxAgeDays = double.TryParse(Environment.GetEnvironmentVariable("MAX_POST_AGE_DAYS"),
    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a) && a >= 0 ? a : 3;
TimeSpan? maxAge = maxAgeDays > 0 ? TimeSpan.FromDays(maxAgeDays) : null;

if (!dryRun && !Uri.TryCreate(webhookUrl, UriKind.Absolute, out _))
{
    Console.Error.WriteLine("DISCORD_WEBHOOK_URL is missing or not a valid URL. Set it, or use --dry-run.");
    return 2;
}

var profilesFile = Environment.GetEnvironmentVariable("PROFILES_FILE") is { Length: > 0 } pf ? pf : "profiles.json";
if (!File.Exists(profilesFile))
{
    Console.Error.WriteLine($"{profilesFile} not found. Run this from the repository root.");
    return 2;
}

var profiles = JsonSerializer.Deserialize<Profile[]>(
    File.ReadAllText(profilesFile),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var ytDlp = new YtDlpClient(ytDlpPath);
    var instagramApi = new InstagramApiClient(
        http,
        // Secrets pasted from a browser often carry a trailing newline, spaces or quotes.
        Environment.GetEnvironmentVariable("IG_ACCESS_TOKEN")?.Trim().Trim('"', '\''),
        Environment.GetEnvironmentVariable("INSTAGRAM_API_BASE"),
        Environment.GetEnvironmentVariable("IG_USER_ID")?.Trim());
    var store = new StateStore(stateDir);
    var discord = new DiscordClient(http, webhookUrl ?? "");
    var ct = CancellationToken.None;

    Console.WriteLine($"Checking {profiles.Length} profiles{(dryRun ? " (dry run)" : "")}...");

    var failed = 0;
    foreach (var profile in profiles)
    {
        try
        {
            await ProcessAsync(profile);
        }
        catch (Exception ex)
        {
            failed++;
            // Annotation shows up as a warning in the GitHub Actions run summary.
            var message = ex.Message.Replace("\r", "").Replace("\n", " ");
            Console.WriteLine($"::warning title=Failed: {profile.Name}::{message}");
        }
    }

    // Only fail the whole run if nothing worked at all (e.g. yt-dlp missing).
    // One blocked profile (typically Instagram) must not turn every run red.
    return profiles.Length > 0 && failed == profiles.Length ? 1 : 0;

    async Task ProcessAsync(Profile profile)
    {
        var state = store.Load(profile.Name);
        IPostSource source = profile.Source == "instagram-api" ? instagramApi : ytDlp;
        var known = new HashSet<string>(state.Ids);
        // After the first run a source may stop paging once it reaches posts we already know.
        var posts = await source.ListPostsAsync(profile, state.Initialized ? known : null, ct); // newest first
        Console.WriteLine($"[{profile.Name}] checked {posts.Count} posts, {state.Ids.Count} already known");

        var fresh = posts.Where(p => !known.Contains(p.Id)).ToList();

        // First run: remember everything, announce nothing.
        if (!state.Initialized)
        {
            if (posts.Count == 0)
            {
                // Could be a blocked/empty response; don't mark as initialised on no data.
                Console.WriteLine($"::warning title=No posts: {profile.Name}::Profile returned no posts, not initialising yet.");
                return;
            }

            state.Ids.AddRange(fresh.Select(p => p.Id));
            state.Initialized = true;
            if (!dryRun) store.Save(profile.Name, state);
            Console.WriteLine($"[{profile.Name}] first run: saved {state.Ids.Count} IDs, posted nothing");
            return;
        }

        // Posts we have not seen but that are older than the age limit (e.g. an old post that a flaky listing
        // left out earlier) are remembered silently instead of being announced as news.
        if (maxAge is not null)
        {
            var cutoff = DateTimeOffset.UtcNow - maxAge.Value;
            var stale = fresh.Where(p => p.PublishedAt < cutoff).ToList(); // posts without a date are never stale
            if (stale.Count > 0)
            {
                foreach (var old in stale)
                    state.Ids.Add(old.Id);
                fresh.RemoveAll(p => p.PublishedAt < cutoff);
                if (!dryRun) store.Save(profile.Name, state);
                Console.WriteLine($"[{profile.Name}] ignored {stale.Count} unseen post(s) older than {maxAge.Value.TotalDays:0.#} days");
            }
        }

        if (fresh.Count == 0)
        {
            Console.WriteLine($"[{profile.Name}] nothing new");
            return;
        }

        fresh.Reverse(); // oldest first, so Discord shows them in order

        // Safety valve: if suspiciously many "new" posts show up (e.g. a previously blocked profile
        // suddenly loads), only announce the newest few and silently remember the rest.
        var silent = Math.Max(0, fresh.Count - maxPosts);
        foreach (var old in fresh.Take(silent))
            state.Ids.Add(old.Id);
        if (silent > 0)
        {
            Console.WriteLine($"::warning title=Many new posts: {profile.Name}::{fresh.Count} new posts; announcing newest {maxPosts}, silently recording {silent} older ones.");
            if (!dryRun) store.Save(profile.Name, state);
        }

        foreach (var post in fresh.Skip(silent))
        {
            if (dryRun)
            {
                Console.WriteLine($"[{profile.Name}] would post: {post.Title} ({post.Url})");
                continue;
            }

            await discord.SendAsync(profile, post, ct);
            state.Ids.Add(post.Id);
            store.Save(profile.Name, state); // save after every post so progress survives a later failure
            Console.WriteLine($"[{profile.Name}] posted: {post.Title} ({post.Url})");
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }
}
