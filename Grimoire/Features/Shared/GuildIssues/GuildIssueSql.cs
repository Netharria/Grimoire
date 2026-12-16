// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>
///     The guild issue statements. Pure: each builds a <see cref="Sql" /> value. An issue's key is its guild and code;
///     its times are stored to the microsecond.
/// </summary>
public static class GuildIssueSql
{
    public const string RecordName = "GuildIssues.Record";
    public const string RecentName = "GuildIssues.Recent";
    public const string ResolveName = "GuildIssues.Resolve";
    public const string PruneName = "GuildIssues.Prune";

    /// <summary>How many issues a guild's list shows at most.</summary>
    public const int RecentLimit = 25;

    /// <summary>How long an issue is kept after it was last seen.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(7);

    /// <summary>
    ///     A new issue, or a repeat: the newest wording and check, the last time, one more in the count; the first time
    ///     kept. Counts, so it isn't retried.
    /// </summary>
    public static Sql Record(GuildIssue issue, DateTimeOffset at) =>
        Sql.Write(RecordName, """
                              INSERT INTO "GuildIssues" ("GuildId", "Code", "Summary", "SuggestedFix", "Check", "FirstSeen", "LastSeen", "Count")
                              VALUES (@Guild, @Code, @Summary, @SuggestedFix, @Check::jsonb, @At, @At, 1)
                              ON CONFLICT ("GuildId", "Code") DO UPDATE SET
                                  "Summary" = EXCLUDED."Summary",
                                  "SuggestedFix" = EXCLUDED."SuggestedFix",
                                  "Check" = EXCLUDED."Check",
                                  "LastSeen" = EXCLUDED."LastSeen",
                                  "Count" = "GuildIssues"."Count" + 1
                              """, new
        {
            Guild = issue.GuildId,
            issue.Code,
            issue.Summary,
            issue.SuggestedFix,
            Check = IssueCheckJson.Serialize(issue.Check),
            At = ToMicroseconds(at)
        });

    /// <summary>The guild's issues last seen at or after <paramref name="since" />, newest first, at most 25.</summary>
    public static Sql Recent(GuildId guild, DateTimeOffset since) =>
        Sql.Read(RecentName, """
                             SELECT "GuildId", "Code", "Summary", "SuggestedFix", "Check"::text AS "Check", "FirstSeen", "LastSeen", "Count"
                             FROM "GuildIssues"
                             WHERE "GuildId" = @Guild AND "LastSeen" >= @Since
                             ORDER BY "LastSeen" DESC, "Code"
                             LIMIT @Limit
                             """, new { Guild = guild, Since = since, Limit = RecentLimit });

    /// <summary>
    ///     Deletes the guild's issues that are fixed, each only while its last time is still the one read, so an issue
    ///     raised again meanwhile stays.
    /// </summary>
    public static Sql Resolve(GuildId guild, Seq<(string Code, DateTimeOffset LastSeen)> issues) =>
        Sql.Write(ResolveName, """
                               DELETE FROM "GuildIssues"
                               WHERE "GuildId" = @Guild
                                 AND ("Code", "LastSeen") IN (SELECT * FROM unnest(@Codes::text[], @Seen::timestamptz[]))
                               """,
            new
            {
                Guild = guild,
                Codes = issues.Map(issue => issue.Code).ToArray(),
                Seen = issues.Map(issue => issue.LastSeen.ToUniversalTime()).ToArray()
            });

    /// <summary>Every guild's issues last seen before the cutoff.</summary>
    public static Sql Prune(DateTimeOffset cutoff) =>
        Sql.Write(PruneName, """
                             DELETE FROM "GuildIssues" WHERE "LastSeen" < @Cutoff
                             """, new { Cutoff = cutoff });

    /// <summary>The time as Postgres stores it: whole microseconds, UTC.</summary>
    [Pure]
    public static DateTimeOffset ToMicroseconds(DateTimeOffset at) =>
        new(at.UtcTicks - (at.UtcTicks % 10), TimeSpan.Zero);
}
