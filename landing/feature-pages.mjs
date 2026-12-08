// Generated feature and category pages. Edit this source, then run node landing/feature-pages.mjs.
import { writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { headerActions, footerNavigation } from "./site-navigation.mjs";
export const PAGES = {
  "files": {
    "label": "Files",
    "title": "Private File Storage on Your Mac | Uncloud",
    "description": "Keep files on your own Mac, sync folders, share documents by link and access your personal space from any browser with Uncloud.",
    "headline": "Your files. Your own storage.",
    "lede": "Your documents, downloads, projects and family archives live on a Mac you already own. Everyone gets their own space, with remote access and file sync.",
    "image": "files",
    "art": "File browser and mobile file view",
    "cards": [
      [
        "Your own private space",
        "Each household member has their own account and files. Choose an internal or connected drive for the household’s storage."
      ],
      [
        "Files on your computers",
        "Connect your Mac to sync files in both directions. Windows and other supported Syncthing clients can be set up manually; browsers work on any device."
      ],
      [
        "Share without another account",
        "Send links to view or comment on files, or edit supported imported notes. Revoke links when you’re done."
      ],
      [
        "Open things where they are",
        "Preview photos, videos, audio, PDFs and text files in the browser. Organize, search within folders, move and rename files."
      ],
      [
        "Bring existing files home",
        "Copy Dropbox, exported Google Drive and iCloud files, or local folders. Imports do not delete your originals."
      ],
      [
        "Recover accidental deletions",
        "Files deleted in Uncloud go to Trash for 30 days. Sync is not a backup; configure a separate backup before relying on your cloud."
      ]
    ],
    "detailTitle": "Move at your own pace.",
    "detail": "Keep your old services until you have verified the files you moved. You decide what to bring over, which subscriptions you can cancel, and what to keep.",
    "links": [
      [
        "switch",
        "Migration guide"
      ],
      [
        "photos",
        "Photos"
      ],
      [
        "backup",
        "Backup & recovery"
      ]
    ],
    "faq": [
      [
        "How much storage do I get?",
        "As much as your Mac and its connected drives can hold. There are no Uncloud storage tiers."
      ],
      [
        "Does my Mac need to stay on?",
        "Yes, for remote access. Files already synced to a computer remain available on that computer."
      ],
      [
        "Can I share a file with someone outside the household?",
        "Yes. Send a revocable link. Anyone who has the link can open it subject to its permissions."
      ]
    ]
  },
  "photos": {
    "label": "Photos",
    "title": "Bring Your Photos Home | Uncloud Personal Cloud",
    "description": "Import Google Photos and iCloud Photos exports into your personal cloud. Keep originals on your Mac, organized by year, and browse them remotely.",
    "headline": "Bring your photo library home.",
    "lede": "Keep the photos and videos you already have on your own computer. Import existing libraries from Google and iCloud, then browse and share them from Uncloud.",
    "image": "files",
    "art": "Photos and other files in the Uncloud file browser",
    "cards": [
      [
        "Preserve your existing library",
        "Bring in Google Takeout or Apple data exports, with the original photos and videos they contain."
      ],
      [
        "Organized by year",
        "Imports use photo dates to organize files into year folders, with album pages linking to their contents where supported."
      ],
      [
        "Browse your originals",
        "Open photos and videos from My files in a browser. Share selected files and folders by link."
      ],
      [
        "Storage you control",
        "Use space on the Mac or add a compatible external drive. Your library is not tied to a fixed subscription tier."
      ],
      [
        "Keep another copy",
        "Protect your originals with a separate local backup or optional encrypted nightly offsite backup."
      ],
      [
        "Know what is coming",
        "Automatic iPhone camera-roll backup is planned, not available today. Uncloud does not yet replace the full iCloud Photos sync or advanced photo-management experience."
      ]
    ],
    "detailTitle": "Import first. Verify second.",
    "detail": "Export your current library, add it to Uncloud, and check counts, dates and albums before changing your existing photo plan. Apple’s Advanced Data Protection may require an export from Photos rather than its data download.",
    "links": [
      [
        "switch",
        "Photo import instructions"
      ],
      [
        "icloud-alternative",
        "iCloud alternative"
      ],
      [
        "google-drive-alternative",
        "Google Drive alternative"
      ],
      [
        "backup",
        "Backup & recovery"
      ]
    ],
    "faq": [
      [
        "Does it automatically upload new iPhone photos?",
        "Not yet. Automatic camera-roll backup is planned. Today you can import existing libraries and upload files through the browser."
      ],
      [
        "Is Uncloud a full Google Photos replacement?",
        "It stores and displays photo files and supports importing libraries. It does not currently provide equivalent AI search, face recognition or automatic mobile backup."
      ]
    ]
  },
  "notes": {
    "label": "Notes",
    "title": "Keep Your Evernote and Notion Notes | Uncloud",
    "description": "Import Evernote notebooks and Notion pages, keep their content and attachments on your Mac, edit supported pages and share them by link.",
    "headline": "Give years of notes a new home.",
    "lede": "You shouldn’t have to leave your notebooks and pages behind when you change services. Bring existing Evernote and Notion content into your household’s personal cloud.",
    "image": "notes",
    "art": "Imported Notion page with editing and comments",
    "cards": [
      [
        "Import Evernote notebooks",
        "Export notebooks from Evernote on a computer. Uncloud converts the notes to browser-readable pages and keeps their attachments."
      ],
      [
        "Bring over Notion pages",
        "Import a workspace or individual pages as HTML exports, retaining folders, links and attachments where supported."
      ],
      [
        "Keep making changes",
        "Edit text, headings, lists, checklists, links and existing table content. Share a note for viewing, comments or edits."
      ],
      [
        "Keep your originals",
        "The export remains available, so you can use it with another compatible app in the future."
      ],
      [
        "One household cloud",
        "Your imported notes live beside your other files, not in a separate server or subscription."
      ],
      [
        "What it does not do yet",
        "Create new notes, insert new images, build Notion-style databases, or edit a page simultaneously. Some formatting changes when you save."
      ]
    ],
    "detailTitle": "A practical way to preserve what you’ve written.",
    "detail": "If your main goal is to keep, read and update years of existing notes, Uncloud can be a good fit. If you depend on new notebooks, complex databases or real-time collaboration, keep your current notes app.",
    "links": [
      [
        "evernote-alternative",
        "Evernote comparison"
      ],
      [
        "notion-alternative",
        "Notion comparison"
      ],
      [
        "switch",
        "Migration guide"
      ]
    ],
    "faq": [
      [
        "Can I create new notes?",
        "Not yet. Uncloud is currently focused on reading, editing and sharing imported notes and pages."
      ],
      [
        "Will all my Notion formatting survive?",
        "Not all formatting survives editing. Colors, columns, callouts and toggles may simplify; Uncloud warns you before saving."
      ],
      [
        "Can someone without an account comment?",
        "Yes, share the note using a Commenter link."
      ]
    ]
  },
  "passwords": {
    "label": "Passwords",
    "title": "Your Own Password Vault | Uncloud",
    "description": "Host your household’s password vaults on your Mac using integrated Vaultwarden and compatible Bitwarden apps, with device-side encryption.",
    "headline": "Your passwords. Your own vault.",
    "lede": "Give everyone at home a password vault that lives on your Mac, with familiar autofill and browser extensions through Bitwarden’s free apps.",
    "image": "passwords",
    "art": "Uncloud password setup and compatible mobile autofill",
    "cards": [
      [
        "Encrypted on your devices",
        "Your master password protects your vault before it reaches the host. Neither Uncloud nor household administrators can decrypt it without the key."
      ],
      [
        "Autofill where you need it",
        "Point Bitwarden’s free clients and browser extensions at your Uncloud vault."
      ],
      [
        "Bring your logins over",
        "Export and import passwords from compatible password managers or browsers. Delete any plaintext export after verifying it."
      ],
      [
        "Private and shared vaults",
        "Each person has a private vault; use an organization to share household logins such as Wi-Fi or streaming accounts."
      ],
      [
        "Passwords when the Mac is offline",
        "Compatible clients retain a local vault copy; changes sync when your host is available again."
      ],
      [
        "Prepare for recovery",
        "Set up emergency access with someone you trust. Nobody can simply reset a forgotten master password."
      ]
    ],
    "detailTitle": "An established password-manager ecosystem, hosted at home.",
    "detail": "Uncloud bundles Vaultwarden and guides household setup, instead of asking you to configure a separate password server. Bitwarden clients are separate applications. Uncloud isn’t affiliated with Bitwarden.",
    "links": [
      [
        "1password-alternative",
        "1Password comparison"
      ],
      [
        "lastpass-alternative",
        "LastPass comparison"
      ],
      [
        "help#passwords",
        "Password setup guide"
      ]
    ],
    "faq": [
      [
        "Do I need a paid Bitwarden subscription?",
        "Uncloud’s vault works with Bitwarden’s free apps and browser extensions. Uncloud isn’t affiliated with Bitwarden."
      ],
      [
        "Can the person running the Mac read my passwords?",
        "The password vault is encrypted on your own devices with your master password. Protect your devices and recovery information."
      ],
      [
        "Can I share passwords?",
        "Yes. An administrator can set up a Bitwarden-compatible organization for shared logins."
      ]
    ]
  },
  "email": {
    "label": "Email",
    "title": "Keep Your Email at Home | Uncloud Personal Cloud",
    "description": "Connect compatible email accounts in one inbox, search and send mail, keep local copies, and optionally reclaim provider storage with backup.",
    "headline": "Keep your email address. Bring your email home.",
    "lede": "Read and send email through the accounts you already use, from a single inbox. Keep a searchable copy on your own Mac instead of depending entirely on your provider’s storage.",
    "image": "email",
    "art": "Unified Mail in the web and native app layouts",
    "cards": [
      [
        "One inbox, multiple accounts",
        "Connect compatible Gmail, iCloud, Fastmail, Yahoo, Zoho and other IMAP/SMTP accounts. Each person connects their own accounts."
      ],
      [
        "Read, search and send",
        "Search the local archive, read conversations, write replies and send through your existing providers."
      ],
      [
        "Keep a local copy",
        "Your Mac retains the mail it has copied. Your provider still handles sending and receiving new messages."
      ],
      [
        "Reclaim provider storage",
        "Opt in per account to remove mail from the provider after it has been copied and successfully backed up. Preview the affected messages before enabling removal."
      ],
      [
        "Protect your inbox",
        "Remote images are not loaded until requested. Mail content and attachments are kept with your household data."
      ],
      [
        "Know your provider requirements",
        "App passwords or compatible credentials may be needed. Proton requires its Bridge app and an eligible plan. Outlook.com sign-in is not supported yet."
      ]
    ],
    "detailTitle": "Running out of Gmail storage?",
    "detail": "Rather than automatically buying more storage, you can choose to remove safely backed-up messages from the provider while retaining them in Uncloud. This workflow requires optional offsite backup to be enabled and successful. It is off by default.",
    "links": [
      [
        "backup",
        "How backup works"
      ],
      [
        "help#emails",
        "Email setup guide"
      ],
      [
        "personal-cloud",
        "Explore all features"
      ]
    ],
    "faq": [
      [
        "Is Uncloud a mail provider?",
        "No. It is a mail client and local archive. You keep your email address and provider; the provider delivers and sends mail."
      ],
      [
        "Can it delete mail from my provider automatically?",
        "Only if you opt in for that account, and only after Uncloud has copied and successfully backed up the message. Drafts are excluded."
      ],
      [
        "Does it work with Outlook.com?",
        "Not yet. Microsoft sign-in support is planned. Proton requires Bridge and additional setup."
      ]
    ]
  },
  "chat": {
    "label": "Chats",
    "title": "Private Household Chat and Guest Channels | Uncloud",
    "description": "Create household channels, send direct messages, share files, use threads and reactions, and invite guests by link. Chats stay on your Mac.",
    "headline": "A private place for family and friends.",
    "lede": "Create channels for everyday conversations, send direct messages, and share the files that matter. Invite someone into a channel by link without asking them to create a full Uncloud account.",
    "image": "chat",
    "art": "Chat channels, conversations and guest invitations",
    "cards": [
      [
        "Channels and direct messages",
        "Create open or private household channels, or message individuals and small groups."
      ],
      [
        "Invite guests by link",
        "Relatives and friends can join an invited channel from a browser without a full Uncloud account. Guests cannot browse household files or direct messages."
      ],
      [
        "Threads and reactions",
        "Keep side conversations in threads, mention people, react with emoji and send GIFs where enabled."
      ],
      [
        "Files belong together",
        "Attach documents, photos and other files, copy attachments from My files and save chat attachments to your own files."
      ],
      [
        "Keep your conversations at home",
        "Messages and ordinary attachments are stored on your household host and included in optional offsite backup."
      ],
      [
        "Notifications on iPhone",
        "The native app implementation supports push notifications; check current app access and build availability. Guests use the browser."
      ]
    ],
    "detailTitle": "Family group chat, without another account for guests.",
    "detail": "Create a channel for a trip, a family gathering or a shared project. Invite people who need to participate, and remove their access when the conversation is over. Chats are access-controlled and not end-to-end encrypted. GIFs are fetched directly from GIPHY and notifications use an external relay.",
    "links": [
      [
        "files",
        "File storage"
      ],
      [
        "help#chats",
        "Chat help"
      ],
      [
        "backup",
        "Backup & recovery"
      ]
    ],
    "faq": [
      [
        "Can a guest read our other conversations?",
        "No. Guests are limited to invited channels and cannot access the rest of Uncloud."
      ],
      [
        "Are messages end-to-end encrypted?",
        "No. The host stores messages and attachments; someone with sufficient access to the host disk could read them."
      ],
      [
        "Does it support video or voice calls?",
        "Not currently. Uncloud Chat focuses on text, threads and file sharing."
      ]
    ]
  },
  "backup": {
    "label": "Backup & recovery",
    "title": "Encrypted Personal Cloud Backup | Uncloud",
    "description": "Protect your Uncloud data with Time Machine and optional encrypted nightly offsite backup through IDrive, with file restore and host recovery.",
    "headline": "Your data at home. A safe copy elsewhere.",
    "lede": "A personal cloud puts you in control of your data, and that includes protecting it. Use a separate local backup and optional encrypted offsite backup to reduce the risk of losing your files.",
    "cards": [
      [
        "Your primary copy",
        "Uncloud stores household data on your own Mac and chosen drives. It is not a backup by itself."
      ],
      [
        "Separate local backup",
        "Set up Time Machine on another drive and make sure Uncloud’s storage and application data are included."
      ],
      [
        "Encrypted offsite backup",
        "Turn on optional nightly offsite backup through IDrive. Data is encrypted on your Mac before upload."
      ],
      [
        "Recover a previous version",
        "Pick a retained backup date and restore files without overwriting newer files. Backups retain daily, weekly and monthly snapshots under the documented policy."
      ],
      [
        "Rebuild a lost host",
        "Use the recovery kit on a replacement Mac to restore the household’s data. Store that kit separately from the host."
      ],
      [
        "More than file backup",
        "The backup includes supported application data, such as password vaults, mail and chat, as documented."
      ]
    ],
    "detailTitle": "Sync is not backup.",
    "detail": "A deletion can sync to every connected computer. Use versioned backups, keep the recovery kit somewhere safe, and periodically test that you can restore important files. Offsite backup is optional.",
    "links": [
      [
        "help#backup",
        "Backup setup and restore"
      ],
      [
        "switch#backup",
        "How migration and backup work"
      ],
      [
        "hardware",
        "Storage hardware"
      ]
    ],
    "faq": [
      [
        "What if my Mac or drive fails?",
        "If you have a suitable backup, you can restore from it. Without a backup, the only copy may be lost."
      ],
      [
        "Who has the backup key?",
        "Your household receives the recovery information. Keep it safe; losing it can prevent recovery."
      ],
      [
        "Do I need to configure backup before removing email from my provider?",
        "Yes. Email cleanup requires successful offsite backup, not simply local storage."
      ]
    ]
  },
  "personal-cloud": {
    "label": "Personal cloud",
    "title": "Your Household’s Personal Cloud | Uncloud",
    "description": "Learn what a personal cloud is and how Uncloud turns a Mac into one for household files, notes, passwords, email and chats.",
    "headline": "A personal cloud for everyday life.",
    "lede": "A personal cloud keeps your digital life on a computer you control, while making it accessible from your other devices. Uncloud brings the everyday pieces together in one Mac app.",
    "cards": [
      [
        "Files and photos",
        "Keep your documents and existing photo libraries at home.",
        "files"
      ],
      [
        "Notes",
        "Read, edit and share imported Evernote and Notion pages.",
        "notes"
      ],
      [
        "Passwords",
        "Private vaults with familiar autofill through compatible apps.",
        "passwords"
      ],
      [
        "Email",
        "Connect compatible accounts and retain a searchable copy at home.",
        "email"
      ],
      [
        "Chats",
        "Channels, direct messages, threads and guest invitations.",
        "chat"
      ],
      [
        "Backup",
        "Protect your personal cloud with a separate local backup and optional offsite backup.",
        "backup"
      ]
    ],
    "detailTitle": "You don’t need to become a server administrator.",
    "detail": "Install Uncloud on a Mac you already have. Keep macOS, choose the storage that makes sense for your household, and set up each person with their own account. Remote access requires an awake, connected host.",
    "links": [
      [
        "mac-personal-cloud",
        "Personal cloud for Mac"
      ],
      [
        "personal-cloud-software",
        "Personal cloud software"
      ],
      [
        "compare",
        "Compare approaches"
      ]
    ],
    "faq": [
      [
        "How is a personal cloud different from cloud storage?",
        "Instead of renting storage on someone else’s infrastructure, you control the host and drives. A personal cloud may also include apps for other everyday data."
      ],
      [
        "What does Uncloud cost?",
        "Uncloud Home is $99 once for one primary Mac and unlimited household members and devices."
      ]
    ]
  },
  "compare": {
    "label": "Compare personal clouds",
    "title": "Compare Personal Clouds | Uncloud, Nextcloud, Umbrel",
    "description": "Compare Uncloud with Nextcloud, Umbrel and BeeStation, and find alternatives to your existing cloud storage, notes and password subscriptions.",
    "headline": "Find the personal cloud that fits you.",
    "lede": "There are several good ways to take ownership of your digital life. The best one depends on whether you want a broad platform, a home server operating system, dedicated hardware, or one app on your Mac.",
    "cards": [
      [
        "Nextcloud",
        "A broad self-hosted workspace with collaborative office tools, calendar, mail, chat and apps. All-in-One simplifies server deployment; hosted options are available.",
        "uncloud-vs-nextcloud"
      ],
      [
        "Umbrel",
        "A home server operating system with built-in files and photo tools plus an app ecosystem. Install on compatible hardware or buy an appliance.",
        "uncloud-vs-umbrel"
      ],
      [
        "Synology BeeStation",
        "A dedicated storage appliance with strong photo management and backup features.",
        "uncloud-vs-beestation"
      ],
      [
        "Uncloud",
        "A focused household personal cloud app on your existing Mac, with integrated files, imported notes, passwords, email and chat.",
        "personal-cloud"
      ]
    ],
    "detailTitle": "Already paying for cloud services?",
    "detail": "Uncloud can help you move your existing data, but it is not a feature-for-feature replacement for every service. Compare the capabilities that matter to you before canceling subscriptions.",
    "links": [
      [
        "dropbox-alternative",
        "Dropbox alternative"
      ],
      [
        "google-drive-alternative",
        "Google Drive alternative"
      ],
      [
        "icloud-alternative",
        "iCloud alternative"
      ],
      [
        "onedrive-alternative",
        "OneDrive alternative"
      ],
      [
        "evernote-alternative",
        "Evernote alternative"
      ],
      [
        "notion-alternative",
        "Notion alternative"
      ],
      [
        "1password-alternative",
        "1Password alternative"
      ],
      [
        "lastpass-alternative",
        "LastPass alternative"
      ]
    ],
    "faq": [
      [
        "Is Uncloud open source?",
        "The repository is publicly visible and the product is proprietary licensed. It uses separately licensed components."
      ],
      [
        "Which should I choose?",
        "Choose Nextcloud for a broader collaborative workspace, Umbrel for an extensible home server, BeeStation for a storage appliance, or Uncloud for an integrated household app on a compatible Mac."
      ]
    ]
  },
  "personal-cloud-software": {
    "label": "Personal cloud software",
    "title": "Personal Cloud Software Without a New OS | Uncloud",
    "description": "Compare personal cloud software approaches: a native Mac application, a self-hosted server stack, a home server OS, or a storage appliance.",
    "headline": "Personal cloud software, not a new infrastructure project.",
    "lede": "A private cloud can be assembled from self-hosted applications or purchased as a dedicated appliance. Uncloud offers another approach: install one app on a compatible Mac and give everyone their own account.",
    "cards": [
      [
        "Keep your operating system",
        "Use an existing Mac with macOS 12 or later. No separate operating system installation is needed."
      ],
      [
        "One integrated set of tools",
        "Files, imported notes, password vaults, mail and chat share household administration."
      ],
      [
        "Remote access",
        "Approve built-in remote access through Tailscale. No router port forwarding or custom domain required for the standard setup."
      ],
      [
        "Choose storage and protection",
        "Use an internal or connected drive, keep the host awake and configure backup."
      ]
    ],
    "detailTitle": "Choose the approach that matches your needs.",
    "detail": "Nextcloud and Umbrel offer wider app ecosystems and BeeStation offers a turnkey appliance. Uncloud deliberately focuses on common household needs instead of trying to run every application.",
    "links": [
      [
        "compare",
        "Compare personal clouds"
      ],
      [
        "mac-personal-cloud",
        "Set up on a Mac"
      ],
      [
        "personal-cloud",
        "Explore features"
      ]
    ],
    "faq": [
      [
        "Is the host just a normal Mac?",
        "Yes, the consumer installer runs on a compatible Mac. It installs background services and uses the storage you choose."
      ],
      [
        "Does that mean there is nothing to maintain?",
        "No. Keep the host awake and connected, install updates, monitor available space and test your backups."
      ]
    ]
  },
  "mac-personal-cloud": {
    "label": "Personal cloud for Mac",
    "title": "Turn Your Mac Into a Personal Cloud | Uncloud",
    "description": "Reuse a compatible Mac or Mac mini as your household’s private personal cloud. Install Uncloud, choose storage and turn on remote access.",
    "headline": "Give the Mac you already own a second job.",
    "lede": "An old Mac mini, desktop or suitable laptop can become the personal cloud for your household. Install Uncloud like a normal Mac app, rather than buying a dedicated storage device.",
    "cards": [
      [
        "Check compatibility",
        "Use a Mac running macOS 12 or later, Intel or Apple silicon, with enough storage for your data."
      ],
      [
        "Choose the drive",
        "Use internal storage or a connected Mac-compatible drive. Plan enough capacity for imports and growth."
      ],
      [
        "Keep it online",
        "The host needs to be awake and connected for remote access. A closed laptop lid can make it sleep; FileVault may require a local unlock after restart."
      ],
      [
        "Set up in minutes",
        "Install the app, choose the host storage, create accounts and approve remote access. Large data imports take longer."
      ],
      [
        "Access it from your other devices",
        "Use browsers on computers, tablets and phones. Mac sync is built in; compatible Windows sync is available through Syncthing."
      ],
      [
        "Protect the host",
        "Keep macOS and Uncloud updated, configure a separate backup and store your recovery information safely."
      ]
    ],
    "detailTitle": "Already have a Mac mini gathering dust?",
    "detail": "Start with the equipment you have. You can add storage later rather than paying for a larger cloud storage plan. For a laptop, make sure the power and sleep configuration suits an always-available host.",
    "links": [
      [
        "hardware",
        "Recommended storage"
      ],
      [
        "help#set-up",
        "Setup guide"
      ],
      [
        "compare",
        "Compare appliances"
      ]
    ],
    "faq": [
      [
        "Does a Mac need to be dedicated to Uncloud?",
        "No, but it must remain awake and online whenever household members need remote access."
      ],
      [
        "Can I use a Windows PC as the host?",
        "The packaged host application currently requires macOS. Windows users can access it from a browser and manually configure sync."
      ]
    ]
  },
  "about": {
    "label": "About Uncloud",
    "title": "Why I Built Uncloud | Uncloud",
    "description": "Meet the founder and learn why Uncloud was built to help ordinary households own their digital lives without another home server project.",
    "headline": "I wanted my digital life back at home.",
    "lede": "I’m Ethan Teng, the founder of Uncloud. I built it because I wanted to stop renting storage I already owned, without spending my weekends maintaining another home server.",
    "cards": [
      [
        "It started with my own data",
        "I had files and notes spread across Dropbox, Evernote, Google Drive and iCloud. I wanted to bring them together on a computer I already owned."
      ],
      [
        "Make ownership approachable",
        "There are powerful ways to self-host, but not everyone wants to install an operating system, configure a server stack or buy specialized hardware."
      ],
      [
        "Build around everyday life",
        "Uncloud has grown from file storage into a household personal cloud for notes, passwords, email and chats. The goal is to make owning your digital life a practical option."
      ]
    ],
    "detailTitle": "A small product with a clear purpose.",
    "detail": "I’ve moved my own data over and canceled subscriptions. I’m building Uncloud for people who want that same outcome, and I welcome feedback about what makes switching easier or harder.",
    "links": [
      [
        "personal-cloud",
        "Explore Uncloud"
      ],
      [
        "switch",
        "How to switch"
      ],
      [
        "compare",
        "Compare alternatives"
      ]
    ],
    "faq": [
      [
        "Who builds Uncloud?",
        "Uncloud is built by Ethan Teng through Ethan Teng Consulting LLC. Reach out at hello@uncloud.life."
      ],
      [
        "Can I see the project code?",
        "Yes, the source is publicly visible on GitHub. Uncloud is proprietary software; third-party components have their own licenses."
      ]
    ]
  }
};
export const FEATURE_SLUGS = Object.keys(PAGES);
const ORIGIN = "https://www.uncloud.life";
const TRACKING = "<!-- Only the public landing site sends measurement. Local/preview builds stay quiet. -->\n    <script>\n      window.dataLayer = window.dataLayer || [];\n      function gtag() { dataLayer.push(arguments); }\n      gtag('set', { allow_google_signals: false, allow_ad_personalization_signals: false });\n      if (new URLSearchParams(location.search).get('measurement_debug') === '1') {\n        gtag('set', { debug_mode: true });\n      }\n      if (['uncloud.life', 'www.uncloud.life'].includes(location.hostname)) {\n        (function(w,d,s,l,i){w[l]=w[l]||[];w[l].push({'gtm.start':\n        new Date().getTime(),event:'gtm.js'});var f=d.getElementsByTagName(s)[0],\n        j=d.createElement(s),dl=l!='dataLayer'?'&l='+l:'';j.async=true;j.src=\n        'https://www.googletagmanager.com/gtm.js?id='+i+dl;f.parentNode.insertBefore(j,f);\n        })(window,document,'script','dataLayer','GTM-KS2XST5Z');\n      }\n    </script>";
const FOOTER = "<footer class=\"site-footer\">\n        <nav class=\"compare-nav site-directory\" aria-label=\"Explore Uncloud\"><div><strong>Personal cloud</strong><a href=\"/personal-cloud\">Overview</a>\n<a href=\"/files\">Files</a>\n<a href=\"/photos\">Photos</a>\n<a href=\"/notes\">Notes</a>\n<a href=\"/passwords\">Passwords</a>\n<a href=\"/email\">Email</a>\n<a href=\"/chat\">Chats</a>\n<a href=\"/backup\">Backup & recovery</a></div><div><strong>Compare</strong><a href=\"/compare\">All comparisons</a>\n<a href=\"/uncloud-vs-nextcloud\">Uncloud vs. Nextcloud</a>\n<a href=\"/uncloud-vs-umbrel\">Uncloud vs. Umbrel</a>\n<a href=\"/uncloud-vs-beestation\">Uncloud vs. BeeStation</a></div><div><strong>Switch from</strong><a href=\"/dropbox-alternative\">Dropbox alternative</a>\n<a href=\"/google-drive-alternative\">Google Drive alternative</a>\n<a href=\"/icloud-alternative\">iCloud alternative</a>\n<a href=\"/onedrive-alternative\">OneDrive alternative</a>\n<a href=\"/evernote-alternative\">Evernote alternative</a>\n<a href=\"/notion-alternative\">Notion alternative</a>\n<a href=\"/1password-alternative\">1Password alternative</a>\n<a href=\"/lastpass-alternative\">LastPass alternative</a></div><div><strong>Resources</strong><a href=\"/switch\">Switching to Uncloud</a>\n<a href=\"/personal-cloud-software\">Personal cloud software</a>\n<a href=\"/mac-personal-cloud\">Personal cloud for Mac</a>\n<a href=\"/about\">About Uncloud</a><a href=\"/#pricing\">Pricing</a></div></nav>\n        <div class=\"footer-links\">\n          <a class=\"partners-link\" href=\"/help\">Help</a>\n          <a class=\"partners-link\" href=\"/faq\">FAQ</a>\n          <a class=\"partners-link\" href=\"/hardware\">Buy more storage</a>\n          <a class=\"partners-link\" href=\"/partners\">For Partners</a>\n          <span class=\"social-links\">\n            <a id=\"instagram-footer\" class=\"instagram-link\" href=\"https://www.instagram.com/uncloudlife/\" aria-label=\"Uncloud on Instagram\">\n              <svg viewBox=\"0 0 24 24\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><g fill=\"none\" stroke=\"currentColor\" stroke-width=\"2.2\"><rect x=\"2.6\" y=\"2.6\" width=\"18.8\" height=\"18.8\" rx=\"5.4\"/><circle cx=\"12\" cy=\"12\" r=\"4.4\"/></g><circle cx=\"17.5\" cy=\"6.5\" r=\"1.35\" fill=\"currentColor\"/></svg>\n            </a>\n            <a id=\"x-footer\" class=\"x-link\" href=\"https://x.com/uncloudlife\" aria-label=\"Uncloud on X\">\n              <svg viewBox=\"-1.5 -1.5 27 27\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M18.901 1.153h3.68l-8.04 9.19L24 22.846h-7.406l-5.8-7.584-6.638 7.584H.474l8.6-9.83L0 1.154h7.594l5.243 6.932ZM17.61 20.644h2.039L6.486 3.24H4.298Z\"/></svg>\n            </a>\n            <a id=\"youtube-footer\" class=\"youtube-link\" href=\"https://www.youtube.com/@Uncloud-life\" aria-label=\"Uncloud on YouTube\">\n              <svg viewBox=\"0 0 24 24\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M23.498 6.186a3.016 3.016 0 0 0-2.122-2.136C19.505 3.545 12 3.545 12 3.545s-7.505 0-9.377.505A3.017 3.017 0 0 0 .502 6.186C0 8.07 0 12 0 12s0 3.93.502 5.814a3.016 3.016 0 0 0 2.122 2.136c1.871.505 9.376.505 9.376.505s7.505 0 9.377-.505a3.015 3.015 0 0 0 2.122-2.136C24 15.93 24 12 24 12s0-3.93-.502-5.814zM9.545 15.568V8.432L15.818 12l-6.273 3.568z\"/></svg>\n            </a>\n            <a id=\"github-footer\" class=\"github-link\" href=\"https://github.com/ethanteng/homebase\" aria-label=\"Uncloud on GitHub\">\n              <svg viewBox=\"0 0 16 16\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0016 8c0-4.42-3.58-8-8-8z\"/></svg>\n            </a>\n          </span>\n        </div>\n        <div class=\"footer-legal\">\n          <p>© 2026 Ethan Teng Consulting LLC</p>\n          <a href=\"/privacy\">Privacy</a>\n          <a href=\"/terms\">Terms</a>\n        </div>\n      </footer>";
const esc = (s) => String(s).replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;");
const link = (slug, label) => '<a href="/'+esc(slug)+'">'+esc(label)+' →</a>';
const buy = (where) => '<a class="primary-link" id="buy-'+where+'" href="/buy" rel="nofollow" data-buy>Buy now</a>';
export function renderFeature(slug) {
  const p = PAGES[slug], url = ORIGIN+"/"+slug;
  const ld = {"@context":"https://schema.org","@graph":[{"@type":"WebPage","@id":url+"#webpage",url,name:p.title,description:p.description,inLanguage:"en",isPartOf:{"@id":ORIGIN+"/#website"}},{"@type":"BreadcrumbList","itemListElement":[{"@type":"ListItem",position:1,name:"Uncloud",item:ORIGIN+"/"},{"@type":"ListItem",position:2,name:p.label,item:url}]},{"@type":"FAQPage",mainEntity:p.faq.map(([q,a])=>({"@type":"Question",name:q,acceptedAnswer:{"@type":"Answer",text:a}}))}]};
  const image = p.image ? '<figure class="pc-feature-art"><picture><source media="(max-width:620px)" srcset="./screens/tour-'+p.image+'-phone.webp" width="320" height="600" /><img src="./screens/tour-'+p.image+'.webp" width="1060" height="600" alt="'+esc(p.art)+'" /></picture><figcaption>Product view; some screens are illustrative. Native app availability varies.</figcaption></figure>' : '<div class="pc-feature-art"><div class="pc-card"><p class="pc-kicker">Your Mac at home</p><img src="./uncloud.png" alt="" width="72" height="72" style="width:72px;height:72px"/><h3>One app. Your household’s cloud.</h3><p>Files · Photos · Notes · Passwords · Email · Chats</p><p>Use the storage you own. Access your cloud from any browser when your host is online.</p></div></div>';
  const cards = p.cards.map(([title,body,dest])=>'<article class="pc-card"><h3>'+esc(title)+'</h3><p>'+esc(body)+'</p>'+(dest?link(dest,title):"")+'</article>').join("\n");
  const faq = p.faq.map(([q,a])=>'<details><summary>'+esc(q)+'</summary><p>'+esc(a)+'</p></details>').join("\n");
  const related = p.links.map(([dest,label])=>'<li>'+link(dest,label)+'</li>').join("\n");
  return `<!doctype html>
<!-- Generated by feature-pages.mjs. -->
<html lang="en">
<head>
<meta charset="UTF-8" />
${TRACKING}
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<meta name="theme-color" content="#ffffff" />
<title>${esc(p.title)}</title>
<meta name="description" content="${esc(p.description)}" />
<meta property="og:title" content="${esc(p.title)}" />
<meta property="og:description" content="${esc(p.description)}" />
<meta property="og:type" content="website" />
<meta property="og:site_name" content="Uncloud" />
<meta property="og:url" content="${url}" />
<meta property="og:image" content="${ORIGIN}/social-card.png" />
<meta property="og:image:alt" content="Uncloud — your own personal cloud" />
<meta name="twitter:card" content="summary_large_image" />
<meta name="twitter:title" content="${esc(p.title)}" />
<meta name="twitter:description" content="${esc(p.description)}" />
<meta name="twitter:image" content="${ORIGIN}/social-card.png" />
<link rel="canonical" href="${url}" />
<script type="application/ld+json">${JSON.stringify(ld).replace(/</g,"\\u003c")}</script>
<link rel="icon" type="image/png" href="./uncloud.png" />
<link rel="stylesheet" href="./styles.css" />
<link rel="stylesheet" href="./personal-cloud.css" />
<script type="module" src="./main.js"></script>
</head>
<body class="pc-feature-page">
<a class="skip-link" href="#main">Skip to content</a>
<div class="page">
<header class="site-header">
<a class="wordmark" href="/" aria-label="Uncloud home"><img src="./uncloud.png" width="32" height="32" alt="" />Uncloud</a>
${headerActions(slug)}
</header>
<main id="main">
<section class="pc-feature-hero" aria-labelledby="hero-heading">
<div><p class="pc-kicker">Uncloud · ${esc(p.label)}</p><h1 id="hero-heading">${esc(p.headline)}</h1><p class="pc-lede">${esc(p.lede)}</p><div class="hero-actions">${buy("hero")}<a class="pc-button" href="/#tour">See how it works</a></div><p class="pc-small" style="margin-top:16px">$99 once for Uncloud Home · macOS 12 or later</p></div>
${image}
</section>
<section class="pc-section" aria-labelledby="features-heading">
<div class="pc-heading"><p class="pc-kicker">What you can do</p><h2 id="features-heading">${slug==="compare"?"Four approaches to ownership.":"Made for everyday life."}</h2></div>
<div class="pc-grid">${cards}</div>
</section>
<section class="pc-section"><div class="pc-band pc-split"><div><p class="pc-kicker">Good to know</p><h2>${esc(p.detailTitle)}</h2><p>${esc(p.detail)}</p></div><div><h3>Explore more</h3><ul class="pc-list">${related}</ul></div></div></section>
<section class="pc-section" aria-labelledby="questions-heading"><div class="pc-faq"><div class="pc-heading"><h2 id="questions-heading">Common questions</h2></div>${faq}</div></section>
<section class="pc-close" id="early-access" aria-labelledby="close-heading"><h2 id="close-heading">Bring your digital life home.</h2><p>One app on a Mac you already own. $99 once for your household.</p>${buy("close")}<p><a href="/switch">How to switch</a> · <a href="/#pricing">What’s included</a></p></section>
</main>
${FOOTER.replace("__DIRECTORY__",footerNavigation(slug))}
</div>
</body>
</html>
`;
}
export const file = slug => fileURLToPath(new URL("./"+slug+".html",import.meta.url));
if (process.argv[1] === fileURLToPath(import.meta.url)) {
  for (const slug of FEATURE_SLUGS) writeFileSync(file(slug), renderFeature(slug));
  console.log("Wrote "+FEATURE_SLUGS.join(", "));
}
