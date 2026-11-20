# This file is part of the Grimoire Project.
#
# Copyright (c) Netharia 2021-Present.
#
# All rights reserved.
# Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

# Generates 2.4-preflight.sql (spec 2.4, section 6.1): python3 -I gen-2.4-preflight.py > 2.4-preflight.sql
"""Writes docs/langext-migration/measurements/2.4-preflight.sql in 2.1-production.sql's shape."""
import sys

HEADER = """-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

-- Migration spec 2.4: the pre-flight check. READ-ONLY. Run it before the rehearsal's backup, and again on deploy day
-- before the bot is stopped (runbook, docs/operations/first-deploy.md, step 3).
--
-- How to run: open this file in pgAdmin's Query Tool, connected to production's database, and run the whole file
-- (F5). The results are in the Messages tab, one line per row, each tagged with its check (F-0 to F-9, see
-- docs/langext-migration/specs/2.4-rebuild-and-rehearse.md, section 6.1). Copy the whole Messages tab into
-- docs/langext-migration/measurements/2.4-preflight-<date>.out.
--
-- Read the VERDICT lines first. "VERDICT STOP" ends the deploy (spec section 4); "VERDICT DECIDE" needs the owner's
-- decision before it; "VERDICT OK" is a pass.
--
-- Safety: everything runs in one READ ONLY transaction that ends in ROLLBACK, so any write is refused. Each check is
-- limited to 5 minutes and waits at most 2 s for a lock. A check that times out or fails prints so and the rest still
-- run. Any 17-to-20-digit number (a Discord id) is printed as <id>.
--

BEGIN READ ONLY;
SET LOCAL statement_timeout = '5min';
SET LOCAL lock_timeout = '2s';
"""

FOOTER = """
ROLLBACK;
"""


def rows(label, title, query):
    lit = title.replace("'", "''")
    return f"""
-- {label} {title}
DO $$
DECLARE result_row record;
BEGIN
    RAISE NOTICE '[{label}] -- {lit}';
    FOR result_row IN
        {query.strip()}
    LOOP
        RAISE NOTICE '[{label}] %', regexp_replace(row_to_json(result_row)::text, '\\d{{17,20}}', '<id>', 'g');
    END LOOP;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[{label}] over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[{label}] failed: %', SQLERRM;
END $$;
"""


def explain(label, title, query):
    lit = title.replace("'", "''")
    return f"""
-- {label} {title}
DO $$
DECLARE line text;
BEGIN
    RAISE NOTICE '[{label}] -- {lit}';
    FOR line IN EXECUTE
        'EXPLAIN (ANALYZE, BUFFERS) ' || $q$
        {query.strip()}
        $q$
    LOOP
        RAISE NOTICE '[{label}] %', regexp_replace(line, '\\d{{17,20}}', '<id>', 'g');
    END LOOP;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[{label}] over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[{label}] failed: %', SQLERRM;
END $$;
"""


def verdict(label, title, declare, body):
    """body sets 'outcome' ('OK', 'STOP' or 'DECIDE') and 'reason'."""
    lit = title.replace("'", "''")
    return f"""
-- {label} VERDICT: {title}
DO $$
DECLARE outcome text := 'OK'; reason text := ''; {declare}
BEGIN
{body.rstrip()}
    RAISE NOTICE '[{label}] VERDICT % -- {lit}%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
EXCEPTION
    WHEN query_canceled THEN RAISE NOTICE '[{label}] VERDICT STOP -- {lit}: over 5 minutes';
    WHEN OTHERS THEN RAISE NOTICE '[{label}] VERDICT STOP -- {lit}: failed: %', SQLERRM;
END $$;
"""


LARGE = "('XpHistory', 'Messages', 'MessageHistory', 'Avatars')"

parts = [HEADER]

parts.append(rows("F-0", "Migration history: the last three (expect 20250705185227_SpamFilterOverrides first)",
                  'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3'))
parts.append(verdict("F-0", "Nothing after main has run here (Q6, C9)", "last text;", """
    SELECT max("MigrationId") INTO last FROM "__EFMigrationsHistory";
    IF last IS DISTINCT FROM '20250705185227_SpamFilterOverrides' THEN
        outcome := 'STOP'; reason := 'the last migration is ' || coalesce(last, 'none');
    ELSIF to_regnamespace('"Settings"') IS NOT NULL THEN
        outcome := 'STOP'; reason := 'a Settings schema exists';
    END IF;
"""))

parts.append(rows("F-1", "Server, database size and settings", """
        SELECT version() AS version, pg_size_pretty(pg_database_size(current_database())) AS database_size,
               (SELECT json_object_agg(name, setting || coalesce(unit, '')) FROM pg_settings
                WHERE name IN ('shared_buffers', 'work_mem', 'maintenance_work_mem', 'max_wal_size',
                               'statement_timeout', 'max_parallel_maintenance_workers')) AS settings
"""))

parts.append(rows("F-2", "Exact rows and sizes of the large tables (2.1's P-2 and P-5 shape)", f"""
        SELECT c.relname AS table_name,
               (xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM public.%I', c.relname),
                                                    false, true, '')))[1]::text::bigint AS exact_rows,
               pg_size_pretty(pg_relation_size(c.oid)) AS heap,
               pg_size_pretty(pg_indexes_size(c.oid)) AS indexes,
               pg_size_pretty(pg_total_relation_size(c.oid)) AS total
        FROM pg_class c
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND c.relname IN {LARGE}
        ORDER BY pg_total_relation_size(c.oid) DESC
"""))
parts.append(rows("F-2", "Every other table together", f"""
        SELECT count(*) AS tables, pg_size_pretty(sum(pg_total_relation_size(c.oid))) AS total,
               pg_size_pretty(max(pg_total_relation_size(c.oid))) AS largest
        FROM pg_class c
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND c.relname NOT IN {LARGE}
"""))

parts.append(explain("F-3", "The whole-table XP aggregate (2.1's P-4a), for the hardware ratio k",
                     'SELECT "GuildId", "UserId", sum("Xp") FROM "XpHistory" GROUP BY 1, 2'))

parts.append(rows("F-4", "The chain's four guards (each must be 0)", """
        SELECT (SELECT count(*) FROM "XpHistory" WHERE "Type" = 1 AND "AwarderId" IS NULL) AS awarded_without_awarder,
               (SELECT count(*) FROM "Pardons" WHERE "ModeratorId" IS NULL) AS pardons_without_moderator,
               (SELECT count(*) FROM "XpHistory" WHERE "Type" NOT IN (0, 1, 2, 3, 4)) AS xp_type_unknown,
               (SELECT count(*) FROM "MessageHistory" WHERE "Action" NOT IN (0, 1, 2)) AS message_action_unknown
"""))
parts.append(verdict("F-4", "No guard would stop the deploy", "n bigint;", """
    SELECT count(*) INTO n FROM "XpHistory" WHERE "Type" = 1 AND "AwarderId" IS NULL;
    IF n > 0 THEN outcome := 'STOP'; reason := reason || n || ' awarded XP row(s) with no awarder (ModelRedesign). '; END IF;
    SELECT count(*) INTO n FROM "Pardons" WHERE "ModeratorId" IS NULL;
    IF n > 0 THEN outcome := 'STOP'; reason := reason || n || ' pardon(s) with no moderator (RequirePardonModerator). '; END IF;
    -- Type 4 is the join record ModelRedesign deletes before GrimoireSchema's guard reads the rest.
    SELECT count(*) INTO n FROM "XpHistory" WHERE "Type" NOT IN (0, 1, 2, 3, 4);
    IF n > 0 THEN outcome := 'STOP'; reason := reason || n || ' XP row(s) with an unknown Type (GrimoireSchema). '; END IF;
    SELECT count(*) INTO n FROM "MessageHistory" WHERE "Action" NOT IN (0, 1, 2);
    IF n > 0 THEN outcome := 'STOP'; reason := reason || n || ' message history row(s) with an unknown Action (GrimoireSchema). '; END IF;
    reason := trim(reason);
"""))

parts.append(rows("F-5", "Mutes, locks and pardons the data steps move (2.2 OQ-2, 2.3 OQ-1)", """
        SELECT (SELECT count(*) FROM "Mutes") AS mutes,
               (SELECT count(*) FROM "Mutes" WHERE "EndTime" <= now()) AS mutes_overdue,
               (SELECT count(*) FROM "Locks") AS locks,
               (SELECT count(*) FROM "Locks" WHERE "EndTime" <= now()) AS locks_overdue,
               (SELECT count(*) FROM "Pardons") AS pardons,
               (SELECT count(*) FROM "Pardons" WHERE trim(coalesce("Reason", '')) = '') AS pardons_without_reason
"""))
parts.append(rows("F-5", "XpHistory by Type (Type 4 is deleted)",
                  'SELECT "Type", count(*) FROM "XpHistory" GROUP BY 1 ORDER BY 1'))
parts.append(rows("F-5", "MessageHistory by Action, and whether a moderator deleted it", """
        SELECT "Action", ("DeletedByModeratorId" IS NOT NULL) AS by_moderator, count(*)
        FROM "MessageHistory" GROUP BY 1, 2 ORDER BY 1, 2
"""))

parts.append(rows("F-6", "Rewards at level 0, which the copy makes level 1 (2.5 OQ-3)", """
        SELECT count(*) AS rewards_at_level_0, count(DISTINCT "GuildId") AS guilds
        FROM "Rewards" WHERE "RewardLevel" = 0
"""))

parts.append(rows("F-7", "Channel overrides that meant inherit, which the copy leaves out (2.5)", """
        SELECT (SELECT count(*) FROM "MessagesLogChannelOverrides" WHERE "ChannelOption" NOT IN (0, 1)) AS message_log,
               (SELECT count(*) FROM "SpamFilterOverrides" WHERE "ChannelOption" NOT IN (0, 1)) AS spam_filter
"""))

parts.append(rows("F-8", "Autovacuum settings (2.1: statistics were reset)", """
        SELECT name, setting FROM pg_settings
        WHERE name IN ('autovacuum', 'track_counts', 'autovacuum_naptime', 'autovacuum_vacuum_scale_factor',
                       'autovacuum_analyze_scale_factor')
        ORDER BY name
"""))
parts.append(rows("F-8", "Tables with autovacuum turned off", """
        SELECT c.relname AS table_name, c.reloptions FROM pg_class c
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
          AND EXISTS (SELECT 1 FROM unnest(c.reloptions) o WHERE o IN ('autovacuum_enabled=false', 'autovacuum_enabled=off'))
"""))
parts.append(rows("F-8", "Maintenance state of the large tables", f"""
        SELECT relname AS table_name, n_live_tup AS live_rows_estimate, n_dead_tup AS dead_rows_estimate,
               greatest(last_vacuum, last_autovacuum)::date AS last_vacuum,
               greatest(last_analyze, last_autoanalyze)::date AS last_analyze
        FROM pg_stat_user_tables WHERE schemaname = 'public' AND relname IN {LARGE}
        ORDER BY relname
"""))
parts.append(verdict("F-8", "Autovacuum is on", "n bigint;", """
    IF current_setting('autovacuum') <> 'on' OR current_setting('track_counts') <> 'on' THEN
        outcome := 'DECIDE'; reason := 'autovacuum or track_counts is off for the server (spec section 4)';
    END IF;
    SELECT count(*) INTO n FROM pg_class c
    WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
      AND EXISTS (SELECT 1 FROM unnest(c.reloptions) o WHERE o IN ('autovacuum_enabled=false', 'autovacuum_enabled=off'));
    IF n > 0 THEN
        outcome := 'DECIDE';
        reason := trim(reason || ' ' || n || ' table(s) have it turned off: reset them in 2.4-post-deploy.sql');
    END IF;
"""))

parts.append(rows("F-9", "Extensions installed (the restore and the chain need the same ones)",
                  "SELECT extname, extversion FROM pg_extension ORDER BY extname"))

parts.append(FOOTER)
sys.stdout.write("".join(parts))
