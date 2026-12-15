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
  const card = read('social-card.svg');
  assert.ok(!/linux|windows|\bPC\b/i.test(card), 'the social card lists another platform');
  // What the card says is what's read out for it, on every page it's on.
  const said = card.match(/aria-label="([^"]+)"/)[1];
  for (const [name, html] of Object.entries(all))
    for (const [, alt] of html.matchAll(/image:alt" content="([^"]*)"/g)) assert.equal(alt, said, `${name} describes another social card`);
});

test('the homepage and comparison pages describe the supported Mac host', async () => {
  const { all, SLUGS } = await pages();
  for (const name of ['index', ...SLUGS]) assert.match(all[name], /macOS 12 or later/i, name);
});

test('the FAQ and every comparison page answer the supported devices question', async () => {
  const { all, SLUGS } = await pages();
  for (const name of ['faq', ...SLUGS]) assert.ok(all[name].includes('What devices can I use with Uncloud?'), name);
});
