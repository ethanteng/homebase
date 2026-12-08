// Shared overview for the homepage and comparison hub. The homepage is a compact signpost; the full comparison matrix is on /compare.
// Compare the same decision criteria instead of listing competitor cards as product features.
const PRODUCTS = [
  {name:"Uncloud", label:"One Mac app", setup:"Install Uncloud on macOS", hardware:"A compatible Mac you already own", experience:"Integrated files, notes, passwords, email and chats for your household", cost:"$99 once for your household", href:"/personal-cloud", link:"Explore Uncloud"},
  {name:"Nextcloud", label:"Server platform", setup:"Guided server deployment or hosted service", hardware:"Compatible server hardware or hosting", experience:"Files, productivity tools and collaboration apps", cost:"Free self-hosted software; hosting costs vary", href:"/uncloud-vs-nextcloud", link:"Uncloud vs. Nextcloud"},
  {name:"Umbrel", label:"Home server OS", setup:"Install umbrelOS or use an Umbrel device", hardware:"Compatible hardware or a preconfigured appliance", experience:"Built-in file and photo tools plus an app ecosystem", cost:"Free OS for personal use; hardware optional", href:"/uncloud-vs-umbrel", link:"Uncloud vs. Umbrel"},
  {name:"BeeStation", label:"Storage appliance", setup:"Set up a dedicated BeeStation", hardware:"A BeeStation device", experience:"Files, photos and backups", cost:"Purchase the appliance", href:"/uncloud-vs-beestation", link:"Uncloud vs. BeeStation"}
];
const ROWS = [["Setup","setup"],["Hardware","hardware"],["What you get","experience"],["Purchase model","cost"]];
export function renderComparisonOverview(hub = false) {
  if (!hub) return `<section class="pc-section pc-compare home-compare" aria-labelledby="different-heading">
  <div class="pc-heading"><p class="pc-kicker">Compare alternatives</p><h2 id="different-heading">A personal cloud, not a server project.</h2><p>Uncloud is one Mac app. Here’s how it differs from other personal cloud products.</p></div>
  <div class="home-compare-grid">
    <a href="/uncloud-vs-nextcloud" class="home-compare-link"><span>Uncloud vs. Nextcloud</span><strong>One app, not a server stack.</strong><span class="home-compare-arrow" aria-hidden="true">→</span></a>
    <a href="/uncloud-vs-umbrel" class="home-compare-link"><span>Uncloud vs. Umbrel</span><strong>Keep your existing macOS.</strong><span class="home-compare-arrow" aria-hidden="true">→</span></a>
    <a href="/uncloud-vs-beestation" class="home-compare-link"><span>Uncloud vs. BeeStation</span><strong>No dedicated appliance.</strong><span class="home-compare-arrow" aria-hidden="true">→</span></a>
  </div>
  <a class="pc-overview-all" href="/compare">See all comparisons →</a>
</section>`;
  const heading = hub ? "features-heading" : "different-heading";
  const header = PRODUCTS.map((p,i) => '<th scope="col" class="'+(i===0?"pc-overview-ours":"pc-overview-other")+'"><div class="pc-overview-product">'+(i===0?'<img src="./uncloud.png" width="30" height="30" alt="" />':"")+'<span>'+p.name+'</span></div><small>'+p.label+'</small></th>').join("");
  const rows = ROWS.map(([label,key])=>'<tr><th scope="row">'+label+'</th>'+PRODUCTS.map((p,i)=>'<td class="'+(i===0?"pc-overview-ours":"pc-overview-other")+'">'+p[key]+'</td>').join("")+'</tr>').join("\n");
  const links = PRODUCTS.map((p,i)=>'<td class="'+(i===0?"pc-overview-ours":"pc-overview-other")+'"><a class="pc-overview-link" href="'+p.href+'">'+p.link+' <span aria-hidden="true">→</span></a></td>').join("");
  return `<section class="pc-section pc-compare" aria-labelledby="${heading}">
  <div class="pc-heading">
    <p class="pc-kicker">Compare personal cloud products</p>
    <h2 id="${heading}">How Uncloud compares to other personal clouds.</h2>
    <p>Compare setup, hardware, household tools and cost.</p>
  </div>
  <div class="pc-overview-intro"><img src="./uncloud.png" width="40" height="40" alt="" /><div><strong>The Uncloud difference</strong><p>One app on a Mac you already own. No separate OS or dedicated appliance.</p></div></div>
  <p class="pc-overview-scroll">Swipe or scroll to compare all four products →</p>
  <div class="pc-overview-scrollbox" role="region" aria-label="Side-by-side comparison of Uncloud, Nextcloud, Umbrel and BeeStation" tabindex="0">
    <table class="pc-overview-table">
      <caption class="sr-only">Compare Uncloud with three alternative personal cloud products</caption>
      <colgroup><col class="pc-overview-criterion" /><col class="pc-overview-main-col" /><col /><col /><col /></colgroup>
      <thead>
        <tr class="pc-overview-groups"><th rowspan="2" scope="col">Compare</th><th class="pc-overview-ours pc-overview-group-ours" scope="col">Uncloud</th><th colspan="3" class="pc-overview-group-other" scope="colgroup">Other personal cloud products</th></tr>
        <tr class="pc-overview-head">${header}</tr>
      </thead>
      <tbody>${rows}</tbody>
      <tfoot><tr><th scope="row">Learn more</th>${links}</tr></tfoot>
    </table>
  </div>
  <p class="pc-overview-note">High-level comparison of product approaches, not a complete feature comparison.</p>
  ${hub?"":'<a class="pc-overview-all" href="/compare">See all Uncloud comparisons <span aria-hidden="true">→</span></a>'}
</section>`;
}
