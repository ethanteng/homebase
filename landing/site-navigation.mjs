// Shared public-site navigation. Static pages use the same markup; generators import these helpers.
export const FEATURES = [
  ["files","Files"],["photos","Photos"],["notes","Notes"],["passwords","Passwords"],["email","Email"],["calendar","Calendar"],["chat","Chats"],["video-calls","Video calls"],["backup","Backup & recovery"]
];
export const COMPETITORS = [["uncloud-vs-nextcloud","Nextcloud"],["uncloud-vs-umbrel","Umbrel"],["uncloud-vs-beestation","BeeStation"]];
export const SERVICES = [["dropbox-alternative","Dropbox"],["google-drive-alternative","Google Drive"],["icloud-alternative","iCloud"],["onedrive-alternative","OneDrive"],["evernote-alternative","Evernote"],["notion-alternative","Notion"],["1password-alternative","1Password"],["lastpass-alternative","LastPass"],["slack-alternative","Slack"],["zoom-alternative","Zoom"]];
const links = (items,current,suffix="") => items.map(([slug,name]) => '<a href="/'+slug+'"'+(slug===current?' aria-current="page"':'')+'>'+name+suffix+'</a>').join("\n");
const menu = (title,items,current) => '<details class="site-menu"><summary>'+title+'</summary><div class="site-menu-panel">'+links(items,current)+'</div></details>';
export function headerActions(current) {
  return '<nav class="header-actions site-nav" aria-label="Main navigation"><button type="button" class="site-nav-toggle" aria-expanded="false" aria-controls="site-nav-items" hidden><svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M4 6h16M4 12h16M4 18h16"/></svg><span>Menu</span></button><div class="site-nav-items" id="site-nav-items">'+menu("Features",[["personal-cloud","Overview"],...FEATURES],current)+menu("Compare",[["compare","All comparisons"],...COMPETITORS.map(([s,n])=>[s,"Uncloud vs. "+n])],current)+ '<a class="site-nav-link" href="/switch">Switching</a><a class="site-nav-link" href="/#pricing">Pricing</a>'+'<a class="site-nav-link site-nav-backup" href="/backup"'+(current==="backup"?' aria-current="page"':"")+ '>Backup</a>'+'<a class="faq-link" href="/faq"'+(current==="faq"?' aria-current="page"':"")+ '>FAQ</a>'+menu("Resources",[["help","Help guide"],["hardware","Storage hardware"],["about","About Uncloud"]],current)+'</div><a class="header-cta" href="/#early-access">Buy now</a></nav>';
}
export function footerNavigation(current) {
  return '<nav class="compare-nav site-directory" aria-label="Explore Uncloud">'+
    '<div><strong>Personal cloud</strong>'+links([["personal-cloud","Overview"],...FEATURES],current)+'</div>'+
    '<div><strong>Compare</strong>'+links([["compare","All comparisons"],...COMPETITORS.map(([s,n])=>[s,"Uncloud vs. "+n])],current)+'</div>'+
    '<div><strong>Switch from</strong>'+links(SERVICES,current," alternative")+'</div>'+
    '<div><strong>Resources</strong>'+links([["switch","Switching to Uncloud"],["personal-cloud-software","Personal cloud software"],["mac-personal-cloud","Personal cloud for Mac"],["about","About Uncloud"]],current)+'<a href="/#pricing">Pricing</a></div></nav>';
}
