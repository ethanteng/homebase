import { today } from "./calendarTime";

export interface LibraryState {
  rootPath: string | null;
  name: string | null;
  // Only an administrator is told where the host keeps everybody's folders.
  hostRoot: string | null;
  canPickFolder: boolean;
}

export interface User {
  id: string;
  username: string;
  displayName: string;
  isAdmin: boolean;
  createdAt: string;
  disabledAt: string | null;
}

export interface Session {
  setupNeeded: boolean;
  hostConfigured: boolean;
  user: User | null;
  /** Whether the person signed in has mail here: an administrator turns it on under People (docs/mail.md). */
  mail?: boolean;
  /** Whether they have Calendar: an administrator turns it on under People, as Mail is (docs/calendar.md). */
  calendar?: boolean;
  /** Whether they have Chat: on for everybody unless an administrator turns it off under People (docs/chat.md). */
  chat?: boolean;
  /** Whether chat guests can come in here, who have no account to sign in with (docs/chat.md, Coming back). */
  guests?: boolean;
  /** Whether there are calls here: off until an administrator turns them on in Settings (docs/calls.md). */
  calls?: boolean;
  /** What links to calls here start with, while there are any. */
  callsAt?: string | null;
}

export interface ManagedUser extends User {
  usedBytes: number | null;
  /** Their account in the password vault, if they have Passwords (docs/vault.md). */
  vault: PersonVault | null;
  /** Whether they have mail (docs/mail.md). */
  mail: PersonMail;
  /** Whether they have Calendar, how many accounts they've connected, and whether they have booking links (docs/calendar.md). Missing from an older host. */
  calendar?: { on: boolean; accounts: number; links?: boolean };
  /** Whether they have Chat (docs/chat.md): on unless an administrator turned it off. Missing from an older host. */
  chat?: { on: boolean };
}

/** Somebody's mail under People: off until an administrator turns it on. */
export interface PersonMail {
  on: boolean;
  /** How many mail accounts they've connected, which are kept, with what's copied, while it's off. */
  accounts: number;
}

/** Somebody's account in the password vault. */
export interface PersonVault {
  /** The address they sign in to the vault with. Nothing is ever sent to it. */
  email: string;
  /** Passwords turned off for them: the account stays, turned off, with everything in it. */
  off: boolean;
  /** Whether they've made the account yet; null while the vault isn't answering. */
  registered: boolean | null;
  /** Whether it can be signed in to now; null while the vault isn't answering. */
  enabled: boolean | null;
}

/** An organization in the vault, the household's most likely, and who in it waits to be confirmed. */
export interface VaultOrganization {
  id: string;
  name: string;
  members: number;
  waiting: { name: string; email: string }[];
}

/** Somebody with Passwords, for whoever sets up the household's organization. */
export interface VaultMember {
  name: string;
  email: string;
  registered: boolean | null;
  /** The ids of the organizations they've joined. */
  organizations: string[];
}

/** What the Passwords page shows whoever is signed in. */
export interface PasswordsPage {
  /** Whether the vault is on for this Uncloud at all. */
  on: boolean;
  running: boolean;
  detail: string | null;
  /** Where Bitwarden's apps reach it, while the tunnel carries it. */
  address: string | null;
  account: PersonVault | null;
  /** Who to ask for Passwords. */
  admins: string[];
  /** For an administrator: the household's organizations, and who to add to them. */
  household: { organizations: VaultOrganization[]; people: VaultMember[] } | null;
}

export interface HostState {
  rootPath: string | null;
  canPickFolder: boolean;
}

export interface RemoteAccessState {
  provider: string;
  // The name the tunnel is carrying right now, absent while there isn't one.
  hostname: string | null;
  url: string | null;
  status:
    | "off"
    | "opening"
    | "needs_sign_in"
    | "needs_funnel"
    | "on"
    | "reconnecting";
  detail: string | null;
  // Where somebody has to go, once, for whichever of the two yeses is being waited on: signing
  // in says this host is theirs, and allowing Funnel says the tailnet may be reached from outside.
  signInUrl: string | null;
  // Where Dropbox is told to return the browser, which the tunnel usually decides.
  publicUrl: string;
  // False when a provider was named before launch, which this panel reports rather than changes.
  canChange: boolean;
  /** When Tailscale needs this Uncloud approved again, and its address stops until it is. Missing from an older host. */
  approvedUntil?: string | null;
  /** An address of the household's own, while it opens this Uncloud. Missing from an older host. */
  ownUrl?: string | null;
}

/** An address of the household's own, such as cloud.smithfamily.com (docs/own-address.md). */
export interface OwnAddressState {
  /** False until the relay has a place for this home, and then there's nothing to show. */
  offered: boolean;
  name: string | null;
  status: "checking" | "missing" | "different" | "starting" | "on" | "unreachable" | null;
  /** Whether it has ever opened this Uncloud: one that stopped, rather than one still to come. */
  opened: boolean;
  /** What somebody bought: smithfamily.com. */
  domain: string | null;
  record: { type: string; name: string; value: string } | null;
}

export interface ClaimResult {
  moved: string[];
  skipped: { name: string; reason: string }[];
}
export interface LibraryEntry {
  name: string;
  path: string;
  isDirectory: boolean;
  size: number | null;
  modifiedAt: string;
  /// How the page can show this file without it being downloaded, or null when it can't.
  preview: PreviewKind | null;
  /// Whether whoever's signed in has made it a favorite.
  favorite?: boolean;
  /// Who here one of your own is shared with, by name.
  people?: string[] | null;
  /// Whose it is, when it's somebody else's that's shared with you, and what you can do with it.
  owner?: { id: string; name: string } | null;
  access?: ShareAccess | null;
  /// Whether it's been shared since you last looked.
  isNew?: boolean;
  /// Whether it's the very thing that's shared, rather than something in it.
  leaves?: boolean;
  /// Whether only whoever's it is can move, rename or delete it, whatever you can do with what's in it.
  stays?: boolean;
  /// For the folder that's the added drive, whether that's connected. Nothing for anything else.
  driveConnected?: boolean | null;
}
/// What a folder holds, however deep: its bytes and how many files.
export interface FolderSize {
  bytes: number;
  files: number;
}

export interface DirectoryListing {
  path: string;
  /// Whether the folder itself is a favorite.
  favorite?: boolean;
  /// Whose it is, when it's somebody else's, what you can do with it, and whether what's shared is new to you.
  owner?: { id: string; name: string } | null;
  access?: ShareAccess | null;
  isNew?: boolean;
  /// What the added drive's folder is called, when these are your own files and there is one.
  drive?: string | null;
  entries: LibraryEntry[];
  skippedCount: number;
  indexedAt: string;
}
/// What a search of a folder, and every folder under it, found: nearest first.
export interface SearchResults {
  path: string;
  entries: LibraryEntry[];
  /// False when there was more than the host sends at once, and the rest were left out.
  complete: boolean;
}

/// Something deleted from My files, which can be put back until it expires.
export interface BinEntry {
  id: string;
  name: string;
  // Where it was, which is where putting it back returns it.
  path: string;
  isDirectory: boolean;
  size: number;
  deletedAt: string;
  expiresAt: string;
}
export interface BinListing {
  entries: BinEntry[];
  bytes: number;
}

/// What can be done in My files. Making a new folder acts on no entries, only on where it goes.
export type EditAction = "copy" | "move" | "rename" | "delete" | "folder";
/// Where one copied or moved item ended up: a different name when its own was taken there.
export interface EditedEntry {
  from: string;
  to: string;
}
/// Something on its way to the other drive, which goes on by itself. It stays where it was until all of it has moved.
export interface FileMove {
  id: string;
  paths: string[];
  destination: string;
  /// What the folder it's going to is called.
  to: string;
  done: number;
  total: number;
  /// Why it stopped, once it has.
  error: string | null;
  /// Whether all of it is there now, which is said for a few minutes.
  finished?: boolean;
}
/// What of an upload is already where it's going, each file by its path in the upload. A file not
/// named in any of these is new there.
export interface UploadComparison {
  /// Already there, the same size and last changed at the same time: no need to send it.
  same: string[];
  /// Already there, but this one is different: sending it replaces that one, which goes to the bin.
  changed: string[];
  /// Already there, and changed there since this one was: sending it would undo that.
  newer: string[];
  /// Folders at the top of the upload that are already there, for the new files to join.
  folders: string[];
}

/// An upload a page began and never finished, and what of it arrived.
export interface UnfinishedUpload {
  id: string;
  /// Where it was going, or null for one begun before Uncloud kept that.
  destination: string | null;
  /// Whether it was to bring what's there up to date, which is how it's put in place.
  merge: boolean;
  /// What's at the top of it: the folder that was being added, usually.
  names: string[];
  files: number;
  bytes: number;
  lastArrived: string;
  /// When Uncloud lets go of it, if nothing more arrives.
  keptUntil: string;
  /// A file of it is arriving now, or one just did, so a page still sending it isn't offered this.
  arriving: boolean;
  /// Files sent in pieces of which only the start arrived, and how much of them: adding the same file again carries on.
  partly?: number;
  partlyBytes?: number;
}

export interface StorageReport {
  // The volume is shared by everyone on this host; the usage is the signed-in account's own.
  // With an allotment set, free and total are Uncloud's share of the volume rather than all of it.
  freeBytes: number | null;
  totalBytes: number | null;
  usedBytes: number;
  // The allotment, rather than the drive, is what is running out.
  capped?: boolean;
  // What that drive is called, and the one that was added, by the name of its folder in My files. Nothing when there's one drive.
  name?: string | null;
  drive?: { name: string; connected: boolean; freeBytes: number | null; totalBytes: number | null; usedBytes: number | null } | null;
}

/// How much of the drive Uncloud may fill. A percent is of what's free plus what Uncloud holds.
export interface Allotment {
  unit: "Bytes" | "Percent";
  amount: number;
}

export interface HostStorage {
  // Null when Uncloud may fill the whole drive.
  allotment: Allotment | null;
  driveFreeBytes: number | null;
  driveTotalBytes: number | null;
  // Everybody's files together, which is what an allotment is measured against.
  uncloudBytes: number;
  // What everybody is shown and every write is checked against.
  freeBytes: number | null;
  totalBytes: number | null;
  capped: boolean;
  // What the drive everybody's files are on is called, and the one that was added. Nothing when there's one drive.
  name?: string | null;
  added?: { name: string; path: string; connected: boolean; freeBytes: number | null; totalBytes: number | null; usedBytes: number | null } | null;
}

/// Something that could stop the host staying on for everybody, as the host Mac's own settings say.
export interface PowerFinding {
  code: string;
  title: string;
  message: string;
  // Whether Keep This Mac Awake, in the Uncloud menu on the host, puts it right.
  inMenu: boolean;
}

/** Somebody who may make an account in the password vault, or has made one. */
export interface VaultAccount {
  id: string;
  email: string;
  /** Whether they've made the account yet; until then it's only an invitation. */
  registered: boolean;
  enabled: boolean;
  lastActive: string | null;
  /** Whose it is here, by name; null for an account that's nobody's. */
  person: string | null;
  /** Nobody's because the person it was is deleted here: kept turned off. */
  formerly: boolean;
}

/** The password vault, as Settings shows it (docs/vault.md). */
export interface VaultState {
  /** Whether this build of Uncloud has the vault in it at all. */
  carried: boolean;
  on: boolean;
  running: boolean;
  detail: string | null;
  /** Where Bitwarden's apps reach it from anywhere, once the tunnel carries it. */
  address: string | null;
  /** Whether the tunnel is on to carry it: only Uncloud's own tunnel can. */
  outside: "off" | "on" | "unsupported";
  accounts: VaultAccount[] | null;
  accountsDetail: string | null;
}

export interface HostPower {
  // False wherever there's nothing to read: a host that isn't a Mac.
  checked: boolean;
  findings: PowerFinding[];
}

/// How this host stands with Uncloud Backup. Never any of its secrets.
export interface BackupAccount {
  joined: boolean;
  service: string | null;
  household: string | null;
  host: string | null;
  hostName: string | null;
  joinedAt: string | null;
  // Until the household's storage is ready, how setting it up stands.
  storage: "ready" | "setting_up" | "failing" | null;
  step: string | null;
  bucket: string | null;
  // When the household's recovery kit in use was made, or null if none has been.
  recoveryKitMadeAt: string | null;
  // A host that opened a lost one's backup doesn't add to it until it's resumed.
  paused: boolean;
  // What the household pays for, as last heard. Nothing for one that joined with an invite.
  plan?: BackupPlan | null;
  // A payment that has been started here and isn't finished.
  checkout?: BackupCheckout | null;
}

/// The plan a household pays for, as Uncloud Backup's service describes it.
export interface BackupPlan {
  tb: number;
  billed: "month" | "year";
  state: "active" | "canceling" | "past_due" | "unpaid" | "ended";
  renewsAt: string | null;
  endsAt: string | null;
  keptUntil: string | null;
  payBy: string | null;
  usedBytes: number | null;
  full: boolean | null;
}

/// A payment under way, and where to go on with it.
export interface BackupCheckout {
  url: string;
  tb: number;
  billed: "month" | "year";
  startedAt: string;
}

/// How a payment stands, and whether this very asking is what let the host in, so has a kit to ask for.
export interface BackupPayment {
  state: "open" | "processing" | "expired" | "failed" | "paid";
  justJoined: boolean;
  account: BackupAccount;
}

/// What gets a household's backup back when its host is gone. Shown once each time one is made.
export interface BackupKit {
  password: string;
  recovery: string;
  household: string;
  madeAt: string;
}

/// Joining's answer: the password the backup is encrypted with, the one time it's ever sent, in a
/// kit with the recovery token if one could be made.
export interface BackupJoined {
  password: string;
  kit: BackupKit | null;
  account: BackupAccount;
}

export type BackupOutcome = "Succeeded" | "Partial" | "Refused" | "TimedOut" | "Failed";

/// How the host's backups stand: the last run, and the last one that worked.
export interface BackupStatus {
  configured: boolean;
  running: boolean;
  lastStarted: string | null;
  lastFinished: string | null;
  lastOutcome: BackupOutcome | null;
  message: string | null;
  lastSucceeded: string | null;
  snapshot: string | null;
  filesNew: number | null;
  filesChanged: number | null;
  bytesAdded: number | null;
  totalFiles: number | null;
  totalBytes: number | null;
  lastPruned: string | null;
}

/// How the last check of the backup went: restored somewhere of its own and compared with what's
/// here. Counts only, never names.
export interface BackupCheck {
  running: boolean;
  started: string | null;
  finished: string | null;
  // Null when there was nothing to check.
  passed: boolean | null;
  message: string | null;
  snapshot: string | null;
  snapshotTime: string | null;
  filesInBackup: number | null;
  bytesInBackup: number | null;
  files: number | null;
  bytes: number | null;
  sampled: boolean;
  matched: number | null;
  changedSince: number | null;
  goneSince: number | null;
  mismatched: number | null;
  missing: number | null;
  hostKeyMatched: boolean | null;
}

/// Rebuilding this host from one of its backups, and, on a host that was, which backup it came from.
export interface BackupRebuild {
  running: boolean;
  // restarting: everything is ready, and Uncloud is starting again as the host in the backup.
  stage: "restoring" | "preparing" | "restarting" | null;
  started: string | null;
  snapshot: string | null;
  snapshotTime: string | null;
  files: number | null;
  bytes: number | null;
  filesRestored: number | null;
  bytesRestored: number | null;
  // Why the last rebuild stopped short. Nothing on the host had changed.
  message: string | null;
  rebuiltAt: string | null;
  rebuiltFrom: string | null;
}

/// The backups kept, oldest first.
export interface BackupSnapshots {
  snapshots: { id: string; time: string }[];
}

/// This Uncloud's backups, newest first, for looking in for one's own files.
export interface BackupList {
  configured: boolean;
  backups: { id: string; time: string }[];
  /**
   * What else of one's own the backups keep, which comes back only with the whole Uncloud: the
   * addresses of one's mail accounts, and the password vault, one's own or, for an administrator
   * without an account in it, the household's. Absent from a host from before it was said.
   */
  alsoKept?: { mail: string[]; passwords: "yours" | "household" | null };
}

/// One folder of one's own files, as a backup holds it.
export interface BackupFolderListing {
  snapshot: string;
  time: string;
  path: string;
  entries: {
    name: string;
    path: string;
    isDirectory: boolean;
    size: number | null;
    modifiedAt: string;
    /// Whether it's the added drive's folder, which is always there: only what's in it can be restored.
    isDrive?: boolean;
  }[];
}

/// How restoring everything in one folder from a backup went, in files: those that came back where
/// they were, those that came back beside a newer copy with a number added to the name, and those
/// already as they were, which weren't fetched; and folders that came back with no files in them.
export interface RestoredAll {
  folder: string;
  back: number;
  beside: number;
  unchanged: number;
  emptyFolders: number;
}

export interface ImportEstimate {
  fileCount: number;
  bytes: number;
  newFileCount: number;
  newBytes: number;
  freeBytes: number | null;
  fits: boolean;
}

export interface DropboxStatus {
  configured: boolean;
  connected: boolean;
  accountName: string | null;
}

/// One file or folder as the place it came from describes it. The same shape whether it came from
/// a Dropbox account or a folder on the host's own disk.
export interface SourceEntry {
  id: string;
  name: string;
  path: string;
  displayPath: string;
  isFolder: boolean;
  size: number | null;
  rev: string | null;
  modified: string | null;
  // Anything the place has to say about it that a size doesn't, such as how many notes a notebook has.
  detail?: string | null;
}

/// What a folder on this computer looks like to a person, which decides its icon.
export type PlaceKind = "folder" | "cloud" | "drive";

/// A folder on the host's computer somebody brings files in from. It is its owner's alone unless
/// they have shared it with everyone here.
export interface ImportPlace {
  id: string;
  name: string;
  // Only its owner is told where it sits on the host's disk.
  path: string | null;
  kind: PlaceKind;
  available: boolean;
  mine: boolean;
  shared: boolean;
  // Who shared it, when it isn't this account's own.
  sharedBy: string | null;
  // The folder at the top of My files its files arrive in, such as Documents.
  destination: string;
}

/// A folder on this computer worth offering, which becomes this account's own once used.
export interface SuggestedPlace {
  name: string;
  path: string;
  kind: PlaceKind;
}

/// An online account somebody can connect and bring files in from. Dropbox is the first.
export interface ImportAccount {
  id: string;
  name: string;
  configured: boolean;
  connected: boolean;
  accountName: string | null;
  // False when signing in can't finish by itself from this browser. Connecting still works: the
  // person copies a code from Dropbox instead of being handed back automatically.
  oneClickHere: boolean;
  destination: string;
}

export interface ImportSources {
  accounts: ImportAccount[];
  places: ImportPlace[];
  suggestions: SuggestedPlace[];
  // Only somebody who looks after this Uncloud can read the computer it runs on.
  canAddFolders: boolean;
  canPickFolder: boolean;
  // Whether this page is open on the computer Uncloud runs on, where "This device" already is it.
  atTheComputer?: boolean;
  // Why the folders on the computer Uncloud runs on can't be read just now — on a Mac where it runs
  // in an account of its own, because the Uncloud app isn't open there — or null when they can.
  computerUnavailable?: string | null;
  // Evernote can't be signed in to; its export files are added to this folder in My files, and the
  // notebooks made from them go beside them.
  evernote?: { folder: string };
  // iCloud and Google can't be signed in to either, but each will put everything in zips to download.
  // Those are added to a folder of their own in My files, and what's in them goes beside them.
  exports?: ExportPlace[];
}

/// Somewhere whose export zips Uncloud can bring files in from, such as iCloud.
export interface ExportPlace {
  id: string;
  // The folder in My files the zips go into, and what's in them lands in.
  folder: string;
}

/// Dropbox is always reachable by this name; a folder on this computer is named by its id.
export const DROPBOX = "dropbox";
/// Where notes from Evernote's export files are brought in from.
export const EVERNOTE = "evernote";
/// The folder those export files are kept in, and where the notebooks made from them land.
/// The same name the server uses (`EvernoteSource.FolderName`).
export const EVERNOTE_FOLDER = "Evernote";
/// What's in the zips Apple sends of somebody's iCloud, Google's Takeout zips, and Notion's exports.
export const ICLOUD = "icloud";
export const GOOGLE = "google";
export const NOTION = "notion";
/// What each export is called, and the folder in My files its zips go into and what's in them
/// lands in: the same names the server uses (`AppleExport.Folder`, `GoogleTakeout.Folder`,
/// `NotionExport.Folder`).
export const EXPORT_PLACES: Record<string, { name: string; folder: string }> = {
  [ICLOUD]: { name: "iCloud", folder: "iCloud" },
  [GOOGLE]: { name: "Google", folder: "Google" },
  [NOTION]: { name: "Notion", folder: "Notion" },
};
export interface ImportedFile {
  provider: string;
  remotePath: string;
  remoteRev: string;
  localPath: string;
  size: number;
  contentHash: string;
  importedAt: string;
}
export interface ImportedItem {
  localPath: string;
  remotePath: string;
  size: number;
}
export interface SkippedItem {
  remotePath: string;
  reason: string;
  // A file already home is an ordinary outcome, not a problem to raise.
  expected: boolean;
}
export interface ImportResult {
  imported: ImportedItem[];
  skipped: SkippedItem[];
  bytes: number;
  // Passed over because they were already here: counted rather than listed.
  alreadyHere: number;
  // Stopped at the most one import brings, with more left where these came from.
  more: boolean;
  importedCount: number;
  skippedCount: number;
}

export type ImportStage = "Measuring" | "Bringing" | "Done" | "Stopped" | "Failed";

export interface ImportJob {
  id: string;
  // Which place it is coming from, so a reload shows the right one.
  sourceId: string;
  // What was chosen: one file or folder, or several beside each other.
  remotePaths: string[];
  label: string;
  stage: ImportStage;
  totalFiles: number;
  completedFiles: number;
  bytes: number;
  currentFile: string | null;
  // The total is only the first of it, as many as one import brings, not everything chosen.
  more: boolean;
  result: ImportResult | null;
  error: string | null;
  startedAt: string;
  finishedAt: string | null;
  running: boolean;
}

export interface SyncDevice {
  deviceId: string;
  name: string;
  connected: boolean;
  address: string | null;
}
export interface SyncFolder {
  id: string;
  path: string;
  label: string;
  deviceIds: string[];
  state: string | null;
  error: string | null;
  files: number;
  bytes: number;
  // Files from your computers that can't arrive until this Uncloud has room.
  waitingForRoom?: number;
  // How far each computer has got. State, files and bytes above are this Uncloud's own copy only.
  computers?: SyncProgress[] | null;
}
/// How far one of your computers has got with a folder, as Uncloud last heard from it. `state` is
/// whether it has the folder at all: "valid", "notSharing" (not accepted there), "paused", or
/// "unknown" while it's away, when how far it had got still stands.
export interface SyncProgress {
  deviceId: string;
  state: string;
  completion: number;
  needBytes: number;
  needItems: number;
  // Deletions still to make. Syncthing counts these apart from needItems, and they take no bytes.
  needDeletes?: number;
}
export interface SyncOffer {
  folderId: string;
  label: string;
  deviceId: string;
  deviceName: string;
}
export interface PairingCode {
  code: string;
  expiresAt: string;
}
/// A computer asking to be added, as the person approving it sees it. Once they've answered, the
/// same request says what they answered, for as long as it's kept.
export interface PairingAsk {
  name: string;
  expiresAt: string;
  state: "waiting" | "added" | "declined";
}
/// Where other computers reach this Uncloud, or null while nothing outside this computer can.
export interface SyncReach {
  address: string | null;
}
export interface SyncStatus {
  available: boolean;
  detail: string | null;
  hostDeviceId: string | null;
  devices: SyncDevice[];
  folders: SyncFolder[];
  offers: SyncOffer[];
}

/// Thrown when a session has ended, so the app can ask for a sign-in rather than showing an
/// error nobody can act on.
export class SignedOutError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "SignedOutError";
  }
}

/// What Uncloud said went wrong, with the status it answered with, for the few places that act on
/// which it was: something that isn't there any more, say.
export class ProblemError extends Error {
  readonly status: number;
  readonly type?: string;
  constructor(message: string, status: number, type?: string) {
    super(message);
    this.name = "ProblemError";
    this.status = status;
    this.type = type;
  }
}

let onTheirWay = 0;

/**
 * Counts a request that changes something until the whole of its answer is here, since closing the page could stop it, or
 * lose what it brought: a recovery kit is sent once, and its first words are no use without the rest.
 */
export async function sending(request: Promise<Response>): Promise<Response> {
  onTheirWay++;
  try {
    const response = await request;
    // Cut short, it's for whoever reads it to say.
    await response.clone().arrayBuffer().catch(() => {});
    return response;
  } finally {
    onTheirWay--;
  }
}

export const isSending = () => onTheirWay > 0;

export async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const request = fetch(`/api${path}`, {
    ...init,
    // The session cookie is the credential; nothing here reads or writes it.
    credentials: "same-origin",
    headers: {
      "Content-Type": "application/json",
      "X-Homebase-Request": "1",
      ...init?.headers,
    },
  });
  const response = await ((init?.method ?? "GET") === "GET" ? request : sending(request));
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as {
      detail?: string;
      type?: string;
    } | null;
    const detail =
      problem?.detail ??
      `Something went wrong (error ${response.status}). Try again.`;
    if (response.status === 401) throw new SignedOutError(detail);
    throw new ProblemError(detail, response.status, problem?.type);
  }
  return response.json() as Promise<T>;
}

let asking: string | null = null;

/** Who this window is signed in as. */
export function askAs(id: string | null) {
  asking = id;
}

/**
 * Who a request is for, for the host to refuse it if somebody else is signed in by the time it arrives. The
 * cookie that says who's asking is the whole browser's, and another tab can change it under this one while
 * something typed here is still waiting to be saved.
 */
export const whose = (): Record<string, string> => (asking === null ? {} : { "X-Homebase-User": asking });

/** As api(), for what's somebody's own and can wait to be sent. */
export const ownApi = <T>(path: string, init?: RequestInit) => api<T>(path, { ...init, headers: { ...whose(), ...init?.headers } });

export function formatSize(size: number | null): string {
  if (size === null) return "—";
  if (size < 1024) return `${size} B`;
  const units = ["KB", "MB", "GB", "TB"];
  let value = size / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 }).format(value)} ${units[unit]}`;
}

/** Several names the way somebody would say them: "Art and Chime", "Art, Chime and 3 more". */
export function nameTogether(names: string[]): string {
  if (names.length <= 1) return names[0] ?? "";
  if (names.length <= 3) return `${names.slice(0, -1).join(", ")} and ${names.at(-1)}`;
  return `${names.slice(0, 2).join(", ")} and ${names.length - 2} more`;
}

export function downloadUrl(path: string): string {
  return `/api/files/download?${new URLSearchParams({ path })}`;
}

/** Where the page shows one of your own files from, for the kinds it can show. */
export function fileUrl(path: string): string {
  return `/api/files/file?${new URLSearchParams({ path })}`;
}

/// One thing a link shares, as its owner sees it: where it is in My files, and whether it still is.
export interface ShareItem {
  path: string;
  name: string;
  isDirectory: boolean;
  here: boolean;
}
/// What the people with a link can do: look (Viewer); look and comment (Commenter); or comment,
/// change the pages its owner could, and download (Editor).
export type ShareAccess = "view" | "comment" | "edit";
/// A link to files of yours that anyone who has it can open without an account.
export interface ShareLink {
  id: string;
  /// Null only when Uncloud can't read the address back any more; the link still works.
  url: string | null;
  access: ShareAccess;
  createdAt: string;
  items: ShareItem[];
  /// What else the page it shares links to that goes with it, come to only from there.
  linked?: ShareItem[];
}
export interface ShareList {
  /// Whether anybody away from this computer can open a link at all.
  reachable: boolean;
  links: ShareLink[];
  /// Where everything is that's shared with people here, whether or not there's a link to it as well.
  withPeople?: string[];
}

/// How a file is shown in the browser, in My files or a shared link, or null when it can only be downloaded.
export type PreviewKind = "image" | "video" | "audio" | "pdf" | "text" | "page";
/// Something in a shared link, as whoever has the link sees it: its path is inside what was shared.
export interface SharedEntry {
  name: string;
  path: string;
  isDirectory: boolean;
  size: number | null;
  modifiedAt: string;
  preview: PreviewKind | null;
}
export interface SharedLinkInfo {
  sharedBy: string;
  access: ShareAccess;
  items: SharedEntry[];
}
export interface SharedListing {
  path: string;
  entries: SharedEntry[];
  skippedCount: number;
}

/** What to ask api() for about a shared link's files, for whoever has the link. */
export function sharedPath(token: string, what: "files" | "size", path: string): string {
  return `/shared/${encodeURIComponent(token)}/${what}?${new URLSearchParams({ path })}`;
}

/** Where the page shows, downloads or zips a shared link's files from. */
export function sharedUrl(token: string, what: "file" | "download" | "zip", path: string): string {
  return `/api/shared/${encodeURIComponent(token)}/${what}?${new URLSearchParams({ path })}`;
}

/// Where a page came from: Evernote or Notion, Uncloud's own editor, an album an export made, or anywhere else.
export type PageKind = "evernote" | "notion" | "uncloud" | "album" | "other";
/// A web page as the server hands it to the app: as text, to be shown only through the page editor.
export interface PageData {
  html: string;
  kind: PageKind;
  /// Whether it can be changed: only pages Uncloud brought in or saved, and through a link only an Editor's.
  editable: boolean;
  /// Which version this is, sent back when it's saved so a newer one is never overwritten.
  etag: string;
  /// Whether somebody has made it a favorite, where that isn't said in the page: one that's another person's.
  favorite?: boolean;
  /// How large each file attached to it is, by what the page calls it, of those that are there.
  files?: { href: string; size: number }[];
  /// The actual companion folder when the page names it, including for shared aliases.
  attachmentFolder?: string | null;
  /// Whether the host preserves table column widths when pages are saved.
  supportsColumnWidths?: boolean;
}

/** A page saved from a version that has changed since. */
export class StalePageError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "StalePageError";
  }
}

async function problemIn(response: Response): Promise<string> {
  const body = (await response.json().catch(() => null)) as { detail?: string } | null;
  return body?.detail ?? `Something went wrong (error ${response.status}). Try again.`;
}

/** One of your own pages. */
export function pageUrl(path: string): string {
  return `/api/files/page?${new URLSearchParams({ path })}`;
}

/** A page in a shared link. */
export function sharedPageUrl(token: string, path: string): string {
  return `/api/shared/${encodeURIComponent(token)}/page?${new URLSearchParams({ path })}`;
}

/** A picture or file a shared page names, by the address the page gives it. */
export function sharedPageFileUrl(token: string, page: string, src: string, download = false): string {
  const query = new URLSearchParams({ page, src });
  if (download) query.set("download", "true");
  return `/api/shared/${encodeURIComponent(token)}/page-file?${query}`;
}

/** A version as it's compared: a proxy that squeezed an answer on its way marks it weak, and it's the same page. */
const version = (etag: string | null) => (etag ?? "").replace(/^W\//, "");

export async function loadPage(url: string): Promise<PageData>;
/** Looks again at a page that's open: null when it's still the version named. */
export async function loadPage(url: string, known?: string): Promise<PageData | null>;
export async function loadPage(url: string, known?: string): Promise<PageData | null> {
  // Asked for from the host each time, rather than from what the browser kept of it.
  const response = await fetch(url, {
    credentials: "same-origin",
    cache: "no-store",
    headers: { ...whose(), ...(known && { "If-None-Match": known }) },
  });
  if (response.status === 304) return null;
  if (!response.ok) {
    const detail = await problemIn(response);
    if (response.status === 401) throw new SignedOutError(detail);
    throw new ProblemError(detail, response.status);
  }
  const page = (await response.json()) as Omit<PageData, "etag">;
  return { ...page, etag: version(response.headers.get("ETag")) };
}

/**
 * One of the saves of an open editor, which sends a page as it's typed (docs/notes.md, Saving as it's
 * typed): whose it is, and which of that editor's it is, each more than the last, so one that arrives
 * late undoes nothing.
 */
export interface PageSave {
  sitting: string;
  number: number;
  signal?: AbortSignal;
}

/** What became of a page saved: the version it is now, and whether lines ticked elsewhere were ticked in it too. */
export interface SavedPage {
  etag: string;
  merged: boolean;
  supportsColumnWidths?: boolean;
}

/** Whether the editor's XHTML contains any saved column widths. */
export const hasColumnWidths = (content: string) => content.includes(' data-colwidth="');

/** Don't report a save to a host that doesn't keep the widths as having saved them. */
export function requireColumnWidths(content: string, supported?: boolean) {
  if (hasColumnWidths(content) && supported !== true)
    throw new ProblemError("This host can’t save table widths yet. Update the host to save your changes.", 409);
}

/**
 * The most that's sent so as to arrive even if the page is closed on it. Browsers hold everything sent
 * that way at once to 64 KB, and one save can be on its way as the page closes on another.
 */
const OUTLIVES_THE_PAGE = 30_000;

/** A file sent as it is, as the body of a request. */
export async function sendFile(url: string, file: File, signal?: AbortSignal): Promise<Response> {
  const response = await sending(
    fetch(url, {
      method: "POST",
      credentials: "same-origin",
      headers: { "Content-Type": "application/octet-stream", "X-Homebase-Request": "1", ...whose() },
      body: file,
      signal,
    }),
  );
  if (response.ok) return response;
  const detail = await problemIn(response);
  if (response.status === 401) throw new SignedOutError(detail);
  throw new ProblemError(detail, response.status);
}

/** A request with a page in it, which a closed tab doesn't take with it when it's short enough. */
export async function sendPage(url: string, method: "PUT" | "POST", body: object, save: PageSave, etag?: string): Promise<Response> {
  // With the day it is here, for a to-do that repeats and was ticked in the page to come back after.
  const sent = JSON.stringify({ ...body, sitting: save.sitting, number: save.number, today: today(), supportsTaskPlans: true, supportsTaskTurns: true, supportsColumnWidths: true });
  const response = await sending(
    fetch(url, {
      method,
      credentials: "same-origin",
      headers: { "Content-Type": "application/json", "X-Homebase-Request": "1", ...whose(), ...(etag && { "If-Match": etag }) },
      body: sent,
      signal: save.signal,
      keepalive: sent.length <= OUTLIVES_THE_PAGE && new TextEncoder().encode(sent).length <= OUTLIVES_THE_PAGE,
    }),
  );
  if (response.ok) return response;
  const detail = await problemIn(response);
  if (response.status === 412) throw new StalePageError(detail);
  if (response.status === 401) throw new SignedOutError(detail);
  throw new ProblemError(detail, response.status);
}

/** Saves a page over the version it was opened as, and says which version it is now. */
export function savePage(path: string, content: string, etag: string, save: PageSave): Promise<SavedPage> {
  return putPage(pageUrl(path), content, etag, save);
}

/** Saves a page in a link that lets people edit, the same way. */
export function saveSharedPage(token: string, path: string, content: string, etag: string, save: PageSave): Promise<SavedPage> {
  return putPage(sharedPageUrl(token, path), content, etag, save);
}

/**
 * A page saved beside another through a link. It's in the link too when the page is in a shared
 * folder. `inLink` is false when the page was shared on its own, or as one file in a list: the copy
 * is in the owner's folder only, and the link doesn't reach it.
 */
export interface SharedPageCopy {
  name: string;
  inLink: boolean;
}

export async function saveSharedPageCopy(token: string, path: string, content: string, sitting: string): Promise<SharedPageCopy> {
  const saved = await api<{ path: string | null; name: string; supportsColumnWidths?: boolean }>(
    `/shared/${encodeURIComponent(token)}/page/copy?${new URLSearchParams({ path })}`,
    { method: "POST", body: JSON.stringify({ content, sitting }) },
  );
  requireColumnWidths(content, saved.supportsColumnWidths);
  return { name: saved.name, inLink: saved.path != null };
}

export async function putPage(url: string, content: string, etag: string, save: PageSave): Promise<SavedPage> {
  const answer = (await (await sendPage(url, "PUT", { content }, save, etag)).json()) as SavedPage;
  return { etag: answer.etag, merged: answer.merged === true, supportsColumnWidths: answer.supportsColumnWidths === true };
}

/**
 * Saves a page as a new one beside it, leaving it as it is, and says where the new one is. Asked again by the
 * same open editor to keep the same thing, it's the same one.
 */
export async function savePageCopy(path: string, content: string, sitting: string): Promise<string> {
  const saved = await ownApi<{ path: string; supportsColumnWidths?: boolean }>(`/files/page/copy?${new URLSearchParams({ path })}`, {
    method: "POST",
    body: JSON.stringify({ content, sitting }),
  });
  requireColumnWidths(content, saved.supportsColumnWidths);
  return saved.path;
}
