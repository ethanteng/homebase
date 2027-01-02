// Generated feature and category pages. Edit this source, then run node landing/feature-pages.mjs.
import { writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { headerActions, footerNavigation } from "./site-navigation.mjs";
import { renderComparisonOverview } from "./comparison-overview.mjs";
import { backupDiagram, recoverySteps, backupHistory } from "./backup-marketing.mjs";
import { bookingLink, bookingPicture } from "./booking-marketing.mjs";
export const PAGES = {
  "files": {
    "label": "Files",
    "title": "Private File Storage on Your Mac | Uncloud",
    "description": "Keep files on your own Mac, sync folders, share documents by link and access your personal space from any browser with Uncloud.",
    "headline": "Your files. Your own storage.",
    "lede": "Store, sync and share files on your own Mac. Everyone at home gets their own space.",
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
        "Files deleted in Uncloud go to Trash for 30 days. With optional Uncloud Backup via IDrive, you can also restore individual files and folders from retained offsite snapshots."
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
    "lede": "Import your existing Google Photos and iCloud libraries. Keep the originals on your Mac and share them from anywhere.",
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
        "Protect your photo library with IDrive",
        "Optional Uncloud Backup encrypts your imported originals on your Mac and keeps a second copy offsite in IDrive e2. Recover them if a drive fails or the Mac is lost."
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
        "How are imported photos organized?",
        "Uncloud organizes imported photos and videos into folders by year and recreates album pages where supported."
      ],
      [
        "Can I share photos with my family?",
        "Yes. Browse your photo files and share selected files or folders using links."
      ],
      [
        "How do I keep my photos safe?",
        "Enable optional Uncloud Backup with IDrive to keep an encrypted copy of your library away from home. A separate local backup adds another layer of protection."
      ]
    ]
  },
  "notes": {
    "label": "Notes",
    "title": "Keep Your Evernote and Notion Notes | Uncloud",
    "description": "Import Evernote notebooks and Notion pages, keep their content and attachments on your Mac, edit supported pages and share them by link.",
    "headline": "Give years of notes a new home.",
    "lede": "Bring your existing Evernote and Notion pages home. Read, edit and share them from your browser.",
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
      ]
    ],
    "detailTitle": "A practical way to preserve what you’ve written.",
    "detail": "Keep years of notebooks and pages close at hand. Read, update and share imported notes from your own cloud, with the original exports available whenever you need them.",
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
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
      ]
    ],
    "faq": [
      [
        "What can I edit in an imported note?",
        "Edit text, headings, links, lists, checklists and existing table content. Uncloud previews formatting changes before you save."
      ],
      [
        "Can someone without an account comment?",
        "Yes. Share the note using a Commenter link."
      ],
      [
        "Can I keep my original exports?",
        "Yes. Your original exports remain available alongside the imported content."
      ]
    ]
  },
  "passwords": {
    "label": "Passwords",
    "title": "Your Own Password Vault | Uncloud",
    "description": "Host your household’s password vaults on your Mac using integrated Vaultwarden and compatible Bitwarden apps, with device-side encryption.",
    "headline": "Your passwords. Your own vault.",
    "lede": "Give each person an encrypted vault on your Mac, with autofill through Bitwarden’s free apps.",
    "image": "passwords",
    "art": "Uncloud password setup and compatible mobile autofill",
    "cards": [
      [
        "Encrypted on your devices",
        "Your master password protects your vault before it reaches your Mac. Neither Uncloud nor household administrators can decrypt it without the key. Hosting your own vault reduces reliance on a password company’s shared infrastructure."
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
    "detailTitle": "Why host your own vault?",
    "detail": "Uncloud bundles Vaultwarden and guides household setup, so your encrypted vault lives on your Mac rather than a password provider’s servers. This reduces exposure to breaches of centralized vault storage. Use a strong master password and keep your devices secure. Bitwarden clients are separate applications. Uncloud isn’t affiliated with Bitwarden.",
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
        "help/passwords",
        "Password setup guide"
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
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
    "lede": "One inbox for the accounts you use. Keep a searchable copy of your email on your Mac.",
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
        "Reclaim storage and reduce AI exposure",
        "Opt in to remove messages from your provider after they have been copied and successfully backed up through Uncloud Backup with IDrive. Your archive stays searchable on your Mac."
      ],
      [
        "Protect your inbox",
        "Remote images are not loaded until requested. Mail content and attachments are kept with your household data."
      ],
      [
        "Connect the accounts you use",
        "Connect supported IMAP and SMTP accounts using compatible credentials or app passwords. Proton users can connect through Proton Mail Bridge with an eligible plan."
      ]
    ],
    "detailTitle": "How your email archive stays at home.",
    "detail": "Email providers increasingly use AI to summarize and search your inbox. Bring your mail home and choose to remove it from your provider’s mailbox, leaving less of your history available to those features. This workflow requires optional offsite backup with IDrive to be enabled and successful. It is off by default. Your provider still handles sending and receiving new mail; removing messages does not undo earlier processing or remove copies held elsewhere.",
    "links": [
      [
        "backup",
        "How backup works"
      ],
      [
        "help/mail",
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
        "Can each person connect their own email accounts?",
        "Yes. Each household member connects and manages their own compatible accounts."
      ]
    ]
  },
  "calendar": {
    "label": "Calendar",
    "title": "Calendar and Booking Links on Your Own Mac | Uncloud",
    "description": "Share a booking link that offers only the times you’re free, checked across your Google, iCloud, Fastmail, Zoho and Proton calendars. $99 once.",
    "headline": "Let people book time with you.",
    "lede": "Share a link that offers only the times you’re free, checked against every calendar you’ve connected.",
    "cards": [
      [
        "A link for each kind of meeting",
        "Set the length, your hours, how much notice you need and what to ask."
      ],
      [
        "No more double-booking",
        "Work, family and personal calendars all count. If you’re busy on one, that time isn’t offered."
      ],
      [
        "Plans change",
        "Whoever booked can move or cancel from their own link, and your calendar keeps up."
      ],
      [
        "Video or in person",
        "An Uncloud call or Google Meet made for each booking, your own video link, a phone call or a place."
      ],
      [
        "See every calendar together",
        "One schedule by day, week, month or list, in your browser or on your phone."
      ],
      [
        "Everyone gets their own",
        "Each person in the household has their own calendars and links, private to them."
      ]
    ],
    "detailTitle": "Keep the calendars you have.",
    "detail": "Sign in to Google, connect iCloud, Fastmail or Zoho with an app password, or add Proton with its share link. Uncloud keeps a copy on your Mac, works out your free times there, and puts each booking on the calendar you choose. Bookings can go into any calendar but Proton, which counts toward your busy times. An admin turns Calendar on for each person. Booking links need Access from anywhere, with your Mac awake and online.",
    "links": [
      [
        "email",
        "Email"
      ],
      [
        "personal-cloud",
        "Explore all features"
      ]
    ],
    "faq": [
      [
        "What can people see when they open my link?",
        "Your name, the kind of meeting, and the times you’re free. Not what fills the rest of your day, and not which calendars you use."
      ],
      [
        "Do I need a Google or iCloud calendar?",
        "No. Everyone gets a calendar in Uncloud, kept on your Mac, to add events to. You can also connect the calendars you have, and see them all together. You change those events where they are now."
      ],
      [
        "Which calendars can I connect?",
        "Google, iCloud, Fastmail, Zoho and others that use CalDAV. Proton works too, for your schedule and busy times. Outlook and Microsoft 365 calendars can’t be connected."
      ]
    ]
  },
  "chat": {
    "label": "Chats",
    "title": "Private Household Chat and Guest Channels | Uncloud",
    "description": "Create household channels, send direct messages, share files, use threads and reactions, and invite guests by link. Chats stay on your Mac.",
    "headline": "A private place for family and friends.",
    "lede": "Household channels, direct messages and file sharing. Invite family and friends by link.",
    "image": "chat",
    "art": "Chat channels, conversations and guest invitations",
    "cards": [
      [
        "Channels and direct messages",
        "Create open or private household channels, or message individuals and small groups."
      ],
      [
        "Invite guests by link",
        "Relatives and friends can join an invited channel from a browser without a full Uncloud account. They can message the people they share a channel with, and cannot browse household files."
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
        "Messages and ordinary attachments are stored on your household host and included in optional encrypted offsite backup through IDrive."
      ],
      [
        "Notifications on iPhone",
        "Receive chat notifications in the iPhone app. Guests can join an invited channel from their browser. See the help guide for app setup and access."
      ]
    ],
    "detailTitle": "Family group chat, without another account for guests.",
    "detail": "Create a channel for a trip, a family gathering or a shared project. Invite people who need to participate, and remove their access when the conversation is over. Messages and ordinary attachments live on your household host. GIFs are fetched from GIPHY and notifications use an external relay.",
    "links": [
      [
        "files",
        "File storage"
      ],
      [
        "help/chat",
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
        "No. Guests are limited to the channels you invite them to, and open channels you group with those by tag. They cannot access the rest of Uncloud."
      ],
      [
        "Where are my chats stored?",
        "Messages and ordinary attachments are stored on your household’s Mac and access is controlled by channel membership and household accounts."
      ],
      [
        "Can I save an attachment to My files?",
        "Yes. Copy chat attachments into your own file space, or attach documents directly from My files."
      ]
    ]
  },
  "video-calls": {
    "label": "Video calls",
    "title": "Private Video Calls for Your Household | Uncloud",
    "description": "Video calls for family and friends, right in the browser and end-to-end encrypted. Guests join from a link, with no account or app. $99 once.",
    "headline": "Video calls with the people you love.",
    "lede": "Call your household, or anyone you send a link to. Calls open in a browser, so guests don’t need an account or an app.",
    "cards": [
      [
        "A room that’s always there",
        "Everyone has a room with a link that stays the same. Make more for a book club or a weekly family call. Guests ask to be let in."
      ],
      [
        "Put a call on the calendar",
        "Choose Uncloud call for an event and the link goes in the invitation. Booking links can give each meeting a call of its own."
      ],
      [
        "Go from chat to a call",
        "Start a call from a channel or direct message, and the people in it can join."
      ],
      [
        "Nothing to install",
        "Guests open your link on a computer or phone, type their name and join."
      ],
      [
        "Share your screen",
        "Show everyone your screen, or one window or tab, from a computer."
      ],
      [
        "Encrypted from end to end",
        "Each call has its own key, made on your Mac. Neither Uncloud nor LiveKit, the company that carries the calls, can see or hear them. Uncloud doesn’t record calls."
      ]
    ],
    "detailTitle": "What a call needs.",
    "detail": "An admin turns calls on in Settings. They need Access from anywhere, with your Mac awake and online. Up to 10 people can be on a call, and your household can have two calls going at once. Calls travel through LiveKit, a video company. It can’t see or hear them, but it does learn network addresses and when people join and leave.",
    "links": [
      [
        "help/calls",
        "Video calls help"
      ],
      [
        "chat",
        "Chats"
      ],
      [
        "calendar",
        "Calendar"
      ]
    ],
    "faq": [
      [
        "Do guests need an account or an app?",
        "No. They open your link in a browser on a computer or phone, type their name and join. Guests wait until someone from your household is on the call."
      ],
      [
        "Who can see or hear my calls?",
        "Only the people on them. Calls are end-to-end encrypted, with a key your Mac gives to the people who join. Uncloud and LiveKit, whose servers carry the calls, don’t have it."
      ],
      [
        "Can someone with my link walk in?",
        "Guests ask to be let in to a room, and you can turn them away. You can also change a room’s link so the old one stops working. The link in a calendar invitation lets people join without asking."
      ],
      [
        "How many people can be on a call?",
        "Up to 10. Your household can have two calls going at once."
      ]
    ]
  },
  "backup": {
    "label": "Backup & recovery",
    "title": "Uncloud Backup with IDrive | Encrypted Offsite Recovery",
    "description": "Recover your personal cloud if your Mac fails. Uncloud Backup uses IDrive e2 for encrypted nightly offsite backups and recovery on a replacement Mac.",
    "headline": "If your Mac fails, get your Uncloud back.",
    "lede": "Keep an encrypted copy of your household’s digital life offsite with IDrive e2. Rebuild Uncloud on a replacement Mac using your recovery kit.",
    "cards": [
      [
        "A safe copy away from home",
        "Your everyday data lives on your Mac. Uncloud Backup keeps an encrypted second copy in IDrive e2 cloud storage, so a drive failure, theft or damage at home does not have to mean losing your household’s data."
      ],
      [
        "Encrypted before it leaves your Mac",
        "Uncloud encrypts the backup locally, including file names, before uploading. Your household holds the backup password; neither IDrive nor Uncloud has that password."
      ],
      [
        "Automatic nightly backups",
        "Once enabled, Uncloud backs up new and changed data each night. It manages the IDrive e2 storage for you, so there’s no separate IDrive account to set up or sign into."
      ],
      [
        "Recover your household’s digital life",
        "A host rebuild brings back backed-up files, imported notes, household accounts, password vaults, email, calendars and chats, not just a folder of documents."
      ],
      [
        "Restore individual files and folders",
        "Pick a retained backup date in Backups and restore what you need. A newer copy is kept rather than overwritten."
      ],
      [
        "Check that your backup is working",
        "See backup progress and the last successful backup in Uncloud. Use Verify the backup to test recovery and keep your recovery kit somewhere safe."
      ]
    ],
    "detailTitle": "Your personal cloud stays yours.",
    "detail": "Uncloud Backup is the optional offsite protection built into your personal cloud. IDrive e2 provides the cloud storage; Uncloud handles encryption, scheduling and recovery. You can also use a separate Time Machine drive for an additional local copy. Syncing alone is not a backup.",
    "links": [
      [
        "help/backup#offsite-backup",
        "Set up Uncloud Backup"
      ],
      [
        "switch#backup",
        "Protect your data before switching"
      ],
      [
        "hardware",
        "Choose storage for your Mac"
      ]
    ],
    "faq": [
      [
        "What happens if my Mac crashes or the drive fails?",
        "If you have a successful Uncloud Backup with IDrive, use your recovery kit to rebuild Uncloud on a compatible replacement Mac with enough storage. Your household accounts and backed-up files, password vaults, mail, calendars and chats can return from that backup."
      ],
      [
        "What does IDrive do?",
        "IDrive e2 provides the offsite cloud storage. Uncloud manages that storage, encrypts data on your Mac before upload, schedules backups and handles restores. You do not need a separate IDrive account."
      ],
      [
        "Can IDrive or Uncloud read my backup?",
        "The backup is encrypted on your host before uploading, including file names. The backup password stays with your household. Keep the password and recovery token somewhere safe, separate from your Mac."
      ],
      [
        "What if I delete a file by mistake?",
        "Open Backups, pick an available date and restore your file or folder. Existing newer files are not overwritten. The default retention policy keeps 7 daily, 4 weekly and 12 monthly snapshots."
      ],
      [
        "How much data can I get back?",
        "Recovery returns data from a successful backup. Keep your Mac connected, check backup status and save the recovery kit. The first backup and a full rebuild can take time for large libraries."
      ],
      [
        "Do I need to configure backup before removing mail from my email provider?",
        "Yes. Uncloud’s email storage cleanup requires a successful offsite backup of the messages before they are removed from your provider."
      ]
    ]
  },
  "personal-cloud": {
    "label": "Personal cloud",
    "title": "Your Household’s Personal Cloud | Uncloud",
    "description": "Learn what a personal cloud is and how Uncloud turns a Mac into one for household files, notes, passwords, email, calendars, chats and calls.",
    "headline": "A personal cloud for everyday life.",
    "lede": "One app for your household’s files, photos, notes, passwords, email, calendars, chats and video calls. On the Mac you already own.",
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
        "Calendar",
        "Your calendars in one schedule, with links people can book you from.",
        "calendar"
      ],
      [
        "Chats",
        "Channels, direct messages, threads and guest invitations.",
        "chat"
      ],
      [
        "Video calls",
        "Encrypted calls in a browser. Guests join from a link.",
        "video-calls"
      ],
      [
        "Backup with IDrive",
        "Optional encrypted nightly offsite backup protects your household’s data and lets you rebuild Uncloud if your Mac fails.",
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
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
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
    "headline": "Compare Uncloud with other personal clouds.",
    "lede": "Choose Uncloud to set up a household cloud on your Mac, Nextcloud for collaborative work, Umbrel for a home server you can extend with apps, or BeeStation for dedicated file and photo storage.",
    "cards": [],
    "detailTitle": "Already paying for cloud services?",
    "detail": "Bring over the files, photos, notes and passwords you already have, and move your chats and calls. See the migration and service comparisons below to find the workflows that fit your household.",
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
      ],
      [
        "slack-alternative",
        "Slack alternative"
      ],
      [
        "zoom-alternative",
        "Zoom alternative"
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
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
    "headline": "Choose personal cloud software for your household.",
    "lede": "A Mac app like Uncloud uses a compatible Mac and the drives you choose. You can also set up a server platform, install a home server operating system, or buy a dedicated storage appliance.",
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
        "Use an internal or connected drive and keep the host awake. Enable optional encrypted offsite backup with IDrive to protect your household’s data.",
        "backup"
      ]
    ],
    "detailTitle": "Choose the approach that matches your needs.",
    "detail": "Uncloud brings everyday household tools together in one app on a Mac you already own. Choose your storage, connect your devices and manage everyone’s accounts from one place.",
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
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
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
    "title": "Turn a Mac mini Into a Personal Cloud | Uncloud",
    "description": "Turn a Mac mini into a private home cloud. Check macOS compatibility, choose a drive, install Uncloud, and set up remote access and backups.",
    "headline": "Turn a Mac mini into a personal cloud.",
    "lede": "Uncloud turns a compatible Mac into a private cloud for your household. Keep files and photos on your own drive, with separate accounts and remote access for everyone.",
    "cards": [
      [
        "Check your Mac",
        "Uncloud supports Intel and Apple silicon Macs running macOS 12 Monterey or later. Check your model and macOS version in About This Mac."
      ],
      [
        "Choose your storage",
        "Use the internal drive or a connected drive formatted as APFS or Mac OS Extended. Leave room for the files you plan to bring over and for new files.",
        "hardware"
      ],
      [
        "Install Uncloud",
        "Choose Store everyone’s files here, enter your install code and choose where to store files. Leave Keep this Mac awake selected, then create the first account in your browser.",
        "help/set-up#set-up-host"
      ],
      [
        "Turn on remote access",
        "In Settings, turn on Access from anywhere and approve the connection in Tailscale. Open a sample file on your phone using cellular data to check that it works away from home.",
        "help/set-up#access-anywhere"
      ],
      [
        "Keep the Mac online",
        "Leave the host powered, awake and connected. Keep a laptop plugged in with the lid open. With FileVault enabled, sign in to the Mac after it restarts so Uncloud can start."
      ],
      [
        "Try restoring a file",
        "Enable optional encrypted offsite backup with IDrive e2, keep your recovery kit away from the Mac, and try restoring a sample file. A successful backup and the kit let you recover data on a replacement Mac.",
        "backup#recovery"
      ]
    ],
    "detailTitle": "Use your files from your other devices.",
    "detail": "Sign in from a browser on a computer, tablet or phone. The Uncloud Mac app can keep a folder in sync, and supported Syncthing clients can be set up manually on Windows. Try a small import first before moving your household’s files.",
    "links": [
      [
        "hardware",
        "Recommended storage"
      ],
      [
        "help/set-up",
        "Setup guide"
      ],
      [
        "compare",
        "Compare appliances"
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
      ]
    ],
    "faq": [
      [
        "Does a Mac need to be dedicated to Uncloud?",
        "No, but it must remain awake and online whenever household members need remote access."
      ],
      [
        "Which devices can access my personal cloud?",
        "With remote access enabled, household members can sign in from a browser on their computers, tablets and phones, including Windows and Android devices."
      ]
    ]
  },
  "about": {
    "label": "About Uncloud",
    "title": "Why I Built Uncloud | Uncloud",
    "description": "Meet the founder and learn why Uncloud was built to help ordinary households own their digital lives without another home server project.",
    "headline": "I wanted my digital life back at home.",
    "lede": "I built Uncloud to stop renting storage I already owned, without maintaining another home server.",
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
        "Uncloud has grown from file storage into a household personal cloud for notes, passwords, email, calendars, chats and video calls. The goal is to make owning your digital life a practical option."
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
      ],
      [
        "backup",
        "Uncloud Backup with IDrive"
      ]
    ],
    "faq": [
      [
        "Who builds Uncloud?",
        "Uncloud is built by Ethan Teng through Baud Studios. Reach out at hello@uncloud.life."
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
export const TRACKING = "<!-- Only the public landing site sends measurement. Local/preview builds stay quiet. -->\n    <script>\n      window.dataLayer = window.dataLayer || [];\n      function gtag() { dataLayer.push(arguments); }\n      gtag('set', { allow_google_signals: false, allow_ad_personalization_signals: false });\n      if (new URLSearchParams(location.search).get('measurement_debug') === '1') {\n        gtag('set', { debug_mode: true });\n      }\n      if (['uncloud.life', 'www.uncloud.life'].includes(location.hostname)) {\n        (function(w,d,s,l,i){w[l]=w[l]||[];w[l].push({'gtm.start':\n        new Date().getTime(),event:'gtm.js'});var f=d.getElementsByTagName(s)[0],\n        j=d.createElement(s),dl=l!='dataLayer'?'&l='+l:'';j.async=true;j.src=\n        'https://www.googletagmanager.com/gtm.js?id='+i+dl;f.parentNode.insertBefore(j,f);\n        })(window,document,'script','dataLayer','GTM-KS2XST5Z');\n      }\n    </script>";
export const FOOTER = "<footer class=\"site-footer\">\n        __DIRECTORY__\n        <div class=\"footer-links\">\n          <a class=\"partners-link\" href=\"/help\">Help</a>\n          <a class=\"partners-link\" href=\"/faq\">FAQ</a>\n          <a class=\"partners-link\" href=\"/hardware\">Buy more storage</a>\n          <a class=\"partners-link\" href=\"/partners\">For Partners</a>\n          <span class=\"social-links\">\n            <a id=\"instagram-footer\" class=\"instagram-link\" href=\"https://www.instagram.com/uncloudlife/\" aria-label=\"Uncloud on Instagram\">\n              <svg viewBox=\"0 0 24 24\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><g fill=\"none\" stroke=\"currentColor\" stroke-width=\"2.2\"><rect x=\"2.6\" y=\"2.6\" width=\"18.8\" height=\"18.8\" rx=\"5.4\"/><circle cx=\"12\" cy=\"12\" r=\"4.4\"/></g><circle cx=\"17.5\" cy=\"6.5\" r=\"1.35\" fill=\"currentColor\"/></svg>\n            </a>\n            <a id=\"x-footer\" class=\"x-link\" href=\"https://x.com/uncloudlife\" aria-label=\"Uncloud on X\">\n              <svg viewBox=\"-1.5 -1.5 27 27\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M18.901 1.153h3.68l-8.04 9.19L24 22.846h-7.406l-5.8-7.584-6.638 7.584H.474l8.6-9.83L0 1.154h7.594l5.243 6.932ZM17.61 20.644h2.039L6.486 3.24H4.298Z\"/></svg>\n            </a>\n            <a id=\"youtube-footer\" class=\"youtube-link\" href=\"https://www.youtube.com/@Uncloud-life\" aria-label=\"Uncloud on YouTube\">\n              <svg viewBox=\"0 0 24 24\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M23.498 6.186a3.016 3.016 0 0 0-2.122-2.136C19.505 3.545 12 3.545 12 3.545s-7.505 0-9.377.505A3.017 3.017 0 0 0 .502 6.186C0 8.07 0 12 0 12s0 3.93.502 5.814a3.016 3.016 0 0 0 2.122 2.136c1.871.505 9.376.505 9.376.505s7.505 0 9.377-.505a3.015 3.015 0 0 0 2.122-2.136C24 15.93 24 12 24 12s0-3.93-.502-5.814zM9.545 15.568V8.432L15.818 12l-6.273 3.568z\"/></svg>\n            </a>\n            <a id=\"github-footer\" class=\"github-link\" href=\"https://github.com/ethanteng/homebase\" aria-label=\"Uncloud on GitHub\">\n              <svg viewBox=\"0 0 16 16\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"currentColor\" d=\"M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0016 8c0-4.42-3.58-8-8-8z\"/></svg>\n            </a>\n          </span>\n        </div>\n        <div class=\"footer-legal\">\n          <p>© 2026 Baud Studios</p>\n          <a href=\"/privacy\">Privacy</a>\n          <a href=\"/terms\">Terms</a>\n        </div>\n      </footer>";
const esc = (s) => String(s).replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;");
// FAQ answers show the support address as a link; the structured data keeps it as plain text.
const linkEmail = (html) => html.replaceAll("hello@uncloud.life", '<a href="mailto:hello@uncloud.life">hello@uncloud.life</a>');
const link = (slug, label) => '<a href="/'+esc(slug)+'">'+esc(label)+' →</a>';
const buy = (where) => '<a class="primary-link" id="buy-'+where+'" href="/buy" rel="nofollow" data-buy>Buy now</a>';
// Brief summaries for the initial scan; full feature descriptions remain available on demand.
const SCAN_HIGHLIGHTS = {
  "files": [
    [
      "A private space for everyone",
      "Each person has an account and their own files."
    ],
    [
      "Sync and access from anywhere",
      "Keep files in sync or open them in a browser."
    ],
    [
      "Share by link",
      "Give someone access without creating another account."
    ]
  ],
  "photos": [
    [
      "Import your existing library",
      "Bring home Google Takeout and Apple photo exports."
    ],
    [
      "Keep your originals",
      "Browse photos and videos, organized by year."
    ],
    [
      "Your own storage",
      "Use your Mac or connected drives."
    ]
  ],
  "notes": [
    [
      "Import Evernote and Notion",
      "Preserve your existing notes, pages and attachments."
    ],
    [
      "Read, edit and share",
      "Update imported pages and send a link."
    ],
    [
      "Keep your originals",
      "Your exports stay with your files."
    ]
  ],
  "passwords": [
    [
      "Encrypted on your devices",
      "Your master password protects your vault before it reaches your Mac."
    ],
    [
      "Familiar autofill",
      "Use Bitwarden’s free apps and extensions."
    ],
    [
      "Private and shared vaults",
      "Give everyone a vault; share selected household logins."
    ]
  ],
  "email": [
    [
      "All your compatible accounts",
      "Connect Gmail, iCloud and other supported providers."
    ],
    [
      "Read, search and send",
      "Manage your mail from a single inbox."
    ],
    [
      "Free up provider storage",
      "Reclaim space in your mailbox while keeping your email history."
    ]
  ],
  "chat": [
    [
      "Channels and direct messages",
      "Chat with your household in one place."
    ],
    [
      "Guests by link",
      "Invite family and friends without a full account."
    ],
    [
      "Files and conversations together",
      "Attach files and save chat attachments to your storage."
    ]
  ],
  "video-calls": [
    [
      "Join from a link",
      "Guests open it in a browser. No account or app."
    ],
    [
      "A room of your own",
      "One link that stays the same, for each person at home."
    ],
    [
      "End-to-end encrypted",
      "Only the people on the call can see or hear it."
    ]
  ],
  "backup": [
    [
      "Automatic nightly backups",
      "Uncloud handles your IDrive e2 storage."
    ],
    [
      "Encrypted before upload",
      "The backup password stays with your household."
    ],
    [
      "Recover more than files",
      "Rebuild backed-up accounts, notes, vaults, mail, calendars and chats."
    ]
  ],
  "personal-cloud-software": [
    [
      "Keep macOS",
      "Install a normal Mac app."
    ],
    [
      "One integrated experience",
      "Everyday tools and household administration together."
    ],
    [
      "Remote access built in",
      "Guided setup, without manual router port forwarding."
    ]
  ]
};

// One relevant next step per expanded feature section; full navigation lives in the header/footer.
const DETAIL_LINKS = {
  "files": [
    "switch",
    "Migration guide"
  ],
  "photos": [
    "switch#google",
    "Photo import guide"
  ],
  "notes": [
    "switch",
    "Migration guide"
  ],
  "passwords": [
    "help/passwords",
    "Password setup guide"
  ],
  "email": [
    "backup",
    "How backup protects your email"
  ],
  "chat": [
    "help/chat",
    "Chat help"
  ],
  "video-calls": [
    "help/calls",
    "Video calls help"
  ],
  "personal-cloud-software": [
    "compare",
    "Compare personal clouds"
  ],
  "mac-personal-cloud": [
    "help/set-up",
    "Read the full setup guide"
  ]
};

// Dated primary-source disclosures. Distinguish vault exposure from account-data incidents.
const PRIVACY_CONTEXT = {
  email: '<p class="scan-source-note">For example, <a href="https://support.google.com/mail/answer/16789526">Gmail’s AI Overviews</a> use the contents of relevant emails to answer questions. <a href="https://blog.google/products-and-platforms/products/gmail/privacy-in-gmail-with-gemini/">Google says</a> it does not train its foundational AI models on personal emails. Moving your archive home reduces the mail available to your provider’s inbox AI.</p>',
  passwords: '<p class="scan-source-note">In <a href="https://blog.lastpass.com/posts/notice-of-security-incident">December 2022</a>, LastPass disclosed that attackers had copied backups containing encrypted vault data. In <a href="https://blog.lastpass.com/posts/klue-supply-chain-incident-and-lastpass-response">June 2026</a>, LastPass reported a supplier breach exposing customer contact and support information, but not vaults. <a href="https://1password.com/blog/update-on-nov-2026-security-incident">1Password’s November 2026 incident</a> exposed some customer account information; the company says vault contents and their encryption keys were unaffected. With Uncloud, your encrypted vault is hosted at home, reducing dependence on centralized password-provider storage.</p>'
};

// Privacy benefits belong in the hero, with lightweight, accessible illustrations.
const PRIVACY_HERO = {
  email: {
    heading: "Keep AI out of your email archive.",
    copy: "Move your email history off your provider’s servers and keep it searchable on your Mac.",
    diagramTitle: "Your email history belongs at home.",
    fromLabel: "Email provider",
    fromTitle: "Your incoming mail",
    fromCopy: "Mail delivery and inbox AI features",
    transition: "Bring your email history home",
    toLabel: "Uncloud",
    toTitle: "Your searchable email archive",
    toCopy: "Stored on your own Mac",
    toIcon: "archive",
    caption: "Less of your email history available to your provider’s AI."
  },
  passwords: {
    heading: "Reduce exposure to password-provider breaches.",
    copy: "Keep encrypted vaults on your own Mac, with familiar autofill through Bitwarden’s free apps.",
    diagramTitle: "Your vault, not their servers.",
    fromLabel: "Typical hosted password manager",
    fromTitle: "Provider-hosted vaults",
    fromCopy: "Encrypted vault data on shared infrastructure",
    transition: "Choose where your vault lives",
    toLabel: "Uncloud",
    toTitle: "Your own encrypted vault",
    toCopy: "Hosted on your Mac",
    toIcon: "lock",
    caption: "Encrypted on your devices. Stored on hardware you control."
  }
};
// The Calendar page leads with booking. Its product view is an actual capture with sample content, as the homepage's are.
const BOOKING_HERO = {
  heading: "Without another subscription.",
  copy: PAGES.calendar.lede
};
const CALENDAR_VIEW = '<figure class="pc-feature-art pc-feature-art--capture"><picture><source media="(max-width:620px)" srcset="./screens/calendar-mobile.webp" width="320" height="600" /><img src="./screens/calendar-desktop.webp" width="1060" height="600" alt="Uncloud Calendar: a week with work, family, kids and personal calendars together" loading="lazy" /></picture></figure>';
// A real three-person call, with the homepage's photographs as its cameras.
const CALLS_VIEW = '<figure class="pc-feature-art pc-feature-art--capture"><picture><source media="(max-width:620px)" srcset="./screens/calls-mobile.webp" width="320" height="600" /><img src="./screens/calls-desktop.webp" width="1060" height="600" alt="An Uncloud video call between three homes, with buttons to mute, stop video and share a screen" /></picture></figure>';
const PRIVACY_ICONS = {
  cloud:'<path d="M6.5 19a5 5 0 1 1 1-9.9A6.2 6.2 0 0 1 19.2 9a5 5 0 0 1-.7 10z"/>',
  mac:'<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M8 21h8m-4-4v4"/>',
  lock:'<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 5v2"/>',
  archive:'<rect x="4" y="4" width="16" height="4" rx="1"/><path d="M5 8v12h14V8M9 12h6"/>',
  arrow:'<path d="M12 4v15m-5-5 5 5 5-5"/>',
  shield:'<path d="m12 3 8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6l8-3Z"/><path d="m8.5 12 2.5 2.5 4.5-5"/>'
};
function privacyIcon(name) {
  return '<svg viewBox="0 0 24 24" width="26" height="26" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">'+PRIVACY_ICONS[name]+'</svg>';
}
function privacyGraphic(slug) {
  const p=PRIVACY_HERO[slug];
  return `<figure class="privacy-hero-art" aria-labelledby="privacy-graphic-heading">
    <div class="privacy-graphic-title"><h2 id="privacy-graphic-heading">${esc(p.diagramTitle)}</h2></div>
    <div class="privacy-graphic-provider">
      <span class="privacy-graphic-icon">${privacyIcon("cloud")}</span>
      <div><span class="privacy-graphic-label">${esc(p.fromLabel)}</span><strong>${esc(p.fromTitle)}</strong><p>${esc(p.fromCopy)}</p></div>
    </div>
    <div class="privacy-graphic-flow">${privacyIcon("arrow")}<span>${esc(p.transition)}</span></div>
    <div class="privacy-graphic-local">
      <span class="privacy-graphic-icon">${privacyIcon("mac")}</span>
      <div><span class="privacy-graphic-label">${esc(p.toLabel)}</span><strong>${esc(p.toTitle)}</strong><p>${esc(p.toCopy)}</p></div>
      <span class="privacy-graphic-end-icon">${privacyIcon(p.toIcon)}</span>
    </div>
    <figcaption>${privacyIcon("shield")}<span>${esc(p.caption)}</span></figcaption>
  </figure>`;
}

export function renderFeature(slug) {
  const p = PAGES[slug], url = ORIGIN+"/"+slug;
  const ld = {"@context":"https://schema.org","@graph":[{"@type":"WebPage","@id":url+"#webpage",url,name:p.title,description:p.description,inLanguage:"en",isPartOf:{"@id":ORIGIN+"/#website"}},{"@type":"BreadcrumbList","itemListElement":[{"@type":"ListItem",position:1,name:"Uncloud",item:ORIGIN+"/"},{"@type":"ListItem",position:2,name:p.label,item:url}]},{"@type":"FAQPage",mainEntity:p.faq.map(([q,a])=>({"@type":"Question",name:q,acceptedAnswer:{"@type":"Answer",text:a}}))}]};
  const privacy = PRIVACY_HERO[slug];
  const productImage = p.image ? '<figure class="pc-feature-art"><picture><source media="(max-width:620px)" srcset="./screens/tour-'+p.image+'-phone.webp" width="320" height="600" /><img src="./screens/tour-'+p.image+'.webp" width="1060" height="600" alt="'+esc(p.art)+'" /></picture><figcaption>Product view; some screens are illustrative.</figcaption></figure>' : "";
  const booking = slug === "calendar";
  const message = booking ? BOOKING_HERO : privacy;
  const detailImage = booking ? CALENDAR_VIEW : privacy ? productImage : "";
  const image = slug === "backup" ? backupDiagram() : booking ? bookingPicture(bookingLink()) : slug === "video-calls" ? CALLS_VIEW : privacy ? privacyGraphic(slug) : productImage;
  const macGuide = slug === "mac-personal-cloud";
  const cardMarkup = ([title,body,dest])=>'<article class="pc-card"><h3>'+((slug==="personal-cloud"||macGuide)&&dest?'<a class="feature-title-link" href="/'+esc(dest)+'">'+esc(title)+'</a>':esc(title))+'</h3><p>'+esc(body)+'</p></article>';
  const cards = (SCAN_HIGHLIGHTS[slug] || p.cards).map(cardMarkup).join("\n");
  const fullCards = SCAN_HIGHLIGHTS[slug] ? p.cards.map(cardMarkup).join("\n") : "";
  const faq = p.faq.map(([q,a])=>'<details><summary>'+esc(q)+'</summary><p>'+linkEmail(esc(a))+'</p></details>').join("\n");
  const detailLink = DETAIL_LINKS[slug];
  const otherServices = slug==="compare" ? p.links.filter(([dest])=>dest.endsWith("-alternative")).map(([dest,label])=>'<li><a href="/'+esc(dest)+'">'+esc(label)+'</a></li>').join("\n") : "";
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
<meta property="og:image:alt" content="Uncloud: Bring your digital life home. $99 once for your household." />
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
    <script type="module" src="./navigation.js"></script>
</head>
<body class="pc-feature-page">
<a class="skip-link" href="#main">Skip to content</a>
<div class="page">
<header class="site-header">
<a class="wordmark" href="/" aria-label="Uncloud home"><img src="./uncloud.png" width="32" height="32" alt="" />Uncloud</a>
${headerActions(slug)}
</header>
<main id="main">
<section class="pc-feature-hero scan-feature-hero${image?"":" scan-feature-hero--text"}${message?" scan-feature-hero--privacy":""}" aria-labelledby="hero-heading">
<div><p class="pc-kicker">${slug==="backup"?"Uncloud Backup · Powered by IDrive e2":"Uncloud · "+esc(p.label)}</p><h1 id="hero-heading">${esc(p.headline)}</h1>${message?'<div class="privacy-hero-message"><h2>'+esc(message.heading)+'</h2><p>'+esc(message.copy)+'</p></div>':'<p class="pc-lede">'+esc(p.lede)+'</p>'}${slug==="backup"?'<div class="hero-actions"><a class="backup-primary-button" href="#recovery">See how recovery works</a></div><p class="pc-small scan-feature-price">Optional offsite backup, managed through Uncloud.</p>':'<div class="hero-actions">'+buy("hero")+'<p class="pc-small scan-feature-price">$99 once for your household · macOS 12 or later</p></div>'}</div>
${image}
</section>
${slug==="compare"?renderComparisonOverview(true):`<section class="pc-section scan-feature-highlights" aria-labelledby="features-heading">
${macGuide?`<div class="pc-heading">
  <h2 id="features-heading">How to use a Mac mini as a home server</h2>
  <p><a href="/#founder-heading">Uncloud founder Ethan Teng</a> built Uncloud around a 2014 Mac mini and moved his family’s data onto it. The <a href="https://support.apple.com/en-us/102852">Late 2014 Mac mini supports macOS Monterey</a>, which meets the app’s minimum requirement.</p>
</div>`:`<h2 id="features-heading">${slug==="backup"?"One backup. Your whole household.":slug==="about"?"Why I built it.":"What you can do"}</h2>`}
<div class="pc-grid${slug==="personal-cloud"?" pc-grid--closing":""}">${cards}</div>
</section>`}
${slug==="backup"?recoverySteps():""}
<section class="scan-feature-more" aria-labelledby="details-heading">
  <h2 id="details-heading" class="sr-only">More details</h2>
  <details class="scan-disclosure">
    <summary><span><strong>${slug==="compare"?"Compare other services":"More about "+esc(slug==="about"?"Uncloud":p.label[0].toLowerCase()+p.label.slice(1))}</strong><small>${slug==="compare"?"Dropbox, iCloud, Google Drive and more":"Features, setup and details"}</small></span><span class="scan-disclosure-arrow" aria-hidden="true">+</span></summary>
    <div class="scan-disclosure-body">
${macGuide?"":`      ${detailImage?detailImage+"\n      ":""}${fullCards?`<div class="pc-grid">${fullCards}</div>`:""}\n`}      ${slug==="backup"?backupHistory():""}
      <div class="scan-detail-copy"><h3>${esc(p.detailTitle)}</h3><p>${esc(p.detail)}</p>${PRIVACY_CONTEXT[slug] || ""}${detailLink?'<p><a class="quiet-link" href="/'+esc(detailLink[0])+'">'+esc(detailLink[1])+' <span aria-hidden="true">→</span></a></p>':""}${otherServices?'<ul class="scan-service-links">'+otherServices+'</ul>':""}</div>
    </div>
  </details>
</section>
<section class="pc-section scan-faq" aria-labelledby="questions-heading"><div class="pc-faq"><div class="pc-heading"><h2 id="questions-heading">Common questions</h2></div>${faq}</div></section>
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
