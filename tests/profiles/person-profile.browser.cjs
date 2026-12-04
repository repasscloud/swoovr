// Issues 446/447: another member's profile seen from a second fictional member, on the owned API/database/storage only.
// Synthetic gradient photos and fictional adults; no real people, no provider calls. Checks the action bar (one primary
// Connect, a Report or block menu), that opening a dialog writes nothing, keyboard focus in and out of each dialog, the
// request flow unchanged through the dialog, and no horizontal overflow at phone and desktop widths.
const assert = require('node:assert/strict'), crypto = require('node:crypto'), fs = require('node:fs/promises'), path = require('node:path'), os = require('node:os');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { createMember, memberToken, elevatedRootToken, cli, call, matchReady, sql, claims, web, api } = require('../auth/local-tokens.cjs');
const { synthetic } = require('../media/synthetic-images.cjs');
const { fileReport } = require('../moderation/report-flow.cjs');
if (!process.env.SWOOVR_TEST_API_BASE || !process.env.SWOOVR_TEST_APP_DATABASE || process.env.Media__Store !== 'local' || !process.env.Media__Local__Path?.startsWith(os.tmpdir())) throw Error('Person profile checks require the owned local media/database runner');
const output = process.env.SWOOVR_SCREENSHOTS;
let checks = 0; const pass = () => checks++;
(async () => {
 const edge = await require('../auth/managed-edge.cjs').managedEdge(chromium);
 try {
  const [owner, viewer] = await Promise.all(['person-profile-owner', 'person-profile-viewer'].map(createMember));
  await cli('beta', 'add', owner.email, viewer.email);
  const a = await memberToken(edge.browser, owner), b = await memberToken(edge.browser, viewer);
  for (const [token, name, about] of [[a, 'Fictional Sam', 'Fictional about text for a profile layout check.'], [b, 'Fictional Viewer', null]]) {
   assert.equal((await call(token, '/api/me/profile', { method: 'PUT', body: { displayName: name, homeCityId: 2078025, about } })).status, 200); await matchReady(token);
   for (const mode of ['dating', 'friends']) await call(token, '/api/me/modes/' + mode, { method: 'PUT', body: { enabled: true, visible: true } });
  }
  const id = (await call(a, '/api/me/profile')).body.publicId, account = await sql(`SELECT id FROM accounts WHERE subject='${claims(a).sub}'`);
  const context = await edge.browser.newContext({ viewport: { width: 1280, height: 900 } }), page = await context.newPage();
  try {
   // Two approved synthetic photos in Friends, the first one main.
   const ids = [crypto.randomUUID(), crypto.randomUUID()];
   await fs.mkdir(path.join(process.env.Media__Local__Path, 'photos'), { recursive: true });
   for (const [i, media] of ids.entries()) {
    const jpeg = await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 446 + i }), hash = crypto.createHash('sha256').update(jpeg).digest('hex');
    await fs.writeFile(path.join(process.env.Media__Local__Path, 'photos', media.replaceAll('-', '')), jpeg, { mode: 0o600 });
    await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,known_content_checked,screener,screened_at) VALUES('${media}','${account}','Passed','photos/${media.replaceAll('-','')}',decode('${hash}','hex'),decode('${hash}','hex'),'image/jpeg',640,480,${jpeg.length},now()-interval '2 hours',1,false,'synthetic-fixture',now())`);
   }
   assert.equal((await call(a, '/api/me/photos/placement', { method: 'PUT', body: { scope: 'friends', mediaIds: ids, mainMediaId: ids[0] } })).status, 200); pass();

   await page.goto(web + '/account/sign-in'); await page.fill('#username', viewer.email); await page.fill('#password', viewer.password);
   await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
   const writes = []; page.on('request', r => { if (!['GET', 'HEAD', 'OPTIONS'].includes(r.method()) && /\/(bff\/)?api\//.test(r.url())) writes.push(r.method() + ' ' + new URL(r.url()).pathname); });
   await page.goto(`${web}/people/${id}?mode=friends`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });

   // Issue 446: one primary action, the safety menu closed, the old cards gone.
   assert.equal(await page.locator('[data-person-actions] [data-open-connect]').innerText(), 'Connect'); pass();
   assert.equal(await page.locator('[data-connect-modes], [data-report=idle], [data-block=idle]').count(), 0); pass();
   assert.equal(await page.locator('[data-safety-menu]').getAttribute('aria-expanded'), 'false'); pass();
   for (const width of [390, 1280]) { await page.setViewportSize({ width, height: 900 }); assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no horizontal overflow at ' + width); pass(); if (output) await page.screenshot({ path: `${output}/person-${width}.png`, fullPage: true }); }

   // Keyboard: Enter opens Connect, focus moves to its heading, Escape closes and returns focus. Nothing was written.
   await page.focus('[data-open-connect]'); await page.keyboard.press('Enter');
   await page.waitForSelector('[data-member-dialog=connect] [role=dialog][aria-modal=true]');
   assert.equal(await page.evaluate(() => document.activeElement?.id), 'connect-dialog-heading'); pass();
   assert.equal(await page.locator('[data-connect-mode=friends]').getAttribute('data-connection'), 'none'); pass();
   if (output) await page.screenshot({ path: `${output}/person-connect-dialog-1280.png` });
   for (let i = 0; i < 6; i++) { await page.keyboard.press('Tab'); assert.ok(await page.evaluate(() => !!document.activeElement?.closest('[data-member-dialog]')), 'Tab stays in the dialog'); } pass();
   await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Shift+Tab');
   assert.ok(await page.evaluate(() => !!document.activeElement?.closest('[data-member-dialog]')), 'Shift+Tab stays in the dialog'); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=connect]', { state: 'detached' });
   assert.equal(await page.evaluate(() => document.activeElement?.hasAttribute('data-open-connect')), true); pass();

   // The safety menu: Report, Block and the serious-incident page, all reachable in one step.
   await page.click('[data-safety-menu]');
   assert.equal(await page.locator('[data-safety-menu]').getAttribute('aria-expanded'), 'true'); pass();
   assert.equal(await page.locator('[data-safety-menu-list] li').count(), 3, 'report, block, serious incident (D449: the favourite star is beside the menu)'); pass();
   // D441 (issue 591): every row has an icon and says "member", never the name.
   assert.equal(await page.locator('[data-safety-menu-list] li svg[data-icon]').count(), 3); pass();
   assert.equal(await page.locator('[data-person-actions] > [data-favourite=off]').count(), 1, 'the star beside ⋯ (D449)'); pass();
   assert.equal((await page.locator('[data-report-open]').innerText()).trim(), 'Report member'); pass();
   assert.equal((await page.locator('[data-block-open]').innerText()).trim(), 'Block member'); pass();
   assert.equal((await page.locator('[data-safety-menu-list]').innerText()).includes('Fictional Sam'), false, 'no member name in the menu'); pass();
   assert.equal(await page.getAttribute('[data-serious-link]', 'href'), `/me/safety/report?type=profile&id=${id}`); pass();
   if (output) await page.screenshot({ path: `${output}/person-safety-menu-1280.png` });
   await page.click('[data-report-open]');
   await page.waitForSelector('[data-member-dialog=report] [data-report-category]'); pass();
   assert.equal(await page.evaluate(() => document.activeElement?.id), 'report-dialog-heading'); pass();
   if (output) await page.screenshot({ path: `${output}/person-report-dialog-1280.png` });
   await page.click('[data-dialog-close]'); await page.waitForSelector('[data-member-dialog=report]', { state: 'detached' });
   assert.equal(await page.evaluate(() => document.activeElement?.hasAttribute('data-safety-menu')), true); pass();
   await page.click('[data-safety-menu]'); await page.click('[data-block-open]');
   await page.waitForSelector('[data-member-dialog=block] [data-block=confirm]');
   assert.equal((await page.locator('#block-dialog-heading').innerText()).includes('Fictional Sam'), true, 'the Block dialog keeps the name'); pass();
   await page.locator('[data-block=confirm]').getByRole('button', { name: 'Cancel' }).click();
   await page.waitForSelector('[data-member-dialog=block]', { state: 'detached' });
   assert.deepEqual(writes, [], 'opening and closing Connect, Report and Block wrote nothing'); pass();
   assert.deepEqual((await call(b, '/api/blocks')).body, []); pass();

   // The request flow itself is unchanged: sent from the dialog, shown in the summary afterwards.
   await page.click('[data-open-connect]'); await page.click('[data-connect-mode=friends] button');
   // Issue 538: one short confirmation with a compact OK; the pending request (and Withdraw) shows when the dialog opens again.
   await page.waitForSelector('[data-connect-sent]'); pass();
   assert.equal((await page.locator('[data-connect-sent]').innerText()).trim(), 'Connection request sent.'); pass();
   assert.equal(await page.locator('[data-connect-modes]').count(), 0, 'no second "Request sent" line'); pass();
   assert.ok(writes.some(w => w.endsWith('/api/requests')), writes.join(',')); pass();
   // Codex (PR 463): a click on the dimmed page behind keeps Escape working.
   await page.mouse.click(5, 5);
   assert.equal(await page.locator('[data-member-dialog=connect]').count(), 1, 'a backdrop click does not close or act'); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=connect]', { state: 'detached' }); pass();
   await page.click('[data-open-connect]'); await page.waitForSelector('[data-connect-mode=friends][data-connection=sent]'); pass();
   assert.equal(await page.locator('[data-connect-sent]').count(), 0, 'reopened: the pending state, not the confirmation'); pass();
   const [withdraw, dialogWidth] = await page.evaluate(() => [document.querySelector('[data-connect-mode=friends] button').getBoundingClientRect().width, document.querySelector('[data-member-dialog=connect] [role=dialog]').getBoundingClientRect().width]);
   assert.ok(withdraw < dialogWidth * 0.5, `Withdraw is compact (${withdraw} of ${dialogWidth})`); pass();
   assert.equal(await page.locator('[data-connect-mode=friends] .chip').count(), (await page.locator('[data-connect-mode]').count()) > 1 ? 1 : 0, 'the mode is named only when there is a choice'); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=connect]', { state: 'detached' });
   // Issue 638 (D462): no separate status line; the button says where the two stand.
   assert.equal((await page.locator('[data-open-connect]').innerText()).trim(), 'Request sent'); pass();
   assert.equal(await page.getAttribute('[data-open-connect]', 'data-connect-summary'), 'sent'); pass();
   assert.equal(await page.locator('.person-standing, [data-standing]').count(), 0, 'no "Connected in …" line'); pass();
   // Codex (PR 463): when Message fails (the connection ended meanwhile), the reason shows beside the button.
   const received = (await call(a, '/api/requests?box=received')).body.items.find(r => r.mode === 'friends');
   assert.equal((await call(a, `/api/requests/${received.id}/accept`, { method: 'POST' })).status, 200);
   await page.reload(); await page.waitForSelector('[data-person=ready] [data-message-person]', { timeout: 20000 });
   await page.route('**/api/conversations', route => route.request().method() === 'POST' ? route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{"status":404,"code":"not-found"}' }) : route.continue());
   await page.click('[data-message-person]');
   await page.waitForSelector('[data-message-status=failed]');
   assert.equal(await page.locator('[data-message-status]').innerText(), "You can message people you're connected with."); pass();
   assert.equal(await page.locator('[data-member-dialog]').count(), 0, 'shown on the page, not in a closed dialog'); pass();
   await page.unroute('**/api/conversations');
   // PR 582 review: connected in every shown mode, the connection is managed from the ⋯ menu and focus returns to it.
   await page.goto(`${web}/people/${id}?mode=friends`); await page.waitForSelector('[data-person=ready] [data-message-person]', { timeout: 20000 });
   assert.equal(await page.locator('[data-open-connect]').count(), 0, 'no Connect button when connected everywhere shown'); pass();
   await page.click('[data-safety-menu]'); await page.click('[data-manage-connection]');
   await page.waitForSelector('[data-member-dialog=connect]');
   // Issue 687: connected shows only Disconnect and Go to chat; no "Match" label, no "Connected." line, no request help.
   for (const li of await page.locator('[data-connect-mode][data-connection=connected]').all())
    assert.deepEqual((await li.locator('button').allInnerTexts()).map(t => t.trim()), ['Disconnect', 'Go to chat']);
   assert.equal(await page.locator('[data-member-dialog=connect] [data-connection-label]').count(), 0); pass();
   assert.doesNotMatch(await page.locator('[data-member-dialog=connect]').innerText(), /\bMatch\b|Connected\.|one mode at a time/); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=connect]', { state: 'detached' });
   await page.waitForFunction(() => document.activeElement?.matches('[data-safety-menu]')); pass();
   // Codex (PR 464): a sent report replaces its form; focus returns to the dialog heading and Escape still closes it.
   await page.click('[data-safety-menu]'); await page.click('[data-report-open]');
   await fileReport(page, { scope: '[data-member-dialog=report]', reason: 1, keyboard: true });
   await page.waitForSelector('[data-member-dialog=report] [data-report=sent]');
   await page.waitForFunction(() => document.activeElement?.id === 'report-dialog-heading'); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=report]', { state: 'detached' }); pass();
   await page.setViewportSize({ width: 390, height: 844 }); await page.click('[data-safety-menu]');
   assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'menu open at 390 does not overflow'); pass();
   if (output) await page.screenshot({ path: `${output}/person-safety-menu-390.png`, fullPage: true });
   // ---- Issue 447: the layout and the details the viewer may see.
   const catalogue = (await call(a, '/api/modes')).body, chips = mode => catalogue.find(m => m.id === mode).intentions.slice(0, 2);
   for (const mode of ['dating', 'friends'])
    assert.equal((await call(a, '/api/me/modes/' + mode, { method: 'PUT', body: { enabled: true, visible: true, intentions: chips(mode).map(c => c.id) } })).status, 200);
   const identity = show => call(a, '/api/me/identity', { method: 'PUT', body: { gender: 'woman', showGender: true, pronounId: 'self', pronouns: 'xe/xem', showPronouns: true,
    orientation: 'straight', showOrientation: show, showAge: true, datingShowMe: ['man', 'woman', 'non-binary', 'another'] } });
   assert.equal((await identity(true)).status, 200); pass();
   // D175: orientation is Dating only, never another mode, and only when switched on.
   const apiFriends = (await call(b, `/api/profiles/${id}?mode=friends`)).body, apiDating = (await call(b, `/api/profiles/${id}?mode=dating`)).body;
   assert.ok(apiFriends.modes.every(m => m.orientation == null) && !JSON.stringify(apiFriends).includes('Straight'), 'no orientation outside Dating'); pass();
   assert.equal(apiDating.modes.find(m => m.id === 'dating').orientation, 'Straight (heterosexual)'); pass();
   assert.ok(!JSON.stringify(apiDating).includes('1990'), 'never a date of birth'); pass();
   for (const [mode, width] of [['friends', 390], ['friends', 1280], ['dating', 390], ['dating', 1280]]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`${web}/people/${id}?mode=${mode}`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
    // Issue 568/678: age with the name; pronouns under it; gender once, in the key facts.
    const facts = await page.locator('[data-person-facts]').innerText();
    assert.ok(facts.includes('xe/xem') && !facts.includes('Woman'), facts); pass();
    assert.equal((await page.locator('[data-person-basics] [data-basic=gender] dd').innerText()).trim(), 'Woman'); pass();
    assert.match(await page.locator('[data-person-age]').innerText(), /^, 3\d$/); pass();
    // Issue 638: the viewed mode's "Looking for" sits in the hero, once.
    assert.deepEqual(await page.locator(`[data-person-looking-for=${mode}] .chip.is-on`).allInnerTexts(), chips(mode).map(c => c.label)); pass();
    assert.equal(await page.locator(`[data-person-details] [data-person-mode=${mode}] .chip`).count(), 0, 'not repeated below'); pass();
    // Issue 568: orientation sits in The basics, still Dating's only (D175).
    assert.equal(await page.locator('[data-person-basics] [data-basic=orientation]').count(), mode === 'dating' ? 1 : 0); pass();
    // D436: the badges beside the name, not at the far right; the page says when the profile last changed.
    if (await page.locator('[data-open-badges]').count()) {
     const [name, badges] = await page.evaluate(() => ['#person-name', '[data-open-badges]'].map(q => document.querySelector(q).getBoundingClientRect()));
     assert.ok(badges.left - name.right < 24 || badges.top > name.top, 'badges beside the name'); pass();
    }
    // Issue 835 (D542): a coarse band only, never a date, with a tooltip that it says nothing about when photos were taken.
    assert.match(await page.locator('[data-person-updated]').innerText(), /^Profile updated (in the last (month|3 months|6 months)|more than 6 months ago)$/); pass();
    assert.ok(!/\d{4}/.test(await page.locator('[data-person-updated]').innerText()), 'no year or date'); pass();
    assert.match(await page.locator('[data-person-updated]').getAttribute('title'), /doesn't say when any photo was taken/); pass();
    // The pending Friends request keeps Friends (and its photos) on the Dating view too (D175); Dating never shows on Friends.
    assert.equal(await page.locator('[data-person-photos]').getAttribute('data-person-photos'), '2'); pass();
    assert.equal(await page.locator('[data-shared-modes]').getAttribute('data-shared-modes'), mode === 'friends' ? 'friends' : 'dating friends'); pass();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `no horizontal overflow (${mode} ${width})`); pass();
    if (mode === 'friends') {
     const [lead, other] = await page.locator('[data-person-photos] img').evaluateAll(images => images.map(i => i.getBoundingClientRect().width));
     assert.ok(lead > other * 2, 'the lead photo leads the gallery'); pass();
    }
    // Issue 638: the header sits beside the gallery on desktop; the cards use the full width below the hero.
    if (width === 1280) { const [gallery, head, more] = await page.evaluate(() => ['[data-person-layout] > :first-child', '[data-person-head]', '[data-person-layout]'].map(q => document.querySelector(q).getBoundingClientRect())); assert.ok(head.left >= gallery.right, 'the header sits beside the gallery on desktop'); pass();
     if (await page.locator('[data-person-more]').count()) { const cards = await page.locator('[data-person-more]').boundingBox(); assert.ok(cards.y >= more.bottom - 1 && cards.width > more.width * 0.95, 'cards below the hero, full width'); pass(); } }
    if (output) await page.screenshot({ path: `${output}/layout-${mode}-${width}.png`, fullPage: true });
   }
   // PR 582 review: "Profile updated" follows only what the viewer can see. A core About no shown mode shares never moves
   // it; sharing it does. Gender and pronouns as shown move it; the orientation only where Dating shows.
   // Shifted back a year, keeping their order (the latest version per mode must stay the latest).
   const shift = async () => { await sql(`UPDATE profile_versions SET captured_at = captured_at - interval '400 days' WHERE account_id = '${account}'`);
     await sql(`UPDATE member_identities SET presentation_changed_at = presentation_changed_at - interval '400 days', orientation_changed_at = orientation_changed_at - interval '400 days' WHERE account_id = '${account}'`); };
   const updated = async mode => (await call(b, `/api/profiles/${id}?mode=${mode}`)).body.updated, today = 'month';
   // Issue 835 (D542): the API returns only the band, never a date ("month" now; "older" after the 400-day shift).
   await shift();
   let before = await updated('friends');
   assert.equal(before, 'older', before); pass();
   assert.equal((await call(a, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Sam', homeCityId: 2078025, about: 'Fictional hidden core about.' } })).status, 200);
   assert.equal(await updated('friends'), before, 'an unshared core About is not a visible change'); pass();
   const shareCore = share => call(a, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true, intentions: chips('friends').map(c => c.id), shareCoreAbout: share } });
   assert.equal((await shareCore(true)).status, 200);
   assert.equal(await updated('friends'), today, 'sharing it is'); pass();
   assert.equal((await shareCore(false)).status, 200);
   // PR 582 review: settings nobody sees don't count either. Behind the mode's own words, Share my About shows nothing new.
   const friendsWords = share => call(a, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true, intentions: chips('friends').map(c => c.id), about: 'Fictional words for Friends.', shareCoreAbout: share } });
   assert.equal((await friendsWords(false)).status, 200);
   await shift(); before = await updated('friends');
   assert.equal((await friendsWords(true)).status, 200);
   assert.equal(await updated('friends'), before, 'a consent change behind the mode About is not a visible change'); pass();
   assert.equal((await shareCore(false)).status, 200);
   await shift(); before = await updated('friends');
   assert.equal((await identity(false)).status, 200);
   assert.equal(await updated('friends'), before, 'the orientation never shows outside Dating'); pass();
   assert.equal(await updated('dating'), today, 'hiding it is a change in Dating'); pass();
   await shift(); before = await updated('friends');
   assert.equal((await call(a, '/api/me/identity', { method: 'PUT', body: { gender: 'woman', showGender: true, pronounId: 'self', pronouns: 'ze/zir', showPronouns: true,
    orientation: 'straight', showOrientation: false, showAge: true, datingShowMe: ['man', 'woman'] } })).status, 200);
   assert.equal(await updated('friends'), today, 'pronouns as shown are a visible change'); pass();
   await shift(); before = await updated('friends');
   assert.equal((await identity(false)).status, 200); // pronouns back; "show me" (never shown) changes too
   await shift(); before = await updated('friends');
   assert.equal((await call(a, '/api/me/identity', { method: 'PUT', body: { gender: 'woman', showGender: true, pronounId: 'self', pronouns: 'xe/xem', showPronouns: true,
    orientation: 'straight', showOrientation: false, showAge: true, datingShowMe: ['woman'] } })).status, 200);
   assert.equal(await updated('friends'), before, '"show me" is never shown'); pass();
   assert.equal((await identity(true)).status, 200);
   // PR 582 review: another mode's main-photo choice shows nothing; only the viewed mode's main photo leads the gallery.
   await shift();
   const [datingBefore, friendsBefore] = [await updated('dating'), await updated('friends')];
   assert.equal((await call(a, '/api/me/photos/placement', { method: 'PUT', body: { scope: 'friends', mediaIds: ids, mainMediaId: ids[1] } })).status, 200);
   assert.equal(await updated('dating'), datingBefore, "Friends' main photo isn't shown on the Dating view"); pass();
   assert.notEqual(await updated('friends'), friendsBefore, 'it leads the Friends view'); pass();
   assert.equal((await call(a, '/api/me/photos/placement', { method: 'PUT', body: { scope: 'friends', mediaIds: ids, mainMediaId: ids[0] } })).status, 200);
   // Issue 835 (D542): the member's own band (private to them), and no review due right after an update.
   { const own = (await call(a, '/api/me/profile')).body; assert.deepEqual([own.updated, own.reviewSuggested], ['month', false]); pass(); }
   // ---- Issue 467: the photo viewer (open, step, keyboard, swipe, focus), Report photo and the save deterrent.
   await page.setViewportSize({ width: 1280, height: 900 });
   await page.goto(`${web}/people/${id}?mode=friends`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
   const guarded = selector => page.$$eval(selector, images => images.length > 0 && images.every(img => {
    const menu = new MouseEvent('contextmenu', { bubbles: true, cancelable: true }), drag = new DragEvent('dragstart', { bubbles: true, cancelable: true });
    img.dispatchEvent(menu); img.dispatchEvent(drag);
    return menu.defaultPrevented && drag.defaultPrevented && img.draggable === false && getComputedStyle(img).userSelect === 'none';
   }));
   const title = () => page.locator('[data-person-viewer-title]').innerText();
   const focused = () => page.evaluate(() => ({ id: document.activeElement?.id, open: document.activeElement?.getAttribute('data-person-photo-open'), inViewer: !!document.activeElement?.closest('[data-person-photo-viewer]') }));
   assert.equal(await page.locator('[data-person-photo-open]').count(), 2); pass();
   assert.ok(await guarded('[data-person-photos] img'), 'gallery photos: no context menu, no drag, no selection'); pass();
   const gallerySources = await page.locator('[data-person-photos] img').evaluateAll(images => images.map(i => i.getAttribute('src')));
   await page.click('[data-person-photo-open="0"]');
   await page.waitForSelector('[data-person-photo-viewer] [role=dialog][aria-modal=true]');
   // Issue 475 (D399): the title is just "1 of 2"; the dialog still names the person for screen readers; the upload date
   // (no time) replaces the mode on every photo, the main one included; no photo verification line before issue 372.
   assert.equal(await title(), "1 of 2"); pass();
   assert.equal(await page.getAttribute('[data-person-photo-viewer] [role=dialog]', 'aria-label'), "Fictional Sam's photo, 1 of 2"); pass();
   assert.match(await page.innerText('[data-person-viewer-uploaded]'), /^Uploaded: \d{1,2} [A-Z][a-z]{2} \d{4}$/); pass();
   assert.equal(await page.locator('[data-person-viewer-mode], [data-person-viewer-verified]').count(), 0); pass();
   assert.equal((await focused()).id, 'person-viewer-title'); pass();
   assert.equal(await page.getAttribute('[data-person-viewer-image]', 'src'), gallerySources[0]); pass();
   assert.ok(await guarded('[data-person-viewer-image]'), 'viewer photo guarded'); pass();
   assert.equal(await page.locator('[data-person-photo-viewer] button').evaluateAll(b => b.map(x => x.innerText.trim()).filter(Boolean).join('|')), '‹|›|×|Report photo', 'no owner actions'); pass();
   if (output) await page.screenshot({ path: `${output}/person-photo-viewer-1280.png` });
   await page.keyboard.press('ArrowRight'); assert.equal(await title(), "2 of 2"); pass();
   assert.equal(await page.getAttribute('[data-person-viewer-image]', 'src'), gallerySources[1]); pass();
   assert.ok(await page.isDisabled('[data-person-viewer-next]')); pass();
   await page.keyboard.press('ArrowRight'); assert.equal(await title(), "2 of 2", 'stays on the last photo'); pass();
   await page.keyboard.press('ArrowLeft'); assert.equal(await title(), "1 of 2"); pass();
   await page.click('[data-person-viewer-next]'); assert.equal(await title(), "2 of 2"); pass();
   await page.click('[data-person-viewer-prev]'); assert.equal(await title(), "1 of 2"); pass();
   // A left swipe steps forward, a right swipe back.
   const swipe = dx => page.$eval('[data-person-viewer-stage]', (stage, dx) => {
    const touch = x => new Touch({ identifier: 1, target: stage, clientX: x, clientY: 200 });
    stage.dispatchEvent(new TouchEvent('touchstart', { bubbles: true, touches: [touch(300)], changedTouches: [touch(300)] }));
    stage.dispatchEvent(new TouchEvent('touchend', { bubbles: true, touches: [], changedTouches: [touch(300 + dx)] }));
   }, dx);
   await swipe(-120); await page.waitForFunction(() => document.querySelector('[data-person-viewer-title]')?.innerText.endsWith('2 of 2')); pass();
   await swipe(120); await page.waitForFunction(() => document.querySelector('[data-person-viewer-title]')?.innerText.endsWith('1 of 2')); pass();
   for (let i = 0; i < 6; i++) { await page.keyboard.press('Tab'); assert.ok((await focused()).inViewer, 'Tab stays in the viewer'); } pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-person-photo-viewer]', { state: 'detached' });
   await page.waitForFunction(() => document.activeElement?.getAttribute('data-person-photo-open') === '0'); pass(); // focus back on the photo
   // Keyboard: Enter and Space on a thumbnail open that photo; Escape returns focus to it.
   await page.focus('[data-person-photo-open="1"]'); await page.keyboard.press('Enter');
   await page.waitForSelector('[data-person-photo-viewer]'); assert.equal(await title(), "2 of 2"); pass();
   await page.keyboard.press('Escape'); await page.waitForFunction(() => document.activeElement?.getAttribute('data-person-photo-open') === '1'); pass();
   await page.keyboard.press(' '); await page.waitForSelector('[data-person-photo-viewer]'); assert.equal(await title(), "2 of 2"); pass();
   await page.click('[data-person-viewer-close]'); await page.waitForFunction(() => document.activeElement?.getAttribute('data-person-photo-open') === '1'); pass();
   // CONFIRMED: Report photo uses the existing report flow and records which photo it was.
   await page.click('[data-person-photo-open="1"]'); await page.waitForSelector('[data-person-photo-viewer]');
   assert.equal(await page.getAttribute('[data-report-photo]', 'data-report-photo'), ids[1]); pass();
   await page.focus('[data-report-photo]'); await page.keyboard.press('Enter');
   await page.waitForSelector('[data-member-dialog=report-photo] [data-report-category]'); assert.equal(await page.locator('[data-person-photo-viewer]').count(), 0); pass();
   assert.equal(await page.locator('#report-photo-dialog-heading').innerText(), "Report Fictional Sam's photo"); pass();
   if (output) await page.screenshot({ path: `${output}/person-report-photo-1280.png` });
   // PR 471 review: the report form's fields don't touch in the dialog (issue 819: the reasons are rows with space between).
   const [first, second] = await page.evaluate(() => [...document.querySelectorAll('[data-member-dialog=report-photo] [data-report-category]')].slice(0, 2).map(b => b.getBoundingClientRect().toJSON()));
   assert.ok(second.top - first.bottom >= 4, 'space between the reasons'); pass();
   await fileReport(page, { scope: '[data-member-dialog=report-photo]', reason: 1 });
   await page.waitForSelector('[data-member-dialog=report-photo] [data-report=sent]'); pass();
   assert.equal(await sql(`SELECT subject_type || ':' || subject_ref FROM reports WHERE subject_ref = '${ids[1]}'`), `Photo:${ids[1]}`); pass();
   assert.equal(await sql(`SELECT count(*) FROM case_evidence e JOIN reports r ON r.case_id = e.case_id WHERE r.subject_ref = '${ids[1]}' AND '${ids[1]}' = ANY(e.media_ids)`), '1'); pass();
   // PR 471 (Codex): an admin working the case can open the reported profile photo, with a recorded purpose.
   const photoCase = await sql(`SELECT case_id FROM reports WHERE subject_ref = '${ids[1]}'`), root = await elevatedRootToken(edge.browser);
   const caseView = (media, body) => call(root, `/api/admin/media/${media}/case-view`, { method: 'POST', body });
   assert.equal((await caseView(ids[0], { caseId: photoCase, purpose: 'Fictional check' })).status, 404, 'a photo the case does not name'); pass();
   const viewed = await caseView(ids[1], { caseId: photoCase, purpose: 'Fictional check of a reported profile photo' });
   assert.equal(viewed.status, 200, JSON.stringify(viewed.body)); assert.equal((await fetch(`${api}/${viewed.body.link}`, { headers: { authorization: `Bearer ${root}` } })).status, 200, "the case link serves the photo to the admin"); pass();
   assert.equal(await sql(`SELECT count(*) FROM media_review_views WHERE media_id = '${ids[1]}'`), '1'); pass();
   await page.keyboard.press('Escape'); await page.waitForSelector('[data-member-dialog=report-photo]', { state: 'detached' });
   await page.waitForFunction(() => document.activeElement?.getAttribute('data-person-photo-open') === '1'); pass();
   // Another member's photo id that isn't on a profile they may see is refused like any unavailable subject.
   const refused = await call(b, '/api/reports', { method: 'POST', body: { subjectType: 'photo', subjectId: crypto.randomUUID(), category: 'harassment', text: null, block: false } });
   assert.equal(refused.status, 404); pass();
   // Phone width: the viewer fills the screen without horizontal overflow.
   await page.setViewportSize({ width: 390, height: 844 }); await page.click('[data-person-photo-open="0"]'); await page.waitForSelector('[data-person-photo-viewer]');
   assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'viewer at 390 does not overflow'); pass();
   if (output) await page.screenshot({ path: `${output}/person-photo-viewer-390.png` });
   await page.keyboard.press('Escape'); await page.setViewportSize({ width: 1280, height: 900 });
   // ---- Issue 638 (D462): at most four slots under the main photo; from five photos the fourth is "+N more".
   const more = [crypto.randomUUID(), crypto.randomUUID(), crypto.randomUUID(), crypto.randomUUID()];
   for (const [i, media] of more.entries()) {
    const jpeg = await synthetic(page, { kind: 'gradient', type: 'image/jpeg', seed: 638 + i }), hash = crypto.createHash('sha256').update(jpeg).digest('hex');
    await fs.writeFile(path.join(process.env.Media__Local__Path, 'photos', media.replaceAll('-', '')), jpeg, { mode: 0o600 });
    await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,known_content_checked,screener,screened_at) VALUES('${media}','${account}','Passed','photos/${media.replaceAll('-','')}',decode('${hash}','hex'),decode('${hash}','hex'),'image/jpeg',640,480,${jpeg.length},now()-interval '2 hours',1,false,'synthetic-fixture',now())`);
   }
   // Some published details in Friends, so the cards show (fictional values: the first option of each detail).
   // D473: restricted details (identity and background, income) need consent and their own publishing; profile-details covers them.
   for (const detail of (await call(a, '/api/profile-attributes')).body.details.filter(d => d.modes.includes('friends') && !d.restricted)) {
    const value = { measure: 175, boolean: true, multi: detail.options.slice(0, Math.min(3, detail.maxChoices)).map(o => o.id) }[detail.kind] ?? detail.options[0]?.id;
    if (value !== undefined) assert.equal((await call(a, `/api/me/profile-attributes/${detail.id}`, { method: 'PUT', body: { value, modes: ['friends'] } })).status, 200, detail.id);
   }
   for (const [count, label] of [[5, '+1 more'], [6, '+2 more']]) {
    assert.equal((await call(a, '/api/me/photos/placement', { method: 'PUT', body: { scope: 'friends', mediaIds: [...ids, ...more].slice(0, count), mainMediaId: ids[0] } })).status, 200);
    await page.goto(`${web}/people/${id}?mode=friends`); await page.waitForSelector('[data-person=ready] [data-person-photo-more]', { timeout: 20000 });
    assert.equal(await page.getAttribute('[data-person-photos]', 'data-person-photos'), String(count)); pass();
    assert.equal(await page.getAttribute('[data-person-thumbs]', 'data-person-thumbs'), '4', 'four slots, no more'); pass();
    assert.equal(await page.locator('[data-person-photo-open]').count(), 5, 'main photo, three thumbnails, the +N slot'); pass();
    const tile = page.locator('[data-person-photo-more]');
    assert.equal((await tile.innerText()).trim(), label); pass();
    assert.equal(await tile.getAttribute('aria-label'), count === 5 ? 'View 1 additional photo' : 'View 2 additional photos'); pass();
    const slots = await page.locator('[data-person-thumbs] > *').evaluateAll(es => es.map(e => e.getBoundingClientRect()).map(r => [Math.round(r.top), Math.round(r.width), Math.round(r.height)]));
    assert.ok(slots.every(([top, w, h]) => top === slots[0][0] && Math.abs(w - slots[0][1]) <= 1 && Math.abs(h - w) <= 1), 'one row of equal square slots: ' + JSON.stringify(slots)); pass();
    const shown = await page.locator('[data-person-photos] img').evaluateAll(images => images.map(i => i.getAttribute('src')));
    assert.equal(new Set(shown).size, shown.length, 'no photo shown twice, the main photo once'); pass();
    await tile.click(); await page.waitForSelector('[data-person-photo-viewer]');
    assert.equal(await title(), `5 of ${count}`, 'opens at the first photo not in the row'); pass();
    if (count === 6) { await page.keyboard.press('ArrowRight'); assert.equal(await title(), '6 of 6'); pass(); }
    await page.keyboard.press('Escape'); await page.waitForFunction(() => document.activeElement?.hasAttribute('data-person-photo-more')); pass();
   }
   // The main photo steps in place (wrapping); its button still opens the viewer at the photo it shows.
   await page.click('[data-person-lead-next]'); assert.equal((await page.innerText('[data-person-lead-count]')).trim(), '2 of 6'); pass();
   await page.click('[data-person-lead-prev]'); await page.click('[data-person-lead-prev]'); assert.equal((await page.innerText('[data-person-lead-count]')).trim(), '6 of 6'); pass();
   await page.click('[data-person-photo-open="0"]'); await page.waitForSelector('[data-person-photo-viewer]'); assert.equal(await title(), '6 of 6'); pass();
   await page.keyboard.press('Escape'); await page.waitForFunction(() => document.activeElement?.getAttribute('data-person-photo-open') === '0'); pass();
   assert.equal((await call(a, '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true, intentions: chips('friends').map(c => c.id), about: 'Fictional words for Friends: coffee walks, live music and weekend markets.' } })).status, 200);
   for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 }); await page.goto(`${web}/people/${id}?mode=friends`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 }); await page.waitForSelector('[data-person-more]');
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no horizontal overflow at ' + width); pass();
    if (width === 1440) assert.ok(await page.locator('[data-person-section]').count() >= 5, 'several category cards'); pass();
    // D473 (#663 §1): the four general appearance groups share one Appearance card, each under its own small heading.
    assert.deepEqual(await page.locator('[data-person-section=appearance] [data-person-group]').evaluateAll(es => es.map(e => e.dataset.personGroup)),
      ['physical', 'face-hair', 'style-expression', 'body-art'], 'Appearance groups in order'); pass();
    assert.ok(await page.isVisible('[data-person-head] .person-about'), 'About me in the hero'); pass();
    if (output) { await page.screenshot({ path: `${output}/person-638-${width}.png`, fullPage: true }); await page.screenshot({ path: `${output}/person-638-${width}-viewport.png` }); }
   }
   await page.setViewportSize({ width: 1280, height: 900 });
   // Explore cards carry the same guard.
   await page.goto(`${web}/explore?mode=friends`); await page.waitForSelector('[data-tile-photo]', { timeout: 20000 });
   assert.ok(await guarded('[data-tile-photo]'), 'Explore card photos guarded'); pass();
   // Issue 443 (D398): photo and quote cards share one size; the photo is square and fills the card's width.
   const cards = await page.locator('.member-card').evaluateAll(els => els.map(e => { const r = e.getBoundingClientRect(), m = e.querySelector('.mc-media').getBoundingClientRect(); return [Math.round(r.width), Math.round(r.height), Math.round(m.width - m.height)]; }));
   assert.ok(cards.length > 0 && cards.every(([w, h, square]) => w === cards[0][0] && h === cards[0][1] && Math.abs(square) <= 1), `equal square cards: ${JSON.stringify(cards)}`); pass();
   // Issue 496 (D407): the photo count is the photos this viewer sees in the mode, the main photo once; shown from two.
   const explored = (await call(b, '/api/explore?mode=friends')).body.people.find(p => p.id === id), seen = (await call(b, `/api/profiles/${id}?mode=friends`)).body.modes.find(m => m.id === 'friends');
   assert.equal(explored.photoCount, new Set([...seen.photos.map(p => p.id)]).size); assert.ok(explored.photoCount > 1, String(explored.photoCount)); pass();
   const countPill = page.locator(`.member-card:has(a[href^="/people/${id}"]) [data-tile-photos]`);
   assert.equal(await countPill.getAttribute('data-tile-photos'), String(explored.photoCount)); pass();
   assert.ok(await countPill.evaluate(e => { const p = e.getBoundingClientRect(), m = e.closest('.mc-media').getBoundingClientRect(); return p.right <= m.right && p.bottom <= m.bottom && p.left > m.left + m.width / 2 && p.top > m.top + m.height / 2; }), 'bottom right of the photo'); pass();
   // D443 (issue 589): a checked-in traveller: "Visiting …" is the location row (no pill over the photo), shortened to fit (the API answer is adjusted here).
   await page.route(/\/api\/explore\?/, async route => { const answer = await route.fetch(), body = await answer.json(); for (const p of body.people) p.visiting = 'A Very Long Destination City Name Indeed'; await route.fulfill({ response: answer, json: body }); });
   for (const width of [1280, 390]) {
    await page.setViewportSize({ width, height: 844 }); await page.goto(`${web}/explore?mode=friends`);
    const travel = page.locator('[data-tile-detail]').first(); await travel.waitFor({ timeout: 20000 });
    assert.match(await travel.innerText(), /^Visiting A Very Long/); pass();
    assert.ok(await travel.evaluate(e => { const p = e.getBoundingClientRect(), c = e.closest('.member-card').getBoundingClientRect(); return p.right <= c.right && p.height < 24; }), 'a long city stays on one line inside the card'); pass();
    assert.equal(await page.locator('[data-tile-visiting]').count(), 0); pass();
    if (output) await page.screenshot({ path: `${output}/explore-overlays-${width}.png` });
   }
   await page.unroute(/\/api\/explore\?/); await page.setViewportSize({ width: 1280, height: 900 });
   await page.goto(`${web}/explore?mode=friends`); await page.waitForSelector('[data-tile-photo]', { timeout: 20000 });
   assert.equal(await page.locator('.member-card .chip').count(), 0); pass(); // D443: no intention chips on cards
   if (output) { await page.screenshot({ path: output + '/explore-cards-1280.png' }); await page.setViewportSize({ width: 390, height: 844 }); await page.screenshot({ path: output + '/explore-cards-390.png', fullPage: true }); await page.setViewportSize({ width: 1280, height: 900 }); }
   assert.equal((await identity(false)).status, 200);
   assert.equal((await call(b, `/api/profiles/${id}?mode=dating`)).body.modes.find(m => m.id === 'dating').orientation, null, 'switched off: not shown'); pass();
   console.log(`PASS: person profile actions (issue 446), ${checks} checks: one primary Connect, Report or block menu, dialogs write nothing on open, focus in/out, Escape, request unchanged, no overflow at 390/1280; layout (issue 447): key facts, details per mode, Dating-only orientation under its switch, lead photo, side-by-side on desktop; photo viewer (issue 467): open, ←/→, buttons, swipe, Tab trap, focus return, Enter/Space, Report photo recorded, save deterrent on gallery, viewer and Explore cards.`);
  } finally { await context.close(); }
 } finally { await edge.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
