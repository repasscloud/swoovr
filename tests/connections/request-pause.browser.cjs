// D534 (issue 833): a member pauses new requests in one mode, on the owned API/database only, with fictional adults.
// Checks: off by default; the profile stays shown in Explore and opens; senders get one neutral refusal (no reason) at
// send time, including a stale client and a send racing the pause; pending requests stay answerable both ways; an
// existing chat carries on; other modes are untouched; blocked members still read as not found; the daily request limit
// is not used up by refusals; resume reopens requests. Then the switch on Me > Profile and the neutral line on the
// person page, at phone and desktop widths, light and dark.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');
if (!process.env.SWOOVR_TEST_API_BASE || !process.env.SWOOVR_TEST_APP_DATABASE) throw Error('Request pause checks require the owned runner');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const edge = await require('../auth/managed-edge.cjs').managedEdge(chromium);
  let passed = 0; const pass = () => passed++;
  try {
    const names = ['ann', 'bob', 'cat', 'dan', 'eve', 'fay', 'gus'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('request-pause-' + n)])));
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
    const pause = (who, mode, paused) => call(tokens[who], `/api/me/modes/${mode}/requests`, { method: 'PUT', body: { paused } });
    const own = async (who, mode) => (await call(tokens[who], '/api/me/profile')).body.modes.find(m => m.id === mode);
    const modeOf = async (viewer, person, mode) => (await call(tokens[viewer], `/api/profiles/${pid[person]}?mode=${mode}`)).body.modes.find(m => m.id === mode);
    const explore = async (who, mode) => (await call(tokens[who], '/api/explore?mode=' + mode)).body.people.map(p => p.id);
    const code = r => [r.status, r.body?.code];

    // Off by default in every mode.
    assert.deepEqual((await call(tokens.ann, '/api/me/profile')).body.modes.map(m => m.requestsPaused), [false, false, false, false]); pass();

    // Before the pause: Bob has a pending Friends request to Ann, Ann one to Eve in Dating, and Cat is connected to Ann in Dating with a chat.
    const bobAnn = (await send('bob', 'ann', 'friends')).body.id; assert.ok(bobAnn); pass();
    const annEve = (await send('ann', 'eve', 'dating')).body.id; assert.ok(annEve); pass();
    const catAnn = (await send('cat', 'ann', 'dating')).body.id;
    assert.equal((await answer('ann', catAnn, 'accept')).status, 200); pass();
    const chat = (await call(tokens.cat, '/api/conversations', { method: 'POST', body: { to: pid.ann } })).body.id;
    assert.equal((await call(tokens.cat, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional hello before the pause' } })).status, 201); pass();
    // Dan is blocked by Ann.
    assert.equal((await call(tokens.ann, '/api/blocks', { method: 'POST', body: { profileId: pid.dan } })).status, 204); pass();
    // A stale client: Bob's page loaded while requests were open.
    assert.equal((await modeOf('bob', 'ann', 'dating')).canRequest, true); pass();

    // Ann pauses Dating only.
    let r = await pause('ann', 'dating', true);
    assert.equal(r.status, 200); assert.equal(r.body.modes.find(m => m.id === 'dating').requestsPaused, true); pass();
    assert.equal(r.body.modes.find(m => m.id === 'friends').requestsPaused, false, 'Friends is untouched'); pass();
    assert.deepEqual([(await own('ann', 'dating')).enabled, (await own('ann', 'dating')).visible], [true, true], 'the profile stays shown'); pass();
    assert.equal((await pause('ann', 'dating', true)).status, 200, 'pausing twice is fine'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'mode.requests-paused' AND actor_account_id = '${ids.ann}'`), '1'); pass();
    assert.deepEqual(code(await pause('ann', 'travel', true)), [404, 'unknown-mode']); pass();

    // The profile stays in Explore and opens; the request action is unavailable, without a reason.
    assert.ok((await explore('bob', 'dating')).includes(pid.ann)); pass();
    const bobView = await modeOf('bob', 'ann', 'dating');
    assert.deepEqual([bobView.connection, bobView.canRequest, bobView.requestsUnavailable], ['none', false, true]); pass();
    assert.ok(!JSON.stringify(bobView).toLowerCase().includes('pause'), 'nothing says "paused"'); pass();
    assert.equal((await modeOf('bob', 'ann', 'friends')).connection, 'sent', 'the Friends request is still pending'); pass();

    // Send time: the stale client's send is refused with the neutral code; no request, and the daily limit is untouched.
    const before = await sql(`SELECT count(*) FROM connection_requests WHERE from_account_id = '${ids.bob}'`);
    r = await send('bob', 'ann', 'dating');
    assert.deepEqual(code(r), [409, 'requests-unavailable']); pass();
    assert.ok(!JSON.stringify(r.body).toLowerCase().includes('pause'), 'the refusal never says why'); pass();
    assert.equal(await sql(`SELECT count(*) FROM connection_requests WHERE from_account_id = '${ids.bob}'`), before); pass();
    for (let i = 0; i < 25; i++) assert.equal((await send('bob', 'ann', 'dating')).status, 409);
    pass(); // 26 refusals, beyond the 20 a day, and none counted
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'request.rate-limited' AND actor_account_id = '${ids.bob}'`), '0'); pass();
    r = await send('bob', 'eve', 'dating'); assert.equal(r.status, 201, 'Bob can still send to others'); pass();

    // Blocked members still read as not found, never as "unavailable".
    assert.deepEqual(code(await send('dan', 'ann', 'dating')), [404, 'not-available']); pass();
    assert.equal((await call(tokens.dan, `/api/profiles/${pid.ann}?mode=dating`)).status, 404); pass();

    // Existing pending requests stay answerable both ways; the chat carries on.
    assert.equal((await answer('ann', bobAnn, 'accept')).status, 200, 'Ann accepts a request she already had'); pass();
    assert.equal((await answer('eve', annEve, 'accept')).status, 200, "Ann's own sent request can still be accepted"); pass();
    assert.equal((await call(tokens.cat, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional hello after the pause' } })).status, 201); pass();
    assert.equal((await call(tokens.ann, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional reply after the pause' } })).status, 201); pass();
    // Ann herself can still send new requests (the pause is incoming only).
    assert.equal((await send('ann', 'cat', 'friends')).status, 201); pass();

    // A send racing the pause: either it is refused, or it is saved first and stays pending. Never both, never lost.
    await pause('ann', 'dating', false);
    const race = await Promise.all([send('eve', 'ann', 'friends'), pause('ann', 'friends', true), send('fay', 'ann', 'friends')]);
    const sends = [race[0], race[2]];
    assert.ok(sends.every(x => x.status === 201 || x.status === 409 && x.body.code === 'requests-unavailable'), JSON.stringify(sends.map(code))); pass();
    for (const x of sends.filter(x => x.status === 201))
      assert.equal(await sql(`SELECT status FROM connection_requests WHERE id = '${x.body.id}'`), 'Pending');
    pass();
    assert.equal((await own('ann', 'friends')).requestsPaused, true, 'after the race, Friends is paused'); pass();

    // Resume reopens requests at once.
    r = await pause('ann', 'friends', false); assert.equal(r.body.modes.find(m => m.id === 'friends').requestsPaused, false); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'mode.requests-resumed' AND actor_account_id = '${ids.ann}'`), '2'); pass();
    assert.equal((await modeOf('bob', 'ann', 'dating')).canRequest, true); pass();
    assert.equal((await send('bob', 'ann', 'dating')).status, 201); pass();

    // Web: the switch on Me > Profile, and the neutral line on the person page.
    await pause('ann', 'friends', true);
    const signIn = async (page, member) => {
      await page.goto(web + '/account/sign-in?intro=done');
      await page.fill('#username', member.email); await page.fill('#password', member.password);
      await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
    };
    const context = await edge.browser.newContext({ viewport: { width: 390, height: 844 } }), page = await context.newPage();
    try {
      await signIn(page, members.ann);
      await page.goto(web + '/me/profile');
      await page.waitForSelector('[data-mode-card=dating][data-mode-open=true] [data-pause-requests=dating]', { timeout: 20000 });
      assert.equal(await page.isChecked('[data-pause-requests=dating]'), false); pass();
      await page.check('[data-pause-requests=dating]');
      await page.waitForSelector('[data-mode-requests=dating][data-requests-paused=true]');
      assert.equal((await own('ann', 'dating')).requestsPaused, true, 'the switch saved'); pass();
      assert.equal((await own('ann', 'dating')).visible, true, 'and changed nothing else'); pass();
      assert.match(await page.locator('[data-mode-saved=dating]').innerText(), /New requests paused in Dating/); pass();
      for (const theme of ['light', 'dark']) for (const width of [390, 1280]) {
        await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `no horizontal overflow at ${width} ${theme}`); pass();
        if (output) await page.locator('[data-mode-card=dating]').screenshot({ path: `${output}/request-pause-editor-${width}-${theme}.png` });
      }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
      await page.uncheck('[data-pause-requests=dating]');
      await page.waitForSelector('[data-mode-requests=dating][data-requests-paused=false]');
      assert.equal((await own('ann', 'dating')).requestsPaused, false); pass();
      await page.check('[data-pause-requests=dating]');
      await page.waitForSelector('[data-mode-requests=dating][data-requests-paused=true]');

      const sender = await edge.browser.newContext({ viewport: { width: 390, height: 844 } }), senderPage = await sender.newPage();
      try {
        await signIn(senderPage, members.gus); // nothing between Gus and Ann yet
        await senderPage.goto(`${web}/people/${pid.ann}?mode=friends`);
        await senderPage.waitForSelector('[data-person=ready]', { timeout: 20000 });
        await senderPage.click('[data-open-connect]');
        await senderPage.waitForSelector('[data-member-dialog=connect] [role=dialog]');
        const line = senderPage.locator('[data-connect-mode=friends] [data-request-unavailable=requests]');
        assert.equal((await line.innerText()).trim(), "Requests aren't available in this mode right now."); pass();
        assert.equal(await senderPage.locator('[data-connect-mode=friends] button', { hasText: 'Send request' }).count(), 0); pass();
        for (const theme of ['light', 'dark']) for (const width of [390, 1280]) {
          await senderPage.emulateMedia({ colorScheme: theme }); await senderPage.setViewportSize({ width, height: 900 });
          assert.ok(await senderPage.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `person page fits at ${width} ${theme}`); pass();
          if (output) await senderPage.screenshot({ path: `${output}/request-pause-person-${width}-${theme}.png` });
        }
      } finally { await sender.close(); }
    } finally { await context.close(); }
    console.log(`PASS: request pause (D534), ${passed} checks (off by default, per mode, profile still shown and in Explore, neutral 409 requests-unavailable at send time from a stale client and in a race, no request or rate-limit use from refusals, blocked members still 404, pending requests answerable both ways, chats carry on, the member still sends, resume, Me > Profile switch and person page line at 390/1280 light/dark).`);
  } finally {
    await edge.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
