// Shared helpers for local acceptance tests: fictional members created through the local
// Keycloak admin API, real tokens from the authorization-code + PKCE flow in actual Edge,
// and the API's operator commands. Local development only; nothing here is a real credential.
const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const { execFile } = require('node:child_process');
const path=require('node:path'),ownedSupport=require('./owned-support.cjs');
const owned=ownedSupport.loadManifest(process.env.SWOOVR_OWNED_RUN_MANIFEST);
const ownedOverrides=['SWOOVR_TEST_WEB_BASE','SWOOVR_TEST_ADMIN_BASE','SWOOVR_TEST_ENV_PATH','SWOOVR_TEST_PG_CONTAINER','SWOOVR_TEST_PG_PORT','SWOOVR_TEST_ROOT_FIXTURE','SWOOVR_TEST_MEMBER_CLIENT','SWOOVR_TEST_STAFF_CLIENT'];
if(ownedOverrides.some(key=>process.env[key]!==undefined)&&!owned)throw Error('Extended test overrides require a private owned-run manifest.');
if(owned){for(const[key,value]of Object.entries({SWOOVR_TEST_API_BASE:owned.api,SWOOVR_TEST_APP_DATABASE:owned.database,SWOOVR_TEST_WEB_BASE:owned.web,SWOOVR_TEST_ADMIN_BASE:owned.admin,SWOOVR_TEST_ENV_PATH:owned.envPath,SWOOVR_TEST_PG_CONTAINER:owned.pgContainer,SWOOVR_TEST_PG_PORT:String(owned.pgPort),SWOOVR_TEST_ROOT_FIXTURE:owned.rootFixture,SWOOVR_TEST_MEMBER_CLIENT:owned.memberClient,SWOOVR_TEST_STAFF_CLIENT:owned.staffClient}))if(process.env[key]!==value)throw Error('Owned test overrides must match their paired manifest.');}

// An isolated SSR runner may pair its owned loopback API with an owned throwaway database.
// Require both overrides together; other suites retain the normal local stack unchanged.
const isolatedApi=process.env.SWOOVR_TEST_API_BASE,isolatedDatabase=process.env.SWOOVR_TEST_APP_DATABASE;
if(Boolean(isolatedApi)!==Boolean(isolatedDatabase)||isolatedDatabase&&!/^swoovr_registry_ui_[0-9a-f]{32}$/.test(isolatedDatabase)
 ||isolatedApi&&!/^http:\/\/127\.0\.0\.1:[0-9]{1,5}$/.test(isolatedApi))throw new Error('Use paired owned loopback API and registry UI database test overrides.');
const database=isolatedDatabase||'swoovr';
const keycloak = 'http://localhost:8180', api = isolatedApi||'http://127.0.0.1:5080', web = owned?.web||'http://localhost:5081', admin = owned?.admin||'http://localhost:5082';
const memberClientId=owned?.memberClient||'swoovr-web',staffClientId=owned?.staffClient||'swoovr-admin-web';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const claims = token => JSON.parse(Buffer.from(token.split('.')[1], 'base64url'));

async function localEnv(key) {
  const env = await fs.readFile(owned?.envPath||'.local/docker.env', 'utf8');
  return ownedSupport.parseEnv(env)[key];
}
async function realmApiFor(realm){if(owned)return ownedSupport.ownedRealm(owned,realm);const{localRealmApi}=await import('../../scripts/auth/provision.mjs');return localRealmApi({realm});}
async function expectOwnedRegistration(email){if(owned)await ownedSupport.journal(owned,{kind:'expected',realm:'swoovr-members-dev',email,username:email,source:'browser-registration'});}
async function claimOwnedRegistration(email){if(owned)await ownedSupport.claimRegistration(owned,email);}

/** A fictional adult member with a verified email; the 18+ attestation is accepted at first sign-in. */
async function createMember(label) {
  const realmApi = await realmApiFor('swoovr-members-dev');
  const email = owned?ownedSupport.fixtureEmail(owned,label):`fictional.${label}.${Date.now()}.${crypto.randomBytes(3).toString('hex')}@example.test`;
  const password = 'Correct-horse-' + crypto.randomBytes(6).toString('hex');
  await realmApi('/users', 'POST', {
    username: email, email, firstName: 'Fictional', lastName: 'Example', enabled: true,
    // Simulated for the local sandbox only; never evidence of real email ownership.
    emailVerified: true,
    credentials: [{ type: 'password', value: password, temporary: false }],
  });
  return { email, password };
}

/**
 * A fictional staff-realm person (local staff realm only, D136) with a verified email and a password. A support or
 * admin role still needs an invitation from an admin; this only creates the Keycloak user.
 */
async function createStaff(label) {
  const realmApi = await realmApiFor('swoovr-staff-dev');
  const email = owned?ownedSupport.fixtureEmail(owned,label,true):`fictional.staff.${label}.${Date.now()}.${crypto.randomBytes(3).toString('hex')}@example.test`;
  const password = 'Correct-horse-' + crypto.randomBytes(6).toString('hex');
  // Staff MFA enrolment is mandatory (#193): each fictional staff person gets a ready-made authenticator, as the root fixture does.
  const totpSecret = Array.from(crypto.randomBytes(32), byte => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'[byte % 32]).join('');
  await realmApi('/users', 'POST', { username: email, email, firstName: 'Fictional', lastName: 'Staff', enabled: true, emailVerified: true,
    credentials: [{ type: 'password', value: password, temporary: false }, ownedSupport.otpCredential(totpSecret)] });
  return { email, password, totpSecret };
}

/** Signs in through the real Keycloak page and exchanges the code for an access token. */
async function codeToken(browser, { realm, clientId, secretKey, redirect, fill }) {
  const verifier = crypto.randomBytes(32).toString('base64url');
  const challenge = crypto.createHash('sha256').update(verifier).digest('base64url');
  const context = await browser.newContext();
  const page = await context.newPage();
  let code;
  page.on('request', r => { if (r.url().startsWith(redirect)) code = new URL(r.url()).searchParams.get('code'); });
  await page.route(redirect + '**', route => route.fulfill({ body: 'captured' }));
  await page.goto(`${keycloak}/realms/${realm}/protocol/openid-connect/auth?client_id=${clientId}&response_type=code&scope=openid&redirect_uri=${encodeURIComponent(redirect)}&code_challenge=${challenge}&code_challenge_method=S256&state=s&nonce=n`);
  await fill(page);
  for (let i = 0; i < 100 && !code; i++) await sleep(100);
  await context.close();
  if (!code) throw new Error('No authorization code for ' + realm);
  const response = await fetch(`${keycloak}/realms/${realm}/protocol/openid-connect/token`, { method: 'POST', body: new URLSearchParams({
    grant_type: 'authorization_code', code, redirect_uri: redirect, client_id: clientId, client_secret: await localEnv(secretKey), code_verifier: verifier }) });
  const token = (await response.json()).access_token;
  if (!token) throw new Error('Token exchange failed for ' + realm);
  return token;
}

const memberToken = async (browser, member) => { const token=await codeToken(browser, {
  realm: 'swoovr-members-dev', clientId: memberClientId, secretKey: 'SWOOVR_MEMBERS_WEB_SECRET', redirect: web + '/signin-oidc',
  fill: async page => {
    await page.fill('#username', member.email); await page.fill('#password', member.password); await page.click('#kc-login');
    // Admin-created users still get the realm's 18+ terms action on first sign-in; accepting it records the attestation.
    await page.waitForLoadState();
    if (page.url().includes('execution=TERMS_AND_CONDITIONS')) await page.click('[name=accept]');
  },
 });
  if(member.confirmRegisteredNames!==false)await confirmFictionalRegisteredNames(token);
  if(member.privacyAcknowledged!==false)await acknowledgeFictionalPrivacyNotice(token);
  if(member.onboarded!==false)await markFictionalOnboarded(token);
  return token;
};

/**
 * Issue 389 (D382): suites written before the first-sign-in profile steps skip them, the way an existing member who
 * finished them would. Fixture-only (direct SQL on the local test database, never an API bypass); a suite that tests
 * onboarding passes `onboarded: false`.
 */
async function markFictionalOnboarded(token) {
  await call(token, '/api/me');
  const subject = claims(token).sub;
  if (!/^[0-9a-f-]{36}$/i.test(subject)) throw new Error('Unexpected subject');
  await sql(`UPDATE member_profiles SET onboarding_completed_at = now() WHERE onboarding_completed_at IS NULL AND account_id IN (SELECT id FROM accounts WHERE subject = '${subject}')`);
}

/**
 * D474 (Issue 663): suites written before the Privacy Notice step acknowledge the notice in force through the API, the way
 * a member who read it would. A suite that tests the step passes `privacyAcknowledged: false`.
 */
async function acknowledgeFictionalPrivacyNotice(token) {
  const current = await call(token, '/api/me/privacy-notice');
  if (current.status === 200 && !current.body.acknowledged) await call(token, '/api/me/privacy-notice/acknowledge', { method: 'POST', body: { version: current.body.version } });
}

/** Explicit completion for owned fictional fixtures only, never a runtime auto-confirmation. */
async function confirmFictionalRegisteredNames(token) {
  const current=await call(token,'/api/me/registered-names');
  if(current.status===200&&!current.body.confirmed)await call(token,'/api/me/registered-names',{method:'PUT',body:{firstName:'Fictional',lastName:'Example',mononym:false,expectedRevision:current.body.revision,confirm:true}});
}

/**
 * A member token through the app's own client (swoovr-mobile: public, code + PKCE, com.swoovr.app redirect), the token
 * a mobile app sends as its bearer (D520: kept for the Flutter app). The redirect never loads (the scheme is the app's), so the code is read from
 * Keycloak's Location header.
 */
async function appToken(browser, member) {
  const realm = `${keycloak}/realms/swoovr-members-dev`, redirect = 'com.swoovr.app:/oauth2redirect';
  const verifier = crypto.randomBytes(32).toString('base64url');
  const challenge = crypto.createHash('sha256').update(verifier).digest('base64url');
  const context = await browser.newContext();
  const page = await context.newPage();
  let code;
  page.on('response', r => { const l = r.headers()['location']; if (l?.startsWith('com.swoovr.app:')) code = new URL(l.replace('com.swoovr.app:', 'https://app.invalid')).searchParams.get('code'); });
  await page.goto(`${realm}/protocol/openid-connect/auth?` + new URLSearchParams({ client_id: 'swoovr-mobile', response_type: 'code', scope: 'openid profile email',
    redirect_uri: redirect, state: 's', nonce: 'n', code_challenge: challenge, code_challenge_method: 'S256' })).catch(() => {});
  if (!code && await page.$('#username')) {
    await page.fill('#username', member.email); await page.fill('#password', member.password);
    await page.click('#kc-login').catch(() => {});
    await page.waitForLoadState().catch(() => {});
    if (page.url().includes('execution=TERMS_AND_CONDITIONS')) await page.click('[name=accept]').catch(() => {});
  }
  for (let i = 0; i < 100 && !code; i++) await sleep(100);
  await context.close();
  if (!code) throw new Error('No app authorization code');
  const response = await fetch(`${realm}/protocol/openid-connect/token`, { method: 'POST', body: new URLSearchParams({
    grant_type: 'authorization_code', code, redirect_uri: redirect, client_id: 'swoovr-mobile', code_verifier: verifier }) });
  const token = (await response.json()).access_token;
  if (!token) throw new Error('App token exchange failed');
  if(member.confirmRegisteredNames!==false)await confirmFictionalRegisteredNames(token);
  if(member.privacyAcknowledged!==false)await acknowledgeFictionalPrivacyNotice(token);
  if(member.onboarded!==false)await markFictionalOnboarded(token);
  return token;
}

/** A staff-realm token through the admin app's client: password, then the staff member's one-time code when Keycloak asks (#193). */
const staffToken = (browser, staff) => codeToken(browser, {
  realm: 'swoovr-staff-dev', clientId: staffClientId, secretKey: 'SWOOVR_STAFF_WEB_SECRET', redirect: admin + '/signin-oidc',
  fill: async page => {
    await page.fill('#username', staff.email); await page.fill('#password', staff.password); await page.click('#kc-login');
    await fillStaffOtp(page, staff);
  },
});

/** After the password page: a fictional staff member's one-time code, when Keycloak asks for it (#193). */
async function fillStaffOtp(page, staff) {
  await page.waitForLoadState();
  if (!staff.totpSecret || !await page.locator('#otp').count()) return;
  const { totp } = await import('../../scripts/auth/totp.mjs');
  // Keycloak refuses a code reused within its window, so wait for a fresh 30-second step.
  while (Math.floor(Date.now() / 30000) <= (staff.lastOtpStep ?? -1)) await sleep(500);
  staff.lastOtpStep = Math.floor(Date.now() / 30000);
  await page.fill('#otp', totp(staff.totpSecret)); await page.click('#kc-login');
}

/** The local root admin (password + OTP). Needs `./scripts/docker-local.sh root-admin` and an enrolled TOTP. */
async function rootAdminToken(browser) {
  const { totp } = await import('../../scripts/auth/totp.mjs');
  const fixturePath = owned?.rootFixture||'.local/swoovr-root-admin.json';
  const fixture = JSON.parse(await fs.readFile(fixturePath, 'utf8'));
  if(owned&&fixture.runId!==owned.runId)throw Error('Owned root fixture does not match this run.');
  if (!fixture.fictional || !fixture.totpSecret) throw new Error('Run tests/auth/root-admin.browser.cjs once to enrol the fictional root admin');
  return codeToken(browser, {
    realm: 'swoovr-staff-dev', clientId: staffClientId, secretKey: 'SWOOVR_STAFF_WEB_SECRET', redirect: admin + '/signin-oidc',
    fill: async page => fillRootAdmin(page, fixture, fixturePath, totp),
  });
}

/**
 * D322 (#193): a root admin token whose Keycloak session carries a completed same-session MFA elevation, the way the admin
 * app does it: sign in, begin the challenge, re-authenticate in the same session (prompt=login, max_age=0: password and a
 * fresh one-time code), then complete with the fresh token. Admin and Trust & Safety mutations need it; it lasts minutes.
 */
async function elevatedRootToken(browser) {
  const { totp } = await import('../../scripts/auth/totp.mjs');
  const fixturePath = owned?.rootFixture||'.local/swoovr-root-admin.json';
  const fixture = JSON.parse(await fs.readFile(fixturePath, 'utf8'));
  if (owned && fixture.runId !== owned.runId) throw Error('Owned root fixture does not match this run.');
  const realm = 'swoovr-staff-dev', redirect = admin + '/signin-oidc';
  const context = await browser.newContext();
  try {
    const page = await context.newPage();
    let code;
    page.on('request', r => { if (r.url().startsWith(redirect)) code = new URL(r.url()).searchParams.get('code'); });
    await page.route(redirect + '**', route => route.fulfill({ body: 'captured' }));
    const exchange = async (extra, fill) => {
      code = undefined;
      const verifier = crypto.randomBytes(32).toString('base64url');
      const challenge = crypto.createHash('sha256').update(verifier).digest('base64url');
      await page.goto(`${keycloak}/realms/${realm}/protocol/openid-connect/auth?` + new URLSearchParams({ client_id: staffClientId, response_type: 'code', scope: 'openid',
        redirect_uri: redirect, code_challenge: challenge, code_challenge_method: 'S256', state: 's', nonce: crypto.randomBytes(8).toString('hex'), ...extra }));
      await fill(page);
      for (let i = 0; i < 100 && !code; i++) await sleep(100);
      if (!code) throw new Error('No authorization code for the root admin');
      const response = await fetch(`${keycloak}/realms/${realm}/protocol/openid-connect/token`, { method: 'POST', body: new URLSearchParams({
        grant_type: 'authorization_code', code, redirect_uri: redirect, client_id: staffClientId, client_secret: await localEnv('SWOOVR_STAFF_WEB_SECRET'), code_verifier: verifier }) });
      const token = (await response.json()).access_token;
      if (!token) throw new Error('Token exchange failed for the root admin');
      return token;
    };
    const first = await exchange({}, p => fillRootAdmin(p, fixture, fixturePath, totp));
    const begin = await call(first, '/api/admin/mfa/elevation/begin', { method: 'POST' });
    if (begin.status !== 200) throw new Error(`MFA elevation begin: ${begin.status} ${begin.body?.code ?? ''}`);
    // Keycloak's same-session reauthentication form may omit the username field.
    const second = await exchange({ prompt: 'login', max_age: '0' }, async p => {
      if (await p.locator('#username').isEditable().catch(() => false)) await p.fill('#username', fixture.username);
      await p.fill('#password', fixture.password); await p.click('#kc-login');
      await p.waitForSelector('#otp');
      while (Math.floor(Date.now() / 30000) <= (fixture.lastOtpStep ?? -1)) await sleep(500);
      fixture.lastOtpStep = Math.floor(Date.now() / 30000);
      await fs.writeFile(fixturePath, JSON.stringify(fixture), { mode: 0o600 });
      await p.fill('#otp', totp(fixture.totpSecret)); await p.click('#kc-login');
    });
    const done = await call(second, '/api/admin/mfa/elevation/complete', { method: 'POST', body: { challenge: begin.body.challenge } });
    if (done.status !== 200) throw new Error(`MFA elevation complete: ${done.status} ${done.body?.code ?? ''}`);
    return second;
  } finally {
    await context.close();
  }
}

/** Fills the staff realm's password and OTP pages for the fictional root admin (also used to sign in to the admin app). */
async function fillRootAdmin(page, fixture, fixturePath, totp) {
  if (!fixture) {
    ({ totp } = await import('../../scripts/auth/totp.mjs'));
    fixturePath = owned?.rootFixture||'.local/swoovr-root-admin.json';
    fixture = JSON.parse(await fs.readFile(fixturePath, 'utf8'));
  }
  if(owned&&(fixturePath!==owned.rootFixture||fixture.runId!==owned.runId))throw Error('Root login must use this run\'s own private MFA fixture.');
  await page.fill('#username', fixture.username); await page.fill('#password', fixture.password); await page.click('#kc-login');
  await page.waitForSelector('#otp');
  // Keycloak refuses a code reused within its window, so wait for a fresh 30-second step.
  while (Math.floor(Date.now() / 30000) <= (fixture.lastOtpStep ?? -1)) await sleep(500);
  fixture.lastOtpStep = Math.floor(Date.now() / 30000);
  await fs.writeFile(fixturePath, JSON.stringify(fixture), { mode: 0o600 });
  await page.fill('#otp', totp(fixture.totpSecret)); await page.click('#kc-login');
}

/**
 * Completes what discovery needs since slice R (D138, D139): a fictional date of birth and, for Dating, a gender with a
 * "show me" that includes everyone ("prefer not to say" is never a show-me value, D161), so suites written before R keep
 * matching. Pass options to vary them.
 */
async function matchReady(token, { dateOfBirth = '1990-01-01', gender = 'woman', showMe = ['man', 'woman', 'non-binary', 'another'] } = {}) {
  await confirmFictionalRegisteredNames(token);
  const age = await call(token, '/api/me/age', { method: 'PUT', body: { dateOfBirth, confirmed: true } });
  const identity = await call(token, '/api/me/identity', { method: 'PUT', body: { gender, showGender: true, showOrientation: false, showAge: true, datingShowMe: showMe } });
  return [age.status, identity.status];
}

/**
 * #88: time-limited elevated access for a staff token (identity-open, evidence-export or termination), with a fictional
 * recorded purpose. Grants belong to the account, so the admin app's session gets it too.
 */
async function elevate(token, capability, purpose = 'Fictional acceptance test') {
  const r = await call(token, '/api/admin/access/grants', { method: 'POST', body: { capability, purpose } });
  if (r.status !== 201) throw new Error(`elevate ${capability}: ${r.status} ${r.body?.code ?? ''}`);
  return r.body;
}

/** Runs an API operator command with the local database connection. */
async function cli(...args) {
  const connection = `Host=127.0.0.1;Port=5433;Database=${database};Username=swoovr;Password=${await localEnv('SWOOVR_DB_PASSWORD')}`;
  const dll = owned?.apiDll||'src/Swoovr.Api/bin/Debug/net10.0/Swoovr.Api.dll';
  // `accounts purge` deletes Keycloak users through the API's deletion client (D169) and Didit sessions (D173), and keys
  // terminated-email holds from the founder secret as the hosts do (D171).
  const env = { ...process.env, ConnectionStrings__Swoovr: connection, DOTNET_ENVIRONMENT: 'Development',
    Founders__Secrets__1: process.env.Founders__Secrets__1 ?? await localEnv('SWOOVR_FOUNDER_SECRET_V1') ?? '',
    MemberAdmin__ClientSecret: await localEnv('SWOOVR_MEMBERS_API_ADMIN_SECRET') ?? '',
    Didit__ApiKey: await localEnv('SWOOVR_DIDIT_API_KEY') ?? '', Didit__WorkflowId: await localEnv('SWOOVR_DIDIT_WORKFLOW_ID') ?? '',
    // #49: `notifications sweep` emails travel reminders through the local mail sink, as the hosts do.
    Email__Smtp__Host: process.env.Email__Smtp__Host ?? '127.0.0.1', Email__Smtp__Port: process.env.Email__Smtp__Port ?? '1025',
    Moderation__EscalationEmail: await localEnv('SWOOVR_ESCALATION_EMAIL') ?? '', Moderation__EscalationBackupEmail: await localEnv('SWOOVR_ESCALATION_BACKUP_EMAIL') ?? '',
    // D203: `accounts purge` deletes photo objects from the same R2 bucket the hosts use.
    Media__R2__Endpoint: await localEnv('SWOOVR_R2_ENDPOINT') ?? '', Media__R2__Bucket: await localEnv('SWOOVR_R2_BUCKET') ?? '',
    Media__R2__AccessKeyId: await localEnv('SWOOVR_R2_ACCESS_KEY_ID') ?? '', Media__R2__SecretAccessKey: await localEnv('SWOOVR_R2_SECRET_ACCESS_KEY') ?? '' };
  return new Promise((resolve, reject) => execFile('dotnet', [dll, ...args], { env,cwd:owned?path.resolve(__dirname,'../../src/Swoovr.Api'):undefined,maxBuffer:8e6,
  }, (error, stdout, stderr) => {
    if(!error){resolve(stdout);return;}
    if(!owned){reject(new Error(stderr||error.message));return;}
    const message=ownedSupport.cliError(stderr);
    fs.appendFile(path.resolve(__dirname,'../../.local/owned-browser-runs',owned.runId,'cli-errors.log'),stderr||error.message,{mode:0o600})
      .finally(()=>reject(new Error(message))).catch(()=>{});
  }));
}

/** Runs SQL in the local database container and returns trimmed rows. */
function sql(query) {
  return new Promise((resolve, reject) => execFile('docker', ['exec', owned?.pgContainer||'swoovr-local-postgres-1', 'psql',...(owned?['-p',String(owned.pgPort)]:[]), '-U', 'swoovr', '-d', database,...(owned?['-v','ON_ERROR_STOP=1']:[]), '-tAc', query],
    (error, stdout, stderr) => error ? reject(new Error(stderr)) : resolve(stdout.trim())));
}

/** Calls the API with a bearer token. */
async function call(token, path, { method = 'GET', body, headers = {} } = {}) {
  const response = await fetch(api + path, { method, headers: {
    'Swoovr-Version': '2026-10-28', ...headers,
    ...(token ? { Authorization: 'Bearer ' + token } : {}), ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
    ...(body === undefined ? {} : { body: JSON.stringify(body) }) });
  const text = await response.text();
  return { status: response.status, body: text ? JSON.parse(text) : null };
}

/**
 * Q206 (D521): a report's evidence is sealed, so the database holds no snapshot to read. This reads it the way staff do:
 * the case page (GET /api/admin/cases/{id}) with an admin or support token, which opens the sealed items and audits the read.
 * Returns the snapshot strings for that report (optionally one kind), oldest first.
 */
async function caseEvidence(staffToken, reportId, kind) {
  const caseId = await sql(`SELECT case_id FROM reports WHERE id = '${reportId}'`);
  const detail = await call(staffToken, `/api/admin/cases/${caseId}`);
  if (detail.status !== 200) throw new Error('Case evidence read failed: ' + detail.status);
  return detail.body.evidence.filter(e => e.reportId === reportId && (kind === undefined || e.kind === kind)).map(e => e.snapshot);
}

/** The local members realm's admin API (management only, never sign-in evidence). */
async function membersRealm() {
  return realmApiFor('swoovr-members-dev');
}

/** Text bodies of the local mail sink's messages to one address, newest first. */
async function mailTo(address) {
  const list = await (await fetch('http://127.0.0.1:8025/api/v1/search?query=' + encodeURIComponent(`to:"${address}"`))).json();
  return Promise.all((list.messages ?? []).map(async m => (await (await fetch(`http://127.0.0.1:8025/api/v1/message/${m.ID}`)).json()).Text));
}

module.exports = { caseEvidence, markFictionalOnboarded, keycloak, api, web, admin, memberClientId,staffClientId,ownedRunId:owned?.runId,expectOwnedRegistration,claimOwnedRegistration,sleep, claims, localEnv, createMember, createStaff, memberToken, appToken, staffToken, fillStaffOtp, rootAdminToken, elevatedRootToken, fillRootAdmin,
  cli, sql, call, membersRealm, mailTo, matchReady, elevate };
