const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const home = fs.readFileSync(`${__dirname}/index.html`, 'utf8');
const cents = (text) => Math.round(Number(text.replace(/[$,]/g, '')) * 100);

test("the hero's yearly bills add up to the total it shows", () => {
  const panel = home.slice(home.indexOf('id="savings"'), home.indexOf('</section>', home.indexOf('id="savings"')));
  const body = panel.slice(panel.indexOf('<tbody>'), panel.indexOf('</tbody>'));
  const rows = [...body.matchAll(/<td>([^<]+)<\/td>/g)].map(([, amount]) => cents(amount));
  assert.equal(rows.length, 7, 'the example has seven plans');
  const total = panel.match(/<tr class="cost-total"><th scope="row">Every year<\/th><td>([^<]+)<\/td>/)[1];
  assert.equal(rows.reduce((sum, amount) => sum + amount, 0), cents(total));
});

test('every page that names Bitwarden says Uncloud isn’t affiliated with it', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = Object.fromEntries(fs.readdirSync(__dirname).filter((name) => name.endsWith('.html')).map((name) => [name, fs.readFileSync(`${__dirname}/${name}`, 'utf8')]));
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    if (html.includes('Bitwarden')) assert.ok(html.includes('Uncloud isn’t affiliated with Bitwarden.'), `${name} names Bitwarden without the disclaimer`);
  }
});
