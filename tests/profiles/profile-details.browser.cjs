// Issue 448 (owner decision 27 November 2026, D457): optional profile details through the real API. The catalogue lists no
// sensitive category; a detail is saved unpublished by default and shown only in the modes the member published it in, to
// viewers who can see that mode (Dating-only details never elsewhere); a block hides everything; removal, the export, the
// audit (ids only) and the profile snapshot for moderation. Owned stack; every person is fictional.
// D473 (#663 part 1): general appearance, identity and background, education, work and income. Restricted details (the
// owned stack runs with Profiles:RestrictedDetails:Enabled, as local and UAT) need consent first (identity and
// background), are sealed at rest, saved unpublished, never in another member's response unless published in a shown
// mode, never in Explore, routine profile versions or the audit, and withdrawing consent removes them all.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, createMember, memberToken, createStaff, staffToken, rootAdminToken, cli, call, sql, claims, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const names = ['ana', 'ben', 'cat', 'dee', 'eve'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('pdet-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tk = {}, pid = {}, id = {};
    for (const n of names) {
      tk[n] = await memberToken(browser, members[n]);
      const saved = await call(tk[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Pdet ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n); pid[n] = saved.body.publicId;
      id[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk[n]).sub}'`);
      for (const mode of ['dating', 'friends']) await call(tk[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tk[n]);
    }

    // The catalogue: no sensitive category still under review, Dating-only details say so.
    const catalogue = (await call(tk.ana, '/api/profile-attributes')).body;
    const ids = catalogue.details.map(d => d.id);
    for (const hidden of ['politics', 'romantic-orientation', 'accessibility', 'causes'])
      assert.ok(!ids.includes(hidden), 'not offered: ' + hidden);
    pass();
    // D473: the #663 details are offered; restricted ones say so and are never filterable.
    assert.equal(catalogue.version, 3); pass();
    for (const offered of ['weight', 'build', 'complexion', 'natural-hair-colour', 'presentation', 'shoe-size', 'body-hair', 'ethnicity', 'nationality', 'country-of-birth',
      'cultural-background', 'cultural-traditions', 'languages-native', 'religion', 'spirituality', 'employment', 'industry', 'employer', 'institution', 'income'])
      assert.ok(ids.includes(offered), 'offered: ' + offered);
    pass();
    const restrictedIds = catalogue.details.filter(d => d.restricted).map(d => d.id + ':' + d.restricted);
    // D473 part 2: the owned stack runs with Profiles:IntimateDetails:Enabled, so the intimate fields come first in catalogue order.
    const intimate = ['penis-length', 'penis-girth', 'circumcision', 'cup-size', 'band-size', 'chest', 'waist', 'hips', 'buttocks', 'pubic-hair', 'intimate-piercings', 'intimate-piercing-details'].map(i => i + ':intimate');
    assert.deepEqual(restrictedIds, [...intimate, 'ethnicity:sensitive-identity', 'ethnicity-own-words:sensitive-identity', 'nationality:sensitive-identity', 'country-of-birth:sensitive-identity',
      'cultural-background:sensitive-identity', 'cultural-traditions:sensitive-identity', 'religion:sensitive-identity', 'religion-own-words:sensitive-identity',
      'spirituality:sensitive-identity', 'spirituality-own-words:sensitive-identity', 'income:income'], 'restricted details'); pass();
    assert.ok(catalogue.details.filter(d => d.restricted).every(d => !d.filterable), 'restricted never filterable'); pass();
    assert.deepEqual(catalogue.categories.map(c => c.id).slice(0, 5), ['prompts', 'physical', 'face-hair', 'style-expression', 'body-art'], 'appearance groups first'); pass();
    assert.ok(catalogue.categories.findIndex(c => c.id === 'work') > catalogue.categories.findIndex(c => c.id === 'background'), 'Education & work after Identity & background'); pass();
    assert.deepEqual(catalogue.details.find(d => d.id === 'relationship-status').modes, ['dating']); pass();
    assert.ok(catalogue.details.find(d => d.id === 'interests').options.some(o => o.id === 'hiking')); pass();

    const put = (who, detail, value, modes) => call(tk[who], `/api/me/profile-attributes/${detail}`, { method: 'PUT', body: { value, modes } });
    // Refused: sensitive, unknown, a bad value, a mode it can't appear in.
    assert.deepEqual(code(await put('ana', 'politics', 'x', ['dating'])), [404, 'unknown-profile-detail']); pass();
    assert.deepEqual(code(await put('ana', 'nope', 'x', [])), [404, 'unknown-profile-detail']); pass();
    assert.deepEqual(code(await put('ana', 'height', 400, [])), [400, 'invalid-profile-detail']); pass();
    assert.deepEqual(code(await put('ana', 'relationship-status', 'single', ['friends'])), [400, 'invalid-profile-detail']); pass();

    // Saved: unpublished, Dating only, both modes.
    let r = await put('ana', 'smoking', 'never', []);
    assert.equal(r.status, 200); pass();
    assert.equal((await put('ana', 'relationship-status', 'single', ['dating'])).status, 200);
    assert.equal((await put('ana', 'interests', ['travel', 'hiking'], ['dating', 'friends'])).status, 200);
    assert.equal((await put('ana', 'height', 172, ['friends'])).status, 200);
    const mine = (await call(tk.ana, '/api/me/profile-attributes')).body;
    assert.deepEqual(mine.map(v => [v.id, JSON.stringify(v.value), v.modes.join(',')]).sort(),
      [['height', '172', 'friends'], ['interests', '["hiking","travel"]', 'dating,friends'], ['relationship-status', '"single"', 'dating'], ['smoking', '"never"', '']]); pass();
    assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.ben}'`), '0', 'only mine'); pass();

    // Ben sees Ana in Dating and Friends; Cat is connected nowhere but shares the market.
    const ask = await call(tk.ben, '/api/requests', { method: 'POST', body: { to: pid.ana, mode: 'friends' } });
    assert.equal((await call(tk.ana, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
    const view = async (who, mode) => (await call(tk[who], `/api/profiles/${pid.ana}?mode=${mode}`)).body;
    const detailsIn = (profile, mode) => profile.modes.find(m => m.id === mode)?.details ?? [];
    const friends = await view('ben', 'friends');
    assert.deepEqual(detailsIn(friends, 'friends').map(d => [d.id, d.values.join('|')]), [['height', '172 cm'], ['interests', 'Hiking|Travel']], 'Friends: only what is published there, in metric for Ben'); pass();
    // D468 (#644): each viewer reads heights in their own units; the stored value never changes.
    assert.deepEqual(code(await call(tk.ben, '/api/me/units', { method: 'PUT', body: { units: 'feet' } })), [400, 'invalid-profile']); pass();
    assert.equal((await call(tk.ben, '/api/me/units', { method: 'PUT', body: { units: 'imperial' } })).body.units, 'imperial'); pass();
    assert.equal(detailsIn(await view('ben', 'friends'), 'friends').find(d => d.id === 'height').values[0], '5′8″', 'imperial for Ben'); pass();
    assert.equal(await sql(`SELECT value::text FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'height'`), '172', 'stored metric'); pass();
    assert.equal((await call(tk.ben, '/api/me/units', { method: 'PUT', body: { units: 'metric' } })).status, 200);
    const dating = await view('ben', 'dating');
    assert.deepEqual(detailsIn(dating, 'dating').map(d => d.id), ['relationship-status', 'interests'], 'Dating: its own'); pass();
    // Issue 452 (D459): "You both like…" only once Ben publishes his own interests in that mode.
    assert.equal(friends.modes.find(m => m.id === 'friends').sharedInterests ?? null, null, 'Ben has published none'); pass();
    assert.equal((await put('ben', 'interests', ['travel', 'coffee', 'hiking'], ['friends'])).status, 200);
    let both = (await view('ben', 'friends')).modes;
    assert.deepEqual(both.find(m => m.id === 'friends').sharedInterests, ['Hiking', 'Travel'], 'overlap, labels'); pass();
    assert.equal(both.find(m => m.id === 'dating')?.sharedInterests ?? null, null, 'not in Dating: Ben shows his only in Friends'); pass();
    assert.ok(!JSON.stringify(both).includes('Coffee'), "Ben's own other interests aren't echoed"); pass();
    const raw = JSON.stringify([friends, dating]);
    assert.ok(!raw.includes('Never') && !raw.includes('smoking'), 'an unpublished detail never reaches another member'); pass();
    assert.ok(!raw.includes('"hiking"') && !raw.includes('"single"'), 'labels only, no option ids'); pass();
    // A block hides the whole profile, details included.
    assert.equal((await call(tk.cat, '/api/blocks', { method: 'POST', body: { profileId: pid.ana } })).status, 204);
    assert.equal((await call(tk.cat, `/api/profiles/${pid.ana}?mode=dating`)).status, 404); pass();

    // D463: free-text details. Contact details refused; the text is trimmed, published per mode and screened (a revision
    // per change, none for publishing only). Ben's, so Ana's assertions below stay as they are.
    assert.deepEqual(code(await put('ben', 'occupation', 'Call me on 0412 345 678', ['friends'])), [400, 'profile-text-contact']); pass();
    assert.deepEqual(code(await put('ben', 'occupation', 'x'.repeat(61), ['friends'])), [400, 'invalid-profile-detail']); pass();
    assert.equal((await put('ben', 'occupation', '  Fictional nurse  ', ['friends'])).status, 200);
    const firstRevision = await sql(`SELECT text_revision FROM profile_attribute_values WHERE account_id = '${id.ben}' AND attribute_id = 'occupation'`);
    assert.match(firstRevision, /^[0-9a-f-]{36}$/, 'screened: a text revision'); pass();
    const benFriends = (await call(tk.ana, `/api/profiles/${pid.ben}?mode=friends`)).body;
    assert.deepEqual(detailsIn(benFriends, 'friends').filter(d => d.id === 'occupation').map(d => d.values), [['Fictional nurse']], 'shown as written, trimmed'); pass();
    assert.equal((await put('ben', 'occupation', 'Fictional nurse', ['friends', 'dating'])).status, 200);
    assert.equal(await sql(`SELECT text_revision FROM profile_attribute_values WHERE account_id = '${id.ben}' AND attribute_id = 'occupation'`), firstRevision, 'publishing only: same revision'); pass();
    assert.equal((await put('ben', 'occupation', 'Fictional paramedic', ['friends'])).status, 200);
    assert.notEqual(await sql(`SELECT text_revision FROM profile_attribute_values WHERE account_id = '${id.ben}' AND attribute_id = 'occupation'`), firstRevision, 'new text: a new revision'); pass();
    assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'profile.detail.%' AND detail ILIKE '%paramedic%'`), '0', 'the audit never holds the text'); pass();
    // D464 (#450): prompts are free-text details; three answers at most, and changing one you have is always fine.
    for (const [prompt, text] of [['prompt-ask-me', 'Fictional bread baking'], ['prompt-advice', 'Fictional: be kind'], ['prompt-weekend', 'Fictional long walks']])
      assert.equal((await put('ben', prompt, text, ['friends'])).status, 200);
    assert.deepEqual(code(await put('ben', 'prompt-debate', 'Fictional pineapple pizza', ['friends'])), [409, 'profile-prompt-limit']); pass();
    assert.equal((await put('ben', 'prompt-advice', 'Fictional: be kinder', ['friends'])).status, 200, 'editing one already answered'); pass();
    const prompted = detailsIn((await call(tk.ana, `/api/profiles/${pid.ben}?mode=friends`)).body, 'friends').filter(d => d.category === 'prompts');
    assert.deepEqual(prompted.map(d => [d.label, d.values[0]]), [['A perfect weekend looks like…', 'Fictional long walks'], ['Ask me about…', 'Fictional bread baking'],
      ["The best advice I've been given…", 'Fictional: be kinder']], 'question and answer, in catalogue order'); pass();
    assert.equal((await call(tk.ben, '/api/me/profile-attributes/prompt-weekend', { method: 'DELETE' })).status, 200);
    assert.equal((await put('ben', 'prompt-debate', 'Fictional pineapple pizza', ['friends'])).status, 200, 'room again after removing one'); pass();
    // PR 662 review: two new answers sent at once with room for one: exactly one is kept.
    assert.equal((await call(tk.ben, '/api/me/profile-attributes/prompt-advice', { method: 'DELETE' })).status, 200);
    const racing = await Promise.all([put('ben', 'prompt-learning', 'Fictional pottery', ['friends']), put('ben', 'prompt-pleasures', 'Fictional tea', ['friends'])]);
    assert.deepEqual(racing.map(r => r.status).sort(), [200, 409], 'one saved, one refused: ' + racing.map(r => r.status)); pass();
    assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.ben}' AND attribute_id LIKE 'prompt-%'`), '3', 'still three answers'); pass();
    // D463 (#569): captions are validated before anything else and only for the member's own photos.
    const caption = (photo, text) => call(tk.ben, `/api/me/photos/${photo}/caption`, { method: 'PUT', body: { caption: text } });
    assert.deepEqual(code(await caption(crypto.randomUUID(), 'see www.example.com')), [400, 'profile-text-contact']); pass();
    assert.deepEqual(code(await caption(crypto.randomUUID(), 'Fictional sunset')), [404, 'unknown-photo']); pass();

    // D473 (#663 part 1): restricted details through the real API. Dee owns them; Ben shares her market (he can open her
    // profile); Eve blocks her.
    {
      const dput = (detail, value, modes) => put('dee', detail, value, modes);
      const deeView = async (who, mode) => (await call(tk[who], `/api/profiles/${pid.dee}?mode=${mode}`));
      const deeIn = async (who, mode) => detailsIn((await deeView(who, mode)).body, mode);
      assert.deepEqual(code(await dput('ethnicity', ['southern-european'], [])), [409, 'consent-required'], 'consent first'); pass();
      assert.deepEqual(code(await dput('religion-own-words', 'Fictional belief', [])), [409, 'consent-required'], 'free text too'); pass();
      const state0 = (await call(tk.dee, '/api/me/restricted-details')).body;
      assert.deepEqual([state0.available, state0.identityConsent], [true, false]); pass();
      assert.deepEqual(code(await call(tk.dee, '/api/me/restricted-details/consent', { method: 'PUT', body: { agree: false } })), [400, 'invalid-request'], 'never preselected'); pass();
      const agreed = await call(tk.dee, '/api/me/restricted-details/consent', { method: 'PUT', body: { agree: true } });
      assert.equal(agreed.status, 200); assert.equal(agreed.body.identityConsent, true); assert.match(agreed.body.noticeVersion, /^0\.\d+, /); pass();
      // Saved, sealed and unpublished the first time whatever was asked; publishing is its own step.
      assert.equal((await dput('ethnicity', ['southern-european', 'pacific'], ['dating'])).status, 200);
      const row = await sql(`SELECT value::text || '|' || array_to_string(modes, ',') || '|' || (sealed_value IS NOT NULL)::text FROM profile_attribute_values WHERE account_id = '${id.dee}' AND attribute_id = 'ethnicity'`);
      assert.equal(row, 'null||true', 'sealed, unpublished: ' + row); pass();
      assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.dee}' AND (encode(sealed_value, 'escape') ILIKE '%southern%' OR encode(sealed_value, 'escape') ILIKE '%pacific%')`), '0', 'encrypted at rest'); pass();
      assert.deepEqual((await call(tk.dee, '/api/me/profile-attributes')).body.find(v => v.id === 'ethnicity').value, ['pacific', 'southern-european'], 'the owner reads it back'); pass();
      assert.ok(!(await deeIn('ben', 'dating')).some(d => d.id === 'ethnicity'), 'private by default'); pass();
      assert.equal((await dput('ethnicity', ['southern-european', 'pacific'], ['dating'])).status, 200);
      assert.deepEqual((await deeIn('ben', 'dating')).filter(d => d.id === 'ethnicity').map(d => d.values), [['Pacific Islander', 'Southern European']], 'published in Dating'); pass();
      assert.ok(!(await deeIn('ben', 'friends')).some(d => d.id === 'ethnicity'), 'never in a mode it isn\'t published in, even asked directly'); pass();
      assert.equal((await call(tk.eve, '/api/blocks', { method: 'POST', body: { profileId: pid.dee } })).status, 204);
      assert.equal((await deeView('eve', 'dating')).status, 404, 'a blocked viewer gets nothing'); pass();
      // Saved but unpublished restricted details never reach anyone; income needs no consent but is private by default.
      assert.equal((await dput('religion', 'buddhist', [])).status, 200);
      assert.equal((await dput('religion-own-words', 'Fictional mindful practice', [])).status, 200);
      assert.match(await sql(`SELECT text_revision FROM profile_attribute_values WHERE account_id = '${id.dee}' AND attribute_id = 'religion-own-words'`), /^[0-9a-f-]{36}$/, 'screened'); pass();
      assert.equal((await dput('income', '50k-74k', ['dating'])).status, 200);
      assert.equal(await sql(`SELECT array_to_string(modes, ',') FROM profile_attribute_values WHERE account_id = '${id.dee}' AND attribute_id = 'income'`), '', 'income private by default'); pass();
      const benRaw = JSON.stringify((await deeView('ben', 'dating')).body);
      assert.ok(!benRaw.includes('Buddhist') && !benRaw.includes('mindful') && !benRaw.includes('AUD'), 'unpublished restricted details never sent'); pass();
      assert.equal((await dput('income', '50k-74k', ['dating'])).status, 200);
      assert.deepEqual((await deeIn('ben', 'dating')).filter(d => d.id === 'income').map(d => d.values), [['AUD 50,000–74,999']], 'income once published'); pass();
      // General appearance is ordinary: weight in each viewer's units, never filterable; body type takes several.
      assert.equal((await dput('weight', 70, ['dating'])).status, 200);
      assert.equal((await dput('body-type', ['athletic', 'curvy'], ['dating'])).status, 200);
      assert.equal((await dput('eye-colour', 'amber', ['dating'])).status, 200);
      const appearance = await deeIn('ben', 'dating');
      assert.deepEqual(appearance.filter(d => ['weight', 'body-type', 'eye-colour'].includes(d.id)).map(d => [d.id, d.values.join('|')]),
        [['weight', '70 kg'], ['body-type', 'Athletic|Curvy'], ['eye-colour', 'Amber']], 'appearance in Ben\'s metric units'); pass();
      // Never in Explore, routine profile versions or the audit.
      const explore = JSON.stringify((await call(tk.ben, '/api/explore?mode=dating')).body);
      assert.ok(!explore.includes('Pacific') && !explore.includes('AUD') && !explore.includes('ethnicity'), 'never in Explore'); pass();
      const versions = await sql(`SELECT coalesce(string_agg(content_json, ' '), '') FROM profile_versions WHERE account_id = '${id.dee}'`);
      assert.ok(versions.includes('eye-colour') && !versions.includes('ethnicity') && !versions.includes('Pacific') && !versions.includes('income') && !versions.includes('AUD'), 'routine versions never hold restricted details'); pass();
      assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE detail ILIKE '%pacific%' OR detail ILIKE '%southern%' OR detail ILIKE '%buddhist%' OR detail ILIKE '%mindful%' OR detail ILIKE '%50k%'`), '0', 'no value in the audit'); pass();
      assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE actor_account_id = '${id.dee}' AND action = 'profile.restricted-consent.granted'`), '1'); pass();
      // Staff: only Trust & Safety, Legal or admin, with a grant and a recorded reason; the access is recorded (ids only).
      const root = await rootAdminToken(browser);
      const legal = await createStaff('pdet-legal'), support = await createStaff('pdet-support');
      assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: legal.email, role: 'legal' } })).status, 201);
      assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: support.email, role: 'support' } })).status, 201);
      const legalToken = await staffToken(browser, legal), supportToken = await staffToken(browser, support);
      const reveal = (token, purpose) => call(token, `/api/admin/accounts/${id.dee}/restricted-details`, { method: 'POST', body: { purpose } });
      assert.equal((await reveal(supportToken, 'Fictional support look')).status, 403, 'Support never'); pass();
      assert.equal((await call(supportToken, '/api/admin/access/grants', { method: 'POST', body: { capability: 'restricted-details-open', purpose: 'Fictional' } })).status, 403, 'no grant for Support'); pass();
      assert.deepEqual(code(await reveal(legalToken, 'Fictional privacy request')), [403, 'elevated-access-required'], 'a grant first'); pass();
      assert.equal((await call(legalToken, '/api/admin/access/grants', { method: 'POST', body: { capability: 'restricted-details-open', purpose: 'Fictional privacy request' } })).status, 201);
      assert.deepEqual(code(await reveal(legalToken, '  ')), [400, 'purpose-required'], 'a reason'); pass();
      const opened = await reveal(legalToken, 'Privacy request: fictional member asked for a copy');
      assert.equal(opened.status, 200); pass();
      assert.deepEqual(opened.body.details.find(d => d.id === 'ethnicity').values, ['Pacific Islander', 'Southern European'], 'staff read it with a reason'); pass();
      assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'restricted-details.opened' AND target_id = '${id.dee}' AND detail IS NULL`), '1', 'recorded, ids only'); pass();
      // Export: the member's own restricted values and the consent record.
      const deeTicket = await call(tk.dee, '/api/me/export', { method: 'POST' });
      const deeExport = await (await fetch(api + '/' + deeTicket.body.path, { headers: { Authorization: 'Bearer ' + tk.dee } })).json();
      assert.deepEqual(deeExport.profileDetails.find(d => d.detail === 'ethnicity')?.value, ['pacific', 'southern-european'], 'export: own restricted value'); pass();
      assert.equal(deeExport.restrictedDetailConsents.length, 1); assert.equal(deeExport.restrictedDetailConsents[0].withdrawnAt, null); pass();
      // Withdrawal removes every identity and background detail at once; income and appearance stay; only the consent row remains.
      const withdrawn = await call(tk.dee, '/api/me/restricted-details/consent', { method: 'DELETE' });
      assert.equal(withdrawn.status, 200); assert.equal(withdrawn.body.identityConsent, false); pass();
      assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.dee}' AND attribute_id IN ('ethnicity','religion','religion-own-words')`), '0', 'all removed'); pass();
      assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.dee}' AND attribute_id IN ('income','weight')`), '2', 'income and appearance stay'); pass();
      assert.equal(await sql(`SELECT withdrawn_reason FROM restricted_detail_consents WHERE account_id = '${id.dee}' AND withdrawn_at IS NOT NULL`), 'withdrawn'); pass();
      assert.ok(!(await deeIn('ben', 'dating')).some(d => d.id === 'ethnicity'), 'gone for viewers at once'); pass();
      assert.deepEqual(code(await dput('ethnicity', ['pacific'], [])), [409, 'consent-required'], 'consent again before adding again'); pass();
    }

    // Publishing changes take effect at once; removing deletes it.
    assert.equal((await put('ana', 'height', 172, [])).status, 200);
    assert.ok(!detailsIn(await view('ben', 'friends'), 'friends').some(d => d.id === 'height'), 'unpublished again'); pass();
    assert.equal((await call(tk.ana, '/api/me/profile-attributes/height', { method: 'DELETE' })).status, 200);
    assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'height'`), '0'); pass();

    // The audit has ids only; the moderation snapshot has what was shown; the export has everything saved.
    assert.ok(Number(await sql(`SELECT count(*) FROM audit_entries WHERE actor_account_id = '${id.ana}' AND action LIKE 'profile.detail.%'`)) >= 5); pass();
    assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'profile.detail.%' AND (detail ILIKE '%single%' OR detail ILIKE '%never%' OR detail ILIKE '%hiking%')`), '0'); pass();
    const snapshot = await sql(`SELECT content_json FROM profile_versions WHERE account_id = '${id.ana}' AND mode_id = 'dating' ORDER BY captured_at DESC LIMIT 1`);
    assert.ok(snapshot.includes('relationship-status') && !snapshot.includes('smoking'), 'snapshot: published details only'); pass();
    const ticket = await call(tk.ana, '/api/me/export', { method: 'POST' });
    const exported = await (await fetch(api + '/' + ticket.body.path, { headers: { Authorization: 'Bearer ' + tk.ana } })).json();
    assert.deepEqual(exported.profileDetails.map(d => [d.detail, d.shownIn.join(',')]), [['interests', 'dating,friends'], ['relationship-status', 'dating'], ['smoking', '']], 'export'); pass();

    // Issue 571 (D460): a traveller's trip to Ana's area shows on their profile for Ana, by the Who's visiting rule; a trip
    // elsewhere never does.
    const MELBOURNE = 2158177, SYDNEY = 2147714;
    members.trv = await createMember('pdet-trv');
    await cli('beta', 'add', members.trv.email);
    tk.trv = await memberToken(browser, members.trv);
    const trvSaved = await call(tk.trv, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Pdet trv', homeCityId: MELBOURNE } });
    assert.equal(trvSaved.status, 200); pid.trv = trvSaved.body.publicId; id.trv = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk.trv).sub}'`);
    await call(tk.trv, '/api/me/modes/dating', { method: 'PUT', body: { enabled: true, visible: true } });
    await matchReady(tk.trv);
    const plus = days => { const d = new Date(); d.setUTCDate(d.getUTCDate() + days); return d.toISOString().slice(0, 10); };
    assert.equal((await call(tk.trv, '/api/me/trips', { method: 'POST', body: { cityId: SYDNEY, arrival: plus(1), departure: plus(2), visible: true } })).status < 300, true);
    assert.equal((await call(tk.trv, '/api/me/trips', { method: 'POST', body: { cityId: ADELAIDE, arrival: plus(3), departure: plus(6), visible: true } })).status < 300, true);
    const trvView = await call(tk.ana, `/api/profiles/${pid.trv}?mode=dating`);
    assert.equal(trvView.status, 200, 'the visit opens the profile (D125)');
    assert.deepEqual([trvView.body.travel?.city, trvView.body.travel?.arrival, trvView.body.travel?.departure, trvView.body.travel?.visiting], ['Adelaide', plus(3), plus(6), false],
      'the upcoming visit to her area: ' + JSON.stringify(trvView.body.travel)); pass();
    assert.ok(!JSON.stringify(trvView.body).includes('Sydney'), 'never a trip elsewhere'); pass();
    assert.equal((await call(tk.trv, `/api/profiles/${pid.ana}?mode=dating`)).body?.travel ?? null, null, "Ana has no trip; travellers don't see locals' plans"); pass();

    // Web (slice 2): the editor on /me/profile, then what Ben sees.
    const signIn = async (who, viewport, colorScheme = 'light') => {
      const context = await browser.newContext({ viewport, colorScheme });
      const page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done'); await page.fill('#username', members[who].email); await page.fill('#password', members[who].password);
      await Promise.all([page.waitForURL(u => !u.href.includes('/realms/')), page.click('#kc-login')]);
      return { context, page };
    };
    // D468 (PR 661 review): an imperial member types feet, then inches; each step keeps the other, and a height outside the
    // range isn't saved.
    {
      assert.equal((await call(tk.trv, '/api/me/units', { method: 'PUT', body: { units: 'imperial' } })).status, 200);
      const imperial = await signIn('trv', { width: 1280, height: 900 });
      await imperial.page.goto(web + '/me/profile'); await imperial.page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
      await imperial.page.click('[data-detail-toggle=physical]');
      const stored = () => sql(`SELECT coalesce((SELECT value::text FROM profile_attribute_values WHERE account_id = '${id.trv}' AND attribute_id = 'height'), 'none')`);
      await imperial.page.fill('[data-detail-feet=height]', '3'); await imperial.page.press('[data-detail-feet=height]', 'Tab');
      await imperial.page.waitForSelector('[data-details-status=failed]');
      assert.equal(await stored(), 'none', "3'0\" isn't saved"); pass();
      await imperial.page.fill('[data-detail-feet=height]', '5'); await imperial.page.press('[data-detail-feet=height]', 'Tab');
      await imperial.page.waitForFunction(async () => true); await imperial.page.waitForSelector('[data-detail="height"][data-detail-saved=yes]');
      await imperial.page.fill('[data-detail-inches=height]', '8'); await imperial.page.press('[data-detail-inches=height]', 'Tab');
      await imperial.page.waitForFunction(() => document.querySelector('[data-detail-inches=height]')?.value === '8');
      for (let i = 0; i < 20 && await stored() !== '173'; i++) await imperial.page.waitForTimeout(250);
      assert.equal(await stored(), '173', "5'8\" is stored as 173 cm"); pass();
      await imperial.context.close();
      assert.equal((await call(tk.trv, '/api/me/profile-attributes/height', { method: 'DELETE' })).status, 200);
      assert.equal((await call(tk.trv, '/api/me/units', { method: 'PUT', body: { units: 'metric' } })).status, 200);
    }

    // Issue 451: private, gentle suggestions, only to the member, gone once done.
    {
      const own = await signIn('trv', { width: 1280, height: 900 });
      const ideas = async () => { await own.page.goto(web + '/me/profile'); await own.page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
        return own.page.locator('[data-profile-suggestion]').evaluateAll(es => es.map(e => e.dataset.profileSuggestion)); };
      assert.deepEqual(await ideas(), ['start'], 'nothing answered: one idea'); pass();
      assert.equal((await put('trv', 'smoking', 'never', [])).status, 200);
      assert.deepEqual(await ideas(), ['start', 'publish'], 'saved but shown nowhere'); pass();
      assert.equal((await put('trv', 'interests', ['hiking'], ['dating'])).status, 200);
      assert.deepEqual(await ideas(), [], 'done: no suggestions'); pass();
      assert.ok(!JSON.stringify((await call(tk.ana, `/api/profiles/${pid.trv}?mode=dating`)).body ?? {}).includes('conversation'), 'never in what others receive'); pass();
      await own.context.close();
    }
    let { context, page } = await signIn('ana', { width: 1280, height: 900 });
    await page.goto(web + '/me/profile');
    await page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
    const categories = await page.locator('[data-detail-category]').evaluateAll(es => es.map(e => e.dataset.detailCategory));
    assert.ok(categories.includes('lifestyle') && !categories.includes('beliefs') && !categories.includes('accessibility'), 'no sensitive category offered: ' + categories); pass();
    assert.equal(await page.textContent('[data-detail-category=lifestyle] [data-detail-count]'), '1 of 7 answered', 'the owner sees their own progress'); pass();
    await page.click('[data-detail-toggle=lifestyle]');
    // D472 (owner chose the editor line only), issue 715: said once, under the More about you heading, never per detail.
    assert.equal(await page.locator('[data-detail-filter-note]').count(), 1, 'the filter line shows once'); pass();
    assert.equal((await page.textContent('[data-detail-filter-note]')).trim(), "Filters can use this even when it's hidden."); pass();
    assert.equal(await page.locator('[data-detail-category] [data-detail-filter-note]').count(), 0, 'no detail repeats it'); pass();
    await page.selectOption('[data-detail-select=alcohol]', 'socially');
    await page.waitForSelector('[data-detail="alcohol"][data-detail-saved=yes] [data-detail-private=alcohol]');
    assert.equal(await sql(`SELECT value::text || '|' || array_to_string(modes, ',') FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'alcohol'`), '"socially"|', 'saved, shown to nobody'); pass();
    await page.check('[data-detail-mode="alcohol:dating"]');
    await page.waitForSelector('[data-detail="alcohol"]:not(:has([data-detail-private]))');
    assert.equal(await sql(`SELECT array_to_string(modes, ',') FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'alcohol'`), 'dating'); pass();
    await page.click('[data-detail-toggle=physical]');
    await page.fill('[data-detail-number=height]', '183'); await page.press('[data-detail-number=height]', 'Tab');
    await page.waitForSelector('[data-detail-imperial=height]');
    assert.equal((await page.textContent('[data-detail-imperial=height]')).trim(), 'About 6′0″'); pass();
    await page.click('[data-detail-all=height]');
    await page.waitForFunction(() => document.querySelector('[data-detail-mode="height:friends"]')?.checked && document.querySelector('[data-detail-mode="height:dating"]')?.checked);
    pass();
    assert.deepEqual(await page.evaluate(audit), [], 'page accessibility'); pass();
    if (output) await page.screenshot({ path: output + '/profile-details-editor.png', fullPage: true });
    await context.close();
    ({ context, page } = await signIn('ben', { width: 390, height: 844 }));
    await page.goto(`${web}/people/${pid.ana}?mode=dating`);
    await page.waitForSelector('[data-person-more]', { timeout: 20000 });
    // Issue 638 (D462): height is a key fact beside the name; each other detail once, in its card; interests are chips.
    const shown = await page.locator('dl [data-person-detail]').evaluateAll(es => es.map(e => [e.dataset.personDetail, e.querySelector('dd').textContent]));
    assert.deepEqual(shown, [['relationship-status', 'Single'], ['alcohol', 'Socially']], 'published details, in card order, once each: ' + JSON.stringify(shown)); pass();
    assert.equal((await page.textContent('[data-person-basics] [data-basic=height] dd')).trim(), '183 cm', 'a metric viewer reads centimetres (D468)'); pass();
    // At 390 px each card folds behind its heading, the first two open; the third opens on a tap.
    assert.deepEqual(await page.locator('[data-section-toggle]').evaluateAll(es => es.map(e => e.dataset.sectionToggle + ':' + e.getAttribute('aria-expanded'))),
      ['relationships:true', 'lifestyle:true', 'interests:false', 'modes:false'], 'the shown modes card last'); pass();
    assert.equal(await page.isVisible('[data-person-detail=interests]'), false); pass();
    await page.click('[data-section-toggle=interests]');
    await page.waitForSelector('[data-section-toggle=interests][aria-expanded=true]');
    assert.deepEqual(await page.locator('[data-person-section=interests] [data-person-detail=interests] .chip').allInnerTexts(), ['Hiking', 'Travel']); pass();
    assert.deepEqual(await page.locator('[data-person-section]').evaluateAll(es => es.map(e => e.dataset.personSection)), ['relationships', 'lifestyle', 'interests', 'modes'], 'one card per populated category, empty ones hidden, then the shown modes'); pass();
    // Decorative outline icons; the heading text is the accessible name.
    assert.ok(await page.locator('[data-person-section] h2 svg').evaluateAll(es => es.length > 0 && es.every(s => s.getAttribute('aria-hidden') === 'true'))); pass();
    assert.ok(!(await page.textContent('[data-person-more]')).includes('Never'), 'unpublished smoking never shown'); pass();
    assert.equal((await page.textContent('[data-shared-interests]')).trim(), 'You both like hiking and travel', 'D459'); pass();
    assert.equal(await page.locator('[data-person-travel]').count(), 0, 'no trip, no Travel card'); pass();
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no sideways scroll at 390 px'); pass();
    if (output) await page.screenshot({ path: output + '/profile-details-public.png', fullPage: true });
    await context.close();

    // D473: the editor's identity and background consent, at 1440 and 390 px. Eve (no consent yet) sees the fields
    // locked with the Private note; the dialog's box starts unticked; agreeing unlocks them; a restricted detail has no All;
    // withdrawing removes them. Then Ben sees Dee's one Appearance card with its group headings.
    for (const viewport of [{ width: 1440, height: 900 }, { width: 390, height: 844 }]) {
      ({ context, page } = await signIn('eve', viewport));
      await page.goto(web + '/me/profile');
      await page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
      await page.click('[data-detail-toggle=background]');
      await page.waitForSelector('[data-restricted-consent=needed]');
      assert.equal(await page.getAttribute('[data-detail=ethnicity]', 'data-detail-locked'), 'true', 'locked before consent'); pass();
      assert.ok(await page.isVisible('[data-detail-private-note=ethnicity]') && await page.isVisible('[data-detail-private-note=nationality]'), 'Private note'); pass();
      assert.equal(await page.getAttribute('[data-detail=languages]', 'data-detail-locked'), null, 'languages are ordinary'); pass();
      // D472, issue 715: restricted details never carry the filter line; it shows once, under the heading.
      assert.equal(await page.locator('[data-detail-category] [data-detail-filter-note]').count(), 0, 'no filter line on restricted details'); pass();
      if (output) await page.screenshot({ path: `${output}/profile-details-identity-${viewport.width}.png`, fullPage: true });
      await page.click('[data-restricted-consent-open]');
      await page.waitForSelector('[data-restricted-consent-dialog]');
      assert.equal(await page.isChecked('[data-restricted-consent-tick]'), false, 'never preselected'); pass();
      assert.equal(await page.isDisabled('[data-restricted-consent-agree]'), true); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'consent dialog accessibility'); pass();
      if (output) await page.screenshot({ path: `${output}/profile-details-consent-${viewport.width}.png` });
      await page.check('[data-restricted-consent-tick]', { force: true });
      await page.click('[data-restricted-consent-agree]');
      await page.waitForSelector('[data-restricted-consent=given]');
      await page.click('[data-detail-chip="ethnicity:east-asian"]');
      await page.waitForSelector('[data-detail="ethnicity"][data-detail-saved=yes] [data-detail-private=ethnicity]');
      assert.equal(await page.locator('[data-detail-all=ethnicity]').count(), 0, 'no All for a restricted detail'); pass();
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `no sideways scroll at ${viewport.width} px`); pass();
      if (output) await page.screenshot({ path: `${output}/profile-details-identity-given-${viewport.width}.png`, fullPage: true });
      await page.click('[data-restricted-withdraw]');
      await page.waitForSelector('[data-restricted-withdraw-dialog]');
      await page.click('[data-restricted-withdraw-confirm]');
      await page.waitForSelector('[data-restricted-consent=needed]');
      assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.eve}' AND attribute_id = 'ethnicity'`), '0', 'withdrawn from the editor'); pass();
      await context.close();
    }
    {
      assert.equal((await put('dee', 'tattoos', 'some', ['dating'])).status, 400, 'old count ids only'); pass();
      assert.equal((await put('dee', 'tattoos', 'heavily', ['dating'])).status, 200);
      ({ context, page } = await signIn('ben', { width: 1440, height: 900 }));
      await page.goto(`${web}/people/${pid.dee}?mode=dating`);
      await page.waitForSelector('[data-person-section=appearance]', { timeout: 20000 });
      assert.deepEqual(await page.locator('[data-person-section=appearance] [data-person-group]').evaluateAll(es => es.map(e => e.dataset.personGroup)),
        ['physical', 'face-hair', 'body-art'], 'one Appearance card, its groups in order'); pass();
      assert.equal(await page.locator('[data-person-section=work] [data-person-detail=income]').count(), 1, 'income in Education & work'); pass();
      if (output) await page.screenshot({ path: output + '/profile-details-appearance-1440.png', fullPage: true });
      await context.close();
    }

    // D500 (#573): the member orders their profile's cards and may pick a header accent from the personal schemes.
    {
      const layout = body => call(tk.ana, '/api/me/profile-layout', { method: 'PUT', body });
      assert.deepEqual(code(await layout({ sectionOrder: ['interests', 'video'], accent: null })), [400, 'invalid-profile'], 'unknown section refused'); pass();
      assert.deepEqual(code(await layout({ sectionOrder: ['interests', 'interests'], accent: null })), [400, 'invalid-profile'], 'duplicate refused'); pass();
      assert.deepEqual(code(await layout({ sectionOrder: ['photos'], accent: null })), [400, 'invalid-profile'], 'photos and the header are not reorderable'); pass();
      assert.deepEqual(code(await layout({ sectionOrder: null, accent: 'neon' })), [400, 'invalid-profile'], 'unknown scheme refused'); pass();
      assert.deepEqual(code(await layout({ sectionOrder: null, accent: '#FF0000' })), [400, 'invalid-profile'], 'no raw colour'); pass();
      const own = (await call(tk.ana, '/api/me/profile')).body;
      assert.equal(own.sectionOrder ?? null, null, 'default order is null'); pass();
      assert.equal(own.accent ?? null, null, 'no accent by default'); pass();
      const partial = (await layout({ sectionOrder: ['modes'], accent: null })).body;
      assert.equal(partial.sectionOrder[0], 'modes'); assert.equal(partial.sectionOrder.length, 14, 'missing keys appended'); pass();
      assert.equal((await layout({ sectionOrder: null, accent: null })).body.sectionOrder ?? null, null, 'reset'); pass();
      const palettes = require('../../docs/design/themes.json');
      const hex = h => `rgb(${parseInt(h.slice(1, 3), 16)}, ${parseInt(h.slice(3, 5), 16)}, ${parseInt(h.slice(5, 7), 16)})`;

      // Ana reorders with Move up (keyboard and pointer) and picks Pride, at 1280; the editor passes the floor at 1280, 390 and 320.
      ({ context, page } = await signIn('ana', { width: 1280, height: 900 }));
      await page.goto(web + '/me/profile');
      await page.waitForSelector('[data-profile-layout] [data-layout-section]', { timeout: 20000 });
      assert.equal(await page.isDisabled('[data-layout-up=prompts]'), true, 'the first section cannot move up'); pass();
      await page.focus('[data-layout-up=interests]'); await page.keyboard.press('Enter');
      await page.waitForSelector('[data-layout-order^="prompts appearance intimate relationships family lifestyle interests"]');
      assert.equal(await page.evaluate(() => document.activeElement?.dataset.layoutUp), 'interests', 'focus stays on the moved section'); pass();
      for (let i = 0; i < 6; i++) await page.click('[data-layout-up=interests]');
      await page.waitForSelector('[data-layout-order^="interests "]');
      assert.match(await page.textContent('[data-layout-status]'), /moved to 1 of 14/); pass();
      await page.check('[data-layout-accent=pride]');
      await page.click('[data-layout-save]');
      await page.waitForSelector('[data-layout-status=saved]');
      assert.equal(await sql(`SELECT section_order[1] || '|' || profile_accent FROM member_profiles WHERE account_id = '${id.ana}'`), 'interests|pride'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'layout editor accessibility at 1280'); pass();
      if (output) await page.locator('[data-profile-layout]').screenshot({ path: output + '/profile-layout-editor-1280.png' });
      for (const width of [390, 320]) {
        await page.setViewportSize({ width, height: 844 });
        assert.deepEqual(await page.evaluate(audit), [], `layout editor accessibility at ${width}`); pass();
        if (output) await page.locator('[data-profile-layout]').screenshot({ path: `${output}/profile-layout-editor-${width}.png` });
      }
      await context.close();

      // Ben sees the new order and the Pride band on Ana's header only; his own scheme and tokens don't change.
      for (const [viewport, scheme] of [[{ width: 1280, height: 900 }, 'light'], [{ width: 390, height: 844 }, 'dark'], [{ width: 320, height: 700 }, 'light']]) {
        ({ context, page } = await signIn('ben', viewport, scheme));
        await page.goto(`${web}/me/profile`);
        await page.waitForSelector('[data-profile-editor=ready]', { timeout: 20000 });
        const before = await page.evaluate(() => ({ scheme: document.documentElement.dataset.scheme, theme: document.documentElement.dataset.theme,
          primary: getComputedStyle(document.documentElement).getPropertyValue('--primary'), accent: getComputedStyle(document.documentElement).getPropertyValue('--accent') }));
        await page.goto(`${web}/people/${pid.ana}?mode=dating`);
        await page.waitForSelector('[data-person-more]', { timeout: 20000 });
        assert.deepEqual(await page.locator('[data-person-section]').evaluateAll(es => es.map(e => e.dataset.personSection)), ['interests', 'relationships', 'lifestyle', 'modes'],
          `Ana's order at ${viewport.width}`); pass();
        assert.equal(await page.getAttribute('[data-person-head]', 'data-profile-accent'), 'pride'); pass();
        const after = await page.evaluate(() => ({ scheme: document.documentElement.dataset.scheme, theme: document.documentElement.dataset.theme,
          primary: getComputedStyle(document.documentElement).getPropertyValue('--primary'), accent: getComputedStyle(document.documentElement).getPropertyValue('--accent') }));
        assert.deepEqual(after, before, "the viewer's own theme is unchanged"); pass();
        assert.equal(after.theme, scheme); pass();
        const pride = palettes.find(p => p.id === 'pride')[after.theme].accent;
        assert.equal(await page.$eval('[data-person-head]', e => getComputedStyle(e).borderTopColor), hex(pride), `the band is Pride's ${after.theme} accent from themes.json`); pass();
        assert.notEqual(await page.$eval('[data-person-head] h1', e => getComputedStyle(e).color), hex(pride), 'never text'); pass();
        assert.deepEqual(await page.evaluate(audit), [], `profile accessibility at ${viewport.width} (${scheme})`); pass();
        if (output) await page.screenshot({ path: `${output}/profile-layout-public-${viewport.width}-${scheme}.png`, fullPage: true });
        await context.close();
      }
      assert.equal((await layout({ sectionOrder: null, accent: null })).status, 200);
      assert.equal(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'profile-layout.changed' AND actor_account_id = '${id.ana}' AND detail IS NULL`)) > 0, true, 'audited without the layout'); pass();
    }

    console.log(`PASS: profile-details (${passed} checks).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
