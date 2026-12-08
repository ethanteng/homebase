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
test("product limits are explicit", async () => {
  const {renderFeature}=await import("./feature-pages.mjs");
  assert.match(renderFeature("photos"),/automatic camera-roll backup is planned/i);
  assert.match(renderFeature("chat"),/not end-to-end encrypted/i);
  assert.match(renderFeature("email"),/requires optional offsite backup/i);
  assert.match(renderFeature("notes"),/Not yet/);
});
