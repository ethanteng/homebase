// Evergreen acquisition pages: one template, copy swapped per page.
// Edit the copy here, then run `node landing/acquisition-pages.mjs` to rewrite the
// generated landing/<slug>.html files and commit them. landing/acquisition-pages.test.cjs
// fails when a generated page is out of step with this file.
import { writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const ORIGIN = "https://www.uncloud.life";
const SRC = "U.S. prices · USD · monthly billing · checked October 2026";

const A = {
  cost: { q: "What does Uncloud cost?", a: "$99, paid once. Household members, devices, remote access, imports and updates are included." },
  storage: { q: "How much storage do I get?", a: "As much as your Mac and connected drives can hold. To get more room, add a bigger drive. There are no storage tiers or per-person charges." },
  family: { q: "Does everyone get their own space?", a: "Yes. Each person gets their own account and private files. There’s no limit on household members or devices." },
  platform: { q: "Does Uncloud work on Windows?", a: "Not yet. Uncloud runs on a Mac with macOS 12 or later, and Windows is coming soon. Once your Mac is set up, everyone in your household can open their files from any web browser, including on a Windows PC or an Android phone." },
  privacy: { q: "Where do my files live?", a: "On your own Mac and drives. Each person has a private space, and files are encrypted when they travel between your devices." },
};

const priceRows = (a1, a3, a5) => [
  { label: "1 year", a: a1, b: "$99" },
  { label: "3 years", a: a3, b: "$99" },
  { label: "5 years", a: a5, b: "$99" },
];

const install = { title: "Install Uncloud", body: "It runs on a Mac with macOS 12 or later. Windows is coming soon." };
const noFee = (body) => ({ title: "No monthly fee.", body });
const anywhere = { title: "Open files from anywhere.", body: "Use any phone, computer or browser. Each person gets their own private account." };

export const PAGES = {
  "dropbox-alternative": {
    label: "Dropbox alternative",
    title: "Dropbox Alternative With No Monthly Fee | Uncloud",
    description: "A Dropbox alternative that runs on your own Mac. Uncloud copies your Dropbox files and lets you open them from any device. $99, paid once.",
    eyebrow: "Dropbox alternative",
    h1a: "A Dropbox alternative", h1b: "with no monthly fee.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud copies your files from Dropbox to your Mac. Everyone in your household can open their files from any device.",
    why: [
      noFee("Pay $99 once. Store as much as your Mac and drives can hold."),
      { title: "Copies your Dropbox files.", body: "Sign in to Dropbox from Uncloud and choose what to copy. Nothing in your Dropbox is changed." },
      anywhere,
    ],
    monthly: 1999,
    cmp: { eyebrow: "Cost", heading: "Dropbox Family vs. Uncloud over 5 years", intro: "Dropbox Family renews every month. Uncloud is a one-time purchase for your household, using your own storage.", caption: "Example: Dropbox Family · 2 TB", captionSub: SRC, colA: "Dropbox Family", colB: "Uncloud", align: "right", rows: priceRows("$239.88", "$719.64", "$1,199.40"), boxBig: "$1,100.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://www.dropbox.com/buy?_tk=plus_last_button", sourceLabel: "Dropbox pricing" },
    sw: { eyebrow: "Switching", section: "dropbox", heading: "How to move from Dropbox", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Connect Dropbox", body: "Sign in to Dropbox from Uncloud and choose a folder, or everything." },
        { title: "Copy your files", body: "Uncloud copies them to your Mac. Your Dropbox files aren’t changed." },
      ] },
    faq: [
      { q: "How do I move my Dropbox files to Uncloud?", a: "In Uncloud, choose Add files, then Connect Dropbox. Sign in and choose your files. Uncloud copies them. It never changes or deletes anything in your Dropbox." },
      { q: "Can I disconnect Dropbox afterward?", a: "Yes. Disconnect whenever you like. Files you already copied stay in Uncloud." },
      A.family, A.storage, A.cost, A.platform,
    ],
  },
  "google-drive-alternative": {
    label: "Google Drive alternative",
    title: "Google Drive Alternative With No Monthly Fee | Uncloud",
    description: "A Google Drive alternative that runs on your own Mac. Import your Drive files and photos, open them from any device, and pay $99 once.",
    eyebrow: "Google Drive alternative",
    h1a: "A Google Drive alternative", h1b: "with no monthly fee.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your files on your Mac instead of in Google Drive. Everyone in your household can open their files from any device.",
    why: [
      noFee("Pay $99 once instead of a monthly Google One plan."),
      { title: "Add space with a drive.", body: "When you need more room, plug a drive into your Mac instead of upgrading a plan." },
      anywhere,
    ],
    monthly: 999,
    cmp: { eyebrow: "Cost", heading: "Google’s 2 TB plan vs. Uncloud over 5 years", intro: "Uncloud replaces file storage. Gmail, Google Photos and Google’s AI features are separate.", caption: "Example: Google AI Plus · 2 TB", captionSub: SRC, colA: "Google AI Plus", colB: "Uncloud", align: "right", rows: priceRows("$119.88", "$359.64", "$599.40"), boxBig: "$500.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://one.google.com/about/plans", sourceLabel: "Google One pricing" },
    sw: { eyebrow: "Switching", section: "google", heading: "How to move from Google Drive", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Download with Google Takeout", body: "Ask Google for a copy of your Drive and Photos. Google emails you when it’s ready." },
        { title: "Add it to Uncloud", body: "Choose Add files, then Google, and add the download. Docs, Sheets and Slides become Word, Excel and PowerPoint files." },
      ] },
    faq: [
      { q: "How do I move my Google Drive files to Uncloud?", a: "Use Google Takeout to download your Drive and Google Photos. In Uncloud, choose Add files, then Google, and add the zip files. Photos go into a folder for each year, and Docs, Sheets and Slides become Word, Excel and PowerPoint files." },
      { q: "Does Uncloud replace Gmail or Google Photos?", a: "No. Uncloud stores your files and can keep a copy of your photos. Gmail, the Google Photos app and other Google plan benefits are separate." },
      A.privacy, A.storage, A.cost, A.platform,
    ],
  },
  "icloud-alternative": {
    label: "iCloud alternative",
    title: "iCloud Alternative With No Monthly Storage Fee | Uncloud",
    description: "An iCloud Drive alternative that runs on your own Mac. Import your iCloud Drive files and photos, open them from any device, and pay $99 once.",
    eyebrow: "iCloud Drive alternative",
    h1a: "An iCloud alternative", h1b: "with no monthly fee.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your iCloud Drive files and photos on your Mac. Everyone in your household can open their files from any device.",
    why: [
      { title: "Uses the space you already have.", body: "Store files on your Mac and connected drives. There are no storage tiers." },
      noFee("Pay $99 once for your whole household."),
      { title: "Open files from anywhere.", body: "Use any phone, computer or browser, at home or away." },
    ],
    monthly: 999,
    cmp: { eyebrow: "Cost", heading: "iCloud+ 2 TB vs. Uncloud over 5 years", intro: "Uncloud replaces iCloud Drive file storage. iPhone backups, iCloud Photos and Mail are separate.", caption: "Example: iCloud+ · 2 TB", captionSub: SRC, colA: "iCloud+", colB: "Uncloud", align: "right", rows: priceRows("$119.88", "$359.64", "$599.40"), boxBig: "$500.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://support.apple.com/en-us/108047", sourceLabel: "iCloud+ pricing" },
    sw: { eyebrow: "Switching", section: "icloud", heading: "How to move from iCloud", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Request your iCloud data", body: "Ask Apple for a copy of your iCloud Drive and Photos at privacy.apple.com. It can take a few days." },
        { title: "Add it to Uncloud", body: "Choose Add files, then iCloud, and add the download. Photos go into a folder for each year." },
      ] },
    faq: [
      { q: "How do I move my iCloud files to Uncloud?", a: "Request a copy of your iCloud Drive and Photos at privacy.apple.com. When Apple emails you that it’s ready, download the zip files. In Uncloud, choose Add files, then iCloud, and add them all at once." },
      { q: "Does Uncloud replace iPhone backups or iCloud Photos?", a: "No. Uncloud stores files and can keep a copy of your photos. iPhone backups, the Photos app’s syncing and iCloud Mail are separate." },
      A.family,
      { q: "Can I open my files on my iPhone?", a: "Yes. Sign in from Safari or any browser to open your Uncloud files at home or away." },
      A.cost, A.platform,
    ],
  },
  "onedrive-alternative": {
    label: "OneDrive alternative",
    title: "OneDrive Alternative With No Monthly Fee | Uncloud",
    description: "A OneDrive alternative that runs on your own Mac. Copy your OneDrive files over and open them from any device. No storage tiers. $99, paid once.",
    eyebrow: "OneDrive alternative",
    h1a: "A OneDrive alternative", h1b: "with no monthly fee.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your files on your Mac instead of in OneDrive. Everyone in your household can open their files from any device.",
    why: [
      { title: "$99 for your whole household.", body: "One purchase covers everyone. There are no per-person fees." },
      { title: "No storage tiers.", body: "Store as much as your Mac and connected drives can hold." },
      anywhere,
    ],
    monthly: 1299,
    cmp: { eyebrow: "Cost", heading: "Microsoft 365 Family vs. Uncloud over 5 years", intro: "Uncloud replaces OneDrive file storage. Word, Excel, Outlook and other Microsoft 365 benefits are separate.", caption: "Example: Microsoft 365 Family", captionSub: SRC, colA: "Microsoft 365 Family", colB: "Uncloud", align: "right", rows: priceRows("$155.88", "$467.64", "$779.40"), boxBig: "$680.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://www.microsoft.com/en-us/microsoft-365/buy/compare-all-microsoft-365-products", sourceLabel: "Microsoft 365 pricing" },
    sw: { eyebrow: "Switching", section: "other", heading: "How to move from OneDrive", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Download your OneDrive files", body: "Choose Always keep on this device, or download your files from OneDrive on the web." },
        { title: "Add them to Uncloud", body: "Choose Add files, then This device. Your OneDrive files aren’t changed." },
      ] },
    faq: [
      { q: "How do I move my OneDrive files to Uncloud?", a: "Set your OneDrive folder to Always keep on this device, or download your files from the web. In Uncloud, choose Add files, then This device, and select the downloaded folder." },
      { q: "Does Uncloud replace Word, Excel or Outlook?", a: "No. Uncloud stores your files. Microsoft 365 apps and Outlook mail are separate." },
      A.family, A.storage, A.cost, A.platform,
    ],
  },
  "uncloud-vs-nextcloud": {
    label: "Uncloud vs. Nextcloud",
    title: "Uncloud vs. Nextcloud: File Storage Without Running a Server",
    description: "Compare Uncloud and Nextcloud. Uncloud is a Mac app that sets up in about 5 minutes, with remote access and a private account for each person.",
    eyebrow: "Uncloud vs. Nextcloud",
    h1a: "Uncloud vs. Nextcloud", h1b: "for household file storage.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Both keep your files on your own hardware. Uncloud is a Mac app for household file storage. Nextcloud is a server with a wider set of apps.",
    why: [
      { title: "Sets up in about 5 minutes.", body: "Install the app and choose where files go. There’s no server to configure." },
      { title: "Remote access is built in.", body: "Turn it on in Uncloud to open files from a phone or browser." },
      { title: "An account for each person.", body: "Each person gets private files. There are no server apps to manage." },
    ],
    cmp: { eyebrow: "Comparison", heading: "How they compare", intro: "Uncloud is for simple household file storage. Nextcloud is for a broader workspace, if you want to run and manage its server.", caption: "Uncloud vs. self-hosted Nextcloud", captionSub: "Nextcloud also offers hosted providers", colA: "Nextcloud", colB: "Uncloud", align: "left", rows: [
      { label: "Focus", a: "Files, office, calendars, chat and apps", b: "Your household’s files" },
      { label: "Setup", a: "Set up a server with a guided installer", b: "Install an app; about 5 minutes" },
      { label: "Away from home", a: "Configure server access or choose a provider", b: "Turn on built-in remote access" },
      { label: "Storage", a: "Your own drives or a hosting plan", b: "Your Mac and connected drives" },
      { label: "Price", a: "Free software; hardware or hosting extra", b: "$99 once" },
    ], boxBig: "About 5 minutes", boxSmall: "to set up Uncloud on a Mac", source: "https://nextcloud.com/install/", sourceLabel: "Nextcloud setup options" },
    sw: { eyebrow: "Switching", section: "other", heading: "How to move from Nextcloud", intro: "Uncloud copies your files into each person’s private space.",
      steps: [
        { title: "Install Uncloud", body: "Install it on your Mac and choose where your files go." },
        { title: "Add your Nextcloud files", body: "Choose the local folder your Nextcloud desktop app keeps on your computer." },
        { title: "Add your household", body: "Give each person their own account and private space." },
      ] },
    faq: [
      { q: "When is Nextcloud the better fit?", a: "When you want office documents, calendars, contacts, chat and a large set of apps. Its All-in-One installer makes running a server easier, and hosted providers can run the server for you." },
      { q: "Is Uncloud built on Nextcloud?", a: "No. Uncloud is its own app, for household file storage. It uses Syncthing to sync laptops and Tailscale for remote access." },
      { q: "Do I need a domain name or open router ports?", a: "No. Turn on remote access in Uncloud to get a secure address for your files." },
      A.family, A.cost, A.platform,
    ],
  },
};

export const SLUGS = Object.keys(PAGES);

const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
// JSON inside <script> must not be able to close the element.
const jsonLd = (data) => JSON.stringify(data, null, 2).replace(/</g, "\\u003c");
const indent = (text, n) => text.split("\n").map((line) => (line ? " ".repeat(n) + line : line)).join("\n");

const YOUTUBE = '<svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true" focusable="false"><path fill="currentColor" d="M23.498 6.186a3.016 3.016 0 0 0-2.122-2.136C19.505 3.545 12 3.545 12 3.545s-7.505 0-9.377.505A3.017 3.017 0 0 0 .502 6.186C0 8.07 0 12 0 12s0 3.93.502 5.814a3.016 3.016 0 0 0 2.122 2.136c1.871.505 9.376.505 9.376.505s7.505 0 9.377-.505a3.015 3.015 0 0 0 2.122-2.136C24 15.93 24 12 24 12s0-3.93-.502-5.814zM9.545 15.568V8.432L15.818 12l-6.273 3.568z"/></svg>';
const INSTAGRAM = '<svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true" focusable="false"><g fill="none" stroke="currentColor" stroke-width="2.2"><rect x="2.6" y="2.6" width="18.8" height="18.8" rx="5.4"/><circle cx="12" cy="12" r="4.4"/></g><circle cx="17.5" cy="6.5" r="1.35" fill="currentColor"/></svg>';
const X = '<svg viewBox="-1.5 -1.5 27 27" width="22" height="22" aria-hidden="true" focusable="false"><path fill="currentColor" d="M18.901 1.153h3.68l-8.04 9.19L24 22.846h-7.406l-5.8-7.584-6.638 7.584H.474l8.6-9.83L0 1.154h7.594l5.243 6.932ZM17.61 20.644h2.039L6.486 3.24H4.298Z"/></svg>';
const GITHUB = '<svg viewBox="0 0 16 16" width="22" height="22" aria-hidden="true" focusable="false"><path fill="currentColor" d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0016 8c0-4.42-3.58-8-8-8z"/></svg>';

// /buy starts a Stripe Checkout (api/checkout.js). Each button's id names its placement. The hero and
// the pricing card show the price just above, so only the closing section says it again.
const reserve = (where) => `${where === "close" ? '<p class="reserve-offer">Pay $99 once. No monthly storage bill.</p>\n' : ""}<a class="primary-link" id="buy-${where}" href="/buy" rel="nofollow" data-buy>Buy now</a>`;

/** The footer's links to every acquisition page; the homepage uses it too. */
export function compareNav(current) {
  const links = ['<a href="/switch">Switching to Uncloud</a>', ...SLUGS.map((s) => `<a href="/${s}"${s === current ? ' aria-current="page"' : ""}>${esc(PAGES[s].label)}</a>`)];
  return `<nav class="compare-nav" aria-label="Compare Uncloud">\n  ${links.join("\n  ")}\n</nav>`;
}

function structuredData(slug, p) {
  const url = `${ORIGIN}/${slug}`;
  return {
    "@context": "https://schema.org",
    "@graph": [
      { "@type": "WebPage", "@id": `${url}#webpage`, url, name: p.title, description: p.description, inLanguage: "en", isPartOf: { "@id": `${ORIGIN}/#website` }, about: { "@id": `${ORIGIN}/#software` }, breadcrumb: { "@id": `${url}#breadcrumb` }, image: `${ORIGIN}/social-card.png` },
      { "@type": "BreadcrumbList", "@id": `${url}#breadcrumb`, itemListElement: [
        { "@type": "ListItem", position: 1, name: "Uncloud", item: `${ORIGIN}/` },
        { "@type": "ListItem", position: 2, name: p.label, item: url },
      ] },
      { "@type": "FAQPage", "@id": `${url}#faq`, mainEntity: p.faq.map((f) => ({ "@type": "Question", name: f.q, acceptedAnswer: { "@type": "Answer", text: f.a } })) },
      { "@type": "WebSite", "@id": `${ORIGIN}/#website`, name: "Uncloud", url: `${ORIGIN}/` },
      { "@type": "SoftwareApplication", "@id": `${ORIGIN}/#software`, name: "Uncloud Home", url: `${ORIGIN}/`, applicationCategory: "UtilitiesApplication", applicationSubCategory: "Private cloud storage", operatingSystem: ["macOS"] },
    ],
  };
}

export function render(slug) {
  const p = PAGES[slug];
  const url = `${ORIGIN}/${slug}`;
  const reasons = p.why.map((r) => `<li>
  <span class="reason-check" aria-hidden="true">✓</span>
  <div><h3>${esc(r.title)}</h3><p>${esc(r.body)}</p></div>
</li>`).join("\n");
  const steps = p.sw.steps.map((s, i) => `<li>
  <span class="step-number" aria-hidden="true">${i + 1}</span>
  <div>
    <h3>${esc(s.title)}</h3>
    <p>${esc(s.body)}</p>
  </div>
</li>`).join("\n");
  const rows = p.cmp.rows.map((r) => `<tr><th scope="row">${esc(r.label)}</th><td>${esc(r.a)}</td><td>${esc(r.b)}</td></tr>`).join("\n");
  const faq = p.faq.map((f) => `<details>
  <summary><h3>${esc(f.q)}</h3><span class="faq-sign" aria-hidden="true">+</span></summary>
  <p>${esc(f.a)}</p>
</details>`).join("\n");

  return `<!doctype html>
<!-- Generated by acquisition-pages.mjs. Edit that file and rerun it; don't edit this page directly. -->
<html lang="en">
  <head>
    <meta charset="UTF-8" />
    <!-- Only the public landing site sends measurement. Local/preview builds stay quiet. -->
    <script>
      window.dataLayer = window.dataLayer || [];
      function gtag() { dataLayer.push(arguments); }
      gtag('set', { allow_google_signals: false, allow_ad_personalization_signals: false });
      if (new URLSearchParams(location.search).get('measurement_debug') === '1') {
        gtag('set', { debug_mode: true });
      }
      if (['uncloud.life', 'www.uncloud.life'].includes(location.hostname)) {
        (function(w,d,s,l,i){w[l]=w[l]||[];w[l].push({'gtm.start':
        new Date().getTime(),event:'gtm.js'});var f=d.getElementsByTagName(s)[0],
        j=d.createElement(s),dl=l!='dataLayer'?'&l='+l:'';j.async=true;j.src=
        'https://www.googletagmanager.com/gtm.js?id='+i+dl;f.parentNode.insertBefore(j,f);
        })(window,document,'script','dataLayer','GTM-KS2XST5Z');
      }
    </script>
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta name="theme-color" content="#f7fafd" />
    <title>${esc(p.title)}</title>
    <meta name="description" content="${esc(p.description)}" />
    <meta property="og:title" content="${esc(p.title)}" />
    <meta property="og:description" content="${esc(p.description)}" />
    <meta property="og:type" content="website" />
    <meta property="og:site_name" content="Uncloud" />
    <meta property="og:url" content="${url}" />
    <meta property="og:locale" content="en_US" />
    <meta property="og:image" content="${ORIGIN}/social-card.png" />
    <meta property="og:image:type" content="image/png" />
    <meta property="og:image:width" content="1200" />
    <meta property="og:image:height" content="630" />
    <meta property="og:image:alt" content="Uncloud — cloud storage without a monthly fee. Runs on a Mac you already own." />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="twitter:title" content="${esc(p.title)}" />
    <meta name="twitter:description" content="${esc(p.description)}" />
    <meta name="twitter:image" content="${ORIGIN}/social-card.png" />
    <meta name="twitter:image:alt" content="Uncloud — cloud storage without a monthly fee. Runs on a Mac you already own." />
    <link rel="canonical" href="${url}" />
    <script type="application/ld+json">
${indent(jsonLd(structuredData(slug, p)), 6)}
    </script>
    <link rel="icon" type="image/png" href="./uncloud.png" />
    <link rel="stylesheet" href="./styles.css" />
    <link rel="stylesheet" href="./hero-visual.css" />
    <link rel="stylesheet" href="./acquisition.css" />
    <script type="module" src="./main.js"></script>
  </head>
  <body class="acquisition">
    <a class="skip-link" href="#main">Skip to content</a>
    <div class="page">
      <header class="site-header">
        <a class="wordmark" href="/" aria-label="Uncloud home">
          <img src="./uncloud.png" width="32" height="32" alt="" />
          Uncloud
        </a>
        <div class="header-actions">
          <a class="space-link" href="/hardware">Add storage</a>
          <a class="faq-link" href="/faq">FAQ</a>
          <a class="pricing-link" href="#pricing">Pricing</a>
          <a class="header-cta" href="#early-access">Buy now</a>
        </div>
      </header>

      <main id="main">
        <section class="hero" aria-labelledby="hero-heading">
          <div class="hero-copy">
            <p class="eyebrow">${esc(p.eyebrow)}</p>
            <h1 id="hero-heading">
              ${esc(p.h1a)}
              <span>${esc(p.h1b)}</span>
            </h1>
            <p class="hero-description">
              <strong>${esc(p.lede)}</strong>
            </p>
            <p class="hero-detail">${esc(p.detail)}</p>${p.monthly ? '\n            <p class="compare-setup"><span aria-hidden="true">✓</span> Setup takes <strong>about 5 minutes.</strong></p>' : ""}
          </div>

          <!-- Ahead of the aside so a single column reaches the offer first; wider, the aside sits beside both. -->
          <div class="compare-offer">
            <div>
              <p class="compare-price"><strong>$99</strong><span>one-time<small>no monthly bill</small></span></p>
            </div>
            <div class="compare-signup">
${indent(reserve("hero"), 14)}
            </div>
          </div>

          <aside class="why-uncloud" aria-labelledby="why-heading">
            <div class="why-heading">
              <h2 id="why-heading">What Uncloud does</h2>
              <div class="solution-computer" aria-hidden="true">
                <div class="solution-screen"><img src="./uncloud.png" width="64" height="64" alt="" /></div>
                <div class="solution-base"></div>
              </div>
            </div>
            <ul class="why-reasons" role="list">
${indent(reasons, 14)}
            </ul>
            <p class="compare-platforms">
              <span><span class="platform-mark platform-mac" aria-hidden="true"></span>Mac · macOS 12 or later</span>
              <span class="platform-soon"><span class="platform-mark platform-pc" aria-hidden="true"></span>Windows <small>coming soon</small></span>
            </p>
          </aside>
        </section>

        <section class="savings" id="savings" aria-labelledby="savings-heading">
          <div class="savings-copy">
            <p class="eyebrow">${esc(p.cmp.eyebrow)}</p>
            <h2 id="savings-heading">${esc(p.cmp.heading)}</h2>
            <p class="section-intro">${esc(p.cmp.intro)}</p>
          </div>
          <div class="savings-example">
            <table class="cost-table cost-table--${p.cmp.align}">
              <caption>${esc(p.cmp.caption)} <span>${esc(p.cmp.captionSub)}</span></caption>
              <thead><tr><th scope="col">${p.monthly ? "Over" : "Compare"}</th><th scope="col">${esc(p.cmp.colA)}</th><th scope="col">${esc(p.cmp.colB)}</th></tr></thead>
              <tbody>
${indent(rows, 16)}
              </tbody>
            </table>
            <p class="annual-total"><strong>${esc(p.cmp.boxBig)}</strong> <span>${esc(p.cmp.boxSmall)}</span></p>
            <p class="comparison-source"><a href="${esc(p.cmp.source)}">${esc(p.cmp.sourceLabel)} <span aria-hidden="true">↗</span></a></p>
          </div>
        </section>

        <section class="switch" id="switch" aria-labelledby="switch-heading">
          <div>
            <p class="eyebrow">${esc(p.sw.eyebrow)}</p>
            <h2 id="switch-heading">${esc(p.sw.heading)}</h2>
            <p class="section-intro">${esc(p.sw.intro)}</p>
            <p class="switch-more"><a href="/switch#${p.sw.section}">How imports and backup work <span aria-hidden="true">→</span></a></p>
          </div>
          <ol class="switch-steps" role="list">
${indent(steps, 12)}
          </ol>
        </section>

        <section class="video" id="video" aria-labelledby="video-heading">
          <div class="video-card">
            <div class="video-card__header">
              <p class="eyebrow">Video</p>
              <h2 id="video-heading">What Uncloud does</h2>
            </div>
            <div class="video-card__player">
              <iframe src="/video/embed" title="What Uncloud does" loading="lazy" allow="autoplay; encrypted-media; picture-in-picture; fullscreen" allowfullscreen referrerpolicy="strict-origin-when-cross-origin"></iframe>
            </div>
            <div class="video-card__footer">
              <p>Uncloud runs on a Mac you already own.</p>
              <a href="/video" target="_blank" rel="noopener noreferrer">Watch in a new tab <span aria-hidden="true">↗</span></a>
            </div>
          </div>
        </section>

        <section class="pricing" id="pricing" aria-labelledby="pricing-heading">
          <div class="section-heading">
            <p class="eyebrow">Price</p>
            <h2 id="pricing-heading">What you get for $99</h2>
          </div>
          <div class="pricing-card">
            <div class="pricing-offer">
              <h3>Uncloud Home</h3>
              <p class="price"><strong>$99</strong> <span>one-time</span></p>
              <p class="price-promise">No monthly storage fees.</p>
${indent(reserve("pricing"), 14)}
            </div>
            <div class="pricing-includes">
              <h3>Included</h3>
              <ul class="included-features" role="list">
                <li>Unlimited household members and devices</li>
                <li>A private account and files for each person</li>
                <li>Open files from anywhere</li>
                <li>Imports from Dropbox, Google Drive, iCloud, Evernote and Notion</li>
                <li>Software updates</li>
                <li>Runs on 1 Mac (macOS 12 or later)</li>
              </ul>
              <p class="addon-line"><span><strong>Optional add-on:</strong> nightly offsite backup with IDrive.</span></p>
              <p class="storage-note">Use as much storage as your computer and connected drives can hold. No storage tiers.</p>
            </div>
          </div>
        </section>

        <section class="faq" id="faq" aria-labelledby="faq-heading">
          <div class="section-heading">
            <p class="eyebrow">Questions</p>
            <h2 id="faq-heading">Common questions</h2>
          </div>
          <div class="faq-list">
${indent(faq, 12)}
          </div>
        </section>

        <section class="join" id="join" aria-labelledby="join-heading">
          <p class="eyebrow">Get Uncloud</p>
          <h2 id="join-heading">Get Uncloud for your Mac</h2>
          <div class="join-action" id="early-access">
${indent(reserve("close"), 12)}
          </div>
        </section>
      </main>

      <footer class="site-footer">
${indent(compareNav(slug), 8)}
        <div class="footer-links">
          <a class="partners-link" href="/help">Help</a>
          <a class="partners-link" href="/faq">FAQ</a>
          <a class="partners-link" href="/hardware">Buy more storage</a>
          <a class="partners-link" href="/partners">For Partners</a>
          <span class="social-links">
            <a id="instagram-footer" class="instagram-link" href="https://www.instagram.com/uncloudlife/" aria-label="Uncloud on Instagram">
              ${INSTAGRAM}
            </a>
            <a id="x-footer" class="x-link" href="https://x.com/uncloudlife" aria-label="Uncloud on X">
              ${X}
            </a>
            <a id="youtube-footer" class="youtube-link" href="https://www.youtube.com/@Uncloud-life" aria-label="Uncloud on YouTube">
              ${YOUTUBE}
            </a>
            <a id="github-footer" class="github-link" href="https://github.com/ethanteng/homebase" aria-label="Uncloud on GitHub">
              ${GITHUB}
            </a>
          </span>
        </div>
        <div class="footer-legal">
          <p>© 2026 Ethan Teng Consulting LLC</p>
          <a href="/privacy">Privacy</a>
          <a href="/terms">Terms</a>
        </div>
      </footer>
    </div>
  </body>
</html>
`;
}

export const file = (slug) => fileURLToPath(new URL(`./${slug}.html`, import.meta.url));

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  for (const slug of SLUGS) writeFileSync(file(slug), render(slug));
  console.log(`Wrote ${SLUGS.map((s) => `${s}.html`).join(", ")}`);
}
