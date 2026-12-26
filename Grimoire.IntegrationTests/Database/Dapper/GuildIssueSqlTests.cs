// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>The guild issue statements, as production builds them, against Postgres.</summary>
[Collection(TestCollections.Database)]
public sealed class GuildIssueSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private static GuildIssue Issue(
        GuildId? guild = null,
        string code = "spam.cannot-delete:7",
        string summary = "I caught spam"
    ) =>
        new(
            guild ?? _guild,
            code,
            summary,
            "Give my role **Manage Messages** in that channel.",
            new IssueCheck.PermissionsIn(new ChannelId(7), [DiscordPermission.ManageMessages]),
            IssueFix.DiagnosticsFix
        );

    private Task<Fin<int>> Execute(Sql sql) =>
        this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token);

    private async Task<Seq<RecordedIssue>> Recent(
        GuildId? guild = null,
        DateTimeOffset? since = null
    ) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<RecordedIssueRow>(
                    GuildIssueSql.Recent(guild ?? _guild, since ?? _at.AddDays(-7))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(RecordedIssue.From);

    [Fact]
    public async Task Record_KeepsANewIssueWithItsCheck()
    {
        await this.Execute(GuildIssueSql.Record(Issue(), _at)).ShouldSucceed();

        var issue = (await this.Recent()).ShouldHaveSingleItem();
        issue.ShouldBe(
            new RecordedIssue(
                _guild,
                "spam.cannot-delete:7",
                "I caught spam",
                "Give my role **Manage Messages** in that channel.",
                Issue().Check,
                _at,
                _at,
                1
            )
        );
    }

    [Fact]
    public async Task Record_ARepeatCountsAndTakesTheNewestWording_AndKeepsTheFirstTime()
    {
        await this.Execute(GuildIssueSql.Record(Issue(), _at)).ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(summary: "newer"), _at.AddHours(2)))
            .ShouldSucceed();

        var issue = (await this.Recent()).ShouldHaveSingleItem();
        issue.Summary.ShouldBe("newer");
        issue.FirstSeen.ShouldBe(_at);
        issue.LastSeen.ShouldBe(_at.AddHours(2));
        issue.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Record_TruncatesTimesToTheMicrosecond()
    {
        await this.Execute(GuildIssueSql.Record(Issue(), _at.AddTicks(7))).ShouldSucceed();

        (await this.Recent()).ShouldHaveSingleItem().LastSeen.ShouldBe(_at);
    }

    [Fact]
    public async Task Record_TwoGuildsWithOneCode_AreTwoRows()
    {
        await this.Execute(GuildIssueSql.Record(Issue(), _at)).ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(_otherGuild), _at)).ShouldSucceed();

        (await this.Recent()).ShouldHaveSingleItem().Count.ShouldBe(1);
        (await this.Recent(_otherGuild)).ShouldHaveSingleItem().Guild.ShouldBe(_otherGuild);
    }

    [Fact]
    public async Task Recent_LeavesOutOldIssues_AndListsNewestFirst()
    {
        await this.Execute(GuildIssueSql.Record(Issue(code: "old"), _at.AddDays(-8)))
            .ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(code: "older"), _at.AddDays(-2)))
            .ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(code: "newer"), _at.AddDays(-1)))
            .ShouldSucceed();

        (await this.Recent()).Map(issue => issue.Code).ShouldBe(["newer", "older"]);
    }

    [Fact]
    public async Task Recent_ShowsAtMostTwentyFive()
    {
        for (var index = 0; index < GuildIssueSql.RecentLimit + 3; index++)
            await this.Execute(
                    GuildIssueSql.Record(Issue(code: $"code-{index}"), _at.AddMinutes(-index))
                )
                .ShouldSucceed();

        var recent = await this.Recent();
        recent.Count.ShouldBe(GuildIssueSql.RecentLimit);
        recent.Head.Map(issue => issue.Code).ShouldBe(Some("code-0"));
    }

    [Fact]
    public async Task Resolve_DeletesOnlyIssuesNotSeenAgainSinceTheyWereRead()
    {
        await this.Execute(GuildIssueSql.Record(Issue(code: "fixed"), _at)).ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(code: "again"), _at)).ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(_otherGuild, "fixed"), _at)).ShouldSucceed();
        var read = await this.Recent();
        await this.Execute(GuildIssueSql.Record(Issue(code: "again"), _at.AddMinutes(1)))
            .ShouldSucceed();

        (
            await this.Execute(
                GuildIssueSql.Resolve(_guild, read.Map(issue => (issue.Code, issue.LastSeen)))
            )
        )
            .ShouldSucceed()
            .ShouldBe(1);

        (await this.Recent()).Map(issue => issue.Code).ShouldBe(["again"]);
        (await this.Recent(_otherGuild)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Prune_DeletesEveryGuildsIssuesLastSeenBeforeTheCutoff()
    {
        await this.Execute(GuildIssueSql.Record(Issue(code: "old"), _at.AddDays(-8)))
            .ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(_otherGuild, "old"), _at.AddDays(-8)))
            .ShouldSucceed();
        await this.Execute(GuildIssueSql.Record(Issue(code: "recent"), _at.AddDays(-6)))
            .ShouldSucceed();

        (await this.Execute(GuildIssueSql.Prune(_at - GuildIssueSql.Kept)))
            .ShouldSucceed()
            .ShouldBe(2);

        (await this.Recent(since: _at.AddDays(-30))).Map(issue => issue.Code).ShouldBe(["recent"]);
        (await this.Recent(_otherGuild, _at.AddDays(-30))).ShouldBeEmpty();
    }
}
