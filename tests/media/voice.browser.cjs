// Q208 (D525, issue 449): voice introductions end to end on the owned local stack.
// - The member uploads one clip from Photos. The API re-encodes it with ffmpeg (tags removed) and it waits for staff.
//   The member hears their own copy; nobody else can.
// - Wrong type, too long and too big are refused with their own answers.
// - Staff approve it. It then plays on the person page only in the modes the member chose, with the written introduction
//   as its text alternative.
// - Another member can report it from the profile's menu (and through the API, which keeps which clip it was).
// - Removing it takes it off the profile.
// Every person is fictional. Every clip is a synthetic tone made by ffmpeg, never a voice.
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, createStaff, memberToken, staffToken, rootAdminToken, cli, call, matchReady, sql } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
const ffmpeg = process.env.Media__Audio__FfmpegPath;

(async () => {
  if (process.env.Profiles__Voice__Enabled !== 'true' || !ffmpeg) throw new Error('media-voice needs Profiles__Voice__Enabled=true and Media__Audio__FfmpegPath (run-owned.cjs sets both when ffmpeg is installed).');
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'swoovr-voice-suite-'));
  const tone = (name, seconds, codec, format, ...extra) => {
    const file = path.join(folder, name);
    execFileSync(ffmpeg, ['-nostdin', '-loglevel', 'error', '-y', '-f', 'lavfi', '-i', `sine=frequency=330:duration=${seconds}`, ...extra, '-c:a', codec, '-f', format, file]);
    return fs.readFileSync(file);
  };
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const names = ['me', 'ada'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('voice-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Voice ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n);
      pid[n] = saved.body.publicId;
      for (const mode of ['friends', 'business']) await call(tokens[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[n]);
    }
    for (const mode of ['friends', 'business']) {
      const ask = await call(tokens.ada, '/api/requests', { method: 'POST', body: { to: pid.me, mode } });
      assert.equal(ask.status, 201, mode);
      assert.equal((await call(tokens.me, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200, mode);
    }
    const voiceOf = async (mode) => (await call(tokens.ada, `/api/profiles/${pid.me}?mode=${mode}`)).body?.modes?.find(m => m.id === mode)?.voice ?? null;

    // Refusals, through the web host's own proxy (the browser path): wrong type, too long, too big.
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.me.email); await page.fill('#password', members.me.password);
    await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
    const BFF = { 'X-Swoovr-Bff': '1' };
    const send = (buffer, name, mimeType) => page.request.post(web + '/bff/api/me/voice', { headers: BFF, multipart: { file: { name, mimeType, buffer } } });
    const problem = async r => [r.status(), (await r.json()).code];
    assert.deepEqual(await problem(await send(Buffer.from('\x89PNG\r\n\x1a\nnot audio'), 'fictional.png', 'image/png')), [415, 'voice-unsupported']); pass();
    assert.deepEqual(await problem(await send(tone('long.ogg', 40, 'libopus', 'ogg'), 'long.ogg', 'audio/ogg')), [400, 'voice-too-long']); pass();
    const big = await send(Buffer.concat([Buffer.from('OggS'), Buffer.alloc(2 * 1024 * 1024 + 70 * 1024)]), 'big.ogg', 'audio/ogg');
    assert.equal(big.status(), 413, 'more than 2 MB is refused'); pass();
    assert.equal(await sql(`SELECT count(*) FROM media_items WHERE purpose='voice'`), '0', 'nothing refused is stored'); pass();

    // Upload from Photos: re-encoded, tags removed, waiting for staff; only the owner hears it.
    await page.goto(web + '/me/photos');
    const panel = page.locator('[data-voice-panel]');
    await panel.waitFor(); pass();
    assert.equal(await panel.getAttribute('data-voice-panel'), 'none'); pass();
    const tagged = tone('hello.m4a', 4, 'aac', 'mp4', '-metadata', 'title=FictionalPrivateTitle', '-metadata', 'artist=FictionalArtist');
    assert.ok(tagged.includes('FictionalPrivateTitle'), 'the input carries tags');
    await page.locator('[data-voice-input]').setInputFiles({ name: 'hello.m4a', mimeType: 'audio/mp4', buffer: tagged });
    await page.waitForSelector('[data-voice-state=in-review]'); pass();
    assert.match(await page.textContent('[data-voice-state]'), /Waiting for approval\. Nobody else can hear it until our team approves it\./); pass();
    const clipId = await page.getAttribute('[data-voice-clip]', 'data-voice-clip');
    assert.equal(await sql(`SELECT status||'|'||content_type||'|'||screener||'|'||(object_key LIKE 'quarantine/%') FROM media_items WHERE id='${clipId}'`), 'Uncertain|audio/mp4|manual-review|true'); pass();
    const own = await page.getAttribute('[data-voice-preview]', 'src');
    assert.match(own, /^\/media\/[0-9a-f]{32}\.voice-own\./); pass();
    const heard = await page.request.get(web + own);
    assert.equal(heard.status(), 200); pass();
    assert.equal(heard.headers()['content-type'], 'audio/mp4'); pass();
    const stored = await heard.body();
    assert.equal(stored.subarray(4, 8).toString(), 'ftyp', 'kept as MP4 audio'); pass();
    assert.ok(!stored.includes('FictionalPrivateTitle') && !stored.includes('FictionalArtist') && !stored.includes('Lavf'), 'every tag and the encoder name removed'); pass();
    const ranged = await page.request.get(web + own, { headers: { Range: 'bytes=0-15' } });
    assert.equal(ranged.status(), 206, 'audio players can ask for ranges'); pass();
    const adaPage = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
    await adaPage.goto(web + '/account/sign-in?intro=done');
    await adaPage.fill('#username', members.ada.email); await adaPage.fill('#password', members.ada.password);
    await Promise.all([adaPage.waitForURL(web + '/explore'), adaPage.click('#kc-login')]);
    // Links are signed and issued only to the owner; changing the variant breaks the signature.
    assert.equal((await adaPage.request.get(web + own.replace('.voice-own.', '.voice.'))).status(), 404, "the owner's link can't be turned into a public one"); pass();
    assert.ok(!JSON.stringify((await call(tokens.ada, `/api/profiles/${pid.me}?mode=friends`)).body).includes(clipId), 'no link to it is issued to anyone else'); pass();
    assert.equal(await voiceOf('friends'), null, 'nothing shown before approval'); pass();

    // Where it plays, and the written introduction (text alternative), from the panel.
    await page.check('[data-voice-mode=friends]');
    await page.waitForSelector('[data-voice-modes="friends"]'); pass();
    await page.fill('[data-voice-text]', 'Hi, I love early coffee and long walks.');
    await page.click('[data-voice-text-save]');
    await page.waitForSelector('[data-voice-status=saved]'); pass();
    assert.equal(await voiceOf('friends'), null, 'choosing a mode shows nothing until approval'); pass();
    if (output) await page.screenshot({ path: output + '/voice-panel-review-1440.png', fullPage: true });

    // Staff approve it in photo review (Support may; the review acknowledgement comes first).
    const root = await rootAdminToken(browser);
    const sup = await createStaff('voice-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const supToken = await staffToken(browser, sup); await call(supToken, '/api/session');
    assert.equal((await call(supToken, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    const queue = await call(supToken, '/api/admin/media/review?kind=voice');
    assert.ok(JSON.stringify(queue.body).includes(clipId), 'the clip is in the photo review queue under voice'); pass();
    assert.equal((await call(supToken, `/api/admin/media/${clipId}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_STANDARD' } })).status, 200); pass();
    assert.equal(await sql(`SELECT status||'|'||(object_key LIKE 'voice/%') FROM media_items WHERE id='${clipId}'`), 'Passed|true'); pass();

    // The person page: only in the chosen mode, with an accessible player and its text.
    const shown = await voiceOf('friends');
    assert.equal(shown?.id, clipId); pass();
    assert.equal(shown.text, 'Hi, I love early coffee and long walks.'); pass();
    assert.equal(await voiceOf('business'), null, 'never in a mode the member did not choose'); pass();
    await adaPage.goto(web + `/people/${pid.me}?mode=friends`);
    const block = adaPage.locator(`[data-person-voice="${clipId}"]`);
    await block.waitFor(); pass();
    const audio = block.locator('audio[data-person-voice-audio]');
    assert.equal(await audio.getAttribute('controls'), '', 'the browser player brings its own play button'); pass();
    assert.equal(await audio.getAttribute('aria-labelledby'), 'voice-heading'); pass();
    assert.equal((await adaPage.textContent('#voice-heading')).trim(), 'Voice introduction'); pass();
    assert.equal((await block.locator('[data-person-voice-text]').textContent()).trim(), 'Hi, I love early coffee and long walks.'); pass();
    const playedSrc = await audio.getAttribute('src');
    const played = await adaPage.request.get(web + playedSrc);
    assert.deepEqual([played.status(), played.headers()['content-type']], [200, 'audio/mp4']); pass();
    if (output) await adaPage.screenshot({ path: output + '/voice-person-1440.png', fullPage: true });
    await adaPage.goto(web + `/people/${pid.me}?mode=business`);
    await adaPage.waitForSelector('[data-safety-menu]');
    assert.equal(await adaPage.locator('[data-person-voice]').count(), 0, 'not in Business'); pass();

    // Report voice introduction, from the profile's menu.
    await adaPage.goto(web + `/people/${pid.me}?mode=friends`);
    await adaPage.click('[data-safety-menu]');
    await adaPage.click('[data-report-voice-open]');
    await adaPage.waitForSelector('[data-member-dialog=report-voice] [data-report-form]'); pass();
    assert.match(await adaPage.textContent('[data-member-dialog=report-voice]'), /voice introduction/); pass();
    await adaPage.keyboard.press('Escape');
    const report = await call(tokens.ada, '/api/reports', { method: 'POST', body: { subjectType: 'voice', subjectId: clipId, category: 'harassment', block: false } });
    assert.ok([200, 201].includes(report.status), 'a voice introduction can be reported: ' + report.status); pass();
    assert.equal(report.body.subjectType, 'voice', 'the report keeps which clip it was'); pass();
    assert.equal(await sql(`SELECT count(*) FROM reports WHERE id='${report.body.id}' AND subject_account_id IS NOT NULL`), '1'); pass();
    const mine = await call(tokens.me, '/api/reports', { method: 'POST', body: { subjectType: 'voice', subjectId: clipId, category: 'harassment', block: false } });
    assert.ok(mine.status >= 400, 'nobody reports their own clip'); pass();

    // Removing it takes it off the profile.
    await page.goto(web + '/me/photos');
    await page.waitForSelector('[data-voice-state=approved]'); pass();
    if (output) await page.screenshot({ path: output + '/voice-panel-approved-1440.png', fullPage: true });
    // PR 875 review: with audio processing unavailable (no ffmpeg), the clip's status and Remove still show (removing needs
    // only the media store); recording and uploading don't. The panel's own read is answered as the API does without ffmpeg.
    await page.route('**/bff/api/me/voice', async route => {
      if (route.request().method() !== 'GET') return route.continue();
      const response = await route.fetch();
      const body = await response.json();
      return route.fulfill({ response, json: { ...body, available: false } });
    });
    await page.goto(web + '/me/photos');
    await page.waitForSelector('[data-voice-unavailable]');
    assert.equal(await page.locator('[data-voice-state=approved]').count(), 1, 'unavailable: the clip status still shows'); pass();
    assert.equal(await page.locator('[data-voice-remove]').count(), 1, 'unavailable: Remove still shows'); pass();
    assert.equal(await page.locator('[data-voice-input], [data-voice-record]').count(), 0, 'unavailable: no recording or upload'); pass();
    await page.click('[data-voice-remove]');
    await page.waitForSelector('[data-voice-status=removed]'); pass();
    await page.unroute('**/bff/api/me/voice');
    assert.equal(await voiceOf('friends'), null, 'removed: nothing plays'); pass();
    assert.equal((await adaPage.request.get(web + playedSrc)).status(), 404, 'its old link stops working'); pass();

    // PR 878 review: a recording that reaches the time limit is stopped by the panel's own timer (outside Blazor's event
    // handling) and sent; the panel must leave "Sending your clip…" when the upload finishes or fails. The microphone is a
    // synthetic tone (an oscillator), and the panel's read is answered with a 2-second limit so the timer fires quickly.
    const rec = await context.newPage();
    await rec.addInitScript(() => {
      navigator.mediaDevices.getUserMedia = async () => {
        const audio = new AudioContext(); await audio.resume().catch(() => {});
        const tone = audio.createOscillator(); const out = audio.createMediaStreamDestination();
        tone.connect(out); tone.start(); return out.stream;
      };
    });
    await rec.route('**/bff/api/me/voice', async route => {
      if (route.request().method() !== 'GET') return route.continue();
      const response = await route.fetch();
      return route.fulfill({ response, json: { ...(await response.json()), maxSeconds: 2 } });
    });
    const recordToLimit = async () => {
      await rec.goto(web + '/me/photos');
      await rec.waitForSelector('[data-voice-record]:not([disabled])');
      await rec.click('[data-voice-record]');
      await rec.waitForSelector('[data-voice-recording]');
      // Nobody presses Stop: the timer stops and sends it.
      await rec.waitForFunction(() => { const s = document.querySelector('[data-voice-status]')?.getAttribute('data-voice-status'); return s && s !== 'uploading'; }, null, { timeout: 30000 });
      return rec.getAttribute('[data-voice-status]', 'data-voice-status');
    };
    assert.equal(await recordToLimit(), 'checking', 'the time limit sends the clip and the panel shows it saved'); pass();
    assert.equal(await rec.locator('[data-voice-recording]').count(), 0, 'the recording state is gone'); pass();
    assert.equal(await rec.locator('[data-voice-record][disabled]').count(), 0, 'the panel is usable again'); pass();
    await rec.route('**/bff/api/me/voice', route => route.request().method() === 'POST'
      ? route.fulfill({ status: 503, contentType: 'application/problem+json', body: JSON.stringify({ status: 503, code: 'voice-unavailable', detail: 'Voice clips are unavailable right now. Try again later.' }) })
      : route.fallback());
    assert.equal(await recordToLimit(), 'voice-unavailable', 'a refused upload at the time limit shows its answer'); pass();
    const refusedText = (await rec.textContent('[data-voice-status]')).trim();
    assert.ok(refusedText.length > 0 && !/Sending your clip/.test(refusedText), 'the panel shows the refusal, not the sending state: ' + refusedText); pass();
    await rec.close();
    console.log(`PASS media-voice: ${passed} checks.`);
  } finally {
    await browser.close();
    fs.rmSync(folder, { recursive: true, force: true });
  }
})().catch(error => { console.error(error); process.exit(1); });
