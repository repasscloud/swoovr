# Bot conversation flow editor (#767, D509)

D509 is a DEFAULT (builder) decision under epic #762. The engine, versions and seed come from D508 (#766). The architecture is in `docs/architecture/BOTS.md`.

## Where it is

Admin → Bots → **Conversation flows** (`/bots/flows`). The Bots page has a **Conversation flows** button, the navigation lists it next to Bots, and only Admins see it. Issue 895 laid the page out for many flows and bots: two tabs, a mode filter, and dialogs for create, assign and details. The page has no back link and no instructions.

- **Flows tab.** One compact row per flow: name and key, mode, published version, whether it has a draft, and **Used by**. The row has **Edit draft** (when there is a draft) and **Open** buttons. Used by is a count ("2 bots"). The count opens the dependency view in a dialog (`?used={flow}`). That view lists the bots that have the flow assigned and, for a mode's starter flow, every bot authorised in that mode that has nothing assigned. Each bot in the list has a **Change** button.
- **New flow** (header button, dialog `?new=1`). Pick a name and a mode (the current mode filter is preselected). The flow starts from the small starter (a menu, one answer and a fallback) or as a copy of another flow's published version. It starts as draft version 1.
- **Bots tab: which flow each bot uses.** One row for every mode a bot is authorised in, showing the flow it uses. **Change** opens a dialog (`?assign={bot}:{mode}`) to choose a published flow for that mode. The default is the mode's starter.
- **Mode filter.** All, Dating, Friends, Activities or Business. It applies to both tabs.
- **Flow page** (`/bots/flows/{id}`). Lists the versions, newest first. Opening a version shows its's JSON (with a download) and a preview. "Start a draft from this version" copies that version into a new draft.
- **Draft editor** (`/bots/flows/{id}/draft`). This is a form and list editor (no canvas).
  - Each step has its id, kind, text, topic, next, back and else, keywords (comma separated), branches for a condition (one per line, `mode:dating = step`), and options. Each option has an id, label, action, target (a step, or a screen key for a link) and aliases.
  - You can add, remove and move steps and options up and down, and pick the entry and fallback steps.
  - **Validate** lists what stops publishing.
  - **Preview**, **Publish**, **Discard draft**, and JSON **export** (view and download) and **import**.

All copy is shown as plain text. Nothing is rendered as HTML or markdown.

## Workflow

1. Start a draft: create a flow, or use "Start a draft from this version" on a flow.
2. Edit and save.
   - Every editor button saves the whole form, including add, remove and move.
   - A draft may be saved while it is still invalid.
   - Only JSON that is too large (over 512 KB) or isn't a flow's shape is refused (`400 invalid-flow-json`).
3. Validate, then preview.
   - Preview runs the same engine as the live bots (`BotFlowEngine`) on the saved draft, in memory.
   - Choose the mode to preview as, then start at the main menu or at any step. Then type as the member, choose card options, or send a "photo".
   - Preview writes nothing: no message, notification, bot turn, chat state, card, audit entry or version change.
   - Handoff options appear only while `Bots:Handoff:Enabled` is on (D510).
   - Published and retired versions can be previewed from the flow page.
   - An invalid draft can't be previewed; fix what Validate lists first.
4. Publish. The browser asks you to confirm first.
   - The draft must validate, or the API returns `400 invalid-flow` with the errors.
   - The draft must still be at the revision you saw, or the API returns `409 revision-conflict`.
5. Use it. On the Bots tab, use **Change** to choose the flow for a bot. A mode's starter flow needs no assignment.

## Version policy

- A flow has **at most one draft**, enforced by a unique index. Starting a second one returns `409 draft-exists`.
- **Concurrent edits.** Each save, publish and discard names the draft and the revision it was read at, and applies only to that draft at that revision. A page drawn from a draft that was discarded and replaced gets `409 revision-conflict`. Saves take the same flow-row lock as publishing. If someone saved first, the save returns `409 revision-conflict` and the page shows the latest saved draft.
- **Publishing** happens in one transaction with the flow row locked. It retires the current published version and marks the draft published, recording who published it and when.
- **A published version never changes.** The code never edits one, and a database trigger refuses any change to its graph.
- **Live chats** (D508). A chat keeps the version it is pinned to until the member goes back to the main menu, restarts or ends. It then moves to the newest published version. A chat whose pinned step no longer exists goes back to the menu.
- **Discard** deletes the draft only. A flow that was never published is removed with it.
- **The seed** never overwrites a flow an Admin has published or is drafting (D508).

## Rollback

Open the flow and choose **Start a draft from this version** on the older version. Preview the draft, then publish it.

The older content is copied into a new version number. Nothing published is changed or re-activated, so the version history stays complete.

## Access and audit

- **Who.** Only Admins can use these pages; Support and members get 403.
- **Recent sign-in.** Changes need a recent sign-in, the same check as Admin → Bots (D481: 2 hours for an Admin). Every `/api/admin` change also needs MFA elevation (`MfaPrivilegedMiddleware`). Reads and preview need the Admin role only, though preview is a POST and so also needs MFA elevation.
- **Conflict of interest.** Bots an Admin is excluded from are left out of their dependency view and slots. Assigning a flow to such a bot is refused.
- **Audit.** These changes are audited with ids and machine values only, never the flow's copy:
  - `bot.flow-created`, `bot.flow-draft-started`, `bot.flow-draft-saved`, `bot.flow-published` and `bot.flow-draft-discarded`, with the flow id as the target;
  - `bot.flow-assigned` and `bot.flow-unassigned`, with the bot's account id as the target.
- **Sensitive-access log.** These routes are not in the sensitive-access log (`StaffAccessPolicy.Classify`). Flows are Swoovr's own authored copy, not member records, and their changes are already in the audit log.

## API

All routes are under `/api/admin`:

| Route | What it does |
|---|---|
| `GET /bot-flows` | Flows with the dependency view, plus every bot's authorised modes and the flow it uses in each |
| `GET /bot-flows/{id}` | A flow's versions and who uses it |
| `GET /bot-flows/{id}/versions/{versionId}` | A version's graph (JSON) and its validation errors |
| `POST /bot-flows` | Create a flow (`modeId`, `name`, optional `copyFrom`) |
| `POST /bot-flows/{id}/draft` | Start the draft (optional `fromVersionId` for a rollback) |
| `PUT /bot-flows/{id}/draft` | Save the draft (`graph`, `draftId`, `expectedRevision`) |
| `DELETE /bot-flows/{id}/draft` | Discard the draft (optional `?draftId=`) |
| `POST /bot-flows/{id}/draft/validate` | The draft's errors |
| `POST /bot-flows/{id}/draft/preview` | Preview the draft (`kind` start/text/choice/media, `nodeId`, `text`, `optionId`, `mode`) |
| `POST /bot-flows/{id}/versions/{versionId}/preview` | Preview a published or retired version |
| `POST /bot-flows/{id}/draft/publish` | Publish the draft (`draftId`, `expectedRevision`) |
| `PUT /accounts/{botId}/bot-flow-assignments` | Choose a bot's flow in one mode (`modeId`, `flowId` or null) |

Assignment rules:

- The flow's mode must be the mode being set (`400 flow-mode-mismatch`).
- The bot must be authorised in that mode (`409 bot-mode-not-authorised`).
- The flow must have a published version (`409 flow-not-published`).

## Migrations and configuration

There is no migration; this uses the D508 tables. The Admin form limit (`FormOptions.ValueCountLimit`) is raised to 16,384 fields so that large flows post. There are no new secrets or settings.

## Tests

- **Pure checks: `BotFlowEditorChecks`.** Cover the save reader, the starter flow, keys and names, preview through the engine, the Admin form round trip and its add, remove and move buttons, and that these routes are not in the sensitive-access log.
- **Persistence checks: `BotFlowEditorPersistenceChecks`.** Use real PostgreSQL and an in-process host. They cover:
  - access (members, Support, a stale sign-in);
  - one draft per flow, and revision conflicts;
  - an invalid draft saves but can't publish;
  - publish retires the old version, and a pinned chat keeps it until the menu;
  - preview writes nothing;
  - rollback, discard and assignment rules;
  - the audit holds ids only.
- **Browser suite: `admin-bot-flows` (`tests/admin/bot-flows.browser.cjs`).** Creates a flow, edits its answer, previews it, publishes it and checks the version list. It also checks that an invalid draft can't publish, discards a draft, assigns the flow to a bot, refuses Support, and checks layout at 390 px.
