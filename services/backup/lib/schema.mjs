// The service's tables, as the migrations that make them, oldest first. They're brought up to date
// the first time a function instance touches the database (db.mjs), so a deployment never runs
// against tables older than it expects, and nothing depends on what a build can see.
//
// A migration that has shipped is never edited: a change is a new one at the end.

export const migrations = [
  {
    name: "001_households_invites_hosts",
    sql: `
      -- A household backing up through Uncloud. Its e2 account and bucket come with setting it up.
      create table households (
        id uuid primary key default gen_random_uuid(),
        created_at timestamptz not null default now()
      );

      -- A code the operator gives somebody so their household can join. Only its hash is kept:
      -- the code itself is shown once, when it's made. One use, and it expires.
      create table invites (
        id uuid primary key default gen_random_uuid(),
        code_hash text not null unique,
        note text,
        created_at timestamptz not null default now(),
        expires_at timestamptz not null,
        redeemed_at timestamptz,
        household_id uuid references households (id)
      );

      -- An Uncloud host backing up for a household. It proves which it is with a credential only it
      -- holds, of which only the hash is kept here.
      create table hosts (
        id uuid primary key default gen_random_uuid(),
        household_id uuid not null references households (id),
        name text not null,
        credential_hash text not null unique,
        created_at timestamptz not null default now(),
        last_seen_at timestamptz,
        revoked_at timestamptz
      );
      create index hosts_household on hosts (household_id);
    `,
  },
  {
    name: "002_household_storage",
    sql: `
      -- Setting up a household's storage (setup.mjs). Each step leaves what it made here, so a
      -- setup that stops picks up where it was: the e2 account, then storage in a region, then the
      -- bucket, made and protected. Nothing secret: the service's own key is made for each go and
      -- removed after it.
      alter table households
        add column account_email text unique,
        add column region text,
        add column storage_dn text,
        add column bucket text unique,
        add column ready_at timestamptz,
        add column setup_tried_at timestamptz,
        add column setup_failures integer not null default 0,
        add column setup_problem text,
        -- Whoever is setting the household up holds it until then, so two never do at once.
        add column setup_lease_until timestamptz;

      -- The e2 key a host was last given. Only its id: the secret goes to the host and nowhere else.
      -- Whoever is replacing it holds the host until then, so two requests never both do.
      alter table hosts
        add column key_id text,
        add column key_issued_at timestamptz,
        add column key_lease_until timestamptz;
    `,
  },
  {
    name: "003_recovery",
    sql: `
      -- The household's recovery token, from its recovery kit: only its hash, the token being in
      -- the kit and nowhere else. With it a new host can take the place of a lost one. Making a
      -- new kit replaces it, which is the only way an old one stops working.
      alter table households
        add column recovery_hash text unique,
        add column recovery_made_at timestamptz;

      -- When a revoked host's e2 key was removed. Until then it might still reach the bucket, so
      -- removing it is tried again until it's done (recovery.mjs, removeRevokedKeys).
      --
      -- A host that has used the recovery token but not yet shown it has the kit's password is
      -- provisional until then: it may get storage to try the password on, and nothing else. If it
      -- neither confirms nor withdraws by this time, it's retired, as if it had withdrawn.
      alter table hosts
        add column key_removed_at timestamptz,
        add column provisional_until timestamptz;
    `,
  },
  {
    name: "004_provisional_host",
    sql: `
      -- The same column as 003_recovery. That migration was edited to add it before it had merged,
      -- and a database that already applied the earlier 003 does not run it again.
      alter table hosts add column if not exists provisional_until timestamptz;
    `,
  },
  {
    name: "005_install_codes",
    sql: `
      -- Install codes for the Mac app that the operator made by hand (lib/install-codes.mjs), so
      -- the operator page can list them. Only each code's id is kept: the code is the id and a tag
      -- that only INSTALL_CODE_SECRET makes, so this table alone opens nothing.
      create table install_codes (
        id uuid primary key default gen_random_uuid(),
        code_id text not null unique,
        note text,
        created_at timestamptz not null default now()
      );
    `,
  },
  {
    name: "006_install_code_ledger",
    sql: `
      -- Every install code, not just the operator's: where it came from ('manual' from the operator
      -- page, 'purchase' from a Stripe checkout, 'unknown' for one first heard of when it was used),
      -- the buyer's Checkout Session and email for a purchase, and when the Mac app accepted it.
      -- A code works for every install, so it can be redeemed more than once.
      alter table install_codes add column source text not null default 'manual';
      alter table install_codes add column stripe_session text unique;
      alter table install_codes add column email text;
      alter table install_codes add column first_used_at timestamptz;
      alter table install_codes add column last_used_at timestamptz;
      alter table install_codes add column uses integer not null default 0;
    `,
  },
  {
    name: "007_install_code_revoked",
    sql: `
      -- When the operator revoked a code: from then on the Mac app is told it isn't one, until it's
      -- restored. Hosts already set up with it carry on; the code is only asked for at setup.
      alter table install_codes add column revoked_at timestamptz;
    `,
  },
  {
    name: "008_protection_checks",
    sql: `
      -- The nightly checks (checks.mjs): one for each household's bucket, and one, 'deletion', on a
      -- bucket of the service's own. A check can take more than one call, so how far it has got is
      -- in progress, and whoever is at it holds the lease. Nights are dates, UTC, as text.
      create table checks (
        id text primary key,
        household_id uuid unique references households (id),
        added_at timestamptz not null default now(),
        -- The last night it was finished, and when that check began: what was written since then
        -- is what the next one hasn't seen.
        finished_night text,
        finished_start timestamptz,
        -- Goes tonight since it last got anywhere, and what stopped the last.
        tried_night text,
        tries integer not null default 0,
        problem text,
        progress jsonb not null default '{}',
        lease uuid,
        lease_until timestamptz
      );
      insert into checks (id) values ('deletion');

      -- The service's own storage at iDrive, for that last check: one account, kept, since a
      -- reseller may have about a hundred. Its columns are a household's, so setup.mjs makes it.
      create table service_storage (
        id text primary key,
        account_email text,
        region text,
        storage_dn text,
        bucket text
      );
      insert into service_storage (id) values ('deletion-check-' || substr(gen_random_uuid()::text, 1, 8));

      -- What the operator is to be told (alerts.mjs). One row for as long as something goes on, so
      -- being told of it again says it's a repeat.
      create table alerts (
        id uuid primary key default gen_random_uuid(),
        household_id uuid references households (id),
        kind text not null,
        said text not null,
        detail text,
        first_at timestamptz not null,
        last_at timestamptz not null,
        -- For something that goes on until a date whether or not a night happens to find it.
        lasts_until timestamptz,
        untold boolean not null default true,
        first_told_at timestamptz,
        told_at timestamptz,
        cleared_at timestamptz
      );
      create unique index alerts_open on alerts (coalesce(household_id::text, ''), kind) where cleared_at is null;
    `,
  },
  {
    name: "009_alert_severity",
    sql: `
      -- How much of a problem was found on the last night, so it can be told again if it worsens.
      alter table alerts add column severity integer, add column critical boolean not null default false;
    `,
  },
  {
    name: "010_subscriptions",
    sql: `
      -- What a household pays for (plans.mjs). A row is made when a checkout starts, and is worth
      -- nothing until paid_at. What Stripe says about it is read from Stripe and copied here.
      create table subscriptions (
        id uuid primary key default gen_random_uuid(),
        created_at timestamptz not null,
        -- Bought with real money. A purchase made in Stripe's test mode never opens a live service.
        live boolean not null,
        household_id uuid references households (id),
        -- Started by a host already in a household, whose plan ended or that joined with an invite.
        renewal boolean not null default false,
        -- What a purchase is claimed with: a secret the host that started it holds, or a code.
        claim_hash text unique,
        code_hash text unique,
        code_sent_at timestamptz,
        claimed_at timestamptz,
        checkout_session text unique,
        looked_at timestamptz,
        stripe_customer text,
        stripe_subscription text unique,
        email text,
        tb integer not null,
        billed text not null check (billed in ('month', 'year')),
        status text not null default 'checkout',
        paid_at timestamptz,
        period_ends_at timestamptz,
        cancel_at timestamptz,
        past_due_since timestamptz,
        ended_at timestamptz,
        synced_at timestamptz
      );
      create index subscriptions_household on subscriptions (household_id);

      -- The quota a household's plan gives it, and the one iDrive was last told. Null for a household
      -- that joined with an invite, which keeps the one its account was made with.
      alter table households
        add column quota_gb integer,
        add column quota_set_gb integer,
        add column disabled_at timestamptz;
    `,
  },
  {
    name: "011_plan_reconciliation",
    sql: `
      alter table subscriptions
        add column code_tried_at timestamptz,
        add column sync_tried_at timestamptz;
      alter table households
        add column plan_tried_at timestamptz,
        add column disable_pending boolean not null default false;
    `,
  },
];

// Any number will do, as long as nothing else in the database takes the same advisory lock.
const MIGRATING = 74_2001;

/**
 * Applies whichever migrations the database hasn't had, in order, in one transaction. Instances
 * starting at once take turns on a lock, so a migration never runs twice; whoever waited finds
 * nothing left to do.
 */
export async function migrate(db) {
  await db.transaction(async (tx) => {
    await tx.query("select pg_advisory_xact_lock($1)", [MIGRATING]);
    await tx.exec(`
      create table if not exists schema_migrations (
        name text primary key,
        applied_at timestamptz not null default now()
      );
    `);
    const { rows } = await tx.query("select name from schema_migrations");
    const applied = new Set(rows.map((row) => row.name));
    for (const migration of migrations) {
      if (applied.has(migration.name)) continue;
      await tx.exec(migration.sql);
      await tx.query("insert into schema_migrations (name) values ($1)", [migration.name]);
    }
  });
}
