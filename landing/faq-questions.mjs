// The /faq questions and answers.
// Edit them here, then run `node landing/faq-questions.mjs` to rewrite the question list and its
// FAQPage structured data in landing/faq.html, and commit both. landing/faq.test.cjs fails when
// they are out of step.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

// Each answer is a list of paragraphs.
export const QUESTIONS = [
  {
    q: "Does Uncloud work on Windows?",
    a: [
      "Not yet. Uncloud runs on a Mac with macOS 12 or later. Windows is coming soon.",
      "The Mac is the computer that keeps your household’s files. Once it’s set up, everyone can open their files from any web browser, at home or away, including on a Windows PC, an iPhone or an Android phone. A Windows computer can also keep a folder in sync with it today, using the free Syncthing app. The help guide shows how.",
      "To hear when Windows support is ready, email hello@uncloud.life.",
    ],
  },
  {
    q: "What happens when my computer is off or asleep and I need a file from my phone?",
    a: [
      "Uncloud serves your files from your host computer, so to reach them at any time, keep the host on and awake. It doesn’t need to be a powerful machine. An old laptop that stays plugged in, or a desktop you already leave on, is fine.",
      "Keep the Mac awake. Uncloud restarts automatically, but with FileVault enabled someone must unlock the Mac after a restart.",
      "If your laptop keeps a folder in sync with Uncloud, those files are on your laptop too, so you can open them while the host is off. Changes sync when it’s back on.",
      "Passwords still fill in while the host is asleep or off, because the password apps keep a copy of your vault. New and changed passwords save once it’s back on.",
    ],
  },
  {
    q: "What happens when my internet provider gives me a new IP address?",
    a: [
      "Nothing changes for you. Uncloud uses Tailscale for its secure connection, and Tailscale finds your host again whenever your IP address changes.",
      "Your Uncloud address stays the same, so everyone in your household keeps using the same link at home and away. You don’t need a domain name, router settings or open ports.",
    ],
  },
  {
    q: "If my computer’s disk dies, are my files gone?",
    a: [
      "Only if you have no backup. Uncloud keeps one copy of your files, on your host computer. On a Mac, turn on Time Machine with a second drive and make sure it includes your Uncloud folder.",
      "Uncloud also offers an optional offsite backup add-on with IDrive. It backs up everyone’s files every night, encrypted on your Mac first, and keeps a copy from each of the last 7 days, 4 weeks and 12 months. If the Mac is lost, you can set up a new one from your recovery kit.",
      "Laptops that keep a folder in sync have their own copy too, but syncing isn’t a backup: a file deleted on one computer is deleted on the others.",
    ],
  },
  {
    q: "Does Uncloud replace a notes app like Evernote or Notion?",
    a: [
      "Partly. Uncloud keeps your Evernote notes and Notion pages, and you can read, change and share them in Uncloud, but you can’t make new ones there yet.",
      "Export your notebooks from the Evernote app and add them to Uncloud. Each note becomes a page that opens in Uncloud and in any web browser, and the exported files are kept in case you want to import them into another notes app.",
      "The same goes for Notion. Export your pages, or your whole workspace, and add the zip file. Your pages keep their folders, and the links between them still work.",
      "In Uncloud you can change the text, headings, lists and checklists of a note or page. Colours, columns and Notion’s toggles aren’t kept once you save one, and you can’t add pictures yet.",
      "To get comments or changes from someone else, share a note with a Commenter or Editor link. They don’t need an account.",
      "Ideas for how notes should work? Email hello@uncloud.life.",
    ],
  },
  {
    q: "Can Uncloud free up space in my email account?",
    a: [
      "Yes. Uncloud keeps a copy of your emails at home, and once they’re safely copied and backed up, it can remove them from your email provider to free up the space there.",
      "It’s off until you turn it on, for each account. You choose when emails leave: right away, after 7 or 30 days, or after a time of your own. Uncloud says how many emails that will remove before anything changes.",
      "Removed emails stay in Uncloud, where you can still read, search and answer them. Drafts stay with your provider.",
      "It needs the offsite backup add-on, so there’s always a second copy of anything removed.",
    ],
  },
  {
    q: "Can family and friends without an account join our chats?",
    a: [
      "Yes. Anyone in a channel can invite family and friends with a link. They type their name and join that channel, with no account to make.",
      "Guests see only the channels they’re invited to and the people in them, and can’t open anything else in Uncloud. An admin can remove guests, or turn invitations off for everyone.",
      "Chats are kept on your Mac, not with a chat company. Uncloud admins cannot open direct messages or private channels they aren’t in through the app. Chats are not end-to-end encrypted; a macOS administrator with disk access can deliberately read host data.",
    ],
  },
];

const ORIGIN = "https://www.uncloud.life";
const PAGE = `${ORIGIN}/faq`;

const esc = (s) => String(s).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replaceAll('"', "&quot;");
const unesc = (s) => s.replaceAll("&quot;", '"').replaceAll("&gt;", ">").replaceAll("&lt;", "<").replaceAll("&amp;", "&");
// JSON inside <script> must not be able to close the element.
const jsonLd = (data) => JSON.stringify(data, null, 2).replace(/</g, "\\u003c");
const indent = (text, n) => text.split("\n").map((line) => (line ? " ".repeat(n) + line : line)).join("\n");

// The page's own title and description name the WebPage, so they are written once, in faq.html.
function structuredData(page) {
  const name = unesc(page.match(/<title>(.*?)<\/title>/)[1]);
  const description = unesc(page.match(/<meta name="description" content="(.*?)" \/>/)[1]);
  return {
    "@context": "https://schema.org",
    "@graph": [
      { "@type": "WebPage", "@id": `${PAGE}#webpage`, url: PAGE, name, description, inLanguage: "en", isPartOf: { "@id": `${ORIGIN}/#website` }, about: { "@id": `${ORIGIN}/#software` }, breadcrumb: { "@id": `${PAGE}#breadcrumb` }, image: `${ORIGIN}/social-card.png` },
      { "@type": "BreadcrumbList", "@id": `${PAGE}#breadcrumb`, itemListElement: [
        { "@type": "ListItem", position: 1, name: "Uncloud", item: `${ORIGIN}/` },
        { "@type": "ListItem", position: 2, name: "FAQ", item: PAGE },
      ] },
      { "@type": "FAQPage", "@id": `${PAGE}#faq`, mainEntity: QUESTIONS.map((f) => ({ "@type": "Question", name: f.q, acceptedAnswer: { "@type": "Answer", text: f.a.join(" ") } })) },
      { "@type": "WebSite", "@id": `${ORIGIN}/#website`, name: "Uncloud", url: `${ORIGIN}/` },
      { "@type": "SoftwareApplication", "@id": `${ORIGIN}/#software`, name: "Uncloud Home", url: `${ORIGIN}/`, applicationCategory: "UtilitiesApplication", applicationSubCategory: "Private cloud storage", operatingSystem: ["macOS"] },
    ],
  };
}

const renderList = () => QUESTIONS.map((f) => `<details>
  <summary><h2>${esc(f.q)}</h2><span class="faq-sign" aria-hidden="true">+</span></summary>
${f.a.map((para) => `  <p>${esc(para)}</p>`).join("\n")}
</details>`).join("\n");

export const file = fileURLToPath(new URL("./faq.html", import.meta.url));
const LD = ["    <!-- ld:start (generated by faq-questions.mjs) -->\n", "    <!-- ld:end -->\n"];
const LIST = ["            <!-- questions:start (generated by faq-questions.mjs) -->\n", "            <!-- questions:end -->\n"];

function between(page, [start, end], content) {
  const a = page.indexOf(start), b = page.indexOf(end);
  if (a < 0 || b < a) throw new Error(`faq.html lacks the ${start.trim()} / ${end.trim()} markers`);
  return page.slice(0, a + start.length) + content + page.slice(b);
}

export function render(page = readFileSync(file, "utf8")) {
  const ld = `    <script type="application/ld+json">\n${indent(jsonLd(structuredData(page)), 6)}\n    </script>\n`;
  return between(between(page, LD, ld), LIST, indent(renderList(), 12) + "\n");
}

if (process.argv[1] === fileURLToPath(import.meta.url)) writeFileSync(file, render());
