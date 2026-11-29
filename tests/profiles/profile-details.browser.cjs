// Issue 448 (owner decision 27 November 2026, D457): optional profile details through the real API. The catalogue lists no
// sensitive category; a detail is saved unpublished by default and shown only in the modes the member published it in, to
// viewers who can see that mode (Dating-only details never elsewhere); a block hides everything; removal, the export, the
// audit (ids only) and the profile snapshot for moderation. Owned stack; every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, createMember, memberToken, cli, call, sql, claims, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const names = ['ana', 'ben', 'cat'];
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

    // The catalogue: no sensitive category, Dating-only details say so.
    const catalogue = (await call(tk.ana, '/api/profile-attributes')).body;
    const ids = catalogue.details.map(d => d.id);
    for (const hidden of ['religion', 'politics', 'ethnicity', 'weight', 'romantic-orientation', 'accessibility', 'nationality', 'causes', 'spirituality'])
      assert.ok(!ids.includes(hidden), 'not offered: ' + hidden);
    pass();
    assert.deepEqual(catalogue.details.find(d => d.id === 'relationship-status').modes, ['dating']); pass();
    assert.ok(catalogue.details.find(d => d.id === 'interests').options.some(o => o.id === 'hiking')); pass();

    const put = (who, detail, value, modes) => call(tk[who], `/api/me/profile-attributes/${detail}`, { method: 'PUT', body: { value, modes } });
    // Refused: sensitive, unknown, a bad value, a mode it can't appear in.
    assert.deepEqual(code(await put('ana', 'religion', 'x', ['dating'])), [404, 'unknown-profile-detail']); pass();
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
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'profile.detail.%' AND detail ILIKE '%paramedic%'`), '0', 'the audit never holds the text'); pass();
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

    // Publishing changes take effect at once; removing deletes it.
    assert.equal((await put('ana', 'height', 172, [])).status, 200);
    assert.ok(!detailsIn(await view('ben', 'friends'), 'friends').some(d => d.id === 'height'), 'unpublished again'); pass();
    assert.equal((await call(tk.ana, '/api/me/profile-attributes/height', { method: 'DELETE' })).status, 200);
    assert.equal(await sql(`SELECT count(*) FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'height'`), '0'); pass();

    // The audit has ids only; the moderation snapshot has what was shown; the export has everything saved.
    assert.ok(Number(await sql(`SELECT count(*) FROM audit_entries WHERE actor_account_id = '${id.ana}' AND action LIKE 'profile.detail.%'`)) >= 5); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'profile.detail.%' AND (detail ILIKE '%single%' OR detail ILIKE '%never%' OR detail ILIKE '%hiking%')`), '0'); pass();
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
    const signIn = async (who, viewport) => {
      const context = await browser.newContext({ viewport });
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
      await imperial.page.click('[data-detail-toggle=appearance]');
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
    await page.selectOption('[data-detail-select=alcohol]', 'socially');
    await page.waitForSelector('[data-detail="alcohol"][data-detail-saved=yes] [data-detail-private=alcohol]');
    assert.equal(await sql(`SELECT value::text || '|' || array_to_string(modes, ',') FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'alcohol'`), '"socially"|', 'saved, shown to nobody'); pass();
    await page.check('[data-detail-mode="alcohol:dating"]');
    await page.waitForSelector('[data-detail="alcohol"]:not(:has([data-detail-private]))');
    assert.equal(await sql(`SELECT array_to_string(modes, ',') FROM profile_attribute_values WHERE account_id = '${id.ana}' AND attribute_id = 'alcohol'`), 'dating'); pass();
    await page.click('[data-detail-toggle=appearance]');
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

    console.log(`PASS: profile-details (${passed} checks).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
