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
    const body=html.slice(html.indexOf("<main"),html.indexOf("</main>"));
    const buyCount=(body.match(/data-buy>/g)||[]).length;
    assert.equal(buyCount,slug==="backup"?0:1,slug+" has only its primary action");
    assert.doesNotMatch(body,/scan-close|buy-close|class="scan-related"/);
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

test("IDrive backup is highlighted after setup on the homepage and on its dedicated page", async () => {
  const { FEATURE_SLUGS,renderFeature }=await import("./feature-pages.mjs");
  const { SLUGS,render }=await import("./acquisition-pages.mjs");
  const home=fs.readFileSync(__dirname+"/index.html","utf8");
  assert.ok(home.indexOf('class="backup-reassurance"')>home.indexOf('id="how"'));
  assert.ok(home.indexOf('class="backup-reassurance"')<home.indexOf('id="pricing"'));
  assert.equal((home.match(/class="backup-reassurance"/g)||[]).length,1);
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
  for (const slug of FEATURE_SLUGS) assert.doesNotMatch(renderFeature(slug),/class="backup-reassurance"/,slug);
  for (const slug of SLUGS) assert.doesNotMatch(render(slug),/class="backup-reassurance"|class="backup-hero-link"/,slug);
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

test("the homepage leaves competitor comparisons to navigation and the dedicated comparison hub", async () => {
  const {renderComparisonOverview}=await import("./comparison-overview.mjs");
  const {renderFeature}=await import("./feature-pages.mjs");
  const home=fs.readFileSync(__dirname+"/index.html","utf8");
  const compact=renderComparisonOverview(false),full=renderComparisonOverview(true);
  assert.ok(!home.includes(compact));
  assert.match(home,/href="\/compare"/);
  assert.match(home,/id="problem-heading"/);
  assert.ok(renderFeature("compare").includes(full));
  assert.match(compact,/Compare alternatives/);
  assert.doesNotMatch(compact,/<table/);
  assert.equal((compact.match(/<a href=|<a class=/g)||[]).length,1,"one comparison CTA on the homepage");
  assert.match(full,/Other personal cloud products/);
  assert.match(full,/<table class="pc-overview-table">/);
  for(const html of [compact,full])for(const competitor of ["Nextcloud","Umbrel","BeeStation"])assert.match(html,new RegExp("Uncloud vs\\. "+competitor));
});

test("email and password ownership claims are specific, qualified and sourced", async () => {
  const {renderFeature}=await import("./feature-pages.mjs");
  const email=renderFeature("email"), passwords=renderFeature("passwords");
  assert.match(email,/Keep AI out of your email archive/);
  assert.match(email,/requires optional offsite backup with IDrive to be enabled and successful/);
  assert.match(email,/does not undo earlier processing or remove copies held elsewhere/);
  assert.match(email,/does not train its foundational AI models on personal emails/);
  assert.match(passwords,/Your vault, not their servers/);
  assert.match(passwords,/https:\/\/blog\.lastpass\.com\/posts\/notice-of-security-incident/);
  assert.match(passwords,/https:\/\/1password\.com\/blog\/update-on-nov-2026-security-incident/);
  assert.match(passwords,/the company says vault contents and their encryption keys were unaffected/);
  assert.match(passwords,/Use a strong master password and keep your devices secure/);
});

test("email and password privacy benefits are visible in the hero with one purchase action", async () => {
  const {renderFeature}=await import("./feature-pages.mjs");
  for(const [slug,message] of [["email","Keep AI out of your email archive."],["passwords","Reduce exposure to password-provider breaches."]]){
    const html=renderFeature(slug);
    const start=html.indexOf('<section class="pc-feature-hero');
    const end=html.indexOf('</section>',start);
    const hero=html.slice(start,end);
    assert.ok(hero.includes('<h2>'+message+'</h2>'),slug);
    assert.match(hero,/class="privacy-hero-art"/);
    assert.match(hero,/class="privacy-graphic-provider"/);
    assert.match(hero,/class="privacy-graphic-local"/);
    assert.equal((hero.match(/data-buy>/g)||[]).length,1);
    assert.ok(hero.indexOf(message)<hero.indexOf('id="buy-hero"'));
    assert.doesNotMatch(hero,/Opt in|safely backed-up mail/i);
    assert.ok(html.indexOf('./screens/tour-'+slug+'.webp')>html.indexOf('class="scan-feature-more"'),"product screenshot retained in expanded details");
    const highlights=html.slice(html.indexOf('class="pc-section scan-feature-highlights"'),html.indexOf('class="scan-feature-more"'));
    assert.ok(!highlights.includes(message.slice(0,-1)),"avoid repeating the hero");
  }
});
