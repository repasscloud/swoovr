// D547 (Issue 573): share a private profile link through the browser's share sheet, else copy it. The link carries only an
// opaque token and the share text names no one. Answers "shared", "copied", "cancelled" or "failed" (then the page shows the
// link to copy by hand).
window.swoovrShare = {
  link: async (url, title) => {
    if (navigator.share) {
      try { await navigator.share({ title, url }); return 'shared'; }
      catch (error) { if (error && error.name === 'AbortError') return 'cancelled'; }
    }
    try { await navigator.clipboard.writeText(url); return 'copied'; }
    catch { return 'failed'; }
  },
  copy: async url => {
    try { await navigator.clipboard.writeText(url); return true; }
    catch { return false; }
  },
};
