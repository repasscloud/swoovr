// Issue 683 (D483): Admin → Bots. An Admin creates a bot profile with no sign-in credentials (no Keycloak user; its issuer is
// one no token can carry), which shows only the bot badge and is listed only in the modes and markets the Admin chose; the
// account page's Bot section changes them. Support and members are refused. Fictional staff and members only.
// D494 (issue 735): a bot accepts a member's request at once and posts its Admin-set welcome as the first message of the new
// chat; the welcome is set on create or with Edit welcome, and cleared.
// Issue 763 (D504, D505): Admin → Bots → Profile edits a bot's details (optimistic revisions) and its one photo (screened, flagged
// in this run, approved in photo review, replaced, removed); members then see the bot layout: the grey bird beside the visible
// "Official Swoovr Bot", no human-only facts, and the bird tile without a photo, on the profile and the Explore card.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, admin, createStaff, createMember, memberToken, staffToken, elevatedRootToken, fillStaffOtp, matchReady, call, cli, sql, claims } = require('../auth/local-tokens.cjs');
const { synthetic } = require('../media/synthetic-images.cjs');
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
    // Issue 892: no instructions on the page; "Conversation flows" is a button; the bots sit under tabs; Create bot profile
    // opens a modal dialog whose market list has a search box and "Select all" per status group.
    await page.goto(admin + '/bots'); await page.locator('[data-bots-tab="all"][aria-current=page]').waitFor();
    assert.equal(await page.locator('#sidebar-home [data-nav-bots][aria-current=page]').count(), 1); pass();
    assert.equal(await page.locator('main .ui-page-head p, main p.ui-help').count(), 0, 'no explanatory text'); pass();
    assert.equal(await page.locator('[data-bot-flows-link]').getAttribute('class'), 'ui-button-ghost', 'Conversation flows is a button'); pass();
    assert.equal(await page.locator('[data-bot-create]').count(), 0, 'the create form waits for its dialog'); pass();
    await Promise.all([page.waitForURL(u => u.search.includes('new=1')), page.locator('[data-bot-create-open]').click()]);
    const form = page.locator('[data-bot-create]'); await form.waitFor();
    assert.equal(await page.locator('dialog[data-bot-create-dialog]').evaluate(d => d.matches(':modal')), true, 'a modal dialog'); pass();
    const marketCount = Number(await page.locator('[data-bot-markets]').getAttribute('data-bot-markets'));
    assert.ok(marketCount > 0, 'the local markets are listed'); pass();
    await page.locator('[data-market-filter]').fill('no market is called this');
    assert.equal(await page.locator('[data-market-none]').isVisible(), true, 'the search says nothing matches'); pass();
    assert.equal(await page.locator('[data-market-option]:visible').count(), 0); pass();
    await page.locator('[data-market-filter]').fill('');
    assert.equal(await page.locator('[data-market-option]:visible').count(), marketCount); pass();
    const firstGroup = page.locator('[data-market-group]').first();
    await firstGroup.locator('[data-market-all]').click();
    assert.equal(await firstGroup.locator('input[type=checkbox]:checked').count(), await firstGroup.locator('input[type=checkbox]').count(), 'Select all checks the group'); pass();
    await firstGroup.locator('[data-market-all]').click();
    assert.equal(await firstGroup.locator('input[type=checkbox]:checked').count(), 0, 'and clears it again'); pass();
    await form.locator('input[name=displayName]').fill('Fictional Web Guide ' + suffix);
    await form.locator('input[name=modes][value=dating]').check();
    await form.locator('input[name=markets][value="*"]').check();
    await form.locator('input[name=confirm]').check();
    if (output) await page.screenshot({ path: `${output}/bots-create-1440.png`, fullPage: true });
    await Promise.all([page.waitForLoadState('load'), form.locator('button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-result]').getAttribute('data-bot-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-bot-create-dialog]').count(), 0, 'the dialog closes once the bot is created'); pass();
    const webId = await page.locator('[data-bot-created]').getAttribute('data-bot-created');
    assert.equal(await page.locator(`tr[data-bot="${webId}"]`).getAttribute('data-bot-sign-in'), 'no'); pass();
    assert.equal(await sql(`SELECT string_agg(market_id, ',') FROM bot_markets WHERE account_id='${webId}'`), '*'); pass();
    assert.ok(await listed('dating', await sql(`SELECT public_id FROM member_profiles WHERE account_id='${webId}'`)), 'every open market includes Adelaide'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-list-1440.png`, fullPage: true });
    // The name search finds it; the "Listed nowhere" tab doesn't hold it (a mode and every open market).
    await page.goto(`${admin}/bots?q=${encodeURIComponent('Web Guide ' + suffix)}`);
    assert.equal(await page.locator('table[data-bots] tr[data-bot]').count(), 1, 'the search finds one bot'); pass();
    await page.goto(`${admin}/bots?tab=unlisted`); await page.locator('[data-bots-tab="unlisted"][aria-current=page]').waitFor();
    assert.equal(await page.locator(`tr[data-bot="${webId}"]`).count(), 0, 'listed, so not under Listed nowhere'); pass();
    await page.goto(admin + '/bots');

    // D494: Edit welcome from the list, then remove it.
    const row = page.locator(`tr[data-bot="${webId}"]`);
    assert.equal(await row.locator('[data-bot-welcome]').getAttribute('data-bot-welcome'), 'none'); pass();
    await Promise.all([page.waitForURL(u => u.search.includes('welcome=' + webId)), row.locator('[data-bot-welcome-edit]').click()]);
    const editor = page.locator(`[data-bot-welcome-form="${webId}"]`); await editor.waitFor();
    assert.equal(await editor.evaluate(d => d.tagName === 'DIALOG' && d.matches(':modal')), true, 'Welcome opens in a modal dialog'); pass();
    await editor.locator('textarea[name=welcome]').fill('Welcome to Swoovr from the fictional web guide.');
    await Promise.all([page.waitForLoadState('load'), editor.locator('[data-op="bot-welcome-save"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-result]').getAttribute('data-bot-result'), 'ok'); pass();
    assert.equal(await page.locator(`tr[data-bot="${webId}"] [data-bot-welcome]`).getAttribute('data-bot-welcome'), 'set'); pass();
    // PR 904 review: with a welcome set (so Remove is shown), the default submitter (Enter, Ctrl/Cmd+Enter) is still Save.
    assert.deepEqual(await page.locator(`[data-bot-welcome-form="${webId}"] form button[type=submit]`).evaluateAll(b => b.map(x => x.dataset.op)), ['bot-welcome-save', 'bot-welcome-clear']); pass();
    assert.equal(await page.locator(`[data-bot-welcome-form="${webId}"] textarea[name=welcome]`).inputValue(), 'Welcome to Swoovr from the fictional web guide.'); pass();
    assert.equal(await sql(`SELECT bot_welcome FROM member_profiles WHERE account_id='${webId}'`), 'Welcome to Swoovr from the fictional web guide.'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-welcome-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Bots page reflows at 390px'); pass();
    await page.setViewportSize({ width: 1440, height: 1000 });
    await Promise.all([page.waitForLoadState('load'), page.locator(`[data-bot-welcome-form="${webId}"] [data-op="bot-welcome-clear"]`).click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator(`tr[data-bot="${webId}"] [data-bot-welcome]`).getAttribute('data-bot-welcome'), 'none'); pass();
    assert.equal(await sql(`SELECT bot_welcome IS NULL FROM member_profiles WHERE account_id='${webId}'`), 't'); pass();

    // ---- Issue 763 (D504, D505): Admin → Bots → Profile: details, the one photo, and what members see. ----
    const profilePath = `/api/admin/bots/${webId}/profile`, photoPath = `/api/admin/bots/${webId}/photo`;
    const putPhoto = async (token, bytes, path = photoPath) => {
      const form = new FormData(); form.append('file', new Blob([bytes], { type: 'image/jpeg' }), 'fictional-bot.jpg');
      const response = await fetch(api + path, { method: 'PUT', body: form, headers: { 'Swoovr-Version': '2026-10-28', ...(token ? { Authorization: 'Bearer ' + token } : {}) } });
      return { status: response.status, body: await response.json().catch(() => null) };
    };
    const canvas = await browser.newPage();
    const jpeg = seed => synthetic(canvas, { kind: 'gradient', seed, width: 640, height: 640, type: 'image/jpeg' });
    assert.equal((await call(null, profilePath)).status, 401); pass();
    assert.equal((await call(vic, profilePath)).status, 403); pass();
    assert.equal((await call(supToken, profilePath, { method: 'PUT', body: { headline: 'Hi', expectedRevision: 0 } })).status, 403); pass();
    assert.equal((await putPhoto(vic, await jpeg(1))).status, 403); pass();
    assert.equal((await putPhoto(supToken, await jpeg(1))).status, 403); pass();
    assert.equal((await call(vic, photoPath, { method: 'DELETE' })).status, 403); pass();
    for (const [bad, code] of [[{ languages: ['xx'] }, 'unknown-language'], [{ capabilities: ['tell-jokes'] }, 'unknown-capability'],
      [{ headline: 'h'.repeat(81) }, 'invalid-profile'], [{ shortBio: 'Two\nlines' }, 'invalid-profile'], [{ description: 'd'.repeat(1001) }, 'invalid-profile']]) {
      const r = await call(root, profilePath, { method: 'PUT', body: { ...bad, expectedRevision: 0 } });
      assert.deepEqual([r.status, r.body.code], [400, code], JSON.stringify(bad).slice(0, 40)); pass();
    }
    assert.equal(await sql(`SELECT count(*) FROM bot_profile_details WHERE account_id='${webId}'`), '0', 'refusals store nothing'); pass();

    // Web: edit the details.
    await page.goto(`${admin}/bots?profile=${webId}`);
    const editorP = page.locator(`[data-bot-profile-form="${webId}"]`); await editorP.waitFor();
    assert.equal(await editorP.evaluate(d => d.tagName === 'DIALOG' && d.matches(':modal')), true, 'Profile opens in a modal dialog'); pass();
    assert.equal(await editorP.getAttribute('data-bot-profile-revision'), '0'); pass();
    assert.equal(await page.locator('[data-bot-photo-none]').count(), 1, 'no photo yet: the bird'); pass();
    const headline = 'Your fictional guide to Swoovr ' + suffix;
    await editorP.locator('input[name=headline]').fill(headline);
    await editorP.locator('textarea[name=shortBio]').fill('I answer questions about getting started.');
    await editorP.locator('textarea[name=description]').fill('Ask me how Explore works.\n\nI never pretend to be a person.');
    for (const l of ['en', 'fr']) await editorP.locator(`[data-bot-language=${l}]`).check();
    for (const c of ['profile-tips', 'safety-info']) await editorP.locator(`[data-bot-capability="${c}"]`).check();
    await Promise.all([page.waitForLoadState('load'), editorP.locator('[data-op="bot-profile-save"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-profile-result]').getAttribute('data-bot-profile-result'), 'ok'); pass();
    assert.equal(await page.locator(`[data-bot-profile-form="${webId}"]`).getAttribute('data-bot-profile-revision'), '1'); pass();
    assert.equal(await sql(`SELECT headline || '|' || array_to_string(languages, ',') || '|' || array_to_string(capabilities, ',') || '|' || revision FROM bot_profile_details WHERE account_id='${webId}'`),
      `${headline}|en,fr|profile-tips,safety-info|1`); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.profile-updated' AND target_id='${webId}' AND detail NOT LIKE '%fictional guide%'`), '1'); pass();
    // Optimistic concurrency: a save from a stale form loses with 409 and the page shows the latest version.
    const stale = await call(root, profilePath, { method: 'PUT', body: { headline: 'Stale', expectedRevision: 0 } });
    assert.deepEqual([stale.status, stale.body.code], [409, 'revision-conflict']); pass();
    const newer = await call(root, profilePath, { method: 'PUT', body: { headline: headline + '!', shortBio: 'I answer questions about getting started.',
      description: 'Ask me how Explore works.\n\nI never pretend to be a person.', languages: ['en', 'fr'], capabilities: ['profile-tips', 'safety-info'], expectedRevision: 1 } });
    assert.deepEqual([newer.status, newer.body.revision], [200, 2]); pass();
    await page.locator(`[data-bot-profile-form="${webId}"] input[name=headline]`).fill('From the stale form');
    await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="bot-profile-save"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-profile-result]').getAttribute('data-bot-profile-result'), 'revision-conflict'); pass();
    assert.equal(await page.locator(`[data-bot-profile-form="${webId}"] input[name=headline]`).inputValue(), headline + '!', 'the latest version is shown'); pass();
    assert.equal(await sql(`SELECT revision FROM bot_profile_details WHERE account_id='${webId}'`), '2'); pass();

    // The photo: uploaded from the form, checked like a member's (here flagged, so it waits for photo review), approved, shown.
    assert.equal((await call(supToken, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    const waitForPending = async (state, ms = 45000) => {
      for (let i = 0; i < ms / 500; i++) { const v = (await call(root, profilePath)).body; if (v.pending?.state === state) return v.pending.id; await new Promise(r => setTimeout(r, 500)); }
      throw new Error('bot photo never reached ' + state);
    };
    const approve = async mediaId => assert.equal((await call(supToken, `/api/admin/media/${mediaId}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_FALSE_POSITIVE' } })).status, 200);
    const uploadFromForm = async seed => {
      await page.goto(`${admin}/bots?profile=${webId}`); await page.locator('[data-bot-photo-form]').waitFor();
      assert.equal(await page.locator('[data-bot-photo-form] button[type=submit]').first().getAttribute('data-op'), 'bot-photo-upload', 'Upload/Replace is the default submitter'); pass();
      await page.locator('[data-bot-photo-file]').setInputFiles({ name: `fictional-bot-${seed}.jpg`, mimeType: 'image/jpeg', buffer: await jpeg(seed) });
      await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="bot-photo-upload"]').click()]); await page.waitForLoadState('networkidle');
      assert.equal(await page.locator('[data-bot-profile-result]').getAttribute('data-bot-profile-result'), 'ok'); pass();
    };
    await uploadFromForm(11);
    const firstPhoto = await waitForPending('in-review');
    const memberPhoto = async () => (await call(vic, `/api/profiles/${webPublic}?mode=dating`)).body.photo?.id ?? null;
    const webPublic = await sql(`SELECT public_id FROM member_profiles WHERE account_id='${webId}'`);
    assert.equal(await memberPhoto(), null, 'members never see a photo before it passes'); pass();
    await approve(firstPhoto);
    assert.equal(await memberPhoto(), firstPhoto, 'approved: the main photo'); pass();
    assert.equal(await sql(`SELECT count(*) FROM media_placements WHERE account_id='${webId}' AND media_id='${firstPhoto}' AND is_main`), '4', 'main in every mode'); pass();
    await page.goto(`${admin}/bots?profile=${webId}`); await page.locator('[data-bot-photo-preview]').waitFor();
    assert.ok(await page.locator('[data-bot-photo-preview]').evaluate(img => img.complete && img.naturalWidth > 0), 'the preview loads through the admin media proxy'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-profile-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'the profile editor reflows at 390px'); pass();
    if (output) await page.screenshot({ path: `${output}/bots-profile-390.png`, fullPage: true });
    await page.setViewportSize({ width: 1440, height: 1000 });
    // Replace: the old photo shows until the new one is approved; then exactly one is left.
    await uploadFromForm(12);
    const secondPhoto = await waitForPending('in-review');
    assert.equal(await memberPhoto(), firstPhoto, 'the old photo shows while the new one is checked'); pass();
    await approve(secondPhoto);
    assert.equal(await memberPhoto(), secondPhoto); pass();
    assert.equal(await sql(`SELECT count(*) FROM media_items WHERE account_id='${webId}' AND removed_at IS NULL AND status <> 'Removed'`), '1', 'one photo after replacing'); pass();
    assert.equal(await sql(`SELECT status FROM media_items WHERE id='${firstPhoto}'`), 'Removed'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.photo-set' AND target_id='${webId}'`), '2'); pass();

    // What members see: the bot layout, the bird beside the visible "Official Swoovr Bot", and none of the human-only facts.
    const seen = (await call(vic, `/api/profiles/${webPublic}?mode=dating`)).body;
    assert.deepEqual([seen.bot.headline, seen.bot.languages, seen.bot.capabilities], [headline + '!', ['en', 'fr'], ['profile-tips', 'safety-info']]); pass();
    assert.deepEqual([seen.age, seen.gender, seen.pronouns, seen.distance, seen.online, seen.travel, seen.badges.map(b => b.badge)], [null, null, null, null, false, null, ['bot']]); pass();
    assert.ok(seen.modes.every(m => m.orientation === null && m.details === null && m.sharedInterests === null), 'no human-only mode facts'); pass();
    const memberPage = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
    await memberPage.goto(web + '/account/sign-in?intro=done');
    await memberPage.fill('#username', viewer.email); await memberPage.fill('#password', viewer.password);
    await Promise.all([memberPage.waitForURL(u => u.href.startsWith(web) && !u.href.includes('/realms/'), { timeout: 30000 }), memberPage.click('#kc-login')]);
    const person = async () => { await memberPage.goto(`${web}/people/${webPublic}?mode=dating`); await memberPage.locator('[data-person=ready]').waitFor({ timeout: 20000 }); };
    await person();
    assert.equal(await memberPage.locator('[data-person-kind]').getAttribute('data-person-kind'), 'bot'); pass();
    const official = memberPage.locator('[data-bot-official]');
    assert.equal((await official.innerText()).trim(), 'Official Swoovr Bot', 'visible text'); pass();
    assert.equal(await official.locator('svg[data-badge=bot]').getAttribute('aria-hidden'), 'true', 'the bird is decorative beside the text'); pass();
    assert.equal(await official.locator('svg[data-badge=bot]').getAttribute('aria-label'), null, 'so it is announced once'); pass();
    assert.ok(await official.evaluate(b => { const bird = b.querySelector('svg').getBoundingClientRect(), text = b.querySelector('[data-bot-official-text]').getBoundingClientRect();
      return Math.abs((bird.top + bird.bottom) / 2 - (text.top + text.bottom) / 2) < 8 && text.left - bird.right >= 0 && text.left - bird.right < 16; }), 'the bird sits immediately beside the text'); pass();
    assert.equal(await memberPage.locator('[data-open-badges]').count(), 1, 'one badge control, no duplicate badge'); pass();
    assert.equal(await memberPage.locator('[data-person-head] .person-badges').count(), 0, 'no separate badge button'); pass();
    assert.equal(await memberPage.locator('[data-bot-headline]').innerText(), headline + '!'); pass();
    assert.match(await memberPage.locator('[data-bot-description]').innerText(), /Ask me how Explore works\.\n+I never pretend to be a person\./); pass();
    assert.equal(await memberPage.locator('[data-bot-languages] dd').innerText(), 'English, French'); pass();
    assert.deepEqual(await memberPage.locator('[data-bot-capabilities] .chip').allInnerTexts(), ['Profile tips', 'Safety information']); pass();
    assert.equal(await memberPage.locator('[data-person-age], [data-person-distance], [data-person-online], [data-person-basics], [data-person-facts], [data-person-looking-for], [data-person-more], [data-person-updated]').count(), 0,
      'no age, distance, online status, key facts, looking-for, detail cards or update date'); pass();
    assert.equal(await memberPage.locator('[data-person-photo="main"]').count(), 1, 'the approved photo'); pass();
    if (output) await memberPage.screenshot({ path: `${output}/bot-profile-photo-1440.png`, fullPage: true });
    await official.click(); await memberPage.locator('[data-badges-held] [data-badge-row=bot]').waitFor();
    assert.match(await memberPage.locator('[data-badges-held] [data-badge-row=bot]').innerText(), /Official Swoovr Bot/); pass();
    await memberPage.keyboard.press('Escape');

    // Remove: no photo, and members see the grey bird on the profile and the Explore card.
    await page.goto(`${admin}/bots?profile=${webId}`); await page.locator('[data-op="bot-photo-remove"]').waitFor();
    await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="bot-photo-remove"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-bot-photo]').getAttribute('data-bot-photo'), 'none'); pass();
    assert.equal(await memberPhoto(), null); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.photo-removed' AND target_id='${webId}'`), '1'); pass();
    await person();
    assert.equal(await memberPage.locator('[data-person-bot-tile] [data-bot-avatar] svg[data-badge=bot]').count(), 1, 'the grey-bird tile'); pass();
    if (output) await memberPage.screenshot({ path: `${output}/bot-profile-bird-1440.png`, fullPage: true });
    await memberPage.setViewportSize({ width: 390, height: 844 }); await person();
    assert.ok(await memberPage.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'the bot profile reflows at 390px'); pass();
    if (output) await memberPage.screenshot({ path: `${output}/bot-profile-bird-390.png`, fullPage: true });
    await memberPage.goto(`${web}/explore`); await memberPage.locator('[data-explore-state=ready]').waitFor({ timeout: 20000 });
    assert.equal(await memberPage.locator(`.member-card:has(a[href^="/people/${webPublic}"])`).getAttribute('data-tile'), 'bot', 'the Explore card shows the bird'); pass();
    assert.equal(await memberPage.locator(`.member-card:has(a[href^="/people/${webPublic}"]) [data-badge=bot]`).first().getAttribute('aria-label'), null); pass();
    assert.equal(await memberPage.locator(`.member-card:has(a[href^="/people/${webPublic}"]) .mc-badges`).getAttribute('aria-label'), 'Badges: Official Swoovr Bot'); pass();
    await memberPage.context().close(); await canvas.close();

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
    // D513 (Q215 A): marking warns that the scripted responder will answer for the account.
    assert.match(await page.locator('dialog#bot-classify [data-bot-mark-warning]').innerText(), /Scripted replies[\s\S]*still uses this account/); pass();
    await Promise.all([page.waitForLoadState('load'), page.locator('dialog#bot-classify button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-result]').innerText(), 'Marked as an official bot.'); pass();
    assert.equal(await page.locator('[data-bot-sign-in]').getAttribute('data-bot-sign-in'), 'yes'); pass();
    await page.click('[data-bot-switch]'); await page.locator('dialog#bot-classify').waitFor();
    assert.equal(await page.locator('dialog#bot-classify [data-bot-mark-warning]').count(), 0, 'no warning when unmarking'); pass();
    await Promise.all([page.waitForLoadState('load'), page.locator('dialog#bot-classify button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-result]').innerText(), 'No longer an official bot.'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action IN ('bot.classified','bot.declassified') AND target_id='${memberId}'`), '2'); pass();

    // Support sees the section's role note, no Bots page link and no controls.
    const supPage = await signIn(sup);
    await supPage.goto(`${admin}/accounts/${webId}/verification`); await supPage.locator('[data-bot-section]').waitFor();
    assert.equal(await supPage.locator('[data-bot-section] [data-role-note]').count(), 1); pass();
    assert.equal(await supPage.locator('[data-bot-switch], [data-op="bot-modes"]').count(), 0); pass();
    assert.equal(await supPage.locator('[data-nav-bots]').count(), 0); pass();
    console.log(`PASS: admin bots (issue 683, D483; issue 735, D494; issue 763, D504, D505), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
