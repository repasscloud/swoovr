// Issue 542: the conversation's own scrolling thread. Blazor calls these through SwoovrChat; nothing runs on other pages.
(function () {
  'use strict';
  const nearEnd = el => el.scrollHeight - el.scrollTop - el.clientHeight < 80;
  // Issue 713: the conversation fills the visible screen (app.css --chat-viewport). On phones the on-screen keyboard shrinks
  // the visual viewport but not 100dvh, so follow visualViewport while a chat is open, and put back any page scroll the
  // browser makes to show the focused composer (the page itself never scrolls; only the thread does). It removes itself
  // once the chat is gone.
  let following = false;
  const root = document.documentElement;
  function fit() {
    const vv = window.visualViewport;
    if (!document.querySelector('.conversation-page .chat-layout')) {
      if (vv) { vv.removeEventListener('resize', fit); vv.removeEventListener('scroll', fit); }
      window.removeEventListener('resize', fit);
      window.removeEventListener('scroll', fit);
      root.style.removeProperty('--chat-viewport');
      root.classList.remove('chat-short', 'chat-overflow');
      for (const name of ['--chat-attach-room', '--chat-head-menu-room']) root.style.removeProperty(name);
      if (observer) { observer.disconnect(); observer = null; }
      following = false;
      return;
    }
    // Pinch zoom shrinks the visual viewport too; only the keyboard (scale 1) changes the layout.
    const unzoomed = vv && Math.abs(vv.scale - 1) < 0.01;
    if (unzoomed) root.style.setProperty('--chat-viewport', `${Math.round(vv.height)}px`);
    const visible = unzoomed ? vv.height : window.innerHeight;
    // PR 727 review: on a short screen (usually the keyboard) the footer, tab bar and header extras step aside (app.css
    // .chat-short). If the fixed parts still leave under MinThread for the thread, the page scrolls again (.chat-overflow)
    // rather than pushing the composer out of reach. Measured from the parts themselves, so the choice can't flip-flop.
    root.classList.toggle('chat-short', visible < ShortHeight);
    const overflow = fixedHeight() + MinThread > visible;
    root.classList.toggle('chat-overflow', overflow);
    const page = document.scrollingElement || root;
    if (!overflow && page.scrollTop !== 0) page.scrollTop = 0;
    rooms(visible);
  }
  // PR 727 review: the room for the + menu (above the composer, below the sticky top bar) and the chat's ⋯ menu (below the
  // chat header, above the bottom of the screen or the fixed tab bar), so each caps its height and scrolls inside itself.
  function rooms(visible) {
    const bar = document.querySelector('.app-header'), compose = document.querySelector('.chat-compose'), head = document.querySelector('.chat-head');
    const tabs = document.querySelector('.tab-bar');
    const top = bar ? Math.max(0, bar.getBoundingClientRect().bottom) : 0;
    const bottom = tabs && getComputedStyle(tabs).position === 'fixed' && getComputedStyle(tabs).display !== 'none' ? Math.min(visible, tabs.getBoundingClientRect().top) : visible;
    if (compose) root.style.setProperty('--chat-attach-room', `${Math.max(MinMenu, Math.floor(compose.getBoundingClientRect().top - top - MenuGap))}px`);
    if (head) root.style.setProperty('--chat-head-menu-room', `${Math.max(MinMenu, Math.floor(bottom - head.getBoundingClientRect().bottom - MenuGap))}px`);
  }
  const MenuGap = 12, MinMenu = 96;
  let observer = null;
  const ShortHeight = 560, MinThread = 64;
  // Everything in the conversation's column but the thread: banner, top bar (or tab bar), main's padding, chat header,
  // composer, the status line and the footer, as currently shown.
  function fixedHeight() {
    const outer = el => { if (!el) return 0; const s = getComputedStyle(el); return s.display === 'none' || s.position === 'fixed' ? 0 : el.getBoundingClientRect().height + parseFloat(s.marginTop) + parseFloat(s.marginBottom); };
    const main = document.querySelector('.member-layout > main'), page = document.querySelector('.conversation-page'), layout = page && page.querySelector('.chat-layout');
    let total = 0;
    for (const el of document.querySelectorAll('.member-layout > :not(main)')) total += outer(el);
    if (main) { const s = getComputedStyle(main); total += parseFloat(s.paddingTop) + parseFloat(s.paddingBottom); }
    if (page) for (const el of page.children) if (el !== layout) total += outer(el);
    if (layout) for (const el of layout.children) if (!el.matches('.chat-scroll')) total += outer(el);
    const tabs = document.querySelector('.tab-bar');
    if (tabs && getComputedStyle(tabs).position === 'fixed' && getComputedStyle(tabs).display !== 'none') total += tabs.getBoundingClientRect().height;
    return total;
  }
  function follow() {
    fit();
    if (following) return;
    following = true;
    const vv = window.visualViewport;
    if (vv) { vv.addEventListener('resize', fit); vv.addEventListener('scroll', fit); }
    window.addEventListener('resize', fit);
    window.addEventListener('scroll', fit, { passive: true });
    // The composer and header change size too (the "waiting for a reply" line, a long name): measure again when they do.
    const layout = document.querySelector('.chat-layout');
    if (layout && window.ResizeObserver) { observer = new ResizeObserver(() => fit()); observer.observe(layout); }
  }
  const PinMs = 4000;
  function pin(el) {
    const list = el.querySelector('.chat-thread');
    if (!list || !window.ResizeObserver) return;
    let done = false;
    const sizes = new ResizeObserver(() => { if (!done) el.scrollTop = el.scrollHeight; });
    const stop = () => {
      if (done) return;
      done = true; sizes.disconnect(); clearTimeout(timer);
      for (const name of ['wheel', 'touchstart', 'pointerdown', 'keydown']) el.removeEventListener(name, stop);
    };
    const timer = setTimeout(stop, PinMs);
    for (const name of ['wheel', 'touchstart', 'pointerdown', 'keydown']) el.addEventListener(name, stop, { passive: true });
    sizes.observe(list);
  }
  // The Earlier messages button sits at the top of the thread while there is more; when it comes into view the panel loads
  // the earlier page (one at a time: the panel ignores a second ask while one is loading). Blazor re-renders the button, so
  // a MutationObserver re-attaches to whichever one is there; both stop once the chat is gone.
  function watchOlder(el, panel) {
    if (!panel || !window.IntersectionObserver) return;
    let watched = null;
    const seen = new IntersectionObserver(entries => {
      if (!document.body.contains(el)) { seen.disconnect(); changes.disconnect(); return; }
      if (entries.some(e => e.isIntersecting)) panel.invokeMethodAsync('LoadOlder').catch(() => {});
    }, { root: el, rootMargin: '200px 0px 0px 0px' });
    const attach = () => {
      const button = el.querySelector('[data-older]');
      if (button === watched) return;
      if (watched) seen.unobserve(watched);
      watched = button;
      if (button) seen.observe(button);
    };
    const changes = new MutationObserver(() => { if (!document.body.contains(el)) { seen.disconnect(); changes.disconnect(); } else attach(); });
    changes.observe(el, { childList: true });
    // Only after the first scroll to the end, so a long thread doesn't load its history straight away.
    requestAnimationFrame(attach);
  }
  window.SwoovrChat = {
    // D492 (issue 734): opening a chat goes to the newest message. Photos and cards that finish loading afterwards make the
    // thread taller, so it stays pinned to the end while it settles, until the member scrolls, taps or types in it (or a few
    // seconds pass). Reaching the top then loads the earlier page through the panel (watchOlder).
    start(el, panel) {
      if (!el) return;
      follow();
      el.scrollTop = el.scrollHeight;
      pin(el);
      watchOlder(el, panel);
    },
    // Before older messages are added above: remember the height, so the member stays where they were reading.
    height(el) { return el ? el.scrollHeight : 0; },
    keep(el, previousHeight) { if (el) el.scrollTop += el.scrollHeight - previousHeight; },
    // A new message: follow it only when the member was already at the end (or sent it), never pull them down mid-read.
    atEnd(el) { return !el || nearEnd(el); },
    toEnd(el) { if (el) el.scrollTop = el.scrollHeight; },
    // PR 579 review: a form added below the thread (Report, End conversation) scrolls into view and takes focus.
    reveal(el, selector) {
      const target = el && el.querySelector(selector);
      if (!target) return;
      target.scrollIntoView({ block: 'nearest' });
      const first = target.querySelector('button, select, input, textarea, a[href]');
      if (first) first.focus({ preventScroll: true });
    },
    // Issue 714: a message's open menu scrolls into view inside the thread (only as far as needed); focus stays put and
    // nothing outside the thread moves.
    revealMenu(el) {
      const menu = el && el.querySelector('[data-message-menu-open]');
      if (!menu) return;
      const box = el.getBoundingClientRect(), item = menu.getBoundingClientRect(), gap = 8;
      if (item.bottom > box.bottom - gap) el.scrollTop += Math.min(item.bottom - box.bottom + gap, item.top - box.top - gap);
      else if (item.top < box.top + gap) el.scrollTop -= box.top + gap - item.top;
    },
    // Issue 771 (D507): choosing an option disables the card's buttons, which would drop keyboard focus to the page. Focus
    // stays on the answered card (its fieldset, named by the prompt) until the bot's next card arrives, then moves to that
    // card's first option. Only while focus is still on the answered card or lost: never taken from somewhere the member went.
    holdBotCard(el, id) {
      const card = el && el.querySelector(`[data-bot-card="${id}"]`), active = document.activeElement;
      if (card && (!active || active === document.body || card.contains(active))) card.focus({ preventScroll: true });
    },
    focusBotCard(el, from) {
      const card = el && [...el.querySelectorAll('[data-bot-card][data-bot-card-open="true"]')].at(-1), active = document.activeElement;
      const answered = from && el.querySelector(`[data-bot-card="${from}"]`);
      if (!card || !(!active || active === document.body || (answered && answered.contains(active)))) return;
      const option = card.querySelector('button[data-bot-option]:not([disabled]), a[data-bot-option]');
      (option || card).focus({ preventScroll: true });
    },
  };
})();
