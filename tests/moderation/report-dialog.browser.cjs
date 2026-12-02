// D487 (issue 719, DEFAULT): one report dialog everywhere. Report in a chat's header and on a message's menu opens the same
// dialog as a profile's Report member (no panel in the thread, no extra Report step). Its help is international (the
// member's country's checked number or none, a link to their Safety & Support), one sentence per line and full width. Sending
// shows the report's reference, and the reporter gets one "we've received your report" note in the notification centre per
// report, opening Account standing and never naming the reported member. D499 (#86): images picked in the dialog upload at
// once and show their state, can be removed with the keyboard, go with the report, are never readable by the reported member
// or returned to the reporter as anything but a state, and appear on the staff case with their state. D518 (Q213): an image
// that couldn't be used still goes in the request, the API silently leaves it out, and the dialog says only "Couldn't be
// used". Issue 840 (D537): "Pretending to be me" on a profile offers its photos to tick (ids only), says no ID is needed, joins
// the open case, seals the named photo, and staff find it under the queue's Impersonation filter. Owned local stack; every
// person is fictional and every image synthetic.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, admin, caseEvidence, createMember, createStaff, memberToken, staffToken, rootAdminToken, fillStaffOtp, cli, call, matchReady, sql } = require('../auth/local-tokens.cjs');
const { synthetic, upload } = require('../media/synthetic-images.cjs');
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
    await page.waitForFunction(() => document.querySelectorAll('[data-report-category]').length > 1, null, { timeout: 10000 }); pass();
    // Issue 819: step 1 of 3 is the reason, one row each, with the help underneath.
    assert.equal(await page.getAttribute(`${dialog} [data-report-form]`, 'data-report-step'), '1'); pass();
    assert.equal((await page.textContent(`${dialog} [data-report-step-count]`)).trim(), 'Step 1 of 3'); pass();
    assert.equal(await page.isVisible(`${dialog} #report-text`), false, 'the note waits for step 2'); pass();
    assert.equal(await page.locator(`${dialog} select`).count(), 0, 'no drop-down'); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-emergency]`, 'data-report-emergency'), 'none', 'still waiting on the safety lookup'); pass();
    assert.equal(await page.textContent(`${dialog} [data-report-emergency]`), "If you're in immediate danger, contact your local emergency services now."); pass();
    // Choosing a reason moves straight on (before the lookup answers), its heading takes focus, and Back keeps the choice.
    await page.click(`${dialog} [data-report-category=spam]`);
    await page.waitForSelector(`${dialog} [data-report-form][data-report-step="2"]`); pass();
    await page.waitForFunction(d => document.activeElement?.matches(`${d} [data-report-step-details] .report-step-title`), dialog); pass();
    assert.equal(await page.isVisible(`${dialog} #report-text`), true, 'reporting is ready before the lookup'); pass();
    await page.click(`${dialog} [data-report-step-details] [data-report-back]`);
    await page.waitForSelector(`${dialog} [data-report-form][data-report-step="1"]`); pass();
    assert.equal(await page.getAttribute(`${dialog} [data-report-category=spam]`, 'aria-pressed'), 'true', 'the chosen reason stays marked'); pass();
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
    await page.click(`${dialog} [data-report-category=spam]`);
    await page.fill(`${dialog} #report-text`, 'Fictional report note');
    // Q212 (D517, #758): report images only while Reports__Attachments__Enabled is on. run-owned sets it, as locally and in
    // UAT (D321), unless SWOOVR_OWNED_REPORT_IMAGES=0; production stays off until the notice that mentions them is in force.
    const imagesOn = process.env.Reports__Attachments__Enabled === 'true';
    const reasons = await call(tokens.me, '/api/report-categories');
    assert.ok(reasons.body.length > 0 && reasons.body.every(c => c.attachments === imagesOn), 'every reason says whether images can be added'); pass();
    if (!imagesOn) {
      assert.equal(await page.locator(`${dialog} [data-report-images], ${dialog} [data-report-image-input]`).count(), 0, 'no image picker while report images are off'); pass();
      const unknown = '00000000-0000-4000-8000-000000000086';
      assert.equal((await call(tokens.me, '/api/me/report-attachments', { method: 'POST', body: {} })).status, 404, 'no upload'); pass();
      assert.equal((await call(tokens.me, `/api/me/report-attachments/${unknown}`)).status, 404); pass();
      assert.equal((await call(tokens.me, `/api/me/report-attachments/${unknown}`, { method: 'DELETE' })).status, 404); pass();
      const named = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'conversation', subjectId: chat, category: 'spam', block: false, attachmentIds: [unknown] } });
      assert.deepEqual([named.status, named.body?.code], [400, 'report-attachment-invalid'], 'a report naming images is refused, neutrally'); pass();
      // The report itself still goes without them.
      await page.click(`${dialog} [data-report-next]`);
      await page.waitForSelector(`${dialog} [data-report-form][data-report-step="3"]`);
      await page.click(`${dialog} [data-report-send]`);
      await page.waitForSelector(`${dialog} [data-report=sent]`); pass();
      const sentWithout = await page.getAttribute(`${dialog} [data-report-done]`, 'data-report-reference');
      assert.equal(await sql(`SELECT count(*) FROM report_attachments a JOIN reports r ON r.id = a.report_id WHERE r.support_reference = '${sentWithout}'`), '0'); pass();
      await context.close();
      console.log(`PASS: report dialog with report images off (Q212, D517), ${passed} checks.`);
      return;
    }
    // D499 (#86): optional images. Two are picked (uploaded at once, each with its own state), one is removed with the
    // keyboard, and the other goes with the report. Synthetic images only.
    assert.equal(await page.textContent(`${dialog} [data-report-images-privacy]`), "Only Swoovr's safety team sees these images, never the person you're reporting."); pass();
    assert.equal((await page.textContent(`${dialog} label[for=report-images]`)).trim(), 'Add images (up to 3)'); pass();
    const images = [await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 86, label: 'SWOOVR REPORT IMAGE' }), await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 87, label: 'SWOOVR REPORT IMAGE' })];
    await page.setInputFiles(`${dialog} [data-report-image-input]`, [{ name: 'fictional-evidence.jpg', mimeType: 'image/jpeg', buffer: images[0] }, { name: 'fictional-extra.jpg', mimeType: 'image/jpeg', buffer: images[1] }]);
    await page.waitForFunction(d => document.querySelectorAll(`${d} [data-report-image]`).length === 2
      && [...document.querySelectorAll(`${d} [data-report-image]`)].every(c => c.dataset.reportImageState !== 'uploading'), dialog, { timeout: 30000 }); pass();
    assert.ok((await page.$$eval(`${dialog} [data-report-image]`, cs => cs.map(c => c.dataset.reportImageState))).every(s => s === 'checking' || s === 'ready'), 'each shows checking or ready'); pass();
    assert.ok(await page.$eval(`${dialog} [data-report-image] img`, i => i.src.startsWith('data:image/jpeg')), "the reporter's own preview, made in the browser"); pass();
    await page.focus(`${dialog} [data-report-image]:nth-child(2) [data-report-image-remove]`);
    await page.keyboard.press('Enter');
    await page.waitForFunction(d => document.querySelectorAll(`${d} [data-report-image]`).length === 1, dialog); pass();
    assert.match(await page.textContent(`${dialog} [data-report-images-status]`), /fictional-extra\.jpg removed\./, 'the status region says so'); pass();
    await page.waitForSelector(`${dialog} [data-report-image][data-report-image-state=ready]`, { timeout: 90000 }); pass();
    assert.equal((await page.textContent(`${dialog} [data-report-image] .report-image-state`)).trim(), 'Ready'); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-images-1440.png' });
    // Step 3: the chosen reason, the block offer and Send.
    await page.click(`${dialog} [data-report-next]`);
    await page.waitForSelector(`${dialog} [data-report-form][data-report-step="3"]`); pass();
    assert.equal((await page.textContent(`${dialog} [data-report-summary] strong`)).trim(), 'Spam'); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-send-1440.png' });
    await page.click(`${dialog} [data-report-send]`);
    await page.waitForSelector(`${dialog} [data-report=sent]`); pass();
    const reference = await page.getAttribute(`${dialog} [data-report-done]`, 'data-report-reference');
    assert.match(reference, REFERENCE, 'the API returned the reference'); pass();
    assert.equal((await page.locator(`${dialog} [data-report-done] p`).first().textContent()).trim(), `Thanks. We've received your report (${reference}).`); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-sent-1440.png' });
    const reportId = await sql(`SELECT id FROM reports WHERE support_reference = '${reference}'`);
    assert.equal(await sql(`SELECT subject_ref FROM reports WHERE id = '${reportId}'`), sent.body.id, 'the message was attached'); pass();
    // D499: exactly the kept image went with the report (the owned API screens with the labelled simulation, which flags
    // every image: the reporter reads ready, staff read flagged; the clean pass is covered by the persistence checks); the removed one is gone and in no report.
    const imageId = await sql(`SELECT media_id FROM report_attachments WHERE report_id = '${reportId}'`);
    assert.match(imageId, /^[0-9a-f-]{36}$/, 'one image linked'); pass();
    assert.equal(await sql(`SELECT count(*) FROM media_items WHERE account_id = (SELECT reporter_account_id FROM reports WHERE id = '${reportId}') AND purpose = 'report-evidence' AND removed_at IS NOT NULL`), '1', 'the removed one'); pass();
    assert.equal(await sql(`SELECT purpose || ':' || status || ':' || split_part(object_key, '/', 1) FROM media_items WHERE id = '${imageId}'`), 'report-evidence:Uncertain:reports'); pass();
    // Privacy: the reporter gets its state only; the reported member can't read it, list it or open it on the case.
    const own = await call(tokens.me, `/api/me/report-attachments/${imageId}`);
    assert.deepEqual([own.status, Object.keys(own.body).sort().join(',')], [200, 'id,state'], 'state only, never a link'); pass();
    assert.equal((await call(tokens.ada, `/api/me/report-attachments/${imageId}`)).status, 404); pass();
    const caseId = await sql(`SELECT case_id FROM reports WHERE id = '${reportId}'`);
    for (const t of [tokens.ada, tokens.me])
      assert.equal((await call(t, `/api/admin/media/${imageId}/case-view`, { method: 'POST', body: { caseId, purpose: 'Fictional check' } })).status, 403, 'no member opens it'); pass();
    assert.equal((await call(tokens.me, '/api/me/photos')).body.photos.some(p => p.id === imageId), false, "never in the reporter's library"); pass();
    // Staff: the case lists the image with its state and opens it only through the case view with a purpose.
    const root = await rootAdminToken(browser);
    const staffer = await createStaff('rpd-adm');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: staffer.email, role: 'admin' } })).status, 201);
    const staffTk = await staffToken(browser, staffer); await call(staffTk, '/api/session');
    const detail = await call(staffTk, `/api/admin/cases/${caseId}`);
    assert.deepEqual(detail.body.reports.find(r => r.id === reportId).attachments, [{ mediaId: imageId, position: 1, state: 'flagged' }]); pass();
    const view = await call(staffTk, `/api/admin/media/${imageId}/case-view`, { method: 'POST', body: { caseId, purpose: 'Fictional check of a report image' } });
    assert.equal(view.status, 200); pass();
    assert.match(view.body.link, /\.case\./); pass();
    const staffPage = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    await staffPage.goto(admin + '/sign-in');
    await staffPage.fill('#username', staffer.email); await staffPage.fill('#password', staffer.password); await staffPage.click('#kc-login');
    await fillStaffOtp(staffPage, staffer); await staffPage.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
    await staffPage.goto(admin + `/cases/${caseId}`);
    await staffPage.waitForSelector(`[data-report="${reportId}"] [data-report-attachment="${imageId}"][data-attachment-state=flagged]`); pass();
    assert.ok((await staffPage.$$eval('[data-case-photo-form] option', os => os.map(o => o.value))).includes(imageId), 'it can be opened with a purpose'); pass();
    if (output) await staffPage.screenshot({ path: output + '/report-dialog-staff-case-1440.png', fullPage: true });
    // Kept signed in for the impersonation checks at the end (issue 840).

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
    await page.click('[data-member-dialog=report] [data-report-category=spam]'); // images are on step 2
    assert.equal(await page.getAttribute('[data-member-dialog=report] [data-report-serious]', 'href'), `/me/safety/report?type=profile&id=${pid.ada}`); pass();
    // PR 757 review: picking 11 files at once never breaks the picker: it says "up to 3" and adds 3.
    const many = await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 88, width: 320, height: 240, label: 'SWOOVR MANY' });
    // Screening may announce "ready" right after, so every text the status region shows is recorded.
    await page.waitForSelector('[data-member-dialog=report] [data-report-image-input]', { state: 'attached' });
    await page.evaluate(() => { window.__reportStatuses = [];
      new MutationObserver(() => { const region = document.querySelector('[data-member-dialog=report] [data-report-images-status]'); if (region) window.__reportStatuses.push(region.textContent); })
        .observe(document.body, { childList: true, characterData: true, subtree: true }); });
    await page.setInputFiles('[data-member-dialog=report] [data-report-image-input]', Array.from({ length: 11 }, (_, i) => ({ name: `fictional-${i + 1}.jpg`, mimeType: 'image/jpeg', buffer: many })));
    await page.waitForFunction(() => document.querySelectorAll('[data-member-dialog=report] [data-report-image]').length === 3
      && [...document.querySelectorAll('[data-member-dialog=report] [data-report-image]')].every(c => c.dataset.reportImageState !== 'uploading'), null, { timeout: 60000 }); pass();
    assert.ok((await page.evaluate(() => window.__reportStatuses)).includes('Up to 3 images per report.'), 'the limit is announced'); pass();
    assert.equal(await page.isDisabled('[data-member-dialog=report] [data-report-image-input]'), true, 'full: no more can be picked'); pass();
    await page.setViewportSize({ width: 390, height: 844 });
    if (output) await page.screenshot({ path: output + '/report-dialog-profile-390.png' });
    await page.keyboard.press('Escape');
    await page.goto(web + `/chats/${chat}`);
    await page.waitForSelector('[data-conversation=ready] [data-message]');
    await page.click('[data-report-conversation]');
    await page.waitForSelector(`${dialog} [data-report-form]`);
    if (output) await page.screenshot({ path: output + '/report-dialog-chat-390.png' });
    // D518 (Q213): an image that couldn't be used still goes in the request (the API silently leaves it out), and the dialog says
    // only "Couldn't be used". The upload is made to read "checking" and its state reads wait until the test marks it removed, so
    // the owned screening can't decide it first; the API then reads it as unusable, exactly as it would a blocked one.
    // The chat's dialog is open (390 px wide). Close it so the route is in place before the upload.
    await page.keyboard.press('Escape');
    await page.waitForSelector(dialog, { state: 'detached' });
    let releaseState, unusableId;
    const stateHeld = new Promise(resolve => { releaseState = resolve; });
    await page.route('**/api/me/report-attachments**', async route => {
      if (route.request().method() === 'POST') {
        const response = await route.fetch();
        const body = await response.json();
        unusableId = body.id;
        await route.fulfill({ response, json: { ...body, state: 'checking' } });
      } else { if (route.request().method() === 'GET') await stateHeld; await route.continue().catch(() => {}); }
    });
    await page.click('[data-report-conversation]');
    await page.waitForSelector(`${dialog} [data-report-form]`);
    await page.click(`${dialog} [data-report-category=spam]`);
    await page.waitForSelector(`${dialog} [data-report-form][data-report-step="2"]`);
    const unusable = await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 89, label: 'SWOOVR UNUSABLE' });
    await page.setInputFiles(`${dialog} [data-report-image-input]`, [{ name: 'fictional-unusable.jpg', mimeType: 'image/jpeg', buffer: unusable }]);
    await page.waitForSelector(`${dialog} [data-report-image][data-report-image-state=checking]`, { timeout: 30000 });
    assert.match(unusableId, /^[0-9a-f-]{36}$/);
    await sql(`UPDATE media_items SET removed_at = now() WHERE id = '${unusableId}'`);
    releaseState();
    await page.waitForSelector(`${dialog} [data-report-image][data-report-image-state=unusable]`, { timeout: 15000 }); pass();
    assert.equal((await page.textContent(`${dialog} [data-report-image] .report-image-state`)).trim(), "Couldn't be used", 'the same words as any image that couldn\'t be used'); pass();
    assert.equal((await page.textContent(`${dialog} [data-report-images-status]`)).trim(), "fictional-unusable.jpg couldn't be used.", 'and nothing says why'); pass();
    await page.click(`${dialog} [data-report-next]`);
    await page.waitForSelector(`${dialog} [data-report-form][data-report-step="3"]`);
    const [submitted] = await Promise.all([
      page.waitForRequest(r => r.url().endsWith('/api/reports') && r.method() === 'POST'),
      page.click(`${dialog} [data-report-send]`),
    ]);
    assert.deepEqual(submitted.postDataJSON().attachmentIds, [unusableId], 'the request still carries the unusable image'); pass();
    await page.waitForSelector(`${dialog} [data-report=sent]`); pass(); // the report still goes
    const leftOutReport = await sql(`SELECT id FROM reports WHERE support_reference = '${await page.getAttribute(`${dialog} [data-report-done]`, 'data-report-reference')}'`);
    assert.equal(await sql(`SELECT count(*) FROM report_attachments WHERE report_id = '${leftOutReport}' OR media_id = '${unusableId}'`), '0', 'silently left out'); pass();
    await page.unroute('**/api/me/report-attachments**');

    // Issue 840 (D537): "Pretending to be me" from ada's profile. The dialog offers the photos the profile shows (ids only,
    // nothing uploaded), says no ID is needed and that ada won't learn who reported; the API takes only ada's own shown
    // photos; staff find the case under the Impersonation filter and can open the named photo with a purpose; ada hears nothing.
    assert.equal((await call(root, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    const shown = await upload(api + '/api/me/photos', await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 840, label: 'SWOOVR PROFILE PHOTO' }), { token: tokens.ada });
    assert.equal(shown.status, 202);
    const photoId = shown.body.id;
    for (let n = 0; n < 150 && !['Uncertain', 'Passed'].includes(await sql(`SELECT status FROM media_items WHERE id = '${photoId}'`)); n++) await new Promise(r => setTimeout(r, 200));
    if (await sql(`SELECT status FROM media_items WHERE id = '${photoId}'`) === 'Uncertain')
      assert.equal((await call(root, `/api/admin/media/${photoId}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_STANDARD' } })).status, 200);
    assert.equal((await call(tokens.ada, '/api/me/photos/placement', { method: 'PUT', body: { scope: 'friends', mediaIds: [photoId], mainMediaId: photoId } })).status, 200);
    const reasonsNow = (await call(tokens.me, '/api/report-categories')).body;
    assert.deepEqual(reasonsNow.filter(c => c.photoClaims).map(c => c.id), ['impersonating-me', 'my-photos', 'impersonating-other'], 'the three dedicated reasons take photos'); pass();
    assert.equal(reasonsNow.find(c => c.id === 'fake').label, 'Fake profile'); pass();
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(web + `/people/${pid.ada}`);
    await page.waitForSelector('[data-person=ready] [data-person-photos]', { timeout: 20000 });
    await page.click('[data-safety-menu]'); await page.click('[data-report-open]');
    const rd = '[data-member-dialog=report]';
    await page.waitForSelector(`${rd} [data-report-category=impersonating-me]`); pass();
    await page.click(`${rd} [data-report-category=spam]`);
    await page.waitForSelector(`${rd} [data-report-form][data-report-step="2"]`);
    assert.equal(await page.locator(`${rd} [data-report-photo-claims], ${rd} [data-report-no-id]`).count(), 0, 'no photo step on other reasons'); pass();
    await page.click(`${rd} [data-report-step-details] [data-report-back]`);
    await page.click(`${rd} [data-report-category=impersonating-me]`);
    await page.waitForSelector(`${rd} [data-report-photo-claims="1"]`); pass();
    assert.equal((await page.textContent(`${rd} [data-report-photo-claims] legend`)).trim(), 'Which photos are of you? (optional)'); pass();
    assert.deepEqual((await page.$$eval(`${rd} [data-report-no-id] p`, ps => ps.map(p => p.textContent.trim()))), ["You don't need to send any ID.", 'If we need more, Swoovr support will ask you.']); pass();
    assert.match(await page.textContent(`${rd} [data-report-photo-claims]`), /They won't be told who reported them or which photos you chose\./); pass();
    assert.equal(await page.getAttribute(`${rd} [data-report-photo-claim="${photoId}"] input`, 'aria-label'), 'Photo 1 of 1'); pass();
    await page.focus(`${rd} [data-report-photo-claim="${photoId}"] input`);
    await page.keyboard.press('Space');
    await page.waitForSelector(`${rd} [data-report-photo-claim="${photoId}"][data-chosen=true]`); pass();
    const fit = await page.evaluate(d => { const box = document.querySelector(`${d} [data-report-form]`).getBoundingClientRect(); return [...document.querySelectorAll(`${d} [data-report-photo-claim]`)].every(t => t.getBoundingClientRect().right <= box.right + 1); }, rd);
    assert.ok(fit, 'the tiles stay inside the dialog'); pass();
    if (output) await page.screenshot({ path: output + '/report-dialog-impersonation-light-1440.png' });
    await page.emulateMedia({ colorScheme: 'dark' });
    if (output) await page.screenshot({ path: output + '/report-dialog-impersonation-dark-1440.png' });
    await page.setViewportSize({ width: 390, height: 844 });
    if (output) await page.screenshot({ path: output + '/report-dialog-impersonation-dark-390.png' });
    await page.emulateMedia({ colorScheme: 'light' });
    if (output) await page.screenshot({ path: output + '/report-dialog-impersonation-light-390.png' });
    // The API refuses photos on another reason, and photos that aren't ada's shown ones, with one neutral answer.
    const someoneElse = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'profile', subjectId: pid.ada, category: 'spam', block: false, photoIds: [photoId] } });
    assert.deepEqual([someoneElse.status, someoneElse.body?.code], [400, 'invalid-report'], 'no photos on other reasons'); pass();
    const notHers = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'profile', subjectId: pid.ada, category: 'my-photos', block: false, photoIds: [imageId] } });
    assert.deepEqual([notHers.status, notHers.body?.code], [400, 'invalid-report'], "only the reported member's shown photos"); pass();
    const casesBefore = await sql(`SELECT count(*) FROM moderation_cases WHERE subject_account_id = (SELECT account_id FROM member_profiles WHERE public_id = '${pid.ada}')`);
    await page.click(`${rd} [data-report-next]`);
    await page.waitForSelector(`${rd} [data-report-form][data-report-step="3"]`);
    assert.equal((await page.textContent(`${rd} [data-report-summary] strong`)).trim(), 'Pretending to be me'); pass();
    const [impersonationRequest] = await Promise.all([page.waitForRequest(r => r.url().endsWith('/api/reports') && r.method() === 'POST'), page.click(`${rd} [data-report-send]`)]);
    assert.deepEqual(impersonationRequest.postDataJSON().photoIds, [photoId], 'the ticked photo goes by id'); pass();
    await page.waitForSelector(`${rd} [data-report=sent]`); pass();
    const impersonationRef = await page.getAttribute(`${rd} [data-report-done]`, 'data-report-reference');
    const impersonationReport = await sql(`SELECT id FROM reports WHERE support_reference = '${impersonationRef}'`);
    assert.equal(await sql(`SELECT category_id || ':' || priority FROM reports WHERE id = '${impersonationReport}'`), 'impersonating-me:High'); pass();
    assert.equal(await sql(`SELECT count(*) FROM moderation_cases WHERE subject_account_id = (SELECT account_id FROM member_profiles WHERE public_id = '${pid.ada}')`), casesBefore, 'the repeat report joins the open case'); pass();
    assert.equal(await sql(`SELECT case_id FROM reports WHERE id = '${impersonationReport}'`), caseId, 'the same case as the earlier reports'); pass();
    assert.equal(await sql(`SELECT count(*) FROM case_evidence WHERE report_id = '${impersonationReport}' AND kind = 'claimed-photos' AND snapshot IS NULL AND '${photoId}' = ANY(media_ids)`), '1', 'sealed, with the media id on the reference'); pass();
    const claimedSnapshot = (await caseEvidence(staffTk, impersonationReport, 'claimed-photos'))[0];
    assert.ok(claimedSnapshot.includes(`"photo":"${photoId}"`) && !claimedSnapshot.includes(members.me.email), 'staff read the photo id, nothing about the reporter'); pass();
    assert.equal(await sql(`SELECT count(*) FROM sanctions WHERE account_id = (SELECT account_id FROM member_profiles WHERE public_id = '${pid.ada}')`), '0', 'no sanction from reports alone'); pass();
    assert.equal(((await call(tokens.ada, '/api/me/notifications')).body.items || []).filter(n => n.kind === 'reportReceived').length, 0, 'ada hears nothing'); pass();
    assert.equal(((await call(tokens.ada, '/api/me/notices')).body || []).length, 0, 'and has no notice'); pass();
    // Staff: the queue's Impersonation filter finds the case; only an admin opens the named photo, with a purpose.
    const queue = (await call(staffTk, '/api/admin/cases')).body;
    assert.equal(queue.find(c => c.id === caseId)?.impersonation, true, 'the case is marked'); pass();
    assert.equal((await call(tokens.me, `/api/admin/media/${photoId}/case-view`, { method: 'POST', body: { caseId, purpose: 'Fictional' } })).status, 403, 'no member opens it'); pass();
    assert.equal((await call(staffTk, `/api/admin/media/${photoId}/case-view`, { method: 'POST', body: { caseId, purpose: 'Fictional impersonation check' } })).status, 200, 'the admin on the case does'); pass();
    const staffView = staffPage;
    await staffView.goto(admin + '/cases?reason=impersonation');
    await staffView.waitForSelector(`[data-case="${caseId}"] [data-case-impersonation]`); pass();
    await staffView.goto(admin + `/cases/${caseId}`);
    await staffView.waitForSelector('p[data-case-impersonation]'); pass();
    assert.ok((await staffView.$$eval('[data-case-photo-form] option', os => os.map(o => o.value))).includes(photoId), 'the named photo can be opened with a purpose'); pass();
    if (output) await staffView.screenshot({ path: output + '/report-dialog-impersonation-staff-1440.png', fullPage: true });
    await staffView.close();
    // Safety & Support: members are pointed to the profile's reasons; a signed-out visitor (or non-member) to Swoovr support.
    await page.goto(web + '/safety');
    await page.waitForSelector('[data-safety-impersonation=member]'); pass();
    const outside = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const visitor = await outside.newPage();
    await visitor.goto(web + '/safety');
    await visitor.waitForSelector('[data-safety-impersonation=support]'); pass();
    assert.deepEqual(await visitor.$$eval('[data-safety-impersonation] p', ps => ps.map(p => p.textContent.trim())),
      ['Is someone on Swoovr pretending to be you or using your photos?', 'Tell Swoovr support through Report to Swoovr.', "You don't need to send any ID.", 'If we need more, Swoovr support will ask you.']); pass();
    if (output) await visitor.screenshot({ path: output + '/safety-impersonation-signed-out-1440.png', fullPage: true });
    await visitor.setViewportSize({ width: 390, height: 844 }); await visitor.emulateMedia({ colorScheme: 'dark' });
    if (output) await visitor.screenshot({ path: output + '/safety-impersonation-signed-out-dark-390.png', fullPage: true });
    await outside.close();
    await context.close();
    console.log(`PASS: report dialog and report-received note (D487, issue 719), with impersonation reporting (issue 840), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
