// The email a plan bought on www.uncloud.life comes with: the code that turns the backup on.

import { mailer, send } from "./alerts.mjs";

const HELP = "https://www.uncloud.life/help#offsite-backup";

export function codeEmail(code) {
  return {
    subject: "Your Uncloud Backup code",
    text: [
      "Thanks for adding Uncloud Backup. Now turn it on:",
      "",
      "1. Open Uncloud. Go to Settings, then Backup.",
      `2. Enter your code: ${code}`,
      "3. Save your recovery kit. You need it to get everything back on a new Mac.",
      "",
      "The code works once, for your household.",
      "",
      `More about your backup: ${HELP}`,
      "",
      "Questions? Just reply to this email.",
      "",
      "Uncloud",
      "",
    ].join("\n"),
    html: `<!doctype html>
<html lang="en">
<body style="margin:0;padding:24px 12px;background:#f7fafd;color:#172033;font:16px/1.6 -apple-system,BlinkMacSystemFont,'Segoe UI',Helvetica,Arial,sans-serif">
<div style="max-width:520px;margin:0 auto;padding:32px 28px;border-radius:16px;background:#ffffff">
<h1 style="margin:0 0 12px;font-size:22px;line-height:1.25">Thanks for adding Uncloud Backup</h1>
<p style="margin:0 0 16px">Now turn it on. Open Uncloud, go to <strong>Settings</strong>, then <strong>Backup</strong>, and enter your code:</p>
<div style="margin:0 0 16px;padding:16px 18px;border-radius:10px;background:#eef4fd">
<p style="margin:0;font:600 22px/1.3 ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;letter-spacing:1px">${code}</p>
</div>
<p style="margin:0 0 16px">It works once, for your household. Then save your recovery kit: you need it to get everything back on a new Mac.</p>
<p style="margin:0">Questions? Just reply to this email, or see <a href="${HELP}" style="color:#1a66d8">more about your backup</a>.</p>
</div>
</body>
</html>
`,
    category: "backup-purchase",
  };
}

/** Sends purchases their codes, throwing when one can't be sent, so it's tried again. */
export function codeSender(env, fetchImpl = fetch) {
  return async ({ to, code }) => {
    const settings = mailer(env);
    if (!settings) throw new Error("There's nothing to send a purchase's code with: set MAILTRAP_TOKEN.");
    await send(codeEmail(code), { ...settings, to }, fetchImpl);
  };
}
