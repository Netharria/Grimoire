// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The sin statements. Pure: each builds a <see cref="Sql" /> value. Shared by every moderation action that records
///     or reads a sin.
/// </summary>
public static class SinSql
{
    public const string InsertName = "Sins.Insert";
    public const string LatestBanName = "Sins.LatestBan";
    public const string FindName = "Sins.Find";
    public const string ForUserName = "Sins.ForUser";
    public const string MutesSinceName = "Sins.MutesSince";
    public const string CountsByModeratorName = "Sins.CountsByModerator";
    public const string PardonName = "Sins.Pardon";
    public const string AddReasonName = "Sins.AddReason";
    public const string ForgetName = "Sins.Forget";

    /// <summary>A sin with its newest reason, its pardon and that pardon's newest reason.</summary>
    private const string SinColumns = """
                                      s."Id", s."SinType" AS "Type", s."UserId", s."GuildId", s."ModeratorId" AS "ActorId", s."SinOn",
                                      r."Reason", p."ModeratorId" AS "PardonedBy", p."SetAt" AS "PardonedAt", pr."Reason" AS "PardonReason"
                                      """;

    /// <summary>Joins a sin's newest reason, its pardon and the pardon's newest reason, by <c>"SetAt"</c>.</summary>
    private const string SinJoins = """
                                    LEFT JOIN LATERAL (SELECT "Reason" FROM "SinReasonHistory"
                                                       WHERE "SinId" = s."Id" ORDER BY "SetAt" DESC LIMIT 1) r ON true
                                    LEFT JOIN "Pardons" p ON p."SinId" = s."Id"
                                    LEFT JOIN LATERAL (SELECT "Reason" FROM "PardonReasonHistory"
                                                       WHERE "SinId" = s."Id" ORDER BY "SetAt" DESC LIMIT 1) pr ON true
                                    """;

    /// <summary>
    ///     Records the sin, and its first reason when it has one, in one statement: a failure leaves neither. Returns
    ///     the id the database assigned. Run it with <c>Db.WriteReturning</c>: it is a write, never retried. The type
    ///     is sent as its number.
    /// </summary>
    public static Sql Insert(NewSin sin) =>
        Sql.Write(InsertName, """
                              WITH sin AS (
                                  INSERT INTO "Sins" ("UserId", "GuildId", "ModeratorId", "SinType", "SinOn")
                                  VALUES (@User, @Guild, @Actor, @Type, @At)
                                  RETURNING "Id"
                              ), reason AS (
                                  INSERT INTO "SinReasonHistory" ("SinId", "SetAt", "ModeratorId", "Reason")
                                  SELECT "Id", @At, @Actor, @Reason FROM sin
                                  WHERE @Reason::text IS NOT NULL
                              )
                              SELECT "Id" FROM sin
                              """,
            new
            {
                sin.User,
                sin.Guild,
                Actor = DatabaseColumns.ActorColumn(sin.Actor),
                Type = (int)sin.Type,
                sin.At,
                Reason = sin.Reason.Map(reason => reason.Value).OrNull()
            });

    /// <summary>
    ///     The newest ban of a user in a guild, for the unban log. A read, so it's retried. The id breaks a tie between
    ///     two bans at the same time.
    /// </summary>
    public static Sql LatestBan(GuildId guild, UserId user) =>
        Sql.Read(LatestBanName, """
                                SELECT "Id", "ModeratorId"
                                FROM "Sins"
                                WHERE "GuildId" = @Guild AND "UserId" = @User AND "SinType" = @Type
                                ORDER BY "SinOn" DESC, "Id" DESC
                                LIMIT 1
                                """, new { Guild = guild, User = user, Type = (int)SinType.Ban });

    /// <summary>
    ///     One sin of this guild, with what the admin commands show and check: the user's newest username and whether
    ///     the sin's mute is still in force, and whether it was published. A read, so it's retried.
    /// </summary>
    public static Sql Find(GuildId guild, SinId sin) =>
        Sql.Read(FindName, $"""
                            SELECT {SinColumns},
                                   u."Username" AS "LatestUsername",
                                   EXISTS (SELECT 1 FROM "Settings"."Mutes" m
                                           WHERE m."SinId" = s."Id" AND m."State" IN ('Pending', 'Active')) AS "MuteInForce",
                                   EXISTS (SELECT 1 FROM "PublishedMessages" pm WHERE pm."SinId" = s."Id") AS "Published"
                            FROM "Sins" s
                            {SinJoins}
                            LEFT JOIN LATERAL (SELECT "Username" FROM "UsernameHistory"
                                               WHERE "UserId" = s."UserId" ORDER BY "Timestamp" DESC LIMIT 1) u ON true
                            WHERE s."Id" = @Sin AND s."GuildId" = @Guild
                            """, new { Sin = sin, Guild = guild });

    /// <summary>
    ///     A user's sins in a guild, oldest first, of one type or all, with no time window.
    /// </summary>
    public static Sql ForUser(GuildId guild, UserId user, Option<SinType> type) =>
        Sql.Read(ForUserName, $"""
                               SELECT {SinColumns}
                               FROM "Sins" s
                               {SinJoins}
                               WHERE s."UserId" = @User AND s."GuildId" = @Guild AND (@Type::integer IS NULL OR s."SinType" = @Type)
                               ORDER BY s."Id"
                               """,
            new { User = user, Guild = guild, Type = type.Map(value => (int?)(int)value).IfNone((int?)null) });

    /// <summary>
    ///     A user's mute sins in a guild at or after <paramref name="since" />, oldest first, with their pardons, for
    ///     the spam escalation. The standing comes from <c>SinStanding.Of</c>, not from this query. Read as
    ///     <see cref="SinRow" />s, like <see cref="ForUser" />.
    /// </summary>
    public static Sql MutesSince(GuildId guild, UserId user, DateTimeOffset since) =>
        Sql.Read(MutesSinceName, $"""
                                  SELECT {SinColumns}
                                  FROM "Sins" s
                                  {SinJoins}
                                  WHERE s."UserId" = @User AND s."GuildId" = @Guild AND s."SinType" = @Type AND s."SinOn" >= @Since
                                  ORDER BY s."Id"
                                  """, new { User = user, Guild = guild, Type = (int)SinType.Mute, Since = since });

    /// <summary>The sins a moderator issued in a guild, counted by type, all time.</summary>
    public static Sql CountsByModerator(GuildId guild, ModeratorId moderator) =>
        Sql.Read(CountsByModeratorName, """
                                        SELECT "SinType" AS "Type", count(*)::integer AS "Count"
                                        FROM "Sins"
                                        WHERE "ModeratorId" = @Moderator AND "GuildId" = @Guild
                                        GROUP BY "SinType"
                                        """, new { Moderator = moderator, Guild = guild });

    /// <summary>
    ///     Pardons the sin, or adds a reason to its pardon, in one statement that also checks the guild.
    ///     <c>FOR KEY SHARE</c> holds the sin against a concurrent /Forget; if the forget committed first, the row is
    ///     dropped and nothing is written. Always one row: run it with <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql Pardon(GuildId guild, SinId sin, ModeratorId moderator, ModerationReason reason,
        DateTimeOffset at) =>
        Sql.Write(PardonName, """
                              WITH sin AS (
                                  SELECT "Id" FROM "Sins" WHERE "Id" = @Sin AND "GuildId" = @Guild FOR KEY SHARE
                              ), pardon AS (
                                  INSERT INTO "Pardons" ("SinId", "ModeratorId", "SetAt")
                                  SELECT "Id", @Moderator, @At FROM sin
                                  ON CONFLICT ("SinId") DO NOTHING
                                  RETURNING "SinId"
                              ), reason AS (
                                  INSERT INTO "PardonReasonHistory" ("SinId", "SetAt", "Reason", "ModeratorId")
                                  SELECT "Id", @At, @Reason, @Moderator FROM sin
                                  ON CONFLICT DO NOTHING
                              )
                              SELECT EXISTS (SELECT 1 FROM sin) AS "Found", EXISTS (SELECT 1 FROM pardon) AS "First"
                              """, new
        {
            Sin = sin,
            Guild = guild,
            Moderator = moderator,
            Reason = reason.Value,
            At = at
        });

    /// <summary>Records a new reason for the sin, if it's in this guild. Always one row.</summary>
    public static Sql AddReason(GuildId guild, SinId sin, ModerationActor actor, ModerationReason reason,
        DateTimeOffset at) =>
        Sql.Write(AddReasonName, """
                                 WITH sin AS (
                                     SELECT "Id" FROM "Sins" WHERE "Id" = @Sin AND "GuildId" = @Guild FOR KEY SHARE
                                 ), added AS (
                                     INSERT INTO "SinReasonHistory" ("SinId", "SetAt", "ModeratorId", "Reason")
                                     SELECT "Id", @At, @Actor, @Reason FROM sin
                                     ON CONFLICT DO NOTHING
                                 )
                                 SELECT EXISTS (SELECT 1 FROM sin)
                                 """,
            new
            {
                Sin = sin,
                Guild = guild,
                Actor = DatabaseColumns.ActorColumn(actor),
                Reason = reason.Value,
                At = at
            });

    /// <summary>
    ///     Deletes the sin; its reasons, pardon, pardon reasons and published-message rows cascade. Run it with
    ///     <c>Db.Execute</c>: 0 rows means it was already gone.
    /// </summary>
    public static Sql Forget(GuildId guild, SinId sin) =>
        Sql.Write(ForgetName, """
                              DELETE FROM "Sins" WHERE "Id" = @Sin AND "GuildId" = @Guild
                              """, new { Sin = sin, Guild = guild });

    /// <summary>A row of <see cref="ForUser" />, as Dapper reads it.</summary>
    public sealed record SinRow(
        long Id,
        int Type,
        long UserId,
        long GuildId,
        long? ActorId,
        DateTimeOffset SinOn,
        Option<ModerationReason> Reason,
        Option<ModeratorId> PardonedBy,
        Option<DateTimeOffset> PardonedAt,
        Option<ModerationReason> PardonReason)
    {
        public SinRecord ToRecord() =>
            new(new SinId(Id), (SinType)Type, new UserId(unchecked((ulong)UserId)),
                new GuildId(unchecked((ulong)GuildId)), DatabaseColumns.Actor(ActorId), SinOn,
                Reason,
                from pardoner in PardonedBy
                from at in PardonedAt
                select new SinPardon(pardoner, at, PardonReason));
    }

    /// <summary>A row of <see cref="Find" />, as Dapper reads it.</summary>
    public sealed record FoundRow(
        long Id,
        int Type,
        long UserId,
        long GuildId,
        long? ActorId,
        DateTimeOffset SinOn,
        Option<ModerationReason> Reason,
        Option<ModeratorId> PardonedBy,
        Option<DateTimeOffset> PardonedAt,
        Option<ModerationReason> PardonReason,
        Option<Username> LatestUsername,
        bool MuteInForce,
        bool Published)
    {
        public FoundSin ToFound() =>
            new(new SinRow(Id, Type, UserId, GuildId, ActorId, SinOn, Reason,
                    PardonedBy, PardonedAt, PardonReason).ToRecord(), LatestUsername, MuteInForce,
                Published);
    }

    /// <summary>A row of <see cref="CountsByModerator" />.</summary>
    public sealed record CountRow(int Type, int Count)
    {
        public (SinType Type, int Count) ToCount() => ((SinType)Type, Count);
    }

    /// <summary>A row of <see cref="Pardon" />: whether the sin was there, and whether this was its first pardon.</summary>
    public sealed record PardonRow(bool Found, bool First);

    /// <summary>A row of <see cref="LatestBan" />, as Dapper reads it.</summary>
    public sealed record LatestBanRow(long Id, long? ModeratorId)
    {
        public LatestBan ToLatestBan() => new(new SinId(Id), DatabaseColumns.Actor(ModeratorId));
    }
}

/// <summary>
///     A sin found in the invoker's guild, with what the admin commands show and check: the user's newest username,
///     whether its mute is in force and whether it was published.
/// </summary>
public sealed record FoundSin(SinRecord Sin, Option<Username> Username, bool MuteInForce, bool Published)
{
    /// <summary>The newest username, or the mention when the user has no history.</summary>
    public string ShownName => Username.Match(name => name.Value, () => MentionText.Of(Sin.User));
}

/// <summary>The newest ban sin of a user: its id and who banned them.</summary>
public sealed record LatestBan(SinId Sin, ModerationActor BannedBy);
