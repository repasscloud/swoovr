// Optional real Keycloak acceptance for the members realm (design D31-D41).
// Needs the local stack (./scripts/docker-local.sh up), the paired API/database selected by
// local-tokens.cjs and the web host on http://localhost:5081 configured for Keycloak. Accounts are fictional adults
// at example.test; every email is caught by the local mail sink, nothing is delivered.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { assertSwoovrType } = require('../ui-fonts.cjs');
const { web, api, keycloak, cli, call, localEnv, memberClientId, ownedRunId, expectOwnedRegistration, claimOwnedRegistration } = require('./local-tokens.cjs');
const mailSink = 'http://localhost:8025';
const realm = 'swoovr-members-dev';
const output = process.env.SWOOVR_BROWSER_OUTPUT || '.local/auth-browser';
for (const url of [web, api, keycloak, mailSink]) if (!['localhost', '127.0.0.1'].includes(new URL(url).hostname)) throw Error('Auth checks require loopback hosts');
const b64 = value => Buffer.from(value).toString('base64url');
const claims = token => JSON.parse(Buffer.from(token.split('.')[1], 'base64url'));
// Signed-in account content is Interactive WebAssembly (D59): wait until it has loaded from the API.
const accountReady = page => page.waitForSelector('[data-account-panel=ready]', { timeout: 20000 });
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function mailLink(to, after) {
  for (let i = 0; i < 40; i++) {
    const list = await (await fetch(mailSink + '/api/v1/messages')).json();
    const message = list.messages.find(m => m.To.some(t => t.Address === to) && Date.parse(m.Created) >= after);
    if (message) return (await (await fetch(`${mailSink}/api/v1/message/${message.ID}`)).json()).Text.match(/https?:\/\/\S+/)[0];
    await sleep(250);
  }
  throw Error('Expected email was not caught by the mail sink');
}
// The simulated SMS sender addresses each code to sms-<E.164 digits>@simulated.swoovr.invalid (VerificationSenders.Address),
// so only this phone's messages count, even when other local checks are sending codes at the same time.
async function mailCode(phone, after) {
  const to = `sms-${phone.replace(/^\+/, '')}@simulated.swoovr.invalid`;
  for (let i = 0; i < 40; i++) {
    const list = await (await fetch(mailSink + '/api/v1/messages')).json();
    for (const m of list.messages.filter(m => Date.parse(m.Created) >= after - 1000 && m.To.some(t => t.Address.toLowerCase() === to))) {
      const text = (await (await fetch(`${mailSink}/api/v1/message/${m.ID}`)).json()).Text;
      const code = /Your Swoovr code is (\d{6})/.exec(text)?.[1]; if (code) return code;
    }
    await sleep(250);
  }
  throw Error('Expected the simulated mobile code in the mail sink');
}
async function mailCount(to) {
  const list = await (await fetch(mailSink + '/api/v1/messages')).json();
  return list.messages.filter(m => m.To.some(t => t.Address === to)).length;
}


(async () => {
  await fs.mkdir(output, { recursive: true, mode: 0o700 });
  const edge = await require('./managed-edge.cjs').managedEdge(chromium), browser = edge.browser;
  const shot = (page, name) => page.screenshot({ path: `${output}/${name}.png`, fullPage: true });
  const themeFailures=[];
  const themeCheck=async check=>{try{await check();pass();}catch(error){themeFailures.push(error);console.error("FAIL theme (#143): "+error.message);}};
  let passed = 0; const pass = () => passed++;
  try {
    const email = `fictional.adult.${ownedRunId?ownedRunId+".":""}${Date.now()}@example.test`, password = 'Correct-horse-' + crypto.randomBytes(4).toString('hex');
    await expectOwnedRegistration(email);
    // Private beta (D62): the fictional address is pre-authorised before it registers.
    await cli('beta', 'add', email);
    const context = await browser.newContext({ colorScheme: 'light', viewport: { width: 1280, height: 1000 } });
    const page = await context.newPage();

    // Launch splash (UI-STYLE.md): the first sign-in visit of a browser session plays it on our page,
    // then hands off to Keycloak; later visits in the same session go straight there.
    let started = Date.now();
    await page.goto(web + '/account/sign-in');
    assert.equal(await page.locator('#splash .word span').count(), 6); pass();
    assert.equal(await page.evaluate(() => document.documentElement.classList.contains('play')), true); pass();
    await assertSwoovrType(page, 'launch splash'); pass();
    await page.waitForURL(url => url.origin === keycloak, { timeout: 6000 });
    assert.ok(Date.now() - started >= 2000, 'the splash runs its full ~2.2 s before the hand-off'); pass();
    assert.equal((await context.cookies(web + '/account/sign-in')).some(c => c.name === 'swoovr.intro' && c.httpOnly && c.expires === -1), true, 'session-only intro cookie'); pass();
    const again = await page.request.get(web + '/account/sign-in', { maxRedirects: 0 });
    assert.equal(again.status(), 302, 'no replay later in the session'); pass();
    const calmIntro = await browser.newContext({ reducedMotion: 'reduce' }); const quiet = await calmIntro.newPage();
    started = Date.now();
    await quiet.goto(web + '/account/sign-in');
    assert.equal(await quiet.evaluate(() => document.documentElement.classList.contains('calm')), true); pass();
    await quiet.waitForURL(url => url.origin === keycloak, { timeout: 4000 });
    assert.ok(Date.now() - started < 2000, 'reduced motion: logo then a short cross-fade'); pass();
    await calmIntro.close();

    // Theme (D41): Standard only, device light/dark, claims line, no scheme picker.
    await page.goto(web + '/account/sign-in');
    await page.waitForURL(url => url.origin === keycloak);
    assert.match(await page.locator('.sw-ver').innerText(), /^Version \d+\.\d+\.\d+$/); assert.doesNotMatch(await page.locator('body').innerText(), /in development|Starting in Adelaide/i); pass();
    assert.equal(await page.locator('[data-scheme], input[name=scheme]').count(), 0); pass();
    await assertSwoovrType(page, 'Keycloak sign-in'); pass();
    // Standard tokens: on desktop (760px and wider) the page is the background (#FAFAFA light, #0A0A0A dark) and the form
    // sits on a surface card (#FFFFFF light, #161616 dark); phones keep the full-surface screen.
    const colours = () => page.evaluate(() => [getComputedStyle(document.body).backgroundColor, getComputedStyle(document.querySelector('.pf-v5-c-login__container')).backgroundColor]);
    await themeCheck(async()=>assert.deepEqual(await colours(), ['rgb(250, 250, 250)', 'rgb(255, 255, 255)']));
    await page.emulateMedia({ colorScheme: 'dark' });
    await page.waitForFunction(() => document.documentElement.classList.contains('pf-v5-theme-dark'));
    await themeCheck(async()=>assert.deepEqual(await colours(), ['rgb(10, 10, 10)', 'rgb(22, 22, 22)']));
    await assertSwoovrType(page, 'Keycloak sign-in dark'); pass();
    await shot(page, 'sign-in-dark');
    await page.emulateMedia({ colorScheme: 'light' });
    const calm = await browser.newContext({ reducedMotion: 'reduce' }); const still = await calm.newPage();
    await still.goto(web + '/account/sign-in'); await still.waitForURL(url => url.origin === keycloak);
    assert.equal(await still.evaluate(() => document.documentElement.classList.contains('sw-enter')), false, 'reduced motion: no stagger'); pass();
    await calm.close();

    // Registration (D40): blocked without the 18+ checkbox; email-first; then password.
    await page.goto(web + '/account/create?invited=true');
    await page.waitForSelector('#kc-register-form');
    await assertSwoovrType(page, 'Keycloak registration'); pass();
    const entering = () => page.evaluate(() => document.documentElement.classList.contains('sw-enter'));
    assert.equal(await entering(), true, 'a new screen staggers in'); pass();
    await page.fill('#email', email); await page.fill('#firstName', 'Ana');if(await page.locator('#lastName').count())await page.fill('#lastName','Example');else{const failure=Error('Installed registration lacks the required surname field (#162 provider rollout)');themeFailures.push(failure);console.error('FAIL installed provider: '+failure.message);}
    // The page keeps "Create account" disabled until the box is ticked (prototype); the realm must still
    // refuse a submission that bypasses the page, so submit the form directly.
    assert.equal(await page.locator('#kc-register').isDisabled(), true); pass();
    await Promise.all([page.waitForNavigation(), page.evaluate(() => document.getElementById('kc-register-form').requestSubmit())]);
    assert.match(await page.locator('#input-error-terms-accepted').innerText(), /18 or over/); pass();
    assert.equal(await entering(), false, 'a re-render of the same screen does not animate again'); pass();
    assert.equal(await mailCount(email), 0, 'no account or email before the 18+ confirmation'); pass();
    await shot(page, 'register-blocked');
    started = Date.now();
    await page.check('#termsAccepted');
    assert.equal(await page.locator('#kc-register').isEnabled(), true); pass();
    await Promise.all([page.waitForNavigation(), page.click('#kc-register-form [type=submit]')]);
    await page.goto(await mailLink(email, started));
    await page.fill('#password-new', password); await page.fill('#password-confirm', password);
    await Promise.all([page.waitForURL(u=>['/explore','/welcome'].includes(new URL(u).pathname)),page.click('[type=submit]')]);
    await claimOwnedRegistration(email);
    // Issue 254 (D342): unfinished setup opens the onboarding screens from every page, the account page included.
    await page.goto(web+'/account');await page.waitForURL(web+'/welcome');assert.equal(await page.locator('[data-tab]').count(),0,'no tabs during onboarding');pass();
    await page.waitForSelector('[data-onboarding-step=names]',{timeout:20000});
    assert.equal(await page.inputValue('#onboarding-first'),'Ana','validated provider name starts as an unconfirmed suggestion');pass();
    await page.fill('#onboarding-last','Example');
    assert.equal(await page.locator('[data-onboarding-step=names] button[type=submit]').isDisabled(),true,'confirmation required');pass();
    await page.check('[data-onboarding-names-confirm]');
    await page.click('[data-onboarding-step=names] button[type=submit]');
    await page.waitForSelector('[data-onboarding-step=names]',{state:'detached'});pass();
    // Issue 134: walk the current set-up steps (D342, D382) in whatever order they come: date of birth, mobile number and its
    // code, then the profile steps. Only the steps this suite needs are filled; the rest have their own suite.
    const seen = [], phone = '+61491570006';
    for (let i = 0; i < 15 && new URL(page.url()).pathname === '/welcome'; i++) {
      const at = await page.waitForSelector('[data-onboarding-step]', { timeout: 20000 }).then(el => el.getAttribute('data-onboarding-step')).catch(() => null);
      if (!at) break;
      seen.push(at);
      if (at === 'dob') { await page.fill('#onboarding-dob', '1990-05-01'); await page.check('[data-onboarding-dob-confirm]'); }
      else if (at === 'mobile') { started = Date.now(); await page.fill('#onboarding-mobile', '0491 570 006'); } // Australia: +61491570006
      else if (at === 'code') await page.fill('#onboarding-code', await mailCode(phone, started));
      else if (at === 'profile') { if (!await page.locator('[data-city-picked]').count()) { await page.fill('#onboarding-home-city', 'Adelaide'); await page.locator('[data-city]').first().click(); } }
      else if (at === 'photos') { await page.click('[data-onboarding-words-instead]'); continue; }
      else if (at === 'picture-text') await page.fill('#onboarding-picture-text', 'Coffee first, then mountains.');
      else if (at === 'modes') await page.check('[data-onboarding-mode=friends] input');
      await page.click(`[data-onboarding-step=${at}] button[type=submit]`);
      await page.waitForFunction(name => document.querySelector('[data-onboarding-step]')?.getAttribute('data-onboarding-step') !== name, at, { timeout: 20000 });
    }
    assert.ok(seen.includes('dob'), `set-up asked for the date of birth (${seen.join(', ')})`);
    // D474 (Issue 663): a new member acknowledges the Privacy Notice in force, after the account steps.
    assert.ok(seen.includes('privacy') && seen.indexOf('privacy') > seen.indexOf('dob'), `set-up asked to read the Privacy Notice after the date of birth (${seen.join(', ')})`);
    pass();
    await page.waitForURL(url => new URL(url).pathname !== '/welcome', { timeout: 20000 }); pass();
    await page.goto(web+'/account');await accountReady(page);
    assert.match(await page.locator('h1').innerText(), /Account settings/); pass();
    assert.equal(await page.locator('[data-adult-attested]').getAttribute('data-adult-attested'), 'true'); pass();
    assert.equal(await page.locator('[data-member-area]').getAttribute('data-member-area'), 'true'); pass();
    assert.equal(await page.locator('[data-session-method]').getAttribute('data-session-method'), 'unknown', 'email-first registration session has no method evidence'); pass();
    const cookies = await context.cookies(web);
    const session = cookies.find(c => c.name.startsWith('swoovr.member'));
    assert.ok(session?.httpOnly && session.sameSite === 'Lax'); pass();
    assert.ok(!cookies.some(c => /eyJ/.test(c.value)), 'no token in browser cookies'); pass();
    await shot(page, 'account-new');
    // D442: Me opens the member's own profile (issue 585); the top bar stays pinned (issue 584); MFA is a row button (issue 590).
    assert.equal(await page.locator('a[data-tab=Me]').getAttribute('href'), '/me/profile'); pass();
    assert.equal(await page.locator('.app-header').evaluate(e => getComputedStyle(e).position), 'sticky'); pass();
    await page.locator('[data-mfa-value]').waitFor();
    assert.doesNotMatch(await page.locator('[data-mfa-value]').innerText(), /Optional/); pass();
    assert.match(await page.locator('#mfa > [data-mfa-action].settings-row-action').innerText(), /Set up authenticator|Replace authenticator/); pass();
    await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
    assert.equal(Math.round(await page.locator('.app-header').evaluate(e => e.getBoundingClientRect().top)), 0, 'the top bar never slides up'); pass();

    // Sign out is a POST with antiforgery; a cross-site GET does nothing.
    assert.ok([404, 405].includes((await page.request.get(web + '/account/sign-out', { maxRedirects: 0 })).status())); pass();
    await page.goto(web + '/account'); await accountReady(page);
    assert.match(await page.locator('h1').innerText(), /Account settings/, 'GET must not sign out'); pass();
    await Promise.all([page.waitForURL(web + '/'), page.getByRole('button', { name: 'Sign out', exact: true }).click()]);
    await page.goto(web + '/account');
    assert.equal(page.url(),web+'/','guest account navigation returns to the home preview');pass();
    assert.equal(await page.locator('a[href="/account/sign-in"]').count()>0,true);pass();

    // Password sign-in through the web app carries method evidence.
    await page.goto(web + '/account/sign-in');
    await page.fill('#username', email); await page.fill('#password', password);
    await Promise.all([page.waitForURL(web+'/explore'),page.click('#kc-login')]);await page.goto(web+'/account');
    assert.equal(await page.locator('[data-session-method]').getAttribute('data-session-method'), 'emailPassword'); pass();

    // API (D35): real token accepted; tampered, unsigned, cross-realm and missing tokens rejected.
    const verifier = crypto.randomBytes(32).toString('base64url');
    const challenge = crypto.createHash('sha256').update(verifier).digest('base64url');
    const redirect = web + '/signin-oidc';
    let code;
    const direct = await context.newPage();
    direct.on('request', r => { if (r.url().startsWith(redirect)) code = new URL(r.url()).searchParams.get('code'); });
    await direct.route(redirect + '**', route => route.fulfill({ body: 'captured' }));
    await direct.goto(`${keycloak}/realms/${realm}/protocol/openid-connect/auth?client_id=${encodeURIComponent(memberClientId)}&response_type=code&scope=openid&redirect_uri=${encodeURIComponent(redirect)}&code_challenge=${challenge}&code_challenge_method=S256&state=t&nonce=t`);
    for (let i = 0; i < 50 && !code; i++) await sleep(100);
    const tokenResponse = await (await fetch(`${keycloak}/realms/${realm}/protocol/openid-connect/token`, { method: 'POST', body: new URLSearchParams({ grant_type: 'authorization_code', code, redirect_uri: redirect, client_id: memberClientId, client_secret: await localEnv('SWOOVR_MEMBERS_WEB_SECRET'), code_verifier: verifier }) })).json();
    await direct.close();
    const token = tokenResponse.access_token;
    const sessionCall = value => call(value, '/api/session');
    const ok = await sessionCall(token);
    assert.equal(ok.status, 200); pass();
    const summary = ok.body;
    assert.deepEqual(summary, { realm: 'members', method: 'emailPassword', multiFactor: false, emailVerified: true, adultAttested: true, memberArea: true, adminArea: false, supportArea: false, beta: 'enrolled', emailChangeProblem: null }, JSON.stringify({ summary, amr: claims(token).amr })); pass();
    const [header, payload, signature] = token.split('.');
    const forged = body => b64(JSON.stringify(body));
    const original = claims(token);
    for (const [name, value] of [
      ['missing', null],
      ['tampered method', `${header}.${forged({ ...original, amr: ['pwd', 'otp'] })}.${signature}`],
      ['moved to staff realm', `${header}.${forged({ ...original, iss: keycloak + '/realms/swoovr-staff-dev' })}.${signature}`],
      ['wrong audience', `${header}.${forged({ ...original, aud: 'account' })}.${signature}`],
      ['signature removed', `${header}.${payload}.`],
      ['alg none', `${b64(JSON.stringify({ alg: 'none', typ: 'JWT' }))}.${payload}.`],
      ['malformed', 'not.a.token'],
    ]) { assert.equal((await sessionCall(value)).status, 401, name); pass(); }

    console.log('PASS: all seven API authentication negative cases returned401');

    // Lockout (D37): 3 failures lock for 15 minutes; a completed reset unlocks immediately.
    const attempt = async (value) => {
      const p = await browser.newPage();
      await p.goto(web + '/account/sign-in'); await p.fill('#username', email); await p.fill('#password', value);
      await Promise.all([p.waitForLoadState('load'), p.click('#kc-login')]); await sleep(400);
      const signedIn = p.url() === web + '/explore'; await p.close(); return signedIn;
    };
    for (let i = 1; i <= 3; i++) assert.equal(await attempt('Wrong-password-' + i), false);
    assert.equal(await attempt(password), false, 'correct password refused while locked'); pass();
    const reset = await browser.newPage(); started = Date.now();
    await reset.goto(web + '/account/sign-in'); await reset.click('text=Forgot password?');
    await reset.fill('#username', email); await reset.click('[type=submit]');
    const newPassword = password + '-new';
    await reset.goto(await mailLink(email, started));
    await reset.fill('#password-new', newPassword); await reset.fill('#password-confirm', newPassword);
    await Promise.all([reset.waitForURL(url => url.origin === web), reset.click('[type=submit]')]);
    await reset.close();
    assert.equal(await attempt(newPassword), true, 'reset clears the lock immediately'); pass();

    // Passkey (D33): register with a virtual authenticator, then sign in without a password.
    const passkeyContext = await browser.newContext();
    const passkeyPage = await passkeyContext.newPage();
    const cdp = await passkeyContext.newCDPSession(passkeyPage);
    await cdp.send('WebAuthn.enable');
    // Presence is simulated, so Keycloak's passkey autofill may sign in before the button is pressed.
    const { authenticatorId } = await cdp.send('WebAuthn.addVirtualAuthenticator', { options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true } });
    await passkeyPage.goto(web + '/account/sign-in');
    await passkeyPage.fill('#username', email); await passkeyPage.fill('#password', newPassword);
    await Promise.all([passkeyPage.waitForURL(web+'/explore'),passkeyPage.click('#kc-login')]);await passkeyPage.goto(web+'/account');
    await passkeyPage.route(redirect + '**', route => route.fulfill({ body: 'registered' }));
    await passkeyPage.goto(`${keycloak}/realms/${realm}/protocol/openid-connect/auth?client_id=${encodeURIComponent(memberClientId)}&response_type=code&scope=openid&redirect_uri=${encodeURIComponent(redirect)}&code_challenge=${challenge}&code_challenge_method=S256&state=p&nonce=p&kc_action=webauthn-register-passwordless`);
    // #63: page.route never sees a redirect's follow-up request, so Keycloak's 302 reaches the web host, which can't finish
    // this hand-made sign-in (state "p") and, since f4f6239, sends it to /account?signin=retry. Either landing means
    // Keycloak finished the registration; the stored credential below is what this step checks.
    await Promise.all([passkeyPage.waitForURL(url => url.href.startsWith(redirect) || url.href.startsWith(web + '/account?signin=retry')), passkeyPage.click('#registerWebAuthn')]);
    const stored = (await cdp.send('WebAuthn.getCredentials', { authenticatorId })).credentials;
    assert.ok(stored.length === 1 && stored[0].isResidentCredential && stored[0].rpId === 'localhost', 'discoverable passkey stored for the local RP ID'); pass();
    await passkeyPage.unroute(redirect + '**');
    await passkeyContext.clearCookies();
    await passkeyPage.goto(web + '/account/sign-in');
    if (!passkeyPage.url().startsWith(web + '/explore')) {
      await sleep(1500);
      if (passkeyPage.url().startsWith(keycloak)) await passkeyPage.click('#authenticateWebAuthnButton');
    }
    await passkeyPage.waitForURL(web+'/explore');await passkeyPage.goto(web+'/account');await accountReady(passkeyPage);
    assert.match(await passkeyPage.locator('h1').innerText(), /Account settings/); pass();
    await shot(passkeyPage, 'account-passkey');
    await passkeyContext.close();

    // Invitation-only realms: no self-registration and no social providers (D31).
    for (const other of ['swoovr-venues-dev', 'swoovr-staff-dev']) {
      const p = await browser.newPage();
      await p.goto(`${keycloak}/realms/${other}/account`);
      assert.equal(await p.locator('a:has-text("Create an account")').count(), 0, other + ' registration link'); pass();
      assert.equal(await p.locator('#kc-social-providers').count(), 0, other + ' social providers'); pass();
      await p.close();
    }

    // 320px reflow on the account page.
    await page.setViewportSize({ width: 320, height: 800 });
    await page.goto(web + '/account'); await accountReady(page);
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= 320)); pass();
    await shot(page, 'account-320');
    await context.close();
    if(themeFailures.length)throw new AggregateError(themeFailures,'Installed Keycloak presentation/profile assertions failed (#143/#162); independent authentication checks completed');
    console.log(`PASS: ${passed} members-realm checks in actual Edge against local Keycloak 26.8.1: launch splash once per session (reduced-motion cross-fade) then Keycloak, prototype sign-in screens light/dark with Helvetica Neue computed on every text element and arrival stagger rules, 18+ blocking registration, email-first verification, server-side web session, password and passkey sign-in, API token validation negatives, 3-failure lockout cleared by reset, invitation-only venues/staff realms, 320px account page.`);
  } finally { await edge.close(); }
})().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
