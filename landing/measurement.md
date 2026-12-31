# Uncloud demand-test measurement

Configured September 20, 2026. The public page is https://www.uncloud.life/.

## Stripe purchases

As of December 14, 2026, checkout can attach the active Uncloud GA4 client and session IDs to the Stripe Checkout Session. The signed [Stripe webhook](../api/stripe-webhook.js) reports a `purchase` only for a paid, live Uncloud Checkout Session that carries those IDs. It uses Stripe's payment timestamp, purchase value after discounts before tax, currency and a stable hashed order ID that GA4 uses to deduplicate retries. Test checkouts, unpaid orders, full-discount codes and sessions without Analytics IDs are absent from GA4. Stripe remains the source of truth for sales and refunds.

The Uncloud website stream's Measurement Protocol secret is stored as `GA4_PURCHASE_API_SECRET` in Vercel Production. To reconcile Ads, compare its Uncloud purchase action with paid Stripe orders whose `utm_campaign` is `uncloud_mac_v2`. The receipt page remains a page view and buy clicks remain diagnostic. The webhook keeps order email delivery independent of Analytics and logs a failed Measurement Protocol delivery after a bounded retry.

## Buy clicks

Since November 25, 2026 each call to action is a “Buy now” link to `/buy` (labelled “Buy now – $79” at first, then just “Buy now”), which starts a Stripe Checkout (see [README.md](README.md#checkout)). `main.js` pushes `cta_click` the first time any buy button on the page is clicked, once per page view. GA4's enhanced measurement does not record an outbound `click` for this on-site link, and the button's placement (`buy-hero`, `buy-pricing`, `buy-close`) is unavailable. Buyers land on `/thanks` afterwards, but page views there can include reloads and direct visits.

From October 12 to November 25, 2026 the button was “Reserve your spot – $5”, an outbound link to a $5 reservation on Buy Me a Coffee: `cta_click` was then the first reserve click, and the outbound `click` carried `reserve-hero`, `reserve-pricing` or `reserve-close` as `link_id`. From September 25 to October 12, 2026 the form was a LaunchList widget whose head code posted signup events to the page: `cta_click` was then the first submit attempt and `generate_lead` a sent address. Compare across those dates with care.

## Accounts and implementation

- GA4 account: Ethan Teng Consulting LLC, `380265295`.
- GA4 property: **Uncloud**, `555082273`. The original creation-wizard URL contained `519498279` (Ask Linc), but the completed new property is `555082273`.
- Web stream: Website, `15815125310`; measurement ID `G-233MB44VRQ`.
- GTM account `6333208997`; web container **www.uncloud.life**, `264734123`, public ID `GTM-KS2XST5Z`.
- Google Ads: Ethan Teng Consulting LLC, `772-829-3480`.
- Ads conversion: **Uncloud - Waitlist signup (GA4)**, ID `7783822035`; GA4 source `generate_lead`, Primary, count One, no value, 30-day click-through window, 3-day engaged-view window, data-driven attribution (Google paid channels).
- Ads auto-tagging enabled through the GA4 link. The Submit lead form goal remains outside account defaults and is used by **0 of the 5 existing campaigns**.
- GTM published version **2**, **Uncloud demand measurement v1**.
- Vercel: `ethan-teng-consulting-llc/homebase`.

The landing HTML loads GTM only on `uncloud.life` and `www.uncloud.life`. There is one Google tag, firing on Initialization – All Pages, and one GA4 Event tag with event name `{{Event}}`, restricted to `^(cta_click|generate_lead)$`. No second direct GA4 configuration or native Ads conversion tag is installed.

## Funnel

| Event/metric | Meaning | Conversion role |
| --- | --- | --- |
| `page_view` / sessions | Arrival, with Google Ads auto-tagging and campaign attribution | Diagnostic |
| GA4 engaged sessions / `user_engagement` | Standard GA4 engagement; use engagement rate and average engagement time | Diagnostic |
| `cta_click` | First click on a “Buy now” button on that page (October 12 – November 25, 2026: a “Reserve your spot – $5” button; until October 12, 2026: first submit attempt in the LaunchList form) | Diagnostic only |
| `generate_lead` | The homepage's email signup went through (until October 12, 2026: the address passed LaunchList's checks and the widget sent it; nothing in between) | Primary business outcome |

`generate_lead` is a GA4 key event, counted once per session, with no default monetary value. This is an email signup, not a paid customer, verified email, or activated user.

GA4 enhanced measurement keeps page views, scrolls and outbound clicks. Automatic form interactions, site search, videos and downloads are off. Automatic form submission would only measure an attempt, so it is not used as a conversion.

The event tag includes `landing_version=cloud-subscriptions-v1`, registered as the event-scoped **Landing version** custom dimension. When materially changing the page message, update this value in GTM and publish together with the new copy. The rotating service names are one creative treatment, not a randomized experiment.

## Counting and data boundaries

- `cta_click` means a visitor clicked through to checkout, not that they paid.
- The homepage and each acquisition page have three buy buttons (hero, pricing card, close), the homepage two more in the thanks after an email signup, and the FAQ and storage pages one each. `cta_click` doesn't say which was used.
- Since December 10, 2026, `main.js` adds the `utm_*` parameters and any `?ref=` code a visitor arrived with (remembered for the visit) to the page's `/buy` links, and `/buy` copies them onto the Stripe Checkout Session's and PaymentIntent's metadata, so a sale in Stripe can be tied to its campaign. Click IDs (`gclid` and the like) aren't copied; GA4 stays the authority on paid clicks.
- Since the same date, `/buy` makes no Checkout Session for link previews, prefetches, crawlers or scripts (judged by `Sec-Purpose`/`Purpose` and the user agent). They get a page with a “Continue to checkout” button that POSTs to `/buy`. Before then every such fetch made a session, so Stripe's count of unpaid sessions from November 25 to December 10 overstates people who reached checkout. Each real session now logs “Checkout session started” to Vercel's runtime logs.
- Email addresses, payment details and user IDs never reach the data layer or event parameters.
- GA4 email redaction remains enabled. Avoid personal data in campaign parameters or URLs.
- Google signals and advertising personalization signals are disabled by the page; personalized advertising is disabled on the GA4–Ads link. No enhanced conversions or remarketing audience was configured.
- Analytics cookies/tag collection follow the existing site behavior; no consent manager is implemented by this change. Evaluate the consent experience before expanding the geographic scope of paid traffic.

## Testing messaging

Use the Google Ads link and auto-tagging for Google Ads attribution; preserve `gclid`, `gbraid`, and `wbraid` through redirects. Use final URL `https://www.uncloud.life/` to avoid an unnecessary redirect.

For the first experiment, compare message-focused ad groups while keeping audience, geography, bids and landing page consistent. Use a readable campaign name such as `uncloud_demand_v1`. Optional final-URL suffix:

```
utm_source=google&utm_medium=cpc&utm_campaign=uncloud_demand_v1&utm_content={creative}&utm_term={keyword}
```

Use Google Ads campaign/ad/ad-group dimensions for click-to-lead performance. In GA4 Traffic acquisition, compare sessions, engagement rate, CTA users and generate_lead key-event rate by session campaign. Explore a funnel of page_view → cta_click, broken down by campaign, and set it against sales in Stripe. Use Landing version when comparing the custom CTA/lead events (that parameter is not attached to automatic page views). Evaluate cost per confirmed waitlist request alongside downstream lead quality; CTA rate alone does not validate demand.

Choose the Uncloud conversion explicitly for future Uncloud campaigns. Existing Ask Linc campaigns must retain their current conversion goals. No campaigns, budgets or ads are created by this measurement setup.

## Verification

- Landing production build succeeded.
- Repository checks passed: 15 signup API tests, 7 landing funnel tests, 45 backend tests, frontend build/typecheck.
- Production deployment `dpl_2estvkzVN929EXpsCpfGRezvx6qf` reached READY and was aliased to `https://www.uncloud.life/`; implementation commit `67137c5`.
- GTM version 2 is live. Tag Assistant detected `GTM-KS2XST5Z` and `G-233MB44VRQ`, with one Google base tag firing per instrumented page.
- Clicking the CTA with an empty email displayed the validation message, emitted `cta_click`, and emitted no `generate_lead`.
- With the user's explicit approval, submitted **measurement-test@example.com** once. The page displayed “You’re on the list. We’ll be in touch.” This created one test notification in the configured signup inbox; disregard that address when evaluating demand.
- Tag Assistant showed the event tag succeeded for `generate_lead`. The hit went to `https://analytics.google.com/g/collect` with `tid=G-233MB44VRQ`, `en=generate_lead`, `_c=1`, `_dbg=1`, `ep.landing_version=cloud-subscriptions-v1`, `seg=1`, and 8037ms of engagement time. The full displayed payload contained no email/form contents.
- GA4 DebugView received `cta_click` once at 10:58:22 PM Pacific and `generate_lead` once at 10:58:30 PM Pacific, alongside page views and scroll events. The two earlier page views came from Tag Assistant's connection/reload cycle, not duplicate base tags.
- Navigating away after the signup also delivered `user_engagement`, visible in Tag Assistant and GA4 DebugView at 11:00:07 PM Pacific.
- QA traffic was labeled `utm_source=measurement_test`, `utm_medium=qa`, `utm_campaign=measurement_validation`. Exclude it from experiment reporting. No real ad was clicked, so this proves live collection and GA4 receipt, not paid-click attribution or a billable Ads conversion.
- Google Ads saved the conversion with the settings above. Its initial “No recent conversions” status is expected: the test was not an ad-attributed visitor. Imported conversions can take up to 24 hours to appear after a genuine eligible ad interaction.
- A HEAD-only redirect check confirmed that `gclid`, `gbraid`, `wbraid`, and UTM parameters survive the apex-to-www 308 redirect; synthetic markers were never loaded into a browser or sent as analytics events.
- Post-deploy Vercel error-log query returned no error logs for this deployment.

For future debugging, open the page with `?measurement_debug=1&utm_source=measurement_test&utm_medium=qa&utm_campaign=measurement_validation`. This enables GA4 DebugView and labels the session. Do not invent a GCLID or click paid ads just to test. A test signup sends a notification and must be coordinated with the inbox owner. Standard GA4 reports and imported Ads conversions can lag; realtime/DebugView are the immediate verification surfaces.

## Links

- [GA4 Uncloud](https://analytics.google.com/analytics/web/#/a380265295p555082273/reports/intelligenthome)
- [GTM published version 2](https://tagmanager.google.com/#/versions/accounts/6333208997/containers/264734123/versions/2)
- [Google Ads conversion](https://ads.google.com/aw/conversions/detail?ocid=7934362476&ctId=7783822035)
- [Production deployment](https://vercel.com/ethan-teng-consulting-llc/homebase/2estvkzVN929EXpsCpfGRezvx6qf)
- [Google: import GA4 key events into Ads](https://support.google.com/google-ads/answer/2375435?hl=en)
- [Google: data-layer event configuration](https://developers.google.com/tag-platform/tag-manager/datalayer)

## GitHub link clicks (September 23, 2026)

Since November 25, 2026 the GitHub link is in the footer only; the header's was removed. The header column below describes data from before then.

GitHub clicks reuse GA4 enhanced measurement's existing **`click`** event. The
live Website stream has Outbound clicks enabled, and published GTM version 2
contains one Google tag plus the CTA/lead event tag. There is no separate
outbound-click tag. Do not add a `github_link_click` emitter or another GTM
link-click event tag: that would record the same interaction twice.

The header and footer anchors now have stable IDs. GA4 collects them as its
built-in `link_id` parameter, so placement is available without another event,
custom JavaScript handler, or custom dimension:

| Parameter | Header | Footer |
| --- | --- | --- |
| `event_name` | `click` | `click` |
| `link_id` | `github-header` | `github-footer` |
| `link_url` | `https://github.com/ethanteng/homebase` | Same |
| `link_domain` | `github.com` | Same |
| `outbound` | `true` | Same |
| `link_classes` | `github-link` | Same |

The Google tag handles the click before the anchor's normal same-tab navigation.
There is no additional navigation delay, redirect, `target`, style, accessible
label, or click handler introduced by this change. As with the site's other
analytics, collection depends on the Google tag loading successfully; local and
preview hosts intentionally do not load GTM. GitHub clicks remain diagnostic
engagement, not waitlist conversions or Google Ads conversion actions.

### Validate

1. In [Uncloud GTM](https://tagmanager.google.com/#/container/accounts/6333208997/containers/264734123/workspaces/3),
   choose **Preview** and connect to
   `https://www.uncloud.life/?measurement_debug=1&utm_source=measurement_test&utm_medium=qa&utm_campaign=github_tracking_validation`.
   Keep Tag Assistant open and wait for the Google tag to load.
2. Activate the header GitHub icon. Confirm the same tab reaches the repository.
   In Tag Assistant, select the **G-233MB44VRQ** tag, then **Hits Sent** and the
   `click` hit. Expect one `click` with the header parameters above. The GTM
   timeline shows `Link Click`; the CTA/lead event tag should not fire.
3. Return to the site and repeat with the footer icon, then with keyboard focus
   and Enter. Expect one `click` for each activation, with the corresponding ID.
   A page load or hover alone should not produce a `click` event.
4. In [Uncloud GA4 DebugView](https://analytics.google.com/analytics/web/#/a380265295p555082273/admin/debugview/overview),
   select the test browser, open `click`, and check `link_url`, `link_id`, and
   `outbound`. GTM Preview supplies the debug signal. Realtime is also useful;
   standard reports can take 24–48 hours to populate.
5. For ongoing reporting, use an Exploration with **Event count** and **Total
   users**, dimensions **Event name**, **Link URL**, and **Link ID**. Filter Event
   name to `click` and Link URL to `https://github.com/ethanteng/homebase`, and use
   Link ID for header/footer placement. No new custom dimension is required.

Before this change, a live Tag Assistant test confirmed one automatic `click`
hit to `G-233MB44VRQ`, with the correct GitHub URL and `outbound=true`, but an
empty `link_id`. The landing build and all eight existing landing tests passed
after adding the IDs. No GTM or GA4 configuration changes are required.

References: [GA4 enhanced measurement parameters](https://support.google.com/analytics/answer/9216061?hl=en),
[built-in Link ID dimension](https://developers.google.com/analytics/devguides/reporting/data/v1/api-schema).

## Social profile link clicks

The footer's Instagram, X and YouTube icons sit to the left of the GitHub icon and
are measured the same way as GitHub: GA4's automatic outbound **`click`**, with no
new tag or emitter. Validate and report them as above, filtering Link URL to the
profile instead.

| Network | `link_id` | `link_url` | `link_classes` |
| --- | --- | --- | --- |
| Instagram | `instagram-footer` | `https://www.instagram.com/uncloudlife/` | `instagram-link` |
| X | `x-footer` | `https://x.com/uncloudlife` | `x-link` |
| YouTube | `youtube-footer` | `https://www.youtube.com/@Uncloud-life` | `youtube-link` |

Since November 25, 2026 the header carries no icons, and GitHub is in the footer only, so `github-header` appears only in data from before then. YouTube (from September 26, 2026), X and
Instagram (October 5, 2026) were also in the header until October 5, 2026, so
`youtube-header`, `x-header` and `instagram-header` appear only in data from
before then.

## Peerlist badge clicks

The homepage's Peerlist badge, in the footer beside the social links, is measured
the same way: GA4's automatic outbound **`click`**, with no new tag or emitter. It opens
Peerlist in a new tab.

| `link_id` | `link_url` | `link_domain` |
| --- | --- | --- |
| `peerlist-badge` | `https://peerlist.io/ethanteng/project/uncloud` | `peerlist.io` |

## Storage page clicks

The goal of `/hardware` is to learn whether Uncloud drives storage purchases, and at what capacity. Two sources answer it:

- **Arrivals (GA4).** The header's “Add storage” and the footer's “Buy more storage” are links within the site, so enhanced measurement records them as `/hardware` page views, not `click` events. Use **Page referrer** on those page views to see which page sent the visitor.
- **Clicks (GA4).** Like the GitHub links, clicks to OWC reuse GA4 enhanced measurement's outbound **`click`** event; there is no custom event or GTM tag, and none should be added (it would count each click twice). Build an Exploration with **Event count** and **Total users** by **Link URL**, filtered to Event name `click` on `/hardware`, and divide by `/hardware` page views for the click-through rate. The drive and size are in the link as `subId1=<drive>-<size>tb`.
- **Sales (Impact).** Links through Uncloud's Impact tracking link carry the same `<drive>-<size>tb` as Sub ID 1. Impact's performance reports, grouped by Sub ID 1, show clicks, sales and commission per drive and size, which is the purchase rate and median capacity to show a partner. OWC's contract pays 3% of the order and credits the last click within 45 days, so a sale can land weeks after the click.

## Teaser video link

Since September 28, 2026, the link under the teaser video reads “Watch in a new tab” (it was “Watch on YouTube”) and opens `/video`, which redirects to the current video on YouTube or to the self-hosted file (see [README.md](README.md#changing-the-video-without-a-deploy)). The link is on the site's own domain now, so GA4 no longer records it as an outbound `click`. Video engagement measurement is off, and it only ever covered YouTube embeds, so plays in either player are not measured.

## Personal-cloud redesign

The redesigned site keeps the existing production-only GTM snippet, `data-buy` CTA tracking and social link IDs. Before publishing, update the GTM event parameter `landing_version` from `cloud-subscriptions-v1` to `personal-cloud-v2` and publish it alongside the new site. The subscription picker is local-only and does not transmit selected plans or amounts.
