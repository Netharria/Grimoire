// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Alerts;

public sealed class ReportScheduleTests
{
    private static readonly TimeOnly _nine = new(9, 0);
    private static readonly DateTimeOffset _today = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Not_before_the_report_time() =>
        ReportSchedule.Due(None, _today.AddHours(8.99), _nine).ShouldBeFalse();

    [Fact]
    public void From_the_report_time_when_not_done_today() =>
        ReportSchedule
            .Due(Some(new DateOnly(2026, 12, 20)), _today.AddHours(9), _nine)
            .ShouldBeTrue();

    [Fact]
    public void Once_a_day() =>
        ReportSchedule
            .Due(Some(new DateOnly(2026, 12, 21)), _today.AddHours(15), _nine)
            .ShouldBeFalse();

    [Fact]
    public void The_restart_check_reads_from_todays_report_time() =>
        ReportSchedule.ReportTimeOn(new DateOnly(2026, 12, 21), _nine).ShouldBe(_today.AddHours(9));
}

public sealed class FlushWarningsTests
{
    private static readonly DateTimeOffset _t = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private readonly TestEnv _env = new();

    [Fact]
    public async Task An_empty_batch_writes_nothing()
    {
        (await this._env.Run(FlushWarnings<GrimoireRuntime>.Run)).ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Each_kind_is_one_statement_in_one_transaction()
    {
        this._env.Database.Affects(AlertSql.AddName, 1);
        var first = AlertTestHelpers.Pending(2, _t, _t, 1);
        var second = first with
        {
            Key = AlertTestHelpers.Warning().Key,
            Type = AlertType.SlowCommand,
        };
        this._env.Warnings.Has(first, second);

        (await this._env.Run(FlushWarnings<GrimoireRuntime>.Run)).ShouldSucceed();

        this._env.Database.Calls.Map(sql => sql.Name)
            .ShouldBe([AlertSql.AddName, AlertSql.AddName]);
        this._env.Journal.Entries.ShouldContain("commit");
        this._env.Warnings.Restored.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_write_puts_the_batch_back_and_fails()
    {
        this._env.Database.Fails(AlertSql.AddName, FakeDiscord.Outage("db"));
        var warning = AlertTestHelpers.Pending(2, _t, _t, 1);
        this._env.Warnings.Has(warning);

        (await this._env.Run(FlushWarnings<GrimoireRuntime>.Run)).ShouldFail();

        this._env.Warnings.Restored.ShouldBe([warning]);
        this._env.Warnings.Pending.ShouldBe([warning]);
    }
}

public sealed class ReportWarningsTests
{
    private static readonly ChannelId _channel = new(88);
    private static readonly DateTimeOffset _seen = new(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);

    private static readonly AlertSettings _settings = AlertSettings.Off with
    {
        WarningChannel = Some(_channel),
        ReportTime = new TimeOnly(11, 0),
    };

    private static readonly DateOnly _today = DateOnly.FromDateTime(TestEnv.Start.UtcDateTime);

    private readonly Atom<Option<DateOnly>> _done = Atom(Option<DateOnly>.None);
    private readonly TestEnv _env = new();

    public ReportWarningsTests()
    {
        this._env.Database.Affects(AlertSql.PruneName, 0)
            .Affects(GuildIssueSql.PruneName, 0)
            .Affects(AlertSql.MarkReportedName, 1)
            .Returns(AlertSql.ReportedSinceName, false);
    }

    private static AlertSql.Row Row(long id, int count) =>
        new()
        {
            Id = id,
            AlertKey = AlertTestHelpers.Warning().Key.Value,
            AlertType = "SlowCommand",
            Discriminator = "level",
            Count = count,
            FirstSeen = _seen,
            LastSeen = _seen,
            SampleMessage = "sample",
            GuildIds = [1L],
        };

    private Task<Fin<ReportOutcome>> Run(AlertSettings? settings = null) =>
        this._env.Run(ReportWarnings<GrimoireRuntime>.Run(settings ?? _settings, this._done));

    [Fact]
    public async Task Before_the_report_time_nothing_is_read()
    {
        (await this.Run(_settings with { ReportTime = new TimeOnly(13, 0) }))
            .ShouldSucceed()
            .ShouldBe(ReportOutcome.NotDue);

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_report_posts_the_open_warnings_marks_them_and_the_day()
    {
        this._env.Database.Returns(AlertSql.OpenName, Row(1, 5), Row(2, 1));

        (await this.Run()).ShouldSucceed().ShouldBe(ReportOutcome.Posted);

        this._env.Discord.Sent.ShouldHaveSingleItem().Channel.ShouldBe(_channel);
        var mark = this._env.Database.Calls.Single(sql => sql.Name == AlertSql.MarkReportedName);
        mark.Parameters!.GetType()
            .GetProperty("Ids")!
            .GetValue(mark.Parameters)
            .ShouldBe(new[] { 1L, 2L });
        this._done.Value.ShouldBe(Some(_today));
        (await this.Run()).ShouldSucceed().ShouldBe(ReportOutcome.NotDue);
    }

    [Fact]
    public async Task Old_warnings_and_guild_issues_are_pruned_first()
    {
        this._env.Database.Returns<AlertSql.Row>(AlertSql.OpenName);

        await this.Run();

        this._env.Database.Calls.Take(2)
            .Map(sql => sql.Name)
            .ShouldBe([AlertSql.PruneName, GuildIssueSql.PruneName]);
    }

    [Fact]
    public async Task Without_a_warning_channel_the_day_is_still_done()
    {
        (await this.Run(AlertSettings.Off)).ShouldSucceed().ShouldBe(ReportOutcome.NoChannel);

        this._done.Value.ShouldBe(Some(_today));
        this._env.Discord.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_open_is_a_quiet_day()
    {
        this._env.Database.Returns<AlertSql.Row>(AlertSql.OpenName);

        (await this.Run()).ShouldSucceed().ShouldBe(ReportOutcome.Empty);

        this._env.Discord.Sent.ShouldBeEmpty();
        this._done.Value.ShouldBe(Some(_today));
    }

    [Fact]
    public async Task A_report_already_marked_today_stops_a_second_one_after_a_restart()
    {
        this._env.Database.Returns(AlertSql.ReportedSinceName, true);

        (await this.Run()).ShouldSucceed().ShouldBe(ReportOutcome.DoneBeforeRestart);

        this._env.Discord.Sent.ShouldBeEmpty();
        var since = this._env.Database.Calls.Single(sql => sql.Name == AlertSql.ReportedSinceName);
        since.Parameters.ShouldBe(
            AlertSql
                .ReportedSince(ReportSchedule.ReportTimeOn(_today, new TimeOnly(11, 0)))
                .Parameters
        );
    }

    [Fact]
    public async Task A_missing_channel_is_logged_fails_and_keeps_the_rows_open()
    {
        this._env.Database.Returns(AlertSql.OpenName, Row(1, 5));
        this._env.Discord.Fails("Discord.SendMessage", new NotFound("That channel"));

        (await this.Run()).ShouldFail().ShouldBeOfType<NotFound>();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Warning channel {Channel} not found; the report waits"
        );
        this._env.Database.Calls.ShouldNotContain(sql => sql.Name == AlertSql.MarkReportedName);
        this._done.Value.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task A_refused_channel_fails_and_keeps_the_rows_open()
    {
        this._env.Database.Returns(AlertSql.OpenName, Row(1, 5));
        this._env.Discord.Fails("Discord.SendMessage", new Forbidden("Missing Access"));

        (await this.Run()).ShouldFail().ShouldBeOfType<Forbidden>();

        this._env.Database.Calls.ShouldNotContain(sql => sql.Name == AlertSql.MarkReportedName);
    }

    [Fact]
    public async Task A_stored_type_this_version_does_not_know_is_a_defect()
    {
        this._env.Database.Returns(AlertSql.OpenName, Row(1, 5) with { AlertType = "Removed" });

        (await this.Run()).ShouldFail();

        this._env.Discord.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Warnings_are_pruned_after_30_days_and_guild_issues_after_7()
    {
        this._env.Database.Returns<AlertSql.Row>(AlertSql.OpenName);

        await this.Run();

        this.Cutoff(AlertSql.PruneName).ShouldBe(TestEnv.Start - AlertSql.Kept);
        this.Cutoff(GuildIssueSql.PruneName).ShouldBe(TestEnv.Start - GuildIssueSql.Kept);
    }

    private DateTimeOffset Cutoff(string name)
    {
        var parameters = this._env.Database.Calls.Single(sql => sql.Name == name).Parameters!;
        return (DateTimeOffset)parameters.GetType().GetProperty("Cutoff")!.GetValue(parameters)!;
    }

    [Fact]
    public void A_stored_type_this_version_does_not_know_says_which() =>
        Should
            .Throw<InvariantViolationException>(() =>
                (Row(7, 1) with { AlertType = "Removed" }).ToOccurrence()
            )
            .Message.ShouldBe("Stored warning 7 has an unknown type Removed.");
}
