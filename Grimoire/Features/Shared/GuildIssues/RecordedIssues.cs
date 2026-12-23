// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>A guild's recorded issues, as <c>/Diagnostics Check</c> and <c>Fix</c> read and clear them.</summary>
public static class RecordedIssues<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The guild's issues last seen in the past seven days, newest first.</summary>
    public static Eff<RT, Seq<RecordedIssue>> Recent(GuildId guild) =>
        from now in Clock<RT>.UtcNow
        from rows in Db<RT>.Query<RecordedIssueRow>(
            GuildIssueSql.Recent(guild, now - GuildIssueSql.Kept)
        )
        select rows.Map(RecordedIssue.From);

    /// <summary>
    ///     Deletes the fixed issues, each only while its last time is the one read. Nothing to delete is no call.
    /// </summary>
    public static Eff<RT, int> Resolve(GuildId guild, Seq<RecordedIssue> resolved) =>
        resolved.IsEmpty
            ? Eff<RT, int>.Pure(0)
            : Db<RT>.Execute(
                GuildIssueSql.Resolve(guild, resolved.Map(issue => (issue.Code, issue.LastSeen)))
            );
}

/// <summary>A guild issue as kept for the guild: what happened, its fix, how to check it again, when, how often.</summary>
public sealed record RecordedIssue(
    GuildId Guild,
    string Code,
    string Summary,
    string SuggestedFix,
    IssueCheck Check,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    int Count
)
{
    [Pure]
    public static RecordedIssue From(RecordedIssueRow row) =>
        new(
            new GuildId(unchecked((ulong)row.GuildId)),
            row.Code,
            row.Summary,
            row.SuggestedFix,
            IssueCheckJson.Parse(row.Check),
            row.FirstSeen,
            row.LastSeen,
            row.Count
        );
}

/// <summary>A row as Dapper reads it: the check still JSON.</summary>
public sealed record RecordedIssueRow(
    long GuildId,
    string Code,
    string Summary,
    string SuggestedFix,
    string Check,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    int Count
);
