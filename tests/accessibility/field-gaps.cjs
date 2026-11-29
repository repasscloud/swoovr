// Owner (UAT, issues 637, 639, 640): form fields never touch. Browser-evaluated with the form's selector: every pair of
// visible fields (.field boxes, fieldsets, option tiles and the form's buttons) has at least `min` px between them, across
// or down. Returns the pairs that are closer, as text; an empty list passes.
module.exports = ([form, min = 8]) => {
  const root = document.querySelector(form);
  if (!root) return [`no ${form}`];
  const shown = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden'; };
  const name = e => (e.querySelector('label, legend')?.textContent || e.textContent || e.tagName).trim().replace(/\s+/g, ' ').slice(0, 30);
  const boxes = [...root.querySelectorAll('.field, fieldset, .option, button')].filter(shown)
    .filter(e => !e.closest('.option') || e.matches('.option'));
  const out = [];
  for (let i = 0; i < boxes.length; i++) for (let j = i + 1; j < boxes.length; j++) {
    const [a, b] = [boxes[i], boxes[j]];
    if (a.contains(b) || b.contains(a)) continue;
    const r = a.getBoundingClientRect(), q = b.getBoundingClientRect();
    const gap = Math.max(q.left - r.right, r.left - q.right, q.top - r.bottom, r.top - q.bottom);
    if (gap < min) out.push(`${Math.round(gap)}px "${name(a)}" | "${name(b)}"`);
  }
  return out;
};
