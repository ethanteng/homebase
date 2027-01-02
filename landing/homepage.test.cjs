const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const home = fs.readFileSync(`${__dirname}/index.html`, 'utf8');

test('the homepage leads with the three stories and places the extras before setup', () => {
  const order = ['hero-heading', 'storage-heading', 'passwords-heading', 'email-heading', 'extras-heading', 'founder-heading', 'pricing-heading'];
  let last = -1;
  for (const id of order) {
    const current = home.indexOf(`id="${id}"`);
    assert.ok(current > last, `${id} is missing or out of order`);
    last = current;
  }
  assert.match(home, /macOS 12 or later/);
});

test('the email page says mail is removed from a provider only after a backup', () => {
  // The homepage mentions removing mail without the condition, so its fuller page has to carry it.
  const email = fs.readFileSync(`${__dirname}/email.html`, 'utf8');
  assert.match(home, /remove older messages from your provider/);
  assert.match(email, /requires optional offsite backup with IDrive to be enabled and successful/);
});

test('homepage photos and product captures are local and have intrinsic dimensions', () => {
  const images = [...home.matchAll(/<img[^>]+src="\.\/(screens\/[^"]+)"[^>]*>/g)];
  const files = new Set(images.map(([, file]) => file));
  for (const file of ['home-album/hero.webp', 'home-album/family.webp', 'home-album/shelf.webp', 'bitwarden-desktop.png', 'home-album/email-window.webp', 'booking-phone.webp']) {
    assert.ok(files.has(`screens/${file}`), file);
  }
  for (const [tag, file] of images) {
    const bytes = fs.readFileSync(`${__dirname}/${file}`);
    assert.match(tag, /width="\d+" height="\d+"/, file);
    if (file.endsWith('.webp')) {
      assert.equal(bytes.toString('ascii', 0, 4), 'RIFF', file);
      assert.equal(bytes.toString('ascii', 8, 12), 'WEBP', file);
    } else {
      assert.equal(bytes.toString('hex', 0, 8), '89504e470d0a1a0a', file);
    }
  }
});

test('the hero shows everything Uncloud keeps, each linked to its section', () => {
  const dock = home.slice(home.indexOf('class="hero-dock"'), home.indexOf('</ul>', home.indexOf('class="hero-dock"')));
  const links = [...dock.matchAll(/<a href="#([^"]+)"><img src="\.\/(icons\/dock\/[^"]+\.svg)" alt="" width="56" height="56" \/>([^<]+)<\/a>/g)];
  assert.deepEqual(links.map(([, , , name]) => name), ['Files', 'Photos', 'Passwords', 'Email', 'Calendar', 'Booking links', 'Notes &amp; To-do lists', 'Chat', 'Video calls']);
  for (const [, id, icon] of links) {
    assert.equal(home.split(`id="${id}"`).length, 2, id);
    assert.ok(fs.existsSync(`${__dirname}/${icon}`), icon);
  }
});

test('homepage links point to local supporting routes and existing checkout anchors', () => {
  for (const [, path] of home.matchAll(/<a [^>]*href="\/([a-z-]+)"/g)) {
    if (path === 'buy') continue;
    assert.ok(fs.existsSync(`${__dirname}/${path}.html`), path);
  }
  for (const id of ['pricing', 'early-access', 'founder-heading']) {
    assert.equal(home.split(`id="${id}"`).length, 2, id);
  }
  for (const [, id] of home.matchAll(/href="#([^"]+)"/g)) {
    assert.ok(home.includes(`id="${id}"`), id);
  }
});

test('dedicated pages that name Bitwarden retain the affiliation disclaimer', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = Object.fromEntries(fs.readdirSync(__dirname).filter((name) => name.endsWith('.html')).map((name) => [name, fs.readFileSync(`${__dirname}/${name}`, 'utf8')]));
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    if (name !== 'index.html' && html.includes('Bitwarden')) assert.ok(html.includes('Uncloud isn’t affiliated with Bitwarden.'), `${name} names Bitwarden without the disclaimer`);
  }
});
