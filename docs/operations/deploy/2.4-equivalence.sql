-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

\set ON_ERROR_STOP on
SET TimeZone = 'UTC';
SET statement_timeout = 0;
BEGIN;

SELECT :'side' = 'new' AS is_new, :'side' = 'base' AS is_base
\gset
\if :is_new
\elif :is_base
\else
\echo 'Set side to base or new: psql -v side=new ...'
\quit
\endif

\if :is_base
SELECT DISTINCT ON ("GuildId", "Type") concat_ws('|', 'E-1', "GuildId", "Type",
                                                 CASE
                                                     WHEN "Type" IN ('XpTimeoutPeriod', 'SinAutoPardonDuration') THEN
                                                         (coalesce(substring("Value" FROM '^(\d+)\.')::bigint, 0) *
                                                          86400
                                                             +
                                                          split_part(regexp_replace("Value", '^\d+\.', ''), ':', 1)::bigint *
                                                          3600
                                                             +
                                                          split_part(regexp_replace("Value", '^\d+\.', ''), ':', 2)::bigint *
                                                          60
                                                             + split_part(
                                                              split_part(regexp_replace("Value", '^\d+\.', ''), ':', 3),
                                                              '.', 1)::bigint)::text
                                                     ELSE "Value" END)
FROM "Settings"."GuildSettings"
ORDER BY "GuildId", "Type", "SetAt" DESC;
\else
WITH latest AS (SELECT DISTINCT ON ("GuildId", "Document") "GuildId", "Document", "Value"
                FROM "Settings"."GuildSettings"
                WHERE "Document" IN ('General', 'Leveling', 'MessageLog', 'Moderation', 'UserLog', 'Modules')
                ORDER BY "GuildId", "Document", "Version" DESC)
SELECT concat_ws('|', 'E-1', l."GuildId",
                 CASE l."Document"
                     WHEN 'Modules' THEN CASE p.key
                                             WHEN 'Commands' THEN 'CustomCommandsModuleEnabled'
                                             ELSE p.key || 'ModuleEnabled' END
                     WHEN 'Leveling' THEN CASE p.key
                                              WHEN 'LogChannel' THEN 'LevelingLogChannel'
                                              WHEN 'XpTimeoutSeconds' THEN 'XpTimeoutPeriod'
                                              ELSE p.key END
                     WHEN 'Moderation' THEN CASE p.key
                                                WHEN 'AutoPardonAfterSeconds' THEN 'SinAutoPardonDuration'
                                                ELSE p.key END
                     ELSE p.key END,
                 CASE jsonb_typeof(p.value) WHEN 'boolean' THEN initcap(p.value::text) ELSE p.value #>> '{}' END)
FROM latest l,
     jsonb_each(l."Value") p
WHERE (l."Document", p.key) <> ('Leveling', 'RewardLogChannel');
SELECT concat_ws('|', 'N-1', 'reward log channels that differ from the level log channel', count(*))
FROM (SELECT DISTINCT ON ("GuildId") "Value"
      FROM "Settings"."GuildSettings"
      WHERE "Document" = 'Leveling'
      ORDER BY "GuildId", "Version" DESC) l
WHERE "Value" ? 'LogChannel'
  AND "Value" -> 'RewardLogChannel' IS DISTINCT FROM "Value" -> 'LogChannel';
\endif

\if :is_base
SELECT concat_ws('|', 'E-2', 'mute', "GuildId", "UserId", "EndTime")
FROM "Settings"."Mutes"
WHERE "EventType" = 'Added'
  AND "ClosedAt" IS NULL
UNION ALL
SELECT concat_ws('|', 'E-2', 'channel lock', "GuildId", "ChannelId", "EndTime", "PreviouslyAllowed", "PreviouslyDenied")
FROM "Settings"."ChannelLocks"
WHERE "EventType" = 'Locked'
  AND "ClosedAt" IS NULL
UNION ALL
SELECT concat_ws('|', 'E-2', 'thread lock', "GuildId", "ChannelId", "EndTime")
FROM "Settings"."ThreadLocks"
WHERE "EventType" = 'Locked'
  AND "ClosedAt" IS NULL;
\else
SELECT concat_ws('|', 'E-2', 'mute', "GuildId", "UserId", "EndTime")
FROM "Settings"."Mutes"
WHERE "State" IN ('Pending', 'Active')
UNION ALL
SELECT concat_ws('|', 'E-2', 'channel lock', "GuildId", "ChannelId", "EndTime", "PreviouslyAllowed", "PreviouslyDenied")
FROM "Settings"."ChannelLocks"
WHERE "State" IN ('Pending', 'Active')
UNION ALL
SELECT concat_ws('|', 'E-2', 'thread lock', "GuildId", "ChannelId", "EndTime")
FROM "Settings"."ThreadLocks"
WHERE "State" IN ('Pending', 'Active');

SELECT concat_ws('|', 'N-2', 'mutes not Active', count(*))
FROM "Settings"."Mutes"
WHERE "State" <> 'Active';
SELECT concat_ws('|', 'N-2', 'mutes whose moderator or time differ from their sin', count(*))
FROM "Settings"."Mutes" m
         JOIN public."Sins" s ON s."Id" = m."SinId"
WHERE m."ModeratorId" IS DISTINCT FROM s."ModeratorId"
   OR m."SetAt" IS DISTINCT FROM s."SinOn";
SELECT concat_ws('|', 'N-2', 'info', 'mutes whose sin is missing (sentinels expected)', count(*))
FROM "Settings"."Mutes" m
WHERE NOT EXISTS (SELECT 1 FROM public."Sins" s WHERE s."Id" = m."SinId");
SELECT concat_ws('|', 'N-2', 'mutes without the guild''s mute role', count(*))
FROM "Settings"."Mutes" m
         LEFT JOIN LATERAL (SELECT ("Value" ->> 'MuteRole')::bigint AS role
                            FROM "Settings"."GuildSettings" g
                            WHERE g."GuildId" = m."GuildId"
                              AND g."Document" = 'Moderation'
                            ORDER BY "Version" DESC
                            LIMIT 1) d ON true
WHERE m."MuteRoleId" IS DISTINCT FROM d.role;
\endif

SELECT concat_ws('|', 'E-4', 'total', "GuildId", "UserId", sum("Xp"))
FROM public."XpHistory"
GROUP BY "GuildId", "UserId";
SELECT concat_ws('|', 'E-4', 'xp type', "Type", count(*))
FROM public."XpHistory"
GROUP BY "Type";
SELECT concat_ws('|', 'E-4', 'message history', "Discriminator", count(*))
FROM public."MessageHistory"
GROUP BY "Discriminator";

SELECT format(
           $q$SELECT concat_ws('|', 'E-5', %L, count(*), coalesce(sum(hashtextextended(concat_ws('|', %s), 0)::numeric), 0)) FROM public.%I$q$,
           t.label,
           string_agg(format(CASE
                                 WHEN t.relname LIKE 'CustomCommand%' AND t.attname = 'Name'
                                     THEN 'lower(coalesce(%I::text, ''<null>''))'
                                 ELSE 'coalesce(%I::text, ''<null>'')' END, t.attname), ', ' ORDER BY t.mapped),
           t.relname)
FROM (SELECT c.relname,
             CASE c.relname WHEN 'NicknameHistory' THEN 'ServerDisplayNameHistory' ELSE c.relname END AS label,
             a.attname,
             CASE
                 WHEN c.relname = 'NicknameHistory' AND a.attname = 'Nickname' THEN 'DisplayName'
                 WHEN c.relname = 'XpHistory' AND a.attname = 'At' THEN 'TimeOut'
                 ELSE a.attname END                                                                   AS mapped
      FROM pg_class c
               JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
      WHERE c.relnamespace = 'public'::regnamespace
        AND c.relkind = 'r'
        AND c.relname NOT IN ('__EFMigrationsHistory', 'PardonReasonHistory', 'OldLogMessages', 'GuildIssues',
                              'LeaderboardRefresh')
        AND (c.relname, a.attname) NOT IN (('MessageHistory', 'GuildId'), ('Pardons', 'GuildId'), ('Pardons', 'Reason'),
                                           ('CustomCommands', 'CreatedAt'), ('CustomCommandsRole', 'CreatedAt'))) t
GROUP BY t.relname, t.label
\gexec

SELECT concat_ws('|', 'E-5', 'info', 'distinct CustomCommands.CreatedAt (1: the migration''s now())',
                 count(DISTINCT "CreatedAt"))
FROM public."CustomCommands";

\if :is_base
SELECT concat_ws('|', 'E-6', "SinId", "ModeratorId", "SetAt",
                 CASE WHEN trim(coalesce("Reason", '')) <> '' THEN "Reason" ELSE '<none>' END)
FROM public."Pardons";
\else
SELECT concat_ws('|', 'E-6', p."SinId", p."ModeratorId", p."SetAt", coalesce(r."Reason", '<none>'))
FROM public."Pardons" p
         LEFT JOIN LATERAL (SELECT "Reason"
                            FROM public."PardonReasonHistory" h
                            WHERE h."SinId" = p."SinId"
                            ORDER BY h."SetAt" DESC
                            LIMIT 1) r ON true;
SELECT concat_ws('|', 'N-6', 'pardons with more than one copied reason', count(*))
FROM (SELECT 1 FROM public."PardonReasonHistory" GROUP BY "SinId" HAVING count(*) > 1) x;

SELECT concat_ws('|', 'N-7', 'view rows at 0 XP or below', count(*))
FROM public.leaderboard_view
WHERE "TotalXp" <= 0;
SELECT concat_ws('|', 'N-7', 'ranks held twice', count(*))
FROM (SELECT 1 FROM public.leaderboard_view GROUP BY "GuildId", "Rank" HAVING count(*) > 1) x;
SELECT concat_ws('|', 'N-7', 'members whose total differs from the view', count(*))
FROM ((SELECT "GuildId", "UserId", sum("Xp") AS total
       FROM public."XpHistory"
       GROUP BY 1, 2
       HAVING sum("Xp") > 0
       EXCEPT
       SELECT "GuildId", "UserId", "TotalXp"
       FROM public.leaderboard_view)
      UNION ALL
      (SELECT "GuildId", "UserId", "TotalXp"
       FROM public.leaderboard_view
       EXCEPT
       SELECT "GuildId", "UserId", sum("Xp")
       FROM public."XpHistory"
       GROUP BY 1, 2
       HAVING sum("Xp") > 0)) x;

CREATE TEMP VIEW doc AS
SELECT DISTINCT ON ("GuildId", "Document") "GuildId", "Document", "Value"
FROM "Settings"."GuildSettings"
ORDER BY "GuildId", "Document", "Version" DESC;

CREATE TEMP VIEW rewards_doc AS
SELECT d."GuildId",
       r.key::bigint                             AS role,
       (r.value ->> 'Level')::int                AS level,
       coalesce(r.value ->> 'Message', '<null>') AS message
FROM doc d,
     jsonb_each(d."Value" -> 'Roles') r
WHERE d."Document" = 'Rewards';
CREATE TEMP VIEW rewards_legacy AS
SELECT "GuildId"::bigint, "RoleId"::bigint, greatest("RewardLevel", 1), coalesce("RewardMessage", '<null>')
FROM public."Rewards";

CREATE TEMP VIEW exclusions_doc AS
SELECT d."GuildId", CASE c.value WHEN 'Never' THEN 'Channels' ELSE 'Channels ' || c.value END AS kind, c.key::bigint AS id
FROM doc d,
     jsonb_each_text(d."Value" -> 'Channels') c
WHERE d."Document" = 'XpExclusions'
UNION ALL
SELECT d."GuildId", k.kind, e.id::bigint
FROM doc d,
     (VALUES ('Members'), ('Roles')) k(kind),
     jsonb_array_elements_text(d."Value" -> k.kind) e(id)
WHERE d."Document" = 'XpExclusions';
CREATE TEMP VIEW exclusions_legacy AS
SELECT "GuildId"::bigint, 'Channels', "ChannelId"::bigint
FROM public."IgnoredChannels"
UNION ALL
SELECT "GuildId"::bigint, 'Members', "UserId"::bigint
FROM public."IgnoredMembers"
UNION ALL
SELECT "GuildId"::bigint, 'Roles', "RoleId"::bigint
FROM public."IgnoredRoles";

CREATE TEMP VIEW overrides_doc AS
SELECT d."Document", d."GuildId", c.key::bigint AS channel, c.value #>> '{}' AS option
FROM doc d,
     jsonb_each(d."Value" -> 'Channels') c
WHERE d."Document" IN ('MessageLogOverrides', 'SpamFilterOverrides');
CREATE TEMP VIEW overrides_legacy AS
SELECT 'MessageLogOverrides',
       "GuildId"::bigint,
       "ChannelId"::bigint,
       CASE "ChannelOption" WHEN 0 THEN 'Always' ELSE 'Never' END
FROM public."MessagesLogChannelOverrides"
WHERE "ChannelOption" IN (0, 1)
UNION ALL
SELECT 'SpamFilterOverrides',
       "GuildId"::bigint,
       "ChannelId"::bigint,
       CASE "ChannelOption" WHEN 0 THEN 'Always' ELSE 'Never' END
FROM public."SpamFilterOverrides"
WHERE "ChannelOption" IN (0, 1);

SELECT concat_ws('|', 'N-8', 'rewards only in the documents', count(*))
FROM (TABLE rewards_doc EXCEPT TABLE rewards_legacy) x;
SELECT concat_ws('|', 'N-8', 'rewards only in main''s table', count(*))
FROM (TABLE rewards_legacy EXCEPT TABLE rewards_doc) x;
SELECT concat_ws('|', 'N-8', 'exclusions only in the documents', count(*))
FROM (TABLE exclusions_doc EXCEPT TABLE exclusions_legacy) x;
SELECT concat_ws('|', 'N-8', 'exclusions only in main''s tables', count(*))
FROM (TABLE exclusions_legacy EXCEPT TABLE exclusions_doc) x;
SELECT concat_ws('|', 'N-8', 'overrides only in the documents', count(*))
FROM (TABLE overrides_doc EXCEPT TABLE overrides_legacy) x;
SELECT concat_ws('|', 'N-8', 'overrides only in main''s tables', count(*))
FROM (TABLE overrides_legacy EXCEPT TABLE overrides_doc) x;
SELECT concat_ws('|', 'N-8', 'info', 'rewards at level 0, read as 1 (2.5 OQ-3)', count(*))
FROM public."Rewards"
WHERE "RewardLevel" = 0;
SELECT concat_ws('|', 'N-8', 'info', 'guilds with a level-0 reward', count(DISTINCT "GuildId"))
FROM public."Rewards"
WHERE "RewardLevel" = 0;
SELECT concat_ws('|', 'N-8', 'info', 'overrides that meant inherit, left out',
                 (SELECT count(*) FROM public."MessagesLogChannelOverrides" WHERE "ChannelOption" NOT IN (0, 1))
                     + (SELECT count(*) FROM public."SpamFilterOverrides" WHERE "ChannelOption" NOT IN (0, 1)));

CREATE TEMP TABLE live
(
    name text
);
INSERT INTO live
VALUES ('AlertOccurrences'),
       ('Attachments'),
       ('Avatars'),
       ('CustomCommands'),
       ('CustomCommandsRole'),
       ('MessageHistory'),
       ('Messages'),
       ('GuildIssues'),
       ('LeaderboardRefresh'),
       ('ServerDisplayNameHistory'),
       ('Pardons'),
       ('ProxiedMessages'),
       ('PublishedMessages'),
       ('Reactions'),
       ('Sins'),
       ('UsernameHistory'),
       ('XpHistory'),
       ('SinReasonHistory'),
       ('CustomCommandUsages'),
       ('PardonReasonHistory');
SELECT concat_ws('|', 'N-9', 'numeric(20,0) columns in a live table or in Settings', count(*))
FROM pg_attribute a
         JOIN pg_class c ON c.oid = a.attrelid
WHERE c.relkind IN ('r', 'm')
  AND a.attnum > 0
  AND NOT a.attisdropped
  AND format_type(a.atttypid, a.atttypmod) = 'numeric(20,0)'
  AND (c.relnamespace = '"Settings"'::regnamespace
    OR c.relnamespace = 'public'::regnamespace AND (c.relname IN (TABLE live) OR c.relkind = 'm'));
SELECT concat_ws('|', 'N-9', 'live tables missing', count(*))
FROM live l
WHERE to_regclass(format('public.%I', l.name)) IS NULL;
SELECT concat_ws('|', 'N-9', 'info', 'legacy tables still there', count(*))
FROM pg_class c
WHERE c.relnamespace = 'public'::regnamespace
  AND c.relkind = 'r'
  AND c.relname NOT IN (TABLE live)
  AND c.relname NOT IN ('__EFMigrationsHistory', 'AlertOccurrences');
SELECT concat_ws('|', 'N-9', 'foreign keys between a live table and a legacy one', count(*))
FROM pg_constraint k
         JOIN pg_class f ON f.oid = k.conrelid
         JOIN pg_class t ON t.oid = k.confrelid
WHERE k.contype = 'f'
  AND f.relnamespace = 'public'::regnamespace
  AND t.relnamespace = 'public'::regnamespace
  AND (f.relname IN (TABLE live)) <> (t.relname IN (TABLE live));
SELECT concat_ws('|', 'N-9', 'info', 'last migration', max("MigrationId"))
FROM public."__EFMigrationsHistory";
SELECT concat_ws('|', 'N-9', 'info', 'migrations applied', count(*))
FROM public."__EFMigrationsHistory";
\endif

ROLLBACK;
