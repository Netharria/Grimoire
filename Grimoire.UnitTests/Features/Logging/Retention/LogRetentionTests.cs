// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.Retention;
using Grimoire.Functional.Data;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Logging.Retention;

public sealed class IntervalScheduleTests
{
    private static readonly DateTimeOffset _now = TestEnv.Start;

    [Fact]
    public void Before_any_trim_since_startup_it_is_due() =>
        IntervalSchedule.IsDue(None, _now, LogRetention.TrimEvery).ShouldBeTrue();

    [Fact]
    public void Less_than_a_day_after_the_last_trim_it_is_not_due() =>
        IntervalSchedule
            .IsDue(Some(_now - TimeSpan.FromHours(23)), _now, LogRetention.TrimEvery)
            .ShouldBeFalse();

    [Fact]
    public void A_day_after_the_last_trim_it_is_due() =>
        IntervalSchedule
            .IsDue(Some(_now - TimeSpan.FromDays(1)), _now, LogRetention.TrimEvery)
            .ShouldBeTrue();
}

public sealed class RetentionTelemetryTests
{
    [Theory]
    [InlineData(RetainedTable.Messages, "messages")]
    [InlineData(RetainedTable.Avatars, "avatars")]
    [InlineData(RetainedTable.DisplayNames, "display_names")]
    [InlineData(RetainedTable.Usernames, "usernames")]
    public void Each_table_has_its_tag(RetainedTable table, string tag) =>
        RetentionTelemetry.TagOf(table).ShouldBe(tag);
}

/// <summary>The worker's tick: the purge every tick, the trim on the first tick and then daily.</summary>
public sealed class LogRetentionTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly LogRetention _worker;

    public LogRetentionTests()
    {
        this._worker = new LogRetention(this._env.Env);
        this._env.Database.Affects(RetentionSql.PurgeMessagesName, 2)
            .Returns(RetentionSql.TrimHistoryName, new RetentionSql.TrimmedCounts(1, 0, 3));
    }

    public void Dispose() => this._worker.Dispose();

    private Seq<string> Statements => this._env.Database.Calls.Map(call => call.Name);

    private Task Tick() => this._worker.RunTickAsync(CancellationToken.None);

    private static object? Parameter(Sql sql, string name) =>
        sql.Parameters!.GetType().GetProperty(name)!.GetValue(sql.Parameters);

    [Fact]
    public async Task The_first_tick_purges_messages_older_than_31_days_then_trims_the_history()
    {
        await this.Tick();

        this.Statements.ShouldBe([RetentionSql.PurgeMessagesName, RetentionSql.TrimHistoryName]);
        var purge = this._env.Database.Calls.Head.ShouldBeSome();
        Parameter(purge, "Cutoff").ShouldBe(TestEnv.Start - TimeSpan.FromDays(31));
        Parameter(purge, "Batch").ShouldBe(LogRetention.MessageBatch);
        Parameter(this._env.Database.Calls.Last.ShouldBeSome(), "Keep")
            .ShouldBe(LogRetention.HistoryKept);
    }

    [Fact]
    public async Task The_purge_and_the_trim_are_separate_items()
    {
        await this.Tick();

        this._env.Telemetry.Spans.Filter(span => span.Name == "worker.item")
            .Map(span =>
                span.Operation.Tags.Find(TelemetryNames.WorkerItem).Map(value => (string)value)
            )
            .ShouldBe([Some("saved messages"), Some("user history")]);
    }

    [Fact]
    public async Task The_trim_runs_again_only_after_a_day()
    {
        await this.Tick();
        this._env.Clock.Advance(TimeSpan.FromHours(23));
        await this.Tick();

        this.Statements.Filter(name => name == RetentionSql.TrimHistoryName).Count.ShouldBe(1);
        this.Statements.Filter(name => name == RetentionSql.PurgeMessagesName).Count.ShouldBe(2);

        this._env.Clock.Advance(TimeSpan.FromHours(1));
        await this.Tick();

        this.Statements.Filter(name => name == RetentionSql.TrimHistoryName).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_trim_is_tried_again_once_its_backoff_has_passed()
    {
        this._env.Database.Fails(RetentionSql.TrimHistoryName, Error.New("boom"), 1);

        await this.Tick();
        this._env.Clock.Advance(TimeSpan.FromMinutes(1));
        await this.Tick();

        this.Statements.Filter(name => name == RetentionSql.TrimHistoryName).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_purge_does_not_stop_the_trim()
    {
        this._env.Database.Fails(RetentionSql.PurgeMessagesName, Error.New("boom"));

        await this.Tick();

        this.Statements.ShouldContain(RetentionSql.TrimHistoryName);
    }

    [Fact]
    public async Task A_database_outage_at_the_purge_fails_the_tick_before_the_trim()
    {
        this._env.Database.Fails(
            RetentionSql.PurgeMessagesName,
            new Unavailable("The database is down.")
        );

        await this.Tick();

        this.Statements.ShouldNotContain(RetentionSql.TrimHistoryName);
        this._worker.State.ConsecutiveFailures.ShouldBe(1);
    }

    [Fact]
    public async Task The_deleted_rows_are_counted_by_table_and_tables_with_none_are_left_out()
    {
        await this.Tick();

        this._env.Telemetry.Added.Map(added =>
                (
                    added.Counter,
                    added.Amount,
                    added.Tags.Find(RetentionTelemetry.RetentionTable).Map(value => (string)value)
                )
            )
            .ShouldBe([
                (Counter.RetentionRows, 2L, Some("messages")),
                (Counter.RetentionRows, 1L, Some("avatars")),
                (Counter.RetentionRows, 3L, Some("usernames")),
            ]);
    }
}
