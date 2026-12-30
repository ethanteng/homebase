# Uncloud Home offer

Original offer approved September 24, 2026; marketing updated for the personal-cloud positioning in December 2026. Prices are USD.

| Item | Included |
| --- | --- |
| Price | $99 one-time |
| Household | Unlimited household members |
| Devices | Unlimited |
| Host | 1 primary host computer |
| Remote access | Included |
| Migrations | Included |
| Software updates | Included |
| Storage | As much as the host computer and connected drives can hold |
| Passwords | A password vault for each person, used with Bitwarden’s free apps |
| Email | Unified inbox and local copy for compatible accounts |
| Calendar | One schedule of the calendars each person already has, and links people can book them from |
| Chats | Household channels, direct messages and guest invitations |
| Video calls | Encrypted calls in a browser for up to 10 people, two at once, with guests by link |
| Notes | Read, edit and share imported Evernote and Notion content |
| Backup | Optional Uncloud Backup: encrypted offsite storage and recovery via IDrive e2 |

There are no monthly storage fees, capacity tiers, or per-member charges in this offer. Backup is separate and optional, with [its own prices](#uncloud-backup). The homepage emphasizes personal-cloud ownership, integration, and reusing a Mac and storage people already own, with setup in minutes. File transfers can take longer; keep the host on and online for remote access.

The website sells Uncloud Home through Stripe Checkout at $99: each “Buy now” button goes to `/buy`, and the buyer is emailed the download link for the Mac app (see [README.md](README.md#checkout)). The amount charged is the Stripe Price in `STRIPE_PRICE_ID`, not anything in this repository, so change the Price and the pages together. From October 12 to November 25, 2026 the site took $5 reservations through Buy Me a Coffee (https://buymeacoffee.com/ethanteng/e/586408) instead, promising early access at the introductory $79 price with the $5 going toward it; honor that with a single-use $25-off Stripe promotion code for each of those buyers, so they pay $74. From November 25, 2026 the early-access price ended: everyone else pays $99. Before October 12, 2026 the site collected free email signups through LaunchList, saying “Sign up today to lock in $79. No credit card needed.”

Each buy point (hero, pricing card, closing section) carries the “Buy now” button; the closing sections add a line above it: **“Pay $99 once for your files and passwords.”** on the homepage, **“Pay $99 once for your passwords and files.”** on the password manager pages, and **“Pay $99 once. No monthly storage bill.”** elsewhere. Keep the hero’s $99 price, pricing card, closing section, comparison tables, metadata, JSON-LD description and the Stripe Price aligned when changing the offer. Do not introduce storage-capacity tiers for Uncloud Home or describe the one-time purchase as a subscription.

## Uncloud Backup

Decided December 27, 2026. USD, one price for the whole household, on top of the $99 for Uncloud Home. Shown on `/backup-pricing`.

| Storage | Monthly | Annual |
| --- | ---: | ---: |
| 1 TB | $5 | $49 |
| 2 TB | $11 | $109 |
| 3 TB | $17 | $169 |
| 4 TB | $23 | $229 |
| 5 TB | $29 | $289 |

Each TB after the first adds $6 a month or $60 a year. Paying yearly saves at least two months at every size, which is what “2 months free” means. Above 5 TB, the page asks people to get in touch. There is no unlimited tier, because the storage behind it is paid for by the TB.

It’s paid for by a Stripe subscription, bought on `/backup-pricing` or in Settings → Backup ([Backup checkout](README.md#backup-checkout)). The prices are in four places that must agree: Stripe, the table on `/backup-pricing`, `BackupPlan.tsx` in the web app, and here. Before linking to the page, set up payments, and look again at the homepage’s “No subscription costs” and the Terms, which say nothing yet about renewals, canceling or refunds for backup, and say Uncloud “isn’t a backup”.

## Subscription savings picker

The homepage’s subscription picker lets visitors select the plans they could cancel. USD, U.S. consumer plans, before tax. Trials and promotions are not used.

| Subscription | Per year | How the price was read | Checked | Official source |
| --- | ---: | --- | --- | --- |
| Dropbox Family (2 TB, up to 6 people) | $239.88 | $19.99 a month, billed monthly | September 24, 2026 | [Dropbox plans](https://www.dropbox.com/buy), with **Billed monthly** selected |
| Evernote Starter | $179.88 | $14.99 a month, billed monthly | September 24, 2026 | [Official migration and pricing FAQ](https://help.evernote.com/hc/en-us/articles/46317642175763-Discontinuing-Evernote-Personal-Professional-Introducing-Starter-Advanced-FAQ), USD monthly column |
| Notion Plus (1 member) | $120.00 | $10 per member a month, as the pricing page shows by default | December 2, 2026 | [Notion pricing](https://www.notion.com/pricing) |
| 1Password Families (5 people) | $71.88 | $5.99 a month, billed yearly (the regular price, not the first-year offer) | December 2, 2026 | [1Password pricing](https://1password.com/pricing/password-manager) |
| iCloud+ (200 GB) | $35.88 | $2.99 a month | September 24, 2026 | [Apple iCloud+](https://www.apple.com/icloud/) |
| Google One Basic (100 GB) | $23.88 | $1.99 a month, U.S. monthly pricing | September 24, 2026 | [Google One plans](https://one.google.com/about/plans) |
| Microsoft 365 Basic / OneDrive (100 GB) | $23.88 | $1.99 a month, billed monthly | September 24, 2026 | [Microsoft Store](https://www.microsoft.com/en-us/microsoft-365/p/microsoft-365-basic/cfq7ttc0ktxs) |
| LastPass Families (6 people) | $48.00 | $4.00 a month, billed yearly | December 2, 2026 | [LastPass Families](https://perspectives.lastpass.com/choosing-a-password-manager-for-your-family-what-lastpass-families-includes) |

The storage rows are the monthly-billing prices times twelve, as before. Notion and 1Password are read differently, and in both cases the figure is the lower one, so the example understates rather than overstates:

- **Notion Plus.** The pricing page’s default view shows $10 per member a month and offers “Save up to 20% with yearly”, without saying which billing period the $10 is. If it’s the monthly price, $120 is twelve months of it; if it’s the yearly-billing price, monthly billing costs more. Either way $120 a year is the least a member pays.
- **1Password Families.** The page’s static text gives only the yearly-billing price, $5.99 a month. Any monthly-billing price would be higher.

No plans are selected by default. Each option displays the plan and monthly cost (or monthly equivalent). The visitor selects only subscriptions they can cancel. The annual cost in integer cents is stored on each checkbox in `index.html`, and `savings-math.mjs` calculates net savings in years 1, 3 and 5 by subtracting the $99 one-time license once. Break-even months are rounded up from the monthly equivalent. If the selected costs are below the license price, the result states the additional cost rather than claiming savings. The price sources are linked below the picker. The calculation is local and is not sent to analytics.

This compares subscription spending with the license alone, not feature equivalence. Actual savings depend on canceled plans and unchanged prices. Other household expenses are outside the estimate. Verify plan prices before paid campaigns; update the HTML, pricing record and `homepage.test.cjs` together. `savings.test.cjs` covers calculations and selection/reset behavior.

## Acquisition page comparisons

Checked September 26, 2026 by web search (the official pricing pages were not reachable from the build environment; spot-check them before paid traffic). USD, U.S. consumer plans, monthly billing. The 2 TB family-sized plans are used because the 100–200 GB options in the homepage picker may cost less than the Uncloud license over three years.

| Page | Plan | Monthly | Per year | 3 years | 5 years | 5 years minus $99 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Dropbox alternative | Dropbox Family (2 TB) | $19.99 | $239.88 | $719.64 | $1,199.40 | $1,100.40 |
| Google Drive alternative | Google One 2 TB | $9.99 | $119.88 | $359.64 | $599.40 | $500.40 |
| iCloud alternative | iCloud+ 2 TB | $9.99 | $119.88 | $359.64 | $599.40 | $500.40 |
| OneDrive alternative | Microsoft 365 Family (6 × 1 TB) | $12.99 | $155.88 | $467.64 | $779.40 | $680.40 |

The pages say "Google One · 2 TB", not "Google AI Plus": Google has relabeled its $9.99 2 TB tier under the AI Plus name, but since June 2026 "Google AI Plus" is also sold as a separate $4.99, 400 GB plan, so that label would pair the wrong plan with the price. Microsoft 365 Family is $129.99 billed yearly; the monthly-billing price is used for consistency with the other rows. Dropbox Family's yearly-billing equivalent ($16.99) must not be substituted, as above.

The same spending-not-feature-equivalence caveat applies: each page's FAQ says which bundled benefits (Gmail, Google Photos, iPhone backups, Office apps) Uncloud does not replace. When a price changes, update `monthly` and the price strings in `acquisition-pages.mjs` together; the test checks they agree.

## Notes app pages

Checked December 6, 2026. USD, U.S. consumer plans, before tax. Neither vendor’s own page could be read for its prices from the build environment: Evernote’s plans page draws its prices with scripts and its pricing FAQ refuses automated readers, and Notion’s pricing page shows $10 for Plus without saying which billing period it is. The figures below are what several independent pricing write-ups from November 2026 agree on; check both vendors’ pages in a browser before paid traffic.

Both are sold billed monthly or yearly. The pages use the yearly-billing price, the least a subscriber pays, so the savings are understated rather than overstated. `monthly` in `acquisition-pages.mjs` is the per-month equivalent of the yearly price, as on the password manager pages.

| Page | Plan | Per month, billed yearly | Billed monthly | Per year | 3 years | 5 years | 5 years minus $99 | Source |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Evernote alternative | Evernote Starter | $8.25 ($99 a year) | $14.99 | $99.00 | $297.00 | $495.00 | $396.00 | [Evernote plans](https://evernote.com/compare-plans) |
| Notion alternative | Notion Plus (1 member) | $10.00 | $12.00 | $120.00 | $360.00 | $600.00 | $501.00 | [Notion pricing](https://www.notion.com/pricing) |

The homepage’s picker lists Evernote Starter at its monthly-billing price ($179.88 a year), like the storage plans beside it; the Evernote page uses the yearly-billing price on its own. Both are true of the same plan.

Each page’s **What you can do with your notes** (or **pages**) table lists what Uncloud doesn’t do yet beside what it does, because these pages compete on keeping the notes a household already has, not on replacing a notes app. Evernote’s free plan allows 50 notes and 1 notebook on 1 device, and Notion has a free plan for individuals; the pages compare against the paid plans, which are what someone leaving would stop paying for.

## Slack and Zoom pages

Checked December 30, 2026 on each company’s own pricing page. USD, before tax. Both are sold billed monthly or yearly, and the pages use the yearly-billing price, the least a subscriber pays. `monthly` in `acquisition-pages.mjs` is the per-month equivalent.

| Page | Plan | Per month, billed yearly | Billed monthly | Per year | 3 years | 5 years | 5 years minus $99 | Source |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Slack alternative | Slack Pro (4 people) | $29.00 ($7.25 each) | $35.00 ($8.75 each) | $348.00 | $1,044.00 | $1,740.00 | $1,641.00 | [Slack pricing](https://slack.com/pricing) |
| Zoom alternative | Zoom Workplace Pro (1 host) | $14.16 | $16.99 | $169.92 | $509.76 | $849.60 | $750.60 | [Zoom pricing](https://zoom.us/pricing) |

Slack is priced for four people because Slack for one person isn’t a comparison anybody would make. Slack’s introductory half price for new teams is not used. Both have free plans, which the pages say plainly: Slack’s shows 90 days of messages, with no guests or group calls, and Zoom’s ends meetings at 40 minutes, even with two people.

Neither page says the other company trains AI on what’s said: Zoom’s terms say it doesn’t without permission, and Slack’s say the same of generative AI.

## Password manager pages

Checked December 2, 2026 on each vendor’s own pricing page. USD, U.S. consumer plans, before tax. Both are sold billed yearly; `monthly` in `acquisition-pages.mjs` is the per-month equivalent of the yearly price, so the 1-, 3- and 5-year rows still add up from it.

| Page | Plan | Per month, billed yearly | Per year | 3 years | 5 years | 5 years minus $99 | Source |
| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |
| 1Password alternative | 1Password Families (5 people) | $5.99 | $71.88 | $215.64 | $359.40 | $260.40 | [1Password pricing](https://1password.com/pricing/password-manager): “Original price” $5.99, billed yearly. The $4.49 first-year offer is not used. |
| LastPass alternative | LastPass Families (6 people) | $4.00 | $48.00 | $144.00 | $240.00 | $141.00 | [LastPass’s own blog](https://perspectives.lastpass.com/choosing-a-password-manager-for-your-family-what-lastpass-families-includes), November 2026: $4 a month billed yearly, up to 6 people. lastpass.com/pricing didn’t render its prices when checked; check it again before paid traffic. |

For reference, Bitwarden Families is $47.88 a year ($3.99 a month billed yearly, up to 6 people) on [Bitwarden’s pricing page](https://bitwarden.com/pricing/). The pages don’t compare against it: Uncloud uses Bitwarden’s apps, and someone who only wants a password manager pays Bitwarden less than $99 over two years. The pages make the case on where the vault is kept and on storing the household’s files too.

The **Where your vault is kept** table on each page says the vendor stores vaults on its servers and that only the owner can open a vault, which is what both vendors say of their own encryption. Its note is the vendor’s most relevant breach, as the vendor described it, with a source:

- 1Password, November 25, 2026: customer names and email addresses copied through an employee’s GitHub account; 1Password says vaults weren’t accessed ([TechCrunch](https://techcrunch.com/2026/11/25/1password-said-hackers-broke-into-its-internal-systems-but-customer-passwords-are-safe/)).
- LastPass, December 22, 2022: backups of customers’ encrypted vaults copied ([LastPass](https://blog.lastpass.com/posts/2022/12/notice-of-recent-security-incident)). Its June 2026 incident, contact details and support records copied through a vendor with vaults not accessed ([TechCrunch](https://techcrunch.com/2026/06/23/password-manager-maker-lastpass-says-hackers-stole-customer-support-case-data-during-klue-breach/)), is in the page’s FAQ and on the homepage.

The homepage’s **Recent breaches at password companies** lists the same three incidents with the same sources.
