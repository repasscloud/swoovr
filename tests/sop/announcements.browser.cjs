// Issue 595: screenshots for docs/sop/admin-announcements-site-banner.md. Walks Admin › Announcements as a fictional admin
// (create, schedule, switch on, edit, the one-per-place refusal, switch off), then as fictional Support (read only), and
// shows the banner in the member web app. It also checks the public endpoint the website reads. Fictional data only.
// Run through the owned runner (SWOOVR_OWNED_SUITES=sop-announcements); images go to $SWOOVR_SCREENSHOTS/sop-*.png.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, admin, api, createStaff, staffToken, rootAdminToken, fillStaffOtp, call } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  let st;
  const shot = async (target, name) => { if (output) await target.screenshot({ path: `${output}/sop-${name}.png` }); };
  try {
    const root = await rootAdminToken(browser);
    const adm = await createStaff('sop-adm'), sup = await createStaff('sop-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    st = await staffToken(browser, adm); await call(st, '/api/session');
    const supportToken = await staffToken(browser, sup); await call(supportToken, '/api/session');

    const signIn = async person => {
      const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
      const page = await context.newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', person.email); await page.fill('#password', person.password); await page.click('#kc-login');
      await fillStaffOtp(page, person); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return [context, page];
    };
    const [adminContext, page] = await signIn(adm);
    const main = page.locator('#main-content');
    const result = async expected => { const notice = page.locator('[data-result]').filter({ hasText: expected }); await notice.waitFor(); return notice.innerText(); };

    // 1. The page, the Banners tab and the empty list.
    await page.goto(admin + '/announcements'); await page.waitForSelector('[data-site-banner-form=new]');
    assert.ok(await page.locator('[data-nav-announcements][aria-current=page]').count() >= 1); pass();
    await shot(page, '01-announcements-page');

    // 2. A new website banner, filled in, with a window.
    const form = page.locator('[data-site-banner-form=new]');
    await form.locator('input[name=text]').fill('Fictional notice: Swoovr will be briefly unavailable on Sunday from 02:00 to 03:00 UTC.');
    await form.locator('select[name=tone]').selectOption('warning');
    await form.locator('input[name=inApp]').uncheck(); await form.locator('input[name=onWebsite]').check();
    const day = new Date(Date.now() + 2 * 86400000); const at = h => `${day.toISOString().slice(0, 10)}T${h}`;
    await form.locator('input[name=startsAt]').fill(at('00:00')); await form.locator('input[name=endsAt]').fill(at('03:00'));
    await shot(page.locator('section[aria-labelledby=new-banner-heading]'), '02-new-banner-form');
    await form.locator('[data-site-banner-save]').click();
    assert.match(await result(/Banner saved/), /Banner saved/); pass();
    const row = page.locator('tr[data-site-banner]').first();
    assert.equal(await row.getAttribute('data-site-banner-state'), 'off'); pass();
    await shot(main, '03-saved-switched-off');

    // 3. Switched on before its start: Scheduled. Nothing public yet.
    await row.locator('[data-site-banner-switch=on]').click();
    await page.waitForSelector('tr[data-site-banner][data-site-banner-state=scheduled]');
    assert.equal((await fetch(`${api}/api/site-banner?placement=website`)).status, 204); pass();
    await shot(page.locator('table[data-site-banners]'), '04-scheduled');

    // 4. Edit: clear the start so it shows now.
    await page.locator('tr.banner-edit-row summary').first().click();
    const edit = page.locator('tr.banner-edit-row form').first();
    await edit.locator('input[name=startsAt]').fill('');
    await shot(page.locator('table[data-site-banners]'), '05-edit-open');
    await edit.locator('[data-site-banner-save]').click();
    assert.match(await result(/Changes saved/), /Changes saved/); pass();
    await page.waitForSelector('tr[data-site-banner][data-site-banner-state=live]');
    const website = await fetch(`${api}/api/site-banner?placement=website`);
    assert.deepEqual([website.status, await website.json()], [200, { text: 'Fictional notice: Swoovr will be briefly unavailable on Sunday from 02:00 to 03:00 UTC.', tone: 'warning' }]); pass();
    await shot(main, '06-showing');

    // 5. A second website banner can't be switched on while the first is on.
    await page.locator('[data-site-banner-form=new] input[name=text]').fill('Fictional second website notice.');
    await page.locator('[data-site-banner-form=new] input[name=inApp]').uncheck(); await page.locator('[data-site-banner-form=new] input[name=onWebsite]').check();
    await page.locator('[data-site-banner-form=new] [data-site-banner-save]').click(); await result(/Banner saved/);
    await page.locator('tr[data-site-banner][data-site-banner-state=off] [data-site-banner-switch=on]').first().click();
    await page.waitForSelector('[data-result=site-banner-placement-taken]'); pass();
    await shot(main, '07-placement-taken');

    // 6. An app banner, switched on, as members see it.
    await page.locator('[data-site-banner-form=new] input[name=text]').fill('Fictional notice: new safety tools are now in Me › Privacy & safety.');
    await page.locator('[data-site-banner-form=new] select[name=tone]').selectOption('info');
    await page.locator('[data-site-banner-form=new] input[name=inApp]').check(); await page.locator('[data-site-banner-form=new] input[name=onWebsite]').uncheck();
    await page.locator('[data-site-banner-form=new] [data-site-banner-save]').click(); await result(/Banner saved/);
    await page.locator('tr[data-site-banner][data-site-banner-state=off]').filter({ hasText: 'new safety tools' }).locator('[data-site-banner-switch=on]').click();
    await page.waitForSelector('tr[data-site-banner][data-site-banner-state=live] >> text=new safety tools');
    const memberContext = await browser.newContext({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
    const member = await memberContext.newPage();
    let seen = false;
    for (let i = 0; i < 40 && !seen; i++) { await member.goto(web + '/'); seen = (await member.locator('[data-site-banner]').count()) > 0 && (await member.locator('[data-site-banner]').innerText()).includes('new safety tools'); if (!seen) await member.waitForTimeout(1000); }
    assert.ok(seen, 'the app shows the banner'); pass();
    await member.screenshot({ path: `${output}/sop-08-member-app.png`, clip: { x: 0, y: 0, width: 1440, height: 360 } });
    await memberContext.close();

    // 7. Switch off: the website banner ends at once.
    await page.locator('tr[data-site-banner][data-site-banner-state=live]').filter({ hasText: 'briefly unavailable' }).locator('[data-site-banner-switch=off]').click();
    assert.match(await result(/switched off/), /switched off/); pass();
    assert.equal((await fetch(`${api}/api/site-banner?placement=website`)).status, 204); pass();
    await shot(main, '09-switched-off');
    await adminContext.close();

    // 8. Support sees the list only: no form, no switches, no edit rows.
    const [supportContext, supportPage] = await signIn(sup);
    await supportPage.goto(admin + '/announcements'); await supportPage.waitForSelector('[data-site-banners]');
    assert.equal(await supportPage.locator('[data-site-banner-form], [data-site-banner-switch]').count(), 0); pass();
    await shot(supportPage.locator('#main-content'), '10-support-view');
    await supportContext.close();
    console.log(`PASS: SOP announcements screenshots (issue 595), ${passed} checks.`);
  } finally {
    if (st) for (const b of (await call(st, '/api/admin/site-banners')).body ?? []) if (b.enabled) await call(st, `/api/admin/site-banners/${b.id}/disable`, { method: 'POST' }).catch(() => {});
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
