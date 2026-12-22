-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

BEGIN READ ONLY;
SET LOCAL statement_timeout = '5min';
SET LOCAL lock_timeout = '2s';

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-0] -- Migration history: the last three (expect 20250705185227_SpamFilterOverrides first)';
        FOR result_row IN
            SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3
            LOOP
                RAISE NOTICE '[F-0] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-0] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-0] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        outcome text := 'OK'; reason text := ''; last text;
    BEGIN

        SELECT max("MigrationId") INTO last FROM "__EFMigrationsHistory";
        IF last IS DISTINCT FROM '20250705185227_SpamFilterOverrides' THEN
            outcome := 'STOP'; reason := 'the last migration is ' || coalesce(last, 'none');
        ELSIF to_regnamespace('"Settings"') IS NOT NULL THEN
            outcome := 'STOP'; reason := 'a Settings schema exists';
        END IF;
        RAISE NOTICE '[F-0] VERDICT % -- Nothing after main has run here (Q6, C9)%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-0] VERDICT STOP -- Nothing after main has run here (Q6, C9): over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-0] VERDICT STOP -- Nothing after main has run here (Q6, C9): failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-1] -- Server, database size and settings';
        FOR result_row IN
            SELECT version()                                                                 AS version,
                   pg_size_pretty(pg_database_size(current_database()))                      AS database_size,
                   (SELECT json_object_agg(name, setting || coalesce(unit, ''))
                    FROM pg_settings
                    WHERE name IN ('shared_buffers', 'work_mem', 'maintenance_work_mem', 'max_wal_size',
                                   'statement_timeout', 'max_parallel_maintenance_workers')) AS settings
            LOOP
                RAISE NOTICE '[F-1] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-1] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-1] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-2] -- Exact rows and sizes of the large tables (2.1''s P-2 and P-5 shape)';
        FOR result_row IN
            SELECT c.relname                                                                AS table_name,
                   (xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM public.%I', c.relname),
                                                        false, true, '')))[1]::text::bigint AS exact_rows,
                   pg_size_pretty(pg_relation_size(c.oid))                                  AS heap,
                   pg_size_pretty(pg_indexes_size(c.oid))                                   AS indexes,
                   pg_size_pretty(pg_total_relation_size(c.oid))                            AS total
            FROM pg_class c
            WHERE c.relnamespace = 'public'::regnamespace
              AND c.relkind = 'r'
              AND c.relname IN ('XpHistory', 'Messages', 'MessageHistory', 'Avatars')
            ORDER BY pg_total_relation_size(c.oid) DESC
            LOOP
                RAISE NOTICE '[F-2] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-2] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-2] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-2] -- Every other table together';
        FOR result_row IN
            SELECT count(*)                                           AS tables,
                   pg_size_pretty(sum(pg_total_relation_size(c.oid))) AS total,
                   pg_size_pretty(max(pg_total_relation_size(c.oid))) AS largest
            FROM pg_class c
            WHERE c.relnamespace = 'public'::regnamespace
              AND c.relkind = 'r'
              AND c.relname NOT IN ('XpHistory', 'Messages', 'MessageHistory', 'Avatars')
            LOOP
                RAISE NOTICE '[F-2] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-2] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-2] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        line text;
    BEGIN
        RAISE NOTICE '[F-3] -- The whole-table XP aggregate (2.1''s P-4a), for the hardware ratio k';
        FOR line IN EXECUTE
            'EXPLAIN (ANALYZE, BUFFERS) ' || $q$
        SELECT "GuildId", "UserId", sum("Xp") FROM "XpHistory" GROUP BY 1, 2
        $q$
            LOOP
                RAISE NOTICE '[F-3] %', regexp_replace(line, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-3] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-3] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-4] -- The chain''s four guards (each must be 0)';
        FOR result_row IN
            SELECT (SELECT count(*)
                    FROM "XpHistory"
                    WHERE "Type" = 1
                      AND "AwarderId" IS NULL)                                             AS awarded_without_awarder,
                   (SELECT count(*) FROM "Pardons" WHERE "ModeratorId" IS NULL)            AS pardons_without_moderator,
                   (SELECT count(*) FROM "XpHistory" WHERE "Type" NOT IN (0, 1, 2, 3, 4))  AS xp_type_unknown,
                   (SELECT count(*) FROM "MessageHistory" WHERE "Action" NOT IN (0, 1, 2)) AS message_action_unknown
            LOOP
                RAISE NOTICE '[F-4] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-4] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-4] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        outcome text := 'OK'; reason text := ''; n bigint;
    BEGIN

        SELECT count(*) INTO n FROM "XpHistory" WHERE "Type" = 1 AND "AwarderId" IS NULL;
        IF n > 0 THEN
            outcome := 'STOP'; reason := reason || n || ' awarded XP row(s) with no awarder (ModelRedesign). ';
        END IF;
        SELECT count(*) INTO n FROM "Pardons" WHERE "ModeratorId" IS NULL;
        IF n > 0 THEN
            outcome := 'STOP'; reason := reason || n || ' pardon(s) with no moderator (RequirePardonModerator). ';
        END IF;
        SELECT count(*) INTO n FROM "XpHistory" WHERE "Type" NOT IN (0, 1, 2, 3, 4);
        IF n > 0 THEN
            outcome := 'STOP'; reason := reason || n || ' XP row(s) with an unknown Type (GrimoireSchema). ';
        END IF;
        SELECT count(*) INTO n FROM "MessageHistory" WHERE "Action" NOT IN (0, 1, 2);
        IF n > 0 THEN
            outcome := 'STOP';
            reason := reason || n || ' message history row(s) with an unknown Action (GrimoireSchema). ';
        END IF;
        reason := trim(reason);
        RAISE NOTICE '[F-4] VERDICT % -- No guard would stop the deploy%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-4] VERDICT STOP -- No guard would stop the deploy: over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-4] VERDICT STOP -- No guard would stop the deploy: failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-5] -- Mutes, locks and pardons the data steps move (2.2 OQ-2, 2.3 OQ-1)';
        FOR result_row IN
            SELECT (SELECT count(*) FROM "Mutes")                                           AS mutes,
                   (SELECT count(*) FROM "Mutes" WHERE "EndTime" <= now())                  AS mutes_overdue,
                   (SELECT count(*) FROM "Locks")                                           AS locks,
                   (SELECT count(*) FROM "Locks" WHERE "EndTime" <= now())                  AS locks_overdue,
                   (SELECT count(*) FROM "Pardons")                                         AS pardons,
                   (SELECT count(*) FROM "Pardons" WHERE trim(coalesce("Reason", '')) = '') AS pardons_without_reason
            LOOP
                RAISE NOTICE '[F-5] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-5] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-5] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-5] -- XpHistory by Type (Type 4 is deleted)';
        FOR result_row IN
            SELECT "Type", count(*) FROM "XpHistory" GROUP BY 1 ORDER BY 1
            LOOP
                RAISE NOTICE '[F-5] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-5] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-5] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-5] -- MessageHistory by Action, and whether a moderator deleted it';
        FOR result_row IN
            SELECT "Action", ("DeletedByModeratorId" IS NOT NULL) AS by_moderator, count(*)
            FROM "MessageHistory"
            GROUP BY 1, 2
            ORDER BY 1, 2
            LOOP
                RAISE NOTICE '[F-5] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-5] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-5] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-6] -- Rewards at level 0, which the copy makes level 1 (2.5 OQ-3)';
        FOR result_row IN
            SELECT count(*) AS rewards_at_level_0, count(DISTINCT "GuildId") AS guilds
            FROM "Rewards"
            WHERE "RewardLevel" = 0
            LOOP
                RAISE NOTICE '[F-6] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-6] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-6] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-7] -- Channel overrides that meant inherit, which the copy leaves out (2.5)';
        FOR result_row IN
            SELECT (SELECT count(*)
                    FROM "MessagesLogChannelOverrides"
                    WHERE "ChannelOption" NOT IN (0, 1))                                            AS message_log,
                   (SELECT count(*) FROM "SpamFilterOverrides" WHERE "ChannelOption" NOT IN (0, 1)) AS spam_filter
            LOOP
                RAISE NOTICE '[F-7] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-7] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-7] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-8] -- Autovacuum settings (2.1: statistics were reset)';
        FOR result_row IN
            SELECT name, setting
            FROM pg_settings
            WHERE name IN ('autovacuum', 'track_counts', 'autovacuum_naptime', 'autovacuum_vacuum_scale_factor',
                           'autovacuum_analyze_scale_factor')
            ORDER BY name
            LOOP
                RAISE NOTICE '[F-8] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-8] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-8] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-8] -- Tables with autovacuum turned off';
        FOR result_row IN
            SELECT c.relname AS table_name, c.reloptions
            FROM pg_class c
            WHERE c.relnamespace = 'public'::regnamespace
              AND c.relkind = 'r'
              AND EXISTS (SELECT 1
                          FROM unnest(c.reloptions) o
                          WHERE o IN ('autovacuum_enabled=false', 'autovacuum_enabled=off'))
            LOOP
                RAISE NOTICE '[F-8] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-8] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-8] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-8] -- Maintenance state of the large tables';
        FOR result_row IN
            SELECT relname                                        AS table_name,
                   n_live_tup                                     AS live_rows_estimate,
                   n_dead_tup                                     AS dead_rows_estimate,
                   greatest(last_vacuum, last_autovacuum)::date   AS last_vacuum,
                   greatest(last_analyze, last_autoanalyze)::date AS last_analyze
            FROM pg_stat_user_tables
            WHERE schemaname = 'public'
              AND relname IN ('XpHistory', 'Messages', 'MessageHistory', 'Avatars')
            ORDER BY relname
            LOOP
                RAISE NOTICE '[F-8] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-8] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-8] failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        outcome text := 'OK'; reason text := ''; n bigint;
    BEGIN

        IF current_setting('autovacuum') <> 'on' OR current_setting('track_counts') <> 'on' THEN
            outcome := 'DECIDE'; reason := 'autovacuum or track_counts is off for the server (spec section 4)';
        END IF;
        SELECT count(*)
        INTO n
        FROM pg_class c
        WHERE c.relnamespace = 'public'::regnamespace
          AND c.relkind = 'r'
          AND EXISTS (SELECT 1
                      FROM unnest(c.reloptions) o
                      WHERE o IN ('autovacuum_enabled=false', 'autovacuum_enabled=off'));
        IF n > 0 THEN
            outcome := 'DECIDE';
            reason := trim(reason || ' ' || n || ' table(s) have it turned off: reset them in 2.4-post-deploy.sql');
        END IF;
        RAISE NOTICE '[F-8] VERDICT % -- Autovacuum is on%', outcome, CASE WHEN reason = '' THEN '' ELSE ': ' || reason END;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-8] VERDICT STOP -- Autovacuum is on: over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-8] VERDICT STOP -- Autovacuum is on: failed: %', SQLERRM;
    END
$$;

DO
$$
    DECLARE
        result_row record;
    BEGIN
        RAISE NOTICE '[F-9] -- Extensions installed (the restore and the chain need the same ones)';
        FOR result_row IN
            SELECT extname, extversion FROM pg_extension ORDER BY extname
            LOOP
                RAISE NOTICE '[F-9] %', regexp_replace(row_to_json(result_row)::text, '\d{17,20}', '<id>', 'g');
            END LOOP;
    EXCEPTION
        WHEN query_canceled THEN RAISE NOTICE '[F-9] over 5 minutes';
        WHEN OTHERS THEN RAISE NOTICE '[F-9] failed: %', SQLERRM;
    END
$$;

ROLLBACK;
