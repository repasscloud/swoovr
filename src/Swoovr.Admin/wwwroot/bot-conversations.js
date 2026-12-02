// D527 (issue 860): an open bot request in Admin → Bot conversations reads like a chat window. The thread starts scrolled to
// its newest message. While the request is open and the page is visible, it asks for the request's stamp (status, revision
// and message count, never text) every few seconds:
// - new messages: the page is fetched again (a normal read, logged like any) and only the thread is swapped in, so a reply
//   being typed is kept;
// - someone else changed it (claimed, released, resolved): the page reloads, unless a reply is being typed, when it says so.
(() => {
  const every = 8000;
  const box = () => document.querySelector('[data-handoff-detail][data-handoff-live="true"]');
  const bottom = root => { const thread = (root || document).querySelector('[data-handoff-thread]'); if (thread) thread.scrollTop = thread.scrollHeight; };
  const say = (detail, text) => {
    let note = detail.querySelector('[data-handoff-stale]');
    if (!note) { note = document.createElement('p'); note.className = 'notice'; note.setAttribute('role', 'status'); note.dataset.handoffStale = ''; detail.querySelector('[data-handoff-thread]')?.after(note); }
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
      if (String(stamp.messages) === detail.dataset.handoffMessages) return;
      const html = await (await fetch(location.href, { cache: 'no-store', credentials: 'same-origin' })).text();
      const fresh = new DOMParser().parseFromString(html, 'text/html').querySelector(`[data-handoff-detail="${id}"]`);
      const thread = fresh?.querySelector('[data-handoff-thread]'), old = detail.querySelector('[data-handoff-thread]');
      if (!thread || !old || fresh.dataset.handoffRevision !== detail.dataset.handoffRevision) return;
      const follow = old.scrollTop + old.clientHeight >= old.scrollHeight - 24;
      old.replaceWith(document.importNode(thread, true));
      detail.dataset.handoffMessages = fresh.dataset.handoffMessages;
      if (follow) bottom(detail);
    } catch { /* the next tick tries again */ } finally { busy = false; }
  };
  const start = () => bottom();
  setInterval(tick, every);
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true }); else start();
  document.addEventListener('DOMContentLoaded', () => window.Blazor?.addEventListener('enhancedload', start), { once: true });
})();
