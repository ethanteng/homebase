const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');
const page = read('backup-pricing.html');

test('every size costs $6 a month or $60 a year more than the one before', () => {
  const rows = [...page.matchAll(/<tr><th scope="row">(\d) TB<\/th><td>\$([\d.]+)<\/td><td>\$(\d+)<\/td><\/tr>/g)];
  assert.deepEqual(rows.map(([, size]) => Number(size)), [1, 2, 3, 4, 5]);
  for (const [, size, month, year] of rows) {
    assert.equal(month, (4.99 + 6 * (size - 1)).toFixed(2), `${size} TB monthly`);
    assert.equal(Number(year), 49 + 60 * (size - 1), `${size} TB annual`);
    // "2 months free, paid yearly" has to be true of every size.
    assert.ok(month * 12 - year >= month * 2, `${size} TB saves less than 2 months`);
  }
  assert.match(page, /<span>\$49 a year<\/span>/);
  assert.match(page, /name="description" content="[^"]*1 TB costs \$4\.99 a month or \$49 a year/);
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
