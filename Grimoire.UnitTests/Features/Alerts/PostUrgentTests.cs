// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Alerts;

public sealed class UrgentCooldownTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly AlertKey _key = AlertTestHelpers.Urgent().Key;
    private static readonly AlertKey _other = AlertTestHelpers.Urgent(AlertType.Unavailable).Key;

    [Fact]
    public void A_new_problem_posts_with_no_repeats() =>
        UrgentCooldown.Empty.Decide(_key, _now).ShouldBe(new UrgentDecision.Post(0));

    [Fact]
    public void Within_five_minutes_of_a_post_it_holds() =>
        UrgentCooldown
            .Empty.Posted(_key, _now)
            .Decide(_key, _now.AddMinutes(4.9))
            .ShouldBe(new UrgentDecision.Hold());

    [Fact]
    public void After_five_minutes_it_posts_with_the_repeats_held()
    {
        var cooldown = UrgentCooldown.Empty.Posted(_key, _now).Held(_key).Held(_key);

        cooldown.Decide(_key, _now.Add(UrgentCooldown.Window)).ShouldBe(new UrgentDecision.Post(2));
    }

    [Fact]
    public void A_post_starts_the_count_again() =>
        UrgentCooldown
            .Empty.Posted(_key, _now)
            .Held(_key)
            .Posted(_key, _now.AddMinutes(6))
            .Entries[_key]
            .Repeats.ShouldBe(0);

    [Fact]
    public void A_failed_post_leaves_the_next_repeat_postable_with_it_counted() =>
        UrgentCooldown.Empty.Held(_key).Decide(_key, _now).ShouldBe(new UrgentDecision.Post(1));

    [Fact]
    public void Different_problems_are_not_held_by_each_other() =>
        UrgentCooldown
            .Empty.Posted(_key, _now)
            .Decide(_other, _now)
            .ShouldBe(new UrgentDecision.Post(0));

    [Fact]
    public void At_a_thousand_problems_a_post_drops_the_idle_ones()
    {
        var entries = toHashMap(
            Enumerable
                .Range(0, UrgentCooldown.PruneThreshold - 2)
                .Select(i =>
                    (
                        AlertTestHelpers.Urgent(discriminator: $"idle {i}").Key,
                        new CooldownEntry(_now.AddHours(-1), 0)
                    )
                )
        );
        var cooldown = new UrgentCooldown(
            entries
                .Add(
                    AlertTestHelpers.Urgent(discriminator: "edge").Key,
                    new CooldownEntry(_now - UrgentCooldown.Window, 0)
                )
                .Add(
                    AlertTestHelpers.Urgent(discriminator: "recent").Key,
                    new CooldownEntry(_now.AddMinutes(-1), 2)
                )
        );

        var posted = cooldown.Posted(_key, _now);

        posted.Entries.Keys.ShouldBe(
            [AlertTestHelpers.Urgent(discriminator: "recent").Key, _key],
            true
        );
    }

    [Fact]
    public void Below_a_thousand_problems_nothing_is_dropped()
    {
        var entries = toHashMap(
            Enumerable
                .Range(0, UrgentCooldown.PruneThreshold - 1)
                .Select(i =>
                    (
                        AlertTestHelpers.Urgent(discriminator: $"idle {i}").Key,
                        new CooldownEntry(_now.AddHours(-1), 0)
                    )
                )
        );

        new UrgentCooldown(entries)
            .Posted(_key, _now)
            .Entries.Count.ShouldBe(UrgentCooldown.PruneThreshold);
    }

    [Theory]
    [InlineData(UrgentOutcome.Posted, "posted")]
    [InlineData(UrgentOutcome.Held, "held")]
    [InlineData(UrgentOutcome.NoChannel, "no_channel")]
    [InlineData(UrgentOutcome.NotFound, "not_found")]
    [InlineData(UrgentOutcome.Refused, "refused")]
    [InlineData(UrgentOutcome.Failed, "failed")]
    public void Each_post_outcome_has_its_label(UrgentOutcome outcome, string label) =>
        AlertTelemetry.Label(outcome).ShouldBe(label);

    [Theory]
    [InlineData(ReportOutcome.NotDue, "not_due")]
    [InlineData(ReportOutcome.DoneBeforeRestart, "done_before_restart")]
    [InlineData(ReportOutcome.NoChannel, "no_channel")]
    [InlineData(ReportOutcome.Empty, "empty")]
    [InlineData(ReportOutcome.Posted, "posted")]
    public void Each_report_outcome_has_its_label(ReportOutcome outcome, string label) =>
        AlertTelemetry.Label(outcome).ShouldBe(label);
}

public sealed class PostUrgentTests
{
    private static readonly ChannelId _channel = new(77);

    private static readonly AlertSettings _settings = AlertSettings.Off with
    {
        UrgentChannel = Some(_channel),
    };

    private readonly Atom<UrgentCooldown> _cooldown = Atom(UrgentCooldown.Empty);
    private readonly TestEnv _env = new();

    private Task<Fin<UrgentOutcome>> Post(Alert alert, AlertSettings? settings = null) =>
        this._env.Run(
            PostUrgent<GrimoireRuntime>.Traced(alert, settings ?? _settings, this._cooldown)
        );

    [Fact]
    public async Task An_urgent_alert_is_posted_to_the_urgent_channel_and_counted()
    {
        (await this.Post(AlertTestHelpers.Urgent())).ShouldSucceed().ShouldBe(UrgentOutcome.Posted);

        var (channel, message) = this._env.Discord.Sent.ShouldHaveSingleItem();
        channel.ShouldBe(_channel);
        message.Content.ShouldStartWith("**[URGENT]** UnhandledException\nit broke");
        this._env.Telemetry.Spans.ShouldContain(span => span.Operation.SpanName == "alert post");
        this._env.Telemetry.Counts.ShouldBe([
            (Counter.AlertPosts, Tags.Of((AlertTelemetry.AlertPost, "posted"))),
        ]);
    }

    [Fact]
    public async Task An_urgent_alert_pings_nobody_whatever_its_text()
    {
        await this.Post(AlertTestHelpers.Urgent() with { Message = "@everyone <@&5> <@6>" });

        this._env.Discord.Sent.ShouldHaveSingleItem()
            .Message.Mentions.ShouldNotBeNull()
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task A_repeat_within_five_minutes_is_held_then_counted_in_the_next_post()
    {
        await this.Post(AlertTestHelpers.Urgent());
        (await this.Post(AlertTestHelpers.Urgent())).ShouldSucceed().ShouldBe(UrgentOutcome.Held);
        this._env.Clock.Advance(UrgentCooldown.Window);
        await this.Post(AlertTestHelpers.Urgent());

        this._env.Discord.Sent.Count.ShouldBe(2);
        this._env.Discord.Sent[1]
            .Message.Content!.ShouldContain("repeated 1 more time since the last alert");
    }

    [Fact]
    public async Task Without_an_urgent_channel_nothing_is_posted()
    {
        (await this.Post(AlertTestHelpers.Urgent(), AlertSettings.Off))
            .ShouldSucceed()
            .ShouldBe(UrgentOutcome.NoChannel);

        this._env.Discord.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_missing_channel_is_logged_and_the_next_repeat_still_tries()
    {
        this._env.Discord.Fails("Discord.SendMessage", new NotFound("That channel"), 1);

        (await this.Post(AlertTestHelpers.Urgent()))
            .ShouldSucceed()
            .ShouldBe(UrgentOutcome.NotFound);
        (await this.Post(AlertTestHelpers.Urgent())).ShouldSucceed().ShouldBe(UrgentOutcome.Posted);

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Urgent alert channel {Channel} not found; {AlertType} lost"
        );
        this._env.Discord.Sent.ShouldHaveSingleItem()
            .Message.Content!.ShouldContain("repeated 1 more time since the last alert");
    }

    [Fact]
    public async Task A_refused_post_is_logged_with_its_reason_and_leaves_the_cooldown()
    {
        this._env.Discord.Fails("Discord.SendMessage", new Forbidden("Missing Access"), 1);

        (await this.Post(AlertTestHelpers.Urgent()))
            .ShouldSucceed()
            .ShouldBe(UrgentOutcome.Refused);
        (await this.Post(AlertTestHelpers.Urgent())).ShouldSucceed().ShouldBe(UrgentOutcome.Posted);

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.StartsWith(
                "Urgent alert channel {Channel} refused the post",
                StringComparison.Ordinal
            )
        );
    }

    [Fact]
    public async Task The_posters_own_failures_raise_no_alert_or_issue()
    {
        this._env.Discord.Fails("Discord.SendMessage", FakeDiscord.Outage("Discord.SendMessage"));

        (await this.Post(AlertTestHelpers.Urgent())).ShouldSucceed().ShouldBe(UrgentOutcome.Failed);

        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.GuildIssues.Reported.ShouldBeEmpty();
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Urgent alert {AlertType} could not be posted to {Channel}: {Reason}"
        );
    }
}
