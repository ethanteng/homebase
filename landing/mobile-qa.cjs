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
  const offenders=[...document.querySelectorAll("body *")].filter(e=>visible(e)&&!clipped(e)&&!e.closest("svg")&&!e.closest(".sr-only")&&!e.closest(".skip-link")&&(()=>{const r=e.getBoundingClientRect();return r.right>vw+2||r.left<-2;})()).slice(0,12).map(e=>({element:describe(e),left:Math.round(e.getBoundingClientRect().left),right:Math.round(e.getBoundingClientRect().right)}));
  const nav=[...document.querySelectorAll(".site-nav > a,.site-nav > details > summary")].filter(visible).map(e=>{const r=e.getBoundingClientRect();return {text:e.textContent.trim(),width:Math.round(r.width),height:Math.round(r.height)};});
  const buy=[...document.querySelectorAll("[data-buy]")].filter(visible).map(e=>({id:e.id,href:e.getAttribute("href"),width:Math.round(e.getBoundingClientRect().width),height:Math.round(e.getBoundingClientRect().height)}));
  const images=[...document.images].filter(e=>e.complete&&e.naturalWidth===0&&visible(e)).map(e=>e.getAttribute("src"));
  return {width:vw,scrollWidth:Math.max(document.documentElement.scrollWidth,document.body.scrollWidth),offenders,nav,buy,images};
}
(async()=>{
  await new Promise(resolve=>server.listen(0,"127.0.0.1",resolve));
  const origin="http://127.0.0.1:"+server.address().port;
  let browser;
  const findings=[], errors=[], interactions=[];
  const screenshots=new Set(["index","backup","compare","uncloud-vs-nextcloud","uncloud-vs-umbrel","uncloud-vs-beestation","dropbox-alternative","files","notes","email","chat","faq","help","switch","hardware"]);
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
        const layout=await page.evaluate(inspectLayout);
        findings.push({slug,viewport:width,...layout});
        if(layout.scrollWidth>width+2||layout.width>width+2||layout.offenders.length)errors.push({type:"overflow",slug,width,scrollWidth:layout.scrollWidth,offenders:layout.offenders});
        for(const cta of layout.buy){if(cta.href!=="/buy"||cta.height<40||cta.width>width)errors.push({type:"cta",slug,width,...cta});}
        if(width===390 && screenshots.has(slug))await page.screenshot({path:path.join(output,slug+"-390.png"),animations:"disabled"});
        if(slug==="index"){
          for(const menu of await page.locator(".site-nav > details").all()){
            const summary=menu.locator("summary"),label=await summary.innerText();
            await summary.click();
            const panel=menu.locator(".site-menu-panel");
            const rect=await panel.boundingBox();
            if(!rect||rect.x<-2||rect.x+rect.width>width+2)errors.push({type:"menu-overflow",width,label,rect});
            await summary.click();
          }
          const select=page.locator('input[value="dropbox"]'),password=page.locator('input[value="1password"]');
          await select.check();await password.check();
          assert.equal(await page.locator("#savings-total").innerText(),"$836.28");
          if(width===390)await page.locator("#savings").screenshot({path:path.join(output,"savings-390.png"),animations:"disabled"});
          await page.locator("#savings-clear").click();
          assert.equal(await page.locator("#savings-total").innerText(),"—");
          const tab=page.locator("#tour-tab-chat");
          if(await tab.count()){await tab.click();assert.equal(await tab.getAttribute("aria-selected"),"true");assert.equal(await page.locator("#tour-chat").isVisible(),true);}
          interactions.push({width,menus:true,savings:true,tour:true});
        }
        if((slug==="index"||slug==="compare")&&width===390){
          const table=page.locator(".pc-overview-scrollbox");
          await table.scrollIntoViewIfNeeded();
          const scroll=await table.evaluate(e=>{e.scrollLeft=e.scrollWidth;return {left:e.scrollLeft,width:e.clientWidth,scrollWidth:e.scrollWidth};});
          assert.ok(scroll.left>0&&scroll.scrollWidth>scroll.width,"Comparison scroll region should scroll on a phone");
          await table.evaluate(e=>e.scrollLeft=0);
          await table.screenshot({path:path.join(output,slug+"-comparison-390.png")});
        }
        if(slug==="backup"&&width===390){
          await page.locator(".backup-diagram").screenshot({path:path.join(output,"backup-diagram-390.png")});
          await page.locator("#recovery").screenshot({path:path.join(output,"backup-recovery-390.png")});
        }
      }
      await context.close();
    }
    fs.writeFileSync(path.join(output,"layout-report.json"),JSON.stringify({routes,widths,findings,errors,interactions},null,2));
    console.log("MOBILE QA: "+routes.length+" pages x "+widths.length+" widths = "+findings.length+" layouts");
    console.log("INTERACTIONS: "+JSON.stringify(interactions));
    console.log("NAV AT 320: "+JSON.stringify(findings.find(x=>x.slug==="index"&&x.viewport===320)?.nav));
    console.log("MOBILE QA ISSUES: "+JSON.stringify(errors));
    if(errors.length)process.exitCode=1;
  }finally{await browser?.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
