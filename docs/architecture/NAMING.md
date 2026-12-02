# Swoovr naming conventions

Updated 22 October 2026. CONFIRMED by the owner; [D30](../delivery/DECISIONS.md#naming-confirmation--22-october-2026) supersedes the original brand-neutral namespace rule.

## What to use and where

| Surface | Convention / value | Source of truth |
| --- | --- | --- |
| Product, headings, navigation, app title | Swoovr | Product brief and this document |
| .NET namespaces, projects, assemblies | `Swoovr.Api`, `.Web`, `.Mobile`, `.Contracts`, `.Client`, `.Domain`, `.Infrastructure` | `src/Swoovr.*` project files |
| Full / portable solutions | `Swoovr.sln` / `Swoovr.Local.sln` | Repository root |
| Executable policy checks | `Swoovr.Checks` | `tests/Swoovr.Checks` |
| JavaScript browser globals | `SwoovrPalettes`, `SwoovrAppearance`, `SwoovrGuestAppearance` | Generated palette and appearance modules |
| Guest appearance local storage | `swoovr.appearance.guest.v1` | `src/Swoovr.Web/wwwroot/appearance-core.js` |
| Browser test environment variables | `SWOOVR_PLAYWRIGHT_PATH`, `SWOOVR_WEB_URL`, `SWOOVR_BROWSER_OUTPUT` | Optional browser drivers under `tests/` |
| Local Compose project / realm | `swoovr-local` / `swoovr-dev` | `compose.yaml`, `containers/keycloak/swoovr-dev-realm.json` |
| Investigation OAuth client | `swoovr-investigation` | `scripts/auth/security.mjs` |
| Application realms (local) | `swoovr-members-dev`, `swoovr-venues-dev`, `swoovr-staff-dev`; production/UAT drop `-dev` (D31) | `scripts/keycloak_realms.py` |
| Application OIDC clients / API audience | `swoovr-web`, `swoovr-venue-web`, `swoovr-admin-web` / `swoovr-api` | `scripts/keycloak_realms.py` |
| Swoovr token claims | `swoovr_idp`, `swoovr_adult_attested_at` | Realm protocol mappers |
| Member web session cookie | `swoovr.member` | `src/Swoovr.Web/Auth/MemberSignIn.cs` |
| Investigation cookie / resource markers | Lowercase `swoovr` prefix | `scripts/auth/` |
| Mobile application ID | iOS and production Android `com.swoovr.app`; Android UAT and local builds `com.swoovr.app.uat` (D306). The sign-in URL scheme stays `com.swoovr.app`. The MAUI project that set them was removed (D520); the Flutter app (after the web) keeps these IDs | `scripts/keycloak_realms.py` (redirect scheme) |
| Colour studio / exports | `swoovr-colour-studio.html`, `swoovr-…-tokens.css` | `docs/design/` |

Use PascalCase `Swoovr` in C# types and product prose, lowercase `swoovr` in machine identifiers and filenames, and uppercase `SWOOVR_` for shell environment variables. Preserve existing suffixes and casing required by the platform. Do not rename third-party technologies such as Keycloak.

## Why and compatibility

The owner selected one name across product and engineering to remove the former split. This is a source and local-development identity change, not a completed authentication or deployment integration. API routes and safety rules retain their behavior; the status service label is now `Swoovr.Api`.

Guest preferences start under the new storage key; old browser data is not migrated or deleted. Existing local realms, sessions, investigation fixtures and Compose volumes are not migrated or deleted. Follow the [migration record](../delivery/SWOOVR-RENAME-2026-10-22.md) before restarting the sandbox. Mobile signing, store registrations and trademark clearance remain OPEN; the development ID is not proof of ownership or availability.

Real GitHub repository/PR URLs and recorded absolute filesystem paths retain their actual spelling. Git history, old binary screenshots and original artwork are historical evidence, not current UI. Do not fabricate renamed URLs, edit Git internals or rewrite private fixtures to make a text search empty.

App metadata (display name and application ID) will follow the Flutter platform documentation when that app is built (D520). Nothing here verifies signing or store registration.
