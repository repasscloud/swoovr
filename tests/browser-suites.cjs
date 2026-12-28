// D501: the one registry of browser suites. Every tests/**/*.browser.cjs file is listed here once, with how it runs, and
// the three runners read their lists from it:
//   owned: true          tests/auth/run-owned.cjs runs it by `name` (SWOOVR_OWNED_SUITES=<name>,...).
//   meeting: <n>         tests/meeting/isolated.browser.cjs runs it as regression <n> (SWOOVR_MEETING_REGRESSIONS=1). Its
//                        selectors stay paths, and n is the run order.
//   adminScenario: <s>   tests/admin/run-isolated.cjs runs it for SWOOVR_ADMIN_TEST_SCENARIO=<s> (`shell` is the default).
//   via: <file>          another runner file drives it (named here).
//   runner: true         it is itself a runner that starts its own hosts.
//   standalone: true     run it on its own with `node <path>` against the local platform (TESTING.md says how).
// Flags: needsExternal names a service beyond the managed local platform ('zammad', 'image-processing', 'r2', 'stripe');
// slow: true marks a suite that takes minutes by design.
// `node --test tests/auth/owned-runner.test.cjs` (run by scripts/check.sh) fails when a suite isn't registered here.
const fs = require('node:fs'), path = require('node:path');

const suites = Object.freeze([
  Object.freeze({ name: 'messaging-lifetime', path: 'tests/messaging/lifetime.browser.cjs', owned: true }),
  Object.freeze({ name: 'unanswered-limit', path: 'tests/messaging/unanswered-limit.browser.cjs', owned: true }),
  Object.freeze({ name: 'notifications', path: 'tests/notifications/notifications.browser.cjs', owned: true, meeting: 45 }),
  Object.freeze({ name: 'members', path: 'tests/auth/members.browser.cjs', owned: true, meeting: 2 }),
  Object.freeze({ name: 'onboarding', path: 'tests/accounts/onboarding.browser.cjs', owned: true, meeting: 3 }),
  Object.freeze({ name: 'profile-onboarding', path: 'tests/accounts/profile-onboarding.browser.cjs', owned: true }),
  Object.freeze({ name: 'mode-names', path: 'tests/profiles/mode-names.browser.cjs', owned: true, meeting: 4 }),
  Object.freeze({ name: 'mode-photos', path: 'tests/media/mode-photos.browser.cjs', owned: true, meeting: 5 }),
  Object.freeze({ name: 'person-profile', path: 'tests/profiles/person-profile.browser.cjs', owned: true }),
  Object.freeze({ name: 'request-pause', path: 'tests/connections/request-pause.browser.cjs', owned: true }),
  Object.freeze({ name: 'mode-pause', path: 'tests/profiles/mode-pause.browser.cjs', owned: true }),
  Object.freeze({ name: 'discovery-guidance', path: 'tests/discovery/guidance.browser.cjs', owned: true, meeting: 25 }),
  Object.freeze({ name: 'review-workflows', path: 'tests/media/review-workflows.browser.cjs', owned: true }),
  Object.freeze({ name: 'accounts', path: 'tests/auth/accounts.browser.cjs', owned: true, meeting: 1 }),
  Object.freeze({ name: 'support-closed', path: 'tests/support/closed.browser.cjs', owned: true }),
  Object.freeze({ name: 'didit', path: 'tests/verification/didit.browser.cjs', owned: true }),
  Object.freeze({ name: 'name-check', path: 'tests/verification/name-check.browser.cjs', owned: true }),
  Object.freeze({ name: 'phone', path: 'tests/accounts/phone.browser.cjs', owned: true, meeting: 20 }),
  Object.freeze({ name: 'deletion', path: 'tests/accounts/deletion.browser.cjs', owned: true, meeting: 44 }),
  Object.freeze({ name: 'modes', path: 'tests/profiles/modes.browser.cjs', owned: true, meeting: 6 }),
  Object.freeze({ name: 'badges', path: 'tests/profiles/badges.browser.cjs', owned: true }),
  Object.freeze({ name: 'matching', path: 'tests/discovery/matching.browser.cjs', owned: true, meeting: 26 }),
  Object.freeze({ name: 'location-privacy', path: 'tests/discovery/location-privacy.browser.cjs', owned: true }),
  Object.freeze({ name: 'explore-cards', path: 'tests/profiles/explore-cards.browser.cjs', owned: true }),
  Object.freeze({ name: 'traveller-search', path: 'tests/travel/traveller-search.browser.cjs', owned: true, meeting: 29 }),
  Object.freeze({ name: 'near-me', path: 'tests/discovery/near-me.browser.cjs', owned: true }),
  Object.freeze({ name: 'near-me-discovery', path: 'tests/discovery/near-me-discovery.browser.cjs', owned: true }),
  Object.freeze({ name: 'near-me-web', path: 'tests/discovery/near-me-web.browser.cjs', owned: true }),
  Object.freeze({ name: 'connections-web', path: 'tests/connections/connections-web.browser.cjs', owned: true }),
  Object.freeze({ name: 'chats-web', path: 'tests/messaging/chats-web.browser.cjs', owned: true }),
  Object.freeze({ name: 'chat-layout', path: 'tests/messaging/chat-layout.browser.cjs', owned: true }),
  Object.freeze({ name: 'report-dialog', path: 'tests/moderation/report-dialog.browser.cjs', owned: true }),
  // D495 (#197): restricted members see which feature is paused (PR #752).
  Object.freeze({ name: 'restricted-feature', path: 'tests/moderation/restricted-feature.browser.cjs', owned: true }),
  Object.freeze({ name: 'meetups-web', path: 'tests/messaging/meetups-web.browser.cjs', owned: true }),
  Object.freeze({ name: 'meetup-feedback', path: 'tests/messaging/meetup-feedback.browser.cjs', owned: true }),
  Object.freeze({ name: 'chat-location', path: 'tests/messaging/chat-location.browser.cjs', owned: true }),
  Object.freeze({ name: 'chat-library', path: 'tests/messaging/chat-library.browser.cjs', owned: true }),
  Object.freeze({ name: 'chat-albums', path: 'tests/messaging/chat-albums.browser.cjs', owned: true }),
  Object.freeze({ name: 'profile-details', path: 'tests/profiles/profile-details.browser.cjs', owned: true }),
  Object.freeze({ name: 'moderation-pages', path: 'tests/admin/moderation-pages.browser.cjs', owned: true }),
  Object.freeze({ name: 'founding-member', path: 'tests/admin/founding-member.browser.cjs', owned: true }),
  Object.freeze({ name: 'admin-bots', path: 'tests/admin/bots.browser.cjs', owned: true }),
  // Issue 771 (stage 1): bot chats end to end in all four modes (welcome, menu, cards, typed text, fallback, layout).
  Object.freeze({ name: 'bot-chat-web', path: 'tests/messaging/bot-chat-web.browser.cjs', owned: true }),
  // Issue 771 (stage 2) for issue 768: Admin → Bot conversations, staff reply as "Swoovr team", a block cancels.
  Object.freeze({ name: 'admin-bot-handoff', path: 'tests/admin/bot-handoff.browser.cjs', owned: true }),
  // D509 (#767): Admin conversation flow editor, preview and publishing.
  Object.freeze({ name: 'admin-bot-flows', path: 'tests/admin/bot-flows.browser.cjs', owned: true }),
  // Q207 (D522, #743): decisions on cases about staff need an admin and the Trust and Safety Leader to sign off.
  Object.freeze({ name: 'admin-staff-signoff', path: 'tests/admin/staff-signoff.browser.cjs', owned: true }),
  // Q208 (D525, #449): voice introductions: upload, ffmpeg re-encode, staff approval, chosen modes, report, removal.
  Object.freeze({ name: 'media-voice', path: 'tests/media/voice.browser.cjs', owned: true }),
  Object.freeze({ name: 'intimate-details', path: 'tests/profiles/intimate-details.browser.cjs', owned: true }),
  // Issue 818 (D539): social links and websites, each approved by a person.
  Object.freeze({ name: 'social-links', path: 'tests/profiles/social-links.browser.cjs', owned: true }),
  Object.freeze({ name: 'site-banner', path: 'tests/notifications/site-banner.browser.cjs', owned: true }),
  // Issue 595: the screenshots in docs/sop/admin-announcements-site-banner.md (run it again to refresh them).
  Object.freeze({ name: 'sop-announcements', path: 'tests/sop/announcements.browser.cjs', owned: true }),
  Object.freeze({ name: 'swoovr-places', path: 'tests/places/swoovr-places.browser.cjs', owned: true }),
  Object.freeze({ name: 'broadcast', path: 'tests/notifications/broadcast.browser.cjs', owned: true }),
  Object.freeze({ name: 'button-widths', path: 'tests/accessibility/button-widths.browser.cjs', owned: true }),
  Object.freeze({ name: 'favourites', path: 'tests/profiles/favourites.browser.cjs', owned: true }),
  // Issue 573 (D547): private profile share links.
  Object.freeze({ name: 'profile-sharing', path: 'tests/profiles/profile-sharing.browser.cjs', owned: true }),
  Object.freeze({ name: 'explicit-chat', path: 'tests/messaging/explicit-chat.browser.cjs', owned: true }),
  Object.freeze({ name: 'photo-verified', path: 'tests/verification/photo-verified.browser.cjs', owned: true }),
  Object.freeze({ name: 'home-city-check', path: 'tests/location/home-city-check.browser.cjs', owned: true }),
  Object.freeze({ name: 'settings-nav', path: 'tests/member/settings-nav.browser.cjs', owned: true }),
  Object.freeze({ name: 'accessibility-interactions', path: 'tests/accessibility/interactions.browser.cjs', meeting: 47, owned: true }),
  Object.freeze({ name: 'accessibility-pages', path: 'tests/accessibility/pages.browser.cjs', meeting: 46 }),
  Object.freeze({ name: 'accounts-beta-admin', path: 'tests/accounts/beta-admin.browser.cjs', meeting: 19 }),
  Object.freeze({ name: 'accounts-beta-invitations', path: 'tests/accounts/beta-invitations.browser.cjs', meeting: 21 }),
  Object.freeze({ name: 'accounts-founder-capacity', path: 'tests/accounts/founder-capacity.browser.cjs', meeting: 22 }),
  Object.freeze({ name: 'admin-accounts', path: 'tests/admin/accounts.browser.cjs', adminScenario: 'accounts' }),
  Object.freeze({ name: 'admin-beta', path: 'tests/admin/beta.browser.cjs', adminScenario: 'beta' }),
  Object.freeze({ name: 'admin-media-review', path: 'tests/admin/media-review.browser.cjs', adminScenario: 'media' }),
  Object.freeze({ name: 'admin-presentation', path: 'tests/admin/presentation.browser.cjs', adminScenario: 'presentation' }),
  Object.freeze({ name: 'admin-registration', path: 'tests/admin/registration.browser.cjs', adminScenario: 'registration' }),
  Object.freeze({ name: 'admin-sessions', path: 'tests/admin/sessions.browser.cjs', adminScenario: 'sessions' }),
  Object.freeze({ name: 'admin-shell', path: 'tests/admin/shell.browser.cjs', adminScenario: 'shell' }),
  Object.freeze({ name: 'analytics-scorecard', path: 'tests/analytics/scorecard.browser.cjs', meeting: 23 }),
  Object.freeze({ name: 'api-versioning', path: 'tests/api/versioning.browser.cjs', standalone: true }),
  Object.freeze({ name: 'appearance-account-api', path: 'tests/appearance/account-api.browser.cjs', meeting: 15 }),
  Object.freeze({ name: 'appearance-account-sync', path: 'tests/appearance/account-sync.browser.cjs', meeting: 13 }),
  Object.freeze({ name: 'appearance-web', path: 'tests/appearance/web.browser.cjs', meeting: 14 }),
  Object.freeze({ name: 'auth-intake-public', path: 'tests/auth/intake-public.browser.cjs', standalone: true }),
  Object.freeze({ name: 'auth-intake-theme', path: 'tests/auth/intake-theme.browser.cjs', standalone: true }),
  Object.freeze({ name: 'auth-mobile-client', path: 'tests/auth/mobile-client.browser.cjs', standalone: true }),
  Object.freeze({ name: 'billing-provider', path: 'tests/accounts/billing-provider.browser.cjs', standalone: true }),
  // Issue 803 (D575): what Support and the Billing role see of a member's billing.
  Object.freeze({ name: 'admin-billing', path: 'tests/admin/billing.browser.cjs', standalone: true }),
  // Issue 797 (D567, D578): the root admin gives Billing and its permissions on a staff account.
  Object.freeze({ name: 'admin-staff-billing', path: 'tests/admin/staff-billing.browser.cjs', standalone: true }),
  Object.freeze({ name: 'checkout', path: 'tests/accounts/checkout.browser.cjs', standalone: true, needsExternal: 'stripe', slow: true }),
  Object.freeze({ name: 'auth-root-admin', path: 'tests/auth/root-admin.browser.cjs', standalone: true }),
  Object.freeze({ name: 'auth-sign-ins', path: 'tests/auth/sign-ins.browser.cjs', standalone: true, slow: true }),
  Object.freeze({ name: 'connections-lifecycle-privacy', path: 'tests/connections/lifecycle-privacy.browser.cjs', standalone: true }),
  Object.freeze({ name: 'connections-requests', path: 'tests/connections/requests.browser.cjs', owned: true, meeting: 9 }),
  Object.freeze({ name: 'discovery-market', path: 'tests/discovery/market.browser.cjs', meeting: 27 }),
  Object.freeze({ name: 'discovery-mode-race', path: 'tests/discovery/mode-race.browser.cjs', meeting: 24 }),
  Object.freeze({ name: 'enforcement-admin-isolated', path: 'tests/enforcement/admin-isolated.browser.cjs', runner: true }),
  Object.freeze({ name: 'enforcement-admin', path: 'tests/enforcement/admin.browser.cjs', via: 'tests/enforcement/admin-isolated.browser.cjs' }),
  Object.freeze({ name: 'enforcement-contact-workflow', path: 'tests/enforcement/contact-workflow.browser.cjs', via: 'tests/enforcement/keycloak-contact.integration.cjs' }),
  Object.freeze({ name: 'enforcement-recovery', path: 'tests/enforcement/recovery.browser.cjs', standalone: true }),
  Object.freeze({ name: 'enforcement-registry', path: 'tests/enforcement/registry.browser.cjs', standalone: true }),
  Object.freeze({ name: 'enforcement-workflows', path: 'tests/enforcement/workflows.browser.cjs', standalone: true }),
  Object.freeze({ name: 'evidence-holds', path: 'tests/evidence/holds.browser.cjs', meeting: 36 }),
  Object.freeze({ name: 'evidence-law-enforcement', path: 'tests/evidence/law-enforcement.browser.cjs', meeting: 37 }),
  Object.freeze({ name: 'hosting-auth-navigation', path: 'tests/hosting/auth-navigation.browser.cjs', meeting: 11 }),
  Object.freeze({ name: 'hosting-ready', path: 'tests/hosting/ready.browser.cjs', meeting: 12 }),
  Object.freeze({ name: 'local-platform-image-processing', path: 'tests/local-platform/image-processing.browser.cjs', standalone: true, needsExternal: 'image-processing' }),
  Object.freeze({ name: 'media-cleanup', path: 'tests/media/cleanup.browser.cjs', standalone: true, needsExternal: 'r2' }),
  Object.freeze({ name: 'media-photos', path: 'tests/media/photos.browser.cjs', standalone: true, needsExternal: 'r2' }),
  Object.freeze({ name: 'media-recovery', path: 'tests/media/recovery.browser.cjs', standalone: true }),
  Object.freeze({ name: 'media-reporting', path: 'tests/media/reporting.browser.cjs', meeting: 42 }),
  Object.freeze({ name: 'media-transitions', path: 'tests/media/transitions.browser.cjs', standalone: true }),
  Object.freeze({ name: 'meeting-flow', path: 'tests/meeting/flow.browser.cjs', via: 'tests/meeting/isolated.browser.cjs' }),
  Object.freeze({ name: 'meeting-isolated', path: 'tests/meeting/isolated.browser.cjs', runner: true }),
  Object.freeze({ name: 'member-settings', path: 'tests/member/settings.browser.cjs', standalone: true }),
  Object.freeze({ name: 'messaging-attachments', path: 'tests/messaging/attachments.browser.cjs', meeting: 18 }),
  Object.freeze({ name: 'messaging-endings', path: 'tests/messaging/endings.browser.cjs', meeting: 17 }),
  Object.freeze({ name: 'messaging-messaging', path: 'tests/messaging/messaging.browser.cjs', meeting: 16 }),
  Object.freeze({ name: 'moderation-content', path: 'tests/moderation/content.browser.cjs', meeting: 39 }),
  Object.freeze({ name: 'moderation-moderation', path: 'tests/moderation/moderation.browser.cjs', meeting: 34 }),
  Object.freeze({ name: 'moderation-outcomes', path: 'tests/moderation/outcomes.browser.cjs', meeting: 40 }),
  Object.freeze({ name: 'moderation-serious', path: 'tests/moderation/serious.browser.cjs', meeting: 33 }),
  Object.freeze({ name: 'moderation-standing', path: 'tests/moderation/standing.browser.cjs', standalone: true }),
  Object.freeze({ name: 'moderation-text-harm', path: 'tests/moderation/text-harm.browser.cjs', meeting: 43 }),
  Object.freeze({ name: 'moderation-transparency', path: 'tests/moderation/transparency.browser.cjs', meeting: 41 }),
  Object.freeze({ name: 'policies-policies', path: 'tests/policies/policies.browser.cjs', meeting: 31 }),
  Object.freeze({ name: 'privacy-notice', path: 'tests/privacy/notice.browser.cjs', meeting: 30 }),
  Object.freeze({ name: 'prototype-conversation', path: 'tests/prototype/conversation.browser.cjs', standalone: true }),
  Object.freeze({ name: 'prototype-discovery', path: 'tests/prototype/discovery.browser.cjs', standalone: true }),
  Object.freeze({ name: 'retention-schedule', path: 'tests/retention/schedule.browser.cjs', meeting: 48 }),
  Object.freeze({ name: 'retention-worker', path: 'tests/retention/worker.browser.cjs', standalone: true }),
  Object.freeze({ name: 'safety-resources', path: 'tests/safety/resources.browser.cjs', meeting: 32 }),
  Object.freeze({ name: 'security-operations', path: 'tests/security/operations.browser.cjs', standalone: true }),
  Object.freeze({ name: 'staff-access', path: 'tests/staff/access.browser.cjs', meeting: 35, via: 'tests/enforcement/admin-isolated.browser.cjs' }),
  Object.freeze({ name: 'travel-travel', path: 'tests/travel/travel.browser.cjs', meeting: 28 }),
  Object.freeze({ name: 'uat-core', path: 'tests/uat/core.browser.cjs', meeting: 10 }),
  Object.freeze({ name: 'ui-components', path: 'tests/ui/components.browser.cjs', meeting: 8 }),
  Object.freeze({ name: 'ui-responsive', path: 'tests/ui/responsive.browser.cjs', meeting: 7 }),
  Object.freeze({ name: 'verification-identity', path: 'tests/verification/identity.browser.cjs', meeting: 38 }),
  Object.freeze({ name: 'zammad-attachment-scanning', path: 'tests/zammad/attachment_scanning.browser.cjs', standalone: true, needsExternal: 'zammad' }),
  Object.freeze({ name: 'zammad-staff-sso', path: 'tests/zammad/staff_sso.browser.cjs', standalone: true, needsExternal: 'zammad' }),
  Object.freeze({ name: 'zammad-ui-journey', path: 'tests/zammad/ui_journey.browser.cjs', standalone: true, needsExternal: 'zammad' }),
]);

/** run-owned's selector map: name → path, in registry order. */
const ownedSuites = () => Object.freeze(Object.fromEntries(suites.filter(s => s.owned).map(s => [s.name, s.path])));
/** The meeting runner's regression paths, in run order. */
const meetingSuites = () => suites.filter(s => s.meeting).sort((a, b) => a.meeting - b.meeting).map(s => s.path);
/** The admin runner's module for a scenario (repository-relative path). */
function adminScenario(name) {
  const suite = suites.find(s => s.adminScenario === name);
  if (!suite) throw Error('Unknown admin scenario: ' + name);
  return suite.path;
}

/** Every *.browser.cjs file under tests/, repository-relative and sorted. */
function browserFiles(root) {
  const found = [];
  const walk = dir => {
    for (const entry of fs.readdirSync(path.join(root, dir), { withFileTypes: true })) {
      if (entry.name === 'node_modules' || entry.name.startsWith('.')) continue;
      const relative = dir + '/' + entry.name;
      if (entry.isDirectory()) walk(relative);
      else if (entry.name.endsWith('.browser.cjs')) found.push(relative);
    }
  };
  walk('tests');
  return found.sort();
}

/** What's wrong with the registry: unregistered suites, missing files, duplicates and entries that nothing runs. */
function problems(root = path.resolve(__dirname, '..')) {
  const out = [], names = new Set(), paths = new Set(), positions = new Set();
  for (const s of suites) {
    if (!/^[a-z0-9-]+$/.test(s.name ?? '')) out.push(`bad name: ${s.name}`);
    if (names.has(s.name)) out.push(`duplicate name: ${s.name}`);
    if (paths.has(s.path)) out.push(`duplicate path: ${s.path}`);
    names.add(s.name); paths.add(s.path);
    if (!fs.existsSync(path.join(root, s.path))) out.push(`registered but missing: ${s.path}`);
    if (!s.owned && !s.meeting && !s.adminScenario && !s.via && !s.runner && !s.standalone) out.push(`no way to run: ${s.path}`);
    if (s.via && !fs.existsSync(path.join(root, s.via))) out.push(`runner missing for ${s.path}: ${s.via}`);
    if (s.meeting) { if (positions.has(s.meeting)) out.push(`duplicate meeting position: ${s.meeting}`); positions.add(s.meeting); }
    if (s.needsExternal && !['zammad', 'image-processing', 'r2', 'stripe'].includes(s.needsExternal)) out.push(`unknown external service for ${s.path}: ${s.needsExternal}`);
  }
  for (let n = 1; n <= positions.size; n++) if (!positions.has(n)) out.push(`meeting positions skip ${n}`);
  for (const file of browserFiles(root)) if (!paths.has(file)) out.push(`not registered in tests/browser-suites.cjs: ${file}`);
  return out;
}

module.exports = { suites, ownedSuites, meetingSuites, adminScenario, browserFiles, problems };
