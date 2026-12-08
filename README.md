# Discord-webhook

Posts new YouTube, TikTok and Instagram posts to a Discord channel. Runs on GitHub Actions every 30 minutes, no server needed. Profiles are in [profiles.json](profiles.json).

## How it works

A robot with a notebook:

1. It checks each profile.
2. Each profile has a notebook page, `state/<profile>.json`, listing post IDs already seen.
3. **First run:** it writes down all existing posts and posts nothing.
4. **After that:** any post not in the notebook is new. It goes to Discord, then the ID is written down.
5. The notebook is committed back to the repo so it remembers.

Timing: each run queues the next one, which waits 30 minutes in a GitHub environment called `poll-delay` before it checks. An hourly cron restarts the loop if it ever stops. (GitHub's own cron alone was too unreliable: it ran about 3 times a day.)

Rules:
- Unseen posts older than 3 days are recorded, not announced (`MAX_POST_AGE_DAYS`, 0 = off). Not applied to YouTube, which gives no dates.
- Instagram: only feed posts (photos and carousels). Reels are ignored (`"skipReels": true` in `profiles.json`; remove it to announce Reels too).
- At most 10 announcements per profile per run (`MAX_POSTS_PER_RUN`). Older extras are recorded silently.
- If a profile fails, the others still run, and the loop keeps going.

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
6. Back on the API setup page, step 2: **Add account**, then **Generate token**. Copy it right away, Meta shows it once. It starts with `EAA`.
7. Save it as the secret `IG_ACCESS_TOKEN`.

### 4. Repo settings (public repo + 30-minute timer)
The 30-minute timer needs a public repo (on GitHub's free plan, wait timers only work in public repos).

1. Settings → General → Danger Zone → **Change visibility → Public**.
2. Settings → **Environments → New environment** named `poll-delay`:
   - **Wait timer:** 30 minutes.
   - **Deployment branches:** Selected branches → `main`.
3. Settings → Code security: turn on **Secret scanning** and **Push protection**.
4. Settings → Actions → General → Workflow permissions: **Read repository contents** (the workflow asks for what it needs).
5. Optional: turn off Issues. Each loop run is listed as a deployment; hide "Deployments" from the repo home page if it bothers you.

Create the environment **before** the workflow runs. If it is missing, the loop stops with an error instead of running every minute.

### 5. Start it
Actions → **Check social posts** → **Run workflow** (not Re-run), leave `delayed` as `no`. Each profile logs `first run: saved N IDs`. The run then queues the next one, which shows as waiting for 30 minutes. From then on it loops by itself.

## Public repo: what is visible
Anyone can see the code, `profiles.json`, `state/` (IDs of public posts) and the run logs (post titles, profile names, error messages). Secrets are never shown. Strangers can't run the workflow or reach the secrets: only people with write access can start it, and it has no pull-request trigger. Never commit a token or webhook URL; push protection blocks most.

GitHub's terms ask that Actions be used for the project itself. A light polling bot like this is common, but it is a grey area.

## Troubleshooting

Warnings appear in the **Check profiles and post new items** step. They never contain the token.

| Message | Fix |
|---|---|
| `Cannot parse access token` / `invalid or expired` (code 190) | Generate a new token, copy it whole, update `IG_ACCESS_TOKEN`. |
| `IG_ACCESS_TOKEN is not set` | Secret missing or misnamed. |
| `No Instagram account was found` | Check the Tester invite was accepted and the account was added with **Add account**. Or set `IG_USER_ID`. |
| `several Instagram accounts` | Set `IG_USER_ID`. |
| Code 10 / 200 (permission) | Token needs `instagram_basic`. Generate a new one. |
| `Network error ... Retrying` | Retried 3 times automatically. Normal if rare. |
| `wait` job fails: `did not hold this run for 30 minutes` | The `poll-delay` environment is missing or has no wait timer. Fix it (setup step 4), then press Run workflow. |
| No run waiting in Actions | The loop stopped. The hourly cron restarts it, or press **Run workflow**. |
| Some runs show as cancelled | Normal: a newer queued run replaced a pending one. |
| **Save seen post IDs** fails with `fetch first` | You used Re-run. Use **Run workflow** instead. |
| Run is green, nothing posted | Green doesn't mean every profile worked. Read each profile's log line. |

Token expiry depends on the Meta configuration (check **Preview** in step 1 of the API setup page). When it expires, generate a new token and update the secret. The code uses Graph API `v24.0`, supported until Feb 2028.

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
- **Announce Instagram Reels too:** remove `"skipReels": true` from the Instagram profile in `profiles.json`.
- **Re-seed a profile:** delete its file in `state/`.
- **Change how often it checks:** change the wait timer on the `poll-delay` environment (keep it at 25 minutes or more, or update the check in the `wait` job).
- **Stop it:** Actions → Check social posts → **Disable workflow**.
