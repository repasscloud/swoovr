// D466 (issue 543, issue 431 sections 4-5): photos from a member's own albums in chat. An approved album photo isn't screened
// again and appears at once, as a chat copy that keeps its rating. An explicit album photo goes only when sender and recipient
// are both ID Verified, the recipient's Receive explicit media is on for a mode they're connected in and the album is assigned
// to that mode; otherwise 409 explicit-not-accepted and nothing exists for the recipient (no message, count or notification).
// The recipient's link is checked again on every view: turning the switch off stops it loading. Owned stack; synthetic images
// and fictional adults only. ID Verified is set directly in the owned database (simulated for this local test).
const assert = require('node:assert/strict');
const fs = require('node:fs/promises'), path = require('node:path'), crypto = require('node:crypto');
if (!process.env.SWOOVR_TEST_APP_DATABASE || !process.env.Media__Local__Path || !process.env.SWOOVR_OWNED_RUN_MANIFEST) throw Error('Chat album photos require the owned runner.');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, rootAdminToken, caseEvidence, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');
const { synthetic } = require('../media/synthetic-images.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const canvas = await browser.newPage();
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    // snd sends; yes: ID Verified and opted in; off: ID Verified, switch off; noid: opted in once, then not ID Verified.
    const names = ['snd', 'yes', 'off', 'noid'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('calb-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tk = {}, id = {}, pid = {};
    for (const n of names) {
      tk[n] = await memberToken(browser, members[n]);
      const saved = await call(tk[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Calb ' + n, homeCityId: 2078025 } });
      assert.equal(saved.status, 200); pid[n] = saved.body.publicId;
      id[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tk[n]).sub}'`);
      for (const mode of ['friends', 'activities']) await call(tk[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tk[n]);
    }
    for (const n of names) await sql(`UPDATE member_profiles SET id_status = 'Verified', id_checked_at = now() WHERE account_id = '${id[n]}'`); // simulated for this local test
    const chat = {};
    for (const other of ['yes', 'off', 'noid']) {
      const ask = await call(tk.snd, '/api/requests', { method: 'POST', body: { to: pid[other], mode: 'friends' } });
      assert.equal((await call(tk[other], `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
      chat[other] = (await call(tk.snd, '/api/conversations', { method: 'POST', body: { to: pid[other], mode: 'friends' } })).body.id;
    }
    assert.equal((await call(tk.yes, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: true } })).status, 200);
    assert.equal((await call(tk.noid, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: true } })).status, 200);
    await sql(`UPDATE member_profiles SET id_status = 'Expired', id_checked_at = NULL WHERE account_id = '${id.noid}'`); // a lapse: the stored choice stops counting

    // Albums: "Weekend" is shared in Friends (they're connected there); "Hiking" only in Activities (they aren't).
    const album = async (name, modes) => {
      const r = await call(tk.snd, '/api/me/photos/albums', { method: 'POST', body: { name, modes } });
      assert.equal(r.status, 200, JSON.stringify(r.body));
      return r.body.albums.find(a => a.name === name).id;
    };
    const weekend = await album('Weekend', ['friends']), hiking = await album('Hiking', ['activities']);
    const theirAlbum = (await call(tk.yes, '/api/me/photos/albums', { method: 'POST', body: { name: 'Theirs', modes: ['friends'] } })).body.albums[0].id;
    let seed = 466;
    const fixture = async (account, albumId, { adult = false, removed = false } = {}) => {
      const jpeg = await synthetic(canvas, { kind: 'gradient', type: 'image/jpeg', seed: seed++, width: 640, height: 480 }), hash = crypto.createHash('sha256').update(jpeg).digest('hex');
      const media = crypto.randomUUID(), key = media.replaceAll('-', '');
      await fs.mkdir(path.join(process.env.Media__Local__Path, 'photos'), { recursive: true });
      await fs.writeFile(path.join(process.env.Media__Local__Path, 'photos', key), jpeg, { mode: 0o600 });
      await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,known_content_checked,screener,screened_at,album_id,album_only,content_rating,removed_at)
        VALUES('${media}','${account}','${removed ? 'Removed' : 'Passed'}','photos/${key}',decode('${hash}','hex'),decode('${hash}','hex'),'image/jpeg',640,480,${jpeg.length},now()-interval '2 hours',1,true,'synthetic-fixture',now(),
        ${adult ? `'${albumId}'` : 'NULL'},${adult},'${adult ? 'Explicit' : 'Standard'}',${removed ? 'now()' : 'NULL'})`);
      await sql(`INSERT INTO photo_album_items(album_id,media_id,position) VALUES('${albumId}','${media}',(SELECT coalesce(max(position),-1)+1 FROM photo_album_items WHERE album_id='${albumId}'))`);
      return media;
    };
    const standard = await fixture(id.snd, weekend), adult = await fixture(id.snd, weekend, { adult: true });
    const removed = await fixture(id.snd, weekend, { removed: true }), elsewhere = await fixture(id.snd, hiking, { adult: true });
    const hikingStandard = await fixture(id.snd, hiking), theirs = await fixture(id.yes, theirAlbum);
    const send = (who, conversation, albumId, photoId) => call(tk[who], `/api/conversations/${conversation}/photos/album`, { method: 'POST', body: { albumId, photoId } });
    const list = async (who, conversation) => (await call(tk[who], `/api/conversations/${conversation}/messages`)).body?.items ?? [];
    const unread = async (who, conversation) => (await call(tk[who], '/api/conversations')).body.find(x => x.id === conversation)?.unread ?? 0;
    const copies = () => sql(`SELECT count(*) FROM media_items WHERE account_id = '${id.snd}' AND purpose = 'attachment'`);

    // Which albums the picker offers in each chat: only those shared in a connected mode, with the gate's single answer.
    let options = (await call(tk.snd, `/api/conversations/${chat.yes}/albums`)).body;
    assert.deepEqual(options.map(o => [o.id, o.explicitAccepted]), [[weekend, true]], 'only the album in a connected mode, explicit accepted'); pass();
    options = (await call(tk.snd, `/api/conversations/${chat.off}/albums`)).body;
    assert.deepEqual(options.map(o => [o.id, o.explicitAccepted]), [[weekend, false]], 'switch off: listed, explicit not accepted'); pass();
    assert.equal((await call(tk.off, `/api/conversations/${chat.yes}/albums`)).status, 404, 'not their chat'); pass();

    // Refused without creating anything: not in that album, removed, someone else's, nothing chosen, album not shared.
    const before = await copies();
    assert.deepEqual(code(await send('snd', chat.yes, weekend, elsewhere)), [404, 'photo-not-found'], 'a photo from another album'); pass();
    assert.deepEqual(code(await send('snd', chat.yes, weekend, removed)), [404, 'photo-not-found'], 'a removed photo'); pass();
    assert.deepEqual(code(await send('snd', chat.yes, theirAlbum, theirs)), [404, 'photo-not-found'], "someone else's album"); pass();
    assert.deepEqual(code(await send('snd', chat.yes, null, null)), [404, 'photo-not-found'], 'nothing chosen'); pass();
    assert.deepEqual(code(await send('snd', chat.yes, hiking, hikingStandard)), [409, 'album-not-shared'], 'a standard photo from an album not in a connected mode'); pass();

    // The explicit gate, each failing case: the same neutral 409, and nothing for the recipient.
    for (const [what, conversation, albumId, photo, other] of [['switch off', chat.off, weekend, adult, 'off'], ['recipient not ID Verified', chat.noid, weekend, adult, 'noid'], ['album not in that mode', chat.yes, hiking, elsewhere, 'yes']]) {
      const unreadBefore = await unread(other, conversation), notes = await sql(`SELECT count(*) FROM notifications WHERE account_id = '${id[other]}' AND kind = 'Message'`);
      assert.deepEqual(code(await send('snd', conversation, albumId, photo)), [409, 'explicit-not-accepted'], what); pass();
      assert.equal((await list(other, conversation)).filter(m => m.kind === 'photo').length, 0, `${what}: nothing in their conversation`); pass();
      assert.equal(await unread(other, conversation), unreadBefore, `${what}: no unread count`); pass();
      assert.equal(await sql(`SELECT count(*) FROM notifications WHERE account_id = '${id[other]}' AND kind = 'Message'`), notes, `${what}: no notification`); pass();
    }
    await sql(`UPDATE member_profiles SET id_status = 'Expired', id_checked_at = NULL WHERE account_id = '${id.snd}'`);
    assert.deepEqual(code(await send('snd', chat.yes, weekend, adult)), [409, 'explicit-not-accepted'], 'sender not ID Verified'); pass();
    await sql(`UPDATE member_profiles SET id_status = 'Verified', id_checked_at = now() WHERE account_id = '${id.snd}'`);
    assert.equal(await copies(), before, 'no chat copy was made for any refusal'); pass();
    assert.equal((await list('snd', chat.off)).filter(m => m.kind === 'photo').length, 0, 'and nothing in the sender\'s thread either'); pass();

    // A standard album photo: appears at once for both, not screened again, its own copy.
    let r = await send('snd', chat.yes, weekend, standard);
    assert.deepEqual([r.status, r.body.kind, r.body.photoState, r.body.explicit ?? null], [201, 'photo', 'approved', null]); pass();
    const plainCopy = await sql(`SELECT media_id FROM messages WHERE id = '${r.body.id}'`);
    assert.equal(await sql(`SELECT status || '|' || content_rating || '|' || purpose || '|' || source_media_id || '|' || source_album_id FROM media_items WHERE id = '${plainCopy}'`),
      `Passed|Standard|attachment|${standard}|${weekend}`); pass();
    let seen = (await list('yes', chat.yes)).find(m => m.id === r.body.id);
    assert.deepEqual([!!seen?.photo?.link, seen?.explicit ?? null], [true, null], 'the recipient sees it at once'); pass();
    assert.match(seen.photo.link, /\.member\./); pass();

    // An explicit album photo to an eligible recipient: delivered at once, explicit (blurred with Show), on its own link variant.
    r = await send('snd', chat.yes, weekend, adult);
    assert.deepEqual([r.status, r.body.photoState, r.body.explicit], [201, 'approved', true]); pass();
    const adultMessage = r.body.id, adultCopy = await sql(`SELECT media_id FROM messages WHERE id = '${adultMessage}'`);
    assert.equal(await sql(`SELECT status || '|' || content_rating || '|' || source_media_id FROM media_items WHERE id = '${adultCopy}'`), `Passed|Explicit|${adult}`); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE target_id = '${adultCopy}' AND action = 'media.passed' AND detail = 'album-copy-explicit'`), '1'); pass();
    seen = (await list('yes', chat.yes)).find(m => m.id === adultMessage);
    assert.deepEqual([seen?.explicit, !!seen?.photo?.link], [true, true]); pass();
    assert.match(seen.photo.link, /\.explicit\./); pass();
    assert.ok(Number(await sql(`SELECT count(*) FROM notifications WHERE account_id = '${id.yes}' AND kind = 'Message'`)) >= 1, 'notified'); pass();
    // The rating invariant holds in the database too.
    let refused = false;
    try { await sql(`UPDATE media_items SET content_rating = 'Standard' WHERE id = '${adultCopy}'`); } catch { refused = true; }
    assert.ok(refused && await sql(`SELECT content_rating FROM media_items WHERE id = '${adultCopy}'`) === 'Explicit', 'never lowered'); pass();
    // Per-view gate: the recipient turns the switch off, the earlier link stops loading; back on, it loads again.
    const fetchLink = link => fetch(`${process.env.SWOOVR_TEST_API_BASE}/${link}`);
    const link = seen.photo.link;
    assert.equal((await fetchLink(link)).status, 200); pass();
    await call(tk.yes, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: false } });
    assert.equal((await fetchLink(link)).status, 404, 'switch off: refused'); pass();
    seen = (await list('yes', chat.yes)).find(m => m.id === adultMessage);
    assert.deepEqual([seen?.explicit, seen?.photo ?? null], [true, null], 'no new link either'); pass();
    assert.ok((await list('snd', chat.yes)).find(m => m.id === adultMessage)?.photo, 'the sender still sees their own'); pass();
    await call(tk.yes, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: true } });
    assert.equal((await fetchLink(link)).status, 200); pass();
    // The album leaving the mode stops it loading too.
    assert.equal((await call(tk.snd, `/api/me/photos/albums/${weekend}`, { method: 'PUT', body: { name: 'Weekend', modes: ['activities'], photos: [standard, adult] } })).status, 200);
    assert.equal((await fetchLink(link)).status, 404, 'album out of the mode: refused'); pass();
    assert.equal((await call(tk.snd, `/api/me/photos/albums/${weekend}`, { method: 'PUT', body: { name: 'Weekend', modes: ['friends'], photos: [standard, adult] } })).status, 200);
    assert.equal((await fetchLink(link)).status, 200); pass();
    // ---- D470 (issue 653, F4): sharing the whole album. A snapshot of its approved photos, an "album" card, Stop sharing.
    const share = (who, conversation, albumId) => call(tk[who], `/api/conversations/${conversation}/albums/${albumId}/share`, { method: 'POST' });
    const shareView = (who, shareId) => call(tk[who], `/api/album-shares/${shareId}`);
    r = await share('snd', chat.yes, weekend);
    assert.deepEqual([r.status, r.body.kind, r.body.album?.name, r.body.album?.photos, r.body.album?.open], [201, 'album', 'Weekend', 2, true], JSON.stringify(r.body)); pass();
    const yesShare = r.body.album.shareId, yesShareMessage = r.body.id;
    assert.equal(await sql(`SELECT mode_id || '|' || count(i.*) FROM album_shares s JOIN album_share_items i ON i.share_id = s.id WHERE s.id = '${yesShare}' GROUP BY s.mode_id`), 'friends|2', 'the approved photos in it now, for the mode they share'); pass();
    seen = (await list('yes', chat.yes)).find(m => m.id === yesShareMessage);
    assert.deepEqual([seen?.kind, seen?.album?.open, seen?.album?.photos], ['album', true, 2], 'the recipient gets the card'); pass();
    let opened = await shareView('yes', yesShare);
    assert.equal(opened.status, 200); pass();
    assert.deepEqual(opened.body.photos.map(p => p.explicit).sort(), [false, true], 'both photos, the adult one marked'); pass();
    assert.ok(opened.body.photos.every(p => /\.share\./.test(p.link)), 'recipient links name the share'); pass();
    const shareLink = opened.body.photos.find(p => p.explicit).link;
    let served = await fetchLink(shareLink);
    assert.deepEqual([served.status, served.headers.get('cache-control')], [200, 'no-store']); pass();
    assert.equal((await shareView('off', yesShare)).status, 404, 'nobody else can open it'); pass();
    assert.deepEqual(code(await share('snd', chat.yes, weekend)), [409, 'album-already-shared']); pass();
    assert.deepEqual(code(await share('snd', chat.yes, hiking)), [409, 'album-not-shared'], 'an album not in a connected mode'); pass();
    assert.deepEqual(code(await share('yes', chat.yes, weekend)), [404, 'unknown-album'], "someone else's album"); pass();
    assert.equal((await call(tk.snd, `/api/conversations/${chat.yes}/albums`)).body.find(o => o.id === weekend)?.sharedHere, yesShare, 'the picker knows it is shared here'); pass();
    // Adult photos only, to someone who can't receive them: refused, nothing for them.
    const adultOnly = await album('Late nights', ['friends']); await fixture(id.snd, adultOnly, { adult: true });
    assert.deepEqual(code(await share('snd', chat.off, adultOnly)), [409, 'explicit-not-accepted']); pass();
    assert.equal((await list('off', chat.off)).filter(m => m.kind === 'album').length, 0, 'nothing in their thread'); pass();
    // A mixed album to them: only the standard photo is shown, never which ones are hidden.
    r = await share('snd', chat.off, weekend);
    assert.equal(r.status, 201); pass();
    const offShare = r.body.album.shareId;
    opened = await shareView('off', offShare);
    assert.deepEqual([opened.status, opened.body.photos.length, opened.body.photos[0].explicit], [200, 1, false]); pass();
    assert.equal((await list('off', chat.off)).find(m => m.kind === 'album')?.album?.photos, 1); pass();
    // The album page lists who it's shared with.
    const albumView = async () => (await call(tk.snd, '/api/me/photos')).body.albums.find(a => a.id === weekend);
    assert.deepEqual((await albumView()).shares.map(x => x.person).sort(), ['Fictional Calb off', 'Fictional Calb yes']); pass();
    // Stop sharing: their access ends at once (view, link and card).
    const offLink = opened.body.photos[0].link;
    assert.equal((await fetchLink(offLink)).status, 200);
    assert.equal((await call(tk.off, `/api/album-shares/${offShare}/stop`, { method: 'POST' })).status, 404, 'only the owner can stop it'); pass();
    assert.equal((await call(tk.snd, `/api/album-shares/${offShare}/stop`, { method: 'POST' })).status, 204); pass();
    assert.equal((await shareView('off', offShare)).status, 404); pass();
    assert.equal((await fetchLink(offLink)).status, 404, 'an earlier link stops loading'); pass();
    assert.deepEqual(Object.values((await list('off', chat.off)).find(m => m.kind === 'album')?.album ?? {}).slice(3), [false, true], 'the card says it is no longer shared'); pass();
    assert.deepEqual((await albumView()).shares.map(x => x.person), ['Fictional Calb yes']); pass();
    // The recipient turning the switch off hides the adult photo from the share; the standard one stays.
    await call(tk.yes, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: false } });
    assert.deepEqual([(await shareView('yes', yesShare)).body.photos.length, (await fetchLink(shareLink)).status], [1, 404]); pass();
    // PR 672 review: reporting the album card keeps the shared album in the case: every photo in the share, which ones the
    // reporter could see, and the photos among the case's retained media.
    const reported = await call(tk.yes, '/api/reports', { method: 'POST', body: { subjectType: 'message', subjectId: yesShareMessage, category: 'harassment', text: null, block: false } });
    assert.equal(reported.status, 201); pass();
    // Q206 (D521): sealed, so it's read the way staff read it.
    const kept = JSON.parse((await caseEvidence(await rootAdminToken(browser), reported.body.id, 'album-share'))[0]);
    assert.deepEqual([kept.share, kept.messageId, kept.albumName, kept.photos.length, kept.photos.filter(p => p.seen).length, kept.photos.filter(p => p.explicit && !p.seen).length],
      [yesShare, yesShareMessage, 'Weekend', 2, 1, 1], 'album kept: ' + JSON.stringify(kept)); pass();
    assert.equal(await sql(`SELECT count(*) FROM case_evidence WHERE report_id = '${reported.body.id}' AND kind = 'album-share'
      AND media_ids @> ARRAY(SELECT media_id FROM album_share_items WHERE share_id = '${yesShare}')`), '1', 'its photos are retained with the case'); pass();
    await call(tk.yes, '/api/me/explicit-media', { method: 'PUT', body: { mode: 'friends', receive: true } });
    // Screens: the recipient's shared-album view and the owner's album page, at 1280 and 390.
    const signIn = async who => {
      const context = await browser.newContext({ viewport: { width: 1280, height: 900 } }), page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done'); await page.fill('#username', members[who].email); await page.fill('#password', members[who].password);
      await Promise.all([page.waitForURL(u => !u.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);
      return { context, page };
    };
    {
      const { context, page } = await signIn('yes');
      for (const width of [1280, 390]) {
        await page.setViewportSize({ width, height: width > 500 ? 900 : 844 });
        await page.goto(`${web}/chats/${chat.yes}`);
        // Issue 676: Open album opens it in a dialog over the chat (the page stays the chat).
        await page.locator(`[data-message="${yesShareMessage}"] [data-album-share-view]`).click();
        const dialog = page.locator('[data-member-dialog=shared-album]');
        await dialog.locator('[data-shared-album=ready] [data-shared-photo]').first().waitFor();
        assert.equal(new URL(page.url()).pathname, `/chats/${chat.yes}`, 'the album opens over the chat'); pass();
        assert.equal(await dialog.locator('[data-shared-photo]').count(), 2); pass();
        assert.equal(await dialog.locator('[data-shared-photo-explicit=true] [data-chat-explicit=hidden]').count(), 1, 'the adult photo opens blurred'); pass();
        assert.equal(await dialog.locator('[data-shared-photo-explicit=true] [data-shared-photo-open]').count(), 0, 'a hidden adult photo is not a button'); pass();
        const plainImg = dialog.locator('[data-shared-photo-explicit=false] img');
        await plainImg.evaluate(img => img.complete ? null : new Promise(done => { img.onload = img.onerror = done; }));
        assert.ok(await plainImg.evaluate(img => img.naturalWidth > 0), 'the photo loads through the web app'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/shared-album-${width}.png` });
        // Each photo opens large, with the thumbnail strip; the adult one stays blurred there until Show.
        const adultTile = await dialog.locator('[data-shared-photo-explicit=true]').getAttribute('data-shared-photo');
        await dialog.locator('[data-shared-photo-explicit=false] [data-shared-photo-open]').click();
        const viewer = page.locator('[data-lightbox=shared-album]');
        await viewer.locator('[data-lightbox-image]').waitFor();
        assert.equal(await viewer.locator('[data-lightbox-thumb]').count(), 2, 'a thumbnail per photo'); pass();
        assert.equal(await viewer.locator('[data-lightbox-explicit=none]').count(), 1); pass();
        await viewer.locator(`[data-lightbox-thumb="${adultTile}"]`).click();
        await viewer.locator('[data-lightbox-explicit=hidden] [data-lightbox-show]').waitFor();
        assert.ok(await viewer.locator('.lightbox-photo').evaluate(e => getComputedStyle(e).filter.includes('blur')), 'blurred in the viewer'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `viewer: no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/shared-album-viewer-hidden-${width}.png` });
        await viewer.locator('[data-lightbox-show]').click();
        await viewer.locator('[data-lightbox-explicit=shown]').waitFor(); pass();
        const adultAt = (await viewer.locator('[data-lightbox-thumb]').evaluateAll(es => es.map(e => e.dataset.lightboxThumb))).indexOf(adultTile);
        await page.keyboard.press(adultAt === 0 ? 'ArrowRight' : 'ArrowLeft');
        await viewer.locator('[data-lightbox-explicit=none]').waitFor(); pass();
        if (output) await page.screenshot({ path: `${output}/shared-album-viewer-${width}.png` });
        await page.keyboard.press('Escape');
        await viewer.waitFor({ state: 'detached' });
        assert.equal(await dialog.count(), 1, 'Escape closes the viewer only'); pass();
        assert.equal(await dialog.locator('[data-shared-photo-explicit=true] [data-chat-explicit=shown]').count(), 1, 'shown in the viewer, shown in the grid'); pass();
        await page.keyboard.press('Escape');
        await dialog.waitFor({ state: 'detached' }); pass();
      }
      await context.close();
    }
    {
      const { context, page } = await signIn('snd');
      for (const width of [1280, 390]) {
        await page.setViewportSize({ width, height: width > 500 ? 900 : 844 });
        await page.goto(`${web}/me/photos/albums/${weekend}`);
        // Issue 677: a summary on the page; Manage opens the people as a table in a dialog.
        await page.waitForSelector('[data-album-shares-summary]');
        assert.equal((await page.locator('[data-album-shares-summary]').innerText()).trim(), 'Shared with 1 person'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/album-shared-with-${width}.png`, fullPage: true });
        await page.click('[data-album-shares-manage]');
        await page.waitForSelector(`[data-member-dialog=album-shares] [data-album-share-row="${yesShare}"] [data-album-stop-share="${yesShare}"]`);
        assert.equal((await page.locator(`[data-album-share-row="${yesShare}"] a`).innerText()).trim(), 'Fictional Calb yes'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `dialog: no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/album-shared-with-dialog-${width}.png` });
        await page.keyboard.press('Escape');
        await page.waitForSelector('[data-member-dialog=album-shares]', { state: 'detached' }); pass();
      }
      await context.close();
    }

    // A disconnection ends it at once.
    const connection = await sql(`SELECT id FROM connection_requests WHERE status = 'Accepted' AND mode_id = 'friends' AND (from_account_id = '${id.yes}' OR to_account_id = '${id.yes}') LIMIT 1`);
    assert.ok((await call(tk.yes, `/api/requests/${connection}/disconnect`, { method: 'POST' })).status < 300);
    assert.equal((await fetchLink(link)).status, 404, 'disconnected: refused'); pass();
    assert.deepEqual([(await shareView('yes', yesShare)).status, (await fetchLink(shareLink)).status], [404, 404], 'disconnected: the shared album closes too'); pass();
    assert.equal((await list('yes', chat.yes)).find(m => m.id === yesShareMessage)?.album?.open ?? false, false); pass();

    // Web: the + menu's "From an album" and the album picker (at 1280 and 390), as the sender in the switched-off chat.
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.snd.email); await page.fill('#password', members.snd.password);
    await Promise.all([page.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: width > 500 ? 900 : 844 });
      await page.goto(web + `/chats/${chat.off}`);
      await page.waitForSelector('[data-conversation=ready]');
      await page.click('[data-attach]');
      assert.equal((await page.locator('[data-attach-album]').innerText()).trim(), 'From an album'); pass();
      await page.click('[data-attach-album]');
      await page.waitForSelector(`[data-album-option="${weekend}"] [data-album-photo]`);
      assert.deepEqual(await page.locator('[data-album-option]').evaluateAll(es => es.map(e => e.dataset.albumOption)), [weekend, adultOnly], 'only albums shared in a connected mode'); pass();
      assert.deepEqual((await page.locator(`[data-album-option="${weekend}"] [data-album-photo]`).evaluateAll(es => es.map(e => e.dataset.albumPhoto))).sort(), [standard, adult].sort(), 'approved photos only'); pass();
      assert.ok(await page.isDisabled(`[data-album-photo="${adult}"] input`), 'the adult photo can\'t be chosen here'); pass();
      assert.ok((await page.locator(`[data-album-option="${weekend}"] [data-album-explicit-off]`).innerText()).includes('Recipient does not allow adult content.')); pass();
      await page.click(`[data-album-photo="${standard}"]`);
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `no sideways scroll at ${width} px`); pass();
      if (output) await page.screenshot({ path: `${output}/chat-album-picker-${width}.png` });
      if (width === 1280) {
        // D470: share the whole album from the picker; its card appears in the thread.
        const [shared] = await Promise.all([page.waitForResponse(q => q.url().includes(`/conversations/${chat.off}/albums/${weekend}/share`)), page.click(`[data-album-share-button="${weekend}"]`)]);
        assert.equal(shared.status(), 201); pass();
        await page.waitForSelector('[data-album-picker]', { state: 'detached' });
        await page.waitForSelector('[data-album-share-open=true] [data-album-share-stop]'); pass();
        continue;
      }
      if (width === 390) {
        const [posted] = await Promise.all([page.waitForRequest(q => q.url().includes(`/conversations/${chat.off}/photos/album`) && q.method() === 'POST'), page.click('[data-album-send]')]);
        assert.deepEqual(JSON.parse(posted.postData()), { albumId: weekend, photoId: standard }); pass();
        assert.equal((await posted.response()).status(), 201); pass();
        await page.waitForSelector('[data-album-picker]', { state: 'detached' });
        await page.waitForSelector('[data-message] img.chat-photo'); pass();
        // Issue 685: a photo in the chat opens large in the viewer.
        await page.locator('[data-chat-photo-open]').last().click();
        await page.waitForSelector('[data-lightbox=chat] [data-lightbox-image]'); pass();
        assert.equal(await page.locator('[data-lightbox=chat] [data-lightbox-thumb]').count(), 0, 'one photo: no strip'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `chat viewer: no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/chat-photo-viewer-${width}.png` });
        await page.keyboard.press('Escape');
        await page.waitForSelector('[data-lightbox=chat]', { state: 'detached' }); pass();
      } else await page.keyboard.press('Escape');
    }
    await context.close();

    // ---- D479 (issue 569): Ask to see albums. off asks snd from the profile's menu; snd gets Share an album and Not now; the
    // asker is never told how it was answered; one request per pair per 30 days, either way round.
    const ask = (who, whom) => call(tk[who], `/api/people/${pid[whom]}/album-request`, { method: 'POST' });
    const requestCard = async (who, conversation) => (await list(who, conversation)).filter(m => m.kind === 'albumRequest').at(-1);
    const sndNotes = await sql(`SELECT count(*) FROM notifications WHERE account_id = '${id.snd}' AND kind = 'Message'`), sndUnread = await unread('snd', chat.off);
    {
      const { context, page } = await signIn('off');
      await page.goto(`${web}/people/${pid.snd}`);
      await page.waitForSelector('[data-person=ready]');
      await page.click('[data-safety-menu]');
      assert.equal((await page.locator('[data-ask-albums]').innerText()).trim(), 'Ask to see albums'); pass();
      const [asked] = await Promise.all([page.waitForResponse(q => q.url().includes(`/people/${pid.snd}/album-request`)), page.click('[data-ask-albums]')]);
      assert.equal(asked.status(), 201); pass();
      assert.equal((await page.locator('[data-message-status=album-request-sent]').innerText()).trim(), 'Request sent.'); pass();
      await page.setViewportSize({ width: 390, height: 844 });
      await page.click('[data-safety-menu]');
      await page.click('[data-ask-albums]');
      await page.waitForSelector('[data-message-status=album-request-limit]');
      assert.equal((await page.locator('[data-message-status=album-request-limit]').innerText()).trim(), "You can't ask to see albums again yet."); pass();
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no sideways scroll on the profile at 390 px'); pass();
      await page.goto(`${web}/chats/${chat.off}`);
      await page.waitForSelector('[data-album-request-text=asked]');
      assert.equal((await page.locator('[data-album-request-text=asked]').last().innerText()).trim(), 'You asked to see their albums.'); pass();
      assert.equal(await page.locator('[data-album-request-share], [data-album-request-not-now]').count(), 0, 'the asker has no buttons'); pass();
      if (output) await page.screenshot({ path: `${output}/album-request-asker-390.png` });
      await context.close();
    }
    let asked = await requestCard('off', chat.off);
    assert.deepEqual([asked?.mine, asked?.albumRequest?.pending, asked?.text], [true, false, ''], 'the asker\'s card'); pass();
    // Before the owner opens the chat (reading it marks it read).
    assert.equal(await unread('snd', chat.off), sndUnread + 1, 'and it counts as unread for them'); pass();
    const offAsked = await requestCard('snd', chat.off);
    assert.deepEqual([offAsked?.mine, offAsked?.albumRequest?.pending, offAsked?.albumRequest?.id], [false, true, asked.albumRequest.id], 'the owner\'s card has the buttons'); pass();
    assert.equal(Number(await sql(`SELECT count(*) FROM notifications WHERE account_id = '${id.snd}' AND kind = 'Message'`)), Number(sndNotes) + 1, 'the owner is notified'); pass();
    assert.deepEqual(code(await ask('off', 'snd')), [409, 'album-request-limit'], 'once per pair per 30 days'); pass();
    assert.deepEqual(code(await ask('snd', 'off')), [409, 'album-request-limit'], 'either way round'); pass();
    assert.deepEqual(code(await ask('yes', 'snd')), [404, 'not-available'], 'disconnected: refused'); pass();
    assert.deepEqual(code(await ask('yes', 'off')), [404, 'not-available'], 'never connected: refused'); pass();
    assert.deepEqual(code(await ask('off', 'off')), [404, 'not-available'], 'not yourself'); pass();
    // Not now (noid asks snd): only the owner's card changes; the asker's is exactly as it was.
    r = await ask('noid', 'snd');
    assert.equal(r.status, 201); pass();
    const noidBefore = JSON.stringify(await requestCard('noid', chat.noid));
    const noidRequest = r.body.albumRequest.id;
    assert.equal((await call(tk.noid, `/api/album-requests/${noidRequest}/not-now`, { method: 'POST' })).status, 404, 'only the owner answers'); pass();
    r = await call(tk.snd, `/api/album-requests/${noidRequest}/not-now`, { method: 'POST' });
    assert.deepEqual([r.status, r.body.albumRequest?.pending], [200, false]); pass();
    assert.equal((await call(tk.snd, `/api/album-requests/${noidRequest}/not-now`, { method: 'POST' })).status, 200, 'answering twice is harmless'); pass();
    assert.equal(JSON.stringify(await requestCard('noid', chat.noid)), noidBefore, 'the asker isn\'t told'); pass();
    assert.equal((await requestCard('snd', chat.noid))?.albumRequest?.pending, false); pass();
    assert.deepEqual(code(await ask('noid', 'snd')), [409, 'album-request-limit'], 'still one per 30 days, never saying why'); pass();
    assert.equal(await sql(`SELECT answer FROM album_requests WHERE id = '${noidRequest}'`), 'not-now'); pass();
    // Share an album (snd, in the chat with off): the D470 dialog; sharing answers the request.
    const asks = await album('Asked', ['friends']); const askedPhoto = await fixture(id.snd, asks);
    {
      const { context, page } = await signIn('snd');
      for (const width of [390, 1280]) {
        await page.setViewportSize({ width, height: width > 500 ? 900 : 844 });
        await page.goto(`${web}/chats/${chat.off}`);
        await page.waitForSelector(`[data-album-request="${offAsked.albumRequest.id}"][data-album-request-pending=true]`);
        assert.equal((await page.locator('[data-album-request-text=received]').last().innerText()).trim(), 'Asked to see your albums'); pass();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `no sideways scroll at ${width} px`); pass();
        if (output) await page.screenshot({ path: `${output}/album-request-owner-${width}.png` });
        await page.click('[data-album-request-share]');
        await page.waitForSelector(`[data-album-option="${asks}"] [data-album-photo="${askedPhoto}"]`); pass();
        if (width === 390) { await page.keyboard.press('Escape'); continue; }
        const [shared] = await Promise.all([page.waitForResponse(q => q.url().includes(`/conversations/${chat.off}/albums/${asks}/share`)), page.click(`[data-album-share-button="${asks}"]`)]);
        assert.equal(shared.status(), 201); pass();
        await page.waitForSelector(`[data-album-request="${offAsked.albumRequest.id}"][data-album-request-pending=false]`); pass();
        assert.equal(await page.locator(`[data-album-request="${offAsked.albumRequest.id}"] [data-album-request-share]`).count(), 0); pass();
      }
      await context.close();
    }
    assert.equal(await sql(`SELECT answer FROM album_requests WHERE id = '${offAsked.albumRequest.id}'`), 'shared', 'sharing answered it'); pass();
    assert.equal((await requestCard('snd', chat.off))?.albumRequest?.pending, false); pass();
    asked = await requestCard('off', chat.off);
    assert.deepEqual([asked?.albumRequest?.pending, asked?.text], [false, ''], 'the asker\'s card is unchanged'); pass();
    console.log(`PASS: chat-albums (${passed} checks).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
