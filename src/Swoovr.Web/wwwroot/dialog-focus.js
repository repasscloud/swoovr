// D502: the one focus behaviour for modal dialogs (the ModalFocus component; MemberDialog, the photo, album and picker
// overlays and the correction prompts). Opening moves focus in (to [data-dialog-initial], else the first control, else
// the dialog itself); Tab and Shift+Tab wrap inside it; closing returns focus to the element that had it before, or to
// the one the caller names. Escape is the caller's choice (a prompt the member must answer has none). Nothing leaves the
// page: this only moves focus.
window.swoovrDialog = (() => {
  const selector = 'a[href], area[href], button, input:not([type=hidden]), select, textarea, iframe, summary, [contenteditable=""], [contenteditable=true], [tabindex]';
  const tabbable = panel => [...panel.querySelectorAll(selector)].filter(e =>
    e.tabIndex >= 0 && !e.disabled && !e.closest('[inert]') && e.getClientRects().length > 0 && getComputedStyle(e).visibility !== 'hidden');
  const panelOf = root => root.querySelector('[role=dialog], [role=alertdialog]') || root;
  // The control that last had focus: a button that opened a dialog after a fetch may have been disabled meanwhile
  // (focus then sits on <body>), and it is still the place to come back to.
  let lastFocused = null;
  document.addEventListener('focusin', event => { lastFocused = event.target; }, true);
  const focus = e => { try { e.focus({ preventScroll: false }); return document.activeElement === e; } catch { return false; } };

  function moveIn(root) {
    const panel = panelOf(root);
    const target = panel.querySelector('[data-dialog-initial]') || panel.querySelector('[autofocus]') || tabbable(panel)[0];
    if (target && focus(target)) return;
    if (!panel.hasAttribute('tabindex')) panel.setAttribute('tabindex', '-1');
    focus(panel);
  }

  return {
    /** Starts the behaviour on a dialog's root element and returns its handle (release on close). */
    open(root) {
      const before = document.activeElement && document.activeElement !== document.body ? document.activeElement : lastFocused;
      const opener = before && before.isConnected && !root.contains(before) ? before : null;
      const onKey = event => {
        if (event.key !== 'Tab' || event.defaultPrevented) return;
        // A dialog opened inside this one (a shared album's photo lightbox) keeps Tab itself.
        const inner = event.target instanceof Element ? event.target.closest('.ph-overlay, .dialog-backdrop') : null;
        if (inner && inner !== root) return;
        const items = tabbable(panelOf(root));
        if (items.length === 0) { event.preventDefault(); moveIn(root); return; }
        const [first, last] = [items[0], items[items.length - 1]], at = document.activeElement;
        // From outside the controls (the backdrop or the dialog itself) Tab starts at an end.
        if (!items.includes(at)) { event.preventDefault(); focus(event.shiftKey ? last : first); }
        else if (event.shiftKey && at === first) { event.preventDefault(); focus(last); }
        else if (!event.shiftKey && at === last) { event.preventDefault(); focus(first); }
      };
      root.addEventListener('keydown', onKey);
      if (!root.contains(document.activeElement) || document.activeElement === root) moveIn(root);
      let released = false;
      return {
        /** Stops the behaviour; focus returns to `back` when it is still on the page, else to the element focused before. */
        release(back) {
          if (released) return;
          released = true;
          root.removeEventListener('keydown', onKey);
          for (const target of [back, opener]) if (target && target.isConnected && focus(target)) return;
        },
      };
    },
  };
})();
