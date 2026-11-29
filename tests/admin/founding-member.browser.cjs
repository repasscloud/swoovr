// Issue 665 (D471): an Admin grants and removes Founding member from the account's Verification section, each with a
// written reason; Support sees the row but can't change it or read the reason; the badge comes from the API (BadgePolicy).
// The member's ID Verified state is a synthetic SQL fixture, not Didit evidence. Fictional staff and members only.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createStaff, createMember, memberToken, staffToken, rootAdminToken, fillStaffOtp, call, cli, sql, claims } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const root = await rootAdminToken(browser);
    const adm = await createStaff('founding-adm'), sup = await createStaff('founding-sup');
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: adm.email, role: 'admin' } })).status, 201);
    assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: sup.email, role: 'support' } })).status, 201);
    const member = await createMember('founding-ana');
    await cli('beta', 'add', member.email);
    let token = await memberToken(browser, member);
    assert.equal((await call(token, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Founding Ana', homeCityId: 2078025 } })).status, 200);
    const id = await sql(`SELECT id FROM accounts WHERE subject='${claims(token).sub}'`);
    await sql(`UPDATE member_profiles SET id_status='Verified', id_checked_at=now() WHERE account_id='${id}'`);
    const badges = async () => (await call(token, '/api/me')).body.badges.map(b => b.badge);

    const signIn = async staff => {
      const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
      await page.goto(admin + '/sign-in'); await page.fill('#username', staff.email); await page.fill('#password', staff.password); await page.click('#kc-login');
      await fillStaffOtp(page, staff); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
      return page;
    };
    const row = page => page.locator('tr[data-badge="founding"]');
    const submit = async (page, op, reason) => {
      await page.click(`[data-op="${op}"]`);
      const dialog = page.locator('dialog#founding'); await dialog.waitFor();
      const field = dialog.locator('textarea[name="reason"]');
      assert.deepEqual([await field.getAttribute('required'), await field.getAttribute('minlength'), await field.getAttribute('maxlength')], ['', '10', '500']); pass();
      await field.fill(reason);
      if (output) await page.screenshot({ path: `${output}/founding-${op}-dialog-1440.png`, fullPage: true });
      await Promise.all([page.waitForLoadState('load'), dialog.locator('button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    };

    const page = await signIn(adm);
    await page.goto(`${admin}/accounts/${id}/verification`); await row(page).waitFor();
    assert.equal(await row(page).getAttribute('data-founding'), 'off'); pass();
    assert.equal(await page.locator('[data-op="grant-founding"]').innerText(), 'Grant Founding member'); pass();
    if (output) await page.screenshot({ path: `${output}/founding-verification-1440.png`, fullPage: true });
    await submit(page, 'grant-founding', 'Fictional: confirmed on the founding launch list.');
    assert.equal(await page.locator('[data-result]').innerText(), 'Founding member granted.'); pass();
    assert.equal(await row(page).getAttribute('data-founding'), 'on'); pass();
    assert.match(await row(page).innerText(), /Staff grant\s*Manual/); pass();
    assert.equal(await page.locator('[data-op="remove-founding"]').innerText(), 'Remove Founding member'); pass();
    const history = page.locator('[data-verification-history] tbody tr').first();
    assert.match(await history.innerText(), /Founding member granted[\s\S]*Fictional: confirmed on the founding launch list\./); pass();
    assert.ok((await badges()).includes('founder'), 'the API shows the founder badge'); pass();
    if (output) await page.screenshot({ path: `${output}/founding-granted-1440.png`, fullPage: true });

    // The reason is required and bounded on the server too; Support is refused and never sees the reason.
    const supPage = await signIn(sup);
    await supPage.goto(`${admin}/accounts/${id}/verification`); await row(supPage).waitFor();
    assert.equal(await supPage.locator('[data-op="remove-founding"], [data-op="grant-founding"]').count(), 0); pass();
    assert.equal(await row(supPage).locator('[data-role-note]').count(), 1); pass();
    assert.doesNotMatch(await supPage.locator('[data-verification-history]').innerText(), /founding launch list/); pass();

    const supToken = await staffToken(browser, sup);
    assert.equal((await call(supToken, `/api/admin/accounts/${id}/founder`, { method: 'POST', body: { grant: false, reason: 'Fictional support attempt to remove.' } })).status, 403); pass();
    const short = await call(root, `/api/admin/accounts/${id}/founder`, { method: 'POST', body: { grant: false, reason: '   too short   ' } });
    assert.deepEqual([short.status, short.body.code], [400, 'invalid-request']); pass();
    assert.ok((await badges()).includes('founder'), 'refusals change nothing'); pass();

    // PR 674 review: the dialog submits the action it showed. Open Grant while it's off, another Admin grants meanwhile, then
    // submit: still a grant (a no-op), never a removal.
    await submit(page, 'remove-founding', 'Fictional: granted in error, removing.');
    assert.equal(await row(page).getAttribute('data-founding'), 'off'); pass();
    await page.click('[data-op="grant-founding"]'); await page.locator('dialog#founding').waitFor();
    assert.equal((await call(root, `/api/admin/accounts/${id}/founder`, { method: 'POST', body: { grant: true, reason: 'Fictional: granted from another session.' } })).status, 200);
    await page.locator('dialog#founding textarea[name="reason"]').fill('Fictional: confirmed grant from a stale page.');
    await Promise.all([page.waitForLoadState('load'), page.locator('dialog#founding button[type=submit]').click()]); await page.waitForLoadState('networkidle');
    assert.equal(await row(page).getAttribute('data-founding'), 'on', 'a stale Grant stays a grant'); pass();
    assert.ok((await badges()).includes('founder'), 'and the badge is kept'); pass();
    await submit(page, 'remove-founding', 'Fictional: granted in error, removing.');
    assert.equal(await page.locator('[data-result]').innerText(), 'Founding member removed.'); pass();
    assert.equal(await row(page).getAttribute('data-founding'), 'off'); pass();
    assert.ok(!(await badges()).includes('founder'), 'the API drops the founder badge'); pass();
    assert.equal(await sql(`SELECT founder_place IS NOT NULL FROM member_profiles WHERE account_id='${id}'`), 't', 'the place stays with the account'); pass();
    console.log(`PASS: admin Founding member grant and removal (issue 665), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
