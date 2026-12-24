// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Gateway;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using Microsoft.Extensions.Logging;

namespace Grimoire.UnitTests.Features.Gateway;

public sealed class GatewayHealthTests
{
    private static readonly DateTimeOffset _t = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static GatewayState Connected() => GatewayState.Watching(_t).Frame(_t);

    [Fact]
    public void Frames_under_a_minute_apart_are_healthy()
    {
        var state = Connected().Frame(_t.AddSeconds(45)).Frame(_t.AddSeconds(90));

        state.Assess(_t.AddSeconds(100)).Verdict.ShouldBe(new GatewayVerdict.Healthy());
        state.Unreported.IsNone.ShouldBeTrue();
    }

    [Fact]
    public void A_gap_is_reported_once_ten_seconds_after_it_ended()
    {
        var state = Connected().Frame(_t.AddSeconds(100));

        state.Assess(_t.AddSeconds(105)).Verdict.ShouldBe(new GatewayVerdict.Healthy());
        var (reported, verdict) = state.Assess(_t.AddSeconds(110));
        verdict.ShouldBe(
            new GatewayVerdict.Recovered(
                new GatewayGap(_t, _t.AddSeconds(100)),
                Reconnection.Resumed
            )
        );
        reported.Assess(_t.AddSeconds(120)).Verdict.ShouldBe(new GatewayVerdict.Healthy());
    }

    [Fact]
    public void A_new_session_after_the_gap_makes_it_a_new_session()
    {
        var state = Connected().Frame(_t.AddSeconds(100)).SessionCreated();

        state
            .Assess(_t.AddSeconds(110))
            .Verdict.ShouldBe(
                new GatewayVerdict.Recovered(
                    new GatewayGap(_t, _t.AddSeconds(100)),
                    Reconnection.NewSession
                )
            );
    }

    [Fact]
    public void A_session_without_a_gap_changes_nothing() =>
        Connected().SessionCreated().ShouldBe(Connected());

    [Fact]
    public void Two_minutes_without_a_frame_is_silent() =>
        Connected()
            .Assess(_t.AddMinutes(2))
            .Verdict.ShouldBe(new GatewayVerdict.Silent(_t, TimeSpan.FromMinutes(2)));

    [Fact]
    public void Before_the_first_frame_silence_counts_from_watching() =>
        GatewayState
            .Watching(_t)
            .Assess(_t.AddMinutes(3))
            .Verdict.ShouldBe(new GatewayVerdict.Silent(_t, TimeSpan.FromMinutes(3)));

    [Fact]
    public void The_first_frame_never_ends_a_gap() =>
        GatewayState.Watching(_t).Frame(_t.AddMinutes(30)).Unreported.IsNone.ShouldBeTrue();

    [Fact]
    public void The_gauge_reads_the_silence_once_its_a_minute()
    {
        Connected().SilentFor(_t.AddSeconds(59)).ShouldBe(TimeSpan.Zero);
        Connected().SilentFor(_t.AddSeconds(75)).ShouldBe(TimeSpan.FromSeconds(75));
    }

    [Theory]
    [InlineData(45, "45 s")]
    [InlineData(100, "1 min 40 s")]
    [InlineData(360, "6 min")]
    public void Lengths_are_in_minutes_and_seconds(int seconds, string text) =>
        GatewayMessages.Length(TimeSpan.FromSeconds(seconds)).ShouldBe(text);

    [Fact]
    public void Watching_starts_unseen_with_nothing_to_report() =>
        GatewayState.Watching(_t).ShouldBe(new GatewayState(_t, false, None, false));

    [Fact]
    public void Exactly_a_minute_without_a_frame_is_a_gap() =>
        Connected()
            .Frame(_t + GatewayState.GapAfter)
            .Unreported.ShouldBe(Some(new GatewayGap(_t, _t + GatewayState.GapAfter)));

    [Fact]
    public void A_gap_is_a_resume_until_a_session_starts() =>
        Connected().Frame(_t.AddSeconds(100)).NewSession.ShouldBeFalse();

    [Fact]
    public void A_second_gap_after_a_reported_one_is_reported_too()
    {
        var (reported, _) = Connected().Frame(_t.AddSeconds(100)).Assess(_t.AddSeconds(110));

        reported
            .Frame(_t.AddSeconds(200))
            .Assess(_t.AddSeconds(210))
            .Verdict.ShouldBe(
                new GatewayVerdict.Recovered(
                    new GatewayGap(_t.AddSeconds(100), _t.AddSeconds(200)),
                    Reconnection.Resumed
                )
            );
    }

    [Fact]
    public void The_gauge_reads_exactly_a_minute() =>
        Connected().SilentFor(_t + GatewayState.GapAfter).ShouldBe(GatewayState.GapAfter);

    [Fact]
    public async Task The_live_capability_takes_frames_and_sessions()
    {
        var clock = new ManualTimeProvider(_t);
        var health = new LiveGatewayHealthIO(clock);
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        await health.Frame(_t).RunAsync(linked.Env);
        await health.Frame(_t.AddSeconds(100)).RunAsync(linked.Env);
        await health.SessionCreated().RunAsync(linked.Env);

        (await health.Assess(_t.AddSeconds(110)).RunAsync(linked.Env)).ShouldBe(
            new GatewayVerdict.Recovered(
                new GatewayGap(_t, _t.AddSeconds(100)),
                Reconnection.NewSession
            )
        );
    }
}

public sealed class WatchGatewayTests
{
    private readonly TestEnv _env = new();

    private async Task Tick() =>
        (await this._env.Run(WatchGateway<GrimoireRuntime>.Tick)).ShouldSucceed();

    [Fact]
    public async Task A_healthy_gateway_raises_nothing()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.Clock.Advance(TimeSpan.FromSeconds(30));

        await this.Tick();

        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Two_minutes_of_silence_raises_the_urgent_alert()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.Clock.Advance(TimeSpan.FromMinutes(3));

        await this.Tick();

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Type.ShouldBe(AlertType.GatewayDisconnected);
        alert.Message.ShouldBe(
            "No data from the Discord gateway for 3 minutes. Events in this time are being missed."
        );
    }

    [Fact]
    public async Task A_resumed_gap_is_a_warning_and_counted()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.GatewayHealth.Saw(TestEnv.Start.AddSeconds(100));
        this._env.Clock.Advance(TimeSpan.FromSeconds(115));

        await this.Tick();

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Type.ShouldBe(AlertType.GatewayResumed);
        alert.Message.ShouldBe(
            "The Discord gateway was silent for 1 min 40 s, then the session resumed; Discord "
                + "replays missed events on a resume."
        );
        this._env.Telemetry.Counts.ShouldBe([
            (Counter.GatewayGaps, Tags.Of((TelemetryNames.GatewayReconnection, "resumed"))),
        ]);
    }

    [Fact]
    public async Task A_gap_ending_in_a_new_session_is_a_warning_that_events_were_missed()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.GatewayHealth.Saw(TestEnv.Start.AddSeconds(370));
        (await this._env.Run(WatchGateway<GrimoireRuntime>.SessionCreated(2))).ShouldSucceed();
        this._env.Clock.Advance(TimeSpan.FromSeconds(390));

        await this.Tick();

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Type.ShouldBe(AlertType.GatewaySessionRecreated);
        alert.Message.ShouldContain(
            "silent for 6 min 10 s, then a new session started; events in the gap were missed"
        );
    }

    [Fact]
    public async Task A_session_is_logged_with_its_guilds()
    {
        (await this._env.Run(WatchGateway<GrimoireRuntime>.SessionCreated(2))).ShouldSucceed();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Gateway session created for {GuildCount} guilds"
        );
    }

    [Fact]
    public async Task A_resumed_gap_is_logged_as_information()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.GatewayHealth.Saw(TestEnv.Start.AddSeconds(100));
        this._env.Clock.Advance(TimeSpan.FromSeconds(115));

        await this.Tick();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Gateway was silent for {GapSeconds}s, then the session resumed"
            && entry.Level == LogLevel.Information
        );
    }

    [Fact]
    public async Task A_new_session_gap_is_logged_as_a_warning_and_counted_as_one()
    {
        this._env.GatewayHealth.Saw(TestEnv.Start);
        this._env.GatewayHealth.Saw(TestEnv.Start.AddSeconds(370));
        (await this._env.Run(WatchGateway<GrimoireRuntime>.SessionCreated(2))).ShouldSucceed();
        this._env.Clock.Advance(TimeSpan.FromSeconds(390));

        await this.Tick();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.StartsWith(
                "Gateway was silent for {GapSeconds}s, then a new session started",
                StringComparison.Ordinal
            )
            && entry.Level == LogLevel.Warning
        );
        this._env.Telemetry.Counts.ShouldBe([
            (Counter.GatewayGaps, Tags.Of((TelemetryNames.GatewayReconnection, "new_session"))),
        ]);
    }
}
