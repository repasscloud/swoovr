// D491 (issue 712, Q204 A): Swoovr places. Admin adds, edits, retires and restores (audited, ids only); Support only reads;
// members search listed and claimed places, never retired ones; Admin › Places lists them with the form. Fictional data only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createMember, createStaff, memberToken, staffToken, rootAdminToken, fillStaffOtp, call, sql, matchReady, cli } = require('../auth/local-tokens.cjs');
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
    await context.close();
    console.log(`PASS: Swoovr places (D491, issue 712), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
