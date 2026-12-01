// Issue 683 (D483): Admin → Bots. An Admin creates a bot profile with no sign-in credentials (no Keycloak user; its issuer is
// one no token can carry), which shows only the bot badge and is listed only in the modes and markets the Admin chose; the
// account page's Bot section changes them. Support and members are refused. Fictional staff and members only.
// D494 (issue 735): a bot accepts a member's request at once and posts its Admin-set welcome as the first message of the new
// chat; the welcome is set on create or with Edit welcome, and cleared.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createStaff, createMember, memberToken, staffToken, elevatedRootToken, fillStaffOtp, matchReady, call, cli, sql, claims } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const root = await elevatedRootToken(browser);
    const adm = await createStaff('bots-adm'), sup = await createStaff('bots-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const viewer = await createMember('bots-vic');
    await cli('beta', 'add', viewer.email);
    const vic = await memberToken(browser, viewer);
    assert.equal((await call(vic, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Bots Vic', homeCityId: 2078025 } })).status, 200); // Adelaide (D125)
    await matchReady(vic);
    for (const mode of ['dating', 'friends']) await call(vic, `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
    const listed = async (mode, publicId) => (await call(vic, '/api/explore?mode=' + mode)).body.people.some(p => p.id === publicId);
    const suffix = Date.now().toString(36);

    // Members, anonymous callers and Support are refused; only an Admin lists or creates bots.
    const body = { displayName: 'Fictional Guide ' + suffix, modes: ['dating'], markets: ['adelaide'] };
    for (const [method, path] of [['GET', '/api/admin/bots'], ['POST', '/api/admin/bots']]) {
      const options = method === 'GET' ? { method } : { method, body };
      assert.equal((await call(vic, path, options)).status, 403, path); pass();
      assert.equal((await call(null, path, options)).status, 401, path); pass();
    }
    const supToken = await staffToken(browser, sup);
    assert.equal((await call(supToken, '/api/admin/bots', { method: 'POST', body })).status, 403); pass();
    for (const [bad, code] of [[{ ...body, displayName: '   ' }, 'invalid-profile'], [{ ...body, displayName: 'x'.repeat(41) }, 'invalid-profile'],
      [{ ...body, modes: ['travel'] }, 'unknown-mode'], [{ ...body, markets: ['atlantis'] }, 'unknown-market'],
      [{ ...body, welcome: 'x'.repeat(1001) }, 'invalid-message'], [{ ...body, welcome: 'Hi\u0007' }, 'invalid-message']]) {
      const r = await call(root, '/api/admin/bots', { method: 'POST', body: bad });
      assert.deepEqual([r.status, r.body.code], [400, code], JSON.stringify(bad).slice(0, 60)); pass();
    }

    // Create bot profile (API): an account that can never sign in, the bot flag, listed only where chosen.
    const welcome = 'Hi! I am the fictional Swoovr guide ' + suffix + '.\nAsk me anything.';
    const created = await call(root, '/api/admin/bots', { method: 'POST', body: { ...body, modes: ['dating', 'dating'], welcome: `  ${welcome}  ` } });
    assert.equal(created.status, 201); pass();
    assert.deepEqual([created.body.signIn, created.body.modes, created.body.markets, created.body.welcome], [false, ['dating'], ['adelaide'], welcome]); pass();
    const id = created.body.id;
    assert.equal(await sql(`SELECT issuer || '|' || (email IS NULL) || '|' || realm FROM accounts WHERE id='${id}'`), 'urn:swoovr:bot-profile|true|Members'); pass();
    assert.equal(await sql(`SELECT subject ~ '^[0-9a-f-]{36}$' FROM accounts WHERE id='${id}'`), 'f', 'the subject is not a Keycloak user id'); pass();
    assert.equal(await sql(`SELECT bot FROM member_profiles WHERE account_id='${id}'`), 't'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.created' AND target_id='${id}' AND detail='without-sign-in'`), '1'); pass();
    assert.equal(await sql(`SELECT count(*) FROM policy_acceptances WHERE account_id='${id}'`), '0'); pass(); // no person agreed to anything
    const publicId = await sql(`SELECT public_id FROM member_profiles WHERE account_id='${id}'`);
    assert.ok(await listed('dating', publicId), 'listed in its authorised mode and market'); pass();
    assert.ok(!(await listed('friends', publicId)), 'not in other modes'); pass();
    const profile = await call(vic, `/api/profiles/${publicId}`);
    assert.deepEqual([profile.status, profile.body.badges.map(b => b.badge), profile.body.modes.map(m => m.id)], [200, ['bot'], ['dating']]); pass();
    assert.ok((await call(root, '/api/admin/bots')).body.some(b => b.id === id && b.signIn === false)); pass();
    assert.deepEqual((await call(root, `/api/admin/accounts/${id}/bot`)).body, { bot: true, signIn: false, modes: ['dating'], markets: ['adelaide'] }); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.welcome-set' AND target_id='${id}' AND detail IS NULL`), '1'); pass();

    // D494: the member's request is accepted at once, and the welcome is the first message of the new chat, from the bot.
    const vicId = await sql(`SELECT id FROM accounts WHERE subject='${claims(vic).sub}'`);
    const asked = await call(vic, '/api/requests', { method: 'POST', body: { to: publicId, mode: 'dating' } });
    assert.deepEqual([asked.status, asked.body.status, asked.body.direction], [201, 'accepted', 'sent']); pass();
    assert.equal((await call(vic, '/api/connections')).body.items.filter(r => r.person.id === publicId && r.status === 'accepted').length, 1); pass();
    const chat = (await call(vic, '/api/conversations')).body.find(c => c.person.id === publicId);
    // D508: the welcome is followed by the main-menu card (the Dating starter flow), so two unread messages.
    assert.ok(chat && chat.canSend && chat.unread === 2 && chat.modeId === 'dating', 'an unread chat with the bot in Dating'); pass();
    const thread = (await call(vic, `/api/conversations/${chat.id}/messages`)).body.items.reverse(); // the API pages newest first
    assert.deepEqual(thread.map(m => [m.kind, m.mine]), [['text', false], ['botCard', false]]); pass();
    assert.equal(thread[0].text, welcome); pass();
    assert.ok(thread[1].botCard && thread[1].botCard.open && thread[1].botCard.options.length === 5, 'the menu card, open, with four topics and something else'); pass();
    assert.equal(await sql(`SELECT count(*) FROM messages WHERE conversation_id='${chat.id}' AND sender_account_id='${id}'`), '2'); pass();
    assert.equal(await sql(`SELECT string_agg(kind, ',' ORDER BY kind) FROM notifications WHERE account_id='${vicId}' AND actor_account_id='${id}'`), 'Connection,Message'); pass();
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE account_id='${id}'`), '0', 'the bot is never told'); pass();
    const reply = await call(vic, `/api/conversations/${chat.id}/messages`, { method: 'POST', body: { text: 'Hello, fictional guide.' } });
    assert.equal(reply.status, 201, 'the member can reply'); pass();

    // D494: set, refuse and clear the welcome (Admin only, recent sign-in, audited without the text).
    const welcomePath = `/api/admin/accounts/${id}/bot-welcome`;
    assert.equal((await call(supToken, welcomePath, { method: 'PUT', body: { welcome: 'Hi' } })).status, 403); pass();
    assert.equal((await call(vic, welcomePath, { method: 'PUT', body: { welcome: 'Hi' } })).status, 403); pass();
    const tooLong = await call(root, welcomePath, { method: 'PUT', body: { welcome: 'x'.repeat(1001) } });
    assert.deepEqual([tooLong.status, tooLong.body.code], [400, 'invalid-message']); pass();
    assert.deepEqual((await call(root, welcomePath, { method: 'PUT', body: { welcome: 'x'.repeat(1000) } })).body, { welcome: 'x'.repeat(1000) }); pass();
    assert.deepEqual((await call(root, welcomePath, { method: 'PUT', body: { welcome: '   ' } })).body, { welcome: null }); pass();
    assert.equal(await sql(`SELECT bot_welcome IS NULL FROM member_profiles WHERE account_id='${id}'`), 't'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.welcome-cleared' AND target_id='${id}' AND detail IS NULL`), '1'); pass();
    assert.equal((await call(root, `/api/admin/accounts/${vicId}/bot-welcome`, { method: 'PUT', body: { welcome: 'Hi' } })).body.code, 'not-a-bot'); pass();
    assert.equal(await sql(`SELECT count(*) FROM messages WHERE conversation_id='${chat.id}' AND sender_account_id='${id}' AND body LIKE '%guide ${suffix}.%'`), '1',
      'a changed welcome never rewrites one already sent'); pass();

    // A bot profile without sign-in stays a bot; its own mode setting follows the Admin's authorisation.
    const unmark = await call(root, `/api/admin/accounts/${id}/bot`, { method: 'PUT', body: { bot: false } });
    assert.deepEqual([unmark.status, unmark.body.code], [409, 'bot-profile-without-sign-in']); pass();
    assert.equal((await call(root, `/api/admin/accounts/${id}/bot-modes`, { method: 'PUT', body: { modes: ['friends'] } })).status, 200); pass();
    assert.ok(await listed('friends', publicId) && !(await listed('dating', publicId)), 'moved to friends only'); pass();
    assert.equal((await call(root, `/api/admin/accounts/${id}/bot-markets`, { method: 'PUT', body: { markets: [] } })).status, 200); pass();
    assert.ok(!(await listed('friends', publicId)), 'no market, listed nowhere'); pass();
    assert.equal((await call(supToken, `/api/admin/accounts/${id}/bot-modes`, { method: 'PUT', body: { modes: ['dating'] } })).status, 403); pass();

    const signIn = async staff => {
      const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', staff.email); await page.fill('#password', staff.password); await page.click('#kc-login');
      await fillStaffOtp(page, staff); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return page;
    };

    // Admin → Bots (web): create a bot profile from the form, then change it on the account page.
    const page = await signIn(adm);
    await page.goto(admin + '/bots'); await page.locator('[data-bot-create]').waitFor();
    assert.equal(await page.locator('#sidebar-home [data-nav-bots][aria-current=page]').count(), 1); pass();
    const form = page.locator('[data-bot-create]');
    await form.locator('input[name=displayName]').fill('Fictional Web Guide ' + suffix);
    await form.locator('input[name=modes][value=dating]').check();
    await form.locator('input[name=markets][value="*"]').check();
    await form.locator('input[name=confirm]').check();
    if (output) await page.screenshot({ path: `${output}/bots-create-1440.png`, fullPage: true });
    await Promise.all([page.waitForLoadState('load'), form.locator('button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-result]').getAttribute('data-bot-result'), 'ok'); pass();
    const webId = await page.locator('[data-bot-created]').getAttribute('data-bot-created');
    assert.equal(await page.locator(`tr[data-bot="${webId}"]`).getAttribute('data-bot-sign-in'), 'no'); pass();
    assert.equal(await sql(`SELECT string_agg(market_id, ',') FROM bot_markets WHERE account_id='${webId}'`), '*'); pass();
    assert.ok(await listed('dating', await sql(`SELECT public_id FROM member_profiles WHERE account_id='${webId}'`)), 'every open market includes Adelaide'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-list-1440.png`, fullPage: true });

    // D494: Edit welcome from the list, then remove it.
    const row = page.locator(`tr[data-bot="${webId}"]`);
    assert.equal(await row.locator('[data-bot-welcome]').getAttribute('data-bot-welcome'), 'none'); pass();
    await Promise.all([page.waitForURL(u => u.search.includes('welcome=' + webId)), row.locator('[data-bot-welcome-edit]').click()]);
    const editor = page.locator(`[data-bot-welcome-form="${webId}"]`); await editor.waitFor();
    await editor.locator('textarea[name=welcome]').fill('Welcome to Swoovr from the fictional web guide.');
    await Promise.all([page.waitForLoadState('load'), editor.locator('[data-op="bot-welcome-save"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-result]').getAttribute('data-bot-result'), 'ok'); pass();
    assert.equal(await page.locator(`tr[data-bot="${webId}"] [data-bot-welcome]`).getAttribute('data-bot-welcome'), 'set'); pass();
    assert.equal(await page.locator(`[data-bot-welcome-form="${webId}"] textarea[name=welcome]`).inputValue(), 'Welcome to Swoovr from the fictional web guide.'); pass();
    assert.equal(await sql(`SELECT bot_welcome FROM member_profiles WHERE account_id='${webId}'`), 'Welcome to Swoovr from the fictional web guide.'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-welcome-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Bots page reflows at 390px'); pass();
    await page.setViewportSize({ width: 1440, height: 1000 });
    await Promise.all([page.waitForLoadState('load'), page.locator(`[data-bot-welcome-form="${webId}"] [data-op="bot-welcome-clear"]`).click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator(`tr[data-bot="${webId}"] [data-bot-welcome]`).getAttribute('data-bot-welcome'), 'none'); pass();
    assert.equal(await sql(`SELECT bot_welcome IS NULL FROM member_profiles WHERE account_id='${webId}'`), 't'); pass();

    await page.goto(`${admin}/accounts/${webId}/verification`); await page.locator('[data-bot-section]').waitFor();
    assert.equal(await page.locator('[data-bot-section]').getAttribute('data-bot-section'), 'on'); pass();
    assert.equal(await page.locator('[data-bot-sign-in]').getAttribute('data-bot-sign-in'), 'no'); pass();
    assert.equal(await page.locator('[data-bot-switch]').isDisabled(), true, 'a bot profile without sign-in stays a bot'); pass();
    await page.locator('[data-bot-mode=friends]').check();
    await Promise.all([page.waitForLoadState('load'), page.click('[data-op="bot-modes"]')]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-result]').innerText(), 'Bot modes saved.'); pass();
    assert.equal(await page.locator('[data-bot-modes]').getAttribute('data-bot-modes'), 'dating,friends'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-account-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Bot section reflows at 390px'); pass();

    // Mark and unmark an ordinary member account from its Bot section (it keeps its sign-in).
    await page.setViewportSize({ width: 1440, height: 1000 });
    const memberId = await sql(`SELECT id FROM accounts WHERE subject='${claims(vic).sub}'`);
    await page.goto(`${admin}/accounts/${memberId}/verification`); await page.locator('[data-bot-section]').waitFor();
    assert.equal(await page.locator('[data-bot-section]').getAttribute('data-bot-section'), 'off'); pass();
    await page.click('[data-bot-switch]'); await page.locator('dialog#bot-classify').waitFor();
    await Promise.all([page.waitForLoadState('load'), page.locator('dialog#bot-classify button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-result]').innerText(), 'Marked as an official bot.'); pass();
    assert.equal(await page.locator('[data-bot-sign-in]').getAttribute('data-bot-sign-in'), 'yes'); pass();
    await page.click('[data-bot-switch]'); await page.locator('dialog#bot-classify').waitFor();
    await Promise.all([page.waitForLoadState('load'), page.locator('dialog#bot-classify button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-result]').innerText(), 'No longer an official bot.'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action IN ('bot.classified','bot.declassified') AND target_id='${memberId}'`), '2'); pass();

    // Support sees the section's role note, no Bots page link and no controls.
    const supPage = await signIn(sup);
    await supPage.goto(`${admin}/accounts/${webId}/verification`); await supPage.locator('[data-bot-section]').waitFor();
    assert.equal(await supPage.locator('[data-bot-section] [data-role-note]').count(), 1); pass();
    assert.equal(await supPage.locator('[data-bot-switch], [data-op="bot-modes"]').count(), 0); pass();
    assert.equal(await supPage.locator('[data-nav-bots]').count(), 0); pass();
    console.log(`PASS: admin bots (issue 683, D483; issue 735, D494), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
