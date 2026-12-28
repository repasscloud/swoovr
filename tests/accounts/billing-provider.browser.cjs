// D574 (issue 800; B031): who bills the member, on the running local platform with billing on. Apple and Google purchases don't
// exist yet (#810, #811), so their records are made here, in the local test database, for the two seeded fictional members, and
// removed again. Nothing is asked of Stripe.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const { execFile } = require('node:child_process');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');

const web = 'http://localhost:5081', shots = '.local/billing-provider-browser', postgres = process.env.SWOOVR_PLATFORM_PG || 'swoovr-platform-postgres-1';
const alex = 'fictional.alex@example.test', sam = 'fictional.sam@example.test';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const sql = text => new Promise((resolve, reject) => execFile('docker', ['exec', postgres, 'psql', '-p', '5433', '-U', 'swoovr', '-d', 'swoovr', '-v', 'ON_ERROR_STOP=1', '-Atc', text], (error, out, err) => error ? reject(new Error(err)) : resolve(out.trim())));
let passed = 0; const ok = (value, what) => { assert.ok(value, what); passed++; console.log('  ok ' + what); };

(async () => {
  const settings = Object.fromEntries((await fs.readFile('.local/platform/docker.env', 'utf8')).split('\n').map(l => /^([A-Z0-9_]+)='?([^']*)'?$/.exec(l)).filter(Boolean).map(m => [m[1], m[2]]));
  await fs.mkdir(shots, { recursive: true });
  const account = email => `(SELECT id FROM accounts WHERE email = '${email}' AND realm = 'Members')`;
  const clear = email => sql(`DELETE FROM entitlements WHERE source = 'Paid' AND account_id = ${account(email)} AND billing_subscription_id IN (SELECT id FROM billing_subscriptions WHERE provider <> 'Stripe');
    DELETE FROM billing_subscriptions WHERE provider <> 'Stripe' AND account_id = ${account(email)}; DELETE FROM billing_customers WHERE provider <> 'Stripe' AND account_id = ${account(email)};`);
  const buy = (email, provider, tier, minor) => sql(`WITH c AS (INSERT INTO billing_customers (id, account_id, provider, environment, provider_customer_id, created_at) VALUES (gen_random_uuid(), ${account(email)}, '${provider}', 'Test', 'fictional-${provider}-' || gen_random_uuid(), now()) RETURNING id, account_id),
    s AS (INSERT INTO billing_subscriptions (id, customer_id, account_id, provider, environment, provider_subscription_id, provider_price_id, tier, interval, currency, price_minor, provider_state, state, renews, paid_through, created_at, updated_at)
      SELECT gen_random_uuid(), id, account_id, '${provider}', 'Test', 'fictional-' || gen_random_uuid(), 'fictional', '${tier}', 'Month', 'AUD', ${minor}, 'active', 'Active', true, now() + interval '20 days', now(), now() FROM c RETURNING id, account_id)
    INSERT INTO entitlements (id, account_id, tier, source, billing_subscription_id, starts_at, ends_at, reason, created_at) SELECT gen_random_uuid(), account_id, '${tier}', 'Paid', id, now() - interval '1 day', now() + interval '27 days', 'subscription', now() FROM s`);

  const browser = await chromium.launch({ channel: 'chrome', headless: process.env.HEADED !== '1' });
  let last = null;
  try {
    async function signIn(email) {
      const context = await browser.newContext({ viewport: { width: 1280, height: 1000 } }), page = await context.newPage(); last = page;
      await page.goto(web + '/account/sign-in?intro=done');
      if (await page.locator('#username').count()) { await page.fill('#username', email); await page.fill('#password', settings.SWOOVR_LOCAL_MEMBER_PASSWORD); await page.click('#kc-login'); await page.waitForLoadState(); }
      if (page.url().includes('TERMS_AND_CONDITIONS')) { await page.click('[name=accept]'); await page.waitForLoadState(); }
      await page.goto(web + '/account'); await page.waitForLoadState();
      for (let i = 0; i < 40 && await sql(`SELECT count(*) FROM member_profiles WHERE account_id = ${account(email)}`) !== '1'; i++) await sleep(500);
      // Fixture only, on the local test database: the fictional member has already finished setting up.
      await sql(`UPDATE accounts SET registered_first_name = 'Fictional', registered_last_name = 'Adult', registered_names_confirmed_at = now() WHERE id = ${account(email)};
        UPDATE member_profiles SET date_of_birth = '1990-05-01', age_status = 'SelfDeclaredAdult', onboarding_completed_at = now() WHERE account_id = ${account(email)};
        INSERT INTO member_phones (account_id, number, verified_at) SELECT ${account(email)}, '${email === alex ? '+61491570006' : '+61491570156'}', now() ON CONFLICT DO NOTHING;`);
      const ask = (method, path, body) => page.evaluate(async ([m, p, b]) => { const r = await fetch('/bff/api/' + p, { method: m, headers: { 'X-Swoovr-Bff': '1', 'Content-Type': 'application/json' }, body: b && JSON.stringify(b) }); return { status: r.status, body: await r.json().catch(() => null) }; }, [method, path, body]);
      const notice = await ask('GET', 'me/privacy-notice');
      if (notice.status === 200 && !notice.body.acknowledged) await ask('POST', 'me/privacy-notice/acknowledge', { version: notice.body.version });
      return { page, ask };
    }
    const membership = async page => { await page.goto(web + '/account/membership'); await page.waitForSelector('[data-membership-panel=ready]', { timeout: 30000 }); };
    const stores = [[alex, 'Apple', 'apple', 'Plus', 799, 'Apple App Store', 'https://apps.apple.com/account/subscriptions'], [sam, 'Google', 'google', 'Premium', 1499, 'Google Play', 'https://play.google.com/store/account/subscriptions']];
    for (const [email, provider, wire, tier, minor, name, url] of stores) {
      const { page, ask } = await signIn(email); await clear(email);
      await membership(page); ok(await page.locator('[data-see-plans]').count() === 1 && await page.locator('[data-billed-by]').count() === 0, `${provider}: before buying, plans are offered`);
      const stripe = () => sql(`SELECT count(*) FROM billing_customers WHERE provider = 'Stripe' AND account_id = ${account(email)}`), before = await stripe();
      await buy(email, provider, tier, minor);
      const seen = (await ask('GET', 'me/billing')).body;
      ok(seen.canBuy === false && seen.subscriptions.length === 1 && seen.subscriptions[0].provider === wire && seen.subscriptions[0].manageUrl === url, `${provider}: the API names the provider and its page, whoever asks`);
      await membership(page); const billed = page.locator(`[data-billed-by=${wire}]`);
      ok((await billed.innerText()).includes(name) && await billed.locator('[data-manage-store]').getAttribute('href') === url, `${provider}: the website says who bills them and links there`);
      ok(await page.locator('[data-see-plans]').count() === 0 && await page.locator('[data-manage-billing]').count() === (before === '0' ? 0 : 1), `${provider}: nothing to buy, and no Stripe page unless they paid there before`);
      ok(await page.locator('[data-plan]').getAttribute('data-plan') === tier.toLowerCase(), `${provider}: the plan works on the web`);
      ok((await ask('POST', 'me/billing/checkout', { tier: 'premium', interval: 'year' })).body.code === 'billing-already-subscribed' && await stripe() === before, `${provider}: a second plan is refused, and nothing is made at Stripe`);
      await page.screenshot({ path: `${shots}/${wire}.png`, fullPage: true });
      // D576 (issue 799): the page that deletes the account.
      const data = async () => { await page.goto(web + '/account/data'); await page.waitForFunction(() => /none|pending|error/.test(document.querySelector('[data-data-panel]')?.dataset.dataPanel || ''), null, { timeout: 30000 }); };
      await data(); const warned = page.locator(`[data-delete-form] [data-paid-plan=${wire}]`);
      ok(/doesn't cancel it.* there\. Open /.test(await warned.innerText()) && await warned.locator('a').getAttribute('href') === url, `${provider}: the deletion page says to cancel in the store first`);
      ok(!/[Qq]uarterly|prorated/.test(await page.locator('[data-subscription-terms]').textContent()), `${provider}: the old refund promise is gone`);
      await page.screenshot({ path: `${shots}/${wire}-delete.png`, fullPage: true });
      // Fixture only: the deletion was asked for. Nothing is purged: it is due in 30 days, and undone below.
      await sql(`UPDATE accounts SET status = 'PendingDeletion', deletion_requested_at = now(), deletion_due_at = now() + interval '30 days' WHERE id = ${account(email)}`);
      try { await data(); ok(/still bills you/.test(await page.locator(`[data-paid-pending=${wire}]`).innerText()), `${provider}: and again while deletion is pending`); await page.screenshot({ path: `${shots}/${wire}-pending.png`, fullPage: true }); }
      finally { await sql(`UPDATE accounts SET status = 'Active', deletion_requested_at = NULL, deletion_due_at = NULL WHERE id = ${account(email)}`); }
      await page.setViewportSize({ width: 375, height: 800 }); await membership(page);
      ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${provider}: it fits a phone`); await page.screenshot({ path: `${shots}/${wire}-phone.png`, fullPage: true });
    }
    console.log(`PASS: billing provider browser journey (${passed}).`);
  } catch (error) {
    if (last) await last.screenshot({ path: shots + '/failed.png', fullPage: true }).catch(() => {});
    throw error;
  } finally {
    await clear(alex).catch(() => {}); await clear(sam).catch(() => {});
    await browser.close();
  }
})().catch(error => { console.error(String(error.stack || error).slice(0, 1800)); process.exit(1); });
