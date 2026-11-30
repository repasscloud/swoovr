// D490 (DEFAULT, issues 716 and 720): the Me / settings side nav stays on screen while a long page scrolls, scrolls on
// its own in a short window, Notices and reports has it too, and the bare section addresses open their root page.
// Owned stack; every person is fictional.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, call, matchReady } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  try {
    const member = await createMember('nav-me');
    await cli('beta', 'add', member.email);
    const token = await memberToken(browser, member);
    assert.equal((await call(token, '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional Nav Member', homeCityId: 2078025 } })).status, 200);
    await matchReady(token);

    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', member.email); await page.fill('#password', member.password);
    await Promise.all([page.waitForURL(url => !url.pathname.startsWith('/account/sign-in')), page.click('#kc-login')]);

    // Issue 716: scrolled to the bottom of a long page, the whole nav is still in view below the top bar.
    for (const route of ['/me/profile', '/account']) {
      await page.goto(web + route);
      await page.waitForSelector('[data-settings-menu]');
      await page.waitForTimeout(1500);
      const tall = await page.evaluate(() => document.documentElement.scrollHeight);
      assert.ok(tall > 1400, `${route} is a long page (${tall}px)`); pass();
      await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
      await page.waitForTimeout(300);
      const nav = await page.locator('[data-settings-menu]').evaluate(n => { const r = n.getBoundingClientRect(), h = document.querySelector('.app-header').getBoundingClientRect(); return { top: r.top, bottom: r.bottom, header: h.bottom, view: innerHeight }; });
      assert.ok(nav.top >= nav.header && nav.bottom <= nav.view, `${route}: nav in view after scrolling ${JSON.stringify(nav)}`); pass();
      if (output) await page.screenshot({ path: `${output}/settings-nav-scrolled${route.replaceAll('/', '-')}-1440.png` });
    }

    // A short window: the nav scrolls inside itself instead of running off the screen.
    await page.setViewportSize({ width: 1440, height: 520 });
    await page.goto(web + '/me/profile');
    await page.waitForSelector('[data-settings-menu]');
    const short = await page.locator('[data-settings-menu]').evaluate(n => ({ bottom: n.getBoundingClientRect().bottom, view: innerHeight, scrolls: n.scrollHeight > n.clientHeight, overflow: getComputedStyle(n).overflowY }));
    assert.ok(short.bottom <= short.view && short.scrolls && short.overflow === 'auto', `short window: ${JSON.stringify(short)}`); pass();
    await page.locator('[data-settings-link=account]').scrollIntoViewIfNeeded();
    assert.ok(await page.locator('[data-settings-link=account]').isVisible(), 'last entry reachable'); pass();
    await page.setViewportSize({ width: 1440, height: 900 });

    // Issue 720: Notices and reports sits in the shell, with Account standing highlighted.
    await page.goto(web + '/me/notices');
    await page.waitForSelector('[data-settings-shell=standing] [data-settings-menu]');
    assert.equal(await page.locator('[data-settings-link=standing]').getAttribute('aria-current'), 'page'); pass();
    await page.waitForTimeout(1500);
    if (output) await page.screenshot({ path: `${output}/settings-nav-notices-1440.png` });

    // The bare section addresses open their roots; the Me tab opens /me/profile from a sub-page.
    for (const [from, to] of [['/me', '/me/profile'], ['/settings', '/settings/appearance'], ['/support', '/me/support']]) {
      await page.goto(web + from);
      assert.equal(new URL(page.url()).pathname, to, from); pass();
    }
    await page.goto(web + '/me/standing/history');
    await page.waitForSelector('[data-settings-menu]');
    await Promise.all([page.waitForURL(url => url.pathname === '/me/profile'), page.locator('.tab-bar a[href="/me/profile"]').click()]);
    pass();
    await context.close();
    console.log(`PASS settings nav (${passed} checks)`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
