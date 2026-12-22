// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>Test reads of the shared tables: through the production statements, or as stored where none reads them.</summary>
internal static class SharedRows
{
    /// <summary>Every stored warning, reported or not, by id.</summary>
    public static Sql Alerts =>
        Sql.Read("Test.AlertOccurrences.All", """
                                              SELECT "Id", "AlertKey", "AlertType", "Discriminator", "ExceptionType", "Count", "FirstSeen",
                                                     "LastSeen", "SampleMessage", "GuildIds", "ReportedAt"
                                              FROM "AlertOccurrences"
                                              ORDER BY "Id"
                                              """);

    /// <summary>Renames the <c>Sins</c> table: every statement that uses it fails until <see cref="RestoreSins" />.</summary>
    public static Sql HideSins =>
        Sql.Write("Test.Sins.Hide", """ALTER TABLE "Sins" RENAME TO "SinsUnreadable" """);

    /// <summary>Undoes <see cref="HideSins" />.</summary>
    public static Sql RestoreSins =>
        Sql.Write("Test.Sins.Restore", """ALTER TABLE "SinsUnreadable" RENAME TO "Sins" """);

    /// <summary>Every stored warning, read as the warning reports read them.</summary>
    public static Task<Seq<AlertSql.Row>> AlertsAsync(this DatabaseTestEnv rows) => rows.Query<AlertSql.Row>(Alerts);

    /// <summary>
    ///     The guild's issues still kept at <paramref name="now" /> (the current time when not given), as
    ///     <c>/Diagnostics</c> reads them.
    /// </summary>
    public static Task<Seq<RecordedIssueRow>> IssuesAsync(this DatabaseTestEnv rows, GuildId guild,
        DateTimeOffset? now = null)
        => rows.Query<RecordedIssueRow>(
            GuildIssueSql.Recent(guild, (now ?? DateTimeOffset.UtcNow) - GuildIssueSql.Kept));
}
