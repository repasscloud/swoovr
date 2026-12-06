// Issue 767 (D509): Admin → Bots → Conversation flows. An Admin creates a flow from the small starter, edits its answer text in
// the draft editor, previews it (a dry run that writes nothing), publishes it and sees the version list; an invalid draft can't
// publish; the flow is chosen for a bot in its mode. Support and members are refused. Fictional staff and members only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createStaff, createMember, memberToken, staffToken, elevatedRootToken, fillStaffOtp, call, sql } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const root = await elevatedRootToken(browser);
    const adm = await createStaff('flows-adm'), sup = await createStaff('flows-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const viewer = await createMember('flows-vic');
    const vic = await memberToken(browser, viewer);
    const suffix = Date.now().toString(36);

    // Members, anonymous callers and Support are refused.
    for (const token of [vic, await staffToken(browser, sup)]) { assert.equal((await call(token, '/api/admin/bot-flows')).status, 403); pass(); }
    assert.equal((await call(null, '/api/admin/bot-flows')).status, 401); pass();
    const listed = await call(root, '/api/admin/bot-flows');
    assert.ok(['dating', 'friends', 'activities', 'business'].every(m => listed.body.flows.some(f => f.key === 'starter-' + m)), 'the four starters are listed'); pass();
    // A bot in Dating, to choose the new flow for.
    const bot = await call(root, '/api/admin/bots', { method: 'POST', body: { displayName: 'Fictional Flow Guide ' + suffix, modes: ['dating'], markets: [] } });
    assert.equal(bot.status, 201); pass();

    const signIn = async staff => {
      const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', staff.email); await page.fill('#password', staff.password); await page.click('#kc-login');
      await fillStaffOtp(page, staff); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return page;
    };
    const submit = async (page, locator) => { await Promise.all([page.waitForLoadState('load'), locator.click()]); await page.waitForLoadState('networkidle'); };
    const confirm = async (page, locator) => {
      await locator.click(); const ok = page.locator('dialog.ad-dialog button[value=ok]'); await ok.waitFor();
      // The dialog resubmits the form; wait for the page that answers it, not the one already loaded.
      await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), ok.click()]); await page.waitForLoadState('networkidle');
    };
    const reflows = async (page, label) => {
      await page.setViewportSize({ width: 390, height: 844 });
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), label + ' reflows at 390px'); pass();
      if (output) await page.screenshot({ path: `${output}/${label}-390.png`, fullPage: true });
      await page.setViewportSize({ width: 1440, height: 1000 });
    };

    // The list: linked from Bots and the navigation.
    const page = await signIn(adm);
    await page.goto(admin + '/bots'); await page.locator('[data-bot-flows-link]').click(); await page.locator('[data-bot-flows]').waitFor();
    assert.equal(await page.locator('#sidebar-home [data-nav-bot-flows][aria-current=page]').count(), 1); pass();
    assert.equal(await page.locator('#sidebar-home [data-nav-bots][aria-current=page]').count(), 0); pass();
    // Issue 895: no back link and no instructions; Flows and Bots tabs; a mode filter.
    assert.equal(await page.locator('main .ui-page-head a, main .ui-page-head p').count(), 1, 'only the New flow button in the header'); pass();
    assert.equal(await page.locator('[data-flows-tab="flows"][aria-current=page]').count(), 1); pass();
    await page.goto(admin + '/bots/flows?mode=friends'); await page.locator('[data-flows-mode="friends"][aria-current=page]').waitFor();
    assert.deepEqual(await page.locator('tr[data-flow-key]').evaluateAll(rows => [...new Set(rows.map(r => r.cells[1].textContent.trim()))]), ['Friends'], 'the mode filter'); pass();
    await page.goto(admin + '/bots/flows'); await page.locator('[data-bot-flows]').waitFor();
    const starterRow = page.locator('tr[data-flow-key="starter-dating"]');
    assert.equal(await starterRow.locator('[data-flow-published]').getAttribute('data-flow-published') !== 'none', true); pass();
    if (output) await page.screenshot({ path: `${output}/bot-flows-list-1440.png`, fullPage: true });
    await reflows(page, 'bot-flows-list');

    // New flow from the small starter, then edit the answer's text.
    await Promise.all([page.waitForURL(u => u.search.includes('new=1')), page.locator('[data-flow-new-open]').click()]);
    assert.equal(await page.locator('dialog[data-flow-create-dialog]').evaluate(d => d.matches(':modal')), true, 'New flow is a modal dialog'); pass();
    const create = page.locator('[data-flow-create]');
    await create.locator('input[name=name]').fill('Fictional dating help ' + suffix);
    await create.locator('select[name=mode]').selectOption('dating');
    await submit(page, create.locator('[data-op="create-flow"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-flow-create-dialog]').count(), 0, 'the dialog closes once the flow is created'); pass();
    const flowId = await page.locator('[data-flow-created]').getAttribute('data-flow-created');
    await page.goto(`${admin}/bots/flows/${flowId}/draft`); await page.locator('[data-flow-editor]').waitFor();
    assert.equal(await page.locator('[data-flow-errors]').getAttribute('data-flow-errors'), '0'); pass();
    const answer = 'Fictional answer from the flow editor ' + suffix + '.';
    await page.locator('[data-flow-step="answer"] [data-flow-field="text"]').fill(answer);
    await submit(page, page.locator('[data-op="save"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-flow-step="answer"] [data-flow-field="text"]').inputValue(), answer); pass();
    assert.equal(await sql(`SELECT revision FROM bot_flow_versions WHERE flow_id='${flowId}' AND status='Draft'`), '1'); pass();

    // Add a step and move it up, then remove it (each button saves).
    await submit(page, page.locator('[data-op="add-step"]'));
    assert.equal(await page.locator('[data-flow-steps]').getAttribute('data-flow-steps'), '4'); pass();
    await submit(page, page.locator('[data-flow-step="step-4"] button[value="up-3"]'));
    assert.deepEqual(await page.locator('[data-flow-step]').evaluateAll(n => n.map(x => x.dataset.flowStep)), ['menu', 'answer', 'step-4', 'fallback']); pass();
    await submit(page, page.locator('[data-flow-step="step-4"] button[value="remove-step-2"]'));
    assert.equal(await page.locator('[data-flow-steps]').getAttribute('data-flow-steps'), '3'); pass();

    // Preview: start at the menu, choose the topic, see the edited answer. Nothing is written.
    const counts = `SELECT (SELECT count(*) FROM messages) || ',' || (SELECT count(*) FROM notifications) || ',' || (SELECT count(*) FROM bot_turns) || ',' || (SELECT count(*) FROM audit_entries)`;
    const before = await sql(counts);
    await submit(page, page.locator('[data-op="preview-start"]'));
    assert.equal(await page.locator('[data-flow-preview-line="bot"]').count(), 1); pass();
    await submit(page, page.locator('[data-flow-preview-option="answer"]'));
    const lines = await page.locator('[data-flow-preview-line] .flow-preview-text').allInnerTexts();
    assert.deepEqual(lines.slice(1), ['A first topic', answer]); pass();
    await page.locator('[data-flow-preview-text]').fill('What is the capital of Peru?');
    await submit(page, page.locator('[data-op="preview-send"]'));
    assert.equal(await page.locator('[data-flow-preview-outcome]').getAttribute('data-flow-preview-outcome'), 'fallback'); pass();
    assert.equal(await sql(counts), before, 'preview writes no message, notification, turn or audit'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-flow-draft-1440.png`, fullPage: true });
    await reflows(page, 'bot-flow-draft');

    // Publish (confirmed): the flow page lists version 1 as published.
    await confirm(page, page.locator('[data-op="publish"]'));
    await page.locator('[data-flow-versions]').waitFor();
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'published'); pass();
    assert.equal(await page.locator('tr[data-flow-version="1"]').getAttribute('data-flow-version-status'), 'published'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action='bot.flow-published' AND target_id='${flowId}' AND detail='v1'`), '1'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE target_id='${flowId}' AND detail LIKE '%Fictional%'`), '0', 'the audit never holds copy'); pass();
    if (output) await page.screenshot({ path: `${output}/bot-flow-versions-1440.png`, fullPage: true });
    await reflows(page, 'bot-flow-versions');

    // An invalid draft saves but can't publish.
    await submit(page, page.locator('[data-flow-start-from="1"]'));
    await page.locator('[data-flow-editor]').waitFor();
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'started'); pass();
    await page.locator('[data-flow-step="answer"] [data-flow-field="text"]').fill('');
    await submit(page, page.locator('[data-op="validate"]'));
    assert.notEqual(await page.locator('[data-flow-errors]').getAttribute('data-flow-errors'), '0'); pass();
    assert.ok((await page.locator('[data-flow-error-list] li').allInnerTexts()).some(e => e.includes("node 'answer'")), 'the errors are listed'); pass();
    await confirm(page, page.locator('[data-op="publish"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'invalid-flow'); pass();
    assert.equal(await page.locator('[data-flow-error-list]').count(), 1); pass();
    assert.equal(await sql(`SELECT string_agg(status, ',' ORDER BY number) FROM bot_flow_versions WHERE flow_id='${flowId}'`), 'Published,Draft'); pass();
    // An unfinished import (no steps, empty entry and fallback) still saves, and Add step creates the first step.
    await page.locator('[data-flow-import-json]').fill('{"schema":1,"entry":"","fallback":"","nodes":[]}');
    await submit(page, page.locator('[data-op="import"]'));
    assert.equal(await page.locator('[data-flow-steps]').getAttribute('data-flow-steps'), '0'); pass();
    await submit(page, page.locator('[data-op="add-step"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-flow-steps]').getAttribute('data-flow-steps'), '1'); pass();
    await confirm(page, page.locator('[data-op="discard"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'discarded'); pass();
    assert.equal(await sql(`SELECT count(*) FROM bot_flow_versions WHERE flow_id='${flowId}'`), '1'); pass();

    // Choose the flow for the bot in Dating.
    // Issue 895: on the Bots tab, Change opens a modal dialog with the flows for that mode.
    await page.goto(admin + '/bots/flows'); await page.locator('[data-flows-tab="bots"]').click(); await page.locator('table[data-flow-slots]').waitFor();
    const slot = `${bot.body.id}:dating`;
    assert.equal(await page.locator(`tr[data-flow-slot="${slot}"]`).getAttribute('data-flow-slot-flow'), 'starter'); pass();
    await Promise.all([page.waitForURL(u => u.search.includes('assign=')), page.locator(`[data-flow-slot-change="${slot}"]`).click()]);
    const assign = page.locator(`dialog[data-flow-assign-dialog="${slot}"]`); await assign.waitFor();
    assert.equal(await assign.evaluate(d => d.matches(':modal')), true); pass();
    await assign.locator(`[data-flow-slot-select="${slot}"]`).selectOption(flowId);
    if (output) await page.screenshot({ path: `${output}/bot-flows-assign-1440.png`, fullPage: true });
    await submit(page, assign.locator('[data-op="assign-flow"]'));
    assert.equal(await page.locator('[data-flow-result]').getAttribute('data-flow-result'), 'ok'); pass();
    assert.equal(await page.locator('[data-flow-assign-dialog]').count(), 0, 'the dialog closes once saved'); pass();
    assert.equal(await page.locator(`tr[data-flow-slot="${slot}"]`).getAttribute('data-flow-slot-flow'), flowId); pass();
    // "Used by" is a count; its list opens in a dialog.
    await page.goto(admin + '/bots/flows'); await page.locator('[data-bot-flows]').waitFor();
    assert.equal(await page.locator(`tr[data-flow="${flowId}"] [data-flow-used]`).getAttribute('data-flow-used'), '1'); pass();
    assert.equal(await page.locator(`tr[data-flow="${flowId}"] [data-flow-used-open]`).innerText(), '1 bot'); pass();
    await Promise.all([page.waitForURL(u => u.search.includes('used=')), page.locator(`tr[data-flow="${flowId}"] [data-flow-used-open]`).click()]);
    await page.locator(`dialog[data-flow-used-dialog="${flowId}"] [data-flow-use="${slot}"]`).waitFor(); pass();
    if (output) await page.screenshot({ path: `${output}/bot-flows-used-1440.png`, fullPage: true });
    assert.equal(await sql(`SELECT flow_id FROM bot_flow_assignments WHERE bot_account_id='${bot.body.id}' AND mode_id='dating'`), flowId); pass();

    // Support has no link and no page.
    const supPage = await signIn(sup);
    assert.equal(await supPage.locator('[data-nav-bot-flows]').count(), 0); pass();
    await supPage.goto(admin + '/bots/flows'); await supPage.locator('[data-bot-flows="unavailable"]').waitFor(); pass();
    console.log(`PASS: admin bot flows (issue 767, D509), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
