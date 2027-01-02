// Evergreen acquisition pages: one template, copy swapped per page.
// Edit the copy here, then run `node landing/acquisition-pages.mjs` to rewrite the
// generated landing/<slug>.html files and commit them. landing/acquisition-pages.test.cjs
// fails when a generated page is out of step with this file.
import { writeFileSync } from "node:fs";
import { headerActions, footerNavigation } from "./site-navigation.mjs";
import { fileURLToPath } from "node:url";

const ORIGIN = "https://www.uncloud.life";
const SRC = "U.S. prices · USD · monthly billing · checked October 2026";

const A = {
  cost: { q: "What does Uncloud cost?", a: "$99, paid once. Household members, devices, files, imported notes, password vaults, email, chat, video calls, remote access, imports and updates are included." },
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
// The Slack and Zoom pages: yearly billing here too, the least a subscriber pays.
const CHAT_SRC = "U.S. price · USD · billed yearly · checked December 2026";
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
    h1a: "Paying Dropbox for storage every year?", h1b: "Uncloud uses storage you own.",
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
      guide: { href: "/leave-dropbox-without-losing-files", label: "Dropbox migration checklist" },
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
    h1a: "Running out of Google storage?", h1b: "Uncloud brings your data home.",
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
    h1a: "Replacing iCloud storage?", h1b: "Uncloud keeps your files on your Mac.",
    lede: "Cloud storage on a Mac you already own.",
    detail: "Copy iCloud Drive files and exported photos to your Mac, then open or share them from your devices. A photo import copies the library at the time of the export. Uncloud Mobile backs up new photos and videos from your iPhone or iPad. Keep using iCloud for Apple’s device backups.",
    why: [
      { title: "Uses the space you already have.", body: "Store files on your Mac and connected drives. There are no storage tiers." },
      noFee("Pay $99 once for your whole household."),
      { title: "Open files from anywhere.", body: "Use any phone, computer or browser, at home or away." },
    ],
    monthly: 999,
    cmp: { heading: "iCloud+ 2 TB vs. Uncloud over 5 years", intro: "Compare the cost of a paid 2 TB iCloud+ plan with the one-time Uncloud Home license.", caption: "Example: iCloud+ · 2 TB", captionSub: SRC, colA: "iCloud+", colB: "Uncloud", align: "right", rows: priceRows("$119.88", "$359.64", "$599.40"), boxBig: "$500.40", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://support.apple.com/en-us/108047", sourceLabel: "iCloud+ pricing" },
    sw: { section: "icloud", heading: "How to move from iCloud", intro: "Setup takes about 5 minutes. Then copy your files over.",
      guide: { href: "/download-icloud-photos", label: "How to download iCloud Photos to a Mac or external drive" },
      steps: [
        install,
        { title: "Request your iCloud data", body: "Ask Apple for a copy of your iCloud Drive and Photos at privacy.apple.com. It can take a few days." },
        { title: "Add it to Uncloud", body: "Choose Add files, then iCloud, and add the download. Photos go into a folder for each year." },
      ] },
    faq: [
      { q: "How do I move my iCloud files to Uncloud?", a: "Request a copy of your iCloud Drive and Photos at privacy.apple.com. When Apple emails you that it’s ready, download the zip files. In Uncloud, choose Add files, then iCloud, and add them all at once." },
      { q: "Can I import my existing iCloud photo library?", a: "Yes. Bring in an Apple data export or export your photos from the Photos app. Uncloud organizes imported photos by year." },
      { q: "Can Uncloud replace iCloud Photos?", a: "It can keep your photos and videos, but it’s a backup, not a sync. Uncloud Mobile sends the originals from your iPhone or iPad to your Mac while the app is open, and a photo you delete from your phone stays in Uncloud. Edits and albums made on your phone don’t come over. Before you turn off iCloud Photos, wait until the app says everything is backed up, and add offsite backup so your Mac isn’t the only copy." },
      A.family,
      { q: "Can I open my files on my iPhone?", a: "Yes. Sign in from Safari or any browser to open your Uncloud files at home or away." },
      A.cost, A.platform,
    ],
  },
  "onedrive-alternative": {
    label: "OneDrive alternative",
    title: "OneDrive Alternative With No Monthly Fee | Uncloud",
    description: "A OneDrive alternative that runs on your own Mac. Copy your OneDrive files over and open them from any device. No storage tiers. $99, paid once.",
    h1a: "Paying for Microsoft 365 just for storage?", h1b: "Uncloud is $99 once.",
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
    h1a: "Paying Evernote to keep your archive?", h1b: "Uncloud brings your notebooks home.",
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
    sw: { section: "evernote", more: { href: "/help/add-files#from-evernote", label: "How importing from Evernote works" }, heading: "How to move from Evernote", intro: "Setup takes about 5 minutes. Then bring your notebooks over.",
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
    h1a: "Notion Plus charges per member.", h1b: "Uncloud is one household purchase.",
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
    sw: { section: "notion", more: { href: "/help/add-files#from-notion", label: "How importing from Notion works" }, heading: "How to move from Notion", intro: "Setup takes about 5 minutes. Then bring your pages over.",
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
    h1a: "1Password hosts your encrypted vault.", h1b: "Uncloud keeps it on your Mac.",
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
    sw: { section: "other", more: { href: "/help/passwords#passwords-import", label: "How importing passwords works" }, heading: "How to move from 1Password", intro: "Setup takes about 5 minutes. Then bring your passwords over.",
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
    h1a: "LastPass hosts your encrypted vault.", h1b: "Uncloud keeps it on your Mac.",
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
    sw: { section: "other", more: { href: "/help/passwords#passwords-import", label: "How importing passwords works" }, heading: "How to move from LastPass", intro: "Setup takes about 5 minutes. Then bring your passwords over.",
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

  "slack-alternative": {
    label: "Slack alternative",
    title: "Slack Alternative for Your Household, $99 Once | Uncloud",
    description: "A Slack alternative for family and friends. Channels, direct messages, threads and guests by link, kept on your own Mac. No per-person fee. $99 once.",
    h1a: "Slack Pro charges for each person.", h1b: "Uncloud is one household purchase.",
    lede: "Your household’s chats on a Mac you already own.",
    why: [
      { title: "One price for everyone.", body: "Add your whole household. There are no per-person fees." },
      { title: "Your chats stay at home.", body: "Messages and files are kept on your Mac." },
      { title: "Guests by link.", body: "Friends and relatives join a channel from a browser, without an account." },
    ],
    monthly: 2900,
    cmp: { heading: "Slack Pro vs. Uncloud over 5 years", intro: "Slack Pro is $7.25 a month for each person, billed yearly. Uncloud is one purchase for everyone at home, and it keeps your files, notes and passwords too.", caption: "Example: Slack Pro · 4 people", captionSub: CHAT_SRC, colA: "Slack Pro · 4 people", colB: "Uncloud", align: "right", rows: priceRows("$348.00", "$1,044.00", "$1,740.00"), boxBig: "$1,641.00", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://slack.com/pricing", sourceLabel: "Slack pricing" },
    vs: { heading: "What you can do in each", intro: "Slack is made for teams at work. Uncloud’s chat is made for a household, its friends and its relatives.", caption: "Slack vs. Uncloud", colA: "Slack", colB: "Uncloud", rows: [
      { label: "Messages are kept", a: "On Slack’s servers", b: "On your Mac" },
      { label: "Message history", a: "Last 90 days on Free, all of it on Pro", b: "All of it" },
      { label: "Channels, direct messages, threads and reactions", a: "Yes", b: "Yes" },
      { label: "Guests", a: "On paid plans", b: "Yes, by link" },
      { label: "Group calls", a: "On paid plans, up to 50 people", b: "Up to 10 people" },
      { label: "Search messages", a: "Yes", b: "No" },
      { label: "Apps and workflows", a: "Yes", b: "No" },
    ], note: "Slack’s features as its pricing and help pages list them.", source: "https://slack.com/help/articles/27204752526611", sourceLabel: "Slack’s free plan limits" },
    sw: { section: "slack", hint: "Set up your channels and invite everyone", more: { href: "/help/chat", label: "How Uncloud’s chat works" }, heading: "How to move from Slack", intro: "Setup takes about 5 minutes. Your old messages stay in Slack, so export any you want to keep before you cancel.",
      steps: [
        install,
        { title: "Make your channels", body: "Everyone at home starts in #general. Add a channel for each trip, project or group." },
        { title: "Invite everyone else", body: "Send friends and relatives a link. They join that channel from a browser, without an account." },
      ] },
    faq: [
      { q: "Is Uncloud a good Slack alternative?", a: "For a household, a family or a group of friends, yes. You get channels, direct messages, threads, reactions, file sharing and calls. A company that relies on Slack’s apps, workflows or message search should stay with Slack." },
      { q: "Do my Slack messages come over?", a: "No. Uncloud doesn’t import from Slack, so your channels start fresh. A Slack owner or admin can export public channels before you cancel. On Free and Pro, that export leaves out private channels and direct messages." },
      { q: "Isn’t there a free version of Slack?", a: "Yes. It shows the last 90 days of messages, deletes anything over a year old, and has no guests or group calls. The cost comparison is with Pro, which removes those limits." },
      { q: "Can people outside my household join?", a: "Yes. Invite them to a channel with a link. They see only the channels they’re invited to and open channels you group with those by tag, and nothing else in Uncloud." },
      { q: "Where are our chats kept?", a: "Messages and attachments are stored on your Mac. GIFs come from GIPHY, and iPhone notifications go through a relay. Uncloud’s optional offsite backup includes your chats." },
      A.cost, A.platform,
    ],
  },
  "zoom-alternative": {
    label: "Zoom alternative",
    title: "Zoom Alternative for Family Calls, $99 Once | Uncloud",
    description: "A Zoom alternative for your household. End-to-end encrypted video calls in a browser, with no 40-minute limit. Guests join by link. $99, paid once.",
    h1a: "Paying Zoom to get past 40 minutes?", h1b: "Uncloud is $99 once.",
    lede: "Video calls for your household and anyone you invite.",
    why: [
      { title: "No 40-minute limit.", body: "Keep talking without a paid plan for each host." },
      { title: "Encrypted from end to end.", body: "Only the people on a call can see or hear it." },
      { title: "Guests join from a link.", body: "It opens in a browser. No account or app." },
    ],
    monthly: 1416,
    cmp: { heading: "Zoom Pro vs. Uncloud over 5 years", intro: "Zoom Pro renews every year for each person who hosts. Uncloud is one purchase, and everyone at home can start a call.", caption: "Example: Zoom Workplace Pro · 1 host", captionSub: CHAT_SRC, colA: "Zoom Pro · 1 host", colB: "Uncloud", align: "right", rows: priceRows("$169.92", "$509.76", "$849.60"), boxBig: "$750.60", boxSmall: "less in subscription costs over 5 years, after paying $99 for Uncloud", source: "https://zoom.us/pricing", sourceLabel: "Zoom pricing" },
    vs: { heading: "What you can do in each", intro: "Zoom is made for meetings of every size. Uncloud’s calls are made for families, friends and small groups.", caption: "Zoom vs. Uncloud", colA: "Zoom", colB: "Uncloud", rows: [
      { label: "Length of a call", a: "40 minutes on Basic, 30 hours on Pro", b: "No 40-minute limit" },
      { label: "People on a call", a: "100 on Basic and Pro", b: "10" },
      { label: "Who can host longer calls", a: "Each host needs a paid license", b: "Everyone in your household" },
      { label: "End-to-end encryption", a: "Optional, off by default", b: "On every call" },
      { label: "Join from a browser", a: "When the host allows it", b: "Always" },
      { label: "Screen sharing", a: "Yes", b: "Yes, from a computer" },
      { label: "Recording", a: "Yes", b: "No" },
    ], note: "Zoom’s limits as its pricing and support pages list them.", source: "https://support.zoom.com/hc/en/article?id=zm_kb&sysparm_article=KB0067966", sourceLabel: "Zoom’s meeting time limits" },
    sw: { section: "zoom", hint: "Turn on calls and send your new link", more: { href: "/help/calls", label: "How Uncloud’s video calls work" }, heading: "How to move from Zoom", intro: "Setup takes about 5 minutes. There’s nothing to copy over.",
      steps: [
        install,
        { title: "Turn on calls", body: "In Settings, turn on Access from anywhere, then Allow calls." },
        { title: "Send your new link", body: "Everyone at home has a room with a link that stays the same. Use it in place of your Zoom link." },
      ] },
    faq: [
      { q: "Is Uncloud a good Zoom alternative?", a: "For family calls, book clubs and small meetings, yes. Up to 10 people can be on a call, and your household can have two going at once. For webinars, recordings or bigger meetings, stay with Zoom." },
      { q: "Isn’t Zoom free?", a: "Zoom’s Basic plan is free, and its meetings end after 40 minutes, even with two people. If that’s long enough for you, there’s no subscription to cancel. The cost comparison is with Pro, which allows longer meetings." },
      { q: "Do guests need an account or an app?", a: "No. They open your link in a browser on a computer or phone, type their name and join. Guests wait until someone from your household is on the call." },
      { q: "Can Uncloud see or hear my calls?", a: "No. Calls are end-to-end encrypted, with a key your Mac gives to the people who join. They travel through LiveKit, a video company, which can’t see or hear them either. It does learn network addresses and when people join and leave." },
      { q: "Can I put a call in a calendar invitation?", a: "Yes. In Uncloud’s calendar, choose Uncloud call as the event’s location and the link goes in the invitation. Your booking links can do the same." },
      { q: "Does my Mac need to be on?", a: "Yes. Your Mac decides who can join, so it needs to be awake and online." },
      A.cost, A.platform,
    ],
  },
};


// Personal-cloud comparisons, checked against official product documentation in December 2026.
const personalComparisons = {
  "uncloud-vs-nextcloud": {
    "label": "Uncloud vs. Nextcloud",
    "title": "Uncloud vs. Nextcloud: Personal Cloud for Home",
    "description": "Compare Nextcloud and Uncloud: a broad self-hosted workspace versus an integrated personal cloud app on a Mac you already own.",
    "h1a": "Looking for a Nextcloud alternative?",
    "h1b": "Uncloud runs on your Mac.",
    "lede": "An alternative for individuals and households.",
    "detail": "Nextcloud is a powerful private productivity platform. Uncloud brings household files, imported notes, password vaults, email, calendars and chats together in an app installed on your existing Mac.",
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
      "intro": "Both offer self-hosted options. Nextcloud provides a broad workspace with guided server installation or hosted services; Uncloud brings everyday household tools together in one native Mac app.",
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
    "h1a": "Umbrel runs its own operating system.",
    "h1b": "Uncloud runs on macOS.",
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
    "h1a": "BeeStation requires a dedicated device.",
    "h1b": "Uncloud uses the Mac you own.",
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
          "b": "Files, notes, passwords, email, calendars and chats"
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

// Competitor-specific trade-off first, followed by the matching Uncloud advantage.
// Keep competitor descriptions accurate, scoped and linked to their documentation.
const COMPARISON_HEROES = {
  "uncloud-vs-nextcloud": {
    "name": "Nextcloud",
    "detail": "Nextcloud gives you a powerful, flexible platform, but self-hosting still involves deploying and administering a server. Uncloud packages the household cloud you want into a native Mac app, with guided migration and remote access.",
    "pairs": [
      [
        "Getting started",
        "Deploy a server stack",
        "Even Nextcloud’s guided All-in-One setup runs a Docker-based server. Hosted Nextcloud is another option.",
        "Install one native Mac app",
        "Keep macOS. Open the installer, choose your storage and set up your household."
      ],
      [
        "Access away from home",
        "Configure access to the server",
        "For self-hosting, choose and configure how the instance is reachable, such as a domain, reverse proxy or tunnel.",
        "Remote access built in",
        "Uncloud guides you through enabling secure remote access, without manual router port forwarding."
      ],
      [
        "Everyday household use",
        "A broad workspace platform",
        "Nextcloud combines a core platform with optional apps and integrations for many different workflows.",
        "Household essentials already integrated",
        "Files, imported notes, vaults, mail, calendars and chats share one household experience, with guided imports from the services you use."
      ]
    ],
    "sources": [
      [
        "Nextcloud All-in-One installation",
        "https://github.com/nextcloud/all-in-one"
      ],
      [
        "Nextcloud hosting options",
        "https://nextcloud.com/install/"
      ]
    ]
  },
  "uncloud-vs-umbrel": {
    "name": "Umbrel",
    "detail": "Umbrel makes self-hosting apps approachable, but you are still setting up a home server and choosing the apps you want. Uncloud turns a Mac you already use into an integrated household personal cloud without a new operating system.",
    "pairs": [
      [
        "Getting started",
        "A separate operating system",
        "Install umbrelOS on compatible hardware or in a VM, or purchase an Umbrel with the OS preinstalled.",
        "Keep your existing Mac",
        "Install Uncloud like a normal Mac app. No separate operating system, VM or dedicated appliance required."
      ],
      [
        "Everyday tools",
        "Choose and install additional apps",
        "Umbrel has built-in file and photo tools plus an app store. The owner chooses, installs and shares additional apps.",
        "One integrated household experience",
        "Files, imported notes, password vaults, email, calendars and chats are already part of Uncloud, with household accounts."
      ],
      [
        "Access away from home",
        "Set up remote access separately",
        "Umbrel’s recommended remote-access workflow involves installing Tailscale on the server and devices; Tor is another option.",
        "Remote access integrated",
        "Uncloud guides the host through secure remote access. Household members can use their Uncloud address from a browser."
      ]
    ],
    "sources": [
      [
        "Umbrel installation options",
        "https://umbrel.com/downloads"
      ],
      [
        "Installing apps",
        "https://umbrel.com/support/apps/how-to-install-an-app"
      ],
      [
        "Umbrel remote access",
        "https://umbrel.com/support/basics/remote-access"
      ]
    ]
  },
  "uncloud-vs-beestation": {
    "name": "BeeStation",
    "detail": "BeeStation is a convenient personal storage appliance. If you already have a compatible Mac, Uncloud offers a different approach: reuse the hardware you own and bring more of your household’s digital life together.",
    "pairs": [
      [
        "Hardware",
        "Buy another device",
        "BeeStation is a dedicated Synology appliance. You buy and set up the hardware even if you already own a suitable computer.",
        "Use the Mac you already own",
        "Install Uncloud on a compatible Mac. Your existing computer can be your personal cloud."
      ],
      [
        "Storage",
        "Choose a built-in capacity",
        "Current BeeStation models ship with a built-in 4 TB or 8 TB drive. The appliance model determines its built-in storage.",
        "Choose your own storage",
        "Use your Mac’s internal storage or connected drives, and choose the capacity that fits your household."
      ],
      [
        "What you keep",
        "Primarily files and photos",
        "BeeStation’s central experience is built around personal storage, photo organization and backup.",
        "More of your digital life in one place",
        "Uncloud brings files, imported notes, password vaults, email, calendars and chats into the same household cloud, with optional IDrive offsite recovery."
      ]
    ],
    "sources": [
      [
        "Synology BeeStation models",
        "https://bee.synology.com/en-us/BeeStation"
      ],
      [
        "BeeStation hardware specifications",
        "https://bee.synology.com/en-us/BeeStation/tech-specs"
      ]
    ]
  },
  "dropbox-alternative": {
    "name": "Dropbox",
    "detail": "Dropbox Family offers shared cloud storage through a paid subscription. Uncloud lets you bring your existing files onto your own Mac, with a one-time household software purchase and access from your other devices.",
    "pairs": [
      [
        "Cost",
        "A recurring storage bill",
        "Dropbox Family is a paid subscription that renews until you cancel it.",
        "$99 once for your household",
        "Buy Uncloud Home once, with no recurring storage tier fees."
      ],
      [
        "Capacity",
        "A shared 2 TB allowance",
        "Dropbox Family pools 2 TB of cloud storage among up to six members.",
        "Use the drives you choose",
        "Store files on the Mac and connected drives you control, with no software-imposed household-member limit."
      ],
      [
        "Ownership",
        "Files live in Dropbox’s cloud",
        "Dropbox keeps the cloud copy on its infrastructure, even if you sync a copy locally.",
        "Bring your files home",
        "Connect Dropbox in Uncloud and copy your files without changing the originals. Keep your own primary copy at home."
      ]
    ],
    "sources": [
      [
        "Dropbox Family plan details",
        "https://help.dropbox.com/plans/dropbox-family-plan"
      ],
      [
        "Dropbox plans and pricing",
        "https://www.dropbox.com/buy"
      ]
    ]
  },
  "google-drive-alternative": {
    "name": "Google Drive",
    "detail": "Gmail, Google Drive and Google Photos draw from the same Google storage quota. Uncloud brings files, existing photo libraries and compatible email accounts onto your Mac, so you can manage more of your data at home.",
    "pairs": [
      [
        "Storage",
        "One quota for three services",
        "Google counts Gmail, Drive and Photos against shared account storage. More cloud capacity can mean upgrading Google One.",
        "Your own storage capacity",
        "Import files and photo libraries into Uncloud and choose the space on your Mac or connected drives."
      ],
      [
        "Email",
        "Mail competes for storage",
        "A growing Gmail archive can consume space that could otherwise be used for files and photos.",
        "Keep email at home",
        "Connect compatible Gmail accounts, search your local archive and optionally remove messages from Gmail after successful IDrive offsite backup."
      ],
      [
        "Cost",
        "Pay for a larger Google plan",
        "Paid Google One plans provide extra storage through a recurring subscription.",
        "Pay once for your personal cloud",
        "Uncloud Home costs $99 once. Verify your imported data and decide which paid storage plans you can cancel."
      ]
    ],
    "sources": [
      [
        "How Google account storage works",
        "https://support.google.com/googleone/answer/9312312"
      ],
      [
        "Google One plans",
        "https://one.google.com/about/plans"
      ]
    ]
  },
  "icloud-alternative": {
    "name": "iCloud",
    "detail": "iCloud+ offers storage tiers for photos, files and backups. Uncloud lets you preserve existing iCloud files and photo libraries on the Mac you already own, with capacity determined by the storage you choose.",
    "pairs": [
      [
        "Capacity",
        "Move up to another iCloud+ tier",
        "As your Apple cloud library grows, you can purchase a larger recurring storage plan.",
        "Expand storage on your terms",
        "Use space on your Mac and attached drives instead of choosing an Uncloud storage tier."
      ],
      [
        "Ownership",
        "Your cloud copy is hosted by Apple",
        "iCloud provides synchronized access through your Apple account.",
        "Keep your own primary copy",
        "Import existing iCloud Drive files and photo libraries into Uncloud and browse or share them from your devices."
      ],
      [
        "Cost",
        "A recurring iCloud+ subscription",
        "Paid iCloud+ plans renew for the extra storage and bundled benefits you use.",
        "One purchase for the household",
        "Uncloud Home is $99 once. Move the data you want to keep and assess which existing subscriptions you still need."
      ]
    ],
    "sources": [
      [
        "Apple iCloud+ plans and pricing",
        "https://support.apple.com/en-us/108047"
      ]
    ]
  },
  "onedrive-alternative": {
    "name": "OneDrive",
    "detail": "Microsoft 365 Family bundles cloud storage with productivity apps and other services. If your goal is to keep and access household files, Uncloud lets you use your own Mac and storage instead.",
    "pairs": [
      [
        "Cost",
        "Storage bundled into a subscription",
        "Microsoft 365 Family combines cloud storage and other Microsoft services in a recurring plan.",
        "One software purchase",
        "Get your household’s personal cloud for $99 once. Keep other services if you use them."
      ],
      [
        "Household",
        "A plan for up to six people",
        "Microsoft 365 Family includes access for one to six people under its plan.",
        "One household license",
        "Create a private Uncloud account for everyone at home, without per-member license charges."
      ],
      [
        "Ownership",
        "Provider-hosted cloud storage",
        "Your OneDrive cloud copy and capacity are tied to the Microsoft account and plan.",
        "Files on the storage you own",
        "Copy a downloaded or synced OneDrive folder to Uncloud. Use your Mac and connected drives for your primary file copy."
      ]
    ],
    "sources": [
      [
        "Microsoft OneDrive plans",
        "https://www.microsoft.com/en-us/microsoft-365/onedrive/onedrive-plans-and-pricing"
      ]
    ]
  },
  "evernote-alternative": {
    "name": "Evernote",
    "detail": "Evernote’s paid plans come with recurring fees and plan-specific limits. Uncloud is built to preserve the notebooks you already have, so you can read, update and share imported notes on your own Mac.",
    "pairs": [
      [
        "Plan limits",
        "Access and storage depend on your plan",
        "Evernote Starter lists limits on notes, notebooks, storage and synced devices. Existing notes remain accessible even if you exceed note limits.",
        "Keep your existing notebooks at home",
        "Import your Evernote exports with their attachments, and read or edit the imported notes from your browser."
      ],
      [
        "Ownership",
        "Your notebooks live in a hosted service",
        "Evernote synchronizes notes through its own service and provides account-based access.",
        "Your own copies and original exports",
        "Uncloud keeps imported pages and original exports on the Mac you control, alongside your other files."
      ],
      [
        "Cost",
        "A separate recurring notes subscription",
        "Evernote’s paid plans renew. If your main need is preserving an existing archive, those fees can add up.",
        "One purchase for more of your digital life",
        "Uncloud Home costs $99 once and includes household files, imported notes, passwords, mail, calendars and chats."
      ]
    ],
    "sources": [
      [
        "Evernote plan comparison",
        "https://evernote.com/en-us/compare-plans"
      ],
      [
        "Evernote note and notebook limits",
        "https://help.evernote.com/hc/en-us/articles/23565231682323-Understanding-Evernote-Free-and-Starter-plans-limits-note-and-notebook-limits-explained"
      ]
    ]
  },
  "notion-alternative": {
    "name": "Notion",
    "detail": "Notion’s paid workspace plans charge per member and are designed for team collaboration. Uncloud gives your existing pages and files a home on your Mac, with household accounts and no per-seat software fees.",
    "pairs": [
      [
        "Cost",
        "Recurring per-member pricing",
        "On paid Notion plans, each workspace member is a billed seat. Guest access is handled separately.",
        "One $99 household license",
        "Everyone at home can have their own Uncloud account without a separate software fee per person."
      ],
      [
        "Ownership",
        "A hosted workspace",
        "Notion stores and organizes pages within its workspace service.",
        "Keep your pages on your Mac",
        "Import your existing Notion pages and preserve their folders, links, attachments and original exports."
      ],
      [
        "Everyday use",
        "A workspace for projects and teams",
        "Notion brings team workflows and page collaboration together in a workspace.",
        "A personal archive and household cloud",
        "Read, edit and share imported pages from a browser, alongside your files, passwords, mail, calendars and chats."
      ]
    ],
    "sources": [
      [
        "Notion plans and per-member pricing",
        "https://www.notion.com/pricing"
      ]
    ]
  },
  "1password-alternative": {
    "name": "1Password",
    "detail": "Both approaches protect passwords with client-side encryption. The difference is who hosts your encrypted vault and how you pay for it. Uncloud gives your household its own vaults on the Mac you already own.",
    "pairs": [
      [
        "Vault location",
        "Encrypted vaults hosted by 1Password",
        "Your encrypted cloud vault is stored on the provider’s infrastructure.",
        "Encrypted vaults hosted by you",
        "Uncloud hosts each person’s encrypted vault on your Mac. Use Bitwarden’s free apps and browser extensions for autofill."
      ],
      [
        "Household",
        "Five users included in Families",
        "The standard 1Password Families subscription includes five users.",
        "Household accounts included",
        "Create an individual encrypted vault for each household member without per-seat software fees."
      ],
      [
        "Cost",
        "A recurring password manager subscription",
        "1Password Families renews. Your other digital services may have their own subscriptions.",
        "One purchase for passwords and more",
        "Uncloud Home is $99 once and also gives you files, imported notes, mail, calendars and chats."
      ]
    ],
    "sources": [
      [
        "1Password personal and family pricing",
        "https://1password.com/pricing/personal"
      ]
    ]
  },
  "lastpass-alternative": {
    "name": "LastPass",
    "detail": "LastPass Families provides encrypted password vaults through a hosted subscription. Uncloud puts your household’s encrypted vaults on a computer you control, with familiar autofill through compatible apps.",
    "pairs": [
      [
        "Vault location",
        "Encrypted vaults hosted by LastPass",
        "LastPass keeps encrypted vault data in its cloud infrastructure.",
        "Your vault, hosted at home",
        "Uncloud hosts your encrypted vault on your own Mac. Autofill with Bitwarden’s free apps and extensions."
      ],
      [
        "Household",
        "Six accounts in Families",
        "LastPass Families includes six independent Premium accounts.",
        "A vault for each household member",
        "Uncloud includes household accounts without a separate password manager seat fee."
      ],
      [
        "Cost",
        "A recurring Families subscription",
        "A paid LastPass Families plan renews separately from storage, notes and email services.",
        "Pay once for the household cloud",
        "Uncloud Home costs $99 once and includes files, imported notes, email, calendars and chats alongside password vaults."
      ]
    ],
    "sources": [
      [
        "LastPass Families plan",
        "https://www.lastpass.com/pricing"
      ]
    ]
  },
  "slack-alternative": {
    "name": "Slack",
    "detail": "Slack is built for teams, and its paid plans charge for every member. Uncloud gives your household channels, direct messages and calls on a Mac you control, and lets friends and relatives in by link.",
    "pairs": [
      [
        "Cost",
        "Billed for each member",
        "Slack Pro bills each member. Guests in a single channel are free, up to five for each paid member.",
        "$99 for the household",
        "Everyone at home has an account, and guests are included, without a fee per person."
      ],
      [
        "Your messages",
        "Kept on Slack’s servers",
        "Slack stores conversations on its servers. The free plan shows the last 90 days and deletes anything over a year old.",
        "Kept on your Mac",
        "Messages and attachments are stored on your household’s Mac, and optional offsite backup includes them."
      ],
      [
        "Guests",
        "Paid plans only",
        "Guest accounts come with Slack’s paid plans.",
        "Invite anyone by link",
        "Make a link to a channel and send it. Friends and relatives type a name and join from a browser, with no account."
      ]
    ],
    "sources": [
      [
        "Slack plans",
        "https://slack.com/pricing"
      ],
      [
        "Free plan limits",
        "https://slack.com/help/articles/27204752526611"
      ],
      [
        "Guest roles",
        "https://slack.com/help/articles/202518103"
      ],
      [
        "Exporting messages",
        "https://slack.com/help/articles/201658943"
      ]
    ]
  },
  "zoom-alternative": {
    "name": "Zoom",
    "detail": "Zoom’s free meetings end at 40 minutes, and each person who hosts longer ones needs a paid license. Uncloud includes encrypted calls for everyone in your household, along with files, notes, passwords, mail, calendars and chats.",
    "pairs": [
      [
        "Cost",
        "A Pro license for each host",
        "The free plan ends meetings at 40 minutes. Longer meetings need a Pro license for whoever hosts.",
        "$99 for the household",
        "Everyone at home can start a call, without a license for each person."
      ],
      [
        "Privacy",
        "End-to-end encryption optional",
        "By default, Zoom’s servers generate and manage each meeting’s encryption keys. End-to-end encryption is optional. It needs the Zoom app and turns off features such as cloud recording.",
        "Every call end-to-end encrypted",
        "Your Mac makes the key for each call and gives it only to the people who join. Neither Uncloud nor LiveKit, which carries the calls, can see or hear them."
      ],
      [
        "Joining",
        "An app, or a browser if allowed",
        "Guests can join from a browser when the host has turned that on, with fewer features than in the app.",
        "Any browser, from a link",
        "Every call opens in a browser, on a computer or a phone. Guests type a name and join."
      ]
    ],
    "sources": [
      [
        "Zoom plans",
        "https://zoom.us/pricing"
      ],
      [
        "Meeting time limits",
        "https://support.zoom.com/hc/en/article?id=zm_kb&sysparm_article=KB0067966"
      ],
      [
        "End-to-end encryption",
        "https://support.zoom.com/hc/en/article?id=zm_kb&sysparm_article=KB0065408"
      ],
      [
        "Joining from a browser",
        "https://support.zoom.com/hc/en/article?id=zm_kb&sysparm_article=KB0059553"
      ]
    ]
  }
};
for (const [slug, comparison] of Object.entries(COMPARISON_HEROES)) {
  const p = PAGES[slug];
  p.comparison = comparison;
  p.detail = comparison.detail;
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

// First-visit copy: concise comparisons with complete details and sources below.
const SCAN_LEDES = {
  "dropbox-alternative": "Bring your Dropbox files onto your own Mac. Pay once for the household, using the drives you own.",
  "google-drive-alternative": "Keep existing Drive files, photo libraries and compatible mail accounts on storage you control.",
  "icloud-alternative": "Use Uncloud for household file storage and sharing on your own Mac. Copy your iCloud Drive files, import your photo library, and back up new photos and videos from your iPhone with Uncloud Mobile. Keep iCloud for backing up the iPhone or iPad itself.",
  "onedrive-alternative": "If you mainly need file storage, bring your files onto a Mac you already own.",
  "evernote-alternative": "Keep, edit and share your imported notebooks on your own Mac.",
  "notion-alternative": "Give your existing Notion pages and household files a home on your own Mac.",
  "1password-alternative": "Client-side encryption, with your household’s vaults hosted on your own Mac.",
  "lastpass-alternative": "Your household’s encrypted vaults on your Mac, with familiar autofill through compatible apps.",
  "slack-alternative": "Channels, direct messages and guests by link, for your household, family and friends. Your chats are kept on your own Mac.",
  "zoom-alternative": "Private video calls for your household and anyone you send a link to. They open in a browser, so guests don’t need an account or an app.",
  "uncloud-vs-nextcloud": "Choose Uncloud for household file storage, separate accounts and remote access on a Mac you already own. Choose Nextcloud if you need collaborative document editing, a calendar server other apps sync to or a wider app ecosystem, with self-hosted and managed options.",
  "uncloud-vs-umbrel": "Keep macOS. Get integrated household tools without installing a separate operating system.",
  "uncloud-vs-beestation": "Use the Mac and drives you already own for an integrated household cloud."
};
const SCAN_PAIRS = {
  "uncloud-vs-nextcloud": [
    "Deploy a server stack",
    "Install one Mac app",
    "Configure server access",
    "Remote access built in",
    "Broad workspace platform",
    "Household tools integrated"
  ],
  "uncloud-vs-umbrel": [
    "Install a separate OS",
    "Keep macOS",
    "Choose additional apps",
    "One integrated experience",
    "Set up remote access",
    "Remote access integrated"
  ],
  "uncloud-vs-beestation": [
    "Buy a dedicated appliance",
    "Use your existing Mac",
    "Built-in storage capacity",
    "Choose your own drives",
    "Mainly files and photos",
    "More household tools"
  ],
  "dropbox-alternative": [
    "Recurring subscription",
    "$99 once",
    "Shared 2 TB Family plan",
    "Use your own drives",
    "Provider-hosted copy",
    "Keep files at home"
  ],
  "google-drive-alternative": [
    "Shared Google quota",
    "Use your own drives",
    "Mail uses your quota",
    "Keep email at home",
    "Recurring storage plan",
    "$99 once"
  ],
  "icloud-alternative": [
    "Fixed paid storage tiers",
    "Choose your own drives",
    "Apple-hosted cloud copy",
    "Keep your own copy",
    "Recurring subscription",
    "One household purchase"
  ],
  "onedrive-alternative": [
    "Bundled subscription",
    "One software purchase",
    "Family plan: six people",
    "Household accounts included",
    "Provider-hosted cloud",
    "Files on your own drives"
  ],
  "evernote-alternative": [
    "Plan-specific limits",
    "Keep imported notebooks",
    "Hosted service",
    "Keep your own copies",
    "Recurring notes subscription",
    "$99 for your household cloud"
  ],
  "notion-alternative": [
    "Paid plan per member",
    "One household license",
    "Hosted workspace",
    "Keep imported pages on your Mac",
    "Team workspace",
    "Personal archive and cloud"
  ],
  "1password-alternative": [
    "Provider-hosted vaults",
    "Host encrypted vaults on your Mac",
    "Five users in Families",
    "Household accounts included",
    "Recurring subscription",
    "One purchase"
  ],
  "lastpass-alternative": [
    "Provider-hosted vaults",
    "Host encrypted vaults on your Mac",
    "Six accounts in Families",
    "Household accounts included",
    "Recurring subscription",
    "One purchase"
  ],
  "slack-alternative": [
    "Billed for each member",
    "$99 for the household",
    "Kept on Slack’s servers",
    "Kept on your Mac",
    "Paid plans only",
    "Invite anyone by link"
  ],
  "zoom-alternative": [
    "A Pro license for each host",
    "$99 for the household",
    "End-to-end encryption optional",
    "Every call end-to-end encrypted",
    "An app, or a browser if allowed",
    "Any browser, from a link"
  ]
};

export function render(slug) {
  const p = PAGES[slug];
  const url = `${ORIGIN}/${slug}`;
  const steps = p.sw.steps.map((s, i) => `<li>
  <span class="step-number" aria-hidden="true">${i + 1}</span>
  <div>
    <h3>${esc(s.title)}</h3>
    <p>${esc(s.body)}</p>
  </div>
</li>`).join("\n");
  const comparison = p.comparison;
  const contrastCards = comparison.pairs.map(([criterion,otherTitle,otherBody,ourTitle,ourBody],i) => `<article class="comparison-contrast-card">
              <h3>${esc(criterion)}</h3>
              <div class="comparison-contrast-other"><p class="comparison-contrast-label">${esc(comparison.name)}</p><h4>${esc(SCAN_PAIRS[slug]?.[2*i] || otherTitle)}</h4></div>
              <div class="comparison-contrast-ours"><p class="comparison-contrast-label">Uncloud</p><h4>${esc(SCAN_PAIRS[slug]?.[2*i+1] || ourTitle)}</h4></div>
            </article>`).join("\n");
  const contrastDetails = comparison.pairs.map(([criterion,otherTitle,otherBody,ourTitle,ourBody])=>`<div class="scan-compare-explanation"><h3>${esc(criterion)}</h3><p><strong>${esc(comparison.name)}:</strong> ${esc(otherBody)}</p><p><strong>Uncloud:</strong> ${esc(ourBody)}</p></div>`).join("\n");
  const contrastSources = comparison.sources.map(([label,url])=>`<a href="${esc(url)}">${esc(label)} <span aria-hidden="true">↗</span></a>`).join(" · ");

  const more = p.sw.more ?? { href: `/switch#${p.sw.section}`, label: "How imports and backup work" };
  const versus = p.vs ? `<section class="scan-compare-table" id="compare" aria-labelledby="compare-heading">
    <h3 id="compare-heading">${esc(p.vs.heading)}</h3>
    <p class="section-intro">${esc(p.vs.intro)}</p>
    ${comparisonTable(p.vs)}
    <p class="comparison-source">${esc(p.vs.note)} <a href="${esc(p.vs.source)}">${esc(p.vs.sourceLabel)} <span aria-hidden="true">↗</span></a></p>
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
    <meta property="og:image:alt" content="Uncloud: Bring your digital life home. $99 once for your household." />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="twitter:title" content="${esc(p.title)}" />
    <meta name="twitter:description" content="${esc(p.description)}" />
    <meta name="twitter:image" content="${ORIGIN}/social-card.png" />
    <meta name="twitter:image:alt" content="Uncloud: Bring your digital life home. $99 once for your household." />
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
      <script type="module" src="./navigation.js"></script>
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

      <main id="main" class="scan-acquisition">
        <section class="hero comparison-hero" aria-labelledby="hero-heading">
          <div class="hero-copy">
            <p class="hero-kicker comparison-kicker">Uncloud vs. ${esc(comparison.name)}</p>
            <h1 id="hero-heading">${esc(p.h1a)} <span>${esc(p.h1b)}</span></h1>
            <p class="hero-description">${esc(SCAN_LEDES[slug] || p.detail)}</p>
            <div class="comparison-hero-cta" id="pricing">
              <div class="hero-actions" id="early-access">
${indent(reserve("hero"),14)}
                <p class="hero-price"><strong>$99 once</strong> for your household · macOS 12 or later</p>
              </div>
            </div>
          </div>
          <section class="comparison-contrast" aria-labelledby="why-heading">
            <h2 id="why-heading">Why choose Uncloud?</h2>
            <div class="comparison-contrast-grid">
${indent(contrastCards,12)}
            </div>
          </section>
        </section>

        <section class="scan-comparison-detail" id="savings" aria-labelledby="savings-heading">
          ${p.monthly ? `<h2 id="savings-heading" class="sr-only">${esc(p.cmp.heading)}</h2><div class="scan-saving-layout">${priceGraphic(p)}<p class="comparison-assumption">Illustrative comparison of the paid plan and the $99 license, assuming you can cancel the plan. Hardware, electricity and tax excluded. <a href="${esc(p.cmp.source)}">${esc(p.cmp.sourceLabel)} ↗</a></p></div>` : '<h2 id="savings-heading" class="sr-only">Compare in detail</h2>'}
          <details class="scan-disclosure">
            <summary><span><strong>See the full comparison</strong><small>${p.monthly?"Price breakdown, features and sources":"Product capabilities, setup and sources"}</small></span><span class="scan-disclosure-arrow" aria-hidden="true">+</span></summary>
            <div class="scan-disclosure-body">
              <p class="section-intro">${esc(p.detail)}</p>
              ${contrastDetails}
              <p class="comparison-source">About ${esc(comparison.name)}: ${contrastSources}</p>
              <div class="scan-compare-table">
                <h3>${esc(p.cmp.heading)}</h3>
                <p class="section-intro">${esc(p.cmp.intro)}</p>
                ${comparisonTable(p.cmp, Boolean(p.monthly))}
                <p class="comparison-source"><a href="${esc(p.cmp.source)}">${esc(p.cmp.sourceLabel)} ↗</a></p>
              </div>
              ${versus}
            </div>
          </details>
        </section>

        <section class="scan-switch-detail" id="switch" aria-labelledby="switch-heading">
          <h2 id="switch-heading" class="sr-only">${esc(p.sw.heading)}</h2>
          <details class="scan-disclosure">
            <summary><span><strong>${esc(p.sw.heading)}</strong><small>${esc(p.sw.hint || "See how to bring your data home")}</small></span><span class="scan-disclosure-arrow" aria-hidden="true">+</span></summary>
            <div class="scan-disclosure-body">
              <p class="how-intro">${esc(p.sw.intro)}</p>
              <ol class="how-steps" role="list">
${indent(steps,14)}
              </ol>
              <p class="how-more"><a href="${esc(more.href)}">${esc(more.label)} →</a></p>
            </div>
          </details>${p.sw.guide ? `\n          <p class="how-more"><a href="${esc(p.sw.guide.href)}">${esc(p.sw.guide.label)} <span aria-hidden="true">→</span></a></p>` : ""}
        </section>

        <section class="faq scan-acq-faq" id="faq" aria-labelledby="faq-heading">
          <h2 id="faq-heading">Common questions</h2>
          <div class="faq-list">
${indent(faq,12)}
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
          <p>© 2026 Baud Studios</p>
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
