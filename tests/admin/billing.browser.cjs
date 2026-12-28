// Issue 803 (D575): a member's billing in Admin, against the managed local platform with billing on
// (./scripts/local-platform.sh up). Support sees the plan and who bills it on the member's Membership tab; the Billing role has a
// look-up page of its own and also sees amounts, payments and references. The payer is a fictional account made here, and the
// managed Trust & Safety account holds the Billing role only while this runs.
// Run: SWOOVR_PLAYWRIGHT_PATH=<playwright> node tests/admin/billing.browser.cjs
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright'), assert = require('node:assert/strict'), fs = require('node:fs/promises'), { execFile } = require('node:child_process'), { randomUUID } = require('node:crypto');
const admin = 'http://localhost:5082', postgres = 'swoovr-platform-postgres-1', shots = '.local/admin-billing-browser';
const sql = text => new Promise((resolve, reject) => execFile('docker', ['exec', postgres, 'psql', '-p', '5433', '-U', 'swoovr', '-d', 'swoovr', '-v', 'ON_ERROR_STOP=1', '-Atc', text], (error, out, err) => error ? reject(new Error(err)) : resolve(out.trim())));
let passed = 0; const ok = (value, what) => { assert.ok(value, what); passed++; console.log('  ok ' + what); };

(async () => {
  const settings = Object.fromEntries((await fs.readFile('.local/platform/docker.env', 'utf8')).split('\n').map(l => /^([A-Z0-9_]+)='?([^']*)'?$/.exec(l)).filter(Boolean).map(m => [m[1], m[2]]));
  await fs.mkdir(shots, { recursive: true });
  const id = randomUUID(), mark = id.slice(0, 8), email = `fictional.payer.${mark}@example.test`, customer = randomUUID(), subscription = randomUUID(), payment = randomUUID();
  // Fixture only: Stripe is never asked about these; the subscription has already ended there.
  await sql(`INSERT INTO accounts (id, issuer, subject, realm, status, is_root_admin, email, created_at, last_seen_at) SELECT '${id}', issuer, '${id}', 'Members', 'Active', false, '${email}', now(), now() FROM accounts WHERE realm = 'Members' LIMIT 1;
    INSERT INTO member_profiles SELECT (jsonb_populate_record(p, jsonb_build_object('account_id', '${id}', 'public_id', gen_random_uuid()))).* FROM member_profiles p WHERE account_id = (SELECT id FROM accounts WHERE email = 'fictional.sam@example.test') LIMIT 1;
    INSERT INTO billing_customers (id, account_id, provider, environment, provider_customer_id, created_at) VALUES ('${customer}', '${id}', 'Stripe', 'Test', 'cus_fictional${mark}', now());
    INSERT INTO billing_subscriptions (id, customer_id, account_id, provider, environment, provider_subscription_id, provider_price_id, tier, interval, currency, price_minor, provider_state, state, renews, paid_through, created_at, updated_at)
      VALUES ('${subscription}', '${customer}', '${id}', 'Stripe', 'Test', 'sub_fictional${mark}', 'fictional', 'Plus', 'Month', 'AUD', 799, 'canceled', 'Ended', false, now() + interval '20 days', now(), now());
    INSERT INTO billing_entries (id, customer_id, account_id, provider, environment, subscription_id, kind, provider_reference, currency, amount_minor, tax_minor, discount_minor, occurred_at, recorded_at) VALUES ('${payment}', '${customer}', '${id}', 'Stripe', 'Test', '${subscription}', 'Payment', 'pi_fictional${mark}', 'AUD', 799, 73, 0, now() - interval '1 day', now());
    INSERT INTO billing_entries (id, customer_id, account_id, provider, environment, subscription_id, kind, original_entry_id, provider_reference, currency, amount_minor, tax_minor, discount_minor, occurred_at, recorded_at) VALUES (gen_random_uuid(), '${customer}', '${id}', 'Stripe', 'Test', '${subscription}', 'Refund', '${payment}', 're_fictional${mark}', 'AUD', -200, -18, 0, now(), now());`);
  const staff = "(SELECT id FROM accounts WHERE email = 'fictional.trust@example.test' AND realm = 'Staff')", before = await sql(`SELECT string_agg(id::text, ',') FROM role_grants WHERE account_id = ${staff} AND role = 'TrustSafety'`);
  assert.match(before, /^[0-9a-f-]{36}$/, 'the managed Trust & Safety account holds its one role');
  const browser = await chromium.launch({ channel: 'chrome', headless: process.env.HEADED !== '1' }); let last = null;
  try {
    async function signIn(who, state) {
      const { totp } = await import('../../scripts/auth/totp.mjs'), secret = JSON.parse(await fs.readFile(`.local/platform/${state}.json`, 'utf8')).totpSecret;
      const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage(); last = page;
      await page.goto(admin + '/'); await page.fill('#username', who); await page.fill('#password', settings.SWOOVR_LOCAL_ADMIN_PASSWORD); await page.click('[type=submit]'); await page.waitForLoadState();
      // Keycloak takes each code once, so a second run inside 30 seconds waits for the next one.
      for (let i = 0; i < 3 && await page.locator('#otp').count(); i++) { if (i) await page.waitForTimeout(30000); await page.fill('#otp', totp(secret)); await page.click('[type=submit]'); await page.waitForLoadState(); }
      await page.waitForURL(u => u.href.startsWith(admin), { timeout: 15000 }); await page.waitForLoadState();
      return page;
    }
    const support = await signIn('fictional.support@example.test', 'staff-support');
    ok(await support.locator('[data-nav-billing]').count() === 0, 'Support has no Billing page in the menu');
    await support.goto(`${admin}/accounts/${id}/membership`); await support.waitForSelector('[data-billing-card]');
    const summary = await support.locator('main').innerText();
    ok(await support.locator('[data-billing-card=summary] [data-subscription=stripe][data-state=ended]').count() === 1 && /Stripe/.test(summary), 'Support sees the plan, its state and who bills it');
    ok(!/7\.99|_fictional/.test(summary) && await support.locator('[data-billing-entries]').count() === 0, 'and no amount, payment or reference');
    await support.screenshot({ path: shots + '/support.png', fullPage: true });
    await support.goto(`${admin}/billing/${id}`); ok(await support.locator('[data-billing-card=full], [data-billing-entries]').count() === 0, 'nor by typing the Billing page\'s address');

    await sql(`UPDATE role_grants SET role = 'Billing' WHERE id = '${before}'`);
    const billing = await signIn('fictional.trust@example.test', 'staff-trust-safety');
    ok(await billing.locator('[data-nav-billing]').count() > 0 && await billing.locator('nav a[href="/accounts"]').count() === 0, 'the Billing role gets its page, and no member pages');
    const find = async text => { await billing.goto(admin + '/billing'); await billing.fill('[data-billing-find] input[name=query]', text); await billing.click('[data-billing-find] button[type=submit]'); await billing.waitForSelector('[data-billing-card], [data-billing-result]'); };
    for (const text of [email.toUpperCase(), id, 'cus_fictional' + mark, 'sub_fictional' + mark, 're_fictional' + mark]) { await find(text); ok(await billing.locator(`[data-billing-account="${id}"]`).count() === 1, 'finds the member by ' + (text === id ? 'account ID' : /@/.test(text) ? 'email' : text.split('_')[0])); }
    ok(!billing.url().includes('@') && billing.url().endsWith('/billing/' + id), 'no email address in the address bar'); ok(/Member billing/.test(await billing.locator('header').first().innerText()), 'the top bar names the page');
    const full = await billing.locator('main').innerText();
    ok(await billing.locator('[data-billing-card=full]').count() === 1 && await billing.locator('[data-entry=payment]').count() === 1 && await billing.locator('[data-entry=refund]').count() === 1, 'sees the subscription, the payment and the refund');
    ok(full.includes('A$7.99') && full.includes('−A$2.00') && full.includes('pi_fictional' + mark), 'with amounts and references');
    await billing.screenshot({ path: shots + '/billing.png', fullPage: true });
    await find('fictional'); ok(await billing.locator('[data-billing-result=none]').count() === 1, 'part of a reference finds nobody');
    await billing.goto(`${admin}/accounts/${id}/membership`); ok(await billing.locator('[data-billing-card]').count() === 0, 'the member\'s own page stays closed to the Billing role');
    await billing.setViewportSize({ width: 390, height: 844 }); await billing.goto(`${admin}/billing/${id}`); await billing.waitForSelector('[data-billing-entries]');
    ok(await billing.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'fits a phone'); await billing.screenshot({ path: shots + '/billing-phone.png', fullPage: true });
    console.log(`PASS: Admin billing browser journey (${passed}).`);
  } catch (error) { if (last) { console.error(last.url()); await last.screenshot({ path: shots + '/failed.png', fullPage: true }).catch(() => {}); } throw error; }
  finally { await sql(`UPDATE role_grants SET role = 'TrustSafety' WHERE id = '${before}'`); await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
