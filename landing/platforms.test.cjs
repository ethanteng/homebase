const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

// Market the supported Mac host and browser access without promising future platforms.
const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');

async function pages() {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const all = {};
  for (const name of ['index', 'faq', 'hardware', 'partners', 'partners-one-pager', 'privacy', 'terms', 'thanks']) all[name] = read(`${name}.html`);
  for (const slug of SLUGS) all[slug] = render(slug);
  return { all, SLUGS };
}

test('no page claims Windows or Linux support', async () => {
  const { all } = await pages();
  for (const [name, html] of Object.entries(all)) {
    assert.ok(!/linux/i.test(html), `${name} mentions Linux`);
    assert.ok(!/Mac, PC/.test(html), `${name} says "Mac, PC"`);
    for (const [, os] of html.matchAll(/"?operatingSystem"?: (\[[^\]]*\])/g))
      assert.deepEqual(JSON.parse(os), ['macOS'], `${name} structured data lists ${os}`);
  }
  assert.ok(!/linux|PC/i.test(read('social-card.svg').match(/<text[^>]*y="550"[^>]*>(.*?)<\/text>/)[1]), 'the social card lists PC or Linux');
});

test('the homepage and comparison pages describe the supported Mac host', async () => {
  const { all, SLUGS } = await pages();
  for (const name of ['index', ...SLUGS]) assert.match(all[name], /macOS 12 or later/i, name);
});

test('the FAQ and every comparison page answer the supported devices question', async () => {
  const { all, SLUGS } = await pages();
  for (const name of ['faq', ...SLUGS]) assert.ok(all[name].includes('What devices can I use with Uncloud?'), name);
});
