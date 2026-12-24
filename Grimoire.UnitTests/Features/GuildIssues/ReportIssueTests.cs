// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.GuildIssues;

public sealed class IssueThrottleTests
{
    private static readonly GuildId _guild = new(1);
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_first_report_claims_a_post() =>
        IssueThrottle.Empty.Claim(_guild, "code", _now).Claim.ShouldBe(new IssueClaim.Post(0));

    [Fact]
    public void A_post_in_flight_holds_every_other_report_and_counts_it()
    {
        var (claimed, _) = IssueThrottle.Empty.Claim(_guild, "code", _now);

        var (held, claim) = claimed.Claim(_guild, "code", _now);

        claim.ShouldBe(new IssueClaim.Hold());
        held.Entries[(_guild, "code")].Repeats.ShouldBe(1);
    }

    [Fact]
    public void Shown_holds_it_for_a_day_then_posts_with_the_repeats()
    {
        var shown = IssueThrottle
            .Empty.Claim(_guild, "code", _now)
            .Throttle.Shown(_guild, "code", _now);
        var (held, claim) = shown.Claim(_guild, "code", _now.AddHours(23));
        claim.ShouldBe(new IssueClaim.Hold());

        held.Claim(_guild, "code", _now.AddDays(1)).Claim.ShouldBe(new IssueClaim.Post(1));
    }

    [Fact]
    public void Release_gives_the_claim_back_and_keeps_the_report_as_a_repeat()
    {
        var released = IssueThrottle
            .Empty.Claim(_guild, "code", _now)
            .Throttle.Release(_guild, "code");

        released.Claim(_guild, "code", _now).Claim.ShouldBe(new IssueClaim.Post(1));
    }

    [Fact]
    public void Other_guilds_and_problems_are_throttled_separately()
    {
        var shown = IssueThrottle
            .Empty.Claim(_guild, "code", _now)
            .Throttle.Shown(_guild, "code", _now);

        shown.Claim(new GuildId(2), "code", _now).Claim.ShouldBe(new IssueClaim.Post(0));
        shown.Claim(_guild, "other", _now).Claim.ShouldBe(new IssueClaim.Post(0));
    }

    [Fact]
    public void At_a_thousand_issues_a_post_drops_the_ones_shown_over_a_day_ago()
    {
        var entries = toHashMap(
            Enumerable
                .Range(0, IssueThrottle.PruneThreshold - 3)
                .Select(i =>
                    ((_guild, $"old {i}"), new IssueShown(Some(_now.AddDays(-2)), 0, false))
                )
        );
        var throttle = new IssueThrottle(
            entries
                .Add((_guild, "edge"), new IssueShown(Some(_now - IssueThrottle.Window), 0, false))
                .Add((_guild, "recent"), new IssueShown(Some(_now.AddHours(-1)), 0, false))
                .Add((_guild, "posting"), new IssueShown(None, 0, true))
        );

        var shown = throttle.Shown(_guild, "code", _now);

        shown.Entries.Keys.Map(key => key.Code).ShouldBe(["recent", "posting", "code"], true);
    }

    [Fact]
    public void Below_a_thousand_issues_nothing_is_dropped()
    {
        var entries = toHashMap(
            Enumerable
                .Range(0, IssueThrottle.PruneThreshold - 1)
                .Select(i =>
                    ((_guild, $"old {i}"), new IssueShown(Some(_now.AddDays(-2)), 0, false))
                )
        );

        new IssueThrottle(entries)
            .Shown(_guild, "code", _now)
            .Entries.Count.ShouldBe(IssueThrottle.PruneThreshold);
    }
}

public sealed class ReportIssueTests
{
    private static readonly GuildId _guild = new(1);
    private static readonly ChannelId _modLog = new(50);
    private readonly TestEnv _env = new();

    public ReportIssueTests()
    {
        this._env.Database.Affects(GuildIssueSql.RecordName, 1);
        this._env.Settings.Has(_guild, GeneralConfig.Empty with { ModerationLogChannel = _modLog });
    }

    private Task<Fin<IssuePost>> Report(GuildIssue issue) =>
        this._env.Run(ReportIssue<GrimoireRuntime>.Traced(issue, None));

    [Fact]
    public async Task An_issue_is_recorded_counted_and_posted_to_the_mod_log()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);

        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Posted);

        this._env.Database.Calls.ShouldHaveSingleItem().Name.ShouldBe(GuildIssueSql.RecordName);
        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Type.ShouldBe(AlertType.GuildIssue);
        alert.Discriminator.ShouldBe(Some(issue.Code));
        alert.Guild.ShouldBe(Some(_guild));
        var (channel, message) = this._env.Discord.Sent.ShouldHaveSingleItem();
        channel.ShouldBe(_modLog);
        message.Embeds.ShouldHaveSingleItem().Description.ShouldStartWith(issue.Summary);
        this._env.Telemetry.Spans.ShouldContain(span => span.Operation.SpanName == "guild issue");
        this._env.Telemetry.Counts.ShouldContain(
            (Counter.GuildIssuePosts, Tags.Of((GuildIssueTelemetry.IssuePostTag, "posted")))
        );
    }

    [Fact]
    public async Task Repeats_are_recorded_each_time_and_posted_once_a_day_with_their_count()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);

        await this.Report(issue);
        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Held);
        this._env.Clock.Advance(TimeSpan.FromDays(1));
        await this.Report(issue);

        this._env.Database.Calls.Count.ShouldBe(3);
        this._env.Alerts.Sent.Count.ShouldBe(3);
        this._env.Discord.Sent.Count.ShouldBe(2);
        this._env.Discord.Sent[1]
            .Message.Embeds.ShouldHaveSingleItem()
            .Description.ShouldEndWith("\nThis happened 1 more time since it was last shown.");
    }

    [Fact]
    public async Task Without_a_mod_log_nothing_is_taken_so_the_first_report_after_it_is_set_posts()
    {
        this._env.Settings.Has(_guild, GeneralConfig.Empty);
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);

        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.NoLog);
        this._env.Settings.Has(_guild, GeneralConfig.Empty with { ModerationLogChannel = _modLog });
        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Posted);

        this._env.Discord.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_deleted_mod_log_is_recorded_as_its_own_issue_without_a_post()
    {
        this._env.Discord.Fails("Discord.SendMessage", new NotFound("That channel"));
        var issue = GuildIssueCatalog.MuteRoleMissing(_guild);

        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.NotFound);

        this._env.Alerts.Sent.Map(alert => alert.Discriminator)
            .ShouldBe([Some(issue.Code), Some("log.channel-missing:Moderation")]);
        this._env.Discord.Sent.ShouldBeEmpty();
        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.NotFound);
    }

    [Fact]
    public async Task A_refused_mod_log_is_recorded_as_its_own_issue_without_a_post()
    {
        this._env.Discord.Fails("Discord.SendMessage", new Forbidden("Missing Access"));

        (await this.Report(GuildIssueCatalog.MuteRoleMissing(_guild)))
            .ShouldSucceed()
            .ShouldBe(IssuePost.Refused);

        this._env.Alerts.Sent[1].Discriminator.ShouldBe(Some("log.cannot-post:Moderation"));
    }

    [Fact]
    public async Task The_mod_logs_own_issue_is_recorded_once_not_again()
    {
        this._env.Discord.Fails("Discord.SendMessage", new NotFound("That channel"));

        await this.Report(
            GuildIssueCatalog.LogChannelMissing(_guild, GuildLogType.Moderation, _modLog)
        );

        this._env.Alerts.Sent.ShouldHaveSingleItem();
        this._env.Database.Calls.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Any_other_failure_releases_the_claim_and_is_logged()
    {
        this._env.Discord.Fails(
            "Discord.SendMessage",
            FakeDiscord.Outage("Discord.SendMessage"),
            1
        );
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);

        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Failed);
        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Posted);
    }

    [Fact]
    public async Task A_failed_settings_read_releases_the_claim()
    {
        this._env.Settings.Fails<GeneralConfig>(FakeDiscord.Outage("settings"), 1);
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);

        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Failed);
        (await this.Report(issue)).ShouldSucceed().ShouldBe(IssuePost.Posted);
    }

    [Fact]
    public async Task A_failed_record_is_counted_and_never_stops_the_post()
    {
        this._env.Database.Fails(GuildIssueSql.RecordName, Error.New("database down"));

        (await this.Report(GuildIssueCatalog.CannotReadAuditLog(_guild)))
            .ShouldSucceed()
            .ShouldBe(IssuePost.Posted);

        this._env.Telemetry.Counts.ShouldContain(
            (
                Counter.GuildIssuesRecorded,
                Tags.Of((GuildIssueTelemetry.GuildIssueOutcome, "failed"))
            )
        );
    }

    [Fact]
    public async Task Each_report_is_recorded_with_its_check_at_the_microsecond()
    {
        var issue = GuildIssueCatalog.CannotDeleteSpam(_guild, new ChannelId(7));

        await this.Report(issue);

        this._env.Database.Calls.ShouldHaveSingleItem()
            .Parameters.ShouldBe(GuildIssueSql.Record(issue, TestEnv.Start).Parameters);
    }

    [Theory]
    [InlineData("log.cannot-post:Moderation", "log.cannot-post")]
    [InlineData("audit-log.forbidden", "audit-log.forbidden")]
    public void The_code_tag_drops_the_suffix(string code, string tag) =>
        GuildIssueTelemetry.Code(code).ShouldBe(tag);

    [Fact]
    public void Each_issue_post_has_its_label()
    {
        GuildIssueTelemetry.Label(IssuePost.Posted).ShouldBe("posted");
        GuildIssueTelemetry.Label(IssuePost.Held).ShouldBe("held");
        GuildIssueTelemetry.Label(IssuePost.NoLog).ShouldBe("no_log");
        GuildIssueTelemetry.Label(IssuePost.NotFound).ShouldBe("not_found");
        GuildIssueTelemetry.Label(IssuePost.Refused).ShouldBe("refused");
        GuildIssueTelemetry.Label(IssuePost.Failed).ShouldBe("failed");
    }

    [Fact]
    public async Task A_report_is_logged_and_its_record_counted()
    {
        await this.Report(GuildIssueCatalog.CannotReadAuditLog(_guild));

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Guild {GuildId} has a setup problem: {Code}"
        );
        this._env.Telemetry.Counts.ShouldContain(
            (
                Counter.GuildIssuesRecorded,
                Tags.Of((GuildIssueTelemetry.GuildIssueOutcome, "recorded"))
            )
        );
    }

    [Fact]
    public async Task A_failed_record_and_a_failed_post_are_logged()
    {
        this._env.Database.Fails(GuildIssueSql.RecordName, Error.New("database down"));
        this._env.Discord.Fails("Discord.SendMessage", FakeDiscord.Outage("Discord.SendMessage"));

        await this.Report(GuildIssueCatalog.CannotReadAuditLog(_guild));

        this._env.Log.Entries.Map(entry => entry.Template)
            .ShouldContain(
                "Could not record setup problem {Code} for guild {GuildId}; posting it anyway: {Reason}"
            );
        this._env.Log.Entries.Map(entry => entry.Template)
            .ShouldContain(
                "Could not post setup problem {Code} for guild {GuildId} to its moderation log: {Reason}"
            );
    }

    [Theory]
    [InlineData("Give my role View Channel.", "give my role View Channel.")]
    [InlineData("VIEW Channel first.", "VIEW Channel first.")]
    [InlineData("G", "G")]
    [InlineData("already lower.", "already lower.")]
    public void The_diagnostics_fix_line_lowercases_only_a_capitalised_word(
        string fix,
        string shown
    ) =>
        ReportIssue
            .FixLine(
                GuildIssueCatalog.CannotReadAuditLog(_guild) with
                {
                    Fix = IssueFix.DiagnosticsFix,
                    SuggestedFix = fix,
                }
            )
            .ShouldEndWith("or do it by hand: " + shown, Case.Sensitive);
}
