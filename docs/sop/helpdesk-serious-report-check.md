# SOP: Check that serious safety reports reach Trust & Safety in the helpdesk (UAT)

**Who this is for:** the owner, or anyone in Infrastructure/DevOps with UAT server access and an Admin staff account.
**Why:** [#188](https://github.com/repasscloud/swoovr/issues/188) stays open until one real run on UAT shows that D420 works end to end. The code was tested against a stand-in for Zammad, never against the real helpdesk. This procedure is that run. It takes about 30 minutes.
**Decisions behind it:** D190 (Serious Safety Incident reports), D411 (Q128: sensitive reports go to Trust & Safety), D420 (how they get there), built in PR [#527](https://github.com/repasscloud/swoovr/pull/527). Technical background: "Sensitive safety reports" in [zammad/OPERATIONS.md](../delivery/zammad/OPERATIONS.md#sensitive-safety-reports-d411-d420).

## What should happen, in plain words

When a member sends a report in a **Serious Safety Incident** category (for example "Threats to my safety" or "Other immediate danger"):

1. Swoovr saves the report and opens an urgent case in Swoovr Admin, exactly as before. In the same step it writes a row in its database table `safety_handoffs` saying "this report needs a helpdesk item".
2. Within about a minute, a background job in the API (`Safety:HandoffWorker`) creates **one item** (a Zammad ticket) in the helpdesk group **Trust & Safety**. It signs in to Zammad as a dedicated identity, **`swoovr-safety-reports`**, using a token called `safety_report_token` (in the API's settings: `Ticketing__Zammad__SafetyReportToken`).
3. The item is titled **Sensitive safety report**. Its only article is an **internal note** that says which category it is and links to the case in Swoovr Admin. **No names, no report text, no messages, no evidence.**
4. The item's **customer** is the `swoovr-safety-reports` identity itself (shown as **Swoovr Safety reports**), never the member. So the member can't see it and gets no email from the helpdesk. This is a DEFAULT choice in D420 that you are asked to confirm (step 6).

Two things could stop this, and they're what this check is really for:
- The token has to be **created** by helpdesk provisioning (`./bin/swoovr zammad-provision`, which every UAT deployment runs), and
- the API has to be **restarted after** that, because it reads its settings only when it starts. In an upgrade the API starts *before* provisioning runs, so on the first deployment that contained #527 (v1.3.7) the API started without the token. Any later deployment, or `./bin/swoovr compose up -d api`, fixes that.

## What you need

- **UAT on v1.3.7 or later.** Check on the server with `./bin/swoovr history` (section 1).
- **An Admin staff account** on UAT (Microsoft sign-in on `https://admin-uat.swoovr.app`). Admin can see the Trust & Safety group in the helpdesk. A Trust & Safety account also can.
- **Two fictional adult member test accounts** on `https://uat.swoovr.app` that you already use for testing. In this SOP:
  - **Member A** (the reporter), and
  - **Member B** (the person reported).
  Both must be fictional adults with no real personal data. Neither may be linked to your own staff account (that is a conflict of interest, D197, and blocks you from the case; see the [UAT operations SOP, section 5](../delivery/UAT-OPERATIONS-SOP.md#5-staff-access-and-roles-microsoft-entra)). Member A must be able to open Member B's profile (for example, B shows in A's Explore, or they have a request or chat between them).
- **SSH access to `uat-01`** with the deploy key, as in [UAT operations SOP, section 8](../delivery/UAT-OPERATIONS-SOP.md#8-looking-at-the-server-directly).

**What the test report will also do (expected, harmless on fictional accounts):** Swoovr emails the safety escalation address configured for UAT (`Moderation__EscalationEmail`), places a provisional legal hold on the case's records, and puts an urgent case in Admin › **Queue**. Member B is never told. Don't tick "Also block them", so the two test accounts keep working.

## Step 1. Check the version and the token before you start

```bash
ssh -i ~/.ssh/swoovr-uat-deploy -o IdentitiesOnly=yes root@<server IPv4>
cd /opt/swoovr/swoovr-uat
./bin/swoovr history | tail -3
```

**You should see** the newest successful line on `v1.3.7` or later. If not, stop: deploy first ([UAT operations SOP, section 3](../delivery/UAT-OPERATIONS-SOP.md#3-deploying-a-new-version)).

**1a. Was the token provisioned?** This prints a count, never the token:

```bash
grep -c '^Ticketing__Zammad__SafetyReportToken=.' env/api.env
```

**You should see** `1`. A `0` means provisioning hasn't filled it: run `./bin/swoovr zammad-provision` (it ends with `Provisioned Zammad … Tokens stored in env/api.env.`), then run the `grep` again.

**1b. Did the running API pick it up?** This prints `loaded` or `missing`, never the token:

```bash
./bin/swoovr compose exec -T api sh -c 'if [ -n "$Ticketing__Zammad__SafetyReportToken" ]; then echo loaded; else echo missing; fi'
```

**You should see** `loaded`. If you see `missing` while 1a shows `1`, the API started before provisioning. Restart it so it reads the token, then check again:

```bash
./bin/swoovr compose up -d api
./bin/swoovr status
```

Wait until `status` shows `api` healthy, then repeat 1b. Write down which of these you saw (you'll send it back in step 7).

**1c. Is the integration identity set up as D420 says?** This asks Zammad itself (read only; it takes about 30 seconds):

```bash
./bin/swoovr compose exec -T zammad-railsserver bundle exec rails runner '
u = User.find_by(login: "swoovr-safety-reports")
puts u.nil? ? "identity=missing" : "identity=present active=#{u.active} roles=#{u.roles.map(&:name).join("|")} groups=#{u.group_names_access_map.inspect} tokens=#{Token.where(user_id: u.id, action: "api").count}"'
```

**You should see** one line like:

```
identity=present active=true roles=Swoovr safety reports groups={"Trust & Safety"=>["create", "read"]} tokens=1
```

That is: the identity exists and is active, its only role is **Swoovr safety reports** (not Agent, not Admin), it can only **create** and **read** in **Trust & Safety**, and it has one API token. Anything else, note it for step 7.

Stay signed in to the server; you'll need it in step 4.

## Step 2. Send a serious report as Member A

1. In a private browser window, go to `https://uat.swoovr.app` and sign in as **Member A**.
2. Open **Member B**'s profile (from **Explore**, or from a request or chat).
3. Select the **⋯** button at the top of the profile ("More: report, block or manage this member").
4. Select **Report a serious safety incident**. The page **Report a serious safety incident** opens, showing Member B at the top.
   - Another way in: **Me** → **Privacy & safety** → **People you've dealt with** → **Report** beside Member B.
5. **What happened:** choose **Other immediate danger**.
6. **Details (optional):** type something obviously fictional, for example `Fictional test report for issue 188. Not a real incident.` (This text stays in Swoovr. It must **not** appear in the helpdesk; step 3 checks that.)
7. **Police:** choose **Not now**.
8. Leave **Also block them** unticked. Don't add images.
9. Select **Send serious report**.

**You should see** **Your report was sent**. Note the time (UTC, roughly) and sign out of Member A.

If you see an error instead, stop and send the exact message (step 7). The report itself must work whatever the helpdesk's state; that is part of the design.

## Step 3. Find the item in the helpdesk

Wait **two minutes** (the job runs every minute and waits 30 seconds after the API starts).

1. Go to `https://helpdesk-uat.swoovr.app` and select **Swoovr staff sign-in** (your Admin or Trust & Safety staff account).
2. In Zammad's search box (top left), type `Sensitive safety report` and press Enter. Or open **Overviews** and look in the **Trust & Safety** group's open items.
3. Open the newest item titled **Sensitive safety report**, created at about the time you noted.

**You should see all of these** (tick each):

- [ ] **Group:** Trust & Safety.
- [ ] **Title:** Sensitive safety report.
- [ ] **Exactly one item** for your report (search again after a few minutes; there must never be a second one).
- [ ] The first (and only) article is an **internal note** (Zammad marks internal articles with a striped or shaded background and an "internal" label). Its text is:
  ```
  A member sent a sensitive safety report through Swoovr.

  Category: Other immediate danger
  Case: https://admin-uat.swoovr.app/cases/<case id>

  Work the case in Swoovr Admin, where the report, evidence and holds are. Don't copy names, messages or evidence into this item.
  ```
- [ ] **No names, no email addresses, no member ids**, and **not** your fictional "Details" text anywhere in the item.
- [ ] **Customer** (right-hand panel): **Swoovr Safety reports** (`safety-reports@example.test`). Not Member A, not Member B.
- [ ] The **Case** link opens the case in Swoovr Admin (sign in to Admin if asked). It shows your fictional report, category **Other immediate danger**, urgent.

Take one screenshot of the item (it contains no personal data), for step 7.

If there is **no item after 15 minutes**, go to step 4 to find out why.

## Step 4. Confirm it on the server

Back on the server (`/opt/swoovr/swoovr-uat`):

**4a. The hand-off row.** Ids, state and a code only; never names or text:

```bash
./bin/swoovr compose exec -T swoovr-postgres sh -c 'psql -U "$POSTGRES_USER" -d swoovr -c "SELECT created_at, state, attempts, failure_code, ticket_id, case_id FROM safety_handoffs ORDER BY created_at DESC LIMIT 3;"'
```

**You should see** your report's row (newest first) with `state` = **Created**, `failure_code` empty, and a `ticket_id`. The `ticket_id` is the helpdesk item's number in its address: `https://helpdesk-uat.swoovr.app/#ticket/zoom/<ticket_id>` opens the same item as step 3. The `case_id` matches the end of the case link in the note.

**4b. The API's own log line:**

```bash
./bin/swoovr logs api | grep 'Safety report hand-off'
```

**You should see** `Safety report hand-off: 1 items created, 0 waiting, 0 failed.`

**4c. The audit record:**

```bash
./bin/swoovr compose exec -T swoovr-postgres sh -c 'psql -U "$POSTGRES_USER" -d swoovr -c "SELECT at, action, target_id, detail FROM audit_entries WHERE action LIKE '"'"'safety-report.%'"'"' ORDER BY at DESC LIMIT 3;"'
```

**You should see** a `safety-report.handed-off` row for your case, whose `detail` is the helpdesk item's reference.

Then `exit` the server.

## Step 5. Tidy up

1. In Swoovr Admin → **Queue**, open the case and decide it with **Dismiss (no action)** and a short reason such as `Fictional test for issue 188`.
2. In the helpdesk, close the **Sensitive safety report** item (state **closed**).

## Step 6. Decide the customer default

D420 chose (DEFAULT) that the item's **customer** is the integration identity **Swoovr Safety reports**, so:
- no member is ever the customer of a sensitive item,
- no member can see it in their Support page, and
- the helpdesk sends no email to any member about it.

The alternative would be to make the reporter the customer, which would let them see the item and receive helpdesk emails about it, and would put their identity into the helpdesk. If you're happy with the default, say "customer default OK". If not, say what you want instead.

## Step 7. What to send back

Comment on [#188](https://github.com/repasscloud/swoovr/issues/188) with this filled in (no tokens, passwords, real names or email addresses):

```
UAT version: v1.3.__
1a token provisioned (grep count): 1 / 0
1b API token: loaded / missing (restarted API: yes / no)
1c identity line: <paste the identity=... line>
2 report sent: yes / no (error: ...)
3 helpdesk item: found / not found after __ minutes
  group Trust & Safety: yes / no
  one item only: yes / no
  internal note with category + case link only: yes / no
  no names or report text: yes / no
  customer is Swoovr Safety reports: yes / no
  case link opens the case: yes / no
4a safety_handoffs: state=____ attempts=__ failure_code=____ ticket_id=____
4b log line: <paste>
4c audit: handed-off present yes / no
6 customer default: OK / change to ...
Screenshot of the helpdesk item: attached
```

If every line is as expected, #188 can be closed.

## What failure looks like

Read `state` and `failure_code` from step 4a.

| You see | What it means | What to do |
| --- | --- | --- |
| No row at all for your report | The report wasn't in a Serious Safety Incident category (for example it went through **Report member** instead), or UAT is older than v1.3.7. | Repeat step 2 through **Report a serious safety incident**. Check the version. |
| `Pending`, `failure_code` = `ticketing-unavailable`, `attempts` = 0 | The API has no token (step 1b said `missing`), or its helpdesk settings are incomplete. It waits without using up attempts and tries again every 15 minutes. | Do step 1a/1b (restart the API). The item then appears within 15 minutes, with no second report needed. |
| `Pending`, `failure_code` = `identity-mismatch` | The token belongs to a different or switched-off Zammad user. | Run `./bin/swoovr zammad-provision`, then `./bin/swoovr compose up -d api`, and check 1c. |
| `Pending`, `failure_code` = `group-missing` | Zammad has no group called exactly **Trust & Safety**. | Run `./bin/swoovr zammad-provision`. Don't rename helpdesk groups. |
| `Pending`, `failure_code` = `provider-unreachable` | The API can't reach the helpdesk. | `./bin/swoovr status`: is `zammad-railsserver` healthy? `./bin/swoovr logs zammad-railsserver`. |
| `Sending`, `failure_code` = `reconciliation-required` | The create may have reached Zammad but its answer was lost, and the search didn't find it. Swoovr deliberately doesn't send it again. | Look in the helpdesk for **Sensitive safety report** items around that time. Report how many you find. |
| `Pending` with any other `failure_code`, `attempts` going up | Zammad refused the create. Retries wait 1, 2, 4… minutes, up to an hour between tries. | Send the code. |
| `Failed` | 24 attempts (about a day) failed. Audited as `safety-report.handoff-failed`; the case in Swoovr is unaffected. | Send the code from `failure_code`. |
| `Created`, but the item in Zammad has names, report text or a member as its customer | A privacy fault. | Stop, close the item, and report it on #188 straight away (describe it; don't paste the content). |
| More than one item for one report | A duplicate. | Report it on #188 with both ticket numbers. |

Never paste the token, the contents of `env/*.env`, or the output of `docker compose config` (it expands secrets) into an issue or chat.
