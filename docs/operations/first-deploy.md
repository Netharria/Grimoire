# First deploy runbook

How to deploy the language-ext migration's first release to production: the first deploy since `main`, with every
post-`main` migration in one chain. The rehearsals' numbers are in [`2.4-results.md`](deploy/2.4-results.md); the
design was spec 2.4 (`git show docs-archive:docs/langext-migration/specs/2.4-rebuild-and-rehearse.md`).

**When:** the language-ext migration is complete, so any time. Step 2 rehearses the final chain again on that week's
backup.

**Who:** the owner. Every step that touches production is done by the owner in pgAdmin or App Platform. The scripts
it names are in [`deploy/`](deploy/).

**Downtime:** the bot is offline from step 4 until step 6's log line. The latest rehearsal's total and margin are in
`2.4-results.md`, section 5.

## Steps

1. **A few days before: announce the downtime** in each guild's staff channel. Give a range ("about 10 minutes, at
   most an hour"), from the rehearsal's total and its margin. Tell the moderators of the guilds with overdue mutes (the
   pre-flight's F-5) that those members' mute roles are removed when the bot is back (spec 2.2, OQ-2), and the
   guilds with level-0 rewards (F-6) that `/Rewards View` will show them as level 1 (spec 2.5, OQ-3). The guild ids
   for both are read in pgAdmin, never written into the repository.

2. **That week: rehearse again.** Take a backup (step 5's way) and run the whole rehearsal on it, as spec 2.4
   section 2.3 describes:

   ```bash
   # In pgAdmin: restore the backup into a local database, for example grimoire_24_restore. Then:
   SOURCE=grimoire_24_restore DB_CONTAINER=<the local Postgres container> PGPASSFILE=~/.pgpass \
     BACKUP_FILE=<the backup file> docs/operations/deploy/2.4-rehearse.sh
   ```

   Its summary goes into `2.4-results.md`. Every equivalence check must pass: each E-line reports nothing only in
   one side, no `E-5 differs in:` line appears, and `N- checks: 0 violation(s)`. The longest statement must stay
   under 15 minutes after scaling (`2.4-results.md`, section 5). Then delete the restore, the clones, the raw outputs
   and the
   backup file (spec 2.4, OQ-2).

   Also check, with the dev bot, the real-Discord questions the tests' fake Discord can't answer:
    - Does a string option with `min_value` register? (This one can stop every command, so test it first.)
    - Does a follow-up after deleting a deferred response work?
    - Does `parse: []` suppress pings on interactions?
    - Does the Server Booster role report `managed: true`?
    - What happens to a 1,000-character reason in the audit log header, and to banning someone already banned?
    - Does the event order for a used-up single-use invite still name the invite on the join log?

3. **Deploy day, before stopping the bot: the pre-flight.** In pgAdmin's Query Tool on production, run
   `2.4-preflight.sql` (F5) and copy the Messages tab into `2.4-preflight-<date>.out`.
    - Any `VERDICT STOP` ends the deploy here (spec 2.4, section 4).
    - `VERDICT DECIDE` (autovacuum off) needs a decision first: a table setting is reset in step 8; a server-wide
      setting is a question for DigitalOcean.
    - Note F-5's counts: step 8 compares them.

4. **Stop the bot** in App Platform (scale the worker to 0, or disable it), so nothing writes after the backup.

5. **Back up.** pgAdmin's Backup dialog on production, format **Custom**. Check that the file is readable:
   `pg_restore --list <file> | head`. This file is the rollback point. Keep it until the release has run for a week.

6. **Deploy the new image** in App Platform, and watch its runtime logs. With it, set
   `CONNECTIONPROPERTIES__CACERTIFICATE` on the worker to the attached database's `${<db>.CA_CERT}`, so the bot
   verifies the database server.
    - Expect no "database server's certificate isn't verified" warning: it means the variable is missing or empty.
    - Expect `Applied pending migrations in N ms`, then the bot connecting.
    - A migration error stops the host: the failed migration is rolled back, the ones before it stay applied (spec
      2.0). **Don't let App Platform keep restarting it**: stop the worker and go to step 10, or fix the cause (a
      guard's message names its rows) and deploy again, which continues where it stopped.

7. **If App Platform kills the worker while it migrates** (it isn't expected to, spec 2.1 OQ-4): stop the worker, then
   finish the chain from the owner's machine. The command-line tool doesn't use the bot's 30-minute timeout, so the
   connection string must set one. Download the CA certificate from the database's page in DigitalOcean, and verify
   the server with it:

   ```bash
   ConnectionStrings__Grimoire="Host=<host>;Port=<port>;Database=<db>;Username=<user>;Password=<password>;SSL Mode=VerifyFull;Root Certificate=<ca-certificate.crt>;Command Timeout=1800" \
     dotnet ef database update --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
   ```

   Then start the worker: it finds nothing pending. The rehearsal checks that this path gives the same schema.

8. **Maintenance**, in pgAdmin on production, in this order:
    1. `2.4-post-deploy-vacuum.sql` (one statement: a VACUUM can't run in a multi-statement string).
    2. `2.4-post-deploy.sql`, adding the `ALTER TABLE … RESET (autovacuum_enabled)` lines first if step 3's F-8 found
       a table with autovacuum off. Copy the Messages tab into `2.4-post-deploy-<date>.out`.

    - Every verdict must be OK. Compare M-2's counts with step 3's F-5: the same mutes, now `Active`; the same
      pardons, with one reason row for each pardon that had a reason; the XP rows of each type, without `Type 4`.

9. **Smoke checks in Discord**, in a guild you moderate:
    - `/Modules View` shows the same modules as before.
    - `/SinLog` on a member with sins and a pardon: the pardon's moderator, date and reason.
    - `/Level` and `/Leaderboard`.
    - Edit and delete a message in a logged channel: both are logged.
    - `/Rewards View` in a guild that had a level-0 reward: it says level 1.
    - The overdue mutes end on the mute poll's first tick: the role is removed, and the log says so.

10. **Rollback**, only for a failed migration or a failed smoke check that can't wait for a fix:
    1. Stop the worker.
    2. Restore step 5's backup over production's database (pgAdmin's Restore dialog, with **Clean before restore**),
       or into a new database that the app then points at.
    3. Deploy `main`'s image. Nothing after `main` is in the restored database, so it runs as before.
    4. The rehearsal times the restore (`2.4-results.md`); that is the worst-case recovery time.

## After the deploy

- Record the deploy's real numbers (the log line's total, the pre-flight and post-deploy outputs) in
  `2.4-results.md`, beside the rehearsals'.
- Delete the backup file a week later, once nothing points to a rollback.
