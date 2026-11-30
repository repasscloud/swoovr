// D487 (issue 719, DEFAULT): one report dialog everywhere. Report in a chat's header and on a message's menu opens the same
// dialog as a profile's Report member (no panel in the thread, no extra Report step). Its help is international (the
// member's country's checked number or none, a link to their Safety & Support), one sentence per line and full width. Sending
// shows the report's reference, and the reporter gets one "we've received your report" note in the notification centre per
// report, opening Account standing and never naming the reported member. Owned local stack; every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, call, matchReady, sql } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
const REFERENCE = /^SW-[ABCDEFGHJKMNPQRSTUVWXYZ2-9]{6}$/;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const names = ['me', 'ada'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('rpd-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional RPD ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n);
      pid[n] = saved.body.publicId;
      await call(tokens[n], '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[n]);
    }
    const ask = await call(tokens.ada, '/api/requests', { method: 'POST', body: { to: pid.me, mode: 'friends' } });
    assert.equal(ask.status, 201);
    assert.equal((await call(tokens.me, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
    const chat = (await call(tokens.ada, '/api/conversations', { method: 'POST', body: { to: pid.me, mode: 'friends' } })).body.id;
    const sent = await call(tokens.ada, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional message to report' } });
    assert.equal(sent.status, 201);
    const received = async () => (await call(tokens.me, '/api/me/notifications')).body.items.filter(n => n.kind === 'reportReceived');

    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.me.email); await page.fill('#password', members.me.password);
    await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready] [data-message]');

    // The chat header's Report opens the dialog straight onto the form. PR 732 review: the reasons are usable before the
    // country's safety lookup answers (held back here); the generic line shows meanwhile, the country's line after.
    let releaseSafety;
    const safetyHeld = new Promise(resolve => { releaseSafety = resolve; });
    await page.route('**/api/safety/resources**', async route => { await safetyHeld; await route.continue().catch(() => {}); });
    await page.click('[data-report-conversation]');
    const dialog = '[data-member-dialog=chat-report]';
    await page.waitForSelector(`${dialog} [data-report-form]`); pass();
    await page.waitForFunction(() => document.querySelectorAll('#report-category option').length > 1, null, { timeout: 10000 }); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-emergency]`, 'data-report-emergency'), 'none', 'still waiting on the safety lookup'); pass();
    assert.equal(await page.textContent(`${dialog} [data-report-emergency]`), "If you're in immediate danger, contact your local emergency services now."); pass();
    await page.selectOption('#report-category', 'spam');
    assert.equal(await page.isEnabled(`${dialog} [data-report-form] button[type=submit]`), true, 'reporting is ready before the lookup'); pass();
    await page.selectOption('#report-category', '');
    releaseSafety(); // later lookups pass straight through
    assert.equal(await page.locator('[data-chat-scroll] [data-report-form], [data-report-open]').count(), 0, 'no panel in the thread and no extra Report step'); pass();
    assert.match(await page.textContent(`${dialog} h2`), /^Report your chat with Fictional RPD ada$/); pass();
    await page.waitForFunction(d => document.querySelector(d)?.contains(document.activeElement), dialog);
    // The member's Home City is Adelaide, so the line uses Australia's checked pack (the local stack's ready AU pack): its
    // number comes from the pack, not the form.
    await page.waitForSelector(`${dialog} [data-report-emergency=number]`, { timeout: 15000 });
    assert.equal(await page.textContent(`${dialog} [data-report-emergency]`), "If you're in immediate danger, call 000 now.", "the member's country's number"); pass();
    const help = await page.evaluate(d => {
      const box = document.querySelector(`${d} [data-report-form]`).getBoundingClientRect();
      return [...document.querySelectorAll(`${d} [data-report-help] p`)].map(p => ({ text: p.textContent.trim(), full: p.getBoundingClientRect().width >= box.width - 1 }));
    }, dialog);
    assert.ok(help.length >= 3 && help.every(p => p.full), 'the help runs the full width, one line each'); pass();
    assert.ok(help.every(p => (p.text.match(/[.!?](\s|$)/g) || []).length === 1), 'one sentence per line'); pass();
    const text = await page.textContent(dialog);
    assert.ok(!text.includes('Australia') && !text.includes('emergency services (000'), 'no country named or written in'); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-safety]`, 'href'), '/me/safety', "links the member's country's contacts"); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-serious]`, 'href'), `/me/safety/report?type=conversation&id=${chat}`); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-chat-1440.png' });
    await page.keyboard.press('Escape');
    await page.waitForSelector(dialog, { state: 'detached' });
    await page.waitForFunction(() => document.activeElement?.hasAttribute('data-report-conversation'), null, { timeout: 5000 }); pass(); // focus returns to Report

    // A message's menu opens the same dialog for that message; sending shows the reference.
    const message = `[data-message="${sent.body.id}"]`;
    await page.click(`${message} [data-message-menu]`);
    await page.click(`${message} [data-report-message]`);
    await page.waitForSelector(`${dialog} [data-report-form]`);
    assert.equal(await page.textContent(`${dialog} h2`), 'Report a message from Fictional RPD ada'); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-serious]`, 'href'), `/me/safety/report?type=message&id=${sent.body.id}`); pass();
    await page.selectOption('#report-category', 'spam');
    await page.fill('#report-text', 'Fictional report note');
    await page.click(`${dialog} [data-report-form] button[type=submit]`);
    await page.waitForSelector(`${dialog} [data-report=sent]`); pass();
    const reference = await page.getAttribute(`${dialog} [data-report-done]`, 'data-report-reference');
    assert.match(reference, REFERENCE, 'the API returned the reference'); pass();
    assert.equal((await page.locator(`${dialog} [data-report-done] p`).first().textContent()).trim(), `Thanks. We've received your report (${reference}).`); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-sent-1440.png' });
    const reportId = await sql(`SELECT id FROM reports WHERE support_reference = '${reference}'`);
    assert.equal(await sql(`SELECT subject_ref FROM reports WHERE id = '${reportId}'`), sent.body.id, 'the message was attached'); pass();

    // One centre note per report: for the reporter only, opening Account standing, never naming who was reported.
    let notes = await received();
    assert.equal(notes.length, 1, 'one note for the report'); pass();
    assert.equal(notes[0].link, '/me/standing'); pass();
    assert.ok(notes[0].title.includes(reference) && !notes[0].title.includes('Fictional RPD ada') && !notes[0].read, 'its reference, no name, unread'); pass();
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE dedupe_key = 'report-received:${reportId.replaceAll('-', '')}'`), '1'); pass();
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE kind = 'ReportReceived' AND actor_account_id IS NOT NULL`), '0', 'no actor on any note'); pass();
    assert.equal(((await call(tokens.ada, '/api/me/notifications')).body.items || []).filter(n => n.kind === 'reportReceived').length, 0, 'the reported member hears nothing'); pass();
    const again = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'conversation', subjectId: chat, category: 'spam', block: false } });
    assert.equal(again.status, 201);
    assert.match(again.body.reference, REFERENCE, 'the API returns the reference'); pass();
    assert.notEqual(again.body.reference, reference); pass();
    notes = await received();
    assert.equal(notes.length, 2, 'a second report adds its own note'); pass();
    await page.keyboard.press('Escape');
    if (output) { await page.goto(web + '/me/notifications'); await page.waitForTimeout(800); await page.screenshot({ path: output + '/report-dialog-notifications-1440.png' }); }

    // The profile's Report member opens the same dialog.
    await page.goto(web + `/people/${pid.ada}`);
    await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
    await page.click('[data-safety-menu]'); await page.click('[data-report-open]');
    await page.waitForSelector('[data-member-dialog=report] [data-report-form] [data-report-help]'); pass();
    assert.equal(await page.getAttribute('[data-member-dialog=report] [data-report-serious]', 'href'), `/me/safety/report?type=profile&id=${pid.ada}`); pass();
    await page.setViewportSize({ width: 390, height: 844 });
    if (output) await page.screenshot({ path: output + '/report-dialog-profile-390.png' });
    await page.keyboard.press('Escape');
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready] [data-message]');
    await page.click('[data-report-conversation]');
    await page.waitForSelector(`${dialog} [data-report-form]`);
    if (output) await page.screenshot({ path: output + '/report-dialog-chat-390.png' });
    await context.close();
    console.log(`PASS: report dialog and report-received note (D487, issue 719), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
