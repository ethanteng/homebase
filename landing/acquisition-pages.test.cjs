const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const load = () => import('./acquisition-pages.mjs');
// The id of each buy button, in page order; every one must start the checkout at /buy.
const buyIds = (html) => [...html.matchAll(/<a [^>]*data-buy[^>]*>/g)].map(([tag]) => {
  assert.ok(tag.includes('href="/buy"'), tag);
  return tag.match(/id="([^"]+)"/)[1];
});
const dollars = (cents) => '$' + (cents / 100).toLocaleString('en-US', { minimumFractionDigits: 2 });

test('each generated page matches acquisition-pages.mjs (rerun it after editing the copy)', async () => {
  const { SLUGS, render, file } = await load();
  for (const slug of SLUGS) assert.equal(fs.readFileSync(file(slug), 'utf8'), render(slug), `${slug}.html is stale`);
});

test('titles and descriptions fit in search results', async () => {
  const { PAGES } = await load();
  for (const [slug, p] of Object.entries(PAGES)) {
    assert.ok(p.title.length <= 60, `${slug} title is ${p.title.length} characters`);
    assert.ok(p.description.length <= 155, `${slug} description is ${p.description.length} characters`);
  }
});

test('each page is canonical at its own clean URL, with valid FAQ structured data', async () => {
  const { SLUGS, PAGES, render } = await load();
  for (const slug of SLUGS) {
    const html = render(slug);
    assert.match(html, new RegExp(`<link rel="canonical" href="https://www.uncloud.life/${slug}" />`));
    assert.match(html, new RegExp(`<meta property="og:url" content="https://www.uncloud.life/${slug}" />`));
    const ld = JSON.parse(html.match(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/)[1]);
    const faq = ld['@graph'].find((node) => node['@type'] === 'FAQPage');
    assert.deepEqual(faq.mainEntity.map((q) => q.name), PAGES[slug].faq.map((f) => f.q));
    assert.deepEqual(buyIds(html), ['buy-hero'], `${slug} has one purchase CTA, in the opening hero`);
    assert.doesNotMatch(html,/scan-acq-buy|class="backup-hero-link"|class="backup-reassurance"/);
  }
});

test('the homepage links to the comparison directory, and the sitemap lists comparison pages', async () => {
  const { SLUGS, render } = await load();
  const home = fs.readFileSync(__dirname + '/index.html', 'utf8');
  const sitemap = fs.readFileSync(__dirname + '/public/sitemap.xml', 'utf8');
  assert.match(home, /href="\/compare"/);
  const directory = fs.readFileSync(__dirname + '/compare.html', 'utf8');
  for (const slug of SLUGS) {
    assert.ok(sitemap.includes(`<loc>https://www.uncloud.life/${slug}</loc>`), `sitemap lacks ${slug}`);
    assert.ok(directory.includes(`href="/${slug}"`), `comparison directory lacks ${slug}`);
    for (const other of SLUGS) assert.ok(render(other).includes(`href="/${slug}"`), `${other} lacks ${slug}`);
  }
});

test('price comparisons add up from the monthly price', async () => {
  const { PAGES } = await load();
  for (const [slug, p] of Object.entries(PAGES)) {
    if (!p.monthly) continue;
    const year = p.monthly * 12;
    assert.deepEqual(p.cmp.rows.map((r) => r.a), [year, year * 3, year * 5].map(dollars), slug);
    assert.equal(p.cmp.boxBig, dollars(year * 5 - 9900), slug);
  }
});

test('the homepage and every acquisition page link to /partners in the footer', async () => {
  const { SLUGS, render } = await load();
  const footer = (html) => html.slice(html.indexOf('<footer class="site-footer">'));
  const home = fs.readFileSync(__dirname + '/index.html', 'utf8');
  assert.ok(footer(home).includes('href="/partners">Partners</a>'), 'homepage footer lacks /partners');
  for (const slug of SLUGS) assert.ok(footer(render(slug)).includes('href="/partners">For Partners</a>'), `${slug} footer lacks /partners`);
});

test('the homepage links directly to checkout; FAQ and hardware use the shared header', () => {
  const read = (name) => fs.readFileSync(`${__dirname}/${name}.html`, 'utf8');
  assert.deepEqual(buyIds(read('index')), ['buy-hero', 'buy-middle', 'buy-pricing']);
  assert.deepEqual(buyIds(read('faq')), []);
  assert.match(read('faq'), /class="header-cta" href="\/#early-access">Buy now/);
  assert.deepEqual(buyIds(read('hardware')), []);
  assert.match(read('hardware'), /class="header-cta" href="\/#early-access">Buy now/);
  for (const name of ['index', 'faq', 'hardware']) assert.ok(!read(name).includes('buymeacoffee.com'), `${name} still links the old reservation`);
});

test('pages advertise $99 and their expected checkout labels', async () => {
  const { SLUGS, render } = await load();
  const pages = {};
  for (const name of ['index', 'faq', 'hardware', 'help', 'privacy', 'terms', 'thanks', 'partners']) pages[name] = fs.readFileSync(`${__dirname}/${name}.html`, 'utf8');
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    assert.ok(!html.includes('$79'), `${name} still mentions $79`);
    const labels = [...html.matchAll(/data-buy>([^<]*)</g)].map(([, label]) => label);
    if (name === 'index') assert.deepEqual(labels, ['Get Uncloud', 'Buy Uncloud for $99', 'Buy Uncloud for $99']);
    else for (const label of labels) assert.equal(label, 'Buy now', name);
  }
});

test('comparison pages lead with a clear headline, early purchase CTA, and matched competitor trade-offs', async () => {
  const {SLUGS,PAGES,render}=await load();
  for(const slug of SLUGS){
    const html=render(slug), p=PAGES[slug];
    assert.ok(p.h1a.includes(p.comparison.name) || slug === "google-drive-alternative" && p.h1a.includes("Google") || slug === "onedrive-alternative" && p.h1a.includes("Microsoft 365"),slug);
    assert.match(p.h1b,/^Uncloud\b/,slug);
    assert.ok(html.includes('Uncloud vs. '+p.comparison.name),slug);
    const cards=[...html.matchAll(/<article class="comparison-contrast-card">([\s\S]*?)<\/article>/g)];
    assert.equal(cards.length,3,slug);
    for(const [,card] of cards){
      assert.ok(card.indexOf('class="comparison-contrast-other"') < card.indexOf('class="comparison-contrast-ours"'),slug);
      assert.ok(card.includes(p.comparison.name),slug);
      assert.match(card,/<p class="comparison-contrast-label">Uncloud<\/p>/,slug);
    }
    assert.ok(html.indexOf('class="hero-description"') < html.indexOf('id="buy-hero"'),slug);
    assert.ok(html.indexOf('id="buy-hero"') < html.indexOf('class="comparison-contrast-grid"'),slug);
    assert.ok(p.comparison.sources.length>0,slug);
    for(const [,table] of html.matchAll(/<table class="cost-table comparison-table[^"]*">([\s\S]*?)<\/table>/g)){
      assert.ok(table.indexOf('class="comparison-ours" scope="col"') < table.indexOf('class="comparison-other" scope="col"'),slug);
      assert.match(table, /class="comparison-ours"/,slug);
    }
    if(p.monthly){
      assert.match(html,/Potential savings over 5 years/,slug);
      assert.match(html,/class="comparison-bar-row comparison-bar-row--ours"/,slug);
      assert.match(html,/assuming you can cancel the plan/,slug);
    }else{
      assert.doesNotMatch(html,/class="comparison-saving"/,slug);
    }
  }
});

test('comparison pages keep detailed comparisons and migration steps available on demand', async () => {
  const {SLUGS,render}=await load();
  for(const slug of SLUGS){
    const html=render(slug);
    assert.match(html,/class="scan-disclosure">\s*<summary><span><strong>See the full comparison/);
    assert.match(html,/class="scan-switch-detail"/);
    assert.doesNotMatch(html,/<iframe/);
  }
});
