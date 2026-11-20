-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

-- Migration spec 2.4, section 6.3: deploy-day maintenance, part 2 of 2, after 2.4-post-deploy-vacuum.sql.
--
-- How to run: open this file in pgAdmin's Query Tool, connected to production's database, and run the whole file
-- (F5). The results are in the Messages tab, tagged M-1 to M-4. Copy the whole Messages tab into
-- docs/langext-migration/measurements/2.4-post-deploy-<date>.out. Read the VERDICT lines first: any STOP is a failed
-- deploy (runbook step 10).
--
-- What it does: ANALYZE gives every table fresh planner statistics; it takes no lock that stops the bot. Then the
-- checks run in one READ ONLY transaction that ends in ROLLBACK. Any 17-to-20-digit number is printed as <id>.
--
-- Only if the pre-flight's F-8 found a table with autovacuum turned off, add before ANALYZE, for each such table:
--     ALTER TABLE "<table>" RESET (autovacuum_enabled);
--
-- KEEP UP TO DATE: M-1 expects the chain's last migration. 2.4-rehearse.sh checks this id against
-- Grimoire.Migrations before every rehearsal, so a later migration can't make it stale unnoticed.

ANALYZE;

BEGIN READ ONLY;
SET LOCAL statement_timeout = '5min';
SET LOCAL lock_timeout = '2s';

-- M-1 VERDICT: the whole chain is applied
DO $$
DECLARE outcome text := 'OK'; reason text := ''; expected constant text := '20261119220145_GrimoireSchema'; last text;
BEGIN
    SELECT max("MigrationId") INTO last FROM "__EFMigrationsHistory";
    IF last IS DISTINCT FROM expected THEN
        outcome := 'STOP'; reason := 'the last migration is ' || coalesce(last, 'none') || ', expected ' || expected;
    END IF;
    RAISE NOTICE '[M-1] VERDICT % -- the whole chain is applied%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[M-1] VERDICT STOP -- the whole chain is applied: over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[M-1] VERDICT STOP -- the whole chain is applied: failed: %', SQLERRM;
END $$;

-- M-2 The pre-flight's F-5 counts in their new shapes: compare them with the pre-flight's output by hand
DO $$
DECLARE result_row record;
BEGIN
    RAISE NOTICE '[M-2] -- The pre-flight''s F-5 counts in their new shapes (Type 4 rows are gone)';
    FOR result_row IN
        SELECT (SELECT count(*) FROM "Settings"."Mutes") AS mutes,
               (SELECT count(*) FROM "Settings"."Mutes" WHERE "State" = 'Active') AS mutes_active,
               (SELECT count(*) FROM "Settings"."ChannelLocks") + (SELECT count(*) FROM "Settings"."ThreadLocks") AS locks,
               (SELECT count(*) FROM "Pardons") AS pardons,
               (SELECT count(*) FROM "PardonReasonHistory") AS pardon_reasons,
               (SELECT count(*) FROM leaderboard_view) AS leaderboard_rows
    LOOP
        RAISE NOTICE '[M-2] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
    END LOOP;
    FOR result_row IN SELECT "Type", count(*) FROM "XpHistory" GROUP BY 1 ORDER BY 1 LOOP
        RAISE NOTICE '[M-2] %', row_to_json(result_row)::text;
    END LOOP;
    FOR result_row IN SELECT "Discriminator", count(*) FROM "MessageHistory" GROUP BY 1 ORDER BY 1 LOOP
        RAISE NOTICE '[M-2] %', row_to_json(result_row)::text;
    END LOOP;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[M-2] over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[M-2] failed: %', SQLERRM;
END $$;

-- M-3 Maintenance state of the large tables after ANALYZE and the VACUUM
DO $$
DECLARE result_row record;
BEGIN
    RAISE NOTICE '[M-3] -- Maintenance state of the large tables';
    FOR result_row IN
        SELECT relname AS table_name, n_live_tup AS live_rows_estimate, n_dead_tup AS dead_rows_estimate,
               greatest(last_vacuum, last_autovacuum) AS last_vacuum, greatest(last_analyze, last_autoanalyze) AS last_analyze
        FROM pg_stat_user_tables
        WHERE schemaname = 'public' AND relname IN ('XpHistory', 'Messages', 'MessageHistory', 'Avatars')
        ORDER BY relname
    LOOP
        RAISE NOTICE '[M-3] %', row_to_json(result_row)::text;
    END LOOP;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[M-3] over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[M-3] failed: %', SQLERRM;
END $$;

-- M-3 VERDICT: every live table has statistics, and the two message tables were vacuumed
DO $$
DECLARE outcome text := 'OK'; reason text := ''; missing text;
BEGIN
    SELECT string_agg(relname, ', ' ORDER BY relname) INTO missing FROM pg_stat_user_tables
    WHERE schemaname IN ('public', 'Settings') AND last_analyze IS NULL AND last_autoanalyze IS NULL
      AND relname NOT IN ('__EFMigrationsHistory');
    IF missing IS NOT NULL THEN
        outcome := 'STOP'; reason := 'no statistics for ' || missing || ': run ANALYZE again';
    END IF;
    SELECT string_agg(relname, ', ' ORDER BY relname) INTO missing FROM pg_stat_user_tables
    WHERE schemaname = 'public' AND relname IN ('Messages', 'MessageHistory')
      AND last_vacuum IS NULL AND last_autovacuum IS NULL;
    IF missing IS NOT NULL THEN
        outcome := 'STOP'; reason := trim(reason || ' ' || missing || ' not vacuumed: run 2.4-post-deploy-vacuum.sql');
    END IF;
    RAISE NOTICE '[M-3] VERDICT % -- statistics and vacuum%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[M-3] VERDICT STOP -- statistics and vacuum: over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[M-3] VERDICT STOP -- statistics and vacuum: failed: %', SQLERRM;
END $$;

-- M-4 VERDICT: autovacuum is on (as the pre-flight's F-8)
DO $$
DECLARE outcome text := 'OK'; reason text := ''; n bigint;
BEGIN
    IF current_setting('autovacuum') <> 'on' OR current_setting('track_counts') <> 'on' THEN
        outcome := 'DECIDE'; reason := 'autovacuum or track_counts is off for the server';
    END IF;
    SELECT count(*) INTO n FROM pg_class c
    WHERE c.relnamespace IN ('public'::regnamespace, '"Settings"'::regnamespace) AND c.relkind = 'r'
      AND EXISTS (SELECT 1 FROM unnest(c.reloptions) o WHERE o IN ('autovacuum_enabled=false', 'autovacuum_enabled=off'));
    IF n > 0 THEN outcome := 'DECIDE'; reason := trim(reason || ' ' || n || ' table(s) still have it turned off'); END IF;
    RAISE NOTICE '[M-4] VERDICT % -- autovacuum is on%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
EXCEPTION
    WHEN OTHERS THEN RAISE NOTICE '[M-4] VERDICT STOP -- autovacuum is on: failed: %', SQLERRM;
END $$;

ROLLBACK;
