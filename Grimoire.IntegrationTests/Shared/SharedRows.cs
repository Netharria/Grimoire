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

    /// <summary>The guild's issues still kept, as <c>/Diagnostics</c> reads them.</summary>
    public static Task<Seq<RecordedIssueRow>> IssuesAsync(this DatabaseTestEnv rows, GuildId guild)
        => rows.Query<RecordedIssueRow>(GuildIssueSql.Recent(guild, DateTimeOffset.UtcNow - GuildIssueSql.Kept));
}
