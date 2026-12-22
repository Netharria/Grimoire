// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Test reads of the moderation tables, for what no production statement reads back: whole tables, counts, and
///     columns as stored.
/// </summary>
internal static class ModerationRows
{
    private const string MuteColumns = """
                                       "SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State", "ActivatedAt",
                                       "EndedAt", "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
                                       """;

    private const string LockColumns = """
                                       "GuildId", "ChannelId", "SetAt", "Reason", "ModeratorId", "EndTime", "State", "ActivatedAt", "EndedAt",
                                       "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
                                       """;

    /// <summary>Every mute, by when it was set.</summary>
    public static Sql Mutes =>
        Sql.Read("Test.Mutes.All", $"""SELECT {MuteColumns} FROM "Settings"."Mutes" ORDER BY "SetAt", "SinId" """);

    /// <summary>Every channel lock, by when it was set.</summary>
    public static Sql ChannelLocks =>
        Sql.Read("Test.ChannelLocks.All", $"""
                                           SELECT {LockColumns}, "PreviouslyAllowed", "PreviouslyDenied"
                                           FROM "Settings"."ChannelLocks" ORDER BY "SetAt"
                                           """);

    /// <summary>Every thread lock, by when it was set.</summary>
    public static Sql ThreadLocks =>
        Sql.Read("Test.ThreadLocks.All", $"""SELECT {LockColumns} FROM "Settings"."ThreadLocks" ORDER BY "SetAt" """);

    /// <summary>Every sin as stored, by id.</summary>
    public static Sql Sins =>
        Sql.Read("Test.Sins.All", """
                                  SELECT "Id", "SinType" AS "TypeNumber", "UserId", "GuildId", "ModeratorId", "SinOn"
                                  FROM "Sins" ORDER BY "Id"
                                  """);

    /// <summary>Every sin reason as stored, by sin and time.</summary>
    public static Sql SinReasons =>
        Sql.Read("Test.SinReasonHistory.All", """
                                              SELECT "SinId", "Reason", "ModeratorId", "SetAt"
                                              FROM "SinReasonHistory" ORDER BY "SinId", "SetAt"
                                              """);

    /// <summary>Every pardon as stored, by sin.</summary>
    public static Sql Pardons =>
        Sql.Read("Test.Pardons.All", """SELECT "SinId", "ModeratorId", "SetAt" FROM "Pardons" ORDER BY "SinId" """);

    /// <summary>Every pardon reason as stored, by sin and time.</summary>
    public static Sql PardonReasons =>
        Sql.Read("Test.PardonReasonHistory.All", """
                                                 SELECT "SinId", "Reason", "ModeratorId", "SetAt"
                                                 FROM "PardonReasonHistory" ORDER BY "SinId", "SetAt"
                                                 """);

    /// <summary>How many rows each moderation table holds.</summary>
    public static Sql Counts =>
        Sql.Read("Test.Moderation.Counts", """
                                           SELECT (SELECT count(*) FROM "Sins") AS "Sins",
                                                  (SELECT count(*) FROM "SinReasonHistory") AS "SinReasons",
                                                  (SELECT count(*) FROM "Pardons") AS "Pardons",
                                                  (SELECT count(*) FROM "PardonReasonHistory") AS "PardonReasons",
                                                  (SELECT count(*) FROM "PublishedMessages") AS "Published",
                                                  (SELECT count(*) FROM "Settings"."Mutes") AS "Mutes"
                                           """);

    /// <summary>Every mute, as the domain reads it.</summary>
    public static async Task<Seq<Mute>> AllMutes(this DatabaseTestEnv rows)
        => (await rows.Query<MuteSql.MuteRecord>(Mutes)).Map(row => row.ToMute());

    /// <summary>Every channel lock, as the domain reads it.</summary>
    public static async Task<Seq<ChannelLock>> AllChannelLocks(this DatabaseTestEnv rows)
        => (await rows.Query<LockSql.ChannelLockRecord>(ChannelLocks)).Map(row => row.ToLock());

    /// <summary>Every thread lock, as the domain reads it.</summary>
    public static async Task<Seq<ThreadLock>> AllThreadLocks(this DatabaseTestEnv rows)
        => (await rows.Query<LockSql.ThreadLockRecord>(ThreadLocks)).Map(row => row.ToLock());

    /// <summary>How many rows each moderation table holds.</summary>
    public static Task<TableCounts> CountsAsync(this DatabaseTestEnv rows) => rows.Single<TableCounts>(Counts);

    /// <summary>A sin as stored: the type as its number, the system as no moderator.</summary>
    public sealed record StoredSin(long Id, int TypeNumber, long UserId, long GuildId, long? ModeratorId,
        DateTimeOffset SinOn)
    {
        public SinId SinId => new(Id);
        public SinType Type => (SinType)TypeNumber;
        public ModerationActor Actor => ActorOf(ModeratorId);
    }

    /// <summary>A sin's or a pardon's reason as stored.</summary>
    public sealed record StoredReason(long SinId, string Reason, long? ModeratorId, DateTimeOffset SetAt)
    {
        public ModerationActor Actor => ActorOf(ModeratorId);
    }

    /// <summary>A pardon as stored.</summary>
    public sealed record StoredPardon(long SinId, long ModeratorId, DateTimeOffset SetAt)
    {
        public ModeratorId Moderator => new((ulong)ModeratorId);
    }

    /// <summary>The row counts of the moderation tables.</summary>
    public sealed record TableCounts(long Sins, long SinReasons, long Pardons, long PardonReasons, long Published,
        long Mutes);

    private static ModerationActor ActorOf(long? moderator)
        => moderator is { } id
            ? new ModerationActor.Moderator(new ModeratorId((ulong)id))
            : new ModerationActor.System();
}
