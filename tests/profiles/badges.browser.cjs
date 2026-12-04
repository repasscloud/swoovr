// Local acceptance for badges, staff and official bots (Q11, D108): other people's badges from server records in the
// configured order, staff in discovery with a badge they can't hide, per-bot mode authorisation through audited admin
// routes, bots only where authorised and switched on, no Photo/ID badge for a bot, admin verified never returned.
// Needs the same local stack as modes.browser.cjs plus the enrolled fictional root admin (root-admin.browser.cjs).
// Every member is a fictional adult created for this run.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, rootAdminToken, elevatedRootToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const output = process.env.SWOOVR_SCREENSHOTS;
  try {
    const people = await Promise.all(['vic', 'sam', 'fay', 'bo'].map(n => createMember('badges-' + n)));
    const [vic, sam, fay, bo] = people;
    await cli('beta', 'add', ...people.map(p => p.email));
    const tokens = {};
    for (const [key, member] of Object.entries({ vic, sam, fay, bo })) tokens[key] = await memberToken(browser, member);
    const root = await elevatedRootToken(browser);
    const account = async key => sql(`SELECT id FROM accounts WHERE subject = '${claims(tokens[key]).sub}'`);
    const pid = {};
    const setUp = async (key, name, modes) => {
      await call(tokens[key], '/api/me/profile', { method: 'PUT', body: { displayName: name, homeCityId: 2078025 } }); // Adelaide (D125)
      await matchReady(tokens[key]);
      for (const mode of modes) await call(tokens[key], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      pid[key] = (await call(tokens[key], '/api/me/profile')).body.publicId;
    };
    await setUp('vic', 'Fictional Vic', ['dating', 'friends']);
    await setUp('sam', 'Fictional Sam', ['dating']);
    await setUp('fay', 'Fictional Fay', ['dating']);
    await call(tokens.bo, '/api/session'); // creates the account record
    const ids = { sam: await account('sam'), fay: await account('fay'), bo: await account('bo'), vic: await account('vic') };
    const explore = async (mode, who = 'vic') => (await call(tokens[who], '/api/explore?mode=' + mode)).body.people;
    const card = async (key, mode = 'dating') => (await explore(mode)).find(p => p.id === pid[key]);

    // Admin routes are for admins: members and anonymous callers are refused.
    for (const [method, path, body] of [['PUT', `/api/admin/accounts/${ids.sam}/staff-affiliation`, { active: true }],
      ['PUT', `/api/admin/accounts/${ids.bo}/bot`, { bot: true }], ['PUT', `/api/admin/accounts/${ids.bo}/bot-modes`, { modes: ['dating'] }],
      ['GET', `/api/admin/accounts/${ids.bo}/bot-modes`]]) {
      assert.equal((await call(tokens.vic, path, { method, body })).status, 403, path); pass();
      assert.equal((await call(null, path, { method, body })).status, 401, path); pass();
    }

    // Staff (rules 27–37): an ordinary member in discovery, with the ruby badge while the affiliation is active.
    assert.deepEqual((await card('sam')).badges, []); pass(); // staff were excluded from Explore before Q11; now anyone
    assert.equal((await call(root, `/api/admin/accounts/${ids.sam}/staff-affiliation`, { method: 'PUT', body: { active: true } })).status, 204); pass();
    assert.deepEqual((await card('sam')).badges.map(b => b.badge), ['staff']); pass();
    assert.deepEqual((await call(tokens.sam, '/api/me')).body.badges.map(b => b.badge), ['staff']); pass();
    assert.deepEqual([(await call(tokens.sam, '/api/session')).body].map(s => [s.adminArea, s.supportArea]), [[false, false]]); pass(); // the badge grants no role (rule 31)
    assert.equal((await call(tokens.sam, '/api/admin/beta')).status, 403); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'staff.affiliated' AND target_id = '${ids.sam}' AND detail IS NULL`), '1'); pass();
    // No member route hides a badge: a profile save carrying a made-up field changes nothing (rule 34, 63).
    await call(tokens.sam, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Sam', homeCityId: 2078025, badges: [], employee: false, hideBadges: true } });
    assert.deepEqual((await card('sam')).badges.map(b => b.badge), ['staff']); pass();

    // Several badges at once (rule 57) from records; admin verified never leaves the server (rules 15, 64).
    await sql(`UPDATE member_profiles SET founding_member = true, photo_status = 'Verified', photo_checked_at = '2026-10-17T00:00:00Z',
      id_status = 'Verified', id_checked_at = '2026-10-18T00:00:00Z', admin_verified = true, admin_verified_at = now() WHERE account_id = '${ids.fay}'`);
    let fayCard = await card('fay');
    assert.deepEqual(fayCard.badges.map(b => b.badge), ['founder', 'photoVerified', 'idVerified']); pass();
    assert.ok(!JSON.stringify(fayCard).toLowerCase().includes('admin')); pass();
    let fayProfile = await call(tokens.vic, `/api/profiles/${pid.fay}`);
    assert.deepEqual(fayProfile.body.badges.map(b => [b.badge, b.checkedAt?.slice(0, 10) ?? null]),
      [['founder', null], ['photoVerified', '2026-10-17'], ['idVerified', '2026-10-18']]); pass();
    assert.equal(fayProfile.body.bot, null, 'a person has no bot block'); pass();
    assert.deepEqual(Object.keys(fayProfile.body).sort(), ['about', 'accent', 'age', 'available', 'badges', 'bot', 'displayName', 'distance', 'favourite', 'gender', 'id', 'modes', 'online', 'photo', 'pictureText', 'pronouns', 'sectionOrder', 'travel', 'updated']); pass(); // D410 online, D436/D542 updated (a band, never a date), D526 available, D448 favourite, D460 travel, D500 accent and sectionOrder, issue 763 bot (null for a person). D203: the main photo (null without one) // age, gender and pronouns only as allowed (D138, D139)
    assert.ok(!JSON.stringify(fayProfile.body).toLowerCase().includes('admin')); pass();
    await sql(`UPDATE member_profiles SET id_status = 'Expired' WHERE account_id = '${ids.fay}'`); // rule 13: an expired check shows nothing
    assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['founder', 'photoVerified']); pass();
    await sql(`UPDATE member_profiles SET id_status = 'Verified' WHERE account_id = '${ids.fay}'`);
    assert.equal((await call(root, `/api/admin/accounts/${ids.fay}/staff-affiliation`, { method: 'PUT', body: { active: true } })).status, 204);
    assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['founder', 'photoVerified', 'idVerified', 'staff']); pass();

    // The order is data (rule 61): changing badge_definitions reorders every response without a code change.
    try {
      await sql(`UPDATE badge_definitions SET sort_order = CASE badge WHEN 'Staff' THEN 0 WHEN 'Founder' THEN 9 ELSE sort_order END`);
      assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['staff', 'photoVerified', 'idVerified', 'founder']); pass();
      assert.deepEqual((await call(tokens.fay, '/api/me')).body.badges.map(b => b.badge), ['staff', 'photoVerified', 'idVerified', 'founder']); pass();
    } finally {
      await sql(`UPDATE badge_definitions SET sort_order = CASE badge WHEN 'Founder' THEN 1 WHEN 'PhotoVerified' THEN 2 WHEN 'IdVerified' THEN 3 WHEN 'Staff' THEN 4 WHEN 'Bot' THEN 5 END`);
    }
    assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['founder', 'photoVerified', 'idVerified', 'staff']); pass();

    // Official bots (rules 45–59): classified by an admin, authorised per mode, only the bot badge.
    await call(tokens.bo, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Guide Bo' } });
    let bad = await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`, { method: 'PUT', body: { modes: ['dating'] } });
    assert.deepEqual([bad.status, bad.body.code], [404, 'not-a-bot']); pass(); // not a bot yet
    assert.equal((await call(root, `/api/admin/accounts/${ids.bo}/bot`, { method: 'PUT', body: { bot: true } })).status, 204); pass();
    // A bot has no home city; it appears in the markets an admin assigns (D125 rule 38, tests/discovery/market.browser.cjs).
    assert.equal((await call(root, `/api/admin/accounts/${ids.bo}/bot-markets`, { method: 'PUT', body: { markets: ['adelaide'] } })).status, 200); pass();
    assert.equal((await call(root, `/api/admin/accounts/${ids.bo}/staff-affiliation`, { method: 'PUT', body: { active: true } })).status, 409); pass(); // a bot is never staff
    bad = await call(tokens.bo, '/api/me/modes/dating', { method: 'PUT', body: { enabled: true, visible: true } });
    assert.deepEqual([bad.status, bad.body.code], [403, 'bot-mode-not-authorised']); pass(); // nothing authorised yet
    for (const modes of [['travel'], ['DATING'], Array.from({ length: 50 }, () => 'dating').concat(['x'])]) {
      bad = await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`, { method: 'PUT', body: { modes } });
      assert.deepEqual([bad.status, bad.body.code], [400, 'unknown-mode'], JSON.stringify(modes).slice(0, 40)); pass();
    }
    let authorised = await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`, { method: 'PUT', body: { modes: ['dating', 'dating'] } });
    assert.deepEqual([authorised.status, authorised.body.modes], [200, ['dating']]); pass();
    assert.deepEqual((await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`)).body.modes, ['dating']); pass();
    assert.equal(await sql(`SELECT detail FROM audit_entries WHERE action = 'bot.modes-authorised' AND target_id = '${ids.bo}' ORDER BY id DESC LIMIT 1`), 'dating'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'bot.classified' AND target_id = '${ids.bo}'`), '1'); pass();
    assert.equal((await call(tokens.bo, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } })).body.code, 'bot-mode-not-authorised'); pass();
    assert.equal((await call(tokens.bo, '/api/me/modes/friends', { method: 'PUT', body: { enabled: false, visible: false } })).status, 200); pass(); // switching off is always allowed
    pid.bo = (await call(tokens.bo, '/api/me/profile')).body.publicId;
    assert.ok(!(await explore('dating')).some(p => p.id === pid.bo)); pass(); // authorised but not switched on
    assert.equal((await call(tokens.bo, '/api/me/modes/dating', { method: 'PUT', body: { enabled: true, visible: true } })).status, 200); pass();
    // Even with verification records and a founder flag, a bot shows only its bot badge (rules 54, 59).
    await sql(`UPDATE member_profiles SET founding_member = true, photo_status = 'Verified', id_status = 'Verified' WHERE account_id = '${ids.bo}'`);
    assert.deepEqual((await card('bo')).badges, [{ badge: 'bot', checkedAt: null }]); pass();
    assert.deepEqual((await call(tokens.bo, '/api/me')).body.badges.map(b => b.badge), ['bot']); pass();
    assert.deepEqual((await call(tokens.vic, `/api/profiles/${pid.bo}`)).body.modes.map(m => m.id), ['dating']); pass();
    assert.ok(!(await explore('friends')).some(p => p.id === pid.bo)); pass();
    // Even if its own setting says on, a bot without the authorisation is not shown (an admin's withdrawal wins at once).
    await sql(`INSERT INTO member_modes (account_id, mode_id, enabled, visible, updated_at) VALUES ('${ids.bo}', 'business', true, true, now())
      ON CONFLICT (account_id, mode_id) DO UPDATE SET enabled = true, visible = true`);
    await call(tokens.vic, '/api/me/modes/business', { method: 'PUT', body: { enabled: true, visible: true } });
    assert.ok(!(await explore('business')).some(p => p.id === pid.bo)); pass();
    await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`, { method: 'PUT', body: { modes: [] } });
    assert.ok(!(await explore('dating')).some(p => p.id === pid.bo)); pass();
    assert.equal((await call(tokens.vic, `/api/profiles/${pid.bo}`)).status, 404); pass();
    await call(root, `/api/admin/accounts/${ids.bo}/bot-modes`, { method: 'PUT', body: { modes: ['dating', 'friends'] } });
    assert.ok((await explore('dating')).some(p => p.id === pid.bo)); pass();

    // Revoking the staff affiliation removes only the badge (rule 44); the member stays in discovery.
    assert.equal((await call(root, `/api/admin/accounts/${ids.sam}/staff-affiliation`, { method: 'PUT', body: { active: false } })).status, 204);
    assert.deepEqual((await card('sam')).badges, []); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'staff.revoked' AND target_id = '${ids.sam}'`), '1'); pass();
    await call(root, `/api/admin/accounts/${ids.sam}/staff-affiliation`, { method: 'PUT', body: { active: true } });

    // Web: tiles draw the API's badges in the card's fixed order (issue 494, D406); the profile page keeps the API's order.
    const context = await browser.newContext({ viewport: { width: 390, height: 844 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', vic.email); await page.fill('#password', vic.password);
    await Promise.all([page.waitForURL(web+'/explore'),page.click('#kc-login')]);await page.goto(web+'/account');
    await page.goto(web + '/explore');
    await page.waitForSelector('[data-explore-state=ready]', { timeout: 20000 });
    const tileBadges = key => page.locator(`.member-card:has(a[href^="/people/${pid[key]}"]) .mc-badges [data-badge]`).evaluateAll(els => els.map(e => e.dataset.badge));
    assert.deepEqual(await tileBadges('fay'), ['id', 'photo', 'founding', 'staff']); pass();
    assert.deepEqual(await tileBadges('sam'), ['staff']); pass();
    assert.deepEqual(await tileBadges('bo'), ['bot']); pass();
    assert.equal(await page.locator(`.member-card:has(a[href^="/people/${pid.bo}"]) .mc-badges [data-badge=bot]`).getAttribute('aria-label'), 'Official Swoovr Bot'); pass();
    // Issue 763: a bot without a photo shows the grey-bird tile (decorative) above its one badge.
    assert.equal(await page.locator(`.member-card:has(a[href^="/people/${pid.bo}"]) [data-bot-avatar]`).getAttribute('aria-hidden'), 'true'); pass();
    if (output) await page.screenshot({ path: output + '/explore-badges-390.png', fullPage: true });
    // Issue 664 (owner): no hover text on a card's badges; one button opens the profile page's "What badges mean" dialog,
    // Escape closes it, focus goes back to the button, and the card is not opened.
    // D475 (Issue 690): the web draws badges in the card's order (ID, Photo, Founding, Staff), on the profile too.
    const cardOrder = ['idVerified', 'photoVerified', 'founder', 'staff', 'bot'], inCardOrder = list => [...list].sort((a, b) => cardOrder.indexOf(a) - cardOrder.indexOf(b));
    const fayHeld = inCardOrder((await card('fay')).badges.map(b => b.badge));
    for (const [theme, width] of [['light', 390], ['dark', 1280]]) {
      await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 844 });
      const tile = page.locator(`.member-card:has(a[href^="/people/${pid.fay}"])`), button = tile.locator('[data-card-badges]');
      assert.equal(await tile.locator('[role=tooltip], [data-card-badges][title], [data-card-badges] [title]').count(), 0, 'no tooltip on the card badges'); pass();
      assert.equal(await button.locator('svg title').count(), 0, 'no SVG hover title'); pass();
      assert.equal(await button.getAttribute('aria-label'), 'Badges: ID verified, Photo verified, Founding member, Swoovr staff'); pass();
      assert.equal(await button.getAttribute('aria-haspopup'), 'dialog'); pass();
      assert.ok((await button.boundingBox()).height >= 24); pass();
      await button.click();
      await page.waitForSelector('[data-member-dialog=badges]');
      assert.ok(page.url().endsWith('/explore'), 'reading the badges does not open the profile'); pass();
      assert.equal(await page.locator('[data-member-dialog=badges] [role=dialog]').getAttribute('aria-modal'), 'true'); pass();
      assert.equal(await page.locator('[data-member-dialog=badges] h2').textContent(), 'What badges mean'); pass();
      assert.ok(await page.evaluate(() => document.activeElement?.id === 'badges-dialog-heading'), 'focus moves into the dialog'); pass();
      assert.equal(await page.locator('[data-member-dialog=badges] h3').first().textContent(), 'Fictional Fay has'); pass();
      assert.deepEqual(await page.locator('[data-badges-held] [data-badge-row]').evaluateAll(a => a.map(x => x.dataset.badgeRow)), fayHeld); pass();
      assert.deepEqual(await page.locator('[data-badges-other] [data-badge-row]').evaluateAll(a => a.map(x => x.dataset.badgeRow)), ['bot']); pass();
      assert.equal(await page.locator('[data-member-dialog=badges]').evaluate(e => e.closest('.member-card')), null, 'the dialog is outside the card'); pass();
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)); pass();
      if (output) await page.screenshot({ path: `${output}/explore-badges-dialog-${theme}-${width}.png` });
      await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=badges]', { state: 'detached' });
      assert.ok(await button.evaluate(e => e === document.activeElement), 'focus goes back to the card badges'); pass();
      assert.ok(page.url().endsWith('/explore'), 'still on Explore'); pass();
      // The close button closes it too.
      await button.click(); await page.click('[data-member-dialog=badges] [data-dialog-close]');
      await page.waitForSelector('[data-member-dialog=badges]', { state: 'detached' });
      assert.ok(page.url().endsWith('/explore')); pass();
    }
    await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
    await page.locator(`.member-card:has(a[href^="/people/${pid.sam}"]) .mc-media`).click({ force: true });
    await page.waitForURL(`**/people/${pid.sam}**`); pass();
    await page.goto(web + `/people/${pid.fay}`);
    await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
    // Issue 509: one dialog that explains every badge; the check dates are in it (D436: the badges beside the name).
    const held = ['idVerified', 'photoVerified', 'founder', 'staff'];
    assert.equal(await page.locator('[data-open-badges]').getAttribute('data-badges'), held.join(' ')); pass();
    assert.equal(await page.locator('.person-head .badge-date').count(), 0); pass();
    for (const theme of ['light', 'dark']) for (const width of [1280, 390]) {
      await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
      const at = async s => page.locator(s).first().boundingBox();
      const [head, button, icon, h1] = [await at('.person-head'), await at('[data-open-badges]'), await at('[data-open-badges] svg'), await at('.person-head h1')];
      // Issue 568 (D436) replaced 509's top-right placement: the badges sit beside the name (or just under it when the line is
      // full), 22 px, with a 40 px target.
      const sameLine = button.x >= h1.x + h1.width - 1 && button.y < h1.y + h1.height && button.y + button.height > h1.y;
      const wrapped = button.y >= h1.y + h1.height - 1 && Math.abs(button.x - h1.x) < 2; // a narrow phone wraps them under the name
      assert.ok(icon.width >= 22 && button.height >= 40 && (sameLine || wrapped), 'beside the name ' + JSON.stringify({ button, h1 })); pass();
      assert.ok(button.x + button.width <= head.x + head.width + 1, 'inside the header'); pass();
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no sideways scroll'); pass();
      await page.click('[data-safety-menu]');
      await page.locator('[data-open-badges] svg').nth(2).click(); // any badge
      await page.waitForSelector('[data-member-dialog=badges]');
      assert.deepEqual(await page.locator('[data-badges-held] [data-badge-row]').evaluateAll(a => a.map(x => x.dataset.badgeRow)), held); pass();
      assert.deepEqual(await page.locator('[data-badges-other] [data-badge-row]').evaluateAll(a => a.map(x => x.dataset.badgeRow)), ['bot']); pass();
      assert.deepEqual(await page.locator('[data-member-dialog=badges] .badge-date').allInnerTexts(), ['Checked 18 Oct 2026', 'Checked 17 Oct 2026']); pass();
      // Issue 531: each icon is top-aligned with its own badge name, not centred on a multi-line explanation.
      for (const offset of await page.locator('[data-member-dialog=badges] [data-badge-row]').evaluateAll(rows => rows.map(r => r.querySelector('svg').getBoundingClientRect().top - r.querySelector('strong').getBoundingClientRect().top)))
        assert.ok(Math.abs(offset) <= 4, `icon top-aligned with its name (${offset}px)`);
      pass();
      assert.equal(await page.locator('[data-safety-menu-list]').count(), 0); pass();
      if (output) await page.screenshot({ path: `${output}/person-badges-dialog-${theme}-${width}.png` });
      await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=badges]', { state: 'detached' });
      assert.ok(await page.evaluate(() => document.activeElement.hasAttribute('data-open-badges')), 'focus goes back'); pass();
      if (output) await page.screenshot({ path: `${output}/person-badges-${theme}-${width}.png` });
    }
    await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
    if (output) await page.screenshot({ path: output + '/person-badges-390.png', fullPage: true });
    // D469 (issue 656): a Photo Verified past its 12-month end shows nowhere, even before the retention run records the
    // expiry (the record still says Verified here).
    await sql(`UPDATE member_profiles SET photo_manual = false, photo_verified_until = now() - interval '1 minute' WHERE account_id = '${ids.fay}'`);
    assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['founder', 'idVerified', 'staff']); pass();
    assert.deepEqual((await call(tokens.vic, `/api/profiles/${pid.fay}`)).body.badges.map(b => b.badge), ['founder', 'idVerified', 'staff']); pass();
    assert.ok(!(await call(tokens.fay, '/api/me')).body.badges.some(b => b.badge === 'photoVerified'), 'not on her own badges'); pass();
    await page.goto(web + '/explore'); await page.waitForSelector('[data-explore-state=ready]', { timeout: 20000 });
    assert.deepEqual(await tileBadges('fay'), ['id', 'founding', 'staff']); pass();
    await page.goto(web + `/people/${pid.fay}`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
    assert.equal(await page.locator('[data-open-badges]').getAttribute('data-badges'), 'idVerified founder staff'); pass();
    assert.equal(await sql(`SELECT photo_status FROM member_profiles WHERE account_id = '${ids.fay}'`), 'Verified', 'not yet retained'); pass();
    if (output) await page.screenshot({ path: output + '/person-badges-photo-ended-390.png', fullPage: true });
    await sql(`UPDATE member_profiles SET photo_verified_until = now() + interval '1 day' WHERE account_id = '${ids.fay}'`);
    assert.deepEqual((await card('fay')).badges.map(b => b.badge), ['founder', 'photoVerified', 'idVerified', 'staff'], 'before its end it shows'); pass();
    // D480 (Issue 693): an open date-of-birth or name review hides ID Verified everywhere until it's resolved.
    for (const column of ['dob_check', 'name_check']) for (const state of ['CorrectionNeeded', 'ManualReview']) {
      await sql(`UPDATE member_profiles SET ${column} = '${state}' WHERE account_id = '${ids.fay}'`);
      assert.ok(!(await card('fay')).badges.some(b => b.badge === 'idVerified'), `no ID Verified on the card (${column} ${state})`); pass();
      assert.ok(!(await call(tokens.vic, `/api/profiles/${pid.fay}`)).body.badges.some(b => b.badge === 'idVerified'), `not on the profile (${column} ${state})`); pass();
      assert.ok(!(await call(tokens.fay, '/api/me')).body.badges.some(b => b.badge === 'idVerified'), `not on her own badges (${column} ${state})`); pass();
      await sql(`UPDATE member_profiles SET ${column} = 'None' WHERE account_id = '${ids.fay}'`);
    }
    assert.ok((await card('fay')).badges.some(b => b.badge === 'idVerified'), 'back once resolved'); pass();
    await context.close();
    console.log(`PASS: badges, staff and bots acceptance, ${passed} checks (admin-only audited routes; staff in discovery with a badge that grants no role and can't be hidden; several badges from records, expiry hides, admin verified never returned; badge order from data; bots classified and authorised per mode, refused elsewhere, only the bot badge, withdrawal hides at once; web tiles and profile draw the API's badges in order).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
