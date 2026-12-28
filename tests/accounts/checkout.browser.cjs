// D572 (issue 792): buying and managing a plan on the running local platform with Stripe's own form, page and events, on
// Stripe's TEST side only. Needs the managed platform up with the Stripe test settings (docs/delivery/LOCAL-DOCKER-LAUNCHER.md),
// `billing catalogue` run once, and `stripe listen --all-snapshot --forward-to localhost:5080/api/webhooks/stripe` running.
// It signs in as the two seeded fictional members and ends their subscriptions at Stripe when it is done.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const { execFile } = require('node:child_process');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');

const web = 'http://localhost:5081', shots = '.local/checkout-browser', postgres = process.env.SWOOVR_PLATFORM_PG || 'swoovr-platform-postgres-1';
const alex = 'fictional.alex@example.test', sam = 'fictional.sam@example.test';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const sql = text => new Promise((resolve, reject) => execFile('docker', ['exec', postgres, 'psql', '-p', '5433', '-U', 'swoovr', '-d', 'swoovr', '-v', 'ON_ERROR_STOP=1', '-Atc', text], (error, out, err) => error ? reject(new Error(err)) : resolve(out.trim())));
let passed = 0; const ok = (value, what) => { assert.ok(value, what); passed++; console.log('  ok ' + what); };
async function until(read, what, seconds = 60) { for (let i = 0; i < seconds * 2; i++) { if (await read()) { passed++; console.log('  ok ' + what); return; } await sleep(500); } throw new Error('Timed out: ' + what); }

(async () => {
  const settings = Object.fromEntries((await fs.readFile('.local/platform/docker.env', 'utf8')).split('\n').map(l => /^([A-Z0-9_]+)='?([^']*)'?$/.exec(l)).filter(Boolean).map(m => [m[1], m[2]]));
  const key = settings.SWOOVR_STRIPE_SECRET_KEY || '', password = settings.SWOOVR_LOCAL_MEMBER_PASSWORD;
  if (!/^(rk|sk)_test_/.test(key)) throw new Error('This suite runs with a Stripe test key only.');
  const stripe = async (method, path, body) => { const r = await fetch('https://api.stripe.com/v1/' + path, { method, headers: { Authorization: 'Bearer ' + key }, body: body && new URLSearchParams(body) }); return r.json(); };
  await fs.mkdir(shots, { recursive: true });
  const account = email => `(SELECT id FROM accounts WHERE email = '${email}' AND realm = 'Members')`;
  const plans = email => sql(`SELECT coalesce(string_agg(tier || ':' || (revoked_at IS NULL AND ends_at > now()), ','), '') FROM entitlements WHERE source = 'Paid' AND account_id = ${account(email)} AND revoked_at IS NULL AND ends_at > now()`);
  const subscriptions = email => sql(`SELECT coalesce(string_agg(provider_subscription_id, ','), '') FROM billing_subscriptions WHERE state IN ('Active','PastDue') AND account_id = ${account(email)}`);
  const end = async email => { for (const id of (await subscriptions(email)).split(',').filter(Boolean)) await stripe('DELETE', 'subscriptions/' + id); };

  const browser = await chromium.launch({ channel: 'chrome', headless: process.env.HEADED !== '1' });
  let last = null;
  try {
    async function signIn(email) {
      const context = await browser.newContext({ viewport: { width: 1280, height: 1000 } }), page = await context.newPage();
      last = page; page.problems = []; page.on('console', m => { if (m.type() === 'error') page.problems.push({ text: m.text(), at: m.location().url || '' }); });
      const enter = async () => {
        await page.goto(web + '/account/sign-in?intro=done');
        if (await page.locator('#username').count()) { await page.fill('#username', email); await page.fill('#password', password); await page.click('#kc-login'); await page.waitForLoadState(); }
        if (page.url().includes('TERMS_AND_CONDITIONS')) { await page.click('[name=accept]'); await page.waitForLoadState(); }
      };
      await enter(); await page.goto(web + '/account'); await page.waitForLoadState();
      // Fixture only, on the local test database: the fictional member has already finished setting up.
      await until(async () => await sql(`SELECT count(*) FROM member_profiles WHERE account_id = ${account(email)}`) === '1', email + ' has an account');
      await sql(`UPDATE accounts SET registered_first_name = 'Fictional', registered_last_name = 'Adult', registered_names_confirmed_at = now() WHERE id = ${account(email)};
        UPDATE member_profiles SET date_of_birth = '1990-05-01', age_status = 'SelfDeclaredAdult', onboarding_completed_at = now() WHERE account_id = ${account(email)};
        INSERT INTO member_phones (account_id, number, verified_at) SELECT ${account(email)}, '${email === alex ? '+61491570006' : '+61491570156'}', now() ON CONFLICT DO NOTHING;`);
      const ask = (method, path, body) => page.evaluate(async ([m, p, b]) => { const r = await fetch('/bff/api/' + p, { method: m, headers: { 'X-Swoovr-Bff': '1', 'Content-Type': 'application/json' }, body: b && JSON.stringify(b) }); return { status: r.status, body: await r.json().catch(() => null) }; }, [method, path, body]);
      const notice = await ask('GET', 'me/privacy-notice');
      if (notice.status === 200 && !notice.body.acknowledged) await ask('POST', 'me/privacy-notice/acknowledge', { version: notice.body.version });
      return { page, ask, email };
    }
    const membership = async page => { await page.goto(web + '/account/membership'); await page.waitForSelector('[data-membership-panel=ready]', { timeout: 30000 }); };
    async function choose(page, tier, interval) {
      await membership(page); await page.click('[data-see-plans]'); await page.waitForSelector('[data-checkout-panel=ready]', { timeout: 30000 });
      await page.check(`input[name=tier][value=${tier}]`); await page.check(`input[name=interval][value=${interval}]`);
    }
    async function open(page) { await page.click('[data-checkout-pay]'); await page.waitForSelector('[data-checkout-form] iframe', { timeout: 40000 }); return page.frameLocator('[data-checkout-form] iframe').first(); }
    async function pay(page, card) {
      const form = await open(page), number = form.locator('#cardNumber'), email = form.locator('#email');
      await form.locator('[data-testid=hosted-payment-submit-button]').waitFor({ timeout: 40000 });
      // Stripe keeps the email after the first try and then doesn't ask for it.
      if (await email.isVisible() && await email.isEditable()) await email.fill('fictional.payer@example.test');
      // The card fields open only once Card is chosen, when other ways to pay are offered too.
      await until(async () => { if (await number.isVisible()) return true; await form.locator('[data-testid=card-accordion-item-button]').dispatchEvent('click', {}, { timeout: 3000 }).catch(() => {}); return false; }, 'the card form opens', 20);
      await number.fill(card); await form.locator('#cardExpiry').fill('12 / 34'); await form.locator('#cardCvc').fill('123');
      if (await form.locator('#billingName').count()) await form.locator('#billingName').fill('Fictional Payer');
      if (await form.locator('#billingCountry').count()) await form.locator('#billingCountry').selectOption('AU');
      // Never save the card with Stripe's own wallet.
      const save = form.locator('#enableStripePass'); if (await save.count() && await save.isChecked()) await save.dispatchEvent('click');
      // Stripe redraws the form as it is filled in; a press during that is lost, and the button then stays ready.
      const button = form.locator('[data-testid=hosted-payment-submit-button]');
      const idle = () => button.evaluate(b => !b.disabled && !/processing|success/i.test(b.className)).catch(() => false);
      await sleep(500); await button.click(); await sleep(1500);
      if (await idle() && !await form.getByText(/declined/i).count()) await button.click({ timeout: 5000 }).catch(() => {});
      return form;
    }

    const a = await signIn(alex);
    await choose(a.page, 'plus', 'month');
    ok(await a.page.locator('[data-due-today]').innerText() === 'A$7.99', 'the order shows what is due today');
    await a.page.check('input[name=interval][value=year]'); ok(await a.page.locator('[data-due-today]').innerText() === 'A$79.99', 'and changes with the choice');
    await a.page.check('input[name=interval][value=month]'); await a.page.screenshot({ path: shots + '/choose.png', fullPage: true });
    // A slow connection: the choice can't change while the form is being opened.
    let go; const held = new Promise(resolve => { go = resolve; });
    await a.page.route('**/me/billing/checkout', async route => { await held; await route.continue(); });
    await a.page.click('[data-checkout-pay]');
    await until(async () => await a.page.locator('.checkout-choices input:enabled').count() === 0, 'the choice is fixed while the form opens');
    go(); await a.page.waitForSelector('[data-checkout-form] iframe', { timeout: 40000 }); await a.page.unroute('**/me/billing/checkout');
    ok(await a.page.locator('[data-due-today]').innerText() === 'A$7.99', 'and the order is what was chosen');
    await a.page.click('[data-checkout-change]'); await a.page.check('input[name=interval][value=year]'); await a.page.check('input[name=interval][value=month]');
    const refused = await pay(a.page, '4000000000000002');
    await refused.getByText(/declined/i).first().waitFor({ timeout: 40000 }); ok(await plans(alex) === '', 'a declined card gives nothing');
    await a.page.screenshot({ path: shots + '/declined.png', fullPage: true });

    const bought = async (member, tier, interval, label) => {
      await choose(member.page, tier, interval); await pay(member.page, '4242424242424242');
      await member.page.waitForURL(/\/account\/membership\?checkout=cs_test_/, { timeout: 60000 }); await member.page.waitForSelector('[data-checkout-result=paid]', { timeout: 40000 });
      ok(await member.page.locator('[data-plan]').getAttribute('data-plan') === tier && await plans(member.email) === (tier === 'plus' ? 'Plus:true' : 'Premium:true'), label + ' bought with a test card');
    };
    await bought(a, 'plus', 'month', 'Plus monthly'); await a.page.screenshot({ path: shots + '/paid.png', fullPage: true });
    ok(!/Until/.test(await a.page.locator('[data-plan]').innerText()) && /Renews on/.test(await a.page.locator('[data-billing]').innerText()), 'a renewing plan shows when it renews, not an end');
    ok((await a.ask('POST', 'me/billing/checkout', { tier: 'premium', interval: 'year' })).body.code === 'billing-already-subscribed', 'a second subscription is refused');
    await a.page.goto(web + '/account/membership/checkout'); await a.page.waitForSelector('[data-checkout-blocked]', { timeout: 30000 }); ok(!await a.page.locator('[data-checkout-pay]').count(), 'and not offered');

    const events = async () => Number(await sql('SELECT count(*) FROM billing_events')); await until(async () => await events() > 0, "Stripe's signed events arrive");
    ok(await sql(`SELECT count(*) FROM billing_entries WHERE kind = 'Payment' AND subscription_id = (SELECT id FROM billing_subscriptions WHERE state = 'Active' AND account_id = ${account(alex)})`) === '1', 'the payment is entered once, by the page and the events together');
    const forged = await fetch('http://localhost:5080/api/webhooks/stripe', { method: 'POST', headers: { 'Stripe-Signature': `t=${Math.floor(Date.now() / 1000)},v1=${'0'.repeat(64)}` }, body: '{}' }); ok(forged.status === 400, 'a forged event is refused');
    const latest = (await stripe('GET', 'events?limit=1&type=invoice.paid')).data[0];
    await until(async () => await sql(`SELECT count(*) FROM billing_events WHERE event_id = '${latest.id}'`) === '1', 'the paid event is stored once');

    // Stripe's own page: cancel there, and the event changes it here.
    await membership(a.page); await a.page.click('[data-manage-billing]'); await a.page.waitForURL(/billing\.stripe\.com/, { timeout: 40000 });
    await a.page.getByText('Swoovr Plus').first().click({ timeout: 40000 });
    await a.page.locator('[data-testid=cancel-subscription-button]').click({ timeout: 40000 });
    await a.page.waitForURL(/\/cancel/, { timeout: 40000 }); await a.page.getByRole('button', { name: /^cancel (plan|subscription)/i }).or(a.page.locator('[data-testid=confirm]')).first().click({ timeout: 40000 });
    await until(async () => await sql(`SELECT renews FROM billing_subscriptions WHERE state = 'Active' AND account_id = ${account(alex)}`) === 'f', 'cancelled on Stripe’s page, known here');
    await membership(a.page); ok(/won't renew/.test(await a.page.locator('[data-billing]').innerText()) && await plans(alex) === 'Plus:true', 'the plan stays until the end of the paid time'); await a.page.screenshot({ path: shots + '/cancelled.png', fullPage: true });
    await end(alex); await until(async () => await plans(alex) === '', 'ended at Stripe, ended here');
    await bought(a, 'premium', 'month', 'Premium monthly');

    const s = await signIn(sam);
    ok((await s.ask('POST', 'me/billing/checkout/' + new URL(a.page.url()).searchParams.get('checkout'))).status === 404, 'another member’s checkout gives nothing');
    await bought(s, 'plus', 'year', 'Plus yearly'); await end(sam); await until(async () => await plans(sam) === '', 'ended again');
    await bought(s, 'premium', 'year', 'Premium yearly');

    await s.page.goto(web + '/account/data'); await s.page.waitForSelector('[data-paid-plan=stripe]', { timeout: 30000 });
    ok(/paid until \d+ \w+ \d{4}/.test(await s.page.locator('[data-paid-plan]').innerText()), 'the deletion page shows the paid time that would be lost'); await s.page.screenshot({ path: shots + '/delete.png', fullPage: true });

    // The page's own policy: Stripe only there, and nothing blocked while paying.
    const policy = async path => (await s.page.goto(web + path)).headers()['content-security-policy'];
    ok((await policy('/account/membership/checkout')).includes('js.stripe.com') && !(await policy('/account/membership')).includes('stripe'), 'only the checkout page may load Stripe');
    const blocked = [...a.page.problems, ...s.page.problems].filter(p => /Content Security Policy/i.test(p.text)
      // Stripe's frames have policies of their own; only ours counts here.
      && (p.at.startsWith(web) || /wasm-unsafe-eval|hooks\.stripe\.com|api\.stripe\.com https:\/\/checkout/.test(p.text))).map(p => p.text); if (blocked.length) console.log([...new Set(blocked)].slice(0, 6).join('\n')); ok(blocked.length === 0, 'the policy blocked nothing');
    // Phone size.
    await s.page.setViewportSize({ width: 375, height: 800 }); await membership(s.page); ok(await s.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'it fits a phone'); await s.page.screenshot({ path: shots + '/phone.png', fullPage: true });
    console.log(`PASS: checkout browser journey (${passed}).`);
  } catch (error) {
    // What the page looked like, for whoever reads the failure.
    if (last) await last.screenshot({ path: shots + '/failed.png', fullPage: true }).catch(() => {});
    throw error;
  } finally {
    await end(alex).catch(() => {}); await end(sam).catch(() => {});
    await browser.close();
  }
})().catch(error => { console.error(String(error.stack || error).replace(/(rk|sk|pk)_test_\w+/g, '<key>').slice(0, 1800)); process.exit(1); });
