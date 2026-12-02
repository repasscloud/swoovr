// Q207 (D522, #743): a decision on a case about a staff member takes effect only after another admin with no conflict and
// the Trust and Safety Leader sign it off, neither of them the proposer. Covers, through the API and the Admin pages:
// - granting the leader (root; refused for a non-admin, audited);
// - a report about a staff-linked member: proposing claims the case and applies nothing; a second proposal and
//   proposals by another reviewer are refused; the proposer, Support and a conflicted admin can't approve; the case can't
//   close; a leader's rejection, then a new proposal;
// - the admin approval alone applies nothing; the leader's approval on the case page applies it (the member is warned),
//   audited with the sign-off; the "Awaiting sign-off" view; closing afterwards;
// - an account-level action on a staff member is refused (it goes through a case);
// - claim and release.
// Desktop and 390 px screenshots of the case page. Every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { admin, createStaff, createMember, memberToken, staffToken, elevatedRootToken, fillStaffOtp, matchReady, call, cli, sql, claims } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const code = r => [r.status, r.body?.code];
  try {
    const root = await elevatedRootToken(browser);
    const names = ['prop', 'adm2', 'lead', 'conf', 'sup'];
    const staff = Object.fromEntries(await Promise.all(names.map(async n => [n, await createStaff('so-' + n)])));
    for (const n of names)
      assert.equal((await call(root, '/api/admin/invitations', { method: 'POST', body: { email: staff[n].email, role: n === 'sup' ? 'support' : 'admin' } })).status, 201);
    const st = {}, sid = {};
    for (const n of names) {
      st[n] = await staffToken(browser, staff[n]); await call(st[n], '/api/session');
      sid[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(st[n]).sub}'`);
    }

    // ---- Granting the leader: root (or an admin who can manage the account), Admin role only, audited.
    const revision = async id => (await call(root, `/api/admin/staff/accounts/${id}`)).body.account.revision;
    const lead = async (id, leader) => call(root, `/api/admin/staff/accounts/${id}/ts-leader`, { method: 'POST', body: { leader, expectedRevision: await revision(id), reason: 'ts-leader-appointed', confirm: true } });
    assert.equal((await lead(sid.sup, true)).status, 400, 'a Support-only account cannot be the leader'); pass();
    assert.equal((await call(st.adm2, `/api/admin/staff/accounts/${sid.adm2}/ts-leader`, { method: 'POST', body: { leader: true, expectedRevision: await revision(sid.adm2), reason: 'ts-leader-appointed', confirm: true } })).status, 403, 'nobody grants it to themselves'); pass();
    let r = await lead(sid.lead, true);
    assert.deepEqual([r.status, r.body.trustSafetyLeader], [200, true]); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'staff.ts-leader-granted' AND target_id = '${sid.lead}'`), '1'); pass();
    // PR 858 review: the CLI appoints a root admin, who holds Admin without a role grant, then the test revokes it again.
    const rootId = await sql(`SELECT id FROM accounts WHERE subject = '${claims(root).sub}'`);
    assert.equal(await sql(`SELECT count(*) FROM role_grants WHERE account_id = '${rootId}' AND role = 'Admin'`), '0', 'the root admin has no Admin grant'); pass();
    await cli('ts-leader', 'grant', claims(root).sub);
    assert.equal(await sql(`SELECT trust_safety_leader FROM accounts WHERE id = '${rootId}'`), 't'); pass();
    await cli('ts-leader', 'revoke', claims(root).sub);
    assert.equal(await sql(`SELECT trust_safety_leader FROM accounts WHERE id = '${rootId}'`), 'f'); pass();
    // A fresh token for the leader, so the new flag is read on their next request (it is read from the account each time).
    st.lead = await staffToken(browser, staff.lead); await call(st.lead, '/api/session');

    // ---- A member reports Bob, the linked member account of a staff member (conf): a case about staff.
    const reporter = await createMember('so-rep'), bob = await createMember('so-bob'), plain = await createMember('so-plain');
    await cli('beta', 'add', reporter.email, bob.email, plain.email);
    const tok = {}, ids = {}, pid = {};
    for (const [n, m] of [['rep', reporter], ['bob', bob], ['plain', plain]]) {
      tok[n] = await memberToken(browser, m);
      pid[n] = (await call(tok[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Sign-off ' + n, homeCityId: ADELAIDE } })).body.publicId;
      ids[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tok[n]).sub}'`);
      await call(tok[n], '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tok[n]);
    }
    assert.equal((await call(root, `/api/admin/staff-links/${sid.conf}`, { method: 'PUT', body: { memberAccountId: ids.bob } })).status, 204); pass();
    const category = (await call(tok.rep, '/api/report-categories')).body[0].id;
    const report = async who => {
      const made = await call(tok.rep, '/api/reports', { method: 'POST', body: { subjectType: 'profile', subjectId: pid[who], category, text: 'Fictional sign-off note', block: false } });
      assert.equal(made.status, 201, JSON.stringify(made.body));
      return sql(`SELECT case_id FROM reports WHERE id = '${made.body.id}'`);
    };
    const caseId = await report('bob');
    let detail = (await call(st.prop, `/api/admin/cases/${caseId}`)).body;
    assert.deepEqual([detail.signOffRequired, detail.signOff, detail.case.assignedTo], [true, null, null], 'a case about staff needs sign-off'); pass();

    const warn = { action: 'warn', reason: 'Fictional sign-off reason', hideFromDiscovery: false, noNewRequests: false, noMessages: false };
    const act = (who, body = warn) => call(st[who], `/api/admin/cases/${caseId}/actions`, { method: 'POST', body });
    const decide = (who, signOff, decision) => call(st[who], `/api/admin/cases/${caseId}/sign-offs/${signOff}/${decision}`, { method: 'POST' });
    const warnings = () => sql(`SELECT count(*) FROM sanctions WHERE account_id = '${ids.bob}'`);

    // ---- Proposing applies nothing and claims the case.
    r = await act('prop');
    assert.equal(r.status, 202, JSON.stringify(r.body)); pass();
    assert.deepEqual([r.body.signOff.state, r.body.signOff.action, r.body.signOff.reason, r.body.case.assignedTo, r.body.case.awaitingSignOff],
      ['proposed', 'warn', 'Fictional sign-off reason', sid.prop, true]); pass();
    let signOff = r.body.signOff.id;
    assert.equal(await warnings(), '0', 'nothing applied yet'); pass();
    assert.deepEqual(code(await act('prop')), [409, 'sign-off-required'], 'one open proposal per case'); pass();
    assert.deepEqual(code(await act('adm2')), [409, 'case-assigned'], "another reviewer's case"); pass();
    assert.deepEqual(code(await decide('prop', signOff, 'approve')), [409, 'sign-off-refused'], 'never your own proposal'); pass();
    assert.deepEqual(code(await decide('prop', signOff, 'reject')), [409, 'sign-off-refused']); pass();
    // A linked member account stays in the Support queue (D134 routes on the employee mark); Support may see it, never sign off.
    assert.deepEqual(code(await decide('sup', signOff, 'approve')), [409, 'sign-off-refused'], 'Support never signs off'); pass();
    assert.deepEqual(code(await decide('conf', signOff, 'approve')), [403, 'conflict-of-interest'], 'a conflicted admin cannot approve'); pass();
    assert.deepEqual(code(await call(st.prop, `/api/admin/cases/${caseId}/close`, { method: 'POST' })), [409, 'sign-off-required'], 'no closing before sign-off'); pass();
    assert.deepEqual(code(await call(st.adm2, `/api/admin/accounts/${ids.bob}/sanctions`, { method: 'POST', body: warn })), [409, 'sign-off-required'], 'no account-level shortcut'); pass();
    const awaiting = (await call(st.adm2, '/api/admin/cases?status=awaiting-sign-off')).body;
    assert.ok(awaiting.some(c => c.id === caseId && c.awaitingSignOff), 'listed as awaiting sign-off'); pass();

    // ---- The leader rejects; a new proposal follows.
    r = await decide('lead', signOff, 'reject');
    assert.deepEqual([r.status, r.body.signOff.state], [200, 'rejected']); pass();
    assert.equal(await warnings(), '0'); pass();
    r = await act('prop');
    assert.equal(r.status, 202); signOff = r.body.signOff.id; pass();

    // ---- The admin approval alone applies nothing; the same admin can't approve twice.
    r = await decide('adm2', signOff, 'approve');
    assert.deepEqual([r.status, r.body.signOff.state, r.body.signOff.adminApprovedBy, r.body.signOff.leaderApprovedBy], [200, 'proposed', sid.adm2, null]); pass();
    assert.equal(await warnings(), '0'); pass();
    assert.deepEqual(code(await decide('adm2', signOff, 'approve')), [409, 'sign-off-refused']); pass();
    // PR 858 review: having approved, the admin can no longer approve but can still reject while it waits.
    r = await call(st.adm2, `/api/admin/cases/${caseId}`);
    assert.deepEqual([r.status, r.body.canApprove, r.body.canReject], [200, false, true]); pass();

    // ---- The leader signs it off on the case page; the decision runs.
    const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 } })).newPage();
    await page.goto(admin + '/sign-in'); await page.fill('#username', staff.lead.email); await page.fill('#password', staff.lead.password); await page.click('#kc-login');
    await fillStaffOtp(page, staff.lead); await page.waitForURL(u => u.href.startsWith(admin) && !u.href.includes('/realms/'), { timeout: 30000 });
    await page.goto(admin + '/cases?status=awaiting-sign-off');
    await page.locator(`tr[data-case="${caseId}"] [data-awaiting-sign-off]`).waitFor(); pass();
    await page.goto(`${admin}/cases/${caseId}`);
    await page.locator('[data-sign-off="proposed"]').waitFor(); pass();
    assert.equal(await page.getAttribute('[data-sign-off-admin]', 'data-sign-off-admin'), 'done'); pass();
    assert.equal(await page.getAttribute('[data-sign-off-leader]', 'data-sign-off-leader'), 'waiting'); pass();
    assert.equal(await page.textContent('[data-act]'), 'Propose for sign-off'); pass();
    if (output) await page.screenshot({ path: `${output}/staff-signoff-case-1440.png`, fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    if (output) await page.screenshot({ path: `${output}/staff-signoff-case-390.png`, fullPage: true });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await Promise.all([page.waitForLoadState('load'), page.click('[data-sign-off-approve]')]); await page.waitForLoadState('networkidle');
    await page.locator('[data-sign-off="approved"]').waitFor(); pass();
    assert.equal(await warnings(), '1', 'the member is warned once signed off'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'moderation.warn' AND target_id = '${caseId}' AND detail LIKE '%:sign-off:${signOff}'`), '1'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'case.sign-off-approved' AND target_id = '${caseId}'`), '2'); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action IN ('case.sign-off-proposed','case.sign-off-rejected') AND target_id = '${caseId}'`), '3'); pass();
    assert.ok(!(await call(st.adm2, '/api/admin/cases?status=awaiting-sign-off')).body.some(c => c.id === caseId), 'no longer awaiting'); pass();
    if ((await call(st.prop, `/api/admin/cases/${caseId}`)).body.case.awaitingAcknowledgement)
      assert.equal((await call(st.prop, `/api/admin/cases/${caseId}/acknowledge`, { method: 'POST' })).status, 200);
    r = await call(st.prop, `/api/admin/cases/${caseId}/close`, { method: 'POST' });
    assert.equal(r.status, 200, 'closes after sign-off: ' + JSON.stringify(r.body)); pass();

    // ---- A case about a member: no sign-off; claim and release.
    const memberCase = await report('plain');
    detail = (await call(st.sup, `/api/admin/cases/${memberCase}`)).body;
    assert.equal(detail.signOffRequired, false); pass();
    r = await call(st.sup, `/api/admin/cases/${memberCase}/claim`, { method: 'POST' });
    assert.deepEqual([r.status, r.body.case.assignedTo], [200, sid.sup]); pass();
    assert.deepEqual(code(await call(st.adm2, `/api/admin/cases/${memberCase}/claim`, { method: 'POST' })), [409, 'case-assigned']); pass();
    r = await call(st.adm2, `/api/admin/cases/${memberCase}/release`, { method: 'POST' });
    assert.deepEqual([r.status, r.body.case.assignedTo], [200, null], 'an admin releases'); pass();
    assert.equal((await call(st.sup, `/api/admin/cases/${memberCase}/actions`, { method: 'POST', body: warn })).status, 200, 'member cases apply at once'); pass();

    console.log(`PASS: case sign-off for staff subjects (${passed} checks).`);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
