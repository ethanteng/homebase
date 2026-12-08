// Evergreen acquisition pages: one template, copy swapped per page.
// Edit the copy here, then run `node landing/acquisition-pages.mjs` to rewrite the
// generated landing/<slug>.html files and commit them. landing/acquisition-pages.test.cjs
// fails when a generated page is out of step with this file.
import { writeFileSync } from "node:fs";
import { headerActions, footerNavigation } from "./site-navigation.mjs";
import { backupCallout } from "./backup-marketing.mjs";
import { fileURLToPath } from "node:url";

const ORIGIN = "https://www.uncloud.life";
const SRC = "U.S. prices · USD · monthly billing · checked October 2026";

const A = {
  cost: { q: "What does Uncloud cost?", a: "$99, paid once. Household members, devices, files, imported notes, password vaults, email, chat, remote access, imports and updates are included." },
  storage: { q: "How much storage do I get?", a: "As much as your Mac and connected drives can hold. To get more room, add a bigger drive. There are no storage tiers or per-person charges." },
  family: { q: "Does everyone get their own space?", a: "Yes. Each person gets their own account and private files. There’s no limit on household members or devices." },
  platform: { q: "What devices can I use with Uncloud?", a: "Install Uncloud on a Mac with macOS 12 or later. Everyone in your household can access their cloud from a browser on their computer, tablet or phone, including Windows and Android devices." },
  privacy: { q: "Where do my files live?", a: "On your own Mac and drives. Each person has a private space, and files are encrypted when they travel between your devices." },
};

const priceRows = (a1, a3, a5) => [
  { label: "1 year", a: a1, b: "$99" },
  { label: "3 years", a: a3, b: "$99" },
  { label: "5 years", a: a5, b: "$99" },
];

// The password manager pages share these answers, the steps up to the import, and the price note.
const PW_SRC = "U.S. price · USD · billed yearly · checked December 2026";
const PW = {
  read: { q: "Can Uncloud read my passwords?", a: "No. Each vault is encrypted on your own devices with your master password before it reaches your Mac. Admins can turn a vault off or delete it, but can’t open it. Uncloud never sees your master password." },
  asleep: { q: "Do passwords fill in when my Mac is asleep?", a: "Yes. Bitwarden’s apps keep a copy of your vault, so passwords fill in while your Mac is asleep or offline. New and changed passwords save once it’s back." },
  forgot: { q: "What if I forget my master password?", a: "Nobody can reset it, Uncloud included. Set up emergency access first: someone you trust in your household can then set a new master password for you, after a wait you choose." },
  apps: { q: "Which apps do I use?", a: "Bitwarden’s free apps for iPhone, Android, Mac and Windows, and its browser extensions. You point them at your Uncloud instead of Bitwarden’s servers. Uncloud isn’t affiliated with Bitwarden." },
  ports: { q: "Do I need to open ports on my router?", a: "No. Turn on Access from anywhere in Uncloud, and Bitwarden’s apps reach your vault through it." },
};
const turnOn = { title: "Turn on Passwords", body: "In Settings, turn on the password vault. In People, give each person a vault." };

// The notes pages share these: the price note, sharing, the layout a saved page takes, and what else comes with Uncloud.
// Both prices are the yearly-billing ones, the least a subscriber pays, so the savings are understated, not overstated.
const NOTES_SRC = "U.S. price · USD · billed yearly · checked December 2026";
const shareNotes = (it) => ({ title: "Change it, and share it.", body: `Edit text, lists and checklists. Send a link to look at, comment on or edit a ${it}.` });
const shareFaq = (it) => ({ q: `Can I share a ${it}?`, a: `Yes. Make a link that lets people look at it, comment on it or edit it. They don’t need an account.` });
const layoutFaq = (them, from) => ({ q: `How do my ${them.toLowerCase()} open in Uncloud?`, a: `Imported ${them.toLowerCase()} open as browser-readable pages, with their content and attachments. Uncloud previews formatting changes before you save an edit. Your original export is kept.` });
const filesToo = { title: "$99 once, files included.", body: "No yearly fee. Uncloud keeps your household’s files, passwords, emails and chats too." };

const install = { title: "Install Uncloud", body: "It runs on a Mac with macOS 12 or later." };
const noFee = (body) => ({ title: "No monthly fee.", body });
const anywhere = { title: "Open files from anywhere.", body: "Use any phone, computer or browser. Each person gets their own private account." };

export const PAGES = {
  "dropbox-alternative": {
    label: "Dropbox alternative",
    title: "Dropbox Alternative With No Monthly Fee | Uncloud",
    description: "A Dropbox alternative that runs on your own Mac. Uncloud copies your Dropbox files and lets you open them from any device. $99, paid once.",
    h1a: "Uncloud brings your Dropbox files home.", h1b: "Pay once, not monthly.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud copies your files from Dropbox to your Mac. Everyone in your household can open their files from any device.",
    why: [
      noFee("Pay $99 once. Store as much as your Mac and drives can hold."),
      { title: "Copies your Dropbox files.", body: "Sign in to Dropbox from Uncloud and choose what to copy. Nothing in your Dropbox is changed." },
      anywhere,
    ],
    monthly: 1999,
    cmp: { heading: "Dropbox Family vs. Uncloud over 5 years", intro: "Dropbox Family renews every month. Uncloud is a one-time purchase for your household, using your own storage.", caption: "Example: Dropbox Family · 2 TB", captionSub: SRC, colA: "Dropbox Family", colB: "Uncloud", align: "right", rows: priceRows("$239.88", "$719.64", "$1,199.40"), boxBig: "$1,100.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://www.dropbox.com/buy?_tk=plus_last_button", sourceLabel: "Dropbox pricing" },
    sw: { section: "dropbox", heading: "How to move from Dropbox", intro: "Setup takes about 5 minutes. Then copy your files over.",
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
    h1a: "Uncloud brings your Google files and photos home.", h1b: "Use the storage you own.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your files on your Mac instead of in Google Drive. Everyone in your household can open their files from any device.",
    why: [
      noFee("Pay $99 once instead of a monthly Google One plan."),
      { title: "Add space with a drive.", body: "When you need more room, plug a drive into your Mac instead of upgrading a plan." },
      anywhere,
    ],
    monthly: 999,
    cmp: { heading: "Google’s 2 TB plan vs. Uncloud over 5 years", intro: "Compare the cost of a paid 2 TB Google plan with the one-time Uncloud Home license.", caption: "Example: Google One · 2 TB", captionSub: SRC, colA: "Google One · 2 TB", colB: "Uncloud", align: "right", rows: priceRows("$119.88", "$359.64", "$599.40"), boxBig: "$500.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://one.google.com/about/plans", sourceLabel: "Google One pricing" },
    sw: { section: "google", heading: "How to move from Google Drive", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Download with Google Takeout", body: "Ask Google for a copy of your Drive and Photos. Google emails you when it’s ready." },
        { title: "Add it to Uncloud", body: "Choose Add files, then Google, and add the download. Docs, Sheets and Slides become Word, Excel and PowerPoint files." },
      ] },
    faq: [
      { q: "How do I move my Google Drive files to Uncloud?", a: "Use Google Takeout to download your Drive and Google Photos. In Uncloud, choose Add files, then Google, and add the zip files. Photos go into a folder for each year, and Docs, Sheets and Slides become Word, Excel and PowerPoint files." },
      { q: "Can I bring my photos and email home too?", a: "Yes. Import existing Google Photos libraries using Takeout and connect compatible email accounts to keep a searchable copy of your mail on your Mac." },
      A.privacy, A.storage, A.cost, A.platform,
    ],
  },
  "icloud-alternative": {
    label: "iCloud alternative",
    title: "iCloud Alternative With No Monthly Storage Fee | Uncloud",
    description: "An iCloud Drive alternative that runs on your own Mac. Import your iCloud Drive files and photos, open them from any device, and pay $99 once.",
    h1a: "Uncloud keeps your files and photos", h1b: "on your own Mac.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your iCloud Drive files and photos on your Mac. Everyone in your household can open their files from any device.",
    why: [
      { title: "Uses the space you already have.", body: "Store files on your Mac and connected drives. There are no storage tiers." },
      noFee("Pay $99 once for your whole household."),
      { title: "Open files from anywhere.", body: "Use any phone, computer or browser, at home or away." },
    ],
    monthly: 999,
    cmp: { heading: "iCloud+ 2 TB vs. Uncloud over 5 years", intro: "Compare the cost of a paid 2 TB iCloud+ plan with the one-time Uncloud Home license.", caption: "Example: iCloud+ · 2 TB", captionSub: SRC, colA: "iCloud+", colB: "Uncloud", align: "right", rows: priceRows("$119.88", "$359.64", "$599.40"), boxBig: "$500.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://support.apple.com/en-us/108047", sourceLabel: "iCloud+ pricing" },
    sw: { section: "icloud", heading: "How to move from iCloud", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Request your iCloud data", body: "Ask Apple for a copy of your iCloud Drive and Photos at privacy.apple.com. It can take a few days." },
        { title: "Add it to Uncloud", body: "Choose Add files, then iCloud, and add the download. Photos go into a folder for each year." },
      ] },
    faq: [
      { q: "How do I move my iCloud files to Uncloud?", a: "Request a copy of your iCloud Drive and Photos at privacy.apple.com. When Apple emails you that it’s ready, download the zip files. In Uncloud, choose Add files, then iCloud, and add them all at once." },
      { q: "Can I import my existing iCloud photo library?", a: "Yes. Bring in an Apple data export or export your photos from the Photos app. Uncloud organizes imported photos by year." },
      A.family,
      { q: "Can I open my files on my iPhone?", a: "Yes. Sign in from Safari or any browser to open your Uncloud files at home or away." },
      A.cost, A.platform,
    ],
  },
  "onedrive-alternative": {
    label: "OneDrive alternative",
    title: "OneDrive Alternative With No Monthly Fee | Uncloud",
    description: "A OneDrive alternative that runs on your own Mac. Copy your OneDrive files over and open them from any device. No storage tiers. $99, paid once.",
    h1a: "Uncloud gives your household", h1b: "storage you own.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Uncloud stores your files on your Mac instead of in OneDrive. Everyone in your household can open their files from any device.",
    why: [
      { title: "$99 for your whole household.", body: "One purchase covers everyone. There are no per-person fees." },
      { title: "No storage tiers.", body: "Store as much as your Mac and connected drives can hold." },
      anywhere,
    ],
    monthly: 1299,
    cmp: { heading: "Microsoft 365 Family vs. Uncloud over 5 years", intro: "Compare the cost of a Microsoft 365 Family subscription with the one-time Uncloud Home license.", caption: "Example: Microsoft 365 Family", captionSub: SRC, colA: "Microsoft 365 Family", colB: "Uncloud", align: "right", rows: priceRows("$155.88", "$467.64", "$779.40"), boxBig: "$680.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://www.microsoft.com/en-us/microsoft-365/buy/compare-all-microsoft-365-products", sourceLabel: "Microsoft 365 pricing" },
    sw: { section: "other", heading: "How to move from OneDrive", intro: "Setup takes about 5 minutes. Then copy your files over.",
      steps: [
        install,
        { title: "Download your OneDrive files", body: "Choose Always keep on this device, or download your files from OneDrive on the web." },
        { title: "Add them to Uncloud", body: "Choose Add files, then This device. Your OneDrive files aren’t changed." },
      ] },
    faq: [
      { q: "How do I move my OneDrive files to Uncloud?", a: "Set your OneDrive folder to Always keep on this device, or download your files from the web. In Uncloud, choose Add files, then This device, and select the downloaded folder." },
      { q: "Can I keep my existing Word and Excel files?", a: "Yes. Copy your documents and spreadsheets from a downloaded or synced OneDrive folder into your own file space." },
      A.family, A.storage, A.cost, A.platform,
    ],
  },
  "evernote-alternative": {
    label: "Evernote alternative",
    title: "Evernote Alternative With No Yearly Fee | Uncloud",
    description: "An Evernote alternative on your own Mac. Uncloud imports your notebooks, and each note opens as a page you can read, change and share. $99 once.",
    h1a: "Uncloud gives your Evernote notes", h1b: "a home of their own.",
    lede: "Your notes and files on a Mac you already own.",
    detail: "Uncloud imports your Evernote notebooks. Each note opens as a page you can read, change and share, from any phone or computer.",
    benefits: ["5-minute setup", "Change your notes", "Share with a link"],
    why: [
      { title: "Every note, still open.", body: "Each note opens as a page in any browser, with its attachments beside it." },
      shareNotes("note"),
      filesToo,
    ],
    monthly: 825,
    cmp: { heading: "Evernote Starter vs. Uncloud over 5 years", intro: "Evernote Starter renews every year. Uncloud is one purchase, and it keeps your household’s files and passwords too.", caption: "Example: Evernote Starter", captionSub: NOTES_SRC, colA: "Evernote Starter", colB: "Uncloud", align: "right", rows: priceRows("$99.00", "$297.00", "$495.00"), boxBig: "$396.00", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://evernote.com/compare-plans", sourceLabel: "Evernote plans" },
    vs: { heading: "What you can do with your notes", intro: "Keep your existing notes on your Mac, with their attachments, and open, edit or share them from your browser.", caption: "Evernote vs. Uncloud", colA: "Evernote", colB: "Uncloud", rows: [
      { label: "Notes are kept", a: "On Evernote’s servers", b: "On your Mac" },
      { label: "Read and change notes", a: "Yes", b: "Yes" },
      { label: "Share a note", a: "Yes", b: "Yes, by link" },
    ], note: "Evernote’s features as its plans page lists them.", source: "https://evernote.com/compare-plans", sourceLabel: "Evernote plans" },
    sw: { section: "evernote", more: { href: "/help#from-evernote", label: "How importing from Evernote works" }, heading: "How to move from Evernote", intro: "Setup takes about 5 minutes. Then bring your notebooks over.",
      steps: [
        install,
        { title: "Export your notebooks", body: "In the Evernote app on a Mac or PC, export each notebook as an ENEX file." },
        { title: "Add them to Uncloud", body: "Choose Add files, then Evernote. Each notebook becomes a folder, with a page for each note." },
      ] },
    faq: [
      { q: "How do I move my notes from Evernote?", a: "In the Evernote app on a Mac or PC, right-click a notebook, choose Export notebook…, then ENEX. In Uncloud, choose Add files, then Evernote, and add the files. Each notebook becomes a folder, and each note a page, with its attachments beside it. Compare the number of notes Uncloud shows with Evernote before you cancel." },
      { q: "What can I do with my imported notes?", a: "Read, update and share your existing notes. Edit text, headings, links, lists and checklists." },
      layoutFaq("Notes", "Evernote", "colors, columns and callout boxes"),
      shareFaq("note"),
      { q: "What about encrypted text in my notes?", a: "It stays encrypted. You need your Evernote passphrase to read it." },
      A.cost, A.platform,
    ],
    close: "Pay $99 once for your notes, files and passwords.",
  },
  "notion-alternative": {
    label: "Notion alternative",
    title: "Notion Alternative for Your Pages, $99 Once | Uncloud",
    description: "A Notion alternative on your own Mac. Uncloud imports your workspace with its folders and links, and you can read, change and share pages. $99 once.",
    h1a: "Uncloud brings your Notion pages", h1b: "onto the Mac you own.",
    lede: "Your pages and files on a Mac you already own.",
    detail: "Uncloud imports your Notion workspace, with its folders and the links between pages. Each page opens in any browser, ready to read, change and share.",
    benefits: ["5-minute setup", "Change your pages", "Share with a link"],
    why: [
      { title: "Your workspace, as it was.", body: "Pages keep their folders and names, and links between them still work." },
      shareNotes("page"),
      filesToo,
    ],
    monthly: 1000,
    cmp: { heading: "Notion Plus vs. Uncloud over 5 years", intro: "Notion Plus renews every year. Uncloud is one purchase, and it keeps your household’s files and passwords too.", caption: "Example: Notion Plus · 1 member", captionSub: NOTES_SRC, colA: "Notion Plus", colB: "Uncloud", align: "right", rows: priceRows("$120.00", "$360.00", "$600.00"), boxBig: "$501.00", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://www.notion.com/pricing", sourceLabel: "Notion pricing" },
    vs: { heading: "What you can do with your pages", intro: "Bring your existing workspace pages home with their folders, links and attachments. Read, edit and share them from your browser.", caption: "Notion vs. Uncloud", colA: "Notion", colB: "Uncloud", rows: [
      { label: "Pages are kept", a: "On Notion’s servers", b: "On your Mac" },
      { label: "Folders and links between pages", a: "Yes", b: "Yes" },
      { label: "Read and change pages", a: "Yes", b: "Yes" },
      { label: "Share a page", a: "Yes", b: "Yes, by link" },
    ], note: "Notion’s features as its pricing page lists them.", source: "https://www.notion.com/pricing", sourceLabel: "Notion pricing" },
    sw: { section: "notion", more: { href: "/help#from-notion", label: "How importing from Notion works" }, heading: "How to move from Notion", intro: "Setup takes about 5 minutes. Then bring your pages over.",
      steps: [
        install,
        { title: "Export from Notion", body: "In Notion on a computer, choose Settings, General, then Export all workspace content, as HTML. Notion emails you when it’s ready." },
        { title: "Add the zip to Uncloud", body: "Choose Add files, then Notion, and add the zip file as it is. Your pages keep their folders and links." },
      ] },
    faq: [
      { q: "How do I move my pages from Notion?", a: "In Notion on a computer, go to Settings, then General, and choose Export all workspace content. Choose HTML and keep Include subpages on. For one page and the pages inside it, choose ••• at the top of the page, then Export. In Uncloud, choose Add files, then Notion, and add the zip file without opening it first. Compare the number of pages Uncloud shows with Notion before you cancel." },
      { q: "What can I do with imported pages?", a: "Read, update and share your existing pages. Edit text, headings, links, lists, checklists and existing table content." },
      layoutFaq("Pages", "Notion", "colors, columns, callout boxes and toggles"),
      shareFaq("page"),
      A.cost, A.platform,
    ],
    close: "Pay $99 once for your pages, files and passwords.",
  },
  "1password-alternative": {
    label: "1Password alternative",
    title: "1Password Alternative on Your Own Mac, $99 Once | Uncloud",
    description: "A 1Password alternative that keeps your household’s passwords on your own Mac. Works with Bitwarden’s free apps. Stores your files too. $99 once.",
    h1a: "Uncloud keeps your password vault", h1b: "on your own Mac.",
    lede: "Your passwords and files on a Mac you already own.",
    detail: "Each person gets a password vault on your Mac and fills in passwords with Bitwarden’s free apps. Uncloud stores your household’s files too.",
    why: [
      { title: "Your vault stays on your Mac.", body: "It’s encrypted on your devices with your master password. Uncloud can’t open it." },
      { title: "Bitwarden’s free apps.", body: "Fill in passwords on iPhone, Android, Mac, Windows and in your browser." },
      { title: "$99 once, files included.", body: "No yearly fee. Store your files from Dropbox, Google Drive, iCloud, Evernote and Notion." },
    ],
    monthly: 599,
    cmp: { heading: "1Password Families vs. Uncloud over 5 years", intro: "1Password Families renews every year. Uncloud is one purchase, and it stores your household’s files too.", caption: "Example: 1Password Families · 5 people", captionSub: PW_SRC, colA: "1Password Families", colB: "Uncloud", align: "right", rows: priceRows("$71.88", "$215.64", "$359.40"), boxBig: "$260.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://1password.com/pricing/password-manager", sourceLabel: "1Password pricing" },
    vs: { heading: "Where your vault is kept", intro: "Both encrypt your vault on your devices. The difference is where it’s stored.", caption: "1Password Families vs. Uncloud", colA: "1Password Families", colB: "Uncloud", rows: [
      { label: "Vaults are stored", a: "On 1Password’s servers", b: "On your Mac" },
      { label: "Who can open your vault", a: "Only you", b: "Only you" },
      { label: "People", a: "5", b: "Unlimited" },
      { label: "Apps", a: "1Password’s", b: "Bitwarden’s free apps" },
    ], note: "On November 25, 2026, 1Password said an attacker had copied customer names and email addresses. It says vaults weren’t accessed.", source: "https://techcrunch.com/2026/11/25/1password-said-hackers-broke-into-its-internal-systems-but-customer-passwords-are-safe/", sourceLabel: "TechCrunch" },
    sw: { section: "other", more: { href: "/help#passwords-import", label: "How importing passwords works" }, heading: "How to move from 1Password", intro: "Setup takes about 5 minutes. Then bring your passwords over.",
      steps: [
        install,
        turnOn,
        { title: "Import from 1Password", body: "Export your data from the 1Password app, then import the file into your vault." },
      ] },
    faq: [
      { q: "How do I move my passwords from 1Password?", a: "Export your data from the 1Password desktop app. In your Uncloud vault, open Tools, then Import data, choose 1Password, and add the file. The export holds every password in plain text, so delete it when you’re done." },
      PW.read, PW.asleep, PW.forgot, PW.apps,
      { q: "What happened at 1Password in November 2026?", a: "On November 25, 2026, 1Password said an attacker had used an employee’s GitHub account to copy customer names and email addresses. It says vaults weren’t accessed." },
      PW.ports, A.cost, A.platform,
    ],
    close: "Pay $99 once for your passwords and files.",
  },
  "lastpass-alternative": {
    label: "LastPass alternative",
    title: "LastPass Alternative on Your Own Mac, $99 Once | Uncloud",
    description: "A LastPass alternative that keeps your household’s passwords on your own Mac. Works with Bitwarden’s free apps. Stores your files too. $99 once.",
    h1a: "Uncloud puts your password vault", h1b: "back in your hands.",
    lede: "Your passwords and files on a Mac you already own.",
    detail: "Each person gets a password vault on your Mac and fills in passwords with Bitwarden’s free apps. Uncloud stores your household’s files too.",
    why: [
      { title: "Your vault stays on your Mac.", body: "It’s encrypted on your devices with your master password. Uncloud can’t open it." },
      { title: "Bitwarden’s free apps.", body: "Fill in passwords on iPhone, Android, Mac, Windows and in your browser." },
      { title: "$99 once, files included.", body: "No yearly fee. Store your files from Dropbox, Google Drive, iCloud, Evernote and Notion." },
    ],
    monthly: 400,
    cmp: { heading: "LastPass Families vs. Uncloud over 5 years", intro: "LastPass Families renews every year. Uncloud is one purchase, and it stores your household’s files too.", caption: "Example: LastPass Families · 6 people", captionSub: PW_SRC, colA: "LastPass Families", colB: "Uncloud", align: "right", rows: priceRows("$48.00", "$144.00", "$240.00"), boxBig: "$141.00", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://perspectives.lastpass.com/choosing-a-password-manager-for-your-family-what-lastpass-families-includes", sourceLabel: "LastPass Families pricing" },
    vs: { heading: "Where your vault is kept", intro: "Both encrypt your vault on your devices. The difference is where it’s stored.", caption: "LastPass Families vs. Uncloud", colA: "LastPass Families", colB: "Uncloud", rows: [
      { label: "Vaults are stored", a: "On LastPass’s servers", b: "On your Mac" },
      { label: "Who can open your vault", a: "Only you", b: "Only you" },
      { label: "People", a: "6", b: "Unlimited" },
      { label: "Apps", a: "LastPass’s", b: "Bitwarden’s free apps" },
    ], note: "In December 2022, LastPass said attackers had copied backups of customers’ encrypted vaults.", source: "https://blog.lastpass.com/posts/2022/12/notice-of-recent-security-incident", sourceLabel: "LastPass" },
    sw: { section: "other", more: { href: "/help#passwords-import", label: "How importing passwords works" }, heading: "How to move from LastPass", intro: "Setup takes about 5 minutes. Then bring your passwords over.",
      steps: [
        install,
        turnOn,
        { title: "Import from LastPass", body: "Export your vault from LastPass as a CSV file, then import it into your vault." },
      ] },
    faq: [
      { q: "How do I move my passwords from LastPass?", a: "Export your vault from LastPass as a CSV file. In your Uncloud vault, open Tools, then Import data, choose LastPass, and add the file. The export holds every password in plain text, so delete it when you’re done." },
      PW.read, PW.asleep, PW.forgot, PW.apps,
      { q: "What happened at LastPass?", a: "In December 2022, LastPass said attackers had copied backups of customers’ encrypted vaults. Vaults with weak master passwords could then be cracked. In June 2026, LastPass said customer names, contact details and support records were copied through a vendor, and that vaults weren’t accessed." },
      PW.ports, A.cost, A.platform,
    ],
    close: "Pay $99 once for your passwords and files.",
  },

};


// Personal-cloud comparisons, checked against official product documentation in December 2026.
const personalComparisons = {
  "uncloud-vs-nextcloud": {
    "label": "Uncloud vs. Nextcloud",
    "title": "Uncloud vs. Nextcloud: Personal Cloud for Home",
    "description": "Compare Nextcloud and Uncloud: a broad self-hosted workspace versus an integrated personal cloud app on a Mac you already own.",
    "h1a": "Uncloud is your personal cloud.",
    "h1b": "Just install one Mac app.",
    "lede": "An alternative for individuals and households.",
    "detail": "Nextcloud is a powerful private productivity platform. Uncloud brings household files, imported notes, password vaults, email and chats together in an app installed on your existing Mac.",
    "why": [
      {
        "title": "Install one Mac app.",
        "body": "No Docker stack to deploy. Uncloud packages its services and guides you through remote access."
      },
      {
        "title": "Designed around household life.",
        "body": "Private accounts, easy imports, chat guests, email retention and integrated password vaults."
      },
      {
        "title": "Keep your Mac and drives.",
        "body": "Use a compatible Mac you own; you choose the storage."
      }
    ],
    "benefits": [
      "No new operating system",
      "Household accounts",
      "$99 once"
    ],
    "cmp": {
      "heading": "Two different kinds of private cloud",
      "intro": "Both approaches put your data on hardware you control. Nextcloud offers a broad workspace and guided server installation or hosting; Uncloud brings everyday household tools together in one Mac app.",
      "caption": "Self-hosted Nextcloud vs. Uncloud",
      "captionSub": "Product capabilities vary by setup and optional apps.",
      "colA": "Nextcloud",
      "colB": "Uncloud",
      "align": "left",
      "rows": [
        {
          "label": "Core focus",
          "a": "Files, office, groupware, chat and apps",
          "b": "Integrated household personal cloud"
        },
        {
          "label": "Installation",
          "a": "Guided Docker AIO, other server installs or hosting",
          "b": "Native Mac app"
        },
        {
          "label": "Passwords",
          "a": "Additional apps / integrations",
          "b": "Integrated Vaultwarden, compatible clients"
        },
        {
          "label": "Communication",
          "a": "Mail, Talk chat and video calls",
          "b": "Local email copy and household chat"
        },
        {
          "label": "Price",
          "a": "Free self-hosted options; hosting varies",
          "b": "$99 once"
        }
      ],
      "boxBig": "One app",
      "boxSmall": "on the Mac you already own",
      "source": "https://nextcloud.com/hub/",
      "sourceLabel": "Nextcloud Hub features"
    },
    "sw": {
      "section": "other",
      "heading": "Move files from Nextcloud",
      "intro": "Copy your files without committing to a full migration first.",
      "steps": [
        {
          "title": "Install Uncloud",
          "body": "Choose the folder or drive for your personal cloud."
        },
        {
          "title": "Copy your files",
          "body": "Use the local folder synced by Nextcloud’s desktop app, or an export."
        },
        {
          "title": "Verify and add your household",
          "body": "Check what arrived and set up individual accounts. Other Nextcloud app data may need separate exports."
        }
      ]
    },
    "faq": [
      {
        "q": "Does Uncloud run Nextcloud underneath?",
        "a": "No. Uncloud is its own application; it bundles components including Syncthing and Vaultwarden and uses Tailscale for remote access."
      },
      {
        "q": "How is Uncloud different from Nextcloud?",
        "a": "Uncloud installs as a Mac application and integrates household files, imported notes, password vaults, mail and chat, with guided migration and remote access."
      }
    ]
  },
  "uncloud-vs-umbrel": {
    "label": "Uncloud vs. Umbrel",
    "title": "Uncloud vs. Umbrel: One App or a Home Server OS?",
    "description": "Compare Uncloud and Umbrel. Run an integrated household personal cloud on your existing Mac, or use umbrelOS with its flexible app ecosystem.",
    "h1a": "Uncloud turns your Mac into a personal cloud.",
    "h1b": "Keep macOS. Install one app.",
    "lede": "An alternative to running a home server OS.",
    "detail": "Umbrel makes running a home server and adding applications approachable. Uncloud is a Mac app with a focused set of integrated household features, without installing a separate operating system.",
    "why": [
      {
        "title": "Keep your existing Mac setup.",
        "body": "Install Uncloud as an app, without replacing macOS or setting up a virtual machine."
      },
      {
        "title": "One household experience.",
        "body": "Files, imported notes, passwords, mail and chat are already part of the product."
      },
      {
        "title": "Built to move your data home.",
        "body": "Guided imports and built-in remote access help you get started."
      }
    ],
    "benefits": [
      "Keep macOS",
      "No separate app stack",
      "$99 once"
    ],
    "cmp": {
      "heading": "Integrated app or flexible home server?",
      "intro": "Both can use hardware you already own. Umbrel also offers preconfigured appliances and built-in file and photo tools.",
      "caption": "Umbrel vs. Uncloud",
      "captionSub": "Compared December 2026",
      "colA": "Umbrel",
      "colB": "Uncloud",
      "align": "left",
      "rows": [
        {
          "label": "Product",
          "a": "umbrelOS and optional hardware",
          "b": "Native Mac app"
        },
        {
          "label": "Existing hardware",
          "a": "Compatible hardware or VM",
          "b": "Compatible Mac with existing macOS"
        },
        {
          "label": "Core tools",
          "a": "Built-in Files and Photos; app store",
          "b": "Files, notes, passwords, email, chats"
        },
        {
          "label": "Additional apps",
          "a": "Broad ecosystem, including media and local AI",
          "b": "Focused integrated household tools"
        },
        {
          "label": "Price",
          "a": "Free for personal use; hardware optional",
          "b": "$99 once"
        }
      ],
      "boxBig": "No new OS",
      "boxSmall": "install Uncloud like any other Mac app",
      "source": "https://umbrel.com/downloads",
      "sourceLabel": "Umbrel installation and licensing"
    },
    "sw": {
      "section": "other",
      "heading": "Bring your files from Umbrel",
      "intro": "Uncloud is a separate product, not an umbrelOS app.",
      "steps": [
        {
          "title": "Install on your Mac",
          "body": "Use a compatible Mac and choose storage."
        },
        {
          "title": "Export or copy your files",
          "body": "Copy files from your Umbrel to a local folder or drive, then import into Uncloud."
        },
        {
          "title": "Set up your household",
          "body": "Verify the imported files and connect household accounts. Separate apps may need their own export."
        }
      ]
    },
    "faq": [
      {
        "q": "Do I have to buy Umbrel hardware?",
        "a": "No. Umbrel provides downloads for compatible hardware and virtual machines. Uncloud’s distinction is that it installs as an application on an existing Mac, not that it is the only option that reuses hardware."
      },
      {
        "q": "How is Uncloud different from Umbrel?",
        "a": "Uncloud runs as an app on your existing Mac, with household files, imported notes, passwords, email and chat integrated from the start."
      }
    ]
  },
  "uncloud-vs-beestation": {
    "label": "Uncloud vs. BeeStation",
    "title": "Uncloud vs. BeeStation: Use the Mac You Already Own",
    "description": "Compare Synology BeeStation’s dedicated storage appliance with Uncloud, a $99 personal cloud app for files, passwords, email and chats on your Mac.",
    "h1a": "Uncloud turns your existing Mac into a personal cloud.",
    "h1b": "No dedicated appliance required.",
    "lede": "A software-first personal cloud.",
    "detail": "BeeStation offers a convenient dedicated storage and photo appliance. If you own a suitable Mac, Uncloud turns it into a household cloud with files, imported notes, passwords, email and chat.",
    "why": [
      {
        "title": "No dedicated appliance required.",
        "body": "Use a compatible Mac and its internal or connected storage."
      },
      {
        "title": "More than files and photos.",
        "body": "Keep your household’s notes, password vaults, email and conversations together."
      },
      {
        "title": "Room for your household.",
        "body": "The license includes unlimited household members and devices, with storage limited by your drives."
      }
    ],
    "benefits": [
      "Reuse your Mac",
      "Choose your drives",
      "$99 once"
    ],
    "cmp": {
      "heading": "Software or a dedicated storage appliance?",
      "intro": "BeeStation is a dedicated storage and photo appliance. Uncloud turns a Mac you already own into a broader household personal cloud.",
      "caption": "Synology BeeStation vs. Uncloud",
      "captionSub": "BeeStation features vary by model.",
      "colA": "BeeStation",
      "colB": "Uncloud",
      "align": "left",
      "rows": [
        {
          "label": "Product",
          "a": "Dedicated hardware appliance",
          "b": "App on an existing Mac"
        },
        {
          "label": "Storage",
          "a": "Built-in capacity depends on model",
          "b": "Mac and connected drives"
        },
        {
          "label": "Household",
          "a": "Invite up to eight people",
          "b": "No per-person license limit"
        },
        {
          "label": "Other tools",
          "a": "Files, photos and computer backup",
          "b": "Files, notes, passwords, email and chats"
        },
        {
          "label": "Purchase",
          "a": "Buy a BeeStation device",
          "b": "$99 software license"
        }
      ],
      "boxBig": "Use your Mac",
      "boxSmall": "instead of buying another appliance",
      "source": "https://bee.synology.com/en-us/BeeStation/Plus-Series",
      "sourceLabel": "Synology BeeStation features"
    },
    "sw": {
      "section": "other",
      "heading": "Move your files to Uncloud",
      "intro": "Keep your BeeStation intact while you check your copied data.",
      "steps": [
        {
          "title": "Install Uncloud",
          "body": "Use a Mac with enough internal or connected storage."
        },
        {
          "title": "Copy your existing files",
          "body": "Export or sync files to a folder on your Mac and add them to Uncloud."
        },
        {
          "title": "Verify your library",
          "body": "Compare the originals and copies before retiring any device. Photo albums and metadata may need separate exports."
        }
      ]
    },
    "faq": [
      {
        "q": "Does Uncloud need a Synology device?",
        "a": "No. The supported consumer host is a compatible Mac running macOS 12 or later."
      },
      {
        "q": "What can my household keep in Uncloud?",
        "a": "Each household member gets their own file space, imported notes, a password vault and compatible email accounts. Household chats bring everyone together."
      }
    ]
  }
};
for (const [slug,page] of Object.entries(personalComparisons)) {
  page.faq.push(A.family,A.cost,A.platform);
  PAGES[slug] = page;
}

// Benefit-first editorial copy. The competitor is named in the eyebrow and the
// factual reference panel; the H1 always describes Uncloud, never the competitor.
const COMPARISON_HEROES = {
  "dropbox-alternative": {
    "name": "Dropbox",
    "ours": "Your files on your own Mac.",
    "other": "Cloud storage with a recurring Family plan.",
    "detail": "Move your Dropbox files onto the Mac you already own with Uncloud. Give everyone at home their own file space, access it from anywhere, and pay $99 once for your household.",
    "benefits": [
      "One-time purchase",
      "Private household accounts",
      "Guided Dropbox import"
    ]
  },
  "google-drive-alternative": {
    "name": "Google Drive",
    "ours": "Your Mac, your storage.",
    "other": "Cloud storage with a recurring Google One plan.",
    "detail": "Import existing Google Drive files and photo libraries into Uncloud, keep them on your Mac and connected drives, and access them from your devices.",
    "benefits": [
      "Google Takeout import",
      "Storage you control",
      "$99 once"
    ]
  },
  "icloud-alternative": {
    "name": "iCloud",
    "ours": "Your own storage, not another tier.",
    "other": "Cloud storage with a recurring iCloud+ plan.",
    "detail": "Bring your existing iCloud Drive files and photo library home with Uncloud. Choose the storage on your Mac or connected drives and open your files from anywhere.",
    "benefits": [
      "Import existing libraries",
      "Your own drives",
      "$99 once"
    ]
  },
  "onedrive-alternative": {
    "name": "OneDrive",
    "ours": "One purchase for the household.",
    "other": "Cloud storage with a recurring Microsoft 365 plan.",
    "detail": "Copy your OneDrive files to a Mac you already own. Uncloud gives everyone a private space, remote access, and room to grow with the drives you choose.",
    "benefits": [
      "No storage tiers",
      "Household accounts",
      "$99 once"
    ]
  },
  "evernote-alternative": {
    "name": "Evernote",
    "ours": "Your existing notebooks, kept at home.",
    "other": "Hosted notes with a recurring Starter plan.",
    "detail": "Import your existing Evernote notebooks into Uncloud. Read, edit and share those notes in your browser, keep the attachments and originals, and get a personal cloud for the rest of your digital life too.",
    "benefits": [
      "Import notebooks",
      "Read, edit and share",
      "$99 once"
    ]
  },
  "notion-alternative": {
    "name": "Notion",
    "ours": "Your imported pages and files, together.",
    "other": "Hosted workspace with a recurring Plus plan.",
    "detail": "Bring existing Notion pages, folders, links and attachments into Uncloud. Read, edit and share imported pages alongside your household’s files, passwords, email and chats.",
    "benefits": [
      "Import pages",
      "Keep folders and links",
      "$99 once"
    ]
  },
  "1password-alternative": {
    "name": "1Password",
    "ours": "Private vaults and a household cloud.",
    "other": "Hosted password vaults with a recurring Families plan.",
    "detail": "Uncloud hosts each person’s encrypted password vault on your Mac, with autofill through Bitwarden’s free apps and browser extensions. Your household gets files, notes, email and chats in the same personal cloud.",
    "benefits": [
      "Device-side vault encryption",
      "Compatible autofill apps",
      "$99 once"
    ]
  },
  "lastpass-alternative": {
    "name": "LastPass",
    "ours": "Your encrypted vault, stored at home.",
    "other": "Hosted password vaults with a recurring Families plan.",
    "detail": "Bring your passwords over to a vault hosted on your Mac with Uncloud. Use Bitwarden’s free apps for autofill and get your household’s files, notes, email and chats in the same personal cloud.",
    "benefits": [
      "Device-side vault encryption",
      "Household accounts",
      "$99 once"
    ]
  },
  "uncloud-vs-nextcloud": {
    "name": "Nextcloud",
    "ours": "One integrated household app.",
    "other": "A self-hosted productivity platform, with guided server installation and hosted options.",
    "detail": "Uncloud brings files, imported notes, password vaults, email and chats together on a Mac you already own. Unlike a Nextcloud server deployment, the standard Uncloud setup is a native Mac installation.",
    "benefits": [
      "Native Mac installer",
      "Household tools built in",
      "Built-in remote access"
    ]
  },
  "uncloud-vs-umbrel": {
    "name": "Umbrel",
    "ours": "One app on your existing Mac.",
    "other": "A home server operating system with built-in tools and an app store.",
    "detail": "Uncloud runs on the Mac you already use, with files, imported notes, passwords, email and chats integrated from the start. Umbrel runs its own home server operating system.",
    "benefits": [
      "Keep your operating system",
      "Integrated household tools",
      "Built-in remote access"
    ]
  },
  "uncloud-vs-beestation": {
    "name": "BeeStation",
    "ours": "A personal cloud on the Mac you own.",
    "other": "A dedicated storage and photo appliance.",
    "detail": "Use a compatible Mac and the drives you already have. Uncloud brings household files, imported notes, password vaults, email and chats together without requiring a BeeStation device.",
    "benefits": [
      "Reuse your Mac",
      "Choose your storage",
      "Unlimited household members"
    ]
  }
};
for (const [slug, comparison] of Object.entries(COMPARISON_HEROES)) {
  const p = PAGES[slug];
  p.comparison = comparison;
  p.detail = comparison.detail;
  p.benefits = comparison.benefits;
}
// File-storage alternatives also get a product comparison, not just a price table.
for (const slug of ["dropbox-alternative","google-drive-alternative","icloud-alternative","onedrive-alternative"]) {
  const p = PAGES[slug], name = p.comparison.name;
  p.vs = {
    heading: "Your storage, on your terms.",
    intro: "Uncloud uses the Mac and drives you control. Here is how that approach differs from a paid cloud storage plan.",
    caption: name + " and Uncloud: storage approach",
    colA: name, colB: "Uncloud",
    rows: [
      {label:"Where files live",a:"Provider-hosted cloud storage",b:"Your Mac and connected drives"},
      {label:"Storage capacity",a:"Storage allowance for the plan",b:"Space on the drives you choose"},
      {label:"Payment",a:"Recurring paid plan",b:"$99 one-time Uncloud Home license"},
      {label:"Product focus",a:"Cloud file storage and related services",b:"Integrated household personal cloud"}
    ],
    note:"Comparison focuses on file storage and the paid plan.",
    source:p.cmp.source, sourceLabel:p.cmp.sourceLabel
  };
}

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
// the pricing card show the price beside the button, so only the closing section says it again.
const reserve = (where, close = "Pay $99 once. No monthly storage bill.") => `${where === "close" ? `<p class="reserve-offer">${esc(close)}</p>\n` : ""}<a class="primary-link" id="buy-${where}" href="/buy" rel="nofollow" data-buy>Buy now</a>`;

/** The footer's links to every acquisition page; the homepage uses it too. */
export function compareNav(current) { return footerNavigation(current); }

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
      { "@type": "SoftwareApplication", "@id": `${ORIGIN}/#software`, name: "Uncloud Home", url: `${ORIGIN}/`, applicationCategory: "UtilitiesApplication", applicationSubCategory: "Personal cloud", operatingSystem: ["macOS"] },
    ],
  };
}

// The primary column is always Uncloud. Competitor facts remain readable, but
// the visual hierarchy highlights Uncloud instead of presenting an impartial directory.
function comparisonTable(c, period = false) {
  const rows = c.rows.map(r => `<tr><th scope="row">${esc(r.label)}</th><td class="comparison-ours">${esc(r.b)}</td><td class="comparison-other">${esc(r.a)}</td></tr>`).join("\n");
  return `<table class="cost-table comparison-table${period ? " comparison-table--price" : ""}">
              <caption>${esc(c.caption)}${c.captionSub ? ` <span>${esc(c.captionSub)}</span>` : ""}</caption>
              <colgroup><col class="comparison-label-col" /><col class="comparison-ours-col" /><col class="comparison-other-col" /></colgroup>
              <thead><tr><th scope="col">${period ? "Over" : "Compare"}</th><th class="comparison-ours" scope="col"><span class="comparison-brand"><img src="./uncloud.png" width="23" height="23" alt="" />Uncloud</span></th><th class="comparison-other" scope="col">${esc(c.colA)}</th></tr></thead>
              <tbody>
${indent(rows,16)}
              </tbody>
            </table>`;
}

function priceGraphic(p) {
  const yearFive = p.cmp.rows.at(-1), competitorCents = p.monthly * 60;
  const oursWidth = Math.min(100, 9900 / competitorCents * 100).toFixed(2);
  return `<div class="comparison-saving">
              <p class="comparison-saving-label">Potential savings over 5 years</p>
              <strong>${esc(p.cmp.boxBig)}</strong>
              <p>after the $99 Uncloud Home purchase</p>
              <div class="comparison-bars">
                <div class="comparison-bar-row comparison-bar-row--ours"><div><span>Uncloud</span><b>${esc(yearFive.b)}</b></div><div class="comparison-track" aria-hidden="true"><span style="width:${oursWidth}%"></span></div></div>
                <div class="comparison-bar-row"><div><span>${esc(p.cmp.colA)}</span><b>${esc(yearFive.a)}</b></div><div class="comparison-track" aria-hidden="true"><span style="width:100%"></span></div></div>
              </div>
            </div>`;
}

export function render(slug) {
  const p = PAGES[slug];
  const url = `${ORIGIN}/${slug}`;
  const reasons = p.why.map((r) => `<li>
  <h3>${esc(r.title)}</h3>
  <p>${esc(r.body)}</p>
</li>`).join("\n");
  // Three short points under the hero's button: the password pages' are about passwords.
  const benefits = (p.benefits ?? (p.vs ? ["5-minute setup", "Fills in on every device", "No new hardware"] : ["5-minute setup", "Open files from anywhere", "No new hardware"]))
    .map((b) => `<li>${esc(b)}</li>`).join("\n");
  const steps = p.sw.steps.map((s, i) => `<li>
  <span class="step-number" aria-hidden="true">${i + 1}</span>
  <div>
    <h3>${esc(s.title)}</h3>
    <p>${esc(s.body)}</p>
  </div>
</li>`).join("\n");
  const comparison = p.comparison;
  const more = p.sw.more ?? { href: `/switch#${p.sw.section}`, label: "How imports and backup work" };
  const versus = p.vs ? `

        <section class="savings versus comparison-section" id="compare" aria-labelledby="compare-heading">
          <div class="savings-copy">
            <p class="comparison-kicker">The Uncloud difference</p>
            <h2 id="compare-heading">${esc(p.vs.heading)}</h2>
            <p class="section-intro">${esc(p.vs.intro)}</p>
          </div>
          <div class="savings-example">
            ${comparisonTable(p.vs)}
            <p class="comparison-source">${esc(p.vs.note)} <a href="${esc(p.vs.source)}">${esc(p.vs.sourceLabel)} <span aria-hidden="true">↗</span></a></p>
          </div>
        </section>` : "";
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
    <meta property="og:image:alt" content="Uncloud — a personal cloud for the Mac you already own." />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="twitter:title" content="${esc(p.title)}" />
    <meta name="twitter:description" content="${esc(p.description)}" />
    <meta name="twitter:image" content="${ORIGIN}/social-card.png" />
    <meta name="twitter:image:alt" content="Uncloud — a personal cloud for the Mac you already own." />
    <link rel="canonical" href="${url}" />
    <script type="application/ld+json">
${indent(jsonLd(structuredData(slug, p)), 6)}
    </script>
    <link rel="icon" type="image/png" href="./uncloud.png" />
    <link rel="stylesheet" href="./styles.css" />
    <link rel="stylesheet" href="./hero-visual.css" />
    <link rel="stylesheet" href="./acquisition.css" />
    <link rel="stylesheet" href="./personal-cloud.css" />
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
        ${headerActions(slug)}
      </header>

      <main id="main">
        <section class="hero" aria-labelledby="hero-heading">
          <div class="hero-copy">
            <p class="hero-kicker comparison-kicker">Uncloud vs. ${esc(comparison.name)}</p>
            <h1 id="hero-heading">${esc(p.h1a)} <span>${esc(p.h1b)}</span></h1>
            <p class="hero-description">${esc(p.detail)}</p>
            <div class="hero-actions">
${indent(reserve("hero"), 14)}
              <p class="hero-price"><strong>$99 once</strong> for your household</p>
            </div>
            <ul class="hero-benefits" role="list">
${indent(benefits, 14)}
            </ul>
            <a class="backup-hero-link" href="/backup">Encrypted offsite backup with IDrive <span aria-hidden="true">→</span></a>
          </div>

          <aside class="comparison-hero-panel" aria-labelledby="why-heading">
            <div class="comparison-hero-ours">
              <div class="comparison-hero-brand"><img src="./uncloud.png" width="44" height="44" alt="" /><div><strong>Uncloud</strong><span>YOUR PERSONAL CLOUD</span></div></div>
              <h2 id="why-heading">${esc(comparison.ours)}</h2>
              <ul class="why-reasons" role="list">
${indent(reasons, 16)}
              </ul>
              <ul class="platforms" aria-label="Supported computers" role="list"><li><span class="platform-mark platform-mac" aria-hidden="true"></span>Mac · macOS 12 or later</li></ul>
            </div>
            <div class="comparison-hero-other">
              <p class="comparison-other-label">${esc(comparison.name)}</p>
              <p>${esc(comparison.other)}</p>
              ${p.monthly ? `<p class="comparison-other-price">${esc(p.cmp.colA)} · $${(p.monthly / 100).toFixed(2)}/mo <span>${p.cmp.captionSub.includes("billed yearly") ? "(billed yearly)" : "(monthly billing)"}</span></p>` : ""}
            </div>
          </aside>
        </section>

        <section class="savings comparison-section" id="savings" aria-labelledby="savings-heading">
          <div class="savings-copy">
            <p class="comparison-kicker">${p.monthly ? "Pay once, keep more" : "The Uncloud difference"}</p>
            <h2 id="savings-heading">${esc(p.cmp.heading)}</h2>
            <p class="section-intro">${esc(p.cmp.intro)}</p>
            ${p.monthly ? priceGraphic(p) : `<div class="comparison-proof"><strong>${esc(p.cmp.boxBig)}</strong><span>${esc(p.cmp.boxSmall)}</span></div>`}
          </div>
          <div class="savings-example">
            ${comparisonTable(p.cmp, Boolean(p.monthly))}
            <p class="comparison-source"><a href="${esc(p.cmp.source)}">${esc(p.cmp.sourceLabel)} <span aria-hidden="true">↗</span></a></p>
            ${p.monthly ? '<p class="comparison-assumption">Illustrative comparison of the paid plan and the $99 license, assuming you can cancel the plan. Hardware, electricity and tax excluded.</p>' : ""}
          </div>
        </section>${versus}

        ${backupCallout()}

        <section class="how" id="switch" aria-labelledby="switch-heading">
          <div class="how-copy">
            <h2 id="switch-heading">${esc(p.sw.heading)}</h2>
            <p class="how-intro">${esc(p.sw.intro)}</p>
            <ol class="how-steps" role="list">
${indent(steps, 14)}
            </ol>
            <p class="how-more"><a href="${esc(more.href)}">${esc(more.label)} <span aria-hidden="true">→</span></a></p>
          </div>
          <div class="video-card" id="video">
            <div class="video-card__player">
              <iframe src="/video/embed" title="What Uncloud does" loading="lazy" allow="autoplay; encrypted-media; picture-in-picture; fullscreen" allowfullscreen referrerpolicy="strict-origin-when-cross-origin"></iframe>
            </div>
            <div class="video-card__footer">
              <p>What Uncloud does</p>
              <a href="/video" target="_blank" rel="noopener noreferrer">Watch in a new tab <span aria-hidden="true">↗</span></a>
            </div>
          </div>
        </section>

        <section class="pricing" id="pricing" aria-labelledby="pricing-heading">
          <div class="pricing-card">
            <div class="pricing-offer">
              <h2 id="pricing-heading">Uncloud Home</h2>
              <p class="price"><strong>$99</strong> <span>one time</span></p>
              <p class="price-promise">No monthly storage fees. Software updates included.</p>
${indent(reserve("pricing"), 14)}
              <p class="price-note">Runs on one Mac with macOS 12 or later</p>
            </div>
            <div class="pricing-includes">
              <h3>Everything included</h3>
              <ul class="included-features" role="list">
                <li>Unlimited household members and devices</li>
                <li>Private files for each person</li>
                <li>A password vault for each person</li>
                <li>Compatible email accounts in one inbox, with a copy at home</li>
                <li>Household chats, channels and guest invitations</li>
                <li>Read, edit and share imported notes</li>
                <li>Open files from anywhere</li>
                <li>Imports from Dropbox, Google Drive, iCloud, Evernote and Notion</li>
                <li>As much storage as your Mac and drives hold</li>
              </ul>
              <p class="addon-line"><span><strong>Protect your personal cloud:</strong> <a href="/backup">Uncloud Backup with IDrive</a> is an optional encrypted offsite backup and recovery solution.</span></p>
            </div>
          </div>
        </section>

        <section class="faq" id="faq" aria-labelledby="faq-heading">
          <h2 id="faq-heading">Common questions</h2>
          <div class="faq-list">
${indent(faq, 12)}
          </div>
        </section>

        <section class="access-action signup-close" id="early-access" aria-labelledby="access-heading">
          <h2 id="access-heading">Bring your digital life home.</h2>
${indent(reserve("close", p.close), 10)}
          <p class="close-questions">Questions? <a href="/faq">Read the FAQ</a> or see <a href="/switch">how switching works</a>.</p>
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
