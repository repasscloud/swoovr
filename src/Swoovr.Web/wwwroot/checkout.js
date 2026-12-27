// D572 (issue 792): shows Stripe's own payment form on the checkout page. Stripe's script is loaded only when the member goes on
// to pay, always from Stripe (never our own copy). Card details stay inside Stripe's frame. Answers "ready" or "failed".
window.swoovrCheckout = (() => {
  const source = 'https://js.stripe.com/endive/stripe.js';
  let form = null, loading = null;
  const load = () => loading ??= new Promise((resolve, reject) => {
    if (window.Stripe) { resolve(); return; }
    const script = document.createElement('script');
    script.src = source;
    script.onload = () => resolve();
    script.onerror = () => { loading = null; script.remove(); reject(new Error('stripe')); };
    document.head.appendChild(script);
  });
  const close = () => { form?.destroy(); form = null; };
  return {
    show: async (element, key, clientSecret) => {
      try {
        await load();
        close();
        form = await window.Stripe(key).createEmbeddedCheckoutPage({ fetchClientSecret: async () => clientSecret });
        form.mount(element);
        return 'ready';
      } catch { return 'failed'; }
    },
    close,
  };
})();
