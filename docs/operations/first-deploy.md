# First deploy runbook

How to ship the language-ext migration's first release to production. It is the first deploy since `main`, so every
migration added after `main` runs in one chain when the new image starts.

- **When:** any time; the migration is complete.
- **Who:** the owner. Every step that touches production is done by hand in pgAdmin or App Platform.
- **Scripts:** in [`deploy/`](deploy/).
- **Past numbers:** the rehearsals' timings and results are in [`2.4-results.md`](deploy/2.4-results.md). The
  design is spec 2.4 (`git show docs-archive:docs/langext-migration/specs/2.4-rebuild-and-rehearse.md`).
- **Downtime:** the bot is offline from stopping it (step 5) until the new image logs that migrations are applied
  (step 7). The last rehearsal estimated about 6.5 minutes for migration plus maintenance (`2.4-results.md`,
  section 5).

## Overview

| When                 | Step                                       | Where                 |
|----------------------|--------------------------------------------|-----------------------|
| A few days before    | 1. Announce the downtime                   | Discord               |
| The week of          | 2. Rehearse on a fresh backup              | Local machine         |
|                      | 3. Check the open questions in Discord     | Dev bot               |
| Deploy day           | 4. Pre-flight checks                       | pgAdmin, prod         |
|                      | 5. Stop the bot                            | App Platform          |
|                      | 6. Back up the database                    | pgAdmin, prod         |
|                      | 7. Deploy the new image                    | App Platform          |
|                      | 8. Maintenance                             | pgAdmin, prod         |
|                      | 9. Smoke checks                            | Discord               |
| A week later         | 10. Clean up                               |                       |
| Only if needed       | A. Finish the migrations by hand           | Local machine         |
|                      | B. Roll back                               | pgAdmin, App Platform |

## Before deploy day

### 1. Announce the downtime (a few days before)

Post in each guild's staff channel:

- **How long:** "about 10 minutes, at most an hour" (from the rehearsal's estimate and its margin).
- **To guilds with overdue mutes** (listed by the pre-flight's F-5 check): when the bot comes back, those members'
  mute roles are removed (spec 2.2, OQ-2).
- **To guilds with level-0 rewards** (the pre-flight's F-6 check): `/Rewards View` will show them as level 1 (spec
  2.5, OQ-3).

To find those guilds, run `deploy/2.4-preflight.sql` on production now (step 4 describes how). Read the guild ids
in pgAdmin only; never write them into the repository.

### 2. Rehearse on a fresh backup (the week of the deploy)

This runs the whole migration chain against a copy of production and checks that the data comes out the same.

1. Take a production backup the same way as step 6 (pgAdmin, format **Custom**). The bot can stay up for this one.
2. In pgAdmin, restore it into a **local** database named `grimoire_24_restore`.
3. Run the rehearsal from the repository root:

   ```bash
   SOURCE=grimoire_24_restore \
   DB_CONTAINER=<name of the local Postgres container> \
   PGPASSFILE=~/.pgpass \
   BACKUP_FILE=<path to the backup file> \
     docs/operations/deploy/2.4-rehearse.sh
   ```

   `PGPASSFILE` holds the local database's password, so it never appears on the command line.
4. Check the summary it prints. The rehearsal **passes** only if all of these hold:
    - Every `E-` line shows no rows that exist on only one side.
    - No line says `E-5 differs in:`.
    - The line `N- checks: 0 violation(s)` appears.
    - No line says `FAILED`, `DIFFERENT` or `REPORTED ERRORS`.
    - The longest statement, multiplied by the margin (worked out as in `2.4-results.md` section 5, "Budget"), is
      under 15 minutes.

   If any of these fail, don't deploy until the cause is found.
5. Add the summary to `2.4-results.md`.
6. Clean up (spec 2.4, OQ-2): drop `grimoire_24_restore` and the `grimoire_24_*` clones, and delete the raw output
   folder (the summary's last line names it) and the backup file. They hold real ids.

### 3. Check the open questions in real Discord (the week of the deploy)

The tests' fake Discord can't answer these. Check them with the dev bot, **the first one first**, since a wrong
answer there breaks every command:

1. Does a string option with `min_value` register?
2. Does a follow-up still work after the deferred response is deleted?
3. Does `parse: []` suppress pings on interaction responses?
4. Does the Server Booster role report `managed: true`?
5. What happens to a 1,000-character reason in the audit log header?
6. What happens when banning someone who is already banned?
7. When a single-use invite is used up, does the join log still name the invite?

## Deploy day

### 4. Pre-flight checks (bot still running)

1. In pgAdmin, open the Query Tool on **production**.
2. Open `deploy/2.4-preflight.sql` and run it (F5).
3. Copy the whole **Messages** tab into `deploy/2.4-preflight-<date>.out`.
4. Read the `VERDICT` lines:
    - **`VERDICT STOP`** on any line: stop. Don't deploy today (spec 2.4, section 4).
    - **`VERDICT DECIDE`**: autovacuum is off somewhere (F-8).
        - Off for a table: carry on; step 8 turns it back on.
        - Off for the whole server: stop, and ask DigitalOcean before deploying.
    - **`VERDICT OK`** on every line: carry on.
5. Write down F-5's counts (mutes, pardons, XP rows by type). Step 8 compares against them.

### 5. Stop the bot

In App Platform, scale the worker to 0 (or disable it). Nothing may write to the database after the backup.

**Downtime starts here.**

### 6. Back up the database

1. In pgAdmin, use the Backup dialog on production, format **Custom**.
2. Check the file opens: `pg_restore --list <file> | head` should print a table of contents.

This file is the rollback point. Keep it for a week after the deploy.

### 7. Deploy the new image

1. In App Platform, on the worker, set `CONNECTIONPROPERTIES__CACERTIFICATE` to the attached database's
   `${<db>.CA_CERT}`. This makes the bot verify the database server's certificate.
2. Deploy the new image.
3. Watch the runtime logs. Expect, in order:
    - **No** warning that the database server's certificate isn't verified. If it appears, the variable from 1 is
      missing or empty.
    - `Applied pending migrations in N ms`. **Downtime ends here.** Note N for step 10.
    - The bot connecting to Discord.

**If a migration fails**, the host stops. The failed migration is rolled back; the ones before it stay applied
(spec 2.0).

- Stop the worker at once. **Don't let App Platform keep restarting it.**
- Then either fix the cause and deploy again (a guard's error message names the rows at fault; the next start
  continues where the last one stopped), or roll back (B, below).

**If App Platform kills the worker while it migrates** (not expected, spec 2.1 OQ-4): finish by hand (A, below).

### 8. Maintenance

In pgAdmin on production, run these two scripts **separately, in this order**:

1. `deploy/2.4-post-deploy-vacuum.sql`. Run it on its own: `VACUUM` fails inside a multi-statement script.
2. `deploy/2.4-post-deploy.sql`. If step 4 found a table with autovacuum off, first add one line per table at the
   top: `ALTER TABLE "<table>" RESET (autovacuum_enabled);`. Copy the **Messages** tab into
   `deploy/2.4-post-deploy-<date>.out`.

Then check:

- Every `VERDICT` line says `OK`.
- M-2's counts match step 4's F-5:
    - The same mutes, now `Active`.
    - The same pardons, with one reason row for each pardon that had a reason.
    - The same XP rows for each type, except that `Type 4` is gone.

### 9. Smoke checks in Discord

In a guild you moderate:

- [ ] `/Modules View` shows the same modules as before.
- [ ] `/SinLog` on a member with sins and a pardon shows the pardon's moderator, date and reason.
- [ ] `/Level` and `/Leaderboard` work.
- [ ] Editing and deleting a message in a logged channel are both logged.
- [ ] `/Rewards View`, in a guild that had a level-0 reward, shows it as level 1.
- [ ] Overdue mutes end on the mute poll's first tick: the role is removed and the log says so.

If a check fails and can't wait for a fix, roll back (B, below).

### 10. After the deploy

- Add the deploy's real numbers to `2.4-results.md`, beside the rehearsals': the `Applied pending migrations` time,
  and the pre-flight and post-deploy outputs.
- A week later, if nothing has needed a rollback, delete the step 6 backup file.

## If something goes wrong

### A. Finish the migrations by hand

Use this only if App Platform killed the worker during the migration.

1. Stop the worker.
2. Download the CA certificate from the database's page in DigitalOcean.
3. From the repository root on your machine, run the command below. Unlike the bot, the command-line tool has no
   30-minute timeout of its own, so the connection string sets one (`Command Timeout=1800`):

   ```bash
   ConnectionStrings__Grimoire="Host=<host>;Port=<port>;Database=<db>;Username=<user>;Password=<password>;SSL Mode=VerifyFull;Root Certificate=<path to ca-certificate.crt>;Command Timeout=1800" \
     dotnet ef database update --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
   ```

4. Start the worker. It should find no pending migrations. Carry on from step 8.

The rehearsal checks that this path leaves the same schema as the normal one.

### B. Roll back

Use this only for a failed migration, or a failed smoke check that can't wait for a fix.

1. Stop the worker.
2. Restore step 6's backup, either:
    - over production's database (pgAdmin's Restore dialog, with **Clean before restore** checked), or
    - into a new database, then point the app at it.
3. Deploy `main`'s image. The restored database holds nothing added after `main`, so it runs as before.

The rehearsal's restore time (`2.4-results.md`) is the worst-case recovery time.
