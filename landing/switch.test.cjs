const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');
const html = read('switch.html');
const footer = (page) => page.slice(page.indexOf('<footer class="site-footer">'), page.indexOf('</footer>'));
const text = (s) => s.replace(/<[^>]+>/g, '').replaceAll('&quot;', '"').replaceAll('&#x27;', "'").replaceAll('&lt;', '<').replaceAll('&gt;', '>').replaceAll('&amp;', '&').trim();

test('the switching page has search metadata that fits, and is built and in the sitemap', () => {
  assert.ok(text(html.match(/<title>(.*?)<\/title>/)[1]).length <= 60, 'title is too long');
  assert.ok(text(html.match(/<meta name="description" content="(.*?)" \/>/)[1]).length <= 155, 'description is too long');
  assert.match(html, /<link rel="canonical" href="https:\/\/www.uncloud.life\/switch" \/>/);
  assert.match(html, /<meta property="og:url" content="https:\/\/www.uncloud.life\/switch" \/>/);
  assert.ok(read('public/sitemap.xml').includes('<loc>https://www.uncloud.life/switch</loc>'), 'sitemap lacks /switch');
  assert.ok(read('../src/homebase-web/vite.landing.config.ts').includes('"switch"'), "vite.landing.config.ts doesn't build switch");
});

test('its FAQ structured data says exactly what the page shows', () => {
  const ld = JSON.parse(html.match(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/)[1]);
  const faq = ld['@graph'].find((node) => node['@type'] === 'FAQPage');
  const shown = [...html.matchAll(/<details>\s*<summary><h3>(.*?)<\/h3>[\s\S]*?<\/summary>([\s\S]*?)<\/details>/g)].map(([, q, body]) => ({
    q: text(q),
    a: [...body.matchAll(/<p>([\s\S]*?)<\/p>/g)].map(([, p]) => text(p)).join(' '),
  }));
  assert.ok(shown.length > 0, 'the page shows no questions');
  assert.deepEqual(faq.mainEntity.map((e) => ({ q: e.name, a: e.acceptedAnswer.text })), shown);
});

test('each service links to its own page, and every link within the page has somewhere to go', () => {
  for (const [id, href] of [['dropbox', '/dropbox-alternative'], ['google', '/google-drive-alternative'], ['icloud', '/icloud-alternative'], ['slack', '/slack-alternative'], ['zoom', '/zoom-alternative'], ['other', '/onedrive-alternative']]) {
    const start = html.indexOf(`id="${id}"`);
    assert.ok(start > 0, `no #${id} section`);
    assert.ok(html.slice(start, html.indexOf('</section>', start)).includes(`href="${href}"`), `#${id} doesn't link to ${href}`);
  }
  for (const [, id] of html.matchAll(/href="#([^"]+)"/g)) assert.ok(html.includes(`id="${id}"`), `#${id} is linked but nothing has that id`);
});

test('the migration guides are built, indexed in the sitemap, and linked from the relevant pages', () => {
  const sitemap = read('public/sitemap.xml');
  const config = read('../src/homebase-web/vite.landing.config.ts');
  for (const [service, slug] of [['icloud', 'download-icloud-photos'], ['dropbox', 'leave-dropbox-without-losing-files']]) {
    const guide = read(`${slug}.html`);
    const url = `https://www.uncloud.life/${slug}`;
    assert.ok(guide.includes(`<link rel="canonical" href="${url}" />`));
    assert.ok(sitemap.includes(`<loc>${url}</loc>`));
    assert.ok(config.includes(`"${slug}"`));

    const href = `href="/${slug}"`;
    const section = html.indexOf(`id="${service}"`);
    assert.ok(section > 0);
    assert.ok(html.slice(section, html.indexOf('</section>', section)).includes(href));
    assert.ok(read(`${service}-alternative.html`).split('<footer')[0].includes(href));
    for (const [, id] of guide.matchAll(/href="#([^"]+)"/g)) assert.ok(guide.includes(`id="${id}"`), `#${id} is missing from ${slug}`);
  }
});

test('the page uses the shared header purchase link, and every full footer links to switching', async () => {
  assert.deepEqual([...html.matchAll(/<a [^>]*data-buy[^>]*>/g)].map(([tag]) => tag.match(/id="([^"]+)"/)[1]), []);
  assert.match(html, /class="header-cta" href="\/#early-access">Buy now/);
  assert.ok(footer(html).includes('<a href="/switch" aria-current="page">Switching to Uncloud</a>'), "the page's own footer doesn't mark it current");
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = {};
  for (const name of ['faq', 'hardware', 'help', 'privacy', 'terms', 'thanks']) pages[name] = read(`${name}.html`);
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, page] of Object.entries(pages)) assert.ok(footer(page).includes('<a href="/switch">Switching to Uncloud</a>'), `${name} footer lacks /switch`);
});
