SELECT
    "Type",
    "GuildId",
    "State",
    "Value"
FROM "Settings"."GuildSettings"
WHERE "GuildId" = 111000111000111001
ORDER BY "Type";

SELECT
    "Type",
    "Value"                            AS "Migrated value",
    CASE "Type"
        WHEN 'XpTimeoutPeriod'       THEN '00:05:00'
        WHEN 'SinAutoPardonDuration' THEN '365.00:00:00'
    END                                AS "Expected value",
    "Value" = CASE "Type"
        WHEN 'XpTimeoutPeriod'       THEN '00:05:00'
        WHEN 'SinAutoPardonDuration' THEN '365.00:00:00'
    END                                AS "Match?"
FROM "Settings"."GuildSettings"
WHERE "GuildId" = 111000111000111001
  AND "Type" IN ('XpTimeoutPeriod', 'SinAutoPardonDuration');

SELECT "Type", "Id", "GuildId"
FROM "Settings"."XpTrackedItems"
WHERE "GuildId" = 111000111000111001
ORDER BY "Type";

SELECT
    "ChannelId",
    "GuildId",
    "EventType",
    "Reason",
    "PreviouslyAllowed",
    "PreviouslyDenied",
    "EndTime" IS NOT NULL AS "HasEndTime"
FROM "Settings"."ChannelLocks"
WHERE "GuildId" = 111000111000111001;

SELECT
    "UserId",
    "GuildId",
    "EventType",
    "SinId" IS NOT NULL   AS "HasSinId",
    "EndTime" IS NOT NULL AS "HasEndTime"
FROM "Settings"."Mutes"
WHERE "GuildId" = 111000111000111001;

SELECT
    "RoleId",
    "GuildId",
    "RewardType",
    "RewardLevel",
    "RewardMessage"
FROM "Settings"."Rewards"
WHERE "GuildId" = 111000111000111001;

SELECT
    "ChannelId",
    "GuildId",
    "ChannelOption"                 AS "Migrated value",
    'AlwaysLog'                     AS "Expected value",
    "ChannelOption" = 'AlwaysLog'   AS "Match?"
FROM "Settings"."MessageLogChannelOverrides"
WHERE "GuildId" = 111000111000111001;

SELECT
    "ChannelId",
    "GuildId",
    "ChannelOption"                  AS "Migrated value",
    'NeverFilter'                    AS "Expected value",
    "ChannelOption" = 'NeverFilter'  AS "Match?"
FROM "Settings"."SpamFilterOverrides"
WHERE "GuildId" = 111000111000111001;

SELECT 'GuildSettings'             AS "Table",
       COUNT(*)                    AS "Rows",
       14                          AS "Expected",
       COUNT(*) = 14               AS "OK?"
FROM "Settings"."GuildSettings"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'XpTrackedItems', COUNT(*), 3, COUNT(*) = 3
FROM "Settings"."XpTrackedItems"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'ChannelLocks', COUNT(*), 1, COUNT(*) = 1
FROM "Settings"."ChannelLocks"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'Mutes', COUNT(*), 1, COUNT(*) = 1
FROM "Settings"."Mutes"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'Rewards', COUNT(*), 1, COUNT(*) = 1
FROM "Settings"."Rewards"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'MessageLogChannelOverrides', COUNT(*), 1, COUNT(*) = 1
FROM "Settings"."MessageLogChannelOverrides"
WHERE "GuildId" = 111000111000111001

UNION ALL

SELECT 'SpamFilterOverrides', COUNT(*), 1, COUNT(*) = 1
FROM "Settings"."SpamFilterOverrides"
WHERE "GuildId" = 111000111000111001

ORDER BY "Table";
