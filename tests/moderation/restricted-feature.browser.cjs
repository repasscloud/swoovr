// D495 (#197, follows D325 and D445): a restricted member is told which feature is paused and until when. Every
// "403 restricted" names the paused feature (limit) and the end date (until, the same as GET /api/me's restrictedUntil);
// the web says it in the account notice's words with a link to Notices (a sent request, a chat message, a profile photo
// upload); and the restriction notice shows site-wide in the banner slot, above any site banner, never dismissible.
// Owned stack; fictional adults only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, api, createMember, createStaff, memberToken, staffToken, rootAdminToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
// A long date in the web's words, from the API's ISO date-time (UTC, as the client formats it).
const longDate = iso => { const d = new Date(iso); return `${d.getUTCDate()} ${d.toLocaleString('en-AU', { month: 'long', timeZone: 'UTC' })} ${d.getUTCFullYear()}`; };

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  let st, bannerId;
  try {
    const names = ['res', 'pal', 'new'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('rfeat-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tk = {}, id = {}, pid = {};
    for (const n of names) {
      tk[n] = await memberToken(browser, members[n]);
      const saved = await call(tk[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Rfeat ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n); pid[n] = saved.body.publicId;
      id[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk[n]).sub}'`);
      await call(tk[n], '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tk[n]);
    }
    // Connected and chatting before the restriction (a restriction keeps existing connections).
    const ask = await call(tk.res, '/api/requests', { method: 'POST', body: { to: pid.pal, mode: 'friends' } });
    assert.equal((await call(tk.pal, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
    const chat = (await call(tk.res, '/api/conversations', { method: 'POST', body: { to: pid.pal, mode: 'friends' } })).body.id;
    assert.ok(chat);

    // An admin restricts: no new requests, no messages, no photo uploads, for 10 days.
    const root = await rootAdminToken(browser);
    const adm = await createStaff('rfeat-adm');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    st = await staffToken(browser, adm); await call(st, '/api/session');
    const restrict = await call(st, `/api/admin/accounts/${id.res}/sanctions`, { method: 'POST',
      body: { action: 'restrict', reason: 'Fictional restriction for the paused-feature wording.', days: 10, hideFromDiscovery: false, noNewRequests: true, noMessages: true, noPhotoUploads: true } });
    assert.equal(restrict.status, 200);
    const me = (await call(tk.res, '/api/me')).body;
    assert.equal(me.accountState, 'restricted'); assert.deepEqual(me.restrictionLimits, ['requests', 'messages', 'photos']);
    assert.ok(me.restrictedUntil); pass();
    const until = me.restrictedUntil, date = longDate(until);

    // API: each family names the paused feature and the same end date; code and title unchanged.
    const sameUntil = r => assert.equal(new Date(r.body.until).getTime(), new Date(until).getTime(), 'until is restrictedUntil');
    let r = await call(tk.res, '/api/requests', { method: 'POST', body: { to: pid.new, mode: 'friends' } });
    assert.deepEqual([...code(r), r.body.limit, r.body.title], [403, 'restricted', 'requests', "You can't send new requests right now."]); sameUntil(r); pass();
    r = await call(tk.res, '/api/conversations', { method: 'POST', body: { to: pid.pal, mode: 'friends' } });
    assert.deepEqual([...code(r), r.body.limit], [403, 'restricted', 'messages']); sameUntil(r); pass();
    r = await call(tk.res, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional hello' } });
    assert.deepEqual([...code(r), r.body.limit, r.body.title], [403, 'restricted', 'messages', "You can't send messages right now."]); sameUntil(r); pass();
    const upload = async path => {
      const form = new FormData(); form.append('file', new Blob([new Uint8Array(64)], { type: 'image/png' }), 'fictional.png');
      const response = await fetch(api + path, { method: 'POST', headers: { 'Swoovr-Version': '2026-10-28', Authorization: 'Bearer ' + tk.res }, body: form });
      return { status: response.status, body: await response.json() };
    };
    r = await upload(`/api/conversations/${chat}/photos`);
    assert.deepEqual([...code(r), r.body.limit], [403, 'restricted', 'messages']); sameUntil(r); pass(); // messages are checked first
    r = await upload('/api/me/photos');
    assert.deepEqual([...code(r), r.body.limit, r.body.title], [403, 'restricted', 'photos', "You can't add photos right now."]); sameUntil(r); pass();

    // Site banner on as well: the restriction notice comes first, the site banner below it (DEFAULT under D495).
    // One app banner can be on at a time: use one that's already on, or switch one on for this run (and off afterwards).
    const existing = (await call(st, '/api/admin/site-banners')).body.find(b => b.inApp && b.enabled && b.state === 'live');
    if (!existing) {
      const created = await call(st, '/api/admin/site-banners', { method: 'POST', body: { text: 'Fictional maintenance tonight.', tone: 'info', inApp: true, onWebsite: false, startsAt: null, endsAt: null } });
      assert.equal(created.status, 200); bannerId = created.body.id;
      assert.equal((await call(st, `/api/admin/site-banners/${bannerId}/enable`, { method: 'POST' })).status, 200);
    }

    // Web, signed in as the restricted member.
    const context = await browser.newContext({ viewport: { width: 390, height: 844 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.res.email); await page.fill('#password', members.res.password);
    await Promise.all([page.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);
    await page.goto(web + '/explore');
    const banner = page.locator('[data-restriction-banner]');
    await banner.waitFor({ timeout: 20000 });
    assert.equal(await banner.getAttribute('data-restriction-banner'), 'requests,messages,photos'); pass();
    const bannerText = (await banner.innerText()).replace(/\s+/g, ' ').trim();
    assert.equal(bannerText, `Your account is restricted until ${date}: sending new requests, sending messages and adding photos are paused. Everything else works as usual. You can appeal within 30 days. Read the notice`); pass();
    assert.equal(await banner.locator('a').getAttribute('href'), '/me/notices'); pass();
    assert.equal(await banner.locator('button').count(), 0, 'not dismissible'); pass();
    // Both in the slot, the restriction first (the site banner can take a moment: its source caches briefly).
    await page.waitForFunction(() => document.querySelector('[data-site-banner]'), null, { timeout: 30000 }).catch(async () => { await page.reload(); await page.waitForSelector('[data-site-banner]', { timeout: 30000 }); });
    await banner.waitFor({ timeout: 20000 });
    assert.ok(await page.evaluate(() => { const a = document.querySelector('[data-restriction-banner]'), b = document.querySelector('[data-site-banner]');
      return !!a && !!b && (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0; }), 'restriction notice above the site banner'); pass();
    if (output) await page.screenshot({ path: output + '/restricted-banner-390.png' });

    // A request: the paused feature and the date, with the Notices link (not "That request couldn't be sent.").
    await page.goto(`${web}/people/${pid.new}?mode=friends`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
    await page.click('[data-open-connect]');
    await page.click('[data-connect-mode=friends] button:has-text("Send request")');
    const connect = page.locator('[data-connect-status=restricted]');
    await connect.waitFor({ timeout: 20000 });
    assert.equal((await connect.innerText()).replace(/\s+/g, ' ').trim(), `Sending new requests is paused until ${date}. Read the notice`); pass();
    assert.equal(await connect.locator('[data-restricted-notice-link]').getAttribute('href'), '/me/notices'); pass();
    if (output) await page.screenshot({ path: output + '/restricted-request-390.png' });

    // A chat message.
    await page.goto(`${web}/chats/${chat}`); await page.waitForSelector('[data-conversation=ready]', { timeout: 20000 });
    await page.fill('[data-message-input]', 'Fictional hello');
    await page.click('[data-send]');
    const chatStatus = page.locator('[data-chat-status=restricted]');
    await chatStatus.waitFor({ timeout: 20000 });
    assert.equal((await chatStatus.innerText()).replace(/\s+/g, ' ').trim(), `Sending messages is paused until ${date}. Read the notice`); pass();
    assert.equal(await chatStatus.locator('[data-restricted-notice-link]').getAttribute('href'), '/me/notices'); pass();
    if (output) await page.screenshot({ path: output + '/restricted-chat-390.png' });

    // A profile photo upload.
    await page.goto(web + '/me/photos'); await page.waitForSelector('[data-photo-input]:not([disabled])', { state: 'attached', timeout: 20000 });
    await page.setInputFiles('[data-photo-input]', { name: 'fictional.png', mimeType: 'image/png', buffer: Buffer.alloc(64) });
    const photoStatus = page.locator('[data-photo-status=restricted]');
    await photoStatus.waitFor({ timeout: 20000 });
    assert.equal((await photoStatus.innerText()).replace(/\s+/g, ' ').trim(), `Adding photos is paused until ${date}. Read the notice`); pass();
    await photoStatus.locator('[data-restricted-notice-link]').click();
    await page.waitForURL(url => url.pathname === '/me/notices');
    await page.waitForSelector('[data-notice-kind=restriction]', { timeout: 20000 }); pass(); // the link opens the notice

    // PR 752 review: lifted while the page is open, the banner goes without a reload (the 30-second refresh, plus slack).
    await page.goto(web + '/explore');
    await banner.waitFor({ timeout: 20000 });
    const loadedAt = await page.evaluate(() => performance.timeOrigin);
    const live = (await call(st, `/api/admin/accounts/${id.res}/summary`)).body.sanctions.find(s => s.kind === 'restriction' && s.live);
    assert.equal((await call(st, `/api/admin/sanctions/${live.id}/lift`, { method: 'POST', body: { reason: 'Fictional: resolved.' } })).status, 200);
    assert.equal((await call(tk.res, '/api/me')).body.accountState, 'active'); pass();
    await banner.waitFor({ state: 'detached', timeout: 40000 }); pass();
    assert.equal(await page.evaluate(() => performance.timeOrigin), loadedAt, 'no reload'); pass();
    await page.waitForSelector('[data-site-banner]'); pass(); // the site banner stays
    await context.close();

    // A member who isn't restricted sees no restriction banner.
    const other = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const otherPage = await other.newPage();
    await otherPage.goto(web + '/account/sign-in?intro=done');
    await otherPage.fill('#username', members.pal.email); await otherPage.fill('#password', members.pal.password);
    await Promise.all([otherPage.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), otherPage.click('#kc-login')]);
    await otherPage.goto(web + '/explore'); await otherPage.waitForSelector('[data-tab=Explore]');
    await otherPage.waitForTimeout(3000); // the island has loaded /api/me by now
    assert.equal(await otherPage.locator('[data-restriction-banner]').count(), 0); pass();
    await other.close();
    console.log(`PASS: restricted feature wording and banner (D495), ${passed} checks.`);
  } finally {
    if (st && bannerId) await call(st, `/api/admin/site-banners/${bannerId}/disable`, { method: 'POST' }).catch(() => {});
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
