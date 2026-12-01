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

Posts older than 3 days that the robot has not seen before (for example an old TikTok that a flaky listing left out earlier and then included again) are written down silently instead of being announced. Change this with `MAX_POST_AGE_DAYS` (0 turns it off). Instagram and TikTok report a publish date; YouTube's list does not, so YouTube videos are never skipped by age. The flip side: if the job is down for more than 3 days, posts made meanwhile are recorded without being announced.

If more than 10 "new" posts appear for one profile in a single run (e.g. a profile that was blocked starts working again), only the newest 10 are announced and the older ones are silently recorded.

## Setup

1. **Discord:** Channel settings → Integrations → Webhooks → New Webhook → copy the URL.
2. **GitHub:** repo → Settings → Secrets and variables → Actions → New repository secret:
   - `DISCORD_WEBHOOK_URL`: the webhook URL (required)
   - `IG_ACCESS_TOKEN`: Instagram API access token for the account you own (see "Instagram" below)
3. Run the workflow once manually (Actions → Check social posts → Run workflow). This is the **first run**: it saves the IDs and posts nothing.
4. From then on it runs on its own.

Never commit the webhook URL. Anyone with it can post to your channel.

## Instagram

Instagram blocks anonymous scraping, so this uses the **official Instagram API** instead. That only works for an account you own, and only for that account (the `iamchikara` profile in `profiles.json` has `"source": "instagram-api"`).

Setup, once:

1. Switch the Instagram account to a **Professional** account (Creator or Business) in the Instagram app settings. This is free.
2. Create an app at https://developers.facebook.com/apps and add the **Instagram** product. Generate an access token for the account.
3. Store the token as the repository secret `IG_ACCESS_TOKEN`.

Meta's docs describe three setups. The code supports them by the token's prefix:

| Setup | Token | Host | Needs |
|---|---|---|---|
| Unified Login (what a new Meta app gets) | system-user access token (SUAT), `EAA...` | `graph.facebook.com` | permission `instagram_basic`; **no Facebook Page needed** |
| Facebook Login | Facebook user or Page token, `EAA...` | `graph.facebook.com` | Instagram account linked to a Facebook Page; `instagram_basic`, `pages_show_list` |
| Instagram Login (not available for newer apps) | Instagram user token, `IG...` | `graph.instagram.com` | `instagram_business_basic` |

With an `EAA` token the posts are read from `GET /{instagram-account-id}/media`. The account ID comes from, in order: the optional repository secret `IG_USER_ID`, then `/me/assigned_instagram_accounts` (Unified Login), then the linked Facebook Page (Facebook Login). With a Unified Login token, `/me` is the system user, not the Instagram account.

Sources: https://developers.facebook.com/documentation/instagram-platform/overview and https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login. Meta changes its screens often, so check those pages if a step doesn't match.

**Token expiry.** For Unified Login, whether the token expires depends on the configuration (App Dashboard > Instagram API > API setup > Configure your app shows it; system-user tokens default to never expiring). When the token is invalid or expired, the Instagram profile fails with a warning in the Actions run and the other profiles keep working. Generate a new token and update the secret. The token is shown only once when you generate it.

## Run locally

```powershell
pip install -U yt-dlp
$env:DISCORD_WEBHOOK_URL = "<a test webhook>"
dotnet run                # real run
dotnet run -- --dry-run   # show what would be posted, post nothing, write no state
```

Environment options: `STATE_DIR` (default `state`), `MAX_POSTS_PER_RUN` (default 10), `MAX_POST_AGE_DAYS` (default 3), `YT_DLP_PATH`, `PROFILES_FILE`, `IG_ACCESS_TOKEN`, `IG_USER_ID`.

## Adding a profile

Add an entry to `profiles.json` (`name`, `platform`, `label`, `urls`). Its first run seeds silently.

## Notes

- GitHub pauses scheduled workflows after 60 days without repository activity. State commits count as activity, but if there are no new posts for two months, re-enable it in the Actions tab.
- To re-seed a profile silently, delete its file in `state/`.
- Scheduled runs can start 5-15 minutes late.
