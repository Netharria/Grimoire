// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The sin statements (spec 3.2, section 6). Pure: each builds a <see cref="Sql" /> value. Shared by every
///     moderation action that records a sin (3.2 Warn; 3.3, 3.4 and 3.7 as they're ported).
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

    /// <summary>A sin with its newest reason, its pardon and that pardon's newest reason (spec 3.6, section 6.1).</summary>
    private const string SinColumns = """
        s."Id", s."SinType" AS "Type", s."UserId", s."GuildId", s."ModeratorId" AS "ActorId", s."SinOn",
        r."Reason", p."ModeratorId" AS "PardonedBy", p."SetAt" AS "PardonedAt", pr."Reason" AS "PardonReason"
        """;

    /// <summary>Both history tables are keyed (SinId, SetAt), so "newest" has no tie.</summary>
    private const string SinJoins = """
        LEFT JOIN LATERAL (SELECT "Reason" FROM "SinReasonHistory"
                           WHERE "SinId" = s."Id" ORDER BY "SetAt" DESC LIMIT 1) r ON true
        LEFT JOIN "Pardons" p ON p."SinId" = s."Id"
        LEFT JOIN LATERAL (SELECT "Reason" FROM "PardonReasonHistory"
                           WHERE "SinId" = s."Id" ORDER BY "SetAt" DESC LIMIT 1) pr ON true
        """;

    /// <summary>
    ///     Records the sin, and its first reason when it has one, in one statement, so a failure leaves neither. Returns
    ///     the id the database assigned (DD-4). Run it with <c>Db.WriteReturning</c>: it is a write, never retried.
    /// </summary>
    /// <remarks>
    ///     <c>"SinType"</c> is an <c>integer</c> column (Q9's string discriminators covered only <c>XpHistory</c> and
    ///     <c>MessageHistory</c>), so the type goes as its number, not as <c>ToString()</c>.
    /// </remarks>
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
            """, new
        {
            sin.User,
            sin.Guild,
            Actor = DatabaseColumns.ActorColumn(sin.Actor),
            Type = (int)sin.Type,
            sin.At,
            Reason = sin.Reason.Map(reason => reason.Value).OrNull()
        });

    /// <summary>
    ///     The newest ban of a user in a guild, for the unban log (spec 3.3, MOD-42). A read, so it's retried. The id
    ///     breaks a tie between two bans at the same time.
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
    ///     the sin's mute is still in force (spec 3.6, section 6.1, OQ-4). A read, so it's retried.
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
    ///     A user's sins in a guild, oldest first, of one type or all (section 6.2). No window: the standing is decided
    ///     in one place (DD-1), and one user's sins in one guild are few.
    /// </summary>
    public static Sql ForUser(GuildId guild, UserId user, Option<SinType> type) =>
        Sql.Read(ForUserName, $"""
            SELECT {SinColumns}
            FROM "Sins" s
            {SinJoins}
            WHERE s."UserId" = @User AND s."GuildId" = @Guild AND (@Type::integer IS NULL OR s."SinType" = @Type)
            ORDER BY s."Id"
            """, new { User = user, Guild = guild, Type = type.Map(value => (int?)(int)value).IfNone((int?)null) });

    /// <summary>
    ///     A user's mute sins in a guild at or after <paramref name="since" />, oldest first, with their pardons, for the
    ///     spam escalation (spec 3.7, section 6.1). The standing still comes from <c>SinStanding.Of</c> (DD-1). Read
    ///     as <see cref="SinRow" />s, like <see cref="ForUser" />.
    /// </summary>
    public static Sql MutesSince(GuildId guild, UserId user, DateTimeOffset since) =>
        Sql.Read(MutesSinceName, $"""
            SELECT {SinColumns}
            FROM "Sins" s
            {SinJoins}
            WHERE s."UserId" = @User AND s."GuildId" = @Guild AND s."SinType" = @Type AND s."SinOn" >= @Since
            ORDER BY s."Id"
            """, new { User = user, Guild = guild, Type = (int)SinType.Mute, Since = since });

    /// <summary>The sins a moderator issued in a guild, counted by type, all time (Q34, section 6.3).</summary>
    public static Sql CountsByModerator(GuildId guild, ModeratorId moderator) =>
        Sql.Read(CountsByModeratorName, """
            SELECT "SinType" AS "Type", count(*)::integer AS "Count"
            FROM "Sins"
            WHERE "ModeratorId" = @Moderator AND "GuildId" = @Guild
            GROUP BY "SinType"
            """, new { Moderator = moderator, Guild = guild });

    /// <summary>
    ///     Pardons the sin, or adds a reason to its pardon (Q8), in one statement that also checks the guild (section
    ///     6.4). <c>FOR KEY SHARE</c> holds the sin against a concurrent /Forget; if the forget committed first, the
    ///     row is dropped and nothing is written. Always one row: run it with <c>Db.WriteReturning</c>.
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
            """, new { Sin = sin, Guild = guild, Moderator = moderator, Reason = reason.Value, At = at });

    /// <summary>Records a new reason for the sin, if it's in this guild (section 6.5). Always one row.</summary>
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
            """, new { Sin = sin, Guild = guild, Actor = DatabaseColumns.ActorColumn(actor), Reason = reason.Value, At = at });

    /// <summary>
    ///     Deletes the sin; its reasons, pardon, pardon reasons and published-message rows cascade (section 6.6). Run it
    ///     with <c>Db.Execute</c>: 0 rows means it was already gone.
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
            new(new SinId(this.Id), (SinType)this.Type, new UserId(unchecked((ulong)this.UserId)),
                new GuildId(unchecked((ulong)this.GuildId)), DatabaseColumns.Actor(this.ActorId), this.SinOn,
                this.Reason,
                from pardoner in this.PardonedBy
                from at in this.PardonedAt
                select new SinPardon(pardoner, at, this.PardonReason));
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
            new(new SinRow(this.Id, this.Type, this.UserId, this.GuildId, this.ActorId, this.SinOn, this.Reason,
                this.PardonedBy, this.PardonedAt, this.PardonReason).ToRecord(), this.LatestUsername, this.MuteInForce,
                this.Published);
    }

    /// <summary>A row of <see cref="CountsByModerator" />.</summary>
    public sealed record CountRow(int Type, int Count)
    {
        public (SinType Type, int Count) ToCount() => ((SinType)this.Type, this.Count);
    }

    /// <summary>A row of <see cref="Pardon" />: whether the sin was there, and whether this was its first pardon.</summary>
    public sealed record PardonRow(bool Found, bool First);

    /// <summary>A row of <see cref="LatestBan" />, as Dapper reads it.</summary>
    public sealed record LatestBanRow(long Id, long? ModeratorId)
    {
        public LatestBan ToLatestBan() => new(new SinId(this.Id), DatabaseColumns.Actor(this.ModeratorId));
    }
}

/// <summary>
///     A sin found in the invoker's guild (spec 3.6), with what the admin commands show and check: the user's newest
///     username, whether its mute is in force (OQ-4) and whether it was published (UX 5).
/// </summary>
public sealed record FoundSin(SinRecord Sin, Option<Username> Username, bool MuteInForce, bool Published)
{
    /// <summary>The newest username, or the mention when the user has no history (KI-33).</summary>
    public string ShownName => this.Username.Match(name => name.Value, () => ModerationEmbeds.Mention(this.Sin.User));
}

/// <summary>The newest ban sin of a user: its id and who banned them.</summary>
public sealed record LatestBan(SinId Sin, ModerationActor BannedBy);
