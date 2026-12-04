// Local acceptance for slice R (D137–D140, D151): date of birth required and never shown, age shown unless hidden,
// gender and reciprocal Dating "show me", excluded intentions that work both ways in Explore, profiles and requests,
// the viewer's own filters (age, required chips any/all, ID Verified only, visitor visibility), Plus filters only on
// Plus through the entitlement service, and the web pages in actual Edge. Same local stack as
// tests/discovery/market.browser.cjs. Every member is a fictional adult created for this run.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, rootAdminToken, elevatedRootToken, cli, sql, call, claims, matchReady } = require('../auth/local-tokens.cjs');

const ADELAIDE = 2078025, GLENELG = 2070830, MELBOURNE = 2158177;
const everyone = ['man', 'woman', 'non-binary', 'another']; // "prefer not to say" is never a show-me value (D161)
const todayIn = zone => new Intl.DateTimeFormat('en-CA', { timeZone: zone }).format(new Date());
const plus = days => { const d = new Date(todayIn('Australia/Adelaide') + 'T00:00:00Z'); d.setUTCDate(d.getUTCDate() + days); return d.toISOString().slice(0, 10); };

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const output = process.env.SWOOVR_SCREENSHOTS;
  try {
    const root = await elevatedRootToken(browser);
    const names = ['ana', 'bob', 'cal', 'dex', 'eve', 'fay', 'gus', 'hal', 'ivy', 'tom', 'gle', 'pns', 'oth', 'det', 'val', 'dcl', 'act', 'acp'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('match-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const homes = { tom: MELBOURNE, gle: GLENELG };
    const tokens = {}, ids = {}, pid = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional ' + n[0].toUpperCase() + n.slice(1), homeCityId: homes[n] ?? ADELAIDE } });
      assert.equal(saved.status, 200, n);
      for (const mode of ['dating', 'friends']) await call(tokens[n], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      pid[n] = saved.body.publicId;
      ids[n] = await sql(`SELECT id FROM accounts WHERE subject = '${claims(tokens[n]).sub}'`);
    }
    // Identities: ana a woman looking for men, bob a man looking for women, cal a man looking for men, dex non-binary
    // looking for everyone; eve has no date of birth; fay has no gender; the rest look for everyone.
    await matchReady(tokens.ana, { gender: 'woman', showMe: ['man'] });
    await matchReady(tokens.bob, { gender: 'man', showMe: ['woman'], dateOfBirth: '1990-06-01' });
    await matchReady(tokens.cal, { gender: 'man', showMe: ['man'] });
    await matchReady(tokens.dex, { gender: 'non-binary', showMe: everyone });
    await call(tokens.fay, '/api/me/age', { method: 'PUT', body: { dateOfBirth: '1992-02-02', confirmed:true } });
    for (const n of ['gus', 'hal', 'ivy', 'tom', 'gle', 'det', 'val', 'dcl', 'act', 'acp']) await matchReady(tokens[n]);
    await call(tokens.eve, '/api/me/identity', { method: 'PUT', body: { gender: 'woman', showGender: true, showOrientation: false, showAge: true, datingShowMe: everyone } });
    const code = r => [r.status, r.body?.code];
    const explore = async (who, mode = 'friends') => { const r = await call(tokens[who], '/api/explore?mode=' + mode); return r.status === 200 ? r.body.people : r; };
    const ids_ = people => people.map(p => p.id);
    const modes = (await call(tokens.ana, '/api/modes')).body;
    const chip = (mode, i) => modes.find(m => m.id === mode).intentions[i].id;
    const [X, Y, Z] = [chip('friends', 0), chip('friends', 1), chip('friends', 2)];
    const setChips = (who, chips) => call(tokens[who], '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true, intentions: chips } });
    const filters = (who, body, mode = 'friends') => call(tokens[who], `/api/me/modes/${mode}/filters`, { method: 'PUT', body: { idVerifiedOnly: false, ...body } });

    // Options are data (D138).
    let r = await call(tokens.ana, '/api/profile-options');
    assert.deepEqual(r.body.genders.map(g => g.id), ['man', 'woman', 'trans-man', 'trans-woman', 'non-binary', 'another', 'unsaid']); // D382 (Q181.1 A)
    assert.deepEqual(r.body.showMe.map(g => g.id), everyone); // "Man" and "Woman" include Trans man and Trans woman assert.ok(r.body.orientations.length >= 5); pass();

    // Date of birth (D139): required, never an age alone, never shown.
    assert.deepEqual(code(await call(tokens.eve, '/api/me/age', { method: 'PUT', body: { age: 30 } })), [400, 'date-of-birth-required']); pass();
    assert.deepEqual(code(await call(tokens.eve, '/api/me/age', { method: 'PUT', body: {} })), [400, 'date-of-birth-required']); pass();
    assert.deepEqual(code(await call(tokens.eve, '/api/me/age', { method: 'PUT', body: { dateOfBirth: '2999-01-01' } })), [400, 'invalid-age']); pass();
    assert.deepEqual(code(await call(tokens.eve, '/api/explore?mode=friends')), [403, 'date-of-birth-required']); pass();
    assert.ok(!ids_(await explore('ana')).includes(pid.eve)); pass(); // out of discovery
    assert.equal((await call(tokens.ana, `/api/profiles/${pid.eve}`)).status, 404); pass();
    let people = await explore('gus');
    const bobCard = people.find(p => p.id === pid.bob);
    assert.equal(typeof bobCard.age, 'number'); assert.equal(bobCard.gender, 'Man'); pass();
    assert.ok(!JSON.stringify(people).includes('1990-')); pass(); // never the date
    assert.ok(!JSON.stringify(await call(tokens.gus, `/api/profiles/${pid.bob}`)).includes('1990-')); pass();
    // Hiding the age or gender hides them on cards, but the filters still use them.
    await call(tokens.bob, '/api/me/identity', { method: 'PUT', body: { gender: 'man', showGender: false, showOrientation: false, showAge: false, datingShowMe: ['woman'] } });
    people = await explore('gus');
    assert.deepEqual([people.find(p => p.id === pid.bob).age, people.find(p => p.id === pid.bob).gender], [null, null]); pass();
    await filters('gus', { minAge: 18, maxAge: 25 });
    assert.ok(!ids_(await explore('gus')).includes(pid.bob)); pass(); // bob is in his thirties, hidden age or not
    await filters('gus', {});
    assert.ok(ids_(await explore('gus')).includes(pid.bob)); pass();
    // A date of birth that ID verification matched can't change without support (D158; the mark is simulated here, the
    // real path is in tests/verification/didit.browser.cjs).
    await sql(`UPDATE member_profiles SET age_status = 'Verified', date_of_birth_verified = true WHERE account_id = '${ids.ivy}'`);
    assert.deepEqual(code(await call(tokens.ivy, '/api/me/age', { method: 'PUT', body: { dateOfBirth: '1980-01-01' } })), [409, 'date-of-birth-locked']); pass();
    assert.equal((await call(tokens.ivy, '/api/me/age', { method: 'PUT', body: { dateOfBirth: '1990-01-01' } })).status, 200); pass(); // the same date is fine

    // Dating needs a gender and a "show me"; both are reciprocal (D138).
    assert.deepEqual(code(await call(tokens.fay, '/api/explore?mode=dating')), [403, 'dating-details-required']); pass();
    assert.ok(ids_(await explore('ana')).includes(pid.fay)); pass(); // Friends doesn't need them
    assert.ok(!ids_(await explore('gus', 'dating')).includes(pid.fay)); pass();
    people = ids_(await explore('ana', 'dating'));
    assert.ok(people.includes(pid.bob)); pass(); // woman→man and man→woman
    assert.ok(!people.includes(pid.cal) && !people.includes(pid.dex) && !people.includes(pid.gus)); pass(); // one-sided or not her choice
    assert.ok(!ids_(await explore('cal', 'dating')).includes(pid.ana)); pass();
    assert.ok(!ids_(await explore('dex', 'dating')).includes(pid.ana)); pass(); // dex includes women, ana doesn't include non-binary
    r = await call(tokens.ana, `/api/profiles/${pid.cal}`);
    assert.equal(r.status, 200); assert.deepEqual(r.body.modes.map(m => m.id), ['friends']); pass(); // Dating isn't shared
    assert.deepEqual(code(await call(tokens.ana, '/api/requests', { method: 'POST', body: { to: pid.cal, mode: 'dating' } })), [404, 'not-available']); pass();
    assert.equal((await call(tokens.ana, '/api/requests', { method: 'POST', body: { to: pid.cal, mode: 'friends' } })).status, 201); pass();
    assert.equal((await call(tokens.ana, '/api/requests', { method: 'POST', body: { to: pid.bob, mode: 'dating' } })).status, 201); pass();
    // Q57 (D161): "prefer not to say" is a privacy choice: never a show-me value, and discoverable to any show me;
    // "another gender" is an inclusive show-me category; neither limits the person to others with the same option.
    assert.deepEqual(code(await call(tokens.pns, '/api/me/identity', { method: 'PUT', body: { gender: 'woman', showGender: true, showOrientation: false, showAge: true, datingShowMe: ['unsaid'] } })), [400, 'invalid-profile']); pass();
    await matchReady(tokens.pns, { gender: 'unsaid', showMe: ['man', 'woman'] });
    await matchReady(tokens.oth, { gender: 'another', showMe: ['woman'] });
    assert.ok(ids_(await explore('ana', 'dating')).includes(pid.pns)); pass(); // ana shows herself men only, yet sees someone who prefers not to say
    assert.ok(ids_(await explore('bob', 'dating')).includes(pid.pns)); pass();
    assert.ok(ids_(await explore('cal', 'dating')).includes(pid.pns)); pass(); // any show me includes them (cal looks for men only)
    assert.ok(!ids_(await explore('dex', 'dating')).includes(pid.pns)); pass(); // but pns's own show me (men and women) leaves out dex (non-binary)
    assert.ok(ids_(await explore('pns', 'dating')).includes(pid.bob)); pass(); // not limited to others who prefer not to say
    assert.equal((await call(tokens.pns, '/api/explore?mode=dating')).body.people.find(p => p.id === pid.bob)?.gender ?? null, null); pass(); // bob hid his gender
    assert.ok(ids_(await explore('gus', 'dating')).includes(pid.oth)); pass(); // gus (a woman) includes "another gender"
    assert.ok(!ids_(await explore('ana', 'dating')).includes(pid.oth)); pass(); // ana's show me leaves it out
    assert.ok(ids_(await explore('oth', 'dating')).includes(pid.gus)); pass(); // oth sees women, not only "another"
    // Identity validation; orientation never decides who anyone sees.
    assert.deepEqual(code(await call(tokens.gus, '/api/me/identity', { method: 'PUT', body: { gender: 'robot', showGender: true, showOrientation: false, showAge: true, datingShowMe: everyone } })), [400, 'invalid-profile']); pass();
    assert.deepEqual(code(await call(tokens.gus, '/api/me/identity', { method: 'PUT', body: { gender: 'man', pronouns: 'x'.repeat(51), showGender: true, showOrientation: false, showAge: true, datingShowMe: everyone } })), [400, 'invalid-profile']); pass(); // D382: pronouns up to 50
    assert.deepEqual(code(await call(tokens.gus, '/api/me/identity', { method: 'PUT', body: { gender: 'man', showGender: true, showOrientation: false, showAge: true, datingShowMe: ['robot'] } })), [400, 'invalid-profile']); pass();
    await call(tokens.dex, '/api/me/identity', { method: 'PUT', body: { gender: 'non-binary', orientation: 'gay', showGender: true, showOrientation: true, showAge: true, datingShowMe: everyone } });
    assert.ok(ids_(await explore('gus', 'dating')).includes(pid.dex)); pass();
    assert.equal(await sql(`SELECT count(*) FROM audit_entries WHERE action = 'identity.updated' AND (detail LIKE '%gay%' OR detail LIKE '%binary%')`), '0'); pass();

    // Required chips (any/all) narrow only the viewer's own results (D140).
    await setChips('gus', [X]); await setChips('hal', [X, Y]); await setChips('ivy', [Y]); await setChips('ana', [Z]);
    await filters('dex', { requiredChips: [X, Y], requiredMatch: 'any' });
    people = ids_(await explore('dex'));
    assert.ok(people.includes(pid.gus) && people.includes(pid.hal) && people.includes(pid.ivy) && !people.includes(pid.bob)); pass();
    await filters('dex', { requiredChips: [X, Y], requiredMatch: 'all' });
    people = ids_(await explore('dex'));
    assert.ok(people.includes(pid.hal) && !people.includes(pid.gus) && !people.includes(pid.ivy)); pass();
    assert.ok(ids_(await explore('gus')).includes(pid.dex)); pass(); // a required chip never hides the viewer from others
    await filters('dex', {});
    // ID Verified only.
    await sql(`UPDATE member_profiles SET id_status = 'Verified', id_checked_at = now() WHERE account_id = '${ids.hal}'`); // simulated for this local test
    await filters('dex', { idVerifiedOnly: true });
    people = ids_(await explore('dex'));
    assert.ok(people.includes(pid.hal) && !people.includes(pid.gus)); pass();
    await filters('dex', {});
    // D486 (DEFAULT, #718): Photo Verified only counts a current badge, never one past its 12-month end (simulated here).
    // oth sets it: their filters are otherwise untouched, so this stays inside the hourly filter-change limit.
    await sql(`UPDATE member_profiles SET photo_status = 'Verified', photo_verified_until = now() + interval '30 days' WHERE account_id = '${ids.hal}'`);
    await sql(`UPDATE member_profiles SET photo_status = 'Verified', photo_verified_until = now() - interval '1 day' WHERE account_id = '${ids.ivy}'`);
    r = await filters('oth', { photoVerifiedOnly: true });
    assert.equal(r.status, 200); assert.equal(r.body.photoVerifiedOnly, true); pass();
    assert.equal((await call(tokens.oth, '/api/me/modes/friends/filters')).body.photoVerifiedOnly, true); pass();
    people = ids_(await explore('oth'));
    assert.ok(people.includes(pid.hal) && !people.includes(pid.ivy) && !people.includes(pid.gus), 'current badge only'); pass();
    await filters('oth', {}); // a client that predates it doesn't send it: the saved choice stays
    assert.equal((await call(tokens.oth, '/api/me/modes/friends/filters')).body.photoVerifiedOnly, true); pass();
    assert.equal((await filters('oth', { photoVerifiedOnly: false })).body.photoVerifiedOnly, false); pass();
    await sql(`UPDATE member_profiles SET photo_status = 'NotStarted', photo_verified_until = NULL WHERE account_id IN ('${ids.hal}', '${ids.ivy}')`);
    // D526 (Q210.3 A): Available now, every tier: only people whose "Available for…" status is on in this mode, gone at its
    // end; a client that predates it keeps the saved choice.
    assert.equal((await call(tokens.hal, '/api/me/availability', { method: 'PUT', body: { choice: 'two-hours', modes: ['friends'] } })).status, 200);
    assert.equal((await call(tokens.ivy, '/api/me/availability', { method: 'PUT', body: { choice: 'until-midnight', modes: ['dating'] } })).status, 200);
    r = await filters('oth', { availableNow: true });
    assert.equal(r.status, 200); assert.equal(r.body.availableNow, true); pass();
    people = ids_(await explore('oth'));
    assert.ok(people.includes(pid.hal) && !people.includes(pid.ivy) && !people.includes(pid.gus), 'available in Friends only'); pass();
    await filters('oth', {});
    assert.equal((await call(tokens.oth, '/api/me/modes/friends/filters')).body.availableNow, true); pass();
    await sql(`UPDATE member_availability SET until = now() - interval '1 second' WHERE account_id = '${ids.hal}'`);
    assert.ok(!ids_(await explore('oth')).includes(pid.hal), 'gone at its end, before the sweep'); pass();
    assert.equal((await filters('oth', { availableNow: false })).body.availableNow, false); pass();
    await call(tokens.ivy, '/api/me/availability', { method: 'DELETE' });

    // Excluded chips work both ways in Explore, profiles and requests (D140).
    await filters('cal', { excludedChips: [Y] });
    assert.ok(!ids_(await explore('cal')).includes(pid.ivy)); pass(); // cal doesn't see someone holding Y
    assert.ok(!ids_(await explore('ivy')).includes(pid.cal)); pass(); // and ivy can't find cal
    assert.equal((await call(tokens.ivy, `/api/profiles/${pid.cal}`)).status, 404); pass(); // their only shared mode was Friends... and Dating fails show me
    assert.deepEqual(code(await call(tokens.ivy, '/api/requests', { method: 'POST', body: { to: pid.cal, mode: 'friends' } })), [404, 'not-available']); pass();
    assert.ok(ids_(await explore('cal')).includes(pid.gus)); pass(); // only Y excludes
    await filters('cal', {});
    assert.ok(ids_(await explore('ivy')).includes(pid.cal)); pass(); // removing it restores both ways

    // Filter validation.
    for (const [body, expected] of [[{ minAge: 40, maxAge: 30 }, 'invalid-filter'], [{ minAge: 17 }, 'invalid-filter'], [{ requiredChips: [chip('dating', 0)] }, 'invalid-filter'],
      [{ requiredChips: [X], excludedChips: [X] }, 'invalid-filter'], [{ requiredChips: modes.find(m => m.id === 'friends').intentions.slice(0, 6).map(i => i.id) }, 'invalid-filter'],
      [{ requiredMatch: '1' }, 'invalid-filter'], [{ visitors: 'everyone' }, 'invalid-filter']])
    { assert.deepEqual(code(await filters('ana', body)), [400, expected], JSON.stringify(body)); pass(); }
    assert.deepEqual(code(await filters('ana', {}, 'travel')), [404, 'unknown-mode']); pass();

    // Plus filters only with Plus from the entitlement service (D137, D151); a lapsed Plus never hides people.
    r = await call(tokens.hal, '/api/me/modes/friends/filters');
    assert.equal(r.body.plusAvailable, false); pass();
    assert.equal((await filters('hal', { maxDistanceKm: 5 })).status, 200); pass(); // D347: Free may filter up to 50 km
    assert.deepEqual(code(await filters('hal', { maxDistanceKm: 100 })), [403, 'plus-required']); pass();
    assert.deepEqual(code(await filters('hal', { sort: 'compatibility' })), [403, 'plus-required']); pass();
    const grant = await call(root, `/api/admin/accounts/${ids.hal}/entitlements`, { method: 'POST', body: { tier: 'plus', endsAt: new Date(Date.now() + 7 * 86400000).toISOString(), reason: 'Fictional tester' } });
    assert.equal(grant.status, 201);
    r = await call(tokens.hal, '/api/me/modes/friends/filters');
    assert.equal(r.body.plusAvailable, true); pass();
    assert.deepEqual(r.body.distanceOptions, [5, 10, 25, 50, 100, 250, 500]); pass();
    assert.equal((await filters('hal', { maxDistanceKm: 5, sort: 'compatibility' })).status, 200); pass();
    people = ids_(await explore('hal'));
    assert.ok(!people.includes(pid.gle) && people.includes(pid.gus)); pass(); // Glenelg is over 5 km from Adelaide's centre
    assert.ok(people.indexOf(pid.ivy) < people.indexOf(pid.bob) || !people.includes(pid.bob)); pass(); // shares Y first
    assert.equal((await filters('hal', { maxDistanceKm: 250, sort: 'compatibility' })).status, 200); pass();
    await call(root, `/api/admin/entitlements/${grant.body.id}/revoke`, { method: 'POST' });
    // D347: a lapsed 250 km filter is kept, applies as 50 km (Glenelg is within it) and still saves unchanged; a new wider one is refused.
    assert.ok(ids_(await explore('hal')).includes(pid.gle)); pass();
    assert.equal((await call(tokens.hal, '/api/me/modes/friends/filters')).body.maxDistanceKm, 250); pass();
    assert.equal((await filters('hal', { maxDistanceKm: 250 })).status, 200); pass();
    assert.deepEqual(code(await filters('hal', { maxDistanceKm: 100 })), [403, 'plus-required']); pass();

    // D538 (DEFAULT, #837): private filter presets per mode. Saving is part of Plus and Premium (D137, Q223); applying checks today's plan.
    const presets = (who, mode = 'friends', path = '', options = {}) => call(tokens[who], `/api/me/modes/${mode}/filter-presets${path}`, options);
    r = await presets('hal');
    assert.equal(r.status, 200); assert.equal(r.body.canSave, false); assert.equal(r.body.max, 5); assert.deepEqual(r.body.presets, []); pass();
    const wideFilters = { minAge: 25, maxAge: 50, requiredChips: [chip('friends', 0)], requiredMatch: 'any', excludedChips: [], idVerifiedOnly: false, visitors: 'both', maxDistanceKm: 250, sort: 'compatibility', details: [], photoVerifiedOnly: false };
    assert.deepEqual(code(await presets('hal', 'friends', '', { method: 'POST', body: { name: 'Wide weekend', filter: { ...wideFilters, maxDistanceKm: 25, sort: 'recent' } } })), [403, 'plus-required']); pass();
    const presetGrant = await call(root, `/api/admin/accounts/${ids.hal}/entitlements`, { method: 'POST', body: { tier: 'plus', endsAt: new Date(Date.now() + 7 * 86400000).toISOString(), reason: 'Fictional tester' } });
    assert.equal(presetGrant.status, 201);
    const savedPreset = await presets('hal', 'friends', '', { method: 'POST', body: { name: '  Wide   weekend ', filter: wideFilters } });
    assert.equal(savedPreset.status, 200); assert.equal(savedPreset.body.name, 'Wide weekend'); assert.equal(savedPreset.body.revision, 1); pass();
    assert.deepEqual(code(await presets('hal', 'friends', '', { method: 'POST', body: { name: 'WIDE WEEKEND', filter: wideFilters } })), [409, 'preset-name-taken']); pass();
    assert.deepEqual(code(await presets('hal', 'friends', '', { method: 'POST', body: { name: 'x'.repeat(41), filter: wideFilters } })), [400, 'invalid-request']); pass();
    assert.deepEqual(code(await presets('hal', 'friends', '', { method: 'POST', body: { name: 'Bad ages', filter: { ...wideFilters, minAge: 60, maxAge: 30 } } })), [400, 'invalid-filter']); pass();
    assert.deepEqual((await presets('hal', 'dating')).body.presets, [], 'mode isolation'); pass();
    assert.deepEqual((await presets('ana')).body.presets, [], 'never another member'); pass();
    assert.deepEqual(code(await presets('ana', 'friends', `/${savedPreset.body.id}/apply`, { method: 'POST' })), [404, 'not-available']); pass();
    assert.deepEqual(code(await presets('ana', 'friends', `/${savedPreset.body.id}`, { method: 'PUT', body: { name: 'Mine', revision: 1 } })), [404, 'not-available']); pass();
    r = await presets('hal', 'friends', `/${savedPreset.body.id}/apply`, { method: 'POST' });
    assert.equal(r.status, 200); assert.deepEqual(r.body.notices, []); assert.equal(r.body.filter.maxDistanceKm, 250); assert.equal(r.body.filter.sort, 'compatibility'); pass();
    r = await presets('hal', 'friends', `/${savedPreset.body.id}`, { method: 'PUT', body: { name: 'Wide weekends', revision: 1 } });
    assert.equal(r.status, 200); assert.equal(r.body.revision, 2); pass();
    assert.deepEqual(code(await presets('hal', 'friends', `/${savedPreset.body.id}`, { method: 'PUT', body: { name: 'From a stale tab', revision: 1 } })), [409, 'revision-conflict']); pass();
    await filters('hal', { maxDistanceKm: 10 });
    await call(root, `/api/admin/entitlements/${presetGrant.body.id}/revoke`, { method: 'POST' });
    // After Plus lapses: listed and applied, narrowed and told, never broadened; applying saves nothing.
    r = await presets('hal');
    assert.equal(r.body.canSave, false); assert.deepEqual(r.body.presets.map(p => p.name), ['Wide weekends']); pass();
    r = await presets('hal', 'friends', `/${savedPreset.body.id}/apply`, { method: 'POST' });
    assert.equal(r.status, 200); assert.equal(r.body.filter.maxDistanceKm, 50); assert.equal(r.body.filter.sort, 'recent'); assert.equal(r.body.filter.minAge, 25); pass();
    assert.deepEqual(r.body.notices.map(n => n.code).sort(), ['plan-distance', 'plan-sort']); pass();
    assert.equal((await call(tokens.hal, '/api/me/modes/friends/filters')).body.maxDistanceKm, 10, 'applying saves nothing'); pass();
    assert.equal(await sql(`SELECT jsonb_typeof(snapshot) || ':' || (snapshot ? 'plusAvailable') FROM filter_presets WHERE account_id = '${ids.hal}'`), 'object:false'); pass();
    r = await presets('hal', 'friends', `/${savedPreset.body.id}`, { method: 'DELETE' });
    assert.equal(r.status, 200); assert.deepEqual(r.body.presets, []); pass();

    // Visitor visibility (D137) in the Travel feed.
    const trip = await call(tokens.tom, '/api/me/trips', { method: 'POST', body: { cityId: ADELAIDE, arrival: plus(3), departure: plus(6), visible: true } });
    assert.equal(trip.status, 201);
    const visitors = async who => (await call(tokens[who], '/api/travel/visitors?mode=friends')).body.people.map(p => p.id);
    assert.ok((await visitors('gus')).includes(pid.tom)); pass(); // both by default
    await filters('gus', { visitors: 'current' });
    assert.ok(!(await visitors('gus')).includes(pid.tom)); pass(); // not arrived yet
    await filters('gus', { visitors: 'upcoming' });
    assert.ok((await visitors('gus')).includes(pid.tom)); pass();
    await filters('gus', { visitors: 'neither' });
    assert.equal((await visitors('gus')).length, 0); pass();
    await filters('gus', {});

    // D536 (DEFAULT, #834): Hide people I've declined. dcl is the viewer. Only requests sent to dcl that dcl declined, in
    // that mode; never someone who declined dcl; never a withdrawn request; viewer-only; off again restores the list.
    const send = async (from, to, mode = 'friends') => { const s = await call(tokens[from], '/api/requests', { method: 'POST', body: { to: pid[to], mode } }); assert.equal(s.status, 201, from + '→' + to); return s.body.id; };
    const answer = async (who, id, route) => assert.equal((await call(tokens[who], `/api/requests/${id}/${route}`, { method: 'POST' })).status < 300, true, route);
    await answer('dcl', await send('gus', 'dcl'), 'decline');           // dcl declined gus in Friends
    await answer('hal', await send('dcl', 'hal'), 'decline');           // hal declined dcl
    await answer('ivy', await send('ivy', 'dcl'), 'withdraw');          // ivy withdrew
    const dclBefore = ids_(await explore('dcl'));
    assert.ok([pid.gus, pid.hal, pid.ivy].every(p => dclBefore.includes(p)), 'fixture: off by default, everyone listed'); pass();
    assert.equal((await call(tokens.dcl, '/api/me/modes/friends/filters')).body.hideDeclined, false, 'off by default'); pass();
    r = await filters('dcl', { hideDeclined: true });
    assert.equal(r.status, 200); assert.equal(r.body.hideDeclined, true); pass();
    let dclPeople = ids_(await explore('dcl'));
    assert.ok(!dclPeople.includes(pid.gus), 'the person dcl declined is hidden'); pass();
    assert.ok(dclPeople.includes(pid.hal), 'never reveals who declined dcl'); pass();
    assert.ok(dclPeople.includes(pid.ivy), 'withdrawn requests are not hidden'); pass();
    assert.deepEqual(dclPeople, dclBefore.filter(p => p !== pid.gus), 'filter only: order unchanged'); pass();
    assert.ok(!/declin/i.test(JSON.stringify(await explore('dcl'))), 'cards never mention declines'); pass();
    assert.ok(ids_(await explore('gus')).includes(pid.dcl), 'viewer-only: gus still sees dcl'); pass();
    assert.ok(ids_(await explore('dcl', 'dating')).includes(pid.gus), 'mode isolation: Dating still lists gus'); pass();
    assert.equal((await call(tokens.dcl, '/api/me/modes/dating/filters')).body.hideDeclined, false, 'per mode'); pass();
    await filters('dcl', {}); // a client that predates it doesn't send it: the saved choice stays
    assert.equal((await call(tokens.dcl, '/api/me/modes/friends/filters')).body.hideDeclined, true); pass();
    assert.equal(await sql(`SELECT hide_declined FROM mode_filters WHERE account_id = '${ids.dcl}' AND mode_id = 'friends'`), 't'); pass();
    assert.equal((await filters('dcl', { hideDeclined: false })).body.hideDeclined, false); pass();
    assert.deepEqual(ids_(await explore('dcl')), dclBefore, 'turning it off restores the list'); pass();

    // Issue 830 (D544): activity filters and the recent-activity band. act is the viewer, acp the person; nobody else takes part.
    const status = (who, body) => call(tokens[who], '/api/me/online-status', body ? { method: 'PUT', body } : {});
    r = await status('act');
    assert.equal(r.status, 200); assert.equal(r.body.activityAvailable, true); assert.equal(r.body.showRecentActivity, false); assert.equal(r.body.activityFilters, false, 'opt-in: off by default'); pass();
    r = await call(tokens.act, '/api/me/modes/friends/filters');
    assert.equal(r.body.activity, 'all'); assert.deepEqual(r.body.activityOptions, ['all'], 'nothing to use before taking part'); pass();
    assert.deepEqual(code(await filters('act', { activity: '7d' })), [400, 'invalid-filter'], 'mutual: not before taking part'); pass();
    assert.deepEqual(code(await filters('act', { activity: '2h' })), [400, 'invalid-filter'], 'unknown values refused'); pass();
    r = await status('act', { showOnline: false, showRecentActivity: true });
    assert.equal(r.body.showRecentActivity, true); assert.equal(r.body.activityFilters, false, 'separate switches'); assert.equal(r.body.band, 'day'); pass();
    assert.deepEqual((await call(tokens.act, '/api/me/modes/friends/filters')).body.activityOptions, ['all'], 'showing recent activity alone: still All'); pass();
    r = await status('act', { showOnline: false, activityFilters: true });
    assert.equal(r.body.showRecentActivity, true, 'null keeps the saved switch'); assert.equal(r.body.activityFilters, true); pass();
    r = await call(tokens.act, '/api/me/modes/friends/filters');
    assert.deepEqual(r.body.activityOptions, ['all', '24h', '3d', '7d', '14d', '30d'], 'online hidden: no Online now'); pass();
    assert.deepEqual(code(await filters('act', { activity: 'online' })), [400, 'invalid-filter'], 'Online now needs the viewer online'); pass();
    r = await filters('act', { activity: '7d' });
    assert.equal(r.status, 200); assert.equal(r.body.activity, '7d'); pass();
    const suite = names.filter(n => n !== 'act').map(n => pid[n]);
    assert.ok(!ids_(await explore('act')).some(p => suite.includes(p)), 'nobody here takes part yet: none of them listed, never padded'); pass();
    await status('acp', { showOnline: false, showRecentActivity: true, activityFilters: true });
    const activeList = ids_(await explore('act'));
    assert.ok(activeList.includes(pid.acp) && activeList.filter(p => suite.includes(p)).length === 1, 'only the person who takes part and shows recent activity'); pass();
    await filters('act', {});
    assert.equal((await call(tokens.act, '/api/me/modes/friends/filters')).body.activity, '7d', 'an older client keeps the saved choice'); pass();
    assert.equal((await call(tokens.act, '/api/me/modes/dating/filters')).body.activity, 'all', 'per mode'); pass();
    r = await call(tokens.act, `/api/profiles/${pid.acp}?mode=friends`);
    assert.equal(r.status, 200); assert.equal(r.body.active, 'day', 'mutual band on the profile'); pass();
    assert.ok(!/activeOn|activeAt|lastSeen/i.test(JSON.stringify(r.body)), 'never a time or day on a profile'); pass();
    r = await call(tokens.gus, `/api/profiles/${pid.acp}?mode=friends`);
    assert.equal(r.status, 200); assert.equal(r.body.active ?? null, null, 'a viewer who hides theirs sees no band'); pass();
    assert.ok(!/activeOn|activeAt|"active"/i.test(JSON.stringify(await explore('act'))), 'cards carry no activity'); pass();
    // Turning recent activity off forgets the day and puts saved day filters back to All.
    r = await status('act', { showOnline: false, showRecentActivity: false });
    assert.equal(r.body.band ?? null, null); pass();
    assert.equal(await sql(`SELECT coalesce(active_on::text, 'none') FROM member_profiles WHERE account_id = '${ids.act}'`), 'none'); pass();
    assert.equal(await sql(`SELECT coalesce(activity, 'null') FROM mode_filters WHERE account_id = '${ids.act}' AND mode_id = 'friends'`), 'null'); pass();
    assert.ok(ids_(await explore('act')).filter(p => suite.includes(p)).length > 1, 'back to everyone'); pass();
    await status('act', { showOnline: false, showRecentActivity: true, activityFilters: true });

    // D472 (#682): Must have and Must not have on profile details. Saved answers count, shown or hidden; unanswered and
    // Prefer not to say never exclude; viewer-only; nothing about answers in any response; order unchanged. Det is the viewer
    // and val tries the refusals (each has its own hourly filter-change limit, #90).
    const detail = (who, id, value, shown = []) => call(tokens[who], `/api/me/profile-attributes/${id}`, { method: 'PUT', body: { value, modes: shown } });
    assert.equal((await detail('ivy', 'smoking', 'often')).status, 200); // saved, shown to nobody
    assert.equal((await detail('hal', 'smoking', 'never', ['friends'])).status, 200);
    assert.equal((await detail('bob', 'smoking', 'prefer-not', ['friends'])).status, 200);
    const unfiltered = ids_(await explore('det'));
    assert.ok([pid.ivy, pid.hal, pid.bob, pid.dex].every(p => unfiltered.includes(p)), 'fixture'); pass();
    r = await filters('det', { details: [{ detail: 'smoking', mode: 'mustNot', options: ['often'] }] });
    assert.equal(r.status, 200); assert.deepEqual(r.body.details, [{ detail: 'smoking', mode: 'mustNot', options: ['often'] }]); pass();
    const eligible = r.body.detailOptions.map(d => d.detail);
    assert.ok(eligible.includes('smoking') && eligible.includes('chat-first'), 'eligible details listed'); pass();
    assert.ok(!['relationship-status', 'relationship-structure', 'height', 'weight', 'ethnicity', 'religion', 'income', 'deal-breakers', 'complexion', 'languages-native'].some(d => eligible.includes(d)),
      'never Dating-only in Friends, relationship style, measures, restricted, text or unfilterable: ' + eligible); pass();
    assert.ok(r.body.detailOptions.every(d => d.options.every(o => o.id !== 'prefer-not')), 'prefer not to say is never a filter option'); pass();
    people = await explore('det');
    let shownIds = ids_(people);
    assert.ok(!shownIds.includes(pid.ivy), 'a hidden answer filters'); pass();
    assert.ok(shownIds.includes(pid.hal) && shownIds.includes(pid.bob) && shownIds.includes(pid.dex), 'other answers, prefer not to say and unanswered are kept'); pass();
    assert.deepEqual(shownIds, unfiltered.filter(p => p !== pid.ivy), 'order unchanged'); pass();
    assert.ok(!/smoking|mustNot|detailFilter/i.test(JSON.stringify(people)), 'no answers or reasons on cards'); pass();
    assert.ok(!/smok/i.test(JSON.stringify((await call(tokens.det, `/api/profiles/${pid.ivy}`)).body ?? {})), 'the hidden answer is never returned'); pass();
    assert.ok(ids_(await explore('ivy')).includes(pid.det), 'viewer-only: ivy still sees det'); pass();
    r = await filters('det', { details: [{ detail: 'smoking', mode: 'must', options: ['never'] }] });
    shownIds = ids_(await explore('det'));
    assert.ok(shownIds.includes(pid.hal) && shownIds.includes(pid.bob) && shownIds.includes(pid.dex) && !shownIds.includes(pid.ivy), 'must have: unanswered still kept'); pass();
    await filters('det', { details: [{ detail: 'smoking', mode: 'mustNot', options: ['often'] }] });
    assert.equal((await call(tokens.ivy, '/api/me/profile-attributes/smoking', { method: 'DELETE' })).status < 300, true);
    assert.ok(ids_(await explore('det')).includes(pid.ivy), 'removing an answer removes its eligibility at once'); pass();
    // An older client (no details field) keeps them; an empty list clears them.
    await filters('det', { minAge: 18 });
    assert.deepEqual((await call(tokens.det, '/api/me/modes/friends/filters')).body.details, [{ detail: 'smoking', mode: 'mustNot', options: ['often'] }]); pass();
    for (const details of [[{ detail: 'relationship-structure', mode: 'must', options: ['open'] }], [{ detail: 'height', mode: 'must', options: ['180'] }],
      [{ detail: 'ethnicity', mode: 'mustNot', options: ['pacific'] }], [{ detail: 'income', mode: 'must', options: ['200k-plus'] }], [{ detail: 'deal-breakers', mode: 'must', options: ['x'] }],
      [{ detail: 'smoking', mode: 'must', options: ['prefer-not'] }], [{ detail: 'smoking', mode: 'must', options: ['never'] }, { detail: 'smoking', mode: 'mustNot', options: ['never'] }],
      [{ detail: 'smoking', mode: 'sometimes', options: ['never'] }], ['smoking', 'vaping', 'alcohol', 'cannabis', 'exercise', 'diet'].map(d => ({ detail: d, mode: 'mustNot', options: ['often'] }))])
    { assert.deepEqual(code(await filters('val', { details })), [400, 'invalid-filter'], JSON.stringify(details)); pass(); }
    assert.deepEqual(code(await filters('val', { details: [{ detail: 'relationship-status', mode: 'must', options: ['single'] }] })), [400, 'invalid-filter'], 'Dating-only detail in Friends'); pass();
    assert.equal((await filters('det', { details: [{ detail: 'relationship-status', mode: 'must', options: ['single'] }] }, 'dating')).status, 200, 'in Dating'); pass();
    await filters('det', { details: [] }); await filters('det', { details: [] }, 'dating');
    assert.deepEqual((await call(tokens.det, '/api/me/modes/friends/filters')).body.details, []); pass();

    // BFF allow-list, then the pages in actual Edge.
    const context = await browser.newContext({ viewport: { width: 390, height: 844 } });
    const page = await context.newPage();
    const signIn = async (p, member) => {
      await p.goto(web + '/account/sign-in?intro=done');
      await p.fill('#username', member.email); await p.fill('#password', member.password);
      await Promise.all([p.waitForURL(web+'/explore'),p.click('#kc-login')]);await p.goto(web+'/account');
    };
    await signIn(page, members.fay);
    const bff = (path, options = {}) => page.request.fetch(web + '/bff/' + path, { ...options, headers: { 'X-Swoovr-Bff': '1', ...(options.headers ?? {}) } });
    assert.equal((await bff('api/profile-options')).status(), 200); pass();
    assert.equal((await bff('api/me/identity')).status(), 200); pass();
    assert.equal((await bff('api/me/modes/friends/filters')).status(), 200); pass();
    await page.goto(web + '/explore');
    await page.waitForSelector('[data-explore-local], [data-explore-refused], .profile-grid, [data-mode]', { timeout: 20000 });
    await page.locator('[data-mode=dating], button:has-text("Dating")').first().click().catch(() => {});
    await page.waitForSelector('[data-explore-local=dating-details-required]', { timeout: 20000 }); pass();
    await page.goto(web + '/me/matching');
    await page.waitForSelector('[data-matching=ready]', { timeout: 20000 });
    // Issue 508: identity is on Your profile, Dating's "show me" stays here. Both save one record, so neither may undo the other.
    assert.equal(await page.locator('#gender, #pronouns, #orientation, [data-show-gender]').count(), 0, 'identity moved off this page');
    await page.waitForSelector('[data-gender-needed] a[href="/me/profile"]'); pass();
    const stale = await context.newPage();
    await stale.goto(web + '/me/profile'); await stale.waitForSelector('[data-profile-identity]');
    await page.check('[data-show-me-option=man]');
    await page.click('[data-identity-form] button[type=submit]');
    await page.waitForSelector('[data-identity-status=saved]'); pass();
    await stale.selectOption('#gender', 'woman'); await stale.selectOption('#pronouns', 'self'); await stale.fill('#pronouns-own', 'fae/faer');
    await stale.selectOption('#orientation', { index: 1 }); await stale.check('[data-show-orientation]'); await stale.uncheck('[data-show-age]');
    await stale.click('[data-identity-form] button[type=submit]'); await stale.waitForSelector('[data-identity-status=saved]');
    assert.equal(await sql(`SELECT array_to_string(dating_show_me, ',') FROM member_identities WHERE account_id = '${ids.fay}'`), 'man', 'a profile save keeps show me'); pass();
    for (const width of [1280, 390]) {
      await stale.setViewportSize({ width, height: 900 });
      assert.ok(await stale.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no sideways scroll ' + width);
      if (output) await stale.screenshot({ path: output + `/508-profile-${width}.png`, fullPage: true });
    }
    await stale.close();
    // This page still holds the identity from before that save.
    await page.click('[data-identity-form] button[type=submit]');
    await page.waitForSelector('[data-gender-needed]', { state: 'detached' });
    assert.equal(await sql(`SELECT pronoun_id || ':' || pronouns || ':' || (orientation_id IS NOT NULL) || ':' || show_orientation || ':' || show_age FROM member_identities WHERE account_id = '${ids.fay}'`),
      'self:fae/faer:true:true:false', 'a show me save keeps the identity'); pass();
    assert.equal(await sql(`SELECT gender_id || ':' || array_to_string(dating_show_me, ',') FROM member_identities WHERE account_id = '${ids.fay}'`), 'woman:man'); pass();
    await page.selectOption('#min-age','25'); await page.selectOption('#max-age','45');
    // Issue 717: the age selects are slim (no taller than 44 px), level with the row's switches.
    assert.ok(await page.$eval('#min-age', e => e.getBoundingClientRect().height) <= 44, 'slim age selects'); pass();
    // D486 (DEFAULT, #718): Photo Verified only sits beside ID Verified only and saves with the other filters.
    assert.equal(await page.locator('[data-filter-form] [data-photo-only]').count(), 1); pass();
    await page.check('[data-filter-form] [data-photo-only]');
    // D536: Hide people I've declined sits under Not for me, off by default, and saves with the other filters.
    assert.equal(await page.locator('[data-filter-form] [data-hide-declined]').count(), 1); pass();
    assert.equal(await page.isChecked('[data-filter-form] [data-hide-declined]'), false); pass();
    await page.check('[data-filter-form] [data-hide-declined]');
    await page.click('[data-filter-form] button[type=submit]');
    await page.waitForSelector('[data-filter-status=saved]'); pass();
    assert.equal(await sql(`SELECT photo_verified_only FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), 't'); pass();
    assert.equal(await sql(`SELECT hide_declined FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), 't'); pass();
    // D526: Available now sits with them and saves the same way.
    assert.equal(await page.locator('[data-filter-form] [data-available-now]').count(), 1); pass();
    await page.check('[data-filter-form] [data-available-now]');
    await Promise.all([page.waitForResponse(res => res.url().includes('/filters') && res.request().method() === 'PUT'), page.click('[data-filter-form] button[type=submit]')]);
    await page.waitForSelector('[data-filter-status=saved]');
    assert.equal(await sql(`SELECT available_now FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), 't'); pass();
    assert.equal(await page.locator('[data-plus-filters]').getAttribute('data-plus-filters'), 'off'); pass();
    if (output) await page.screenshot({ path: output + '/matching-390.png', fullPage: true });
    if (output) {
      // D536: the page layout's switch in dark at 1280 px, then back to the suite's light phone size.
      await page.emulateMedia({ colorScheme: 'dark' }); await page.setViewportSize({ width: 1280, height: 900 });
      await page.locator('[data-filter-form] [data-hide-declined]').scrollIntoViewIfNeeded();
      await page.screenshot({ path: output + '/matching-hide-declined-dark-1280.png' });
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
    }
    assert.equal(await sql(`SELECT min_age || '-' || max_age FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), '25-45'); pass();
    // D472: profile details on the page, folded by category; an option can't be in both; saved with the other filters.
    assert.equal(await page.getAttribute('[data-detail-filter-category=lifestyle]', 'open'), null, 'folded by default'); pass();
    await page.click('[data-detail-filter-category=lifestyle] > summary');
    await page.check('[data-detail-must-not="smoking:often"]');
    assert.equal(await page.isDisabled('[data-detail-must="smoking:often"]'), true, 'never in both'); pass();
    await Promise.all([page.waitForResponse(res => res.url().includes('/filters') && res.request().method() === 'PUT'), page.click('[data-filter-form] button[type=submit]')]);
    await page.waitForSelector('[data-detail-filters="1"]');
    assert.equal(await sql(`SELECT detail_criteria::text FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), '[{"mode": "mustNot", "detail": "smoking", "options": ["often"]}]'); pass();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no sideways scroll at 390 px with details open'); pass();
    if (output) await page.screenshot({ path: output + '/matching-details-390.png', fullPage: true });
    // Explore's Review filters dialog shows a compact summary and the link to this page.
    await page.goto(web + '/explore');
    await page.locator('[data-mode=dating], button:has-text("Dating")').first().click().catch(() => {});
    await page.click('[data-discovery-filters]');
    await page.waitForSelector('[data-filter-layout=dialog]');
    if (await page.getAttribute('[data-filter-layout=dialog]', 'data-filter-form') === 'dating') {
      await page.waitForSelector('[data-detail-filter-summary="1"] [data-detail-filter-line="smoking:mustNot"]');
      assert.match(await page.textContent('[data-detail-filter-line="smoking:mustNot"]'), /Must not have\s+Smoking: Often/); pass();
      assert.equal(await page.locator('[data-filter-layout=dialog] [data-detail-must], [data-filter-layout=dialog] [data-detail-must-not]').count(), 0, 'set on the page, not in the dialog'); pass();
      assert.equal(await page.getAttribute('[data-filter-details]', 'href'), '/me/matching'); pass();
      assert.equal(await page.isChecked('[data-filter-layout=dialog] [data-photo-only]'), true, 'D486: the dialog shows the saved Photo Verified only'); pass();
      assert.equal(await page.isChecked('[data-filter-layout=dialog] [data-available-now]'), true, 'D526: the dialog shows the saved Available now'); pass();
      assert.equal(await page.isChecked('[data-filter-layout=dialog] [data-hide-declined]'), true, 'D536: the dialog shows the saved Hide people I\'ve declined'); pass();
      if (output)
        for (const [theme, width] of [['light', 390], ['dark', 390], ['light', 1280], ['dark', 1280]]) {
          await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
          await page.locator('[data-filter-layout=dialog] [data-hide-declined]').scrollIntoViewIfNeeded();
          await page.screenshot({ path: `${output}/explore-filters-hide-declined-${theme}-${width}.png` });
        }
      await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
      // Turning it off in the dialog and saving is the reset.
      await page.uncheck('[data-filter-layout=dialog] [data-hide-declined]');
      await page.click('[data-filter-layout=dialog] [data-filter-save]');
      await page.waitForSelector('[data-filter-layout=dialog] [data-filter-status=saved]');
      assert.equal(await sql(`SELECT hide_declined FROM mode_filters WHERE account_id = '${ids.fay}' AND mode_id = 'dating'`), 'f'); pass();
      if (output) await page.screenshot({ path: output + '/explore-filters-details-390.png' });
    }
    // D538: the Presets menu in the Explore filters dialog (saving needs Plus or Premium; this member has Premium).
    assert.equal(await page.locator('[data-filter-presets] [data-presets-toggle]').count(), 1); pass();
    await page.click('[data-presets-toggle]');
    await page.waitForSelector('[data-preset-plus]'); pass(); // Free: saving is part of Plus and Premium
    assert.match(await page.textContent('[data-preset-plus]'), /Plus and Premium/); pass();
    const fayGrant = await call(root, `/api/admin/accounts/${ids.fay}/entitlements`, { method: 'POST', body: { tier: 'premium', endsAt: new Date(Date.now() + 7 * 86400000).toISOString(), reason: 'Fictional tester' } });
    assert.equal(fayGrant.status, 201);
    await page.reload();
    await page.locator('[data-mode=dating], button:has-text("Dating")').first().click().catch(() => {});
    await page.click('[data-discovery-filters]');
    await page.waitForSelector('[data-filter-layout=dialog]');
    const presetMode = await page.getAttribute('[data-filter-layout=dialog]', 'data-filter-form');
    await page.click('[data-presets-toggle]');
    await page.fill('[data-preset-name]', 'Photo Verified nearby');
    await page.click('[data-preset-save]');
    await page.waitForSelector('[data-preset-status=saved]');
    await page.waitForSelector('[data-preset="Photo Verified nearby"]'); pass();
    assert.equal(await sql(`SELECT count(*) FROM filter_presets WHERE account_id = '${ids.fay}' AND mode_id = '${presetMode}'`), '1'); pass();
    // Merge chain (3 December 2026): a preset keeps every filter, including Available now (D526, on) and Hide people I've declined (D536, off).
    assert.equal(await sql(`SELECT (snapshot->>'availableNow') || ',' || (snapshot->>'hideDeclined') FROM filter_presets WHERE account_id = '${ids.fay}' AND mode_id = '${presetMode}'`), 'true,false'); pass();
    // Change the form, then apply the preset: the form takes the preset's values as unsaved changes.
    const photoOnly = await page.isChecked('[data-filter-layout=dialog] [data-photo-only]');
    await page.setChecked('[data-filter-layout=dialog] [data-photo-only]', !photoOnly);
    await page.click('[data-preset="Photo Verified nearby"] [data-preset-apply]');
    await page.waitForSelector('[data-preset-status=applied]');
    assert.equal(await page.isChecked('[data-filter-layout=dialog] [data-photo-only]'), photoOnly, 'the preset filled the form'); pass();
    await page.waitForSelector('[data-filter-status=preset]'); pass();
    // PR 880 review: while an apply is in flight, Save and Reset wait, so a save can't race it; the apply then lands.
    let releaseApply; const applyHeld = new Promise(resolve => releaseApply = resolve);
    await page.route('**/filter-presets/*/apply', async route => { await applyHeld; await route.continue(); });
    await page.setChecked('[data-filter-layout=dialog] [data-photo-only]', !photoOnly);
    await page.click('[data-presets-toggle]');
    await page.click('[data-preset="Photo Verified nearby"] [data-preset-apply]');
    await page.waitForFunction(() => document.querySelector('[data-filter-layout=dialog] [data-filter-save]')?.disabled === true);
    assert.equal(await page.isDisabled('[data-filter-layout=dialog] [data-filter-reset]'), true, 'Reset waits too'); pass();
    releaseApply();
    await page.waitForFunction(() => document.querySelector('[data-filter-layout=dialog] [data-filter-save]')?.disabled === false);
    await page.unroute('**/filter-presets/*/apply');
    assert.equal(await page.isChecked('[data-filter-layout=dialog] [data-photo-only]'), photoOnly, 'the held apply landed'); pass();
    await page.waitForSelector('[data-preset-status=applied]'); pass();
    // Rename inline.
    await page.click('[data-presets-toggle]');
    await page.click('[data-preset="Photo Verified nearby"] [data-preset-rename]');
    await page.fill('[data-preset-rename-input]', 'Verified and close');
    await page.click('[data-preset-rename-form] button[type=submit]');
    await page.waitForSelector('[data-preset="Verified and close"]'); pass();
    for (const theme of ['light', 'dark']) for (const width of [1280, 390]) {
      await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width, height: 900 });
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `no sideways scroll ${theme} ${width}`); pass();
      if (output) await page.screenshot({ path: output + `/837-presets-${theme}-${width}.png` });
    }
    await page.emulateMedia({ colorScheme: 'light' }); await page.setViewportSize({ width: 390, height: 844 });
    // Delete with a confirmation.
    await page.click('[data-preset="Verified and close"] [data-preset-delete]');
    await page.click('[data-preset-delete-confirm]');
    await page.waitForSelector('[data-filter-presets][data-preset-count="0"]'); pass();
    await call(root, `/api/admin/entitlements/${fayGrant.body.id}/revoke`, { method: 'POST' });
    // Issue 830 (D544) in Edge: the three switches on Your profile, the band on a profile, and the Activity filter.
    const activityPage = await context.newPage();
    await context.clearCookies();
    await signIn(activityPage, members.act);
    await activityPage.goto(web + '/me/profile');
    await activityPage.waitForSelector('[data-show-recent-activity]', { timeout: 20000 });
    assert.equal(await activityPage.isChecked('[data-show-recent-activity]'), true); assert.equal(await activityPage.isChecked('[data-activity-filters]'), true); pass();
    assert.equal(await activityPage.getAttribute('[data-own-activity-band]', 'data-own-activity-band'), 'day'); pass();
    for (const theme of ['light', 'dark']) for (const width of [1440, 390]) {
      await activityPage.emulateMedia({ colorScheme: theme }); await activityPage.setViewportSize({ width, height: 900 });
      await activityPage.locator('[data-activity-filters]').scrollIntoViewIfNeeded();
      assert.ok(await activityPage.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `profile no sideways scroll ${theme} ${width}`); pass();
      if (output) await activityPage.screenshot({ path: output + `/830-settings-${theme}-${width}.png` });
    }
    // Nothing between requests may keep a filtered list or a band (the API and the BFF both say no-store).
    for (const path of ['api/explore?mode=friends', `api/profiles/${pid.acp}?mode=friends`])
      assert.match((await activityPage.request.fetch(web + '/bff/' + path, { headers: { 'X-Swoovr-Bff': '1' } })).headers()['cache-control'] ?? '', /no-store/, path), pass();
    await activityPage.goto(`${web}/people/${pid.acp}?mode=friends`);
    await activityPage.waitForSelector('[data-person=ready]', { timeout: 20000 });
    assert.equal(await activityPage.getAttribute('[data-person-active]', 'data-person-active'), 'day'); pass();
    assert.match(await activityPage.textContent('[data-person-active]'), /^Active in the last day$/); pass();
    for (const theme of ['light', 'dark']) for (const width of [1440, 390]) {
      await activityPage.emulateMedia({ colorScheme: theme }); await activityPage.setViewportSize({ width, height: 900 });
      if (output) await activityPage.screenshot({ path: output + `/830-profile-${theme}-${width}.png` });
    }
    await activityPage.goto(web + '/me/matching');
    await activityPage.waitForSelector('[data-matching=ready]', { timeout: 20000 });
    await activityPage.locator('[data-mode=friends], button:has-text("Friends")').first().click().catch(() => {});
    await activityPage.waitForSelector('[data-filter-form] [data-activity-select]', { timeout: 20000 });
    assert.equal(await activityPage.isDisabled('[data-filter-form] [data-activity-option=online]'), true, 'Online now off while hidden'); pass();
    assert.equal(await activityPage.isDisabled('[data-filter-form] [data-activity-option="7d"]'), false); pass();
    await activityPage.selectOption('[data-filter-form] [data-activity-select]', '3d');
    await Promise.all([activityPage.waitForResponse(res => res.url().includes('/filters') && res.request().method() === 'PUT'), activityPage.click('[data-filter-form] button[type=submit]')]);
    await activityPage.waitForSelector('[data-filter-status=saved]');
    const activityMode = await activityPage.getAttribute('[data-filter-form]', 'data-filter-form');
    assert.equal(await sql(`SELECT activity FROM mode_filters WHERE account_id = '${ids.act}' AND mode_id = '${activityMode}'`), '3d'); pass();
    for (const theme of ['light', 'dark']) for (const width of [1440, 390]) {
      await activityPage.emulateMedia({ colorScheme: theme }); await activityPage.setViewportSize({ width, height: 900 });
      await activityPage.locator('[data-filter-form] [data-activity-select]').scrollIntoViewIfNeeded();
      assert.ok(await activityPage.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `filters no sideways scroll ${theme} ${width}`); pass();
      if (output) await activityPage.screenshot({ path: output + `/830-filter-${theme}-${width}.png` });
    }
    await activityPage.close();
    await context.close();
    console.log(`PASS: matching acceptance, ${passed} checks (option lists as data, date of birth required and never shown, no age-only entry, out of discovery without one, age and gender hidden on cards but still filtered, date of birth locked after verification, Dating needs gender and show me, show me reciprocal in Explore/profiles/requests, identity validation, orientation never decides and never audited, required chips any/all narrow only the viewer, ID Verified only, Photo Verified only (D486: current badges only, older clients keep it, page and dialog), excluded chips both ways in Explore/profiles/requests, filter validation, Plus distance and compatibility only on Plus and ignored after revocation, visitor visibility, Available now (D526: this mode only, gone at its end, older clients keep it, page and dialog), Hide people I've declined (D536: viewer's own declines only, per mode, withdrawn kept, order unchanged, older clients keep it, page and dialog), detail filters (D472: hidden answers count, unanswered and prefer-not kept, viewer-only, order unchanged, removal at once, ineligible refused, older clients keep them), BFF allow-list, web Dating notice, identity/filter forms and the detail filters page and dialog summary in Edge, activity filters (D544: opt-in, separate switches, mutual use, empty never padded, per mode, older clients keep it, band on profiles only, off resets; settings, band and filter in Edge), filter presets (D538: Plus or Premium to save, per mode and member, unique names, revisions, applied under today's plan with notices, never saved by applying, Available now and Hide people I've declined kept in a preset; the Presets menu saved, applied, renamed and deleted in the Explore dialog, light and dark, 1280 and 390 px)).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
