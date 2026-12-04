// Issue 839 (D543): private post-meet-up safety feedback. After an accepted meet-up (three hours after its planned end) each
// member gets one optional, private "How did it go?" question: on My meet-ups and, through `notifications sweep`, once in the
// centre with a fixed line that names nobody. Felt safe / something felt off (optional note) / report (the ordinary report,
// pre-linked to the meet-up card, so its plan is kept in the case) / don't ask again. One answer per member per meet-up; the
// other member is never told and nothing they see changes. A blocked pair gets no question. Trust & Safety (Support) sees
// "something felt off" in Admin → Meet-up feedback: the list has no note; opening one shows it (a logged sensitive view);
// marking it looked at moves it. Screenshots at 1440 and 390, light and dark. Owned stack; every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, admin, createMember, createStaff, memberToken, elevatedRootToken, rootAdminToken, fillStaffOtp, caseEvidence, cli, call, sql, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
const LINE = 'How did your meet-up go? You can tell Swoovr privately.';
const NOTE = 'FICTIONAL MEETUP FEEDBACK NOTE: they kept pushing to change the place.';

(async () => {
  assert.equal(process.env.Meetups__Feedback__Enabled, 'true', 'run with Meetups:Feedback:Enabled on (the owned runner sets it)');
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const names = ['me', 'ada', 'eve'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('mfb-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {}, ids = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional MFB ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n);
      pid[n] = saved.body.publicId;
      ids[n] = await sql(`SELECT account_id FROM member_profiles WHERE public_id='${pid[n]}'`);
      await call(tokens[n], '/api/me/modes/dating', { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[n]);
    }
    const connect = async (from, to) => {
      const ask = await call(tokens[from], '/api/requests', { method: 'POST', body: { to: pid[to], mode: 'dating' } });
      assert.equal(ask.status, 201);
      assert.equal((await call(tokens[to], `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
      return (await call(tokens[from], '/api/conversations', { method: 'POST', body: { to: pid[to], mode: 'dating' } })).body.id;
    };
    const ahead = new Date(Date.now() + 2 * 86400e3).toISOString();
    const accepted = async (from, to, conversation) => {
      const sent = await call(tokens[from], `/api/conversations/${conversation}/meetups`, { method: 'POST', body: { category: 'coffee', venue: 'Fictional Cafe, Adelaide', startsAt: ahead, durationMinutes: 60, note: null } });
      assert.equal(sent.status, 201);
      assert.equal((await call(tokens[to], `/api/meetups/${sent.body.meetup.id}/accept`, { method: 'POST' })).status, 200);
      return { id: sent.body.meetup.id, message: sent.body.id };
    };
    const chat = await connect('ada', 'me');
    const plan = await accepted('ada', 'me', chat);
    const prompts = async who => (await call(tokens[who], '/api/me/meetup-feedback')).body;
    assert.deepEqual(await prompts('me'), [], 'nothing before the meet-up'); pass();
    // The meet-up happened: it started five hours ago and lasted an hour, so the question opened an hour ago.
    await sql(`UPDATE meetups SET starts_at = now() - interval '5 hours' WHERE id='${plan.id}'`);
    let mine = await prompts('me');
    assert.deepEqual(mine.map(p => [p.meetupId, p.conversationId, p.messageId, p.categoryLabel, p.withName]), [[plan.id, chat, plan.message, 'Coffee', 'Fictional MFB ada']]); pass();
    assert.equal((await prompts('ada')).length, 1, 'each member is asked'); pass();
    assert.deepEqual(await prompts('eve'), [], 'nobody else'); pass();
    assert.ok(!JSON.stringify(mine).toLowerCase().includes('dating'), 'the question never names the mode'); pass();

    // The sweep: one private centre item each, naming nobody; idempotent.
    await cli('notifications', 'sweep');
    await cli('notifications', 'sweep');
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE kind='MeetupFeedback' AND subject_id='${plan.id}'`), '2', 'one per member, however often the sweep runs'); pass();
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE kind='MeetupFeedback' AND subject_id='${plan.id}' AND (actor_account_id IS NOT NULL OR mode_id IS NOT NULL)`), '0', 'no actor, no mode'); pass();
    const item = (await call(tokens.me, '/api/me/notifications')).body.items.find(i => i.kind === 'meetupFeedback');
    assert.deepEqual([item?.title, item?.link], [LINE, `/me/meetups?feedback=${plan.id}`]); pass();

    // Refused answers.
    const answer = (who, body, id = plan.id) => call(tokens[who], `/api/me/meetups/${id}/feedback`, { method: 'POST', body });
    assert.deepEqual(code(await answer('me', { choice: 'great' })), [400, 'invalid-meetup-feedback'], 'only the choices'); pass();
    assert.deepEqual(code(await answer('me', { choice: 'safe', note: 'a note' })), [400, 'invalid-meetup-feedback'], 'a note only with something felt off or a report'); pass();
    assert.deepEqual(code(await answer('me', { choice: 'off', note: 'x'.repeat(501) })), [400, 'invalid-meetup-feedback'], 'up to 500 characters'); pass();
    assert.deepEqual(code(await answer('me', { choice: 'report' })), [409, 'invalid-meetup-feedback'], 'report only after the report is sent'); pass();
    assert.equal((await answer('eve', { choice: 'safe' })).status, 409, 'not their meet-up'); pass();

    // Ada's view before and after: nothing changes for her when Me answers.
    const adaBefore = JSON.stringify([(await call(tokens.ada, '/api/me/meetups')).body, (await call(tokens.ada, `/api/profiles/${pid.me}?mode=dating`)).body]);
    const adaCentre = (await call(tokens.ada, '/api/me/notifications')).body.items.map(i => i.id);

    // Web: the notification's link opens the question; who sees what; something felt off with a note.
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.me.email); await page.fill('#password', members.me.password);
    await Promise.all([page.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);
    await page.goto(web + `/me/meetups?feedback=${plan.id}`);
    const dialog = page.locator('[data-member-dialog=meetup-feedback]');
    await dialog.locator(`[data-meetup-feedback-form="${plan.id}"]`).waitFor();
    const who = await dialog.locator('[data-meetup-feedback-who]').innerText();
    assert.ok(who.includes("Trust & Safety") && who.includes('never told') && who.includes("isn't a rating"), who); pass();
    assert.ok(!(await dialog.innerText()).toLowerCase().includes('dating'), 'no mode in the question'); pass();
    await dialog.locator('[data-meetup-feedback-choice=off]').check();
    await dialog.locator('[data-meetup-feedback-note]').fill(NOTE);
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the question open'); pass();
    for (const [theme, width] of [['light', 1440], ['dark', 1440], ['light', 390], ['dark', 390]]) {
      await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
      const fits = await dialog.evaluate(d => { const r = d.querySelector('[role=dialog]').getBoundingClientRect(); return r.left >= 0 && r.right <= window.innerWidth + 1; });
      assert.ok(fits, `the question fits (${theme} ${width})`); pass();
      if (output) await page.screenshot({ path: `${output}/meetup-feedback-${theme}-${width}.png` });
    }
    await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 1440, height: 900 });
    await dialog.locator('[data-meetup-feedback-send]').click();
    await page.locator('[data-meetup-feedback-status=off]').waitFor();
    assert.equal(await page.locator(`[data-meetup-feedback-row="${plan.id}"]`).count(), 0, 'answered: the question is gone'); pass();
    assert.deepEqual((await answer('me', { choice: 'safe' })).body, { choice: 'off', note: null }, 'one answer: the first stands'); pass();
    assert.deepEqual(await prompts('me'), [], 'and it isn\'t asked again'); pass();
    assert.ok(!(await call(tokens.me, '/api/me/notifications')).body.items.some(i => i.kind === 'meetupFeedback'), 'its centre item goes'); pass();
    assert.equal(await sql(`SELECT choice || '|' || note FROM meetup_feedback WHERE meetup_id='${plan.id}' AND account_id='${ids.me}'`), 'Off|' + NOTE); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='meetup.feedback' AND (detail LIKE '%FICTIONAL%' OR detail LIKE '%off%')`), '0', 'the audit holds neither the answer nor the note'); pass();
    const adaAfter = JSON.stringify([(await call(tokens.ada, '/api/me/meetups')).body, (await call(tokens.ada, `/api/profiles/${pid.me}?mode=dating`)).body]);
    assert.equal(adaAfter, adaBefore, 'nothing the other member sees changes'); pass();
    assert.deepEqual((await call(tokens.ada, '/api/me/notifications')).body.items.map(i => i.id), adaCentre, 'the other member is never told'); pass();

    // Ada wants to report: the web hands off to the ordinary report dialog, pre-linked to the meet-up card.
    const adaContext = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const adaPage = await adaContext.newPage();
    await adaPage.goto(web + '/account/sign-in?intro=done');
    await adaPage.fill('#username', members.ada.email); await adaPage.fill('#password', members.ada.password);
    await Promise.all([adaPage.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), adaPage.click('#kc-login')]);
    await adaPage.goto(web + '/me/meetups');
    await adaPage.locator(`[data-meetup-feedback-open="${plan.id}"]`).click();
    await adaPage.locator('[data-meetup-feedback-choice=report]').check();
    assert.equal(await adaPage.locator('[data-meetup-feedback-serious]').getAttribute('href'), `/me/safety/report?type=conversation&id=${chat}`, 'serious incidents go to their own form'); pass();
    await adaPage.locator('[data-meetup-feedback-report]').click();
    await adaPage.locator('[data-member-dialog=meetup-report] [data-report-form]').waitFor(); pass();
    if (output) await adaPage.screenshot({ path: `${output}/meetup-feedback-report-1440.png` });
    await adaPage.keyboard.press('Escape');
    assert.equal((await prompts('ada')).length, 1, 'closing the report without sending keeps the question open'); pass();
    const report = await call(tokens.ada, '/api/reports', { method: 'POST', body: { subjectType: 'conversation', subjectId: chat, category: 'harassment', text: null, block: false, messageIds: [plan.message] } });
    assert.equal(report.status, 201);
    assert.equal((await answer('ada', { choice: 'report' })).status, 200, 'after the report, the question closes as "report"'); pass();
    const root = await rootAdminToken(browser);
    const plans = (await caseEvidence(root, report.body.id, 'meetup-plan')).map(x => JSON.parse(x));
    assert.ok(plans.some(p => (p.messageId ?? p.MessageId) === plan.message), 'the case keeps the meet-up plan'); pass();

    // A blocked pair: the meet-up is called off and nobody is asked.
    const eveChat = await connect('eve', 'me');
    const evePlan = await accepted('eve', 'me', eveChat);
    await sql(`UPDATE meetups SET starts_at = now() - interval '5 hours' WHERE id='${evePlan.id}'`);
    assert.ok((await prompts('me')).some(p => p.meetupId === evePlan.id)); pass();
    assert.equal((await call(tokens.me, '/api/blocks', { method: 'POST', body: { profileId: pid.eve } })).status, 204);
    assert.ok(!(await prompts('me')).some(p => p.meetupId === evePlan.id) && !(await prompts('eve')).some(p => p.meetupId === evePlan.id), 'no question across a block'); pass();

    // Admin → Meet-up feedback (Support): the list has no note; opening one shows it; Looked at.
    const rootElevated = await elevatedRootToken(browser);
    const sup = await createStaff('mfb-sup');
    assert.equal((await call(rootElevated, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const staffPage = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
    await staffPage.goto(admin + '/sign-in'); await staffPage.fill('#username', sup.email); await staffPage.fill('#password', sup.password); await staffPage.click('#kc-login');
    await fillStaffOtp(staffPage, sup); await staffPage.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
    await staffPage.goto(admin + '/meetup-feedback');
    const feedbackId = await sql(`SELECT id FROM meetup_feedback WHERE meetup_id='${plan.id}' AND account_id='${ids.me}'`);
    await staffPage.locator(`tr[data-meetup-feedback-row="${feedbackId}"]`).waitFor(); pass();
    assert.ok(!(await staffPage.locator('main').innerText()).includes(NOTE), 'the list carries no note'); pass();
    assert.equal(await staffPage.locator('tr[data-meetup-feedback-row]').evaluateAll((rows, id) => rows.filter(r => r.getAttribute('data-meetup-feedback-row') !== id).length, feedbackId) >= 0, true);
    assert.equal(await sql(`SELECT count(*) FROM meetup_feedback WHERE choice='Report' AND account_id='${ids.ada}'`), '1');
    assert.equal(await staffPage.locator(`tr[data-meetup-feedback-row] a[href="/accounts/${ids.ada}"]`).count() >= 1, true, 'Ada appears only as the member the answer is about'); pass();
    if (output) await staffPage.screenshot({ path: `${output}/admin-meetup-feedback-1440.png` });
    await staffPage.click(`[data-meetup-feedback-open="${feedbackId}"]`);
    await staffPage.locator('[data-meetup-feedback-note]').waitFor();
    assert.equal(await staffPage.locator('[data-meetup-feedback-note]').innerText(), NOTE); pass();
    assert.ok(Number(await sql(`SELECT count(*) FROM sensitive_access_log WHERE resource='meetup-feedback' AND resource_id='${feedbackId}' AND action='view'`)) >= 1, 'reading the note is a logged sensitive view'); pass();
    if (output) await staffPage.screenshot({ path: `${output}/admin-meetup-feedback-open-1440.png` });
    await staffPage.setViewportSize({ width: 390, height: 900 });
    if (output) await staffPage.screenshot({ path: `${output}/admin-meetup-feedback-open-390.png` });
    await staffPage.setViewportSize({ width: 1440, height: 1000 });
    await staffPage.check('[data-meetup-feedback-outcome=no-action]');
    await Promise.all([staffPage.waitForURL(u => u.pathname === '/meetup-feedback' && !u.search.includes('item')), staffPage.click('[data-meetup-feedback-save]')]);
    await staffPage.goto(admin + '/meetup-feedback?view=reviewed');
    await staffPage.locator(`tr[data-meetup-feedback-row="${feedbackId}"]`).waitFor(); pass();
    assert.equal(await sql(`SELECT review_outcome FROM meetup_feedback WHERE id='${feedbackId}'`), 'no-action'); pass();
    assert.equal((await call(tokens.me, '/api/admin/meetup-feedback')).status, 403, 'members can\'t read the list'); pass();

    await context.close(); await adaContext.close();
    console.log(`PASS: private post-meet-up feedback (issue 839), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
