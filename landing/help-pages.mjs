// The help guide: /help, which lists its subjects, and a page for each at /help/<slug>. What each page says is in
// help-topics/<slug>.html; everything around it is here. After changing either, run: node landing/help-pages.mjs
// That also writes help-guide.json, the guide and FAQ as the chat on these pages reads them (api/help-chat.js), so run it
// after changing faq-questions.mjs too.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { QUESTIONS } from "./faq-questions.mjs";
import { FOOTER, TRACKING } from "./feature-pages.mjs";
import { footerNavigation, headerActions } from "./site-navigation.mjs";

const ORIGIN = "https://www.uncloud.life";

// `top` is what links in help-topics call the page itself, and what it was called when the guide was one long page.
export const GROUPS = [
  { title: "Get started", topics: [
    { slug: "how-it-works", top: "how-it-works", title: "How Uncloud works", blurb: "What it keeps, and where you can use it." },
    { slug: "set-up", top: "set-up", title: "Set up Uncloud", blurb: "Install it, make your account, turn on Access from anywhere." },
    { slug: "people", top: "people", title: "Add people", blurb: "Accounts, admins, and signing in for the first time." },
    { slug: "iphone", top: "iphone", title: "Get the iPhone app", blurb: "Sign in, and back up your phone’s photos." },
    { slug: "computers", top: "sync", title: "Sync your computers", blurb: "Macs, Linux and Windows." },
  ] },
  { title: "Files and notes", topics: [
    { slug: "files", top: "files", title: "Your files", blurb: "Find, organize and restore them." },
    { slug: "add-files", top: "add-files", title: "Bring your files in", blurb: "From Dropbox, iCloud, Google, Evernote, Notion and more." },
    { slug: "sharing", top: "sharing", title: "Share files", blurb: "With people here, or anyone with a link." },
    { slug: "notes", top: "notes", title: "Notes and to-dos", blurb: "Write, organize, share and get reminded." },
  ] },
  { title: "Keep in touch", topics: [
    { slug: "mail", top: "emails", title: "Emails", blurb: "Connect your accounts, and free up space in them." },
    { slug: "calendar", top: "calendar", title: "Calendar", blurb: "Events, your other calendars, and booking links." },
    { slug: "chat", top: "chats", title: "Chats", blurb: "Channels, direct messages, guests and spaces." },
    { slug: "calls", top: "calls", title: "Video calls", blurb: "Start a call, and make a room of your own." },
  ] },
  { title: "Widgets", topics: [
    { slug: "home", top: "home", title: "Home", blurb: "What widgets there are, and arranging them." },
    { slug: "time-and-weather", top: "time-and-weather", title: "Time and weather", blurb: "The date, clocks and the forecast, in any city." },
    { slug: "uncloud-widgets", top: "uncloud-widgets", title: "Uncloud’s own widgets", blurb: "Today’s to-dos and events, new mail and messages." },
    { slug: "ask-linc", top: "ask-linc", title: "Ask Linc", blurb: "Your net worth, accounts and transactions." },
    { slug: "openclaw", top: "openclaw", title: "OpenClaw", blurb: "Uncloud runs no AI on your data. Chat with your own, if you want." },
  ] },
  { title: "Passwords", topics: [
    { slug: "passwords", top: "passwords", title: "Passwords", blurb: "Make a vault, import into it, and share logins." },
  ] },
  { title: "Settings", topics: [
    { slug: "settings", top: "settings", title: "Settings", blurb: "What each one does, and connecting your LLM. Uncloud runs no AI on your data." },
    { slug: "menu-bar", top: "host-menu", title: "The menu bar", blurb: "On the Uncloud computer, with adding a drive and updating." },
    { slug: "backup", top: "backup", title: "Keep a backup", blurb: "Set one up, get files back, and rebuild a lost Mac." },
    { slug: "privacy", top: "privacy", title: "Who can see what", blurb: "What admins, guests and other companies can see." },
    { slug: "troubleshooting", top: "troubleshooting", title: "If something goes wrong", blurb: "Connecting, installing, drives and forgotten passwords." },
  ] },
];

const DESCRIPTIONS = {
  "how-it-works": "How Uncloud keeps your household’s files, notes, mail, chats and passwords on a Mac at home, and where you can use it.",
  "set-up": "Set up Uncloud on a Mac at home in about five minutes: get the app, make your account and turn on Access from anywhere.",
  "people": "Add people to your Uncloud, choose members and admins, reset a password, and help someone sign in for the first time.",
  "iphone": "Get Uncloud Mobile for iPhone and iPad, sign in to your Uncloud, and back up the photos and videos on your phone.",
  "computers": "Keep a folder on your Mac, Linux or Windows computer the same as your files in Uncloud, at home or away.",
  "home": "Arrange the widgets on your Uncloud Home: the weather, to-dos, events, new mail and messages, your finances and more.",
  "time-and-weather": "Put the date, clocks and the weather on your Uncloud Home, for where you are or for other cities.",
  "uncloud-widgets": "See today’s to-dos and events, new mail and new messages from your Uncloud on its Home page.",
  "ask-linc": "Show your net worth, accounts and transactions from Ask Linc on your Uncloud Home, and choose which account each shows.",
  "openclaw": "Uncloud has no AI running on your data. If you run your own OpenClaw assistant, here’s how to chat with it from Home.",
  "files": "Find, sort, organize and favorite your files in Uncloud, and get back what you deleted from the Trash.",
  "add-files": "Copy files, photos and notes into Uncloud from your computer, Dropbox, iCloud, Google, Evernote, Notion and OneDrive.",
  "sharing": "Share files and folders with people on your Uncloud, or send anyone a link to look at, comment on or edit them.",
  "notes": "Write notes in Uncloud, keep them in notebooks, share them, and plan your to-dos by day with reminders.",
  "mail": "Connect Gmail, iCloud, Yahoo and other email accounts to Uncloud, read and send mail, and free up space in them.",
  "calendar": "See all your calendars in one schedule in Uncloud, add events, and let people book time with you from a link.",
  "chat": "Use channels and direct messages in Uncloud, invite family and friends as guests, and open a space for a club.",
  "calls": "Start a video call in Uncloud, invite anyone with a link, make a room of your own, and call from a chat or event.",
  "passwords": "Turn on Uncloud’s password vault, use it with Bitwarden’s free apps, import your passwords and share household logins.",
  "settings": "What each Uncloud setting does, and how to connect Claude or ChatGPT. By default, no AI looks at your data.",
  "menu-bar": "What’s in the Uncloud menu on the Uncloud computer, how to add a drive, and how to update Uncloud.",
  "backup": "Back up Uncloud with IDrive or Time Machine, get back files you’ve lost, and rebuild a lost Uncloud computer.",
  "privacy": "Who can see your files, mail, calendars, chats, calls and passwords in Uncloud, including admins and guests.",
  "troubleshooting": "Fix common Uncloud problems: can’t connect, not syncing, a missing install code, drives and forgotten passwords.",
};

export const TOPICS = GROUPS.flatMap((group) => group.topics.map((topic) => ({ ...topic, group: group.title })));
export const HELP_PAGES = TOPICS.map((topic) => `help/${topic.slug}`);

const esc = (s) => String(s).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replaceAll('"', "&quot;");
const json = (data) => JSON.stringify(data).replaceAll("<", "\\u003c");
const indent = (text, n) => text.split("\n").map((line) => (line ? " ".repeat(n) + line : line)).join("\n");
const source = (slug) => readFileSync(new URL(`./help-topics/${slug}.html`, import.meta.url), "utf8").trim();

/** Where everything with a name is, by that name: a page, or a part of one. */
export function places() {
  const found = {};
  const add = (id, place) => {
    if (found[id]) throw new Error(`#${id} is in both ${found[id]} and ${place}`);
    found[id] = place;
  };
  for (const { slug, top } of TOPICS) {
    add(top, `/help/${slug}`);
    for (const [, id] of source(slug).matchAll(/\sid="([^"]+)"/g)) add(id, `/help/${slug}#${id}`);
  }
  return found;
}

/** A page's own words, with links written as #name leading to whichever page that's on. */
function content(slug, all) {
  return source(slug).replace(/href="#([^"]+)"/g, (_, id) => {
    const place = all[id];
    if (!place) throw new Error(`help-topics/${slug}.html links to #${id}, which is nowhere`);
    return `href="${place.startsWith(`/help/${slug}#`) ? `#${id}` : place}"`;
  });
}

function page({ path, title, description, crumbs, base, head = "", current, main }) {
  const url = ORIGIN + path;
  const ld = { "@context": "https://schema.org", "@graph": [
    { "@type": "WebPage", "@id": `${url}#webpage`, url, name: title, description, inLanguage: "en",
      isPartOf: { "@id": `${ORIGIN}/#website` }, about: { "@id": `${ORIGIN}/#software` }, breadcrumb: { "@id": `${url}#breadcrumb` } },
    { "@type": "BreadcrumbList", "@id": `${url}#breadcrumb`,
      itemListElement: crumbs.map(([name, item], index) => ({ "@type": "ListItem", position: index + 1, name, item: ORIGIN + item })) },
  ] };
  const here = (html) => html.replaceAll('href="/help" aria-current="page"', `href="/help" aria-current="${current}"`);
  return `<!doctype html>
<!-- Generated by help-pages.mjs. -->
<html lang="en">
  <head>
    <meta charset="UTF-8" />
${head}    ${TRACKING}
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta name="theme-color" content="#f7fafd" />
    <title>${esc(title)}</title>
    <meta name="description" content="${esc(description)}" />
    <meta property="og:title" content="${esc(title)}" />
    <meta property="og:description" content="${esc(description)}" />
    <meta property="og:type" content="website" />
    <meta property="og:site_name" content="Uncloud" />
    <meta property="og:url" content="${url}" />
    <meta property="og:locale" content="en_US" />
    <meta property="og:image" content="${ORIGIN}/social-card.png" />
    <meta property="og:image:type" content="image/png" />
    <meta property="og:image:width" content="1200" />
    <meta property="og:image:height" content="630" />
    <meta property="og:image:alt" content="Uncloud: Bring your digital life home. $99 once for your household." />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="twitter:title" content="${esc(title)}" />
    <meta name="twitter:description" content="${esc(description)}" />
    <meta name="twitter:image" content="${ORIGIN}/social-card.png" />
    <link rel="canonical" href="${url}" />
    <script type="application/ld+json">${json(ld)}</script>
    <link rel="icon" type="image/png" href="${base}uncloud.png" />
    <link rel="stylesheet" href="${base}styles.css" />
    <link rel="stylesheet" href="${base}help.css" />
    <link rel="stylesheet" href="${base}personal-cloud.css" />
    <script type="module" src="${base}main.js"></script>
    <script type="module" src="${base}navigation.js"></script>
    <script type="module" src="${base}help-chat.js"></script>
  </head>
  <body>
    <a class="skip-link" href="#main">Skip to content</a>
    <div class="page">
      <header class="site-header">
        <a class="wordmark" href="/" aria-label="Uncloud home"><img src="${base}uncloud.png" width="32" height="32" alt="" />Uncloud</a>
        ${here(headerActions("help"))}
      </header>

${indent(main, 6)}

      ${here(FOOTER.replace("__DIRECTORY__", footerNavigation("help")).replace('href="/help">', 'href="/help" aria-current="page">'))}
    </div>
  </body>
</html>
`;
}

const stuck = 'Still stuck? Email <a href="mailto:hello@uncloud.life">hello@uncloud.life</a> with what you were doing and what you saw.';

export function renderHub() {
  // Links to the guide from when it was one page, in emails and in the Mac app, name a part of it after the #. Only the
  // browser sees that, so it's what sends them on, before anything is shown or counted.
  const forward = `    <script>
      (function () {
        var places = ${json(places())};
        function go() {
          var name = location.hash.slice(1);
          if (!Object.prototype.hasOwnProperty.call(places, name)) return;
          var place = places[name].split("#");
          location.replace(place[0] + location.search + (place[1] ? "#" + place[1] : ""));
        }
        addEventListener("hashchange", go);
        go();
      })();
    </script>
`;
  const groups = GROUPS.map(({ title, topics }, index) => `<section class="help-group" aria-labelledby="group-${index + 1}">
  <h2 id="group-${index + 1}">${esc(title)}</h2>
  <ul>
${topics.map((topic) => `    <li><a href="/help/${topic.slug}"><strong>${esc(topic.title)}</strong><span>${esc(topic.blurb)}</span></a></li>`).join("\n")}
  </ul>
</section>`).join("\n");
  return page({
    path: "/help",
    title: "Help: Set Up and Use Uncloud | Uncloud",
    description: "How to set up Uncloud, add people, bring in your files, notes, emails and calendars, chat with family and friends, and share by link.",
    crumbs: [["Uncloud", "/"], ["Help", "/help"]],
    base: "./",
    head: forward,
    current: "page",
    main: `<main id="main" class="help-hub">
  <h1>Help</h1>
${indent(groups, 2)}
  <p class="help-stuck">${stuck}</p>
</main>`,
  });
}

export function renderTopic(slug) {
  const index = TOPICS.findIndex((topic) => topic.slug === slug);
  const topic = TOPICS[index];
  const body = content(slug, places());
  const parts = [...body.matchAll(/<h2 id="([^"]+)">(.*?)<\/h2>/g)].map(([, id, name]) => `<li><a href="#${id}">${name}</a></li>`);
  const beside = (other, label, className) => other
    ? `<a class="${className}" href="/help/${other.slug}"><span>${label}</span><strong>${esc(other.title)}</strong></a>` : "";
  return page({
    path: `/help/${slug}`,
    title: `${topic.title} | Uncloud Help`,
    description: DESCRIPTIONS[slug],
    crumbs: [["Uncloud", "/"], ["Help", "/help"], [topic.title, `/help/${slug}`]],
    base: "../",
    current: "true",
    main: `<main id="main" class="help-page">
  <nav class="help-topics" aria-label="Help subjects">
${GROUPS.map((group) => `    <strong>${esc(group.title)}</strong>
    <ul>
${group.topics.map((one) => `      <li><a href="/help/${one.slug}"${one.slug === slug ? ' aria-current="page"' : ""}>${esc(one.title)}</a></li>`).join("\n")}
    </ul>`).join("\n")}
  </nav>

  <article class="help help-topic">
    <p class="help-crumb"><a href="/help">Help</a> <span aria-hidden="true">/</span> ${esc(topic.group)}</p>
    <h1>${esc(topic.title)}</h1>
${parts.length > 2 ? `    <nav class="help-parts" aria-label="On this page">
      <ul>
${indent(parts.join("\n"), 8)}
      </ul>
    </nav>
` : ""}
${indent(body, 4)}

    <p class="help-stuck">${stuck}</p>
    <nav class="help-next" aria-label="More help">
${indent([
  beside(TOPICS[index - 1], "Previous", "help-previous"),
  beside(TOPICS[index + 1], "Next", "help-following"),
].filter(Boolean).join("\n"), 6)}
    </nav>
  </article>
</main>`,
  });
}

const decode = (s) => s.replaceAll("&lt;", "<").replaceAll("&gt;", ">").replaceAll("&quot;", '"').replaceAll("&nbsp;", " ").replaceAll("&amp;", "&");

/** HTML as plain text, with each section's address beside its heading and each link's after its words. */
function plain(html, slug, all) {
  return decode(html
    .replace(/<img[^>]*>/g, "")
    .replace(/<h([23]) id="([^"]+)"[^>]*>([\s\S]*?)<\/h\1>/g, (_, level, id, title) => `\n${"#".repeat(Number(level) + 1)} ${title} [/help/${slug}#${id}]\n`)
    .replace(/<a href="#([^"]+)"[^>]*>([\s\S]*?)<\/a>/g, (_, id, words) => `${words} (${all[id]})`)
    .replace(/<a href="mailto:[^"]+"[^>]*>([\s\S]*?)<\/a>/g, "$1")
    .replace(/<a href="([^"]+)"[^>]*>([\s\S]*?)<\/a>/g, "$2 ($1)")
    .replace(/<br\s*\/?>/g, "\n")
    .replace(/<ul>([\s\S]*?)<\/ul>/g, (list) => list.replace(/<li>/g, "- "))
    .replace(/<ol>([\s\S]*?)<\/ol>/g, (list) => { let n = 0; return list.replace(/<li>/g, () => `${++n}. `); })
    .replace(/<[^>]+>/g, "")).replace(/[ \t]+/g, " ").replace(/\n[ \t]+/g, "\n").replace(/\n{3,}/g, "\n\n").trim();
}

/** What the chat knows: the whole guide and FAQ, and the name of every place an answer can send people. */
export function guide() {
  const all = places();
  const titles = { "/faq": "FAQ" };
  for (const { slug, title } of TOPICS) {
    titles[`/help/${slug}`] = title;
    for (const [, id, name] of source(slug).matchAll(/<h[23] id="([^"]+)"[^>]*>([\s\S]*?)<\/h[23]>/g)) titles[`/help/${slug}#${id}`] = plain(name, slug, all);
  }
  return {
    guide: TOPICS.map(({ slug, title }) => `## ${title} [/help/${slug}]\n\n${plain(source(slug), slug, all)}`).join("\n\n"),
    faq: QUESTIONS.map(({ q, a }) => `### ${q} [/faq]\n${a.map((words) => plain(words, "", all)).join("\n")}`).join("\n\n"),
    titles,
  };
}
export const guideFile = fileURLToPath(new URL("./help-guide.json", import.meta.url));
export const guideJson = () => JSON.stringify(guide(), null, 1) + "\n";

export const file = (name) => fileURLToPath(new URL(`./${name}.html`, import.meta.url));
/** Every page there is to write, by its name without .html. */
export const rendered = () => ({ help: renderHub(), ...Object.fromEntries(TOPICS.map(({ slug }) => [`help/${slug}`, renderTopic(slug)])) });

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const pages = rendered();
  for (const [name, html] of Object.entries(pages)) writeFileSync(file(name), html);
  writeFileSync(guideFile, guideJson());
  console.log("Wrote " + Object.keys(pages).join(", ") + " and help-guide.json");
}
