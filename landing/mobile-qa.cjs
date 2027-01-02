/* Browser QA against the Vite production output. Run after build:landing with Playwright
 * installed and Chrome available. CI installs Playwright outside the app dependency tree.
 * No network requests to checkout, analytics, or third-party services are made.
 */
const { chromium } = require("playwright");
const http = require("node:http");
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const root = path.resolve(__dirname, "../artifacts/landing");
const output = path.resolve(__dirname, "../artifacts/mobile-qa");
const widths = [320, 375, 390, 430, 768];
const types = { ".html":"text/html", ".css":"text/css", ".js":"text/javascript", ".svg":"image/svg+xml", ".webp":"image/webp", ".png":"image/png", ".jpg":"image/jpeg", ".woff2":"font/woff2" };
fs.mkdirSync(output,{recursive:true});
const routes = fs.readdirSync(root,{recursive:true}).filter(x=>x.endsWith(".html")).map(x=>x.slice(0,-5).split(path.sep).join("/")).sort();
assert.ok(routes.includes("index") && routes.includes("backup") && routes.includes("compare") && routes.includes("help/chat"),"Missing built pages");
const server = http.createServer((req,res)=>{
  const url = new URL(req.url, "http://127.0.0.1");
  if (url.pathname==="/video" || url.pathname.startsWith("/video/") || url.pathname==="/buy") {res.writeHead(204);return res.end();}
  let name = path.resolve(root,"."+decodeURIComponent(url.pathname));
  if(name===root)name=path.join(root,"index.html");
  if(!name.startsWith(root+path.sep)){res.writeHead(403);return res.end();}
  const isFile=x=>fs.existsSync(x)&&fs.statSync(x).isFile();
  // /help is help.html, with the folder its subjects are in beside it.
  if(!isFile(name)&&isFile(name+".html"))name+=".html";
  if(!isFile(name)){res.writeHead(404);return res.end();}
  res.writeHead(200,{"Content-Type":types[path.extname(name)]||"application/octet-stream"});
  fs.createReadStream(name).pipe(res);
});
function inspectLayout() {
  const vw=document.documentElement.clientWidth;
  const visible=e=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);return r.width>0&&r.height>0&&s.visibility!=="hidden"&&s.display!=="none";};
  const describe=e=>e.tagName.toLowerCase()+(e.id?"#"+e.id:"")+(typeof e.className==="string"&&e.className?"."+e.className.trim().split(/\s+/).slice(0,3).join("."):"");
  const clipped=e=>{for(let p=e.parentElement;p&&p!==document.body;p=p.parentElement){const s=getComputedStyle(p);if(/auto|scroll|hidden|clip/.test(s.overflowX))return true;}return false;};
  const offenders=[...document.querySelectorAll("body *")].filter(e=>visible(e)&&!clipped(e)&&!e.closest("svg")&&!e.closest(".sr-only")&&!e.closest(".skip-link")&&!e.closest(".partner-honeypot")&&(()=>{const r=e.getBoundingClientRect();return r.right>vw+2||r.left<-2;})()).slice(0,12).map(e=>({element:describe(e),left:Math.round(e.getBoundingClientRect().left),right:Math.round(e.getBoundingClientRect().right)}));
  const nav=[...document.querySelectorAll(".site-nav-toggle,.site-nav > .header-cta,.site-nav-items > a,.site-nav-items > details > summary")].filter(visible).map(e=>{const r=e.getBoundingClientRect();return {text:e.textContent.trim(),width:Math.round(r.width),height:Math.round(r.height)};});
  const buy=[...document.querySelectorAll("[data-buy]")].filter(visible).map(e=>({id:e.id,href:e.getAttribute("href"),width:Math.round(e.getBoundingClientRect().width),height:Math.round(e.getBoundingClientRect().height)}));
  const images=[...document.images].filter(e=>e.complete&&e.naturalWidth===0&&visible(e)).map(e=>e.getAttribute("src"));
  return {width:vw,scrollWidth:Math.max(document.documentElement.scrollWidth,document.body.scrollWidth),offenders,nav,buy,images};
}
// Compare actual rendered FAQ edges and purchase placement, rather than just markup.
function inspectFaqAndPurchase() {
  const main=document.querySelector("main");
  const faq=main?.querySelector(".scan-faq,.scan-acq-faq,.move-faq,.faq-questions");
  const checks=[];
  if(faq){
    const list=faq.querySelector(".pc-faq,.faq-list");
    const heading=faq.querySelector("#questions-heading,#faq-heading");
    const mainRect=main.getBoundingClientRect(), listRect=list?.getBoundingClientRect();
    const sameEdges=r=>!!r&&Math.abs(r.left-mainRect.left)<=2&&Math.abs(r.right-mainRect.right)<=2;
    if(!sameEdges(listRect))checks.push({type:"faq-width",main:[mainRect.left,mainRect.right],list:listRect&&[listRect.left,listRect.right]});
    if(heading&&(Math.abs(heading.getBoundingClientRect().left-mainRect.left)>2||getComputedStyle(heading).textAlign!=="left"))checks.push({type:"faq-heading-alignment",left:heading.getBoundingClientRect().left,alignment:getComputedStyle(heading).textAlign});
    const question=list?.querySelector("summary");
    if(question&&getComputedStyle(question).textAlign!=="left")checks.push({type:"faq-question-alignment",alignment:getComputedStyle(question).textAlign});
  }
  const privacy=main?.querySelector(".scan-feature-hero--privacy");
  if(privacy){
    const message=privacy.querySelector(".privacy-hero-message h2"),graphic=privacy.querySelector(".privacy-hero-art, .booking-picture"),cta=privacy.querySelector("#buy-hero");
    if(!message||!graphic||!cta)checks.push({type:"privacy-hero-content"});
    else{
      const rect=message.getBoundingClientRect(), art=graphic.getBoundingClientRect(), button=cta.getBoundingClientRect();
      if(rect.width<=0||rect.height<=0||rect.bottom>innerHeight+2||button.bottom>innerHeight+2)checks.push({type:"privacy-hero-priority",messageBottom:rect.bottom,ctaBottom:button.bottom,viewport:innerHeight});
      if(art.left<-2||art.right>document.documentElement.clientWidth+2)checks.push({type:"privacy-graphic-overflow"});
    }
  }
  if(main?.classList.contains("scan-acquisition")){
    const cta=main.querySelector("#buy-hero"), comparison=main.querySelector(".comparison-contrast");
    if(!cta||!comparison||!cta.closest(".hero-copy"))checks.push({type:"hero-purchase-placement"});
    else {
      const rect=cta.getBoundingClientRect();
      if(rect.bottom>comparison.getBoundingClientRect().top||rect.bottom>innerHeight+2)checks.push({type:"hero-purchase-below-fold",bottom:rect.bottom,viewport:innerHeight});
    }
  }
  return checks;
}
async function assertHomepageImages(page) {
  for (const img of await page.locator('main img:visible').all()) {
    await img.scrollIntoViewIfNeeded();
    await img.evaluate(async image => { await image.decode(); });
    assert.ok(await img.evaluate(image => image.naturalWidth > 0), "Homepage image loaded");
  }
}

async function assertHelpChatNavigation(page, origin) {
  const requests = [];
  await page.route(`${origin}/api/help-chat`, async (route) => {
    requests.push(route.request().postDataJSON().messages);
    if (requests.length === 1) await route.fulfill({ status: 502, json: { error: "claude" } });
    else await route.fulfill({ json: { answer: "Open Trash.", sources: [], email: false } });
  });
  await page.goto(`${origin}/help`);
  await page.getByRole("button", { name: "Ask a question" }).click();
  const input = page.getByRole("textbox", { name: "Your question" });
  const question = "Where are my deleted files?";
  await input.fill(question);
  await input.press("Enter");
  const retry = page.getByRole("button", { name: "Try again" });
  await retry.waitFor();

  await page.goto(`${origin}/help/files`);
  await page.getByText("This question is still unanswered.").waitFor();
  assert.equal(requests.length, 1, "Opening another help page does not resend a question");
  await retry.click();
  await page.getByText("Open Trash.", { exact: true }).waitFor();
  assert.deepEqual(requests[1], [{ from: "you", text: question }]);

  // Simulate a cached document being restored after another page updated this tab's conversation.
  await page.evaluate(() => {
    const key = "uncloud-help-chat";
    const kept = JSON.parse(sessionStorage.getItem(key));
    kept.messages.push({ from: "you", text: "Can I restore a file?" }, { from: "help", text: "Choose Restore." });
    sessionStorage.setItem(key, JSON.stringify(kept));
    window.dispatchEvent(new PageTransitionEvent("pageshow", { persisted: true }));
  });
  await page.getByText("Choose Restore.", { exact: true }).waitFor();
  await input.fill("What about a folder?");
  await input.press("Enter");
  await page.locator(".help-chat-answer").nth(2).waitFor();
  assert.deepEqual(requests[2].slice(-3).map(({ text }) => text), ["Can I restore a file?", "Choose Restore.", "What about a folder?"]);
}

(async()=>{
  await new Promise(resolve=>server.listen(0,"127.0.0.1",resolve));
  const origin="http://127.0.0.1:"+server.address().port;
  let browser;
  const findings=[], errors=[], interactions=[];
  const screenshots=new Set(routes);
  try {
    try {browser=await chromium.launch({channel:"chrome",headless:true});}
    catch {browser=await chromium.launch({headless:true,executablePath:process.env.CHROME_PATH||"/usr/bin/chromium"});}
    for(const width of widths){
      const context=await browser.newContext({viewport:{width,height:844},deviceScaleFactor:1,isMobile:true,hasTouch:true,reducedMotion:"reduce"});
      await context.route("**/*",route=>route.request().url().startsWith(origin+"/")?route.continue():route.abort());
      const page=await context.newPage();
      for(const slug of routes){
        const url=origin+"/"+(slug==="index"?"":slug);
        await page.goto(url,{waitUntil:"domcontentloaded"});
        await page.evaluate(()=>document.fonts.ready);
        if(await page.locator(".site-nav").count())await page.locator(".site-nav.is-nav-ready").waitFor({state:"attached"});
        const layout=await page.evaluate(inspectLayout);
        findings.push({slug,viewport:width,...layout});
        for(const issue of await page.evaluate(inspectFaqAndPurchase))errors.push({slug,width,...issue});
        if(layout.scrollWidth>width+2||layout.width>width+2||layout.offenders.length)errors.push({type:"overflow",slug,width,scrollWidth:layout.scrollWidth,offenders:layout.offenders});
        for(const item of layout.nav){if(item.height<43)errors.push({type:"nav-tap-target",slug,width,...item});}
        for(const cta of layout.buy){if(cta.href!=="/buy"||cta.height<40||cta.width>width)errors.push({type:"cta",slug,width,...cta});}
        if(width===390 && screenshots.has(slug))await page.screenshot({path:path.join(output,slug+"-390.png"),animations:"disabled"});
        if(slug==="index"){
          const toggle=page.locator(".site-nav-toggle");
          assert.equal(await toggle.isVisible(),true);
          assert.equal(await toggle.getAttribute("aria-expanded"),"false");
          assert.equal(await page.locator(".site-nav-items").isVisible(),false);
          await toggle.click();
          assert.equal(await toggle.getAttribute("aria-expanded"),"true");
          const expanded=await page.evaluate(inspectLayout);
          for(const item of expanded.nav)if(item.height<43)errors.push({type:"expanded-nav-tap-target",width,...item});
          if(width===320||width===390)await page.screenshot({path:path.join(output,"index-menu-"+width+".png"),animations:"disabled"});
          await toggle.press("Escape");
          assert.equal(await toggle.getAttribute("aria-expanded"),"false");
          assert.equal(await page.locator(".site-nav-items").isVisible(),false);
          if(width===320||width===768)await page.screenshot({path:path.join(output,"index-"+width+".png"),animations:"disabled"});
          const heroAction = await page.locator("#buy-hero").boundingBox();
          assert.ok(heroAction && heroAction.height >= 56, "Primary purchase remains prominent");
          await page.locator('.story-jumps a[href="#email"]').click();
          assert.equal(new URL(page.url()).hash, '#email');

          assert.ok(await page.locator('.pricing-foot li').first().isVisible());
          await assertHomepageImages(page);
          interactions.push({width, menu: true, storyLinks: true, requirements: true});

        }
        if(slug==="compare"&&width===390){
          const table=page.locator(".pc-overview-scrollbox");
          await table.scrollIntoViewIfNeeded();
          const scroll=await table.evaluate(e=>{e.scrollLeft=e.scrollWidth;return {left:e.scrollLeft,width:e.clientWidth,scrollWidth:e.scrollWidth};});
          assert.ok(scroll.left>0&&scroll.scrollWidth>scroll.width,"Comparison scroll region should scroll on a phone");
          await table.evaluate(e=>e.scrollLeft=0);
          await table.screenshot({path:path.join(output,slug+"-comparison-390.png")});
        }
        if(width===390 && ["files","uncloud-vs-nextcloud","dropbox-alternative","backup","email","passwords","calendar"].includes(slug)){
          const disclosure=page.locator("main .scan-disclosure").first();
          assert.equal(await disclosure.getAttribute("open"),null);
          await disclosure.locator("summary").click();
          const expanded=await page.evaluate(inspectLayout);
          if(expanded.scrollWidth>width+2||expanded.offenders.length)errors.push({type:"disclosure-overflow",slug,width,...expanded});
          await disclosure.locator("summary").click();
        }
        if(slug==="backup"&&width===390){
          await page.locator(".backup-diagram").screenshot({path:path.join(output,"backup-diagram-390.png")});
          await page.locator("#recovery").screenshot({path:path.join(output,"backup-recovery-390.png")});
        }
      }
      await context.close();
    }
    // Desktop regression checks for the width/alignment and CTA order. The mobile
    // interaction loop above remains unchanged and exercises the compact menu.
    const desktop=await browser.newContext({viewport:{width:1280,height:900},deviceScaleFactor:1,reducedMotion:"reduce"});
    await desktop.route("**/*",route=>route.request().url().startsWith(origin+"/")?route.continue():route.abort());
    const desktopPage=await desktop.newPage();
    let desktopChecks=0;
    for(const slug of routes){
      await desktopPage.goto(origin+"/"+(slug==="index"?"":slug),{waitUntil:"domcontentloaded"});
      await desktopPage.evaluate(()=>document.fonts.ready);
      if(slug==="index"){
        const layout=await desktopPage.evaluate(inspectLayout);
        if(layout.scrollWidth>1282||layout.offenders.length)errors.push({type:"desktop-home-overflow",slug,width:1280,...layout});
        await assertHomepageImages(desktopPage);
        await desktopPage.evaluate(()=>window.scrollTo(0,0));
        await desktopPage.screenshot({path:path.join(output,"index-desktop-full.png"),fullPage:true,animations:"disabled"});
      }
      if(!await desktopPage.locator("main :is(.scan-faq,.scan-acq-faq,.move-faq,.faq-questions)").count())continue;
      desktopChecks++;
      for(const issue of await desktopPage.evaluate(inspectFaqAndPurchase))errors.push({slug,width:1280,...issue});
      if(["files","uncloud-vs-umbrel","switch","email","passwords","calendar"].includes(slug)){
        await desktopPage.screenshot({path:path.join(output,slug+"-desktop.png"),animations:"disabled"});
        await desktopPage.locator("main :is(.scan-faq,.scan-acq-faq,.move-faq,.faq-questions)").screenshot({path:path.join(output,slug+"-faq-desktop.png"),animations:"disabled"});
      }
    }
    await assertHelpChatNavigation(desktopPage, origin);
    await desktop.close();
    console.log("DESKTOP FAQ AND CTA CHECKS: "+desktopChecks);
    fs.writeFileSync(path.join(output,"layout-report.json"),JSON.stringify({routes,widths,findings,errors,interactions},null,2));
    console.log("MOBILE QA: "+routes.length+" pages x "+widths.length+" widths = "+findings.length+" layouts");
    console.log("INTERACTIONS: "+JSON.stringify(interactions));
    console.log("NAV AT 320: "+JSON.stringify(findings.find(x=>x.slug==="index"&&x.viewport===320)?.nav));
    console.log("MOBILE QA ISSUES: "+JSON.stringify(errors));
    if(errors.length)process.exitCode=1;
  }finally{await browser?.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
