# Push notifications

CONFIRMED D210/Q83; implementation DEFAULTs D226–D228. `IPushSender` remains in Infrastructure; notification eligibility stays in Api. No additional application project. APNs and FCM are configured independently and never replace Keycloak authentication.

## Configuration

The configuration names below use .NET colon notation; environment variables replace every colon with `__`. Provision separate values/secrets for Development, UAT and Production. Nothing uploads automatically. Hosted secrets belong in the environment's Key Vault, supplied as runtime secret references. Never place private keys in appsettings, images, source, PRs or logs.

| Name | Type / source | Meaning |
| --- | --- | --- |
| Push:Provider | Runtime variable | disabled, simulated, providers. Missing: simulated only in Development, disabled elsewhere. Explicit simulated outside Development fails startup. |
| Push:Apns:Enabled | Boolean runtime variable | Enable iOS provider in providers mode. |
| Push:Apns:KeyId / TeamId / BundleId | Runtime variables | Apple identifiers; bundle defaults com.swoovr.app. |
| Push:Apns:PrivateKeyPem | Runtime secret | Actual PEM text from the .p8 key, including line breaks. |
| Push:Apns:Sandbox | Boolean runtime variable | Explicit APNs sandbox choice; distribution/TestFlight uses the production APNs environment. Match app entitlement/profile. |
| Push:Fcm:Enabled | Boolean runtime variable | Enable Android provider in providers mode. |
| Push:Fcm:ProjectId / ClientEmail / PrivateKeyId | Runtime variables | Selected service-account/project identifiers; separate projects/accounts per environment. |
| Push:Fcm:PrivateKeyPem | Runtime secret | Service-account RSA PEM text; no service-account file is committed. |
| Push:TokenKeys:1 (and later versions) | Runtime secret, base64 32 bytes | AES-GCM token encryption ring; highest configured integer version writes. Retain old keys while referenced. |
| Push:TokenLookupKey | Runtime secret, base64 32 bytes | Stable HMAC lookup key, independently managed. Changing it requires a planned re-registration/migration. |

An enabled provider with missing/invalid credentials, unknown mode, or providers mode with neither platform enabled fails startup. Disabled platforms send nothing. Invalid provider configuration never selects simulation. Provider mode also requires token-protection keys. Development alone can derive local token-protection keys from its existing founder secret. The ignored local configuration/helper does not automatically forward new Push variables: export them explicitly when starting the host; back up shared local files before editing them.

## Device lifecycle and privacy

The stable `POST /api/me/devices` date contract adds optional InstallationId (random UUID). Native provider builds send it with a real token. Existing date-contract clients may omit it and retain token-based registration identity; rotation in place uses the new optional field. Provider mode rejects explicitly simulated tokens. Owned installations rotate in place; possession of an identical provider token transfers it away from a previous account without revealing that account. Arbitrary other installations cannot be rotated. Capacity applies to creation and reactivation. DELETE is owned and available even to a barred member.

Token ciphertext is bound to device/account/platform; the old token column stores a platform-separated HMAC. API views/audits never expose tokens. Provider HTTP clients remove request logging (APNs embeds its token in its URL) and refuse redirects. Only ids/status codes enter notification logs. Provider error bodies stay in memory and are not returned/logged. Wrong or missing decrypt keys fail closed; restore the ring or re-register, never fall back to a plaintext value.

`PushDeviceProtection` only adds nullable columns/indexes. Development startup upgrades legacy simulated registrations; hosted operators run `push tokens protect` after migrations and before serving. It prints a count only. Existing old-main local binaries still understand the schema; they cannot produce real provider registrations. A downgrade must disable push; old binaries must never interpret HMACs as real tokens.

## Outcomes and retries

A provider response records `accepted`, not delivered/displayed/read. Simulation is `simulated` and Mailpit-only. Network/cancellation uncertainty is `unknown` with no blind resend. The sweep also marks interrupted durable intents older than five minutes unknown; it never uses them as resend candidates. APNs invalid-device responses and FCM's explicit UNREGISTERED invalidate only the matching stored token; FCM INVALID_ARGUMENT does not, because it can refer to the payload. A stale rejection cannot invalidate a rotated token.

Each device attempt has durable intent/outcome and an attempt id. Explicit 429/500/503 responses schedule at most three attempts; Retry-After is respected with a one-minute minimum. Delays over one day become deferred for operator review, never an early retry. The existing API worker/`notifications sweep` processes due attempts; its 15-minute cadence can delay retry. Every retry rechecks current account/block/sanction/preferences/mute/quiet-hours/privacy. Retries omit stored private message content and never repeat email. Changed eligibility suppresses pending retry. Quiet-hour suppression is not a promise to deliver later.

Account/security notices retain their independent centre/email/incident channels; push must not be the only security path. No acceptance or retry status establishes that a person saw a message.

## Mobile app requirements and acceptance gates

D520 (Q211): the MAUI app, which held the first native push client, was removed. The server side stays: `IPushSender`, the APNs/FCM senders, `POST`/`DELETE /api/me/devices`, `MemberClient.RegisterDeviceAsync`/`RemoveDeviceAsync`, the Firebase projects and the package names below. The mobile apps will be built in Flutter, after the web, and must meet the client behaviour below. Default development builds never manufacture a token and no analytics SDK is enabled by this feature.

The member requests OS permission using Enable notifications on this device. Sign-in retries saved registration; callbacks rotate it. Logout attempts owned API removal before forgetting the session, clears local token/id, and attempts OS/provider unregistration. Offline removal is best effort, not a guarantee; provider invalidation and later token ownership transfer also apply. Cold-start taps wait for the shell/sign-in; only known member destinations open and ordinary API authorization remains in force. Distinct Android intent identities preserve each notification's destination.

Owner gates: APNs key/team/app entitlement/profile, Firebase project/service account/app configuration, and physical iOS/Android tests for permission denial, rotation, foreground/background/terminated state, logout, invalidation, quiet hours, block and deep links. Unsigned simulator compilation and fake HTTP tests do not satisfy physical-device delivery acceptance. No credentials or deployment is supplied/authorised by this document.

## Time zone and per-mode channels (D554)

Issue 841 (D554). What the Flutter app must do, and what the API already does for it:

- **Time zone.** At sign-in, on every return to the foreground, and when the OS reports a time-zone change, send `PUT /api/me/device-time-zone` with `{"timeZone": "<IANA id>"}` (from the OS, for example `flutter_timezone`; never a Windows id, never derived from GPS). `204` means stored; `400 invalid-settings` means the id wasn't IANA, so don't retry it. The latest report from any of the member's devices wins. An older app that never reports leaves quiet hours on the member's fixed zone.
- **Settings.** `GET /api/me/notification-settings` returns `modeChannels` (each mode with `push` and `email`), `zoneFollowsDevice`, `deviceTimeZone` and `effectiveTimeZone` (the zone quiet hours use now). Save with `PUT` and send `modeChannels` and `zoneFollowsDevice`. Only older clients send `mutedModes`; its meaning is kept for them.
- **Delivery.** The server decides everything: quiet hours, per-mode channels, the global switches and private previews. The app shows what it receives and never filters or delays a push itself. A push held by quiet hours is never sent later; the item waits in the centre.
- **Essential security** never depends on push (D210). Codes, verification and password resets come by SMS or email, and account notices by D135's email.
- **Physical-device acceptance** (owner gate, separate from MAUI evidence, which doesn't count): on real iOS and Android devices, check a time-zone change while travelling, including a non-hour offset (Adelaide, Kathmandu), quiet hours across midnight and across a DST change, a fixed-zone override, and per-mode push off with email on. Also check that a chat shared across modes notifies once, that private previews hide names and text on the lock screen, and that denied OS permission still leaves the centre complete. Record the device, OS version, zone and outcome for each check.

## Android packages and Firebase projects (D306)

| Build | Android package | Firebase project | Client file (private, ignored) | API service account (private) |
| --- | --- | --- | --- | --- |
| Local (Debug) and UAT | `com.swoovr.app.uat` | `swoovr-uat` | `.local/firebase/google-services-uat.json` (default) | `fcm-service-account-uat.json` → `Push:Fcm:*` |
| Production (target not built yet) | `com.swoovr.app` | `swoovr-prod` | `google-services.json` | `fcm-service-account.json` |

The UAT package installs beside the production app and never replaces it. `SwoovrGoogleServicesJson` overrides the client file. The build fails if that file isn't registered for the package being built. The sign-in and callback URL scheme (`com.swoovr.app:/...`) is unchanged. iOS stays `com.swoovr.app` (APNs).

Android device test (#127), Samsung Galaxy A14 with USB debugging on: the MAUI build used for it was removed (D520); the Flutter app will document its own build. The API needs `Push:Provider=providers`, `Push:Fcm:Enabled=true` and the `swoovr-uat` service-account values. Device delivery is confirmed only on the phone.

**Physical-device evidence, 5 November 2026, from the removed MAUI app** (owner's Samsung Galaxy A14 5G, Android 15; build `com.swoovr.app.uat` from PR #209; local API with real FCM on `swoovr-uat`; fictional member). Each test was a public staff reply posted in Zammad, which went through the signed webhook and became a Support notice, then FCM `accepted`:

| Check | Result |
| --- | --- |
| Permission prompt (Android 13+) | Shown once after sign-in |
| Delivered with the app open | Pass: buzzed and appeared in the notification centre |
| Delivered with the app in the background | Pass |
| Delivered with the app swiped closed | Pass |
| Tap opens the support request | Pass in all three states, including a cold start |

Lifecycle checks on the same device:

| Check | Result |
| --- | --- |
| Permission denied at the prompt | Pass: the device still registers and FCM accepts, but nothing is shown; the app works normally |
| Re-enabled with "Enable notifications on this device" | Pass: Android asks again, delivery resumes, same device record |
| Reinstall | Pass: registers as a new device; the old one is marked invalid on the next send (FCM `invalid-token`) |
| Sign out (online) | Pass: the registration is removed, and later notices record `no-device` |
| Sign out with the API down | Pass (best effort): the server keeps the registration, but the phone deletes its FCM token, so the next send is `invalid-token` and the registration is invalidated; nothing is shown |
| Dead-token clean-up | Pass: invalidated on FCM's answer, never sent to again |
| Android's own app-notification switch off | Pass: the server still sends (it can't see the switch), FCM accepts, Android shows nothing |
| Swoovr "Push notifications" switched off (account-wide) | Pass: push recorded `off`, nothing sent to FCM; the notice stays in the notice centre |
| Quiet hours covering now (`Australia/Adelaide`) | Pass: push recorded `quiet`, nothing sent; the notice stays in the notice centre. A held push is never sent after the window ends (current design) |

Notice kinds, with a second fictional member (Sam) acting on the web and Alex on the phone:

| Kind | Result | Tap opens |
| --- | --- | --- |
| Request | Pass: push `accepted`; request email also sent | Connections |
| Connection (on accepting) | Pass: Sam's notice recorded (no device, so push `no-device`; email sent) | — |
| Message | Pass: push `accepted`; never emailed | That chat |
| Conversation ended | Pass: neutral text "A conversation has ended on Swoovr." | The ended chat |
| Block | Pass: after Alex blocked Sam, Sam couldn't reach the chat, profile or Explore, and Alex received no notice; Alex sees Sam under Connections → Blocked with Unblock | — |
| Messages switch off (Push on) | Pass: after unblocking and reconnecting, Sam's message was recorded push `off` with nothing shown; the reconnection request still pushed (Requests on) | — |
| Travel reminder (trip arriving tomorrow; `notifications sweep`) | Pass: push `accepted` | Travel |
| Travel switch off (new trip) | Pass: push `off`, email `off`; notice in the centre | — |
| Profile review reminder (D542, issue 835; `notifications sweep`, 180 days without a meaningful update) | Covered by `ProfileFreshnessPersistenceChecks` (email sent, push `no-device`, once per stale update, settled by an update, off with Profile review reminders); not yet run on a device | Your profile |
| Post-meet-up question (D543, issue 839; `notifications sweep`, 3 hours after an accepted meet-up's end; `Meetups:Feedback:Enabled`) | Covered by `MeetupFeedbackPersistenceChecks` (one per member per meet-up, no actor or mode, off with After a meet-up or the host switch) and the `meetup-feedback` suite; never emailed; not yet run on a device | Meet-ups |
| Reminder while away (D545, issue 831; `notifications sweep`, 30/60/90/180 UTC days since last seen; `Notifications:Inactivity:Enabled`) | Covered by `InactivityReminderPersistenceChecks` (email sent, push `no-device`, once per threshold, highest only, waits out quiet hours, 14 days from a profile review reminder, retry dropped after return, off with Reminders while I'm away or the host switch); not yet run on a device | Your profile |
| Meeting safety (check-in falls due, confirmed trusted contact) | Pass: push `accepted` 8 s after due | Meeting safety |
| Photo approved | Nothing sent (by design) | — |
| Photo declined | Notice-centre entry only, zero deliveries (by design, `NotificationKind.PhotoDecision` is not-for-channel). Owner wants it pushed with a review/appeal action: #215 | — |
| Safety policy update | Not published locally (in-force policies). The publisher writes notice-centre entries only (`PolicyNoticePublisher.cs`), same design as photo decisions; see #215 | — |

Found on the device and fixed in PRs #209/#212:
- **No permission prompt:** the app never asked for notification permission.
- **Tap opened the wrong screen:** a tap opened the last screen instead of the support request.
- **Unrouted links:** photo-decision and safety-policy notices (`/me/photos`, `/safety`, `/safety/advice`) also had no app route. They're now routed, ready for #215.
- **Sign-in left push off:** after signing out and back in, the device stayed unregistered until "Enable" was tapped. Sign-in and opening while signed in now fetch a fresh token when permission is already granted.

Not yet tested on the device:
- Requests and Connections switches (same code path as Messages and Travel, which passed);
- iOS/APNs (waiting on the Apple key).

## Primary references

[Apple request protocol](https://developer.apple.com/documentation/usernotifications/sending-notification-requests-to-apns), [Apple response rules](https://developer.apple.com/documentation/usernotifications/handling-notification-responses-from-apns), [Firebase HTTP v1](https://firebase.google.com/docs/cloud-messaging/send/v1-api), [Firebase errors](https://firebase.google.com/docs/cloud-messaging/error-codes), [Google service-account OAuth](https://developers.google.com/identity/protocols/oauth2/service-account).

Physical credentials/device acceptance is tracked separately in [issue127](https://github.com/repasscloud/wanderconnect/issues/127) (Q83 answered; operational work remains). Local Android simulation screenshot: [settings](../delivery/evidence/2026-10-29-push/android-notifications-simulated.png).

## UAT native configuration (D280 DEFAULT)

UAT is an explicit native build target with hosted HTTPS endpoints. A provider-disabled UAT binary does not generate/register simulated tokens, and rejects a leftover simulated token. Optional FCM/APNs configuration remains external; UAT Release APNs requires production entitlements. Device deletion returns204, so the shared member client returns status without parsing JSON; local logout remains best effort for server deregistration. Actual local Android sign-in/save/device-removal/logout/guest-restoration and compilation evidence is recorded separately from physical APNs/FCM delivery. The MAUI UAT build targets and their guide were removed with the app (D520); the Flutter app keeps the rules above.
