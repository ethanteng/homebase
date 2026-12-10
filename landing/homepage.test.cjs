const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const home = fs.readFileSync(`${__dirname}/index.html`, 'utf8');
test("subscription options use the documented prices and start with only Dropbox selected", () => {
  const panel = home.slice(home.indexOf('id="savings"'), home.indexOf('</section>', home.indexOf('id="savings"')));
  const rows = [...panel.matchAll(/<input type="checkbox" name="subscription" value="([^"]+)" data-annual-cents="(\d+)"(?:\s+checked)?\s*\/>/g)];
  assert.deepEqual(Object.fromEntries(rows.map(([, key, annual]) => [key, Number(annual)])), {
    dropbox: 23988, drive: 2388, icloud: 3588, onedrive: 2388,
    evernote: 17988, notion: 12000, "1password": 7188, lastpass: 4800,
  });
  const checked=[...panel.matchAll(/<input[^>]*\bchecked\b[^>]*>/g)].map(([tag])=>tag.match(/value="([^"]+)"/)?.[1]);
  assert.deepEqual(checked,["dropbox"]);
  assert.match(panel,/id="savings-total" class="savings-total">\$620\.64/);
  assert.match(panel,/Break even in about 5 months/);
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

test("the homepage hero has one prominent purchase button and an understated product-tour link", () => {
  const hero=home.slice(home.indexOf('<section class="hero real-hero"'),home.indexOf('<figure class="hardware"'));
  assert.match(hero, /id="buy-hero" href="\/buy" rel="nofollow" data-buy>Buy now/);
  assert.match(hero, /class="quiet hero-demo-link" href="#tour"/);
  assert.doesNotMatch(hero, /class="pc-button"/);
  assert.equal((hero.match(/data-buy>/g)||[]).length,1);
});

test("approved first-visit homepage uses the supplied hardware and six real product views", () => {
  const main=home.slice(home.indexOf('<main id="main">'),home.indexOf("</main>"));
  const anchors=['id="hero-heading"','id="problem-heading"','id="tour"','id="how"','id="founder-heading"','class="backup-reassurance"','id="pricing"','id="savings"'];
  for(let i=1;i<anchors.length;i++)assert.ok(main.indexOf(anchors[i-1])>=0&&main.indexOf(anchors[i-1])<main.indexOf(anchors[i]),anchors[i]);
  assert.match(main,/src="\.\/screens\/macmini-2014\.webp"/);
  assert.match(main,/Install in about 5 minutes\. Bring your data over at your own pace\./);
  assert.match(main,/You don’t have to move everything on day one/);
  assert.match(main,/<span>One app\. All on the Mac you already own\.<\/span>/);
  assert.equal((main.match(/One app\. All on the Mac you already own\./g)||[]).length,1);
  assert.doesNotMatch(main,/class="problem-close"|class="tour-caption"|One app\. No dedicated appliance required\.|Actual Uncloud desktop and mobile browser captures with sample data|Uncloud isn’t affiliated with Bitwarden\./);
  assert.doesNotMatch(main,/data:image|purchase-preview|Design preview only|class="home-compare"/);
  const tabs=[...main.matchAll(/<button[^>]*role="tab"[^>]*>/g)];
  assert.equal(tabs.length,6);
  for(const feature of ["files","photos","notes","passwords","email","chats"]){
    for(const size of ["desktop","mobile"]){
      const file="screens/"+feature+"-"+size+".webp";
      assert.ok(main.includes('src="./'+file+'"'),file);
      const bytes=fs.readFileSync(__dirname+"/"+file);
      assert.equal(bytes.toString("ascii",0,4),"RIFF",file);
      assert.equal(bytes.toString("ascii",8,12),"WEBP",file);
    }
  }
  assert.match(home,/sample-photo-credits/);
  assert.match(home,/Alexey Avilov/);
  assert.match(home,/Osman Özavcı/);
});
