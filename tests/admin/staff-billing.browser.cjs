// Issue 797 (D567, D578): the root admin gives a staff member Billing by hand and sets what they may do; a role from the Entra group
// can't be edited, but its permissions can. Against the managed local platform (./scripts/local-platform.sh up). It uses the managed
// Trust & Safety account and puts its roles back at the end.
// Run: SWOOVR_PLAYWRIGHT_PATH=<playwright> node tests/admin/staff-billing.browser.cjs
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright'), assert = require('node:assert/strict'), fs = require('node:fs/promises'), { execFile } = require('node:child_process');
const admin = 'http://localhost:5082', postgres = 'swoovr-platform-postgres-1', shots = '.local/staff-billing-browser';
const sql = text => new Promise((resolve, reject) => execFile('docker', ['exec', postgres, 'psql', '-p', '5433', '-U', 'swoovr', '-d', 'swoovr', '-v', 'ON_ERROR_STOP=1', '-Atc', text], (error, out, err) => error ? reject(new Error(err)) : resolve(out.trim())));
let passed = 0; const ok = (value, what) => { assert.ok(value, what); passed++; console.log('  ok ' + what); };

(async () => {
  const settings = Object.fromEntries((await fs.readFile('.local/platform/docker.env', 'utf8')).split('\n').map(l => /^([A-Z0-9_]+)='?([^']*)'?$/.exec(l)).filter(Boolean).map(m => [m[1], m[2]]));
  const { totp } = await import('../../scripts/auth/totp.mjs'), secret = JSON.parse(await fs.readFile('.local/platform/admin.json', 'utf8')).totpSecret;
  await fs.mkdir(shots, { recursive: true });
  const id = await sql("SELECT id FROM accounts WHERE email = 'fictional.trust@example.test' AND realm = 'Staff'"); assert.match(id, /^[0-9a-f-]{36}$/);
  const billing = () => sql(`SELECT coalesce(source, 'swoovr') || ':' || coalesce(billing_permissions, 'None') FROM role_grants WHERE account_id = '${id}' AND role = 'Billing'`);
  assert.equal(await billing(), '', 'the managed account starts without Billing');
  const browser = await chromium.launch({ channel: 'chrome', headless: process.env.HEADED !== '1' });
  const page = await (await browser.newContext({ viewport: { width: 1440, height: 1100 } })).newPage();
  try {
    // Keycloak takes each code once, so a second sign-in inside 30 seconds waits for the next one.
    const enter = async () => {
      if (await page.locator('#password').count()) { if (await page.locator('#username').isEditable().catch(() => false)) await page.fill('#username', settings.SWOOVR_LOCAL_ADMIN_EMAIL); await page.fill('#password', settings.SWOOVR_LOCAL_ADMIN_PASSWORD); await page.click('[type=submit]'); await page.waitForLoadState(); }
      for (let i = 0; i < 3 && await page.locator('#otp').count(); i++) { if (i) await page.waitForTimeout(30000); await page.fill('#otp', totp(secret)); await page.click('[type=submit]'); await page.waitForLoadState(); }
      await page.waitForURL(u => u.href.startsWith(admin), { timeout: 15000 }); await page.waitForLoadState();
    };
    const open = async () => { await page.goto(`${admin}/staff/${id}`); await page.waitForLoadState(); };
    await page.goto(admin + '/'); await enter(); await open();
    if (await page.locator('[data-staff-elevation] a').count()) { await page.click('[data-staff-elevation] a'); await page.waitForLoadState(); await enter(); await open(); }
    ok(await page.locator('[data-staff-edit]').count() === 1, 'staff accounts can be edited here');
    ok(await page.locator('[data-staff-billing]').count() === 0, 'no billing permissions without the role');

    const save = async (form, message) => { await page.fill(form + ' [name=reason]', 'billing-access'); await page.check(form + ' [name=confirm]'); await page.click(form + ' [type=submit]'); await page.getByText(message).waitFor({ timeout: 20000 }); };
    await page.check('[data-staff-edit] input[name=roles][value=billing]'); await save('[data-staff-edit]', 'Saved. Their previous sessions have ended.');
    ok(await billing() === 'swoovr:None', 'the root admin gives Billing by hand, reading only');

    const permissions = async (...names) => { await open(); if (!await page.locator('[data-staff-billing]').isVisible()) await page.click('[data-staff-action=billing] summary'); for (const box of await page.locator('[data-staff-billing] [name=permissions]').all()) await box.setChecked(names.includes(await box.getAttribute('value'))); await save('[data-staff-billing]', 'Billing permissions saved.'); };
    await permissions('refunds', 'disputes'); const kept = await billing();
    ok(/^swoovr:/.test(kept) && kept.split(',').length === 2 && !/Approve/.test(kept), 'and exactly the permissions ticked: ' + kept);
    await open(); ok(/Ask for refunds/.test(await page.locator('[data-staff-action=billing] summary').innerText()), 'the page says what they may do');
    await page.click('[data-staff-action=billing] summary'); await page.screenshot({ path: shots + '/permissions.png', fullPage: true });
    await permissions(); ok(await billing() === 'swoovr:None', 'and all of them can be taken away');

    // Fixture only: as the group gives it at a Microsoft sign-in, which can't happen on a local machine.
    await sql(`UPDATE role_grants SET source = 'entra' WHERE account_id = '${id}' AND role = 'Billing'`);
    await open(); ok(await page.locator('[data-staff-edit] [data-entra-role=billing] input[disabled]').count() === 1, 'a role from Entra can\'t be removed here');
    await permissions('refunds'); ok(/^entra:\w+$/.test(await billing()) && await billing() !== 'entra:None', 'but the root admin still sets its permissions, and it stays Entra\'s');
    await open(); await page.screenshot({ path: shots + '/entra.png', fullPage: true });
    ok(await page.locator('[data-staff-history="staff.billing-permissions"]').count() > 0, 'each change is in the account\'s activity');
    console.log(`PASS: staff billing browser journey (${passed}).`);
  } catch (error) { console.error(page.url()); await page.screenshot({ path: shots + '/failed.png', fullPage: true }).catch(() => {}); throw error; }
  finally { await sql(`DELETE FROM role_grants WHERE account_id = '${id}' AND role = 'Billing'; UPDATE accounts SET status = 'Active', status_reason = NULL WHERE id = '${id}'`); await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
