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
const routes = fs.readdirSync(root).filter(x=>x.endsWith(".html")).map(x=>x.slice(0,-5)).sort();
assert.ok(routes.includes("index") && routes.includes("backup") && routes.includes("compare"),"Missing built pages");
const server = http.createServer((req,res)=>{
  const url = new URL(req.url, "http://127.0.0.1");
  if (url.pathname.startsWith("/video") || url.pathname==="/buy") {res.writeHead(204);return res.end();}
  let name = path.resolve(root,"."+decodeURIComponent(url.pathname));
  if(name===root)name=path.join(root,"index.html");
  if(!name.startsWith(root+path.sep)){res.writeHead(403);return res.end();}
  if(!fs.existsSync(name)&&fs.existsSync(name+".html"))name+=".html";
  if(!fs.existsSync(name)||!fs.statSync(name).isFile()){res.writeHead(404);return res.end();}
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
// The HTML dimensions reserve space; responsive CSS must preserve the intrinsic ratio.
async function assertHardwareAspectRatio(page) {
  const dimensions = await page.locator(".real-hero .hardware img").evaluate(async img => {
    await img.decode();
    const rect = img.getBoundingClientRect();
    return { width: rect.width, height: rect.height, naturalWidth: img.naturalWidth, naturalHeight: img.naturalHeight };
  });
  assert.ok(dimensions.width > 0 && dimensions.height > 0 && dimensions.naturalWidth > 0 && dimensions.naturalHeight > 0, "Hardware image must be visible and loaded");
  const expectedHeight = dimensions.width * dimensions.naturalHeight / dimensions.naturalWidth;
  assert.ok(Math.abs(dimensions.height - expectedHeight) <= 1, "Mac mini image must retain its intrinsic aspect ratio: " + JSON.stringify(dimensions));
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
          for(const menu of await page.locator(".site-nav-items > details").all()){
            const summary=menu.locator("summary"),label=await summary.innerText();
            await summary.click();
            const panel=menu.locator(".site-menu-panel");
            const rect=await panel.boundingBox();
            if(!rect||rect.x<-2||rect.x+rect.width>width+2)errors.push({type:"menu-overflow",width,label,rect});
            for(const a of await panel.locator("a").all()){const box=await a.boundingBox();if(!box||box.height<43)errors.push({type:"dropdown-tap-target",width,label,link:await a.innerText(),rect:box});}
            if(label==="Resources"&&width===320)await page.screenshot({path:path.join(output,"resources-menu-320.png"),animations:"disabled"});
            await summary.click();
          }
          await toggle.press("Escape");
          assert.equal(await toggle.getAttribute("aria-expanded"),"false");
          assert.equal(await page.locator(".site-nav-items").isVisible(),false);
          if(width===320||width===768)await page.screenshot({path:path.join(output,"index-"+width+".png"),animations:"disabled"});
          assert.equal(await page.locator("#savings-disclosure").getAttribute("open"),"");
          assert.equal(await page.locator("#savings-total").isVisible(),true);
          const heroAction=await page.locator("#buy-hero").boundingBox();
          assert.ok(heroAction && heroAction.height>=56,"Primary hero purchase remains prominent");
          assert.equal(await page.locator(".real-hero .hero-actions a").count(),1);
          assert.equal(await page.locator(".real-problems .real-founder").count(),1);
          assert.equal(await page.locator("#tour-description").innerText(),"Keep, sync and share your files on your own storage.");
          const select=page.locator('input[value="dropbox"]'),password=page.locator('input[value="1password"]');
          assert.equal(await select.isChecked(),true);
          assert.equal(await page.locator("#savings input:checked").count(),1);
          assert.equal(await page.locator("#savings-total").innerText(),"$620.64");
          assert.equal(await page.locator("#savings-period").innerText(),"You could save");
          assert.equal(await page.locator("#savings-total").getAttribute("data-result"),"saving");
          assert.equal(await page.locator("#savings-clear").isEnabled(),true);
          await password.check();
          assert.equal(await page.locator("#savings-total").innerText(),"$836.28");
          if(width===390)await page.locator("#savings").screenshot({path:path.join(output,"savings-390.png"),animations:"disabled"});
          await page.locator("#savings-clear").click();
          assert.equal(await page.locator("#savings-total").innerText(),"—");
          assert.equal(await page.locator("#savings-total").getAttribute("data-result"),"empty");
          await page.locator('#savings input[value="drive"]').check();
          assert.equal(await page.locator("#savings-period").innerText(),"Additional cost");
          assert.equal(await page.locator("#savings-total").getAttribute("data-result"),"cost");
          assert.equal(await page.locator("#savings-total").innerText(),"$27.36");
          await page.locator("#savings-clear").click();
          await page.locator("#savings-disclosure > summary").click();
          assert.equal(await page.locator("#savings-total").isVisible(),false);
          await page.locator("#savings-disclosure > summary").click();
          assert.equal(await page.locator("#savings-total").isVisible(),true);
          await assertHardwareAspectRatio(page);
          const booking=page.locator("#booking");
          await booking.scrollIntoViewIfNeeded();
          await booking.locator("img").evaluate(img=>img.decode());
          if(width===320||width===390)await booking.screenshot({path:path.join(output,"booking-"+width+".png"),animations:"disabled"});
          const tourTabs=page.locator("#tour [role=tab]");
          assert.equal(await tourTabs.count(),7);
          for(const tab of await tourTabs.all()){
            await tab.click();
            assert.equal(await tab.getAttribute("aria-selected"),"true");
            const panel=page.locator("#"+await tab.getAttribute("aria-controls"));
            assert.equal(await panel.isVisible(),true);
            assert.equal(await page.locator("#tour-description").innerText(),(await panel.locator(".tour-panel-description").textContent()).trim());
            assert.equal(await panel.locator(".tour-panel-description").isVisible(),false);
            const phone=panel.locator(".phone-capture img");
            await phone.scrollIntoViewIfNeeded();
            await phone.evaluate(img=>img.decode());
            assert.ok(await phone.evaluate(img=>img.naturalWidth>0),"mobile product image loaded");
            assert.equal(await panel.locator(".desktop-capture").isVisible(),width>760);
          }
          await tourTabs.first().click();
          interactions.push({width,menus:true,savings:true,tour:true});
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
        await assertHardwareAspectRatio(desktopPage);
        const tabs=desktopPage.locator("#tour [role=tab]");
        assert.equal(await tabs.count(),7);
        for(const tab of await tabs.all()){
          await tab.click();
          const panel=desktopPage.locator("#"+await tab.getAttribute("aria-controls"));
          assert.equal(await desktopPage.locator("#tour-description").innerText(),(await panel.locator(".tour-panel-description").textContent()).trim());
          assert.equal(await panel.locator(".tour-panel-description").isVisible(),false);
          for(const img of await panel.locator("img").all()){
            assert.equal(await img.isVisible(),true);
            await img.scrollIntoViewIfNeeded();
            await img.evaluate(el=>el.decode());
            assert.ok(await img.evaluate(el=>el.naturalWidth>0),"desktop product image loaded");
          }
        }
        await tabs.first().click();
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
