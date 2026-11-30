# Zammad operations guide

Local evidence only. UAT/production hosting, the real support mailbox and DNS are the owner's and have not been exercised.

## Local start

```sh
./scripts/local-platform.sh up --reuse          # Swoovr platform (keeps data)
python3 scripts/zammad_local.py up              # Zammad (127.0.0.1:8095); private network; local Keycloak forwarder
python3 scripts/zammad_local.py provision --events   # groups, attributes, mail filter, staff sign-in, webhook + trigger ACTIVE
python3 scripts/zammad_local.py runtime         # private API settings (.local/zammad/api.env); staff are synchronised by the API
./scripts/local-platform.sh up --reuse          # restart the API with those settings
```

Plain `provision` (without `--events`) leaves the webhook and trigger inactive. `tests/zammad/webhook_acceptance.py` also restores them inactive, so re-run `provision --events` afterwards. Staff need no operator step: the API creates, updates and switches off their Zammad identities from Swoovr roles (see below).

Acceptance (each owns or restores what it touches): `runtime_acceptance.py`, `guest_acceptance.py`, `webhook_acceptance.py`, `events_acceptance.py` (stops and restarts containers), `restore_acceptance.py`, `backup_acceptance.py`, `ui_journey.browser.cjs` and `staff_sso.browser.cjs` (Playwright; set `SWOOVR_PLAYWRIGHT_PATH`, optionally `SWOOVR_BROWSER_CHANNEL=chrome`).

## Configuration (Swoovr API)

Template with placeholders: `containers/zammad/api.env.example`. Names match the implementation.

| Name | Purpose |
| --- | --- |
| `Ticketing:Zammad:BaseUrl` | Zammad base URL (HTTPS, or HTTP only to loopback/the private `swoovr-zammad` host) |
| `Ticketing:Zammad:IdentityToken` | Customer lifecycle token (cannot read tickets on its own) |
| `Ticketing:Zammad:RetentionToken` | Retention identity (D337): reads ticket metadata in every group, deletes only through data privacy tasks; required on hosted hosts |
| `Ticketing:Zammad:HomeCityCheckToken` | Home City check identity (D349, D354): creates internal-note items and reads their state in "Home City checks" only. Without it, suggestions wait (and fail after ten attempts) |
| `Ticketing:Zammad:SafetyReportToken` | Safety report identity (D420): creates internal-note items in "Trust & Safety" for sensitive reports, as its own customer. Without it, items wait (no attempts used) |
| `Location:HomeCityCheck:AdminBaseUrl` | Swoovr Admin's public origin for the account link in Home City check notes (path only without it) |
| `Attachments:Scanning:ClamAv:Host`, `Port`, `TimeoutSeconds`, `MaxStreamBytes` | ClamAV for support attachments (D336); required on hosted hosts. `Attachments:Scanning:Enabled=false` is Development only |
| `Attachments:Scanning:FreshnessMarkerPath`, `FreshnessWatch` | D467: the ClamAV wrapper's last-check marker (read-only volume) and its 15-minute background check (default on) |
| `Scanning:FreshnessGate:Enabled` | D497: the 96-hour fail-closed gate (default `false`: report only). See "Freshness gate" below |
| `Ticketing:Zammad:StaffDirectoryToken` | Staff directory credential; enables staff synchronisation (none: staff can't use the helpdesk) |
| `Ticketing:Staff:Worker`, `SyncSeconds`, `VerifyMinutes` | Staff synchronisation on/off (default on), interval (60 s), full verification against Zammad (10 min) |
| `Ticketing:Zammad:WebhookSecret` | HMAC secret shared with the Zammad webhook (≥32 chars); enables the event worker |
| `Ticketing:Events:Worker`, `PollSeconds`, `ReconcileMinutes` | Event worker on/off (default on), poll interval (5 s), missed-event sweep (10 min) |
| `Ticketing:Guest:AllowedOrigins:{n}`, `FrontendUrl`, `Turnstile:Secret` | Guest API (see `GUEST-API.md`) |
| `Ticketing:ConfigurationFile` | Optional JSON file holding the settings above |

## Remote deployment inputs (owner)

- Host Zammad (VPS or similar) with its database, Redis, memcached and Elasticsearch (≥4 GB RAM for Zammad). It must not be publicly reachable except its agent UI if wanted; the Swoovr API needs HTTPS to it, and Zammad needs HTTPS to the API's `/api/integrations/zammad/events`.
- Run provisioning with the Rails runner as locally, with `sso` set to the hosted staff realm's HTTPS issuer and a public PKCE client `swoovr-zammad` whose only redirect is `https://{zammad-host}/auth/openid_connect/callback`. Give the API the settings above; staff are then synchronised automatically.
- The local Keycloak forwarder (`containers/zammad/local-keycloak-forward.rb`, throwaway self-signed certificate) exists only because the local issuer is plain `http://localhost:8180`. It is not needed with a hosted HTTPS issuer.
- Mailbox: connect `support@swoovr.com` as a Zammad email channel (IMAP/SMTP or a provider), set SPF/DKIM/DMARC, choose aliases (billing, appeals, safety, legal, privacy, security, press, partnerships, community) as Zammad email filters into queues. A sender address is never authorisation; Swoovr hides emailed customer messages from in-app views.
- Search: after any restore or upgrade, rebuild the index (`rake zammad:searchindex:rebuild`).
- Attachments (D330): set `NGINX_CLIENT_MAX_BODY_SIZE=220M` on Zammad's nginx (150 MB of files is about 200 MB once base64-encoded), as `containers/zammad/compose.local.yaml` does locally. Consider Zammad's filesystem attachment storage rather than the database for large files.

## Backup and restore

- The pinned dataset stores attachments in PostgreSQL (`storage_provider=DB`), so a database dump includes files. Upstream's `zammad-backup` service produces the same database dump plus a storage archive.
- `restore_acceptance.py` proves full recovery into an isolated clone: identical counts (including file content), restored credentials work, tickets and articles read, attachment bytes identical, no network route out.
- Never restore over a live dataset. Restore into a new stack, keep its webhook/mail disconnected (isolated network) until verified, rebuild the search index, then switch traffic.
- Swoovr-side state (`ticketing_*` tables) is in the Swoovr database and its backups. After restoring either side, the reconciliation sweep re-reads recent tickets; uncertain operations are matched by their operation markers, never replayed.

## Upgrades and rollback

1. Images are pinned by digest in `containers/zammad/compose.local.yaml`. Change the digest only after reading the release notes.
2. Back up (database dump), restore into an isolated clone, upgrade the clone, run the acceptance harnesses against it.
3. Upgrade production in a maintenance window; Swoovr keeps accepting signed events and retries re-fetches with backoff while Zammad is down.
4. Rollback: restore the pre-upgrade dump into the previous digest (Zammad migrations are not reversible in place).

## Staff access (D327, owner decision on Q133)

Swoovr roles decide every staff member's queues; Zammad is never managed as a separate permission system.

| Queue | Support | Trust & Safety | Legal | Admin | Sensitive |
| --- | :-: | :-: | :-: | :-: | --- |
| General Support, Billing & Subscriptions, Account Recovery, Public Relations & Media, Partnerships & Business Development, Marketing & Community | ✅ | ✅ | — | ✅ | |
| Appeals | — | ✅ | — | ✅ | |
| Trust & Safety | — | ✅ | — | ✅ | |
| Trust & Safety — Restricted | hand off | ✅ | — | hand off | Yes |
| Legal & Law Enforcement | hand off | hand off | ✅ | hand off | Yes |
| Privacy & Data Protection | — | — | ✅ | ✅ | Yes |
| Internal Operations | — | — | — | ✅ | |
| Security | — | — | — | ✅ | Yes |

- Trust & Safety also acts as Support, and root admin as Admin. No break-glass: Admin never reads Legal.
- **In Swoovr Admin:** sensitive queues also need the matching elevated access and a sign-in within 15 minutes. Conflict-of-interest exclusions apply to every request.
- **In Zammad directly:** staff sign in only with "Swoovr staff sign-in" (the staff Keycloak realm). There is no password form or reset, and unknown people get no account. A staff member gets the ordinary queues of their roles plus hand-off into sensitive ones, never read. Legal therefore has no web sign-in.
- **When web access is switched off:** while a staff member has any conflict-of-interest record (including a link to their own member account), no role, a suspension, or a Swoovr session revocation, their web identity is switched off and its sessions are ended. Zammad also refuses any request from a switched-off user (403).
- **Timing:** changes apply within a minute, or at once after a staff revocation or a new conflict recorded in Swoovr. Every 10 minutes Swoovr compares Zammad with Swoovr, reverts and audits any difference, and deletes API tokens it didn't issue.
- **In Admin:** Integration health shows how many staff are copied, failures, and active Zammad agents Swoovr doesn't manage, which should be none. **Check staff access now** runs the comparison immediately.
- **Operator break-glass:** the local `swoovr-provisioner` admin, which can use Zammad's admin-only "request a one-time password login". Use it for helpdesk administration only.

## Known limitations and owner decisions

- Emailed customer messages aren't shown to members or guests in Swoovr (D328, owner kept the default).
- Device attestation for sensitive work (Q133 option C) is not built.
- A Zammad session already open when access is removed ends within a minute (the next synchronisation). Zammad's own session lifetime otherwise applies.
- Retention periods and the AGPL position are decided (D333, #207) and built (D337); see "Helpdesk retention" below.
- Emailed attachments in Zammad's own web UI are not scanned when downloaded there (Q137, #226). Every download through Swoovr is scanned.
- The staff queue uses Zammad's asynchronous search index; new tickets appear after indexing (about a second locally). `TK-` lookups don't depend on it. A newly created staff identity also appears in owner choices only after indexing.

## Attachment scanning (D336)

- **Service:** the pinned `clamav/clamav@sha256:c21aa18c…` image with its `CLAMD_CONF_*` limits (see `compose.local.yaml`), started through `containers/clamav/swoovr-clamav.sh` (D467, bind-mounted; the image itself is unchanged).
  - Give it about 4 GB of memory.
  - Persist `/var/lib/clamav` so freshclam updates survive restarts.
  - freshclam checks for new signatures every 2 hours (`FRESHCLAM_CHECKS: "12"`), run by the wrapper inside the container (no external scheduler). Alert after 24 hours without a successful check; fail closed after 96 hours (D379). D467 builds the record, status and alert; D497 adds the 96-hour gate, **built switched off** (see "Freshness gate" below).
  - **Freshness record (D467):** after each successful check the wrapper writes `/var/lib/swoovr-freshness/.swoovr-last-check` (`checked_at`, `daily`, `result=ok`) and after a failed one `.swoovr-last-error` (`failed_at`, `exit_code`), in the `clamav-freshness` volume the API mounts read-only.
  - Allow outbound HTTPS to the ClamAV mirror.
  - Never publish port 3310; only the API reaches it.
- **API settings:** `Attachments:Scanning:ClamAv:Host`, plus optionally `Port` (3310), `TimeoutSeconds` (120) and `MaxStreamBytes` (160 MB; must cover the largest allowed file). Hosted hosts refuse to start without a host, or with scanning or its worker switched off.
- **Monitoring:** alert on `GET /health/attachments` returning 503 (scanner not answering; its body counts waiting files). Admin → Support requests → Integration health shows the scanner, files being checked, retrying and blocked.
- **Signature freshness (D467):** `GET /health/attachments` also returns `signatures.state`: `fresh` (checked within 24 hours), `stale` (24 hours or more: investigate), `expired` (96 hours or more: the fail-closed point) or `unknown` (no marker yet, or unreadable), with `lastCheckAt`, `dailyVersion`, `lastErrorAt`, `lastErrorCode` and `gate` (`off`, `armed` or `holding`, D497). Only a holding gate changes the status code (503, `status: "holding"`). Admin → Overview → Image processing shows the same as **Malware signatures**. The API logs one warning `Malware signature freshness is stale|expired|unknown…` each time the state changes, and an information line when it is fresh again. To look on the UAT host: `./bin/swoovr compose exec clamav cat /var/lib/swoovr-freshness/.swoovr-last-check /var/lib/swoovr-freshness/.swoovr-last-error`; to check now: `./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once`.
  - The scanner container can report itself healthy after clamd has died (for example after an out-of-memory kill), so monitor this endpoint, not the container status.
- **Freshness gate (D497, #376):** `Scanning:FreshnessGate:Enabled` (env `Scanning__FreshnessGate__Enabled`), default `false`.
  - **Off:** freshness is reported only (D467). Scanning and uploads never depend on it.
  - **On (armed):** scanning works normally while signatures are fresh or stale.
  - **On (holding):** when the last successful check is 96 hours old or more, new scan results don't count. Nothing is sent to ClamAV and nothing is treated as clean: support files stay in quarantine as pending (no retry attempts used, never released), new photo uploads are refused with "Photos can't be checked right now", and downloads that need a new scan answer 503. Existing verdicts are kept.
  - **Unknown marker (DEFAULT, D497):** with the gate on and no readable marker, uploads are allowed until the API has been up for 96 hours, then held. The uptime count restarts with each API start.
  - **Resume:** automatic. Once the marker is fresh again (a successful freshclam check) **and** clamd answers its health check (PING, tried at most every 30 seconds), held files are scanned one by one as usual. Nothing is passed in bulk.
  - **Where to see it:** Admin → Overview → Image processing → **Freshness gate** (Off, Armed, Holding uploads), Admin → Support requests → Integration health ("Freshness gate: …"), `GET /health/attachments` (`signatures.gate`) and the API log (one warning when it starts holding, one information line when it resumes).
  - **Turning it on (owner):** after watching `signatures.state` on UAT for a few days, set `Scanning__FreshnessGate__Enabled=true` in the live `env/api.env`, then recreate the API: `./bin/swoovr compose up -d --force-recreate api`. From v1.3.19 each deployment's `init` appends the key as `false` when it is missing and never changes an existing value, so `true` survives later deployments. Check Admin shows **Armed**. To turn it off, set it to `false` and recreate the API again. The API caches the freshness reading for 60 seconds.
  - **Testing a hold on UAT:** step-by-step in [UAT-OPERATIONS-SOP.md](../UAT-OPERATIONS-SOP.md#h-testing-a-hold-safe-test-on-uat), section 9 (with monitoring, switching off and the incident procedure in the same part). In short: overwrite the marker with an old `checked_at` (`./bin/swoovr compose exec clamav sh -c 'printf "checked_at=2026-11-20T00:00:00Z\ndaily=0\nresult=ok\n" > /var/lib/swoovr-freshness/.swoovr-last-check'`), wait a minute and confirm Holding (Admin, `/health/attachments` 503 `status: "holding"`, photo upload refused, support file stays pending); then release with `./bin/swoovr compose exec clamav sh /opt/swoovr/swoovr-clamav.sh check-once` and wait: clamd's health (PING) is only re-checked when a scan is attempted, and the support worker attempts one every 15 seconds, so the hold normally ends within about 2 minutes (a photo upload ends it straight away). If the release step is skipped, the wrapper's next 2-hourly check rewrites the marker. Photo uploads are refused for the few minutes the test runs.
- **Outage:** messages still go through and their files wait in quarantine. Once ClamAV answers again (and, with the D497 gate on, its signatures are fresh) they are scanned and released automatically. Nothing is ever released unscanned.
- **Blocked files** stay in Swoovr's quarantine (never in Zammad) for 30 days, then the copy is removed. The hold row keeps the facts: name, size, hash, detection.
- **Supply chain:** `docs/delivery/supply-chain/clamav-c21aa18cc0a3/`. Regenerate it with syft and grype for any new digest, and have the owner approve the digest.

## Support files (D372)

Files that arrive **by email** go straight into Zammad and are not scanned there (Q137). Swoovr scans every file when it is downloaded through Swoovr Admin, and can't gate Zammad's own downloads.

- Staff open and download support files **only in Swoovr Admin**. Zammad's own web sign-in (D327) stays available for reading and answering conversations.
- Zammad's sign-in page says so. `provision.rb` sets Zammad's `maintenance_login` (on) and `maintenance_login_message`; re-provisioning restores them if they were changed in Zammad's admin UI.

## Helpdesk retention (D337)

- **Runs as part of the hourly retention run** (`Retention:Worker`), or on demand with `dotnet Swoovr.Api.dll retention purge`. To schedule it externally instead, set `Retention:Worker=false` and run that command hourly (crontab or a Container Apps Job).
- **Needs** `Ticketing:Zammad:RetentionToken`: the `swoovr-retention` identity, provisioned by `containers/zammad/provision.rb` (read on every group, plus `admin.data_privacy`). Without it, customers are still retired but tickets are kept, and the run says so.
- **Zammad performs deletions** with its scheduler's data privacy job. The ledger shows `Disposing` until Zammad reports the task completed.
- **Backups:** `HOLD_DAYS 33` (so no backup outlives 35 days), `TZ Australia/Adelaide` on `zammad-backup`; see [BACKUP-RESTORE.md](../BACKUP-RESTORE.md#helpdesk-zammad-backups-and-restore). Keep backups encrypted and access-controlled. Legal holds never extend backups; Swoovr holds the records instead.
- **After any Zammad restore,** before staff use it: `dotnet Swoovr.Api.dll retention helpdesk --reconcile`. It deletes again the tickets Swoovr already disposed of (ledger rows are kept 60 days) and retires the retired customers again.
- **Overrides:** Admin or Legal can change a request's retention category on its Admin page, with a reason (audited). Kept-for-hold/case/appeal and failing deletions show in Integration health.

## Home City checks (D349, D354)

- **Group:** "Home City checks" (Support, Trust & Safety, Admin). Items are raised by the `swoovr-home-city-check` identity, provisioned by `containers/zammad/provision.rb` (custom role with `ticket.agent`; create and read in this group only; never an Agent, owner or synchronised staff member). Re-run provisioning on an existing helpdesk to add it; other identities and tokens are unchanged.
- **Runs** hourly in hosted environments (`Location:HomeCityCheck:Worker`, off in Development), or `dotnet Swoovr.Api.dll location home-city-check`.
- **Working an item:** the first article is an internal note with the account link, public id, Home City, period and counts. The member can't see the item until you reply. To contact them, use the "Suggest updating your Home City" macro in Zammad or the text module of the same name in Swoovr Admin. Close it when done. No new item is raised while one is open, or for 90 days after it closes.
- **Retention:** category `HomeCityCheck`, 6 months after closure (D337 ledger).

## Sensitive safety reports (D411, D420)

- **Group:** "Trust & Safety". Each report in a Serious Safety Incident category raises one item, from the `swoovr-safety-reports` identity (custom role with `ticket.agent`; create and read in this group only; never an Agent, owner or synchronised staff member), provisioned by `containers/zammad/provision.rb`. Re-run provisioning on an existing helpdesk to add it, then restart the API so it reads the new token.
- **The item** is an internal note with the category and a link to the case in Swoovr Admin. Work the case in Swoovr Admin; don't copy names, messages or evidence into Zammad. The member never sees the item.
- **Delivery** runs every minute (`Safety:HandoffWorker`). A row that fails 24 times (about a day) is audited as `safety-report.handoff-failed` with its code; the report and case in Swoovr are unaffected.
