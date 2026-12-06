// D527 (issue 860), D541 (issue 893): a bot request's own page in Admin (/bot-conversations/{id}) reads like a chat window.
// - The thread is scrolled to its newest message when the page opens (also after an enhanced navigation or form post) and
//   whenever new messages come in.
// - While the request is open and the page is visible, it asks for the request's stamp (status, revision and message count,
//   never text; PR 926 review: and its photos' states) every few seconds. New messages: the page is fetched again (a normal read, logged like any) and only the
//   thread is swapped in, so a reply being typed is kept. Someone else changed it (claimed, released, resolved, or the member
//   closed it): the page reloads, unless a reply is being typed, when it says so.
// - Enter sends the reply (Shift+Enter for a new line), as in the member's chat.
(() => {
  const every = 8000;
  const box = () => document.querySelector('[data-handoff-detail][data-handoff-live="true"]');
  const bottom = () => {
    const scroller = document.querySelector('[data-handoff-scroll]');
    if (scroller) scroller.scrollTop = scroller.scrollHeight;
  };
  const say = (detail, text) => {
    let note = detail.querySelector('[data-handoff-stale]');
    if (!note) {
      note = document.createElement('p'); note.className = 'notice handoff-stale'; note.setAttribute('role', 'status'); note.dataset.handoffStale = '';
      detail.querySelector('.handoff-chat-foot')?.prepend(note);
    }
    note.textContent = text;
  };
  let busy = false;
  const tick = async () => {
    const detail = box();
    if (!detail || busy || document.hidden) return;
    busy = true;
    try {
      const id = detail.dataset.handoffDetail;
      const response = await fetch(`/bot-conversations/${id}/stamp`, { headers: { Accept: 'application/json' }, cache: 'no-store', credentials: 'same-origin' });
      if (!response.ok) return;
      const stamp = await response.json();
      if (String(stamp.revision) !== detail.dataset.handoffRevision) {
        const typing = (detail.querySelector('[data-handoff-reply]')?.value || '').trim() !== '';
        if (!typing) location.assign(location.href);
        else say(detail, 'Someone else changed this request. Copy your reply, then reload the page.');
        return;
      }
      // PR 926 review: a photo that finished screening (no new message) is brought in the same way.
      if (String(stamp.messages) === detail.dataset.handoffMessages && (stamp.photos ?? '') === (detail.dataset.handoffPhotos ?? '')) return;
      const html = await (await fetch(location.href, { cache: 'no-store', credentials: 'same-origin' })).text();
      const fresh = new DOMParser().parseFromString(html, 'text/html').querySelector(`[data-handoff-detail="${id}"]`);
      const thread = fresh?.querySelector('[data-handoff-thread]'), old = detail.querySelector('[data-handoff-thread]');
      if (!thread || !old || fresh.dataset.handoffRevision !== detail.dataset.handoffRevision) return;
      old.replaceWith(document.importNode(thread, true));
      detail.dataset.handoffMessages = fresh.dataset.handoffMessages;
      detail.dataset.handoffPhotos = fresh.dataset.handoffPhotos ?? '';
      bottom();
    } catch { /* the next tick tries again */ } finally { busy = false; }
  };
  // Fonts and layout can still move the thread after the first paint, so it is pinned again once the page has loaded.
  const start = () => { bottom(); requestAnimationFrame(bottom); };
  setInterval(tick, every);
  document.addEventListener('keydown', event => {
    const field = event.target;
    if (event.key !== 'Enter' || event.shiftKey || event.isComposing || !field.matches?.('[data-handoff-reply]')) return;
    event.preventDefault();
    if (field.value.trim() !== '') field.form?.requestSubmit(field.form.querySelector('[data-op="handoff-reply"]'));
  });
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true }); else start();
  window.addEventListener('load', start, { once: true });
  document.addEventListener('DOMContentLoaded', () => window.Blazor?.addEventListener('enhancedload', start), { once: true });
})();
