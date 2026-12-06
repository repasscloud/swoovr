// Issue 771 (stage 1, epic 762): end-to-end acceptance for official bot chats on the member web, in all four modes.
// - D483/D494: an Admin creates a bot profile without sign-in (POST /api/admin/bots) with a welcome; a member's request from
//   the bot's profile is accepted at once.
// - D508 (issue 766): the welcome is followed by the mode's main-menu card, exactly once (still once after a reload); a bot
//   with a blank welcome sends nothing at accept and answers a first "hi" with the menu lead and the menu.
// - D507 (issue 765): cards are a fieldset whose legend is the prompt; options are buttons (or links to Swoovr routes); the
//   member's choice is their own message; an answered or replaced card is disabled with the choice marked; a choice on a
//   superseded card is refused (409 bot-card-stale) and the page says so in neutral words.
// - D506/D508 (issues 764, 766): typed text picks a numbered option, a topic keyword opens that topic, anything else gets the
//   fallback card; a photo or place gets the can't-read line.
// - D510 (issue 768): handoff options show only while Bots:Handoff:Enabled is on. The owned runner switches it on for this
//   suite (as locally and in UAT, D321); SWOOVR_OWNED_BOT_HANDOFF=0 runs it off. The suite reads the setting from its
//   environment and asserts per configuration: on, the fallback adds "Ask the Swoovr team" and Dating walks the handoff
//   (the offer says what is shared; No thanks shares nothing; Yes creates one handoff and the waiting card; more unknown
//   text gets one line and the waiting card stays the open one, D541; Close request; one left pending). Staff replies are in admin-bot-handoff. Insights
//   (issue 769) extend this suite later.
// - D527 (issue 860): with Bots:Handoff:Conversation:Enabled on as well (the runner's default; SWOOVR_OWNED_BOT_HANDOFF_CONVERSATION=0
//   turns it off), the offer first says that what the member types while the request is open goes to the team too; the waiting
//   card offers only Close request; a follow-up joins the request with no bot reply and no new card; typing "close request"
//   closes it.
// - D556 (issue 893): with Bots:Handoff:Photos:Enabled on too (the runner's default; SWOOVR_OWNED_BOT_HANDOFF_PHOTOS=0 turns it
//   off), that line says photos go too; a photo sent while the request is open joins it (bot quiet), shows the sender its state
//   only (no image link), and never appears on the photo review queue.
// - Layout and accessibility: the card wraps at 390 px with no sideways scroll; focus is never lost after a choice.
// Expected copy comes from the seeds (src/Swoovr.Api/Bots/Seed/<mode>.json) and the C# constants, never retyped here.
// Every person and bot is fictional; nothing here says "AI" (D503).
const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path');
const { chromium } = require(process.env.SWOOVR_PLAYWRIGHT_PATH || 'playwright');
const { api, web, createMember, memberToken, elevatedRootToken, cli, call, sql, matchReady } = require('../auth/local-tokens.cjs');
const { synthetic, upload } = require('../media/synthetic-images.cjs');
const audit = require('../accessibility/audit.cjs');
const output = process.env.SWOOVR_SCREENSHOTS;
const ADELAIDE = 2078025;
const MODES = ['dating', 'friends', 'activities', 'business'];
const repo = path.resolve(__dirname, '../..');
const constant = (file, name) => {
  const match = new RegExp(`${name} = "((?:[^"\\\\]|\\\\.)*)";`).exec(fs.readFileSync(path.join(repo, file), 'utf8'));
  assert.ok(match, `${name} in ${file}`);
  return JSON.parse(`"${match[1]}"`);
};
const CANT_READ = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'CantRead');
const MENU_LEAD = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'MenuLead');
const STALE = constant('src/Swoovr.Client/BotCardText.cs', 'Stale');
const seed = mode => JSON.parse(fs.readFileSync(path.join(repo, 'src/Swoovr.Api/Bots/Seed', mode + '.json'), 'utf8'));
// BotCardPolicy.Normalise: lower case, accents and punctuation removed, spaces collapsed.
const normalise = text => (text ?? '').trim().toLowerCase().normalize('NFD').replace(/\p{Mn}/gu, '').replace(/[^\p{L}\p{N}]/gu, ' ').split(' ').filter(Boolean).join(' ');
const UNKNOWN = 'Can you recommend a plumber for my leaky kitchen tap please';
// A typed keyword per mode, and the topic it must open (checked below to be that topic's keyword and no other's).
const KEYWORDS = { dating: 'first message', friends: 'new friends', activities: 'things to do', business: 'networking' };
const HANDOFF_ACTIONS = ['handoff-offer', 'handoff-accept'];
const HANDOFF = process.env.Bots__Handoff__Enabled === 'true';
const HANDOFF_DECLINED = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffDeclined');
const HANDOFF_CREATED = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffCreated');
const HANDOFF_CANCELLED = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffCancelled');
const CONVERSATION = HANDOFF && process.env.Bots__Handoff__Conversation__Enabled === 'true';
const PHOTOS = CONVERSATION && process.env.Bots__Handoff__Photos__Enabled === 'true';
const HANDOFF_CONSENT = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', PHOTOS ? 'HandoffConversationConsentPhotos' : 'HandoffConversationConsent');
const WAITING = CONVERSATION ? constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffConversationPrompt') : constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffPendingPrompt');
const STILL_OPEN = constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'HandoffStillOpen');
const CLOSE = { id: constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'CloseRequestOption'), label: constant('src/Swoovr.Domain/Bots/BotStructuredProvider.cs', 'CloseRequestLabel') };

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  let passed = 0; const pass = () => passed++;
  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
  try {
    const root = await elevatedRootToken(browser);
    const suffix = Date.now().toString(36);

    // The seed facts this suite relies on: the unknown question matches no keyword, alias or greeting; each keyword opens one topic.
    for (const mode of MODES) {
      const flow = seed(mode), said = ` ${normalise(UNKNOWN)} `;
      for (const node of flow.nodes) {
        for (const word of node.keywords ?? []) assert.ok(!said.includes(` ${normalise(word)} `), `${mode}: the unknown question hits keyword ${word}`);
        for (const option of node.options ?? []) for (const alias of option.aliases ?? []) assert.ok(!said.includes(` ${normalise(alias)} `), `${mode}: alias ${alias}`);
      }
      const hits = flow.nodes.filter(n => (n.keywords ?? []).some(k => ` ${normalise(KEYWORDS[mode])} `.includes(` ${normalise(k)} `)));
      assert.equal(hits.length, 1, `${mode}: "${KEYWORDS[mode]}" opens exactly one topic`);
    }
    pass();

    // 1. Admin → Bots (API): a bot profile without sign-in per mode, each with a welcome; plus one Dating bot with a blank welcome.
    const bots = {};
    const create = async (mode, name, welcome) => {
      const made = await call(root, '/api/admin/bots', { method: 'POST', body: { displayName: name, modes: [mode], markets: ['adelaide'], ...(welcome ? { welcome } : {}) } });
      assert.equal(made.status, 201, name);
      assert.deepEqual([made.body.signIn, made.body.modes, made.body.welcome ?? null], [false, [mode], welcome ?? null]);
      return { id: made.body.id, welcome, pid: await sql(`SELECT public_id FROM member_profiles WHERE account_id='${made.body.id}'`) };
    };
    for (const mode of MODES) {
      const welcome = `Hi, I'm the fictional Swoovr ${mode} guide ${suffix}. Pick a topic below, or type a question.`;
      assert.doesNotMatch(welcome, /\bAI\b/, 'no "AI" in a welcome (D503)');
      bots[mode] = await create(mode, `Fictional ${mode[0].toUpperCase() + mode.slice(1)} Guide`, welcome);
      pass();
    }
    const blank = await create('dating', 'Fictional Quiet Guide', null); pass();

    // One fictional adult member per mode (the 30-a-minute send limit is per member).
    const members = {}, tokens = {};
    await Promise.all(MODES.map(async mode => { members[mode] = await createMember('bcw-' + mode); }));
    await cli('beta', 'add', ...MODES.map(mode => members[mode].email));
    for (const mode of MODES) {
      tokens[mode] = await memberToken(browser, members[mode]);
      assert.equal((await call(tokens[mode], '/api/me/profile', { method: 'PUT', body: { displayName: 'Fictional BCW ' + mode, homeCityId: ADELAIDE } })).status, 200);
      await call(tokens[mode], `/api/me/modes/${mode}`, { method: 'PUT', body: { enabled: true, visible: true } });
      await matchReady(tokens[mode]);
    }

    const until = async (what, read, timeout = 30000) => {
      for (const end = Date.now() + timeout; ; await sleep(250)) { const value = await read(); if (value) return value; if (Date.now() > end) throw new Error('Timed out: ' + what); }
    };
    // The API pages newest first; oldest first here, as the page shows them.
    const thread = async (token, chat) => (await call(token, `/api/conversations/${chat}/messages`)).body.items.reverse();

    for (const mode of MODES) {
      const flow = seed(mode), node = id => flow.nodes.find(n => n.id === id), menu = node(flow.entry), fallback = node(flow.fallback);
      const visibleOptions = n => (n.options ?? []).filter(o => !HANDOFF_ACTIONS.includes(o.action));
      const bot = bots[mode], token = tokens[mode];
      const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
      const page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done');
      await page.fill('#username', members[mode].email); await page.fill('#password', members[mode].password);
      await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);

      // 2. A request from the bot's profile in this mode is accepted at once; Go to chat opens the chat.
      await page.goto(`${web}/people/${bot.pid}?mode=${mode}`); await page.waitForSelector('[data-person=ready]', { timeout: 20000 });
      await page.click('[data-open-connect]');
      await page.click(`[data-connect-mode=${mode}] button`);
      await page.waitForSelector(`[data-connect-mode=${mode}][data-connection=connected] [data-go-chat]`, { timeout: 20000 }); pass();
      const chat = await until('the bot chat', async () => (await call(token, '/api/conversations')).body.find(c => c.person.id === bot.pid));
      assert.equal(chat.modeId, mode, 'the chat starts in the request\'s mode'); pass();
      await Promise.all([page.waitForURL(`${web}/chats/${chat.id}`), page.click(`[data-connect-mode=${mode}] [data-go-chat]`)]);
      await page.waitForSelector('[data-conversation=ready] [data-bot-card]');

      // The welcome, then the main menu, exactly once (API and page, and after a reload).
      let items = await thread(token, chat.id);
      assert.deepEqual(items.map(m => [m.kind, m.mine, m.kind === 'botCard' ? m.botCard.prompt : m.text]), [['text', false, bot.welcome], ['botCard', false, menu.text]]); pass();
      assert.deepEqual(items[1].botCard.options.map(o => o.label), visibleOptions(menu).map(o => o.label)); pass();
      const menuCardId = items[1].id;
      const shown = () => page.evaluate(() => [...document.querySelectorAll('[data-message]')].map(m => [m.dataset.messageKind, m.dataset.mine,
        m.querySelector('legend')?.textContent.trim() ?? m.querySelector('p')?.textContent.trim()]));
      assert.deepEqual(await shown(), [['text', 'false', bot.welcome], ['botCard', 'false', menu.text]], 'welcome first, then the menu'); pass();
      await page.reload(); await page.waitForSelector('[data-conversation=ready] [data-bot-card]');
      assert.deepEqual(await shown(), [['text', 'false', bot.welcome], ['botCard', 'false', menu.text]], 'still once after a reload'); pass();

      // Accessibility of the card: a fieldset named by its legend; every option a named button with aria-pressed.
      const card = page.locator(`[data-bot-card="${menuCardId}"]`);
      assert.equal(await card.evaluate(e => e.tagName + '>' + e.firstElementChild.tagName), 'FIELDSET>LEGEND'); pass();
      assert.deepEqual(await card.locator('[data-bot-option]').evaluateAll(b => b.map(x => [x.tagName, x.textContent.trim(), x.getAttribute('aria-pressed'), x.disabled])),
        visibleOptions(menu).map(o => ['BUTTON', o.label, 'false', false])); pass();
      assert.equal(await page.getByRole('group', { name: menu.text }).count(), 1, 'the card is a group named by its prompt'); pass();
      // Issue 814: the prompt and the first row of options never touch (a legend sits outside the fieldset's grid gap).
      assert.ok(await card.evaluate(e => e.querySelector('.bot-card-options').getBoundingClientRect().top - e.querySelector('legend').getBoundingClientRect().bottom) >= 12,
        'at least 12px between the card prompt and its options'); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor at 1280'); pass();

      const newest = () => page.locator('[data-bot-card]').last();
      const cardCount = () => page.locator('[data-bot-card]').count();
      const nextCard = async (before, prompt) => {
        await page.waitForFunction(([n, p]) => { const c = [...document.querySelectorAll('[data-bot-card]')]; return c.length > n && c.at(-1).querySelector('legend').textContent.trim() === p; },
          [before, prompt], { timeout: 30000 });
      };
      const focusLost = () => page.evaluate(() => document.activeElement === document.body || document.activeElement === null);
      // Keyboard: Enter on a focused option; the member's choice appears as their message, then the bot's next card.
      const choose = async (option, prompt) => {
        const before = await cardCount(), chooser = newest(), chooserId = await chooser.getAttribute('data-bot-card');
        await chooser.locator(`[data-bot-option="${option.id}"]`).focus();
        await page.keyboard.press('Enter');
        await nextCard(before, prompt);
        const old = page.locator(`[data-bot-card="${chooserId}"]`);
        assert.equal(await old.getAttribute('data-bot-card-open'), 'false', 'an answered card closes');
        assert.deepEqual(await old.locator('button[data-bot-option]').evaluateAll(b => b.filter(x => !x.disabled).length), 0, 'its buttons are disabled');
        assert.equal(await old.locator(`[data-bot-option="${option.id}"]`).getAttribute('aria-pressed'), 'true', 'the choice is marked');
        const after = await page.evaluate(id => { const all = [...document.querySelectorAll('[data-message]')], at = all.findIndex(m => m.querySelector(`[data-bot-card="${id}"]`));
          return all.slice(at + 1).map(m => [m.dataset.messageKind, m.dataset.mine, m.querySelector('p')?.textContent.trim() ?? null]); }, chooserId);
        // D527: the request's card stays open while the member writes to the team, so their texts (D556: and photos) may come
        // between it and the choice.
        assert.deepEqual(after.find(m => !((m[0] === 'text' || m[0] === 'photo') && m[1] === 'true')), ['botChoice', 'true', option.label], 'the choice is the member\'s own message, before the answer');
        assert.ok(!(await focusLost()), 'focus is not lost after choosing');
      };
      const mineText = text => page.evaluate(t => [...document.querySelectorAll('[data-mine=true][data-message-kind=text] > p')].filter(p => p.textContent.trim() === t).length, text);
      const type = async (text, prompt) => {
        const before = await cardCount(), typed = await mineText(text);
        await page.fill('[data-message-input]', text); await page.press('[data-message-input]', 'Enter');
        await page.waitForFunction(([t, n]) => [...document.querySelectorAll('[data-mine=true][data-message-kind=text] > p')].filter(p => p.textContent.trim() === t).length > n, [text, typed]);
        await nextCard(before, prompt);
        assert.equal(await page.locator('[data-bot-card][data-bot-card-open=true]').count(), 1, 'only the newest card is open (the one it replaced is disabled)');
      };

      // 3. Tab (keyboard only) from the welcome to the first topic option, and press Enter.
      const firstTopic = menu.options[0], topic = node(firstTopic.target);
      await page.locator(`[data-message="${items[0].id}"] [data-message-menu]`).focus();
      for (let i = 0; i < 20; i++) {
        if (await page.evaluate(([id, option]) => document.activeElement?.matches(`[data-bot-card="${id}"] [data-bot-option="${option}"]`), [menuCardId, firstTopic.id])) break;
        await page.keyboard.press('Tab');
      }
      assert.equal(await page.evaluate(() => document.activeElement?.dataset.botOption), firstTopic.id, 'Tab reaches the first topic option'); pass();
      const before = await cardCount();
      await page.keyboard.press('Enter');
      await nextCard(before, topic.text); pass();
      assert.equal(await card.locator(`[data-bot-option="${firstTopic.id}"]`).getAttribute('aria-pressed'), 'true', 'aria-pressed on the chosen option'); pass();
      assert.equal(await card.locator('button[data-bot-option]:not([disabled])').count(), 0, 'the answered menu is disabled'); pass();
      assert.ok(!(await focusLost()), 'focus is not lost after choosing with the keyboard'); pass();
      const focusAt = await page.evaluate(() => document.activeElement.closest('[data-bot-card]')?.dataset.botCardOpen ?? document.activeElement.dataset.messageInput ?? document.activeElement.tagName);
      assert.ok(['true', ''].includes(focusAt), 'focus moves to the newest card or the composer, got ' + focusAt); pass();
      items = await thread(token, chat.id);
      assert.deepEqual(items.slice(2).map(m => [m.kind, m.mine, m.text.split('\n')[0]]), [['botChoice', true, firstTopic.label], ['botCard', false, topic.text]]); pass();

      // An answer: its text matches the seed; a link option is a real link to its route.
      const answer = node(topic.options[0].target);
      await choose(topic.options[0], answer.text); pass();
      const link = answer.options.find(o => o.action === 'link');
      if (link) {
        const anchor = newest().locator(`[data-bot-option="${link.id}"]`);
        assert.deepEqual(await anchor.evaluate(a => [a.tagName, a.getAttribute('href'), a.textContent.trim()]), ['A', `/explore?mode=${mode}`, link.label]); pass();
      }
      // "Back to …" returns to the topic; "Main menu" shows the menu.
      await choose(answer.options.find(o => o.action === 'back'), topic.text); pass();
      await choose(topic.options.find(o => o.action === 'menu'), menu.text); pass();

      // 4. Typed text: a number picks that option; a keyword opens its topic; anything else gets the fallback.
      await type('2', node(menu.options[1].target).text); pass();
      const keywordTopic = flow.nodes.find(n => (n.keywords ?? []).some(k => ` ${normalise(KEYWORDS[mode])} `.includes(` ${normalise(k)} `)));
      await type(KEYWORDS[mode], keywordTopic.text); pass();
      await type(UNKNOWN, fallback.text); pass();
      assert.match(fallback.text, /^I can't answer that one myself/); pass();
      // D510: with handoff on the fallback adds the person option first; with it off, only Try another question and Main menu.
      assert.deepEqual(await newest().locator('[data-bot-option]').evaluateAll(b => b.map(x => x.textContent.trim())),
        HANDOFF ? ['Ask the Swoovr team', 'Try another question', 'Main menu'] : ['Try another question', 'Main menu'], 'handoff ' + (HANDOFF ? 'on' : 'off')); pass();
      assert.equal(await newest().locator('[data-bot-option-action=handoff-offer]').count(), HANDOFF ? 1 : 0); pass();
      await choose(fallback.options.find(o => o.label === 'Try another question'), node('other').text); pass();

      // 5. A shared place gets the can't-read line, and the current card again.
      const before5 = await cardCount();
      const place = await call(token, `/api/conversations/${chat.id}/locations`, { method: 'POST', body: { latitude: -34.92851, longitude: 138.60071, label: 'Fictional Café' } });
      assert.equal(place.status, 201); pass();
      await page.locator('[data-message-kind=text][data-mine=false]', { hasText: CANT_READ }).waitFor({ timeout: 30000 }); pass();
      await nextCard(before5, node('other').text); pass();

      // 7. Stale: a choice on the superseded menu card is refused with no effect.
      const turns = await sql(`SELECT count(*) FROM bot_turns WHERE conversation_id='${chat.id}'`);
      const stale = await call(token, `/api/conversations/${chat.id}/bot-cards/${menuCardId}/select`, { method: 'POST', body: { optionId: menu.options[0].id } });
      assert.deepEqual([stale.status, stale.body.code], [409, 'bot-card-stale']); pass();
      assert.equal(await sql(`SELECT count(*) FROM bot_turns WHERE conversation_id='${chat.id}'`), turns, 'a refused choice owes no answer'); pass();

      // 8. Layout: the card's options wrap at 390 px with no sideways scroll. Screenshots at both widths.
      await choose(node('other').options.find(o => o.action === 'menu'), menu.text); pass();
      if (output) await page.screenshot({ path: `${output}/bot-chat-${mode}-1280.png` });
      await page.setViewportSize({ width: 390, height: 844 }); await page.waitForTimeout(200);
      const layout = await page.evaluate(() => {
        const options = [...document.querySelectorAll('[data-bot-card]')].at(-1).querySelectorAll('[data-bot-option]');
        const tops = new Set([...options].map(o => Math.round(o.getBoundingClientRect().top)));
        const right = Math.max(...[...options].map(o => o.getBoundingClientRect().right));
        return { sideways: document.documentElement.scrollWidth > innerWidth, rows: tops.size, inside: right <= innerWidth };
      });
      assert.ok(!layout.sideways, 'no sideways scroll at 390'); pass();
      assert.ok(layout.rows > 1 && layout.inside, `the options wrap onto ${layout.rows} rows inside the screen`); pass();
      assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor at 390'); pass();
      if (output) { await newest().scrollIntoViewIfNeeded(); await page.screenshot({ path: `${output}/bot-chat-${mode}-390.png` }); }
      await page.setViewportSize({ width: 1280, height: 900 });

      // 7 (page): a card replaced where this page didn't hear of it (as from another device) is refused in neutral words.
      const openCard = await newest().getAttribute('data-bot-card');
      await sql(`UPDATE bot_cards SET superseded_at = now() WHERE message_id = '${openCard}'`);
      await newest().locator(`[data-bot-option="${menu.options[0].id}"]`).click();
      await page.waitForSelector('[data-chat-status=bot-card-stale]');
      assert.equal((await page.textContent('[data-chat-status]')).trim(), STALE); pass();
      assert.equal(await page.locator(`[data-bot-card="${openCard}"]`).getAttribute('data-bot-card-open'), 'false', 'and the card closes'); pass();
      assert.ok(!(await page.textContent('[data-chat-scroll]')).match(/\bAI\b/), 'nothing in the chat says "AI" (D503)'); pass();

      // D510 (issue 768): the handoff, in Dating only (the copy and steps are shared by every mode).
      if (HANDOFF && mode === 'dating') {
        const escalation = flow.nodes.find(n => n.kind === 'escalation');
        const ask = fallback.options.find(o => o.action === 'handoff-offer');
        const share = escalation.options.find(o => o.action === 'handoff-accept'), decline = escalation.options.find(o => o.action === 'handoff-decline');
        const botSaid = text => page.locator('[data-message-kind=text][data-mine=false]', { hasText: text }).last().waitFor({ timeout: 30000 });
        const handoffs = where => sql(`SELECT count(*) FROM bot_handoffs WHERE conversation_id='${chat.id}'${where ? ' AND ' + where : ''}`);
        const question = 'Can I change the fictional email address on my account';
        await type(question, fallback.text); pass();
        // The offer says exactly what is shared.
        await choose(ask, escalation.text); pass();
        // D527: with the conversation on, a fixed line just before the consent card says what else is shared.
        if (CONVERSATION) { await botSaid(HANDOFF_CONSENT); pass(); }
        assert.match(escalation.text, /We'll share only that question, your display name and which bot you asked, not the rest of this chat\./); pass();
        assert.match(escalation.text, /we can't promise a time/); pass();
        assert.deepEqual(await newest().locator('[data-bot-option]').evaluateAll(b => b.map(x => x.textContent.trim())), [share.label, decline.label]); pass();
        // No thanks shares nothing.
        await choose(decline, menu.text); await botSaid(HANDOFF_DECLINED); pass();
        assert.equal(await handoffs(), '0', 'No thanks shares nothing'); pass();
        // Ask again, then Yes, pass it on: one handoff with that one question, the confirmation and the waiting card.
        await type(question, fallback.text);
        await choose(ask, escalation.text);
        await choose(share, WAITING); await botSaid(HANDOFF_CREATED); pass();
        assert.equal(await handoffs(`status='Pending' AND question='${question}'`), '1', 'one handoff with the question'); pass();
        assert.deepEqual(await newest().locator('[data-bot-option]').evaluateAll(b => b.map(x => x.textContent.trim())), CONVERSATION ? [CLOSE.label] : ['Main menu', CLOSE.label]); pass();
        const followUp = 'Another fictional question nobody wrote a topic for';
        if (CONVERSATION) {
          // D527: a follow-up joins the request for the team; the bot says nothing and the request's card stays the open one.
          const cards = await cardCount(), bots = await page.locator('[data-mine=false]').count(), waitingCard = await newest().getAttribute('data-bot-card');
          await page.fill('[data-message-input]', followUp); await page.press('[data-message-input]', 'Enter');
          await page.waitForFunction(t => [...document.querySelectorAll('[data-mine=true][data-message-kind=text] > p')].some(p => p.textContent.trim() === t), followUp);
          const turn = () => sql(`SELECT t.outcome FROM bot_turns t JOIN messages m ON m.id = t.trigger_message_id WHERE m.conversation_id='${chat.id}' AND m.body='${followUp}' AND t.status='Done'`);
          for (const end = Date.now() + 30000; !(await turn()); await sleep(250)) if (Date.now() > end) throw new Error('Timed out: the follow-up turn');
          assert.equal(await turn(), 'to-team'); pass();
          assert.equal(await sql(`SELECT count(*) FROM bot_handoff_messages hm JOIN bot_handoffs h ON h.id = hm.handoff_id WHERE h.conversation_id='${chat.id}' AND h.status='Pending' AND hm.text='${followUp}' AND NOT hm.from_team`), '1', 'the follow-up joined the request'); pass();
          await sleep(1500);
          assert.equal(await cardCount(), cards, 'no new card'); pass();
          assert.equal(await page.locator('[data-mine=false]').count(), bots, 'and no bot reply'); pass();
          assert.equal(await page.locator(`[data-bot-card="${waitingCard}"]`).getAttribute('data-bot-card-open'), 'true', 'the request\'s card stays open'); pass();
          if (output) await page.screenshot({ path: `${output}/bot-chat-handoff-follow-up-1280.png` });
          if (PHOTOS) {
            // D556: a photo while the request is open joins it for the team; the bot is quiet and the sender sees its state only.
            const canvas = await browser.newPage();
            const jpeg = await synthetic(canvas, { kind: 'gradient', type: 'image/jpeg', width: 640, height: 480, seed: 77, label: 'SWOOVR TEAM PHOTO' });
            await canvas.close();
            const sentPhoto = await upload(`${api}/api/conversations/${chat.id}/photos`, jpeg, { token });
            assert.equal(sentPhoto.status, 202, 'the photo is sent (accepted, pending its screening)'); pass();
            const media = sentPhoto.body.photo?.id ?? (await sql(`SELECT media_id FROM messages WHERE id='${sentPhoto.body.id}'`));
            assert.equal(await sql(`SELECT purpose FROM media_items WHERE id='${media}'`), 'handoff-photo', 'it takes the team route'); pass();
            assert.equal(await sql(`SELECT count(*) FROM bot_handoff_messages hm JOIN bot_handoffs h ON h.id = hm.handoff_id WHERE h.conversation_id='${chat.id}' AND h.status='Pending' AND hm.media_id='${media}'`), '1', 'it joined the request'); pass();
            assert.equal(sentPhoto.body.photo ?? null, null, 'no image link for the sender'); pass();
            const photoTurn = () => sql(`SELECT t.outcome FROM bot_turns t WHERE t.trigger_message_id='${sentPhoto.body.id}' AND t.status='Done'`);
            for (const end = Date.now() + 30000; !(await photoTurn()); await sleep(250)) if (Date.now() > end) throw new Error('Timed out: the photo turn');
            assert.equal(await photoTurn(), 'to-team'); pass();
            await page.locator(`[data-photo-state^="team-"]`).last().waitFor({ timeout: 30000 }); pass();
            assert.equal(await page.locator('[data-mine=false]').count(), bots, 'and still no bot reply'); pass();
            if (output) await page.screenshot({ path: `${output}/bot-chat-handoff-photo-1280.png` });
          }
        } else {
          // D541 (issue 893): more unknown text gets one line, not the waiting card again; the card stays open. Nothing is added.
          const cards = await cardCount(), waitingCard = await newest().getAttribute('data-bot-card');
          await page.fill('[data-message-input]', followUp); await page.press('[data-message-input]', 'Enter');
          await botSaid(STILL_OPEN); pass();
          assert.equal(await cardCount(), cards, 'no new card'); pass();
          assert.equal(await page.locator(`[data-bot-card="${waitingCard}"]`).getAttribute('data-bot-card-open'), 'true', 'the request\'s card stays open'); pass();
        }
        assert.equal(await handoffs(), '1', 'no second handoff'); pass();
        assert.equal(await handoffs(`question='${question}'`), '1', 'the question is unchanged'); pass();
        // Close request.
        await choose(CLOSE, menu.text); await botSaid(HANDOFF_CANCELLED); pass();
        assert.equal(await handoffs(`status='Cancelled' AND cancel_reason='member'`), '1'); pass();
        // Typing "close request" (or, without the conversation, "2" for the waiting card's second option) closes it too.
        await type(question + ' today', fallback.text);
        await choose(ask, escalation.text);
        await choose(share, WAITING);
        await type(CONVERSATION ? 'close request' : '2', menu.text); await botSaid(HANDOFF_CANCELLED); pass();
        assert.equal(await handoffs(`status='Cancelled' AND cancel_reason='member'`), '2', 'typing closed the second one'); pass();
        // Ask once more and leave it pending.
        await type(question + ' please', fallback.text);
        await choose(ask, escalation.text);
        await choose(share, WAITING); pass();
        assert.equal(await handoffs(`status='Pending'`), '1', 'one open handoff left pending'); pass();
        assert.deepEqual(await page.evaluate(audit), [], 'accessibility floor with the waiting card'); pass();
        if (output) await page.screenshot({ path: `${output}/bot-chat-handoff-1280.png` });
      }
      await context.close();
      console.log(`  ${mode}: done (${passed} checks so far)`);
    }

    // 6. The blank-welcome bot: accepted with no messages; a first "hi" gets "Here's what I can help with." and the menu.
    {
      const token = tokens.dating, menu = seed('dating').nodes.find(n => n.id === 'menu');
      const asked = await call(token, '/api/requests', { method: 'POST', body: { to: blank.pid, mode: 'dating' } });
      assert.deepEqual([asked.status, asked.body.status], [201, 'accepted']); pass();
      assert.equal((await call(token, '/api/conversations')).body.some(c => c.person.id === blank.pid), false, 'no chat, no messages at accept'); pass();
      const chat = (await call(token, '/api/conversations', { method: 'POST', body: { to: blank.pid, mode: 'dating' } })).body.id;
      assert.deepEqual(await thread(token, chat), [], 'an empty chat'); pass();
      const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
      const page = await context.newPage();
      await page.goto(web + '/account/sign-in?intro=done');
      await page.fill('#username', members.dating.email); await page.fill('#password', members.dating.password);
      await Promise.all([page.waitForURL(web + '/explore'), page.click('#kc-login')]);
      await page.goto(`${web}/chats/${chat}`); await page.waitForSelector('[data-conversation=ready]');
      await page.fill('[data-message-input]', 'hi'); await page.press('[data-message-input]', 'Enter');
      await page.waitForFunction(p => [...document.querySelectorAll('[data-bot-card] legend')].some(l => l.textContent.trim() === p), menu.text, { timeout: 30000 });
      const items = await until('the menu', async () => { const t = await thread(token, chat); return t.length >= 3 ? t : null; });
      assert.deepEqual(items.map(m => [m.kind, m.mine, m.kind === 'botCard' ? m.botCard.prompt : m.text]), [['text', true, 'hi'], ['text', false, MENU_LEAD], ['botCard', false, menu.text]]); pass();
      assert.equal(await page.locator('[data-message-kind=text][data-mine=false]', { hasText: MENU_LEAD }).count(), 1); pass();
      if (output) await page.screenshot({ path: `${output}/bot-chat-blank-welcome-1280.png` });
      await context.close();
    }
    console.log(`PASS: bot chat web (issue 771; D494, D506-D508, D510 handoff ${HANDOFF ? 'on' : 'off'}, D527 conversation ${CONVERSATION ? 'on' : 'off'}), ${passed} checks.`);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
