// D535 (issue 832): a member pauses one mode, on the owned API/database only, with fictional adults. Checks: not paused
// by default; once paused the mode is out of Explore and profile links for new people (a cached search result and a
// direct URL both read as not found), with no leak into another mode; the paused member sees no new people there and
// can't start requests there; connections, pending requests and chats carry on; other modes are untouched; Show my
// profile and the D534 request switch keep their values; resume brings everything back. Then the preview, the paused
// state and Resume on Me > Profile, and Explore's notice, at phone and desktop widths, light and dark.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');
if (!process.env.SWOOVR_TEST_API_BASE || !process.env.SWOOVR_TEST_APP_DATABASE) throw Error('Mode pause checks require the owned runner');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const edge = await require('../auth/managed-edge.cjs').managedEdge(chromium);
  let passed = 0; const pass = () => passed++;
  try {
    const names = ['ann', 'bob', 'cat', 'dan'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('mode-pause-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {}, ids = {};
    for (const n of names) {
      tokens[n] = await memberToken(edge.browser, members[n]);
      await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional ' + n[0].toUpperCase() + n.slice(1), homeCityId: 2078025 } });
      await matchReady(tokens[n]);
      for (const mode of ['dating', 'friends']) await call(tokens[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      pid[n] = (await call(tokens[n], '/api/me/profile')).body.publicId;
      ids[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tokens[n]).sub}'`);
    }
    const send = (from, to, mode) => call(tokens[from], '/api/requests', { method: 'POST', body: { to: pid[to], mode } });
    const answer = (who, id, what) => call(tokens[who], `/api/requests/${id}/${what}`, { method: 'POST' });
    const pause = (who, mode, paused) => call(tokens[who], `/api/me/modes/${mode}/pause`, { method: 'PUT', body: { paused } });
    const own = async (who, mode) => (await call(tokens[who], '/api/me/profile')).body.modes.find(m => m.id === mode);
    const profile = (viewer, person, mode) => call(tokens[viewer], `/api/profiles/${pid[person]}${mode ? '?mode=' + mode : ''}`);
    const explore = (who, mode) => call(tokens[who], '/api/explore?mode=' + mode);
    const people = async (who, mode) => (await explore(who, mode)).body.people.map(p => p.id);
    const code = r => [r.status, r.body?.code];

    assert.deepEqual((await call(tokens.ann, '/api/me/profile')).body.modes.map(m => m.pausedAt ?? null), [null, null, null, null], 'not paused by default'); pass();
    // Before: Bob is connected to Ann in Dating with a chat; Dan has a pending Dating request to Ann; Cat found Ann in Explore.
    const bobAnn = (await send('bob', 'ann', 'dating')).body.id;
    assert.equal((await answer('ann', bobAnn, 'accept')).status, 200); pass();
    const chat = (await call(tokens.bob, '/api/conversations', { method: 'POST', body: { to: pid.ann } })).body.id;
    assert.equal((await call(tokens.bob, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional hello before the pause' } })).status, 201); pass();
    const danAnn = (await send('dan', 'ann', 'dating')).body.id; assert.ok(danAnn); pass();
    assert.ok((await people('cat', 'dating')).includes(pid.ann), 'Cat found Ann in Dating (the cached search)'); pass();

    // Pause Dating.
    assert.deepEqual(code(await pause('ann', 'business', true)), [403, 'mode-not-enabled'], 'only a mode in use can be paused'); pass();
    assert.deepEqual(code(await pause('ann', 'travel', true)), [404, 'unknown-mode']); pass();
    let r = await pause('ann', 'dating', true);
    assert.equal(r.status, 200); const dating = r.body.modes.find(m => m.id === 'dating');
    assert.ok(dating.pausedAt); assert.deepEqual([dating.enabled, dating.visible, dating.requestsPaused], [true, true, false], 'other settings keep their values'); pass();
    assert.equal(r.body.modes.find(m => m.id === 'friends').pausedAt ?? null, null, 'Friends is untouched'); pass();
    assert.equal((await pause('ann', 'dating', true)).body.modes.find(m => m.id === 'dating').pausedAt, dating.pausedAt, 'pausing again keeps the first time'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'mode.paused' AND actor_account_id = '${ids.ann}'`), '1'); pass();

    // New people: out of Dating discovery, the cached result and the direct URL read as not found; Friends unchanged and never shows Dating.
    assert.ok(!(await people('cat', 'dating')).includes(pid.ann)); pass();
    assert.deepEqual(code(await profile('cat', 'ann', 'dating')), [404, 'unknown-mode'], 'a direct link to the paused mode'); pass();
    assert.deepEqual(code(await send('cat', 'ann', 'dating')), [404, 'not-available'], 'no new request in the paused mode'); pass();
    assert.ok((await people('cat', 'friends')).includes(pid.ann), 'Friends still lists Ann'); pass();
    r = await profile('cat', 'ann', 'friends');
    assert.equal(r.status, 200); assert.deepEqual(r.body.modes.map(m => m.id), ['friends'], 'no cross-mode leak'); pass();
    r = await profile('cat', 'ann');
    assert.deepEqual(r.body.modes.map(m => m.id), ['friends'], 'without a mode, only Friends'); pass();
    assert.ok(!JSON.stringify(r.body).toLowerCase().includes('pause'), 'nothing says paused'); pass();

    // Existing relations carry on.
    r = await profile('bob', 'ann', 'dating');
    assert.equal(r.status, 200); assert.equal(r.body.modes.find(m => m.id === 'dating').connection, 'connected', 'a connection still opens the profile'); pass();
    assert.equal((await call(tokens.bob, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional hello during the pause' } })).status, 201); pass();
    assert.equal((await call(tokens.ann, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional reply during the pause' } })).status, 201); pass();
    assert.equal((await profile('dan', 'ann', 'dating')).body.modes.find(m => m.id === 'dating').connection, 'sent', 'a pending request still shows'); pass();
    assert.equal((await answer('ann', danAnn, 'accept')).status, 200, 'and Ann can still accept it'); pass();

    // The paused member: no new people in Dating, no new Dating requests; Friends as usual.
    assert.deepEqual(code(await explore('ann', 'dating')), [403, 'mode-paused']); pass();
    assert.deepEqual(code(await call(tokens.ann, '/api/explore?mode=dating&scope=nearMe')), [403, 'mode-paused'], 'Near me too'); pass();
    assert.deepEqual(code(await call(tokens.ann, '/api/travel/visitors?mode=dating')), [403, 'mode-paused'], 'and the visitor list'); pass();
    assert.deepEqual(code(await profile('ann', 'cat', 'dating')), [404, 'unknown-mode'], 'nor open new profiles there'); pass();
    assert.deepEqual(code(await send('ann', 'cat', 'dating')), [403, 'mode-paused']); pass();
    assert.ok((await people('ann', 'friends')).includes(pid.cat)); pass();
    assert.equal((await send('ann', 'cat', 'friends')).status, 201); pass();

    // Resume brings it back.
    r = await pause('ann', 'dating', false);
    assert.equal(r.body.modes.find(m => m.id === 'dating').pausedAt ?? null, null); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'mode.resumed' AND actor_account_id = '${ids.ann}'`), '1'); pass();
    assert.ok((await people('cat', 'dating')).includes(pid.ann)); pass();
    assert.equal((await profile('cat', 'ann', 'dating')).status, 200); pass();
    assert.equal((await send('cat', 'ann', 'dating')).status, 201); pass();
    assert.equal((await own('ann', 'dating')).requestsPaused, false, 'the request switch kept its own value'); pass();

    // Web: the preview, the paused state and Resume; Explore's notice.
    const context = await edge.browser.newContext({ viewport: { width: 390, height: 844 } }), page = await context.newPage();
    try {
      await page.goto(web + '/account/sign-in?intro=done');
      await page.fill('#username', members.ann.email); await page.fill('#password', members.ann.password);
      await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
      await page.goto(web + '/me/profile');
      await page.waitForSelector('[data-mode-card=dating][data-mode-open=true] [data-pause-mode=dating]', { timeout: 20000 });
      await page.click('[data-pause-mode=dating]');
      await page.waitForSelector('[data-pause-preview=dating]');
      assert.equal(await own('ann', 'dating').then(m => m.pausedAt ?? null), null, 'opening the preview pauses nothing'); pass();
      const preview = await page.locator('[data-pause-preview=dating]').innerText();
      for (const words of ['Explore, Near me, search or visitor lists', 'connections', 'other modes', 'no end date', "isn't incognito", 'suspension', 'deleting your account'])
        assert.ok(preview.includes(words), 'the preview says: ' + words);
      pass();
      for (const theme of ['light', 'dark']) for (const width of [390, 1280]) {
        await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `preview fits at ${width} ${theme}`); pass();
        if (output) await page.locator('[data-mode-card=dating]').screenshot({ path: `${output}/mode-pause-preview-${width}-${theme}.png` });
      }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
      await page.click('[data-confirm-pause=dating]');
      await page.waitForSelector('[data-mode-pause=dating][data-mode-paused=true] [data-resume-mode=dating]');
      assert.ok((await own('ann', 'dating')).pausedAt, 'confirming pauses'); pass();
      assert.equal((await page.locator('[data-mode-card=dating] [data-mode-summary=paused]').textContent()).trim(), 'Paused'); pass();
      assert.equal(await page.isDisabled('[data-pause-requests=dating]'), true, 'the request switch waits while the mode is paused'); pass();
      for (const theme of ['light', 'dark']) for (const width of [390, 1280]) {
        await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
        if (output) await page.locator('[data-mode-card=dating]').screenshot({ path: `${output}/mode-pause-paused-${width}-${theme}.png` });
      }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
      await page.goto(web + '/explore');
      await page.waitForSelector('[data-explore=ready]', { timeout: 20000 });
      await page.click('[data-modes] [data-mode=dating]');
      await page.waitForSelector('[data-explore-local=mode-paused]');
      assert.match(await page.locator('[data-explore-local=mode-paused]').innerText(), /You've paused Dating/); pass();
      for (const theme of ['light', 'dark']) for (const width of [390, 1280]) {
        await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `Explore fits at ${width} ${theme}`); pass();
        if (output) await page.screenshot({ path: `${output}/mode-pause-explore-${width}-${theme}.png` });
      }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
      await page.click('[data-explore-local=mode-paused] a');
      await page.waitForSelector('[data-resume-mode=dating]', { timeout: 20000 });
      await page.click('[data-resume-mode=dating]');
      await page.waitForSelector('[data-mode-pause=dating][data-mode-paused=false]');
      assert.equal((await own('ann', 'dating')).pausedAt ?? null, null, 'Resume resumes'); pass();
    } finally { await context.close(); }
    console.log(`PASS: mode pause (D535), ${passed} checks (not paused by default, per mode, out of Explore and direct links for new people including a cached result, no cross-mode leak, connections/pending requests/chats carry on, the paused member sees and contacts no new people there (Explore, Near me, visitors, profiles, requests), other modes and settings unchanged, resume, preview/paused/Resume on Me > Profile and Explore's notice at 390/1280 light/dark).`);
  } finally {
    await edge.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
