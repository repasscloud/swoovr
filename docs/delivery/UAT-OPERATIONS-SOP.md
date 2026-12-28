# UAT operations SOP

Plain-language procedures for running the Swoovr UAT environment day to day. Run every terminal command from your checkout (`cd ~/Developer/wanderconnect-brief`): `gh` takes the repository from it. Written for the owner, who doesn't work on the back end. Every procedure says **what to run**, **what you should see** and **what to do if you see something else**.

Technical detail lives in the [server runbook](../../deploy/vultr-uat/README.md) and [GitHub deployment](UAT-GITHUB-DEPLOYMENT.md). Payments with Stripe test keys: [UAT billing](UAT-BILLING.md). Decisions: D362 (deployment), D363 (staff roles from Entra), D364 (break-glass root admin).

## Contents

1. [How the system fits together](#1-how-the-system-fits-together)
2. [Running a maintenance action (and the tag rule)](#2-running-a-maintenance-action-and-the-tag-rule)
3. [Deploying a new version](#3-deploying-a-new-version)
4. [The break-glass root admin](#4-the-break-glass-root-admin)
5. [Staff access and roles (Microsoft Entra)](#5-staff-access-and-roles-microsoft-entra)
6. [Email](#6-email)
7. [Settings: where each value lives](#7-settings-where-each-value-lives)
8. [Looking at the server directly](#8-looking-at-the-server-directly)
9. [Photos and image processing](#9-photos-and-image-processing)
10. [Feature switches](#10-feature-switches)
11. [Quick reference](#11-quick-reference)

## 1. How the system fits together

```
your Mac ──git tag vX.Y.Z──▶ GitHub ──"Deploy UAT" workflow──▶ builds 6 images (GHCR)
                                     │                          └─▶ SSH as root ──▶ server uat-01 (dedicated)
                                     └─"UAT maintenance" workflow (you start it by hand) ──▶ SSH ──▶ uat-01
```

- **Server `uat-01`** (a dedicated server since 23 November 2026, Debian 13; D391) runs everything in Docker: the API, the member web app (`uat.swoovr.app`), Admin (`admin-uat.swoovr.app`), Keycloak sign-in (`auth-uat.swoovr.app`), the Zammad helpdesk (`helpdesk-uat.swoovr.app`), PostgreSQL, photo screening (`image-moderation`, private) and one virus scanner (`clamav`, private). Cloudflare sits in front.
- **The `swoovr` command on the server** (`/opt/swoovr/swoovr-uat/bin/swoovr`) does every server-side step. GitHub only ever runs that command over SSH.
- **Two GitHub workflows:**
  - **Deploy UAT** runs by itself when you push a version tag (section 3).
  - **UAT maintenance** runs only when you start it, for small jobs that don't deploy anything (section 2).
- **Keycloak** handles every sign-in. Staff sign in with Microsoft (Entra) or, for the root admin only, with email + password + code (sections 4–5).
- **Settings** live in two places: GitHub (secrets and variables) and env files on the server (section 7).

## 2. Running a maintenance action (and the tag rule)

The **UAT maintenance** workflow runs one small action on the server, then stops. It never deploys, migrates, wipes or rolls back anything.

| Action | What it does | When to use it |
| --- | --- | --- |
| `status` | Lists the containers and their health, checked through the web server | "Is everything up?" |
| `history` | Lists the versions deployed, newest last | "What's running, and since when?" |
| `admin-invite` | Emails the break-glass root admin its set-up link again | The set-up email didn't arrive or its link expired (section 4) |
| `admin-finalize` | Gives the root admin role to the break-glass account if it's ready | After the break-glass account has completed set-up and signed in once (section 4) |

### The tag rule (important)

The GitHub environment `uat` holds the SSH key to the server. It only lets runs **from a version tag** (`v*`) use it, so no branch or pull request can reach the server. A maintenance run must therefore **start from a tag**, normally the version currently deployed.

If you start it from `main` instead, it fails straight away with **"The deployment was rejected or didn't satisfy other protection rules."** Nothing ran; start it again from a tag.

**Which tag?** The latest deployed version: see the newest run of **Deploy UAT** in Actions, or `git tag --sort=-v:refname | head -1`. In the commands below it's `v1.0.2`; replace it with the current one.

### From the terminal

```bash
gh workflow run uat-maintenance.yml --ref v1.0.2 -f action=status
gh workflow run uat-maintenance.yml --ref v1.0.2 -f action=history
gh workflow run uat-maintenance.yml --ref v1.0.2 -f action=admin-invite
gh workflow run uat-maintenance.yml --ref v1.0.2 -f action=admin-finalize
```

Then follow it and read the result:

```bash
gh run watch $(gh run list --workflow uat-maintenance.yml --limit 1 --json databaseId -q '.[0].databaseId')
```

### From the GitHub website

1. **Actions** → **UAT maintenance** (left column) → **Run workflow** (right).
2. **Use workflow from:** open the drop-down, switch to the **Tags** tab, pick the deployed version (e.g. `v1.0.2`). Not `main`.
3. **action:** pick the action.
4. **Run workflow**, then open the run. The **summary** at the bottom of the run page lists the results (`SWOOVR_RESULT` lines).

### Reading the result

The summary shows lines such as `root-account=invite-sent` or `initial-admin=granted`. In logs, GitHub shows `***` wherever a secret's value would appear. Because the SSH user secret is `root`, the word "root" itself appears as `***` (for example `***-account=invite-sent`). That is cosmetic.

## 3. Deploying a new version

Merge a `dev` → `main` PR first (merge commit, D559), then run `./scripts/update-release.sh X.Y.Z` from any branch with a clean working tree; it switches to `main` and updates it (D383, D560). It commits `updating to vX.Y.Z` (the version in `Directory.Build.props` and the Keycloak theme) to `main`, tags that commit, pushes the tag, which starts the deploy, and watches the run. It also merges `main` back into `dev` (D560). It fails non-zero if the run fails. Re-running after an interruption resumes; a published tag is never moved. See [VERSIONING.md](VERSIONING.md#releasing).

**Upgrade or refresh.** The repository variable `DEPLOYMENT_MODE` decides, when the run starts:

| Mode | What happens | Use it when |
| --- | --- | --- |
| `upgrade` (normal) | Backup, then new versions of the apps; **all data kept** | Every ordinary release |
| `refresh` | Backup, then **everything is deleted and rebuilt**: databases, Keycloak users, Zammad data and its mail setup, every photo in the R2 bucket | Sign-in/realm changes that need a rebuild, or a deliberate clean start |

```bash
cd ~/Developer/wanderconnect-brief && git checkout main && git pull
./scripts/update-release.sh 1.1.3      # the next version; it sets DEPLOYMENT_MODE=upgrade itself
```

**A refresh is never started with `update-release.sh`:** the script sets `DEPLOYMENT_MODE=upgrade` just before it pushes the tag. A refresh re-runs an existing Deploy UAT run while `DEPLOYMENT_MODE=refresh`. Every step, in order, with every command, is in the **[UAT refresh SOP](UAT-REFRESH-SOP.md)**. After a refresh you set the mode back to `upgrade`, replace the temporary Keycloak admin, set up the break-glass root (section 4) and the Zammad mailbox again, staff sign in again, and testers are re-enrolled.

**If a deployment fails**, the run names the stage. Data is never deleted before a verified backup. See the [runbook "Recovery"](../../deploy/vultr-uat/README.md#recovery); the usual fix is to correct the cause and push a new tag (tags can't be reused or moved).

## 4. The break-glass root admin

There is exactly **one root admin**, and it is deliberately **not** a Microsoft/Entra account (D364). It's the address in the GitHub variable `UAT_INITIAL_ADMIN_EMAIL`, with its own password and authenticator app, so it still works if Entra, the RePass Cloud tenant or Microsoft 365 is down. Use it for emergencies and for root-only tasks. Day-to-day work uses an Entra account with the Admin role (section 5).

### Setting it up (after every refresh, or the first time)

1. **Deploy** (section 3). The run summary shows `root-account=created-invite-sent` and `initial-admin=invite-not-completed`. Every deployment creates the account if it doesn't exist and Keycloak emails it a set-up link, **valid 12 hours**. It never creates a second account.
2. **Open the email** (from Swoovr, `support@swoovr.com`; check junk too). Verify the address, choose a password (at least 12 characters), and scan the QR code with an authenticator app (Microsoft Authenticator, 1Password, etc.). **Keep a backup of the authenticator offline**: this account exists for emergencies.
   - **Email missing or link expired?** Run **`admin-invite`** (section 2). It only resends the email; no redeploy is needed. The summary should show `root-account=invite-sent`. If it still doesn't arrive, see section 6.
3. **Sign in once** at https://admin-uat.swoovr.app using the **email + password form** (not "Sign in with Microsoft"), then the 6-digit code. "Your role can't do this" is expected now.
4. **Run `admin-finalize`** (section 2). The summary should show `initial-admin=granted`. In Admin, choose **Sign in again**; the full workspace appears.

### What the `initial-admin` result means

| Result | Meaning | Do |
| --- | --- | --- |
| `invite-not-completed` | The email's steps aren't finished | Complete the email (step 2); `admin-invite` to resend |
| `unverified-email` / `missing-password-or-authenticator` | Part of the set-up is missing | Same as above |
| `pending-first-sign-in` | Set-up done, but never signed in to Admin | Step 3, then `admin-finalize` |
| `granted` / `already-granted` | Done | Nothing |
| `linked-to-identity-provider` | Someone linked this account to Microsoft; it must stay local | Ask for help; nothing was changed |
| `held-by-another-account` | Another account already has root | Ask for help; nothing was changed |
| `pending-invite` | No account exists yet (address not set?) | Check `UAT_INITIAL_ADMIN_EMAIL`, then deploy |

**Changing the address:** `gh variable set UAT_INITIAL_ADMIN_EMAIL --env uat --body '<address>'`. The next deployment creates the new account and emails it, but root is never moved from an existing holder automatically: `admin-finalize` reports `held-by-another-account` until no root exists, which in practice means after a **refresh**.

## 5. Staff access and roles (Microsoft Entra)

Staff sign in with **Sign in with Microsoft**. Two things in Entra decide what happens (D363):

| In Entra | Effect |
| --- | --- |
| Member of the group **Swoovr UAT** (assigned to the app with Default Access) | May sign in at all |
| Member of **Swoovr UAT Support / Trust & Safety / Admin / Legal / Billing** (each assigned to the app with its app role) | Gets that role in Swoovr |

- **Adding someone:** add them to **Swoovr UAT**, then to the role group they need. Entra lets anyone in *any* assigned group sign in, so always add to Swoovr UAT first as a habit.
- **Changes apply at their next Microsoft sign-in.** Removing someone from a role group removes that role then.
- **Roles granted in Swoovr Admin** (Staff → a person → Internal roles) are separate: Entra never changes or removes them. Roles that came from Entra show as "(managed in Entra)" and can't be edited in Admin.
- **First sign-in for a staff member:** Microsoft, then verify their email by link, then set up an authenticator app (Keycloak shows a QR code). After that first set-up, **sign out and in once more** so the session counts as multi-factor.
- **Helpdesk** (`helpdesk-uat.swoovr.app` → **Swoovr staff sign-in**): only works for staff who already have a role; Swoovr creates their helpdesk access from their roles within a minute. Without a role you get 403.

### Giving someone a role through Entra, step by step (example: Trust & Safety)

Use this when you need to test as Trust & Safety yourself, or when you give the role to someone else. Support, Admin, Legal and Billing work the same way: change the group name and the role value.

1. **App registration** (**Swoovr UAT staff**) → **App roles**: check that `TrustSafety` exists and is enabled, with allowed member types Users/Groups. The **Value** must be exactly `TrustSafety` (case-sensitive). The other values are `Support`, `Admin`, `Legal` and `Billing`.
2. **Security group "Swoovr UAT Trust & Safety"**: add the person as a **direct** member. Roles don't pass through nested groups.
3. **Enterprise app → Users and groups**: check that "Swoovr UAT Trust & Safety" is assigned with the **TrustSafety** role.
4. **Group "Swoovr UAT"** (Default Access): the person must be in it too. Assignment required is Yes, and this group is the one that decides who may sign in.
5. **Sign out of `admin-uat.swoovr.app` and sign in again with Microsoft.** The role only arrives at the next Microsoft sign-in. Then enter the Keycloak one-time code. On a first sign-in there's also the one-off email verification link and the authenticator set-up (see above).
6. **Check it from an Admin session**, not the account you just changed: **Staff accounts** is Admin-only (not in the menu, and refused by the API, for anyone without Admin). Sign in separately as an Entra Admin or the break-glass root admin (section 4), open **Staff accounts** → the person, and the role shows as **Trust & Safety · Managed in Entra**. It can't be edited in Admin. A Trust & Safety-only account not seeing **Staff accounts** is expected, not a failed setup. To take the role away, remove the person from the group; it goes at their next sign-in.

Things to know:

- **Billing** from its group reads billing records and nothing else (D578). For refunds, disputes and the other permissions, the root admin opens **Staff accounts** → the person → **Billing permissions**. Leaving the group removes the role and those permissions at the next sign-in. The root admin can also tick **Billing** there without the group; Entra then never removes it.
- The role belongs to the **staff** account (Microsoft sign-in on `admin-uat`). A **member** account in the member app (`uat.swoovr.app`) is a separate account and never gets staff roles, even with the same email address.
- If your staff account is **linked to your own member test account**, Swoovr treats that as a conflict of interest (D197). Moderation actions against that member are refused ("A conflict of interest keeps you away from this member's records."). Reports and cases about other test accounts work normally, so test with a second member account.
- **Without Entra** (fallback only), on the server: `./bin/swoovr job api-command staff-role grant <subject> trust-safety` (also `support`, `admin`, `business`; Billing has its own command, `billing grant <subject> [permissions]`, D567; `revoke` takes the role away). `<subject>` is the person's staff-realm Keycloak user ID, and they must have signed in once first. A role granted this way is a **Swoovr** grant: Entra never removes it, so take it away again in Admin or with `revoke`. Day to day, use Entra.

## 6. Email

### Who sends what

| Sender | Service | From | Used for |
| --- | --- | --- | --- |
| Keycloak | Postmark (D368, #357) | `support@swoovr.com` | Set-up links, email verification, sign-in emails |
| Swoovr API | Postmark (D368, #357) | `support@swoovr.com` | Member and staff notifications |
| Zammad | Microsoft 365 mailbox (set up by you in Zammad) | the support mailbox | Helpdesk tickets |
| SMS | Mailpit (a catch-all on the server, nothing leaves) | — | Until Twilio SMS is verified |

The service names, sender and Postmark stream are in `env/mail.env` on the server (`SWOOVR_KEYCLOAK_MAIL_SERVICE`, `SWOOVR_API_MAIL_SERVICE`, `SWOOVR_MAIL_FROM`, `SWOOVR_MAIL_POSTMARK_STREAM`). They come from the GitHub `uat` variables `UAT_KEYCLOAK_MAIL_SERVICE`, `UAT_API_MAIL_SERVICE` and `UAT_POSTMARK_MESSAGE_STREAM`, and the token from the secret `UAT_POSTMARK_SERVER_TOKEN`. Twilio and MailerSend remain available by setting the service variables. Open and link tracking are off.

### "An email didn't arrive": the procedure

1. **Look it up in Postmark:** Servers → your server → **Activity**, search for the address. Postmark shows each message's status (processed, delivered, bounced, spam complaint) and the receiving server's reply. That answers most cases without anything else.
2. **Check junk / "Other"** in the receiving mailbox.
3. **Test the sending path** from your Mac. This sends one plain email through exactly the same provider, sender, token and stream that Keycloak uses:
   ```bash
   scripts/uat/mail-test.sh <server IPv4> <your address>
   ```
   - `ACCEPTED by postmark …` → the server and Postmark are fine. Go to step 4.
   - `REFUSED by postmark: HTTP 401` or `ErrorCode 10` → the token is wrong or revoked: update `UAT_POSTMARK_SERVER_TOKEN` (section 7) and deploy.
   - `ErrorCode 400`/`401` (sender signature) → `support@swoovr.com` / swoovr.com is not verified in Postmark.
   - `ErrorCode 406` → Postmark has deactivated that recipient after a bounce or spam complaint: reactivate it in Postmark (Activity → the address → Reactivate).
   - `ErrorCode 412` → the Postmark account is still pending approval and can send only to its own domain.
4. **If the test arrives but the real email didn't**, resend the real one:
   - root admin set-up email → `admin-invite` (section 2);
   - a member's or staff member's verification email → they sign in again; Keycloak offers "resend".
5. **If the resent email still doesn't arrive but the test does**, the receiving provider is filtering that message's content (for example its sign-in link). Postmark's Activity shows the receiving server's reply.

**Note:** "accepted" (HTTP 200, `ErrorCode` 0) means Postmark took the message, not that it reached the inbox.

**History (17 November 2026, #353):** with Twilio Email, iCloud deferred every message ("IPs were throttled by recipient server") because Twilio sends from shared SendGrid IPs; a verification email arrived about 30 minutes late. That is why UAT moved to Postmark (D368).

**swoovr.com DNS** (Cloudflare): mail is hosted in Microsoft 365 (MX). Postmark signs as swoovr.com with its own DKIM record and Return-Path CNAME (verified in Postmark). The older SendGrid DKIM records `s1`/`s2._domainkey` are only needed while Twilio is used. SPF lists only Microsoft (Postmark aligns through its Return-Path domain), DMARC is `p=none`. Use `dig @1.1.1.1 …` to check; some local resolvers return nothing.

## 7. Settings: where each value lives

| Kind | Where | How to change |
| --- | --- | --- |
| Deployment secrets and provider values (SSH, Entra, Didit, R2, Twilio…) | GitHub → Settings → Environments → **uat** | `scripts/uat/setup-github-uat.sh template` writes a private file listing every value with a description; fill it in, then `scripts/uat/setup-github-uat.sh values <file>`; check with `scripts/uat/setup-github-uat.sh status`; delete the file |
| A single variable | same | `gh variable set NAME --env uat --body '<value>'` |
| A single secret | same | `gh secret set NAME --env uat` (paste the value when asked) |
| Upgrade vs refresh | GitHub repository variable `DEPLOYMENT_MODE` | section 3 |
| Values generated on the server (database passwords, data keys, Zammad tokens) | `/opt/swoovr/swoovr-uat/env/*.env` on the server | Never in GitHub; they survive upgrades and refreshes |

A value left **empty** in GitHub keeps whatever the server already has. GitHub changes reach the server at the next deployment.

## 8. Looking at the server directly

Only when a procedure above says so. Everything here is read-only unless stated.

```bash
ssh -i ~/.ssh/swoovr-uat-deploy -o IdentitiesOnly=yes root@<server IPv4>
cd /opt/swoovr/swoovr-uat
./bin/swoovr status        # containers and health
./bin/swoovr history       # deployed versions
./bin/swoovr logs api      # recent logs of one service (api, web, admin, keycloak, zammad-railsserver, …)
exit
```

The full list of server commands is at the top of `deploy/vultr-uat/bin/swoovr` and in the [runbook "Day-2 commands"](../../deploy/vultr-uat/README.md#day-2-commands-on-the-host-exceptional).

## 9. Photos and image processing

Every photo is checked before anyone else can see it:
1. A virus scan (ClamAV), the moment it's uploaded.
2. Automatic checks for nudity, explicit content and known abuse material (`image-moderation`, on the same server, never on the internet).
3. Then one of three things happens: it is approved, sent to the photo review queue in Admin, or refused.

Full detail: [IMAGE-MODERATION-UAT.md](IMAGE-MODERATION-UAT.md).

### Is it working?

Open **Admin → Overview** (Support and Admin see it). The **Image processing** panel says one of:

- **Working normally.** Nothing to do.
- **Photos are waiting longer than usual.** The checks run, but some photos have waited over an hour. *Why photos are waiting* lists the reason in plain words.
- **Not processing photos.** The screening service or the virus scanner isn't answering. Photos stay private and wait; new uploads may be refused with "try again in a few minutes".

A waiting photo is **never** shown to other members, and is never approved because a check failed.

The panel's **Malware signatures** line says when the virus scanner last checked for new virus signatures (D467). It should check every 2 hours.
- **Up to date, last checked … ago.** Nothing to do.
- **Not checked for over 24 hours** or **Not checked for over 4 days.** Files are still scanned and uploads continue, but the scanner may be missing new signatures. On the server run `./bin/swoovr logs clamav` and look for `freshclam failed with exit code` (usually no internet access to the ClamAV mirror). Then check straight away:
  ```bash
  ./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once
  ```
  **You should see** `daily.cld database is up-to-date` (or `updated`). Reload the Overview after a minute: the line says *Up to date*.
- **Unknown.** Normal for a few minutes after the scanner restarts (its first check runs once it has loaded). If it stays, run the same check.

### The malware freshness gate (D497): monitor, check, switch on, switch off, test

This part is written for the Infrastructure, DevOps and CloudOps teams. It assumes you know nothing about how Swoovr works inside. Technical background: "Attachment scanning" and "Freshness gate" in [zammad/OPERATIONS.md](zammad/OPERATIONS.md#attachment-scanning-d336). Decisions: D379 (2-hour checks, 24-hour alert, 96-hour fail-closed), D467 (freshness record and alert), D497 (the gate).

Contents of this part:
- [A. What it is, in plain words](#a-what-it-is-in-plain-words)
- [B. Words and states you'll see](#b-words-and-states-youll-see)
- [C. External monitoring of /health/attachments](#c-external-monitoring-of-healthattachments)
- [D. Every way to check it by hand](#d-every-way-to-check-it-by-hand)
- [E. Is the gate switched on?](#e-is-the-gate-switched-on)
- [F. Switching it on](#f-switching-it-on)
- [G. Switching it off](#g-switching-it-off)
- [H. Testing a hold (safe test on UAT)](#h-testing-a-hold-safe-test-on-uat)
- [I. When it holds for real (incident procedure)](#i-when-it-holds-for-real-incident-procedure)
- [J. Timings](#j-timings)
- [K. Troubleshooting](#k-troubleshooting)

#### A. What it is, in plain words

- Every photo and every support-ticket attachment is virus-scanned by **ClamAV** (the `clamav` service on the server) before anyone else can see it.
- ClamAV can only catch viruses it knows about. Its list of known viruses (the **signatures**) is updated from the internet. A small script inside the `clamav` container (`/opt/swoovr/swoovr-clamav.sh`) asks for new signatures **every 2 hours**.
- After every successful check the script writes a small file, the **marker**: `/var/lib/swoovr-freshness/.swoovr-last-check`. It holds the time of the check (`checked_at`), the signature version (`daily`) and `result=ok`. After a failed check it writes `.swoovr-last-error` instead (`failed_at`, `exit_code`). The API reads these files (read-only) to tell how old the signatures are.
- **24 hours** without a successful check: the signatures are **stale**. This is a warning: scanning still works but may miss new viruses. Somebody should investigate.
- **96 hours (4 days)** without a successful check: the signatures are **expired**. If the **freshness gate** is switched on, Swoovr then **stops trusting** the scanner. This is called **holding**:
  - nothing is sent to the scanner and nothing is treated as clean;
  - new **photo uploads are refused** ("Photos can't be checked right now, so they weren't uploaded. Try again in a few minutes.");
  - new **support-ticket attachments** are kept, private, in quarantine and wait. They are **never** released unscanned. The message itself still goes through;
  - downloads that would need a fresh scan answer 503;
  - files that were already scanned keep their result.
- The gate ends the hold **by itself** once a new successful check has happened **and** the scanner answers a health check. The waiting files are then scanned one by one, as normal. Nothing is passed in bulk.
- The gate is a setting: `Scanning__FreshnessGate__Enabled` in `env/api.env` on the server. It was built switched **off** (`false`). When it's off, freshness is only reported and never blocks anything.

#### B. Words and states you'll see

**Signature state** (`signatures.state` in the JSON; **Malware signatures** in Admin):

| State | Meaning | Admin shows | What to do |
| --- | --- | --- | --- |
| `fresh` | Last successful check less than 24 hours ago | "Up to date, last checked … ago (daily NNNNN)" | Nothing |
| `stale` | 24 hours or more | "Not checked for over 24 hours, …" | Investigate today (section I, steps 1–4). Scanning still works |
| `expired` | 96 hours or more | "Not checked for over 4 days, …" | Urgent. With the gate on, uploads are held (section I) |
| `unknown` | No marker yet, unreadable, or a time in the future | "Unknown, no successful check recorded" (or "Not reported on this server" if the API isn't configured to read a marker) | Normal for a few minutes after `clamav` restarts. If it stays more than 15 minutes, investigate (section I) |

**Gate** (`signatures.gate` in the JSON; **Freshness gate** in Admin):

| Gate | Admin shows | Meaning |
| --- | --- | --- |
| `off` | Off | The setting is `false` (or no scanner is configured). Freshness is reported only; nothing is ever held |
| `armed` | Armed | The setting is `true` and the signatures are fresh or stale. Scanning works normally |
| `holding` | Holding uploads | The setting is `true` and the signatures are expired (or unknown, and the API has been running for 96 hours or more). Photo uploads refused, support files wait |

**Overall status** (`status` in the JSON):

| `status` | HTTP code | Meaning |
| --- | --- | --- |
| `healthy` | 200 | The scanner answers and the gate isn't holding |
| `holding` | 503 | The scanner answers, but the gate is holding (expired signatures) |
| `unhealthy` | 503 | The scanner doesn't answer (ClamAV is down, out of memory, or still loading). This takes priority over `holding` |

**Important:** `stale` and `expired` with the gate **off** still return **200**. A monitor that only looks at the HTTP code will miss them. Use the JSON checks in section C.

#### C. External monitoring of /health/attachments

**URL:** <https://api-uat.swoovr.app/health/attachments> (UAT). Production will have its own address when production exists; use the same rules.

| Setting | Value |
| --- | --- |
| Method | `GET` |
| Authentication | None. It's public and returns no personal data, only counts and times |
| Headers | None needed. The answer is sent with `Cache-Control: no-store`, so every request is a live reading |
| Content type | `application/json` |
| Interval | Every **5 minutes** (1 minute is fine too; every request also asks ClamAV for a health check, which is cheap) |
| Timeout | **15 seconds**. The API itself gives ClamAV at most 5 seconds |
| Alert after | **2 failures in a row**, so a single restart doesn't page anyone |
| Locations | At least two monitoring locations, if your service supports it |

A healthy answer looks like this (a real reading from UAT, 1 December 2026):

```json
{"status":"healthy","scanner":"clamav","waiting":0,"signatures":{"state":"fresh","lastCheckAt":"2026-11-30T23:42:07+00:00","dailyVersion":"28197","lastErrorAt":null,"lastErrorCode":null,"configured":true,"gate":"armed"}}
```

Every field:

| Field | Meaning |
| --- | --- |
| `status` | `healthy`, `holding` or `unhealthy` (section B) |
| `scanner` | The scanner in use. Always `clamav` on UAT |
| `waiting` | Support-ticket files still in quarantine (waiting, being scanned, or retrying). `null` if the database couldn't be asked in time |
| `signatures.state` | `fresh`, `stale`, `expired` or `unknown` (section B) |
| `signatures.lastCheckAt` | Time (UTC) of the last **successful** signature check. `null` if none is recorded |
| `signatures.dailyVersion` | The ClamAV `daily` signature version after that check. It goes up when new signatures arrive |
| `signatures.lastErrorAt` | Time (UTC) of the last **failed** check, or `null`. An old failure followed by a newer successful check is harmless |
| `signatures.lastErrorCode` | `freshclam`'s exit code for that failure |
| `signatures.configured` | `true` when the API is set up to read the marker. `false` means freshness can't be reported at all: treat as a fault |
| `signatures.gate` | `off`, `armed` or `holding` (section B) |

**Alert rules to set up** (most monitoring services can check the HTTP code and look for a word or JSON value in the body):

| Priority | Condition | Means | Response |
| --- | --- | --- | --- |
| **Critical** | HTTP code isn't 200 **and** body contains `"status":"unhealthy"`, or no answer/timeout | The virus scanner is down. Photos and support files can't be scanned | Section I, step 2 onwards ("scanner not answering") |
| **Critical** | Body contains `"status":"holding"` (HTTP 503) | Signatures are 4 days old and the gate is holding. Photo uploads are refused | Section I |
| **Critical** | Body contains `"state":"expired"` | Signatures 4+ days old. If the gate is off, scanning continues with old signatures | Section I |
| Warning | Body contains `"state":"stale"` | No successful check for 24 hours | Section I, today |
| Warning | Body contains `"state":"unknown"` for more than 15 minutes | No readable marker | Section I |
| Warning | Body contains `"configured":false` | API can't see the marker at all | Section K |
| Warning (optional) | Body contains `"gate":"off"` | The gate has been switched off. Only expected when somebody did it on purpose (section G) | Ask who changed it and why |
| Info (optional) | `waiting` stays above 0 for more than 30 minutes | Support files aren't being cleared | Section I |

If your service only supports one check, use: **HTTP code must be 200 AND body must contain `"state":"fresh"`**. That catches every problem above (stale, expired, unknown, holding, scanner down), at the cost of not telling them apart.

To test your monitor's alert without breaking anything, follow section H: it makes the endpoint return 503 `holding` for a few minutes.

To read the endpoint yourself from any computer:

```bash
curl -s -w '\nHTTP %{http_code}\n' https://api-uat.swoovr.app/health/attachments
```

**You should see** the JSON above and `HTTP 200`.

#### D. Every way to check it by hand

1. **Admin → Overview** (the home page; Support and Admin staff see it) → **Image processing** panel: the **Malware signatures** and **Freshness gate** lines. When the state isn't fresh, or the gate is holding, a help line under them explains what is happening and when the updater last failed.
2. **Admin → Support requests → Integration health**: "Freshness gate: off / armed / holding uploads". When holding it adds "New files wait until the signatures are updated and the scanner answers."
3. **The health URL** (section C).
4. **On the server** (section 8 tells you how to connect):
   ```bash
   cd /opt/swoovr/swoovr-uat
   # the marker files, exactly as the API reads them
   ./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-check
   ./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-error   # "No such file" = no failure recorded: good
   # the setting
   grep FreshnessGate env/api.env
   # the API's freshness messages (last 200 lines of the log)
   ./bin/swoovr logs api | grep -i -E 'freshness|malware s'
   # the scanner's own log: signature checks and failures
   ./bin/swoovr logs clamav | grep -i -E 'freshclam|swoovr-clamav|daily'
   ```
   **You should see** in the marker `checked_at=` with a time less than 2 hours ago (UTC), `daily=` a number, and `result=ok`.

**The API log messages and what they mean** (each is written once, when the state changes, not repeatedly):

| Message starts with | Level | Meaning |
| --- | --- | --- |
| `Malware signature freshness is stale` / `expired` / `unknown` | Warning | The state changed to that. The line includes the last check time, its age in hours, the last updater error and whether the gate is on |
| `Malware signatures are fresh again` | Information | Back to fresh |
| `Malware scanning is held by the freshness gate (D497)` | Warning | The gate has started holding |
| `Malware scanning resumed (D497)` | Information | The hold has ended; waiting files are being scanned |

The API also re-reads the marker every 15 minutes in the background, so these messages appear even if nobody opens a page.

#### E. Is the gate switched on?

Any one of these tells you:
- Admin → Overview → **Freshness gate** says **Armed** or **Holding uploads** (on) or **Off**.
- The health URL shows `"gate":"armed"` / `"holding"` (on) or `"gate":"off"`.
- On the server: `grep FreshnessGate env/api.env` shows `Scanning__FreshnessGate__Enabled=true` (on) or `=false` (off).

If the file and Admin disagree, the API was not recreated after the file was changed. Run `./bin/swoovr compose up -d --force-recreate api`.

#### F. Switching it on

Needs release **v1.3.19 or later** on UAT (section 3). Run on the server as root.

1. Connect and go to the stack folder:
   ```bash
   ssh -i ~/.ssh/swoovr-uat-deploy -o IdentitiesOnly=yes root@<server IPv4>
   cd /opt/swoovr/swoovr-uat
   ```
2. Look at the current value:
   ```bash
   grep FreshnessGate env/api.env
   ```
   **You should see** `Scanning__FreshnessGate__Enabled=false`. The v1.3.19 deployment added this line. If there is no line at all, the release isn't deployed: stop and deploy it first. If it already says `true`, the gate is already on: go to step 5.
3. **Before switching on, make sure the signatures are fresh** (section D). If they are expired, the gate would start holding the moment it's switched on: fix the signatures first (section I).
4. Change the value and restart the API with it:
   ```bash
   sed -i 's/^Scanning__FreshnessGate__Enabled=false$/Scanning__FreshnessGate__Enabled=true/' env/api.env
   grep FreshnessGate env/api.env                   # must now say =true
   ./bin/swoovr compose up -d --force-recreate api
   ./bin/swoovr status                              # wait until api is healthy (about a minute)
   ```
5. Check (section E): Admin and the health URL both say **armed**, and the health URL says `"status":"healthy"`.
6. Leave the server: `exit`.

The setting **stays** through later deployments: each deployment only **adds** settings that are missing from `env/api.env` and never changes a value that is already there. A **refresh** (wipe and rebuild, [UAT refresh SOP](UAT-REFRESH-SOP.md)) also keeps `env/api.env`; check with step 2 afterwards anyway.

#### G. Switching it off

Switching it off means uploads are never held for old signatures again: files are scanned with whatever signatures ClamAV has, however old. **On UAT** that is the operator's call. **In production** it needs the owner's approval and a note in the incident record, because it overrides the D379 fail-closed rule.

1. Connect and go to the stack folder (section F, step 1).
2. Change the value and restart the API with it:
   ```bash
   sed -i 's/^Scanning__FreshnessGate__Enabled=true$/Scanning__FreshnessGate__Enabled=false/' env/api.env
   grep FreshnessGate env/api.env                   # must now say =false
   ./bin/swoovr compose up -d --force-recreate api
   ./bin/swoovr status                              # wait until api is healthy
   ```
3. Check (section E): Admin → **Freshness gate** says **Off**, and the health URL says `"gate":"off"`. If the scanner answers, `status` is `healthy` (200), **even if** the signatures are still stale or expired. Your monitor's `state` checks (section C) still alert in that case, which is intended.
4. **What happens to anything that was held:** photo uploads work again straight away. Support files that were waiting are scanned on the support worker's next pass (each waiting file is retried 5 minutes after it was last held, so all within about 5 minutes).
5. Leave the server: `exit`.

Don't delete the line instead of setting it to `false`: the next deployment would only add it back as `false`, but it's clearer to keep it visible.

To switch it back on, follow section F.

#### H. Testing a hold (safe test on UAT)

Use this to prove the gate works, and to test your monitoring alert (section C). **Expect photo uploads on UAT to be refused for the few minutes the test runs.** Never do this on production.

1. **Make sure the gate is on and armed** (sections E and F).
2. **Fake a 4-day-old check.** This overwrites the marker with an old date. Use any date at least 4 days before today:
   ```bash
   cd /opt/swoovr/swoovr-uat
   ./bin/swoovr compose exec clamav sh -c 'printf "checked_at=2026-11-20T00:00:00Z\ndaily=0\nresult=ok\n" > /var/lib/swoovr-freshness/.swoovr-last-check'
   ./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-check   # shows the old date
   ```
3. **Wait about a minute.** The API keeps its reading for 60 seconds.
4. **Check every one of these:**
   - Admin → Overview: **Malware signatures** "Not checked for over 4 days", **Freshness gate** "Holding uploads", and the help line says uploads are held.
   - Admin → Support requests → Integration health: "Freshness gate: holding uploads".
   - <https://api-uat.swoovr.app/health/attachments> returns **HTTP 503** with `"status":"holding"`, `"state":"expired"`, `"gate":"holding"`.
   - Your external monitor raises its **holding** alert (after its 2-failures rule, so up to ~10 minutes at a 5-minute interval).
   - Uploading a profile photo on <https://uat.swoovr.app> is refused with "Photos can't be checked right now…".
   - A file attached to a support ticket stays **waiting** (the `waiting` count goes up) and is **never** marked clean.
   - `./bin/swoovr logs api | grep -i 'held by the freshness gate'` shows the warning.

   **If any of these doesn't happen:** write down which one, end the test (step 5), and raise a GitHub issue. Don't switch the gate on in production until it's fixed.
5. **End the hold.** Run a real signature check, which writes a fresh marker:
   ```bash
   ./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once
   ./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-check   # checked_at = now (UTC), result=ok
   ```
   **You should see** freshclam's output ending with `daily.cld database is up-to-date` (or `updated`). If it ends with `swoovr-clamav: freshclam failed with exit code N`, the server can't reach the ClamAV mirror: see section I.
6. **Wait for the gate to resume.** The gate only checks the scanner again when a scan is attempted. The support-file worker attempts one every 15 seconds, so the hold normally ends **by itself within about 2 minutes** (60 seconds for the reading to refresh, plus up to 30 seconds between scanner health checks). Uploading a photo makes it happen straight away. Until then Admin still shows **Holding uploads**: that is expected.
7. **Check it's back:** Admin says **Armed** and **Up to date**; the health URL returns **200** `"status":"healthy"`, `"gate":"armed"`; the API log shows `Malware scanning resumed (D497)`; your monitor clears; a photo upload works; the waiting support file is scanned within about 5 minutes and `waiting` goes back to 0.
8. Leave the server: `exit`.

If step 5 is forgotten, `clamav` writes a real marker at its next 2-hourly check anyway, so UAT can't stay stuck for more than about 2 hours.

#### I. When it holds for real (incident procedure)

Use this when the monitor alerts, or Admin shows stale, expired, unknown or holding. Work through the steps in order.

1. **Note the time and what the health URL says.** Copy the whole JSON into the incident record.
2. **Connect to the server** (section F, step 1) and check that the services are running:
   ```bash
   ./bin/swoovr status
   ```
   If `clamav` isn't running or healthy: `./bin/swoovr compose up -d clamav`, then wait. ClamAV needs **up to 10 minutes** to load its signatures after a start, and about 4 GB of memory. Note: the container can say "healthy" after the scanner inside it has died (for example out of memory); the health URL's `"status":"unhealthy"` is the reliable signal. In that case restart it: `./bin/swoovr compose restart clamav`.
3. **Read why the signature check fails:**
   ```bash
   ./bin/swoovr logs clamav | grep -i -E 'freshclam|swoovr-clamav|error|fail'
   ./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-error
   ```
   The usual cause is that the server can't reach the ClamAV mirror over HTTPS (outbound firewall, DNS, mirror outage, or the mirror rate-limiting the server). Fix the network first.
4. **Run a check now** instead of waiting up to 2 hours:
   ```bash
   ./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once
   ```
   **You should see** `daily.cld database is up-to-date` (or `updated`). If it fails again, go back to step 3.
5. **Wait for the hold to end by itself** (section H, steps 6–7): normally within about 2 minutes of a successful check. Confirm Admin says **Armed**, the health URL says `healthy`, and `waiting` falls to 0.
6. **Waiting photos:** members whose uploads were refused need to try again; nothing was stored. Photos that were already waiting for checks are handled by "When photos are waiting or not processing", below.
7. **Only if it can't be fixed and the business needs uploads back** (production: owner approval only): switch the gate off (section G), record why, and switch it back on (section F) as soon as the signatures are fresh.
8. Close the incident with: the start and end times, the cause, the commands run, and the health URL's JSON after recovery.

**If it's holding but the signatures say `unknown`** (not `expired`): the marker is missing or unreadable, and the API has been running for 96 hours or more. Check the marker exists (section D). After a fresh deployment or an API restart this can't happen for 96 hours, because the count restarts with each API start (a DEFAULT in D497). A `check-once` writes a marker and ends it.

#### J. Timings

| What | How often / how long |
| --- | --- |
| ClamAV signature check (`clamav` service) | Every 2 hours (`FRESHCLAM_CHECKS=12`). The first one runs once ClamAV has loaded after a start |
| Stale | 24 hours since the last successful check |
| Expired (gate holds, if on) | 96 hours since the last successful check |
| API re-reads the marker | Cached for 60 seconds; also re-read every 15 minutes in the background |
| Scanner health check while holding | At most every 30 seconds, and only when a scan is attempted |
| Support-file worker | Every 15 seconds (sooner when a file arrives) |
| A held support file is retried | 5 minutes after it was held |
| Health URL's own scanner check | Up to 5 seconds |
| Unknown marker holds after | 96 hours of API uptime (count restarts with each API start) |

#### K. Troubleshooting

| You see | Likely cause | Fix |
| --- | --- | --- |
| `env/api.env` says `true` but Admin says **Off** | The API wasn't recreated after the change | `./bin/swoovr compose up -d --force-recreate api` |
| No `FreshnessGate` line in `env/api.env` | Release older than v1.3.19 | Deploy v1.3.19 or later (section 3) |
| Still **Holding** more than 3 minutes after a successful `check-once` | The scanner doesn't answer its health check, or the marker didn't change | Check `cat` of the marker (section D) shows today's time; check the health URL's `status` (if `unhealthy`, restart `clamav`, section I step 2); upload a photo to force a check |
| `"configured":false` | The API isn't set up to read the marker (`Attachments__Scanning__FreshnessMarkerPath` missing) or the `clamav-freshness` volume isn't mounted | Compare with `deploy/vultr-uat/compose.yaml`; deploy again |
| `unknown` that doesn't clear | The marker was never written (ClamAV never finished loading, or every check failed) | Section I, steps 2–4 |
| `check-once` says `freshclam failed with exit code N` | No route to the ClamAV mirror, or the mirror refused | Section I, step 3. Repeated checks in a short time can get the server rate-limited by the mirror: don't loop it |
| Monitor shows 503 but Admin looks fine | Admin was opened less than a minute after the change (60-second cache), or ClamAV briefly restarted | Reload after a minute; check `./bin/swoovr status` |
| `lastErrorAt` is set but `state` is `fresh` | An earlier check failed and a later one succeeded | Nothing to do; it's history |

### When photos are waiting or not processing

1. Note the reason shown on the panel.
2. On the server (section 8):
   ```bash
   ./bin/swoovr status                              # is image-moderation / clamav running and healthy?
   ./bin/swoovr job api-command media pending-report  # the same counts and reasons as the panel
   ```
   **You should see** both services listed as healthy. If one isn't, run `./bin/swoovr logs image-moderation` (or `clamav`). Its first start takes up to 10 minutes while it loads.
3. If the reason mentions **Project Arachnid** (known-content check): check that the GitHub secrets `UAT_ARACHNID_USERNAME` and `UAT_ARACHNID_PASSWORD` are right, then deploy again. **Never** switch this check off.
4. Once the panel says *Working normally* again, check the waiting photos straight away instead of waiting for the hourly retry:
   ```bash
   ./bin/swoovr job api-command media rescreen --pending
   ```
   **You should see** "N pending photos are due now". The panel's numbers fall within a minute or two.

### Setting the Project Arachnid secrets (photo known-content checks)

Run these from your checkout on your Mac (they work in zsh and bash). Each line waits for you to type or paste the value. The password isn't shown on screen, and nothing goes into your shell history or onto the command line.

```bash
printf 'Arachnid username: '; read -r ARACHNID_USER; printf '%s' "$ARACHNID_USER" | gh secret set UAT_ARACHNID_USERNAME --env uat; unset ARACHNID_USER
printf 'Arachnid password: '; stty -echo; read -r ARACHNID_PASS; stty echo; echo; printf '%s' "$ARACHNID_PASS" | gh secret set UAT_ARACHNID_PASSWORD --env uat; unset ARACHNID_PASS
```

**You should see** `✓ Set Actions secret UAT_ARACHNID_USERNAME for …` and the same for the password. Check with:

```bash
gh secret list --env uat | grep ARACHNID
```

You should see both names with today's date. The values are never shown. The new values reach the server at the next deployment. To change a value later (for example after rotating the password), run the same line again.

Remove the four settings the old Vultr/Cloudflare image setup used (D384). Three are secrets and one is a variable:

```bash
for name in UAT_SCREENING_API_KEY UAT_MEDIA_PIPELINE_SERVICE_TOKEN UAT_MEDIA_PIPELINE_UPLOAD_SIGNING_KEY; do gh secret delete "$name" --env uat; done
gh variable delete UAT_SCREENING_BASE_URL --env uat
```

A "not found" message just means it was already gone. Do this once the D384 release is merged; deleting them earlier does no harm either.

### Clearing photos that are stuck "being checked"

Use this after the first D384 deployment (photos that were stuck before it), and any time the Overview panel showed *Not processing photos* and has now gone back to *Working normally*.

1. In Admin → Overview, check that *Image processing* says **Working normally**, and both services say **Answering**. If not, fix that first ("When photos are waiting or not processing", above). Re-checking against a broken service only records another failed attempt.
2. Connect to the server (section 8):
   ```bash
   ssh -i ~/.ssh/swoovr-uat-deploy -o IdentitiesOnly=yes root@<server IPv4>
   cd /opt/swoovr/swoovr-uat
   ```
3. See what is waiting, and why:
   ```bash
   ./bin/swoovr job api-command media pending-report
   ```
   **You should see** `Image processing: …`, the number of pending photos, and one line per reason. Before D384 the usual reason is `http-404`.
4. Re-check every waiting photo now, instead of at its next hourly retry:
   ```bash
   ./bin/swoovr job api-command media rescreen --pending
   ```
   **You should see** `Media rescreen: N pending photos are due now; …`. To re-check only photos with one reason, add it, for example `media rescreen --pending --reason http-404`.
5. Wait two or three minutes, then run step 3 again. **You should see** the pending number fall to 0, or close to it. In Admin, the photos are now approved, or waiting in the photo review queue (`/media`).
6. Type `exit` to leave the server.

**What this does and doesn't do:** it only moves each waiting photo's next check to "now". It never approves, rejects or shows a photo by itself; every photo still goes through the virus scan, the automatic checks and the normal rules.

**If the number doesn't fall:** run step 3 again and read the reason. Photos whose member account is locked, suspended or being deleted are *paused* on purpose. They are listed on their own line ("Paused with their account"), not in the pending number, and never make the panel look unhealthy. Any other reason: see "When photos are waiting or not processing", above.

### After the first deployment of D384 (once)

Full detail: "Owner steps for the first deployment" in [IMAGE-MODERATION-UAT.md](IMAGE-MODERATION-UAT.md). In order:
1. Set the Arachnid secrets and remove the four old settings (above).
2. Release. Make the new `swoovr-screening` package public when the deploy asks (section 3), then re-run the job.
3. Clear the photos that were stuck (above).
4. After 7 healthy days, retire the old Vultr image servers and Cloudflare image Workers, using that page's checklist (issue 396).

### Switching UAT to the Swoovr ClamAV image (D395, D550, once)

**Why:** UAT's virus scanner still runs the Debian-based `clamav/clamav` image (D336), which a scan found with 9 Critical and 101 High known vulnerabilities in its Debian packages (#230). The owner chose (D395) Swoovr's own image instead: ClamAV 1.5.4 on Alpine 3.24.4, built from `containers/clamav/Dockerfile`. Localhost already uses it (`compose.local.yaml`). UAT can't use it until the image is published, because the server pulls every image from a registry. Until you do this, nothing changes on UAT.

**What changes for the scanner:** the same ClamAV version, settings, port, limits and freshness checks (D467). It runs as an unprivileged user (UID 1000) instead of root. Its signature database volume keeps working as it is (the Debian image used the same UID). Only the freshness-marker folder needs its owner changed once (step 4).

1. **Enable the build workflow.** In a pull request: move `containers/clamav/clamav-image.workflow.yml` to `.github/workflows/clamav-image.yml` (it is parked outside `.github/workflows` while disabled, D557), remove the leading `# ` from its workflow lines (keep the explanatory header comments), and add `'.github/workflows/clamav-image.yml'` to `ENABLED_WORKFLOWS` in `scripts/check_design.py`. Run `./scripts/check.sh`, merge.
2. **Build and publish.** GitHub → **Actions** → **ClamAV image** → **Run workflow** (from `main`). It builds amd64 and arm64, scans with Grype, and **stops without publishing** if it finds a fixable Critical or High vulnerability. It then pushes `ghcr.io/repasscloud/swoovr-clamav:1.5.4-<commit>` with its SBOM, provenance and a GitHub attestation. **You should see** a run summary with a line `SWOOVR_CLAMAV_IMAGE=ghcr.io/repasscloud/swoovr-clamav@sha256:…`. Copy it.
3. **Make the package public** (first run only): GitHub → your organisation → **Packages** → `swoovr-clamav` → **Package settings** → **Change visibility** → Public (as for `swoovr-screening`, issue 396). Check the attestation from your own machine:
   ```bash
   gh attestation verify oci://ghcr.io/repasscloud/swoovr-clamav@sha256:<digest> --owner repasscloud
   ```
   **You should see** `Verification succeeded!`.
4. **Hand the freshness folder to the new user**, on the server, while the old scanner is still running (it keeps working; root can still write there):
   ```bash
   cd /opt/swoovr/swoovr-uat
   ./bin/swoovr compose exec clamav chown 1000:1000 /var/lib/swoovr-freshness
   ./bin/swoovr compose exec clamav stat -c '%u:%g %n' /var/lib/swoovr-freshness /var/lib/clamav
   ```
   **You should see** `1000:1000` for both folders. (On a refresh the volumes are new and already owned correctly.)
5. **Pin it.** In a pull request, replace the `SWOOVR_CLAMAV_IMAGE=` line in `deploy/vultr-uat/thirdparty.env` with the line from step 2, and its comment with "Swoovr ClamAV 1.5.4 on Alpine 3.24.4 (D395, D550), built by clamav-image.yml run <number>". Add the run's SBOM and scan report to a new folder under `docs/delivery/supply-chain/` (like `swoovr-clamav-1.5.4/`). Merge.
6. **Deploy** as usual (section 3). The scanner restarts with the new image: files and photos wait for a minute or two while clamd loads its signatures, as on any restart.
7. **Check it**, on the server:
   ```bash
   ./bin/swoovr compose exec clamav clamd --version
   ./bin/swoovr compose exec clamav id
   ./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once
   ./bin/swoovr status
   ```
   **You should see** `ClamAV 1.5.4/<daily version>/…`, `uid=1000(clamav) gid=1000(clamav)`, `daily.cld database is up-to-date` (or `updated`), and `clamav` healthy. Then Admin → **Overview** → **Image processing** says *Working normally* and **Malware signatures** says *Up to date* within a few minutes.

**If it goes wrong:** roll back with the previous release (`./bin/swoovr rollback --to vX.Y.Z`, section 3) or revert the `thirdparty.env` line and deploy. The signature volume works with either image. **If the marker never updates** (Malware signatures says *Not checked* after 2 hours, and `./bin/swoovr logs clamav` shows `Permission denied` for `/var/lib/swoovr-freshness`), step 4 was missed: run `./bin/swoovr compose run --rm --no-deps --user 0:0 --entrypoint chown clamav -R 1000:1000 /var/lib/swoovr-freshness`, then `./bin/swoovr compose restart clamav`.

## 10. Feature switches

Some features are built but only work where they have been switched on. A **switch** is a setting the API reads when it starts. This section lists the ones you are most likely to be asked about, in plain words. Decisions: D525, D527, D539, D523, D532 and D540 (Privacy Notice 0.26).

### How a switch is written and where it lives

- **Two spellings, one setting.** In the code and the decisions a switch is written with colons, for example `Profiles:Voice:Enabled`. In the server's settings files and in `compose` files the colons become **two underscores**: `Profiles__Voice__Enabled`. They are the same setting.
- **On or off.** `"true"` switches a feature on; `"false"`, or leaving the line out, switches it off (unless the table says otherwise).
- **Locally** (your own computer): `compose.local.yaml`, section `api` → `environment`. Run `./scripts/docker-local.sh up` again after changing it.
- **UAT:** `deploy/vultr-uat/compose.yaml` (section `api` → `environment`) for switches that are the same on every UAT server, or `/opt/swoovr/swoovr-uat/env/api.env` on the server for values that belong to that server only. A change in the repository reaches UAT at the next deployment (section 3). After editing `api.env` on the server, recreate the API so it reads the new value (`./bin/swoovr compose up -d api`).
- **Production:** the production environment's API settings, set the same way as `api.env`. There is no production deployment yet; the defaults below are what production gets unless someone sets a value.

### The production guard (Privacy Notices 0.26 and 0.27)

Locally and in UAT, the member features below are on so they can be tried (D321). Production is different: **the API refuses to start** if one of them is switched on before the Privacy Notice that describes it is in force. Voice introductions, bot request conversations and social links are described by **0.26, in force from 3 December 2026** (D540). Report images, post-meet-up feedback, recent activity, reminders while away and Photo Verified reverification are described by **0.27, in force from 6 December 2026** (D553). With the notice in force, production may switch them on; before its date, or with an older notice, the API stops at start-up with a message such as `notice-required:Profiles:Voice:Enabled`. That message names the switch: either switch it off or wait for the notice. UAT is never blocked by this guard.

### The switches

| Switch (as in the code) | Settings file spelling | What it does | Local | UAT | Production default | Guard |
| --- | --- | --- | --- | --- | --- | --- |
| `Profiles:Voice:Enabled` | `Profiles__Voice__Enabled` | Voice introductions (D525): members can record a short voice clip for their profile. It is checked for malware and listened to by our team before anyone else can hear it, and plays only in the modes the member chooses. Off: members can't add one and no clip is played. | on | on | **off** (no value set) | Needs notice 0.26 in force |
| `Bots:Handoff:Conversation:Enabled` | `Bots__Handoff__Conversation__Enabled` | Bot requests as a conversation (D527): when a member asks a Swoovr bot to pass a question to the team, the messages they send in that bot chat while the request is open also reach the team, and the team's replies (labelled "Swoovr team") come back into the chat. Off: only the first question is shared (the 0.25 behaviour). It only matters when `Bots:Handoff:Enabled` is also on. | on | on | **off** (no value set) | Needs notice 0.26 in force |
| `Bots:Handoff:Photos:Enabled` | `Bots__Handoff__Photos__Enabled` | Photos in a bot request (D556): while a request that shares follow-ups is open, a photo the member sends in that bot chat goes to the team through the report-image checks (quarantine, malware, screening) and opens for staff on the request page only. 10 a day. Off: photos aren't passed on ("Only text goes to the Swoovr team"). It only matters when `Bots:Handoff:Conversation:Enabled` is also on. | on | on | **off** (no value set) | Needs notice 0.27 in force (from 6 December 2026, D553) |
| `Profiles:SocialLinks:Enabled` | `Profiles__SocialLinks__Enabled` | Social links and websites on profiles (D539): members can add Instagram, LinkedIn, a personal website and so on. Staff open and approve each link before it shows. Off: members can't add or change links and no link shows on any profile. | on | on | **off** (no value set) | Needs notice 0.26 in force |
| `Profiles:SocialLinks:ReviewDays` | `Profiles__SocialLinks__ReviewDays` | How often an approved link comes back for another look (Q222.2 A: every 12 months). After this many days since its last approval, a link appears under **Admin → Social links → Re-review due**. It stays visible while it waits. | `365` | `365` | **365** (also when no value is set) | None (a number, not a feature) |
| `Meetups:Feedback:Enabled` | `Meetups__Feedback__Enabled` | Private post-meet-up safety feedback (D543): after an accepted meet-up, each member is asked once, privately, how it went. "Something felt off" answers appear in **Admin → Meet-up feedback** for Trust & Safety. Off: nobody is asked and members can't answer; answers already given stay in Admin. | on | on | **off** (no value set) | Needs notice 0.27 in force (Q226) |
| `Explore:Activity:Enabled` | `Explore__Activity__Enabled` | Recent activity and activity filters (D544): members can choose to show a broad recent-activity band (last day, week or month) and to be included in Explore's activity filter (Online now, Active in the last 24 hours to 30 days). Both are off for each member until they turn them on. Off: nothing is recorded, no band shows and every activity filter shows everyone. | on | on | **off** (no value set) | Needs notice 0.27 in force (Q227) |
| `Notifications:Inactivity:Enabled` | `Notifications__Inactivity__Enabled` | Reminders while a member is away (D545): after 30, 60, 90 and 180 days without using Swoovr, a member still shown in a mode gets one private reminder each that they can pause their profile. Members can turn them off in Notifications. Nothing is ever paused automatically. Off: no reminder is sent and the switch is hidden. | on | on | **off** (no value set) | Needs notice 0.27 in force (Q228) |
| `Verification:PhotoVerified:Reverification:Enabled` | `Verification__PhotoVerified__Reverification__Enabled` | Photo Verified reverification (D546): Support or Admin can ask a Photo Verified member to verify again (from their Admin page or a photo or impersonation case). The member gets a private notice, 14 days and one appeal (Admin → Appeals → Photo Verified); with neither, the badge ends. Off: staff can't ask, members see nothing new and nothing lapses. Needs `Verification:PhotoVerified:Enabled` too. | on | on | **off** (no value set) | Needs notice 0.27 in force (Q229) |
| `GoogleMaps:Enabled` | `GoogleMaps__Enabled` | Google Maps place previews for Support and Admin (D523): staff can look up a place on Google Maps while adding or checking a Swoovr place. Needs `GoogleMaps__ApiKey` as well. | off | off (`api.env`: `false`) | **off** | Stays off until the legal question on #820 is answered |
| `Places:Photos:GoogleRehostAllowed` | `Places__Photos__GoogleRehostAllowed` | Whether a photo previewed from Google may be kept as a place's cover picture (D532). Off: staff can still upload their own authorised cover photo. | off | off (`api.env`: `false`) | **off** | Stays off until the legal question on #820 is answered |

Notes:
- **ReviewDays:** leaving it unset means 365. `0` (or a negative number) switches periodic re-review **off**; links are then looked at again only when someone reports them or the member appeals. Any other number is the number of days.
- **Google Maps:** the two Google settings are off everywhere by default. Don't switch them on in UAT or production until the owner says the Google terms question on #820 is settled.
- **Report images** (`Reports:Attachments:Enabled`, D517) are described by notice 0.27 (Q217 A, D553), so production may switch them on from 6 December 2026. Local and UAT keep them on.
- **Photos in a bot request** (Q224, #896) are in notice 0.27 too, but the feature isn't built yet, so there is no switch to set.

### Checking what a server is using

On the UAT server, from `/opt/swoovr/swoovr-uat`:

```sh
grep -E 'Voice|Handoff|SocialLinks|Meetups|Activity|Inactivity|GoogleMaps|GoogleRehost' env/api.env
./bin/swoovr compose exec api printenv | grep -E 'Voice|Handoff|SocialLinks|Meetups|Activity|Inactivity|GoogleMaps|GoogleRehost'
```

You should see each switch with the value from the table. If the second command shows a different value from the first, `deploy/vultr-uat/compose.yaml` sets it (that file wins); change it there and deploy.

## 11. Quick reference

| I want to… | Do |
| --- | --- |
| Deploy a normal release | Merge `dev` into `main` by PR, then `./scripts/update-release.sh X.Y.Z` with a clean working tree (section 3) |
| Wipe and rebuild UAT | Follow the [UAT refresh SOP](UAT-REFRESH-SOP.md) from top to bottom |
| Resend the root admin's set-up email | Maintenance `admin-invite` **from the tag** (section 2) |
| Give the root admin role | Maintenance `admin-finalize` **from the tag** after the account signed in once |
| Give someone a staff role | Add them directly to Swoovr UAT + the role group in Entra, then they sign out and in (section 5, step by step) |
| Check an email problem | `scripts/uat/mail-test.sh <server IPv4> <address>` (section 6) |
| See what's running | Maintenance `status` / `history` |
| Change a setting | Section 7, then deploy |
| Switch voice introductions, bot request conversations or social links on or off, or change the social-link re-review interval | Section 10 |
| Check image processing | Admin → Overview → *Image processing*, or `./bin/swoovr job api-command media pending-report` (section 9) |
| Re-check waiting photos now | `./bin/swoovr job api-command media rescreen --pending` on the server (section 9, "Clearing photos that are stuck") |
| Set or change the Arachnid secrets | Section 9, "Setting the Project Arachnid secrets" |
| Monitor the virus scanner from outside | `GET https://api-uat.swoovr.app/health/attachments`: alert unless HTTP 200 **and** `"state":"fresh"` (section 9, "The malware freshness gate", C) |
| Check whether the freshness gate is on | Admin → Overview → *Freshness gate*, or `grep FreshnessGate env/api.env` on the server (section 9, E) |
| Switch the freshness gate on / off | Section 9, "The malware freshness gate", F / G |
| Test the freshness gate | Section 9, "The malware freshness gate", H |
| Signatures stale/expired, or uploads held | Section 9, "The malware freshness gate", I |
