// Shared marketing presentation for Uncloud's optional offsite backup, using IDrive e2 storage.
// Keep claims tied to completed backup snapshots and recovery-kit based restore.
const ICONS = {
  "mac": "<rect x=\"3\" y=\"4\" width=\"18\" height=\"13\" rx=\"2\"/><path d=\"M8 21h8m-4-4v4\"/>",
  "cloud": "<path d=\"M7 18a5 5 0 1 1 1-9.9A6 6 0 0 1 19 9a4.5 4.5 0 0 1-.5 9H7Z\"/><path d=\"M12 13v-3m-2 2 2-2 2 2\"/>",
  "lock": "<rect x=\"5\" y=\"10\" width=\"14\" height=\"11\" rx=\"2\"/><path d=\"M8 10V7a4 4 0 0 1 8 0v3m-4 4v3\"/>",
  "restore": "<path d=\"M4 11a8 8 0 1 1 2 7m-2-13v6h6\"/><path d=\"M12 8v5l3 2\"/>",
  "shield": "<path d=\"m12 3 8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6l8-3Z\"/><path d=\"m8.5 12 2.5 2.5 4.5-5\"/>",
  "key": "<circle cx=\"8\" cy=\"15\" r=\"4\"/><path d=\"m11 12 9-9m-4 4 3 3m-6-1 3 3\"/>"
};
const icon = name => '<svg viewBox="0 0 24 24" width="26" height="26" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">'+ICONS[name]+'</svg>';

export function backupCallout(headingId = "backup-reassurance-heading") {
  return `<section class="backup-reassurance" aria-labelledby="${headingId}">
  <div class="backup-reassurance-icon">${icon("shield")}</div>
  <div class="backup-reassurance-copy"><p class="backup-eyebrow">Uncloud Backup · IDrive e2</p>
    <h2 id="${headingId}">What if my Mac crashes?</h2>
    <p>With optional encrypted offsite backup through IDrive, your household’s files, notes, passwords, email and chats have a recovery copy away from home. If your Mac is lost or its drive fails, use your recovery kit to rebuild Uncloud on a replacement Mac from a successful backup.</p>
  </div>
  <a class="backup-action" href="/backup">See how recovery works <span aria-hidden="true">→</span></a>
</section>`;
}

export function backupDiagram() {
  return `<figure class="backup-diagram" aria-label="Uncloud backup and recovery flow">
  <div class="backup-diagram-brand"><img src="./uncloud.png" width="36" height="36" alt="" /><div><strong>Uncloud Backup</strong><small>Encrypted offsite storage via IDrive e2</small></div></div>
  <div class="backup-diagram-node"><span class="backup-node-icon">${icon("mac")}</span><div><strong>Your Mac at home</strong><span>Household files and application data</span></div></div>
  <div class="backup-diagram-connector"><span aria-hidden="true">↓</span> Encrypted on your Mac before upload</div>
  <div class="backup-diagram-node backup-diagram-node--cloud"><span class="backup-node-icon">${icon("cloud")}</span><div><strong>IDrive e2</strong><span>Nightly offsite backup</span></div><span class="backup-diagram-lock">${icon("lock")}</span></div>
  <div class="backup-diagram-connector"><span aria-hidden="true">↓</span> Restore using your recovery kit</div>
  <div class="backup-diagram-node"><span class="backup-node-icon">${icon("restore")}</span><div><strong>Your replacement Mac</strong><span>Rebuild Uncloud from your backup</span></div></div>
  <figcaption>Your backup password stays with your household. Uncloud manages the IDrive storage for you.</figcaption>
</figure>`;
}
export function recoverySteps() {
  return `<section class="pc-section backup-recovery" id="recovery" aria-labelledby="recovery-heading">
  <div class="pc-heading"><p class="pc-kicker">From a failed Mac to a new one</p><h2 id="recovery-heading">Get your household back up and running.</h2><p>Enable offsite backup before you need it. If your Mac fails, your recovery kit is the key to bringing your Uncloud back.</p></div>
  <ol class="backup-steps">
    <li><span class="backup-step-number">1</span><div><h3>Turn on Uncloud Backup</h3><p>Open Settings → Offsite backup. Uncloud handles your IDrive e2 storage and encrypts your data before sending it offsite. Keep your Mac online until the first backup succeeds.</p></div></li>
    <li><span class="backup-step-number">2</span><div><h3>Keep your recovery kit somewhere safe</h3><p>Download the backup password and recovery token. Store them somewhere you can access even if your Mac is lost, such as a secure password manager or a safe physical location.</p></div></li>
    <li><span class="backup-step-number">3</span><div><h3>Install Uncloud on a replacement Mac</h3><p>Choose enough storage for your household, then open Settings → Offsite backup → Use a recovery kit. Enter both parts of the kit.</p></div></li>
    <li><span class="backup-step-number">4</span><div><h3>Rebuild your personal cloud</h3><p>Choose Rebuild from the backup. Your backed-up files, household accounts, password vaults, email and chats return. Sign in again with your existing account; reconnect synced computers as needed.</p></div></li>
  </ol>
  <p class="backup-recovery-note">Recovery restores a successful backup, not changes made after it. Large libraries may take time to download. <a href="/help#offsite-backup">See the setup and recovery guide →</a></p>
</section>`;
}
export function backupHistory() {
  return `<section class="pc-section backup-history" aria-labelledby="history-heading"><div class="pc-band">
  <div class="pc-heading"><p class="pc-kicker">Versioned backups</p><h2 id="history-heading">Get back more than yesterday’s copy.</h2><p>Uncloud keeps a history of successful backup snapshots, so you can recover files from an earlier date without overwriting the files you have now.</p></div>
  <div class="backup-history-grid"><div><strong>7</strong><span>Daily snapshots</span></div><div><strong>4</strong><span>Weekly snapshots</span></div><div><strong>12</strong><span>Monthly snapshots</span></div></div>
  <p class="pc-small">Default retention policy. Available dates depend on successful backups and the age of your backup history.</p>
</div></section>`;
}
