# Discord-webhook

Posts new YouTube, TikTok and Instagram posts to a Discord channel. Runs on GitHub Actions every 30 minutes, no server needed. Profiles are in [profiles.json](profiles.json).

## How it works

A robot with a notebook:

1. Every 30 minutes it checks each profile.
2. Each profile has a notebook page, `state/<profile>.json`, listing post IDs already seen.
3. **First run:** it writes down all existing posts and posts nothing.
4. **After that:** any post not in the notebook is new. It goes to Discord, then the ID is written down.
5. The notebook is committed back to the repo so it remembers.

Rules:
- Unseen posts older than 3 days are recorded, not announced (`MAX_POST_AGE_DAYS`, 0 = off). Not applied to YouTube, which gives no dates.
- At most 10 announcements per profile per run (`MAX_POSTS_PER_RUN`). Older extras are recorded silently.
- If a profile fails, the others still run. The run only turns red if all fail.

## Setup

### 1. Discord webhook
Channel settings → Integrations → Webhooks → New Webhook → copy the URL. Keep it secret; if it leaks, delete it and make a new one.

### 2. GitHub secrets
Repo → Settings → Secrets and variables → Actions → New repository secret.

| Secret | Needed | Value |
|---|---|---|
| `DISCORD_WEBHOOK_URL` | yes | The webhook URL |
| `IG_ACCESS_TOKEN` | for Instagram | Token from step 3 |
| `IG_USER_ID` | no | Instagram account's numeric ID, only if auto-lookup fails |

### 3. Instagram token (Meta)
Instagram needs the official API, and only works for an account you own.

1. In the Instagram app, switch the account to **Professional** (Creator or Business).
2. At https://developers.facebook.com create an app (**My Apps → Create App**, Instagram use case).
3. Open **Instagram API → API setup with Unified login**. Ignore the redirect URL and webhook boxes.
4. **App roles → Roles → Add People → Instagram Tester**, add your Instagram account.
5. Log in to instagram.com on a computer as that account, open https://www.instagram.com/accounts/manage_access/ and accept the invite under **Tester Invites**.
6. Back on the API setup page, step 2: **Add account**, then **Generate token**. Copy it right away, Meta shows it once.
7. Save it as the secret `IG_ACCESS_TOKEN`.

### 4. First run
Actions → **Check social posts** → **Run workflow** (not Re-run). Each profile should log `first run: saved N IDs`. After that new posts appear within about 30 minutes.

## Troubleshooting

Warnings appear in the **Check profiles and post new items** step. They never contain the token.

| Message | Fix |
|---|---|
| `Cannot parse access token` / `invalid or expired` (code 190) | Generate a new token, copy it whole, update `IG_ACCESS_TOKEN`. |
| `IG_ACCESS_TOKEN is not set` | Secret missing or misnamed. |
| `No Instagram account was found` | Check the Tester invite was accepted and the account was added with **Add account**. Or set `IG_USER_ID`. |
| `several Instagram accounts` | Set `IG_USER_ID`. |
| Code 10 / 200 (permission) | Token needs `instagram_basic`. Generate a new one. |
| `Network error ... Retrying` | Retried 3 times automatically. Re-run later if it persists. |
| **Save seen post IDs** fails with `fetch first` | You used Re-run. Use **Run workflow** instead. |
| Run is green, nothing posted | Green doesn't mean every profile worked. Read each profile's log line. |
| Runs stopped | GitHub pauses schedules after 60 days of repo inactivity. Re-enable in Actions. |

Token expiry depends on the Meta configuration (check **Preview** in step 1 of the API setup page). When it expires, generate a new token and update the secret. The code uses Graph API `v24.0`, supported until Feb 2028.

Token types, by prefix: `EAA...` uses `graph.facebook.com` (Unified Login needs no Facebook Page); `IG...` uses `graph.instagram.com` (older Instagram Login). Docs: https://developers.facebook.com/documentation/instagram-platform/overview

## Run locally

Needs the .NET 9 SDK and `pip install -U yt-dlp`.

```powershell
$env:DISCORD_WEBHOOK_URL = "<a TEST webhook>"
$env:IG_ACCESS_TOKEN = "<token>"
dotnet run -- --dry-run   # show what would be posted, change nothing
dotnet run                # real run
```

| Variable | Default | Meaning |
|---|---|---|
| `DISCORD_WEBHOOK_URL` | - | Required unless `--dry-run` |
| `IG_ACCESS_TOKEN` | - | Instagram token |
| `IG_USER_ID` | - | Instagram account ID (skips lookup) |
| `MAX_POSTS_PER_RUN` | 10 | Max announcements per profile |
| `MAX_POST_AGE_DAYS` | 3 | Age limit for unseen posts, 0 = off |
| `STATE_DIR` | `state` | Where the ID lists live |
| `PROFILES_FILE` | `profiles.json` | Profile list |
| `YT_DLP_PATH` | `yt-dlp` | yt-dlp executable |

## Maintenance

- **Add a YouTube/TikTok profile:** add an entry to `profiles.json`. Its first run records posts silently.
- **Re-seed a profile:** delete its file in `state/`.
- **Change the schedule:** edit `cron` in `.github/workflows/check-posts.yml`. A private repo has 2,000 free minutes a month; every 30 minutes fits.
