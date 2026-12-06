// D493 (issue 733): the header badges read their counts again when the member comes back to the tab, since a push can be
// missed while the browser has the page asleep. UnreadNotifications calls these; one listener per page.
(function () {
  'use strict';
  let current = null;
  function changed() {
    if (document.visibilityState === 'visible' && current) current.invokeMethodAsync('Visible').catch(() => {});
  }
  window.SwoovrLiveCounts = {
    watch(counts) {
      if (!current) document.addEventListener('visibilitychange', changed);
      current = counts;
    },
    unwatch() {
      document.removeEventListener('visibilitychange', changed);
      current = null;
    },
  };
  // D495 (issue 197): the restriction banner reads the account state again when the member comes back to the tab.
  // One banner per page; a banner that's gone only unwatches itself (by id), never the one that replaced it.
  let account = null, accountId = null;
  function accountVisible() {
    if (document.visibilityState === 'visible' && account) account.invokeMethodAsync('Visible').catch(() => {});
  }
  window.SwoovrAccountState = {
    watch(banner, id) {
      if (!account) document.addEventListener('visibilitychange', accountVisible);
      account = banner; accountId = id;
    },
    unwatch(id) {
      if (id !== accountId) return;
      document.removeEventListener('visibilitychange', accountVisible);
      account = null; accountId = null;
    },
  };
  // D554 (PR 924 review): the device's IANA time zone straight from the browser, so a device that really is on UTC is
  // reported too (.NET in WebAssembly falls back to UTC when it can't resolve the zone). Null when the browser can't say.
  window.SwoovrDeviceZone = {
    id() {
      try { return Intl.DateTimeFormat().resolvedOptions().timeZone || null; } catch { return null; }
    },
  };
})();
