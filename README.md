# Discord-webhook

Posts new YouTube, TikTok and Instagram posts from a fixed list of profiles to a Discord channel.

- Runs on **GitHub Actions** every 30 minutes. No server needed.
- Profiles are listed in [profiles.json](profiles.json): two YouTube channels, one TikTok profile, one Instagram profile.
- Written in C# (.NET 9). YouTube and TikTok are read with [yt-dlp](https://github.com/yt-dlp/yt-dlp). Instagram is read with Meta's official Instagram API.

## How it works (ELI5)

A robot with a notebook:

1. Every 30 minutes the robot wakes up.
2. It looks at each profile and writes down the posts it sees.
3. Each profile has its own notebook page, `state/<profile>.json`: a list of post IDs it has already seen.
4. **First visit:** the page is empty, so the robot copies *all* existing post IDs onto it and posts nothing. This avoids flooding Discord with old posts.
5. **Later visits:** any post whose ID is not on the page is new. The robot sends it to Discord, then writes its ID down.
6. The robot commits the notebook back to the repo, so it remembers next time. GitHub's machines forget everything between runs.

Safety rules:

| Rule | What happens |
|---|---|
| Unseen post older than 3 days | Recorded silently, not announced. Stops an old post that a flaky listing left out and then included again from being announced as news. Change with `MAX_POST_AGE_DAYS` (0 = off). Instagram and TikTok provide dates; YouTube lists do not, so YouTube is never skipped by age. |
| More than 10 new posts for one profile in one run | Only the newest 10 are announced; the older ones are recorded silently. Change with `MAX_POSTS_PER_RUN`. |
| Discord refuses a post | Its ID is not saved, so it is retried on the next run. |
| One profile fails (blocked, bad token, network) | A warning is logged and the other profiles carry on. The run only turns red if every profile fails. |
| A run is queued while another is running | They run one at a time, so two runs never write the state files together. |

If the job is down for more than 3 days, posts made in the meantime are recorded without being announced.

## Setup

You need: a Discord server you can add a webhook to, this repo on GitHub, and (for Instagram) a Meta developer account.

### 1. Discord webhook

1. In Discord: Channel settings → Integrations → Webhooks → New Webhook.
2. Copy the webhook URL.

**Keep the URL secret.** Anyone with it can post to your channel. If it is ever pasted somewhere public (chat, an issue, a commit), delete the webhook in Discord and create a new one.

### 2. GitHub secrets

Repo → Settings → Secrets and variables → Actions → **New repository secret**. A secret's value can't be read back after saving, only replaced.

| Secret | Required | What it is |
|---|---|---|
| `DISCORD_WEBHOOK_URL` | yes | The Discord webhook URL from step 1 |
| `IG_ACCESS_TOKEN` | for Instagram | The Instagram/Meta access token from step 3 |
| `IG_USER_ID` | no | The Instagram account's numeric ID. Only needed if the automatic lookup fails (see Troubleshooting) |

### 3. Instagram access (Meta developer app)

Instagram blocks anonymous scraping (yt-dlp fails on it), so Instagram uses the **official Instagram API**. That works only for an Instagram account **you own**, and only for that account.

**3a. Make the Instagram account Professional.** In the Instagram app: Settings → Account type and tools → switch to a Professional account (Creator or Business). This is free.

**3b. Create the Meta app.**

1. Go to https://developers.facebook.com and log in with a Facebook account. If it is your first time, register as a developer.
2. **My Apps → Create App.** Give it any name (for example "Discord webhook"). Choose the use case about managing messaging and content on Instagram (if offered an app type, choose Business; if you can't find that use case, choose "Other"). You don't need to link a business portfolio at this point.
3. Open the app dashboard → **Instagram API → API setup with Unified login**. New apps get Unified Login; the older "API setup with Instagram login" is shown as not available for newer apps.

**3c. Give your Instagram account access.**

1. In step 1 of that page ("Configure your app") the configuration called **Instagram API (Unified Login)** should be marked **Selected**. Leave it. Ignore the *Redirect URL* and *Login URL* boxes: they are for apps that send other people through a login page. Click **Preview** on the configuration to see the token type (System-user access token, SUAT) and when it expires.
2. Add your Instagram account as a tester: App dashboard → **App roles → Roles → Add People → Instagram Tester**, enter the Instagram username.
3. Accept the invite on Instagram **on the web**: log in to instagram.com as that account and open https://www.instagram.com/accounts/manage_access/ (Settings → Apps and Websites), then the **Tester Invites** tab. The invite is not in the mobile app.
4. Back on the **API setup** page, in step 2 ("Generate access tokens"), click **Add account**, log in as the Instagram account and allow access. The account appears in the list with its numeric ID (starts with `17841...`).
5. Click **Generate token** next to the account and **copy it immediately**. Meta shows it only once. It starts with `EAA`.
6. Save it as the repo secret `IG_ACCESS_TOKEN`. Don't paste it into chat, issues or commits.

**3d. Leave step 3 ("Configure webhooks") and the "Webhook Subscription" switch alone.** Webhooks make Instagram call a server of yours. This project has no server; it checks every 30 minutes instead.

You stay in **Development mode**. No app review is needed because you only read your own account.

### 4. First run

1. In the repo: **Actions → Check social posts → Run workflow** (branch `main`). Use **Run workflow**, not a **Re-run** button (see Troubleshooting).
2. Open the run, then the step **Check profiles and post new items**. You should see, for each profile, `first run: saved N IDs, posted nothing`. For Instagram you also see `using Instagram account <name>`.
3. The step **Save seen post IDs** commits `state/*.json` to the repo.

This first run records everything silently, including posts made just before it. From then on only new posts are announced. To test, publish a new post and wait up to about 30 minutes (scheduled runs can start 5-15 minutes late).

## Instagram token types

Meta documents three setups. The code picks one from the token's prefix:

| Setup | Token | Host | Needs |
|---|---|---|---|
| **Unified Login** (new Meta apps; what this guide uses) | System-user access token (SUAT), starts with `EAA` | `graph.facebook.com` | Permission `instagram_basic`. **No Facebook Page needed.** |
| Facebook Login | Facebook user or Page token, starts with `EAA` | `graph.facebook.com` | Instagram account linked to a Facebook Page; `instagram_basic` and `pages_show_list` |
| Instagram Login (not available for newer apps) | Instagram user token, starts with `IG` | `graph.instagram.com` | `instagram_business_basic` |

Posts are read with `GET /{instagram-account-id}/media`. For an `EAA` token the account ID comes from, in order:

1. the optional secret `IG_USER_ID`,
2. `/me/assigned_instagram_accounts` (Unified Login: `/me` is the *system user*, not the Instagram account),
3. the Facebook Page linked to the token (Facebook Login).

**Token expiry.** With Unified Login, whether the token expires is set in the configuration (check **Preview** in step 1). System-user tokens default to never expiring; the configuration can instead make them expire after 60 days. When a token stops working the Instagram profile fails with a warning and the other profiles keep working. Generate a new token and update the `IG_ACCESS_TOKEN` secret. This project does not refresh tokens automatically.

The code uses Graph API version `v24.0` (supported by Meta until February 2028 according to Meta's changelog). If it is ever retired, change the version in `InstagramApiClient.cs`.

Meta's docs: https://developers.facebook.com/documentation/instagram-platform/overview and https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login. Meta renames and moves screens often; check those pages if a step above doesn't match.

## Troubleshooting

Warnings look like `::warning title=Failed: instagram-iamchikara::...` in the **Check profiles and post new items** step. The message never contains the token.

| Message or symptom | Cause and fix |
|---|---|
| `Invalid OAuth access token - Cannot parse access token` (code 190) | The secret is not a valid token. Common causes: it was copied incompletely, it is something else from the Meta page (Configuration ID, app ID), or an older version of this code sent an `EAA` token to `graph.instagram.com`. Generate a new token, copy it whole, update `IG_ACCESS_TOKEN`. The code already strips spaces, newlines and quotes. |
| `The access token is invalid or expired` (code 190, other wording) | The token expired or was revoked (for example the app was removed from the business portfolio). Generate a new token and update the secret. |
| `IG_ACCESS_TOKEN is not set.` | The secret is missing or has a different name. It must be exactly `IG_ACCESS_TOKEN` and a *repository* secret. |
| `No Instagram account was found for this token...` | The account isn't shared with the app. Check: it is a Professional account, you accepted the **Tester Invite** on instagram.com, and it was added with **Add account** on the API setup page. Read the *Diagnostics* part of the message (Pages visible, permissions granted). As a shortcut, set the secret `IG_USER_ID` to the account's numeric ID shown next to it on the API setup page. |
| `...several Instagram accounts... none matches` | The token can see more than one account. Set `IG_USER_ID`. |
| Code 10 or 200, "missing a permission" | The token lacks `instagram_basic`. Check the configuration's permissions and generate a new token. |
| `nonexisting field (instagram_business_account)` | The code tried a Facebook-Page lookup that doesn't apply to your token. Harmless if another lookup then succeeds; if it is the final error, see "No Instagram account was found". |
| `caption field not available for this token...` | Informational. Meta marks captions as Facebook-Login-only, so Instagram posts will show a generic title. |
| `Network error calling /... Retrying (n/3)` / `Error while copying content to a stream` | A request was cut off. It is retried up to 3 times. If it keeps failing, re-run later. |
| `yt-dlp failed ...` for YouTube or TikTok | yt-dlp is updated on every run. If a site changed, wait for a yt-dlp release or check https://github.com/yt-dlp/yt-dlp/issues. |
| The run is green but nothing arrives in Discord | A green run doesn't mean every profile worked. Open the step log and read each profile's line. |
| **Save seen post IDs** fails with `rejected ... (fetch first)` | You looked at a **Re-run** of an old run. Re-runs reuse the old code and old state. Start a fresh one with **Run workflow**. The run header shows the commit it used. |
| Scheduled runs stopped | GitHub pauses scheduled workflows after 60 days without repository activity. Re-enable it in the Actions tab. |

Things that are expected:

- `Failed: instagram-...` does not turn the whole run red unless **every** profile fails.
- The very first run of a profile posts nothing.
- Instagram checks read only the newest page of posts after the first run, so a normal run is one request.

## Run locally

Requirements: .NET 9 SDK and yt-dlp (`pip install -U yt-dlp`).

```powershell
$env:DISCORD_WEBHOOK_URL = "<a TEST webhook, not the real one>"
$env:IG_ACCESS_TOKEN = "<token>"      # only needed for the Instagram profile
dotnet run -- --dry-run                # show what would be posted, post nothing, write no state
dotnet run                             # real run; writes state/*.json
```

Run it from the repository root. Don't commit local `state/` changes made while testing against a test webhook unless you want those IDs to count as seen.

### Settings (environment variables)

| Variable | Default | Meaning |
|---|---|---|
| `DISCORD_WEBHOOK_URL` | - | Required unless `--dry-run` |
| `IG_ACCESS_TOKEN` | - | Instagram token (`EAA...` or `IG...`) |
| `IG_USER_ID` | - | Instagram account ID; skips auto-discovery for `EAA` tokens |
| `MAX_POSTS_PER_RUN` | `10` | Max announcements per profile per run |
| `MAX_POST_AGE_DAYS` | `3` | Unseen posts older than this are recorded silently; `0` = off |
| `STATE_DIR` | `state` | Where the per-profile ID lists live |
| `PROFILES_FILE` | `profiles.json` | Profile list |
| `YT_DLP_PATH` | `yt-dlp` | Path to the yt-dlp executable |
| `INSTAGRAM_API_BASE` | per token type | Override the Instagram API host (testing only) |

## Maintenance

- **Add a YouTube or TikTok profile:** add an entry to `profiles.json` (`name`, `platform`, `label`, `urls`). Its first run records existing posts silently. For a YouTube channel use the `/videos` tab (and `/streams` for livestreams).
- **Instagram:** works only for the account that owns the token. `"source": "instagram-api"` in `profiles.json` selects the official API; `label` should match the Instagram username (it is used to pick the account if several are visible).
- **Re-seed a profile silently:** delete its file in `state/`. The next run records all current posts and announces nothing.
- **Rotate a secret:** replace it in Settings → Secrets and variables → Actions.
- **Cost:** a private repo gets 2,000 free Actions minutes a month. Every 30 minutes is about 1,450 runs of roughly a minute each. A public repo has no limit but then `state/` is public too. To change the schedule edit the `cron` line in `.github/workflows/check-posts.yml`.

## Known limits

- Instagram: own account only, and a Meta developer app is needed.
- YouTube lists carry no publish date, so the age rule doesn't apply there.
- TikTok's listing sometimes leaves posts out and later includes them again; the age rule stops those being announced as new.
- Scheduled runs can start 5-15 minutes late.
