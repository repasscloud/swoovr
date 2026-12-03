// Issue 545 (Q193, D430): private 1-on-1 meet-ups planned from a chat. Plan, send, accept, suggest changes, decline,
// withdraw, call off and My meet-ups; each mode's own categories; free-text venue; one invitation waiting per chat; only the
// two members can see or answer; a block calls every open plan off; the audit never holds the place or note; Add to calendar
// is a file made on the device; I'm meeting someone is offered, never started. Owned stack; every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, createMember, createStaff, memberToken, staffToken, rootAdminToken, caseEvidence, cli, call, sql, matchReady } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const { synthetic } = require('../media/synthetic-images.cjs');
const fieldGaps = require('../accessibility/field-gaps.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const names = ['me', 'ada', 'eve', 'blk'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('mtw-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional MTW ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n);
      pid[n] = saved.body.publicId;
      for (const mode of ['dating', 'business']) await call(tokens[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[n]);
    }
    const connect = async (from, to, mode) => {
      const ask = await call(tokens[from], '/api/requests', { method: 'POST', body: { to: pid[to], mode } });
      assert.equal(ask.status, 201, `${from}→${to}`);
      assert.equal((await call(tokens[to], `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
      return (await call(tokens[from], '/api/conversations', { method: 'POST', body: { to: pid[to], mode } })).body.id;
    };
    const chat = await connect('ada', 'me', 'dating');
    const blkChat = await connect('blk', 'me', 'business');
    const soon = (days, hour = 19) => { const d = new Date(); d.setDate(d.getDate() + days); d.setHours(hour, 0, 0, 0); return d.toISOString(); };
    const propose = (who, conversation, body) => call(tokens[who], `/api/conversations/${conversation}/meetups`, { method: 'POST', body });
    const answer = (who, id, action) => call(tokens[who], `/api/meetups/${id}/${action}`, { method: 'POST' });
    const card = async (who, id) => (await call(tokens[who], `/api/conversations/${chat}/messages`)).body.items.find(m => m.meetup?.id === id)?.meetup;

    // Each mode has its own categories.
    const dating = (await call(tokens.me, '/api/meetups/categories?mode=dating')).body.map(c => c.id);
    const business = (await call(tokens.me, '/api/meetups/categories?mode=business')).body.map(c => c.id);
    assert.ok(dating.includes('dinner') && !dating.includes('networking') && business.includes('networking'), 'categories per mode'); pass();
    // Refused proposals.
    const plan = { category: 'dinner', venue: 'Fictional Bistro, Adelaide CBD', startsAt: soon(3), durationMinutes: 120, note: 'Fictional: looking forward to it!' };
    assert.deepEqual(code(await propose('me', chat, { ...plan, category: 'networking' })), [400, 'invalid-meetup'], 'a category from another mode'); pass();
    assert.deepEqual(code(await propose('me', chat, { ...plan, startsAt: new Date(Date.now() - 3600e3).toISOString() })), [400, 'invalid-meetup'], 'in the past'); pass();
    assert.deepEqual(code(await propose('me', chat, { ...plan, startsAt: soon(120) })), [400, 'invalid-meetup'], 'more than 90 days ahead'); pass();
    assert.deepEqual(code(await propose('me', chat, { ...plan, venue: '   ' })), [400, 'invalid-meetup'], 'no place'); pass();
    assert.deepEqual(code(await propose('me', chat, { ...plan, durationMinutes: 7 })), [400, 'invalid-meetup'], 'odd length'); pass();
    assert.equal((await propose('eve', chat, plan)).status, 404, 'not in the chat'); pass();

    // Send: the card in the chat, pending; one invitation waits at a time.
    let r = await propose('me', chat, plan);
    assert.equal(r.status, 201); pass();
    const first = r.body.meetup;
    assert.deepEqual([r.body.kind, first.state, first.mine, first.canWithdraw, first.canAccept, first.categoryLabel], ['meetup', 'pending', true, true, false, 'Dinner']); pass();
    assert.deepEqual(code(await propose('me', chat, plan)), [409, 'meetup-pending']); pass();
    assert.deepEqual(code(await propose('ada', chat, plan)), [409, 'meetup-pending'], 'either side waits for the answer'); pass();
    assert.equal((await call(tokens.ada, '/api/me/notifications')).body.unreadChats, 1, 'counts as a delivered message (before Ada opens the chat)'); pass();
    let theirs = await card('ada', first.id);
    assert.deepEqual([theirs.mine, theirs.canAccept, theirs.canDecline, theirs.canSuggest, theirs.canWithdraw, theirs.note], [false, true, true, true, false, plan.note]); pass();
    assert.equal((await answer('eve', first.id, 'accept')).status, 404, 'only the two members'); pass();
    assert.deepEqual(code(await answer('me', first.id, 'accept')), [409, 'meetup-not-open'], "the proposer can't accept their own"); pass();

    // Suggest changes: the first is superseded and a new one goes the other way; then accept and call off.
    r = await call(tokens.ada, `/api/meetups/${first.id}/suggest`, { method: 'POST', body: { ...plan, category: 'drinks', startsAt: soon(4, 18), note: null } });
    assert.equal(r.status, 201); pass();
    const second = r.body.meetup;
    assert.equal((await card('me', first.id)).state, 'superseded'); pass();
    assert.deepEqual([(await card('me', second.id)).canAccept, (await card('me', second.id)).categoryLabel], [true, 'Drinks']); pass();
    assert.deepEqual(code(await call(tokens.ada, `/api/meetups/${first.id}/suggest`, { method: 'POST', body: plan })), [409, 'meetup-not-open'], 'a superseded plan stays as it was'); pass();
    r = await answer('me', second.id, 'accept');
    assert.deepEqual([r.status, r.body.meetup.state, r.body.meetup.canCancel], [200, 'accepted', true]); pass();
    const mine = (await call(tokens.me, '/api/me/meetups')).body;
    assert.deepEqual(mine.filter(m => m.state === 'accepted').map(m => [m.id, m.withName]), [[second.id, 'Fictional MTW ada']]); pass();
    assert.ok(!mine.some(m => m.state === 'superseded'), 'My meet-ups leaves superseded plans out'); pass();
    assert.equal((await call(tokens.eve, '/api/me/meetups')).body.length, 0, "never someone else's"); pass();
    assert.equal((await answer('ada', second.id, 'cancel')).body.meetup.state, 'cancelled'); pass();

    // Withdraw and decline.
    const third = (await propose('me', chat, { ...plan, startsAt: soon(6) })).body.meetup;
    assert.equal((await answer('me', third.id, 'withdraw')).body.meetup.state, 'withdrawn'); pass();
    r = await propose('ada', chat, { ...plan, category: 'coffee', venue: 'Fictional Reported Cafe', startsAt: soon(7, 10), note: null });
    const fourth = r.body.meetup, fourthMessage = r.body.id;
    assert.equal((await answer('me', fourth.id, 'decline')).body.meetup.state, 'declined'); pass();
    // PR 583 review: a reported card keeps its plan in the case, even with no note.
    const reported = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'message', subjectId: fourthMessage, category: 'harassment', text: null, block: false } });
    assert.equal(reported.status, 201);
    // Q206 (D521): sealed, so it's read the way staff read it.
    const evidenceRoot = await rootAdminToken(browser);
    const evidence = JSON.parse((await caseEvidence(evidenceRoot, reported.body.id, 'message'))[0]);
    assert.equal(evidence.messages.find(m => m.id === fourthMessage)?.kind, 'meetup'); pass();
    const plans = (await caseEvidence(evidenceRoot, reported.body.id, 'meetup-plan')).map(x => JSON.parse(x));
    const kept = plans.find(x => x.messageId === fourthMessage);
    assert.deepEqual([kept?.venue, kept?.category, kept?.status], ['Fictional Reported Cafe', 'coffee', 'Declined'], 'plan kept: ' + JSON.stringify(plans)); pass();
    // PR 583 review: invitations count toward the other member's unanswered limit, and one sent back is a reply.
    const limit = n => call(tokens.ada, '/api/me/notification-settings', { method: 'PUT', body: { unansweredLimit: n } });
    const text = () => call(tokens.me, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: 'Fictional line' } });
    assert.equal((await limit(3)).status, 200);
    for (let i = 0; i < 3; i++) assert.equal((await answer('me', (await propose('me', chat, { ...plan, startsAt: soon(10 + i) })).body.meetup.id, 'withdraw')).status, 200);
    assert.deepEqual(code(await text()), [409, 'unanswered-limit'], 'three invitations in a row reach the limit'); pass();
    assert.deepEqual(code(await propose('me', chat, { ...plan, startsAt: soon(13) })), [409, 'unanswered-limit'], 'and so does a fourth invitation'); pass();
    const back = (await propose('ada', chat, { ...plan, startsAt: soon(14) })).body.meetup;
    assert.equal((await text()).status, 201, 'their invitation is a reply'); pass();
    assert.equal((await answer('ada', back.id, 'withdraw')).status, 200);
    assert.equal((await limit(0)).status, 200);
    // PR 583 review: a note removed by staff leaves the card and its controls, so the plan can still be answered.
    r = await propose('me', chat, { ...plan, startsAt: soon(15) });
    await sql(`UPDATE messages SET body = '', moderation_removed_at = now() WHERE id = '${r.body.id}'`);
    const moderated = await card('ada', r.body.meetup.id);
    assert.deepEqual([moderated?.note, moderated?.canAccept, moderated?.canDecline, moderated?.venue], ['Removed by Swoovr.', true, true, plan.venue], 'card kept: ' + JSON.stringify(moderated ?? null)); pass();
    assert.equal((await call(tokens.ada, `/api/conversations/${chat}/messages`)).body.items.find(m => m.id === r.body.id)?.kind, 'meetup'); pass();
    assert.equal((await answer('ada', r.body.meetup.id, 'decline')).body.meetup.state, 'declined', 'answered, so the chat is free again'); pass();

    // A block calls every open plan off and nobody can answer any more.
    const blkPlan = (await propose('blk', blkChat, { category: 'networking', venue: 'Fictional Hub', startsAt: soon(5, 9) })).body.meetup;
    assert.equal((await answer('me', blkPlan.id, 'accept')).body.meetup.state, 'accepted'); pass();
    assert.equal((await call(tokens.me, '/api/blocks', { method: 'POST', body: { profileId: pid.blk } })).status, 204);
    assert.equal(await sql(`SELECT status FROM meetups WHERE id = '${blkPlan.id}'`), 'Cancelled', 'called off by the block'); pass();
    assert.equal((await answer('blk', blkPlan.id, 'cancel')).status, 404); pass();
    assert.ok(!(await call(tokens.me, '/api/me/meetups')).body.some(m => m.id === blkPlan.id), 'gone from My meet-ups'); pass();
    // The audit names the action, never the place, time or note.
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'meetup.%' AND (detail ILIKE '%Bistro%' OR detail ILIKE '%Fictional%')`), '0'); pass();
    assert.ok(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'meetup.%'`)) >= 8, 'each step audited'); pass();

    // PR 583 review: a long history never crowds current plans out of My meet-ups (210 fictional old plans).
    await sql(`WITH src AS (SELECT conversation_id, mode_id, proposer_account_id p, recipient_account_id r FROM meetups WHERE id = '${second.id}'),
      ids AS (SELECT gen_random_uuid() mid, gen_random_uuid() eid, g FROM generate_series(1, 210) g),
      msg AS (INSERT INTO messages (id, conversation_id, sender_account_id, kind, body, sent_at, meetup_id)
        SELECT mid, conversation_id, p, 'Meetup', '', now() - interval '400 days' - g * interval '1 hour', eid FROM ids, src RETURNING id)
      INSERT INTO meetups (id, conversation_id, message_id, mode_id, proposer_account_id, recipient_account_id, category, venue, starts_at, status, created_at)
      SELECT eid, conversation_id, mid, mode_id, p, r, 'coffee', 'Fictional Old Cafe', now() - interval '300 days' - g * interval '1 hour', 'Cancelled', now() - interval '400 days' FROM ids, src`);
    const crowded = (await call(tokens.me, '/api/me/meetups')).body;
    assert.equal(crowded.filter(m => !['pending', 'accepted'].includes(m.state)).length, 100, 'history is bounded to the latest 100'); pass();
    assert.ok(crowded.some(m => m.id === fourth.id), 'the latest closed plans stay in the history'); pass();
    // The web plan below, sent after these, must still show under Upcoming.

    // Web: plan from the + menu; the other member accepts; the card follows live; calendar and I'm meeting someone.
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, acceptDownloads: true });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.me.email); await page.fill('#password', members.me.password);
    await Promise.all([page.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready]');
    await page.click('[data-attach]');
    await page.click('[data-attach-meetup]');
    await page.waitForSelector('[data-meetup-form]');
    assert.deepEqual(await page.locator('[data-meetup-category]').evaluateAll(a => a.map(x => x.value)), dating, "the chat mode's categories"); pass();
    await page.click('label:has([data-meetup-category=coffee])');
    await page.fill('[data-meetup-venue-input]', 'Fictional Cafe, Norwood');
    const day = new Date(); day.setDate(day.getDate() + 2);
    await page.fill('[data-meetup-date]', day.toISOString().slice(0, 10));
    await page.fill('[data-meetup-time]', '10:30');
    await page.selectOption('[data-meetup-duration]', '60');
    // Owner (UAT, issue 640): no two fields touch, and the categories are square tiles with an icon, not pills.
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: 900 });
      assert.deepEqual(await page.evaluate(fieldGaps, ['[data-meetup-form]']), [], `meet-up fields keep their space at ${width}px`); pass();
      const tiles = await page.locator('label:has([data-meetup-category])').evaluateAll(ls => ls.map(l => { const r = l.getBoundingClientRect(); return { w: r.width, h: r.height, top: Math.round(r.top), icon: !!l.querySelector('svg.icon'), round: parseFloat(getComputedStyle(l).borderTopLeftRadius) }; }));
      assert.ok(tiles.every(t => t.icon && t.h >= 44 && t.w >= 44 && t.round < 20), `square category tiles with an icon at ${width}px: ${JSON.stringify(tiles)}`); pass();
      const perRow = tiles.filter(t => t.top === tiles[0].top).length;
      assert.ok(width >= 1000 ? perRow >= 3 && perRow <= 4 : perRow === 3, `${perRow} tiles a row at ${width}px`); pass();
      if (output) await page.screenshot({ path: `${output}/meetup-form-dialog-${width}.png` });
    }
    await page.setViewportSize({ width: 1280, height: 900 });
    const [send, form] = await page.evaluate(() => [document.querySelector('[data-meetup-send]').getBoundingClientRect().width, document.querySelector('[data-meetup-form]').getBoundingClientRect().width]);
    assert.ok(send < form * 0.6, 'content-width Send'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the form open'); pass();
    if (output) await page.screenshot({ path: output + '/meetup-form-1280.png' });
    await page.click('[data-meetup-send]');
    const sent = page.locator('[data-meetup][data-meetup-state=pending]').last();
    await sent.waitFor();
    assert.equal(await sent.locator('[data-meetup-status]').innerText(), 'Waiting for a reply'); pass();
    assert.match(await sent.locator('[data-meetup-when]').innerText(), /10:30 am · 1 hour$/); pass();
    const webId = await sent.getAttribute('data-meetup');
    assert.equal((await answer('ada', webId, 'accept')).status, 200);
    const accepted = page.locator(`[data-meetup="${webId}"][data-meetup-state=accepted]`);
    await accepted.waitFor({ timeout: 15000 }); pass(); // live, without a reload
    assert.equal(await accepted.locator('[data-meetup-safety]').getAttribute('href'), `/me/meeting-safety?meetup=${webId}`, 'offered, never started'); pass();
    assert.equal(await sql(`SELECT count(*) FROM meeting_safety_sessions s JOIN accounts a ON a.id = s.member_id WHERE a.email = '${members.me.email}'`), '0', 'no meeting safety started'); pass();
    const [download] = await Promise.all([page.waitForEvent('download'), accepted.locator('[data-meetup-calendar]').click()]);
    const ics = require('node:fs').readFileSync(await download.path(), 'utf8');
    assert.ok(download.suggestedFilename().endsWith('.ics') && ics.includes('BEGIN:VEVENT') && ics.includes('SUMMARY:Coffee with Fictional MTW ada') && ics.includes('LOCATION:Fictional Cafe\\, Norwood'), ics); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the cards'); pass();
    if (output) await page.screenshot({ path: output + '/meetup-card-1280.png' });
    // D488 (issue 711): I'm meeting someone opens with the meet-up's date, start, finish and place filled in; only its two
    // members can read it for that (anyone else gets 404), and nothing starts until the member submits.
    assert.equal((await call(tokens.eve, `/api/meetups/${webId}`)).status, 404, 'not a party: 404'); pass();
    const one = await call(tokens.me, `/api/meetups/${webId}`);
    assert.deepEqual([one.status, one.body.state, one.body.venue, one.body.durationMinutes, one.body.note, one.body.withName], [200, 'accepted', 'Fictional Cafe, Norwood', 60, null, null]); pass();
    assert.equal((await call(tokens.ada, `/api/meetups/${webId}`)).status, 200, 'the other member too'); pass();
    await Promise.all([page.waitForURL(url => url.pathname === '/me/meeting-safety'), accepted.locator('[data-meetup-safety]').click()]);
    await page.waitForSelector('[data-meeting-prefilled=meetup]');
    const dayText = day.toISOString().slice(0, 10);
    assert.deepEqual([await page.inputValue('#meeting-start'), await page.inputValue('#meeting-end'), await page.inputValue('#meeting-place')],
      [`${dayText}T10:30`, `${dayText}T11:30`, 'Fictional Cafe, Norwood'], 'date, start, finish and place filled in'); pass();
    await page.fill('#meeting-place', 'Fictional Cafe, Norwood (front tables)');
    assert.equal(await page.inputValue('#meeting-place'), 'Fictional Cafe, Norwood (front tables)', 'still editable'); pass();
    assert.equal(await sql(`SELECT count(*) FROM meeting_safety_sessions s JOIN accounts a ON a.id = s.member_id WHERE a.email = '${members.me.email}'`), '0', 'prefilled, not started'); pass();
    if (output) { await page.locator('[data-meeting-plan-form]').scrollIntoViewIfNeeded(); await page.screenshot({ path: output + '/meeting-safety-prefilled-1280.png' }); }
    // Someone else's meet-up (or an unknown id) leaves the usual defaults.
    await page.goto(web + `/me/meeting-safety?meetup=${crypto.randomUUID()}`);
    await page.waitForSelector('[data-meeting-prefilled=none]');
    assert.equal(await page.inputValue('#meeting-place'), '', 'no place without a meet-up'); pass();
    // PR 730 review: an accepted meet-up beyond the 30-day safety window fills nothing in and says to come back nearer the day.
    const farId = crypto.randomUUID(), farMsg = crypto.randomUUID();
    await sql(`WITH src AS (SELECT conversation_id, mode_id, proposer_account_id p, recipient_account_id r FROM meetups WHERE id = '${webId}'),
      msg AS (INSERT INTO messages (id, conversation_id, sender_account_id, kind, body, sent_at, meetup_id) SELECT '${farMsg}', conversation_id, p, 'Meetup', '', now() - interval '1 day', '${farId}' FROM src RETURNING id)
      INSERT INTO meetups (id, conversation_id, message_id, mode_id, proposer_account_id, recipient_account_id, category, venue, starts_at, duration_minutes, status, created_at)
      SELECT '${farId}', conversation_id, '${farMsg}', mode_id, p, r, 'coffee', 'Fictional Far Cafe', now() + interval '40 days', 60, 'Accepted', now() - interval '1 day' FROM src`);
    await page.goto(web + `/me/meeting-safety?meetup=${farId}`);
    assert.match(await page.locator('[data-meeting-prefilled=too-far]').innerText(), /more than 30 days away\. Come back closer to the day/); pass();
    assert.equal(await page.inputValue('#meeting-place'), '', 'nothing filled in for a far meet-up'); pass();
    await page.goto(web + '/me/meetups');
    await page.waitForSelector('[data-meetups=ready]');
    assert.equal(await page.locator(`[data-meetups-section=upcoming] [data-meetups-row="${webId}"]`).count(), 1); pass();
    for (const width of [390, 320]) { await page.setViewportSize({ width, height: 844 }); assert.deepEqual(await page.evaluate(audit), [], 'My meet-ups at ' + width); pass(); }
    if (output) await page.screenshot({ path: output + '/meetups-390.png', fullPage: true });
    // PR 583 review: a state change never brings back a card hidden for me.
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready]');
    const hiddenId = await page.locator('li[data-message-kind=meetup]', { has: page.locator(`[data-meetup="${webId}"]`) }).getAttribute('data-message');
    await page.click(`[data-message-menu="${hiddenId}"]`);
    await page.click(`[data-hide="${hiddenId}"]`);
    await page.locator(`li[data-message="${hiddenId}"]`).waitFor({ state: 'detached' });
    assert.equal((await answer('ada', webId, 'cancel')).status, 200);
    await page.waitForTimeout(4000);
    assert.equal(await page.locator(`li[data-message="${hiddenId}"]`).count(), 0, 'stays hidden after Ada calls it off'); pass();
    // PR 583 review: staff removing a note while the chat is open keeps the card and its controls, live.
    const root = await rootAdminToken(browser);
    const adm = await createStaff('mtw-adm');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    const st = await staffToken(browser, adm); await call(st, '/api/session');
    // PR 583 review: twenty earlier plans with 120-character non-ASCII venues (escaped in JSON) still fit the report's evidence.
    const wide = '架'.repeat(120);
    await sql(`WITH src AS (SELECT conversation_id, mode_id, recipient_account_id p, proposer_account_id r FROM meetups WHERE id = '${second.id}'),
      ids AS (SELECT gen_random_uuid() mid, gen_random_uuid() eid, g FROM generate_series(1, 20) g),
      msg AS (INSERT INTO messages (id, conversation_id, sender_account_id, kind, body, sent_at, meetup_id)
        SELECT mid, conversation_id, p, 'Meetup', '', now() - g * interval '1 millisecond', eid FROM ids, src RETURNING id)
      INSERT INTO meetups (id, conversation_id, message_id, mode_id, proposer_account_id, recipient_account_id, category, venue, starts_at, status, created_at)
      SELECT eid, conversation_id, mid, mode_id, p, r, 'coffee', '${wide}', now() + interval '30 days', 'Withdrawn', now() - g * interval '1 second' FROM ids, src`);
    r = await propose('ada', chat, { ...plan, startsAt: soon(20), note: 'Fictional note to remove' });
    const liveId = r.body.meetup.id, liveMessage = r.body.id;
    const liveCard = page.locator(`[data-meetup="${liveId}"]`);
    await liveCard.locator('[data-meetup-note]', { hasText: 'Fictional note to remove' }).waitFor({ timeout: 15000 });
    const liveReport = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'message', subjectId: liveMessage, category: 'harassment', text: null, block: false } });
    assert.equal(liveReport.status, 201, JSON.stringify(liveReport.body)); pass();
    assert.equal((await caseEvidence(root, liveReport.body.id, 'meetup-plan')).filter(x => x.toUpperCase().includes('U67B6') && x.length < 8192).length, 20, 'one bounded item per wide plan'); pass();
    const liveCase = await sql(`SELECT case_id FROM reports WHERE id = '${liveReport.body.id}'`);
    const source = (await call(st, `/api/admin/cases/${liveCase}/content-sources`)).body.find(x => x.reportId === liveReport.body.id && x.field === 'message' && x.messageId === liveMessage);
    assert.equal(source?.text, 'Fictional note to remove', 'the note is offered for removal'); pass();
    const removal = await call(st, `/api/admin/cases/${liveCase}/content-removals`, { method: 'POST', body: { commandId: crypto.randomUUID(), reportId: source.reportId, field: 'message', modeId: null, messageId: liveMessage, expectedSourceSha256: source.sha256, reason: 'Fictional note review' } });
    assert.equal(removal.status, 200, JSON.stringify(removal.body));
    await liveCard.locator('[data-meetup-note]', { hasText: 'Removed by Swoovr.' }).waitFor({ timeout: 15000 }); pass();
    assert.equal(await liveCard.locator('[data-meetup-accept]').count(), 1, 'the controls stay, without a reload'); pass();
    await liveCard.locator('[data-meetup-accept]').click();
    await page.locator(`[data-meetup="${liveId}"][data-meetup-state=accepted]`).waitFor({ timeout: 15000 }); pass();
    assert.equal(await liveCard.locator('[data-meetup-note]').innerText(), 'Removed by Swoovr.', 'answering never brings the note back'); pass();
    // Issue 586 (D444): the place is offered for removal on its own; removing it shows "Removed by Swoovr." everywhere and
    // calls the plan off, accepted (this one) or pending.
    const places = async (report, kase = liveCase) => (await call(st, `/api/admin/cases/${kase}/content-sources`)).body.filter(x => x.reportId === report && x.field === 'meetup-venue');
    const removePlace = (report, place, kase = liveCase) => call(st, `/api/admin/cases/${kase}/content-removals`, { method: 'POST', body: { commandId: crypto.randomUUID(), reportId: report, field: 'meetup-venue', modeId: null, messageId: place.messageId, expectedSourceSha256: place.sha256, reason: 'Fictional place review' } });
    const livePlace = (await places(liveReport.body.id)).find(x => x.messageId === liveMessage);
    assert.equal(livePlace?.text, plan.venue, 'the place is offered for removal'); pass();
    assert.equal((await call(st, `/api/admin/cases/${liveCase}/content-removals`, { method: 'POST', body: { commandId: crypto.randomUUID(), reportId: liveReport.body.id, field: 'meetup-venue', modeId: null, messageId: crypto.randomUUID(), expectedSourceSha256: livePlace.sha256, reason: 'Fictional place review' } })).status, 404, 'only a plan in the report'); pass();
    const placeRemoval = await removePlace(liveReport.body.id, livePlace);
    assert.equal(placeRemoval.status, 200, JSON.stringify(placeRemoval.body)); pass();
    await page.locator(`[data-meetup="${liveId}"][data-meetup-state=cancelled]`).waitFor({ timeout: 15000 }); pass();
    assert.equal(await liveCard.locator('[data-meetup-venue]').innerText(), 'Removed by Swoovr.'); pass();
    assert.equal(await liveCard.locator('[data-meetup-calendar]').count(), 0, 'no calendar file for a called-off plan'); pass();
    assert.deepEqual([(await card('me', liveId))?.venue, (await card('me', liveId))?.state], ['Removed by Swoovr.', 'cancelled']); pass();
    const listed = (await call(tokens.me, '/api/me/meetups')).body.find(m => m.id === liveId);
    assert.equal(listed?.venue, 'Removed by Swoovr.', 'My meet-ups shows the removed text'); pass();
    assert.equal(await sql(`SELECT venue FROM meetups WHERE id = '${liveId}'`), '', 'the original place is gone from the plan'); pass();
    const sealed = (await call(st, `/api/admin/cases/${liveCase}/content-removals/${placeRemoval.body.removalId ?? placeRemoval.body.id}`)).body;
    assert.equal(sealed?.text, plan.venue, 'sealed evidence keeps the original'); pass();
    assert.equal((await places(liveReport.body.id)).some(x => x.messageId === liveMessage), false, 'not offered twice'); pass();
    // A pending invitation: called off too.
    r = await propose('ada', chat, { ...plan, startsAt: soon(21), venue: 'Fictional Pending Place' });
    const pendingReport = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'message', subjectId: r.body.id, category: 'harassment', text: null, block: false } });
    assert.equal(pendingReport.status, 201);
    const pendingCase = await sql(`SELECT case_id FROM reports WHERE id = '${pendingReport.body.id}'`);
    const pendingPlace = (await places(pendingReport.body.id, pendingCase)).find(x => x.messageId === r.body.id);
    assert.equal((await removePlace(pendingReport.body.id, pendingPlace, pendingCase)).status, 200); pass();
    assert.deepEqual([(await card('ada', r.body.meetup.id))?.venue, (await card('ada', r.body.meetup.id))?.state], ['Removed by Swoovr.', 'cancelled']); pass();
    // D491 (issue 712, Q204 A): Swoovr places. Typing in Where offers listed and claimed places with the place mark (teal or
    // violet), never retired ones; a picked place gives the card, the calendar file and the safety pre-fill its full address
    // (copied when sent), and isn't sent to text screening. Free text works as before. Fictional places, seeded in SQL.
    await sql(`UPDATE meetups SET status = 'Withdrawn' WHERE conversation_id = '${chat}' AND status = 'Pending'`);
    const tag = Date.now().toString(36), listedId = crypto.randomUUID(), claimedId = crypto.randomUUID(), retiredId = crypto.randomUUID();
    const seed = (id, name, status, line1) => sql(`INSERT INTO swoovr_places (id, name, name_key, kind, address_line1, suburb, suburb_key, state, postcode, country_code, status, added_by, added_at, updated_by, updated_at)
      VALUES ('${id}', '${name}', lower('${name}'), 'Cafe', '${line1}', 'Norwood', 'norwood', 'SA', '5067', 'AU', '${status}', gen_random_uuid(), now(), gen_random_uuid(), now())`);
    await seed(listedId, `Fictional Placecafe ${tag}`, 'Listed', '7 Fictional St');
    await seed(claimedId, `Fictional Placebar ${tag}`, 'Claimed', '9 Fictional St');
    await seed(retiredId, `Fictional Placegone ${tag}`, 'Retired', '1 Fictional St');
    assert.equal((await propose('me', chat, { ...plan, venue: 'ignored', placeId: retiredId })).status, 400, 'a retired place cannot be chosen'); pass();
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready]');
    await page.click('[data-attach]'); await page.click('[data-attach-meetup]');
    await page.waitForSelector('[data-meetup-form]');
    await page.click('label:has([data-meetup-category=coffee])');
    await page.locator('[data-meetup-venue-input]').pressSequentially(`fictional place`, { delay: 20 });
    await page.waitForSelector(`[data-meetup-place="${listedId}"]`);
    assert.equal(await page.locator(`[data-meetup-place="${retiredId}"]`).count(), 0, 'retired places are never offered'); pass();
    assert.equal(await page.locator(`[data-meetup-place="${listedId}"] [data-place-mark]`).getAttribute('data-place-mark'), 'listed', 'teal mark: added by Swoovr'); pass();
    assert.equal(await page.locator(`[data-meetup-place="${claimedId}"] [data-place-mark]`).getAttribute('data-place-mark'), 'claimed', 'violet mark: run by the business'); pass();
    const fills = await page.evaluate(([a, b]) => [a, b].map(id => getComputedStyle(document.querySelector(`[data-meetup-place="${id}"] .badge-bird`)).fill), [listedId, claimedId]);
    assert.notEqual(fills[0], fills[1], 'two different colours'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the place list open'); pass();
    if (output) await page.screenshot({ path: output + '/meetup-place-search-1280.png' });
    await page.click(`[data-meetup-place="${listedId}"]`);
    assert.match(await page.locator('[data-meetup-place-picked]').innerText(), /7 Fictional St, Norwood SA 5067, Australia/); pass();
    // Issue 816: the floating "Where" label sits above the picked place, never over its name (the same 22px offset as typed
    // text, so line boxes may touch by a fraction of a pixel).
    const [label, name] = await page.evaluate(() => ['[data-meetup-where] > label', '[data-meetup-place-picked] strong']
      .map(s => { const r = document.querySelector(s).getBoundingClientRect(); return { top: r.top, bottom: r.bottom }; }));
    assert.ok(label.bottom <= name.top + 1, `the Where label (bottom ${label.bottom}) clears the picked name (top ${name.top})`); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with a place picked'); pass();
    if (output) await page.screenshot({ path: output + '/meetup-place-picked-1280.png' });
    // D528 (issue 823): the picked place's information card, from Swoovr's own record (staff-entered details; fictional).
    // Unknown details are left out; no ratings, reviews or owner details; hours are the venue's local time.
    await sql(`UPDATE swoovr_places SET time_zone = 'Australia/Adelaide', price_level = 'Expensive', phone = '+61 8 8212 5511', phone_e164 = '+61882125511', phone_country_code = '+61',
      phone_area_code = '8', phone_subscriber = '8212 5511', website = 'https://placecafe.example.test',
      opening_hours = '{"days":[{"day":"monday","state":"closed"},{"day":"friday","state":"open","intervals":[{"opens":"12:00:00","closes":"02:00:00","nextDay":true}]}]}'::jsonb WHERE id = '${listedId}'`);
    // D532 (issue 828): the place's cover photo, uploaded by staff with a credit, checked (flagged here, so photo review approves it)
    // and only then on the member card with its credit. Fictional photo. Root uploads, so the Admin can approve (four-eyes).
    const canvas = await browser.newPage();
    const coverBytes = await synthetic(canvas, { kind: 'gradient', seed: 828, width: 800, height: 600, type: 'image/jpeg' }); await canvas.close();
    const coverForm = new FormData(); coverForm.append('file', new Blob([coverBytes], { type: 'image/jpeg' }), 'fictional-cover.jpg');
    coverForm.append('alt', 'The front of the fictional café'); coverForm.append('credit', 'Photo: Fictional Studio');
    const coverPut = await fetch(`${api}/api/admin/swoovr-places/${listedId}/cover`, { method: 'PUT', body: coverForm, headers: { 'Swoovr-Version': '2026-10-28', Authorization: 'Bearer ' + root } });
    assert.equal(coverPut.status, 202, await coverPut.text()); pass();
    assert.equal((await call(tokens.me, `/api/swoovr-places/${listedId}`)).body.cover ?? null, null, 'no cover before it passes'); pass();
    assert.equal((await call(st, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    let coverMedia = null;
    for (let i = 0; i < 90 && !coverMedia; i++) {
      coverMedia = await sql(`SELECT p.media_id FROM swoovr_place_photos p JOIN media_items m ON m.id = p.media_id WHERE p.place_id = '${listedId}' AND m.status = 'Uncertain'`) || null;
      if (!coverMedia) await new Promise(r => setTimeout(r, 500));
    }
    assert.ok(coverMedia, 'the cover waits for photo review');
    assert.equal((await call(st, `/api/admin/media/${coverMedia}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_FALSE_POSITIVE' } })).status, 200); pass();
    const coverCard = (await call(tokens.me, `/api/swoovr-places/${listedId}`)).body.cover;
    assert.deepEqual([coverCard?.altText, coverCard?.attribution], ['The front of the fictional café', 'Photo: Fictional Studio'], 'the member card has the approved cover'); pass();
    await page.click(`[data-meetup-place-details="${listedId}"]`);
    const inline = page.locator(`[data-place-info="${listedId}"][data-place-info-state=ready]`);
    await inline.waitFor();
    assert.equal(await page.getAttribute(`[data-meetup-place-details="${listedId}"]`, 'aria-expanded'), 'true'); pass();
    assert.deepEqual([await inline.locator('[data-place-info-price]').getAttribute('data-place-info-price'), await inline.locator('[data-place-info-phone]').getAttribute('href'),
      await inline.locator('[data-place-info-website]').getAttribute('href')], ['expensive', 'tel:+61882125511', 'https://placecafe.example.test/'], 'price, phone and website'); pass();
    assert.match(await inline.locator('[data-place-info-day=friday]').innerText(), /12:00.*2:00.*next day/i, 'overnight Friday'); pass();
    assert.match(await inline.locator('[data-place-info-day=monday]').innerText(), /Closed/); pass();
    assert.match(await inline.locator('[data-place-info-day=tuesday]').innerText(), /Not known/, 'unknown is never closed'); pass();
    assert.match(await inline.locator('[data-place-info-zone]').innerText(), /Australia\/Adelaide/); pass();
    const shownCover = inline.locator('[data-place-info-cover] img');
    await shownCover.waitFor();
    assert.ok(await shownCover.evaluate(img => img.complete ? img.naturalWidth > 0 : new Promise(r => { img.onload = () => r(img.naturalWidth > 0); img.onerror = () => r(false); })), 'the cover photo loads'); pass();
    assert.equal(await shownCover.getAttribute('alt'), 'The front of the fictional café'); pass();
    assert.equal(await inline.locator('[data-place-info-credit]').innerText(), 'Photo: Fictional Studio', 'the credit is shown with the photo'); pass();
    assert.doesNotMatch(await inline.innerText(), /rating|review|★|owner/i, 'no ratings, reviews or owner details'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the place card open in the form'); pass();
    if (output) await page.screenshot({ path: output + '/meetup-place-info-form-1280.png' });
    // Merge chain (3 December 2026): a claimed place's card shows its cover and the violet claimed mark together (D531 + D532).
    await page.click(`[data-meetup-place-details="${listedId}"]`);
    await sql(`UPDATE swoovr_places SET status = 'Claimed' WHERE id = '${listedId}'`);
    await page.click(`[data-meetup-place-details="${listedId}"]`);
    const claimedCard = page.locator(`[data-place-info="${listedId}"][data-place-info-state=ready]`);
    await claimedCard.waitFor();
    assert.equal(await claimedCard.locator('[data-place-info-kind]').evaluate(e => e.previousElementSibling?.getAttribute('data-place-mark') ?? e.parentElement.querySelector('[data-place-mark]')?.getAttribute('data-place-mark')), 'claimed', 'claimed mark on the card'); pass();
    assert.equal(await claimedCard.locator('[data-place-info-cover] img').count(), 1, 'the cover still shows on a claimed place'); pass();
    await sql(`UPDATE swoovr_places SET status = 'Listed' WHERE id = '${listedId}'`);
    await page.click(`[data-meetup-place-details="${listedId}"]`);
    assert.equal(await page.locator(`[data-place-info="${listedId}"]`).count(), 0, 'hidden again'); pass();
    await page.fill('[data-meetup-date]', day.toISOString().slice(0, 10));
    await page.fill('[data-meetup-time]', '10:30');
    await page.click('[data-meetup-send]');
    const placed = page.locator('[data-meetup][data-meetup-state=pending]').last();
    await placed.waitFor();
    assert.equal(await placed.locator('[data-meetup-venue]').innerText(), `Fictional Placecafe ${tag}`); pass();
    assert.equal(await placed.locator('[data-meetup-address]').innerText(), '7 Fictional St, Norwood SA 5067, Australia', 'the card shows the address'); pass();
    const placedId = await placed.getAttribute('data-meetup');
    // D528: the sent invitation's "Place details" opens the card in a dialog; Escape closes it and focus goes back.
    await placed.locator(`[data-meetup-place-details="${listedId}"]`).click();
    const dialog = page.locator('[data-member-dialog=place]');
    await dialog.locator(`[data-place-info="${listedId}"][data-place-info-state=ready]`).waitFor();
    assert.equal(await dialog.locator('[role=dialog] h2').innerText(), `Fictional Placecafe ${tag}`); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the place dialog open'); pass();
    for (const [theme, width] of [['light', 1280], ['dark', 1280], ['light', 390], ['dark', 390]]) {
      await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
      const fits = await dialog.evaluate(d => { const r = d.querySelector('[role=dialog]').getBoundingClientRect(); return r.left >= 0 && r.right <= window.innerWidth + 1; });
      assert.ok(fits, `the place dialog fits (${theme} ${width})`); pass();
      if (output) await page.screenshot({ path: `${output}/meetup-place-info-${theme}-${width}.png` });
    }
    await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 1280, height: 900 });
    await page.keyboard.press('Escape');
    await dialog.waitFor({ state: 'detached' });
    assert.equal(await page.evaluate(() => document.activeElement?.hasAttribute('data-meetup-place-details')), true, 'focus back on Place details'); pass();
    // A place retired since has no card; the invitation keeps its copy.
    await sql(`UPDATE swoovr_places SET status = 'Retired' WHERE id = '${listedId}'`);
    assert.equal((await call(tokens.me, `/api/swoovr-places/${listedId}`)).status, 404, 'a retired place has no card'); pass();
    await placed.locator(`[data-meetup-place-details="${listedId}"]`).click();
    await dialog.locator('[data-place-info-gone]').waitFor(); pass();
    await page.keyboard.press('Escape'); await dialog.waitFor({ state: 'detached' });
    await sql(`UPDATE swoovr_places SET status = 'Listed' WHERE id = '${listedId}'`);
    assert.deepEqual(await sql(`SELECT place_id || '|' || place_address FROM meetups WHERE id = '${placedId}'`), `${listedId}|7 Fictional St, Norwood SA 5067, Australia`, 'the place and its address are kept with the invitation'); pass();
    assert.equal(await sql(`SELECT count(*) FROM text_harm_intent WHERE source_id = '${placedId}'`), '0', 'a Swoovr place is not sent to text screening'); pass();
    // Editing the place later doesn't change the invitation already sent.
    await sql(`UPDATE swoovr_places SET address_line1 = '8 Fictional St' WHERE id = '${listedId}'`);
    assert.equal((await card('ada', placedId)).address, '7 Fictional St, Norwood SA 5067, Australia', 'copied when sent'); pass();
    // PR 740 review: suggesting a new time at the same place keeps the address the form showed, not the edited record.
    const sameTime = await call(tokens.ada, `/api/meetups/${placedId}/suggest`, { method: 'POST', body: { category: 'coffee', venue: 'ignored', startsAt: soon(4), durationMinutes: null, note: null, placeId: listedId } });
    assert.equal(sameTime.status, 201, JSON.stringify(sameTime.body));
    assert.deepEqual([sameTime.body.meetup.venue, sameTime.body.meetup.address], [`Fictional Placecafe ${tag}`, '7 Fictional St, Norwood SA 5067, Australia'], 'the same place keeps its copy'); pass();
    const placedAgain = sameTime.body.meetup.id;
    assert.equal((await answer('me', placedAgain, 'accept')).status, 200);
    const placedAccepted = page.locator(`[data-meetup="${placedAgain}"][data-meetup-state=accepted]`);
    await placedAccepted.waitFor({ timeout: 15000 });
    const [placeFile] = await Promise.all([page.waitForEvent('download'), placedAccepted.locator('[data-meetup-calendar]').click()]);
    const placeIcs = require('node:fs').readFileSync(await placeFile.path(), 'utf8');
    assert.ok(placeIcs.includes(`LOCATION:Fictional Placecafe ${tag}\\, 7 Fictional St\\, Norwood SA 5067\\, Australia`), placeIcs); pass();
    if (output) await page.screenshot({ path: output + '/meetup-place-card-1280.png' });
    await Promise.all([page.waitForURL(url => url.pathname === '/me/meeting-safety'), placedAccepted.locator('[data-meetup-safety]').click()]);
    await page.waitForSelector('[data-meeting-prefilled=meetup]');
    assert.equal(await page.inputValue('#meeting-place'), `Fictional Placecafe ${tag}, 7 Fictional St, Norwood SA 5067, Australia`, 'the safety pre-fill has the full address'); pass();
    assert.equal((await answer('me', placedAgain, 'cancel')).status, 200);
    await context.close();
    console.log(`PASS: private meet-ups (issue 545), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
