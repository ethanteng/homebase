const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');
const footer = (html) => html.slice(html.indexOf('<footer class="site-footer">'), html.indexOf('</footer>'));

test('the help page is canonical at /help, built, and in the sitemap', () => {
  const html = read('help.html');
  const vite = fs.readFileSync(`${__dirname}/../src/homebase-web/vite.landing.config.ts`, 'utf8');
  assert.match(html, /<link rel="canonical" href="https:\/\/www.uncloud.life\/help" \/>/);
  assert.match(html, /<meta property="og:url" content="https:\/\/www.uncloud.life\/help" \/>/);
  assert.ok(html.match(/<title>(.*?)<\/title>/)[1].length <= 60, 'help title is too long');
  assert.ok(html.match(/<meta name="description" content="(.*?)" \/>/)[1].length <= 155, 'help description is too long');
  assert.match(footer(html), /<a class="partners-link" href="\/help" aria-current="page">Help<\/a>/);
  assert.ok(read('public/sitemap.xml').includes('<loc>https://www.uncloud.life/help</loc>'), 'sitemap lacks /help');
  assert.ok(vite.includes('"help"'), "vite.landing.config.ts doesn't build help");
});

test('every page with the full footer links to the help page', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = {};
  for (const name of ['index', 'faq', 'hardware', 'privacy', 'terms']) pages[name] = read(`${name}.html`);
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages))
    assert.match(footer(html), /<a class="partners-link" href="\/help">Help<\/a>/, `${name} footer lacks /help`);
});

// Every name the guide had when it was one page. Emails, the Mac app and people's bookmarks still use them.
const BEFORE = `
  how-it-works set-up what-you-need get-the-app set-up-host create-account stay-on access-anywhere next-steps
  people add-person manage-people sign-in iphone photo-backup home files organize trash notes to-dos add-files
  from-device from-host from-dropbox from-icloud from-google exports-good-to-know from-evernote from-notion
  from-others sync connect-mac what-syncs menu-bar sync-good-to-know linux windows-linux share-here
  shared-with-me share-here-good-to-know share make-link manage-links comments links-good-to-know passwords
  passwords-on passwords-account passwords-forgotten passwords-import passwords-household passwords-people
  emails emails-on emails-connect emails-everyday emails-clear calendar calendar-on calendar-events
  calendar-connect booking chats chats-start chats-replies chats-invite chats-tags chats-spaces chats-close
  chats-admins calls calls-on calls-start calls-rooms calls-events calls-guests connected-apps settings
  overview-settings storage-settings backup-settings access-settings passwords-settings chat-settings
  calls-settings mail-settings apps-settings host-menu add-drive update backup offsite-backup privacy
  troubleshooting install-code
`.trim().split(/\s+/);

test('every help page is generated, canonical, built and in the sitemap, and fits in search results', async () => {
  const { HELP_PAGES, rendered } = await import('./help-pages.mjs');
  const vite = fs.readFileSync(`${__dirname}/../src/homebase-web/vite.landing.config.ts`, 'utf8');
  const sitemap = read('public/sitemap.xml');
  const hub = read('help.html');
  assert.ok(vite.includes('...HELP_PAGES'), "vite.landing.config.ts doesn't build the help pages");
  for (const [name, html] of Object.entries(rendered())) assert.equal(read(`${name}.html`), html, `${name}.html is stale: run node landing/help-pages.mjs`);
  const titles = new Set();
  for (const name of HELP_PAGES) {
    const html = read(`${name}.html`);
    assert.ok(html.includes(`<link rel="canonical" href="https://www.uncloud.life/${name}" />`), `${name} isn't canonical`);
    assert.ok(sitemap.includes(`<loc>https://www.uncloud.life/${name}</loc>`), `sitemap lacks ${name}`);
    assert.ok(hub.includes(`<a href="/${name}">`), `/help doesn't list ${name}`);
    const title = html.match(/<title>(.*?)<\/title>/)[1];
    titles.add(title);
    assert.ok(title.length <= 60, `${name} title is too long`);
    assert.ok(html.match(/<meta name="description" content="(.+?)" \/>/)[1].length <= 155, `${name} description is missing or too long`);
    assert.equal(html.match(/<h1>/g).length, 1, `${name} has more than one title`);
  }
  assert.equal(titles.size, HELP_PAGES.length, 'two help pages have the same title');
  // A page left behind by a subject that was renamed would still be built by nothing and read by nobody.
  const kept = fs.readdirSync(`${__dirname}/help`).filter((name) => name.endsWith('.html')).map((name) => `help/${name.slice(0, -5)}`);
  assert.deepEqual(kept.sort(), [...HELP_PAGES].sort());
  const topics = fs.readdirSync(`${__dirname}/help-topics`).map((name) => `help/${name.slice(0, -5)}`);
  assert.deepEqual(topics.sort(), [...HELP_PAGES].sort());
});

test('every screenshot the help pages show exists, and every link into them leads somewhere', async () => {
  const { HELP_PAGES } = await import('./help-pages.mjs');
  let images = 0;
  for (const name of HELP_PAGES) {
    const html = read(`${name}.html`);
    for (const [, image] of html.matchAll(/<img src="\.\/([^"]+)"/g)) {
      images += 1;
      assert.ok(fs.existsSync(`${__dirname}/help/${image}`), `${image} is missing`);
    }
    const ids = [...html.matchAll(/\sid="([^"]+)"/g)].map((match) => match[1]);
    assert.equal(new Set(ids).size, ids.length, `${name} has two things with one id`);
  }
  assert.ok(images > 0, 'the help pages show no screenshots');
  const every = ['', 'help/'].flatMap((folder) => fs.readdirSync(`${__dirname}/${folder}`).filter((name) => name.endsWith('.html')).map((name) => folder + name));
  for (const from of every)
    for (const [, to, id] of read(from).matchAll(/href="(?:(\/help(?:\/[a-z-]+)?))?(?:#([^"]+))?"/g)) {
      if (!to && !from.startsWith('help')) continue;
      const target = to ? `${to.slice(1)}.html` : from;
      assert.ok(fs.existsSync(`${__dirname}/${target}`), `${from} links to ${to}, which isn't there`);
      if (id) assert.ok(read(target).includes(` id="${id}"`), `${from} links to ${to ?? ''}#${id}, which isn't there`);
    }
});

test('links from when the guide was one page still lead to what they named', async () => {
  const { places } = await import('./help-pages.mjs');
  const hub = read('help.html');
  const forward = hub.match(/<script>\s*(\(function \(\) \{\s*var places[\s\S]*?)<\/script>/)[1];
  // It goes before the measurement, so somebody on their way through isn't counted as having read /help.
  assert.ok(hub.indexOf('var places') < hub.indexOf('googletagmanager'));
  const open = (hash, search = '') => {
    let went = null;
    new Function('location', 'addEventListener', forward)({ hash, search, replace: (to) => { went = to; } }, () => {});
    return went;
  };
  for (const id of BEFORE) {
    assert.ok(places()[id], `/help#${id} leads nowhere`);
    assert.equal(open(`#${id}`), places()[id]);
  }
  assert.equal(open('#offsite-backup', '?utm_source=email'), '/help/backup?utm_source=email#offsite-backup');
  for (const hash of ['', '#', '#main', '#constructor']) assert.equal(open(hash), null);
});

test('the AI apps page that became part of Settings still leads there, and both say no AI runs by default', () => {
  const { redirects } = JSON.parse(fs.readFileSync(`${__dirname}/../vercel.json`, 'utf8'));
  const moved = redirects.find((one) => one.source === '/help/connected-apps');
  assert.equal(moved?.destination, '/help/settings#connected-apps');
  const settings = read('help/settings.html');
  const section = settings.slice(settings.indexOf('<h2 id="connected-apps">'));
  assert.match(section, /^<h2 id="connected-apps">Connecting your LLM<\/h2>\s*<p class="note"><strong>By default, there is NO AI looking at your data/);
  assert.match(read('help/openclaw.html'), /By default, there is NO AI running on your data/);
});

test('no page header links to GitHub, and the help guide keeps its Mac downloads', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const header = (html) => html.slice(html.indexOf('<header class="site-header">'), html.indexOf('</header>'));
  const pages = {};
  for (const name of ['index', 'faq', 'help', 'hardware', 'privacy', 'terms', 'thanks']) pages[name] = read(`${name}.html`);
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    assert.ok(html.includes('<header class="site-header">'), `${name} has no site header`);
    assert.ok(!header(html).includes('github.com'), `${name} header links to GitHub`);
  }
  const help = read('help/set-up.html');
  for (const dmg of ['Uncloud-osx-arm64.dmg', 'Uncloud-osx-x64.dmg'])
    assert.ok(help.includes(`https://github.com/ethanteng/homebase/releases/download/mac-latest/${dmg}`), `help page lacks ${dmg}`);
  // The purchase email (api/stripe-webhook.js) sends the same files.
  const { DOWNLOADS } = require('../api/stripe-webhook.js');
  for (const link of Object.values(DOWNLOADS)) assert.ok(help.includes(`href="${link}"`), `help page and purchase email disagree on ${link}`);
});

test('the help guide and thank-you page link the iPhone app and show the same QR code as the purchase email', () => {
  const { APP_STORE_URL, APP_STORE_QR } = require('../api/stripe-webhook.js');
  for (const name of ['help/iphone', 'thanks']) {
    const html = read(`${name}.html`);
    assert.ok(html.includes(`href="${APP_STORE_URL}"`), `${name} lacks the App Store link`);
    assert.ok(html.includes(`<img src="${new URL(APP_STORE_QR).pathname}"`), `${name} lacks the QR code`);
  }
});

test('every help page has the chat, which knows the guide and FAQ as they are now', async () => {
  const { HELP_PAGES, guide, guideJson } = await import('./help-pages.mjs');
  const { QUESTIONS } = await import('./faq-questions.mjs');
  assert.equal(read('help-guide.json'), guideJson(), 'help-guide.json is stale: run node landing/help-pages.mjs');
  for (const name of ['help', ...HELP_PAGES]) assert.match(read(`${name}.html`), /<script type="module" src="\.\.?\/help-chat\.js"><\/script>/, `${name} lacks the chat`);
  const { guide: text, faq, titles } = guide();
  for (const words of [text, faq]) assert.doesNotMatch(words, /<\/?[a-z]+[ >]|&[a-z]+;|undefined/, 'the chat reads HTML');
  for (const { q } of QUESTIONS) assert.ok(faq.includes(`### ${q} [/faq]`), `the chat doesn't know "${q}"`);
  // Each place an answer can lead to is there.
  for (const place of Object.keys(titles)) {
    const [page, id] = place.slice(1).split('#');
    assert.ok(!id || read(`${page}.html`).includes(` id="${id}"`), `${place} isn't there`);
    assert.ok(titles[place], `${place} has no name`);
  }
});

test('the privacy policy says who answers questions on the help pages', () => {
  const privacy = read('privacy.html');
  assert.match(privacy, /<strong>Questions on our help pages\.<\/strong>.*Anthropic/);
  assert.match(privacy, /service providers named in this policy.*Anthropic/);
});
