-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

DO
$$
    BEGIN
        IF current_database() <> 'grimoire_21' THEN
            RAISE EXCEPTION '2.1-copy.sql writes, and runs only on the throwaway clone grimoire_21, not on %. '
                'The read-only script is 2.1-production.sql.', current_database();
        END IF;
    END
$$;

\timing on

BEGIN;

DROP MATERIALIZED VIEW leaderboard_view;

CREATE TEMP TABLE fk_defs ON COMMIT DROP AS
SELECT conrelid::regclass AS tbl, conname, pg_get_constraintdef(oid) AS def
FROM pg_constraint
WHERE contype = 'f'
  AND connamespace IN ('public'::regnamespace, '"Settings"'::regnamespace);

SELECT format('ALTER TABLE %s DROP CONSTRAINT %I', tbl, conname)
FROM fk_defs
\gexec

SELECT format('ALTER TABLE %I.%I %s', n.nspname, c.relname,
              string_agg(format('ALTER COLUMN %I TYPE bigint USING %I::bigint', a.attname, a.attname), ', '))
FROM pg_attribute a
         JOIN pg_class c ON c.oid = a.attrelid
         JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname IN ('public', 'Settings')
  AND c.relkind = 'r'
  AND NOT a.attisdropped
  AND format_type(a.atttypid, a.atttypmod) = 'numeric(20,0)'
GROUP BY n.nspname, c.relname, c.oid
ORDER BY pg_total_relation_size(c.oid) DESC
\gexec

SELECT format('ALTER TABLE %s ADD CONSTRAINT %I %s', tbl, conname, def)
FROM fk_defs
\gexec

CREATE MATERIALIZED VIEW leaderboard_view AS
SELECT "GuildId",
       "UserId",
       SUM("Xp")                                                          AS "TotalXp",
       ROW_NUMBER() OVER (PARTITION BY "GuildId" ORDER BY SUM("Xp") DESC) AS "Rank"
FROM "XpHistory"
GROUP BY "GuildId", "UserId";
CREATE UNIQUE INDEX idx_leaderboard_view_guild_user ON leaderboard_view ("GuildId", "UserId");

SELECT pg_size_pretty(pg_database_size(current_database())) AS size_before_commit;
COMMIT;

SELECT pg_size_pretty(pg_database_size(current_database())) AS size_after_commit;
VACUUM ANALYZE;

REFRESH MATERIALIZED VIEW CONCURRENTLY leaderboard_view;
REFRESH MATERIALIZED VIEW CONCURRENTLY leaderboard_view;

EXPLAIN (ANALYZE, BUFFERS)
SELECT x."GuildId",
       x."UserId",
       x."TotalXp",
       ROW_NUMBER() OVER (PARTITION BY x."GuildId" ORDER BY x."TotalXp" DESC, x."UserId") AS "Rank",
       n."Nickname"                                                                       AS "DisplayName",
       u."Username"
FROM (SELECT "GuildId", "UserId", sum("Xp") AS "TotalXp"
      FROM "XpHistory"
      GROUP BY 1, 2
      HAVING sum("Xp") > 0) x
         LEFT JOIN LATERAL (SELECT "Nickname"
                            FROM "NicknameHistory" h
                            WHERE h."UserId" = x."UserId"
                              AND h."GuildId" = x."GuildId"
                            ORDER BY h."Timestamp" DESC
                            LIMIT 1) n ON true
         LEFT JOIN LATERAL (SELECT "Username"
                            FROM "UsernameHistory" h
                            WHERE h."UserId" = x."UserId"
                            ORDER BY h."Timestamp" DESC
                            LIMIT 1) u ON true;

EXPLAIN (ANALYZE, BUFFERS)
SELECT "GuildId", "UserId", sum("Xp")
FROM "XpHistory"
GROUP BY 1, 2;
