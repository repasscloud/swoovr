// D473 part 2 (#663 §2, notice 0.23): intimate characteristics through the real API and the web. The owned stack runs with
// Profiles:IntimateDetails:Enabled (as local and UAT). Only in Dating; the publisher and the viewer both ID Verified now
// (D480: an open name or date-of-birth review counts as not verified); the viewer opted in to Show me intimate details;
// connections only per detail (on from the first save); blocks hide them; never in another mode, Explore, routine
// profile versions or the audit; their own consent, before the first save, withdrawn at once. Screenshots at 1440 and 390
// of the editor, the consent dialog, the opt-in and the profile card. Owned stack; every person is fictional and
// ID Verified is simulated in the local database only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, createMember, memberToken, cli, call, sql, claims, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
const INTIMATE = ['penis-length', 'penis-girth', 'circumcision', 'cup-size', 'band-size', 'chest', 'waist', 'hips', 'buttocks', 'pubic-hair', 'intimate-piercings', 'intimate-piercing-details'];

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    // pub publishes; con is connected with pub in Dating; str shares the market only; unv isn't ID Verified; rev is under
    // review; nop never opts in; blk is blocked by pub; new is ID Verified with nothing saved (for the consent screenshots).
    const names = ['pub', 'con', 'str', 'unv', 'rev', 'nop', 'blk', 'new'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('intim-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tk = {}, pid = {}, id = {};
    for (const n of names) {
      tk[n] = await memberToken(browser, members[n]);
      const saved = await call(tk[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Intim ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n); pid[n] = saved.body.publicId;
      id[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk[n]).sub}'`);
      for (const mode of ['dating', 'friends']) await call(tk[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tk[n]);
      if (n !== 'unv') await sql(`UPDATE member_profiles SET id_status = 'Verified', id_checked_at = now() WHERE account_id = '${id[n]}'`); // simulated for this local test
    }

    // The catalogue: every #663 §2 field, for everyone alike, Dating only, marked intimate, never filterable.
    const catalogue = (await call(tk.pub, '/api/profile-attributes')).body;
    assert.deepEqual(catalogue.details.filter(d => d.restricted === 'intimate').map(d => d.id), INTIMATE, 'the intimate fields'); pass();
    assert.ok(catalogue.details.filter(d => d.restricted === 'intimate').every(d => !d.filterable && d.modes.join() === 'dating' && d.category === 'intimate'), 'Dating only, never filterable'); pass();
    assert.deepEqual((await call(tk.con, '/api/profile-attributes')).body.details.filter(d => d.restricted === 'intimate').map(d => d.id), INTIMATE, 'no inference: the same for every member'); pass();
    assert.match(catalogue.details.find(d => d.id === 'penis-length').help, /erect.*along the top/, 'measurement definition'); pass();

    const put = (who, detail, value, modes, connectionsOnly) => call(tk[who], `/api/me/profile-attributes/${detail}`, { method: 'PUT', body: { value, modes, connectionsOnly } });
    // Consent first, its own; never preselected; ID Verified to give it.
    assert.deepEqual(code(await put('pub', 'penis-length', 15, ['dating'])), [409, 'consent-required']); pass();
    const state0 = (await call(tk.pub, '/api/me/intimate-details')).body;
    assert.deepEqual([state0.available, state0.idVerified, state0.consent, state0.showToMe], [true, true, false, false]); pass();
    assert.deepEqual(code(await call(tk.pub, '/api/me/intimate-details/consent', { method: 'PUT', body: { agree: false } })), [400, 'invalid-request'], 'never preselected'); pass();
    assert.deepEqual(code(await call(tk.unv, '/api/me/intimate-details/consent', { method: 'PUT', body: { agree: true } })), [403, 'id-verification-required']); pass();
    const agreed = await call(tk.pub, '/api/me/intimate-details/consent', { method: 'PUT', body: { agree: true } });
    assert.equal(agreed.status, 200); assert.equal(agreed.body.consent, true); pass();
    assert.equal((await call(tk.pub, '/api/me/restricted-details')).body.identityConsent, false, 'separate from identity and background consent'); pass();

    // Saved sealed, unpublished and connections only the first time, whatever was asked; Dating only.
    assert.equal((await put('pub', 'penis-length', 15, ['dating'], false)).status, 200);
    assert.equal(await sql(`SELECT value::text || '|' || array_to_string(modes, ',') || '|' || (sealed_value IS NOT NULL)::text || '|' || connections_only::text FROM profile_attribute_values WHERE account_id = '${id.pub}' AND attribute_id = 'penis-length'`),
      'null||true|true', 'sealed, unpublished, connections only'); pass();
    assert.deepEqual(code(await put('pub', 'penis-length', 15, ['friends'])), [400, 'invalid-profile-detail'], 'Dating only'); pass();
    assert.equal((await put('pub', 'penis-length', 15, ['dating'])).status, 200);
    assert.equal((await put('pub', 'cup-size', 'c', [])).status, 200);
    assert.equal((await put('pub', 'cup-size', 'c', ['dating'], false)).status, 200);
    assert.equal((await put('pub', 'buttocks', 'rounded', [])).status, 200, 'saved, kept hidden');
    const mine = (await call(tk.pub, '/api/me/profile-attributes')).body;
    assert.deepEqual(mine.filter(v => INTIMATE.includes(v.id)).map(v => [v.id, v.modes.join(), v.connectionsOnly]).sort(),
      [['buttocks', '', true], ['cup-size', 'dating', false], ['penis-length', 'dating', true]]); pass();

    // Viewers opt in (ID Verified only); the connection is made in Dating; pub blocks blk.
    for (const n of ['con', 'str', 'blk']) assert.equal((await call(tk[n], '/api/me/intimate-details/viewing', { method: 'PUT', body: { show: true } })).body.showToMe, true, n);
    assert.deepEqual(code(await call(tk.unv, '/api/me/intimate-details/viewing', { method: 'PUT', body: { show: true } })), [403, 'id-verification-required']); pass();
    await sql(`UPDATE member_profiles SET show_intimate_details = true WHERE account_id IN ('${id.unv}', '${id.rev}')`); // stored on, so only the server's live check decides
    await sql(`UPDATE member_profiles SET dob_check = 'ManualReview' WHERE account_id = '${id.rev}'`);
    const ask = await call(tk.con, '/api/requests', { method: 'POST', body: { to: pid.pub, mode: 'dating' } });
    assert.equal((await call(tk.pub, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
    assert.equal((await call(tk.pub, '/api/blocks', { method: 'POST', body: { profileId: pid.blk } })).status, 204);

    const view = (who, mode) => call(tk[who], `/api/profiles/${pid.pub}?mode=${mode}`);
    const intimateIn = async (who, mode) => { const r = await view(who, mode); return (r.body?.modes ?? []).flatMap(m => m.details ?? []).filter(d => d.category === 'intimate').map(d => d.id + '=' + d.values.join('|')).sort(); };
    assert.deepEqual(await intimateIn('con', 'dating'), ['cup-size=C', 'penis-length=15 cm'], 'a Dating connection sees both, labels only'); pass();
    assert.deepEqual(await intimateIn('str', 'dating'), ['cup-size=C'], 'not connected: connections-only hidden'); pass();
    assert.deepEqual(await intimateIn('str', 'friends'), [], 'a Friends view gets nothing'); pass();
    assert.deepEqual(await intimateIn('unv', 'dating'), [], 'viewer not ID Verified'); pass();
    assert.deepEqual(await intimateIn('rev', 'dating'), [], 'viewer under review (D480)'); pass();
    assert.deepEqual(await intimateIn('nop', 'dating'), [], 'viewer not opted in'); pass();
    assert.equal((await view('blk', 'dating')).status, 404, 'blocked: nothing at all'); pass();
    for (const who of ['unv', 'rev', 'nop']) {
      const raw = JSON.stringify((await view(who, 'dating')).body);
      assert.ok(!INTIMATE.some(i => raw.includes(`"${i}"`)) && !raw.includes('"intimate"'), 'nothing intimate in the payload: ' + who); pass();
    }
    // The publisher's ID lapses or goes under review: hidden at once, and they can't change them.
    await sql(`UPDATE member_profiles SET name_check = 'ManualReview' WHERE account_id = '${id.pub}'`);
    assert.deepEqual(await intimateIn('con', 'dating'), [], 'publisher under review'); pass();
    assert.deepEqual(code(await put('pub', 'cup-size', 'd', ['dating'])), [403, 'id-verification-required']); pass();
    await sql(`UPDATE member_profiles SET name_check = 'None' WHERE account_id = '${id.pub}'`);
    assert.equal((await intimateIn('con', 'dating')).length, 2, 'shown again once resolved'); pass();
    // The viewer turns it off.
    assert.equal((await call(tk.con, '/api/me/intimate-details/viewing', { method: 'PUT', body: { show: false } })).body.showToMe, false);
    assert.deepEqual(await intimateIn('con', 'dating'), [], 'switched off'); pass();
    assert.equal((await call(tk.con, '/api/me/intimate-details/viewing', { method: 'PUT', body: { show: true } })).status, 200);

    // Never in Explore, profile versions or the audit; the member's own export holds them.
    const explore = JSON.stringify((await call(tk.str, '/api/explore?mode=dating')).body);
    assert.ok(!INTIMATE.some(i => explore.includes(`"${i}"`)) && !explore.includes('Intimate'), 'never in Explore'); pass();
    const versions = await sql(`SELECT coalesce(string_agg(content_json, ' '), '') FROM profile_versions WHERE account_id = '${id.pub}'`);
    assert.ok(!INTIMATE.some(i => versions.includes(`"${i}"`)) && !versions.includes('15 cm'), 'routine versions never hold intimate details'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE detail ILIKE '%rounded%' OR detail ILIKE '%15 cm%' OR (action LIKE 'profile.intimate%' AND detail IS NOT NULL)`), '0', 'no value in the audit'); pass();
    const ticket = await call(tk.pub, '/api/me/export', { method: 'POST' });
    const exported = await (await fetch(api + '/' + ticket.body.path, { headers: { Authorization: 'Bearer ' + tk.pub } })).json();
    assert.deepEqual(exported.profileDetails.find(d => d.detail === 'penis-length')?.value, 15, 'export: own value'); pass();
    assert.equal(exported.profileDetails.find(d => d.detail === 'penis-length')?.connectionsOnly, true); pass();
    assert.ok(exported.restrictedDetailConsents.some(c => c.category === 'intimate' && c.withdrawnAt === null), 'export: the intimate consent'); pass();

    // Web.
    const signIn = async (who, viewport) => {
      const context = await browser.newContext({ viewport });
      const page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done'); await page.fill('#username', members[who].email); await page.fill('#password', members[who].password);
      await Promise.all([page.waitForURL(u => !u.href.includes('/realms/')), page.click('#kc-login')]);
      return { context, page };
    };
    for (const [width, height] of [[1440, 900], [390, 844]]) {
      // The editor: a locked, folded section; the rules; Connections only per detail.
      let { context, page } = await signIn('pub', { width, height });
      await page.goto(web + '/me/profile'); await page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
      assert.equal(await page.getAttribute('[data-detail-category=intimate]', 'data-detail-open'), 'false', 'folded by default'); pass();
      await page.click('[data-detail-toggle=intimate]');
      await page.waitForSelector('[data-intimate-panel=given]');
      assert.equal(await page.isChecked('[data-detail-connections-only=penis-length]'), true); pass();
      assert.equal(await page.isChecked('[data-detail-connections-only=cup-size]'), false); pass();
      assert.ok((await page.textContent('[data-detail-help=penis-length]')).includes('along the top'), 'definition shown'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'editor accessibility ' + width); pass();
      if (output) await page.locator('[data-detail-category=intimate]').screenshot({ path: `${output}/intimate-editor-${width}.png` });
      await context.close();
      // Consent: a verified member with nothing yet.
      ({ context, page } = await signIn('new', { width, height }));
      await page.goto(web + '/me/profile'); await page.waitForSelector('[data-profile-details=ready]', { timeout: 20000 });
      await page.click('[data-detail-toggle=intimate]');
      await page.waitForSelector('[data-intimate-panel=needed]');
      assert.equal(await page.getAttribute('[data-detail=penis-length]', 'data-detail-locked'), 'true', 'locked until consent'); pass();
      await page.click('[data-intimate-consent-open]');
      await page.waitForSelector('[data-intimate-consent-dialog]');
      assert.equal(await page.isChecked('[data-intimate-consent-tick]'), false, 'unticked'); pass();
      assert.equal(await page.isDisabled('[data-intimate-consent-agree]'), true); pass();
      assert.ok((await page.textContent('[data-intimate-consent-dialog]')).includes('not consent to sexual contact'), 'the not-consent sentence'); pass();
      if (output) await page.screenshot({ path: `${output}/intimate-consent-${width}.png`, fullPage: true });
      await page.click('[data-intimate-consent-decline]');
      await context.close();
      // The opt-in in Privacy & safety.
      ({ context, page } = await signIn('con', { width, height }));
      await page.goto(web + '/me/safety'); await page.waitForSelector('[data-intimate-viewing=on]', { timeout: 20000 });
      assert.ok((await page.textContent('[data-intimate-not-consent]')).includes('not consent to sexual contact, explicit messages or images')); pass();
      if (output) await page.locator('[data-intimate-viewing]').screenshot({ path: `${output}/intimate-opt-in-${width}.png` });
      // The profile card, for the Dating connection.
      await page.goto(`${web}/people/${pid.pub}?mode=dating`); await page.waitForSelector('[data-person-more]', { timeout: 20000 });
      if (await page.isVisible('[data-section-toggle=intimate][aria-expanded=false]')) await page.click('[data-section-toggle=intimate]');
      await page.waitForSelector('[data-person-section=intimate] [data-person-intimate-note]');
      assert.deepEqual(await page.locator('[data-person-section=intimate] [data-person-detail]').evaluateAll(es => es.map(e => e.dataset.personDetail)), ['penis-length', 'cup-size'], 'the intimate card'); pass();
      assert.ok((await page.textContent('[data-person-intimate-note]')).includes('not consent to sexual contact'), 'the card says it too'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'profile accessibility ' + width); pass();
      if (output) await page.locator('[data-person-section=intimate]').screenshot({ path: `${output}/intimate-profile-card-${width}.png` });
      await context.close();
      // Someone not opted in sees no intimate card at all.
      // pub publishes nothing else here, so the details cards may be absent altogether: wait for the loaded page instead.
      ({ context, page } = await signIn('nop', { width, height }));
      await page.goto(`${web}/people/${pid.pub}?mode=dating`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
      assert.equal(await page.locator('[data-person-section=intimate]').count(), 0, 'no card'); pass();
      await context.close();
    }

    // Withdrawal: every intimate detail at once; the consent row stays without values.
    const withdrawn = await call(tk.pub, '/api/me/intimate-details/consent', { method: 'DELETE' });
    assert.equal(withdrawn.status, 200); assert.equal(withdrawn.body.consent, false); pass();
    assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.pub}' AND attribute_id IN (${INTIMATE.map(i => `'${i}'`).join(',')})`), '0', 'all removed'); pass();
    assert.equal(await sql(`SELECT withdrawn_reason FROM restricted_detail_consents WHERE account_id = '${id.pub}' AND category = 'intimate'`), 'withdrawn'); pass();
    assert.deepEqual(await intimateIn('con', 'dating'), [], 'gone for viewers at once'); pass();
    assert.deepEqual(code(await put('pub', 'cup-size', 'c', [])), [409, 'consent-required'], 'consent again before adding again'); pass();

    console.log(`PASS: intimate-details (${passed} checks).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
