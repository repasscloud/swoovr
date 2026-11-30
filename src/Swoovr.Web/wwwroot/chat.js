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
      following = false;
      return;
    }
    // Pinch zoom shrinks the visual viewport too; only the keyboard (scale 1) changes the layout.
    if (vv && Math.abs(vv.scale - 1) < 0.01) root.style.setProperty('--chat-viewport', `${Math.round(vv.height)}px`);
    const page = document.scrollingElement || root;
    if (page.scrollTop !== 0) page.scrollTop = 0;
  }
  function follow() {
    fit();
    if (following) return;
    following = true;
    const vv = window.visualViewport;
    if (vv) { vv.addEventListener('resize', fit); vv.addEventListener('scroll', fit); }
    window.addEventListener('resize', fit);
    window.addEventListener('scroll', fit, { passive: true });
  }
  window.SwoovrChat = {
    // Opening a chat: the first unread message near the top when there is one, else the newest message.
    start(el, firstUnreadId) {
      if (!el) return;
      follow();
      const target = firstUnreadId ? el.querySelector(`[data-message="${CSS.escape(firstUnreadId)}"]`) : null;
      if (target) el.scrollTop = Math.max(0, target.offsetTop - el.offsetTop - 16);
      else el.scrollTop = el.scrollHeight;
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
  };
})();
