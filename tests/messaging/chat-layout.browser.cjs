// Issues 713 and 714: an open conversation fits the screen. The top bar, chat header, thread, composer and site footer are
// all on screen at desktop and phone widths; only the thread scrolls, and focusing the composer never scrolls the page. A
// message's ⋯ menu opened on the last message scrolls into view inside the thread. Owned local stack; every person is
// fictional. SWOOVR_CHAT_LAYOUT_LABEL names the screenshots (e.g. "before" for a baseline run); checks are collected and
// reported together so a baseline run still saves every screenshot.
const assert = require('node:assert/strict');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { web, createMember, memberToken, cli, call, matchReady } = require('../auth/local-tokens.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const label = process.env.SWOOVR_CHAT_LAYOUT_LABEL || 'after';
const ADELAIDE = 2078025;

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const failures = []; let passed = 0;
  const check = (ok, name) => { if (ok) passed++; else failures.push(name); };
  try {
    const names = ['me', 'ada'];
    const members = Object.fromEntries(await Promise.all(names.map(async n => [n, await createMember('chl-' + n)])));
    await cli('beta', 'add', ...Object.values(members).map(m => m.email));
    const tokens = {}, pid = {};
    for (const n of names) {
      tokens[n] = await memberToken(browser, members[n]);
      const saved = await call(tokens[n], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional CHL ' + n, homeCityId: ADELAIDE } });
      assert.equal(saved.status, 200, n);
      pid[n] = saved.body.publicId;
      await call(tokens[n], '/api/me/modes/friends', { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[n]);
    }
    const ask = await call(tokens.ada, '/api/requests', { method: 'POST', body: { to: pid.me, mode: 'friends' } });
    assert.equal(ask.status, 201);
    assert.equal((await call(tokens.me, `/api/requests/${ask.body.id}/accept`, { method: 'POST' })).status, 200);
    const chat = (await call(tokens.ada, '/api/conversations', { method: 'POST', body: { to: pid.me, mode: 'friends' } })).body.id;
    // A reply every few messages keeps Ada under any unanswered-message limit (issue 300); Ada's message is the newest.
    for (let i = 1; i <= 30; i++) {
      if (i % 3 === 0) assert.equal((await call(tokens.me, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: `Fictional reply ${i}` } })).status, 201);
      assert.equal((await call(tokens.ada, `/api/conversations/${chat}/messages`, { method: 'POST', body: { text: `Fictional message ${i}` } })).status, 201);
    }

    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    await page.goto(web + '/account/sign-in?intro=done');
    await page.fill('#username', members.me.email); await page.fill('#password', members.me.password);
    await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);

    const measure = () => page.evaluate(() => {
      const rect = s => document.querySelector(s)?.getBoundingClientRect();
      const page = document.scrollingElement, thread = document.querySelector('[data-chat-scroll]');
      const header = rect('.app-header'), head = rect('.chat-head'), composer = rect('[data-composer]'), footer = rect('.app-footer'), box = rect('[data-chat-scroll]');
      const tabs = getComputedStyle(document.querySelector('.tab-bar')).position === 'fixed' ? rect('.tab-bar') : null;
      const bottom = tabs ? tabs.top : innerHeight;
      return { pageTop: page.scrollTop, pageFits: page.scrollHeight <= innerHeight + 1, headerTop: header.top, headBelowHeader: head.top >= header.bottom - 1,
        composerOnScreen: composer.top >= box.bottom - 1 && composer.bottom <= footer.top + 1, footerOnScreen: footer.bottom <= bottom + 1 && footer.top >= 0,
        threadScrolls: thread.scrollHeight > thread.clientHeight, threadHeight: Math.round(box.height), sideways: page.scrollWidth > innerWidth };
    });
    const menuInView = () => page.evaluate(() => {
      const menu = document.querySelector('[data-message-menu-open]')?.getBoundingClientRect(), box = document.querySelector('[data-chat-scroll]').getBoundingClientRect();
      return !!menu && menu.top >= box.top - 1 && menu.bottom <= box.bottom + 1;
    });
    const shot = name => output ? page.screenshot({ path: `${output}/chat-layout-${label}-${name}.png` }) : null;

    for (const [width, height] of [[1440, 900], [390, 844]]) {
      await page.setViewportSize({ width, height });
      await page.goto(web + `/chats/${chat}`);
      await page.waitForSelector('[data-conversation=ready] [data-message]');
      await page.waitForTimeout(400);
      let m = await measure();
      console.log(`${label} ${width} open: ${JSON.stringify(m)}`);
      check(m.pageTop === 0 && m.pageFits, `${width}: the page itself doesn't scroll`);
      check(m.headerTop === 0 && m.headBelowHeader, `${width}: top bar and chat header on screen`);
      check(m.composerOnScreen && m.footerOnScreen, `${width}: composer and footer on screen`);
      check(m.threadScrolls && !m.sideways, `${width}: only the thread scrolls`);
      await shot(`${width}-open`);

      // Issue 713: focusing the composer and typing keeps the page where it is.
      await page.click('[data-message-input]');
      await page.keyboard.type('Fictional draft');
      await page.waitForTimeout(300);
      m = await measure();
      console.log(`${label} ${width} focus: ${JSON.stringify(m)}`);
      check(m.pageTop === 0 && m.headerTop === 0 && m.headBelowHeader, `${width}: focusing the composer doesn't scroll the page`);
      check(m.composerOnScreen && m.footerOnScreen, `${width}: composer and footer still on screen after focus`);
      await shot(`${width}-focus`);

      // Issue 714: the ⋯ menu on the newest message (from Ada) comes into view inside the thread.
      await page.evaluate(() => { const s = document.querySelector('[data-chat-scroll]'); s.scrollTop = s.scrollHeight; });
      const last = page.locator('[data-message]').last();
      await last.locator('[data-message-menu]').click();
      await page.waitForSelector('[data-message-menu-open]');
      await page.waitForTimeout(300);
      check(await menuInView(), `${width}: the open message menu is in view`);
      m = await measure();
      check(m.pageTop === 0, `${width}: opening the menu doesn't scroll the page`);
      await shot(`${width}-menu`);
      await page.keyboard.press('Escape');
    }
    // PR 727 review: a short screen (a small phone with its keyboard open) keeps the composer fully visible and reachable:
    // the footer, tab bar and header extras step aside, and when even that doesn't fit, the page scrolls to the composer.
    const reachable = () => page.evaluate(() => {
      const input = document.querySelector('[data-message-input]'), at = input.getBoundingClientRect();
      const hit = document.elementFromPoint(at.left + at.width / 2, at.top + at.height / 2);
      const height = window.visualViewport ? window.visualViewport.height : innerHeight;
      return { top: Math.round(at.top), bottom: Math.round(at.bottom), height: Math.round(height), visible: at.top >= 0 && at.bottom <= height + 1, onTop: hit === input,
        mode: ['chat-short', 'chat-overflow'].filter(c => document.documentElement.classList.contains(c)).join(' ') || 'normal' };
    });
    for (const [width, height, mode] of [[390, 420, 'chat-short'], [320, 360, 'chat-short'], [320, 220, 'chat-short chat-overflow']]) {
      await page.setViewportSize({ width, height });
      await page.goto(web + `/chats/${chat}`);
      await page.waitForSelector('[data-conversation=ready] [data-message]');
      await page.waitForTimeout(400);
      await page.click('[data-message-input]');
      await page.keyboard.type('Fictional short');
      await page.waitForTimeout(300);
      const r = await reachable();
      console.log(`${label} ${width}x${height} focus: ${JSON.stringify(r)}`);
      check(r.visible && r.onTop, `${width}x${height}: the composer is fully visible and nothing covers it`);
      check(r.mode === mode, `${width}x${height}: ${mode} layout (got ${r.mode})`);
      if (mode === 'chat-short') {
        const m = await measure();
        check(m.pageTop === 0 && m.headBelowHeader && m.threadScrolls, `${width}x${height}: still only the thread scrolls`);
      }
      await shot(`${width}x${height}-focus`);
      // PR 727 review: every action in the + menu and the chat's ⋯ menu can be scrolled into view and clicked (trial click:
      // Playwright's visible, stable and receives-events checks, without opening a picker or dialog).
      for (const [open, items, name] of [['[data-attach]', '[data-attach-menu-open] .chat-menu-item', 'attach'], ['[data-chat-menu]', '[data-chat-menu-open] .chat-menu-item', 'chat']]) {
        await page.click(open);
        await page.waitForSelector(items);
        const count = await page.locator(items).count();
        let ok = 0;
        for (let i = 0; i < count; i++) {
          const item = page.locator(items).nth(i);
          await item.scrollIntoViewIfNeeded();
          const inView = await item.evaluate(el => {
            const at = el.getBoundingClientRect(), bar = document.querySelector('.app-header').getBoundingClientRect();
            const height = window.visualViewport ? window.visualViewport.height : innerHeight;
            const hit = document.elementFromPoint(at.left + at.width / 2, at.top + at.height / 2);
            return at.top >= bar.bottom - 1 && at.bottom <= height + 1 && !!hit && el.contains(hit);
          });
          try { await item.click({ trial: true, timeout: 3000 }); if (inView) ok++; } catch { }
        }
        if (mode === 'chat-short') check(ok === count && count > 0, `${width}x${height}: all ${count} ${name} menu actions reachable and clickable (got ${ok})`);
        if (name === 'attach' && mode === 'chat-short') await shot(`${width}x${height}-attach`);
        await page.keyboard.press('Escape');
      }
    }
    await context.close();
    if (failures.length) throw Error(`${label}: ${failures.length} check(s) failed: ${failures.join('; ')}`);
    console.log(`PASS: chat layout (issues 713, 714), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
