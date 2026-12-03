# Google Maps place provider (Places v2, first slice)

Issue #821 (epic #820), D523, 3 December 2026. Status: implemented behind `GoogleMaps__Enabled=false`. **Production use waits for owner/legal approval of the storage, display and refresh architecture (#820 release gate).** Manual place management (D491) is unchanged and needs none of this.

## What it does

Support or Admin pastes a Google Maps link. The API returns a typed, transient preview of the place for staff to check and copy into the place form. Nothing from Google is stored, and nothing is published automatically. Later slices (#823–#825) decide what may be kept. They keep the Google Place ID under its storage exemption, plus independently sourced or partner-supplied fields with provenance.

Based on the owner's prototype `google-place.sh` (repository root; it reads the key from `GOOGLE_MAPS_API_KEY` and contains no credential):

1. `POST https://mapstools.googleapis.com/v1:resolveMapsUrls` with `{"urls":["<link>"]}` returns `entities[0].place` (`places/<id>`), or `failedRequests["0"]` with a `google.rpc.Status` (code 3 means it could not be resolved to a place; code 13 is internal, so retry). See the [Resolution API](https://developers.google.com/maps/ai/maps-experience-agent-tools/resolution-api) docs (read 3 December 2026). It resolves full `google.com/maps/place/…` links and shortened `maps.app.goo.gl/…` links. It does not support query links (`?q=`), and it does not support links that name no single place.
2. `GET https://places.googleapis.com/v1/places/<id>` with `X-Goog-FieldMask: id,displayName,primaryType,types,formattedAddress,addressComponents,postalAddress,location,internationalPhoneNumber,nationalPhoneNumber,websiteUri,regularOpeningHours,businessStatus,priceLevel,googleMapsUri,utcOffsetMinutes,photos` (D532 added `photos`). See [Place Details (New)](https://developers.google.com/maps/documentation/places/web-service/place-details). The prototype's `rating`, `userRatingCount` and `primaryTypeDisplayName` are not requested. Ratings and reviews are not approved.

The key goes only in the `X-Goog-Api-Key` header, on both calls.

## Boundaries

| Layer | Owns |
| --- | --- |
| Domain `Places/GoogleMapsLinks.cs` | Link allow-list, `PlaceLookupStatus` and its wire values and messages, the transient `ProviderPlace` record, `IPlaceDetailsProvider` |
| Infrastructure `Places/GoogleMapsPlaceClient.cs` | Typed HTTP client (IHttpClientFactory), `GoogleMapsOptions` (redacted `ToString`), timeouts, retry, response parsing and size cap |
| Api `Places/GooglePlacePreviews.cs` | `GooglePlacePreviewService` (preview DTO, missing fields, warnings), `GooglePlaceLimits` (rate limits), `AddSwoovrGooglePlaces` |
| Api `Places/SwoovrPlaceEndpoints.cs` | `POST /api/admin/swoovr-places/google-preview`: Support or Admin (`AdminEndpoints.StaffAsync(…, Support)`), `Cache-Control: no-store` |
| Contracts `SwoovrPlaces.cs` | `GooglePlacePreviewRequest`, `GooglePlacePreview`, `GooglePlaceDetails` and parts |
| Client `AdminClient.PreviewGooglePlaceAsync`, `GooglePlaceAvailabilityAsync` (D529: Admin calls the preview with its own 30-second client; the service's overall deadline is 20 s, `GoogleMaps__PreviewDeadlineSeconds`, after which the status is `timeout`) | Admin portal transport. Admin › Places › Add a place (D529, #824) shows the preview, its suggested form values (`prefill`, D524 normaliser) and possible duplicates; `GET …/google-preview` says whether previews can run without calling Google |

No project or table is added. D530 (#825) adds nullable `swoovr_places` columns (migration `PlaceProviderLinks`; see below).

**No member endpoint.** Members still search only Swoovr places (`/api/swoovr-places`). Admins need MFA elevation for this POST, like every other admin POST (D366). Support does not.

**Future partner portal (#827).** The service has no authorisation of its own. It takes a caller key (`staff:<account>` today, later `org:<organisation>`) for rate limiting. A partner endpoint will call the same service behind its own organisation-scoped policy, never staff privileges.

## Link allow-list and SSRF

Swoovr never fetches the pasted link. An accepted link is sent only as JSON data to Google's resolution API, which also resolves shortened links. So no user-chosen host is contacted, and no redirect is followed: the handler has `AllowAutoRedirect=false`, and a 3xx answer is an upstream error.

- **Accepted** links use `https` with no user info and the default port. They are either `maps.app.goo.gl/<token>` (one path segment of letters, digits, `_` or `-`), or `(www.|maps.)google.<com|cc|co.cc|com.cc>/maps/place/…`. They are reduced to scheme, host, path and query (no fragment), at most 2,048 characters.
- **Ambiguous** links point to a search, directions or a map view: `/maps/search`, `/maps/dir`, `/maps/@…`, or `?q=` on `/maps` or `/`.
- **Invalid** is everything else: `http`, other schemes, IP literals, `localhost`, look-alike hosts, `goo.gl/maps`, whitespace or control characters, and backslashes.
- **Place resource.** The `place` value Google returns becomes a request path, so it must match `places/[A-Za-z0-9_-]{1,512}`. If it doesn't, the answer is an upstream error and no second request is made.

## States

The preview's `status` is one of these. HTTP is 200 for all of them, and the body always has the same shape. 401 and 403 are only for callers who aren't allowed.

| Status | When |
| --- | --- |
| `found` | Resolved and details read. `place`, `missingFields` (requested fields Google didn't return) and `warnings` (`closed-permanently`, `closed-temporarily`, `no-opening-hours`, `website-not-https`) |
| `disabled` | `GoogleMaps__Enabled` isn't `true` |
| `missing-key` | Enabled, but no usable key (empty, or containing whitespace or control characters) |
| `invalid-url` | Not on the allow-list, or Google refused it as malformed (400) |
| `ambiguous` | A search, directions or map view, or Google returned more than one entity |
| `not-found` | Resolution failure code 3, no entity, or details 404 or 400 |
| `quota` | 429, or 403 `RESOURCE_EXHAUSTED` |
| `rate-limited` | Swoovr's own limit (below) |
| `upstream-error` | Timeouts or 5xx after retries, other 4xx (403 `PERMISSION_DENIED`, so check the key restrictions; `API_KEY_INVALID`), oversized or unreadable answers |

## DEFAULT limits (D523)

- **Timeouts.** 5 seconds per HTTP attempt. The HttpClient ceiling is 30 seconds.
- **Retry.** At most 3 attempts per call (1 plus 2 retries), with a 250 ms wait doubling to 500 ms. Retries cover timeouts, transport errors, 500, 502, 503, 504 and resolution item code 13. Quota (429) and other 4xx are never retried. The caller's own cancellation is never retried.
- **Rate limit.** Per API process: 10 previews a minute per caller and 60 a minute in total. Set them with `GoogleMaps__RateLimit__PerCallerPerMinute` and `GoogleMaps__RateLimit__GlobalPerMinute`. One preview is one resolution call plus one Place Details call. Google's resolution quota is 600 queries a minute per project.
- **Response cap.** 256 KiB per answer. Text is trimmed, control characters are removed and each value is capped at 512 characters. Only absolute `http(s)` links are kept. Coordinates and UTC offsets are range-checked.

## Configuration and secrets

| Setting | Default | Where |
| --- | --- | --- |
| `GoogleMaps__Enabled` | `false` | Local: `SWOOVR_GOOGLE_MAPS_ENABLED` in `.local/docker.env` (compose.yaml, compose.local.yaml). UAT: `env/api.env`, or the GitHub variable `UAT_GOOGLE_MAPS_ENABLED` |
| `GoogleMaps__ApiKey` | empty | Local: `SWOOVR_GOOGLE_MAPS_API_KEY` in `.local/docker.env`. UAT: `env/api.env`, or the GitHub secret `UAT_GOOGLE_MAPS_API_KEY`. Azure: Key Vault binding `google-maps-key` (`infra/uat/secret-bindings.json`) |

The key never appears in git, a URL, the UI or a log:

- It is sent only as a request header.
- The HTTP client's logging is removed (`RemoveAllLoggers`).
- `GoogleMapsOptions.ToString()` prints only `key=set` or `key=missing`.
- Provider logs hold only the stage, attempt, HTTP status and outcome. They never hold the link, the place id, the response body or exception text.

Checks prove the key and the link are absent from every log line.

## Google Cloud setup (operator)

1. **Project.** Use a dedicated Google Cloud project for each environment (UAT and production) with billing enabled.
2. **APIs.** Enable only **Places API (New)** (`places.googleapis.com`) and **Maps Experience agent tools** (`mapstools.googleapis.com`).
3. **Server key.** Under *APIs & Services › Credentials*, create an API key and set its restrictions:
   - **API restrictions:** Places API (New) and Maps Experience agent tools only.
   - **Application restrictions:** *IP addresses*, set to the API server's outbound public address (UAT: the `uat-01` VM's public IPv4; production: the egress address of the hosting platform). Don't use HTTP referrer restrictions: this is a server key, never sent to a browser.
4. **Quotas and budget.** Under *Quotas*, cap Place Details (New) requests per day and per minute at a level the team accepts. Resolution is billed at $0 under *Text Search Essentials (IDs Only)*, but it still has its 600 a minute project quota. The requested fields put Place Details in the **Enterprise** SKU, because of phone numbers, website, opening hours and price level. Set a billing budget with alerts.
5. **Store the key.** Put the key only in the GitHub `uat` environment secret `UAT_GOOGLE_MAPS_API_KEY` (or `env/api.env` on the host), then deploy. Turn previews on with `UAT_GOOGLE_MAPS_ENABLED=true` only after the #820 approval covers that environment.

### Rotating the key

1. Create a second key with the same restrictions.
2. Put the new value in `UAT_GOOGLE_MAPS_API_KEY` (or `env/api.env`), deploy or recreate the `api` service, and run one preview from Admin › Places.
3. Delete the old key in Google Cloud.
4. Record the date and the reason (routine or exposure). Don't record any key material.

Rotate immediately if a key may have been exposed. Rotate at least every 12 months (DEFAULT).

### Turning it off

Set `GoogleMaps__Enabled=false` (or `UAT_GOOGLE_MAPS_ENABLED=false`) and recreate the API. Previews then answer `disabled`, and manual entry continues.

## Place photos (D532, #828)

The Place Details field mask includes `photos`. Up to 10 are read (name, size, author names and `https` author links), kept only for the preview, and sent to the browser as opaque, caller-bound, 15-minute tokens (never the photo name).

- **Media.** `GET https://places.googleapis.com/v1/{name}/media?maxWidthPx=N&maxHeightPx=N&skipHttpRedirect=true` with the key header returns `photoUri`. Its host must be `lh3`–`lh6.googleusercontent.com` (https, default port, no user info); the bytes are then fetched without the key or redirects, capped at 10 MB and sniffed. A 400 or 404 from the media call means the name expired (`google-photo-expired`).
- **Sizes.** 320 px thumbnails, an 800 px larger preview, a 1600 px import.
- **Limits.** 60 a minute per caller, 300 in all, an 8-second deadline per photo (`Places__Photos__RateLimit__PerCallerPerMinute`, `…__GlobalPerMinute`, `Places__Photos__DeadlineSeconds`).
- **Routes (Support or Admin).** `GET /api/admin/swoovr-places/google-photos/{token}?size=thumb|large` (no-store, nosniff; Admin proxies it at `/places/google-photos/{token}`), `GET|PUT|DELETE /api/admin/swoovr-places/{id}/cover` and `POST …/{id}/cover/google`.
- **Keeping a Google photo.** Only when `Places__Photos__GoogleRehostAllowed=true` (default `false`; compose `SWOOVR_PLACES_GOOGLE_REHOST_ALLOWED`, UAT `env/api.env`). Otherwise the import answers 409 `google-photo-import-off` and staff upload a photo they're authorised to use. An import goes through the media pipeline (purpose `place-cover`), which keeps only its own re-encoded copy in R2.
- **Billing.** Each thumbnail, preview or import is one Place Photos call; set its quota and budget alongside Place Details.
- **Legal.** Google's terms restrict storing photos and require the photographers' attribution wherever a photo shows. Turn on rehosting only with documented approval covering it (#820).

## Legal gate (#820)

Google's [Places policies](https://developers.google.com/maps/documentation/places/web-service/policies) and the [Maps service terms](https://cloud.google.com/maps-platform/terms/maps-service-terms) restrict caching, storing and redistributing provider content, and they require attribution.

This slice stores nothing: no raw response, no provider-derived field and no cache. The preview carries `attribution: "Google Maps"` for display, and the page that shows it (#824) must show that attribution.

Staff review does not lift these restrictions. Any persistence beyond the Place ID needs documented owner/legal approval first.

## Evidence

`tests/Swoovr.Checks/GooglePlaceProviderChecks.cs` uses fake HTTP and makes no outbound request (`--google-places-checks`; it is also in the default run). It covers:

- the allow-list and SSRF cases;
- the exact requests;
- success, not-found, ambiguous, quota and upstream outcomes;
- retry and backoff;
- timeouts and cancellation;
- hostile answers;
- log and options redaction;
- missing fields and warnings;
- rate limits;
- configuration defaults.

`UncoveredRoutePersistenceChecks` (PostgreSQL, `--route-checks`) covers the route's authorisation (anonymous, member, Business, Legal, unelevated Admin refused; Support and Admin allowed), the `no-store` header, the body shape and that nothing is saved.

Not run: any real Google request.

## Linkage and the manual Re-run check (D530, #825)

| Layer | Owns |
| --- | --- |
| Domain `Places/PlaceChecks.cs` | `PlaceCheckOutcome`, `PlaceFieldSource`, `PlaceProvenance` (canonical field keys, wire values, Place ID rule, sources after a save); `SwoovrPlace.GooglePlaceId`, `LastCheckedAt`, `LastCheckOutcome`, `FieldSources`, `Revision` (xmin) |
| Domain `GoogleMapsLinks.cs` | `IPlaceDetailsProvider.DetailsAsync(placeId)` |
| Infrastructure `GoogleMapsPlaceClient.DetailsAsync` | Place Details by a stored ID (one `GET places/<id>`, same field mask, caps, retries and log rules; invalid ids never sent) |
| Infrastructure `Persistence/PlaceHoursJson.cs` (`PlaceFieldSourcesJson`) | `field_sources` jsonb: source words only |
| Api `Places/PlaceRechecks.cs` | The comparison, outcomes, fingerprint and selective apply (transient) |
| Api `Places/SwoovrPlaceEndpoints.cs` | `POST …/{id}/check` (Support, Admin), `…/{id}/check/apply`, `…/{id}/link/review`, `…/{id}/link`, `…/{id}/unlink` (Admin) |
| Admin `Pages/Place.razor` | The Google Maps card on the place page |

**Stored:** the Place ID (Google's Place ID exemption; unique where set), the last check's time and outcome word, and one source word per canonical field. **Never stored:** the provider's response, types, ratings, URLs, hours, the comparison or any history of differences. A field taken through **Apply** (or kept from an Add a place preview) is provider-derived content in the Swoovr directory: allowed only once the #820 approval covers it. With `GoogleMaps__Enabled=false` no provider call is made, so nothing provider-derived can reach a save.

**Who triggers a request:** staff only (Support checks; Admin links, applies). Members never trigger a Google request, and there is no background or bulk refresh. Each check, link or apply takes one token from the D523 rate limits (`staff:<account>`).

**Outcomes** (recorded): `found` (linked), `unchanged`, `changed`, `closed`, `moved`, `not-found`, `quota`, `error`. Not recorded (nothing asked): `not-linked`, `disabled`, `missing-key`, `rate-limited`. Needs attention lists `changed`, `moved`, `closed` and `not-found`.

**Stale answers and concurrency:** a check returns the place's `revision` (PostgreSQL `xmin`) and a `fingerprint` of the provider's answer. Apply re-asks the provider and refuses with 409 `stale` (the place changed) or 409 `provider-changed` (the answer changed); the save itself also uses `xmin` as a concurrency token. Linking quotes the revision too.
