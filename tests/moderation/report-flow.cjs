// Issue 819: the report dialog has three steps (reason, details, block and send). Suites file a report through them with
// this helper instead of repeating the clicks. `reason` is a category id, or a number for the nth reason (0-based).
async function fileReport(page, { scope = '', reason, text, block = false, keyboard = false } = {}) {
  const at = selector => `${scope} ${selector}`.trim();
  await page.waitForSelector(at('[data-report-step="1"] [data-report-category]'));
  const pick = typeof reason === 'number' ? page.locator(at('[data-report-category]')).nth(reason) : page.locator(at(`[data-report-category="${reason}"]`));
  await pick.click();
  await page.waitForSelector(at('[data-report-step="2"]'));
  if (text !== undefined) await page.fill(at('#report-text'), text);
  await page.click(at('[data-report-next]'));
  await page.waitForSelector(at('[data-report-step="3"]'));
  if (block) await page.check(at('[data-report-block]'));
  if (keyboard) { await page.focus(at('[data-report-send]')); await page.keyboard.press('Enter'); }
  else await page.click(at('[data-report-send]'));
}
module.exports = { fileReport };
