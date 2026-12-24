// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Shared;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>The warning statements, as production builds them, against Postgres.</summary>
[Collection(TestCollections.Database)]
public sealed class AlertSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly DateTimeOffset _t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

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

    private static PendingWarning Pending(
        string discriminator = "level",
        int count = 1,
        DateTimeOffset? first = null,
        DateTimeOffset? last = null,
        params ulong[] guilds
    ) =>
        new(
            AlertKey.Of(AlertType.SlowCommand, Some(discriminator), None),
            AlertType.SlowCommand,
            Some(discriminator),
            None,
            "sample",
            AlertTestHelpers.Count(count),
            first ?? _t0,
            last ?? first ?? _t0,
            toSeq(guilds).Map(id => new GuildId(id))
        );

    private async Task AddAsync(params PendingWarning[] warnings)
    {
        foreach (var warning in warnings)
            (
                await this._env.Run(Db<DatabaseRuntime>.Execute(AlertSql.Add(warning)), Token)
            ).ShouldSucceed();
    }

    private async Task<Seq<WarningOccurrence>> OpenAsync() =>
        (await this._env.Run(Db<DatabaseRuntime>.Query<AlertSql.Row>(AlertSql.Open()), Token))
            .ShouldSucceed()
            .Map(row => row.ToOccurrence());

    private Task<Fin<int>> Execute(Sql sql) =>
        this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token);

    private Task<Seq<AlertSql.Row>> AllAsync() => this._env.Query<AlertSql.Row>(SharedRows.Alerts);

    [Fact]
    public async Task Add_starts_a_row_with_the_type_and_discriminator_apart()
    {
        await this.AddAsync(Pending(count: 3, guilds: 7));

        var row = (await this.AllAsync()).ShouldHaveSingleItem();
        (row.AlertKey, row.AlertType, row.Discriminator, row.Count, row.ReportedAt).ShouldBe(
            (Pending().Key.Value, "SlowCommand", "level", 3, null)
        );
        row.GuildIds.ShouldBe([7L]);
    }

    public static TheoryData<string> MergeCaseNames() =>
        new(AlertTestHelpers.MergeCases.Select(test => test.Name));

    /// <summary>The same table checks <c>PendingWarning.Merge</c>.</summary>
    [Theory]
    [MemberData(nameof(MergeCaseNames))]
    public async Task Add_merges_by_the_shared_rules(string name)
    {
        var test = AlertTestHelpers.MergeCases.Single(merge => merge.Name == name);

        await this.AddAsync(test.Stored, test.Arriving);

        var row = (await this.OpenAsync()).ShouldHaveSingleItem();
        (row.Count, row.FirstSeen, row.LastSeen).ShouldBe(
            (test.Merged.Count, test.Merged.FirstSeen, test.Merged.LastSeen)
        );
        row.Guilds.ShouldBe(test.Merged.Guilds);
        row.Sample.ShouldBe(test.Stored.Sample);
    }

    [Fact]
    public async Task Add_keeps_different_keys_apart()
    {
        await this.AddAsync(Pending("a"), Pending("b"));

        (await this.AllAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Add_starts_a_new_row_once_the_previous_one_was_reported()
    {
        await this.AddAsync(Pending(count: 2));
        var id = (await this.AllAsync()).Single().Id;
        (await this.Execute(AlertSql.MarkReported([id], _t0.AddDays(1))))
            .ShouldSucceed()
            .ShouldBe(1);

        await this.AddAsync(Pending());

        var rows = await this.AllAsync();
        rows.Count.ShouldBe(2);
        rows.Single(row => row.ReportedAt is null).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Open_returns_unreported_rows_most_frequent_then_most_recent_first()
    {
        await this.AddAsync(
            Pending("low"),
            Pending("recent", last: _t0.AddHours(1)),
            Pending("high", 9),
            Pending("done", 50)
        );
        var done = (await this.AllAsync()).Single(row => row.Discriminator == "done").Id;
        await this.Execute(AlertSql.MarkReported([done], _t0));

        var open = await this.OpenAsync();

        open.Map(row => row.Discriminator).ShouldBe([Some("high"), Some("recent"), Some("low")]);
        open.ShouldAllBe(row => row.State is AlertState.Unreported);
    }

    [Fact]
    public async Task MarkReported_touches_only_the_given_open_rows()
    {
        await this.AddAsync(Pending("a"), Pending("b"));
        var rows = await this.AllAsync();

        (await this.Execute(AlertSql.MarkReported([rows[0].Id], _t0.AddDays(1))))
            .ShouldSucceed()
            .ShouldBe(1);
        (await this.Execute(AlertSql.MarkReported([rows[0].Id], _t0.AddDays(2))))
            .ShouldSucceed()
            .ShouldBe(0);

        var after = await this.AllAsync();
        after.Single(row => row.Discriminator == "a").ReportedAt.ShouldBe(_t0.AddDays(1));
        after.Single(row => row.Discriminator == "b").ReportedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ReportedSince_is_true_only_for_a_report_at_or_after_the_time()
    {
        await this.AddAsync(Pending());
        await this.Execute(
            AlertSql.MarkReported([(await this.AllAsync()).Single().Id], _t0.AddHours(9))
        );

        async Task<bool> Since(DateTimeOffset since) =>
            (
                await this._env.Run(
                    Db<DatabaseRuntime>.QuerySingle<bool>(AlertSql.ReportedSince(since)),
                    Token
                )
            ).ShouldSucceed();

        (await Since(_t0.AddHours(9))).ShouldBeTrue();
        (await Since(_t0.AddHours(9).AddTicks(10))).ShouldBeFalse();
    }

    [Fact]
    public async Task Prune_removes_rows_last_seen_before_the_cutoff()
    {
        await this.AddAsync(Pending("old", first: _t0), Pending("recent", first: _t0.AddDays(40)));

        (await this.Execute(AlertSql.Prune(_t0.AddDays(30)))).ShouldSucceed().ShouldBe(1);

        (await this.AllAsync()).ShouldHaveSingleItem().Discriminator.ShouldBe("recent");
    }

    [Fact]
    public async Task A_stored_exception_type_reads_back()
    {
        await this.AddAsync(
            Pending() with
            {
                ExceptionType = ExceptionTypeName.Of(new InvalidOperationException()),
            }
        );

        (await this.OpenAsync())
            .ShouldHaveSingleItem()
            .ExceptionType.ShouldBe(Some(ExceptionTypeName.Of(new InvalidOperationException())));
    }
}
