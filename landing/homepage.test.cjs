const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const home = fs.readFileSync(`${__dirname}/index.html`, 'utf8');
test("subscription options use the documented prices and start with only Dropbox selected", () => {
  const panel = home.slice(home.indexOf('id="savings"'), home.indexOf('</section>', home.indexOf('id="savings"')));
  const rows = [...panel.matchAll(/<input type="checkbox" name="subscription" value="([^"]+)" data-annual-cents="(\d+)"(?:\s+checked)?\s*\/>/g)];
  assert.deepEqual(Object.fromEntries(rows.map(([, key, annual]) => [key, Number(annual)])), {
    dropbox: 23988, drive: 2388, icloud: 3588, onedrive: 2388,
    evernote: 17988, notion: 12000, "1password": 7188, lastpass: 4800, calendly: 12000,
  });
  const checked=[...panel.matchAll(/<input[^>]*\bchecked\b[^>]*>/g)].map(([tag])=>tag.match(/value="([^"]+)"/)?.[1]);
  assert.deepEqual(checked,["dropbox"]);
  assert.match(panel,/id="savings-period" class="savings-result-label">You could save<\/p>/);
  assert.match(panel,/id="savings-total" class="savings-total" data-result="saving">\$620\.64/);
  assert.match(panel,/<p class="savings-horizon">over 3 years<\/p>/);
  assert.ok(panel.indexOf('id="savings-total"')<panel.indexOf('class="savings-result-brand"'));
  assert.doesNotMatch(panel,/Break even in about|id="savings-message"/);
  assert.doesNotMatch(panel, /id="monthly-spend"|\$695/);
  assert.match(panel, /id="savings-total"/);
  assert.match(panel, /id="savings-clear"/);
});

test('dedicated pages that name Bitwarden retain the affiliation disclaimer', async () => {
  const { SLUGS, render } = await import('./acquisition-pages.mjs');
  const pages = Object.fromEntries(fs.readdirSync(__dirname).filter((name) => name.endsWith('.html')).map((name) => [name, fs.readFileSync(`${__dirname}/${name}`, 'utf8')]));
  for (const slug of SLUGS) pages[slug] = render(slug);
  for (const [name, html] of Object.entries(pages)) {
    if (name !== 'index.html' && html.includes('Bitwarden')) assert.ok(html.includes('Uncloud isn’t affiliated with Bitwarden.'), `${name} names Bitwarden without the disclaimer`);
  }
});

test("first visit keeps the homepage short with the savings calculator expanded", () => {
  const main=home.slice(home.indexOf('<main id="main">'),home.indexOf("</main>"));
  assert.ok(main.includes('<details class="scan-disclosure savings-disclosure" id="savings-disclosure" open>'));
  assert.ok(!main.includes('id="household-heading"')&&main.includes('id="founder-heading"'));
  assert.ok(main.includes('id="problem-heading"'));
  assert.ok(!main.includes('class="pc-overview-table"'));
  assert.ok(main.indexOf('class="hero-price scan-hero-price"')<main.indexOf('id="tour"'));
  assert.ok(main.includes('href="/backup"'));
  assert.ok(main.includes('id="early-access"'));
  assert.doesNotMatch(main,/Watch the demo|href="\/video"/);
});

test("homepage has a restrained action hierarchy and one late backup explanation", () => {
  const main=home.slice(home.indexOf("<main"),home.indexOf("</main>"));
  const section=(id)=>main.slice(main.indexOf(id),main.indexOf("</section>",main.indexOf(id)));
  assert.equal((section('id="tour"').match(/<a /g)||[]).length,0,"no competing product-tour links");
  assert.equal((section('id="how"').match(/<a /g)||[]).length,1,"one setup link");
  assert.equal((main.match(/href="\/backup"/g)||[]).length,1,"one backup link");
  assert.ok(main.indexOf('id="how"')<main.indexOf('class="backup-reassurance"'));
  assert.doesNotMatch(main,/scan-end-links|backup-hero-link|savings-pricing-link/);
});

test("the homepage hero has a single prominent purchase action", () => {
  const hero=home.slice(home.indexOf('<section class="hero real-hero"'),home.indexOf('<figure class="hardware"'));
  assert.match(hero, /id="buy-hero" href="\/buy" rel="nofollow" data-buy>Buy now/);
  assert.doesNotMatch(hero, /hero-demo-link|See it in action|Requires macOS 12 or later/);
  assert.equal((hero.match(/<a /g)||[]).length,1);
  assert.doesNotMatch(hero, /class="pc-button"/);
  assert.equal((hero.match(/data-buy>/g)||[]).length,1);
});

test("approved first-visit homepage uses the supplied hardware and seven real product views", () => {
  const main=home.slice(home.indexOf('<main id="main">'),home.indexOf("</main>"));
  const anchors=['id="hero-heading"','id="problem-heading"','id="founder-heading"','id="tour"','id="booking"','id="how"','class="backup-reassurance"','id="pricing"','id="savings"'];
  for(let i=1;i<anchors.length;i++)assert.ok(main.indexOf(anchors[i-1])>=0&&main.indexOf(anchors[i-1])<main.indexOf(anchors[i]),anchors[i]);
  assert.match(main,/src="\.\/screens\/macmini-2014\.webp"/);
  assert.match(main,/Install in about 5 minutes\. Bring your data over at your own pace\./);
  assert.match(main,/You don’t have to move everything on day one/);
  assert.match(main,/<span>One app\. All on the Mac you already own\.<\/span>/);
  assert.equal((main.match(/One app\. All on the Mac you already own\./g)||[]).length,1);
  assert.doesNotMatch(main,/class="problem-close"|class="tour-caption"|One app\. No dedicated appliance required\.|Actual Uncloud desktop and mobile browser captures with sample data|Uncloud isn’t affiliated with Bitwarden\./);
  assert.doesNotMatch(main,/data:image|purchase-preview|Design preview only|class="home-compare"/);
  const tabs=[...main.matchAll(/<button[^>]*role="tab"[^>]*>/g)];
  assert.equal(tabs.length,7);
  for(const feature of ["files","photos","notes","email","calendar","chats"]){
    for(const size of ["desktop","mobile"]){
      const file="screens/"+feature+"-"+size+".webp";
      assert.ok(main.includes('src="./'+file+'"'),file);
      const bytes=fs.readFileSync(__dirname+"/"+file);
      assert.equal(bytes.toString("ascii",0,4),"RIFF",file);
      assert.equal(bytes.toString("ascii",8,12),"WEBP",file);
    }
  }
  const problems=main.match(/<section class="band real-problems"[\s\S]*?<\/section>/)?.[0];
  assert.ok(problems && problems.includes('<h3 id="founder-heading">Why I built Uncloud</h3>'));
  assert.doesNotMatch(problems,/I wanted this for myself\.|<p class="kicker">Why I built Uncloud/);
  assert.equal((main.match(/id="founder-heading"/g)||[]).length,1);
  assert.doesNotMatch(main,/<section class="band founder/);
  assert.match(main,/<p id="tour-description" class="tour-description" aria-live="polite">Keep, sync and share your files on your own storage\.<\/p>/);
  assert.doesNotMatch(main,/A real look at your personal cloud/);
  assert.match(main,/Access your Uncloud-hosted vault using Bitwarden’s desktop and mobile apps/);
  for(const size of ["desktop","mobile"]){
    const file="screens/bitwarden-"+size+".png";
    assert.ok(main.includes('src="./'+file+'"'),file);
    const bytes=fs.readFileSync(__dirname+"/"+file);
    assert.equal(bytes.toString("hex",0,8),"89504e470d0a1a0a",file);
  }
  assert.doesNotMatch(main,/screens\/passwords-(desktop|mobile)\.webp/);
  assert.doesNotMatch(home,/class="sample-photo-credits"|Sample photos:/);
  const docs=fs.readFileSync(__dirname+"/README.md","utf8");
  assert.match(docs,/Alexey Avilov/);
  assert.match(docs,/Osman Özavcı/);
  assert.match(docs,/github\.com\/bitwarden\/brand/);
  assert.match(main,/One Mac · macOS 12 or later/);
});

test("booking has its own section with the Calendar page's picture and one link to it", async () => {
  const { bookingLink, bookingPicture } = await import("./booking-marketing.mjs");
  const { renderFeature } = await import("./feature-pages.mjs");
  const start=home.indexOf('<section class="band real-booking"');
  const section=home.slice(start,home.indexOf("</section>",start));
  assert.match(section,/<h2 id="booking-heading">Share a link\. Skip the back-and-forth\.<\/h2>/);
  assert.ok(section.includes(bookingPicture())&&section.includes(bookingLink()),"the homepage's picture is stale");
  assert.deepEqual([...section.matchAll(/<a [^>]*href="([^"]+)"/g)].map(([,href])=>href),["/calendar"]);
  assert.equal((home.match(/class="capability"/g)||[]).length,7);
  const page=renderFeature("calendar");
  assert.ok(page.includes(bookingPicture(bookingLink())));
  // What people would otherwise take for granted from a calendar.
  assert.match(page,/Outlook and Microsoft 365 calendars can’t be connected\./);
  assert.match(page,/Booking links need Access from anywhere/);
});

test("the Peerlist badge sits in the footer's link row, not above the footer", () => {
  const footer=home.slice(home.indexOf('<footer class="site-footer">'),home.indexOf('</footer>'));
  const links=footer.slice(footer.indexOf('<div class="footer-links">'),footer.indexOf('<div class="footer-legal">'));
  assert.match(links,/<a id="peerlist-badge" class="peerlist-badge" href="https:\/\/peerlist\.io\/ethanteng\/project\/uncloud"/);
  assert.equal(home.match(/id="peerlist-badge"/g).length,1);
});
