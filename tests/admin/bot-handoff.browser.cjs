// Issue 771 (stage 2) for issue 768 (D510): Admin → Bot conversations end to end. A member passes a question to the Swoovr team
// from an official bot's fallback. Then:
// - a Support staff member (OTP sign-in) sees it in the queue without its text, opens it (the question is shown), claims it
//   and replies with Resolve;
// - the member's chat shows the reply labelled "Swoovr team" (never the bot), with the usual message notification;
// - a second Support member can't take an item someone else claimed;
// - a block cancels an open one.
// - Issue 769 (D511): an Admin's Bot insights page shows counts only for the scenario (small counts as "Fewer than 5"), no
//   message text or member names, and Support is refused; "Draft a flow answer from this question" on a resolved question
//   adds a [REVIEW] draft step (never published) and links to the flow editor's draft.
// - D527 (issue 860), with Bots:Handoff:Conversation:Enabled on (the runner's default): the request is a chat window; a
//   member's follow-up appears in it while the page is open (the stamp poll, which isn't a sensitive view) with no bot card in
//   the chat; Release puts a claimed request back in the queue unassigned and the next person sees the whole history; the
//   member's Close request closes it.
// - D541 (issue 893): the queue shows rows only; a row opens the request on its own page (/bot-conversations/{id}), a chat
//   window with the member's bubbles on the left and the team's on the right, scrolled to the newest message when it opens and
//   when one comes in; an old ?id= link is sent there; a resolved or cancelled request opens read-only (locked, no forms but
//   the D511 draft action).
// Desktop and 390 px screenshots of the Admin pages. The owned runner switches Bots:Handoff:Enabled on for this suite.
// Every person and bot is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, web, createStaff, createMember, memberToken, elevatedRootToken, fillStaffOtp, matchReady, call, cli, sql, claims } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;

(async () => {
  assert.equal(process.env.Bots__Handoff__Enabled, 'true', 'run with Bots:Handoff:Enabled on (the owned runner sets it for this suite)');
  const CONVERSATION = process.env.Bots__Handoff__Conversation__Enabled === 'true';
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
  const until = async (what, read, timeout = 30000) => {
    for (const end = Date.now() + timeout; ; await sleep(250)) { const value = await read(); if (value) return value; if (Date.now() > end) throw new Error('Timed out: ' + what); }
  };
  try {
    const root = await elevatedRootToken(browser);
    const sup = await createStaff('bh-sup'), sup2 = await createStaff('bh-sup2'), adm = await createStaff('bh-adm');
    for (const staff of [sup, sup2]) assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: staff.email, role: 'support' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    const made = await call(root, '/api/admin/bots', { method: 'POST', body: { displayName: 'Fictional Handoff Guide', modes: ['dating'], markets: ['adelaide'], welcome: 'Hi, I am a fictional Swoovr guide.' } });
    assert.equal(made.status, 201);
    const botId = made.body.id, botPid = await sql(`SELECT public_id FROM member_profiles WHERE account_id='${botId}'`);
    const member = await createMember('bh-mem');
    await cli('beta', 'add', member.email);
    const token = await memberToken(browser, member);
    assert.equal((await call(token, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Handoff Member', homeCityId: ADELAIDE } })).status, 200);
    await call(token, '/api/me/modes/dating', { method: 'PUT', body: { enabled: true, visible: true } });
    await matchReady(token);
    const memberId = await sql(`SELECT id FROM accounts WHERE subject='${claims(token).sub}'`);
    assert.equal((await call(token, '/api/requests', { method: 'POST', body: { to: botPid, mode: 'dating' } })).body.status, 'accepted');
    const chat = (await call(token, '/api/conversations')).body.find(c => c.person.id === botPid).id;

    // The member's side through the API (bot-chat-web covers it on the page): unknown text, Ask the Swoovr team, Yes.
    const newestCard = async node => until('card ' + node, async () => {
      const id = await sql(`SELECT message_id FROM bot_cards WHERE conversation_id='${chat}' AND node_id='${node}' AND superseded_at IS NULL AND chosen_at IS NULL ORDER BY created_at DESC LIMIT 1`);
      return id || null;
    });
    const choose = async (card, optionId) => assert.equal((await call(token, `/api/conversations/${chat}/bot-cards/${card}/select`, { method: 'POST', body: { optionId } })).status, 201);
    const ask = async question => {
      assert.equal((await call(token, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: question } })).status, 201);
      await choose(await newestCard('fallback'), 'ask-team');
      await choose(await newestCard('escalation'), 'share');
      return until('the handoff', async () => (await sql(`SELECT id FROM bot_handoffs WHERE conversation_id='${chat}' AND status='Pending'`)) || null);
    };
    const question = 'Can I change the fictional email address on my account';
    const first = await ask(question); pass();

    const signIn = async staff => {
      const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', staff.email); await page.fill('#password', staff.password); await page.click('#kc-login');
      await fillStaffOtp(page, staff); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return page;
    };
    const submit = async (page, selector) => { await Promise.all([page.waitForLoadState('load'), page.click(selector)]); await page.waitForLoadState('networkidle'); };

    // Support: the queue lists it without the question; opening it shows the question.
    const page = await signIn(sup);
    await page.goto(admin + '/'); await page.locator('#sidebar-home [data-nav-bot-conversations]').waitFor();
    // Issue 813: Waiting items show as a count on Bot conversations and as an Overview tile, so Support notices them.
    const waiting = Number(await sql(`SELECT count(*) FROM bot_handoffs WHERE status='Pending'`));
    assert.ok(waiting >= 1); pass();
    assert.equal(Number(await page.locator('#sidebar-home [data-nav-bot-conversations-count]').getAttribute('data-nav-bot-conversations-count')), waiting, 'the navigation count'); pass();
    assert.equal(Number(await page.locator('[data-bot-handoffs-waiting]').getAttribute('data-bot-handoffs-waiting')), waiting, 'the Overview tile'); pass();
    assert.ok(!(await page.textContent('#sidebar-home')).includes(question) && !(await page.textContent('main')).includes(question), 'a count only, never the question'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-handoff-waiting-count-1440.png` });
    await page.click('#sidebar-home [data-nav-bot-conversations]'); await page.locator(`tr[data-handoff="${first}"]`).waitFor(); pass();
    assert.equal(await page.locator(`tr[data-handoff="${first}"]`).getAttribute('data-handoff-status'), 'pending'); pass();
    assert.ok(!(await page.textContent('main')).includes(question), 'the list never shows the question'); pass();
    assert.match(await page.textContent(`tr[data-handoff="${first}"]`), /Fictional Handoff Member[\s\S]*Fictional Handoff Guide[\s\S]*Dating[\s\S]*Waiting/); pass();
    assert.equal(await page.locator('[data-handoff-detail], [data-handoff-thread], [data-handoff-reply-form]').count(), 0, 'the queue shows rows only, no conversation'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-handoff-queue-rows-1440.png`, fullPage: true });
    // A click anywhere on the row opens the request's own page.
    await page.click(`tr[data-handoff="${first}"] td:nth-child(3)`); await page.locator(`[data-handoff-detail="${first}"]`).waitFor();
    assert.equal(new URL(page.url()).pathname, `/bot-conversations/${first}`, 'the request has its own page'); pass();
    assert.equal(await page.locator('table[data-handoffs]').count(), 0, 'and the page is the conversation only'); pass();
    assert.equal((await page.textContent('[data-handoff-question]')).trim(), question, 'opening it shows the question'); pass();
    assert.equal(await sql(`SELECT count(*) > 0 FROM sensitive_access_log WHERE resource='bot-handoff' AND resource_id='${first}'`), 't', 'the read is in the sensitive-access log'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor at 1440'); pass();
    assert.equal(await page.locator('.handoff-chat-head [data-op="handoff-claim"]').count(), 1, 'the actions are in the header'); pass();
    assert.equal(await page.locator('[data-handoff-detail] [data-op="handoff-resolve"], [data-handoff-detail] [data-op="handoff-cancel"]').count(), 2); pass();
    if (output) await page.screenshot({ path: `${output}/bot-handoff-detail-1440.png`, fullPage: true });

    // Claim, then reply with Resolve.
    await submit(page, '[data-op="handoff-claim"]');
    assert.equal(await page.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-handoff-detail-status]').getAttribute('data-handoff-detail-status'), 'assigned'); pass();
    // Issue 813: a claimed item is no longer Waiting, so the count drops (and disappears at zero).
    const handoffPage = page.url();
    await page.goto(admin + '/'); await page.locator('[data-bot-handoffs-tile]').waitFor();
    assert.equal(Number(await page.getAttribute('[data-bot-handoffs-waiting]', 'data-bot-handoffs-waiting')), waiting - 1, 'the tile drops after a claim'); pass();
    assert.equal(await page.locator('#sidebar-home [data-nav-bot-conversations-count]').count(), waiting - 1 > 0 ? 1 : 0, 'no count at zero'); pass();
    await page.goto(handoffPage); await page.locator(`[data-handoff-detail="${first}"]`).waitFor();
    if (CONVERSATION) {
      // D527: the member writes again while the page is open; it appears in the thread without a reload, the bot sends nothing.
      const before = await sql(`SELECT count(*) FROM messages WHERE conversation_id='${chat}' AND sender_account_id='${botId}'`);
      const followUp = 'Also, will my fictional matches be told';
      const views = () => sql(`SELECT count(*) FROM sensitive_access_log WHERE resource='bot-handoff' AND resource_id='${first}' AND action='view'`);
      const viewsBefore = Number(await views());
      await page.evaluate(() => { window.__sameDocument = true; });
      assert.equal((await call(token, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: followUp } })).status, 201);
      await page.locator('[data-handoff-line="member"]', { hasText: followUp }).waitFor({ timeout: 30000 }); pass();
      assert.equal(await page.evaluate(() => window.__sameDocument === true), true, 'it came in without reloading the page'); pass();
      // D541: the thread scrolls to the new message.
      await until('scrolled to the newest message', () => page.evaluate(() => { const s = document.querySelector('[data-handoff-scroll]'); return s.scrollTop + s.clientHeight >= s.scrollHeight - 2; })); pass();
      assert.equal(await sql(`SELECT count(*) FROM messages WHERE conversation_id='${chat}' AND sender_account_id='${botId}'`), before, 'no bot reply or card in the chat'); pass();
      // The stamp is asked every 8 seconds; only the one fetch that brought the message in is a read of the request.
      await sleep(17000);
      assert.equal(Number(await views()), viewsBefore + 1, 'polling the stamp is not a view; bringing the message in is one'); pass();
      if (output) await page.screenshot({ path: `${output}/bot-handoff-thread-1440.png`, fullPage: true });
    }
    const reply ='Hi, this is the fictional Swoovr team. You can change your email in Me → Account.';
    await page.fill('[data-handoff-reply]', reply);
    // D555 (Q224.3 A): quick links from a fixed list of Swoovr pages; no URL box, no files.
    await page.click('[data-handoff-link-picker] summary');
    const offered = await page.locator('[data-handoff-link-option]').evaluateAll(es => es.map(e => e.value));
    assert.ok(offered.includes('support-new') && offered.includes('safety') && offered.every(k => !k.includes('/')), 'fixed Swoovr pages only'); pass();
    assert.equal(await page.locator('[data-handoff-reply-form] input[type=file], [data-handoff-reply-form] input[type=url]').count(), 0, 'staff send text and links only'); pass();
    await page.check('[data-handoff-link-option="safety"]');
    await page.check('[data-handoff-link-option="support-new"]');
    await page.check('[data-handoff-reply-form] input[name=resolve]');
    const sentFrom = await sql('SELECT now()');
    await submit(page, '[data-op="handoff-reply"]');
    assert.equal(await page.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-handoff-detail-status]').getAttribute('data-handoff-detail-status'), 'resolved'); pass();
    assert.equal(await page.locator('[data-handoff-reply-form]').count(), 0, 'a resolved item takes no more replies'); pass();
    // D541: it stays on its page, read-only and clearly locked; the team's reply is on the right, the member's question on the left.
    assert.equal(await page.getAttribute('[data-handoff-detail]', 'data-handoff-locked'), 'true'); pass();
    assert.equal(await page.locator('[data-op^="handoff-"]:not([data-op="handoff-draft"])').count(), 0, 'no claim, release, resolve, cancel or reply'); pass();
    assert.match(await page.textContent('[data-handoff-locked-note]'), /Resolved .*\. This conversation is locked\./); pass();
    assert.ok(await page.evaluate(() => {
      const q = document.querySelector('[data-handoff-line="question"]').getBoundingClientRect(), t = [...document.querySelectorAll('[data-handoff-line="team"]')].at(-1).getBoundingClientRect();
      return q.left < t.left && t.right > q.right;
    }), 'member on the left, Swoovr team on the right'); pass();
    assert.ok(await page.evaluate(() => { const s = document.querySelector('[data-handoff-scroll]'); return s.scrollTop + s.clientHeight >= s.scrollHeight - 2; }), 'opened at the newest message'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor on a locked request'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-handoff-locked-1440.png`, fullPage: true });
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE target_id='${first}' AND detail LIKE '%fictional%'`), '0', 'no text in the audit'); pass();

    // The member: the reply is in the chat as "Swoovr team" (never the bot), with the message notification.
    // One Message notification per chat, brought up to date (and unread) by the reply.
    assert.equal(await sql(`SELECT count(*) FROM notifications WHERE account_id='${memberId}' AND kind='Message' AND subject_id='${chat}' AND updated_at >= '${sentFrom}' AND read_at IS NULL`), '1', 'the member is notified'); pass();
    assert.ok((await call(token, '/api/me/notifications')).body.unreadChats >= 1, 'the chat is unread'); pass();
    const items = (await call(token, `/api/conversations/${chat}/messages`)).body.items;
    const staffReply = items.find(m => m.kind === 'staffReply');
    assert.ok(staffReply && staffReply.text === reply && staffReply.mine === false, 'the reply arrives as a staffReply'); pass();
    assert.deepEqual(staffReply.links, ['support-new', 'safety'], 'with its links, in the offered order'); pass();
    const memberPage = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
    await memberPage.goto(web + '/account/sign-in?intro=done');
    await memberPage.fill('#username', member.email); await memberPage.fill('#password', member.password);
    await Promise.all([memberPage.waitForURL(web + '/explore'), memberPage.click('#kc-login')]);
    await memberPage.goto(`${web}/chats/${chat}`); await memberPage.waitForSelector('[data-conversation=ready]');
    const bubble = memberPage.locator(`[data-message="${staffReply.id}"]`);
    assert.equal((await bubble.locator('[data-staff-reply]').textContent()).trim(), 'Swoovr team'); pass();
    assert.match(await bubble.locator('.visually-hidden').first().textContent(), /^Swoovr team:/, 'the screen-reader name is Swoovr team'); pass();
    assert.ok(!(await bubble.textContent()).includes('Fictional Handoff Guide'), 'never shown as the bot'); pass();
    assert.deepEqual(await bubble.locator('[data-staff-link]').evaluateAll(es => es.map(e => [e.dataset.staffLink, e.getAttribute('href'), e.textContent.trim()])),
      [['support-new', '/me/support/new', 'Open a support request'], ['safety', '/me/safety', 'Safety and support']], 'links open inside Swoovr'); pass();
    if (output) { await bubble.scrollIntoViewIfNeeded(); await memberPage.screenshot({ path: `${output}/bot-handoff-member-reply-1280.png` }); }
    await memberPage.context().close();

    // A second Support member can't take an item someone else claimed.
    const second = await ask(question + ' again');
    // D541: an old ?id= link opens the request's own page.
    await page.goto(`${admin}/bot-conversations?status=open&id=${second}`); await page.locator(`[data-handoff-detail="${second}"]`).waitFor();
    assert.equal(new URL(page.url()).pathname, `/bot-conversations/${second}`, 'an old link is sent to the page'); pass();
    await submit(page, '[data-op="handoff-claim"]');
    assert.equal(await page.locator('[data-handoff-detail-status]').getAttribute('data-handoff-detail-status'), 'assigned'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-handoff-claimed-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Bot conversations reflows at 390px'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor at 390'); pass();
    if (output) { await page.locator('[data-handoff-detail]').scrollIntoViewIfNeeded(); await page.screenshot({ path: `${output}/bot-handoff-390.png`, fullPage: true }); }
    const other = await signIn(sup2);
    await other.goto(`${admin}/bot-conversations/${second}`); await other.locator(`[data-handoff-detail="${second}"]`).waitFor();
    await submit(other, '[data-op="handoff-claim"]');
    assert.equal(await other.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'bot-handoff-not-assignee', 'Support can\'t take it over'); pass();
    assert.equal(await other.locator('[data-handoff-reply-form]').count(), 0, 'and can\'t reply'); pass();
    assert.equal(await sql(`SELECT assignee_id FROM bot_handoffs WHERE id='${second}'`), await sql(`SELECT id FROM accounts WHERE email='${sup.email}' AND realm='Staff'`)); pass();

    // D527: Release puts it back in the queue, unassigned; the next person to claim it sees the whole history.
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`${admin}/bot-conversations/${second}`); await page.locator(`[data-handoff-detail="${second}"]`).waitFor();
    const secondReply = 'A fictional first answer before handing over.';
    await page.fill('[data-handoff-reply]', secondReply); await submit(page, '[data-op="handoff-reply"]');
    assert.equal(await page.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok'); pass();
    await submit(page, '[data-op="handoff-release"]');
    assert.equal(await page.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-handoff-detail-status]').getAttribute('data-handoff-detail-status'), 'pending', 'released to the queue'); pass();
    assert.equal((await page.textContent('[data-handoff-assignee]')).trim(), 'Nobody yet'); pass();
    assert.equal(await sql(`SELECT coalesce(assignee_id::text, 'none') FROM bot_handoffs WHERE id='${second}'`), 'none'); pass();
    await other.goto(`${admin}/bot-conversations?status=open`); await other.locator(`tr[data-handoff="${second}"][data-handoff-status="pending"]`).waitFor(); pass();
    await other.click(`tr[data-handoff="${second}"] a`); await other.locator(`[data-handoff-detail="${second}"]`).waitFor();
    await submit(other, '[data-op="handoff-claim"]');
    assert.equal(await other.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok', 'someone else picks it up'); pass();
    assert.equal((await other.locator('[data-handoff-line="team"]').last().locator('.handoff-text').textContent()).trim(), secondReply, 'and sees the history'); pass();
    assert.equal((await other.textContent('[data-handoff-question]')).trim(), question + ' again'); pass();
    assert.deepEqual(await other.evaluate(audit), [], 'accessibility floor on the chat window'); pass();
    if (output) await other.screenshot({ path: `${output}/bot-handoff-released-claimed-1440.png`, fullPage: true });
    if (CONVERSATION) {
      // The member's Close request closes it; the window shows it closed.
      assert.equal(await sql(`SELECT string_agg(o->>'label', ',') FROM bot_cards, jsonb_array_elements(options::jsonb) o WHERE conversation_id='${chat}' AND node_id='handoff-pending' AND superseded_at IS NULL AND chosen_at IS NULL`), 'Close request'); pass();
      await choose(await newestCard('handoff-pending'), 'cancel-request');
      await until('closed by the member', async () => (await sql(`SELECT status || ':' || cancel_reason FROM bot_handoffs WHERE id='${second}'`)) === 'Cancelled:member'); pass();
      await other.goto(`${admin}/bot-conversations?status=cancelled`); await other.locator(`tr[data-handoff="${second}"]`).waitFor();
      assert.match(await other.textContent(`tr[data-handoff="${second}"]`), /The member closed it/); pass();
      // D541: an old request opens on the same page, locked.
      await other.click(`tr[data-handoff="${second}"] a`); await other.locator(`[data-handoff-detail="${second}"][data-handoff-locked="true"]`).waitFor(); pass();
      assert.equal(await other.locator('[data-handoff-detail] form').count(), 0, 'a closed request has no forms'); pass();
      assert.match(await other.textContent('[data-handoff-locked-note]'), /Cancelled .*\. This conversation is locked\./); pass();
      assert.match(await other.textContent('[data-handoff-detail-status]'), /The member closed it/); pass();
      if (output) await other.screenshot({ path: `${output}/bot-handoff-cancelled-1440.png`, fullPage: true });
    }
    const blocked = CONVERSATION ? await ask(question + ' once more') : second;

    // A block cancels an open one (when the queue is next read).
    assert.equal((await call(token, '/api/blocks', { method: 'POST', body: { profileId: botPid } })).status, 204);
    await page.goto(admin + '/bot-conversations?status=cancelled'); await page.locator(`tr[data-handoff="${blocked}"]`).waitFor(); pass();
    assert.equal(await sql(`SELECT status || ':' || cancel_reason FROM bot_handoffs WHERE id='${blocked}'`), 'Cancelled:closed'); pass();
    // Issue 769 (D511): Bot insights, Admin only. Counts for this bot's scenario: two questions passed on, one resolved, two
    // unanswered, all under 5, so each shows as "Fewer than 5". No message text and no member names anywhere on the page.
    assert.equal(await page.locator('#sidebar-home [data-nav-bot-insights]').count(), 0, 'no Bot insights link for Support'); pass();
    await page.goto(admin + '/bot-insights'); await page.locator('[data-insights=unavailable]').waitFor(); pass();
    const insights = await signIn(adm);
    await insights.goto(admin + '/'); await insights.locator('#sidebar-home [data-nav-bot-insights]').waitFor();
    await insights.click('#sidebar-home [data-nav-bot-insights]'); await insights.locator('[data-insight-totals]').waitFor(); pass();
    // Issue 894: the Summary view: no explanatory text, a tile per total, then per bot, per mode and the top topics.
    assert.equal(await insights.locator('main .ui-page-head p').count(), 0, 'no explanatory text'); pass();
    assert.equal(await insights.locator('[data-insight-view="summary"][aria-current=page]').count(), 1); pass();
    assert.equal(await insights.locator('[data-insight-totals] [data-insight-total]').count(), 8, 'a tile for each total'); pass();
    assert.equal(await insights.locator('tr[data-insight-row]').count(), 0, 'the detail rows wait for All counts'); pass();
    const guideRow = insights.locator('[data-insight-summary="bot"] tr[data-insight-group]', { hasText: 'Fictional Handoff Guide' });
    assert.equal(await guideRow.count(), 1, 'the bot has a summary row'); pass();
    const summed = await guideRow.locator('[data-insight-count]').allInnerTexts();
    assert.ok(summed.every(count => count === 'Fewer than 5' || /^[0-9,]+$/.test(count) && (count === '0' || Number(count.replace(/,/g, '')) >= 5)), 'summaries never show 1 to 4: ' + JSON.stringify(summed)); pass();
    assert.equal(await insights.locator('[data-insight-summary="mode"]').count(), 1); pass();
    assert.deepEqual(await insights.evaluate(audit), [], 'insights summary accessibility floor at 1440'); pass();
    if (output) await insights.screenshot({ path: `${output}/bot-insights-summary-1440.png`, fullPage: true });
    const summaryText = await insights.textContent('main');
    for (const secret of [question, reply, 'Fictional Handoff Member']) assert.ok(!summaryText.includes(secret), 'no message text or member name in the summary: ' + secret);
    pass();
    await insights.setViewportSize({ width: 390, height: 844 });
    assert.ok(await insights.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'the Summary reflows at 390px'); pass();
    if (output) await insights.screenshot({ path: `${output}/bot-insights-summary-390.png`, fullPage: true });
    await insights.setViewportSize({ width: 1440, height: 1000 });
    await insights.click('[data-insight-view="all"]'); await insights.locator('[data-insight-view="all"][aria-current=page]').waitFor();
    const mine = await insights.locator('tr[data-insight-row]').evaluateAll(rows => rows.filter(r => r.cells[0].textContent.trim() === 'Fictional Handoff Guide')
      .map(r => [r.dataset.insightRow, r.cells[1].textContent.trim(), r.cells[5].textContent.trim()]));
    for (const metric of ['fallback', 'handoff-offered', 'handoff-accepted', 'handoff-resolved'])
      assert.ok(mine.some(([m]) => m === metric), `a ${metric} row for the bot`);
    pass();
    assert.ok(mine.filter(([m]) => ['fallback', 'handoff-offered', 'handoff-accepted', 'handoff-resolved'].includes(m)).every(([, mode, count]) => mode === 'Dating' && count === 'Fewer than 5'),
      'the scenario\'s small counts show as Fewer than 5: ' + JSON.stringify(mine)); pass();
    assert.ok(mine.every(([, , count]) => count === 'Fewer than 5' || /^[0-9,]+$/.test(count) && Number(count.replace(/,/g, '')) >= 5), 'never a count from 1 to 4'); pass();
    const shown = await insights.textContent('main');
    for (const secret of [question, question + ' again', reply, 'Fictional Handoff Member']) assert.ok(!shown.includes(secret), 'no message text or member name: ' + secret);
    pass();
    assert.deepEqual(await insights.evaluate(audit), [], 'insights accessibility floor at 1440'); pass();
    if (output) await insights.screenshot({ path: `${output}/bot-insights-1440.png`, fullPage: true });
    await insights.setViewportSize({ width: 390, height: 844 });
    assert.ok(await insights.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Bot insights reflows at 390px'); pass();
    if (output) await insights.screenshot({ path: `${output}/bot-insights-390.png` });
    await insights.setViewportSize({ width: 1440, height: 1000 });

    // Draft a flow answer from the resolved question: a [REVIEW] step in the flow's draft, nothing published, a link to the editor.
    const published = await sql(`SELECT string_agg(id::text, ',' ORDER BY id) FROM bot_flow_versions WHERE status='Published'`);
    await insights.goto(`${admin}/bot-conversations/${first}`); await insights.locator(`[data-handoff-detail="${first}"]`).waitFor();
    await submit(insights, '[data-op="handoff-draft"]');
    assert.equal(await insights.locator('[data-handoff-result]').getAttribute('data-handoff-result'), 'ok'); pass();
    assert.match(await insights.getAttribute('[data-handoff-draft-link]', 'href'), /^\/bots\/flows\/[0-9a-f-]{36}\/draft$/, 'the link opens the flow editor\'s draft'); pass();
    const flowId = (await insights.getAttribute('[data-handoff-draft-link]', 'href')).split('/')[3];
    assert.equal(await sql(`SELECT count(*) FROM bot_flow_versions WHERE flow_id='${flowId}' AND status='Draft' AND graph::text LIKE '%[REVIEW]%' AND graph::text LIKE '%${first}%'`), '1', 'one draft with the marked step, linking to the question'); pass();
    // PR 812 review: the member's words are never copied into the draft, which any Admin can read in the flow editor.
    assert.equal(await sql(`SELECT count(*) FROM bot_flow_versions WHERE graph::text LIKE '%fictional email%'`), '0', 'no question text in any flow'); pass();
    assert.equal(await sql(`SELECT string_agg(id::text, ',' ORDER BY id) FROM bot_flow_versions WHERE status='Published'`), published, 'nothing published'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE target_id='${first}' AND detail LIKE '%fictional%'`), '0', 'no text in the audit'); pass();
    const once = await sql(`SELECT graph::text FROM bot_flow_versions WHERE flow_id='${flowId}' AND status='Draft'`);
    await submit(insights, '[data-op="handoff-draft"]');
    assert.equal(await sql(`SELECT graph::text FROM bot_flow_versions WHERE flow_id='${flowId}' AND status='Draft'`), once, 'running it twice adds one step'); pass();
    console.log(`PASS: admin bot handoff (issue 768, D510; issue 771), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
