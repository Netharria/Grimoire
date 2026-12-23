// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>
///     The user history statements. Pure: each builds a <see cref="Sql" /> value. Every insert writes a value only when
///     the newest stored one differs.
/// </summary>
public static class UserLogSql
{
    public const string LatestName = "UserLog.Latest";
    public const string LatestOfName = "UserLog.LatestOf";
    public const string LockName = "UserLog.Lock";
    public const string RecordName = "UserLog.Record";
    public const string RecordManyName = "UserLog.RecordMany";
    public const string UnnamedName = "UserLog.Unnamed";
    public const string RecordUsernameName = "UserLog.RecordUsername";
    public const string UsernamesName = "UserLog.Usernames";
    public const string DisplayNamesName = "UserLog.DisplayNames";

    private const string LatestColumns = """
                                         (SELECT h."Username" FROM "UsernameHistory" h
                                          WHERE h."UserId" = u."UserId" ORDER BY h."Timestamp" DESC LIMIT 1) AS "Username",
                                         COALESCE(d."Found", false) AS "HasDisplayName",
                                         d."DisplayName",
                                         (SELECT a."FileName" FROM "Avatars" a
                                          WHERE a."UserId" = u."UserId" AND a."GuildId" = @Guild ORDER BY a."Timestamp" DESC LIMIT 1) AS "Avatar"
                                         """;

    private const string DisplayNameJoin = """
                                           LEFT JOIN LATERAL (SELECT true AS "Found", n."DisplayName" FROM "ServerDisplayNameHistory" n
                                                              WHERE n."UserId" = u."UserId" AND n."GuildId" = @Guild
                                                              ORDER BY n."Timestamp" DESC LIMIT 1) d ON true
                                           """;

    /// <summary>The member's newest username, display name and avatar: always one row.</summary>
    public static Sql Latest(GuildId guild, UserId user) =>
        Sql.Read(LatestName, $"""
                              SELECT {LatestColumns}
                              FROM (SELECT @User::bigint AS "UserId") u
                              {DisplayNameJoin}
                              """, new { Guild = guild, User = user });

    /// <summary>The same for many members of one guild, one row each, for a streamed fold.</summary>
    public static Sql LatestOf(GuildId guild, Seq<UserId> users) =>
        Sql.Read(LatestOfName, $"""
                                SELECT u."UserId" AS "Id", {LatestColumns}
                                FROM unnest(@Users::bigint[]) AS u("UserId")
                                {DisplayNameJoin}
                                """, new { Guild = guild, Users = DatabaseColumns.Ids(users) });

    /// <summary>
    ///     Takes the user's history lock until the transaction ends. Run it first in the transaction.
    /// </summary>
    public static Sql Lock(UserId user) =>
        Sql.Write(LockName, """SELECT pg_advisory_xact_lock(@User::bigint)""", new { User = user });

    /// <summary>Records the member's values for <paramref name="fields" />, each only if it differs from the newest.</summary>
    public static Sql Record(MemberProfile profile, Seq<ProfileField> fields, DateTimeOffset at) =>
        Sql.Write(RecordName, """
                              WITH username AS (
                                  INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp")
                                  SELECT @User, @Username, @At
                                  WHERE @WriteUsername
                                    AND @Username::text IS DISTINCT FROM (SELECT h."Username" FROM "UsernameHistory" h
                                                                           WHERE h."UserId" = @User
                                                                           ORDER BY h."Timestamp" DESC LIMIT 1)
                                  ON CONFLICT DO NOTHING
                              ), display_name AS (
                                  INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "DisplayName", "Timestamp")
                                  SELECT @User, @Guild, @DisplayName, @At
                                  WHERE @WriteDisplayName
                                    AND @DisplayName::text IS DISTINCT FROM (SELECT n."DisplayName" FROM "ServerDisplayNameHistory" n
                                                                              WHERE n."UserId" = @User AND n."GuildId" = @Guild
                                                                              ORDER BY n."Timestamp" DESC LIMIT 1)
                                  ON CONFLICT DO NOTHING
                              ), avatar AS (
                                  INSERT INTO "Avatars" ("UserId", "GuildId", "FileName", "Timestamp")
                                  SELECT @User, @Guild, @Avatar, @At
                                  WHERE @WriteAvatar
                                    AND @Avatar::text IS DISTINCT FROM (SELECT a."FileName" FROM "Avatars" a
                                                                         WHERE a."UserId" = @User AND a."GuildId" = @Guild
                                                                         ORDER BY a."Timestamp" DESC LIMIT 1)
                                  ON CONFLICT DO NOTHING
                              )
                              SELECT 1
                              """, new
        {
            profile.Guild,
            profile.User,
            profile.Username,
            profile.DisplayName,
            profile.Avatar,
            WriteUsername = fields.Exists(field => field == ProfileField.Username),
            WriteDisplayName = fields.Exists(field => field == ProfileField.DisplayName),
            WriteAvatar = fields.Exists(field => field == ProfileField.Avatar),
            At = StoredTime.Of(at)
        });

    /// <summary>
    ///     Up to <paramref name="batch" /> users ranked on a leaderboard or counted using a custom command, with no
    ///     stored username and an id above <paramref name="after" />, in id order.
    /// </summary>
    public static Sql Unnamed(UserId after, int batch) =>
        Sql.Read(UnnamedName, """
                              SELECT k."UserId"
                              FROM (SELECT v."UserId" FROM leaderboard_view v WHERE v."UserId" > @After
                                    UNION
                                    SELECT c."UserId" FROM "CustomCommandUsages" c WHERE c."UserId" > @After) k
                              WHERE NOT EXISTS (SELECT 1 FROM "UsernameHistory" u WHERE u."UserId" = k."UserId")
                              ORDER BY k."UserId"
                              LIMIT @Batch
                              """, new { After = after, Batch = batch });

    /// <summary>
    ///     Records the user's username unless it's their newest already. Returns how many rows it wrote. Run it after
    ///     <see cref="Lock" />, in the same transaction.
    /// </summary>
    public static Sql RecordUsername(UserId user, Username username, DateTimeOffset at) =>
        Sql.Write(RecordUsernameName, """
                                      INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp")
                                      SELECT @User, @Username, @At
                                      WHERE @Username::text IS DISTINCT FROM (SELECT h."Username" FROM "UsernameHistory" h
                                                                             WHERE h."UserId" = @User
                                                                             ORDER BY h."Timestamp" DESC LIMIT 1)
                                      ON CONFLICT DO NOTHING
                                      """,
            new { User = user, Username = username.Value, At = StoredTime.Of(at) });

    /// <summary>
    ///     Records many members of one guild at once, each value only if it differs from the newest. Returns how many
    ///     rows each table got: run it with <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql RecordMany(GuildId guild, Seq<(MemberProfile Profile, Seq<ProfileField> Fields)> writes,
        DateTimeOffset at)
    {
        var usernames = writes.Filter(write => write.Fields.Exists(field => field == ProfileField.Username))
            .Map(write => write.Profile);
        var displayNames = writes.Filter(write => write.Fields.Exists(field => field == ProfileField.DisplayName))
            .Map(write => write.Profile);
        var avatars = writes.Filter(write => write.Fields.Exists(field => field == ProfileField.Avatar))
            .Map(write => write.Profile);
        return Sql.Write(RecordManyName, """
                                         WITH usernames AS (
                                             INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp")
                                             SELECT w.id, w.name, @At
                                             FROM unnest(@UsernameUsers::bigint[], @Usernames::text[]) AS w(id, name)
                                             WHERE w.name IS DISTINCT FROM (SELECT h."Username" FROM "UsernameHistory" h
                                                                            WHERE h."UserId" = w.id ORDER BY h."Timestamp" DESC LIMIT 1)
                                             ON CONFLICT DO NOTHING
                                             RETURNING 1
                                         ), display_names AS (
                                             INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "DisplayName", "Timestamp")
                                             SELECT w.id, @Guild, w.name, @At
                                             FROM unnest(@DisplayNameUsers::bigint[], @DisplayNames::text[]) AS w(id, name)
                                             WHERE w.name IS DISTINCT FROM (SELECT n."DisplayName" FROM "ServerDisplayNameHistory" n
                                                                            WHERE n."UserId" = w.id AND n."GuildId" = @Guild
                                                                            ORDER BY n."Timestamp" DESC LIMIT 1)
                                             ON CONFLICT DO NOTHING
                                             RETURNING 1
                                         ), avatars AS (
                                             INSERT INTO "Avatars" ("UserId", "GuildId", "FileName", "Timestamp")
                                             SELECT w.id, @Guild, w.url, @At
                                             FROM unnest(@AvatarUsers::bigint[], @Avatars::text[]) AS w(id, url)
                                             WHERE w.url IS DISTINCT FROM (SELECT a."FileName" FROM "Avatars" a
                                                                           WHERE a."UserId" = w.id AND a."GuildId" = @Guild
                                                                           ORDER BY a."Timestamp" DESC LIMIT 1)
                                             ON CONFLICT DO NOTHING
                                             RETURNING 1
                                         )
                                         SELECT (SELECT count(*) FROM usernames)::int AS "Usernames",
                                                (SELECT count(*) FROM display_names)::int AS "DisplayNames",
                                                (SELECT count(*) FROM avatars)::int AS "Avatars"
                                         """,
            new
            {
                Guild = guild,
                UsernameUsers = DatabaseColumns.Ids(usernames.Map(profile => profile.User)),
                Usernames = usernames.Map(profile => profile.Username.Value).ToArray(),
                DisplayNameUsers = DatabaseColumns.Ids(displayNames.Map(profile => profile.User)),
                DisplayNames = displayNames.Map(profile => profile.DisplayName.Value).ToArray(),
                AvatarUsers = DatabaseColumns.Ids(avatars.Map(profile => profile.User)),
                Avatars = avatars.Map(profile => profile.Avatar.Value).ToArray(),
                At = StoredTime.Of(at)
            });
    }

    private static StoredProfile Stored(Option<Username> username, bool hasDisplayName, Option<DisplayName> displayName,
        Option<AvatarUrl> avatar) =>
        new(username,
            !hasDisplayName
                ? new StoredDisplayName.Missing()
                : displayName.Match<StoredDisplayName>(
                    name => new StoredDisplayName.Name(name),
                    () => new StoredDisplayName.LegacyNoNickname()),
            avatar);

    /// <summary>A row of <see cref="Latest" />.</summary>
    public sealed record LatestRow(
        Option<Username> Username,
        bool HasDisplayName,
        Option<DisplayName> DisplayName,
        Option<AvatarUrl> Avatar)
    {
        public StoredProfile ToStored() => Stored(Username, HasDisplayName, DisplayName, Avatar);
    }

    /// <summary>A row of <see cref="LatestOf" />.</summary>
    public sealed record LatestOfRow(
        long Id,
        Option<Username> Username,
        bool HasDisplayName,
        Option<DisplayName> DisplayName,
        Option<AvatarUrl> Avatar)
    {
        public UserId User => new(unchecked((ulong)Id));

        public StoredProfile ToStored() => Stored(Username, HasDisplayName, DisplayName, Avatar);
    }

    /// <summary>What <see cref="RecordMany" /> wrote.</summary>
    public sealed record RecordedCounts(int Usernames, int DisplayNames, int Avatars);

    /// <summary>The user's newest usernames, newest first.</summary>
    public static Sql Usernames(UserId user, int limit) =>
        Sql.Read(UsernamesName, """
                                SELECT "Username" FROM "UsernameHistory"
                                WHERE "UserId" = @User
                                ORDER BY "Timestamp" DESC
                                LIMIT @Limit
                                """, new { User = user, Limit = limit });

    /// <summary>The member's newest display names in this guild, newest first, without rows that hold none.</summary>
    public static Sql DisplayNames(GuildId guild, UserId user, int limit) =>
        Sql.Read(DisplayNamesName, """
                                   SELECT "DisplayName" FROM "ServerDisplayNameHistory"
                                   WHERE "UserId" = @User AND "GuildId" = @Guild AND "DisplayName" IS NOT NULL
                                   ORDER BY "Timestamp" DESC
                                   LIMIT @Limit
                                   """, new { User = user, Guild = guild, Limit = limit });
}
