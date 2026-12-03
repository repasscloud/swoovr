# Place ownership (Places v2, ownership foundation)

Issue #826 (epic #820), D531, 3 December 2026. Status: implemented for Admin. The partner self-service portal is #827 and is not built.

## Audit of what already existed

- **Venue partner identity (reused, unchanged).** The Keycloak `swoovr-venues` realm (D31): email and password or an emailed link, never social sign-in. In Swoovr, a venue partner is an account with a `VenuePartner` role grant whose `venue_id` names its tenant (`role_grants.venue_id`, `invitations.venue_id`). `AccessSession.VenueIds` carries those ids, and `AccountAccessPolicy.Allows(session, VenuePartner, id)` admits a fresh, verified, direct (email/password or email link) venues-realm session for one of them.
- **Place hook (reused).** `swoovr_places.claimed_by_venue_id` and the `Claimed` status (D491, #712). Nothing set them before this slice.
- **No organisation record, no claim record, no partner portal.** #42, #196 and #206 describe organisations, organisation roles and the Partner app as later work.

## Model (migration `PlaceOwnership`)

| Table | Holds |
| --- | --- |
| `venue_organisations` | `id` (the same id as the venue partner `venue_id` tenant key), `name`, `name_key` (unique, case and accents ignored), `created_at`, `created_by`. A business record, **not an identity**: no credentials, no members. #42/#206 extend it (profile, verification, organisation roles). |
| `place_claims` | `place_id`, `organisation_id`, `status` (`Pending`, `Approved`, `Rejected`, `Revoked`), `requested_at/by`, `decided_at/by`, `reference` (how staff verified it), `ended_at/by`, `end_reason` (`revoked`, `transferred`). Kept as history. |
| `swoovr_places.claimed_by_venue_id` | The current owner, a copy of the approved claim, now a foreign key to `venue_organisations`. Set and cleared only by the ownership service, in the same transaction as the claim. |

Rules enforced by the database:
- `ix_place_claims_one_owner`: unique `place_id` where `status = 'Approved'`, so a place has one owner even when two approvals race.
- `ix_place_claims_one_pending`: one pending claim per organisation and place.
- One organisation can own any number of places (no limit on `organisation_id`).

The migration leaves every existing place unclaimed. A stray `claimed_by_venue_id` or a `Claimed` status without an approved claim is cleared to `Listed` (none were expected).

## Services and authorisation

`Swoovr.Api.Places.PlaceOwnershipService` is the only code that changes ownership. It does no role checks itself; callers authorise first.

| Caller | Methods | Authorisation |
| --- | --- | --- |
| Admin › Places (`PlaceOwnershipEndpoints`) | `AssignAsync` (assign or transfer), `RevokeAsync`, `ApproveAsync`, `RejectAsync` | `AdminEndpoints.StaffAsync(…, Admin)`; MFA elevation for every admin write (D366, `MfaPrivilegedMiddleware`). Support reads (`GET …/ownership`, the list column and filter) and has no write route. Business, Legal, Trust & Safety and members are refused. |
| Partner portal (#827, later) | `PartnerRequestAsync`, `PartnerPlacesAsync`, `PartnerPlaceAsync` | A `PlacePartnerScope` built only by `PlacePartnerScope.ForSession(session, account, organisation, AccountAccessPolicy)`. It covers only organisations the validated venues session belongs to. Partners can request a claim, never approve one. |

Retire and restore (`RetireAsync`) take the same lock, so status always matches ownership: Claimed exactly when owned, unless Retired. A place edit never writes status. Every change locks the place row (`SELECT … FOR UPDATE`) in one transaction and needs the owner the caller saw (`expectedOwnerId`), so a concurrent change is refused (409 `owner-changed`) instead of overwritten. Audit entries carry ids only: `swoovr-place.owner-assigned`, `…owner-transferred` (`from=`, `to=`), `…owner-revoked`, `…claim-requested`, `…claim-approved`, `…claim-rejected`, `venue-organisation.created`.

Nothing infers ownership from a Google listing, an email address or domain, or a place import. Staff record how they verified the business in `reference` (required to approve). The reference is shown to Admin only.

## Members

Members see only `claimed` (the violet mark, D491) in the type-ahead and on the place card. No owner id, name or account is ever in a member response.

## Extension points for the partner portal (#827)

1. A partner endpoint resolves the caller with `AccountResolver`, then builds `PlacePartnerScope.ForSession(...)`. A null scope means 403 (or 404 for a place id).
2. It calls the `Partner…` methods with that scope and never the staff routes or staff roles. Tenant isolation is enforced in the service: another organisation's id gives `Denied`, another tenant's place gives null.
3. Place edits by partners reuse the same place validation (`SwoovrPlacePolicy`, D528 details) through a service shaped like `SwoovrPlaceEndpoints.Apply`, gated by `PartnerPlaceAsync`. That edit service is not built yet.
4. Claim evidence (documents) and its retention, competing-claim review UI, and organisation-level roles (Owner, Admin, Location Manager) are #827/#206 work. `place_claims.reference` is a short staff note, not evidence storage.
5. Google provider calls by partners go through `GooglePlacePreviewService` with an `org:<organisation>` caller key and the #820 licence gate (see [GOOGLE-PLACES-PROVIDER.md](GOOGLE-PLACES-PROVIDER.md)).
