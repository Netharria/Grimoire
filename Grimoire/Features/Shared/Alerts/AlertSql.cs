// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>Whether a stored warning was shown in a daily report.</summary>
public closed record AlertState
{
    public sealed record Unreported : AlertState;

    public sealed record Reported(DateTimeOffset At) : AlertState;
}

/// <summary>A stored warning: one key's occurrences, until a report shows them.</summary>
public sealed record WarningOccurrence(
    long Id,
    AlertKey Key,
    AlertType Type,
    Option<string> Discriminator,
    Option<ExceptionTypeName> ExceptionType,
    OccurrenceCount Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string Sample,
    Seq<GuildId> Guilds,
    AlertState State);

/// <summary>
///     The stored warning statements. Pure: each builds a <see cref="Sql" /> value. A key has at most one unreported
///     row; times are stored to the microsecond.
/// </summary>
public static class AlertSql
{
    public const string AddName = "Alerts.Add";
    public const string OpenName = "Alerts.Open";
    public const string MarkReportedName = "Alerts.MarkReported";
    public const string ReportedSinceName = "Alerts.ReportedSince";
    public const string PruneName = "Alerts.Prune";

    /// <summary>How long a stored warning is kept after it was last seen.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>
    ///     Adds a batch's warnings of one key to the key's unreported row, or starts one: counts add, the earlier first
    ///     and later last time win, the row's sample stays, and the row's guilds come first, then the batch's new ones,
    ///     up to 20. Not retried.
    /// </summary>
    public static Sql Add(PendingWarning warning) =>
        Sql.Write(AddName, """
                           INSERT INTO "AlertOccurrences" ("AlertKey", "AlertType", "Discriminator", "ExceptionType", "Count", "FirstSeen",
                                                           "LastSeen", "SampleMessage", "GuildIds")
                           VALUES (@Key, @Type, @Discriminator, @ExceptionType, @Count, @FirstSeen, @LastSeen, @Sample, @Guilds)
                           ON CONFLICT ("AlertKey") WHERE "ReportedAt" IS NULL DO UPDATE SET
                               "Count" = "AlertOccurrences"."Count" + EXCLUDED."Count",
                               "FirstSeen" = LEAST("AlertOccurrences"."FirstSeen", EXCLUDED."FirstSeen"),
                               "LastSeen" = GREATEST("AlertOccurrences"."LastSeen", EXCLUDED."LastSeen"),
                               "GuildIds" = ARRAY(SELECT g FROM (
                                                SELECT g, min(i) AS first
                                                FROM unnest("AlertOccurrences"."GuildIds" || EXCLUDED."GuildIds") WITH ORDINALITY AS u(g, i)
                                                GROUP BY g) AS distinct_guilds
                                            ORDER BY first LIMIT @MaxGuilds)
                           """,
            new
            {
                Key = warning.Key.Value,
                Type = warning.Type.ToString(),
                Discriminator = warning.Discriminator.OrNull(),
                ExceptionType = warning.ExceptionType.Map(type => type.Value).OrNull(),
                Count = warning.Count.Value,
                FirstSeen = GuildIssueSql.ToMicroseconds(warning.FirstSeen),
                LastSeen = GuildIssueSql.ToMicroseconds(warning.LastSeen),
                warning.Sample,
                Guilds = warning.Guilds.Map(guild => unchecked((long)guild.Value)).ToArray(),
                PendingWarning.MaxGuilds
            });

    /// <summary>The unreported warnings, most frequent first, then the most recent.</summary>
    public static Sql Open() =>
        Sql.Read(OpenName, """
                           SELECT "Id", "AlertKey", "AlertType", "Discriminator", "ExceptionType", "Count", "FirstSeen", "LastSeen",
                                  "SampleMessage", "GuildIds", "ReportedAt"
                           FROM "AlertOccurrences"
                           WHERE "ReportedAt" IS NULL
                           ORDER BY "Count" DESC, "LastSeen" DESC
                           """);

    /// <summary>Marks the given rows reported, each only while it's still unreported.</summary>
    public static Sql MarkReported(Seq<long> ids, DateTimeOffset at) =>
        Sql.Write(MarkReportedName, """
                                    UPDATE "AlertOccurrences" SET "ReportedAt" = @At
                                    WHERE "Id" = ANY(@Ids) AND "ReportedAt" IS NULL
                                    """, new { Ids = ids.ToArray(), At = GuildIssueSql.ToMicroseconds(at) });

    /// <summary>Whether any warning was reported at or after <paramref name="since" />.</summary>
    public static Sql ReportedSince(DateTimeOffset since) =>
        Sql.Read(ReportedSinceName, """
                                    SELECT EXISTS (SELECT 1 FROM "AlertOccurrences" WHERE "ReportedAt" >= @Since)
                                    """, new { Since = since });

    /// <summary>Every warning last seen before the cutoff, reported or not.</summary>
    public static Sql Prune(DateTimeOffset cutoff) =>
        Sql.Write(PruneName, """
                             DELETE FROM "AlertOccurrences" WHERE "LastSeen" < @Cutoff
                             """, new { Cutoff = cutoff });

    /// <summary>A row of <see cref="Open" />, as Postgres returns it.</summary>
    public sealed record Row
    {
        public long Id { get; init; }
        public string AlertKey { get; init; } = "";
        public string AlertType { get; init; } = "";
        public string? Discriminator { get; init; }
        public string? ExceptionType { get; init; }
        public int Count { get; init; }
        public DateTimeOffset FirstSeen { get; init; }
        public DateTimeOffset LastSeen { get; init; }
        public string SampleMessage { get; init; } = "";
        public long[] GuildIds { get; init; } = [];
        public DateTimeOffset? ReportedAt { get; init; }

        /// <summary>The warning it holds. A type this version doesn't know is a defect.</summary>
        public WarningOccurrence ToOccurrence() =>
            new(Id,
                Alerts.AlertKey.FromDatabase(AlertKey),
                Enum.TryParse<AlertType>(AlertType, out var type) && Enum.IsDefined(type)
                    ? type
                    : throw new InvariantViolationException($"Stored warning {Id} has an unknown type {AlertType}."),
                Optional(Discriminator),
                Optional(ExceptionType).Map(ExceptionTypeName.FromDatabase),
                OccurrenceCount.FromDatabase(Count),
                FirstSeen,
                LastSeen,
                SampleMessage,
                toSeq(GuildIds).Map(id => new GuildId(unchecked((ulong)id))),
                ReportedAt is { } at ? new AlertState.Reported(at) : new AlertState.Unreported());
    }
}
