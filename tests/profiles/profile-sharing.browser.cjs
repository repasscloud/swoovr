// Issue 573 (D547): private profile sharing, on the owned API/database only, with fictional adults. A link holds one opaque
// token (no id, name or mode readable) and opens only for a signed-in member who can already see the profile in that mode.
// Everyone else (a block, the wrong mode, a hidden or paused mode, another market, a closed account, an
// altered or unknown token) gets one identical answer; nobody signed in goes to the home page, as for any member page. Sharing someone else's Dating profile is refused; your own is fine.
// Then the web: the profile menu's Share profile link and Me > Profile's Share my profile (share sheet, copy, and the
// copy-by-hand fallback), the link opening the profile for an allowed member, and the neutral page for everyone else with no
// name, photo or preview metadata, at 1440 and 390, light and dark.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');
if (!process.env.SWOOVR_TEST_API_BASE || !process.env.SWOOVR_TEST_APP_DATABASE) throw Error('Profile sharing checks require the owned runner');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const edge = await require('../auth/managed-edge.cjs').managedEdge(chromium);
  let passed = 0; const pass = () => passed++;
  try {
    const names = ['ann', 'bob', 'cat', 'dan', 'eve'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('profile-share-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {}, ids = {}, display = {};
    for (const n of names) {
      tokens[n] = await memberToken(edge.browser, members[n]);
      display[n] = 'Fictional Share ' + n[0].toUpperCase() + n.slice(1);
      await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: display[n], homeCityId: 2078025 } });
      await matchReady(tokens[n]);
      for (const mode of ['dating', 'friends']) await call(tokens[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      pid[n] = (await call(tokens[n], '/api/me/profile')).body.publicId;
      ids[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tokens[n]).sub}'`);
    }
    await call(tokens.ann, '/api/me/modes/business', { method: 'PUT', body: { enabled: true, visible: true } });
    const mint = (who, profile, mode) => call(tokens[who], '/api/profile-shares', { method: 'POST', body: { profile, mode } });
    const open = (who, path) => call(who ? tokens[who] : null, '/api/profile-shares/' + path.slice(3));
    const shape = r => [r.status, r.body?.code, r.body?.title];

    // Making links.
    let r = await mint('bob', pid.ann, 'friends');
    assert.equal(r.status, 200); const friends = r.body.path; pass();
    assert.match(friends, /^\/p\/[A-Za-z0-9_-]{92}$/, 'an opaque token only'); pass();
    assert.ok(!friends.includes(pid.ann) && !friends.toLowerCase().includes(pid.ann.replaceAll('-', '')), 'no id in the link'); pass();
    const days = (new Date(r.body.expiresAt) - Date.now()) / 86400000;
    assert.ok(days > 6.99 && days <= 7.0001, 'works for 7 days'); pass();
    const neutral = shape(await mint('bob', pid.ann, 'dating'));
    assert.deepEqual(neutral, [404, 'not-available', "That profile isn't available."], "someone else's Dating profile can't be shared"); pass();
    assert.deepEqual(shape(await mint('bob', pid.ann, 'business')), neutral, 'nor a mode the sharer can\'t see it in'); pass();
    assert.deepEqual(shape(await mint('bob', crypto.randomUUID(), 'friends')), neutral, 'nor an unknown profile'); pass();
    assert.deepEqual(shape(await mint('bob', pid.ann, 'nonsense')), neutral); pass();
    r = await mint('ann', null, 'dating'); assert.equal(r.status, 200, 'your own Dating profile is fine'); const dating = r.body.path; pass();
    r = await mint('ann', pid.ann, 'business'); assert.equal(r.status, 200, 'own, by id'); const business = r.body.path; pass();
    assert.equal((await mint('bob', null, 'business')).status, 409, 'own, in a mode you have off'); pass();
    assert.equal(friends.length, dating.length, 'one length whatever the mode'); pass();
    assert.notEqual((await mint('bob', pid.ann, 'friends')).body.path, friends, 'a fresh token each time'); pass();

    // Opening them: only for members who can already see the profile in that mode.
    assert.deepEqual((await open('dan', friends)).body, { profile: pid.ann, mode: 'friends', own: false }); pass();
    assert.deepEqual((await open('dan', dating)).body, { profile: pid.ann, mode: 'dating', own: false }, 'a Dating link opens for someone who sees her in Dating'); pass();
    assert.deepEqual((await open('ann', friends)).body, { profile: pid.ann, mode: 'friends', own: true }); pass();
    const bogus = '/p/' + 'A'.repeat(92);
    assert.deepEqual(shape(await open('dan', bogus)), neutral, 'unknown token'); pass();
    const flipped = friends.slice(0, 40) + (friends[40] === 'A' ? 'B' : 'A') + friends.slice(41);
    assert.deepEqual(shape(await open('dan', flipped)), neutral, 'altered token'); pass();
    assert.deepEqual(shape(await open('dan', business)), neutral, 'the wrong mode: Dan has no Business'); pass();
    await call(tokens.dan, '/api/me/modes/business', { method: 'PUT', body: { enabled: true, visible: true } });
    assert.equal((await open('dan', business)).status, 200, 'and it opens once he does'); pass();
    for (const path of [friends, bogus]) assert.equal((await open(null, path)).status, 401, 'nobody signed in: the same answer for a good and a bad link'); pass();
    assert.equal((await call(tokens.cat, '/api/blocks', { method: 'POST', body: { profileId: pid.ann } })).status, 204);
    assert.deepEqual(shape(await open('cat', friends)), neutral, 'a block'); pass();
    await call(tokens.ann, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: false } });
    assert.deepEqual(shape(await open('dan', friends)), neutral, 'a hidden mode'); pass();
    assert.equal((await open('dan', dating)).status, 200, 'without touching another mode'); pass();
    await call(tokens.ann, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } });
    await call(tokens.ann, '/api/me/modes/friends/pause', { method: 'PUT', body: { paused: true } });
    assert.deepEqual(shape(await open('dan', friends)), neutral, 'a paused mode'); pass();
    await call(tokens.ann, '/api/me/modes/friends/pause', { method: 'PUT', body: { paused: false } });
    assert.equal((await open('dan', friends)).status, 200); pass();
    const homeBefore = await sql(`SELECT home_market_id FROM member_profiles WHERE account_id = '${ids.eve}'`);
    await sql(`UPDATE member_profiles SET home_market_id = (SELECT id FROM markets WHERE id <> '${homeBefore}' ORDER BY id LIMIT 1) WHERE account_id = '${ids.eve}'`);
    assert.deepEqual(shape(await open('eve', friends)), neutral, 'another market'); pass();
    await sql(`UPDATE member_profiles SET home_market_id = '${homeBefore}' WHERE account_id = '${ids.eve}'`);
    assert.equal((await open('eve', friends)).status, 200); pass();
    await sql(`UPDATE accounts SET status = 'PendingDeletion' WHERE id = '${ids.ann}'`);
    assert.deepEqual(shape(await open('dan', friends)), neutral, 'a closing account'); pass();
    await sql(`UPDATE accounts SET status = 'Active' WHERE id = '${ids.ann}'`);
    assert.equal((await open('dan', friends)).status, 200); pass();
    assert.equal(await sql(`SELECT count(*) FROM information_schema.columns WHERE table_schema = current_schema() AND column_name LIKE '%share_token%'`), '0', 'nothing stored'); pass();

    // Web.
    const signIn = async (who, width = 1440) => {
      const context = await edge.browser.newContext({ viewport: { width, height: 900 } }), page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done');
      await page.fill('#username', members[who].email); await page.fill('#password', members[who].password);
      await Promise.all([page.waitForURL(u => !u.href.includes('/realms/')), page.click('#kc-login')]);
      return { context, page };
    };
    // How the browser shares: 'none' (no share sheet; copy), 'sheet' (the share sheet), 'fail' (neither works).
    const stubShare = (page, how) => page.addInitScript(how => {
      window.__shared = [];
      const capture = async value => { if (how === 'fail') throw new Error('refused'); window.__shared.push(value); };
      Object.defineProperty(navigator, 'share', { configurable: true, value: how === 'sheet' ? (data => capture(data.url).then(() => { window.__sheetTitle = data.title; window.__sheetText = data.text ?? null; })) : undefined });
      Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: capture } });
    }, how);
    const shots = async (page, name, locator) => {
      for (const theme of ['light', 'dark']) for (const width of [1440, 390]) {
        await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${name} fits at ${width} ${theme}`); pass();
        if (output) await (locator ? page.locator(locator) : page).screenshot({ path: `${output}/profile-share-${name}-${width}-${theme}.png` });
      }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 1440, height: 900 });
    };

    // Bob shares Ann's Friends profile from the ⋯ menu (no share sheet: copied).
    const bob = await signIn('bob');
    let copied;
    try {
      await stubShare(bob.page, 'none');
      await bob.page.goto(`${web}/people/${pid.ann}?mode=dating`);
      await bob.page.waitForSelector('[data-person-actions] [data-safety-menu]', { timeout: 20000 });
      await bob.page.click('[data-safety-menu]');
      assert.equal(await bob.page.locator('[data-profile-share-open]').count(), 0, "no share on someone else's Dating profile"); pass();
      await bob.page.goto(`${web}/people/${pid.ann}?mode=friends`);
      await bob.page.waitForSelector('[data-person-actions] [data-safety-menu]', { timeout: 20000 });
      await bob.page.click('[data-safety-menu]');
      await bob.page.click('[data-profile-share-open]');
      await bob.page.waitForSelector('[data-profile-share-status=copied]', { timeout: 10000 });
      copied = (await bob.page.evaluate(() => window.__shared))[0];
      assert.match(copied, new RegExp('^' + web.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '/p/[A-Za-z0-9_-]{92}$')); pass();
      assert.match(await bob.page.locator('[data-profile-share-status]').innerText(), /^Link copied\. It works for 7 days, only for members who can already see this profile in Friends\.$/); pass();
      assert.equal(await bob.page.locator('[data-safety-menu-list]').count(), 0, 'the menu closed'); pass();
      await shots(bob.page, 'person-copied');
    } finally { await bob.context.close(); }

    // The share sheet, and the copy-by-hand fallback.
    const sheet = await signIn('bob');
    try {
      await stubShare(sheet.page, 'sheet');
      await sheet.page.goto(`${web}/people/${pid.ann}?mode=friends`);
      await sheet.page.waitForSelector('[data-person-actions] [data-safety-menu]', { timeout: 20000 });
      await sheet.page.click('[data-safety-menu]'); await sheet.page.click('[data-profile-share-open]');
      await sheet.page.waitForSelector('[data-profile-share-status=shared]', { timeout: 10000 });
      const sent = await sheet.page.evaluate(() => [window.__shared[0], window.__sheetTitle, window.__sheetText]);
      assert.match(sent[0], /\/p\/[A-Za-z0-9_-]{92}$/); pass();
      assert.deepEqual(sent.slice(1), ['A profile on Swoovr', null], 'the share text names no one'); pass();
    } finally { await sheet.context.close(); }
    const manual = await signIn('bob');
    try {
      await stubShare(manual.page, 'fail');
      await manual.page.goto(`${web}/people/${pid.ann}?mode=friends`);
      await manual.page.waitForSelector('[data-person-actions] [data-safety-menu]', { timeout: 20000 });
      await manual.page.click('[data-safety-menu]'); await manual.page.click('[data-profile-share-open]');
      await manual.page.waitForSelector('[data-profile-share-manual] [data-profile-share-link]', { timeout: 10000 });
      assert.match(await manual.page.inputValue('[data-profile-share-link]'), /\/p\/[A-Za-z0-9_-]{92}$/, 'the link to copy by hand'); pass();
      await shots(manual.page, 'person-manual');
    } finally { await manual.context.close(); }

    // Dan (allowed) opens it: the profile in Friends, and the token leaves the address bar.
    const dan = await signIn('dan');
    try {
      await dan.page.goto(copied);
      await dan.page.waitForURL(`${web}/people/${pid.ann}?mode=friends`, { timeout: 20000 });
      await dan.page.waitForSelector('#person-name', { timeout: 20000 });
      assert.match(await dan.page.locator('#person-name').innerText(), new RegExp('^' + display.ann)); pass();
      await dan.page.goBack({ waitUntil: 'commit' });
      assert.ok(!dan.page.url().includes('/p/'), 'replaced, not stacked: ' + dan.page.url()); pass();
    } finally { await dan.context.close(); }

    // Cat (blocked) and anyone not signed in: the same neutral page, no name, photo or preview metadata.
    const cat = await signIn('cat');
    try {
      const response = await cat.page.goto(copied);
      await cat.page.waitForSelector('[data-profile-share=gone]', { timeout: 20000 });
      const text = await cat.page.locator('main').innerText();
      assert.ok(text.includes('Profile not available') && text.includes("This link has expired, or the profile isn't available to you.") && !text.includes(display.ann)); pass();
      const html = await response.text();
      assert.ok(!html.includes(display.ann) && !html.includes(pid.ann) && !/property="og:|name="twitter:|og:image/.test(html), 'no name, id or preview metadata'); pass();
      const headers = await response.allHeaders();
      assert.deepEqual([headers['x-robots-tag'], headers['referrer-policy'], /no-store/.test(headers['cache-control'] ?? '')], ['noindex, nofollow, noarchive', 'no-referrer', true]); pass();
      await shots(cat.page, 'gone-member');
      const gone = await cat.page.locator('[data-profile-share=gone]').innerText();
      await cat.page.goto(web + bogus);
      await cat.page.waitForSelector('[data-profile-share=gone]', { timeout: 20000 });
      assert.equal(await cat.page.locator('[data-profile-share=gone]').innerText(), gone, 'a bad link reads the same'); pass();
    } finally { await cat.context.close(); }
    // Nobody signed in: like every member page, a good link and a bad one both go to the home page (UseAccountEntry).
    const anonymous = await edge.browser.newContext({ viewport: { width: 1440, height: 900 } });
    try {
      const page = await anonymous.newPage();
      for (const link of [copied, web + bogus]) {
        const response = await page.goto(link);
        assert.equal(new URL(response.url()).pathname, '/', 'sent to the home page'); pass();
        const html = await response.text();
        assert.ok(!html.includes(display.ann) && !html.includes(pid.ann) && !/property="og:|name="twitter:|og:image/.test(html), 'no name, id or preview metadata'); pass();
      }
    } finally { await anonymous.close(); }

    // Ann shares her own Friends profile from Me > Profile.
    const ann = await signIn('ann');
    try {
      await stubShare(ann.page, 'none');
      await ann.page.goto(web + '/me/profile');
      await ann.page.waitForSelector('[data-mode-card=friends]', { timeout: 20000 });
      if (await ann.page.getAttribute('[data-mode-card=friends]', 'data-mode-open') !== 'true') await ann.page.click('[data-mode-toggle=friends]');
      await ann.page.click('[data-mode-share=friends] [data-profile-share-start]');
      await ann.page.waitForSelector('[data-mode-share=friends] [data-profile-share-status=copied]', { timeout: 10000 });
      const own = (await ann.page.evaluate(() => window.__shared))[0];
      assert.equal((await open('dan', new URL(own).pathname)).body.profile, pid.ann); pass();
      await ann.page.goto(own);
      await ann.page.waitForURL(web + '/me/profile', { timeout: 20000 }); pass();
      await ann.page.waitForSelector('[data-mode-card=friends]', { timeout: 20000 });
      if (await ann.page.getAttribute('[data-mode-card=friends]', 'data-mode-open') !== 'true') await ann.page.click('[data-mode-toggle=friends]');
      await ann.page.click('[data-mode-share=friends] [data-profile-share-start]');
      await ann.page.waitForSelector('[data-mode-share=friends] [data-profile-share-status=copied]', { timeout: 10000 });
      await shots(ann.page, 'own', '[data-mode-card=friends]');
      // No share row while the mode is hidden.
      await call(tokens.ann, '/api/me/modes/business', { method: 'PUT', body: { enabled: true, visible: false } });
      await ann.page.reload(); await ann.page.waitForSelector('[data-mode-card=business]', { timeout: 20000 });
      if (await ann.page.getAttribute('[data-mode-card=business]', 'data-mode-open') !== 'true') await ann.page.click('[data-mode-toggle=business]');
      assert.equal(await ann.page.locator('[data-mode-share=business]').count(), 0); pass();
    } finally { await ann.context.close(); }

    console.log(`PASS: profile sharing (issue 573, D547), ${passed} checks (opaque 7-day token, one length for every mode, nothing stored; opens only for a member who can already see the profile in that mode; one neutral answer for a block, the wrong mode, hidden, paused, another market, a closing account, an altered or unknown token; nobody signed in goes home; no sharing someone else's Dating profile; share sheet, copy and copy-by-hand; no name or preview metadata; 1440/390 light/dark).`);
  } finally {
    await edge.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
