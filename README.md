# Discord-webhook

Posts new YouTube, TikTok and Instagram posts from a fixed list of profiles to a Discord channel.

Profiles are listed in [profiles.json](profiles.json). It runs as a GitHub Actions job every 30 minutes.

## How it works (ELI5)

A robot with a notebook:

1. Every 30 minutes the robot wakes up.
2. It looks at each profile and writes down the posts it sees (using [yt-dlp](https://github.com/yt-dlp/yt-dlp), which only reads the post list).
3. Each profile has its own notebook page: `state/<profile>.json`, a list of post IDs already seen.
4. **First visit:** the page is empty, so the robot copies *all* existing post IDs into it and posts nothing (no spam of old posts).
5. **Later visits:** any post whose ID is not on the page is new. The robot sends it to Discord, then adds the ID.
6. The robot commits the notebook back to the repo so it remembers next time.

If more than 10 "new" posts appear for one profile in a single run (e.g. a profile that was blocked starts working again), only the newest 10 are announced and the older ones are silently recorded.

## Setup

1. **Discord:** Channel settings → Integrations → Webhooks → New Webhook → copy the URL.
2. **GitHub:** repo → Settings → Secrets and variables → Actions → New repository secret:
   - `DISCORD_WEBHOOK_URL`: the webhook URL (required)
   - `IG_COOKIES`: contents of a Netscape-format `cookies.txt` from a logged-in Instagram session (optional, see below)
3. Run the workflow once manually (Actions → Check social posts → Run workflow). This is the **first run**: it saves the IDs and posts nothing.
4. From then on it runs on its own.

Never commit the webhook URL. Anyone with it can post to your channel.

## Instagram

Instagram blocks anonymous profile listing, and yt-dlp's Instagram support is often broken. Without cookies the Instagram profile is expected to fail with a warning (the other profiles still work). To try it, export cookies of a logged-in Instagram session (use a throwaway account) and store them in the `IG_COOKIES` secret. If that is still unreliable, a paid scraper API is the fallback.

## Run locally

```powershell
pip install -U yt-dlp
$env:DISCORD_WEBHOOK_URL = "<a test webhook>"
dotnet run                # real run
dotnet run -- --dry-run   # show what would be posted, post nothing, write no state
```

Environment options: `STATE_DIR` (default `state`), `MAX_POSTS_PER_RUN` (default 10), `YT_DLP_PATH`, `IG_COOKIES`.

## Adding a profile

Add an entry to `profiles.json` (`name`, `platform`, `label`, `urls`). Its first run seeds silently.

## Notes

- GitHub pauses scheduled workflows after 60 days without repository activity. State commits count as activity, but if there are no new posts for two months, re-enable it in the Actions tab.
- To re-seed a profile silently, delete its file in `state/`.
- Scheduled runs can start 5-15 minutes late.
