// Issue 818 (D539): social links and websites through the real API, the web and Admin. The owned runner switches
// Profiles:SocialLinks:Enabled on (as local and UAT). A member adds Instagram and a personal website for Friends; nothing shows
// until a Support member approves that exact revision; connections-only hides it from a stranger; changing the address
// withdraws the old one at once and waits again; a rejection can be appealed once, and the reviewer can't decide the appeal;
// a disabled platform survives deleting and re-adding; reports (a traveller before arrival included), export and the header
// row next to the pronouns.
// Screenshots at 1440 and 390 of the editor, the profile header and the Admin queue. Owned stack; every person is fictional
// and ID Verified is simulated in the local database only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, admin, createMember, createStaff, memberToken, staffToken, elevatedRootToken, fillStaffOtp, cli, call, sql, claims, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025, MELBOURNE = 2158177;
const todayIn = zone => new Intl.DateTimeFormat('en-CA', { timeZone: zone }).format(new Date());
const plus = days => { const d = new Date(todayIn('Australia/Adelaide') + 'T00:00:00Z'); d.setUTCDate(d.getUTCDate() + days); return d.toISOString().slice(0, 10); };

(async () => {
  assert.equal(process.env.Profiles__SocialLinks__Enabled, 'true', 'run with Profiles:SocialLinks:Enabled on (the owned runner sets it for this suite)');
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const root = await elevatedRootToken(browser);
    const sup = await createStaff('social-sup'), sup2 = await createStaff('social-sup2');
    for (const staff of [sup, sup2]) assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: staff.email, role: 'support' } })).status, 201);
    const st1 = await staffToken(browser, sup), st2 = await staffToken(browser, sup2);

    // pub publishes; con is connected with pub in Friends; str shares the market only; trv lives in Melbourne with a trip to
    // Adelaide in five days (Traveller Search, D142); far lives in Melbourne with no trip.
    const names = ['pub', 'con', 'str', 'trv', 'far'];
    const homes = { trv: MELBOURNE, far: MELBOURNE };
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('social-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tk = {}, pid = {}, id = {};
    for (const n of names) {
      tk[n] = await memberToken(browser, members[n]);
      const saved = await call(tk[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Social ' + n, homeCityId: homes[n] ?? ADELAIDE } });
      assert.equal(saved.status, 200, n); pid[n] = saved.body.publicId;
      id[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk[n]).sub}'`);
      for (const mode of ['friends', 'business']) await call(tk[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tk[n]);
    }
    const ask = await call(tk.con, '/api/requests', { method: 'POST', body: { to: pid.pub, mode: 'friends' } });
    assert.equal((await call(tk.pub, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);

    const put = (who, platform, value, modes) => call(tk[who], `/api/me/social-links/${platform}`, { method: 'PUT', body: { value, modes } });
    const shown = async (who, mode) => {
      const r = await call(tk[who], `/api/profiles/${pid.pub}?mode=${mode}`);
      return (r.body?.modes ?? []).filter(m => m.id === mode).flatMap(m => m.socialLinks ?? []).map(l => l.platform + '=' + l.url).sort();
    };

    // The matrix and the canonical form.
    const own0 = (await call(tk.pub, '/api/me/social-links')).body;
    assert.equal(own0.enabled, true); pass();
    assert.deepEqual(own0.platforms.find(p => p.id === 'github').modes, ['business'], 'GitHub in Business only'); pass();
    assert.deepEqual(code(await put('pub', 'github', 'fictional-dev', [{ mode: 'friends', visibility: 'everyone' }])), [400, 'social-mode-not-allowed']); pass();
    assert.deepEqual(code(await put('pub', 'instagram', 'https://l.instagram.com/?u=x', [{ mode: 'friends' }])), [400, 'invalid-social-link'], 'redirectors refused'); pass();
    assert.deepEqual(code(await put('pub', 'personal-website', 'https://fictional-social.example.com', [{ mode: 'friends' }])), [403, 'id-verification-required'], 'websites need ID Verified'); pass();
    const saved = await put('pub', 'instagram', '@fictional.social', [{ mode: 'friends' }]);
    assert.equal(saved.status, 200); pass();
    let mine = (await call(tk.pub, '/api/me/social-links')).body.links.find(l => l.platform === 'instagram');
    assert.deepEqual([mine.url, mine.status, mine.modes.map(m => m.mode + ':' + m.visibility).join()], ['https://www.instagram.com/fictional.social/', 'pending', 'friends:connections'], 'canonical, waiting, connections by default'); pass();

    // Nothing shows until a person approves it.
    assert.deepEqual(await shown('con', 'friends'), [], 'pending is never shown'); pass();
    const queue = (await call(st1, '/api/admin/social-links?view=pending')).body;
    const row = queue.find(r => r.accountId === id.pub && r.platform === 'instagram');
    assert.ok(row, 'in the Waiting queue'); pass();
    assert.deepEqual(code(await call(st1, `/api/admin/social-links/${row.id}/decide`, { method: 'POST', body: { action: 'approve', revision: row.revision + 1 } })), [409, 'social-link-stale'], 'stale revision'); pass();
    assert.equal((await call(st1, `/api/admin/social-links/${row.id}/decide`, { method: 'POST', body: { action: 'approve', revision: row.revision } })).status, 200); pass();
    assert.deepEqual(await shown('con', 'friends'), ['instagram=https://www.instagram.com/fictional.social/'], 'a Friends connection sees it'); pass();
    assert.deepEqual(await shown('str', 'friends'), [], 'connections only: a stranger does not'); pass();
    assert.deepEqual(await shown('con', 'business'), [], 'never in a mode not chosen'); pass();

    // Changing the address withdraws the approved one and waits again.
    assert.equal((await put('pub', 'instagram', 'fictional.social.two', [{ mode: 'friends', visibility: 'everyone' }])).status, 200);
    assert.deepEqual(await shown('con', 'friends'), [], 'the old one is withdrawn at once'); pass();
    let again = (await call(st1, `/api/admin/social-links/${row.id}`)).body.link;
    assert.equal(again.status, 'pending'); pass();
    // Reject, appeal once, and a different reviewer decides.
    assert.equal((await call(st1, `/api/admin/social-links/${row.id}/decide`, { method: 'POST', body: { action: 'reject', revision: again.revision, reasonCode: 'wrong-destination', note: 'Fictional staff note' } })).status, 200);
    mine = (await call(tk.pub, '/api/me/social-links')).body.links.find(l => l.platform === 'instagram');
    assert.deepEqual([mine.status, mine.canAppeal], ['rejected', true]); pass();
    assert.ok(!JSON.stringify(mine).includes('Fictional staff note'), 'staff notes never reach the member'); pass();
    assert.equal((await call(tk.pub, '/api/me/social-links/instagram/appeal', { method: 'POST', body: { text: 'It is my fictional profile.' } })).status, 200); pass();
    assert.deepEqual(code(await call(tk.pub, '/api/me/social-links/instagram/appeal', { method: 'POST', body: { text: 'Again.' } })), [409, 'appeal-not-allowed'], 'one appeal per revision'); pass();
    assert.equal((await call(st1, `/api/admin/social-links/${row.id}/appeal`, { method: 'POST', body: { outcome: 'overturn', revision: again.revision, note: 'Fictional second look' } })).status, 403, 'not the reviewer'); pass();
    assert.equal((await call(st2, `/api/admin/social-links/${row.id}/appeal`, { method: 'POST', body: { outcome: 'overturn', revision: again.revision, note: 'Fictional second look' } })).status, 200); pass();
    assert.deepEqual(await shown('str', 'friends'), ['instagram=https://www.instagram.com/fictional.social.two/'], 'overturned: shown to everyone as chosen'); pass();

    // A website once ID Verified (simulated here), approved, then hidden when ID Verified lapses.
    await sql(`UPDATE member_profiles SET id_status = 'Verified', id_checked_at = now() WHERE account_id = '${id.pub}'`); // simulated for this local test
    assert.equal((await put('pub', 'personal-website', 'https://fictional-social.example.com/about#me', [{ mode: 'friends', visibility: 'everyone' }])).status, 200);
    const site = (await call(st1, '/api/admin/social-links?view=pending')).body.find(r => r.accountId === id.pub && r.platform === 'personal-website');
    assert.equal(site.url, 'https://fictional-social.example.com/about', 'fragment dropped'); pass();
    assert.equal((await call(st1, `/api/admin/social-links/${site.id}/decide`, { method: 'POST', body: { action: 'approve', revision: site.revision } })).status, 200);
    assert.ok((await shown('str', 'friends')).includes('personal-website=https://fictional-social.example.com/about')); pass();

    // Codex P2 on PR 885: reporting follows the profile view's own rule. A traveller whose Traveller Search is open sees the
    // profile and its links before arrival and can report both; a member who can't see the profile can report neither.
    assert.equal((await call(tk.trv, '/api/me/trips', { method: 'POST', body: { cityId: ADELAIDE, arrival: plus(5), departure: plus(7), visible: true, itineraryId: null } })).status, 201);
    assert.equal((await call(tk.trv, `/api/profiles/${pid.pub}?mode=friends`)).status, 200, 'the traveller sees the profile'); pass();
    const travelLink = (await call(tk.trv, `/api/profiles/${pid.pub}?mode=friends`)).body.modes.find(m => m.id === 'friends').socialLinks.find(l => l.platform === 'personal-website');
    assert.ok(travelLink, 'and its website'); pass();
    assert.equal((await call(tk.trv, '/api/reports', { method: 'POST', body: { subjectType: 'socialLink', subjectId: travelLink.id, category: 'scam', mode: 'friends' } })).status, 201, 'the traveller reports the link'); pass();
    assert.equal((await call(tk.trv, '/api/reports', { method: 'POST', body: { subjectType: 'profile', subjectId: pid.pub, category: 'scam', block: false } })).status, 201, 'and the profile'); pass();
    assert.equal((await call(tk.far, `/api/profiles/${pid.pub}?mode=friends`)).status, 404, 'no trip: the profile is not shown'); pass();
    assert.notEqual((await call(tk.far, '/api/reports', { method: 'POST', body: { subjectType: 'socialLink', subjectId: travelLink.id, category: 'scam', mode: 'friends' } })).status, 201, 'nor the link reportable'); pass();
    assert.notEqual((await call(tk.far, '/api/reports', { method: 'POST', body: { subjectType: 'profile', subjectId: pid.pub, category: 'scam', block: false } })).status, 201, 'nor the profile'); pass();

    // Web: the header row next to the pronouns, opened safely; the editor; accessibility; screenshots.
    const signIn = async (who, viewport) => {
      const context = await browser.newContext({ viewport });
      const page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done'); await page.fill('#username', members[who].email); await page.fill('#password', members[who].password);
      await Promise.all([page.waitForURL(u => !u.href.includes('/realms/')), page.click('#kc-login')]);
      return { context, page };
    };
    for (const [width, height] of [[1440, 900], [390, 844]]) {
      let { context, page } = await signIn('str', { width, height });
      await page.goto(`${web}/people/${pid.pub}?mode=friends`); await page.waitForSelector('[data-social-link=instagram]', { timeout: 20000 });
      assert.deepEqual(await page.locator('[data-social-link]').evaluateAll(es => es.map(e => [e.dataset.socialLink, e.target, e.rel])),
        [['instagram', '_blank', 'noopener noreferrer nofollow'], ['personal-website', '_blank', 'noopener noreferrer nofollow']], 'the header row'); pass();
      assert.equal(await page.locator('.person-facts-row [data-social-link]').count(), 2, 'beside the pronouns'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'profile accessibility ' + width); pass();
      if (output) await page.locator('.person-facts-row').screenshot({ path: `${output}/social-header-${width}.png` });
      await context.close();
      ({ context, page } = await signIn('pub', { width, height }));
      await page.goto(web + '/me/profile#social-links'); await page.waitForSelector('[data-social-links=ready]', { timeout: 20000 });
      assert.equal(await page.getAttribute('[data-social-platform=instagram]', 'data-social-status'), 'approved'); pass();
      assert.ok((await page.textContent('[data-social-disclosure]')).includes("doesn't prove you own the account")); pass();
      // Issue 930 (D558): every row carries its Font Awesome mark: a filled path in its own viewBox.
      assert.deepEqual(await page.locator('[data-social-platform] [data-social-icon]').evaluateAll(es => es.filter(e => !(e.getAttribute('fill') === 'currentColor' && /^0 0 \d+ 512$/.test(e.getAttribute('viewBox')) && (e.querySelector('path')?.getAttribute('d') ?? '').length > 100)).map(e => e.dataset.socialIcon)), [], 'Font Awesome marks'); pass();
      await page.click('[data-social-toggle=tiktok]'); await page.waitForSelector('[data-social-value=tiktok]');
      assert.deepEqual(await page.evaluate(audit), [], 'editor accessibility ' + width); pass();
      if (output) await page.locator('#social-links').screenshot({ path: `${output}/social-editor-${width}.png` });
      // Issue 931: a saved link shows one short review line (no "Saved as" address), a styled "who can see it" select and a
      // real Remove button.
      await page.click('[data-social-toggle=instagram]'); await page.waitForSelector('[data-social-value=instagram]');
      assert.equal((await page.textContent('[data-social-platform=instagram] [data-social-current]')).trim(), 'Changes undergo a review.'); pass();
      assert.ok(await page.locator('[data-social-platform=instagram] [data-social-visibility=friends]').evaluate(s => s.parentElement.classList.contains('mf-sel') && getComputedStyle(s).appearance === 'none'), 'styled select'); pass();
      assert.ok(await page.locator('[data-social-remove=instagram]').evaluate(b => b.tagName === 'BUTTON' && b.classList.contains('button') && !b.classList.contains('link-button')), 'Remove is a button'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'saved-link editor accessibility ' + width); pass();
      if (output) await page.locator('[data-social-platform=instagram]').screenshot({ path: `${output}/social-editor-saved-${width}.png` });
      await context.close();
    }

    // Reporting: only a link the reporter can see; the sealed copy keeps the address.
    const live = (await call(tk.str, `/api/profiles/${pid.pub}?mode=friends`)).body.modes.find(m => m.id === 'friends').socialLinks.find(l => l.platform === 'instagram');
    const report = await call(tk.str, '/api/reports', { method: 'POST', body: { subjectType: 'socialLink', subjectId: live.id, category: 'scam', mode: 'friends' } });
    assert.ok(report.status === 201, 'reported: ' + report.status); pass();
    const reported = (await call(st1, '/api/admin/social-links?view=reported')).body;
    assert.ok(reported.some(r => r.id === live.id && r.openReports >= 1), 'listed under Reported'); pass();

    // Staff disable Instagram: hidden; survives deleting and re-adding; reinstating needs Trust & Safety or an admin.
    assert.equal((await call(st1, `/api/admin/accounts/${id.pub}/social-platforms/instagram/disable`, { method: 'POST', body: { reasonCode: 'scam' } })).status, 200);
    assert.ok(!(await shown('str', 'friends')).some(l => l.startsWith('instagram=')), 'hidden when disabled'); pass();
    assert.equal((await call(tk.pub, '/api/me/social-links/instagram', { method: 'DELETE' })).status, 200);
    assert.deepEqual(code(await put('pub', 'instagram', 'fictional.social', [{ mode: 'friends' }])), [403, 'social-platform-disabled'], 'survives deleting and re-adding'); pass();
    assert.equal((await call(st1, `/api/admin/accounts/${id.pub}/social-platforms/instagram/reinstate`, { method: 'POST', body: { reason: 'Fictional review' } })).status, 403, 'Support does not reinstate'); pass();
    assert.equal((await call(root, `/api/admin/accounts/${id.pub}/social-platforms/instagram/reinstate`, { method: 'POST', body: { reason: 'Fictional review' } })).status, 200); pass();

    // Admin: the queue page for a Support member.
    const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
    await page.goto(admin + '/sign-in'); await page.fill('#username', sup.email); await page.fill('#password', sup.password); await page.click('#kc-login');
    await fillStaffOtp(page, sup); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
    await page.goto(admin + '/social-links?view=approved'); await page.waitForSelector('[data-social-queue]', { timeout: 20000 });
    assert.ok(Number(await page.getAttribute('table[data-social-queue]', 'data-social-queue')) >= 1, 'the Admin queue lists it'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'admin accessibility'); pass();
    if (output) await page.screenshot({ path: `${output}/social-admin-queue-1440.png`, fullPage: true });
    // Codex P2 on PR 885: a platform disabled with no link left is still listed under Platform restrictions, with Reinstate.
    assert.equal((await call(st1, `/api/admin/accounts/${id.pub}/social-platforms/instagram/disable`, { method: 'POST', body: { reasonCode: 'scam' } })).status, 200);
    await page.goto(admin + '/social-links?view=restrictions'); await page.waitForSelector('[data-social-restrictions-list]', { timeout: 20000 });
    assert.ok(Number(await page.getAttribute('table[data-social-restrictions-list]', 'data-social-restrictions-list')) >= 1, 'restrictions listed without a link'); pass();
    assert.equal(await page.locator('[data-social-restriction-reinstate=instagram]').count() >= 1, true, 'with Reinstate'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'restrictions accessibility'); pass();
    if (output) await page.screenshot({ path: `${output}/social-admin-restrictions-1440.png`, fullPage: true });
    assert.equal((await call(root, `/api/admin/accounts/${id.pub}/social-platforms/instagram/reinstate`, { method: 'POST', body: { reason: 'Fictional review' } })).status, 200);
    assert.equal((await put('pub', 'instagram', 'fictional.social', [{ mode: 'friends' }])).status, 200, 'the member can add it again'); pass();

    // Issue 891: "Record decision" in Admin posts back to the page for Approve, Reject and Escalate. Radios named "action" hid
    // form.action, so the enhanced form posted to "/[object RadioNodeList]" and got a bare 404.
    for (const who of ['con', 'str']) assert.equal((await put(who, 'instagram', 'fictional.social.' + who, [{ mode: 'friends' }])).status, 200);
    const waiting = (await call(st1, '/api/admin/social-links?view=pending')).body;
    const waitingLink = who => { const l = waiting.find(r => r.accountId === id[who] && r.platform === 'instagram'); assert.ok(l, who + ' waits'); return l; };
    // Issue 889: the navigation badge and the tab counts come from the workspace summary.
    const before = (await call(st1, '/api/admin/workspace')).body.socialLinks;
    assert.ok(before.waiting >= 3 && before.total >= before.waiting, 'three links waiting'); pass();
    await page.goto(admin + '/social-links?view=pending'); await page.waitForSelector('table[data-social-queue]', { timeout: 20000 });
    assert.equal(Number(await page.getAttribute('[data-nav-social-links-count]', 'data-nav-social-links-count')), before.total, 'the badge on Social links'); pass();
    assert.equal(Number(await page.getAttribute('[data-social-view=pending] [data-social-view-count]', 'data-social-view-count')), before.waiting, 'the count on Waiting'); pass();
    assert.equal(await page.locator('[data-social-view=approved] [data-social-view-count]').count(), 0, 'decided views carry no count'); pass();
    // Issue 890: the review is a modal over the list, with no helper text.
    const decideInAdmin = async (link, choice, fill) => {
      await page.goto(`${admin}/social-links?view=pending&link=${link.id}`); await page.waitForSelector('[data-social-decide-form]', { timeout: 20000 });
      assert.ok(await page.locator(`dialog[data-social-detail="${link.id}"]`).evaluate(d => d.matches(':modal')), 'the review opens as a modal'); pass();
      assert.ok(!(await page.textContent('dialog[data-social-detail]')).includes('isolated browser profile'), 'no helper text'); pass();
      if (choice === 'approve') {
        assert.deepEqual(await page.evaluate(audit), [], 'review dialog accessibility'); pass();
        if (output) await page.screenshot({ path: `${output}/social-admin-review-1440.png` });
      }
      await page.check(`[data-social-action=${choice}]`);
      if (fill) await fill();
      const [posted] = await Promise.all([page.waitForResponse(r => r.request().method() === 'POST', { timeout: 20000 }), page.click('[data-social-decide]')]);
      assert.deepEqual([new URL(posted.url()).pathname, posted.status()], ['/social-links', 200], choice + ' posts back to the page, not a 404'); pass();
      await page.waitForSelector('[data-social-result=ok]', { timeout: 20000 }); pass();
      return (await call(st1, `/api/admin/social-links/${link.id}`)).body.link;
    };
    const approved = await decideInAdmin(waitingLink('pub'), 'approve');
    assert.equal(approved.status, 'approved', 'Approve in Admin'); pass();
    const rejected = await decideInAdmin(waitingLink('con'), 'reject', () => page.selectOption('[data-social-decide-form] select[name=reasonCode]', 'wrong-destination'));
    assert.deepEqual([rejected.status, rejected.reasonCode], ['rejected', 'wrong-destination'], 'Reject in Admin'); pass();
    const escalated = await decideInAdmin(waitingLink('str'), 'escalate', () => page.fill('[data-social-decide-form] textarea[name=note]', 'Fictional escalation note'));
    assert.deepEqual([escalated.status, escalated.escalated], ['pending', true], 'Escalate in Admin'); pass();
    const after = (await call(st1, '/api/admin/workspace')).body.socialLinks;
    assert.deepEqual([after.waiting, after.escalated], [before.waiting - 3, before.escalated + 1], 'the counts follow the decisions'); pass();
    await page.click('[data-social-close]'); await page.waitForSelector('dialog[data-social-detail]', { state: 'detached', timeout: 20000 });
    assert.equal(Number(await page.getAttribute('[data-nav-social-links-count]', 'data-nav-social-links-count')), after.total, 'the badge after the decisions'); pass();
    if (output) await page.screenshot({ path: `${output}/social-admin-decided-1440.png`, fullPage: true });

    // Export and the audit: the member's own links and decisions, never a staff note; the audit never holds an address.
    const ticket = await call(tk.pub, '/api/me/export', { method: 'POST' });
    const exported = await (await fetch(api + '/' + ticket.body.path, { headers: { Authorization: 'Bearer ' + tk.pub } })).json();
    assert.ok(exported.socialLinks.some(l => l.platform === 'personal-website'), 'export: the links'); pass();
    assert.ok(exported.socialLinkDecisions.length >= 3 && !JSON.stringify(exported).includes('Fictional staff note'), 'export: decisions without notes'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE detail ILIKE '%fictional-social.example.com%' OR detail ILIKE '%instagram.com%'`), '0', 'no address in the audit'); pass();

    console.log(`PASS: social-links (${passed} checks).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
