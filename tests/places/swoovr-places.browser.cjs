// D491 (issue 712, Q204 A): Swoovr places. Admin adds, edits, retires and restores (audited, ids only); Support only reads;
// members search listed and claimed places, never retired ones; Admin › Places lists them with the form. Fictional data only.
// D529 (issue 824): Admin › Places tabs, Needs attention, pages, the place page with back navigation, Add a place (Google Maps
// off by default: manual only), keyboard, light/dark, desktop/phone, no overlapping controls, Support's read-only view.
// D531 (issue 826): ownership. Admin (MFA) assigns, transfers and removes an owner (confirmed in a dialog); the list's
// Ownership column and filter; the place page's owner, claim status and timestamps; Support reads without the verification
// reference; members see "claimed" and never the owner; audit with ids only.
// D530 (issue 825): with Google Maps off (the default) a re-run check, a link review and a link ask nothing and change nothing;
// the place page's Google Maps card in its reachable states (not linked; linked with a stored outcome), Needs attention from a
// stored outcome, Remove link, and Support's view.
// D532 (issue 828): the cover photo (authorised upload, photo review, replace, remove, credit) and Google photos off by default.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createMember, createStaff, memberToken, staffToken, rootAdminToken, fillStaffOtp, call, sql, matchReady, cli } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
const { synthetic } = require('../media/synthetic-images.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const root = await rootAdminToken(browser);
    const adm = await createStaff('places-adm'), sup = await createStaff('places-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const st = await staffToken(browser, adm); await call(st, '/api/session');
    const support = await staffToken(browser, sup); await call(support, '/api/session');
    const member = await createMember('places-mem'); await cli('beta', 'add', member.email);
    const mt = await memberToken(browser, member);
    assert.equal((await call(mt, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Places' } })).status, 200); await matchReady(mt);
    const tag = Date.now().toString(36);
    const body = extra => ({ name: `Fictional Grounds ${tag}`, kind: 'cafe', addressLine1: '7 Fictional St', addressLine2: null, suburb: 'Adelaide', state: 'SA', postcode: '5000',
      country: 'au', latitude: -34.9285, longitude: 138.6007, phone: '+61 8 0000 0000', website: 'https://grounds.example.test', ...extra });
    const add = extra => call(st, '/api/admin/swoovr-places', { method: 'POST', body: body(extra) });
    const search = (q, token = mt) => call(token, `/api/swoovr-places?q=${encodeURIComponent(q)}`);

    // Only staff manage them; Support reads; members can't read the admin list.
    assert.equal((await call(mt, '/api/admin/swoovr-places')).status, 403); pass();
    assert.equal((await call(support, '/api/admin/swoovr-places')).status, 200); pass();
    assert.equal((await call(support, '/api/admin/swoovr-places', { method: 'POST', body: body() })).status, 403, 'Support can view only'); pass();
    // Validation.
    for (const bad of [{ name: '' }, { kind: 'nightclub' }, { addressLine1: '' }, { suburb: '' }, { country: 'AUS' }, { latitude: 10, longitude: null },
      { latitude: 95, longitude: 0 }, { phone: 'call me' }, { website: 'http://insecure.example.test' }])
      assert.equal((await add(bad)).status, 400, JSON.stringify(bad));
    pass();

    // Added: listed, with its full address; the country is stored upper case.
    const grounds = await add();
    assert.equal(grounds.status, 200, JSON.stringify(grounds.body));
    assert.deepEqual([grounds.body.status, grounds.body.country, grounds.body.address, grounds.body.canEdit], ['listed', 'AU', '7 Fictional St, Adelaide SA 5000, Australia', true]); pass();
    // Members find it by name or suburb, case and accents ignored, with the address and no staff details.
    let found = await search(`fictional GROUNDS ${tag}`);
    assert.equal(found.status, 200, JSON.stringify(found.body));
    assert.deepEqual(found.body, [{ id: grounds.body.id, name: `Fictional Grounds ${tag}`, kind: 'cafe', address: '7 Fictional St, Adelaide SA 5000, Australia', claimed: false }]); pass();
    assert.equal((await search('a')).status, 400, 'at least two letters'); pass();
    assert.equal((await search('x'.repeat(61))).status, 400, 'at most sixty'); pass();
    // Edit.
    const edited = await call(st, `/api/admin/swoovr-places/${grounds.body.id}`, { method: 'PUT', body: body({ name: `Fictional Grounds Café ${tag}`, addressLine2: 'Level 2' }) });
    assert.equal(edited.status, 200);
    assert.equal(edited.body.address, '7 Fictional St, Level 2, Adelaide SA 5000, Australia'); pass();
    assert.equal((await search(`grounds cafe ${tag}`)).body.length, 1, 'café matches cafe'); pass();
    // Retired: gone for members; restored: back.
    assert.equal((await call(st, `/api/admin/swoovr-places/${grounds.body.id}/retire`, { method: 'POST' })).body.status, 'retired'); pass();
    assert.deepEqual((await search(tag)).body, [], 'members never see a retired place'); pass();
    assert.equal((await call(support, `/api/admin/swoovr-places/${grounds.body.id}/restore`, { method: 'POST' })).status, 403, 'Support cannot restore'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places/${grounds.body.id}/restore`, { method: 'POST' })).body.status, 'listed'); pass();
    assert.equal((await search(tag)).body.length, 1); pass();
    // Admin list filters.
    assert.ok((await call(st, `/api/admin/swoovr-places?q=${tag}&status=listed`)).body.some(p => p.id === grounds.body.id)); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?q=${tag}&status=retired`)).body.length, 0); pass();
    assert.equal((await call(st, '/api/admin/swoovr-places?status=gone')).status, 400); pass();
    // Audited with ids only.
    assert.ok(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'swoovr-place.%' AND target_id = '${grounds.body.id}'`)) >= 4); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'swoovr-place.%' AND detail ILIKE '%Fictional%'`), '0'); pass();

    // D528 (issue 823): structured details. Hours (overnight, several openings, 24 hours, closed vs unknown), the venue's IANA
    // time zone, a relative price level and the phone's parts; an older client's edit keeps them; members read them on the
    // place card (listed and claimed only), with no staff or owner details. Fictional place, 2KW-shaped hours.
    const twoKw = [...['sunday', 'monday', 'tuesday', 'wednesday', 'thursday'].map(day => ({ day, state: 'open', intervals: [{ opens: '12:00', closes: '00:00', nextDay: true }] })),
      ...['friday', 'saturday'].map(day => ({ day, state: 'open', intervals: [{ opens: '12:00', closes: '02:00', nextDay: true }] }))];
    const detailed = await add({ name: `Fictional Details ${tag}`, kind: 'bar', phone: '+61 8 8212 5511', hours: { days: twoKw }, timeZone: 'Australia/Adelaide', priceLevel: 'moderate', regionName: 'South Australia' });
    assert.equal(detailed.status, 200, JSON.stringify(detailed.body));
    assert.deepEqual([detailed.body.timeZone, detailed.body.priceLevel, detailed.body.regionName, detailed.body.hours.days.length], ['Australia/Adelaide', 'moderate', 'South Australia', 7]); pass();
    assert.deepEqual(detailed.body.phoneParts, { e164: '+61882125511', countryCallingCode: '+61', areaCode: '8', subscriber: '8212 5511', extension: null }, 'phone parts (D524)'); pass();
    assert.equal(grounds.body.priceLevel, 'unknown', 'a place without a price level is unknown, never free'); pass();
    for (const bad of [{ timeZone: 'UTC' }, { timeZone: '+10:30' }, { timeZone: 'Australia/Nowhere' }, { priceLevel: 'cheap' },
      { hours: { days: [{ day: 'monday', state: 'open', intervals: [{ opens: '18:00', closes: '02:00' }] }] } },
      { hours: { days: [{ day: 'monday', state: 'closed', intervals: [{ opens: '09:00', closes: '17:00' }] }] } },
      { hours: { days: [{ day: 'friday', state: 'open', intervals: [{ opens: '12:00', closes: '02:00', nextDay: true }] }, { day: 'saturday', state: 'open', intervals: [{ opens: '01:00', closes: '05:00' }] }] } }])
      assert.equal((await add(bad)).status, 400, JSON.stringify(bad));
    pass();
    // An edit from a client that doesn't know the details keeps them.
    const older = await call(st, `/api/admin/swoovr-places/${detailed.body.id}`, { method: 'PUT', body: body({ name: `Fictional Details ${tag}`, kind: 'bar', phone: '+61 8 8212 5511' }) });
    assert.deepEqual([older.status, older.body.timeZone, older.body.priceLevel, older.body.hours?.days.length], [200, 'Australia/Adelaide', 'moderate', 7], 'kept'); pass();
    assert.equal((await call(support, `/api/admin/swoovr-places/${detailed.body.id}`, { method: 'PUT', body: body({ priceLevel: 'free' }) })).status, 403, 'Support cannot edit details'); pass();
    // Members: the card.
    const cardOf = (id, token = mt) => call(token, `/api/swoovr-places/${id}`);
    const shown = await cardOf(detailed.body.id);
    assert.equal(shown.status, 200, JSON.stringify(shown.body));
    assert.deepEqual(Object.keys(shown.body).sort(), ['address', 'claimed', 'country', 'cover', 'hours', 'id', 'kind', 'name', 'phone', 'phoneParts', 'priceLevel', 'timeZone', 'today', 'website'].sort(),
      'no staff, owner or provider fields'); pass();
    assert.deepEqual([shown.body.priceLevel, shown.body.timeZone, shown.body.address], ['moderate', 'Australia/Adelaide', '7 Fictional St, Adelaide SA 5000, Australia']); pass();
    const venueDay = new Intl.DateTimeFormat('en-AU', { timeZone: 'Australia/Adelaide', weekday: 'long' }).format(new Date()).toLowerCase();
    assert.equal(shown.body.today?.hours.day, venueDay, 'today is the venue\'s own day'); pass();
    assert.equal((await cardOf(grounds.body.id)).body.hours, null, 'unknown hours stay unknown'); pass();
    assert.equal((await cardOf(crypto.randomUUID())).status, 404); pass();
    await call(st, `/api/admin/swoovr-places/${detailed.body.id}/retire`, { method: 'POST' });
    assert.equal((await cardOf(detailed.body.id)).status, 404, 'a retired place has no card'); pass();
    await call(st, `/api/admin/swoovr-places/${detailed.body.id}/restore`, { method: 'POST' });

    // D529 (issue 824): the new admin routes are staff only; Support needs no MFA elevation to ask about previews.
    assert.equal((await call(mt, `/api/admin/swoovr-places/${grounds.body.id}`)).status, 403, 'members never open a place in Admin'); pass();
    assert.equal((await call(mt, '/api/admin/swoovr-places/google-preview')).status, 403); pass();
    assert.equal((await call(support, `/api/admin/swoovr-places/${grounds.body.id}`)).body.canEdit, false, 'Support reads only'); pass();
    const availability = await call(support, '/api/admin/swoovr-places/google-preview');
    assert.deepEqual([availability.status, availability.body.available, availability.body.status], [200, false, 'disabled'], 'Google Maps is off by default'); pass();
    const offPreview = await call(support, '/api/admin/swoovr-places/google-preview', { method: 'POST', body: { url: 'https://maps.app.goo.gl/FictionalToken' } });
    assert.deepEqual([offPreview.status, offPreview.body.status, offPreview.body.prefill], [200, 'disabled', null], 'off: no provider call, no suggestion'); pass();
    assert.ok((await call(st, `/api/admin/swoovr-places?view=attention&q=${tag}`)).body.some(p => p.id === grounds.body.id && p.attention.includes('no-hours')), 'Needs attention: no hours'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?view=attention&q=${encodeURIComponent('fictional details ' + tag)}`)).body.length, 0, 'a place with its details needs nothing'); pass();
    // Enough places for a second page (25 a page).
    for (let i = 0; i < 26; i++) assert.equal((await add({ name: `Fictional Page ${tag} ${String(i).padStart(2, '0')}`, latitude: null, longitude: null })).status, 200);
    pass();

    // Admin › Places in the browser (Admin with MFA).
    const signIn = async (context, who) => {
      const page = await context.newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', who.email); await page.fill('#password', who.password); await page.click('#kc-login');
      await fillStaffOtp(page, who); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return page;
    };
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await signIn(context, adm);
    const theme = scheme => page.evaluate(t => { document.documentElement.dataset.theme = t; }, scheme); // as the Theme button does
    // No two controls overlap (buttons and links in the given containers), and nothing scrolls sideways.
    const noOverlap = async (label, selector) => {
      const clash = await page.evaluate(sel => {
        const boxes = [...document.querySelectorAll(sel)].flatMap(c => [...c.querySelectorAll('a, button, input, select')])
          .filter(e => !e.classList.contains('sr-only') && e.type !== 'hidden' && e.offsetWidth > 0).map(e => [e, e.getBoundingClientRect()]);
        for (let i = 0; i < boxes.length; i++) for (let j = i + 1; j < boxes.length; j++) {
          const [a, r] = boxes[i], [b, q] = boxes[j];
          if (a.contains(b) || b.contains(a)) continue;
          if (r.left < q.right - 1 && q.left < r.right - 1 && r.top < q.bottom - 1 && q.top < r.bottom - 1) return `${a.outerHTML.slice(0, 50)} / ${b.outerHTML.slice(0, 50)}`;
        }
        return document.documentElement.scrollWidth > window.innerWidth + 1 ? 'sideways scroll' : null;
      }, selector);
      assert.equal(clash, null, `no overlapping controls: ${label}`); pass();
    };

    // Tabs: All places by default, as on Bot conversations; URL state and back navigation; keyboard.
    await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]');
    assert.equal(await page.locator(`[data-place="${grounds.body.id}"]`).getAttribute('data-place-state'), 'listed'); pass();
    assert.ok(await page.locator('[data-nav-places][aria-current=page]').count() >= 1, 'nav marks Places'); pass();
    assert.deepEqual(await page.locator('nav.ui-tabs [data-places-tab]').evaluateAll(t => t.map(a => a.dataset.placesTab)), ['all', 'add', 'attention']); pass();
    assert.equal(await page.locator('[data-places-tab=all]').getAttribute('aria-current'), 'page', 'All places is the default'); pass();
    assert.equal(await page.locator('[data-place-form]').count(), 0, 'no form above the list'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor: All places'); pass();
    await page.focus('[data-places-tab=attention]'); await page.keyboard.press('Enter');
    await page.waitForURL(/tab=attention/); await page.waitForSelector('[data-places-tab=attention][aria-current=page]'); pass();
    await page.goBack(); await page.waitForURL(u => !u.href.includes('tab=attention')); await page.waitForSelector('[data-places-tab=all][aria-current=page]'); pass();
    // Needs attention with its reasons.
    await page.goto(admin + `/places?tab=attention&q=${tag}`); await page.waitForSelector('[data-places]');
    assert.match(await page.locator(`[data-place="${grounds.body.id}"] [data-place-attention]`).innerText(), /No opening hours/); pass();
    assert.equal(await page.locator(`[data-place="${detailed.body.id}"]`).count(), 0, 'a complete place is not listed'); pass();
    // Filters (status, kind) keep their room under the row (issue 815) and the URL holds them.
    await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]');
    await page.locator('[data-places-search] [name=kind]').selectOption('bar'); await page.locator('[data-places-search-go]').click();
    await page.waitForURL(/kind=bar/); await page.waitForSelector(`[data-place="${detailed.body.id}"]`);
    assert.equal(await page.locator(`[data-place="${grounds.body.id}"]`).count(), 0, 'kind filter'); pass();
    // Pages.
    await page.goto(admin + `/places?q=${encodeURIComponent('fictional page ' + tag)}`); await page.waitForSelector('[data-places]');
    assert.equal(await page.locator('[data-place]').count(), 25); pass();
    await page.locator('[data-places-page=next]').click(); await page.waitForURL(/page=2/); await page.waitForSelector('[data-places="1"]'); pass();
    // The place page, and back to the list as it was.
    await page.goto(admin + `/places?q=${tag}&status=listed`); await page.waitForSelector('[data-places]');
    await page.locator(`[data-place="${detailed.body.id}"] [data-place-open]`).click();
    await page.waitForSelector(`[data-place-page="${detailed.body.id}"]`);
    assert.equal(await page.locator('[data-place-back]').getAttribute('href'), `/places?q=${tag}&status=listed`); pass();
    assert.equal(await page.locator('[data-place-hours-lines] li').count(), 7, 'the week on the place page'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor: place page'); pass();
    await page.locator('[data-place-back]').click(); await page.waitForURL(u => u.href.includes(`q=${tag}`) && u.href.includes('status=listed')); await page.waitForSelector('[data-places]'); pass();

    // Add a place: Google Maps is off by default, so the tab is manual only; typed values survive a refused save.
    await page.goto(admin + '/places?tab=add'); await page.waitForSelector('[data-place-form=new]');
    assert.equal(await page.locator('[data-place-google]').getAttribute('data-place-google'), 'disabled'); pass();
    assert.match(await page.locator('[data-place-google-off]').innerText(), /turned off.*by hand/s); pass();
    assert.ok(await page.locator('[data-place-retrieve]').isDisabled() && await page.locator('[data-place-google-url]').isDisabled(), 'retrieve is disabled'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor: Add a place'); pass();
    const form = page.locator('[data-place-form=new]');
    await form.locator('[name=name]').fill(`Fictional Comma ${tag}`); await form.locator('[name=kind]').selectOption('park');
    await form.locator('[name=line1]').fill('2 Fictional Rd'); await form.locator('[name=suburb]').fill('Norwood'); await form.locator('[name=country]').fill('AU');
    await form.locator('[name=latitude]').fill('-34,9285'); await form.locator('[name=longitude]').fill('138,6007');
    await form.locator('[data-place-save]').click();
    await page.waitForSelector('[data-result=invalid-request]'); pass(); // PR 739 review: refused, never dropped
    assert.equal(await page.locator('[data-place-form=new] [name=name]').inputValue(), `Fictional Comma ${tag}`, 'typed values are kept'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?q=${encodeURIComponent('fictional comma ' + tag)}`)).body.length, 0, 'not saved without its map point'); pass();
    // Enter in a field adds the place (never retrieves); then its own page opens.
    await page.goto(admin + '/places?tab=add'); await page.waitForSelector('[data-place-form=new]');
    await form.locator('[name=name]').fill(`Fictional Park ${tag}`); await form.locator('[name=kind]').selectOption('park');
    await form.locator('[name=line1]').fill('1 Fictional Rd'); await form.locator('[name=suburb]').fill('Norwood'); await form.locator('[name=country]').fill('AU');
    await form.locator('[name=suburb]').press('Enter');
    await page.waitForSelector('[data-result=added]');
    const parkId = await page.locator('[data-place-page]').getAttribute('data-place-page');
    assert.equal(await page.locator('[data-place-page]').getAttribute('data-place-state'), 'listed', 'added through the form'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'swoovr-place.added' AND target_id = '${parkId}' AND detail IS NULL`), '1', 'a manual add records no source'); pass();
    if (output) await page.screenshot({ path: `${output}/places-admin-1440.png`, fullPage: true });

    // Admin › Places: the weekly editor (copy the day above, closed, 24 hours, not known), time zone and price level.
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector(`[data-place-page="${parkId}"]`);
    const editor = page.locator(`[data-place-form="${parkId}"]`);
    assert.equal(await editor.locator('[data-place-hours-day]').count(), 7, 'one row a day'); pass();
    assert.equal(await editor.locator('[data-place-hours-day=monday] [data-place-hours-times]').isVisible(), false, 'times only when open at set times'); pass();
    const day = (d, state, times) => editor.locator(`[data-place-hours-day=${d}] [data-place-hours-state]`).selectOption(state)
      .then(() => times === undefined ? null : editor.locator(`[data-place-hours-day=${d}] [data-place-hours-times]`).fill(times));
    await day('monday', 'open', '7-11, 17:00-23:00'); await day('tuesday', 'same'); await day('wednesday', 'same');
    await day('thursday', 'open-24h'); await day('friday', 'open', '12:00-02:00'); await day('saturday', 'closed');
    await editor.locator('[data-place-time-zone]').fill('Australia/Adelaide'); await editor.locator('[data-place-price]').selectOption('inexpensive');
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the editor open'); pass();
    if (output) await page.screenshot({ path: `${output}/places-hours-editor-light-1440.png`, fullPage: true });
    await editor.locator('[data-place-save]').click(); await page.waitForSelector('[data-result=ok]');
    const park = (await call(st, `/api/admin/swoovr-places?q=${encodeURIComponent('fictional park ' + tag)}`)).body[0];
    assert.deepEqual(park.hours.days.map(d => [d.day, d.state, (d.intervals ?? []).map(i => `${i.opens}-${i.closes}${i.nextDay ? '+' : ''}`).join(' ')]),
      [['monday', 'open', '07:00-11:00 17:00-23:00'], ['tuesday', 'open', '07:00-11:00 17:00-23:00'], ['wednesday', 'open', '07:00-11:00 17:00-23:00'], ['thursday', 'open-24h', ''],
        ['friday', 'open', '12:00-02:00+'], ['saturday', 'closed', '']],
      'copied days, closed, overnight, 24 hours; Sunday left unknown'); pass();
    assert.deepEqual([park.timeZone, park.priceLevel], ['Australia/Adelaide', 'inexpensive']); pass();
    await page.goto(admin + `/places?q=${encodeURIComponent('fictional park ' + tag)}`); await page.waitForSelector('[data-places]');
    assert.match(await page.locator(`[data-place="${parkId}"] [data-place-details]`).innerText(), /Hours for 6 of 7 days · \$ · Australia\/Adelaide/); pass();
    // Saved hours come back into the editor; unreadable times are refused with the reason, and what was typed stays.
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector(`[data-place-page="${parkId}"]`);
    assert.equal(await editor.locator('[data-place-hours-day=friday] [data-place-hours-times]').inputValue(), '12:00-02:00'); pass();
    await day('sunday', 'open', 'noon till late'); await editor.locator('[data-place-save]').click();
    await page.waitForSelector('[data-result=invalid-request]');
    assert.match(await page.locator('[data-result=invalid-request]').innerText(), /Sunday/); pass();
    assert.equal(await editor.locator('[data-place-hours-day=sunday] [data-place-hours-times]').inputValue(), 'noon till late', 'typed hours are kept'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?q=${encodeURIComponent('fictional park ' + tag)}`)).body[0].hours.days.some(d => d.day === 'sunday'), false, 'not saved'); pass();
    // D530 (issue 825): Google Maps is off, so a check, a link review and a link ask nothing and change nothing.
    const offCheck = await call(support, `/api/admin/swoovr-places/${grounds.body.id}/check`, { method: 'POST' });
    assert.deepEqual([offCheck.status, offCheck.body.status, offCheck.body.proposed], [200, 'not-linked', null], 'an unlinked place is never checked'); pass();
    assert.equal((await call(mt, `/api/admin/swoovr-places/${grounds.body.id}/check`, { method: 'POST' })).status, 403, 'members never check a place'); pass();
    assert.equal((await call(support, `/api/admin/swoovr-places/${grounds.body.id}/link`, { method: 'POST', body: { placeId: 'ChIJFictional', revision: 0 } })).status, 403, 'Support never links'); pass();
    const offReview = await call(st, `/api/admin/swoovr-places/${grounds.body.id}/link/review`, { method: 'POST', body: { url: 'https://maps.app.goo.gl/FictionalToken' } });
    assert.deepEqual([offReview.status, offReview.body.status, offReview.body.placeId], [200, 'disabled', null], 'off: the review asks nothing'); pass();
    const placeId = `ChIJFictionalBrowser${tag}`;
    // The park is linked as a linked place would be (a stored Place ID and outcome); Google itself is never reached.
    await sql(`UPDATE swoovr_places SET google_place_id = '${placeId}', last_checked_at = now(), last_check_outcome = 'Changed' WHERE id = '${parkId}'`);
    const linkedPark = await call(support, `/api/admin/swoovr-places/${parkId}`);
    assert.deepEqual([linkedPark.body.googlePlaceId, linkedPark.body.lastCheckOutcome], [placeId, 'changed']); pass();
    assert.ok(linkedPark.body.attention.includes('check-changed'), 'Needs attention from the stored outcome'); pass();
    const offLinked = await call(support, `/api/admin/swoovr-places/${parkId}/check`, { method: 'POST' });
    assert.deepEqual([offLinked.body.status, offLinked.body.proposed], ['disabled', null]); pass();
    assert.match(offLinked.body.message, /turned off/); pass();
    assert.equal((await call(support, `/api/admin/swoovr-places/${parkId}`)).body.lastCheckedAt, linkedPark.body.lastCheckedAt, 'off: nothing recorded'); pass();
    const offApply = await call(st, `/api/admin/swoovr-places/${parkId}/check/apply`, { method: 'POST', body: { revision: linkedPark.body.revision, fingerprint: 'x', fields: ['name'] } });
    assert.deepEqual([offApply.status, offApply.body.code], [409, 'disabled'], 'off: nothing applied'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action IN ('swoovr-place.checked', 'swoovr-place.check-applied', 'swoovr-place.linked') AND target_id IN ('${parkId}', '${grounds.body.id}')`), '0', 'off: nothing audited'); pass();
    // The place page: not linked (link field off), and linked (the stored outcome, Re-run check off, Remove link).
    await page.goto(admin + `/places/${grounds.body.id}`); await page.waitForSelector(`[data-place-page="${grounds.body.id}"]`);
    assert.equal(await page.locator('[data-place-link]').getAttribute('data-place-link'), 'not-linked'); pass();
    assert.match(await page.locator('[data-place-check-off]').innerText(), /turned off.*can't be linked or checked/s); pass();
    assert.ok(await page.locator('[data-place-link-url]').isDisabled() && await page.locator('[data-place-link-review]').isDisabled(), 'linking is off'); pass();
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector(`[data-place-page="${parkId}"]`);
    assert.equal(await page.locator('[data-place-link]').getAttribute('data-place-link'), 'linked'); pass();
    assert.equal(await page.locator('[data-place-id]').innerText(), placeId); pass();
    assert.equal(await page.locator('[data-place-last-check]').getAttribute('data-place-last-check'), 'changed'); pass();
    assert.match(await page.locator('[data-place-needs-notice], .place-needs-notice').innerText(), /Google Maps has different details/); pass();
    assert.ok(await page.locator('[data-place-recheck]').isDisabled(), 'Re-run check is off'); pass();
    assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor: linked place page'); pass();
    await page.goto(admin + `/places?tab=attention&q=${encodeURIComponent('fictional park ' + tag)}`); await page.waitForSelector('[data-places]');
    assert.match(await page.locator(`[data-place="${parkId}"] [data-place-attention]`).innerText(), /Google Maps has different details/); pass();
    // Light and dark, desktop and phone: the place page, the list (issue 815 room, no overlapping buttons) and Add a place.
    for (const scheme of ['light', 'dark']) for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(admin + `/places/${parkId}`); await page.waitForSelector(`[data-place-page="${parkId}"]`); await theme(scheme);
      const overflow = await page.evaluate(() => [...document.querySelectorAll('[data-place-hours-day]')].some(r => r.scrollWidth > r.clientWidth + 1));
      assert.equal(overflow, false, `hours rows fit (${scheme} ${width})`); pass();
      const narrowest = await page.evaluate(() => Math.min(...[...document.querySelectorAll('[data-place-hours-times]')].filter(i => getComputedStyle(i).visibility === 'visible' && i.offsetWidth > 0).map(i => i.offsetWidth)));
      assert.ok(narrowest >= 150, `times fields wide enough to read (${scheme} ${width}): ${narrowest}`); pass();
      if (output) await page.screenshot({ path: `${output}/places-hours-editor-${scheme}-${width}.png`, fullPage: true });
      await noOverlap(`place page ${scheme} ${width}`, '.place-save, .breadcrumb, [data-place-retire], .place-link-actions');
      assert.equal(await page.locator('[data-place-link]').getAttribute('data-place-link'), 'linked'); pass();
      await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]'); await theme(scheme);
      const gap = await page.evaluate(() => { const search = document.querySelector('[data-places-search]'), next = search.nextElementSibling; return next.getBoundingClientRect().top - search.getBoundingClientRect().bottom; });
      assert.ok(gap >= 16, `space under the Places search (${scheme} ${width}): ${gap}`); pass();
      await noOverlap(`list ${scheme} ${width}`, '.ui-tabs, [data-places-search], .place-actions');
      assert.deepEqual(await page.evaluate(audit), [], `accessibility floor: list ${scheme} ${width}`); pass();
      if (output) await page.screenshot({ path: `${output}/places-list-${scheme}-${width}.png`, fullPage: true });
      await page.goto(admin + '/places?tab=add'); await page.waitForSelector('[data-place-form=new]'); await theme(scheme);
      await noOverlap(`add ${scheme} ${width}`, '.place-google-row, .place-save');
      assert.deepEqual(await page.evaluate(audit), [], `accessibility floor: add ${scheme} ${width}`); pass();
      if (output) await page.screenshot({ path: `${output}/places-add-${scheme}-${width}.png`, fullPage: true });
    }
    await theme('light'); await page.setViewportSize({ width: 1440, height: 900 });
    // Remove link works with Google Maps off (it asks nothing) and keeps the place's own details.
    await page.goto(admin + `/places/${parkId}`); await page.locator('[data-place-unlink]').click();
    await page.waitForSelector('[data-result=unlinked]');
    assert.equal(await page.locator('[data-place-link]').getAttribute('data-place-link'), 'not-linked'); pass();
    assert.deepEqual(await sql(`SELECT coalesce(google_place_id, '-') || '|' || coalesce(last_check_outcome, '-') FROM swoovr_places WHERE id = '${parkId}'`), '-|-'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'swoovr-place.unlinked' AND target_id = '${parkId}' AND detail IS NULL`), '1'); pass();
    await sql(`UPDATE swoovr_places SET google_place_id = '${placeId}', last_check_outcome = 'NotFound', last_checked_at = now() WHERE id = '${parkId}'`);
    // D532 (issue 828): the cover photo. Staff only (Support and Admin); Google photos can't be kept on this server (the DEFAULT),
    // so the import is refused with the reason and the place page offers only an authorised upload. The upload is checked like
    // any photo (flagged here, so photo review approves it) and replaces nothing until then; then the cover shows with its credit.
    const coverPath = `/api/admin/swoovr-places/${parkId}/cover`;
    assert.equal((await call(mt, coverPath)).status, 403, 'members never manage a cover'); pass();
    const coverView = await call(support, coverPath);
    assert.deepEqual([coverView.status, coverView.body.cover, coverView.body.pending, coverView.body.googleImportAllowed], [200, null, null, false], 'no photo yet; Google import off'); pass();
    const googleOff = await call(support, coverPath + '/google', { method: 'POST', body: { token: 'x'.repeat(64), altText: null } });
    assert.deepEqual([googleOff.status, googleOff.body?.code], [409, 'google-photo-import-off']); pass();
    assert.match(googleOff.body?.detail ?? googleOff.body?.title ?? '', /authorised/, 'the refusal says to upload an authorised photo'); pass();
    assert.equal(await sql(`SELECT count(*) FROM swoovr_place_photos WHERE place_id = '${parkId}'`), '0', 'a refused import stores nothing'); pass();
    const canvas = await browser.newPage();
    const coverJpeg = seed => synthetic(canvas, { kind: 'gradient', seed, width: 900, height: 600, type: 'image/jpeg' });
    // Photo review is four-eyes: whoever uploaded a cover can't approve it, so Support decides Admin's uploads here.
    assert.equal((await call(support, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    assert.equal((await call(st, '/api/admin/media/safety-ack', { method: 'POST', body: { version: '2026-11-02', confirmed: true } })).status, 200);
    const waitCover = async () => {
      for (let i = 0; i < 90; i++) {
        const id = await sql(`SELECT p.media_id FROM swoovr_place_photos p JOIN media_items m ON m.id = p.media_id WHERE p.place_id = '${parkId}' AND p.state = 'Pending' AND m.status = 'Uncertain'`);
        if (id) return id; await new Promise(r => setTimeout(r, 500));
      }
      throw new Error('the cover never reached photo review');
    };
    const approveCover = async id => assert.equal((await call(st, `/api/admin/media/${id}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_FALSE_POSITIVE' } })).status, 404, 'no one approves their own upload')
      || assert.equal((await call(support, `/api/admin/media/${id}/decision`, { method: 'POST', body: { decision: 'approve', reasonCode: 'APPROVED_FALSE_POSITIVE' } })).status, 200);
    const uploadCover = async (seed, alt, credit) => {
      await page.goto(admin + `/places/${parkId}`); await page.waitForSelector('[data-place-cover-form]');
      await page.locator('[data-place-cover-file]').setInputFiles({ name: `fictional-cover-${seed}.jpg`, mimeType: 'image/jpeg', buffer: await coverJpeg(seed) });
      if (alt) await page.locator('[data-place-cover-alt]').fill(alt);
      if (credit) await page.locator('[data-place-cover-credit-field]').fill(credit);
      await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="place-cover-upload"]').click()]); await page.waitForLoadState('networkidle');
      assert.equal(await page.locator('[data-cover-result]').getAttribute('data-cover-result'), 'uploaded'); pass();
    };
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector('[data-place-cover=none]');
    assert.equal(await page.locator('[data-place-cover-google]').count(), 0, 'Google Maps off: no Google photos on the place page'); pass();
    assert.equal(await page.locator('[data-place-cover-none]').count(), 1, 'no photo is a valid state'); pass();
    // Nothing chosen: refused with the reason, nothing stored.
    await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="place-cover-upload"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-cover-result]').getAttribute('data-cover-result'), 'no-file'); pass();
    await uploadCover(1, 'The park gates', 'Photo: Fictional Studio');
    assert.match(await page.locator('[data-place-cover-pending]').innerText(), /upload/i, 'waiting for its checks'); pass();
    const firstCover = await waitCover();
    assert.equal(await page.locator('[data-place-cover-photo]').count(), 0, 'not the cover before it passes'); pass();
    await approveCover(firstCover);
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector('[data-place-cover=approved]');
    const coverImg = page.locator('[data-place-cover-photo] img');
    assert.ok(await coverImg.evaluate(img => img.complete ? img.naturalWidth > 0 : new Promise(r => { img.onload = () => r(img.naturalWidth > 0); img.onerror = () => r(false); })), 'the cover loads'); pass();
    assert.equal(await coverImg.getAttribute('alt'), 'The park gates'); pass();
    assert.equal(await page.locator('[data-place-cover-credit]').innerText(), 'Photo: Fictional Studio'); pass();
    assert.deepEqual([(await call(mt, `/api/swoovr-places/${parkId}`)).body.cover?.attribution], ['Photo: Fictional Studio'], 'members see the cover and credit'); pass();
    // Replace: the old cover stays until the new one passes; then exactly one.
    await uploadCover(2, null, null);
    assert.equal(await page.locator('[data-place-cover-photo] img').getAttribute('alt'), 'The park gates', 'the old cover stays while the new one is checked'); pass();
    await approveCover(await waitCover());
    assert.equal(await sql(`SELECT count(*) FROM swoovr_place_photos WHERE place_id = '${parkId}' AND is_cover`), '1'); pass();
    assert.equal(await sql(`SELECT state FROM swoovr_place_photos WHERE media_id = '${firstCover}'`), 'Replaced'); pass();
    assert.equal(await sql(`SELECT count(*) FROM swoovr_place_photos p WHERE p.place_id = '${parkId}' AND (p.attribution ILIKE '%googleusercontent%' OR p.attribution ILIKE '%places/%')`), '0', 'no provider names or addresses'); pass();
    // Light and dark, desktop and phone, with the cover.
    for (const scheme of ['light', 'dark']) for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(admin + `/places/${parkId}`); await page.waitForSelector('[data-place-cover=approved]'); await theme(scheme);
      await noOverlap(`cover ${scheme} ${width}`, '[data-place-cover]');
      assert.deepEqual(await page.evaluate(audit), [], `accessibility floor: cover ${scheme} ${width}`); pass();
      if (output) await page.locator('[data-place-cover]').screenshot({ path: `${output}/places-cover-${scheme}-${width}.png` });
    }
    await theme('light'); await page.setViewportSize({ width: 1440, height: 900 });
    // Remove: no cover, and the member card falls back to no photo.
    await page.goto(admin + `/places/${parkId}`); await page.waitForSelector('[data-place-cover=approved]');
    await Promise.all([page.waitForLoadState('load'), page.locator('[data-op="place-cover-remove"]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await page.locator('[data-cover-result]').getAttribute('data-cover-result'), 'removed'); pass();
    await page.waitForSelector('[data-place-cover=none]'); pass();
    assert.equal((await call(mt, `/api/swoovr-places/${parkId}`)).body.cover ?? null, null, 'members see no photo'); pass();
    assert.ok(Number(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'swoovr-place.cover-%' AND target_id = '${parkId}'`)) >= 4, 'audited'); pass();
    await canvas.close();
    // Retire and restore still work, from the place page and from the list row.
    await page.goto(admin + `/places/${parkId}`); await page.locator('[data-place-retire=retire]').click();
    await page.waitForSelector(`[data-place-page="${parkId}"][data-place-state=retired]`); pass();
    await page.locator('[data-place-retire=restore]').click(); await page.waitForSelector(`[data-place-page="${parkId}"][data-place-state=listed]`); pass();
    await page.goto(admin + `/places?q=${encodeURIComponent('fictional park ' + tag)}`); await page.locator(`[data-place="${parkId}"] [data-place-retire=retire]`).click();
    await page.waitForSelector(`[data-place="${parkId}"][data-place-state=retired]`); pass();
    await page.locator(`[data-place="${parkId}"] [data-place-retire=restore]`).click(); await page.waitForSelector(`[data-place="${parkId}"][data-place-state=listed]`); pass();
    // D531 (issue 826): ownership. API first: Support can't assign; Admin assigns a new organisation with a reference.
    const group = `Fictional Grounds Group ${tag}`, second = `Fictional Second Group ${tag}`;
    const ownerBody = extra => ({ organisationId: null, newOrganisation: group, reference: 'Partner agreement PA-0042', expectedOwnerId: null, ...extra });
    assert.equal((await call(support, `/api/admin/swoovr-places/${grounds.body.id}/owner`, { method: 'PUT', body: ownerBody() })).status, 403, 'Support cannot assign an owner'); pass();
    assert.equal((await call(mt, `/api/admin/swoovr-places/${grounds.body.id}/owner`, { method: 'PUT', body: ownerBody() })).status, 403, 'members cannot assign an owner'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places/${grounds.body.id}/owner`, { method: 'PUT', body: ownerBody({ reference: '' }) })).status, 400, 'a verification reference is required'); pass();
    const owned = await call(st, `/api/admin/swoovr-places/${grounds.body.id}/owner`, { method: 'PUT', body: ownerBody() });
    assert.equal(owned.status, 200, JSON.stringify(owned.body));
    const groupId = owned.body.owner.organisationId;
    assert.deepEqual([owned.body.owner.organisation, owned.body.claims[0].status, owned.body.ownerPlaces], [group, 'approved', 1]); pass();
    // Members: claimed, never the owner.
    found = await search(`grounds cafe ${tag}`);
    assert.deepEqual(found.body.find(p => p.id === grounds.body.id), { id: grounds.body.id, name: `Fictional Grounds Café ${tag}`, kind: 'cafe', address: '7 Fictional St, Level 2, Adelaide SA 5000, Australia', claimed: true }); pass();
    const ownedCard = await cardOf(grounds.body.id);
    assert.deepEqual(Object.keys(ownedCard.body).sort(), ['address', 'claimed', 'country', 'cover', 'hours', 'id', 'kind', 'name', 'phone', 'phoneParts', 'priceLevel', 'timeZone', 'today', 'website'].sort()); pass();
    assert.ok(ownedCard.body.claimed && !JSON.stringify(ownedCard.body).includes(groupId) && !JSON.stringify(ownedCard.body).includes('Grounds Group'), 'no owner on the member card'); pass();
    assert.equal((await call(mt, `/api/admin/swoovr-places/${grounds.body.id}/ownership`)).status, 403, 'members never read ownership'); pass();
    // The list: column and filter (API and page).
    assert.ok((await call(support, `/api/admin/swoovr-places?q=${tag}&ownership=claimed`)).body.some(p => p.id === grounds.body.id && p.owner.organisation === group)); pass();
    assert.ok(!(await call(support, `/api/admin/swoovr-places?q=${tag}&ownership=unclaimed`)).body.some(p => p.id === grounds.body.id)); pass();
    await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]');
    assert.equal(await page.locator(`[data-place="${grounds.body.id}"] [data-place-owner]`).getAttribute('data-place-owner'), groupId); pass();
    assert.match(await page.locator(`[data-place="${grounds.body.id}"] [data-place-owner]`).innerText(), new RegExp(`Grounds Group ${tag}`)); pass();
    assert.match(await page.locator(`[data-place="${detailed.body.id}"] [data-place-owner]`).innerText(), /Unclaimed/); pass();
    await page.locator('[data-places-ownership]').selectOption('unclaimed'); await page.locator('[data-places-search-go]').click();
    await page.waitForURL(/ownership=unclaimed/); await page.waitForSelector(`[data-place="${detailed.body.id}"]`);
    assert.equal(await page.locator(`[data-place="${grounds.body.id}"]`).count(), 0, 'Ownership filter: unclaimed'); pass();
    await page.locator('[data-places-ownership]').selectOption('claimed'); await page.locator('[data-places-search-go]').click();
    await page.waitForURL(/ownership=claimed/); await page.waitForSelector(`[data-place="${grounds.body.id}"]`);
    assert.equal(await page.locator(`[data-place="${detailed.body.id}"]`).count(), 0, 'Ownership filter: claimed'); pass();
    // The place page: owner, claim status, timestamps, the reference for Admin.
    await page.goto(admin + `/places/${grounds.body.id}`); await page.waitForSelector(`[data-place-page="${grounds.body.id}"]`);
    assert.equal(await page.locator('[data-place-ownership]').getAttribute('data-place-ownership'), groupId); pass();
    assert.equal(await page.locator('[data-place-owner-name]').innerText(), group); pass();
    assert.equal(await page.locator('[data-place-owner-reference]').innerText(), 'Partner agreement PA-0042'); pass();
    assert.match(await page.locator('[data-place-owner-facts]').innerText(), /Owner since\s+\d{1,2} \w{3} \d{4}, \d{2}:\d{2} UTC/); pass();
    assert.equal(await page.locator('[data-place-page]').getAttribute('data-place-state'), 'claimed'); pass();
    // Assign in the page: the detailed bar joins the same organisation (a second location).
    await page.goto(admin + `/places/${detailed.body.id}`); await page.waitForSelector('[data-place-owner-form]');
    assert.equal(await page.locator('[data-place-unclaimed]').count(), 1); pass();
    // PR 882 review: Find searches every organisation by name (the list alone holds at most 200); typed values stay.
    await page.locator('[data-place-owner-reference-input]').fill('Partner agreement PA-0042');
    await page.locator('[data-place-owner-find]').fill(`grounds group ${tag}`); await page.locator('[data-place-owner-find]').press('Enter');
    await page.waitForSelector('[data-place-owner-found="1"]');
    assert.deepEqual(await page.locator('[data-place-owner-organisation] option').evaluateAll(o => o.map(x => x.value)), ['', groupId], 'only the match'); pass();
    assert.equal(await page.locator('[data-place-owner-reference-input]').inputValue(), 'Partner agreement PA-0042', 'Find keeps what was typed'); pass();
    assert.equal(await page.locator('[data-place-unclaimed]').count(), 1, 'Enter finds; it never changes the owner'); pass();
    await page.locator('[data-place-owner-organisation]').selectOption(groupId);
    await page.locator('[data-place-owner-reference-input]').fill('Partner agreement PA-0042');
    await page.locator('[data-place-owner-save=assign]').click();
    await page.waitForSelector(`[data-place-ownership="${groupId}"]`);
    assert.equal(await page.locator('[data-place-owner-places]').getAttribute('data-place-owner-places'), '2', 'one organisation, two places'); pass();
    // Transfer to a new organisation (confirmed in a dialog), then remove the owner (confirmed).
    await page.locator('[data-place-owner-new]').fill(second); await page.locator('[data-place-owner-reference-input]').fill('Sale contract SC-7');
    await page.locator('[data-place-owner-save=transfer]').click();
    await page.locator('dialog.ad-dialog button[value=ok]').click();
    await page.waitForSelector(`[data-place-ownership]:not([data-place-ownership="${groupId}"]):not([data-place-ownership=none])`);
    assert.equal(await page.locator('[data-place-owner-name]').innerText(), second); pass();
    assert.match(await page.locator('[data-place-claims]').innerText(), /Ended \(transferred\)/); pass();
    for (const scheme of ['light', 'dark']) for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 }); await theme(scheme);
      await noOverlap(`ownership ${scheme} ${width}`, '.place-owner-form, .place-owner-actions, .place-claims');
      assert.deepEqual(await page.evaluate(audit), [], `accessibility floor: ownership ${scheme} ${width}`); pass();
      if (output) await page.locator('[data-place-ownership]').screenshot({ path: `${output}/places-ownership-${scheme}-${width}.png` });
    }
    await theme('light'); await page.setViewportSize({ width: 1440, height: 900 });
    await page.locator('[data-place-owner-revoke]').click();
    await page.locator('dialog.ad-dialog button[value=ok]').click();
    await page.waitForSelector('[data-place-ownership=none] [data-place-unclaimed]');
    assert.equal(await page.locator('[data-place-page]').getAttribute('data-place-state'), 'listed', 'removing the owner lists it again'); pass();
    if (output) await page.screenshot({ path: `${output}/places-ownership-history-1440.png`, fullPage: true });
    await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]');
    for (const scheme of ['light', 'dark']) for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 }); await theme(scheme);
      // Phones hide the Ownership column and show the owner under the status instead.
      const shown = width > 600 ? '[data-place-owner]' : '[data-place-owner-inline]';
      assert.equal(await page.locator(`[data-place="${grounds.body.id}"] ${shown}`).isVisible(), true, `the owner shows (${scheme} ${width})`); pass();
      assert.match(await page.locator(`[data-place="${grounds.body.id}"] ${shown}`).innerText(), /Grounds Group/); pass();
      assert.equal(await page.locator(`[data-place="${grounds.body.id}"] [data-place-owner-inline]`).isVisible(), width <= 600, 'shown once'); pass();
      await noOverlap(`list with ownership ${scheme} ${width}`, '.ui-tabs, [data-places-search], .place-actions');
      if (output) await page.screenshot({ path: `${output}/places-list-ownership-${scheme}-${width}.png`, fullPage: true });
    }
    await theme('light'); await page.setViewportSize({ width: 1440, height: 900 });
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'swoovr-place.owner-%' AND target_id IN ('${grounds.body.id}', '${detailed.body.id}')`), '4', 'assign, assign, transfer, revoke'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action LIKE 'swoovr-place.owner-%' AND (detail ILIKE '%Fictional%' OR detail ILIKE '%PA-%' OR detail ILIKE '%SC-%')`), '0', 'ids only'); pass();

    // Support: All places and Needs attention only; a place page without the form; Add a place falls back to the list.
    const supportContext = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const sp = await signIn(supportContext, sup);
    await sp.goto(admin + `/places?q=${tag}`); await sp.waitForSelector('[data-places]');
    assert.deepEqual(await sp.locator('nav.ui-tabs [data-places-tab]').evaluateAll(t => t.map(a => a.dataset.placesTab)), ['all', 'attention']); pass();
    assert.equal(await sp.locator('[data-place-retire]').count(), 0, 'Support has no retire'); pass();
    await sp.goto(admin + '/places?tab=add'); await sp.waitForSelector('[data-places-tab=all][aria-current=page]');
    assert.equal(await sp.locator('[data-place-form]').count(), 0); pass();
    await sp.goto(admin + `/places/${grounds.body.id}`); await sp.waitForSelector(`[data-place-page="${grounds.body.id}"]`);
    assert.equal(await sp.locator('[data-place-form], [data-place-retire]').count(), 0, 'Support reads the place page'); pass();
    // D531: Support reads the owner and timestamps, never the verification reference, and can't change ownership.
    assert.equal(await sp.locator('[data-place-owner-name]').innerText(), group); pass();
    assert.equal(await sp.locator('[data-place-owner-form], [data-place-owner-revoke], [data-place-owner-reference]').count(), 0, 'Support has no ownership controls or reference'); pass();
    // Support sees the link and the Re-run check (off here), never Remove link or the link review.
    await sp.goto(admin + `/places/${parkId}`); await sp.waitForSelector(`[data-place-page="${parkId}"]`);
    assert.equal(await sp.locator('[data-place-last-check]').getAttribute('data-place-last-check'), 'not-found'); pass();
    assert.equal(await sp.locator('[data-place-recheck]').count(), 1); pass();
    assert.equal(await sp.locator('[data-place-unlink], [data-place-link-review]').count(), 0, 'Support never links or unlinks'); pass();
    if (output) await sp.screenshot({ path: `${output}/places-link-support-1440.png`, fullPage: true });
    await sql(`UPDATE swoovr_places SET google_place_id = NULL, last_check_outcome = NULL, last_checked_at = NULL WHERE id = '${parkId}'`);
    await supportContext.close();
    await context.close();
    console.log(`PASS: Swoovr places (D491, issue 712), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
