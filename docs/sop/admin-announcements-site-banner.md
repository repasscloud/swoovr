# SOP: Site banners in Admin › Announcements

**Who this is for:** Admins who need to put a short announcement across the Swoovr app, the public website's front page, or both, and the Infrastructure, DevOps and CloudOps teams who support them.
**Where it is:** Swoovr Admin → left menu → **Reporting & resources** → **Announcements** → **Banners** tab.
**Decisions behind it:** D445 (site-wide banner, [#588](https://github.com/repasscloud/swoovr/issues/588)), D495 (a restriction notice and a site banner together). The website half is [#595](https://github.com/repasscloud/swoovr/issues/595) and repasscloud/swoovrcom-web#1.

Every screenshot here comes from a local Swoovr platform with fictional staff and fictional banner text. To take them again after the page changes, run the owned browser suite `sop-announcements` (see [Refreshing the screenshots](#refreshing-the-screenshots)).

## Contents

1. [What a site banner is](#1-what-a-site-banner-is)
2. [Who can do what](#2-who-can-do-what)
3. [Words you'll see](#3-words-youll-see)
4. [Open Announcements](#4-open-announcements)
5. [Create a banner](#5-create-a-banner)
6. [Switch it on (publish)](#6-switch-it-on-publish)
7. [Schedule a banner](#7-schedule-a-banner)
8. [Edit a banner](#8-edit-a-banner)
9. [End a banner](#9-end-a-banner)
10. [Delete a banner (not possible: what to do instead)](#10-delete-a-banner-not-possible-what-to-do-instead)
11. [What members and website visitors see](#11-what-members-and-website-visitors-see)
12. [Checking a banner from the command line](#12-checking-a-banner-from-the-command-line)
13. [Troubleshooting](#13-troubleshooting)

## 1. What a site banner is

A site banner is **one line of text** (up to 200 characters) in a coloured strip at the very top of the page. Use it for things every visitor needs to know right now, for example planned maintenance or a new safety feature.

- It shows in **the app** (the member web app, every page, signed in and signed out), on **the website's front page** (swoovr.com), or **both**. You choose this per banner.
- Nobody can close or dismiss it. It stays until you switch it off or its end time passes.
- It has a **tone**, which sets its colours: **Info** (the scheme's main colour), **Warning** (amber with dark text) or **Critical** (red with white text). The colours are fixed and checked for contrast in every colour scheme; you can't pick your own.
- Only **one banner can be on in each place** at a time: one for the app and one for the website. A banner that shows in both places takes both.
- It is not a notification. To put a message in every member's notification centre, use the **Notifications to members** tab instead (D446; a separate procedure).

## 2. Who can do what

| Role | Sees Announcements | Creates, edits, switches on and off |
| --- | --- | --- |
| **Admin** (including the root admin) | Yes | Yes |
| **Support**, **Trust & Safety** | Yes, read only: the list, with no form and no buttons | No |
| Legal only, or no staff role | No | No |
| Members | They see the banner itself, never Admin | No |

The server enforces this: a Support account that tried to save or switch a banner would be refused (403), whatever the page showed. Every create, edit, switch on and switch off is written to the audit log with the banner's id and who did it, **never the text**.

Signing in to Admin needs a staff account with multi-factor authentication. On UAT that is `https://admin-uat.swoovr.app` with **Sign in with Microsoft** (see [UAT operations SOP, section 5](../delivery/UAT-OPERATIONS-SOP.md#5-staff-access-and-roles-microsoft-entra)).

What a Support account sees (no form, no **Switch on/off**, no **Edit**):

![Announcements for a Support account: the list only](images/announcements-10-support-view.png)

## 3. Words you'll see

The **Status** column of the list says one of these:

| Status | Meaning | Visible to members? |
| --- | --- | --- |
| **Off** | Saved, switched off. Every new banner starts here. | No |
| **Scheduled** | Switched on, but its start time hasn't come yet. It appears by itself at the start time. | Not yet |
| **Showing** | Switched on and inside its time window (or it has no window). | **Yes** |
| **Ended** | Switched on, but its end time has passed. It no longer shows. | No |

The **When** column shows the window in UTC: "Whenever it's on" (no start or end), "Now – 5 Dec 03:00 UTC" (no start, an end), or "5 Dec 00:00 – 5 Dec 03:00 UTC". The **Shows in** column says **App**, **Website** or **App and website**. Under each banner's text: its tone, who last changed it, and when (UTC).

**All times are UTC.** Convert from local time before you type them. For example, 02:00 UTC is 12:30 in Adelaide (summer time, UTC+10:30) and 13:00 in Sydney (UTC+11).

## 4. Open Announcements

1. Sign in to Admin.
2. In the left menu, under **Reporting & resources**, select **Announcements**.
3. Make sure the **Banners** tab is selected (it is underlined).

**You should see** the heading **Announcements**, the **New banner** form (Admins only) and the list of banners. With no banners yet, the list says **No banners**.

![Announcements, Banners tab, with the New banner form and an empty list](images/announcements-01-announcements-page.png)

If **Announcements** isn't in the menu, your staff account has no Support, Trust & Safety or Admin role. If you see the list but no **New banner** form, you have Support or Trust & Safety only; ask an Admin.

## 5. Create a banner

A new banner is always **saved switched off**, so you can check it before anyone sees it.

1. In **New banner** → **Announcement**, type the text. One line, up to 200 characters. Line breaks aren't allowed.
2. **Tone:** choose **Info**, **Warning** or **Critical**.
   - Info: news and new features.
   - Warning: something that may affect people soon, such as planned maintenance.
   - Critical: something affecting people now, such as an outage.
3. **Shows in:** tick where it should appear. At least one is required.
   - **The app**: the member web app (ticked by default).
   - **Website front page**: the public swoovr.com home page.
4. **Starts (UTC, optional)** and **Ends (UTC, optional)**: leave both empty for a banner that shows whenever it's switched on. Fill them for a window (see [section 7](#7-schedule-a-banner)). The end must be after the start.
5. Select **Save banner**.

![The New banner form filled in: Warning tone, website front page, a start and an end time](images/announcements-02-new-banner-form.png)

**You should see** the message **Banner saved. Switch it on when it's ready.** at the top, and the banner in the list with status **Off**.

![The saved banner in the list with status Off and a Switch on button](images/announcements-03-saved-switched-off.png)

If you see **Check the banner: up to 200 characters on one line, at least one place, and an end after the start.**, nothing was saved: fix the field it names and select **Save banner** again.

## 6. Switch it on (publish)

1. Find the banner in the list. Check its text, **Shows in** and **When** once more.
2. Select **Switch on** on its row.

**You should see** **Banner switched on.** and the status **Showing** (or **Scheduled** if its start time is still ahead).

![A website banner switched on: status Showing, with a Switch off button](images/announcements-06-showing.png)

**How fast members see it:**
- **The app:** within about a minute. Each web server keeps the banner for 30 seconds before asking again.
- **The website front page:** within about two minutes. The API lets the banner be cached for 60 seconds, and the website's edge cache keeps it for up to 60 seconds more.

**Only one banner per place.** If another banner is already switched on for the same place (even if that one is Scheduled or Ended), Swoovr refuses, and nothing changes:

![The refusal: Another banner is switched on for that place. Switch it off first.](images/announcements-07-placement-taken.png)

To replace a banner, **Switch off** the old one first, then **Switch on** the new one. This is deliberate (owner, 28 November 2026): Swoovr never replaces a live banner silently.

## 7. Schedule a banner

Use a window when the banner should appear or disappear by itself, for example "maintenance from 02:00 to 03:00 UTC".

1. When creating or editing, fill **Starts (UTC, optional)** with the time it should appear, and **Ends (UTC, optional)** with the time it should disappear. Either one can be left empty: no start means "from when it's switched on", no end means "until someone switches it off".
2. Select **Save banner** (or **Save changes**).
3. Select **Switch on**. A banner whose start is still ahead shows **Scheduled**:

![A switched-on banner with a future start: status Scheduled](images/announcements-04-scheduled.png)

At the start time it becomes **Showing** by itself, and at the end time **Ended**. Nobody needs to be signed in.

Things to know:
- A scheduled banner **holds its place**: while it's switched on, no other banner can be switched on for the same place, even before it starts.
- Switching off **always wins**: a switched-off banner never shows, whatever its window says.

## 8. Edit a banner

You can change the text, tone, places and window of any banner, on or off.

1. In the list, select **Edit** under the banner. The form opens below it with the current values.
2. Change what you need. To remove a start or end time, clear that field.
3. Select **Save changes**.

![The Edit form open under a banner, with its start time cleared](images/announcements-05-edit-open.png)

**You should see** **Changes saved.** A change to a banner that is showing reaches members within the times in [section 6](#6-switch-it-on-publish).

If the banner is switched on and you add a place that another switched-on banner already uses, the save is refused with **Another banner is switched on for that place. Switch it off first.** and nothing changes.

## 9. End a banner

There are two ways:

- **Now:** select **Switch off** on its row. **You should see** **Banner switched off.** and the status **Off**. It disappears from the app within about a minute and from the website within about two minutes.
- **Later, by itself:** edit it and set **Ends (UTC, optional)** (see [section 8](#8-edit-a-banner)). At that time its status becomes **Ended** and it stops showing.

![After Switch off: the website banner is Off, and the app banner is still Showing](images/announcements-09-switched-off.png)

**An Ended banner is still switched on**, so it still holds its place. Before you switch on a new banner for the same place, **Switch off** the Ended one.

## 10. Delete a banner (not possible: what to do instead)

Banners **can't be deleted**. Old banners stay in the list as history (D445), with who last changed them and when, and every change is in the audit log.

To "remove" a banner, **Switch off** it ([section 9](#9-end-a-banner)). A switched-off banner is never shown to anyone. The list shows the 100 most recent banners, switched-on ones first. If you'd like to reuse an old banner, edit it and switch it on again instead of making a new one.

## 11. What members and website visitors see

**In the app**, the banner is a full-width strip above the top bar, on every page, for signed-in members and signed-out visitors alike. It has no close button.

![The member web app with an Info banner above the top bar](images/announcements-08-member-app.png)

- If a member is **restricted** (D495), their own restriction notice shows first, with the site banner below it. Both show; neither can be dismissed.
- Members never see who wrote the banner or when.

**On the website** (swoovr.com front page), the website reads the banner for the `website` place and shows it in the same way, at the top of the home page only. If Swoovr's API doesn't answer within a second, or answers with no banner, the page loads normally with no strip.

> **The website banner is off until the owner sets it up.** In repasscloud/swoovrcom-web, the website only asks for a banner once its API origin is set (`siteBanner.apiBaseUrl` in `site.config.json`, or the `SITE_BANNER_API_URL` Worker variable). It must point at the **production** API. Pointing it at the UAT API would let a banner switched on in UAT reach the public website. Until then, a banner with **Website front page** ticked is saved and shows **Showing** in Admin, but swoovr.com doesn't display it.

## 12. Checking a banner from the command line

Anyone can read the live banner; no sign-in is needed. Replace the host with the API host of the environment you're checking (UAT: `api-uat.swoovr.app`; locally: the API address in `.local/platform/docker.env`).

```bash
# The website's banner (what swoovr.com reads)
curl -sS -i 'https://api-uat.swoovr.app/api/site-banner?placement=website'

# The app's banner
curl -sS -i 'https://api-uat.swoovr.app/api/site-banner?placement=app'
```

**You should see** either:
- `HTTP/2 200` with a body such as `{"text":"Fictional notice: Swoovr will be briefly unavailable on Sunday from 02:00 to 03:00 UTC.","tone":"warning"}`. That banner is showing now.
- `HTTP/2 204` with no body: no banner is showing in that place.

The answer also carries `Cache-Control: public, max-age=60`. The website answer carries `Access-Control-Allow-Origin: *` (the website may read it from another domain); the app answer doesn't. The answer never includes who wrote the banner or when.

## 13. Troubleshooting

| What you see | Why | What to do |
| --- | --- | --- |
| **Another banner is switched on for that place. Switch it off first.** | Another banner for the same place is switched on (Showing, Scheduled or Ended). | Find it in the list (switched-on banners are at the top), **Switch off**, then try again. |
| **Check the banner: up to 200 characters on one line, at least one place, and an end after the start.** | Text empty, too long or with a line break; no place ticked; or the end is not after the start. | Fix the field and save again. |
| A refusal saying your role can't do this | Your account has Support or Trust & Safety, not Admin, or your multi-factor session is old. | Ask an Admin, or sign in again (staff menu → **Sign in again**). |
| Status **Showing** but the app shows nothing | Members' pages keep the banner for up to 30 seconds. | Wait a minute and reload. Check with `curl` ([section 12](#12-checking-a-banner-from-the-command-line)). |
| Status **Showing**, **Website** ticked, but swoovr.com shows nothing | The website's banner isn't set up yet, or the edge cache hasn't expired. | See the note in [section 11](#11-what-members-and-website-visitors-see). Check with `curl`; if that shows the banner, wait two minutes. |
| Status **Scheduled** when you expected **Showing** | The start time is in the future. Times are **UTC**. | Edit the start time (or clear it) and **Save changes**. |
| Status **Ended** | The end time has passed. It isn't showing. | Switch it off, or edit the end time. |

If none of these help, send the Admin support team: the environment (UAT or production), the time you tried (UTC), what you selected, the exact message on the page, and the `curl` output from section 12. Never send screenshots of real members' data.

## Refreshing the screenshots

The screenshots come from the owned browser suite `tests/sop/announcements.browser.cjs` (name `sop-announcements`), which signs in fictional staff on the local platform and walks through this procedure. To take them again, with the local platform running, run it with the owned runner as described in "The suites" in [docs/delivery/TESTING.md](../delivery/TESTING.md#the-suites), with `SWOOVR_OWNED_SUITES=sop-announcements`, then copy `sop-*.png` from the run's `browser/` folder to `docs/sop/images/announcements-*.png`.
