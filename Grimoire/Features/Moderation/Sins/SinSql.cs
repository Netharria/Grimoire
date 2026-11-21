// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>
///     The sin statements (spec 3.2, section 6). Pure: each builds a <see cref="Sql" /> value. Shared by every
///     moderation action that records a sin (3.2 Warn; 3.3, 3.4 and 3.7 as they're ported).
/// </summary>
public static class SinSql
{
    public const string InsertName = "Sins.Insert";
    public const string LatestBanName = "Sins.LatestBan";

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

    /// <summary>A row of <see cref="LatestBan" />, as Dapper reads it.</summary>
    public sealed record LatestBanRow(long Id, long? ModeratorId)
    {
        public LatestBan ToLatestBan() => new(new SinId(this.Id), DatabaseColumns.Actor(this.ModeratorId));
    }
}

/// <summary>The newest ban sin of a user: its id and who banned them.</summary>
public sealed record LatestBan(SinId Sin, ModerationActor BannedBy);
