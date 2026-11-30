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
})();
