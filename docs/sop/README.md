# Standard operating procedures (SOPs)

Step-by-step procedures for the people who run Swoovr: Infrastructure, DevOps, CloudOps, Support and the owner. Each one assumes you know nothing about how Swoovr works inside. Follow the steps in order and compare what you see with what the procedure says you should see. If something doesn't match, stop and report it (each SOP says what to send).

Started for [#595](https://github.com/repasscloud/swoovr/issues/595) (owner, 30 November 2026: "If we don't have an SOP directory, start creating it"). New SOPs go here. The two older SOPs stay where they are, in `docs/delivery/`, because many documents and workflows link to them.

## Index

| SOP | For | What it covers |
| --- | --- | --- |
| [Admin › Announcements: site banners](admin-announcements-site-banner.md) | Admins (Support can read it) | Create, schedule, place (app, website front page or both), switch on, edit, end and remove a site-wide banner. What members and website visitors see. |
| [Helpdesk: check that serious safety reports reach Trust & Safety](helpdesk-serious-report-check.md) | Owner, Infrastructure | A one-off check on UAT that a Serious Safety Incident report raises its item in Zammad's Trust & Safety group (D420, [#188](https://github.com/repasscloud/swoovr/issues/188)). |
| [UAT operations](../delivery/UAT-OPERATIONS-SOP.md) | Owner, Infrastructure, DevOps | Maintenance actions and the tag rule, deploying, the break-glass root admin, staff roles from Entra, email, where settings live, the server, photos and the malware freshness gate, feature switches. |
| [UAT refresh](../delivery/UAT-REFRESH-SOP.md) | Owner, Infrastructure | A full UAT refresh (everything deleted and rebuilt), every step and command in order. |

## Writing a new SOP

- Plain language. Explain every name the first time it appears. Number the steps.
- After each action, say what **you should see**, and what to do if you don't.
- Use the real page names, button labels, hostnames and commands from the code. Never write a password, token or other secret into an SOP.
- Screenshots go in [`images/`](images/), named after the SOP. Use fictional data only (fictional adult people and fictional text). Keep them small: 1440 px wide or narrower, cropped to the part that matters.
- Where a screenshot comes from an owned browser suite, name the suite so it can be run again when the page changes (for example `sop-announcements`).
- Add the SOP to the index above and to [docs/README.md](../README.md).
