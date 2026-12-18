// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

#nullable disable

using Microsoft.EntityFrameworkCore.Migrations;

namespace Grimoire.Settings.Migrations;

/// <inheritdoc />
public partial class Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            "Settings");

        migrationBuilder.CreateTable(
            "ChannelLocks",
            schema: "Settings",
            columns: table => new
            {
                GuildId = table.Column<long>("bigint", nullable: false),
                SetAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                ChannelId = table.Column<long>("bigint", nullable: false),
                Reason = table.Column<string>("character varying(1000)", maxLength: 1000, nullable: true),
                PreviouslyAllowed = table.Column<long>("bigint", nullable: false),
                PreviouslyDenied = table.Column<long>("bigint", nullable: false),
                ModeratorId = table.Column<long>("bigint", nullable: false),
                EndTime = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                State = table.Column<string>("character varying(16)", maxLength: 16, nullable: false),
                ActivatedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                EndedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                RemovedBy = table.Column<long>("bigint", nullable: true),
                RemoveReason = table.Column<string>("character varying(1000)", maxLength: 1000, nullable: true),
                Attempts = table.Column<int>("integer", nullable: false, defaultValue: 0),
                NextAttemptAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                LastFailure = table.Column<string>("character varying(16)", maxLength: 16, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ChannelLocks", x => new { x.GuildId, x.ChannelId, x.SetAt });
                table.CheckConstraint("CK_ChannelLocks_Attempts", "\"Attempts\" >= 0");
                table.CheckConstraint("CK_ChannelLocks_LastFailure",
                    "\"LastFailure\" IN ('TargetGone', 'Refused', 'Defect')");
                table.CheckConstraint("CK_ChannelLocks_State",
                    "(\"State\" = 'Pending' AND \"ActivatedAt\" IS NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Active' AND \"ActivatedAt\" IS NOT NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Expired' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Removed' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NOT NULL)");
            });

        migrationBuilder.CreateTable(
            "GuildSettings",
            schema: "Settings",
            columns: table => new
            {
                GuildId = table.Column<long>("bigint", nullable: false),
                Document = table.Column<string>("character varying(32)", maxLength: 32, nullable: false),
                Version = table.Column<int>("integer", nullable: false),
                Value = table.Column<string>("jsonb", nullable: false),
                SetBy = table.Column<long>("bigint", nullable: false),
                SetAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GuildSettings", x => new { x.GuildId, x.Document, x.Version });
                table.CheckConstraint("CK_GuildSettings_Value", "jsonb_typeof(\"Value\") = 'object'");
                table.CheckConstraint("CK_GuildSettings_Version", "\"Version\" >= 1");
            });

        migrationBuilder.CreateTable(
            "Mutes",
            schema: "Settings",
            columns: table => new
            {
                SinId = table.Column<long>("bigint", nullable: false),
                UserId = table.Column<long>("bigint", nullable: false),
                MuteRoleId = table.Column<long>("bigint", nullable: true),
                GuildId = table.Column<long>("bigint", nullable: false),
                ModeratorId = table.Column<long>("bigint", nullable: true),
                SetAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                EndTime = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                State = table.Column<string>("character varying(16)", maxLength: 16, nullable: false),
                ActivatedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                EndedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                RemovedBy = table.Column<long>("bigint", nullable: true),
                RemoveReason = table.Column<string>("character varying(1000)", maxLength: 1000, nullable: true),
                Attempts = table.Column<int>("integer", nullable: false, defaultValue: 0),
                NextAttemptAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                LastFailure = table.Column<string>("character varying(16)", maxLength: 16, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Mutes", x => x.SinId);
                table.CheckConstraint("CK_Mutes_Attempts", "\"Attempts\" >= 0");
                table.CheckConstraint("CK_Mutes_LastFailure",
                    "\"LastFailure\" IN ('TargetGone', 'RoleGone', 'Refused', 'Defect')");
                table.CheckConstraint("CK_Mutes_State",
                    "(\"State\" = 'Pending' AND \"ActivatedAt\" IS NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Active' AND \"ActivatedAt\" IS NOT NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Expired' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Removed' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NOT NULL)");
            });

        migrationBuilder.CreateTable(
            "ThreadLocks",
            schema: "Settings",
            columns: table => new
            {
                GuildId = table.Column<long>("bigint", nullable: false),
                SetAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                ChannelId = table.Column<long>("bigint", nullable: false),
                Reason = table.Column<string>("character varying(1000)", maxLength: 1000, nullable: true),
                ModeratorId = table.Column<long>("bigint", nullable: false),
                EndTime = table.Column<DateTimeOffset>("timestamp with time zone", nullable: false),
                State = table.Column<string>("character varying(16)", maxLength: 16, nullable: false),
                ActivatedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                EndedAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                RemovedBy = table.Column<long>("bigint", nullable: true),
                RemoveReason = table.Column<string>("character varying(1000)", maxLength: 1000, nullable: true),
                Attempts = table.Column<int>("integer", nullable: false, defaultValue: 0),
                NextAttemptAt = table.Column<DateTimeOffset>("timestamp with time zone", nullable: true),
                LastFailure = table.Column<string>("character varying(16)", maxLength: 16, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ThreadLocks", x => new { x.GuildId, x.ChannelId, x.SetAt });
                table.CheckConstraint("CK_ThreadLocks_Attempts", "\"Attempts\" >= 0");
                table.CheckConstraint("CK_ThreadLocks_LastFailure", "\"LastFailure\" IN ('TargetGone')");
                table.CheckConstraint("CK_ThreadLocks_State",
                    "(\"State\" = 'Pending' AND \"ActivatedAt\" IS NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Active' AND \"ActivatedAt\" IS NOT NULL AND \"EndedAt\" IS NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Expired' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NULL AND \"RemoveReason\" IS NULL)\nOR (\"State\" = 'Removed' AND \"EndedAt\" IS NOT NULL AND \"RemovedBy\" IS NOT NULL)");
            });

        migrationBuilder.CreateIndex(
            "IX_ChannelLocks_EndTime",
            schema: "Settings",
            table: "ChannelLocks",
            column: "EndTime",
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.CreateIndex(
            "IX_ChannelLocks_InForce",
            schema: "Settings",
            table: "ChannelLocks",
            columns: ["GuildId", "ChannelId"],
            unique: true,
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.CreateIndex(
            "IX_Mutes_EndTime",
            schema: "Settings",
            table: "Mutes",
            column: "EndTime",
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.CreateIndex(
            "IX_Mutes_InForce",
            schema: "Settings",
            table: "Mutes",
            columns: ["GuildId", "UserId"],
            unique: true,
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.CreateIndex(
            "IX_ThreadLocks_EndTime",
            schema: "Settings",
            table: "ThreadLocks",
            column: "EndTime",
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.CreateIndex(
            "IX_ThreadLocks_InForce",
            schema: "Settings",
            table: "ThreadLocks",
            columns: ["GuildId", "ChannelId"],
            unique: true,
            filter: "\"State\" IN ('Pending', 'Active')");

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('Guilds', 'GuildLevelSettings', 'GuildUserLogSettings', 'GuildModerationSettings', 'GuildMessageLogSettings', 'GuildCommandsSettings')) = 6 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'Modules', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT gu."Id"::bigint AS "GuildId", l."ModuleEnabled" AS leveling, u."ModuleEnabled" AS userlog,
                                                  mo."ModuleEnabled" AS moderation, mo."AntiSpamEnabled" AS antispam,
                                                  ml."ModuleEnabled" AS messagelog, c."ModuleEnabled" AS commands
                                           FROM public."Guilds" gu
                                           LEFT JOIN public."GuildLevelSettings" l ON l."GuildId" = gu."Id"
                                           LEFT JOIN public."GuildUserLogSettings" u ON u."GuildId" = gu."Id"
                                           LEFT JOIN public."GuildModerationSettings" mo ON mo."GuildId" = gu."Id"
                                           LEFT JOIN public."GuildMessageLogSettings" ml ON ml."GuildId" = gu."Id"
                                           LEFT JOIN public."GuildCommandsSettings" c ON c."GuildId" = gu."Id") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'Leveling', NULLIF(g.leveling, false),
                                         'UserLog', NULLIF(g.userlog, false),
                                         'Moderation', NULLIF(g.moderation, false),
                                         'MessageLog', NULLIF(g.messagelog, false),
                                         'Commands', NULLIF(g.commands, false),
                                         'AntiSpam', NULLIF(g.antispam, false))) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('Guilds')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'General', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT "Id"::bigint AS "GuildId", * FROM public."Guilds") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'ModerationLogChannel', "ModChannelLog"::bigint::text,
                                         'UserCommandChannel', "UserCommandChannelId"::bigint::text)) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('GuildLevelSettings')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'Leveling', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT "GuildId"::bigint AS "GuildId", "TextTime", "Base", "Modifier", "Amount", "LevelChannelLogId" FROM public."GuildLevelSettings") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'XpTimeoutSeconds', NULLIF(extract(epoch FROM g."TextTime")::bigint, 180),
                                         'LevelScalingBase', NULLIF(g."Base", 15),
                                         'LevelScalingModifier', NULLIF(g."Modifier", 50),
                                         'XpGainAmount', NULLIF(g."Amount", 5),
                                         'LogChannel', g."LevelChannelLogId"::bigint::text)) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('GuildMessageLogSettings')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'MessageLog', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT "GuildId"::bigint AS "GuildId", "DeleteChannelLogId", "BulkDeleteChannelLogId", "EditChannelLogId" FROM public."GuildMessageLogSettings") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'DeleteLogChannel', g."DeleteChannelLogId"::bigint::text,
                                         'BulkDeleteLogChannel', g."BulkDeleteChannelLogId"::bigint::text,
                                         'EditLogChannel', g."EditChannelLogId"::bigint::text)) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('GuildModerationSettings')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'Moderation', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT "GuildId"::bigint AS "GuildId", "PublicBanLog", "AutoPardonAfter", "MuteRole" FROM public."GuildModerationSettings") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'PublicModerationLogChannel', g."PublicBanLog"::bigint::text,
                                         'AutoPardonAfterSeconds', NULLIF(extract(epoch FROM g."AutoPardonAfter")::bigint, 946080000),
                                         'MuteRole', g."MuteRole"::bigint::text)) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('GuildUserLogSettings')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT g."GuildId", 'UserLog', 1, d.doc, 0, '0001-01-01T00:00:00Z'
                                     FROM (SELECT "GuildId"::bigint AS "GuildId", "JoinChannelLogId", "LeaveChannelLogId", "UsernameChannelLogId", "NicknameChannelLogId", "AvatarChannelLogId" FROM public."GuildUserLogSettings") g
                                     CROSS JOIN LATERAL (SELECT jsonb_strip_nulls(jsonb_build_object(
                                         'JoinLogChannel', g."JoinChannelLogId"::bigint::text,
                                         'LeaveLogChannel', g."LeaveChannelLogId"::bigint::text,
                                         'UsernameLogChannel', g."UsernameChannelLogId"::bigint::text,
                                         'NicknameLogChannel', g."NicknameChannelLogId"::bigint::text,
                                         'AvatarLogChannel', g."AvatarChannelLogId"::bigint::text)) AS doc) d
                                     WHERE d.doc <> '{}'::jsonb;
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('Rewards')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT r."GuildId"::bigint, 'Rewards', 1,
                                         jsonb_build_object('Roles', jsonb_object_agg(r."RoleId"::bigint::text,
                                             jsonb_strip_nulls(jsonb_build_object(
                                                 'Level', GREATEST(r."RewardLevel", 1),
                                                 'Message', r."RewardMessage")))),
                                         0, '0001-01-01T00:00:00Z'
                                     FROM public."Rewards" r
                                     GROUP BY r."GuildId";
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public'
                                       AND tablename IN ('IgnoredChannels', 'IgnoredMembers', 'IgnoredRoles')) = 3 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT t."GuildId"::bigint, 'XpExclusions', 1, jsonb_object_agg(t.kind, t.ids),
                                         0, '0001-01-01T00:00:00Z'
                                     FROM (
                                         SELECT i."GuildId", i.kind,
                                             CASE i.kind
                                                 WHEN 'Channels' THEN jsonb_object_agg(i.id::bigint::text, 'NeverEarn')
                                                 ELSE jsonb_agg(i.id::bigint::text ORDER BY i.id)
                                             END AS ids
                                         FROM (SELECT "GuildId", 'Channels' AS kind, "ChannelId" AS id FROM public."IgnoredChannels"
                                               UNION ALL SELECT "GuildId", 'Members', "UserId" FROM public."IgnoredMembers"
                                               UNION ALL SELECT "GuildId", 'Roles', "RoleId" FROM public."IgnoredRoles") AS i
                                         GROUP BY i."GuildId", i.kind) AS t
                                     GROUP BY t."GuildId";
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('MessagesLogChannelOverrides')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT "GuildId"::bigint, 'MessageLogOverrides', 1,
                                         jsonb_build_object('Channels', jsonb_object_agg("ChannelId"::bigint::text,
                                             CASE "ChannelOption" WHEN 0 THEN 'AlwaysLog' ELSE 'NeverLog' END)),
                                         0, '0001-01-01T00:00:00Z'
                                     FROM public."MessagesLogChannelOverrides"
                                     WHERE "ChannelOption" IN (0, 1)
                                     GROUP BY "GuildId";
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('SpamFilterOverrides')) = 1 THEN
                                     INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                     SELECT "GuildId"::bigint, 'SpamFilterOverrides', 1,
                                         jsonb_build_object('Channels', jsonb_object_agg("ChannelId"::bigint::text,
                                             CASE "ChannelOption" WHEN 0 THEN 'AlwaysFilter' ELSE 'NeverFilter' END)),
                                         0, '0001-01-01T00:00:00Z'
                                     FROM public."SpamFilterOverrides"
                                     WHERE "ChannelOption" IN (0, 1)
                                     GROUP BY "GuildId";
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('Locks')) = 1 THEN
                                     INSERT INTO "Settings"."ChannelLocks"
                                         ("GuildId", "ChannelId", "Reason", "ModeratorId", "SetAt", "EndTime",
                                          "PreviouslyAllowed", "PreviouslyDenied", "State", "ActivatedAt")
                                     SELECT "GuildId", "ChannelId", NULLIF("Reason", ''), COALESCE("ModeratorId", 0),
                                         '0001-01-01T00:00:00Z', "EndTime", "PreviouslyAllowed", "PreviouslyDenied",
                                         'Active', '0001-01-01T00:00:00Z'
                                     FROM public."Locks";
                                 END IF;
                             END $$;
                             """);

        migrationBuilder.Sql("""
                             DO $$
                             BEGIN
                                 IF (SELECT count(*) FROM pg_tables
                                     WHERE schemaname = 'public' AND tablename IN ('Mutes', 'Sins', 'GuildModerationSettings')) = 3 THEN
                                     INSERT INTO "Settings"."Mutes"
                                         ("GuildId", "UserId", "SinId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State",
                                          "ActivatedAt")
                                     SELECT m."GuildId", m."UserId", m."SinId", ms."MuteRole",
                                         COALESCE(s."ModeratorId", 0), COALESCE(s."SinOn", '0001-01-01T00:00:00Z'), m."EndTime",
                                         'Active', COALESCE(s."SinOn", '0001-01-01T00:00:00Z')
                                     FROM public."Mutes" m
                                     LEFT JOIN public."Sins" s ON s."Id" = m."SinId"
                                     LEFT JOIN public."GuildModerationSettings" ms ON ms."GuildId" = m."GuildId";
                                 END IF;
                             END $$;
                             """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            "ChannelLocks",
            "Settings");

        migrationBuilder.DropTable(
            "GuildSettings",
            "Settings");

        migrationBuilder.DropTable(
            "Mutes",
            "Settings");

        migrationBuilder.DropTable(
            "ThreadLocks",
            "Settings");
    }
}
