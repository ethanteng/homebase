const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');
const page = read('backup-pricing.html');

test('every size costs $6 a month or $60 a year more than the one before', () => {
  const rows = [...page.matchAll(/<tr><th scope="row">(\d) TB<\/th><td>\$([\d.]+)<\/td><td>\$(\d+)<\/td><\/tr>/g)];
  assert.deepEqual(rows.map(([, size]) => Number(size)), [1, 2, 3, 4, 5]);
  for (const [, size, month, year] of rows) {
    assert.equal(Number(month), 5 + 6 * (size - 1), `${size} TB monthly`);
    assert.equal(Number(year), 49 + 60 * (size - 1), `${size} TB annual`);
    // "2 months free, paid yearly" has to be true of every size.
    assert.ok(month * 12 - year >= month * 2, `${size} TB saves less than 2 months`);
  }
  assert.match(page, /<span>\$49 a year<\/span>/);
  assert.match(page, /name="description" content="[^"]*1 TB costs \$5 a month or \$49 a year/);
});

test('bigger households are asked to get in touch, and nothing is sold as unlimited', () => {
  assert.match(page, /Need more than 5 TB\? <a href="mailto:hello@uncloud\.life\?subject=[^"]+">Contact us<\/a>/);
  assert.doesNotMatch(page, /unlimited/i);
});

test('the price list says backup needs Uncloud and gives its price', () => {
  assert.match(page, /Needs Uncloud, \$99 once\./);
});

test('the price list is built, canonical and in the sitemap, and its links lead somewhere', () => {
  assert.ok(page.includes('<link rel="canonical" href="https://www.uncloud.life/backup-pricing" />'));
  assert.ok(read('public/sitemap.xml').includes('<loc>https://www.uncloud.life/backup-pricing</loc>'));
  assert.ok(read('../src/homebase-web/vite.landing.config.ts').includes('"backup-pricing"'));
  assert.ok(page.match(/<title>(.*?)<\/title>/)[1].length <= 60);
  assert.ok(page.match(/<meta name="description" content="(.*?)" \/>/)[1].length <= 155);
  for (const [, path, id] of page.matchAll(/<a [^>]*href="\/([a-z-]*)(?:#([a-z-]+))?"/g)) {
    const target = read(`${path || 'index'}.html`);
    if (id) assert.ok(target.includes(`id="${id}"`), `/${path}#${id}`);
  }
  for (const [, file] of page.matchAll(/src="\.\/(screens\/[^"]+)"/g)) assert.ok(fs.existsSync(`${__dirname}/${file}`), file);
});

test('"Add backup" sends a size and how to pay to the checkout, and works without JavaScript', () => {
  const dialog = page.match(/<dialog class="add-backup"[\s\S]*?<\/dialog>/)[0];
  assert.match(page, /<a class="home-button" id="add-backup" href="\/help\/backup#offsite-backup">Add backup<\/a>/);
  assert.match(dialog, /<form action="\/backup-checkout" method="post">/);
  assert.match(dialog, /name="tb" value="1"/);
  assert.match(dialog, /name="billed" value="month"/);
  assert.match(dialog, /name="billed" value="year" checked/);
  assert.match(dialog, /<strong>\$49 a year<\/strong>/);
  const { rewrites } = JSON.parse(read('../vercel.json'));
  const to = (source) => rewrites.find((rewrite) => rewrite.source === source)?.destination;
  assert.equal(to('/backup-checkout'), 'https://backup.uncloud.life/api/checkout/start');
  assert.equal(to('/backup-code'), 'https://backup.uncloud.life/api/checkout/code');
  assert.match(read('public/robots.txt'), /^Disallow: \/backup-checkout$/m);
});

test('the service sells the sizes the page lists, and brings buyers back to a page that is built', () => {
  const plans = read('../services/backup/lib/plans.mjs');
  const sizes = [...page.matchAll(/<th scope="row">(\d) TB<\/th>/g)];
  assert.equal(Number(plans.match(/LARGEST_TB = (\d+)/)[1]), sizes.length);
  assert.ok(plans.includes('/backup-ready?session={CHECKOUT_SESSION_ID}'));
  assert.ok(read('../src/homebase-web/vite.landing.config.ts').includes('"backup-ready"'));
});

test('the page after paying is kept out of search and measurement, since its address finds the code', () => {
  const ready = read('backup-ready.html');
  assert.match(ready, /<meta name="robots" content="noindex" \/>/);
  assert.match(ready, /<meta name="referrer" content="no-referrer" \/>/);
  assert.doesNotMatch(ready, /googletagmanager|dataLayer|main\.js/);
  assert.ok(!read('public/sitemap.xml').includes('/backup-ready'));
});
