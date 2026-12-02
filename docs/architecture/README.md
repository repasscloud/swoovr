# Architecture baseline

Updated 2 December 2026. Eight application projects: the original seven plus `Swoovr.Web.Client`, added for Interactive WebAssembly under Q03/D59, and `Swoovr.Admin`, the separate administration app under Q35/D136 (both owner-authorised), less `Swoovr.Mobile`, the MAUI app, removed under Q211/D520. The mobile apps will be built in Flutter, after the web, outside the .NET solution; they will call the same API (including `/api/me/devices`) and reuse the `swoovr-mobile` Keycloak client. The foundation and partial discovery/connection prototypes are integrated; the product is incomplete. Application persistence exists for accounts (PostgreSQL through EF Core in Infrastructure, D68); the API validates Keycloak tokens itself. The local Keycloak investigation harness is separate from application authentication. See [current status](../delivery/STATUS.md) for delivered slices and [naming](NAMING.md) for Swoovr identifiers.

| Project | Owns | References |
| --- | --- | --- |
| Contracts | DTOs, explicit stable wire values | None |
| Client | Typed HTTP transport; client-safe helpers | Contracts |
| Domain | Entities and authoritative business policies | None |
| Infrastructure | Database, identity, media, billing adapters | Domain |
| Api | Composition root, endpoints, server authorization | Contracts, Domain, Infrastructure |
| Web | Blazor Web App host: Static SSR pages, sign-in, the backend-for-frontend (`/bff/`) that holds member tokens server-side | Client, Web.Client |
| Web.Client | Interactive WebAssembly components for signed-in features; calls the API only through `/bff/` with `MemberClient` | Client |
| Admin | Separate administration web app (D136): Blazor with server-side rendering only, staff-realm sign-in, calls the admin API server-side with `AdminClient`; moderation queue, cases, appeals and account tools | Client |

**Non-.NET services (D384, CONFIRMED 20 November 2026).** `services/image-moderation` is the photo screening service (Python/FastAPI: NudeNet, Freepik NSFW, Project Arachnid Shield). It is a separately built container, not an application project. Nothing in `src/` references it: the API calls it over HTTP (`IMediaScreening`, `Media:Screening:*`) on a private network, and it holds no database, storage, policy or decision. The API owns malware scanning (one shared ClamAV), the screening policy, moderation states and the admin queue. Add another `services/` entry only for a separately deployed non-.NET process, with owner approval, never by habit.

Test projects can reference layers under test. Do not reference Infrastructure or Domain from UI code to bypass API enforcement. Domain interfaces belong with the rules that need them; application orchestration initially lives in API feature folders. Split an Application project only once complexity justifies it.

DEFAULT: modular monolith with one API, PostgreSQL persistence (CONFIRMED for local development, D68; `SwoovrDbContext` and migrations in Infrastructure, used from API feature folders), private object media storage, durable background processing when introduced. The local Compose stack runs PostgreSQL 17 on 127.0.0.1:5433; without a connection string the API stores nothing and every account-dependent route answers 503 or denies (fail closed). No Kubernetes, extra portal hosts, queue, Redis or worker project is required by the scaffold.

CONFIRMED (Q03, D59): `swoovr.app` is one Blazor Web App. Public, sign-in and callback pages are Static SSR in Web; signed-in features are Interactive WebAssembly components in Web.Client, rendered without prerendering (DEFAULT, so member data is never rendered into server HTML); no Interactive Server or Auto. The browser holds only an HttpOnly session cookie; Web's backend-for-frontend adds the API token and forwards an allow-list of member routes, and only requests carrying `X-Swoovr-Bff: 1`. `scripts/check_naming.py` enforces the project set, that Web, Web.Client and Admin never reference Domain or Infrastructure, that the member app never references Admin and that the BFF allow-list holds no admin route.

Keycloak handles authentication; API policies own application roles, venue scope, member privacy and access. Authentication is not identity verification. The role matrix and provider-contract gate are in [authentication](AUTHENTICATION.md).

Dependency versions: SDK pinned in global.json; every project targets net10.0 and no .NET workload is needed (D520). `Swoovr.sln` and `Swoovr.Local.sln` now hold the same projects.

Official reference used for template/render-mode selection: [Microsoft Blazor render modes](https://learn.microsoft.com/aspnet/core/blazor/components/render-modes?view=aspnetcore-10.0).

API paths and client contract dates follow [API versioning](API-VERSIONING.md), D211/D222.

D223/D224: conversation closure and its recipient centre/outbox item commit together. Existing API notification services own deduplicated dispatch/recovery; per-device attempts record acceptance or uncertainty rather than claiming device delivery. No separate worker project is introduced.

Push provider boundaries, secure device registration and required operator/native acceptance steps are in [PUSH-NOTIFICATIONS.md](PUSH-NOTIFICATIONS.md) (D226–D228).

### Retention authority (D231–D233)

The API retention services use existing Domain policy and Infrastructure persistence; no project is added. See [retention schedule](../delivery/RETENTION-SCHEDULE.md). Account-state, media, global preservation and per-case/per-hold advisory leases order source mutation and disposal across replicas. Coverage changes take exclusive global authority; ordinary saves and destructive work take shared authority. Explicit outer leases cover bulk SQL/object deletion and commits. Conversation row locks follow the global barrier. Evidence numbering and custody chain writes commit while the hold mutex is owned. Unknown provenance or hold status postpones disposal.

Data-key configuration and the stable legacy fallback boundary are documented in [DATA-KEYS.md](DATA-KEYS.md), D234. The existing Checks project references the API to test actual key consumers; this is a test-layer reference permitted above, not a new application project or a UI bypass.


D255 DEFAULT adds a provider artifact inside the existing Keycloak authentication boundary, not another .NET application project. `containers/keycloak/contact-policy` compares/retire bindings inside the provider transaction and enforces its minimal policy in the provider database. The API must never directly write that database. The Java/internal-JPA interfaces are pinned to26.8.1, compile toJava21 and fail on an untested provider version; upgrades require actual isolated compatibility tests. Main realm/image is unchanged; application orchestration and staff authorization/durable recovery remain to be connected.

D261 recovery stays inside the existing API/infrastructure boundaries: API-owned snapshot/private-media bundling and hold-aware reconciliation, operator-only Python encryption/storage transport and an excluded operations readiness schema. It adds no application project or public authentication endpoint. [Backup/restore boundary and operator procedure](../delivery/BACKUP-RESTORE.md).

D262 bounded audit expiry uses the existing API/persistence projects: a database-owned checkpoint and validated prefix-expiry function preserve surviving hashes. Append/read/expiry share chain authority; operational minimisation joins preservation authority. Hosted runtime roles receive only required function execution, not checkpoint writes; migration/database owners remain privileged. No additional project. See the delivery retention schedule for conservative source guards.

### Meeting safety resource boundary (DEFAULT D263)

Meeting safety remains within existing projects: Domain policies/entities, Infrastructure mappings/migrations, Contracts/Client transport, API orchestration/schedule/outbox/retention and Web presentation. Authenticated member operations use Keycloak and existing API account gates. Web's anonymous Static SSR contact pages call narrowly scoped public API resources server-side; destination-code verification issues only a read-only resource grant, never a member session. The protected HttpOnly SSR cookie is link-bound; every API read revalidates consent, account/recipient/link availability and expiries.

The API owns server clocks, idempotent scheduling, quotas, outcome records and hold/report-aware disposal. Device dialler/SMS composition and optional coordinates remain client-side; no location feed or emergency dispatch subsystem is introduced. [Meeting safety boundaries](../delivery/MEETING-SAFETY-IMPLEMENTATION.md) distinguish resource expiry from session closure and ordinary/preserved records. Final hosted logging, provider/device and integration acceptance remain separate from these architectural choices.

Individual content moderation (D265) remains in existing feature layers: case-scoped exact-source previews/mutations and authorisation in API; domain decision/source policies; independent EvidenceSeal original/reason plus immutable integrity hash in Infrastructure; shared neutral standing/message projections in Client; existing Admin SSR and member WASM chat views. No new project or authentication mechanism. The existing typed message upsert carries removal markers; initial/reconnected histories reconcile and observed markers cannot be downgraded by older responses. New encrypted sources participate in preservation, evidence key rotation and independent case-content/record expiry. See [boundary and clocks](../delivery/INDIVIDUAL-CONTENT-REMOVAL.md).


D266 keeps text-harm boundaries inside the existing projects: Domain owns the replaceable bounded detector and candidate/intent state; Api commits encrypted inspection work with source writes, resolves actual server history and staff authority, and processes own-initiative cases; Infrastructure maps their durable lifecycle; Contracts/Client carry restricted staff projections and shared draft privacy copy. No external text provider, fabricated member reporter, automatic sanction or new project is introduced. Retained message participants remain conflict provenance after source loss.


D267 adds source-bound report outcome checkpoints in existing Domain/Infrastructure and transactional producers in Api. Composite report/case/reporter provenance, monotonic metadata revisions, current centre ownership/recipient checks and source-clock cleanup prevent orphan or private-content notifications. Shared Client support copy feeds existing Web/native surfaces; no new service/project or reporter push/email dispatcher is introduced. Existing sanction/member notices remain independent post-commit effects.

Application email remains an Infrastructure adapter composed by API/operator commands, with authentication email owned separately by Keycloak. See [APPLICATION-EMAIL.md](APPLICATION-EMAIL.md) (D274) for explicit MailerSend selection, local SMTP boundaries and acceptance/uncertainty semantics. No project is added.

Private member appearance uses existing Domain/Infrastructure persistence and API-owned authorization/revision/lifecycle checks. The typed client/portable cache remain client-safe. See [APPEARANCE-ACCOUNT-CONTRACT.md](APPEARANCE-ACCOUNT-CONTRACT.md), D277; actual UI/storage wiring is the next appearance slice.

D279 compiles the same server-only `src/Hosting` source into Api, Web and Admin. It owns hosted configuration/proxy/security-header composition, with no extra project or UI dependency on API/Infrastructure/Domain. The API separately owns database/schema/restore readiness; portals make a bounded health request to the API. See [hosted configuration](../delivery/HOSTED-CONFIGURATION-AND-HEALTH.md). Existing typed clients and authentication ownership are unchanged.


### Ticketing integration foundations (DEFAULT, 4 November 2026)

Zammad owns correspondence, queues, state and assignment; Swoovr retains authoritative reports/cases/evidence/enforcement/appeal outcomes. The existing Domain owns `ITicketingProvider` and safe projections; Infrastructure owns the typed Zammad HTTP adapter and EF mappings; API owns durable customer/write orchestration and signed webhook intake. Integration state stores identifiers, request/body digests and recovery clocks, never a second conversation store. Existing report references are unchanged. No project is added. [Current coverage and remaining work](../delivery/zammad/IMPLEMENTATION.md) distinguish these foundations from unimplemented member/guest/staff client workflows. The external provider's `/api/v1` never changes Swoovr's stable date-versioned routes.

Official bots answer through a provider contract inside the existing API, Domain and Infrastructure layers. Turns are written in the send transaction and handled by a background worker. Phase one is deterministic only (D503, D506). No project is added. See [BOTS.md](BOTS.md).

The Google Maps place provider (D523, #821) stays in the existing layers. Domain holds the link allow-list and the provider contract, Infrastructure holds the typed HTTP client, Api holds the preview service, rate limits and the Support/Admin route, and Contracts holds the preview DTO. It stores nothing and is off by default. No project or migration is added. See [GOOGLE-PLACES-PROVIDER.md](GOOGLE-PLACES-PROVIDER.md).

Place ownership (D531, #826) also stays in the existing layers. Domain holds `VenueOrganisation`, `PlaceClaim` and `PlacePartnerScope`; Infrastructure holds the `PlaceOwnership` migration; Api holds `PlaceOwnershipService` and the Admin routes. The organisation id is the existing venue partner tenant key (`role_grants.venue_id`), so no parallel identity system is added. The future partner portal (#827) reuses the same service behind an organisation-scoped policy. No project is added. See [PLACE-OWNERSHIP.md](PLACE-OWNERSHIP.md).

Place cover photos (D532, #828) also stay in the existing layers. Domain holds the photo records, the media host allow-list and `SwoovrPlacePhoto`; Infrastructure's Google client implements `IPlacePhotoProvider` and maps `swoovr_place_photos` (migration `PlacePhotos`); Api holds the opaque preview tokens, photo limits, the cover routes and the pipeline hook that promotes a passed `place-cover` upload; Admin holds the picker and the place page's cover section; Web.Client shows the cover on the member place card. Covers reuse the media pipeline and store (R2); no project is added.
