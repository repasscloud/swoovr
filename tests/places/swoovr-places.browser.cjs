// D491 (issue 712, Q204 A): Swoovr places. Admin adds, edits, retires and restores (audited, ids only); Support only reads;
// members search listed and claimed places, never retired ones; Admin › Places lists them with the form. Fictional data only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createMember, createStaff, memberToken, staffToken, rootAdminToken, fillStaffOtp, call, sql, matchReady, cli } = require('../auth/local-tokens.cjs');
const audit = require('../accessibility/audit.cjs');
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

    // Admin › Places: the nav link, the list with the place, and the add form; adding through the form lists it.
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(admin + '/sign-in'); await page.fill('#username', adm.email); await page.fill('#password', adm.password); await page.click('#kc-login');
    await fillStaffOtp(page, adm); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
    await page.goto(admin + `/places?q=${tag}`); await page.waitForSelector('[data-places]');
    assert.equal(await page.locator(`[data-place="${grounds.body.id}"]`).getAttribute('data-place-state'), 'listed'); pass();
    assert.ok(await page.locator('[data-nav-places][aria-current=page]').count() >= 1, 'nav marks Places'); pass();
    const form = page.locator('[data-place-form=new]');
    await form.locator('[name=name]').fill(`Fictional Park ${tag}`); await form.locator('[name=kind]').selectOption('park');
    await form.locator('[name=line1]').fill('1 Fictional Rd'); await form.locator('[name=suburb]').fill('Norwood');
    await form.locator('[name=country]').fill('AU');
    await form.locator('[data-place-save]').click();
    await page.waitForSelector('[data-result=ok]');
    await page.goto(admin + `/places?q=${encodeURIComponent('fictional park ' + tag)}`); await page.waitForSelector('[data-places]');
    assert.equal(await page.locator('[data-place-state=listed]').count(), 1, 'added through the form'); pass();
    if (output) await page.screenshot({ path: `${output}/places-admin-1440.png`, fullPage: true });
    // Issue 815: room between the search row (Status, Search) and the Add a place card, light and dark, wide and narrow.
    for (const scheme of ['light', 'dark']) {
      await page.evaluate(theme => { document.documentElement.dataset.theme = theme; }, scheme); // as the Theme button does
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 900 }); await page.waitForTimeout(200);
        const gap = await page.evaluate(() => {
          const search = document.querySelector('[data-places-search]'), next = search.nextElementSibling;
          return next.getBoundingClientRect().top - search.getBoundingClientRect().bottom;
        });
        assert.ok(gap >= 16, `space under the Places search (${scheme} ${width}): ${gap}`); pass();
        if (output) await page.screenshot({ path: `${output}/places-admin-search-${scheme}-${width}.png`, clip: { x: 0, y: 0, width, height: 700 } });
      }
    }
    await page.evaluate(() => { document.documentElement.dataset.theme = 'light'; }); await page.setViewportSize({ width: 1440, height: 900 });
    // PR 739 review: a map point that isn't a number is refused, never dropped.
    const bad = page.locator('[data-place-form=new]');
    await bad.locator('[name=name]').fill(`Fictional Comma ${tag}`); await bad.locator('[name=line1]').fill('2 Fictional Rd');
    await bad.locator('[name=suburb]').fill('Norwood'); await bad.locator('[name=country]').fill('AU');
    await bad.locator('[name=latitude]').fill('-34,9285'); await bad.locator('[name=longitude]').fill('138,6007');
    await bad.locator('[data-place-save]').click();
    await page.waitForSelector('[data-result=invalid-request]'); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?q=${encodeURIComponent('fictional comma ' + tag)}`)).body.length, 0, 'not saved without its map point'); pass();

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
    assert.deepEqual(Object.keys(shown.body).sort(), ['address', 'claimed', 'country', 'hours', 'id', 'kind', 'name', 'phone', 'phoneParts', 'priceLevel', 'timeZone', 'today', 'website'].sort(),
      'no staff, owner or provider fields'); pass();
    assert.deepEqual([shown.body.priceLevel, shown.body.timeZone, shown.body.address], ['moderate', 'Australia/Adelaide', '7 Fictional St, Adelaide SA 5000, Australia']); pass();
    const venueDay = new Intl.DateTimeFormat('en-AU', { timeZone: 'Australia/Adelaide', weekday: 'long' }).format(new Date()).toLowerCase();
    assert.equal(shown.body.today?.hours.day, venueDay, 'today is the venue\'s own day'); pass();
    assert.equal((await cardOf(grounds.body.id)).body.hours, null, 'unknown hours stay unknown'); pass();
    assert.equal((await cardOf(crypto.randomUUID())).status, 404); pass();
    await call(st, `/api/admin/swoovr-places/${detailed.body.id}/retire`, { method: 'POST' });
    assert.equal((await cardOf(detailed.body.id)).status, 404, 'a retired place has no card'); pass();
    await call(st, `/api/admin/swoovr-places/${detailed.body.id}/restore`, { method: 'POST' });

    // Admin › Places: the weekly editor (copy the day above, closed, 24 hours, not known), time zone and price level.
    await page.goto(admin + `/places?q=${encodeURIComponent('fictional park ' + tag)}`); await page.waitForSelector('[data-places]');
    const parkRow = page.locator('[data-place-state=listed]').first(); const parkId = await parkRow.getAttribute('data-place');
    const editor = page.locator(`[data-place-form="${parkId}"]`);
    await page.locator(`tr:has([data-place-form="${parkId}"]) summary`).click();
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
    assert.match(await page.locator(`[data-place="${parkId}"] [data-place-details]`).innerText(), /Hours for 6 of 7 days · \$ · Australia\/Adelaide/); pass();
    // Saved hours come back into the editor; unreadable times are refused with the reason.
    await page.locator(`tr:has([data-place-form="${parkId}"]) summary`).click();
    assert.equal(await editor.locator('[data-place-hours-day=friday] [data-place-hours-times]').inputValue(), '12:00-02:00'); pass();
    await day('sunday', 'open', 'noon till late'); await editor.locator('[data-place-save]').click();
    await page.waitForSelector('[data-result=invalid-request]');
    assert.match(await page.locator('[data-result=invalid-request]').innerText(), /Sunday/); pass();
    assert.equal((await call(st, `/api/admin/swoovr-places?q=${encodeURIComponent('fictional park ' + tag)}`)).body[0].hours.days.some(d => d.day === 'sunday'), false, 'not saved'); pass();
    // Light and dark, desktop and phone.
    for (const scheme of ['light', 'dark']) for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 }); await page.evaluate(theme => { document.documentElement.dataset.theme = theme; }, scheme);
      await page.goto(admin + `/places?q=${encodeURIComponent('fictional park ' + tag)}`); await page.waitForSelector('[data-places]');
      await page.evaluate(theme => { document.documentElement.dataset.theme = theme; }, scheme);
      await page.locator(`tr:has([data-place-form="${parkId}"]) summary`).click();
      const overflow = await page.evaluate(() => [...document.querySelectorAll('[data-place-hours-day]')].some(r => r.scrollWidth > r.clientWidth + 1));
      assert.equal(overflow, false, `hours rows fit (${scheme} ${width})`); pass();
      const narrowest = await page.evaluate(() => Math.min(...[...document.querySelectorAll('[data-place-hours-times]')].filter(i => getComputedStyle(i).visibility === 'visible' && i.offsetWidth > 0).map(i => i.offsetWidth)));
      assert.ok(narrowest >= 150, `times fields wide enough to read (${scheme} ${width}): ${narrowest}`); pass();
      if (output) await page.screenshot({ path: `${output}/places-hours-editor-${scheme}-${width}.png`, fullPage: true });
    }
    await context.close();
    console.log(`PASS: Swoovr places (D491, issue 712), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
