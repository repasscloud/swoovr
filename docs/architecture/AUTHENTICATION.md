# Keycloak integration boundary

7 November 2026 clarification: the confirmed mandatory staff MFA requirements in #196/#206/#193 supersede older optional-staff wording below. Member MFA remains optional unless explicitly imposed through authorised staff controls. See [MFA management](../delivery/MFA-MANAGEMENT.md) for implementation and acceptance limits.

Update, 22 October 2026: the [application integration design](KEYCLOAK-INTEGRATION-DESIGN.md) (owner approved 22 October 2026) records D31–D41 — three realms, Entra SSO for staff, passkeys, Keycloak-side email links and no API-minted sessions. Where it conflicts with this page, the design and those decisions govern.

CONFIRMED backend selection: Keycloak. Owner supplied official documentation and source on 16 October 2026. No existing version, realm or sandbox configuration was found. Proposed development pin and evidence mapping are in [Keycloak development proposal](KEYCLOAK-DEVELOPMENT.md). This document defines required behaviour, not claims about provider features. Do not substitute another product.

The [product policy](../product/04-IDENTITY-TRUST-AND-SAFETY.md) is authoritative: members Apple/Google/email; partner/admin/support dedicated email/password or email link; optional MFA. Member magic links are a DEFAULT proposal. Extra providers remain OPEN.

## Phase 1 contract discovery

Obtain authoritative provider documentation or source and sandbox settings. Verify discovery/issuer and signing-key rotation if OIDC is supported; audience/client registrations, authorization code + PKCE, redirect allowlists, logout/revocation, role provisioning, trusted login-method evidence, password reset and optional MFA/recovery. Verify whether single-use email links are provided natively and what callback/exchange semantics are available. Choose an adapter only after this evidence exists.

If Keycloak cannot prove a dedicated email authentication flow for privileged identities, keep privileged access disabled until a supported design is agreed. Hiding social buttons is insufficient. Do not create guessed claims such as `login_method=email` and treat them as provider evidence. Domain role/venue scope is application-owned and never accepted from a request body.

## Target session flows (defaults pending contract)

Web: provider redirect → validated server callback → server session with Secure/HttpOnly cookie, CSRF defense for mutations, session revocation. Keep provider credentials and access/refresh tokens out of rendered HTML and browser local storage.

Mobile: system browser → verified app/universal link → code exchange with PKCE → secure OS token storage. Register separate mobile/web clients and callback URIs. Never include client secrets in the app.

Email: generic request acknowledgement → audience-bound, short-lived, single-use opaque token delivered to email → intended app route → explicit consume/exchange → normal session. A GET from an email scanner must not sign in or consume it. Reject open redirects, expired/replayed tokens and mismatched audience; redact tokens from logs. DEFAULT lifetime: 10 minutes, pending provider validation. Cross-device behavior must be reviewed rather than weakening request binding silently.

The earlier separate-staff-account default is superseded by the owner clarification: accounts may support direct and social authentication. Q10 is resolved by D14: require verified email and a fresh direct email/password or approved email-link session; linked identities are allowed. Do not infer the session method from email strings or linked identities. Staff invitation and venue membership are server-managed; support has distinct permissions from admin. Optional MFA must not become a hidden mandatory requirement. Account deletion, session revocation, linked-login safeguards and Apple relay handling are required integration work.

## Required negative tests before enabling access

- Social-authenticated sessions cannot enter partner/admin/support via UI, direct API, callback replay or account linking.
- Missing/untrusted authentication-method evidence denies privileged access.
- Member email matching staff email does not merge accounts or grant roles.
- Wrong issuer/audience, expired signature, revoked session and rotated signing keys behave correctly.
- Email-link replay, scanner GET, open redirect, wrong audience, expiry and concurrent consumption fail safely.
- Optional MFA enrolment/recovery works without making non-enrolled accounts unusable.
- Venue staff cannot access another venue; support cannot perform admin-only actions.

These are acceptance criteria. No live authentication endpoints, fake JWT validator or production integration are included in phase 0.

## Phase 1 independent policy slice

`Swoovr.Domain.AccountAccessPolicy` now evaluates trusted application facts for coarse account-area access. It is not registered as an API authorization handler and does not authenticate any request. [Slice scope and adapter obligations](../delivery/PHASE-1-ACCESS-POLICY.md) explain the trust boundary. SignInMethod values are internal application categories, not Keycloak claims or capabilities. Provider uncertainty must map to no session or Unknown, never an optimistic email-method default. No adapter is configured. `HasApprovedPrivilegedEmailEvidence` is a reserved server policy verdict, not an exclusive account classification. No production code can currently supply that verdict; it must remain false until the configured session-evidence contract validates verified email and fresh direct email authentication under D14.


## Retained conflict authority (D235)

Explicit staff-personal links are also minimal staff exclusions, saved atomically with link changes and final member deletion. `StaffConflictHistory` reconciles historical `staff-link.set` assertions with recorded actor/time; no email inference. `ExcludedAsync` reads current links, exclusions and historical assertions in one SQL statement, preventing an archive/delete race between separate reads. Moderation write guards use case subject/reporter membership and the matched endpoint’s route metadata rather than request-path spelling. Existing identity/hold/police guards consume the same exclusion authority.

Retention takes exclusive preservation authority. It keeps associations while related account/history, case, hold/copy metadata or police records remain; unknown membership fails closed. Once the DEFAULT24-month minimum and every related obligation end, source assertions and the exclusion expire in one transaction. No new identity credential or authentication session is created.


### Application email adoption (D243–D245)

Authentication remains Keycloak's responsibility. Swoovr accepts a verified token email as an application contact only after registry admission. An already admitted member with a profile/accepted email retains the last accepted contact and receives a neutral recoverable warning if a new one is restricted, throttled, unavailable or based on older token evidence. It does not automatically ban the member or remove existing access. Initial/profileless/identifierless admission remains blocking. Persist the initial and subsequent email-acceptance watermark, including tolerated issuer-ahead iat, to prevent older tokens undoing a newer accepted contact. See [registry boundary](BANNED-IDENTIFIERS.md). No API-owned authentication token/session or provider email-update endpoint is introduced.


## Application session revocation (D254 DEFAULT)

Keycloak owns authentication/session issuance. Provider logout alone does not revoke offline signature validation of an issued JWT. A persisted `SessionsRevokedAt` cutoff requires both `auth_time` and `iat` later than it. Missing/invalid issuance, issuance beyond admitted future skew and authentication later than issuance fail closed for a revoked account. Nonrevoked account behavior is unchanged. The common `SessionRevocationPolicy.IssuerClockSkew` supplies JWT validation and the conservative revocation cutoff (server now plus30seconds), which never moves backwards. Depending on issuer clock offset, a fresh original-subject sign-in must wait beyond that cutoff. New legitimate owners of recycled contacts use their own subject and have no such cutoff.

Reviewed mobile retirement commits cutoff, encrypted history, same-contact pending-code invalidation, binding removal and immutable case history atomically after successful provider logout. Existing staff revocation shares the cutoff policy; target account-state authority serializes overlapping revocations before loading/reloading state. Removing roles/grants remains independent of a later authentication. No API-issued token/session is introduced. Boundary clock tests are deterministic; no actual provider clock shift is claimed.


D255 DEFAULT: the uninstalled contact-policy component remains inside Keycloak. It uses a genuine realm service-account token and current manage-users permission, not a member token or an API-created auth session. Raw provider snapshots and row authority preserve unrelated credentials when freeing an email/login binding; reserved sinks are forced unverified and never count as mailbox ownership. Current provider state is rechecked on completion. Application-side pending operation/cutoff/mail suppression and original recovery must be integrated before exposing email retirement to staff. [Provider boundary](BANNED-IDENTIFIERS.md#provider-email-retirement-foundation-d255-default).

D257 DEFAULT: durable email-retirement intent blocks original-subject resolution before any provider mutation. Clearing the accepted API email suppresses later source-address selection; `EmailRetiredAt` suppresses claim adoption after completion too. Completion advances the monotonic session cutoff to cover tokens issued during a delayed pending window. Provider confirmation and that cutoff commit atomically. Independent reinstatement refuses a retired login until separately reviewed original recovery. Grant replacement/revocation acquires staff lifecycle then preservation authority before bulk changes and revalidates caller access after waiting; processor effects therefore linearize with those writers. Exact provider-owned mailbox verification, API retirement authorization and account recovery remain different boundaries.

Deployment compatibility floor: do not enable the contact provider/application feature until every serving API understands pending intent and `EmailRetiredAt`. An older binary can re-adopt retired claims. A rollback while intents or retired flags exist must fence ingress or use a compatible binary; never silently roll back to a pre-D257 API. No feature or provider installation is enabled in main by these tests.

D258 DEFAULT refines D257's remote-call authority: canonical source/approver lifecycle leases precede shared preservation. The actual approval owner's lifecycle remains held through the dispatch/observation, so root revocation of that owner's grant must lock the owner as well as the caller and recheck ownership/authorization afterward. Grant replacement and full staff revoke already use owner authority. Exclusive case/hold/registry/conflict writers remain serialized. Ordinary member writers may share preservation during a stalled provider call; the job does not hold global exclusive authority across the network. This does not weaken the independently confirmed completion or fresh completion cutoff.

D259 DEFAULT adds staff request/status/review forms and a fresh immutable resume approval. The selected approving actor is locked and rechecked before provider effects; selecting another review while a worker waits abandons the stale actor pass. The same operation and exact CAS survive resumption. A sandbox verification link and authorization-code/PKCE exchange can register a distinct subject after release; this does not establish real mailbox ownership/delivery or restore the original account. Retired original login recovery remains separate and automatic reinstatement is refused.

## Meeting-safety external resource verification (DEFAULT D263)

An opted-in external contact can verify a particular meeting resource without a Swoovr account. This does not change the Keycloak member/venue/staff authentication matrix. A random opaque link plus a five-minute destination code authorises only a read-only contact summary; the code grants no login, member session, role or member-only action. Five failures exhaust a challenge; replacement supersedes it. Requests have a 60-second recipient cooldown and destination quotas 3/hour, 10/day.

Store a keyed code hash and only digests of random links/read grants. Grants last at most four hours and within link expiry; Web stores the grant in a link-bound Data Protection-protected HttpOnly, SameSite=Lax cookie, Secure outside Development. Every read checks the current account, consent, recipient and link state as well as expiry; withdrawal/revocation overrides an unexpired cookie. Expired links are not revived by session extension. Neutral verification/unavailable pages expose no meeting details. Token pages and logs follow the [meeting-safety privacy boundary](../delivery/MEETING-SAFETY-IMPLEMENTATION.md); hosted proxy/Cloudflare redaction still requires operational acceptance.

## Approved policy acceptance boundary (D269 DEFAULT)

Keycloak authenticates and owns sessions. Its existing terms checkbox records the confirmed adult attestation, not acceptance of the D264 legal draft. The API owns a separate immutable approved-policy catalogue (initially empty), explicit selected-version requirement and authenticated account/version/digest/server-time acceptance records. Configuration cannot approve a draft; an invalid selected version fails API startup. No selection preserves existing account gates without inventing consent. BFF/native clients only render the server requirement and submit an explicit exact-version choice; no client account, timestamp, digest or approval field is trusted. Essential deletion/export/notices/appeals/safety and review access remain, without lifting sanctions. No token or session is minted. [Implementation, operator trust and validation limits](../delivery/PUBLIC-POLICIES-AND-SAFETY-ADVICE.md).

## Native build environments (D280 DEFAULT)

Keycloak remains the sole authentication/session authority. Native build configuration selects nonsecret issuer/API origins: Development Debug retains D94 loopback through emulator reverse; UAT uses D221’s proposed HTTPS authentication/API subdomains and non-development member realm. Release defaults to UAT, with no local transport exception or simulated push token path. This fills D94’s deferred empty Release endpoint configuration under the owner’s original UAT queue; it does not prove DNS, realm/client provisioning, distribution signing or hosted authentication. Guards reject Development Release and any owned local API target in UAT/Release. D520 (2 December 2026): the MAUI app that carried this configuration and its native UAT guide were removed; the Flutter app (after the web) must keep the same rules and reuses the `swoovr-mobile` client.
