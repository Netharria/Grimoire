-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

-- Migration spec 2.4, section 6.2: the equivalence checks. Writes nothing lasting (one transaction, rolled back).
-- NOT FOR PRODUCTION OR PGADMIN: it prints ids, and 2.4-rehearse.sh runs it against the rehearsal clones only.
--
--   psql -X -At -v side=base -d grimoire_24_base -f 2.4-equivalence.sql | sort > base.out
--   psql -X -At -v side=new  -d grimoire_24_new  -f 2.4-equivalence.sql | sort > new.out
--
-- base is a clone migrated by the chain as 2.0 committed it (94d2809): the state before 2.2, 2.3 and 2.5. new is a
-- clone migrated by the current chain, through the bot. Every line is "<label>|<fields>".
--
-- E-n lines are printed by both sides in the same shape, and the runner compares them per label: both sides must
-- print the same set of lines. N-n lines are printed by the new side only; each ends in a count of violations, which
-- must be 0, except lines marked "info", which are counts for the results document.

\set ON_ERROR_STOP on
SET TimeZone = 'UTC';
SET statement_timeout = 0;
BEGIN;   -- rolled back at the end; only the temporary views and table below are written

SELECT :'side' = 'new' AS is_new, :'side' = 'base' AS is_base \gset
\if :is_new
\elif :is_base
\else
    \echo 'Set side to base or new: psql -v side=new ...'
    \quit
\endif

-- E-1 (2.2) Guild settings, as (guild, key, value) with durations in seconds.
\if :is_base
SELECT DISTINCT ON ("GuildId", "Type")
       concat_ws('|', 'E-1', "GuildId", "Type",
           CASE WHEN "Type" IN ('XpTimeoutPeriod', 'SinAutoPardonDuration') THEN
               -- A .NET TimeSpan, [d.]hh:mm:ss[.fffffff], in whole seconds.
               (coalesce(substring("Value" FROM '^(\d+)\.')::bigint, 0) * 86400
                + split_part(regexp_replace("Value", '^\d+\.', ''), ':', 1)::bigint * 3600
                + split_part(regexp_replace("Value", '^\d+\.', ''), ':', 2)::bigint * 60
                + split_part(split_part(regexp_replace("Value", '^\d+\.', ''), ':', 3), '.', 1)::bigint)::text
           ELSE "Value" END)
FROM "Settings"."GuildSettings"
ORDER BY "GuildId", "Type", "SetAt" DESC;
\else
WITH latest AS (
    SELECT DISTINCT ON ("GuildId", "Document") "GuildId", "Document", "Value"
    FROM "Settings"."GuildSettings"
    WHERE "Document" IN ('General', 'Leveling', 'MessageLog', 'Moderation', 'UserLog', 'Modules')
    ORDER BY "GuildId", "Document", "Version" DESC)
SELECT concat_ws('|', 'E-1', l."GuildId",
           CASE l."Document"
               WHEN 'Modules' THEN CASE p.key WHEN 'Commands' THEN 'CustomCommandsModuleEnabled'
                                              ELSE p.key || 'ModuleEnabled' END
               WHEN 'Leveling' THEN CASE p.key WHEN 'LogChannel' THEN 'LevelingLogChannel'
                                               WHEN 'XpTimeoutSeconds' THEN 'XpTimeoutPeriod' ELSE p.key END
               WHEN 'Moderation' THEN CASE p.key WHEN 'AutoPardonAfterSeconds' THEN 'SinAutoPardonDuration'
                                                 ELSE p.key END
               ELSE p.key END,
           CASE jsonb_typeof(p.value) WHEN 'boolean' THEN initcap(p.value::text) ELSE p.value #>> '{}' END)
FROM latest l, jsonb_each(l."Value") p;
\endif

-- E-2 (2.2) Mutes and locks in force: who or what, and until when; locks with their captured permissions.
\if :is_base
SELECT concat_ws('|', 'E-2', 'mute', "GuildId", "UserId", "EndTime")
FROM "Settings"."Mutes" WHERE "EventType" = 'Added' AND "ClosedAt" IS NULL
UNION ALL
SELECT concat_ws('|', 'E-2', 'channel lock', "GuildId", "ChannelId", "EndTime", "PreviouslyAllowed", "PreviouslyDenied")
FROM "Settings"."ChannelLocks" WHERE "EventType" = 'Locked' AND "ClosedAt" IS NULL
UNION ALL
SELECT concat_ws('|', 'E-2', 'thread lock', "GuildId", "ChannelId", "EndTime")
FROM "Settings"."ThreadLocks" WHERE "EventType" = 'Locked' AND "ClosedAt" IS NULL;
\else
SELECT concat_ws('|', 'E-2', 'mute', "GuildId", "UserId", "EndTime")
FROM "Settings"."Mutes" WHERE "State" IN ('Pending', 'Active')
UNION ALL
SELECT concat_ws('|', 'E-2', 'channel lock', "GuildId", "ChannelId", "EndTime", "PreviouslyAllowed", "PreviouslyDenied")
FROM "Settings"."ChannelLocks" WHERE "State" IN ('Pending', 'Active')
UNION ALL
SELECT concat_ws('|', 'E-2', 'thread lock', "GuildId", "ChannelId", "EndTime")
FROM "Settings"."ThreadLocks" WHERE "State" IN ('Pending', 'Active');

-- N-2 (2.2 OQ-2) Every copied mute is Active, with its sin's moderator and time and the guild's mute role.
SELECT concat_ws('|', 'N-2', 'mutes not Active', count(*)) FROM "Settings"."Mutes" WHERE "State" <> 'Active';
SELECT concat_ws('|', 'N-2', 'mutes whose moderator or time differ from their sin', count(*))
FROM "Settings"."Mutes" m JOIN public."Sins" s ON s."Id" = m."SinId"
WHERE m."ModeratorId" IS DISTINCT FROM s."ModeratorId" OR m."SetAt" IS DISTINCT FROM s."SinOn";
SELECT concat_ws('|', 'N-2', 'info', 'mutes whose sin is missing (sentinels expected)', count(*))
FROM "Settings"."Mutes" m WHERE NOT EXISTS (SELECT 1 FROM public."Sins" s WHERE s."Id" = m."SinId");
SELECT concat_ws('|', 'N-2', 'mutes without the guild''s mute role', count(*))
FROM "Settings"."Mutes" m
LEFT JOIN LATERAL (SELECT ("Value" ->> 'MuteRole')::bigint AS role FROM "Settings"."GuildSettings" g
                   WHERE g."GuildId" = m."GuildId" AND g."Document" = 'Moderation'
                   ORDER BY "Version" DESC LIMIT 1) d ON true
WHERE m."MuteRoleId" IS DISTINCT FROM d.role;
\endif

-- E-4 (2.3) XP: every member's total, the rows of each type, and the message history's discriminators.
SELECT concat_ws('|', 'E-4', 'total', "GuildId", "UserId", sum("Xp")) FROM public."XpHistory" GROUP BY "GuildId", "UserId";
SELECT concat_ws('|', 'E-4', 'xp type', "Type", count(*)) FROM public."XpHistory" GROUP BY "Type";
SELECT concat_ws('|', 'E-4', 'message history', "Discriminator", count(*)) FROM public."MessageHistory" GROUP BY "Discriminator";

-- E-5 (2.3) Every public table both sides have, as a row count and an order-independent hash of its rows. Every
-- column is compared as text, so numeric(20,0) and bigint ids compare equal. Left out: the history table, which
-- differs by design; the columns 2.3 dropped (MessageHistory.GuildId, Pardons.GuildId; Pardons.Reason is E-6);
-- PardonReasonHistory, which only new has (E-6); and CustomCommands.CreatedAt with CustomCommandsRole.CreatedAt, which
-- key on it: main has no creation time, so ModelRedesign stamps every command with now(), and the two clones ran it at
-- different moments (2.0 found the same 507 rows). NicknameHistory is compared with ServerDisplayNameHistory (TD-9).
SELECT format(
    $q$SELECT concat_ws('|', 'E-5', %L, count(*), coalesce(sum(hashtextextended(concat_ws('|', %s), 0)::numeric), 0)) FROM public.%I$q$,
    t.label, string_agg(format('coalesce(%I::text, ''<null>'')', t.attname), ', ' ORDER BY t.mapped), t.relname)
FROM (SELECT c.relname,
             CASE c.relname WHEN 'NicknameHistory' THEN 'ServerDisplayNameHistory' ELSE c.relname END AS label,
             a.attname,
             CASE WHEN c.relname = 'NicknameHistory' AND a.attname = 'Nickname' THEN 'DisplayName'
                  ELSE a.attname END AS mapped
      FROM pg_class c
      JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
      WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
        AND c.relname NOT IN ('__EFMigrationsHistory', 'PardonReasonHistory')
        AND (c.relname, a.attname) NOT IN (('MessageHistory', 'GuildId'), ('Pardons', 'GuildId'), ('Pardons', 'Reason'),
                                           ('CustomCommands', 'CreatedAt'), ('CustomCommandsRole', 'CreatedAt'))
     ) t
GROUP BY t.relname, t.label
\gexec

SELECT concat_ws('|', 'E-5', 'info', 'distinct CustomCommands.CreatedAt (1: the migration''s now())',
                 count(DISTINCT "CreatedAt")) FROM public."CustomCommands";

-- E-6 (2.3) Each pardon's moderator and date, and its reason when it had one (OQ-1: an empty reason gets no row).
\if :is_base
SELECT concat_ws('|', 'E-6', "SinId", "ModeratorId", "SetAt",
                 CASE WHEN trim(coalesce("Reason", '')) <> '' THEN "Reason" ELSE '<none>' END)
FROM public."Pardons";
\else
SELECT concat_ws('|', 'E-6', p."SinId", p."ModeratorId", p."SetAt", coalesce(r."Reason", '<none>'))
FROM public."Pardons" p
LEFT JOIN LATERAL (SELECT "Reason" FROM public."PardonReasonHistory" h WHERE h."SinId" = p."SinId"
                   ORDER BY h."SetAt" DESC LIMIT 1) r ON true;
SELECT concat_ws('|', 'N-6', 'pardons with more than one copied reason', count(*))
FROM (SELECT 1 FROM public."PardonReasonHistory" GROUP BY "SinId" HAVING count(*) > 1) x;

-- N-7 (2.3) The leaderboard: no member at 0 or below, one rank per place, and exactly the members with XP.
SELECT concat_ws('|', 'N-7', 'view rows at 0 XP or below', count(*)) FROM public.leaderboard_view WHERE "TotalXp" <= 0;
SELECT concat_ws('|', 'N-7', 'ranks held twice', count(*))
FROM (SELECT 1 FROM public.leaderboard_view GROUP BY "GuildId", "Rank" HAVING count(*) > 1) x;
SELECT concat_ws('|', 'N-7', 'members whose total differs from the view', count(*))
FROM ((SELECT "GuildId", "UserId", sum("Xp") AS total FROM public."XpHistory" GROUP BY 1, 2 HAVING sum("Xp") > 0
       EXCEPT SELECT "GuildId", "UserId", "TotalXp" FROM public.leaderboard_view)
      UNION ALL
      (SELECT "GuildId", "UserId", "TotalXp" FROM public.leaderboard_view
       EXCEPT SELECT "GuildId", "UserId", sum("Xp") FROM public."XpHistory" GROUP BY 1, 2 HAVING sum("Xp") > 0)) x;

-- N-8 (2.5) The collection documents against main's tables, which the clone still holds (P-7 drops them later).
CREATE TEMP VIEW doc AS
SELECT DISTINCT ON ("GuildId", "Document") "GuildId", "Document", "Value"
FROM "Settings"."GuildSettings" ORDER BY "GuildId", "Document", "Version" DESC;

CREATE TEMP VIEW rewards_doc AS
SELECT d."GuildId", r.key::bigint AS role, (r.value ->> 'Level')::int AS level, coalesce(r.value ->> 'Message', '<null>') AS message
FROM doc d, jsonb_each(d."Value" -> 'Roles') r WHERE d."Document" = 'Rewards';
CREATE TEMP VIEW rewards_legacy AS
SELECT "GuildId"::bigint, "RoleId"::bigint, greatest("RewardLevel", 1), coalesce("RewardMessage", '<null>') FROM public."Rewards";

CREATE TEMP VIEW exclusions_doc AS
SELECT d."GuildId", k.kind, e.id::bigint AS id
FROM doc d, (VALUES ('Channels'), ('Members'), ('Roles')) k(kind), jsonb_array_elements_text(d."Value" -> k.kind) e(id)
WHERE d."Document" = 'XpExclusions';
CREATE TEMP VIEW exclusions_legacy AS
SELECT "GuildId"::bigint, 'Channels', "ChannelId"::bigint FROM public."IgnoredChannels"
UNION ALL SELECT "GuildId"::bigint, 'Members', "UserId"::bigint FROM public."IgnoredMembers"
UNION ALL SELECT "GuildId"::bigint, 'Roles', "RoleId"::bigint FROM public."IgnoredRoles";

CREATE TEMP VIEW overrides_doc AS
SELECT d."Document", d."GuildId", c.key::bigint AS channel, c.value #>> '{}' AS option
FROM doc d, jsonb_each(d."Value" -> 'Channels') c WHERE d."Document" IN ('MessageLogOverrides', 'SpamFilterOverrides');
CREATE TEMP VIEW overrides_legacy AS
SELECT 'MessageLogOverrides', "GuildId"::bigint, "ChannelId"::bigint,
       CASE "ChannelOption" WHEN 0 THEN 'AlwaysLog' ELSE 'NeverLog' END
FROM public."MessagesLogChannelOverrides" WHERE "ChannelOption" IN (0, 1)
UNION ALL
SELECT 'SpamFilterOverrides', "GuildId"::bigint, "ChannelId"::bigint,
       CASE "ChannelOption" WHEN 0 THEN 'AlwaysFilter' ELSE 'NeverFilter' END
FROM public."SpamFilterOverrides" WHERE "ChannelOption" IN (0, 1);

SELECT concat_ws('|', 'N-8', 'rewards only in the documents', count(*)) FROM (TABLE rewards_doc EXCEPT TABLE rewards_legacy) x;
SELECT concat_ws('|', 'N-8', 'rewards only in main''s table', count(*)) FROM (TABLE rewards_legacy EXCEPT TABLE rewards_doc) x;
SELECT concat_ws('|', 'N-8', 'exclusions only in the documents', count(*)) FROM (TABLE exclusions_doc EXCEPT TABLE exclusions_legacy) x;
SELECT concat_ws('|', 'N-8', 'exclusions only in main''s tables', count(*)) FROM (TABLE exclusions_legacy EXCEPT TABLE exclusions_doc) x;
SELECT concat_ws('|', 'N-8', 'overrides only in the documents', count(*)) FROM (TABLE overrides_doc EXCEPT TABLE overrides_legacy) x;
SELECT concat_ws('|', 'N-8', 'overrides only in main''s tables', count(*)) FROM (TABLE overrides_legacy EXCEPT TABLE overrides_doc) x;
SELECT concat_ws('|', 'N-8', 'info', 'rewards at level 0, read as 1 (2.5 OQ-3)', count(*)) FROM public."Rewards" WHERE "RewardLevel" = 0;
SELECT concat_ws('|', 'N-8', 'info', 'guilds with a level-0 reward', count(DISTINCT "GuildId")) FROM public."Rewards" WHERE "RewardLevel" = 0;
SELECT concat_ws('|', 'N-8', 'info', 'overrides that meant inherit, left out',
                 (SELECT count(*) FROM public."MessagesLogChannelOverrides" WHERE "ChannelOption" NOT IN (0, 1))
               + (SELECT count(*) FROM public."SpamFilterOverrides" WHERE "ChannelOption" NOT IN (0, 1)));

-- N-9 (2.0, 2.3) No numeric id in a live table, no key between a live table and a legacy one, the legacy tables
-- still there, and the whole chain applied. The live public tables are GrimoireSchema.BigintColumns' 15 (with
-- NicknameHistory under its new name) and the three 2.3 creates, as GrimoireSchemaCopyTests counts them; every other
-- public table is legacy and untouched until P-7.
CREATE TEMP TABLE live(name text);
INSERT INTO live VALUES ('Attachments'), ('Avatars'), ('CustomCommands'), ('CustomCommandsRole'), ('MessageHistory'),
    ('Messages'), ('ServerDisplayNameHistory'), ('OldLogMessages'), ('Pardons'), ('ProxiedMessages'),
    ('PublishedMessages'), ('Reactions'), ('Sins'), ('UsernameHistory'), ('XpHistory'), ('SinReasonHistory'),
    ('CustomCommandUsages'), ('PardonReasonHistory');
SELECT concat_ws('|', 'N-9', 'numeric(20,0) columns in a live table or in Settings', count(*))
FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
WHERE c.relkind IN ('r', 'm') AND a.attnum > 0 AND NOT a.attisdropped
  AND format_type(a.atttypid, a.atttypmod) = 'numeric(20,0)'
  AND (c.relnamespace = '"Settings"'::regnamespace
       OR c.relnamespace = 'public'::regnamespace AND (c.relname IN (TABLE live) OR c.relkind = 'm'));
SELECT concat_ws('|', 'N-9', 'live tables missing', count(*))
FROM live l WHERE to_regclass(format('public.%I', l.name)) IS NULL;
SELECT concat_ws('|', 'N-9', 'info', 'legacy tables still there', count(*))
FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
  AND c.relname NOT IN (TABLE live) AND c.relname NOT IN ('__EFMigrationsHistory', 'AlertOccurrences');
SELECT concat_ws('|', 'N-9', 'foreign keys between a live table and a legacy one', count(*))
FROM pg_constraint k JOIN pg_class f ON f.oid = k.conrelid JOIN pg_class t ON t.oid = k.confrelid
WHERE k.contype = 'f' AND f.relnamespace = 'public'::regnamespace AND t.relnamespace = 'public'::regnamespace
  AND (f.relname IN (TABLE live)) <> (t.relname IN (TABLE live));
SELECT concat_ws('|', 'N-9', 'info', 'last migration', max("MigrationId")) FROM public."__EFMigrationsHistory";
SELECT concat_ws('|', 'N-9', 'info', 'migrations applied', count(*)) FROM public."__EFMigrationsHistory";
\endif

ROLLBACK;
