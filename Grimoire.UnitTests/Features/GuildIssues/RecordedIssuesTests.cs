// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.GuildIssues;

/// <summary>Reading and clearing a guild's recorded issues.</summary>
public sealed class RecordedIssuesTests
{
    private readonly TestEnv _env = new();

    private static RecordedIssue Issue =>
        new(Guild, "code", "summary", "fix", new IssueCheck.None(), At, At, 1);

    [Fact]
    public async Task Recent_reads_the_past_week()
    {
        this._env.Database.Returns<RecordedIssueRow>(GuildIssueSql.RecentName);

        await this._env.Run(RecordedIssues<GrimoireRuntime>.Recent(Guild)).ShouldSucceed();

        this._env.Database.Calls.ShouldHaveSingleItem()
            .Parameters.ShouldBe(GuildIssueSql.Recent(Guild, TestEnv.Start.AddDays(-7)).Parameters);
    }

    [Fact]
    public async Task Resolving_nothing_makes_no_call()
    {
        (
            await this._env.Run(RecordedIssues<GrimoireRuntime>.Resolve(Guild, [])).ShouldSucceed()
        ).ShouldBe(0);

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Resolving_issues_deletes_them_and_counts_the_rows()
    {
        this._env.Database.Affects(GuildIssueSql.ResolveName, 1);

        (
            await this
                ._env.Run(RecordedIssues<GrimoireRuntime>.Resolve(Guild, [Issue]))
                .ShouldSucceed()
        ).ShouldBe(1);

        this._env.Database.Calls.ShouldHaveSingleItem().Name.ShouldBe(GuildIssueSql.ResolveName);
    }
}
