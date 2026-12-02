import { useEffect, useState } from "react";
import { Check, Copy, ExternalLink, LoaderCircle } from "lucide-react";
import { api } from "./api";
import type { PasswordsPage, User, VaultMember, VaultOrganization } from "./api";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

/** Where Bitwarden's apps and extensions come from. */
export const BITWARDEN_APPS = "https://bitwarden.com/download/";

/** A page of the web vault, under the vault's address. */
function vaultPage(address: string, page: string) {
  return `${address.replace(/\/+$/, "")}/#/${page}`;
}

function people(names: string[]) {
  if (names.length <= 1) return names.join("");
  return `${names.slice(0, -1).join(", ")} or ${names[names.length - 1]}`;
}

/**
 * The password vault, for whoever's signed in (docs/vault.md, What people see): where Bitwarden's
 * apps reach it, the address they sign in with, how to get back in after forgetting a master
 * password, bringing passwords from LastPass, and for an administrator, the household's organization.
 */
export default function Passwords({ me, onOpenPeople }: { me: User; onOpenPeople?: () => void }) {
  const [page, setPage] = useState<PasswordsPage | null>(null);
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    const read = () =>
      api<PasswordsPage>("/vault", { signal: controller.signal })
        .then((answer) => {
          setPage(answer);
          setError("");
        })
        .catch((failure: unknown) => {
          if (controller.signal.aborted) return;
          setError(failure instanceof Error ? failure.message : "Couldn’t load Passwords.");
        });
    void read();
    // Somebody making their account, or joining the household's organization, happens elsewhere;
    // this is how it shows here without a reload.
    const timer = window.setInterval(() => void read(), 15000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, []);

  async function copy(address: string) {
    try {
      await navigator.clipboard.writeText(address);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard access can be refused; the address is on screen to be read either way.
    }
  }

  const heading = (
    <div className="page-heading">
      <h1>Passwords</h1>
    </div>
  );

  if (!page)
    return (
      <>
        {heading}
        {error ? (
          <p className="error-message" role="alert">
            {error}
          </p>
        ) : (
          <div className="file-loading" role="status">
            <LoaderCircle className="spin" size={22} />
            Loading…
          </div>
        )}
      </>
    );

  const account = page.account;
  const address = page.address;
  const ask = people(page.admins.filter((name) => name !== me.displayName));

  return (
    <>
      {heading}
      <div className="settings-page passwords-page">
        {!page.on ? (
          <StatusLine tone="info">Passwords are off on this Uncloud.</StatusLine>
        ) : (
          <>
            <SettingsGroup
              title="Your vault"
              note="A password manager kept on this Uncloud. You use Bitwarden’s free apps, pointed here instead of at Bitwarden."
            >
              {!account ? (
                <StatusLine tone="info">
                  You don’t have a vault yet.{" "}
                  {me.isAdmin ? (
                    <>
                      Turn Passwords on for yourself under{" "}
                      {onOpenPeople ? (
                        <button type="button" className="link-button" onClick={onOpenPeople}>
                          People
                        </button>
                      ) : (
                        "People"
                      )}
                      .
                    </>
                  ) : (
                    `Ask ${ask || "whoever looks after this Uncloud"} for one.`
                  )}
                </StatusLine>
              ) : account.off ? (
                <StatusLine tone="warn">
                  Passwords is turned off for you, and your vault is kept as it was.{" "}
                  {me.isAdmin ? "Turn it on again under People." : `Ask ${ask || "whoever looks after this Uncloud"} to turn it on again.`}
                </StatusLine>
              ) : (
                <>
                  <SettingRow
                    label="Server address"
                    value={
                      address ? (
                        <span className="mono">{address}</span>
                      ) : page.running ? (
                        "Not reachable from outside yet"
                      ) : (
                        "Starting…"
                      )
                    }
                    action={
                      address ? (
                        <button type="button" className="button secondary" onClick={() => void copy(address)}>
                          {copied ? <Check size={15} /> : <Copy size={15} />}
                          {copied ? "Copied" : "Copy"}
                        </button>
                      ) : undefined
                    }
                  >
                    {address ? (
                      <p className="field-help">
                        When Bitwarden’s app or extension asks where to sign in, choose{" "}
                        <strong>Self-hosted</strong> and enter this address as the server URL.
                      </p>
                    ) : (
                      <p className="field-help">
                        {page.detail ??
                          (me.isAdmin
                            ? "Bitwarden’s apps reach the vault over the internet. Turn on Access from anywhere in Settings."
                            : "Bitwarden’s apps reach the vault over the internet, which this Uncloud doesn’t allow yet.")}
                      </p>
                    )}
                  </SettingRow>
                  <SettingRow
                    label="Email address"
                    value={<span className="mono">{account.email}</span>}
                  >
                    {account.registered === false ? (
                      <>
                        <p className="field-help">
                          Make your account with this address in the web vault, then sign in to
                          Bitwarden’s apps with it. You choose a master password there. Nobody else ever
                          sees it, Uncloud included, and nobody can reset it for you. Nothing is ever sent
                          to this address.
                        </p>
                        {address && (
                          <div className="setting-buttons">
                            {/* The web vault and the apps don't offer to make an account on a server
                                whose sign-ups are off, as this one's are; its own page still does. */}
                            <a
                              className="button primary"
                              href={vaultPage(address, "signup")}
                              target="_blank"
                              rel="noreferrer"
                            >
                              <ExternalLink size={15} />
                              Make your account
                            </a>
                          </div>
                        )}
                      </>
                    ) : (
                      <p className="field-help">
                        What you sign in to Bitwarden with, with your master password.
                        {address && (
                          <>
                            {" "}
                            <a href={address} target="_blank" rel="noreferrer">
                              Open the web vault
                            </a>
                          </>
                        )}
                      </p>
                    )}
                  </SettingRow>
                  <SettingRow
                    label="Bitwarden’s apps"
                    action={
                      <a className="button secondary" href={BITWARDEN_APPS} target="_blank" rel="noreferrer">
                        <ExternalLink size={15} />
                        Get the apps
                      </a>
                    }
                  >
                    <p className="field-help">
                      For phones, computers and every main browser. They keep a copy of your vault, so
                      your passwords still fill in while this Uncloud is asleep.
                    </p>
                  </SettingRow>
                </>
              )}
            </SettingsGroup>

            {account && !account.off && (
              <SettingsGroup title="If you forget your master password">
                <SettingRow label="Emergency access">
                  <p className="field-help">
                    Nobody can reset a master password, so name somebody you trust who has Passwords
                    here too. In the web vault, go to <strong>Settings</strong>, then{" "}
                    <strong>Emergency access</strong>, add them, give them <strong>Takeover</strong>{" "}
                    access, and choose how long to wait. If you ever forget it, they ask for access,
                    and once the wait is over they can set a new master password for you. You can say
                    no while it waits, from any device you’re still signed in on.
                  </p>
                  {address && (
                    <div className="setting-buttons">
                      <a
                        className="button secondary"
                        href={vaultPage(address, "settings/emergency-access")}
                        target="_blank"
                        rel="noreferrer"
                      >
                        <ExternalLink size={15} />
                        Set up emergency access
                      </a>
                    </div>
                  )}
                </SettingRow>
              </SettingsGroup>
            )}

            {account && !account.off && (
              <SettingsGroup title="Import your passwords">
                <SettingRow
                  label="Where from"
                  value="Any password manager or browser"
                  action={
                    address ? (
                      <a
                        className="button secondary"
                        href={vaultPage(address, "tools/import")}
                        target="_blank"
                        rel="noreferrer"
                      >
                        <ExternalLink size={15} />
                        Import data
                      </a>
                    ) : undefined
                  }
                >
                  <p className="field-help">
                    Export your passwords from wherever they are now, then bring the file in from the web
                    vault, under <strong>Tools</strong>, then <strong>Import data</strong>. Bitwarden
                    reads the exports of most password managers and browsers. Attachments usually stay
                    behind, and shared folders arrive as ordinary folders: move what should be shared
                    into the household’s organization.
                  </p>
                </SettingRow>
                {/* A row of its own, as warnings are in Settings, rather than tucked under the text. */}
                <StatusLine tone="warn">
                  An export file holds every password in plain text. Delete it, and empty the trash, once
                  the import is done.
                </StatusLine>
              </SettingsGroup>
            )}

            {page.household && <Household household={page.household} address={address} mine={account?.registered === true} />}
          </>
        )}
      </div>
    </>
  );
}

/**
 * The household's organization, for an administrator: logins everybody shares, like the Wi-Fi and
 * the streaming services. Its keys are made in the web vault, so Uncloud can only say how, and who's
 * waiting to be confirmed into it.
 */
function Household({
  household,
  address,
  mine,
}: {
  household: { organizations: VaultOrganization[]; people: VaultMember[] };
  address: string | null;
  mine: boolean;
}) {
  const { organizations, people: members } = household;
  const joined = new Set(organizations.map((organization) => organization.id));
  const outside = members.filter((member) => !member.organizations.some((id) => joined.has(id)));

  const addresses = (list: VaultMember[]) => (
    <ul className="status-list vault-accounts">
      {list.map((member) => (
        <li key={member.email}>
          <span>{member.name}</span> <span className="setting-sub mono">{member.email}</span>
          {member.registered === false && <span className="setting-sub"> · hasn’t made their account yet</span>}
        </li>
      ))}
    </ul>
  );

  return (
    <SettingsGroup
      title="The household’s organization"
      note="Logins everybody shares, like the Wi-Fi and the streaming services, kept in collections the household can see."
    >
      {organizations.length === 0 ? (
        <SettingRow label="Set it up">
          <ol className="vault-steps">
            {!mine && <li>Make your own account first, with the address above.</li>}
            <li>
              In the web vault, choose <strong>New organization</strong>. Only administrators here can
              make one.
            </li>
            <li>
              Add a collection for each set of shared things, then go to <strong>Members</strong> and
              invite everybody by the address they use here:
              {members.length > 0 ? addresses(members) : " nobody has Passwords yet."}
            </li>
            <li>
              Once they’ve joined, <strong>Confirm</strong> each of them under Members. That’s what
              hands them the organization’s key; this page says who’s waiting.
            </li>
            <li>
              Under <strong>Settings</strong>, then <strong>Policies</strong>, turn on{" "}
              <strong>Master password requirements</strong>, so nobody picks one that’s easy to guess.
            </li>
          </ol>
          {address && (
            <div className="setting-buttons">
              <a
                className="button primary"
                href={vaultPage(address, "create-organization")}
                target="_blank"
                rel="noreferrer"
              >
                <ExternalLink size={15} />
                New organization
              </a>
            </div>
          )}
        </SettingRow>
      ) : (
        organizations.map((organization) => (
          <SettingRow
            key={organization.id}
            label={organization.name}
            value={organization.members === 1 ? "1 member" : `${organization.members} members`}
          >
            {organization.waiting.length > 0 ? (
              <StatusLine tone="warn">
                Waiting to be confirmed:{" "}
                {organization.waiting.map((member) => member.name).join(", ")}. Confirm them under{" "}
                <strong>Members</strong> in the web vault, which hands them the organization’s key.
              </StatusLine>
            ) : (
              <p className="field-help">Everybody in it is confirmed.</p>
            )}
            {address && (
              <div className="setting-buttons">
                <a
                  className="button secondary"
                  href={vaultPage(address, `organizations/${organization.id}/members`)}
                  target="_blank"
                  rel="noreferrer"
                >
                  <ExternalLink size={15} />
                  Members
                </a>
              </div>
            )}
          </SettingRow>
        ))
      )}
      {organizations.length > 0 && outside.length > 0 && (
        <SettingRow label="Not in it yet">
          <p className="field-help">Invite them under Members, by the address they use here:</p>
          {addresses(outside)}
        </SettingRow>
      )}
    </SettingsGroup>
  );
}
