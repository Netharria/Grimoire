// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;

namespace Grimoire.Features.Logging.Retention;

/// <summary>The retention worker's statements. Pure: each builds a <see cref="Sql" /> value.</summary>
public static class RetentionSql
{
    /// <summary>
    ///     Deletes the oldest <paramref name="batch" /> messages created at or before <paramref name="cutoff" />; the
    ///     foreign keys delete their history, attachments, reactions and proxy links.
    /// </summary>
    public static Sql PurgeMessages(DateTimeOffset cutoff, int batch) =>
        Sql.Write(PurgeMessagesName, """
                                     DELETE FROM "Messages"
                                     WHERE "Id" IN (SELECT "Id"
                                                    FROM "Messages"
                                                    WHERE "CreatedTimestamp" <= @Cutoff
                                                    ORDER BY "CreatedTimestamp"
                                                    LIMIT @Batch)
                                     """, new { Cutoff = cutoff, Batch = batch });

    public const string PurgeMessagesName = "Retention.PurgeMessages";
    public const string TrimHistoryName = "Retention.TrimHistory";

    /// <summary>
    ///     Deletes all but the newest <paramref name="keep" /> avatars and display names of each member in each guild,
    ///     and usernames of each user, and returns how many rows of each it deleted.
    /// </summary>
    public static Sql TrimHistory(int keep) =>
        Sql.Write(TrimHistoryName, """
                                   WITH avatars AS (
                                       DELETE FROM "Avatars" a
                                       USING (SELECT "UserId", "GuildId", "Timestamp",
                                                     row_number() OVER (PARTITION BY "UserId", "GuildId"
                                                                        ORDER BY "Timestamp" DESC) AS n
                                              FROM "Avatars") r
                                       WHERE r.n > @Keep
                                         AND a."UserId" = r."UserId" AND a."GuildId" = r."GuildId"
                                         AND a."Timestamp" = r."Timestamp"
                                       RETURNING 1),
                                   display_names AS (
                                       DELETE FROM "ServerDisplayNameHistory" d
                                       USING (SELECT "UserId", "GuildId", "Timestamp",
                                                     row_number() OVER (PARTITION BY "UserId", "GuildId"
                                                                        ORDER BY "Timestamp" DESC) AS n
                                              FROM "ServerDisplayNameHistory") r
                                       WHERE r.n > @Keep
                                         AND d."UserId" = r."UserId" AND d."GuildId" = r."GuildId"
                                         AND d."Timestamp" = r."Timestamp"
                                       RETURNING 1),
                                   usernames AS (
                                       DELETE FROM "UsernameHistory" u
                                       USING (SELECT "UserId", "Timestamp",
                                                     row_number() OVER (PARTITION BY "UserId"
                                                                        ORDER BY "Timestamp" DESC) AS n
                                              FROM "UsernameHistory") r
                                       WHERE r.n > @Keep
                                         AND u."UserId" = r."UserId" AND u."Timestamp" = r."Timestamp"
                                       RETURNING 1)
                                   SELECT (SELECT count(*) FROM avatars)::int AS "Avatars",
                                          (SELECT count(*) FROM display_names)::int AS "DisplayNames",
                                          (SELECT count(*) FROM usernames)::int AS "Usernames"
                                   """, new { Keep = keep });

    /// <summary>What <see cref="TrimHistory" /> deleted.</summary>
    public sealed record TrimmedCounts(int Avatars, int DisplayNames, int Usernames);
}
