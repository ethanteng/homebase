const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const home = fs.readFileSync(`${__dirname}/index.html`, 'utf8');
test("subscription options use the documented prices and start unselected", () => {
  const panel = home.slice(home.indexOf('id="savings"'), home.indexOf('</section>', home.indexOf('id="savings"')));
  const rows = [...panel.matchAll(/<input type="checkbox" name="subscription" value="([^"]+)" data-annual-cents="(\d+)"\s*\/>/g)];
  assert.deepEqual(Object.fromEntries(rows.map(([, key, annual]) => [key, Number(annual)])), {
    dropbox: 23988, drive: 2388, icloud: 3588, onedrive: 2388,
    evernote: 17988, notion: 12000, "1password": 7188, lastpass: 4800,
  });
  for (const [tag] of panel.matchAll(/<input[^>]*>/g)) assert.doesNotMatch(tag, /\bchecked\b/);
  assert.doesNotMatch(panel, /id="monthly-spend"|\$695/);
  assert.match(panel, /id="savings-total"/);
  assert.match(panel, /id="savings-clear"/);
});

test('every page that names Bitwarden says Uncloud isn’t affiliated with it', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = Object.fromEntries(fs.readdirSync(__dirname).filter((name) => name.endsWith('.html')).map((name) => [name, fs.readFileSync(`${__dirname}/${name}`, 'utf8')]));
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    if (html.includes('Bitwarden')) assert.ok(html.includes('Uncloud isn’t affiliated with Bitwarden.'), `${name} names Bitwarden without the disclaimer`);
  }
});

test("first visit keeps the homepage short with the savings calculator expanded", () => {
  const main=home.slice(home.indexOf('<main id="main">'),home.indexOf("</main>"));
  assert.ok(main.includes('<details class="scan-disclosure savings-disclosure" id="savings-disclosure" open>'));
  assert.ok(!main.includes('id="household-heading"')&&!main.includes('id="founder-heading"'));
  assert.ok(!main.includes('class="pc-overview-table"'));
  assert.ok(main.indexOf('class="scan-hero-price"')<main.indexOf('id="tour"'));
  assert.ok(main.includes('href="/backup"'));
  assert.ok(main.includes('id="early-access"'));
  assert.ok(main.includes('href="/video"'));
});

test("homepage has a restrained action hierarchy and one late backup explanation", () => {
  const main=home.slice(home.indexOf("<main"),home.indexOf("</main>"));
  const section=(id)=>main.slice(main.indexOf(id),main.indexOf("</section>",main.indexOf(id)));
  assert.equal((section('id="tour"').match(/<a /g)||[]).length,1,"one product-tour link");
  assert.equal((section('id="how"').match(/<a /g)||[]).length,1,"one setup link");
  assert.equal((main.match(/href="\/backup"/g)||[]).length,1,"one backup link");
  assert.ok(main.indexOf('id="how"')<main.indexOf('class="backup-reassurance"'));
  assert.doesNotMatch(main,/scan-end-links|backup-hero-link|savings-pricing-link/);
});

test("the homepage hero has one prominent purchase button and an understated product-tour link", () => {
  const hero=home.slice(home.indexOf('<section class="hero scan-hero"'),home.indexOf('<figure class="household scan-household"'));
  assert.match(hero, /id="buy-hero" href="\/buy" rel="nofollow" data-buy>Buy now/);
  assert.match(hero, /class="hero-demo-link" href="#tour"/);
  assert.doesNotMatch(hero, /class="pc-button"/);
  assert.equal((hero.match(/data-buy>/g)||[]).length,1);
});
