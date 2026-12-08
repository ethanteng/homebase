const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
test("feature and category pages are generated, canonical, linked and in the sitemap", async () => {
  const {FEATURE_SLUGS,PAGES,renderFeature,file} = await import("./feature-pages.mjs");
  const home = fs.readFileSync(__dirname+"/index.html","utf8");
  const sitemap = fs.readFileSync(__dirname+"/public/sitemap.xml","utf8");
  for (const slug of FEATURE_SLUGS) {
    const html = renderFeature(slug);
    assert.equal(fs.readFileSync(file(slug),"utf8"),html,slug+" is stale");
    assert.ok(html.includes('href="https://www.uncloud.life/'+slug+'"'));
    assert.ok(PAGES[slug].title.length<=60 && PAGES[slug].description.length<=155,slug+" metadata");
    assert.ok(sitemap.includes("<loc>https://www.uncloud.life/"+slug+"</loc>"));
    assert.ok(home.includes('href="/'+slug+'"'),slug+" missing from homepage");
    const ld=JSON.parse(html.match(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/)[1]);
    assert.deepEqual(ld["@graph"].find(x=>x["@type"]==="FAQPage").mainEntity.map(q=>q.name),PAGES[slug].faq.map(q=>q[0]));
    assert.ok(html.includes('href="/buy" rel="nofollow" data-buy>Buy now</a>'));
    assert.ok(html.includes('href="/privacy"')&&html.includes('href="/terms"'));
    for (const [,path] of html.matchAll(/(?:src|srcset)="\.\/(screens\/[^"]+)"/g)) assert.ok(fs.existsSync(__dirname+"/"+path),path);
  }
});
test("marketing focuses on existing capabilities without roadmap claims", async () => {
  const { FEATURE_SLUGS, renderFeature } = await import("./feature-pages.mjs");
  const { SLUGS, render } = await import("./acquisition-pages.mjs");
  const pages = [...FEATURE_SLUGS.map(renderFeature), ...SLUGS.map(render), ...["index","switch","faq","partners","partners-one-pager","hardware"].map(slug => fs.readFileSync(__dirname+"/"+slug+".html","utf8"))];
  for (const html of pages) assert.doesNotMatch(html, /coming soon|not yet|not currently|automatic backup planned|what it does not do yet|know what is coming|support is planned/i);
  assert.match(renderFeature("notes"), /imported notes/i);
  assert.match(renderFeature("photos"), /import/i);
  assert.match(renderFeature("email"), /requires optional offsite backup/i);
  assert.match(renderFeature("chat"), /stored on your household/i);
});

test("IDrive backup is first-class on the homepage, feature pages and comparison pages", async () => {
  const { FEATURE_SLUGS,renderFeature }=await import("./feature-pages.mjs");
  const { SLUGS,render }=await import("./acquisition-pages.mjs");
  const home=fs.readFileSync(__dirname+"/index.html","utf8");
  assert.ok(home.indexOf('class="backup-reassurance"')<home.indexOf('id="tour"'));
  assert.match(home,/class="site-nav-link site-nav-backup" href="\/backup"/);
  const backup=renderFeature("backup");
  assert.match(backup, /If your Mac fails, get your Uncloud back/);
  assert.match(backup, /IDrive e2/);
  assert.match(backup, /class="backup-diagram"/);
  assert.match(backup, /id="recovery"/);
  assert.match(backup, /Restore from a recovery kit/);
  assert.match(backup, /Rebuild from the backup/);
  assert.match(backup, /successful backup, not changes made after it/);
  assert.match(backup, /Optional offsite backup, managed through Uncloud/);
  assert.doesNotMatch(backup,/invite.only|trial|ransomware.proof/i);
  for (const slug of FEATURE_SLUGS.filter(s=>s!=="backup")) assert.match(renderFeature(slug),/class="backup-reassurance"/,slug);
  for (const slug of SLUGS) {
    const html=render(slug);
    assert.match(html,/class="backup-hero-link" href="\/backup"/,slug);
    assert.match(html,/class="backup-reassurance"/,slug);
    assert.match(html,/IDrive e2/,slug);
  }
});

test("Backup sits between Pricing and FAQ in the shared header", async () => {
  const { headerActions } = await import("./site-navigation.mjs");
  const nav = headerActions("backup");
  const pricing = nav.indexOf('href="/#pricing">Pricing');
  const backup = nav.indexOf('class="site-nav-link site-nav-backup"');
  const faq = nav.indexOf('class="faq-link"');
  assert.ok(pricing >= 0 && pricing < backup && backup < faq);
  assert.match(nav, /href="\/backup" aria-current="page">Backup/);
  const home = fs.readFileSync(__dirname+"/index.html","utf8");
  assert.ok(home.includes(headerActions("")));
});

test("the homepage and comparison hub explicitly compare separate products using the same criteria", async () => {
  const {renderComparisonOverview}=await import("./comparison-overview.mjs");
  const {renderFeature}=await import("./feature-pages.mjs");
  const home=fs.readFileSync(__dirname+"/index.html","utf8");
  assert.ok(home.includes(renderComparisonOverview(false)), "homepage overview is stale");
  assert.ok(renderFeature("compare").includes(renderComparisonOverview(true)));
  for(const html of [renderComparisonOverview(false),renderComparisonOverview(true)]){
    assert.match(html,/How Uncloud compares to other personal clouds/);
    assert.match(html,/Other personal cloud products/);
    assert.match(html,/<table class="pc-overview-table">/);
    assert.match(html,/class="pc-overview-ours"/);
    for(const competitor of ["Nextcloud","Umbrel","BeeStation"]) assert.match(html,new RegExp("Uncloud vs\\. "+competitor));
    for(const criterion of ["Setup","Hardware","What you get","Purchase model"]) assert.ok(html.includes('<th scope="row">'+criterion+'</th>'));
  }
});
