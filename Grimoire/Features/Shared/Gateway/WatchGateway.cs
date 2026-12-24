// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Gateway;

/// <summary>Every 30 seconds, reports what the gateway's frames say: down, or back after a gap.</summary>
public sealed class GatewayWatchdog(GrimoireEnv env) : EffectBackgroundService(env, Interval)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        this.Items.Item("gateway", WatchGateway<GrimoireRuntime>.Tick);
}

/// <summary>
///     The watchdog's tick: two minutes without a frame raises the urgent <c>GatewayDisconnected</c>, which the
///     cooldown posts once in five minutes; a gap that ended is a <c>GatewayResumed</c> or
///     <c>GatewaySessionRecreated</c> warning.
/// </summary>
public static class WatchGateway<RT>
    where RT : Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IGatewayHealthIO>
{
    public const string SessionHandler = "GatewaySession";

    public static Eff<RT, Unit> Tick =>
        from now in Clock<RT>.UtcNow
        from verdict in GatewayHealth<RT>.Assess(now)
        from _ in Act(verdict)
        select unit;

    private static Eff<RT, Unit> Act(GatewayVerdict verdict) =>
        verdict switch
        {
            GatewayVerdict.Silent(_, var silent) => Alerts<RT>.Send(
                new Alert
                {
                    Severity = AlertSeverity.Urgent,
                    Type = AlertType.GatewayDisconnected,
                    Message = GatewayMessages.Down(silent),
                }
            ),
            GatewayVerdict.Recovered(var gap, var how) => Recovered(gap, how),
            GatewayVerdict.Healthy => Effect.Done<RT>(),
        };

    private static Eff<RT, Unit> Recovered(GatewayGap gap, Reconnection how) =>
        from _ in LogGap(gap, how)
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type =
                    how is Reconnection.NewSession
                        ? AlertType.GatewaySessionRecreated
                        : AlertType.GatewayResumed,
                Message = GatewayMessages.Recovered(gap, how),
            }
        )
        from ___ in Telemetry<RT>.Count(
            Counter.GatewayGaps,
            Tags.Of(
                (
                    TelemetryNames.GatewayReconnection,
                    how is Reconnection.NewSession ? "new_session" : "resumed"
                )
            )
        )
        select unit;

    private static Eff<RT, Unit> LogGap(GatewayGap gap, Reconnection how) =>
        how is Reconnection.NewSession
            ? Log<RT>.Warning(
                Category,
                None,
                "Gateway was silent for {GapSeconds}s, then a new session started",
                (long)gap.Length.TotalSeconds
            )
            : Log<RT>.Information(
                Category,
                "Gateway was silent for {GapSeconds}s, then the session resumed",
                (long)gap.Length.TotalSeconds
            );

    private const string Category = "Grimoire.Features.Shared.Gateway.WatchGateway";

    public static Eff<RT, Unit> SessionCreated(int guilds) =>
        from _ in GatewayHealth<RT>.SessionCreated
        from __ in Log<RT>.Information(
            Category,
            "Gateway session created for {GuildCount} guilds",
            guilds
        )
        select unit;
}

/// <summary>The gateway alerts' text. Pure.</summary>
public static class GatewayMessages
{
    [Pure]
    public static string Down(TimeSpan silent) =>
        $"No data from the Discord gateway for {(long)silent.TotalMinutes} minutes. "
        + "Events in this time are being missed.";

    [Pure]
    public static string Recovered(GatewayGap gap, Reconnection how) =>
        how is Reconnection.NewSession
            ? $"The Discord gateway was silent for {Length(gap.Length)}, then a new session started; events in the "
                + "gap were missed."
            : $"The Discord gateway was silent for {Length(gap.Length)}, then the session resumed; Discord replays "
                + "missed events on a resume.";

    /// <summary>"45 s", "1 min 40 s", "6 min".</summary>
    [Pure]
    public static string Length(TimeSpan length)
    {
        var minutes = (long)length.TotalMinutes;
        var seconds = length.Seconds;
        return minutes == 0 ? $"{seconds} s"
            : seconds == 0 ? string.Create(CultureInfo.InvariantCulture, $"{minutes} min")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes} min {seconds} s");
    }
}

/// <summary>Marks a new session; a gap that ends in one is reported as a new session.</summary>
internal sealed class SessionEvents(EventRunner runner) : IEventHandler<SessionCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, SessionCreatedEventArgs eventArgs) =>
        runner.Run(WatchGateway<GrimoireRuntime>.SessionHandler, None, () =>
            WatchGateway<GrimoireRuntime>.SessionCreated(eventArgs.GuildIds.Count)
        );
}
