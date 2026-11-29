// Issue 574 (D447): buttons are as wide as their label on every member page, in rows with space between them. Fails when a
// visible button on a member page is wider than 320 px on desktop, or when two buttons in a row touch. Menus, pickers and
// the photo viewer's action list are rows of a list, not buttons in this sense, and are left out. Fictional member only.
// Issue 641: on desktop I'm meeting someone uses the settings width with cards side by side, not one narrow column.
// Issue 642: Account standing's Need help? box is three compact link rows, not stacked buttons.
// Issues 669 and 670: with a fictional warning on the member, /me/notices puts Appeal in the notice's head row, opens the
// appeal form in a dialog (Escape closes it and focus returns to Appeal), and its support links are pill buttons.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, rootAdminToken, cli, call, sql, claims, matchReady } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const routes = ['/explore', '/connections', '/chats', '/me/profile', '/me/photos', '/me/matching', '/me/meetups', '/me/verification', '/me/safety', '/me/meeting-safety',
  '/me/standing', '/me/notifications', '/settings/appearance', '/me/support', '/account/membership', '/account', '/account/data', '/me/notices'];
const SELECTOR = '.button, .primary-button, .primary-link, .quiet-button';
const EXEMPT = '.ph-viewer-actions, .chat-menu, .safety-menu-list, .city-results, [role=menu], [popover], .settings-nav, .home-actions, .tab-bar';

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const member = await createMember('btnw');
    await cli('beta', 'add', member.email);
    const token = await memberToken(browser, member);
    assert.equal((await call(token, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Wren', homeCityId: 2078025 } })).status, 200);
    for (const mode of ['dating', 'friends']) await call(token, `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
    await matchReady(token);
    const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
    await page.goto(web + '/account/sign-in?intro=done'); await page.fill('#username', member.email); await page.fill('#password', member.password);
    await Promise.all([page.waitForURL(u => !u.href.includes('/realms/')), page.click('#kc-login')]);
    const problems = [];
    const scan = async (route, width) => {
      const found = await page.evaluate(([selector, exempt, wide]) => {
        const shown = [...document.querySelectorAll(selector)].filter(b => !b.closest(exempt) && b.offsetParent !== null && b.getBoundingClientRect().width > 0);
        const out = [];
        for (const b of shown) {
          const r = b.getBoundingClientRect(), label = (b.innerText || b.getAttribute('aria-label') || '').trim().replace(/\s+/g, ' ').slice(0, 40);
          if (wide && r.width > 320) out.push(`${Math.round(r.width)}px "${label}"`);
          for (const o of shown) {
            if (o === b) continue; const q = o.getBoundingClientRect();
            const sameRow = Math.abs(q.top - r.top) < 4, gap = q.left - r.right;
            if (sameRow && gap >= 0 && gap < 6) out.push(`touching "${label}" | "${(o.innerText || '').trim().slice(0, 30)}"`);
          }
        }
        return out;
      }, [SELECTOR, EXEMPT, width >= 1000]);
      if (found.length) problems.push(`${route} @${width}: ${found.join('; ')}`); else pass();
    };
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: 900 });
      for (const route of routes) {
        await page.goto(web + route); await page.waitForLoadState('networkidle'); await page.waitForTimeout(400);
        await scan(route, width);
        if (output) await page.screenshot({ path: `${output}/buttons${route.replaceAll('/', '-')}-${width}.png`, fullPage: true });
      }
    }
    // Issues 669 and 670: a fictional warning gives /me/notices a notice that can be appealed.
    const root = await rootAdminToken(browser);
    const accountId = await sql(`SELECT id FROM accounts WHERE subject='${claims(token).sub}'`);
    assert.equal((await call(root, `/api/admin/accounts/${accountId}/sanctions`, { method: 'POST', body: { action: 'warn', reason: 'Fictional warning for the notices layout check' } })).status, 200); pass();
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(web + '/me/notices'); await page.waitForSelector('[data-notice-kind=warning] [data-appeal-open]');
      const notice = page.locator('[data-notice-kind=warning]').first(), open = notice.locator('[data-appeal-open]');
      const layout = await notice.evaluate(n => {
        const head = n.querySelector('.notice-head'), button = n.querySelector('[data-appeal-open]'), reason = n.querySelector('.notice-reason');
        return { inHead: !!head && head.contains(button), above: button.getBoundingClientRect().bottom <= reason.getBoundingClientRect().top + 1 };
      });
      assert.ok(layout.inHead && layout.above, `Appeal sits in the notice head above the reason @${width}`); pass();
      const support = await page.locator('[data-report-support]').evaluate(s => ({
        links: [...s.querySelectorAll('a')].map(a => a.classList.contains('button')),
        notes: [...s.querySelectorAll('.report-support-note p')].map(p => p.innerText.trim())
      }));
      assert.ok(support.links.length >= 4 && support.links.every(Boolean), `support links are buttons @${width}`); pass();
      assert.deepEqual(support.notes, ['Support requests are prioritised by urgency.', 'No fixed response or resolution time is promised.'], 'two sentences, two lines'); pass();
      await scan('/me/notices (warning)', width);
      if (output) await page.screenshot({ path: `${output}/notices-warning-${width}.png`, fullPage: true });
      await open.click();
      const dialog = page.locator('[data-member-dialog=appeal]');
      await dialog.waitFor();
      assert.ok(await dialog.locator('[role=dialog] textarea').isVisible(), 'appeal form opens in a dialog'); pass();
      await page.waitForFunction(() => document.activeElement?.id === 'appeal-dialog-heading'); pass();
      await scan('/me/notices (appeal dialog)', width);
      const fields = await dialog.evaluate(d => { const t = d.querySelector('.field').getBoundingClientRect(), a = d.querySelector('.dialog-actions').getBoundingClientRect(); return a.top - t.bottom; });
      assert.ok(fields >= 8, `the field and actions don't touch @${width} (${fields}px)`); pass();
      if (output) await page.screenshot({ path: `${output}/notices-appeal-dialog-${width}.png` });
      await page.keyboard.press('Escape');
      await dialog.waitFor({ state: 'detached' }); pass();
      await page.waitForFunction(() => document.activeElement?.hasAttribute('data-appeal-open')); pass();
      if (output) await page.locator('[data-report-support]').screenshot({ path: `${output}/notices-support-${width}.png` });
    }
    await page.locator('[data-appeal-open]').first().click();
    await page.fill('[data-member-dialog=appeal] textarea', 'Fictional appeal text');
    await page.click('[data-appeal-send]');
    await page.waitForSelector('[data-notices-status=appealed]');
    await page.waitForSelector('[data-notice-kind=warning] [data-appeal-status=pending]'); pass();
    assert.equal(await page.locator('[data-member-dialog=appeal]').count(), 0, 'the dialog closes after sending'); pass();
    if (output) await page.screenshot({ path: `${output}/notices-appealed-390.png`, fullPage: true });
    assert.deepEqual(problems, [], 'natural-width buttons with space between them:\n' + problems.join('\n'));
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(web + '/me/meeting-safety'); await page.locator('[data-meeting-plan-form]').waitFor();
    const meeting = await page.evaluate(() => {
      const cards = [...document.querySelectorAll('.settings-main .me-card')].map(c => c.getBoundingClientRect()).filter(r => r.width > 0);
      const main = document.querySelector('.settings-main .me-page').getBoundingClientRect();
      const sideBySide = cards.some(a => cards.some(b => b !== a && Math.abs(a.top - b.top) < 4 && b.left >= a.right));
      return { main: main.width, cards: cards.length, sideBySide, nav: document.querySelector('[data-settings-link=privacy][aria-current=page]') !== null };
    });
    assert.ok(meeting.main > 700, `meeting safety content is ${Math.round(meeting.main)}px wide at 1440`); pass();
    assert.ok(meeting.sideBySide, 'meeting safety has at least two cards side by side at 1440'); pass();
    assert.ok(meeting.nav, 'meeting safety highlights Privacy & safety in the settings menu'); pass();
    if (output) await page.screenshot({ path: `${output}/meeting-safety-1440.png`, fullPage: true });
    await page.goto(web + '/me/standing'); await page.locator('[data-standing-support]').waitFor();
    const help = await page.evaluate(() => [...document.querySelectorAll('[data-standing-support] .me-help-links a')].map(a => {
      const r = a.getBoundingClientRect(); return { cls: a.className, w: r.width, h: r.height, icons: a.querySelectorAll('svg').length };
    }));
    assert.equal(help.length, 3, 'three Need help? rows'); pass();
    for (const row of help) { assert.ok(!/\bbutton\b/.test(row.cls) && row.h < 96 && row.w < 600 && row.icons === 2, `compact help row, not a button: ${JSON.stringify(row)}`); pass(); }
    if (output) {
      await page.screenshot({ path: `${output}/standing-1440.png`, fullPage: true });
      await page.goto(web + '/me/verification'); await page.waitForLoadState('networkidle'); await page.waitForTimeout(400);
      await page.screenshot({ path: `${output}/verification-1440.png`, fullPage: true });
      // Evidence only: a pending contact and an open session show the session card and contact rows in the new layout.
      // The contact is marked confirmed directly in the disposable database; no consent page or delivery is exercised here.
      const added = await call(token, '/api/me/meeting-safety/contacts', { method: 'POST', body: { displayName: 'Fictional Contact', channel: 'email', destination: 'fictional.contact@example.test', preferredFirstName: 'Wren' } });
      if (added.body?.id) {
        await sql(`UPDATE trusted_contacts SET consent='Confirmed', confirmed_at=now(), consent_responded_at=now() WHERE id='${added.body.id}'`);
        const at = Date.now();
        const started = await call(token, '/api/me/meeting-safety/sessions', { method: 'POST', body: { preferredFirstName: 'Wren', startsAt: new Date(at + 600000).toISOString(), finalCheckInAt: new Date(at + 7200000).toISOString(), timeZoneId: 'UTC', venueOrArea: 'Fictional cafe', sharePlace: false, memberNote: null, contacts: [added.body.id] } });
        console.log(`evidence: contact ${added.status}, session ${started.status}`);
      }
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 900 }); await page.goto(web + '/me/meeting-safety'); await page.locator('[data-meeting-plan-form]').waitFor(); await page.waitForTimeout(400);
        await page.screenshot({ path: `${output}/meeting-safety-session-${width}.png`, fullPage: true });
      }
    }
    console.log(`PASS: natural-width buttons (issue 574) and the notices layout (issues 669, 670), ${passed} checks at 1280 and 390, meeting safety layout at 1440 (issue 641), Need help? rows (issue 642).`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
